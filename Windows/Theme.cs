using System.Windows;
using System.Windows.Media;

namespace Plume;

/// <summary>Un thème de couleurs de l'interface (les couleurs sont au format #RRGGBB).</summary>
public record Theme(
    string Key, string Name, bool IsLight,
    string BgDeep, string BgPanel, string BgHover, string BgInput, string Border,
    string TextMain, string TextDim, string Accent)
{
    public static readonly Theme[] All =
    {
        // Les 13 thèmes d'Opera GX, dans son ordre, avec ses couleurs (accent + couleur secondaire en TSL)
        Gx("gx-classic", "GX Classic", 347, 96, 55, 258, 24),
        Gx("ultraviolet", "Ultraviolet", 259, 86.7, 61.2, 245, 14.7),
        Gx("sub-zero", "Sub Zero", 230, 83, 60, 235, 10.7),
        Gx("frutti-di-mare", "Frutti Di Mare", 0, 100, 72, 230, 40),
        Gx("purple-haze", "Purple Haze", 85, 100, 61.7, 272, 29.2),
        Gx("vaporwave", "Vaporwave", 171, 100, 44.9, 300, 21.3),
        Gx("rose-quartz", "Rose Quartz", 348, 100, 72, 315, 25),
        Gx("coming-soon", "Coming Soon", 56, 100, 46.7, 187, 39),
        Gx("hackerman", "Hackerman", 135, 100, 46.5, 140, 12.1),
        Gx("lambda", "Lambda", 36, 100, 50, 164, 8),
        Gx("after-eight", "After Eight", 160, 80, 64, 28, 12),
        Gx("pay-to-win", "Pay-To-Win", 43, 90.4, 65, 40, 12.4),
        Gx("white-wolf", "White Wolf", 0, 0, 80, 0, 0),
        // Thèmes propres à Plume
        new("rubis",     "Rubis",     false, "#0E0C15", "#17141F", "#241F30", "#0A0910", "#2A2537", "#EDEAF5", "#8D869E", "#FA1E4E"),
        new("amethyste", "Améthyste", false, "#0F0B18", "#191326", "#261D3A", "#0A0712", "#31264A", "#EEE9FA", "#9187AB", "#A970FF"),
        new("neon",      "Néon",      false, "#070D0A", "#0E1712", "#16251D", "#050A07", "#1E3328", "#E4F5EC", "#7E9C8C", "#1EF28F"),
        new("lagon",     "Lagon",     false, "#061116", "#0C1B22", "#132A34", "#040C10", "#1A3742", "#E3F3F8", "#7B9BA6", "#00D2FF"),
        new("ambre",     "Ambre",     false, "#110D07", "#1B150D", "#2A2114", "#0B0804", "#3A2D1A", "#F7EFE2", "#A6977F", "#FFAA1F"),
        new("sakura",    "Sakura",    false, "#130A10", "#1E1119", "#2D1A26", "#0C060A", "#3B2233", "#F8E9F2", "#A88B9C", "#FF5FA8"),
        new("glacier",   "Glacier",   false, "#0A0F16", "#121A24", "#1B2635", "#070B10", "#24344A", "#E6EEF8", "#8494A8", "#6DB6FF"),
        new("nacre",     "Nacre",     true,  "#E9E6EF", "#F7F5FA", "#DEDAE7", "#FFFFFF", "#D2CCDD", "#1B1726", "#6B6580", "#E0144A"),
    };

    public static Theme Find(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All.First(t => t.Key == "lambda");

    /// <summary>
    /// Thème d'Opera GX : toute l'interface est faite de la teinte secondaire à différentes luminosités
    /// (cadre ~2 %, champs 4 %, cartes 8 %, survol 12 %, traits 16 %), comme mesuré sur GX.
    /// </summary>
    static Theme Gx(string key, string name, double ah, double asat, double al, double sh, double ss)
    {
        string C(double l, double sat) => Hex(FromHsl(sh, sat, l));
        return new Theme(key, name, false, C(2.4, ss), C(8, ss), C(12, ss), C(4, ss), C(16, ss),
            C(91, Math.Min(ss, 12)), C(62, Math.Min(ss, 10)), Hex(FromHsl(ah, asat, al)));
    }

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Mélange deux couleurs (t = 0 : a, t = 1 : b).</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Couleur à partir de teinte (0-360), saturation et luminosité (0-100), comme dans les GX Mods.</summary>
    public static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 100) / 100;
        l = Math.Clamp(l, 0, 100) / 100;
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min, h = 0, s = 0;
        if (d > 0)
        {
            s = d / (1 - Math.Abs(2 * l - 1));
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }
        return (h, s * 100, l * 100);
    }

    /// <summary>Palette de l'interface calculée à partir d'une couleur secondaire (« gx_secondary_base »).</summary>
    public Theme WithSecondary(Color secondary)
    {
        var (h, s, l) = ToHsl(secondary);
        string C(double hh, double ss, double ll) => Hex(FromHsl(hh, ss, ll));
        if (IsLight)
            return this with
            {
                BgPanel = C(h, s * 0.5, 97), BgDeep = C(h, s * 0.45, 92), BgHover = C(h, s * 0.45, 87), BgInput = "#FFFFFF",
                Border = C(h, s * 0.35, 82), TextMain = C(h, 25, 12), TextDim = C(h, 12, 42),
            };
        l = Math.Clamp(l, 5, 30);
        return this with
        {
            BgPanel = C(h, s, l), BgDeep = C(h, s, l * 0.62), BgHover = C(h, s, l + 7), BgInput = C(h, s, l * 0.45),
            Border = C(h, s * 0.7, l + 13), TextMain = C(h, 20, 94), TextDim = C(h, 12, 62),
        };
    }
}

/// <summary>Applique le thème choisi à toute l'interface (via les ressources DynamicResource).</summary>
public static class ThemeManager
{
    public static Theme Current { get; private set; } = Theme.All[0];

    /// <summary>Couleur d'accent effective : celle du thème, ou celle forcée dans settings.json.</summary>
    public static Color Accent { get; private set; } = Theme.Parse(Theme.All[0].Accent);

    /// <summary>Déclenché après chaque changement de thème.</summary>
    public static event Action? Changed;

    public static void Apply(Theme theme)
    {
        // Le thème choisi reste la référence (Theme.All) ; Current est la palette réellement affichée
        theme = Theme.Find(theme.Key);
        Accent = Theme.Parse(theme.Accent);
        if (!string.IsNullOrWhiteSpace(App.Settings.AccentColor))
        {
            try { Accent = Theme.Parse(App.Settings.AccentColor); } catch { /* couleur invalide : celle du thème */ }
        }
        // Couleur secondaire (Easy Setup) et GX Mods : le mod activé l'emporte
        Color? secondary = null;
        if (!string.IsNullOrWhiteSpace(App.Settings.SecondaryColor))
        {
            try { secondary = Theme.Parse(App.Settings.SecondaryColor); } catch { }
        }
        var (modAccent, modSecondary) = GxMods.Theme(theme.IsLight);
        if (modAccent is { } ma) Accent = ma;
        if (modSecondary is { } ms) secondary = ms;
        if (secondary is { } sc) theme = theme.WithSecondary(sc);
        theme = theme with { Accent = Theme.Hex(Accent) };
        Current = theme;

        var r = Application.Current.Resources;
        void Brush(string key, Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            r[key] = b;
        }

        Brush("BgDeep", Theme.Parse(theme.BgDeep));
        Brush("BgPanel", Theme.Parse(theme.BgPanel));
        Brush("BgHover", Theme.Parse(theme.BgHover));
        Brush("BgInput", Theme.Parse(theme.BgInput));
        Brush("Border", Theme.Parse(theme.Border));
        Brush("TextMain", Theme.Parse(theme.TextMain));
        Brush("TextDim", Theme.Parse(theme.TextDim));
        Brush("Accent", Accent);
        // « Colorier les icônes avec une couleur primaire » (Configuration facile) : icônes de la barre en accent ou en blanc
        Brush("IconAccent", App.Settings.IconsAccent ? Accent : Theme.Parse(theme.TextMain));
        // Accent très atténué : sélection, survol de l'élément choisi
        Brush("AccentSoft", Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B));
        // Opera GX : fond des onglets et des boutons de la barre (un ton au-dessus du cadre), onglet affiché et
        // traits de la barre d'outils = accent à 60 % sur le fond
        var deep = Theme.Parse(theme.BgDeep);
        Brush("TabPad", theme.IsLight ? Theme.Parse(theme.BgPanel) : Theme.Mix(deep, Theme.Parse(theme.BgPanel), 0.28));
        Brush("AccentTab", theme.IsLight ? Accent : Theme.Mix(deep, Accent, 0.6));
        // Texte lisible sur un fond de la couleur d'accent
        Brush("OnAccent", Luminance(Accent) > 0.6 ? Color.FromRgb(0x12, 0x10, 0x18) : Colors.White);
        // Avertissement (connexion non sécurisée)
        Brush("Warning", theme.IsLight ? Color.FromRgb(0xC2, 0x41, 0x0C) : Color.FromRgb(0xFF, 0xA0, 0x4D));
        r["ShadowColor"] = theme.IsLight ? Color.FromArgb(0x55, 0x40, 0x30, 0x60) : Color.FromArgb(0xAA, 0, 0, 0);

        Changed?.Invoke();
    }

    static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
}
