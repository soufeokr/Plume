using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Plume;

public partial class App : Application
{
    /// <summary>Paramètres réinitialisés : plus aucune sauvegarde jusqu'à la fermeture.</summary>
    public static bool SkipSettingsSave;

    /// <summary>Lancé par le banc de test (plume.exe --selftest) : aucune fenêtre bloquante, rapport dans un fichier.</summary>
    public static bool SelfTestMode;

    public static Settings Settings { get; private set; } = new();

    public App()
    {
        // Une erreur imprévue n'arrête plus Plume : elle est notée, signalée, et la navigation continue.
        // Seule une série d'erreurs rapprochées (Plume dans un état incohérent) le ferme.
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            if (SelfTestMode) { SelfTest.NoteCrash(e.Exception.ToString()); return; }
            var now = DateTime.UtcNow;
            _errors.RemoveAll(t => now - t > TimeSpan.FromSeconds(15));
            _errors.Add(now);
            if (_errors.Count >= 4) { ShowCrash(e.Exception, fatal: true); Shutdown(1); return; }
            ShowCrash(e.Exception, fatal: false);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowCrash(e.ExceptionObject as Exception);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Relancé par la mise à jour : on attend que l'ancien Plume soit bien fermé (son cache, ses données)
        var after = Array.IndexOf(e.Args, "--after-update");
        if (after >= 0 && after + 1 < e.Args.Length && int.TryParse(e.Args[after + 1], out var oldPid))
        {
            try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(20000); } catch { /* déjà fermé */ }
        }

        Settings = Settings.Load();
        if (SelfTestMode) SelfTest.PrepareSettings(Settings);
        Task.Run(Updater.Cleanup); // fichiers laissés par la mise à jour précédente

        // Couleurs du thème choisi (et couleur d'accent forcée dans settings.json, s'il y en a une)
        GxMods.Load();
        ChromeExtensions.Load(); // un GX Mod activé peut changer les couleurs
        if (Settings.GxLookVersion < 1)
        {
            // Copie d'Opera GX : fonds GX Classic ; l'accent du thème d'avant est conservé
            var old = Theme.Find(Settings.Theme);
            if (string.IsNullOrWhiteSpace(Settings.AccentColor) && old.Key != "gx") Settings.AccentColor = old.Accent;
            Settings.Theme = "gx";
            Settings.LastDarkTheme = "gx";
            Settings.SecondaryColor = "";
            if (Settings.Wallpaper == "vagues") Settings.Wallpaper = "gx"; // fond d'Opera GX s'il est installé (sinon les vagues)
            Settings.GxLookVersion = 1;
            Settings.Save();
        }
        if (Settings.GxLookVersion < 2)
        {
            // Thèmes d'Opera GX : on passe sur « Lambda », celui de l'Opera GX de cet ordinateur (accent #FF9900)
            if (Settings.Theme is "gx" or "") { Settings.Theme = "lambda"; Settings.AccentColor = ""; }
            if (Settings.LastDarkTheme == "gx") Settings.LastDarkTheme = "lambda";
            Settings.GxLookVersion = 2;
            Settings.Save();
        }
        if (Settings.ThemeMode == "auto") Settings.Theme = ThemeForMode();
        ThemeManager.Apply(Theme.Find(Settings.Theme));
        GxAssets.ApplyFonts(Resources); // polices d'Opera GX, lues dans son installation si elle existe

        // Moteur Chromium : démarré avant la fenêtre (la page de démarrage doit être prête avant lui)
        StartPage.Prepare();
        if (!Engine.Init())
        {
            if (SelfTestMode) { SelfTest.ChildFatal("Le moteur Chromium n'a pas pu démarrer."); Shutdown(2); return; }
            // Un Plume tourne déjà avec ce profil : il ouvre lui-même la fenêtre ou le lien demandé (Engine.cs)
            bool otherPlume = System.Diagnostics.Process.GetProcessesByName("Plume").Any(p => p.Id != Environment.ProcessId);
            bool trial = System.Diagnostics.Process.GetProcessesByName("PlumeChromium").Length > 0;
            if (trial)
                MessageBox.Show("L'ancienne version d'essai « Plume Chromium » est ouverte et utilise le même profil.\n\n" +
                                "Ferme-la, puis relance Plume.", "Plume", MessageBoxButton.OK, MessageBoxImage.Information);
            else if (!otherPlume)
                MessageBox.Show("Le moteur Chromium de Plume n'a pas pu démarrer.", "Plume", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(otherPlume ? 0 : 1);
            return;
        }
        Task.Run(LegacyIdentity.RemoveOnce); // ancienne version WebView2 : paquet d'identité retiré une fois

        base.OnStartup(e);
        if (SelfTestMode) SelfTest.StartChild();
    }

    /// <summary>Thème selon le mode choisi : clair (Nacre), sombre (le dernier thème sombre), ou comme Windows.</summary>
    public static string ThemeForMode()
    {
        var s = Settings;
        bool light = s.ThemeMode switch
        {
            "light" => true,
            "dark" => false,
            _ => WindowsUsesLightTheme(),
        };
        if (light) return "nacre";
        var dark = Theme.All.FirstOrDefault(t => t.Key == s.LastDarkTheme && !t.IsLight) ?? Theme.All[0];
        return dark.Key;
    }

    static bool WindowsUsesLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Engine.Shutdown();
        base.OnExit(e);
        ChromeExtensions.FlushLog();
    }

    static readonly List<DateTime> _errors = new();
    static bool _showing;

    static void ShowCrash(Exception? ex, bool fatal = true)
    {
        var text = ex?.ToString() ?? "Erreur inconnue";
        var log = Path.Combine(Settings.Folder, "crash.txt");
        try { Directory.CreateDirectory(Settings.Folder); File.WriteAllText(log, text); } catch { }
        ChromeExtensions.FlushLog();
        if (SelfTestMode) { SelfTest.NoteCrash(text); return; }
        try { Clipboard.SetText(text); } catch { }
        if (_showing) return; // une seule fenêtre d'erreur à la fois
        _showing = true;
        try
        {
            var first = (ex?.GetType().Name ?? "Erreur") + " : " + (ex?.Message ?? "");
            MessageBox.Show((fatal
                    ? "Plume a rencontré plusieurs erreurs d'affilée et doit se fermer.\n\n"
                    : "Une erreur est survenue, mais Plume continue de fonctionner.\n\n") + first +
                "\n\nLe détail est copié dans le presse-papiers et enregistré dans " + log,
                "Plume – erreur", MessageBoxButton.OK, fatal ? MessageBoxImage.Error : MessageBoxImage.Warning);
        }
        finally { _showing = false; }
    }
}

/// <summary>
/// Point d'entrée de la fenêtre, appelé par Plume.exe (Lanceur/Plume.cpp). Les processus du moteur Chromium (pages, GPU,
/// réseau…) sont ce même Plume.exe relancé, mais ils s'arrêtent au lanceur : ils ne chargent pas .NET.
/// Dans le Gestionnaire des tâches, tout apparaît donc sous « Plume ».
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Compilé sans le lanceur (Visual Studio) : les processus du moteur passent encore par ici
        int exit = CefSharp.BrowserSubprocess.SelfHost.Main(args);
        if (exit >= 0) return exit;
        // Réglages posés par le lanceur pour .NET : pas pour les programmes que Plume ouvre
        Environment.SetEnvironmentVariable("DOTNET_GCgen0size", null);
        Environment.SetEnvironmentVariable("DOTNET_GCgen0MaxBudget", null);
        // Banc de test des extensions : le chef d'orchestre lance un Plume isolé par extension (SelfTest.cs)
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Orchestrate(args);
        if (args.Contains("--selftest-child")) App.SelfTestMode = true;
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
