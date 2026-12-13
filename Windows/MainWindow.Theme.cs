using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Plume;

/// <summary>Choix du thème (menu ≡ → Thèmes).</summary>
public partial class MainWindow
{
    /// <summary>Logo de la barre d'outils et icône de la barre des tâches aux couleurs du thème.</summary>
    void ApplyThemeVisuals()
    {
        var theme = ThemeManager.Current;
        LogoHost.Child = Logo.Create(theme, ThemeManager.Accent, 28, withBackground: false);
        try { Icon = Logo.RenderIcon(theme, ThemeManager.Accent); } catch { /* garde Plume.ico */ }
    }

    void OnThemeChanged()
    {
        ApplyThemeVisuals();
        foreach (var tab in _tabs) tab.ApplyTheme();
        ScheduleStartRefresh(); // fond d'écran et couleurs de la page de démarrage (une fois les réglages finis)
        GxApplyPageStyles();
        _player?.ApplyTheme();
        foreach (var panel in _sitePanels.Values) panel.ApplyTheme();
        if (ThemePopup.IsOpen) BuildThemeList();
        UpdateToolbar();
    }

    /// <summary>Les pages de nouvel onglet reprennent le thème et le moteur de recherche actuels.</summary>
    internal void RefreshStartPages()
    {
        foreach (var tab in _tabs)
        {
            if (!tab.RawUrl.Contains("://" + BrowserTab.StartHost + "/start.html")) continue;
            if (tab.PendingUrl != null) tab.PendingUrl = BrowserTab.StartUrlFor(tab.IsPrivate);
            else tab.Navigate(BrowserTab.StartUrlFor(tab.IsPrivate));
        }
    }

    void OpenThemePopup()
    {
        BuildThemeList();
        ThemePopup.IsOpen = true;
    }

    void BuildThemeList() => FillThemeCards(ThemeList);

    /// <summary>Cartes de choix du thème (fenêtre du bouton palette et Paramètres).</summary>
    internal void FillThemeCards(Panel target)
    {
        target.Children.Clear();
        foreach (var theme in Theme.All)
        {
            bool selected = theme.Key == ThemeManager.Current.Key;
            var accent = Theme.Parse(theme.Accent);

            var name = new TextBlock
            {
                Text = theme.Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0), Foreground = new SolidColorBrush(Theme.Parse(theme.TextMain)),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            };
            // Petit aperçu de la palette : fond, panneau, accent
            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
            foreach (var c in new[] { theme.BgDeep, theme.BgHover, theme.Accent })
            {
                dots.Children.Add(new Border
                {
                    Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(2, 0, 2, 0),
                    Background = new SolidColorBrush(Theme.Parse(c)),
                    BorderBrush = new SolidColorBrush(Theme.Parse(theme.Border)), BorderThickness = new Thickness(1),
                });
            }

            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(Logo.Create(theme, accent, 40, withBackground: true));
            content.Children.Add(name);
            content.Children.Add(dots);

            var card = new Border
            {
                Width = 84, Height = 104, Margin = new Thickness(3), CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Theme.Parse(theme.BgPanel)),
                BorderBrush = new SolidColorBrush(selected ? accent : Theme.Parse(theme.Border)),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Child = content, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = selected ? $"{theme.Name} (actuel)" : theme.Name,
            };
            card.MouseEnter += (_, _) => { if (!selected) card.BorderBrush = new SolidColorBrush(Theme.Mix(Theme.Parse(theme.Border), accent, 0.6)); };
            card.MouseLeave += (_, _) => { if (!selected) card.BorderBrush = new SolidColorBrush(Theme.Parse(theme.Border)); };
            card.MouseLeftButtonUp += (_, _) => SelectTheme(theme);
            target.Children.Add(card);
        }
    }

    internal void SelectTheme(Theme theme)
    {
        if (theme.Key == ThemeManager.Current.Key) return;
        App.Settings.Theme = theme.Key;
        App.Settings.Save();
        ThemeManager.Apply(theme);
    }
}
