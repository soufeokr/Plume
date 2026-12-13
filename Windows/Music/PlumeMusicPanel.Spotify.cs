using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Navigation de Plume Music, pensée comme l'application Spotify : Accueil, Rechercher, Bibliothèque en bas,
/// mini-lecteur au-dessus, et un écran « En cours de lecture » en grand quand on touche le mini-lecteur.
/// </summary>
public sealed partial class PlumeMusicPanel
{
    enum Page { Home, Search, Library, Now, Queue }

    Page _page = Page.Home;
    Page _beforeNow = Page.Home;

    readonly TextBlock _pageTitle = Ui.Text("Accueil", 22, "TextMain", head: true, weight: FontWeights.Bold);
    readonly Button _pageBack;
    readonly Grid _pages = new();
    readonly ScrollViewer _homeView = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly StackPanel _home = new() { Margin = new Thickness(14, 4, 14, 14) };
    readonly DockPanel _searchView = new();
    readonly ScrollViewer _nowView = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Dictionary<Page, Button> _navButtons = new();
    Grid _nav = null!;

    // Mini-lecteur
    readonly Border _mini = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 8, 6), CornerRadius = new CornerRadius(8) };
    readonly TextBlock _miniTitle = Ui.Text("", 13, "TextMain", weight: FontWeights.SemiBold);
    readonly TextBlock _miniArtist = Ui.Text("", 11.5, "TextDim");
    readonly Image _miniCover = new() { Stretch = Stretch.UniformToFill };
    readonly Border _miniCoverBox = new() { Width = 40, Height = 40, CornerRadius = new CornerRadius(4), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0) };
    readonly ProgressBar _miniProgress = new() { Maximum = 1, Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 8, 0) };
    readonly Button _miniPlay;

    // Grand lecteur
    readonly Button _repeatButton;
    readonly TextBlock _nowSource = Ui.Text("", 11.5, "TextDim");

    // Recherche
    readonly TextBox _searchBox = new();
    readonly StackPanel _searchResults = new() { Margin = new Thickness(6, 0, 6, 10) };
    readonly System.Windows.Threading.DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    CancellationTokenSource? _searchCts;
    YtmClient? _anonymousYtm;

    // Écoutés récemment
    static string RecentFile => Path.Combine(Settings.Folder, "music", "recent.json");
    List<MusicTrack> _recent = new();
    string _lastRecentKey = "";

    // ═════════════════ Touches multimédia ═════════════════

    public bool HasTrack => _player.Current != null;
    public void MediaPlayPause() => _player.TogglePause();
    public void MediaNext() => _ = _player.NextAsync();
    public void MediaPrevious() => _ = _player.PreviousAsync();

    // ═════════════════ Mise en page ═════════════════

    UIElement BuildTopBar()
    {
        var bar = new Grid { Margin = new Thickness(12, 10, 8, 6) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pageBack.Margin = new Thickness(0, 0, 6, 0);
        bar.Children.Add(_pageBack);
        SetColumn(_pageTitle, 1);
        bar.Children.Add(_pageTitle);

        var gear = Ui.IconButton("I_Settings", "Options de Plume Music", (s, _) => ShowOptionsMenu((Button)s), 34);
        SetColumn(gear, 2);
        bar.Children.Add(gear);
        return bar;
    }

    void ShowOptionsMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var saver = new MenuItem { Header = "Économie de données (sans pochettes)", IsCheckable = true, IsChecked = App.Settings.MusicDataSaver };
        saver.Click += (_, _) => ToggleSaver();
        var web = new MenuItem { Header = "Lecteur web (sites complets, plus lourd)", IsCheckable = true, IsChecked = WebMode };
        web.Click += (_, _) => SetMode(!WebMode);
        var accounts = new MenuItem { Header = "Comptes : YouTube Music, Spotify, Deezer…" };
        accounts.Click += (_, _) => { SetMode(false); Navigate(Page.Library); };
        var sync = new MenuItem { Header = "Synchroniser ma bibliothèque", IsEnabled = _providers.Get(_service).IsConnected && !_busy };
        sync.Click += (_, _) => _ = SyncAsync(_providers.Get(_service));
        menu.Items.Add(accounts);
        menu.Items.Add(sync);
        menu.Items.Add(new Separator());
        menu.Items.Add(saver);
        menu.Items.Add(web);
        if (_player.Current != null)
        {
            menu.Items.Add(new Separator());
            var stop = new MenuItem { Header = "Arrêter la lecture (libère la mémoire)" };
            stop.Click += (_, _) => _player.Shutdown();
            menu.Items.Add(stop);
        }
        menu.IsOpen = true;
    }

    Grid BuildNavBar()
    {
        var nav = new Grid { Height = 56 };
        nav.SetResourceReference(Panel.BackgroundProperty, "BgPanel");
        foreach (var (page, icon, label) in new[] { (Page.Home, "I_Home", "Accueil"), (Page.Search, "I_Search", "Rechercher"), (Page.Library, "I_Library", "Bibliothèque") })
        {
            nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var path = Ui.Icon(icon, "Ico");
            path.HorizontalAlignment = HorizontalAlignment.Center;
            var text = new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(path);
            stack.Children.Add(text);
            var button = new Button { Content = stack, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.SetResourceReference(StyleProperty, "MusicBare");
            var p = page;
            button.Click += (_, _) => { if (WebMode) SetMode(false); Navigate(p); };
            SetColumn(button, nav.ColumnDefinitions.Count - 1);
            nav.Children.Add(button);
            _navButtons[page] = button;
        }
        return nav;
    }

    void Navigate(Page page)
    {
        if (page == Page.Now && _page != Page.Now && _page != Page.Queue) _beforeNow = _page;
        _page = page;
        _homeView.Visibility = page == Page.Home ? Visibility.Visible : Visibility.Collapsed;
        _searchView.Visibility = page == Page.Search ? Visibility.Visible : Visibility.Collapsed;
        _library.Visibility = page == Page.Library ? Visibility.Visible : Visibility.Collapsed;
        _nowView.Visibility = page == Page.Now ? Visibility.Visible : Visibility.Collapsed;
        _queueView.Visibility = page == Page.Queue ? Visibility.Visible : Visibility.Collapsed;

        _pageTitle.Text = page switch
        {
            Page.Home => Greeting(),
            Page.Search => "Rechercher",
            Page.Library => "Bibliothèque",
            Page.Now => "En cours de lecture",
            _ => "File d'attente",
        };
        _pageBack.Visibility = page is Page.Now or Page.Queue ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (p, button) in _navButtons)
        {
            bool on = p == page || (p == _beforeNow && page is Page.Now or Page.Queue);
            button.SetResourceReference(Control.ForegroundProperty, on ? "TextMain" : "TextDim");
            if (button.Content is StackPanel sp && sp.Children[0] is System.Windows.Shapes.Path icon)
                icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, on ? "Accent" : "TextDim");
        }

        UpdateMini();
        if (page == Page.Home) RenderHome();
        if (page == Page.Queue) RefreshQueue(true);
        if (page == Page.Search) Dispatcher.BeginInvoke(new Action(() => _searchBox.Focus()), System.Windows.Threading.DispatcherPriority.Input);
    }

    void GoBack() => Navigate(_page == Page.Queue ? Page.Now : _beforeNow);

    static string Greeting()
    {
        int h = DateTime.Now.Hour;
        return h < 5 ? "Bonne nuit" : h < 18 ? "Bonjour" : "Bonsoir";
    }

    // ═════════════════ Mini-lecteur ═════════════════

    UIElement BuildMini()
    {
        _mini.SetResourceReference(Border.BackgroundProperty, "BgHover");
        _miniCoverBox.SetResourceReference(Border.BackgroundProperty, "BgInput");
        _miniCoverBox.Child = _miniCover;
        _miniProgress.SetResourceReference(StyleProperty, "GxProgress");
        _miniProgress.Height = 2;

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_miniTitle);
        titles.Children.Add(_miniArtist);
        var next = Ui.IconButton("I_Next", "Suivant", (_, _) => _ = _player.NextAsync(), 34);

        var row = new Grid { Margin = new Thickness(8, 8, 6, 10), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(_miniCoverBox);
        SetColumn(titles, 1);
        row.Children.Add(titles);
        SetColumn(_miniPlay, 2);
        row.Children.Add(_miniPlay);
        SetColumn(next, 3);
        row.Children.Add(next);
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindButton(d) != null) return;
            Navigate(Page.Now);
        };

        var grid = new Grid();
        grid.Children.Add(row);
        grid.Children.Add(_miniProgress);
        _mini.Child = grid;
        _mini.ToolTip = "Ouvrir le lecteur";
        return _mini;
    }

    static Button? FindButton(DependencyObject? d)
    {
        while (d != null && d is not Button) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as Button;
    }

    void UpdateMini()
    {
        var current = _player.Current;
        _mini.Visibility = current != null && _page is not (Page.Now or Page.Queue) && !WebMode ? Visibility.Visible : Visibility.Collapsed;
        _miniTitle.Text = current?.Title ?? "";
        _miniArtist.Text = current?.Artist ?? "";
        _miniPlay.Content = Ui.Icon(_player.Playing ? "I_Pause" : "I_Play", "IcoSm");
        _miniCoverBox.Visibility = _miniCover.Source != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ═════════════════ Grand lecteur ═════════════════

    UIElement BuildNowView()
    {
        var stack = new StackPanel { Margin = new Thickness(22, 6, 22, 16) };

        // Pochette en grand (masquée pour YouTube : la vidéo est affichée en haut)
        _coverBox.Width = double.NaN;
        _coverBox.Height = double.NaN;
        _coverBox.MaxWidth = 340;
        _coverBox.Margin = new Thickness(0, 6, 0, 18);
        _coverBox.CornerRadius = new CornerRadius(8);
        _coverBox.SetResourceReference(Border.BackgroundProperty, "BgInput");
        _coverBox.Child = _cover;
        _coverBox.SizeChanged += (_, e) => { if (Math.Abs(_coverBox.Height - e.NewSize.Width) > 1) _coverBox.Height = e.NewSize.Width; };
        stack.Children.Add(_coverBox);

        _title.FontSize = 20;
        _title.SetResourceReference(TextBlock.FontFamilyProperty, "HeadFont");
        _title.FontWeight = FontWeights.Bold;
        _artist.FontSize = 14;
        stack.Children.Add(_title);
        stack.Children.Add(_artist);
        _nowSource.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(_nowSource);

        // Barre de progression
        _seek.PreviewMouseLeftButtonDown += (_, _) => _userSeeking = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) => { _player.Seek(_seek.Value); _userSeeking = false; };
        _seek.ValueChanged += (_, _) => { if (_userSeeking) _timeLeft.Text = Time(_seek.Value); };
        _seek.Margin = new Thickness(0, 16, 0, 0);
        stack.Children.Add(_seek);
        var times = new Grid();
        times.Children.Add(_timeLeft);
        _timeRight.HorizontalAlignment = HorizontalAlignment.Right;
        _timeRight.TextAlignment = TextAlignment.Right;
        times.Children.Add(_timeRight);
        stack.Children.Add(times);

        // Commandes
        var controls = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        for (int i = 0; i < 5; i++) controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var previous = Ui.IconButton("I_Prev", "Précédent", (_, _) => _ = _player.PreviousAsync(), 44);
        var next = Ui.IconButton("I_Next", "Suivant", (_, _) => _ = _player.NextAsync(), 44);
        _playButton.Width = _playButton.Height = 62;
        _playButton.SetResourceReference(StyleProperty, "MusicPlayButton");
        var items = new UIElement[] { _shuffleButton, previous, _playButton, next, _repeatButton };
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center;
            SetColumn(items[i], i);
            controls.Children.Add(items[i]);
        }
        stack.Children.Add(controls);

        // Volume et file d'attente
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = _player.Volume, Width = 120, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        volume.ValueChanged += (_, e) => _player.SetVolume(e.NewValue);
        volume.PreviewMouseLeftButtonUp += (_, _) => App.Settings.Save();
        var volumeIcon = Ui.Icon("I_Volume", "IcoSm");
        volumeIcon.Margin = new Thickness(0, 0, 8, 0);
        var volumeBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        volumeBox.Children.Add(volumeIcon);
        volumeBox.Children.Add(volume);
        var queue = Ui.TextButton("File d'attente", "GhostButton", (_, _) => Navigate(Page.Queue));
        queue.Height = 32;
        queue.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        bottom.Children.Add(volumeBox);
        bottom.Children.Add(queue);
        stack.Children.Add(bottom);

        _nowView.Content = stack;
        UpdateShuffleButton();
        UpdateRepeatButton();
        return _nowView;
    }

    void ToggleRepeat()
    {
        _player.Repeat = (_player.Repeat + 1) % 3;
        UpdateRepeatButton();
    }

    void UpdateRepeatButton()
    {
        _repeatButton.SetResourceReference(Control.ForegroundProperty, _player.Repeat == 0 ? "TextDim" : "Accent");
        _repeatButton.ToolTip = _player.Repeat switch
        {
            0 => "Répéter : non",
            1 => "Répéter : toute la liste",
            _ => "Répéter : ce titre",
        };
        if (_repeatButton.Content is FrameworkElement fe) fe.Opacity = 1;
        _repeatButton.Content = _player.Repeat == 2
            ? new Grid { Children = { Ui.Icon("I_Repeat", "IcoSm"), new TextBlock { Text = "1", FontSize = 8, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } } }
            : Ui.Icon("I_Repeat", "IcoSm");
    }

    // ═════════════════ Accueil ═════════════════

    void RenderHome()
    {
        _home.Children.Clear();
        var connected = _providers.All.Where(p => p.IsConnected).ToList();

        if (connected.Count == 0)
        {
            var welcome = new StackPanel();
            var title = Gx.Label("Bienvenue dans Plume Music", 18);
            var text = Para("Connecte ton compte pour retrouver tes playlists, tes titres likés et tes artistes, dans un lecteur bien plus léger que les sites.", dim: true);
            welcome.Children.Add(title);
            welcome.Children.Add(text);
            foreach (var provider in _providers.All)
            {
                var key = provider.Key;
                var button = Ui.TextButton("Connecter " + provider.Name, key == "youtube" ? "AccentButton" : "GhostButton", (_, _) =>
                {
                    SelectService(key);
                    Navigate(Page.Library);
                });
                button.Margin = new Thickness(0, 0, 0, 8);
                welcome.Children.Add(button);
            }
            var search = Ui.TextButton("Ou cherche un titre, sans compte", "GhostButton", (_, _) => Navigate(Page.Search));
            search.Margin = new Thickness(0, 6, 0, 0);
            welcome.Children.Add(search);
            _home.Children.Add(HomeCard(welcome));
        }
        else
        {
            if (!_libs.TryGetValue(_service, out var lib) || lib == null)
            {
                lib = MusicLibrary.Load(_service);
                _libs[_service] = lib;
            }
            var provider = _providers.Get(_service);

            // Raccourcis : titres likés + premières playlists (comme l'accueil de Spotify)
            var grid = new UniformGrid { Columns = 2 };
            grid.Children.Add(Tile(provider.Key == "youtube" ? "Titres likés" : "Titres likés", null, liked: true, () =>
            {
                _tab = 1; _openTracks = null; Navigate(Page.Library); ShowList();
            }));
            foreach (var playlist in (lib?.Playlists ?? new()).Where(p => p.Readable).Take(5))
            {
                var p = playlist;
                grid.Children.Add(Tile(p.Name, p.Cover, liked: false, () => { Navigate(Page.Library); _ = OpenPlaylistAsync(p); }));
            }
            _home.Children.Add(grid);

            if (lib == null)
                _home.Children.Add(Para($"Ta bibliothèque {provider.Name} est en cours d'import…", dim: true));
        }

        // Écoutés récemment
        LoadRecent();
        if (_recent.Count > 0)
        {
            _home.Children.Add(SectionTitle("Écoutés récemment"));
            var recent = _recent.Take(10).ToList();
            var list = new StackPanel();
            for (int i = 0; i < recent.Count; i++)
            {
                int index = i;
                list.Children.Add(TrackLine(recent[i], () => _ = _player.PlayAsync(recent, index)));
            }
            _home.Children.Add(list);
        }

        // Tes artistes
        if (_libs.TryGetValue(_service, out var l) && l != null && l.Artists.Count > 0)
        {
            _home.Children.Add(SectionTitle("Tes artistes"));
            var wrap = new WrapPanel();
            foreach (var artist in l.Artists.Take(12))
            {
                var a = artist;
                var chip = Ui.TextButton(a.Name, "GhostButton", (_, _) => { Navigate(Page.Library); _ = OpenArtistAsync(a); });
                chip.Height = 30;
                chip.Margin = new Thickness(0, 0, 6, 6);
                wrap.Children.Add(chip);
            }
            _home.Children.Add(wrap);
        }
    }

    static Border HomeCard(UIElement child)
    {
        var card = new Border { Child = child, Padding = new Thickness(16), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 4, 0, 12) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        return card;
    }

    static TextBlock SectionTitle(string text)
    {
        var t = Ui.Text(text, 16, "TextMain", head: true, weight: FontWeights.Bold);
        t.Margin = new Thickness(2, 18, 0, 8);
        return t;
    }

    UIElement Tile(string name, string? cover, bool liked, Action open)
    {
        FrameworkElement art;
        if (liked)
        {
            var heart = Ui.Icon("I_Heart", "IcoSm");
            heart.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "OnAccent");
            var b = new Border { Width = 48, Height = 48, Child = heart };
            b.SetResourceReference(Border.BackgroundProperty, "Accent");
            art = b;
        }
        else
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            var b = new Border { Width = 48, Height = 48, Child = image, ClipToBounds = true };
            b.SetResourceReference(Border.BackgroundProperty, "BgInput");
            if (cover != null && !App.Settings.MusicDataSaver)
                _ = LoadInto(image, cover);
            else b.Child = Ui.Icon("I_Music", "IcoSm");
            art = b;
        }

        var text = Ui.Text(name, 12.5, "TextMain", weight: FontWeights.SemiBold);
        text.Margin = new Thickness(10, 0, 8, 0);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(art);
        SetColumn(text, 1);
        row.Children.Add(text);

        var button = new Button { Content = row, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(0), ToolTip = name, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, "MusicBare");
        button.SetResourceReference(BackgroundProperty, "BgHover");
        button.Click += (_, _) => open();
        return button;
    }

    static async Task LoadInto(Image image, string url)
    {
        var source = await MusicImages.LoadAsync(url, 96);
        if (source != null) image.Source = source;
    }

    UIElement TrackLine(MusicTrack track, Action play)
    {
        var title = Ui.Text(track.Title, 13, "TextMain");
        var sub = Ui.Text(track.Artist + " · " + ServiceName(track.Service), 11.5, "TextDim");
        var texts = new StackPanel();
        texts.Children.Add(title);
        texts.Children.Add(sub);
        var button = new Button { Content = texts, Padding = new Thickness(8, 6, 8, 6), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, "MusicBare");
        button.Click += (_, _) => play();
        button.MouseEnter += (_, _) => button.SetResourceReference(BackgroundProperty, "BgHover");
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        return button;
    }

    static string ServiceName(string key) => key switch { "spotify" => "Spotify", "deezer" => "Deezer (extrait)", _ => "YouTube Music" };

    void LoadRecent()
    {
        if (_recent.Count > 0) return;
        try
        {
            if (File.Exists(RecentFile))
                _recent = JsonSerializer.Deserialize<List<MusicTrack>>(File.ReadAllText(RecentFile)) ?? new();
        }
        catch { _recent = new(); }
    }

    /// <summary>Note le titre en cours dans « Écoutés récemment ».</summary>
    void RememberRecent(MusicTrack? track)
    {
        if (track == null) return;
        var key = track.Service + ":" + track.Id;
        if (key == _lastRecentKey) return;
        _lastRecentKey = key;
        LoadRecent();
        _recent.RemoveAll(t => t.Service == track.Service && t.Id == track.Id);
        _recent.Insert(0, track);
        if (_recent.Count > 30) _recent.RemoveRange(30, _recent.Count - 30);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            File.WriteAllText(RecentFile, JsonSerializer.Serialize(_recent));
        }
        catch { }
    }

    // ═════════════════ Rechercher ═════════════════

    UIElement BuildSearchView()
    {
        _searchBox.SetResourceReference(StyleProperty, "BareTextBox");
        _searchBox.FontSize = 15;
        _searchBox.Padding = new Thickness(40, 0, 12, 0);
        var icon = Ui.Icon("I_Search", "IcoSm");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.Margin = new Thickness(14, 0, 0, 0);
        icon.IsHitTestVisible = false;
        var placeholder = Ui.Text("Que veux-tu écouter ?", 15, "TextDim");
        placeholder.Margin = new Thickness(42, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        var inner = new Grid();
        inner.Children.Add(_searchBox);
        inner.Children.Add(icon);
        inner.Children.Add(placeholder);
        var frame = new Border { Height = 46, CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(1), Child = inner, Margin = new Thickness(14, 2, 14, 12) };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        DockPanel.SetDock(frame, Dock.Top);

        _searchBox.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _searchBox.Text == "" ? Visibility.Visible : Visibility.Collapsed;
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _searchTimer.Stop(); _ = SearchAsync(); } };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); _ = SearchAsync(); };

        _searchView.Children.Add(frame);
        _searchView.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _searchResults });
        ShowSearchHint();
        return _searchView;
    }

    void ShowSearchHint()
    {
        _searchResults.Children.Clear();
        var hint = Para("Cherche un titre, un artiste ou une playlist. Les résultats viennent de ta bibliothèque et de YouTube Music (sans compte, lecture complète).", dim: true);
        hint.Margin = new Thickness(10, 4, 10, 0);
        _searchResults.Children.Add(hint);
    }

    async Task SearchAsync()
    {
        var query = _searchBox.Text.Trim();
        _searchCts?.Cancel();
        if (query.Length < 2) { ShowSearchHint(); return; }
        var cts = _searchCts = new CancellationTokenSource();

        _searchResults.Children.Clear();

        // 1) Dans la bibliothèque (instantané)
        var localTracks = new List<MusicTrack>();
        var localPlaylists = new List<(string Service, MusicPlaylist Playlist)>();
        foreach (var provider in _providers.All.Where(p => p.IsConnected))
        {
            if (!_libs.TryGetValue(provider.Key, out var lib) || lib == null) { lib = MusicLibrary.Load(provider.Key); _libs[provider.Key] = lib; }
            if (lib == null) continue;
            localTracks.AddRange(lib.Liked.Where(t => Matches(t, query)));
            localPlaylists.AddRange(lib.Playlists.Where(p => p.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Select(p => (provider.Key, p)));
        }
        foreach (var cached in _trackCache.Values) localTracks.AddRange(cached.Where(t => Matches(t, query)));
        localTracks = localTracks.GroupBy(t => t.Service + ":" + t.Id).Select(g => g.First()).Take(15).ToList();

        if (localPlaylists.Count > 0)
        {
            _searchResults.Children.Add(SectionTitle("Playlists"));
            foreach (var (service, playlist) in localPlaylists.Take(6))
            {
                var p = playlist;
                var s = service;
                _searchResults.Children.Add(TrackLine(new MusicTrack { Title = p.Name, Artist = p.Count > 0 ? $"{p.Count} titres" : "Playlist", Service = s },
                    () => { SelectService(s); Navigate(Page.Library); _ = OpenPlaylistAsync(p); }));
            }
        }
        if (localTracks.Count > 0)
        {
            _searchResults.Children.Add(SectionTitle("Dans ta bibliothèque"));
            for (int i = 0; i < localTracks.Count; i++)
            {
                int index = i;
                _searchResults.Children.Add(TrackLine(localTracks[i], () => _ = _player.PlayAsync(localTracks, index)));
            }
        }

        // 2) Sur YouTube Music (sans compte)
        var loading = Ui.Text("Recherche sur YouTube Music…", 12, "TextDim");
        loading.Margin = new Thickness(10, 14, 10, 0);
        _searchResults.Children.Add(loading);
        try
        {
            _anonymousYtm ??= await YtmClient.CreateAnonymousAsync(cts.Token);
            var results = await _anonymousYtm.SearchSongsAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            _searchResults.Children.Remove(loading);
            _searchResults.Children.Add(SectionTitle("Sur YouTube Music"));
            if (results.Count == 0)
                _searchResults.Children.Add(Para("Aucun résultat.", dim: true));
            var list = results.Take(25).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                int index = i;
                _searchResults.Children.Add(TrackLine(list[i], () => _ = _player.PlayAsync(list, index)));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _anonymousYtm = null;
            loading.Text = "YouTube Music ne répond pas : " + ex.Message;
        }
    }

    static bool Matches(MusicTrack t, string query) =>
        t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        t.Artist.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        t.Album.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}
