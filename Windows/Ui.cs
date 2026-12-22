using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WPath = System.Windows.Shapes.Path;

namespace Plume;

/// <summary>Petits outils d'interface partagés par les panneaux.</summary>
public static class Ui
{
    static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Crée une icône (voir Icons.xaml). Elle prend la couleur du texte de son conteneur.</summary>
    public static WPath Icon(string key, string style = "Ico")
    {
        var path = new WPath();
        path.SetResourceReference(FrameworkElement.StyleProperty, style);
        path.SetResourceReference(WPath.DataProperty, key);
        return path;
    }

    public static Button IconButton(string iconKey, string tooltip, RoutedEventHandler click, double size = 30)
    {
        var button = new Button
        {
            Width = size, Height = size, ToolTip = tooltip,
            Content = Icon(iconKey, "IcoSm"),
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        button.Click += click;
        return button;
    }

    /// <summary>
    /// Police du texte d'une fenêtre surgissante : elle prend sinon celle du bouton qui l'ouvre, souvent la police d'icônes
    /// (chaque lettre devient un carré vide).
    /// </summary>
    public static void PopupFont(Border card)
    {
        card.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFont");
        System.Windows.Documents.TextElement.SetFontSize(card, 13);
    }

    public static TextBlock Text(string text, double size = 12.5, string brush = "TextMain", bool head = false,
                                 FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (head) t.SetResourceReference(TextBlock.FontFamilyProperty, "HeadFont");
        if (weight != null) t.FontWeight = weight.Value;
        return t;
    }

    public static CheckBox Switch(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 6, 0, 6) };
        box.SetResourceReference(FrameworkElement.StyleProperty, "GxSwitch");
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    public static Border Card(UIElement child)
    {
        var b = new Border { Child = child };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        return b;
    }

    /// <summary>Image lue en mémoire : le fichier n'est pas verrouillé (une extension peut être mise à jour ou supprimée).</summary>
    public static System.Windows.Media.Imaging.BitmapImage LoadImageUnlocked(string path)
    {
        var bmp = new System.Windows.Media.Imaging.BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bmp.StreamSource = new System.IO.MemoryStream(System.IO.File.ReadAllBytes(path));
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static Button TextButton(string text, string style, RoutedEventHandler click)
    {
        var b = new Button { Content = text };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += click;
        return b;
    }

    /// <summary>12,3 Mo, 480 Ko…</summary>
    public static string Size(long bytes)
    {
        string[] units = { "o", "Ko", "Mo", "Go", "To" };
        double value = Math.Max(0, bytes);
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        var number = i == 0 ? value.ToString("0", Fr) : value.ToString(value >= 100 ? "0" : "0.#", Fr);
        return number + " " + units[i];
    }

    public static string Speed(double bytesPerSecond) => Size((long)bytesPerSecond) + "/s";

    public static string Duration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "";
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes} min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} min {t.Seconds} s";
        return $"{Math.Max(1, t.Seconds)} s";
    }
}
