using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>Accès du banc de test (SelfTest.cs) aux pages des extensions : arrière-plan, popup et options hors fenêtre.</summary>
public static partial class ExtensionHost
{
    /// <summary>Le système d'extensions a démarré (pages d'arrière-plan lancées).</summary>
    internal static bool SelfTestReady => _layer != null && _main != null;

    internal static ChromiumWebBrowser? SelfTestBackground(string extId) => Backgrounds.TryGetValue(extId, out var b) ? b : null;

    internal static string? SelfTestPageUrl(ChromeExtension ext, string relative) => PageUrl(ext, relative);

    internal static bool SelfTestHasOffscreen(string extId) => Offscreens.ContainsKey(extId);

    /// <summary>Mondes isolés de l'extension qui se sont présentés (content.hello) dans cet onglet.</summary>
    internal static int SelfTestIsoCount(BrowserTab tab, string extId) =>
        IsoContexts.TryGetValue((tab.ExtId, extId), out var set) ? set.Count : 0;

    /// <summary>Ouvre une page de l'extension (popup, options) comme OpenAction, mais dans la couche cachée.</summary>
    internal static ChromiumWebBrowser? SelfTestOpenPage(ChromeExtension ext, string relative, double width, double height)
    {
        if (_layer == null) return null;
        var url = PageUrl(ext, relative);
        if (url == null) return null;
        var view = CreateExtensionBrowser(ext, "popup", url);
        view.Width = width;
        view.Height = height;
        view.IsHitTestVisible = false;
        view.LifeSpanHandler = new PlumeLifeSpanHandler { Popup = (target, background, gesture) => Engine.OnUi(() => _ = _main?.GxOpenUrlTab(target)) };
        var id = ext.Id;
        view.Message += (frame, text, from) => Receive(view, frame, text, from, null, id);
        PageOwners[view] = id;
        _layer.Children.Add(view);
        return view;
    }

    /// <summary>Banc de test : la fenêtre d'action reste ouverte, et les tailles demandées par son contenu sont notées.</summary>
    internal static bool SelfTestKeepPopup;
    internal static readonly List<string> SelfTestSizes = new();
    internal static (ChromiumWebBrowser View, System.Windows.Controls.Border Card)? SelfTestPopup =>
        _popup is { IsOpen: true, Child: System.Windows.Controls.Border { Child: ChromiumWebBrowser v } c } ? (v, c) : null;
    internal static void SelfTestClosePopup() { if (_popup != null) _popup.IsOpen = false; }

    internal static void SelfTestClosePage(ChromiumWebBrowser view)
    {
        PageOwners.Remove(view);
        _layer?.Children.Remove(view);
        try { view.Dispose(); } catch { }
    }
}
