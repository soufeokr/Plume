using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Page web d'un panneau latéral (Music Player, messageries). Elle partage la session des onglets :
/// on se connecte une fois, dans un onglet ou dans le panneau. Les pubs sont bloquées comme dans les onglets.
/// </summary>
public sealed class WebPanelView : Grid
{
    WebView2? _view;
    string? _youTubeScriptId;

    public WebView2? View => _view;
    public CoreWebView2? Core => _view?.CoreWebView2;
    public bool IsCreated => _view != null;

    /// <summary>Le son de la page a commencé ou s'est arrêté.</summary>
    public event Action? AudioChanged;
    /// <summary>Le titre de la page a changé (les messageries y affichent le nombre de messages non lus).</summary>
    public event Action<string>? TitleChanged;

    public WebPanelView()
    {
        SetResourceReference(BackgroundProperty, "BgDeep");
    }

    public async Task<bool> EnsureAsync(CoreWebView2Environment env, string url,
        Func<CoreWebView2WebResourceRequestedEventArgs, string, bool> shouldBlock,
        Func<Task<BrowserTab>> newTab, string? documentScript = null, bool youTubeAdBlock = false)
    {
        if (_view != null) return true;
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        _view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B) };
        Children.Add(_view);
        try { await _view.EnsureCoreWebView2Async(env); }
        catch { Close(); return false; }

        var core = _view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsReputationCheckingRequired = App.Settings.SmartScreen;
        if (youTubeAdBlock) _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, null);
        if (documentScript != null) await core.AddScriptToExecuteOnDocumentCreatedAsync(documentScript);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (shouldBlock(e, core.Source))
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            else if (App.Settings.GlobalPrivacyControl)
                Privacy.AddHeaders(e.Request);
        };
        core.IsDocumentPlayingAudioChanged += (_, _) => AudioChanged?.Invoke();
        core.DocumentTitleChanged += (_, _) => TitleChanged?.Invoke(core.DocumentTitle);

        // Fenêtres de connexion et liens externes : dans un onglet normal (même session)
        core.NewWindowRequested += async (_, e) =>
        {
            if (!e.IsUserInitiated) { e.Handled = true; return; }
            var deferral = e.GetDeferral();
            try
            {
                var tab = await newTab();
                if (tab.IsReady) e.NewWindow = tab.WebView.CoreWebView2;
                else e.Handled = true;
            }
            finally { deferral.Complete(); }
        };

        core.Navigate(url);
        return true;
    }

    public void Navigate(string url) => Core?.Navigate(url);

    public async Task RefreshYouTubeAsync()
    {
        if (Core is { } core && _youTubeScriptId != null)
            _youTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, _youTubeScriptId);
    }

    public void ApplyTheme()
    {
        if (_view == null) return;
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B);
    }

    /// <summary>Ferme la page : plus de son, mémoire rendue.</summary>
    public void Close()
    {
        Children.Clear();
        _view?.Dispose();
        _view = null;
        _youTubeScriptId = null;
        AudioChanged?.Invoke();
    }
}
