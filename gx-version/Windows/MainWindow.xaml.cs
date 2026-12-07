using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using WPath = System.Windows.Shapes.Path;

namespace Plume;

public partial class MainWindow : Window
{
    CoreWebView2Environment? _env;
    readonly List<BrowserTab> _tabs = new();
    readonly List<SessionTab> _closed = new();      // onglets fermés, le dernier fermé est à la fin
    readonly DownloadManager _downloads = new();
    BrowserTab? _active;
    List<Favorite> _favs = Storage.LoadFavorites();
    GxEngine? _gx;
    bool _extensionStarted;
    bool _cleanedOnExit;

    // Plein écran vidéo
    bool _fullscreen;
    Rect _savedBounds;
    WindowState _savedState;

    public MainWindow()
    {
        InitializeComponent();
    }

    // ───────────────────────── Démarrage / fermeture ─────────────────────────

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AdBlocker.Init();
        RenderFavorites();
        UpdateDarkButton();
        ForceDarkItem.IsChecked = App.Settings.ForceDarkAllSites;

        _downloads.Changed += UpdateDownloadsIndicator;
        _downloads.Started += _ => PeekFlyout("downloads");

        try
        {
            var args = App.Settings.ForceDarkAllSites ? "--enable-features=WebContentsForceDark " : "";
            // uBlock Origin complet est une extension « Manifest V2 » : on demande à Edge de la tolérer
            if (App.Settings.UBlockExtension && App.Settings.UBlockEdition != "lite")
                args += "--disable-features=ExtensionManifestV2Unsupported,ExtensionManifestV2Disabled";
            var options = new CoreWebView2EnvironmentOptions(args)
            {
                EnableTrackingPrevention = true,
                AreBrowserExtensionsEnabled = App.Settings.UBlockExtension, // pour uBlock Origin Lite
            };
            // Un seul environnement partagé par tous les onglets = un seul processus navigateur
            _env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings.Folder, "WebData"), options);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("Le composant Microsoft Edge WebView2 est introuvable.\n" +
                            "Installe-le depuis : https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                            "Plume", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        _gx = new GxEngine(() => _env, () => _tabs, FreeTab);
        _gx.Reconfigure();

        var session = App.Settings.RestoreSession ? Storage.LoadSession() : new List<SessionTab>();
        var startArg = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault();

        if (session.Count == 0 && startArg == null)
        {
            await NewTab(HomeUrl());
        }
        else
        {
            int activeIndex = Math.Max(0, session.FindIndex(s => s.Active));
            // Seul l'onglet actif est chargé ; les autres attendent qu'on clique dessus
            for (int i = 0; i < session.Count; i++)
                await NewTab(session[i].Url, activate: i == activeIndex && startArg == null,
                             title: session[i].Title, pinned: session[i].Pinned);
            if (startArg != null) await NewTab(ToUrl(startArg));
            else if (_active == null && _tabs.Count > 0) Select(_tabs[0]);
        }
    }

    void SaveSession()
    {
        var list = _tabs
            .Where(t => t.Url.StartsWith("http"))
            .Select(t => new SessionTab { Url = t.Url, Title = t.Title, Pinned = t.IsPinned, Active = t == _active })
            .ToList();
        Storage.SaveSession(list);
    }

    async void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveSession();
        if (App.Settings.CleanCacheOnExit && !_cleanedOnExit)
        {
            e.Cancel = true;
            _cleanedOnExit = true;
            Hide();
            var clean = CleanerPanel.CleanCacheOnlyAsync(CurrentProfile());
            await Task.WhenAny(clean, Task.Delay(5000));
            Close();
        }
    }

    static string HomeUrl() =>
        string.IsNullOrWhiteSpace(App.Settings.HomeUrl) ? BrowserTab.StartUrl : App.Settings.HomeUrl;

    CoreWebView2Profile? CurrentProfile() =>
        _tabs.Select(t => t.WebView.CoreWebView2).FirstOrDefault(c => c != null)?.Profile;

    // ───────────────────────── Onglets ─────────────────────────

    async Task<BrowserTab> NewTab(string? url, bool activate = true, string? title = null, bool pinned = false)
    {
        var tab = new BrowserTab(title);
        tab.Changed += t => { if (t == _active) UpdateToolbar(); };
        tab.CloseRequested += t => CloseTab(t);
        tab.SelectRequested += Select;
        tab.ContextRequested += ShowTabMenu;
        tab.CoreReady += OnTabCoreReady;
        tab.NewWindowHandler = async e =>
        {
            // Le site ouvre un lien dans un nouvel onglet (ou une fenêtre de connexion) :
            // on lui donne un onglet à nous, en gardant le lien avec la page d'origine.
            var popup = await NewTab(null);
            if (popup.IsReady) e.NewWindow = popup.WebView.CoreWebView2;
            else e.Handled = true;
        };

        _tabs.Add(tab);
        TabStrip.Children.Add(tab.Header);
        WebHost.Children.Add(tab.WebView);
        tab.SetActive(false);
        if (pinned) { tab.SetPinned(true); ReorderTabs(); }
        if (!string.IsNullOrEmpty(url)) tab.PendingUrl = url; // chargé seulement quand l'onglet est ouvert

        if (activate)
        {
            Select(tab);
            await EnsureReady(tab);
        }
        TabScroll.ScrollToRightEnd();
        return tab;
    }

    async Task EnsureReady(BrowserTab tab)
    {
        if (_env == null) return;
        try { await tab.InitAsync(_env); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    /// <summary>Appelé à chaque fois que le moteur web d'un onglet devient prêt (aussi après un réveil).</summary>
    void OnTabCoreReady(BrowserTab tab, CoreWebView2 core)
    {
        ApplyProfile(core);
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (tab.IsActive || _fullscreen) SetFullscreen(core.ContainsFullScreenElement);
        };
        _downloads.Hook(core);
        if (App.Settings.NetworkLimiter) _ = tab.ApplyNetworkLimitAsync();

        if (!_extensionStarted)
        {
            _extensionStarted = true;
            _ = ExtensionManager.EnsureAsync(core.Profile);
        }
    }

    void Select(BrowserTab tab)
    {
        _active = tab;
        foreach (var t in _tabs) t.SetActive(t == tab);
        if (!tab.IsReady) _ = EnsureReady(tab);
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

        // On garde l'onglet pour pouvoir le rouvrir (Ctrl+Maj+T)
        if (tab.Url.StartsWith("http"))
        {
            _closed.Add(new SessionTab { Url = tab.Url, Title = tab.Title, Pinned = tab.IsPinned });
            if (_closed.Count > 25) _closed.RemoveAt(0);
        }

        _tabs.RemoveAt(index);
        TabStrip.Children.Remove(tab.Header);
        WebHost.Children.Remove(tab.WebView);
        tab.Dispose();

        if (_tabs.Count == 0) { Close(); return; }
        if (tab == _active) Select(_tabs[Math.Min(index, _tabs.Count - 1)]);
    }

    async Task ReopenClosedTab(int? fromEnd = null)
    {
        if (_closed.Count == 0) return;
        int index = _closed.Count - 1 - (fromEnd ?? 0);
        if (index < 0 || index >= _closed.Count) return;
        var s = _closed[index];
        _closed.RemoveAt(index);
        await NewTab(s.Url, true, s.Title, s.Pinned);
    }

    void CloseOthers(BrowserTab keep)
    {
        foreach (var t in _tabs.Where(t => t != keep && !t.IsPinned).ToList()) CloseTab(t);
    }

    void CloseToTheRight(BrowserTab from)
    {
        int i = _tabs.IndexOf(from);
        foreach (var t in _tabs.Skip(i + 1).Where(t => !t.IsPinned).ToList()) CloseTab(t);
    }

    void TogglePin(BrowserTab tab)
    {
        tab.SetPinned(!tab.IsPinned);
        ReorderTabs();
    }

    /// <summary>Les onglets épinglés restent toujours au début de la barre.</summary>
    void ReorderTabs()
    {
        var ordered = _tabs.Where(t => t.IsPinned).Concat(_tabs.Where(t => !t.IsPinned)).ToList();
        _tabs.Clear();
        _tabs.AddRange(ordered);
        TabStrip.Children.Clear();
        foreach (var t in _tabs) TabStrip.Children.Add(t.Header);
    }

    /// <summary>Décharge un onglet caché : sa mémoire est libérée, il se rechargera quand on le rouvrira.</summary>
    void FreeTab(BrowserTab tab)
    {
        if (tab.IsActive || !tab.IsReady || !_tabs.Contains(tab)) return;
        WebHost.Children.Remove(tab.WebView);
        tab.Discard();
        WebHost.Children.Add(tab.WebView);
    }

    int FreeBackgroundTabs()
    {
        int n = 0;
        foreach (var t in _tabs.ToList())
        {
            if (t.IsActive || !t.IsReady || t.IsPlayingAudio) continue;
            FreeTab(t);
            n++;
        }
        return n;
    }

    void CycleTab(int direction)
    {
        if (_active == null || _tabs.Count < 2) return;
        int i = (_tabs.IndexOf(_active) + direction + _tabs.Count) % _tabs.Count;
        Select(_tabs[i]);
    }

    void TabScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    async void NewTabButton_Click(object sender, RoutedEventArgs e) => await NewTab(HomeUrl());

    void ShowTabMenu(BrowserTab tab)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem("Nouvel onglet", async () => await NewTab(HomeUrl()), "Ctrl+T"));
        menu.Items.Add(MakeItem("Actualiser", () => tab.WebView.CoreWebView2?.Reload(), "F5"));
        menu.Items.Add(MakeItem("Dupliquer", async () => await NewTab(tab.Url == "" ? HomeUrl() : tab.Url)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(tab.IsPinned ? "Désépingler" : "Épingler", () => TogglePin(tab)));
        if (tab.IsReady)
            menu.Items.Add(MakeItem(tab.IsMuted ? "Réactiver le son" : "Couper le son", () => tab.ToggleMute()));
        if (!tab.IsActive && tab.IsReady)
            menu.Items.Add(MakeItem("Décharger de la mémoire", () => FreeTab(tab)));
        menu.Items.Add(new Separator());
        var reopen = MakeItem("Rouvrir l'onglet fermé", async () => await ReopenClosedTab(), "Ctrl+Maj+T");
        reopen.IsEnabled = _closed.Count > 0;
        menu.Items.Add(reopen);
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Fermer", () => CloseTab(tab), "Ctrl+W"));
        menu.Items.Add(MakeItem("Fermer les autres onglets", () => CloseOthers(tab)));
        menu.Items.Add(MakeItem("Fermer les onglets à droite", () => CloseToTheRight(tab)));

        menu.PlacementTarget = tab.Header;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ───────────────────────── Barre d'outils ─────────────────────────

    void UpdateToolbar()
    {
        var tab = _active;
        if (tab == null) return;
        var core = tab.WebView.CoreWebView2;

        if (!AddressBar.IsKeyboardFocused) AddressBar.Text = tab.Url;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
        ReloadIcon.SetResourceReference(WPath.DataProperty, tab.IsLoading ? "I_Close" : "I_Reload");
        ReloadButton.ToolTip = tab.IsLoading ? "Arrêter" : "Actualiser (F5)";

        var url = tab.Url;
        AddressIcon.SetResourceReference(WPath.DataProperty,
            url.StartsWith("https://") ? "I_Lock" : url.StartsWith("http://") ? "I_Warn" : "I_Globe");

        bool whitelisted = AdBlocker.IsWhitelisted(HostOf(url));
        bool shieldOn = App.Settings.AdBlock && !whitelisted;
        ShieldCount.Text = shieldOn ? tab.BlockedCount.ToString() : "off";
        ShieldIcon.Opacity = shieldOn ? 1 : 0.35;

        bool isFav = _favs.Any(f => f.Url == url);
        StarIcon.SetResourceReference(StyleProperty, isFav ? "IcoFill" : "Ico");
        StarButton.SetResourceReference(ForegroundProperty, isFav ? "Accent" : "TextMain");
        StarButton.ToolTip = isFav ? "Retirer des favoris (Ctrl+D)" : "Ajouter aux favoris (Ctrl+D)";
        StarButton.IsEnabled = url != "";

        Title = url == "" ? "Plume" : $"{tab.Title} – Plume";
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
            if (!_active.IsReady) _ = EnsureReady(_active);
            _active.WebView.Focus();
        }
        else if (e.Key == Key.Escape && _active != null)
        {
            AddressBar.Text = _active.Url;
            _active.WebView.Focus();
        }
    }

    void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBar.SelectAll();

    void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Premier clic = tout sélectionner (comme dans les vrais navigateurs)
        if (!AddressBar.IsKeyboardFocusWithin) { AddressBar.Focus(); e.Handled = true; }
    }

    /// <summary>Transforme le texte tapé en adresse, ou en recherche.</summary>
    static string ToUrl(string text)
    {
        if (Regex.IsMatch(text, @"^[a-zA-Z][a-zA-Z0-9+.-]*://")) return text;
        if (text.StartsWith("localhost") || Regex.IsMatch(text, @"^\d{1,3}(\.\d{1,3}){3}(:\d+)?(/.*)?$"))
            return "http://" + text;
        if (!text.Contains(' ') && Regex.IsMatch(text, @"^[^/\s]+\.[a-zA-Z]{2,}(:\d+)?(/.*)?$"))
            return "https://" + text;
        return App.Settings.SearchUrl + Uri.EscapeDataString(text);
    }

    static string? HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    // ───────────────────────── Menu principal ─────────────────────────

    void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MakeItem("Nouvel onglet", async () => await NewTab(HomeUrl()), "Ctrl+T"));
        var reopen = MakeItem("Rouvrir l'onglet fermé", async () => await ReopenClosedTab(), "Ctrl+Maj+T");
        reopen.IsEnabled = _closed.Count > 0;
        menu.Items.Add(reopen);

        // Les derniers onglets fermés, pour en rouvrir un en particulier
        int shown = 0;
        for (int i = _closed.Count - 2; i >= 0 && shown < 5; i--, shown++)
        {
            int fromEnd = _closed.Count - 1 - i;
            var s = _closed[i];
            var title = s.Title.Length > 38 ? s.Title[..38] + "…" : s.Title;
            menu.Items.Add(MakeItem("   " + title, async () => await ReopenClosedTab(fromEnd)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Téléchargements", () => ToggleFlyout("downloads"), "Ctrl+J"));
        menu.Items.Add(MakeItem("GX Cleaner", () => ToggleFlyout("cleaner"), "Ctrl+Maj+Suppr"));
        menu.Items.Add(MakeItem("GX Control", () => ToggleFlyout("control"), "Ctrl+Maj+G"));
        menu.Items.Add(MakeItem("Musique", () => ToggleFlyout("music"), "Ctrl+Maj+M"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Imprimer…", () => _active?.WebView.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser), "Ctrl+P"));
        menu.Items.Add(MakeItem("Réglages avancés (settings.json)", () => SettingsButton_Click(this, new RoutedEventArgs())));

        menu.PlacementTarget = MenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ───────────────────────── Bloqueur de pubs ─────────────────────────

    void ShieldButton_Click(object sender, RoutedEventArgs e)
    {
        var host = HostOf(_active?.Url ?? "");
        var menu = new ContextMenu();

        var global = new MenuItem { Header = "Bloqueur de pubs intégré", IsCheckable = true, IsChecked = App.Settings.AdBlock };
        global.Click += (_, _) =>
        {
            App.Settings.AdBlock = global.IsChecked;
            App.Settings.Save();
            _active?.WebView.CoreWebView2?.Reload();
        };
        menu.Items.Add(global);

        var ubo = new MenuItem { Header = "uBlock Origin", IsCheckable = true, IsChecked = App.Settings.UBlockExtension };
        ubo.Click += async (_, _) =>
        {
            App.Settings.UBlockExtension = ubo.IsChecked;
            App.Settings.Save();
            var profile = CurrentProfile();
            if (profile == null) return;
            if (ubo.IsChecked) await ExtensionManager.EnsureAsync(profile);
            else await ExtensionManager.RemoveAsync(profile);
            MessageBox.Show(
                ubo.IsChecked
                    ? "uBlock Origin est installé. Redémarre Plume pour qu'il soit actif partout."
                    : "uBlock Origin est retiré.", "Plume");
        };
        menu.Items.Add(ubo);

        if (host != null)
        {
            var site = host.StartsWith("www.") ? host[4..] : host;
            var off = new MenuItem
            {
                Header = $"Désactiver sur {site}", IsCheckable = true,
                IsChecked = AdBlocker.IsWhitelisted(host),
            };
            off.Click += (_, _) =>
            {
                if (off.IsChecked) App.Settings.AdBlockWhitelist.Add(site);
                else App.Settings.AdBlockWhitelist.RemoveAll(w => host.EndsWith(w, StringComparison.OrdinalIgnoreCase));
                App.Settings.Save();
                _active?.WebView.CoreWebView2?.Reload();
            };
            menu.Items.Add(off);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = $"{AdBlocker.Count:N0} domaines dans la liste", IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = "uBlock Origin : " + ExtensionManager.Status, IsEnabled = false });

        menu.PlacementTarget = ShieldButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ───────────────────────── Favoris ─────────────────────────

    async void Star_Click(object sender, RoutedEventArgs e) => await ToggleFavorite();

    async Task ToggleFavorite()
    {
        var tab = _active;
        if (tab == null || tab.Url == "") return;

        var existing = _favs.FirstOrDefault(f => f.Url == tab.Url);
        if (existing != null)
        {
            RemoveFavorite(existing);
            return;
        }

        var fav = new Favorite { Title = tab.Title, Url = tab.Url };
        var iconPath = Storage.IconPathFor(tab.Url);
        if (await tab.SaveFaviconAsync(iconPath)) fav.IconPath = iconPath;

        _favs.Add(fav);
        Storage.SaveFavorites(_favs);
        RenderFavorites();
        UpdateToolbar();
    }

    void RemoveFavorite(Favorite fav)
    {
        _favs.Remove(fav);
        try { if (fav.IconPath != "" && File.Exists(fav.IconPath)) File.Delete(fav.IconPath); } catch { }
        Storage.SaveFavorites(_favs);
        RenderFavorites();
        UpdateToolbar();
    }

    void MoveFavorite(Favorite fav, int delta)
    {
        int i = _favs.IndexOf(fav), j = i + delta;
        if (i < 0 || j < 0 || j >= _favs.Count) return;
        (_favs[i], _favs[j]) = (_favs[j], _favs[i]);
        Storage.SaveFavorites(_favs);
        RenderFavorites();
    }

    void RenderFavorites()
    {
        FavPanel.Children.Clear();
        foreach (var fav in _favs)
        {
            var button = new Button
            {
                Width = 42, Height = 42, Margin = new Thickness(0, 3, 0, 3),
                ToolTip = $"{fav.Title}\n{fav.Url}",
                Content = FavoriteIcon(fav),
            };
            button.SetResourceReference(StyleProperty, "FlatButton");
            button.Click += (_, _) => { _active?.Navigate(fav.Url); if (_active is { IsReady: false }) _ = EnsureReady(_active); };
            button.MouseUp += async (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle) await NewTab(fav.Url, activate: false);
            };

            var menu = new ContextMenu();
            menu.Items.Add(MakeItem("Ouvrir dans un nouvel onglet", async () => await NewTab(fav.Url)));
            menu.Items.Add(MakeItem("Monter", () => MoveFavorite(fav, -1)));
            menu.Items.Add(MakeItem("Descendre", () => MoveFavorite(fav, +1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeItem("Supprimer", () => RemoveFavorite(fav)));
            button.ContextMenu = menu;

            FavPanel.Children.Add(button);
        }
    }

    static MenuItem MakeItem(string header, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = header, InputGestureText = shortcut ?? "" };
        item.Click += (_, _) => action();
        return item;
    }

    UIElement FavoriteIcon(Favorite fav)
    {
        if (fav.IconPath != "" && File.Exists(fav.IconPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(fav.IconPath);
                bmp.DecodePixelWidth = 48;
                bmp.EndInit();
                bmp.Freeze();
                return new Image { Source = bmp, Width = 20, Height = 20 };
            }
            catch { }
        }

        // Pas d'icône : pastille avec la première lettre du site
        var name = HostOf(fav.Url)?.Replace("www.", "") ?? fav.Title;
        var letter = new TextBlock
        {
            Text = name.Length > 0 ? char.ToUpper(name[0]).ToString() : "?",
            FontWeight = FontWeights.SemiBold, FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
        };
        letter.SetResourceReference(TextBlock.FontFamilyProperty, "HeadFont");
        var circle = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = letter };
        circle.SetResourceReference(Border.BackgroundProperty, "Accent");
        return circle;
    }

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
        // Le profil est partagé : un seul onglet suffit pour l'appliquer à tous
        var core = _tabs.Select(t => t.WebView.CoreWebView2).FirstOrDefault(c => c != null);
        if (core != null) ApplyProfile(core);
        UpdateDarkButton();
    }

    void UpdateDarkButton()
    {
        DarkButton.Opacity = App.Settings.DarkSites ? 1 : 0.4;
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

    void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Save();
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Path.Combine(Settings.Folder, "settings.json")}\"")
            { UseShellExecute = true });
            MessageBox.Show("Redémarre Plume après avoir enregistré tes modifications.", "Plume");
        }
        catch { }
    }

    // ───────────────────────── Fenêtre ─────────────────────────

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Window_StateChanged(object? sender, EventArgs e)
    {
        // Une fenêtre sans bordure "déborde" de l'écran quand elle est agrandie : on compense
        RootBorder.Padding = WindowState == WindowState.Maximized && !_fullscreen ? new Thickness(8) : new Thickness(0);
        MaxIcon.SetResourceReference(WPath.DataProperty, WindowState == WindowState.Maximized ? "I_Restore" : "I_Max");
    }

    void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;

        var chrome = on ? Visibility.Collapsed : Visibility.Visible;
        Sidebar.Visibility = chrome;
        SideCol.Width = new GridLength(on ? 0 : 60);
        if (on) HideAllFlyouts(); // la musique continue de jouer, la fenêtre est seulement masquée
        TabRow.Height = new GridLength(on ? 0 : 38);
        ToolRow.Height = new GridLength(on ? 0 : 48);

        if (on)
        {
            _savedState = WindowState;
            _savedBounds = new Rect(Left, Top, Width, Height);
            WindowState = WindowState.Normal;
            // Couvre tout l'écran, barre des tâches comprise
            Left = 0; Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            Topmost = true;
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

    // ───────────────────────── Raccourcis clavier ─────────────────────────

    async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

        bool handled = true;
        if (ctrl && shift && key == Key.T) await ReopenClosedTab();
        else if (ctrl && shift && key == Key.M) ToggleFlyout("music");
        else if (ctrl && shift && key == Key.G) ToggleFlyout("control");
        else if (ctrl && shift && key == Key.Delete) ToggleFlyout("cleaner");
        else if (ctrl && key == Key.J) ToggleFlyout("downloads");
        else if (ctrl && key == Key.T) await NewTab(HomeUrl());
        else if (ctrl && key == Key.W) { if (_active != null) CloseTab(_active); }
        else if ((ctrl && key == Key.L) || key == Key.F6) { AddressBar.Focus(); AddressBar.SelectAll(); }
        else if (ctrl && key == Key.Tab) CycleTab(shift ? -1 : 1);
        else if (ctrl && key == Key.D) await ToggleFavorite();
        else if (key == Key.F5 || (ctrl && key == Key.R)) _active?.WebView.CoreWebView2?.Reload();
        else if (alt && key == Key.Left) _active?.WebView.CoreWebView2?.GoBack();
        else if (alt && key == Key.Right) _active?.WebView.CoreWebView2?.GoForward();
        else if (ctrl && key >= Key.D1 && key <= Key.D9)
        {
            int n = key - Key.D1;
            Select(key == Key.D9 ? _tabs[^1] : _tabs[Math.Min(n, _tabs.Count - 1)]);
        }
        else if (key == Key.Escape && _fullscreen) _ = _active?.WebView.CoreWebView2?.ExecuteScriptAsync("document.exitFullscreen()");
        else handled = false;

        if (handled) e.Handled = true;
    }
}
