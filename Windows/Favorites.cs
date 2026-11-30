using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Plume;

public class Favorite
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>Chemin local de l'icône (PNG), ou vide.</summary>
    public string IconPath { get; set; } = "";
}

/// <summary>Favoris et session, enregistrés dans %AppData%\Plume.</summary>
public static class Storage
{
    static string FavFile => Path.Combine(Settings.Folder, "favorites.json");
    static string SessionFile => Path.Combine(Settings.Folder, "session.json");
    public static string IconFolder => Path.Combine(Settings.Folder, "icons");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static List<Favorite> LoadFavorites() => Read<List<Favorite>>(FavFile) ?? new();
    public static void SaveFavorites(List<Favorite> favs) => Write(FavFile, favs);

    public static List<string> LoadSession() => Read<List<string>>(SessionFile) ?? new();
    public static void SaveSession(List<string> urls) => Write(SessionFile, urls);

    // Nombre d'onglets épinglés (les premiers de la session)
    static string PinnedFile => Path.Combine(Settings.Folder, "session-pinned.json");
    public static int LoadPinnedCount() => Read<int>(PinnedFile);
    public static void SavePinnedCount(int count) => Write(PinnedFile, count);

    /// <summary>Icône d'un site, gardée pour les onglets pas encore ouverts (effacée avec les données de navigation).</summary>
    public static string SiteIconPath(string host)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(host.ToLowerInvariant())))[..16];
        return Path.Combine(IconFolder, "site-" + hash + ".png");
    }

    public static void ClearSiteIcons()
    {
        try { foreach (var f in Directory.EnumerateFiles(IconFolder, "site-*.png")) File.Delete(f); } catch { }
    }

    public static string IconPathFor(string url)
    {
        Directory.CreateDirectory(IconFolder);
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..16];
        return Path.Combine(IconFolder, hash + ".png");
    }

    static T? Read<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch { return default; }
    }

    static void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
        }
        catch { }
    }
}
