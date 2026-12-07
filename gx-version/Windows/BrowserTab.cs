using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WPath = System.Windows.Shapes.Path;

namespace Plume;

/// <summary>Un onglet : sa vue web, son en-tête dans la barre d'onglets et son compteur de blocage.</summary>
public class BrowserTab
{
    public const string StartHost = "plume.local";
    public static string StartUrl =>
        $"https://{StartHost}/start.html?s={Uri.EscapeDataString(App.Settings.SearchUrl)}" +
        $"&a={Uri.EscapeDataString(App.Settings.AccentColor)}";

    public WebView2 WebView { get; private set; }
    public Border Header { get; }

    public string Title { get; private set; }
    public ImageSource? Favicon { get; private set; }
    public int BlockedCount { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsPinned { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime LastActive { get; private set; } = DateTime.UtcNow;
    public bool IsReady => WebView.CoreWebView2 != null;

    /// <summary>Adresse à charger quand l'onglet sera réveillé (onglets restaurés ou libérés).</summary>
    public string? PendingUrl { get; set; }

    public bool IsPlayingAudio => WebView.CoreWebView2?.IsDocumentPlayingAudio == true;
    public bool IsMuted => WebView.CoreWebView2?.IsMuted == true;
    public bool HasAudio => IsPlayingAudio || IsMuted;

    public string Url
    {
        get
        {
            if (PendingUrl != null) return PendingUrl;
            var u = WebView.CoreWebView2?.Source ?? "";
            if (u == "about:blank") return "";
            return u.Contains("://" + StartHost + "/") ? "" : u;
        }
    }

    /// <summary>Déclenché quand le titre, l'adresse, l'icône, le chargement ou le compteur change.</summary>
    public event Action<BrowserTab>? Changed;
    public event Action<BrowserTab>? CloseRequested;
    public event Action<BrowserTab>? SelectRequested;
    public event Action<BrowserTab>? ContextRequested;
    /// <summary>Le moteur web de l'onglet est prêt (aussi après le réveil d'un onglet libéré).</summary>
    public event Action<BrowserTab, CoreWebView2>? CoreReady;
    /// <summary>Le site veut ouvrir une nouvelle fenêtre (lien target=_blank, pop-up de connexion…).</summary>
    public Func<CoreWebView2NewWindowRequestedEventArgs, Task>? NewWindowHandler;

    readonly Image _icon = new() { Width = 16, Height = 16, Visibility = Visibility.Collapsed };
    readonly WPath _fallbackIcon = Ui.Icon("I_Globe", "IcoSm");
    readonly Grid _iconHost = new() { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBlock _title;
    readonly WPath _audioIcon = Ui.Icon("I_Volume", "IcoSm");
    readonly Button _close;
    readonly Border _accentBar = new()
    {
        Height = 2, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1),
        Margin = new Thickness(8, 0, 8, 0), Visibility = Visibility.Hidden,
    };
    readonly DispatcherTimer _suspendTimer = new();

    CoreWebView2Environment? _env;
    Task? _initTask;
    bool _netLimited;
    string? _pageHost;

    public BrowserTab(string? initialTitle = null)
    {
        Title = string.IsNullOrWhiteSpace(initialTitle) ? "Nouvel onglet" : initialTitle;
        WebView = NewWebView();

        _accentBar.SetResourceReference(Border.BackgroundProperty, "Accent");

        _title = new TextBlock
        {
            Text = Title, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");

        _fallbackIcon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        _iconHost.Children.Add(_fallbackIcon);
        _iconHost.Children.Add(_icon);
        _iconHost.VerticalAlignment = VerticalAlignment.Center;

        _audioIcon.Visibility = Visibility.Collapsed;
        _audioIcon.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        _audioIcon.Margin = new Thickness(2, 0, 2, 0);
        _audioIcon.VerticalAlignment = VerticalAlignment.Center;

        _close = Ui.IconButton("I_Close", "Fermer l'onglet (Ctrl+W)", (_, _) => CloseRequested?.Invoke(this), 22);
        _close.Height = 22;

        var grid = new Grid { Margin = new Thickness(10, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_audioIcon, 2);
        Grid.SetColumn(_close, 3);
        grid.Children.Add(_iconHost);
        grid.Children.Add(_title);
        grid.Children.Add(_audioIcon);
        grid.Children.Add(_close);

        var root = new Grid();
        root.Children.Add(grid);
        root.Children.Add(_accentBar);

        Header = new Border
        {
            Width = 200, Height = 34, Margin = new Thickness(0, 6, 4, 0),
            CornerRadius = new CornerRadius(9, 9, 0, 0), Child = root, Cursor = Cursors.Hand,
            Background = Brushes.Transparent, ToolTip = Title,
        };
        Header.MouseLeftButtonDown += (_, e) => { SelectRequested?.Invoke(this); e.Handled = true; };
        Header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(this); };
        Header.MouseRightButtonUp += (_, e) => { ContextRequested?.Invoke(this); e.Handled = true; };
        Header.MouseEnter += (_, _) => { if (!IsActive) Header.SetResourceReference(Border.BackgroundProperty, "BgRaised"); };
        Header.MouseLeave += (_, _) => { if (!IsActive) Header.Background = Brushes.Transparent; };
        // Indispensable avec la barre de titre personnalisée : les onglets restent cliquables
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(Header, true);

        _suspendTimer.Tick += async (_, _) =>
        {
            _suspendTimer.Stop();
            // Met l'onglet caché en veille pour libérer de la mémoire et du processeur.
            // Sans effet si l'onglet joue du son ou n'est pas encore chargé.
            try { if (WebView.CoreWebView2 != null && !IsActive) await WebView.CoreWebView2.TrySuspendAsync(); }
            catch { }
        };
    }

    static WebView2 NewWebView() =>
        new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 10, 16) };

    // ───────── Apparence / état ─────────

    public void SetActive(bool active)
    {
        IsActive = active;
        if (active) Header.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        else { Header.Background = Brushes.Transparent; LastActive = DateTime.UtcNow; }
        _title.Opacity = active ? 1 : 0.65;
        _accentBar.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        WebView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        _suspendTimer.Stop();
        try { if (active && WebView.CoreWebView2?.IsSuspended == true) WebView.CoreWebView2.Resume(); } catch { }
        if (!active && App.Settings.SuspendTabsAfterMinutes > 0)
        {
            _suspendTimer.Interval = TimeSpan.FromMinutes(App.Settings.SuspendTabsAfterMinutes);
            _suspendTimer.Start();
        }
        ApplyBackgroundMode();
    }

    /// <summary>Les onglets cachés utilisent moins de mémoire (réglage « mode économe »).</summary>
    public void ApplyBackgroundMode()
    {
        var core = WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            core.MemoryUsageTargetLevel = !IsActive && App.Settings.LowMemoryBackgroundTabs
                ? CoreWebView2MemoryUsageTargetLevel.Low
                : CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        catch { }
    }

    public void SetPinned(bool pinned)
    {
        IsPinned = pinned;
        Header.Width = pinned ? 46 : 200;
        _title.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        _close.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        _iconHost.Margin = pinned ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        Header.ToolTip = Title;
    }

    public void ToggleMute()
    {
        var core = WebView.CoreWebView2;
        if (core != null) core.IsMuted = !core.IsMuted;
    }

    void UpdateAudioIcon()
    {
        bool muted = IsMuted;
        _audioIcon.Visibility = HasAudio ? Visibility.Visible : Visibility.Collapsed;
        _audioIcon.SetResourceReference(WPath.DataProperty, muted ? "I_Mute" : "I_Volume");
        Changed?.Invoke(this);
    }

    // ───────── Moteur web ─────────

    /// <summary>Prépare le moteur web de l'onglet (une seule fois, même si on l'appelle plusieurs fois).</summary>
    public Task InitAsync(CoreWebView2Environment env) => _initTask ??= InitCoreAsync(env);

    async Task InitCoreAsync(CoreWebView2Environment env)
    {
        _env = env;
        try { await WebView.EnsureCoreWebView2Async(env); }
        catch { _initTask = null; throw; }

        var core = WebView.CoreWebView2;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = true;
        core.Settings.IsPasswordAutosaveEnabled = false;

        core.SetVirtualHostNameToFolderMapping(StartHost,
            System.IO.Path.Combine(AppContext.BaseDirectory, "start"), CoreWebView2HostResourceAccessKind.DenyCors);

        // Toutes les requêtes (images, scripts, iframes, workers…) passent par le bloqueur
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => OnResourceRequested(e);

        core.NavigationStarting += (_, e) =>
        {
            if (!e.IsRedirected) BlockedCount = 0;
            _pageHost = TryHost(e.Uri);
            IsLoading = true;
            if (_netLimited) _ = ApplyNetworkLimitAsync();
            Changed?.Invoke(this);
        };
        core.NavigationCompleted += (_, _) => { IsLoading = false; Changed?.Invoke(this); };
        core.SourceChanged += (_, _) => { _pageHost = TryHost(core.Source); Changed?.Invoke(this); };
        core.HistoryChanged += (_, _) => Changed?.Invoke(this);
        core.DocumentTitleChanged += (_, _) =>
        {
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Sans titre" : core.DocumentTitle;
            _title.Text = Title;
            Header.ToolTip = Title;
            Changed?.Invoke(this);
        };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync();
        core.IsDocumentPlayingAudioChanged += (_, _) => UpdateAudioIcon();
        core.IsMutedChanged += (_, _) => UpdateAudioIcon();
        core.NewWindowRequested += async (_, e) =>
        {
            if (NewWindowHandler == null) return;
            var deferral = e.GetDeferral();
            try { await NewWindowHandler(e); }
            finally { deferral.Complete(); }
        };

        UpdateAudioIcon();
        ApplyBackgroundMode();
        CoreReady?.Invoke(this, core);

        if (PendingUrl != null)
        {
            var url = PendingUrl;
            PendingUrl = null;
            Navigate(url);
        }
    }

    void OnResourceRequested(CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!App.Settings.AdBlock || _env == null) return;
        if (AdBlocker.IsWhitelisted(_pageHost)) return;

        var host = TryHost(e.Request.Uri);
        if (host == null) return;
        // On ne bloque jamais la page que l'utilisateur a demandée, seulement ce qu'elle charge
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && host == _pageHost) return;
        if (!AdBlocker.IsBlocked(host)) return;

        e.Response = _env.CreateWebResourceResponse(null, 403, "Blocked", "");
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
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                Favicon = bmp;
            }
        }
        catch { Favicon = null; }
        _icon.Source = Favicon;
        _icon.Visibility = Favicon == null ? Visibility.Collapsed : Visibility.Visible;
        _fallbackIcon.Visibility = Favicon == null ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke(this);
    }

    /// <summary>Enregistre l'icône actuelle en PNG (pour les favoris).</summary>
    public async Task<bool> SaveFaviconAsync(string path)
    {
        try
        {
            using var stream = await WebView.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Length == 0) return false;
            await using var file = System.IO.File.Create(path);
            await stream.CopyToAsync(file);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Limite de débit du réglage « Limiteur réseau » (GX Control).</summary>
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

    public void Navigate(string url)
    {
        PendingUrl = null;
        if (WebView.CoreWebView2 != null) WebView.CoreWebView2.Navigate(url);
        else PendingUrl = url;
    }

    /// <summary>
    /// Libère toute la mémoire de l'onglet. Il garde sa place dans la barre et se rechargera quand on le rouvrira.
    /// L'appelant doit retirer l'ancienne vue de la page puis ajouter la nouvelle (WebView) à la place.
    /// </summary>
    public void Discard()
    {
        var url = Url;
        var old = WebView;
        WebView = NewWebView();
        WebView.Visibility = Visibility.Collapsed;
        try { old.Dispose(); } catch { }

        _initTask = null;
        _netLimited = false;
        _suspendTimer.Stop();
        PendingUrl = string.IsNullOrEmpty(url) ? null : url;
        BlockedCount = 0;
        IsLoading = false;
        _audioIcon.Visibility = Visibility.Collapsed;
        Changed?.Invoke(this);
    }

    public void Dispose()
    {
        _suspendTimer.Stop();
        try { WebView.Dispose(); } catch { }
    }

    static string? TryHost(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.Host : null;
}
