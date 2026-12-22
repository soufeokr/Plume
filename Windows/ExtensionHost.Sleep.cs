using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Mise en veille des arrière-plans inactifs, comme Chrome pour les service workers (MV3) : la page cachée (et son
/// processus) est fermée après quelques minutes sans activité, puis recréée dès qu'un évènement que l'extension écoute
/// arrive (message, port, onglet, alarme, stockage…). L'évènement attend que l'arrière-plan soit prêt : rien n'est perdu.
///
/// Jamais mis en veille : les extensions MV2, celles qui filtrent le réseau en direct (webRequest, identifiants de proxy),
/// celles qui ont une connexion ouverte (WebSocket, port), une page ouverte, une capture en cours, une alarme proche, ou
/// qui écoutent un évènement que Plume ne sait pas rejouer au réveil.
/// </summary>
public static partial class ExtensionHost
{
    static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(3);
    /// <summary>Alarme due d'ici là : endormir l'arrière-plan pour le recréer aussitôt coûterait plus qu'il ne rapporte.</summary>
    const double NearAlarmMs = 5 * 60_000;

    sealed record Slumber(HashSet<string> Events, string Version);
    /// <summary>Extensions endormies (évènements écoutés) ; gardées jusqu'à ce que l'arrière-plan réveillé soit prêt.</summary>
    static readonly ConcurrentDictionary<string, Slumber> Asleep = new();
    /// <summary>Arrière-plans en cours de réveil : messages en attente.</summary>
    static readonly ConcurrentDictionary<ChromiumWebBrowser, List<string>> Waking = new();
    static readonly Dictionary<string, DateTime> LastActivity = new();
    static readonly Dictionary<string, string> AwakeReason = new();
    /// <summary>Demandes de veille en cours : inactivité exigée quand la page répond.</summary>
    static readonly Dictionary<string, TimeSpan> SleepAsked = new();
    static DispatcherTimer? _sleepTimer;

    /// <summary>Évènements que Plume sait garder pour un arrière-plan endormi (il est réveillé puis les reçoit).</summary>
    static readonly HashSet<string> WakeEvents = new(StringComparer.Ordinal)
    {
        "runtime.onMessage", "runtime.onMessageExternal", "runtime.onUserScriptMessage",
        "runtime.onConnect", "runtime.onConnectExternal", "runtime.onUserScriptConnect",
        "tabs.onCreated", "tabs.onUpdated", "tabs.onActivated", "tabs.onRemoved", "tabs.onMoved", "windows.onCreated", "windows.onRemoved",
        "action.onClicked", "contextMenus.onClicked", "commands.onCommand", "alarms.onAlarm",
        "storage.onChanged", "storage.local.onChanged", "storage.sync.onChanged", "storage.session.onChanged",
        "cookies.onChanged", "downloads.onCreated", "downloads.onChanged", "downloads.onErased",
        "notifications.onClicked", "notifications.onButtonClicked", "notifications.onClosed", "permissions.onAdded", "permissions.onRemoved",
        "webNavigation.onBeforeNavigate", "webNavigation.onCommitted", "webNavigation.onDOMContentLoaded", "webNavigation.onCompleted",
        "webNavigation.onErrorOccurred", "webNavigation.onCreatedNavigationTarget", "webNavigation.onHistoryStateUpdated", "webNavigation.onReferenceFragmentUpdated",
    };

    /// <summary>Évènements de démarrage, ou que Plume n'envoie jamais : ils n'empêchent pas la veille.</summary>
    static readonly HashSet<string> IdleEvents = new(StringComparer.Ordinal)
    {
        "runtime.onInstalled", "runtime.onStartup", "runtime.onSuspend", "runtime.onSuspendCanceled", "runtime.onUpdateAvailable",
        "tabs.onAttached", "tabs.onDetached", "tabs.onHighlighted", "tabs.onReplaced", "tabs.onZoomChange", "windows.onFocusChanged", "windows.onBoundsChanged",
        "tabGroups.onCreated", "tabGroups.onMoved", "tabGroups.onRemoved", "tabGroups.onUpdated", "commands.onChanged",
        "management.onEnabled", "management.onDisabled", "action.onUserSettingsChanged", "contextMenus.onShown", "contextMenus.onHidden",
        "notifications.onPermissionLevelChanged", "notifications.onShowSettings", "declarativeNetRequest.onRuleMatchedDebug",
        "storage.managed.onChanged", "identity.onSignInChanged", "sidePanel.onOpened", "sidePanel.onClosed", "webNavigation.onTabReplaced",
    };

    internal static bool AnyAsleep => !Asleep.IsEmpty;
    static bool Listens(string id, string name) => Asleep.TryGetValue(id, out var s) && s.Events.Contains(name);

    // ───────── Réveil ─────────

    /// <summary>Arrière-plan à qui envoyer cet évènement ; endormi, il est réveillé s'il l'écoute (sinon null).</summary>
    static ChromiumWebBrowser? BackgroundFor(string id, string name)
    {
        if (Backgrounds.TryGetValue(id, out var b)) return b;
        return Listens(id, name) ? Wake(id, name) : null;
    }

    /// <summary>Tous les arrière-plans concernés par un évènement général (onglets, fenêtres…), endormis compris.</summary>
    static List<KeyValuePair<string, ChromiumWebBrowser>> Listening(string name)
    {
        foreach (var id in Asleep.Keys) if (!Backgrounds.ContainsKey(id) && Listens(id, name)) Wake(id, name);
        return Backgrounds.ToList();
    }

    /// <summary>Évènement né sur le fil du moteur (webNavigation) pour les extensions endormies ou en cours de réveil.</summary>
    internal static void FireAsleep(string name, object details)
    {
        foreach (var id in Asleep.Keys)
            if (Listens(id, name)) Engine.OnUi(() => { if (BackgroundFor(id, name) is { } b) Fire(id, name, new[] { details }, b); });
    }

    static ChromiumWebBrowser? Wake(string id, string why)
    {
        if (Backgrounds.TryGetValue(id, out var there)) return there;
        var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == id && e.Enabled && e.Background != null);
        if (ext == null || !Asleep.TryGetValue(id, out var s)) { Asleep.TryRemove(id, out _); return null; }
        // Mise à jour pendant la veille : démarrage normal (runtime.onInstalled « update »)
        bool resume = s.Version == ext.Version;
        if (!resume) Asleep.TryRemove(id, out _);
        if (TraceOn) ChromeExtensions.Log($"[{id}] arrière-plan réveillé ({why})");
        var b = StartBackground(ext, resume);
        if (b == null) { Asleep.TryRemove(id, out _); return null; }
        if (resume) _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => Engine.OnUi(() => Ready(ext, b)));
        return b;
    }

    /// <summary>Page réveillée chargée (écouteurs inscrits) : elle reçoit ce qui l'attendait, dans l'ordre.</summary>
    static void Ready(ChromeExtension ext, ChromiumWebBrowser b)
    {
        if (!Waking.TryRemove(b, out var queue)) return;
        if (!Backgrounds.TryGetValue(ext.Id, out var current) || current != b) return;
        ExtensionFrames.Register(ext, b);
        Asleep.TryRemove(ext.Id, out _);
        LastActivity[ext.Id] = DateTime.UtcNow;
        List<string> scripts;
        lock (queue) scripts = queue.ToList();
        foreach (var s in scripts) Engine.Run(b, s);
        EnsureAlarmTimer();
    }

    /// <summary>Message pour un arrière-plan qui se réveille : gardé. Les réponses à ses propres appels passent tout de suite.</summary>
    static bool Hold(Endpoint to, string json, string script)
    {
        if (to.Context != 0 || Waking.IsEmpty || !Waking.TryGetValue(to.Browser, out var queue)) return false;
        if (json.StartsWith("{\"k\":\"res\"", StringComparison.Ordinal)) return false;
        lock (queue) queue.Add(script);
        return true;
    }

    // ───────── Mise en veille ─────────

    static void Touch(string id) => LastActivity[id] = DateTime.UtcNow;

    static void EnsureSleepTimer()
    {
        // Banc de test : la veille y est demandée explicitement (SelfTestSleepAsync), jamais au milieu d'un test
        if (_sleepTimer != null || App.SelfTestMode) return;
        _sleepTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _sleepTimer.Tick += (_, _) => SleepIdle(SleepAfter);
        _sleepTimer.Start();
    }

    /// <summary>Endort les arrière-plans inactifs depuis au moins ce temps (minuterie, ou limiteur de RAM avec un délai plus court).</summary>
    public static void SleepIdle(TimeSpan idle)
    {
        if (App.SelfTestMode) return;
        foreach (var id in Backgrounds.Keys.ToList()) AskSleep(id, idle);
    }

    static void AskSleep(string id, TimeSpan idle)
    {
        if (!Backgrounds.TryGetValue(id, out var b) || ChromeExtensions.Installed.FirstOrDefault(e => e.Id == id) is not { } ext) return;
        if (HostKeepsAwake(ext, b, idle) is { } why) { NoteAwake(id, why); return; }
        SleepAsked[id] = idle;
        // La page dit ce qu'elle écoute et si elle est occupée ; la réponse (bg.sleep) décide
        new Endpoint(b, null, id, "bg", null).Send(new { k = "sleepq", ext = id });
    }

    static void NoteAwake(string id, string why)
    {
        if (why == "" || (AwakeReason.TryGetValue(id, out var old) && old == why)) return;
        AwakeReason[id] = why;
        if (TraceOn) ChromeExtensions.Log($"[{id}] arrière-plan gardé éveillé : {why}");
    }

    /// <summary>Raison, côté Plume, de garder l'arrière-plan ; null : il peut dormir ; « » : simplement actif il y a peu.</summary>
    static string? HostKeepsAwake(ChromeExtension ext, ChromiumWebBrowser b, TimeSpan idle)
    {
        var id = ext.Id;
        if (ext.Background?.ServiceWorker == null) return "arrière-plan permanent (MV2)";
        if (Waking.ContainsKey(b) || !b.IsBrowserInitialized) return "";
        if (DateTime.UtcNow - LastActivity.GetValueOrDefault(id, DateTime.UtcNow) < idle) return "";
        if (Ports.Values.Any(p => p.A.Browser == b || p.B?.Browser == b)) return "port ouvert";
        if (Replies.Values.Any(r => !r.Done && (r.Asker.Browser == b || r.Targets.Where((t, i) => t.Browser == b && !r.Counted.Contains(i)).Any()))) return "réponse en attente";
        if (PageOwners.ContainsValue(id)) return "fenêtre ou document hors écran ouvert";
        var baseUrl = BaseUrl(ext);
        if (_main?.ExtTabs().Any(t => t.Url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase)) == true) return "page ouverte dans un onglet";
        if (Captures.Values.Any(c => c.Ext == id) || CefCaptureTabs(id).Any()) return "capture en cours";
        lock (AlarmLock)
            if (AlarmsOf(id).Any(a => a.When < NowMs + NearAlarmMs || a.Period < NearAlarmMs / 60_000)) return "alarme proche";
        return null;
    }

    /// <summary>Réponse de la page à « sleepq » : évènements écoutés, et ce qui l'occupe (« » : rien).</summary>
    static void SleepAnswer(ChromeExtension ext, ChromiumWebBrowser b, JsonElement names, string busy)
    {
        var id = ext.Id;
        if (!SleepAsked.Remove(id, out var idle) || !Backgrounds.TryGetValue(id, out var current) || current != b) return;
        // De l'activité a pu arriver depuis la demande
        var why = HostKeepsAwake(ext, b, idle);
        var events = names.ValueKind == JsonValueKind.Array ? names.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
        if (why == null && busy != "") why = busy;
        if (why == null && events.FirstOrDefault(e => !WakeEvents.Contains(e) && !IdleEvents.Contains(e)) is { } other) why = "écoute " + other;
        // Rien qui puisse le réveiller : Chrome le fermerait aussi, mais il fait peut-être tout par minuterie
        if (why == null && !events.Any(WakeEvents.Contains)) why = "aucun évènement de réveil";
        if (why != null) { NoteAwake(id, why); return; }
        AwakeReason.Remove(id);
        Asleep[id] = new Slumber(events, ext.Version);
        CloseBackground(id, b);
        ChromeExtensions.Log($"[{id}] {ext.Name} : arrière-plan inactif mis en veille");
    }

    /// <summary>Ferme la page d'arrière-plan (menus contextuels, badges, règles et réglages de l'extension restent).</summary>
    static void CloseBackground(string id, ChromiumWebBrowser b)
    {
        Backgrounds.Remove(id);
        Waking.TryRemove(b, out _);
        WebRequest.Drop(b);
        BrowserGone(b);
        ExtensionFrames.Unregister(id);
        try { if (b.IsBrowserInitialized) PageBrowsers.TryRemove(b.GetBrowser().Identifier, out _); } catch { }
        _layer?.Children.Remove(b);
        try { b.Dispose(); } catch { }
    }

    // ───────── Mesure (GX Control) ─────────

    /// <summary>Pages cachées des extensions (arrière-plans, documents hors écran, popup) pour la mesure de la mémoire.</summary>
    internal static List<ChromiumWebBrowser> OwnBrowsers() => Backgrounds.Values.Concat(PageOwners.Keys).Where(b => !b.IsDisposed && b.IsBrowserInitialized).Distinct().ToList();

    // ───────── Banc de test ─────────

    /// <summary>
    /// Endort puis réveille l'arrière-plan : la page doit vraiment disparaître, puis revenir par un évènement avec au moins
    /// les mêmes écouteurs. Une extension que la veille ne concerne pas passe, avec la raison.
    /// </summary>
    internal static async Task<(bool Ok, string Msg)> SelfTestSleepAsync(ChromeExtension ext)
    {
        var id = ext.Id;
        AwakeReason.Remove(id);
        for (int i = 0; i < 30 && !Asleep.ContainsKey(id); i++)
        {
            AskSleep(id, TimeSpan.FromSeconds(2));
            await Task.Delay(1000);
        }
        if (!Asleep.TryGetValue(id, out var s))
            return (true, "reste éveillée : " + AwakeReason.GetValueOrDefault(id, "active en continu"));
        if (Backgrounds.ContainsKey(id)) return (false, "endormie mais arrière-plan toujours là");
        var before = s.Events;
        var ev = new[] { "runtime.onMessage", "runtime.onConnect" }.FirstOrDefault(before.Contains) ?? before.First(WakeEvents.Contains);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (BackgroundFor(id, ev) is not { } b) return (false, "pas réveillée par " + ev);
        while (Waking.ContainsKey(b) && sw.Elapsed.TotalSeconds < 14) await Task.Delay(50);
        if (Waking.ContainsKey(b)) return (false, "réveil : page pas chargée en 14 s");
        var took = sw.ElapsedMilliseconds;
        await Task.Delay(1500);
        var r = await b.EvaluateScriptAsync("(function(){var o={};" + string.Concat(before.Select(n =>
            "try{o[" + J(n) + "]=" + "__plumeSelfTestApi." + n + ".hasListeners();}catch(e){o[" + J(n) + "]=false;}")) + "return JSON.stringify(o);})()", TimeSpan.FromSeconds(10));
        if (!r.Success || r.Result is not string json) return (false, "réveillée, mais page muette : " + r.Message);
        using var doc = JsonDocument.Parse(json);
        var missing = doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.True && WakeEvents.Contains(p.Name)).Select(p => p.Name).ToList();
        return (missing.Count == 0, $"endormie, réveillée par {ev} en {took} ms, {before.Count} évènements écoutés" + (missing.Count > 0 ? ", perdus au réveil : " + string.Join(", ", missing) : ""));
    }
}
