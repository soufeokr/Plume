using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Le lecteur de Plume Music : une file d'attente et UN seul petit WebView2 qui charge une page locale de
/// quelques Ko (music-player.html) au lieu des sites complets de YouTube, Spotify ou Deezer. Il n'est créé
/// qu'à la première lecture et se ferme avec « Arrêter ».
///   YouTube : lecteur officiel IFrame (la vidéo reste visible, comme l'exigent les règles de l'API YouTube).
///   Spotify : Web Playback SDK (compte Premium), commandé par l'API Spotify.
///   Deezer  : extraits de 30 s (seul son que Deezer fournit officiellement).
/// </summary>
public sealed class MusicPlayer
{
    const string PageHost = "plume.music";

    readonly MusicProviders _providers;
    readonly Border _slot;
    readonly Random _random = new();

    WebView2? _view;
    CoreWebView2? _core;
    Task? _init;
    TaskCompletionSource? _pageReady;
    TaskCompletionSource<string>? _spotifyReady;
    string _spotifyDevice = "";
    int _generation;          // chaque nouvelle lecture invalide les précédentes encore en attente
    int _errorsInRow;
    int _spotifyWindowEnd;

    public List<MusicTrack> Queue { get; private set; } = new();
    public int Index { get; private set; } = -1;
    public MusicTrack? Current => Index >= 0 && Index < Queue.Count ? Queue[Index] : null;
    public bool Playing { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public bool Shuffle { get; set; }
    /// <summary>Répétition : 0 = non, 1 = toute la liste, 2 = le titre en cours.</summary>
    public int Repeat { get; set; }
    public double Volume { get; private set; } = Math.Clamp(App.Settings.MusicVolume, 0, 1);

    /// <summary>Titre ou état lecture/pause modifié.</summary>
    public event Action? Changed;

    /// <summary>La position a avancé.</summary>
    public event Action? Progress;

    /// <summary>Message à montrer à l'utilisateur (erreur, limite d'un service…).</summary>
    public event Action<string>? Notice;

    /// <summary>Vrai quand le titre est une vidéo YouTube : son emplacement doit être visible.</summary>
    public event Action<bool>? VideoNeeded;

    public MusicPlayer(MusicProviders providers, Border slot)
    {
        _providers = providers;
        _slot = slot;
    }

    // ───────── Commandes ─────────

    public async Task PlayAsync(IReadOnlyList<MusicTrack> tracks, int index)
    {
        if (tracks.Count == 0) return;
        index = Math.Clamp(index, 0, tracks.Count - 1);

        var list = new List<MusicTrack>(tracks);
        if (Shuffle)
        {
            // Le titre choisi passe en premier, le reste est mélangé
            var first = list[index];
            list.RemoveAt(index);
            list = list.OrderBy(_ => _random.Next()).ToList();
            list.Insert(0, first);
            index = 0;
        }
        Queue = list;
        Index = index;
        _errorsInRow = 0;
        await StartCurrentAsync();
    }

    /// <summary>Saute à un titre de la file d'attente actuelle, sans la remélanger.</summary>
    public async Task JumpAsync(int index)
    {
        if (index < 0 || index >= Queue.Count) return;
        Index = index;
        _errorsInRow = 0;
        await StartCurrentAsync();
    }

    public async Task NextAsync(bool automatic = false)
    {
        if (Queue.Count == 0) return;
        if (automatic && Repeat == 2 && _errorsInRow == 0) { await StartCurrentAsync(); return; }
        if (Index + 1 >= Queue.Count)
        {
            if (automatic && Repeat != 1) { Playing = false; Changed?.Invoke(); return; }
            Index = 0;
        }
        else Index++;
        await StartCurrentAsync();
    }

    public async Task PreviousAsync()
    {
        if (Queue.Count == 0) return;
        if (Position > 4) { Seek(0); return; }
        Index = Math.Max(0, Index - 1);
        await StartCurrentAsync();
    }

    public void TogglePause() => Post(new { cmd = "toggle" });

    public void Seek(double seconds)
    {
        Position = seconds;
        Post(new { cmd = "seek", sec = seconds });
    }

    public void SetVolume(double volume)
    {
        Volume = Math.Clamp(volume, 0, 1);
        App.Settings.MusicVolume = Volume;
        Post(new { cmd = "volume", v = Volume });
    }

    /// <summary>Arrête tout et ferme le lecteur : la mémoire est rendue.</summary>
    public void Shutdown()
    {
        _generation++;
        Post(new { cmd = "stop" });
        _init = null;
        _spotifyDevice = "";
        _spotifyReady = null;
        try
        {
            _slot.Child = null;
            _view?.Dispose();
        }
        catch { }
        _view = null;
        _core = null;

        Queue = new List<MusicTrack>();
        Index = -1;
        Playing = false;
        Position = Duration = 0;
        VideoNeeded?.Invoke(false);
        Changed?.Invoke();
    }

    // ───────── Lecture ─────────

    async Task StartCurrentAsync()
    {
        int generation = ++_generation;
        var track = Current;
        if (track == null) return;

        Position = 0;
        Duration = track.DurationSec;
        Playing = false;
        VideoNeeded?.Invoke(track.Service == "youtube");
        Changed?.Invoke();

        try
        {
            await EnsureViewAsync();
            if (generation != _generation) return;

            switch (track.Service)
            {
                case "youtube":
                    Post(new { cmd = "yt", id = track.Id, vol = Volume });
                    break;

                case "deezer":
                    var url = await DeezerProvider.PreviewUrlAsync(track.Id, CancellationToken.None);
                    if (generation != _generation) return;
                    if (url == "") throw new MusicException("Deezer ne fournit pas d'extrait pour « " + track.Title + " ».");
                    Post(new { cmd = "audio", url, vol = Volume });
                    break;

                case "spotify":
                    await StartSpotifyAsync(generation);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            Notice?.Invoke(ex.Message);
            // Un titre injouable ne doit pas arrêter la musique (mais pas de boucle sans fin)
            if (ex is not MusicAuthException && ++_errorsInRow < 4) await SkipAsync(generation);
        }
    }

    async Task SkipAsync(int generation)
    {
        await Task.Delay(900);
        if (generation == _generation) await NextAsync(automatic: true);
    }

    async Task StartSpotifyAsync(int generation)
    {
        var spotify = _providers.Spotify;
        if (!spotify.IsConnected) throw new MusicAuthException("Spotify : connecte-toi d'abord.");

        if (_spotifyDevice == "")
        {
            _spotifyReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(new { cmd = "sp_init", vol = Volume });
            var done = await Task.WhenAny(_spotifyReady.Task, Task.Delay(20000));
            if (done != _spotifyReady.Task)
                throw new MusicException("Le lecteur Spotify ne démarre pas : compte Premium requis, ou protection DRM (Widevine) indisponible dans ce navigateur.");
            _spotifyDevice = await _spotifyReady.Task;
            if (generation != _generation) return;
            await spotify.TransferAsync(_spotifyDevice, CancellationToken.None);
        }
        if (generation != _generation) return;

        Post(new { cmd = "sp_mode" });

        // Spotify enchaîne seul jusqu'à 100 titres ; la suite est envoyée quand la liste se termine
        var uris = new List<string>();
        for (int i = Index; i < Queue.Count && uris.Count < 100; i++)
            if (Queue[i].Service == "spotify") uris.Add(Queue[i].Id);
        _spotifyWindowEnd = Index + uris.Count - 1;
        await spotify.PlayAsync(_spotifyDevice, uris, CancellationToken.None);
    }

    // ───────── Le WebView2 du lecteur ─────────

    Task EnsureViewAsync() => _init ??= InitAsync();

    async Task InitAsync()
    {
        try
        {
            _pageReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
            _slot.Child = _view;

            var folder = WritePage();
            // Son de lecture sans clic dans la page : la lecture est lancée depuis Plume, pas depuis la page.
            // Environnement séparé de celui des onglets pour que cette option n'autorise pas la lecture
            // automatique des sites visités.
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings.Folder, "MusicData"), options);
            await _view.EnsureCoreWebView2Async(env);

            var core = _view.CoreWebView2;
            _core = core;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.WebMessageReceived += (_, e) =>
            {
                var message = e.TryGetWebMessageAsString();
                if (message != null) OnMessage(message);
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://" + PageHost + "/")) e.Cancel = true;
            };

            // La page est servie sous une vraie adresse https : YouTube y lit l'origine (Referer)
            core.SetVirtualHostNameToFolderMapping(PageHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Navigate("https://" + PageHost + "/player.html");

            var done = await Task.WhenAny(_pageReady.Task, Task.Delay(15000));
            if (done != _pageReady.Task) throw new MusicException("Le lecteur n'a pas pu démarrer.");
        }
        catch
        {
            _init = null;
            try { _slot.Child = null; _view?.Dispose(); } catch { }
            _view = null;
            _core = null;
            throw;
        }
    }

    /// <summary>Écrit la page du lecteur (intégrée à Plume.exe) dans %AppData%\Plume\music\web.</summary>
    static string WritePage()
    {
        var dir = Path.Combine(Settings.Folder, "music", "web");
        Directory.CreateDirectory(dir);
        using var stream = typeof(MusicPlayer).Assembly.GetManifestResourceStream("Plume.music-player.html")
                           ?? throw new MusicException("Page du lecteur introuvable dans Plume.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var html = reader.ReadToEnd();
        var path = Path.Combine(dir, "player.html");
        if (!File.Exists(path) || File.ReadAllText(path) != html)
            File.WriteAllText(path, html, new UTF8Encoding(false));
        return dir;
    }

    void Post(object message)
    {
        try { _core?.PostWebMessageAsString(JsonSerializer.Serialize(message)); }
        catch { }
    }

    // ───────── Messages de la page ─────────

    void OnMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (root.S("ev"))
            {
                case "ready":
                    _pageReady?.TrySetResult();
                    break;

                case "state":
                    Playing = root.B("playing");
                    var uri = root.S("uri");
                    if (uri != "" && Current?.Service == "spotify" && Current.Id != uri)
                    {
                        // Spotify est passé tout seul au titre suivant
                        int i = Queue.FindIndex(Math.Max(0, Index), t => t.Id == uri);
                        if (i >= 0)
                        {
                            Index = i;
                            Position = 0;
                            Duration = Queue[i].DurationSec;
                        }
                    }
                    if (Playing) _errorsInRow = 0;
                    Changed?.Invoke();
                    break;

                case "time":
                    Position = root.D("pos");
                    var duration = root.D("dur");
                    if (duration > 0) Duration = duration;
                    Progress?.Invoke();
                    break;

                case "ended":
                    _ = HandleEndedAsync();
                    break;

                case "error":
                    Notice?.Invoke(root.S("msg"));
                    if (Current?.Service == "youtube" && ++_errorsInRow < 4) _ = SkipAsync(_generation);
                    break;

                case "token":
                    _ = ProvideSpotifyTokenAsync();
                    break;

                case "sp_ready":
                    _spotifyReady?.TrySetResult(root.S("device"));
                    break;
            }
        }
        catch { /* message illisible : ignoré */ }
    }

    async Task HandleEndedAsync()
    {
        var current = Current;
        if (current == null) return;

        if (current.Service == "spotify")
        {
            if (Index >= _spotifyWindowEnd && Index + 1 < Queue.Count)
            {
                Index++;
                await StartCurrentAsync();
            }
            else
            {
                Playing = false;
                Changed?.Invoke();
            }
            return;
        }
        await NextAsync(automatic: true);
    }

    async Task ProvideSpotifyTokenAsync()
    {
        try
        {
            var token = await _providers.Spotify.TokenAsync(CancellationToken.None);
            Post(new { cmd = "token", token });
        }
        catch (Exception ex) { Notice?.Invoke(ex.Message); }
    }
}
