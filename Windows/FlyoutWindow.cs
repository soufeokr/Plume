using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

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
    readonly Button? _expandButton;
    readonly bool _resizable;
    bool _expanded, _internalChange, _userLayout, _pinnedBeforeExpand;
    Rect _normalBounds;

    /// <summary>La zone (la page web) que la fenêtre recouvre quand elle est agrandie.</summary>
    public FrameworkElement? Area { get; set; }

    /// <summary>Moment où la fenêtre a été masquée (sert à ignorer le clic qui la referme).</summary>
    public DateTime HiddenAt { get; private set; } = DateTime.MinValue;

    /// <summary>Ancré contre le bord droit de la page (Easy Setup) au lieu de la barre latérale.</summary>
    public bool DockRight { get; set; }

    /// <summary>Largeur choisie en tirant le bord droit (0 = largeur de départ).</summary>
    public double UserWidth { get; set; }

    /// <summary>
    /// Range la fenêtre. Si elle a le focus, on le rend d'abord à la fenêtre principale : sinon Windows le donne
    /// à une autre application, qui passe devant Plume (Plume semblait se réduire).
    /// </summary>
    public new void Hide()
    {
        if (IsActive && Owner is { IsVisible: true } owner) owner.Activate();
        base.Hide();
    }
    DateTime _shownAt = DateTime.MinValue;
    public bool IsPinned => _pinned;
    public bool IsExpanded => _expanded;

    /// <summary>La fenêtre a été déplacée ou redimensionnée à la main : sa place n'est plus recalculée.</summary>
    public bool UserLayout => _userLayout;
    public event Action<bool>? VisibilityChangedTo;

    /// <summary>
    /// Une fenêtre a été épinglée, détachée, ouverte, rangée ou élargie : la fenêtre principale recalcule la place
    /// laissée à la page (comme dans Opera GX, un panneau épinglé repousse la page au lieu de la recouvrir).
    /// </summary>
    public static event Action? LayoutChanged;

    /// <summary>Épinglée, ouverte, à sa taille normale : elle occupe une bande à côté de la page.</summary>
    public bool Docked => _pinned && IsVisible && !_expanded;

    readonly StackPanel _headerRight;
    readonly TextBlock _title;
    readonly Border _divider;
    readonly FrameworkElement _icon;

    /// <summary>
    /// En-tête de la Configuration facile d'Opera GX : titre à la couleur d'accent sans icône, bouton Paramètres
    /// dans un petit carré, et la croix — pas de punaise ni d'agrandissement.
    /// </summary>
    public void UseSettingsHeader(Action openSettings)
    {
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _title.FontSize = 16;
        _icon.Visibility = Visibility.Collapsed;
        _divider.Visibility = Visibility.Collapsed;
        _pinButton.Visibility = Visibility.Collapsed;
        if (_expandButton != null) _expandButton.Visibility = Visibility.Collapsed;
        var gear = Ui.IconButton("I_Settings", "Tous les paramètres", (_, _) => openSettings(), 28);
        gear.SetResourceReference(BackgroundProperty, "Border");
        gear.Margin = new Thickness(0, 0, 10, 0);
        _headerRight.Children.Insert(0, gear);
    }

    /// <summary>Ajoute un bouton à gauche de ceux de l'en-tête (Retour, Actualiser… pour les messageries).</summary>
    public Button AddHeaderButton(string iconKey, string tooltip, Action click)
    {
        var b = Ui.IconButton(iconKey, tooltip, (_, _) => click(), 26);
        _headerRight.Children.Insert(_headerRight.Children.Count - (_expandButton != null ? 3 : 2), b);
        return b;
    }

    public FlyoutWindow(Window owner, string title, string iconKey, UIElement content, double width, double height,
                        bool resizable = false)
    {
        Owner = owner;
        Width = width;
        Height = height;
        WindowStyle = WindowStyle.None;
        _resizable = resizable;
        ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        if (resizable)
        {
            MinWidth = 360;
            MinHeight = 480;
            // Bords de 6 px pour tirer la fenêtre ; pas de barre de titre système (la nôtre est dessinée plus bas)
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
        }
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, "BgPanel");
        // Couleurs des panneaux d'Opera GX (suivent le passage clair / sombre)
        GxShell.ApplyPanelPalette(this);
        ThemeManager.Changed += () => GxShell.ApplyPanelPalette(this);
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "TextMain");

        var titleText = _title = Ui.Text(title.ToUpperInvariant(), 14, "TextMain", head: true, weight: FontWeights.Bold);
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        // Comme les panneaux d'Opera GX (GX CONTROL, LECTEUR…) : titre à la couleur d'accent, sans icône
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        titleText.FontSize = 16;
        var icon = Ui.Icon(iconKey, "IcoSm");
        _icon = icon;
        icon.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 8, 0);
        icon.Visibility = Visibility.Collapsed;

        _pinButton = Ui.IconButton("I_Pin", "Épingler (reste ouverte)", (_, _) => SetPinned(!_pinned), 26);
        var closeButton = Ui.IconButton("I_Close", "Fermer", (_, _) => Hide(), 26);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(icon);
        left.Children.Add(titleText);

        var right = _headerRight = new StackPanel { Orientation = Orientation.Horizontal };
        if (resizable)
        {
            _expandButton = Ui.IconButton("I_Max", "Agrandir (double-clic sur le titre)", (_, _) => ToggleExpanded(), 26);
            right.Children.Add(_expandButton);
        }
        right.Children.Add(_pinButton);
        right.Children.Add(closeButton);

        var header = new Grid { Height = 56, Margin = new Thickness(20, 0, 12, 0), Background = Brushes.Transparent };
        header.Children.Add(left);
        header.Children.Add(new ContentControl { Content = right, HorizontalAlignment = HorizontalAlignment.Right });
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (_resizable && e.ClickCount == 2) { ToggleExpanded(); return; }
            // Panneau ancré contre la barre latérale (comme Opera GX) : il ne se déplace pas
        };

        var divider = _divider = new Border { Height = 1 };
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

        // Panneaux à angles droits, comme ceux d'Opera GX (collés à la barre latérale ou à la page)
        Deactivated += (_, _) =>
        {
            if (_pinned || !IsVisible) return;
            // Juste après l'ouverture, Windows rend parfois le focus à la fenêtre principale (une autre fenêtre
            // flottante vient de se fermer) : on ne range pas celle-ci pour autant, on reprend le focus.
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 600)
            {
                Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Activate(); }), System.Windows.Threading.DispatcherPriority.Input);
                return;
            }
            Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _shownAt = DateTime.UtcNow;
            if (!IsVisible) HiddenAt = DateTime.UtcNow;
            VisibilityChangedTo?.Invoke(IsVisible);
            LayoutChanged?.Invoke();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_expanded) ToggleExpanded();
            else if (!_pinned) Hide();
        };

        if (resizable)
        {
            // Tirer un bord = choisir sa taille : la fenêtre ne se range plus d'elle-même et garde sa place
            SizeChanged += (_, _) =>
            {
                // Seul un glissement à la souris compte (pas un recalcul de place par Plume)
                if (_internalChange || !IsLoaded || !IsVisible || _expanded || Mouse.LeftButton != MouseButtonState.Pressed) return;
                // Seule la largeur se choisit : on remet le panneau contre la barre, sur toute la hauteur
                _userLayout = true;
                UserWidth = ActualWidth;
                if (_pinned) LayoutChanged?.Invoke();
                if (Area != null) Dispatcher.BeginInvoke(new Action(() => PlaceOver(Area)), System.Windows.Threading.DispatcherPriority.Background);
            };
        }
    }

    /// <summary>Agrandit la fenêtre sur toute la page (et la ramène à sa taille d'avant au second appel).</summary>
    public void ToggleExpanded()
    {
        if (!_resizable) return;
        _internalChange = true;
        try
        {
            if (!_expanded)
            {
                _normalBounds = new Rect(Left, Top, Width, Height);
                _pinnedBeforeExpand = _pinned;
                _expanded = true;
                SetPinned(true); // elle recouvre la page : elle reste ouverte jusqu'à ce qu'on la réduise
                if (Area != null) PlaceOver(Area);
            }
            else
            {
                _expanded = false;
                MaxWidth = double.PositiveInfinity;
                MaxHeight = double.PositiveInfinity;
                Left = _normalBounds.Left;
                Top = _normalBounds.Top;
                Width = _normalBounds.Width;
                Height = _normalBounds.Height;
                SetPinned(_userLayout || _pinnedBeforeExpand);
            }
            UpdateExpandButton();
        }
        finally { _internalChange = false; }
        LayoutChanged?.Invoke();
    }

    void UpdateExpandButton()
    {
        if (_expandButton == null) return;
        _expandButton.Content = Ui.Icon(_expanded ? "I_Restore" : "I_Max", "IcoSm");
        _expandButton.ToolTip = _expanded ? "Réduire (Échap)" : "Agrandir (double-clic sur le titre)";
    }

    void SetPinned(bool pinned)
    {
        _pinned = pinned;
        _pinButton.SetResourceReference(Control.ForegroundProperty, pinned ? "Accent" : "TextMain");
        _pinButton.ToolTip = pinned ? "Détacher (le panneau recouvre la page et se range quand on clique ailleurs)"
                                    : "Épingler (le panneau reste ouvert et la page se décale à côté)";
        LayoutChanged?.Invoke();
    }

    /// <summary>
    /// La place en haut à gauche de la zone donnée (la page web), à côté de la barre latérale.
    /// Agrandie, elle recouvre toute la zone. Déplacée ou redimensionnée à la main, elle garde sa place.
    /// </summary>
    public void PlaceOver(FrameworkElement area, double margin = 10)
    {
        var source = PresentationSource.FromVisual(area);
        if (source?.CompositionTarget == null) return;
        var topLeft = source.CompositionTarget.TransformFromDevice.Transform(area.PointToScreen(new Point(0, 0)));
        // La page peut être décalée par un panneau épinglé : on se place par rapport à toute sa zone
        topLeft.X -= area.Margin.Left;
        var areaWidth = area.ActualWidth + area.Margin.Left + area.Margin.Right;

        bool before = _internalChange;
        _internalChange = true;
        try
        {
            if (_expanded)
            {
                MaxWidth = double.PositiveInfinity;
                MaxHeight = double.PositiveInfinity;
                Left = topLeft.X + margin;
                Top = topLeft.Y + margin;
                Width = Math.Max(MinWidth, areaWidth - margin * 2);
                Height = Math.Max(MinHeight, area.ActualHeight - margin * 2);
            }
            else
            {
                // Ancré contre la barre latérale, sur toute la hauteur de la page (comme les panneaux d'Opera GX)
                MaxHeight = double.PositiveInfinity;
                MinHeight = Math.Min(MinHeight, Math.Max(100, area.ActualHeight));
                Top = topLeft.Y;
                Height = Math.Max(100, area.ActualHeight);
                if (UserWidth > 0) Width = UserWidth;
                Width = Math.Min(Width, Math.Max(MinWidth, areaWidth - 40));
                Left = DockRight ? topLeft.X + areaWidth - Width : topLeft.X;
            }
        }
        finally { _internalChange = before; }
    }
}
