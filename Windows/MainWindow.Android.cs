using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Plume;

/// <summary>Bouton « Plume sur Android » : copie l'appli sur le téléphone par câble USB (AndroidPhone.cs).</summary>
public partial class MainWindow
{
    bool _androidCopying;

    async void AndroidButton_Click(object sender, RoutedEventArgs e)
    {
        AndroidPopup.IsOpen = true;
        await BuildAndroidPanel();
    }

    async Task BuildAndroidPanel(string? message = null, bool success = false)
    {
        AndroidPanel.Children.Clear();
        AndroidPanel.Children.Add(PanelTitle("", "Plume sur Android")); // téléphone

        if (message != null)
            AndroidPanel.Children.Add(success ? Accent(message) : Warn(message));

        var apk = AndroidPhone.FindApk();
        if (apk == null)
        {
            AndroidPanel.Children.Add(Dim(
                "L'appli Android n'est pas livrée avec cette version de Plume. Télécharge l'artefact " +
                "« Plume-android » sur ce PC (page Actions du dépôt GitHub), puis choisis-le ici : " +
                "le .zip téléchargé ou l'APK qu'il contient.", new Thickness(2, 0, 0, 10)));
            AndroidPanel.Children.Add(SiteAction("", "Choisir l'appli Android…", ChooseAndroidApk));
            return;
        }

        if (_androidCopying)
        {
            AndroidPanel.Children.Add(Accent("Copie en cours…"));
            return;
        }

        if (!success)
            AndroidPanel.Children.Add(Dim("1. Branche ton téléphone à ce PC avec un câble USB.\n" +
                                          "2. Déverrouille-le, puis choisis « Transfert de fichiers » dans la notification USB.\n" +
                                          "3. Clique sur ton téléphone ci-dessous : Plume copie l'appli dans son dossier Téléchargements.",
                                          new Thickness(2, 0, 0, 10)));

        var searching = Dim("Recherche des téléphones…", new Thickness(2, 0, 0, 8));
        AndroidPanel.Children.Add(searching);
        List<AndroidPhone.Phone> phones;
        try { phones = await AndroidPhone.FindPhonesAsync(); }
        catch { phones = new(); }
        AndroidPanel.Children.Remove(searching);

        if (phones.Count == 0)
            AndroidPanel.Children.Add(Warn("Aucun téléphone détecté. Vérifie le câble et le mode « Transfert de fichiers »."));
        foreach (var phone in phones)
            AndroidPanel.Children.Add(SiteAction("", $"Copier sur {phone.Name}", () => CopyApkToPhone(apk, phone)));

        AndroidPanel.Children.Add(Dim($"Appli du {File.GetLastWriteTime(apk):d}.", new Thickness(2, 6, 0, 6)));
        AndroidPanel.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 2, 0, 6) }.WithBackground("Border"));
        AndroidPanel.Children.Add(SiteAction("", "Actualiser", async () => await BuildAndroidPanel()));
        AndroidPanel.Children.Add(SiteAction("", "Choisir une autre appli Android…", ChooseAndroidApk));
    }

    async void CopyApkToPhone(string apk, AndroidPhone.Phone phone)
    {
        _androidCopying = true;
        await BuildAndroidPanel();
        string message;
        bool success = false;
        try
        {
            var place = await AndroidPhone.CopyAsync(apk, phone);
            message = $"Appli copiée dans {place} ✓\nSur le téléphone, ouvre l'appli Fichiers → Téléchargements → " +
                      "Plume.apk, puis appuie sur Installer. Si Android le demande, autorise l'installation " +
                      "depuis l'appli Fichiers.";
            success = true;
        }
        catch (Exception ex)
        {
            message = ex is IOException ? ex.Message : "La copie a échoué : " + ex.Message;
        }
        _androidCopying = false;
        AndroidPopup.IsOpen = true; // la fenêtre de copie de Windows a pu la refermer
        await BuildAndroidPanel(message, success);
    }

    async void ChooseAndroidApk()
    {
        AndroidPopup.IsOpen = false;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choisir l'appli Android de Plume",
            Filter = "Appli Android (*.apk, *.zip)|*.apk;*.zip",
        };
        if (dialog.ShowDialog(this) != true) return;

        string? error = null;
        try { AndroidPhone.Import(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = ex.Message;
        }
        AndroidPopup.IsOpen = true;
        await BuildAndroidPanel(error);
    }

    StackPanel PanelTitle(string glyph, string title)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 8) };
        var icon = new TextBlock { Text = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        head.Children.Add(icon);
        head.Children.Add(new TextBlock
        {
            Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return head;
    }

    static TextBlock Warn(string text) => Colored(text, "Warning");
    static TextBlock Accent(string text) => Colored(text, "Accent");

    static TextBlock Colored(string text, string color)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 10), LineHeight = 17 };
        t.SetResourceReference(TextBlock.ForegroundProperty, color);
        return t;
    }
}
