using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Suite de l'API des extensions côté Plume (voir ExtensionApi.More) : alarmes persistantes, menus contextuels,
/// cookies, téléchargements, identity, action par onglet, raccourcis clavier, onglets et fenêtres complets,
/// scripting par cadre, userScripts, webNavigation, webRequest (observation), contextes, panneau latéral.
/// </summary>
public static partial class ExtensionHost
{
    static string DataDir => Path.Combine(Settings.Folder, "extdata");
    static JsonElement Elem(object? o) => JsonSerializer.SerializeToElement(o);
    static string? Str(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool? Bool(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.ValueKind == JsonValueKind.True : null;
    static double? Num(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static int? Int(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i) ? i : null;

    /// <summary>Opérations de la suite de l'API. Renvoie false si l'opération est inconnue.</summary>
    static bool HandleMore(Endpoint me, ChromeExtension ext, BrowserTab? tab, ChromiumWebBrowser source, string op, JsonElement[] args, Action<object?> ok, Action<string> err)
    {
        JsonElement Arg(int i) => i < args.Length ? args[i] : default;
        var extId = ext.Id;
        switch (op)
        {
            // ── runtime ──
            case "runtime.contexts": ok(Contexts(ext, Arg(0))); return true;
            case "fontSettings.list":
                ok(System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Select(n => new { fontId = n, displayName = n }).ToArray());
                return true;
            case "runtime.uninstallUrl": SetUninstallUrl(extId, Arg(0).GetString() ?? ""); ok(null); return true;

            // ── alarmes ──
            case "alarms.create": ok(null); AlarmCreate(extId, Arg(0).GetString() ?? "", Arg(1)); return true;
            case "alarms.get": ok(AlarmsOf(extId).FirstOrDefault(a => a.Name == (Arg(0).GetString() ?? ""))?.Info()); return true;
            case "alarms.getAll": ok(AlarmsOf(extId).Select(a => a.Info()).ToArray()); return true;
            case "alarms.clear": ok(AlarmClear(extId, Arg(0).GetString() ?? "")); return true;
            case "alarms.clearAll": ok(AlarmClear(extId, null)); return true;

            // ── cookies ──
            case "cookies.get": _ = CookieGetAsync(Arg(0), ok, err); return true;
            case "cookies.getAll": _ = CookieGetAllAsync(Arg(0), ok, err); return true;
            case "cookies.set": _ = CookieSetAsync(Arg(0), ok, err); return true;
            case "cookies.remove": _ = CookieRemoveAsync(Arg(0), ok, err); return true;
            case "cookies.stores": ok(new object[] { new { id = "0", tabIds = _main?.ExtTabs().Where(t => !t.IsPrivate).Select(t => t.ExtId).ToArray() ?? Array.Empty<int>() } }); return true;

            // ── téléchargements ──
            case "downloads.start": _ = DownloadStartAsync(ext, source, Arg(0), ok, err); return true;
            case "downloads.search": ok(DownloadSearch(Arg(0))); return true;
            case "downloads.erase": ok(DownloadErase(Arg(0))); return true;
            case "downloads.ctl": DownloadCtl(Arg(0).GetString() ?? "", Arg(1), ok, err); return true;

            // ── identity ──
            case "identity.auth": IdentityAuth(ext, Arg(0), ok, err); return true;

            // ── action par onglet ──
            case "action.set2": ActionSet(extId, Arg(0).GetString() ?? "", Arg(1), Int(Arg(2))); ok(null); return true;
            case "action.get2": ok(ActionGet(ext, Arg(0).GetString() ?? "", Int(Arg(1)))); return true;

            // ── raccourcis ──
            case "commands.all": ok(CommandsOf(ext).Select(c => (object)new { name = c.Name, description = c.Description, shortcut = c.Shortcut }).ToArray()); return true;

            // ── onglets ──
            case "tabs.query2": ok(QueryTabs2(Arg(0), tab)); return true;
            case "tabs.create2": _ = CreateTab2Async(ext, Arg(0), ok); return true;
            case "tabs.update2": ok(UpdateTab2(ext, Int(Arg(0)), Arg(1), tab)); return true;
            case "tabs.move": ok(MoveTabs(Arg(0), Arg(1))); return true;
            case "tabs.duplicate": _ = DuplicateAsync(Int(Arg(0)), ok, err); return true;
            case "tabs.discard": ok(DiscardTab(Int(Arg(0)))); return true;
            case "tabs.nav":
            {
                var t = TabOrActive(Int(Arg(0)), tab);
                if (Arg(1).GetString() == "back") t?.GoBack(); else t?.GoForward();
                ok(null);
                return true;
            }
            case "tabs.capture": _ = CaptureVisibleAsync(Arg(0), ok, err); return true;
            case "tabs.zoom":
            {
                var t = TabOrActive(Int(Arg(0)), tab);
                if (t == null) { err("No tab with id."); return true; }
                if (Arg(1).ValueKind == JsonValueKind.Number) { var z = Arg(1).GetDouble(); t.ZoomFactor = z <= 0 ? 1 : Math.Clamp(z, 0.25, 5); ok(null); }
                else ok(t.ZoomFactor);
                return true;
            }
            case "tabs.group": ok(-1); return true;
            case "tabs.highlight":
            {
                var idx = Arg(0).ValueKind == JsonValueKind.Object && Arg(0).TryGetProperty("tabs", out var ti) ? (ti.ValueKind == JsonValueKind.Array ? ti.EnumerateArray().Select(x => Int(x) ?? -1).ToArray() : new[] { Int(ti) ?? -1 }) : Array.Empty<int>();
                var all = _main?.ExtTabs().ToList() ?? new();
                if (idx.Length > 0 && idx[0] >= 0 && idx[0] < all.Count) _main?.ExtSelect(all[idx[0]]);
                ok(WindowInfo(true, null));
                return true;
            }

            // ── fenêtres ──
            case "windows.get":
            {
                var id = Int(Arg(0));
                var populate = Bool(Arg(1), "populate") == true;
                if (id is int wid && wid >= PseudoWindowBase)
                {
                    var t = _main?.ExtFindTab(wid - PseudoWindowBase);
                    if (t == null) { err($"No window with id: {wid}."); return true; }
                    ok(WindowInfo(populate, t));
                }
                else ok(WindowInfo(populate, null));
                return true;
            }
            case "windows.getAll": ok(new[] { WindowInfo(Bool(Arg(0), "populate") == true, null) }); return true;
            case "windows.create": _ = WindowCreateAsync(ext, Arg(0), ok); return true;
            case "windows.update":
            {
                var id = Int(Arg(0)) ?? 1;
                if (id >= PseudoWindowBase && _main?.ExtFindTab(id - PseudoWindowBase) is { } t && Bool(Arg(1), "focused") == true) _main.ExtSelect(t);
                if (id < PseudoWindowBase && _main != null)
                {
                    var state = Str(Arg(1), "state");
                    if (state == "minimized") _main.WindowState = WindowState.Minimized;
                    else if (state == "maximized") _main.WindowState = WindowState.Maximized;
                    else if (state == "normal") _main.WindowState = WindowState.Normal;
                    if (Bool(Arg(1), "focused") == true) _main.Activate();
                }
                ok(id >= PseudoWindowBase && _main?.ExtFindTab(id - PseudoWindowBase) is { } t2 ? WindowInfo(false, t2) : WindowInfo(false, null));
                return true;
            }
            case "windows.remove":
            {
                // La fenêtre de Plume n'est jamais fermée par une extension ; une « fenêtre » d'extension = son onglet
                var id = Int(Arg(0)) ?? 1;
                if (id >= PseudoWindowBase && _main?.ExtFindTab(id - PseudoWindowBase) is { } t) _main.ExtClose(t);
                ok(null);
                return true;
            }

            // ── scripting par cadre ──
            case "scripting.exec2": _ = Execute2Async(ext, Arg(0), Arg(1), Arg(2), Arg(3), Arg(4).GetString() == "MAIN", Arg(6).ValueKind == JsonValueKind.String ? Arg(6).GetString() : null, ok, err, tab); return true;

            // ── userScripts ──
            case "userScripts.register": { var e = ChromeExtensions.RegisterUserScripts(extId, Arg(0), false); if (e != null) err(e); else ok(null); return true; }
            case "userScripts.update": { var e = ChromeExtensions.RegisterUserScripts(extId, Arg(0), true); if (e != null) err(e); else ok(null); return true; }
            case "userScripts.unregister": ChromeExtensions.UnregisterUserScripts(extId, Arg(0)); ok(null); return true;
            case "userScripts.get": ok(ChromeExtensions.RegisteredUserScripts(extId, Arg(0))); return true;

            // ── panneau latéral ──
            case "sidePanel.set2":
            {
                var path = Arg(0).ValueKind == JsonValueKind.String ? Arg(0).GetString() ?? "" : null;
                var enabled = Arg(2).ValueKind is JsonValueKind.True or JsonValueKind.False ? Arg(2).ValueKind == JsonValueKind.True : (bool?)null;
                if (Int(Arg(1)) is int tid)
                {
                    if (path != null) SetTabAction(extId, tid, "sidepanel", path);
                    if (enabled == false) SetTabAction(extId, tid, "sidepanel", "");
                }
                else
                {
                    if (!ActionState.TryGetValue(extId, out var sps)) ActionState[extId] = sps = new();
                    if (path != null) sps["sidepanel"] = path;
                    if (enabled == false) sps["sidepanel"] = "";
                    else if (enabled == true && path == null && sps.GetValueOrDefault("sidepanel") == "") sps.Remove("sidepanel");
                }
                ok(null);
                return true;
            }
            case "sidePanel.get":
            {
                ActionState.TryGetValue(extId, out var st);
                var path = (Int(Arg(0)) is int tid ? TabAction(extId, tid, "sidepanel") : null) ?? st?.GetValueOrDefault("sidepanel") ?? ext.SidePanel ?? "";
                ok(new { path, enabled = path != "" });
                return true;
            }
            case "sidePanel.behavior": if (Arg(0).ValueKind == JsonValueKind.True) PanelOnClick.Add(extId); else PanelOnClick.Remove(extId); ok(null); return true;
            case "sidePanel.getBehavior": ok(new { openPanelOnActionClick = PanelOnClick.Contains(extId) }); return true;
            case "sidePanel.close": ok(null); if (_popup != null && PageOwners.TryGetValue((_popup.Child as Border)?.Child as ChromiumWebBrowser ?? source, out var o) && o == extId) _popup.IsOpen = false; return true;
        }
        return false;
    }

    // ───────── Démarrage : onInstalled (installation / mise à jour) ou onStartup ─────────

    static void FireStartupEvents(ChromeExtension ext, ChromiumWebBrowser b)
    {
        var id = ext.Id;
        var first = !App.Settings.ExtensionsStarted.Contains(id);
        if (first) { App.Settings.ExtensionsStarted.Add(id); App.Settings.Save(); }
        var versions = LoadJsonObject(Path.Combine(DataDir, "_versions.json"));
        var previous = versions[id]?.GetValue<string>();
        bool updated = !first && previous != null && previous != ext.Version;
        // Extension déjà là avant le suivi des versions : une fois « chrome_update » (comme après une mise à jour du
        // navigateur), pour qu'elle recrée ce qu'elle ne fait qu'à l'installation (menus contextuels…)
        bool migrated = !first && previous == null;
        if (previous != ext.Version)
        {
            versions[id] = ext.Version;
            SaveJsonObject(Path.Combine(DataDir, "_versions.json"), versions);
        }
        // Rechargée par runtime.reload : Chrome annonce une mise à jour (même version)
        if (Reloaded.Remove(id) && !first && !updated) { Fire(id, "runtime.onInstalled", new object[] { new { reason = "update", previousVersion = ext.Version } }, b); EnsureAlarmTimer(); return; }
        if (first) Fire(id, "runtime.onInstalled", new object[] { new { reason = "install" } }, b);
        else if (updated) Fire(id, "runtime.onInstalled", new object[] { new { reason = "update", previousVersion = previous } }, b);
        else if (migrated) { Fire(id, "runtime.onInstalled", new object[] { new { reason = "chrome_update", previousVersion = ext.Version } }, b); Fire(id, "runtime.onStartup", Array.Empty<object>(), b); }
        else Fire(id, "runtime.onStartup", Array.Empty<object>(), b);
        EnsureAlarmTimer();
    }

    static JsonObject LoadJsonObject(string file)
    {
        try { if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o) return o; } catch { }
        return new JsonObject();
    }

    static void SaveJsonObject(string file, JsonNode node)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, node.ToJsonString()); } catch { }
    }

    // ───────── runtime.getContexts, setUninstallURL ─────────

    static object[] Contexts(ChromeExtension ext, JsonElement filter)
    {
        var list = new List<Dictionary<string, object?>>();
        void Add(string type, string url, int tabId = -1, bool incognito = false)
            => list.Add(new() { ["contextType"] = type, ["contextId"] = type + ":" + tabId + ":" + url, ["tabId"] = tabId, ["windowId"] = tabId >= 0 ? 1 : -1,
                ["documentId"] = type + url.GetHashCode().ToString("x"), ["frameId"] = tabId >= 0 ? 0 : -1, ["documentUrl"] = url, ["documentOrigin"] = $"https://{BrowserTab.StartHost}", ["incognito"] = incognito });
        if (Backgrounds.TryGetValue(ext.Id, out var bg)) Add("BACKGROUND", ext.Background?.ServiceWorker is { } sw ? BaseUrl(ext) + sw.TrimStart('/') : bg.Address ?? BaseUrl(ext));
        if (Offscreens.TryGetValue(ext.Id, out var off)) Add("OFFSCREEN_DOCUMENT", off.Address ?? BaseUrl(ext));
        foreach (var (view, owner) in PageOwners)
            if (owner == ext.Id && !Offscreens.ContainsValue(view)) Add(_popupIsPanel ? "SIDE_PANEL" : "POPUP", view.Address ?? BaseUrl(ext));
        if (_main != null)
            foreach (var t in _main.ExtTabs().Where(t => t.Url.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase)))
                Add("TAB", t.Url, t.ExtId, t.IsPrivate);
        IEnumerable<Dictionary<string, object?>> res = list;
        if (filter.ValueKind == JsonValueKind.Object)
        {
            HashSet<string>? Set(string k) => filter.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.ToString()).ToHashSet() : null;
            if (Set("contextTypes") is { } types) res = res.Where(c => types.Contains((string)c["contextType"]!));
            if (Set("tabIds") is { } tabs) res = res.Where(c => tabs.Contains(c["tabId"]!.ToString()!));
            if (Set("documentUrls") is { } urls) res = res.Where(c => urls.Contains((string)c["documentUrl"]!));
            if (Set("contextIds") is { } ids) res = res.Where(c => ids.Contains((string)c["contextId"]!));
            if (filter.TryGetProperty("incognito", out var inc) && inc.ValueKind is JsonValueKind.True or JsonValueKind.False) res = res.Where(c => (bool)c["incognito"]! == (inc.ValueKind == JsonValueKind.True));
        }
        return res.Cast<object>().ToArray();
    }

    static void SetUninstallUrl(string extId, string url)
    {
        var file = Path.Combine(DataDir, "_uninstall.json");
        var o = LoadJsonObject(file);
        if (url == "" ) o.Remove(extId); else if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") o[extId] = url;
        SaveJsonObject(file, o);
    }

    /// <summary>Extension retirée : la page demandée par runtime.setUninstallURL s'ouvre (comme Chrome), ses données Plume partent.</summary>
    public static void OnUninstalled(string extId)
    {
        try
        {
            var file = Path.Combine(DataDir, "_uninstall.json");
            var o = LoadJsonObject(file);
            if (o[extId]?.GetValue<string>() is { Length: > 0 } url) { o.Remove(extId); SaveJsonObject(file, o); Engine.OnUi(() => _ = _main?.ExtCreateTab(url, true)); }
            lock (AlarmLock) { Alarms.Remove(extId); SaveAlarms(extId); }
            Storage.Forget(extId);
            // Comme Chrome : les données de l'extension (session Proton comprise) partent avec elle
            foreach (var f in Directory.EnumerateFiles(DataDir, extId + ".*")) { try { File.Delete(f); } catch { } }
            ExtensionMenus.Forget(extId);
        }
        catch { }
    }

    // ───────── Alarmes (chrome.alarms) : tenues par Plume, gardées sur le disque ─────────

    sealed class Alarm
    {
        public string Name = "";
        public double When;      // ms depuis 1970
        public double? Period;   // minutes
        public object Info() => Period is double p ? new { name = Name, scheduledTime = When, periodInMinutes = p } : new { name = Name, scheduledTime = When };
    }

    static readonly Dictionary<string, List<Alarm>> Alarms = new();
    static readonly object AlarmLock = new();
    static System.Windows.Threading.DispatcherTimer? _alarmTimer;
    static string AlarmFile(string extId) => Path.Combine(DataDir, extId + ".alarms.json");
    static double NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static List<Alarm> AlarmsOf(string extId)
    {
        lock (AlarmLock)
        {
            if (Alarms.TryGetValue(extId, out var l)) return l;
            l = new List<Alarm>();
            try
            {
                if (File.Exists(AlarmFile(extId)) && JsonNode.Parse(File.ReadAllText(AlarmFile(extId))) is JsonArray arr)
                    foreach (var n in arr)
                        if (n is JsonObject o && o["name"] != null)
                            l.Add(new Alarm { Name = o["name"]!.GetValue<string>(), When = o["when"] is JsonValue wv ? wv.GetValue<double>() : NowMs, Period = o["period"] is JsonValue pv ? pv.GetValue<double>() : null });
            }
            catch { }
            Alarms[extId] = l;
            return l;
        }
    }

    static void SaveAlarms(string extId)
    {
        var arr = new JsonArray();
        lock (AlarmLock)
            foreach (var a in Alarms.GetValueOrDefault(extId) ?? new())
                arr.Add(new JsonObject { ["name"] = a.Name, ["when"] = a.When, ["period"] = a.Period });
        SaveJsonObject(AlarmFile(extId), arr);
    }

    static void AlarmCreate(string extId, string name, JsonElement info)
    {
        double? when = Num(info, "when"), delay = Num(info, "delayInMinutes"), period = Num(info, "periodInMinutes");
        // Comme Chrome : au moins 30 secondes entre deux réveils
        if (period is double p0) period = Math.Max(0.5, p0);
        if (delay is double d0) delay = Math.Max(0.5, d0);
        double at = when ?? NowMs + ((delay ?? period ?? 0.5) * 60000);
        lock (AlarmLock)
        {
            var l = AlarmsOf(extId);
            l.RemoveAll(a => a.Name == name);
            l.Add(new Alarm { Name = name, When = at, Period = period });
        }
        SaveAlarms(extId);
        EnsureAlarmTimer();
    }

    static bool AlarmClear(string extId, string? name)
    {
        bool any;
        lock (AlarmLock) any = AlarmsOf(extId).RemoveAll(a => name == null || a.Name == name) > 0;
        if (any) SaveAlarms(extId);
        return any;
    }

    static void EnsureAlarmTimer()
    {
        if (_alarmTimer != null) return;
        _alarmTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background, (_, _) => AlarmTick(), Application.Current.Dispatcher);
        _alarmTimer.Start();
    }

    static void AlarmTick()
    {
        var now = NowMs;
        foreach (var ext in ChromeExtensions.Installed.Where(e => e.Enabled))
        {
            // L'alarme attend que l'arrière-plan soit là (comme Chrome, qui réveille le service worker)
            if (!Backgrounds.TryGetValue(ext.Id, out var bg))
            {
                bool any;
                lock (AlarmLock) any = AlarmsOf(ext.Id).Any(a => a.When <= now);
                if (any) BackgroundFor(ext.Id, "alarms.onAlarm");
                continue;
            }
            if (!bg.IsBrowserInitialized || Waking.ContainsKey(bg)) continue;
            List<object> due = new();
            bool changed = false;
            lock (AlarmLock)
            {
                var l = AlarmsOf(ext.Id);
                foreach (var a in l.ToList())
                {
                    if (a.When > now) continue;
                    due.Add(a.Info());
                    changed = true;
                    if (a.Period is double p) { var step = p * 60000; a.When += step; if (a.When <= now) a.When = now + step; }
                    else l.Remove(a);
                }
            }
            if (!changed) continue;
            SaveAlarms(ext.Id);
            foreach (var info in due) Fire(ext.Id, "alarms.onAlarm", new[] { info }, bg);
        }
    }

    // ───────── Cookies (gestionnaire du moteur) ─────────

    static object CookieInfo(CefSharp.Cookie c) => new
    {
        name = c.Name, value = c.Value, domain = c.Domain, hostOnly = !(c.Domain ?? "").StartsWith('.'), path = c.Path, secure = c.Secure, httpOnly = c.HttpOnly,
        sameSite = c.SameSite switch { CefSharp.Enums.CookieSameSite.NoRestriction => "no_restriction", CefSharp.Enums.CookieSameSite.LaxMode => "lax", CefSharp.Enums.CookieSameSite.StrictMode => "strict", _ => "unspecified" },
        session = c.Expires == null, expirationDate = c.Expires is DateTime d ? (double?)(new DateTimeOffset(d.ToUniversalTime()).ToUnixTimeMilliseconds() / 1000.0) : null,
        storeId = "0",
    };

    static bool DomainMatches(string? cookieDomain, string domain)
    {
        var cd = (cookieDomain ?? "").TrimStart('.').ToLowerInvariant();
        var d = domain.TrimStart('.').ToLowerInvariant();
        return cd == d || cd.EndsWith("." + d);
    }

    static async Task<List<CefSharp.Cookie>> CookiesFor(JsonElement d)
    {
        var mgr = Cef.GetGlobalCookieManager();
        if (mgr == null) return new();
        var url = Str(d, "url");
        var list = url != null ? await mgr.VisitUrlCookiesAsync(url, true) : await mgr.VisitAllCookiesAsync();
        IEnumerable<CefSharp.Cookie> r = list;
        if (Str(d, "name") is { } n) r = r.Where(c => c.Name == n);
        if (Str(d, "domain") is { } dom) r = r.Where(c => DomainMatches(c.Domain, dom));
        if (Str(d, "path") is { } p) r = r.Where(c => c.Path == p);
        if (Bool(d, "secure") is bool s) r = r.Where(c => c.Secure == s);
        if (Bool(d, "session") is bool se) r = r.Where(c => (c.Expires == null) == se);
        return r.ToList();
    }

    static async Task CookieGetAsync(JsonElement d, Action<object?> ok, Action<string> err)
    {
        try
        {
            if (Str(d, "url") == null || Str(d, "name") == null) { err("Invalid url or name."); return; }
            var c = (await CookiesFor(d)).OrderByDescending(x => x.Path.Length).FirstOrDefault();
            if (TraceOn) ChromeExtensions.Log($"cookies.get {Str(d, "name")} @ {Str(d, "url")} : {(c != null ? "trouvé (" + c.Domain + ")" : "absent")}");
            ok(c != null ? CookieInfo(c) : null);
        }
        catch (Exception ex) { err(ex.Message); }
    }

    static async Task CookieGetAllAsync(JsonElement d, Action<object?> ok, Action<string> err)
    {
        try { ok((await CookiesFor(d)).Select(CookieInfo).ToArray()); }
        catch (Exception ex) { err(ex.Message); }
    }

    static void CookieChanged(object cookie, bool removed, string cause)
    {
        Engine.OnUi(() =>
        {
            foreach (var ext in ChromeExtensions.Installed.Where(e => e.Enabled))
                foreach (var ep in ExtensionPages(ext.Id, "cookies.onChanged"))
                    ep.Send(new { k = "event", ext = ext.Id, name = "cookies.onChanged", args = new object[] { new { removed, cookie, cause } } });
        });
    }

    static async Task CookieSetAsync(JsonElement d, Action<object?> ok, Action<string> err)
    {
        try
        {
            var url = Str(d, "url");
            if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) { err("Invalid url."); return; }
            var mgr = Cef.GetGlobalCookieManager();
            if (mgr == null) { err("Cookie store unavailable."); return; }
            var c = new CefSharp.Cookie
            {
                Name = Str(d, "name") ?? "", Value = Str(d, "value") ?? "", Domain = Str(d, "domain") ?? "", Path = Str(d, "path") ?? "/",
                Secure = Bool(d, "secure") ?? false, HttpOnly = Bool(d, "httpOnly") ?? false,
                SameSite = Str(d, "sameSite") switch { "no_restriction" => CefSharp.Enums.CookieSameSite.NoRestriction, "lax" => CefSharp.Enums.CookieSameSite.LaxMode, "strict" => CefSharp.Enums.CookieSameSite.StrictMode, _ => CefSharp.Enums.CookieSameSite.Unspecified },
            };
            if (Num(d, "expirationDate") is double exp) c.Expires = DateTimeOffset.FromUnixTimeMilliseconds((long)(exp * 1000)).UtcDateTime;
            var set = await mgr.SetCookieAsync(url, c);
            if (TraceOn) ChromeExtensions.Log($"cookies.set {c.Name} @ {url} (domaine « {c.Domain} ») : {(set ? "ok" : "refusé")}");
            if (!set) { err("Failed to parse or set cookie named \"" + c.Name + "\"."); return; }
            var check = new JsonObject { ["url"] = url, ["name"] = c.Name };
            var stored = (await CookiesFor(JsonSerializer.Deserialize<JsonElement>(check.ToJsonString()))).FirstOrDefault();
            var info = stored != null ? CookieInfo(stored) : CookieInfo(c);
            ok(info);
            CookieChanged(info, false, "explicit");
        }
        catch (Exception ex) { err(ex.Message); }
    }

    static async Task CookieRemoveAsync(JsonElement d, Action<object?> ok, Action<string> err)
    {
        try
        {
            var url = Str(d, "url"); var name = Str(d, "name");
            if (url == null || name == null) { err("Invalid url or name."); return; }
            var mgr = Cef.GetGlobalCookieManager();
            if (mgr == null) { err("Cookie store unavailable."); return; }
            var before = (await CookiesFor(d)).ToList();
            await mgr.DeleteCookiesAsync(url, name);
            ok(new { url, name, storeId = "0" });
            foreach (var c in before) CookieChanged(CookieInfo(c), true, "explicit");
        }
        catch (Exception ex) { err(ex.Message); }
    }

    // ───────── Téléchargements (gestionnaire de Plume) ─────────

    static readonly ConcurrentDictionary<string, string> DownloadNames = new();
    static readonly Dictionary<int, (string State, long Received, bool Paused)> DownloadSeen = new();
    static bool _downloadsHooked;

    /// <summary>Nom de fichier demandé par une extension pour ce téléchargement (downloads.download({ filename })).</summary>
    public static string? DownloadName(string url) => DownloadNames.TryRemove(url, out var n) ? n : null;

    static string DlState(DownloadItem i) => i.Status switch { DownloadStatus.Done => "complete", DownloadStatus.Failed or DownloadStatus.Cancelled => "interrupted", _ => "in_progress" };

    static object DlInfo(DownloadItem i) => new
    {
        id = i.EngineId, url = i.Source, finalUrl = i.Source, referrer = "", filename = i.Path, incognito = false, danger = "safe", mime = "",
        startTime = i.Started.ToUniversalTime().ToString("o"), endTime = i.Status == DownloadStatus.Done ? DateTime.UtcNow.ToString("o") : null,
        state = DlState(i), paused = i.Status == DownloadStatus.Paused, canResume = i.Status == DownloadStatus.Paused,
        error = i.Status == DownloadStatus.Cancelled ? "USER_CANCELED" : i.Status == DownloadStatus.Failed ? "NETWORK_FAILED" : null,
        bytesReceived = i.Received, totalBytes = i.Total > 0 ? i.Total : -1, fileSize = i.Total > 0 ? i.Total : -1,
        exists = i.Status != DownloadStatus.Done || File.Exists(i.Path), byExtensionId = (string?)null,
    };

    static void BroadcastDownload(string name, object arg)
    {
        foreach (var ext in ChromeExtensions.Installed.Where(e => e.Enabled))
            foreach (var ep in ExtensionPages(ext.Id, name))
                ep.Send(new { k = "event", ext = ext.Id, name, args = new[] { arg } });
    }

    static void HookDownloads()
    {
        if (_downloadsHooked || _main?.ExtDownloads is not { } mgr) return;
        _downloadsHooked = true;
        foreach (var i in mgr.Items) DownloadSeen[i.EngineId] = (DlState(i), i.Received, i.Status == DownloadStatus.Paused);
        mgr.Started += i => { DownloadSeen[i.EngineId] = (DlState(i), i.Received, false); BroadcastDownload("downloads.onCreated", DlInfo(i)); };
        mgr.Changed += () =>
        {
            foreach (var i in mgr.Items.ToList())
            {
                var now = (State: DlState(i), Received: i.Received, Paused: i.Status == DownloadStatus.Paused);
                if (!DownloadSeen.TryGetValue(i.EngineId, out var was)) { DownloadSeen[i.EngineId] = now; continue; }
                if (was == now) continue;
                DownloadSeen[i.EngineId] = now;
                var delta = new Dictionary<string, object> { ["id"] = i.EngineId };
                if (was.State != now.State) delta["state"] = new { previous = was.State, current = now.State };
                if (was.Paused != now.Paused) delta["paused"] = new { previous = was.Paused, current = now.Paused };
                if (was.Received != now.Received && now.State != "in_progress") delta["bytesReceived"] = new { previous = was.Received, current = now.Received };
                if (now.State == "complete" && was.State != "complete") delta["endTime"] = new { current = DateTime.UtcNow.ToString("o") };
                if (now.State == "interrupted" && was.State != "interrupted") delta["error"] = new { current = i.Status == DownloadStatus.Cancelled ? "USER_CANCELED" : "NETWORK_FAILED" };
                if (delta.Count > 1) BroadcastDownload("downloads.onChanged", delta);
            }
        };
    }

    static async Task DownloadStartAsync(ChromeExtension ext, ChromiumWebBrowser source, JsonElement o, Action<object?> ok, Action<string> err)
    {
        HookDownloads();
        var url = Str(o, "url");
        if (url == null) { err("Invalid URL."); return; }
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("blob:") && !url.StartsWith("data:")) url = Absolute(ext, url) ?? url;
        if (Str(o, "filename") is { Length: > 0 } fn) DownloadNames[url] = Path.GetFileName(fn.Replace('/', Path.DirectorySeparatorChar));
        var mgr = _main?.ExtDownloads;
        if (mgr == null) { err("Downloads unavailable."); return; }
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Started(DownloadItem i) { if (i.Source == url) tcs.TrySetResult(i.EngineId); }
        mgr.Started += Started;
        try
        {
            // Depuis la page de l'extension elle-même : ses adresses blob: et data: y sont valables
            var host = (source.IsBrowserInitialized ? source : _main?.ExtActiveTab()?.Browser)?.GetBrowserHost();
            if (host == null) { err("Download failed."); return; }
            host.StartDownload(url);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(60)));
            if (done == tcs.Task) ok(tcs.Task.Result); else err("Download was cancelled or failed to start.");
        }
        catch (Exception ex) { err(ex.Message); }
        finally { mgr.Started -= Started; }
    }

    static IEnumerable<DownloadItem> DlQuery(JsonElement q)
    {
        HookDownloads();
        IEnumerable<DownloadItem> r = _main?.ExtDownloads?.Items.ToList() ?? new List<DownloadItem>();
        if (Num(q, "id") is double id) r = r.Where(i => i.EngineId == (int)id);
        if (Str(q, "url") is { } u) r = r.Where(i => i.Source == u);
        if (Str(q, "finalUrl") is { } fu) r = r.Where(i => i.Source == fu);
        if (Str(q, "filename") is { } f) r = r.Where(i => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase));
        if (Str(q, "state") is { } st) r = r.Where(i => DlState(i) == st);
        if (Bool(q, "paused") is bool pa) r = r.Where(i => (i.Status == DownloadStatus.Paused) == pa);
        if (Str(q, "filenameRegex") is { } fr) { try { var re = new Regex(fr); r = r.Where(i => re.IsMatch(i.Path)); } catch { } }
        if (Str(q, "urlRegex") is { } ur) { try { var re = new Regex(ur); r = r.Where(i => re.IsMatch(i.Source)); } catch { } }
        if (q.ValueKind == JsonValueKind.Object && q.TryGetProperty("query", out var terms) && terms.ValueKind == JsonValueKind.Array)
            foreach (var t in terms.EnumerateArray().Select(x => x.GetString() ?? ""))
                r = t.StartsWith('-') ? r.Where(i => !(i.Path + i.Source).Contains(t[1..], StringComparison.OrdinalIgnoreCase)) : r.Where(i => (i.Path + i.Source).Contains(t, StringComparison.OrdinalIgnoreCase));
        if (q.ValueKind == JsonValueKind.Object && q.TryGetProperty("orderBy", out var ob) && ob.ValueKind == JsonValueKind.Array && ob.EnumerateArray().FirstOrDefault().GetString() is { } o)
            r = o.TrimStart('-') == "startTime" ? (o.StartsWith('-') ? r.OrderByDescending(i => i.Started) : r.OrderBy(i => i.Started)) : r;
        if (Num(q, "limit") is double lim && lim > 0) r = r.Take((int)lim);
        return r;
    }

    static object[] DownloadSearch(JsonElement q) => DlQuery(q).Select(DlInfo).ToArray();

    static int[] DownloadErase(JsonElement q)
    {
        var mgr = _main?.ExtDownloads;
        var items = DlQuery(q).ToList();
        foreach (var i in items) { mgr?.Remove(i); BroadcastDownload("downloads.onErased", i.EngineId); }
        return items.Select(i => i.EngineId).ToArray();
    }

    static void DownloadCtl(string what, JsonElement id, Action<object?> ok, Action<string> err)
    {
        var mgr = _main?.ExtDownloads;
        if (what == "folder") { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DownloadManager.TargetFolder()) { UseShellExecute = true }); } catch { } ok(null); return; }
        var item = Int(id) is int n ? mgr?.Items.FirstOrDefault(i => i.EngineId == n) : null;
        if (mgr == null || item == null) { err("Invalid download id " + id.ToString()); return; }
        try
        {
            switch (what)
            {
                case "pause": if (item.Status == DownloadStatus.Active) mgr.Pause(item); break;
                case "resume": if (item.Status == DownloadStatus.Paused) mgr.Resume(item); break;
                case "cancel": if (item.IsRunning) mgr.Cancel(item); break;
                case "open": if (item.Status == DownloadStatus.Done) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true }); break;
                case "show": System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + item.Path + "\""); ok(true); return;
                case "removeFile": if (item.Status == DownloadStatus.Done && File.Exists(item.Path)) File.Delete(item.Path); break;
            }
            ok(null);
        }
        catch (Exception ex) { err(ex.Message); }
    }

    // ───────── identity.launchWebAuthFlow : une vraie fenêtre de connexion ─────────

    static void IdentityAuth(ChromeExtension ext, JsonElement d, Action<object?> ok, Action<string> err)
    {
        var url = Str(d, "url");
        if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out _)) { err("Authorization page could not be loaded."); return; }
        bool interactive = Bool(d, "interactive") == true;
        var redirect = $"https://{ext.Id}.chromiumapp.org/";
        bool done = false;
        Window? win = null;
        var view = new ChromiumWebBrowser();
        void Finish(string? result, string? error)
        {
            Engine.OnUi(() =>
            {
                if (done) return;
                done = true;
                if (result != null) ok(result); else err(error ?? "The user did not approve access.");
                try { win?.Close(); } catch { }
                try { if (win == null) view.Dispose(); } catch { }
            });
        }
        view.RequestHandler = new PlumeRequestHandler
        {
            BeforeBrowse = (frame, request, _) =>
            {
                var target = request.Url ?? "";
                if (!target.StartsWith(redirect, StringComparison.OrdinalIgnoreCase)) return false;
                Finish(target, null);
                return true;
            },
        };
        view.LifeSpanHandler = new PlumeLifeSpanHandler { Popup = (target, _, _) => Engine.OnUi(() => { try { view.LoadUrl(target); } catch { } }) };
        view.LoadError += (_, e) => { if (e.Frame.IsMain && e.ErrorCode != CefErrorCode.Aborted && !interactive) Finish(null, "Authorization page could not be loaded."); };
        view.IsBrowserInitializedChanged += (_, _) => { if (view.IsBrowserInitialized) try { view.LoadUrl(url); } catch { } };
        if (interactive)
        {
            win = new Window
            {
                Title = ext.Name + " — connexion", Width = 520, Height = 720, Owner = _main, Content = view,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            };
            win.Closed += (_, _) => { try { view.Dispose(); } catch { } Finish(null, "The user did not approve access."); };
            win.Show();
        }
        else
        {
            // Sans interaction : page cachée, réussie seulement si elle redirige seule vers l'adresse de retour
            view.Width = view.Height = 4;
            view.IsHitTestVisible = false;
            _layer?.Children.Add(view);
            _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => Engine.OnUi(() => { _layer?.Children.Remove(view); Finish(null, "User interaction required."); }));
        }
    }

    // ───────── action : état par onglet, icône ─────────

    static readonly Dictionary<(string Ext, int Tab), Dictionary<string, string>> TabActions = new();
    static readonly Dictionary<string, Dictionary<string, JsonElement>> ActionExtra = new(); // couleurs, icône, activée (global)
    static readonly Dictionary<(string Ext, int Tab), Dictionary<string, JsonElement>> TabActionExtra = new();
    static readonly HashSet<string> PanelOnClick = new();
    static bool _popupIsPanel;

    static string? TabAction(string extId, int? tabId, string key) =>
        tabId is int t && TabActions.TryGetValue((extId, t), out var st) && st.TryGetValue(key, out var v) ? v : null;

    static void SetTabAction(string extId, int tabId, string key, string value)
    {
        if (!TabActions.TryGetValue((extId, tabId), out var st)) TabActions[(extId, tabId)] = st = new();
        st[key] = value;
    }

    static void ActionSet(string extId, string what, JsonElement value, int? tabId)
    {
        if (what is "badge" or "title" or "popup")
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ValueKind == JsonValueKind.Null ? null : value.ToString();
            if (tabId is int t)
            {
                if (text == null) { if (TabActions.TryGetValue((extId, t), out var s0)) s0.Remove(what); }
                else SetTabAction(extId, t, what, text);
            }
            else
            {
                if (!ActionState.TryGetValue(extId, out var st)) ActionState[extId] = st = new();
                if (text == null) st.Remove(what); else st[what] = text;
            }
        }
        else
        {
            var dict = tabId is int t2 ? (TabActionExtra.TryGetValue((extId, t2), out var d2) ? d2 : TabActionExtra[(extId, t2)] = new())
                                       : (ActionExtra.TryGetValue(extId, out var d1) ? d1 : ActionExtra[extId] = new());
            dict[what] = value.Clone();
            if (what == "icon") IconCache.Remove(extId);
        }
        ActionChanged?.Invoke();
    }

    static object? ActionGet(ChromeExtension ext, string what, int? tabId)
    {
        if (what is "badge" or "title" or "popup")
        {
            if (TabAction(ext.Id, tabId, what) is { } v) return v;
            if (ActionState.TryGetValue(ext.Id, out var st) && st.TryGetValue(what, out var g)) return g;
            if (what == "popup") return ext.Popup is { } pp ? BaseUrl(ext) + pp.TrimStart('/') : "";
            if (what == "title")
            {
                try
                {
                    using var doc = JsonDocument.Parse(ext.ManifestJson);
                    foreach (var k in new[] { "action", "browser_action", "page_action" })
                        if (doc.RootElement.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("default_title", out var dt) && dt.GetString() is { } title)
                            return Regex.Replace(title, "^__MSG_(.+)__$", m => ext.Messages.GetValueOrDefault(m.Groups[1].Value) ?? ext.Messages.GetValueOrDefault(m.Groups[1].Value.ToLowerInvariant()) ?? m.Value);
                }
                catch { }
                return ext.Name;
            }
            return "";
        }
        if (tabId is int t && TabActionExtra.TryGetValue((ext.Id, t), out var td) && td.TryGetValue(what, out var tv)) return tv;
        if (ActionExtra.TryGetValue(ext.Id, out var gd) && gd.TryGetValue(what, out var gv)) return gv;
        return what switch { "color" => (object)new[] { 0, 0, 0, 0 }, "textcolor" => new[] { 255, 255, 255, 255 }, "enabled" => true, _ => null };
    }

    static readonly Dictionary<string, ImageSource?> IconCache = new();

    /// <summary>Icône posée par action.setIcon (onglet actif, sinon globale), ou null pour l'icône du manifeste.</summary>
    public static ImageSource? ActionIcon(string extId)
    {
        var active = _main?.ExtActiveTab()?.ExtId;
        JsonElement v = default;
        bool found = active is int t && TabActionExtra.TryGetValue((extId, t), out var td) && td.TryGetValue("icon", out v);
        if (!found && !(ActionExtra.TryGetValue(extId, out var gd) && gd.TryGetValue("icon", out v))) return null;
        if (v.ValueKind != JsonValueKind.String) return null;
        var key = extId + "|" + v.GetString()!.GetHashCode();
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var s = v.GetString()!;
            byte[]? bytes = null;
            if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) bytes = Convert.FromBase64String(s[(s.IndexOf(',') + 1)..]);
            else if (ChromeExtensions.Installed.FirstOrDefault(e => e.Id == extId) is { } ext && s.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase))
            {
                var full = Path.GetFullPath(Path.Combine(ext.Folder, Uri.UnescapeDataString(s[BaseUrl(ext).Length..].Split('?', '#')[0])));
                if (full.StartsWith(Path.GetFullPath(ext.Folder), StringComparison.OrdinalIgnoreCase) && File.Exists(full) && !full.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) bytes = File.ReadAllBytes(full);
            }
            if (bytes != null)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.StreamSource = new MemoryStream(bytes); bmp.EndInit(); bmp.Freeze();
                img = bmp;
            }
        }
        catch { }
        IconCache[key] = img;
        return img;
    }

    /// <summary>action.enable / disable pour l'onglet actif.</summary>
    public static bool ActionEnabled(string extId)
    {
        var active = _main?.ExtActiveTab()?.ExtId;
        if (active is int t && TabActionExtra.TryGetValue((extId, t), out var td) && td.TryGetValue("enabled", out var v)) return v.ValueKind != JsonValueKind.False;
        if (ActionExtra.TryGetValue(extId, out var gd) && gd.TryGetValue("enabled", out var g)) return g.ValueKind != JsonValueKind.False;
        return true;
    }

    // ───────── Raccourcis clavier (manifeste « commands ») ─────────

    sealed record Command(string Name, string Description, string Shortcut, ModifierKeys Mods, Key Key);
    static readonly Dictionary<string, List<Command>> CommandCache = new();

    static List<Command> CommandsOf(ChromeExtension ext)
    {
        if (CommandCache.TryGetValue(ext.Id + ext.Version, out var cached)) return cached;
        var list = new List<Command>();
        try
        {
            using var doc = JsonDocument.Parse(ext.ManifestJson);
            if (doc.RootElement.TryGetProperty("commands", out var cmds) && cmds.ValueKind == JsonValueKind.Object)
                foreach (var c in cmds.EnumerateObject())
                {
                    string desc = Str(c.Value, "description") ?? "";
                    desc = Regex.Replace(desc, "^__MSG_(.+)__$", m => ext.Messages.GetValueOrDefault(m.Groups[1].Value) ?? ext.Messages.GetValueOrDefault(m.Groups[1].Value.ToLowerInvariant()) ?? m.Value);
                    string shortcut = "";
                    if (c.Value.TryGetProperty("suggested_key", out var sk))
                        shortcut = sk.ValueKind == JsonValueKind.String ? sk.GetString() ?? "" : Str(sk, "windows") ?? Str(sk, "default") ?? "";
                    var (mods, key) = ParseShortcut(shortcut);
                    list.Add(new Command(c.Name, desc, key == Key.None ? "" : shortcut, mods, key));
                }
        }
        catch { }
        return CommandCache[ext.Id + ext.Version] = list;
    }

    static (ModifierKeys, Key) ParseShortcut(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (ModifierKeys.None, Key.None);
        var mods = ModifierKeys.None;
        Key key = Key.None;
        foreach (var raw in s.Split('+').Select(x => x.Trim()))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "command": case "macctrl": mods |= ModifierKeys.Control; continue;
                case "alt": mods |= ModifierKeys.Alt; continue;
                case "shift": mods |= ModifierKeys.Shift; continue;
                case "search": continue;
            }
            key = raw switch
            {
                "Comma" => Key.OemComma, "Period" => Key.OemPeriod, "Space" => Key.Space, "Insert" => Key.Insert, "Delete" => Key.Delete,
                "Home" => Key.Home, "End" => Key.End, "PageUp" => Key.PageUp, "PageDown" => Key.PageDown,
                "Up" => Key.Up, "Down" => Key.Down, "Left" => Key.Left, "Right" => Key.Right,
                "MediaNextTrack" => Key.MediaNextTrack, "MediaPlayPause" => Key.MediaPlayPause, "MediaPrevTrack" => Key.MediaPreviousTrack, "MediaStop" => Key.MediaStop,
                _ when raw.Length == 1 && char.IsLetter(raw[0]) => Enum.Parse<Key>(raw.ToUpperInvariant()),
                _ when raw.Length == 1 && char.IsDigit(raw[0]) => Key.D0 + (raw[0] - '0'),
                _ when Regex.IsMatch(raw, "^F([1-9]|1[0-2])$") => Key.F1 + (int.Parse(raw[1..]) - 1),
                _ => Key.None,
            };
        }
        return (mods, key);
    }

    /// <summary>Touche pressée dans Plume : raccourci d'une extension ? (appelé après ceux de Plume)</summary>
    public static bool TryCommand(bool ctrl, bool shift, bool alt, Key key)
    {
        var mods = (ctrl ? ModifierKeys.Control : 0) | (shift ? ModifierKeys.Shift : 0) | (alt ? ModifierKeys.Alt : 0);
        bool media = key is Key.MediaNextTrack or Key.MediaPlayPause or Key.MediaPreviousTrack or Key.MediaStop;
        if (mods == ModifierKeys.None && !media) return false;
        foreach (var ext in ChromeExtensions.Installed.Where(e => e.Enabled))
            foreach (var c in CommandsOf(ext))
            {
                if (c.Key != key || c.Mods != mods) continue;
                if (c.Name is "_execute_action" or "_execute_browser_action" or "_execute_page_action")
                {
                    if (_main?.ExtToolbarButton is { } anchor) OpenAction(ext, anchor);
                }
                else if (c.Name == "_execute_sidebar_action")
                {
                    if (_main?.ExtToolbarButton is { } anchor) OpenAction(ext, anchor, panel: true);
                }
                else if (BackgroundFor(ext.Id, "commands.onCommand") is { } bg)
                {
                    var t = _main?.ExtActiveTab();
                    Fire(ext.Id, "commands.onCommand", t != null ? new object[] { c.Name, TabInfo(t) } : new object[] { c.Name }, bg);
                }
                return true;
            }
        return false;
    }

    // ───────── Onglets ─────────

    static BrowserTab? TabOrActive(int? id, BrowserTab? from) => id is int i ? _main?.ExtFindTab(i) : from ?? _main?.ExtActiveTab();

    static string? FavIconOf(BrowserTab t) => Uri.TryCreate(t.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority) + "/favicon.ico" : null;

    const int PseudoWindowBase = 100000;
    /// <summary>Onglets ouverts par windows.create (vus par l'extension comme une fenêtre à part).</summary>
    static readonly HashSet<int> PseudoWindows = new();

    static object WindowInfo(bool populate, BrowserTab? only)
    {
        var w = _main;
        bool focused = w?.IsActive == true;
        var state = w == null ? "normal" : w.WindowState switch { WindowState.Maximized => "maximized", WindowState.Minimized => "minimized", _ => "normal" };
        if (only != null)
            return new { id = PseudoWindowBase + only.ExtId, focused = only.IsActive && focused, top = (int)(w?.Top ?? 0), left = (int)(w?.Left ?? 0), width = (int)(w?.ActualWidth ?? 0), height = (int)(w?.ActualHeight ?? 0),
                incognito = only.IsPrivate, type = "popup", state, alwaysOnTop = false, tabs = populate ? new[] { TabInfo(only) } : null };
        return new
        {
            id = 1, focused, top = (int)(w?.Top ?? 0), left = (int)(w?.Left ?? 0), width = (int)(w?.ActualWidth ?? 0), height = (int)(w?.ActualHeight ?? 0),
            incognito = false, type = "normal", state, alwaysOnTop = false, tabs = populate ? _main?.ExtTabs().Select(TabInfo).ToArray() : null,
        };
    }

    static async Task WindowCreateAsync(ChromeExtension ext, JsonElement d, Action<object?> ok)
    {
        if (_main == null) { ok(null); return; }
        var urls = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("url", out var u)
            ? (u.ValueKind == JsonValueKind.Array ? u.EnumerateArray().Select(x => x.GetString()).ToArray() : new[] { u.GetString() }) : new string?[] { null };
        bool focused = Bool(d, "focused") != false;
        BrowserTab? first = null;
        foreach (var url in urls.Where(x => x != null).DefaultIfEmpty(null))
        {
            var t = await _main.ExtCreateTab(Absolute(ext, url), focused && first == null);
            first ??= t;
        }
        if (first == null) { ok(WindowInfo(true, null)); return; }
        // Une seule page, demandée comme une fenêtre à part (popup) : l'extension la verra comme sa fenêtre et pourra la fermer
        PseudoWindows.Add(first.ExtId);
        ok(WindowInfo(true, first));
        foreach (var (id, b) in Listening("windows.onCreated")) Fire(id, "windows.onCreated", new[] { WindowInfo(false, first) }, b);
    }

    static object[] QueryTabs2(JsonElement q, BrowserTab? from)
    {
        if (_main == null) return Array.Empty<object>();
        IEnumerable<BrowserTab> tabs = _main.ExtTabs();
        if (q.ValueKind == JsonValueKind.Object)
        {
            bool? B(string k) => Bool(q, k);
            if (B("active") is bool a) tabs = tabs.Where(t => t.IsActive == a);
            if (B("highlighted") is bool h) tabs = tabs.Where(t => t.IsActive == h);
            if (B("pinned") is bool p) tabs = tabs.Where(t => t.IsPinned == p);
            if (B("audible") is bool au) tabs = tabs.Where(t => t.IsPlayingAudio == au);
            if (B("muted") is bool mu) tabs = tabs.Where(t => t.IsMuted == mu);
            if (B("discarded") is bool di) tabs = tabs.Where(t => (t.Browser == null && !t.IsActive) == di);
            if (B("currentWindow") == false || B("lastFocusedWindow") == false) tabs = tabs.Where(t => PseudoWindows.Contains(t.ExtId));
            if (Num(q, "windowId") is double wid && (int)wid != -2 && (int)wid != 1)
                tabs = (int)wid >= PseudoWindowBase ? tabs.Where(t => t.ExtId == (int)wid - PseudoWindowBase) : Enumerable.Empty<BrowserTab>();
            if (Str(q, "status") is { } st) tabs = tabs.Where(t => (t.IsLoading ? "loading" : t.Browser == null ? "unloaded" : "complete") == st);
            if (Str(q, "title") is { } ti) { var re = new Regex("^" + string.Join(".*", ti.Split('*').Select(Regex.Escape)) + "$", RegexOptions.IgnoreCase); tabs = tabs.Where(t => re.IsMatch(t.Title)); }
            if (Num(q, "index") is double ix) tabs = tabs.Where(t => _main.ExtIndex(t) == (int)ix);
            if (Num(q, "groupId") is double g && g != -1) tabs = Enumerable.Empty<BrowserTab>();
            if (Str(q, "windowType") is { } wt && wt != "normal") tabs = wt == "popup" ? tabs.Where(t => PseudoWindows.Contains(t.ExtId)) : Enumerable.Empty<BrowserTab>();
            if (q.TryGetProperty("url", out var u) && u.ValueKind is JsonValueKind.String or JsonValueKind.Array)
            {
                var patterns = u.ValueKind == JsonValueKind.Array ? u.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : new[] { u.GetString() ?? "" };
                var res = patterns.Select(ChromeExtensions.PatternRegex).Where(r => r != null).Select(r => new Regex(r!)).ToArray();
                tabs = tabs.Where(t => res.Any(r => r.IsMatch(t.Url)));
            }
        }
        return tabs.Select(TabInfo).ToArray();
    }

    static async Task CreateTab2Async(ChromeExtension ext, JsonElement d, Action<object?> ok)
    {
        if (_main == null) { ok(null); return; }
        var url = Absolute(ext, Str(d, "url"));
        var t = await _main.ExtCreateTab(url, Bool(d, "active") ?? Bool(d, "selected") ?? true);
        if (Bool(d, "pinned") == true) t.SetPinned(true);
        if (Num(d, "index") is double ix) _main.ExtMoveTab(t, (int)ix);
        if (Bool(d, "muted") == true) t.SetMuted(true);
        ok(TabInfo(t));
    }

    static readonly Dictionary<int, (string Url, DateTime At)> LastExtNav = new();

    static object? UpdateTab2(ChromeExtension ext, int? id, JsonElement d, BrowserTab? from)
    {
        var t = TabOrActive(id, from);
        if (t == null || d.ValueKind != JsonValueKind.Object) return t != null ? TabInfo(t) : null;
        if (Str(d, "url") is { } raw)
        {
            var url = Absolute(ext, raw) ?? raw;
            // Même adresse demandée en rafale (Acrobat renvoie 20 fois la page de lecture) : une seule navigation
            if (!(LastExtNav.TryGetValue(t.ExtId, out var last) && last.Url == url && (DateTime.UtcNow - last.At).TotalSeconds < 3))
            {
                LastExtNav[t.ExtId] = (url, DateTime.UtcNow);
                t.Navigate(url);
            }
        }
        if (Bool(d, "active") == true || Bool(d, "highlighted") == true || Bool(d, "selected") == true) _main?.ExtSelect(t);
        if (Bool(d, "pinned") is bool p) t.SetPinned(p);
        if (Bool(d, "muted") is bool m) t.SetMuted(m);
        return TabInfo(t);
    }

    static object? MoveTabs(JsonElement ids, JsonElement props)
    {
        if (_main == null) return null;
        var list = (ids.ValueKind == JsonValueKind.Array ? ids.EnumerateArray().Select(Int) : new[] { Int(ids) }).OfType<int>().Select(i => _main.ExtFindTab(i)).OfType<BrowserTab>().ToList();
        int index = (int)(Num(props, "index") ?? -1);
        var moved = new List<object>();
        foreach (var t in list)
        {
            var from = _main.ExtIndex(t);
            var to = index < 0 ? _main.ExtTabs().Count() - 1 : index;
            _main.ExtMoveTab(t, to);
            if (index >= 0) index++;
            moved.Add(TabInfo(t));
            foreach (var (id, b) in Listening("tabs.onMoved")) Fire(id, "tabs.onMoved", new object[] { t.ExtId, new { windowId = 1, fromIndex = from, toIndex = _main.ExtIndex(t) } }, b);
        }
        return ids.ValueKind == JsonValueKind.Array ? moved.ToArray() : moved.FirstOrDefault();
    }

    static async Task DuplicateAsync(int? id, Action<object?> ok, Action<string> err)
    {
        var t = id is int i ? _main?.ExtFindTab(i) : null;
        if (t == null || _main == null) { err($"No tab with id: {id}."); return; }
        var copy = await _main.ExtCreateTab(t.Url, true);
        _main.ExtMoveTab(copy, _main.ExtIndex(t) + 1);
        ok(TabInfo(copy));
    }

    static object? DiscardTab(int? id)
    {
        var t = id is int i ? _main?.ExtFindTab(i) : _main?.ExtTabs().FirstOrDefault(x => !x.IsActive && x.Browser != null && !x.IsPlayingAudio);
        if (t == null || t.IsActive) return null;
        t.Unload();
        return TabInfo(t);
    }

    static async Task CaptureVisibleAsync(JsonElement o, Action<object?> ok, Action<string> err)
    {
        var t = _main?.ExtActiveTab();
        if (t?.Browser == null) { err("Failed to capture tab: no active tab."); return; }
        bool jpeg = Str(o, "format") != "png";
        var p = new Dictionary<string, object> { ["format"] = jpeg ? "jpeg" : "png" };
        if (jpeg) p["quality"] = (int)Math.Clamp(Num(o, "quality") ?? 92, 0, 100);
        using var doc = await t.DevToolsAsync("Page.captureScreenshot", p);
        if (doc != null && doc.RootElement.TryGetProperty("data", out var data)) ok("data:image/" + (jpeg ? "jpeg" : "png") + ";base64," + data.GetString());
        else err("Failed to capture tab: unknown error");
    }

    /// <summary>Onglet fermé : son état (action par onglet, captures, fenêtre simulée) disparaît.</summary>
    static void TabGone(BrowserTab tab)
    {
        foreach (var key in TabActions.Keys.Where(k => k.Tab == tab.ExtId).ToList()) TabActions.Remove(key);
        foreach (var key in TabActionExtra.Keys.Where(k => k.Tab == tab.ExtId).ToList()) TabActionExtra.Remove(key);
        LastExtNav.Remove(tab.ExtId);
        CaptureTabGone(tab);
        if (PseudoWindows.Remove(tab.ExtId))
            foreach (var (id, b) in Listening("windows.onRemoved")) Fire(id, "windows.onRemoved", new object[] { PseudoWindowBase + tab.ExtId }, b);
    }

    // ───────── Cadres : une seule numérotation (FrameIds, voir BrowserTab.Frames.cs) ─────────

    static double Ts() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// Client DevTools d'un onglet : webNavigation.onHistoryStateUpdated / onReferenceFragmentUpdated (navigation dans le
    /// document, que le moteur CEF ne signale pas). Les autres évènements de webNavigation viennent d'ExtensionFrames.
    /// </summary>
    public static void AttachDevTools(BrowserTab tab, CefSharp.DevTools.DevToolsClient client)
    {
        try
        {
            client.Page.NavigatedWithinDocument += (_, e) =>
            {
                if ((Backgrounds.Count == 0 && !AnyAsleep) || tab.IsPrivate || e.FrameId == null) return;
                var fragment = e.NavigationType.ToString().Contains("ragment", StringComparison.Ordinal);
                Engine.OnUi(() =>
                {
                    var (frameId, parentId, doc) = tab.DevToolsFrame(e.FrameId);
                    var d = new Dictionary<string, object?>
                    {
                        ["tabId"] = tab.ExtId, ["frameId"] = frameId, ["parentFrameId"] = parentId, ["url"] = e.Url ?? "", ["processId"] = -1, ["timeStamp"] = Ts(),
                        ["documentId"] = doc, ["frameType"] = frameId == 0 ? "outermost_frame" : "sub_frame", ["documentLifecycle"] = "active",
                        ["transitionType"] = "link", ["transitionQualifiers"] = Array.Empty<string>(),
                    };
                    var name = fragment ? "webNavigation.onReferenceFragmentUpdated" : "webNavigation.onHistoryStateUpdated";
                    foreach (var (id, b) in Listening(name))
                        if (ChromeExtensions.Installed.FirstOrDefault(x => x.Id == id) is { } ext && HasPermission(ext, "webNavigation"))
                            Fire(id, name, new object[] { d }, b);
                });
            };
        }
        catch (Exception ex) { ChromeExtensions.Log("Suivi des cadres (navigation dans le document) : " + ex.Message); }
    }

    static readonly ConcurrentDictionary<string, string[]> PermCache = new();
    static bool HasPermission(ChromeExtension ext, string perm)
    {
        var perms = PermCache.GetOrAdd(ext.Id + ext.Version, _ =>
        {
            try
            {
                using var doc = JsonDocument.Parse(ext.ManifestJson);
                return doc.RootElement.TryGetProperty("permissions", out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray().Select(x => x.ToString()).ToArray() : Array.Empty<string>();
            }
            catch { return Array.Empty<string>(); }
        });
        return perms.Contains(perm);
    }

    sealed record FrameNode(string Cdp, int Num, int Parent, string Url, string Doc);

    /// <summary>Arbre des cadres DevTools, chacun avec son frameId (FrameIds) et son documentId.</summary>
    static async Task<List<FrameNode>> FrameTreeAsync(BrowserTab tab)
    {
        var list = new List<FrameNode>();
        using var doc = await tab.DevToolsAsync("Page.getFrameTree");
        if (doc == null || !doc.RootElement.TryGetProperty("frameTree", out var root)) return list;
        void Walk(JsonElement node, string? parentCdp, int parentNum)
        {
            var f = node.GetProperty("frame");
            var id = f.GetProperty("id").GetString() ?? "";
            var url = f.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            var loader = f.TryGetProperty("loaderId", out var l) ? l.GetString() : null;
            int num = parentCdp == null ? 0 : tab.DevToolsFrame(id).FrameId;
            list.Add(new FrameNode(id, num, parentNum, url, loader ?? id));
            if (node.TryGetProperty("childFrames", out var kids))
                foreach (var k in kids.EnumerateArray()) Walk(k, id, num);
        }
        Walk(root, null, -1);
        return list;
    }

    // ───────── scripting.executeScript par cadre ─────────

    static async Task Execute2Async(ChromeExtension ext, JsonElement target, JsonElement func, JsonElement args, JsonElement files, bool mainWorld, string? code,
        Action<object?> ok, Action<string> err, BrowserTab? fromTab)
    {
        var tabId = (int?)Num(target, "tabId");
        var tab = tabId is int i ? _main?.ExtFindTab(i) : fromTab ?? _main?.ExtActiveTab();
        if (tab?.Browser == null || !tab.Browser.IsBrowserInitialized) { err(tabId is int n ? $"No tab with id: {n}" : "Cannot access contents of the page."); return; }
        if (tab.Url.StartsWith("https://" + BrowserTab.StartHost + "/", StringComparison.OrdinalIgnoreCase) && !tab.Url.StartsWith(BaseUrl(ext), StringComparison.OrdinalIgnoreCase))
        { err("Cannot access contents of the page. Extension manifest must request permission to access the respective host."); return; }
        try
        {
            var frames = await FrameTreeAsync(tab);
            if (frames.Count == 0) { err("Cannot access contents of the page."); return; }
            IEnumerable<FrameNode> chosen;
            if (Bool(target, "allFrames") == true) chosen = frames;
            else if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty("frameIds", out var fids) && fids.ValueKind == JsonValueKind.Array)
            {
                var want = fids.EnumerateArray().Select(Int).OfType<int>().ToHashSet();
                chosen = frames.Where(f => want.Contains(f.Num));
                if (!chosen.Any()) { err("No frame with id " + string.Join(",", want) + " in tab with id " + tab.ExtId); return; }
            }
            else if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty("documentIds", out var dids) && dids.ValueKind == JsonValueKind.Array)
            {
                var want = dids.EnumerateArray().Select(x => x.GetString()).ToHashSet();
                chosen = frames.Where(f => want.Contains(f.Doc));
            }
            else chosen = frames.Take(1);

            // Code à lancer : fichiers, code (userScripts, tabs.executeScript), ou fonction + arguments
            var sources = new List<(string Code, bool Fn)>();
            if (files.ValueKind == JsonValueKind.Array)
                foreach (var f in files.EnumerateArray())
                {
                    var text = ReadExtFile(ext, f.GetString());
                    if (text == null) { err("Could not load file: '" + f.GetString() + "'."); return; }
                    sources.Add((text, false));
                }
            if (code != null) sources.Add((code, false));
            if (func.ValueKind == JsonValueKind.String)
            {
                var argList = args.ValueKind == JsonValueKind.Array ? args.GetRawText() : "[]";
                sources.Add(($"(async function(){{var r=await ({func.GetString()}).apply(null,{argList});return JSON.stringify(r===undefined?null:r);}})()", true));
            }
            if (sources.Count == 0) { err("Must specify exactly one of 'func' and 'files'."); return; }

            var results = new List<object>();
            foreach (var f in chosen)
            {
                int? context = null;
                if (mainWorld)
                    context = tab.MainWorldContext(f.Cdp);
                else
                {
                    using var world = await tab.DevToolsAsync("Page.createIsolatedWorld", new() { ["frameId"] = f.Cdp, ["worldName"] = ChromeExtensions.WorldName(ext) });
                    if (world != null && world.RootElement.TryGetProperty("executionContextId", out var cid))
                    {
                        context = cid.GetInt32();
                        (await tab.EvaluateInContextAsync(context.Value, ChromeExtensions.IsolatedBootstrap(ext)))?.Dispose();
                    }
                }
                if (context == null && !(mainWorld && f.Num == 0)) continue; // cadre d'un autre processus : pas joignable ici
                object? value = null;
                foreach (var (src, isFn) in sources)
                {
                    // Sans activation utilisateur (Chrome n'en donne pas : la page ne pourrait pas ouvrir de fenêtres en douce)
                    var p = new Dictionary<string, object> { ["expression"] = src, ["returnByValue"] = true, ["awaitPromise"] = isFn };
                    if (context != null) p["contextId"] = context.Value;
                    using var r = await tab.DevToolsAsync("Runtime.evaluate", p);
                    var v = ResultOf(r);
                    if (isFn) { value = null; if (v is JsonElement { ValueKind: JsonValueKind.String } s) { try { value = JsonSerializer.Deserialize<JsonElement>(s.GetString()!); } catch { } } }
                    else value = v;
                    if (r != null && r.RootElement.TryGetProperty("exceptionDetails", out var ex) && isFn)
                        ChromeExtensions.Log($"[{ext.Id}] executeScript : exception dans la fonction injectée ({Trunc(ex.ToString(), 200)})");
                }
                results.Add(new { frameId = f.Num, documentId = f.Doc, result = value });
                if (!mainWorld) lock (Injected) Injected.Add((ext.Id, tab.ExtId));
            }
            ok(results);
        }
        catch (Exception ex) { err(ex.Message); }
    }

    /// <summary>
    /// Autorisations des pages d'extension : Chrome n'applique pas « Local Network Access » aux extensions qui ont les
    /// droits d'hôte ; sans réponse, le moteur refuserait la connexion de PreMiD à son application (localhost).
    /// </summary>
    sealed class ExtensionPagePermissions : CefSharp.Handler.PermissionHandler
    {
        // Caméra, micro, position : jamais sans l'utilisateur ; le reste (réseau local, presse-papiers, notifications) est accordé
        const PermissionRequestType Private = PermissionRequestType.CameraStream | PermissionRequestType.MicStream | PermissionRequestType.Geolocation | PermissionRequestType.CameraPanTiltZoom;

        protected override bool OnShowPermissionPrompt(IWebBrowser chromiumWebBrowser, IBrowser browser, ulong promptId, string requestingOrigin,
            PermissionRequestType requestedPermissions, IPermissionPromptCallback callback)
        {
            if ((requestedPermissions & Private) != 0 || !requestingOrigin.StartsWith("https://" + BrowserTab.StartHost, StringComparison.OrdinalIgnoreCase)) return false;
            using (callback) callback.Continue(PermissionRequestResult.Accept);
            return true;
        }
    }

    // ───────── Activation des pages d'extension (lecture du son) ─────────

    static async Task ActivateAsync(ChromiumWebBrowser b)
    {
        try
        {
            if (!b.IsBrowserInitialized) return;
            using var client = b.GetDevToolsClient();
            await Engine.DevToolsCall(client, "Runtime.evaluate", new Dictionary<string, object> { ["expression"] = "0", ["userGesture"] = true });
        }
        catch { }
    }
}
