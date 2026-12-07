using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Lecteur de musique (YouTube Music ou Deezer). Il vit dans une fenêtre flottante :
/// on la masque, la musique continue ; on l'arrête, tout est libéré.
/// </summary>
public class MusicPanel : DockPanel
{
    static readonly Dictionary<string, string> Urls = new()
    {
        ["youtube"] = "https://music.youtube.com/",
        ["deezer"] = "https://www.deezer.com/fr/",
    };

    readonly Func<CoreWebView2Environment?> _env;
    readonly Func<Task<BrowserTab>> _newTab;
    readonly Grid _host = new();
    readonly Button _yt, _deezer, _eco, _mute;
    WebView2? _view;

    public bool IsPlaying => _view?.CoreWebView2?.IsDocumentPlayingAudio == true;
    public bool IsRunning => _view != null;

    /// <summary>La lecture démarre ou s'arrête (pour allumer l'icône de la barre latérale).</summary>
    public event Action? PlayingChanged;

    public MusicPanel(Func<CoreWebView2Environment?> env, Func<Task<BrowserTab>> newTab)
    {
        _env = env;
        _newTab = newTab;
        _host.SetResourceReference(Panel.BackgroundProperty, "BgDeep");

        _yt = Ui.TextButton("YouTube Music", "PillButton", (_, _) => Switch("youtube"));
        _deezer = Ui.TextButton("Deezer", "PillButton", (_, _) => Switch("deezer"));
        _eco = Ui.TextButton("Éco", "PillButton", (_, _) => ToggleEco());
        _eco.ToolTip = "Économie de données : les images (pochettes, miniatures) ne sont pas chargées";
        _mute = Ui.IconButton("I_Volume", "Couper le son", (_, _) => ToggleMute(), 28);
        var stop = Ui.IconButton("I_Power", "Arrêter le lecteur (libère la mémoire)", (_, _) => Stop(), 28);

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_yt);
        left.Children.Add(_deezer);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_eco);
        right.Children.Add(_mute);
        right.Children.Add(stop);

        var bar = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        bar.Children.Add(left);
        bar.Children.Add(right);

        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_host);
        UpdateHeader();
    }

    /// <summary>Crée le lecteur à la première ouverture : aucune donnée n'est consommée avant.</summary>
    public async Task EnsureStartedAsync()
    {
        if (_view != null) return;
        var env = _env();
        if (env == null) return;

        _view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 10, 16) };
        _host.Children.Add(_view);

        try { await _view.EnsureCoreWebView2Async(env); }
        catch { Stop(); return; }

        var core = _view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (ShouldBlock(e, core.Source))
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        core.IsDocumentPlayingAudioChanged += (_, _) => PlayingChanged?.Invoke();
        core.IsMutedChanged += (_, _) => UpdateHeader();

        // Connexion Google / Deezer : la fenêtre s'ouvre dans un onglet normal
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                var tab = await _newTab();
                if (tab.IsReady) e.NewWindow = tab.WebView.CoreWebView2; else e.Handled = true;
            }
            finally { deferral.Complete(); }
        };

        core.Navigate(CurrentUrl());
    }

    static bool ShouldBlock(CoreWebView2WebResourceRequestedEventArgs e, string pageUrl)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return false;
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document &&
            Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) && page.Host == uri.Host)
            return false;
        if (App.Settings.AdBlock && AdBlocker.IsBlocked(uri.Host)) return true;
        // Mode Éco : pas d'images (le son, lui, passe toujours)
        return App.Settings.MusicDataSaver && e.ResourceContext == CoreWebView2WebResourceContext.Image;
    }

    /// <summary>Ferme le lecteur : plus de son, plus de mémoire utilisée.</summary>
    public void Stop()
    {
        _host.Children.Clear();
        try { _view?.Dispose(); } catch { }
        _view = null;
        PlayingChanged?.Invoke();
        StopRequested?.Invoke();
    }

    public event Action? StopRequested;

    static string CurrentUrl() =>
        Urls.TryGetValue(App.Settings.MusicService, out var url) ? url : Urls["youtube"];

    void Switch(string service)
    {
        if (App.Settings.MusicService == service && _view != null) return;
        App.Settings.MusicService = service;
        App.Settings.Save();
        _view?.CoreWebView2?.Navigate(CurrentUrl());
        UpdateHeader();
    }

    void ToggleEco()
    {
        App.Settings.MusicDataSaver = !App.Settings.MusicDataSaver;
        App.Settings.Save();
        UpdateHeader(); // s'applique aux prochaines pages, sans couper la musique en cours
    }

    void ToggleMute()
    {
        var core = _view?.CoreWebView2;
        if (core != null) core.IsMuted = !core.IsMuted;
        UpdateHeader();
    }

    void UpdateHeader()
    {
        bool yt = App.Settings.MusicService != "deezer";
        _yt.Tag = yt ? "on" : null;
        _deezer.Tag = yt ? null : "on";
        _eco.Tag = App.Settings.MusicDataSaver ? "on" : null;

        bool muted = _view?.CoreWebView2?.IsMuted == true;
        _mute.Content = Ui.Icon(muted ? "I_Mute" : "I_Volume", "IcoSm");
        _mute.ToolTip = muted ? "Rétablir le son" : "Couper le son";
    }
}
