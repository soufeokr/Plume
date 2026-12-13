using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Music Player, comme dans Opera GX : un panneau de la barre latérale avec le service de streaming de ton choix,
/// des commandes qui apparaissent au survol de l'icône, et une pause automatique quand un onglet joue du son.
/// </summary>
public partial class MainWindow
{
    GxPlayerPanel? _player;
    bool _musicOpen;

    /// <summary>Page du lecteur (utilisée pour le thème et le profil).</summary>
    WebView2? _music => _player?.Web.View;

    GxPlayerPanel Player()
    {
        if (_player != null) return _player;
        _player = new GxPlayerPanel(() => _env, ShouldBlockInMusic, () => NewTab(null));
        _player.StateChanged += () =>
        {
            UpdateMusicIndicator();
            UpdateMediaKeys();
            if (_controlsPopup?.IsOpen == true) _ = RefreshControlsAsync();
        };
        return _player;
    }

    // ───────── Ouvrir / masquer ─────────

    async void MusicButton_Click(object sender, RoutedEventArgs e)
    {
        CloseControls();
        await ToggleMusicPanel();
    }

    async Task ToggleMusicPanel()
    {
        if (_flyouts.TryGetValue("music", out var fly))
        {
            if (fly.IsVisible) { HideMusicPanel(); return; }
            if ((DateTime.UtcNow - fly.HiddenAt).TotalMilliseconds < 300) return;
        }
        await ShowMusicPanel();
    }

    async Task ShowMusicPanel()
    {
        if (_fullscreen) return;
        _musicOpen = true;
        ShowFlyout("music");
        UpdateMusicIndicator();
        await Player().StartAsync();
    }

    void HideMusicPanel()
    {
        _musicOpen = false;
        if (_flyouts.TryGetValue("music", out var fly) && fly.IsVisible) fly.Hide();
        UpdateMusicIndicator();
    }

    void StopMusic() => _player?.Stop();

    internal void SwitchMusicService(string key)
    {
        if (_player?.IsStarted == true) { _ = _player.SelectAsync(key); return; }
        App.Settings.PlayerService = key; // ouvert au prochain clic sur ♪
        App.Settings.Save();
    }

    internal void UpdateMusicHeader() { }

    static bool ShouldBlockInMusic(CoreWebView2WebResourceRequestedEventArgs e, string pageUrl)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return false;
        // On ne bloque jamais la page du service elle-même
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document &&
            Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) && page.Host == uri.Host)
            return false;
        return App.Settings.AdBlock && AdBlocker.ShouldBlock(e.Request.Uri, uri.Host, TryHostOf(pageUrl), e.ResourceContext);
    }

    void UpdateMusicIndicator()
    {
        bool playing = _player?.IsPlaying == true;
        MusicIcon.SetResourceReference(TextBlock.ForegroundProperty, _musicOpen || playing ? "Accent" : "TextDim");
        MusicLabel.Text = playing ? "Music Player · en cours" : "Music Player";
        MusicButton.ToolTip = null; // les commandes apparaissent au survol
    }

    static string? TryHostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    // ───────── Pause automatique quand un onglet joue du son ─────────

    DispatcherTimer? _autoPauseTimer;
    bool _autoPaused, _otherAudioBefore;
    DateTime _quietSince = DateTime.MaxValue;

    void StartAutoPause()
    {
        if (_autoPauseTimer != null) return;
        _autoPauseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _autoPauseTimer.Tick += async (_, _) =>
        {
            if (_player == null || !_player.IsStarted || !App.Settings.PlayerAutoPause) { _autoPaused = false; return; }
            bool otherAudio = _tabs.Any(t => t.IsPlayingAudio);
            if (otherAudio && !_otherAudioBefore && _player.IsPlaying)
            {
                await _player.PauseAsync();
                _autoPaused = true;
            }
            if (otherAudio) _quietSince = DateTime.MaxValue;
            else if (_autoPaused)
            {
                if (_quietSince == DateTime.MaxValue) _quietSince = DateTime.UtcNow;
                if ((DateTime.UtcNow - _quietSince).TotalSeconds >= 2)
                {
                    _autoPaused = false;
                    _quietSince = DateTime.MaxValue;
                    if (!_player.IsPlaying) await _player.PlayAsync();
                }
            }
            _otherAudioBefore = otherAudio;
        };
        _autoPauseTimer.Start();
    }

    // ───────── Commandes au survol de l'icône (popout d'Opera GX) ─────────

    Popup? _controlsPopup;
    DispatcherTimer? _hoverTimer;
    DispatcherTimer? _controlsTimer;
    Image? _ctlArt;
    TextBlock? _ctlTitle, _ctlArtist, _ctlService;
    Button? _ctlPlay;
    ProgressBar? _ctlProgress;
    string _ctlArtUrl = "";
    static readonly HttpClient ArtHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    void InitMusicHover()
    {
        StartAutoPause();
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (MusicButton.IsMouseOver && _player?.IsStarted == true && !_musicOpen) OpenControls();
        };
        MusicButton.MouseEnter += (_, _) => _hoverTimer.Start();
        MusicButton.MouseLeave += (_, _) => { _hoverTimer.Stop(); CloseControlsSoon(); };
    }

    void OpenControls()
    {
        if (_controlsPopup == null) BuildControls();
        _controlsPopup!.IsOpen = true;
        _ = RefreshControlsAsync();
        _controlsTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _controlsTimer.Tick -= ControlsTick;
        _controlsTimer.Tick += ControlsTick;
        _controlsTimer.Start();
    }

    void ControlsTick(object? sender, EventArgs e)
    {
        if (_controlsPopup?.IsOpen != true) { _controlsTimer?.Stop(); return; }
        _ = RefreshControlsAsync();
    }

    async void CloseControlsSoon()
    {
        await Task.Delay(400);
        if (_controlsPopup?.Child is FrameworkElement child && (child.IsMouseOver || MusicButton.IsMouseOver)) return;
        CloseControls();
    }

    void CloseControls()
    {
        if (_controlsPopup != null) _controlsPopup.IsOpen = false;
        _controlsTimer?.Stop();
    }

    void BuildControls()
    {
        _ctlArt = new Image { Stretch = Stretch.UniformToFill };
        var art = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = _ctlArt, Margin = new Thickness(0, 0, 12, 0) };
        art.SetResourceReference(Border.BackgroundProperty, "BgInput");
        _ctlTitle = Ui.Text("", 13.5, "TextMain", head: true, weight: FontWeights.SemiBold);
        _ctlArtist = Ui.Text("", 12, "TextDim");
        _ctlService = Ui.Text("", 11, "Accent", head: true, weight: FontWeights.SemiBold);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 190 };
        texts.Children.Add(_ctlService);
        texts.Children.Add(_ctlTitle);
        texts.Children.Add(_ctlArtist);

        _ctlPlay = new Button { Width = 40, Height = 40, ToolTip = "Lecture / pause" };
        _ctlPlay.SetResourceReference(StyleProperty, "MusicPlayButton");
        _ctlPlay.Click += async (_, _) => { if (_player != null) await _player.PlayPauseAsync(); };
        var prev = Ui.IconButton("I_Prev", "Précédent", async (_, _) => { if (_player != null) await _player.PreviousAsync(); }, 34);
        var next = Ui.IconButton("I_Next", "Suivant", async (_, _) => { if (_player != null) await _player.NextAsync(); }, 34);
        var open = Ui.IconButton("I_Max", "Ouvrir le Music Player", async (_, _) => { CloseControls(); await ShowMusicPanel(); }, 30);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(prev);
        _ctlPlay.Margin = new Thickness(10, 0, 10, 0);
        buttons.Children.Add(_ctlPlay);
        buttons.Children.Add(next);

        _ctlProgress = new ProgressBar { Maximum = 1, Height = 3, Margin = new Thickness(0, 12, 0, 0) };
        _ctlProgress.SetResourceReference(StyleProperty, "GxProgress");

        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(art);
        top.Children.Add(texts);
        var head = new Grid();
        head.Children.Add(top);
        open.HorizontalAlignment = HorizontalAlignment.Right;
        open.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(open);

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(buttons);
        stack.Children.Add(_ctlProgress);

        var card = new Border { Child = stack, Padding = new Thickness(14), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Width = 310 };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.MouseLeave += (_, _) => CloseControlsSoon();

        _controlsPopup = new Popup
        {
            Child = card, AllowsTransparency = true, PlacementTarget = MusicButton, Placement = PlacementMode.Right,
            HorizontalOffset = 8, StaysOpen = true, PopupAnimation = PopupAnimation.Fade,
        };
    }

    async Task RefreshControlsAsync()
    {
        if (_player == null || _ctlTitle == null) return;
        var info = await _player.InfoAsync();
        _ctlService!.Text = (_player.Current?.Name ?? "Music Player").ToUpperInvariant();
        _ctlTitle.Text = string.IsNullOrEmpty(info?.Title) ? "Rien en cours" : info!.Title;
        _ctlArtist!.Text = info?.Artist ?? "";
        bool playing = _player.IsPlaying;
        _ctlPlay!.Content = Ui.Icon(playing ? "I_Pause" : "I_Play", "Ico");
        _ctlProgress!.Value = info != null && info.Duration > 0 ? Math.Clamp(info.Position / info.Duration, 0, 1) : 0;

        var url = info?.Artwork ?? "";
        if (url == _ctlArtUrl) return;
        _ctlArtUrl = url;
        _ctlArt!.Source = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            var bytes = await ArtHttp.GetByteArrayAsync(uri);
            if (_ctlArtUrl != url) return;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 128;
            image.StreamSource = new System.IO.MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            _ctlArt.Source = image;
        }
        catch { }
    }
}
