using System.IO;
using System.Windows;
using CefSharp;
using CefSharp.Handler;
using CefSharp.SchemeHandler;
using CefSharp.Wpf;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>Données de navigation à effacer.</summary>
[Flags]
public enum BrowsingData
{
    None = 0,
    Cache = 1,
    Cookies = 2,
    SiteData = 4,
    History = 8,
    Downloads = 16,
    Autofill = 32,
    All = Cache | Cookies | SiteData | History | Downloads | Autofill,
}

/// <summary>
/// Moteur web de Plume : Chromium embarqué (CEF, via CefSharp), comme Opera GX. Tous les processus du moteur
/// (pages, GPU, réseau…) sont Plume.exe lui-même : le Gestionnaire des tâches les range sous « Plume ».
/// </summary>
public static class Engine
{
    public static string Root => Path.Combine(Settings.Folder, "Chromium");
    static string WipeFlag => Path.Combine(Settings.Folder, "chromium-wipe.flag");
    static IRequestContext? _private;
    public static readonly PlumeDownloadHandler Downloads = new();

    /// <summary>Démarre le moteur (une fois, avant toute page). Renvoie false s'il ne peut pas démarrer.</summary>
    public static bool Init()
    {
        // « Tout effacer » demandé à la session précédente : le profil est vidé avant que le moteur ne l'ouvre
        if (File.Exists(WipeFlag))
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { }
            try { File.Delete(WipeFlag); } catch { }
        }

        var s = App.Settings;
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        var cef = new CefSettings
        {
            RootCachePath = Root,
            CachePath = Path.Combine(Root, "Default"),
            Locale = "fr",
            AcceptLanguageList = "fr-FR,fr,en-US,en",
            PersistSessionCookies = true,
            LogSeverity = LogSeverity.Disable,
            BrowserSubprocessPath = Environment.ProcessPath!,
            BackgroundColor = Cef.ColorSetARGB(255, bg.R, bg.G, bg.B),
        };
        // Banc de test : erreurs du moteur gardées (un plantage du processus principal y laisse sa trace, voir SelfTest)
        if (App.SelfTestMode)
        {
            cef.LogSeverity = LogSeverity.Warning;
            cef.LogFile = Path.Combine(Settings.Folder, "cef.log");
        }
        // Page de démarrage et pages internes : https://plume.local/… servies depuis %AppData%\Plume\start
        cef.RegisterScheme(new CefCustomScheme
        {
            SchemeName = "https",
            DomainName = BrowserTab.StartHost,
            SchemeHandlerFactory = StartPageFactory(),
        });
        // Fichiers d'extension dans les pages des sites (voir ExtensionWar) ; mêmes options que Lanceur/Plume.cpp
        cef.RegisterScheme(new CefCustomScheme
        {
            SchemeName = ExtensionWar.Scheme, IsStandard = true, IsSecure = true, IsCorsEnabled = true, IsCSPBypassing = true, IsFetchEnabled = true,
            IsLocal = false, IsDisplayIsolated = false, SchemeHandlerFactory = new NoPageFactory(),
        });
        // Vie privée : pas d'adresse IP locale révélée par WebRTC (les appels vidéo marchent toujours)
        // Une extension (VPN : privacy.network.webRTCIPHandlingPolicy) peut l'avoir rendue plus stricte (voir ExtensionNet)
        var webrtc = ExtensionNet.StartupWebRtcPolicy();
        if (webrtc != "default") cef.CefCommandLineArgs["force-webrtc-ip-handling-policy"] = webrtc;
        // « Utiliser l'accélération graphique si disponible » (Paramètres → Système)
        if (!s.HardwareAcceleration)
        {
            cef.CefCommandLineArgs["disable-gpu"] = "1";
            cef.CefCommandLineArgs["disable-gpu-compositing"] = "1";
        }
        // Retour / suivant instantanés (page gardée en mémoire), défilement doux comme Chrome
        // Une seule page gardée par onglet (6 par défaut) : la page précédente revient aussitôt, sans garder tout l'historique en RAM
        var features = "ParallelDownloading,BackForwardCache,BackForwardCacheSize:cache_size/1";
        cef.CefCommandLineArgs["enable-smooth-scrolling"] = "1";
        // Mode sombre forcé : fait par Dark Reader dans les pages (NightMode), plus fidèle que l'inversion du moteur
        cef.CefCommandLineArgs["enable-features"] = features;
        // Extensions : leurs scripts de contenu (all_frames), leur API dans les mondes isolés et le pont externally_connectable
        // doivent aussi atteindre les cadres d'autres sites (connexion dans un iframe, gestionnaires de mots de passe,
        // bloqueurs). Avec l'isolation stricte des sites, ces cadres vivent dans un autre processus que la session du moteur
        // ne voit pas : rien n'y tourne. Plume la désactive donc quand une extension est active (comme beaucoup de
        // navigateurs CEF) ; sans extension, l'isolation de Chromium reste entière.
        if (ChromeExtensions.Installed.Any(e => e.Enabled))
        {
            cef.CefCommandLineArgs["disable-site-isolation-trials"] = "1";
            cef.CefCommandLineArgs["disable-features"] = "IsolateOrigins,site-per-process";
        }
        var ok = Cef.Initialize(cef, performDependencyCheck: true, browserProcessHandler: new PlumeProcessHandler());
        // Comme dans Chrome, les pages d'extension (https://plume.local/ext/…) peuvent appeler les sites de leurs permissions
        // sans être bloquées par CORS (PreMiD, Proton…). Seules les pages servies par Plume ont cette origine.
        if (ok)
        {
            try
            {
                Cef.AddCrossOriginWhitelistEntry("https://" + BrowserTab.StartHost, "https", "", true);
                Cef.AddCrossOriginWhitelistEntry("https://" + BrowserTab.StartHost, "http", "", true);
            }
            catch { }
        }
        return ok;
    }

    public static void Shutdown()
    {
        try { Cef.Shutdown(); } catch { }
    }

    /// <summary>Contexte des onglets privés : rien n'est écrit sur le disque, tout disparaît à la fermeture.</summary>
    public static IRequestContext PrivateContext
    {
        get
        {
            if (_private != null) return _private;
            var context = new RequestContext(new RequestContextSettings { CachePath = "", PersistSessionCookies = false });
            // Les pages internes (nouvel onglet, avertissement HTTPS) existent aussi en navigation privée
            context.RegisterSchemeHandlerFactory("https", BrowserTab.StartHost, StartPageFactory());
            _private = context;
            // Proxy et réglages posés par les extensions (VPN…) : aussi en navigation privée, comme la portée « regular » de Chrome
            try { ExtensionNet.ApplyTo(context); } catch { }
            return context;
        }
    }

    /// <summary>Contexte privé s'il existe déjà (sans le créer).</summary>
    public static IRequestContext? PrivateIfCreated => _private;

    static ISchemeHandlerFactory StartPageFactory() =>
        new PlumeSchemeFactory(new FolderSchemeHandlerFactory(StartPage.Folder, hostName: BrowserTab.StartHost, defaultPage: "start.html"));

    /// <summary>Sert https://plume.local/ ; les pages d'extension ouvertes par Plume reçoivent l'API chrome.* en tête de page.</summary>
    sealed class PlumeSchemeFactory : ISchemeHandlerFactory
    {
        readonly ISchemeHandlerFactory _inner;
        public PlumeSchemeFactory(ISchemeHandlerFactory inner) => _inner = inner;
        public IResourceHandler Create(IBrowser browser, IFrame frame, string schemeName, IRequest request)
        {
            try
            {
                if (ExtensionHost.PageHandler(browser, request.Url) is { } page) return page;
                // Page d'extension ouverte dans un onglet (onboarding, options) : son HTML avec chrome.*, ses fichiers demandés depuis la racine
                if (ExtensionHost.TabPageHtml(frame, request) is { } html) return html;
                if (ExtensionHost.TabPageFile(frame, request) is { } file) return file;
            }
            catch (Exception ex) { ChromeExtensions.Log("Page d'extension : " + ex.Message); }
            // Page web_accessible_resources d'une extension dans une iframe de site (sélecteur d'éléments de uBlock Origin…)
            try { if (ExtensionWar.FrameHandler(request) is { } war) return war; } catch { }
            return _inner.Create(browser, frame, schemeName, request);
        }
    }

    /// <summary>plume-ext:// est servi par PlumeResourceHandler, qui sait qui demande ; nulle part ailleurs.</summary>
    sealed class NoPageFactory : ISchemeHandlerFactory
    {
        public IResourceHandler Create(IBrowser browser, IFrame frame, string schemeName, IRequest request) =>
            new ResourceHandler("text/plain", new MemoryStream(), true) { StatusCode = 404, StatusText = "Not Found" };
    }

    /// <summary>Le dernier onglet privé est fermé : sa session (cookies, cache) est oubliée.</summary>
    public static void ForgetPrivate()
    {
        try { _private?.Dispose(); } catch { }
        _private = null;
    }

    /// <summary>
    /// Efface des données de navigation. Les cookies et le cache partent tout de suite ; pour « tout effacer »,
    /// le reste du profil (stockage des sites…) est vidé au prochain démarrage.
    /// </summary>
    public static async Task ClearAsync(BrowsingData kinds, ChromiumWebBrowser? anyPage, DateTime? since = null)
    {
        try
        {
            // Sur une période (dernière heure, 24 h), les connexions sont gardées : seuls l'historique et le cache partent
            if (kinds.HasFlag(BrowsingData.Cookies) && since == null)
            {
                var manager = Cef.GetGlobalCookieManager();
                if (manager != null) await manager.DeleteCookiesAsync("", "");
            }
            if (anyPage?.IsBrowserInitialized == true)
            {
                using var client = anyPage.GetDevToolsClient();
                if (kinds.HasFlag(BrowsingData.Cache))
                    await Engine.DevToolsCall(client, "Network.clearBrowserCache", null);
                if (kinds.HasFlag(BrowsingData.Cookies) && since == null)
                    await Engine.DevToolsCall(client, "Network.clearBrowserCookies", null);
            }
            if (kinds.HasFlag(BrowsingData.History)) HistoryStore.Clear(since);
            if (kinds.HasFlag(BrowsingData.SiteData) && since == null)
                File.WriteAllText(WipeFlag, DateTime.Now.ToString("o"));
        }
        catch { }
    }

    /// <summary>Supprime les cookies d'un site ; renvoie leur nombre.</summary>
    public static async Task<int> DeleteSiteCookiesAsync(string host)
    {
        var manager = Cef.GetGlobalCookieManager();
        if (manager == null) return 0;
        var bare = host.StartsWith("www.") ? host[4..] : host;
        int count = 0;
        var seen = new HashSet<string>();
        foreach (var url in new[] { $"https://{host}/", $"http://{host}/", $"https://{bare}/", $"https://www.{bare}/" })
        {
            try
            {
                foreach (var cookie in await manager.VisitUrlCookiesAsync(url, true))
                {
                    if (!seen.Add($"{cookie.Domain}|{cookie.Path}|{cookie.Name}")) continue;
                    count++;
                }
                await manager.DeleteCookiesAsync(url, null);
            }
            catch { }
        }
        return count;
    }

    static readonly object DevToolsGate = new();

    /// <summary>
    /// Appel DevTools, envoyé dans l'ordre. CefSharp prend le numéro du message au moteur (compteur par navigateur) sur le fil
    /// appelant, puis l'envoie sur le fil du moteur : deux appels partis de fils différents en même temps (scripts de page
    /// réenregistrés après l'installation d'une extension) arrivaient dans le désordre, le moteur renumérotait le second
    /// (« Generated MessageId … doesn't match ») et la réponse se perdait : script ajouté sans identifiant, donc jamais retiré
    /// (scripts de contenu en double ensuite). Les appels sont émis un par un ; leurs réponses restent attendues en parallèle.
    /// </summary>
    public static Task<CefSharp.DevTools.DevToolsMethodResponse> DevToolsCall(CefSharp.DevTools.DevToolsClient client, string method, IDictionary<string, object>? parameters)
    {
        lock (DevToolsGate) return client.ExecuteDevToolsMethodAsync(method, parameters);
    }

    /// <summary>
    /// Active le domaine Page de la session DevTools. Sans lui, Chromium garde les scripts de
    /// Page.addScriptToEvaluateOnNewDocument mais ne les lance jamais (ni dans la page, ni dans les mondes isolés).
    /// À envoyer sur chaque nouveau client DevTools, avant le premier chargement.
    /// </summary>
    public static async Task EnablePageAsync(CefSharp.DevTools.DevToolsClient client)
    {
        try
        {
            var r = await Engine.DevToolsCall(client, "Page.enable", null);
            if (!r.Success) ChromeExtensions.Log("Page.enable refusé : " + r.ResponseAsJsonString);
        }
        catch (Exception ex) { ChromeExtensions.Log("Page.enable en échec : " + ex.Message); }
    }

    /// <summary>Ajoute un script exécuté au tout début de chaque page (avant les scripts du site). Renvoie son identifiant.</summary>
    public static async Task<string?> AddDocumentScriptAsync(CefSharp.DevTools.DevToolsClient client, string source, string? worldName = null)
    {
        try
        {
            var p = new Dictionary<string, object> { ["source"] = source };
            if (worldName != null) p["worldName"] = worldName;
            var r = await Engine.DevToolsCall(client, "Page.addScriptToEvaluateOnNewDocument", p);
            if (!r.Success) { ChromeExtensions.Log($"Script de page refusé ({source.Length} car.) : {r.ResponseAsJsonString}"); return null; }
            using var doc = System.Text.Json.JsonDocument.Parse(r.ResponseAsJsonString);
            return doc.RootElement.TryGetProperty("identifier", out var id) ? id.GetString() : null;
        }
        catch (Exception ex) { ChromeExtensions.Log($"Script de page en échec ({source.Length} car.) : {ex.Message}"); return null; }
    }

    public static async Task RemoveDocumentScriptAsync(CefSharp.DevTools.DevToolsClient client, string identifier)
    {
        try
        {
            await Engine.DevToolsCall(client, "Page.removeScriptToEvaluateOnNewDocument",
                new Dictionary<string, object> { ["identifier"] = identifier });
        }
        catch { }
    }

    /// <summary>Évalue une expression JavaScript et renvoie son résultat en JSON (comme WebView2), ou "" en cas d'échec.</summary>
    public static async Task<string> EvalJsonAsync(ChromiumWebBrowser? browser, string expression, TimeSpan? timeout = null)
    {
        if (browser?.IsBrowserInitialized != true) return "";
        try
        {
            var expr = expression.Trim().TrimEnd(';');
            var r = await browser.EvaluateScriptAsync("JSON.stringify(" + expr + ")", timeout ?? TimeSpan.FromSeconds(10));
            return r.Success && r.Result is string s ? s : "";
        }
        catch { return ""; }
    }

    /// <summary>Exécute du JavaScript sans attendre de résultat.</summary>
    public static void Run(ChromiumWebBrowser? browser, string script)
    {
        if (browser?.IsBrowserInitialized != true) return;
        try { browser.ExecuteScriptAsync(script); } catch { }
    }

    /// <summary>Exécute sur le fil de l'interface et attend la fin.</summary>
    public static void OnUiSync(Action action)
    {
        var app = Application.Current;
        if (app == null) { action(); return; }
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.Invoke(action);
    }

    public static void OnUi(Action action)
    {
        var app = Application.Current;
        if (app == null) return;
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.BeginInvoke(action);
    }

    /// <summary>Type de ressource CEF → catégorie du bloqueur.</summary>
    public static CoreWebView2WebResourceContext Context(ResourceType type) => type switch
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

/// <summary>Plume est relancé alors qu'il tourne déjà (lien ouvert depuis une autre application) : la fenêtre ouverte s'en charge.</summary>
public sealed class PlumeProcessHandler : BrowserProcessHandler
{
    /// <summary>Adresse demandée par le second lancement (ou null) — appelée sur le fil de l'interface.</summary>
    public static Action<string?>? Relaunched;

    protected override bool OnAlreadyRunningAppRelaunch(IReadOnlyDictionary<string, string> commandLine, string currentDirectory)
    {
        // Une adresse web passée en argument (les clés sans valeur sont les arguments libres)
        string? url = commandLine.Keys.FirstOrDefault(k =>
            k.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || k.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        Engine.OnUi(() => Relaunched?.Invoke(url));
        return true;
    }
}

/// <summary>
/// Requêtes d'une page : navigation (HTTPS automatique, pages internes, liens nettoyés) et ressources
/// (bloqueur de pubs, Global Privacy Control).
/// </summary>
public sealed class PlumeRequestHandler : RequestHandler
{
    /// <summary>Appelée pour chaque navigation de la page principale (fil du moteur) : true = annulée.</summary>
    public Func<IFrame, IRequest, bool, bool>? BeforeBrowse;
    /// <summary>Faut-il bloquer cette ressource ? (adresse, type, adresse de la page) — fil du moteur.</summary>
    public Func<string, CoreWebView2WebResourceContext, string, bool>? ShouldBlock;
    /// <summary>Une ressource a été bloquée.</summary>
    public Action? Blocked;
    /// <summary>Le processus de la page s'est arrêté (plantage, manque de mémoire).</summary>
    public Action? Crashed;
    /// <summary>Onglet (identifiant chrome.tabs) : les règles réseau des extensions (declarativeNetRequest) s'appliquent à ses requêtes.</summary>
    public int? DnrTabId;
    /// <summary>Onglet privé : ses requêtes ne sont jamais montrées aux extensions (webRequest, webNavigation), comme Chrome sans « incognito ».</summary>
    public bool Private;

    protected override bool OnBeforeBrowse(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, bool userGesture, bool isRedirect)
    {
        // Les pages internes de Plume ne s'ouvrent jamais dans un cadre d'un site
        bool cancel;
        if (!frame.IsMain && ExtensionWar.IsSite(request.Url)) cancel = false; // PlumeResourceHandler sait qui demande : il sert ou refuse
        else if (!frame.IsMain)
            cancel = Uri.TryCreate(request.Url, UriKind.Absolute, out var sub) && sub.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase) &&
                     !ExtensionWar.IsWebAccessible(request.Url ?? "", out _); // sauf les pages web_accessible_resources d'une extension
        else
        {
            try { cancel = BeforeBrowse?.Invoke(frame, request, isRedirect) == true; }
            catch { cancel = false; }
        }
        // Extensions : webNavigation.onBeforeNavigate
        if (!cancel && !isRedirect && DnrTabId is int tab && !Private) ExtensionFrames.BeforeNavigate(tab, frame, request);
        return cancel;
    }

    protected override IResourceRequestHandler GetResourceRequestHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame,
        IRequest request, bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
        => new PlumeResourceHandler(this, requestInitiator);

    protected override void OnRenderProcessTerminated(IWebBrowser chromiumWebBrowser, IBrowser browser, CefTerminationStatus status, int errorCode, string errorMessage)
        => Crashed?.Invoke();

    // Identifiants demandés (site ou proxy) : les extensions qui écoutent webRequest.onAuthRequired répondent
    // (Proton VPN et les autres VPN donnent ainsi les identifiants de leur proxy). Sans elles, comportement habituel.
    protected override bool GetAuthCredentials(IWebBrowser chromiumWebBrowser, IBrowser browser, string originUrl, bool isProxy, string host,
        int port, string realm, string scheme, IAuthCallback callback)
    {
        if (ExtensionNet.GetAuthCredentials(DnrTabId, originUrl, isProxy, host, port, realm, scheme, callback)) return true;
        callback.Dispose();
        return false;
    }

    internal bool Block(string url, CoreWebView2WebResourceContext context, string pageUrl)
    {
        if (ShouldBlock != null) return ShouldBlock(url, context, pageUrl);
        if (!App.Settings.AdBlock || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!Private && DnrTabId != null && AdBlocker.Delegated) return false; // uBlock Origin voit déjà les requêtes de cet onglet
        var pageHost = Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) ? page.Host : null;
        if (AdBlocker.IsWhitelisted(pageHost)) return false;
        return AdBlocker.ShouldBlock(url, uri.Host, pageHost, context);
    }
}

public sealed class PlumeResourceHandler : ResourceRequestHandler
{
    readonly PlumeRequestHandler _owner;
    readonly string? _initiator;
    public PlumeResourceHandler(PlumeRequestHandler owner, string? initiator) { _owner = owner; _initiator = initiator; }

    // Pages d'extension : appels vers les sites sans blocage CORS (voir ExtensionCors)
    protected override IResourceHandler? GetResourceHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request)
    {
        // Fichier d'une extension dans la page d'un site ; jamais dans un onglet privé
        if (ExtensionWar.IsSite(request.Url)) { try { if (!_owner.Private) return ExtensionWar.Serve(request, _initiator); } catch { } return null; }
        try { if (_owner.DnrTabId != null && ExtensionWar.Refuse(request, _initiator) is { } none) return none; } catch { }
        // Cadre d'une extension servi par plume-ext:// : ses appels vers les sites de ses permissions, eux seuls, passent sans
        // blocage CORS. Tout autre appel (réseau local compris) suit les règles ordinaires du moteur.
        try
        {
            if (_owner.DnrTabId != null && !_owner.Private && request.ResourceType == ResourceType.Xhr && ExtensionWar.OwnerOfOrigin(_initiator) is { } from &&
                WebRequest.IsWeb(request.Url) && ExtensionPermissions.Of(from).Allows(request.Url, ExtensionNet.GrantedOf(from.Id)))
                return new ExtensionCors.Handler(from, onlyAllowed: true);
        }
        catch { }
        // Ressource redirigée par une extension (webRequest) vers data: ou vers un de ses fichiers : servie ici
        try { if (_owner.DnrTabId != null && WebRequest.Substitute(request) is { } sub) return sub; } catch { }
        try { if (ExtensionCors.Applies(browser, request)) return new ExtensionCors.Handler(ExtensionHost.OwnerOf(browser)); } catch { }
        return null;
    }

    // chrome.webRequest : évènements de la réponse (onBeforeRedirect, onHeadersReceived, onResponseStarted, onCompleted, onErrorOccurred)
    protected override void OnResourceRedirect(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, IResponse response, ref string newUrl)
    {
        try { if (_owner.DnrTabId is int tab && !_owner.Private && WebRequest.Active && browser != null) WebRequest.OnRedirect(browser, frame, request, response, newUrl, tab); } catch { }
    }

    protected override bool OnResourceResponse(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, IResponse response)
    {
        try { if (_owner.DnrTabId is int tab && !_owner.Private && WebRequest.Active && browser != null) WebRequest.OnResponse(browser, frame, request, response, tab); } catch { }
        return false;
    }

    // Fin de la requête : webRequest.onCompleted / onErrorOccurred (WebRequest.cs) ; erreur de proxy → proxy.onProxyError (ExtensionNet.cs)
    protected override void OnResourceLoadComplete(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, IResponse response, UrlRequestStatus status, long receivedContentLength)
    {
        try { if (_owner.DnrTabId is int tab && !_owner.Private && WebRequest.Active && browser != null) WebRequest.OnComplete(browser, frame, request, response, status, tab); } catch { }
        if (status == UrlRequestStatus.Failed) try { ExtensionNet.OnLoadFailed(response?.ErrorCode ?? CefErrorCode.Failed); } catch { }
    }

    /// <summary>chrome.webRequest (extensions MV2) : null = rien à attendre, sinon la décision arrivera par le rappel.</summary>
    CefReturnValue WebRequestOrContinue(IBrowser? browser, IFrame? frame, IRequest request, IRequestCallback callback)
    {
        if (_owner.DnrTabId is int tab && !_owner.Private && browser != null && WebRequest.Active)
            return WebRequest.OnBeforeResourceLoad(browser, frame, request, callback, tab, _owner.Blocked) ?? CefReturnValue.Continue;
        return CefReturnValue.Continue;
    }

    protected override CefReturnValue OnBeforeResourceLoad(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, IRequestCallback callback)
    {
        // Fichiers d'extension : ni bloqués, ni montrés aux extensions (chrome.webRequest ne voit pas chrome-extension://)
        if (ExtensionWar.IsSite(request.Url)) return CefReturnValue.Continue;
        try
        {
            if (App.Settings.GlobalPrivacyControl)
            {
                request.SetHeaderByName("Sec-GPC", "1", true);
                request.SetHeaderByName("DNT", "1", true);
            }
            // Extensions (chrome.declarativeNetRequest, uBlock Origin Lite…) : leurs règles passent avant le bloqueur de Plume,
            // y compris pour la page elle-même (blocage strict, autorisations « allowAllRequests »)
            if (_owner.DnrTabId is int dnrTab && DeclarativeNetRequest.Active && browser != null)
            {
                var verdict = DeclarativeNetRequest.OnRequest(browser, frame, request, dnrTab);
                if (verdict == 1)
                {
                    _owner.Blocked?.Invoke();
                    return CefReturnValue.Cancel;
                }
                if (verdict == 2) return CefReturnValue.Continue; // redirigée : la nouvelle adresse repasse par ici
            }
            var context = Engine.Context(request.ResourceType);
            // La page demandée elle-même n'est jamais bloquée par Plume, seulement ce qu'elle charge
            if (context == CoreWebView2WebResourceContext.Document && frame?.IsMain == true) return WebRequestOrContinue(browser, frame, request, callback);
            var pageUrl = browser?.MainFrame?.Url ?? "";
            if (_owner.Block(request.Url, context, pageUrl))
            {
                _owner.Blocked?.Invoke();
                return CefReturnValue.Cancel;
            }
            // Extensions à webRequest bloquant (uBlock Origin…) : après le bloqueur de Plume
            return WebRequestOrContinue(browser, frame, request, callback);
        }
        catch { }
        return CefReturnValue.Continue;
    }
}

/// <summary>Fenêtres demandées par une page : toujours ouvertes dans un onglet de Plume (jamais de fenêtre à part).</summary>
public sealed class PlumeLifeSpanHandler : LifeSpanHandler
{
    /// <summary>(adresse, à l'arrière-plan, demandée par un clic) — fil du moteur.</summary>
    public Action<string, bool, bool>? Popup;

    protected override bool OnBeforePopup(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, string targetUrl,
        string targetFrameName, WindowOpenDisposition targetDisposition, bool userGesture, IPopupFeatures popupFeatures,
        IWindowInfo windowInfo, IBrowserSettings browserSettings, ref bool noJavascriptAccess, out IWebBrowser? newBrowser)
    {
        newBrowser = null;
        if (!string.IsNullOrEmpty(targetUrl))
            Popup?.Invoke(targetUrl, targetDisposition == WindowOpenDisposition.NewBackgroundTab, userGesture);
        return true;
    }
}

/// <summary>
/// Navigateur de Plume. CefSharp donne avec chaque message d'une page (CefSharp.PostMessage) un cadre qu'il détruit aussitôt,
/// alors que l'évènement JavascriptMessageReceived arrive plus tard, sur un autre fil : le cadre n'était presque jamais
/// lisible. Un message d'une iframe d'extension passait pour un message de la page, et la réponse partait à la page : la liste
/// de Proton Pass n'apprenait jamais son port et ne s'ouvrait pas. Ici, le cadre est repris tout de suite.
/// </summary>
public sealed class PlumeBrowser : ChromiumWebBrowser, CefSharp.Internals.IWebBrowserInternal
{
    /// <summary>(cadre qui parle, message, adresse de ce cadre au moment de l'envoi) — hors du fil du moteur et de celui de l'interface.</summary>
    public event Action<IFrame?, object?, (string Url, bool IsMain)>? Message;

    public PlumeBrowser() => PageFocus.Attach(this);
    public PlumeBrowser(string address) : base(address) => PageFocus.Attach(this);

    void CefSharp.Internals.IWebBrowserInternal.SetJavascriptMessageReceived(JavascriptMessageReceivedEventArgs args)
    {
        IFrame? frame;
        (string Url, bool IsMain) from;
        try
        {
            frame = args.Browser.GetFrameByIdentifier(args.Frame.Identifier);
            if (frame == null && !args.Frame.IsMain) return; // iframe déjà fermée : jamais confondue avec la page
            // Lue ici : quelques millisecondes plus tard, la page a pu changer, et l'ancienne passer pour la nouvelle
            from = (ExtensionWar.ToPage(args.Frame.Url ?? ""), args.Frame.IsMain);
            if (from.Url.Length == 0) from = ExtensionHost.FrameUrlOf(this, frame);
        }
        catch { return; }
        var message = args.Message;
        // Un par un, dans l'ordre d'envoi : Proton Pass envoie « remplir » puis « fermer la liste », et refuse de remplir une
        // liste déjà fermée. Avec une tâche par message, le second passait parfois devant.
        lock (_order) _last = _last.ContinueWith(_ => { try { Message?.Invoke(frame, message, from); } catch { } }, TaskScheduler.Default);
    }
    readonly object _order = new();
    Task _last = Task.CompletedTask;
}

/// <summary>
/// Garde le moteur au courant qu'une page a le clavier. Quand une page est remplacée par celle d'un autre site, le moteur
/// change de processus et oublie le focus, alors que pour Windows rien n'a changé : personne ne le lui redonne. On tape encore,
/// mais la page se croit inactive : pas de barre clignotante, champ jamais entouré, listes de suggestions muettes.
/// </summary>
public static class PageFocus
{
    /// <summary>Banc de test : comportement d'avant, pour comparer.</summary>
    internal static bool Off;

    public static void Attach(ChromiumWebBrowser b)
    {
        b.PreviewMouseDown += (_, _) => { Touchpad.Clicked(); Again(b); };
        b.FrameLoadStart += (_, e) => { if (e.Frame.IsMain) Engine.OnUi(() => Again(b)); };
        b.LoadingStateChanged += (_, e) => { if (!e.IsLoading) Engine.OnUi(() => Again(b)); };
    }

    /// <summary>Seulement si la page a vraiment le clavier : la barre d'adresse et les panneaux gardent le leur.</summary>
    static void Again(ChromiumWebBrowser b)
    {
        if (Off || b.IsDisposed || !b.IsBrowserInitialized || !b.IsKeyboardFocused) return;
        try { b.GetBrowserHost()?.SetFocus(true); } catch { }
    }
}

/// <summary>Plein écran, icône du site et lien survolé.</summary>
public sealed class PlumeDisplayHandler : DisplayHandler
{
    public Action<bool>? Fullscreen;
    public Action<IList<string>>? Favicons;
    public Action<string>? Status;
    /// <summary>Taille voulue par le contenu (fenêtres d'extension, voir ExtensionHost.OpenAction).</summary>
    public Action<CefSharp.Structs.Size>? AutoResized;

    protected override bool OnAutoResize(IWebBrowser chromiumWebBrowser, IBrowser browser, CefSharp.Structs.Size newSize)
    {
        if (AutoResized == null) return false;
        Engine.OnUi(() => AutoResized?.Invoke(newSize));
        return true;
    }

    protected override void OnFullscreenModeChange(IWebBrowser chromiumWebBrowser, IBrowser browser, bool fullscreen)
        => Engine.OnUi(() => Fullscreen?.Invoke(fullscreen));

    protected override void OnFaviconUrlChange(IWebBrowser chromiumWebBrowser, IBrowser browser, IList<string> urls)
    {
        var list = urls.ToList();
        Engine.OnUi(() => Favicons?.Invoke(list));
    }

    protected override void OnStatusMessage(IWebBrowser chromiumWebBrowser, StatusMessageEventArgs statusMessageArgs)
    {
        var text = statusMessageArgs.Value ?? "";
        Engine.OnUi(() => Status?.Invoke(text));
    }
}

/// <summary>Téléchargements : relayés au gestionnaire de Plume (dossier, nom unique, pause, reprise, annulation).</summary>
public sealed class PlumeDownloadHandler : DownloadHandler
{
    /// <summary>Avant le téléchargement : renvoie le chemin choisi, ou null pour l'annuler (fil de l'interface).</summary>
    public Func<int, string, string, long, string?>? Starting;
    /// <summary>Avancement (identifiant, reçu, total, vitesse, terminé, annulé/échoué, chemin, rappel) — fil du moteur.</summary>
    public Action<int, long, long, long, bool, bool, string, IDownloadItemCallback>? Updated;

    protected override bool CanDownload(IWebBrowser chromiumWebBrowser, IBrowser browser, string url, string requestMethod) => true;

    // Téléchargements silencieux de Plume (paquets d'extensions) : par le réseau de Chromium, sans fenêtre ni liste
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Path, TaskCompletionSource<string> Done)> Silent = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> SilentIds = new();

    /// <summary>Télécharge un fichier avec le moteur (mêmes réseau, proxy et cookies que les pages) vers un fichier temporaire.</summary>
    public static async Task<string> DownloadAsync(IBrowserHost host, string url, TimeSpan timeout)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "plume-dl-" + Guid.NewGuid().ToString("N")[..10]);
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Silent[url] = (path, done);
        try
        {
            host.StartDownload(url);
            var finished = await Task.WhenAny(done.Task, Task.Delay(timeout));
            if (finished != done.Task) throw new TimeoutException("Le téléchargement a pris trop de temps.");
            return await done.Task;
        }
        finally { Silent.TryRemove(url, out _); }
    }

    protected override bool OnBeforeDownload(IWebBrowser chromiumWebBrowser, IBrowser browser, CefSharp.DownloadItem item, IBeforeDownloadCallback callback)
    {
        if (callback.IsDisposed) return false;
        int id = item.Id;
        string url = item.OriginalUrl ?? item.Url ?? "";
        if (Silent.TryGetValue(url, out var silent))
        {
            SilentIds[id] = url;
            using (callback) callback.Continue(silent.Path, showDialog: false);
            return true;
        }
        string name = item.SuggestedFileName ?? "telechargement";
        long total = item.TotalBytes;
        var app = Application.Current;
        if (app == null) return false;
        // Le choix du dossier se fait sur le fil de l'interface (boîte « Enregistrer sous ») sans bloquer le moteur ;
        // sans réponse (annulé), le téléchargement n'a simplement pas lieu
        app.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var path = Starting?.Invoke(id, url, name, total);
                if (path != null && !callback.IsDisposed) callback.Continue(path, showDialog: false);
            }
            catch { }
            finally { callback.Dispose(); }
        });
        return true;
    }

    protected override void OnDownloadUpdated(IWebBrowser chromiumWebBrowser, IBrowser browser, CefSharp.DownloadItem item, IDownloadItemCallback callback)
    {
        if (SilentIds.TryGetValue(item.Id, out var silentUrl))
        {
            if (!Silent.TryGetValue(silentUrl, out var s)) { SilentIds.TryRemove(item.Id, out _); return; }
            if (item.IsComplete) { SilentIds.TryRemove(item.Id, out _); s.Done.TrySetResult(item.FullPath ?? s.Path); }
            else if (item.IsCancelled || item.IsInterrupted) { SilentIds.TryRemove(item.Id, out _); s.Done.TrySetException(new InvalidOperationException("Le téléchargement a échoué.")); }
            return;
        }
        Updated?.Invoke(item.Id, item.ReceivedBytes, item.TotalBytes, item.CurrentSpeed, item.IsComplete,
            item.IsCancelled || item.IsInterrupted, item.FullPath ?? "", callback);
    }
}
