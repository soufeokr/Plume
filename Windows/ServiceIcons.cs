using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>
/// Vrais logos des services (Spotify, Discord, WhatsApp…) : l'icône que chaque site publie lui-même
/// (balise « apple-touch-icon » ou « icon » de sa page, sinon favicon.ico), téléchargée une seule fois
/// puis gardée dans %AppData%\Plume\icons. En attendant (ou hors ligne), une pastille de couleur s'affiche.
/// </summary>
public static class ServiceIcons
{
    static readonly HttpClient Http = Create();
    static readonly Dictionary<string, Task<ImageSource?>> Pending = new();

    static HttpClient Create()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    /// <summary>Remplace le contenu de la pastille par le logo du site, dès qu'il est disponible.</summary>
    public static async void Apply(Border badge, string pageUrl, bool monochrome = false)
    {
        var image = await GetAsync(pageUrl);
        if (image == null) return;
        badge.Background = Brushes.Transparent;
        if (!monochrome) { badge.Child = new Image { Source = image, Stretch = Stretch.Uniform }; return; }
        // « Icônes GX Messenger » : la silhouette du logo, d'une seule couleur (celle des icônes de la barre)
        var shape = new Border { OpacityMask = new ImageBrush(image) { Stretch = Stretch.Uniform } };
        shape.SetResourceReference(Border.BackgroundProperty, "IconAccent");
        badge.Child = shape;
    }

    public static Task<ImageSource?> GetAsync(string pageUrl)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri)) return Task.FromResult<ImageSource?>(null);
        lock (Pending)
        {
            if (!Pending.TryGetValue(uri.Host, out var task)) Pending[uri.Host] = task = LoadAsync(uri);
            return task;
        }
    }

    static string CacheFile(string host) => Path.Combine(Storage.IconFolder, "service-" + host + ".png");

    static async Task<ImageSource?> LoadAsync(Uri page)
    {
        var file = CacheFile(page.Host);
        try
        {
            if (File.Exists(file)) return Decode(await File.ReadAllBytesAsync(file));
        }
        catch { }

        foreach (var candidate in await CandidatesAsync(page))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(candidate);
                if (bytes.Length < 100 || bytes.Length > 2_000_000) continue;
                var image = Decode(bytes);
                if (image is not BitmapSource bmp || bmp.PixelWidth < 16) continue;
                try
                {
                    Directory.CreateDirectory(Storage.IconFolder);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var output = File.Create(file);
                    encoder.Save(output);
                }
                catch { }
                return image;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Icônes déclarées par la page (les plus grandes d'abord), puis /favicon.ico.</summary>
    static async Task<List<Uri>> CandidatesAsync(Uri page)
    {
        var list = new List<(int Score, Uri Url)>();
        try
        {
            var html = await Http.GetStringAsync(page);
            foreach (Match link in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var tag = link.Value;
                var rel = Regex.Match(tag, @"rel\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
                if (!rel.Contains("icon")) continue;
                var href = Regex.Match(tag, @"href\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase).Groups[1].Value;
                if (href == "" || href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || href.StartsWith("data:")) continue;
                if (!Uri.TryCreate(page, System.Net.WebUtility.HtmlDecode(href), out var url) || url.Scheme != Uri.UriSchemeHttps) continue;
                var sizes = Regex.Match(tag, @"sizes\s*=\s*[""'](\d+)", RegexOptions.IgnoreCase);
                int score = rel.Contains("apple-touch") ? 180 : sizes.Success ? int.Parse(sizes.Groups[1].Value) : 32;
                list.Add((Math.Min(score, 256), url));
            }
        }
        catch { }
        var result = list.OrderByDescending(c => c.Score).Select(c => c.Url).Distinct().Take(4).ToList();
        result.Add(new Uri(page, "/favicon.ico"));
        return result;
    }

    static ImageSource? Decode(byte[] bytes)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            best.Freeze();
            return best;
        }
        catch { return null; }
    }
}
