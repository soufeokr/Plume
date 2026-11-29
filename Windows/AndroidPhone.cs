using System.IO;
using System.IO.Compression;

namespace Plume;

/// <summary>
/// Installe l'appli Android sur le téléphone par câble USB. Le dépôt GitHub étant privé, le téléphone
/// ne peut pas y télécharger l'APK : Plume le copie dans le dossier Download du téléphone, branché
/// en mode « Transfert de fichiers » (MTP), en passant par l'Explorateur de Windows.
/// Aucun réseau n'est utilisé.
/// </summary>
public static class AndroidPhone
{
    public const string ApkName = "Plume-android.apk";
    /// <summary>Nom du fichier sur le téléphone.</summary>
    const string PhoneFileName = "Plume.apk";

    /// <summary>APK livré à côté de Plume.exe (versions compilées par GitHub).</summary>
    static string BundledApk => Path.Combine(AppContext.BaseDirectory, ApkName);

    /// <summary>APK choisi à la main (copie gardée pour les fois suivantes).</summary>
    static string ChosenApk => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Plume", "android", ApkName);

    /// <summary>Le plus récent des deux, ou null s'il n'y en a aucun.</summary>
    public static string? FindApk() =>
        new[] { BundledApk, ChosenApk }.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

    /// <summary>
    /// Garde une copie de l'APK choisi. Accepte aussi le zip téléchargé depuis GitHub
    /// (artefact « Plume-android »), qui contient l'APK.
    /// </summary>
    public static string Import(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ChosenApk)!);
        var temp = ChosenApk + ".tmp";
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !IsApk(path))
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("Ce zip ne contient aucune appli Android (.apk).");
            entry.ExtractToFile(temp, overwrite: true);
        }
        else
        {
            File.Copy(path, temp, overwrite: true);
        }

        if (!IsApk(temp))
        {
            File.Delete(temp);
            throw new InvalidDataException("Ce fichier n'est pas une appli Android (.apk).");
        }
        File.Move(temp, ChosenApk, overwrite: true);
        File.SetLastWriteTimeUtc(ChosenApk, DateTime.UtcNow); // devient le plus récent
        return ChosenApk;
    }

    /// <summary>Un APK est un zip qui contient AndroidManifest.xml.</summary>
    static bool IsApk(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry("AndroidManifest.xml") != null;
        }
        catch { return false; }
    }

    // ───────── Téléphones branchés (via l'Explorateur : « Ce PC ») ─────────

    public record Phone(string Name, string ShellPath);

    /// <summary>Appareils USB en mode transfert de fichiers visibles dans « Ce PC ».</summary>
    public static Task<List<Phone>> FindPhonesAsync() => OnShellThread(() =>
    {
        var phones = new List<Phone>();
        dynamic thisPc = Shell().NameSpace(17); // ssfDRIVES = Ce PC
        dynamic items = thisPc.Items();
        for (int i = 0; i < items.Count; i++)
        {
            dynamic item = items.Item(i);
            string path = item.Path;
            // Les téléphones (MTP) ont une adresse du type ::{…}\\?\usb#vid_…
            if (path.Contains("usb#vid", StringComparison.OrdinalIgnoreCase))
                phones.Add(new Phone((string)item.Name, path));
        }
        return phones;
    });

    /// <summary>
    /// Copie l'APK dans le dossier Download du téléphone (Windows affiche sa fenêtre de copie)
    /// et attend qu'il y soit en entier. Renvoie le dossier de destination, pour l'afficher.
    /// </summary>
    public static Task<string> CopyAsync(string apk, Phone phone) => OnShellThread<string>(() =>
    {
        dynamic shell = Shell();
        dynamic? device = shell.NameSpace(phone.ShellPath);
        if (device == null) throw new IOException("Le téléphone n'est plus branché.");

        dynamic? storage = PickStorage(device);
        if (storage == null)
            throw new IOException("Le stockage du téléphone n'est pas accessible. Déverrouille le téléphone et " +
                                  "choisis « Transfert de fichiers » dans la notification USB, puis réessaie.");
        dynamic? download = Child(storage, "Download");
        dynamic target = download != null ? download.GetFolder : storage;
        return CopyTo(target, apk, $"{phone.Name} › {storage.Title}" + (download != null ? " › Download" : ""));
    });

    /// <summary>Copie dans un dossier de l'Explorateur (téléphone, ou dossier ordinaire pour les tests).</summary>
    static string CopyTo(dynamic folder, string apk, string label)
    {
        // Le fichier garde son nom en arrivant : on le prépare sous le nom voulu, dans un dossier au nom
        // imprévisible, et on le garde ouvert en lecture seule pendant la copie : aucun autre programme
        // ne peut le remplacer par une autre appli avant qu'il parte sur le téléphone
        var staging = Path.Combine(Path.GetTempPath(), "Plume-android-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var source = Path.Combine(staging, PhoneFileName);
        try
        {
            File.Copy(apk, source);
            using var locked = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = locked.Length;

            folder.CopyHere(source, 16); // 16 = « Oui pour tout » si le fichier existe déjà

            // La copie vers un téléphone continue après le retour de CopyHere : on attend le fichier complet
            var deadline = DateTime.Now.AddMinutes(3);
            while (DateTime.Now < deadline)
            {
                object? copied = Child(folder, PhoneFileName);
                if (copied != null && (long)((dynamic)copied).Size == length) return label;
                Thread.Sleep(500);
            }
            throw new IOException("La copie n'a pas abouti. Vérifie que le téléphone est déverrouillé et réessaie.");
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    /// <summary>Le stockage interne (une carte SD peut apparaître à côté).</summary>
    static dynamic? PickStorage(dynamic device)
    {
        dynamic items = device.Items();
        dynamic? first = null;
        for (int i = 0; i < items.Count; i++)
        {
            dynamic item = items.Item(i);
            if (!(bool)item.IsFolder) continue;
            string name = ((string)item.Name).ToLowerInvariant();
            if (name.Contains("intern") || name.Contains("partag") || name.Contains("shared") || name.Contains("phone"))
                return item.GetFolder;
            first ??= item;
        }
        return first?.GetFolder;
    }

    /// <summary>
    /// Élément d'un dossier de l'Explorateur, par son nom. L'Explorateur affiche les noms sans
    /// extension si l'option « Extensions de noms de fichiers » est désactivée : on accepte les deux.
    /// </summary>
    static dynamic? Child(dynamic folder, string name)
    {
        var bare = Path.GetFileNameWithoutExtension(name);
        dynamic items = folder.Items();
        for (int i = 0; i < items.Count; i++)
        {
            dynamic item = items.Item(i);
            string shown = item.Name;
            if (string.Equals(shown, name, StringComparison.OrdinalIgnoreCase)) return item;
            if (bare != name && !(bool)item.IsFolder && string.Equals(shown, bare, StringComparison.OrdinalIgnoreCase)) return item;
        }
        return null;
    }

    static dynamic Shell() => Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;

    /// <summary>L'Explorateur (COM) demande un fil STA ; on ne bloque pas l'interface de Plume.</summary>
    static Task<T> OnShellThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Pour les tests : copie dans un dossier ordinaire par le même chemin que vers un téléphone.</summary>
    internal static Task<string> CopyToFolderAsync(string apk, string folderPath) =>
        OnShellThread<string>(() => CopyTo(Shell().NameSpace(folderPath), apk, folderPath));
}
