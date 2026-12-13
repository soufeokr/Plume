using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using CefSharp;

namespace Plume;

/// <summary>
/// Fenêtre de Plume Chromium, disposition d'Opera GX : onglets en haut, barre d'adresse, favoris, et barre latérale
/// à gauche (Music Player, téléchargements, historique, GX Cleaner, GX Control, messageries, Paramètres) dont les
/// panneaux s'ouvrent sur toute la hauteur, contre la barre.
/// </summary>
public sealed class ChromiumWindow : Window
{
    public static readonly (string Key, string Name, string Url)[] MusicServices =
    {
        ("spotify", "Spotify", "https://open.spotify.com/"),
        ("apple", "Apple Music", "https://music.apple.com/"),
        ("youtube", "YouTube Music", "https://music.youtube.com/"),
        ("deezer", "Deezer", "https://www.deezer.com/"),
        ("tidal", "Tidal", "https://listen.tidal.com/"),
        ("soundcloud", "SoundCloud", "https://soundcloud.com/"),
    };

    public static readonly (string Key, string Name, string Url, string Letter)[] Messengers =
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
    readonly TextBlock _shield = Ui.Text("", 11.5, "TextDim");
    readonly Button _back, _forward, _reload, _star;
    readonly Border _favBar = new() { Height = 38, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 0, 10, 0) };
    readonly StackPanel _favPanel = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel _sidebarPanels = new();
    List<Favorite> _favs = Storage.LoadFavorites();

    // Panneaux (fenêtres ancrées contre la barre latérale)
    readonly Dictionary<string, FlyoutWindow> _flyouts = new();
    readonly CefDownloadsPanel _downloads = new();
    readonly CefEngine _engine;
    CefControlPanel? _control;
    readonly Dictionary<string, CefSitePanel> _sites = new();
    readonly Dictionary<string, Border> _unread = new();
    Button _musicButton = null!;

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

        _back = Ui.IconButton("I_Back", "Précédent (Alt+←)", (_, _) => _active?.Browser?.Back(), 34);
        _forward = Ui.IconButton("I_Forward", "Suivant (Alt+→)", (_, _) => _active?.Browser?.Forward(), 34);
        _reload = Ui.IconButton("I_Reload", "Actualiser (F5)", (_, _) => _active?.Browser?.Reload(), 34);
        _star = Ui.IconButton("I_Star", "Favori (Ctrl+D)", (_, _) => ToggleFavorite(), 34);
        _engine = new CefEngine(() => _tabs);
        _engine.Updated += async snap => { if (_control?.IsVisible == true) await _control.UpdateAsync(snap); };

        Content = BuildLayout();
        PreviewKeyDown += OnKey;
        StateChanged += (_, _) => BorderThickness = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        LocationChanged += (_, _) => FollowFlyouts();
        SizeChanged += (_, _) => FollowFlyouts();
        Closing += (_, _) => { SaveSession(); History.Save(); };
        CefTab.DownloadUpdated = (path, received) =>
        {
            _downloads.Update(path, received);
            if (!_flyouts.TryGetValue("downloads", out var f) || !f.IsVisible) ShowFlyout("downloads", activate: false);
        };

        var urls = LoadSession();
        if (urls.Count == 0) urls.Add(HomeUrl);
        foreach (var url in urls) NewTab(url, select: false);
        Select(_tabs[0]);
        StartAutoPause();
    }

    static string HomeUrl => string.IsNullOrWhiteSpace(App.Settings.HomeUrl) ? "https://search.brave.com/" : App.Settings.HomeUrl;

    public void OpenTab(string url) => NewTab(url);

    // ═════════════════ Mise en page ═════════════════

    UIElement BuildLayout()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // Onglets
        var newTab = Ui.IconButton("I_Plus", "Nouvel onglet (Ctrl+T)", (_, _) => { NewTab(HomeUrl); FocusAddress(); }, 30);
        newTab.Margin = new Thickness(2, 5, 8, 5);
        WindowChrome.SetIsHitTestVisibleInChrome(newTab, true);
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        strip.Children.Add(_tabStrip);
        strip.Children.Add(newTab);
        _tabScroll.Content = strip;
        _tabScroll.PreviewMouseWheel += (_, e) => { _tabScroll.ScrollToHorizontalOffset(_tabScroll.HorizontalOffset - e.Delta); e.Handled = true; };
        var captions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (icon, tip, action, close) in new (string, string, Action, bool)[]
                 {
                     ("I_Min", "Réduire", () => WindowState = WindowState.Minimized, false),
                     ("I_Max", "Agrandir", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, false),
                     ("I_Close", "Fermer", Close, true),
                 })
        {
            var b = new Button { Content = Ui.Icon(icon, "IcoSm"), Height = 40, ToolTip = tip };
            b.SetResourceReference(StyleProperty, close ? "CloseCaptionButton" : "CaptionButton");
            b.Click += (_, _) => action();
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            captions.Children.Add(b);
        }
        var tabsRow = new DockPanel();
        DockPanel.SetDock(captions, Dock.Right);
        tabsRow.Children.Add(captions);
        var logo = Ui.Text("PLUME", 13, "Accent", head: true, weight: FontWeights.Bold);
        logo.Margin = new Thickness(14, 0, 10, 0);
        DockPanel.SetDock(logo, Dock.Left);
        tabsRow.Children.Add(logo);
        tabsRow.Children.Add(_tabScroll);
        root.Children.Add(tabsRow);

        // Barre d'adresse
        _address.SetResourceReference(StyleProperty, "BareTextBox");
        _address.FontSize = 14;
        _address.Padding = new Thickness(14, 0, 8, 0);
        _address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Go(_address.Text); e.Handled = true; } };
        _address.GotKeyboardFocus += (_, _) => _address.SelectAll();
        _address.PreviewMouseLeftButtonDown += (_, e) => { if (!_address.IsKeyboardFocusWithin) { _address.Focus(); e.Handled = true; } };
        _shield.Margin = new Thickness(6, 0, 12, 0);
        _shield.ToolTip = "Pubs et traqueurs bloqués sur cette page";
        var addressInner = new DockPanel();
        DockPanel.SetDock(_shield, Dock.Right);
        addressInner.Children.Add(_shield);
        addressInner.Children.Add(_address);
        var addressFrame = new Border { Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(1), Child = addressInner, Margin = new Thickness(8, 0, 8, 0) };
        addressFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        addressFrame.SetResourceReference(Border.BorderBrushProperty, "Border");

        var bar = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_back); left.Children.Add(_forward); left.Children.Add(_reload);
        DockPanel.SetDock(left, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_star);
        right.Children.Add(Ui.IconButton("I_Menu", "Menu", (s, _) => ShowMenu((Button)s), 34));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(left); bar.Children.Add(right); bar.Children.Add(addressFrame);
        var toolbar = new Border { Child = bar };
        toolbar.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        // Favoris
        _favBar.Child = _favPanel;
        _favBar.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        _favBar.SetResourceReference(Border.BorderBrushProperty, "Border");
        Grid.SetRow(_favBar, 2);
        root.Children.Add(_favBar);
        RenderFavorites();

        // Barre latérale + pages
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.Children.Add(BuildSidebar());
        Grid.SetColumn(_pages, 1);
        main.Children.Add(_pages);
        Grid.SetRow(main, 3);
        root.Children.Add(main);

        var frame = new Border { Child = root, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        return frame;
    }

    Button SideButton(UIElement content, string tooltip, Action click)
    {
        var b = new Button { Content = content, Width = 38, Height = 38, ToolTip = tooltip, Margin = new Thickness(0, 0, 0, 4) };
        b.SetResourceReference(StyleProperty, "FlatButton");
        b.Click += (_, _) => click();
        return b;
    }

    UIElement BuildSidebar()
    {
        var top = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _musicButton = SideButton(Ui.Icon("I_Music", "IcoSm"), "Music Player (Ctrl+Maj+M)", ToggleMusic);
        top.Children.Add(_musicButton);
        InitMusicHover();
        top.Children.Add(SideButton(Ui.Icon("I_Download", "IcoSm"), "Téléchargements (Ctrl+J)", () => ToggleFlyout("downloads")));
        top.Children.Add(SideButton(Ui.Icon("I_History", "IcoSm"), "Historique (Ctrl+H)", () => ToggleFlyout("history")));
        top.Children.Add(SideButton(Ui.Icon("I_Broom", "IcoSm"), "GX Cleaner (Ctrl+Maj+K)", () => ToggleFlyout("cleaner")));
        top.Children.Add(SideButton(Ui.Icon("I_Gauge", "IcoSm"), "GX Control (Ctrl+Maj+G)", () => ToggleFlyout("control")));
        var sep = new Border { Height = 1, Margin = new Thickness(10, 4, 10, 8) };
        sep.SetResourceReference(Border.BackgroundProperty, "Border");
        top.Children.Add(sep);
        top.Children.Add(_sidebarPanels);
        RenderMessengers();

        var settings = SideButton(Ui.Icon("I_Settings", "IcoSm"), "Paramètres", OpenSettings);
        settings.VerticalAlignment = VerticalAlignment.Bottom;
        settings.Margin = new Thickness(0, 0, 0, 10);
        var dock = new DockPanel();
        DockPanel.SetDock(settings, Dock.Bottom);
        dock.Children.Add(settings);
        dock.Children.Add(top);
        var side = new Border { Child = dock, BorderThickness = new Thickness(0, 0, 1, 0) };
        side.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        side.SetResourceReference(Border.BorderBrushProperty, "Border");
        return side;
    }

    void RenderMessengers()
    {
        _sidebarPanels.Children.Clear();
        _unread.Clear();
        foreach (var m in Messengers.Where(m => App.Settings.SidebarPanels.Contains(m.Key)))
        {
            var key = m.Key;
            var letter = Ui.Text(m.Letter, 11, "OnAccent", weight: FontWeights.Bold);
            letter.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = letter };
            badge.SetResourceReference(Border.BackgroundProperty, "Accent");
            ServiceIcons.Apply(badge, m.Url);
            var count = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Child = Ui.Text("", 9.5, "OnAccent", weight: FontWeights.Bold) };
            count.SetResourceReference(Border.BackgroundProperty, "Accent");
            var grid = new Grid { Width = 30, Height = 30 };
            grid.Children.Add(badge);
            grid.Children.Add(count);
            _unread[key] = count;
            _sidebarPanels.Children.Add(SideButton(grid, m.Name, () => ToggleSite(key)));
        }
    }

    // ═════════════════ Panneaux ancrés ═════════════════

    FlyoutWindow GetFlyout(string key)
    {
        if (_flyouts.TryGetValue(key, out var fly)) return fly;
        fly = key switch
        {
            "downloads" => new FlyoutWindow(this, "Téléchargements", "I_Download", _downloads, 400, 600, resizable: true),
            "history" => new FlyoutWindow(this, "Historique", "I_History", new CefHistoryPanel(u => NewTab(u)), 420, 700, resizable: true),
            "cleaner" => new FlyoutWindow(this, "GX Cleaner", "I_Broom", new CefCleanerPanel(() => _tabs), 400, 760, resizable: true),
            "control" => new FlyoutWindow(this, "GX Control", "I_Gauge", _control = new CefControlPanel(() => _tabs, CloseTab, ApplyNetworkLimit), 400, 760, resizable: true),
            _ => throw new ArgumentException(key),
        };
        fly.Area = _pages;
        _flyouts[key] = fly;
        return fly;
    }

    void ToggleFlyout(string key)
    {
        var fly = GetFlyout(key);
        if (fly.IsVisible) { fly.Hide(); return; }
        if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        ShowFlyout(key);
    }

    void ShowFlyout(string key, bool activate = true)
    {
        var fly = _flyouts.TryGetValue(key, out var f) ? f : GetFlyout(key);
        fly.PlaceOver(_pages);
        if (!activate) { fly.ShowActivated = false; if (!fly.IsVisible) fly.Show(); fly.ShowActivated = true; return; }
        if (!fly.IsVisible) fly.Show();
        fly.Activate();
        foreach (var other in _flyouts.Values.ToList())
            if (other != fly && other.IsVisible && !other.IsPinned) other.Hide();
        fly.Activate();
        if (key == "control" && _engine.Last != null) _ = _control!.UpdateAsync(_engine.Last);
    }

    void FollowFlyouts()
    {
        foreach (var fly in _flyouts.Values) if (fly.IsVisible) fly.PlaceOver(_pages);
    }

    void ToggleSite(string key)
    {
        var m = Messengers.First(x => x.Key == key);
        var id = "site:" + key;
        if (_flyouts.TryGetValue(id, out var fly))
        {
            if (fly.IsVisible) { fly.Hide(); return; }
            if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        }
        else
        {
            var site = new CefSitePanel(u => NewTab(u), media: false);
            site.TitleChanged += title => Dispatcher.BeginInvoke(() => UpdateUnread(key, title));
            _sites[key] = site;
            fly = new FlyoutWindow(this, m.Name, "I_Chat", site, 480, 720, resizable: true) { Area = _pages };
            _flyouts[id] = fly;
        }
        ShowFlyout(id);
        _sites[key].Show(m.Url);
    }

    void UpdateUnread(string key, string title)
    {
        if (!_unread.TryGetValue(key, out var badge)) return;
        var match = Regex.Match(title, @"^\((\d+)\+?\)");
        ((TextBlock)badge.Child).Text = match.Success ? match.Groups[1].Value : "";
        badge.Visibility = match.Success ? Visibility.Visible : Visibility.Collapsed;
    }

    void ApplyNetworkLimit()
    {
        foreach (var tab in _tabs) tab.ApplyNetworkLimit();
    }

    void OpenSettings()
    {
        var w = new CefSettingsWindow(this, () =>
        {
            RenderMessengers();
            RenderFavorites();
        });
        w.ShowDialog();
    }

    // ═════════════════ Music Player ═════════════════

    CefSitePanel? _music;
    FlyoutWindow? _musicFly;

    void ToggleMusic()
    {
        CloseControls();
        if (_musicFly != null)
        {
            if (_musicFly.IsVisible) { _musicFly.Hide(); return; }
            if ((DateTime.UtcNow - _musicFly.HiddenAt).TotalMilliseconds < 300) return;
        }
        if (_musicFly == null)
        {
            _music = new CefSitePanel(u => NewTab(u), media: true);
            var content = new DockPanel();
            var header = new DockPanel { Height = 42, Margin = new Thickness(8, 0, 8, 0) };
            var choose = Ui.TextButton("Changer de service ▾", "GhostButton", (s, _) => ShowServiceMenu((Button)s));
            choose.Height = 30;
            choose.HorizontalAlignment = HorizontalAlignment.Left;
            var stop = Ui.IconButton("I_Power", "Arrêter le lecteur (libère la mémoire)", (_, _) => { _music?.Close(); _musicFly?.Hide(); }, 30);
            DockPanel.SetDock(stop, Dock.Right);
            header.Children.Add(stop);
            header.Children.Add(choose);
            DockPanel.SetDock(header, Dock.Top);
            content.Children.Add(header);
            content.Children.Add(_music);
            _musicFly = new FlyoutWindow(this, "Music Player", "I_Music", content, 440, 760, resizable: true) { Area = _pages };
            _flyouts["music"] = _musicFly;
        }
        ShowFlyout("music");
        var service = MusicServices.FirstOrDefault(s => s.Key == App.Settings.PlayerService);
        if (service.Key == null) ShowServiceMenu(_musicButton);
        else _music!.Show(service.Url);
    }

    void ShowServiceMenu(UIElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var s in MusicServices)
        {
            var svc = s;
            var item = new MenuItem { Header = svc.Name, IsChecked = svc.Key == App.Settings.PlayerService };
            item.Click += (_, _) =>
            {
                App.Settings.PlayerService = svc.Key;
                App.Settings.Save();
                _music?.Close();
                _music?.Show(svc.Url);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    Task<string> MusicEval(string script) => _music?.EvalAsync(script) ?? Task.FromResult("");

    // Commandes au survol de ♪ (comme le Music Player d'Opera GX)
    Popup? _controls;
    TextBlock? _ctlTitle, _ctlArtist;
    Button? _ctlPlay;
    bool _ctlPaused = true;
    readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly DispatcherTimer _ctlTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    void InitMusicHover()
    {
        _hover.Tick += (_, _) => { _hover.Stop(); if (_musicButton.IsMouseOver && _music?.Page != null && _musicFly?.IsVisible != true) OpenControls(); };
        _musicButton.MouseEnter += (_, _) => _hover.Start();
        _musicButton.MouseLeave += async (_, _) =>
        {
            _hover.Stop();
            await Task.Delay(400);
            if (_controls?.Child is FrameworkElement c && !c.IsMouseOver && !_musicButton.IsMouseOver) CloseControls();
        };
        _ctlTimer.Tick += async (_, _) => { if (_controls?.IsOpen == true) await RefreshControls(); else _ctlTimer.Stop(); };
    }

    void OpenControls()
    {
        if (_controls == null)
        {
            _ctlTitle = Ui.Text("", 13.5, "TextMain", head: true, weight: FontWeights.SemiBold);
            _ctlArtist = Ui.Text("", 12, "TextDim");
            _ctlPlay = new Button { Width = 40, Height = 40 };
            _ctlPlay.SetResourceReference(StyleProperty, "MusicPlayButton");
            _ctlPlay.Click += async (_, _) => { await MusicEval($"window.__plumeCmd && window.__plumeCmd('{(_ctlPaused ? "play" : "pause")}')"); await Task.Delay(300); await RefreshControls(); };
            var prev = Ui.IconButton("I_Prev", "Précédent", async (_, _) => await MusicEval("window.__plumeCmd && window.__plumeCmd('previoustrack')"), 34);
            var next = Ui.IconButton("I_Next", "Suivant", async (_, _) => await MusicEval("window.__plumeCmd && window.__plumeCmd('nexttrack')"), 34);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            _ctlPlay.Margin = new Thickness(10, 0, 10, 0);
            buttons.Children.Add(prev); buttons.Children.Add(_ctlPlay); buttons.Children.Add(next);
            var stack = new StackPanel();
            stack.Children.Add(Ui.Text("MUSIC PLAYER", 11, "Accent", head: true, weight: FontWeights.SemiBold));
            stack.Children.Add(_ctlTitle);
            stack.Children.Add(_ctlArtist);
            stack.Children.Add(buttons);
            var card = new Border { Child = stack, Padding = new Thickness(14), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Width = 280 };
            card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            card.MouseLeave += async (_, _) => { await Task.Delay(400); if (!card.IsMouseOver && !_musicButton.IsMouseOver) CloseControls(); };
            _controls = new Popup { Child = card, AllowsTransparency = true, PlacementTarget = _musicButton, Placement = PlacementMode.Right, HorizontalOffset = 8, StaysOpen = true };
        }
        _controls.IsOpen = true;
        _ = RefreshControls();
        _ctlTimer.Start();
    }

    void CloseControls()
    {
        if (_controls != null) _controls.IsOpen = false;
        _ctlTimer.Stop();
    }

    async Task RefreshControls()
    {
        var raw = await MusicEval("window.__plumeInfo ? window.__plumeInfo() : ''");
        string title = "", artist = "";
        bool paused = true;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            title = doc.RootElement.GetProperty("t").GetString() ?? "";
            artist = doc.RootElement.GetProperty("a").GetString() ?? "";
            paused = doc.RootElement.GetProperty("paused").GetBoolean();
        }
        catch { }
        _ctlPaused = paused;
        _ctlTitle!.Text = title == "" ? "Rien en cours" : title;
        _ctlArtist!.Text = artist;
        _ctlPlay!.Content = Ui.Icon(paused ? "I_Play" : "I_Pause", "Ico");
    }

    // Pause automatique quand un onglet joue du son, puis reprise
    bool _autoPaused, _otherBefore;
    DateTime _quietSince = DateTime.MaxValue;

    void StartAutoPause()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            if (_music?.Page == null || !App.Settings.PlayerAutoPause) return;
            bool other = false;
            foreach (var tab in _tabs.Where(t => t.Browser?.IsBrowserInitialized == true).ToList())
            {
                try
                {
                    var r = await tab.Browser!.EvaluateScriptAsync("[...document.querySelectorAll('video,audio')].some(m => !m.paused && !m.muted)");
                    if (r.Success && r.Result is true) { other = true; break; }
                }
                catch { }
            }
            if (other && !_otherBefore)
            {
                var playing = await MusicEval("[...document.querySelectorAll('video,audio')].some(m => !m.paused) || navigator.mediaSession?.playbackState === 'playing'");
                if (playing == "True")
                {
                    await MusicEval("window.__plumeCmd && window.__plumeCmd('pause')");
                    _autoPaused = true;
                }
            }
            if (other) _quietSince = DateTime.MaxValue;
            else if (_autoPaused)
            {
                if (_quietSince == DateTime.MaxValue) _quietSince = DateTime.UtcNow;
                if ((DateTime.UtcNow - _quietSince).TotalSeconds >= 2)
                {
                    _autoPaused = false;
                    _quietSince = DateTime.MaxValue;
                    await MusicEval("window.__plumeCmd && window.__plumeCmd('play')");
                }
            }
            _otherBefore = other;
        };
        timer.Start();
    }

    // ═════════════════ Favoris (partagés avec Plume) ═════════════════

    void RenderFavorites()
    {
        _favBar.Visibility = App.Settings.ShowFavoritesBar && _favs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _favPanel.Children.Clear();
        foreach (var fav in _favs)
        {
            var f = fav;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (f.IconPath != "" && File.Exists(f.IconPath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(f.IconPath); bmp.DecodePixelWidth = 32; bmp.EndInit();
                    row.Children.Add(new Image { Source = bmp, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
                }
                catch { }
            }
            var label = Ui.Text(f.Title, 12.5);
            label.MaxWidth = 150;
            row.Children.Add(label);
            var b = new Button { Content = row, ToolTip = f.Url, Margin = new Thickness(0, 0, 4, 0) };
            b.SetResourceReference(StyleProperty, "TextButton");
            b.Click += (_, _) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) NewTab(f.Url); else _active?.Navigate(f.Url); };
            b.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) NewTab(f.Url); };
            var menu = new ContextMenu();
            var remove = new MenuItem { Header = "Retirer des favoris" };
            remove.Click += (_, _) => { _favs.Remove(f); Storage.SaveFavorites(_favs); RenderFavorites(); UpdateToolbar(); };
            menu.Items.Add(remove);
            b.ContextMenu = menu;
            _favPanel.Children.Add(b);
        }
    }

    void ToggleFavorite()
    {
        if (_active == null || !_active.Url.StartsWith("http")) return;
        _favs = Storage.LoadFavorites();
        var existing = _favs.FirstOrDefault(f => f.Url == _active.Url);
        if (existing != null) _favs.Remove(existing);
        else
        {
            var fav = new Favorite { Title = _active.Title, Url = _active.Url };
            var host = Uri.TryCreate(_active.Url, UriKind.Absolute, out var u) ? u.Host : "";
            var icon = Storage.SiteIconPath(host);
            if (File.Exists(icon)) fav.IconPath = icon;
            _favs.Add(fav);
        }
        Storage.SaveFavorites(_favs);
        RenderFavorites();
        UpdateToolbar();
    }

    // ═════════════════ Menu ═════════════════

    void ShowMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        void Add(string header, string gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Nouvel onglet", "Ctrl+T", () => { NewTab(HomeUrl); FocusAddress(); });
        Add("Rouvrir l'onglet fermé", "Ctrl+Maj+T", ReopenClosed);
        menu.Items.Add(new Separator());
        Add("Historique", "Ctrl+H", () => ToggleFlyout("history"));
        Add("Téléchargements", "Ctrl+J", () => ToggleFlyout("downloads"));
        Add("GX Cleaner", "Ctrl+Maj+K", () => ToggleFlyout("cleaner"));
        Add("GX Control", "Ctrl+Maj+G", () => ToggleFlyout("control"));
        menu.Items.Add(new Separator());
        Add("Zoom +", "Ctrl++", () => Zoom(0.5));
        Add("Zoom −", "Ctrl+-", () => Zoom(-0.5));
        Add("Zoom 100 %", "Ctrl+0", () => Zoom(0));
        Add("Rechercher dans la page", "Ctrl+F", OpenFind);
        Add("Imprimer", "Ctrl+P", () => _active?.Browser?.Print());
        Add("Outils de développement", "F12", () => _active?.Browser?.ShowDevTools());
        menu.Items.Add(new Separator());
        Add("Paramètres", "", OpenSettings);
        menu.IsOpen = true;
    }

    void Zoom(double delta)
    {
        var b = _active?.Browser;
        if (b == null) return;
        b.ZoomLevel = delta == 0 ? 0 : Math.Clamp(b.ZoomLevel + delta, -5, 8);
    }

    // Rechercher dans la page
    Popup? _find;
    void OpenFind()
    {
        if (_active?.Browser == null) return;
        var box = new TextBox { Width = 260, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        box.TextChanged += (_, _) => { if (box.Text == "") _active?.Browser?.StopFinding(true); else _active?.Browser?.Find(box.Text, true, false, false); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) _active?.Browser?.Find(box.Text, !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), false, true);
            else if (e.Key == Key.Escape) { _active?.Browser?.StopFinding(true); _find!.IsOpen = false; }
        };
        var card = new Border { Child = box, Height = 38, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        if (_find != null) _find.IsOpen = false;
        _find = new Popup { Child = card, PlacementTarget = _pages, Placement = PlacementMode.Relative, HorizontalOffset = Math.Max(0, _pages.ActualWidth - 300), VerticalOffset = 10, StaysOpen = false, AllowsTransparency = true };
        _find.Closed += (_, _) => _active?.Browser?.StopFinding(true);
        _find.IsOpen = true;
        box.Focus();
    }

    // ═════════════════ Onglets ═════════════════

    readonly List<string> _closed = new();

    CefTab NewTab(string url, bool select = true)
    {
        var tab = new CefTab(url, _pages, Select, CloseTab, u => NewTab(u), t => { t.Blocked++; if (t == _active) UpdateToolbar(); });
        tab.Changed += t => { if (t == _active) UpdateToolbar(); };
        tab.Visited += t => History.Add(t.Url, t.Title);
        _tabs.Add(tab);
        _tabStrip.Children.Add(tab.Header);
        if (select) Select(tab);
        return tab;
    }

    void Select(CefTab tab)
    {
        if (_active == tab) return;
        _active?.SetActive(false);
        _active = tab;
        tab.SetActive(true);
        tab.Header.BringIntoView();
        UpdateToolbar();
    }

    void CloseTab(CefTab tab)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab.Url.StartsWith("http")) _closed.Add(tab.Url);
        _tabs.Remove(tab);
        _tabStrip.Children.Remove(tab.Header);
        tab.Dispose();
        if (_tabs.Count == 0) { _active = null; NewTab(HomeUrl); return; }
        if (_active == tab) { _active = null; Select(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)]); }
    }

    void ReopenClosed()
    {
        if (_closed.Count == 0) return;
        var url = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        NewTab(url);
    }

    void UpdateToolbar()
    {
        if (_active == null) return;
        if (!_address.IsKeyboardFocused) _address.Text = _active.Url;
        var b = _active.Browser;
        _back.IsEnabled = b?.CanGoBack == true;
        _forward.IsEnabled = b?.CanGoForward == true;
        _shield.Text = App.Settings.AdBlock ? (_active.Blocked > 0 ? $"🛡 {_active.Blocked}" : "🛡") : "";
        bool fav = _favs.Any(f => f.Url == _active.Url);
        _star.Content = Ui.Icon("I_Star", fav ? "IcoFill" : "IcoSm");
        _star.SetResourceReference(ForegroundProperty, fav ? "Accent" : "TextMain");
        Title = _active.Title + " – Plume Chromium";
    }

    void FocusAddress() =>
        Dispatcher.BeginInvoke(() => { _address.Focus(); _address.SelectAll(); }, DispatcherPriority.Input);

    void Go(string text)
    {
        text = text.Trim();
        if (text == "" || _active == null) return;
        string url;
        if (Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")) url = text;
        else if (!text.Contains(' ') && text.Contains('.')) url = "https://" + text;
        else url = App.Settings.SearchUrl + Uri.EscapeDataString(text);
        _active.Navigate(url);
        _active.Browser?.Focus();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool handled = true;
        if (ctrl && shift && key == Key.T) ReopenClosed();
        else if (ctrl && shift && key == Key.M) ToggleMusic();
        else if (ctrl && shift && key == Key.K) ToggleFlyout("cleaner");
        else if (ctrl && shift && key == Key.G) ToggleFlyout("control");
        else if (ctrl && key == Key.T) { NewTab(HomeUrl); FocusAddress(); }
        else if (ctrl && key == Key.W && _active != null) CloseTab(_active);
        else if (ctrl && key == Key.L) FocusAddress();
        else if (ctrl && key == Key.D) ToggleFavorite();
        else if (ctrl && key == Key.H) ToggleFlyout("history");
        else if (ctrl && key == Key.J) ToggleFlyout("downloads");
        else if (ctrl && key == Key.F) OpenFind();
        else if (ctrl && key == Key.P) _active?.Browser?.Print();
        else if (ctrl && (key == Key.OemPlus || key == Key.Add)) Zoom(0.5);
        else if (ctrl && (key == Key.OemMinus || key == Key.Subtract)) Zoom(-0.5);
        else if (ctrl && (key == Key.D0 || key == Key.NumPad0)) Zoom(0);
        else if (key == Key.F12) _active?.Browser?.ShowDevTools();
        else if (key == Key.F5 || (ctrl && key == Key.R)) _active?.Browser?.Reload();
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Left) _active?.Browser?.Back();
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Right) _active?.Browser?.Forward();
        else if (ctrl && key == Key.Tab && _tabs.Count > 1 && _active != null)
            Select(_tabs[(_tabs.IndexOf(_active) + (shift ? -1 : 1) + _tabs.Count) % _tabs.Count]);
        else if (ctrl && key >= Key.D1 && key <= Key.D9 && _tabs.Count > 0)
            Select(key == Key.D9 ? _tabs[^1] : _tabs[Math.Min(key - Key.D1, _tabs.Count - 1)]);
        else handled = false;
        if (handled) e.Handled = true;
    }

    // ═════════════════ Session ═════════════════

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
