using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WPath = System.Windows.Shapes.Path;

namespace Plume;

/// <summary>
/// Barre latérale d'Opera GX, suite : Historique (avec Fake My History), Favoris, Extensions et Shaders,
/// plus l'écran de démarrage animé.
/// </summary>
public partial class MainWindow
{
    readonly List<(Button Button, TextBlock Label, TextBlock Shortcut, WPath Icon, string Key)> _extraTools = new();
    bool _fakeHistoryPending;

    void AddSidebarTools()
    {
        int at = TabPanel.Children.IndexOf(ControlButton) + 1;
        foreach (var (key, iconKey, label, shortcut, action) in new (string, string, string, string, Action)[]
                 {
                     ("history", "I_History", "Historique", "Ctrl H", () => ToggleFlyout("history")),
                     ("bookmarks", "I_Star", "Favoris", "Ctrl Maj O", () => ToggleFlyout("bookmarks")),
                     ("extensions", "I_Puzzle", "Extensions", "Ctrl Maj E", () => OpenExtensionsPage()),
                     ("shaders", "I_Bolt", "Shaders", "", () => OpenShaderMenu()),
                 })
        {
            var icon = Ui.Icon(iconKey, "IcoSm");
            icon.SetResourceReference(TextElement.ForegroundProperty, key == "shaders" && App.Settings.Shader != "" ? "TextMain" : "IconAccent");
            var text = new TextBlock { Text = label, Margin = new Thickness(10, 0, 0, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            var keys = new TextBlock { Text = shortcut, FontSize = 12, Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            keys.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            DockPanel.SetDock(keys, Dock.Right);
            var dock = new DockPanel();
            dock.Children.Add(icon);
            dock.Children.Add(keys);
            dock.Children.Add(text);
            var button = new Button
            {
                Content = dock, Height = 36, ToolTip = label + (shortcut != "" ? $" ({shortcut.Replace(' ', '+')})" : ""),
                HorizontalAlignment = MusicButton.HorizontalAlignment, HorizontalContentAlignment = MusicButton.HorizontalContentAlignment,
                Margin = MusicButton.Margin,
            };
            button.SetResourceReference(StyleProperty, "TextButton");
            button.Click += (_, _) => action();
            text.Visibility = keys.Visibility = MusicLabel.Visibility;
            DockPanel.SetDock(button, Dock.Top);
            TabPanel.Children.Insert(at++, button);
            _extraTools.Add((button, text, keys, icon, key));
        }
        ApplyShadersVisibility();
    }

    /// <summary>« Shaders » de la Configuration facile : l'icône Shaders n'est dans la barre que s'ils sont activés.</summary>
    internal void ApplyShadersVisibility()
    {
        var tool = _extraTools.FirstOrDefault(t => t.Key == "shaders");
        if (tool.Button != null) tool.Button.Visibility = App.Settings.ShadersEnabled ? Visibility.Visible : Visibility.Collapsed;
        ArrangeGxSidebar();
    }

    /// <summary>Repli / déploiement de la barre : mêmes règles que le bouton Music Player.</summary>
    void LayoutExtraTools()
    {
        foreach (var (button, label, shortcut, _, _) in _extraTools)
        {
            button.HorizontalAlignment = MusicButton.HorizontalAlignment;
            button.HorizontalContentAlignment = MusicButton.HorizontalContentAlignment;
            button.Margin = MusicButton.Margin;
            label.Visibility = shortcut.Visibility = MusicLabel.Visibility;
            if (shortcut.Text == "") shortcut.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Allume l'icône de l'outil dont la fenêtre est ouverte.</summary>
    bool LightExtraTool(string key, bool visible)
    {
        foreach (var tool in _extraTools)
            if (tool.Key == key)
            {
                MarkActive(tool.Icon, visible);
                return true;
            }
        return false;
    }

    void OpenShaderMenu()
    {
        var menu = new ContextMenu();
        foreach (var (id, name, _) in GxPage.Shaders)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = App.Settings.Shader == id };
            item.Click += (_, _) =>
            {
                App.Settings.Shader = id;
                App.Settings.Save();
                GxApplyPageStyles();
                LightExtraTool("shaders", id != "");
            };
            menu.Items.Add(item);
        }
        var tool = _extraTools.FirstOrDefault(t => t.Key == "shaders");
        menu.PlacementTarget = tool.Button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        menu.IsOpen = true;
    }

    // ───────── Historique et Fake My History ─────────

    void OnPageReadyHistory(BrowserTab tab)
    {
        // Page d'erreur : pas dans l'historique, comme Chrome (son adresse peut contenir un code de connexion)
        if (!tab.IsPrivate && !tab.IsInternalPage && !tab.IsLoadFailed) HistoryStore.Add(tab.RawUrl, "");
    }

    UIElement HistoryView() => new HistoryPanel(
        url => { if (_active != null && _active.Url == "") _active.Navigate(url); else _ = NewTab(url); },
        async () =>
        {
            HistoryStore.Fake();
            // L'historique du moteur web disparaît aussi : il ne reste que le faux
            _closedUrls.Clear();
            await Task.CompletedTask;
            GxSounds.Play("LEVEL_UPGRADE");
        });

    UIElement BookmarksView() => new BookmarksPanel(() => _favs, fav => OpenFavorite(fav), fav => { RemoveFavorite(fav); },
        () => _ = ToggleFavorite());

    /// <summary>Fake My History automatique : Plume n'a pas servi depuis 14 jours.</summary>
    void CheckFakeHistory()
    {
        if (App.Settings.FakeHistoryAuto && (DateTime.Now - App.Settings.LastUsed).TotalDays >= 14)
        {
            HistoryStore.Fake();
            _fakeHistoryPending = true;
        }
        App.Settings.LastUsed = DateTime.Now;
        App.Settings.Save();
    }

    async Task FinishFakeHistoryAsync()
    {
        if (!_fakeHistoryPending) return;
        _fakeHistoryPending = false;
        await Task.CompletedTask;
    }

    // ───────── Écran de démarrage ─────────

    /// <summary>Logo animé aux couleurs du thème, comme l'écran de démarrage d'Opera GX (désactivable dans Easy Setup).</summary>
    void ShowSplash()
    {
        if (!App.Settings.SplashScreen || WindowState == WindowState.Minimized) return;
        try
        {
            var logo = Logo.Create(ThemeManager.Current, ThemeManager.Accent, 96, withBackground: false);
            var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = ThemeManager.Accent, BlurRadius = 40, ShadowDepth = 0, Opacity = 0.9 };
            logo.Effect = glow;
            var scale = new ScaleTransform(0.6, 0.6);
            logo.RenderTransformOrigin = new Point(0.5, 0.5);
            logo.RenderTransform = scale;
            var name = Ui.Text("PLUME", 22, "TextMain", head: true, weight: FontWeights.Bold);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 18, 0, 0);
            name.Opacity = 0;
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(logo);
            stack.Children.Add(name);
            var root = new Grid();
            root.SetResourceReference(Panel.BackgroundProperty, "BgDeep");
            root.Children.Add(stack);

            var splash = new Window
            {
                Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                Left = Left, Top = Top, Width = ActualWidth > 0 ? ActualWidth : Width, Height = ActualHeight > 0 ? ActualHeight : Height,
                Content = root, ShowActivated = false, AllowsTransparency = true, Background = Brushes.Transparent,
            };
            if (WindowState == WindowState.Maximized)
            {
                var area = SystemParameters.WorkArea;
                splash.Left = area.Left; splash.Top = area.Top; splash.Width = area.Width; splash.Height = area.Height;
            }
            splash.Show();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(650)) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(650)) { EasingFunction = ease });
            glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                new DoubleAnimation(10, 60, TimeSpan.FromMilliseconds(700)) { AutoReverse = true });
            name.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(400)) { BeginTime = TimeSpan.FromMilliseconds(300) });
            GxSounds.Play("LEVEL_UPGRADE");

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350)) { BeginTime = TimeSpan.FromMilliseconds(1150) };
            fade.Completed += (_, _) => splash.Close();
            splash.BeginAnimation(OpacityProperty, fade);
        }
        catch { }
    }
}

/// <summary>Panneau Historique (Ctrl+H) avec Fake My History (« Redeem my soul »).</summary>
public class HistoryPanel : DockPanel
{
    readonly Action<string> _open;
    readonly StackPanel _list = new() { Margin = new Thickness(10, 4, 10, 16) };
    readonly TextBox _search = new() { Height = 30 };
    static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public HistoryPanel(Action<string> open, Func<Task> fake)
    {
        _open = open;
        var top = new StackPanel { Margin = new Thickness(12, 10, 12, 6) };
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0, 8, 0), Child = _search };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        _search.ToolTip = "Rechercher dans l'historique";
        _search.TextChanged += (_, _) => Render();
        top.Children.Add(frame);

        var redeem = Ui.TextButton("Redeem my soul (faux historique)", "AccentButton", async (_, _) =>
        {
            if (MessageBox.Show("Remplacer tout l'historique par un faux historique sage des 14 derniers jours ?\n\n" +
                                "Le vrai historique est effacé pour de bon.", "Fake My History", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            await fake();
        });
        redeem.Height = 32;
        redeem.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(redeem);

        var auto = Ui.Switch("Automatique après 14 jours sans Plume", App.Settings.FakeHistoryAuto, on => { App.Settings.FakeHistoryAuto = on; App.Settings.Save(); });
        auto.ToolTip = "Si Plume n'est pas ouvert pendant 14 jours, l'historique est remplacé par un faux historique sage.";
        top.Children.Add(auto);
        var keep = Ui.Switch("Enregistrer l'historique", App.Settings.KeepHistory, on => { App.Settings.KeepHistory = on; App.Settings.Save(); });
        top.Children.Add(keep);
        var clear = Ui.TextButton("Tout effacer", "OutlineButton", (_, _) =>
        {
            if (MessageBox.Show("Effacer tout l'historique de Plume ?", "Plume", MessageBoxButton.OKCancel) == MessageBoxResult.OK) HistoryStore.Clear();
        });
        clear.Height = 30;
        top.Children.Add(clear);
        SetDock(top, Dock.Top);
        Children.Add(top);

        Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        HistoryStore.Changed += () => Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Render(); }));
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(); };
        Render();
    }

    void Render()
    {
        _list.Children.Clear();
        var q = _search.Text.Trim();
        var items = HistoryStore.Items.AsEnumerable().Reverse()
            .Where(e => q == "" || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Url.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(400).ToList();
        if (items.Count == 0)
        {
            _list.Children.Add(Gx.Label(q == "" ? "L'historique est vide." : "Aucun résultat.", 12.5, "TextDim", bold: false));
            return;
        }
        DateTime? day = null;
        foreach (var e in items)
        {
            if (day != e.Time.Date)
            {
                day = e.Time.Date;
                var label = day == DateTime.Today ? "Aujourd'hui" : day == DateTime.Today.AddDays(-1) ? "Hier" : day.Value.ToString("dddd d MMMM", Fr);
                var head = Ui.Text(label.ToUpperInvariant(), 11.5, "TextDim", head: true, weight: FontWeights.SemiBold);
                head.Margin = new Thickness(4, 12, 0, 4);
                _list.Children.Add(head);
            }
            _list.Children.Add(Row(e));
        }
    }

    UIElement Row(HistoryEntry e)
    {
        var host = Uri.TryCreate(e.Url, UriKind.Absolute, out var u) ? u.Host : e.Url;
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Ui.Text(e.Time.ToString("HH:mm", Fr), 11.5, "TextDim"));
        var text = new StackPanel();
        text.Children.Add(Ui.Text(e.Title != "" ? e.Title : host, 12.5));
        text.Children.Add(Ui.Text(host, 11, "TextDim"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var del = Ui.IconButton("I_Close", "Retirer de l'historique", (_, _) => HistoryStore.Remove(e), 24);
        Grid.SetColumn(del, 2);
        grid.Children.Add(del);
        var row = new Border { Child = grid, Padding = new Thickness(6, 4, 4, 4), CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = e.Url, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "GxListHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, ev) => { if (ev.OriginalSource is not FrameworkElement { TemplatedParent: Button }) _open(e.Url); };
        return row;
    }
}

/// <summary>Panneau Favoris de la barre latérale.</summary>
public class BookmarksPanel : DockPanel
{
    readonly Func<List<Favorite>> _favs;
    readonly Action<Favorite> _open, _remove;
    readonly StackPanel _list = new() { Margin = new Thickness(10, 4, 10, 16) };
    readonly TextBox _search = new() { Height = 30 };

    public BookmarksPanel(Func<List<Favorite>> favs, Action<Favorite> open, Action<Favorite> remove, Action addCurrent)
    {
        _favs = favs;
        _open = open;
        _remove = remove;
        var top = new StackPanel { Margin = new Thickness(12, 10, 12, 6) };
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        _search.ToolTip = "Rechercher dans les favoris";
        _search.TextChanged += (_, _) => Render();
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0, 8, 0), Child = _search };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        top.Children.Add(frame);
        var add = Ui.TextButton("Ajouter la page affichée (Ctrl+D)", "OutlineButton", (_, _) => { addCurrent(); Dispatcher.BeginInvoke(new Action(Render)); });
        add.Height = 30;
        add.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(add);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(); };
        Render();
    }

    void Render()
    {
        _list.Children.Clear();
        var q = _search.Text.Trim();
        var items = _favs().Where(f => q == "" || f.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || f.Url.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (items.Count == 0) { _list.Children.Add(Gx.Label(q == "" ? "Aucun favori pour l'instant." : "Aucun résultat.", 12.5, "TextDim", bold: false)); return; }
        foreach (var f in items)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FrameworkElement icon = Ui.Icon("I_Star", "IcoSm");
            if (f.IconPath != "" && System.IO.File.Exists(f.IconPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(f.IconPath);
                    bmp.EndInit();
                    icon = new Image { Source = bmp, Width = 16, Height = 16 };
                }
                catch { }
            }
            icon.Margin = new Thickness(0, 0, 10, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var text = new StackPanel();
            text.Children.Add(Ui.Text(f.Title != "" ? f.Title : f.Url, 12.5));
            text.Children.Add(Ui.Text(Uri.TryCreate(f.Url, UriKind.Absolute, out var u) ? u.Host : f.Url, 11, "TextDim"));
            Grid.SetColumn(text, 1);
            var fav = f;
            var del = Ui.IconButton("I_Trash", "Supprimer", (_, _) => { _remove(fav); Render(); }, 24);
            Grid.SetColumn(del, 2);
            grid.Children.Add(icon);
            grid.Children.Add(text);
            grid.Children.Add(del);
            var row = new Border { Child = grid, Padding = new Thickness(6, 5, 4, 5), CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, ToolTip = f.Url, Background = Brushes.Transparent };
            row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "GxListHover");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, ev) => { if (ev.OriginalSource is not FrameworkElement { TemplatedParent: Button }) _open(fav); };
            _list.Children.Add(row);
        }
    }
}
