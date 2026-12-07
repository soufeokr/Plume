using System.IO;
using System.Text.Json;

namespace Plume;

/// <summary>Réglages, enregistrés dans %AppData%\Plume\settings.json (modifiable à la main).</summary>
public class Settings
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Plume");

    static string FilePath => Path.Combine(Folder, "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // ───── Navigation ─────

    /// <summary>Le texte tapé est ajouté à la fin de cette adresse.</summary>
    public string SearchUrl { get; set; } = "https://search.brave.com/search?q=";

    /// <summary>Vide = page d'accueil intégrée.</summary>
    public string HomeUrl { get; set; } = "";

    /// <summary>Rouvre les onglets de la dernière session.</summary>
    public bool RestoreSession { get; set; } = true;

    public string AccentColor { get; set; } = "#FA1E4E";

    // ───── Bloqueur de pubs ─────

    /// <summary>Bloqueur intégré (par domaine).</summary>
    public bool AdBlock { get; set; } = true;

    /// <summary>uBlock Origin, installé automatiquement comme extension.</summary>
    public bool UBlockExtension { get; set; } = true;

    /// <summary>"full" = uBlock Origin complet ; "lite" = uBlock Origin Lite (si le complet est refusé par Edge).</summary>
    public string UBlockEdition { get; set; } = "full";

    /// <summary>Liste de blocage au format hosts, mise à jour automatiquement chaque semaine.</summary>
    public string BlocklistUrl { get; set; } =
        "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext";

    /// <summary>Domaines à bloquer en plus (ex. "exemple-pub.com").</summary>
    public List<string> ExtraBlockedDomains { get; set; } = new();

    /// <summary>Sites sur lesquels le bloqueur est désactivé.</summary>
    public List<string> AdBlockWhitelist { get; set; } = new();

    // ───── Mode sombre ─────

    /// <summary>Demande aux sites leur thème sombre (prefers-color-scheme: dark).</summary>
    public bool DarkSites { get; set; } = true;

    /// <summary>Assombrit aussi les sites sans thème sombre. Nécessite un redémarrage.</summary>
    public bool ForceDarkAllSites { get; set; } = false;

    // ───── Musique ─────

    /// <summary>Service du panneau Musique : "youtube" ou "deezer".</summary>
    public string MusicService { get; set; } = "youtube";

    /// <summary>Panneau Musique : ne charge pas les images (pochettes, miniatures) pour économiser des données.</summary>
    public bool MusicDataSaver { get; set; } = true;

    // ───── Téléchargements ─────

    /// <summary>Vide = dossier Téléchargements de Windows.</summary>
    public string DownloadFolder { get; set; } = "";

    /// <summary>Demande où enregistrer chaque fichier.</summary>
    public bool AskWhereToSave { get; set; } = false;

    // ───── GX Control ─────

    public bool RamLimiter { get; set; } = false;
    public int RamLimitMb { get; set; } = 2048;

    public bool CpuLimiter { get; set; } = false;
    /// <summary>Part maximale du processeur (en %) que le navigateur peut utiliser.</summary>
    public int CpuLimitPercent { get; set; } = 70;

    public bool NetworkLimiter { get; set; } = false;
    public int NetworkLimitKBps { get; set; } = 1000;

    /// <summary>Les onglets cachés utilisent moins de mémoire.</summary>
    public bool LowMemoryBackgroundTabs { get; set; } = true;

    /// <summary>Met en veille les onglets cachés depuis ce nombre de minutes (0 = jamais).</summary>
    public int SuspendTabsAfterMinutes { get; set; } = 5;

    // ───── GX Cleaner ─────

    public bool CleanCacheOnExit { get; set; } = false;

    public static Settings Load()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* fichier abîmé : réglages par défaut */ }

        var s = new Settings();
        s.Save();
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }
}
