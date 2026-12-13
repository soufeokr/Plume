using CefSharp;
using CefSharp.Handler;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>Bloqueur de pubs, Global Privacy Control et liens nettoyés, pour le moteur Chromium.</summary>
public sealed class PlumeRequestHandler : RequestHandler
{
    readonly Action<int>? _blocked;
    public PlumeRequestHandler(Action<int>? blocked = null) => _blocked = blocked;

    protected override bool OnBeforeBrowse(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, bool userGesture, bool isRedirect)
    {
        // Liens pistés (utm_…, fbclid, gclid…) : on ouvre la même page sans ces paramètres
        if (frame.IsMain && App.Settings.StripTrackingParams && Privacy.StripTracking(request.Url) is { } clean && clean != request.Url)
        {
            frame.LoadUrl(clean);
            return true;
        }
        return false;
    }

    protected override IResourceRequestHandler GetResourceRequestHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
        IRequest request, bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
        => new PlumeResourceHandler(_blocked);
}

public sealed class PlumeResourceHandler : ResourceRequestHandler
{
    readonly Action<int>? _blocked;
    public PlumeResourceHandler(Action<int>? blocked) => _blocked = blocked;

    protected override CefReturnValue OnBeforeResourceLoad(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, IRequestCallback callback)
    {
        try
        {
            if (App.Settings.GlobalPrivacyControl)
            {
                request.SetHeaderByName("Sec-GPC", "1", true);
                request.SetHeaderByName("DNT", "1", true);
            }
            if (!App.Settings.AdBlock) return CefReturnValue.Continue;
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)) return CefReturnValue.Continue;
            var pageUrl = browser?.MainFrame?.Url ?? "";
            var pageHost = Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) ? page.Host : null;
            if (AdBlocker.IsWhitelisted(pageHost)) return CefReturnValue.Continue;
            var context = Map(request.ResourceType);
            if (context == CoreWebView2WebResourceContext.Document && frame?.IsMain == true) return CefReturnValue.Continue;
            if (AdBlocker.ShouldBlock(request.Url, uri.Host, pageHost, context))
            {
                _blocked?.Invoke(browser?.Identifier ?? 0);
                return CefReturnValue.Cancel;
            }
        }
        catch { }
        return CefReturnValue.Continue;
    }

    static CoreWebView2WebResourceContext Map(ResourceType type) => type switch
    {
        ResourceType.MainFrame or ResourceType.SubFrame => CoreWebView2WebResourceContext.Document,
        ResourceType.Stylesheet => CoreWebView2WebResourceContext.Stylesheet,
        ResourceType.Script or ResourceType.Worker or ResourceType.SharedWorker or ResourceType.ServiceWorker => CoreWebView2WebResourceContext.Script,
        ResourceType.Image or ResourceType.Favicon => CoreWebView2WebResourceContext.Image,
        ResourceType.FontResource => CoreWebView2WebResourceContext.Font,
        ResourceType.Media => CoreWebView2WebResourceContext.Media,
        ResourceType.Xhr => CoreWebView2WebResourceContext.XmlHttpRequest,
        ResourceType.Ping => CoreWebView2WebResourceContext.Ping,
        _ => CoreWebView2WebResourceContext.Other,
    };
}

/// <summary>Fenêtres surgissantes : ouvertes dans un nouvel onglet (bloquées si aucun clic ne les a demandées).</summary>
public sealed class PlumeLifeSpanHandler : LifeSpanHandler
{
    readonly Action<string> _openTab;
    public PlumeLifeSpanHandler(Action<string> openTab) => _openTab = openTab;

    protected override bool OnBeforePopup(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, string targetUrl,
        string targetFrameName, WindowOpenDisposition targetDisposition, bool userGesture, IPopupFeatures popupFeatures,
        IWindowInfo windowInfo, IBrowserSettings browserSettings, ref bool noJavascriptAccess, out IWebBrowser? newBrowser)
    {
        newBrowser = null;
        if (userGesture && !string.IsNullOrEmpty(targetUrl) && !AdBlocker.ShouldBlockPopup(targetUrl, null)) _openTab(targetUrl);
        return true; // on n'ouvre jamais de fenêtre séparée
    }
}
