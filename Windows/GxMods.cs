using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Plume;

/// <summary>Un GX Mod installé (format officiel d'Opera GX : manifest.json + fichiers).</summary>
public class GxMod
{
    public string Id { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";
    public string? IconPath { get; init; }
    public JsonElement Payload { get; init; }

    public bool Has(string key) => Payload.ValueKind == JsonValueKind.Object && Payload.TryGetProperty(key, out _);

    /// <summary>Contenu du mod en quelques mots (« thème, fond d'écran, sons »).</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Has("theme")) parts.Add("thème");
            if (Has("wallpaper")) parts.Add("fond d'écran");
            if (Has("browser_sounds")) parts.Add("sons");
            if (Has("keyboard_sounds")) parts.Add("clavier");
            if (Has("background_music")) parts.Add("musique");
            if (Has("page_styles")) parts.Add("styles de sites");
            if (Has("shaders")) parts.Add("shaders");
            return parts.Count == 0 ? "vide" : string.Join(", ", parts);
        }
    }

    public string File(string relative) => Path.GetFullPath(Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Le fichier est bien dans le dossier du mod (pas de « ../ » qui en sortirait).</summary>
    public bool Inside(string fullPath) =>
        fullPath.StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// GX Mods : installation depuis un fichier .crx / .zip (ou un dossier), activation, et lecture de ce que
/// chaque mod apporte (thème, fond d'écran, sons, musique, styles de sites). Le dernier mod activé l'emporte.
/// </summary>
public static class GxMods
{
    public static string Folder => Path.Combine(Settings.Folder, "mods");
    public static List<GxMod> Installed { get; } = new();
    public static event Action? Changed;

    public static IEnumerable<GxMod> Enabled =>
        App.Settings.EnabledMods.Select(id => Installed.FirstOrDefault(m => m.Id == id)).Where(m => m != null)!;

    public static void Load()
    {
        Installed.Clear();
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var dir in Directory.EnumerateDirectories(Folder))
                if (Read(dir) is { } mod) Installed.Add(mod);
        }
        catch { }
        App.Settings.EnabledMods.RemoveAll(id => Installed.All(m => m.Id != id));
    }

    static GxMod? Read(string dir)
    {
        try
        {
            var manifest = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifest)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            });
            var root = doc.RootElement;
            if (!root.TryGetProperty("mod", out var mod) || !mod.TryGetProperty("payload", out var payload)) return null;

            string Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var locale = Messages(dir, Str(root, "default_locale"));
            string Loc(string s)
            {
                var m = Regex.Match(s, "^__MSG_(.+)__$");
                return m.Success && locale.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var t) ? t : s;
            }

            string author = "";
            if (root.TryGetProperty("developer", out var dev) && dev.ValueKind == JsonValueKind.Object) author = Str(dev, "name");
            if (author == "") author = Str(root, "author");

            string? icon = null;
            if (root.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Object)
                foreach (var p in icons.EnumerateObject().OrderByDescending(p => int.TryParse(p.Name, out var n) ? n : 0))
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        var f = Path.GetFullPath(Path.Combine(dir, p.Value.GetString()!));
                        if (File.Exists(f)) { icon = f; break; }
                    }

            return new GxMod
            {
                Id = Path.GetFileName(dir), Folder = dir,
                Name = Loc(Str(root, "name")) is { Length: > 0 } n ? n : Path.GetFileName(dir),
                Description = Loc(Str(root, "description")), Author = author, Version = Str(root, "version"),
                IconPath = icon, Payload = payload.Clone(),
            };
        }
        catch { return null; }
    }

    /// <summary>Textes traduits (_locales/xx/messages.json) : français si présent, sinon la langue par défaut.</summary>
    static Dictionary<string, string> Messages(string dir, string defaultLocale)
    {
        var result = new Dictionary<string, string>();
        foreach (var lang in new[] { "fr", defaultLocale, "en" })
        {
            if (string.IsNullOrEmpty(lang)) continue;
            var file = Path.Combine(dir, "_locales", lang, "messages.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Value.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                        result[p.Name.ToLowerInvariant()] = m.GetString() ?? "";
                return result;
            }
            catch { }
        }
        return result;
    }

    /// <summary>Installe un mod depuis un fichier .crx, .zip, ou un dossier contenant manifest.json.</summary>
    public static GxMod Install(string path)
    {
        Directory.CreateDirectory(Folder);
        var temp = Path.Combine(Path.GetTempPath(), "plume-mod-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (Directory.Exists(path)) CopyDir(path, temp);
            else
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length > 400 * 1024 * 1024) throw new InvalidOperationException("Ce mod est trop gros (plus de 400 Mo).");
                using var zip = new ZipArchive(new MemoryStream(ZipPart(bytes)), ZipArchiveMode.Read);
                zip.ExtractToDirectory(temp); // refuse les chemins qui sortiraient du dossier
            }

            // manifest.json à la racine, ou dans un unique sous-dossier
            var root = temp;
            if (!File.Exists(Path.Combine(root, "manifest.json")))
                root = Directory.EnumerateFiles(temp, "manifest.json", SearchOption.AllDirectories)
                    .Select(f => Path.GetDirectoryName(f)).OrderBy(d => d!.Length).FirstOrDefault() ?? root;
            var probe = Read(root) ?? throw new InvalidOperationException("Ce fichier n'est pas un GX Mod (manifest.json sans « mod »).");

            var id = Slug(probe.Name) + "-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(probe.Name + probe.Author)))[..6].ToLowerInvariant();
            var dest = Path.Combine(Folder, id);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            CopyDir(root, dest);

            Load();
            var mod = Installed.First(m => m.Id == id);
            if (!App.Settings.EnabledMods.Contains(id)) App.Settings.EnabledMods.Add(id);
            App.Settings.Save();
            Changed?.Invoke();
            return mod;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    public static void Remove(GxMod mod)
    {
        App.Settings.EnabledMods.Remove(mod.Id);
        App.Settings.Save();
        GxSounds.Reset();
        try { Directory.Delete(mod.Folder, true); } catch { }
        Load();
        Changed?.Invoke();
    }

    public static void SetEnabled(GxMod mod, bool on)
    {
        App.Settings.EnabledMods.Remove(mod.Id);
        if (on) App.Settings.EnabledMods.Add(mod.Id);
        App.Settings.Save();
        GxSounds.Reset();
        Changed?.Invoke();
    }

    /// <summary>Paquet CRX (en-tête « Cr24 » version 2 ou 3) : renvoie l'archive zip qui suit l'en-tête.</summary>
    internal static byte[] ZipPart(byte[] b)
    {
        if (b.Length < 16 || b[0] != 'C' || b[1] != 'r' || b[2] != '2' || b[3] != '4') return b;
        int version = BitConverter.ToInt32(b, 4);
        int offset = version == 3
            ? 12 + BitConverter.ToInt32(b, 8)
            : 16 + BitConverter.ToInt32(b, 8) + BitConverter.ToInt32(b, 12);
        if (offset <= 0 || offset >= b.Length) throw new InvalidOperationException("Paquet .crx illisible.");
        return b[offset..];
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    static string Slug(string s)
    {
        var slug = Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "mod" : slug.Length > 30 ? slug[..30] : slug;
    }

    // ───────── Ce que les mods activés apportent ─────────

    static List<string>? Files(GxMod mod, JsonElement list)
    {
        if (list.ValueKind == JsonValueKind.String) list = JsonDocument.Parse($"[{JsonSerializer.Serialize(list.GetString())}]").RootElement;
        if (list.ValueKind != JsonValueKind.Array) return null;
        var result = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            var rel = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
            if (rel == "") { result.Add(""); continue; } // entrée vide : pas de son
            var full = mod.File(rel);
            if (mod.Inside(full) && File.Exists(full)) result.Add(full);
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>Fichiers d'un son (section browser_sounds ou keyboard_sounds), ou null pour le son par défaut.</summary>
    public static List<string>? SoundFiles(string section, string kind)
    {
        foreach (var mod in Enabled.Reverse())
            if (mod.Payload.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object &&
                s.TryGetProperty(kind, out var list) && Files(mod, list) is { } files)
                return files;
        return null;
    }

    public static List<string> MusicTracks()
    {
        foreach (var mod in Enabled.Reverse())
            if (mod.Payload.TryGetProperty("background_music", out var m) && Files(mod, m) is { } files)
            {
                files.RemoveAll(f => f == "");
                if (files.Count > 0) return files;
            }
        return new();
    }

    /// <summary>Couleurs du thème du mod (accent et fond), pour le mode clair ou sombre.</summary>
    public static (Color? Accent, Color? Secondary) Theme(bool light)
    {
        foreach (var mod in Enabled.Reverse())
        {
            if (!mod.Payload.TryGetProperty("theme", out var theme) || theme.ValueKind != JsonValueKind.Object) continue;
            if (!theme.TryGetProperty(light ? "light" : "dark", out var t) && !theme.TryGetProperty(light ? "dark" : "light", out t)) continue;
            return (Hsl(t, "gx_accent"), Hsl(t, "gx_secondary_base"));
        }
        return (null, null);
    }

    static Color? Hsl(JsonElement t, string key)
    {
        if (!t.TryGetProperty(key, out var c) || c.ValueKind != JsonValueKind.Object) return null;
        double N(string k) => c.TryGetProperty(k, out var v) && v.TryGetDouble(out var d) ? d : 0;
        return Plume.Theme.FromHsl(N("h"), N("s"), N("l"));
    }

    public record WallpaperInfo(string File, string? Poster, string? TextColor, string? TextShadow);

    public static WallpaperInfo? Wallpaper(bool light)
    {
        foreach (var mod in Enabled.Reverse())
        {
            if (!mod.Payload.TryGetProperty("wallpaper", out var w) || w.ValueKind != JsonValueKind.Object) continue;
            if (!w.TryGetProperty(light ? "light" : "dark", out var v) && !w.TryGetProperty(light ? "dark" : "light", out v)) continue;
            string? Get(string k) => v.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
            string? Resolve(string? rel)
            {
                if (string.IsNullOrEmpty(rel)) return null;
                var full = mod.File(rel);
                return mod.Inside(full) && System.IO.File.Exists(full) ? full : null;
            }
            if (Resolve(Get("image")) is { } image)
                return new WallpaperInfo(image, Resolve(Get("first_frame")), Get("text_color"), Get("text_shadow"));
        }
        return null;
    }

    /// <summary>Noms des shaders des mods (écrits pour le moteur d'Opera : affichés, mais non exécutables).</summary>
    public static List<string> ShaderNames()
    {
        var names = new List<string>();
        foreach (var mod in Enabled)
            if (mod.Payload.TryGetProperty("shaders", out var s) && s.ValueKind == JsonValueKind.Object)
                foreach (var p in s.EnumerateObject()) names.Add(p.Name);
        return names;
    }

    // ───────── Styles de sites (page_styles) ─────────

    static readonly Dictionary<string, string> CssCache = new();

    /// <summary>CSS des mods activés pour cette adresse, avec les couleurs d'Opera GX remplacées par celles de Plume.</summary>
    public static string PageCss(string url, Color accent, Color background)
    {
        var sb = new StringBuilder();
        if (!App.Settings.WebModding) return ""; // « Web modding » coupé dans la Configuration facile
        foreach (var mod in Enabled)
        {
            if (!mod.Payload.TryGetProperty("page_styles", out var styles) || styles.ValueKind != JsonValueKind.Array) continue;
            foreach (var style in styles.EnumerateArray())
            {
                if (!style.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Array) continue;
                if (!matches.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String && Matches(m.GetString()!, url))) continue;
                if (!style.TryGetProperty("css", out var css) || Files(mod, css) is not { } files) continue;
                foreach (var file in files.Where(f => f != "")) sb.AppendLine(LoadCss(mod, file));
            }
        }
        if (sb.Length == 0) return "";
        return SubstituteColors(sb.ToString(), accent, background);
    }

    /// <summary>Motifs d'adresse des extensions Chromium (« *://*.exemple.com/* », « &lt;all_urls&gt; »).</summary>
    static bool Matches(string pattern, string url)
    {
        if (pattern == "<all_urls>") return url.StartsWith("http");
        var m = Regex.Match(pattern, @"^(\*|https?)://([^/]*)(/.*)?$");
        if (!m.Success || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var scheme = m.Groups[1].Value;
        if (scheme != "*" && scheme != u.Scheme) return false;
        if (u.Scheme != "http" && u.Scheme != "https") return false;
        var host = m.Groups[2].Value.ToLowerInvariant();
        var h = u.Host.ToLowerInvariant();
        bool hostOk = host == "*" || host == h || (host.StartsWith("*.") && (h == host[2..] || h.EndsWith(host[1..])));
        if (!hostOk) return false;
        var path = m.Groups[3].Success ? m.Groups[3].Value : "/*";
        var rx = "^" + Regex.Escape(path).Replace("\\*", ".*") + "$";
        return Regex.IsMatch(u.PathAndQuery, rx);
    }

    static string LoadCss(GxMod mod, string file)
    {
        if (CssCache.TryGetValue(file, out var cached)) return cached;
        string css;
        try { css = File.ReadAllText(file); } catch { return ""; }
        // Images du mod (url(relative)) intégrées à la feuille : un site ne peut pas lire les fichiers de Plume
        var dir = Path.GetDirectoryName(file)!;
        css = Regex.Replace(css, @"url\(\s*(['""]?)([^'"")]+)\1\s*\)", m =>
        {
            var rel = m.Groups[2].Value;
            if (Regex.IsMatch(rel, "^(https?:|data:|#)", RegexOptions.IgnoreCase)) return m.Value;
            var full = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!mod.Inside(full) || !File.Exists(full) || new FileInfo(full).Length > 3 * 1024 * 1024) return m.Value;
            var mime = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp",
                ".svg" => "image/svg+xml", ".woff2" => "font/woff2", ".woff" => "font/woff", ".ttf" => "font/ttf",
                _ => "application/octet-stream",
            };
            return $"url(\"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(full))}\")";
        });
        CssCache[file] = css;
        return css;
    }

    /// <summary>env(-opera-gx-accent-color), -r/-g/-b, -h/-s/-l, et pareil pour -background-color.</summary>
    public static string SubstituteColors(string css, Color accent, Color background)
    {
        string Replace(string s, string name, Color c)
        {
            var (h, sat, l) = Plume.Theme.ToHsl(c);
            s = s.Replace($"env({name})", $"rgb({c.R}, {c.G}, {c.B})");
            s = s.Replace($"env({name}-r)", c.R.ToString()).Replace($"env({name}-g)", c.G.ToString()).Replace($"env({name}-b)", c.B.ToString());
            s = s.Replace($"env({name}-h)", ((int)h).ToString()).Replace($"env({name}-s)", (int)sat + "%").Replace($"env({name}-l)", (int)l + "%");
            return s;
        }
        css = Replace(css, "-opera-gx-accent-color", accent);
        css = Replace(css, "-opera-gx-background-color", background);
        return css;
    }
}
