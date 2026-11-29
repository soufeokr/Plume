using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Extensions de navigateur (Chrome / Edge), installées depuis %AppData%\Plume\Extensions.
/// Chaque sous-dossier contient une extension décompressée (avec son manifest.json).
/// </summary>
public static class Extensions
{
    public record Info(string Id, string Name, string? PopupPage);

    public static string Folder => Path.Combine(Settings.Folder, "Extensions");

    /// <summary>Dossier de l'extension -> identifiant attribué par WebView2.</summary>
    static string IndexFile => Path.Combine(Settings.Folder, "extensions.json");

    public static List<Info> Loaded { get; } = new();

    static Task? _loading;

    /// <summary>Installe ou retrouve les extensions du dossier. Ne s'exécute qu'une fois par lancement.</summary>
    public static Task LoadAsync(CoreWebView2Profile profile) => _loading ??= LoadCoreAsync(profile);

    static async Task LoadCoreAsync(CoreWebView2Profile profile)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var index = ReadIndex();
            var installed = (await profile.GetBrowserExtensionsAsync()).ToDictionary(e => e.Id);
            var folders = Directory.GetDirectories(Folder)
                .Where(d => File.Exists(Path.Combine(d, "manifest.json")))
                .ToList();

            // Dossier supprimé : on désinstalle l'extension correspondante
            foreach (var (dir, id) in index.ToList())
            {
                if (folders.Contains(dir, StringComparer.OrdinalIgnoreCase)) continue;
                if (installed.TryGetValue(id, out var gone)) await TryAsync(gone.RemoveAsync());
                index.Remove(dir);
            }

            foreach (var dir in folders)
            {
                CoreWebView2BrowserExtension? ext = null;
                if (index.TryGetValue(dir, out var id))
                {
                    if (id == Refused) continue;
                    installed.TryGetValue(id, out ext);
                }
                else if (!AskToInstall(dir))
                {
                    // Refusée : on ne redemande pas (supprimer le dossier puis le remettre pour redemander)
                    index[dir] = Refused;
                    continue;
                }
                if (ext == null)
                {
                    try { ext = await profile.AddBrowserExtensionAsync(dir); }
                    catch (Exception ex) { Debug.WriteLine($"Extension {dir} : {ex.Message}"); continue; }
                    index[dir] = ext.Id;
                }
                Loaded.Add(new Info(ext.Id, ext.Name, ReadPopupPage(dir)));
            }

            WriteIndex(index);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>Valeur de l'index pour une extension que l'utilisateur a refusé d'installer.</summary>
    const string Refused = "-";

    /// <summary>
    /// Une extension peut lire et modifier toutes les pages visitées : un nouveau dossier n'est
    /// installé qu'avec l'accord de l'utilisateur (un programme aurait pu l'y déposer à son insu).
    /// </summary>
    static bool AskToInstall(string dir)
    {
        string name = Path.GetFileName(dir);
        try
        {
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
            var declared = (string?)manifest?["name"];
            if (!string.IsNullOrWhiteSpace(declared) && !declared.StartsWith("__MSG_")) name = declared;
        }
        catch { }
        return System.Windows.MessageBox.Show(
            $"Une nouvelle extension a été ajoutée au dossier des extensions :\n\n« {name} »\n{dir}\n\n" +
            "Une extension peut lire et modifier toutes les pages que tu visites, y compris tes mots de passe. " +
            "Installe-la seulement si c'est toi qui l'as ajoutée et si elle vient d'une source de confiance.\n\n" +
            "Installer cette extension ?",
            "Plume – nouvelle extension", System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes;
    }

    /// <summary>Page affichée quand on clique sur l'icône de l'extension (manifest : action.default_popup).</summary>
    static string? ReadPopupPage(string dir)
    {
        try
        {
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
            var popup = (string?)(manifest?["action"]?["default_popup"] ?? manifest?["browser_action"]?["default_popup"]);
            return string.IsNullOrWhiteSpace(popup) ? null : popup.TrimStart('/');
        }
        catch { return null; }
    }

    static Dictionary<string, string> ReadIndex()
    {
        try
        {
            if (File.Exists(IndexFile))
                return new Dictionary<string, string>(
                    JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(IndexFile)) ?? new(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    static void WriteIndex(Dictionary<string, string> index)
    {
        try { File.WriteAllText(IndexFile, JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    static async Task TryAsync(Task task)
    {
        try { await task; } catch { }
    }
}
