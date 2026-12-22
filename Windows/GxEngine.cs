using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

public class TabUsage
{
    public BrowserTab Tab { get; init; } = null!;
    public long Memory { get; init; }
    /// <summary>Processeur utilisé par le processus de l'onglet, en % de l'ensemble du processeur.</summary>
    public double Cpu { get; init; }
}

public class GxSnapshot
{
    /// <summary>Mémoire de tous les processus du moteur web (octets).</summary>
    public long Memory { get; init; }
    /// <summary>Part des onglets et part des extensions (arrière-plans, fenêtres) ; le reste est Plume et son moteur.</summary>
    public long TabsMemory { get; init; }
    public long ExtensionsMemory { get; init; }
    /// <summary>Processeur utilisé par Plume et son moteur web, en % de l'ensemble du processeur.</summary>
    public double Cpu { get; init; }
    public double NetDown { get; init; }
    public double NetUp { get; init; }
    public int CappedProcesses { get; init; }
    public List<TabUsage> Tabs { get; init; } = new();
}

/// <summary>
/// GX Control : mesure et limite la mémoire, le processeur et le réseau.
/// Le minuteur ne tourne que si la fenêtre est visible ou si un limiteur est activé.
/// </summary>
public class GxEngine
{
    readonly Func<IReadOnlyList<BrowserTab>> _tabs;
    readonly Action<BrowserTab> _free;
    readonly DispatcherTimer _timer = new();
    readonly Dictionary<int, TimeSpan> _lastCpu = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastClock;
    long _lastRx, _lastTx;
    bool _busy, _cpuCapActive;

    public bool PanelVisible { get; set; }
    public GxSnapshot? Last { get; private set; }
    public event Action<GxSnapshot>? Updated;

    public GxEngine(Func<IReadOnlyList<BrowserTab>> tabs, Action<BrowserTab> free)
    {
        _tabs = tabs;
        _free = free;
        _timer.Tick += async (_, _) => await TickAsync();
    }

    static bool AnyLimiter =>
        App.Settings.RamLimiter || App.Settings.CpuLimiter;

    /// <summary>À rappeler quand la fenêtre s'affiche ou se masque, ou quand un réglage change.</summary>
    public void Reconfigure()
    {
        if (!PanelVisible && !AnyLimiter && !_cpuCapActive) { _timer.Stop(); return; }
        _timer.Interval = TimeSpan.FromSeconds(PanelVisible ? 2 : App.Settings.RamLimiter && App.Settings.RamHardLimit ? 2 : 5);
        if (!_timer.IsEnabled) { _timer.Start(); _ = TickAsync(); }
    }

    async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            // Processus du moteur : Plume.exe relancé pour les pages, le GPU, le réseau…
            var pids = new HashSet<int>();
            var memByPid = new Dictionary<int, long>();
            var cpuBefore = new Dictionary<int, double>();
            double cpuSeconds = 0;
            string name;
            using (var self = Process.GetCurrentProcess()) name = self.ProcessName;
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try
                    {
                        pids.Add(p.Id);
                        // Mémoire propre au processus : le code du moteur, partagé entre tous, était compté une fois par processus
                        memByPid[p.Id] = Math.Min(p.WorkingSet64, p.PrivateMemorySize64);
                        cpuBefore[p.Id] = p.TotalProcessorTime.TotalSeconds;
                        cpuSeconds += CpuDelta(p.Id, p.TotalProcessorTime);
                    }
                    catch { /* le processus vient de se terminer */ }
                }
            }
            pids.Remove(Environment.ProcessId); // le plafond du processeur ne vise que les processus du moteur

            double now = _clock.Elapsed.TotalSeconds;
            double elapsed = Math.Max(0.5, now - _lastClock);
            _lastClock = now;
            double cpu = Math.Clamp(cpuSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
            // Processus terminés : on oublie leurs mesures
            foreach (var gone in _lastCpu.Keys.Where(k => !pids.Contains(k) && k != Environment.ProcessId).ToList()) _lastCpu.Remove(gone);

            // Réseau : trafic de la machine (pas seulement de Plume)
            var (rx, tx) = NetworkTotals();
            double down = _lastRx > 0 ? Math.Max(0, (rx - _lastRx) / elapsed) : 0;
            double up = _lastTx > 0 ? Math.Max(0, (tx - _lastTx) / elapsed) : 0;
            _lastRx = rx; _lastTx = tx;

            // Mémoire par onglet (deux onglets du même site peuvent partager un processus)
            // Mémoire et processeur de chaque page (mesurés par le moteur lui-même)
            var usages = new List<TabUsage>();
            foreach (var tab in _tabs().ToList())
            {
                if (!tab.IsReady) continue;
                try
                {
                    var (memory, tabCpu, time) = await tab.MetricsAsync();
                    if (tab.Browser is { } page) Locate(page, time, cpuBefore);
                    if (memory > 0) usages.Add(new TabUsage { Tab = tab, Memory = memory, Cpu = tabCpu });
                }
                catch { }
            }
            // Extensions : même mesure, moins souvent (leurs processus ne changent presque jamais)
            var own = ExtensionHost.OwnBrowsers();
            if (_ticks++ % 5 == 0 || own.Any(b => PidOf(b) == 0))
                foreach (var b in own)
                    try { var (heap, time) = await PageMetricsAsync(b); Locate(b, time, cpuBefore); _ownHeaps.AddOrUpdate(b, heap); } catch { }

            // Mémoire réelle de chaque page : celle de son processus, partagée entre les pages qu'il porte ; sinon son tas JavaScript
            var pages = usages.Where(u => u.Tab.Browser != null).Select(u => u.Tab.Browser!).Concat(own).ToList();
            var perPid = pages.Select(PidOf).Where(pid => pid != 0).GroupBy(pid => pid).ToDictionary(g => g.Key, g => g.Count());
            long Real(ChromiumWebBrowser b, long heap) => PidOf(b) is var pid and not 0 && memByPid.TryGetValue(pid, out var m) ? m / perPid[pid] : heap;
            usages = usages.Select(u => u.Tab.Browser is { } b ? new TabUsage { Tab = u.Tab, Memory = Real(b, u.Memory), Cpu = u.Cpu } : u).ToList();
            long tabsMemory = usages.Sum(u => u.Memory);
            long extMemory = own.Where(b => !b.IsDisposed).Sum(b => Real(b, _ownHeaps.TryGetValue(b, out var h) ? (long)h : 0));
            usages.Sort((a, b) => b.Memory.CompareTo(a.Memory));

            // ── Limiteurs ──
            int capped = 0;
            if (App.Settings.CpuLimiter)
            {
                capped = Native.SetCpuLimit(App.Settings.CpuLimitPercent, pids);
                _cpuCapActive = true;
            }
            else if (_cpuCapActive)
            {
                Native.SetCpuLimit(100, pids); // retire le plafond
                _cpuCapActive = false;
            }

            long total = memByPid.Values.Sum();
            long limit = App.Settings.RamLimitMb * 1024L * 1024L;
            if (App.Settings.RamLimiter && total > limit && DateTime.UtcNow - _lastRelief > TimeSpan.FromMinutes(1))
            {
                // D'abord ce qui ne se voit pas : arrière-plans d'extensions inactifs en veille, caches du moteur réduits
                _lastRelief = DateTime.UtcNow;
                ExtensionHost.SleepIdle(TimeSpan.FromMinutes(1));
                if (_tabs().FirstOrDefault(t => t.IsReady && t.Browser?.IsBrowserInitialized == true) is { } any)
                    (await any.DevToolsAsync("Memory.simulatePressureNotification", new() { ["level"] = "moderate" }))?.Dispose();
            }
            // Les extensions ne comptent pas dans la limite : décharger des onglets ne ferait jamais baisser leur part
            if (App.Settings.RamLimiter && total - extMemory > limit)
            {
                // On décharge l'onglet caché qui prend le plus de mémoire (jamais celui qui joue du son).
                // Limite matérielle : autant d'onglets que nécessaire, y compris ceux qui jouent du son ou épinglés.
                bool hard = App.Settings.RamHardLimit;
                var victims = _tabs()
                    .Where(t => !t.IsActive && t.IsReady && !t.IsPrivate && (hard || (!t.IsPlayingAudio && !t.IsPinned))
                        // Jamais un onglet quitté il y a peu : sinon, avec les extensions (leurs pages d'arrière-plan comptent
                        // dans la mémoire du moteur), chaque onglet caché était déchargé en 2 s et rechargeait à chaque retour
                        && DateTime.UtcNow - t.LastActive > TimeSpan.FromMinutes(hard ? 3 : 10))
                    .OrderBy(t => t.IsPlayingAudio).ThenByDescending(t => usages.FirstOrDefault(u => u.Tab == t)?.Memory ?? 0).ThenBy(t => t.LastActive)
                    .ToList();
                // Un onglet par mesure : la suivante dira s'il en faut un autre
                if (victims.FirstOrDefault() is { } victim)
                {
                    long freed = usages.FirstOrDefault(u => u.Tab == victim)?.Memory ?? 0;
                    ChromeExtensions.Log($"Limiteur de RAM : onglet caché déchargé (~{freed / 1048576} Mo ; {(total - extMemory) / 1048576} Mo utilisés hors extensions > {limit / 1048576} Mo ; extensions {extMemory / 1048576} Mo)");
                    _free(victim);
                }
            }

            var snap = new GxSnapshot
            {
                Memory = total, TabsMemory = tabsMemory, ExtensionsMemory = extMemory, Cpu = cpu, NetDown = down, NetUp = up, CappedProcesses = capped, Tabs = usages,
            };
            Last = snap;
            Updated?.Invoke(snap);
        }
        catch { /* mesure impossible pour l'instant : on réessaiera */ }
        finally
        {
            _busy = false;
            if (!PanelVisible && !AnyLimiter && !_cpuCapActive) _timer.Stop();
        }
    }

    // ───────── Processus de chaque page ─────────
    // Le moteur ne dit pas quel processus porte une page, mais il donne le temps de processeur de ce processus
    // (« ProcessTime ») : celui dont Windows donne le même temps au même moment est le bon. À chaque mesure, les
    // candidats sont recoupés avec les précédents ; une page n'est attribuée que lorsqu'il n'en reste qu'un.

    int _ticks;
    DateTime _lastRelief;
    static readonly ConditionalWeakTable<ChromiumWebBrowser, HashSet<int>> _candidates = new();
    static readonly ConditionalWeakTable<ChromiumWebBrowser, object> _ownHeaps = new();
    static readonly ConditionalWeakTable<ChromiumWebBrowser, CefSharp.DevTools.DevToolsClient> _clients = new();

    static int PidOf(ChromiumWebBrowser b) => _candidates.TryGetValue(b, out var c) && c.Count == 1 ? c.First() : 0;

    static void Locate(ChromiumWebBrowser b, double processTime, Dictionary<int, double> before)
    {
        if (processTime <= 0) return;
        const double slack = 0.002; // même compteur de Windows des deux côtés (GetProcessTimes) : arrondis seulement
        var now = new HashSet<int>();
        foreach (var (pid, start) in before)
        {
            if (pid == Environment.ProcessId || processTime < start - slack) continue;
            try { using var p = Process.GetProcessById(pid); if (processTime <= p.TotalProcessorTime.TotalSeconds + slack) now.Add(pid); } catch { }
        }
        if (now.Count == 0) return;
        var known = _candidates.GetOrCreateValue(b);
        known.IntersectWith(now);
        // Première mesure, ou la page a changé de processus (navigation vers un autre site)
        if (known.Count == 0) known.UnionWith(now);
    }

    /// <summary>Tas JavaScript et temps de processeur d'une page d'extension.</summary>
    static async Task<(long Heap, double ProcessTime)> PageMetricsAsync(ChromiumWebBrowser b)
    {
        if (b.IsDisposed || !b.IsBrowserInitialized) return (0, 0);
        if (!_clients.TryGetValue(b, out var client))
        {
            client = b.GetDevToolsClient();
            _clients.Add(b, client);
            await Engine.DevToolsCall(client, "Performance.enable", null);
        }
        var r = await Engine.DevToolsCall(client, "Performance.getMetrics", null);
        if (!r.Success || JsonNode.Parse(r.ResponseAsJsonString)?["metrics"] is not JsonArray list) return (0, 0);
        double Of(string name) => list.FirstOrDefault(m => (string?)m?["name"] == name)?["value"]?.GetValue<double>() ?? 0;
        return ((long)Of("JSHeapTotalSize"), Of("ProcessTime"));
    }

    /// <summary>Banc de test : la mesure par catégorie, après quelques passages (pages attribuées à leur processus).</summary>
    internal static async Task<JsonObject> SelfTestAsync(IReadOnlyList<BrowserTab> tabs)
    {
        var gx = new GxEngine(() => tabs, _ => { });
        for (int i = 0; i < 4; i++) { await gx.TickAsync(); await Task.Delay(700); }
        gx._timer.Stop();
        var own = ExtensionHost.OwnBrowsers();
        var pages = tabs.Select(t => t.Browser).OfType<ChromiumWebBrowser>().Concat(own).ToList();
        return new JsonObject
        {
            ["totalMo"] = (gx.Last?.Memory ?? 0) / 1048576, ["ongletsMo"] = (gx.Last?.TabsMemory ?? 0) / 1048576, ["extensionsMo"] = (gx.Last?.ExtensionsMemory ?? 0) / 1048576,
            ["pages"] = pages.Count, ["pagesAttribuees"] = pages.Count(b => PidOf(b) != 0),
        };
    }

    double CpuDelta(int pid, TimeSpan total)
    {
        double delta = _lastCpu.TryGetValue(pid, out var last) ? (total - last).TotalSeconds : 0;
        _lastCpu[pid] = total;
        return Math.Max(0, delta);
    }

    static (long rx, long tx) NetworkTotals()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = nic.GetIPv4Statistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { }
        return (rx, tx);
    }
}
