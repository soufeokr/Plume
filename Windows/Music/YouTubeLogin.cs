using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Plume;

// Connexion directe : la session web de Plume (celle où tu es connecté à YouTube Music) sert à lire ta
// bibliothèque, sans clé d'application. Voir YtmClient pour les réserves (interface interne, non officielle).
public sealed partial class YouTubeProvider
{
    /// <summary>Connecté par le navigateur (sans clés) plutôt que par l'API officielle.</summary>
    public bool LoginMode => MusicAuth.Get("youtube.mode") == "login";

    public override string? BrowserLoginUrl => "https://music.youtube.com/";
    public override Task<bool> HasBrowserSessionAsync() => YtmClient.IsLoggedInAsync();

    /// <summary>Attend que la session web contienne une connexion Google (jusqu'à 5 minutes), puis l'enregistre.</summary>
    async Task ConnectWithBrowserAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (!await YtmClient.IsLoggedInAsync())
        {
            if (DateTime.UtcNow > deadline)
                throw new MusicException("Connexion non terminée : connecte-toi sur YouTube Music dans l'onglet ouvert, puis réessaie.");
            await Task.Delay(2000, ct);
        }

        MusicAuth.Remove("google.", "google.clientId", "google.clientSecret"); // la connexion par le navigateur remplace l'API
        MusicAuth.Set("youtube.mode", "login");
        MusicAuth.Set("youtube.account", "Compte Google");
        try
        {
            var client = await YtmClient.CreateAsync(ct);
            var name = await client.AccountNameAsync(ct);
            if (name != "") MusicAuth.Set("youtube.account", name);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* le nom est facultatif */ }
    }

    async Task<MusicLibrary> SyncFromBrowserAsync(IProgress<string> progress, CancellationToken ct)
    {
        var client = await YtmClient.CreateAsync(ct);
        var lib = new MusicLibrary { Account = Account, SyncedAt = DateTime.Now };

        progress.Report("YouTube Music : playlists…");
        var playlistIds = new HashSet<string>();
        bool first = true;
        await foreach (var page in client.BrowseAsync("FEmusic_liked_playlists", ct, maxPages: 40))
        {
            var found = YtmClient.Playlists(page.RootElement);
            if (first && found.Count == 0) YtmClient.Dump("playlists", page);
            first = false;
            foreach (var p in found) if (playlistIds.Add(p.Id)) lib.Playlists.Add(p);
            progress.Report($"YouTube Music : {lib.Playlists.Count} playlists…");
        }

        progress.Report("YouTube Music : titres likés…");
        var trackIds = new HashSet<string>();
        const int maxTracks = 5000;
        foreach (var (browseId, dumpName) in new[] { ("VLLM", "liked"), ("FEmusic_liked_videos", "library-songs") })
        {
            first = true;
            try
            {
                await foreach (var page in client.BrowseAsync(browseId, ct, maxPages: 120))
                {
                    var found = YtmClient.Songs(page.RootElement);
                    if (first && found.Count == 0) YtmClient.Dump(dumpName, page);
                    first = false;
                    foreach (var t in found) if (trackIds.Add(t.Id)) lib.Liked.Add(t);
                    progress.Report($"YouTube Music : {lib.Liked.Count} titres…");
                    if (lib.Liked.Count >= maxTracks) break;
                }
            }
            catch (MusicAuthException) { throw; }
            catch (MusicException e) when (browseId != "VLLM") { lib.Notes.Add("Titres enregistrés non importés : " + e.Message); }
            if (lib.Liked.Count >= maxTracks)
            {
                lib.Notes.Add($"Import limité à {maxTracks} titres.");
                break;
            }
        }

        progress.Report("YouTube Music : artistes…");
        var artistIds = new HashSet<string>();
        foreach (var browseId in new[] { "FEmusic_library_corpus_artists", "FEmusic_library_corpus_track_artists" })
        {
            first = true;
            try
            {
                await foreach (var page in client.BrowseAsync(browseId, ct, maxPages: 40))
                {
                    var found = YtmClient.Artists(page.RootElement);
                    if (first && found.Count == 0 && browseId.EndsWith("_artists")) YtmClient.Dump("artists", page);
                    first = false;
                    foreach (var a in found) if (artistIds.Add(a.Id)) lib.Artists.Add(a);
                }
            }
            catch (MusicAuthException) { throw; }
            catch (MusicException) { /* l'autre page d'artistes servira */ }
            if (lib.Artists.Count > 0) break; // abonnements trouvés : on s'arrête là
        }

        if (lib.Playlists.Count == 0 && lib.Liked.Count == 0 && lib.Artists.Count == 0)
            lib.Notes.Add("Rien n'a été importé. Es-tu bien connecté à YouTube Music ? Si oui, l'interface interne de YouTube a peut-être changé : la réponse brute est gardée dans le dossier Plume\\music (fichiers debug-ytm-*.json) pour la corriger.");
        lib.Notes.Add("Connexion directe : méthode non officielle, elle peut cesser de fonctionner si YouTube change son site.");
        return lib;
    }

    async Task<List<MusicTrack>> PlaylistTracksFromBrowserAsync(MusicPlaylist playlist, CancellationToken ct)
    {
        var client = await YtmClient.CreateAsync(ct);
        var tracks = new List<MusicTrack>();
        var ids = new HashSet<string>();
        bool first = true;
        await foreach (var page in client.BrowseAsync("VL" + playlist.Id, ct, maxPages: 120))
        {
            var found = YtmClient.Songs(page.RootElement);
            if (first && found.Count == 0) YtmClient.Dump("playlist", page);
            first = false;
            foreach (var t in found) if (ids.Add(t.Id)) tracks.Add(t);
            if (tracks.Count >= 5000) break;
        }
        return tracks;
    }
}
