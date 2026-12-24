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
    /// <summary>
    /// Pages Paramètres et Extensions : menu à gauche, réglages centrés. Dans une fenêtre étroite, les marges puis la colonne
    /// rétrécissent, au lieu de sortir de la fenêtre à droite.
    /// </summary>
    public static void FitColumns(double width, FrameworkElement nav, FrameworkElement column, double bottom)
    {
        const double full = 790, gap = 40, edge = 24;
        double navWidth = width < 900 ? 220 : 300;
        double left = Math.Clamp(width - (navWidth + gap + full + edge), edge, 108);
        double start = Math.Max((width - full) / 2, left + navWidth + gap);
        nav.Width = navWidth;
        nav.Margin = new Thickness(left, 0, 0, 16);
        column.HorizontalAlignment = HorizontalAlignment.Left;
        column.Width = Math.Clamp(width - start - edge, 320, full);
        column.Margin = new Thickness(start, 0, 0, bottom);
    }

    // Couleurs relevées sur une capture d'Opera GX (thème sombre)
    public static readonly Color PageBg = Color.FromRgb(0x13, 0x16, 0x15);
    /// <summary>Le centre des pages d'Opera GX est plus sombre que les bords.</summary>
    public static readonly Color PageCenter = Color.FromRgb(0x09, 0x0B, 0x0B);

    /// <summary>
    /// Teinte « secondaire » d'Opera GX à une luminosité donnée (en %). Toute l'interface GX est faite de ces tons
    /// (secondary-04, -08, -12, -16…) : même teinte gris-vert, seule la luminosité change.
    /// </summary>
    public static Color Secondary(double lightness, byte alpha = 255)
    {
        // Teinte et saturation de la couleur secondaire du thème (relevées sur son fond de carte)
        var (h, s, _) = Theme.ToHsl(Theme.Parse(ThemeManager.Current.BgPanel));
        var (r, g, b) = Hsl(h, s / 100, lightness / 100);
        return Color.FromArgb(alpha, r, g, b);
    }

    static (byte, byte, byte) Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x) : h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>
    /// Fond des cartes d'Opera GX, comme le dessine GX : dégradé radial en ellipse qui part du milieu du bord haut
    /// (couleur « from ») et s'assombrit vers les coins du bas (couleur « to »), l'ellipse épousant les proportions
    /// de la carte.
    /// </summary>
    public static Brush CardGradient(Color top, Color bottom, double centerY = 0)
    {
        var g = new RadialGradientBrush(top, bottom)
        {
            Center = new Point(0.5, centerY), GradientOrigin = new Point(0.5, centerY), RadiusX = 1, RadiusY = 1,
        };
        g.Freeze();
        return g;
    }

    /// <summary>
    /// Survol d'une ligne de liste dans GX : lueur qui part du bord gauche (secondary-20) et s'efface vers la droite.
    /// </summary>
    public static Brush ListHover()
    {
        var g = new RadialGradientBrush(Secondary(20), Secondary(12, 61))
        { Center = new Point(0, 0.51), GradientOrigin = new Point(0, 0.51), RadiusX = 1.2164, RadiusY = 1 };
        g.Freeze();
        return g;
    }

    /// <summary>Liseré des cartes GX : dégradé vertical, plus clair sur le premier tiers puis qui s'éteint en bas.</summary>
    public static Brush OutlineGradient(Color top, Color bottom)
    {
        var g = new LinearGradientBrush(new GradientStopCollection { new(top, 0), new(top, 0.32), new(bottom, 1) }, 90);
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
            foreach (var key in new[] { "BgDeep", "BgPanel", "BgHover", "BgInput", "Border", "TextMain", "TextDim", "GxCardBg", "GxNavCard", "GxNavSelected", "GxCard", "GxInner", "GxTrack", "GxNavText" })
                root.Resources.Remove(key);
            root.Resources["GxNavCard"] = root.TryFindResource("BgPanel");
            root.Resources["GxNavSelected"] = root.TryFindResource("BgHover");
            root.Resources["GxCardBg"] = root.TryFindResource("BgPanel");
            root.Resources["GxInner"] = root.TryFindResource("BgHover");
            root.Resources["GxTrack"] = root.TryFindResource("Border");
            root.Resources["GxNavText"] = root.TryFindResource("TextDim");
            root.Resources["GxOutline"] = root.TryFindResource("Border");
            root.Resources["GxListHover"] = root.TryFindResource("BgHover");
            return;
        }
        if (GxAssets.BodyFont != null) root.Resources["UiFont"] = GxAssets.BodyFont;
        Set("BgDeep", PageBg);
        Set("BgPanel", CardBg);
        Set("BgHover", InnerBg);
        Set("BgInput", InputBg);
        Set("Border", Line);
        Set("TextMain", Text);
        Set("TextDim", Dim);
        root.Resources["GxNavCard"] = CardGradient(Secondary(12), Secondary(8.5));
        Set("GxNavSelected", Secondary(16)); // sélection du menu : secondary-16, comme dans GX
        root.Resources["GxCardBg"] = CardGradient(Secondary(12), Secondary(6.5));
        root.Resources["GxOutline"] = OutlineGradient(Secondary(20), Secondary(12, 160));
        root.Resources["GxListHover"] = ListHover();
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
        foreach (var key in new[] { "BgPanel", "BgHover", "BgInput", "BgDeep", "Border", "TextMain", "TextDim", "GxOutline" }) root.Resources.Remove(key);
        root.Resources.Remove("GxListHover");
        if (GxAssets.BodyFont != null) root.Resources["UiFont"] = GxAssets.BodyFont;
        if (ThemeManager.Current.IsLight)
        {
            root.Resources["GxOutline"] = root.TryFindResource("Border");
            root.Resources["GxListHover"] = root.TryFindResource("BgHover");
            return;
        }
        root.Resources["GxListHover"] = ListHover();
        void Set(string key, Color c) => root.Resources[key] = new SolidColorBrush(c);
        Set("BgPanel", Color.FromRgb(0x09, 0x0B, 0x0B));
        // Cartes des panneaux (Configuration facile, GX Control, GX Cleaner) : dégradé #1C2120 → #0E1110
        root.Resources["BgHover"] = CardGradient(Secondary(12), Secondary(6));
        root.Resources["GxOutline"] = OutlineGradient(Secondary(20), Secondary(12, 160));
        root.Resources["GxListHover"] = ListHover();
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
    /// Défilement doux des pages de Plume : la molette est prise dès l'entrée de la page (les listes à l'intérieur n'arrêtent pas
    /// le mouvement). Les autres listes passent par <see cref="Wheel"/>, avec le même mouvement.
    /// </summary>
    public static void SmoothScroll(ScrollViewer viewer)
    {
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (viewer.ScrollableHeight <= 0) return;
            // Liste de choix ouverte par-dessus la page : c'est elle qui défile
            if (e.OriginalSource is ComboBox { IsDropDownOpen: true } || (e.OriginalSource is Visual from && PresentationSource.FromVisual(from) != PresentationSource.FromVisual(viewer))) return;
            if (Touchpad.IsPinch(e.Delta)) { e.Handled = true; return; }
            if (!Touchpad.Fine(e.Delta) && InsideCarousel(e.OriginalSource as DependencyObject, viewer)) return; // molette : la rangée défile
            SmoothWheel(viewer, e.Delta);
            e.Handled = true;
        };
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Glide> Glides = new();

    /// <summary>Un mouvement de molette : 64 px par cran, posé (~300 ms).</summary>
    public static void SmoothWheel(ScrollViewer viewer, int delta) => Glides.GetValue(viewer, v => new Glide(v, false, 0.07)).By(-delta / 120.0 * 64);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Glide> SideGlides = new();

    /// <summary>De côté. Les pas s'ajoutent : relire la position de la liste perdait ceux arrivés avant l'image suivante.</summary>
    public static void SmoothSide(ScrollViewer viewer, double pixels) => SideGlides.GetValue(viewer, v => new Glide(v, true, 0.05)).By(pixels);

    /// <summary>
    /// Défilement amorti, indépendant de la fréquence d'affichage : la distance restante est divisée par ~2,7 à chaque
    /// <paramref name="ease"/> secondes. La position est gardée avec ses décimales : relue arrondie dans la liste, elle n'arrivait
    /// jamais au bout (les derniers pixels s'arrondissaient à la position actuelle) et l'animation tournait sans fin.
    /// </summary>
    sealed class Glide
    {
        readonly ScrollViewer _viewer;
        readonly bool _horizontal;
        readonly double _ease;
        double _target, _position, _shown;
        bool _running;
        TimeSpan _last;

        public Glide(ScrollViewer viewer, bool horizontal, double ease)
        {
            _viewer = viewer; _horizontal = horizontal; _ease = ease;
            viewer.Unloaded += (_, _) => Stop();
        }

        double Offset => _horizontal ? _viewer.HorizontalOffset : _viewer.VerticalOffset;
        double Limit => _horizontal ? _viewer.ScrollableWidth : _viewer.ScrollableHeight;

        public void By(double pixels) => To((_running ? _target : Offset) + pixels);

        public void To(double offset)
        {
            _target = Math.Clamp(offset, 0, Limit);
            if (_running) return;
            _position = _shown = Offset;
            _last = TimeSpan.Zero;
            _running = true;
            CompositionTarget.Rendering += Step;
        }

        void Stop()
        {
            if (!_running) return;
            CompositionTarget.Rendering -= Step;
            _running = false;
        }

        void Step(object? s, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _last) return; // même image : rien à faire
            // Barre tirée à la souris, clavier, page changée : la main passe à l'utilisateur
            if (Math.Abs(Offset - _shown) > 1) { Stop(); return; }
            double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Min((now - _last).TotalSeconds, 0.1);
            _last = now;
            _target = Math.Min(_target, Limit);
            _position += (_target - _position) * (1 - Math.Exp(-dt / _ease));
            if (Math.Abs(_target - _position) < 0.5) _position = _target;
            _shown = _position == _target ? _target : Math.Clamp(Math.Round(_position), 0, Limit);
            if (_horizontal) _viewer.ScrollToHorizontalOffset(_shown); else _viewer.ScrollToVerticalOffset(_shown);
            if (_position == _target) Stop();
        }

        /// <summary>Banc de test.</summary>
        public bool Running => _running;
    }

    /// <summary>Banc de test : la liste défile encore.</summary>
    internal static bool SelfTestGliding(ScrollViewer viewer) => Glides.TryGetValue(viewer, out var g) && g.Running;

    /// <summary>Rangées horizontales, et ce qu'il faut faire quand on glisse de côté sur le pavé tactile.</summary>
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, Action<double>> HorizontalScrollers = new();

    /// <summary>Glissement horizontal (pavé tactile, molette inclinable) sur l'élément sous la souris.</summary>
    public static bool HorizontalWheel(DependencyObject? d, double delta)
    {
        while (d != null)
        {
            if (d is ScrollViewer sv && HorizontalScrollers.TryGetValue(sv, out var scroll)) { scroll(delta); return true; }
            if (d is ScrollViewer { ScrollableWidth: > 0 } other) { SmoothSide(other, delta); return true; }
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    static bool InsideCarousel(DependencyObject? d, DependencyObject stop)
    {
        while (d != null && d != stop)
        {
            if (d is ScrollViewer { Tag: "hscroll", ScrollableWidth: > 0 }) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    /// <summary>
    /// Rangée qui défile horizontalement, comme les thèmes d'Opera GX : la molette la fait glisser (en douceur),
    /// et une fine barre en dessous montre la position (accent sur la piste) ; on peut aussi cliquer ou glisser
    /// sur la barre.
    /// </summary>
    public static FrameworkElement Carousel(FrameworkElement content)
    {
        var sv = new ScrollViewer
        {
            Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Tag = "hscroll", Focusable = false,
        };
        var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5) };
        track.SetResourceReference(Border.BackgroundProperty, "Border");
        var thumb = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        thumb.SetResourceReference(Border.BackgroundProperty, "Accent");
        var bar = new Grid { Margin = new Thickness(0, 10, 0, 0), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Height = 11 };
        track.VerticalAlignment = thumb.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(track);
        bar.Children.Add(thumb);
        void Update()
        {
            double vw = sv.ViewportWidth, ew = sv.ExtentWidth, w = bar.ActualWidth;
            bar.Visibility = ew > vw + 1 ? Visibility.Visible : Visibility.Hidden;
            if (ew <= 0 || w <= 0) return;
            double tw = Math.Max(30, w * vw / ew);
            thumb.Width = tw;
            thumb.Margin = new Thickness((w - tw) * (sv.HorizontalOffset / Math.Max(1, ew - vw)), 0, 0, 0);
        }
        sv.ScrollChanged += (_, _) => Update();
        bar.SizeChanged += (_, _) => Update();

        var glide = new Glide(sv, true, 0.05);
        // Molette de souris (crans de 120) : la rangée défile ; pavé tactile vertical (petits pas) : la page défile
        sv.PreviewMouseWheel += (_, e) =>
        {
            if (sv.ScrollableWidth <= 0 || Touchpad.Fine(e.Delta)) return;
            glide.By(-e.Delta / 120.0 * 140);
            e.Handled = true;
        };
        // Glissement horizontal du pavé tactile (WM_MOUSEHWHEEL, relayé par la fenêtre) : suit le doigt
        HorizontalScrollers.AddOrUpdate(sv, glide.By);
        void FromBar(double x)
        {
            double w = bar.ActualWidth, tw = thumb.Width;
            if (w <= tw) return;
            glide.To((x - tw / 2) / (w - tw) * sv.ScrollableWidth);
        }
        bar.MouseLeftButtonDown += (_, e) => { bar.CaptureMouse(); FromBar(e.GetPosition(bar).X); e.Handled = true; };
        bar.MouseMove += (_, e) => { if (bar.IsMouseCaptured) FromBar(e.GetPosition(bar).X); };
        bar.MouseLeftButtonUp += (_, _) => bar.ReleaseMouseCapture();

        var stack = new StackPanel();
        stack.Children.Add(sv);
        stack.Children.Add(bar);
        return stack;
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
    // Dessiné une fois puis gardé en image : le défilement des pages ne le redessine plus à chaque image
    public GxBackdrop() { CacheMode = new BitmapCache { SnapsToDevicePixels = true }; IsHitTestVisible = false; }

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
            // Mesuré sur GX : #131615 sur les bords, à peine plus sombre au centre (#0F1211)
            var mid = GxShell.Secondary(6.5);
            var dark = new RadialGradientBrush(mid, Color.FromArgb(0, mid.R, mid.G, mid.B))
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
        // (fondu vers la même couleur transparente : « Colors.Transparent » est du blanc transparent et dessinait un halo gris)
        var fc = light ? ((bg as SolidColorBrush)?.Color ?? GxShell.PageBg) : GxShell.Secondary(6.5);
        var fade = new RadialGradientBrush(fc, Color.FromArgb(0, fc.R, fc.G, fc.B)) { Center = c, GradientOrigin = c, RadiusX = w * 0.45, RadiusY = h * 0.42, MappingMode = BrushMappingMode.Absolute };
        fade.GradientStops[0].Offset = 0.25;
        dc.DrawRectangle(fade, null, new Rect(0, 0, w, h));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }
}
