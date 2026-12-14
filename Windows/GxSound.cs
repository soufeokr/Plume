using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Plume;

/// <summary>
/// Synthétiseur de sons au format WAV. Les sons et la musique par défaut de Plume sont fabriqués ici, à la
/// première utilisation : aucun fichier d'Opera n'est copié.
/// </summary>
static class Synth
{
    public const int Rate = 44100;

    public static byte[] Wav(float[] samples, int rate = Rate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLen = samples.Length * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataLen); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataLen);
        foreach (var s in samples) w.Write((short)(Math.Clamp(s, -1f, 1f) * 32000));
        w.Flush();
        return ms.ToArray();
    }

    static float[] Make(double seconds, Func<double, double> f, int rate = Rate)
    {
        var a = new float[(int)(seconds * rate)];
        for (int i = 0; i < a.Length; i++) a[i] = (float)f((double)i / rate);
        return a;
    }

    static double Sin(double f, double t) => Math.Sin(2 * Math.PI * f * t);
    static double Dec(double t, double tau) => Math.Exp(-t / tau);
    static double Att(double t, double a) => t >= a ? 1 : t / a;

    // Bruit déterministe (les sons sont identiques à chaque génération)
    static uint _seed = 12345;
    static double Noise() { _seed = _seed * 1664525 + 1013904223; return (_seed >> 8) / 8388608.0 - 1; }

    /// <summary>Balayage de fréquence (la phase est intégrée pour rester continue).</summary>
    static float[] Sweep(double seconds, double f0, double f1, double tau, double amp, double harmonic = 0)
    {
        var a = new float[(int)(seconds * Rate)];
        double phase = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double t = (double)i / Rate, k = t / seconds;
            double f = f0 * Math.Pow(f1 / f0, k);
            phase += 2 * Math.PI * f / Rate;
            a[i] = (float)(amp * Att(t, 0.004) * Dec(t, tau) * (Math.Sin(phase) + harmonic * Math.Sin(3 * phase)));
        }
        return a;
    }

    static float[] Notes(double each, double tau, double amp, params double[] freqs)
    {
        var a = new float[(int)(each * freqs.Length * Rate + tau * 4 * Rate)];
        for (int n = 0; n < freqs.Length; n++)
        {
            int start = (int)(n * each * Rate);
            for (int i = 0; start + i < a.Length; i++)
            {
                double t = (double)i / Rate;
                a[start + i] += (float)(amp * Att(t, 0.003) * Dec(t, tau) * (Sin(freqs[n], t) + 0.25 * Sin(freqs[n] * 2, t)));
            }
        }
        return a;
    }

    static float[] KeyClick(double resonance, double thock, double tau)
    {
        return Make(0.09, t =>
            0.45 * Noise() * Dec(t, 0.0025) +
            0.28 * Sin(resonance, t) * Dec(t, tau) +
            0.30 * Sin(thock, t) * Dec(t, 0.018));
    }

    /// <summary>Sons par défaut, par catégorie (mêmes noms que les GX Mods).</summary>
    public static Dictionary<string, float[]> DefaultSounds() => new()
    {
        ["CLICK"] = Make(0.05, t => 0.5 * Sin(1800, t) * Dec(t, 0.007) + 0.3 * Noise() * Dec(t, 0.003)),
        ["HOVER"] = Make(0.035, t => 0.16 * Sin(2600, t) * Att(t, 0.002) * Dec(t, 0.006)),
        ["HOVER_UP"] = Make(0.035, t => 0.16 * Sin(3200, t) * Att(t, 0.002) * Dec(t, 0.006)),
        ["IMPORTANT_CLICK"] = Make(0.22, t =>
            0.6 * Math.Sin(2 * Math.PI * (140 * t + 1.8 * (1 - Dec(t, 0.03)))) * Dec(t, 0.06) +
            0.28 * Sin(1320, t) * Dec(t, 0.05) + 0.15 * Sin(1980, t) * Dec(t, 0.04)),
        ["TAB_INSERT"] = Sweep(0.17, 420, 980, 0.07, 0.45, 0.15),
        ["TAB_CLOSE"] = Sweep(0.15, 900, 320, 0.06, 0.42, 0.15),
        ["TAB_SLASH"] = Make(0.14, t => 0.35 * Noise() * Att(t, 0.02) * Dec(t, 0.035) + 0.12 * Sin(2400 - 9000 * t, t) * Dec(t, 0.03)),
        ["SWITCH_TOGGLE"] = Notes(0.045, 0.02, 0.35, 1200, 1600),
        ["FEATURE_SWITCH_ON"] = Notes(0.07, 0.035, 0.35, 660, 990),
        ["FEATURE_SWITCH_OFF"] = Notes(0.07, 0.035, 0.35, 990, 660),
        ["LIMITER_ON"] = Sweep(0.2, 330, 660, 0.09, 0.4, 0.3),
        ["LIMITER_OFF"] = Sweep(0.2, 660, 330, 0.09, 0.4, 0.3),
        ["LEVEL_UPGRADE"] = Notes(0.075, 0.09, 0.3, 523.25, 659.25, 783.99, 1046.5),
    };

    public static Dictionary<string, float[][]> DefaultKeys() => new()
    {
        ["TYPING_LETTER"] = new[] { KeyClick(1750, 190, 0.010), KeyClick(1980, 205, 0.009), KeyClick(2210, 175, 0.011) },
        ["TYPING_SPACE"] = new[] { KeyClick(1150, 120, 0.016) },
        ["TYPING_ENTER"] = new[] { KeyClick(1400, 100, 0.02) },
        ["TYPING_BACKSPACE"] = new[] { KeyClick(1500, 160, 0.012) },
    };

    // ───────── Musique d'ambiance par défaut : 4 couches de 8 mesures, en boucle parfaite ─────────

    const int MRate = 22050;
    static double Midi(int m) => 440 * Math.Pow(2, (m - 69) / 12.0);

    /// <summary>Couches : nappe, basse, arpège, rythme (de la plus calme à la plus intense).</summary>
    public static float[][] DefaultMusic()
    {
        const double bpm = 84, beat = 60 / bpm;
        const int beats = 32;
        int n = (int)(beats * beat * MRate);
        // La mineur – Fa – Do – Sol, deux mesures chacun
        int[][] chords = { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 60, 64, 67 }, new[] { 55, 59, 62 } };
        var layers = new float[4][];
        for (int l = 0; l < 4; l++) layers[l] = new float[n];

        void Add(float[] buf, int at, double value) => buf[((at % n) + n) % n] += (float)value;

        for (int c = 0; c < 4; c++)
        {
            int start = (int)(c * 8 * beat * MRate);
            int len = (int)(8 * beat * MRate);
            // Nappe : notes légèrement désaccordées, attaque lente, se fond dans l'accord suivant
            for (int i = 0; i < len + MRate * 2; i++)
            {
                double t = (double)i / MRate;
                double env = Math.Min(1, t / 1.6) * (i < len ? 1 : Math.Max(0, 1 - (i - len) / (2.0 * MRate)));
                double v = 0;
                foreach (var m in chords[c])
                {
                    double f = Midi(m);
                    v += Math.Sin(2 * Math.PI * f * t) + Math.Sin(2 * Math.PI * f * 1.004 * t) + 0.3 * Math.Sin(2 * Math.PI * f * 2 * t);
                }
                Add(layers[0], start + i, 0.055 * env * v * (0.85 + 0.15 * Math.Sin(2 * Math.PI * 0.25 * t)));
            }
            // Basse : temps 1 et 3, et le « et » du 4
            for (int b = 0; b < 8; b++)
            {
                foreach (var off in b % 4 == 3 ? new[] { 0.0, 0.5 } : b % 2 == 0 ? new[] { 0.0 } : Array.Empty<double>())
                {
                    int at = start + (int)((b + off) * beat * MRate);
                    double f = Midi(chords[c][0] - 12);
                    for (int i = 0; i < MRate; i++)
                    {
                        double t = (double)i / MRate;
                        Add(layers[1], at + i, 0.32 * Math.Min(1, t / 0.01) * Math.Exp(-t / 0.35) * (Math.Sin(2 * Math.PI * f * t) + 0.35 * Math.Sin(4 * Math.PI * f * t)));
                    }
                }
            }
            // Arpège en croches, deux octaves plus haut, avec écho
            for (int e = 0; e < 16; e++)
            {
                int at = start + (int)(e * beat / 2 * MRate);
                int m = chords[c][e % 3] + (e % 6 < 3 ? 12 : 24);
                double f = Midi(m);
                for (int i = 0; i < MRate / 2; i++)
                {
                    double t = (double)i / MRate;
                    double tri = 2 / Math.PI * Math.Asin(Math.Sin(2 * Math.PI * f * t));
                    double v = 0.11 * Math.Min(1, t / 0.004) * Math.Exp(-t / 0.12) * tri;
                    Add(layers[2], at + i, v);
                    Add(layers[2], at + i + (int)(0.75 * beat * MRate), v * 0.35);
                    Add(layers[2], at + i + (int)(1.5 * beat * MRate), v * 0.12);
                }
            }
        }
        // Rythme : grosse caisse (1 et 3), caisse claire (2 et 4), charleston en croches
        uint seed = 777;
        double Rnd() { seed = seed * 1664525 + 1013904223; return (seed >> 8) / 8388608.0 - 1; }
        for (int b = 0; b < beats; b++)
        {
            int at = (int)(b * beat * MRate);
            if (b % 2 == 0)
                for (int i = 0; i < MRate / 3; i++)
                {
                    double t = (double)i / MRate;
                    Add(layers[3], at + i, 0.55 * Math.Exp(-t / 0.12) * Math.Sin(2 * Math.PI * (45 * t + 75 * 0.04 * (1 - Math.Exp(-t / 0.04)))));
                }
            else
                for (int i = 0; i < MRate / 4; i++)
                {
                    double t = (double)i / MRate;
                    Add(layers[3], at + i, 0.18 * Rnd() * Math.Exp(-t / 0.07) + 0.15 * Math.Sin(2 * Math.PI * 190 * t) * Math.Exp(-t / 0.05));
                }
            for (int h = 0; h < 2; h++)
            {
                int hat = at + (int)((h + 0.5) / 2 * beat * MRate);
                double prev = 0;
                for (int i = 0; i < MRate / 20; i++)
                {
                    double t = (double)i / MRate, x = Rnd();
                    Add(layers[3], hat + i, 0.09 * (x - prev) * Math.Exp(-t / 0.015));
                    prev = x;
                }
            }
        }
        // Douce saturation pour éviter toute saturation numérique
        foreach (var layer in layers)
            for (int i = 0; i < layer.Length; i++) layer[i] = (float)Math.Tanh(layer[i] * 1.2) * 0.85f;
        return layers;
    }

    public static int MusicRate => MRate;
}

/// <summary>
/// Sons de l'interface et du clavier (comme les « Browser sounds » et « Keyboard sounds » d'Opera GX).
/// Un GX Mod activé peut remplacer chaque son.
/// </summary>
public static class GxSounds
{
    const string Version = "1";
    static string Folder => Path.Combine(Settings.Folder, "gx", "sounds");
    static readonly Dictionary<string, List<string>> Defaults = new();
    static readonly Dictionary<string, MediaPlayer[]> Players = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, int> Turn = new();
    static readonly Dictionary<string, DateTime> LastPlayed = new();
    static bool _ready;

    /// <summary>Prépare les sons par défaut (fabriqués une fois, en arrière-plan).</summary>
    public static async Task InitAsync()
    {
        await Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var stamp = Path.Combine(Folder, "version.txt");
                bool fresh = !File.Exists(stamp) || File.ReadAllText(stamp) != Version;
                foreach (var (key, samples) in Synth.DefaultSounds())
                {
                    var file = Path.Combine(Folder, key.ToLowerInvariant() + ".wav");
                    if (fresh || !File.Exists(file)) File.WriteAllBytes(file, Synth.Wav(samples));
                    Defaults[key] = new() { file };
                }
                foreach (var (key, variants) in Synth.DefaultKeys())
                {
                    var list = new List<string>();
                    for (int i = 0; i < variants.Length; i++)
                    {
                        var file = Path.Combine(Folder, $"{key.ToLowerInvariant()}_{i + 1}.wav");
                        if (fresh || !File.Exists(file)) File.WriteAllBytes(file, Synth.Wav(variants[i]));
                        list.Add(file);
                    }
                    Defaults[key] = list;
                }
                File.WriteAllText(stamp, Version);
            }
            catch { }
        });
        _ready = true;
    }

    /// <summary>Joue un son de l'interface (CLICK, HOVER, TAB_INSERT, TAB_CLOSE…).</summary>
    public static void Play(string kind)
    {
        if (!_ready || !App.Settings.BrowserSounds) return;
        PlayAny(kind, "browser_sounds");
    }

    /// <summary>Joue un son du clavier (TYPING_LETTER, TYPING_SPACE, TYPING_ENTER, TYPING_BACKSPACE).</summary>
    public static void Key(string kind)
    {
        if (!_ready || !App.Settings.KeyboardSounds) return;
        PlayAny(kind, "keyboard_sounds");
    }

    static void PlayAny(string kind, string section)
    {
        // Pas de rafale de sons identiques (survol rapide de plusieurs boutons…)
        var now = DateTime.UtcNow;
        int minGap = kind.StartsWith("HOVER") ? 60 : 25;
        if (LastPlayed.TryGetValue(kind, out var last) && (now - last).TotalMilliseconds < minGap) return;
        LastPlayed[kind] = now;

        var files = GxMods.SoundFiles(section, kind) ?? (Defaults.TryGetValue(kind, out var d) ? d : null);
        if (files == null || files.Count == 0) return;
        // Les sons d'une liste sont joués à tour de rôle ; une entrée vide = pas de son
        Turn.TryGetValue(kind, out int i);
        Turn[kind] = i + 1;
        var file = files[i % files.Count];
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;

        try
        {
            if (!Players.TryGetValue(file, out var pool))
            {
                pool = new MediaPlayer[3];
                for (int p = 0; p < pool.Length; p++)
                {
                    pool[p] = new MediaPlayer();
                    pool[p].Open(new Uri(file));
                }
                Players[file] = pool;
            }
            var player = pool[i % pool.Length];
            player.Volume = Math.Clamp(Math.Clamp(App.Settings.SoundVolume, 0, 1) * (kind.StartsWith("HOVER") ? 0.6 : 1)
                                       * CategoryVolume(kind), 0, 1);
            player.Position = TimeSpan.Zero;
            player.Play();
        }
        catch { }
    }

    /// <summary>Familles de sons réglables une à une, comme la page « Sons du navigateur » d'Opera GX.</summary>
    public static readonly (string Id, string Name, string Hint)[] Categories =
    {
        ("click", "Clics", "Boutons et liens de l'interface"),
        ("hover", "Survol", "Passage de la souris sur un bouton"),
        ("tabs", "Onglets", "Ouvrir, fermer et changer d'onglet"),
        ("switch", "Interrupteurs", "Activer ou couper une option"),
        ("limiter", "Limiteurs", "GX Control : RAM, processeur, réseau"),
        ("typing", "Frappe", "Sons du clavier"),
    };

    public static string CategoryOf(string kind) =>
        kind.StartsWith("HOVER") ? "hover"
        : kind.StartsWith("TAB_") ? "tabs"
        : kind.StartsWith("TYPING") ? "typing"
        : kind.Contains("SWITCH") ? "switch"
        : kind.StartsWith("LIMITER") || kind.StartsWith("LEVEL") ? "limiter"
        : "click";

    static double CategoryVolume(string kind) =>
        App.Settings.SoundCategoryVolumes.TryGetValue(CategoryOf(kind), out var v) ? Math.Clamp(v, 0, 2) : 1;

    /// <summary>Un mod a changé : les sons seront rechargés depuis leurs nouveaux fichiers.</summary>
    public static void Reset()
    {
        foreach (var pool in Players.Values) foreach (var p in pool) { try { p.Close(); } catch { } }
        Players.Clear();
    }
}

/// <summary>
/// Musique d'ambiance adaptative (« Background Music » d'Opera GX) : plusieurs pistes jouent ensemble ;
/// les plus intenses montent quand on clique et tape, et redescendent quand on lit.
/// </summary>
public static class BackgroundMusic
{
    const string Version = "1";
    static string Folder => Path.Combine(Settings.Folder, "gx", "music");
    static readonly List<MediaPlayer> Layers = new();
    static readonly List<double> Volumes = new();
    static DispatcherTimer? _timer;
    static double _activity, _master;
    static bool _generating;
    static List<string> _tracks = new();

    /// <summary>Renvoie true quand la musique doit se taire (une page joue du son, Plume est en arrière-plan…).</summary>
    public static Func<bool>? ShouldDuck;

    /// <summary>Activité de l'utilisateur (clic, frappe) : fait monter l'intensité.</summary>
    public static void Bump(double amount) => _activity = Math.Min(1, _activity + amount);

    /// <summary>Démarre, arrête ou recharge la musique selon les réglages et les mods.</summary>
    public static async void Apply()
    {
        if (!App.Settings.BackgroundMusic) { Stop(); return; }
        var tracks = GxMods.MusicTracks();
        if (tracks.Count == 0) tracks = await DefaultTracksAsync();
        if (tracks.Count == 0 || !App.Settings.BackgroundMusic) return;
        if (Layers.Count > 0 && tracks.SequenceEqual(_tracks)) return;

        Stop();
        _tracks = tracks;
        foreach (var file in tracks)
        {
            var p = new MediaPlayer { Volume = 0 };
            bool first = Layers.Count == 0;
            // La première couche relance toutes les autres : elles restent calées ensemble, boucle après boucle
            p.MediaEnded += (_, _) =>
            {
                if (first) foreach (var layer in Layers) { layer.Position = TimeSpan.Zero; layer.Play(); }
                else if (Layers.Count > 0 && Layers[0].NaturalDuration.HasTimeSpan && p.NaturalDuration.HasTimeSpan &&
                         p.NaturalDuration.TimeSpan > Layers[0].NaturalDuration.TimeSpan)
                { p.Position = TimeSpan.Zero; p.Play(); } // piste plus longue que la première : boucle seule
            };
            p.Open(new Uri(file));
            p.Play();
            Layers.Add(p);
            Volumes.Add(0);
        }
        _master = 0;
        _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Tick(), Application.Current.Dispatcher);
        _timer.Start();
    }

    static void Tick()
    {
        if (Layers.Count == 0) return;
        _activity *= 0.975;
        bool duck = ShouldDuck?.Invoke() == true;
        double targetMaster = duck ? 0 : Math.Clamp(App.Settings.BackgroundMusicVolume, 0, 1);
        _master += (targetMaster - _master) * 0.12;
        int count = Layers.Count;
        for (int i = 0; i < count; i++)
        {
            // Couche 0 toujours présente ; les suivantes entrent avec l'activité
            double target = i == 0 ? 1 : Math.Clamp(_activity * count - (i - 1) + 0.15, 0, 1);
            Volumes[i] += (target - Volumes[i]) * (target > Volumes[i] ? 0.25 : 0.04);
            Layers[i].Volume = Volumes[i] * _master;
        }
    }

    public static void Stop()
    {
        _timer?.Stop();
        foreach (var p in Layers) { try { p.Stop(); p.Close(); } catch { } }
        Layers.Clear();
        Volumes.Clear();
        _tracks = new();
    }

    static async Task<List<string>> DefaultTracksAsync()
    {
        var files = Enumerable.Range(1, 4).Select(i => Path.Combine(Folder, $"layer_{i}.wav")).ToList();
        var stamp = Path.Combine(Folder, "version.txt");
        if (files.All(File.Exists) && File.Exists(stamp) && File.ReadAllText(stamp) == Version) return files;
        if (_generating) return new();
        _generating = true;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Folder);
                var layers = Synth.DefaultMusic();
                for (int i = 0; i < layers.Length; i++) File.WriteAllBytes(files[i], Synth.Wav(layers[i], Synth.MusicRate));
                File.WriteAllText(stamp, Version);
            });
            return files;
        }
        catch { return new(); }
        finally { _generating = false; }
    }
}
