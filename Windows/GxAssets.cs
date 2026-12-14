using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Ressources d'Opera GX lues directement dans l'installation d'Opera GX de l'ordinateur, s'il y en a une
/// (rien n'est copié dans Plume ni redistribué) : les polices de l'interface GX — « Underwave » pour les titres
/// et « Inter » pour le texte. Sans Opera GX installé, Plume garde ses polices de remplacement.
/// </summary>
public static class GxAssets
{
    /// <summary>Dossier de la version d'Opera GX la plus récente (null si Opera GX n'est pas installé).</summary>
    public static string? InstallFolder { get; } = FindInstall();

    public static string? FontsFolder =>
        InstallFolder is { } d && Directory.Exists(Path.Combine(d, "resources", "fonts")) ? Path.Combine(d, "resources", "fonts") : null;

    /// <summary>Police du texte des pages GX (Inter), null si Opera GX n'est pas installé.</summary>
    public static FontFamily? BodyFont { get; private set; }

    public static bool HasUnderwave => FontsFolder is { } f && File.Exists(Path.Combine(f, "Underwave-Bold.ttf"));
    public static bool HasInter => FontsFolder is { } f && File.Exists(Path.Combine(f, "Inter-Regular.ttf"));

    static string? FindInstall()
    {
        try
        {
            var roots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Opera GX"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Opera GX"),
            };
            foreach (var root in roots.Where(Directory.Exists))
            {
                // Dossiers « 142.0.6098.36 » : le plus récent qui contient opera.pak
                var best = Directory.EnumerateDirectories(root)
                    .Select(d => (Dir: d, Ok: Version.TryParse(Path.GetFileName(d), out var v), V: v))
                    .Where(x => x.Ok && File.Exists(Path.Combine(x.Dir, "opera.pak")))
                    .OrderByDescending(x => x.V)
                    .FirstOrDefault();
                if (best.Dir != null) return best.Dir;
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Remplace les polices de Plume par celles d'Opera GX quand elles sont là : titres et menus en Underwave,
    /// texte en Inter (les polices de remplacement restent derrière, au cas où).
    /// </summary>
    public static void ApplyFonts(ResourceDictionary res)
    {
        try
        {
            if (FontsFolder is not { } folder) return;
            var baseUri = new Uri(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar);
            if (HasUnderwave)
            {
                var head = new FontFamily(baseUri, "./#UNDERWAVE, Bahnschrift");
                res["HeadFont"] = head;
                res["GxFont"] = head;
            }
            // Inter : seulement dans les pages et panneaux GX (GxShell), pas dans la barre d'onglets ni la barre d'adresse
            if (HasInter) BodyFont = new FontFamily(baseUri, "./#Inter, Segoe UI Variable Text, Segoe UI");
        }
        catch { /* police illisible : on garde celles de Plume */ }
    }

    /// <summary>Calques du fond d'écran animé d'Opera GX copiés pour la page de démarrage (dans le profil de l'utilisateur).</summary>
    public static bool WallpaperReady { get; private set; }

    /// <summary>
    /// Fond d'écran d'Opera GX : il est rangé dans opera.pak sous forme de calques WebP de 2560 × 1440 (une image
    /// de base sombre, une claire, et des calques transparents que GX colore avec l'accent). On les recopie depuis
    /// l'installation de GX de cet ordinateur — reconnus à leur format et à leur taille, pas à leur numéro, qui
    /// change d'une version de GX à l'autre — et la page de démarrage les assemble comme GX.
    /// </summary>
    public static void ExtractWallpaper(string pageFolder)
    {
        try
        {
            if (InstallFolder is not { } dir) return;
            var pak = Path.Combine(dir, "opera.pak");
            var dest = Path.Combine(pageFolder, "gxwall");
            var marker = Path.Combine(dest, "source.txt");
            var stamp = dir + "|" + new FileInfo(pak).Length;
            if (File.Exists(marker) && File.ReadAllText(marker) == stamp && File.Exists(Path.Combine(dest, "list.json")))
            {
                WallpaperReady = true;
                return;
            }
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.CreateDirectory(dest);

            using var fs = new FileStream(pak, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);
            uint version = br.ReadUInt32();
            int count, headerSize;
            if (version == 5) { br.ReadUInt32(); count = br.ReadUInt16(); br.ReadUInt16(); headerSize = 12; }
            else if (version == 4) { count = (int)br.ReadUInt32(); br.ReadByte(); headerSize = 9; }
            else return;
            fs.Position = headerSize;
            var offsets = new uint[count + 1];
            for (int i = 0; i <= count; i++) { br.ReadUInt16(); offsets[i] = br.ReadUInt32(); }

            var files = new List<string>();
            var head = new byte[30];
            for (int i = 0; i < count; i++)
            {
                long start = offsets[i], length = offsets[i + 1] - offsets[i];
                if (length < 100_000 || length > 20_000_000) continue;
                fs.Position = start;
                if (fs.Read(head, 0, 30) < 30) continue;
                if (head[0] != 'R' || head[1] != 'I' || head[2] != 'F' || head[3] != 'F' || head[8] != 'W' || head[9] != 'E' || head[10] != 'B' || head[11] != 'P') continue;
                var (w, h) = WebpSize(head);
                if (w != 2560 || h != 1440) continue;
                var bytes = new byte[length];
                fs.Position = start;
                fs.ReadExactly(bytes);
                var name = $"l{files.Count}.webp";
                File.WriteAllBytes(Path.Combine(dest, name), bytes);
                files.Add(name);
            }
            if (files.Count < 3) return;
            File.WriteAllText(Path.Combine(dest, "list.json"), System.Text.Json.JsonSerializer.Serialize(files));
            File.WriteAllText(marker, stamp);
            WallpaperReady = true;
        }
        catch { WallpaperReady = false; }
    }

    static (int W, int H) WebpSize(byte[] b)
    {
        // VP8X : largeur-1 et hauteur-1 sur 24 bits ; VP8L : 14 bits chacune ; VP8 : 14 bits après la signature
        if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == 'X')
            return (1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
        if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == 'L')
        {
            int bits = b[21] | b[22] << 8 | b[23] << 16 | b[24] << 24;
            return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
        }
        if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == ' ')
            return ((b[26] | b[27] << 8) & 0x3FFF, (b[28] | b[29] << 8) & 0x3FFF);
        return (0, 0);
    }

    /// <summary>
    /// Copie locale des polices pour la page de démarrage (servie par Plume, qui ne peut pas lire C:\ directement).
    /// La copie reste dans le profil de l'utilisateur.
    /// </summary>
    public static void CopyFontsForPages(string pageFolder)
    {
        try
        {
            if (FontsFolder is not { } folder) return;
            var dest = Path.Combine(pageFolder, "gxfonts");
            Directory.CreateDirectory(dest);
            foreach (var name in new[] { "Underwave-Bold.ttf", "Inter-Regular.ttf", "Inter-Medium.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf" })
            {
                var src = Path.Combine(folder, name);
                var dst = Path.Combine(dest, name);
                if (File.Exists(src) && (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(src).Length)) File.Copy(src, dst, true);
            }
        }
        catch { }
    }
}
