<p align="center"><img src="logo/plume-logo.svg" width="128" alt="Logo de Plume"></p>

# Plume, un navigateur léger pour Windows et Android

Sur Windows, Plume embarque son propre moteur **Chromium** (CEF, via CefSharp), comme Opera GX : il ne dépend pas d'Edge. Sur Android, il utilise la WebView Chrome du téléphone.

## Fonctions

| | Windows | Android |
|---|---|---|
| Onglets | À gauche sous la barre d'outils, comme Brave : icônes, liste complète au survol (ou toujours ouverte) | Grille avec aperçu des pages ; glisser sur une barre pour passer à l'onglet voisin, appui long pour en ouvrir un |
| Thèmes | 8 thèmes (Rubis, Améthyste, Néon, Lagon, Ambre, Sakura, Glacier, Nacre), logo assorti | Les mêmes, plus 4 fonds d'accueil (Aurore, Nébuleuse, Synthwave, Uni) |
| Onglets privés | Ctrl+Maj+N : rien n'est gardé à la fermeture | Cookies et données à part, effacés à la fermeture du dernier ; captures d'écran bloquées |
| HTTPS automatique | Sites ouverts en HTTPS, avertissement si impossible | Pareil |
| Onglets inactifs | Mis en veille après 5 min, déchargés de la mémoire après 15 min | Mis en pause, déchargés après 15 min ou si le téléphone manque de mémoire ; historique de l'onglet gardé |
| Session | Onglets rouverts au démarrage, sans moteur web tant qu'on ne les ouvre pas | Pareil |
| Bloqueur de pubs | Listes EasyList, EasyPrivacy et Liste FR (filtres d'adresse et d'apparence, comme uBlock Origin), désactivable par site | Le même : mêmes listes, mêmes filtres, pubs YouTube comprises |
| Favoris | Barre des favoris sous la barre d'adresse : logos des sites | Tuiles de la page d'accueil et écran Favoris |
| Mode sombre | Thème sombre des sites, avec option pour tout assombrir | Option « Assombrir tous les sites » |
| Pop-ups | Bloquées sauf si tu as cliqué ; pop-ups publicitaires bloquées même après un clic | Pareil |
| Sites dangereux | – | Navigation sécurisée de Google |
| Plein écran vidéo | ✓ | ✓ |
| Téléchargements | ✓ | ✓ (dossier Téléchargements) |
| Plume Music | Bibliothèque YouTube Music / Spotify / Deezer importée (playlists, likes, artistes), lecteur léger, fenêtre agrandissable ; ancien lecteur web en option | – |
| Moteur de recherche | Brave Search par défaut, choix dans les Paramètres | Pareil |
| Paramètres | Fenêtre Paramètres (menu ≡ ou Ctrl+,) | Menu ≡ → Paramètres, avec export et import des favoris et réglages |
| Mise à jour | Paramètres → Mises à jour | Paramètres → Mettre à jour |
| Mots de passe | Extension Proton Pass | Remplissage automatique d'Android (appli Proton Pass) |
| Installer sur le téléphone | Menu ≡ → Plume sur Android : copie l'appli sur le téléphone branché en USB | – |

---

## Windows

### Ce qu'il faut installer (gratuit)
- **Visual Studio 2022 Community**, avec la charge de travail « Développement .NET Desktop »

### Lancer Plume
1. Ouvre `Windows/Plume.csproj` dans Visual Studio.
2. Appuie sur **F5**. Visual Studio télécharge tout seul le moteur Chromium (paquet CefSharp) au premier lancement.

### Créer le dossier de Plume
Dans un terminal ouvert dans le dossier `Windows` :
```
dotnet publish -c Release -r win-x64 --self-contained true -o publish
```
Le dossier `publish` contient `Plume.exe` et le moteur Chromium (environ 500 Mo, rien à installer). Garde tous ces fichiers ensemble. La version publiée sur la page Releases (`Plume-…-windows-x64.zip`) est ce même dossier.

### Raccourcis clavier
| Touche | Action |
|---|---|
| Ctrl+T | Nouvel onglet |
| Ctrl+W ou clic molette sur un onglet | Fermer l'onglet |
| Ctrl+Maj+N | Nouvel onglet privé |
| Ctrl+Maj+T | Rouvrir le dernier onglet fermé |
| Ctrl+Maj+Suppr | Effacer les données de navigation |
| Ctrl+F | Rechercher dans la page |
| Ctrl+ + / Ctrl+ − / Ctrl+0 | Zoomer / dézoomer / revenir à 100 % |
| Pincer sur le pavé tactile | Agrandir la page en continu, sans la remettre en page |
| Balayer à deux doigts de côté sur le pavé tactile | Page précédente / suivante (Paramètres → Accessibilité pour couper) |
| Ctrl+Tab / Ctrl+Maj+Tab (ou Ctrl+PgSuiv / Ctrl+PgPréc) | Onglet suivant / précédent |
| Ctrl+1 … Ctrl+8, Ctrl+9 | Aller à l'onglet n°1 … 8, au dernier |
| Ctrl+Maj+PgPréc / PgSuiv | Monter / descendre l'onglet dans la liste |
| Ctrl+L ou F6 | Barre d'adresse |
| Ctrl+D | Ajouter ou retirer des favoris |
| F5 ou Ctrl+R | Actualiser |
| Alt+← / Alt+→ | Page précédente / suivante |
| Clic molette sur un favori | L'ouvrir dans un nouvel onglet |
| Clic droit sur un favori | Ouvrir dans un onglet (privé), renommer, déplacer, supprimer |
| Ctrl+Maj+B | Afficher ou masquer la barre des favoris |
| Ctrl+, | Paramètres |
| Clic droit sur la lune | Assombrir tous les sites |
| Ctrl+Maj+M | Ouvrir ou ranger le lecteur de musique |
| Ctrl+J | Téléchargements |
| Ctrl+Maj+K | GX Cleaner |
| Ctrl+Maj+G | GX Control |
| Ctrl+P | Imprimer |
| Ctrl+H | Historique (avec Fake My History) |
| Ctrl+Maj+O | Favoris (panneau de la barre latérale) |
| F12 | Panic Button : tout cacher derrière un site sage ; F12 à nouveau pour revenir |
| Ctrl+Maj+I | Outils de développement (F12 sert au Panic Button) |
| Touches multimédia ⏯ ⏭ ⏮ | Plume Music (pendant qu'un titre est chargé) |
| Espace (dans Plume Music) | Lecture / pause |

### Disposition
Comme sur Brave : la barre d'outils et la barre des favoris occupent toute la largeur en haut, les onglets sont à gauche en dessous, la page à droite.

À droite de la barre d'outils : le bouclier (pubs bloquées), l'étoile (favori), les extensions, puis la **lune** (mode sombre des sites) et le **menu ≡** : nouvel onglet (privé), thèmes, effacement des données, Plume sur Android, barre des favoris, Paramètres.

### Onglets et favoris
Les **onglets** sont à gauche et fonctionnent comme ceux de Brave :
- la barre n'affiche que leurs icônes ; quand la souris s'en approche, la liste complète (titres, bouton fermer, « Nouvel onglet ») se déploie par-dessus la page, puis se replie en glissant quand la souris s'en va. « Nouvel onglet » est juste sous le dernier onglet ;
- le bouton en haut de la barre (ou **Paramètres → Apparence → Toujours ouverte**) garde la liste déployée, et la replie. Déployée, elle s'élargit ou se rétrécit en tirant son bord droit ;
- **glisser-déposer** un onglet change sa place dans la liste ;
- **clic droit** sur un onglet : nouvel onglet en dessous, actualiser, dupliquer, épingler, couper le son, fermer, fermer les autres, fermer ceux du dessous ;
- les onglets **épinglés** restent en haut, en icônes seules, et reviennent à chaque lancement ;
- un **haut-parleur** apparaît sur l'onglet qui joue du son : un clic le coupe ou le rétablit ;
- un onglet pas encore ouvert garde l'icône de son site.

Le **lecteur de musique** (♪, **Ctrl+Maj+M**) est en haut de la barre des onglets, et s'ouvre dans une fenêtre flottante, au-dessus de la page. En dessous : **Téléchargements**, **GX Cleaner** et **GX Control**, qui s'ouvrent de la même façon.

Les **favoris** sont dans la barre sous l'adresse, en grands logos sans nom (étoile ou Ctrl+D pour en ajouter). Le nom et l'adresse s'affichent au survol. Ceux qui ne tiennent pas sont dans le menu **›** au bout de la barre. Clic droit sur un favori : l'ouvrir dans un onglet (privé), le renommer, le déplacer ou le supprimer. Ctrl+Maj+B masque ou affiche la barre.

### Mémoire
Plume est fait pour consommer peu de mémoire vive :
- un onglet ouvert en arrière-plan (clic molette, session restaurée) n'a **aucun moteur web** tant qu'on ne l'ouvre pas ;
- un onglet caché est **mis en veille** après 5 minutes ;
- après 15 minutes, il est **déchargé** : sa page est fermée et toute sa mémoire rendue. Il garde son titre et son icône, et se recharge (avec son zoom) quand on l'ouvre. Son historique précédent/suivant est perdu, comme dans Chrome. Les onglets privés et ceux qui jouent du son ne sont jamais déchargés.

Les deux délais se règlent dans **Paramètres → Performances**.

### Moteur Chromium
Plume embarque Chromium (CEF), comme Opera GX. Tous ses processus (pages, GPU, réseau…) sont `Plume.exe` lui-même : le Gestionnaire des tâches les range sous **Plume**. Ses données sont dans `%AppData%\Plume\Chromium`.

En passant de l'ancienne version (Edge WebView2) à celle-ci, Plume retire tout seul le paquet d'identité que l'ancienne version avait enregistré (entrée « Plume » du menu Démarrer) : épingle à nouveau Plume depuis sa fenêtre si tu veux. Le certificat « Plume – identité Windows » qu'elle avait créé peut être supprimé dans `certlm.msc` → Personnes autorisées → Certificats.

Pas d'extensions : CefSharp (affichage dans une fenêtre WPF) ne fait pas tourner les extensions Chrome. Le bloqueur intégré, le bloqueur de pubs YouTube et le masquage des emplacements de pub les remplacent.

### Mettre à jour Plume
**Paramètres → Mises à jour → Rechercher une mise à jour** : Plume interroge lui-même la dernière Release du dépôt, télécharge le zip, remplace ses fichiers (les anciens deviennent .old et sont supprimés au démarrage suivant) puis redémarre. Rien à ouvrir sur GitHub. Si une étape échoue, les anciens fichiers sont remis en place. Chaque push sur `main` publie une Release (`v0.0.<n°>`), un tag `v1.2.3` publie cette version. Plume doit se trouver dans un dossier où tu peux écrire (pas `Program Files`) ; une copie lancée depuis Visual Studio ne se met pas à jour. Un jeton GitHub en lecture seule est facultatif (utile seulement si le dépôt devient privé).

### Paramètres
Le **menu ≡** → **Paramètres** (ou **Ctrl+,**) ouvre les Paramètres : démarrage et page d'accueil, moteur de recherche, thème et apparence, confidentialité (HTTPS, bloqueur, effacement des données), mise en veille des onglets, musique. Chaque changement s'applique tout de suite.

### Thèmes
Le **menu ≡** → **Thèmes** ouvre le choix du thème, comme sur Opera GX. Le changement est immédiat : interface, menus, page de nouvel onglet, logo de la barre d'outils et icône de la barre des tâches. Le thème **Nacre** est clair, les autres sont sombres.

### Sécurité et vie privée
- **Cadenas** à gauche de l'adresse : connexion chiffrée ou non. Un clic affiche les infos du site, le nombre de pubs et pop-ups bloquées, et permet de **supprimer les cookies du site**.
- **HTTPS automatique** : une adresse en `http://` est ouverte en `https://`. Si le site ne le permet pas, Plume affiche un avertissement avec le choix de continuer en HTTP (pour ce site, jusqu'à la fermeture de Plume). Les appareils du réseau de la maison (`localhost`, box, imprimante : adresses `192.168.…`, `10.…`, noms en `.local` ou `.lan`) restent en HTTP ; une adresse IP publique passe en HTTPS comme un nom de domaine. Les onglets privés ont leur propre liste de sites autorisés en HTTP.
- **Onglets privés** (menu ≡, ou Ctrl+Maj+N) : historique, cookies et cache gardés en mémoire seulement et oubliés à la fermeture du dernier onglet privé, jamais enregistrés dans la session.
- **Menu ≡ → Effacer les données de navigation** (ou Ctrl+Maj+Suppr) : effacer l'historique, les cookies et le cache (dernière heure, 24 heures ou tout), ou tout effacer à chaque fermeture (les onglets ouverts ne sont alors pas gardés pour le lancement suivant).
- Les pop-ups ouvertes sans clic sont bloquées (y compris dans le panneau Musique), et le code tapé ou collé dans la barre d'adresse ou le nouvel onglet (`javascript:`…) n'est jamais exécuté.
- Les pages internes de Plume (nouvel onglet, avertissement HTTPS) ne s'ouvrent que depuis Plume : un site ne peut ni y envoyer, ni les afficher dans un cadre.

### Music Player (comme Opera GX)
L'icône **♪** de la barre latérale (ou **Ctrl+Maj+M**) ouvre le **Music Player** : choisis ton service (Spotify, Apple Music, YouTube Music, Deezer, Tidal ou SoundCloud), connecte-toi une fois, et il joue pendant que tu navigues. Le menu ▾ en haut change de service. **Survole l'icône ♪** pour les commandes rapides (pochette, titre, précédent / lecture / suivant). Il se **met en pause quand une vidéo joue dans un onglet** puis reprend, et répond aux **touches multimédia** du clavier. Les pubs sont bloquées comme dans les onglets. Le bouton ⏻ ferme le lecteur et rend sa mémoire.

### Messageries dans la barre latérale
WhatsApp, Discord, Telegram (et au choix Messenger, Instagram, X, Bluesky, Twitch, Slack dans Paramètres → Barre latérale) s'ouvrent au-dessus de la page, restent connectées et affichent le nombre de messages non lus.

### Vie privée
Pas de pub, pas de jeux, rien envoyé à Plume ni à Microsoft. En plus du bloqueur : **Global Privacy Control** et « Ne pas me suivre » envoyés aux sites, **liens nettoyés** (utm_…, fbclid, gclid… retirés) et **adresse IP locale masquée** à WebRTC.

### Outils
**Ctrl+Espace** : rechercher dans les onglets ouverts. **Ctrl+Maj+S** : capture de la page (copiée et enregistrée dans Images\Plume).

### Fonctions Opera GX
**Fenêtres flottantes.** Musique, Téléchargements, GX Cleaner et GX Control s'ouvrent **au-dessus de la page, sans la pousser**. Elles se rangent quand tu cliques ailleurs (la musique continue). L'épingle de leur en-tête les garde ouvertes, et on les déplace par leur titre.

**Style.** Police Bahnschrift (livrée avec Windows, proche de la police anguleuse d'Opera GX) et icônes vectorielles pour la barre d'outils, la barre des onglets et les menus GX.

**Téléchargements.** Une petite fenêtre s'affiche quand un téléchargement démarre : progression, vitesse, temps restant, pause, reprise, annulation, ouverture du fichier ou du dossier. Un fichier qui existe déjà devient « nom (1) ». Dans `settings.json` : `DownloadFolder` (vide = dossier Téléchargements de Windows) et `AskWhereToSave`.

**GX Cleaner.** Efface au choix le cache, l'historique, les cookies, les données des sites et les formulaires, et peut décharger les onglets cachés. Option « Nettoyer le cache à la fermeture » (garde l'historique et les connexions, contrairement à « Tout effacer à la fermeture »).

**GX Control.**
- **Limiteur de RAM** : au-delà de la limite, Plume décharge l'onglet caché le moins récemment utilisé (jamais un onglet qui joue du son, épinglé ou privé).
- **Limiteur de processeur** : plafonne le processeur du navigateur. Si Windows refuse pour certains processus, la fenêtre l'indique.
- **Limiteur de réseau** : limite le débit des pages (les gros téléchargements peuvent y échapper).
- **Onglets en arrière-plan** : mode économe (moins de mémoire) et délai de mise en veille.
- **Onglets les plus gourmands** : mémoire de chaque onglet, avec boutons pour le décharger ou le fermer.
Les mesures ne tournent que quand la fenêtre est ouverte, ou toutes les 5 secondes si un limiteur est actif.

### Tout Opera GX, sans les jeux ni les pubs
L'analyse complète d'Opera GX, fonction par fonction, est dans [docs/OPERA-GX.md](docs/OPERA-GX.md). Les sous-fenêtres et chaque paramètre, option par option : [docs/OPERA-GX-PARAMETRES.md](docs/OPERA-GX-PARAMETRES.md).

**Easy Setup** (bouton à curseurs en haut à droite, ou « … » en bas de la barre latérale) : mode clair ou sombre, couleur principale (pastilles ou teinte libre), couleur secondaire des fonds, thèmes Plume, fond d'écran, GX Mods, sons, musique d'ambiance, shaders et fonctions principales.

**GX Mods.** « Installer un mod… » accepte le fichier `.crx` ou `.zip` d'un mod (format officiel d'Opera GX), ou son `manifest.json`. Sont repris : couleurs du thème, fond d'écran (image ou vidéo), sons du navigateur et du clavier, musique d'ambiance et styles de sites (avec les couleurs `env(-opera-gx-…)`). Les shaders des mods sont écrits pour le moteur d'Opera : ils sont listés mais ne peuvent pas tourner.

**Sons et musique.** Sons de l'interface (clic, survol, onglets, interrupteurs), sons du clavier, et musique d'ambiance en couches qui s'intensifie quand tu tapes et cliques. Sons et musique par défaut sont créés par Plume (aucun fichier d'Opera). La musique se tait quand une page joue du son ou que Plume passe en arrière-plan.

**Page de démarrage (Speed Dial).** Raccourcis à ajouter (« + »), retirer (×) et réordonner (glisser-déposer), fonds animés (Aurore, Synthwave, Particules) ou fixes, ou ta propre image ou vidéo.

**Barre latérale.** Espaces de travail (Workspaces) en haut, chacun avec ses onglets (clic droit : renommer, icône, supprimer), puis Music Player, GX Control, GX Cleaner, Téléchargements, messageries, Historique, Favoris et Shaders.

**Onglets.** Clic droit sur un onglet : écran partagé avec l'onglet affiché (Split Screen), déplacer vers un autre espace, îlot d'onglets (replier, retirer, fermer), émoji à la place de l'icône. Les liens ouverts depuis une page la rejoignent dans un îlot de couleur (Tab Islands). Un point marque les derniers onglets vus (Tab Traces).

**Panic Button (F12)**, **Fake My History** (bouton « Redeem my soul » de l'Historique, ou automatique après 14 jours sans Plume), **Video Popout** (bouton « Détacher la vidéo » en haut des vidéos), **Shaders** (filtres sur tous les sites), **économiseur de batterie** (sur batterie : onglets endormis plus vite, fonds animés et musique arrêtés), **écran de démarrage** animé.

Exclus volontairement : GX Corner, jeux, promos et tuiles sponsorisées ; VPN, Flow, Aria et portefeuille crypto, qui passent par les serveurs d'Opera.

### Réglages avancés
Les Paramètres couvrent l'essentiel. Le fichier `%AppData%\Plume\settings.json` (bouton **Ouvrir settings.json** dans Paramètres → À propos) contient aussi :
- `SearchUrl` : moteur de recherche (ex. `https://duckduckgo.com/?q=`)
- `HomeUrl` : page d'accueil (vide = page intégrée avec horloge)
- `Theme` : thème (`rubis`, `amethyste`, `neon`, `lagon`, `ambre`, `sakura`, `glacier`, `nacre`)
- `AccentColor` : couleur d'accent forcée (ex. `#00E5FF`), vide = celle du thème
- `HttpsOnly` : HTTPS automatique (`true` ou `false`)
- `ClearDataOnExit` : tout effacer à la fermeture
- `SuspendTabsAfterMinutes` : délai de mise en veille des onglets (0 = jamais)
- `UnloadTabsAfterMinutes` : délai de déchargement des onglets (0 = jamais)
- `ExtraBlockedDomains` : domaines à bloquer en plus
- `FilterLists` : adresses des listes de filtres du bloqueur (https)
- `TabsWidth` : largeur de la liste des onglets déployée
- `RestoreSession` : rouvrir les onglets au démarrage
- `MusicService` : `youtube`, `deezer` ou `spotify`
- `MusicDataSaver` : mode Éco du lecteur (`true` ou `false`)

Redémarre Plume après une modification.

---

## Android

### Installer Plume sur ton téléphone, depuis le PC
Le plus simple : télécharge `Plume-…-android.apk` depuis la page **Releases** du dépôt, sur le téléphone. Plume Windows peut aussi le copier par **câble USB** :
1. Branche le téléphone au PC avec un câble USB, déverrouille-le et choisis **Transfert de fichiers** dans la notification USB.
2. Dans Plume sur le PC, ouvre le **menu ≡** → **Plume sur Android**, puis sur **Copier sur** *ton téléphone*. L'appli arrive dans son dossier **Téléchargements**, sous le nom `Plume.apk`.
3. Sur le téléphone, ouvre l'appli **Fichiers** → **Téléchargements** → `Plume.apk`, puis appuie sur **Installer**. Si Android le demande, autorise l'installation depuis l'appli Fichiers (une seule fois).

L'APK est livré avec la version Windows compilée par GitHub (`Plume-android.apk`, à côté de `Plume.exe`). Avec une version compilée à la main, Plume demande de le choisir : télécharge l'artefact **Plume-android** sur le PC (onglet **Actions** du dépôt) et donne-lui le `.zip` tel quel ou l'APK qu'il contient.

Pour **mettre à jour** l'appli de la même façon, le nouvel APK doit être signé avec la même clé que l'ancien (voir « Signature Android » plus bas). Sinon, désinstalle d'abord Plume du téléphone.

### Ce qu'il faut installer pour compiler (gratuit)
- **Android Studio**

### Lancer Plume
1. Dans Android Studio : **File → Open**, puis choisis le dossier `Android`.
2. Attends la fin de la synchronisation Gradle (quelques minutes la première fois).
3. Branche ton téléphone en mode développeur, ou lance un émulateur, puis clique sur ▶.

### Créer l'APK
**Build → Generate App Bundles or APKs → Generate APKs**. Pour la version optimisée et la plus légère, passe la variante en `release` dans **Build → Select Build Variant**. Elle est signée avec la clé de debug, ce qui suffit pour l'installer sur ton propre téléphone.

### Utilisation
- **Barre du bas** : page précédente et suivante, accueil, onglets, menu ≡. Glisse dessus pour changer d'onglet.
- **Bouclier** : nombre de pubs bloquées. Appuie dessus pour désactiver le bloqueur sur le site.
- **Carré avec un chiffre** : grille des onglets, normaux et privés. Un appui long ouvre un nouvel onglet.
- **Appui long sur un lien ou une image** : nouvel onglet, onglet privé, copier, partager, télécharger
- **Appui long sur une tuile de l'accueil** : modifier, déplacer, supprimer
- **Bouton d'accueil du téléphone pendant une vidéo en plein écran** : elle continue dans une petite fenêtre
- Les extensions Chrome n'existent pas sur Android : la WebView ne sait pas les charger. Bloqueur, mode sombre et mots de passe sont donc intégrés ou confiés à Android.
- Plume peut être choisi comme navigateur par défaut dans les réglages Android.
- Les autres applis ne peuvent lui faire ouvrir que des adresses web, et un lien « ouvrir dans l'appli » (YouTube, Maps, téléphone…) ne lance une appli qu'après un vrai appui sur la page. Les données de Plume ne sont pas incluses dans les sauvegardes Android.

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
Le tag doit avoir la forme `v` + trois nombres (`v1.0.0`, `v1.2.10`…), sinon la compilation s'arrête.

Ce que l'on obtient :
- `Plume-1.0.0-windows-x64.zip` : à décompresser, puis lancer `Plume.exe`. Rien d'autre à installer. Il contient aussi l'appli Android, que Plume copie sur le téléphone (voir « Installer Plume sur ton téléphone »).
- `Plume-1.0.0-android.apk` : à ouvrir sur le téléphone (autoriser l'installation depuis cette source).

**Signature Android.** Pour que l'appli se mette à jour toute seule, toutes les versions doivent être signées avec la même clé. Elle n'est jamais dans le dépôt : `Android/cle-signature.ps1`, lancé une fois sur le PC, la crée dans `Documents\Plume-cle` et aide à la ranger dans deux secrets du dépôt (**Settings → Secrets and variables → Actions**) : `ANDROID_KEYSTORE_BASE64` et `ANDROID_KEYSTORE_PASSWORD`. Garde une copie du dossier : si la clé est perdue, il faudra désinstaller Plume une fois.

**Sécurité des compilations.** Les actions GitHub utilisées sont épinglées sur un commit précis (et non sur une étiquette comme `v7`, qui peut être déplacée), et Gradle vérifie l'empreinte SHA-256 de sa distribution avant de l'utiliser. Pour mettre à jour une action, remplacer son commit par celui de la nouvelle version (`git ls-remote https://github.com/<propriétaire>/<action> refs/tags/v…`).

**Windows.** `Plume.exe` n'est pas signé : Windows affiche « Windows a protégé votre ordinateur » (cliquer sur « Informations complémentaires » puis « Exécuter quand même »), et le Contrôle intelligent des applications le bloque s'il est activé.

## Le bloqueur de pubs

**Windows.** Plume lit les mêmes listes de filtres qu'Adblock Plus et uBlock Origin, téléchargées au premier lancement puis mises à jour chaque semaine (dans `%AppData%\Plume\filtres`) :
- **EasyList** (pubs), **EasyPrivacy** (pisteurs), **Liste FR** (sites français) et la liste de Peter Lowe : environ 160 000 filtres ;
- une liste de base intégrée (`blocklist-base.txt`), en attendant le premier téléchargement ;
- ta liste perso dans `%AppData%\Plume\blocklist-perso.txt`, au même format (`||pub.exemple.com^`, `##.bandeau-pub`…) ou un domaine par ligne.

Deux sortes de filtres sont appliquées :
1. **filtres d'adresse** : la requête n'est pas envoyée (régie, script, image, cadre…), avec les options des listes (tiers seulement, type de ressource, sites concernés) et leurs exceptions (`@@`). Les pop-ups vers une régie sont bloquées même après un clic ;
2. **filtres d'apparence** : une fois la page chargée, Plume masque les emplacements de pub restés vides. Comme uBlock Origin, il n'envoie à la page que les règles utiles à ses éléments, pour ne pas l'alourdir.

Pour rester léger, les domaines bloqués sont gardés sous forme d'empreintes : l'ensemble occupe environ 15 Mo de mémoire et se charge en moins d'une seconde, sans ralentir le démarrage. Sur [adblock-tester.com](https://adblock-tester.com/), Plume obtient 100/100.

Les filtres à script (`+js(…)`), les redirections (`$redirect`) et les syntaxes étendues (`#?#`, `:has-text`) d'uBlock Origin ne sont pas pris en charge : ces filtres-là sont ignorés.

**Android.** Même bloqueur (`FilterSet.kt`), mêmes listes, mises à jour chaque semaine.

### Pubs YouTube (Windows et Android)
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
  make-icons.ps1         régénère toutes les icônes à partir des SVG
Windows/
  MainWindow.xaml(.cs)   interface, onglets, raccourcis
  MainWindow.Tabs.cs     onglets à gauche (survol, épinglés, glisser-déposer, clic droit)
  MainWindow.Favorites.cs  barre des favoris
  MainWindow.Menu.cs     menu principal (≡)
  SettingsWindow.cs      fenêtre Paramètres
  MainWindow.Music.cs    Music Player (+ GxPlayerPanel.cs, WebPanelView.cs pour les pages des panneaux)
  Engine.cs              moteur Chromium (CEF) : démarrage, requêtes, pop-ups, téléchargements, effacement des données
  MainWindow.GxPlus.cs, MainWindow.Workspaces.cs, MainWindow.Sidebar.cs, MainWindow.Panic.cs
                         fonctions d'Opera GX (Easy Setup, sons, espaces de travail, îlots, Panic Button…)
  GxMods.cs, GxSound.cs, GxPage.cs, StartPage.cs, EasySetupPanel.cs  GX Mods, sons et musique, shaders, Speed Dial
  MainWindow.Gx.cs       fenêtres flottantes, téléchargements, GX Cleaner, GX Control
  FlyoutWindow.cs        fenêtre flottante
  DownloadManager.cs     téléchargements (+ DownloadsPanel.cs)
  CleanerPanel.cs        GX Cleaner
  GxEngine.cs            mesures et limiteurs (+ ControlPanel.cs)
  Icons.xaml, GxStyles.xaml  icônes vectorielles et styles GX
  Native.cs, Ui.cs       appels Windows, petits outils d'interface
  MainWindow.Theme.cs    choix du thème
  MainWindow.Security.cs cadenas, onglets privés, effacement des données
  Theme.cs               les 8 thèmes et leur application
  Logo.cs                logo vectoriel aux couleurs du thème
  MainWindow.Android.cs  bouton « Plume sur Android »
  AndroidPhone.cs        copie de l'APK sur le téléphone par câble USB
  app.manifest           compatibilité Windows 10 et 11
  BrowserTab.cs          un onglet : page Chromium, HTTPS automatique, icône, mise en veille
  AdBlocker.cs           bloqueur : listes de filtres (adresse et apparence)
  BrowserTab.Cosmetic.cs filtres d'apparence appliqués à la page
  Settings.cs            réglages (settings.json)
  Favorites.cs           favoris et session
  App.xaml               styles (boutons, menus, info-bulles)
  start/start.html       page de nouvel onglet
  start/https-warning.html  avertissement « site sans HTTPS »
Android/app/src/main/
  java/.../MainActivity.kt   interface, onglets, menus, réglages
  java/.../Tab.kt            un onglet
  java/.../Ui.kt             éléments d'interface façon GX
  java/.../FilterSet.kt      bloqueur (portage de Windows/AdBlocker.cs) ; AdBlocker.kt : listes et mises à jour
  java/.../Privacy.kt        liens nettoyés, HTTPS automatique
  java/.../Updater.kt        mise à jour depuis GitHub
  java/.../Storage.kt        réglages, favoris, session, historique
  java/.../Themes.kt         les 8 thèmes
  assets/                    page d'accueil, avertissements, liste de base
Android/banc.sh              banc de test sur émulateur (workflow Build, only=android)
```
