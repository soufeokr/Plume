using System.Windows;
using System.Windows.Controls;

namespace Plume;

/// <summary>
/// Les fenêtres flottantes (Musique, Téléchargements, GX Cleaner, GX Control).
/// Elles s'affichent au-dessus de la page, sans la pousser ni la redimensionner.
/// </summary>
public partial class MainWindow
{
    readonly Dictionary<string, FlyoutWindow> _flyouts = new();
    MusicPanel? _music;

    void MusicButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("music");
    void DownloadsButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("downloads");
    void CleanerButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("cleaner");
    void ControlButton_Click(object sender, RoutedEventArgs e) => ToggleFlyout("control");

    Button? ButtonFor(string key) => key switch
    {
        "music" => MusicButton,
        "downloads" => DownloadsButton,
        "cleaner" => CleanerButton,
        "control" => ControlButton,
        _ => null,
    };

    FlyoutWindow GetFlyout(string key)
    {
        if (_flyouts.TryGetValue(key, out var existing)) return existing;

        FlyoutWindow fly;
        switch (key)
        {
            case "music":
                _music = new MusicPanel(() => _env, () => NewTab(null));
                _music.PlayingChanged += UpdateMusicIndicator;
                _music.StopRequested += () => _flyouts["music"].Hide();
                fly = new FlyoutWindow(this, "Musique", "I_Music", _music, 400, 660);
                break;
            case "downloads":
                fly = new FlyoutWindow(this, "Téléchargements", "I_Download", new DownloadsPanel(_downloads), 400, 520);
                break;
            case "cleaner":
                fly = new FlyoutWindow(this, "GX Cleaner", "I_Broom",
                    new CleanerPanel(CurrentProfile, FreeBackgroundTabs, _downloads.ClearFinished), 360, 600);
                break;
            default:
                fly = new FlyoutWindow(this, "GX Control", "I_Gauge",
                    new ControlPanel(_gx!, ReapplyGxSettings, FreeTab, t => CloseTab(t)), 380, 700);
                break;
        }

        // Le bouton de la barre latérale s'allume quand sa fenêtre est ouverte
        fly.VisibilityChangedTo += visible =>
        {
            var button = ButtonFor(key);
            if (button != null) button.Tag = visible ? "on" : null;
        };
        _flyouts[key] = fly;
        return fly;
    }

    void ToggleFlyout(string key)
    {
        if (_fullscreen) return;
        var fly = GetFlyout(key);
        if (fly.IsVisible) { fly.Hide(); return; }
        // Le clic sur le bouton vient de ranger la fenêtre (elle perd le focus) : on ne la rouvre pas aussitôt
        if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        ShowFlyout(key);
    }

    void ShowFlyout(string key)
    {
        if (_fullscreen || !IsVisible) return;
        var fly = GetFlyout(key);
        foreach (var other in _flyouts.Values)
            if (other != fly && other.IsVisible && !other.IsPinned) other.Hide();

        fly.PlaceOver(WebHost);
        if (!fly.IsVisible) fly.Show();
        fly.Activate();

        // Le lecteur n'est créé qu'à la première ouverture : aucune donnée consommée avant
        if (key == "music" && _music != null) _ = _music.EnsureStartedAsync();
    }

    /// <summary>
    /// Affiche une fenêtre sans lui donner le focus (un téléchargement démarre : on ne vole pas la saisie).
    /// Elle se range seule après quelques secondes si on n'y touche pas.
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
    void Window_MovedOrResized(object? sender, EventArgs e)
    {
        foreach (var fly in _flyouts.Values)
            if (fly.IsVisible && fly.IsPinned) fly.PlaceOver(WebHost);
    }

    void UpdateMusicIndicator() =>
        MusicDot.Visibility = _music?.IsPlaying == true ? Visibility.Visible : Visibility.Collapsed;

    void UpdateDownloadsIndicator()
    {
        bool active = _downloads.ActiveCount > 0;
        DownloadDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        DownloadsButton.ToolTip = active
            ? $"Téléchargements : {_downloads.OverallProgress:P0} (Ctrl+J)"
            : "Téléchargements (Ctrl+J)";
    }

    /// <summary>Applique les réglages de GX Control à tous les onglets déjà ouverts.</summary>
    public void ReapplyGxSettings()
    {
        foreach (var tab in _tabs)
        {
            tab.ApplyBackgroundMode();
            _ = tab.ApplyNetworkLimitAsync();
        }
        _gx?.Reconfigure();
    }
}
