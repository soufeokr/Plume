# Plume, un navigateur léger pour Windows et Android

Plume utilise le moteur web déjà installé sur l'appareil (Edge WebView2 sur Windows, WebView Chrome sur Android). Il n'embarque donc pas de moteur et reste très petit.

## Fonctions

| | Windows | Android |
|---|---|---|
| Onglets | Barre d'onglets en haut, épinglage, couper le son, rouvrir l'onglet fermé | Bouton avec le nombre d'onglets |
| Onglets inactifs | Mis en veille après 5 min | Mis en pause |
| Session | Onglets rouverts au démarrage, chargés seulement quand on les ouvre | Pareil |
| Bloqueur de pubs | Bouclier avec compteur + **uBlock Origin** installé automatiquement | Bloqueur par domaine, désactivable par site |
| Protection anti-pistage | Mode « Strict » d'Edge en plus | – |
| Favoris | Barre latérale à gauche (style Opera GX) | Panneau qui glisse depuis la gauche |
| Mode sombre | Thème sombre des sites, avec option pour tout assombrir | Option « Assombrir tous les sites » |
| Pop-ups | Ouvertes dans un nouvel onglet | Bloquées sauf si tu as cliqué |
| Plein écran vidéo | ✓ | ✓ |
| Téléchargements | Gestionnaire (progression, vitesse, pause, reprise, annulation) | ✓ (dossier Téléchargements) |
| Lecteur de musique | Fenêtre flottante YouTube Music / Deezer, mode Éco | – |
| GX Cleaner / GX Control | Nettoyage, limiteurs de RAM, processeur et réseau | – |
| Style Opera GX | Icônes dessinées, police Bahnschrift, halos rouges, fenêtres flottantes | Couleurs seulement |
| Moteur de recherche | Brave Search par défaut (`settings.json`) | Choix dans le menu ⋮ |

---

## Windows

> **Mise à jour depuis la version précédente :** remplace tout le dossier `Windows`. Si Visual Studio garde l'ancien fichier `MainWindow.Music.cs`, supprime-le (il n'existe plus). Les anciens onglets sauvegardés ne sont pas repris la première fois.
>
> **Non testé :** ce code n'a pas pu être compilé là où il a été écrit. S'il reste une erreur de compilation, copie-la-moi telle quelle, je la corrige.

### Ce qu'il faut installer (gratuit)
- **Visual Studio 2022 Community**, avec la charge de travail « Développement .NET Desktop »
- Le composant **WebView2** est déjà présent sur Windows 10 et 11

### Lancer Plume
1. Ouvre `Windows/Plume.csproj` dans Visual Studio.
2. Appuie sur **F5**. Visual Studio télécharge tout seul le paquet WebView2 au premier lancement.

### Créer l'exécutable
Dans un terminal ouvert dans le dossier `Windows` :
```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```
Le fichier `Plume.exe` se trouve dans `bin/Release/net8.0-windows/win-x64/publish/`. Il a besoin du runtime .NET 8 Desktop, que Windows propose d'installer si besoin. Pour un .exe qui fonctionne partout sans rien installer, remplace `false` par `true` (fichier plus gros, environ 70 Mo).

### Raccourcis clavier
| Touche | Action |
|---|---|
| Ctrl+T | Nouvel onglet |
| Ctrl+W ou clic molette sur un onglet | Fermer l'onglet |
| Ctrl+Tab / Ctrl+Maj+Tab | Onglet suivant / précédent |
| Ctrl+L ou F6 | Barre d'adresse |
| Ctrl+D | Ajouter ou retirer des favoris |
| F5 ou Ctrl+R | Actualiser |
| Alt+← / Alt+→ | Page précédente / suivante |
| Clic molette sur un favori | L'ouvrir dans un nouvel onglet |
| Clic droit sur un favori | Déplacer ou supprimer |
| Clic droit sur la lune | Assombrir tous les sites |
| Ctrl+Maj+T | Rouvrir le dernier onglet fermé |
| Ctrl+1 … Ctrl+9 | Aller à l'onglet n° 1 … 9 (Ctrl+9 = le dernier) |
| Ctrl+J | Téléchargements |
| Ctrl+Maj+M | Musique |
| Ctrl+Maj+Suppr | GX Cleaner |
| Ctrl+Maj+G | GX Control |
| Clic droit sur un onglet | Épingler, couper le son, dupliquer, décharger, fermer les autres… |

### Les fenêtres flottantes
Musique, Téléchargements, GX Cleaner et GX Control s'ouvrent depuis la barre latérale **au-dessus de la page**, sans la pousser. Elles se rangent d'elles-mêmes quand tu cliques ailleurs. L'épingle 📌 de leur en-tête les garde ouvertes, et tu peux les déplacer par leur titre.

### Musique
- La musique **continue quand la fenêtre est rangée**. Un point rouge apparaît sur l'icône tant que le son joue.
- **Éco** (activé par défaut) : les pochettes et miniatures ne sont pas chargées. Il ne reste que le son.
- **⏻** ferme complètement le lecteur pour libérer la mémoire. Le lecteur n'est créé qu'à la première ouverture.
- Tu restes connecté à ton compte d'une session à l'autre.

**Pour consommer le moins de données possible :**
- **YouTube Music** : choisis « **Titre** » plutôt que « Vidéo » en haut du lecteur.
- **Deezer** : dans Paramètres → Audio, choisis la qualité la plus basse.
- À titre indicatif, une heure de musique en qualité standard consomme environ **60 Mo**.

### Téléchargements
Une petite fenêtre s'affiche quand un téléchargement démarre. Elle montre la progression, la vitesse et le temps restant, avec pause, reprise, annulation, ouverture du fichier et du dossier. Si un fichier existe déjà, Plume ajoute (1), (2)… à son nom. Dans `settings.json` : `DownloadFolder` (vide = dossier Téléchargements de Windows) et `AskWhereToSave` (`true` pour choisir l'emplacement à chaque fois).

### GX Cleaner
Supprime le cache, l'historique, les cookies, les données de sites et les formulaires enregistrés, au choix. Il peut aussi **décharger les onglets cachés** pour libérer de la mémoire. L'option « Nettoyer le cache à la fermeture » est dans la même fenêtre.

### GX Control
- **Limiteur de RAM** : au-delà de la limite, Plume décharge l'onglet caché le moins récemment utilisé (jamais un onglet qui joue du son ni un onglet épinglé).
- **Limiteur de processeur** : plafonne le processeur du navigateur via un « job » Windows. Si Windows refuse pour certains processus, la fenêtre l'indique.
- **Limiteur de réseau** : limite le débit des pages. Les gros téléchargements de fichiers peuvent y échapper.
- **Onglets en arrière-plan** : mode économe et mise en veille après N minutes.
- **Onglets les plus gourmands** : mémoire de chaque onglet, avec boutons pour le décharger ou le fermer. Deux onglets d'un même site peuvent partager un processus, donc afficher la même valeur.
- Les mesures ne tournent que lorsque la fenêtre est ouverte, ou toutes les 5 secondes si un limiteur est actif.

### uBlock Origin
Au premier lancement, Plume télécharge **uBlock Origin** (la version complète, depuis GitHub) et l'installe dans son profil. Il faut une connexion. Il est ensuite vérifié une fois par semaine. Son statut est visible dans le menu du bouclier, où tu peux aussi le désactiver.

**À savoir :** uBlock Origin complet est une extension de l'ancienne génération (Manifest V2), que Microsoft retire d'Edge. Plume demande à Edge de la tolérer, mais selon la version de WebView2 installée sur ton PC, elle peut être refusée. Dans ce cas le menu du bouclier affiche l'erreur. Mets alors `"UBlockEdition": "lite"` dans `settings.json` pour utiliser uBlock Origin Lite, qui fonctionne toujours mais bloque moins finement.

### Réglages avancés
L'engrenage en bas de la barre latérale ouvre `%AppData%\Plume\settings.json` :
- `SearchUrl` : moteur de recherche (ex. `https://duckduckgo.com/?q=`)
- `HomeUrl` : page d'accueil (vide = page intégrée avec horloge)
- `AccentColor` : couleur d'accent (ex. `#00E5FF` pour du cyan)
- `SuspendTabsAfterMinutes` : délai de mise en veille des onglets (0 = jamais)
- `ExtraBlockedDomains` : domaines à bloquer en plus
- `RestoreSession` : rouvrir les onglets au démarrage
- `MusicService` : `youtube` ou `deezer`
- `MusicDataSaver` : mode Éco du lecteur (`true` ou `false`)
- `UBlockExtension` : installer uBlock Origin (`true` ou `false`)
- `UBlockEdition` : `full` (par défaut) ou `lite`
- `RamLimiter` / `RamLimitMb`, `CpuLimiter` / `CpuLimitPercent`, `NetworkLimiter` / `NetworkLimitKBps` : réglages de GX Control
- `LowMemoryBackgroundTabs` : mode économe des onglets cachés
- `CleanCacheOnExit` : vider le cache à la fermeture

Redémarre Plume après une modification.

---

## Android

### Ce qu'il faut installer (gratuit)
- **Android Studio**

### Lancer Plume
1. Dans Android Studio : **File → Open**, puis choisis le dossier `Android`.
2. Attends la fin de la synchronisation Gradle (quelques minutes la première fois).
3. Branche ton téléphone en mode développeur, ou lance un émulateur, puis clique sur ▶.

### Créer l'APK
**Build → Generate App Bundles or APKs → Generate APKs**. Pour la version optimisée et la plus légère, passe la variante en `release` dans **Build → Select Build Variant**. Elle est signée avec la clé de debug, ce qui suffit pour l'installer sur ton propre téléphone.

### Utilisation
- **☰** : favoris, bloqueur et mode sombre
- **Bouclier** : nombre de pubs bloquées. Appuie dessus pour désactiver le bloqueur sur le site.
- **Carré avec un chiffre** : liste des onglets. Un appui long ouvre un nouvel onglet.
- **⋮** : nouvel onglet, page suivante, partager, moteur de recherche
- **Appui long sur un favori** : déplacer ou supprimer
- Plume peut être choisi comme navigateur par défaut dans les réglages Android.

---

## Le bloqueur de pubs

Il bloque les requêtes vers les domaines des régies publicitaires et des traqueurs. Il utilise :
1. une liste de base intégrée (`blocklist-base.txt`),
2. la liste de Peter Lowe (environ 3 500 domaines), téléchargée automatiquement chaque semaine,
3. sur Windows, ta liste perso dans `%AppData%\Plume\blocklist-perso.txt` (un domaine par ligne).

**Limite :** ce blocage par domaine est très léger, mais moins complet que celui de Brave. Les pubs servies par le site lui-même, comme celles de **YouTube**, passent encore. Les bloquer demanderait un filtrage plus avancé, plus lourd à faire tourner.

## Structure

```
Windows/
  MainWindow.xaml(.cs)   interface, onglets, favoris, raccourcis
  MainWindow.Flyouts.cs  ouverture des fenêtres flottantes
  FlyoutWindow.cs        la fenêtre flottante elle-même
  MusicPanel.cs          lecteur de musique
  DownloadManager.cs     téléchargements (+ DownloadsPanel.cs)
  CleanerPanel.cs        GX Cleaner
  GxEngine.cs            mesures et limiteurs de GX Control (+ ControlPanel.cs)
  ExtensionManager.cs    installation d'uBlock Origin Lite
  Icons.xaml             icônes vectorielles
  Native.cs              appels Windows (dossier Téléchargements, plafond de processeur)
  BrowserTab.cs          un onglet : vue web, bloqueur, icône, mise en veille
  AdBlocker.cs           listes de blocage
  Settings.cs            réglages (settings.json)
  Favorites.cs           favoris et session
  App.xaml               couleurs, polices et styles (palette Opera GX)
  start/start.html       page de nouvel onglet
Android/app/src/main/
  java/.../MainActivity.kt   interface, onglets, favoris
  java/.../AdBlocker.kt      listes de blocage
  java/.../Storage.kt        réglages, favoris, session
  res/                       mise en page, couleurs, icônes
  assets/                    page de nouvel onglet et liste de base
```
