using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Plume;

/// <summary>
/// Accès aux cookies de la session web de Plume. Renseigné par la fenêtre principale : les cookies sont lus
/// au moment de la synchronisation, pour le seul domaine du service, et ne sont jamais copiés sur le disque.
/// </summary>
public static class MusicCookies
{
    public static Func<string, Task<IReadOnlyList<(string Name, string Value)>>>? Source;

    public static async Task<IReadOnlyList<(string Name, string Value)>> GetAsync(string url)
    {
        if (Source == null) return Array.Empty<(string, string)>();
        try { return await Source(url); }
        catch { return Array.Empty<(string, string)>(); }
    }
}

/// <summary>
/// Lecture de la bibliothèque YouTube Music avec la session web de l'utilisateur, comme le fait le site
/// music.youtube.com lui-même (API interne « youtubei », NON officielle : elle peut changer sans prévenir).
/// Le principe (en-tête SAPISIDHASH, identifiants de navigation, jetons de continuation) suit la
/// bibliothèque open source ytmusicapi (MIT). L'analyse des réponses est volontairement tolérante :
/// elle cherche les éléments par leur nom plutôt que par un chemin fixe, et garde une copie de la réponse
/// brute dans %AppData%\Plume\music quand elle ne trouve rien.
/// </summary>
public sealed class YtmClient
{
    public const string Origin = "https://music.youtube.com";
    const string Api = Origin + "/youtubei/v1/";
    const string Key = "&key=AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30";
    const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:88.0) Gecko/20100101 Firefox/88.0";

    static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
    { Timeout = TimeSpan.FromSeconds(60) };

    readonly string _cookie;
    readonly string _sapisid;
    string _visitor = "";

    YtmClient(string cookie, string sapisid)
    {
        _cookie = cookie;
        _sapisid = sapisid;
    }

    /// <summary>La session web contient-elle une connexion Google ?</summary>
    public static async Task<bool> IsLoggedInAsync()
    {
        var cookies = await MusicCookies.GetAsync(Origin);
        return cookies.Any(c => c.Name is "__Secure-3PAPISID" or "SAPISID");
    }

    /// <summary>Client sans compte : sert à la recherche (rien de personnel n'est lu ni envoyé).</summary>
    public static async Task<YtmClient> CreateAnonymousAsync(CancellationToken ct)
    {
        var client = new YtmClient("", "");
        await client.LoadVisitorAsync(ct);
        return client;
    }

    /// <summary>Recherche de titres sur YouTube Music (filtre « Titres », comme dans l'application).</summary>
    public async Task<List<MusicTrack>> SearchSongsAsync(string query, CancellationToken ct)
    {
        using var doc = await PostAsync("search", new() { ["query"] = query, ["params"] = "EgWKAQIIAWoMEA4QChADEAQQCRAF" }, "", ct);
        var tracks = Songs(doc.RootElement);
        if (tracks.Count == 0) Dump("search", doc);
        return tracks;
    }

    public static async Task<YtmClient> CreateAsync(CancellationToken ct)
    {
        var cookies = await MusicCookies.GetAsync(Origin);
        var sapisid = cookies.FirstOrDefault(c => c.Name == "__Secure-3PAPISID").Value
                      ?? cookies.FirstOrDefault(c => c.Name == "SAPISID").Value;
        if (string.IsNullOrEmpty(sapisid))
            throw new MusicAuthException("Plume ne trouve plus ta connexion à YouTube Music : reconnecte-toi (ou connecte-toi dans le « Lecteur web »).");

        var client = new YtmClient(string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value)), sapisid);
        await client.LoadVisitorAsync(ct);
        return client;
    }

    // ───────── Requêtes ─────────

    string Authorization()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes($"{timestamp} {_sapisid} {Origin}"));
        return $"SAPISIDHASH {timestamp}_{Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    HttpRequestMessage Request(HttpMethod method, string url, string? json)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Referer", Origin + "/");
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
        if (_cookie != "") request.Headers.TryAddWithoutValidation("Cookie", _cookie);
        if (_visitor != "") request.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", _visitor);
        if (json != null)
        {
            if (_sapisid != "") request.Headers.TryAddWithoutValidation("Authorization", Authorization());
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    /// <summary>Identifiant de visiteur lu sur la page d'accueil (facultatif : sans lui, certaines réponses sont moins complètes).</summary>
    async Task LoadVisitorAsync(CancellationToken ct)
    {
        try
        {
            using var response = await Http.SendAsync(Request(HttpMethod.Get, Origin + "/", null), ct);
            var html = await response.Content.ReadAsStringAsync(ct);
            var match = Regex.Match(html, "\"VISITOR_DATA\"\\s*:\\s*\"([^\"]+)\"");
            if (match.Success) _visitor = match.Groups[1].Value;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* facultatif */ }
    }

    static string Body(Dictionary<string, object?> extra)
    {
        var body = new Dictionary<string, object?>
        {
            ["context"] = new Dictionary<string, object?>
            {
                ["client"] = new Dictionary<string, object?>
                {
                    ["clientName"] = "WEB_REMIX",
                    ["clientVersion"] = "1." + DateTime.UtcNow.ToString("yyyyMMdd") + ".01.00",
                },
                ["user"] = new Dictionary<string, object?>(),
            },
        };
        foreach (var kv in extra) body[kv.Key] = kv.Value;
        return JsonSerializer.Serialize(body);
    }

    async Task<JsonDocument> PostAsync(string endpoint, Dictionary<string, object?> body, string extraQuery, CancellationToken ct)
    {
        using var response = await Http.SendAsync(Request(HttpMethod.Post, Api + endpoint + "?alt=json" + Key + extraQuery, Body(body)), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MusicAuthException("YouTube Music a refusé ta session : reconnecte-toi.");
        if (!response.IsSuccessStatusCode)
            throw new MusicException($"YouTube Music a répondu « erreur {(int)response.StatusCode} ». Son interface interne a peut-être changé ; réessaie plus tard.");
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { throw new MusicException("YouTube Music a renvoyé une réponse illisible."); }
    }

    /// <summary>Nom du compte affiché dans le menu de YouTube Music (facultatif).</summary>
    public async Task<string> AccountNameAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await PostAsync("account/account_menu", new(), "", ct);
            foreach (var name in FindAll(doc.RootElement, "accountName"))
            {
                var text = RunsText(name);
                if (text != "") return text;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return "";
    }

    /// <summary>Toutes les pages d'une page de navigation, continuations comprises. Chaque page est libérée dès qu'on passe à la suivante : ne pas la conserver.</summary>
    public async IAsyncEnumerable<JsonDocument> BrowseAsync(string browseId, [EnumeratorCancellation] CancellationToken ct, int maxPages = 80)
    {
        var seen = new HashSet<string>();
        var doc = await PostAsync("browse", new() { ["browseId"] = browseId }, "", ct);
        for (int page = 0; page < maxPages; page++)
        {
            yield return doc;

            // Deux formats de continuation existent : l'ancien (dans l'adresse) et le nouveau (dans le corps)
            string? token = null;
            bool legacy = false;
            foreach (var next in FindAll(doc.RootElement, "nextContinuationData"))
            {
                token = next.S("continuation");
                legacy = true;
                if (token != "") break;
            }
            if (string.IsNullOrEmpty(token))
            {
                legacy = false;
                foreach (var item in FindAll(doc.RootElement, "continuationItemRenderer"))
                {
                    var found = item.S("continuationEndpoint", "continuationCommand", "token");
                    if (found == "" && item.TryGet(out var commands, "continuationEndpoint", "commandExecutorCommand", "commands") && commands.ValueKind == JsonValueKind.Array)
                        foreach (var command in commands.EnumerateArray())
                            if (command.S("continuationCommand", "token") is { Length: > 0 } t) found = t;
                    if (found != "") token = found; // le dernier de la page
                }
            }
            if (string.IsNullOrEmpty(token) || !seen.Add(token)) { doc.Dispose(); yield break; }

            JsonDocument nextDoc;
            if (legacy)
                nextDoc = await PostAsync("browse", new() { ["browseId"] = browseId }, "&ctoken=" + Uri.EscapeDataString(token) + "&continuation=" + Uri.EscapeDataString(token), ct);
            else
                nextDoc = await PostAsync("browse", new() { ["continuation"] = token }, "", ct);
            doc.Dispose(); // la page précédente a été traitée par l'appelant
            doc = nextDoc;
        }
        doc.Dispose();
    }

    // ───────── Analyse tolérante ─────────

    /// <summary>Toutes les valeurs associées à ce nom, à n'importe quelle profondeur.</summary>
    public static IEnumerable<JsonElement> FindAll(JsonElement root, string name)
    {
        var stack = new Stack<JsonElement>();
        stack.Push(root);
        var found = new List<JsonElement>();
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name == name) found.Add(p.Value);
                    else if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) stack.Push(p.Value);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in e.EnumerateArray())
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) stack.Push(item);
            }
        }
        return found;
    }

    /// <summary>Les titres d'une page (éléments « musicResponsiveListItemRenderer » qui contiennent une vidéo).</summary>
    public static List<MusicTrack> Songs(JsonElement root)
    {
        var tracks = new List<MusicTrack>();
        foreach (var item in FindAll(root, "musicResponsiveListItemRenderer"))
        {
            var track = ParseSong(item);
            if (track != null) tracks.Add(track);
        }
        return tracks;
    }

    public static List<MusicPlaylist> Playlists(JsonElement root)
    {
        var list = new List<MusicPlaylist>();
        foreach (var item in FindAll(root, "musicTwoRowItemRenderer"))
        {
            var run = FirstRun(item, "title");
            var browseId = run.HasValue ? run.Value.S("navigationEndpoint", "browseEndpoint", "browseId") : "";
            if (browseId == "") browseId = item.S("navigationEndpoint", "browseEndpoint", "browseId");
            if (!browseId.StartsWith("VL") || browseId.Length < 4) continue;
            var id = browseId[2..];
            if (id == "LM") continue; // « Titres likés » : importé à part
            list.Add(new MusicPlaylist
            {
                Id = id,
                Name = run.HasValue ? run.Value.S("text") : "Playlist",
                Owner = SubtitleOwner(item),
                Cover = Thumbnail(item),
                Url = "https://music.youtube.com/playlist?list=" + id,
            });
        }
        return list;
    }

    public static List<MusicArtist> Artists(JsonElement root)
    {
        var list = new List<MusicArtist>();
        foreach (var item in FindAll(root, "musicResponsiveListItemRenderer"))
        {
            var id = item.S("navigationEndpoint", "browseEndpoint", "browseId");
            if (!id.StartsWith("UC")) continue;
            var name = FlexText(item, 0);
            if (name == "") continue;
            list.Add(new MusicArtist { Id = id, Name = name, Image = Thumbnail(item), Url = Origin + "/channel/" + id });
        }
        return list;
    }

    static MusicTrack? ParseSong(JsonElement item)
    {
        var videoId = item.S("overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer", "playNavigationEndpoint", "watchEndpoint", "videoId");
        if (videoId == "") videoId = item.S("playlistItemData", "videoId");
        if (videoId == "")
            foreach (var v in FindAll(item, "videoId")) { videoId = v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : ""; if (videoId != "") break; }
        if (videoId == "") return null; // titre indisponible

        var title = FlexText(item, 0);
        if (title == "") return null;

        // Artistes : les mots de la 2e colonne qui mènent à une page d'artiste ; sinon toute la colonne
        var artists = new List<string>();
        foreach (var run in FlexRuns(item, 1))
        {
            var id = run.S("navigationEndpoint", "browseEndpoint", "browseId");
            if (id.StartsWith("UC") && run.S("text") != "") artists.Add(run.S("text"));
        }
        var artist = artists.Count > 0 ? string.Join(", ", artists) : FlexText(item, 1);

        string album = "";
        foreach (var run in FlexRuns(item, 2))
            if (run.S("navigationEndpoint", "browseEndpoint", "browseId").StartsWith("MPRE")) { album = run.S("text"); break; }

        return new MusicTrack
        {
            Service = "youtube",
            Id = videoId,
            Title = title,
            Artist = artist,
            Album = album,
            DurationSec = ParseDuration(FixedText(item)) is > 0 and var fixedDuration ? fixedDuration
                : FlexRuns(item, 1).Select(r => ParseDuration(r.S("text"))).LastOrDefault(d => d > 0),
            Cover = Thumbnail(item),
        };
    }

    static JsonElement? FirstRun(JsonElement e, string property)
    {
        if (e.TryGet(out var runs, property, "runs") && runs.ValueKind == JsonValueKind.Array && runs.GetArrayLength() > 0) return runs[0];
        return null;
    }

    static string RunsText(JsonElement e)
    {
        if (!e.TryGet(out var runs, "runs") || runs.ValueKind != JsonValueKind.Array) return "";
        return string.Concat(runs.EnumerateArray().Select(r => r.S("text")));
    }

    static IEnumerable<JsonElement> FlexRuns(JsonElement item, int column)
    {
        if (item.TryGet(out var columns, "flexColumns") && columns.ValueKind == JsonValueKind.Array && columns.GetArrayLength() > column
            && columns[column].TryGet(out var runs, "musicResponsiveListItemFlexColumnRenderer", "text", "runs") && runs.ValueKind == JsonValueKind.Array)
            return runs.EnumerateArray().ToList();
        return Array.Empty<JsonElement>();
    }

    static string FlexText(JsonElement item, int column) =>
        string.Concat(FlexRuns(item, column).Select(r => r.S("text"))).Trim();

    static string FixedText(JsonElement item) =>
        item.TryGet(out var columns, "fixedColumns") && columns.ValueKind == JsonValueKind.Array && columns.GetArrayLength() > 0
            ? string.Concat(columns[0].TryGet(out var runs, "musicResponsiveListItemFixedColumnRenderer", "text", "runs") && runs.ValueKind == JsonValueKind.Array
                ? runs.EnumerateArray().Select(r => r.S("text")) : Array.Empty<string>())
            : "";

    static string SubtitleOwner(JsonElement item)
    {
        if (!item.TryGet(out var subtitle, "subtitle")) return "";
        var parts = new List<string>();
        if (subtitle.TryGet(out var runs, "runs") && runs.ValueKind == JsonValueKind.Array)
            foreach (var run in runs.EnumerateArray())
            {
                var text = run.S("text").Trim();
                if (text != "" && text != "•") parts.Add(text);
            }
        // « Playlist • Nom » : on garde ce qui suit le type
        return parts.Count > 1 ? string.Join(" · ", parts.Skip(1)) : string.Join(" · ", parts);
    }

    static string Thumbnail(JsonElement item)
    {
        foreach (var path in new[] { new[] { "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails" }, new[] { "thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails" } })
            if (item.TryGet(out var thumbs, path) && thumbs.ValueKind == JsonValueKind.Array && thumbs.GetArrayLength() > 0)
            {
                var url = thumbs[0].S("url");
                if (url.StartsWith("https://")) return url;
            }
        return "";
    }

    static int ParseDuration(string text)
    {
        if (text == "" || !text.Contains(':')) return 0;
        int seconds = 0;
        foreach (var part in text.Trim().Split(':'))
        {
            if (!int.TryParse(part, out var n)) return 0;
            seconds = seconds * 60 + n;
        }
        return seconds;
    }

    /// <summary>Garde la réponse brute pour comprendre pourquoi l'analyse n'a rien trouvé (aucune donnée personnelle n'est envoyée nulle part).</summary>
    public static void Dump(string name, JsonDocument doc)
    {
        try
        {
            var folder = Path.Combine(Settings.Folder, "music");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"debug-ytm-{name}.json"), doc.RootElement.GetRawText());
        }
        catch { }
    }
}
