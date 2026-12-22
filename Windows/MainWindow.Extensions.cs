using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>
/// Extensions : ce que ExtensionHost demande à la fenêtre (onglets), et le bouton Extensions de la barre
/// d'outils (pièce de puzzle) qui ouvre leurs fenêtres d'action, comme dans Opera GX et Chrome.
/// </summary>
public partial class MainWindow
{
    Button? _extButton;
    readonly Grid _extLayer = new() { Width = 4, Height = 4, Opacity = 0, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

    internal UIElement? ExtToolbarButton => _extButton;
    // Onglets privés : jamais montrés aux extensions, comme Chrome sans l'autorisation « navigation privée »
    internal IEnumerable<BrowserTab> ExtTabs() => _tabs.Where(t => !t.IsPrivate).ToList();
    internal BrowserTab? ExtActiveTab() => _active is { IsPrivate: false } ? _active : null;
    internal BrowserTab? ExtFindTab(int id) => _tabs.FirstOrDefault(t => t.ExtId == id && !t.IsPrivate);
    internal int ExtIndex(BrowserTab t) => _tabs.IndexOf(t);
    internal void ExtSelect(BrowserTab t) => Select(t);
    internal void ExtClose(BrowserTab t) => CloseTab(t);
    internal Task<BrowserTab> ExtCreateTab(string? url, bool active) => NewTab(url ?? SpeedDialUrl(), activate: active);
    internal void ExtMoveTab(BrowserTab t, int index) => MoveTab(t, Math.Clamp(index, 0, Math.Max(0, _tabs.Count - 1)));
    internal DownloadManager ExtDownloads => _downloads;
    /// <summary>Banc de test : commandes de la fenêtre.</summary>
    internal SettingsWindow? SelfTestSettings => _settingsWindow;
    internal void SelfTestOpenSettings() => OpenSettings();
    internal void SelfTestExtensionsPanel(bool show) { if (show) ShowExtensionsPanel(); else if (_extPanel != null) _extPanel.IsOpen = false; }
    internal FrameworkElement? SelfTestExtensionsPanelCard => _extPanel is { IsOpen: true } ? _extPanel.Child as FrameworkElement : null;
    internal Task<BrowserTab> SelfTestNewTab(string url, bool isPrivate) => NewTab(url, isPrivate: isPrivate);

    /// <summary>Appelé une fois la fenêtre prête : pages d'arrière-plan des extensions et bouton de la barre.</summary>
    void InitExtensions()
    {
        // Les pages d'arrière-plan vivent dans un coin invisible de la fenêtre (le moteur a besoin de les afficher)
        if (RootBorder.Child is Grid root && !root.Children.Contains(_extLayer))
        {
            Grid.SetRowSpan(_extLayer, 99);
            Grid.SetColumnSpan(_extLayer, 99);
            Panel.SetZIndex(_extLayer, -1);
            root.Children.Add(_extLayer);
        }
        AddExtensionsButton();
        // Un peu après l'ouverture : la première page passe avant
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => { timer.Stop(); ExtensionHost.Start(this, _extLayer); };
        timer.Start();
    }

    void AddExtensionsButton()
    {
        if (_extButton != null || MenuButton.Parent is not Panel tools) return;
        var icon = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("G_Extensions") };
        icon.SetResourceReference(StyleProperty, "IcoGx");
        icon.LayoutTransform = new ScaleTransform(0.85, 0.85);
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextMain");
        _extButton = new Button { Content = icon, ToolTip = "Extensions" };
        _extButton.SetResourceReference(StyleProperty, "ToolButton");
        _extButton.Click += (_, _) => ShowExtensionsPanel();
        // Juste avant la capture d'écran, comme le bouton Extensions d'Opera GX
        var snap = tools.Children.OfType<Button>().FirstOrDefault(b => b.Content is System.Windows.Shapes.Path p && p.Data == TryFindResource("G_Snap"));
        tools.Children.Insert(snap != null ? tools.Children.IndexOf(snap) : 0, _extButton);
        void Show() => _extButton.Visibility = ChromeExtensions.Installed.Any(e => e.Enabled) ? Visibility.Visible : Visibility.Collapsed;
        ChromeExtensions.Changed += () => Dispatcher.BeginInvoke(new Action(() => { Show(); RefreshPinnedExtensions(); }));
        // Badges (uBO les change à chaque requête bloquée) : regroupés, au plus ~3 fois par seconde
        var pinTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        pinTimer.Tick += (_, _) => { pinTimer.Stop(); RefreshPinnedExtensions(); };
        ExtensionHost.ActionChanged += () => Dispatcher.BeginInvoke(new Action(() => { if (!pinTimer.IsEnabled) pinTimer.Start(); }));
        Show();
        RefreshPinnedExtensions();
    }

    void ShowExtensionsMenu()
    {
        if (_extButton == null) return;
        var menu = new ContextMenu { PlacementTarget = _extButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var ext in ChromeExtensions.Installed.Where(e => e.Enabled))
        {
            var e = ext;
            var badge = ExtensionHost.Badge(e.Id);
            var item = new MenuItem { Header = e.Name + (badge != "" ? $"   [{badge}]" : ""), ToolTip = e.Support, IsEnabled = ExtensionHost.ActionEnabled(e.Id) };
            // Icône posée par l'extension (action.setIcon), sinon celle du manifeste
            if (ExtensionHost.ActionIcon(e.Id) is { } custom) item.Icon = new Image { Source = custom, Width = 16, Height = 16 };
            else if (e.IconPath != null)
            {
                try { item.Icon = new Image { Source = Ui.LoadImageUnlocked(e.IconPath), Width = 16, Height = 16 }; } catch { }
            }
            item.Click += (_, _) => ExtensionHost.OpenAction(e, _extButton);
            menu.Items.Add(item);
            if (e.Options != null)
            {
                var opt = new MenuItem { Header = "    Options de " + e.Name };
                opt.Click += (_, _) => ExtensionHost.OpenOptions(e);
                menu.Items.Add(opt);
            }
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Gérer les extensions" };
        manage.Click += (_, _) => OpenExtensionsPage();
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }
}
