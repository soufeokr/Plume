using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// GX Cleaner, à l'image d'Opera GX : taille des fichiers du navigateur dans un cadre octogonal,
/// téléchargements et cookies, niveaux MIN / MED / MAX, « Commencer à nettoyer » et configuration avancée.
/// </summary>
public class CleanerPanel : DockPanel
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    sealed record Category(string Key, string Label, string Detail);

    static readonly Category[] Categories =
    {
        new("cache", "Cache", "Images et fichiers temporaires gardés par les sites. Les pages se rechargeront un peu plus lentement la première fois."),
        new("cookies", "Cookies", "Tu seras déconnecté des sites."),
        new("tabs", "Onglets", "Décharge de la mémoire les onglets en arrière-plan. Ils restent ouverts et se rechargent quand tu cliques dessus."),
        new("history", "Historique de navigation", "La liste des pages visitées."),
        new("downloads", "Téléchargements", "La liste des téléchargements (les fichiers restent sur ton ordinateur)."),
        new("icons", "Icônes de la barre latérale", "Les icônes de sites gardées pour les onglets pas encore ouverts. Elles reviennent à la prochaine visite."),
    };

    static readonly Dictionary<string, string[]> Presets = new()
    {
        ["min"] = new[] { "cache" },
        ["med"] = new[] { "cache", "tabs", "history", "downloads" },
        ["max"] = new[] { "cache", "cookies", "tabs", "history", "downloads", "icons" },
    };

    readonly Func<CoreWebView2Profile?> _profile;
    readonly Func<int> _freeBackgroundTabs;
    readonly Action? _clearDownloadList;
    readonly Func<long>? _downloadsSize;

    readonly Dictionary<string, CheckBox> _toggles = new();
    readonly Dictionary<string, RadioButton> _presetButtons = new();
    readonly TextBlock _filesValue = Ui.Text("–", 44, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _filesUnit = Ui.Text("", 18, "TextMain", head: true, weight: FontWeights.Bold);
    readonly System.Windows.Shapes.Path _warning = Ui.Icon("I_Warn", "IcoSm");
    readonly TextBlock _downloadsValue = Ui.Text("-.- B", 15, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _cookiesValue = Ui.Text("–", 15, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _result = Ui.Text("", 12.5, "TextMain");
    readonly Button _clean;
    readonly CheckBox _siteData;
    readonly CheckBox _forms;
    bool _updatingPreset;

    public CleanerPanel(Func<CoreWebView2Profile?> profile, Func<int> freeBackgroundTabs, Action? clearDownloadList,
                        Func<long>? downloadsSize = null)
    {
        _profile = profile;
        _freeBackgroundTabs = freeBackgroundTabs;
        _clearDownloadList = clearDownloadList;
        _downloadsSize = downloadsSize;

        _siteData = SubToggle("Aussi les données des sites (stockage local, service workers)", "sitedata");
        _forms = SubToggle("Aussi les formulaires enregistrés (saisie automatique)", "forms");

        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
        stack.Children.Add(Summary());

        _clean = new Button { Content = "Commencer à nettoyer", Margin = new Thickness(0, 14, 0, 8) };
        _clean.SetResourceReference(StyleProperty, "GxBigButton");
        _clean.Click += async (_, _) => await CleanAsync();
        stack.Children.Add(_clean);

        _result.TextWrapping = TextWrapping.Wrap;
        _result.TextTrimming = TextTrimming.None;
        _result.Margin = new Thickness(2, 0, 2, 10);
        stack.Children.Add(_result);

        stack.Children.Add(Advanced());

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });
        UpdatePresetButtons();

        IsVisibleChanged += async (_, _) => { if (IsVisible) await RefreshAsync(); };
    }

    // ───────── Haut : octogone, chiffres, MIN / MED / MAX ─────────

    UIElement Summary()
    {
        var title = Ui.Text("FICHIERS DU NAVIGATEUR", 11, "TextDim", head: true, weight: FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var number = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 4) };
        _filesUnit.Margin = new Thickness(6, 0, 0, 7);
        _filesUnit.VerticalAlignment = VerticalAlignment.Bottom;
        number.Children.Add(_filesValue);
        number.Children.Add(_filesUnit);
        _warning.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        _warning.HorizontalAlignment = HorizontalAlignment.Center;
        _warning.Visibility = Visibility.Hidden;
        _warning.ToolTip = "Les fichiers du navigateur prennent de la place : un nettoyage est conseillé.";
        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        inside.Children.Add(title);
        inside.Children.Add(number);
        inside.Children.Add(_warning);
        var octagon = new GxOctagon { Height = 230, Width = 290, HorizontalAlignment = HorizontalAlignment.Center, Child = inside };

        // Téléchargements | Cookies
        var stats = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stats.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = Stat(_downloadsValue, "TÉLÉCHARGEMENTS");
        var sep = new Border { Width = 1, Height = 40, Margin = new Thickness(10, 0, 10, 0) };
        sep.SetResourceReference(Border.BackgroundProperty, "Border");
        var right = Stat(_cookiesValue, "COOKIES");
        Grid.SetColumn(sep, 1);
        Grid.SetColumn(right, 2);
        stats.Children.Add(left);
        stats.Children.Add(sep);
        stats.Children.Add(right);

        // MIN / MED / MAX
        var presets = new Grid { Margin = new Thickness(0, 20, 0, 6) };
        int col = 0;
        foreach (var (key, label) in new[] { ("min", "MIN"), ("med", "MED"), ("max", "MAX") })
        {
            presets.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var button = new RadioButton { Content = label, GroupName = "cleanlevel", HorizontalAlignment = HorizontalAlignment.Center };
            button.SetResourceReference(StyleProperty, "GxOctButton");
            button.ToolTip = key switch
            {
                "min" => "Cache seulement",
                "med" => "Cache, onglets, historique et téléchargements",
                _ => "Tout, y compris les cookies (tu seras déconnecté des sites)",
            };
            var k = key;
            button.Checked += (_, _) => ApplyPreset(k);
            _presetButtons[key] = button;
            Grid.SetColumn(button, col++);
            presets.Children.Add(button);
        }

        var card = new StackPanel();
        card.Children.Add(octagon);
        card.Children.Add(stats);
        card.Children.Add(presets);
        var frame = new Border { Child = card, Padding = new Thickness(14, 20, 14, 18) };
        frame.SetResourceReference(StyleProperty, "GxCard");
        frame.Margin = new Thickness(0);
        return frame;
    }

    static UIElement Stat(TextBlock value, string label)
    {
        value.HorizontalAlignment = HorizontalAlignment.Center;
        var caption = Ui.Text(label, 11, "TextDim", head: true, weight: FontWeights.SemiBold);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        var panel = new StackPanel();
        panel.Children.Add(value);
        panel.Children.Add(caption);
        return panel;
    }

    void ApplyPreset(string key)
    {
        if (_updatingPreset) return;
        var chosen = Presets[key];
        foreach (var (k, toggle) in _toggles) toggle.IsChecked = chosen.Contains(k);
        SaveChoices();
    }

    void UpdatePresetButtons()
    {
        var on = _toggles.Where(t => t.Value.IsChecked == true).Select(t => t.Key).OrderBy(k => k).ToList();
        _updatingPreset = true;
        foreach (var (key, button) in _presetButtons)
            button.IsChecked = Presets[key].OrderBy(k => k).SequenceEqual(on);
        _updatingPreset = false;
        _clean.IsEnabled = on.Count > 0;
    }

    void SaveChoices()
    {
        var s = App.Settings;
        s.CleanerChoices = _toggles.Where(t => t.Value.IsChecked == true).Select(t => t.Key).ToList();
        if (_siteData.IsChecked == true) s.CleanerChoices.Add("sitedata");
        if (_forms.IsChecked == true) s.CleanerChoices.Add("forms");
        s.Save();
        UpdatePresetButtons();
    }

    // ───────── Configuration avancée ─────────

    CheckBox SubToggle(string label, string key)
    {
        var box = new CheckBox { IsChecked = App.Settings.CleanerChoices.Contains(key), Margin = new Thickness(0, 8, 0, 0) };
        box.Content = Gx.Label(label, 12.5, "TextDim", bold: false);
        box.SetResourceReference(StyleProperty, "GxToggle");
        box.Click += (_, _) => SaveChoices();
        return box;
    }

    UIElement Advanced()
    {
        var title = Ui.Text("CONFIGURATION AVANCÉE", 15, "TextMain", head: true, weight: FontWeights.Bold);
        title.Margin = new Thickness(0, 0, 0, 10);
        var list = new StackPanel();
        list.Children.Add(title);

        foreach (var cat in Categories)
        {
            var toggle = Gx.Toggle(App.Settings.CleanerChoices.Contains(cat.Key), _ => SaveChoices());
            toggle.Content = Gx.Label(cat.Label, 13.5, bold: false);
            _toggles[cat.Key] = toggle;

            var details = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(50, 2, 0, 6) };
            var detail = Ui.Text(cat.Detail, 12, "TextDim");
            detail.TextWrapping = TextWrapping.Wrap;
            detail.TextTrimming = TextTrimming.None;
            details.Children.Add(detail);
            if (cat.Key == "cookies") details.Children.Add(_siteData);
            if (cat.Key == "history") details.Children.Add(_forms);
            if (cat.Key == "cache")
            {
                var onExit = new CheckBox { IsChecked = App.Settings.CleanCacheOnExit, Margin = new Thickness(0, 8, 0, 0) };
                onExit.Content = Gx.Label("Nettoyer le cache à chaque fermeture de Plume", 12.5, "TextDim", bold: false);
                onExit.SetResourceReference(StyleProperty, "GxToggle");
                onExit.Click += (_, _) => { App.Settings.CleanCacheOnExit = onExit.IsChecked == true; App.Settings.Save(); };
                details.Children.Add(onExit);
            }

            var arrow = new Button { Width = 26, Height = 26, ToolTip = "Détails", Content = Ui.Icon("I_ChevronDown", "IcoSm") };
            arrow.SetResourceReference(StyleProperty, "FlatButton");
            arrow.Click += (_, _) =>
            {
                bool open = details.Visibility != Visibility.Visible;
                details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                arrow.RenderTransformOrigin = new Point(0.5, 0.5);
                arrow.RenderTransform = new RotateTransform(open ? 180 : 0);
            };

            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(toggle);
            Grid.SetColumn(arrow, 1);
            row.Children.Add(arrow);
            list.Children.Add(row);
            list.Children.Add(details);
        }

        var card = new Border { Child = list };
        card.SetResourceReference(StyleProperty, "GxCard");
        return card;
    }

    // ───────── Mesures ─────────

    static string ProfileFolder => Path.Combine(Settings.Folder, "WebData", "EBWebView", "Default");

    static string[] CacheFolders() =>
        new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" }
            .Select(f => Path.Combine(ProfileFolder, f)).ToArray();

    /// <summary>Taille actuelle du cache sur le disque.</summary>
    public static Task<long> CacheSizeAsync() => Task.Run(() => CacheFolders().Sum(DirSize));

    static long DirSize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(path).EnumerateFiles("*", options).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    static (string Value, string Unit) Split(long bytes)
    {
        double v = bytes;
        string[] units = { "B", "KB", "MB", "GB" };
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return (v.ToString(v >= 100 || i == 0 ? "0" : "0.#", Inv), units[i]);
    }

    async Task RefreshAsync()
    {
        try
        {
            long files = await Task.Run(() => DirSize(ProfileFolder) + DirSize(Path.Combine(Settings.Folder, "icons")));
            long cache = await CacheSizeAsync();
            var (value, unit) = Split(files);
            _filesValue.Text = value;
            _filesUnit.Text = unit;
            _warning.Visibility = cache > 100L * 1024 * 1024 ? Visibility.Visible : Visibility.Hidden;

            long downloads = _downloadsSize?.Invoke() ?? 0;
            var (dv, du) = Split(downloads);
            _downloadsValue.Text = downloads > 0 ? dv + " " + du : "-.- B";

            var profile = _profile();
            if (profile != null)
            {
                var cookies = await profile.CookieManager.GetCookiesAsync("");
                _cookiesValue.Text = cookies.Count.ToString(Inv);
            }
        }
        catch { /* mesure impossible pour l'instant */ }
    }

    // ───────── Nettoyage ─────────

    async Task CleanAsync()
    {
        var profile = _profile();
        _clean.IsEnabled = false;
        _result.Text = "Nettoyage en cours…";
        try
        {
            bool On(string key) => _toggles.TryGetValue(key, out var t) && t.IsChecked == true;
            long before = await CacheSizeAsync();

            var kinds = (CoreWebView2BrowsingDataKinds)0;
            if (On("cache")) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
            if (On("cookies")) kinds |= CoreWebView2BrowsingDataKinds.Cookies;
            if (On("cookies") && _siteData.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.AllDomStorage | CoreWebView2BrowsingDataKinds.ServiceWorkers;
            if (On("history")) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
            if (On("history") && _forms.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
            if (On("downloads")) kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;

            if (profile != null && (int)kinds != 0) await profile.ClearBrowsingDataAsync(kinds);
            if (On("downloads")) _clearDownloadList?.Invoke();
            if (On("icons")) Storage.ClearSiteIcons();
            if (On("history")) HistoryStore.Clear();
            int freed = On("tabs") ? _freeBackgroundTabs() : 0;

            long after = await CacheSizeAsync();
            var parts = new List<string>();
            if (before > after) parts.Add($"{Ui.Size(before - after)} de cache libérés");
            if (freed > 0) parts.Add($"{freed} onglet{(freed > 1 ? "s" : "")} déchargé{(freed > 1 ? "s" : "")}");
            _result.Text = parts.Count > 0 ? "✓ " + string.Join(" · ", parts) : "✓ Nettoyage terminé";
            await RefreshAsync();
        }
        catch (Exception ex) { _result.Text = "Impossible de nettoyer : " + ex.Message; }
        finally { _clean.IsEnabled = _toggles.Values.Any(t => t.IsChecked == true); }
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
