using System.Diagnostics;
using System.Net.NetworkInformation;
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
    /// <summary>Pages mesurées, et celles dont le processus est connu (banc de test).</summary>
    public int Pages { get; init; }
    public int PagesFound { get; init; }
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
        _timer.Interval = TimeSpan.FromSeconds(PanelVisible ? 2 : App.Settings.RamLimiter && App.Settings.RamHardLimit ? 5 : 10);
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
            var renderers = new Dictionary<int, int>(); // numéro du processus de rendu dans le moteur → processus Windows
            double cpuSeconds = 0;
            string name;
            using (var self = Process.GetCurrentProcess()) name = self.ProcessName;
            // Lister les processus de Windows prend plusieurs millisecondes : jamais sur le fil de l'interface
            await Task.Run(() =>
            {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try
                    {
                        // Seulement cette instance de Plume et ses propres processus
                        var (parent, renderer) = p.Id == Environment.ProcessId ? (0, 0) : Kind(p);
                        if (parent != 0 && parent != Environment.ProcessId) continue;
                        if (renderer != 0) renderers[renderer] = p.Id;
                        pids.Add(p.Id);
                        // Mémoire propre au processus : le code du moteur, partagé entre tous, était compté une fois par processus
                        memByPid[p.Id] = Math.Min(p.WorkingSet64, p.PrivateMemorySize64);
                        cpuSeconds += CpuDelta(p.Id, p.TotalProcessorTime);
                    }
                    catch { /* le processus vient de se terminer */ }
                }
            }
            });
            pids.Remove(Environment.ProcessId); // le plafond du processeur ne vise que les processus du moteur

            double now = _clock.Elapsed.TotalSeconds;
            double elapsed = Math.Max(0.5, now - _lastClock);
            _lastClock = now;
            double cpu = Math.Clamp(cpuSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100);
            // Processus terminés : on oublie leurs mesures
            foreach (var gone in _lastCpu.Keys.Where(k => !pids.Contains(k) && k != Environment.ProcessId).ToList()) _lastCpu.Remove(gone);

            // Réseau : trafic de la machine (pas seulement de Plume)
            var (rx, tx) = PanelVisible ? NetworkTotals() : (0, 0);
            double down = _lastRx > 0 ? Math.Max(0, (rx - _lastRx) / elapsed) : 0;
            double up = _lastTx > 0 ? Math.Max(0, (tx - _lastTx) / elapsed) : 0;
            _lastRx = rx; _lastTx = tx;

            // Mémoire par onglet (deux onglets du même site peuvent partager un processus)
            // Mémoire et processeur de chaque page (mesurés par le moteur lui-même)
            var usages = new List<TabUsage>();
            // Interroger chaque page réveille son processus : seulement si le panneau est ouvert ou si la limite est dépassée
            bool detail = PanelVisible || (App.Settings.RamLimiter && memByPid.Values.Sum() > App.Settings.RamLimitMb * 1024L * 1024L);
            foreach (var tab in _tabs().ToList())
            {
                if (!detail) break;
                if (!tab.IsReady) continue;
                try
                {
                    var (memory, tabCpu) = await tab.MetricsAsync();
                    if (memory > 0) usages.Add(new TabUsage { Tab = tab, Memory = memory, Cpu = tabCpu });
                }
                catch { }
            }
            var own = ExtensionHost.OwnBrowsers();
            // Mémoire réelle de chaque page : celle de son processus, partagée entre les pages qu'il porte ; sinon son tas JavaScript
            var pidOf = usages.Where(u => u.Tab.Browser != null).Select(u => u.Tab.Browser!).Concat(own).Distinct().ToDictionary(b => b, b => renderers.GetValueOrDefault(RendererOf(b)));
            var perPid = pidOf.Values.Where(pid => pid != 0).GroupBy(pid => pid).ToDictionary(g => g.Key, g => g.Count());
            long Real(ChromiumWebBrowser b, long heap) => pidOf.TryGetValue(b, out var pid) && pid != 0 && memByPid.TryGetValue(pid, out var m) ? m / perPid[pid] : heap;
            usages = usages.Select(u => u.Tab.Browser is { } b ? new TabUsage { Tab = u.Tab, Memory = Real(b, u.Memory), Cpu = u.Cpu } : u).ToList();
            long tabsMemory = usages.Sum(u => u.Memory);
            long extMemory = own.Sum(b => Real(b, 0));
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
                Memory = total, PagesFound = pidOf.Values.Count(pid => pid != 0), Pages = pidOf.Count, TabsMemory = tabsMemory, ExtensionsMemory = extMemory, Cpu = cpu, NetDown = down, NetUp = up, CappedProcesses = capped, Tabs = usages,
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

    DateTime _lastRelief;
    readonly Dictionary<(int Pid, DateTime Start), (int Parent, int Renderer)> _kinds = new();

    /// <summary>Processus parent, et numéro du processus de rendu dans le moteur (0 : autre processus). Lu une fois par processus.</summary>
    (int Parent, int Renderer) Kind(Process p)
    {
        var key = (p.Id, p.StartTime);
        if (_kinds.TryGetValue(key, out var kind)) return kind;
        if (_kinds.Count > 500) _kinds.Clear();
        var m = System.Text.RegularExpressions.Regex.Match(Native.CommandLine(p.Id), @"--renderer-client-id=(\d+)");
        return _kinds[key] = (Native.ParentPid(p.Id), m.Success ? int.Parse(m.Groups[1].Value) : 0);
    }

    /// <summary>
    /// Numéro du processus de rendu qui porte la page : le moteur l'écrit en hexadécimal au début de l'identifiant de ses cadres
    /// (« 1F-… »), et Chromium le passe à ce processus (--renderer-client-id). 0 : inconnu.
    /// </summary>
    static int RendererOf(ChromiumWebBrowser b)
    {
        try
        {
            using var frame = b.IsDisposed || !b.IsBrowserInitialized ? null : b.GetBrowser()?.MainFrame;
            var id = frame?.Identifier ?? "";
            int dash = id.IndexOf('-');
            return dash > 0 && int.TryParse(id[..dash], System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : 0;
        }
        catch { return 0; }
    }

    /// <summary>Banc de test : arrête brutalement le processus d'une page, comme un plantage.</summary>
    internal static bool SelfTestKill(ChromiumWebBrowser b)
    {
        int wanted = RendererOf(b);
        if (wanted == 0) return false;
        var gx = new GxEngine(() => Array.Empty<BrowserTab>(), _ => { });
        string name;
        using (var self = Process.GetCurrentProcess()) name = self.ProcessName;
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
                try { if (p.Id != Environment.ProcessId && gx.Kind(p) is var k && k.Parent == Environment.ProcessId && k.Renderer == wanted) { p.Kill(); return true; } } catch { }
        return false;
    }

    /// <summary>Banc de test : la mesure par catégorie.</summary>
    internal static async Task<JsonObject> SelfTestAsync(IReadOnlyList<BrowserTab> tabs)
    {
        var gx = new GxEngine(() => tabs, _ => { });
        await gx.TickAsync();
        gx._timer.Stop();
        return new JsonObject
        {
            ["totalMo"] = (gx.Last?.Memory ?? 0) / 1048576, ["ongletsMo"] = (gx.Last?.TabsMemory ?? 0) / 1048576, ["extensionsMo"] = (gx.Last?.ExtensionsMemory ?? 0) / 1048576,
            ["pages"] = gx.Last?.Pages ?? -1, ["pagesAttribuees"] = gx.Last?.PagesFound ?? -1,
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
