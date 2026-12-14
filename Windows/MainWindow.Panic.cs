using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Panic Button d'Opera GX : F12 coupe le son, met les vidéos en pause et cache tout Plume derrière un site sage
/// (réglable dans Easy Setup). F12 à nouveau ramène les onglets tels qu'ils étaient.
/// </summary>
public partial class MainWindow
{
    bool _panic, _panicBusy;
    Grid? _panicLayer;
    ChromiumWebBrowser? _panicView;
    readonly List<(UIElement Element, Visibility Visibility)> _panicHidden = new();
    readonly List<BrowserTab> _panicMuted = new();
    bool _panicMutedPlayer;

    void TogglePanic()
    {
        if (_panicBusy) return;
        if (_panic) EndPanic();
        else _ = StartPanicAsync();
    }

    async Task StartPanicAsync()
    {
        if (RootBorder.Child is not Grid root) return;
        _panic = true;
        _panicBusy = true;
        try
        {
            if (_fullscreen) SetFullscreen(false);
            HideAllFlyouts();
            CloseTabPopup();

            // Silence : chaque onglet est coupé et ses vidéos mises en pause
            foreach (var tab in _tabs.Where(t => t.IsReady))
            {
                if (!tab.IsMuted) { tab.SetMuted(true); _panicMuted.Add(tab); }
                tab.RunScript(GxPage.PauseMedia);
            }
            if (_player?.Web is { IsCreated: true } player)
            {
                if (!player.IsMuted) { player.SetMuted(true); _panicMutedPlayer = true; }
                player.RunScript(GxPage.PauseMedia);
            }
            foreach (var panel in _sitePanels.Values) panel.RunScript(GxPage.PauseMedia);

            // Tout Plume est caché (les pages web aussi : elles sont dans les éléments masqués)
            _panicHidden.Clear();
            foreach (UIElement child in root.Children)
            {
                _panicHidden.Add((child, child.Visibility));
                child.Visibility = Visibility.Hidden;
            }

            _panicLayer = BuildPanicLayer(out var host);
            Grid.SetRowSpan(_panicLayer, Math.Max(1, root.RowDefinitions.Count));
            root.Children.Add(_panicLayer);
            Title = "Wikipédia";

            var view = new ChromiumWebBrowser(App.Settings.PanicUrl) { RequestHandler = new PlumeRequestHandler() };
            view.LifeSpanHandler = new PlumeLifeSpanHandler { Popup = (url, _, _) => Engine.OnUi(() => view.LoadUrl(url)) };
            view.TitleChanged += (_, e) => { if (_panic && e.NewValue is string t && t != "") Title = t; };
            _panicView = view;
            host.Child = view;
            view.Focus();
            await Task.CompletedTask;
        }
        catch { }
        finally { _panicBusy = false; }
    }

    /// <summary>Fausse fenêtre de navigateur toute simple : un onglet, une adresse, la page sage.</summary>
    Grid BuildPanicLayer(out Border host)
    {
        var layer = new Grid();
        layer.SetResourceReference(Panel.BackgroundProperty, "BgDeep");
        layer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        layer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { LastChildFill = true };
        bar.SetResourceReference(Panel.BackgroundProperty, "BgPanel");
        var logo = new Border { Width = 48, Child = Logo.Create(ThemeManager.Current, ThemeManager.Accent, 22, withBackground: false) };
        DockPanel.SetDock(logo, Dock.Left);
        bar.Children.Add(logo);

        Uri.TryCreate(App.Settings.PanicUrl, UriKind.Absolute, out var u);
        var tab = new Border
        {
            Width = 220, Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(6, 6, 0, 0),
            Padding = new Thickness(12, 0, 12, 0), Child = Ui.Text(u?.Host ?? "Wikipédia", 12.5),
        };
        tab.SetResourceReference(Border.BackgroundProperty, "BgDeep");
        DockPanel.SetDock(tab, Dock.Left);
        bar.Children.Add(tab);
        var hint = Ui.Text((App.Settings.PanicKey == "Scroll" ? "Arrêt défil" : App.Settings.PanicKey) + " pour revenir", 11, "TextDim");
        hint.Margin = new Thickness(0, 0, 14, 0);
        hint.Opacity = 0.35;
        DockPanel.SetDock(hint, Dock.Right);
        bar.Children.Add(hint);
        bar.Children.Add(new Border());

        host = new Border();
        Grid.SetRow(host, 1);
        layer.Children.Add(bar);
        layer.Children.Add(host);
        return layer;
    }

    void EndPanic()
    {
        if (!_panic) return;
        _panic = false;
        if (RootBorder.Child is Grid root && _panicLayer != null) root.Children.Remove(_panicLayer);
        try { _panicView?.Dispose(); } catch { }
        _panicView = null;
        _panicLayer = null;
        foreach (var (element, visibility) in _panicHidden) element.Visibility = visibility;
        _panicHidden.Clear();

        foreach (var tab in _panicMuted) tab.SetMuted(false);
        _panicMuted.Clear();
        if (_panicMutedPlayer) _player?.Web.SetMuted(false);
        _panicMutedPlayer = false;

        UpdateToolbar();
        _active?.FocusPage();
    }

    /// <summary>Touche choisie pour le Panic Button (F12 par défaut, comme Opera GX).</summary>
    static bool IsPanicKey(System.Windows.Input.Key key) => App.Settings.PanicKey switch
    {
        "F9" => key == System.Windows.Input.Key.F9,
        "F10" => key == System.Windows.Input.Key.F10,
        "Pause" => key == System.Windows.Input.Key.Pause,
        "Scroll" => key == System.Windows.Input.Key.Scroll,
        _ => key == System.Windows.Input.Key.F12,
    };
}
