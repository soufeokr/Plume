using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>Page d'un panneau latéral (Music Player, messageries) avec le moteur Chromium.</summary>
public sealed class CefSitePanel : DockPanel
{
    readonly Grid _body = new();
    readonly Action<string> _openTab;
    ChromiumWebBrowser? _page;
    readonly bool _media;

    public ChromiumWebBrowser? Page => _page;
    public event Action<string>? TitleChanged;

    public CefSitePanel(Action<string> openTab, bool media)
    {
        _openTab = openTab;
        _media = media;
        SetResourceReference(BackgroundProperty, "BgDeep");
        Children.Add(_body);
    }

    public void Show(string url)
    {
        if (_page != null) { if (!SameSite(_page.Address, url)) _page.LoadUrl(url); return; }
        _page = new ChromiumWebBrowser { Address = url };
        _page.RequestHandler = new PlumeRequestHandler();
        _page.LifeSpanHandler = new PlumeLifeSpanHandler(u => Dispatcher.BeginInvoke(() => _openTab(u)));
        _page.TitleChanged += (_, e) => TitleChanged?.Invoke(e.NewValue as string ?? "");
        if (_media)
            _page.IsBrowserInitializedChanged += async (_, _) =>
            {
                if (_page?.IsBrowserInitialized != true) return;
                // Commandes Media Session (lecture, suivant…) disponibles dès le début de chaque page
                using var client = _page.GetDevToolsClient();
                await client.ExecuteDevToolsMethodAsync("Page.addScriptToEvaluateOnNewDocument",
                    new Dictionary<string, object> { ["source"] = MediaScripts.MediaSession });
                _page.Reload();
            };
        _body.Children.Add(_page);
    }

    static bool SameSite(string? a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && x.Host == y.Host;

    public void Close()
    {
        if (_page == null) return;
        _body.Children.Remove(_page);
        _page.Dispose();
        _page = null;
    }

    public async Task<string> EvalAsync(string script)
    {
        if (_page?.IsBrowserInitialized != true) return "";
        try
        {
            var r = await _page.EvaluateScriptAsync(script);
            return r.Success ? r.Result?.ToString() ?? "" : "";
        }
        catch { return ""; }
    }
}

/// <summary>Liste des téléchargements de Plume Chromium.</summary>
public sealed class CefDownloadsPanel : DockPanel
{
    readonly StackPanel _list = new() { Margin = new Thickness(10) };
    readonly Dictionary<string, (TextBlock Name, TextBlock State)> _rows = new();

    public CefDownloadsPanel()
    {
        var open = Ui.TextButton("Ouvrir le dossier Téléchargements", "GhostButton", (_, _) => OpenInExplorer(Native.DownloadsFolder()));
        open.Margin = new Thickness(10, 10, 10, 0);
        DockPanel.SetDock(open, Dock.Top);
        Children.Add(open);
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        _list.Children.Add(Ui.Text("Aucun téléchargement pour l'instant.", 12.5, "TextDim"));
    }

    public void Update(string path, long received)
    {
        if (path == "") return;
        if (!_rows.TryGetValue(path, out var row))
        {
            if (_rows.Count == 0) _list.Children.Clear();
            var name = Ui.Text(Path.GetFileName(path), 13);
            var state = Ui.Text("", 11.5, "TextDim");
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(name);
            stack.Children.Add(state);
            var button = new Button { Content = stack, Padding = new Thickness(8), HorizontalContentAlignment = HorizontalAlignment.Left };
            button.SetResourceReference(StyleProperty, "TextButton");
            button.Click += (_, _) => { try { if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { } };
            _list.Children.Insert(0, button);
            _rows[path] = row = (name, state);
        }
        row.State.Text = received < 0 ? "Terminé · clic pour ouvrir" : "En cours · " + Ui.Size(received);
    }

    public static void OpenInExplorer(string folder)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); } catch { }
    }
}

/// <summary>Historique (Ctrl+H) avec recherche.</summary>
public sealed class CefHistoryPanel : DockPanel
{
    readonly TextBox _search = new();
    readonly StackPanel _list = new() { Margin = new Thickness(6) };
    readonly Action<string> _open;

    public CefHistoryPanel(Action<string> open)
    {
        _open = open;
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        _search.Padding = new Thickness(12, 0, 12, 0);
        _search.TextChanged += (_, _) => Render();
        var frame = new Border { Height = 36, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = _search, Margin = new Thickness(10) };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        DockPanel.SetDock(frame, Dock.Top);
        Children.Add(frame);
        var clear = Ui.TextButton("Effacer l'historique", "GhostButton", (_, _) => { History.Clear(); Render(); });
        clear.Margin = new Thickness(10, 0, 10, 10);
        DockPanel.SetDock(clear, Dock.Bottom);
        Children.Add(clear);
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(); };
    }

    void Render()
    {
        _list.Children.Clear();
        var q = _search.Text.Trim();
        string day = "";
        foreach (var e in History.Items.Where(e => q == "" || e.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                                   || e.Url.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(300))
        {
            var d = e.At.Date == DateTime.Today ? "Aujourd'hui" : e.At.Date == DateTime.Today.AddDays(-1) ? "Hier" : e.At.ToString("dddd d MMMM", CultureInfo.GetCultureInfo("fr-FR"));
            if (d != day)
            {
                day = d;
                var header = Ui.Text(d, 12, "Accent", head: true, weight: FontWeights.SemiBold);
                header.Margin = new Thickness(8, 10, 0, 4);
                _list.Children.Add(header);
            }
            var stack = new StackPanel();
            stack.Children.Add(Ui.Text(e.Title == "" ? e.Url : e.Title, 13));
            stack.Children.Add(Ui.Text(e.At.ToString("HH:mm") + " · " + e.Url, 11, "TextDim"));
            var b = new Button { Content = stack, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            b.SetResourceReference(StyleProperty, "TextButton");
            var url = e.Url;
            b.Click += (_, _) => _open(url);
            _list.Children.Add(b);
        }
    }
}

/// <summary>
/// GX Control pour Plume Chromium : limiteurs de RAM, de réseau et de CPU, et Hot Tabs Killer.
/// Les mesures portent sur tous les processus de Plume Chromium (même programme).
/// </summary>
public sealed class CefControlPanel : DockPanel
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly (string Label, int KBps)[] Presets =
    {
        ("0.5 MB/s - 4 Mbps", 512), ("1 MB/s - 8 Mbps", 1024), ("2 MB/s - 16 Mbps", 2048), ("5 MB/s - 40 Mbps", 5120),
        ("10 MB/s - 80 Mbps", 10240), ("25 MB/s - 200 Mbps", 25600), ("50 MB/s - 400 Mbps", 51200),
    };

    readonly Func<IReadOnlyList<CefTab>> _tabs;
    readonly Action<CefTab> _close;
    readonly Action _applyNetwork;
    readonly GxGauge _gauge = new() { Width = 250, Height = 250, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 10) };
    readonly TextBlock _down = Ui.Text("0.0 KB/s", 12, "TextDim", head: true);
    readonly TextBlock _up = Ui.Text("0.0 KB/s", 12, "TextDim", head: true);
    readonly TextBlock _cpuNow = Ui.Text("", 12, "TextDim", head: true);
    readonly StackPanel _tabList = new();
    readonly double _totalGb;

    public CefControlPanel(Func<IReadOnlyList<CefTab>> tabs, Action<CefTab> close, Action applyNetwork)
    {
        _tabs = tabs;
        _close = close;
        _applyNetwork = applyNetwork;
        var s = App.Settings;
        double total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024.0 / 1024 / 1024;
        _totalGb = total > 0 ? total : 16;
        _gauge.Max = Math.Max(2, Math.Ceiling(_totalGb / 2) * 2);

        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

        // Limiteur de RAM
        var ramToggle = Gx.Toggle(s.RamLimiter, on => { s.RamLimiter = on; s.Save(); });
        var (ramSlider, _) = Gx.ValueSlider(0.5, Math.Max(1, Math.Floor(_totalGb * 2) / 2), 0.5, s.RamLimitMb / 1024.0,
            v => v.ToString("0.0", Inv), v => s.RamLimitMb = (int)Math.Round(v * 1024), s.Save);
        var hard = Gx.Toggle(s.RamHardLimit, on => { s.RamHardLimit = on; s.Save(); });
        var hardRow = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        hardRow.Children.Add(Gx.Label("LIMITE MATÉRIELLE"));
        hard.HorizontalAlignment = HorizontalAlignment.Right;
        hardRow.Children.Add(hard);
        var ramTitle = Gx.Label("Limite de mémoire (Go)");
        ramTitle.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(Gx.Card(Gx.Header("Limiteur de RAM", "I_Ram", "Au-delà de la limite, Plume libère les onglets cachés les plus anciens.", ramToggle),
            _gauge, ramTitle, ramSlider, hardRow, Ui.Text("La limite de mémoire ne sera pas dépassée.", 12, "TextDim")));

        // Limiteur de réseau
        var combo = new ComboBox { Margin = new Thickness(0, 16, 0, 0) };
        combo.SetResourceReference(StyleProperty, "GxCombo");
        foreach (var p in Presets) combo.Items.Add(p.Label);
        combo.SelectedIndex = Array.FindIndex(Presets, p => p.KBps >= s.NetworkLimitKBps) is var i and >= 0 ? i : Presets.Length - 1;
        combo.IsEnabled = s.NetworkLimiter;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { s.NetworkLimitKBps = Presets[combo.SelectedIndex].KBps; s.Save(); _applyNetwork(); } };
        var netToggle = Gx.Toggle(s.NetworkLimiter, on =>
        {
            s.NetworkLimiter = on;
            combo.IsEnabled = on;
            if (on && combo.SelectedIndex >= 0) s.NetworkLimitKBps = Presets[combo.SelectedIndex].KBps;
            s.Save();
            _applyNetwork();
        });
        var columns = new UniformGrid { Columns = 2, Margin = new Thickness(0, 16, 0, 0) };
        columns.Children.Add(Metric("Télécharger", _down));
        columns.Children.Add(Metric("Envoyer", _up));
        stack.Children.Add(Gx.Card(Gx.Header("Limiteur de réseau", "I_Wifi", "Limite le débit de chaque page. Les chiffres affichés sont le trafic de tout l'ordinateur.", netToggle), columns, combo));

        // Hot Tabs Killer
        var cpu = Segment("CPU", s.HotTabsSort != "ram");
        var ram = Segment("RAM", s.HotTabsSort == "ram");
        cpu.Checked += (_, _) => { s.HotTabsSort = "cpu"; s.Save(); };
        ram.Checked += (_, _) => { s.HotTabsSort = "ram"; s.Save(); };
        var seg = new UniformGrid { Columns = 2 };
        seg.Children.Add(cpu);
        seg.Children.Add(ram);
        var segFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = seg, Margin = new Thickness(0, 16, 0, 12) };
        segFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        segFrame.SetResourceReference(Border.BackgroundProperty, "BgDeep");
        var listFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = _tabList };
        listFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        listFrame.SetResourceReference(Border.BackgroundProperty, "BgDeep");
        stack.Children.Add(Gx.Card(Gx.Header("Hot Tabs Killer", "I_Flame", "Les onglets qui utilisent le plus de processeur ou de mémoire (JavaScript). Survole un onglet pour le libérer ou le fermer."), segFrame, listFrame));

        // Limiteur de CPU
        var cpuToggle = Gx.Toggle(s.CpuLimiter, on => { s.CpuLimiter = on; s.Save(); });
        var (cpuSlider, _) = Gx.ValueSlider(10, 100, 5, s.CpuLimitPercent, v => v.ToString("0", Inv), v => s.CpuLimitPercent = (int)v, s.Save);
        var cpuTitle = Gx.Label("Limite d'utilisation du CPU (%)");
        cpuTitle.Margin = new Thickness(0, 16, 0, 0);
        _cpuNow.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(Gx.Card(Gx.Header("Limiteur de CPU", "I_Cpu", "Plafonne le processeur utilisé par Plume Chromium.", cpuToggle), cpuTitle, cpuSlider, _cpuNow));

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });
    }

    static UIElement Metric(string label, TextBlock value)
    {
        var p = new StackPanel();
        p.Children.Add(Gx.Label(label, 14));
        p.Children.Add(value);
        return p;
    }

    static RadioButton Segment(string text, bool on)
    {
        var b = new RadioButton { Content = text, IsChecked = on, GroupName = "cefhot" };
        b.SetResourceReference(StyleProperty, "GxSegment");
        return b;
    }

    static string Rate(double bytes)
    {
        double kb = bytes / 1024;
        return kb >= 1024 ? (kb / 1024).ToString("0.0", Inv) + " MB/s" : kb.ToString("0.0", Inv) + " KB/s";
    }

    public async Task UpdateAsync(CefEngine.Snapshot snap)
    {
        var s = App.Settings;
        _gauge.Value = snap.Memory / 1024.0 / 1024 / 1024;
        _gauge.Limit = s.RamLimitMb / 1024.0;
        _gauge.Active = s.RamLimiter;
        _gauge.Refresh();
        _down.Text = Rate(snap.Down);
        _up.Text = Rate(snap.Up);
        _cpuNow.Text = $"Utilisation actuelle : {snap.Cpu:0} %" + (s.CpuLimiter ? $" · plafond appliqué à {snap.Capped} processus" : "");

        // Hot Tabs Killer : mesures de chaque page chargée
        var rows = new List<(CefTab Tab, long Mem, double Cpu)>();
        foreach (var tab in _tabs().Where(t => t.IsLoaded))
        {
            var (mem, cpu) = await tab.MetricsAsync();
            rows.Add((tab, mem, cpu));
        }
        bool byRam = s.HotTabsSort == "ram";
        _tabList.Children.Clear();
        foreach (var (tab, mem, cpu) in (byRam ? rows.OrderByDescending(r => r.Mem) : rows.OrderByDescending(r => r.Cpu)).Take(8))
        {
            var t = tab;
            var row = new Grid { Height = 38, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Image { Source = t.Favicon, Width = 16, Height = 16, Margin = new Thickness(12, 0, 10, 0) };
            var name = Ui.Text(Uri.TryCreate(t.Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : t.Title, 13);
            var value = Ui.Text(byRam ? Ui.Size(mem) : $"{cpu:0} %", 11.5, "TextDim");
            value.Margin = new Thickness(8, 0, 12, 0);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0) };
            var free = Ui.IconButton("I_Eco", "Libérer l'onglet", (_, _) => t.Unload(), 26);
            free.IsEnabled = !t.IsActive;
            actions.Children.Add(free);
            actions.Children.Add(Ui.IconButton("I_Close", "Fermer l'onglet", (_, _) => _close(t), 26));
            row.MouseEnter += (_, _) => { actions.Visibility = Visibility.Visible; row.SetResourceReference(Panel.BackgroundProperty, "BgHover"); };
            row.MouseLeave += (_, _) => { actions.Visibility = Visibility.Collapsed; row.Background = Brushes.Transparent; };
            Grid.SetColumn(name, 1); Grid.SetColumn(value, 2); Grid.SetColumn(actions, 3);
            row.Children.Add(icon); row.Children.Add(name); row.Children.Add(value); row.Children.Add(actions);
            _tabList.Children.Add(row);
        }
        if (_tabList.Children.Count == 0)
        {
            var none = Ui.Text("Aucun onglet chargé.", 12.5, "TextDim");
            none.Margin = new Thickness(12, 10, 12, 10);
            _tabList.Children.Add(none);
        }
    }
}

/// <summary>GX Cleaner pour Plume Chromium.</summary>
public sealed class CefCleanerPanel : DockPanel
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly (string Key, string Label, string Detail)[] Categories =
    {
        ("cache", "Cache", "Images et fichiers temporaires gardés par les sites."),
        ("cookies", "Cookies", "Tu seras déconnecté des sites."),
        ("tabs", "Onglets", "Libère la mémoire des onglets en arrière-plan (ils restent ouverts)."),
        ("history", "Historique de navigation", "La liste des pages visitées."),
        ("icons", "Icônes de la barre latérale", "Les icônes de sites gardées sur le disque."),
    };
    static readonly Dictionary<string, string[]> Presets = new()
    {
        ["min"] = new[] { "cache" },
        ["med"] = new[] { "cache", "tabs", "history" },
        ["max"] = new[] { "cache", "cookies", "tabs", "history", "icons" },
    };

    readonly Func<IReadOnlyList<CefTab>> _tabs;
    readonly Dictionary<string, CheckBox> _toggles = new();
    readonly TextBlock _files = Ui.Text("–", 44, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _cookies = Ui.Text("–", 15, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _history = Ui.Text("–", 15, "TextMain", head: true, weight: FontWeights.Bold);
    readonly TextBlock _result = Ui.Text("", 12.5);

    static string Root => Path.Combine(Settings.Folder, "Chromium");

    public CefCleanerPanel(Func<IReadOnlyList<CefTab>> tabs)
    {
        _tabs = tabs;
        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

        var inside = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text("FICHIERS DU NAVIGATEUR", 11, "TextDim", head: true, weight: FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _files.HorizontalAlignment = HorizontalAlignment.Center;
        inside.Children.Add(title);
        inside.Children.Add(_files);
        var octagon = new GxOctagon { Height = 230, Width = 290, HorizontalAlignment = HorizontalAlignment.Center, Child = inside };
        var stats = new UniformGrid { Columns = 2, Margin = new Thickness(0, 16, 0, 0) };
        stats.Children.Add(Stat(_history, "HISTORIQUE"));
        stats.Children.Add(Stat(_cookies, "COOKIES"));
        var presets = new UniformGrid { Columns = 3, Margin = new Thickness(0, 20, 0, 6) };
        foreach (var (key, label) in new[] { ("min", "MIN"), ("med", "MED"), ("max", "MAX") })
        {
            var b = new RadioButton { Content = label, GroupName = "cefclean", HorizontalAlignment = HorizontalAlignment.Center };
            b.SetResourceReference(StyleProperty, "GxOctButton");
            var k = key;
            b.Checked += (_, _) => { foreach (var (c, t) in _toggles) t.IsChecked = Presets[k].Contains(c); Save(); };
            presets.Children.Add(b);
        }
        var summary = new StackPanel();
        summary.Children.Add(octagon);
        summary.Children.Add(stats);
        summary.Children.Add(presets);
        var card = new Border { Child = summary, Padding = new Thickness(14, 20, 14, 18) };
        card.SetResourceReference(StyleProperty, "GxCard");
        stack.Children.Add(card);

        var clean = new Button { Content = "Commencer à nettoyer", Margin = new Thickness(0, 14, 0, 8) };
        clean.SetResourceReference(StyleProperty, "GxBigButton");
        clean.Click += async (_, _) => await CleanAsync();
        stack.Children.Add(clean);
        _result.TextWrapping = TextWrapping.Wrap;
        stack.Children.Add(_result);

        var adv = new StackPanel();
        adv.Children.Add(Gx.Label("CONFIGURATION AVANCÉE", 15));
        foreach (var (key, label, detail) in Categories)
        {
            var t = Gx.Toggle(App.Settings.CleanerChoices.Contains(key), _ => Save());
            t.Content = Gx.Label(label, 13.5, bold: false);
            t.ToolTip = detail;
            t.Margin = new Thickness(0, 10, 0, 0);
            _toggles[key] = t;
            adv.Children.Add(t);
        }
        var advCard = new Border { Child = adv, Margin = new Thickness(0, 10, 0, 0) };
        advCard.SetResourceReference(StyleProperty, "GxCard");
        stack.Children.Add(advCard);

        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });
        IsVisibleChanged += async (_, _) => { if (IsVisible) await RefreshAsync(); };
    }

    static UIElement Stat(TextBlock value, string label)
    {
        value.HorizontalAlignment = HorizontalAlignment.Center;
        var caption = Ui.Text(label, 11, "TextDim", head: true, weight: FontWeights.SemiBold);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        var p = new StackPanel();
        p.Children.Add(value);
        p.Children.Add(caption);
        return p;
    }

    void Save()
    {
        App.Settings.CleanerChoices = _toggles.Where(t => t.Value.IsChecked == true).Select(t => t.Key).ToList();
        App.Settings.Save();
    }

    static long DirSize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(path).EnumerateFiles("*", o).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    async Task RefreshAsync()
    {
        long size = await Task.Run(() => DirSize(Root));
        _files.Text = Ui.Size(size);
        _history.Text = History.Items.Count.ToString(Inv);
        try
        {
            var cookies = await Cef.GetGlobalCookieManager().VisitAllCookiesAsync();
            _cookies.Text = cookies.Count.ToString(Inv);
        }
        catch { _cookies.Text = "–"; }
    }

    async Task CleanAsync()
    {
        bool On(string k) => _toggles[k].IsChecked == true;
        long before = await Task.Run(() => DirSize(Path.Combine(Root, "Default", "Cache")));
        var parts = new List<string>();
        if (On("cache"))
        {
            var tab = _tabs().FirstOrDefault(t => t.IsLoaded);
            if (tab != null) await tab.ClearCacheAsync();
            long after = await Task.Run(() => DirSize(Path.Combine(Root, "Default", "Cache")));
            parts.Add(before > after ? $"{Ui.Size(before - after)} de cache libérés" : "cache vidé");
        }
        if (On("cookies")) { await Cef.GetGlobalCookieManager().DeleteCookiesAsync("", ""); parts.Add("cookies effacés"); }
        if (On("history")) { History.Clear(); parts.Add("historique effacé"); }
        if (On("icons")) Storage.ClearSiteIcons();
        if (On("tabs"))
        {
            int n = 0;
            foreach (var t in _tabs().Where(t => !t.IsActive && t.IsLoaded).ToList()) { t.Unload(); n++; }
            if (n > 0) parts.Add($"{n} onglet(s) libéré(s)");
        }
        _result.Text = "✓ " + (parts.Count > 0 ? string.Join(" · ", parts) : "Nettoyage terminé");
        await RefreshAsync();
    }
}

/// <summary>Mesures et limiteurs de GX Control (tous les processus de Plume Chromium).</summary>
public sealed class CefEngine
{
    public sealed record Snapshot(long Memory, double Cpu, double Down, double Up, int Capped);

    readonly Func<IReadOnlyList<CefTab>> _tabs;
    readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Dictionary<int, TimeSpan> _cpu = new();
    DateTime _last = DateTime.UtcNow;
    long _rx, _tx;
    public Snapshot? Last { get; private set; }
    public event Action<Snapshot>? Updated;

    public CefEngine(Func<IReadOnlyList<CefTab>> tabs)
    {
        _tabs = tabs;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    void Tick()
    {
        var now = DateTime.UtcNow;
        double elapsed = Math.Max(0.5, (now - _last).TotalSeconds);
        _last = now;
        long memory = 0;
        double cpuSeconds = 0;
        var pids = new List<int>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "PlumeChromium")))
        {
            try
            {
                memory += p.WorkingSet64;
                pids.Add(p.Id);
                var total = p.TotalProcessorTime;
                if (_cpu.TryGetValue(p.Id, out var before)) cpuSeconds += (total - before).TotalSeconds;
                _cpu[p.Id] = total;
            }
            catch { }
            finally { p.Dispose(); }
        }
        foreach (var gone in _cpu.Keys.Where(k => !pids.Contains(k)).ToList()) _cpu.Remove(gone);
        double cpu = Math.Clamp(cpuSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100);

        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                var st = nic.GetIPv4Statistics();
                rx += st.BytesReceived;
                tx += st.BytesSent;
            }
        }
        catch { }
        double down = _rx == 0 ? 0 : Math.Max(0, rx - _rx) / elapsed, up = _tx == 0 ? 0 : Math.Max(0, tx - _tx) / elapsed;
        _rx = rx; _tx = tx;

        var s = App.Settings;
        int capped = s.CpuLimiter ? Native.SetCpuLimit(s.CpuLimitPercent, pids) : Native.SetCpuLimit(100, pids);

        // Limiteur de RAM : on libère l'onglet caché le plus ancien (tous, avec la limite matérielle)
        if (s.RamLimiter && memory > s.RamLimitMb * 1024L * 1024L)
        {
            var victims = _tabs().Where(t => !t.IsActive && t.IsLoaded).OrderBy(t => t.LastActive).ToList();
            foreach (var v in victims) { v.Unload(); if (!s.RamHardLimit) break; }
        }

        Last = new Snapshot(memory, cpu, down, up, capped);
        Updated?.Invoke(Last);
    }
}
