using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>Un onglet : sa vue web, son en-tête dans la barre d'onglets et son compteur de blocage.</summary>
public class BrowserTab
{
    public const string StartHost = "plume.local";
    public static string StartUrl =>
        $"https://{StartHost}/start.html?s={Uri.EscapeDataString(App.Settings.SearchUrl)}" +
        $"&a={Uri.EscapeDataString(App.Settings.AccentColor)}";

    public WebView2 WebView { get; } = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(14, 12, 21) };
    public Border Header { get; }

    public string Title { get; private set; } = "Nouvel onglet";
    public ImageSource? Favicon { get; private set; }
    public int BlockedCount { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsReady => WebView.CoreWebView2 != null;

    /// <summary>Adresse à charger plus tard (onglets restaurés : chargés seulement quand on les ouvre).</summary>
    public string? PendingUrl { get; set; }

    public string Url
    {
        get
        {
            var u = PendingUrl ?? WebView.CoreWebView2?.Source ?? WebView.Source?.ToString() ?? "";
            if (u == "about:blank") return "";
            return u.Contains("://" + StartHost + "/") ? "" : u;
        }
    }

    /// <summary>Déclenché quand le titre, l'adresse, l'icône, le chargement ou le compteur change.</summary>
    public event Action<BrowserTab>? Changed;
    public event Action<BrowserTab>? CloseRequested;
    public event Action<BrowserTab>? SelectRequested;
    /// <summary>Le site veut ouvrir une nouvelle fenêtre (lien target=_blank, pop-up de connexion…).</summary>
    public Func<CoreWebView2NewWindowRequestedEventArgs, Task>? NewWindowHandler;

    readonly Image _icon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBlock _title = new()
    {
        Text = "Nouvel onglet", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    readonly Border _accentBar = new() { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1) };
    readonly DispatcherTimer _suspendTimer = new();
    string? _pageHost;
    string? _youTubeScriptId;

    public BrowserTab()
    {
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        _accentBar.SetResourceReference(Border.BackgroundProperty, "Accent");
        _accentBar.Visibility = Visibility.Hidden;

        var close = new Button
        {
            Content = "", FontSize = 9, Width = 20, Height = 20,
            ToolTip = "Fermer l'onglet (Ctrl+W)",
        };
        close.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        close.Click += (_, _) => CloseRequested?.Invoke(this);

        var grid = new Grid { Margin = new Thickness(10, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(close, 2);
        grid.Children.Add(_icon);
        grid.Children.Add(_title);
        grid.Children.Add(close);

        var root = new Grid();
        root.Children.Add(grid);
        root.Children.Add(_accentBar);

        Header = new Border
        {
            Width = 200, Height = 32, Margin = new Thickness(0, 4, 4, 0),
            CornerRadius = new CornerRadius(8, 8, 0, 0), Child = root, Cursor = Cursors.Hand,
            ToolTip = Title,
        };
        Header.MouseLeftButtonDown += (_, e) => { SelectRequested?.Invoke(this); e.Handled = true; };
        Header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(this); };
        // Indispensable avec la barre de titre personnalisée : les onglets restent cliquables
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(Header, true);

        _suspendTimer.Tick += async (_, _) =>
        {
            _suspendTimer.Stop();
            // Met l'onglet caché en veille pour libérer de la mémoire et du processeur.
            // Échoue sans risque si l'onglet joue du son ou n'est pas encore chargé.
            try { if (WebView.CoreWebView2 != null && !WebView.IsVisible) await WebView.CoreWebView2.TrySuspendAsync(); }
            catch { }
        };
    }

    public void SetActive(bool active)
    {
        Header.SetResourceReference(Border.BackgroundProperty, active ? "BgPanel" : "BgDeep");
        _title.Opacity = active ? 1 : 0.65;
        _accentBar.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        WebView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        _suspendTimer.Stop();
        if (active)
        {
            if (PendingUrl != null && IsReady) { var u = PendingUrl; PendingUrl = null; Navigate(u); }
            try { if (WebView.CoreWebView2?.IsSuspended == true) WebView.CoreWebView2.Resume(); } catch { }
        }
        else if (App.Settings.SuspendTabsAfterMinutes > 0)
        {
            _suspendTimer.Interval = TimeSpan.FromMinutes(App.Settings.SuspendTabsAfterMinutes);
            _suspendTimer.Start();
        }
    }

    public async Task InitAsync(CoreWebView2Environment env)
    {
        await WebView.EnsureCoreWebView2Async(env);
        var core = WebView.CoreWebView2;

        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = true;
        core.Settings.IsPasswordAutosaveEnabled = false;

        // Pubs YouTube : installé avant tout chargement de page
        _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, null);

        core.SetVirtualHostNameToFolderMapping(StartHost,
            Path.Combine(AppContext.BaseDirectory, "start"), CoreWebView2HostResourceAccessKind.DenyCors);

        // Toutes les requêtes (images, scripts, iframes, workers…) passent par le bloqueur
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => OnResourceRequested(env, e);

        core.NavigationStarting += (_, e) =>
        {
            if (!e.IsRedirected) { BlockedCount = 0; }
            _pageHost = TryHost(e.Uri);
            IsLoading = true;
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
        core.NewWindowRequested += async (_, e) =>
        {
            if (NewWindowHandler == null) return;
            var deferral = e.GetDeferral();
            try { await NewWindowHandler(e); }
            finally { deferral.Complete(); }
        };
    }

    /// <summary>Prend en compte un changement de réglage du bloqueur (au prochain chargement de page).</summary>
    public async Task RefreshYouTubeAdBlockAsync()
    {
        if (WebView.CoreWebView2 is { } core)
            _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, _youTubeScriptId);
    }

    void OnResourceRequested(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!App.Settings.AdBlock) return;
        if (AdBlocker.IsWhitelisted(_pageHost)) return;

        var host = TryHost(e.Request.Uri);
        if (host == null) return;
        // On ne bloque jamais la page que l'utilisateur a demandée, seulement ce qu'elle charge
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && host == _pageHost) return;
        if (!AdBlocker.IsBlocked(host)) return;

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
        Changed?.Invoke(this);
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
        if (WebView.CoreWebView2 != null) WebView.CoreWebView2.Navigate(url);
        else WebView.Source = new Uri(url);
    }

    public void Dispose()
    {
        _suspendTimer.Stop();
        WebView.Dispose();
    }

    static string? TryHost(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.Host : null;
}
