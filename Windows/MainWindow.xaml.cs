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

namespace Plume;

public partial class MainWindow : Window
{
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
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
            FollowScreen();
            LocationChanged += (_, _) => { if (Wheel.MonitorChanged(new WindowInteropHelper(this).Handle)) FollowScreen(); };
        };
    }

    /// <summary>Les pages sont dessinées à la fréquence de l'écran où est la fenêtre.</summary>
    internal void FollowScreen()
    {
        if (Wheel.UpdateFrameRate(new WindowInteropHelper(this).Handle)) foreach (var tab in _tabs) tab.ApplyBackgroundMode();
    }

    /// <summary>
    /// Fenêtre agrandie : Windows la place sur tout l'écran car elle n'a pas de barre de titre
    /// classique, et la barre des tâches la recouvre. On la limite à la zone de travail.
    /// </summary>
    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024, WM_MOUSEHWHEEL = 0x020E, WM_DISPLAYCHANGE = 0x007E, WM_EXITSIZEMOVE = 0x0232;
        // Autre écran ou autre fréquence : les pages suivent
        if (msg is WM_DISPLAYCHANGE or WM_EXITSIZEMOVE) FollowScreen();
        if (msg == WM_MOUSEHWHEEL)
        {
            // Glissement de côté sur le pavé tactile : WPF ne le transmet pas, on le donne à la rangée sous la souris
            int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (Wheel.Horizontal(delta) || GxShell.HorizontalWheel(Mouse.DirectlyOver as DependencyObject, delta * 0.9)) handled = true;
            return IntPtr.Zero;
        }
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
        ApplyWindowFrame();
        ApplyChamferedCorner();
        InitTabs();
        PreviewKeyUp += CyclerKeyUp;
        Deactivated += (_, _) => CloseCycler(false);
        InitWorkspaces();
        AddSidebarTools();
        InitMenu();
        RenderSidebarPanels();
        InitMusicHover();
        ShowSplash();
        CheckFakeHistory();
        RenderFavorites();
        UpdateDarkButton();
        ForceDarkItem.IsChecked = App.Settings.ForceDarkAllSites;

        // Moteur Chromium : démarré par App avant la fenêtre (Engine.cs). Téléchargements et sons des pages.
        _downloads.Attach();
        // Plume relancé alors qu'il tourne déjà (lien ouvert depuis une autre application)
        PlumeProcessHandler.Relaunched = url =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            if (url != null) _ = NewTab(url);
        };
        BrowserTab.PageMenu = new PageMenuHandler(this);
        StartAudioWatch();

        InitGx();

        var session = App.Settings.RestoreSession ? Storage.LoadSession() : new List<string>();
        var startArg = StartArgument();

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

    /// <summary>Adresse passée à Plume au lancement (lien ouvert depuis une autre application), s'il y en a une.</summary>
    static string? StartArgument()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--after-update") { i++; continue; } // suivi du numéro de l'ancien processus
            if (!args[i].StartsWith("--")) return args[i];
        }
        return null;
    }

    /// <summary>Nouvel onglet : toujours l'Accès rapide, comme dans Opera GX (la page d'accueil choisie sert au démarrage).</summary>
    static string SpeedDialUrl(bool isPrivate = false) => BrowserTab.StartUrlFor(isPrivate);

    static string HomeUrl(bool isPrivate = false) =>
        string.IsNullOrWhiteSpace(App.Settings.HomeUrl) ? BrowserTab.StartUrlFor(isPrivate) : App.Settings.HomeUrl;

    // ───────────────────────── Onglets ─────────────────────────

    async Task<BrowserTab> NewTab(string? url, bool activate = true, bool isPrivate = false, int? index = null, BrowserTab? opener = null)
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
        tab.NewWindowHandler = (target, background) => OpenRequestedWindowFrom(tab, target, background, isPrivate);
        tab.FullscreenChanged += (t, on) => { if (t == _active || !on) SetFullscreen(on); };

        tab.Loader = LoadTab;
        // Onglet en arrière-plan : son moteur web n'est créé que lorsqu'on l'ouvre (mémoire et réseau)
        if (url != null) tab.PendingUrl = url;

        // À la fin de la liste, ou à la place demandée (« Nouvel onglet en dessous », « Dupliquer »)
        _tabs.Insert(Math.Clamp(index ?? _tabs.Count, PinnedCount, _tabs.Count), tab);
        // Extensions : tabs.onCreated (et webNavigation.onCreatedNavigationTarget pour une fenêtre ouverte par une page)
        ExtensionHost.TabCreated(tab, opener, url);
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
        if (tab.IsPrivate || !AdBlocker.Delegated) await Task.WhenAny(tab.IsPrivate ? AdBlocker.EnsureLoadedAsync() : AdBlocker.Ready, Task.Delay(tab.IsPrivate ? 3000 : 1500));
        if (!_tabs.Contains(tab)) return; // fermé pendant l'attente
        if (tab.IsInternalView) return;   // page de Plume (Paramètres, Extensions) : pas de moteur
        tab.CreateBrowser();
        if (tab == _active) UpdateToolbar();
    }

    void Select(BrowserTab tab)
    {
        EnsureWorkspaceFor(tab);
        _active = tab;
        NoteTabSeen(tab);
        ExtensionHost.TabActivated(tab);
        // Seulement l'onglet quitté et l'onglet choisi : remettre à zéro les minuteurs de tous les autres à chaque changement
        // les empêchait d'être un jour déchargés, et relançait leur nettoyage de mémoire
        foreach (var t in _tabs) if (t == tab || t.IsActive) t.SetActive(t == tab);
        AfterSelect(tab);
        UpdateToolbar();
        tab.Header.BringIntoView();
        // Sur un onglet vide, on place le curseur dans la barre d'adresse
        if (tab.Url == "") AddressBar.Focus();
        else tab.FocusPage();
    }

    void CloseTab(BrowserTab tab)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;
        ExtensionHost.TabRemoved(tab);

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
        if (tab.IsPrivate && !_tabs.Any(t => t.IsPrivate)) Engine.ForgetPrivate();

        if (_tabs.Count == 0) { Close(); return; }
        var next = NextAfterClose(tab, index);
        if (tab == _active)
        {
            if (next != null) Select(next);
            else _ = NewTab(SpeedDialUrl());
        }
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

    async void NewTabButton_Click(object sender, RoutedEventArgs e) => await NewTab(SpeedDialUrl());

    // ───────────────────────── Barre d'outils ─────────────────────────

    internal void UpdateToolbar()
    {
        var tab = _active;
        if (tab == null || _panic) return;
        // Toujours la vraie adresse de l'onglet affiché ; seule exception : une saisie en cours dans ce même onglet. (Avant, le
        // curseur dans la barre suffisait à la figer : elle pouvait montrer l'adresse d'une autre page.)
        if (AddressBar.Text != tab.Url && (!AddressBar.IsKeyboardFocused || AddressBar.Text == _addressShown || _addressTab != tab)) AddressBar.Text = tab.Url;
        if (AddressBar.Text == tab.Url) { _addressShown = tab.Url; _addressTab = tab; }
        UpdateStoreButton(tab.Url);
        BackButton.IsEnabled = tab.CanGoBack;
        ForwardButton.IsEnabled = tab.CanGoForward;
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
        var zoom = (int)Math.Round(tab.ZoomFactor * 100);
        ZoomButton.Visibility = zoom == App.Settings.DefaultZoom ? Visibility.Collapsed : Visibility.Visible;
        ZoomText.Text = $"{zoom} %";

        UpdateSiteIndicator(tab);
        Title = (tab.Url == "" ? "Plume" : $"{tab.Title} – Plume") + (tab.IsPrivate ? " (privé)" : "");
    }

    void Back_Click(object sender, RoutedEventArgs e) => _active?.GoBack();
    void Forward_Click(object sender, RoutedEventArgs e) => _active?.GoForward();
    void Home_Click(object sender, RoutedEventArgs e) => _active?.Navigate(HomeUrl());

    void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        if (_active.IsLoading) _active.Stop(); else _active.Reload();
    }

    void AddressBar_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _active != null)
        {
            var text = AddressBar.Text.Trim();
            if (text.Length == 0) return;
            if (OpenInternalAddress(text)) return;
            _active.Navigate(ToUrl(text));
            _active.FocusPage();
        }
        else if (e.Key == Key.Escape && _active != null)
        {
            AddressBar.Text = _active.Url;
            _active.FocusPage();
        }
    }

    void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBar.SelectAll();
        AddressFrame.SetResourceReference(Border.BorderBrushProperty, "BgPanel"); // Opera GX : pas de liseré, même au clavier
    }

    void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        AddressFrame.SetResourceReference(Border.BorderBrushProperty, "BgPanel");

    /// <summary>Dernière adresse écrite par Plume dans la barre, et son onglet : un autre texte est une saisie de l'utilisateur.</summary>
    string _addressShown = "";
    BrowserTab? _addressTab;

    void AddressBar_TextChanged(object sender, TextChangedEventArgs e) =>
        AddressHint.Visibility = AddressBar.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Premier clic = tout sélectionner (comme dans les vrais navigateurs)
        if (!AddressBar.IsKeyboardFocusWithin) { AddressBar.Focus(); e.Handled = true; }
    }

    /// <summary>Transforme le texte tapé en adresse, ou en recherche.</summary>
    /// <summary>
    /// Adresses des pages du navigateur, comme dans Opera GX et Chrome (« opera://settings », « chrome://extensions »,
    /// « plume://historique »…) : elles ouvrent les pages de Plume au lieu d'une page d'erreur.
    /// </summary>
    bool OpenInternalAddress(string text)
    {
        var m = Regex.Match(text.Trim().ToLowerInvariant(), @"^(plume|opera|chrome|about|edge|brave)://([a-z_-]+)");
        if (!m.Success) return false;
        switch (m.Groups[2].Value)
        {
            case "settings": case "parametres": case "paramètres": OpenSettings(); return true;
            case "extensions": case "mods": OpenExtensionsPage(); return true;
            case "history": case "historique": ToggleFlyout("history"); return true;
            case "downloads": case "telechargements": ToggleFlyout("downloads"); return true;
            case "bookmarks": case "favoris": ToggleFlyout("bookmarks"); return true;
            case "update": case "about": case "help": OpenUpdatePage(); return true;
            case "newtab": case "startpage": _active?.Navigate(SpeedDialUrl()); return true;
        }
        return false;
    }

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
        var current = _active.ZoomFactor;
        var next = direction > 0
            ? ZoomLevels.FirstOrDefault(z => z > current + 0.001, ZoomLevels[^1])
            : ZoomLevels.LastOrDefault(z => z < current - 0.001, ZoomLevels[0]);
        _active.ZoomTouched = true;
        _active.ZoomFactor = next;
        UpdateToolbar();
    }

    int _wheelZoom;

    /// <summary>Ctrl + molette : le moteur a zoomé tout seul (sauf si la page garde le geste pour elle) ; Plume reprend sa valeur.</summary>
    async Task SyncWheelZoomAsync(BrowserTab tab)
    {
        // Seulement après le dernier cran : une valeur lue entre deux crans ramènerait la page en arrière
        int turn = ++_wheelZoom;
        await Task.Delay(200);
        if (turn != _wheelZoom) return;
        if (await tab.ReadZoomAsync() && tab == _active) UpdateToolbar();
    }

    void ResetZoom()
    {
        if (_active != null) { _active.ZoomTouched = false; _active.ZoomFactor = App.Settings.DefaultZoom / 100.0; UpdateToolbar(); }
    }

    void ZoomButton_Click(object sender, RoutedEventArgs e) => ResetZoom();

    System.Windows.Controls.Primitives.Popup? _find;

    /// <summary>Barre de recherche dans la page (Ctrl+F) : Entrée = suivant, Maj+Entrée = précédent, Échap = fermer.</summary>
    Task OpenFindBar()
    {
        var tab = _active;
        if (tab?.Browser == null) return Task.CompletedTask;
        if (_find != null) _find.IsOpen = false;
        var box = new TextBox { Width = 260, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        box.TextChanged += (_, _) => tab.Find(box.Text, true, false);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) tab.Find(box.Text, !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), true);
            else if (e.Key == Key.Escape) { _find!.IsOpen = false; tab.FocusPage(); }
        };
        var close = Ui.IconButton("I_Close", "Fermer (Échap)", (_, _) => { _find!.IsOpen = false; tab.FocusPage(); }, 26);
        var row = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(box);
        var card = new Border { Child = row, Height = 40, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        _find = new System.Windows.Controls.Primitives.Popup
        {
            Child = card, PlacementTarget = WebHost, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
            HorizontalOffset = Math.Max(0, WebHost.ActualWidth - 330), VerticalOffset = 10, StaysOpen = true, AllowsTransparency = true,
        };
        _find.Closed += (_, _) => tab.StopFinding();
        _find.IsOpen = true;
        box.Focus();
        return Task.CompletedTask;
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
            _active?.Reload();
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
                _active?.Reload();
            };
            menu.Items.Add(off);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = AdBlocker.Delegated && _active?.IsPrivate != true ? "uBlock Origin bloque les pubs (réglages : son icône)" : $"{AdBlocker.Count:N0} filtres actifs", IsEnabled = false,
        });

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

    void DarkButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.DarkSites = !App.Settings.DarkSites;
        App.Settings.Save();
        ApplyAllProfiles();
        // Le bouton commande aussi l'assombrissement forcé : avant, « désactivé » laissait les pages assombries
        if (App.Settings.ForceDarkAllSites) ApplyNightMode();
        UpdateDarkButton();
        _settingsWindow?.Refresh();
    }

    /// <summary>Applique les réglages du moteur web (mode sombre, anti-pistage) aux profils normal et privé.</summary>
    internal void ApplyAllProfiles()
    {
        foreach (var tab in _tabs) _ = tab.ApplyColorSchemeAsync();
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
        if (ForceDarkItem.IsChecked) App.Settings.DarkSites = true;
        App.Settings.Save();
        UpdateDarkButton();
        ApplyAllProfiles();
        ApplyNightMode();
    }

    SettingsWindow? _settingsWindow;

    /// <summary>Paramètres : un onglet, comme sur Opera GX (un seul à la fois).</summary>
    void OpenSettings() => _ = OpenSettingsAsync();

    async Task OpenSettingsAsync()
    {
        await OpenInternalTab("plume://parametres", "Paramètres", "\uE713", () => _settingsWindow = new SettingsWindow(this));
        // Rubrique demandée (barre latérale « ••• », Configuration facile…) : appliquée que la page soit neuve ou non
        if (_pendingSettingsPage != null && _settingsWindow != null) { _settingsWindow.ShowPage(_pendingSettingsPage); _pendingSettingsPage = null; }
    }

    /// <summary>Extensions : page de Plume (le moteur Chromium embarqué ne fait pas tourner les extensions Chrome).</summary>
    internal void OpenExtensionsPage() => _ = OpenInternalTab("plume://extensions", "Extensions", "\uEA86", () => new ExtensionsPage(this));

    /// <summary>Ouvre (ou retrouve) l'onglet d'une page de Plume.</summary>
    async Task OpenInternalTab(string url, string title, string glyph, Func<UIElement> create)
    {
        var existing = _tabs.FirstOrDefault(t => t.InternalUrl == url);
        if (existing != null) { Select(existing); return; }
        var tab = await NewTab(url, activate: false, index: _active != null ? _tabs.IndexOf(_active) + 1 : null);
        tab.ShowInternal(url, title, glyph, create());
        Select(tab);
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
        ApplyWindowFrame();
        ApplyChamferedCorner();
        MaxIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, WindowState == WindowState.Maximized ? "I_Restore" : "I_Max");
    }

    void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        UpdateDockedPanels();

        var chrome = on ? Visibility.Collapsed : Visibility.Visible;
        // Les fenêtres flottantes (musique…) se rangent pendant la vidéo plein écran (la musique continue)
        if (on) HideAllFlyouts();
        ToolRow.Height = new GridLength(on ? 0 : ToolbarHeight);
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
            if (IsPanicKey(key)) { TogglePanic(); e.Handled = true; }
            return;
        }

        if (_cycler != null && key == Key.Escape) { CloseCycler(false); e.Handled = true; return; }

        // Clavier dans un panneau (WhatsApp, Discord…) : ses raccourcis restent à lui, pas à l'onglet actif
        if (Keyboard.FocusedElement is DependencyObject focused && _flyouts.Values.Any(f => f.IsVisible && f.Contains(focused)))
        {
            if (IsPanicKey(key) && App.Settings.PanicButton) { TogglePanic(); e.Handled = true; }
            return;
        }

        var ch = ctrl ? KeyChar(key) : '\0';

        bool handled = true;
        if (ctrl && shift && key == Key.M) _ = ToggleMusicPanel();
        else if (ctrl && shift && key == Key.G) ToggleFlyout("control");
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
        else if (ctrl && key == Key.T) _ = NewTab(SpeedDialUrl());
        else if (ctrl && key == Key.F) _ = OpenFindBar();
        else if (ctrl && (key == Key.Add || ch is '+' or '=')) ChangeZoom(+1);
        else if (ctrl && (key == Key.Subtract || ch == '-')) ChangeZoom(-1);
        else if (ctrl && (key == Key.D0 || key == Key.NumPad0)) ResetZoom();
        else if (ctrl && key == Key.W) { if (_active != null) CloseTab(_active); }
        else if ((ctrl && key == Key.L) || key == Key.F6) { AddressBar.Focus(); AddressBar.SelectAll(); }
        else if (ctrl && key == Key.Tab) CycleTabWithCards(shift ? -1 : 1);
        else if (ctrl && !shift && key is Key.PageUp or Key.PageDown) CycleTab(key == Key.PageUp ? -1 : 1);
        else if (ctrl && shift && key is Key.PageUp or Key.PageDown) MoveActiveTab(key == Key.PageUp ? -1 : 1);
        else if (ctrl && !shift && key >= Key.D1 && key <= Key.D9) SelectTabByNumber(key - Key.D0);
        else if (ctrl && !shift && key >= Key.NumPad1 && key <= Key.NumPad9) SelectTabByNumber(key - Key.NumPad0);
        else if (ctrl && key == Key.D) _ = ToggleFavorite();
        else if (key == Key.F5 || (ctrl && key == Key.R)) _active?.Reload();
        else if (IsPanicKey(key) && !ctrl && !shift && App.Settings.PanicButton) TogglePanic();
        else if (alt && key == Key.Left) _active?.GoBack();
        else if (alt && key == Key.Right) _active?.GoForward();
        else if (key == Key.Escape && _fullscreen) _active?.RunScript("document.exitFullscreen()");
        else if (ctrl && shift && key == Key.I) _active?.ShowDevTools();
        else if (ctrl && shift && key == Key.E) OpenExtensionsPage();
        else if (ctrl && !shift && key == Key.P) _active?.Print();
        // Raccourcis déclarés par les extensions (manifeste « commands »)
        else handled = ExtensionHost.TryCommand(ctrl, shift, alt, key);

        if (handled) e.Handled = true;
    }
}
