using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Fait tourner les extensions Chrome / Opera dans Plume, au-delà de leurs scripts de page :
///  • leur partie d'arrière-plan (service worker MV3 ou page MV2) dans une page cachée ;
///  • leur fenêtre d'action (popup) sous le bouton Extensions de la barre d'outils, et leur page d'options ;
///  • les échanges entre ces parties (runtime.sendMessage, ports, tabs.sendMessage) ;
///  • le stockage chrome.storage (fichier par extension), les onglets (tabs.*), scripting.executeScript,
///    les badges, les notifications, les alarmes.
/// Le filtrage du réseau (webRequest bloquant, declarativeNetRequest) est rendu par Plume sur le réseau du moteur
/// (WebRequest.cs, DeclarativeNetRequest.cs).
///
/// Le pont : chaque partie appelle CefSharp.PostMessage avec un jeton tiré au hasard à chaque lancement (une page
/// web ne peut donc pas se faire passer pour une extension), et reçoit les réponses par une fonction au nom secret.
/// </summary>
public static partial class ExtensionHost
{
    public static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    /// <summary>Nom (secret aussi, mais distinct du jeton) de la fonction qui reçoit les réponses dans les pages.</summary>
    public static readonly string DispatchName = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    static MainWindow? _main;
    static Grid? _layer;
    static readonly Dictionary<string, ChromiumWebBrowser> Backgrounds = new();
    /// <summary>Navigateurs ouverts par Plume pour une extension (identifiant CEF → extension, contexte).</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (ChromeExtension Ext, string Ctx)> PageBrowsers = new();

    /// <summary>
    /// Page HTML d'une extension demandée par un de ses navigateurs : servie avec l'API chrome.* insérée en tout premier,
    /// avant le moindre script de l'extension (fil réseau du moteur).
    /// </summary>
    public static IResourceHandler? PageHandler(IBrowser? browser, string url, IFrame? frame = null)
    {
        if (browser == null) return null;
        // Page d'une extension ouverte dans un onglet (lecteur PDF d'Acrobat, options…) : voir TabPageFile (Engine)
        if (!PageBrowsers.TryGetValue(browser.Identifier, out var owner)) return null;
        var baseUrl = BaseUrl(owner.Ext);
        var rootUrl = $"https://{BrowserTab.StartHost}/";
        string rel;
        bool fromRoot = false;
        if (url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase)) rel = url[baseUrl.Length..];
        // Chemin absolu (« /assets/x.svg », webpack publicPath "/") : dans Chrome, la racine est celle de l'extension
        // (chrome-extension://id/). Ici il viserait https://plume.local/ : on le sert depuis le dossier de l'extension.
        else if (url.StartsWith(rootUrl, StringComparison.OrdinalIgnoreCase) && !url[rootUrl.Length..].StartsWith("ext/", StringComparison.OrdinalIgnoreCase))
        {
            rel = url[rootUrl.Length..];
            fromRoot = true;
        }
        else if (EscapedRelative(url) is { } esc) { rel = esc; fromRoot = true; }
        else return null;
        int q = rel.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) rel = rel[..q];
        rel = Uri.UnescapeDataString(rel);
        // Arrière-plan généré rechargé (location.reload, plantage) : il a pris l'adresse /_generated_background_page.html
        // (voir ExtensionApi) ; on lui resert sa page, avec son API
        if (fromRoot && owner.Ctx == "bg" && rel.Equals("_generated_background_page.html", StringComparison.OrdinalIgnoreCase) && owner.Ext.Background?.Page == null)
        {
            rel = "__plume_background.html";
            fromRoot = false;
        }
        bool isHtml = rel.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
        // WebAssembly : toujours avec son vrai type (sinon WebAssembly.instantiateStreaming refuse le fichier)
        bool isWasm = rel.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase);
        if (rel.Length == 0 || (isHtml && fromRoot && !RootPath(owner.Ext)) || (!isHtml && !isWasm && !fromRoot)) return null;
        var full = Path.GetFullPath(Path.Combine(owner.Ext.Folder, rel));
        if (!full.StartsWith(Path.GetFullPath(owner.Ext.Folder), StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        if (!isHtml) return FileResponse(full);
        var html = File.ReadAllText(full);
        var api = Regex.Replace(ApiScript(owner.Ext, owner.Ctx), "</(script)", "<\\/$1", RegexOptions.IgnoreCase);
        var inject = "<meta charset=\"utf-8\">" + (owner.Ctx == "bg" ? "" : BaseTag(owner.Ext)) + "<script>" + api + "</script>";
        // Après le <!doctype> (sinon la page passerait en mode « quirks » et sa mise en page changerait)
        html = html.TrimStart('\uFEFF');
        var doctype = Regex.Match(html, @"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase);
        var page = doctype.Success ? html[..doctype.Length] + inject + html[doctype.Length..] : inject + html;
        var handler = new ResourceHandler("text/html", new MemoryStream(Encoding.UTF8.GetBytes(page)), true, "utf-8");
        // Chrome ne bloque pas le contenu mixte dans une page chrome-extension:// (police « http://fonts.googleapis.com » de
        // Google Traduction…). Ici la page est en https : dans les pages visibles (popup, options…), ses ressources http passent
        // en https au lieu d'être bloquées. Jamais dans l'arrière-plan ni le document hors écran (ws://localhost de PreMiD…).
        if (owner.Ctx is not ("bg" or "offscreen")) handler.Headers["Content-Security-Policy"] = "upgrade-insecure-requests";
        return handler;
    }

    /// <summary>
    /// Page HTML d'une extension ouverte dans un onglet (options, onboarding, tableau de bord) et ses cadres de la même
    /// extension : servie avec son chrome.* en tête, comme PageHandler. Le script de page (Page.addScriptToEvaluateOnNewDocument)
    /// arrive parfois trop tard (« scripts de page pas encore enregistrés ») et ne va jamais dans les cadres : la page
    /// d'options restait sans chrome.runtime (Proton Pass, Privacy Badger, Vimium, Tampermonkey ; cadres du tableau de bord
    /// de uBlock Origin). Si le script de page est quand même passé, il a la main (__plumeExtP) et celui-ci ne fait rien.
    /// </summary>
    public static IResourceHandler? TabPageHtml(IFrame? frame, IRequest request)
    {
        var url = request.Url ?? "";
        var prefix = $"https://{BrowserTab.StartHost}/ext/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            // Page d'une extension « RootPath » rechargée ou ouverte à son adresse racine (Tampermonkey : ask.html?url=…)
            if (request.ResourceType != ResourceType.MainFrame || !url.StartsWith($"https://{BrowserTab.StartHost}/", StringComparison.OrdinalIgnoreCase)) return null;
            var owners = ChromeExtensions.Installed.Where(e => e.Enabled && RootPath(e) && FromRoot(e, url) != url).ToList();
            var relRoot = url[$"https://{BrowserTab.StartHost}/".Length..].Split('?', '#')[0];
            if (owners.Count != 1 || File.Exists(Path.Combine(StartPage.Folder, Uri.UnescapeDataString(relRoot)))) return null;
            url = FromRoot(owners[0], url);
        }
        var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Enabled && url.StartsWith(BaseUrl(e), StringComparison.OrdinalIgnoreCase));
        if (ext == null) return null;
        if (request.ResourceType == ResourceType.SubFrame)
        {
            // Cadre : seulement dans une page de la même extension (sinon : web_accessible_resources, voir ExtensionWar)
            string parent = "";
            try { using var p = frame?.Parent; if (p is { IsValid: true }) parent = p.Url ?? ""; } catch { }
            if (parent.Length == 0) parent = request.ReferrerUrl ?? "";
            if (!parent.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase)) return null;
        }
        else if (request.ResourceType != ResourceType.MainFrame) return null;
        var rel = url[BaseUrl(ext).Length..];
        int q = rel.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) rel = rel[..q];
        rel = Uri.UnescapeDataString(rel);
        if (!rel.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetFullPath(ext.Folder);
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        var html = File.ReadAllText(full).TrimStart('\uFEFF');
        var api = Regex.Replace(ApiScript(ext, "page"), "</(script)", "<\\/$1", RegexOptions.IgnoreCase);
        var inject = "<meta charset=\"utf-8\">" + BaseTag(ext) + "<script>if(!window.__plumeExtP){try{Object.defineProperty(window,'__plumeExtP',{value:1});}catch(e){}window.__plumeExt=1;" + api + "}" + RootPathJs(ext) + "</script>";
        var doctype = Regex.Match(html, @"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase);
        var page = doctype.Success ? html[..doctype.Length] + inject + html[doctype.Length..] : inject + html;
        return ResourceHandler.FromByteArray(Encoding.UTF8.GetBytes(page), "text/html");
    }

    /// <summary>
    /// Page d'une extension ouverte dans un onglet (runtime.getURL → onboarding.html, options) : un fichier demandé depuis la
    /// racine (« /chunk.js », webpack publicPath "/") vise, comme dans Chrome, la racine de l'extension. On le sert depuis son
    /// dossier d'après l'adresse du cadre (ou de la page qui le demande). Les pages HTML restent servies normalement.
    /// </summary>
    public static IResourceHandler? TabPageFile(IFrame? frame, IRequest request)
    {
        var rootUrl = $"https://{BrowserTab.StartHost}/";
        var url = request.Url ?? "";
        var escaped = EscapedRelative(url);
        if (escaped == null && (!url.StartsWith(rootUrl, StringComparison.OrdinalIgnoreCase) || url[rootUrl.Length..].StartsWith("ext/", StringComparison.OrdinalIgnoreCase))) return null;
        string from = "";
        try { if (frame is { IsValid: true }) from = frame.Url ?? ""; } catch { }
        if (!from.StartsWith(rootUrl + "ext/", StringComparison.OrdinalIgnoreCase)) from = request.ReferrerUrl ?? "";
        var owner = ChromeExtensions.Installed.FirstOrDefault(e => e.Enabled && from.StartsWith(BaseUrl(e), StringComparison.OrdinalIgnoreCase));
        // Page d'une extension « RootPath » (adresse racine) : la seule de ces extensions qui a le fichier
        if (owner == null && from.StartsWith(rootUrl, StringComparison.OrdinalIgnoreCase))
        {
            var cands = ChromeExtensions.Installed.Where(e => e.Enabled && RootPath(e) && FromRoot(e, from) != from && FromRoot(e, url) != url).ToList();
            if (cands.Count == 1) owner = cands[0];
        }
        if (owner == null) return null;
        var rel = escaped ?? url[rootUrl.Length..];
        int q = rel.IndexOfAny(new[] { '?', '#' });
        if (q >= 0) rel = rel[..q];
        rel = Uri.UnescapeDataString(rel);
        if (rel.Length == 0 || rel.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)) return null;
        var full = Path.GetFullPath(Path.Combine(owner.Folder, rel));
        if (!full.StartsWith(Path.GetFullPath(owner.Folder), StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        return FileResponse(full);
    }

    /// <summary>Fichier de l'extension. Un fichier vide est servi vide (FromByteArray refuse 0 octet : « Unable to load byte[]
    /// with length 0 », et la requête finissait en erreur, ex. fichiers vides de uBlock Origin).</summary>
    static IResourceHandler FileResponse(string full)
    {
        var data = File.ReadAllBytes(full);
        return data.Length > 0 ? ResourceHandler.FromByteArray(data, MimeOf(full)) : ResourceHandler.FromStream(new MemoryStream(), MimeOf(full), true);
    }

    /// <summary>
    /// « ../../../dist/x.js » depuis browser/js/ (Acrobat) : dans Chrome, « .. » s'arrête à la racine de l'extension.
    /// Ici l'adresse sort du dossier de l'extension (/ext/dist/x.js) : chemin relatif à la racine de l'extension, si le
    /// premier segment n'est pas le dossier d'une extension installée.
    /// </summary>
    static string? EscapedRelative(string url)
    {
        var extRoot = $"https://{BrowserTab.StartHost}/ext/";
        if (!url.StartsWith(extRoot, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = url[extRoot.Length..];
        int slash = rest.IndexOf('/');
        if (slash <= 0) return null;
        var seg = Uri.UnescapeDataString(rest[..slash]);
        if (ChromeExtensions.Installed.Any(e => string.Equals(Path.GetFileName(e.Folder), seg, StringComparison.OrdinalIgnoreCase))) return null;
        return rest;
    }

    /// <summary>Type d'un fichier de l'extension servi par PageHandler.</summary>
    static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".js" or ".mjs" => "text/javascript",
        ".css" => "text/css",
        ".json" => "application/json",
        ".wasm" => "application/wasm",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".csv" => "text/csv",
        ".txt" => "text/plain",
        _ => "application/octet-stream",
    };

    static readonly Dictionary<ChromiumWebBrowser, string> PageOwners = new(); // popups et pages d'options ouvertes hors onglet
    static readonly Dictionary<string, Dictionary<string, string>> ActionState = new();

    /// <summary>Un endroit où envoyer une réponse : une page (et si possible le cadre qui a parlé).</summary>
    sealed record Endpoint(ChromiumWebBrowser Browser, IFrame? Frame, string Ext, string Ctx, BrowserTab? Tab, int Context = 0)
    {
        /// <summary>Adresse réelle du cadre qui parle (expéditeur des messages : sender.url).</summary>
        public string? Url { get; init; }
        public void Send(object payload)
        {
            var json = JsonSerializer.Serialize(payload);
            var script = $"window.__pxd_{DispatchName}&&window.__pxd_{DispatchName}({JsonSerializer.Serialize(json)})";
            // Arrière-plan en cours de réveil : le message attend qu'il soit chargé (ExtensionHost.Sleep)
            if (Hold(this, json, script)) return;
            // Script de contenu dans son monde isolé : on lui répond dans ce monde-là, jamais dans la page
            if (Context != 0 && Tab != null)
            {
                _ = Tab.EvaluateInContextAsync(Context, script).ContinueWith(t => { try { t.Result?.Dispose(); } catch { } });
                return;
            }
            try
            {
                if (Frame is { IsValid: true }) { Frame.ExecuteJavaScriptAsync(script); return; }
            }
            catch { /* cadre fermé : on répond à la page */ }
            Engine.Run(Browser, script);
        }
        public bool Same(Endpoint o) => o.Browser == Browser && o.Context == Context;
    }

    sealed class PendingReply
    {
        public required Endpoint Asker;
        public required long Callback;
        public required Endpoint[] Targets;
        public int Remaining;
        public int NoListener;
        public bool Done;
        /// <summary>Destinataires (indices dans Targets) déjà comptés : réponse, « rien », ou disparus.</summary>
        public readonly HashSet<int> Counted = new();
    }

    const string NoConnection = "Could not establish connection. Receiving end does not exist.";
    const string AsyncClosed = "A listener indicated an asynchronous response by returning true, but the message channel closed before a response was received";
    /// <summary>Ports dont l'autre côté n'a pas encore accepté : destinataires suivants à essayer (Chrome ouvre le port chez qui écoute).</summary>
    static readonly Dictionary<string, Queue<Endpoint>> PortCandidates = new();
    /// <summary>Ports ouverts par une page web (externally_connectable) : identifiant interne → identifiant choisi par la page.</summary>
    static readonly Dictionary<string, string> ExternalPortIds = new();

    /// <summary>Identifiant de port tel que le connaît ce destinataire (une page web garde le sien).</summary>
    static string PortIdFor(Endpoint e, string key) => e.Ctx == "external" && ExternalPortIds.TryGetValue(key, out var local) ? local : key;

    static void ClosePort(string key, Endpoint? to, string? error = null)
    {
        PortCandidates.Remove(key);
        var id = to != null ? PortIdFor(to, key) : key;
        ExternalPortIds.Remove(key);
        if (to == null) return;
        if (error != null) to.Send(new { k = "port.close", ext = to.Ext, port = id, error });
        else to.Send(new { k = "port.close", ext = to.Ext, port = id });
    }

    static readonly Dictionary<string, PendingReply> Replies = new();
    static readonly Dictionary<string, (Endpoint A, Endpoint? B)> Ports = new();
    static long _seq;

    // ───────── Démarrage ─────────

    public static void Start(MainWindow main, Grid layer)
    {
        _main = main;
        _layer = layer;
        ChromeExtensions.Changed += () => Engine.OnUi(RestartBackgrounds);
        // Règles réseau (declarativeNetRequest) : chargées avant que les arrière-plans ne démarrent
        DeclarativeNetRequest.Start();
        // Réglages des extensions (proxy, WebRTC…) réappliqués au moteur, avant que les arrière-plans ne démarrent
        ExtensionNet.Start();
        RestartBackgrounds();
    }

    /// <summary>Recrée les pages d'arrière-plan des extensions actives (après installation, activation…).</summary>
    static void RestartBackgrounds()
    {
        if (_layer == null) return;
        var wanted = ChromeExtensions.Installed.Where(e => e.Enabled && e.Background != null).ToDictionary(e => e.Id);
        foreach (var (id, b) in Backgrounds.ToList())
        {
            if (wanted.ContainsKey(id)) continue;
            _layer.Children.Remove(b);
            try { b.Dispose(); } catch { }
            Backgrounds.Remove(id);
            Waking.TryRemove(b, out _);
            ExtensionFrames.Unregister(id);
            ExtensionMenus.Forget(id);
        }
        // Endormies puis coupées, retirées ou mises à jour : plus rien à réveiller (mise à jour : démarrage normal)
        foreach (var (id, s) in Asleep.ToList())
        {
            if (Backgrounds.ContainsKey(id)) continue;
            if (!wanted.TryGetValue(id, out var w)) { Asleep.TryRemove(id, out _); ExtensionMenus.Forget(id); }
            else if (w.Version != s.Version) Asleep.TryRemove(id, out _);
        }
        foreach (var ext in wanted.Values)
        {
            if (Backgrounds.ContainsKey(ext.Id) || Asleep.ContainsKey(ext.Id)) continue;
            StartBackground(ext, false);
        }
        EnsureSleepTimer();
    }

    /// <summary>Crée la page d'arrière-plan. Réveil (resume) : ni onInstalled ni onStartup, les messages en attente à la place.</summary>
    static ChromiumWebBrowser? StartBackground(ChromeExtension ext, bool resume)
    {
            try
            {
                var url = PrepareBackground(ext);
                if (!resume || url == null) ChromeExtensions.Log($"Arrière-plan {ext.Id} ({ext.Name}) : {url ?? "aucun"}");
                if (url == null || _layer == null) return null;
                var b = CreateExtensionBrowser(ext, "bg", url);
                b.Width = b.Height = 4;
                b.IsHitTestVisible = false;
                b.BrowserSettings = new BrowserSettings { WindowlessFrameRate = 1 };
                var id = ext.Id;
                b.JavascriptMessageReceived += (_, e) => Receive(b, e.Frame, e.Message, null, id);
                // Arrière-plan (re)chargé : ses écouteurs webRequest (onAuthRequired compris) sont à réinscrire
                b.FrameLoadStart += (_, e) => { if (e.Frame.IsMain) { WebRequest.Drop(b); ExtensionNet.BackgroundReset(id); } };
                b.FrameLoadEnd += (_, e) =>
                {
                    if (!e.Frame.IsMain) return;
                    // onInstalled (installation, mise à jour) ou onStartup, puis les alarmes en retard (voir ExtensionHost.More)
                    Engine.OnUi(() => { if (Waking.ContainsKey(b)) Ready(ext, b); else FireStartupEvents(ext, b); });
                };
                if (resume) Waking[b] = new List<string>();
                Touch(id);
                Backgrounds[id] = b;
                _layer.Children.Add(b);
                if (!resume) ExtensionFrames.Register(ext, b);
                return b;
            }
            catch (Exception ex) { ChromeExtensions.Log($"Arrière-plan {ext.Id} en échec : {ex.Message}"); return null; }
    }

    /// <summary>Extensions rechargées par runtime.reload : leur nouvel arrière-plan reçoit onInstalled « update », comme Chrome.</summary>
    static readonly HashSet<string> Reloaded = new();

    /// <summary>
    /// chrome.runtime.reload, comme Chrome : l'arrière-plan est détruit puis recréé (écouteurs webRequest, ports, menus et
    /// réglages de l'ancien effacés ; ses ports avec les scripts de contenu fermés, qui le voient par onDisconnect), la
    /// popup et le document hors écran sont fermés, les pages de l'extension ouvertes en onglet sont rechargées.
    /// Fait après la réponse, hors de l'appel de la page qui le demande (elle-même détruite).
    /// </summary>
    static void ReloadExtension(ChromeExtension ext)
    {
        var id = ext.Id;
        var app = System.Windows.Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            ChromeExtensions.Log($"[{id}] runtime.reload : arrière-plan recréé");
            Asleep.TryRemove(id, out _);
            if (Backgrounds.Remove(id, out var old))
            {
                Waking.TryRemove(old, out _);
                WebRequest.Drop(old);
                ExtensionNet.BackgroundReset(id);
                StopCapturesOf(old);
                BrowserGone(old);
                ExtensionFrames.Unregister(id);
                ExtensionMenus.Forget(id);
                _layer?.Children.Remove(old);
                try { old.Dispose(); } catch { }
            }
            CloseOffscreen(id);
            if (_popup?.Child is Border { Child: ChromiumWebBrowser pv } && PageOwners.TryGetValue(pv, out var owner) && owner == id) _popup.IsOpen = false;
            Reloaded.Add(id);
            RestartBackgrounds();
            // Après le nouvel arrière-plan : les pages rechargées lui parlent tout de suite
            var baseUrl = BaseUrl(ext);
            foreach (var t in _main?.ExtTabs() ?? Enumerable.Empty<BrowserTab>())
                if (t.Browser != null && (t.Url ?? "").StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase)) { try { t.Browser.Reload(); } catch { } }
        });
    }

    /// <summary>Évènement envoyé aux pages ouvertes d'une extension (arrière-plan, popup, hors écran) ; false si aucune (fil de l'interface).</summary>
    public static bool Emit(string extId, string name, object[] args, bool backgroundOnly = false)
    {
        var any = false;
        foreach (var page in ExtensionPages(extId, name).ToList())
        {
            if (backgroundOnly && page.Ctx != "bg") continue;
            page.Send(new { k = "event", ext = extId, name, args });
            any = true;
        }
        return any;
    }

    static void Fire(string ext, string name, object[] args, ChromiumWebBrowser target, bool really = true)
    {
        if (!really) return;
        new Endpoint(target, null, ext, "bg", null).Send(new { k = "event", ext, name, args });
    }

    // ───────── Fichiers servis aux pages de l'extension ─────────

    static string BaseUrl(ChromeExtension ext) => $"https://{BrowserTab.StartHost}/ext/{Uri.EscapeDataString(Path.GetFileName(ext.Folder))}/";

    /// <summary>
    /// API chrome.* d'une page de l'extension (arrière-plan, popup), injectée par le moteur avant tout chargement :
    /// jamais écrite dans un fichier, pour que le jeton reste secret.
    /// </summary>
    public static string ApiScript(ChromeExtension ext, string ctx)
    {
        var opt = ctx == "bg" && ext.Background?.ServiceWorker is { } sw ? "{sw:" + J(sw.TrimStart('/')) + (Asleep.ContainsKey(ext.Id) ? ",wake:1" : "") + "}" : "null";
        var guard = ctx == "bg" ? "location.href.indexOf(" + J($"https://{BrowserTab.StartHost}/_generated_background_page.html") + ")!==0&&"
                  : RootPath(ext) ? "location.origin!==" + J($"https://{BrowserTab.StartHost}") + "&&" : "";
        // Page d'une extension « RootPath » : elle prend son adresse à la racine (voir RootPath)
        var rootPath = ctx != "bg" ? RootPathJs(ext) : "";
        return "(function(){if(" + guard + "location.href.indexOf(" + J(BaseUrl(ext)) + ")!==0)return;" + ExtensionApi.For() +
               "var c=__plx.api(" + J(ext.Id) + "," + J(ctx) + "," + J(BaseUrl(ext)) + "," + JsonSerializer.Serialize(ext.Messages) + "," + ext.ManifestJson + "," + opt + ");" +
               "try{Object.defineProperty(window,'chrome',{value:c,configurable:true,writable:true});}catch(e){window.chrome=c;}window.browser=c;" + rootPath +
               // Banc de test : l'API installée par Plume reste lisible même si l'extension masque ensuite ses globales
               // (Proton Pass remplace chrome et browser par un Proxy muet, comme dans Chrome)
               (App.SelfTestMode ? "try{Object.defineProperty(window,'__plumeSelfTestApi',{value:c});}catch(e){}" : "") +
               // Pile d'appels des erreurs dans le journal de Plume (ext-install.log)
               "var w=console.warn.bind(console);addEventListener('error',function(e){try{w('PLX-STACK '+((e.error&&e.error.stack)||e.message));}catch(_){}});" +
               "addEventListener('unhandledrejection',function(e){try{w('PLX-STACK '+((e.reason&&e.reason.stack)||e.reason));}catch(_){}});})();";
    }

    /// <summary>
    /// Extensions qui reconnaissent leurs pages à location.pathname (« /action.html », « /options.html »), comme à la racine
    /// de chrome-extension://id/ : Tampermonkey n'affichait rien (son code teste pathname.indexOf("/action") === 0). Leurs pages
    /// prennent l'adresse https://plume.local/&lt;page&gt; (history.replaceState, avec un &lt;base&gt; vers le dossier de l'extension) ;
    /// cette adresse est ramenée à celle de l'extension pour les droits et sender.url (voir FromRoot).
    /// </summary>
    static readonly HashSet<string> RootPathIds = new() { "dhdgffkkebhmkfjojejmpbldmpobfkfo", "gcalenpjmijncebpfijmoaglllgpjagf" };
    internal static bool RootPath(ChromeExtension ext) => RootPathIds.Contains(ext.Id) || ext.Name.StartsWith("Tampermonkey", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adresse racine d'une page d'extension « RootPath » (https://plume.local/options.html) → adresse réelle de l'extension.</summary>
    static string FromRoot(ChromeExtension ext, string url)
    {
        var root = $"https://{BrowserTab.StartHost}/";
        if (!RootPath(ext) || !url.StartsWith(root, StringComparison.OrdinalIgnoreCase) || url[root.Length..].StartsWith("ext/", StringComparison.OrdinalIgnoreCase)) return url;
        var rel = url[root.Length..];
        int q = rel.IndexOfAny(new[] { '?', '#' });
        var path = Uri.UnescapeDataString(q >= 0 ? rel[..q] : rel);
        return path.Length > 0 && File.Exists(Path.Combine(ext.Folder, path)) ? BaseUrl(ext) + rel : url;
    }

    /// <summary>
    /// sender.url d'une page d'extension « RootPath », comme Chrome : chrome-extension://id/page.html, sans origin. Tampermonkey
    /// ne reconnaît ses propres pages (popup, options) qu'à ce préfixe codé en dur et refuse sinon loadTree & co.
    /// </summary>
    static string ChromeUrl(ChromeExtension ext, string url) =>
        url.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase) ? "chrome-extension://" + ext.Id + "/" + url[BaseUrl(ext).Length..] : url;

    /// <summary>Script qui met une page d'extension « RootPath » à son adresse racine (rien pour les autres).</summary>
    static string RootPathJs(ChromeExtension ext) => RootPath(ext)
        ? "try{var B=" + J(BaseUrl(ext)) + ";if(location.href.indexOf(B)===0)history.replaceState(history.state,'','/'+location.href.slice(B.length));}catch(e){}" : "";

    /// <summary>En-tête injecté dans le HTML d'une page d'extension : &lt;base&gt; pour les extensions « RootPath ».</summary>
    static string BaseTag(ChromeExtension ext) => RootPath(ext) ? $"<base href=\"{System.Net.WebUtility.HtmlEncode(BaseUrl(ext))}\">" : "";

    /// <summary>Adresse d'une page de l'extension (popup, options…), ou null si le fichier n'existe pas.</summary>
    static string? PageUrl(ChromeExtension ext, string relative)
    {
        var clean = relative.TrimStart('/');
        int q = clean.IndexOfAny(new[] { '?', '#' });
        var path = q >= 0 ? clean[..q] : clean;
        var suffix = q >= 0 ? clean[q..] : "";
        var full = Path.GetFullPath(Path.Combine(ext.Folder, path));
        if (!full.StartsWith(Path.GetFullPath(ext.Folder), StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        return BaseUrl(ext) + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)) + suffix;
    }

    static string? PrepareBackground(ChromeExtension ext)
    {
        var bg = ext.Background!;
        if (bg.Page != null) return PageUrl(ext, bg.Page);
        // Service worker MV3 ou scripts MV2 : une page qui les charge (l'API est injectée avant par le moteur)
        var sb = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\">");
        // La page prend l'adresse /_generated_background_page.html (voir ExtensionApi). Service worker : les adresses
        // relatives partent de l'adresse du script, comme dans le vrai service worker (Dark Reader lit « ../config/… »).
        // Service worker seul, comme Chrome : les manifestes communs à Chrome et Firefox déclarent aussi « scripts »
        // (le même fichier) ; rechargé en script classique, un module échouait (Privacy Badger, Vimium).
        // « type: module » vaut aussi pour « scripts » (Firefox).
        var swPath = bg.ServiceWorker?.TrimStart('/');
        string Abs(string rel) => BaseUrl(ext) + string.Join('/', rel.TrimStart('/').Split('/').Select(Uri.EscapeDataString));
        var baseHref = swPath != null ? Abs(swPath) : BaseUrl(ext);
        sb.Append($"<base href=\"{System.Net.WebUtility.HtmlEncode(baseHref)}\">");
        var type = bg.Module ? " type=\"module\"" : "";
        if (swPath != null) sb.Append($"<script{type} src=\"{System.Net.WebUtility.HtmlEncode(baseHref)}\"></script>");
        else foreach (var sc in bg.Scripts) sb.Append($"<script{type} src=\"{System.Net.WebUtility.HtmlEncode(Abs(sc))}\"></script>");
        sb.Append("</head><body></body></html>");
        File.WriteAllText(Path.Combine(ext.Folder, "__plume_background.html"), sb.ToString());
        return BaseUrl(ext) + "__plume_background.html";
    }

    /// <summary>Navigateur caché ou de popup : l'API est installée avant le premier chargement.</summary>
    static ChromiumWebBrowser CreateExtensionBrowser(ChromeExtension ext, string ctx, string url)
    {
        var b = new ChromiumWebBrowser();
        b.RequestHandler = new PlumeRequestHandler
        {
            // Page plantée : ses écouteurs webRequest ne répondraient plus (chaque requête attendrait) ; l'arrière-plan repart
            Crashed = () =>
            {
                WebRequest.Drop(b);
                ChromeExtensions.Log($"[{ext.Id} {ctx}] processus de la page arrêté");
                if (ctx == "bg") Engine.OnUi(() => { try { if (!b.IsDisposed) b.Reload(); } catch { } });
            },
        };
        b.DownloadHandler = Engine.Downloads;
        // Accès au réseau local (PreMiD → ws://localhost:3021, son appli) : accordé aux pages des extensions seulement
        b.PermissionHandler = new ExtensionPagePermissions();
        // Erreurs des pages d'extension dans le journal (pour comprendre ce qui manque à une extension)
        var logged = 0;
        b.ConsoleMessage += (_, e) =>
        {
            if (e.Level < LogSeverity.Warning || logged++ > 200) return;
            var msg = e.Message ?? "";
            if (msg.Length > 1500) msg = msg[..1500] + "…";
            ChromeExtensions.Log($"[{ext.Id} {ctx}] {e.Level}: {msg} @ {e.Source}:{e.Line}");
        };
        b.LoadError += (_, e) => ChromeExtensions.Log($"[{ext.Id} {ctx}] chargement raté {e.ErrorCode} {e.FailedUrl}");
        // Fenêtre d'action, panneau, document hors écran : la page a été « activée » (comme après le clic qui l'ouvre dans
        // Chrome) ; sans cela, un AudioContext créé par l'extension reste suspendu (Shazam n'entend rien)
        if (ctx != "bg") b.FrameLoadEnd += (_, e) => { if (e.Frame.IsMain) _ = ActivateAsync(b); };
        b.IsBrowserInitializedChanged += (_, _) =>
        {
            if (!b.IsBrowserInitialized) return;
            try
            {
                // L'API est insérée dans la page HTML elle-même au moment où elle est servie (voir PageHandler)
                var id = b.GetBrowser().Identifier;
                PageBrowsers[id] = (ext, ctx);
            }
            catch (Exception ex) { ChromeExtensions.Log($"[{ext.Id} {ctx}] enregistrement raté : {ex.Message}"); }
            try { b.LoadUrl(url); } catch { }
        };
        return b;
    }

    // ───────── Documents hors écran (chrome.offscreen) ─────────

    static readonly Dictionary<string, ChromiumWebBrowser> Offscreens = new();

    /// <summary>chrome.offscreen.createDocument : une page cachée de l'extension, qui reçoit les messages comme les autres.</summary>
    static void CreateOffscreen(ChromeExtension ext, string? relative)
    {
        if (_layer == null || string.IsNullOrEmpty(relative) || Offscreens.ContainsKey(ext.Id)) return;
        var url = PageUrl(ext, relative);
        if (url == null) { ChromeExtensions.Log($"[{ext.Id}] page hors écran introuvable : {relative}"); return; }
        var b = CreateExtensionBrowser(ext, "offscreen", url);
        b.Width = b.Height = 4;
        b.IsHitTestVisible = false;
        var id = ext.Id;
        b.JavascriptMessageReceived += (_, e) => Receive(b, e.Frame, e.Message, null, id);
        PageOwners[b] = id;
        _layer.Children.Add(b);
        Offscreens[id] = b;
        ChromeExtensions.Log($"[{id}] page hors écran : {url}");
    }

    static void CloseOffscreen(string extId)
    {
        if (!Offscreens.Remove(extId, out var b)) return;
        StopCapturesOf(b);
        PageOwners.Remove(b);
        BrowserGone(b);
        _layer?.Children.Remove(b);
        try { b.Dispose(); } catch { }
    }

    /// <summary>Navigateur appartenant à une extension (arrière-plan, popup, hors écran) ?</summary>
    public static bool IsExtensionBrowser(IBrowser? browser) => browser != null && PageBrowsers.ContainsKey(browser.Identifier);

    // ───────── Fenêtre d'action (popup) et options ─────────

    static Popup? _popup;

    /// <summary>Clic sur l'extension (barre d'outils) : sa fenêtre, ou action.onClicked pour son arrière-plan.</summary>
    public static void OpenAction(ChromeExtension ext, UIElement anchor, bool panel = false)
    {
        ActionState.TryGetValue(ext.Id, out var st);
        var activeId = _main?.ExtActiveTab()?.ExtId;
        // Réglages propres à l'onglet actif (setPopup / sidePanel.setOptions avec tabId) d'abord
        var tabPanel = TabAction(ext.Id, activeId, "sidepanel");
        var tabPopup = TabAction(ext.Id, activeId, "popup");
        var sidePanel = tabPanel != null ? (tabPanel != "" ? tabPanel : null) : st != null && st.TryGetValue("sidepanel", out var sp) && sp != "" ? sp : ext.SidePanel;
        var popupPage = panel ? sidePanel : tabPopup != null ? (tabPopup != "" ? tabPopup : null) : st != null && st.TryGetValue("popup", out var p) && p != "" ? p : ext.Popup;
        // sidePanel.setPanelBehavior({ openPanelOnActionClick: true }) : le clic ouvre le panneau
        if (!panel && sidePanel != null && PanelOnClick.Contains(ext.Id)) { popupPage = sidePanel; panel = true; }
        // Pas de fenêtre d'action, mais un panneau latéral (Chrome side_panel, barre latérale d'Opera) : on l'ouvre
        bool isPanel = panel || (popupPage == null && sidePanel != null);
        if (popupPage == null && sidePanel != null) popupPage = sidePanel;
        if (!panel && !ActionEnabled(ext.Id)) return; // action.disable() pour cet onglet
        if (popupPage == null)
        {
            if (BackgroundFor(ext.Id, "action.onClicked") is { } b && _main?.ExtActiveTab() is { } tab)
                Fire(ext.Id, "action.onClicked", new object[] { TabInfo(tab) }, b);
            return;
        }
        var url = PageUrl(ext, popupPage);
        if (url == null) return;
        _popup?.SetValue(Popup.IsOpenProperty, false);
        // Arrière-plan endormi : réveillé tout de suite, la fenêtre va lui parler
        if (!Backgrounds.ContainsKey(ext.Id) && Asleep.ContainsKey(ext.Id)) Wake(ext.Id, "fenêtre ouverte");
        _popupIsPanel = isPanel;
        var view = CreateExtensionBrowser(ext, "popup", url);
        view.Width = isPanel ? 400 : 360;
        view.Height = isPanel ? 640 : 480;
        var bg = Theme.Parse(ThemeManager.Current.BgPanel);
        view.BrowserSettings = new BrowserSettings { BackgroundColor = Cef.ColorSetARGB(255, bg.R, bg.G, bg.B) };
        view.LifeSpanHandler = new PlumeLifeSpanHandler { Popup = (target, background, gesture) => Engine.OnUi(() => _ = _main?.GxOpenUrlTab(target)) };
        var id = ext.Id;
        view.JavascriptMessageReceived += (_, e) => Receive(view, e.Frame, e.Message, null, id);
        PageOwners[view] = id;
        var card = new Border { Child = view, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(0) };
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        var popup = new Popup
        {
            Child = card, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            HorizontalOffset = -300, VerticalOffset = 6,
        };
        popup.Closed += (_, _) =>
        {
            StopCapturesOf(view);
            PageOwners.Remove(view);
            BrowserGone(view);
            try { view.Dispose(); } catch { }
            if (_popup == popup) _popup = null;
        };
        _popup = popup;
        popup.IsOpen = true;
    }

    /// <summary>Page d'options de l'extension, dans un onglet.</summary>
    public static void OpenOptions(ChromeExtension ext)
    {
        if (ext.Options == null) return;
        // Ouverte dans un onglet : le script injecté dans les pages lui donne son chrome.* (pages de l'extension)
        var url = PageUrl(ext, ext.Options);
        if (url != null) _ = _main?.GxOpenUrlTab(url);
    }

    // ───────── Pont : messages reçus des pages ─────────

    /// <summary>Message d'une page (onglet, arrière-plan, popup). Appelé sur le fil du moteur.</summary>
    /// <summary>Journal détaillé des appels d'extension : actif si le fichier Plume\\ext-trace.txt existe.</summary>
    internal static readonly bool TraceOn = File.Exists(Path.Combine(Settings.Folder, "ext-trace.txt")) &&
        File.ReadAllText(Path.Combine(Settings.Folder, "ext-trace.txt")).Contains("on", StringComparison.OrdinalIgnoreCase);
    /// <summary>Forme d'un message (clés et type), sans son contenu : trace seulement.</summary>
    static string MsgShape(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return m.ValueKind.ToString();
        var parts = new List<string>();
        foreach (var p in m.EnumerateObject().Take(12))
            parts.Add(p.Value.ValueKind == JsonValueKind.String && p.Name is "type" or "name" or "method" or "kind" or "action" or "event"
                ? $"{p.Name}={Trunc(p.Value.GetString() ?? "", 40)}" : p.Name);
        return "{" + string.Join(",", parts) + "}";
    }
    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    // ───────── Sites autorisés à parler à une extension (externally_connectable) ─────────

    /// <summary>Diagnostic (trace active) : état du pont externally_connectable sur une page autorisée.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChromiumWebBrowser, HashSet<string>> _externalReloads = new();

    /// <summary>
    /// Site autorisé à parler à une extension (account.proton.me…) chargé SANS le pont externally_connectable (scripts de
    /// page arrivés trop tard) : la page a déjà décidé que l'extension est absente (Proton le décide au chargement de son
    /// module), un ajout tardif ne suffit pas. On recharge la page une fois (les scripts sont enregistrés entre-temps) ;
    /// sinon on installe le pont à la main en dernier recours.
    /// </summary>
    public static async Task EnsureExternalAsync(ChromiumWebBrowser b, string url)
    {
        try
        {
            if (!url.StartsWith("https://", StringComparison.Ordinal) && !url.StartsWith("http://", StringComparison.Ordinal)) return;
            var parts = ChromeExtensions.FallbackScripts(url, true).Where(x => x.Guard == "__plumeExtX").ToList();
            if (parts.Count == 0) return;
            var r = await b.EvaluateScriptAsync("!!window.__plumeExtX", timeout: TimeSpan.FromSeconds(5));
            if (!r.Success || r.Result is true) return;
            var key = url.Split('#')[0];
            var done = _externalReloads.GetOrCreateValue(b);
            bool first;
            lock (done) first = done.Add(key);
            if (first)
            {
                ChromeExtensions.Log($"externe : pont absent sur {url.Split('?')[0]} → page rechargée");
                b.Reload();
            }
            else
            {
                ChromeExtensions.Log($"externe : pont encore absent sur {url.Split('?')[0]} après rechargement → installé à la main");
                foreach (var (_, code) in parts) b.ExecuteScriptAsync(code);
            }
        }
        catch (Exception ex) { ChromeExtensions.Log("externe (contrôle) : " + ex.Message); }
    }

    public static async Task ProbeExternalAsync(ChromiumWebBrowser b, string url)
    {
        try
        {
            if (!TraceOn || !url.StartsWith("https://", StringComparison.Ordinal)) return;
            if (!ChromeExtensions.Installed.Any(e => e.Enabled && e.ExternalMatches.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(url, r)))) return;
            var r = await b.EvaluateScriptAsync("(function(){try{var c=window.chrome,rt=c&&c.runtime;return JSON.stringify({plumeExt:typeof window.__plumeExt,cefsharp:typeof window.CefSharp,chrome:typeof c,runtime:typeof rt,sendMessage:rt&&rt.sendMessage?String(rt.sendMessage).slice(0,70):null,browser:typeof window.browser});}catch(e){return 'erreur '+e;}})()");
            ChromeExtensions.Log($"sonde externe {url.Split('?')[0]} : {(r.Success ? r.Result : "échec " + r.Message)}");
            var s = await b.EvaluateScriptAsync("JSON.stringify(Object.keys(window).filter(function(k){return /^__p|plume/i.test(k);}))");
            ChromeExtensions.Log($"sonde externe globals : {(s.Success ? s.Result : s.Message)}");
        }
        catch (Exception ex) { ChromeExtensions.Log("sonde externe : " + ex.Message); }
    }

    static void ReceiveExternal(ChromiumWebBrowser source, IFrame? frame, string text, BrowserTab tab)
    {
        var (frameUrl, isMainFrame) = FrameUrlOf(source, frame);
        Engine.OnUi(() =>
        {
            if (frameUrl.Length == 0 && isMainFrame) frameUrl = MainUrlOf(tab);
            try
            {
                using var doc = JsonDocument.Parse(text);
                var m = doc.RootElement;
                if (m.TryGetProperty("diag", out var dg)) { ChromeExtensions.Log($"externe (page {frameUrl.Split('?')[0]}) : {dg.GetString()}"); return; }
                var extId = m.TryGetProperty("ext", out var xe) && xe.ValueKind == JsonValueKind.String ? xe.GetString() ?? "" : "";
                var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Enabled && e.Id == extId);
                var kind = m.TryGetProperty("k", out var ke) && ke.ValueKind == JsonValueKind.String ? ke.GetString() ?? "msg" : "msg";
                long cb = m.TryGetProperty("cb", out var c) && c.TryGetInt64(out var cv) ? cv : 0;
                var local = m.TryGetProperty("port", out var pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() ?? "" : "";
                // L'adresse réelle du cadre doit figurer dans externally_connectable de l'extension
                bool allowed = ext != null && ext.ExternalMatches.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(frameUrl, r));
                var me = new Endpoint(source, frame, extId, "external", tab) { Url = frameUrl };
                // Journal : le type du message seulement (un « fork » de Proton transporte la clé du compte)
                if (TraceOn && kind is "msg" or "connect")
                {
                    string type = m.TryGetProperty("msg", out var km) && km.ValueKind == JsonValueKind.Object && km.TryGetProperty("type", out var kt) && kt.ValueKind == JsonValueKind.String ? kt.GetString() ?? "?" : "?";
                    ChromeExtensions.Log($"externe [{extId}] {kind} depuis {frameUrl.Split('?')[0]} : {(allowed ? "accepté" : "refusé")} type={type}");
                }
                var sender = new { url = frameUrl, origin = Origin(frameUrl), tab = TabInfo(tab), frameId = FrameIdOf(tab, frame), documentLifecycle = "active" };
                switch (kind)
                {
                    case "msg":
                    {
                        var targets = allowed ? ExtensionPages(extId, "runtime.onMessageExternal").ToArray() : Array.Empty<Endpoint>();
                        if (targets.Length == 0) { me.Send(new { k = "res", cb, error = NoConnection }); return; }
                        Ask(me, cb, targets, m.TryGetProperty("msg", out var msg) ? msg.Clone() : default, sender, external: true);
                        return;
                    }
                    case "connect":
                    {
                        if (local.Length == 0 || local.Length > 64) return;
                        var key = "x" + Interlocked.Increment(ref _seq) + "-" + local;
                        ExternalPortIds[key] = local;
                        var name = m.TryGetProperty("name", out var ne) && ne.ValueKind == JsonValueKind.String ? ne.GetString() ?? "" : "";
                        var candidates = allowed ? new Queue<Endpoint>(ExtensionPages(extId, "runtime.onConnectExternal")) : new Queue<Endpoint>();
                        if (candidates.Count == 0) { ClosePort(key, me, NoConnection); return; }
                        var first = candidates.Dequeue();
                        Ports[key] = (me, first);
                        PortCandidates[key] = candidates;
                        PortOpen[key] = (name, sender, true);
                        first.Send(new { k = "port.open", ext = extId, port = key, name, sender, external = true });
                        return;
                    }
                    case "post":
                    case "close":
                    {
                        var key = Ports.FirstOrDefault(p => p.Value.A.Ctx == "external" && p.Value.A.Browser == source && p.Value.A.Ext == extId &&
                                                            ExternalPortIds.TryGetValue(p.Key, out var l) && l == local).Key;
                        if (key == null || !Ports.TryGetValue(key, out var pair)) return;
                        if (kind == "post") { if (pair.B != null && !PortCandidates.ContainsKey(key)) pair.B.Send(new { k = "port.msg", ext = extId, port = key, msg = m.TryGetProperty("msg", out var pm) ? pm.Clone() : default }); else QueuePortMessage(key, m.TryGetProperty("msg", out var qm) ? qm.Clone() : default); return; }
                        Ports.Remove(key);
                        PortOpen.Remove(key);
                        ClosePort(key, pair.B);
                        return;
                    }
                }
            }
            catch { }
        });
    }

    // ───────── Mondes isolés des scripts de contenu ─────────

    /// <summary>Contextes (mondes isolés) où tournent les scripts d'une extension, par onglet.</summary>
    static readonly Dictionary<(int Tab, string Ext), HashSet<int>> IsoContexts = new();

    /// <summary>Un script de contenu parle par la liaison secrète de son monde isolé (fil du moteur).</summary>
    public static void ReceiveIsolated(BrowserTab tab, string bindingName, string payload, int contextId)
    {
        if (string.IsNullOrEmpty(payload) || !payload.Contains(Token)) return;
        Engine.OnUi(() =>
        {
            try
            {
                var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Enabled && ChromeExtensions.BindingName(e) == bindingName);
                if (ext == null || tab.Browser == null) return;
                var key = (tab.ExtId, ext.Id);
                if (!IsoContexts.TryGetValue(key, out var set)) IsoContexts[key] = set = new HashSet<int>();
                set.Add(contextId);
                Handle(tab.Browser, null, payload, tab, null, tab.Url, true, contextId, ext.Id);
            }
            catch { }
        });
    }

    public static void ContextGone(BrowserTab tab, int contextId)
    {
        ContentFrames.Remove((tab.ExtId, contextId));
        foreach (var (key, set) in IsoContexts) if (key.Tab == tab.ExtId) set.Remove(contextId);
        DropDeadPorts(tab);
        ForgetTarget(t => t.Tab == tab && t.Context == contextId);
    }

    public static void ContextsCleared(BrowserTab tab)
    {
        foreach (var key in IsoContexts.Keys.Where(k => k.Tab == tab.ExtId).ToList()) IsoContexts.Remove(key);
        foreach (var key in ContentFrames.Keys.Where(k => k.Tab == tab.ExtId).ToList()) ContentFrames.Remove(key);
        DropDeadPorts(tab);
        ForgetTarget(t => t.Tab == tab && t.Context != 0);
    }

    /// <summary>
    /// Le cadre principal d'un onglet change de page : les ports et réponses attendues de l'ancienne page (page web autorisée,
    /// page d'extension en onglet) sont fermés, comme dans Chrome quand le document disparaît.
    /// </summary>
    public static void PageNavigated(BrowserTab tab)
    {
        bool Gone(Endpoint e) => e.Tab == tab && e.Context == 0 && e.Ctx is "external" or "page";
        foreach (var (id, pair) in Ports.ToList())
        {
            if (!Gone(pair.A) && !(pair.B != null && Gone(pair.B))) continue;
            Ports.Remove(id);
            PortOpen.Remove(id);
            PendingPortMessages.Remove(id);
            ClosePort(id, Gone(pair.A) ? pair.B : pair.A);
        }
        ForgetTarget(Gone);
    }

    /// <summary>Une page de l'extension (popup, document hors écran) est fermée : ses ports et réponses attendues aussi.</summary>
    static void BrowserGone(ChromiumWebBrowser b)
    {
        foreach (var (id, pair) in Ports.ToList())
        {
            bool a = pair.A.Browser == b && pair.A.Context == 0, bb = pair.B != null && pair.B.Browser == b && pair.B.Context == 0;
            if (!a && !bb) continue;
            Ports.Remove(id);
            PortOpen.Remove(id);
            PendingPortMessages.Remove(id);
            ClosePort(id, a ? pair.B : pair.A);
        }
        ForgetTarget(t => t.Browser == b && t.Context == 0);
    }

    /// <summary>Ports ouverts avec un monde isolé qui n'existe plus : l'autre côté apprend la fermeture.</summary>
    static void DropDeadPorts(BrowserTab tab)
    {
        foreach (var (id, pair) in Ports.ToList())
        {
            bool Dead(Endpoint? e) => e != null && e.Context != 0 && e.Tab == tab &&
                !(IsoContexts.TryGetValue((tab.ExtId, e.Ext), out var s) && s.Contains(e.Context));
            if (!Dead(pair.A) && !Dead(pair.B)) continue;
            Ports.Remove(id);
            PortOpen.Remove(id);
            PendingPortMessages.Remove(id);
            ClosePort(id, Dead(pair.A) ? pair.B : pair.A);
        }
    }

    /// <summary>
    /// Scripts de contenu d'une extension dans un onglet : ses mondes isolés (cadre principal d'abord), filtrés par frameId /
    /// documentId si demandé (tabs.sendMessage, tabs.connect) ; sans monde isolé connu, la page (ancien mode).
    /// </summary>
    static Endpoint[] ContentEndpoints(BrowserTab tab, string extId, int? frameId = null, string? documentId = null)
    {
        if (tab.Browser == null) return Array.Empty<Endpoint>();
        if (IsoContexts.TryGetValue((tab.ExtId, extId), out var set) && set.Count > 0)
        {
            var list = set.Select(c => (c, f: ContextFrameOf(tab, c))).ToList();
            if (frameId != null) list = list.Where(x => x.f.FrameId == frameId).ToList();
            if (documentId != null) list = list.Where(x => tab.ContextFrame(x.c)?.DocumentId == documentId).ToList();
            return list.OrderBy(x => x.f.FrameId).Select(x => new Endpoint(tab.Browser, null, extId, "content", tab, x.c) { Url = x.f.Url }).ToArray();
        }
        if ((frameId ?? 0) != 0 || documentId != null) return Array.Empty<Endpoint>();
        return new[] { new Endpoint(tab.Browser, null, extId, "content", tab) };
    }

    public static void Receive(ChromiumWebBrowser source, IFrame? frame, object? message, BrowserTab? tab, string? ownerExt = null)
    {
        if (message is string ext && ext.StartsWith("{\"p\":\"plxext\"", StringComparison.Ordinal))
        {
            if (tab != null) ReceiveExternal(source, frame, ext, tab);
            else if (TraceOn) ChromeExtensions.Log("externe ignoré : message hors onglet (" + (ownerExt ?? "?") + ")");
            return;
        }
        if (message is not string text || !text.Contains(Token)) return;
        // Page déjà fermée (popup, arrière-plan recréé) : ses derniers messages n'ont plus personne à qui répondre
        if (source.IsDisposed) return;
        // Réponse de webRequest bloquant : appliquée tout de suite, sans attendre le fil de l'interface (la requête attend)
        if (WebRequest.TryReply(source, text)) return;
        // Adresse réelle du cadre qui parle, lue tout de suite (le cadre peut disparaître) : elle décide des droits
        var (frameUrl, isMain) = FrameUrlOf(source, frame);
        Engine.OnUi(() =>
        {
            // Cadre principal d'un onglet sans adresse lisible : celle de l'onglet
            if (frameUrl.Length == 0 && isMain && tab != null) frameUrl = MainUrlOf(tab);
            try { Handle(source, frame, text, tab, ownerExt, frameUrl, isMain); }
            catch { }
        });
    }

    /// <summary>
    /// Adresse réelle du cadre qui parle, lue tout de suite (le cadre peut disparaître) : elle décide des droits.
    /// Le cadre remis avec un message n'a parfois pas d'adresse (vide) : on la relit chez le navigateur par son identifiant,
    /// puis, pour le cadre principal, c'est celle de la page. Sans cela, une page autorisée (externally_connectable) était
    /// refusée « depuis  » (Proton → Pass) et une page d'extension en onglet n'était pas reconnue.
    /// </summary>
    static (string Url, bool IsMain) FrameUrlOf(ChromiumWebBrowser source, IFrame? frame)
    {
        string url = "";
        bool isMain = true;
        string diag = frame == null ? "cadre absent" : "";
        try
        {
            if (frame is { IsValid: true })
            {
                url = frame.Url ?? "";
                isMain = frame.IsMain;
                if (url.Length == 0)
                {
                    diag = "adresse vide (principal=" + isMain + ")";
                    var b = source.GetBrowser();
                    using (var same = b?.GetFrameByIdentifier(frame.Identifier)) if (same is { IsValid: true }) url = same.Url ?? "";
                    if (url.Length == 0 && isMain && b?.MainFrame is { IsValid: true } mf) url = mf.Url ?? "";
                }
            }
            else if (frame != null) diag = "cadre invalide";
            if (frame == null && source.GetBrowser()?.MainFrame is { IsValid: true } mf0) url = mf0.Url ?? "";
        }
        catch (Exception ex)
        {
            diag += " exception " + ex.GetType().Name;
            // Cadre déjà libéré : l'adresse de la page qui parle (arrière-plan, popup), si elle existe encore
            try { if (!source.IsDisposed && source.GetBrowser()?.MainFrame is { IsValid: true } mf1) { url = mf1.Url ?? ""; isMain = true; } } catch { }
        }
        if (url.Length == 0 && TraceOn) ChromeExtensions.Log("message d'une page sans adresse de cadre : " + diag);
        return (url, isMain);
    }

    /// <summary>Adresse du document principal d'un onglet (fil de l'interface).</summary>
    static string MainUrlOf(BrowserTab tab)
    {
        try { if (tab.Browser?.GetBrowser()?.MainFrame is { IsValid: true } mf && !string.IsNullOrEmpty(mf.Url)) return mf.Url; } catch { }
        try { return tab.Browser?.Address ?? tab.Url ?? ""; } catch { return ""; }
    }

    /// <summary>Ce qu'un script de page a le droit de demander (comme dans Chrome).</summary>
    static readonly HashSet<string> ContentOps = new()
    {
        "storage.get", "storage.set", "storage.remove", "storage.clear", "storage.watch", "storage.bytes", "runtime.sendMessage", "port.open", "port.post", "port.close", "port.accept", "reply", "content.hello",
    };

    static void Handle(ChromiumWebBrowser source, IFrame? frame, string text, BrowserTab? tab, string? ownerExt, string frameUrl, bool isMain,
        int isoContext = 0, string? isoExt = null)
    {
        using var doc = JsonDocument.Parse(text);
        var m = doc.RootElement;
        if (m.GetProperty("p").GetString() != "plx" || m.GetProperty("t").GetString() != Token) return;
        var extId = m.GetProperty("ext").GetString() ?? "";
        var ctx = m.GetProperty("ctx").GetString() ?? "content";
        var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == extId);
        if (ext == null) return;
        frameUrl = FromRoot(ext, frameUrl);
        // Une page d'extension ne parle qu'au nom de son extension
        if (ownerExt != null && ownerExt != extId) return;
        // Qui parle ? Jamais d'après le message lui-même, toujours d'après la page qui l'envoie.
        if (isoExt != null) { if (isoExt != extId || tab == null) return; ctx = "content"; }
        else if (Backgrounds.TryGetValue(extId, out var bgb) && bgb == source) ctx = "bg";
        else if (PageOwners.TryGetValue(source, out var owner) && owner == extId) ctx = "popup";
        else if (tab != null && frameUrl.StartsWith(ChromeExtensions.BaseUrl(ext), StringComparison.OrdinalIgnoreCase) &&
                 (isMain || tab.Url.StartsWith(ChromeExtensions.BaseUrl(ext), StringComparison.OrdinalIgnoreCase) ||
                  (ExtensionWar.IsWebAccessible(frameUrl, out var warExt) && warExt?.Id == extId))) ctx = "page"; // page, ses cadres (tableau de bord), ou cadre web_accessible_resources
        else if (tab != null && !frameUrl.Contains("://" + BrowserTab.StartHost + "/", StringComparison.OrdinalIgnoreCase) &&
                 (ChromeExtensions.MatchesContent(ext, frameUrl) || WasInjected(extId, tab))) ctx = "content";
        else return;
        // Arrière-plan, popup : le moteur ne donne pas toujours l'adresse du cadre ; sender.url doit être celle de la page,
        // comme dans Chrome (Dark Reader ne répond qu'à getURL('/ui/popup/index.html')) ; service worker : son script
        if (frameUrl == "" && tab == null && ctx is "bg" or "popup")
        {
            try { frameUrl = ctx == "bg" && ext.Background?.ServiceWorker is { } swUrl ? ChromeExtensions.BaseUrl(ext) + swUrl.TrimStart('/') : source.Address ?? ""; }
            catch { }
        }
        var op = m.GetProperty("op").GetString() ?? "";
        if (ctx == "content" && !ContentOps.Contains(op)) { if (m.TryGetProperty("cb", out var dc) && dc.TryGetInt64(out var dcv)) new Endpoint(source, frame, extId, ctx, tab, isoContext).Send(new { k = "res", cb = dcv, error = "Non disponible depuis un script de page." }); return; }
        var args = m.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.Clone()).ToArray() : Array.Empty<JsonElement>();
        long cb = m.TryGetProperty("cb", out var c) && c.TryGetInt64(out var cv) ? cv : 0;
        var me = new Endpoint(source, frame, extId, ctx, tab, isoContext) { Url = isoContext != 0 && tab?.ContextFrame(isoContext) is { } cf ? cf.Url : frameUrl };

        // Jamais le contenu des messages (mots de passe saisis, clés…) : seulement l'opération
        if (TraceOn) ChromeExtensions.Log($"op [{extId} {ctx}{(isoContext != 0 ? " iso" + isoContext : "")}] {op}");
        if (ctx == "bg" && op is not ("bg.sleep" or "idle.query")) Touch(extId);
        void Ok(object? value) => me.Send(new { k = "res", cb, value });
        void Err(string error) => me.Send(new { k = "res", cb, error });
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;

        // chrome.declarativeNetRequest : voir DeclarativeNetRequest.cs
        if (op.StartsWith("dnr.", StringComparison.Ordinal)) { DeclarativeNetRequest.Handle(ext, op, args, Ok, Err); return; }
        // chrome.proxy, privacy, webRequest.onAuthRequired (réponses), notifications, permissions : voir ExtensionNet.cs
        if (op.StartsWith("net.", StringComparison.Ordinal)) { ExtensionNet.Handle(ext, ctx, op, args, Ok, Err); return; }
        // chrome.contextMenus : voir ExtensionMenus (ExtensionFrames.cs)
        if (op.StartsWith("menus.", StringComparison.Ordinal)) { ExtensionMenus.Handle(ext, op, args, Ok, Err); return; }
        // chrome.webRequest (onAuthRequired compris) : voir WebRequest.cs
        if (op.StartsWith("webRequest.", StringComparison.Ordinal))
        {
            // Les décisions sont envoyées au cadre principal de la page qui écoute : pas d'écouteur depuis une iframe
            if (!isMain && isoContext == 0) { Err("webRequest : non disponible depuis un cadre."); return; }
            WebRequest.Handle(ext, source, op, args, Ok, Err);
            return;
        }

        switch (op)
        {
            case "content.hello":
                // Cadre du script de contenu (page ou iframe) : sert à l'expéditeur des messages (sender.frameId, sender.url)
                if (tab != null && isoContext != 0) ContentFrames[(tab.ExtId, isoContext)] = (Arg(0).ValueKind != JsonValueKind.False, Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() ?? "" : "");
                Ok(null);
                break;
            // Veille de l'arrière-plan : ce qu'il écoute, et ce qui l'occupe (ExtensionHost.Sleep)
            case "bg.sleep":
                if (ctx == "bg") SleepAnswer(ext, source, Arg(0), Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() ?? "" : "");
                break;
            case "storage.watch": Storage.Watch(me, frame); Ok(null); break;
            case "storage.bytes": Ok(Storage.Bytes(extId, Arg(0).GetString() ?? "local", Arg(1))); break;
            case "tabs.exec":
                _ = ExtensionFrames.ExecAsync(ext, Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : tab ?? _main?.ExtActiveTab(), args, Ok, Err);
                break;
            case "tabs.css":
                ExtensionFrames.Css(ext, Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : tab ?? _main?.ExtActiveTab(), args, Ok, Err);
                break;
            // webNavigation.getFrame / getAllFrames : cadres du moteur (Proton Pass vérifie ainsi le cadre d'un message)
            case "webNavigation.getFrame":
            case "webNavigation.getAllFrames":
            {
                var q = Arg(0);
                var wt = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("tabId", out var qt) && qt.TryGetInt32(out var qtid) ? _main?.ExtFindTab(qtid) : null;
                if (op == "webNavigation.getAllFrames") { Ok(ExtensionFrames.Frames(wt, null, null, true)); break; }
                int? wf = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("frameId", out var qf) && qf.TryGetInt32(out var qfid) ? qfid : null;
                string? wd = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("documentId", out var qd) && qd.ValueKind == JsonValueKind.String ? qd.GetString() : null;
                Ok(ExtensionFrames.Frames(wt, wf ?? (wd == null ? 0 : null), wd, false));
                break;
            }
            case "storage.get": Ok(Storage.Get(extId, Arg(0).GetString() ?? "local", Arg(1))); break;
            case "storage.set": Ok(null); Storage.Set(extId, Arg(0).GetString() ?? "local", Arg(1)); break;
            case "storage.remove": Ok(null); Storage.Remove(extId, Arg(0).GetString() ?? "local", Arg(1)); break;
            case "storage.clear": Ok(null); Storage.Clear(extId, Arg(0).GetString() ?? "local"); break;

            case "runtime.sendMessage": SendRuntimeMessage(me, ext, cb, Arg(0), Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() : null, Arg(2).ValueKind == JsonValueKind.True); break;
            case "tabs.sendMessage":
            {
                var target = Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : null;
                int? toFrame = Arg(2).ValueKind == JsonValueKind.Number ? Arg(2).GetInt32() : null;
                string? toDoc = Arg(3).ValueKind == JsonValueKind.String ? Arg(3).GetString() : null;
                var endpoints = target?.Browser == null ? Array.Empty<Endpoint>() : ContentEndpoints(target, extId, toFrame, toDoc);
                if (endpoints.Length == 0) { Err(NoConnection); break; }
                Ask(me, cb, endpoints, Arg(1), SenderOf(me, ext));
                break;
            }
            case "reply":
            {
                var key = Arg(0).GetString() ?? "";
                if (!Replies.TryGetValue(key, out var pr) || pr.Done) break;
                int who = -1;
                for (int i = 0; i < pr.Targets.Length && who < 0; i++) if (!pr.Counted.Contains(i) && pr.Targets[i].Same(me)) who = i;
                if (who < 0) break;
                bool none = Arg(2).ValueKind == JsonValueKind.True;
                pr.Counted.Add(who);
                pr.Remaining--;
                if (Arg(3).ValueKind == JsonValueKind.True) pr.NoListener++;
                if (!none)
                {
                    pr.Done = true;
                    Replies.Remove(key);
                    pr.Asker.Send(new { k = "res", cb = pr.Callback, value = Arg(1) });
                }
                else if (pr.Remaining <= 0)
                {
                    // Comme Chrome : aucun écouteur nulle part → « Could not establish connection » ; des écouteurs mais
                    // aucune réponse → « The message port closed… » (rappel) / promesse résolue sans valeur
                    pr.Done = true;
                    Replies.Remove(key);
                    if (pr.NoListener >= pr.Targets.Length) pr.Asker.Send(new { k = "res", cb = pr.Callback, error = NoConnection });
                    else pr.Asker.Send(new { k = "res", cb = pr.Callback, noResponse = true });
                }
                break;
            }

            case "port.open":
            {
                var portId = Arg(0).GetString() ?? "";
                var name = Arg(1).GetString() ?? "";
                if (portId == "" || Ports.ContainsKey(portId)) break;
                var candidates = new Queue<Endpoint>();
                if (Arg(2).ValueKind == JsonValueKind.Number && ctx != "content")
                {
                    // tabs.connect(tabId, { frameId, documentId }) : scripts de contenu de l'onglet (cadre principal d'abord)
                    var t = _main?.ExtFindTab(Arg(2).GetInt32());
                    int? toFrame = Arg(3).ValueKind == JsonValueKind.Number ? Arg(3).GetInt32() : null;
                    string? toDoc = Arg(4).ValueKind == JsonValueKind.String ? Arg(4).GetString() : null;
                    if (t?.Browser != null) foreach (var e in ContentEndpoints(t, extId, toFrame, toDoc)) candidates.Enqueue(e);
                }
                else foreach (var e in ExtensionPages(extId, Arg(5).ValueKind == JsonValueKind.True ? "runtime.onUserScriptConnect" : "runtime.onConnect").Where(p => !p.Same(me))) candidates.Enqueue(e);
                if (candidates.Count == 0) { me.Send(new { k = "port.close", ext = extId, port = portId, error = NoConnection }); break; }
                var other = candidates.Dequeue();
                var portSender = SenderOf(me, ext);
                var userScriptPort = Arg(5).ValueKind == JsonValueKind.True;
                Ports[portId] = (me, other);
                PortCandidates[portId] = candidates;
                PortOpen[portId] = (name, portSender, false);
                // Port ouvert depuis un script utilisateur (userScripts) : runtime.onUserScriptConnect
                other.Send(new { k = "port.open", ext = extId, port = portId, name, sender = portSender, us = userScriptPort });
                break;
            }
            case "port.post":
            {
                var portId = Arg(0).GetString() ?? "";
                if (!Ports.TryGetValue(portId, out var pair) || pair.A.Ext != extId || !(pair.A.Same(me) || pair.B?.Same(me) == true)) break;
                var to = pair.A.Same(me) ? pair.B : pair.A;
                // Port pas encore accepté de l'autre côté : le message attend (Chrome les garde aussi jusqu'à l'ouverture)
                if (to == pair.B && PortCandidates.ContainsKey(portId)) { QueuePortMessage(portId, Arg(1)); break; }
                if (to == pair.A) AcceptPort(portId);
                if (TraceOn) ChromeExtensions.Log($"port [{extId}] {me.Ctx}→{to?.Ctx ?? "personne"} {portId} : {MsgShape(Arg(1))}");
                to?.Send(new { k = "port.msg", ext = extId, port = to != null ? PortIdFor(to, portId) : portId, msg = Arg(1) });
                break;
            }
            case "port.close":
            {
                var portId = Arg(0).GetString() ?? "";
                if (!Ports.TryGetValue(portId, out var owned) || !(owned.A.Same(me) || owned.B?.Same(me) == true)) break;
                // Le destinataire n'écoute pas onConnect : on essaie le suivant ; personne → erreur pour celui qui a ouvert
                if (Arg(1).ValueKind == JsonValueKind.String && Arg(1).GetString() == "nolistener" && owned.B?.Same(me) == true)
                {
                    if (PortCandidates.TryGetValue(portId, out var rest) && rest.Count > 0 && PortOpen.TryGetValue(portId, out var info))
                    {
                        var next = rest.Dequeue();
                        Ports[portId] = (owned.A, next);
                        next.Send(new { k = "port.open", ext = next.Ext, port = portId, name = info.Name, sender = info.Sender, external = info.External });
                        break;
                    }
                    Ports.Remove(portId);
                    PortOpen.Remove(portId);
                    PendingPortMessages.Remove(portId);
                    ClosePort(portId, owned.A, NoConnection);
                    break;
                }
                if (!Ports.Remove(portId, out var pair)) break;
                PortOpen.Remove(portId);
                PendingPortMessages.Remove(portId);
                ClosePort(portId, pair.A.Same(me) ? pair.B : pair.A);
                break;
            }
            case "port.accept":
                if (Ports.TryGetValue(Arg(0).GetString() ?? "", out var accepted) && accepted.B?.Same(me) == true) AcceptPort(Arg(0).GetString()!);
                break;

            case "tabs.query": Ok(QueryTabs(Arg(0))); break;
            case "tabs.get": Ok(Arg(0).ValueKind == JsonValueKind.Number && _main?.ExtFindTab(Arg(0).GetInt32()) is { } tg ? TabInfo(tg) : null); break;
            case "tabs.current": Ok(tab != null ? TabInfo(tab) : null); break;
            case "tabs.create":
            {
                var url = Arg(0).ValueKind == JsonValueKind.Object && Arg(0).TryGetProperty("url", out var u) ? u.GetString() : null;
                bool active = !(Arg(0).ValueKind == JsonValueKind.Object && Arg(0).TryGetProperty("active", out var ac) && ac.ValueKind == JsonValueKind.False);
                url = Absolute(ext, url);
                _ = CreateTabAsync(url, active, Ok);
                break;
            }
            case "tabs.update":
            {
                var t = Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : _main?.ExtActiveTab();
                if (t != null && Arg(1).ValueKind == JsonValueKind.Object)
                {
                    if (Arg(1).TryGetProperty("url", out var u) && u.GetString() is { } url) t.Navigate(Absolute(ext, url) ?? url);
                    if (Arg(1).TryGetProperty("active", out var ac) && ac.ValueKind == JsonValueKind.True) _main?.ExtSelect(t);
                }
                Ok(t != null ? TabInfo(t) : null);
                break;
            }
            case "tabs.remove":
            {
                var ids = Arg(0).ValueKind == JsonValueKind.Array ? Arg(0).EnumerateArray().Select(x => x.GetInt32()).ToArray()
                        : Arg(0).ValueKind == JsonValueKind.Number ? new[] { Arg(0).GetInt32() } : Array.Empty<int>();
                foreach (var id in ids) if (_main?.ExtFindTab(id) is { } t) _main.ExtClose(t);
                Ok(null);
                break;
            }
            case "tabs.reload":
            {
                var t = Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : _main?.ExtActiveTab();
                t?.Reload();
                Ok(null);
                break;
            }

            case "scripting.exec": _ = ExecuteAsync(ext, Arg(0), Arg(1), Arg(2), Arg(3), Ok, Err, tab, Arg(5).ValueKind == JsonValueKind.String && Arg(5).GetString() == "MAIN"); break;
            case "scripting.css":
            case "scripting.uncss":
            {
                var t = Arg(0).ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(Arg(0).GetInt32()) : tab ?? _main?.ExtActiveTab();
                var css = new StringBuilder(Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() : "");
                if (Arg(2).ValueKind == JsonValueKind.Array)
                    foreach (var f in Arg(2).EnumerateArray()) if (ReadExtFile(ext, f.GetString()) is { } text2) css.Append('\n').Append(text2);
                // insertCSS / removeCSS : la même feuille (même texte) peut être retirée
                if (t?.Browser != null && css.Length > 0) Engine.Run(t.Browser, ExtensionStyles.Script(css.ToString(), op == "scripting.uncss"));
                Ok(null);
                break;
            }

            case "action.set":
            {
                var what = Arg(0).GetString() ?? "";
                var details = Arg(1);
                // Réglage propre à un onglet (badge de uBlock Origin : nombre de requêtes bloquées sur cette page)
                var tabKey = details.ValueKind == JsonValueKind.Object && details.TryGetProperty("tabId", out var dtab) && dtab.TryGetInt32(out var dtid) ? "@" + dtid : "";
                string? value = what switch
                {
                    "badge" => details.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "",
                    "color" => details.TryGetProperty("color", out var co) ? co.ToString() : "",
                    "title" => details.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "",
                    "popup" => details.TryGetProperty("popup", out var po) ? po.GetString() ?? "" : "",
                    _ => null,
                };
                if (value != null)
                {
                    if (!ActionState.TryGetValue(extId, out var st)) ActionState[extId] = st = new();
                    st[what + tabKey] = value;
                    ActionChanged?.Invoke();
                }
                Ok(null);
                break;
            }
            case "action.get":
            {
                var gk = Arg(0).GetString() ?? "";
                var gd = Arg(1);
                var gt = gd.ValueKind == JsonValueKind.Object && gd.TryGetProperty("tabId", out var gtab) && gtab.TryGetInt32(out var gtid) ? "@" + gtid : null;
                Ok(ActionState.TryGetValue(extId, out var st2) && ((gt != null && st2.TryGetValue(gk + gt, out var v2)) || st2.TryGetValue(gk, out v2)) ? v2 : "");
                break;
            }
            case "action.open": Ok(null); if (_main?.ExtToolbarButton is { } anchor) OpenAction(ext, anchor); break;
            case "sidePanel.set":
            {
                Ok(null);
                if (!ActionState.TryGetValue(extId, out var sps)) ActionState[extId] = sps = new();
                sps["sidepanel"] = Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : "";
                break;
            }
            case "sidePanel.open": Ok(null); if (_main?.ExtToolbarButton is { } panelAnchor) OpenAction(ext, panelAnchor, panel: true); break;

            case "runtime.options": Ok(null); OpenOptions(ext); break;
            case "runtime.reload": Ok(null); ReloadExtension(ext); break;
            case "notify": Ok(null); _main?.ShowToast(ext.Name + " — " + (Arg(0).GetString() ?? "") + (Arg(1).GetString() is { Length: > 0 } msg ? " : " + msg : ""), 5000); break;
            case "downloads.download":
            {
                var url = Arg(0).ValueKind == JsonValueKind.Object && Arg(0).TryGetProperty("url", out var u) ? u.GetString() : null;
                if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var du) && (du.Scheme == "https" || du.Scheme == "http"))
                    _main?.ExtActiveTab()?.Browser?.GetBrowserHost()?.StartDownload(url);
                Ok(1);
                break;
            }
            case "scripting.register":
            {
                var regErr = ChromeExtensions.RegisterScripts(extId, Arg(0), false);
                if (regErr != null) Err(regErr); else Ok(null);
                break;
            }
            case "scripting.update":
            {
                var updErr = ChromeExtensions.RegisterScripts(extId, Arg(0), true);
                if (updErr != null) Err(updErr); else Ok(null);
                break;
            }
            case "scripting.unregister": ChromeExtensions.UnregisterScripts(extId, Arg(0)); Ok(null); break;
            case "scripting.registered": Ok(ChromeExtensions.RegisteredScripts(extId, Arg(0))); break;

            case "idle.query":
            {
                double threshold = Arg(0).ValueKind == JsonValueKind.Number ? Math.Max(15, Arg(0).GetDouble()) : 60;
                Ok(ExtensionNet.Locked ? "locked" : IdleSeconds() >= threshold ? "idle" : "active");
                break;
            }

            // Vrai son de l'onglet par le moteur (ExtensionHost.Audio.cs), le relais des lecteurs de la page en secours
            case "tabCapture.start": _ = CaptureStartCefAsync(extId, Arg(0), Ok, Err, source); break;
            case "tabCapture.read": if (!CaptureReadCef(extId, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : "", Ok, Err)) _ = CaptureReadAsync(extId, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : "", Ok, Err); break;
            case "tabCapture.stop": if (!CaptureStopCef(extId, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : "")) CaptureStop(extId, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : ""); Ok(null); break;
            case "tabCapture.replay": CaptureReplay(extId, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : "", Arg(1).ValueKind == JsonValueKind.True); Ok(null); break;
            case "tabCapture.list":
                Ok(Captures.Values.Where(cap => cap.Ext == extId).Select(cap => cap.Tab.ExtId).Concat(CefCaptureTabs(extId)).Distinct()
                    .Select(t => (object)new { tabId = t, status = "active", fullscreen = false }).ToArray());
                break;

            case "offscreen.create": Ok(null); CreateOffscreen(ext, Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() : null); break;
            case "offscreen.close": Ok(null); CloseOffscreen(extId); break;
            case "offscreen.has": Ok(Offscreens.ContainsKey(extId)); break;
            case "popup.size":
                if (_popup?.Child is Border { Child: ChromiumWebBrowser pv } && pv == source)
                {
                    pv.Width = Math.Clamp(Arg(0).ValueKind == JsonValueKind.Number ? Arg(0).GetDouble() : 360, 25, 800);
                    pv.Height = Math.Clamp(Arg(1).ValueKind == JsonValueKind.Number ? Arg(1).GetDouble() : 480, 25, 600);
                }
                break;
            default:
                // Suite de l'API (ExtensionHost.More.cs)
                if (!HandleMore(me, ext, tab, source, op, args, Ok, Err)) { ChromeExtensions.Log($"[{extId}] opération non gérée : {op}"); Ok(null); }
                break;
        }
    }

    /// <summary>Le badge ou la fenêtre d'une extension a changé (barre d'outils).</summary>
    public static event Action? ActionChanged;
    /// <summary>Badge de l'extension pour l'onglet actif (réglage propre à l'onglet, voir ExtensionHost.More, sinon le réglage général).</summary>
    public static string Badge(string extId) => TabAction(extId, _main?.ExtActiveTab()?.ExtId, "badge") is { } tb ? tb
        : ActionState.TryGetValue(extId, out var st) && st.TryGetValue("badge", out var b) ? b : "";

    /// <summary>Évènement pour l'arrière-plan d'une extension, avec l'onglet concerné en second argument (contextMenus.onClicked…).</summary>
    public static void FireToBackground(string extId, string name, BrowserTab? tab, object info)
    {
        if (BackgroundFor(extId, name) is { } b) Fire(extId, name, tab != null ? new object[] { info, TabInfo(tab) } : new object[] { info }, b);
    }

    /// <summary>Code injecté par l'extension dans l'onglet (tabs.executeScript) : ses messages y sont acceptés.</summary>
    internal static void MarkInjected(string extId, BrowserTab tab)
    {
        lock (Injected) Injected.Add((extId, tab.ExtId));
    }

    /// <summary>Cadre de chaque monde isolé de script de contenu (onglet, contexte) → page principale ?, adresse.</summary>
    static readonly Dictionary<(int Tab, int Context), (bool Top, string Url)> ContentFrames = new();

    /// <summary>Onglet créé : tabs.onCreated, et webNavigation.onCreatedNavigationTarget s'il a été ouvert par une page.</summary>
    public static void TabCreated(BrowserTab tab, BrowserTab? opener, string? url)
    {
        foreach (var (id, b) in Listening("tabs.onCreated")) Fire(id, "tabs.onCreated", new object[] { TabInfo(tab) }, b);
        if (opener != null && url != null) ExtensionFrames.CreatedNavigationTarget(opener.ExtId, tab.ExtId, url);
    }

    static string? Absolute(ChromeExtension ext, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") return url;
        if (url.StartsWith("chrome-extension://")) url = Regex.Replace(url, "^chrome-extension://[^/]+/", "");
        // Page de l'extension : avec son API
        var path = url.Split('?', '#')[0];
        return PageUrl(ext, url) ?? BaseUrl(ext) + url.TrimStart('/');
    }

    static async Task CreateTabAsync(string? url, bool active, Action<object?> ok)
    {
        if (_main == null) { ok(null); return; }
        var tab = await _main.ExtCreateTab(url, active);
        ok(TabInfo(tab));
    }

    /// <summary>
    /// Toutes les pages ouvertes de l'extension : arrière-plan, popup, documents hors écran, puis ses pages ouvertes dans
    /// un onglet (options, onboarding…), qui reçoivent aussi runtime.sendMessage dans Chrome.
    /// Un arrière-plan endormi qui écoute cet évènement est réveillé.
    /// </summary>
    static IEnumerable<Endpoint> ExtensionPages(string extId, string name)
    {
        if (BackgroundFor(extId, name) is { } bg) yield return new Endpoint(bg, null, extId, "bg", null);
        foreach (var (view, owner) in PageOwners) if (owner == extId) yield return new Endpoint(view, null, extId, "popup", null);
        if (_main == null || ChromeExtensions.Installed.FirstOrDefault(e => e.Id == extId) is not { } info) yield break;
        var baseUrl = BaseUrl(info);
        foreach (var t in _main.ExtTabs())
            if (t.Browser != null && t.Url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase))
                yield return new Endpoint(t.Browser, null, extId, "page", t) { Url = t.Url };
    }

    /// <summary>sender des messages, comme Chrome : id, url du cadre, origin, et pour un onglet tab, frameId, documentId.</summary>
    static object SenderOf(Endpoint from, ChromeExtension ext)
    {
        if (from.Tab == null)
        {
            var url = from.Url is { Length: > 0 } u ? u : BaseUrl(ext);
            // (adresse racine de la page, https://plume.local/action.html, ramenée d'abord à celle de l'extension)
            if (RootPath(ext)) return new { id = ext.Id, url = ChromeUrl(ext, FromRoot(ext, url)) };
            return new { id = ext.Id, url, origin = BaseUrl(ext).TrimEnd('/') };
        }
        var (frameId, furl) = FrameOf(from);
        var doc = from.Context != 0 && from.Tab.ContextFrame(from.Context) is { } cf ? cf.DocumentId
                : frameId == 0 ? from.Tab.MainDocumentId : from.Tab.DocumentIdOf(frameId);
        if (RootPath(ext) && FromRoot(ext, furl) is var rf && rf.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase))
            return new { id = ext.Id, tab = TabInfo(from.Tab), frameId, documentId = doc, documentLifecycle = "active", url = ChromeUrl(ext, rf) };
        return new { id = ext.Id, tab = TabInfo(from.Tab), frameId, documentId = doc, documentLifecycle = "active", url = furl, origin = Origin(furl) };
    }

    /// <summary>frameId (numérotation de FrameIds) d'un cadre CEF : 0 pour le cadre principal.</summary>
    static int FrameIdOf(BrowserTab tab, IFrame? frame)
    {
        try { return frame == null ? 0 : Math.Max(0, FrameIds.Of(tab.ExtId, frame)); }
        catch { return 0; }
    }

    /// <summary>Cadre (frameId, adresse) d'où parle une partie de l'extension dans un onglet.</summary>
    static (int FrameId, string Url) FrameOf(Endpoint from)
    {
        var tab = from.Tab!;
        if (from.Context != 0) return ContextFrameOf(tab, from.Context);
        try { if (from.Frame is { IsValid: true } f) return (FrameIdOf(tab, f), from.Url is { Length: > 0 } fu ? fu : f.Url ?? tab.Url); }
        catch { }
        return (0, from.Url is { Length: > 0 } pu ? pu : tab.Url);
    }

    /// <summary>
    /// Cadre d'un monde isolé (script de contenu) : d'abord celui que le moteur DevTools a noté pour ce contexte
    /// (BrowserTab.ContextFrame), sinon l'adresse annoncée par le script (content.hello) rapprochée des cadres du moteur.
    /// </summary>
    static (int FrameId, string Url) ContextFrameOf(BrowserTab tab, int context)
    {
        try
        {
            var known = tab.ContextFrame(context);
            if (known is { Id: >= 0 }) return (known.Id, known.Url);
            if (ContentFrames.TryGetValue((tab.ExtId, context), out var cf) && cf.Url != "")
            {
                if (cf.Top) return (0, cf.Url);
                // Script d'une iframe : le cadre du moteur à la même adresse
                if (tab.Browser is { IsBrowserInitialized: true } wb)
                    foreach (var fr in wb.GetBrowser().GetAllFrames())
                        using (fr)
                            if (fr.IsValid && !fr.IsMain && fr.Url == cf.Url) return (FrameIdOf(tab, fr), cf.Url);
                return (tab.UnmatchedFrameId(context), cf.Url);
            }
            // Sous-cadre que le moteur ne désigne pas (encore) : jamais confondu avec la page (frameId 0)
            if (known != null) return (tab.UnmatchedFrameId(context), known.Url);
        }
        catch { }
        return (0, tab.Url);
    }

    static string Origin(string url)
    {
        // Page d'une extension : son origine est, comme dans Chrome (chrome-extension://id), runtime.getURL('') sans la barre
        // finale. uBlock Origin n'accepte que les ports dont sender.origin vaut cela (popup, tableau de bord privilégiés).
        var m = ExtPageOrigin.Match(url);
        if (m.Success) return m.Value;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : "";
    }
    static readonly Regex ExtPageOrigin = new("^https://" + Regex.Escape(BrowserTab.StartHost) + "/ext/[^/?#]+(?=[/?#]|$)", RegexOptions.IgnoreCase);

    static void SendRuntimeMessage(Endpoint me, ChromeExtension ext, long cb, JsonElement msg, string? toExt = null, bool userScript = false)
    {
        // Vers une autre extension : son runtime.onMessageExternal, si elle accepte les extensions (externally_connectable.ids)
        if (toExt != null && toExt != ext.Id)
        {
            var other = ChromeExtensions.Installed.FirstOrDefault(e => e.Enabled && e.Id == toExt);
            var otherTargets = other != null && AcceptsExtension(other, ext.Id) ? ExtensionPages(other.Id, "runtime.onMessageExternal").ToArray() : Array.Empty<Endpoint>();
            if (otherTargets.Length == 0) { me.Send(new { k = "res", cb, error = NoConnection }); return; }
            Ask(me, cb, otherTargets, msg, SenderOf(me, ext), external: true);
            return;
        }
        // Comme Chrome : un message arrive aux pages de l'extension (arrière-plan, popup, pages en onglet), pas aux scripts de contenu
        var targets = ExtensionPages(ext.Id, userScript ? "runtime.onUserScriptMessage" : "runtime.onMessage").Where(p => !p.Same(me)).ToArray();
        if (targets.Length == 0) { me.Send(new { k = "res", cb, error = NoConnection }); return; }
        Ask(me, cb, targets, msg, SenderOf(me, ext), userScript: userScript);
    }

    /// <summary>externally_connectable.ids : absent → toutes les extensions ; « * » → toutes ; sinon la liste.</summary>
    static bool AcceptsExtension(ChromeExtension target, string fromId)
    {
        try
        {
            using var doc = JsonDocument.Parse(target.ManifestJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("externally_connectable", out var ec) || ec.ValueKind != JsonValueKind.Object) return true;
            if (!ec.TryGetProperty("ids", out var ids) || ids.ValueKind != JsonValueKind.Array) return false;
            return ids.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && (x.GetString() == "*" || x.GetString() == fromId));
        }
        catch { return false; }
    }

    static void Ask(Endpoint asker, long cb, Endpoint[] targets, JsonElement msg, object sender, bool external = false, bool userScript = false)
    {
        var key = "r" + Interlocked.Increment(ref _seq);
        Replies[key] = new PendingReply { Asker = asker, Callback = cb, Targets = targets, Remaining = targets.Length };
        foreach (var t in targets) t.Send(new { k = "msg", ext = t.Ext, msg, sender, reply = key, external, us = userScript });
        // Personne ne répond jamais (page fermée…) : on libère l'attente au bout de 5 minutes
        _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => Engine.OnUi(() =>
        {
            if (Replies.Remove(key, out var pr) && !pr.Done) pr.Asker.Send(new { k = "res", cb = pr.Callback, error = AsyncClosed });
        }));
    }

    /// <summary>Un destinataire (popup fermée, monde isolé détruit) ne répondra plus : on ne l'attend plus.</summary>
    static void ForgetTarget(Func<Endpoint, bool> gone)
    {
        foreach (var (key, pr) in Replies.ToList())
        {
            if (pr.Done) continue;
            // Seuls les destinataires qui n'ont pas encore répondu comptent : ils attendaient une réponse asynchrone
            int n = 0;
            for (int i = 0; i < pr.Targets.Length; i++)
                if (!pr.Counted.Contains(i) && gone(pr.Targets[i])) { pr.Counted.Add(i); n++; }
            if (n == 0) continue;
            pr.Remaining -= n;
            if (pr.Remaining > 0) continue;
            pr.Done = true;
            Replies.Remove(key);
            // Un destinataire avait promis une réponse (return true) puis a disparu : erreur de Chrome pour ce cas
            pr.Asker.Send(new { k = "res", cb = pr.Callback, error = AsyncClosed });
        }
    }

    // Ports : informations d'ouverture (pour essayer le destinataire suivant) et messages en attente d'acceptation
    static readonly Dictionary<string, (string Name, object Sender, bool External)> PortOpen = new();
    static readonly Dictionary<string, List<JsonElement>> PendingPortMessages = new();

    static void QueuePortMessage(string portId, JsonElement msg)
    {
        if (!PendingPortMessages.TryGetValue(portId, out var list)) PendingPortMessages[portId] = list = new List<JsonElement>();
        if (list.Count < 500) list.Add(msg);
    }

    /// <summary>Le destinataire a accepté le port (il écoute onConnect) : les messages en attente partent.</summary>
    static void AcceptPort(string portId)
    {
        if (!PortCandidates.Remove(portId)) return;
        if (!Ports.TryGetValue(portId, out var pair) || pair.B == null) return;
        if (PendingPortMessages.Remove(portId, out var list))
            foreach (var msg in list) pair.B.Send(new { k = "port.msg", ext = pair.B.Ext, port = portId, msg });
    }

    static object TabInfo(BrowserTab t) => new
    {
        id = t.ExtId, index = _main?.ExtIndex(t) ?? 0, windowId = 1, active = t.IsActive, highlighted = t.IsActive, selected = t.IsActive,
        pinned = t.IsPinned, incognito = t.IsPrivate, url = ChromeUrl(t), title = t.Title, status = t.IsLoading ? "loading" : "complete",
        audible = t.IsPlayingAudio, discarded = t.Browser == null && !t.IsActive, autoDiscardable = true, groupId = -1,
        mutedInfo = new { muted = t.IsMuted }, lastAccessed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), frozen = false,
        width = t.Browser != null ? (int)t.Browser.ActualWidth : 0, height = t.Browser != null ? (int)t.Browser.ActualHeight : 0,
        favIconUrl = FavIconOf(t), openerTabId = (int?)null, pendingUrl = (string?)null,
    };

    /// <summary>
    /// Adresse d'onglet vue par les extensions : les pages internes de Plume (nouvel onglet…) apparaissent comme celles de
    /// Chrome (chrome://newtab/, about:blank), jamais comme une adresse vide : les extensions y reconnaissent une page où
    /// elles n'ont pas de script (popup de Grammarly, qui attendait sinon son script de contenu).
    /// </summary>
    static string ChromeUrl(BrowserTab t)
    {
        var u = t.Url;
        if (u != "") return u;
        var raw = t.RawUrl;
        return raw == "" || raw == "about:blank" ? "about:blank" : "chrome://newtab/";
    }

    static object[] QueryTabs(JsonElement q)
    {
        if (_main == null) return Array.Empty<object>();
        IEnumerable<BrowserTab> tabs = _main.ExtTabs();
        if (q.ValueKind == JsonValueKind.Object)
        {
            if ((q.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True) ||
                (q.TryGetProperty("highlighted", out var h) && h.ValueKind == JsonValueKind.True))
                tabs = tabs.Where(t => t.IsActive);
            if (q.TryGetProperty("url", out var u))
            {
                var patterns = u.ValueKind == JsonValueKind.Array ? u.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : new[] { u.GetString() ?? "" };
                var res = patterns.Select(ChromeExtensions.PatternRegex).Where(r => r != null).Select(r => new Regex(r!)).ToArray();
                tabs = tabs.Where(t => res.Any(r => r.IsMatch(t.Url)));
            }
            if (q.TryGetProperty("pinned", out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False) tabs = tabs.Where(t => t.IsPinned == (p.ValueKind == JsonValueKind.True));
            if (q.TryGetProperty("audible", out var au) && au.ValueKind is JsonValueKind.True or JsonValueKind.False) tabs = tabs.Where(t => t.IsPlayingAudio == (au.ValueKind == JsonValueKind.True));
        }
        return tabs.Select(TabInfo).ToArray();
    }

    static async Task ExecuteAsync(ChromeExtension ext, JsonElement tabId, JsonElement func, JsonElement args, JsonElement files,
        Action<object?> ok, Action<string> err, BrowserTab? fromTab, bool mainWorld = false)
    {
        var tab = tabId.ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(tabId.GetInt32()) : fromTab ?? _main?.ExtActiveTab();
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized) { err("Cannot access contents of the page."); return; }
        if (!mainWorld) { await ExecuteIsolatedAsync(ext, tab, func, args, files, ok, err); return; }
        // Monde de la page (« MAIN ») : comme dans Chrome, sans chrome.* ni pont
        try
        {
            var results = new List<object>();
            if (files.ValueKind == JsonValueKind.Array)
                foreach (var f in files.EnumerateArray())
                    if (ReadExtFile(ext, f.GetString()) is { } code)
                    {
                        var r = await tab.Browser.EvaluateScriptAsync("(function(){\n" + code + "\n})()", TimeSpan.FromSeconds(20));
                        results.Add(new { frameId = 0, result = r.Success ? r.Result : null });
                    }
            if (func.ValueKind == JsonValueKind.String)
            {
                var argList = args.ValueKind == JsonValueKind.Array ? args.GetRawText() : "[]";
                var expr = $"(async function(){{try{{var r=await ({func.GetString()}).apply(null,{argList});return JSON.stringify(r===undefined?null:r);}}catch(e){{return JSON.stringify(null);}}}})()";
                var r = await tab.Browser.EvaluateScriptAsPromiseAsync("return " + expr, TimeSpan.FromSeconds(20));
                object? value = null;
                if (r.Success && r.Result is string json) { try { value = JsonSerializer.Deserialize<JsonElement>(json); } catch { } }
                results.Add(new { frameId = 0, result = value });
            }
            ok(results);
        }
        catch (Exception ex) { err(ex.Message); }
    }

    /// <summary>
    /// scripting.executeScript par défaut (monde « ISOLATED ») : dans le monde isolé de l'extension,
    /// avec son chrome.*, invisible pour la page.
    /// </summary>
    static async Task ExecuteIsolatedAsync(ChromeExtension ext, BrowserTab tab, JsonElement func, JsonElement args, JsonElement files,
        Action<object?> ok, Action<string> err)
    {
        try
        {
            using var tree = await tab.DevToolsAsync("Page.getFrameTree");
            var frameId = tree?.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            if (frameId == null) { err("Cannot access contents of the page."); return; }
            using var world = await tab.DevToolsAsync("Page.createIsolatedWorld", new() { ["frameId"] = frameId, ["worldName"] = ChromeExtensions.WorldName(ext) });
            if (world == null || !world.RootElement.TryGetProperty("executionContextId", out var cid)) { err("Cannot access contents of the page."); return; }
            int context = cid.GetInt32();
            // L'API de l'extension dans ce monde (déjà là si ses scripts de contenu y tournent)
            (await tab.EvaluateInContextAsync(context, ChromeExtensions.IsolatedBootstrap(ext)))?.Dispose();
            var results = new List<object>();
            if (files.ValueKind == JsonValueKind.Array)
                foreach (var f in files.EnumerateArray())
                    if (ReadExtFile(ext, f.GetString()) is { } code)
                    {
                        using var r = await tab.EvaluateInContextAsync(context, code);
                        results.Add(new { frameId = 0, result = ResultOf(r) });
                    }
            if (func.ValueKind == JsonValueKind.String)
            {
                var argList = args.ValueKind == JsonValueKind.Array ? args.GetRawText() : "[]";
                var expr = $"(async function(){{try{{var r=await ({func.GetString()}).apply(null,{argList});return JSON.stringify(r===undefined?null:r);}}catch(e){{return JSON.stringify(null);}}}})()";
                using var r = await tab.EvaluateInContextAsync(context, expr, awaitPromise: true);
                object? value = null;
                if (ResultOf(r) is JsonElement { ValueKind: JsonValueKind.String } s) { try { value = JsonSerializer.Deserialize<JsonElement>(s.GetString()!); } catch { } }
                results.Add(new { frameId = 0, result = value });
            }
            ok(results);
        }
        catch (Exception ex) { err(ex.Message); }
    }

    /// <summary>Valeur renvoyée par Runtime.evaluate (returnByValue), ou null.</summary>
    static object? ResultOf(JsonDocument? r)
    {
        try
        {
            if (r != null && r.RootElement.TryGetProperty("result", out var res) && res.TryGetProperty("value", out var v)) return v.Clone();
        }
        catch { }
        return null;
    }

    static string? ReadExtFile(ChromeExtension ext, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(ext.Folder, relative.TrimStart('/')));
            if (!full.StartsWith(Path.GetFullPath(ext.Folder), StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }
        catch { return null; }
    }

    // ───────── Évènements des onglets, transmis aux arrière-plans ─────────

    public static void TabUpdated(BrowserTab tab, bool complete)
    {
        if (Backgrounds.Count == 0 && !AnyAsleep) return;
        var info = TabInfo(tab);
        foreach (var (id, b) in Listening("tabs.onUpdated"))
            Fire(id, "tabs.onUpdated", new object[] { tab.ExtId, new { status = complete ? "complete" : "loading", url = tab.Url }, info }, b);
    }

    public static void TabActivated(BrowserTab tab)
    {
        ActionChanged?.Invoke(); // badge propre à l'onglet
        foreach (var (id, b) in Listening("tabs.onActivated")) Fire(id, "tabs.onActivated", new object[] { new { tabId = tab.ExtId, windowId = 1 } }, b);
    }

    public static void TabRemoved(BrowserTab tab)
    {
        lock (Injected) Injected.RemoveWhere(x => x.Tab == tab.ExtId);
        foreach (var key in IsoContexts.Keys.Where(k => k.Tab == tab.ExtId).ToList()) IsoContexts.Remove(key);
        foreach (var key in ContentFrames.Keys.Where(k => k.Tab == tab.ExtId).ToList()) ContentFrames.Remove(key);
        foreach (var st in ActionState.Values) foreach (var k in st.Keys.Where(k => k.EndsWith("@" + tab.ExtId, StringComparison.Ordinal)).ToList()) st.Remove(k);
        ExtensionFrames.TabClosed(tab.ExtId);
        foreach (var capKey in Captures.Where(cap => cap.Value.Tab == tab).Select(cap => cap.Key).ToList()) Captures.Remove(capKey);
        foreach (var (id, b) in Listening("tabs.onRemoved")) Fire(id, "tabs.onRemoved", new object[] { tab.ExtId, new { windowId = 1, isWindowClosing = false } }, b);
        TabGone(tab);
    }

    static string J(string s) => JsonSerializer.Serialize(s);

    // ───────── Onglets où une extension a injecté du code (scripting.executeScript) ─────────

    static readonly HashSet<(string Ext, int Tab)> Injected = new();

    static bool WasInjected(string extId, BrowserTab tab)
    {
        lock (Injected) return Injected.Contains((extId, tab.ExtId));
    }

    // ───────── chrome.idle : temps écoulé depuis la dernière saisie (clavier, souris) ─────────

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInputInfo info);

    static double IdleSeconds()
    {
        try
        {
            var info = new LastInputInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return 0;
            return unchecked((uint)Environment.TickCount - info.Time) / 1000.0;
        }
        catch { return 0; }
    }

    // ───────── chrome.tabCapture : le son des lecteurs audio/vidéo d'un onglet ─────────
    // Le moteur embarqué n'a pas la capture d'onglet de Chrome. Plume installe dans l'onglet un petit relais
    // (Web Audio) qui coupe le son des lecteurs, comme Chrome pendant une capture, et en garde les échantillons ;
    // la page de l'extension les relève régulièrement (tabCapture.read) et les rejoue dans un MediaStream.
    // Limites : lecteurs <audio>/<video> du cadre principal seulement ; un média d'un autre site sans CORS
    // est copié sans être coupé (captureStream), ou pas du tout. Sans lecture pendant 3 s, l'onglet retrouve son son.

    static readonly string CaptureName = "__plcap_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    static readonly Dictionary<string, (string Ext, BrowserTab Tab)> Captures = new();

    const string CaptureStartScript = """
(async function (N) {
 var S = window[N];
 if (!S) {
  S = { modes: new WeakMap(), q: [], on: false, last: 0, timer: 0 };
  Object.defineProperty(window, N, { value: S, enumerable: false });
  var AC = window.AudioContext || window.webkitAudioContext;
  S.ctx = new AC();
  S.out = S.ctx.createGain(); S.out.connect(S.ctx.destination);
  S.mix = S.ctx.createGain();
  S.bus = S.ctx.createGain(); S.bus.connect(S.out); S.bus.connect(S.mix);
  S.proc = S.ctx.createScriptProcessor(4096, 2, 2);
  S.mix.connect(S.proc); S.proc.connect(S.ctx.destination);
  S.proc.onaudioprocess = function (e) {
   if (!S.on) return;
   var ib = e.inputBuffer, l = ib.getChannelData(0), r = ib.numberOfChannels > 1 ? ib.getChannelData(1) : l, o = new Int16Array(l.length * 2);
   for (var i = 0; i < l.length; i++) { o[2 * i] = Math.max(-1, Math.min(1, l[i])) * 32767; o[2 * i + 1] = Math.max(-1, Math.min(1, r[i])) * 32767; }
   S.q.push(o); if (S.q.length > 150) S.q.shift();
  };
  S.scan = function () {
   var els = document.querySelectorAll('audio,video');
   for (var i = 0; i < els.length; i++) {
    var el = els[i]; if (S.modes.has(el)) continue;
    var src = el.currentSrc || el.src || '', same = !src || /^(blob|data|mediastream):/i.test(src) || el.crossOrigin != null;
    try { if (!same) same = new URL(src, location.href).origin === location.origin; } catch (e) {}
    try {
     if (same) { S.ctx.createMediaElementSource(el).connect(S.bus); S.modes.set(el, 'element'); }
     else if (el.captureStream) { var st = el.captureStream(); if (st.getAudioTracks().length) { S.ctx.createMediaStreamSource(st).connect(S.mix); S.modes.set(el, 'stream'); } }
    } catch (e) {}
   }
  };
  S.stop = function () { S.on = false; S.q = []; S.out.gain.value = 1; clearInterval(S.timer); };
 }
 try { await Promise.race([S.ctx.resume(), new Promise(function (r) { setTimeout(r, 1500); })]); } catch (e) {}
 if (S.ctx.state !== 'running') return JSON.stringify({ error: 'Le son de cet onglet ne peut pas être capturé (lecture audio pas encore autorisée sur la page).' });
 S.scan();
 S.q = []; S.on = true; S.last = Date.now(); S.out.gain.value = 0;
 clearInterval(S.timer);
 S.timer = setInterval(function () { if (Date.now() - S.last > 3000) S.stop(); }, 1000);
 return JSON.stringify({ rate: S.ctx.sampleRate });
})
""";

    const string CaptureReadScript = """
(function (S) {
 if (!S || !S.on) return null;
 S.last = Date.now(); S.scan();
 var q = S.q, n = 0, k = 0; S.q = [];
 for (var i = 0; i < q.length; i++) n += q[i].length;
 var all = new Int16Array(n); for (var j = 0; j < q.length; j++) { all.set(q[j], k); k += q[j].length; }
 var b = new Uint8Array(all.buffer), s = '';
 for (var m = 0; m < b.length; m += 0x8000) s += String.fromCharCode.apply(null, b.subarray(m, m + 0x8000));
 return btoa(s);
})
""";

    static async Task CaptureStartAsync(string extId, JsonElement tabArg, Action<object?> ok, Action<string> err)
    {
        var tab = tabArg.ValueKind == JsonValueKind.Number ? _main?.ExtFindTab(tabArg.GetInt32()) : _main?.ExtActiveTab();
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized || tab.Url.Contains("://" + BrowserTab.StartHost + "/", StringComparison.OrdinalIgnoreCase))
        {
            err("Error starting tab capture");
            return;
        }
        try
        {
            // Avec une activation utilisateur (sinon l'AudioContext de la page reste suspendu : politique de lecture automatique)
            using var rr = await tab.DevToolsAsync("Runtime.evaluate", new()
            {
                ["expression"] = CaptureStartScript + "(" + J(CaptureName) + ")", ["awaitPromise"] = true, ["returnByValue"] = true, ["userGesture"] = true,
            });
            var json = rr != null && rr.RootElement.TryGetProperty("result", out var rres) && rres.TryGetProperty("value", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString() : null;
            if (json == null) { err("Error starting tab capture"); return; }
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var e)) { err(e.GetString() ?? "Error starting tab capture"); return; }
            var rate = doc.RootElement.TryGetProperty("rate", out var re) && re.ValueKind == JsonValueKind.Number ? re.GetDouble() : 48000;
            // Un seul relevé à la fois par onglet
            foreach (var old in Captures.Where(c => c.Value.Tab == tab).Select(c => c.Key).ToList()) Captures.Remove(old);
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            Captures[key] = (extId, tab);
            ok(new { key, rate, tabId = tab.ExtId });
        }
        catch (Exception ex) { err(ex.Message); }
    }

    static async Task CaptureReadAsync(string extId, string key, Action<object?> ok, Action<string> err)
    {
        if (!Captures.TryGetValue(key, out var c) || c.Ext != extId) { err("Capture stopped"); return; }
        var browser = c.Tab.Browser;
        if (browser == null || !browser.IsBrowserInitialized) { Captures.Remove(key); err("Capture stopped"); return; }
        try
        {
            var r = await browser.EvaluateScriptAsync(CaptureReadScript + "(window[" + J(CaptureName) + "])", TimeSpan.FromSeconds(5));
            if (!r.Success) { err("Capture stopped"); return; }
            if (r.Result is string b64) ok(b64);
            else { Captures.Remove(key); err("Capture stopped"); }
        }
        catch (Exception ex) { err(ex.Message); }
    }

    static void CaptureStop(string extId, string key)
    {
        if (!Captures.TryGetValue(key, out var c) || c.Ext != extId) return;
        Captures.Remove(key);
        var browser = c.Tab.Browser;
        if (browser != null && browser.IsBrowserInitialized)
            Engine.Run(browser, "(function(S){if(S&&S.stop)S.stop();})(window[" + J(CaptureName) + "])");
    }

    // ───────── chrome.storage : un fichier JSON par extension ─────────

    static class Storage
    {
        static readonly Dictionary<string, JsonObject> Cache = new();
        static readonly Dictionary<string, JsonObject> Session = new();
        static string FileOf(string ext) => Path.Combine(Settings.Folder, "extdata", ext + ".json");

        static JsonObject Area(string ext, string area)
        {
            if (area == "session")
            {
                if (!Session.TryGetValue(ext, out var s)) Session[ext] = s = new JsonObject();
                return s;
            }
            if (!Cache.TryGetValue(ext, out var root))
            {
                root = new JsonObject();
                try { if (File.Exists(FileOf(ext)) && JsonNode.Parse(File.ReadAllText(FileOf(ext))) is JsonObject o) root = o; } catch { }
                Cache[ext] = root;
            }
            var key = area == "sync" ? "sync" : "local";
            if (root[key] is not JsonObject a) root[key] = a = new JsonObject();
            return a;
        }

        static readonly HashSet<string> Dirty = new();
        static System.Windows.Threading.DispatcherTimer? _saveTimer;
        static readonly object WriteLock = new();

        /// <summary>
        /// Écriture regroupée : au plus une fois par seconde et par extension, le fichier écrit hors du fil de l'interface
        /// (uBlock Origin range plusieurs Mo de listes compilées dans storage.local, en plusieurs fois).
        /// </summary>
        static void Save(string ext)
        {
            Dirty.Add(ext);
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _saveTimer.Tick += (_, _) => { _saveTimer!.Stop(); Flush(); };
                if (Application.Current != null) Application.Current.Exit += (_, _) => Flush(sync: true);
            }
            if (!_saveTimer.IsEnabled) _saveTimer.Start();
        }

        /// <summary>Écrit les fichiers en attente (à la fermeture de Plume : tout de suite).</summary>
        public static void Flush(bool sync = false)
        {
            foreach (var ext in Dirty.ToList())
            {
                Dirty.Remove(ext);
                if (!Cache.TryGetValue(ext, out var root)) continue;
                string json;
                try { json = root.ToJsonString(); } catch { continue; }
                var file = FileOf(ext);
                void Write()
                {
                    lock (WriteLock)
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                            var tmp = file + ".tmp";
                            File.WriteAllText(tmp, json);
                            File.Move(tmp, file, true);
                        }
                        catch { }
                }
                if (sync) Write(); else _ = Task.Run(Write);
            }
        }

        /// <summary>Parties de l'extension qui écoutent storage.onChanged (inscrites par l'API au premier écouteur).</summary>
        static readonly Dictionary<(ChromiumWebBrowser Browser, int Context, string Frame), Endpoint> Watchers = new();

        public static void Watch(Endpoint me, IFrame? frame)
        {
            string fid = "";
            try { if (frame is { IsValid: true }) fid = frame.Identifier ?? ""; } catch { }
            if (Watchers.Count > 2000) Prune();
            Watchers[(me.Browser, me.Context, fid + "|" + me.Ext)] = me;
        }

        static void Prune()
        {
            foreach (var (k, ep) in Watchers.ToList())
            {
                bool dead = ep.Browser.IsDisposed || (ep.Frame != null && !ep.Frame.IsValid) ||
                            (ep.Context != 0 && ep.Tab != null && !(IsoContexts.TryGetValue((ep.Tab.ExtId, ep.Ext), out var set) && set.Contains(ep.Context)));
                if (dead) Watchers.Remove(k);
            }
        }

        /// <summary>storage.*.getBytesInUse : taille JSON des valeurs (toutes, ou celles des clés demandées).</summary>
        public static long Bytes(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            IEnumerable<string> names = keys.ValueKind switch
            {
                JsonValueKind.String => new[] { keys.GetString()! },
                JsonValueKind.Array => keys.EnumerateArray().Select(x => x.GetString()).OfType<string>(),
                _ => a.Select(p => p.Key).ToList(),
            };
            long total = 0;
            foreach (var k in names)
                if (a.TryGetPropertyValue(k, out var v)) total += Encoding.UTF8.GetByteCount(k) + (v == null ? 4 : Encoding.UTF8.GetByteCount(v.ToJsonString()));
            return total;
        }

        public static JsonObject Get(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            var result = new JsonObject();
            switch (keys.ValueKind)
            {
                case JsonValueKind.Undefined:
                case JsonValueKind.Null:
                    foreach (var (k, v) in a) result[k] = v?.DeepClone();
                    break;
                case JsonValueKind.String:
                    if (a.TryGetPropertyValue(keys.GetString()!, out var one)) result[keys.GetString()!] = one?.DeepClone();
                    break;
                case JsonValueKind.Array:
                    foreach (var k in keys.EnumerateArray().Select(x => x.GetString()).OfType<string>())
                        if (a.TryGetPropertyValue(k, out var v)) result[k] = v?.DeepClone();
                    break;
                case JsonValueKind.Object:
                    foreach (var p in keys.EnumerateObject())
                        result[p.Name] = a.TryGetPropertyValue(p.Name, out var v) ? v?.DeepClone() : JsonNode.Parse(p.Value.GetRawText());
                    break;
            }
            return result;
        }

        public static void Set(string ext, string area, JsonElement items)
        {
            if (items.ValueKind != JsonValueKind.Object) return;
            var a = Area(ext, area);
            var changes = new JsonObject();
            // Personne n'écoute : pas de copie des anciennes et nouvelles valeurs
            bool track = Watchers.Values.Any(w => w.Ext == ext) || Sleeper(ext, area);
            foreach (var p in items.EnumerateObject())
            {
                if (!track) { a[p.Name] = JsonNode.Parse(p.Value.GetRawText()); continue; }
                var old = a.TryGetPropertyValue(p.Name, out var o) ? o?.DeepClone() : null;
                var nv = JsonNode.Parse(p.Value.GetRawText());
                a[p.Name] = nv;
                // Comme Chrome : valeur identique, pas d'évènement. Sinon une extension qui réécrit dans son onChanged
                // (Adobe Acrobat) tourne en boucle : des milliers d'écritures et de messages, jusqu'au plantage de Plume
                if (old != null && nv != null && old.ToJsonString() == nv.ToJsonString()) continue;
                var change = new JsonObject { ["newValue"] = nv?.DeepClone() };
                if (old != null) change["oldValue"] = old;
                changes[p.Name] = change;
            }
            Done(ext, area, changes);
        }

        public static void Remove(string ext, string area, JsonElement keys)
        {
            var a = Area(ext, area);
            var list = keys.ValueKind == JsonValueKind.Array ? keys.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray()
                     : keys.ValueKind == JsonValueKind.String ? new[] { keys.GetString()! } : Array.Empty<string>();
            var changes = new JsonObject();
            foreach (var k in list)
                if (a.Remove(k, out var old)) changes[k] = new JsonObject { ["oldValue"] = old };
            Done(ext, area, changes);
        }

        public static void Clear(string ext, string area)
        {
            var a = Area(ext, area);
            var changes = new JsonObject();
            foreach (var k in a.Select(p => p.Key).ToList())
                if (a.Remove(k, out var old)) changes[k] = new JsonObject { ["oldValue"] = old };
            Done(ext, area, changes);
        }

        /// <summary>L'arrière-plan endormi (ou en cours de réveil) écoute les changements de cette zone.</summary>
        static bool Sleeper(string ext, string area) => Listens(ext, "storage.onChanged") || Listens(ext, "storage." + area + ".onChanged");

        static void Done(string ext, string area, JsonObject changes)
        {
            if (area != "session") Save(ext);
            if (changes.Count == 0) return;
            // Seules les parties de l'extension qui écoutent l'apprennent (pages, popup, cadres, mondes isolés des onglets) :
            // les changements peuvent peser plusieurs Mo (listes de filtres de uBlock Origin)
            Prune();
            var targets = Watchers.Values.Where(w => w.Ext == ext).ToList();
            if (Sleeper(ext, area) && (BackgroundFor(ext, "storage.onChanged") ?? BackgroundFor(ext, "storage." + area + ".onChanged")) is { } woken)
            {
                targets.RemoveAll(t => t.Browser == woken);
                targets.Add(new Endpoint(woken, null, ext, "bg", null));
            }
            if (targets.Count == 0) return;
            var json = changes.ToJsonString();
            var payloadArgs = new object[] { JsonSerializer.Deserialize<JsonElement>(json), area };
            var areaArgs = new object[] { JsonSerializer.Deserialize<JsonElement>(json) };
            foreach (var ep in targets)
            {
                ep.Send(new { k = "event", ext, name = "storage.onChanged", args = payloadArgs });
                ep.Send(new { k = "event", ext, name = "storage." + area + ".onChanged", args = areaArgs });
            }
        }
    }
}
