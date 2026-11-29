using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Menu principal (bouton ≡ à droite de la barre d'outils, comme sur Brave) : onglet privé, thèmes,
/// effacement des données, Plume sur Android, barre des favoris, paramètres.
/// </summary>
public partial class MainWindow
{
    void InitMenu()
    {
        // Les fenêtres Thème et Android s'ouvrent sous le bouton Menu, alignées sur son bord droit
        ThemePopup.CustomPopupPlacementCallback = (p, t, _) => UnderMenuButton(p, t, 12);
        AndroidPopup.CustomPopupPlacementCallback = (p, t, _) => UnderMenuButton(p, t, 12);
    }

    /// <summary>Place un menu ou une fenêtre sous le bouton Menu, aligné sur son bord droit.</summary>
    internal void PlaceUnderMenuButton(ContextMenu menu)
    {
        menu.PlacementTarget = MenuButton;
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = (p, t, _) => UnderMenuButton(p, t, 10);
    }

    CustomPopupPlacement[] UnderMenuButton(Size popup, Size target, double shadowMargin)
    {
        // La carte garde une marge à droite pour son ombre
        var dpi = VisualTreeHelper.GetDpi(this);
        var x = target.Width - popup.Width + shadowMargin * dpi.DpiScaleX;
        return new[] { new CustomPopupPlacement(new Point(x, target.Height + 4 * dpi.DpiScaleY), PopupPrimaryAxis.Horizontal) };
    }

    void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { MinWidth = 280 };
        PlaceUnderMenuButton(menu);
        menu.Items.Add(MenuEntry("", "Nouvel onglet", "Ctrl+T", async () => await NewTab(HomeUrl())));
        menu.Items.Add(MenuEntry("", "Nouvel onglet privé", "Ctrl+Maj+N", async () => await NewPrivateTab()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("", "Thèmes…", "", OpenThemePopup));
        menu.Items.Add(MenuEntry("", "Effacer les données de navigation…", "Ctrl+Maj+Suppr", ShowClearDataMenu));
        menu.Items.Add(MenuEntry("", "Plume sur Android…", "", OpenAndroidPopup));
        menu.Items.Add(new Separator());
        var favBar = MenuEntry("", "Barre des favoris", "Ctrl+Maj+B", ToggleFavoritesBar);
        favBar.IsCheckable = true;
        favBar.IsChecked = App.Settings.ShowFavoritesBar;
        menu.Items.Add(favBar);
        menu.Items.Add(MenuEntry("", "Paramètres", "Ctrl+,", OpenSettings));
        menu.IsOpen = true;
    }

    MenuItem MenuEntry(string glyph, string header, string shortcut, Action action)
    {
        var icon = new TextBlock
        {
            Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var item = new MenuItem { Header = header, InputGestureText = shortcut, Icon = icon };
        item.Click += (_, _) => action();
        return item;
    }
}
