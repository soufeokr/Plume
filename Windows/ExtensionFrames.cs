using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using CefSharp;
using System.Windows.Controls;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Ce qui touche aux cadres des onglets pour les extensions :
///  • chrome.webNavigation : onBeforeNavigate, onCommitted, onDOMContentLoaded, onCompleted, onErrorOccurred,
///    onCreatedNavigationTarget, getFrame, getAllFrames (identifiants de cadres de <see cref="FrameIds"/>) ;
///  • tabs.executeScript / tabs.insertCSS / tabs.removeCSS (MV2) dans un cadre précis ou tous (frameId, allFrames).
/// (chrome.privacy : voir ExtensionNet.)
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

    /// <summary>Ce navigateur est l'arrière-plan de l'extension (tout fil).</summary>
    public static bool IsBackground(string extId, ChromiumWebBrowser b) => Backgrounds.TryGetValue(extId, out var x) && ReferenceEquals(x.Browser, b);

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Évènement webNavigation pour les extensions qui en ont la permission.</summary>
    static void Fire(string name, object details, bool now)
    {
        if (ExtensionHost.AnyAsleep) ExtensionHost.FireAsleep("webNavigation." + name, details);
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
        // Onglet privé : jamais montré aux extensions (comme Chrome sans l'autorisation « navigation privée »)
        if (tab.IsPrivate) return;
        b.FrameLoadStart += (_, e) =>
        {
            try
            {
                int t = tab.ExtId, fid = FrameIds.Of(t, e.Frame);
                if (fid < 0) return;
                Fire("onCommitted", new
                {
                    tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = ExtensionWar.ToPage(e.Url ?? ""), processId = -1, timeStamp = Now(),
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
                var d = new { tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = ExtensionWar.ToPage(e.Url ?? ""), processId = -1, timeStamp = Now(),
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
                Fire("onErrorOccurred", new { tabId = t, frameId = fid, parentFrameId = FrameIds.ParentOf(t, e.Frame), url = ExtensionWar.ToPage(e.FailedUrl ?? ""), processId = -1, timeStamp = Now(),
                                               error = "net::ERR_" + Regex.Replace(e.ErrorCode.ToString(), "(?<=[a-z0-9])([A-Z])", "_$1").ToUpperInvariant() }, false);
            }
            catch { }
        };
    }

    /// <summary>Une navigation va commencer dans un cadre de l'onglet (fil du moteur, voir PlumeRequestHandler).</summary>
    public static void BeforeNavigate(int tabId, IFrame frame, IRequest request)
    {
        if (Backgrounds.IsEmpty && !ExtensionHost.AnyAsleep) return;
        try
        {
            int fid = FrameIds.Of(tabId, frame);
            if (fid < 0) return;
            Fire("onBeforeNavigate", new { tabId, frameId = fid, parentFrameId = FrameIds.ParentOf(tabId, frame), url = ExtensionWar.ToPage(request.Url ?? ""), processId = -1, timeStamp = Now(),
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

    /// <summary>
    /// webNavigation.getFrame (un cadre par frameId et/ou documentId, ou null) / getAllFrames (liste) : cadres du moteur,
    /// numérotés par FrameIds, avec le documentId suivi par l'onglet (BrowserTab.Frames.cs).
    /// </summary>
    internal static object? Frames(BrowserTab? tab, int? frameId, string? documentId, bool all)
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
                if (id < 0 || (!all && frameId is int want && want != id)) continue;
                int parent = FrameIds.ParentOf(tab.ExtId, f);
                var doc = id == 0 ? tab.MainDocumentId : tab.DocumentIdOf(id);
                if (!all && documentId != null && doc != documentId) continue;
                list.Add(new
                {
                    frameId = id, parentFrameId = parent, url = ExtensionWar.ToPage(f.Url ?? ""), errorOccurred = false, processId = -1,
                    documentId = doc, parentDocumentId = parent < 0 ? null : parent == 0 ? tab.MainDocumentId : tab.DocumentIdOf(parent),
                    frameType = id == 0 ? "outermost_frame" : "sub_frame", documentLifecycle = "active",
                });
            }
        }
        return all ? list : list.FirstOrDefault();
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
}

/// <summary>
/// chrome.contextMenus : entrées des extensions dans le menu clic droit des pages (contextes, motifs d'adresses,
/// sous-menus, cases à cocher). Un clic part vers l'arrière-plan de l'extension (contextMenus.onClicked, avec l'onglet).
/// </summary>
public static class ExtensionMenus
{
    sealed class Item
    {
        public required string Ext, Key;
        public required JsonElement Id;
        public string Title = "", Type = "normal";
        public string? Parent;
        public string[] Contexts = { "page" };
        public Regex? Doc, Target;
        public bool Enabled = true, Visible = true, Checked;
    }

    static readonly List<Item> Items = new();

    static string KeyOf(JsonElement id) => id.ValueKind == JsonValueKind.String ? "s:" + id.GetString() : "n:" + id.GetRawText();

    static void Apply(Item it, JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in p.EnumerateObject())
            switch (prop.Name)
            {
                case "title": it.Title = prop.Value.GetString() ?? ""; break;
                case "type": it.Type = prop.Value.GetString() ?? "normal"; break;
                case "parentId": it.Parent = prop.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : KeyOf(prop.Value); break;
                case "contexts":
                    if (prop.Value.ValueKind == JsonValueKind.Array) it.Contexts = prop.Value.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                    break;
                case "documentUrlPatterns":
                    it.Doc = prop.Value.ValueKind == JsonValueKind.Array ? WebRequest.PatternsRegex(prop.Value.EnumerateArray().Select(x => x.GetString() ?? "")) : null;
                    break;
                case "targetUrlPatterns":
                    it.Target = prop.Value.ValueKind == JsonValueKind.Array ? WebRequest.PatternsRegex(prop.Value.EnumerateArray().Select(x => x.GetString() ?? "")) : null;
                    break;
                case "enabled": it.Enabled = prop.Value.ValueKind != JsonValueKind.False; break;
                case "visible": it.Visible = prop.Value.ValueKind != JsonValueKind.False; break;
                case "checked": it.Checked = prop.Value.ValueKind == JsonValueKind.True; break;
            }
    }

    /// <summary>Opérations « menus.* » (fil de l'interface).</summary>
    internal static void Handle(ChromeExtension ext, string op, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        lock (Items)
            switch (op)
            {
                case "menus.create":
                {
                    var p = Arg(0);
                    if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("id", out var id)) { err("Invalid menu item."); return; }
                    var key = KeyOf(id);
                    if (Items.Any(x => x.Ext == ext.Id && x.Key == key)) { err($"Cannot create item with duplicate id {id}"); return; }
                    var it = new Item { Ext = ext.Id, Key = key, Id = id.Clone() };
                    Apply(it, p);
                    Items.Add(it);
                    ok(null);
                    return;
                }
                case "menus.update":
                {
                    var key = KeyOf(Arg(0));
                    var it = Items.FirstOrDefault(x => x.Ext == ext.Id && x.Key == key);
                    if (it == null) { err($"Cannot find menu item with id {Arg(0)}"); return; }
                    Apply(it, Arg(1));
                    ok(null);
                    return;
                }
                case "menus.remove":
                {
                    var key = KeyOf(Arg(0));
                    // L'entrée et ses sous-entrées
                    var gone = new HashSet<string> { key };
                    for (bool more = true; more;)
                    {
                        more = false;
                        foreach (var x in Items.Where(x => x.Ext == ext.Id && x.Parent != null && gone.Contains(x.Parent) && !gone.Contains(x.Key))) { gone.Add(x.Key); more = true; }
                    }
                    Items.RemoveAll(x => x.Ext == ext.Id && gone.Contains(x.Key));
                    ok(null);
                    return;
                }
                case "menus.removeAll":
                    Items.RemoveAll(x => x.Ext == ext.Id);
                    ok(null);
                    return;
            }
        err("Opération inconnue.");
    }

    /// <summary>Extension désactivée ou retirée : ses entrées disparaissent.</summary>
    public static void Forget(string extId) { lock (Items) Items.RemoveAll(x => x.Ext == extId); }

    /// <summary>Ce qui est sous le clic droit.</summary>
    public sealed record Target(BrowserTab? Tab, string PageUrl, string FrameUrl, int FrameId, string Link, string Src, string Selection, bool Editable, bool Image);

    /// <summary>Ajoute au menu les entrées des extensions qui conviennent à ce clic (un sous-menu par extension s'il y en a plusieurs).</summary>
    public static void AddTo(ItemsControl menu, Target t)
    {
        List<Item> items;
        lock (Items) items = Items.Where(x => x.Visible && Fits(x, t)).ToList();
        if (items.Count == 0) return;
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
        foreach (var group in items.GroupBy(x => x.Ext))
        {
            var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == group.Key && e.Enabled);
            if (ext == null) continue;
            var roots = group.Where(x => x.Parent == null || !group.Any(p => p.Key == x.Parent)).ToList();
            ItemsControl host = menu;
            // Comme Chrome : plusieurs entrées de premier niveau → regroupées sous le nom de l'extension
            if (roots.Count(r => r.Type != "separator") > 1)
            {
                var sub = new MenuItem { Header = ext.Name };
                menu.Items.Add(sub);
                host = sub;
            }
            foreach (var r in roots) Build(host, r, group.ToList(), ext, t);
        }
    }

    static void Build(ItemsControl host, Item it, List<Item> all, ChromeExtension ext, Target t)
    {
        if (it.Type == "separator") { host.Items.Add(new Separator()); return; }
        var title = it.Title.Replace("%s", t.Selection.Length > 40 ? t.Selection[..40] + "…" : t.Selection);
        var mi = new MenuItem { Header = title.Replace("_", "__"), IsEnabled = it.Enabled };
        if (it.Type is "checkbox" or "radio") { mi.IsCheckable = true; mi.IsChecked = it.Checked; }
        var kids = all.Where(x => x.Parent == it.Key).ToList();
        if (kids.Count > 0) foreach (var k in kids) Build(mi, k, all, ext, t);
        else mi.Click += (_, _) => Clicked(ext, it, t);
        host.Items.Add(mi);
    }

    static bool Fits(Item it, Target t)
    {
        if (it.Doc != null && !it.Doc.IsMatch(t.PageUrl)) return false;
        bool any = false;
        foreach (var c in it.Contexts)
        {
            any |= c switch
            {
                "all" => true,
                "page" => t.Link == "" && !t.Image && t.Selection == "" && !t.Editable,
                "frame" => t.FrameId > 0,
                "link" => t.Link != "" && (it.Target == null || it.Target.IsMatch(t.Link)),
                "image" => t.Image && (it.Target == null || it.Target.IsMatch(t.Src)),
                "selection" => t.Selection != "",
                "editable" => t.Editable,
                _ => false,
            };
        }
        return any;
    }

    static void Clicked(ChromeExtension ext, Item it, Target t)
    {
        bool? checkedNow = null;
        if (it.Type == "checkbox") { it.Checked = !it.Checked; checkedNow = it.Checked; }
        else if (it.Type == "radio") { lock (Items) foreach (var x in Items.Where(x => x.Ext == it.Ext && x.Parent == it.Parent && x.Type == "radio")) x.Checked = x == it; checkedNow = true; }
        var info = new Dictionary<string, object?>
        {
            ["menuItemId"] = it.Id, ["pageUrl"] = t.PageUrl, ["frameId"] = t.FrameId, ["editable"] = t.Editable,
        };
        if (it.Parent != null) lock (Items) { var p = Items.FirstOrDefault(x => x.Ext == it.Ext && x.Key == it.Parent); if (p != null) info["parentMenuItemId"] = p.Id; }
        if (t.FrameId > 0) info["frameUrl"] = t.FrameUrl;
        if (t.Link != "") info["linkUrl"] = t.Link;
        if (t.Image) { info["mediaType"] = "image"; info["srcUrl"] = t.Src; }
        if (t.Selection != "") info["selectionText"] = t.Selection;
        if (checkedNow != null) { info["checked"] = checkedNow; info["wasChecked"] = !checkedNow; }
        ExtensionHost.FireToBackground(ext.Id, "contextMenus.onClicked", t.Tab, info);
    }
}

/// <summary>
/// web_accessible_resources : fichiers d'une extension qu'une page web peut charger, y compris dans une iframe
/// (sélecteur d'éléments de uBlock Origin : web_accessible_resources/epicker-ui.html). Ces cadres sont des pages de
/// l'extension : leur HTML reçoit son chrome.* au moment où il est servi (le cadre est dans un autre processus que la page).
/// </summary>
public static class ExtensionWar
{
    /// <summary>
    /// Adresse des fichiers d'extension dans les pages des sites : plume-ext://&lt;hôte&gt;/…, comme chrome-extension://&lt;id&gt;/…
    /// Ce schéma n'est pas soumis à la CSP des sites (déclaré ainsi au moteur, ici et dans Lanceur/Plume.cpp), comme celui de
    /// Chrome : sous https://plume.local/ext/, l'icône et la liste de Proton Pass étaient refusées par GitHub, Wikipédia…
    /// Seuls les fichiers web_accessible_resources y sont servis, et seulement aux sites de leurs « matches ». L'hôte est tiré
    /// au hasard à chaque lancement (comme use_dynamic_url) : un site ne peut pas l'essayer pour deviner les extensions. Partout ailleurs (pages de l'extension, droits,
    /// sender.url), l'adresse reste https://plume.local/ext/… : voir ToPage.
    /// </summary>
    public const string Scheme = "plume-ext";
    const string Prefix = Scheme + "://";
    static readonly ConcurrentDictionary<string, string> Hosts = new(); // identifiant de l'extension → hôte de ce lancement

    /// <summary>runtime.getURL('') d'un script de contenu.</summary>
    public static string SiteUrl(ChromeExtension ext) => Prefix + Hosts.GetOrAdd(ext.Id, _ =>
        "x" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()) + "/";

    /// <summary>Extension active dont une page servie sous plume-ext:// a cette origine, ou null.</summary>
    public static ChromeExtension? OwnerOfOrigin(string? origin)
    {
        if (!IsSite(origin)) return null;
        var host = origin![Prefix.Length..].TrimEnd('/');
        return ChromeExtensions.Installed.ToList().FirstOrDefault(e => e.Enabled && Hosts.TryGetValue(e.Id, out var h) && h.Equals(host, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsSite(string? url) => url != null && url.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>plume-ext://&lt;hôte&gt;/x → https://plume.local/ext/&lt;dossier&gt;/x ; toute autre adresse est rendue telle quelle.</summary>
    public static string ToPage(string url)
    {
        if (!IsSite(url)) return url;
        var rest = url[Prefix.Length..];
        int slash = rest.IndexOf('/');
        var ext = OwnerOfOrigin(Prefix + (slash < 0 ? rest : rest[..slash]));
        return ext == null ? url : ChromeExtensions.BaseUrl(ext) + (slash < 0 ? "" : rest[(slash + 1)..]);
    }

    /// <summary>
    /// Réponse à une adresse plume-ext://. À un site : les fichiers web_accessible_resources seulement. À une page de
    /// l'extension servie par ce schéma (initiator, donné par le moteur) : tous ses fichiers, comme Chrome.
    /// </summary>
    public static IResourceHandler Serve(IRequest request, string? initiator)
    {
        var url = request.Url ?? "";
        ResourceHandler? answer = null;
        if (Locate(url) is { } hit)
        {
            bool own = OwnerOfOrigin(initiator)?.Id == hit.Ext.Id;
            var root = Path.GetFullPath(hit.Ext.Folder) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, hit.Rel));
            if ((own || AccessibleTo(hit.Ext, hit.Rel, initiator, dynamicUrl: true)) && full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                answer = FrameHandler(request) ?? ExtensionHost.FileResponse(full);
            else if (ExtensionHost.TraceOn) ChromeExtensions.Log($"[{hit.Ext.Id}] {hit.Rel} refusé à {initiator} (hors de web_accessible_resources)");
        }
        answer ??= Missing();
        // Lisible par fetch et import() depuis un site, même s'il exige CORP (Chrome fait de même)
        answer.Headers["Access-Control-Allow-Origin"] = "*";
        answer.Headers["Cross-Origin-Resource-Policy"] = "cross-origin";
        return answer;
    }

    /// <summary>
    /// Un site ouvre une adresse plume-ext:// (window.open, lien) : seulement un fichier ouvert aux sites, jamais dans un onglet
    /// privé. Sans cela il ouvrait n'importe quelle page de l'extension, avec tous les droits de celle-ci.
    /// </summary>
    public static bool MayOpen(string url, bool isPrivate, string opener)
    {
        if (isPrivate || Locate(url) is not { } hit || !Uri.TryCreate(opener, UriKind.Absolute, out var from)) return false;
        return AccessibleTo(hit.Ext, hit.Rel, from.GetLeftPart(UriPartial.Authority), dynamicUrl: true); // « matches » du manifeste compris
    }

    static ResourceHandler Missing() => new("text/plain", new MemoryStream(), true) { StatusCode = 404, StatusText = "Not Found" };

    /// <summary>
    /// Un site demande lui-même https://plume.local/ext/… : « introuvable » si ce fichier ne lui est pas ouvert, comme pour une
    /// extension absente (sinon null : servi normalement). Pages de l'extension et navigations de l'onglet : pas concernées.
    /// </summary>
    public static IResourceHandler? Refuse(IRequest request, string? initiator)
    {
        var url = request.Url ?? "";
        if (request.ResourceType == ResourceType.MainFrame || string.IsNullOrEmpty(initiator) || IsSite(url) || !url.StartsWith(PageRoot, StringComparison.OrdinalIgnoreCase)) return null;
        if (initiator.TrimEnd('/').Equals("https://" + BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase)) return null;
        if (DeclarativeNetRequest.IsFileRedirect(request)) return null;
        return Locate(url) is { } hit && (OwnerOfOrigin(initiator)?.Id == hit.Ext.Id || AccessibleTo(hit.Ext, hit.Rel, initiator, dynamicUrl: false)) ? null : Missing();
    }
    static readonly string PageRoot = "https://" + BrowserTab.StartHost + "/ext/";

    /// <summary>Une entrée de web_accessible_resources : fichiers, sites (null : tous), adresse changeante exigée (use_dynamic_url).</summary>
    sealed record Entry(Regex Files, List<string>? Sites, bool Dynamic);
    static readonly ConcurrentDictionary<string, (string Manifest, List<Entry> Entries)> EntryCache = new();

    static Regex Globs(IEnumerable<string> globs) => new("^(?:" + string.Join("|", globs.Select(g => string.Join(".*", g.TrimStart('/').Split('*').Select(Regex.Escape)))) + ")$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static List<Entry> Entries(ChromeExtension ext)
    {
        if (EntryCache.TryGetValue(ext.Id, out var c) && ReferenceEquals(c.Manifest, ext.ManifestJson)) return c.Entries;
        var list = new List<Entry>();
        try
        {
            static List<string> Texts(JsonElement x, string key) => x.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList() : new();
            using var doc = JsonDocument.Parse(ext.ManifestJson);
            if (doc.RootElement.TryGetProperty("web_accessible_resources", out var war) && war.ValueKind == JsonValueKind.Array)
                foreach (var x in war.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String) list.Add(new(Globs(new[] { x.GetString()! }), null, false)); // MV2
                    else if (x.ValueKind == JsonValueKind.Object && Texts(x, "resources") is { Count: > 0 } files)
                        list.Add(new(Globs(files), Texts(x, "matches"), x.TryGetProperty("use_dynamic_url", out var d) && d.ValueKind == JsonValueKind.True));
                }
        }
        catch { }
        EntryCache[ext.Id] = (ext.ManifestJson, list);
        return list;
    }

    /// <summary>Ce site (origine donnée par le moteur) a-t-il droit à ce fichier, d'après le manifeste ? Comme Chrome.</summary>
    internal static bool AccessibleTo(ChromeExtension ext, string rel, string? initiator, bool dynamicUrl)
    {
        var origin = (initiator ?? "").TrimEnd('/') + "/";
        return Entries(ext).Any(e => (dynamicUrl || !e.Dynamic) && e.Files.IsMatch(rel) &&
            (e.Sites == null || e.Sites.Any(s => s == "<all_urls>" || ChromeExtensions.PatternRegex(s) is { } r && Regex.IsMatch(origin, r, RegexOptions.IgnoreCase))));
    }

    static readonly ConcurrentDictionary<string, (string Manifest, Regex? Re)> Cache = new();

    /// <summary>Extension et chemin relatif d'une adresse https://plume.local/ext/&lt;dossier&gt;/…, ou null.</summary>
    static (ChromeExtension Ext, string Rel)? Locate(string url)
    {
        if (!Uri.TryCreate(ToPage(url), UriKind.Absolute, out var u) || !u.Host.Equals(BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase) ||
            !u.AbsolutePath.StartsWith("/ext/", StringComparison.Ordinal)) return null;
        var rest = u.AbsolutePath["/ext/".Length..];
        int slash = rest.IndexOf('/');
        if (slash <= 0) return null;
        var folder = Uri.UnescapeDataString(rest[..slash]);
        var ext = ChromeExtensions.Installed.ToList().FirstOrDefault(e => e.Enabled && Path.GetFileName(e.Folder).Equals(folder, StringComparison.OrdinalIgnoreCase));
        return ext == null ? null : (ext, Uri.UnescapeDataString(rest[(slash + 1)..]));
    }

    /// <summary>Motifs de web_accessible_resources (MV2 : liste ; MV3 : objets { resources, matches }) → expression régulière du chemin.</summary>
    static Regex? Patterns(ChromeExtension ext)
    {
        if (Cache.TryGetValue(ext.Id, out var c) && ReferenceEquals(c.Manifest, ext.ManifestJson)) return c.Re;
        var globs = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(ext.ManifestJson);
            if (doc.RootElement.TryGetProperty("web_accessible_resources", out var war) && war.ValueKind == JsonValueKind.Array)
                foreach (var x in war.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String) globs.Add(x.GetString()!);
                    else if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("resources", out var rs) && rs.ValueKind == JsonValueKind.Array)
                        globs.AddRange(rs.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!));
                }
        }
        catch { }
        Regex? re = globs.Count == 0 ? null : new Regex("^(?:" + string.Join("|", globs.Select(g => string.Join(".*", g.TrimStart('/').Split('*').Select(Regex.Escape)))) + ")$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Cache[ext.Id] = (ext.ManifestJson, re);
        return re;
    }

    /// <summary>L'adresse est un fichier web_accessible_resources d'une extension active.</summary>
    public static bool IsWebAccessible(string url, out ChromeExtension? ext)
    {
        ext = null;
        try
        {
            if (Locate(url) is not { } hit) return false;
            if (Patterns(hit.Ext) is not { } re || !re.IsMatch(hit.Rel)) return false;
            ext = hit.Ext;
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Page HTML web_accessible_resources ouverte dans une iframe d'un onglet : servie avec le chrome.* de l'extension en tête.
    /// </summary>
    public static ResourceHandler? FrameHandler(IRequest request)
    {
        if (request.ResourceType != ResourceType.SubFrame) return null;
        var url = request.Url ?? "";
        if (!IsWebAccessible(url, out var ext) || ext == null || Locate(url) is not { } hit) return null;
        if (!hit.Rel.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !hit.Rel.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetFullPath(ext.Folder);
        var full = Path.GetFullPath(Path.Combine(root, hit.Rel));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
        var html = File.ReadAllText(full).TrimStart('\uFEFF');
        var api = Regex.Replace(ExtensionHost.ApiScript(ext, "page", IsSite(url) ? SiteUrl(ext) : null), "</(script)", "<\\/$1", RegexOptions.IgnoreCase);
        var inject = "<meta charset=\"utf-8\"><script>" + api + "</script>";
        var doctype = Regex.Match(html, @"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase);
        var page = doctype.Success ? html[..doctype.Length] + inject + html[doctype.Length..] : inject + html;
        return ResourceHandler.FromStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page)), "text/html", true);
    }
}
