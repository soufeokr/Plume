using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Extensions de navigateur (Chrome / Edge / Opera), installées depuis %AppData%\Plume\Extensions.
/// Chaque sous-dossier contient une extension décompressée (avec son manifest.json). Les extensions
/// ajoutées depuis Opera addons, le Chrome Web Store ou Edge Add-ons y sont déposées par ExtensionStore.
/// </summary>
public static class Extensions
{
    public sealed class Info
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string? PopupPage { get; init; }
        public string? OptionsPage { get; init; }
        public string Dir { get; init; } = "";
        public string Version { get; init; } = "";
        public string Description { get; init; } = "";
        public string? IconPath { get; init; }
        public bool IsEnabled { get; set; } = true;
        /// <summary>uBlock Origin installé par Plume.</summary>
        public bool IsBuiltIn { get; init; }
    }

    public static string Folder => Path.Combine(Settings.Folder, "Extensions");

    /// <summary>Dossier de l'extension -> identifiant attribué par WebView2.</summary>
    static string IndexFile => Path.Combine(Settings.Folder, "extensions.json");

    public static List<Info> Loaded { get; } = new();

    /// <summary>La liste a changé (installation, suppression, activation).</summary>
    public static event Action? Changed;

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
                // uBlock Origin, installé par Plume lui-même : pas de confirmation
                else if (!UBlock.IsOwnFolder(dir) && !AskToInstall(dir))
                {
                    // Refusée : on ne redemande pas (supprimer le dossier puis le remettre pour redemander)
                    index[dir] = Refused;
                    continue;
                }
                if (ext == null)
                {
                    try { ext = await profile.AddBrowserExtensionAsync(dir); }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Extension {dir} : {ex.Message}");
                        if (UBlock.IsOwnFolder(dir)) UBlock.Status = "refusé par Edge : " + ex.Message;
                        continue;
                    }
                    index[dir] = ext.Id;
                }
                // uBlock Origin mis à jour par Plume : on réinstalle la nouvelle version
                if (UBlock.IsOwnFolder(dir) && UBlockUpdated(dir, ext))
                {
                    await TryAsync(ext.RemoveAsync());
                    try { ext = await profile.AddBrowserExtensionAsync(dir); }
                    catch (Exception ex) { UBlock.Status = "refusé par Edge : " + ex.Message; index.Remove(dir); continue; }
                    index[dir] = ext.Id;
                }
                Loaded.Add(Describe(dir, ext));
            }

            WriteIndex(index);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        Changed?.Invoke();
    }

    /// <summary>Informations affichées pour une extension (nom traduit, version, description, icône…).</summary>
    static Info Describe(string dir, CoreWebView2BrowserExtension ext)
    {
        JsonNode? manifest = null;
        try { manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))); } catch { }

        string name = Localize(dir, manifest, (string?)manifest?["name"]) ;
        if (string.IsNullOrWhiteSpace(name)) name = ext.Name;
        string? icon = null;
        try
        {
            var icons = manifest?["icons"] as JsonObject;
            var best = icons?
                .Select(kv => (Size: int.TryParse(kv.Key, out var n) ? n : 0, Path: (string?)kv.Value))
                .Where(i => i.Path != null)
                .OrderBy(i => Math.Abs(i.Size - 48)).FirstOrDefault();
            if (best?.Path is { } relative)
            {
                var full = Path.GetFullPath(Path.Combine(dir, relative.TrimStart('/')));
                if (full.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase) && File.Exists(full)) icon = full;
            }
        }
        catch { }

        string? options = null;
        try
        {
            options = (string?)(manifest?["options_ui"]?["page"] ?? manifest?["options_page"]);
            options = string.IsNullOrWhiteSpace(options) ? null : options.TrimStart('/');
        }
        catch { }

        bool enabled = true;
        try { enabled = ext.IsEnabled; } catch { }

        return new Info
        {
            Id = ext.Id,
            Name = name,
            PopupPage = ReadPopupPage(manifest),
            OptionsPage = options,
            Dir = dir,
            Version = (string?)manifest?["version"] ?? "",
            Description = Localize(dir, manifest, (string?)manifest?["description"]),
            IconPath = icon,
            IsEnabled = enabled,
            IsBuiltIn = UBlock.IsOwnFolder(dir),
        };
    }

    /// <summary>Remplace « __MSG_nom__ » par le texte traduit (_locales/fr, puis la langue par défaut).</summary>
    public static string Localize(string dir, JsonNode? manifest, string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.StartsWith("__MSG_") || !text.EndsWith("__")) return text ?? "";
        var key = text[6..^2];
        var locales = new List<string> { "fr", "fr_FR" };
        if ((string?)manifest?["default_locale"] is { } def) locales.Add(def);
        locales.Add("en");
        foreach (var locale in locales)
        {
            try
            {
                var file = Path.Combine(dir, "_locales", locale, "messages.json");
                if (!File.Exists(file)) continue;
                var messages = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
                var entry = messages?.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
                if ((string?)entry?["message"] is { Length: > 0 } message) return message;
            }
            catch { }
        }
        return key;
    }

    /// <summary>Installe (ou met à jour) l'extension d'un dossier déjà approuvé par l'utilisateur.</summary>
    public static async Task<Info> InstallAsync(CoreWebView2Profile profile, string dir)
    {
        await (_loading ?? Task.CompletedTask);
        var index = ReadIndex();
        if (index.TryGetValue(dir, out var oldId) && oldId != Refused)
        {
            var old = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == oldId);
            if (old != null) await TryAsync(old.RemoveAsync());
            Loaded.RemoveAll(i => i.Id == oldId);
        }
        var ext = await profile.AddBrowserExtensionAsync(dir);
        index[dir] = ext.Id;
        WriteIndex(index);
        var info = Describe(dir, ext);
        Loaded.RemoveAll(i => i.Id == ext.Id);
        Loaded.Add(info);
        Changed?.Invoke();
        return info;
    }

    public static async Task SetEnabledAsync(CoreWebView2Profile profile, Info info, bool enabled)
    {
        var ext = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == info.Id);
        if (ext == null) return;
        await ext.EnableAsync(enabled);
        info.IsEnabled = enabled;
        Changed?.Invoke();
    }

    /// <summary>Désinstalle l'extension et supprime son dossier (uBlock Origin : désactivé dans les réglages).</summary>
    public static async Task RemoveAsync(CoreWebView2Profile profile, Info info)
    {
        var ext = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == info.Id);
        if (ext != null) await TryAsync(ext.RemoveAsync());
        if (info.IsBuiltIn)
        {
            App.Settings.UBlockOrigin = false;
            App.Settings.Save();
        }
        var index = ReadIndex();
        index.Remove(info.Dir);
        WriteIndex(index);
        try
        {
            if (Path.GetFullPath(info.Dir).StartsWith(Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase) && Directory.Exists(info.Dir))
                Directory.Delete(info.Dir, true);
        }
        catch { /* encore utilisé : sera retiré au prochain démarrage */ }
        Loaded.Remove(info);
        Changed?.Invoke();
    }

    /// <summary>La version de uBlock Origin dans le dossier n'est plus celle installée dans le profil.</summary>
    static bool UBlockUpdated(string dir, CoreWebView2BrowserExtension ext)
    {
        try
        {
            var stamp = Path.Combine(dir, ".plume-version");
            var installed = Path.Combine(Settings.Folder, "ublock-installed.txt");
            var current = File.Exists(stamp) ? File.ReadAllText(stamp).Trim() + "|" + ext.Id : "";
            var previous = File.Exists(installed) ? File.ReadAllText(installed).Trim() : "";
            if (current == "" || current == previous) return false;
            // Première installation par Plume : rien à remplacer, on note la version
            File.WriteAllText(installed, File.ReadAllText(stamp).Trim() + "|" + ext.Id);
            return previous != "";
        }
        catch { return false; }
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
            var declared = Localize(dir, manifest, (string?)manifest?["name"]);
            if (!string.IsNullOrWhiteSpace(declared)) name = declared;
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
    static string? ReadPopupPage(JsonNode? manifest)
    {
        try
        {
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
