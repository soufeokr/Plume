using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace Plume;

public partial class MainWindow : Window
{
    CoreWebView2Environment? _env;
    readonly List<BrowserTab> _tabs = new();
    BrowserTab? _active;
    List<Favorite> _favs = Storage.LoadFavorites();

    // Onglets fermés, du plus ancien au plus récent (Ctrl+Maj+T)
    readonly List<string> _closedUrls = new();
    const int MaxClosedUrls = 25;

    // Plein écran vidéo
    bool _fullscreen;
    Rect _savedBounds;
    WindowState _savedState;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
    }

    /// <summary>
    /// Fenêtre agrandie : Windows la place sur tout l'écran car elle n'a pas de barre de titre
    /// classique, et la barre des tâches la recouvre. On la limite à la zone de travail.
    /// </summary>
    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg != WM_GETMINMAXINFO || _fullscreen) return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        RECT work = info.rcWork, mon = info.rcMonitor;
        mmi.ptMaxPosition.X = work.Left - mon.Left;
        mmi.ptMaxPosition.Y = work.Top - mon.Top;
        mmi.ptMaxSize.X = work.Right - work.Left;
        mmi.ptMaxSize.Y = work.Bottom - work.Top;
        // Taille minimale (MinWidth / MinHeight) en pixels physiques
        var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var min = toDevice.Transform(new Point(MinWidth, MinHeight));
        mmi.ptMinTrackSize.X = (int)Math.Ceiling(min.X);
        mmi.ptMinTrackSize.Y = (int)Math.Ceiling(min.Y);
        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    // ───────────────────────── Démarrage / fermeture ─────────────────────────

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AdBlocker.Init();
        ApplyThemeVisuals();
        ThemeManager.Changed += OnThemeChanged;
        InitTopTabs();
        InitGxPlus();
        InitTabs();
        InitWorkspaces();
        AddSidebarTools();
        InitMenu();
        RenderSidebarPanels();
        InitMusicHover();
        ShowSplash();
        CheckFakeHistory();
        RenderFavorites();
        UpdateDarkButton();
        // Identité Windows : processus WebView2 rangés sous « Plume » dans le Gestionnaire des tâches
        PackageIdentity.EnsureRegistered();
        ForceDarkItem.IsChecked = App.Settings.ForceDarkAllSites;

        try
        {
            var args = App.Settings.ForceDarkAllSites ? "--enable-features=WebContentsForceDark " : "";
            // uBlock Origin complet et beaucoup d'extensions d'Opera addons sont en « Manifest V2 », qu'Edge retire peu à peu :
            // on lui demande de les tolérer tant qu'il le peut
            args += "--disable-features=ExtensionManifestV2Unsupported,ExtensionManifestV2Disabled ";
            // Vie privée : les sites ne voient pas l'adresse IP du réseau local par WebRTC (les appels vidéo marchent toujours)
            if (App.Settings.WebRtcProtection) args += "--force-webrtc-ip-handling-policy=default_public_interface_only ";
            var options = new CoreWebView2EnvironmentOptions(args)
            {
                EnableTrackingPrevention = true,
                AreBrowserExtensionsEnabled = true,
            };
            // Un seul environnement partagé par tous les onglets = un seul processus navigateur
            _env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings.Folder, "WebData"), options);
            try { ExtensionStore.BrowserVersion = _env.BrowserVersionString; } catch { }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("Le composant Microsoft Edge WebView2 est introuvable.\n" +
                            "Installe-le depuis : https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                            "Plume", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        InitGx();

        var session = App.Settings.RestoreSession ? Storage.LoadSession() : new List<string>();
        var startArg = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => !a.StartsWith("--"));

        if (session.Count == 0 && startArg == null)
        {
            await NewTab(HomeUrl());
        }
        else
        {
            int pinned = Storage.LoadPinnedCount();
            foreach (var url in session)
            {
                var tab = await NewTab(url, activate: _tabs.Count == 0);
                if (_tabs.Count <= pinned) PinTab(tab, true);
            }
            RestoreTabMeta(); // espaces de travail, îlots et émojis des onglets
            if (startArg != null) await NewTab(ToUrl(startArg));
        }
        _sessionRestored = true;
        await FinishFakeHistoryAsync();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Les onglets privés ne sont jamais enregistrés, ni aucun onglet si tout est effacé à la fermeture
        if (!_dataClearedOnExit)
        {
            var saved = App.Settings.ClearDataOnExit ? new List<BrowserTab>() :
                _tabs.Where(t => !t.IsPrivate && t.Url.StartsWith("http")).ToList();
            Storage.SaveSession(saved.Select(t => t.Url).ToList());
            SaveTabMeta(saved);
            // Les onglets épinglés sont toujours en tête : on en garde le nombre
            Storage.SavePinnedCount(saved.TakeWhile(t => t.IsPinned).Count());
        }
        App.Settings.LastUsed = DateTime.Now;
        App.Settings.Save();
        HistoryStore.Save();
        if (ClearDataBeforeClosing() || CleanCacheBeforeClosing()) { e.Cancel = true; return; }
        foreach (var fly in _flyouts.Values) fly.Close();
    }

    static string HomeUrl(bool isPrivate = false) =>
        string.IsNullOrWhiteSpace(App.Settings.HomeUrl) ? BrowserTab.StartUrlFor(isPrivate) : App.Settings.HomeUrl;

    // ───────────────────────── Onglets ─────────────────────────

    async Task<BrowserTab> NewTab(string? url, bool activate = true, bool isPrivate = false, int? index = null)
    {
        var tab = new BrowserTab(isPrivate) { Workspace = ActiveWorkspace };
        tab.Changed += t =>
        {
            if (t == _active) UpdateToolbar();
            if (!t.IsPrivate) HistoryStore.UpdateTitle(t.RawUrl, t.Title);
        };
        tab.CloseRequested += CloseTab;
        tab.SelectRequested += Select;
        // Les fenêtres ouvertes depuis un onglet privé restent privées
        tab.NewWindowHandler = e => OpenRequestedWindowFrom(tab, e, isPrivate);

        tab.Loader = LoadTab;
        // Onglet en arrière-plan : son moteur web n'est créé que lorsqu'on l'ouvre (mémoire et réseau)
        if (url != null) tab.PendingUrl = url;

        // À la fin de la liste, ou à la place demandée (« Nouvel onglet en dessous », « Dupliquer »)
        _tabs.Insert(Math.Clamp(index ?? _tabs.Count, PinnedCount, _tabs.Count), tab);
        tab.SetCompact(TabsCompact);
        HookTabHeader(tab);
        SyncTabStrips();
        WebHost.Children.Add(tab.WebView);
        tab.SetActive(false);
        if (_sessionRestored) GxSounds.Play("TAB_INSERT");
        if (activate) Select(tab);

        // Onglet ouvert, ou fenêtre demandée par une page (elle a besoin de son moteur tout de suite)
        if (activate || url == null) await tab.EnsureLoadedAsync();
        if (activate) tab.Header.BringIntoView();
        return tab;
    }

    /// <summary>Crée le moteur web d'un onglet (à son ouverture, ou quand il revient après un déchargement).</summary>
    async Task LoadTab(BrowserTab tab)
    {
        // Listes de filtres prêtes avant la première page (attente courte au démarrage seulement)
        await Task.WhenAny(AdBlocker.Ready, Task.Delay(3000));
        try
        {
            await tab.InitAsync(_env!);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return;
        }
        if (!_tabs.Contains(tab)) return; // fermé pendant le chargement

        var core = tab.WebView.CoreWebView2;
        ApplyProfile(core);
        tab.WebView.ZoomFactorChanged += (_, _) => { if (tab == _active) UpdateToolbar(); };
        // Les extensions doivent être prêtes avant le premier chargement de page
        // (pas d'extensions en navigation privée : elles pourraient garder une trace)
        if (!tab.IsPrivate)
        {
            // uBlock Origin : téléchargé au premier lancement (attente limitée si la connexion est lente)
            await Task.WhenAny(UBlock.EnsureAsync(), Task.Delay(20000));
            await Extensions.LoadAsync(core.Profile);
        }
        // Téléchargements, mode économe et limiteur réseau (GX Control)
        _downloads.Hook(core);
        tab.ApplyBackgroundMode();
        if (App.Settings.NetworkLimiter) _ = tab.ApplyNetworkLimitAsync();
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);
        if (tab == _active) UpdateToolbar();
    }

    void Select(BrowserTab tab)
    {
        EnsureWorkspaceFor(tab);
        _active = tab;
        foreach (var t in _tabs) t.SetActive(t == tab);
        AfterSelect(tab);
        UpdateToolbar();
        tab.Header.BringIntoView();
        // Sur un onglet vide, on place le curseur dans la barre d'adresse
        if (tab.Url == "") AddressBar.Focus();
        else tab.WebView.Focus();
    }

    void CloseTab(BrowserTab tab)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;

        var url = tab.Url;
        if (url != "" && !tab.IsPrivate)
        {
            _closedUrls.Add(url);
            if (_closedUrls.Count > MaxClosedUrls) _closedUrls.RemoveAt(0);
        }

        _tabs.RemoveAt(index);
        GxSounds.Play("TAB_CLOSE");
        SyncTabStrips();
        WebHost.Children.Remove(tab.WebView);
        tab.Dispose();

        if (_tabs.Count == 0) { Close(); return; }
        var next = NextAfterClose(tab, index);
        if (tab == _active)
        {
            if (next != null) Select(next);
            else _ = NewTab(HomeUrl());
        }
    }

    /// <summary>
    /// Une page ou une extension ouvre un lien dans une nouvelle fenêtre (target=_blank, connexion…) :
    /// on lui donne un onglet à nous, en gardant le lien avec la page d'origine.
    /// </summary>
    Task OpenRequestedWindow(CoreWebView2NewWindowRequestedEventArgs e) => OpenRequestedWindow(e, false);

    async Task OpenRequestedWindow(CoreWebView2NewWindowRequestedEventArgs e, bool isPrivate)
    {
        var popup = await NewTab(null, isPrivate: isPrivate);
        if (popup.IsReady) e.NewWindow = popup.WebView.CoreWebView2;
        else e.Handled = true;
    }

    async Task ReopenClosedTab()
    {
        if (_closedUrls.Count == 0) return;
        var url = _closedUrls[^1];
        _closedUrls.RemoveAt(_closedUrls.Count - 1);
        await NewTab(url);
    }

    void CycleTab(int direction)
    {
        var shown = _tabs.Where(t => t.Header.Visibility == Visibility.Visible || t == _active).ToList();
        if (_active == null || shown.Count < 2) return;
        int i = (shown.IndexOf(_active) + direction + shown.Count) % shown.Count;
        GxSounds.Play("TAB_SLASH");
        Select(shown[i]);
    }

    async void NewTabButton_Click(object sender, RoutedEventArgs e) => await NewTab(HomeUrl());

    // ───────────────────────── Barre d'outils ─────────────────────────

    internal void UpdateToolbar()
    {
        var tab = _active;
        if (tab == null || _panic) return;
        var core = tab.WebView.CoreWebView2;

        if (!AddressBar.IsKeyboardFocused) AddressBar.Text = tab.Url;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
        ReloadIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, tab.IsLoading ? "I_Close" : "I_Reload");
        ReloadButton.ToolTip = tab.IsLoading ? "Arrêter" : "Actualiser (F5)";

        bool whitelisted = AdBlocker.IsWhitelisted(HostOf(tab.Url));
        bool shieldOn = App.Settings.AdBlock && !whitelisted;
        ShieldCount.Text = shieldOn ? tab.BlockedCount.ToString() : "off";
        ShieldIcon.Opacity = shieldOn ? 1 : 0.35;

        bool isFav = _favs.Any(f => f.Url == tab.Url);
        StarIcon.SetResourceReference(StyleProperty, isFav ? "IcoFill" : "Ico");
        StarButton.SetResourceReference(ForegroundProperty, isFav ? "Accent" : "TextMain");
        StarButton.ToolTip = isFav ? "Retirer des favoris (Ctrl+D)" : "Ajouter aux favoris (Ctrl+D)";
        StarButton.IsEnabled = tab.Url != "";

        // Le niveau de zoom n'apparaît que s'il est différent de 100 %
        var zoom = (int)Math.Round(tab.WebView.ZoomFactor * 100);
        ZoomButton.Visibility = zoom == 100 ? Visibility.Collapsed : Visibility.Visible;
        ZoomText.Text = $"{zoom} %";

        UpdateSiteIndicator(tab);
        StoreButton.Visibility = !tab.IsPrivate && ExtensionStore.Recognize(tab.Url) != null ? Visibility.Visible : Visibility.Collapsed;
        Title = (tab.Url == "" ? "Plume" : $"{tab.Title} – Plume") + (tab.IsPrivate ? " (privé)" : "");
    }

    void Back_Click(object sender, RoutedEventArgs e) => _active?.WebView.CoreWebView2?.GoBack();
    void Forward_Click(object sender, RoutedEventArgs e) => _active?.WebView.CoreWebView2?.GoForward();
    void Home_Click(object sender, RoutedEventArgs e) => _active?.Navigate(HomeUrl());

    void Reload_Click(object sender, RoutedEventArgs e)
    {
        var core = _active?.WebView.CoreWebView2;
        if (core == null) return;
        if (_active!.IsLoading) core.Stop(); else core.Reload();
    }

    void AddressBar_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _active != null)
        {
            var text = AddressBar.Text.Trim();
            if (text.Length == 0) return;
            _active.Navigate(ToUrl(text));
            _active.WebView.Focus();
        }
        else if (e.Key == Key.Escape && _active != null)
        {
            AddressBar.Text = _active.Url;
            _active.WebView.Focus();
        }
    }

    void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBar.SelectAll();
        AddressFrame.SetResourceReference(Border.BorderBrushProperty, "Accent");
    }

    void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        AddressFrame.SetResourceReference(Border.BorderBrushProperty, "Border");

    void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Premier clic = tout sélectionner (comme dans les vrais navigateurs)
        if (!AddressBar.IsKeyboardFocusWithin) { AddressBar.Focus(); e.Handled = true; }
    }

    /// <summary>Transforme le texte tapé en adresse, ou en recherche.</summary>
    static string ToUrl(string text)
    {
        // Pas de code tapé ou collé dans la barre d'adresse (technique d'arnaque courante) : on le cherche
        if (Regex.IsMatch(text, @"^\s*(javascript|vbscript|data)\s*:", RegexOptions.IgnoreCase))
            return App.Settings.SearchUrl + Uri.EscapeDataString(text);
        if (Regex.IsMatch(text, @"^[a-zA-Z][a-zA-Z0-9+.-]*://")) return text;
        if (text.StartsWith("localhost") || Regex.IsMatch(text, @"^\d{1,3}(\.\d{1,3}){3}(:\d+)?(/.*)?$"))
            return "http://" + text;
        if (!text.Contains(' ') && Regex.IsMatch(text, @"^[^/\s]+\.[a-zA-Z]{2,}(:\d+)?(/.*)?$"))
            return "https://" + text;
        return App.Settings.SearchUrl + Uri.EscapeDataString(text);
    }

    static string? HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    // ───────────────────────── Zoom et recherche ─────────────────────────

    // Mêmes paliers que Chrome et Edge
    static readonly double[] ZoomLevels =
        { 0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0 };

    void ChangeZoom(int direction)
    {
        if (_active == null) return;
        var current = _active.WebView.ZoomFactor;
        var next = direction > 0
            ? ZoomLevels.FirstOrDefault(z => z > current + 0.001, ZoomLevels[^1])
            : ZoomLevels.LastOrDefault(z => z < current - 0.001, ZoomLevels[0]);
        _active.WebView.ZoomFactor = next;
    }

    void ResetZoom()
    {
        if (_active != null) _active.WebView.ZoomFactor = 1.0;
    }

    void ZoomButton_Click(object sender, RoutedEventArgs e) => ResetZoom();

    /// <summary>Ouvre la barre de recherche intégrée au moteur web (Ctrl+F).</summary>
    async Task OpenFindBar()
    {
        var core = _active?.WebView.CoreWebView2;
        if (core == null || _env == null) return;
        try
        {
            var options = _env.CreateFindOptions();
            options.FindTerm = ""; // texte vide : affiche la barre sans lancer de recherche
            options.ShouldHighlightAllMatches = true;
            _active!.WebView.Focus();
            await core.Find.StartAsync(options);
        }
        catch (Exception ex)
        {
            // Moteur WebView2 trop ancien : la recherche n'est pas disponible
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Caractère imprimé par la touche sans Maj, selon la disposition du clavier.
    /// Sur un clavier AZERTY, le « - » est sur la touche 6 : on ne peut pas se fier au seul nom de la touche.
    /// </summary>
    static char KeyChar(Key key)
    {
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return (char)(MapVirtualKey(vk, MAPVK_VK_TO_CHAR) & 0x7FFF);
    }

    const uint MAPVK_VK_TO_CHAR = 2;

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint code, uint mapType);

    // ───────────────────────── Extensions ─────────────────────────

    ExtensionPopup? _extensionPopup;

    void ExtensionsButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { MinWidth = 260 };
        foreach (var ext in Extensions.Loaded.Where(x => x.IsEnabled))
        {
            var item = MakeItem(ext.Name, async () => await OpenExtension(ext));
            item.IsEnabled = ext.PopupPage != null;
            menu.Items.Add(item);
        }
        if (!Extensions.Loaded.Any(x => x.IsEnabled))
            menu.Items.Add(new MenuItem { Header = "Aucune extension active", IsEnabled = false });

        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Gérer les extensions…  (Ctrl+Maj+E)", OpenExtensionsWindow));
        menu.Items.Add(MakeItem("Obtenir des extensions (Opera addons)", async () => await NewTab(ExtensionStore.OperaAddons)));
        menu.Items.Add(MakeItem("Chrome Web Store", async () => await NewTab(ExtensionStore.ChromeStore)));

        menu.PlacementTarget = ExtensionsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    async Task OpenExtension(Extensions.Info ext)
    {
        if (_env == null || ext.PopupPage == null) return;
        _extensionPopup?.Close();

        var popup = new ExtensionPopup(ext.Name, OpenRequestedWindow) { Owner = this };
        _extensionPopup = popup;
        popup.Closed += (_, _) => { if (_extensionPopup == popup) _extensionPopup = null; };

        // Sous le bouton, aligné sur son bord droit (en unités WPF)
        var toWpf = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var corner = toWpf.Transform(ExtensionsButton.PointToScreen(
            new Point(ExtensionsButton.ActualWidth, ExtensionsButton.ActualHeight)));
        popup.Left = corner.X - popup.Width;
        popup.Top = corner.Y + 4;

        await popup.OpenAsync(_env, $"chrome-extension://{ext.Id}/{ext.PopupPage}");
    }

    // ───────────────────────── Bloqueur de pubs ─────────────────────────

    void ShieldButton_Click(object sender, RoutedEventArgs e)
    {
        var host = HostOf(_active?.Url ?? "");
        var menu = new ContextMenu();

        var global = new MenuItem { Header = "Bloqueur de pubs activé", IsCheckable = true, IsChecked = App.Settings.AdBlock };
        global.Click += async (_, _) =>
        {
            App.Settings.AdBlock = global.IsChecked;
            App.Settings.Save();
            await RefreshYouTubeAdBlock();
            _active?.WebView.CoreWebView2?.Reload();
        };
        menu.Items.Add(global);

        if (host != null)
        {
            var site = host.StartsWith("www.") ? host[4..] : host;
            var off = new MenuItem
            {
                Header = $"Désactiver sur {site}", IsCheckable = true,
                IsChecked = AdBlocker.IsWhitelisted(host),
            };
            off.Click += async (_, _) =>
            {
                if (off.IsChecked) App.Settings.AdBlockWhitelist.Add(site);
                else App.Settings.AdBlockWhitelist.RemoveAll(w => AdBlocker.HostMatches(host, w));
                App.Settings.Save();
                await RefreshYouTubeAdBlock();
                _active?.WebView.CoreWebView2?.Reload();
            };
            menu.Items.Add(off);
        }

        var ubo = new MenuItem { Header = "uBlock Origin", IsCheckable = true, IsChecked = App.Settings.UBlockOrigin };
        ubo.Click += (_, _) =>
        {
            App.Settings.UBlockOrigin = ubo.IsChecked;
            App.Settings.Save();
            MessageBox.Show(ubo.IsChecked
                ? "uBlock Origin sera téléchargé et installé au prochain démarrage de Plume."
                : "uBlock Origin sera retiré au prochain démarrage de Plume.", "Plume");
        };
        menu.Items.Add(ubo);

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = $"{AdBlocker.Count:N0} filtres actifs", IsEnabled = false,
        });
        menu.Items.Add(new MenuItem { Header = "uBlock Origin : " + UBlock.Status, IsEnabled = false });

        menu.PlacementTarget = ShieldButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>
    /// Transmet les réglages du bloqueur au script YouTube de chaque onglet et du panneau Musique.
    /// Pris en compte au prochain chargement de page (on ne recharge pas la musique en cours).
    /// </summary>
    internal async Task RefreshYouTubeAdBlock()
    {
        foreach (var tab in _tabs) await tab.RefreshYouTubeAdBlockAsync();
        if (_player != null) await _player.RefreshYouTubeAsync();
    }

    // Favoris : MainWindow.Favorites.cs, onglets à gauche : MainWindow.Tabs.cs

    // ───────────────────────── Mode sombre ─────────────────────────

    void ApplyProfile(CoreWebView2 core)
    {
        core.Profile.PreferredColorScheme = App.Settings.DarkSites
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;
        core.Profile.PreferredTrackingPreventionLevel = App.Settings.AdBlock
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.Balanced;
    }

    void DarkButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.DarkSites = !App.Settings.DarkSites;
        App.Settings.Save();
        ApplyAllProfiles();
        UpdateDarkButton();
        _settingsWindow?.Refresh();
    }

    /// <summary>Applique les réglages du moteur web (mode sombre, anti-pistage) aux profils normal et privé.</summary>
    internal void ApplyAllProfiles()
    {
        foreach (var core in _tabs.Select(t => t.WebView.CoreWebView2).Where(c => c != null)) ApplyProfile(core);
    }

    internal void UpdateDarkButton()
    {
        DarkButton.Tag = App.Settings.DarkSites ? "on" : null;
        DarkButton.ToolTip = App.Settings.DarkSites
            ? "Mode sombre des sites : activé\n(clic droit : assombrir tous les sites)"
            : "Mode sombre des sites : désactivé";
    }

    void ForceDarkItem_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ForceDarkAllSites = ForceDarkItem.IsChecked;
        App.Settings.Save();
        MessageBox.Show("Ce réglage s'appliquera au prochain démarrage de Plume.", "Plume");
    }

    SettingsWindow? _settingsWindow;


    /// <summary>Fenêtre Paramètres (une seule à la fois).</summary>
    void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(this) { Owner = this };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    // ───────────────────────── Fenêtre ─────────────────────────

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Window_StateChanged(object? sender, EventArgs e)
    {
        // Une fenêtre sans bordure "déborde" de l'écran quand elle est agrandie : on compense
        // Pas de bordure quand la fenêtre occupe tout l'écran
        RootBorder.BorderThickness = WindowState == WindowState.Maximized || _fullscreen ? new Thickness(0) : new Thickness(1);
        MaxIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, WindowState == WindowState.Maximized ? "I_Restore" : "I_Max");
    }

    void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;

        var chrome = on ? Visibility.Collapsed : Visibility.Visible;
        // Les fenêtres flottantes (musique…) se rangent pendant la vidéo plein écran (la musique continue)
        if (on) HideAllFlyouts();
        ToolRow.Height = new GridLength(on ? 0 : 46);
        if (on) CloseTabPopup();
        ApplyTabLayout();
        ApplyFavoritesBar();

        if (on)
        {
            _savedState = WindowState;
            _savedBounds = new Rect(Left, Top, Width, Height);
            // Écran sur lequel se trouve la fenêtre (mesuré avant de quitter l'état agrandi)
            var screen = CurrentScreenBounds();
            WindowState = WindowState.Normal;
            // Couvre tout l'écran, barre des tâches comprise
            Left = screen.Left; Top = screen.Top;
            Width = screen.Width;
            Height = screen.Height;
            Topmost = true;
            // Position exacte en pixels physiques, au premier plan : Windows ne masque la barre
            // des tâches que si la fenêtre couvre exactement tout l'écran
            var hwnd = new WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var r = info.rcMonitor;
                SetWindowPos(hwnd, HWND_TOPMOST, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                             SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            }
            Activate();
        }
        else
        {
            Topmost = false;
            Left = _savedBounds.Left; Top = _savedBounds.Top;
            Width = _savedBounds.Width; Height = _savedBounds.Height;
            WindowState = _savedState;
        }
        Window_StateChanged(null, EventArgs.Empty);
    }

    /// <summary>Limites (en unités WPF) de l'écran qui contient la fenêtre, barre des tâches comprise.</summary>
    Rect CurrentScreenBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);

        // Windows donne des pixels physiques : on les convertit selon le DPI de la fenêtre
        var r = info.rcMonitor;
        var toWpf = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return new Rect(toWpf.Transform(new Point(r.Left, r.Top)), toWpf.Transform(new Point(r.Right, r.Bottom)));
    }

    const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    static readonly IntPtr HWND_TOPMOST = new(-1);
    const uint SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    // ───────────────────────── Raccourcis clavier ─────────────────────────

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

        // Panic Button : rien d'autre ne marche tant que la page sage est affichée
        if (_panic)
        {
            if (key == Key.F12) { TogglePanic(); e.Handled = true; }
            return;
        }

        var ch = ctrl ? KeyChar(key) : '\0';

        bool handled = true;
        if (ctrl && shift && key == Key.M) _ = ToggleMusicPanel();
        else if (ctrl && shift && key == Key.G) ToggleFlyout("control");
        else if (ctrl && shift && key == Key.E) OpenExtensionsWindow();
        else if (ctrl && !shift && key == Key.Space) OpenTabSearch();
        else if (ctrl && shift && (key == Key.D5 || key == Key.NumPad5 || key == Key.S)) _ = TakeSnapshot();
        else if (ctrl && shift && key == Key.K) ToggleFlyout("cleaner");
        else if (ctrl && !shift && key == Key.J) ToggleFlyout("downloads");
        else if (ctrl && !shift && key == Key.H) ToggleFlyout("history");
        else if (ctrl && shift && key == Key.O) ToggleFlyout("bookmarks");
        else if (ctrl && shift && key == Key.N) _ = NewPrivateTab();
        else if (ctrl && shift && key == Key.Delete) ShowClearDataMenu();
        else if (ctrl && shift && key == Key.T) _ = ReopenClosedTab();
        else if (ctrl && shift && key == Key.B) ToggleFavoritesBar();
        else if (ctrl && ch == ',') OpenSettings();
        else if (ctrl && key == Key.T) _ = NewTab(HomeUrl());
        else if (ctrl && key == Key.F) _ = OpenFindBar();
        else if (ctrl && (key == Key.Add || ch is '+' or '=')) ChangeZoom(+1);
        else if (ctrl && (key == Key.Subtract || ch == '-')) ChangeZoom(-1);
        else if (ctrl && (key == Key.D0 || key == Key.NumPad0)) ResetZoom();
        else if (ctrl && key == Key.W) { if (_active != null) CloseTab(_active); }
        else if ((ctrl && key == Key.L) || key == Key.F6) { AddressBar.Focus(); AddressBar.SelectAll(); }
        else if (ctrl && key == Key.Tab) CycleTab(shift ? -1 : 1);
        else if (ctrl && !shift && key is Key.PageUp or Key.PageDown) CycleTab(key == Key.PageUp ? -1 : 1);
        else if (ctrl && shift && key is Key.PageUp or Key.PageDown) MoveActiveTab(key == Key.PageUp ? -1 : 1);
        else if (ctrl && !shift && key >= Key.D1 && key <= Key.D9) SelectTabByNumber(key - Key.D0);
        else if (ctrl && !shift && key >= Key.NumPad1 && key <= Key.NumPad9) SelectTabByNumber(key - Key.NumPad0);
        else if (ctrl && key == Key.D) _ = ToggleFavorite();
        else if (key == Key.F5 || (ctrl && key == Key.R)) _active?.Reload();
        else if (key == Key.F12 && !ctrl && !shift && App.Settings.PanicButton) TogglePanic();
        else if (alt && key == Key.Left) _active?.WebView.CoreWebView2?.GoBack();
        else if (alt && key == Key.Right) _active?.WebView.CoreWebView2?.GoForward();
        else if (key == Key.Escape && _fullscreen) _ = _active?.WebView.CoreWebView2?.ExecuteScriptAsync("document.exitFullscreen()");
        else handled = false;

        if (handled) e.Handled = true;
    }
}
