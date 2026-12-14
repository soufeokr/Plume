using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Plume;

/// <summary>
/// Page Extensions (onglet), présentée comme celle d'Opera GX : une carte par module, avec son interrupteur.
/// Le moteur Chromium embarqué ne fait pas tourner les extensions Chrome : la page réunit les protections
/// intégrées de Plume et les GX Mods installés.
/// </summary>
public sealed class ExtensionsPage : Border
{
    readonly MainWindow _main;
    readonly WrapPanel _cards = new() { Margin = new Thickness(32, 0, 32, 40) };
    readonly TextBox _search = new() { VerticalContentAlignment = VerticalAlignment.Center };

    sealed record Card(string Icon, string Name, string Description, Func<bool> IsOn, Action<bool> Set, Action? Remove = null, string? Image = null);

    public ExtensionsPage(MainWindow main)
    {
        _main = main;
        GxShell.ApplyPalette(this);
        ThemeManager.Changed += () => Dispatcher.BeginInvoke(new Action(() => GxShell.ApplyPalette(this)));
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(TextElement.ForegroundProperty, "TextMain");
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");

        // Barre du haut d'Opera GX, EXTENSIONS au centre
        var title = GxShell.TopNav("extensions", id => GxShell.Open(_main, id));
        title.Margin = new Thickness(0, 46, 0, 40);

        // Recherche, comme en haut de la page Extensions d'Opera GX
        _search.SetResourceReference(StyleProperty, "BareTextBox");
        var hint = Ui.Text("Rechercher dans les extensions", 13, "TextDim");
        hint.IsHitTestVisible = false;
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text == "" ? Visibility.Visible : Visibility.Collapsed; Build(); };
        var icon = Ui.Icon("I_Search", "IcoSm");
        icon.SetResourceReference(TextElement.ForegroundProperty, "TextDim");
        icon.Margin = new Thickness(10, 0, 8, 0);
        var field = new Grid();
        field.Children.Add(hint);
        field.Children.Add(_search);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(field);
        var searchFrame = new Border { Child = row, Height = 34, Width = 420, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 10, 0, 16) };
        searchFrame.SetResourceReference(Border.BackgroundProperty, "BgPanel");

        var info = Gx.Label("Plume embarque son propre moteur Chromium, comme Opera GX. Ce moteur ne peut pas faire tourner les extensions " +
                            "du Chrome Web Store ou d'Opera addons : leurs fonctions principales sont intégrées ci-dessous, avec tes GX Mods.",
                            12.5, "TextDim", bold: false);
        info.Margin = new Thickness(32, 0, 32, 18);
        info.MaxWidth = 900;
        info.HorizontalAlignment = HorizontalAlignment.Left;

        var stack = new StackPanel { MaxWidth = 1100 };
        stack.Children.Add(title);
        stack.Children.Add(searchFrame);
        stack.Children.Add(info);
        stack.Children.Add(_cards);
        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        GxShell.SmoothScroll(scroll);
        var root = new Grid();
        root.Children.Add(new GxBackdrop());
        root.Children.Add(scroll);
        Child = root;
        GxMods.Changed += () => Dispatcher.BeginInvoke(new Action(Build));
        Build();
    }

    IEnumerable<Card> Cards()
    {
        var s = App.Settings;
        void Save() => s.Save();
        yield return new Card("I_Shield", "Bloqueur de pubs", "Listes EasyList, EasyPrivacy et Liste FR, filtres d'adresse et d'apparence (comme uBlock Origin).",
            () => s.AdBlock, on => { s.AdBlock = on; Save(); _ = _main.RefreshYouTubeAdBlock(); });
        yield return new Card("I_Play", "Bloqueur de pubs YouTube", "Retire les pubs vidéo et les bannières de YouTube. Suit le bloqueur de pubs.",
            () => s.AdBlock, on => { s.AdBlock = on; Save(); _ = _main.RefreshYouTubeAdBlock(); });
        yield return new Card("I_Shield2", "Global Privacy Control", "Demande aux sites de ne pas vendre ni partager tes données, et de ne pas te suivre.",
            () => s.GlobalPrivacyControl, on => { s.GlobalPrivacyControl = on; Save(); });
        yield return new Card("I_Lock", "Liens nettoyés", "Retire les paramètres de pistage des liens (utm_…, fbclid, gclid…).",
            () => s.StripTrackingParams, on => { s.StripTrackingParams = on; Save(); });
        yield return new Card("I_Lock", "HTTPS automatique", "Ouvre les sites en HTTPS quand c'est possible, et prévient quand ça ne l'est pas.",
            () => s.HttpsOnly, on => { s.HttpsOnly = on; Save(); });
        yield return new Card("I_Moon", "Mode sombre des sites", "Demande aux sites leur thème sombre.",
            () => s.DarkSites, on => { s.DarkSites = on; Save(); _main.ApplyAllProfiles(); _main.UpdateDarkButton(); });
        yield return new Card("I_External", "Video Popout", "Bouton « Détacher la vidéo » sur les vidéos (nouvelles pages).",
            () => s.VideoPopout, on => { s.VideoPopout = on; Save(); });
        foreach (var mod in GxMods.Installed)
        {
            var m = mod;
            yield return new Card("I_Puzzle", m.Name, (m.Description != "" ? m.Description : "GX Mod") + " · " + m.Summary,
                () => App.Settings.EnabledMods.Contains(m.Id), on => GxMods.SetEnabled(m, on),
                () => { if (MessageBox.Show($"Désinstaller le mod « {m.Name} » ?", "Plume", MessageBoxButton.YesNo) == MessageBoxResult.Yes) GxMods.Remove(m); },
                m.IconPath);
        }
    }

    void Build()
    {
        _cards.Children.Clear();
        var q = _search.Text.Trim();
        foreach (var card in Cards())
        {
            if (q != "" && !card.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !card.Description.Contains(q, StringComparison.CurrentCultureIgnoreCase)) continue;
            _cards.Children.Add(Render(card));
        }
        var more = Ui.TextButton("Installer un GX Mod…", "AccentButton", (_, _) => _main.GxOpenEasySetup());
        more.Height = 34;
        more.Margin = new Thickness(0, 10, 0, 0);
        more.Padding = new Thickness(16, 0, 16, 0);
        _cards.Children.Add(new Border { Width = 9999, Height = 0 });
        _cards.Children.Add(more);
    }

    static UIElement Render(Card c)
    {
        FrameworkElement icon;
        if (c.Image != null)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 64;
                bmp.UriSource = new Uri(c.Image);
                bmp.EndInit();
                icon = new Image { Source = bmp, Width = 36, Height = 36 };
            }
            catch { icon = Ui.Icon(c.Icon); }
        }
        else
        {
            var path = Ui.Icon(c.Icon);
            path.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Child = path };
            ((Border)icon).SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        }
        var name = Ui.Text(c.Name, 14, "TextMain", head: true, weight: FontWeights.SemiBold);
        var desc = Gx.Label(c.Description, 12, "TextDim", bold: false);
        desc.Margin = new Thickness(0, 4, 0, 0);
        var head = new DockPanel();
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var text = new StackPanel();
        text.Children.Add(name);
        text.Children.Add(desc);
        head.Children.Add(text);

        var toggle = Gx.Toggle(c.IsOn(), c.Set);
        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(toggle, Dock.Right);
        foot.Children.Add(toggle);
        if (c.Remove != null)
        {
            var remove = Ui.TextButton("Supprimer", "TextButton", (_, _) => c.Remove());
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            foot.Children.Add(remove);
        }
        else foot.Children.Add(new Border());

        var body = new DockPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        body.Children.Add(foot);
        body.Children.Add(head);
        var card = new Border
        {
            Width = 340, MinHeight = 150, Margin = new Thickness(0, 0, 16, 16), Padding = new Thickness(16), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Child = body,
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "Accent");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }
}
