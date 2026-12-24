using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Plume;

/// <summary>
/// Onglets verticaux, à gauche sous la barre d'outils, qui fonctionnent comme ceux de Brave :
/// - barre réduite aux icônes ; au survol, la liste complète se déploie par-dessus la page ;
///   le bouton du haut (ou « Toujours ouverte ») la garde déployée, et son bord droit se tire
///   pour l'élargir ;
/// - onglets épinglés en haut (icônes seules, gardés d'une session à l'autre) ;
/// - glisser-déposer pour changer l'ordre ;
/// - clic droit : nouvel onglet en dessous, actualiser, dupliquer, épingler, couper le son,
///   fermer, fermer les autres, fermer ceux du dessous ;
/// - haut-parleur sur les onglets qui jouent du son (clic : couper / rétablir) ;
/// - Ctrl+1…8, Ctrl+9 (dernier), Ctrl+PgPréc/PgSuiv, Ctrl+Maj+PgPréc/PgSuiv (déplacer).
///
/// La liste (TabPanel) est un seul élément, déplacé entre la barre et la fenêtre surgissante.
/// La fenêtre surgissante (Popup) est nécessaire pour passer au-dessus de la page web : WebView2
/// recouvre tous les autres éléments de la fenêtre.
/// </summary>
public partial class MainWindow
{
    const double CompactTabsWidth = 50; // largeur de la barre latérale d'Opera GX
    const double MinTabsWidth = 180, MaxTabsWidth = 480;

    readonly DispatcherTimer _tabOpenTimer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    readonly DispatcherTimer _tabCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };

    /// <summary>Les onglets n'affichent que leur icône.</summary>
    bool TabsCompact => !(App.Settings.TabsPinned && !_fullscreen) && !TabPopup.IsOpen;

    double TabsWidth => Math.Clamp(App.Settings.TabsWidth, MinTabsWidth, MaxTabsWidth);

    int PinnedCount => _tabs.Count(t => t.IsPinned);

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
            if (_dragging) { _tabCloseTimer.Start(); return; }
            if (!TabPopupCard.IsMouseOver) CloseTabPopup(animate: true);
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
        if (BrowserTab.Horizontal) pinned = false; // onglets en haut : la barre de gauche reste étroite (outils)
        // Barre latérale masquée (Configuration facile → Apparence) : possible seulement avec les onglets en haut
        bool hidden = _fullscreen || (BrowserTab.Horizontal && !App.Settings.ShowSidebar);
        TabsCol.Width = new GridLength(hidden ? 0 : pinned ? TabsWidth : CompactTabsWidth);
        TopTabRow.Height = new GridLength(BrowserTab.Horizontal && !_fullscreen ? 41 : 0);
        TabBar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        TabResizer.Visibility = pinned ? Visibility.Visible : Visibility.Collapsed;
        MoveTabPanel(TabAreaHost);
        SetTabsCompact(!pinned);
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
        ArrangeGxSidebar();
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
        var expanded = compact ? Visibility.Collapsed : Visibility.Visible;

        if (!BrowserTab.Horizontal) // onglets en haut : le « + » garde sa forme de GX (MainWindow.GxChrome.cs)
        {
            NewTabButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            NewTabButton.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            NewTabButton.Margin = compact ? new Thickness(0, 2, 0, 8) : new Thickness(6, 2, 6, 8);
        }
        NewTabLabel.Visibility = NewTabShortcut.Visibility = expanded;

        MusicButton.HorizontalAlignment = NewTabButton.HorizontalAlignment;
        MusicButton.HorizontalContentAlignment = NewTabButton.HorizontalContentAlignment;
        MusicButton.Margin = compact ? new Thickness(0) : new Thickness(6, 0, 6, 0);
        MusicLabel.Visibility = MusicShortcut.Visibility = expanded;

        // Boutons GX sous la musique : même disposition
        foreach (var (button, label, shortcut) in new[]
                 {
                     (DownloadsButton, DownloadsLabel, DownloadsShortcut),
                     (CleanerButton, CleanerLabel, CleanerShortcut),
                     (ControlButton, ControlLabel, ControlShortcut),
                 })
        {
            button.HorizontalAlignment = MusicButton.HorizontalAlignment;
            button.HorizontalContentAlignment = MusicButton.HorizontalContentAlignment;
            button.Margin = MusicButton.Margin;
            label.Visibility = shortcut.Visibility = expanded;
        }
        LayoutSidebarPanels();
        LayoutExtraTools();

        PinnedStrip.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        TabScroll.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;

        // Bouton du haut : déployer la liste pour de bon, ou la replier
        PinTabsButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        PinTabsButton.Margin = compact ? new Thickness(0, 6, 0, 2) : new Thickness(7, 6, 7, 2);
        PinTabsButton.Content = App.Settings.TabsPinned ? "" : "";
        PinTabsButton.ToolTip = App.Settings.TabsPinned
            ? "Replier la liste des onglets (elle se déploie au survol)"
            : "Garder la liste des onglets ouverte";
    }

    // ───────── Largeur de la liste ouverte ─────────

    void TabResizer_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var width = Math.Clamp(TabsCol.ActualWidth + e.HorizontalChange, MinTabsWidth, MaxTabsWidth);
        TabsCol.Width = new GridLength(width);
    }

    void TabResizer_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        App.Settings.TabsWidth = TabsCol.ActualWidth;
        App.Settings.Save();
    }

    // ───────── Déploiement au survol ─────────

    void TabArea_MouseEnter(object sender, MouseEventArgs e)
    {
        if (App.Settings.TabsPinned || _fullscreen || BrowserTab.Horizontal) return;
        _tabOpenTimer.Start();
    }

    void TabArea_MouseLeave(object sender, MouseEventArgs e) => _tabOpenTimer.Stop();

    void TabPopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _tabCloseTimer.Stop();
        // Retour de la souris pendant la fermeture : la liste revient
        if (_tabClosing) { _tabClosing = false; SlideTabPopup(show: true); }
    }

    void TabPopup_MouseLeave(object sender, MouseEventArgs e) => _tabCloseTimer.Start();

    const double TabSlideMs = 140, TabSlideDistance = 40;

    // Fermeture animée en cours (la liste glisse vers la gauche en s'effaçant)
    bool _tabClosing;

    void OpenTabPopup()
    {
        if (App.Settings.TabsPinned || _fullscreen || !IsActive) return;
        // La souris revient pendant la fermeture : la liste repart de là où elle en est
        if (_tabClosing)
        {
            _tabClosing = false;
            SlideTabPopup(show: true);
            return;
        }
        if (TabPopup.IsOpen) return;

        // Exactement par-dessus la barre des onglets, sur toute sa hauteur
        TabPopup.HorizontalOffset = 0;
        TabPopup.VerticalOffset = 0;
        TabPopupCard.Height = TabBar.ActualHeight;
        TabPopupCard.Width = TabsWidth;

        MoveTabPanel(TabPopupHost);
        TabPopup.IsOpen = true;
        SetTabsCompact(false);

        TabPopupSlide.X = -TabSlideDistance;
        TabPopupCard.Opacity = 0;
        SlideTabPopup(show: true);
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Ouverture : la liste glisse de la gauche en apparaissant. Fermeture : le même mouvement à
    /// l'envers. Chaque animation part de la position actuelle (pas de saut si on change d'avis).
    /// </summary>
    void SlideTabPopup(bool show, Action? done = null)
    {
        var duration = TimeSpan.FromMilliseconds(TabSlideMs);
        var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
        var slide = new DoubleAnimation(show ? 0 : -TabSlideDistance, duration) { EasingFunction = ease };
        var fade = new DoubleAnimation(show ? 1 : 0, duration);
        if (done != null) fade.Completed += (_, _) => done();
        TabPopupSlide.BeginAnimation(TranslateTransform.XProperty, slide);
        TabPopupCard.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// Replie la liste. Animée quand la souris s'en va ; immédiate quand la fenêtre bouge, change
    /// de taille ou passe en plein écran (la fenêtre surgissante ne la suivrait pas).
    /// </summary>
    void CloseTabPopup(bool animate = false)
    {
        _tabOpenTimer.Stop();
        _tabCloseTimer.Stop();
        if (!TabPopup.IsOpen) return;
        EndTabDrag();
        if (animate)
        {
            if (_tabClosing) return;
            _tabClosing = true;
            SlideTabPopup(show: false, done: () => { if (_tabClosing) FinishCloseTabPopup(); });
            return;
        }
        FinishCloseTabPopup();
    }

    void FinishCloseTabPopup()
    {
        _tabClosing = false;
        TabPopupSlide.BeginAnimation(TranslateTransform.XProperty, null);
        TabPopupCard.BeginAnimation(OpacityProperty, null);
        if (!TabPopup.IsOpen) return;
        TabPopup.IsOpen = false;
        MoveTabPanel(TabAreaHost);
        SetTabsCompact(true);
        Dispatcher.BeginInvoke(() => _active?.Header.BringIntoView(), DispatcherPriority.Loaded);
    }

    // ───────── Ordre des onglets ─────────

    /// <summary>Remet les en-têtes dans l'ordre de la liste : épinglés en haut, puis les autres.</summary>
    void SyncTabStrips()
    {
        PinnedStrip.Children.Clear();
        TabStrip.Children.Clear();
        foreach (var t in _tabs) (t.IsPinned ? (Panel)PinnedStrip : TabStrip).Children.Add(t.Header);
        PinnedSeparator.Visibility = PinnedStrip.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyTabVisibility();
    }

    /// <summary>Place l'onglet à l'index voulu, sans le faire passer entre épinglés et non épinglés.</summary>
    void MoveTab(BrowserTab tab, int index)
    {
        int pinned = PinnedCount;
        index = tab.IsPinned ? Math.Clamp(index, 0, pinned - 1) : Math.Clamp(index, pinned, _tabs.Count - 1);
        int from = _tabs.IndexOf(tab);
        if (from < 0 || from == index) return;
        _tabs.RemoveAt(from);
        _tabs.Insert(index, tab);

        if (!_dragging) { SyncTabStrips(); tab.Header.BringIntoView(); return; }

        // Pendant un glisser-déposer, l'onglet tiré ne quitte pas la liste (il perdrait la souris) :
        // ce sont ses voisins qui passent de l'autre côté
        var panel = tab.IsPinned ? (Panel)PinnedStrip : TabStrip;
        int target = index - (tab.IsPinned ? 0 : pinned);
        int at = panel.Children.IndexOf(tab.Header);
        while (at < target)
        {
            var next = panel.Children[at + 1];
            panel.Children.RemoveAt(at + 1);
            panel.Children.Insert(at, next);
            at++;
        }
        while (at > target)
        {
            var previous = panel.Children[at - 1];
            panel.Children.RemoveAt(at - 1);
            panel.Children.Insert(at, previous);
            at--;
        }
    }

    void PinTab(BrowserTab tab, bool pin)
    {
        if (tab.IsPinned == pin) return;
        int pinned = PinnedCount;
        _tabs.Remove(tab);
        // Épinglé : à la fin des épinglés ; détaché : en tête des autres
        _tabs.Insert(pin ? pinned : pinned - 1, tab);
        tab.SetPinned(pin);
        tab.SetCompact(TabsCompact);
        SyncTabStrips();
        tab.Header.BringIntoView();
    }

    void SelectTabByNumber(int n)
    {
        if (_tabs.Count == 0) return;
        Select(n == 9 ? _tabs[^1] : _tabs[Math.Min(n, _tabs.Count) - 1]);
    }

    void MoveActiveTab(int delta)
    {
        if (_active != null) MoveTab(_active, _tabs.IndexOf(_active) + delta);
    }

    // ───────── Glisser-déposer ─────────

    BrowserTab? _dragTab;
    Point _dragStart;
    bool _dragging;

    /// <summary>Glisser-déposer et menu du clic droit sur l'en-tête d'un onglet.</summary>
    void HookTabHeader(BrowserTab tab)
    {
        var header = tab.Header;
        header.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // Croix, haut-parleur : un clic qui tremble reste un clic
            for (var d = e.OriginalSource as DependencyObject; d != null && d != header; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is ButtonBase) return;
            _dragTab = tab;
            _dragStart = e.GetPosition(TabPanel);
            _dragging = false;
        };
        header.PreviewMouseMove += (_, e) =>
        {
            if (_dragTab != tab || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(TabPanel);
            if (!_dragging)
            {
                // 4 px (réglage de Windows) sont vite dépassés en appuyant sur un pavé tactile
                if (Math.Abs(p.X - _dragStart.X) < Math.Max(8, SystemParameters.MinimumHorizontalDragDistance) &&
                    Math.Abs(p.Y - _dragStart.Y) < Math.Max(8, SystemParameters.MinimumVerticalDragDistance)) return;
                _dragging = true;
                Select(tab);
                header.CaptureMouse();
                header.Opacity = 0.8;
            }
            DragTabTo(tab, e);
            e.Handled = true;
        };
        header.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_dragging) e.Handled = true;
            EndTabDrag();
        };
        header.LostMouseCapture += (_, _) => { if (_dragging) EndTabDrag(); };

        header.ContextMenu = new ContextMenu();
        header.ContextMenuOpening += (_, _) => FillTabMenu(header.ContextMenu, tab);
    }

    void DragTabTo(BrowserTab tab, MouseEventArgs e)
    {
        var panel = tab.IsPinned ? (Panel)PinnedStrip : TabStrip;
        var p = e.GetPosition(panel);
        int offset = tab.IsPinned ? 0 : PinnedCount;

        // L'onglet survolé prend la place de celui qu'on tire
        for (int i = 0; i < panel.Children.Count; i++)
        {
            var child = (FrameworkElement)panel.Children[i];
            if (child == tab.Header) continue;
            var box = child.TransformToAncestor(panel).TransformBounds(new Rect(child.RenderSize));
            bool across = BrowserTab.Horizontal ? p.X >= box.Left && p.X <= box.Right : p.Y >= box.Top && p.Y <= box.Bottom;
            if (box.Contains(p) || (!tab.IsPinned && across))
            {
                MoveTab(tab, offset + i);
                return;
            }
        }
        // Au-dessus du premier ou sous le dernier
        if (!tab.IsPinned && panel.Children.Count > 0)
        {
            double along = BrowserTab.Horizontal ? p.X : p.Y, length = BrowserTab.Horizontal ? panel.ActualWidth : panel.ActualHeight;
            if (along < 0) MoveTab(tab, offset);
            else if (along > length) MoveTab(tab, offset + panel.Children.Count - 1);
        }
    }

    void EndTabDrag()
    {
        var tab = _dragTab;
        bool dragging = _dragging;
        _dragTab = null;
        _dragging = false;
        if (tab == null || !dragging) return;
        tab.Header.Opacity = 1;
        if (tab.Header.IsMouseCaptured) tab.Header.ReleaseMouseCapture();
    }

    // ───────── Menu du clic droit ─────────

    void FillTabMenu(ContextMenu menu, BrowserTab tab)
    {
        menu.Items.Clear();
        int index = _tabs.IndexOf(tab);
        menu.Items.Add(MenuEntry("", "Nouvel onglet en dessous", "", async () =>
            await NewTab(SpeedDialUrl(tab.IsPrivate), isPrivate: tab.IsPrivate, index: _tabs.IndexOf(tab) + 1)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("", "Actualiser", "Ctrl+R", tab.Reload));
        menu.Items.Add(MenuEntry("", "Actualiser tous les onglets", "", () =>
        {
            foreach (var t in _tabs.Where(t => t.IsReady)) t.Reload();
        }));
        var copy = MenuEntry("", "Copier l'adresse de la page", "", () =>
        {
            try { Clipboard.SetText(tab.Url); ShowToast("Adresse copiée"); } catch { }
        });
        copy.IsEnabled = tab.Url != "";
        menu.Items.Add(copy);
        menu.Items.Add(MenuEntry("", "Dupliquer", "", async () =>
        {
            if (tab.Url != "" || tab.RawUrl != "")
                await NewTab(tab.Url != "" ? tab.Url : SpeedDialUrl(tab.IsPrivate), isPrivate: tab.IsPrivate, index: _tabs.IndexOf(tab) + 1);
        }));
        menu.Items.Add(MenuEntry(tab.IsPinned ? "" : "", tab.IsPinned ? "Détacher" : "Épingler", "",
            () => PinTab(tab, !tab.IsPinned)));
        var mute = MenuEntry(tab.IsMuted ? "" : "",
            tab.IsMuted ? "Rétablir le son de l'onglet" : "Couper le son de l'onglet", "", tab.ToggleMute);
        mute.IsEnabled = tab.IsReady;
        menu.Items.Add(mute);
        var muteOthers = MenuEntry("", "Couper le son des autres onglets", "", () =>
        {
            foreach (var t in _tabs.Where(t => t != tab && t.IsReady && !t.IsMuted)) t.ToggleMute();
        });
        muteOthers.IsEnabled = _tabs.Any(t => t != tab && t.IsReady && !t.IsMuted);
        menu.Items.Add(muteOthers);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("", "Fermer l'onglet", "Ctrl+W", () => CloseTab(tab)));
        var others = MenuEntry("", "Fermer les autres onglets", "", () =>
        {
            foreach (var t in _tabs.Where(t => t != tab && !t.IsPinned).ToList()) CloseTab(t);
        });
        others.IsEnabled = _tabs.Any(t => t != tab && !t.IsPinned);
        menu.Items.Add(others);
        var below = MenuEntry("", "Fermer les onglets en dessous", "", () =>
        {
            foreach (var t in _tabs.Skip(_tabs.IndexOf(tab) + 1).Where(t => !t.IsPinned).ToList()) CloseTab(t);
        });
        below.IsEnabled = _tabs.Skip(index + 1).Any(t => !t.IsPinned);
        menu.Items.Add(below);
        // Comme Opera GX : ferme les onglets ouverts plusieurs fois sur la même page (garde le premier)
        var duplicates = _tabs.Where(t => t.Url != "" && !t.IsPinned).GroupBy(t => t.Url).SelectMany(g => g.Skip(1)).ToList();
        var dup = MenuEntry("", "Fermer les onglets en double", "", () =>
        {
            foreach (var t in duplicates.Where(_tabs.Contains).ToList()) CloseTab(t);
        });
        dup.IsEnabled = duplicates.Count > 0;
        menu.Items.Add(dup);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("", "Rouvrir le dernier onglet fermé", "Ctrl+Maj+T", async () => await ReopenClosedTab()));
        FillGxTabMenu(menu, tab);
    }
}
