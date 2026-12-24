using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Plume;

/// <summary>
/// Fonctions d'Opera GX ajoutées à Plume (voir docs/OPERA-GX.md) : Easy Setup, GX Mods, sons du navigateur et du
/// clavier, musique d'ambiance, shaders, Video Popout, page de démarrage Speed Dial, économiseur de batterie.
/// </summary>
public partial class MainWindow
{
    Button? _easySetupButton;
    EasySetupPanel? _easySetupPanel;
    DispatcherTimer? _startRefreshTimer;
    bool _sessionRestored;

    /// <summary>Appelé au démarrage, avant la création des onglets.</summary>
    void InitGxPlus()
    {
        StartPage.Prepare();
        BrowserTab.IsolatedBindings = ChromeExtensions.Bindings;
        BrowserTab.IsolatedScripts = ChromeExtensions.IsolatedScripts;
        BrowserTab.ExtraScripts = tab =>
        {
            var list = new List<string>();
            try
            {
            // Scripts et styles des extensions Chrome installées, en premier (pont externally_connectable avant tout script de la page)
            // Onglet privé : pas d'extension, comme Chrome sans l'autorisation « navigation privée »
            if (!tab.IsPrivate) list.AddRange(ChromeExtensions.Scripts());
            if (App.Settings.VideoPopout) list.Add(GxPage.VideoPopoutScript);
            // WebRTC par relais seulement, quand un VPN (extension) le demande (voir ExtensionNet)
            if (ExtensionNet.WebRtcGuardScript() is { } rtc) list.Add(rtc);
            }
            catch (Exception ex) { ChromeExtensions.Log("Scripts de page : " + ex); }
            return list;
        };
        Action refreshExtensionScripts = () => Dispatcher.BeginInvoke(new Action(async () =>
        {
            foreach (var tab in _tabs.ToList()) { try { await tab.RefreshExtraScriptsAsync(); } catch { } }
        }));
        ChromeExtensions.Changed += refreshExtensionScripts;
        // Scripts déclarés par une extension à l'exécution (chrome.scripting.registerContentScripts)
        ChromeExtensions.ScriptsChanged += refreshExtensionScripts;
        ExtensionNet.PageScriptsChanged += refreshExtensionScripts;
        BrowserTab.PageCrashed += tab => { if (_tabs.Contains(tab)) ShowToast($"« {tab.Title} » plante en boucle : actualise la page (F5) pour réessayer.", 7000); };
        BrowserTab.PageReady += ApplyPageStyles;
        BrowserTab.PageReady += OnPageReadyHistory;

        Wheel.Install();
        Touchpad.Host = WebHost;
        Touchpad.TabOf = page => _active is { } tab && tab.Browser == page ? tab : null;
        Wheel.Zoomed = page => { if (_tabs.FirstOrDefault(t => t.Browser == page) is { } tab) _ = SyncWheelZoomAsync(tab); };

        // Sons de l'interface : tous les boutons de Plume (fenêtres flottantes comprises)
        _ = GxSounds.InitAsync();
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler(OnAnyClick), true);
        // Filet de sécurité : un bouton relâché sous la souris déclenche toujours son clic
        // (certains boutons d'accent ne recevaient plus leur clic quand la souris avait été capturée ailleurs)
        EventManager.RegisterClassHandler(typeof(Button), PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnButtonRelease), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), MouseEnterEvent, new MouseEventHandler(OnAnyHover), true);

        // Clavier : sons et Panic Button, même quand une page a le focus
        // (le son est joué juste après : le crochet clavier doit rendre la main tout de suite)
        KeyboardHook.Typed = kind => Dispatcher.BeginInvoke(new Action(() =>
        {
            GxSounds.Key(kind);
            BackgroundMusic.Bump(0.035);
        }));
        // Le crochet clavier n'est posé que si les sons du clavier sont activés (F12 passe par les raccourcis de la fenêtre)
        UpdateKeyboardHook();

        // Musique d'ambiance : elle se tait dès qu'autre chose joue du son ou que Plume n'est plus au premier plan
        BackgroundMusic.ShouldDuck = () =>
            _panic || BatterySaver.Active || WindowState == WindowState.Minimized ||
            !(IsActive || _flyouts.Values.Any(f => f.IsActive)) ||
            _tabs.Any(t => t.IsPlayingAudio) || _player?.IsPlaying == true ||
            _sitePanels.Values.Any(p => p.IsPlayingAudio);
        BackgroundMusic.Apply();

        // Économiseur de batterie : branché / sur batterie
        BatterySaver.Update();
        BatterySaver.Changed += () =>
        {
            StartPage.WriteConfig();
            ScheduleStartRefresh();
            FollowScreen();
            foreach (var tab in _tabs) { tab.ApplyBackgroundMode(); tab.RearmTimers(); }
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        GxMods.Changed += OnModsChangedEvent;
        AddEasySetupButton();
        ApplyGxChrome();
        InitExtensions();
        Closed += (_, _) =>
        {
            KeyboardHook.Remove();
            BackgroundMusic.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        };
    }

    /// <summary>Sons du clavier activés : on écoute les touches pendant que Plume est au premier plan ; sinon rien.</summary>
    internal void UpdateKeyboardHook()
    {
        if (App.Settings.KeyboardSounds) KeyboardHook.Install();
        else KeyboardHook.Remove();
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(BatterySaver.Update));

    // ───────── Sons ─────────

    void OnAnyClick(object sender, RoutedEventArgs e)
    {
        _lastClickSource = sender;
        _lastClickAt = DateTime.UtcNow;
        if (sender is RepeatButton) return; // flèches et pistes des barres de défilement
        if (sender is RadioButton) GxSounds.Play("SWITCH_TOGGLE");
        else if (sender is ToggleButton toggle) GxSounds.Play(toggle.IsChecked == true ? "FEATURE_SWITCH_ON" : "FEATURE_SWITCH_OFF");
        else if (sender is FrameworkElement fe && fe.Style != null && fe.Style == TryFindResource("AccentButton")) GxSounds.Play("IMPORTANT_CLICK");
        else GxSounds.Play("CLICK");
        BackgroundMusic.Bump(0.07);
    }

    static DateTime _lastClickAt;
    static object? _lastClickSource;

    void OnButtonRelease(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button b || !b.IsEnabled || b.ClickMode != ClickMode.Release) return;
        if (b.Style == null || b.Style != TryFindResource("AccentButton")) return;
        var p = e.GetPosition(b);
        if (p.X < 0 || p.Y < 0 || p.X > b.ActualWidth || p.Y > b.ActualHeight) return;
        // Clic normal en cours (le bouton a la souris et est enfoncé) : WPF s'en charge
        if (b.IsPressed && b.IsMouseCaptured) return;
        // Sinon on déclenche le clic nous-mêmes, une seule fois
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(_lastClickSource, b) && (DateTime.UtcNow - _lastClickAt).TotalMilliseconds < 400) return;
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
        }));
    }

    void OnAnyHover(object sender, MouseEventArgs e)
    {
        if (sender is ButtonBase { IsEnabled: true } and not RepeatButton && e.LeftButton == MouseButtonState.Released) GxSounds.Play("HOVER");
    }

    // ───────── Easy Setup ─────────

    void AddEasySetupButton()
    {
        if (DarkButton.Parent is not Panel parent) return;
        var icon = Ui.Icon("I_Sliders");
        _easySetupButton = new Button { Content = icon, ToolTip = "Configuration facile : thème, fond d'écran, mods, sons, shaders" };
        _easySetupButton.SetResourceReference(StyleProperty, "ToolButton");
        _easySetupButton.Click += (_, _) => ToggleFlyout("easysetup");
        parent.Children.Insert(parent.Children.IndexOf(DarkButton), _easySetupButton);

        // Économiseur de batterie (allumé quand il est actif) et capture de la page, comme dans la barre d'Opera GX
        var battery = new Button { Content = Ui.Icon("I_Eco"), ToolTip = "Économiseur de batterie" };
        battery.SetResourceReference(StyleProperty, "ToolButton");
        void ShowBattery()
        {
            battery.Tag = BatterySaver.Active ? "on" : null;
            battery.ToolTip = "Économiseur de batterie : " + (App.Settings.BatterySaverMode switch
            {
                "on" => "toujours", "off" => "jamais", _ => "sur batterie",
            }) + (BatterySaver.Active ? " (actif)" : "") + "\nClic : changer";
        }
        // Comme GX : un clic ouvre la fenêtre de l'économiseur (temps restant + interrupteur), il ne change rien tout seul
        battery.Click += (_, _) => ShowBatteryPopup(battery);
        BatterySaver.Changed += ShowBattery;
        ShowBattery();
        parent.Children.Insert(parent.Children.IndexOf(_easySetupButton), battery);

        // Téléchargements dans la barre d'outils, dès qu'il y en a (Opera GX)
        if (BrowserTab.Horizontal)
        {
            var dl = new Button { Content = Ui.Icon("I_Download"), ToolTip = "Téléchargements (Ctrl+J)", Visibility = Visibility.Collapsed };
            dl.SetResourceReference(StyleProperty, "ToolButton");
            dl.Click += (_, _) => ToggleFlyout("downloads");
            void ShowDl()
            {
                dl.Visibility = _downloads.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                dl.Tag = _downloads.ActiveCount > 0 ? "on" : null;
            }
            _downloads.Changed += () => Dispatcher.BeginInvoke(new Action(ShowDl));
            _downloads.Items.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(ShowDl));
            parent.Children.Insert(parent.Children.IndexOf(_easySetupButton), dl);
        }

        // « Ajouter à Plume » sur une page d'extension du Chrome Web Store ou d'Opera addons
        _storeButton = Ui.TextButton("Ajouter à Plume", "AccentButton", async (_, _) =>
        {
            var url = _active?.Url ?? "";
            _storeButton!.IsEnabled = false;
            _storeButton.Content = "Installation…";
            try
            {
                var button = _storeButton;
                var progress = new Progress<string>(p => button.Content = p);
                var name = await Task.Run(() => ChromeExtensions.InstallFromStoreAsync(url, progress));
                GxSounds.Reset();
                GxSounds.Play("LEVEL_UPGRADE");
                ShowToast($"« {name} » est installée dans Plume. Actualise la page où tu veux l'utiliser.");
            }
            catch (Exception ex) { ShowToast("Impossible d'installer : " + ex.Message, 6000); }
            finally { _storeButton.IsEnabled = true; _storeButton.Content = "Ajouter à Plume"; }
        });
        _storeButton.Height = 28;
        _storeButton.Padding = new Thickness(12, 0, 12, 0);
        _storeButton.Margin = new Thickness(4, 0, 6, 0);
        _storeButton.Visibility = Visibility.Collapsed;
        parent.Children.Insert(parent.Children.IndexOf(_easySetupButton), _storeButton);

        var snapshot = new Button { Content = Ui.Icon("I_Camera"), ToolTip = "Capture de la page (Ctrl+Maj+S)" };
        snapshot.SetResourceReference(StyleProperty, "ToolButton");
        snapshot.Click += (_, _) => _ = TakeSnapshot();
        var bar = parent.Children.OfType<Border>().FirstOrDefault(b => b.Width == 2);
        parent.Children.Insert(bar != null ? parent.Children.IndexOf(bar) : 0, snapshot);

        var endBar = new Border { Width = 2, Height = 22, Margin = new Thickness(6, 0, 2, 0) };
        endBar.SetResourceReference(Border.BackgroundProperty, "Accent");
        parent.Children.Add(endBar);
    }

    UIElement EasySetup() => _easySetupPanel ??= new EasySetupPanel(this);

    internal void GxOpenSettings()
    {
        if (_flyouts.TryGetValue("easysetup", out var fly) && !fly.IsPinned) fly.Hide();
        OpenSettings();
    }

    internal void GxOpenUrl(string url)
    {
        if (_flyouts.TryGetValue("easysetup", out var fly) && !fly.IsPinned) fly.Hide();
        _ = NewTab(url);
    }

    internal void GxToggleFavoritesBar() => ToggleFavoritesBar();
    internal void GxToggleFlyout(string key) => ToggleFlyout(key);

    Button? _storeButton;
    string? _pendingSettingsPage;

    /// <summary>Le bouton « Ajouter à Plume » n'apparaît que sur la page d'une extension d'un magasin.</summary>
    void UpdateStoreButton(string url)
    {
        if (_storeButton == null) return;
        _storeButton.Visibility = ChromeExtensions.StoreDownload(url) != null && !url.StartsWith("https://clients2") ? Visibility.Visible : Visibility.Collapsed;
    }
    /// <summary>Un réglage des scripts de page a changé (mode sombre forcé…) : appliqué tout de suite, page active rechargée.</summary>
    internal void ApplyPageScripts()
    {
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            foreach (var tab in _tabs.ToList()) { try { await tab.RefreshExtraScriptsAsync(); } catch { } }
            try { _active?.Reload(); } catch { }
        }));
    }

    /// <summary>Mode sombre forcé activé ou coupé : coupé sur place dans les pages ouvertes, activé en rechargeant l'onglet affiché.</summary>
    internal void ApplyNightMode()
    {
        bool on = NightMode.Enabled;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            foreach (var tab in _tabs.ToList()) if (tab != _active) _ = tab.RefreshExtraScriptsAsync();
            if (_active is { } first) await first.RefreshExtraScriptsAsync(); // avant un rechargement éventuel
            // L'onglet affiché d'abord ; une page qui ne répond pas ne retarde pas les autres
            bool live = true;
            if (_active is { } shown) { try { var t = shown.SetNightAsync(on); live = await Task.WhenAny(t, Task.Delay(2000)) != t || t.Result; /* page occupée : pas de rechargement, elle suivra */ } catch { } }
            foreach (var tab in _tabs.ToList()) if (tab != _active) _ = tab.SetNightAsync(on).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            if (on && !live) { try { _active?.Reload(); } catch { } }
        }));
    }

    internal void FocusActivePage() { if (_active != null) _active.FocusPage(); else Focus(); }
    internal Task GxOpenUrlTab(string url) => NewTab(url);

    /// <summary>« Mise à jour et récupération » : page à part, comme dans Opera GX.</summary>
    internal void OpenUpdatePage() => _ = OpenInternalTab("plume://update", "Mise à jour et récupération", "\uE895", () => new UpdatePage(this));

    /// <summary>Choisit un shader (Aucun = "").</summary>
    internal void GxSetShader(string id)
    {
        App.Settings.Shader = id;
        App.Settings.Save();
        GxApplyPageStyles();
        LightExtraTool("shaders", id != "");
    }

    Border? _innerFrame;

    /// <summary>
    /// « Afficher le cadre de la fenêtre » d'Opera GX : liseré d'accent autour de la fenêtre (Extérieur), autour de
    /// la page seulement (Intérieur), ou aucun.
    /// </summary>
    internal void ApplyWindowFrame()
    {
        var frame = App.Settings.WindowFrame;
        // Le cadre « Extérieur » d'Opera GX est dessiné par-dessus (dégradé, coin coupé), y compris fenêtre agrandie
        RootBorder.BorderThickness = new Thickness(0);
        UpdateGxFrame();
        if (_innerFrame == null && WebHost.Parent is Grid host)
        {
            _innerFrame = new Border { BorderThickness = new Thickness(1), IsHitTestVisible = false };
            _innerFrame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            Grid.SetColumn(_innerFrame, Grid.GetColumn(WebHost));
            host.Children.Add(_innerFrame);
        }
        if (_innerFrame != null)
        {
            _innerFrame.Margin = WebHost.Margin;
            _innerFrame.Visibility = frame == "inner" && !_fullscreen ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    internal void GxOpenAndroid() => OpenAndroidPopup();

    /// <summary>Ouvre l'onglet Paramètres, éventuellement sur une rubrique (« fonctionnalites », « confidentialite »…).</summary>
    internal void GxOpenSettingsPage(string? page = null)
    {
        // Onglet déjà ouvert : on change de rubrique ; sinon la rubrique est choisie à la création de la page
        if (page != null && _tabs.Any(t => t.InternalUrl == "plume://parametres")) _settingsWindow?.ShowPage(page);
        else _pendingSettingsPage = page;
        OpenSettings();
    }
    internal void GxOpenEasySetup() => ShowFlyout("easysetup");

    /// <summary>Clair, Sombre, ou Auto (comme le thème des applications de Windows).</summary>
    internal void SetThemeMode(string mode)
    {
        var s = App.Settings;
        if (!ThemeManager.Current.IsLight) s.LastDarkTheme = ThemeManager.Current.Key;
        s.ThemeMode = mode;
        s.Save();
        SelectTheme(Theme.Find(App.ThemeForMode()));
    }

    /// <summary>Couleurs changées (accent, couleur secondaire, mod) : toute l'interface et les pages suivent.</summary>
    internal void GxApplyLook() => ThemeManager.Apply(Theme.Find(App.Settings.Theme));

    /// <summary>Un mod a été installé, activé, désactivé ou retiré.</summary>
    internal void GxModsChanged()
    {
        GxApplyLook();        // thème du mod (et page de démarrage, shaders, styles de sites)
        BackgroundMusic.Apply();
        StartPage.WriteConfig();
        ScheduleStartRefresh();
    }

    void OnModsChangedEvent() => Dispatcher.BeginInvoke(new Action(GxModsChanged));

    /// <summary>Recharge les pages de démarrage ouvertes, une seule fois après une série de changements.</summary>
    void ScheduleStartRefresh()
    {
        _startRefreshTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Background, (_, _) =>
        {
            _startRefreshTimer!.Stop();
            StartPage.WriteConfig();
            RefreshStartPages();
        }, Dispatcher);
        _startRefreshTimer.Stop();
        _startRefreshTimer.Start();
    }

    // ───────── Styles des pages : shaders et GX Mods ─────────

    void ApplyPageStyles(BrowserTab tab)
    {
        if (!tab.IsReady) return;
        var css = GxPage.ShaderCss() + GxMods.PageCss(tab.RawUrl, ThemeManager.Accent, Theme.Parse(ThemeManager.Current.BgPanel));
        if (css == "" && !tab.HasGxStyle) return;
        tab.HasGxStyle = css != "";
        tab.RunScript(GxPage.StyleScript(css));
    }

    internal void GxApplyPageStyles()
    {
        foreach (var tab in _tabs) ApplyPageStyles(tab);
    }

    // ───────── Économiseur de batterie : fenêtre de GX ─────────

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>Temps restant sur batterie selon Windows (null : sur secteur, pas de batterie ou estimation en cours).</summary>
    static (TimeSpan? Left, int Percent, bool Plugged) BatteryState()
    {
        if (!GetSystemPowerStatus(out var st)) return (null, -1, true);
        bool plugged = st.ACLineStatus == 1;
        int pct = st.BatteryLifePercent <= 100 ? st.BatteryLifePercent : -1;
        TimeSpan? left = !plugged && st.BatteryLifeTime > 0 ? TimeSpan.FromSeconds(st.BatteryLifeTime) : null;
        return (left, pct, plugged);
    }

    System.Windows.Controls.Primitives.Popup? _batteryPopup;

    void ShowBatteryPopup(Button anchor)
    {
        if (_batteryPopup?.IsOpen == true) { _batteryPopup.IsOpen = false; return; }
        var stack = new StackPanel();

        var head = new DockPanel();
        var toggle = Gx.Toggle(App.Settings.BatterySaverMode == "on" || BatterySaver.Active, on =>
        {
            App.Settings.BatterySaverMode = on ? "on" : "off";
            App.Settings.Save();
            BatterySaver.Update();
        });
        DockPanel.SetDock(toggle, Dock.Right);
        head.Children.Add(toggle);
        var title = new TextBlock { Text = "ÉCONOMISEUR DE BATTERIE", FontSize = 12.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        head.Children.Add(title);
        stack.Children.Add(head);

        // Grand compteur « 6 H 43 MIN », comme GX
        var (left, pct, plugged) = BatteryState();
        var big = new TextBlock { FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        big.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        big.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        void Part(string number, string unit)
        {
            big.Inlines.Add(new System.Windows.Documents.Run(number));
            big.Inlines.Add(new System.Windows.Documents.Run(" " + unit + " ") { FontSize = 13 });
        }
        if (left is TimeSpan t)
        {
            if (t.TotalHours >= 1) Part(((int)t.TotalHours).ToString(), "H");
            Part(t.Minutes.ToString(), "MIN");
        }
        else big.Text = pct >= 0 ? pct + " %" : "—";
        stack.Children.Add(big);
        var sub = new TextBlock
        {
            Text = left != null ? "temps restant" : plugged ? (pct >= 0 ? "branché sur secteur" : "pas de batterie détectée") : "estimation en cours…",
            FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 16),
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        stack.Children.Add(sub);

        var info = new TextBlock
        {
            Text = "Économisez la batterie et naviguez jusqu'à 50 % plus longtemps.", FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        info.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        stack.Children.Add(info);

        var auto = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var autoToggle = Gx.Toggle(App.Settings.BatterySaverMode == "auto", on =>
        {
            App.Settings.BatterySaverMode = on ? "auto" : "off";
            App.Settings.Save();
            BatterySaver.Update();
        });
        DockPanel.SetDock(autoToggle, Dock.Right);
        auto.Children.Add(autoToggle);
        var autoText = new TextBlock { Text = "Activer automatiquement sur batterie", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        autoText.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        auto.Children.Add(autoText);
        stack.Children.Add(auto);

        var card = new Border { Child = stack, Width = 300 };
        card.SetResourceReference(StyleProperty, "PopupCard");
        _batteryPopup = new System.Windows.Controls.Primitives.Popup
        {
            Child = card, PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            HorizontalOffset = -260, VerticalOffset = 6, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade,
        };
        _batteryPopup.IsOpen = true;
    }
}
