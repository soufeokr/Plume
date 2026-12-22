using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>
/// Page Extensions, copie de celle d'Opera GX : barre du haut (EXTENSIONS en grand), menu de gauche
/// (Mes extensions, Raccourcis clavier, Obtenir plus d'extensions ↗), recherche « Rechercher une extension »,
/// filtres TOUT · MISES À JOUR · ACTIVÉES · DÉSACTIVÉ, puis une carte par extension (icône, nom, version,
/// description, interrupteur). Le moteur Chromium embarqué de Plume ne fait pas tourner les extensions Chrome :
/// on y trouve les modules intégrés de Plume et les GX Mods.
/// </summary>
public sealed class ExtensionsPage : Border
{
    readonly MainWindow _main;
    readonly StackPanel _cards = new();
    readonly StackPanel _column = new() { Width = 790, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBox _search = new() { VerticalContentAlignment = VerticalAlignment.Center };
    readonly Dictionary<string, Border> _navItems = new();
    readonly Dictionary<string, TextBlock> _filters = new();
    string _filter = "all";
    string _view = "extensions";

    sealed record Card(string Icon, string Name, string Description, Func<bool> IsOn, Action<bool> Set, Action? Remove = null, string? Image = null, string Version = "");

    public ExtensionsPage(MainWindow main)
    {
        _main = main;
        GxShell.ApplyPalette(this);
        ThemeManager.Changed += () => Dispatcher.BeginInvoke(new Action(() => GxShell.ApplyPalette(this)));
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");

        var root = new Grid();
        root.Children.Add(new GxBackdrop());
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(140) });
        grid.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(grid);

        var top = GxShell.TopNav("extensions", id => GxShell.Open(_main, id));
        top.Margin = new Thickness(0, 20, 0, 0);
        grid.Children.Add(top);

        // Colonne centrale
        _column.Children.Add(SearchBox());
        _column.Children.Add(_cards);
        var scroll = new ScrollViewer { Content = _column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        GxShell.SmoothScroll(scroll);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        // Menu de gauche
        var nav = new StackPanel { Margin = new Thickness(16, 16, 16, 16) };
        nav.Children.Add(NavItem("extensions", "\uEA86", "Mes extensions", false, () => Show("extensions")));
        nav.Children.Add(NavItem("shortcuts", "\uE765", "Raccourcis clavier", false, () => Show("shortcuts")));
        var sep = new Border { Height = 1, Margin = new Thickness(10, 6, 10, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "Border");
        nav.Children.Add(sep);
        nav.Children.Add(NavItem("more", "\uE774", "Obtenir plus d'extensions", true,
            () => _ = _main.GxOpenUrlTab("https://addons.opera.com/fr/extensions/")));
        var navCard = new Border
        {
            Width = 300, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(108, 0, 0, 16), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = nav,
        };
        navCard.SetResourceReference(Border.BackgroundProperty, "GxNavCard");
        navCard.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        Grid.SetRow(navCard, 1);
        grid.Children.Add(navCard);

        SizeChanged += (_, _) => GxShell.FitColumns(ActualWidth, navCard, _column, 40);
        Child = root;
        // Abonnée seulement tant qu'elle est ouverte : chaque page Extensions fermée restait en mémoire et se reconstruisait encore
        Action rebuild = () => Dispatcher.BeginInvoke(new Action(Build));
        bool hooked = false;
        Loaded += (_, _) => { if (hooked) return; hooked = true; GxMods.Changed += rebuild; ChromeExtensions.Changed += rebuild; };
        Unloaded += (_, _) => { if (!hooked) return; hooked = false; GxMods.Changed -= rebuild; ChromeExtensions.Changed -= rebuild; };
        // Glisser un fichier .crx / .zip (ou un dossier d'extension) sur la page l'installe
        AllowDrop = true;
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _ = InstallAsync(() => ChromeExtensions.Install(files[0]));
        };
        Show("extensions");
    }

    FrameworkElement SearchBox()
    {
        var icon = Ui.Icon("I_Search", "IcoSm");
        icon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        icon.Margin = new Thickness(10, 0, 6, 0);
        icon.Width = 13; icon.Height = 13;
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        _search.FontSize = 14;
        var hint = Ui.Text("Rechercher une extension", 14, "TextDim");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text == "" ? Visibility.Visible : Visibility.Collapsed; Build(); };
        var field = new Grid();
        field.Children.Add(hint);
        field.Children.Add(_search);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(field);
        var inner = new Border { Child = row, Height = 32, CornerRadius = new CornerRadius(2) };
        inner.SetResourceReference(Border.BackgroundProperty, "BgInput");
        var outer = new Border { Child = inner, Padding = new Thickness(7), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 40) };
        outer.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        outer.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        return outer;
    }

    Border NavItem(string id, string glyph, string label, bool external, Action click)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 15, Width = 22, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var text = new TextBlock { Text = label.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        if (external)
        {
            var ext = new TextBlock { Text = "\uE8A7", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            ext.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            DockPanel.SetDock(ext, Dock.Right);
            dock.Children.Add(ext);
        }
        dock.Children.Add(text);
        var item = new Border { Child = dock, Padding = new Thickness(8, 0, 10, 0), MinHeight = 40, CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        item.MouseEnter += (_, _) => { if (_view != id) item.SetResourceReference(Border.BackgroundProperty, "GxNavSelected"); };
        item.MouseLeave += (_, _) => { if (_view != id) item.Background = Brushes.Transparent; };
        item.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); click(); };
        _navItems[id] = item;
        return item;
    }

    void Show(string view)
    {
        _view = view;
        foreach (var (key, item) in _navItems)
        {
            if (key == view) item.SetResourceReference(Border.BackgroundProperty, "GxNavSelected");
            else item.Background = Brushes.Transparent;
        }
        Build();
    }

    IEnumerable<Card> Cards()
    {
        var s = App.Settings;
        void Save() => s.Save();
        foreach (var ext in ChromeExtensions.Installed)
        {
            var e = ext;
            var desc = (e.Description != "" ? e.Description + "\n" : "") + e.Support;
            yield return new Card("I_Puzzle", e.Name, desc, () => e.Enabled, on => ChromeExtensions.SetEnabled(e, on),
                () => { if (MessageBox.Show($"Supprimer l'extension « {e.Name} » ?", "Plume", MessageBoxButton.YesNo) == MessageBoxResult.Yes) ChromeExtensions.Remove(e); },
                e.IconPath, e.Version);
        }
        yield return new Card("I_Shield", "Bloqueur de pubs", "Listes EasyList, EasyPrivacy et Liste FR, filtres d'adresse et d'apparence (comme uBlock Origin).",
            () => s.AdBlock, on => { s.AdBlock = on; Save(); _ = _main.RefreshYouTubeAdBlock(); });
        yield return new Card("I_Play", "Bloqueur de pubs YouTube", "Retire les pubs vidéo et les bannières de YouTube. Suit le bloqueur de pubs.",
            () => s.AdBlock, on => { s.AdBlock = on; Save(); _ = _main.RefreshYouTubeAdBlock(); });
        yield return new Card("I_Shield2", "Global Privacy Control", "Demande aux sites de ne pas vendre ni partager tes données, et de ne pas te suivre.",
            () => s.GlobalPrivacyControl, on => { s.GlobalPrivacyControl = on; Save(); });
        yield return new Card("I_Lock", "Liens nettoyés", "Retire les paramètres de pistage des liens (utm_…, fbclid, gclid…).",
            () => s.StripTrackingParams, on => { s.StripTrackingParams = on; Save(); });
        yield return new Card("I_Lock", "HTTPS automatique", "Ouvre les sites en HTTPS quand c'est possible, et prévient quand ça ne l'est pas.",
            () => s.HttpsOnly, on => { s.HttpsOnly = on; Save(); });
        yield return new Card("I_Moon", "Mode sombre des sites", "Demande aux sites leur thème sombre.",
            () => s.DarkSites, on => { s.DarkSites = on; Save(); _main.ApplyAllProfiles(); _main.UpdateDarkButton(); _main.ApplyNightMode(); });
        yield return new Card("I_External", "Video Popout", "Bouton « Détacher la vidéo » sur les vidéos (nouvelles pages).",
            () => s.VideoPopout, on => { s.VideoPopout = on; Save(); });
        foreach (var mod in GxMods.Installed)
        {
            var m = mod;
            yield return new Card("I_Puzzle", m.Name, (m.Description != "" ? m.Description : "GX Mod") + " · " + m.Summary,
                () => App.Settings.EnabledMods.Contains(m.Id), on => GxMods.SetEnabled(m, on),
                () => { if (MessageBox.Show($"Désinstaller le mod « {m.Name} » ?", "Plume", MessageBoxButton.YesNo) == MessageBoxResult.Yes) GxMods.Remove(m); },
                m.IconPath);
        }
    }

    void Build()
    {
        _cards.Children.Clear();
        if (_view == "shortcuts") { BuildShortcuts(); return; }

        // TOUT | MISES À JOUR · ACTIVÉES · DÉSACTIVÉ
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16), VerticalAlignment = VerticalAlignment.Center };
        _filters.Clear();
        foreach (var (key, label) in new[] { ("all", "TOUT"), ("updates", "MISES À JOUR"), ("on", "ACTIVÉES"), ("off", "DÉSACTIVÉ") })
        {
            var k = key;
            var t = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var chip = new Border { Child = t, Padding = new Thickness(9, 4, 9, 4), Cursor = Cursors.Hand, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 8, 0) };
            if (_filter == key) { chip.SetResourceReference(Border.BackgroundProperty, "Accent"); t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent"); }
            else t.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            chip.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); _filter = k; Build(); };
            filters.Children.Add(chip);
            if (key == "all")
            {
                var bar = new Border { Width = 1, Height = 16, Margin = new Thickness(8, 0, 16, 0) };
                bar.SetResourceReference(Border.BackgroundProperty, "TextDim");
                filters.Children.Add(bar);
            }
        }
        // « MODE DÉVELOPPEUR » à droite des filtres, comme Opera GX
        var dev = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var devText = new TextBlock { Text = "MODE DÉVELOPPEUR", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        devText.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        dev.Children.Add(devText);
        dev.Children.Add(Gx.Toggle(_devMode, on => { _devMode = on; Build(); }));
        var filterRow = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        filters.Margin = new Thickness(0);
        filterRow.Children.Add(filters);
        filterRow.Children.Add(dev);
        _cards.Children.Add(filterRow);
        if (_devMode) _cards.Children.Add(DevBar());
        _cards.Children.Add(InstallCard());

        var q = _search.Text.Trim();
        int shown = 0;
        foreach (var card in Cards())
        {
            if (q != "" && !card.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !card.Description.Contains(q, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (_filter == "updates") continue; // tout est à jour : les modules suivent les versions de Plume
            if (_filter == "on" && !card.IsOn()) continue;
            if (_filter == "off" && card.IsOn()) continue;
            _cards.Children.Add(Render(card));
            shown++;
        }
        if (shown == 0)
        {
            var none = Ui.Text(_filter == "updates" ? "Aucune mise à jour : les modules de Plume se mettent à jour avec Plume." : "Aucune extension.", 13.5, "TextDim");
            none.Margin = new Thickness(4, 10, 0, 0);
            _cards.Children.Add(none);
        }
        var info = Gx.Label("Plume fait tourner les extensions Chrome et Opera : scripts de page, fenêtre (bouton Extensions de la barre d'outils), " +
                            "partie d'arrière-plan, stockage, messages, onglets et filtrage du réseau (webRequest, declarativeNetRequest). " +
                            "Chaque carte indique ce qui marche.", 12.5, "TextDim", bold: false);
        info.Margin = new Thickness(4, 18, 0, 0);
        _cards.Children.Add(info);

    }

    bool _devMode;
    TextBlock? _installStatus;

    /// <summary>
    /// « Ajouter une extension » : adresse d'une page du Chrome Web Store ou d'Opera addons, ou un fichier.
    /// (Sur une page d'extension du Chrome Web Store, le bouton « Ajouter à Plume » de la barre d'adresse fait pareil.)
    /// </summary>
    FrameworkElement InstallCard()
    {
        var box = new TextBox { FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        var hint = Ui.Text("Adresse d'une extension du Chrome Web Store ou d'Opera addons", 13.5, "TextDim");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        box.TextChanged += (_, _) => hint.Visibility = box.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        var field = new Grid { Margin = new Thickness(10, 0, 10, 0) };
        field.Children.Add(hint);
        field.Children.Add(box);
        var fieldFrame = new Border { Child = field, Height = 36, CornerRadius = new CornerRadius(2) };
        fieldFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        void Go() { var url = box.Text.Trim(); if (url != "") _ = InstallAsync(() => ChromeExtensions.InstallFromStoreAsync(url).GetAwaiter().GetResult()); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(); };
        var add = Ui.TextButton("Ajouter", "AccentButton", (_, _) => Go());
        add.Height = 36; add.Padding = new Thickness(18, 0, 18, 0); add.Margin = new Thickness(10, 0, 0, 0);
        var file = Ui.TextButton("Depuis un fichier…", "OutlineButton", (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Installer une extension ou un GX Mod", Filter = "Extensions et GX Mods (*.crx, *.zip)|*.crx;*.zip|Tous les fichiers|*.*" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = InstallAsync(() => ChromeExtensions.Install(dialog.FileName));
        });
        file.Height = 36; file.Padding = new Thickness(14, 0, 14, 0); file.Margin = new Thickness(10, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(file, Dock.Right);
        DockPanel.SetDock(add, Dock.Right);
        row.Children.Add(file);
        row.Children.Add(add);
        row.Children.Add(fieldFrame);
        _installStatus = Ui.Text("Ouvre « Obtenir plus d'extensions », choisis une extension, puis « Ajouter à Plume » dans la barre d'adresse — ou colle son adresse ici. " +
                                 "Un fichier .crx ou .zip (extension ou GX Mod) peut aussi être glissé sur cette page.", 12.5, "TextDim");
        _installStatus.TextWrapping = TextWrapping.Wrap;
        _installStatus.Margin = new Thickness(0, 10, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(Ui.Text("Ajouter une extension", 16, "TextMain", weight: FontWeights.Bold));
        stack.Children.Add(new Border { Height = 12 });
        stack.Children.Add(row);
        stack.Children.Add(_installStatus);
        var card = new Border { Child = stack, Margin = new Thickness(0, 0, 0, 14), Padding = new Thickness(24, 20, 24, 20), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        return card;
    }

    /// <summary>Mode développeur : charger une extension non empaquetée (dossier contenant manifest.json).</summary>
    FrameworkElement DevBar()
    {
        var load = Ui.TextButton("Charger l'extension non empaquetée", "OutlineButton", (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier de l'extension (avec manifest.json)" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = InstallAsync(() => ChromeExtensions.Install(dialog.FolderName));
        });
        load.Height = 34; load.Padding = new Thickness(14, 0, 14, 0); load.HorizontalAlignment = HorizontalAlignment.Left; load.Margin = new Thickness(0, 0, 0, 14);
        return load;
    }

    /// <summary>Installe en arrière-plan et affiche le résultat sous le champ.</summary>
    async Task InstallAsync(Func<string> install)
    {
        if (_installStatus != null) _installStatus.Text = "Installation…";
        try
        {
            var name = await Task.Run(install);
            GxSounds.Reset();
            GxSounds.Play("LEVEL_UPGRADE");
            _main.ShowToast($"« {name} » est installée. Actualise les pages déjà ouvertes pour qu'elle s'y applique.");
        }
        catch (Exception ex)
        {
            var msg = ex is AggregateException { InnerException: { } inner } ? inner.Message : ex.Message;
            if (_installStatus != null) _installStatus.Text = "Impossible d'installer : " + msg;
            else MessageBox.Show("Impossible d'installer : " + msg, "Plume");
        }
    }

    /// <summary>Raccourcis clavier de Plume, dans une carte (rubrique « Raccourcis clavier »).</summary>
    void BuildShortcuts()
    {
        var header = GxShell.GroupHeader("Raccourcis clavier");
        header.Margin = new Thickness(0, 0, 0, 12);
        _cards.Children.Add(header);
        var list = new StackPanel { Margin = new Thickness(26, 10, 26, 10) };
        foreach (var (keys, what) in new[]
        {
            ("Ctrl+T", "Nouvel onglet"), ("Ctrl+Maj+N", "Nouvel onglet privé"), ("Ctrl+W", "Fermer l'onglet"), ("Ctrl+Maj+T", "Rouvrir l'onglet fermé"),
            ("Ctrl+Tab", "Onglet suivant (liste des onglets)"), ("Ctrl+1 … 9", "Aller à l'onglet n°"), ("Ctrl+Espace", "Rechercher dans les onglets"),
            ("Ctrl+L / F6", "Barre d'adresse"), ("Ctrl+F", "Rechercher dans la page"), ("Ctrl+D", "Ajouter aux favoris"), ("Ctrl+Maj+B", "Barre des favoris"),
            ("Ctrl+H", "Historique"), ("Ctrl+J", "Téléchargements"), ("Ctrl+Maj+O", "Favoris"), ("Ctrl+Maj+E", "Extensions"), ("Ctrl+,", "Paramètres"),
            ("Ctrl+Maj+M", "Music Player"), ("Ctrl+Maj+G", "GX Control"), ("Ctrl+Maj+K", "GX Cleaner"), ("Ctrl+Maj+S", "Capture de la page"),
            ("Ctrl+Maj+Suppr", "Effacer les données de navigation"), ("Ctrl++ / Ctrl+−", "Zoom"), ("Ctrl+0", "Zoom par défaut"),
            ("F5 / Ctrl+R", "Actualiser"), ("Alt+← / Alt+→", "Page précédente / suivante"), ("Ctrl+P", "Imprimer"), ("Ctrl+Maj+I", "Outils de développement"),
            (App.Settings.PanicKey, "Panic button"),
        })
        {
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
            var k = new Border { Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(2), Child = Ui.Text(keys, 12.5, "TextMain") };
            k.SetResourceReference(Border.BackgroundProperty, "BgInput");
            DockPanel.SetDock(k, Dock.Right);
            row.Children.Add(k);
            row.Children.Add(Ui.Text(what, 14, "TextMain"));
            list.Children.Add(row);
        }
        var card = new Border { Child = list, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        _cards.Children.Add(card);
    }

    /// <summary>Carte d'extension pleine largeur : icône, nom en gras, version, description, et à droite le bouton du site + l'interrupteur.</summary>
    static UIElement Render(Card c)
    {
        FrameworkElement icon;
        if (c.Image != null)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 96;
                bmp.UriSource = new Uri(c.Image);
                bmp.EndInit();
                icon = new Image { Source = bmp, Width = 48, Height = 48 };
            }
            catch { icon = Ui.Icon(c.Icon); }
        }
        else
        {
            var path = Ui.Icon(c.Icon);
            path.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            path.Width = 36; path.Height = 36;
            icon = new Border { Width = 48, Height = 48, Child = path };
        }
        icon.Margin = new Thickness(0, 0, 24, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;

        var name = new TextBlock { Text = c.Name, FontSize = 20, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        var version = Ui.Text("Version " + (c.Version != "" ? c.Version : Updater.Current.ToString()), 12.5, "TextDim");
        var desc = Gx.Label(c.Description, 14, "TextDim", bold: false);
        desc.Margin = new Thickness(0, 22, 0, 0);
        var text = new StackPanel();
        text.Children.Add(name);
        text.Children.Add(version);
        text.Children.Add(desc);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (c.Remove != null)
        {
            var remove = Ui.IconButton("I_Trash", "Désinstaller", (_, _) => c.Remove(), 28);
            remove.SetResourceReference(BackgroundProperty, "GxTrack");
            remove.Margin = new Thickness(0, 0, 8, 0);
            right.Children.Add(remove);
        }
        right.Children.Add(Gx.Toggle(c.IsOn(), c.Set));

        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(icon);
        dock.Children.Add(right);
        dock.Children.Add(text);
        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 14), Padding = new Thickness(24, 20, 18, 22), CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), Child = dock,
        };
        card.SetResourceReference(Border.BackgroundProperty, "GxCardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "GxOutline");
        return card;
    }
}
