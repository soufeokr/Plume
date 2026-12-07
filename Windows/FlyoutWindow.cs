using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Plume;

/// <summary>
/// Fenêtre flottante (musique, téléchargements, nettoyeur, GX Control…).
/// Elle s'affiche AU-DESSUS de la page au lieu de la pousser, comme dans Opera GX,
/// et se range d'elle-même quand on clique ailleurs (sauf si on l'épingle).
/// C'est une vraie fenêtre : un contrôle WPF ne peut pas passer devant une page WebView2.
/// </summary>
public class FlyoutWindow : Window
{
    bool _pinned;
    readonly Button _pinButton;

    /// <summary>Moment où la fenêtre a été masquée (sert à ignorer le clic qui la referme).</summary>
    public DateTime HiddenAt { get; private set; } = DateTime.MinValue;
    public bool IsPinned => _pinned;
    public event Action<bool>? VisibilityChangedTo;

    public FlyoutWindow(Window owner, string title, string iconKey, UIElement content, double width, double height)
    {
        Owner = owner;
        Width = width;
        Height = height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "BgPanel");
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "TextMain");

        var titleText = Ui.Text(title.ToUpperInvariant(), 12, "TextMain", head: true, weight: FontWeights.SemiBold);
        var icon = Ui.Icon(iconKey, "IcoSm");
        icon.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 8, 0);

        _pinButton = Ui.IconButton("I_Pin", "Épingler (reste ouverte)", (_, _) => SetPinned(!_pinned), 26);
        var closeButton = Ui.IconButton("I_Close", "Fermer", (_, _) => Hide(), 26);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(icon);
        left.Children.Add(titleText);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_pinButton);
        right.Children.Add(closeButton);

        var header = new Grid { Height = 40, Margin = new Thickness(14, 0, 8, 0), Background = Brushes.Transparent };
        header.Children.Add(left);
        header.Children.Add(new ContentControl { Content = right, HorizontalAlignment = HorizontalAlignment.Right });
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };

        var divider = new Border { Height = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "Border");

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(divider, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(divider);
        root.Children.Add(content);

        var frame = new Border { BorderThickness = new Thickness(1), Child = root };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        Content = frame;

        SourceInitialized += (_, _) => Native.RoundCorners(this);
        Deactivated += (_, _) => { if (!_pinned && IsVisible) Hide(); };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) HiddenAt = DateTime.UtcNow;
            VisibilityChangedTo?.Invoke(IsVisible);
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_pinned) Hide(); };
    }

    void SetPinned(bool pinned)
    {
        _pinned = pinned;
        _pinButton.SetResourceReference(Control.ForegroundProperty, pinned ? "Accent" : "TextMain");
    }

    /// <summary>La place en haut à gauche de la zone donnée (la page web), à côté de la barre latérale.</summary>
    public void PlaceOver(FrameworkElement area, double margin = 10)
    {
        var source = PresentationSource.FromVisual(area);
        if (source?.CompositionTarget == null) return;
        var topLeft = source.CompositionTarget.TransformFromDevice.Transform(area.PointToScreen(new Point(0, 0)));
        Left = topLeft.X + margin;
        Top = topLeft.Y + margin;
        MaxHeight = Math.Max(300, area.ActualHeight - margin * 2);
    }
}
