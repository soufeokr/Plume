using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Plume;

/// <summary>
/// YouTube Music : connexion Google (application de bureau) avec TON projet Google Cloud, API officielle
/// YouTube Data v3 en lecture seule. Import : tes playlists, les vidéos que tu as likées et tes abonnements.
/// Les « titres enregistrés » et « artistes de la bibliothèque » de YouTube Music n'existent pas dans l'API officielle.
/// </summary>
public sealed partial class YouTubeProvider : MusicProvider
{
    const string Scope = "https://www.googleapis.com/auth/youtube.readonly";
    const string Api = "https://www.googleapis.com/youtube/v3/";

    readonly SemaphoreSlim _tokenLock = new(1, 1);

    string ClientId => MusicAuth.Get("google.clientId");
    string ClientSecret => MusicAuth.Get("google.clientSecret");

    public override string Key => "youtube";
    public override string Name => "YouTube Music";
    public override bool HasKeys => ClientId != "" && ClientSecret != "";
    public override bool IsConnected => LoginMode || MusicAuth.Get("google.refresh") != "";
    public override string Account => LoginMode ? MusicAuth.Get("youtube.account") : MusicAuth.Get("google.account");

    public override void SaveKeys(IReadOnlyDictionary<string, string> values)
    {
        if (values.TryGetValue("clientId", out var id)) MusicAuth.Set("google.clientId", id.Trim());
        if (values.TryGetValue("clientSecret", out var secret)) MusicAuth.Set("google.clientSecret", secret.Trim());
    }

    public override async Task ConnectAsync(string? input, CancellationToken ct)
    {
        if (input == "login") { await ConnectWithBrowserAsync(ct); return; }
        if (!HasKeys) throw new MusicException("Colle d'abord l'ID client et le code secret de ton projet Google Cloud.");

        var (verifier, challenge) = OAuthTools.Pkce();
        var state = OAuthTools.RandomState();
        var listener = OAuthTools.Listen(0); // Google accepte n'importe quel port libre sur 127.0.0.1
        try
        {
            var redirect = $"http://127.0.0.1:{OAuthTools.PortOf(listener)}/";
            OAuthTools.OpenBrowser("https://accounts.google.com/o/oauth2/v2/auth?" + OAuthTools.Query(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["redirect_uri"] = redirect,
                ["response_type"] = "code",
                ["scope"] = Scope,
                ["state"] = state,
                ["code_challenge_method"] = "S256",
                ["code_challenge"] = challenge,
                ["access_type"] = "offline",
                ["prompt"] = "consent",
            }));

            var result = await OAuthTools.WaitForCallbackAsync(listener, state, ct);
            if (result.TryGetValue("error", out var error))
                throw new MusicException("Google a refusé la connexion (" + error + ").");

            using var doc = await MusicHttp.PostFormAsync("https://oauth2.googleapis.com/token", new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["client_secret"] = ClientSecret,
                ["code"] = result["code"],
                ["code_verifier"] = verifier,
                ["redirect_uri"] = redirect,
                ["grant_type"] = "authorization_code",
            }, ct);
            StoreTokens(doc.RootElement);
        }
        catch (MusicApiException e) when (e.Status is 400 or 401)
        {
            throw new MusicException("Google refuse cette connexion : vérifie l'ID client et le code secret. (" + e.Body + ")");
        }
        finally { listener.Stop(); }

        if (MusicAuth.Get("google.refresh") == "")
            throw new MusicException("Google n'a pas donné d'accès durable : retire Plume de ton compte Google (myaccount.google.com/permissions) puis réessaie.");

        try
        {
            using var channel = await ApiGetAsync(Api + "channels?part=snippet&mine=true", ct);
            var title = channel.RootElement.Items("items").Select(c => c.S("snippet", "title")).FirstOrDefault() ?? "";
            MusicAuth.Set("google.account", title != "" ? title : "Compte Google");
            MusicAuth.Remove("youtube."); // la connexion par clés remplace la connexion par le navigateur
        }
        catch (MusicApiException e) { throw Friendly(e); }
    }

    public override void Disconnect()
    {
        MusicAuth.Remove("youtube.");
        MusicAuth.Remove("google.", "google.clientId", "google.clientSecret");
        MusicLibrary.Delete("youtube");
    }

    // ───────── Jetons ─────────

    void StoreTokens(JsonElement root)
    {
        MusicAuth.Set("google.access", root.S("access_token"));
        MusicAuth.Set("google.exp", (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, root.I("expires_in"))).ToString());
        var refresh = root.S("refresh_token");
        if (refresh != "") MusicAuth.Set("google.refresh", refresh);
    }

    async Task<string> TokenAsync(CancellationToken ct, bool force = false)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            long.TryParse(MusicAuth.Get("google.exp"), out var expires);
            var access = MusicAuth.Get("google.access");
            if (!force && access != "" && expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60) return access;

            var refresh = MusicAuth.Get("google.refresh");
            if (refresh == "") throw new MusicAuthException("YouTube : reconnecte-toi.");
            try
            {
                using var doc = await MusicHttp.PostFormAsync("https://oauth2.googleapis.com/token", new Dictionary<string, string>
                {
                    ["client_id"] = ClientId,
                    ["client_secret"] = ClientSecret,
                    ["refresh_token"] = refresh,
                    ["grant_type"] = "refresh_token",
                }, ct);
                StoreTokens(doc.RootElement);
            }
            catch (MusicApiException e) when (e.Status is 400 or 401)
            {
                // « invalid_grant » : typiquement le projet Google est resté en mode « Test » (connexion valable 7 jours)
                MusicAuth.Set("google.refresh", "");
                throw new MusicAuthException("YouTube : la connexion a expiré, reconnecte-toi. (Passe l'écran de consentement de ton projet Google en « En production » pour éviter de te reconnecter chaque semaine.)");
            }
            return MusicAuth.Get("google.access");
        }
        finally { _tokenLock.Release(); }
    }

    async Task<JsonDocument> ApiGetAsync(string url, CancellationToken ct)
    {
        try { return await MusicHttp.GetAsync(url, await TokenAsync(ct), ct); }
        catch (MusicAuthException) { return await MusicHttp.GetAsync(url, await TokenAsync(ct, force: true), ct); }
    }

    static MusicException Friendly(MusicApiException e)
    {
        if (e.Body.Contains("accessNotConfigured") || e.Body.Contains("has not been used in project") || e.Body.Contains("SERVICE_DISABLED"))
            return new MusicException("Active « YouTube Data API v3 » dans ton projet Google Cloud (Bibliothèque d'API), puis réessaie.");
        if (e.Body.Contains("quotaExceeded"))
            return new MusicException("Le quota quotidien de l'API YouTube est atteint : réessaie demain.");
        return e;
    }

    // ───────── Import ─────────

    public override async Task<MusicLibrary> SyncAsync(IProgress<string> progress, CancellationToken ct)
    {
        if (LoginMode) return await SyncFromBrowserAsync(progress, ct);
        try { return await SyncCoreAsync(progress, ct); }
        catch (MusicApiException e) { throw Friendly(e); }
    }

    async Task<MusicLibrary> SyncCoreAsync(IProgress<string> progress, CancellationToken ct)
    {
        var lib = new MusicLibrary { Account = Account, SyncedAt = DateTime.Now };

        progress.Report("YouTube : playlists…");
        await foreach (var doc in PagesAsync(Api + "playlists?part=snippet,contentDetails&mine=true&maxResults=50", ct))
        {
            foreach (var p in doc.RootElement.Items("items"))
                lib.Playlists.Add(new MusicPlaylist
                {
                    Id = p.S("id"),
                    Name = p.S("snippet", "title"),
                    Count = p.I("contentDetails", "itemCount"),
                    Cover = Thumb(p),
                    Owner = p.S("snippet", "channelTitle"),
                    Url = "https://music.youtube.com/playlist?list=" + p.S("id"),
                });
        }

        progress.Report("YouTube : vidéos likées…");
        string likesId = "LL";
        using (var channel = await ApiGetAsync(Api + "channels?part=contentDetails&mine=true", ct))
        {
            var found = channel.RootElement.Items("items")
                .Select(c => c.S("contentDetails", "relatedPlaylists", "likes")).FirstOrDefault(id => id != "");
            if (found != null) likesId = found;
        }
        try
        {
            const int likedCap = 3000;
            await foreach (var doc in PagesAsync(Api + "playlistItems?part=snippet,contentDetails&maxResults=50&playlistId=" + Uri.EscapeDataString(likesId), ct))
            {
                foreach (var item in doc.RootElement.Items("items"))
                {
                    var track = ToTrack(item);
                    if (track != null) lib.Liked.Add(track);
                }
                progress.Report($"YouTube : vidéos likées ({lib.Liked.Count})…");
                if (lib.Liked.Count >= likedCap)
                {
                    lib.Notes.Add($"Seules les {likedCap} vidéos likées les plus récentes sont importées.");
                    break;
                }
            }
        }
        catch (MusicApiException e) when (e.Status is 403 or 404)
        {
            lib.Notes.Add("YouTube n'a pas donné accès à tes vidéos likées.");
        }

        progress.Report("YouTube : abonnements…");
        await foreach (var doc in PagesAsync(Api + "subscriptions?part=snippet&mine=true&maxResults=50&order=alphabetical", ct))
        {
            foreach (var s in doc.RootElement.Items("items"))
            {
                var id = s.S("snippet", "resourceId", "channelId");
                if (id == "") continue;
                lib.Artists.Add(new MusicArtist
                {
                    Id = id,
                    Name = CleanArtist(s.S("snippet", "title")),
                    Image = Thumb(s),
                    Url = "https://music.youtube.com/channel/" + id,
                });
            }
            if (lib.Artists.Count >= 500) break;
        }
        lib.Notes.Add("YouTube : l'API officielle donne les playlists, les likes et les abonnements — pas les « titres enregistrés » ni les artistes de la bibliothèque YouTube Music.");
        return lib;
    }

    public override async Task<List<MusicTrack>> PlaylistTracksAsync(MusicPlaylist playlist, CancellationToken ct)
    {
        if (LoginMode) return await PlaylistTracksFromBrowserAsync(playlist, ct);
        var tracks = new List<MusicTrack>();
        try
        {
            await foreach (var doc in PagesAsync(Api + "playlistItems?part=snippet,contentDetails&maxResults=50&playlistId=" + Uri.EscapeDataString(playlist.Id), ct))
            {
                foreach (var item in doc.RootElement.Items("items"))
                {
                    var track = ToTrack(item);
                    if (track != null) tracks.Add(track);
                }
                if (tracks.Count >= 2000) break;
            }
        }
        catch (MusicApiException e) { throw Friendly(e); }
        return tracks;
    }

    /// <summary>Pages successives d'une liste de l'API (« nextPageToken » est suivi automatiquement).</summary>
    async IAsyncEnumerable<JsonDocument> PagesAsync(string url, [EnumeratorCancellation] CancellationToken ct = default)
    {
        string token = "";
        while (true)
        {
            var current = token == "" ? url : url + "&pageToken=" + Uri.EscapeDataString(token);
            using var doc = await ApiGetAsync(current, ct);
            yield return doc;
            token = doc.RootElement.S("nextPageToken");
            if (token == "") yield break;
        }
    }

    static MusicTrack? ToTrack(JsonElement item)
    {
        var title = item.S("snippet", "title");
        var videoId = FirstNonEmptyStatic(item.S("contentDetails", "videoId"), item.S("snippet", "resourceId", "videoId"));
        if (videoId == "" || title is "Deleted video" or "Private video" or "Vidéo supprimée" or "Vidéo privée") return null;
        return new MusicTrack
        {
            Service = "youtube",
            Id = videoId,
            Title = title,
            Artist = CleanArtist(FirstNonEmptyStatic(item.S("snippet", "videoOwnerChannelTitle"), item.S("snippet", "channelTitle"))),
            Cover = Thumb(item),
        };
    }

    static string FirstNonEmptyStatic(params string[] values) => values.FirstOrDefault(v => v != "") ?? "";

    /// <summary>« Artiste - Topic » est le nom des chaînes automatiques de YouTube Music.</summary>
    static string CleanArtist(string name) =>
        name.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase) ? name[..^8] : name;

    static string Thumb(JsonElement item) =>
        FirstNonEmptyStatic(item.S("snippet", "thumbnails", "default", "url"), item.S("snippet", "thumbnails", "medium", "url"));
}
