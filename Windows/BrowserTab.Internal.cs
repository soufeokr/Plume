using System.Windows;

namespace Plume;

/// <summary>
/// Pages de Plume affichées dans un onglet sans page web, comme sur Opera GX (Paramètres, Extensions) :
/// leur contenu est une vue WPF à la place du moteur.
/// </summary>
public partial class BrowserTab
{
    UIElement? _internalView;
    string? _internalUrl;
    string? _internalGlyph;

    /// <summary>Adresse d'une page de Plume (« plume://parametres »…), ou null pour une page web.</summary>
    public string? InternalUrl => _internalUrl;
    public bool IsInternalView => _internalView != null;

    /// <summary>Affiche une page de Plume dans l'onglet (glyphe Segoe Fluent Icons pour son icône).</summary>
    public void ShowInternal(string url, string title, string glyph, UIElement view)
    {
        _pendingUrl = null;
        _internalUrl = url;
        _internalGlyph = glyph;
        _internalView = view;
        if (Browser != null) Browser.Visibility = Visibility.Collapsed;
        WebView.Children.Add(view);
        Title = title;
        _title.Text = title;
        Header.ToolTip = title;
        UpdateIcon();
        Changed?.Invoke(this);
    }

    /// <summary>On quitte la page de Plume pour une adresse web : le moteur reprend la place.</summary>
    void LeaveInternal()
    {
        if (_internalView == null) return;
        WebView.Children.Remove(_internalView);
        _internalView = null;
        _internalUrl = null;
        _internalGlyph = null;
        if (Browser != null) Browser.Visibility = Visibility.Visible;
        UpdateIcon();
    }

    /// <summary>Appelé à la fin de UpdateIcon : icône de la page de Plume.</summary>
    void ApplyInternalIcon()
    {
        if (_internalGlyph == null) return;
        _icon.Visibility = Visibility.Collapsed;
        _privateIcon.Visibility = Visibility.Collapsed;
        _spinner.Visibility = Visibility.Collapsed;
        _pageIcon.Visibility = Visibility.Visible;
        _pageIcon.FontFamily = _privateIcon.FontFamily;
        _pageIcon.Text = _internalGlyph;
    }
}
