using System.Collections.Specialized;
using System.IO;
using System.Net.Http;
using CefSharp;
using CefSharp.Handler;

namespace Plume;

/// <summary>
/// Les pages d'une extension (arrière-plan, popup, hors écran) appellent les sites de leurs permissions comme dans Chrome :
/// sans blocage CORS. Plume fait la requête lui-même (avec les cookies du navigateur) et répond avec les en-têtes CORS.
/// </summary>
static class ExtensionCors
{
    static readonly HttpClient Http = new(ChromeExtensions.NewHandler()) { Timeout = TimeSpan.FromSeconds(90) };
    static readonly HashSet<string> SkipRequest = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Origin", "Cookie", "Content-Length", "Content-Type", "Connection", "Accept-Encoding", "Sec-Fetch-Mode", "Sec-Fetch-Site", "Sec-Fetch-Dest" };
    static readonly HashSet<string> SkipResponse = new(StringComparer.OrdinalIgnoreCase)
        { "Set-Cookie", "Content-Encoding", "Content-Length", "Transfer-Encoding", "Connection", "Access-Control-Allow-Origin",
          "Access-Control-Allow-Credentials", "Access-Control-Allow-Headers", "Access-Control-Allow-Methods", "Access-Control-Expose-Headers" };

    /// <summary>Faut-il passer par Plume ? Appel (fetch/XHR) d'une page d'extension vers un autre site.</summary>
    public static bool Applies(IBrowser? browser, IRequest request)
    {
        if (!ExtensionHost.IsExtensionBrowser(browser)) return false;
        if (request.ResourceType != ResourceType.Xhr) return false;
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return false;
        return !u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase);
    }

    public sealed class Handler : ResourceHandler
    {
        public override CefReturnValue ProcessRequestAsync(IRequest request, ICallback callback)
        {
            var url = request.Url;
            var method = request.Method ?? "GET";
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
            _ = Task.Run(async () =>
            {
                using (callback)
                {
                    try { await Run(url, method, headers, body, origin); }
                    catch (Exception ex)
                    {
                        ChromeExtensions.Log($"Réseau d'extension raté ({method} {url}) : {ex.Message}");
                        StatusCode = 502; StatusText = "Bad Gateway"; MimeType = "text/plain";
                        Stream = new MemoryStream(); ResponseLength = 0;
                        Cors(origin, headers);
                    }
                    callback.Continue();
                }
            });
            return CefReturnValue.ContinueAsync;
        }

        void Cors(string origin, NameValueCollection req)
        {
            Headers ??= new NameValueCollection();
            Headers["Access-Control-Allow-Origin"] = origin;
            Headers["Access-Control-Allow-Credentials"] = "true";
            Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, PATCH, DELETE, OPTIONS, HEAD";
            Headers["Access-Control-Allow-Headers"] = req["Access-Control-Request-Headers"] is { Length: > 0 } h ? h : "*";
            Headers["Access-Control-Expose-Headers"] = "*";
            Headers["Access-Control-Max-Age"] = "600";
        }

        async Task Run(string url, string method, NameValueCollection reqHeaders, byte[]? body, string origin)
        {
            if (method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                StatusCode = 204; StatusText = "No Content"; MimeType = "text/plain";
                Stream = new MemoryStream(); ResponseLength = 0;
                Cors(origin, reqHeaders);
                return;
            }
            using var msg = new HttpRequestMessage(new HttpMethod(method), url);
            foreach (string? key in reqHeaders.AllKeys)
            {
                if (key == null || SkipRequest.Contains(key)) continue;
                msg.Headers.TryAddWithoutValidation(key, reqHeaders.GetValues(key) ?? Array.Empty<string>());
            }
            // Cookies du navigateur (session Proton, etc.)
            var cookieManager = Cef.GetGlobalCookieManager();
            try
            {
                var cookies = await cookieManager.VisitUrlCookiesAsync(url, true);
                if (cookies.Count > 0) msg.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value)));
            }
            catch { }
            if (body != null && !method.Equals("GET", StringComparison.OrdinalIgnoreCase) && !method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
            {
                msg.Content = new ByteArrayContent(body);
                if (reqHeaders["Content-Type"] is { Length: > 0 } ct) msg.Content.Headers.TryAddWithoutValidation("Content-Type", ct);
            }
            using var resp = await Http.SendAsync(msg);
            var data = await resp.Content.ReadAsByteArrayAsync();
            StatusCode = (int)resp.StatusCode;
            StatusText = resp.ReasonPhrase ?? "";
            MimeType = resp.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            if (resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs) Charset = cs.Trim('"');
            var h = new NameValueCollection();
            foreach (var (k, v) in resp.Headers.Concat(resp.Content.Headers))
                if (!SkipResponse.Contains(k)) foreach (var one in v) h.Add(k, one);
            Headers = h;
            Cors(origin, reqHeaders);
            if (resp.Headers.TryGetValues("Set-Cookie", out var setCookies))
                foreach (var sc in setCookies) { try { await cookieManager.SetCookieAsync(url, ParseCookie(sc, url)); } catch { } }
            Stream = new MemoryStream(data);
            ResponseLength = data.Length;
        }
    }

    /// <summary>En-tête Set-Cookie → cookie du moteur.</summary>
    static Cookie ParseCookie(string header, string url)
    {
        var parts = header.Split(';');
        var nv = parts[0];
        int eq = nv.IndexOf('=');
        var cookie = new Cookie { Name = eq > 0 ? nv[..eq].Trim() : nv.Trim(), Value = eq > 0 ? nv[(eq + 1)..].Trim() : "", Path = "/" };
        foreach (var raw in parts.Skip(1))
        {
            var p = raw.Trim();
            int i = p.IndexOf('=');
            var key = (i > 0 ? p[..i] : p).Trim().ToLowerInvariant();
            var val = i > 0 ? p[(i + 1)..].Trim() : "";
            switch (key)
            {
                case "domain": cookie.Domain = val; break;
                case "path": cookie.Path = val; break;
                case "secure": cookie.Secure = true; break;
                case "httponly": cookie.HttpOnly = true; break;
                case "max-age": if (long.TryParse(val, out var s)) cookie.Expires = DateTime.UtcNow.AddSeconds(s); break;
                case "expires": if (DateTime.TryParse(val, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)) cookie.Expires = d; break;
                case "samesite":
                    cookie.SameSite = val.ToLowerInvariant() switch { "none" => CookieSameSite.NoRestriction, "strict" => CookieSameSite.StrictMode, _ => CookieSameSite.LaxMode };
                    break;
            }
        }
        return cookie;
    }
}
