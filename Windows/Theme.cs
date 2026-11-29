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
        new("rubis",     "Rubis",     false, "#0E0C15", "#17141F", "#241F30", "#0A0910", "#2A2537", "#EDEAF5", "#8D869E", "#FA1E4E"),
        new("amethyste", "Améthyste", false, "#0F0B18", "#191326", "#261D3A", "#0A0712", "#31264A", "#EEE9FA", "#9187AB", "#A970FF"),
        new("neon",      "Néon",      false, "#070D0A", "#0E1712", "#16251D", "#050A07", "#1E3328", "#E4F5EC", "#7E9C8C", "#1EF28F"),
        new("lagon",     "Lagon",     false, "#061116", "#0C1B22", "#132A34", "#040C10", "#1A3742", "#E3F3F8", "#7B9BA6", "#00D2FF"),
        new("ambre",     "Ambre",     false, "#110D07", "#1B150D", "#2A2114", "#0B0804", "#3A2D1A", "#F7EFE2", "#A6977F", "#FFAA1F"),
        new("sakura",    "Sakura",    false, "#130A10", "#1E1119", "#2D1A26", "#0C060A", "#3B2233", "#F8E9F2", "#A88B9C", "#FF5FA8"),
        new("glacier",   "Glacier",   false, "#0A0F16", "#121A24", "#1B2635", "#070B10", "#24344A", "#E6EEF8", "#8494A8", "#6DB6FF"),
        new("nacre",     "Nacre",     true,  "#E9E6EF", "#F7F5FA", "#DEDAE7", "#FFFFFF", "#D2CCDD", "#1B1726", "#6B6580", "#E0144A"),
    };

    public static Theme Find(string? key) => All.FirstOrDefault(t => t.Key == key) ?? All[0];

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Mélange deux couleurs (t = 0 : a, t = 1 : b).</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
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
        Current = theme;
        Accent = Theme.Parse(theme.Accent);
        if (!string.IsNullOrWhiteSpace(App.Settings.AccentColor))
        {
            try { Accent = Theme.Parse(App.Settings.AccentColor); } catch { /* couleur invalide : celle du thème */ }
        }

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
        // Accent très atténué : sélection, survol de l'élément choisi
        Brush("AccentSoft", Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B));
        // Texte lisible sur un fond de la couleur d'accent
        Brush("OnAccent", Luminance(Accent) > 0.6 ? Color.FromRgb(0x12, 0x10, 0x18) : Colors.White);
        // Avertissement (connexion non sécurisée)
        Brush("Warning", theme.IsLight ? Color.FromRgb(0xC2, 0x41, 0x0C) : Color.FromRgb(0xFF, 0xA0, 0x4D));
        r["ShadowColor"] = theme.IsLight ? Color.FromArgb(0x55, 0x40, 0x30, 0x60) : Color.FromArgb(0xAA, 0, 0, 0);

        Changed?.Invoke();
    }

    static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
}
