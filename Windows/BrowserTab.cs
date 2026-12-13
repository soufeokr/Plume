using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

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
    public WebView2 WebView { get; private set; } = new();
    public Border Header { get; }

    public bool IsPrivate { get; }
    /// <summary>La page a reçu une feuille de style de Plume (shader, GX Mod) qu'il faudra retirer si on les coupe.</summary>
    public bool HasGxStyle { get; set; }
    public string Title { get; private set; } = "Nouvel onglet";
    public ImageSource? Favicon { get; private set; }
    public int BlockedCount { get; private set; }
    public int BlockedPopups { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsReady => WebView.CoreWebView2 != null;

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
    public string RawUrl => PendingUrl ?? WebView.CoreWebView2?.Source ?? WebView.Source?.ToString() ?? "";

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
    public bool IsInternalPage => IsInternalUrl(RawUrl) || RawUrl == "about:blank" || RawUrl == "";

    /// <summary>Page « Ce site ne propose pas de connexion sécurisée ».</summary>
    public bool IsHttpsWarning => IsWarningUrl(RawUrl);

    static bool IsInternalUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        string.Equals(u.Host, StartHost, StringComparison.OrdinalIgnoreCase);

    static bool IsWarningUrl(string? url) =>
        IsInternalUrl(url) && new Uri(url!).AbsolutePath == "/https-warning.html";

    /// <summary>Connexion chiffrée vers le site affiché.</summary>
    public bool IsSecure => RawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !IsInternalPage;

    /// <summary>Déclenché quand le titre, l'adresse, l'icône, le chargement ou le compteur change.</summary>
    public event Action<BrowserTab>? Changed;
    public event Action<BrowserTab>? CloseRequested;
    public event Action<BrowserTab>? SelectRequested;
    /// <summary>Le site veut ouvrir une nouvelle fenêtre (lien target=_blank, pop-up de connexion…).</summary>
    public Func<CoreWebView2NewWindowRequestedEventArgs, Task>? NewWindowHandler;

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
        Text = "Nouvel onglet", FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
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
    bool _active;
    string? _pageHost;
    string? _youTubeScriptId;
    // HTTPS automatique : adresse http d'origine de la navigation en cours
    string? _upgradedFrom;
    // Identifiant de la navigation HTTPS lancée à la place du HTTP (pour savoir si c'est elle qui échoue)
    string? _upgradedTo;
    ulong _upgradeNavId;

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
            try { if (WebView.CoreWebView2 != null && !WebView.IsVisible) await WebView.CoreWebView2.TrySuspendAsync(); }
            catch { }
        };
        _unloadTimer.Tick += (_, _) =>
        {
            _unloadTimer.Stop();
            // Un onglet qui joue du son (musique, vidéo) n'est pas déchargé : on réessaie plus tard
            if (WebView.CoreWebView2?.IsDocumentPlayingAudio == true) { _unloadTimer.Start(); return; }
            Unload();
        };
    }

    /// <summary>Couleur affichée par la vue web avant que la page ne dessine (évite un flash blanc).</summary>
    public void ApplyTheme()
    {
        var c = Theme.Parse(ThemeManager.Current.BgDeep);
        WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
    }

    void UpdateHeader()
    {
        bool hover = Header.IsMouseOver;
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
        Header.Width = compact ? 40 : Horizontal ? 210 : double.NaN;
        Header.Height = Horizontal ? 32 : 36;
        Header.HorizontalAlignment = compact ? HorizontalAlignment.Center : Horizontal ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Header.Margin = Horizontal ? new Thickness(2, 4, 2, 4) : compact ? new Thickness(0, 1, 0, 1) : new Thickness(6, 1, 6, 1);
        _row.Margin = compact ? new Thickness(11, 0, 0, 0) : new Thickness(10, 0, 4, 0);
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
    public bool IsPlayingAudio => WebView.CoreWebView2?.IsDocumentPlayingAudio == true;
    public bool IsMuted => WebView.CoreWebView2?.IsMuted == true;

    public void ToggleMute()
    {
        if (WebView.CoreWebView2 is { } core) core.IsMuted = !core.IsMuted;
        UpdateAudio();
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
        if (WebView.CoreWebView2 is { } core) core.Reload();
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
        _pageIcon.Text = IsInternalPage && PendingUrl == null ? "" : "";
        ApplyEmoji();
    }

    /// <summary>Onglet affiché en ce moment.</summary>
    public bool IsActive => _active;

    /// <summary>Dernière fois que l'onglet a été quitté (le limiteur de RAM décharge le plus ancien).</summary>
    public DateTime LastActive { get; private set; } = DateTime.UtcNow;

    /// <summary>Les onglets cachés utilisent moins de mémoire (GX Control → mode économe).</summary>
    public void ApplyBackgroundMode()
    {
        var core = WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            core.MemoryUsageTargetLevel = !_active && App.Settings.LowMemoryBackgroundTabs
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    bool _netLimited;

    /// <summary>Limite de débit du limiteur réseau (GX Control).</summary>
    public async Task ApplyNetworkLimitAsync()
    {
        var core = WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            if (App.Settings.NetworkLimiter)
            {
                long bytesPerSecond = Math.Max(1, App.Settings.NetworkLimitKBps) * 1024L;
                await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                await core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
                    $"{{\"offline\":false,\"latency\":0,\"downloadThroughput\":{bytesPerSecond},\"uploadThroughput\":{bytesPerSecond}}}");
                _netLimited = true;
            }
            else if (_netLimited)
            {
                await core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
                    "{\"offline\":false,\"latency\":0,\"downloadThroughput\":-1,\"uploadThroughput\":-1}");
                await core.CallDevToolsProtocolMethodAsync("Network.disable", "{}");
                _netLimited = false;
            }
        }
        catch { }
    }

    public void SetActive(bool active)
    {
        if (_active && !active) LastActive = DateTime.UtcNow;
        _active = active;
        ApplyBackgroundMode();
        UpdateHeader();
        if (_traceDot != null) UpdateTrace();
        WebView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        _suspendTimer.Stop();
        _unloadTimer.Stop();
        if (active)
        {
            if (!IsReady) { _ = EnsureLoadedAsync(); return; }
            if (PendingUrl != null) { var u = PendingUrl; PendingUrl = null; Navigate(u); }
            try { if (WebView.CoreWebView2?.IsSuspended == true) WebView.CoreWebView2.Resume(); } catch { }
            return;
        }
        if (!IsReady) return;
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

    /// <summary>Crée le moteur web de l'onglet s'il n'existe pas encore, puis charge l'adresse en attente.</summary>
    public Task EnsureLoadedAsync() => _loadTask ??= LoadAsync();

    async Task LoadAsync()
    {
        if (Loader != null) await Loader(this);
        if (!IsReady) { _loadTask = null; return; }
        if (_savedZoom is double zoom) { WebView.ZoomFactor = zoom; _savedZoom = null; }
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
        _savedZoom = Math.Abs(WebView.ZoomFactor - 1) > 0.001 ? WebView.ZoomFactor : null;

        // Nouvelle vue vide à la même place : la page d'origine part avec l'ancienne
        var old = WebView;
        var parent = old.Parent as Panel;
        int index = parent?.Children.IndexOf(old) ?? -1;
        parent?.Children.Remove(old);
        old.Dispose();
        WebView = new WebView2 { Visibility = Visibility.Collapsed };
        ApplyTheme();
        if (parent != null) parent.Children.Insert(index, WebView);

        _loadTask = null;
        _netLimited = false;
        _youTubeScriptId = null;
        _upgradedFrom = _upgradedTo = null;
        _upgradeNavId = 0;
        IsLoading = false;
        BlockedCount = 0;
        BlockedPopups = 0;
        _pendingUrl = url; // sans toucher au titre de la page
        UpdateIcon();
        UpdateAudio();
        UpdateHeader();
        Changed?.Invoke(this);
    }

    public async Task InitAsync(CoreWebView2Environment env)
    {
        if (IsPrivate)
        {
            // Navigation privée : profil en mémoire, effacé à la fermeture du dernier onglet privé
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            options.ProfileName = "Prive";
            await WebView.EnsureCoreWebView2Async(env, options);
        }
        else await WebView.EnsureCoreWebView2Async(env);
        var core = WebView.CoreWebView2;

        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = !IsPrivate;
        core.Settings.IsPasswordAutosaveEnabled = false;
        // Sécurité : SmartScreen (sites d'hameçonnage et logiciels malveillants), et aucun pont
        // entre les pages web et le code de Plume (Plume n'en utilise pas)
        core.Settings.IsReputationCheckingRequired = App.Settings.SmartScreen;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;

        // Pubs YouTube : installé avant tout chargement de page
        _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, null);
        if (App.Settings.GlobalPrivacyControl) await core.AddScriptToExecuteOnDocumentCreatedAsync(Privacy.GpcScript);

        // Page de démarrage (Speed Dial, fond d'écran) préparée dans %AppData%\Plume\start (StartPage.cs)
        core.SetVirtualHostNameToFolderMapping(StartHost, StartPage.Folder, CoreWebView2HostResourceAccessKind.DenyCors);

        // Scripts de Plume ajoutés à chaque page (Video Popout…)
        if (ExtraScripts != null)
            foreach (var script in ExtraScripts(this)) await core.AddScriptToExecuteOnDocumentCreatedAsync(script);

        // Toutes les requêtes (images, scripts, iframes, workers…) passent par le bloqueur
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => OnResourceRequested(env, e);

        // Les pages internes de Plume ne s'ouvrent pas dans un cadre (iframe) d'un site
        core.FrameNavigationStarting += (_, e) => { if (IsInternalUrl(e.Uri)) e.Cancel = true; };

        core.NavigationStarting += (_, e) =>
        {
            bool fromPlume = _plumeNavigating;
            if (!e.IsRedirected) _plumeNavigating = false;
            if (!InternalNavigationAllowed(core, e, fromPlume)) { e.Cancel = true; return; }
            // Actions de la page de démarrage (raccourcis du Speed Dial), seulement depuis cette page
            if (IsInternalUrl(e.Uri) && Uri.TryCreate(e.Uri, UriKind.Absolute, out var action) &&
                action.AbsolutePath.StartsWith("/action/", StringComparison.Ordinal))
            {
                e.Cancel = true;
                if (IsInternalUrl(core.Source) && StartPage.HandleAction(action.AbsolutePath, k => QueryValue(action, k)))
                    Navigate(StartUrlFor(IsPrivate));
                return;
            }
            // Liens pistés (utm_…, fbclid, gclid…) : on ouvre la même page sans ces paramètres
            if (App.Settings.StripTrackingParams && Privacy.StripTracking(e.Uri) is { } clean && clean != e.Uri && clean != _lastStripped)
            {
                // (une seule fois par adresse : si le site les remet par une redirection, on le laisse faire)
                _lastStripped = clean;
                e.Cancel = true;
                core.Navigate(clean);
                return;
            }
            if (HandleHttps(core, e)) return;
            if (_upgradedTo != null && e.Uri == _upgradedTo) { _upgradeNavId = e.NavigationId; _upgradedTo = null; }
            if (!e.IsRedirected) { BlockedCount = 0; BlockedPopups = 0; _navigation++; }
            _pageHost = TryHost(e.Uri);
            IsLoading = true;
            UpdateIcon();
            Changed?.Invoke(this);
        };
        core.NavigationCompleted += (_, e) =>
        {
            // Le site ne répond pas en HTTPS : on prévient au lieu de passer en HTTP sans rien dire
            // (les navigations HTTP annulées pour passer en HTTPS sont ignorées)
            if (_upgradeNavId != 0 && e.NavigationId == _upgradeNavId)
            {
                _upgradeNavId = 0;
                if (!e.IsSuccess && _upgradedFrom != null &&
                    e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    ShowHttpsWarning(core, _upgradedFrom);
                    return;
                }
                if (e.IsSuccess) _upgradedFrom = null;
            }
            IsLoading = false;
            UpdateIcon();
            Changed?.Invoke(this);
        };
        // Masque les emplacements de pub restés vides (BrowserTab.Cosmetic.cs)
        core.DOMContentLoaded += (_, _) => { _ = ApplyCosmeticAsync(core); PageReady?.Invoke(this); };
        core.SourceChanged += (_, _) => { _pageHost = TryHost(core.Source); UpdateIcon(); Changed?.Invoke(this); };
        core.HistoryChanged += (_, _) => Changed?.Invoke(this);
        core.IsDocumentPlayingAudioChanged += (_, _) => UpdateAudio();
        core.IsMutedChanged += (_, _) => UpdateAudio();
        core.DocumentTitleChanged += (_, _) =>
        {
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Sans titre" : core.DocumentTitle;
            _title.Text = Title;
            Header.ToolTip = IsPrivate ? Title + "\n(onglet privé)" : Title;
            Changed?.Invoke(this);
        };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync();
        core.NewWindowRequested += async (_, e) =>
        {
            // Pop-up ouverte par un script sans clic de l'utilisateur : bloquée
            if (!e.IsUserInitiated)
            {
                e.Handled = true;
                BlockedPopups++;
                Changed?.Invoke(this);
                return;
            }
            // Pop-up ou pop-under vers une régie publicitaire, même après un clic
            if (App.Settings.AdBlock && !AdBlocker.IsWhitelisted(_pageHost) && AdBlocker.ShouldBlockPopup(e.Uri, _pageHost))
            {
                e.Handled = true;
                BlockedPopups++;
                Changed?.Invoke(this);
                return;
            }
            if (NewWindowHandler == null) return;
            var deferral = e.GetDeferral();
            try { await NewWindowHandler(e); }
            finally { deferral.Complete(); }
        };
    }

    /// <summary>
    /// Les pages internes (https://plume.local/…) ne s'ouvrent que si Plume les demande, depuis une
    /// autre page interne, ou par l'historique. Sinon, un site pourrait y envoyer l'utilisateur avec ses
    /// propres paramètres : fausse adresse affichée, moteur de recherche détourné, HTTP autorisé en douce.
    /// </summary>
    static bool InternalNavigationAllowed(CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e, bool fromPlume)
    {
        if (!IsInternalUrl(e.Uri) || fromPlume) return true;
        if (e.NavigationKind != CoreWebView2NavigationKind.NewDocument) return true; // retour, avance, actualisation
        return IsInternalUrl(core.Source);
    }

    /// <summary>
    /// Mode HTTPS automatique. Renvoie true si la navigation a été annulée et remplacée.
    /// </summary>
    bool HandleHttps(CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return false;

        // « Continuer en HTTP » sur la page d'avertissement, et seulement pour l'adresse qu'elle affiche
        if (IsInternalUrl(e.Uri) && uri.AbsolutePath == "/allow-http")
        {
            e.Cancel = true;
            var target = QueryValue(uri, "u");
            var shown = IsWarningUrl(core.Source) ? QueryValue(new Uri(core.Source), "u") : null;
            if (target != null && target == shown &&
                Uri.TryCreate(target, UriKind.Absolute, out var t) && t.Scheme == Uri.UriSchemeHttp)
            {
                HttpAllowed.Add(t.Host);
                _upgradedFrom = null;
                core.Navigate(t.AbsoluteUri);
            }
            return true;
        }

        if (!App.Settings.HttpsOnly || uri.Scheme != Uri.UriSchemeHttp) return false;
        if (IsLocalHost(uri.Host) || HttpAllowed.Contains(uri.Host)) return false;

        e.Cancel = true;
        // Le site nous renvoie de HTTPS vers HTTP : il ne fonctionne pas en HTTPS
        if (_upgradedFrom != null && TryHost(_upgradedFrom) == uri.Host && e.IsRedirected)
        {
            ShowHttpsWarning(core, uri.AbsoluteUri);
            return true;
        }
        _upgradedFrom = uri.AbsoluteUri;
        var https = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = uri.IsDefaultPort ? -1 : uri.Port };
        _upgradedTo = https.Uri.AbsoluteUri;
        core.Navigate(_upgradedTo);
        return true;
    }

    void ShowHttpsWarning(CoreWebView2 core, string httpUrl)
    {
        _upgradedFrom = null;
        var t = ThemeManager.Current;
        string P(string v) => Uri.EscapeDataString(v);
        _plumeNavigating = true;
        core.Navigate($"https://{StartHost}/https-warning.html?u={P(httpUrl)}&a={P(Theme.Hex(ThemeManager.Accent))}" +
                      $"&bg={P(t.BgDeep)}&in={P(t.BgPanel)}&bd={P(t.Border)}&tx={P(t.TextMain)}&dm={P(t.TextDim)}");
    }

    /// <summary>
    /// Appareils du réseau local (box, imprimante, NAS…) qui n'ont presque jamais de HTTPS : laissés en HTTP.
    /// Une adresse IP publique, elle, passe en HTTPS comme un nom de domaine.
    /// </summary>
    static bool IsLocalHost(string host)
    {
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
        if (WebView.CoreWebView2 is { } core)
            _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, _youTubeScriptId);
    }

    string? _lastStripped;

    void OnResourceRequested(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (App.Settings.GlobalPrivacyControl) Privacy.AddHeaders(e.Request);
        if (!App.Settings.AdBlock) return;
        if (AdBlocker.IsWhitelisted(_pageHost)) return;

        var url = e.Request.Uri;
        var host = TryHost(url);
        if (host == null) return;
        // La page demandée elle-même n'est jamais bloquée, seulement ce qu'elle charge
        if (!AdBlocker.ShouldBlock(url, host, _pageHost, e.ResourceContext)) return;

        e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
        BlockedCount++;
        Changed?.Invoke(this);
    }

    async Task LoadFaviconAsync()
    {
        try
        {
            using var stream = await WebView.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Length == 0) { Favicon = null; }
            else
            {
                // Le flux de WebView2 (COM) ne se rembobine pas : WPF le prend pour un téléchargement
                // et échoue (0x80072EE4). On le copie d'abord en mémoire.
                var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                // Gardée sur le disque pour afficher l'icône des onglets pas encore ouverts
                if (!IsPrivate && _pageHost is { Length: > 0 } site)
                    try
                    {
                        Directory.CreateDirectory(Storage.IconFolder);
                        await File.WriteAllBytesAsync(Storage.SiteIconPath(site), memory.ToArray());
                    }
                    catch { }
                memory.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = memory;
                bmp.EndInit();
                bmp.Freeze();
                Favicon = bmp;
            }
        }
        catch { Favicon = null; }
        _icon.Source = Favicon;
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
            using var stream = await WebView.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Length == 0) return false;
            await using var file = File.Create(path);
            await stream.CopyToAsync(file);
            return true;
        }
        catch { return false; }
    }

    public void Navigate(string url)
    {
        // Moteur web pas encore prêt : l'adresse attend (ne jamais passer par WebView.Source, qui
        // créerait un moteur avec un autre environnement que celui de Plume)
        if (WebView.CoreWebView2 == null)
        {
            PendingUrl = url;
            if (_active) _ = EnsureLoadedAsync();
            return;
        }
        _plumeNavigating = IsInternalUrl(url);
        WebView.CoreWebView2.Navigate(url);
    }

    public void Dispose()
    {
        _suspendTimer.Stop();
        _unloadTimer.Stop();
        _spin.BeginAnimation(RotateTransform.AngleProperty, null);
        WebView.Dispose();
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
