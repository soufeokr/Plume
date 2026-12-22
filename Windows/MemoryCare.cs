using System.Diagnostics;
using System.Windows.Threading;

namespace Plume;

/// <summary>
/// Ménage de la mémoire de Plume pendant que l'utilisateur ne fait rien. .NET garde pour lui la mémoire libérée (tampons des
/// grosses données d'extensions, listes de filtres lues au démarrage, images…) tant que Windows ne manque de rien : Plume
/// restait à son maximum du démarrage. Le nettoyage complet fige Plume une fraction de seconde : jamais pendant une saisie,
/// un défilement ou une vidéo, et de moins en moins souvent quand il ne rapporte rien.
/// </summary>
public static class MemoryCare
{
    static readonly DispatcherTimer Timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    static Func<IReadOnlyList<BrowserTab>> _tabs = () => Array.Empty<BrowserTab>();
    static DateTime _next = DateTime.UtcNow.AddSeconds(25);
    static TimeSpan _pause = TimeSpan.FromSeconds(40);
    static long _after;
    static DateTime _last = DateTime.UtcNow;
    static bool _busy;
    /// <summary>Second passage : .NET garde ses grands tampons partagés (plus de 30 Mo après les données d'uBlock Origin) une minute de plus.</summary>
    static DateTime? _again;

    /// <summary>Nettoyages faits, durée du plus long (ms) et mémoire rendue (Mo) : banc de test.</summary>
    public static (int Count, long MaxMs, long FreedMb) Stats { get; private set; }

    public static void Start(Func<IReadOnlyList<BrowserTab>> tabs)
    {
        _tabs = tabs;
        Timer.Tick += async (_, _) =>
        {
            if (_busy || !Calm()) return;
            if (_tabs().FirstOrDefault(t => t.IsActive) is { } shown) shown.TidyPage();
            if (DateTime.UtcNow < _next) return;
            _busy = true;
            try { await CleanAsync(); }
            catch (Exception ex) { ChromeExtensions.Log("Ménage de la mémoire : " + ex.Message); }
            finally { _busy = false; }
        };
        Timer.Start();
    }

    /// <summary>Personne ne touche à l'ordinateur depuis quelques secondes.</summary>
    static bool Calm() => (App.SelfTestMode || ExtensionHost.IdleSeconds() >= 4) &&
        // Son ou vidéo : attendu au plus 5 minutes (le son vient du moteur, la pause ne le coupe pas ; quelqu'un qui écoute
        // de la musique toute la journée n'aurait sinon jamais de ménage)
        (!_tabs().Any(t => t.IsPlayingAudio) || DateTime.UtcNow - _last > TimeSpan.FromMinutes(5));

    static async Task CleanAsync()
    {
        long before = Private();
        // Rien de neuf depuis la dernière fois : on ne dérange personne
        bool second = _again is { } at && DateTime.UtcNow >= at;
        if (_after > 0 && !second && before < _after + 12 * 1048576L) { _next = DateTime.UtcNow.AddSeconds(15); return; }
        await ExtensionHost.PackStorageAsync();
        if (!Calm()) return;
        var clock = Stopwatch.StartNew();
        await Task.Run(() =>
        {
            // Deux fois : les grands tampons partagés ne sont lâchés qu'à la fin du premier passage
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        });
        long ms = clock.ElapsedMilliseconds;
        _after = Private();
        _last = DateTime.UtcNow;
        long freed = Math.Max(0, before - _after) / 1048576;
        Stats = (Stats.Count + 1, Math.Max(Stats.MaxMs, ms), Stats.FreedMb + freed);
        // Peu rendu : moins souvent (au plus tous les quarts d'heure)
        _pause = freed >= 15 ? TimeSpan.FromSeconds(40) : TimeSpan.FromSeconds(Math.Min(900, _pause.TotalSeconds * 2));
        _next = DateTime.UtcNow + _pause;
        if (second) _again = null;
        else if (freed >= 15) { _again = DateTime.UtcNow.AddSeconds(65); if (_next > _again) _next = _again.Value; }
        if (ExtensionHost.TraceOn) ChromeExtensions.Log($"Ménage de la mémoire : {freed} Mo rendus en {ms} ms");
    }

    static long Private()
    {
        using var p = Process.GetCurrentProcess();
        return p.PrivateMemorySize64;
    }
}
