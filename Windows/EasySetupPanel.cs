using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Plume;

/// <summary>
/// Easy Setup d'Opera GX (bouton en haut à droite) : thème clair/sombre, couleurs, fond d'écran, GX Mods, sons,
/// musique d'ambiance, shaders et fonctions principales, au même endroit.
/// </summary>
public class EasySetupPanel : ScrollViewer
{
    readonly MainWindow _host;
    readonly StackPanel _stack = new() { Margin = new Thickness(20, 0, 20, 24) };

    static readonly string[] AccentPresets =
    {
        "#FA1E4E", "#FF3D7F", "#FF4FD8", "#A970FF", "#6B5BFF", "#2F7BFF", "#00D2FF",
        "#00E5B0", "#1EF28F", "#B6FF3B", "#FFD21F", "#FFAA1F", "#FF6A1F", "#E8E6F0",
    };

    static readonly (string Hex, string Name)[] SecondaryPresets =
    {
        ("", "Celle du thème"), ("#2A1240", "Violet"), ("#0F1E3D", "Bleu nuit"), ("#0E2A2E", "Sarcelle"), ("#10291F", "Forêt"),
        ("#33121A", "Bordeaux"), ("#2B1E0E", "Brun"), ("#1F1F24", "Graphite"), ("#0A0A0C", "Noir"),
    };

    /// <summary>Sections à afficher (null = tout le panneau Configuration facile).</summary>
    readonly string[]? _only;

    /// <summary>
    /// Une partie seulement (« theme », « wallpaper », « appearance »), sans défilement propre :
    /// c'est ainsi que la rubrique Apparence de la page Paramètres reprend ces réglages, comme dans Opera GX.
    /// </summary>
    public EasySetupPanel(MainWindow host, params string[] only) : this(host)
    {
        _only = only;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _stack.Margin = new Thickness(0);
        Build();
    }

    public EasySetupPanel(MainWindow host)
    {
        _host = host;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = _stack;
        GxShell.SmoothScroll(this); // défilement doux et posé, comme les Paramètres
        Build();
        GxMods.Changed += () => Dispatcher.BeginInvoke(new Action(Build));
    }

    public void Build()
    {
        _stack.Children.Clear();
        if (_only != null)
        {
            foreach (var part in _only)
                switch (part)
                {
                    case "theme": BuildTheme(); break;
                    case "wallpaper": BuildWallpaper(); break;
                    case "appearance": BuildAppearance(); break;
                    case "sounds": BuildSounds(); break;
                    case "shaders": BuildShaders(); break;
                    case "mods": BuildMods(); break;
                }
            return;
        }
        // Dans l'ordre de la Configuration facile d'Opera GX
        BuildPresets();
        BuildTheme();
        BuildWallpaper();
        BuildAppearance();
        BuildGxFeatures();
        BuildEarlyBird();
        BuildStartPage();
        BuildPrivacy();
    }

    // ───────── Éléments communs ─────────

    /// <summary>Titre de section comme dans Opera GX (capitales, police anguleuse, sans icône).</summary>
    void Section(string title, string iconKey)
    {
        var row = GxShell.GroupHeader(title);
        row.Margin = new Thickness(0, 30, 0, 10);
        _stack.Children.Add(row);
    }

    void Sub(string text) => _stack.Children.Add(new TextBlock
    {
        Text = text, FontSize = 12, Margin = new Thickness(0, 8, 0, 6), TextWrapping = TextWrapping.Wrap,
    }.With(t => t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim")));

    void Note(string text)
    {
        var t = Gx.Label(text, 11.5, "TextDim", bold: false);
        t.Margin = new Thickness(0, 2, 0, 6);
        _stack.Children.Add(t);
    }

    /// <summary>Ligne « libellé ……… interrupteur ».</summary>
    void ToggleRow(string label, bool on, Action<bool> changed, string tooltip = "")
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = Gx.Label(label, 13, "TextMain", bold: false);
        text.VerticalAlignment = VerticalAlignment.Center;
        if (tooltip != "") text.ToolTip = tooltip;
        var toggle = Gx.Toggle(on, changed, tooltip);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(text);
        grid.Children.Add(toggle);
        _stack.Children.Add(grid);
    }

    void VolumeRow(string label, double value, Action<double> changed)
    {
        Sub(label);
        var (view, _) = Gx.ValueSlider(0, 100, 5, value * 100, v => $"{v:0} %", v => changed(v / 100), () => App.Settings.Save());
        _stack.Children.Add(view);
    }

    /// <summary>Boutons à choix unique (segments d'Opera GX).</summary>
    void Segments(string group, (string Key, string Label)[] items, string current, Action<string> picked)
    {
        var grid = new UniformGrid { Rows = 1, Margin = new Thickness(0, 2, 0, 6) };
        foreach (var (key, label) in items)
        {
            var rb = new RadioButton { Content = label, GroupName = group + GetHashCode(), IsChecked = key == current, Height = 32 };
            rb.SetResourceReference(StyleProperty, "GxSegment");
            rb.Checked += (_, _) => picked(key);
            grid.Children.Add(rb);
        }
        _stack.Children.Add(grid);
    }

    static Border Swatch(Brush fill, bool selected, string tooltip, Action click, double size = 26)
    {
        var b = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Margin = new Thickness(0, 0, 8, 8),
            Background = fill, BorderThickness = new Thickness(selected ? 3 : 1), Cursor = Cursors.Hand, ToolTip = tooltip,
        };
        b.SetResourceReference(Border.BorderBrushProperty, selected ? "TextMain" : "Border");
        b.MouseLeftButtonUp += (_, _) => { GxSounds.Play("SWITCH_TOGGLE"); click(); };
        return b;
    }

    // ───────── Thème ─────────

    // ───────── Éléments de Configuration facile (comme Opera GX) ─────────

    /// <summary>Titre de section en capitales, avec à droite « mélanger » et « Afficher tout » (facultatifs).</summary>
    void Header(string title, Action? shuffle = null, Action? showAll = null, bool expanded = false, UIElement? extra = null)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (extra != null) right.Children.Add(extra);
        if (shuffle != null)
        {
            var b = Ui.IconButton("I_Shuffle", "Au hasard", (_, _) => shuffle(), 26);
            b.Margin = new Thickness(0, 0, 10, 0);
            right.Children.Add(b);
        }
        // Flèche « ⟶ » d'Opera GX : afficher tout (et revenir)
        if (showAll != null)
        {
            if (_only != null) right.Children.Add(GxShell.Arrow(expanded ? "Afficher moins" : "Afficher tout", showAll));
            else
            {
                // « Afficher tout » souligné, à la couleur d'accent (Configuration facile d'Opera GX)
                var link = new TextBlock
                {
                    Text = expanded ? "Afficher moins" : "Afficher tout", FontSize = 13, TextDecorations = TextDecorations.Underline,
                    Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                };
                link.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                link.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); showAll(); };
                right.Children.Add(link);
            }
        }
        var row = GxShell.GroupHeader(title, right);
        if (_stack.Children.Count == 0) row.Margin = new Thickness(0, _only != null ? 0 : 14, 0, 12);
        _stack.Children.Add(row);
    }

    /// <summary>Carte (fond un peu plus clair, coins à peine arrondis).</summary>
    Border Box(UIElement child, double padding = 16)
    {
        var b = new Border { Child = child, Padding = new Thickness(padding + 4, padding, padding + 4, padding), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "BgHover");
        b.SetResourceReference(Border.BorderBrushProperty, "Border");
        _stack.Children.Add(b);
        return b;
    }

    static RadioButton Radio(bool on, Action picked, string group)
    {
        var r = new RadioButton { IsChecked = on, GroupName = group, VerticalAlignment = VerticalAlignment.Center };
        r.SetResourceReference(StyleProperty, "GxRadio");
        r.Checked += (_, _) => picked();
        return r;
    }

    bool _allPresets, _allWallpapers, _allThemes;

    // ───────── Préréglages ─────────

    sealed record Preset(string Name, string Theme, string Accent, string Secondary, string Wallpaper);

    static readonly Preset[] Presets =
    {
        new("Plume", "rubis", "", "", "vagues"),
        new("GX Classic", "rubis", "#FA1E4E", "#1A0C12", "vagues"),
        new("Lambda", "ambre", "#FF9F1C", "#16120C", "vagues"),
        new("After Eight", "neon", "#3EE6B5", "#0E1C18", "nebuleuse"),
        new("Pay-To-Win", "ambre", "#FFC23D", "#1E160A", "synthwave"),
        new("Ultraviolet", "amethyste", "#A970FF", "#140E22", "particules"),
        new("Sakura", "sakura", "#FF5FA8", "#1E1119", "aurore"),
        new("Glacier", "glacier", "#6DB6FF", "#0E1622", "aurore"),
    };

    void ApplyPreset(Preset p)
    {
        var s = App.Settings;
        s.AccentColor = p.Accent;
        s.SecondaryColor = p.Secondary;
        s.Wallpaper = p.Wallpaper;
        s.ShowWallpaper = true;
        s.ThemeMode = "dark";
        s.Save();
        StartPage.WriteConfig();
        if (ThemeManager.Current.Key != p.Theme) _host.SelectTheme(Theme.Find(p.Theme));
        else _host.GxApplyLook();
        Dispatcher.BeginInvoke(new Action(Build));
    }

    void BuildPresets()
    {
        Header("Préréglages", () => ApplyPreset(Presets[Random.Shared.Next(Presets.Length)]),
            () => { _allPresets = !_allPresets; Build(); }, _allPresets);
        var wrap = new WrapPanel();
        foreach (var p in _allPresets ? Presets : Presets.Take(4))
        {
            var preset = p;
            var accent = Theme.Parse(p.Accent != "" ? p.Accent : Theme.Find(p.Theme).Accent);
            var logo = Logo.Create(Theme.Find(p.Theme), accent, 34, withBackground: false);
            var tile = new Border
            {
                Width = 64, Height = 64, Margin = new Thickness(0, 0, 12, 8), CornerRadius = new CornerRadius(4),
                Child = logo, Cursor = Cursors.Hand, ToolTip = p.Name, BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Theme.Parse(p.Secondary != "" ? p.Secondary : Theme.Find(p.Theme).BgDeep)),
            };
            tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
            tile.MouseEnter += (_, _) => tile.BorderBrush = new SolidColorBrush(accent);
            tile.MouseLeave += (_, _) => tile.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
            tile.MouseLeftButtonUp += (_, _) => { GxSounds.Play("FEATURE_SWITCH_ON"); ApplyPreset(preset); };
            var label = Ui.Text(p.Name, 11, "TextDim");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var cell = new StackPanel();
            cell.Children.Add(tile);
            cell.Children.Add(label);
            cell.Margin = new Thickness(0, 0, 4, 4);
            wrap.Children.Add(cell);
        }
        Box(wrap, 14);
    }

    // ───────── Thèmes ─────────

    void BuildTheme()
    {
        Header("Thèmes", () =>
        {
            var dark = Theme.All.Where(t => !t.IsLight).ToArray();
            App.Settings.AccentColor = "";
            App.Settings.SecondaryColor = "";
            App.Settings.Save();
            _host.SelectTheme(dark[Random.Shared.Next(dark.Length)]);
            Dispatcher.BeginInvoke(new Action(Build));
        }, () => { _allThemes = !_allThemes; Build(); }, _allThemes);

        var stack = new StackPanel();
        // Cartes en forme d'onglet, avec trois pastilles de la couleur d'accent (comme Opera GX)
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var theme in Theme.All)
        {
            var t = theme;
            var accent = Theme.Parse(t.Accent);
            var dots = new StackPanel { Margin = new Thickness(10, 12, 0, 0) };
            for (int i = 0; i < 3; i++)
                dots.Children.Add(new Border { Width = 9, Height = 9, Margin = new Thickness(0, 0, 0, 6), Background = new SolidColorBrush(accent) });
            var shape = new Border
            {
                Width = 132, Height = 74, BorderThickness = new Thickness(1, 1, 1, 1), CornerRadius = new CornerRadius(3, 10, 3, 3),
                BorderBrush = new SolidColorBrush(accent), Child = dots, Cursor = Cursors.Hand,
                Background = new LinearGradientBrush(Theme.Parse(t.BgPanel), Theme.Parse(t.BgDeep), 90),
            };
            bool selected = ThemeManager.Current.Key == t.Key;
            var name = Ui.Text(t.Name, 12.5);
            var radio = Radio(selected, () => { if (ThemeManager.Current.Key != t.Key) { _host.SelectTheme(t); Dispatcher.BeginInvoke(new Action(Build)); } }, "theme" + GetHashCode());
            var foot = new DockPanel { Margin = new Thickness(12, 8, 4, 0) };
            DockPanel.SetDock(radio, Dock.Right);
            foot.Children.Add(radio);
            foot.Children.Add(name);
            var cell = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Width = 140 };
            cell.Children.Add(shape);
            cell.Children.Add(foot);
            shape.MouseLeftButtonUp += (_, _) => radio.IsChecked = true;
            row.Children.Add(cell);
        }
        // Rangée qui défile à la molette, avec la barre de position de GX
        stack.Children.Add(GxShell.Carousel(row));

        // Clair / Auto / Sombre
        var modes = new UniformGrid { Rows = 1, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (key, label) in new[] { ("light", "Clair"), ("auto", "Auto"), ("dark", "Sombre") })
        {
            var k = key;
            var rb = new RadioButton { Content = label, GroupName = "mode" + GetHashCode(), IsChecked = App.Settings.ThemeMode == key, Height = 40 };
            rb.SetResourceReference(StyleProperty, "GxSegment");
            rb.Checked += (_, _) => { _host.SetThemeMode(k); Dispatcher.BeginInvoke(new Action(Build)); };
            modes.Children.Add(rb);
        }
        stack.Children.Add(modes);
        Box(stack, 16);

        var modTheme = GxMods.Enabled.LastOrDefault(m => m.Has("theme"));
        if (modTheme != null) Note($"Le mod « {modTheme.Name} » impose ses couleurs (désactive-le dans GX Mods pour choisir les tiennes).");

        // Couleurs : avec « Afficher tout » (l'éditeur de thème d'Opera GX)
        if (!_allThemes && _only == null) return;
        var colors = new StackPanel();
        colors.Children.Add(Ui.Text("Couleur principale", 12.5, "TextDim"));
        var accents = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        var currentAccent = App.Settings.AccentColor;
        accents.Children.Add(Swatch(new SolidColorBrush(Theme.Parse(Theme.Find(App.Settings.Theme).Accent)), currentAccent == "",
            "Couleur du thème", () => SetAccent("")));
        foreach (var hex in AccentPresets)
            accents.Children.Add(Swatch(new SolidColorBrush(Theme.Parse(hex)),
                string.Equals(currentAccent, hex, StringComparison.OrdinalIgnoreCase), hex, () => SetAccent(hex)));
        colors.Children.Add(accents);

        // Teinte libre : aperçu pendant le glissement, appliquée au relâchement
        var (h, _, _) = Theme.ToHsl(ThemeManager.Accent);
        var hue = new Slider { Minimum = 0, Maximum = 359, Value = h, IsMoveToPointEnabled = true, Height = 22, Background = HueBrush() };
        var preview = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 4, 0, 10), Background = new SolidColorBrush(ThemeManager.Accent) };
        hue.ValueChanged += (_, e) => preview.Background = new SolidColorBrush(Theme.FromHsl(e.NewValue, 100, 56));
        void ApplyHue()
        {
            var hex = Theme.Hex(Theme.FromHsl(hue.Value, 100, 56));
            if (!string.Equals(hex, App.Settings.AccentColor, StringComparison.OrdinalIgnoreCase)) SetAccent(hex);
        }
        hue.PreviewMouseLeftButtonUp += (_, _) => ApplyHue();
        hue.LostMouseCapture += (_, _) => ApplyHue();
        colors.Children.Add(hue);
        colors.Children.Add(preview);

        colors.Children.Add(Ui.Text("Couleur secondaire (fonds)", 12.5, "TextDim"));
        var seconds = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (hex, name) in SecondaryPresets)
        {
            Brush fill = hex == "" ? new SolidColorBrush(Theme.Parse(Theme.Find(App.Settings.Theme).BgPanel)) : new SolidColorBrush(Theme.Parse(hex));
            seconds.Children.Add(Swatch(fill, string.Equals(App.Settings.SecondaryColor, hex, StringComparison.OrdinalIgnoreCase), name, () =>
            {
                App.Settings.SecondaryColor = hex;
                App.Settings.Save();
                _host.GxApplyLook();
                Dispatcher.BeginInvoke(new Action(Build));
            }));
        }
        colors.Children.Add(seconds);
        var colorBox = Box(colors, 16);
        colorBox.Margin = new Thickness(0, 12, 0, 0);
    }

    void SetAccent(string hex)
    {
        App.Settings.AccentColor = hex;
        App.Settings.Save();
        _host.GxApplyLook();
        Dispatcher.BeginInvoke(new Action(Build));
    }

    static LinearGradientBrush HueBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int i = 0; i <= 6; i++) brush.GradientStops.Add(new GradientStop(Theme.FromHsl(i * 60, 100, 55), i / 6.0));
        return brush;
    }

    // ───────── Fonds d'écran ─────────

    void BuildWallpaper()
    {
        var toggle = Gx.Toggle(App.Settings.ShowWallpaper, on =>
        {
            App.Settings.ShowWallpaper = on;
            App.Settings.Save();
            StartPage.WriteConfig();
            _host.RefreshStartPages();
        }, "Afficher le fond d'écran sur la page de démarrage");
        toggle.Margin = new Thickness(0, 0, 14, 0);
        Header("Fonds d'écran", null, () => { _allWallpapers = !_allWallpapers; Build(); }, _allWallpapers, toggle);

        var list = new StackPanel();
        void Line(string label, bool selected, Action pick, string? hint = null)
        {
            var row = new DockPanel { Margin = new Thickness(8, 6, 8, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var radio = Radio(selected, pick, "wall" + GetHashCode());
            DockPanel.SetDock(radio, Dock.Right);
            row.Children.Add(radio);
            var text = Ui.Text(label, 13.5);
            if (hint != null) text.ToolTip = hint;
            row.Children.Add(text);
            row.MouseLeftButtonUp += (_, _) => radio.IsChecked = true;
            list.Children.Add(row);
        }
        var w = App.Settings.Wallpaper;
        if (GxAssets.WallpaperReady)
            Line("Fond d'écran GX", w == "gx", () => SetWallpaper("gx"), "Le fond d'Opera GX, lu dans son installation sur cet ordinateur, aux couleurs de l'accent");
        Line(GxAssets.WallpaperReady ? "Vagues GX" : "Fond d'écran GX", w == "vagues", () => SetWallpaper("vagues"), "Vagues de lignes aux couleurs du thème");
        if (_allWallpapers)
        {
            foreach (var (id, name, animated) in StartPage.BuiltIn.Where(b => b.Id != "vagues" && b.Id != "gx"))
                Line(name + (animated ? " (animé)" : ""), w == id, () => SetWallpaper(id));
            if (GxMods.Wallpaper(ThemeManager.Current.IsLight) != null) Line("Fond du GX Mod", w == "mod", () => SetWallpaper("mod"));
        }
        Line("Personnalisée", w == "custom", () =>
        {
            if (App.Settings.WallpaperFile != "") SetWallpaper("custom");
            else ChooseWallpaperFile();
        }, "Ton image ou ta vidéo");
        var pick = Ui.TextButton("Choisir une image ou une vidéo…", "OutlineButton", (_, _) => ChooseWallpaperFile());
        pick.Height = 30;
        pick.Margin = new Thickness(8, 8, 8, 4);
        list.Children.Add(pick);
        var live = new DockPanel { Margin = new Thickness(8, 8, 8, 2) };
        var liveToggle = Gx.Toggle(App.Settings.LiveWallpaper, on =>
        {
            App.Settings.LiveWallpaper = on;
            App.Settings.Save();
            StartPage.WriteConfig();
            _host.RefreshStartPages();
        });
        DockPanel.SetDock(liveToggle, Dock.Right);
        live.Children.Add(liveToggle);
        live.Children.Add(Ui.Text("Fonds animés", 13));
        list.Children.Add(live);
        Box(list, 8);
    }

    void ChooseWallpaperFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Fond de la page de démarrage",
            Filter = "Images et vidéos|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.mp4;*.webm;*.m4v|Tous les fichiers|*.*",
        };
        if (!Pick(dialog)) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 500L * 1024 * 1024) { MessageBox.Show("Fichier trop gros (500 Mo au plus).", "Plume"); return; }
            StartPage.SetCustomWallpaper(dialog.FileName);
            _host.RefreshStartPages();
            Build();
        }
        catch (Exception ex) { MessageBox.Show("Impossible d'utiliser ce fichier : " + ex.Message, "Plume"); }
    }

    // ───────── Apparence de la page de démarrage ─────────

    /// <summary>Ligne « libellé ……… liste déroulante » (Interface, Cadre de la fenêtre…).</summary>
    DockPanel ComboRow(string label, (string Key, string Text)[] items, string current, Action<string> picked, StackPanel target)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var combo = new ComboBox { Width = 250, Height = 36, FontSize = 14 };
        combo.SetResourceReference(StyleProperty, "GxCombo");
        foreach (var (_, text) in items) combo.Items.Add(text);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Key == current));
        combo.SelectionChanged += (_, _) => { GxSounds.Play("CLICK"); picked(items[combo.SelectedIndex].Key); };
        DockPanel.SetDock(combo, Dock.Right);
        row.Children.Add(combo);
        var t = Ui.Text(label, 14.5);
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        target.Children.Add(row);
        return row;
    }

    /// <summary>Ligne « libellé ……… interrupteur » dans une carte (Configuration facile d'Opera GX).</summary>
    void SwitchRow(StackPanel target, string label, bool on, Action<bool> changed, string tooltip = "", bool beta = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6), MinHeight = 35 };
        var toggle = Gx.Toggle(on, changed, tooltip);
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        var text = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var t = Ui.Text(label, 14.5);
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxWidth = 250;
        if (tooltip != "") t.ToolTip = tooltip;
        text.Children.Add(t);
        if (beta)
        {
            var badge = new Border { CornerRadius = new CornerRadius(2), Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "Accent");
            var bt = new TextBlock { Text = "BETA", FontSize = 9.5, FontWeight = FontWeights.Bold };
            bt.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            badge.Child = bt;
            text.Children.Add(badge);
        }
        row.Children.Add(text);
        target.Children.Add(row);
    }

    /// <summary>Bouton d'Opera GX : rectangle au coin inférieur droit coupé (gris, ou à la couleur d'accent).</summary>
    static Border GxButton(string text, Action click, bool accent = false, string? glyph = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, FontSize = 14, FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, accent ? "OnAccent" : "TextMain");
        content.Children.Add(label);
        if (glyph != null)
        {
            var g = new TextBlock { Text = glyph, FontSize = 14, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            g.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            g.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            content.Children.Add(g);
        }
        var b = new Border { Child = content, Height = 38, Padding = new Thickness(18, 0, 18, 0), Cursor = Cursors.Hand };
        if (accent) b.SetResourceReference(Border.BackgroundProperty, "Accent");
        else b.Background = new SolidColorBrush(Color.FromRgb(0x4C, 0x57, 0x54));
        b.SizeChanged += (_, e) =>
        {
            double w = e.NewSize.Width, h = e.NewSize.Height, c = 8;
            b.Clip = new PathGeometry(new[] { new PathFigure(new Point(0, 0), new PathSegment[]
            {
                new LineSegment(new Point(w, 0), false), new LineSegment(new Point(w, h - c), false),
                new LineSegment(new Point(w - c, h), false), new LineSegment(new Point(0, h), false),
            }, true) });
        };
        b.MouseEnter += (_, _) => b.Opacity = 0.88;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonUp += (_, _) => { GxSounds.Play("CLICK"); click(); };
        return b;
    }

    void StartChanged()
    {
        App.Settings.Save();
        StartPage.WriteConfig();
        _host.RefreshStartPages();
    }

    // ───────── Apparence ─────────

    void BuildAppearance()
    {
        Header("Apparence");
        var s = App.Settings;
        var stack = new StackPanel();
        ComboRow("Interface", new[] { ("default", "Par défaut"), ("custom", "Personnalisée") }, s.StartUi, key =>
        {
            s.StartUi = key;
            StartChanged();
            Dispatcher.BeginInvoke(new Action(Build));
        }, stack);

        // Panneau plus sombre : un curseur par ligne, chacun sur sa propre bande (comme Opera GX)
        var inner = new StackPanel { Margin = new Thickness(18, 12, 18, 12) };
        if (s.StartUi == "custom")
        {
            void AddSlider(string label, double min, double max, double value, Action<double> set)
            {
                var line = new Grid { Margin = new Thickness(0, 4, 0, 4), Height = 38 };
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(245) });
                var band = new Border { CornerRadius = new CornerRadius(2) };
                band.SetResourceReference(Border.BackgroundProperty, "BgDeep");
                Grid.SetColumn(band, 1);
                line.Children.Add(band);
                var slider = new Slider { Minimum = min, Maximum = max, Value = value, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0) };
                slider.ValueChanged += (_, e) => set(e.NewValue);
                slider.PreviewMouseLeftButtonUp += (_, _) => StartChanged();
                Grid.SetColumn(slider, 1);
                line.Children.Add(slider);
                var t = Ui.Text(label, 14.5);
                t.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(t);
                inner.Children.Add(line);
            }
            AddSlider("Opacité", 0.2, 1, s.StartOpacity, v => s.StartOpacity = v);
            AddSlider("Flouter", 0, 30, s.StartBlur, v => s.StartBlur = v);
            AddSlider("Arrière-plan des éléments", 0, 0.9, s.StartElementBg, v => s.StartElementBg = v);
            AddSlider("Vignette", 0, 1, s.StartVignette, v => s.StartVignette = v);
        }
        SwitchRow(inner, "Mode concentration", s.FocusMode, on => { s.FocusMode = on; StartChanged(); },
            "La page de démarrage ne montre plus que la recherche.");
        var innerBox = new Border { Child = inner, CornerRadius = new CornerRadius(3), Margin = new Thickness(-8, 8, -8, 10) };
        innerBox.SetResourceReference(Border.BackgroundProperty, "BgInput");
        innerBox.Opacity = 1;
        stack.Children.Add(innerBox);

        ComboRow("Afficher le cadre de la fenêtre", new[] { ("outer", "Extérieur"), ("inner", "Intérieur"), ("none", "Aucun") }, s.WindowFrame, key =>
        {
            s.WindowFrame = key;
            s.Save();
            _host.ApplyWindowFrame();
        }, stack);
        if (_only == null)
        {
            SwitchRow(stack, "Utiliser les icônes GX Messenger", s.GxMessengerIcons, on => { s.GxMessengerIcons = on; s.Save(); _host.RenderSidebarPanels(); },
                "Logos des messageries d'une seule couleur, comme les autres icônes de la barre.");
            SwitchRow(stack, "Colorier les icônes avec une couleur primaire", s.IconsAccent, on => { s.IconsAccent = on; s.Save(); _host.GxApplyLook(); },
                "Icônes de la barre latérale et de la barre d'outils à la couleur d'accent (sinon en blanc).");
        }
        SwitchRow(stack, "Afficher la barre des favoris", s.ShowFavoritesBar, _ => _host.GxToggleFavoritesBar());
        if (_only != null)
        {
            // Page Paramètres → Apparence d'Opera GX : ces lignes suivent la barre des favoris
            SwitchRow(stack, "Réduire les animations", !s.LiveWallpaper, on => { s.LiveWallpaper = !on; StartChanged(); },
                "Fond d'écran figé sur la page de démarrage.");
            ComboRow("Zoom de la page", new[] { ("75", "75 %"), ("90", "90 %"), ("100", "100 %"), ("110", "110 %"), ("125", "125 %"), ("150", "150 %"), ("175", "175 %") },
                s.DefaultZoom.ToString(), key => { s.DefaultZoom = int.Parse(key); s.Save(); _host.UpdateToolbar(); }, stack);
        }
        Box(stack, 16);
    }

    // ───────── Fonctionnalités GX ─────────

    void BuildGxFeatures()
    {
        Header("Fonctionnalités GX");
        var s = App.Settings;
        var stack = new StackPanel();
        SwitchRow(stack, "Sons du navigateur", s.BrowserSounds, on => { s.BrowserSounds = on; s.Save(); },
            "Clics, survols, onglets… Volume de chaque son : Paramètres → Fonctionnalités.");
        SwitchRow(stack, "Sons du clavier", s.KeyboardSounds, on => { s.KeyboardSounds = on; s.Save(); _host.UpdateKeyboardHook(); });
        SwitchRow(stack, "Musique de fond", s.BackgroundMusic, on => { s.BackgroundMusic = on; s.Save(); BackgroundMusic.Apply(); },
            "Musique qui s'intensifie quand tu tapes et cliques, et s'apaise quand tu lis.");
        if (BrowserTab.Horizontal)
            SwitchRow(stack, "Afficher la barre latérale", s.ShowSidebar, on => { s.ShowSidebar = on; s.Save(); _host.ApplyTabLayout(); });
        SwitchRow(stack, "Forcer les pages sombres", s.ForceDarkAllSites, on =>
        {
            s.ForceDarkAllSites = on;
            if (on) s.DarkSites = true;
            s.Save();
            _host.ApplyAllProfiles();
            _host.UpdateDarkButton();
            _host.ApplyNightMode();
        }, "Assombrit aussi les sites qui n'ont pas de version sombre (moteur de Dark Reader, comme Brave).");
        SwitchRow(stack, "Shaders", s.ShadersEnabled, on =>
        {
            s.ShadersEnabled = on;
            s.Save();
            _host.ApplyShadersVisibility();
            _host.GxApplyPageStyles();
        }, "Filtres visuels sur les pages : icône Shaders de la barre latérale.");
        SwitchRow(stack, "Web modding", s.WebModding, on => { s.WebModding = on; s.Save(); _host.GxApplyPageStyles(); },
            "Les GX Mods peuvent changer l'apparence des sites (pages déjà ouvertes : après actualisation).");
        SwitchRow(stack, "Écran de démarrage", s.SplashScreen, on => { s.SplashScreen = on; s.Save(); });
        Box(stack, 16);
    }

    // ───────── Early Bird ─────────

    /// <summary>Encadré lumineux d'Opera GX (sans carte, halo d'accent), adapté : Plume se met à jour depuis ses paramètres.</summary>
    void BuildEarlyBird()
    {
        Header("Early Bird");
        var text = Ui.Text("Recevez les nouvelles versions de Plume dès leur sortie et testez les dernières fonctionnalités.", 14, "TextMain", weight: FontWeights.SemiBold);
        text.TextWrapping = TextWrapping.Wrap;
        text.VerticalAlignment = VerticalAlignment.Center;
        var button = GxButton("Vérifier les mises à jour", () => _host.OpenUpdatePage(), accent: true);
        button.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        text.Margin = new Thickness(0, 0, 18, 0);
        Grid.SetColumn(button, 1);
        grid.Children.Add(text);
        grid.Children.Add(button);
        var a = ThemeManager.Accent;
        var glow = new Border
        {
            Child = grid, Padding = new Thickness(28, 22, 28, 22),
            Background = new RadialGradientBrush(Color.FromArgb(0x40, a.R, a.G, a.B), Color.FromArgb(0, a.R, a.G, a.B)) { RadiusX = 0.75, RadiusY = 0.9 },
        };
        _stack.Children.Add(glow);
    }

    // ───────── Page de démarrage ─────────

    void BuildStartPage()
    {
        Header("Page de démarrage");
        var s = App.Settings;
        var stack = new StackPanel();
        ComboRow("Position d'Accès Rapide", new[] { ("auto", "Auto"), ("top", "Haut"), ("center", "Centre") }, s.QuickAccessPosition,
            key => { s.QuickAccessPosition = key; StartChanged(); }, stack);
        ComboRow("Effet de numérotation rapide", new[] { ("none", "Aucune"), ("lift", "Soulever"), ("glow", "Lueur"), ("zoom", "Zoom") }, s.TileAnimation,
            key => { s.TileAnimation = key; StartChanged(); }, stack);
        SwitchRow(stack, "Afficher les noms des accès rapides", s.ShowTileNames, on => { s.ShowTileNames = on; StartChanged(); });
        SwitchRow(stack, "Utiliser des tuiles d'accès rapide plus grandes", s.TileSize == "large", on => { s.TileSize = on ? "large" : "normal"; StartChanged(); });
        SwitchRow(stack, "Afficher les suggestions d'Accès rapide", s.ShowSuggestions, on => { s.ShowSuggestions = on; StartChanged(); });
        SwitchRow(stack, "Afficher la barre de recherche", s.ShowStartSearch, on => { s.ShowStartSearch = on; StartChanged(); });
        Box(stack, 16);
    }

    // ───────── Confidentialité & sécurité ─────────

    void BuildPrivacy()
    {
        Header("Confidentialité & sécurité");
        var s = App.Settings;
        var stack = new StackPanel();
        SwitchRow(stack, "Bloquer les publicités", s.AdBlock, async on =>
        {
            s.AdBlock = on;
            s.Save();
            _host.ApplyAllProfiles();
            _host.UpdateToolbar();
            await _host.RefreshYouTubeAdBlock();
        }, "Pubs et pop-ups publicitaires, y compris sur YouTube.");
        SwitchRow(stack, "Bloquer les traqueurs", s.StripTrackingParams && s.GlobalPrivacyControl, on =>
        {
            s.StripTrackingParams = on;
            s.GlobalPrivacyControl = on;
            s.Save();
        }, "Retire les paramètres de pistage des liens et demande aux sites de ne pas te suivre (GPC).");
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var clear = GxButton("Effacer", () => _host.ShowClearDataMenu(), glyph: "\uE74D");
        clear.Width = 130;
        DockPanel.SetDock(clear, Dock.Right);
        row.Children.Add(clear);
        var t = Ui.Text("Données de navigation", 14.5);
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        stack.Children.Add(row);
        Box(stack, 16);
    }

    Border WallTile(Brush fill, string name, bool selected, Action click)
    {
        var label = Ui.Text(name, 11, "TextMain");
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 4, 0, 0);
        var picture = new Border { Height = 56, CornerRadius = new CornerRadius(4), Background = fill };
        var stack = new StackPanel();
        stack.Children.Add(picture);
        stack.Children.Add(label);
        var tile = new Border
        {
            Width = 102, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(3), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2), Child = stack, Cursor = Cursors.Hand, ToolTip = name,
        };
        tile.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "BgPanel");
        tile.MouseLeftButtonUp += (_, _) => { GxSounds.Play("SWITCH_TOGGLE"); click(); };
        return tile;
    }

    bool Pick(OpenFileDialog dialog)
    {
        var owner = Window.GetWindow(this);
        return (owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true;
    }

    void SetWallpaper(string id)
    {
        App.Settings.Wallpaper = id;
        App.Settings.Save();
        StartPage.WriteConfig();
        _host.RefreshStartPages();
        Build();
    }

    // ───────── GX Mods ─────────

    void BuildMods()
    {
        Section("GX Mods", "I_Puzzle");
        Note("Thèmes, fonds d'écran, sons, musique et styles de sites au format officiel des GX Mods. " +
             "Installe un mod depuis son fichier .crx ou .zip.");

        foreach (var mod in GxMods.Installed)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement icon;
            if (mod.IconPath != null)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.UriSource = new Uri(mod.IconPath);
                    bmp.EndInit();
                    icon = new Image { Source = bmp, Width = 34, Height = 34 };
                }
                catch { icon = Ui.Icon("I_Puzzle"); }
            }
            else icon = Ui.Icon("I_Puzzle");
            icon.Margin = new Thickness(0, 0, 10, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Ui.Text(mod.Name, 13, "TextMain", weight: FontWeights.SemiBold));
            var summary = mod.Summary + (mod.Has("shaders") ? " (shaders non pris en charge)" : "");
            info.Children.Add(Ui.Text(summary + (mod.Author != "" ? " · " + mod.Author : ""), 11, "TextDim"));
            info.ToolTip = mod.Description != "" ? mod.Description : mod.Name;

            var toggle = Gx.Toggle(App.Settings.EnabledMods.Contains(mod.Id), on =>
            {
                GxMods.SetEnabled(mod, on);
                if (on && mod.Has("wallpaper")) { App.Settings.Wallpaper = "mod"; App.Settings.Save(); }
                if (!on && App.Settings.Wallpaper == "mod" && GxMods.Wallpaper(ThemeManager.Current.IsLight) == null)
                { App.Settings.Wallpaper = "aurore"; App.Settings.Save(); }
            });
            var remove = Ui.IconButton("I_Trash", "Désinstaller", (_, _) =>
            {
                if (MessageBox.Show($"Désinstaller le mod « {mod.Name} » ?", "Plume", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                GxMods.Remove(mod);
            }, 28);
            remove.Margin = new Thickness(6, 0, 0, 0);

            Grid.SetColumn(info, 1);
            Grid.SetColumn(toggle, 2);
            Grid.SetColumn(remove, 3);
            row.Children.Add(icon);
            row.Children.Add(info);
            row.Children.Add(toggle);
            row.Children.Add(remove);
            _stack.Children.Add(row);
        }

        var buttons = new UniformGrid { Rows = 1, Margin = new Thickness(0, 6, 0, 0) };
        var install = Ui.TextButton("Installer un mod…", "AccentButton", (_, _) => InstallMod());
        install.Height = 32;
        install.Margin = new Thickness(0, 0, 4, 0);
        var samples = Ui.TextButton("Mods d'exemple", "OutlineButton", (_, _) => _host.GxOpenUrl("https://github.com/opera-gaming/gxmods/tree/main/mods"));
        samples.Height = 32;
        samples.Margin = new Thickness(4, 0, 0, 0);
        buttons.Children.Add(install);
        buttons.Children.Add(samples);
        _stack.Children.Add(buttons);
    }

    async void InstallMod()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Installer un GX Mod",
            Filter = "GX Mods (*.crx, *.zip, manifest.json)|*.crx;*.zip;manifest.json|Tous les fichiers|*.*",
        };
        if (!Pick(dialog)) return;
        try
        {
            var path = Path.GetFileName(dialog.FileName).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(dialog.FileName)! : dialog.FileName;
            // Décompression en arrière-plan : l'interface reste fluide, même pour un gros mod
            IsEnabled = false;
            GxMod mod;
            try { mod = await Task.Run(() => GxMods.Install(path)); }
            finally { IsEnabled = true; }
            if (mod.Has("wallpaper")) { App.Settings.Wallpaper = "mod"; App.Settings.Save(); }
            GxSounds.Reset();
            GxSounds.Play("LEVEL_UPGRADE");
        }
        catch (Exception ex) { MessageBox.Show("Impossible d'installer ce mod : " + ex.Message, "Plume"); }
    }

    // ───────── Sons et musique ─────────

    void BuildSounds()
    {
        Section("Sons et musique", "I_Volume");
        ToggleRow("Sons du navigateur", App.Settings.BrowserSounds, on => { App.Settings.BrowserSounds = on; App.Settings.Save(); },
            "Clic, survol, ouverture et fermeture d'onglets, interrupteurs");
        ToggleRow("Sons du clavier", App.Settings.KeyboardSounds, on => { App.Settings.KeyboardSounds = on; App.Settings.Save(); _host.UpdateKeyboardHook(); },
            "Un son à chaque touche (lettre, espace, Entrée, effacement), dans Plume seulement");
        VolumeRow("Volume des sons", App.Settings.SoundVolume, v => App.Settings.SoundVolume = v);
        ToggleRow("Musique d'ambiance", App.Settings.BackgroundMusic, on =>
        {
            App.Settings.BackgroundMusic = on;
            App.Settings.Save();
            BackgroundMusic.Apply();
        }, "Musique qui s'adapte : elle s'intensifie quand tu tapes et cliques, s'apaise quand tu lis. " +
           "Elle se tait quand une page joue du son ou que Plume est en arrière-plan.");
        VolumeRow("Volume de la musique", App.Settings.BackgroundMusicVolume, v => App.Settings.BackgroundMusicVolume = v);
        if (GxMods.MusicTracks().Count > 0) Note("Musique fournie par un GX Mod activé.");
    }

    // ───────── Shaders ─────────

    void BuildShaders()
    {
        Section("Shaders", "I_Bolt");
        Note("Filtre visuel appliqué à tous les sites.");
        var wrap = new WrapPanel();
        foreach (var (id, name, _) in GxPage.Shaders)
        {
            var rb = new RadioButton { Content = name, GroupName = "shader" + GetHashCode(), IsChecked = App.Settings.Shader == id, Margin = new Thickness(0, 0, 6, 6) };
            rb.SetResourceReference(StyleProperty, "Chip");
            rb.Checked += (_, _) =>
            {
                App.Settings.Shader = id;
                App.Settings.Save();
                _host.GxApplyPageStyles();
            };
            wrap.Children.Add(rb);
        }
        _stack.Children.Add(wrap);
        var modShaders = GxMods.ShaderNames();
        if (modShaders.Count > 0)
            Note("Shaders des mods (" + string.Join(", ", modShaders) + ") : écrits pour le moteur d'Opera, ils ne peuvent pas tourner dans Plume.");
    }

    // ───────── Fonctions ─────────

    void BuildFeatures()
    {
        Section("Fonctions", "I_Sliders");
        ToggleRow("Panic Button", App.Settings.PanicButton, on => { App.Settings.PanicButton = on; App.Settings.Save(); },
            "F12 coupe le son, met les vidéos en pause et cache tout derrière un site sage. F12 à nouveau pour revenir.");
        var url = new TextBox { Text = App.Settings.PanicUrl, Height = 30, Margin = new Thickness(0, 0, 0, 6), ToolTip = "Site affiché par le Panic Button" };
        url.SetResourceReference(StyleProperty, "BareTextBox");
        var urlFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0, 8, 0), Child = url, Margin = new Thickness(0, 0, 0, 6) };
        urlFrame.SetResourceReference(Border.BorderBrushProperty, "Border");
        urlFrame.SetResourceReference(Border.BackgroundProperty, "BgInput");
        url.LostKeyboardFocus += (_, _) =>
        {
            var text = url.Text.Trim();
            if (!text.Contains("://")) text = "https://" + text;
            if (Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
            {
                App.Settings.PanicUrl = u.AbsoluteUri;
                App.Settings.Save();
            }
            url.Text = App.Settings.PanicUrl;
        };
        _stack.Children.Add(urlFrame);
        Sub("Touche du Panic Button");
        Segments("panickey", new[] { ("F12", "F12"), ("F9", "F9"), ("F10", "F10"), ("Pause", "Pause") }, App.Settings.PanicKey,
            k => { App.Settings.PanicKey = k; App.Settings.Save(); });

        ToggleRow("Forcer le mode sombre des pages", App.Settings.ForceDarkAllSites, on =>
        {
            App.Settings.ForceDarkAllSites = on;
            if (on) App.Settings.DarkSites = true;
            App.Settings.Save();
            _host.ApplyAllProfiles();
            _host.UpdateDarkButton();
            _host.ApplyNightMode();
        }, "Assombrit aussi les sites qui n'ont pas de version sombre (moteur de Dark Reader, comme Brave).");

        ToggleRow("Video Popout", App.Settings.VideoPopout, on => { App.Settings.VideoPopout = on; App.Settings.Save(); },
            "Bouton « Détacher la vidéo » sur les vidéos : la vidéo passe dans une fenêtre flottante, toujours au-dessus (nouvelles pages).");

        Sub("Économiseur de batterie");
        Segments("battery", new[] { ("auto", "Sur batterie"), ("on", "Toujours"), ("off", "Jamais") }, App.Settings.BatterySaverMode, key =>
        {
            App.Settings.BatterySaverMode = key;
            App.Settings.Save();
            BatterySaver.Update();
        });

        ToggleRow("Tab Islands (îlots d'onglets)", App.Settings.TabIslands, on => { App.Settings.TabIslands = on; App.Settings.Save(); },
            "Les onglets ouverts depuis une page sont regroupés avec elle, d'une même couleur (repliables par clic droit).");
        ToggleRow("Tab Traces (derniers onglets vus)", App.Settings.TabTraces, on => { App.Settings.TabTraces = on; App.Settings.Save(); },
            "Un point marque les cinq derniers onglets consultés.");
        ToggleRow("Écran de démarrage animé", App.Settings.SplashScreen, on => { App.Settings.SplashScreen = on; App.Settings.Save(); });
        ToggleRow("Onglets en haut (au redémarrage)", App.Settings.TabsOnTop, on => { App.Settings.TabsOnTop = on; App.Settings.Save(); });
    }
}

static class FluentExtensions
{
    public static T With<T>(this T item, Action<T> setup) { setup(item); return item; }
}
