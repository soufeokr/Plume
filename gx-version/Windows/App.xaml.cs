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
        Settings = Settings.Load();

        // Applique la couleur d'accent choisie dans settings.json
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(Settings.AccentColor);
            Resources["AccentColor"] = color;
            Resources["Accent"] = new SolidColorBrush(color);
            Resources["AccentSoft"] = new SolidColorBrush(Color.FromArgb(48, color.R, color.G, color.B));
        }
        catch { /* couleur invalide : on garde le rouge par défaut */ }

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
