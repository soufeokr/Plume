using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace Plume;

/// <summary>
/// Panic Button d'Opera GX : F12 coupe le son, met les vidéos en pause et cache tout Plume derrière un site sage
/// (réglable dans Easy Setup). F12 à nouveau ramène les onglets tels qu'ils étaient.
/// </summary>
public partial class MainWindow
{
    bool _panic, _panicBusy;
    Grid? _panicLayer;
    WebView2? _panicView;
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
        if (_env == null || RootBorder.Child is not Grid root) return;
        _panic = true;
        _panicBusy = true;
        try
        {
            if (_fullscreen) SetFullscreen(false);
            HideAllFlyouts();
            CloseTabPopup();

            // Silence : chaque onglet est coupé et ses vidéos mises en pause
            foreach (var tab in _tabs)
            {
                var core = tab.WebView.CoreWebView2;
                if (core == null) continue;
                if (!core.IsMuted) { core.IsMuted = true; _panicMuted.Add(tab); }
                _ = core.ExecuteScriptAsync(GxPage.PauseMedia);
            }
            if (_music?.CoreWebView2 is { } player)
            {
                if (!player.IsMuted) { player.IsMuted = true; _panicMutedPlayer = true; }
                _ = player.ExecuteScriptAsync(GxPage.PauseMedia);
            }
            foreach (var panel in _sitePanels.Values)
                if (panel.Core is { } c) _ = c.ExecuteScriptAsync(GxPage.PauseMedia);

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

            _panicView = new WebView2();
            host.Child = _panicView;
            await _panicView.EnsureCoreWebView2Async(_env);
            if (!_panic || _panicView?.CoreWebView2 == null) return;
            var core2 = _panicView.CoreWebView2;
            core2.DocumentTitleChanged += (_, _) => { if (_panic) Title = core2.DocumentTitle; };
            core2.NewWindowRequested += (_, e) => { e.Handled = true; core2.Navigate(e.Uri); };
            core2.Navigate(App.Settings.PanicUrl);
            _panicView.Focus();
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
        var hint = Ui.Text("F12 pour revenir", 11, "TextDim");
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

        foreach (var tab in _panicMuted)
            if (tab.WebView.CoreWebView2 is { } core) core.IsMuted = false;
        _panicMuted.Clear();
        if (_panicMutedPlayer && _music?.CoreWebView2 is { } player) player.IsMuted = false;
        _panicMutedPlayer = false;

        UpdateToolbar();
        _active?.WebView.Focus();
    }
}
