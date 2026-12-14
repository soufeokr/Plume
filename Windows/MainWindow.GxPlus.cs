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
        BrowserTab.ExtraScripts = _ => App.Settings.VideoPopout ? new[] { GxPage.VideoPopoutScript } : Array.Empty<string>();
        BrowserTab.PageReady += ApplyPageStyles;
        BrowserTab.PageReady += OnPageReadyHistory;

        // Sons de l'interface : tous les boutons de Plume (fenêtres flottantes comprises)
        _ = GxSounds.InitAsync();
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler(OnAnyClick), true);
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
            foreach (var tab in _tabs) tab.ApplyBackgroundMode();
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        GxMods.Changed += OnModsChangedEvent;
        AddEasySetupButton();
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
        if (sender is RepeatButton) return; // flèches et pistes des barres de défilement
        if (sender is RadioButton) GxSounds.Play("SWITCH_TOGGLE");
        else if (sender is ToggleButton toggle) GxSounds.Play(toggle.IsChecked == true ? "FEATURE_SWITCH_ON" : "FEATURE_SWITCH_OFF");
        else if (sender is FrameworkElement fe && fe.Style != null && fe.Style == TryFindResource("AccentButton")) GxSounds.Play("IMPORTANT_CLICK");
        else GxSounds.Play("CLICK");
        BackgroundMusic.Bump(0.07);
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
        battery.Click += (_, _) =>
        {
            App.Settings.BatterySaverMode = App.Settings.BatterySaverMode switch { "auto" => "on", "on" => "off", _ => "auto" };
            App.Settings.Save();
            BatterySaver.Update();
            ShowBattery();
        };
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
        bool max = WindowState == WindowState.Maximized || _fullscreen;
        var frame = App.Settings.WindowFrame;
        RootBorder.BorderThickness = frame == "outer" && !max ? new Thickness(1) : new Thickness(0);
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
        OpenSettings();
        if (page != null) Dispatcher.BeginInvoke(new Action(() => _settingsWindow?.ShowPage(page)));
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
}
