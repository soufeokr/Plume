using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.Wpf;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Page web d'un panneau latéral (Music Player, messageries). Elle partage la session des onglets :
/// on se connecte une fois, dans un onglet ou dans le panneau. Les pubs sont bloquées comme dans les onglets.
/// </summary>
public sealed class WebPanelView : Grid
{
    ChromiumWebBrowser? _view;
    DevToolsClient? _devTools;
    string? _youTubeScriptId;
    bool _playing, _muted;
    readonly DispatcherTimer _audioTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ChromiumWebBrowser? View => _view;
    public bool IsCreated => _view != null;
    public bool IsPlayingAudio => _playing && _view != null;
    public bool IsMuted => _muted;

    /// <summary>Le son de la page a commencé ou s'est arrêté.</summary>
    public event Action? AudioChanged;
    /// <summary>Le titre de la page a changé (les messageries y affichent le nombre de messages non lus).</summary>
    public event Action<string>? TitleChanged;

    public WebPanelView()
    {
        SetResourceReference(BackgroundProperty, "BgDeep");
        _audioTimer.Tick += async (_, _) =>
        {
            if (_view?.IsBrowserInitialized != true) return;
            bool playing = await Engine.EvalJsonAsync(_view,
                "[...document.querySelectorAll('video,audio')].some(m => !m.paused && m.readyState > 2) || navigator.mediaSession?.playbackState === 'playing'") == "true";
            if (playing == _playing) return;
            _playing = playing;
            AudioChanged?.Invoke();
        };
    }

    public Task<bool> EnsureAsync(string url, Func<string, CoreWebView2WebResourceContext, string, bool> shouldBlock,
        Func<string, Task> openTab, string? documentScript = null, bool youTubeAdBlock = false)
    {
        if (_view != null) return Task.FromResult(true);
        var view = new ChromiumWebBrowser();
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        view.BrowserSettings = new BrowserSettings { WindowlessFrameRate = Wheel.FrameRate, BackgroundColor = Cef.ColorSetARGB(255, bg.R, bg.G, bg.B) };
        view.RequestHandler = new PlumeRequestHandler { ShouldBlock = shouldBlock };
        // Fenêtres de connexion et liens externes : dans un onglet normal (même session)
        view.LifeSpanHandler = new PlumeLifeSpanHandler
        {
            Popup = (target, background, gesture) => { if (gesture) Engine.OnUi(() => openTab(target)); },
        };
        view.DownloadHandler = Engine.Downloads;
        view.TitleChanged += (_, e) => TitleChanged?.Invoke(e.NewValue as string ?? "");
        view.IsBrowserInitializedChanged += async (_, _) =>
        {
            if (!view.IsBrowserInitialized || _view != view) return;
            // Réglages envoyés ensemble et jamais attendus plus de 0,7 s : le lecteur s'ouvre tout de suite
            try
            {
                _devTools = view.GetDevToolsClient();
                // Sans le domaine Page, les scripts de début de page ne tourneraient jamais
                var pending = new List<Task> { Engine.EnablePageAsync(_devTools) };
                Task<string?>? yt = null;
                if (youTubeAdBlock && YouTubeAdBlock.Script() is { Length: > 0 } ytScript) pending.Add(yt = Engine.AddDocumentScriptAsync(_devTools, ytScript));
                if (documentScript != null) pending.Add(Engine.AddDocumentScriptAsync(_devTools, documentScript));
                if (App.Settings.GlobalPrivacyControl) pending.Add(Engine.AddDocumentScriptAsync(_devTools, Privacy.GpcScript));
                await Task.WhenAny(Task.WhenAll(pending), Task.Delay(700));
                if (yt is { IsCompletedSuccessfully: true }) _youTubeScriptId = yt.Result;
            }
            catch { }
            if (_view != view) return;
            try { view.GetBrowserHost()?.SetAudioMuted(_muted); } catch { }
            view.LoadUrl(url);
        };
        _view = view;
        Children.Add(view);
        _audioTimer.Start();
        return Task.FromResult(true);
    }

    public void Navigate(string url) => _view?.LoadUrl(url);
    public bool CanGoBack => _view?.CanGoBack == true;
    public void GoBack() { if (CanGoBack) _view!.Back(); }
    public void Reload() => _view?.Reload();

    public void SetMuted(bool muted)
    {
        _muted = muted;
        try { _view?.GetBrowserHost()?.SetAudioMuted(muted); } catch { }
        AudioChanged?.Invoke();
    }

    /// <summary>Évalue une expression JavaScript ; renvoie son résultat en JSON ("" si la page n'est pas prête).</summary>
    public Task<string> ExecuteScriptAsync(string expression) => Engine.EvalJsonAsync(_view, expression);
    public void RunScript(string script) => Engine.Run(_view, script);

    public async Task RefreshYouTubeAsync()
    {
        if (_devTools == null || _youTubeScriptId == null) return;
        await Engine.RemoveDocumentScriptAsync(_devTools, _youTubeScriptId);
        _youTubeScriptId = YouTubeAdBlock.Script() is { Length: > 0 } yt ? await Engine.AddDocumentScriptAsync(_devTools, yt) : null;
    }

    public void ApplyTheme() { }

    /// <summary>Ferme la page : plus de son, mémoire rendue.</summary>
    public void Close()
    {
        _audioTimer.Stop();
        Children.Clear();
        _devTools?.Dispose();
        _devTools = null;
        _view?.Dispose();
        _view = null;
        _youTubeScriptId = null;
        _playing = false;
        AudioChanged?.Invoke();
    }
}
