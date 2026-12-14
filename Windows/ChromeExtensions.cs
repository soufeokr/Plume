using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Plume;

/// <summary>Une extension Chrome / Opera installée dans Plume.</summary>
public sealed class ChromeExtension
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public string Folder { get; init; } = "";
    public string? IconPath { get; init; }
    public List<ContentScript> Scripts { get; init; } = new();
    /// <summary>Partie d'arrière-plan (service worker MV3, page ou scripts MV2).</summary>
    public BackgroundInfo? Background { get; init; }
    /// <summary>Fenêtre d'action (popup) et page d'options, relatives à la racine de l'extension.</summary>
    public string? Popup { get; init; }
    public string? Options { get; init; }
    /// <summary>manifest.json tel quel (rendu par chrome.runtime.getManifest()).</summary>
    public string ManifestJson { get; init; } = "{}";
    /// <summary>Elle filtre le réseau (webRequest bloquant, declarativeNetRequest) : pas disponible dans Plume.</summary>
    public bool NeedsNetworkBlocking { get; init; }
    public bool HasBackground => Background != null;
    public bool HasPopup => Popup != null;
    public Dictionary<string, string> Messages { get; init; } = new();
    public bool Enabled => !App.Settings.DisabledExtensions.Contains(Id);

    /// <summary>Ce que Plume sait faire tourner de cette extension.</summary>
    public string Support => NeedsNetworkBlocking
        ? "Compatible en partie : tout fonctionne sauf le filtrage du réseau (le bloqueur de pubs de Plume s'en charge)."
        : Scripts.Count == 0 && !HasBackground && !HasPopup
            ? "Rien à faire tourner : cette extension ne contient ni script, ni fenêtre."
            : "Compatible : scripts de page, fenêtre, arrière-plan, stockage et messages.";
}

public sealed record BackgroundInfo(string? Page, string? ServiceWorker, bool Module, string[] Scripts);

public sealed record ContentScript(string[] Matches, string[] Excludes, string[] Js, string[] Css, string RunAt, bool AllFrames);

/// <summary>
/// Extensions Chrome (Chrome Web Store, Opera addons, fichier .crx / .zip, ou dossier non empaqueté).
///
/// Le moteur Chromium embarqué de Plume (CEF, rendu dans la fenêtre) ne fait pas tourner le système
/// d'extensions de Chrome. Plume fait donc lui-même tourner la partie la plus courante d'une extension :
/// ses scripts et styles de page (« content scripts »), injectés dans les pages qui correspondent à ses adresses,
/// avec les fonctions chrome.* les plus utilisées (stockage, traductions, adresses de ses fichiers).
/// Les fenêtres d'action (popup) et les parties d'arrière-plan (service workers) ne tournent pas encore.
/// </summary>
public static class ChromeExtensions
{
    /// <summary>Servi par Plume sous https://plume.local/ext/&lt;id&gt;/ (images et styles de l'extension).</summary>
    public static string Folder => Path.Combine(StartPage.Folder, "ext");
    public static List<ChromeExtension> Installed { get; } = new();
    static event Action? ChangedInner;

    /// <summary>Une extension a été installée, retirée, activée ou coupée.</summary>
    public static event Action? Changed { add => ChangedInner += value; remove => ChangedInner -= value; }

    static void RaiseChanged() { _cacheValid = false; ChangedInner?.Invoke(); }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>Page dont le moteur sert à télécharger les paquets (fournie par la fenêtre).</summary>
    public static Func<CefSharp.IBrowserHost?>? DownloadHost;

    public static void Load()
    {
        _cacheValid = false;
        Installed.Clear();
        if (!Directory.Exists(Folder)) return;
        foreach (var dir in Directory.EnumerateDirectories(Folder))
        {
            try { if (Read(dir, Path.GetFileName(dir)) is { } ext) Installed.Add(ext); }
            catch { }
        }
        Installed.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Lit le manifest.json d'une extension (null si ce n'en est pas une, ou si c'est un GX Mod).</summary>
    static ChromeExtension? Read(string dir, string id)
    {
        var path = Path.Combine(dir, "manifest.json");
        if (!File.Exists(path)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var m = doc.RootElement;
        if (m.TryGetProperty("mod", out _)) return null; // GX Mod : géré par GxMods

        var messages = LoadMessages(dir, m);
        string Str(string key) => m.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? Localize(v.GetString()!, messages) : "";

        var scripts = new List<ContentScript>();
        if (m.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var s in cs.EnumerateArray())
            {
                string[] Arr(string key) => s.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();
                // Les scripts « MAIN » et « ISOLATED » tournent ici dans la page : on les garde tous
                scripts.Add(new ContentScript(Arr("matches"), Arr("exclude_matches"), Arr("js"), Arr("css"),
                    s.TryGetProperty("run_at", out var r) ? r.GetString() ?? "document_idle" : "document_idle",
                    s.TryGetProperty("all_frames", out var f) && f.ValueKind == JsonValueKind.True));
            }

        string? icon = null;
        if (m.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Object)
        {
            var best = icons.EnumerateObject().OrderByDescending(p => int.TryParse(p.Name, out var n) ? n : 0).FirstOrDefault();
            if (best.Value.ValueKind == JsonValueKind.String) icon = Path.Combine(dir, best.Value.GetString()!.TrimStart('/'));
        }

        BackgroundInfo? background = null;
        if (m.TryGetProperty("background", out var bgEl) && bgEl.ValueKind == JsonValueKind.Object)
        {
            string? Get(string k) => bgEl.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var bgScripts = bgEl.TryGetProperty("scripts", out var sc) && sc.ValueKind == JsonValueKind.Array
                ? sc.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray() : Array.Empty<string>();
            if (Get("page") != null || Get("service_worker") != null || bgScripts.Length > 0)
                background = new BackgroundInfo(Get("page"), Get("service_worker"), Get("type") == "module", bgScripts);
        }
        string? popup = null;
        foreach (var key in new[] { "action", "browser_action", "page_action" })
            if (popup == null && m.TryGetProperty(key, out var act) && act.ValueKind == JsonValueKind.Object &&
                act.TryGetProperty("default_popup", out var dp) && dp.GetString() is { Length: > 0 } pp) popup = pp;
        string? options = m.TryGetProperty("options_ui", out var ou) && ou.ValueKind == JsonValueKind.Object && ou.TryGetProperty("page", out var op) ? op.GetString()
                        : m.TryGetProperty("options_page", out var opg) ? opg.GetString() : null;
        var perms = new List<string>();
        foreach (var key in new[] { "permissions", "optional_permissions" })
            if (m.TryGetProperty(key, out var pa) && pa.ValueKind == JsonValueKind.Array) perms.AddRange(pa.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : ""));

        return new ChromeExtension
        {
            Background = background,
            Popup = popup,
            Options = options,
            ManifestJson = m.GetRawText(),
            NeedsNetworkBlocking = perms.Contains("webRequestBlocking") || perms.Any(p => p.StartsWith("declarativeNetRequest")),
            Id = id,
            Name = Str("name") is { Length: > 0 } n ? n : id,
            Version = Str("version"),
            Description = Str("description"),
            Folder = dir,
            IconPath = icon != null && File.Exists(icon) ? icon : null,
            Scripts = scripts,
            Messages = messages,
        };
    }

    /// <summary>Traductions de l'extension (_locales) : français si elle l'a, sinon sa langue par défaut, sinon anglais.</summary>
    static Dictionary<string, string> LoadMessages(string dir, JsonElement manifest)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var locales = new List<string> { "fr", "fr_FR" };
        if (manifest.TryGetProperty("default_locale", out var dl) && dl.GetString() is { } d) locales.Add(d);
        locales.Add("en");
        foreach (var loc in locales)
        {
            var file = Path.Combine(dir, "_locales", loc, "messages.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.TryGetProperty("message", out var msg) && !result.ContainsKey(p.Name)) result[p.Name] = msg.GetString() ?? "";
            }
            catch { }
        }
        return result;
    }

    static string Localize(string text, Dictionary<string, string> messages) =>
        Regex.Replace(text, @"__MSG_(\w+)__", m => messages.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    /// <summary>
    /// Installe une extension depuis un fichier .crx / .zip ou un dossier. Un GX Mod est confié à GxMods.
    /// Renvoie le nom installé.
    /// </summary>
    public static string Install(string path, string? id = null)
    {
        var temp = Path.Combine(Path.GetTempPath(), "plume-ext-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (Directory.Exists(path)) CopyDir(path, temp);
            else
            {
                var bytes = File.ReadAllBytes(path);
                using var zip = new ZipArchive(new MemoryStream(GxMods.ZipPart(bytes)), ZipArchiveMode.Read);
                zip.ExtractToDirectory(temp);
            }
            var root = temp;
            if (!File.Exists(Path.Combine(root, "manifest.json")))
                root = Directory.EnumerateFiles(temp, "manifest.json", SearchOption.AllDirectories)
                    .Select(f => Path.GetDirectoryName(f)!).OrderBy(d => d.Length).FirstOrDefault() ?? root;
            var manifest = Path.Combine(root, "manifest.json");
            if (!File.Exists(manifest)) throw new InvalidOperationException("Ce fichier ne contient pas d'extension (manifest.json introuvable).");

            // Un GX Mod (manifest avec « mod ») : installé comme tel
            if (File.ReadAllText(manifest).Contains("\"mod\"") && GxModsProbe(root)) return GxMods.Install(root).Name;

            var probe = Read(root, "probe") ?? throw new InvalidOperationException("Extension illisible.");
            id ??= Slug(probe.Name) + "-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(probe.Name)))[..6].ToLowerInvariant();
            Directory.CreateDirectory(Folder);
            var dest = Path.Combine(Folder, id);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            CopyDir(root, dest);
            // La liste des extensions est lue par l'interface : on la met à jour sur son fil
            Engine.OnUiSync(() =>
            {
                App.Settings.DisabledExtensions.Remove(id);
                App.Settings.Save();
                Load();
                RaiseChanged();
            });
            return probe.Name;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    static bool GxModsProbe(string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("mod", out _);
        }
        catch { return false; }
    }

    /// <summary>
    /// Adresse d'une page du Chrome Web Store ou d'Opera addons → adresse de téléchargement du paquet .crx
    /// (et identifiant de l'extension). Null si l'adresse n'est pas une page d'extension.
    /// </summary>
    public static (string Download, string Id)? StoreDownload(string url)
    {
        url = url.Trim();
        var web = Regex.Match(url, @"chrome(?:webstore)?\.google\.com/(?:webstore/)?detail/(?:[^/?#]+/)?([a-p]{32})", RegexOptions.IgnoreCase);
        if (web.Success)
        {
            var id = web.Groups[1].Value.ToLowerInvariant();
            return ($"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={CefSharp.Cef.ChromiumVersion}&acceptformat=crx2,crx3&x=id%3D{id}%26installsource%3Dondemand%26uc", id);
        }
        if (Regex.IsMatch(url, @"^[a-p]{32}$")) return StoreDownload("https://chromewebstore.google.com/detail/" + url);
        var opera = Regex.Match(url, @"addons\.opera\.com/(?:[a-z-]+/)?extensions/details/([^/?#]+)", RegexOptions.IgnoreCase);
        if (opera.Success)
        {
            var slug = opera.Groups[1].Value.ToLowerInvariant();
            return ($"https://addons.opera.com/extensions/download/{slug}/", "opera-" + Slug(slug));
        }
        return null;
    }

    /// <summary>Télécharge puis installe une extension du Chrome Web Store ou d'Opera addons.</summary>
    public static async Task<string> InstallFromStoreAsync(string url, IProgress<string>? progress = null)
    {
        var target = StoreDownload(url) ?? throw new InvalidOperationException("Ce n'est pas l'adresse d'une extension du Chrome Web Store ni d'Opera addons.");
        progress?.Report("Téléchargement…");
        string file;
        // Par le moteur Chromium (même réseau que les pages, rapide et fiable) quand une page est ouverte
        if (DownloadHost?.Invoke() is { } host)
            file = await PlumeDownloadHandler.DownloadAsync(host, target.Download, TimeSpan.FromMinutes(4));
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target.Download);
            request.Headers.UserAgent.ParseAdd($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{CefSharp.Cef.ChromiumVersion} Safari/537.36");
            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            file = Path.Combine(Path.GetTempPath(), "plume-" + target.Id + ".crx");
            await File.WriteAllBytesAsync(file, await response.Content.ReadAsByteArrayAsync());
        }
        if (new FileInfo(file).Length < 100) throw new InvalidOperationException("Le magasin n'a pas fourni l'extension (elle n'existe plus, ou n'est pas disponible).");
        progress?.Report("Installation…");
        try { return await Task.Run(() => Install(file, target.Id)); }
        finally { try { File.Delete(file); } catch { } }
    }

    public static void Remove(ChromeExtension ext)
    {
        try { Directory.Delete(ext.Folder, true); } catch { }
        App.Settings.DisabledExtensions.Remove(ext.Id);
        App.Settings.Save();
        Load();
        RaiseChanged();
    }

    public static void SetEnabled(ChromeExtension ext, bool on)
    {
        App.Settings.DisabledExtensions.Remove(ext.Id);
        if (!on) App.Settings.DisabledExtensions.Add(ext.Id);
        App.Settings.Save();
        RaiseChanged();
    }

    /// <summary>
    /// Script injecté au début de chaque page : il lance les scripts et styles des extensions actives
    /// dont les adresses correspondent à la page (null s'il n'y en a aucune).
    /// </summary>
    public static string? Script()
    {
        if (_cacheValid) return _cache;
        _cache = BuildScript();
        _cacheValid = true;
        return _cache;
    }

    static string? _cache;
    static bool _cacheValid;

    static string? BuildScript()
    {
        var enabled = Installed.Where(e => e.Enabled).ToList();
        if (enabled.Count == 0) return null;
        var sb = new StringBuilder();
        sb.Append("(function(){if(window.__plumeExt)return;window.__plumeExt=1;var top=window===window.top,href=location.href;");
        // Pages de Plume : rien, sauf les pages d'une extension (options…) ouvertes dans un onglet, qui reçoivent son chrome.*
        sb.Append("if(location.host===").Append(Json(BrowserTab.StartHost)).Append("){");
        sb.Append("var pages=[");
        sb.Append(string.Join(',', enabled.Select(e => "[" + Json(e.Id) + "," + Json(BaseUrl(e)) + "]")));
        sb.Append("],hit=null;for(var i=0;i<pages.length;i++)if(href.indexOf(pages[i][1])===0)hit=pages[i];if(!hit)return;");
        sb.Append(ExtensionApi.For());
        sb.Append("var info={");
        sb.Append(string.Join(',', enabled.Select(e => Json(e.Id) + ":[" + JsonSerializer.Serialize(e.Messages) + "," + e.ManifestJson + "]")));
        sb.Append("};var c=__plx.api(hit[0],'page',hit[1],info[hit[0]][0],info[hit[0]][1]);");
        sb.Append("try{Object.defineProperty(window,'chrome',{value:c,configurable:true,writable:true});}catch(e){window.chrome=c;}window.browser=c;return;}");
        var active = enabled.Where(e => e.Scripts.Count > 0).ToList();
        if (active.Count > 0)
        {
            sb.Append(Runtime);
            sb.Append(ExtensionApi.For());
            foreach (var ext in active)
            {
                var mark = sb.Length;
                try { AppendExtension(sb, ext); }
                catch { sb.Length = mark; } // une extension mal formée est ignorée, les autres tournent
            }
        }
        sb.Append("})();");
        return sb.ToString();
    }

    public static string BaseUrl(ChromeExtension ext) => $"https://{BrowserTab.StartHost}/ext/{Uri.EscapeDataString(Path.GetFileName(ext.Folder))}/";

    /// <summary>La page (adresse) fait partie de celles où l'extension injecte ses scripts.</summary>
    public static bool MatchesContent(ChromeExtension ext, string url)
    {
        foreach (var s in ext.Scripts)
        {
            if (s.Excludes.Select(PatternToRegex).Any(r => r != null && Regex.IsMatch(url, r))) continue;
            if (s.Matches.Select(PatternToRegex).Any(r => r != null && Regex.IsMatch(url, r))) return true;
        }
        return false;
    }

    static void AppendExtension(StringBuilder sb, ChromeExtension ext)
    {
        {
            var baseUrl = $"https://{BrowserTab.StartHost}/ext/{Uri.EscapeDataString(Path.GetFileName(ext.Folder))}/";
            sb.Append("(function(){var c=__plx.api(").Append(Json(ext.Id)).Append(",'content',").Append(Json(baseUrl)).Append(',')
              .Append(JsonSerializer.Serialize(ext.Messages)).Append(',').Append(ext.ManifestJson).Append(");");
            foreach (var s in ext.Scripts)
            {
                var match = s.Matches.Select(PatternToRegex).Where(r => r != null).ToArray();
                if (match.Length == 0) continue;
                var exclude = s.Excludes.Select(PatternToRegex).Where(r => r != null).ToArray();
                sb.Append("if((top||").Append(s.AllFrames ? "true" : "false").Append(")&&__plumeMatch(href,[")
                  .Append(string.Join(',', match.Select(Json))).Append("],[").Append(string.Join(',', exclude.Select(Json))).Append("])){");
                foreach (var css in s.Css)
                    if (ReadFile(ext.Folder, css) is { } text) sb.Append("__plumeCss(").Append(Json(text)).Append(");");
                if (s.Js.Length > 0)
                {
                    sb.Append("__plumeRun(").Append(Json(s.RunAt)).Append(",function(){");
                    foreach (var js in s.Js)
                        if (ReadFile(ext.Folder, js) is { } code)
                            // Chaque fichier dans sa propre fonction : « chrome » et « browser » désignent l'API de Plume
                            sb.Append("try{(function(chrome,browser){\n").Append(code).Append("\n}).call(window,c,c);}catch(e){console.warn('[Plume] extension ")
                              .Append(Json(ext.Name)[1..^1].Replace("'", "")).Append(" :',e);}");
                    sb.Append("});");
                }
                sb.Append('}');
            }
            sb.Append("})();");
        }
    }

    /// <summary>Fonctions communes : correspondance d'adresse, styles, moment d'exécution, API chrome.* réduite.</summary>
    const string Runtime = """
function __plumeMatch(u,inc,exc){try{for(var i=0;i<exc.length;i++)if(new RegExp(exc[i]).test(u))return false;for(var j=0;j<inc.length;j++)if(new RegExp(inc[j]).test(u))return true;}catch(e){}return false;}
function __plumeCss(t){try{var s=new CSSStyleSheet();s.replaceSync(t);var add=function(){document.adoptedStyleSheets=[].concat(document.adoptedStyleSheets,[s]);};if(document.documentElement)add();else document.addEventListener('readystatechange',add,{once:true});}catch(e){var st=document.createElement('style');st.textContent=t;(document.head||document.documentElement).appendChild(st);}}
function __plumeRun(at,f){if(at==='document_start')return f();if(at==='document_end'){if(document.readyState!=='loading')f();else document.addEventListener('DOMContentLoaded',f,{once:true});return;}var idle=function(){setTimeout(f,0);};if(document.readyState==='complete')idle();else window.addEventListener('load',idle,{once:true});}
""";

    /// <summary>Motif d'adresse d'extension (« *://*.exemple.com/* », « &lt;all_urls&gt; ») → expression régulière.</summary>
    public static string? PatternRegex(string pattern) => PatternToRegex(pattern);

    /// <summary>Code d'une extension exécuté dans une page (scripting.executeScript avec files) : avec son chrome.*.</summary>
    public static string WrapForPage(ChromeExtension ext, string code)
    {
        var baseUrl = $"https://{BrowserTab.StartHost}/ext/{Uri.EscapeDataString(Path.GetFileName(ext.Folder))}/";
        return "(function(){" + ExtensionApi.For() +
               "var c=__plx.api(" + Json(ext.Id) + ",'content'," + Json(baseUrl) + "," + JsonSerializer.Serialize(ext.Messages) + "," + ext.ManifestJson + ");" +
               "return (function(chrome,browser){\n" + code + "\n}).call(window,c,c);})()";
    }

    static string? PatternToRegex(string pattern)
    {
        if (pattern == "<all_urls>") return "^(https?|file|ftp)://";
        var m = Regex.Match(pattern, @"^(\*|https?|file|ftp|wss?)://([^/]*)(/.*)?$");
        if (!m.Success) return null;
        var scheme = m.Groups[1].Value == "*" ? "https?" : Regex.Escape(m.Groups[1].Value);
        var host = m.Groups[2].Value;
        string hostRe = host == "*" ? "[^/]*"
            : host.StartsWith("*.") ? "([^/]*\\.)?" + Regex.Escape(host[2..])
            : Regex.Escape(host);
        var path = m.Groups[3].Success ? m.Groups[3].Value : "/*";
        var pathRe = string.Join(".*", path.Split('*').Select(Regex.Escape));
        return "^" + scheme + "://" + hostRe + "(:\\d+)?" + pathRe + (path.EndsWith("*") ? "" : "([?#].*)?$");
    }

    static string? ReadFile(string folder, string relative)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, relative.TrimStart('/')));
            if (!full.StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }
        catch { return null; }
    }

    static string Json(string s) => JsonSerializer.Serialize(s);

    static string Slug(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "extension" : slug.Length > 40 ? slug[..40] : slug;
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }
}
