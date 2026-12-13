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

    /// <summary>Le texte tapé est ajouté à la fin de cette adresse.</summary>
    public string SearchUrl { get; set; } = "https://search.brave.com/search?q=";

    /// <summary>Vide = page d'accueil intégrée.</summary>
    public string HomeUrl { get; set; } = "";

    public bool AdBlock { get; set; } = true;

    // ───── Vie privée (Plume « Pro Max ») ─────
    /// <summary>Envoie « ne pas vendre ni partager mes données » (Global Privacy Control) et « Ne pas me suivre » aux sites.</summary>
    public bool GlobalPrivacyControl { get; set; } = true;
    /// <summary>Retire des liens les paramètres de pistage (utm_…, fbclid, gclid…).</summary>
    public bool StripTrackingParams { get; set; } = true;
    /// <summary>Vérification des sites par Microsoft SmartScreen (envoie les adresses visitées à Microsoft).</summary>
    public bool SmartScreen { get; set; } = false;
    /// <summary>WebRTC : ne pas révéler l'adresse IP du réseau local aux sites (appels vidéo toujours possibles).</summary>
    public bool WebRtcProtection { get; set; } = true;

    // ───── Barre latérale (comme Opera GX) ─────
    /// <summary>Music Player : service choisi ("" = écran de choix).</summary>
    public string PlayerService { get; set; } = "";
    /// <summary>Music Player : se met en pause quand un onglet joue du son, et reprend ensuite.</summary>
    public bool PlayerAutoPause { get; set; } = true;
    /// <summary>Messageries affichées dans la barre latérale.</summary>
    public List<string> SidebarPanels { get; set; } = new() { "whatsapp", "discord", "telegram" };

    /// <summary>Demande aux sites leur thème sombre (prefers-color-scheme: dark).</summary>
    public bool DarkSites { get; set; } = true;

    /// <summary>Assombrit aussi les sites sans thème sombre. Nécessite un redémarrage.</summary>
    public bool ForceDarkAllSites { get; set; } = false;

    /// <summary>Rouvre les onglets de la dernière session.</summary>
    public bool RestoreSession { get; set; } = true;

    /// <summary>Met en veille les onglets cachés depuis ce nombre de minutes (0 = jamais).</summary>
    public int SuspendTabsAfterMinutes { get; set; } = 5;

    /// <summary>
    /// Décharge les onglets cachés depuis ce nombre de minutes (0 = jamais) : leur page est fermée et
    /// toute leur mémoire rendue ; elle se recharge quand on rouvre l'onglet.
    /// </summary>
    public int UnloadTabsAfterMinutes { get; set; } = 15;

    /// <summary>Thème de l'interface : rubis, amethyste, neon, lagon, ambre, sakura, glacier ou nacre.</summary>
    public string Theme { get; set; } = "rubis";

    /// <summary>Couleur d'accent forcée (ex. "#00E5FF"). Vide = celle du thème.</summary>
    public string AccentColor { get; set; } = "";

    /// <summary>Passe automatiquement les sites en HTTPS, avec un avertissement si c'est impossible.</summary>
    public bool HttpsOnly { get; set; } = true;

    /// <summary>Efface l'historique, les cookies et le cache à la fermeture de Plume.</summary>
    public bool ClearDataOnExit { get; set; } = false;

    /// <summary>
    /// Listes de filtres du bloqueur (format Adblock Plus / uBlock Origin, ou hosts), mises à jour
    /// chaque semaine. Adresses en https seulement.
    /// </summary>
    public List<string> FilterLists { get; set; } = new(AdBlocker.DefaultLists);

    /// <summary>Domaines à bloquer en plus (ex. "exemple-pub.com").</summary>
    public List<string> ExtraBlockedDomains { get; set; } = new();

    /// <summary>Service du panneau Musique : "youtube", "deezer" ou "spotify".</summary>
    public string MusicService { get; set; } = "youtube";

    /// <summary>Panneau Musique : ne charge pas les images (pochettes, miniatures) pour économiser des données.</summary>
    public bool MusicDataSaver { get; set; } = true;

    public double MusicPanelWidth { get; set; } = 380;

    // ───── Plume Music ─────

    /// <summary>"library" = bibliothèque Plume Music (légère) ; "web" = ancien lecteur web (sites complets).</summary>
    public string MusicMode { get; set; } = "library";

    /// <summary>Dernier service ouvert dans la bibliothèque : "youtube", "spotify" ou "deezer".</summary>
    public string MusicLibService { get; set; } = "youtube";

    public double MusicVolume { get; set; } = 0.8;

    /// <summary>Taille de la fenêtre Plume Music (réglable en tirant ses bords).</summary>
    public double MusicWinWidth { get; set; } = 460;
    public double MusicWinHeight { get; set; } = 720;

    /// <summary>Barre des favoris sous la barre d'adresse.</summary>
    public bool ShowFavoritesBar { get; set; } = true;

    /// <summary>
    /// Liste des onglets (à gauche) toujours déployée. Sinon, seules les icônes sont visibles
    /// et la liste se déploie quand la souris passe dessus.
    /// </summary>
    public bool TabsPinned { get; set; } = false;
    /// <summary>Onglets en haut (comme Opera GX) ; sinon à gauche, comme Brave. Pris en compte au redémarrage.</summary>
    public bool TabsOnTop { get; set; } = true;

    /// <summary>Largeur de la liste des onglets déployée (réglable en tirant son bord droit).</summary>
    public double TabsWidth { get; set; } = 250;

    /// <summary>Dossier pour lequel le paquet d'identité a été enregistré (géré par Plume).</summary>
    public string IdentityFolder { get; set; } = "";

    /// <summary>Empreinte du paquet d'identité enregistré (géré par Plume).</summary>
    public string IdentityHash { get; set; } = "";

    /// <summary>L'autorisation administrateur pour l'identité Windows a été refusée : ne plus la demander.</summary>
    public bool IdentityDeclined { get; set; } = false;

    /// <summary>uBlock Origin, téléchargé et installé automatiquement comme extension.</summary>
    public bool UBlockOrigin { get; set; } = true;

    /// <summary>"full" = uBlock Origin complet ; "lite" = uBlock Origin Lite (si Edge refuse le complet).</summary>
    public string UBlockEdition { get; set; } = "full";

    // ───── Téléchargements ─────

    /// <summary>Vide = dossier Téléchargements de Windows.</summary>
    public string DownloadFolder { get; set; } = "";

    /// <summary>Demande où enregistrer chaque fichier.</summary>
    public bool AskWhereToSave { get; set; } = false;

    // ───── GX Control ─────

    public bool RamLimiter { get; set; } = false;
    public int RamLimitMb { get; set; } = 2048;
    /// <summary>Limite matérielle : la limite de mémoire n'est jamais dépassée (onglets cachés déchargés sans attendre, même s'ils jouent du son).</summary>
    public bool RamHardLimit { get; set; } = false;
    /// <summary>Hot Tabs Killer : tri par "cpu" ou "ram".</summary>
    public string HotTabsSort { get; set; } = "cpu";
    /// <summary>GX Cleaner : catégories choisies dans « Configuration avancée ».</summary>
    public List<string> CleanerChoices { get; set; } = new() { "cache" };

    public bool CpuLimiter { get; set; } = false;
    /// <summary>Part maximale du processeur (en %) que le navigateur peut utiliser.</summary>
    public int CpuLimitPercent { get; set; } = 70;

    public bool NetworkLimiter { get; set; } = false;
    public int NetworkLimitKBps { get; set; } = 1000;

    /// <summary>Les onglets cachés utilisent moins de mémoire.</summary>
    public bool LowMemoryBackgroundTabs { get; set; } = true;

    // ───── GX Cleaner ─────

    /// <summary>Vide seulement le cache à la fermeture (garde historique et connexions).</summary>
    public bool CleanCacheOnExit { get; set; } = false;

    /// <summary>Sites sur lesquels le bloqueur est désactivé.</summary>
    public List<string> AdBlockWhitelist { get; set; } = new();

    public static Settings Load()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                // Anciennes versions : la couleur rouge par défaut était écrite ici. Elle ne doit pas
                // masquer la couleur des thèmes.
                if (string.Equals(loaded.AccentColor, "#FA1E4E", StringComparison.OrdinalIgnoreCase))
                    loaded.AccentColor = "";
                return loaded;
            }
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
