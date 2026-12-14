using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Plume;

/// <summary>
/// chrome.declarativeNetRequest (DNR) : les règles de filtrage du réseau des extensions (uBlock Origin Lite…),
/// appliquées par Plume lui-même aux requêtes des onglets (voir DeclarativeNetRequest.Cef.cs et PlumeResourceHandler).
///
/// • Règles statiques : les « rule_resources » du manifeste (activées par défaut, ou choisies par updateEnabledRulesets) ;
///   règles dynamiques (gardées dans extdata\&lt;id&gt;.dnr.json) et de session (en mémoire).
/// • Conditions : urlFilter (||, |, *, ^), regexFilter, requestDomains, initiatorDomains (et leurs exclusions),
///   resourceTypes, requestMethods, domainType, tabIds, isUrlFilterCaseSensitive.
/// • Actions : block, allow, allowAllRequests, upgradeScheme, redirect (url, extensionPath, regexSubstitution, transform).
///   modifyHeaders et les conditions sur les en-têtes de réponse ne sont pas gérés : ces règles sont ignorées.
///
/// Rapidité (fil réseau du moteur) : les règles sont rangées dans des tables de hachage — par domaine de la requête
/// (requestDomains, urlFilter « ||domaine^ » ou « ||domaine/ »), par mot de l'adresse (urlFilter contenant un mot
/// entier), par domaine de l'initiateur — et seule une petite liste est testée en entier. Les tables publiées sont
/// immuables : une requête les lit sans verrou ; toute modification les reconstruit sur une file à part.
/// </summary>
public static partial class DeclarativeNetRequest
{
    // ───────── Types de ressources et méthodes (comme Chrome) ─────────

    public const int TMainFrame = 0, TSubFrame = 1, TStylesheet = 2, TScript = 3, TImage = 4, TFont = 5, TObject = 6, TXhr = 7,
        TPing = 8, TCspReport = 9, TMedia = 10, TWebSocket = 11, TWebTransport = 12, TWebBundle = 13, TOther = 14;

    static readonly string[] TypeNames =
    {
        "main_frame", "sub_frame", "stylesheet", "script", "image", "font", "object", "xmlhttprequest",
        "ping", "csp_report", "media", "websocket", "webtransport", "webbundle", "other",
    };

    const int AllTypes = (1 << 15) - 1;
    const int FrameTypes = (1 << TMainFrame) | (1 << TSubFrame);
    static readonly string[] MethodNames = { "connect", "delete", "get", "head", "options", "patch", "post", "put", "other" };
    const int AllMethods = (1 << 9) - 1;

    public static int TypeIndex(string? name) => name == null ? -1 : Array.IndexOf(TypeNames, name);

    public static int MethodIndex(string? method)
    {
        var m = string.IsNullOrEmpty(method) ? "get" : method.ToLowerInvariant();
        int i = Array.IndexOf(MethodNames, m);
        return i < 0 ? MethodNames.Length - 1 : i;
    }

    /// <summary>Ordre des actions à priorité égale : allow l'emporte, puis allowAllRequests, block, upgradeScheme, redirect.</summary>
    internal enum Act : byte { Allow = 0, AllowAll = 1, Block = 2, Upgrade = 3, Redirect = 4 }

    sealed class DnrException : Exception
    {
        public DnrException(string message) : base(message) { }
    }

    // ───────── Hachage (FNV-1a 64 bits) : domaines et mots de l'adresse, sans créer de chaîne ─────────

    const ulong FnvOffset = 14695981039346656037UL, FnvPrime = 1099511628211UL;

    static ulong Hash(string s, int start, int end)
    {
        ulong h = FnvOffset;
        for (int i = start; i < end; i++) { h ^= s[i]; h *= FnvPrime; }
        return h;
    }

    static bool IsTokenChar(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

    /// <summary>« ^ » de urlFilter : tout sauf une lettre, un chiffre, _ - . %.</summary>
    static bool IsSeparator(char c) => !(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == '%');

    // ───────── Requête vue par le moteur DNR ─────────

    /// <summary>Une requête : adresse (telle quelle et en minuscules), domaine, initiateur, type, méthode, onglet.</summary>
    public sealed class Request
    {
        public readonly string Url, Lower, Host;
        public readonly int HostStart, HostEnd;
        /// <summary>Domaine (minuscules) du document qui fait la requête, ou null (navigation tapée…).</summary>
        public readonly string? Initiator;
        public readonly int Type, Method, TabId;
        int _party; // 0 inconnu, 1 même site, 2 tiers

        public Request(string url, string? initiatorUrl, int type, int method, int tabId)
        {
            Url = url;
            Lower = url.ToLowerInvariant();
            (HostStart, HostEnd) = HostRange(url);
            Host = Lower.Substring(HostStart, HostEnd - HostStart);
            Initiator = HostOf(initiatorUrl);
            Type = type is >= 0 and <= TOther ? type : TOther;
            Method = method is >= 0 and < 9 ? method : 8;
            TabId = tabId;
        }

        /// <summary>domainType : la requête vient-elle d'un autre site que le document qui la fait ?</summary>
        public bool ThirdParty
        {
            get
            {
                if (_party == 0) _party = Initiator == null || BaseDomain(Host) == BaseDomain(Initiator) ? 1 : 2;
                return _party == 2;
            }
        }
    }

    /// <summary>Début et fin du domaine dans l'adresse (sans identifiants ni port).</summary>
    static (int Start, int End) HostRange(string url)
    {
        int s = url.IndexOf("://", StringComparison.Ordinal);
        if (s < 0) return (0, 0);
        s += 3;
        int e = s;
        while (e < url.Length && url[e] != '/' && url[e] != '?' && url[e] != '#') e++;
        for (int i = e - 1; i >= s; i--) if (url[i] == '@') { s = i + 1; break; }
        int he = e;
        if (s < e && url[s] == '[')
        {
            for (int i = s; i < e; i++) if (url[i] == ']') { he = i + 1; break; }
        }
        else
        {
            for (int i = s; i < e; i++) if (url[i] == ':') { he = i; break; }
        }
        return (s, he);
    }

    static string? HostOf(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var (s, e) = HostRange(url);
        return e > s ? url.Substring(s, e - s).ToLowerInvariant() : null;
    }

    static readonly HashSet<string> SecondLevel = new() { "co", "com", "net", "org", "gov", "gouv", "ac", "edu", "ne", "or" };

    /// <summary>Domaine « principal » (site.com, site.co.uk), comme le bloqueur de Plume.</summary>
    static string BaseDomain(string host)
    {
        if (host.Length == 0 || host[0] == '[') return host;
        int last = host.LastIndexOf('.');
        if (last <= 0) return host;
        // Adresse IP : entière
        if (char.IsAsciiDigit(host[^1])) return host;
        int prev = host.LastIndexOf('.', last - 1);
        if (prev < 0) return host;
        var tld = host.AsSpan(last + 1);
        var second = host.Substring(prev + 1, last - prev - 1);
        if (tld.Length == 2 && SecondLevel.Contains(second))
        {
            int third = host.LastIndexOf('.', prev - 1);
            return third < 0 ? host : host[(third + 1)..];
        }
        return host[(prev + 1)..];
    }

    // ───────── Listes de domaines (requestDomains, initiatorDomains…) ─────────

    internal sealed class DomainSet
    {
        public readonly HashSet<ulong> Hashes = new();

        public static DomainSet? From(JsonElement cond, string key)
        {
            if (!cond.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            var set = new DomainSet();
            foreach (var d in arr.EnumerateArray())
            {
                if (d.ValueKind != JsonValueKind.String) continue;
                var x = (d.GetString() ?? "").Trim().TrimEnd('.').ToLowerInvariant();
                if (x.Length > 0) set.Hashes.Add(Hash(x, 0, x.Length));
            }
            return set.Hashes.Count > 0 ? set : null;
        }

        /// <summary>Le domaine ou un de ses parents est dans la liste.</summary>
        public bool Matches(string host)
        {
            if (host.Length == 0) return false;
            int i = 0;
            while (true)
            {
                if (Hashes.Contains(Hash(host, i, host.Length))) return true;
                int dot = host.IndexOf('.', i);
                if (dot < 0) return false;
                i = dot + 1;
            }
        }
    }

    // ───────── urlFilter : || (début de domaine), | (ancre), * (n'importe quoi), ^ (séparateur) ─────────

    internal sealed class UrlPattern
    {
        readonly byte _anchor; // 0 aucune, 1 « | » début d'adresse, 2 « || » début d'un nom de domaine
        readonly bool _end;    // « | » final : fin d'adresse
        readonly string[] _segs;
        readonly bool[] _caret;
        /// <summary>Domaine exact visé (« ||exemple.com^ »), ou 0.</summary>
        public readonly ulong HostKey;
        /// <summary>Mot entier que toute adresse visée contient forcément, ou 0.</summary>
        public readonly ulong Token;

        static readonly HashSet<string> CommonTokens = new() { "http", "https", "www", "com", "net", "org", "js", "html", "php" };

        public UrlPattern(string filter)
        {
            var p = filter;
            if (p.StartsWith("||", StringComparison.Ordinal)) { _anchor = 2; p = p[2..]; }
            else if (p.StartsWith('|')) { _anchor = 1; p = p[1..]; }
            if (p.Length > 0 && p[^1] == '|') { _end = true; p = p[..^1]; }
            if (p.StartsWith('*')) _anchor = 0;
            if (p.EndsWith('*')) _end = false;
            _segs = p.Split('*', StringSplitOptions.RemoveEmptyEntries);
            _caret = _segs.Select(s => s.Contains('^')).ToArray();

            // « ||domaine^ », « ||domaine/… », « ||domaine:port » : le domaine de la requête finit par ce domaine
            if (_anchor == 2)
            {
                int stop = p.IndexOfAny(new[] { '^', '/', '*', '|', '?', ':' });
                if (stop > 0 && p[stop] is '^' or '/' or ':' && p[stop - 1] != '.')
                {
                    var host = p[..stop].ToLowerInvariant();
                    HostKey = Hash(host, 0, host.Length);
                }
            }
            if (HostKey != 0) return;

            // Sinon un mot entier (lettres et chiffres) bordé de caractères fixes : il est forcément un mot de l'adresse
            var lower = p.ToLowerInvariant();
            int bestScore = int.MinValue;
            for (int i = 0, n = lower.Length; i < n;)
            {
                if (!IsTokenChar(lower[i])) { i++; continue; }
                int j = i;
                while (j < n && IsTokenChar(lower[j])) j++;
                bool before = i > 0 ? lower[i - 1] != '*' : _anchor != 0;
                bool after = j < n ? lower[j] != '*' : _end;
                if (before && after && j - i >= 2)
                {
                    var word = lower[i..j];
                    int score = word.Length - (CommonTokens.Contains(word) ? 100 : 0);
                    if (score > bestScore) { bestScore = score; Token = Hash(lower, i, j); }
                }
                i = j;
            }
        }

        public bool Match(string url, int hostStart, int hostEnd)
        {
            var segs = _segs;
            if (segs.Length == 0) return _anchor != 2 || hostEnd > hostStart;
            if (_anchor == 1)
            {
                int e = At(0, url, 0);
                return e >= 0 && Rest(1, url, e);
            }
            if (_anchor == 2)
            {
                for (int p = hostStart; p < hostEnd; p++)
                {
                    if (p != hostStart && url[p - 1] != '.') continue;
                    int e = At(0, url, p);
                    if (e >= 0 && Rest(1, url, e)) return true;
                }
                return false;
            }
            return Rest(0, url, 0);
        }

        /// <summary>Segments suivants, chacun le plus à gauche possible (le dernier collé à la fin si « | » final).</summary>
        bool Rest(int si, string url, int pos)
        {
            var segs = _segs;
            for (; si < segs.Length; si++)
            {
                if (si == segs.Length - 1 && _end)
                {
                    for (int p = Math.Max(pos, url.Length - segs[si].Length); p <= url.Length; p++)
                        if (At(si, url, p) == url.Length) return true;
                    return false;
                }
                pos = Find(si, url, pos);
                if (pos < 0) return false;
            }
            return !_end || pos == url.Length;
        }

        /// <summary>Premier endroit (à partir de from) où le segment correspond : renvoie sa fin, ou -1.</summary>
        int Find(int si, string url, int from)
        {
            var seg = _segs[si];
            if (!_caret[si])
            {
                int i = url.IndexOf(seg, from, StringComparison.Ordinal);
                return i < 0 ? -1 : i + seg.Length;
            }
            for (int p = from; p <= url.Length; p++)
            {
                int e = At(si, url, p);
                if (e >= 0) return e;
            }
            return -1;
        }

        /// <summary>Le segment correspond-il exactement à partir de p ? Renvoie sa fin, ou -1. « ^ » vaut aussi la fin de l'adresse.</summary>
        int At(int si, string url, int p)
        {
            var seg = _segs[si];
            int i = p;
            for (int k = 0; k < seg.Length; k++)
            {
                char c = seg[k];
                if (c == '^')
                {
                    if (i == url.Length) continue;
                    if (!IsSeparator(url[i])) return -1;
                    i++;
                }
                else
                {
                    if (i >= url.Length || url[i] != c) return -1;
                    i++;
                }
            }
            return i;
        }
    }

    // ───────── Redirection par transformation de l'adresse ─────────

    internal sealed class Transform
    {
        public string? Scheme, Host, Port, Path, Query, Fragment, Username, Password;
        public HashSet<string>? Remove;
        public List<(string Key, string Value, bool ReplaceOnly)>? Add;

        public static Transform Parse(JsonElement t)
        {
            string? S(string k) => t.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var r = new Transform
            {
                Scheme = S("scheme"), Host = S("host"), Port = S("port"), Path = S("path"), Query = S("query"),
                Fragment = S("fragment"), Username = S("username"), Password = S("password"),
            };
            if (t.TryGetProperty("queryTransform", out var q) && q.ValueKind == JsonValueKind.Object)
            {
                if (q.TryGetProperty("removeParams", out var rp) && rp.ValueKind == JsonValueKind.Array)
                    r.Remove = rp.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal);
                if (q.TryGetProperty("addOrReplaceParams", out var ap) && ap.ValueKind == JsonValueKind.Array)
                {
                    r.Add = new();
                    foreach (var a in ap.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String) continue;
                        var val = a.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                        r.Add.Add((k.GetString()!, val, a.TryGetProperty("replaceOnly", out var ro) && ro.ValueKind == JsonValueKind.True));
                    }
                }
            }
            return r;
        }

        public string? Apply(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            var scheme = Scheme ?? u.Scheme;
            var host = Host ?? u.Host;
            string port = Port ?? (u.IsDefaultPort ? "" : u.Port.ToString());
            var path = Path ?? u.AbsolutePath;
            if (path.Length == 0 || path[0] != '/') path = "/" + path;
            string query;
            if (Query != null) query = Query.Length == 0 || Query[0] == '?' ? Query : "?" + Query;
            else query = TransformQuery(u.Query);
            if (query == "?") query = "";
            string fragment = Fragment != null ? (Fragment.Length == 0 || Fragment[0] == '#' ? Fragment : "#" + Fragment) : u.Fragment;
            var user = u.UserInfo;
            if (Username != null || Password != null)
            {
                var parts = user.Split(':', 2);
                var name = Username ?? parts[0];
                var pass = Password ?? (parts.Length > 1 ? parts[1] : "");
                user = pass.Length > 0 ? name + ":" + pass : name;
            }
            var sb = new StringBuilder(url.Length + 16);
            sb.Append(scheme).Append("://");
            if (user.Length > 0) sb.Append(user).Append('@');
            sb.Append(host);
            if (port.Length > 0) sb.Append(':').Append(port);
            sb.Append(path).Append(query).Append(fragment);
            return sb.ToString();
        }

        string TransformQuery(string query)
        {
            if (Remove == null && Add == null) return query;
            var parts = (query.StartsWith('?') ? query[1..] : query).Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
            static string KeyOf(string p) { int eq = p.IndexOf('='); return eq < 0 ? p : p[..eq]; }
            if (Remove != null) parts.RemoveAll(p => Remove.Contains(KeyOf(p)));
            if (Add != null)
                foreach (var (key, value, replaceOnly) in Add)
                {
                    int at = parts.FindIndex(p => KeyOf(p) == key);
                    if (at >= 0) parts[at] = key + "=" + value;
                    else if (!replaceOnly) parts.Add(key + "=" + value);
                }
            return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
        }
    }

    // ───────── Une règle compilée ─────────

    internal sealed class Rule
    {
        public int Id, Priority = 1;
        public Act Action;
        /// <summary>0 statique, 1 dynamique, 2 session (à égalité, session &gt; dynamique &gt; statique).</summary>
        public byte Source;
        public string Ruleset = "";
        public int Types = AllTypes & ~(1 << TMainFrame), Methods = AllMethods;
        public byte Party; // 0 indifférent, 1 firstParty, 2 thirdParty
        public DomainSet? Req, ExReq, Init, ExInit;
        public HashSet<int>? Tabs, ExTabs;
        public UrlPattern? Filter;
        public bool CaseSensitive;
        public string? RegexSource, RegexLiteral;
        Regex? _regex;
        bool _regexBad;
        public string? RedirectUrl, ExtensionPath, Substitution;
        public Transform? Transform;

        /// <summary>Expression régulière, compilée à la première utilisation (garde-fou de temps : 20 ms).</summary>
        public Regex? Regex
        {
            get
            {
                if (_regex != null || _regexBad || RegexSource == null) return _regex;
                try { _regex = new Regex(RegexSource, ReOptions(CaseSensitive), TimeSpan.FromMilliseconds(20)); }
                catch { _regexBad = true; }
                return _regex;
            }
        }

        public bool Matches(Request r)
        {
            if ((Types & (1 << r.Type)) == 0 || (Methods & (1 << r.Method)) == 0) return false;
            if (Tabs != null && !Tabs.Contains(r.TabId)) return false;
            if (ExTabs != null && ExTabs.Contains(r.TabId)) return false;
            if (Req != null && !Req.Matches(r.Host)) return false;
            if (ExReq != null && ExReq.Matches(r.Host)) return false;
            if (Init != null && (r.Initiator == null || !Init.Matches(r.Initiator))) return false;
            if (ExInit != null && r.Initiator != null && ExInit.Matches(r.Initiator)) return false;
            if (Party != 0 && r.ThirdParty != (Party == 2)) return false;
            if (Filter != null) return Filter.Match(CaseSensitive ? r.Url : r.Lower, r.HostStart, r.HostEnd);
            if (RegexSource != null)
            {
                if (RegexLiteral != null && (CaseSensitive ? r.Url : r.Lower).IndexOf(RegexLiteral, StringComparison.Ordinal) < 0) return false;
                var re = Regex;
                if (re == null) return false;
                try { return re.IsMatch(r.Url); }
                catch (RegexMatchTimeoutException) { return false; }
            }
            return true;
        }
    }

    static RegexOptions ReOptions(bool caseSensitive) =>
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | (caseSensitive ? System.Text.RegularExpressions.RegexOptions.None : System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>La règle a passé la meilleure trouvée : priorité, puis type d'action, puis origine (session, dynamique, statique).</summary>
    static bool Beats(Rule a, Rule? b)
    {
        if (b == null) return true;
        if (a.Priority != b.Priority) return a.Priority > b.Priority;
        if (a.Action != b.Action) return a.Action < b.Action;
        return a.Source > b.Source;
    }

    /// <summary>
    /// Compile une règle. Null avec error = null : règle valable mais que Plume ne sait pas appliquer (modifyHeaders,
    /// conditions sur les en-têtes de réponse, topDomains) ; null avec une erreur : règle invalide.
    /// </summary>
    internal static Rule? Compile(JsonElement e, byte source, string ruleset, out string? error)
    {
        error = null;
        if (e.ValueKind != JsonValueKind.Object) { error = "Rule must be an object."; return null; }
        if (!e.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id) || id < 1) { error = "Rule with an invalid ID."; return null; }
        var rule = new Rule { Id = id, Source = source, Ruleset = ruleset };
        if (e.TryGetProperty("priority", out var pr) && pr.ValueKind == JsonValueKind.Number)
        {
            if (!pr.TryGetInt32(out var pv) || pv < 1) { error = $"Rule with id {id} has an invalid priority."; return null; }
            rule.Priority = pv;
        }
        if (!e.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.Object ||
            !action.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
        { error = $"Rule with id {id} does not specify an action type."; return null; }
        switch (typeEl.GetString())
        {
            case "block": rule.Action = Act.Block; break;
            case "allow": rule.Action = Act.Allow; break;
            case "allowAllRequests": rule.Action = Act.AllowAll; break;
            case "upgradeScheme": rule.Action = Act.Upgrade; break;
            case "redirect": rule.Action = Act.Redirect; break;
            case "modifyHeaders": return null;
            default: error = $"Rule with id {id} has an invalid action type."; return null;
        }

        var cond = e.TryGetProperty("condition", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
        if (cond.ValueKind == JsonValueKind.Object)
        {
            // Conditions que Plume ne sait pas évaluer avant la réponse : règle ignorée
            if (cond.TryGetProperty("responseHeaders", out _) || cond.TryGetProperty("excludedResponseHeaders", out _) ||
                cond.TryGetProperty("topDomains", out _) || cond.TryGetProperty("excludedTopDomains", out _))
                return null;

            rule.CaseSensitive = cond.TryGetProperty("isUrlFilterCaseSensitive", out var cs) && cs.ValueKind == JsonValueKind.True;
            bool hasUrl = cond.TryGetProperty("urlFilter", out var uf) && uf.ValueKind == JsonValueKind.String;
            bool hasRe = cond.TryGetProperty("regexFilter", out var rf) && rf.ValueKind == JsonValueKind.String;
            if (hasUrl && hasRe) { error = $"Rule with id {id} specifies both urlFilter and regexFilter."; return null; }
            if (hasUrl)
            {
                var f = uf.GetString() ?? "";
                if (f.Length == 0) { error = $"Rule with id {id} has an empty urlFilter."; return null; }
                rule.Filter = new UrlPattern(rule.CaseSensitive ? f : f.ToLowerInvariant());
            }
            if (hasRe)
            {
                var re = rf.GetString() ?? "";
                if (!RegexSupported(re, rule.CaseSensitive)) { error = $"Rule with id {id} specifies an incorrect value for the \"regexFilter\" key."; return null; }
                rule.RegexSource = re;
                rule.RegexLiteral = RegexLiteral(re, rule.CaseSensitive);
                // Règles ajoutées à l'exécution : compilées tout de suite (une expression refusée l'est à l'ajout)
                if (source != 0 && rule.Regex == null) { error = $"Rule with id {id} specifies an incorrect value for the \"regexFilter\" key."; return null; }
            }

            rule.Req = DomainSet.From(cond, "requestDomains");
            rule.ExReq = DomainSet.From(cond, "excludedRequestDomains");
            rule.Init = DomainSet.From(cond, "initiatorDomains") ?? DomainSet.From(cond, "domains");
            rule.ExInit = DomainSet.From(cond, "excludedInitiatorDomains") ?? DomainSet.From(cond, "excludedDomains");

            int? types = TypeMask(cond, "resourceTypes");
            int? excluded = TypeMask(cond, "excludedResourceTypes");
            if (types != null || excluded != null) rule.Types = (types ?? AllTypes) & ~(excluded ?? 0);

            int? methods = MethodMask(cond, "requestMethods");
            int? exMethods = MethodMask(cond, "excludedRequestMethods");
            if (methods != null || exMethods != null) rule.Methods = (methods ?? AllMethods) & ~(exMethods ?? 0);

            if (cond.TryGetProperty("domainType", out var dt) && dt.ValueKind == JsonValueKind.String)
                rule.Party = dt.GetString() switch { "firstParty" => 1, "thirdParty" => 2, _ => 0 };

            rule.Tabs = IntSet(cond, "tabIds");
            rule.ExTabs = IntSet(cond, "excludedTabIds");
        }

        if (rule.Action == Act.AllowAll)
        {
            // allowAllRequests ne vaut que pour les cadres (page, iframe) et tout ce qu'ils chargent
            rule.Types &= FrameTypes;
            if (rule.Types == 0) { error = $"Rule with id {id} is an allowAllRequests rule without main_frame or sub_frame."; return null; }
        }
        if (rule.Types == 0 || rule.Methods == 0) return null;

        if (rule.Action == Act.Redirect)
        {
            if (!action.TryGetProperty("redirect", out var red) || red.ValueKind != JsonValueKind.Object)
            { error = $"Rule with id {id} does not specify the redirect."; return null; }
            string? S(string k) => red.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            rule.RedirectUrl = S("url");
            rule.ExtensionPath = S("extensionPath");
            var sub = S("regexSubstitution");
            if (sub != null)
            {
                if (rule.RegexSource == null) { error = $"Rule with id {id} uses regexSubstitution without regexFilter."; return null; }
                rule.Substitution = Substitution(sub);
            }
            if (red.TryGetProperty("transform", out var tr) && tr.ValueKind == JsonValueKind.Object) rule.Transform = Transform.Parse(tr);
            if (rule.RedirectUrl == null && rule.ExtensionPath == null && rule.Substitution == null && rule.Transform == null)
            { error = $"Rule with id {id} does not specify the redirect."; return null; }
        }
        return rule;
    }

    static int? TypeMask(JsonElement cond, string key)
    {
        if (!cond.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        int mask = 0;
        foreach (var t in arr.EnumerateArray())
        {
            int i = TypeIndex(t.ValueKind == JsonValueKind.String ? t.GetString() : null);
            if (i >= 0) mask |= 1 << i;
        }
        return mask;
    }

    static int? MethodMask(JsonElement cond, string key)
    {
        if (!cond.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        int mask = 0;
        foreach (var t in arr.EnumerateArray())
        {
            int i = t.ValueKind == JsonValueKind.String ? Array.IndexOf(MethodNames, (t.GetString() ?? "").ToLowerInvariant()) : -1;
            if (i >= 0) mask |= 1 << i;
        }
        return mask;
    }

    static HashSet<int>? IntSet(JsonElement cond, string key)
    {
        if (!cond.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var set = new HashSet<int>();
        foreach (var t in arr.EnumerateArray()) if (t.TryGetInt32(out var v)) set.Add(v);
        return set;
    }

    /// <summary>regexSubstitution (\0 à \9 comme RE2) → remplacement .NET (${0} à ${9}, « $ » littéral doublé).</summary>
    static string Substitution(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[i + 1];
                if (n >= '0' && n <= '9') { sb.Append("${").Append(n).Append('}'); i++; continue; }
                if (n == '\\') { sb.Append('\\'); i++; continue; }
                sb.Append(c);
            }
            else if (c == '$') sb.Append("$$");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Expression acceptée par Chrome (RE2) : pas de lookaround ni de rappel arrière (\1, \k), et compilable par .NET.
    /// </summary>
    internal static bool RegexSupported(string re, bool caseSensitive)
    {
        if (re.Length == 0 || re.Length > 2000) return false;
        if (re.Contains("(?=") || re.Contains("(?!") || re.Contains("(?<=") || re.Contains("(?<!") || re.Contains("\\k<")) return false;
        for (int i = 0; i + 1 < re.Length; i++)
        {
            if (re[i] != '\\') continue;
            if (re[i + 1] >= '1' && re[i + 1] <= '9') return false;
            i++;
        }
        try { _ = new Regex(re, ReOptions(caseSensitive)); return true; }
        catch { return false; }
    }

    /// <summary>
    /// Plus long morceau de texte fixe (lettres et chiffres) que toute adresse visée par l'expression contient forcément :
    /// un simple IndexOf écarte la plupart des requêtes avant de lancer l'expression. Null si on ne peut pas l'affirmer.
    /// </summary>
    internal static string? RegexLiteral(string re, bool caseSensitive)
    {
        if (re.Contains("(?i", StringComparison.Ordinal)) return null;
        var run = new StringBuilder();
        string best = "";
        int depth = 0;
        void End(bool optionalLast)
        {
            if (optionalLast && run.Length > 0) run.Length--;
            if (depth == 0 && run.Length > best.Length) best = run.ToString();
            run.Clear();
        }
        int i = 0, n = re.Length;
        while (i < n)
        {
            char c = re[i];
            if (c == '\\')
            {
                End(false);
                // \d, \w, \b, \x41, A… : la suite (lettres, chiffres) n'est pas du texte fixe
                if (i + 1 < n && char.IsAsciiLetterOrDigit(re[i + 1])) { i += 2; while (i < n && char.IsAsciiLetterOrDigit(re[i])) i++; }
                else i += 2;
                continue;
            }
            if (c == '[')
            {
                End(false);
                i++;
                if (i < n && re[i] == '^') i++;
                if (i < n && re[i] == ']') i++;
                while (i < n && re[i] != ']') { if (re[i] == '\\') i++; i++; }
                i++;
                continue;
            }
            if (c == '{')
            {
                End(true);
                while (i < n && re[i] != '}') i++;
                i++;
                continue;
            }
            if (c == '(') { End(false); depth++; i++; continue; }
            if (c == ')') { End(false); depth = Math.Max(0, depth - 1); i++; continue; }
            if (c == '|') { if (depth == 0) return null; End(false); i++; continue; }
            if (c == '?' || c == '*') { End(true); i++; continue; }
            if (char.IsAsciiLetterOrDigit(c)) { run.Append(caseSensitive ? c : char.ToLowerInvariant(c)); i++; continue; }
            End(false);
            i++;
        }
        End(false);
        return best.Length >= 3 ? best : null;
    }

    // ───────── Un ensemble de règles indexé ─────────

    internal sealed class RuleSet
    {
        public readonly string Id;
        public int Count;
        Dictionary<ulong, Rule[]> _host = new(), _token = new(), _init = new();
        Rule[] _generic = Array.Empty<Rule>();

        RuleSet(string id) => Id = id;

        public static RuleSet Build(string id, IEnumerable<Rule> rules)
        {
            var set = new RuleSet(id);
            var host = new Dictionary<ulong, List<Rule>>();
            var token = new Dictionary<ulong, List<Rule>>();
            var init = new Dictionary<ulong, List<Rule>>();
            var generic = new List<Rule>();
            static void Add(Dictionary<ulong, List<Rule>> d, ulong k, Rule r)
            {
                if (!d.TryGetValue(k, out var l)) d[k] = l = new List<Rule>(2);
                l.Add(r);
            }
            foreach (var r in rules)
            {
                set.Count++;
                if (r.Req != null) foreach (var h in r.Req.Hashes) Add(host, h, r);
                else if (r.Filter is { HostKey: not 0 } hf) Add(host, hf.HostKey, r);
                else if (r.Filter is { Token: not 0 } tf) Add(token, tf.Token, r);
                else if (r.Init != null) foreach (var h in r.Init.Hashes) Add(init, h, r);
                else generic.Add(r);
            }
            static Dictionary<ulong, Rule[]> Freeze(Dictionary<ulong, List<Rule>> d)
            {
                var f = new Dictionary<ulong, Rule[]>(d.Count);
                foreach (var (k, v) in d) f[k] = v.ToArray();
                return f;
            }
            set._host = Freeze(host);
            set._token = Freeze(token);
            set._init = Freeze(init);
            set._generic = generic.ToArray();
            return set;
        }

        static void Check(Rule[] list, Request r, ref Rule? best)
        {
            foreach (var rule in list)
                if (Beats(rule, best) && rule.Matches(r)) best = rule;
        }

        static void BySuffix(Dictionary<ulong, Rule[]> d, string host, Request r, ref Rule? best)
        {
            if (d.Count == 0 || host.Length == 0) return;
            int i = 0;
            while (true)
            {
                if (d.TryGetValue(Hash(host, i, host.Length), out var list)) Check(list, r, ref best);
                int dot = host.IndexOf('.', i);
                if (dot < 0) return;
                i = dot + 1;
            }
        }

        /// <summary>Meilleure règle de cet ensemble pour la requête (si elle passe celle déjà trouvée).</summary>
        public void Best(Request r, ref Rule? best)
        {
            BySuffix(_host, r.Host, r, ref best);
            if (_token.Count > 0)
            {
                var s = r.Lower;
                for (int i = 0, n = s.Length; i < n;)
                {
                    if (!IsTokenChar(s[i])) { i++; continue; }
                    ulong h = FnvOffset;
                    int j = i;
                    while (j < n && IsTokenChar(s[j])) { h ^= s[j]; h *= FnvPrime; j++; }
                    if (j - i >= 2 && _token.TryGetValue(h, out var list)) Check(list, r, ref best);
                    i = j;
                }
            }
            if (r.Initiator != null) BySuffix(_init, r.Initiator, r, ref best);
            Check(_generic, r, ref best);
        }
    }

    // ───────── Règles en vigueur (lues sans verrou par le fil réseau) ─────────

    internal sealed class ExtRules
    {
        public required string ExtId;
        public required string BaseUrl;
        public required RuleSet[] Sets;
    }

    static volatile ExtRules[] _active = Array.Empty<ExtRules>();

    /// <summary>Au moins une extension a des règles réseau : les requêtes des onglets doivent passer par Decide.</summary>
    public static bool Active => _active.Length > 0;

    /// <summary>Résultat pour une requête : rien (0), bloquée (1), redirigée vers Url (2). AllowAll : cadres autorisés en entier.</summary>
    internal readonly record struct Outcome(int Kind, string? Url, (string Ext, int Priority)[]? AllowAll);

    /// <summary>
    /// Décide du sort d'une requête, extension par extension (comme Chrome : un blocage l'emporte, puis une redirection).
    /// inherited : règles allowAllRequests des cadres parents (extension, priorité).
    /// </summary>
    internal static Outcome Decide(Request r, IReadOnlyList<(string Ext, int Priority)>? inherited)
    {
        string? redirect = null;
        List<(string, int)>? allowAll = null;
        foreach (var x in _active)
        {
            Rule? best = null;
            foreach (var s in x.Sets) s.Best(r, ref best);
            if (inherited != null)
            {
                int inh = int.MinValue;
                foreach (var (e, p) in inherited) if (e == x.ExtId && p > inh) inh = p;
                // Le cadre est autorisé en entier : à priorité égale, allowAllRequests passe avant block et redirect
                if (inh != int.MinValue && (best == null || inh >= best.Priority)) continue;
            }
            if (best == null) continue;
            switch (best.Action)
            {
                case Act.AllowAll: (allowAll ??= new()).Add((x.ExtId, best.Priority)); break;
                case Act.Block: return new Outcome(1, null, null);
                case Act.Upgrade: redirect ??= Upgrade(r.Url); break;
                case Act.Redirect: redirect ??= RedirectOf(best, x, r); break;
            }
        }
        if (redirect != null && redirect != r.Url) return new Outcome(2, redirect, allowAll?.ToArray());
        return new Outcome(0, null, allowAll?.ToArray());
    }

    static string? Upgrade(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..]
        : url.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ? "wss://" + url[5..] : null;

    static string? RedirectOf(Rule rule, ExtRules x, Request r)
    {
        try
        {
            if (rule.RedirectUrl != null) return rule.RedirectUrl;
            if (rule.ExtensionPath != null) return x.BaseUrl + rule.ExtensionPath.TrimStart('/');
            if (rule.Substitution != null && rule.Regex is { } re)
            {
                var m = re.Match(r.Url);
                if (!m.Success) return null;
                return r.Url[..m.Index] + m.Result(rule.Substitution) + r.Url[(m.Index + m.Length)..];
            }
            return rule.Transform?.Apply(r.Url);
        }
        catch { return null; }
    }

    // ───────── État des extensions (modifié uniquement sur la file DNR) ─────────

    sealed record ExtInfo(string Id, string Folder, string ManifestJson, string BaseUrl);

    sealed class ExtState
    {
        public required ExtInfo Info;
        public required List<(string Id, string Path, bool Default)> Resources;
        public List<string> Enabled = new();
        public readonly Dictionary<string, RuleSet> Static = new();
        public readonly Dictionary<string, int> StaticCounts = new();
        public List<(int Id, string Json)> Dynamic = new(), Session = new();
        public RuleSet? DynamicSet, SessionSet;
    }

    static readonly Dictionary<string, ExtState> States = new();
    static Task _queue = Task.CompletedTask;
    static readonly object QueueLock = new();

    /// <summary>Tout ce qui touche aux règles passe par cette file, une opération à la fois, hors du fil de l'interface.</summary>
    static void Enqueue(Action work)
    {
        lock (QueueLock)
            _queue = _queue.ContinueWith(_ =>
            {
                try { work(); }
                catch (Exception ex) { ChromeExtensions.Log("DNR : " + ex.Message); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Attend que la file soit vide (tests).</summary>
    internal static void Flush()
    {
        Task t;
        lock (QueueLock) t = _queue;
        t.Wait();
    }

    static string StateFile(string extId) => Path.Combine(Settings.Folder, "extdata", extId + ".dnr.json");

    static bool UsesDnr(ChromeExtension e) =>
        e.ManifestJson.Contains("declarativeNetRequest", StringComparison.Ordinal) || e.ManifestJson.Contains("declarative_net_request", StringComparison.Ordinal);

    static ExtInfo InfoOf(ChromeExtension e) => new(e.Id, e.Folder, e.ManifestJson, ChromeExtensions.BaseUrl(e));

    /// <summary>Au démarrage (fil de l'interface) : charge les règles des extensions actives, puis suit leurs changements.</summary>
    public static void Start()
    {
        ChromeExtensions.Changed += () => Engine.OnUi(Sync);
        Sync();
    }

    /// <summary>Extensions installées, activées, coupées ou retirées : les règles suivent.</summary>
    static void Sync()
    {
        var installed = ChromeExtensions.Installed.Select(e => e.Id).ToHashSet();
        var wanted = ChromeExtensions.Installed.Where(e => e.Enabled && UsesDnr(e)).Select(InfoOf).ToList();
        Enqueue(() =>
        {
            foreach (var id in States.Keys.ToList())
            {
                var w = wanted.FirstOrDefault(x => x.Id == id);
                // Coupée, retirée ou mise à jour (autre manifeste) : ses règles sont oubliées (rechargées plus bas si besoin)
                if (w != null && w.ManifestJson == States[id].Info.ManifestJson && w.Folder == States[id].Info.Folder) continue;
                States.Remove(id);
                if (!installed.Contains(id)) { try { File.Delete(StateFile(id)); } catch { } }
            }
            foreach (var w in wanted) if (!States.ContainsKey(w.Id)) States[w.Id] = Load(w);
            Publish();
        });
    }

    static ExtState Load(ExtInfo info)
    {
        var resources = new List<(string Id, string Path, bool Default)>();
        try
        {
            using var doc = JsonDocument.Parse(info.ManifestJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.TryGetProperty("declarative_net_request", out var d) && d.ValueKind == JsonValueKind.Object &&
                d.TryGetProperty("rule_resources", out var rr) && rr.ValueKind == JsonValueKind.Array)
                foreach (var r in rr.EnumerateArray())
                {
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    var id = r.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
                    var path = r.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                    if (id.Length == 0 || path.Length == 0 || resources.Any(x => x.Id == id)) continue;
                    resources.Add((id, path, r.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True));
                }
        }
        catch (Exception ex) { ChromeExtensions.Log($"DNR {info.Id} : manifeste illisible ({ex.Message})"); }

        var st = new ExtState { Info = info, Resources = resources };
        List<string>? enabled = null;
        try
        {
            if (File.Exists(StateFile(info.Id)))
            {
                using var saved = JsonDocument.Parse(File.ReadAllText(StateFile(info.Id)));
                var root = saved.RootElement;
                if (root.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.Array)
                    enabled = en.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
                if (root.TryGetProperty("dynamic", out var dyn) && dyn.ValueKind == JsonValueKind.Array)
                    foreach (var r in dyn.EnumerateArray())
                        if (r.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var rid)) st.Dynamic.Add((rid, r.GetRawText()));
            }
        }
        catch (Exception ex) { ChromeExtensions.Log($"DNR {info.Id} : état illisible ({ex.Message})"); }

        st.Enabled = enabled != null
            ? resources.Where(r => enabled.Contains(r.Id)).Select(r => r.Id).ToList()
            : resources.Where(r => r.Default).Select(r => r.Id).ToList();
        foreach (var id in st.Enabled) LoadStatic(st, id);
        st.DynamicSet = BuildSet(st.Dynamic, 1, "_dynamic");
        return st;
    }

    /// <summary>Lit et indexe un fichier de règles du manifeste (des dizaines de milliers de règles pour uBlock Origin Lite).</summary>
    static void LoadStatic(ExtState st, string id)
    {
        var res = st.Resources.FirstOrDefault(r => r.Id == id);
        if (res.Id == null) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var folder = Path.GetFullPath(st.Info.Folder);
            var full = Path.GetFullPath(Path.Combine(folder, res.Path.TrimStart('/', '\\')));
            if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                ChromeExtensions.Log($"DNR {st.Info.Id} : fichier de règles introuvable ({res.Path})");
                return;
            }
            using var doc = JsonDocument.Parse(File.ReadAllBytes(full), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var rules = new List<Rule>();
            int total = 0, skipped = 0;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    total++;
                    var rule = Compile(e, 0, id, out _);
                    if (rule != null) rules.Add(rule); else skipped++;
                }
            st.Static[id] = RuleSet.Build(id, rules);
            st.StaticCounts[id] = total;
            ChromeExtensions.Log($"DNR {st.Info.Id} : « {id} » {rules.Count} règles ({skipped} ignorées) en {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { ChromeExtensions.Log($"DNR {st.Info.Id} : « {id} » illisible ({ex.Message})"); }
    }

    static RuleSet? BuildSet(List<(int Id, string Json)> raw, byte source, string id)
    {
        if (raw.Count == 0) return null;
        var rules = new List<Rule>(raw.Count);
        foreach (var (_, json) in raw)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (Compile(doc.RootElement, source, id, out _) is { } rule) rules.Add(rule);
            }
            catch { }
        }
        return RuleSet.Build(id, rules);
    }

    /// <summary>Publie les règles en vigueur pour le fil réseau (nouveau tableau : jamais modifié une fois publié).</summary>
    static void Publish()
    {
        var list = new List<ExtRules>();
        foreach (var st in States.Values)
        {
            var sets = new List<RuleSet>();
            foreach (var id in st.Enabled) if (st.Static.TryGetValue(id, out var s) && s.Count > 0) sets.Add(s);
            if (st.DynamicSet is { Count: > 0 } d) sets.Add(d);
            if (st.SessionSet is { Count: > 0 } ss) sets.Add(ss);
            if (sets.Count > 0) list.Add(new ExtRules { ExtId = st.Info.Id, BaseUrl = st.Info.BaseUrl, Sets = sets.ToArray() });
        }
        _active = list.ToArray();
    }

    static void Save(ExtState st)
    {
        try
        {
            var file = StateFile(st.Info.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var json = "{\"enabled\":" + JsonSerializer.Serialize(st.Enabled) + ",\"dynamic\":[" + string.Join(",", st.Dynamic.Select(d => d.Json)) + "]}";
            var temp = file + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, file, true);
        }
        catch (Exception ex) { ChromeExtensions.Log($"DNR {st.Info.Id} : état non enregistré ({ex.Message})"); }
    }

    static ExtState StateOf(ExtInfo info)
    {
        if (States.TryGetValue(info.Id, out var st)) return st;
        st = States[info.Id] = Load(info);
        Publish();
        return st;
    }

    // ───────── API chrome.declarativeNetRequest (appelée par ExtensionHost, fil de l'interface) ─────────

    /// <summary>Une opération « dnr.* » d'une page de l'extension. La réponse arrive par ok / err, sur le fil de l'interface.</summary>
    public static void Handle(ChromeExtension ext, string op, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        var a0 = Arg(0);
        switch (op)
        {
            case "dnr.isRegexSupported":
            {
                var re = a0.ValueKind == JsonValueKind.Object && a0.TryGetProperty("regex", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
                bool cs = !(a0.ValueKind == JsonValueKind.Object && a0.TryGetProperty("isCaseSensitive", out var c) && c.ValueKind == JsonValueKind.False);
                ok(RegexSupported(re, cs) ? new { isSupported = true } : (object)new { isSupported = false, reason = "syntaxError" });
                return;
            }
            case "dnr.setExtensionActionOptions":
            case "dnr.updateStaticRules":
                ok(null);
                return;
            case "dnr.getDisabledRuleIds": ok(Array.Empty<int>()); return;
            case "dnr.getMatchedRules": ok(new { rulesMatchedInfo = Array.Empty<object>() }); return;
        }

        var info = InfoOf(ext);
        // L'argument est copié : il sera lu sur la file DNR
        var arg = a0.ValueKind == JsonValueKind.Undefined ? default : a0.Clone();
        Enqueue(() =>
        {
            object? value;
            try { value = Run(info, op, arg); }
            catch (DnrException ex) { var msg = ex.Message; Engine.OnUi(() => err(msg)); return; }
            catch (Exception ex) { var msg = ex.Message; ChromeExtensions.Log($"DNR {info.Id} {op} : {msg}"); Engine.OnUi(() => err(msg)); return; }
            Engine.OnUi(() => ok(value));
        });
    }

    static object? Run(ExtInfo info, string op, JsonElement arg)
    {
        var st = StateOf(info);
        switch (op)
        {
            case "dnr.getEnabledRulesets": return st.Enabled.ToArray();
            case "dnr.updateEnabledRulesets":
            {
                var enable = Strings(arg, "enableRulesetIds");
                var disable = Strings(arg, "disableRulesetIds");
                foreach (var id in enable.Concat(disable))
                    if (!st.Resources.Any(r => r.Id == id)) throw new DnrException($"Invalid ruleset id: {id}.");
                var next = st.Resources.Select(r => r.Id).Where(id => enable.Contains(id) || (st.Enabled.Contains(id) && !disable.Contains(id))).ToList();
                if (next.Count > 50) throw new DnrException("The number of enabled static rulesets exceeds the limit.");
                foreach (var id in st.Static.Keys.ToList()) if (!next.Contains(id)) { st.Static.Remove(id); st.StaticCounts.Remove(id); }
                st.Enabled = next;
                foreach (var id in next) if (!st.Static.ContainsKey(id)) LoadStatic(st, id);
                Save(st);
                Publish();
                return null;
            }
            case "dnr.getAvailableStaticRuleCount":
                return Math.Max(0, 330000 - st.Enabled.Sum(id => st.StaticCounts.TryGetValue(id, out var n) ? n : 0));
            case "dnr.getDynamicRules": return RulesJson(st.Dynamic, arg);
            case "dnr.getSessionRules": return RulesJson(st.Session, arg);
            case "dnr.updateDynamicRules":
            {
                st.Dynamic = Update(st.Dynamic, arg, 1, "_dynamic", 30000);
                st.DynamicSet = BuildSet(st.Dynamic, 1, "_dynamic");
                Save(st);
                Publish();
                return null;
            }
            case "dnr.updateSessionRules":
            {
                st.Session = Update(st.Session, arg, 2, "_session", 5000);
                st.SessionSet = BuildSet(st.Session, 2, "_session");
                Publish();
                return null;
            }
            case "dnr.testMatchOutcome": return TestMatch(info.Id, arg);
            default:
                ChromeExtensions.Log($"[{info.Id}] opération DNR non gérée : {op}");
                return null;
        }
    }

    static List<string> Strings(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();

    static JsonElement RulesJson(List<(int Id, string Json)> rules, JsonElement filter)
    {
        HashSet<int>? ids = null;
        if (filter.ValueKind == JsonValueKind.Object && filter.TryGetProperty("ruleIds", out var r) && r.ValueKind == JsonValueKind.Array)
            ids = r.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToHashSet();
        var json = "[" + string.Join(",", rules.Where(x => ids == null || ids.Contains(x.Id)).Select(x => x.Json)) + "]";
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    /// <summary>updateDynamicRules / updateSessionRules : retraits, puis ajouts ; une règle invalide fait tout refuser (comme Chrome).</summary>
    static List<(int Id, string Json)> Update(List<(int Id, string Json)> current, JsonElement options, byte source, string setId, int max)
    {
        var remove = new HashSet<int>();
        if (options.ValueKind == JsonValueKind.Object && options.TryGetProperty("removeRuleIds", out var rm) && rm.ValueKind == JsonValueKind.Array)
            foreach (var x in rm.EnumerateArray()) if (x.TryGetInt32(out var v)) remove.Add(v);
        var next = current.Where(x => !remove.Contains(x.Id)).ToList();
        var ids = next.Select(x => x.Id).ToHashSet();
        if (options.ValueKind == JsonValueKind.Object && options.TryGetProperty("addRules", out var add) && add.ValueKind == JsonValueKind.Array)
            foreach (var r in add.EnumerateArray())
            {
                var rule = Compile(r, source, setId, out var error);
                if (error != null) throw new DnrException(error);
                int id = r.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var iv) ? iv : 0;
                if (!ids.Add(id)) throw new DnrException($"Rule with id {id} does not have a unique ID.");
                _ = rule;
                next.Add((id, r.GetRawText()));
            }
        if (next.Count > max) throw new DnrException("The number of rules exceeds the limit.");
        return next;
    }

    /// <summary>testMatchOutcome : règle qui s'appliquerait à une requête imaginaire.</summary>
    static object TestMatch(string extId, JsonElement req)
    {
        string S(string k) => req.ValueKind == JsonValueKind.Object && req.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        int tab = req.ValueKind == JsonValueKind.Object && req.TryGetProperty("tabId", out var t) && t.TryGetInt32(out var tv) ? tv : -1;
        int type = TypeIndex(S("type"));
        if (S("url").Length == 0 || type < 0) throw new DnrException("Invalid request.");
        var r = new Request(S("url"), S("initiator"), type, MethodIndex(S("method")), tab);
        Rule? best = null;
        foreach (var x in _active) if (x.ExtId == extId) foreach (var s in x.Sets) s.Best(r, ref best);
        return new { matchedRules = best == null ? Array.Empty<object>() : new object[] { new { ruleId = best.Id, rulesetId = best.Ruleset } } };
    }
}
