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
/// Page Paramètres, ouverte dans un onglet comme sur Opera GX : menu à gauche, recherche, réglages par sections.
/// Chaque changement est enregistré et appliqué tout de suite, sans bouton « Valider ».
/// </summary>
public class SettingsWindow : Border
{
    readonly MainWindow _main;
    readonly StackPanel _nav = new() { Margin = new Thickness(10, 4, 10, 10) };
    readonly StackPanel _page = new() { Margin = new Thickness(32, 0, 32, 48), MaxWidth = 780 };
    readonly ScrollViewer _scroll;
    readonly List<(Button button, FrameworkElement section)> _sections = new();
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

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        Focusable = true;

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page };
        _scroll.ScrollChanged += (_, _) => HighlightSection();
        Child = BuildLayout();
        Build();

        Loaded += (_, _) => ThemeManager.Changed += Refresh;
        Unloaded += (_, _) => ThemeManager.Changed -= Refresh;
    }

    UIElement BuildLayout()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        grid.RowDefinitions.Add(new RowDefinition());

        // Titre
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Glyph("", 16, "Accent"));
        title.Children.Add(new TextBlock { Text = "Paramètres", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0) });
        grid.Children.Add(title);

        // Recherche dans les paramètres (comme la page Paramètres d'Opera GX)
        var searchIcon = Ui.Icon("I_Search", "IcoSm");
        searchIcon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        searchIcon.Margin = new Thickness(10, 0, 8, 0);
        var search = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Rechercher dans les paramètres" };
        search.SetResourceReference(StyleProperty, "BareTextBox");
        var hint = Ui.Text("Rechercher dans les paramètres", 13, "TextDim");
        hint.IsHitTestVisible = false;
        search.TextChanged += (_, _) => { hint.Visibility = search.Text == "" ? Visibility.Visible : Visibility.Collapsed; Filter(search.Text); };
        var searchGrid = new Grid();
        searchGrid.Children.Add(hint);
        searchGrid.Children.Add(search);
        var searchRow = new DockPanel();
        DockPanel.SetDock(searchIcon, Dock.Left);
        searchRow.Children.Add(searchIcon);
        searchRow.Children.Add(searchGrid);
        var searchFrame = new Border { Child = searchRow, Height = 32, Width = 360, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        searchFrame.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        Grid.SetColumn(searchFrame, 1);
        grid.Children.Add(searchFrame);

        // Menu
        var navHost = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        navHost.SetResourceReference(Border.BorderBrushProperty, "Border");
        Grid.SetRow(navHost, 1);
        grid.Children.Add(navHost);

        // Réglages
        Grid.SetRow(_scroll, 1);
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_scroll);

        return grid;
    }

    /// <summary>Reconstruit la page (après un changement fait ailleurs, ou de thème), sans perdre la position.</summary>
    public void Refresh()
    {
        var offset = _scroll.VerticalOffset;
        Build();
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(offset);
    }

    /// <summary>Recherche : seules les sections qui contiennent le texte restent affichées.</summary>
    void Filter(string text)
    {
        text = text.Trim();
        foreach (var (button, section) in _sections)
        {
            bool show = text == "" || TextOf(section).Contains(text, StringComparison.CurrentCultureIgnoreCase);
            section.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            button.Visibility = section.Visibility;
        }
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

    void Build()
    {
        _page.Children.Clear();
        _nav.Children.Clear();
        _sections.Clear();
        var s = App.Settings;

        // ───────── Démarrage ─────────
        var homeInput = Input(s.HomeUrl, "https://exemple.com", text =>
        {
            var url = NormalizeWebUrl(text);
            if (url == null) return "Adresse invalide : elle doit commencer par https:// ou http://";
            s.HomeUrl = url;
            s.Save();
            return null;
        });
        homeInput.Visibility = s.HomeUrl == "" ? Visibility.Collapsed : Visibility.Visible;

        Section("", "Démarrage",
            Card(
                Row("Au démarrage", null, Chips(new[] { ("restore", "Rouvrir les onglets de la dernière fois"), ("home", "Ouvrir la page d'accueil") },
                    s.RestoreSession ? "restore" : "home", key => { s.RestoreSession = key == "restore"; s.Save(); }), stacked: true),
                Row("Page d'accueil et nouvel onglet", "Le bouton Accueil et Ctrl+T ouvrent cette page.",
                    Stack(Chips(new[] { ("plume", "Page de Plume"), ("custom", "Une adresse de mon choix") },
                        s.HomeUrl == "" ? "plume" : "custom", key =>
                        {
                            homeInput.Visibility = key == "custom" ? Visibility.Visible : Visibility.Collapsed;
                            if (key == "plume") { s.HomeUrl = ""; s.Save(); }
                            else ((TextBox)homeInput.Tag).Focus();
                        }), homeInput), stacked: true)));

        // ───────── Recherche ─────────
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

        Section("", "Recherche",
            Card(Row("Moteur de recherche", "Utilisé par la barre d'adresse et la page de nouvel onglet.",
                Stack(Chips(SearchEngines.Select(e => (e.Url, e.Name)).Append(("custom", "Autre…")).ToArray(),
                    known ? s.SearchUrl : "custom", key =>
                    {
                        searchInput.Visibility = key == "custom" ? Visibility.Visible : Visibility.Collapsed;
                        if (key == "custom") { ((TextBox)searchInput.Tag).Focus(); return; }
                        s.SearchUrl = key;
                        s.Save();
                        _main.RefreshStartPages();
                    }), searchInput), stacked: true)));

        // ───────── Apparence ─────────
        var themes = new WrapPanel { Margin = new Thickness(-3, 0, 0, 0) };
        _main.FillThemeCards(themes);

        Section("", "Apparence",
            Card(
                Row("Thème", "Couleurs de Plume, de son logo et de la page de nouvel onglet.", themes, stacked: true),
                Row("Position des onglets", "En haut comme Opera GX (la barre de gauche garde les outils), ou à gauche comme Brave. Après redémarrage de Plume.",
                    Chips(new[] { ("top", "En haut"), ("left", "À gauche") },
                        s.TabsOnTop ? "top" : "left", key => { s.TabsOnTop = key == "top"; s.Save(); }), stacked: true),
                Row("Liste des onglets à gauche", "Quand les onglets sont à gauche : réduite aux icônes, elle se déploie quand la souris s'en approche.",
                    Chips(new[] { ("hover", "Se déploie au survol"), ("pinned", "Toujours ouverte") },
                        s.TabsPinned ? "pinned" : "hover", key => { s.TabsPinned = key == "pinned"; s.Save(); _main.ApplyTabLayout(); }), stacked: true),
                Row("Barre des favoris", "Sous la barre d'adresse (Ctrl+Maj+B). Ajoute un favori avec l'étoile (Ctrl+D).",
                    Switch(s.ShowFavoritesBar, on => { s.ShowFavoritesBar = on; s.Save(); _main.ApplyFavoritesBar(); })),
                Row("Thème sombre des sites", "Demande aux sites leur version sombre, quand ils en ont une.",
                    Switch(s.DarkSites, on => { s.DarkSites = on; s.Save(); _main.ApplyAllProfiles(); _main.UpdateDarkButton(); })),
                Row("Assombrir tous les sites", "Même ceux qui n'ont pas de version sombre. S'applique au prochain démarrage de Plume.",
                    Switch(s.ForceDarkAllSites, on => { s.ForceDarkAllSites = on; s.Save(); _main.ForceDarkItem.IsChecked = on; }))));

        // ───────── Confidentialité et sécurité ─────────
        var privacy = new List<UIElement?>
        {
            Row("HTTPS automatique", "Ouvre les sites en HTTPS. S'ils ne le permettent pas, Plume affiche un avertissement avant de passer en HTTP.",
                Switch(s.HttpsOnly, on => { s.HttpsOnly = on; s.Save(); })),
            Row("Bloqueur de pubs et de pisteurs", $"{AdBlocker.Count:N0} filtres (EasyList, EasyPrivacy, Liste FR), mis à jour chaque semaine. Bloque les pubs, les pisteurs, les pop-ups publicitaires, masque les emplacements vides, et bloque les pubs YouTube.",
                Switch(s.AdBlock, async on =>
                {
                    s.AdBlock = on;
                    s.Save();
                    _main.ApplyAllProfiles();
                    _main.UpdateToolbar();
                    await _main.RefreshYouTubeAdBlock();
                })),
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
        var clear = new WrapPanel();
        clear.Children.Add(Action("La dernière heure", async () => await _main.ClearBrowsingData(TimeSpan.FromHours(1), "de la dernière heure"), right: 6));
        clear.Children.Add(Action("Les dernières 24 heures", async () => await _main.ClearBrowsingData(TimeSpan.FromDays(1), "des dernières 24 heures"), right: 6));
        clear.Children.Add(Action("Tout", async () => await _main.ClearBrowsingData(null, "")));
        privacy.Add(Row("Effacer les données de navigation", "Historique, cookies et cache (Ctrl+Maj+Suppr). Les favoris et les extensions sont conservés.", clear, stacked: true));
        privacy.Add(Row("Tout effacer à la fermeture de Plume", "Historique, cookies et cache. Les onglets ouverts ne sont pas gardés non plus.",
            Switch(s.ClearDataOnExit, on => { s.ClearDataOnExit = on; s.Save(); })));

        Section("", "Confidentialité et sécurité", Card(privacy.ToArray()));

        // ───────── Performances ─────────
        Section("", "Performances",
            Card(Row("Mettre en veille les onglets inactifs", "Un onglet caché depuis ce temps libère la mémoire et le processeur. Il reprend dès que tu l'ouvres.",
                Chips(new[] { ("0", "Jamais"), ("1", "1 min"), ("5", "5 min"), ("15", "15 min"), ("30", "30 min"), ("60", "1 heure") },
                    s.SuspendTabsAfterMinutes.ToString(), key => { s.SuspendTabsAfterMinutes = int.Parse(key); s.Save(); }), stacked: true),
                Row("Décharger les onglets inactifs", "Un onglet caché depuis ce temps est fermé en mémoire : toute sa mémoire est rendue. Il garde son titre et se recharge quand tu l'ouvres (sauf les onglets privés et ceux qui jouent du son).",
                Chips(new[] { ("0", "Jamais"), ("5", "5 min"), ("15", "15 min"), ("30", "30 min"), ("60", "1 heure"), ("240", "4 heures") },
                    s.UnloadTabsAfterMinutes.ToString(), key => { s.UnloadTabsAfterMinutes = int.Parse(key); s.Save(); }), stacked: true)));

        // ───────── Music Player et barre latérale ─────────
        var services = GxPlayerPanel.Services.Select(x => (x.Key, x.Name)).ToArray();
        var messengers = new WrapPanel();
        foreach (var panel in MainWindow.SitePanels)
        {
            var key = panel.Key;
            var box = new CheckBox { IsChecked = s.SidebarPanels.Contains(key), Margin = new Thickness(0, 4, 18, 4),
                Content = new TextBlock { Text = panel.Name, Margin = new Thickness(0, 0, 0, 0) } };
            box.SetResourceReference(StyleProperty, "GxToggle");
            box.Click += (_, _) =>
            {
                s.SidebarPanels.Remove(key);
                if (box.IsChecked == true) s.SidebarPanels.Add(key);
                s.Save();
                _main.RenderSidebarPanels();
            };
            messengers.Children.Add(box);
        }
        Section("", "Barre latérale",
            Card(
                Row("Service du Music Player", "Icône ♪ de la barre latérale (Ctrl+Maj+M). Survole-la pour les commandes rapides. Les touches multimédia du clavier le pilotent aussi.",
                    Chips(services, s.PlayerService, key => _main.SwitchMusicService(key)), stacked: true),
                Row("Pause automatique", "Le Music Player se met en pause quand une vidéo ou un son joue dans un onglet, puis reprend.",
                    Switch(s.PlayerAutoPause, on => { s.PlayerAutoPause = on; s.Save(); })),
                Row("Messageries", "Chacune s'ouvre au-dessus de la page, reste connectée et affiche les messages non lus. Rien n'est partagé avec Plume.",
                    messengers, stacked: true)));

        // ───────── Mises à jour ─────────
        var updateStatus = Dim(Updater.CannotUpdateReason() ?? $"Version installée : {Updater.Current}. Plume récupère lui-même la dernière version publiée, sans ouvrir GitHub.");
        Button? updateButton = null;
        UpdateInfo? pending = null;
        bool updateBusy = false;
        updateButton = Action("Rechercher une mise à jour", async () =>
        {
            if (updateBusy) return;
            if (Updater.CannotUpdateReason() is { } reason) { updateStatus.Text = reason; return; }
            updateBusy = true;
            updateButton!.IsEnabled = false;
            try
            {
                if (pending == null)
                {
                    updateStatus.Text = "Recherche…";
                    var latest = await Updater.LatestAsync(CancellationToken.None);
                    if (latest == null) updateStatus.Text = "Aucune version publiée pour l'instant.";
                    else if (latest.Version <= Updater.Current) updateStatus.Text = $"Plume est à jour (version {Updater.Current}).";
                    else
                    {
                        pending = latest;
                        updateStatus.Text = $"La version {latest.Version} est disponible (tu as la {Updater.Current}).";
                        updateButton.Content = $"Installer la {latest.Version}";
                    }
                }
                else
                {
                    var progress = new Progress<double>(p => updateStatus.Text = $"Téléchargement… {p:P0}");
                    updateStatus.Text = "Téléchargement…";
                    var staging = await Task.Run(() => Updater.DownloadAsync(pending, progress, CancellationToken.None));
                    updateStatus.Text = "Installation…";
                    await Task.Run(() => Updater.Install(staging));
                    updateStatus.Text = "Mise à jour installée : Plume redémarre…";
                    Updater.Restart();
                    _main.Close(); // enregistre les onglets, puis ferme
                    return;
                }
            }
            catch (Exception ex) { updateStatus.Text = ex is UnauthorizedAccessException
                ? "Plume ne peut pas écrire dans son dossier (protégé par Windows). Déplace Plume dans un dossier à toi, par exemple Documents, puis réessaie."
                : ex.Message; }
            finally { updateBusy = false; updateButton!.IsEnabled = true; }
        });
        var tokenInput = Input("", Updater.HasToken ? "Jeton enregistré. Colle-en un autre pour le remplacer" : "github_pat_…", text =>
        {
            Updater.SetToken(text);
            return null;
        });
        Section("", "Mises à jour",
            Card(
                Row("Mettre à jour Plume", null, Stack(updateStatus, updateButton!), stacked: true),
                Row("Jeton GitHub (facultatif)",
                    "Inutile tant que le dépôt de Plume est public. S'il devient privé : sur GitHub, Settings → Developer settings → Fine-grained tokens, limité au dépôt Plume, droit « Contents : Read-only ». Enregistré chiffré par Windows, envoyé uniquement à api.github.com.",
                    tokenInput, stacked: true)));

        // ───────── À propos ─────────
        var version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        Section("", "À propos",
            Card(
                Row("Version de Plume", null, Dim(version.Split('+')[0])),
                Row("Moteur", "Chromium embarqué (CEF), comme Opera GX. Tous ses processus s'appellent Plume dans le Gestionnaire des tâches.",
                    Dim("Chromium " + CefSharp.Cef.ChromiumVersion)),
                Row("Réglages avancés", "Fichier settings.json : liste de blocage, domaines bloqués en plus, couleur d'accent… Redémarre Plume après l'avoir modifié.",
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
                Row("Dossier des données", "Favoris, session, réglages et données des sites.",
                    Action("Ouvrir", () => OpenInExplorer(Settings.Folder)))));

        HighlightSection();
    }

    // ───────── Éléments de la page ─────────

    void Section(string glyph, string title, params UIElement[] content)
    {
        var section = new StackPanel();
        section.Children.Add(new TextBlock
        {
            Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 26, 0, 12),
        });
        foreach (var c in content) section.Children.Add(c);
        _page.Children.Add(section);

        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(Glyph(glyph, 14, "TextDim"));
        label.Children.Add(new TextBlock { Text = title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1) };
        button.SetResourceReference(StyleProperty, "TextButton");
        button.Click += (_, _) =>
        {
            var y = section.TransformToAncestor(_page).Transform(new Point(0, 0)).Y;
            _scroll.ScrollToVerticalOffset(y);
        };
        _nav.Children.Add(button);
        _sections.Add((button, section));
    }

    /// <summary>Met en avant, dans le menu, la section affichée.</summary>
    void HighlightSection()
    {
        if (_sections.Count == 0) return;
        var current = _sections[0];
        if (_scroll.ScrollableHeight > 0 && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1) current = _sections[^1];
        else
        {
            foreach (var entry in _sections)
            {
                if (!entry.section.IsLoaded) break;
                var y = entry.section.TransformToAncestor(_page).Transform(new Point(0, 0)).Y;
                if (y <= _scroll.VerticalOffset + 40) current = entry;
            }
        }
        foreach (var (button, _) in _sections)
        {
            if (button == current.button) button.SetResourceReference(BackgroundProperty, "AccentSoft");
            else button.Background = Brushes.Transparent;
        }
    }

    static Border Card(params UIElement?[] rows)
    {
        var stack = new StackPanel();
        bool first = true;
        foreach (var row in rows.Where(r => r != null))
        {
            if (!first)
            {
                var line = new Border { Height = 1, Margin = new Thickness(18, 0, 18, 0) };
                line.SetResourceReference(Border.BackgroundProperty, "Border");
                stack.Children.Add(line);
            }
            stack.Children.Add(row!);
            first = false;
        }
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = stack, Margin = new Thickness(0, 0, 0, 4) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }

    /// <summary>Une ligne : titre, explication, et le réglage à droite (ou dessous si stacked).</summary>
    static FrameworkElement Row(string title, string? description, UIElement control, bool stacked = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (description != null)
        {
            var d = Dim(description);
            d.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(d);
        }

        if (stacked)
        {
            var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 12) };
            panel.Children.Add(text);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(control);
            return panel;
        }

        var grid = new Grid { Margin = new Thickness(18, 14, 18, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (control is FrameworkElement c) { c.Margin = new Thickness(24, 0, 0, 0); c.VerticalAlignment = VerticalAlignment.Center; }
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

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
        box.SetResourceReference(StyleProperty, "Switch");
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    WrapPanel Chips((string key, string label)[] options, string current, Action<string> picked)
    {
        var group = "chips" + _chipGroup++;
        var panel = new WrapPanel();
        foreach (var (key, label) in options)
        {
            var chip = new RadioButton { Content = label, GroupName = group, IsChecked = key == current };
            chip.SetResourceReference(StyleProperty, "Chip");
            chip.Checked += (_, _) => picked(key);
            panel.Children.Add(chip);
        }
        return panel;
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
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = inner,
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
