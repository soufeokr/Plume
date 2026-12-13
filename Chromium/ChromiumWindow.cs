using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>Un onglet : sa page (moteur Chromium) et son en-tête dans la rangée du haut.</summary>
public sealed class CefTab
{
    public ChromiumWebBrowser Browser { get; }
    public Border Header { get; }
    public string Url => Browser.Address ?? "";
    public string Title { get; private set; } = "Nouvel onglet";
    public int Blocked { get; set; }

    readonly TextBlock _title;
    readonly Image _icon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _close;
    string _iconHost = "";
    static readonly HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    public event Action<CefTab>? Changed;

    public CefTab(string url, Action<CefTab> select, Action<CefTab> close, Action<string> openTab, Action<CefTab> blocked)
    {
        Browser = new ChromiumWebBrowser { Address = url };
        Browser.RequestHandler = new PlumeRequestHandler(_ => Application.Current?.Dispatcher.BeginInvoke(() => blocked(this)));
        Browser.LifeSpanHandler = new PlumeLifeSpanHandler(u => Application.Current?.Dispatcher.BeginInvoke(() => openTab(u)));
        Browser.DownloadHandler = CefSharp.Fluent.DownloadHandler.UseFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads");
        Browser.TitleChanged += (_, e) => { Title = e.NewValue as string ?? Title; _title.Text = Title; Header.ToolTip = Title; Changed?.Invoke(this); };
        Browser.AddressChanged += (_, _) => { LoadIcon(); Changed?.Invoke(this); };
        Browser.LoadingStateChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(this));

        _title = UiKit.Text(Title, 12.5);
        _close = UiKit.Glyph("", "Fermer l'onglet (Ctrl+W)", () => close(this), 22, 9);
        var row = new DockPanel { Margin = new Thickness(10, 0, 4, 0) };
        DockPanel.SetDock(_close, Dock.Right);
        row.Children.Add(_close);
        row.Children.Add(_icon);
        row.Children.Add(_title);
        Header = new Border
        {
            Width = 210, Height = 32, Margin = new Thickness(2, 4, 2, 4), CornerRadius = new CornerRadius(8),
            Child = row, Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
        };
        WindowChrome.SetIsHitTestVisibleInChrome(Header, true);
        Header.MouseLeftButtonDown += (_, e) => { select(this); e.Handled = true; };
        Header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) close(this); };
        SetActive(false);
    }

    public void SetActive(bool active)
    {
        Header.SetResourceReference(Border.BackgroundProperty, active ? "BgHover" : "BgDeep");
        Header.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : "BgDeep");
        Browser.Visibility = active ? Visibility.Visible : Visibility.Hidden;
    }

    async void LoadIcon()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Host == _iconHost) return;
        _iconHost = uri.Host;
        _icon.Source = null;
        try
        {
            var bytes = await IconHttp.GetByteArrayAsync(new Uri(uri, "/favicon.ico"));
            if (_iconHost != uri.Host) return;
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            _icon.Source = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        }
        catch { }
    }
}

/// <summary>
/// Fenêtre de Plume Chromium, disposition d'Opera GX : onglets en haut, barre d'adresse, barre latérale à gauche
/// (Music Player, messageries) dont les panneaux s'ouvrent sur toute la hauteur contre la barre.
/// </summary>
public sealed class ChromiumWindow : Window
{
    static readonly (string Key, string Name, string Url)[] MusicServices =
    {
        ("spotify", "Spotify", "https://open.spotify.com/"),
        ("apple", "Apple Music", "https://music.apple.com/"),
        ("youtube", "YouTube Music", "https://music.youtube.com/"),
        ("deezer", "Deezer", "https://www.deezer.com/"),
        ("tidal", "Tidal", "https://listen.tidal.com/"),
        ("soundcloud", "SoundCloud", "https://soundcloud.com/"),
    };

    static readonly (string Key, string Name, string Url, string Glyph)[] Messengers =
    {
        ("whatsapp", "WhatsApp", "https://web.whatsapp.com/", "W"),
        ("discord", "Discord", "https://discord.com/app", "D"),
        ("telegram", "Telegram", "https://web.telegram.org/a/", "T"),
        ("messenger", "Messenger", "https://www.messenger.com/", "M"),
        ("instagram", "Instagram", "https://www.instagram.com/direct/inbox/", "I"),
        ("x", "X", "https://x.com/", "X"),
        ("bluesky", "Bluesky", "https://bsky.app/", "B"),
        ("twitch", "Twitch", "https://www.twitch.tv/", "T"),
        ("slack", "Slack", "https://app.slack.com/client", "S"),
    };

    static string SessionFile => Path.Combine(Settings.Folder, "chromium-session.json");

    readonly List<CefTab> _tabs = new();
    CefTab? _active;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer _tabScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Grid _pages = new();
    readonly TextBox _address = new();
    readonly TextBlock _shield = UiKit.Text("", 11.5, "TextDim");
    readonly Button _back, _forward, _reload;

    // Panneau latéral (Music Player, messageries)
    readonly Border _panel = new() { Width = 440, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0, 0, 1, 0) };
    readonly Dictionary<string, ChromiumWebBrowser> _panelPages = new();
    readonly TextBlock _panelTitle = UiKit.Text("", 14, "TextMain", FontWeights.SemiBold);
    readonly Grid _panelBody = new();
    string? _panelKey;

    public ChromiumWindow()
    {
        Title = "Plume Chromium";
        Width = 1280; Height = 800; MinWidth = 640; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Plume.ico")); } catch { }
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(FontFamilyProperty, "UiFont");

        _back = UiKit.Glyph("", "Précédent (Alt+←)", () => _active?.Browser.Back());
        _forward = UiKit.Glyph("", "Suivant (Alt+→)", () => _active?.Browser.Forward());
        _reload = UiKit.Glyph("", "Actualiser (F5)", () => _active?.Browser.Reload());

        Content = BuildLayout();
        PreviewKeyDown += OnKey;
        StateChanged += (_, _) => BorderThickness = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Closing += (_, _) => SaveSession();

        var urls = LoadSession();
        if (urls.Count == 0) urls.Add(HomeUrl);
        foreach (var url in urls) NewTab(url, select: false);
        Select(_tabs[0]);
    }

    static string HomeUrl => string.IsNullOrWhiteSpace(App.Settings.HomeUrl) ? "https://search.brave.com/" : App.Settings.HomeUrl;

    // ───────── Mise en page ─────────

    UIElement BuildLayout()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        root.RowDefinitions.Add(new RowDefinition());

        // Rangée des onglets
        var newTab = UiKit.Glyph("", "Nouvel onglet (Ctrl+T)", () => NewTab(HomeUrl), 30, 12);
        newTab.Margin = new Thickness(2, 5, 8, 5);
        WindowChrome.SetIsHitTestVisibleInChrome(newTab, true);
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        strip.Children.Add(_tabStrip);
        strip.Children.Add(newTab);
        _tabScroll.Content = strip;
        _tabScroll.PreviewMouseWheel += (_, e) => { _tabScroll.ScrollToHorizontalOffset(_tabScroll.HorizontalOffset - e.Delta); e.Handled = true; };

        var captions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (glyph, tip, action) in new (string, string, Action)[]
                 {
                     ("", "Réduire", () => WindowState = WindowState.Minimized),
                     ("", "Agrandir", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized),
                     ("", "Fermer", Close),
                 })
        {
            var b = UiKit.Glyph(glyph, tip, action, 46, 10);
            b.Height = 40;
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            captions.Children.Add(b);
        }
        var tabsRow = new DockPanel();
        DockPanel.SetDock(captions, Dock.Right);
        tabsRow.Children.Add(captions);
        var logo = UiKit.Text("Plume", 13, "Accent", FontWeights.Bold);
        logo.Margin = new Thickness(14, 0, 10, 0);
        DockPanel.SetDock(logo, Dock.Left);
        tabsRow.Children.Add(logo);
        tabsRow.Children.Add(_tabScroll);
        root.Children.Add(tabsRow);

        // Barre d'adresse
        _address.SetResourceReference(Control.ForegroundProperty, "TextMain");
        _address.SetResourceReference(TextBox.CaretBrushProperty, "TextMain");
        _address.Background = Brushes.Transparent;
        _address.BorderThickness = new Thickness(0);
        _address.FontSize = 14;
        _address.VerticalContentAlignment = VerticalAlignment.Center;
        _address.Padding = new Thickness(12, 0, 12, 0);
        _address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Go(_address.Text); e.Handled = true; } };
        _address.GotKeyboardFocus += (_, _) => _address.SelectAll();
        var addressFrame = new Border { Height = 34, CornerRadius = new CornerRadius(17), Child = _address, Margin = new Thickness(8, 0, 8, 0) };
        addressFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");

        _shield.Margin = new Thickness(6, 0, 10, 0);
        var bar = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_back);
        left.Children.Add(_forward);
        left.Children.Add(_reload);
        DockPanel.SetDock(left, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_shield);
        right.Children.Add(UiKit.Glyph("", "Ouvrir le dossier Téléchargements", () => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads")));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(left);
        bar.Children.Add(right);
        bar.Children.Add(addressFrame);
        var toolbar = new Border { Child = bar };
        toolbar.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        // Barre latérale + pages
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.Children.Add(BuildSidebar());
        var content = new Grid();
        content.Children.Add(_pages);
        content.Children.Add(BuildPanel());
        Grid.SetColumn(content, 1);
        main.Children.Add(content);
        Grid.SetRow(main, 2);
        root.Children.Add(main);

        var frame = new Border { Child = root, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        return frame;
    }

    UIElement BuildSidebar()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var music = UiKit.Glyph("", "Music Player", () => TogglePanel("music"), 38, 16);
        music.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(music);
        foreach (var m in Messengers.Where(m => App.Settings.SidebarPanels.Contains(m.Key)))
        {
            var key = m.Key;
            var badge = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Child = UiKit.Text(m.Glyph, 11, "OnAccent", FontWeights.Bold) };
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            badge.SetResourceReference(Border.BackgroundProperty, "Accent");
            _ = LoadServiceIcon(badge, m.Url);
            var b = UiKit.Flat(badge, m.Name, 38);
            b.Click += (_, _) => TogglePanel(key);
            b.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(b);
        }
        var side = new Border { Child = stack, BorderThickness = new Thickness(0, 0, 1, 0) };
        side.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        side.SetResourceReference(Border.BorderBrushProperty, "Border");
        return side;
    }

    /// <summary>Logo publié par le service lui-même (favicon), à la place de la pastille.</summary>
    static async Task LoadServiceIcon(Border badge, string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var bytes = await http.GetByteArrayAsync(new Uri(new Uri(url), "/favicon.ico"));
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            badge.Background = Brushes.Transparent;
            badge.Child = new Image { Source = decoder.Frames.OrderByDescending(f => f.PixelWidth).First() };
        }
        catch { }
    }

    UIElement BuildPanel()
    {
        var close = UiKit.Glyph("", "Fermer le panneau (Échap)", () => _panel.Visibility = Visibility.Collapsed, 30, 10);
        var header = new DockPanel { Height = 40, Margin = new Thickness(14, 0, 6, 0) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        if (true)
        {
            var services = UiKit.Glyph("", "Changer de service", ShowServiceMenu, 30, 10);
            services.Name = "ServiceMenu";
            DockPanel.SetDock(services, Dock.Right);
            header.Children.Add(services);
        }
        header.Children.Add(_panelTitle);
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_panelBody);
        _panel.Child = dock;
        _panel.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        _panel.SetResourceReference(Border.BorderBrushProperty, "Border");
        return _panel;
    }

    void TogglePanel(string key)
    {
        if (_panel.Visibility == Visibility.Visible && _panelKey == key) { _panel.Visibility = Visibility.Collapsed; return; }
        _panelKey = key;
        string url, title;
        if (key == "music")
        {
            var service = MusicServices.FirstOrDefault(s => s.Key == App.Settings.PlayerService);
            if (service.Key == null) { ShowMusicPicker(); return; }
            (url, title) = (service.Url, "Music Player · " + service.Name);
        }
        else
        {
            var m = Messengers.First(x => x.Key == key);
            (url, title) = (m.Url, m.Name);
        }
        ShowPanelPage(key, url, title);
    }

    void ShowPanelPage(string key, string url, string title)
    {
        _panelTitle.Text = title;
        if (!_panelPages.TryGetValue(key, out var page))
        {
            page = new ChromiumWebBrowser { Address = url };
            page.RequestHandler = new PlumeRequestHandler();
            page.LifeSpanHandler = new PlumeLifeSpanHandler(u => Dispatcher.BeginInvoke(() => NewTab(u)));
            _panelPages[key] = page;
            _panelBody.Children.Add(page);
        }
        foreach (var p in _panelPages) p.Value.Visibility = p.Key == key ? Visibility.Visible : Visibility.Collapsed;
        _panel.Visibility = Visibility.Visible;
    }

    void ShowMusicPicker()
    {
        _panelTitle.Text = "Music Player";
        foreach (var p in _panelPages.Values) p.Visibility = Visibility.Collapsed;
        var picker = new StackPanel { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center };
        var title = UiKit.Text("Choisis ton service de streaming", 15, "TextMain", FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 0, 0, 16);
        picker.Children.Add(title);
        foreach (var s in MusicServices)
        {
            var key = s.Key;
            var b = UiKit.Flat(UiKit.Text(s.Name, 13.5), s.Name, 40);
            b.Width = double.NaN;
            b.Margin = new Thickness(0, 0, 0, 6);
            b.SetResourceReference(Control.BackgroundProperty, "BgHover");
            b.Click += (_, _) =>
            {
                App.Settings.PlayerService = key;
                App.Settings.Save();
                _panelBody.Children.Remove(picker);
                if (_panelPages.Remove("music", out var old)) { _panelBody.Children.Remove(old); old.Dispose(); }
                ShowPanelPage("music", s.Url, "Music Player · " + s.Name);
            };
            picker.Children.Add(b);
        }
        _panelBody.Children.Add(picker);
        _panel.Visibility = Visibility.Visible;
    }

    void ShowServiceMenu()
    {
        if (_panelKey != "music") return;
        if (_panelPages.Remove("music", out var old)) { _panelBody.Children.Remove(old); old.Dispose(); }
        ShowMusicPicker();
    }

    // ───────── Onglets ─────────

    CefTab NewTab(string url, bool select = true)
    {
        var tab = new CefTab(url, Select, CloseTab, u => NewTab(u), t => { t.Blocked++; if (t == _active) UpdateToolbar(); });
        tab.Changed += t => { if (t == _active) UpdateToolbar(); };
        _tabs.Add(tab);
        _tabStrip.Children.Add(tab.Header);
        _pages.Children.Add(tab.Browser);
        if (select) Select(tab);
        else tab.SetActive(false);
        return tab;
    }

    void Select(CefTab tab)
    {
        _active?.SetActive(false);
        _active = tab;
        tab.SetActive(true);
        tab.Header.BringIntoView();
        UpdateToolbar();
    }

    void CloseTab(CefTab tab)
    {
        int index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        _tabStrip.Children.Remove(tab.Header);
        _pages.Children.Remove(tab.Browser);
        tab.Browser.Dispose();
        if (_tabs.Count == 0) { NewTab(HomeUrl); return; }
        if (_active == tab) Select(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)]);
    }

    void UpdateToolbar()
    {
        if (_active == null) return;
        if (!_address.IsKeyboardFocused) _address.Text = _active.Url;
        _back.IsEnabled = _active.Browser.CanGoBack;
        _forward.IsEnabled = _active.Browser.CanGoForward;
        _back.Opacity = _back.IsEnabled ? 1 : 0.4;
        _forward.Opacity = _forward.IsEnabled ? 1 : 0.4;
        _shield.Text = _active.Blocked > 0 ? $"🛡 {_active.Blocked} bloqués" : "🛡";
        Title = _active.Title + " – Plume Chromium";
    }

    void Go(string text)
    {
        text = text.Trim();
        if (text == "" || _active == null) return;
        string url;
        if (Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")) url = text;
        else if (!text.Contains(' ') && text.Contains('.')) url = "https://" + text;
        else url = App.Settings.SearchUrl + Uri.EscapeDataString(text);
        _active.Blocked = 0;
        _active.Browser.LoadUrl(url);
        _active.Browser.Focus();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool handled = true;
        if (ctrl && key == Key.T) { NewTab(HomeUrl); _address.Focus(); }
        else if (ctrl && key == Key.W && _active != null) CloseTab(_active);
        else if (ctrl && key == Key.L) { _address.Focus(); _address.SelectAll(); }
        else if (key == Key.F5 || (ctrl && key == Key.R)) _active?.Browser.Reload();
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Left) _active?.Browser.Back();
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Right) _active?.Browser.Forward();
        else if (ctrl && key == Key.Tab && _tabs.Count > 1 && _active != null)
            Select(_tabs[(_tabs.IndexOf(_active) + (shift ? -1 : 1) + _tabs.Count) % _tabs.Count]);
        else if (ctrl && shift && key == Key.M) TogglePanel("music");
        else if (key == Key.Escape && _panel.Visibility == Visibility.Visible) _panel.Visibility = Visibility.Collapsed;
        else handled = false;
        if (handled) e.Handled = true;
    }

    static void OpenFolder(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }

    // ───────── Session ─────────

    void SaveSession()
    {
        try
        {
            var urls = _tabs.Select(t => t.Url).Where(u => u.StartsWith("http")).ToList();
            File.WriteAllText(SessionFile, JsonSerializer.Serialize(urls));
        }
        catch { }
    }

    static List<string> LoadSession()
    {
        try
        {
            if (App.Settings.RestoreSession && File.Exists(SessionFile))
                return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SessionFile)) ?? new();
        }
        catch { }
        return new();
    }
}
