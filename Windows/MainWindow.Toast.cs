using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace Plume;

/// <summary>Petit message qui apparaît en bas de la page quelques secondes (« Extension installée », etc.).</summary>
public partial class MainWindow
{
    Popup? _toast;

    internal void ShowToast(string message, int milliseconds = 3500)
    {
        if (!IsVisible) return;
        _toast?.SetValue(Popup.IsOpenProperty, false);

        var text = Ui.Text(message, 13, "TextMain");
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        text.MaxWidth = 460;
        var dot = Ui.Icon("I_Check", "IcoSm");
        dot.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        dot.Margin = new Thickness(0, 0, 10, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(text);
        var card = new Border { Child = row, Padding = new Thickness(16, 11, 18, 11), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        Ui.PopupFont(card);

        var popup = new Popup
        {
            Child = card, AllowsTransparency = true, PlacementTarget = WebHost, Placement = PlacementMode.Custom,
            StaysOpen = true, Focusable = false, PopupAnimation = PopupAnimation.Fade,
        };
        popup.CustomPopupPlacementCallback = (size, target, _) => new[]
        {
            new CustomPopupPlacement(new Point((target.Width - size.Width) / 2, target.Height - size.Height - 24), PopupPrimaryAxis.None),
        };
        _toast = popup;
        popup.IsOpen = true;

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); popup.IsOpen = false; if (_toast == popup) _toast = null; };
        timer.Start();
        card.MouseLeftButtonDown += (_, _) => popup.IsOpen = false;
    }
}
