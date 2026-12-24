using System.IO;
using System.Text.Json;

namespace Plume;

/// <summary>Réglages, enregistrés dans %AppData%\Plume\settings.json (modifiable à la main).</summary>
public class Settings
{
    /// <summary>Dossier du profil : %AppData%\Plume, ou PLUME_PROFILE s'il est défini (banc de test : profil isolé).</summary>
    public static readonly string Folder =
        Environment.GetEnvironmentVariable("PLUME_PROFILE") is { Length: > 0 } profile ? Path.GetFullPath(profile)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Plume");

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

    // ───── Opera GX : personnalisation (Easy Setup) ─────
    /// <summary>Sons de l'interface (clic, survol, onglets, interrupteurs), comme les « Browser sounds » d'Opera GX.</summary>
    public bool BrowserSounds { get; set; } = true;
    /// <summary>Son à chaque touche du clavier (« Keyboard sounds »).</summary>
    public bool KeyboardSounds { get; set; } = false;
    /// <summary>Volume des sons de l'interface et du clavier (0 à 1).</summary>
    public double SoundVolume { get; set; } = 0.45;
    /// <summary>Musique d'ambiance adaptative (« Background Music »).</summary>
    public bool BackgroundMusic { get; set; } = false;
    public double BackgroundMusicVolume { get; set; } = 0.35;
    /// <summary>GX Mods activés (identifiants), dans l'ordre : le dernier l'emporte.</summary>
    public List<string> EnabledMods { get; set; } = new();
    /// <summary>Shader (filtre visuel sur toutes les pages) : "" = aucun.</summary>
    public string Shader { get; set; } = "";
    /// <summary>Couleur secondaire (fonds de l'interface), ex. "#2A1240". Vide = celle du thème.</summary>
    public string SecondaryColor { get; set; } = "";
    /// <summary>Dernier thème sombre choisi (pour revenir du mode clair).</summary>
    public string LastDarkTheme { get; set; } = "lambda";
    /// <summary>Fond de la page de démarrage : vagues (fond GX), aurore, synthwave, nebuleuse, particules, uni, custom ou mod.</summary>
    public string Wallpaper { get; set; } = "vagues";
    /// <summary>Fond d'écran affiché sur la page de démarrage (interrupteur de Configuration facile).</summary>
    public bool ShowWallpaper { get; set; } = true;
    /// <summary>Mode : "dark", "light" ou "auto" (comme Windows).</summary>
    public string ThemeMode { get; set; } = "dark";
    /// <summary>Apparence de la page de démarrage : "default" ou "custom" (réglages ci-dessous).</summary>
    public string StartUi { get; set; } = "default";
    /// <summary>Opacité des tuiles et de la recherche (0 à 1).</summary>
    public double StartOpacity { get; set; } = 1.0;
    /// <summary>Flou derrière la recherche et les tuiles (pixels).</summary>
    public double StartBlur { get; set; } = 12;
    /// <summary>Arrière-plan des éléments (fond derrière les tuiles, 0 à 1).</summary>
    public double StartElementBg { get; set; } = 0.25;
    /// <summary>Fichier du fond personnalisé (dans %AppData%\Plume\start\wall).</summary>
    public string WallpaperFile { get; set; } = "";
    /// <summary>Animations des fonds d'écran animés.</summary>
    public bool LiveWallpaper { get; set; } = true;
    /// <summary>Raccourcis de la page de démarrage (Speed Dial).</summary>
    public List<SpeedDialTile> SpeedDial { get; set; } = SpeedDialTile.Defaults();
    /// <summary>Balayer de côté sur le pavé tactile : page précédente ou suivante.</summary>
    public bool SwipeNavigation { get; set; } = true;

    /// <summary>Panic Button : F12 cache tout et affiche un site sage ; F12 à nouveau pour revenir.</summary>
    public bool PanicButton { get; set; } = true;
    public string PanicUrl { get; set; } = "https://fr.wikipedia.org/wiki/Wikip%C3%A9dia:Accueil_principal";
    // ───── Onglets façon Opera GX ─────
    /// <summary>Espaces de travail (Workspaces) : chacun a ses propres onglets.</summary>
    public List<WorkspaceInfo> Workspaces { get; set; } = WorkspaceInfo.Defaults();
    public int ActiveWorkspace { get; set; }
    /// <summary>Tab Islands : les onglets ouverts depuis une page sont regroupés avec elle.</summary>
    public bool TabIslands { get; set; } = true;

    // ── Sous-fenêtres, page de démarrage, sons : options reprises d'Opera GX ──
    /// <summary>Un panneau épinglé repousse la page au lieu de la recouvrir.</summary>
    public bool PinnedPanelsPushPage { get; set; } = true;
    /// <summary>Barre latérale visible (masquée : seuls les onglets du haut restent).</summary>
    public bool ShowSidebar { get; set; } = true;
    /// <summary>Taille des tuiles de la page de démarrage : "normal" ou "large".</summary>
    public string TileSize { get; set; } = "normal";
    /// <summary>Nombre maximal de colonnes de tuiles (0 = selon la largeur).</summary>
    public int DialColumns { get; set; } = 0;
    public bool ShowSuggestions { get; set; } = true;
    public bool ShowStartSearch { get; set; } = true;
    /// <summary>Effet des tuiles au survol : "lift", "glow", "zoom", "none".</summary>
    public string TileAnimation { get; set; } = "lift";
    /// <summary>Touche du Panic Button : F12, F9, F10, Pause, Scroll.</summary>
    public string PanicKey { get; set; } = "F12";
    /// <summary>Volume de chaque famille de sons (1 = normal, jusqu'à 2 comme dans GX).</summary>
    public Dictionary<string, double> SoundCategoryVolumes { get; set; } = new();
    /// <summary>Zoom des pages par défaut, en pourcentage.</summary>
    public int DefaultZoom { get; set; } = 100;
    /// <summary>Ctrl+Tab : liste des onglets (comme GX) ou passage direct à l'onglet suivant.</summary>
    public bool TabCycler { get; set; } = true;

    // ── Configuration facile d'Opera GX ──
    /// <summary>Vignette (bords assombris) de la page de démarrage, 0 à 1.</summary>
    public double StartVignette { get; set; } = 0;
    /// <summary>Mode concentration : la page de démarrage ne montre que la recherche.</summary>
    public bool FocusMode { get; set; } = false;
    /// <summary>Cadre de la fenêtre : "outer" (autour de Plume), "inner" (autour de la page), "none".</summary>
    public string WindowFrame { get; set; } = "outer";
    /// <summary>Icônes des messageries d'une seule couleur, à la façon d'Opera GX (sinon les logos d'origine).</summary>
    public bool GxMessengerIcons { get; set; } = true;
    /// <summary>Icônes de la barre latérale à la couleur d'accent (sinon blanches).</summary>
    public bool IconsAccent { get; set; } = true;
    /// <summary>Shaders activés (icône Shaders dans la barre latérale).</summary>
    public bool ShadersEnabled { get; set; } = true;
    /// <summary>Web modding : les styles de page des GX Mods s'appliquent aux sites.</summary>
    public bool WebModding { get; set; } = true;
    /// <summary>Position des tuiles de la page de démarrage : "auto", "top", "center".</summary>
    public string QuickAccessPosition { get; set; } = "auto";
    /// <summary>Noms sous les tuiles d'accès rapide.</summary>
    public bool ShowTileNames { get; set; } = true;
    /// <summary>Accélération graphique (GPU) du moteur, au prochain démarrage.</summary>
    public bool HardwareAcceleration { get; set; } = true;
    /// <summary>Politique WebRTC de Chromium ("" = selon WebRtcProtection).</summary>
    public string WebRtcPolicy { get; set; } = "";
    /// <summary>Extensions Chrome installées mais coupées (identifiants).</summary>
    public List<string> DisabledExtensions { get; set; } = new();
    /// <summary>Extensions épinglées dans la barre d'outils (fenêtre Extensions, épingle).</summary>
    public List<string> PinnedExtensions { get; set; } = new();
    /// <summary>Extensions déjà lancées une fois (runtime.onInstalled « install » seulement la première fois).</summary>
    public List<string> ExtensionsStarted { get; set; } = new();
    /// <summary>Tab Traces : les derniers onglets consultés sont marqués d'un point.</summary>
    public bool TabTraces { get; set; } = true;
    /// <summary>Historique de navigation de Plume (panneau Historique, Ctrl+H).</summary>
    public bool KeepHistory { get; set; } = true;
    /// <summary>Fake My History : remplace l'historique par un faux historique sage après 14 jours sans utiliser Plume.</summary>
    public bool FakeHistoryAuto { get; set; } = false;
    /// <summary>Dernière utilisation de Plume (pour Fake My History).</summary>
    public DateTime LastUsed { get; set; } = DateTime.Now;
    /// <summary>Écran de démarrage animé (logo aux couleurs du thème).</summary>
    public bool SplashScreen { get; set; } = true;

    /// <summary>Économiseur de batterie : "auto" (sur batterie), "on" (toujours) ou "off".</summary>
    public string BatterySaverMode { get; set; } = "auto";
    /// <summary>Video Popout : bouton « Détacher la vidéo » sur les vidéos (fenêtre flottante toujours au-dessus).</summary>
    public bool VideoPopout { get; set; } = true;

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
    public string Theme { get; set; } = "lambda";

    /// <summary>Passage unique à l'apparence exacte d'Opera GX (thème « GX Classic », la couleur d'accent est gardée).</summary>
    public int GxLookVersion { get; set; }

    /// <summary>Espaces de travail en haut de la barre latérale (Opera GX les masque par défaut).</summary>
    public bool ShowWorkspaces { get; set; }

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

    /// <summary>Le paquet d'identité de l'ancienne version (WebView2) a été retiré.</summary>
    public bool IdentityRemoved { get; set; } = false;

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
        if (App.SkipSettingsSave) return; // réinitialisation en cours : le fichier neuf ne doit pas être réécrit
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }
}

/// <summary>Un raccourci de la page de démarrage.</summary>
public class SpeedDialTile
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";

    public static List<SpeedDialTile> Defaults() => new()
    {
        new() { Title = "Twitch", Url = "https://www.twitch.tv/" },
        new() { Title = "Discord", Url = "https://discord.com/app" },
        new() { Title = "Reddit", Url = "https://www.reddit.com/" },
        new() { Title = "YouTube", Url = "https://www.youtube.com/" },
        new() { Title = "Wikipédia", Url = "https://fr.wikipedia.org/" },
    };
}

/// <summary>Un espace de travail (Workspaces d'Opera GX).</summary>
public class WorkspaceInfo
{
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "🏠";

    public static List<WorkspaceInfo> Defaults() => new()
    {
        new() { Name = "Principal", Icon = "🏠" },
        new() { Name = "Loisirs", Icon = "🎮" },
    };
}
