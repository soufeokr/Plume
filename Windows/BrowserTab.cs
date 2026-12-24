using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf;
using CefSharp.DevTools;

namespace Plume;

/// <summary>Un onglet : sa vue web, son en-tête dans la barre d'onglets et son compteur de blocage.</summary>
public partial class BrowserTab
{
    public const string StartHost = "plume.local";

    /// <summary>Scripts ajoutés à chaque page de l'onglet, à sa création (fournis par la fenêtre).</summary>
    public static Func<BrowserTab, IEnumerable<string>>? ExtraScripts;

    /// <summary>Le document de la page est chargé (styles des GX Mods, shaders…).</summary>
    public static event Action<BrowserTab>? PageReady;

    /// <summary>Page de nouvel onglet, aux couleurs du thème.</summary>
    public static string StartUrlFor(bool isPrivate)
    {
        var t = ThemeManager.Current;
        string P(string v) => Uri.EscapeDataString(v);
        return $"https://{StartHost}/start.html?s={P(App.Settings.SearchUrl)}" +
               $"&a={P(Theme.Hex(ThemeManager.Accent))}&bg={P(t.BgDeep)}&in={P(t.BgInput)}" +
               $"&bd={P(t.Border)}&tx={P(t.TextMain)}&dm={P(t.TextDim)}&l={(t.IsLight ? 1 : 0)}" +
               (isPrivate ? "&p=1" : "");
    }

    public static string StartUrl => StartUrlFor(false);

    /// <summary>
    /// Sites pour lesquels l'utilisateur a accepté le HTTP non chiffré (jusqu'à la fermeture de Plume).
    /// Les onglets privés ont leur propre liste : rien ne passe d'un mode à l'autre.
    /// </summary>
    static readonly HashSet<string> HttpAllowedNormal = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> HttpAllowedPrivate = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> HttpAllowed => IsPrivate ? HttpAllowedPrivate : HttpAllowedNormal;

    /// <summary>La prochaine navigation est demandée par Plume lui-même (barre d'adresse, accueil…).</summary>
    bool _plumeNavigating;

    /// <summary>
    /// Vue web de l'onglet. Un onglet pas encore ouvert, ou déchargé après une longue inactivité,
    /// a une vue vide (sans moteur web) : elle ne coûte presque rien en mémoire.
    /// </summary>
    public Grid WebView { get; } = new();
    /// <summary>La page elle-même (moteur Chromium) ; null tant que l'onglet n'est pas ouvert, ou s'il a été déchargé.</summary>
    public ChromiumWebBrowser? Browser { get; private set; }
    DevToolsClient? _devTools;
    public Border Header { get; }

    public bool IsPrivate { get; }
    /// <summary>La page a reçu une feuille de style de Plume (shader, GX Mod) qu'il faudra retirer si on les coupe.</summary>
    public bool HasGxStyle { get; set; }
    public string Title { get; private set; } = "Accès rapide";
    public ImageSource? Favicon { get; private set; }
    public int BlockedCount { get; private set; }
    public int BlockedPopups { get; private set; }
    public bool IsLoading { get; private set; }

    /// <summary>Numéro de l'onglet pour les extensions (chrome.tabs).</summary>
    public int ExtId { get; } = Interlocked.Increment(ref _nextExtId);
    static int _nextExtId;
    public bool IsReady => Browser != null;

    /// <summary>Prépare le moteur web de l'onglet (fourni par la fenêtre : environnement, profil, extensions).</summary>
    public Func<BrowserTab, Task>? Loader;
    Task? _loadTask;
    // Zoom de la page au moment du déchargement, remis au rechargement
    double? _savedZoom;

    /// <summary>Adresse à charger plus tard (onglets restaurés : chargés seulement quand on les ouvre).</summary>
    public string? PendingUrl
    {
        get => _pendingUrl;
        set
        {
            _pendingUrl = value;
            // Onglet pas encore chargé : on affiche le nom du site plutôt que « Nouvel onglet »
            if (value != null && !IsInternalUrl(value) && TryHost(value) is { Length: > 0 } host)
            {
                _title.Text = host.StartsWith("www.") ? host[4..] : host;
                Header.ToolTip = value;
                if (Favicon == null) LoadCachedFavicon(host);
            }
            UpdateIcon();
        }
    }
    string? _pendingUrl;

    /// <summary>Adresse réelle de la page (y compris les pages internes de Plume).</summary>
    public string RawUrl => _internalUrl ?? PendingUrl ?? _address ?? "";
    string? _address;
    /// <summary>Adresse qui n'a pas pu s'ouvrir (page d'erreur du moteur affichée), ou null.</summary>
    string? _failed;
    public bool IsLoadFailed => _failed != null;

    /// <summary>Adresse affichée : vide pour les pages internes (nouvel onglet), l'adresse demandée pour l'avertissement HTTPS.</summary>
    public string Url
    {
        get
        {
            var u = RawUrl;
            if (u == "about:blank") return "";
            if (!IsInternalUrl(u)) return u;
            if (IsHttpsWarning && Uri.TryCreate(u, UriKind.Absolute, out var w))
                return QueryValue(w, "u") ?? "";
            return "";
        }
    }

    /// <summary>Page interne de Plume (nouvel onglet, avertissement…).</summary>
    public bool IsInternalPage => _internalUrl != null || IsInternalUrl(RawUrl) || RawUrl == "about:blank" || RawUrl == "";

    /// <summary>Page « Ce site ne propose pas de connexion sécurisée ».</summary>
    public bool IsHttpsWarning => IsWarningUrl(RawUrl);

    static bool IsInternalUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        string.Equals(u.Host, StartHost, StringComparison.OrdinalIgnoreCase);

    static bool IsWarningUrl(string? url) =>
        IsInternalUrl(url) && new Uri(url!).AbsolutePath == "/https-warning.html";

    /// <summary>Connexion chiffrée vers le site affiché.</summary>
    public bool IsSecure => _failed == null && RawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !IsInternalPage;

    /// <summary>Déclenché quand le titre, l'adresse, l'icône, le chargement ou le compteur change.</summary>
    public event Action<BrowserTab>? Changed;
    public event Action<BrowserTab>? CloseRequested;
    public event Action<BrowserTab>? SelectRequested;
    /// <summary>Le site veut ouvrir une nouvelle fenêtre (lien target=_blank, pop-up de connexion…).</summary>
    /// <summary>(adresse, à l'arrière-plan) : la page veut ouvrir un nouvel onglet.</summary>
    public Func<string, bool, Task>? NewWindowHandler;
    /// <summary>La page passe en plein écran (vidéo) ou en sort.</summary>
    public event Action<BrowserTab, bool>? FullscreenChanged;
    /// <summary>Lien survolé (affiché en bas de la page).</summary>
    public event Action<BrowserTab, string>? StatusChanged;

    readonly Image _icon = new() { Width = 16, Height = 16 };
    readonly Ellipse _spinner = new()
    {
        Width = 14, Height = 14, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 14, 100 },
        StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5), Visibility = Visibility.Collapsed,
    };
    readonly RotateTransform _spin = new();
    readonly TextBlock _privateIcon = new()
    {
        Text = "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    // Pas d'icône de site (page pas encore chargée, page de Plume…) : globe ou maison
    readonly TextBlock _pageIcon = new()
    {
        FontSize = 14, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };
    readonly TextBlock _title = new()
    {
        Text = "Accès rapide", FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    readonly Button _close = new() { Content = "", FontSize = 9, Width = 20, Height = 20, ToolTip = "Fermer l'onglet (Ctrl+W)" };
    readonly TextBlock _audio = new()
    {
        FontSize = 13, Width = 22, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed, Cursor = Cursors.Hand,
    };
    readonly Border _audioBadge = new()
    {
        Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, -7, -6),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Visibility = Visibility.Collapsed,
    };
    readonly Grid _row;
    readonly Grid _iconBox;
    bool _compact;
    readonly DispatcherTimer _suspendTimer = new();
    readonly DispatcherTimer _unloadTimer = new();
    /// <summary>Onglet caché depuis peu : sa mémoire inutile est rendue sans décharger la page (mode économe).</summary>
    readonly DispatcherTimer _purgeTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    bool _active;
    string? _pageHost;
    string? _youTubeScriptId;
    // HTTPS automatique : adresse http d'origine de la navigation en cours, et l'adresse https essayée à la place
    volatile string? _upgradedFrom;
    volatile string? _upgradedTo;
    // Son : mesuré régulièrement par la fenêtre (le moteur ne le signale pas)
    bool _playing, _muted, _frozen;

    public BrowserTab(bool isPrivate = false)
    {
        IsPrivate = isPrivate;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        _spinner.SetResourceReference(Shape.StrokeProperty, "Accent");
        _spinner.RenderTransform = _spin;
        _privateIcon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _privateIcon.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _privateIcon.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
        _icon.Visibility = Visibility.Collapsed;
        _pageIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        _pageIcon.FontFamily = _privateIcon.FontFamily;
        if (isPrivate) { Title = "Onglet privé"; _title.Text = Title; }

        _close.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        _close.Click += (_, _) => CloseRequested?.Invoke(this);
        _close.Visibility = Visibility.Hidden;

        // Icône (ou indicateur de chargement) dans une case fixe, pour que le titre ne bouge pas
        _iconBox = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        _iconBox.Children.Add(_icon);
        _iconBox.Children.Add(_pageIcon);
        _iconBox.Children.Add(_privateIcon);
        _iconBox.Children.Add(_spinner);
        // Liste réduite : petit haut-parleur sur l'icône quand l'onglet joue du son
        _audioBadge.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        _audioBadge.Child = new TextBlock
        {
            Text = "", FontSize = 8, FontFamily = _privateIcon.FontFamily,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        _iconBox.Children.Add(_audioBadge);

        // Son : haut-parleur cliquable (couper / rétablir), comme sur Brave
        _audio.FontFamily = _privateIcon.FontFamily;
        _audio.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        _audio.MouseLeftButtonDown += (_, e) => { ToggleMute(); e.Handled = true; };

        var grid = _row = new Grid { Margin = new Thickness(11, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_audio, 2);
        Grid.SetColumn(_close, 3);
        grid.Children.Add(_iconBox);
        grid.Children.Add(_title);
        grid.Children.Add(_audio);
        grid.Children.Add(_close);

        // Comme sur Brave : l'onglet actif est un cadre arrondi plus clair que la barre
        Header = new Border
        {
            Height = 36, Margin = new Thickness(6, 1, 6, 1), Background = Brushes.Transparent,
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(8), Child = grid, Cursor = Cursors.Hand,
            ToolTip = Title,
        };
        Header.MouseLeftButtonDown += (_, e) => { SelectRequested?.Invoke(this); e.Handled = true; };
        Header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(this); };
        Header.MouseEnter += (_, _) => UpdateHeader();
        Header.MouseLeave += (_, _) => UpdateHeader();
        // Indispensable avec la barre de titre personnalisée : les onglets restent cliquables
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(Header, true);

        ApplyTheme();

        _suspendTimer.Tick += async (_, _) =>
        {
            _suspendTimer.Stop();
            // Met l'onglet caché en veille pour libérer de la mémoire et du processeur.
            // Échoue sans risque si l'onglet joue du son ou n'est pas encore chargé.
            try
            {
                // Mise en veille douce (page cachée pour le moteur : plus d'affichage, minuteries ralenties).
                // Le gel complet (« frozen ») laissait parfois la page figée au retour : plus de saisie possible.
                if (Browser != null && !_active && !_playing)
                {
                    _frozen = true;
                    Browser.GetBrowserHost()?.WasHidden(true);
                    await Task.CompletedTask;
                }
            }
            catch { }
        };
        _purgeTimer.Tick += (_, _) =>
        {
            _purgeTimer.Stop();
            if (_active || !IsReady) return;
            ReleasePicture();
            // Page en cours de chargement ou qui joue du son : plus tard
            if (IsLoading || _playing) { _purgeTimer.Start(); return; }
            // Ramasse-miettes complet de la page (JavaScript et DOM) : rien n'est perdu ni rechargé. Onglet caché : la courte
            // pause du ramassage ne se voit pas.
            _ = DevToolsAsync("HeapProfiler.collectGarbage").ContinueWith(t => { try { t.Result?.Dispose(); } catch { } }, TaskScheduler.Default);
        };
        _unloadTimer.Tick += (_, _) =>
        {
            _unloadTimer.Stop();
            // Un onglet qui joue du son (musique, vidéo) n'est pas déchargé : on réessaie plus tard
            if (_playing) { _unloadTimer.Start(); return; }
            Unload();
        };
    }

    /// <summary>Couleur affichée par la vue web avant que la page ne dessine (évite un flash blanc).</summary>
    public void ApplyTheme()
    {
        WebView.SetResourceReference(Panel.BackgroundProperty, "BgDeep");
    }

    void UpdateHeader()
    {
        bool hover = Header.IsMouseOver;
        if (Horizontal && !_compact)
        {
            // Onglets d'Opera GX : rectangles plats ; l'onglet affiché est rempli de la couleur d'accent
            // Relevé sur Opera GX : pavé #090B0C de 213 × 33, onglet affiché = accent à 60 %, texte clair partout,
            // la croix n'apparaît qu'au survol
            Header.CornerRadius = new CornerRadius(4);
            Header.BorderBrush = Brushes.Transparent;
            Header.SetResourceReference(Border.BackgroundProperty, _active ? "AccentTab" : hover ? "BgHover" : "TabPad");
            _title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            _close.SetResourceReference(Control.ForegroundProperty, "TextMain");
            _pageIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            _title.Opacity = _active || hover ? 1 : 0.82;
            _close.Visibility = hover ? Visibility.Visible : Visibility.Hidden;
            return;
        }
        if (_active || hover) Header.SetResourceReference(Border.BackgroundProperty, "BgHover");
        else Header.Background = Brushes.Transparent;
        if (_active) Header.SetResourceReference(Border.BorderBrushProperty, "Border");
        else Header.BorderBrush = Brushes.Transparent;
        _title.Opacity = _active || hover ? 1 : 0.75;
        _close.Visibility = _compact ? Visibility.Collapsed : _active || hover ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>
    /// Liste réduite (icône seule) ou déployée (icône, titre et bouton fermer).
    /// </summary>
    /// <summary>Onglets en haut de la fenêtre (comme Opera GX) plutôt que dans la barre de gauche.</summary>
    public static bool Horizontal { get; set; }

    public void SetCompact(bool compact)
    {
        // En haut : toujours le titre (sauf onglet épinglé)
        if (Horizontal) compact = false;
        // Onglet épinglé : toujours son icône seule
        compact |= IsPinned;
        _compact = compact;
        Header.Width = compact ? (Horizontal ? 33 : 40) : Horizontal ? 213 : double.NaN;
        Header.Height = Horizontal ? 33 : 36;
        Header.HorizontalAlignment = compact ? HorizontalAlignment.Center : Horizontal ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Header.Margin = Horizontal ? new Thickness(0, 8, 5, 0) : compact ? new Thickness(0, 1, 0, 1) : new Thickness(6, 1, 6, 1);
        if (Horizontal) Header.VerticalAlignment = VerticalAlignment.Top;
        _row.Margin = compact ? new Thickness(Horizontal ? 8 : 11, 0, 0, 0) : new Thickness(Horizontal ? 8 : 10, 0, 4, 0);
        _iconBox.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 9, 0);
        _title.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateHeader();
        UpdateIcon();
        UpdateAudio();
    }

    // ───────── Épinglé, son, actualiser ─────────

    /// <summary>Onglet épinglé : en haut de la liste, icône seule, gardé d'une session à l'autre.</summary>
    public bool IsPinned { get; private set; }

    public void SetPinned(bool pinned)
    {
        IsPinned = pinned;
        SetCompact(_compact);
    }

    /// <summary>L'onglet joue du son en ce moment.</summary>
    public bool IsPlayingAudio => _playing && Browser != null;
    public bool IsMuted => _muted;

    public void ToggleMute() => SetMuted(!_muted);

    public void SetMuted(bool muted)
    {
        _muted = muted;
        try { Browser?.GetBrowserHost()?.SetAudioMuted(muted); } catch { }
        UpdateAudio();
        Changed?.Invoke(this);
    }

    const string AudioProbe = "[...document.querySelectorAll('video,audio')].some(m => !m.paused && !m.muted && m.volume > 0 && m.readyState > 2)";

    /// <summary>Vérifie si la page joue du son (appelé régulièrement par la fenêtre).</summary>
    public async Task RefreshAudioAsync()
    {
        // Une page gelée (onglet en veille) n'exécute plus rien : elle ne joue pas de son
        if (_frozen) return;
        bool playing = Browser?.IsBrowserInitialized == true && await Engine.EvalJsonAsync(Browser, AudioProbe, TimeSpan.FromSeconds(1.5)) == "true";
        if (playing == _playing) return;
        _playing = playing;
        UpdateAudio();
        Changed?.Invoke(this);
    }

    void UpdateAudio()
    {
        bool show = IsPlayingAudio || IsMuted;
        _audio.Text = IsMuted ? "" : "";
        _audio.ToolTip = IsMuted ? "Rétablir le son de l'onglet" : "Couper le son de l'onglet";
        _audio.Visibility = show && !_compact ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)_audioBadge.Child).Text = _audio.Text;
        _audioBadge.Visibility = show && _compact ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Recharge la page (ou la charge, si l'onglet a été déchargé).</summary>
    public void Reload()
    {
        if (IsInternalView) return; // page de Plume (Paramètres, Extensions…) : rien à recharger
        if (Browser != null) Browser.Reload();
        else if (_active) _ = EnsureLoadedAsync();
    }

    void UpdateIcon()
    {
        _spinner.Visibility = IsLoading ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoading)
        {
            if (_spin.HasAnimatedProperties) return;
            _spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else _spin.BeginAnimation(RotateTransform.AngleProperty, null);

        bool showFavicon = !IsLoading && Favicon != null && !IsInternalPage;
        _icon.Visibility = showFavicon ? Visibility.Visible : Visibility.Collapsed;
        _privateIcon.Visibility = !IsLoading && !showFavicon && IsPrivate ? Visibility.Visible : Visibility.Collapsed;
        _pageIcon.Visibility = !IsLoading && !showFavicon && !IsPrivate ? Visibility.Visible : Visibility.Collapsed;
        _pageIcon.Text = IsInternalPage && PendingUrl == null ? "" : ""; // grille : « Accès rapide » de GX
        ApplyEmoji();
        ApplyInternalIcon();
    }

    /// <summary>Onglet affiché en ce moment.</summary>
    public bool IsActive => _active;

    /// <summary>Dernière fois que l'onglet a été quitté (le limiteur de RAM décharge le plus ancien).</summary>
    public DateTime LastActive { get; private set; } = DateTime.UtcNow;

    /// <summary>Les onglets cachés dessinent moins souvent (GX Control → mode économe).</summary>
    public void ApplyBackgroundMode()
    {
        if (Browser?.IsBrowserInitialized != true) return;
        try
        {
            var host = Browser.GetBrowserHost();
            // Fréquence de l'écran, même caché : un onglet caché ne dessine déjà plus rien (WasHidden), et passer à 1 i/s puis revenir
            // laissait le moteur hors écran bloqué à 1 image/s au retour sur l'onglet (page « figée »).
            if (host != null && host.WindowlessFrameRate != Wheel.FrameRate) host.WindowlessFrameRate = Wheel.FrameRate;
        }
        catch { }
    }

    bool _netLimited;

    /// <summary>Limite de débit du limiteur réseau (GX Control).</summary>
    public async Task ApplyNetworkLimitAsync()
    {
        if (Browser?.IsBrowserInitialized != true) return;
        if (App.Settings.NetworkLimiter)
        {
            double bytesPerSecond = Math.Max(1, App.Settings.NetworkLimitKBps) * 1024.0;
            await DevToolsAsync("Network.enable");
            await DevToolsAsync("Network.emulateNetworkConditions", new()
            {
                ["offline"] = false, ["latency"] = 0, ["downloadThroughput"] = bytesPerSecond, ["uploadThroughput"] = bytesPerSecond,
            });
            _netLimited = true;
        }
        else if (_netLimited)
        {
            await DevToolsAsync("Network.emulateNetworkConditions", new()
            {
                ["offline"] = false, ["latency"] = 0, ["downloadThroughput"] = -1, ["uploadThroughput"] = -1,
            });
            _netLimited = false;
        }
    }

    /// <summary>
    /// Onglet remis au premier plan : on le réveille (s'il dormait) puis on force Chromium à redessiner la page.
    /// Sans cela, un onglet endormi par l'économiseur de batterie restait noir jusqu'à la page suivante.
    /// </summary>
    async Task WakeAsync(bool frozen)
    {
        if (Browser?.IsBrowserInitialized != true) return;
        // D'abord réafficher : un appel DevTools sans réponse ne doit jamais laisser la page figée au retour sur l'onglet
        Repaint();
        // Puis rendre la page active (au cas où elle aurait été gelée), sans l'attendre
        _ = DevToolsAsync("Page.setWebLifecycleState", new() { ["state"] = "active" }).ContinueWith(_ => { }, TaskScheduler.Default);
        await Task.Delay(120);
        if (_active) Repaint();
    }

    void Repaint()
    {
        try
        {
            var host = Browser?.GetBrowserHost();
            if (host == null) return;
            host.WasHidden(false);
            host.WasResized();
            host.Invalidate(PaintElementType.View);
        }
        catch { }
    }

    public void SetActive(bool active)
    {
        if (_active && !active) LastActive = DateTime.UtcNow;
        _active = active;
        // Plantage de la page pendant qu'elle était cachée : rechargée maintenant
        if (active && _crashed) { _crashed = false; try { Browser?.Reload(); } catch { } }
        ApplyBackgroundMode();
        UpdateHeader();
        if (_traceDot != null) UpdateTrace();
        WebView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        _suspendTimer.Stop();
        _unloadTimer.Stop();
        _purgeTimer.Stop();
        if (active)
        {
            if (!IsReady) { _ = EnsureLoadedAsync(); return; }
            if (PendingUrl != null) { var u = PendingUrl; PendingUrl = null; Navigate(u); }
            _ = WakeAsync(_frozen);
            _frozen = false;
            return;
        }
        if (!IsReady) return;
        if (App.Settings.LowMemoryBackgroundTabs) _purgeTimer.Start();
        if (App.Settings.SuspendTabsAfterMinutes > 0 || BatterySaver.Active)
        {
            // Économiseur de batterie : les onglets cachés s'endorment au bout d'une minute
            _suspendTimer.Interval = TimeSpan.FromMinutes(BatterySaver.Active
                ? Math.Min(1, Math.Max(1, App.Settings.SuspendTabsAfterMinutes)) : App.Settings.SuspendTabsAfterMinutes);
            _suspendTimer.Start();
        }
        // Les onglets privés ne sont jamais déchargés : leurs cookies (connexions) ne sont qu'en mémoire
        if ((App.Settings.UnloadTabsAfterMinutes > 0 || BatterySaver.Active) && !IsPrivate)
        {
            _unloadTimer.Interval = TimeSpan.FromMinutes(BatterySaver.Active
                ? Math.Min(5, App.Settings.UnloadTabsAfterMinutes > 0 ? App.Settings.UnloadTabsAfterMinutes : 5) : App.Settings.UnloadTabsAfterMinutes);
            _unloadTimer.Start();
        }
    }

    DateTime _loadedAt;
    int _tidied = -1;

    /// <summary>
    /// Page affichée, chargée depuis un moment : ramasse-miettes complet, une fois par page. Le chargement laisse des dizaines
    /// de Mo de restes (styles et mise en page recalculés) que le moteur garde sinon tant que la page ne bouge pas.
    /// Appelé seulement quand personne ne touche à l'ordinateur (<see cref="MemoryCare"/>).
    /// </summary>
    public void TidyPage()
    {
        if (!_active || !IsReady || IsLoading || _playing || _tidied == _navigation || DateTime.UtcNow - _loadedAt < TimeSpan.FromSeconds(8)) return;
        _tidied = _navigation;
        _ = DevToolsAsync("HeapProfiler.collectGarbage").ContinueWith(t => { try { t.Result?.Dispose(); } catch { } }, TaskScheduler.Default);
    }

    /// <summary>
    /// Onglet caché depuis un moment : sa dernière image (deux ou trois copies, 8 Mo chacune en 1080p) est rendue. Au retour,
    /// le moteur redessine la page, comme il le fait déjà à chaque changement d'onglet.
    /// </summary>
    void ReleasePicture()
    {
        if (_active || Browser is not { IsDisposed: false } b || b.RenderHandler is not CefSharp.Wpf.Rendering.WritableBitmapRenderHandler old) return;
        if (b.Template?.FindName("PART_image", b) is not System.Windows.Controls.Image { Source: not null } image) return;
        var dpi = 96 * System.Windows.Media.VisualTreeHelper.GetDpi(b).DpiScaleX;
        b.RenderHandler = new CefSharp.Wpf.Rendering.WritableBitmapRenderHandler(dpi, dpi);
        old.Dispose();
        image.Source = null;
    }

    /// <summary>Banc de test : l'image de l'onglet est en mémoire.</summary>
    internal bool SelfTestHasPicture => Browser?.Template?.FindName("PART_image", Browser) is System.Windows.Controls.Image { Source: not null };

    /// <summary>Un réglage de veille a changé : les minuteurs d'un onglet déjà caché repartent avec.</summary>
    public void RearmTimers() { if (!_active && IsReady) SetActive(false); }

    /// <summary>Crée le moteur web de l'onglet s'il n'existe pas encore, puis charge l'adresse en attente.</summary>
    public Task EnsureLoadedAsync() => _loadTask ??= LoadAsync();

    async Task LoadAsync()
    {
        if (Loader != null) await Loader(this);
        if (!IsReady) { _loadTask = null; return; }

        if (_active && PendingUrl != null) { var u = PendingUrl; PendingUrl = null; Navigate(u); }
        else if (!_active) SetActive(false); // quitté pendant le chargement : minuteurs de veille
    }

    /// <summary>
    /// Décharge l'onglet caché : son moteur web est fermé, toute sa mémoire est rendue. Le titre et
    /// l'icône restent affichés ; la page se recharge quand on rouvre l'onglet (l'historique
    /// précédent/suivant de l'onglet est perdu, comme dans Chrome).
    /// </summary>
    public void Unload()
    {
        if (_active || !IsReady || IsPrivate) return;
        var url = RawUrl;
        if (url == "" || url == "about:blank") return;

        _suspendTimer.Stop();
        _unloadTimer.Stop();
        _purgeTimer.Stop();
        _savedZoom = Math.Abs(ZoomFactor - 1) > 0.001 ? ZoomFactor : null;

        // La page part avec son moteur ; le conteneur reste à sa place dans la fenêtre
        var old = Browser;
        Browser = null;
        _devTools?.Dispose();
        _devTools = null;
        if (old != null) { WebView.Children.Remove(old); old.Dispose(); }

        _loadTask = null;
        _netLimited = false;
        _perfEnabled = false; // le prochain moteur de l'onglet devra réactiver ses mesures
        _crashed = false;
        _docScripts.Clear();
        _docClient = null;
        _nightContexts.Clear();
        _youTubeScriptId = null;
        _upgradedFrom = _upgradedTo = null;
        _playing = false;
        _frozen = false;
        IsLoading = false;
        BlockedCount = 0;
        BlockedPopups = 0;
        _pendingUrl = url; // sans toucher au titre de la page
        UpdateIcon();
        UpdateAudio();
        UpdateHeader();
        Changed?.Invoke(this);
    }

    int _blockedPending, _blockedPosted;
    // Scripts installés dans cet onglet : (monde, source) → identifiant du moteur (null : demande en cours)
    readonly Dictionary<(string World, string Source), string?> _docScripts = new();
    DevToolsClient? _docClient;
    bool _syncing, _syncAgain;

    /// <summary>
    /// Les scripts de la fenêtre ont changé (extension installée, activée ou coupée ; mode sombre ; Video Popout) : ils sont
    /// mis à jour pour les prochaines pages de cet onglet. Au démarrage, plusieurs extensions le demandent presque en même
    /// temps : une seule mise à jour à la fois, la suivante part après. Avant, chacune retirait les scripts des autres et
    /// l'onglet pouvait se retrouver sans aucun script (ni extensions, ni mode sombre).
    /// </summary>
    public async Task RefreshExtraScriptsAsync()
    {
        _syncAgain = true;
        // Onglet en préparation : PrepareAsync reprendra la demande
        if (_syncing || !_prepared || Browser?.IsBrowserInitialized != true) return;
        _syncing = true;
        try
        {
            while (_syncAgain)
            {
                _syncAgain = false;
                var client = DevTools();
                if (client == null) return;
                await EnsurePageEnabled(client);
                await Task.WhenAny(SyncScriptsAsync(client), Task.Delay(5000));
            }
        }
        catch (Exception ex) { ChromeExtensions.Log($"Onglet {ExtId} : mise à jour des scripts de page : {ex.Message}"); }
        finally { _syncing = false; }
    }

    /// <summary>Installe les scripts qui manquent, puis retire ceux qui ne servent plus ; les autres ne bougent pas (fil de l'interface).</summary>
    async Task SyncScriptsAsync(DevToolsClient client)
    {
        if (!ReferenceEquals(_docClient, client)) { _docClient = client; _docScripts.Clear(); }
        var wanted = new List<(string World, string Source)>();
        if (ExtraScripts != null) foreach (var s in ExtraScripts(this)) wanted.Add(("", s));
        wanted.AddRange(IsolatedSetup(client));
        var keep = wanted.ToHashSet();
        var adding = new List<Task>();
        foreach (var key in wanted)
        {
            if (_docScripts.ContainsKey(key)) continue;
            _docScripts[key] = null;
            adding.Add(AddScriptAsync(client, key));
        }
        var stale = _docScripts.Where(kv => kv.Value != null && !keep.Contains(kv.Key)).ToList();
        if (adding.Count > 0) await Task.WhenAll(adding);
        foreach (var (key, id) in stale)
        {
            _docScripts.Remove(key);
            _ = Engine.RemoveDocumentScriptAsync(client, id!);
        }
        if (adding.Count > 0 || stale.Count > 0) ChromeExtensions.Log($"Onglet {ExtId} : {_docScripts.Count} scripts de page ({adding.Count} ajoutés, {stale.Count} retirés)");
    }

    async Task AddScriptAsync(DevToolsClient client, (string World, string Source) key)
    {
        var id = await Engine.AddDocumentScriptAsync(client, key.Source, key.World == "" ? null : key.World);
        if (!ReferenceEquals(_docClient, client)) return;
        // Refusé : oublié, il sera redemandé à la prochaine mise à jour
        if (id == null) _docScripts.Remove(key); else _docScripts[key] = id;
    }

    // ───────── Monde isolé des extensions ─────────
    // Les scripts de contenu tournent dans un monde à part (comme Chrome) : la page ne voit ni leur chrome.* ni le pont.
    // Ils parlent à Plume par une liaison du moteur (Runtime.addBinding) qui n'existe que dans ce monde.

    /// <summary>Liaisons (nom, monde) et scripts (monde, source) des extensions actives.</summary>
    public static Func<List<(string Binding, string World)>>? IsolatedBindings;
    public static Func<List<(string World, string Source)>>? IsolatedScripts;
    DevToolsClient? _isoClient;
    readonly HashSet<string> _isoBindings = new();

    DevToolsClient? _pageClient;

    /// <summary>Domaine Page activé une fois par client DevTools (indispensable aux scripts de début de page).</summary>
    Task EnsurePageEnabled(DevToolsClient client)
    {
        if (ReferenceEquals(_pageClient, client)) return Task.CompletedTask;
        _pageClient = client;
        return Engine.EnablePageAsync(client);
    }

    /// <summary>Liaisons des mondes isolés (créées tout de suite), et leurs scripts à installer.</summary>
    List<(string World, string Source)> IsolatedSetup(DevToolsClient client)
    {
        var scripts = new List<(string World, string Source)>();
        void Bind(string binding, string world)
        {
            if (_isoBindings.Add(binding))
                _ = Ignore(Engine.DevToolsCall(client, "Runtime.addBinding", new Dictionary<string, object> { ["name"] = binding, ["executionContextName"] = world }));
        }
        try
        {
            if (!ReferenceEquals(_isoClient, client))
            {
                _isoClient = client;
                _isoBindings.Clear();
                HookFrames(client);
                client.Runtime.BindingCalled += (_, e) => ExtensionHost.ReceiveIsolated(this, e.Name, e.Payload, e.ExecutionContextId);
                client.Runtime.ExecutionContextDestroyed += (_, e) => Engine.OnUi(() => ExtensionHost.ContextGone(this, e.ExecutionContextId));
                client.Runtime.ExecutionContextsCleared += (_, _) => Engine.OnUi(() => ExtensionHost.ContextsCleared(this));
                // Cadres et contextes (webNavigation, sender.frameId, scripting par cadre)
                ExtensionHost.AttachDevTools(this, client);
                _ = Ignore(Engine.DevToolsCall(client, "Runtime.enable", null));
            }
            // Mode sombre forcé (comme le Night Mode de Brave), dans son propre monde
            if (NightMode.Script() is { Length: > 0 } night) { Bind(NightMode.Binding, NightMode.World); scripts.Add((NightMode.World, night)); }
            // Onglet privé : pas d'extension (comme Chrome sans l'autorisation « navigation privée »)
            if (!IsPrivate)
            {
                foreach (var (binding, world) in IsolatedBindings?.Invoke() ?? new()) Bind(binding, world);
                scripts.AddRange(IsolatedScripts?.Invoke() ?? new());
            }
        }
        catch (Exception ex) { ChromeExtensions.Log("Monde isolé : " + ex.Message); }
        return scripts;
    }

    bool _autoDark;

    /// <summary>Assombrissement par le moteur lui-même, pour les sites qui interdisent d'ajouter des styles (CSP stricte) ; levé à la page suivante.</summary>
    public async Task SetAutoDarkAsync(bool on)
    {
        if (_autoDark == on) return;
        _autoDark = on;
        (await DevToolsAsync("Emulation.setAutoDarkModeOverride", on ? new() { ["enabled"] = true } : new()))?.Dispose();
    }

    /// <summary>Mode sombre forcé allumé ou éteint sur place, dans la page et ses cadres ; false si la page doit être rechargée.</summary>
    public async Task<bool> SetNightAsync(bool on)
    {
        var contexts = _nightContexts.Keys.ToList();
        if (contexts.Count == 0) return !on || Browser == null || IsInternalPage;
        foreach (var c in contexts) (await EvaluateInContextAsync(c, $"globalThis.__plumeNightSet&&__plumeNightSet({(on ? "true" : "false")})"))?.Dispose();
        return true;
    }

    static async Task<string?> Ignore(Task t) { try { await t; } catch { } return null; }

    /// <summary>Exécute du code dans un contexte précis (monde isolé d'une extension) ; renvoie la réponse DevTools.</summary>
    public Task<System.Text.Json.JsonDocument?> EvaluateInContextAsync(int contextId, string expression, bool awaitPromise = false) =>
        DevToolsAsync("Runtime.evaluate", new()
        {
            ["expression"] = expression, ["contextId"] = contextId, ["returnByValue"] = true, ["awaitPromise"] = awaitPromise,
        });

    /// <summary>
    /// Ressource bloquée (fil du moteur). On compte sans déranger l'interface, et on la met à jour au plus
    /// toutes les 250 ms : une page chargée de pubs n'envoie plus des centaines de rafraîchissements.
    /// </summary>
    void OnBlocked()
    {
        Interlocked.Increment(ref _blockedPending);
        if (Interlocked.Exchange(ref _blockedPosted, 1) == 1) return;
        _ = Task.Delay(250).ContinueWith(_ => Engine.OnUi(() =>
        {
            Interlocked.Exchange(ref _blockedPosted, 0);
            BlockedCount += Interlocked.Exchange(ref _blockedPending, 0);
            Changed?.Invoke(this);
        }));
    }

    /// <summary>Crée la page (moteur Chromium) de l'onglet. Elle charge l'adresse en attente une fois prête.</summary>
    public void CreateBrowser()
    {
        if (Browser != null) return;
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        // Page vide au départ : le moteur crée tout de suite le processus de rendu. Sans lui, les scripts de Plume
        // (Page.addScriptToEvaluateOnNewDocument, mondes isolés…) restaient en attente jusqu'à la première vraie navigation,
        // donc arrivaient APRÈS elle : la première page d'un onglet (ex. account.proton.me ouvert par Proton Pass) n'avait
        // ni le pont des extensions ni leurs scripts (« scripts de page pas encore enregistrés après 5 s »).
        var b = new PlumeBrowser("about:blank")
        {
            BrowserSettings = new BrowserSettings
            {
                BackgroundColor = Cef.ColorSetARGB(255, bg.R, bg.G, bg.B),
                WindowlessFrameRate = Wheel.FrameRate,
            },
        };
        if (IsPrivate) b.RequestContext = Engine.PrivateContext;

        var requests = new PlumeRequestHandler
        {
            BeforeBrowse = OnBeforeBrowse,
            Blocked = OnBlocked,
            DnrTabId = ExtId,
            Private = IsPrivate,
            Crashed = () => Engine.OnUi(() => OnPageCrashed(b)),
        };
        b.RequestHandler = requests;
        // Extensions : chrome.webNavigation (onCommitted, onCompleted…)
        ExtensionFrames.AttachTab(this, b);
        b.LifeSpanHandler = new PlumeLifeSpanHandler
        {
            Popup = (url, background, gesture) => Engine.OnUi(() => OnPopup(url, background, gesture)),
        };
        b.DisplayHandler = new PlumeDisplayHandler
        {
            Fullscreen = on => FullscreenChanged?.Invoke(this, on),
            Favicons = urls => _ = LoadFaviconAsync(urls),
            Status = text => StatusChanged?.Invoke(this, text),
        };
        b.DownloadHandler = Engine.Downloads;
        b.MenuHandler = PageMenu;

        b.AddressChanged += (_, e) =>
        {
            // Page vide de démarrage (voir plus haut) : jamais affichée comme adresse de l'onglet
            if (!_prepared && e.NewValue as string == "about:blank") return;
            SetAddress(e.NewValue as string ?? _address);
        };
        b.TitleChanged += (_, e) =>
        {
            var t = e.NewValue as string;
            Title = string.IsNullOrWhiteSpace(t) ? "Sans titre" : t;
            _title.Text = Title;
            Header.ToolTip = IsPrivate ? Title + "\n(onglet privé)" : Title;
            Changed?.Invoke(this);
        };
        // Pont des extensions (scripts de page → arrière-plan, stockage, messages)
        b.Message += (frame, text, from) => ExtensionHost.Receive(b, frame, text, from, this);
        // Filet de sécurité : scripts du monde de la page relancés si un document leur a échappé (voir BrowserTab.Frames.cs)
        b.RenderProcessMessageHandler = new PageScriptsHandler(IsPrivate);
        // Nouvelle page dans le cadre principal : les ports de l'ancienne (site autorisé, page d'extension) se ferment
        bool first = true;
        b.FrameLoadStart += (_, e) =>
        {
            if (!e.Frame.IsMain) return;
            var started = _startedUrl = e.Url;
            // La page vide du départ n'est pas une page précédente : « Précédent » y ramenait
            if (first && !string.IsNullOrEmpty(started) && started != "about:blank") { first = false; Engine.OnUi(() => _ = DevToolsAsync("Page.resetNavigationHistory")); }
            Engine.OnUi(() =>
            {
                // Après une page d'erreur : l'adresse du moteur n'a peut-être pas changé (AddressChanged se tait alors)
                if (_failed != null) { _failed = null; if (!string.IsNullOrEmpty(started)) SetAddress(started); }
                ExtensionHost.PageNavigated(this);
            });
        };
        b.LoadingStateChanged += (_, e) => Engine.OnUi(() =>
        {
            bool loading = e.IsLoading;
            if (loading != IsLoading) ExtensionHost.TabUpdated(this, !loading);
            if (loading && !IsLoading) { BlockedCount = 0; BlockedPopups = 0; _navigation++; }
            if (!loading) _loadedAt = DateTime.UtcNow;
            IsLoading = loading;
            UpdateIcon();
            Changed?.Invoke(this);
        });
        b.FrameLoadEnd += (_, e) =>
        {
            if (!e.Frame.IsMain) return;
            var loadedUrl = e.Url ?? "";
            Engine.OnUi(() =>
            {
                _ = ApplyCosmeticAsync(b);
                if (!IsPrivate)
                {
                    _ = ExtensionHost.ProbeExternalAsync(b, loadedUrl);
                    _ = ExtensionHost.EnsureExternalAsync(b, loadedUrl);
                }
                ApplyDefaultZoom();
                PageReady?.Invoke(this);
            });
        };
        b.LoadError += (_, e) =>
        {
            if (!e.Frame.IsMain || e.ErrorCode == CefErrorCode.Aborted) return;
            // Le site ne répond pas en HTTPS : on prévient au lieu de passer en HTTP sans rien dire
            var from = _upgradedFrom;
            if (from != null && _upgradedTo != null && TryHost(e.FailedUrl) == TryHost(_upgradedTo))
            {
                Engine.OnUi(() => ShowHttpsWarning(from));
                return;
            }
            // Page d'erreur : le moteur ne donne pas la nouvelle adresse (AddressChanged), l'onglet gardait la précédente.
            // Chrome montre celle qui a échoué, et tabs.onUpdated aussi : PreMiD y lit le code de Discord
            // (https://login.premid.app/?code=…, un site qui n'existe pas).
            var failed = e.FailedUrl;
            if (failed == _startedUrl) return; // page déjà affichée, coupée en route : ce n'est pas une page d'erreur
            if (!string.IsNullOrEmpty(failed)) Engine.OnUi(() => { if (Browser != b) return; _failed = failed; SetAddress(failed); });
        };
        b.IsBrowserInitializedChanged += async (_, _) =>
        {
            if (!b.IsBrowserInitialized || Browser != b) return;
            await PrepareAsync(b);
        };

        _prepared = false;
        Browser = b;
        WebView.Children.Add(b);
    }

    /// <summary>Page principale dont l'affichage a commencé, depuis la dernière navigation demandée.</summary>
    volatile string? _startedUrl;

    void SetAddress(string? address)
    {
        _address = address;
        _pageHost = TryHost(address);
        UpdateIcon();
        Changed?.Invoke(this);
    }

    // Les scripts de Plume sont enregistrés auprès du moteur : la première adresse peut partir (voir PrepareAsync)
    bool _prepared;

    /// <summary>Page prête : scripts de Plume installés avant tout chargement, puis l'adresse demandée.</summary>
    async Task PrepareAsync(ChromiumWebBrowser b)
    {
        var client = DevTools();
        if (client != null)
        {
            // Tout est envoyé d'un coup au moteur, puis attendu ensemble : la première page s'ouvre plus tôt
            // (avant, chaque réglage attendait la réponse du précédent).
            // D'abord : sans le domaine Page, aucun script ajouté ci-dessous ne tournerait
            var pending = new List<Task> { EnsurePageEnabled(client) };
            Task<string?>? youTube = null;
            if (YouTubeAdBlock.Script() is { Length: > 0 } yt) pending.Add(youTube = Engine.AddDocumentScriptAsync(client, yt));
            if (App.Settings.GlobalPrivacyControl) pending.Add(Engine.AddDocumentScriptAsync(client, Privacy.GpcScript));
            _syncAgain = false;
            pending.Add(SyncScriptsAsync(client));
            // Thème sombre demandé aux sites (prefers-color-scheme)
            pending.Add(DevToolsAsync("Emulation.setEmulatedMedia", new()
            {
                ["features"] = new object[] { new Dictionary<string, object> { ["name"] = "prefers-color-scheme", ["value"] = App.Settings.DarkSites ? "dark" : "light" } },
            }));
            // La première page attend que le moteur ait enregistré les scripts : sinon elle part sans eux (pont
            // externally_connectable, scripts MAIN, scripts de contenu). Au plus 5 s si le moteur ne répond pas.
            var all = Task.WhenAll(pending);
            try { if (await Task.WhenAny(all, Task.Delay(5000)) != all) ChromeExtensions.Log($"Onglet {ExtId} : scripts de page pas encore enregistrés après 5 s ({pending.Count(t => !t.IsCompleted)}/{pending.Count} en attente), la page part quand même"); } catch { }
            if (youTube is { IsCompletedSuccessfully: true }) _youTubeScriptId = youTube.Result;
        }
        if (Browser != b) return;
        try { b.GetBrowserHost()?.SetAudioMuted(_muted); } catch { }
        ApplyBackgroundMode();
        if (App.Settings.NetworkLimiter) await ApplyNetworkLimitAsync();
        if (_savedZoom is double zoom) { ZoomFactor = zoom; _savedZoom = null; }
        if (Browser != b) return;
        _prepared = true;
        var url = _startUrl ?? PendingUrl;
        _startUrl = null;
        if (url != null)
        {
            _pendingUrl = null;
            _plumeNavigating = IsInternalUrl(url);
            b.LoadUrl(url);
        }
        // Extension activée pendant la préparation : ses scripts, pour la page suivante
        if (_syncAgain) _ = RefreshExtraScriptsAsync();
    }

    string? _startUrl;

    bool _crashed;
    readonly List<DateTime> _crashTimes = new();

    /// <summary>
    /// Le processus de la page s'est arrêté (plantage, mémoire épuisée) : la dernière image restait affichée et la page
    /// semblait figée pour toujours. Elle est rechargée tout de suite, ou au retour sur l'onglet s'il est caché. Une page qui
    /// plante trois fois en une minute n'est plus rechargée seule.
    /// </summary>
    void OnPageCrashed(ChromiumWebBrowser page)
    {
        if (Browser != page || page.IsDisposed) return;
        IsLoading = false;
        UpdateIcon();
        var now = DateTime.UtcNow;
        _crashTimes.RemoveAll(t => now - t > TimeSpan.FromMinutes(1));
        _crashTimes.Add(now);
        bool retry = _crashTimes.Count < 3;
        ChromeExtensions.Log($"Onglet {ExtId} : processus de la page arrêté ({_pageHost ?? "page interne"}, {(_active ? "affiché" : "caché")}){(retry ? " → rechargée" : ", trop de plantages : pas rechargée")}");
        if (!retry) PageCrashed?.Invoke(this);
        else if (_active) { try { page.Reload(); } catch { } }
        else _crashed = true;
        Changed?.Invoke(this);
    }

    /// <summary>Une page plante en boucle (la fenêtre prévient).</summary>
    public static event Action<BrowserTab>? PageCrashed;

    /// <summary>
    /// Filet de sécurité : l'adresse demandée avant que le moteur soit prêt doit finir par s'ouvrir. Si la page
    /// est encore vide quelques instants après (premier chargement perdu), on la charge directement — sans cela
    /// l'Accès rapide ou une page ouverte depuis un lien restaient noirs.
    /// </summary>
    async Task EnsureNavigatedAsync(string url)
    {
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(400);
            var b = Browser;
            if (b == null) { if (PendingUrl == null) return; continue; }
            // Jamais avant que les scripts de page soient enregistrés : PrepareAsync chargera l'adresse lui-même
            if (!b.IsBrowserInitialized || (!_prepared && i < 11)) continue;
            var address = b.Address;
            if (_failed != null || (!string.IsNullOrEmpty(address) && address != "about:blank")) return;
            if (i < 2) continue; // laisse d'abord le chargement normal se faire
            _startUrl = null;
            _pendingUrl = null;
            _plumeNavigating = IsInternalUrl(url);
            try { b.LoadUrl(url); } catch { }
            return;
        }
    }

    /// <summary>Applique le mode sombre des sites (Paramètres) à la page ouverte.</summary>
    public Task ApplyColorSchemeAsync() => DevToolsAsync("Emulation.setEmulatedMedia", new()
    {
        ["features"] = new object[] { new Dictionary<string, object> { ["name"] = "prefers-color-scheme", ["value"] = App.Settings.DarkSites ? "dark" : "light" } },
    });

    async void OnPopup(string url, bool background, bool gesture)
    {
        // Filtres rendus à la mémoire : rechargés avant de décider
        if (gesture && App.Settings.AdBlock) await Task.WhenAny(AdBlocker.EnsureLoadedAsync(), Task.Delay(3000));
        // Pop-up ouverte par un script sans clic de l'utilisateur, ou vers une régie publicitaire : bloquée
        if (!gesture || (App.Settings.AdBlock && !AdBlocker.IsWhitelisted(_pageHost) && AdBlocker.ShouldBlockPopup(url, _pageHost)))
        {
            BlockedPopups++;
            Changed?.Invoke(this);
            return;
        }
        if (IsInternalUrl(url)) return;
        if (ExtensionWar.IsSite(url) && !ExtensionWar.MayOpen(url, IsPrivate, RawUrl)) return;
        _ = NewWindowHandler?.Invoke(url, background);
    }

    /// <summary>
    /// Navigation de la page principale (fil du moteur). Renvoie true pour l'annuler :
    /// pages internes protégées, actions de la page de démarrage, liens nettoyés, HTTPS automatique.
    /// </summary>
    bool OnBeforeBrowse(IFrame frame, IRequest request, bool isRedirect)
    {
        var target = request.Url ?? "";
        var current = frame.Url ?? "";
        bool fromPlume = _plumeNavigating;
        if (!isRedirect) { _plumeNavigating = false; _startedUrl = null; }
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return false;

        // Page d'une extension ouverte par un script de contenu (window.open(getURL(…))) : à son adresse habituelle
        if (ExtensionWar.IsSite(target))
        {
            if (ExtensionWar.MayOpen(target, IsPrivate, current)) { var page = ExtensionWar.ToPage(target); Engine.OnUi(() => Navigate(page)); }
            return true;
        }

        if (IsInternalUrl(target))
        {
            // Actions de la page de démarrage (raccourcis du Speed Dial), seulement depuis cette page
            if (uri.AbsolutePath.StartsWith("/action/", StringComparison.Ordinal))
            {
                if (IsInternalUrl(current))
                    Engine.OnUi(() => { if (StartPage.HandleAction(uri.AbsolutePath, k => QueryValue(uri, k))) Navigate(StartUrlFor(IsPrivate)); });
                return true;
            }
            // « Continuer en HTTP » sur la page d'avertissement, et seulement pour l'adresse qu'elle affiche
            if (uri.AbsolutePath == "/allow-http")
            {
                var wanted = QueryValue(uri, "u");
                var shown = IsWarningUrl(current) ? QueryValue(new Uri(current), "u") : null;
                if (wanted != null && wanted == shown && Uri.TryCreate(wanted, UriKind.Absolute, out var t) && t.Scheme == Uri.UriSchemeHttp)
                {
                    lock (HttpAllowed) HttpAllowed.Add(t.Host);
                    _upgradedFrom = null;
                    frame.LoadUrl(t.AbsoluteUri);
                }
                return true;
            }
            // Une page interne ne s'ouvre que si Plume la demande, depuis une autre page interne, ou par l'historique
            bool backForward = (request.TransitionType & TransitionType.ForwardBack) != 0;
            return !(fromPlume || backForward || IsInternalUrl(current) || current == "" || current == "about:blank" ||
                     DeclarativeNetRequest.IsRedirectTarget(target)); // page d'extension choisie par une règle réseau (blocage strict)
        }

        // Liens pistés (utm_…, fbclid, gclid…) : on ouvre la même page sans ces paramètres
        if (App.Settings.StripTrackingParams && Privacy.StripTracking(target) is { } clean && clean != target && clean != _lastStripped)
        {
            _lastStripped = clean;
            frame.LoadUrl(clean);
            return true;
        }

        // HTTPS automatique
        if (!App.Settings.HttpsOnly || uri.Scheme != Uri.UriSchemeHttp || IsLocalHost(uri.Host)) return false;
        lock (HttpAllowed) if (HttpAllowed.Contains(uri.Host)) return false;
        // Le site nous renvoie de HTTPS vers HTTP : il ne fonctionne pas en HTTPS
        if (_upgradedFrom != null && TryHost(_upgradedFrom) == uri.Host && isRedirect)
        {
            var from = uri.AbsoluteUri;
            Engine.OnUi(() => ShowHttpsWarning(from));
            return true;
        }
        _upgradedFrom = uri.AbsoluteUri;
        var https = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = uri.IsDefaultPort ? -1 : uri.Port };
        _upgradedTo = https.Uri.AbsoluteUri;
        frame.LoadUrl(_upgradedTo);
        return true;
    }

    string? _lastStripped;

    void ShowHttpsWarning(string httpUrl)
    {
        _upgradedFrom = null;
        _upgradedTo = null;
        var t = ThemeManager.Current;
        string P(string v) => Uri.EscapeDataString(v);
        Navigate($"https://{StartHost}/https-warning.html?u={P(httpUrl)}&a={P(Theme.Hex(ThemeManager.Accent))}" +
                 $"&bg={P(t.BgDeep)}&in={P(t.BgPanel)}&bd={P(t.Border)}&tx={P(t.TextMain)}&dm={P(t.TextDim)}");
    }

    // ───────── Outils du moteur (scripts, DevTools, zoom, capture, recherche) ─────────

    DevToolsClient? DevTools()
    {
        if (Browser?.IsBrowserInitialized != true) return null;
        try { return _devTools ??= Browser.GetDevToolsClient(); }
        catch { return null; }
    }

    /// <summary>Appelle une méthode du protocole DevTools ; renvoie la réponse JSON, ou null.</summary>
    public async Task<System.Text.Json.JsonDocument?> DevToolsAsync(string method, Dictionary<string, object>? parameters = null)
    {
        try
        {
            var client = DevTools();
            if (client == null) return null;
            var r = await Engine.DevToolsCall(client, method, parameters);
            return r.Success ? System.Text.Json.JsonDocument.Parse(r.ResponseAsJsonString) : null;
        }
        catch { return null; }
    }

    /// <summary>Évalue une expression JavaScript ; renvoie son résultat en JSON ("" si la page n'est pas prête).</summary>
    public Task<string> ExecuteScriptAsync(string expression) => Engine.EvalJsonAsync(Browser, expression);

    /// <summary>Exécute du JavaScript dans la page, sans attendre de résultat.</summary>
    public void RunScript(string script) => Engine.Run(Browser, script);

    public bool CanGoBack => Browser?.CanGoBack == true;
    public bool CanGoForward => Browser?.CanGoForward == true;
    public void GoBack() { if (CanGoBack) Browser!.Back(); }
    public void GoForward() { if (CanGoForward) Browser!.Forward(); }
    public void Stop() => Browser?.Stop();

    /// <summary>Le zoom a été choisi à la main dans cet onglet : le zoom par défaut ne s'applique plus.</summary>
    public bool ZoomTouched { get; set; }

    /// <summary>Zoom des pages par défaut (Paramètres → Apparence), tant qu'on n'a pas zoomé à la main.</summary>
    void ApplyDefaultZoom()
    {
        if (ZoomTouched || Browser == null) return;
        // Page de démarrage : toujours à 100 % comme l'Accès rapide de GX (Chromium retient sinon un zoom par site)
        if (IsInternalPage)
        {
            // seulement sur la vraie page de démarrage (jamais sur la page vide du tout premier chargement)
            if (IsInternalUrl(RawUrl) && Math.Abs(ZoomFactor - 1) > 0.001) ZoomFactor = 1;
            return;
        }
        var factor = Math.Clamp(App.Settings.DefaultZoom, 25, 500) / 100.0;
        if (Math.Abs(ZoomFactor - factor) > 0.001) ZoomFactor = factor;
    }

    /// <summary>Facteur de zoom (1 = 100 %). Chromium compte en niveaux : facteur = 1,2 ^ niveau.</summary>
    public double ZoomFactor
    {
        get => Browser == null ? 1 : Math.Pow(1.2, Browser.ZoomLevel);
        set
        {
            if (Browser == null) return;
            Browser.ZoomLevel = Math.Log(Math.Clamp(value, 0.25, 5)) / Math.Log(1.2);
            Changed?.Invoke(this);
        }
    }

    /// <summary>Relit le zoom du moteur (Ctrl + molette) ; vrai s'il a changé.</summary>
    public async Task<bool> ReadZoomAsync()
    {
        if (Browser is not { IsBrowserInitialized: true, IsDisposed: false } b) return false;
        try
        {
            var level = await b.GetZoomLevelAsync();
            if (Browser != b || Math.Abs(level - b.ZoomLevel) < 0.001) return false;
            ZoomTouched = true;
            b.ZoomLevel = level;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Place le curseur dans la page.</summary>
    public void FocusPage()
    {
        if (Browser != null) Browser.Focus();
        else WebView.Focus();
    }

    /// <summary>Capture de la page visible, en PNG.</summary>
    public async Task<byte[]?> CaptureAsync()
    {
        using var doc = await DevToolsAsync("Page.captureScreenshot", new() { ["format"] = "png" });
        if (doc == null || !doc.RootElement.TryGetProperty("data", out var data)) return null;
        try { return Convert.FromBase64String(data.GetString() ?? ""); } catch { return null; }
    }

    public void Find(string text, bool forward, bool findNext)
    {
        if (Browser == null) return;
        if (text == "") Browser.StopFinding(true);
        else Browser.Find(text, forward, false, findNext);
    }

    public void StopFinding() => Browser?.StopFinding(true);
    public void ShowDevTools() => Browser?.ShowDevTools();
    public void Print() => Browser?.Print();

    bool _perfEnabled;
    double _lastTask; DateTime _lastTaskAt;

    /// <summary>Mémoire JavaScript de la page (octets) et processeur utilisé depuis la dernière mesure (%).</summary>
    public async Task<(long Memory, double Cpu)> MetricsAsync()
    {
        if (Browser?.IsBrowserInitialized != true) return (0, 0);
        if (!_perfEnabled) { await DevToolsAsync("Performance.enable"); _perfEnabled = true; }
        using var doc = await DevToolsAsync("Performance.getMetrics");
        if (doc == null || !doc.RootElement.TryGetProperty("metrics", out var metrics)) return (0, 0);
        double heap = 0, task = 0;
        foreach (var m in metrics.EnumerateArray())
        {
            var name = m.GetProperty("name").GetString();
            var value = m.GetProperty("value").GetDouble();
            if (name == "JSHeapTotalSize") heap = value;
            else if (name == "TaskDuration") task = value;
        }
        double cpu = 0;
        var now = DateTime.UtcNow;
        if (_lastTaskAt != default)
        {
            var elapsed = (now - _lastTaskAt).TotalSeconds;
            if (elapsed > 0) cpu = Math.Clamp((task - _lastTask) / elapsed * 100 / Environment.ProcessorCount, 0, 100);
        }
        _lastTask = task;
        _lastTaskAt = now;
        return ((long)heap, cpu);
    }

    /// <summary>Menu du clic droit dans la page (fourni par la fenêtre).</summary>
    public static IContextMenuHandler? PageMenu;

    /// <summary>
    /// Appareils du réseau local (box, imprimante, NAS…) qui n'ont presque jamais de HTTPS : laissés en HTTP.
    /// Une adresse IP publique, elle, passe en HTTPS comme un nom de domaine.
    /// </summary>
    internal static bool IsLocalHost(string host)
    {
        host = host.TrimEnd('.');
        if (host == "0.0.0.0" || host == "[::]") return true;
        if (host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") ||
            host.EndsWith(".test") || host.EndsWith(".lan") || host.EndsWith(".home.arpa")) return true;
        if (!System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return !host.Contains('.');
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal) return true;
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                                 (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254));
    }

    /// <summary>Prend en compte un changement de réglage du bloqueur (au prochain chargement de page).</summary>
    public async Task RefreshYouTubeAdBlockAsync()
    {
        var client = DevTools();
        if (client == null) return;
        await EnsurePageEnabled(client);
        if (_youTubeScriptId != null) await Engine.RemoveDocumentScriptAsync(client, _youTubeScriptId);
        _youTubeScriptId = YouTubeAdBlock.Script() is { Length: > 0 } yt ? await Engine.AddDocumentScriptAsync(client, yt) : null;
    }

    static readonly System.Net.Http.HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(8) };
    string _iconFor = "";

    /// <summary>Icône du site, téléchargée depuis l'adresse que la page indique.</summary>
    async Task LoadFaviconAsync(IList<string> urls)
    {
        var url = urls.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
        if (url == null || url == _iconFor) return;
        _iconFor = url;
        var site = _pageHost;
        try
        {
            // Octets en mémoire d'abord (jamais BitmapImage.UriSource sur une adresse web : WinInet plante)
            var bytes = await IconHttp.GetByteArrayAsync(url);
            if (_iconFor != url) return;
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            Favicon = frame;
            _icon.Source = frame;
            // Gardée sur le disque pour afficher l'icône des onglets pas encore ouverts (en PNG)
            if (!IsPrivate && site is { Length: > 0 })
                try
                {
                    Directory.CreateDirectory(Storage.IconFolder);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(frame));
                    using var file = File.Create(Storage.SiteIconPath(site));
                    png.Save(file);
                }
                catch { }
        }
        catch { /* icône illisible (SVG…) : on garde l'icône par défaut */ }
        UpdateIcon();
        Changed?.Invoke(this);
    }

    void LoadCachedFavicon(string host)
    {
        if (IsPrivate) return;
        try
        {
            var path = Storage.SiteIconPath(host);
            if (!File.Exists(path)) return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = 32;
            bmp.EndInit();
            bmp.Freeze();
            Favicon = bmp;
            _icon.Source = bmp;
        }
        catch { }
    }

    /// <summary>Enregistre l'icône actuelle en PNG (pour les favoris).</summary>
    public async Task<bool> SaveFaviconAsync(string path)
    {
        try
        {
            if (Favicon is not BitmapSource source) return false;
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(source));
            await using var file = File.Create(path);
            png.Save(file);
            return true;
        }
        catch { return false; }
    }

    public void Navigate(string url)
    {
        url = ExtensionWar.ToPage(url);
        LeaveInternal();
        // Moteur pas encore prêt, ou scripts de page pas encore enregistrés : l'adresse attend (chargée dès que la page est prête)
        if (Browser == null || !Browser.IsBrowserInitialized || !_prepared)
        {
            if (Browser != null) _startUrl = url;
            else PendingUrl = url;
            if (_active) _ = EnsureLoadedAsync();
            _ = EnsureNavigatedAsync(url);
            return;
        }
        _plumeNavigating = IsInternalUrl(url);
        bool blank = string.IsNullOrEmpty(Browser.Address) || Browser.Address == "about:blank";
        Browser.LoadUrl(url);
        if (blank) _ = EnsureNavigatedAsync(url);
    }

    public void Dispose()
    {
        _suspendTimer.Stop();
        _unloadTimer.Stop();
        _purgeTimer.Stop();
        _spin.BeginAnimation(RotateTransform.AngleProperty, null);
        _devTools?.Dispose();
        _devTools = null;
        Browser?.Dispose();
        Browser = null;
    }

    static string? TryHost(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.Host : null;

    static string? QueryValue(Uri uri, string key)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == key) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
        }
        return null;
    }
}
