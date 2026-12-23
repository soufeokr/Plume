using System.Collections.Specialized;
using System.IO;
using CefSharp;
using CefSharp.Handler;

namespace Plume;

/// <summary>
/// Les pages d'une extension (arrière-plan, popup, hors écran) appellent les sites de leurs permissions comme dans Chrome :
/// sans blocage CORS. La requête est refaite par le réseau du moteur lui-même (CefURLRequest, contexte global) : mêmes
/// cookies (envoyés et enregistrés par le vrai magasin, SameSite compris, comme Chrome pour une extension avec permission
/// d'hôte), même proxy (celui posé par chrome.proxy), mêmes identifiants (webRequest.onAuthRequired), en-têtes intacts
/// (Content-Type d'un GET compris). Plume répond ensuite à la page avec les en-têtes CORS.
/// </summary>
static class ExtensionCors
{
    static readonly HashSet<string> SkipRequest = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Origin", "Cookie", "Referer", "Content-Length", "Connection", "Accept-Encoding", "Sec-Fetch-Mode", "Sec-Fetch-Site", "Sec-Fetch-Dest" };
    static readonly HashSet<string> SkipResponse = new(StringComparer.OrdinalIgnoreCase)
        { "Set-Cookie", "Set-Cookie2", "Content-Encoding", "Content-Length", "Transfer-Encoding", "Connection", "Access-Control-Allow-Origin",
          "Access-Control-Allow-Credentials", "Access-Control-Allow-Headers", "Access-Control-Allow-Methods", "Access-Control-Expose-Headers" };

    /// <summary>Faut-il passer par Plume ? Appel (fetch/XHR) d'une page d'extension vers un autre site.</summary>
    public static bool Applies(IBrowser? browser, IRequest request)
    {
        if (!ExtensionHost.IsExtensionBrowser(browser)) return false;
        if (request.ResourceType != ResourceType.Xhr) return false;
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return false;
        return !u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase);
    }

    public sealed class Handler : ResourceHandler, IResourceHandler
    {
        /// <summary>Erreur réseau à rendre à la page (fetch rejeté, comme Chrome), ou None.</summary>
        CefErrorCode _error = CefErrorCode.None;
        readonly ChromeExtension? _owner;
        /// <summary>Cadre d'extension dans un site : jamais hors de ses permissions, même au bout d'une redirection.</summary>
        readonly bool _onlyAllowed;
        public Handler(ChromeExtension? owner, bool onlyAllowed = false) { _owner = owner; _onlyAllowed = onlyAllowed; }

        // Réponse : celle de ResourceHandler, ou une vraie erreur réseau. (Annuler par le rappel ne suffit pas : le moteur
        // en fait une réponse 404, voire relance la requête sans passer par ici.)
        void IResourceHandler.GetResponseHeaders(IResponse response, out long responseLength, out string redirectUrl)
        {
            redirectUrl = null!;
            if (_error != CefErrorCode.None)
            {
                response.ErrorCode = _error;
                responseLength = 0;
                return;
            }
            response.MimeType = MimeType;
            response.StatusCode = StatusCode;
            response.StatusText = StatusText;
            response.Headers = Headers;
            if (!string.IsNullOrEmpty(Charset)) response.Charset = Charset;
            responseLength = ResponseLength ?? Stream?.Length ?? 0;
            if (Stream is { CanSeek: true }) Stream.Position = 0;
        }

        public override CefReturnValue ProcessRequestAsync(IRequest request, ICallback callback)
        {
            var url = request.Url;
            var method = request.Method ?? "GET";
            // Mode de cache de la page (fetch « no-store », « reload »…) gardé pour la requête du moteur
            var cache = UrlRequestFlags.None;
            try { cache = request.Flags & (UrlRequestFlags.SkipCache | UrlRequestFlags.OnlyFromCache | UrlRequestFlags.DisableCache); } catch { }
            var headers = new NameValueCollection(request.Headers);
            byte[]? body = null;
            try
            {
                var elements = request.PostData?.Elements;
                if (elements != null)
                {
                    var ms = new MemoryStream();
                    foreach (var e in elements) if (e.Bytes is { } b) ms.Write(b, 0, b.Length);
                    body = ms.ToArray();
                }
            }
            catch { }
            var origin = headers["Origin"] is { Length: > 0 } o ? o : "https://" + BrowserTab.StartHost;
            if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                // Pré-vérification CORS : acceptée d'office (Chrome ne la fait pas pour une extension qui a la permission)
                StatusCode = 204; StatusText = "No Content"; MimeType = "text/plain";
                Stream = new MemoryStream(); ResponseLength = 0;
                Cors(origin, headers);
                callback.Dispose();
                return CefReturnValue.Continue;
            }
            _ = Task.Run(async () =>
            {
                using (callback)
                {
                    try { await Run(url, method, headers, body, origin, cache); }
                    catch (Exception ex)
                    {
                        ChromeExtensions.Log($"Réseau d'extension raté ({method} {url}) : {ex.Message}");
                        _error = CefErrorCode.Failed;
                    }
                    // Échec réseau (proxy injoignable, DNS, connexion refusée…) : erreur réseau pour la page (fetch rejeté), comme Chrome
                    callback.Continue();
                }
            });
            return CefReturnValue.ContinueAsync;
        }

        void Cors(string origin, NameValueCollection req)
        {
            Headers["Access-Control-Allow-Origin"] = origin;
            Headers["Access-Control-Allow-Credentials"] = "true";
            Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, PATCH, DELETE, OPTIONS, HEAD";
            Headers["Access-Control-Allow-Headers"] = req["Access-Control-Request-Headers"] is { Length: > 0 } h ? h : "*";
            Headers["Access-Control-Expose-Headers"] = "*";
            Headers["Access-Control-Max-Age"] = "600";
        }

        /// <summary>Requête par le réseau du moteur ; sans réponse HTTP, _error reçoit l'erreur du moteur.</summary>
        async Task Run(string url, string method, NameValueCollection reqHeaders, byte[]? body, string origin, UrlRequestFlags cache, int hops = 0)
        {
            bool allowed = _owner == null || ExtensionPermissions.Of(_owner).Allows(url, ExtensionNet.GrantedOf(_owner.Id));
            if (!allowed && _onlyAllowed) { _error = CefErrorCode.AccessDenied; return; }
            // Ni vers le réseau local (box, imprimante…), sauf l'ordinateur lui-même (application compagnon, ex. PreMiD)
            if (!allowed && Uri.TryCreate(url, UriKind.Absolute, out var target) && !target.IsLoopback && BrowserTab.IsLocalHost(target.Host))
            {
                ChromeExtensions.Log($"Réseau d'extension : [{_owner!.Id}] {target.Host} refusé (réseau local, hors de ses permissions)");
                _error = CefErrorCode.AccessDenied;
                return;
            }
            var client = new Client(url);
            await Cef.UIThreadTaskFactory.StartNew(() =>
            {
                var req = new CefSharp.Request { Url = url, Method = method.ToUpperInvariant() };
                // Cookies et identifiants du navigateur ; pas de nouvel essai automatique sur une erreur 5xx (fetch n'en fait pas)
                // Site hors des permissions de l'extension : jamais avec les cookies de l'utilisateur (Chrome ne les envoie pas non plus)
                req.Flags = (allowed ? UrlRequestFlags.AllowStoredCredentials : 0) | UrlRequestFlags.NoRetryOn5XX | cache;
                // … ni en suivant une redirection qui pourrait mener au réseau local : elles sont vérifiées une par une
                if (!allowed || _onlyAllowed) req.Flags |= UrlRequestFlags.StopOnRedirect;
                var h = new NameValueCollection();
                foreach (string? key in reqHeaders.AllKeys)
                {
                    if (key == null || SkipRequest.Contains(key)) continue;
                    foreach (var v in reqHeaders.GetValues(key) ?? Array.Empty<string>()) h.Add(key, v);
                }
                req.Headers = h;
                if (body is { Length: > 0 } && !method.Equals("GET", StringComparison.OrdinalIgnoreCase) && !method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    req.InitializePostData();
                    req.PostData.AddData(body);
                }
                client.Request = new CefSharp.UrlRequest(req, client, Cef.GetGlobalRequestContext());
            });
            var done = await Task.WhenAny(client.Done.Task, Task.Delay(TimeSpan.FromMinutes(5)));
            if (done != client.Done.Task)
            {
                try { await Cef.UIThreadTaskFactory.StartNew(() => client.Request?.Dispose()); } catch { }
                throw new TimeoutException("délai dépassé");
            }
            var (status, resp, data) = await client.Done.Task;
            if ((!allowed || _onlyAllowed) && resp is { StatusCode: 301 or 302 or 303 or 307 or 308 } && hops < 10 &&
                resp.Headers.FirstOrDefault(x => x.Item1.Equals("Location", StringComparison.OrdinalIgnoreCase)).Item2?.FirstOrDefault() is { } to &&
                Uri.TryCreate(new Uri(url), to, out var next) && next.Scheme is "http" or "https")
            {
                bool keep = resp.StatusCode is 307 or 308;
                // Vers un autre site, l'identifiant posé par l'extension ne suit pas (comme fetch)
                if (next.GetLeftPart(UriPartial.Authority) != new Uri(url).GetLeftPart(UriPartial.Authority))
                {
                    reqHeaders = new NameValueCollection(reqHeaders);
                    reqHeaders.Remove("Authorization");
                }
                await Run(next.AbsoluteUri, keep || method is "GET" or "HEAD" ? method : "GET", reqHeaders, keep ? body : null, origin, cache, hops + 1);
                return;
            }
            if (status != UrlRequestStatus.Success || resp == null || resp.StatusCode <= 0)
            {
                ChromeExtensions.Log($"Réseau d'extension : {method} {url} → {resp?.ErrorCode.ToString() ?? status.ToString()}");
                _error = resp is { ErrorCode: not CefErrorCode.None } ? resp.ErrorCode : CefErrorCode.Failed;
                return;
            }
            if (ExtensionHost.TraceOn)
            {
                int q = url.IndexOf('?');
                var names = resp.Headers.Where(h => h.Item1.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(h => h.Item2).Select(v => v.Split('=', 2)[0].Trim());
                ChromeExtensions.Log($"Réseau d'extension : {method} {(q < 0 ? url : url[..q])} → {resp.StatusCode}, {data.Length} o, cookies reçus : {string.Join(" ", names)}");
            }
            // Refus d'un site (connexion d'une extension…) : toujours noté, sans les paramètres de l'adresse
            else if (resp.StatusCode is >= 400 and not 404)
                ChromeExtensions.Log($"Réseau d'extension : {method} {url.Split('?')[0]} → {resp.StatusCode}");
            StatusCode = resp.StatusCode;
            StatusText = resp.StatusText ?? "";
            MimeType = string.IsNullOrEmpty(resp.MimeType) ? "application/octet-stream" : resp.MimeType;
            if (!string.IsNullOrEmpty(resp.Charset)) Charset = resp.Charset.Trim('"');
            Headers.Clear();
            foreach (var (k, vs) in resp.Headers)
                if (!SkipResponse.Contains(k)) foreach (var one in vs) Headers.Add(k, one);
            Cors(origin, reqHeaders);
            Stream = new MemoryStream(data);
            ResponseLength = data.Length;
        }
    }

    /// <summary>
    /// Feuille de style lue pour le mode sombre (voir NightMode) : réseau du moteur, sans cookies ni identifiants, sans suivre
    /// de redirection ; null si ce n'est pas du CSS, si elle dépasse 4 Mo ou au bout de 12 s.
    /// </summary>
    public static async Task<string?> FetchCssAsync(string url, bool isPrivate)
    {
        var context = isPrivate ? Engine.PrivateIfCreated : Cef.GetGlobalRequestContext();
        if (context == null) return null;
        var client = new Client(url) { Limit = 4 * 1024 * 1024 };
        await Cef.UIThreadTaskFactory.StartNew(() =>
        {
            var req = new CefSharp.Request { Url = url, Method = "GET", Flags = UrlRequestFlags.StopOnRedirect | UrlRequestFlags.NoRetryOn5XX };
            client.Request = new CefSharp.UrlRequest(req, client, context);
        });
        if (await Task.WhenAny(client.Done.Task, Task.Delay(12_000)) != client.Done.Task)
        {
            try { await Cef.UIThreadTaskFactory.StartNew(() => client.Request?.Dispose()); } catch { }
            return null;
        }
        var (status, resp, data) = await client.Done.Task;
        if (status != UrlRequestStatus.Success || resp is not { StatusCode: 200 } || client.TooBig || !"text/css".Equals(resp.MimeType, StringComparison.OrdinalIgnoreCase)) return null;
        var encoding = System.Text.Encoding.UTF8;
        try { if (!string.IsNullOrEmpty(resp.Charset)) encoding = System.Text.Encoding.GetEncoding(resp.Charset.Trim('"')); } catch { }
        return encoding.GetString(data);
    }

    /// <summary>Réponse copiée hors du moteur (l'objet du moteur ne vit que pendant le rappel).</summary>
    sealed record Reply(int StatusCode, string? StatusText, string? MimeType, string? Charset, CefErrorCode ErrorCode, List<(string, string[])> Headers);

    /// <summary>Client de la requête du moteur (rappels sur le fil de l'interface du moteur, où elle a été créée).</summary>
    sealed class Client : IUrlRequestClient
    {
        readonly string _url;
        readonly MemoryStream _body = new();
        public IUrlRequest? Request;
        public readonly TaskCompletionSource<(UrlRequestStatus, Reply?, byte[])> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Taille maximale gardée (0 : sans limite) ; au-delà, la réponse est jetée.</summary>
        public int Limit;
        public bool TooBig;
        public Client(string url) => _url = url;

        // Proxy ou site qui demande des identifiants : les extensions qui écoutent webRequest.onAuthRequired répondent
        // (le VPN donne ceux de son proxy pour ses propres appels aussi, comme dans Chrome)
        public bool GetAuthCredentials(bool isProxy, string host, int port, string realm, string scheme, IAuthCallback callback)
        {
            if (ExtensionNet.GetAuthCredentials(null, _url, isProxy, host, port, realm, scheme, callback)) return true;
            callback.Dispose();
            return false;
        }

        public void OnDownloadData(IUrlRequest request, Stream data)
        {
            if (TooBig) return;
            data.CopyTo(_body);
            if (Limit > 0 && _body.Length > Limit) { TooBig = true; _body.SetLength(0); }
        }
        public void OnDownloadProgress(IUrlRequest request, long current, long total) { }
        public void OnUploadProgress(IUrlRequest request, long current, long total) { }

        public void OnRequestComplete(IUrlRequest request)
        {
            Reply? reply = null;
            try
            {
                var r = request.Response;
                if (r != null)
                {
                    var hs = new List<(string, string[])>();
                    var nv = r.Headers;
                    if (nv != null)
                        foreach (string? k in nv.AllKeys)
                            if (k != null) hs.Add((k, nv.GetValues(k) ?? Array.Empty<string>()));
                    reply = new Reply(r.StatusCode, r.StatusText, r.MimeType, r.Charset, r.ErrorCode, hs);
                }
            }
            catch { }
            var status = UrlRequestStatus.Unknown;
            try { status = request.RequestStatus; } catch { }
            Done.TrySetResult((status, reply, _body.ToArray()));
            try { Request?.Dispose(); } catch { }
            Request = null;
        }
    }
}
