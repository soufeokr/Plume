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
            new UIElement?[] { _workspaceStrip },
            new UIElement?[] { ControlButton, CleanerButton, shaders, _modsButton },
            new UIElement?[] { _panelStrip, Tool("bookmarks") },
            new UIElement?[] { MusicButton, Tool("history"), Tool("extensions"), _sidebarSettings },
        };

        // Détache tout, puis reconstruit les pavés
        foreach (var group in groups)
            foreach (var e in group)
                if (e is FrameworkElement fe) Detach(fe);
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
        BuildSyncButton();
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
        var dots = new TextBlock { Text = "•••", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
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

    /// <summary>Coin supérieur gauche de la fenêtre coupé en biais, liseré d'accent compris (comme Opera GX).</summary>
    void ApplyChamferedCorner()
    {
        if (RootBorder.Child is not Grid root) return;
        const double cut = 11;
        if (_cornerLine == null)
        {
            _cornerLine = new System.Windows.Shapes.Path { Data = Geometry.Parse($"M0,{cut} L{cut},0"), StrokeThickness = 1.4, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-1, -1, 0, 0) };
            _cornerLine.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Accent");
            Grid.SetRowSpan(_cornerLine, 99);
            Grid.SetColumnSpan(_cornerLine, 99);
            Panel.SetZIndex(_cornerLine, 200);
            root.Children.Add(_cornerLine);
            SizeChanged += (_, _) => UpdateCornerClip();
            StateChanged += (_, _) => UpdateCornerClip();
        }
        UpdateCornerClip();
    }

    void UpdateCornerClip()
    {
        const double cut = 11;
        bool on = WindowState != WindowState.Maximized && !_fullscreen && App.Settings.WindowFrame == "outer";
        if (_cornerLine != null) _cornerLine.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { RootBorder.Clip = null; return; }
        double w = RootBorder.ActualWidth, h = RootBorder.ActualHeight;
        RootBorder.Clip = new PathGeometry(new[] { new PathFigure(new Point(cut, 0), new PathSegment[]
        {
            new LineSegment(new Point(w, 0), false), new LineSegment(new Point(w, h), false),
            new LineSegment(new Point(0, h), false), new LineSegment(new Point(0, cut), false),
        }, true) });
    }
}
