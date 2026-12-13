using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Music Player, comme celui d'Opera GX : on choisit son service de streaming (Spotify, Apple Music,
/// YouTube Music, Deezer, Tidal, SoundCloud), il s'ouvre dans le panneau et continue de jouer pendant qu'on navigue.
/// Les commandes (lecture, titre suivant…) passent par l'API « Media Session » des sites, comme dans Opera.
/// </summary>
public sealed class GxPlayerPanel : DockPanel
{
    public sealed record Service(string Key, string Name, string Url, string Color, string Letter);

    public static readonly Service[] Services =
    {
        new("spotify", "Spotify", "https://open.spotify.com/", "#1DB954", "S"),
        new("apple", "Apple Music", "https://music.apple.com/", "#FA243C", "♪"),
        new("youtube", "YouTube Music", "https://music.youtube.com/", "#FF0033", "▶"),
        new("deezer", "Deezer", "https://www.deezer.com/", "#A238FF", "D"),
        new("tidal", "Tidal", "https://listen.tidal.com/", "#2A2A2A", "T"),
        new("soundcloud", "SoundCloud", "https://soundcloud.com/", "#FF5500", "☁"),
    };

    public static Service? Find(string key) => Services.FirstOrDefault(s => s.Key == key);

    /// <summary>
    /// Script de page : garde les commandes que le site déclare à Media Session (lecture, pause, suivant…)
    /// pour que Plume puisse les déclencher, et décrit le titre en cours.
    /// </summary>
    const string MediaScript = """
        (() => {
          if (window.__plumeMS) return;
          const handlers = {};
          window.__plumeMS = handlers;
          const ms = navigator.mediaSession;
          if (ms && ms.setActionHandler) {
            const original = ms.setActionHandler.bind(ms);
            ms.setActionHandler = (action, handler) => { handlers[action] = handler; try { return original(action, handler); } catch (e) {} };
          }
          const media = () => { const all = [...document.querySelectorAll('video,audio')]; return all.find(m => !m.paused) || all.find(m => m.currentSrc) || null; };
          window.__plumeCmd = (action) => {
            const h = handlers[action];
            if (h) { try { h({ action }); return true; } catch (e) {} }
            const m = media();
            if (!m) return false;
            if (action === 'play') { m.play(); return true; }
            if (action === 'pause') { m.pause(); return true; }
            return false;
          };
          window.__plumeInfo = () => {
            const md = ms && ms.metadata, m = media();
            let art = '';
            if (md && md.artwork && md.artwork.length) art = md.artwork[md.artwork.length - 1].src || '';
            return JSON.stringify({ t: md ? md.title : '', a: md ? md.artist : '', al: md ? md.album : '', art,
              pos: m ? m.currentTime || 0 : 0, dur: m && isFinite(m.duration) ? m.duration : 0, paused: m ? m.paused : true });
          };
        })();
        """;

    readonly Func<CoreWebView2Environment?> _env;
    readonly Func<CoreWebView2WebResourceRequestedEventArgs, string, bool> _shouldBlock;
    readonly Func<Task<BrowserTab>> _newTab;
    readonly WebPanelView _web = new();
    readonly Grid _body = new();
    readonly UIElement _picker;
    readonly Grid _header;
    readonly Button _serviceButton = new();
    readonly Button _muteButton;

    public WebPanelView Web => _web;
    public bool IsPlaying => _web.Core?.IsDocumentPlayingAudio == true;
    public bool IsStarted => _web.IsCreated;
    public Service? Current => Find(App.Settings.PlayerService);

    /// <summary>Lecture, pause ou titre changés.</summary>
    public event Action? StateChanged;

    public GxPlayerPanel(Func<CoreWebView2Environment?> env, Func<CoreWebView2WebResourceRequestedEventArgs, string, bool> shouldBlock,
                         Func<Task<BrowserTab>> newTab)
    {
        _env = env;
        _shouldBlock = shouldBlock;
        _newTab = newTab;
        SetResourceReference(BackgroundProperty, "BgPanel");

        _muteButton = Ui.IconButton("I_Volume", "Couper le son", (_, _) => ToggleMute(), 30);
        _header = BuildHeader();
        DockPanel.SetDock(_header, Dock.Top);
        Children.Add(_header);

        _picker = BuildPicker();
        _body.Children.Add(_picker);
        _body.Children.Add(_web);
        Children.Add(_body);

        _web.AudioChanged += () => { UpdateHeader(); StateChanged?.Invoke(); };
        UpdateHeader();
    }

    // ───────── En-tête : service (menu déroulant), navigation, son, arrêt ─────────

    Grid BuildHeader()
    {
        _serviceButton.SetResourceReference(StyleProperty, "FlatButton");
        _serviceButton.Height = 32;
        _serviceButton.Width = double.NaN;
        _serviceButton.Padding = new Thickness(6, 0, 8, 0);
        _serviceButton.ToolTip = "Changer de service";
        _serviceButton.Click += (_, _) => ShowServiceMenu();

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Ui.IconButton("I_Back", "Page précédente", (_, _) => { if (_web.Core?.CanGoBack == true) _web.Core.GoBack(); }, 30));
        right.Children.Add(Ui.IconButton("I_Reload", "Recharger", (_, _) => _web.Core?.Reload(), 30));
        right.Children.Add(_muteButton);
        right.Children.Add(Ui.IconButton("I_Power", "Arrêter le lecteur (libère la mémoire)", (_, _) => Stop(), 30));

        var header = new Grid { Height = 44, Margin = new Thickness(6, 0, 6, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _serviceButton.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(_serviceButton);
        Grid.SetColumn(right, 1);
        header.Children.Add(right);
        return header;
    }

    public static Border Badge(Service service, double size)
    {
        var text = new TextBlock
        {
            Text = service.Letter, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = size * 0.5,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), Child = text, ClipToBounds = true,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(service.Color)),
        };
        ServiceIcons.Apply(badge, service.Url); // vrai logo du service, dès qu'il est disponible
        return badge;
    }

    void ShowServiceMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _serviceButton, Placement = PlacementMode.Bottom };
        foreach (var service in Services)
        {
            var s = service;
            var badge = Badge(s, 18);
            var item = new MenuItem { Header = s.Name, Icon = badge, IsCheckable = false, FontWeight = s == Current ? FontWeights.Bold : FontWeights.Normal };
            item.Click += (_, _) => _ = SelectAsync(s.Key);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var choose = new MenuItem { Header = "Écran de choix du service" };
        choose.Click += (_, _) => { Stop(); App.Settings.PlayerService = ""; App.Settings.Save(); UpdateHeader(); };
        menu.Items.Add(choose);
        menu.IsOpen = true;
    }

    void UpdateHeader()
    {
        var current = Current;
        bool started = _web.IsCreated && current != null;
        _picker.Visibility = started ? Visibility.Collapsed : Visibility.Visible;
        _web.Visibility = started ? Visibility.Visible : Visibility.Collapsed;
        _header.Visibility = started ? Visibility.Visible : Visibility.Collapsed;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (current != null)
        {
            row.Children.Add(Badge(current, 20));
            var name = Ui.Text(current.Name, 13.5, "TextMain", head: true, weight: FontWeights.SemiBold);
            name.Margin = new Thickness(8, 0, 6, 0);
            row.Children.Add(name);
            row.Children.Add(Ui.Icon("I_ChevronDown", "IcoSm"));
        }
        _serviceButton.Content = row;

        bool muted = _web.Core?.IsMuted == true;
        _muteButton.Content = Ui.Icon(muted ? "I_Mute" : "I_Volume", "IcoSm");
        _muteButton.ToolTip = muted ? "Rétablir le son" : "Couper le son";
    }

    // ───────── Écran de choix (comme l'accueil du Music Player d'Opera GX) ─────────

    UIElement BuildPicker()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 20, 26, 20), MaxWidth = 420 };

        var ring = new Border { Width = 96, Height = 96, CornerRadius = new CornerRadius(48), BorderThickness = new Thickness(3), Margin = new Thickness(0, 0, 0, 18) };
        ring.SetResourceReference(Border.BorderBrushProperty, "Accent");
        ring.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        var note = Ui.Icon("I_Music", "IcoLg");
        note.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        ring.Child = note;
        stack.Children.Add(ring);

        var title = Ui.Text("MUSIC PLAYER", 20, "TextMain", head: true, weight: FontWeights.Bold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(title);
        var sub = Ui.Text("Choisis ton service de streaming", 13, "TextDim");
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        sub.Margin = new Thickness(0, 6, 0, 18);
        stack.Children.Add(sub);

        var grid = new UniformGrid { Columns = 2 };
        foreach (var service in Services)
        {
            var s = service;
            var label = Ui.Text(s.Name, 13, "TextMain", head: true, weight: FontWeights.SemiBold);
            label.Margin = new Thickness(10, 0, 0, 0);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(Badge(s, 26));
            content.Children.Add(label);
            var button = new Button { Content = content, Height = 48, Margin = new Thickness(4), Padding = new Thickness(12, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
            button.SetResourceReference(StyleProperty, "GhostButton");
            button.Click += (_, _) => _ = SelectAsync(s.Key);
            grid.Children.Add(button);
        }
        stack.Children.Add(grid);

        var hint = Ui.Text("Connecte-toi une fois : tu restes connecté. Le lecteur se met en pause quand une vidéo joue dans un onglet, puis reprend.", 11.5, "TextDim");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.TextAlignment = TextAlignment.Center;
        hint.Margin = new Thickness(0, 16, 0, 0);
        stack.Children.Add(hint);

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
    }

    // ───────── Lecture ─────────

    /// <summary>Ouvre le service choisi (ou le recharge s'il change).</summary>
    public async Task SelectAsync(string key)
    {
        var service = Find(key);
        if (service == null) return;
        bool changed = App.Settings.PlayerService != key;
        App.Settings.PlayerService = key;
        App.Settings.Save();
        if (_web.IsCreated)
        {
            if (changed) _web.Navigate(service.Url);
        }
        else await StartAsync();
        UpdateHeader();
    }

    /// <summary>Crée la page du service mémorisé, si un service a été choisi.</summary>
    public async Task StartAsync()
    {
        var service = Current;
        var env = _env();
        if (service == null || env == null || _web.IsCreated) { UpdateHeader(); return; }
        await _web.EnsureAsync(env, service.Url, _shouldBlock, _newTab, MediaScript, youTubeAdBlock: service.Key == "youtube");
        if (_web.Core is { } core) core.IsMutedChanged += (_, _) => UpdateHeader();
        UpdateHeader();
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        _web.Close();
        UpdateHeader();
        StateChanged?.Invoke();
    }

    void ToggleMute()
    {
        if (_web.Core is { } core) core.IsMuted = !core.IsMuted;
        UpdateHeader();
    }

    async Task<bool> CommandAsync(string action)
    {
        if (_web.Core is not { } core) return false;
        try { return (await core.ExecuteScriptAsync($"window.__plumeCmd && window.__plumeCmd('{action}')")) == "true"; }
        catch { return false; }
    }

    public async Task PlayPauseAsync()
    {
        if (!_web.IsCreated) { await StartAsync(); return; }
        await CommandAsync(IsPlaying ? "pause" : "play");
        await Task.Delay(300);
        StateChanged?.Invoke();
    }

    public Task PauseAsync() => CommandAsync("pause");
    public Task PlayAsync() => CommandAsync("play");

    public async Task NextAsync() { await CommandAsync("nexttrack"); await Task.Delay(600); StateChanged?.Invoke(); }
    public async Task PreviousAsync() { await CommandAsync("previoustrack"); await Task.Delay(600); StateChanged?.Invoke(); }

    public sealed record TrackInfo(string Title, string Artist, string Album, string Artwork, double Position, double Duration, bool Paused);

    /// <summary>Le titre en cours (d'après Media Session), ou null.</summary>
    public async Task<TrackInfo?> InfoAsync()
    {
        if (_web.Core is not { } core) return null;
        try
        {
            var raw = await core.ExecuteScriptAsync("window.__plumeInfo ? window.__plumeInfo() : ''");
            var json = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrEmpty(json)) return null;
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            double D(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            bool paused = !r.TryGetProperty("paused", out var p) || p.ValueKind != JsonValueKind.False;
            return new TrackInfo(S("t"), S("a"), S("al"), S("art"), D("pos"), D("dur"), paused);
        }
        catch { return null; }
    }

    public Task RefreshYouTubeAsync() => _web.RefreshYouTubeAsync();
    public void ApplyTheme() => _web.ApplyTheme();
}
