using System.Windows;

namespace Plume;

/// <summary>Extensions : page de gestion et installation depuis Opera addons, le Chrome Web Store ou Edge Add-ons.</summary>
public partial class MainWindow
{
    ExtensionsWindow? _extensionsWindow;
    bool _installingExtension;

    void OpenExtensionsWindow()
    {
        if (_extensionsWindow != null) { _extensionsWindow.Activate(); return; }
        _extensionsWindow = new ExtensionsWindow(this, () => MainProfile, url => _ = NewTab(url));
        _extensionsWindow.Closed += (_, _) => _extensionsWindow = null;
        _extensionsWindow.Show();
    }

    async void StoreButton_Click(object sender, RoutedEventArgs e)
    {
        var item = ExtensionStore.Recognize(_active?.Url);
        if (item == null || _installingExtension) return;
        var profile = MainProfile;
        if (profile == null) return;

        _installingExtension = true;
        StoreButton.IsEnabled = false;
        StoreButtonText.Text = "Téléchargement…";
        ExtensionStore.Package? package = null;
        try
        {
            package = await ExtensionStore.DownloadAsync(item);
            var answer = MessageBox.Show(this,
                $"Ajouter « {package.Name} » à Plume ?\n\n" +
                $"Source : {item.StoreName}" + (package.Version != "" ? $" · version {package.Version}" : "") + "\n\n" +
                "Cette extension pourra :\n" + ExtensionStore.DescribePermissions(package.Permissions) + "\n\n" +
                (package.ManifestVersion < 3
                    ? "⚠ C'est une ancienne extension (Manifest V2). Le moteur Edge de Plume ne les accepte presque plus : " +
                      "elle risque de ne pas s'installer ou de ne pas fonctionner. Cherche une version plus récente si possible.\n\n"
                    : "") +
                "Installe seulement les extensions en qui tu as confiance.",
                "Ajouter une extension – Plume", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) { ExtensionStore.Discard(package); return; }

            StoreButtonText.Text = "Installation…";
            var dir = ExtensionStore.Commit(item, package);
            package = null;
            var info = await Extensions.InstallAsync(profile, dir);
            StoreButtonText.Text = "Ajoutée ✓";
            ShowToast($"« {info.Name} » est installée. Elle est dans le menu des extensions (icône pièce de puzzle).");
            await Task.Delay(2500);
        }
        catch (Exception ex)
        {
            if (package != null) ExtensionStore.Discard(package);
            MessageBox.Show(this, "Impossible d'ajouter cette extension.\n\n" + ex.Message +
                "\n\nCertaines extensions ne fonctionnent pas dans le moteur Edge WebView2 utilisé par Plume.",
                "Plume", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _installingExtension = false;
            StoreButton.IsEnabled = true;
            StoreButtonText.Text = "Ajouter à Plume";
        }
    }
}
