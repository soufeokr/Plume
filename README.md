<p align="center"><img src="logo/plume-logo.svg" width="128" alt="Logo de Plume"></p>

# Plume, un navigateur léger pour Windows et Android

Plume utilise le moteur web déjà installé sur l'appareil (Edge WebView2 sur Windows, WebView Chrome sur Android). Il n'embarque donc pas de moteur et reste très petit.

## Fonctions

| | Windows | Android |
|---|---|---|
| Onglets | Barre d'onglets en haut | Bouton avec le nombre d'onglets |
| Onglets inactifs | Mis en veille après 5 min | Mis en pause |
| Session | Onglets rouverts au démarrage, chargés seulement quand on les ouvre | Pareil |
| Bloqueur de pubs | Bouclier avec compteur, désactivable par site | Pareil |
| Protection anti-pistage | Mode « Strict » d'Edge en plus | – |
| Favoris | Barre latérale à gauche (style Opera GX) | Panneau qui glisse depuis la gauche |
| Mode sombre | Thème sombre des sites, avec option pour tout assombrir | Option « Assombrir tous les sites » |
| Pop-ups | Ouvertes dans un nouvel onglet | Bloquées sauf si tu as cliqué |
| Plein écran vidéo | ✓ | ✓ |
| Téléchargements | ✓ | ✓ (dossier Téléchargements) |
| Lecteur de musique | Panneau YouTube Music / Deezer / Spotify, mode Éco | – |
| Moteur de recherche | Brave Search par défaut (`settings.json`) | Choix dans le menu ⋮ |

---

## Windows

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
| Ctrl+Maj+T | Rouvrir le dernier onglet fermé |
| Ctrl+F | Rechercher dans la page |
| Ctrl+ + / Ctrl+ − / Ctrl+0 | Zoomer / dézoomer / revenir à 100 % |
| Ctrl+Tab / Ctrl+Maj+Tab | Onglet suivant / précédent |
| Ctrl+L ou F6 | Barre d'adresse |
| Ctrl+D | Ajouter ou retirer des favoris |
| F5 ou Ctrl+R | Actualiser |
| Alt+← / Alt+→ | Page précédente / suivante |
| Clic molette sur un favori | L'ouvrir dans un nouvel onglet |
| Clic droit sur un favori | Déplacer ou supprimer |
| Clic droit sur la lune | Assombrir tous les sites |
| Ctrl+Maj+M | Ouvrir ou masquer le panneau Musique |

### Panneau Musique
L'icône **♪** de la barre latérale (ou **Ctrl+Maj+M**) ouvre un panneau avec YouTube Music, Deezer ou Spotify, comme le lecteur d'Opera.
- La musique **continue quand tu masques le panneau**. L'icône ♪ devient rouge tant que le son joue.
- **Éco** (activé par défaut) : les pochettes et miniatures ne sont pas chargées. Il ne reste que le son.
- **⏻** ferme complètement le lecteur pour libérer la mémoire. Le lecteur n'est créé qu'à la première ouverture.
- Le panneau se redimensionne en faisant glisser son bord droit.
- Tu restes connecté à ton compte d'une session à l'autre.

**Pour consommer le moins de données possible :**
- **YouTube Music** : choisis « **Titre** » plutôt que « Vidéo » en haut du lecteur. Une vidéo consomme beaucoup plus que le son seul.
- **Deezer** : dans Paramètres → Audio, choisis la qualité la plus basse.
- **Spotify** : le lecteur web propose peu de réglages de qualité. Avec un compte gratuit, ses pubs audio ne sont pas bloquées.
- À titre indicatif, une heure de musique en qualité standard consomme environ **60 Mo**. Le mode Éco évite en plus les images.

### Réglages avancés
L'engrenage en bas de la barre latérale ouvre `%AppData%\Plume\settings.json` :
- `SearchUrl` : moteur de recherche (ex. `https://duckduckgo.com/?q=`)
- `HomeUrl` : page d'accueil (vide = page intégrée avec horloge)
- `AccentColor` : couleur d'accent (ex. `#00E5FF` pour du cyan)
- `SuspendTabsAfterMinutes` : délai de mise en veille des onglets (0 = jamais)
- `ExtraBlockedDomains` : domaines à bloquer en plus
- `RestoreSession` : rouvrir les onglets au démarrage
- `MusicService` : `youtube`, `deezer` ou `spotify`
- `MusicDataSaver` : mode Éco du lecteur (`true` ou `false`)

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

## Publier une version

GitHub compile Plume tout seul (`.github/workflows/build.yml`) :
- **à chaque push sur `main`** : le zip Windows et l'APK Android sont téléchargeables dans l'onglet **Actions**, en bas de la page du build (« Artifacts ») ;
- **à chaque tag de version** : ils sont en plus publiés sur la page **Releases** du dépôt.

Pour publier la version 1.0.0 :
```
git tag v1.0.0
git push origin v1.0.0
```

Ce que l'on obtient :
- `Plume-1.0.0-windows-x64.zip` : à décompresser, puis lancer `Plume.exe`. Rien d'autre à installer.
- `Plume-1.0.0-android.apk` : à ouvrir sur le téléphone (autoriser l'installation depuis cette source).

**Signature Android.** Les versions publiées sont signées avec la clé de release, rangée hors du dépôt. GitHub la lit dans deux secrets du dépôt (**Settings → Secrets and variables → Actions**) : `ANDROID_KEYSTORE_BASE64` et `ANDROID_KEYSTORE_PASSWORD`. Sans eux, la publication d'un tag échoue volontairement : une version signée avec une clé jetable ne pourrait jamais être mise à jour.

**Windows.** `Plume.exe` n'est pas signé : Windows affiche « Windows a protégé votre ordinateur » (cliquer sur « Informations complémentaires » puis « Exécuter quand même »), et le Contrôle intelligent des applications le bloque s'il est activé.

## Le bloqueur de pubs

Il bloque les requêtes vers les domaines des régies publicitaires et des traqueurs. Il utilise :
1. une liste de base intégrée (`blocklist-base.txt`),
2. la liste de Peter Lowe (environ 3 500 domaines), téléchargée automatiquement chaque semaine,
3. sur Windows, ta liste perso dans `%AppData%\Plume\blocklist-perso.txt` (un domaine par ligne).

**Limite :** ce blocage par domaine est très léger, mais moins complet que celui de Brave. Les pubs servies par le site lui-même passent encore.

### Pubs YouTube (Windows)
YouTube sert ses pubs depuis ses propres serveurs : le blocage par domaine ne les voit pas. Plume injecte donc un petit script (`Windows/youtube-adblock.js`) dans les pages YouTube, YouTube Music et les vidéos intégrées à d'autres sites :
1. il retire les pubs des données envoyées au lecteur, qui n'en lance donc aucune ;
2. il masque les emplacements publicitaires (accueil, recherche, à côté des vidéos) ;
3. si une pub passe malgré tout, il la coupe, l'accélère et clique sur « Ignorer » ;
4. il retire le message « Les bloqueurs de publicité ne sont pas autorisés ».

Il suit les mêmes réglages que le bouclier : désactivé avec le bloqueur, ou sur les sites exclus. YouTube change régulièrement son fonctionnement pour contrer les bloqueurs : si des pubs réapparaissent, c'est ce fichier qu'il faut mettre à jour.

## Structure

```
logo/
  plume-logo.svg         logo complet (source de toutes les icônes)
  plume-mark.svg         la plume seule, sans fond
  plume-logo-512.png     logo en PNG
Windows/
  MainWindow.xaml(.cs)   interface, onglets, favoris, raccourcis
  MainWindow.Music.cs    panneau Musique
  BrowserTab.cs          un onglet : vue web, bloqueur, icône, mise en veille
  AdBlocker.cs           listes de blocage
  Settings.cs            réglages (settings.json)
  Favorites.cs           favoris et session
  App.xaml               couleurs et styles (palette Opera GX)
  start/start.html       page de nouvel onglet
Android/app/src/main/
  java/.../MainActivity.kt   interface, onglets, favoris
  java/.../AdBlocker.kt      listes de blocage
  java/.../Storage.kt        réglages, favoris, session
  res/                       mise en page, couleurs, icônes
  assets/                    page de nouvel onglet et liste de base
```
