using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace Plume;

/// <summary>
/// uBlock Origin, téléchargé depuis sa page GitHub officielle et placé dans le dossier des
/// extensions de Plume (voir Extensions.cs), qui l'installe ensuite comme les autres.
/// Vérifié une fois par semaine. Désactivé : le dossier est retiré, l'extension désinstallée.
/// </summary>
public static class UBlock
{
    static bool Lite => App.Settings.UBlockEdition.Equals("lite", StringComparison.OrdinalIgnoreCase);

    static string FullFolder => Path.Combine(Extensions.Folder, "uBlock0");
    static string LiteFolder => Path.Combine(Extensions.Folder, "uBOLite");

    /// <summary>Dossier de l'édition choisie (uBlock Origin complet, ou Lite).</summary>
    public static string Folder => Lite ? LiteFolder : FullFolder;

    static string VersionFile => Path.Combine(Folder, ".plume-version");

    /// <summary>Dossiers installés par Plume lui-même : pas de demande de confirmation.</summary>
    public static bool IsOwnFolder(string dir) =>
        string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(FullFolder), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(LiteFolder), StringComparison.OrdinalIgnoreCase);

    /// <summary>État affiché dans le menu du bouclier.</summary>
    public static string Status { get; set; } = "pas encore installé";

    static Task? _task;

    /// <summary>Prépare le dossier (une fois par lancement) avant le chargement des extensions.</summary>
    public static Task EnsureAsync() => _task ??= EnsureCoreAsync();

    static async Task EnsureCoreAsync()
    {
        try
        {
            Directory.CreateDirectory(Extensions.Folder);
            if (!App.Settings.UBlockOrigin)
            {
                TryDelete(FullFolder);
                TryDelete(LiteFolder);
                Status = "désactivé";
                return;
            }
            // L'autre édition est retirée : une seule à la fois
            TryDelete(Lite ? FullFolder : LiteFolder);

            bool present = File.Exists(Path.Combine(Folder, "manifest.json"));
            bool stale = !File.Exists(VersionFile) || File.GetLastWriteTimeUtc(VersionFile) < DateTime.UtcNow.AddDays(-7);
            if (!present || stale) await DownloadAsync();

            Status = File.Exists(Path.Combine(Folder, "manifest.json"))
                ? (Lite ? "uBlock Origin Lite installé" : "uBlock Origin installé")
                : "indisponible (pas de connexion ?)";
        }
        catch (Exception ex) { Status = "erreur : " + ex.Message; }
    }

    static async Task DownloadAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Plume-Browser");
            var api = Lite
                ? "https://api.github.com/repos/uBlockOrigin/uBOL-home/releases/latest"
                : "https://api.github.com/repos/gorhill/uBlock/releases/latest";

            using var doc = JsonDocument.Parse(await http.GetStringAsync(api));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";

            // Déjà à jour : on repousse la prochaine vérification
            if (File.Exists(VersionFile) && File.ReadAllText(VersionFile).Trim() == tag)
            {
                File.SetLastWriteTimeUtc(VersionFile, DateTime.UtcNow);
                return;
            }

            string? url = null;
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                bool match = Lite
                    ? name.EndsWith(".chromium.mv3.zip", StringComparison.OrdinalIgnoreCase)
                    : name.EndsWith(".chromium.zip", StringComparison.OrdinalIgnoreCase) &&
                      !name.Contains("mv3", StringComparison.OrdinalIgnoreCase);
                if (match) { url = asset.GetProperty("browser_download_url").GetString(); break; }
            }
            // Adresse imposée : uniquement les fichiers publiés sur GitHub
            if (url == null || !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return;

            var bytes = await http.GetByteArrayAsync(url);
            var temp = Path.Combine(Settings.Folder, "ublock-tmp");
            TryDelete(temp);
            Directory.CreateDirectory(temp);
            using (var zip = new ZipArchive(new MemoryStream(bytes)))
                zip.ExtractToDirectory(temp, true);

            var manifest = Directory.EnumerateFiles(temp, "manifest.json", SearchOption.AllDirectories)
                .OrderBy(p => p.Length).FirstOrDefault();
            if (manifest == null) { TryDelete(temp); return; }

            TryDelete(Folder);
            Directory.Move(Path.GetDirectoryName(manifest)!, Folder);
            TryDelete(temp);
            File.WriteAllText(VersionFile, tag);
        }
        catch { /* hors ligne : on garde la version déjà présente */ }
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
