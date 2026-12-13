using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using CefSharp;
using CefSharp.DevTools;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Un onglet de Plume Chromium : sa page (créée à la première ouverture, libérable par GX Control)
/// et son en-tête dans la rangée du haut.
/// </summary>
public sealed class CefTab
{
    public ChromiumWebBrowser? Browser { get; private set; }
    public Border Header { get; }
    public string Url { get; private set; }
    public string Title { get; private set; } = "Nouvel onglet";
    public ImageSource? Favicon => _icon.Source;
    public int Blocked { get; set; }
    public bool IsActive { get; private set; }
    public bool IsLoaded => Browser != null;
    public DateTime LastActive { get; private set; } = DateTime.Now;

    readonly TextBlock _title;
    readonly Image _icon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
    readonly Grid _host;
    readonly Action<string> _openTab;
    readonly Action<CefTab> _blocked;
    string _iconHost = "";
    DevToolsClient? _devTools;
    static readonly HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    public event Action<CefTab>? Changed;
    /// <summary>Une page est chargée dans l'onglet (pour l'historique).</summary>
    public event Action<CefTab>? Visited;
    public static Action<string, long>? DownloadUpdated;

    public CefTab(string url, Grid host, Action<CefTab> select, Action<CefTab> close, Action<string> openTab, Action<CefTab> blocked)
    {
        Url = url;
        _host = host;
        _openTab = openTab;
        _blocked = blocked;

        _title = UiKit.Text(Title, 12.5);
        var closeButton = UiKit.Glyph("", "Fermer l'onglet (Ctrl+W)", () => close(this), 22, 9);
        var row = new DockPanel { Margin = new Thickness(10, 0, 4, 0) };
        DockPanel.SetDock(closeButton, Dock.Right);
        row.Children.Add(closeButton);
        row.Children.Add(_icon);
        row.Children.Add(_title);
        Header = new Border
        {
            Width = 210, Height = 32, Margin = new Thickness(2, 4, 2, 4), CornerRadius = new CornerRadius(8),
            Child = row, Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
        };
        WindowChrome.SetIsHitTestVisibleInChrome(Header, true);
        Header.MouseLeftButtonDown += (_, e) => { select(this); e.Handled = true; };
        Header.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) close(this); };
        LoadIcon();
        SetActive(false);
    }

    /// <summary>Crée la page (au premier affichage, ou après avoir été libérée).</summary>
    public void EnsureLoaded()
    {
        if (Browser != null) return;
        var b = new ChromiumWebBrowser { Address = Url };
        b.RequestHandler = new PlumeRequestHandler(_ => Application.Current?.Dispatcher.BeginInvoke(() => _blocked(this)));
        b.LifeSpanHandler = new PlumeLifeSpanHandler(u => Application.Current?.Dispatcher.BeginInvoke(() => _openTab(u)));
        b.DownloadHandler = CefSharp.Fluent.DownloadHandler.UseFolder(Native.DownloadsFolder(),
            (_, _, item, _) => Application.Current?.Dispatcher.BeginInvoke(() => DownloadUpdated?.Invoke(item.FullPath ?? item.SuggestedFileName ?? "", item.IsComplete ? -1 : item.ReceivedBytes)));
        b.TitleChanged += (_, e) => { Title = e.NewValue as string ?? Title; _title.Text = Title; Header.ToolTip = Title; Changed?.Invoke(this); Visited?.Invoke(this); };
        b.AddressChanged += (_, e) => { Url = e.NewValue as string ?? Url; LoadIcon(); Changed?.Invoke(this); };
        b.LoadingStateChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(this));
        b.IsBrowserInitializedChanged += (_, _) => { if (b.IsBrowserInitialized) ApplyNetworkLimit(); };
        b.Visibility = IsActive ? Visibility.Visible : Visibility.Hidden;
        Browser = b;
        _host.Children.Add(b);
    }

    /// <summary>Libère la page (mémoire rendue) ; l'onglet garde son titre et se recharge quand on l'ouvre.</summary>
    public void Unload()
    {
        if (Browser == null || IsActive) return;
        _devTools?.Dispose();
        _devTools = null;
        _host.Children.Remove(Browser);
        Browser.Dispose();
        Browser = null;
        _title.Opacity = 0.6;
        Changed?.Invoke(this);
    }

    public void Dispose()
    {
        _devTools?.Dispose();
        if (Browser != null) { _host.Children.Remove(Browser); Browser.Dispose(); Browser = null; }
    }

    public void SetActive(bool active)
    {
        IsActive = active;
        if (active) { LastActive = DateTime.Now; EnsureLoaded(); _title.Opacity = 1; }
        Header.SetResourceReference(Border.BackgroundProperty, active ? "BgHover" : "BgDeep");
        Header.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : "BgDeep");
        if (Browser != null) Browser.Visibility = active ? Visibility.Visible : Visibility.Hidden;
    }

    public void Navigate(string url)
    {
        Url = url;
        Blocked = 0;
        if (Browser == null) EnsureLoaded();
        else Browser.LoadUrl(url);
    }

    // ───────── Outils de développement (mesures, limiteur de réseau) ─────────

    DevToolsClient? DevTools()
    {
        if (Browser?.IsBrowserInitialized != true) return null;
        return _devTools ??= Browser.GetDevToolsClient();
    }

    public async Task<JsonDocument?> DevToolsAsync(string method, Dictionary<string, object>? parameters = null)
    {
        try
        {
            var client = DevTools();
            if (client == null) return null;
            var response = await client.ExecuteDevToolsMethodAsync(method, parameters);
            return response.Success ? JsonDocument.Parse(response.ResponseAsJsonString) : null;
        }
        catch { return null; }
    }

    bool _perfEnabled;
    double _lastTask; DateTime _lastTaskAt;

    /// <summary>Mémoire JavaScript de la page (octets) et processeur utilisé depuis la dernière mesure (%).</summary>
    public async Task<(long Memory, double Cpu)> MetricsAsync()
    {
        if (Browser == null) return (0, 0);
        if (!_perfEnabled) { await DevToolsAsync("Performance.enable"); _perfEnabled = true; }
        using var doc = await DevToolsAsync("Performance.getMetrics");
        if (doc == null || !doc.RootElement.TryGetProperty("metrics", out var metrics)) return (0, 0);
        double heap = 0, task = 0;
        foreach (var m in metrics.EnumerateArray())
        {
            var name = m.GetProperty("name").GetString();
            var value = m.GetProperty("value").GetDouble();
            if (name == "JSHeapUsedSize") heap = value;
            else if (name == "TaskDuration") task = value;
        }
        double cpu = 0;
        var now = DateTime.UtcNow;
        if (_lastTaskAt != default)
        {
            var elapsed = (now - _lastTaskAt).TotalSeconds;
            if (elapsed > 0) cpu = Math.Clamp((task - _lastTask) / elapsed * 100 / Environment.ProcessorCount, 0, 100);
        }
        _lastTask = task;
        _lastTaskAt = now;
        return ((long)heap, cpu);
    }

    /// <summary>Limiteur de réseau de GX Control (débit maximal de la page).</summary>
    public void ApplyNetworkLimit()
    {
        var s = App.Settings;
        double rate = s.NetworkLimiter ? s.NetworkLimitKBps * 1024.0 : -1;
        _ = DevToolsAsync("Network.enable");
        _ = DevToolsAsync("Network.emulateNetworkConditions", new()
        {
            ["offline"] = false, ["latency"] = 0, ["downloadThroughput"] = rate, ["uploadThroughput"] = rate,
        });
    }

    public Task ClearCacheAsync() => DevToolsAsync("Network.clearBrowserCache");

    // ───────── Icône ─────────

    async void LoadIcon()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Host == "" || uri.Host == _iconHost) return;
        _iconHost = uri.Host;
        var cache = Storage.SiteIconPath(uri.Host);
        try
        {
            byte[] bytes;
            if (File.Exists(cache)) bytes = await File.ReadAllBytesAsync(cache);
            else
            {
                bytes = await IconHttp.GetByteArrayAsync(new Uri(uri, "/favicon.ico"));
                Directory.CreateDirectory(Storage.IconFolder);
                await File.WriteAllBytesAsync(cache, bytes);
            }
            if (_iconHost != uri.Host) return;
            var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            _icon.Source = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            Changed?.Invoke(this);
        }
        catch { }
    }
}

/// <summary>Historique de Plume Chromium (fichier local, jamais envoyé nulle part).</summary>
public static class History
{
    public sealed record Entry(string Url, string Title, DateTime At);

    static string FilePath => Path.Combine(Settings.Folder, "chromium-history.json");
    static List<Entry>? _items;

    public static List<Entry> Items
    {
        get
        {
            if (_items != null) return _items;
            try { _items = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath)) : null; } catch { }
            return _items ??= new();
        }
    }

    public static void Add(string url, string title)
    {
        if (!url.StartsWith("http")) return;
        var items = Items;
        if (items.Count > 0 && items[0].Url == url) { items[0] = items[0] with { Title = title }; return; }
        items.Insert(0, new Entry(url, title, DateTime.Now));
        if (items.Count > 3000) items.RemoveRange(3000, items.Count - 3000);
    }

    public static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items)); } catch { }
    }

    public static void Clear(TimeSpan? since = null)
    {
        if (since == null) Items.Clear();
        else Items.RemoveAll(e => DateTime.Now - e.At <= since);
        Save();
    }
}
