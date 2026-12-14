using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace Plume;

/// <summary>
/// Disposition d'Opera GX : onglets en haut de la fenêtre, barre latérale étroite à gauche avec les outils
/// (Music Player, téléchargements, GX Cleaner, GX Control, messageries) et les Paramètres en bas.
/// </summary>
public partial class MainWindow
{
    /// <summary>Appelé une fois au démarrage, avant la création des onglets.</summary>
    void InitTopTabs()
    {
        AddSidebarSettingsButton();
        BrowserTab.Horizontal = App.Settings.TabsOnTop;
        if (!BrowserTab.Horizontal) return;

        TopTabBar.Visibility = Visibility.Visible;
        LogoHost.Visibility = Visibility.Hidden; // le logo est dans la rangée des onglets
        PinTabsButton.Visibility = Visibility.Collapsed;

        // Boutons de fenêtre dans la rangée des onglets, aux couleurs de l'accent (comme Opera GX)
        if (CaptionButtons.Parent is Panel captionParent) captionParent.Children.Remove(CaptionButtons);
        foreach (var child in CaptionButtons.Children.OfType<Button>())
        {
            child.Height = 40;
            child.SetResourceReference(ForegroundProperty, "IconAccent");
        }
        // Recherche dans les onglets (loupe en haut à droite)
        var tabSearch = new Button { Content = Ui.Icon("I_Search", "IcoSm"), Height = 40, ToolTip = "Rechercher dans les onglets (Ctrl+Espace)" };
        tabSearch.SetResourceReference(StyleProperty, "CaptionButton");
        tabSearch.SetResourceReference(ForegroundProperty, "IconAccent");
        tabSearch.Click += (_, _) => OpenTabSearch();
        WindowChrome.SetIsHitTestVisibleInChrome(tabSearch, true);
        CaptionButtons.Children.Insert(0, tabSearch);
        TopCaptionHost.Child = CaptionButtons;

        // Logo à gauche de la rangée des onglets
        TopLogoHost.Child = Logo.Create(ThemeManager.Current, ThemeManager.Accent, 22, withBackground: false);
        ThemeManager.Changed += () => TopLogoHost.Child = Logo.Create(ThemeManager.Current, ThemeManager.Accent, 22, withBackground: false);

        // Onglets épinglés et liste des onglets : en ligne
        TabPanel.Children.Remove(PinnedStrip);
        TabPanel.Children.Remove(PinnedSeparator);
        TabPanel.Children.Remove(TabScroll);
        PinnedStrip.Margin = new Thickness(4, 0, 0, 0);
        PinnedStrip.VerticalAlignment = VerticalAlignment.Center;
        TabScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        TabScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        if (TabScroll.Content is StackPanel inner) inner.Orientation = Orientation.Horizontal;
        TabStrip.Orientation = Orientation.Horizontal;
        TabStrip.Margin = new Thickness(2, 0, 2, 0);
        NewTabButton.Width = 34;
        NewTabButton.Height = 30;
        NewTabButton.Margin = new Thickness(2, 5, 8, 5);
        NewTabButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        NewTabLabel.Visibility = NewTabShortcut.Visibility = Visibility.Collapsed;
        WindowChrome.SetIsHitTestVisibleInChrome(NewTabButton, true);
        TabScroll.PreviewMouseWheel += (_, e) =>
        {
            TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        };

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(PinnedStrip, Dock.Left);
        row.Children.Add(PinnedStrip);
        row.Children.Add(TabScroll);
        TopTabHost.Child = row;

        // La rangée des onglets sert de barre de titre (on y déplace la fenêtre)
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
    }

    void AddSidebarSettingsButton()
    {
        var icon = Ui.Icon("I_Settings", "IcoSm");
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "IconAccent");
        var button = new Button
        {
            Content = icon, Height = 40, Width = 40, ToolTip = "Paramètres", Margin = new Thickness(0, 4, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        };
        button.SetResourceReference(StyleProperty, "FlatButton");
        button.Click += (_, _) => OpenSettings();
        DockPanel.SetDock(button, Dock.Bottom);
        // Avant le dernier élément (la liste des onglets, qui remplit le reste)
        TabPanel.Children.Insert(Math.Max(0, TabPanel.Children.Count - 1), button);

        // « … » au-dessus : configuration rapide (Easy Setup), comme le bouton du bas de la barre d'Opera GX
        var dots = Ui.Icon("I_Dots", "IcoSm");
        dots.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "IconAccent");
        var more = new Button
        {
            Content = dots, Height = 34, Width = 40, ToolTip = "Configurer la barre latérale et Plume (Configuration facile)",
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        };
        more.SetResourceReference(StyleProperty, "FlatButton");
        more.Click += (_, _) => ToggleFlyout("easysetup");
        DockPanel.SetDock(more, Dock.Bottom);
        TabPanel.Children.Insert(Math.Max(0, TabPanel.Children.Count - 1), more);
    }
}
