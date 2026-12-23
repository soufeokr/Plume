using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Bloqueur de pubs et de pisteurs, compatible avec les listes de filtres d'Adblock Plus et d'uBlock
/// Origin (EasyList, EasyPrivacy, Liste FR…), téléchargées puis mises à jour chaque semaine.
///
/// Deux sortes de filtres :
/// - filtres réseau : la requête (image, script, cadre…) n'est pas envoyée. Par domaine
///   (« ||pub.com^ »), par adresse (« ||site.com/ads/ », « /banniere-pub. »), avec options
///   (tiers, type de ressource, sites concernés) et exceptions (« @@ ») ;
/// - filtres d'apparence (« ##.pub ») : les emplacements de pub restés vides sont masqués (Cosmetic).
///
/// Pour rester léger en mémoire, les ~100 000 domaines bloqués sont gardés sous forme d'empreintes
/// de 64 bits, et les filtres d'adresse sont rangés par mot-clé pour n'en tester que quelques-uns.
/// </summary>
public static class AdBlocker
{
    /// <summary>Listes téléchargées par défaut (Settings.FilterLists).</summary>
    public static readonly string[] DefaultLists =
    {
        "https://easylist.to/easylist/easylist.txt",
        "https://easylist.to/easylist/easyprivacy.txt",
        "https://easylist-downloads.adblockplus.org/liste_fr.txt",
        "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext",
    };

    static volatile FilterSet _set = new();
    static readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    static string ListFolder => Path.Combine(Settings.Folder, "filtres");
    static string UserFile => Path.Combine(Settings.Folder, "blocklist-perso.txt");

    /// <summary>Nombre de filtres actifs.</summary>
    public static int Count => _set.Count;

    // ───────── uBlock Origin s'en charge ─────────

    static volatile string[] _external = Array.Empty<string>();
    static volatile bool _released;
    static int _reloading;
    static long _lastNeed = Environment.TickCount64;
    static Timer? _releaseTimer;

    /// <summary>
    /// uBlock Origin est actif et filtre déjà les onglets : le bloqueur de Plume se met en retrait. Chaque requête était
    /// examinée deux fois, avec deux jeux de listes en mémoire. Il reste là pour ce qu'uBlock Origin ne voit pas : onglets
    /// privés, panneaux (musique, messageries), et les premières secondes avant qu'uBlock Origin ne soit prêt.
    /// </summary>
    public static bool Delegated
    {
        get { foreach (var id in _external) if (WebRequest.Blocks(id)) return true; return false; }
    }

    static void FindExternal() =>
        _external = ChromeExtensions.Installed.Where(e => e.Enabled && e.Name.StartsWith("uBlock Origin", StringComparison.OrdinalIgnoreCase) && !e.Name.Contains("Lite", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Id).ToArray();

    /// <summary>Terminé quand les filtres sont en mémoire (rechargés s'ils avaient été libérés).</summary>
    public static async Task EnsureLoadedAsync()
    {
        await Ready;
        Needed();
        for (int i = 0; i < 60 && _released; i++) await Task.Delay(50);
    }

    /// <summary>Le jeu de filtres est utile maintenant : rechargé s'il avait été libéré.</summary>
    static FilterSet Needed()
    {
        Interlocked.Exchange(ref _lastNeed, Environment.TickCount64);
        if (_released && Interlocked.Exchange(ref _reloading, 1) == 0)
            _ = Task.Run(() => { try { Rebuild(); _released = false; } catch { } finally { Interlocked.Exchange(ref _reloading, 0); } });
        return _set;
    }

    /// <summary>Filtres inutilisés depuis 3 minutes parce qu'uBlock Origin fait le travail : leur mémoire est rendue.</summary>
    static void ReleaseIfUseless()
    {
        if (_released || _reloading == 1 || !Delegated || Environment.TickCount64 - Interlocked.Read(ref _lastNeed) < 180_000) return;
        _released = true;
        _set = new FilterSet();
        GC.Collect(2, GCCollectionMode.Optimized, false);
    }

    /// <summary>Terminé quand les listes enregistrées sont chargées (au démarrage).</summary>
    public static Task Ready => _ready.Task;

    public static void Init()
    {
        FindExternal();
        ChromeExtensions.Changed += FindExternal;
        // Ancienne liste (format hosts seul), remplacée par les listes de filtres
        try { File.Delete(Path.Combine(Settings.Folder, "blocklist.txt")); } catch { }
        _ = Task.Run(() =>
        {
            try { Rebuild(); }
            finally { _ready.TrySetResult(); }
            _releaseTimer = new Timer(_ => { try { ReleaseIfUseless(); } catch { } }, null, 60_000, 60_000);
            _ = UpdateIfNeededAsync();
        });
    }

    /// <summary>Recharge toutes les listes (intégrée, téléchargées, perso, réglages).</summary>
    public static void Rebuild()
    {
        var set = new FilterSet();
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.blocklist-base.txt"))
            if (s != null)
                using (var r = new StreamReader(s))
                    set.AddList(r.ReadToEnd());

        foreach (var url in Lists())
        {
            var file = CacheFile(url);
            if (File.Exists(file))
                try { set.AddList(File.ReadAllText(file)); } catch { }
        }
        if (File.Exists(UserFile))
            try { set.AddList(File.ReadAllText(UserFile)); } catch { }
        foreach (var d in App.Settings.ExtraBlockedDomains) set.AddLine("||" + d.Trim() + "^");

        set.Freeze();
        _set = set; // remplacement d'un bloc, sans verrou
    }

    static IEnumerable<string> Lists() =>
        App.Settings.FilterLists.Where(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme == Uri.UriSchemeHttps);

    static string CacheFile(string url)
    {
        // Nom de fichier stable tiré de l'adresse
        ulong h = Fnv(url.AsSpan());
        var name = new Uri(url).Host.Replace('.', '-');
        return Path.Combine(ListFolder, $"{name}-{h:x8}.txt");
    }

    /// <summary>Télécharge les listes qui ont plus de 7 jours.</summary>
    static async Task UpdateIfNeededAsync()
    {
        bool changed = false;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Plume");
        foreach (var url in Lists())
        {
            try
            {
                var file = CacheFile(url);
                if (File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-7)) continue;
                var text = await http.GetStringAsync(url);
                if (text.Length < 1000) continue; // réponse suspecte : on garde l'ancienne liste
                Directory.CreateDirectory(ListFolder);
                await File.WriteAllTextAsync(file, text);
                changed = true;
            }
            catch { /* hors ligne : on garde ce qu'on a */ }
        }
        if (changed && !_released) Rebuild();
    }

    // ───────── Questions posées par les onglets ─────────

    /// <summary>Faut-il bloquer cette requête, faite par la page affichée sur pageHost ?</summary>
    public static bool ShouldBlock(string url, string host, string? pageHost, CoreWebView2WebResourceContext context)
    {
        var type = TypeOf(context, host, pageHost);
        if (type == RType.Document) return false; // jamais la page demandée elle-même
        return Needed().ShouldBlock(url.ToLowerInvariant(), host.ToLowerInvariant(), pageHost?.ToLowerInvariant(), type);
    }

    /// <summary>Fenêtre surgissante vers une régie publicitaire (pop-up, pop-under).</summary>
    public static bool ShouldBlockPopup(string url, string? pageHost)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
        return Needed().ShouldBlock(url.ToLowerInvariant(), u.Host.ToLowerInvariant(), pageHost?.ToLowerInvariant(), RType.Popup);
    }

    /// <summary>Domaine (ou sous-domaine) d'une régie ou d'un pisteur.</summary>
    public static bool IsBlocked(string host) => _set.IsBlockedHost(host.ToLowerInvariant());

    /// <summary>Règles CSS qui masquent les emplacements de pub de la page.</summary>
    public static string CosmeticCss(string pageHost, IEnumerable<string> classes, IEnumerable<string> ids) =>
        Needed().CosmeticCss(pageHost.ToLowerInvariant(), classes, ids);

    static RType TypeOf(CoreWebView2WebResourceContext c, string host, string? pageHost) => c switch
    {
        // Un document chargé depuis un autre site que la page : c'est un cadre (iframe)
        CoreWebView2WebResourceContext.Document => string.Equals(host, pageHost, StringComparison.OrdinalIgnoreCase)
            ? RType.Document : RType.Subdocument,
        CoreWebView2WebResourceContext.Stylesheet => RType.Stylesheet,
        CoreWebView2WebResourceContext.Image => RType.Image,
        CoreWebView2WebResourceContext.Media => RType.Media,
        CoreWebView2WebResourceContext.Font => RType.Font,
        CoreWebView2WebResourceContext.Script => RType.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch
            or CoreWebView2WebResourceContext.EventSource => RType.Xhr,
        CoreWebView2WebResourceContext.Websocket => RType.Websocket,
        CoreWebView2WebResourceContext.Ping => RType.Ping,
        _ => RType.Other,
    };

    public static bool IsWhitelisted(string? pageHost)
    {
        if (string.IsNullOrEmpty(pageHost)) return false;
        foreach (var w in App.Settings.AdBlockWhitelist)
            if (HostMatches(pageHost, w)) return true;
        return false;
    }

    /// <summary>
    /// Vrai si host est le domaine lui-même ou l'un de ses sous-domaines.
    /// "news.example.com" correspond à "example.com", mais pas "myexample.com".
    /// </summary>
    public static bool HostMatches(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>Empreinte FNV-1a 64 bits.</summary>
    internal static ulong Fnv(ReadOnlySpan<char> s)
    {
        ulong h = 14695981039346656037;
        foreach (var c in s) { h ^= c; h *= 1099511628211; }
        return h;
    }
}

[Flags]
enum RType
{
    Script = 1, Image = 2, Stylesheet = 4, Subdocument = 8, Xhr = 16, Media = 32, Font = 64,
    Websocket = 128, Ping = 256, Object = 512, Other = 1024, Document = 2048, Popup = 4096,
    // Sans précision de type, un filtre vaut pour tout sauf la page elle-même et les pop-ups
    Any = Script | Image | Stylesheet | Subdocument | Xhr | Media | Font | Websocket | Ping | Object | Other,
}

/// <summary>Un filtre réseau (hors simple domaine, rangé à part).</summary>
sealed class NetRule
{
    public string Pattern = "";     // en minuscules, sans les ancres
    public bool StartAnchor;        // « |http… » : début de l'adresse
    public bool HostAnchor;         // « ||ads.*.com » : début d'un nom de domaine
    public bool EndAnchor;          // « …js| » : fin de l'adresse
    public RType Types = RType.Any;
    public sbyte Party;             // 1 = tiers seulement, -1 = même site seulement
    public string[]? Domains, NotDomains;
    public bool Important;
    public bool GenericHide, ElemHide, DocumentException;
}

/// <summary>L'ensemble des filtres chargés. Construit une fois, puis lu sans verrou.</summary>
sealed class FilterSet
{
    // Domaines bloqués sans condition (« ||pub.com^ ») : empreintes seulement
    readonly HashSet<ulong> _hosts = new();
    // Filtres attachés à un domaine (« ||site.com/ads/ », « ||pub.com^$script ») : domaine → filtres
    readonly Dictionary<string, List<NetRule>> _hostRules = new();
    readonly Dictionary<string, List<NetRule>> _hostExceptions = new();
    // Autres filtres, rangés par mot-clé
    readonly Dictionary<string, List<NetRule>> _tokenRules = new();
    readonly Dictionary<string, List<NetRule>> _tokenExceptions = new();
    readonly List<NetRule> _looseRules = new(), _looseExceptions = new();

    // Filtres d'apparence
    readonly Dictionary<string, List<string>> _byClass = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<string>> _byId = new(StringComparer.Ordinal);
    readonly List<string> _generic = new();                     // sélecteurs sans classe ni id simple
    readonly Dictionary<string, List<string>> _specific = new(); // site → sélecteurs
    readonly Dictionary<string, HashSet<string>> _specificExceptions = new();
    readonly HashSet<string> _genericExceptions = new(StringComparer.Ordinal);
    string _genericCss = "";

    public int Count { get; private set; }

    // ───────── Lecture des listes ─────────

    public void AddList(string text)
    {
        foreach (var raw in text.Split('\n')) AddLine(raw);
    }

    public void AddLine(string raw)
    {
        var line = raw.Trim();
        if (line.Length < 3 || line[0] == '!' || line[0] == '[') return;
        if (line[0] == '#' && !line.StartsWith("##") && !line.StartsWith("#@#")) return; // commentaire hosts

        // Filtre d'apparence : « site##sélecteur », « ##sélecteur », « site#@#sélecteur »
        int sharp = line.IndexOf('#');
        if (sharp >= 0 && sharp + 1 < line.Length)
        {
            if (line.AsSpan(sharp).StartsWith("##")) { AddCosmetic(line[..sharp], line[(sharp + 2)..], false); return; }
            if (line.AsSpan(sharp).StartsWith("#@#")) { AddCosmetic(line[..sharp], line[(sharp + 3)..], true); return; }
            if (line.AsSpan(sharp).StartsWith("#?#") || line.AsSpan(sharp).StartsWith("#$#") ||
                line.AsSpan(sharp).StartsWith("#%#")) return; // syntaxes étendues : non prises en charge
        }

        // Format hosts : « 0.0.0.0 pub.com » ou un domaine seul
        if (!line.Contains('/') && !line.Contains('^') && !line.Contains('$') && !line.Contains('*') &&
            !line.StartsWith("||") && !line.StartsWith("@@") && !line.StartsWith("|"))
        {
            int h = line.IndexOf('#');
            if (h >= 0) line = line[..h].Trim();
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            var domain = parts[^1].ToLowerInvariant();
            if (domain is "localhost" or "0.0.0.0" or "127.0.0.1" || !domain.Contains('.') || domain.Contains(':')) return;
            if (_hosts.Add(AdBlocker.Fnv(domain))) Count++;
            return;
        }

        AddNetwork(line);
    }

    void AddNetwork(string line)
    {
        var rule = new NetRule();
        bool exception = line.StartsWith("@@");
        if (exception) line = line[2..];

        // Options après le dernier « $ » (sauf « $ » à l'intérieur d'une expression régulière /…/)
        int dollar = line.LastIndexOf('$');
        bool regexEnd = line.StartsWith('/') && line.EndsWith('/') && line.Length > 2;
        if (dollar >= 0 && !regexEnd)
        {
            if (!ParseOptions(line[(dollar + 1)..], rule)) return;
            line = line[..dollar];
        }
        if (line.Length == 0 || (line.StartsWith('/') && line.EndsWith('/') && line.Length > 2)) return; // expressions régulières : ignorées

        line = line.ToLowerInvariant();
        if (line.StartsWith("||")) { rule.HostAnchor = true; line = line[2..]; }
        else if (line.StartsWith('|')) { rule.StartAnchor = true; line = line[1..]; }
        if (line.EndsWith('|')) { rule.EndAnchor = true; line = line[..^1]; }
        while (line.StartsWith('*') && !rule.HostAnchor && !rule.StartAnchor) line = line[1..];
        if (line.Length == 0 && !rule.DocumentException && !rule.GenericHide && !rule.ElemHide) return;

        // Filtre attaché à un domaine : « ||site.com… »
        if (rule.HostAnchor)
        {
            int end = 0;
            while (end < line.Length && line[end] is not ('^' or '/' or '*' or ':' or '?' or '|')) end++;
            var host = line[..end];
            bool wildcard = end < line.Length && line[end] == '*';
            if (host.Length > 0 && !wildcard && host.Contains('.'))
            {
                rule.Pattern = line[end..];
                rule.HostAnchor = false;
                // Domaine bloqué sans condition : empreinte seulement
                if (!exception && rule.Pattern is "" or "^" && rule.Types == RType.Any && rule.Party == 0 && !rule.Important &&
                    rule.Domains == null && rule.NotDomains == null && !rule.EndAnchor)
                {
                    if (_hosts.Add(AdBlocker.Fnv(host))) Count++;
                    return;
                }
                Add(exception ? _hostExceptions : _hostRules, host, rule);
                return;
            }
        }

        rule.Pattern = line;
        var token = BestToken(line, rule.StartAnchor || rule.HostAnchor);
        if (token != null) { Add(exception ? _tokenExceptions : _tokenRules, token, rule); return; }
        (exception ? _looseExceptions : _looseRules).Add(rule);
        Count++;
    }

    void Add(Dictionary<string, List<NetRule>> map, string key, NetRule rule)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<NetRule>(1);
        list.Add(rule);
        Count++;
    }

    /// <summary>Lit les options d'un filtre. Faux si une option n'est pas prise en charge (filtre ignoré).</summary>
    static bool ParseOptions(string text, NetRule rule)
    {
        RType include = 0, exclude = 0;
        foreach (var raw in text.Split(','))
        {
            var opt = raw.Trim().ToLowerInvariant();
            bool not = opt.StartsWith('~');
            var name = not ? opt[1..] : opt;
            RType t = name switch
            {
                "script" => RType.Script,
                "image" => RType.Image,
                "stylesheet" or "css" => RType.Stylesheet,
                "subdocument" or "frame" => RType.Subdocument,
                "xmlhttprequest" or "xhr" => RType.Xhr,
                "media" => RType.Media,
                "font" => RType.Font,
                "websocket" => RType.Websocket,
                "ping" or "beacon" => RType.Ping,
                "object" or "object-subrequest" => RType.Object,
                "other" => RType.Other,
                "popup" => RType.Popup,
                _ => 0,
            };
            if (t != 0) { if (not) exclude |= t; else include |= t; continue; }

            switch (name)
            {
                case "third-party" or "3p": rule.Party = (sbyte)(not ? -1 : 1); break;
                case "first-party" or "1p": rule.Party = (sbyte)(not ? 1 : -1); break;
                case "important": rule.Important = true; break;
                case "match-case": break;
                case "document" or "doc": rule.DocumentException = true; break;
                case "generichide" or "ghide": rule.GenericHide = true; break;
                case "elemhide" or "ehide": rule.ElemHide = true; break;
                default:
                    if (name.StartsWith("domain=") || name.StartsWith("from="))
                    {
                        var list = name[(name.IndexOf('=') + 1)..].Split('|', StringSplitOptions.RemoveEmptyEntries);
                        var yes = list.Where(d => !d.StartsWith('~') && !d.Contains('*')).ToArray();
                        var no = list.Where(d => d.StartsWith('~')).Select(d => d[1..]).ToArray();
                        if (yes.Length > 0) rule.Domains = yes;
                        if (no.Length > 0) rule.NotDomains = no;
                        if (yes.Length == 0 && no.Length == 0) return false;
                        break;
                    }
                    // redirect, csp, removeparam, rewrite… : un blocage simple casserait le site
                    return false;
            }
        }
        if (include != 0 || exclude != 0) rule.Types = (include != 0 ? include : RType.Any) & ~exclude;
        // « $document » seul (bloquer une page entière) : jamais en blocage, seulement en exception
        if (rule.DocumentException && include == 0) rule.Types = RType.Document;
        return true;
    }

    /// <summary>
    /// Mot-clé d'un filtre : une suite de lettres et chiffres entière (bornée par des séparateurs, pas
    /// par « * »), pour retrouver le filtre à partir des mots de l'adresse.
    /// </summary>
    static string? BestToken(string pattern, bool anchoredStart)
    {
        string? best = null;
        int i = 0;
        while (i < pattern.Length)
        {
            if (!IsTokenChar(pattern[i])) { i++; continue; }
            int start = i;
            while (i < pattern.Length && IsTokenChar(pattern[i])) i++;
            bool leftOk = start > 0 ? pattern[start - 1] != '*' : anchoredStart;
            bool rightOk = i < pattern.Length && pattern[i] != '*';
            if (leftOk && rightOk && i - start >= 2 && (best == null || i - start > best.Length))
                best = pattern[start..i];
        }
        return best;
    }

    static bool IsTokenChar(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '%';

    // ───────── Filtres d'apparence ─────────

    static readonly string[] Unsupported =
    {
        ":has-text(", ":-abp-", ":xpath(", ":upward(", ":remove(", ":style(", ":matches-", ":min-text-length(",
        ":watch-attr(", ":others(", ":remove-attr(", ":remove-class(", "+js(", ":contains(", ":nth-ancestor(",
    };

    void AddCosmetic(string domains, string selector, bool exception)
    {
        selector = selector.Trim();
        if (selector.Length == 0 || selector.Contains('{') || selector.Contains('}')) return;
        foreach (var u in Unsupported) if (selector.Contains(u, StringComparison.OrdinalIgnoreCase)) return;

        if (domains.Length == 0)
        {
            if (exception) { _genericExceptions.Add(selector); return; }
            AddGeneric(selector);
            Count++;
            return;
        }
        foreach (var raw in domains.Split(','))
        {
            var d = raw.Trim().ToLowerInvariant();
            if (d.Length == 0 || d.StartsWith('~') || d.Contains('*')) continue;
            if (exception)
            {
                if (!_specificExceptions.TryGetValue(d, out var set)) _specificExceptions[d] = set = new(StringComparer.Ordinal);
                set.Add(selector);
            }
            else
            {
                if (!_specific.TryGetValue(d, out var list)) _specific[d] = list = new List<string>(2);
                list.Add(selector);
                Count++;
            }
        }
    }

    void AddGeneric(string selector)
    {
        // « .pub-banner > div » : n'est utile que si la page contient la classe « pub-banner »
        if (selector.Length > 1 && selector[0] is '.' or '#')
        {
            int i = 1;
            while (i < selector.Length && (char.IsLetterOrDigit(selector[i]) || selector[i] is '-' or '_')) i++;
            if (i > 1 && (i == selector.Length || selector[i] is ' ' or '.' or ':' or '>' or '+' or '~' or '['))
            {
                var key = selector[1..i];
                var map = selector[0] == '.' ? _byClass : _byId;
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<string>(1);
                list.Add(selector);
                return;
            }
        }
        _generic.Add(selector);
    }

    public void Freeze()
    {
        // Les exceptions générales (« #@#.pub ») retirent le sélecteur partout
        if (_genericExceptions.Count > 0)
        {
            _generic.RemoveAll(_genericExceptions.Contains);
            foreach (var list in _byClass.Values) list.RemoveAll(_genericExceptions.Contains);
            foreach (var list in _byId.Values) list.RemoveAll(_genericExceptions.Contains);
        }
        _genericCss = Css(_generic);
        _hosts.TrimExcess();
    }

    /// <summary>Une règle par sélecteur : un sélecteur invalide n'annule pas les autres.</summary>
    static string Css(IEnumerable<string> selectors)
    {
        var sb = new StringBuilder();
        foreach (var s in selectors) sb.Append(s).Append("{display:none!important}\n");
        return sb.ToString();
    }

    public string CosmeticCss(string pageHost, IEnumerable<string> classes, IEnumerable<string> ids)
    {
        var url = "https://" + pageHost + "/";
        // « @@||site.com^$elemhide » : rien n'est masqué ; « $generichide » : seulement les filtres du site
        bool noHide = Exception(url, pageHost, pageHost, RType.Document, r => r.ElemHide || r.DocumentException);
        if (noHide) return "";
        bool noGeneric = Exception(url, pageHost, pageHost, RType.Document, r => r.GenericHide);

        var excepted = new HashSet<string>(StringComparer.Ordinal);
        var specific = new List<string>();
        foreach (var d in Suffixes(pageHost))
        {
            if (_specificExceptions.TryGetValue(d, out var ex)) excepted.UnionWith(ex);
            if (_specific.TryGetValue(d, out var list)) specific.AddRange(list);
        }

        var sb = new StringBuilder(Css(specific.Where(s => !excepted.Contains(s))));
        if (!noGeneric)
        {
            if (excepted.Count == 0) sb.Append(_genericCss);
            else sb.Append(Css(_generic.Where(s => !excepted.Contains(s))));
            var found = new List<string>();
            foreach (var c in classes) if (_byClass.TryGetValue(c, out var l)) found.AddRange(l);
            foreach (var i in ids) if (_byId.TryGetValue(i, out var l)) found.AddRange(l);
            sb.Append(Css(found.Where(s => !excepted.Contains(s))));
        }
        return sb.ToString();
    }

    // ───────── Filtres réseau ─────────

    public bool IsBlockedHost(string host)
    {
        // Sans créer de chaînes : a.b.pub.com, b.pub.com, pub.com
        var h = host.AsSpan();
        while (h.IndexOf('.') >= 0)
        {
            if (_hosts.Contains(AdBlocker.Fnv(h))) return true;
            h = h[(h.IndexOf('.') + 1)..];
        }
        return false;
    }

    public bool ShouldBlock(string url, string host, string? pageHost, RType type)
    {
        bool thirdParty = pageHost == null || BaseDomain(host) != BaseDomain(pageHost);
        NetRule? hit = null;
        // Domaine de régie : bloqué (pour une pop-up, seulement si elle mène vers un autre site)
        bool blocked = IsBlockedHost(host) && (type != RType.Popup || thirdParty);

        if (!blocked) hit = Find(url, host, pageHost, type, thirdParty, _hostRules, _tokenRules, _looseRules, null);
        if (!blocked && hit == null) return false;
        if (hit?.Important == true) return true;

        // Exceptions : « @@||site.com^ », ou page entière autorisée (« @@||site.com^$document »)
        if (pageHost != null && Exception("https://" + pageHost + "/", pageHost, pageHost, RType.Document, r => r.DocumentException))
            return false;
        return Find(url, host, pageHost, type, thirdParty, _hostExceptions, _tokenExceptions, _looseExceptions,
                    r => !r.GenericHide && !r.ElemHide && !r.DocumentException) == null;
    }

    bool Exception(string url, string host, string? pageHost, RType type, Func<NetRule, bool> kind) =>
        Find(url, host, pageHost, type, false, _hostExceptions, _tokenExceptions, _looseExceptions, kind, anyType: true) != null;

    NetRule? Find(string url, string host, string? pageHost, RType type, bool thirdParty,
                  Dictionary<string, List<NetRule>> hostMap, Dictionary<string, List<NetRule>> tokenMap,
                  List<NetRule> loose, Func<NetRule, bool>? kind, bool anyType = false)
    {
        int hostStart = url.IndexOf(host, StringComparison.Ordinal);
        int hostEnd = hostStart < 0 ? 0 : hostStart + host.Length;

        if (hostMap.Count > 0)
            foreach (var d in Suffixes(host))
                if (hostMap.TryGetValue(d, out var list))
                    foreach (var r in list)
                        if (Applies(r, type, thirdParty, pageHost, kind, anyType) && Glob(url, hostEnd, r.Pattern, r.EndAnchor))
                            return r;

        if (tokenMap.Count > 0)
        {
            int i = 0;
            while (i < url.Length)
            {
                if (!IsTokenChar(url[i])) { i++; continue; }
                int start = i;
                while (i < url.Length && IsTokenChar(url[i])) i++;
                if (i - start < 2) continue;
                if (tokenMap.TryGetValue(url[start..i], out var list))
                    foreach (var r in list)
                        if (Applies(r, type, thirdParty, pageHost, kind, anyType) && Matches(r, url, hostStart, hostEnd))
                            return r;
            }
        }
        foreach (var r in loose)
            if (Applies(r, type, thirdParty, pageHost, kind, anyType) && Matches(r, url, hostStart, hostEnd))
                return r;
        return null;
    }

    static bool Applies(NetRule r, RType type, bool thirdParty, string? pageHost, Func<NetRule, bool>? kind, bool anyType)
    {
        if (kind != null && !kind(r)) return false;
        if (!anyType && (r.Types & type) == 0) return false;
        if (r.Party == 1 && !thirdParty || r.Party == -1 && thirdParty) return false;
        if (r.Domains != null && (pageHost == null || !r.Domains.Any(d => AdBlocker.HostMatches(pageHost, d)))) return false;
        if (r.NotDomains != null && pageHost != null && r.NotDomains.Any(d => AdBlocker.HostMatches(pageHost, d))) return false;
        return true;
    }

    static bool Matches(NetRule r, string url, int hostStart, int hostEnd)
    {
        if (r.StartAnchor) return Glob(url, 0, r.Pattern, r.EndAnchor);
        if (r.HostAnchor)
        {
            // Au début du nom de domaine, ou d'un de ses sous-domaines
            if (hostStart < 0) return false;
            for (int p = hostStart; p < hostEnd; p++)
                if ((p == hostStart || url[p - 1] == '.') && Glob(url, p, r.Pattern, r.EndAnchor)) return true;
            return false;
        }
        // N'importe où : on part des endroits où apparaît le début littéral du filtre
        int lit = 0;
        while (lit < r.Pattern.Length && r.Pattern[lit] is not ('*' or '^')) lit++;
        if (lit == 0)
        {
            for (int p = 0; p < url.Length; p++) if (Glob(url, p, r.Pattern, r.EndAnchor)) return true;
            return false;
        }
        var head = r.Pattern.AsSpan(0, lit);
        int from = 0;
        while (from <= url.Length - lit)
        {
            int at = url.AsSpan(from).IndexOf(head, StringComparison.Ordinal);
            if (at < 0) return false;
            if (Glob(url, from + at, r.Pattern, r.EndAnchor)) return true;
            from += at + 1;
        }
        return false;
    }

    /// <summary>
    /// Compare l'adresse, à partir de start, au motif : « * » = n'importe quoi, « ^ » = séparateur
    /// (ni lettre, ni chiffre, ni « _-.% ») ou fin de l'adresse.
    /// </summary>
    static bool Glob(string s, int start, string p, bool endAnchor)
    {
        int si = start, pi = 0, star = -1, mark = 0;
        while (true)
        {
            if (pi == p.Length)
            {
                if (!endAnchor || si == s.Length) return true;
            }
            else if (p[pi] == '*') { star = pi++; mark = si; continue; }
            else if (si < s.Length && (p[pi] == '^' ? IsSeparator(s[si]) : p[pi] == s[si])) { pi++; si++; continue; }
            else if (si == s.Length && p[pi] == '^') { pi++; continue; }

            if (star >= 0 && mark < s.Length) { pi = star + 1; si = ++mark; continue; }
            return false;
        }
    }

    static bool IsSeparator(char c) => !(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '%');

    /// <summary>a.b.site.com → a.b.site.com, b.site.com, site.com</summary>
    static IEnumerable<string> Suffixes(string host)
    {
        int i = 0;
        while (true)
        {
            var rest = host[i..];
            if (!rest.Contains('.')) yield break;
            yield return rest;
            int dot = host.IndexOf('.', i);
            if (dot < 0) yield break;
            i = dot + 1;
        }
    }

    static readonly HashSet<string> SecondLevel = new() { "co", "com", "net", "org", "gov", "gouv", "ac", "edu", "ne", "or" };

    /// <summary>Domaine « principal » (site.com, site.co.uk) pour savoir si une requête vient d'un tiers.</summary>
    static string BaseDomain(string host)
    {
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        int take = parts[^1].Length == 2 && SecondLevel.Contains(parts[^2]) ? 3 : 2;
        return string.Join('.', parts[^take..]);
    }
}
