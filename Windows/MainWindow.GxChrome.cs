using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Plume;

/// <summary>
/// Cadre de la fenêtre au pixel près d'Opera GX (captures du 14/12) : rangée des onglets de 41 px (pavés de
/// 213 × 33 à 8 px du haut), barre d'outils de 40 px avec une adresse sans liseré sur #131615, traits d'accent à
/// 60 %, boutons de fenêtre larges et fins, favoris avec leur nom.
/// </summary>
public partial class MainWindow
{
    const double ToolbarHeight = 40;

    /// <summary>Appelé après la création des boutons GX de la barre d'outils.</summary>
    void ApplyGxChrome()
    {
        ToolRow.Height = new GridLength(ToolbarHeight);

        // Adresse : pavé #131615 arrondi, sans liseré, comme GX
        AddressFrame.Height = 33;
        AddressFrame.CornerRadius = new CornerRadius(4);
        AddressFrame.Margin = new Thickness(6, 0, 8, 0);
        AddressFrame.SetResourceReference(Border.BorderBrushProperty, "BgPanel");

        // Pas de bouton Accueil, de lune ni de menu « ≡ » dans la barre de GX (le menu s'ouvre depuis le logo)
        HomeButton.Visibility = Visibility.Collapsed;
        DarkButton.Visibility = Visibility.Collapsed;
        MenuButton.Width = 0;
        MenuButton.Opacity = 0;
        MenuButton.IsTabStop = false;

        // Bloqueur de pubs et favori : dans le champ d'adresse, à droite (GX)
        if (ShieldButton.Parent is Panel p1) p1.Children.Remove(ShieldButton);
        if (StarButton.Parent is Panel p2) p2.Children.Remove(StarButton);
        if (AddressFrame.Child is DockPanel dock)
        {
            foreach (var b in new Button[] { StarButton, ShieldButton })
            {
                b.Height = 28;
                b.Margin = new Thickness(0, 0, 2, 0);
                DockPanel.SetDock(b, Dock.Right);
                dock.Children.Insert(1, b);
            }
        }

        // Traits d'accent : 3 × 30, accent à 60 %
        if (MenuButton.Parent is Panel tools)
        {
            foreach (var bar in tools.Children.OfType<Border>().Where(b => b.Width == 2))
            {
                bar.Width = 3;
                bar.Height = 30;
                bar.CornerRadius = new CornerRadius(1.5);
                bar.SetResourceReference(Border.BackgroundProperty, "AccentTab");
            }
            // Icônes de la barre de GX
            foreach (var button in tools.Children.OfType<Button>())
            {
                if (button.Content is Path path && path.Data == TryFindResource("I_Camera")) SetGxIcon(button, "G_Snap");
                if (button.Content is Path p && p.Data == TryFindResource("I_Sliders")) SetGxIcon(button, "G_Easy");
                if (button.Content is Path q && q.Data == TryFindResource("I_Eco")) SetGxIcon(button, "G_Battery");
            }
            // Profil (synchronisation avec Plume sur Android), avant la batterie
            var profile = new Button { ToolTip = "Synchronisation : Plume sur Android" };
            profile.SetResourceReference(StyleProperty, "ToolButton");
            SetGxIcon(profile, "G_Profile");
            profile.Click += (_, _) => OpenAndroidPopup();
            var firstBar = tools.Children.OfType<Border>().FirstOrDefault(b => b.Width == 3);
            tools.Children.Insert(firstBar != null ? tools.Children.IndexOf(firstBar) + 1 : 0, profile);
        }

        // Boutons de la fenêtre (rangée des onglets) : 33 px de large, icônes de 20 px au trait fin, en accent
        foreach (var button in CaptionButtons.Children.OfType<Button>())
        {
            button.Width = 33;
            button.Height = 41;
            if (button.Content is Path icon)
            {
                icon.LayoutTransform = new ScaleTransform(0.85, 0.85);
                icon.StrokeThickness = 1.8;
            }
        }
        CaptionButtons.Margin = new Thickness(0, 0, 4, 0);

        // Logo : ouvre le menu principal, comme le « O » d'Opera
        if (BrowserTab.Horizontal)
        {
            TopLogoHost.Cursor = System.Windows.Input.Cursors.Hand;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(TopLogoHost, true);
            TopLogoHost.Background = Brushes.Transparent;
            TopLogoHost.MouseLeftButtonUp += (_, e) => { MenuButton_Click(MenuButton, e); e.Handled = true; };
            TopLogoHost.ToolTip = "Menu";

            // « + » : petit carré clair de 20 px, comme GX
            // (contenu remplacé : dans 22 px, le modèle « bouton texte » rognait la croix)
            var plus = new Path
            {
                Data = Geometry.Parse("M6,1 V11 M1,6 H11"), StrokeThickness = 1.6, Width = 12, Height = 12,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            plus.SetResourceReference(Shape.StrokeProperty, "TextMain");
            NewTabButton.SetResourceReference(StyleProperty, "FlatButton");
            NewTabButton.Content = plus;
            NewTabButton.Padding = new Thickness(0);
            NewTabButton.Width = 22;
            NewTabButton.Height = 22;
            NewTabButton.Margin = new Thickness(2, 14, 8, 0);
            NewTabButton.VerticalAlignment = VerticalAlignment.Top;
            NewTabButton.SetResourceReference(BackgroundProperty, "BgHover");
        }
    }

    void SetGxIcon(Button button, string key)
    {
        var path = new Path { Data = (Geometry)FindResource(key) };
        path.SetResourceReference(StyleProperty, "IcoGx");
        path.LayoutTransform = new ScaleTransform(0.85, 0.85);
        path.SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        button.Content = path;
    }
}
