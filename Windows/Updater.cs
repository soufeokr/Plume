using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Plume;

/// <summary>Une version de Plume publiée sur la page Releases du dépôt.</summary>
public sealed record UpdateInfo(Version Version, string Tag, long AssetId, long Size, string Sha256);

/// <summary>
/// Mise à jour de Plume depuis les Paramètres, sans ouvrir GitHub : Plume interroge lui-même la
/// dernière version publiée, télécharge son zip, remplace ses propres fichiers puis se relance.
///
/// Le remplacement d'un programme en cours d'exécution est possible sous Windows en le RENOMMANT
/// (Plume.exe → Plume.exe.old) puis en posant le nouveau fichier à sa place. Les fichiers .old sont
/// supprimés au démarrage suivant. Si une étape échoue, tout est remis comme avant.
///
/// Le dépôt est public : aucun jeton n'est nécessaire. Un jeton d'accès en lecture seule reste possible
/// (Paramètres → Mises à jour) si le dépôt devient privé ou si GitHub limite les requêtes ; il est conservé
/// chiffré par Windows (même coffre que Music Player) et n'est envoyé qu'à api.github.com.
/// </summary>
public static class Updater
{
    const string Repo = "soufeokr/Plume";
    const string TokenKey = "github.token";

    static readonly HttpClient Http = Create(true);
    // Pour le téléchargement : on suit nous-mêmes la redirection, afin de ne JAMAIS envoyer le jeton à un autre serveur
    static readonly HttpClient HttpNoRedirect = Create(false);

    static HttpClient Create(bool redirect)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirect }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Plume-Updater");
        return client;
    }

    public static bool HasToken => MusicAuth.Get(TokenKey) != "";
    public static void SetToken(string token) => MusicAuth.Set(TokenKey, token.Trim());

    static string UpdateFolder => Path.Combine(Settings.Folder, "update");

    /// <summary>Version de ce Plume (ex. 0.0.14).</summary>
    public static Version Current
    {
        get
        {
            var text = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            return TryParse(text.Split('+')[0], out var v) ? v : new Version(0, 0, 0);
        }
    }

    static bool TryParse(string text, out Version version)
    {
        text = text.Trim().TrimStart('v', 'V');
        var dash = text.IndexOf('-');
        if (dash > 0) text = text[..dash];
        return Version.TryParse(text, out version!) && version.Major >= 0;
    }

    /// <summary>Plume publié (dossier Plume.exe + moteur) : seul cas où il peut se remplacer lui-même.</summary>
    public static string? CannotUpdateReason()
    {
        if (AppContext.BaseDirectory.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
            return "Cette copie de Plume a été lancée depuis Visual Studio : la mise à jour automatique ne concerne que la version publiée (Plume.exe).";
        var exe = Environment.ProcessPath;
        if (exe == null || !Path.GetFileName(exe).Equals("Plume.exe", StringComparison.OrdinalIgnoreCase))
            return "Plume.exe est introuvable : mise à jour impossible.";
        return null;
    }

    static HttpRequestMessage Request(string url, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        var token = MusicAuth.Get(TokenKey);
        if (token != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    /// <summary>La version la plus récente publiée (même si ce n'est pas plus récent que celle-ci), ou null s'il n'y en a aucune.</summary>
    public static async Task<UpdateInfo?> LatestAsync(CancellationToken ct)
    {
        using var response = await Http.SendAsync(Request($"https://api.github.com/repos/{Repo}/releases?per_page=20", "application/vnd.github+json"), ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            if (!HasToken)
                throw new InvalidOperationException("Impossible d'accéder aux versions de Plume sur GitHub (dépôt privé ou introuvable). Colle un jeton d'accès en lecture seule dans le champ ci-dessous.");
            if (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0")
                throw new InvalidOperationException("GitHub limite les requêtes pour l'instant. Réessaie dans une heure.");
            throw new InvalidOperationException("GitHub refuse ce jeton : il est invalide, expiré ou n'a pas le droit « Contents : lecture » sur le dépôt Plume.");
        }
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        UpdateInfo? best = null;
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            if (!release.TryGetProperty("tag_name", out var tagElement) || tagElement.GetString() is not { } tag) continue;
            if (!TryParse(tag, out var version)) continue;
            if (best != null && version <= best.Version) continue;
            if (!release.TryGetProperty("assets", out var assets)) continue;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (!name.EndsWith("-windows-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                string sha = "";
                if (asset.TryGetProperty("digest", out var digest) && digest.GetString() is { } d && d.StartsWith("sha256:"))
                    sha = d["sha256:".Length..];
                best = new UpdateInfo(version, tag, asset.GetProperty("id").GetInt64(),
                    asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0, sha);
                break;
            }
        }
        return best;
    }

    /// <summary>Télécharge la version dans le dossier de Plume, puis la décompresse. Renvoie le dossier prêt à installer.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double> progress, CancellationToken ct)
    {
        if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, true);
        Directory.CreateDirectory(UpdateFolder);
        var zip = Path.Combine(UpdateFolder, "Plume.zip");

        // 1) l'API répond par une redirection vers le stockage de GitHub (adresse signée, valable quelques minutes)
        using var first = await HttpNoRedirect.SendAsync(
            Request($"https://api.github.com/repos/{Repo}/releases/assets/{update.AssetId}", "application/octet-stream"),
            HttpCompletionOption.ResponseHeadersRead, ct);
        HttpResponseMessage? second = null;
        try
        {
            var download = first;
            if ((int)first.StatusCode is >= 300 and < 400 && first.Headers.Location is { } location)
            {
                // 2) sans le jeton : l'adresse est déjà signée, et le jeton ne doit pas sortir de api.github.com
                if (location.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Téléchargement refusé : adresse non sécurisée.");
                second = await HttpNoRedirect.SendAsync(new HttpRequestMessage(HttpMethod.Get, location), HttpCompletionOption.ResponseHeadersRead, ct);
                download = second;
            }
            download.EnsureSuccessStatusCode();

            long total = download.Content.Headers.ContentLength ?? update.Size;
            await using (var input = await download.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(zip))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total > 0) progress.Report(Math.Min(1, (double)done / total));
                }
            }
        }
        finally { second?.Dispose(); }

        // Empreinte publiée par GitHub : obligatoire (un paquet sans empreinte vérifiable n'est jamais installé)
        if (update.Sha256 == "")
        {
            File.Delete(zip);
            throw new InvalidOperationException("GitHub n'a pas donné l'empreinte de cette version : mise à jour annulée par sécurité. Réessaie plus tard.");
        }
        else
        {
            string actual;
            await using (var file = File.OpenRead(zip)) actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Le fichier téléchargé est corrompu (empreinte différente). Réessaie.");
        }

        var staging = Path.Combine(UpdateFolder, "nouveau");
        ZipFile.ExtractToDirectory(zip, staging); // refuse les chemins qui sortent du dossier
        File.Delete(zip);
        if (!File.Exists(Path.Combine(staging, "Plume.exe")))
            throw new InvalidOperationException("Le paquet téléchargé ne contient pas Plume.exe : mise à jour annulée.");
        return staging;
    }

    /// <summary>Remplace les fichiers de Plume par ceux du dossier. Si une étape échoue, tout est remis comme avant.</summary>
    public static void Install(string staging)
    {
        var target = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var moved = new List<(string Old, string Original)>();   // anciens fichiers renommés en .old
        var created = new List<string>();                         // fichiers posés qui n'existaient pas
        try
        {
            foreach (var source in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(staging, source);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                if (File.Exists(destination))
                {
                    var old = destination + ".old";
                    File.Move(destination, old, overwrite: true);
                    moved.Add((old, destination));
                }
                else created.Add(destination);
                File.Copy(source, destination, overwrite: false);
            }
        }
        catch
        {
            foreach (var file in created) { try { File.Delete(file); } catch { } }
            foreach (var (old, original) in moved)
            {
                try { File.Delete(original); } catch { }
                try { File.Move(old, original, overwrite: true); } catch { }
            }
            throw;
        }
        try { Directory.Delete(UpdateFolder, true); } catch { }
    }

    /// <summary>Lance la nouvelle version : elle attend elle-même que cette instance soit fermée avant de démarrer.</summary>
    public static void Restart()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Plume.exe");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { "--after-update", Environment.ProcessId.ToString() } });
    }

    /// <summary>Au démarrage : supprime les fichiers laissés par la mise à jour précédente.</summary>
    public static void Cleanup()
    {
        try
        {
            // Le dossier de Plume et ses sous-dossiers (moteur Chromium : locales, swiftshader…), seulement s'il
            // contient bien Plume : jamais un parcours à l'aveugle d'un autre dossier
            var root = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(root, "Plume.exe")) && File.Exists(Path.Combine(root, "libcef.dll")))
                foreach (var file in Directory.EnumerateFiles(root, "*.old", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); } catch { /* encore utilisé : sera supprimé la prochaine fois */ }
                }
            if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, true);
        }
        catch { }
    }
}
