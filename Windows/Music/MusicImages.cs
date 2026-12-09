using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>
/// Pochettes de Plume Music. Elles sont téléchargées par Plume puis décodées en petit (quelques Ko en mémoire) :
/// le chargement par adresse de WPF (BitmapImage.UriSource) dépend du cache Internet de Windows, qui peut être
/// indisponible et faisait planter Plume. À utiliser depuis le thread de l'interface uniquement.
/// </summary>
public static class MusicImages
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    static readonly Dictionary<string, ImageSource> Cache = new();
    static readonly SemaphoreSlim Gate = new(4); // quatre téléchargements à la fois au plus

    public static ImageSource? TryGet(string url) => url != "" && Cache.TryGetValue(url, out var image) ? image : null;

    /// <summary>L'image, ou null si elle est indisponible (jamais d'exception).</summary>
    public static async Task<ImageSource?> LoadAsync(string url, int pixelWidth)
    {
        if (TryGet(url) is { } cached) return cached;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;

        await Gate.WaitAsync();
        try
        {
            if (TryGet(url) is { } again) return again;
            var bytes = await Http.GetByteArrayAsync(uri);
            if (bytes.Length is 0 or > 3_000_000) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = pixelWidth;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();

            if (Cache.Count > 400) Cache.Clear(); // petite mémoire : on repart de zéro plutôt que de grossir
            Cache[url] = image;
            return image;
        }
        catch { return null; }
        finally { Gate.Release(); }
    }
}
