using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Plume;

/// <summary>
/// Deezer : depuis octobre 2025, Deezer ne crée plus de nouvelles clés d'API pour les particuliers.
/// Plume Music lit donc ton profil PUBLIC avec l'API ouverte (sans clé, sans mot de passe) : playlists,
/// titres favoris et artistes favoris, à condition qu'ils soient publics. La lecture se limite aux
/// extraits de 30 secondes que Deezer fournit : il n'existe pas de lecteur officiel pour les titres entiers.
/// « Se connecter avec mon compte » évite seulement de coller l'adresse du profil.
/// </summary>
public sealed class DeezerProvider : MusicProvider
{
    const string Api = "https://api.deezer.com/";

    static readonly HttpClient LoginHttp = new(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };

    string UserId => MusicAuth.Get("deezer.user");

    public override string Key => "deezer";
    public override string Name => "Deezer";
    public override bool HasKeys => true; // pas de clé : seulement l'adresse du profil
    public override bool IsConnected => UserId != "";
    public override string Account => MusicAuth.Get("deezer.account");

    /// <summary>Accepte l'adresse du profil (deezer.com/fr/profile/123456) ou le numéro seul.</summary>
    public static string ParseUserId(string input)
    {
        input = input.Trim();
        var match = Regex.Match(input, @"profile/(\d+)");
        if (match.Success) return match.Groups[1].Value;
        return Regex.IsMatch(input, @"^\d+$") ? input : "";
    }

    public override string? BrowserLoginUrl => "https://www.deezer.com/login";

    public override async Task<bool> HasBrowserSessionAsync() =>
        (await MusicCookies.GetAsync("https://www.deezer.com/")).Any(c => c.Name == "arl");

    /// <summary>
    /// Connexion directe : une fois connecté à Deezer dans Plume, on lit son numéro d'utilisateur (comme le fait
    /// le site) pour ne pas avoir à coller l'adresse du profil. L'import reste celui de l'API ouverte : il ne
    /// voit que ce qui est public.
    /// </summary>
    async Task<string> UserIdFromSessionAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(5);
        IReadOnlyList<(string Name, string Value)> cookies;
        while ((cookies = await MusicCookies.GetAsync("https://www.deezer.com/")).All(c => c.Name != "arl"))
        {
            if (DateTime.UtcNow > deadline)
                throw new MusicException("Connexion non terminée : connecte-toi sur Deezer dans l'onglet ouvert, puis réessaie.");
            await Task.Delay(2000, ct);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://www.deezer.com/ajax/gw-light.php?method=deezer.getUserData&input=3&api_version=1.0&api_token=");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value)));
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        using var response = await LoginHttp.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var id = doc.RootElement.S("results", "USER", "USER_ID");
            if (id != "" && id != "0") return id;
        }
        catch (JsonException) { }
        throw new MusicException("Deezer n'a pas donné ton numéro d'utilisateur : connexion non terminée ou interface modifiée. Utilise « Avancé » pour coller l'adresse de ton profil.");
    }

    public override async Task ConnectAsync(string? input, CancellationToken ct)
    {
        var id = input == "login" ? await UserIdFromSessionAsync(ct) : ParseUserId(input ?? "");
        if (id == "")
            throw new MusicException("Colle l'adresse de ton profil Deezer (…/profile/123456) ou ton numéro d'utilisateur.");

        using var doc = await GetAsync(Api + "user/" + id, ct);
        var name = doc.RootElement.S("name");
        if (name == "") throw new MusicException("Profil Deezer introuvable : vérifie le numéro.");
        MusicAuth.Set("deezer.user", id);
        MusicAuth.Set("deezer.account", name);
    }

    public override void Disconnect()
    {
        MusicAuth.Remove("deezer.");
        MusicLibrary.Delete("deezer");
    }

    // ───────── Requêtes ─────────

    /// <summary>L'API Deezer répond 200 même en cas d'erreur : l'erreur est dans le JSON.</summary>
    static async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var doc = await MusicHttp.GetAsync(url, null, ct);
            if (doc.RootElement.TryGet(out var error, "error"))
            {
                int code = error.I("code");
                doc.Dispose();
                if (code == 4 && attempt < 2) // quota dépassé (50 requêtes / 5 s)
                {
                    await Task.Delay(5000, ct);
                    continue;
                }
                throw new DeezerDataException(code, error.S("message"));
            }
            return doc;
        }
    }

    sealed class DeezerDataException : MusicException
    {
        public int Code { get; }
        public DeezerDataException(int code, string message) : base("Deezer : " + (message == "" ? "erreur " + code : message))
        {
            Code = code;
        }
    }

    /// <summary>Adresse d'écoute de l'extrait (elle expire : on la demande juste avant de jouer).</summary>
    public static async Task<string> PreviewUrlAsync(string trackId, CancellationToken ct)
    {
        using var doc = await GetAsync(Api + "track/" + Uri.EscapeDataString(trackId), ct);
        return doc.RootElement.S("preview");
    }

    // ───────── Import ─────────

    public override async Task<MusicLibrary> SyncAsync(IProgress<string> progress, CancellationToken ct)
    {
        var lib = new MusicLibrary { Account = Account, SyncedAt = DateTime.Now };
        var user = UserId;

        progress.Report("Deezer : playlists…");
        try
        {
            for (string? next = Api + $"user/{user}/playlists?limit=100"; next != null;)
            {
                using var doc = await GetAsync(next, ct);
                foreach (var p in doc.RootElement.Items("data"))
                    lib.Playlists.Add(new MusicPlaylist
                    {
                        Id = p.S("id"),
                        Name = p.S("title"),
                        Count = p.I("nb_tracks"),
                        Cover = p.S("picture_small"),
                        Owner = p.S("creator", "name"),
                        Url = p.S("link"),
                    });
                next = NextUrl(doc.RootElement);
            }
        }
        catch (DeezerDataException)
        {
            lib.Notes.Add("Tes playlists Deezer ne sont pas publiques : rends-les publiques dans Deezer, puis synchronise à nouveau.");
        }

        progress.Report("Deezer : titres favoris…");
        try
        {
            const int cap = 3000;
            for (string? next = Api + $"user/{user}/tracks?limit=100"; next != null && lib.Liked.Count < cap;)
            {
                using var doc = await GetAsync(next, ct);
                foreach (var t in doc.RootElement.Items("data"))
                {
                    var track = ToTrack(t);
                    if (track != null) lib.Liked.Add(track);
                }
                progress.Report($"Deezer : titres favoris ({lib.Liked.Count})…");
                next = NextUrl(doc.RootElement);
            }
        }
        catch (DeezerDataException)
        {
            lib.Notes.Add("Tes titres favoris Deezer ne sont pas publics : rends ton profil et tes favoris publics dans les réglages de confidentialité de Deezer, puis synchronise à nouveau.");
        }

        progress.Report("Deezer : artistes favoris…");
        try
        {
            for (string? next = Api + $"user/{user}/artists?limit=100"; next != null;)
            {
                using var doc = await GetAsync(next, ct);
                foreach (var a in doc.RootElement.Items("data"))
                    lib.Artists.Add(new MusicArtist
                    {
                        Id = a.S("id"),
                        Name = a.S("name"),
                        Image = a.S("picture_small"),
                        Url = a.S("link"),
                    });
                next = NextUrl(doc.RootElement);
            }
        }
        catch (DeezerDataException)
        {
            lib.Notes.Add("Tes artistes favoris Deezer ne sont pas publics.");
        }

        lib.Notes.Add("Deezer : la lecture se limite aux extraits de 30 secondes que Deezer fournit.");
        return lib;
    }

    public override async Task<List<MusicTrack>> PlaylistTracksAsync(MusicPlaylist playlist, CancellationToken ct)
    {
        var tracks = new List<MusicTrack>();
        for (string? next = Api + $"playlist/{Uri.EscapeDataString(playlist.Id)}/tracks?limit=100";
             next != null && tracks.Count < 2000;)
        {
            using var doc = await GetAsync(next, ct);
            foreach (var t in doc.RootElement.Items("data"))
            {
                var track = ToTrack(t);
                if (track != null) tracks.Add(track);
            }
            next = NextUrl(doc.RootElement);
        }
        return tracks;
    }

    public override async Task<List<MusicTrack>> ArtistTracksAsync(MusicArtist artist, CancellationToken ct)
    {
        var tracks = new List<MusicTrack>();
        using var doc = await GetAsync(Api + $"artist/{Uri.EscapeDataString(artist.Id)}/top?limit=50", ct);
        foreach (var t in doc.RootElement.Items("data"))
        {
            var track = ToTrack(t);
            if (track != null) tracks.Add(track);
        }
        return tracks;
    }

    static string? NextUrl(JsonElement root)
    {
        var next = root.S("next");
        // On ne suit que des adresses de l'API Deezer
        return next.StartsWith(Api) ? next : null;
    }

    static MusicTrack? ToTrack(JsonElement t)
    {
        var id = t.S("id");
        if (id is "" or "0") return null;
        return new MusicTrack
        {
            Service = "deezer",
            Id = id,
            Title = t.S("title"),
            Artist = t.S("artist", "name"),
            Album = t.S("album", "title"),
            DurationSec = t.I("duration"),
            Cover = t.S("album", "cover_small"),
        };
    }
}
