using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Ce qui touche aux cadres des onglets pour les extensions :
///  • chrome.webNavigation : onBeforeNavigate, onCommitted, onDOMContentLoaded, onCompleted, onErrorOccurred,
///    onCreatedNavigationTarget, getFrame, getAllFrames (identifiants de cadres de <see cref="FrameIds"/>) ;
///  • tabs.executeScript / tabs.insertCSS / tabs.removeCSS (MV2) dans un cadre précis ou tous (frameId, allFrames) ;
///  • chrome.privacy appliqué aux préférences du moteur.
/// Les évènements partent vers les arrière-plans depuis le fil du moteur, dans la même file que ceux de webRequest (ordre gardé).
/// </summary>
public static class ExtensionFrames
{
    static readonly ConcurrentDictionary<string, (ChromeExtension Ext, ChromiumWebBrowser Browser)> Backgrounds = new();

    /// <summary>Arrière-plan d'une extension créé (ExtensionHost).</summary>
    public static void Register(ChromeExtension ext, ChromiumWebBrowser b) => Backgrounds[ext.Id] = (ext, b);

    /// <summary>Arrière-plan fermé ou rechargé : ses écouteurs réseau disparaissent avec lui.</summary>
    public static void Unregister(string extId)
    {
        Backgrounds.TryRemove(extId, out _);
        WebRequest.Forget(extId);
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Évènement webNavigation pour les extensions qui en ont la permission.</summary>
    static void Fire(string name, object details, bool now)
    {
        if (Backgrounds.IsEmpty) return;
        string? json = null;
        foreach (var (id, (ext, b)) in Backgrounds)
        {
            if (!ExtensionPermissions.Of(ext).Has("webNavigation")) continue;
            IBrowser? br;
            try { if (b.IsDisposed || !b.IsBrowserInitialized) continue; br = b.GetBrowser(); } catch { continue; }
            if (br == null) continue;
            json ??= JsonSerializer.Serialize(details);
            WebRequest.Post(id, br, "{\"k\":\"event\",\"ext\":" + JsonSerializer.Serialize(id) + ",\"name\":" + JsonSerializer.Serialize("webNavigation." + name) + ",\"args\":[" + json + "]}", now);
        }
    }

    // ───────── webNavigation ─────────

    /// <summary>Branche les évènements de navigation d'un onglet (à la création de son moteur).</summary>
    public static void AttachTab(BrowserTab tab, ChromiumWebBrowser b)
    {
        b.FrameLoadStart += (_, e) =>
        {
            try
            {
                int t = tab.ExtId, fid = FrameIds.Of(t, e.Frame);
                if (fid < 0) return;
                Fire("onCommitted", new
                {
                    tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = e.Url ?? "", processId = -1, timeStamp = Now(),
                    transitionType = Transition(e.TransitionType, fid == 0), transitionQualifiers = Qualifiers(e.TransitionType),
                    frameType = fid == 0 ? "outermost_frame" : "sub_frame", documentLifecycle = "active",
                }, true);
            }
            catch { }
        };
        b.FrameLoadEnd += (_, e) =>
        {
            try
            {
                int t = tab.ExtId, fid = FrameIds.Of(t, e.Frame);
                if (fid < 0) return;
                var d = new { tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = e.Url ?? "", processId = -1, timeStamp = Now(),
                              frameType = fid == 0 ? "outermost_frame" : "sub_frame", documentLifecycle = "active" };
                // Le moteur ne signale pas DOMContentLoaded : il part juste avant onCompleted
                Fire("onDOMContentLoaded", d, false);
                Fire("onCompleted", d, false);
            }
            catch { }
        };
        b.LoadError += (_, e) =>
        {
            try
            {
                int t = tab.ExtId, fid = FrameIds.Of(t, e.Frame);
                if (fid < 0) return;
                Fire("onErrorOccurred", new { tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = e.FailedUrl ?? "", processId = -1, timeStamp = Now(),
                                               error = "net::ERR_" + Regex.Replace(e.ErrorCode.ToString(), "(?<=[a-z0-9])([A-Z])", "_$1").ToUpperInvariant() }, false);
            }
            catch { }
        };
    }

    /// <summary>Une navigation va commencer dans un cadre de l'onglet (fil du moteur, voir PlumeRequestHandler).</summary>
    public static void BeforeNavigate(int tabId, IFrame frame, IRequest request)
    {
        if (Backgrounds.IsEmpty) return;
        try
        {
            int fid = FrameIds.Of(tabId, frame);
            if (fid < 0) return;
            Fire("onBeforeNavigate", new { tabId, frameId = fid, parentFrameId = FrameIds.ParentOf(tabId, frame), url = request.Url ?? "", processId = -1, timeStamp = Now(),
                                           frameType = fid == 0 ? "outermost_frame" : "sub_frame", documentLifecycle = "active" }, true);
        }
        catch { }
    }

    /// <summary>Onglet ouvert par une page (lien target=_blank, window.open) : webNavigation.onCreatedNavigationTarget.</summary>
    public static void CreatedNavigationTarget(int sourceTabId, int tabId, string url) =>
        Fire("onCreatedNavigationTarget", new { sourceTabId, sourceProcessId = -1, sourceFrameId = 0, tabId, url, timeStamp = Now() }, true);

    public static void TabClosed(int tabId) => FrameIds.Forget(tabId);

    static string Transition(TransitionType t, bool main) => ((int)t & 0xFF) switch
    {
        0 => "link", 1 => "typed", 2 => "auto_bookmark", 3 => "auto_subframe", 4 => "manual_subframe", 5 => "generated",
        6 => "auto_toplevel", 7 => "form_submit", 8 => "reload", 9 => "keyword", 10 => "keyword_generated",
        _ => main ? "link" : "auto_subframe",
    };

    static string[] Qualifiers(TransitionType t)
    {
        var q = new List<string>();
        uint v = (uint)t;
        if ((v & 0x40000000u) != 0) q.Add("client_redirect");
        if ((v & 0x80000000u) != 0) q.Add("server_redirect");
        if ((v & 0x01000000u) != 0) q.Add("forward_back");
        if ((v & 0x02000000u) != 0) q.Add("from_address_bar");
        return q.ToArray();
    }

    /// <summary>webNavigation.getFrame / getAllFrames.</summary>
    internal static object? Frames(BrowserTab? tab, int? frameId)
    {
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized) return null;
        IBrowser br;
        try { br = tab.Browser.GetBrowser(); } catch { return null; }
        var list = new List<object>();
        foreach (var f in br.GetAllFrames())
        {
            using (f)
            {
                if (!f.IsValid) continue;
                int id = FrameIds.Of(tab.ExtId, f);
                if (id < 0 || (frameId is int want && want != id)) continue;
                list.Add(new { frameId = id, parentFrameId = FrameIds.ParentOf(tab.ExtId, f), url = f.Url ?? "", errorOccurred = false, processId = -1,
                               frameType = id == 0 ? "outermost_frame" : "sub_frame", documentLifecycle = "active" });
            }
        }
        if (frameId != null) return list.FirstOrDefault();
        return list;
    }

    // ───────── tabs.executeScript / insertCSS / removeCSS (MV2) ─────────

    /// <summary>Cadres visés : un frameId, ou tous (allFrames ; les about:blank seulement avec matchAboutBlank).</summary>
    static List<IFrame> Targets(BrowserTab tab, IBrowser br, bool allFrames, int frameId, bool aboutBlank)
    {
        var list = new List<IFrame>();
        if (!allFrames)
        {
            if (FrameIds.Find(tab.ExtId, br, frameId) is { } one) list.Add(one);
            return list;
        }
        foreach (var f in br.GetAllFrames())
        {
            bool keep = false;
            try
            {
                var u = f.Url ?? "";
                keep = f.IsValid && (f.IsMain || WebRequest.IsWeb(u) || (aboutBlank && (u == "" || u.StartsWith("about:", StringComparison.Ordinal))));
            }
            catch { }
            if (keep) list.Add(f); else f.Dispose();
        }
        return list;
    }

    internal static async Task ExecAsync(ChromeExtension ext, BrowserTab? tab, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized) { err("Cannot access contents of the page."); return; }
        var code = Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() : Arg(2).ValueKind == JsonValueKind.String ? ReadFile(ext, Arg(2).GetString()) : null;
        if (code == null) { err("No source code or file specified."); return; }
        bool all = Arg(3).ValueKind == JsonValueKind.True, blank = Arg(6).ValueKind == JsonValueKind.True;
        int frameId = Arg(4).TryGetInt32Safe() ?? 0;
        IBrowser br;
        try { br = tab.Browser.GetBrowser(); } catch { err("Cannot access contents of the page."); return; }
        var frames = Targets(tab, br, all, frameId, blank);
        if (frames.Count == 0) { err($"No frame with id {frameId} in tab {tab.ExtId}."); return; }
        ExtensionHost.MarkInjected(ext.Id, tab);
        var results = new List<object?>();
        try
        {
            foreach (var f in frames) results.Add(await RunInFrameAsync(ext, tab, f, code));
        }
        catch (Exception ex) { err(ex.Message); return; }
        finally { foreach (var f in frames) try { f.Dispose(); } catch { } }
        ok(results);
    }

    /// <summary>Identifiant DevTools du cadre principal de chaque onglet (mis de côté : une requête de moins par injection).</summary>
    static readonly ConcurrentDictionary<int, string> RootFrames = new();

    /// <summary>
    /// Code dans le monde isolé de l'extension pour ce cadre (même monde que ses scripts de contenu, avec son chrome.*).
    /// Cadre introuvable côté DevTools (cadre d'un autre processus) : exécuté dans le cadre par le moteur, sans chrome.*.
    /// </summary>
    static async Task<object?> RunInFrameAsync(ChromeExtension ext, BrowserTab tab, IFrame frame, string code)
    {
        string? cdpId = null;
        bool main = frame.IsMain;
        if (main && RootFrames.TryGetValue(tab.ExtId, out var cached)) cdpId = cached;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (cdpId == null)
            {
                cdpId = await DevToolsFrameAsync(tab, frame);
                if (cdpId == null) break;
                if (main) RootFrames[tab.ExtId] = cdpId;
            }
            using var world = await tab.DevToolsAsync("Page.createIsolatedWorld", new() { ["frameId"] = cdpId, ["worldName"] = ChromeExtensions.WorldName(ext) });
            if (world != null && world.RootElement.TryGetProperty("executionContextId", out var cid))
            {
                using var r = await tab.EvaluateInContextAsync(cid.GetInt32(), ChromeExtensions.IsolatedBootstrap(ext) + ";\n" + code);
                try
                {
                    if (r != null && r.RootElement.TryGetProperty("exceptionDetails", out var ex))
                        ChromeExtensions.Log($"[{ext.Id}] tabs.executeScript : {Trunc(ex.ToString(), 300)}");
                    if (r != null && r.RootElement.TryGetProperty("result", out var res) && res.TryGetProperty("value", out var v)) return v.Clone();
                }
                catch { }
                return null;
            }
            // Identifiant périmé (page rechargée dans un autre processus) : on le redemande une fois
            if (main) RootFrames.TryRemove(tab.ExtId, out _);
            cdpId = null;
        }
        try
        {
            if (!frame.IsValid) return null;
            var r = await frame.EvaluateScriptAsync(code, timeout: TimeSpan.FromSeconds(10));
            return r.Success ? r.Result : null;
        }
        catch { return null; }
    }

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>Cadre DevTools correspondant à un cadre du moteur (même adresse, même nom, même chaîne de parents).</summary>
    static async Task<string?> DevToolsFrameAsync(BrowserTab tab, IFrame frame)
    {
        using var tree = await tab.DevToolsAsync("Page.getFrameTree");
        if (tree == null || !tree.RootElement.TryGetProperty("frameTree", out var root)) return null;
        if (frame.IsMain) return root.GetProperty("frame").GetProperty("id").GetString();
        // Chaîne (adresse, nom) du cadre jusqu'à la page
        var chain = new List<(string Url, string Name)>();
        IFrame? f = frame;
        bool owned = false;
        while (f != null && f.IsValid && !f.IsMain && chain.Count < 32)
        {
            chain.Add((f.Url ?? "", f.Name ?? ""));
            var p = f.Parent;
            if (owned) f.Dispose();
            f = p; owned = true;
        }
        if (owned) f?.Dispose();
        chain.Reverse();
        return Match(root, chain, 0);
    }

    static string? Match(JsonElement node, List<(string Url, string Name)> chain, int depth)
    {
        if (depth == chain.Count) return node.GetProperty("frame").GetProperty("id").GetString();
        if (!node.TryGetProperty("childFrames", out var kids)) return null;
        var (url, name) = chain[depth];
        foreach (var k in kids.EnumerateArray())
        {
            var fr = k.GetProperty("frame");
            var u = fr.TryGetProperty("url", out var uu) ? uu.GetString() ?? "" : "";
            if (fr.TryGetProperty("urlFragment", out var frag)) u += frag.GetString();
            var n = fr.TryGetProperty("name", out var nn) ? nn.GetString() ?? "" : "";
            if (!SameUrl(u, url) || (n != name && name != "")) continue;
            if (Match(k, chain, depth + 1) is { } hit) return hit;
        }
        return null;
    }

    static bool SameUrl(string a, string b)
    {
        static string Strip(string s) { int h = s.IndexOf('#'); return h < 0 ? s : s[..h]; }
        return Strip(a) == Strip(b);
    }

    internal static void Css(ChromeExtension ext, BrowserTab? tab, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized) { err("Cannot access contents of the page."); return; }
        var css = Arg(1).ValueKind == JsonValueKind.String ? Arg(1).GetString() : Arg(2).ValueKind == JsonValueKind.String ? ReadFile(ext, Arg(2).GetString()) : null;
        if (css == null) { err("No source code or file specified."); return; }
        bool all = Arg(3).ValueKind == JsonValueKind.True, remove = Arg(5).ValueKind == JsonValueKind.True, blank = Arg(6).ValueKind == JsonValueKind.True;
        int frameId = Arg(4).TryGetInt32Safe() ?? 0;
        IBrowser br;
        try { br = tab.Browser.GetBrowser(); } catch { err("Cannot access contents of the page."); return; }
        var frames = Targets(tab, br, all, frameId, blank);
        if (frames.Count == 0) { err($"No frame with id {frameId} in tab {tab.ExtId}."); return; }
        var script = ExtensionStyles.Script(css, remove);
        foreach (var f in frames)
        {
            try { if (f.IsValid) f.ExecuteJavaScriptAsync(script); } catch { }
            try { f.Dispose(); } catch { }
        }
        ok(null);
    }

    static string? ReadFile(ChromeExtension ext, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return null;
        try
        {
            var root = Path.GetFullPath(ext.Folder);
            var full = Path.GetFullPath(Path.Combine(root, relative.TrimStart('/')));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }
        catch { return null; }
    }

    static int? TryGetInt32Safe(this JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) ? v : null;

    // ───────── chrome.privacy ─────────

    static readonly Dictionary<string, JsonElement> PrivacyValues = new();

    internal static object? PrivacyGet(string ext, string key)
    {
        lock (PrivacyValues) return PrivacyValues.TryGetValue(ext + "|" + key, out var v) ? v : null;
    }

    /// <summary>Réglage d'une extension (null = rendu au moteur), appliqué aux préférences du moteur quand Plume sait le faire.</summary>
    internal static void PrivacySet(string ext, string key, JsonElement value)
    {
        bool clear = value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        lock (PrivacyValues)
        {
            if (clear) PrivacyValues.Remove(ext + "|" + key);
            else PrivacyValues[ext + "|" + key] = value.Clone();
        }
        (string Pref, object? Value)? pref = key switch
        {
            // Prédiction réseau : 2 = jamais, 0 = standard
            "network.networkPredictionEnabled" => ("net.network_prediction_options", clear ? null : value.ValueKind == JsonValueKind.False ? 2 : 0),
            "network.webRTCIPHandlingPolicy" => ("webrtc.ip_handling_policy", clear ? null : value.ValueKind == JsonValueKind.String ? value.GetString() : null),
            "websites.hyperlinkAuditingEnabled" => ("enable_a_ping", clear ? null : value.ValueKind == JsonValueKind.True),
            _ => null,
        };
        if (pref == null) return;
        var (name, v) = pref.Value;
        Cef.UIThreadTaskFactory.StartNew(() =>
        {
            try
            {
                var rc = Cef.GetGlobalRequestContext();
                if (rc == null || !rc.CanSetPreference(name)) return;
                if (!rc.SetPreference(name, v, out var error)) ChromeExtensions.Log($"[{ext}] privacy {key} : {error}");
            }
            catch (Exception ex) { ChromeExtensions.Log($"[{ext}] privacy {key} : {ex.Message}"); }
        });
    }
}
