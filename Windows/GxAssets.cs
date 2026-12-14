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
