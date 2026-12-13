using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Plume;

/// <summary>Onglets façon Opera GX : espace de travail, îlot, émoji, traces des onglets récents.</summary>
public partial class BrowserTab
{
    /// <summary>Espace de travail (Workspaces) auquel appartient l'onglet.</summary>
    public int Workspace { get; set; }

    /// <summary>Îlot d'onglets (Tab Islands) : 0 = aucun. Les onglets ouverts depuis une même page sont regroupés.</summary>
    public int Island
    {
        get => _island;
        set { _island = value; UpdateIsland(); }
    }
    int _island;

    /// <summary>Îlot replié : seul son premier onglet (ou l'onglet affiché) reste visible.</summary>
    public bool IslandCollapsed { get; set; }

    /// <summary>Émoji affiché à la place de l'icône du site (Tab Emojis).</summary>
    public string? Emoji
    {
        get => _emoji;
        set { _emoji = string.IsNullOrWhiteSpace(value) ? null : value; UpdateIcon(); }
    }
    string? _emoji;

    /// <summary>Rang parmi les derniers onglets consultés (Tab Traces) : 0 = aucun, 1 = le plus récent.</summary>
    public int Trace
    {
        get => _trace;
        set { _trace = value; UpdateTrace(); }
    }
    int _trace;

    Border? _islandBar;
    Border? _traceDot;

    public static Color IslandColor(int island) => Theme.FromHsl(island * 67 % 360, 85, 60);

    void UpdateIsland()
    {
        if (_islandBar == null)
        {
            _islandBar = new Border
            {
                Height = 2.5, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(2),
                Margin = new Thickness(-6, 0, 0, 1), IsHitTestVisible = false,
            };
            Grid.SetColumnSpan(_islandBar, 4);
            _row.Children.Add(_islandBar);
        }
        _islandBar.Visibility = _island == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_island != 0) _islandBar.Background = new SolidColorBrush(IslandColor(_island));
    }

    void UpdateTrace()
    {
        if (_traceDot == null)
        {
            _traceDot = new Border
            {
                Width = 5, Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-8, 3, 0, 0), IsHitTestVisible = false,
            };
            _traceDot.SetResourceReference(Border.BackgroundProperty, "Accent");
            _row.Children.Add(_traceDot);
        }
        _traceDot.Visibility = _trace > 0 && !_active ? Visibility.Visible : Visibility.Collapsed;
        _traceDot.Opacity = _trace <= 0 ? 0 : 1.0 - (_trace - 1) * 0.18;
    }

    static readonly FontFamily EmojiFont = new("Segoe UI Emoji");

    /// <summary>Appelé à la fin de UpdateIcon : l'émoji choisi remplace l'icône du site.</summary>
    void ApplyEmoji()
    {
        if (_emoji == null || IsLoading)
        {
            if (!ReferenceEquals(_pageIcon.FontFamily, _privateIcon.FontFamily)) _pageIcon.FontFamily = _privateIcon.FontFamily;
            return;
        }
        _icon.Visibility = Visibility.Collapsed;
        _privateIcon.Visibility = Visibility.Collapsed;
        _pageIcon.Visibility = Visibility.Visible;
        _pageIcon.FontFamily = EmojiFont;
        _pageIcon.Text = _emoji;
    }
}
