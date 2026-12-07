using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Plume;

public enum DownloadStatus { Active, Paused, Done, Failed, Cancelled }

public class DownloadItem
{
    public CoreWebView2DownloadOperation? Operation { get; init; }
    public string FileName { get; set; } = "";
    public string Path { get; set; } = "";
    public string Source { get; set; } = "";
    public long Received { get; set; }
    public long Total { get; set; }
    public double Speed { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Active;
    public DateTime Started { get; } = DateTime.Now;

    // pour le calcul de la vitesse
    internal long LastBytes;
    internal DateTime LastTime = DateTime.UtcNow;

    public double Progress => Total > 0 ? Math.Min(1, (double)Received / Total) : 0;
    public bool IsRunning => Status is DownloadStatus.Active or DownloadStatus.Paused;
    public double? SecondsLeft => Speed > 1 && Total > Received ? (Total - Received) / Speed : null;
}

/// <summary>
/// Gestion des téléchargements : dossier choisi, nom unique, pause / reprise / annulation,
/// vitesse et temps restant, ouverture du fichier ou de son dossier.
/// </summary>
public class DownloadManager
{
    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>Quelque chose a changé (avancement, état…).</summary>
    public event Action? Changed;
    /// <summary>Un nouveau téléchargement démarre (la fenêtre Téléchargements s'ouvre).</summary>
    public event Action<DownloadItem>? Started;
    public event Action<DownloadItem>? Finished;

    public int ActiveCount => Items.Count(i => i.IsRunning);

    /// <summary>Progression globale 0..1 des téléchargements en cours.</summary>
    public double OverallProgress
    {
        get
        {
            var running = Items.Where(i => i.IsRunning && i.Total > 0).ToList();
            long total = running.Sum(i => i.Total);
            return total > 0 ? (double)running.Sum(i => i.Received) / total : 0;
        }
    }

    public static string TargetFolder()
    {
        var f = App.Settings.DownloadFolder;
        return !string.IsNullOrWhiteSpace(f) && Directory.Exists(f) ? f : Native.DownloadsFolder();
    }

    /// <summary>À appeler pour chaque onglet dont le moteur web vient d'être prêt.</summary>
    public void Hook(CoreWebView2 core)
    {
        core.DownloadStarting += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { await OnStartingAsync(e); }
            catch { }
            finally { deferral.Complete(); }
        };
    }

    async Task OnStartingAsync(CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        var suggested = System.IO.Path.GetFileName(e.ResultFilePath);
        if (string.IsNullOrWhiteSpace(suggested)) suggested = "telechargement";

        string path;
        if (App.Settings.AskWhereToSave)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = suggested,
                InitialDirectory = TargetFolder(),
                Title = "Enregistrer sous",
            };
            if (dialog.ShowDialog() != true) { e.Cancel = true; return; }
            path = dialog.FileName;
        }
        else
        {
            Directory.CreateDirectory(TargetFolder());
            path = UniquePath(System.IO.Path.Combine(TargetFolder(), Sanitize(suggested)));
        }

        e.ResultFilePath = path;
        e.Handled = true; // on affiche notre propre fenêtre, pas celle d'Edge

        var item = new DownloadItem
        {
            Operation = op, Path = path, FileName = System.IO.Path.GetFileName(path),
            Source = op.Uri, Total = Len(op.TotalBytesToReceive),
        };
        Items.Insert(0, item);

        op.BytesReceivedChanged += (_, _) =>
        {
            item.Received = op.BytesReceived;
            if (Len(op.TotalBytesToReceive) > 0) item.Total = Len(op.TotalBytesToReceive);
            var now = DateTime.UtcNow;
            var dt = (now - item.LastTime).TotalSeconds;
            if (dt >= 0.7)
            {
                var instant = (item.Received - item.LastBytes) / dt;
                item.Speed = item.Speed <= 0 ? instant : item.Speed * 0.6 + instant * 0.4; // lissage
                item.LastBytes = item.Received;
                item.LastTime = now;
            }
            Changed?.Invoke();
        };
        op.StateChanged += (_, _) =>
        {
            item.Status = op.State switch
            {
                CoreWebView2DownloadState.Completed => DownloadStatus.Done,
                CoreWebView2DownloadState.Interrupted =>
                    item.Status == DownloadStatus.Cancelled ? DownloadStatus.Cancelled : DownloadStatus.Failed,
                _ => op.CanResume && item.Status == DownloadStatus.Paused ? DownloadStatus.Paused : DownloadStatus.Active,
            };
            if (item.Status != DownloadStatus.Active) item.Speed = 0;
            if (item.Status == DownloadStatus.Done)
            {
                item.Received = item.Total > 0 ? item.Total : item.Received;
                Finished?.Invoke(item);
            }
            Changed?.Invoke();
        };

        Started?.Invoke(item);
        Changed?.Invoke();
        await Task.CompletedTask;
    }

    static long Len(object? v) => v == null ? 0 : Math.Max(0, Convert.ToInt64(v));

    // ───────── Actions ─────────

    public void Pause(DownloadItem i)
    {
        try { i.Operation?.Pause(); i.Status = DownloadStatus.Paused; i.Speed = 0; } catch { }
        Changed?.Invoke();
    }

    public void Resume(DownloadItem i)
    {
        try { if (i.Operation?.CanResume == true) { i.Operation.Resume(); i.Status = DownloadStatus.Active; } } catch { }
        Changed?.Invoke();
    }

    public void Cancel(DownloadItem i)
    {
        try { i.Status = DownloadStatus.Cancelled; i.Speed = 0; i.Operation?.Cancel(); } catch { }
        Changed?.Invoke();
    }

    public void Remove(DownloadItem i)
    {
        if (i.IsRunning) Cancel(i);
        Items.Remove(i);
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        foreach (var i in Items.Where(i => !i.IsRunning).ToList()) Items.Remove(i);
        Changed?.Invoke();
    }

    public static void OpenFile(DownloadItem i)
    {
        try { if (File.Exists(i.Path)) Process.Start(new ProcessStartInfo(i.Path) { UseShellExecute = true }); } catch { }
    }

    public static void ShowInFolder(DownloadItem i)
    {
        try
        {
            if (File.Exists(i.Path)) Process.Start("explorer.exe", $"/select,\"{i.Path}\"");
            else Process.Start("explorer.exe", $"\"{System.IO.Path.GetDirectoryName(i.Path)}\"");
        }
        catch { }
    }

    public static void OpenFolder()
    {
        try { Process.Start("explorer.exe", $"\"{TargetFolder()}\""); } catch { }
    }

    // ───────── Noms de fichiers ─────────

    static string Sanitize(string name)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    /// <summary>photo.jpg existe déjà ? → photo (1).jpg</summary>
    static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = System.IO.Path.GetDirectoryName(path)!;
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        for (int n = 1; n < 1000; n++)
        {
            var candidate = System.IO.Path.Combine(dir, $"{name} ({n}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return path;
    }
}
