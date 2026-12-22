using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// chrome.webRequest pour les extensions (uBlock Origin complet, Privacy Badger, AdGuard MV2…), relié au vrai réseau du moteur :
///  • les écouteurs s'inscrivent ici avec leur filtre (adresses, types, onglet) ;
///  • chaque requête d'onglet qui les concerne leur est envoyée (fil réseau du moteur, sans passer par l'interface) ;
///  • onBeforeRequest / onBeforeSendHeaders « blocking » : la requête attend la réponse de l'arrière-plan
///    (CefReturnValue.ContinueAsync, jamais le fil réseau bloqué) puis Plume l'annule, la redirige ou change ses en-têtes ;
///    les trois évènements de la phase de requête font un seul aller-retour ; sans réponse au bout de <see cref="TimeoutMs"/>, la requête part ;
///  • onSendHeaders, onBeforeRedirect, onResponseStarted, onHeadersReceived, onCompleted, onErrorOccurred : envoyés par lots.
/// Limite : le moteur ne permet pas de réécrire les en-têtes d'une réponse (onHeadersReceived est seulement informatif).
/// </summary>
public static class WebRequest
{
    /// <summary>Attente maximale d'une réponse bloquante (arrière-plan occupé, planté) avant de laisser passer la requête.</summary>
    const int TimeoutMs = 1500;

    sealed class Listener
    {
        public required string Ext, Lid, Event;
        public required ChromiumWebBrowser Owner;
        public required IBrowser Browser;
        public Regex? Urls;               // null : toutes les adresses
        public HashSet<string>? Types;    // null : tous les types
        public int TabId = -1;            // -1 : tous les onglets
        public bool Blocking, RequestHeaders, ResponseHeaders;
        public Regex? Hosts;              // permissions d'hôtes de l'extension (null : toutes)

        public bool Matches(string url, string type, int tabId) =>
            (TabId < 0 || TabId == tabId) && (Types == null || Types.Contains(type)) &&
            (Urls == null || Urls.IsMatch(url)) && (Hosts == null || Hosts.IsMatch(url));
    }

    static Listener[] _all = Array.Empty<Listener>();
    static readonly object Gate = new();

    /// <summary>Une extension écoute le réseau : sinon aucun coût pour les requêtes.</summary>
    public static bool Active => Volatile.Read(ref _all).Length > 0;
    /// <summary>L'extension filtre les requêtes en ce moment (écouteur bloquant inscrit).</summary>
    public static bool Blocks(string extId) { foreach (var l in Volatile.Read(ref _all)) if (l.Blocking && l.Ext == extId && !l.Owner.IsDisposed) return true; return false; }

    // ───────── Inscription des écouteurs (fil de l'interface, depuis ExtensionHost) ─────────

    /// <summary>Opérations « webRequest.* » d'une page d'extension.</summary>
    internal static void Handle(ChromeExtension ext, ChromiumWebBrowser source, string op, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        switch (op)
        {
            case "webRequest.add":
            {
                var perms = ExtensionPermissions.Of(ext);
                if (!perms.Has("webRequest")) { err("You do not have permission to use 'webRequest'."); return; }
                IBrowser? browser = null;
                try { browser = source.GetBrowser(); } catch { }
                if (browser == null) { err("Arrière-plan indisponible."); return; }
                var ev = Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString()! : "";
                var lid = Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString()! : "";
                if (ev == "" || lid == "") { err("Écouteur invalide."); return; }
                var filter = Arg(2);
                var spec = Arg(3).ValueKind == JsonValueKind.Array ? Arg(3).EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet() : new HashSet<string>();
                var l = new Listener
                {
                    Ext = ext.Id, Lid = lid, Event = ev, Owner = source, Browser = browser,
                    Urls = filter.ValueKind == JsonValueKind.Object && filter.TryGetProperty("urls", out var u) && u.ValueKind == JsonValueKind.Array
                        ? PatternsRegex(u.EnumerateArray().Select(x => x.GetString() ?? "")) : null,
                    Types = filter.ValueKind == JsonValueKind.Object && filter.TryGetProperty("types", out var t) && t.ValueKind == JsonValueKind.Array
                        ? t.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet() : null,
                    TabId = filter.ValueKind == JsonValueKind.Object && filter.TryGetProperty("tabId", out var tb) && tb.TryGetInt32(out var tid) ? tid : -1,
                    // « blocking » : seulement avec la permission webRequestBlocking, comme dans Chrome
                    Blocking = spec.Contains("blocking") && perms.Has("webRequestBlocking") && (ev == "onBeforeRequest" || ev == "onBeforeSendHeaders"),
                    RequestHeaders = spec.Contains("requestHeaders"),
                    ResponseHeaders = spec.Contains("responseHeaders"),
                    Hosts = perms.Hosts,
                };
                lock (Gate) _all = _all.Where(x => !(x.Ext == ext.Id && x.Lid == lid)).Append(l).ToArray();
                ok(null);
                // onAuthRequired : les demandes d'identifiants mises en attente (proxy restauré au démarrage) peuvent partir
                if (ev == "onAuthRequired") ExtensionNet.AuthListenerAdded(ext.Id);
                return;
            }
            case "webRequest.remove":
            {
                var lid = Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() : null;
                lock (Gate) _all = _all.Where(x => !(x.Ext == ext.Id && x.Lid == lid)).ToArray();
                ok(null);
                return;
            }
        }
        err("Opération inconnue.");
    }

    /// <summary>
    /// webRequest.onAuthRequired (voir ExtensionNet.GetAuthCredentials) : écouteurs de chaque extension concernés par une demande
    /// d'identifiants, inscrits depuis l'arrière-plan. Le moteur ne donne que l'origine et pas le type de la requête : le filtre
    /// d'adresses et d'onglet s'applique, pas celui des types ; un proxy concerne toutes les adresses (pas de permission d'hôte).
    /// </summary>
    internal static Dictionary<string, List<string>> AuthListeners(string url, int tabId, bool isProxy)
    {
        var res = new Dictionary<string, List<string>>();
        // Origine seule (« https://hôte:port ») : un chemin « / » pour que les motifs « https://*.x.com/* » s'appliquent
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath == "/" && !url.EndsWith('/')) url += "/";
        foreach (var l in Volatile.Read(ref _all))
        {
            if (l.Event != "onAuthRequired" || l.Owner.IsDisposed) continue;
            if (!ExtensionFrames.IsBackground(l.Ext, l.Owner)) continue;
            if (l.TabId >= 0 && l.TabId != tabId) continue;
            if (l.Urls != null && !(url != "" && l.Urls.IsMatch(url))) continue;
            if (!isProxy && l.Hosts != null && !l.Hosts.IsMatch(url)) continue;
            if (!res.TryGetValue(l.Ext, out var lids)) res[l.Ext] = lids = new List<string>();
            lids.Add(l.Lid);
        }
        return res;
    }

    /// <summary>Page de l'extension fermée ou plantée : ses écouteurs disparaissent.</summary>
    internal static void Drop(ChromiumWebBrowser owner)
    {
        lock (Gate) _all = _all.Where(x => x.Owner != owner).ToArray();
    }

    /// <summary>L'arrière-plan de l'extension a été fermé ou rechargé : ses écouteurs disparaissent.</summary>
    public static void Forget(string extId)
    {
        lock (Gate) _all = _all.Where(x => x.Ext != extId).ToArray();
        foreach (var k in Outboxes.Keys.Where(k => k.StartsWith(extId + "|", StringComparison.Ordinal)).ToList()) Outboxes.TryRemove(k, out _);
    }

    /// <summary>Motifs d'adresses (« *://*/* », « &lt;all_urls&gt; »…) → une seule expression régulière.</summary>
    internal static Regex? PatternsRegex(IEnumerable<string> patterns)
    {
        var parts = new List<string>();
        foreach (var p in patterns)
        {
            if (p == "<all_urls>" || p == "*://*/*") return null;
            var re = p switch
            {
                // Pour webRequest, « * » couvre aussi les WebSockets
                _ when p.StartsWith("*://", StringComparison.Ordinal) => ChromeExtensions.PatternRegex(p)?.Replace("^https?://", "^(https?|wss?)://"),
                _ => ChromeExtensions.PatternRegex(p),
            };
            if (re != null) parts.Add("(?:" + re + ")");
        }
        // Aucun motif valable : rien ne correspond (comme Chrome, qui refuserait le filtre)
        if (parts.Count == 0) return new Regex("(?!)");
        return new Regex(string.Join("|", parts), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    // ───────── Requêtes des onglets (fil réseau du moteur) ─────────

    sealed class Group
    {
        public required string Ext;
        public required IBrowser Browser;
        public List<string>? B, S, N;
        public bool Blocking;
    }

    sealed class Pending
    {
        public required long Id;
        public required IRequest Request;
        public required IRequestCallback Callback;
        public required HashSet<string> Waiting;
        public required string Type;
        public Action? Blocked;
        public bool Cancel;
        public string? Redirect;
        public List<(string Name, string Value)>? Headers;
        public int Done;
        public Timer? Timer;
    }

    static readonly ConcurrentDictionary<long, Pending> Waiting = new();
    static long _seq;
    /// <summary>Compteurs (banc de test) : requêtes envoyées aux écouteurs, en attente d'une décision, réponses, annulations, délais dépassés.</summary>
    static long _statSent, _statBlocking, _statReplies, _statCancels, _statRedirects, _statTimeouts;
    static readonly ConcurrentQueue<(long N, string Host, string Action)> _decisions = new();
    static long _decisionSeq;
    internal static long SelfTestDecisionCount() => Interlocked.Read(ref _decisionSeq);
    internal static List<(string Host, string Action)> SelfTestDecisionsSince(long n) => _decisions.Where(d => d.N > n).Select(d => (d.Host, d.Action)).ToList();
    static void NoteDecision(IRequest r, string action)
    {
        if (!App.SelfTestMode) return;
        try { var host = new Uri(r.Url).Host; _decisions.Enqueue((Interlocked.Increment(ref _decisionSeq), host, action)); while (_decisions.Count > 2000) _decisions.TryDequeue(out _); } catch { }
    }
    internal static string SelfTestStats() =>
        $"envoyées {Interlocked.Read(ref _statSent)}, bloquantes {Interlocked.Read(ref _statBlocking)}, réponses {Interlocked.Read(ref _statReplies)}, " +
        $"annulées {Interlocked.Read(ref _statCancels)}, redirigées {Interlocked.Read(ref _statRedirects)}, sans réponse à temps {Interlocked.Read(ref _statTimeouts)}, écouteurs {Volatile.Read(ref _all).Length}";
    /// <summary>Requêtes annulées par une extension (signalées net::ERR_BLOCKED_BY_CLIENT dans onErrorOccurred).</summary>
    static readonly ConcurrentDictionary<ulong, byte> Cancelled = new();
    /// <summary>Réponses servies à la place du réseau (redirection vers data: ou vers un fichier de l'extension).</summary>
    static readonly ConcurrentDictionary<ulong, (byte[] Data, string Mime)> Substitutes = new();

    /// <summary>
    /// onBeforeRequest / onBeforeSendHeaders / onSendHeaders d'une requête d'onglet. Renvoie null si aucune extension
    /// n'attend de décision (la requête continue tout de suite), sinon ContinueAsync : le rappel sera appelé plus tard.
    /// </summary>
    internal static CefReturnValue? OnBeforeResourceLoad(IBrowser browser, IFrame? frame, IRequest request, IRequestCallback callback, int tabId, Action? blocked)
    {
        var all = Volatile.Read(ref _all);
        if (all.Length == 0) return null;
        var url = request.Url ?? "";
        if (!IsWeb(url) || IsPlume(url)) return null;
        var type = TypeOf(request.ResourceType);
        Dictionary<string, Group>? groups = null;
        bool blocking = false, headers = false;
        foreach (var l in all)
        {
            if (l.Event != "onBeforeRequest" && l.Event != "onBeforeSendHeaders" && l.Event != "onSendHeaders") continue;
            if (!l.Matches(url, type, tabId)) continue;
            // Page de l'extension fermée (popup) : ses écouteurs partent avec elle
            if (l.Owner.IsDisposed) { Drop(l.Owner); continue; }
            groups ??= new();
            if (!groups.TryGetValue(l.Ext, out var g)) groups[l.Ext] = g = new Group { Ext = l.Ext, Browser = l.Browser };
            switch (l.Event)
            {
                case "onBeforeRequest": (g.B ??= new()).Add(l.Lid); break;
                case "onBeforeSendHeaders": (g.S ??= new()).Add(l.Lid); headers = true; break;
                default: (g.N ??= new()).Add(l.Lid); headers = true; break;
            }
            if (l.Blocking) { g.Blocking = true; blocking = true; }
        }
        if (groups == null) return null;

        var details = Details(browser, frame, request, tabId, type, null, null);
        string? hdrs = headers ? HeadersJson(request.Headers) : null;
        Interlocked.Increment(ref _statSent);
        if (blocking) Interlocked.Increment(ref _statBlocking);
        if (!blocking)
        {
            foreach (var g in groups.Values) Post(g.Ext, g.Browser, PhaseMessage(g, 0, details, hdrs), false);
            return null;
        }
        var p = new Pending
        {
            Id = Interlocked.Increment(ref _seq), Request = request, Callback = callback, Type = type, Blocked = blocked,
            Waiting = groups.Values.Where(g => g.Blocking).Select(g => g.Ext).ToHashSet(),
        };
        Waiting[p.Id] = p;
        p.Timer = new Timer(_ => Finish(p), null, TimeoutMs, Timeout.Infinite);
        foreach (var g in groups.Values) Post(g.Ext, g.Browser, PhaseMessage(g, g.Blocking ? p.Id : 0, details, hdrs), g.Blocking);
        return CefReturnValue.ContinueAsync;
    }

    static string PhaseMessage(Group g, long id, string details, string? hdrs)
    {
        var sb = new StringBuilder(details.Length + 200);
        sb.Append("{\"k\":\"wr\",\"t\":\"q\",\"ext\":").Append(JsonSerializer.Serialize(g.Ext)).Append(",\"id\":").Append(id);
        if (g.B != null) sb.Append(",\"b\":").Append(JsonSerializer.Serialize(g.B));
        if (g.S != null) sb.Append(",\"s\":").Append(JsonSerializer.Serialize(g.S));
        if (g.N != null) sb.Append(",\"n\":").Append(JsonSerializer.Serialize(g.N));
        if (hdrs != null && (g.S != null || g.N != null)) sb.Append(",\"h\":").Append(hdrs);
        sb.Append(",\"d\":").Append(details).Append('}');
        return sb.ToString();
    }

    /// <summary>
    /// Réponse « wr.r » d'un arrière-plan (fil du moteur, appelée avant tout passage par l'interface pour aller vite).
    /// Renvoie true si le message était une réponse webRequest (traitée ou ignorée).
    /// </summary>
    public static bool TryReply(ChromiumWebBrowser source, string text)
    {
        if (!text.Contains("\"op\":\"wr.r\"", StringComparison.Ordinal) || !text.StartsWith("{\"p\":\"plx\"", StringComparison.Ordinal)) return false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var m = doc.RootElement;
            if (m.GetProperty("t").GetString() != ExtensionHost.Token || m.GetProperty("op").GetString() != "wr.r") return true;
            var ext = m.GetProperty("ext").GetString() ?? "";
            // Seul l'arrière-plan qui a inscrit les écouteurs peut répondre pour cette extension
            if (!Volatile.Read(ref _all).Any(l => l.Ext == ext && l.Owner == source)) return true;
            var a = m.GetProperty("a");
            if (a.GetArrayLength() < 2 || !a[0].TryGetInt64(out var id) || !Waiting.TryGetValue(id, out var p)) return true;
            var r = a[1];
            Interlocked.Increment(ref _statReplies);
            bool done;
            lock (p)
            {
                if (!p.Waiting.Remove(ext)) return true;
                if (r.ValueKind == JsonValueKind.Object)
                {
                    if (r.TryGetProperty("cancel", out var c) && c.ValueKind == JsonValueKind.True) p.Cancel = true;
                    else if (r.TryGetProperty("redirectUrl", out var ru) && ru.ValueKind == JsonValueKind.String && p.Redirect == null) p.Redirect = ru.GetString();
                    else if (r.TryGetProperty("requestHeaders", out var rh) && rh.ValueKind == JsonValueKind.Array)
                        p.Headers = rh.EnumerateArray().Where(h => h.ValueKind == JsonValueKind.Object && h.TryGetProperty("name", out _))
                            .Select(h => (h.GetProperty("name").GetString() ?? "", h.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : ""))
                            .Where(h => h.Item1 != "").ToList();
                }
                done = p.Waiting.Count == 0 || p.Cancel;
            }
            if (done) Finish(p);
        }
        catch { }
        return true;
    }

    /// <summary>Applique la décision (ou laisse passer, après le délai) et relance la requête — une seule fois.</summary>
    static void Finish(Pending p)
    {
        if (Interlocked.Exchange(ref p.Done, 1) == 1) return;
        Waiting.TryRemove(p.Id, out _);
        lock (p)
        {
            if (p.Cancel) { Interlocked.Increment(ref _statCancels); NoteDecision(p.Request, "annulée"); }
            else if (!string.IsNullOrEmpty(p.Redirect)) { Interlocked.Increment(ref _statRedirects); NoteDecision(p.Request, "redirigée"); }
            else if (p.Waiting.Count > 0) Interlocked.Increment(ref _statTimeouts);
        }
        try { p.Timer?.Dispose(); } catch { }
        var cb = p.Callback;
        bool allow = true;
        try
        {
            if (cb.IsDisposed || p.Request.IsDisposed) return;
            lock (p)
            {
                if (p.Cancel)
                {
                    allow = false;
                    if (Cancelled.Count > 4000) Cancelled.Clear();
                    Cancelled[p.Request.Identifier] = 1;
                }
                else if (!string.IsNullOrEmpty(p.Redirect)) Redirect(p, p.Redirect!);
                else if (p.Headers != null)
                {
                    var nvc = new NameValueCollection();
                    foreach (var (n, v) in p.Headers) nvc.Add(n, v);
                    p.Request.Headers = nvc;
                }
            }
        }
        catch { allow = true; }
        try
        {
            if (!allow) p.Blocked?.Invoke();
            if (!cb.IsDisposed) using (cb) cb.Continue(allow);
        }
        catch { }
    }

    /// <summary>
    /// Redirection demandée par une extension. Ressource (script, image…) vers data: ou vers un fichier de l'extension
    /// (ressources « neutralisées » de uBlock Origin) : servie directement, avec CORS ouvert, sans changer d'adresse.
    /// Sinon la requête change d'adresse (une page d'extension visée par la page principale peut alors s'ouvrir).
    /// </summary>
    static void Redirect(Pending p, string target)
    {
        bool frameNav = p.Type == "main_frame" || p.Type == "sub_frame";
        if (!frameNav)
        {
            var sub = target.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? DecodeDataUrl(target) : IsPlume(target) ? ExtensionFile(target) : null;
            if (sub != null)
            {
                if (Substitutes.Count > 2000) Substitutes.Clear();
                Substitutes[p.Request.Identifier] = sub.Value;
                return;
            }
        }
        if (p.Type == "main_frame" && IsPlume(target)) DeclarativeNetRequest.AllowRedirectTarget(target);
        p.Request.Url = target;
    }

    /// <summary>Réponse à servir à la place du réseau pour cette requête (voir Redirect), ou null.</summary>
    internal static IResourceHandler? Substitute(IRequest request)
    {
        if (Substitutes.IsEmpty || !Substitutes.TryRemove(request.Identifier, out var s)) return null;
        var h = new ResourceHandler(s.Mime, new MemoryStream(s.Data), true);
        h.Headers["Access-Control-Allow-Origin"] = "*";
        h.Headers["Cache-Control"] = "no-store";
        return h;
    }

    static (byte[], string)? DecodeDataUrl(string url)
    {
        try
        {
            int comma = url.IndexOf(',');
            if (comma < 0) return null;
            var meta = url[5..comma];
            var body = url[(comma + 1)..];
            bool b64 = meta.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
            var mime = (b64 ? meta[..^7] : meta).Split(';')[0];
            var data = b64 ? Convert.FromBase64String(Uri.UnescapeDataString(body)) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            return (data, mime == "" ? "text/plain" : mime);
        }
        catch { return null; }
    }

    /// <summary>https://plume.local/ext/&lt;dossier&gt;/chemin → contenu du fichier de l'extension.</summary>
    static (byte[], string)? ExtensionFile(string url)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.AbsolutePath.StartsWith("/ext/", StringComparison.Ordinal)) return null;
            var rel = Uri.UnescapeDataString(u.AbsolutePath["/ext/".Length..]);
            var root = Path.GetFullPath(ChromeExtensions.Folder);
            var full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
            var ext = Path.GetExtension(full).TrimStart('.');
            var mime = ext.ToLowerInvariant() switch
            {
                "js" or "mjs" => "text/javascript",
                "css" => "text/css",
                "json" => "application/json",
                "html" or "htm" => "text/html",
                "txt" => "text/plain",
                "xml" => "text/xml",
                _ => Cef.GetMimeType(ext) is { Length: > 0 } mt ? mt : "application/octet-stream",
            };
            return (File.ReadAllBytes(full), mime);
        }
        catch { return null; }
    }

    // ───────── Évènements de la réponse (informatifs) ─────────

    internal static void OnRedirect(IBrowser browser, IFrame? frame, IRequest request, IResponse response, string newUrl, int tabId) =>
        Notify("onBeforeRedirect", browser, frame, request, response, tabId, newUrl);

    internal static void OnResponse(IBrowser browser, IFrame? frame, IRequest request, IResponse response, int tabId)
    {
        Notify("onHeadersReceived", browser, frame, request, response, tabId, null);
        Notify("onResponseStarted", browser, frame, request, response, tabId, null);
    }

    internal static void OnComplete(IBrowser browser, IFrame? frame, IRequest request, IResponse response, UrlRequestStatus status, int tabId)
    {
        bool blocked = Cancelled.TryRemove(request.Identifier, out _);
        if (status == UrlRequestStatus.Success) Notify("onCompleted", browser, frame, request, response, tabId, null);
        else Notify("onErrorOccurred", browser, frame, request, response, tabId, null,
            blocked ? "net::ERR_BLOCKED_BY_CLIENT" : NetError(response.ErrorCode, status));
    }

    static string NetError(CefErrorCode code, UrlRequestStatus status)
    {
        if (code == CefErrorCode.None) return status == UrlRequestStatus.Canceled ? "net::ERR_ABORTED" : "net::ERR_FAILED";
        var name = code.ToString();
        return "net::ERR_" + Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", "_$1").ToUpperInvariant();
    }

    static void Notify(string ev, IBrowser browser, IFrame? frame, IRequest request, IResponse? response, int tabId, string? redirect, string? error = null)
    {
        var all = Volatile.Read(ref _all);
        if (all.Length == 0) return;
        string url, type;
        try { url = request.Url ?? ""; type = TypeOf(request.ResourceType); } catch { return; }
        if (!IsWeb(url) || IsPlume(url)) return;
        Dictionary<string, (IBrowser Browser, List<string> Lids, bool Headers)>? hit = null;
        foreach (var l in all)
        {
            if (l.Event != ev || !l.Matches(url, type, tabId)) continue;
            if (l.Owner.IsDisposed) { Drop(l.Owner); continue; }
            hit ??= new();
            if (!hit.TryGetValue(l.Ext, out var h)) h = (l.Browser, new List<string>(), false);
            h.Lids.Add(l.Lid);
            h.Headers |= l.ResponseHeaders;
            hit[l.Ext] = h;
        }
        if (hit == null) return;
        string? plain = null, withHeaders = null;
        foreach (var (ext, h) in hit)
        {
            string d;
            if (h.Headers) d = withHeaders ??= Details(browser, frame, request, tabId, type, response, redirect, error, true);
            else d = plain ??= Details(browser, frame, request, tabId, type, response, redirect, error, false);
            Post(ext, h.Browser, "{\"k\":\"wr\",\"t\":\"e\",\"ext\":" + JsonSerializer.Serialize(ext) + ",\"l\":" + JsonSerializer.Serialize(h.Lids) + ",\"d\":" + d + "}", false);
        }
    }

    // ───────── Détails d'une requête, comme ceux de Chrome ─────────

    static string Details(IBrowser browser, IFrame? frame, IRequest request, int tabId, string type, IResponse? response, string? redirect,
        string? error = null, bool responseHeaders = false)
    {
        var buf = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartObject();
            w.WriteString("requestId", request.Identifier.ToString());
            w.WriteString("url", request.Url ?? "");
            w.WriteString("method", request.Method ?? "GET");
            int frameId, parentFrameId;
            string? initiator;
            if (type == "main_frame")
            {
                frameId = 0; parentFrameId = -1;
                initiator = Origin(request.ReferrerUrl);
            }
            else
            {
                if (type == "sub_frame" && frame != null && SafeIsMain(frame))
                {
                    // Le moteur a donné le cadre parent : identifiant à part pour ce nouveau cadre
                    frameId = FrameIds.Synthetic(tabId); parentFrameId = 0;
                }
                else
                {
                    frameId = FrameIds.Of(tabId, frame);
                    parentFrameId = FrameIds.ParentOf(tabId, frame);
                    if (frameId < 0) frameId = 0;
                }
                initiator = Origin(DocumentUrl(browser, frame, type));
            }
            w.WriteNumber("frameId", frameId);
            w.WriteNumber("parentFrameId", parentFrameId);
            w.WriteNumber("tabId", tabId);
            w.WriteString("type", type);
            w.WriteString("frameType", frameId == 0 ? "outermost_frame" : "sub_frame");
            w.WriteString("documentLifecycle", "active");
            if (initiator != null) w.WriteString("initiator", initiator);
            w.WriteNumber("timeStamp", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (response != null)
            {
                int status = 0;
                string statusText = "";
                try { status = response.StatusCode; statusText = response.StatusText ?? ""; } catch { }
                w.WriteNumber("statusCode", status);
                w.WriteString("statusLine", "HTTP/1.1 " + status + (statusText != "" ? " " + statusText : ""));
                w.WriteBoolean("fromCache", false);
                if (responseHeaders)
                {
                    w.WritePropertyName("responseHeaders");
                    WriteHeaders(w, SafeHeaders(response));
                }
            }
            if (redirect != null) w.WriteString("redirectUrl", redirect);
            if (error != null) w.WriteString("error", error);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    static NameValueCollection? SafeHeaders(IResponse r) { try { return r.Headers; } catch { return null; } }
    static bool SafeIsMain(IFrame f) { try { return f.IsValid && f.IsMain; } catch { return false; } }

    static void WriteHeaders(Utf8JsonWriter w, NameValueCollection? h)
    {
        w.WriteStartArray();
        if (h != null)
            foreach (string? name in h.AllKeys)
            {
                if (name == null) continue;
                foreach (var v in h.GetValues(name) ?? Array.Empty<string>())
                {
                    w.WriteStartObject(); w.WriteString("name", name); w.WriteString("value", v); w.WriteEndObject();
                }
            }
        w.WriteEndArray();
    }

    static string HeadersJson(NameValueCollection? h)
    {
        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf)) WriteHeaders(w, h);
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    /// <summary>Adresse du document qui fait la requête (le parent pour un cadre ; la page si le cadre est about:blank).</summary>
    static string? DocumentUrl(IBrowser browser, IFrame? frame, string type)
    {
        try
        {
            string? url = null;
            if (frame != null && frame.IsValid)
            {
                if (type == "sub_frame") { using var parent = frame.Parent; url = parent?.Url; if (parent == null && frame.IsMain) url = frame.Url; }
                else url = frame.Url;
            }
            if (IsWeb(url)) return url;
            using var main = browser.MainFrame;
            return main?.Url;
        }
        catch { return null; }
    }

    static string? Origin(string? url) =>
        IsWeb(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : null;

    internal static bool IsWeb(string? url) => url != null &&
        (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase));

    static bool IsPlume(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>Type de ressource CEF → type webRequest.</summary>
    internal static string TypeOf(ResourceType type) => type switch
    {
        ResourceType.MainFrame => "main_frame",
        ResourceType.SubFrame => "sub_frame",
        ResourceType.Stylesheet => "stylesheet",
        ResourceType.Script or ResourceType.Worker or ResourceType.SharedWorker or ResourceType.ServiceWorker => "script",
        ResourceType.Image or ResourceType.Favicon => "image",
        ResourceType.FontResource => "font",
        ResourceType.Media => "media",
        ResourceType.Xhr => "xmlhttprequest",
        ResourceType.Ping => "ping",
        // RT_OBJECT (7), RT_CSP_REPORT (16), RT_PLUGIN_RESOURCE (17) de CEF
        _ => (int)type switch { 7 or 17 => "object", 16 => "csp_report", _ => "other" },
    };

    // ───────── Envoi aux arrière-plans : par lots, dans l'ordre ─────────

    sealed class Outbox
    {
        public readonly object Gate = new();
        public StringBuilder? Queue;
        public Timer? Timer;
        public IBrowser? Browser;
    }

    static readonly ConcurrentDictionary<string, Outbox> Outboxes = new();

    /// <summary>
    /// Message pour l'arrière-plan d'une extension. Les évènements informatifs attendent quelques millisecondes (un seul
    /// script pour plusieurs) ; un message urgent (décision attendue, navigation) part tout de suite, avec ceux qui attendaient.
    /// </summary>
    internal static void Post(string ext, IBrowser browser, string message, bool now)
    {
        // Une file par page destinataire (arrière-plan, popup…) : l'ordre est gardé pour chacune
        int bid;
        try { bid = browser.Identifier; } catch { return; }
        var box = Outboxes.GetOrAdd(ext + "|" + bid, _ => new Outbox());
        string? script = null;
        lock (box.Gate)
        {
            box.Browser = browser;
            if (box.Queue == null) box.Queue = new StringBuilder("[").Append(message);
            else box.Queue.Append(',').Append(message);
            if (now || box.Queue.Length > 256 * 1024) script = Take(box);
            else box.Timer ??= new Timer(_ => Flush(box), null, 12, Timeout.Infinite);
        }
        if (script != null) Run(browser, script);
    }

    static string? Take(Outbox box)
    {
        if (box.Queue == null) return null;
        var d = "window.__pxd_" + ExtensionHost.DispatchName;
        var script = d + "&&" + d + "(" + box.Queue.Append(']') + ")";
        box.Queue = null;
        try { box.Timer?.Dispose(); } catch { }
        box.Timer = null;
        return script;
    }

    static void Flush(Outbox box)
    {
        string? script;
        IBrowser? browser;
        lock (box.Gate) { script = Take(box); browser = box.Browser; }
        if (script != null && browser != null) Run(browser, script);
    }

    static void Run(IBrowser browser, string script)
    {
        try
        {
            if (browser.IsDisposed) return;
            using var f = browser.MainFrame;
            if (f is { IsValid: true }) f.ExecuteJavaScriptAsync(script);
        }
        catch { }
    }
}

/// <summary>
/// Identifiants de cadres des extensions (frameId) : 0 pour la page, un entier par cadre ensuite, par onglet.
/// Partagés par webRequest, webNavigation, tabs.executeScript / insertCSS et l'expéditeur des messages.
/// </summary>
public static class FrameIds
{
    sealed class Map
    {
        public readonly Dictionary<string, int> Ids = new();
        public readonly Dictionary<int, string> Cef = new();
        public int Next;
    }

    static readonly ConcurrentDictionary<int, Map> Tabs = new();

    static Map Of(int tabId) => Tabs.GetOrAdd(tabId, _ => new Map());

    /// <summary>frameId d'un cadre du moteur (-1 si inconnu).</summary>
    public static int Of(int tabId, IFrame? frame)
    {
        if (frame == null) return -1;
        try
        {
            if (!frame.IsValid) return -1;
            if (frame.IsMain) return 0;
            var key = frame.Identifier;
            if (string.IsNullOrEmpty(key)) return -1;
            var m = Of(tabId);
            lock (m)
            {
                if (m.Ids.TryGetValue(key, out var id)) return id;
                if (m.Ids.Count > 4000) { m.Ids.Clear(); m.Cef.Clear(); }
                id = ++m.Next;
                m.Ids[key] = id;
                m.Cef[id] = key;
                return id;
            }
        }
        catch { return -1; }
    }

    /// <summary>frameId du parent (-1 pour la page).</summary>
    public static int ParentOf(int tabId, IFrame? frame)
    {
        if (frame == null) return -1;
        try
        {
            if (!frame.IsValid || frame.IsMain) return -1;
            using var p = frame.Parent;
            return p == null ? -1 : Math.Max(0, Of(tabId, p));
        }
        catch { return -1; }
    }

    /// <summary>Identifiant pour un cadre que le moteur ne désigne pas encore.</summary>
    public static int Synthetic(int tabId)
    {
        var m = Of(tabId);
        lock (m) return ++m.Next;
    }

    /// <summary>Cadre du moteur pour un frameId (0 = la page), ou null. À libérer par l'appelant.</summary>
    public static IFrame? Find(int tabId, IBrowser browser, int frameId)
    {
        try
        {
            if (frameId == 0) return browser.MainFrame;
            string? key;
            var m = Of(tabId);
            lock (m) m.Cef.TryGetValue(frameId, out key);
            if (key == null) return null;
            var f = browser.GetFrameByIdentifier(key);
            return f is { IsValid: true } ? f : null;
        }
        catch { return null; }
    }

    public static void Forget(int tabId) => Tabs.TryRemove(tabId, out _);
}

/// <summary>Permissions d'une extension lues dans son manifeste (API et hôtes).</summary>
public sealed class ExtensionPermissions
{
    public HashSet<string> Apis { get; } = new(StringComparer.Ordinal);
    /// <summary>Adresses autorisées (null : toutes).</summary>
    public Regex? Hosts { get; private set; }
    /// <summary>MV3 sans aucun hôte déclaré : aucun accès particulier aux sites.</summary>
    public bool NoHosts { get; private set; }
    /// <summary>Adresses demandées d'office, sans les permissions optionnelles (null : toutes).</summary>
    public Regex? RequiredHosts { get; private set; }
    /// <summary>L'extension a cette permission : déclarée d'office, ou optionnelle et accordée depuis.</summary>
    public bool Allows(string url, IEnumerable<string> granted)
    {
        if (!NoHosts && (RequiredHosts == null || RequiredHosts.IsMatch(url))) return true;
        var extra = granted.Where(g => g == "<all_urls>" || g.Contains("://", StringComparison.Ordinal)).ToList();
        if (extra.Count == 0) return false;
        var re = WebRequest.PatternsRegex(extra.Select(g => g == "<all_urls>" ? g : Regex.Replace(g, "^([^:/]+://[^/]*)(/.*)?$", "$1/*")).ToList());
        return re == null || re.IsMatch(url);
    }
    public bool Has(string api) => Apis.Contains(api);

    static readonly ConcurrentDictionary<string, (string Manifest, ExtensionPermissions Perms)> Cache = new();

    public static ExtensionPermissions Of(ChromeExtension ext)
    {
        if (Cache.TryGetValue(ext.Id, out var c) && ReferenceEquals(c.Manifest, ext.ManifestJson)) return c.Perms;
        var p = new ExtensionPermissions();
        var hosts = new List<string>();
        var required = new List<string>();
        bool mv3 = false;
        try
        {
            using var doc = JsonDocument.Parse(ext.ManifestJson);
            mv3 = doc.RootElement.TryGetProperty("manifest_version", out var mv) && mv.TryGetInt32(out var mvn) && mvn >= 3;
            foreach (var key in new[] { "permissions", "host_permissions", "optional_permissions", "optional_host_permissions" })
                if (doc.RootElement.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var x in arr.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.String && x.GetString() is { } s)
                        {
                            // Permission d'hôte : seuls le schéma et l'hôte comptent, pas le chemin (« https://*/ » couvre tout https)
                            string? host = s == "<all_urls>" ? s : s.Contains("://", StringComparison.Ordinal) ? Regex.Replace(s, "^([^:/]+://[^/]*)(/.*)?$", "$1/*") : null;
                            if (host != null) { hosts.Add(host); if (!key.StartsWith("optional", StringComparison.Ordinal)) required.Add(host); }
                            else p.Apis.Add(s);
                        }
        }
        catch { }
        // Pas d'hôte déclaré : on ne restreint pas (les extensions MV2 anciennes déclarent souvent leurs hôtes ailleurs)
        p.NoHosts = required.Count == 0 && (mv3 || hosts.Count > 0);
        p.RequiredHosts = required.Count == 0 ? null : WebRequest.PatternsRegex(required);
        p.Hosts = hosts.Count == 0 ? null : WebRequest.PatternsRegex(hosts);
        Cache[ext.Id] = (ext.ManifestJson, p);
        return p;
    }
}
