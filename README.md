<p align="center"><img src="logo/plume-logo.svg" width="128" alt="Logo de Plume"></p>

# Plume, un navigateur léger pour Windows et Android

Plume utilise le moteur web déjà installé sur l'appareil (Edge WebView2 sur Windows, WebView Chrome sur Android). Il n'embarque donc pas de moteur et reste très petit.

## Fonctions

| | Windows | Android |
|---|---|---|
| Onglets | À gauche sous la barre d'outils, comme Brave : icônes, liste complète au survol (ou toujours ouverte) | Bouton avec le nombre d'onglets |
| Thèmes | 8 thèmes (Rubis, Améthyste, Néon, Lagon, Ambre, Sakura, Glacier, Nacre), logo assorti | Les mêmes, menu ⋮ → Thème |
| Onglets privés | Ctrl+Maj+N : rien n'est gardé à la fermeture | – |
| HTTPS automatique | Sites ouverts en HTTPS, avertissement si impossible | – |
| Onglets inactifs | Mis en veille après 5 min, déchargés de la mémoire après 15 min | Mis en pause |
| Session | Onglets rouverts au démarrage, sans moteur web tant qu'on ne les ouvre pas | Pareil |
| Bloqueur de pubs | Listes EasyList, EasyPrivacy et Liste FR (filtres d'adresse et d'apparence, comme uBlock Origin), désactivable par site | Par domaine, désactivable par site |
| Protection anti-pistage | Mode « Strict » d'Edge en plus | – |
| Favoris | Barre des favoris sous la barre d'adresse : logos des sites | Panneau qui glisse depuis la gauche |
| Mode sombre | Thème sombre des sites, avec option pour tout assombrir | Option « Assombrir tous les sites » |
| Pop-ups | Bloquées sauf si tu as cliqué ; pop-ups publicitaires bloquées même après un clic | Bloquées sauf si tu as cliqué |
| Sites dangereux | Protection SmartScreen de Microsoft | Navigation sécurisée de Google |
| Plein écran vidéo | ✓ | ✓ |
| Téléchargements | ✓ | ✓ (dossier Téléchargements) |
| Plume Music | Bibliothèque YouTube Music / Spotify / Deezer importée (playlists, likes, artistes), lecteur léger, fenêtre agrandissable ; ancien lecteur web en option | – |
| Moteur de recherche | Brave Search par défaut, choix dans les Paramètres | Choix dans le menu ⋮ |
| Paramètres | Fenêtre Paramètres (menu ≡ ou Ctrl+,) | Menu ⋮ |
| Installer sur le téléphone | Menu ≡ → Plume sur Android : copie l'appli sur le téléphone branché en USB | – |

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
| Ctrl+Maj+N | Nouvel onglet privé |
| Ctrl+Maj+T | Rouvrir le dernier onglet fermé |
| Ctrl+Maj+Suppr | Effacer les données de navigation |
| Ctrl+F | Rechercher dans la page |
| Ctrl+ + / Ctrl+ − / Ctrl+0 | Zoomer / dézoomer / revenir à 100 % |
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
| Ctrl+Maj+E | Extensions (page de gestion) |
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

### Extensions (Opera addons, Chrome Web Store, Edge Add-ons)
Ouvre une extension sur **addons.opera.com**, le **Chrome Web Store** ou **Edge Add-ons** : un bouton **« Ajouter à Plume »** apparaît à côté de la barre d'adresse. Plume télécharge le paquet officiel de la boutique, affiche les autorisations demandées, puis l'installe après ton accord. **Ctrl+Maj+E** (ou menu ≡ → Extensions) ouvre la page de gestion : une carte par extension, avec interrupteur, Options et Supprimer. Les extensions tournent dans le moteur Edge WebView2 : certaines (surtout les anciennes « Manifest V2 ») peuvent refuser de s'installer.

### Mettre à jour Plume
**Paramètres → Mises à jour → Rechercher une mise à jour** : Plume interroge lui-même la dernière Release du dépôt, télécharge le zip, remplace ses fichiers (Plume.exe devient Plume.exe.old, supprimé au démarrage suivant) puis redémarre. Rien à ouvrir sur GitHub. Si une étape échoue, les anciens fichiers sont remis en place. Chaque push sur `main` publie une Release (`v0.0.<n°>`), un tag `v1.2.3` publie cette version. Plume doit se trouver dans un dossier où tu peux écrire (pas `Program Files`) ; une copie lancée depuis Visual Studio ne se met pas à jour. Un jeton GitHub en lecture seule est facultatif (utile seulement si le dépôt devient privé).

### Paramètres
Le **menu ≡** → **Paramètres** (ou **Ctrl+,**) ouvre les Paramètres : démarrage et page d'accueil, moteur de recherche, thème et apparence, confidentialité (HTTPS, bloqueur, effacement des données), mise en veille des onglets, musique, extensions. Chaque changement s'applique tout de suite.

### Thèmes
Le **menu ≡** → **Thèmes** ouvre le choix du thème, comme sur Opera GX. Le changement est immédiat : interface, menus, page de nouvel onglet, logo de la barre d'outils et icône de la barre des tâches. Le thème **Nacre** est clair, les autres sont sombres.

### Sécurité et vie privée
- **Cadenas** à gauche de l'adresse : connexion chiffrée ou non. Un clic affiche les infos du site, le nombre de pubs et pop-ups bloquées, et permet de **supprimer les cookies du site**.
- **HTTPS automatique** : une adresse en `http://` est ouverte en `https://`. Si le site ne le permet pas, Plume affiche un avertissement avec le choix de continuer en HTTP (pour ce site, jusqu'à la fermeture de Plume). Les appareils du réseau de la maison (`localhost`, box, imprimante : adresses `192.168.…`, `10.…`, noms en `.local` ou `.lan`) restent en HTTP ; une adresse IP publique passe en HTTPS comme un nom de domaine. Les onglets privés ont leur propre liste de sites autorisés en HTTP.
- **Onglets privés** (menu ≡, ou Ctrl+Maj+N) : historique, cookies et cache effacés à la fermeture, pas d'extensions, jamais enregistrés dans la session.
- **Menu ≡ → Effacer les données de navigation** (ou Ctrl+Maj+Suppr) : effacer l'historique, les cookies et le cache (dernière heure, 24 heures ou tout), ou tout effacer à chaque fermeture (les onglets ouverts ne sont alors pas gardés pour le lancement suivant).
- **SmartScreen** : les sites d'hameçonnage et les téléchargements malveillants connus sont bloqués.
- Les pop-ups ouvertes sans clic sont bloquées (y compris dans le panneau Musique), et le code tapé ou collé dans la barre d'adresse ou le nouvel onglet (`javascript:`…) n'est jamais exécuté.
- Les pages internes de Plume (nouvel onglet, avertissement HTTPS) ne s'ouvrent que depuis Plume : un site ne peut ni y envoyer, ni les afficher dans un cadre.
- **Extensions** (dossier `%AppData%\Plume\Extensions`) : une extension peut lire toutes les pages visitées, donc Plume demande ton accord avant d'installer un nouveau dossier. Si tu refuses, il ne redemande plus ; pour changer d'avis, retire le dossier, relance Plume, puis remets-le.

### Gestionnaire des tâches et menu Démarrer
Sans précaution, Windows range les processus du moteur web dans un groupe séparé « Gestionnaire WebView2 ». Pour qu'ils apparaissent sous **Plume**, Plume se déclare auprès de Windows comme une application (identité de paquet), au **premier lancement** :
1. il crée un certificat propre à ton PC et signe avec le petit paquet `Plume-identity.msix` (fourni à côté de `Plume.exe`), puis **détruit la clé privée** : ce certificat ne pourra jamais rien signer d'autre ;
2. Windows demande **une seule fois** l'autorisation administrateur, pour approuver ce certificat. La demande vient de « Windows PowerShell » (éditeur vérifié : Microsoft), qui n'approuve que le certificat que Plume vient de créer (même empreinte, sujet `CN=Plume`, sans clé privée) ;
3. le paquet est enregistré : il pointe vers le dossier de Plume, rien n'est copié ni installé ailleurs.

Le regroupement s'applique **au lancement suivant**. Plume apparaît alors aussi dans le menu Démarrer, et la barre des tâches comme le Gestionnaire des tâches affichent **son logo** dans la bonne taille. Windows lit ce logo dans le dossier `Assets\` et le fichier `resources.pri` placés à côté de `Plume.exe` : garde-les avec lui.

Si tu **déplaces** le dossier de Plume, il se réenregistre tout seul, sans nouvelle demande. Si une **mise à jour** change le paquet (logo, nom…), Plume le signe à nouveau et l'autorisation est redemandée une fois. Dans ces deux cas, l'ancien enregistrement est remplacé **à la fermeture de Plume** : le retirer pendant que Plume tourne le fermerait. Les changements s'appliquent au lancement suivant.

Si tu refuses l'autorisation, Plume ne la redemande plus et fonctionne normalement (réglage `IdentityDeclined` dans `settings.json`). Ce qui s'est passé est noté dans `%AppData%\Plume\identite.txt`.

Pour tout retirer : désinstaller « Plume » depuis le menu Démarrer, puis supprimer le certificat « Plume – identité Windows » dans `certlm.msc` → Personnes autorisées → Certificats.

### Plume Music
L'icône **♪** en haut de la barre des onglets (ou **Ctrl+Maj+M**) ouvre **Plume Music**, une fenêtre flottante qui affiche ta bibliothèque YouTube Music, Spotify ou Deezer **sans charger les sites** : la liste de tes playlists, titres likés et artistes est dessinée par Plume (liste virtualisée, mise en cache dans `%AppData%\Plume\music`), et la lecture passe par **un seul** petit lecteur local de quelques Ko, créé à la première lecture et fermé par le bouton ✕ de la barre de lecture.

**La fenêtre** se redimensionne en tirant ses bords, s'**agrandit sur toute la page** avec le bouton d'agrandissement (ou un double-clic sur son titre) et revient à sa taille avec Échap. Une fois agrandie ou redimensionnée, elle reste ouverte (elle ne se range plus d'elle-même) ; la taille choisie est retenue.

**Connexion directe (sans clé) : YouTube Music et Deezer.** « Se connecter avec mon compte » ouvre le site dans un onglet de Plume ; une fois connecté (ou si tu l'es déjà), Plume lit les cookies de cette session au moment de la synchronisation (jamais copiés sur le disque) et importe ta bibliothèque. Pour YouTube Music, c'est la vraie bibliothèque (playlists, titres likés et enregistrés, artistes) lue comme le fait le site, avec une méthode **non officielle** qui peut cesser de fonctionner si YouTube change son site (une copie de la réponse brute est alors gardée dans `%AppData%\Plume\music\debug-ytm-*.json`). Pour Deezer, la connexion sert seulement à retrouver ton numéro d'utilisateur : l'import ne voit que ce qui est public. Si Google refuse la connexion dans Plume, connecte-toi depuis l'onglet « Lecteur web » (même session). Si Plume efface tes données à la fermeture, il faudra te reconnecter. **Spotify n'a pas de connexion sans clé** : il garde son Client ID, ou passe par « Lecteur web ».

**Connexions par clés** (méthode officielle, sous « Avancé » ; un service à la fois, au choix) :

| Service | Import | Lecture |
|---|---|---|
| **Spotify** | playlists que tu possèdes, titres likés, artistes suivis | complète, **compte Premium requis** (Web Playback SDK) |
| **YouTube Music** | tes playlists, vidéos likées, abonnements | complète, **vidéo visible** (règle de l'API YouTube : le lecteur n'est jamais masqué ni réduit sous 200×200 px) |
| **Deezer** | playlists, titres et artistes favoris **publics** | **extraits de 30 s** (Deezer ne propose pas de lecteur officiel) |

Rien n'est livré avec Plume : chaque service demande **ta propre clé** (gratuite). Plume Music affiche les étapes dans le service concerné. Les clés et les jetons de connexion sont chiffrés avec ton compte Windows (`%AppData%\Plume\music\auth.dat`, jamais dans `settings.json`). La connexion se fait dans **ton navigateur habituel** (Plume ne voit jamais ton mot de passe).
- **Spotify** (Premium obligatoire pour créer l'app) : developer.spotify.com/dashboard → créer une app, cocher « Web API » et « Web Playback SDK », ajouter l'adresse de redirection `http://127.0.0.1:53682/callback`, copier le *Client ID*. Spotify limite une app en mode développeur à 5 comptes et, depuis février 2026, ne livre plus le contenu des playlists que tu ne possèdes pas (elles sont listées mais grisées).
- **YouTube** : console.cloud.google.com → nouveau projet → activer « YouTube Data API v3 » → écran de consentement (Externe, ton adresse en utilisateur test, portée `youtube.readonly`, puis « En production » pour ne pas te reconnecter chaque semaine) → Identifiants → ID client OAuth « Application de bureau » → copier l'ID et le code secret. L'API officielle ne donne pas les « titres enregistrés » ni les artistes de la bibliothèque YouTube Music : tu obtiens tes playlists, tes vidéos likées et tes abonnements.
- **Deezer** : Deezer ne crée plus de clés d'API pour les particuliers (depuis octobre 2025). Colle l'adresse de ton profil (`…/profile/123456`), après avoir rendu playlists et favoris publics dans les réglages de confidentialité de Deezer.

**Éco** (activé par défaut) : pas de pochettes, seulement du texte. **Lecteur web** : l'ancien lecteur (les sites complets YouTube Music, Deezer et Spotify dans la fenêtre, avec leurs réglages) reste disponible en un clic, il n'est chargé que si tu l'ouvres. Le son continue quand la fenêtre est rangée et l'icône ♪ prend la couleur du thème tant qu'il joue.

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

### uBlock Origin
Au premier lancement, Plume télécharge **uBlock Origin** depuis sa page GitHub officielle et l'installe comme extension (dans `%AppData%\Plume\Extensions\uBlock0`), puis le met à jour chaque semaine. Il s'ajoute au bloqueur intégré. Son état est affiché dans le menu du bouclier, où on peut aussi le désactiver. Son panneau s'ouvre depuis le bouton Extensions.

**À savoir :** uBlock Origin complet est une extension de l'ancienne génération (Manifest V2), que Microsoft retire d'Edge. Plume demande au moteur de la tolérer, mais selon la version de WebView2 installée, elle peut être refusée : le menu du bouclier affiche alors « refusé par Edge ». Dans ce cas, mets `"UBlockEdition": "lite"` dans `settings.json` pour utiliser uBlock Origin Lite, qui bloque un peu moins finement.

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
Le dépôt GitHub est privé : le téléphone ne peut pas y télécharger l'APK. C'est Plume Windows qui le copie sur le téléphone, par **câble USB** (aucun réseau utilisé) :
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
- **☰** : favoris, bloqueur et mode sombre
- **Bouclier** : nombre de pubs bloquées. Appuie dessus pour désactiver le bloqueur sur le site.
- **Carré avec un chiffre** : liste des onglets. Un appui long ouvre un nouvel onglet.
- **⋮** : nouvel onglet, page suivante, partager, moteur de recherche, thème
- **Appui long sur un favori** : déplacer ou supprimer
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

**Signature Android.** Les versions publiées sont signées avec la clé de release, rangée hors du dépôt. GitHub la lit dans deux secrets du dépôt (**Settings → Secrets and variables → Actions**) : `ANDROID_KEYSTORE_BASE64` et `ANDROID_KEYSTORE_PASSWORD`. Sans eux, la publication d'un tag échoue volontairement : une version signée avec une clé jetable ne pourrait jamais être mise à jour.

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

**Android.** Le blocage se fait par domaine (liste de base et liste de Peter Lowe).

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
  make-icons.ps1         régénère toutes les icônes à partir des SVG
  make-package-assets.ps1  logos du paquet d'identité, dans toutes les tailles
Windows/
  MainWindow.xaml(.cs)   interface, onglets, raccourcis
  MainWindow.Tabs.cs     onglets à gauche (survol, épinglés, glisser-déposer, clic droit)
  MainWindow.Favorites.cs  barre des favoris
  MainWindow.Menu.cs     menu principal (≡)
  SettingsWindow.cs      fenêtre Paramètres
  MainWindow.Music.cs    ancien lecteur web (onglet « Lecteur web » de Plume Music)
  Music/                 Plume Music : PlumeMusicPanel (fenêtre), MusicPlayer + music-player.html (lecture),
                         SpotifyProvider, YouTubeProvider, DeezerProvider (import), OAuthTools, MusicHttp (jetons chiffrés)
  MainWindow.Gx.cs       fenêtres flottantes, téléchargements, GX Cleaner, GX Control
  FlyoutWindow.cs        fenêtre flottante
  DownloadManager.cs     téléchargements (+ DownloadsPanel.cs)
  CleanerPanel.cs        GX Cleaner
  GxEngine.cs            mesures et limiteurs (+ ControlPanel.cs)
  UBlock.cs              téléchargement de uBlock Origin
  Icons.xaml, GxStyles.xaml  icônes vectorielles et styles GX
  Native.cs, Ui.cs       appels Windows, petits outils d'interface
  MainWindow.Theme.cs    choix du thème
  MainWindow.Security.cs cadenas, onglets privés, effacement des données
  Theme.cs               les 8 thèmes et leur application
  Logo.cs                logo vectoriel aux couleurs du thème
  MainWindow.Android.cs  bouton « Plume sur Android »
  AndroidPhone.cs        copie de l'APK sur le téléphone par câble USB
  PackageIdentity.cs     identité Windows (regroupement dans le Gestionnaire des tâches)
  AppxSigner.cs          signature du paquet d'identité
  Package/               paquet d'identité (manifeste et logos)
  identity-priconfig.xml index des logos (resources.pri, copié avec Assets\ à côté de Plume.exe)
  app.manifest           relie Plume.exe à son paquet d'identité
  BrowserTab.cs          un onglet : vue web, bloqueur, icône, mise en veille
  AdBlocker.cs           bloqueur : listes de filtres (adresse et apparence)
  BrowserTab.Cosmetic.cs filtres d'apparence appliqués à la page
  Settings.cs            réglages (settings.json)
  Favorites.cs           favoris et session
  App.xaml               styles (boutons, menus, info-bulles)
  start/start.html       page de nouvel onglet
  start/https-warning.html  avertissement « site sans HTTPS »
Android/app/src/main/
  java/.../MainActivity.kt   interface, onglets, favoris
  java/.../AdBlocker.kt      listes de blocage
  java/.../Storage.kt        réglages, favoris, session
  java/.../Themes.kt         les 8 thèmes
  res/                       mise en page, thèmes (values/themes.xml), icônes
  assets/                    page de nouvel onglet et liste de base
```
