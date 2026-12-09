using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Panneau Musique, comme le lecteur d'Opera : YouTube Music, Deezer ou Spotify dans un panneau
/// qui continue de jouer pendant que tu navigues.
/// </summary>
public partial class MainWindow
{
    static readonly Dictionary<string, string> MusicUrls = new()
    {
        ["youtube"] = "https://music.youtube.com/",
        ["deezer"] = "https://www.deezer.com/fr/",
        ["spotify"] = "https://open.spotify.com/",
    };

    WebView2? _music;
    PlumeMusicPanel? _musicPanel;
    bool _musicOpen;
    string? _musicYouTubeScriptId;

    // ───────── Ouvrir / masquer ─────────

    async void MusicButton_Click(object sender, RoutedEventArgs e) => await ToggleMusicPanel();

    async Task ToggleMusicPanel()
    {
        if (_flyouts.TryGetValue("music", out var fly))
        {
            if (fly.IsVisible) { HideMusicPanel(); return; }
            // Le clic sur le bouton vient de ranger la fenêtre (elle a perdu le focus) : on ne la rouvre pas
            if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        }
        await ShowMusicPanel();
    }

    /// <summary>Le lecteur s'ouvre dans une fenêtre flottante, au-dessus de la page (sans la pousser).</summary>
    async Task ShowMusicPanel()
    {
        if (_fullscreen) return;
        _musicOpen = true;
        ShowFlyout("music");
        UpdateMusicHeader();
        UpdateMusicIndicator();

        // Le lecteur web n'est créé que si on l'ouvre : la bibliothèque Plume Music n'en a pas besoin
        if (_musicPanel?.WebMode == true) await EnsureWebMusicAsync();
    }

    async Task EnsureWebMusicAsync()
    {
        if (_music == null) await StartMusic();
    }

    /// <summary>Range la fenêtre. La musique continue de jouer.</summary>
    void HideMusicPanel()
    {
        _musicOpen = false;
        if (_flyouts.TryGetValue("music", out var fly) && fly.IsVisible) fly.Hide();
        UpdateMusicIndicator();
    }

    // ───────── Lecteur ─────────

    async Task StartMusic()
    {
        if (_env == null) return;

        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        _music = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B) };
        MusicHost.Children.Add(_music);

        try { await _music.EnsureCoreWebView2Async(_env); }
        catch { StopMusic(); return; }

        var core = _music.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;

        // Pubs audio et vidéo de YouTube Music
        _musicYouTubeScriptId = await YouTubeAdBlock.RegisterAsync(core, null);

        // Filtre : pubs bloquées, et images bloquées en mode Éco
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (ShouldBlockInMusic(e, core.Source))
                e.Response = _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
        };

        // L'icône ♪ de la barre d'outils s'allume quand la musique joue
        core.IsDocumentPlayingAudioChanged += (_, _) => UpdateMusicIndicator();
        core.IsMutedChanged += (_, _) => UpdateMusicHeader();

        // Les liens ou fenêtres de connexion s'ouvrent dans un onglet normal
        core.NewWindowRequested += async (_, e) =>
        {
            // Pop-up ouverte par un script sans clic : bloquée, comme dans les onglets
            if (!e.IsUserInitiated) { e.Handled = true; return; }
            var deferral = e.GetDeferral();
            try
            {
                var tab = await NewTab(null);
                if (tab.IsReady) e.NewWindow = tab.WebView.CoreWebView2;
                else e.Handled = true;
            }
            finally { deferral.Complete(); }
        };

        core.Navigate(CurrentMusicUrl());
    }

    static bool ShouldBlockInMusic(CoreWebView2WebResourceRequestedEventArgs e, string pageUrl)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return false;

        // On ne bloque jamais la page du service elle-même
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document &&
            Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) && page.Host == uri.Host)
            return false;

        if (App.Settings.AdBlock &&
            AdBlocker.ShouldBlock(e.Request.Uri, uri.Host, TryHostOf(pageUrl), e.ResourceContext)) return true;

        // Mode Éco : pas de pochettes ni de miniatures (le son, lui, passe toujours)
        if (App.Settings.MusicDataSaver && e.ResourceContext == CoreWebView2WebResourceContext.Image) return true;

        return false;
    }

    /// <summary>Ferme complètement le lecteur : plus de son, plus de mémoire utilisée.</summary>
    void StopMusic()
    {
        MusicHost.Children.Clear();
        _music?.Dispose();
        _music = null;
        _musicYouTubeScriptId = null;
        HideMusicPanel();
        UpdateMusicIndicator();
    }

    void StopMusic_Click(object sender, RoutedEventArgs e) => StopMusic();

    static string CurrentMusicUrl() =>
        MusicUrls.TryGetValue(App.Settings.MusicService, out var url) ? url : MusicUrls["youtube"];

    // ───────── Boutons du panneau ─────────

    void YtMusicButton_Click(object sender, RoutedEventArgs e) => SwitchMusicService("youtube");
    void DeezerButton_Click(object sender, RoutedEventArgs e) => SwitchMusicService("deezer");
    void SpotifyButton_Click(object sender, RoutedEventArgs e) => SwitchMusicService("spotify");

    internal void SwitchMusicService(string key)
    {
        if (App.Settings.MusicService == key && _music != null) return;
        App.Settings.MusicService = key;
        App.Settings.Save();
        _music?.CoreWebView2?.Navigate(CurrentMusicUrl());
        UpdateMusicHeader();
    }

    void EcoButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.MusicDataSaver = !App.Settings.MusicDataSaver;
        App.Settings.Save();
        UpdateMusicHeader();
        // Recharger pendant la lecture couperait la musique : le réglage s'applique
        // aux prochaines images chargées, ou au prochain changement de page.
    }

    void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        var core = _music?.CoreWebView2;
        if (core != null) core.IsMuted = !core.IsMuted;
        UpdateMusicHeader();
    }

    internal void UpdateMusicHeader()
    {
        // Le service choisi est mis en avant (un réglage inconnu retombe sur YouTube Music)
        var current = MusicUrls.ContainsKey(App.Settings.MusicService) ? App.Settings.MusicService : "youtube";
        foreach (var (button, key) in new[] { (YtMusicButton, "youtube"), (DeezerButton, "deezer"), (SpotifyButton, "spotify") })
        {
            bool on = key == current;
            button.Opacity = on ? 1 : 0.5;
            button.SetResourceReference(ForegroundProperty, on ? "Accent" : "TextMain");
        }

        bool eco = App.Settings.MusicDataSaver;
        EcoText.Text = eco ? "Éco ✓" : "Éco";
        EcoButton.SetResourceReference(ForegroundProperty, eco ? "Accent" : "TextDim");
        EcoButton.ToolTip = eco
            ? "Économie de données activée : les images ne sont pas chargées"
            : "Économie de données désactivée";

        bool muted = _music?.CoreWebView2?.IsMuted == true;
        MuteButton.Content = muted ? "" : "";
        MuteButton.ToolTip = muted ? "Rétablir le son" : "Couper le son";
    }

    void UpdateMusicIndicator()
    {
        bool playing = _music?.CoreWebView2?.IsDocumentPlayingAudio == true || _musicPanel?.IsPlaying == true;
        // Barre d'accent sur l'icône : panneau ouvert ou musique en cours
        MusicIcon.SetResourceReference(TextBlock.ForegroundProperty, _musicOpen || playing ? "Accent" : "TextDim");
        MusicLabel.Text = playing ? "Musique en cours" : "Musique";
        MusicButton.ToolTip = playing ? "Musique en cours (Ctrl+Maj+M)" : "Musique (Ctrl+Maj+M)";
    }

    static string? TryHostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;
}
