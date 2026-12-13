using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace Plume;

/// <summary>Paramètres de Plume Chromium (mêmes réglages que Plume, fichier settings.json partagé).</summary>
public sealed class CefSettingsWindow : Window
{
    static readonly (string Url, string Name)[] Engines =
    {
        ("https://search.brave.com/search?q=", "Brave Search"),
        ("https://duckduckgo.com/?q=", "DuckDuckGo"),
        ("https://www.startpage.com/do/search?q=", "Startpage"),
        ("https://www.qwant.com/?q=", "Qwant"),
        ("https://www.ecosia.org/search?q=", "Ecosia"),
        ("https://www.google.com/search?q=", "Google"),
        ("https://www.bing.com/search?q=", "Bing"),
    };

    static readonly (string Key, string Name)[] Services =
    {
        ("spotify", "Spotify"), ("apple", "Apple Music"), ("youtube", "YouTube Music"),
        ("deezer", "Deezer"), ("tidal", "Tidal"), ("soundcloud", "SoundCloud"),
    };

    readonly Action _changed;
    readonly StackPanel _body = new() { Margin = new Thickness(28, 0, 28, 28), MaxWidth = 760 };

    public CefSettingsWindow(Window owner, Action changed)
    {
        Owner = owner;
        _changed = changed;
        Title = "Paramètres – Plume Chromium";
        Width = 860; Height = 760; MinWidth = 520; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 52, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        SetResourceReference(BackgroundProperty, "BgDeep");
        SetResourceReference(FontFamilyProperty, "UiFont");
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var close = Ui.IconButton("I_Close", "Fermer (Échap)", (_, _) => Close(), 40);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 6, 8, 0);
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        var title = Ui.Text("PARAMÈTRES", 20, "TextMain", head: true, weight: FontWeights.Bold);
        title.Margin = new Thickness(28, 14, 0, 0);
        title.VerticalAlignment = VerticalAlignment.Top;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(title);
        grid.Children.Add(close);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        var frame = new Border { Child = grid, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        Content = frame;
        Build();
    }

    void Build()
    {
        var s = App.Settings;
        void Save() { s.Save(); _changed(); }

        Section("Démarrage",
            Row("Rouvrir les onglets de la dernière fois", null, Switch(s.RestoreSession, on => { s.RestoreSession = on; Save(); })),
            Row("Page d'accueil", "Adresse ouverte par un nouvel onglet (vide = Brave Search).", Input(s.HomeUrl, v => { s.HomeUrl = v.Trim(); Save(); })));

        Section("Recherche",
            Row("Moteur de recherche", null, Chips(Engines, s.SearchUrl, v => { s.SearchUrl = v; Save(); }), stacked: true));

        var themes = Theme.All.Select(t => (t.Key, t.Name)).ToArray();
        Section("Apparence",
            Row("Thème", "Les mêmes que dans Plume.", Chips(themes, s.Theme, v =>
            {
                s.Theme = v;
                var theme = Theme.All.FirstOrDefault(t => t.Key == v) ?? Theme.All[0];
                ThemeManager.Apply(theme);
                Save();
            }), stacked: true),
            Row("Barre des favoris", "Sous la barre d'adresse (favoris partagés avec Plume).", Switch(s.ShowFavoritesBar, on => { s.ShowFavoritesBar = on; Save(); })),
            Row("Thème sombre des sites", "Après redémarrage de Plume Chromium.", Switch(s.DarkSites, on => { s.DarkSites = on; Save(); })));

        Section("Confidentialité et sécurité",
            Row("Bloquer les pubs et les traqueurs", $"Listes de filtres de Plume ({AdBlocker.Count:N0} règles).", Switch(s.AdBlock, on => { s.AdBlock = on; Save(); })),
            Row("Global Privacy Control et « Ne pas me suivre »", "Demande aux sites de ne pas vendre ni partager tes données.", Switch(s.GlobalPrivacyControl, on => { s.GlobalPrivacyControl = on; Save(); })),
            Row("Nettoyer les liens pistés", "Retire utm_…, fbclid, gclid… des adresses.", Switch(s.StripTrackingParams, on => { s.StripTrackingParams = on; Save(); })),
            Row("Masquer mon adresse IP locale (WebRTC)", "Après redémarrage.", Switch(s.WebRtcProtection, on => { s.WebRtcProtection = on; Save(); })),
            Row("Effacer l'historique", null, Ui.TextButton("Effacer", "GhostButton", (_, _) => History.Clear())));

        var messengers = new WrapPanel();
        foreach (var (key, name, _, _) in ChromiumWindow.Messengers)
        {
            var k = key;
            var box = new CheckBox { IsChecked = s.SidebarPanels.Contains(k), Margin = new Thickness(0, 4, 18, 4), Content = new TextBlock { Text = name } };
            box.SetResourceReference(StyleProperty, "GxToggle");
            box.Click += (_, _) => { s.SidebarPanels.Remove(k); if (box.IsChecked == true) s.SidebarPanels.Add(k); Save(); };
            messengers.Children.Add(box);
        }
        Section("Barre latérale",
            Row("Service du Music Player", null, Chips(Services, s.PlayerService, v => { s.PlayerService = v; Save(); }), stacked: true),
            Row("Pause automatique", "Le Music Player se met en pause quand un onglet joue du son, puis reprend.", Switch(s.PlayerAutoPause, on => { s.PlayerAutoPause = on; Save(); })),
            Row("Messageries", null, messengers, stacked: true));

        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
        Section("À propos",
            Row("Plume Chromium " + version, "Moteur Chromium embarqué (CEF via CefSharp). Les mises à jour se téléchargent sur la page Releases du dépôt.",
                Ui.TextButton("Page Releases", "GhostButton", (_, _) => { ((ChromiumWindow)Owner).OpenTab("https://github.com/soufeokr/Plume/releases"); Close(); })));
    }

    void Section(string title, params UIElement[] rows)
    {
        var t = Ui.Text(title.ToUpperInvariant(), 13, "Accent", head: true, weight: FontWeights.Bold);
        t.Margin = new Thickness(4, 22, 0, 8);
        _body.Children.Add(t);
        var stack = new StackPanel();
        foreach (var r in rows) stack.Children.Add(r);
        var card = new Border { Child = stack };
        card.SetResourceReference(StyleProperty, "GxCard");
        _body.Children.Add(card);
    }

    static UIElement Row(string title, string? hint, UIElement control, bool stacked = false)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Ui.Text(title, 14));
        if (hint != null)
        {
            var h = Ui.Text(hint, 12, "TextDim");
            h.TextWrapping = TextWrapping.Wrap;
            h.TextTrimming = TextTrimming.None;
            texts.Children.Add(h);
        }
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        if (stacked)
        {
            var p = new StackPanel();
            p.Children.Add(texts);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 10, 0, 0);
            p.Children.Add(control);
            grid.Children.Add(p);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(texts);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }
        return grid;
    }

    static CheckBox Switch(bool on, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = on, Margin = new Thickness(16, 0, 0, 0) };
        box.SetResourceReference(StyleProperty, "Switch");
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    static UIElement Chips((string Key, string Label)[] options, string current, Action<string> chosen)
    {
        var wrap = new WrapPanel();
        var group = Guid.NewGuid().ToString();
        foreach (var (key, label) in options)
        {
            var k = key;
            var chip = new RadioButton { Content = label, GroupName = group, IsChecked = key == current };
            chip.SetResourceReference(StyleProperty, "Chip");
            chip.Checked += (_, _) => chosen(k);
            wrap.Children.Add(chip);
        }
        return wrap;
    }

    static UIElement Input(string value, Action<string> changed)
    {
        var box = new TextBox { Text = value, Width = 300, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(StyleProperty, "BareTextBox");
        box.LostFocus += (_, _) => changed(box.Text);
        var frame = new Border { Height = 34, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = box, Margin = new Thickness(16, 0, 0, 0) };
        frame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        frame.SetResourceReference(Border.BorderBrushProperty, "Border");
        return frame;
    }
}
