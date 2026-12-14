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
    /// <summary>
    /// Pictogrammes d'une couleur pour les messageries (« Icônes GX Messenger ») : dessinés au trait, comme les
    /// autres icônes de la barre. La silhouette du logo téléchargé donnait un rond ou un carré plein quand le logo
    /// a un fond opaque.
    /// </summary>
    static readonly (string Host, string Data)[] Glyphs =
    {
        ("discord", "M7.5,6.5 Q12,5 16.5,6.5 L19,15 Q16.8,17.5 14.8,17.3 L13.8,15.6 Q12,16.1 10.2,15.6 L9.2,17.3 Q7.2,17.5 5,15 Z M9.6,11.6 L9.6,11.7 M14.4,11.6 L14.4,11.7"),
        ("whatsapp", "M4.5,19.5 L5.6,15.6 A7.6,7.6 0 1 1 8.6,18.5 Z M9.3,9 Q9,11 11,13 Q13,15 15,14.6"),
        ("messenger", "M12,4 C16.6,4 20,7.2 20,11.4 C20,15.6 16.6,18.8 12,18.8 C11.2,18.8 10.4,18.7 9.7,18.5 L6.5,20 L6.5,17 C4.9,15.6 4,13.6 4,11.4 C4,7.2 7.4,4 12,4 Z M8,13 L10.8,10.2 L13.2,12.2 L16,9.4"),
        ("telegram", "M3.5,11.2 L20,4.6 L17.2,19.2 L11.6,15 M3.5,11.2 L8.6,13 L17,7.6 L10.8,13.8 L11.6,15 L9.4,17.6 L8.6,13"),
        ("twitch", "M5.5,4 H19 V13.5 L15.2,17.2 H11.6 L8.8,20 V17.2 H5.5 Z M10.6,8 V11.8 M14.6,8 V11.8"),
        ("spotify", "M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M7.2,9.6 Q12.4,8 16.9,10.4 M7.8,12.6 Q12,11.5 15.8,13.3 M8.4,15.4 Q11.7,14.6 14.6,16"),
        ("instagram", "M8,4 H16 Q20,4 20,8 V16 Q20,20 16,20 H8 Q4,20 4,16 V8 Q4,4 8,4 Z M12,8.4 A3.6,3.6 0 1 1 11.99,8.4 Z M16.6,7.3 L16.6,7.4"),
        ("x.com", "M5,4.5 H9 L19,19.5 H15 Z M18.5,4.5 L13.4,10.4 M10.6,13.6 L5.5,19.5"),
        ("twitter", "M5,4.5 H9 L19,19.5 H15 Z M18.5,4.5 L13.4,10.4 M10.6,13.6 L5.5,19.5"),
        ("tiktok", "M13,4 V15 A3.5,3.5 0 1 1 9.5,11.5 M13,4 Q14,7.6 18,8"),
        ("vk.com", "M4,7.5 Q5.5,15.8 11.2,16.5 V13 Q13.6,13.2 15.4,16.5 H19 Q17.8,13 15.2,11.6 Q17.4,10 18.4,7.5 H15.2 Q14,10.4 11.2,11 V7.5 H8.4 V13.6 Q6.6,12.4 6.6,7.5 Z"),
        ("slack", "M9.5,4 V12 M14.5,12 V20 M4,14.5 H12 M12,9.5 H20 M9.5,4 A1.5,1.5 0 0 1 11,5.5 M14.5,20 A1.5,1.5 0 0 1 13,18.5"),
    };

    static string? GlyphFor(string pageUrl)
    {
        var url = pageUrl.ToLowerInvariant();
        foreach (var (host, data) in Glyphs) if (url.Contains(host)) return data;
        return null;
    }

    public static async void Apply(Border badge, string pageUrl, bool monochrome = false)
    {
        if (monochrome)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(GlyphFor(pageUrl) ?? "M5,6 Q5,4.5 6.5,4.5 H17.5 Q19,4.5 19,6 V14 Q19,15.5 17.5,15.5 H10 L6,19 V15.5 Q5,15.5 5,14 Z"),
                Width = 24, Height = 24, StrokeThickness = 1.9, Fill = Brushes.Transparent,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            };
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "IconAccent");
            badge.Background = Brushes.Transparent;
            badge.Child = new Viewbox { Child = path, Stretch = Stretch.Uniform };
            return;
        }
        var image = await GetAsync(pageUrl);
        if (image == null) return;
        badge.Background = Brushes.Transparent;
        badge.Child = new Image { Source = image, Stretch = Stretch.Uniform };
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
