using System.IO;
using System.Text.Json;

namespace Plume;

/// <summary>
/// Page de démarrage façon Opera GX (Speed Dial) : servie depuis %AppData%\Plume\start, avec ses raccourcis,
/// son fond d'écran (généré, image ou vidéo perso, ou celui d'un GX Mod) dans config.js.
/// </summary>
public static class StartPage
{
    public static string Folder => Path.Combine(Settings.Folder, "start");
    static string WallFolder => Path.Combine(Folder, "wall");
    static string IconFolder => Path.Combine(Folder, "icons");

    /// <summary>Fonds générés par la page elle-même (CSS / canvas) : aucun fichier.</summary>
    public static readonly (string Id, string Name, bool Animated)[] BuiltIn =
    {
        ("gx", "Fond d'écran GX", false),
        ("vagues", "Vagues GX", true),
        ("aurore", "Aurore", true),
        ("synthwave", "Synthwave", true),
        ("particules", "Particules", true),
        ("nebuleuse", "Nébuleuse", false),
        ("uni", "Uni", false),
    };

    /// <summary>Copie les pages de Plume et écrit la configuration. Appelé au démarrage et à chaque changement.</summary>
    public static void Prepare()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var source = Path.Combine(AppContext.BaseDirectory, "start");
            if (Directory.Exists(source))
                foreach (var file in Directory.EnumerateFiles(source))
                    File.Copy(file, Path.Combine(Folder, Path.GetFileName(file)), true);
            GxAssets.CopyFontsForPages(Folder);
            GxAssets.ExtractWallpaper(Folder);
            WriteConfig();
        }
        catch { }
    }

    public static void WriteConfig()
    {
        try
        {
            Directory.CreateDirectory(IconFolder);
            var s = App.Settings;
            bool light = ThemeManager.Current.IsLight;

            // Fond d'écran : mod activé > choix de l'utilisateur
            object wall;
            var modWall = s.Wallpaper == "mod" ? GxMods.Wallpaper(light) : null;
            if (modWall != null)
            {
                wall = new
                {
                    kind = IsVideo(modWall.File) ? "video" : "image",
                    src = CopyWall(modWall.File, "mod"),
                    poster = modWall.Poster != null ? CopyWall(modWall.Poster, "mod-poster") : null,
                    text = modWall.TextColor, shadow = modWall.TextShadow,
                };
            }
            else if (s.Wallpaper == "custom" && s.WallpaperFile != "" && File.Exists(Path.Combine(WallFolder, s.WallpaperFile)))
                wall = new { kind = IsVideo(s.WallpaperFile) ? "video" : "image", src = "wall/" + s.WallpaperFile };
            else
                wall = new { kind = "css", id = s.Wallpaper == "gx" ? (GxAssets.WallpaperReady ? "gx" : "vagues") : BuiltIn.Any(b => b.Id == s.Wallpaper) ? s.Wallpaper : "vagues" };
            if (!s.ShowWallpaper) wall = new { kind = "css", id = "uni" };

            var tiles = s.SpeedDial.Select(t => new { t = t.Title, u = t.Url, i = TileIcon(t.Url) }).ToList();
            // « Suggestions » : les sites les plus visités qui ne sont pas déjà des raccourcis
            var dialHosts = s.SpeedDial.Select(t => Uri.TryCreate(t.Url, UriKind.Absolute, out var u) ? u.Host : "").ToHashSet();
            var suggestions = HistoryStore.Items.AsEnumerable().Reverse().Take(1500)
                .Where(e => Uri.TryCreate(e.Url, UriKind.Absolute, out _))
                .GroupBy(e => new Uri(e.Url).Host)
                .Where(g => g.Key != "" && !dialHosts.Contains(g.Key))
                .OrderByDescending(g => g.Count()).Take(5)
                .Select(g => new { t = g.Key.StartsWith("www.") ? g.Key[4..] : g.Key, u = "https://" + g.Key + "/", i = TileIcon("https://" + g.Key + "/") })
                .ToList();
            bool custom = s.StartUi == "custom";
            var ui = new
            {
                opacity = custom ? s.StartOpacity : 1.0,
                blur = custom ? s.StartBlur : 12,
                elem = custom ? s.StartElementBg : 0,
            };
            var layout = new
            {
                size = s.TileSize, cols = s.DialColumns, sugg = s.ShowSuggestions, search = s.ShowStartSearch, hover = s.TileAnimation,
                focus = s.FocusMode, pos = s.QuickAccessPosition, names = s.ShowTileNames,
                vignette = s.StartUi == "custom" ? s.StartVignette : 0,
            };
            var config = new { tiles, suggestions, wall, ui, layout, anim = s.LiveWallpaper && !BatterySaver.Active };
            File.WriteAllText(Path.Combine(Folder, "config.js"),
                "window.PLUME_CONFIG = " + JsonSerializer.Serialize(config) + ";\n");
        }
        catch { }
    }

    static bool IsVideo(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".webm" or ".mp4" or ".m4v" or ".ogv" or ".mov";

    /// <summary>Copie un fichier de fond dans le dossier de la page (elle ne lit que ses propres fichiers).</summary>
    static string CopyWall(string file, string prefix)
    {
        Directory.CreateDirectory(WallFolder);
        var name = prefix + Path.GetExtension(file).ToLowerInvariant();
        var dest = Path.Combine(WallFolder, name);
        var info = new FileInfo(file);
        var existing = new FileInfo(dest);
        if (!existing.Exists || existing.Length != info.Length || existing.LastWriteTimeUtc < info.LastWriteTimeUtc)
            File.Copy(file, dest, true);
        return "wall/" + name + "?v=" + info.Length;
    }

    /// <summary>Fond personnalisé choisi par l'utilisateur (image ou vidéo).</summary>
    public static void SetCustomWallpaper(string file)
    {
        Directory.CreateDirectory(WallFolder);
        foreach (var old in Directory.EnumerateFiles(WallFolder, "custom*")) { try { File.Delete(old); } catch { } }
        var name = "custom-" + DateTime.UtcNow.Ticks % 100000 + Path.GetExtension(file).ToLowerInvariant();
        File.Copy(file, Path.Combine(WallFolder, name), true);
        App.Settings.WallpaperFile = name;
        App.Settings.Wallpaper = "custom";
        App.Settings.Save();
        WriteConfig();
    }

    /// <summary>Icône du site si Plume l'a déjà vue (aucune requête vers un service d'icônes).</summary>
    static string? TileIcon(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var cached = Storage.SiteIconPath(u.Host);
        if (!File.Exists(cached)) return null;
        var name = Path.GetFileName(cached);
        var dest = Path.Combine(IconFolder, name);
        try { if (!File.Exists(dest)) File.Copy(cached, dest, true); } catch { return null; }
        return "icons/" + name;
    }

    /// <summary>
    /// Actions de la page (https://plume.local/action/…), acceptées seulement depuis la page de démarrage elle-même.
    /// Renvoie true si la page doit être rechargée.
    /// </summary>
    public static bool HandleAction(string path, Func<string, string?> query)
    {
        var dial = App.Settings.SpeedDial;
        switch (path)
        {
            case "/action/dial-add":
                var url = query("u")?.Trim() ?? "";
                if (url == "") return false;
                if (!url.Contains("://")) url = "https://" + url;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return false;
                var title = query("t")?.Trim();
                if (string.IsNullOrEmpty(title)) title = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
                if (dial.Count < 40) dial.Add(new SpeedDialTile { Title = title.Length > 40 ? title[..40] : title, Url = u.AbsoluteUri });
                break;
            case "/action/dial-del":
                if (int.TryParse(query("i"), out var i) && i >= 0 && i < dial.Count) dial.RemoveAt(i);
                break;
            case "/action/dial-move":
                if (int.TryParse(query("i"), out var from) && int.TryParse(query("to"), out var to) &&
                    from >= 0 && from < dial.Count && to >= 0 && to < dial.Count && from != to)
                {
                    var tile = dial[from];
                    dial.RemoveAt(from);
                    dial.Insert(to, tile);
                }
                break;
            case "/action/dial-reset":
                dial.Clear();
                dial.AddRange(SpeedDialTile.Defaults());
                break;
            default:
                return false;
        }
        App.Settings.Save();
        WriteConfig();
        return true;
    }
}
