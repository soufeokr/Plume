using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Ctrl+Tab comme dans Opera GX : tant que Ctrl est tenu, une bande de cartes montre les onglets ;
/// Tab avance, Maj+Tab recule, relâcher Ctrl ouvre l'onglet choisi (Échap annule).
/// L'ordre est celui des derniers onglets vus, pour passer en un geste à l'onglet d'avant.
/// </summary>
public partial class MainWindow
{
    Popup? _cycler;
    StackPanel? _cyclerRow;
    List<BrowserTab> _cyclerTabs = new();
    int _cyclerIndex;
    readonly List<BrowserTab> _cyclerOrder = new();

    /// <summary>Retient l'ordre des onglets vus (appelé à chaque changement d'onglet).</summary>
    void NoteTabSeen(BrowserTab tab)
    {
        _cyclerOrder.Remove(tab);
        _cyclerOrder.Insert(0, tab);
        _cyclerOrder.RemoveAll(t => !_tabs.Contains(t));
    }

    void CycleTabWithCards(int direction)
    {
        if (!App.Settings.TabCycler) { CycleTab(direction); return; }
        if (_cycler is { IsOpen: true })
        {
            _cyclerIndex = (_cyclerIndex + direction + _cyclerTabs.Count) % _cyclerTabs.Count;
            HighlightCycler();
            GxSounds.Play("HOVER");
            return;
        }

        var shown = _tabs.Where(t => t.Header.Visibility == Visibility.Visible || t == _active).ToList();
        if (_active == null || shown.Count < 2) return;
        // Derniers vus d'abord, puis les autres dans l'ordre de la barre
        _cyclerTabs = _cyclerOrder.Where(shown.Contains).Concat(shown.Where(t => !_cyclerOrder.Contains(t))).ToList();
        _cyclerTabs.Remove(_active);
        _cyclerTabs.Insert(0, _active);
        if (_cyclerTabs.Count > 12) _cyclerTabs = _cyclerTabs.Take(12).ToList(); // une seule rangée de cartes
        _cyclerIndex = direction > 0 ? 1 : _cyclerTabs.Count - 1;

        _cyclerRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var tab in _cyclerTabs)
        {
            var t = tab;
            var icon = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 14, 0, 10) };
            icon.SetResourceReference(Border.BackgroundProperty, "BgInput");
            icon.Child = t.Favicon != null
                ? new Image { Source = t.Favicon, Width = 28, Height = 28 }
                : Ui.Text(string.IsNullOrEmpty(t.Title) ? "?" : t.Title[..1].ToUpperInvariant(), 20, "Accent", head: true);
            if (icon.Child is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
            var title = Ui.Text(t.Title, 11.5, "TextMain");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.TextAlignment = TextAlignment.Center;
            title.MaxWidth = 128;
            title.Margin = new Thickness(8, 0, 8, 12);
            var stack = new StackPanel();
            stack.Children.Add(icon);
            stack.Children.Add(title);
            var card = new Border
            {
                Width = 144, Margin = new Thickness(5), BorderThickness = new Thickness(2), Child = stack, Cursor = Cursors.Hand,
                ToolTip = t.Url,
            };
            card.MouseLeftButtonUp += (_, _) => { _cyclerIndex = _cyclerTabs.IndexOf(t); CloseCycler(true); };
            _cyclerRow.Children.Add(card);
        }

        var frame = new Border { Padding = new Thickness(10), BorderThickness = new Thickness(1), Child = _cyclerRow };
        frame.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
        Ui.PopupFont(frame);
        _cycler = new Popup
        {
            Child = frame, PlacementTarget = WebHost, Placement = PlacementMode.Center, AllowsTransparency = true,
            StaysOpen = true, PopupAnimation = PopupAnimation.Fade,
        };
        HighlightCycler();
        _cycler.IsOpen = true;
        GxSounds.Play("TAB_SLASH");
    }

    void HighlightCycler()
    {
        if (_cyclerRow == null) return;
        for (int i = 0; i < _cyclerRow.Children.Count; i++)
        {
            var card = (Border)_cyclerRow.Children[i];
            bool on = i == _cyclerIndex;
            card.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "BgPanel");
            card.SetResourceReference(Border.BackgroundProperty, on ? "BgHover" : "BgPanel");
        }
    }

    /// <summary>Referme la bande ; <paramref name="choose"/> = ouvrir l'onglet en surbrillance.</summary>
    void CloseCycler(bool choose)
    {
        if (_cycler == null) return;
        _cycler.IsOpen = false;
        _cycler = null;
        if (choose && _cyclerIndex >= 0 && _cyclerIndex < _cyclerTabs.Count && _tabs.Contains(_cyclerTabs[_cyclerIndex]))
            Select(_cyclerTabs[_cyclerIndex]);
        _cyclerTabs = new();
    }

    void CyclerKeyUp(object sender, KeyEventArgs e)
    {
        if (_cycler == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl) CloseCycler(true);
    }
}
