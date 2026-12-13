using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Les processus de Chromium (pages, GPU, réseau…) sont ce même programme relancé : dans le Gestionnaire
        // des tâches, tout apparaît sous « Plume » au lieu de « CefSharp.BrowserSubprocess ».
        int exit = CefSharp.BrowserSubprocess.SelfHost.Main(args);
        if (exit >= 0) return exit;
        var app = new App();
        return app.Run();
    }
}

/// <summary>Plume Chromium : même réglages et même bloqueur que Plume, moteur Chromium embarqué (CEF).</summary>
public class App : Application
{
    public static Settings Settings { get; } = Settings.Load();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            try { File.AppendAllText(Path.Combine(Settings.Folder, "chromium-erreurs.txt"), DateTime.Now + " " + ex.Exception + "\n\n"); } catch { }
        };

        // Mêmes styles, icônes et thème que Plume
        foreach (var name in new[] { "BaseStyles", "Icons", "GxStyles", "MusicStyles" })
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/PlumeChromium;component/Shared/{name}.xaml") });
        var theme = Theme.All.FirstOrDefault(t => t.Key == Settings.Theme) ?? Theme.All[0];
        ThemeManager.Apply(theme);

        // Moteur Chromium embarqué : profil séparé de celui de Plume (WebView2)
        var root = Path.Combine(Settings.Folder, "Chromium");
        var cef = new CefSettings
        {
            RootCachePath = root,
            CachePath = Path.Combine(root, "Default"),
            Locale = "fr",
            AcceptLanguageList = "fr-FR,fr,en-US,en",
            PersistSessionCookies = true,
            LogSeverity = LogSeverity.Disable,
            BrowserSubprocessPath = Environment.ProcessPath!,
        };
        // Vie privée : pas d'adresse IP locale révélée par WebRTC (les appels vidéo marchent toujours)
        if (Settings.WebRtcProtection) cef.CefCommandLineArgs["force-webrtc-ip-handling-policy"] = "default_public_interface_only";
        if (Settings.DarkSites) cef.CefCommandLineArgs["force-dark-mode"] = "1";
        cef.CefCommandLineArgs["enable-features"] = "ParallelDownloading";
        if (!Cef.Initialize(cef, performDependencyCheck: true, browserProcessHandler: null))
        {
            MessageBox.Show("Le moteur Chromium n'a pas pu démarrer.", "Plume Chromium");
            Shutdown(1);
            return;
        }

        AdBlocker.Init();
        MainWindow = new ChromiumWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cef.Shutdown();
        base.OnExit(e);
    }
}

/// <summary>Petits éléments d'interface (texte, bouton icône) aux couleurs du thème.</summary>
public static class UiKit
{
    public static TextBlock Text(string text, double size, string brush = "TextMain", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (weight != null) t.FontWeight = weight.Value;
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>Bouton plat avec un glyphe Segoe Fluent Icons.</summary>
    public static Button Glyph(string glyph, string tooltip, Action click, double size = 34, double font = 14)
    {
        var text = new TextBlock { Text = glyph, FontSize = font, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var b = Flat(text, tooltip, size);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Flat(object content, string tooltip, double size = 34)
    {
        var b = new Button { Content = content, Width = size, Height = size, ToolTip = tooltip, Cursor = System.Windows.Input.Cursors.Hand, Focusable = false };
        b.Template = FlatTemplate();
        b.SetResourceReference(Control.ForegroundProperty, "TextMain");
        b.Background = Brushes.Transparent;
        return b;
    }

    static ControlTemplate? _flat;
    static ControlTemplate FlatTemplate()
    {
        if (_flat != null) return _flat;
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var t = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("BgHover"), "Bd"));
        t.Triggers.Add(hover);
        t.Seal();
        return _flat = t;
    }
}
