using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
namespace Plume;

/// <summary>Un service de musique dont on importe la bibliothèque (playlists, titres likés, artistes).</summary>
public abstract class MusicProvider
{
    /// <summary>"youtube", "spotify" ou "deezer".</summary>
    public abstract string Key { get; }
    public abstract string Name { get; }

    /// <summary>Les clés d'application (ou l'identifiant de profil) sont enregistrées.</summary>
    public abstract bool HasKeys { get; }
    public abstract bool IsConnected { get; }

    /// <summary>Nom du compte connecté, pour l'affichage.</summary>
    public abstract string Account { get; }

    /// <summary>Enregistre les champs saisis (identifiant client, secret…), chiffrés.</summary>
    public virtual void SaveKeys(IReadOnlyDictionary<string, string> values) { }

    /// <summary>Ouvre la connexion. « input » : champ propre au service (profil Deezer).</summary>
    public abstract Task ConnectAsync(string? input, CancellationToken ct);

    /// <summary>Oublie la connexion (les clés d'application restent pour se reconnecter).</summary>
    public abstract void Disconnect();

    public abstract Task<MusicLibrary> SyncAsync(IProgress<string> progress, CancellationToken ct);

    public abstract Task<List<MusicTrack>> PlaylistTracksAsync(MusicPlaylist playlist, CancellationToken ct);

    /// <summary>Titres d'un artiste, si le service le permet. Vide : la page de l'artiste s'ouvre à la place.</summary>
    public virtual Task<List<MusicTrack>> ArtistTracksAsync(MusicArtist artist, CancellationToken ct) =>
        Task.FromResult(new List<MusicTrack>());

    /// <summary>Page où se connecter dans le navigateur de Plume (connexion directe, sans clé), ou null si le service n'en propose pas.</summary>
    public virtual string? BrowserLoginUrl => null;

    /// <summary>La session web de Plume est-elle déjà connectée à ce service ?</summary>
    public virtual Task<bool> HasBrowserSessionAsync() => Task.FromResult(false);

    protected static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v != "") ?? "";
}

public sealed class MusicProviders
{
    public SpotifyProvider Spotify { get; } = new();
    public YouTubeProvider YouTube { get; } = new();
    public DeezerProvider Deezer { get; } = new();

    public IEnumerable<MusicProvider> All => new MusicProvider[] { YouTube, Spotify, Deezer };

    public MusicProvider Get(string key) => key switch
    {
        "spotify" => Spotify,
        "deezer" => Deezer,
        _ => YouTube,
    };
}
