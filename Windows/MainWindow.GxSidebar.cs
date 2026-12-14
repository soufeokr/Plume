using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Plume;

/// <summary>
/// Barre latérale d'Opera GX (onglets en haut), relevée sur capture : fond presque noir, icônes au trait fin
/// à la couleur d'accent, réunies en groupes sur des pavés un peu plus clairs aux coins arrondis :
///   [ GX Control · GX Cleaner · Shaders · Mods ]   [ messageries · Favoris ]
///   [ Music Player · Téléchargements · Historique · Extensions · Paramètres ]
/// et en bas « GX » (Configuration facile) et « ••• » (éléments de la barre). L'outil ouvert est plein.
/// Le logo (rangée des onglets) et l'icône de synchronisation (rangée de la barre d'adresse) forment le premier pavé.
/// </summary>
public partial class MainWindow
{
    StackPanel? _gxSidebar;
    Button? _modsButton;
    Button? _sidebarSettings;
    Border? _gxBottom;

    static readonly Color SideBg = Color.FromRgb(0x05, 0x06, 0x07);
    static readonly Color SideGroup = Color.FromRgb(0x0B, 0x0D, 0x0E);

    /// <summary>Range les outils de la barre latérale en pavés comme Opera GX (onglets en haut seulement).</summary>
    internal void GxRearrangeSidebar() => ArrangeGxSidebar();
    internal void GxRefreshTabVisibility() => ApplyTabVisibility();

    void ArrangeGxSidebar()
    {
        if (!BrowserTab.Horizontal) return;
        bool light = ThemeManager.Current.IsLight;
        var sideBg = light ? (Brush)FindResource("BgDeep") : new SolidColorBrush(SideBg);
        TabBar.Background = sideBg;

        if (_gxSidebar == null)
        {
            // Les pavés sont centrés verticalement entre le haut et « GX / ••• », comme dans Opera GX
            _gxSidebar = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var host = new Border { Child = _gxSidebar };
            DockPanel.SetDock(host, Dock.Top);
            TabPanel.Children.Insert(0, host);
            TabPanel.SizeChanged += (_, _) => host.Height = Math.Max(0, TabPanel.ActualHeight - 80);
            ThemeManager.Changed += ArrangeGxSidebar;
        }
        // Les traits de séparation de l'ancienne barre ne servent plus : les pavés séparent les groupes
        foreach (var line in TabPanel.Children.OfType<Border>().Where(b => b.Height == 1)) line.Visibility = Visibility.Collapsed;

        _modsButton ??= ToolButton("G_Mods", "GX Mods", () => OpenExtensionsPage());
        _sidebarSettings ??= TabPanel.Children.OfType<Button>().FirstOrDefault(b => b.ToolTip as string == "Paramètres");

        Button? Tool(string key) => _extraTools.FirstOrDefault(t => t.Key == key).Button;
        var shaders = App.Settings.ShadersEnabled ? Tool("shaders") : null;

        var groups = new List<UIElement?[]>
        {
            // Espaces de travail : masqués par défaut, comme dans Opera GX (Paramètres → Éléments de la barre latérale)
            new UIElement?[] { App.Settings.ShowWorkspaces ? _workspaceStrip : null },
            new UIElement?[] { ControlButton, CleanerButton, shaders, _modsButton },
            new UIElement?[] { _panelStrip, Tool("bookmarks") },
            new UIElement?[] { MusicButton, Tool("history"), Tool("extensions"), _sidebarSettings },
        };

        // Détache tout, puis reconstruit les pavés
        foreach (var group in groups)
            foreach (var e in group)
                if (e is FrameworkElement fe) Detach(fe);
        if (_workspaceStrip != null && !App.Settings.ShowWorkspaces) Detach(_workspaceStrip);
        // Téléchargements : dans la barre d'outils (comme Opera GX), plus dans la barre latérale
        DownloadsButton.Visibility = Visibility.Collapsed;
        _gxSidebar.Children.Clear();
        foreach (var group in groups)
        {
            var items = group.Where(e => e != null && e.Visibility != Visibility.Collapsed).ToList();
            if (items.Count == 0) continue;
            if (items.Count == 1 && items[0] is Panel { Children.Count: 0 }) continue;
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var e in items) stack.Children.Add(e!);
            var box = new Border
            {
                Child = stack, Width = 36, CornerRadius = new CornerRadius(5), Padding = new Thickness(0, 4, 0, 4),
                Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Center,
            };
            if (light) box.SetResourceReference(Border.BackgroundProperty, "BgPanel");
            else box.Background = new SolidColorBrush(SideGroup);
            _gxSidebar.Children.Add(box);
        }

        // Icônes d'Opera GX
        SetGxIcon(ControlButton, ControlIcon, "G_Control");
        SetGxIcon(CleanerButton, CleanerIcon, "G_Cleaner");
        SetGxIcon(MusicButton, MusicIcon, "G_Player");
        SetGxIcon(DownloadsButton, DownloadsIcon, "G_Download");
        foreach (var (button, _, _, icon, key) in _extraTools)
        {
            icon.Data = (Geometry)FindResource(key switch
            {
                "history" => "G_History", "bookmarks" => "G_Bookmarks", "extensions" => "G_Extensions", "shaders" => "G_Shaders", _ => "G_Settings",
            });
            icon.SetResourceReference(StyleProperty, "IcoGx");
            StyleSideButton(button);
        }
        StyleSideButton(_modsButton);
        if (_sidebarSettings != null)
        {
            _sidebarSettings.Content = GxPath("G_Settings");
            StyleSideButton(_sidebarSettings);
        }
        if (_panelStrip != null)
            foreach (var b in _panelStrip.Children.OfType<Button>())
            {
                StyleSideButton(b);
                if (b.Content is DockPanel d && d.Children.OfType<Border>().FirstOrDefault() is { } badge) { badge.Width = 20; badge.Height = 20; }
            }
        if (_workspaceStrip != null)
            foreach (var b in _workspaceStrip.Children.OfType<FrameworkElement>()) b.HorizontalAlignment = HorizontalAlignment.Center;

        BuildGxBottom();
        // Opera GX n'a rien sous le logo dans la rangée de la barre d'adresse
        if (LogoHost.Child is Button) LogoHost.Child = null;
        ApplyChamferedCorner();
    }

    /// <summary>
    /// Outil ouvert : le lecteur devient un disque plein (triangle évidé), les autres outils un pavé teinté
    /// derrière l'icône. Onglets à gauche : l'icône passe simplement en clair.
    /// </summary>
    static void MarkActive(Path icon, bool on)
    {
        if (!BrowserTab.Horizontal)
        {
            icon.SetResourceReference(TextElement.ForegroundProperty, on ? "TextMain" : "IconAccent");
            return;
        }
        icon.SetResourceReference(TextElement.ForegroundProperty, "IconAccent");
        bool player = icon.Data != null && icon.Data == Application.Current.TryFindResource("G_Player");
        if (player)
        {
            if (on) icon.SetResourceReference(Shape.FillProperty, "IconAccent");
            else icon.Fill = Brushes.Transparent;
            return;
        }
        if (VisualTreeHelper.GetParent(icon) is not null && FindButton(icon) is { } button)
        {
            if (on) button.SetResourceReference(BackgroundProperty, "AccentSoft");
            else button.ClearValue(BackgroundProperty);
        }
    }

    static Button? FindButton(DependencyObject d)
    {
        while (d != null && d is not Button) d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        return d as Button;
    }

    static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Border b when b.Child == e: b.Child = null; break;
            case ContentControl c when c.Content == e: c.Content = null; break;
        }
    }

    void SetGxIcon(Button button, Path icon, string geometry)
    {
        icon.Data = (Geometry)FindResource(geometry);
        icon.SetResourceReference(StyleProperty, "IcoGx");
        StyleSideButton(button);
    }

    /// <summary>Bouton carré, sans texte, centré dans le pavé (les libellés et raccourcis restent dans l'infobulle).</summary>
    static void StyleSideButton(Button? button)
    {
        if (button == null) return;
        button.Width = 36;
        button.Height = 38;
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.SetResourceReference(StyleProperty, "FlatButton");
        if (button.Content is DockPanel dock)
            foreach (var t in dock.Children.OfType<TextBlock>()) t.Visibility = Visibility.Collapsed;
    }

    Path GxPath(string geometry)
    {
        var p = new Path { Data = (Geometry)FindResource(geometry) };
        p.SetResourceReference(StyleProperty, "IcoGx");
        p.SetResourceReference(TextElement.ForegroundProperty, "IconAccent");
        return p;
    }

    Button ToolButton(string geometry, string tooltip, Action click)
    {
        var b = new Button { Content = GxPath(geometry), ToolTip = tooltip };
        b.Click += (_, _) => click();
        StyleSideButton(b);
        return b;
    }

    /// <summary>En bas de la barre : « GX » (Configuration facile) puis « ••• » (éléments de la barre latérale).</summary>
    void BuildGxBottom()
    {
        if (_gxBottom != null) return;
        // L'ancien « … » et l'ancien bouton Paramètres du bas sont remplacés
        foreach (var b in TabPanel.Children.OfType<Button>().Where(b => b.ToolTip is string t && t.StartsWith("Configurer la barre latérale")).ToList())
            TabPanel.Children.Remove(b);
        var gx = new TextBlock { Text = "GX", FontSize = 12.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        gx.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        gx.SetResourceReference(TextBlock.ForegroundProperty, "IconAccent");
        var gxButton = new Button { Content = gx, Width = 36, Height = 30, ToolTip = "Configuration facile", HorizontalAlignment = HorizontalAlignment.Center };
        gxButton.SetResourceReference(StyleProperty, "FlatButton");
        gxButton.Click += (_, _) => ToggleFlyout("easysetup");
        // « ••• » en Segoe UI : ni Underwave ni la police d'icônes n'ont le point « • »
        var dots = new TextBlock { Text = "•••", FontSize = 11, FontFamily = new FontFamily("Segoe UI"), HorizontalAlignment = HorizontalAlignment.Center };
        dots.SetResourceReference(TextBlock.ForegroundProperty, "IconAccent");
        var dotsButton = new Button { Content = dots, Width = 36, Height = 26, ToolTip = "Éléments de la barre latérale", HorizontalAlignment = HorizontalAlignment.Center };
        dotsButton.SetResourceReference(StyleProperty, "FlatButton");
        dotsButton.Click += (_, _) => GxOpenSettingsPage("barre-elements");
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        stack.Children.Add(gxButton);
        stack.Children.Add(dotsButton);
        _gxBottom = new Border { Child = stack, VerticalAlignment = VerticalAlignment.Bottom };
        DockPanel.SetDock(_gxBottom, Dock.Bottom);
        TabPanel.Children.Insert(Math.Max(0, TabPanel.Children.Count - 1), _gxBottom);
    }

    /// <summary>Icône de synchronisation sous le logo (rangée de la barre d'adresse), grise comme dans Opera GX.</summary>
    void BuildSyncButton()
    {
        if (LogoHost.Child is Button) { LogoHost.Visibility = Visibility.Visible; return; }
        var icon = new Path { Data = (Geometry)FindResource("G_Sync") };
        icon.SetResourceReference(StyleProperty, "IcoGx");
        icon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        var button = new Button { Content = icon, Width = 36, Height = 34, ToolTip = "Synchronisation : Plume sur Android", HorizontalAlignment = HorizontalAlignment.Center };
        button.SetResourceReference(StyleProperty, "FlatButton");
        button.Click += (_, _) => OpenAndroidPopup();
        LogoHost.Child = button;
        LogoHost.Visibility = Visibility.Visible;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
    }

    System.Windows.Shapes.Path? _cornerLine;
    System.Windows.Shapes.Rectangle? _frameTop, _frameLeft;
    const double FrameCut = 11;

    /// <summary>
    /// Cadre de la fenêtre d'Opera GX, relevé au pixel sur les captures : un liseré à la couleur d'accent en haut et
    /// à gauche, vif dans le coin puis qui s'efface (vers la droite et vers le bas), et le coin supérieur gauche
    /// coupé en biais. Il reste affiché fenêtre agrandie ; il disparaît en plein écran (vidéo).
    /// </summary>
    void ApplyChamferedCorner()
    {
        if (RootBorder.Child is not Grid root || _cornerLine != null) { UpdateGxFrame(); return; }
        _cornerLine = new System.Windows.Shapes.Path { Data = Geometry.Parse($"M0,{FrameCut} L{FrameCut},0"), StrokeThickness = 1.5, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _frameTop = new System.Windows.Shapes.Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(FrameCut, 0, 0, 0), IsHitTestVisible = false };
        _frameLeft = new System.Windows.Shapes.Rectangle { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, FrameCut, 0, 0), IsHitTestVisible = false };
        foreach (FrameworkElement e in new FrameworkElement[] { _cornerLine, _frameTop, _frameLeft })
        {
            Grid.SetRowSpan(e, 99);
            Grid.SetColumnSpan(e, 99);
            Panel.SetZIndex(e, 200);
            root.Children.Add(e);
        }
        SizeChanged += (_, _) => UpdateCornerClip();
        StateChanged += (_, _) => UpdateGxFrame();
        ThemeManager.Changed += UpdateGxFrame;
        UpdateGxFrame();
    }

    void UpdateGxFrame()
    {
        if (_cornerLine == null || _frameTop == null || _frameLeft == null) return;
        bool on = !_fullscreen && App.Settings.WindowFrame == "outer";
        var vis = on ? Visibility.Visible : Visibility.Collapsed;
        _cornerLine.Visibility = _frameTop.Visibility = _frameLeft.Visibility = vis;
        var a = ThemeManager.Accent;
        Color A(double alpha) => Color.FromArgb((byte)(alpha * 255), a.R, a.G, a.B);
        _cornerLine.Stroke = new SolidColorBrush(A(0.8));
        // Haut : vif jusqu'aux deux tiers, éteint vers 80 % de la largeur. Gauche : s'éteint vers 70 % de la hauteur.
        _frameTop.Fill = new LinearGradientBrush(new GradientStopCollection
        {
            // relevé sur GX agrandi : ~75 % jusqu'à 58 % de la largeur, puis s'éteint vers le bord droit
            new(A(0.75), 0), new(A(0.75), 0.58), new(A(0.6), 0.68), new(A(0.31), 0.78), new(A(0.08), 0.885), new(A(0), 0.97),
        }, new Point(0, 0), new Point(1, 0));
        _frameLeft.Fill = new LinearGradientBrush(new GradientStopCollection
        {
            // décroissance rapide puis longue traîne, comme sur GX
            new(A(0.78), 0), new(A(0.71), 0.04), new(A(0.59), 0.083), new(A(0.35), 0.167), new(A(0.23), 0.25),
            new(A(0.14), 0.417), new(A(0.08), 0.58), new(A(0.03), 0.75), new(A(0), 0.92),
        }, new Point(0, 0), new Point(0, 1));
        UpdateCornerClip();
    }

    void UpdateCornerClip()
    {
        bool on = !_fullscreen && App.Settings.WindowFrame == "outer";
        if (!on) { RootBorder.Clip = null; return; }
        double w = RootBorder.ActualWidth, h = RootBorder.ActualHeight, cut = FrameCut;
        RootBorder.Clip = new PathGeometry(new[] { new PathFigure(new Point(cut, 0), new PathSegment[]
        {
            new LineSegment(new Point(w, 0), false), new LineSegment(new Point(w, h), false),
            new LineSegment(new Point(0, h), false), new LineSegment(new Point(0, cut), false),
        }, true) });
    }
}
