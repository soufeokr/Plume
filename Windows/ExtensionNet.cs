using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CefSharp;

namespace Plume;

/// <summary>
/// API réseau et système des extensions, reliées au vrai moteur :
///  • chrome.proxy.settings (fixed_servers, pac_script, bypassList…) → préférence « proxy » du contexte de requêtes de CEF ;
///  • chrome.privacy (webRTCIPHandlingPolicy → « webrtc.ip_handling_policy », cookies tiers, ping, DNT ; le reste est gardé) ;
///  • webRequest.onAuthRequired (blocking / asyncBlocking) → IRequestHandler.GetAuthCredentials, proxys compris :
///    c'est ainsi que les VPN (Proton VPN, Windscribe, Browsec…) donnent leurs identifiants à leur proxy ;
///  • proxy.onProxyError et webRequest.onErrorOccurred (erreurs de chargement relevées par le moteur) ;
///  • chrome.notifications : de vraies fenêtres de notification (coin de l'écran), cliquables, avec boutons ;
///  • chrome.permissions (permissions facultatives accordées et gardées) ; état « verrouillé » de chrome.idle.
/// Comme dans Chrome, les réglages des extensions sont gardés (ext-settings.json) et réappliqués au démarrage ;
/// le dernier réglage posé l'emporte ; une extension désactivée ou supprimée perd aussitôt la main.
/// </summary>
public static class ExtensionNet
{
    static readonly object Gate = new();
    static string StoreFile => Path.Combine(Settings.Folder, "ext-settings.json");
    static bool _started;

    // ───────── Réglages (ChromeSetting) ─────────

    /// <summary>Un réglage : permission requise, préférence du moteur (ou null : gardé seulement), conversion, valeur par défaut.</summary>
    sealed record Def(string Permission, string? Pref, Func<JsonElement, (object? Value, string? Error)> ToPref, Func<object?> Default);

    sealed class Entry
    {
        public string Ext = "";
        public string Scope = "regular";
        public JsonNode? Value;
    }

    const string BoolError = "La valeur doit être un booléen.";
    static (object?, string?) Bool(JsonElement v) => v.ValueKind is JsonValueKind.True or JsonValueKind.False ? (v.GetBoolean(), null) : (null, BoolError);

    static readonly HashSet<string> WebRtcPolicies = new()
        { "default", "default_public_and_private_interfaces", "default_public_interface_only", "disable_non_proxied_udp" };

    static readonly Dictionary<string, Def> Defs = BuildDefs();

    static Dictionary<string, Def> BuildDefs()
    {
        var d = new Dictionary<string, Def>
        {
            ["proxy"] = new("proxy", "proxy", ProxyToPref, () => new Dictionary<string, object?> { ["mode"] = "system" }),
            ["privacy.network.webRTCIPHandlingPolicy"] = new("privacy", "webrtc.ip_handling_policy",
                v => v.ValueKind == JsonValueKind.String && WebRtcPolicies.Contains(v.GetString()!) ? (v.GetString(), null) : (null, "Politique WebRTC inconnue."),
                () => UserWebRtcPolicy()),
            ["privacy.websites.thirdPartyCookiesAllowed"] = new("privacy", "profile.cookie_controls_mode",
                v => v.ValueKind is JsonValueKind.True or JsonValueKind.False ? (v.GetBoolean() ? 0 : 1, null) : (null, BoolError), () => true),
            ["privacy.websites.hyperlinkAuditingEnabled"] = new("privacy", "enable_a_ping", Bool, () => true),
            ["privacy.websites.doNotTrackEnabled"] = new("privacy", "enable_do_not_track", Bool, () => App.Settings.GlobalPrivacyControl),
        };
        // Réglages gardés pour l'extension (lus et relus comme dans Chrome) sans équivalent dans Plume
        foreach (var (name, value) in new (string, bool)[]
        {
            ("privacy.network.networkPredictionEnabled", true),
            ("privacy.services.alternateErrorPagesEnabled", false), ("privacy.services.autofillEnabled", true),
            ("privacy.services.autofillAddressEnabled", true), ("privacy.services.autofillCreditCardEnabled", true),
            ("privacy.services.passwordSavingEnabled", true), ("privacy.services.safeBrowsingEnabled", true),
            ("privacy.services.safeBrowsingExtendedReportingEnabled", false), ("privacy.services.searchSuggestEnabled", true),
            ("privacy.services.spellingServiceEnabled", false), ("privacy.services.translationServiceEnabled", false),
            ("privacy.websites.referrersEnabled", true), ("privacy.websites.protectedContentEnabled", true),
            ("privacy.websites.topicsEnabled", false), ("privacy.websites.fledgeEnabled", false),
            ("privacy.websites.adMeasurementEnabled", false), ("privacy.websites.relatedWebsiteSetsEnabled", false),
        })
            d[name] = new("privacy", null, Bool, () => value);
        return d;
    }

    static readonly Dictionary<string, List<Entry>> Values = new();
    /// <summary>Permissions et origines facultatives accordées (chrome.permissions.request), par extension.</summary>
    static readonly Dictionary<string, HashSet<string>> Granted = new();

    /// <summary>Politique WebRTC choisie dans les paramètres de Plume.</summary>
    static string UserWebRtcPolicy()
    {
        var s = App.Settings;
        return s.WebRtcPolicy != "" ? s.WebRtcPolicy : (s.WebRtcProtection ? "default_public_interface_only" : "default");
    }

    /// <summary>
    /// Politique WebRTC à passer au moteur au démarrage (avant les extensions) : celle qu'une extension avait posée
    /// (Proton VPN connecté : « disable_non_proxied_udp »), sinon celle de l'utilisateur.
    /// </summary>
    public static string StartupWebRtcPolicy()
    {
        try
        {
            lock (Gate)
            {
                Load();
                var top = Effective("privacy.network.webRTCIPHandlingPolicy", false);
                if (top?.Value is JsonValue v && v.TryGetValue<string>(out var s) && WebRtcPolicies.Contains(s)) return s;
            }
        }
        catch { }
        return UserWebRtcPolicy();
    }

    static Entry? Effective(string name, bool incognito)
    {
        if (!Values.TryGetValue(name, out var list) || list.Count == 0) return null;
        if (incognito)
            return list.LastOrDefault(e => e.Scope.StartsWith("incognito", StringComparison.Ordinal)) ?? list.LastOrDefault(e => e.Scope == "regular");
        return list.LastOrDefault(e => !e.Scope.StartsWith("incognito", StringComparison.Ordinal));
    }

    static object GetResult(ChromeExtension ext, string name, bool incognito)
    {
        var def = Defs[name];
        var top = Effective(name, incognito);
        var level = top != null
            ? (top.Ext == ext.Id ? "controlled_by_this_extension" : "controlled_by_other_extensions")
            : HasPermission(ext, def.Permission) ? "controllable_by_this_extension" : "not_controllable";
        object? value = top?.Value != null ? top.Value.DeepClone() : def.Default();
        if (!incognito) return new { value, levelOfControl = level };
        return new { value, levelOfControl = level, incognitoSpecific = top != null && top.Scope.StartsWith("incognito", StringComparison.Ordinal) };
    }

    /// <summary>Réglage effectif (qui et quoi), pour savoir s'il a changé.</summary>
    static string Snapshot(string name)
    {
        var top = Effective(name, false);
        return top == null ? "" : top.Ext + "|" + top.Value?.ToJsonString();
    }

    static object? PrefValue(string name, bool incognito)
    {
        var def = Defs[name];
        var top = Effective(name, incognito);
        if (top?.Value != null)
        {
            try
            {
                var (pref, error) = def.ToPref(JsonSerializer.SerializeToElement(top.Value));
                if (error == null) return pref;
            }
            catch { }
        }
        // Personne ne contrôle le réglage : celui de Plume (WebRTC) ou la valeur par défaut du moteur
        return name == "privacy.network.webRTCIPHandlingPolicy" ? UserWebRtcPolicy() : null;
    }

    /// <summary>Applique un réglage au moteur (contexte normal, et privé s'il existe). Renvoie l'erreur du moteur, ou null.</summary>
    static Task<string?> ApplyAsync(string name)
    {
        var def = Defs[name];
        if (def.Pref is not { } pref || Cef.IsInitialized != true) return Task.FromResult<string?>(null);
        object? regular, incognito;
        lock (Gate) { regular = PrefValue(name, false); incognito = PrefValue(name, true); }
        var priv = Engine.PrivateIfCreated;
        if (name == "privacy.network.webRTCIPHandlingPolicy" && (regular as string == "disable_non_proxied_udp") != _rtcGuard)
        {
            _rtcGuard = !_rtcGuard;
            Engine.OnUi(() => PageScriptsChanged?.Invoke());
        }
        if (name == "proxy") _proxyActiveFlag = regular is Dictionary<string, object> pd && pd.TryGetValue("mode", out var md) && md is "fixed_servers" or "pac_script";
        return Cef.UIThreadTaskFactory.StartNew(() =>
        {
            var error = SetPref(Cef.GetGlobalRequestContext(), pref, regular);
            if (priv != null) SetPref(priv, pref, incognito);
            if (error != null) ChromeExtensions.Log($"Réglage {pref} refusé par le moteur : {error}");
            else if (name == "proxy") ChromeExtensions.Log("Proxy des extensions : " + Describe(regular));
            return error;
        });
    }

    static string Describe(object? pref) => pref is Dictionary<string, object> d
        ? string.Join(", ", d.Where(kv => kv.Key != "pac_url").Select(kv => kv.Key + "=" + kv.Value)) + (d.ContainsKey("pac_url") ? ", pac" : "")
        : "celui du système";

    static string? SetPref(IRequestContext context, string pref, object? value)
    {
        try
        {
            if (!context.CanSetPreference(pref)) return "préférence non modifiable";
            if (context.SetPreference(pref, value, out var error)) return null;
            return string.IsNullOrEmpty(error) ? "refusée" : error;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Contexte privé tout juste créé : il reçoit les réglages des extensions (proxy, WebRTC…).</summary>
    public static void ApplyTo(IRequestContext context)
    {
        if (Cef.IsInitialized != true) return;
        var values = new List<(string Pref, object? Value)>();
        lock (Gate)
            foreach (var (name, def) in Defs)
                if (def.Pref != null && (Effective(name, true) != null || name == "privacy.network.webRTCIPHandlingPolicy"))
                    values.Add((def.Pref, PrefValue(name, true)));
        if (values.Count == 0) return;
        _ = Task.Run(async () =>
        {
            // Le contexte n'accepte ses préférences qu'une fois prêt : quelques essais
            for (int i = 0; i < 20; i++)
            {
                var ok = await Cef.UIThreadTaskFactory.StartNew(() => values.All(v => SetPref(context, v.Pref, v.Value) == null));
                if (ok) return;
                await Task.Delay(250);
            }
        });
    }

    /// <summary>Le réglage effectif a changé : onChange pour chaque extension qui a la permission (avec son niveau de contrôle).</summary>
    static void NotifyChange(string name, string before)
    {
        string after;
        lock (Gate) after = Snapshot(name);
        if (after == before) return;
        var def = Defs[name];
        foreach (var e in ChromeExtensions.Installed.Where(x => x.Enabled && HasPermission(x, def.Permission)).ToList())
        {
            object details;
            lock (Gate) details = GetResult(e, name, false);
            ExtensionHost.Emit(e.Id, "setting." + name + ".onChange", new[] { details });
        }
    }

    /// <summary>
    /// chrome.proxy.ProxyConfig → dictionnaire de la préférence « proxy » de Chromium (mode, server, bypass_list, pac_url,
    /// pac_mandatory), comme le fait Chrome lui-même. Le script PAC en texte devient une adresse data:.
    /// </summary>
    internal static (object? Value, string? Error) ProxyToPref(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return (null, "Configuration de proxy invalide.");
        var mode = v.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        var d = new Dictionary<string, object>();
        switch (mode)
        {
            case "direct":
            case "auto_detect":
            case "system":
                d["mode"] = mode;
                return (d, null);
            case "pac_script":
            {
                if (!v.TryGetProperty("pacScript", out var pac) || pac.ValueKind != JsonValueKind.Object) return (null, "pacScript manquant.");
                var url = pac.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                var data = pac.TryGetProperty("data", out var dt) && dt.ValueKind == JsonValueKind.String ? dt.GetString() : null;
                if (!string.IsNullOrEmpty(data)) url = "data:application/x-ns-proxy-autoconfig;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(data));
                if (string.IsNullOrEmpty(url)) return (null, "pacScript sans url ni data.");
                d["mode"] = "pac_script";
                d["pac_url"] = url;
                d["pac_mandatory"] = pac.TryGetProperty("mandatory", out var mm) && mm.ValueKind == JsonValueKind.True;
                return (d, null);
            }
            case "fixed_servers":
            {
                if (!v.TryGetProperty("rules", out var r) || r.ValueKind != JsonValueKind.Object) return (null, "Règles du proxy manquantes.");
                string server;
                if (r.TryGetProperty("singleProxy", out var sp) && sp.ValueKind == JsonValueKind.Object)
                {
                    var s = ServerUri(sp, out var error);
                    if (s == null) return (null, error);
                    server = s;
                }
                else
                {
                    var parts = new List<string>();
                    foreach (var (key, prefix) in new[] { ("proxyForHttp", "http"), ("proxyForHttps", "https"), ("proxyForFtp", "ftp"), ("fallbackProxy", "socks") })
                    {
                        if (!r.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.Object) continue;
                        var s = ServerUri(p, out var error);
                        if (s == null) return (null, error);
                        parts.Add(prefix + "=" + s);
                    }
                    if (parts.Count == 0) return (null, "Aucun serveur proxy indiqué.");
                    server = string.Join(";", parts);
                }
                d["mode"] = "fixed_servers";
                d["server"] = server;
                if (r.TryGetProperty("bypassList", out var bl) && bl.ValueKind == JsonValueKind.Array)
                {
                    var list = bl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToArray();
                    if (list.Length > 0) d["bypass_list"] = string.Join(",", list);
                }
                return (d, null);
            }
            default:
                return (null, $"Mode de proxy inconnu : {mode ?? "(aucun)"}.");
        }
    }

    static string? ServerUri(JsonElement p, out string? error)
    {
        error = null;
        var host = p.TryGetProperty("host", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString()!.Trim() : "";
        if (host.Length == 0) { error = "Serveur proxy sans hôte."; return null; }
        var scheme = p.TryGetProperty("scheme", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()!.ToLowerInvariant() : "http";
        if (scheme is not ("http" or "https" or "quic" or "socks4" or "socks5")) { error = "Schéma de proxy inconnu : " + scheme; return null; }
        if (host.Contains(':') && !host.StartsWith('[')) host = "[" + host + "]";
        var port = p.TryGetProperty("port", out var pt) && pt.ValueKind == JsonValueKind.Number && pt.TryGetInt32(out var pv) && pv > 0 && pv < 65536 ? ":" + pv : "";
        return scheme + "://" + host + port;
    }

    // ───────── WebRTC dans les pages ─────────
    // Le moteur ne relit la politique WebRTC qu'au démarrage (commutateur force-webrtc-ip-handling-policy, voir Engine.Init).
    // Quand une extension (VPN) demande « disable_non_proxied_udp » en cours de route, les pages ouvertes ensuite
    // ne négocient plus que par relais (TURN) : aucun candidat local ni public, l'adresse réelle n'est pas révélée aux sites.

    static volatile bool _rtcGuard;
    /// <summary>Les scripts de page de Plume doivent être réinstallés (la protection WebRTC a changé).</summary>
    public static event Action? PageScriptsChanged;

    /// <summary>Script de page qui impose les relais WebRTC, ou null si aucune extension ne le demande.</summary>
    public static string? WebRtcGuardScript() => !_rtcGuard ? null : """
(function () {
 var N = window.RTCPeerConnection; if (typeof N !== 'function' || N.__plumeRelay) return;
 function relay(c) { var o = {}; if (c && typeof c === 'object') for (var k in c) o[k] = c[k]; o.iceTransportPolicy = 'relay'; return o; }
 function PC(c, x) { return arguments.length > 1 ? new N(relay(c), x) : new N(relay(c)); }
 PC.prototype = N.prototype; try { Object.setPrototypeOf(PC, N); Object.defineProperty(PC, 'name', { value: 'RTCPeerConnection' }); Object.defineProperty(PC, '__plumeRelay', { value: true }); } catch (e) {}
 var set = N.prototype.setConfiguration; if (typeof set === 'function') N.prototype.setConfiguration = function (c) { return set.call(this, relay(c)); };
 try { window.RTCPeerConnection = PC; if (window.webkitRTCPeerConnection) window.webkitRTCPeerConnection = PC; } catch (e) {}
})();
""";

    /// <summary>Un proxy d'extension est en vigueur (les erreurs de proxy sont alors signalées).</summary>
    static volatile bool _proxyActiveFlag;

    // ───────── Démarrage, persistance ─────────

    public static void Start()
    {
        if (_started) return;
        _started = true;
        lock (Gate) Load();
        Prune(notify: false);
        ChromeExtensions.Changed += () => Engine.OnUi(() => Prune(notify: true));
        try { Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch; } catch { }
        _ = ApplyAllAsync();
    }

    /// <summary>
    /// Au démarrage : le profil du moteur garde la préférence « proxy » d'une session à l'autre. Elle est toujours
    /// réécrite d'après les extensions actives (jamais un proxy mort laissé par une extension supprimée ou un plantage).
    /// </summary>
    static async Task ApplyAllAsync()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            List<string> names;
            lock (Gate) names = Defs.Where(kv => kv.Value.Pref != null && (kv.Key is "proxy" or "privacy.network.webRTCIPHandlingPolicy" || Effective(kv.Key, false) != null)).Select(kv => kv.Key).ToList();
            var failed = false;
            foreach (var name in names)
                if (await ApplyAsync(name) != null) failed = true;
            if (!failed) return;
            await Task.Delay(2000);
        }
    }

    static bool _loaded;

    static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(StoreFile)) return;
            var root = JsonNode.Parse(File.ReadAllText(StoreFile)) as JsonObject;
            if (root?["settings"] is JsonObject settings)
                foreach (var (name, arr) in settings)
                {
                    if (!Defs.ContainsKey(name) || arr is not JsonArray list) continue;
                    var entries = new List<Entry>();
                    foreach (var item in list)
                        if (item is JsonObject o && o["ext"]?.GetValue<string>() is { Length: > 0 } ext)
                            entries.Add(new Entry { Ext = ext, Scope = o["scope"]?.GetValue<string>() ?? "regular", Value = o["value"]?.DeepClone() });
                    if (entries.Count > 0) Values[name] = entries;
                }
            if (root?["grants"] is JsonObject grants)
                foreach (var (ext, arr) in grants)
                    if (arr is JsonArray list)
                        Granted[ext] = new HashSet<string>(list.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0));
        }
        catch (Exception ex) { ChromeExtensions.Log("ext-settings.json illisible : " + ex.Message); }
    }

    static void Save()
    {
        try
        {
            var settings = new JsonObject();
            foreach (var (name, list) in Values)
            {
                // Les réglages « session seulement » ne survivent pas à la fermeture de Plume
                var keep = list.Where(e => e.Scope != "incognito_session_only").ToList();
                if (keep.Count == 0) continue;
                settings[name] = new JsonArray(keep.Select(e => (JsonNode)new JsonObject { ["ext"] = e.Ext, ["scope"] = e.Scope, ["value"] = e.Value?.DeepClone() }).ToArray());
            }
            var grants = new JsonObject();
            foreach (var (ext, set) in Granted)
                if (set.Count > 0) grants[ext] = new JsonArray(set.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
            var root = new JsonObject { ["settings"] = settings, ["grants"] = grants };
            Directory.CreateDirectory(Settings.Folder);
            var tmp = StoreFile + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString());
            File.Move(tmp, StoreFile, true);
        }
        catch (Exception ex) { ChromeExtensions.Log("ext-settings.json non enregistré : " + ex.Message); }
    }

    /// <summary>Extensions désactivées ou supprimées : leurs réglages et leurs écouteurs disparaissent (le proxy redevient celui du système).</summary>
    static void Prune(bool notify)
    {
        var enabled = ChromeExtensions.Installed.Where(e => e.Enabled).Select(e => e.Id).ToHashSet();
        var installed = ChromeExtensions.Installed.Select(e => e.Id).ToHashSet();
        var changed = new List<(string Name, string Before)>();
        lock (Gate)
        {
            foreach (var (name, list) in Values.ToList())
            {
                var before = Snapshot(name);
                if (list.RemoveAll(e => !enabled.Contains(e.Ext)) > 0) changed.Add((name, before));
                if (list.Count == 0) Values.Remove(name);
            }
            foreach (var ext in Granted.Keys.ToList()) if (!installed.Contains(ext)) Granted.Remove(ext);
            if (changed.Count > 0) Save();
        }
        foreach (var ext in AuthListeners.Keys.ToList()) if (!enabled.Contains(ext)) AuthListeners.TryRemove(ext, out _);
        foreach (var (name, before) in changed)
        {
            _ = ApplyAsync(name);
            if (notify) NotifyChange(name, before);
        }
    }

    // ───────── Permissions ─────────

    static bool IsOrigin(string p) => p == "<all_urls>" || p.Contains("://", StringComparison.Ordinal);

    static IEnumerable<string> ManifestStrings(ChromeExtension ext, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(ext.ManifestJson);
            if (doc.RootElement.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                return arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        }
        catch { }
        return Array.Empty<string>();
    }

    static IEnumerable<string> RequiredPermissions(ChromeExtension ext) => ManifestStrings(ext, "permissions").Where(p => !IsOrigin(p));

    static IEnumerable<string> RequiredOrigins(ChromeExtension ext) =>
        ManifestStrings(ext, "permissions").Where(IsOrigin).Concat(ManifestStrings(ext, "host_permissions")).Concat(ext.Scripts.SelectMany(s => s.Matches));

    static HashSet<string> GrantedOf(string extId)
    {
        lock (Gate) return Granted.TryGetValue(extId, out var s) ? new HashSet<string>(s) : new HashSet<string>();
    }

    public static bool HasPermission(ChromeExtension ext, string permission)
    {
        var all = RequiredPermissions(ext).Concat(GrantedOf(ext.Id)).ToHashSet();
        if (all.Contains(permission)) return true;
        // MV2 : webRequestBlocking donne aussi la main sur l'authentification
        return permission == "webRequestAuthProvider" && all.Contains("webRequestBlocking");
    }

    static bool Covers(string granted, string asked)
    {
        if (granted == "<all_urls>") return true;
        if (!SplitPattern(granted, out var gs, out var gh)) return false;
        if (asked == "<all_urls>") return gs == "*" && gh == "*";
        if (!SplitPattern(asked, out var os, out var oh)) return false;
        if (gs == "*") { if (os is not ("http" or "https" or "ws" or "wss" or "*")) return false; }
        else if (gs != os) return false;
        if (gh == "*") return true;
        if (gh.StartsWith("*.", StringComparison.Ordinal))
        {
            var root = gh[2..];
            var other = oh.StartsWith("*.", StringComparison.Ordinal) ? oh[2..] : oh;
            return other == root || other.EndsWith("." + root, StringComparison.Ordinal);
        }
        return !oh.StartsWith('*') && oh == gh;
    }

    static bool SplitPattern(string pattern, out string scheme, out string host)
    {
        scheme = host = "";
        int i = pattern.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return false;
        scheme = pattern[..i].ToLowerInvariant();
        var rest = pattern[(i + 3)..];
        int j = rest.IndexOf('/');
        host = (j >= 0 ? rest[..j] : rest).ToLowerInvariant();
        int c = host.LastIndexOf(':');
        if (c > 0 && !host.EndsWith(']')) host = host[..c];
        return true;
    }

    static (string[] Permissions, string[] Origins) ReadPermissions(JsonElement q)
    {
        string[] Read(string key) => q.ValueKind == JsonValueKind.Object && q.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
            : Array.Empty<string>();
        return (Read("permissions"), Read("origins"));
    }

    static bool Contains(ChromeExtension ext, string[] permissions, string[] origins)
    {
        var granted = GrantedOf(ext.Id);
        var perms = RequiredPermissions(ext).Concat(granted.Where(g => !IsOrigin(g))).ToHashSet();
        var hosts = RequiredOrigins(ext).Concat(granted.Where(IsOrigin)).ToList();
        return permissions.All(p => perms.Contains(p) || (p == "webRequestAuthProvider" && perms.Contains("webRequestBlocking")))
            && origins.All(o => hosts.Any(g => Covers(g, o)));
    }

    // ───────── Opérations (fil de l'interface, appelées par ExtensionHost) ─────────

    public static void Handle(ChromeExtension ext, string ctx, string op, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        string? Str(int i) => Arg(i).ValueKind == JsonValueKind.String ? Arg(i).GetString() : null;
        switch (op)
        {
            case "net.setting.get":
            {
                var name = Str(0) ?? "";
                if (!Defs.ContainsKey(name)) { err("Réglage inconnu : " + name); return; }
                var incognito = Arg(1).ValueKind == JsonValueKind.Object && Arg(1).TryGetProperty("incognito", out var inc) && inc.ValueKind == JsonValueKind.True;
                lock (Gate) ok(GetResult(ext, name, incognito));
                return;
            }
            case "net.setting.set":
            {
                var name = Str(0) ?? "";
                if (!Defs.TryGetValue(name, out var def)) { err("Réglage inconnu : " + name); return; }
                if (!HasPermission(ext, def.Permission)) { err($"La permission « {def.Permission} » manque à l'extension."); return; }
                var scope = Str(2) ?? "regular";
                if (scope is not ("regular" or "regular_only" or "incognito_persistent" or "incognito_session_only")) { err("Portée inconnue : " + scope); return; }
                var value = Arg(1);
                var (_, error) = def.ToPref(value);
                if (error != null) { err(error); return; }
                string before;
                lock (Gate)
                {
                    before = Snapshot(name);
                    if (!Values.TryGetValue(name, out var list)) Values[name] = list = new List<Entry>();
                    list.RemoveAll(e => e.Ext == ext.Id && e.Scope == scope);
                    list.Add(new Entry { Ext = ext.Id, Scope = scope, Value = JsonNode.Parse(value.GetRawText()) });
                    Save();
                }
                ApplyAsync(name).ContinueWith(t => Engine.OnUi(() =>
                {
                    var failure = t.IsFaulted ? t.Exception?.GetBaseException().Message : t.Result;
                    if (failure != null)
                    {
                        // Refusé par le moteur : le réglage précédent reste en place, comme dans Chrome
                        lock (Gate)
                        {
                            if (Values.TryGetValue(name, out var l)) l.RemoveAll(e => e.Ext == ext.Id && e.Scope == scope);
                            Save();
                        }
                        _ = ApplyAsync(name);
                        err("Réglage refusé par le moteur : " + failure);
                        return;
                    }
                    ok(null);
                    NotifyChange(name, before);
                }));
                return;
            }
            case "net.setting.clear":
            {
                var name = Str(0) ?? "";
                if (!Defs.ContainsKey(name)) { err("Réglage inconnu : " + name); return; }
                var scope = Str(1) ?? "regular";
                string before;
                bool removed;
                lock (Gate)
                {
                    before = Snapshot(name);
                    removed = Values.TryGetValue(name, out var list) && list.RemoveAll(e => e.Ext == ext.Id && e.Scope == scope) > 0;
                    if (removed) Save();
                }
                if (!removed) { ok(null); return; }
                ApplyAsync(name).ContinueWith(_ => Engine.OnUi(() => { ok(null); NotifyChange(name, before); }));
                return;
            }

            case "net.auth.listen":
                // Seul l'arrière-plan reçoit les demandes d'identifiants (comme le service worker dans Chrome)
                if (ctx != "bg") { ok(null); return; }
                if (Arg(0).ValueKind == JsonValueKind.True)
                {
                    var urls = Arg(1).ValueKind == JsonValueKind.Array
                        ? Arg(1).EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
                        : new[] { "<all_urls>" };
                    AuthListeners[ext.Id] = urls;
                    ChromeExtensions.Log($"[{ext.Id}] webRequest.onAuthRequired : écoute ({string.Join(" ", urls.Take(4))})");
                    FlushWaiting();
                }
                else AuthListeners.TryRemove(ext.Id, out _);
                ok(null);
                return;
            case "net.auth.reply":
            {
                ok(null);
                var key = Str(0) ?? "";
                if (!AuthPending.TryGetValue(key, out var ask) || ask.Current != ext.Id) return;
                if (Arg(3).ValueKind == JsonValueKind.True) { Next(ask); return; } // aucun écouteur dans cette page
                var cred = Arg(1);
                if (cred.ValueKind == JsonValueKind.Object)
                {
                    var user = cred.TryGetProperty("username", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
                    var pass = cred.TryGetProperty("password", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                    Finish(ask, user, pass);
                }
                else if (Arg(2).ValueKind == JsonValueKind.True) Finish(ask, null, null);
                else Next(ask);
                return;
            }

            case "net.perm.contains":
            {
                var (perms, origins) = ReadPermissions(Arg(0));
                ok(Contains(ext, perms, origins));
                return;
            }
            case "net.perm.request":
            {
                var (perms, origins) = ReadPermissions(Arg(0));
                var added = new List<string>();
                var have = GrantedOf(ext.Id);
                var required = RequiredPermissions(ext).ToHashSet();
                var hosts = RequiredOrigins(ext).ToList();
                foreach (var p in perms) if (!required.Contains(p) && !have.Contains(p)) added.Add(p);
                foreach (var o in origins) if (!hosts.Any(g => Covers(g, o)) && !have.Contains(o)) added.Add(o);
                if (added.Count > 0)
                {
                    lock (Gate)
                    {
                        if (!Granted.TryGetValue(ext.Id, out var set)) Granted[ext.Id] = set = new HashSet<string>();
                        foreach (var a in added) set.Add(a);
                        Save();
                    }
                    ExtensionHost.Emit(ext.Id, "permissions.onAdded", new object[] { new { permissions = added.Where(x => !IsOrigin(x)).ToArray(), origins = added.Where(IsOrigin).ToArray() } });
                }
                ok(true);
                return;
            }
            case "net.perm.remove":
            {
                var (perms, origins) = ReadPermissions(Arg(0));
                var required = RequiredPermissions(ext).ToHashSet();
                if (perms.Any(required.Contains)) { err("You cannot remove required permissions."); return; }
                var removed = new List<string>();
                lock (Gate)
                {
                    if (Granted.TryGetValue(ext.Id, out var set))
                        foreach (var x in perms.Concat(origins)) if (set.Remove(x)) removed.Add(x);
                    if (removed.Count > 0) Save();
                }
                if (removed.Count > 0)
                    ExtensionHost.Emit(ext.Id, "permissions.onRemoved", new object[] { new { permissions = removed.Where(x => !IsOrigin(x)).ToArray(), origins = removed.Where(IsOrigin).ToArray() } });
                ok(removed.Count > 0);
                return;
            }
            case "net.perm.all":
            {
                var granted = GrantedOf(ext.Id);
                ok(new
                {
                    permissions = RequiredPermissions(ext).Concat(granted.Where(g => !IsOrigin(g))).Distinct().ToArray(),
                    origins = RequiredOrigins(ext).Concat(granted.Where(IsOrigin)).Distinct().ToArray(),
                });
                return;
            }

            case "net.notif.create":
            {
                var id = Str(0) ?? "";
                var update = Arg(2).ValueKind == JsonValueKind.True;
                var shown = Notifications.Show(ext, id, Arg(1), update);
                ok(update ? shown : id);
                return;
            }
            case "net.notif.clear": ok(Notifications.Close(ext.Id, Str(0) ?? "", byUser: false)); return;
            case "net.notif.all": ok(Notifications.All(ext.Id)); return;

            default:
                ChromeExtensions.Log($"[{ext.Id}] opération non gérée : {op}");
                ok(null);
                return;
        }
    }

    // ───────── webRequest.onAuthRequired → GetAuthCredentials du moteur ─────────

    /// <summary>Extensions dont l'arrière-plan écoute onAuthRequired (filtre d'adresses).</summary>
    static readonly ConcurrentDictionary<string, string[]> AuthListeners = new();
    static readonly ConcurrentDictionary<string, AuthAsk> AuthPending = new();
    static readonly List<AuthAsk> Waiting = new();
    static long _authSeq;

    sealed class AuthAsk
    {
        public required string Key;
        public required IAuthCallback Callback;
        public required object Details;
        public required string Url;
        public required bool IsProxy;
        public readonly List<string> Asked = new();
        public string? Current;
        public Timer? Timer;
        public int Done;
        public DateTime Since = DateTime.UtcNow;
    }

    /// <summary>
    /// Le moteur demande des identifiants (site ou proxy) — fil réseau de CEF. true : une extension répondra (plus tard, par le rappel) ;
    /// false : personne n'écoute, comportement habituel du moteur.
    /// </summary>
    public static bool GetAuthCredentials(int? tabId, string originUrl, bool isProxy, string host, int port, string realm, string scheme, IAuthCallback callback)
    {
        try
        {
            var proxyOwner = isProxy ? ProxyOwner() : null;
            var willAnswer = Candidates(originUrl, isProxy, Array.Empty<string>()).Any();
            // Proxy posé par une extension dont l'arrière-plan n'écoute pas encore (démarrage de Plume) : on l'attend un peu
            var wait = !willAnswer && proxyOwner != null && ChromeExtensions.Installed.FirstOrDefault(e => e.Id == proxyOwner && e.Enabled) is { } owner
                       && (HasPermission(owner, "webRequestAuthProvider") || HasPermission(owner, "webRequest"));
            if (!willAnswer && !wait) return false;
            var key = "plume-auth-" + Interlocked.Increment(ref _authSeq);
            var url = string.IsNullOrEmpty(originUrl) ? "" : originUrl;
            var details = new
            {
                requestId = key, url, method = "GET", frameId = 0, parentFrameId = -1, tabId = tabId ?? -1, type = "main_frame",
                timeStamp = (double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), scheme = (scheme ?? "").ToLowerInvariant(), realm = realm ?? "",
                challenger = new { host, port }, isProxy, statusCode = isProxy ? 407 : 401,
                statusLine = isProxy ? "HTTP/1.1 407 Proxy Authentication Required" : "HTTP/1.1 401 Unauthorized",
                responseHeaders = Array.Empty<object>(), documentLifecycle = "active", frameType = "outermost_frame",
            };
            var ask = new AuthAsk { Key = key, Callback = callback, Details = details, Url = url, IsProxy = isProxy };
            AuthPending[key] = ask;
            if (willAnswer) Engine.OnUi(() => Next(ask));
            else
            {
                lock (Waiting) Waiting.Add(ask);
                ask.Timer = new Timer(_ => Engine.OnUi(() => { lock (Waiting) Waiting.Remove(ask); Next(ask); }), null, 20000, Timeout.Infinite);
            }
            return true;
        }
        catch (Exception ex)
        {
            ChromeExtensions.Log("Identifiants (onAuthRequired) : " + ex.Message);
            return false;
        }
    }

    /// <summary>Extension qui a posé le proxy en vigueur (ou null).</summary>
    static string? ProxyOwner()
    {
        lock (Gate) return Effective("proxy", false)?.Ext;
    }

    static IEnumerable<string> Candidates(string url, bool isProxy, IReadOnlyCollection<string> asked)
    {
        var owner = isProxy ? ProxyOwner() : null;
        var list = AuthListeners.Where(kv => !asked.Contains(kv.Key) && Matches(kv.Value, url)).Select(kv => kv.Key).ToList();
        // Le propriétaire du proxy d'abord : c'est lui qui en connaît les identifiants
        if (owner != null && list.Remove(owner)) list.Insert(0, owner);
        return list.Where(id => ChromeExtensions.Installed.Any(e => e.Id == id && e.Enabled));
    }

    static bool Matches(string[] patterns, string url)
    {
        foreach (var p in patterns)
        {
            if (p is "<all_urls>" or "*://*/*") return true;
            if (string.IsNullOrEmpty(url)) continue;
            try
            {
                if (ChromeExtensions.PatternRegex(p) is { } rx && System.Text.RegularExpressions.Regex.IsMatch(url, rx)) return true;
                if (Covers(p, url)) return true;
            }
            catch { }
        }
        return false;
    }

    static void FlushWaiting()
    {
        List<AuthAsk> ready;
        lock (Waiting) { ready = Waiting.ToList(); Waiting.Clear(); }
        foreach (var ask in ready)
        {
            try { ask.Timer?.Dispose(); } catch { }
            Next(ask);
        }
    }

    /// <summary>Demande à l'extension suivante (fil de l'interface) ; sans plus personne à qui demander, le moteur abandonne.</summary>
    static void Next(AuthAsk ask)
    {
        if (Volatile.Read(ref ask.Done) != 0) return;
        try { ask.Timer?.Dispose(); } catch { }
        foreach (var ext in Candidates(ask.Url, ask.IsProxy, ask.Asked).ToList())
        {
            ask.Asked.Add(ext);
            if (!ExtensionHost.Emit(ext, "webRequest.__auth", new[] { ask.Details, ask.Key }, backgroundOnly: true)) continue;
            ask.Current = ext;
            // Arrière-plan muet : on passe à la suite au bout de 30 s
            ask.Timer = new Timer(_ => Engine.OnUi(() => { if (ask.Current == ext) Next(ask); }), null, 30000, Timeout.Infinite);
            return;
        }
        Finish(ask, null, null);
    }

    static void Finish(AuthAsk ask, string? user, string? pass)
    {
        if (Interlocked.Exchange(ref ask.Done, 1) != 0) return;
        try { ask.Timer?.Dispose(); } catch { }
        AuthPending.TryRemove(ask.Key, out _);
        try
        {
            using (ask.Callback)
            {
                if (ask.Callback.IsDisposed) return;
                if (user != null) ask.Callback.Continue(user, pass ?? "");
                else ask.Callback.Cancel();
            }
        }
        catch { }
    }

    /// <summary>L'arrière-plan de l'extension (re)charge : ses écouteurs d'avant n'existent plus.</summary>
    public static void BackgroundReset(string extId)
    {
        AuthListeners.TryRemove(extId, out _);
        foreach (var ask in AuthPending.Values.Where(a => a.Current == extId).ToList()) Engine.OnUi(() => Next(ask));
    }

    // ───────── Erreurs réseau : proxy.onProxyError, webRequest.onErrorOccurred ─────────

    static readonly HashSet<CefErrorCode> ProxyErrors = new()
    {
        CefErrorCode.ProxyConnectionFailed, CefErrorCode.TunnelConnectionFailed, CefErrorCode.ProxyAuthUnsupported,
        CefErrorCode.ProxyCertificateInvalid, CefErrorCode.MandatoryProxyConfigurationFailed, CefErrorCode.SocksConnectionFailed,
        CefErrorCode.SocksConnectionHostUnreachable, CefErrorCode.ProxyHttp11Required, CefErrorCode.TimedOut, CefErrorCode.ConnectionTimedOut,
        CefErrorCode.NetworkChanged, CefErrorCode.NetworkIoSuspended, CefErrorCode.UnexpectedProxyAuth, CefErrorCode.ProxyAuthRequestedWithNoConnection,
    };
    static readonly ConcurrentDictionary<string, long> LastError = new();
    static long _errorSeq;

    /// <summary>« ProxyConnectionFailed » → « net::ERR_PROXY_CONNECTION_FAILED » (nom des erreurs de Chrome).</summary>
    internal static string ErrorName(CefErrorCode code)
    {
        var name = code.ToString();
        var sb = new StringBuilder("net::ERR_");
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])))) sb.Append('_');
            sb.Append(char.ToUpperInvariant(name[i]));
        }
        return sb.ToString();
    }

    /// <summary>Une requête a échoué (fil réseau du moteur) : les extensions intéressées sont prévenues, sans inonder les pages.</summary>
    public static void OnLoadFailed(CefErrorCode code, string url, ResourceType type, string method, int? tabId, bool mainFrame)
    {
        try
        {
            if (code is CefErrorCode.None or CefErrorCode.Aborted or CefErrorCode.BlockedByClient or CefErrorCode.BlockedByResponse) return;
            var proxyError = _proxyActiveFlag && ProxyErrors.Contains(code);
            var frame = type is ResourceType.MainFrame or ResourceType.SubFrame;
            if (!proxyError && !frame) return;
            // Au plus une fois par seconde pour une même erreur sur un même genre de ressource
            var now = Environment.TickCount64;
            var throttle = code + "|" + type;
            if (LastError.TryGetValue(throttle, out var last) && now - last < 1000) return;
            LastError[throttle] = now;
            var error = ErrorName(code);
            var kind = type switch
            {
                ResourceType.MainFrame => "main_frame", ResourceType.SubFrame => "sub_frame", ResourceType.Stylesheet => "stylesheet",
                ResourceType.Script => "script", ResourceType.Image => "image", ResourceType.FontResource => "font",
                ResourceType.Xhr => "xmlhttprequest", ResourceType.Media => "media", ResourceType.Ping => "ping", _ => "other",
            };
            Engine.OnUi(() =>
            {
                foreach (var e in ChromeExtensions.Installed.Where(x => x.Enabled).ToList())
                {
                    if (proxyError && HasPermission(e, "proxy"))
                        ExtensionHost.Emit(e.Id, "proxy.onProxyError", new object[] { new { fatal = true, error, details = "" } }, backgroundOnly: true);
                    if (HasPermission(e, "webRequest"))
                        ExtensionHost.Emit(e.Id, "webRequest.onErrorOccurred", new object[] { new
                        {
                            requestId = "plume-err-" + Interlocked.Increment(ref _errorSeq), url, method = string.IsNullOrEmpty(method) ? "GET" : method,
                            frameId = mainFrame ? 0 : 1, parentFrameId = mainFrame ? -1 : 0, tabId = tabId ?? -1, type = kind,
                            timeStamp = (double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), error, fromCache = false,
                            documentLifecycle = "active", frameType = mainFrame ? "outermost_frame" : "sub_frame",
                        } }, backgroundOnly: true);
                }
            });
        }
        catch { }
    }

    // ───────── chrome.idle : session Windows verrouillée ─────────

    static volatile bool _locked;
    /// <summary>La session Windows est verrouillée (chrome.idle → « locked »).</summary>
    public static bool Locked => _locked;

    static void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock) _locked = true;
        else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) _locked = false;
    }

    // ───────── chrome.notifications : fenêtres de notification de Plume ─────────

    static class Notifications
    {
        sealed class Shown
        {
            public required string Ext;
            public required string Id;
            public required Window Window;
            public DispatcherTimer? Timer;
        }

        static readonly List<Shown> List = new();
        const int MaxVisible = 4;

        public static Dictionary<string, bool> All(string extId) => List.Where(n => n.Ext == extId).ToDictionary(n => n.Id, _ => true);

        public static bool Show(ChromeExtension ext, string id, JsonElement o, bool update)
        {
            var existing = List.FirstOrDefault(n => n.Ext == ext.Id && n.Id == id);
            if (update && existing == null) return false;
            try
            {
                string S(string key) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                bool B(string key) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
                var title = S("title");
                var message = S("message");
                var context = S("contextMessage");
                var icon = LoadImage(ext, S("iconUrl")) ?? (ext.IconPath is { } ip && File.Exists(ip) ? SafeImage(() => Ui.LoadImageUnlocked(ip)) : null);
                var image = LoadImage(ext, S("imageUrl"));
                var items = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Array
                    ? it.EnumerateArray().Select(x => (T: x.TryGetProperty("title", out var a) ? a.GetString() ?? "" : "", M: x.TryGetProperty("message", out var b) ? b.GetString() ?? "" : "")).ToList()
                    : new List<(string T, string M)>();
                var buttons = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("buttons", out var bt) && bt.ValueKind == JsonValueKind.Array
                    ? bt.EnumerateArray().Select(x => x.TryGetProperty("title", out var a) ? a.GetString() ?? "" : "").Take(2).ToList()
                    : new List<string>();
                int? progress = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("progress", out var pg) && pg.ValueKind == JsonValueKind.Number && pg.TryGetInt32(out var pv) ? Math.Clamp(pv, 0, 100) : null;
                // Mise à jour : les champs absents gardent leur valeur (on remplace simplement la fenêtre)
                if (existing != null) Remove(existing, fire: false);

                var w = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                    ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
                    Width = 370, Focusable = false, Title = ext.Name,
                };
                var shown = new Shown { Ext = ext.Id, Id = id, Window = w };

                var body = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
                var header = new DockPanel { LastChildFill = true };
                var close = new Button { Content = "✕", Padding = new Thickness(6, 0, 6, 1), FontSize = 11, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Fermer" };
                close.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
                close.SetResourceReference(Control.ForegroundProperty, "TextDim");
                close.Click += (_, _) => Close(ext.Id, id, byUser: true);
                DockPanel.SetDock(close, Dock.Right);
                header.Children.Add(close);
                header.Children.Add(Ui.Text(ext.Name, 11, "TextDim"));
                body.Children.Add(header);
                if (title.Length > 0) { var t = Ui.Text(title, 13.5, "TextMain", weight: FontWeights.SemiBold); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); body.Children.Add(t); }
                if (message.Length > 0) { var t = Ui.Text(message, 12.5); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.Margin = new Thickness(0, 3, 0, 0); body.Children.Add(t); }
                foreach (var (it1, it2) in items.Take(5))
                {
                    var t = Ui.Text(it1 + (it2.Length > 0 ? " — " + it2 : ""), 12, "TextMain");
                    t.Margin = new Thickness(0, 2, 0, 0);
                    body.Children.Add(t);
                }
                if (progress is int pct)
                {
                    var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = pct, Height = 4, Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(0) };
                    bar.SetResourceReference(Control.ForegroundProperty, "Accent");
                    bar.SetResourceReference(Control.BackgroundProperty, "BgHover");
                    body.Children.Add(bar);
                }
                if (context.Length > 0) { var t = Ui.Text(context, 11, "TextDim"); t.Margin = new Thickness(0, 4, 0, 0); body.Children.Add(t); }
                if (image != null) body.Children.Add(new Image { Source = image, MaxHeight = 160, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
                if (buttons.Count > 0)
                {
                    var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                    for (int i = 0; i < buttons.Count; i++)
                    {
                        int index = i;
                        var b = Ui.TextButton(buttons[i], "OutlineButton", (_, e) =>
                        {
                            e.Handled = true;
                            ExtensionHost.Emit(ext.Id, "notifications.onButtonClicked", new object[] { id, index });
                            Close(ext.Id, id, byUser: true);
                        });
                        b.Margin = new Thickness(0, 0, 8, 0);
                        row.Children.Add(b);
                    }
                    body.Children.Add(row);
                }

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (icon != null) grid.Children.Add(new Image { Source = icon, Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) });
                Grid.SetColumn(body, 1);
                grid.Children.Add(body);
                var card = new Border { Child = grid, Padding = new Thickness(14, 10, 10, 12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(8), Cursor = System.Windows.Input.Cursors.Hand };
                card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
                card.SetResourceReference(Border.BorderBrushProperty, "Accent");
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35 };
                card.MouseLeftButtonUp += (_, e) =>
                {
                    if (e.Handled || e.OriginalSource is DependencyObject d && FindButton(d)) return;
                    ExtensionHost.Emit(ext.Id, "notifications.onClicked", new object[] { id });
                    Close(ext.Id, id, byUser: true);
                };
                w.Content = card;
                w.SizeChanged += (_, _) => Layout();
                if (!B("requireInteraction"))
                {
                    shown.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                    shown.Timer.Tick += (_, _) => Close(ext.Id, id, byUser: false);
                    card.MouseEnter += (_, _) => shown.Timer?.Stop();
                    card.MouseLeave += (_, _) => shown.Timer?.Start();
                    shown.Timer.Start();
                }
                List.Add(shown);
                while (List.Count > MaxVisible) Close(List[0].Ext, List[0].Id, byUser: false);
                w.Left = SystemParameters.WorkArea.Right - w.Width - 8;
                w.Top = SystemParameters.WorkArea.Bottom - 120;
                w.Show();
                Layout();
                return true;
            }
            catch (Exception ex)
            {
                ChromeExtensions.Log($"[{ext.Id}] notification : {ex.Message}");
                return false;
            }
        }

        static bool FindButton(DependencyObject d)
        {
            for (var x = d; x != null; x = x is Visual || x is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : null)
                if (x is Button) return true;
            return false;
        }

        public static bool Close(string extId, string id, bool byUser)
        {
            var n = List.FirstOrDefault(x => x.Ext == extId && x.Id == id);
            if (n == null) return false;
            Remove(n, fire: true, byUser);
            return true;
        }

        static void Remove(Shown n, bool fire, bool byUser = false)
        {
            List.Remove(n);
            n.Timer?.Stop();
            try { n.Window.Close(); } catch { }
            if (fire) ExtensionHost.Emit(n.Ext, "notifications.onClosed", new object[] { n.Id, byUser });
            Layout();
        }

        /// <summary>Les notifications s'empilent dans le coin bas droit de l'écran, la plus récente en bas.</summary>
        static void Layout()
        {
            var area = SystemParameters.WorkArea;
            double bottom = area.Bottom;
            for (int i = List.Count - 1; i >= 0; i--)
            {
                var w = List[i].Window;
                var h = w.ActualHeight > 0 ? w.ActualHeight : 120;
                w.Left = area.Right - w.Width;
                w.Top = bottom - h;
                bottom -= h;
            }
        }

        static ImageSource? SafeImage(Func<ImageSource> load)
        {
            try { return load(); } catch { return null; }
        }

        /// <summary>Image d'une notification : fichier de l'extension (adresse relative ou https://plume.local/ext/…) ou data:.</summary>
        static ImageSource? LoadImage(ChromeExtension ext, string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                byte[]? bytes = null;
                if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = url.IndexOf(',');
                    if (comma > 0 && url[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase)) bytes = Convert.FromBase64String(url[(comma + 1)..]);
                }
                else
                {
                    var rel = url;
                    var baseUrl = ChromeExtensions.BaseUrl(ext);
                    if (rel.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase)) rel = rel[baseUrl.Length..];
                    else if (rel.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)) rel = System.Text.RegularExpressions.Regex.Replace(rel, "^chrome-extension://[^/]+/", "");
                    else if (rel.Contains("://", StringComparison.Ordinal)) return null;
                    int q = rel.IndexOfAny(new[] { '?', '#' });
                    if (q >= 0) rel = rel[..q];
                    rel = Uri.UnescapeDataString(rel).TrimStart('/');
                    var full = Path.GetFullPath(Path.Combine(ext.Folder, rel));
                    if (full.StartsWith(Path.GetFullPath(ext.Folder), StringComparison.OrdinalIgnoreCase) && File.Exists(full)) bytes = File.ReadAllBytes(full);
                }
                if (bytes == null || bytes.Length == 0) return null;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }
    }
}
