using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Threading;
using System.Threading.Tasks;

namespace Plume;

/// <summary>
/// Page Paramètres, copie de celle d'Opera GX : barre du haut (MODS … EXTENSIONS, PARAMÈTRES au centre en grand),
/// menu à gauche dans une carte (mêmes rubriques, même ordre, mêmes icônes), recherche « Rechercher un paramètre »,
/// réglages en groupes (« THÈMES », « FONDS D'ÉCRAN »…) dans une colonne centrale, défilement doux.
/// Chaque changement est enregistré et appliqué tout de suite, sans bouton « Valider ».
/// </summary>
public class SettingsWindow : Border
{
    readonly MainWindow _main;
    readonly StackPanel _nav = new() { Margin = new Thickness(16, 16, 16, 16) };
    readonly StackPanel _page = new() { Margin = new Thickness(0, 0, 0, 80) };
    readonly ScrollViewer _scroll;
    readonly TextBox _search = new() { VerticalContentAlignment = VerticalAlignment.Center };
    readonly Dictionary<string, StackPanel> _pages = new();
    readonly Dictionary<string, Border> _navItems = new();
    string _current = "apparence";
    string _target = "apparence";
    int _chipGroup;

    static readonly (string Name, string Url)[] SearchEngines =
    {
        ("Brave Search", "https://search.brave.com/search?q="),
        ("DuckDuckGo", "https://duckduckgo.com/?q="),
        ("Qwant", "https://www.qwant.com/?q="),
        ("Ecosia", "https://www.ecosia.org/search?q="),
        ("Startpage", "https://www.startpage.com/do/search?q="),
        ("Google", "https://www.google.com/search?q="),
        ("Bing", "https://www.bing.com/search?q="),
    };

    /// <summary>Rubriques du menu de gauche, dans l'ordre d'Opera GX ("" = trait de séparation).</summary>
    static readonly (string Id, string Label, string Icon, bool External)[] NavItems =
    {
        ("apparence", "Apparence", "\uE771", false),
        ("fonctionnalites", "Fonctionnalités", "GX", false),
        ("synchro", "Synchronisation", "\uE895", false),
        ("earlybird", "Early Bird", "\uE709", false),
        ("video", "Vidéo", "\uE714", false),
        ("ai", "Opera AI", "\uE945", false),
        ("maison", "Maison connectée", "\uE80F", false),
        ("", "", "", false),
        ("motsdepasse", "Saisie automatique et mots de passe", "\uE8D7", false),
        ("vpn", "VPN", "\uE774", false),
        ("confidentialite", "Confidentialité et sécurité", "\uE72E", false),
        ("moteur", "Moteur de recherche", "\uE721", false),
        ("navdefaut", "Navigateur par défaut", "\uE737", false),
        ("demarrage", "Au démarrage", "\uE7E8", false),
        ("", "", "", false),
        ("langues", "Langues", "\uE8C1", false),
        ("telechargements", "Téléchargements", "\uE896", false),
        ("accessibilite", "Accessibilité", "\uE776", false),
        ("systeme", "Système", "\uE770", false),
        ("reset", "Réinitialiser les paramètres", "\uE72C", false),
        ("", "", "", false),
        ("maj", "Mise à jour et récupération", "\uE895", true),
        ("apropos", "À propos de Plume", "\uE946", true),
    };

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        GxShell.ApplyPalette(this);
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        Focusable = true;

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        GxShell.SmoothScroll(_scroll);
        Child = BuildLayout();
        Build();

        Loaded += (_, _) => ThemeManager.Changed += OnThemeChanged;
        Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    void OnThemeChanged()
    {
        GxShell.ApplyPalette(this);
        Refresh();
    }

    UIElement BuildLayout()
    {
        var root = new Grid();
        root.Children.Add(new GxBackdrop());

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(140) });
        grid.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(grid);

        // Barre du haut
        var top = GxShell.TopNav("settings", id => GxShell.Open(_main, id));
        top.Margin = new Thickness(0, 20, 0, 0);
        grid.Children.Add(top);

        // Colonne centrale (recherche + réglages), centrée sur la page comme dans Opera GX
        var column = new StackPanel { Width = 790, HorizontalAlignment = HorizontalAlignment.Center };
        column.Children.Add(SearchBox());
        column.Children.Add(_page);
        _scroll.Content = column;
        Grid.SetRow(_scroll, 1);
        grid.Children.Add(_scroll);

        // Menu de gauche : une carte fixe, le contenu défile à côté
        var navCard = new Border
        {
            Width = 300, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(108, 0, 0, 16), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false },
        };
        navCard.SetResourceReference(Border.BackgroundProperty, "GxNavCard");
        navCard.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        Grid.SetRow(navCard, 1);
        grid.Children.Add(navCard);

        // Fenêtre étroite : la colonne se décale pour ne pas passer sous le menu
        SizeChanged += (_, _) =>
        {
            GxShell.FitColumns(ActualWidth, navCard, column, 0);
            navCard.MaxHeight = Math.Max(200, ActualHeight - 140 - 16);
        };
        BuildNav();
        return root;
    }

    /// <summary>« Rechercher un paramètre » : un champ sombre dans une carte, loupe à gauche.</summary>
    FrameworkElement SearchBox()
    {
        var icon = Ui.Icon("I_Search", "IcoSm");
        icon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        icon.Margin = new Thickness(10, 0, 6, 0);
        icon.Width = 13; icon.Height = 13;
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        _search.FontSize = 14;
        var hint = Ui.Text("Rechercher un paramètre", 14, "TextDim");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text == "" ? Visibility.Visible : Visibility.Collapsed; Filter(_search.Text); };
        var field = new Grid();
        field.Children.Add(hint);
        field.Children.Add(_search);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(field);
        var inner = new Border { Child = row, Height = 32, CornerRadius = new CornerRadius(2) };
        inner.SetResourceReference(Border.BackgroundProperty, "BgInput");
        var outer = new Border { Child = inner, Padding = new Thickness(7), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 14) };
        outer.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        outer.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        return outer;
    }

    void BuildNav()
    {
        _nav.Children.Clear();
        _navItems.Clear();
        foreach (var (id, label, icon, external) in NavItems)
        {
            if (id == "")
            {
                var sep = new Border { Height = 1, Margin = new Thickness(10, 6, 10, 6) };
                sep.SetResourceReference(Border.BackgroundProperty, "Border");
                _nav.Children.Add(sep);
                continue;
            }
            FrameworkElement glyph;
            if (icon == "GX")
            {
                var gx = new TextBlock { Text = "GX", FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
                gx.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
                gx.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
                glyph = gx;
            }
            else glyph = Glyph(icon, 16, "TextMain");
            glyph.Width = 22;
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var text = new TextBlock
            {
                Text = label.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), LineHeight = 13,
            };
            text.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            var dock = new DockPanel();
            DockPanel.SetDock(glyph, Dock.Left);
            dock.Children.Add(glyph);
            if (external)
            {
                var ext = Glyph("\uE8A7", 13, "TextMain");
                DockPanel.SetDock(ext, Dock.Right);
                dock.Children.Add(ext);
            }
            dock.Children.Add(text);
            var item = new Border { Child = dock, Padding = new Thickness(8, 0, 10, 0), MinHeight = 40, CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var target = id;
            item.MouseEnter += (_, _) => { if (_current != target) item.SetResourceReference(Border.BackgroundProperty, "GxNavSelected"); item.Opacity = _current == target ? 1 : 0.85; };
            item.MouseLeave += (_, _) => { item.Opacity = 1; if (_current != target) item.Background = Brushes.Transparent; };
            item.MouseLeftButtonUp += (_, _) =>
            {
                GxSounds.Play("CLICK");
                _search.Text = "";
                // « Mise à jour et récupération ↗ » et « À propos ↗ » ouvrent la page à part, comme dans Opera GX
                if (external) { _main.OpenUpdatePage(); return; }
                ShowPage(target);
            };
            _navItems[id] = item;
            _nav.Children.Add(item);
        }
    }

    /// <summary>Affiche une rubrique (comme un clic dans le menu de gauche) et remonte en haut.</summary>
    /// <summary>Toutes les rubriques (banc de test).</summary>
    internal IReadOnlyList<string> PageIds => _pages.Keys.ToList();

    public void ShowPage(string id)
    {
        if (!_pages.ContainsKey(id)) return;
        _current = id;
        foreach (var (key, page) in _pages) page.Visibility = key == id ? Visibility.Visible : Visibility.Collapsed;
        var navId = _parentOf.TryGetValue(id, out var parent) ? parent : id;
        foreach (var (key, item) in _navItems)
        {
            if (key == navId) item.SetResourceReference(Border.BackgroundProperty, "GxNavSelected");
            else item.Background = Brushes.Transparent;
        }
        _scroll.ScrollToVerticalOffset(0);
    }

    /// <summary>Reconstruit la page (après un changement fait ailleurs, ou de thème), sans perdre la position.</summary>
    public void Refresh()
    {
        var offset = _scroll.VerticalOffset;
        Build();
        if (_search.Text != "") Filter(_search.Text);
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(offset);
    }

    /// <summary>
    /// Recherche : comme dans Opera GX, elle porte sur toutes les rubriques ; seuls les groupes qui contiennent
    /// le texte restent affichés.
    /// </summary>
    void Filter(string text)
    {
        text = text.Trim();
        if (text == "") { ShowPage(_current); foreach (var page in _pages.Values) foreach (UIElement g in page.Children) g.Visibility = Visibility.Visible; return; }
        foreach (var (key, page) in _pages)
        {
            bool any = false;
            foreach (UIElement group in page.Children)
            {
                bool show = TextOf(group).Contains(text, StringComparison.CurrentCultureIgnoreCase);
                group.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                any |= show;
            }
            page.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var item in _navItems.Values) item.Background = Brushes.Transparent;
    }

    static string TextOf(DependencyObject root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(DependencyObject d)
        {
            if (d is TextBlock t) sb.Append(t.Text).Append(' ');
            else if (d is ContentControl { Content: string c }) sb.Append(c).Append(' ');
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject o) Walk(o);
        }
        Walk(root);
        return sb.ToString();
    }

    readonly Dictionary<string, string> _parentOf = new();

    StackPanel NewPage(string id)
    {
        var page = new StackPanel();
        _pages[id] = page;
        _page.Children.Add(page);
        return page;
    }

    /// <summary>
    /// Sous-page (comme opera://settings/browser_sounds) : ouverte par une ligne « ⟶ », avec un retour en haut.
    /// Le menu de gauche garde la rubrique parente en surbrillance.
    /// </summary>
    void SubPage(string parent, string id, string title, Action build)
    {
        var page = NewPage(id);
        _parentOf[id] = parent;
        var back = new StackPanel { Orientation = Orientation.Horizontal, Cursor = Cursors.Hand, Margin = new Thickness(0, 22, 0, 4), Background = Brushes.Transparent };
        var arrow = new System.Windows.Shapes.Path { Data = Geometry.Parse("M28,5 H0 M5,1 L0,5 L5,9"), StrokeThickness = 1.3, Width = 30, Height = 10, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextMain");
        back.Children.Add(arrow);
        var t = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        back.Children.Add(t);
        back.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); ShowPage(parent); };
        page.Children.Add(back);
        build();
    }

    /// <summary>Ligne qui ouvre une sous-page ou une autre fenêtre : libellé (et explication) à gauche, « ⟶ » à droite.</summary>
    FrameworkElement ArrowRow(string title, string? description, Action open, string? glyph = null)
    {
        var path = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,5 H28 M23,1 L28,5 L23,9"), StrokeThickness = 1.3, Width = 30, Height = 10, Stretch = Stretch.None };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextMain");
        var row = Row(title, description, path);
        if (glyph != null && row is Grid g && g.Children[0] is StackPanel text)
        {
            var icon = Glyph(glyph, 14, "TextMain");
            icon.Margin = new Thickness(0, 2, 14, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            var withIcon = new DockPanel();
            g.Children.Remove(text);
            DockPanel.SetDock(icon, Dock.Left);
            withIcon.Children.Add(icon);
            withIcon.Children.Add(text);
            g.Children.Insert(0, withIcon);
        }
        var host = new Border { Child = row, Background = Brushes.Transparent, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(3) };
        host.MouseEnter += (_, _) => host.SetResourceReference(Border.BackgroundProperty, "GxNavSelected");
        host.MouseLeave += (_, _) => host.Background = Brushes.Transparent;
        host.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); open(); };
        return host;
    }

    /// <summary>Options qui dépendent de la ligne au-dessus : un panneau plus sombre en retrait (Opera GX).</summary>
    static FrameworkElement Inset(params UIElement?[] rows)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var r in rows.Where(r => r != null)) stack.Children.Add(r!);
        var b = new Border { Child = stack, Margin = new Thickness(12, 2, 12, 8), CornerRadius = new CornerRadius(3) };
        b.Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
        return b;
    }

    /// <summary>Liste déroulante façon Opera GX (fond sombre, chevron).</summary>
    static ComboBox Combo((string Key, string Text)[] items, string current, Action<string> picked, double width = 250)
    {
        var combo = new ComboBox { Width = width, Height = 34, FontSize = 13.5 };
        combo.SetResourceReference(StyleProperty, "GxCombo");
        foreach (var (_, text) in items) combo.Items.Add(text);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Key == current));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { GxSounds.Play("CLICK"); picked(items[combo.SelectedIndex].Key); } };
        return combo;
    }

    /// <summary>Choix unique en pastilles rondes, une par ligne (Au démarrage, WebRTC…).</summary>
    FrameworkElement RadioList((string Key, string Text)[] items, string current, Action<string> picked)
    {
        var group = "radio" + _chipGroup++;
        var stack = new StackPanel { Margin = new Thickness(26, 10, 26, 10) };
        foreach (var (key, text) in items)
        {
            var k = key;
            var rb = new RadioButton { GroupName = group, IsChecked = key == current, Margin = new Thickness(0, 6, 0, 6), VerticalContentAlignment = VerticalAlignment.Center,
                Content = new TextBlock { Text = text, FontSize = 14, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap } };
            rb.SetResourceReference(StyleProperty, "GxRadio");
            rb.Checked += (_, _) => { GxSounds.Play("SWITCH_TOGGLE"); picked(k); };
            stack.Children.Add(rb);
        }
        return stack;
    }

    void StartChanged()
    {
        App.Settings.Save();
        StartPage.WriteConfig();
        _main.RefreshStartPages();
    }

    void Build()
    {
        _page.Children.Clear();
        _pages.Clear();
        _parentOf.Clear();
        foreach (var (id, _, _, _) in NavItems)
            if (id != "" && !_pages.ContainsKey(id)) NewPage(id);
        var s = App.Settings;

        // ═════════ APPARENCE (opera://settings/appearance) ═════════
        _pages["apparence"].Children.Add(new EasySetupPanel(_main, "theme", "wallpaper", "appearance"));

        var groupTabs = s.TabsOnTop ? null : Row("Liste des onglets à gauche", "Réduite aux icônes, elle se déploie quand la souris s'en approche ; ou toujours ouverte.",
            Combo(new[] { ("hover", "Se déploie au survol"), ("pinned", "Toujours ouverte") }, s.TabsPinned ? "pinned" : "hover",
                key => { s.TabsPinned = key == "pinned"; s.Save(); _main.ApplyTabLayout(); }));
        Section("apparence", "Interface utilisateur",
            Card(
                Row("Position des onglets", "En haut comme Opera GX, ou à gauche. Après redémarrage de Plume.",
                    Combo(new[] { ("top", "En haut"), ("left", "À gauche") }, s.TabsOnTop ? "top" : "left", key => { s.TabsOnTop = key == "top"; s.Save(); })),
                groupTabs,
                Row("Créer automatiquement des îlots d'onglets", "Les onglets ouverts depuis une page restent groupés avec elle, d'une même couleur.",
                    Switch(s.TabIslands, on => { s.TabIslands = on; s.Save(); })),
                Row("Afficher les traces des onglets utilisés récemment", "Un point marque les cinq derniers onglets consultés.",
                    Switch(s.TabTraces, on => { s.TabTraces = on; s.Save(); })),
                Row("Mettre les onglets inactifs en attente pour économiser de la mémoire", null,
                    Switch(s.SuspendTabsAfterMinutes > 0, on => { s.SuspendTabsAfterMinutes = on ? 5 : 0; s.Save(); _main.ReapplyGxSettings(); Refresh(); })),
                s.SuspendTabsAfterMinutes > 0 ? Inset(Row("Mettre en attente après", null,
                    Combo(new[] { ("1", "1 minute"), ("5", "5 minutes"), ("15", "15 minutes"), ("30", "30 minutes"), ("60", "1 heure") }, s.SuspendTabsAfterMinutes.ToString(),
                        key => { s.SuspendTabsAfterMinutes = int.Parse(key); s.Save(); _main.ReapplyGxSettings(); }))) : null,
                Row("Suspendre les onglets inactifs pour libérer la mémoire", "Un onglet caché longtemps est vidé de la mémoire ; il se recharge quand tu l'ouvres.",
                    Switch(s.UnloadTabsAfterMinutes > 0, on => { s.UnloadTabsAfterMinutes = on ? 15 : 0; s.Save(); _main.ReapplyGxSettings(); Refresh(); })),
                s.UnloadTabsAfterMinutes > 0 ? Inset(Row("Suspendre après", null,
                    Combo(new[] { ("5", "5 minutes"), ("15", "15 minutes"), ("30", "30 minutes"), ("60", "1 heure"), ("240", "4 heures") }, s.UnloadTabsAfterMinutes.ToString(),
                        key => { s.UnloadTabsAfterMinutes = int.Parse(key); s.Save(); _main.ReapplyGxSettings(); }))) : null,
                Row("Faire défiler les onglets dans l'ordre d'utilisation", "Ctrl+Tab montre les onglets, des derniers vus aux plus anciens.",
                    Switch(s.TabCycler, on => { s.TabCycler = on; s.Save(); })),
                Row("Demander aux sites leur thème sombre", null,
                    Switch(s.DarkSites, on => { s.DarkSites = on; s.Save(); _main.ApplyAllProfiles(); _main.UpdateDarkButton(); _main.ApplyNightMode(); }))));

        Section("apparence", "Barre latérale",
            Card(
                Row("Utiliser les icônes GX Messenger", null, Switch(s.GxMessengerIcons, on => { s.GxMessengerIcons = on; s.Save(); _main.RenderSidebarPanels(); })),
                BrowserTab.Horizontal ? Row("Afficher la barre latérale", null, Switch(s.ShowSidebar, on => { s.ShowSidebar = on; s.Save(); _main.ApplyTabLayout(); })) : null,
                Row("Colorier les icônes avec une couleur primaire", null, Switch(s.IconsAccent, on => { s.IconsAccent = on; s.Save(); _main.GxApplyLook(); })),
                Row("Épingler un panneau repousse la page", "La punaise d'un panneau le fixe à côté de la page, qui rétrécit.",
                    Switch(s.PinnedPanelsPushPage, on => { s.PinnedPanelsPushPage = on; s.Save(); _main.GxUpdateDockedPanels(); })),
                ArrowRow("Éléments de la barre latérale", null, () => ShowPage("barre-elements"))));
        SubPage("apparence", "barre-elements", "Éléments de la barre latérale", () =>
        {
            var services = GxPlayerPanel.Services.Select(x => (x.Key, x.Name)).ToArray();
            var rows = new List<UIElement?>();
            foreach (var panel in MainWindow.SitePanels)
            {
                var key = panel.Key;
                rows.Add(Row(panel.Name, null, Switch(s.SidebarPanels.Contains(key), on =>
                {
                    s.SidebarPanels.Remove(key);
                    if (on) s.SidebarPanels.Add(key);
                    s.Save();
                    _main.RenderSidebarPanels();
                })));
            }
            Section("barre-elements", "Messageries", Card(rows.ToArray()));
            Section("barre-elements", "Espaces de travail",
                Card(Row("Afficher les espaces de travail", "En haut de la barre latérale (masqués par défaut, comme dans Opera GX).",
                    Switch(s.ShowWorkspaces, on => { s.ShowWorkspaces = on; s.Save(); _main.GxRearrangeSidebar(); _main.GxRefreshTabVisibility(); }))));
            Section("barre-elements", "Lecteur",
                Card(Row("Service du lecteur", "Icône ♪ de la barre latérale (Ctrl+Maj+M).",
                    Combo(services, s.PlayerService, key => _main.SwitchMusicService(key)))));
        });

        Section("apparence", "Page de démarrage",
            Card(
                Row("Masquer le champ de recherche", null, Switch(!s.ShowStartSearch, on => { s.ShowStartSearch = !on; StartChanged(); })),
                Row("Masquer l'Accès rapide", null, Switch(s.FocusMode, on => { s.FocusMode = on; StartChanged(); })),
                Row("Position d'Accès Rapide", null, Combo(new[] { ("auto", "Auto"), ("top", "Haut"), ("center", "Centre") }, s.QuickAccessPosition,
                    key => { s.QuickAccessPosition = key; StartChanged(); })),
                Row("Effet de numérotation rapide", null, Combo(new[] { ("none", "Aucune"), ("lift", "Soulever"), ("glow", "Lueur"), ("zoom", "Zoom") }, s.TileAnimation,
                    key => { s.TileAnimation = key; StartChanged(); })),
                Row("Afficher les noms des accès rapides", null, Switch(s.ShowTileNames, on => { s.ShowTileNames = on; StartChanged(); })),
                Row("Utiliser des tuiles d'accès rapide plus grandes", null, Switch(s.TileSize == "large", on => { s.TileSize = on ? "large" : "normal"; StartChanged(); })),
                Row("Afficher les suggestions d'Accès rapide", null, Switch(s.ShowSuggestions, on => { s.ShowSuggestions = on; StartChanged(); })),
                Row("Ajuster automatiquement le nombre maximum de colonnes", null, Switch(s.DialColumns == 0, on => { s.DialColumns = on ? 0 : 5; StartChanged(); Refresh(); })),
                s.DialColumns > 0 ? Inset(Row("Nombre maximum de colonnes", null, Combo(new[] { ("3", "3"), ("4", "4"), ("5", "5"), ("6", "6"), ("7", "7"), ("8", "8") },
                    s.DialColumns.ToString(), key => { s.DialColumns = int.Parse(key); StartChanged(); }))) : null));

        // ═════════ FONCTIONNALITÉS (opera://settings/features) ═════════
        Section("fonctionnalites", "Fonctionnalités GX",
            Card(
                ArrowRow("Sons du navigateur", null, () => ShowPage("sons")),
                ArrowRow("Sons du clavier", null, () => ShowPage("clavier")),
                ArrowRow("Musique de fond", null, () => ShowPage("musique")),
                ArrowRow("Shaders", null, () => ShowPage("shaders")),
                ArrowRow("Web modding", null, () => ShowPage("webmodding")),
                ArrowRow("Panic button", null, () => ShowPage("panic")),
                BrowserTab.Horizontal ? Row("Afficher la barre latérale", null, Switch(s.ShowSidebar, on => { s.ShowSidebar = on; s.Save(); _main.ApplyTabLayout(); })) : null,
                Row("Forcer les pages sombres", "Assombrit tous les sites (moteur de Dark Reader, comme Brave).", Switch(s.ForceDarkAllSites, on => { s.ForceDarkAllSites = on; if (on) s.DarkSites = true; s.Save(); _main.ForceDarkItem.IsChecked = on; _main.ApplyAllProfiles(); _main.UpdateDarkButton(); _main.ApplyNightMode(); }))));

        SubPage("fonctionnalites", "sons", "Sons du navigateur", () =>
        {
            var rows = new List<UIElement?>
            {
                Row("Sons du navigateur", "Clics, survols, onglets, interrupteurs… Un GX Mod peut les remplacer.", Switch(s.BrowserSounds, on => { s.BrowserSounds = on; s.Save(); })),
                Row("Volume principal", null, VolumeSlider(s.SoundVolume, 1, v => s.SoundVolume = v)),
            };
            foreach (var (id, name, hint) in GxSounds.Categories.Where(c => c.Id != "typing"))
            {
                var cat = id;
                var current = s.SoundCategoryVolumes.TryGetValue(cat, out var v) ? v : 1;
                rows.Add(Row(name, hint, VolumeSlider(current, 2, nv => s.SoundCategoryVolumes[cat] = nv)));
            }
            Section("sons", "Sons du navigateur", Card(rows.ToArray()));
        });
        SubPage("fonctionnalites", "clavier", "Sons du clavier", () =>
        {
            var current = s.SoundCategoryVolumes.TryGetValue("typing", out var v) ? v : 1;
            Section("clavier", "Sons du clavier",
                Card(Row("Sons du clavier", "Un son à chaque touche tapée dans Plume.", Switch(s.KeyboardSounds, on => { s.KeyboardSounds = on; s.Save(); _main.UpdateKeyboardHook(); })),
                    Row("Volume", null, VolumeSlider(current, 2, nv => s.SoundCategoryVolumes["typing"] = nv))));
        });
        SubPage("fonctionnalites", "musique", "Musique de fond", () =>
            Section("musique", "Musique de fond",
                Card(Row("Musique de fond", "Elle s'intensifie quand tu tapes et cliques, et s'apaise quand tu lis.", Switch(s.BackgroundMusic, on => { s.BackgroundMusic = on; s.Save(); BackgroundMusic.Apply(); })),
                    Row("Volume", null, VolumeSlider(s.BackgroundMusicVolume, 1, v => { s.BackgroundMusicVolume = v; BackgroundMusic.Apply(); })))));
        SubPage("fonctionnalites", "shaders", "Shaders", () =>
            Section("shaders", "Shaders",
                Card(Row("Activer les shaders", "Filtres visuels sur toutes les pages ; icône Shaders dans la barre latérale.",
                        Switch(s.ShadersEnabled, on => { s.ShadersEnabled = on; s.Save(); _main.ApplyShadersVisibility(); _main.GxApplyPageStyles(); })),
                    RadioList(GxPage.Shaders.Select(x => (x.Id, x.Name)).ToArray(), s.Shader, id => _main.GxSetShader(id)))));
        SubPage("fonctionnalites", "webmodding", "Web modding", () =>
            Section("webmodding", "Web modding",
                Card(Row("Web modding", "Les GX Mods installés peuvent changer l'apparence des sites.", Switch(s.WebModding, on => { s.WebModding = on; s.Save(); _main.GxApplyPageStyles(); })),
                    ArrowRow("Gérer les GX Mods", null, () => _main.OpenExtensionsPage()))));
        SubPage("fonctionnalites", "panic", "Panic button", () =>
        {
            var panicInput = Input(s.PanicUrl, "https://fr.wikipedia.org", text =>
            {
                var url = NormalizeWebUrl(text);
                if (url == null) return "Adresse invalide : elle doit commencer par https:// ou http://";
                s.PanicUrl = url;
                s.Save();
                return null;
            });
            Section("panic", "Panic button",
                Card(Row("Panic button", "Coupe le son, met les vidéos en pause et cache tous les onglets derrière un site sage. La même touche ramène tout.",
                        Switch(s.PanicButton, on => { s.PanicButton = on; s.Save(); })),
                    Row("Raccourci", null, Combo(new[] { ("F12", "F12"), ("F9", "F9"), ("F10", "F10"), ("Pause", "Pause"), ("Scroll", "Arrêt défil") }, s.PanicKey,
                        key => { s.PanicKey = key; s.Save(); })),
                    Row("Site affiché", null, panicInput, stacked: true)));
        });

        Section("fonctionnalites", "Économiseur de batterie",
            Card(
                Row("Activer l'économiseur de batterie", "Réduit les animations, met les onglets en veille plus tôt et ralentit les pages cachées.",
                    Switch(s.BatterySaverMode != "off", on => { s.BatterySaverMode = on ? "auto" : "off"; s.Save(); BatterySaver.Update(); Refresh(); })),
                s.BatterySaverMode != "off" ? Inset(Row("Économiser la batterie automatiquement", "Seulement quand l'ordinateur n'est pas branché (sinon : toujours).",
                    Switch(s.BatterySaverMode == "auto", on => { s.BatterySaverMode = on ? "auto" : "on"; s.Save(); BatterySaver.Update(); }))) : null));

        Section("fonctionnalites", "Lecteur",
            Card(Row("Mettre automatiquement la lecture en pause lorsque d'autres fichiers multimédias sont lus", null,
                Switch(s.PlayerAutoPause, on => { s.PlayerAutoPause = on; s.Save(); }))));

        Section("fonctionnalites", "Fake My History",
            Card(Row("Fake My History automatique", "Après 14 jours sans ouvrir Plume, l'historique est remplacé par des recherches sages. « Redeem my soul » (Historique, Ctrl+H) le fait tout de suite.",
                Switch(s.FakeHistoryAuto, on => { s.FakeHistoryAuto = on; s.Save(); }))));

        // ═════════ SYNCHRONISATION ═════════
        Section("synchro", "Synchronisation",
            Card(Row("Plume sur Android", "Plume n'a pas de compte en ligne : rien n'est envoyé sur un serveur. Installe l'appli Android depuis ton PC.",
                Action("Se connecter", () => _main.GxOpenAndroid()))));

        // ═════════ EARLY BIRD ═════════
        Section("earlybird", "Early Bird",
            Card(Row("Early Bird", "Plume n'a qu'un canal : chaque version est publiée dès qu'elle est prête. « Mise à jour et récupération » l'installe.",
                Action("Vérifier", () => _main.OpenUpdatePage()))));

        // ═════════ VIDÉO ═════════
        Section("video", "Détachement de la vidéo",
            Card(Row("Activer le détachement des vidéos", "Un bouton en haut des vidéos les détache dans une fenêtre flottante, toujours au-dessus.",
                Switch(s.VideoPopout, on => { s.VideoPopout = on; s.Save(); }))));

        Unavailable("ai", "Services IA", "Les assistants d'Opera (Opera AI, ChatGPT intégré…) passent par les serveurs d'Opera : Plume ne les a pas. Tu peux ajouter ChatGPT en tuile de la page de démarrage.");
        Unavailable("maison", "Maison connectée", "La prise en charge de MQTT et des objets connectés dépend des services d'Opera : Plume ne l'a pas.");
        Unavailable("motsdepasse", "Saisie automatique et mots de passe", "Plume n'enregistre pas de mots de passe ni de moyens de paiement. Les sites gardent ta connexion tant que tu ne l'effaces pas. Pour tes mots de passe, utilise un gestionnaire comme Bitwarden.");
        Unavailable("vpn", "VPN", "Le VPN d'Opera passe par ses serveurs : Plume ne peut pas le proposer. Un VPN installé dans Windows protège aussi Plume.");

        // ═════════ CONFIDENTIALITÉ ET SÉCURITÉ (opera://settings/privacy) ═════════
        Section("confidentialite", "Protection de confidentialité",
            Card(
                Row("Bloquer les publicités et surfer sur le Web jusqu'à trois fois plus vite", AdBlocker.Delegated ? "uBlock Origin s'en charge dans les onglets ; Plume bloque dans les onglets privés et les panneaux, et les pubs YouTube." : $"{AdBlocker.Count:N0} filtres (EasyList, EasyPrivacy, Liste FR), y compris les pubs YouTube.",
                    Switch(s.AdBlock, async on => { s.AdBlock = on; s.Save(); _main.ApplyAllProfiles(); _main.UpdateToolbar(); await _main.RefreshYouTubeAdBlock(); })),
                Row("Bloquer les traqueurs", "Retire les paramètres de pistage des liens et demande aux sites de ne pas te suivre (GPC).",
                    Switch(s.StripTrackingParams && s.GlobalPrivacyControl, on => { s.StripTrackingParams = on; s.GlobalPrivacyControl = on; s.Save(); }))));
        var privacy = new List<UIElement?>
        {
            ArrowRow("Supprimer données navigation", "Supprimer l'historique et les cookies, vider le cache, etc.", () => _main.ShowClearDataMenu(), ""),
            Row("Tout effacer à la fermeture de Plume", "Historique, cookies et cache. Les onglets ouverts ne sont pas gardés non plus.",
                Switch(s.ClearDataOnExit, on => { s.ClearDataOnExit = on; s.Save(); })),
            Row("HTTPS automatique", "Ouvre les sites en HTTPS ; s'ils ne le permettent pas, Plume prévient avant de passer en HTTP.",
                Switch(s.HttpsOnly, on => { s.HttpsOnly = on; s.Save(); })),
        };
        if (s.AdBlockWhitelist.Count > 0)
        {
            var sites = new StackPanel();
            foreach (var site in s.AdBlockWhitelist.ToList())
            {
                var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var again = Action("Réactiver", () => { s.AdBlockWhitelist.Remove(site); s.Save(); _main.UpdateToolbar(); Refresh(); });
                DockPanel.SetDock(again, Dock.Right);
                line.Children.Add(again);
                line.Children.Add(new TextBlock { Text = site, VerticalAlignment = VerticalAlignment.Center });
                sites.Children.Add(line);
            }
            privacy.Add(Row("Sites où le bloqueur est désactivé", null, sites, stacked: true));
        }
        Section("confidentialite", "Confidentialité et sécurité", Card(privacy.ToArray()));

        // ═════════ MOTEUR DE RECHERCHE ═════════
        bool known = SearchEngines.Any(e => e.Url == s.SearchUrl);
        var searchInput = Input(known ? "" : s.SearchUrl, "https://exemple.com/search?q=", text =>
        {
            var url = NormalizeWebUrl(text);
            if (url == null) return "Adresse invalide : elle doit commencer par https:// (le texte recherché est ajouté à la fin)";
            s.SearchUrl = url;
            s.Save();
            _main.RefreshStartPages();
            return null;
        });
        searchInput.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
        Section("moteur", "Moteur de recherche",
            Card(Row("Moteur de recherche", "Le moteur de recherche que vous sélectionnez sera utilisé par la barre d'adresse et la page de démarrage.",
                    Combo(SearchEngines.Select(e => (e.Url, e.Name)).Append(("custom", "Autre…")).ToArray(), known ? s.SearchUrl : "custom", key =>
                    {
                        searchInput.Visibility = key == "custom" ? Visibility.Visible : Visibility.Collapsed;
                        if (key == "custom") { ((TextBox)searchInput.Tag).Focus(); return; }
                        s.SearchUrl = key;
                        s.Save();
                        _main.RefreshStartPages();
                    })),
                searchInput));
        searchInput.Margin = new Thickness(26, 0, 26, 14);

        // ═════════ NAVIGATEUR PAR DÉFAUT ═════════
        Section("navdefaut", "Navigateur par défaut",
            Card(Row("Navigateur par défaut", "Faire de Plume le navigateur par défaut",
                Action("Définir par défaut", () => { try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); } catch { } }))));

        // ═════════ AU DÉMARRAGE (opera://settings/onStartup) ═════════
        var homeInput = Input(s.HomeUrl, "https://exemple.com", text =>
        {
            var url = NormalizeWebUrl(text);
            if (url == null) return "Adresse invalide : elle doit commencer par https:// ou http://";
            s.HomeUrl = url;
            s.Save();
            return null;
        });
        homeInput.Margin = new Thickness(52, 0, 26, 10);
        homeInput.Visibility = s.HomeUrl == "" ? Visibility.Collapsed : Visibility.Visible;
        string startMode = !s.RestoreSession ? (s.HomeUrl == "" ? "fresh" : "page") : "restore";
        Section("demarrage", "Au démarrage",
            Card(
                RadioList(new[] { ("fresh", "Commencer avec la page de démarrage"), ("restore", "Conserver les onglets de la session précédente"), ("page", "Ouvrir une page spécifique ou un ensemble de pages") },
                    startMode, key =>
                    {
                        s.RestoreSession = key == "restore";
                        homeInput.Visibility = key == "page" ? Visibility.Visible : Visibility.Collapsed;
                        if (key == "fresh") s.HomeUrl = "";
                        s.Save();
                        if (key == "page") ((TextBox)homeInput.Tag).Focus();
                    }),
                homeInput,
                Row("Écran de démarrage", null, Switch(s.SplashScreen, on => { s.SplashScreen = on; s.Save(); })),
                Row("Lancer au démarrage de mon ordinateur", null, Switch(LaunchAtStartup, on => LaunchAtStartup = on))));

        Unavailable("langues", "Langues", "Plume est en français. La langue demandée aux sites suit celle de Windows.");

        // ═════════ TÉLÉCHARGEMENTS ═════════
        var folderText = Dim(s.DownloadFolder == "" ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") : s.DownloadFolder);
        var change = Action("Changer", () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier des téléchargements" };
            if (s.DownloadFolder != "") dialog.InitialDirectory = s.DownloadFolder;
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            s.DownloadFolder = dialog.FolderName;
            s.Save();
            folderText.Text = s.DownloadFolder;
        });
        Section("telechargements", "Téléchargements",
            Card(
                Row("Emplacement", folderText.Text, change),
                Row("Demander la destination pour chaque fichier avant de télécharger", null, Switch(s.AskWhereToSave, on => { s.AskWhereToSave = on; s.Save(); }))));

        // ═════════ ACCESSIBILITÉ ═════════
        Section("accessibilite", "Accessibilité",
            Card(Row("Zoom de la page", "Taille par défaut des pages. Ctrl+0 revient à cette valeur.",
                Combo(new[] { ("75", "75 %"), ("90", "90 %"), ("100", "100 %"), ("110", "110 %"), ("125", "125 %"), ("150", "150 %"), ("175", "175 %") },
                    s.DefaultZoom.ToString(), key => { s.DefaultZoom = int.Parse(key); s.Save(); _main.UpdateToolbar(); }, 160)),
                Row("Balayer pour changer de page", "Deux doigts de côté sur le pavé tactile : page précédente ou suivante.",
                    Switch(s.SwipeNavigation, on => { s.SwipeNavigation = on; s.Save(); }))));

        // ═════════ SYSTÈME (opera://settings/system) ═════════
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        Section("systeme", "Système",
            Card(
                Row("Utiliser l'accélération graphique si disponible", "S'applique au prochain démarrage de Plume.",
                    Switch(s.HardwareAcceleration, on => { s.HardwareAcceleration = on; s.Save(); })),
                Inset(ArrowRow("Ouvrir les paramètres proxy de votre ordinateur", null, () =>
                {
                    try { Process.Start(new ProcessStartInfo("ms-settings:network-proxy") { UseShellExecute = true }); } catch { }
                }))));
        Section("systeme", "WebRTC",
            Card(RadioList(new[]
            {
                ("default", "Utiliser n'importe quelle interface réseau adaptée (recommandé)"),
                ("default_public_and_private_interfaces", "Utiliser uniquement les interfaces réseaux publiques et privées par défaut"),
                ("default_public_interface_only", "Utiliser uniquement les interfaces de réseau public"),
                ("disable_non_proxied_udp", "Désactiver les UDP sans proxy"),
            }, s.WebRtcPolicy != "" ? s.WebRtcPolicy : (s.WebRtcProtection ? "default_public_interface_only" : "default"),
                key => { s.WebRtcPolicy = key; s.WebRtcProtection = key != "default"; s.Save(); })));
        Section("systeme", "Données de Plume",
            Card(
                Row("Moteur", "Chromium embarqué (CEF), comme Opera GX.", Dim("Chromium " + CefSharp.Cef.ChromiumVersion)),
                Row("Réglages avancés", "Fichier settings.json. Redémarre Plume après l'avoir modifié.",
                    Action("Ouvrir settings.json", () =>
                    {
                        App.Settings.Save();
                        try
                        {
                            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"),
                                $"\"{Path.Combine(Settings.Folder, "settings.json")}\"") { UseShellExecute = true });
                        }
                        catch { }
                    })),
                Row("Dossier des données", "Favoris, session, réglages et données des sites.", Action("Ouvrir", () => OpenInExplorer(Settings.Folder)))));

        // ═════════ RÉINITIALISER LES PARAMÈTRES ═════════
        Section("reset", "Réinitialiser les paramètres",
            Card(ArrowRow("Restaurer les paramètres par défaut", null, () => ResetSettings(this, _main))));

        // ═════════ MISE À JOUR / À PROPOS : page à part ═════════
        var tokenInput = Input("", Updater.HasToken ? "Jeton enregistré. Colle-en un autre pour le remplacer" : "github_pat_…", text => { Updater.SetToken(text); return null; });
        Section("maj", "Mise à jour et récupération",
            Card(ArrowRow("Ouvrir « Mise à jour et récupération »", $"Version installée : {Updater.Current}.", () => _main.OpenUpdatePage()),
                Row("Jeton GitHub (facultatif)", "Inutile tant que le dépôt de Plume est public. Enregistré chiffré par Windows, envoyé uniquement à api.github.com.", tokenInput, stacked: true)));
        Section("apropos", "À propos de Plume",
            Card(Row("Version de Plume", null, Dim(version.Split('+')[0])),
                Row("Moteur", null, Dim("Chromium " + CefSharp.Cef.ChromiumVersion)),
                ArrowRow("Code source et signalement de problèmes", "github.com/soufeokr/Plume", () => _ = _main.GxOpenUrlTab("https://github.com/soufeokr/Plume"))));

        ShowPage(_pages.ContainsKey(_current) ? _current : "apparence");
    }

    /// <summary>Volume en curseur (0 à max, 1 = 100 %), enregistré au relâchement.</summary>
    FrameworkElement VolumeSlider(double value, double max, Action<double> set)
    {
        var label = Dim($"{value * 100:0} %");
        label.Width = 46;
        label.TextAlignment = TextAlignment.Right;
        var slider = new Slider { Minimum = 0, Maximum = max, Value = value, Width = 200, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { set(e.NewValue); label.Text = $"{e.NewValue * 100:0} %"; };
        slider.PreviewMouseLeftButtonUp += (_, _) => { App.Settings.Save(); GxSounds.Play("CLICK"); };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(slider);
        row.Children.Add(label);
        return row;
    }

    /// <summary>« Lancer au démarrage de mon ordinateur » : entrée Plume dans HKCU\…\Run.</summary>
    static bool LaunchAtStartup
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                return key?.GetValue("Plume") is string;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (value) key.SetValue("Plume", $"\"{Environment.ProcessPath}\"");
                else key.DeleteValue("Plume", false);
            }
            catch { }
        }
    }

    /// <summary>Rétablit les réglages d'origine (raccourcis gardés) puis redémarre Plume.</summary>
    public static void ResetSettings(FrameworkElement owner, MainWindow main)
    {
        if (MessageBox.Show(Window.GetWindow(owner)!, "Rétablir tous les réglages d'origine ? Favoris, historique, onglets et connexions sont gardés. Plume va redémarrer.",
                "Réinitialiser les paramètres", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var fresh = new Settings { SpeedDial = App.Settings.SpeedDial };
        try { File.WriteAllText(Path.Combine(Settings.Folder, "settings.json"), System.Text.Json.JsonSerializer.Serialize(fresh)); } catch { return; }
        App.SkipSettingsSave = true;
        try { Updater.Restart(); } catch { }
        main.Close();
    }

    /// <summary>Rubrique d'Opera GX que Plume n'a pas : une carte qui l'explique (pour s'y retrouver comme dans GX).</summary>
    void Unavailable(string page, string title, string text)
    {
        var t = Dim(text);
        t.FontSize = 13.5;
        Section(page, title, Card(new Border { Padding = new Thickness(26, 20, 26, 20), Child = t }));
    }

    /// <summary>Un groupe de réglages (« THÈMES », « FONDS D'ÉCRAN »…) dans une rubrique du menu.</summary>
    void Section(string page, string title, params UIElement[] content)
    {
        if (!_pages.TryGetValue(page, out var target)) return;
        var group = new StackPanel();
        var header = GxShell.GroupHeader(title);
        if (target.Children.Count == 0) header.Margin = new Thickness(0, 22, 0, 12);
        group.Children.Add(header);
        foreach (var c in content) group.Children.Add(c);
        target.Children.Add(group);
    }

    static Border Card(params UIElement?[] rows)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var row in rows.Where(r => r != null)) stack.Children.Add(row!);
        var card = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        return card;
    }

    /// <summary>Une ligne : titre, explication, et le réglage à droite (ou dessous si stacked).</summary>
    static FrameworkElement Row(string title, string? description, UIElement control, bool stacked = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14.5, TextWrapping = TextWrapping.Wrap });
        if (description != null)
        {
            var d = Dim(description);
            d.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(d);
        }

        if (stacked)
        {
            var panel = new StackPanel { Margin = new Thickness(26, 14, 26, 14) };
            panel.Children.Add(text);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(control);
            return panel;
        }

        var grid = new Grid { Margin = new Thickness(26, 13, 26, 13) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (control is FrameworkElement c) { c.Margin = new Thickness(24, 0, 0, 0); c.VerticalAlignment = VerticalAlignment.Center; }
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>Le choix proposé le plus proche de la valeur enregistrée (clé des puces).</summary>
    static string Nearest(double value, params double[] options) =>
        options.OrderBy(o => Math.Abs(o - value)).First().ToString(System.Globalization.CultureInfo.InvariantCulture);

    static TextBlock Dim(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        return t;
    }

    static TextBlock Glyph(string glyph, double size, string brush)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    static CheckBox Switch(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value };
        box.SetResourceReference(StyleProperty, "GxToggle");
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    /// <summary>Choix unique en segments, comme « Clair | Auto | Sombre » d'Opera GX.</summary>
    FrameworkElement Chips((string key, string label)[] options, string current, Action<string> picked)
    {
        var group = "chips" + _chipGroup++;
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = (options.Length + 5) / 6 };
        foreach (var (key, label) in options)
        {
            var chip = new RadioButton { Content = label, GroupName = group, IsChecked = key == current, Height = 38, FontSize = 13.5 };
            chip.SetResourceReference(StyleProperty, "GxSegment");
            chip.Checked += (_, _) => { GxSounds.Play("SWITCH_TOGGLE"); picked(key); };
            grid.Children.Add(chip);
        }
        var frame = new Border { Child = grid, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), Padding = new Thickness(1) };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        return frame;
    }

    /// <summary>Champ texte, validé avec Entrée ou en le quittant. commit renvoie un message d'erreur, ou null.</summary>
    static StackPanel Input(string value, string placeholder, Func<string, string?> commit)
    {
        var box = new TextBox { Text = value, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        var hint = Dim(placeholder);
        hint.Margin = new Thickness(12, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        hint.Opacity = 0.6;
        hint.Visibility = value == "" ? Visibility.Visible : Visibility.Collapsed;
        var inner = new Grid();
        inner.Children.Add(hint);
        inner.Children.Add(box);
        var frame = new Border
        {
            Height = 34, Width = 520, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1), Child = inner,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        var error = Dim("");
        error.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        error.Visibility = Visibility.Collapsed;
        error.Margin = new Thickness(2, 6, 0, 0);

        // Tag : le champ texte, pour lui donner le focus
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Tag = box };
        panel.Children.Add(frame);
        panel.Children.Add(error);

        void Commit()
        {
            var text = box.Text.Trim();
            if (text == "") return;
            var message = commit(text);
            error.Text = message ?? "";
            error.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            frame.SetResourceReference(Border.BorderBrushProperty, message == null ? "Border" : "Warning");
        }
        box.TextChanged += (_, _) => hint.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        box.GotKeyboardFocus += (_, _) => frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
        box.LostKeyboardFocus += (_, _) => { frame.SetResourceReference(Border.BorderBrushProperty, "Border"); Commit(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return panel;
    }

    static Button Action(string text, Action click, double right = 0)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, right, 0) };
        button.SetResourceReference(StyleProperty, "OutlineButton");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Adresse web complète (https:// ajouté si besoin), ou null si ce n'en est pas une.</summary>
    static string? NormalizeWebUrl(string text)
    {
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
        return u.Host.Contains('.') || u.Host == "localhost" ? text : null;
    }

    static void OpenInExplorer(string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"\"{folder}\"") { UseShellExecute = true });
        }
        catch { }
    }
}
