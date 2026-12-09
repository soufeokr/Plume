using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Plume;

public partial class App : Application
{
    public static Settings Settings { get; private set; } = new();

    public App()
    {
        // Affiche toute erreur imprévue au lieu de fermer Plume sans rien dire
        DispatcherUnhandledException += (_, e) => { ShowCrash(e.Exception); e.Handled = true; Shutdown(1); };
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
        Task.Run(Updater.Cleanup); // fichiers laissés par la mise à jour précédente

        // Couleurs du thème choisi (et couleur d'accent forcée dans settings.json, s'il y en a une)
        ThemeManager.Apply(Theme.Find(Settings.Theme));

        base.OnStartup(e);
    }

    static void ShowCrash(Exception? ex)
    {
        var text = ex?.ToString() ?? "Erreur inconnue";
        var log = Path.Combine(Settings.Folder, "crash.txt");
        try { Directory.CreateDirectory(Settings.Folder); File.WriteAllText(log, text); } catch { }
        try { Clipboard.SetText(text); } catch { }
        MessageBox.Show(text + "\n\n(Ce message est copié dans le presse-papiers et enregistré dans " + log + ")",
                        "Plume – erreur", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
