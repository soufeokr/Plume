using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Plume;

/// <summary>
/// Habillage commun des pages de Plume (Paramètres, Extensions…), relevé sur Opera GX :
/// fond sombre gris-vert avec une grille en perspective à peine visible, barre de navigation en haut
/// (MODS · HISTORIQUE · TÉLÉCHARGEMENTS · PARAMÈTRES · PLAYGROUND · FAVORIS · EXTENSIONS) dont la page
/// ouverte est au centre en grand, défilement doux comme dans Chromium.
/// </summary>
public static class GxShell
{
    // Couleurs relevées sur une capture d'Opera GX (thème sombre)
    public static readonly Color PageBg = Color.FromRgb(0x13, 0x16, 0x15);
    /// <summary>Le centre des pages d'Opera GX est plus sombre que les bords.</summary>
    public static readonly Color PageCenter = Color.FromRgb(0x09, 0x0B, 0x0B);

    /// <summary>
    /// Fond des cartes d'Opera GX : dégradé vertical (plus clair en haut), relevé sur captures —
    /// #1C2120 en haut, #0F1211 en bas, les bords un peu plus clairs que le milieu.
    /// </summary>
    public static Brush CardGradient(Color top, Color bottom)
    {
        var g = new LinearGradientBrush(top, bottom, 90);
        g.Freeze();
        return g;
    }
    public static readonly Color NavCard = Color.FromRgb(0x1A, 0x1E, 0x1E);
    public static readonly Color NavSelected = Color.FromRgb(0x26, 0x2C, 0x2A);
    public static readonly Color CardBg = Color.FromRgb(0x19, 0x1D, 0x1C);
    public static readonly Color InnerBg = Color.FromRgb(0x1C, 0x21, 0x20);
    public static readonly Color InputBg = Color.FromRgb(0x09, 0x0B, 0x0B);
    public static readonly Color Track = Color.FromRgb(0x39, 0x42, 0x3F);
    public static readonly Color Line = Color.FromRgb(0x25, 0x2B, 0x29);
    public static readonly Color Text = Color.FromRgb(0xE6, 0xE9, 0xE8);
    public static readonly Color Dim = Color.FromRgb(0x9A, 0xA3, 0xA0);
    public static readonly Color NavText = Color.FromRgb(0x96, 0xA0, 0x9C);

    /// <summary>
    /// Donne à la page les couleurs d'Opera GX (thèmes sombres) : les ressources BgDeep, BgPanel… sont redéfinies
    /// localement, donc tout ce qu'elle contient (cartes, curseurs, interrupteurs) les prend.
    /// Avec le thème clair, la page garde les couleurs du thème.
    /// </summary>
    public static void ApplyPalette(FrameworkElement root)
    {
        void Set(string key, Color c) => root.Resources[key] = new SolidColorBrush(c);
        if (ThemeManager.Current.IsLight)
        {
            foreach (var key in new[] { "BgDeep", "BgPanel", "BgHover", "BgInput", "Border", "TextMain", "TextDim", "GxNavCard", "GxNavSelected", "GxCard", "GxInner", "GxTrack", "GxNavText" })
                root.Resources.Remove(key);
            root.Resources["GxNavCard"] = root.TryFindResource("BgPanel");
            root.Resources["GxNavSelected"] = root.TryFindResource("BgHover");
            root.Resources["GxCard"] = root.TryFindResource("BgPanel");
            root.Resources["GxInner"] = root.TryFindResource("BgHover");
            root.Resources["GxTrack"] = root.TryFindResource("Border");
            root.Resources["GxNavText"] = root.TryFindResource("TextDim");
            return;
        }
        Set("BgDeep", PageBg);
        Set("BgPanel", CardBg);
        root.Resources["BgHover"] = CardGradient(Color.FromRgb(0x1D, 0x22, 0x21), Color.FromRgb(0x11, 0x14, 0x13));
        Set("BgInput", InputBg);
        Set("Border", Line);
        Set("TextMain", Text);
        Set("TextDim", Dim);
        root.Resources["GxNavCard"] = CardGradient(Color.FromRgb(0x1C, 0x21, 0x20), Color.FromRgb(0x15, 0x19, 0x19));
        Set("GxNavSelected", NavSelected);
        root.Resources["GxCard"] = CardGradient(Color.FromRgb(0x1B, 0x20, 0x1F), Color.FromRgb(0x11, 0x13, 0x13));
        Set("GxInner", InnerBg);
        Set("GxTrack", Track);
        Set("GxNavText", NavText);
    }

    /// <summary>
    /// Couleurs des panneaux d'Opera GX (Configuration facile, Lecteur…) relevées sur captures : fond presque noir
    /// #090B0B, cartes #1A1E1D, bande intérieure #131717. Thème clair : couleurs du thème.
    /// </summary>
    public static void ApplyPanelPalette(FrameworkElement root)
    {
        foreach (var key in new[] { "BgPanel", "BgHover", "BgInput", "BgDeep", "Border", "TextMain", "TextDim" }) root.Resources.Remove(key);
        if (ThemeManager.Current.IsLight) return;
        void Set(string key, Color c) => root.Resources[key] = new SolidColorBrush(c);
        Set("BgPanel", Color.FromRgb(0x09, 0x0B, 0x0B));
        // Cartes des panneaux (Configuration facile, GX Control, GX Cleaner) : dégradé #1C2120 → #0E1110
        root.Resources["BgHover"] = CardGradient(Color.FromRgb(0x1C, 0x21, 0x20), Color.FromRgb(0x0E, 0x11, 0x10));
        Set("BgInput", Color.FromRgb(0x13, 0x17, 0x17));
        Set("BgDeep", Color.FromRgb(0x09, 0x0B, 0x0B));
        Set("Border", Color.FromRgb(0x26, 0x2C, 0x2B));
        Set("TextMain", Color.FromRgb(0xE4, 0xE7, 0xE6));
        Set("TextDim", Color.FromRgb(0x9A, 0xA3, 0xA0));
    }

    /// <summary>Les pages de la barre du haut, dans l'ordre d'Opera GX.</summary>
    public static readonly (string Id, string Label)[] TopPages =
    {
        ("mods", "MODS"), ("history", "HISTORIQUE"), ("downloads", "TÉLÉCHARGEMENTS"), ("settings", "PARAMÈTRES"),
        ("playground", "PLAYGROUND"), ("bookmarks", "FAVORIS"), ("extensions", "EXTENSIONS"),
    };

    /// <summary>
    /// Barre du haut : les pages dans l'ordre d'Opera GX, celle qui est ouverte en grand (avec un petit repère au-dessus).
    /// </summary>
    public static FrameworkElement TopNav(string active, Action<string> open)
    {
        // Ordre fixe ; la page ouverte s'écrit en grand à sa place (ex. EXTENSIONS tout à droite)
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (id, label) in TopPages)
        {
            if (id == active)
            {
                var title = new TextBlock { Text = label, FontSize = 38, FontWeight = FontWeights.Bold, Margin = new Thickness(22, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
                title.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
                title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
                var mark = new System.Windows.Shapes.Polygon
                {
                    Points = new PointCollection { new(0, 0), new(6, 0), new(3, 4) },
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, 0, 0),
                };
                mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextMain");
                var grid = new Grid();
                grid.Children.Add(title);
                grid.Children.Add(mark);
                row.Children.Add(grid);
                continue;
            }
            var text = new TextBlock { Text = label, FontSize = 16.5, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
            text.SetResourceReference(TextBlock.ForegroundProperty, "GxNavText");
            var button = new Button { Content = text, Margin = new Thickness(22, 8, 22, 0), Cursor = Cursors.Hand, Focusable = false };
            button.Template = FlatTemplate();
            button.MouseEnter += (_, _) => text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            button.MouseLeave += (_, _) => text.SetResourceReference(TextBlock.ForegroundProperty, "GxNavText");
            var target = id;
            button.Click += (_, _) => { GxSounds.Play("CLICK"); open(target); };
            row.Children.Add(button);
        }
        return row;
    }

    static ControlTemplate FlatTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var f = new FrameworkElementFactory(typeof(ContentPresenter));
        t.VisualTree = new FrameworkElementFactory(typeof(Border)).With(b =>
        {
            b.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            b.AppendChild(f);
        });
        return t;
    }

    /// <summary>Ouvre une page de la barre du haut depuis n'importe quelle page de Plume.</summary>
    public static void Open(MainWindow main, string id)
    {
        switch (id)
        {
            case "settings": main.GxOpenSettingsPage(); break;
            case "playground": main.GxOpenSettingsPage("fonctionnalites"); break;
            case "extensions": main.OpenExtensionsPage(); break;
            case "mods": main.OpenExtensionsPage(); break;
            case "history": main.GxToggleFlyout("history"); break;
            case "downloads": main.GxToggleFlyout("downloads"); break;
            case "bookmarks": main.GxToggleFlyout("bookmarks"); break;
        }
    }

    /// <summary>
    /// Défilement doux de Chromium : environ 100 px par cran de molette, animé sur ~150 ms avec un ralenti à la fin
    /// (au lieu des 48 px secs d'une liste WPF).
    /// </summary>
    public static void SmoothScroll(ScrollViewer viewer, double pixelsPerNotch = 100)
    {
        double target = 0;
        bool animating = false;
        void Step(object? s, EventArgs e)
        {
            var current = viewer.VerticalOffset;
            var next = current + (target - current) * 0.28;
            if (Math.Abs(target - next) < 0.5) next = target;
            viewer.ScrollToVerticalOffset(next);
            if (next == target || viewer.ScrollableHeight <= 0)
            {
                CompositionTarget.Rendering -= Step;
                animating = false;
            }
        }
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (viewer.ScrollableHeight <= 0) return;
            if (!animating) target = viewer.VerticalOffset;
            target = Math.Clamp(target - e.Delta / 120.0 * pixelsPerNotch, 0, viewer.ScrollableHeight);
            e.Handled = true;
            if (!animating)
            {
                animating = true;
                CompositionTarget.Rendering += Step;
            }
        };
        viewer.Unloaded += (_, _) => { if (animating) { CompositionTarget.Rendering -= Step; animating = false; } };
    }

    /// <summary>Petit titre de groupe en capitales (« THÈMES », « FONDS D'ÉCRAN »…), avec des boutons à droite.</summary>
    public static FrameworkElement GroupHeader(string title, UIElement? right = null)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 34, 0, 12) };
        if (right != null) { DockPanel.SetDock(right, Dock.Right); dock.Children.Add(right); }
        var text = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        dock.Children.Add(text);
        return dock;
    }

    /// <summary>La longue flèche « ⟶ » d'Opera GX à droite d'un titre de groupe (ouvre le détail).</summary>
    public static Button Arrow(string tooltip, Action click)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,5 H28 M23,1 L28,5 L23,9"), StrokeThickness = 1.3, Width = 30, Height = 10, Stretch = Stretch.None,
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextMain");
        var b = new Button { Content = path, ToolTip = tooltip, Cursor = Cursors.Hand, Focusable = false, Margin = new Thickness(14, 0, 0, 0), Template = FlatTemplate() };
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>Fond des pages d'Opera GX : grille en perspective très discrète sur un gris-vert sombre.</summary>
public sealed class GxBackdrop : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var bg = TryFindResource("BgDeep") as Brush ?? new SolidColorBrush(GxShell.PageBg);
        dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
        if (w <= 0 || h <= 0) return;
        bool light = ThemeManager.Current.IsLight;
        if (!light)
        {
            // Centre plus sombre (#090B0B) qui remonte vers #131615 sur les bords, comme les pages d'Opera GX
            var centre = new Point(w * 0.5, h * 0.62);
            var dark = new RadialGradientBrush(GxShell.PageCenter, Color.FromArgb(0, GxShell.PageCenter.R, GxShell.PageCenter.G, GxShell.PageCenter.B))
            { Center = centre, GradientOrigin = centre, RadiusX = w * 0.55, RadiusY = h * 0.6, MappingMode = BrushMappingMode.Absolute };
            dc.DrawRectangle(dark, null, new Rect(0, 0, w, h));
        }
        var pen = new Pen(new SolidColorBrush(light ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(14, 255, 255, 255)), 1);
        pen.Freeze();
        // Grille en tunnel comme sur les pages d'Opera GX : sol et plafond qui fuient vers le centre de la page
        var c = new Point(w / 2, h * 0.52);
        for (double x = -w * 1.5; x <= w * 2.5; x += 70)
        {
            dc.DrawLine(pen, c, new Point(x, h));
            dc.DrawLine(pen, c, new Point(x, 0));
        }
        for (int k = 1; k < 26; k++)
        {
            double t = Math.Pow(0.84, k);
            double yFloor = c.Y + (h - c.Y) * t, yCeil = c.Y - c.Y * t;
            if (yFloor - c.Y > 8) dc.DrawLine(pen, new Point(0, yFloor), new Point(w, yFloor));
            if (c.Y - yCeil > 8) dc.DrawLine(pen, new Point(0, yCeil), new Point(w, yCeil));
        }
        // Le centre s'assombrit : la grille disparaît au loin
        var fade = new RadialGradientBrush(light ? ((bg as SolidColorBrush)?.Color ?? GxShell.PageBg) : GxShell.PageCenter, Colors.Transparent) { Center = c, GradientOrigin = c, RadiusX = w * 0.45, RadiusY = h * 0.42, MappingMode = BrushMappingMode.Absolute };
        fade.GradientStops[0].Offset = 0.25;
        dc.DrawRectangle(fade, null, new Rect(0, 0, w, h));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }
}
