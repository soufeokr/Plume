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
    readonly StackPanel _stack = new() { Margin = new Thickness(16, 10, 16, 20) };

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

    public EasySetupPanel(MainWindow host)
    {
        _host = host;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = _stack;
        Build();
        GxMods.Changed += () => Dispatcher.BeginInvoke(new Action(Build));
    }

    public void Build()
    {
        _stack.Children.Clear();
        BuildTheme();
        BuildWallpaper();
        BuildMods();
        BuildSounds();
        BuildShaders();
        BuildFeatures();

        var all = Ui.TextButton("Tous les paramètres", "OutlineButton", (_, _) => _host.GxOpenSettings());
        all.Margin = new Thickness(0, 18, 0, 0);
        all.Height = 36;
        all.HorizontalAlignment = HorizontalAlignment.Stretch;
        _stack.Children.Add(all);
    }

    // ───────── Éléments communs ─────────

    void Section(string title, string iconKey)
    {
        var icon = Ui.Icon(iconKey, "IcoSm");
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 8, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 10) };
        row.Children.Add(icon);
        row.Children.Add(Ui.Text(title.ToUpperInvariant(), 13, "TextMain", head: true, weight: FontWeights.Bold));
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

    void BuildTheme()
    {
        Section("Thème", "I_Moon");
        bool light = ThemeManager.Current.IsLight;
        Segments("mode", new[] { ("dark", "Sombre"), ("light", "Clair") }, light ? "light" : "dark", key =>
        {
            var s = App.Settings;
            if (key == "light" && !ThemeManager.Current.IsLight)
            {
                s.LastDarkTheme = ThemeManager.Current.Key;
                _host.SelectTheme(Theme.Find("nacre"));
            }
            else if (key == "dark" && ThemeManager.Current.IsLight)
                _host.SelectTheme(Theme.Find(Theme.All.Any(t => t.Key == s.LastDarkTheme && !t.IsLight) ? s.LastDarkTheme : "rubis"));
            Dispatcher.BeginInvoke(new Action(Build));
        });

        var modTheme = GxMods.Enabled.LastOrDefault(m => m.Has("theme"));
        if (modTheme != null) Note($"Le mod « {modTheme.Name} » impose ses couleurs (désactive-le dans GX Mods pour choisir les tiennes).");

        Sub("Couleur principale");
        var accents = new WrapPanel();
        var currentAccent = App.Settings.AccentColor;
        accents.Children.Add(Swatch(new SolidColorBrush(Theme.Parse(Theme.Find(App.Settings.Theme).Accent)), currentAccent == "",
            "Couleur du thème", () => SetAccent("")));
        foreach (var hex in AccentPresets)
            accents.Children.Add(Swatch(new SolidColorBrush(Theme.Parse(hex)),
                string.Equals(currentAccent, hex, StringComparison.OrdinalIgnoreCase), hex, () => SetAccent(hex)));
        _stack.Children.Add(accents);

        // Teinte libre (comme la roue de couleurs d'Opera GX)
        var (h, _, _) = Theme.ToHsl(ThemeManager.Accent);
        Sub("Teinte personnalisée");
        var hue = new Slider { Minimum = 0, Maximum = 359, Value = h, IsMoveToPointEnabled = true, Height = 22 };
        hue.Background = HueBrush();
        // Aperçu pendant le glissement ; la couleur n'est appliquée qu'au relâchement (tout Plume se recolore)
        var preview = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 4, 0, 0), Background = new SolidColorBrush(ThemeManager.Accent) };
        hue.ValueChanged += (_, e) => preview.Background = new SolidColorBrush(Theme.FromHsl(e.NewValue, 100, 56));
        void ApplyHue()
        {
            var hex = Theme.Hex(Theme.FromHsl(hue.Value, 100, 56));
            if (string.Equals(hex, App.Settings.AccentColor, StringComparison.OrdinalIgnoreCase)) return;
            SetAccent(hex);
        }
        hue.PreviewMouseLeftButtonUp += (_, _) => ApplyHue();
        hue.LostMouseCapture += (_, _) => ApplyHue();
        _stack.Children.Add(hue);
        _stack.Children.Add(preview);

        Sub("Couleur secondaire (fonds)");
        var seconds = new WrapPanel();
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
        _stack.Children.Add(seconds);

        Sub("Thèmes Plume");
        var cards = new WrapPanel();
        _host.FillThemeCards(cards);
        _stack.Children.Add(cards);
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

    // ───────── Fond d'écran ─────────

    void BuildWallpaper()
    {
        Section("Fond d'écran", "I_Globe");
        var wrap = new WrapPanel();
        var accent = ThemeManager.Accent;
        var bg = Theme.Parse(ThemeManager.Current.BgDeep);
        Brush Preview(string id) => id switch
        {
            "aurore" => new LinearGradientBrush(accent, Theme.FromHsl(Theme.ToHsl(accent).H + 150, 90, 45), 35),
            "synthwave" => new LinearGradientBrush(Color.FromRgb(0x12, 0x05, 0x1F), accent, 90),
            "particules" => new RadialGradientBrush(Theme.Mix(bg, accent, 0.35), bg),
            "nebuleuse" => new RadialGradientBrush(accent, Color.FromRgb(0x10, 0x10, 0x30)),
            _ => new SolidColorBrush(bg),
        };

        foreach (var (id, name, animated) in StartPage.BuiltIn)
            wrap.Children.Add(WallTile(Preview(id), name + (animated ? " (animé)" : ""), App.Settings.Wallpaper == id, () => SetWallpaper(id)));

        var modWall = GxMods.Wallpaper(ThemeManager.Current.IsLight);
        if (modWall != null)
        {
            Brush fill = new SolidColorBrush(accent);
            var image = modWall.Poster ?? modWall.File;
            if (Path.GetExtension(image).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif")
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 200;
                    bmp.UriSource = new Uri(image);
                    bmp.EndInit();
                    fill = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
                catch { }
            }
            wrap.Children.Add(WallTile(fill, "Fond du mod", App.Settings.Wallpaper == "mod", () => SetWallpaper("mod")));
        }
        if (App.Settings.WallpaperFile != "")
            wrap.Children.Add(WallTile(new SolidColorBrush(Theme.Mix(bg, accent, 0.2)), "Mon fond", App.Settings.Wallpaper == "custom",
                () => SetWallpaper("custom")));
        _stack.Children.Add(wrap);

        var pick = Ui.TextButton("Choisir une image ou une vidéo…", "OutlineButton", (_, _) =>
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
        });
        pick.Height = 32;
        pick.HorizontalAlignment = HorizontalAlignment.Stretch;
        pick.Margin = new Thickness(0, 4, 0, 6);
        _stack.Children.Add(pick);

        ToggleRow("Fonds d'écran animés", App.Settings.LiveWallpaper, on =>
        {
            App.Settings.LiveWallpaper = on;
            App.Settings.Save();
            StartPage.WriteConfig();
            _host.RefreshStartPages();
        }, "Fonds animés et vidéos sur la page de démarrage (arrêtés par l'économiseur de batterie)");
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
        ToggleRow("Panic Button (F12)", App.Settings.PanicButton, on => { App.Settings.PanicButton = on; App.Settings.Save(); },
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
        ToggleRow("Barre des favoris", App.Settings.ShowFavoritesBar, _ => _host.GxToggleFavoritesBar());
        ToggleRow("Onglets en haut (au redémarrage)", App.Settings.TabsOnTop, on => { App.Settings.TabsOnTop = on; App.Settings.Save(); });
    }
}

static class FluentExtensions
{
    public static T With<T>(this T item, Action<T> setup) { setup(item); return item; }
}
