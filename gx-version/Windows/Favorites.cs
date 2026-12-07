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

/// <summary>Un onglet de la session précédente.</summary>
public class SessionTab
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Active { get; set; }
}

/// <summary>Favoris et session, enregistrés dans %AppData%\Plume.</summary>
public static class Storage
{
    static string FavFile => Path.Combine(Settings.Folder, "favorites.json");
    public static string SessionFile => Path.Combine(Settings.Folder, "session.json");
    public static string IconFolder => Path.Combine(Settings.Folder, "icons");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static List<Favorite> LoadFavorites() => Read<List<Favorite>>(FavFile) ?? new();
    public static void SaveFavorites(List<Favorite> favs) => Write(FavFile, favs);

    public static List<SessionTab> LoadSession() => Read<List<SessionTab>>(SessionFile) ?? new();
    public static void SaveSession(List<SessionTab> tabs) => Write(SessionFile, tabs);

    public static string IconPathFor(string url)
    {
        Directory.CreateDirectory(IconFolder);
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)))[..16];
        return Path.Combine(IconFolder, hash + ".png");
    }

    public static T? Read<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch { return default; }
    }

    public static void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
        }
        catch { }
    }
}
