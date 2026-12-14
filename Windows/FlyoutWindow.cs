using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Plume;

/// <summary>
/// Panneau flottant (Music Player, téléchargements, GX Cleaner, GX Control, messageries…), collé à la barre latérale
/// et affiché AU-DESSUS de la page, comme dans Opera GX. Il se range quand on clique ailleurs (sauf épinglé).
///
/// Ce n'est plus une fenêtre Windows à part : depuis que la page est dessinée par Chromium dans la fenêtre même
/// (CEF hors écran), le panneau vit dans une couche de la fenêtre principale. Fini les changements de fenêtre
/// active, de focus, de barre des tâches et les panneaux qui restaient derrière ou faisaient passer une autre
/// application devant Plume.
/// </summary>
public class FlyoutWindow : Border
{
    bool _pinned;
    readonly Button _pinButton;
    readonly Button? _expandButton;
    readonly bool _resizable;
    bool _expanded, _userLayout, _pinnedBeforeExpand;
    readonly double _startWidth;
    readonly Window _owner;
    readonly TranslateTransform _slide = new();

    /// <summary>La couche de la fenêtre principale où vivent les panneaux.</summary>
    Canvas? Layer => (_owner as MainWindow)?.FlyoutLayer;

    /// <summary>La zone (la page web) à côté de laquelle le panneau se place, et qu'il recouvre agrandi.</summary>
    public FrameworkElement? Area { get; set; }

    /// <summary>Moment où le panneau a été rangé (sert à ignorer le clic qui le referme).</summary>
    public DateTime HiddenAt { get; private set; } = DateTime.MinValue;

    /// <summary>Ancré contre le bord droit de la page (Configuration facile) au lieu de la barre latérale.</summary>
    public bool DockRight { get; set; }

    /// <summary>Largeur choisie en tirant le bord (0 = largeur de départ).</summary>
    public double UserWidth { get; set; }

    /// <summary>Le panneau prend le clavier à l'ouverture (faux : il s'affiche sans interrompre la saisie).</summary>
    public bool ShowActivated { get; set; } = true;

    public bool IsPinned => _pinned;
    public bool IsExpanded => _expanded;
    public bool UserLayout => _userLayout;

    /// <summary>Le clavier est dans le panneau.</summary>
    public bool IsActive => IsKeyboardFocusWithin;

    public event Action<bool>? VisibilityChangedTo;

    /// <summary>
    /// Un panneau a été épinglé, détaché, ouvert, rangé ou élargi : la fenêtre principale recalcule la place
    /// laissée à la page (un panneau épinglé repousse la page au lieu de la recouvrir).
    /// </summary>
    public static event Action? LayoutChanged;

    /// <summary>Épinglé, ouvert, à sa taille normale : il occupe une bande à côté de la page.</summary>
    public bool Docked => _pinned && IsVisible && !_expanded;

    readonly StackPanel _headerRight;
    readonly TextBlock _title;
    readonly Border _divider;
    readonly FrameworkElement _icon;

    public FlyoutWindow(Window owner, string title, string iconKey, UIElement content, double width, double height,
                        bool resizable = false)
    {
        _owner = owner;
        _startWidth = width;
        Width = width;
        _resizable = resizable;
        MinWidth = resizable ? 320 : 0;
        Visibility = Visibility.Collapsed;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        RenderTransform = _slide;
        SetResourceReference(BackgroundProperty, "BgPanel");
        // Couleurs des panneaux d'Opera GX (suivent le passage clair / sombre)
        GxShell.ApplyPanelPalette(this);
        ThemeManager.Changed += () => GxShell.ApplyPanelPalette(this);
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        BorderThickness = new Thickness(0, 0, 1, 0);
        SetResourceReference(BorderBrushProperty, "Border");

        var titleText = _title = Ui.Text(title.ToUpperInvariant(), 16, "Accent", head: true, weight: FontWeights.Bold);
        titleText.SetResourceReference(TextBlock.FontFamilyProperty, "GxFont");
        var icon = Ui.Icon(iconKey, "IcoSm");
        _icon = icon;
        icon.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 8, 0);
        icon.Visibility = Visibility.Collapsed;

        _pinButton = Ui.IconButton("I_Pin", "Épingler (reste ouvert)", (_, _) => SetPinned(!_pinned), 26);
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
        header.Children.Add(new ContentControl { Content = right, HorizontalAlignment = HorizontalAlignment.Right, Focusable = false });
        header.MouseLeftButtonDown += (_, e) => { if (_resizable && e.ClickCount == 2) ToggleExpanded(); };

        var divider = _divider = new Border { Height = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "Border");

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(divider, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(divider);
        root.Children.Add(content);

        var grid = new Grid();
        grid.Children.Add(root);
        if (resizable)
        {
            // Bord à tirer pour choisir la largeur (côté page)
            var gripLook = new FrameworkElementFactory(typeof(Border));
            gripLook.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var grip = new Thumb { Width = 6, Cursor = Cursors.SizeWE, Template = new ControlTemplate(typeof(Thumb)) { VisualTree = gripLook } };
            grip.DragDelta += (_, e) =>
            {
                if (_expanded) return;
                var w = Math.Max(MinWidth, Width + (DockRight ? -e.HorizontalChange : e.HorizontalChange));
                if (Area != null) w = Math.Min(w, Math.Max(MinWidth, Area.ActualWidth + Area.Margin.Left + Area.Margin.Right - 40));
                Width = w;
                UserWidth = w;
                _userLayout = true;
                if (Area != null) PlaceOver(Area);
                if (_pinned) LayoutChanged?.Invoke();
            };
            grip.HorizontalAlignment = DockRight ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Loaded += (_, _) => grip.HorizontalAlignment = DockRight ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            grid.Children.Add(grip);
        }
        Child = grid;

        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) HiddenAt = DateTime.UtcNow;
            VisibilityChangedTo?.Invoke(IsVisible);
            LayoutChanged?.Invoke();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_expanded) ToggleExpanded();
            else if (!_pinned) Hide();
            e.Handled = true;
        };
    }

    /// <summary>
    /// En-tête de la Configuration facile d'Opera GX : titre à la couleur d'accent, bouton Paramètres
    /// dans un petit carré, et la croix — pas de punaise ni d'agrandissement.
    /// </summary>
    public void UseSettingsHeader(Action openSettings)
    {
        _icon.Visibility = Visibility.Collapsed;
        _divider.Visibility = Visibility.Collapsed;
        _pinButton.Visibility = Visibility.Collapsed;
        if (_expandButton != null) _expandButton.Visibility = Visibility.Collapsed;
        var gear = Ui.IconButton("I_Settings", "Tous les paramètres", (_, _) => openSettings(), 28);
        gear.SetResourceReference(Control.BackgroundProperty, "Border");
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

    /// <summary>Ouvre le panneau (glisse depuis la barre latérale, ou depuis la droite pour la Configuration facile).</summary>
    public void Show()
    {
        if (Layer == null) return;
        if (Parent == null)
        {
            Layer.Children.Add(this);
            Panel.SetZIndex(this, 10);
        }
        if (IsVisible) return;
        Visibility = Visibility.Visible;
        var from = DockRight ? 24 : -24;
        if (!BatterySaver.Active)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }
        _focusBefore = Keyboard.FocusedElement as IInputElement;
        if (ShowActivated) Activate();
    }

    IInputElement? _focusBefore;

    /// <summary>Range le panneau ; le clavier revient à la page si c'est lui qui l'avait.</summary>
    public void Hide()
    {
        if (!IsVisible) return;
        bool hadFocus = IsKeyboardFocusWithin;
        Visibility = Visibility.Collapsed;
        if (!hadFocus) return;
        // Le clavier revient où il était (la page, la barre d'adresse…), sinon à la page de l'onglet actif
        if (_focusBefore is UIElement { IsVisible: true } before && !Contains(before as DependencyObject)) Keyboard.Focus(before);
        else (_owner as MainWindow)?.FocusActivePage();
    }

    /// <summary>Donne le clavier au panneau (premier champ s'il y en a un, sinon le panneau lui-même).</summary>
    public void Activate()
    {
        if (!IsVisible) return;
        if (!IsKeyboardFocusWithin) Focus();
    }

    /// <summary>Retire le panneau de la fenêtre (messagerie retirée de la barre).</summary>
    public void Close()
    {
        Visibility = Visibility.Collapsed;
        (Parent as Panel)?.Children.Remove(this);
    }

    /// <summary>Le clic est-il dans ce panneau ?</summary>
    public bool Contains(DependencyObject? source)
    {
        while (source != null)
        {
            if (source == this) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    /// <summary>Agrandit le panneau sur toute la page (et le ramène à sa taille d'avant au second appel).</summary>
    public void ToggleExpanded()
    {
        if (!_resizable) return;
        if (!_expanded)
        {
            _pinnedBeforeExpand = _pinned;
            _expanded = true;
            SetPinned(true); // il recouvre la page : il reste ouvert jusqu'à ce qu'on le réduise
        }
        else
        {
            _expanded = false;
            SetPinned(_pinnedBeforeExpand);
        }
        if (Area != null) PlaceOver(Area);
        UpdateExpandButton();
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
    /// Place le panneau contre le bord gauche de la page (droit si DockRight), sur toute sa hauteur.
    /// Agrandi, il recouvre toute la page.
    /// </summary>
    public void PlaceOver(FrameworkElement area, double margin = 0)
    {
        if (Layer == null || !area.IsLoaded) return;
        Point topLeft;
        try { topLeft = area.TranslatePoint(new Point(0, 0), Layer); }
        catch (InvalidOperationException) { return; }
        // La page peut être décalée par un panneau épinglé : on se place par rapport à toute sa zone
        topLeft.X -= area.Margin.Left;
        var areaWidth = area.ActualWidth + area.Margin.Left + area.Margin.Right;
        Height = Math.Max(100, area.ActualHeight);
        Canvas.SetTop(this, topLeft.Y);
        if (_expanded)
        {
            Width = Math.Max(MinWidth, areaWidth);
            Canvas.SetLeft(this, topLeft.X);
            return;
        }
        var width = UserWidth > 0 ? UserWidth : _startWidth;
        Width = Math.Min(width, Math.Max(MinWidth, areaWidth - 40));
        Canvas.SetLeft(this, DockRight ? topLeft.X + areaWidth - Width : topLeft.X);
        BorderThickness = DockRight ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
    }
}
