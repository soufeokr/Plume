using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Installe uBlock Origin dans le profil de Plume, en le téléchargeant depuis GitHub au premier
/// lancement, puis le vérifie une fois par semaine. Edge retire peu à peu les extensions
/// « Manifest V2 » : si le moteur installé les refuse, l'état affiché dans le menu du bouclier
/// donne l'erreur, et le réglage UBlockEdition = "lite" bascule sur uBlock Origin Lite.
/// </summary>
public static class ExtensionManager
{
    // uBlock Origin complet (Manifest V2) par défaut ; "lite" = uBlock Origin Lite (Manifest V3)
    static bool Lite => App.Settings.UBlockEdition.Equals("lite", StringComparison.OrdinalIgnoreCase);
    static string ReleaseApi => Lite
        ? "https://api.github.com/repos/uBlockOrigin/uBOL-home/releases/latest"
        : "https://api.github.com/repos/gorhill/uBlock/releases/latest";
    static string AssetSuffix => Lite ? ".chromium.mv3.zip" : ".chromium.zip";
    static string Slug => Lite ? "ubol" : "ubo";

    static string Folder => Path.Combine(Settings.Folder, "extensions", Slug);
    static string VersionFile => Path.Combine(Settings.Folder, "extensions", Slug + "-version.txt");

    /// <summary>Message affiché dans le menu du bouclier.</summary>
    public static string Status { get; private set; } = "pas encore installé";
    public static bool IsInstalled { get; private set; }

    public static async Task EnsureAsync(CoreWebView2Profile profile)
    {
        if (!App.Settings.UBlockExtension) { Status = "désactivé dans les réglages"; return; }

        try
        {
            Status = "installation…";
            bool needsDownload = !File.Exists(Path.Combine(Folder, "manifest.json")) || IsStale();
            if (needsDownload) await DownloadAsync();

            if (!File.Exists(Path.Combine(Folder, "manifest.json")))
            {
                Status = "indisponible (hors ligne ?)";
                return;
            }

            // Déjà présente dans le profil ? (Elle y reste d'un lancement à l'autre.)
            var existing = (await profile.GetBrowserExtensionsAsync())
                .FirstOrDefault(x => x.Name.Contains("uBlock", StringComparison.OrdinalIgnoreCase));

            if (existing != null && !needsDownload)
            {
                if (!existing.IsEnabled) await existing.EnableAsync(true);
            }
            else
            {
                if (existing != null) await existing.RemoveAsync(); // mise à jour : on remplace
                await profile.AddBrowserExtensionAsync(Folder);
            }

            IsInstalled = true;
            Status = Lite ? "actif (uBlock Origin Lite)" : "actif (uBlock Origin)";
        }
        catch (Exception ex)
        {
            IsInstalled = false;
            Status = "erreur : " + ex.Message;
        }
    }

    /// <summary>Désinstalle l'extension du profil (réglage UBlockExtension à false).</summary>
    public static async Task RemoveAsync(CoreWebView2Profile profile)
    {
        try
        {
            foreach (var x in (await profile.GetBrowserExtensionsAsync())
                         .Where(x => x.Name.Contains("uBlock", StringComparison.OrdinalIgnoreCase)))
                await x.RemoveAsync();
            IsInstalled = false;
            Status = "désactivé dans les réglages";
        }
        catch { }
    }

    static bool IsStale() =>
        !File.Exists(VersionFile) || File.GetLastWriteTimeUtc(VersionFile) < DateTime.UtcNow.AddDays(-7);

    static async Task DownloadAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Plume-Browser");

            using var doc = JsonDocument.Parse(await http.GetStringAsync(ReleaseApi));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";

            // Déjà à jour : on repousse juste la prochaine vérification
            if (File.Exists(VersionFile) && File.Exists(Path.Combine(Folder, "manifest.json")) &&
                File.ReadAllText(VersionFile).Trim() == tag)
            {
                File.SetLastWriteTimeUtc(VersionFile, DateTime.UtcNow);
                return;
            }

            string? url = null;
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase) && !name.Contains("mv3", StringComparison.OrdinalIgnoreCase))
                {
                    url = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
            if (url == null) return;

            var zipBytes = await http.GetByteArrayAsync(url);
            var temp = Path.Combine(Settings.Folder, "extensions", "ubol-tmp");
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);

            using (var zip = new ZipArchive(new MemoryStream(zipBytes)))
                zip.ExtractToDirectory(temp, true);

            // Le manifest peut être à la racine ou dans un sous-dossier
            var manifest = Directory.EnumerateFiles(temp, "manifest.json", SearchOption.AllDirectories).FirstOrDefault();
            if (manifest == null) { Directory.Delete(temp, true); return; }

            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            Directory.CreateDirectory(Path.GetDirectoryName(Folder)!);
            Directory.Move(Path.GetDirectoryName(manifest)!, Folder);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);

            File.WriteAllText(VersionFile, tag);
        }
        catch { /* pas de connexion : on garde la version déjà installée, s'il y en a une */ }
    }
}
