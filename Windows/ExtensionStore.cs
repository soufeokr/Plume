using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Plume;

/// <summary>
/// Ajout d'extensions depuis les boutiques : Opera addons, Chrome Web Store et Edge Add-ons.
/// Plume reconnaît la page d'une extension, télécharge son paquet officiel (.crx) depuis la boutique,
/// le décompresse dans le dossier des extensions puis l'installe, après accord de l'utilisateur.
/// </summary>
public static class ExtensionStore
{
    public sealed record StoreItem(string Store, string Id, string DownloadUrl)
    {
        public string StoreName => Store switch { "opera" => "Opera addons", "chrome" => "Chrome Web Store", _ => "Edge Add-ons" };
        public string FolderName => Store + "-" + Regex.Replace(Id, "[^A-Za-z0-9_.-]", "_");
    }

    /// <summary>Version du moteur Edge WebView2 (renseignée au démarrage) : la boutique Chrome sert la version compatible.</summary>
    public static string BrowserVersion { get; set; } = "131.0.6778.86";

    public const string OperaAddons = "https://addons.opera.com/fr/extensions/";
    public const string ChromeStore = "https://chromewebstore.google.com/";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8 })
        { Timeout = TimeSpan.FromMinutes(3) };
        // Les boutiques ne servent leurs paquets qu'à un navigateur Chromium (Opera pour Opera addons)
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 OPR/116.0.0.0");
        return client;
    }

    /// <summary>La page affichée est-elle la fiche d'une extension dans une boutique ? (null sinon)</summary>
    public static StoreItem? Recognize(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var host = u.Host.ToLowerInvariant();
        var path = u.AbsolutePath;

        if (host == "addons.opera.com")
        {
            var m = Regex.Match(path, @"extensions/details/([^/?#]+)", RegexOptions.IgnoreCase);
            if (m.Success)
                return new StoreItem("opera", m.Groups[1].Value, $"https://addons.opera.com/extensions/download/{m.Groups[1].Value}/");
        }
        else if (host is "chromewebstore.google.com" or "chrome.google.com")
        {
            var m = Regex.Match(path, @"/detail/(?:[^/]+/)?([a-p]{32})(?:/|$)");
            if (m.Success)
                return new StoreItem("chrome", m.Groups[1].Value,
                    "https://clients2.google.com/service/update2/crx?response=redirect&prodversion=" + Uri.EscapeDataString(CleanVersion(BrowserVersion)) +
                    $"&acceptformat=crx2,crx3&x=id%3D{m.Groups[1].Value}%26installsource%3Dondemand%26uc");
        }
        else if (host == "microsoftedge.microsoft.com")
        {
            var m = Regex.Match(path, @"/addons/detail/(?:[^/]+/)?([a-z]{32})(?:/|$)");
            if (m.Success)
                return new StoreItem("edge", m.Groups[1].Value,
                    $"https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&x=id%3D{m.Groups[1].Value}%26installsource%3Dondemand%26uc");
        }
        return null;
    }

    /// <summary>« 131.0.2903.70 (canal) » → « 131.0.2903.70 ».</summary>
    static string CleanVersion(string v)
    {
        var m = Regex.Match(v ?? "", @"\d+(\.\d+){1,3}");
        return m.Success ? m.Value : "131.0.6778.86";
    }

    /// <summary>Contenu d'un paquet téléchargé, prêt à être installé.</summary>
    public sealed record Package(string Folder, string Name, string Version, IReadOnlyList<string> Permissions, int ManifestVersion);

    /// <summary>Télécharge et décompresse l'extension dans un dossier temporaire (rien n'est encore installé).</summary>
    public static async Task<Package> DownloadAsync(StoreItem item, CancellationToken ct = default)
    {
        byte[] bytes;
        using (var response = await Http.GetAsync(item.DownloadUrl, ct))
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"La boutique a refusé le téléchargement (erreur {(int)response.StatusCode}).");
            var final = response.RequestMessage?.RequestUri;
            if (final != null && final.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Téléchargement refusé : adresse non sécurisée.");
            bytes = await response.Content.ReadAsByteArrayAsync(ct);
        }
        if (bytes.Length > 100 * 1024 * 1024) throw new InvalidOperationException("Paquet trop gros.");

        var zip = ZipPart(bytes);
        var temp = Path.Combine(Settings.Folder, "ext-download", item.FolderName);
        TryDelete(temp);
        Directory.CreateDirectory(temp);
        using (var archive = new ZipArchive(new MemoryStream(zip)))
            archive.ExtractToDirectory(temp, true); // refuse les chemins qui sortent du dossier

        // Dossiers ajoutés par la boutique (_metadata : signature) : le chargeur d'extensions décompressées les refuse
        foreach (var dir in Directory.GetDirectories(temp))
        {
            var name = Path.GetFileName(dir);
            if ((name.StartsWith('_') && name != "_locales") || name == "__MACOSX") TryDelete(dir);
        }
        foreach (var file in Directory.GetFiles(temp))
            if (Path.GetFileName(file).StartsWith('_')) try { File.Delete(file); } catch { }

        var manifestFile = Path.Combine(temp, "manifest.json");
        if (!File.Exists(manifestFile)) { TryDelete(temp); throw new InvalidOperationException("Ce paquet n'est pas une extension (manifest.json absent)."); }
        var manifest = JsonNode.Parse(File.ReadAllText(manifestFile));

        var permissions = new List<string>();
        foreach (var key in new[] { "permissions", "host_permissions", "optional_permissions" })
            if (manifest?[key] is JsonArray array)
                foreach (var p in array) if ((string?)p is { } text) permissions.Add(text);

        return new Package(temp,
            Extensions.Localize(temp, manifest, (string?)manifest?["name"]) is { Length: > 0 } n ? n : item.Id,
            (string?)manifest?["version"] ?? "",
            permissions.Distinct().ToList(),
            (int?)manifest?["manifest_version"] ?? 3);
    }

    /// <summary>Déplace le paquet dans le dossier des extensions (remplace une version précédente).</summary>
    public static string Commit(StoreItem item, Package package)
    {
        Directory.CreateDirectory(Extensions.Folder);
        var target = Path.Combine(Extensions.Folder, item.FolderName);
        TryDelete(target);
        Directory.Move(package.Folder, target);
        return target;
    }

    public static void Discard(Package package) => TryDelete(package.Folder);

    /// <summary>Résumé lisible des autorisations demandées.</summary>
    public static string DescribePermissions(IReadOnlyList<string> permissions)
    {
        var lines = new List<string>();
        bool allSites = permissions.Any(p => p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*");
        if (allSites) lines.Add("• Lire et modifier toutes tes données sur tous les sites");
        else if (permissions.Any(p => p.Contains("://"))) lines.Add("• Lire et modifier tes données sur certains sites");
        if (permissions.Contains("tabs") || permissions.Contains("webNavigation")) lines.Add("• Voir ton historique de navigation et tes onglets");
        if (permissions.Contains("cookies")) lines.Add("• Lire et modifier tes cookies");
        if (permissions.Contains("downloads")) lines.Add("• Gérer tes téléchargements");
        if (permissions.Contains("clipboardRead")) lines.Add("• Lire ton presse-papiers");
        if (permissions.Contains("nativeMessaging")) lines.Add("• Communiquer avec des programmes de l'ordinateur");
        if (permissions.Contains("webRequest") || permissions.Contains("declarativeNetRequest")) lines.Add("• Bloquer ou modifier le contenu des pages");
        return lines.Count == 0 ? "• Aucune autorisation particulière" : string.Join("\n", lines);
    }

    /// <summary>Extrait l'archive zip d'un paquet .crx (formats 2 et 3), ou rend le fichier tel quel si c'est déjà un zip.</summary>
    static byte[] ZipPart(byte[] crx)
    {
        if (crx.Length > 4 && crx[0] == 'P' && crx[1] == 'K') return crx;
        if (crx.Length < 16 || crx[0] != 'C' || crx[1] != 'r' || crx[2] != '2' || crx[3] != '4')
            throw new InvalidOperationException("La boutique n'a pas renvoyé d'extension (l'extension n'est peut-être pas disponible pour ce navigateur).");
        uint version = BitConverter.ToUInt32(crx, 4);
        long start = version switch
        {
            3 => 12L + BitConverter.ToUInt32(crx, 8),
            2 => 16L + BitConverter.ToUInt32(crx, 8) + BitConverter.ToUInt32(crx, 12),
            _ => throw new InvalidOperationException("Format d'extension inconnu."),
        };
        if (start <= 0 || start >= crx.Length) throw new InvalidOperationException("Paquet d'extension abîmé.");
        return crx[(int)start..];
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
