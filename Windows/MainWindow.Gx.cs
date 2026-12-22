using System.Windows;
using System.Windows.Controls;

namespace Plume;

/// <summary>
/// Fonctions inspirées d'Opera GX : fenêtres flottantes (Musique, Téléchargements, GX Cleaner,
/// GX Control) qui s'affichent au-dessus de la page sans la pousser, gestionnaire de
/// téléchargements, nettoyeur et limiteurs de ressources.
/// </summary>
public partial class MainWindow
{
    readonly Dictionary<string, FlyoutWindow> _flyouts = new();

    /// <summary>Couche où s'affichent les panneaux (Music Player, GX Control…), par-dessus la page.</summary>
    internal readonly Canvas FlyoutLayer = new() { ClipToBounds = true };
    readonly DownloadManager _downloads = new();
    GxEngine? _gx;
    bool _cacheCleanedOnExit;

    void InitGx()
    {
        _gx = new GxEngine(() => _tabs, FreeTab);
        MemoryCare.Start(() => _tabs);
        _gx.Reconfigure();
        _downloads.Changed += UpdateDownloadsIndicator;
        _downloads.Started += _ => PeekFlyout("downloads");
        LocationChanged += (_, _) => FollowPinnedFlyouts();
        SizeChanged += (_, _) => FollowPinnedFlyouts();
        // Couche des panneaux, au-dessus de toute la fenêtre : les panneaux ne sont plus des fenêtres à part
        if (RootBorder.Child is Grid rootGrid)
        {
            Grid.SetRowSpan(FlyoutLayer, 99);
            Grid.SetColumnSpan(FlyoutLayer, 99);
            Panel.SetZIndex(FlyoutLayer, 100);
            rootGrid.Children.Add(FlyoutLayer);
        }
        // Clic ailleurs (page, barres…) : les panneaux non épinglés se rangent, comme dans Opera GX
        PreviewMouseDown += (_, e) =>
        {
            // Clic dans une liste déroulante, un menu ou une infobulle (fenêtres à part) : ce n'est pas « ailleurs »
            DependencyObject? d = e.OriginalSource as DependencyObject;
            while (d != null && d is not System.Windows.Media.Visual) d = LogicalTreeHelper.GetParent(d);
            if (d is System.Windows.Media.Visual v && PresentationSource.FromVisual(v)?.RootVisual != this) return;
            foreach (var fly in _flyouts.Values.ToList())
                if (fly.IsVisible && !fly.IsPinned && !fly.Contains(e.OriginalSource as DependencyObject)) fly.Hide();
        };
        Action layout = () => Dispatcher.BeginInvoke(new Action(UpdateDockedPanels), System.Windows.Threading.DispatcherPriority.Background);
        FlyoutWindow.LayoutChanged += layout;
        Closed += (_, _) => FlyoutWindow.LayoutChanged -= layout;
    }

    /// <summary>
    /// Comme dans Opera GX : un panneau épinglé ne recouvre plus la page, il la repousse (la page rétrécit à côté).
    /// Détaché, il flotte au-dessus et se range dès qu'on clique ailleurs.
    /// </summary>
    internal void GxUpdateDockedPanels() => UpdateDockedPanels();

    void UpdateDockedPanels()
    {
        double left = 0, right = 0;
        if (App.Settings.PinnedPanelsPushPage && !_fullscreen)
            foreach (var fly in _flyouts.Values.Where(f => f.Docked && f.Area == WebHost))
            {
                if (fly.DockRight) right = Math.Max(right, fly.ActualWidth);
                else left = Math.Max(left, fly.ActualWidth);
            }
        var margin = new Thickness(left, 0, right, 0);
        if (WebHost.Margin == margin) return;
        WebHost.Margin = margin;
        ApplyWindowFrame();
        Dispatcher.BeginInvoke(new Action(FollowPinnedFlyouts), System.Windows.Threading.DispatcherPriority.Background);
    }

    void DownloadsButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("downloads");
    void CleanerButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("cleaner");
    void ControlButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("control");

    // ───────── Fenêtres flottantes ─────────

    FlyoutWindow GetFlyout(string key)
    {
        if (_flyouts.TryGetValue(key, out var existing)) return existing;

        FlyoutWindow fly;
        switch (key)
        {
            case "music":
                fly = new FlyoutWindow(this, "Music Player", "I_Music", Player(),
                    Math.Max(380, App.Settings.MusicWinWidth), Math.Max(500, App.Settings.MusicWinHeight), resizable: true);
                break;
            case "downloads":
                fly = new FlyoutWindow(this, "Téléchargements", "I_Download", new DownloadsPanel(_downloads), 400, 520, resizable: true);
                break;
            case "cleaner":
                fly = new FlyoutWindow(this, "GX Cleaner", "I_Broom",
                    new CleanerPanel(kinds => ClearEngineData(kinds), FreeBackgroundTabs, _downloads.ClearFinished,
                        () => _downloads.Items.Sum(i => i.Received)), 400, 760, resizable: true);
                break;
            case "history":
                fly = new FlyoutWindow(this, "Historique", "I_History", HistoryView(), 400, 720, resizable: true);
                break;
            case "bookmarks":
                fly = new FlyoutWindow(this, "Favoris", "I_Star", BookmarksView(), 380, 720, resizable: true);
                break;
            case "easysetup":
                fly = new FlyoutWindow(this, "Configuration facile", "I_Sliders", EasySetup(), 446, 760, resizable: true) { DockRight = true };
                fly.UseSettingsHeader(GxOpenSettings);
                break;
            default:
                fly = new FlyoutWindow(this, "GX Control", "I_Gauge",
                    new ControlPanel(_gx!, ReapplyGxSettings, FreeTab, t => CloseTab(t)), 400, 760, resizable: true);
                break;
        }

        fly.Area = WebHost;

        // L'icône de la barre des onglets s'allume quand sa fenêtre est ouverte
        fly.VisibilityChangedTo += visible =>
        {
            if (key == "music")
            {
                _musicOpen = visible;
                UpdateMusicIndicator();
                // On retient la taille choisie en tirant les bords (pas celle de la fenêtre agrandie)
                if (!visible && fly.UserLayout && !fly.IsExpanded && fly.ActualWidth > 0)
                {
                    App.Settings.MusicWinWidth = fly.ActualWidth;
                    App.Settings.MusicWinHeight = fly.ActualHeight;
                    App.Settings.Save();
                }
                return;
            }
            if (LightExtraTool(key, visible)) return;
            if (key == "easysetup") { _easySetupButton?.SetResourceReference(ForegroundProperty, visible ? "Accent" : "TextMain"); return; }
            var icon = key switch { "downloads" => DownloadsIcon, "cleaner" => CleanerIcon, _ => ControlIcon };
            MarkActive(icon, visible);
        };
        _flyouts[key] = fly;
        return fly;
    }

    void ToggleFlyout(string key)
    {
        if (_fullscreen) return;
        if (key == "music") { _ = ToggleMusicPanel(); return; }
        var fly = GetFlyout(key);
        if (fly.IsVisible) { fly.Hide(); return; }
        // Le clic sur le bouton vient de ranger la fenêtre (elle a perdu le focus) : on ne la rouvre pas
        if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        ShowFlyout(key);
    }

    void ShowFlyout(string key)
    {
        if (_fullscreen || !IsVisible) return;
        CloseTabPopup();
        var fly = GetFlyout(key);
        // D'abord ouvrir la nouvelle fenêtre, ensuite seulement ranger les autres : si on rangeait d'abord
        // la fenêtre active, Windows donnerait le focus à la fenêtre principale et la nouvelle se refermerait aussitôt.
        fly.PlaceOver(WebHost);
        if (!fly.IsVisible) fly.Show();
        fly.Activate();
        foreach (var other in _flyouts.Values.ToList())
            if (other != fly && other.IsVisible && !other.IsPinned) other.Hide();
        fly.Activate();
    }

    /// <summary>
    /// Affiche une fenêtre sans lui donner le focus (un téléchargement démarre : la saisie n'est pas
    /// interrompue). Elle se range seule après quelques secondes si on n'y touche pas.
    /// </summary>
    async void PeekFlyout(string key)
    {
        if (_fullscreen || !IsVisible) return;
        var fly = GetFlyout(key);
        if (fly.IsVisible) return;
        foreach (var other in _flyouts.Values)
            if (other != fly && other.IsVisible && !other.IsPinned) other.Hide();

        fly.PlaceOver(WebHost);
        fly.ShowActivated = false;
        fly.Show();
        fly.ShowActivated = true;

        await Task.Delay(6000);
        if (fly.IsVisible && !fly.IsActive && !fly.IsPinned) fly.Hide();
    }

    void HideAllFlyouts()
    {
        foreach (var fly in _flyouts.Values) if (fly.IsVisible) fly.Hide();
    }

    /// <summary>Les fenêtres épinglées suivent la fenêtre principale quand on la déplace.</summary>
    void FollowPinnedFlyouts()
    {
        foreach (var fly in _flyouts.Values)
            if (fly.IsVisible) fly.PlaceOver(WebHost);
    }

    // ───────── Téléchargements ─────────

    void UpdateDownloadsIndicator()
    {
        bool active = _downloads.ActiveCount > 0;
        DownloadsLabel.Text = active ? $"Téléchargements ({_downloads.OverallProgress:P0})" : "Téléchargements";
        if (!(_flyouts.TryGetValue("downloads", out var fly) && fly.IsVisible))
            MarkActive(DownloadsIcon, active);
    }

    // ───────── Mémoire des onglets ─────────

    /// <summary>Décharge un onglet caché : sa mémoire est rendue, il se recharge quand on le rouvre.</summary>
    void FreeTab(BrowserTab tab)
    {
        if (!_tabs.Contains(tab)) return;
        tab.Unload(); // sans effet sur l'onglet affiché ou un onglet privé
    }

    int FreeBackgroundTabs()
    {
        int n = 0;
        foreach (var t in _tabs.ToList())
        {
            if (t.IsActive || !t.IsReady || t.IsPrivate || t.IsPlayingAudio) continue;
            t.Unload();
            if (!t.IsReady) n++;
        }
        return n;
    }

    /// <summary>Applique les réglages de GX Control aux onglets déjà ouverts.</summary>
    public void ReapplyGxSettings()
    {
        foreach (var tab in _tabs)
        {
            tab.ApplyBackgroundMode();
            tab.RearmTimers();
            _ = tab.ApplyNetworkLimitAsync();
        }
        _gx?.Reconfigure();
    }

    /// <summary>
    /// « Nettoyer le cache à la fermeture » (GX Cleaner) : la fermeture attend la fin du nettoyage.
    /// Renvoie true si la fermeture doit être annulée pour l'instant.
    /// </summary>
    bool CleanCacheBeforeClosing()
    {
        if (!App.Settings.CleanCacheOnExit || _cacheCleanedOnExit) return false;
        _cacheCleanedOnExit = true;
        Hide();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.WhenAny(CleanerPanel.CleanCacheOnlyAsync(kinds => ClearEngineData(kinds)), Task.Delay(5000));
            Close();
        });
        return true;
    }
}
