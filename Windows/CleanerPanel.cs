using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>GX Cleaner : supprime cache, cookies, historique… et libère la mémoire des onglets cachés.</summary>
public class CleanerPanel : DockPanel
{
    sealed record Category(string Label, string Hint, CoreWebView2BrowsingDataKinds Kinds, bool Default, bool ShowSize);

    static readonly Category[] Categories =
    {
        new("Cache", "Images et fichiers temporaires des sites", CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage, true, true),
        new("Historique de navigation", "Les pages visitées", CoreWebView2BrowsingDataKinds.BrowsingHistory, true, false),
        new("Historique des téléchargements", "La liste (pas les fichiers)", CoreWebView2BrowsingDataKinds.DownloadHistory, true, false),
        new("Cookies", "Attention : tu seras déconnecté des sites", CoreWebView2BrowsingDataKinds.Cookies, false, false),
        new("Données des sites", "Stockage local, bases de données, service workers", CoreWebView2BrowsingDataKinds.AllDomStorage | CoreWebView2BrowsingDataKinds.ServiceWorkers, false, false),
        new("Formulaires et mots de passe", "Saisie automatique enregistrée", CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave, false, false),
    };

    readonly Func<CoreWebView2Profile?> _profile;
    readonly Func<int> _freeBackgroundTabs;
    readonly Action? _clearDownloadList;
    readonly Dictionary<Category, CheckBox> _boxes = new();
    readonly TextBlock _cacheSize = Ui.Text("", 11.5, "TextDim");
    readonly TextBlock _result = Ui.Text("", 12.5, "TextMain");
    readonly Button _clean;
    CheckBox? _freeTabs;

    public CleanerPanel(Func<CoreWebView2Profile?> profile, Func<int> freeBackgroundTabs, Action? clearDownloadList)
    {
        _profile = profile;
        _freeBackgroundTabs = freeBackgroundTabs;
        _clearDownloadList = clearDownloadList;

        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        sizeRow.Children.Add(Ui.Text("Cache actuel : ", 12.5, "TextDim"));
        sizeRow.Children.Add(_cacheSize);
        stack.Children.Add(sizeRow);

        var list = new StackPanel();
        foreach (var cat in Categories)
        {
            var box = Ui.Switch(cat.Label, cat.Default, _ => { });
            _boxes[cat] = box;
            list.Children.Add(box);
            var hint = new TextBlock { Text = cat.Hint };
            hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
            hint.Margin = new Thickness(0, -4, 0, 4);
            list.Children.Add(hint);
        }
        _freeTabs = Ui.Switch("Libérer les onglets cachés", true, _ => { });
        list.Children.Add(_freeTabs);
        var tabHint = new TextBlock { Text = "Décharge de la mémoire les onglets en arrière-plan (ils se rechargent au clic)" };
        tabHint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        tabHint.Margin = new Thickness(0, -4, 0, 4);
        list.Children.Add(tabHint);
        stack.Children.Add(Ui.Card(list));

        _clean = Ui.TextButton("NETTOYER", "AccentButton", async (_, _) => await CleanAsync());
        _clean.Margin = new Thickness(0, 4, 0, 10);
        stack.Children.Add(_clean);
        _result.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(_result);

        stack.Children.Add(Ui.Switch("Nettoyer le cache à la fermeture", App.Settings.CleanCacheOnExit, on =>
        {
            App.Settings.CleanCacheOnExit = on;
            App.Settings.Save();
        }));

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });

        IsVisibleChanged += async (_, _) => { if (IsVisible) await RefreshSizeAsync(); };
    }

    static string[] CacheFolders() =>
        new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" }
            .Select(f => Path.Combine(Settings.Folder, "WebData", "EBWebView", "Default", f)).ToArray();

    /// <summary>Taille actuelle du cache sur le disque.</summary>
    public static Task<long> CacheSizeAsync() => Task.Run(() => CacheFolders().Sum(DirSize));

    static long DirSize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    async Task RefreshSizeAsync() => _cacheSize.Text = Ui.Size(await CacheSizeAsync());

    async Task CleanAsync()
    {
        var profile = _profile();
        _clean.IsEnabled = false;
        _result.Text = "Nettoyage en cours…";
        try
        {
            long before = await CacheSizeAsync();
            var kinds = (CoreWebView2BrowsingDataKinds)0;
            foreach (var (cat, box) in _boxes)
                if (box.IsChecked == true) kinds |= cat.Kinds;

            if (profile != null && (int)kinds != 0)
                await profile.ClearBrowsingDataAsync(kinds);
            if (_boxes.First(b => b.Key.Kinds.HasFlag(CoreWebView2BrowsingDataKinds.DownloadHistory)).Value.IsChecked == true)
                _clearDownloadList?.Invoke();

            int freed = _freeTabs?.IsChecked == true ? _freeBackgroundTabs() : 0;
            long after = await CacheSizeAsync();

            var parts = new List<string>();
            if (before > after) parts.Add($"{Ui.Size(before - after)} de cache libérés");
            if (freed > 0) parts.Add($"{freed} onglet{(freed > 1 ? "s" : "")} déchargé{(freed > 1 ? "s" : "")}");
            _result.Text = parts.Count > 0 ? "✓ " + string.Join(" · ", parts) : "✓ Terminé";
            await RefreshSizeAsync();
        }
        catch (Exception ex) { _result.Text = "Impossible de nettoyer : " + ex.Message; }
        finally { _clean.IsEnabled = true; }
    }

    /// <summary>Utilisé à la fermeture de Plume si « Nettoyer le cache à la fermeture » est activé.</summary>
    public static async Task CleanCacheOnlyAsync(CoreWebView2Profile? profile)
    {
        if (profile == null) return;
        try
        {
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
        }
        catch { }
    }
}
