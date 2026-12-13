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
    readonly DownloadManager _downloads = new();
    GxEngine? _gx;
    bool _cacheCleanedOnExit;

    void InitGx()
    {
        _gx = new GxEngine(() => _env, () => _tabs, FreeTab);
        _gx.Reconfigure();
        _downloads.Changed += UpdateDownloadsIndicator;
        _downloads.Started += _ => PeekFlyout("downloads");
        LocationChanged += (_, _) => FollowPinnedFlyouts();
        SizeChanged += (_, _) => FollowPinnedFlyouts();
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
                // L'ancien lecteur web (défini dans MainWindow.xaml) quitte sa place cachée : il devient
                // l'onglet « Lecteur web » de Plume Music
                MusicParking.Child = null;
                // Cookies de la session web de Plume (celle où tu es connecté aux sites de musique), lus à la demande
                MusicCookies.Source = url => Dispatcher.InvokeAsync(async () =>
                {
                    var core = _music?.CoreWebView2
                        ?? _tabs.Where(t => !t.IsPrivate).Select(t => t.WebView.CoreWebView2).FirstOrDefault(c => c != null);
                    if (core == null) return (IReadOnlyList<(string Name, string Value)>)Array.Empty<(string Name, string Value)>();
                    var cookies = await core.CookieManager.GetCookiesAsync(url);
                    return (IReadOnlyList<(string Name, string Value)>)cookies.Select(c => (c.Name, c.Value)).ToList();
                }).Task.Unwrap();
                _musicPanel = new PlumeMusicPanel(MusicPanel, url => _ = NewTab(url), () => _ = ShowMusicPanel());
                _musicPanel.WebModeChanged += web => { if (web) _ = EnsureWebMusicAsync(); };
                _musicPanel.PlayingChanged += UpdateMusicIndicator;
                _musicPanel.PlayingChanged += UpdateMediaKeys;
                fly = new FlyoutWindow(this, "Plume Music", "I_Music", _musicPanel,
                    Math.Max(380, App.Settings.MusicWinWidth), Math.Max(500, App.Settings.MusicWinHeight), resizable: true);
                break;
            case "downloads":
                fly = new FlyoutWindow(this, "Téléchargements", "I_Download", new DownloadsPanel(_downloads), 400, 520);
                break;
            case "cleaner":
                fly = new FlyoutWindow(this, "GX Cleaner", "I_Broom",
                    new CleanerPanel(() => MainProfile, FreeBackgroundTabs, _downloads.ClearFinished,
                        () => _downloads.Items.Sum(i => i.Received)), 400, 760, resizable: true);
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
            var icon = key switch { "downloads" => DownloadsIcon, "cleaner" => CleanerIcon, _ => ControlIcon };
            icon.SetResourceReference(TextBlock.ForegroundProperty, visible ? "Accent" : "TextDim");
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
        foreach (var other in _flyouts.Values)
            if (other != fly && other.IsVisible && !other.IsPinned) other.Hide();

        fly.PlaceOver(WebHost);
        if (!fly.IsVisible) fly.Show();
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
            if (fly.IsVisible && fly.IsPinned) fly.PlaceOver(WebHost);
    }

    // ───────── Téléchargements ─────────

    void UpdateDownloadsIndicator()
    {
        bool active = _downloads.ActiveCount > 0;
        DownloadsLabel.Text = active ? $"Téléchargements ({_downloads.OverallProgress:P0})" : "Téléchargements";
        if (!(_flyouts.TryGetValue("downloads", out var fly) && fly.IsVisible))
            DownloadsIcon.SetResourceReference(TextBlock.ForegroundProperty, active ? "Accent" : "TextDim");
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
        var profile = MainProfile;
        if (profile == null) return false;
        _cacheCleanedOnExit = true;
        Hide();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.WhenAny(CleanerPanel.CleanCacheOnlyAsync(profile), Task.Delay(5000));
            Close();
        });
        return true;
    }
}
