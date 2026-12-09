using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace Plume;

/// <summary>Un titre, quel que soit le service qui le fournit.</summary>
public class MusicTrack
{
    /// <summary>"youtube", "spotify" ou "deezer".</summary>
    public string Service { get; set; } = "";

    /// <summary>YouTube : identifiant de la vidéo. Spotify : URI (spotify:track:…). Deezer : identifiant du titre.</summary>
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public int DurationSec { get; set; }

    /// <summary>Petite pochette (adresse https). Chargée seulement si les images sont autorisées.</summary>
    public string Cover { get; set; } = "";
}

public class MusicPlaylist
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public string Cover { get; set; } = "";
    public string Owner { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>Faux quand le service n'autorise pas la lecture du contenu (playlists suivies sur Spotify).</summary>
    public bool Readable { get; set; } = true;
}

public class MusicArtist
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>Ce qui a été importé d'un service. Conservé dans %AppData%\Plume\music pour s'ouvrir sans réseau.</summary>
public class MusicLibrary
{
    public DateTime SyncedAt { get; set; }
    public string Account { get; set; } = "";
    public List<MusicPlaylist> Playlists { get; set; } = new();
    public List<MusicTrack> Liked { get; set; } = new();
    public List<MusicArtist> Artists { get; set; } = new();

    /// <summary>Avertissements de la dernière synchronisation (liste privée, limite d'un service…).</summary>
    public List<string> Notes { get; set; } = new();

    static string FileFor(string service) => Path.Combine(Settings.Folder, "music", service + ".json");

    public static MusicLibrary? Load(string service)
    {
        try
        {
            var path = FileFor(service);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<MusicLibrary>(File.ReadAllText(path));
        }
        catch { /* cache illisible : on resynchronise */ }
        return null;
    }

    public void Save(string service)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(Settings.Folder, "music"));
            File.WriteAllText(FileFor(service), JsonSerializer.Serialize(this));
        }
        catch { }
    }

    public static void Delete(string service)
    {
        try { File.Delete(FileFor(service)); } catch { }
    }
}

public class MusicException : Exception
{
    public MusicException(string message) : base(message) { }
}

/// <summary>Connexion expirée ou refusée : il faut se reconnecter.</summary>
public class MusicAuthException : MusicException
{
    public MusicAuthException(string message) : base(message) { }
}

public class MusicApiException : MusicException
{
    public int Status { get; }
    public string Body { get; }

    public MusicApiException(int status, string body) : base($"Erreur {status} : {body}")
    {
        Status = status;
        Body = body;
    }
}
