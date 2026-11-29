using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Plume;

/// <summary>
/// Onglets verticaux, à gauche sous la barre d'outils, comme sur Brave. Par défaut, la barre
/// n'affiche que leurs icônes ; quand la souris s'en approche, la liste complète (titres, bouton
/// fermer, « Nouvel onglet ») se déploie par-dessus la page, puis se replie quand la souris s'en va.
/// Bouton en haut de la barre (ou réglage « Toujours ouverte ») : la liste reste déployée.
///
/// La liste (TabPanel) est un seul élément, déplacé entre la barre et la fenêtre surgissante.
/// La fenêtre surgissante (Popup) est nécessaire pour passer au-dessus de la page web : WebView2
/// recouvre tous les autres éléments de la fenêtre.
/// </summary>
public partial class MainWindow
{
    const double CompactTabsWidth = 48;
    const double PinnedTabsWidth = 250;

    readonly DispatcherTimer _tabOpenTimer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    readonly DispatcherTimer _tabCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };

    /// <summary>Les onglets n'affichent que leur icône.</summary>
    bool TabsCompact => !(App.Settings.TabsPinned && !_fullscreen) && !TabPopup.IsOpen;

    void InitTabs()
    {
        _tabOpenTimer.Tick += (_, _) =>
        {
            _tabOpenTimer.Stop();
            if (TabAreaHost.IsMouseOver) OpenTabPopup();
        };
        _tabCloseTimer.Tick += (_, _) =>
        {
            _tabCloseTimer.Stop();
            if (!TabPopupCard.IsMouseOver) CloseTabPopup();
        };
        // La fenêtre surgissante ne suit pas la fenêtre : on la referme dès que celle-ci bouge
        Deactivated += (_, _) => CloseTabPopup();
        LocationChanged += (_, _) => CloseTabPopup();
        SizeChanged += (_, _) => CloseTabPopup();
        StateChanged += (_, _) => CloseTabPopup();
        ApplyTabLayout();
    }

    /// <summary>Largeur de la barre des onglets selon le réglage (icônes seules, ou liste déployée).</summary>
    internal void ApplyTabLayout()
    {
        CloseTabPopup();
        bool pinned = App.Settings.TabsPinned;
        TabsCol.Width = new GridLength(_fullscreen ? 0 : pinned ? PinnedTabsWidth : CompactTabsWidth);
        TabBar.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
        MoveTabPanel(TabAreaHost);
        SetTabsCompact(!pinned);
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
    }

    void PinTabsButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.TabsPinned = !App.Settings.TabsPinned;
        App.Settings.Save();
        ApplyTabLayout();
        _settingsWindow?.Refresh();
    }

    void MoveTabPanel(Border host)
    {
        if (TabPanel.Parent == host) return;
        if (TabPanel.Parent is Border old) old.Child = null;
        host.Child = TabPanel;
    }

    void SetTabsCompact(bool compact)
    {
        foreach (var tab in _tabs) tab.SetCompact(compact);
        NewTabButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        NewTabButton.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        NewTabButton.Margin = compact ? new Thickness(0, 4, 0, 8) : new Thickness(6, 4, 6, 8);
        NewTabLabel.Visibility = NewTabShortcut.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        TabScroll.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;

        // Bouton du haut : déployer la liste pour de bon, ou la replier
        PinTabsButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        PinTabsButton.Margin = compact ? new Thickness(0, 6, 0, 2) : new Thickness(7, 6, 7, 2);
        PinTabsButton.Content = App.Settings.TabsPinned ? "" : "";
        PinTabsButton.ToolTip = App.Settings.TabsPinned
            ? "Replier la liste des onglets (elle se déploie au survol)"
            : "Garder la liste des onglets ouverte";
    }

    // ───────── Déploiement au survol ─────────

    void TabArea_MouseEnter(object sender, MouseEventArgs e)
    {
        if (App.Settings.TabsPinned || _fullscreen) return;
        _tabOpenTimer.Start();
    }

    void TabArea_MouseLeave(object sender, MouseEventArgs e) => _tabOpenTimer.Stop();

    void TabPopup_MouseEnter(object sender, MouseEventArgs e) => _tabCloseTimer.Stop();

    void TabPopup_MouseLeave(object sender, MouseEventArgs e) => _tabCloseTimer.Start();

    void OpenTabPopup()
    {
        if (TabPopup.IsOpen || App.Settings.TabsPinned || _fullscreen || !IsActive) return;

        // Exactement par-dessus la barre des onglets, sur toute sa hauteur
        TabPopup.HorizontalOffset = 0;
        TabPopup.VerticalOffset = 0;
        TabPopupCard.Height = TabBar.ActualHeight;

        MoveTabPanel(TabPopupHost);
        TabPopup.IsOpen = true;
        SetTabsCompact(false);

        var duration = TimeSpan.FromMilliseconds(140);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TabPopupSlide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(-40, 0, duration) { EasingFunction = ease });
        TabPopupCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
    }

    void CloseTabPopup()
    {
        _tabOpenTimer.Stop();
        _tabCloseTimer.Stop();
        if (!TabPopup.IsOpen) return;
        TabPopup.IsOpen = false;
        MoveTabPanel(TabAreaHost);
        SetTabsCompact(true);
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
    }
}
