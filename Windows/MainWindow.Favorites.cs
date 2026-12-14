using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>Barre des favoris, sous la barre d'adresse : les logos des sites, sans leur nom.</summary>
public partial class MainWindow
{
    // Favoris qui ne tiennent pas dans la barre : dans le menu « » »
    readonly List<Favorite> _favOverflow = new();

    async void Star_Click(object sender, RoutedEventArgs e) => await ToggleFavorite();

    async Task ToggleFavorite()
    {
        var tab = _active;
        if (tab == null || tab.Url == "") return;

        var existing = _favs.FirstOrDefault(f => f.Url == tab.Url);
        if (existing != null)
        {
            RemoveFavorite(existing);
            ShowToast("Retiré des favoris", 2000);
            return;
        }

        var fav = new Favorite { Title = tab.Title, Url = tab.Url };
        var iconPath = Storage.IconPathFor(tab.Url);
        if (await tab.SaveFaviconAsync(iconPath)) fav.IconPath = iconPath;

        _favs.Add(fav);
        Storage.SaveFavorites(_favs);
        RenderFavorites();
        UpdateToolbar();
        ShowToast("Ajouté aux favoris", 2000);
    }

    void RemoveFavorite(Favorite fav)
    {
        _favs.Remove(fav);
        try { if (fav.IconPath != "" && File.Exists(fav.IconPath)) File.Delete(fav.IconPath); } catch { }
        Storage.SaveFavorites(_favs);
        RenderFavorites();
        UpdateToolbar();
    }

    void MoveFavorite(Favorite fav, int delta)
    {
        int i = _favs.IndexOf(fav), j = i + delta;
        if (i < 0 || j < 0 || j >= _favs.Count) return;
        (_favs[i], _favs[j]) = (_favs[j], _favs[i]);
        Storage.SaveFavorites(_favs);
        RenderFavorites();
    }

    void RenameFavorite(Favorite fav)
    {
        var name = AskText("Renommer le favori", "Nom affiché au survol du favori :", fav.Title);
        if (name == null) return;
        fav.Title = name.Trim();
        Storage.SaveFavorites(_favs);
        RenderFavorites();
    }

    void RenderFavorites()
    {
        FavPanel.Children.Clear();
        foreach (var fav in _favs)
        {
            // Comme la barre de favoris d'Opera GX : pavé de 30 px avec l'icône et le nom (coupé à ~165 px)
            var name = FavoriteName(fav);
            var label = new TextBlock
            {
                Text = name != "" ? name : fav.Url, FontSize = 13.5, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            label.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 9, 0) };
            content.Children.Add(FavoriteIcon(fav, 16));
            content.Children.Add(label);
            var button = new Button
            {
                Width = double.NaN, Height = 30, Margin = new Thickness(0, 0, 5, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = name != "" ? $"{name}\n{fav.Url}" : fav.Url, Content = content, Tag = fav,
            };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.SetResourceReference(BackgroundProperty, "TabPad");
            button.Click += (_, _) => OpenFavorite(fav);
            button.MouseUp += async (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle) await NewTab(fav.Url, activate: false);
            };
            button.ContextMenu = FavoriteMenu(fav);
            FavPanel.Children.Add(button);
        }
        ApplyFavoritesBar();
    }

    void OpenFavorite(Favorite fav)
    {
        if (_active != null) _active.Navigate(fav.Url);
        else _ = NewTab(fav.Url);
    }

    ContextMenu FavoriteMenu(Favorite fav)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem("Ouvrir dans un nouvel onglet", async () => await NewTab(fav.Url)));
        menu.Items.Add(MakeItem("Ouvrir dans un onglet privé", async () => await NewTab(fav.Url, isPrivate: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Renommer…", () => RenameFavorite(fav)));
        menu.Items.Add(MakeItem("Déplacer vers la gauche", () => MoveFavorite(fav, -1)));
        menu.Items.Add(MakeItem("Déplacer vers la droite", () => MoveFavorite(fav, +1)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Supprimer", () => RemoveFavorite(fav)));
        return menu;
    }

    static string FavoriteName(Favorite fav)
    {
        if (!string.IsNullOrWhiteSpace(fav.Title)) return fav.Title.Trim();
        return HostOf(fav.Url)?.Replace("www.", "") ?? "";
    }

    /// <summary>Affiche ou masque la barre, et range dans « » » les favoris qui ne tiennent pas.</summary>
    internal void ApplyFavoritesBar()
    {
        bool show = App.Settings.ShowFavoritesBar && _favs.Count > 0 && !_fullscreen;
        FavBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) Dispatcher.BeginInvoke(LayoutFavorites, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void FavBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) LayoutFavorites();
    }

    void LayoutFavorites()
    {
        _favOverflow.Clear();
        double available = FavBar.ActualWidth - FavBar.Padding.Left - FavBar.Padding.Right;
        if (available <= 0) return;

        var buttons = FavPanel.Children.OfType<Button>().ToList();
        foreach (var b in buttons)
        {
            b.Visibility = Visibility.Visible;
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        double total = buttons.Sum(b => b.DesiredSize.Width);
        if (total > available)
        {
            available -= FavOverflowButton.Width + 4;
            double used = 0;
            foreach (var b in buttons)
            {
                used += b.DesiredSize.Width;
                if (used <= available) continue;
                b.Visibility = Visibility.Collapsed;
                _favOverflow.Add((Favorite)b.Tag);
            }
        }
        FavOverflowButton.Visibility = _favOverflow.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void FavOverflow_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FavOverflowButton, Placement = PlacementMode.Bottom };
        foreach (var fav in _favOverflow)
        {
            var item = new MenuItem { Header = FavoriteName(fav), Icon = FavoriteIcon(fav, 16), ToolTip = fav.Url };
            item.Click += (_, _) => OpenFavorite(fav);
            item.ContextMenu = FavoriteMenu(fav);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void HideFavBar_Click(object sender, RoutedEventArgs e) => ToggleFavoritesBar();

    internal void ToggleFavoritesBar()
    {
        App.Settings.ShowFavoritesBar = !App.Settings.ShowFavoritesBar;
        App.Settings.Save();
        ApplyFavoritesBar();
        _settingsWindow?.Refresh();
    }

    static MenuItem MakeItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    UIElement FavoriteIcon(Favorite fav, double size)
    {
        if (fav.IconPath != "" && File.Exists(fav.IconPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(fav.IconPath);
                bmp.DecodePixelWidth = 48;
                bmp.EndInit();
                bmp.Freeze();
                return new Image { Source = bmp, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            }
            catch { }
        }

        // Pas d'icône : pastille avec la première lettre du site
        var name = HostOf(fav.Url)?.Replace("www.", "") ?? fav.Title;
        var letter = new TextBlock
        {
            Text = name.Length > 0 ? char.ToUpper(name[0]).ToString() : "?",
            FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.SemiBold, FontSize = size * 0.6,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        letter.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
        var circle = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = letter,
            VerticalAlignment = VerticalAlignment.Center,
        };
        circle.SetResourceReference(Border.BackgroundProperty, "Accent");
        return circle;
    }

    /// <summary>Petite fenêtre pour saisir un texte (renommer un favori).</summary>
    string? AskText(string title, string label, string value)
    {
        var box = new TextBox { Text = value, Style = (Style)FindResource("BareTextBox"), Padding = new Thickness(10, 0, 10, 0) };
        var frame = new Border
        {
            Height = 34, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = box,
            Margin = new Thickness(0, 8, 0, 16),
        };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Accent");

        var ok = new Button { Content = "Enregistrer", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Annuler", IsCancel = true };
        foreach (var b in new[] { ok, cancel }) b.SetResourceReference(StyleProperty, "OutlineButton");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(text);
        panel.Children.Add(frame);
        panel.Children.Add(buttons);

        var dialog = new Window
        {
            Title = title, Owner = this, Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Content = panel, FontFamily = (FontFamily)FindResource("UiFont"),
        };
        dialog.SetResourceReference(BackgroundProperty, "BgPanel");
        dialog.SetResourceReference(ForegroundProperty, "TextMain");
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? box.Text : null;
    }
}
