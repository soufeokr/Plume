using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace Plume;

/// <summary>
/// Spotify : connexion PKCE avec TON identifiant client (Spotify impose un compte Premium pour créer l'app).
/// Import : playlists, titres likés, artistes suivis. Lecture : Web Playback SDK (compte Premium).
/// Depuis février 2026, le contenu des playlists que tu ne possèdes pas n'est plus lisible par l'API.
/// </summary>
public sealed class SpotifyProvider : MusicProvider
{
    /// <summary>Adresse de redirection à enregistrer telle quelle dans le tableau de bord Spotify.</summary>
    public const int Port = 53682;
    public static string RedirectUri => $"http://127.0.0.1:{Port}/callback";

    const string Scopes = "streaming user-read-email user-read-private user-read-playback-state " +
                          "user-modify-playback-state user-library-read playlist-read-private " +
                          "playlist-read-collaborative user-follow-read";

    readonly SemaphoreSlim _tokenLock = new(1, 1);

    string ClientId => MusicAuth.Get("spotify.clientId");

    public override string Key => "spotify";
    public override string Name => "Spotify";
    public override bool HasKeys => ClientId != "";
    public override bool IsConnected => MusicAuth.Get("spotify.refresh") != "";
    public override string Account => MusicAuth.Get("spotify.account");

    public override void SaveKeys(IReadOnlyDictionary<string, string> values)
    {
        if (values.TryGetValue("clientId", out var id)) MusicAuth.Set("spotify.clientId", id.Trim());
    }

    public override async Task ConnectAsync(string? input, CancellationToken ct)
    {
        if (!HasKeys) throw new MusicException("Colle d'abord l'identifiant client (Client ID) de ton app Spotify.");

        var (verifier, challenge) = OAuthTools.Pkce();
        var state = OAuthTools.RandomState();
        var listener = OAuthTools.Listen(Port);
        try
        {
            OAuthTools.OpenBrowser("https://accounts.spotify.com/authorize?" + OAuthTools.Query(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["response_type"] = "code",
                ["redirect_uri"] = RedirectUri,
                ["scope"] = Scopes,
                ["state"] = state,
                ["code_challenge_method"] = "S256",
                ["code_challenge"] = challenge,
            }));

            var result = await OAuthTools.WaitForCallbackAsync(listener, state, ct);
            if (result.TryGetValue("error", out var error))
                throw new MusicException("Spotify a refusé la connexion (" + error + ").");

            using var doc = await MusicHttp.PostFormAsync("https://accounts.spotify.com/api/token", new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = result["code"],
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId,
                ["code_verifier"] = verifier,
            }, ct);
            StoreTokens(doc.RootElement);
        }
        catch (MusicApiException e) when (e.Status == 400)
        {
            throw new MusicException("Spotify refuse cette connexion : vérifie l'identifiant client et l'adresse de redirection. (" + e.Body + ")");
        }
        finally { listener.Stop(); }

        using var me = await ApiGetAsync("https://api.spotify.com/v1/me", ct);
        MusicAuth.Set("spotify.user", me.RootElement.S("id"));
        MusicAuth.Set("spotify.account", FirstNonEmpty(me.RootElement.S("display_name"), me.RootElement.S("id"), "Compte Spotify"));
    }

    public override void Disconnect()
    {
        MusicAuth.Remove("spotify.", "spotify.clientId");
        MusicLibrary.Delete("spotify");
    }

    // ───────── Jetons ─────────

    void StoreTokens(JsonElement root)
    {
        MusicAuth.Set("spotify.access", root.S("access_token"));
        MusicAuth.Set("spotify.exp", (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, root.I("expires_in"))).ToString());
        var refresh = root.S("refresh_token");
        if (refresh != "") MusicAuth.Set("spotify.refresh", refresh);
    }

    /// <summary>Jeton d'accès valide (renouvelé tout seul). Utilisé aussi par le lecteur.</summary>
    public async Task<string> TokenAsync(CancellationToken ct, bool force = false)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            long.TryParse(MusicAuth.Get("spotify.exp"), out var expires);
            var access = MusicAuth.Get("spotify.access");
            if (!force && access != "" && expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60) return access;

            var refresh = MusicAuth.Get("spotify.refresh");
            if (refresh == "") throw new MusicAuthException("Spotify : reconnecte-toi.");
            try
            {
                using var doc = await MusicHttp.PostFormAsync("https://accounts.spotify.com/api/token", new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refresh,
                    ["client_id"] = ClientId,
                }, ct);
                StoreTokens(doc.RootElement);
            }
            catch (MusicApiException e) when (e.Status is 400 or 401)
            {
                MusicAuth.Set("spotify.refresh", "");
                throw new MusicAuthException("Spotify : la connexion a expiré, reconnecte-toi.");
            }
            return MusicAuth.Get("spotify.access");
        }
        finally { _tokenLock.Release(); }
    }

    async Task<JsonDocument> ApiGetAsync(string url, CancellationToken ct)
    {
        try { return await MusicHttp.GetAsync(url, await TokenAsync(ct), ct); }
        catch (MusicAuthException) { return await MusicHttp.GetAsync(url, await TokenAsync(ct, force: true), ct); }
    }

    // ───────── Import ─────────

    public override async Task<MusicLibrary> SyncAsync(IProgress<string> progress, CancellationToken ct)
    {
        var lib = new MusicLibrary { Account = Account, SyncedAt = DateTime.Now };
        var me = MusicAuth.Get("spotify.user");

        progress.Report("Spotify : playlists…");
        for (string? next = "https://api.spotify.com/v1/me/playlists?limit=50"; next != null;)
        {
            using var doc = await ApiGetAsync(next, ct);
            var root = doc.RootElement;
            foreach (var p in root.Items("items"))
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                int count = p.I("items", "total");
                if (count == 0) count = p.I("tracks", "total");
                lib.Playlists.Add(new MusicPlaylist
                {
                    Id = p.S("id"),
                    Name = p.S("name"),
                    Count = count,
                    Cover = SmallImage(p),
                    Owner = FirstNonEmpty(p.S("owner", "display_name"), p.S("owner", "id")),
                    Url = p.S("external_urls", "spotify"),
                    // Depuis février 2026 : seules tes propres playlists livrent leurs titres
                    Readable = p.S("owner", "id") == me || p.B("collaborative"),
                });
            }
            next = NextUrl(root);
        }
        if (lib.Playlists.Any(p => !p.Readable))
            lib.Notes.Add("Spotify ne donne plus accès au contenu des playlists que tu ne possèdes pas : elles sont listées mais grisées.");

        progress.Report("Spotify : titres likés…");
        const int likedCap = 3000;
        for (string? next = "https://api.spotify.com/v1/me/tracks?limit=50"; next != null && lib.Liked.Count < likedCap;)
        {
            using var doc = await ApiGetAsync(next, ct);
            foreach (var item in doc.RootElement.Items("items"))
            {
                var track = item.TryGet(out var t, "track") ? ToTrack(t) : null;
                if (track != null) lib.Liked.Add(track);
            }
            progress.Report($"Spotify : titres likés ({lib.Liked.Count})…");
            next = NextUrl(doc.RootElement);
        }
        if (lib.Liked.Count >= likedCap)
            lib.Notes.Add($"Seuls les {likedCap} titres likés les plus récents sont importés.");

        progress.Report("Spotify : artistes suivis…");
        for (string? next = "https://api.spotify.com/v1/me/following?type=artist&limit=50"; next != null;)
        {
            using var doc = await ApiGetAsync(next, ct);
            foreach (var a in doc.RootElement.Items("artists", "items"))
                lib.Artists.Add(new MusicArtist
                {
                    Id = a.S("id"),
                    Name = a.S("name"),
                    Image = SmallImage(a),
                    Url = a.S("external_urls", "spotify"),
                });
            next = doc.RootElement.S("artists", "next") is { Length: > 0 } n ? n : null;
        }
        return lib;
    }

    public override async Task<List<MusicTrack>> PlaylistTracksAsync(MusicPlaylist playlist, CancellationToken ct)
    {
        if (!playlist.Readable)
            throw new MusicException("Spotify ne permet plus de lire les playlists que tu ne possèdes pas (limite de son API).");

        var tracks = new List<MusicTrack>();
        for (string? next = $"https://api.spotify.com/v1/playlists/{Uri.EscapeDataString(playlist.Id)}/items?limit=100&additional_types=track";
             next != null && tracks.Count < 2000;)
        {
            using var doc = await ApiGetAsync(next, ct);
            foreach (var item in doc.RootElement.Items("items"))
            {
                // Le titre se trouve sous « item » (nouvelle API) ou « track » (ancienne)
                if (item.TryGet(out var t, "item") || item.TryGet(out t, "track"))
                {
                    var track = ToTrack(t);
                    if (track != null) tracks.Add(track);
                }
            }
            next = NextUrl(doc.RootElement);
        }
        return tracks;
    }

    // ───────── Commandes du lecteur (le son sort du lecteur Plume, appareil « Plume Music ») ─────────

    /// <summary>Fait de l'appareil « Plume Music » l'appareil de lecture.</summary>
    public async Task TransferAsync(string deviceId, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var _ = await PlayerCallAsync(HttpMethod.Put, "https://api.spotify.com/v1/me/player",
                    new { device_ids = new[] { deviceId }, play = false }, ct);
                return;
            }
            catch (MusicApiException e) when (e.Status == 404 && attempt < 2)
            {
                await Task.Delay(1200, ct); // l'appareil vient d'être créé : Spotify met un instant à le connaître
            }
        }
    }

    public async Task PlayAsync(string deviceId, IReadOnlyList<string> uris, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var _ = await PlayerCallAsync(HttpMethod.Put,
                    "https://api.spotify.com/v1/me/player/play?device_id=" + Uri.EscapeDataString(deviceId),
                    new { uris }, ct);
                return;
            }
            catch (MusicApiException e) when (e.Status == 404 && attempt < 2)
            {
                await Task.Delay(1200, ct);
            }
        }
    }

    async Task<JsonDocument> PlayerCallAsync(HttpMethod method, string url, object body, CancellationToken ct)
    {
        try
        {
            try { return await MusicHttp.SendJsonAsync(method, url, await TokenAsync(ct), body, ct); }
            catch (MusicAuthException) { return await MusicHttp.SendJsonAsync(method, url, await TokenAsync(ct, force: true), body, ct); }
        }
        catch (MusicApiException e) when (e.Status == 403)
        {
            throw new MusicException("Spotify : la lecture demande un compte Premium. (" + e.Body + ")");
        }
    }

    // ───────── Conversion ─────────

    static string? NextUrl(JsonElement root) => root.S("next") is { Length: > 0 } n ? n : null;

    /// <summary>La plus petite image (Spotify les trie de la plus grande à la plus petite).</summary>
    static string SmallImage(JsonElement e, params string[] path)
    {
        if (path.Length == 0) path = new[] { "images" };
        var url = "";
        foreach (var image in e.Items(path))
        {
            var u = image.S("url");
            if (u != "") url = u;
        }
        return url;
    }

    static MusicTrack? ToTrack(JsonElement t)
    {
        if (t.ValueKind != JsonValueKind.Object) return null;
        var uri = t.S("uri");
        if (!uri.StartsWith("spotify:track:") || t.B("is_local")) return null; // ignore épisodes de podcast et fichiers locaux
        return new MusicTrack
        {
            Service = "spotify",
            Id = uri,
            Title = t.S("name"),
            Artist = string.Join(", ", t.Items("artists").Select(a => a.S("name")).Where(n => n != "")),
            Album = t.S("album", "name"),
            DurationSec = t.I("duration_ms") / 1000,
            Cover = SmallImage(t, "album", "images"),
        };
    }
}
