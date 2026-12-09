using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>Une ligne des listes de Plume Music (playlist, titre ou artiste).</summary>
public sealed class MusicRow : INotifyPropertyChanged
{
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public string Right { get; init; } = "";
    public string ThumbUrl { get; init; } = "";

    /// <summary>MusicTrack, MusicPlaylist ou MusicArtist.</summary>
    public object? Tag { get; init; }

    bool _playing;
    public bool Playing
    {
        get => _playing;
        set
        {
            if (_playing == value) return;
            _playing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Playing)));
        }
    }

    bool ShowThumb => ThumbUrl != "" && !App.Settings.MusicDataSaver;
    public Visibility ThumbVisibility => ShowThumb ? Visibility.Visible : Visibility.Collapsed;

    ImageSource? _thumb;
    bool _thumbStarted;

    /// <summary>
    /// Petite vignette, téléchargée seulement quand la ligne est affichée (liste virtualisée). Le téléchargement passe par
    /// Plume (et non par WPF, dont le cache Internet peut être indisponible) ; la vignette apparaît dès qu'elle est prête.
    /// </summary>
    public ImageSource? Thumb
    {
        get
        {
            if (!ShowThumb) return null;
            if (_thumb != null) return _thumb;
            if ((_thumb = MusicImages.TryGet(ThumbUrl)) != null) return _thumb;
            if (!_thumbStarted)
            {
                _thumbStarted = true;
                _ = LoadThumbAsync();
            }
            return null;
        }
    }

    async Task LoadThumbAsync()
    {
        var image = await MusicImages.LoadAsync(ThumbUrl, 80);
        if (image == null) return;
        _thumb = image;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Contenu de la fenêtre « Plume Music » : bibliothèque native (playlists, titres likés, artistes importés de
/// YouTube Music, Spotify ou Deezer), lecteur, et — en option — l'ancien lecteur web.
/// Tout est dessiné par Plume : pas de page web chargée pour parcourir sa bibliothèque.
/// </summary>
public sealed class PlumeMusicPanel : Grid
{
    // ───── Services ─────
    readonly MusicProviders _providers = new();
    readonly MusicPlayer _player;
    readonly Action<string> _openUrl;
    readonly Action _requestShow;
    readonly Dictionary<string, MusicLibrary?> _libs = new();
    readonly Dictionary<string, List<MusicTrack>> _trackCache = new();
    readonly HashSet<string> _autoSynced = new();
    string _service = "youtube";
    int _tab;                                   // 0 playlists, 1 titres likés, 2 artistes
    List<MusicTrack>? _openTracks;              // une playlist ou un artiste est ouvert
    string _openTitle = "";
    List<MusicTrack> _visibleTracks = new();
    List<MusicRow> _rows = new();
    CancellationTokenSource? _cts;
    bool _busy;

    // ───── Interface ─────
    readonly Border _videoSlot = new() { Height = 2, Background = Brushes.Black, ClipToBounds = true };
    readonly Border _webHost = new();
    readonly DockPanel _library = new();
    readonly ContentControl _setupHost = new();
    readonly DockPanel _libraryBody = new();
    readonly Dictionary<string, Button> _serviceButtons = new();
    readonly Button[] _tabButtons = new Button[3];
    readonly TextBlock _status = Ui.Text("", 12, "TextDim");
    readonly TextBlock _accountText = Ui.Text("", 13, "TextMain", weight: FontWeights.SemiBold);
    readonly TextBlock _syncedText = Ui.Text("", 11.5, "TextDim");
    readonly TextBlock _notes = Ui.Text("", 11.5, "TextDim");
    readonly TextBlock _empty = Ui.Text("", 12.5, "TextDim");
    readonly ListBox _list = new();
    readonly TextBox _filter = new();
    readonly Grid _subHeader = new();
    readonly TextBlock _subTitle = Ui.Text("", 13, "TextMain", weight: FontWeights.SemiBold);
    readonly Button _backButton;
    readonly Button _cancelButton;
    Button _modeLibrary = null!, _modeWeb = null!, _ecoButton = null!;
    bool _videoNeeded;

    // Barre de lecture
    readonly Border _nowPlaying = new() { Visibility = Visibility.Collapsed, BorderThickness = new Thickness(0, 1, 0, 0) };
    readonly TextBlock _title = Ui.Text("", 13, "TextMain", weight: FontWeights.SemiBold);
    readonly TextBlock _artist = Ui.Text("", 11.5, "TextDim");
    readonly Slider _seek = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true };
    readonly TextBlock _timeLeft = Ui.Text("0:00", 11, "TextDim");
    readonly TextBlock _timeRight = Ui.Text("0:00", 11, "TextDim");
    readonly Button _playButton;
    readonly Button _shuffleButton;
    bool _userSeeking;

    // File d'attente (liste de lecture)
    readonly Grid _queueView = new() { Visibility = Visibility.Collapsed };
    readonly ListBox _queueList = new();
    readonly TextBlock _queueTitle = Ui.Text("File d'attente", 13, "TextMain", weight: FontWeights.SemiBold);
    readonly TextBlock _queueCount = Ui.Text("", 11.5, "TextDim");
    List<MusicRow> _queueRows = new();
    List<MusicTrack>? _queueSource;
    Button _queueButton = null!;

    // Pochette du titre en cours
    readonly Border _coverBox = new() { Width = 54, Height = 54, CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
    readonly Image _cover = new() { Stretch = Stretch.UniformToFill };
    string _coverUrl = "";

    public bool WebMode { get; private set; }
    public bool IsPlaying => _player.Playing;

    /// <summary>Passage de la bibliothèque à l'ancien lecteur web (vrai = web).</summary>
    public event Action<bool>? WebModeChanged;
    public event Action? PlayingChanged;

    public PlumeMusicPanel(UIElement webPanel, Action<string> openUrl, Action requestShow)
    {
        _openUrl = openUrl;
        _requestShow = requestShow;
        _player = new MusicPlayer(_providers, _videoSlot);

        _backButton = Ui.TextButton("‹ Retour", "GhostButton", (_, _) => { _openTracks = null; ShowList(); });
        _cancelButton = Ui.TextButton("Annuler", "GhostButton", (_, _) => _cts?.Cancel());
        _cancelButton.Visibility = Visibility.Collapsed;
        _cancelButton.Height = 26;
        _playButton = GlyphButton("", "Lecture / pause", () => _player.TogglePause(), 40);
        _shuffleButton = GlyphButton("", "Lecture aléatoire", ToggleShuffle, 32);

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var modeBar = BuildModeBar();
        SetRow(modeBar, 0);

        BuildLibrary();
        _webHost.Child = webPanel;
        var content = new Grid();
        content.Children.Add(_library);
        content.Children.Add(_webHost);
        BuildQueueView();
        content.Children.Add(_queueView);
        SetRow(content, 1);

        BuildNowPlaying();
        SetRow(_nowPlaying, 2);

        Children.Add(modeBar);
        Children.Add(content);
        Children.Add(_nowPlaying);

        _player.Changed += OnPlayerChanged;
        _player.Progress += OnProgress;
        _player.Notice += message => { _status.Text = message; };
        _player.VideoNeeded += needed => { _videoNeeded = needed; UpdateVideoSlot(); };
        SizeChanged += (_, _) => UpdateVideoSlot();

        SetMode(App.Settings.MusicMode == "web", notify: false);
        var saved = App.Settings.MusicLibService;
        SelectService(saved is "spotify" or "deezer" ? saved : "youtube");
        UpdateEcoButton();
    }

    /// <summary>Ferme le lecteur de Plume Music (libère la mémoire).</summary>
    public void Shutdown() => _player.Shutdown();

    // ═════════════════ Barre du haut ═════════════════

    UIElement BuildModeBar()
    {
        _modeLibrary = ModeButton("Bibliothèque", () => SetMode(false));
        _modeWeb = ModeButton("Lecteur web", () => SetMode(true));
        _modeWeb.ToolTip = "Les sites complets (YouTube Music, Deezer, Spotify) : plus lourd, mais tout y est";
        _ecoButton = Ui.TextButton("", "GhostButton", (_, _) => ToggleSaver());
        _ecoButton.Height = 28;

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_modeLibrary);
        left.Children.Add(_modeWeb);

        var bar = new Grid { Margin = new Thickness(10, 8, 10, 6) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(left);
        SetColumn(_ecoButton, 1);
        bar.Children.Add(_ecoButton);
        return bar;
    }

    static Button ModeButton(string text, Action click)
    {
        var button = Ui.TextButton(text, "GhostButton", (_, _) => click());
        button.Height = 28;
        button.Margin = new Thickness(0, 0, 6, 0);
        return button;
    }

    void SetMode(bool web, bool notify = true)
    {
        WebMode = web;
        _library.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
        _webHost.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        _modeLibrary.SetResourceReference(Control.ForegroundProperty, web ? "TextMain" : "Accent");
        _modeWeb.SetResourceReference(Control.ForegroundProperty, web ? "Accent" : "TextMain");
        _ecoButton.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
        if (!notify) return;
        App.Settings.MusicMode = web ? "web" : "library";
        App.Settings.Save();
        WebModeChanged?.Invoke(web);
    }

    void ToggleSaver()
    {
        App.Settings.MusicDataSaver = !App.Settings.MusicDataSaver;
        App.Settings.Save();
        UpdateEcoButton();
        ShowList();
        _coverUrl = "\u0000"; // force le rechargement de la pochette
        UpdateCover(_player.Current);
        RefreshQueue(true);
    }

    void UpdateEcoButton()
    {
        bool saver = App.Settings.MusicDataSaver;
        _ecoButton.Content = saver ? "Éco ✓" : "Images";
        _ecoButton.SetResourceReference(Control.ForegroundProperty, saver ? "Accent" : "TextDim");
        _ecoButton.ToolTip = saver
            ? "Économie de données : pas de pochettes. Cliquer pour les afficher."
            : "Pochettes affichées (petites images). Cliquer pour économiser des données.";
    }

    // ═════════════════ Bibliothèque ═════════════════

    void BuildLibrary()
    {
        // Choix du service
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 6) };
        foreach (var provider in _providers.All)
        {
            var key = provider.Key;
            var button = new Button { Height = 28, Margin = new Thickness(0, 0, 6, 0) };
            button.SetResourceReference(StyleProperty, "GhostButton");
            button.Click += (_, _) => SelectService(key);
            _serviceButtons[key] = button;
            chips.Children.Add(button);
        }
        DockPanel.SetDock(chips, Dock.Top);

        // Messages (progression, erreurs) et bouton Annuler
        var statusRow = new Grid { Margin = new Thickness(12, 0, 12, 4) };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.None;
        statusRow.Children.Add(_status);
        SetColumn(_cancelButton, 1);
        statusRow.Children.Add(_cancelButton);
        DockPanel.SetDock(statusRow, Dock.Top);

        // Compte connecté
        var syncButton = Ui.TextButton("Synchroniser", "GhostButton", (_, _) => _ = SyncAsync(_providers.Get(_service)));
        syncButton.Height = 26;
        var logoutButton = Ui.TextButton("Se déconnecter", "GhostButton", (_, _) => Disconnect(_providers.Get(_service)));
        logoutButton.Height = 26;
        logoutButton.Margin = new Thickness(6, 0, 0, 0);
        var account = new Grid { Margin = new Thickness(12, 4, 12, 4) };
        account.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        account.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var accountText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        accountText.Children.Add(_accountText);
        accountText.Children.Add(_syncedText);
        var accountButtons = new StackPanel { Orientation = Orientation.Horizontal };
        accountButtons.Children.Add(syncButton);
        accountButtons.Children.Add(logoutButton);
        SetColumn(accountButtons, 1);
        account.Children.Add(accountText);
        account.Children.Add(accountButtons);
        DockPanel.SetDock(account, Dock.Top);

        _notes.TextWrapping = TextWrapping.Wrap;
        _notes.TextTrimming = TextTrimming.None;
        _notes.Margin = new Thickness(12, 0, 12, 6);
        DockPanel.SetDock(_notes, Dock.Top);

        // Onglets et recherche
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 6) };
        for (int i = 0; i < 3; i++)
        {
            int tab = i;
            var button = new Button { Height = 26, Margin = new Thickness(0, 0, 6, 0) };
            button.SetResourceReference(StyleProperty, "GhostButton");
            button.Click += (_, _) => { _tab = tab; _openTracks = null; ShowList(); };
            _tabButtons[i] = button;
            tabs.Children.Add(button);
        }
        DockPanel.SetDock(tabs, Dock.Top);

        _filter.Padding = new Thickness(10, 0, 10, 0);
        _filter.SetResourceReference(StyleProperty, "BareTextBox");
        _filter.TextChanged += (_, _) => ShowList();
        var placeholder = Ui.Text("Filtrer…", 13, "TextDim");
        placeholder.Margin = new Thickness(12, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        placeholder.Opacity = 0.6;
        _filter.TextChanged += (_, _) => placeholder.Visibility = _filter.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        var filterInner = new Grid();
        filterInner.Children.Add(placeholder);
        filterInner.Children.Add(_filter);
        var filterFrame = new Border { Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = filterInner, Margin = new Thickness(12, 0, 12, 6) };
        filterFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        filterFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        DockPanel.SetDock(filterFrame, Dock.Top);

        // En-tête d'une playlist ouverte : retour et « Tout lire »
        var playAll = Ui.TextButton("▶ Tout lire", "GhostButton", (_, _) => PlayAll());
        playAll.Height = 26;
        _backButton.Height = 26;
        _subHeader.Margin = new Thickness(12, 0, 12, 6);
        _subHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _subHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _subHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _subTitle.Margin = new Thickness(10, 0, 10, 0);
        SetColumn(_subTitle, 1);
        var shuffleAll = Ui.TextButton("Aléatoire", "GhostButton", (_, _) => PlayAll(shuffle: true));
        shuffleAll.Height = 26;
        var playButtons = new StackPanel { Orientation = Orientation.Horizontal };
        playButtons.Children.Add(playAll);
        playButtons.Children.Add(shuffleAll);
        SetColumn(playButtons, 2);
        _subHeader.Children.Add(_backButton);
        _subHeader.Children.Add(_subTitle);
        _subHeader.Children.Add(playButtons);
        DockPanel.SetDock(_subHeader, Dock.Top);

        // Liste virtualisée
        _list.SetResourceReference(StyleProperty, "MusicList");
        _list.ItemTemplate = (DataTemplate)Application.Current.FindResource("MusicRowTemplate");
        _list.Margin = new Thickness(6, 0, 6, 6);
        _list.PreviewMouseLeftButtonUp += ListClick;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.TextTrimming = TextTrimming.None;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Top;
        _empty.Margin = new Thickness(24, 30, 24, 0);
        _empty.TextAlignment = TextAlignment.Center;
        var listArea = new Grid();
        listArea.Children.Add(_list);
        listArea.Children.Add(_empty);

        _libraryBody.Children.Add(account);
        _libraryBody.Children.Add(_notes);
        _libraryBody.Children.Add(tabs);
        _libraryBody.Children.Add(filterFrame);
        _libraryBody.Children.Add(_subHeader);
        _libraryBody.Children.Add(listArea);

        var host = new Grid();
        host.Children.Add(_setupHost);
        host.Children.Add(_libraryBody);

        _library.Children.Add(chips);
        _library.Children.Add(statusRow);
        _library.Children.Add(host);
    }

    void SelectService(string key)
    {
        _service = key;
        _openTracks = null;
        _tab = 0;
        _filter.Text = "";
        App.Settings.MusicLibService = key;
        App.Settings.Save();
        RefreshServiceView();
    }

    void UpdateServiceButtons()
    {
        foreach (var provider in _providers.All)
        {
            var button = _serviceButtons[provider.Key];
            bool selected = provider.Key == _service;

            var text = new TextBlock { FontSize = 12 };
            var dot = new Run("● ") { FontSize = 9 };
            dot.SetResourceReference(TextElement.ForegroundProperty, provider.IsConnected ? "Accent" : "TextDim");
            text.Inlines.Add(dot);
            text.Inlines.Add(new Run(provider.Name));
            button.Content = text;
            button.SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "TextMain");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    void RefreshServiceView()
    {
        UpdateServiceButtons();
        var provider = _providers.Get(_service);

        if (!provider.IsConnected)
        {
            _setupHost.Content = BuildSetup(provider);
            _setupHost.Visibility = Visibility.Visible;
            _libraryBody.Visibility = Visibility.Collapsed;
            if (!_busy) _status.Text = "";
            return;
        }

        _setupHost.Visibility = Visibility.Collapsed;
        _libraryBody.Visibility = Visibility.Visible;
        if (!_libs.TryGetValue(provider.Key, out var lib))
        {
            lib = MusicLibrary.Load(provider.Key);
            _libs[provider.Key] = lib;
        }

        _accountText.Text = provider.Name + (provider.Account != "" ? " · " + provider.Account : "");
        _syncedText.Text = lib == null ? "Pas encore synchronisé" : "Synchronisé " + Ago(lib.SyncedAt);
        _notes.Text = lib == null ? "" : string.Join("\n", lib.Notes);
        _notes.Visibility = _notes.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        ShowList();

        // Jamais importé : on le fait une fois (puis seulement à la demande, pour ne pas consommer de données)
        if (lib == null && !_busy && _autoSynced.Add(provider.Key)) _ = SyncAsync(provider);
    }

    static string Ago(DateTime time)
    {
        var d = DateTime.Now - time;
        if (d.TotalMinutes < 1) return "à l'instant";
        if (d.TotalHours < 1) return $"il y a {(int)d.TotalMinutes} min";
        if (d.TotalDays < 1) return $"il y a {(int)d.TotalHours} h";
        return $"il y a {(int)d.TotalDays} j";
    }

    // ───── Listes ─────

    void ShowList()
    {
        var provider = _providers.Get(_service);
        _libs.TryGetValue(provider.Key, out var lib);
        lib ??= new MusicLibrary();
        string filter = _filter.Text.Trim();

        bool Match(string first, string second) =>
            filter == "" || first.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                         || second.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        var rows = new List<MusicRow>();
        var tracks = new List<MusicTrack>();

        void AddTracks(IEnumerable<MusicTrack> source)
        {
            foreach (var t in source)
            {
                var line = t.Artist + (t.Album != "" ? " · " + t.Album : "");
                if (!Match(t.Title, line)) continue;
                rows.Add(new MusicRow
                {
                    Title = t.Title, Sub = line, ThumbUrl = t.Cover, Tag = t,
                    Right = t.DurationSec > 0 ? $"{t.DurationSec / 60}:{t.DurationSec % 60:00}" : "",
                });
                tracks.Add(t);
            }
        }

        string emptyText;
        if (_openTracks != null)
        {
            AddTracks(_openTracks);
            emptyText = "Aucun titre.";
        }
        else if (_tab == 0)
        {
            foreach (var p in lib.Playlists)
            {
                if (!Match(p.Name, p.Owner)) continue;
                rows.Add(new MusicRow
                {
                    Title = p.Name,
                    Sub = (p.Count > 0 ? $"{p.Count} titres" : "Playlist") + (p.Owner != "" ? " · " + p.Owner : "") + (p.Readable ? "" : " · illisible (limite Spotify)"),
                    ThumbUrl = p.Cover, Tag = p,
                });
            }
            emptyText = "Aucune playlist importée.";
        }
        else if (_tab == 1)
        {
            AddTracks(lib.Liked);
            emptyText = provider.Key == "youtube" ? "Aucune vidéo likée importée." : "Aucun titre liké importé.";
        }
        else
        {
            foreach (var a in lib.Artists)
            {
                if (!Match(a.Name, "")) continue;
                rows.Add(new MusicRow { Title = a.Name, Sub = provider.Key == "deezer" ? "Titres les plus écoutés" : "Ouvrir sa page", ThumbUrl = a.Image, Tag = a });
            }
            emptyText = "Aucun artiste importé.";
        }

        _rows = rows;
        _visibleTracks = tracks;
        _list.ItemsSource = rows;
        _empty.Text = emptyText;
        _empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string[] names = { "Playlists", provider.Key == "youtube" ? "Likes" : "Titres likés", provider.Key == "youtube" ? "Abonnements" : "Artistes" };
        int[] counts = { lib.Playlists.Count, lib.Liked.Count, lib.Artists.Count };
        for (int i = 0; i < 3; i++)
        {
            _tabButtons[i].Content = $"{names[i]} {counts[i]}";
            _tabButtons[i].SetResourceReference(Control.ForegroundProperty, i == _tab && _openTracks == null ? "Accent" : "TextMain");
        }

        // « Retour / Tout lire » : dans une playlist ouverte, et pour les titres likés
        bool inside = _openTracks != null;
        _subHeader.Visibility = inside || _tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        _backButton.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
        _subTitle.Text = inside ? _openTitle : (provider.Key == "youtube" ? "Vidéos likées" : "Titres likés");
        MarkPlaying();
    }

    void ListClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(_list, source) is not ListBoxItem item) return;
        if (item.DataContext is not MusicRow row) return;

        switch (row.Tag)
        {
            case MusicTrack:
                int index = _rows.IndexOf(row);
                if (index >= 0 && index < _visibleTracks.Count) _ = _player.PlayAsync(_visibleTracks, index);
                break;
            case MusicPlaylist playlist:
                _ = OpenPlaylistAsync(playlist);
                break;
            case MusicArtist artist:
                _ = OpenArtistAsync(artist);
                break;
        }
    }

    void PlayAll(bool shuffle = false)
    {
        if (_visibleTracks.Count == 0) return;
        if (shuffle != _player.Shuffle) { _player.Shuffle = shuffle; UpdateShuffleButton(); }
        _ = _player.PlayAsync(_visibleTracks, shuffle ? Random.Shared.Next(_visibleTracks.Count) : 0);
    }

    async Task OpenPlaylistAsync(MusicPlaylist playlist)
    {
        if (_busy) return;
        var provider = _providers.Get(_service);
        if (!playlist.Readable)
        {
            _status.Text = "Spotify ne permet plus de lire les playlists que tu ne possèdes pas (limite de son API).";
            return;
        }

        var key = provider.Key + ":" + playlist.Id;
        if (!_trackCache.TryGetValue(key, out var tracks))
        {
            var ct = BeginBusy($"Chargement de « {playlist.Name} »…");
            try
            {
                tracks = await provider.PlaylistTracksAsync(playlist, ct);
                _trackCache[key] = tracks;
                _status.Text = "";
            }
            catch (OperationCanceledException) { _status.Text = "Annulé."; return; }
            catch (Exception ex) { _status.Text = ex.Message; return; }
            finally { EndBusy(); }
        }
        if (provider.Key != _service) return; // l'utilisateur a changé de service entre-temps
        _openTracks = tracks;
        _openTitle = playlist.Name;
        _filter.Text = "";
        ShowList();
    }

    async Task OpenArtistAsync(MusicArtist artist)
    {
        var provider = _providers.Get(_service);
        if (provider.Key != "deezer")
        {
            // YouTube et Spotify ne livrent pas les titres d'un artiste : on ouvre sa page dans un onglet
            if (artist.Url != "") _openUrl(artist.Url);
            return;
        }
        if (_busy) return;
        var ct = BeginBusy($"Chargement de {artist.Name}…");
        try
        {
            var tracks = await provider.ArtistTracksAsync(artist, ct);
            _status.Text = "";
            if (provider.Key != _service) return;
            _openTracks = tracks;
            _openTitle = artist.Name;
            _filter.Text = "";
            ShowList();
        }
        catch (OperationCanceledException) { _status.Text = "Annulé."; }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { EndBusy(); }
    }

    // ───── Synchronisation, connexion ─────

    CancellationToken BeginBusy(string message)
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _busy = true;
        _status.Text = message;
        _cancelButton.Visibility = Visibility.Visible;
        return _cts.Token;
    }

    void EndBusy()
    {
        _busy = false;
        _cancelButton.Visibility = Visibility.Collapsed;
    }

    async Task SyncAsync(MusicProvider provider)
    {
        if (_busy) return;
        var ct = BeginBusy("Synchronisation…");
        var progress = new Progress<string>(message => { if (_busy) _status.Text = message; });
        try
        {
            var lib = await provider.SyncAsync(progress, ct);
            lib.Save(provider.Key);
            _libs[provider.Key] = lib;
            _status.Text = $"{lib.Playlists.Count} playlists, {lib.Liked.Count} titres likés, {lib.Artists.Count} artistes importés.";
        }
        catch (OperationCanceledException) { _status.Text = "Synchronisation annulée."; }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { EndBusy(); }
        RefreshServiceView();
    }

    async Task ConnectAsync(MusicProvider provider, Dictionary<string, string> values, string? input)
    {
        if (_busy) return;
        var ct = BeginBusy(input == "login" ? "Connecte-toi dans l'onglet qui vient de s'ouvrir : Plume continue tout seul ensuite…"
            : provider.Key == "deezer" ? "Vérification du profil…" : "Connexion : termine dans ton navigateur…");
        try
        {
            provider.SaveKeys(values);
            await provider.ConnectAsync(input, ct);
            // La fenêtre s'est rangée quand le navigateur est passé devant : on la ramène
            _requestShow();
            _status.Text = "Connecté. Import de ta bibliothèque…";
        }
        catch (OperationCanceledException) { _status.Text = "Connexion annulée."; EndBusy(); RefreshServiceView(); return; }
        catch (Exception ex) { _status.Text = ex.Message; EndBusy(); RefreshServiceView(); _requestShow(); return; }
        EndBusy();
        _trackCache.Clear();
        _libs.Remove(provider.Key);
        _autoSynced.Remove(provider.Key);
        await SyncAsync(provider);
    }

    void Disconnect(MusicProvider provider)
    {
        // Si la musique en cours vient de ce service, on l'arrête
        if (_player.Current?.Service == provider.Key) _player.Shutdown();
        provider.Disconnect();
        _libs.Remove(provider.Key);
        foreach (var key in _trackCache.Keys.Where(k => k.StartsWith(provider.Key + ":")).ToList()) _trackCache.Remove(key);
        _openTracks = null;
        _status.Text = "Déconnecté. Tes clés d'application restent enregistrées pour te reconnecter.";
        RefreshServiceView();
    }

    // ═════════════════ Configuration d'un service ═════════════════

    UIElement BuildSetup(MusicProvider provider)
    {
        var stack = new StackPanel { Margin = new Thickness(12, 4, 12, 12) };

        stack.Children.Add(Para(provider.Key switch
        {
            "spotify" => "Lecture complète avec un compte Spotify Premium. Spotify demande de créer ta propre « app » (gratuit, 2 minutes) : Plume Music ne contient aucune clé partagée.",
            "youtube" => "Importe ta bibliothèque YouTube Music (playlists, titres likés ou enregistrés, artistes). Lecture complète, avec la vidéo visible (règle de YouTube).",
            _ => "Deezer ne crée plus de nouvelles clés d'API pour les particuliers (depuis octobre 2025) : Plume Music lit ton profil public, sans mot de passe. Lecture limitée aux extraits de 30 secondes que Deezer fournit.",
        }, dim: false));

        var inputs = new Dictionary<string, TextBox>();
        string? existing;

        // Connexion directe (sans clé) : on se connecte au site dans un onglet de Plume, et Plume lit la bibliothèque avec cette session
        Panel target = stack;
        if (provider.BrowserLoginUrl is { } loginUrl)
        {
            var login = Ui.TextButton("Se connecter avec mon compte", "AccentButton", async (_, _) =>
            {
                if (_busy) return;
                if (!await provider.HasBrowserSessionAsync()) _openUrl(loginUrl);
                await ConnectAsync(provider, new Dictionary<string, string>(), "login");
            });
            login.Margin = new Thickness(0, 2, 0, 6);
            stack.Children.Add(login);
            stack.Children.Add(Para(provider.Key == "youtube"
                ? "Un onglet de Plume s'ouvre sur YouTube Music : connecte-toi (si tu l'es déjà, c'est immédiat). Aucune clé à créer. Méthode non officielle : elle peut cesser de fonctionner si YouTube change son site."
                : "Un onglet de Plume s'ouvre sur Deezer : connecte-toi (si tu l'es déjà, c'est immédiat). Aucune clé à créer, et plus besoin de coller l'adresse de ton profil. L'import ne voit que ce qui est public : rends tes playlists et favoris publics dans les réglages de confidentialité de Deezer. Méthode non officielle.", dim: true));

            var advanced = new StackPanel { Visibility = Visibility.Collapsed };
            var toggle = Ui.TextButton("Avancé ▾", "GhostButton", (_, _) => { });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Click += (_, _) =>
            {
                bool open = advanced.Visibility != Visibility.Visible;
                advanced.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = open ? "Avancé ▴" : "Avancé ▾";
            };
            stack.Children.Add(toggle);
            stack.Children.Add(advanced);
            target = advanced;
        }

        switch (provider.Key)
        {
            case "spotify":
                target.Children.Add(Steps(
                    "1. Ouvre le tableau de bord développeur Spotify et crée une app (compte Premium requis par Spotify, 5 comptes maximum).",
                    "2. Coche « Web API » et « Web Playback SDK ».",
                    "3. Dans « Redirect URIs », ajoute exactement l'adresse ci-dessous.",
                    "4. Copie le « Client ID » de l'app et colle-le ici."));
                target.Children.Add(Ui.TextButton("Ouvrir le tableau de bord Spotify", "GhostButton",
                    (_, _) => _openUrl("https://developer.spotify.com/dashboard")));
                target.Children.Add(Spaced(Para("Adresse de redirection à copier :", dim: true)));
                target.Children.Add(CopyField(SpotifyProvider.RedirectUri));
                inputs["clientId"] = AddField(target, "Client ID", MusicAuth.Get("spotify.clientId"));
                break;

            case "youtube":
                target.Children.Add(Steps(
                    "1. Ouvre la console Google Cloud et crée un projet.",
                    "2. « API et services » › Bibliothèque : active « YouTube Data API v3 ».",
                    "3. Écran de consentement OAuth : type « Externe », ajoute ton adresse Gmail comme utilisateur test, et ajoute la portée « youtube.readonly ». Pour ne pas te reconnecter chaque semaine, passe l'application « En production ».",
                    "4. Identifiants › Créer des identifiants › ID client OAuth › type « Application de bureau ». Colle l'ID client et le code secret ici."));
                target.Children.Add(Ui.TextButton("Ouvrir la console Google Cloud", "GhostButton",
                    (_, _) => _openUrl("https://console.cloud.google.com/apis/credentials")));
                inputs["clientId"] = AddField(target, "ID client", MusicAuth.Get("google.clientId"));
                inputs["clientSecret"] = AddField(target, "Code secret du client", MusicAuth.Get("google.clientSecret"));
                break;

            default:
                target.Children.Add(Steps(
                    "1. Ouvre Deezer, va sur ton profil et copie son adresse (elle finit par …/profile/123456).",
                    "2. Dans les réglages de confidentialité de Deezer, rends visibles tes playlists, tes titres et artistes favoris.",
                    "3. Colle l'adresse du profil (ou juste le numéro) ici."));
                target.Children.Add(Ui.TextButton("Ouvrir Deezer", "GhostButton", (_, _) => _openUrl("https://www.deezer.com/")));
                existing = MusicAuth.Get("deezer.user");
                inputs["profile"] = AddField(target, "Adresse du profil Deezer", existing);
                break;
        }

        var connect = Ui.TextButton(provider.Key == "deezer" ? "Importer mon profil" : "Se connecter", "AccentButton", (_, _) =>
        {
            var values = inputs.ToDictionary(kv => kv.Key, kv => kv.Value.Text.Trim());
            values.TryGetValue("profile", out var profile);
            _ = ConnectAsync(provider, values, profile);
        });
        connect.Margin = new Thickness(0, 14, 0, 0);
        target.Children.Add(connect);

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
    }

    static TextBlock Para(string text, bool dim = false)
    {
        var t = Ui.Text(text, 12.5, dim ? "TextDim" : "TextMain");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.Margin = new Thickness(0, 4, 0, 8);
        return t;
    }

    static UIElement Spaced(UIElement element)
    {
        if (element is FrameworkElement fe) fe.Margin = new Thickness(0, 10, 0, 4);
        return element;
    }

    static UIElement Steps(params string[] steps)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var step in steps) panel.Children.Add(Para(step, dim: true));
        return panel;
    }

    TextBox AddField(Panel parent, string label, string value)
    {
        var caption = Ui.Text(label, 11.5, "TextDim");
        caption.Margin = new Thickness(0, 10, 0, 4);
        parent.Children.Add(caption);

        var box = new TextBox { Text = value, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        var frame = new Border { Height = 34, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = box };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        parent.Children.Add(frame);
        return box;
    }

    static UIElement CopyField(string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        var copy = Ui.TextButton("Copier", "GhostButton", (_, _) =>
        {
            try { Clipboard.SetText(text); } catch { /* presse-papiers occupé */ }
        });
        copy.Height = 26;
        copy.Margin = new Thickness(0, 0, 4, 0);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(box);
        SetColumn(copy, 1);
        row.Children.Add(copy);

        var frame = new Border { Height = 34, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = row };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        return frame;
    }

    // ═════════════════ Lecteur ═════════════════

    void BuildNowPlaying()
    {
        _nowPlaying.SetResourceReference(Border.BorderBrushProperty, "Border");
        _nowPlaying.SetResourceReference(Border.BackgroundProperty, "BgPanel");

        // Pochette, titre en cours, file d'attente et bouton Arrêter
        var stop = Ui.IconButton("I_Close", "Arrêter la lecture (libère la mémoire)", (_, _) => _player.Shutdown(), 26);
        _queueButton = Ui.IconButton("I_Menu", "Liste de lecture", (_, _) => ToggleQueue(), 30);
        _queueButton.Margin = new Thickness(0, 0, 4, 0);
        _coverBox.Child = _cover;
        _coverBox.SetResourceReference(Border.BackgroundProperty, "BgInput");
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_artist);
        var head = new Grid { Margin = new Thickness(12, 10, 8, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_coverBox);
        SetColumn(titles, 1);
        head.Children.Add(titles);
        SetColumn(_queueButton, 2);
        head.Children.Add(_queueButton);
        SetColumn(stop, 3);
        head.Children.Add(stop);

        // Barre de progression
        _seek.PreviewMouseLeftButtonDown += (_, _) => _userSeeking = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) =>
        {
            _player.Seek(_seek.Value);
            _userSeeking = false;
        };
        _seek.ValueChanged += (_, _) => { if (_userSeeking) _timeLeft.Text = Time(_seek.Value); };
        var seekRow = new Grid { Margin = new Thickness(12, 4, 12, 0) };
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _timeLeft.Width = 40;
        _timeRight.Width = 40;
        _timeRight.TextAlignment = TextAlignment.Right;
        _seek.Margin = new Thickness(6, 0, 6, 0);
        seekRow.Children.Add(_timeLeft);
        SetColumn(_seek, 1);
        seekRow.Children.Add(_seek);
        SetColumn(_timeRight, 2);
        seekRow.Children.Add(_timeRight);

        // Boutons
        var previous = GlyphButton("", "Précédent", () => _ = _player.PreviousAsync(), 32);
        var next = GlyphButton("", "Suivant", () => _ = _player.NextAsync(), 32);
        var center = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        center.Children.Add(previous);
        center.Children.Add(_playButton);
        center.Children.Add(next);

        var volume = new Slider { Minimum = 0, Maximum = 1, Value = _player.Volume, Width = 84, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        volume.ValueChanged += (_, e) => _player.SetVolume(e.NewValue);
        volume.PreviewMouseLeftButtonUp += (_, _) => App.Settings.Save();
        var volumeIcon = Ui.Icon("I_Volume", "IcoSm");
        volumeIcon.Margin = new Thickness(0, 0, 6, 0);
        var volumeBox = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        volumeBox.Children.Add(volumeIcon);
        volumeBox.Children.Add(volume);

        var controls = new Grid { Margin = new Thickness(8, 2, 12, 8) };
        for (int i = 0; i < 3; i++) controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _shuffleButton.HorizontalAlignment = HorizontalAlignment.Left;
        controls.Children.Add(_shuffleButton);
        SetColumn(center, 1);
        controls.Children.Add(center);
        SetColumn(volumeBox, 2);
        controls.Children.Add(volumeBox);

        var stack = new StackPanel();
        stack.Children.Add(_videoSlot);
        stack.Children.Add(head);
        stack.Children.Add(seekRow);
        stack.Children.Add(controls);
        _nowPlaying.Child = stack;
        _playButton.Content = Ui.Icon("I_Play", "IcoSm");
        UpdateShuffleButton();
    }

    static Button GlyphButton(string glyph, string tooltip, Action click, double size)
    {
        var text = new TextBlock { Text = glyph, FontSize = size >= 40 ? 18 : 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        var button = new Button { Width = size, Height = size, ToolTip = tooltip, Content = text };
        button.SetResourceReference(StyleProperty, "FlatButton");
        button.Click += (_, _) => click();
        return button;
    }

    void ToggleShuffle()
    {
        _player.Shuffle = !_player.Shuffle;
        UpdateShuffleButton();
    }

    void UpdateShuffleButton()
    {
        if (_shuffleButton.Content is TextBlock text)
            text.SetResourceReference(TextBlock.ForegroundProperty, _player.Shuffle ? "Accent" : "TextDim");
        _shuffleButton.ToolTip = _player.Shuffle ? "Lecture aléatoire : activée" : "Lecture aléatoire : désactivée";
    }

    /// <summary>La vidéo YouTube reste entièrement visible (min. 200×200 px, règle de l'API YouTube) ; sinon l'emplacement est réduit à 2 px.</summary>
    void UpdateVideoSlot()
    {
        if (!_videoNeeded) { _videoSlot.Height = 2; return; }
        double width = ActualWidth > 0 ? ActualWidth : 440;
        double max = Math.Max(200, ActualHeight * 0.45);
        _videoSlot.Height = Math.Clamp(width * 9 / 16, 200, max);
    }

    void OnPlayerChanged()
    {
        var current = _player.Current;
        _nowPlaying.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        _title.Text = current?.Title ?? "";
        _artist.Text = current?.Artist ?? "";
        _playButton.Content = null;
        var icon = Ui.Icon(_player.Playing ? "I_Pause" : "I_Play", "IcoSm");
        _playButton.Content = icon;
        if (current == null)
        {
            _seek.Value = 0;
            _timeLeft.Text = _timeRight.Text = "0:00";
        }
        else
        {
            _seek.Maximum = Math.Max(1, _player.Duration);
            _timeRight.Text = Time(_player.Duration);
        }
        UpdateCover(current);
        if (current == null) _queueView.Visibility = Visibility.Collapsed;
        RefreshQueue(false);
        UpdateQueueButton();
        MarkPlaying();
        PlayingChanged?.Invoke();
    }

    async void UpdateCover(MusicTrack? current)
    {
        string url = current != null && !App.Settings.MusicDataSaver ? current.Cover : "";
        if (url == _coverUrl) return;
        _coverUrl = url;
        if (url == "")
        {
            _cover.Source = null;
            _coverBox.Visibility = Visibility.Collapsed;
            return;
        }
        var image = await MusicImages.LoadAsync(url, 108);
        if (_coverUrl != url) return; // un autre titre est passé entre-temps
        _cover.Source = image;
        _coverBox.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────── File d'attente ─────────

    void BuildQueueView()
    {
        _queueView.SetResourceReference(Panel.BackgroundProperty, "BgDeep");

        var close = Ui.TextButton("Fermer", "GhostButton", (_, _) => ToggleQueue());
        close.Height = 26;
        var titles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_queueTitle);
        _queueCount.Margin = new Thickness(8, 0, 0, 0);
        _queueCount.VerticalAlignment = VerticalAlignment.Center;
        titles.Children.Add(_queueCount);
        var header = new Grid { Margin = new Thickness(12, 4, 12, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(titles);
        SetColumn(close, 1);
        header.Children.Add(close);

        _queueList.SetResourceReference(StyleProperty, "MusicList");
        _queueList.ItemTemplate = (DataTemplate)Application.Current.FindResource("MusicRowTemplate");
        _queueList.Margin = new Thickness(6, 0, 6, 6);
        _queueList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject source) return;
            if (ItemsControl.ContainerFromElement(_queueList, source) is not ListBoxItem item || item.DataContext is not MusicRow row) return;
            int index = _queueRows.IndexOf(row);
            if (index >= 0) _ = _player.JumpAsync(index);
        };

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_queueList);
        _queueView.Children.Add(dock);
    }

    void ToggleQueue()
    {
        if (_queueView.Visibility == Visibility.Visible) _queueView.Visibility = Visibility.Collapsed;
        else if (_player.Queue.Count > 0)
        {
            _queueView.Visibility = Visibility.Visible;
            RefreshQueue(true);
        }
        UpdateQueueButton();
    }

    void UpdateQueueButton() =>
        _queueButton.Opacity = _queueView.Visibility == Visibility.Visible ? 1 : 0.65;

    void RefreshQueue(bool force)
    {
        if (_queueView.Visibility != Visibility.Visible) return;
        var queue = _player.Queue;
        int current = _player.Index;

        if (force || !ReferenceEquals(_queueSource, queue))
        {
            _queueSource = queue;
            _queueRows = queue.Select((t, i) => new MusicRow
            {
                Title = t.Title,
                Sub = t.Artist,
                ThumbUrl = t.Cover,
                Right = t.DurationSec > 0 ? $"{t.DurationSec / 60}:{t.DurationSec % 60:00}" : "",
                Tag = t,
                Playing = i == current,
            }).ToList();
            _queueList.ItemsSource = _queueRows;
        }
        else
        {
            for (int i = 0; i < _queueRows.Count; i++) _queueRows[i].Playing = i == current;
        }

        _queueCount.Text = queue.Count == 0 ? "" : $"{current + 1} / {queue.Count}" + (_player.Shuffle ? " · aléatoire" : "");
        if (current >= 0 && current < _queueRows.Count)
        {
            var row = _queueRows[current];
            Dispatcher.BeginInvoke(new Action(() => _queueList.ScrollIntoView(row)), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    void OnProgress()
    {
        _seek.Maximum = Math.Max(1, _player.Duration);
        if (!_userSeeking)
        {
            _seek.Value = Math.Min(_player.Position, _seek.Maximum);
            _timeLeft.Text = Time(_player.Position);
        }
        _timeRight.Text = Time(_player.Duration);
    }

    static string Time(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Met en couleur la ligne du titre en cours.</summary>
    void MarkPlaying()
    {
        var current = _player.Current;
        foreach (var row in _rows)
            row.Playing = current != null && row.Tag is MusicTrack t && t.Service == current.Service && t.Id == current.Id;
    }
}
