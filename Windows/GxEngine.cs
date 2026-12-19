using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;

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
                        memByPid[p.Id] = p.WorkingSet64;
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
                    var (memory, tabCpu) = await tab.MetricsAsync();
                    if (memory > 0) usages.Add(new TabUsage { Tab = tab, Memory = memory, Cpu = tabCpu });
                }
                catch { }
            }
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
            if (App.Settings.RamLimiter && total > limit)
            {
                // On décharge l'onglet caché le moins récemment utilisé (jamais celui qui joue du son).
                // Limite matérielle : autant d'onglets que nécessaire, y compris ceux qui jouent du son ou épinglés.
                bool hard = App.Settings.RamHardLimit;
                var victims = _tabs()
                    .Where(t => !t.IsActive && t.IsReady && !t.IsPrivate && (hard || (!t.IsPlayingAudio && !t.IsPinned))
                        // Jamais un onglet quitté il y a peu : sinon, avec les extensions (leurs pages d'arrière-plan comptent
                        // dans la mémoire du moteur), chaque onglet caché était déchargé en 2 s et rechargeait à chaque retour
                        && DateTime.UtcNow - t.LastActive > TimeSpan.FromMinutes(hard ? 3 : 10))
                    .OrderBy(t => t.IsPlayingAudio).ThenBy(t => t.LastActive)
                    .ToList();
                long excess = total - limit;
                foreach (var victim in victims)
                {
                    long freed = usages.FirstOrDefault(u => u.Tab == victim)?.Memory ?? 0;
                    ChromeExtensions.Log($"Limiteur de RAM : onglet caché déchargé ({total / 1048576} Mo utilisés > {limit / 1048576} Mo)");
                    _free(victim);
                    excess -= freed;
                    // Un onglet par mesure : la mémoire des pages n'est qu'estimée, la suivante dira s'il en faut un autre
                    break;
                }
            }

            var snap = new GxSnapshot
            {
                Memory = total, Cpu = cpu, NetDown = down, NetUp = up, CappedProcesses = capped, Tabs = usages,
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
