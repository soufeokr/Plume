using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CefSharp;

namespace Plume;

public enum DownloadStatus { Active, Paused, Done, Failed, Cancelled }

public class DownloadItem
{
    /// <summary>Identifiant du téléchargement dans le moteur, et sa télécommande (pause, reprise, annulation).</summary>
    public int EngineId { get; init; }
    internal IDownloadItemCallback? Callback;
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

    /// <summary>Branche le gestionnaire sur le moteur (une fois, au démarrage).</summary>
    public void Attach()
    {
        Engine.Downloads.Starting = OnStarting;
        Engine.Downloads.Updated = (id, received, total, speed, complete, failed, path, callback) =>
            Engine.OnUi(() => OnUpdated(id, received, total, speed, complete, failed, path, callback));
    }

    /// <summary>Un téléchargement commence : on choisit où l'enregistrer (null = annulé).</summary>
    string? OnStarting(int id, string url, string suggested, long total)
    {
        // Nom demandé par une extension (chrome.downloads.download({ filename }))
        suggested = System.IO.Path.GetFileName(ExtensionHost.DownloadName(url) ?? suggested);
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
            if (dialog.ShowDialog() != true) return null;
            path = dialog.FileName;
        }
        else
        {
            Directory.CreateDirectory(TargetFolder());
            path = UniquePath(System.IO.Path.Combine(TargetFolder(), Sanitize(suggested)));
        }

        var item = new DownloadItem
        {
            EngineId = id, Path = path, FileName = System.IO.Path.GetFileName(path), Source = url, Total = Math.Max(0, total),
        };
        Items.Insert(0, item);
        Started?.Invoke(item);
        Changed?.Invoke();
        return path;
    }

    void OnUpdated(int id, long received, long total, long speed, bool complete, bool failed, string path, IDownloadItemCallback callback)
    {
        var item = Items.FirstOrDefault(i => i.EngineId == id && i.IsRunning);
        if (item == null) return;
        if (!callback.IsDisposed) item.Callback = callback;
        item.Received = Math.Max(0, received);
        if (total > 0) item.Total = total;
        if (item.Status == DownloadStatus.Active) item.Speed = Math.Max(0, speed);
        if (complete)
        {
            item.Status = DownloadStatus.Done;
            item.Speed = 0;
            item.Received = item.Total > 0 ? item.Total : item.Received;
            Finished?.Invoke(item);
        }
        else if (failed)
        {
            if (item.Status != DownloadStatus.Cancelled) item.Status = DownloadStatus.Failed;
            item.Speed = 0;
        }
        Changed?.Invoke();
    }

    static long Len(object? v) => v == null ? 0 : Math.Max(0, Convert.ToInt64(v));

    // ───────── Actions ─────────

    public void Pause(DownloadItem i)
    {
        try { if (i.Callback is { IsDisposed: false } c) c.Pause(); i.Status = DownloadStatus.Paused; i.Speed = 0; } catch { }
        Changed?.Invoke();
    }

    public void Resume(DownloadItem i)
    {
        try { if (i.Callback is { IsDisposed: false } c) { c.Resume(); i.Status = DownloadStatus.Active; } } catch { }
        Changed?.Invoke();
    }

    public void Cancel(DownloadItem i)
    {
        try { i.Status = DownloadStatus.Cancelled; i.Speed = 0; if (i.Callback is { IsDisposed: false } c) c.Cancel(); } catch { }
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
