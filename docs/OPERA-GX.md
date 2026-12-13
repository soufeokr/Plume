# Opera GX → Plume : analyse complète

Inventaire de tout ce que fait Opera GX (version de bureau Windows, décembre 2026), et ce que Plume en
reprend. But : partir du résultat final d'Opera GX, **sans les jeux, sans les pubs et sans ce qui envoie
des données à Opera**.

Légende : ✅ présent dans Plume · 🆕 ajouté avec cette analyse · ≈ reproduit autrement (limite technique)
· ✖ pas encore repris · ⛔ volontairement exclu.

Rien de cette passe n'a encore été essayé sur Windows : seule la compilation est vérifiée.
Depuis, Plume est passé sur le moteur Chromium (voir §9).

Sources : pages « features » d'opera.com/gx, documentation officielle des GX Mods
(github.com/opera-gaming/gxmods), tests et revues de presse.

## 1. Disposition de la fenêtre

| Élément d'Opera GX | Ce qu'il fait | Plume |
|---|---|---|
| Onglets en haut | Rangée d'onglets au-dessus de la barre d'adresse, boutons de fenêtre à droite | ✅ (réglable : en haut ou à gauche) |
| Barre latérale à gauche | Colonne d'icônes : espaces de travail, outils GX, messageries, Music Player, historique, favoris, extensions, paramètres, « … » de configuration | ✅ + 🆕 icônes seules, espaces de travail, historique, favoris, extensions, Shaders, « … » |
| Panneaux de la barre latérale | S'ouvrent contre la barre, sur toute la hauteur, épinglables | ✅ |
| Easy Setup (icône en haut à droite) | Panneau à droite : thème clair/sombre, couleur principale et secondaire, fonds d'écran, mods, sons, musique, shaders, éléments affichés | 🆕 |
| Snapshot (appareil photo dans la barre d'adresse) | Capture de page | ✅ (Ctrl+Maj+S) |
| Barre de favoris | Sous la barre d'adresse | ✅ |
| Écran de démarrage (splash) | Animation à l'ouverture, modifiable par les mods | 🆕 (logo animé, couleurs du thème) |

## 2. Personnalisation (« Playstyles »)

| Élément | Ce qu'il fait | Plume |
|---|---|---|
| Thèmes clair / sombre | Bascule globale | ✅ + 🆕 dans Easy Setup |
| Couleur principale (accent) | Teinte de toute l'interface | ✅ (thèmes) + 🆕 roue de teintes TSL |
| Couleur secondaire (fond) | Teinte des fonds sombres | 🆕 (fond calculé à partir d'une teinte, comme `gx_secondary_base`) |
| Fonds d'écran | Images de la page de démarrage, perso possible | 🆕 (fonds générés + image ou vidéo perso) |
| Fonds d'écran animés (Live Wallpapers) | Vidéo en boucle sur la page de démarrage | 🆕 (vidéo mp4/webm, image d'attente `first_frame`) |
| GX Mods | Paquets (CRX) : thème, fond, sons, musique, styles de sites, shaders | 🆕 lecteur de mods `.crx`/`.zip` (voir §4) |
| Shaders | Filtres GPU sur toutes les pages, choisis dans la barre latérale | ≈ filtres CSS (les shaders SkSL `-opera-shader()` n'existent que dans le moteur d'Opera) |
| Sons de l'interface (Browser sounds) | Clic, survol, onglet ouvert/fermé, interrupteurs… | 🆕 sons d'origine Plume, synthétisés (aucun fichier d'Opera) |
| Sons du clavier | Son à chaque touche (lettre, espace, Entrée, effacement) | 🆕 |
| Musique d'ambiance (Background Music) | Musique adaptative : couches qui montent quand on tape/clique, redescendent quand on lit | 🆕 musique d'origine Plume, synthétisée, en couches (« vertical remixing ») |
| Curseurs perso, polices, icônes, stickers | Éléments de mods du GX Store | ✖ pas encore repris |
| Force Dark Pages | Assombrit tous les sites | ✅ |
| RGX Mode | Rehausse l'image des vidéos | ≈ shader « Netteté / contraste » |

## 3. Performances (GX Control, GX Cleaner, batterie)

| Élément | Ce qu'il fait | Plume |
|---|---|---|
| RAM Limiter | Limite de mémoire, limite stricte | ✅ |
| CPU Limiter | Limite du processeur | ✅ |
| Network Limiter | Limite de bande passante | ✅ |
| Hot Tabs Killer | Onglets les plus gourmands, fermeture | ✅ |
| GX Cleaner | Cache, cookies, historique, téléchargements, onglets | ✅ |
| Battery Saver | Sur batterie : onglets en veille plus vite, animations coupées | 🆕 (onglets endormis après 1 min, fonds animés et musique d'ambiance arrêtés ; auto / toujours / jamais) |

## 4. GX Mods — format repris

`manifest.json` → `"mod": { "schema_version", "payload": { … } }` :

| Clé | Plume |
|---|---|
| `theme.dark/light.gx_accent` `{h,s,l}` | 🆕 couleur d'accent |
| `theme.dark/light.gx_secondary_base` `{h,s,l}` | 🆕 couleur de fond |
| `wallpaper.dark/light.image` (+ `first_frame`, `text_color`, `text_shadow`) | 🆕 fond de la page de démarrage, image ou vidéo |
| `browser_sounds` (CLICK, HOVER, TAB_INSERT, TAB_CLOSE, SWITCH_TOGGLE, FEATURE_SWITCH_ON/OFF, IMPORTANT_CLICK, LIMITER_ON/OFF, LEVEL_UPGRADE, TAB_SLASH, HOVER_UP) | 🆕 |
| `keyboard_sounds` (TYPING_LETTER, TYPING_SPACE, TYPING_ENTER, TYPING_BACKSPACE) | 🆕 |
| `background_music` (pistes superposées) | 🆕 |
| `page_styles` (CSS + `matches`, variables `env(-opera-gx-accent-color)`…) | 🆕 CSS injecté sur les sites concernés, variables remplacées par les vraies couleurs |
| `shaders` (SkSL) | ≈ listés mais non exécutables hors du moteur d'Opera |
| `splash_screen`, `app_icon`, curseurs, polices | ✖ pas encore repris |

Les mods du GX Store sont téléchargés par Opera GX lui-même (le site n'expose pas de lien) : dans Plume,
on installe un mod à partir de son fichier `.crx` ou `.zip`, ou d'un dossier contenant `manifest.json`.

## 5. Onglets et navigation

| Élément | Ce qu'il fait | Plume |
|---|---|---|
| Workspaces | Groupes d'onglets séparés, icônes en haut de la barre latérale | 🆕 |
| Tab Islands | Onglets ouverts depuis une même page regroupés en îlots repliables | 🆕 (îlot coloré par page d'origine) |
| Tab Emojis | Émoji à la place de l'icône d'un onglet | 🆕 |
| Split Screen | Deux onglets côte à côte | 🆕 |
| Tab Traces | Les 5 onglets récents surlignés | 🆕 |
| Recherche dans les onglets | Ctrl+Espace | ✅ |
| Video Popout | Vidéo dans une fenêtre flottante toujours au-dessus | 🆕 (bouton « Détacher la vidéo » sur les vidéos ; repose sur l'image dans l'image du moteur : si elle n'y est pas disponible, le bouton n'apparaît pas) |
| Speed Dial | Page de démarrage avec raccourcis | 🆕 (tuiles modifiables, fond d'écran) |
| Rouvrir l'onglet fermé, onglets épinglés, onglet privé | — | ✅ |

## 6. Vie privée et « Playground »

| Élément | Ce qu'il fait | Plume |
|---|---|---|
| Panic Button | F12 : coupe le son, met en pause, remplace tout par un site sage ; F12 à nouveau pour revenir | 🆕 (site et touche réglables) |
| Fake My History | « Redeem my soul » : remplace l'historique par un faux historique sage ; automatique après 14 jours sans utilisation | 🆕 (efface le vrai historique et le remplace) |
| Bloqueur de pubs et de pisteurs | — | ✅ (+ uBlock Origin) |
| VPN gratuit | Proxy d'Opera | ⛔ le trafic passerait par les serveurs d'Opera |
| Flow / My Flow | Partage via le cloud d'Opera | ⛔ cloud d'Opera |
| Aria / Opera AI | IA en ligne d'Opera | ⛔ envoie les pages à Opera |
| Portefeuille crypto | — | ⛔ |

## 7. Intégrations de la barre latérale

| Élément | Plume |
|---|---|
| Music Player (Spotify, Apple Music, YouTube Music, Deezer, Tidal, SoundCloud) | ✅ |
| Messageries (WhatsApp, Discord, Telegram, Messenger, Instagram, X, Bluesky, Slack) | ✅ |
| Twitch | ✅ |
| Personal News | ⛔ fil d'actualité hébergé par Opera |

## 8. Exclus : jeux et pubs

GX Corner (jeux, sorties, promos), GX Games, Release Calendar, Game Deals, Game Trailers, Browser Games,
tuiles sponsorisées du Speed Dial, liens d'affiliation : ⛔ tout retiré, comme demandé.

## 9. Moteur : Chromium, comme Opera GX

Opera GX embarque son propre Chromium. Depuis cette version, Plume aussi (CEF, via CefSharp) : la version Edge
WebView2 n'existe plus. Ce que ce changement a coûté ou changé :

| Fonction de l'ancienne version | Avec Chromium |
|---|---|
| Extensions (uBlock Origin, Opera addons, Chrome Web Store, page de gestion) | ⛔ impossibles avec CefSharp dans une fenêtre WPF ; remplacées par le bloqueur intégré, le bloqueur YouTube et le masquage des emplacements de pub |
| Connexions aux sites | à refaire une fois (le profil Edge ne se transfère pas) ; favoris, réglages, session et historique de Plume sont gardés |
| Identité Windows (paquet msix, regroupement dans le Gestionnaire des tâches) | ✅ plus besoin : tous les processus du moteur sont Plume.exe |
| SmartScreen, prévention du pistage d'Edge | ⛔ propres à Edge ; le bloqueur et la Global Privacy Control restent |
| Barre de recherche de la page (Ctrl+F) | ✅ barre de Plume |
| Menu du clic droit dans les pages | ✅ menu de Plume (liens, images, texte, champs, page) |
| Sons des pages (icône haut-parleur, pause du Music Player, musique d'ambiance) | ✅ vérifiés toutes les 2 secondes |
| Mise en veille des onglets | ✅ gel de la page (DevTools) au lieu de la mise en veille d'Edge |
| Mémoire par onglet (GX Control) | ≈ mémoire JavaScript de la page, plus petite que celle du processus |
| Fenêtres de connexion (pop-ups) | ≈ ouvertes dans un onglet : quelques connexions « par fenêtre » peuvent ne pas revenir à la page d'origine |
| Video Popout | ≈ dépend de l'image dans l'image de CEF, non vérifiée |
| Taille | environ 500 Mo (moteur compris) au lieu de 70 Mo |

## 10. Où trouver chaque fonction dans Plume

- **Easy Setup** : bouton à curseurs en haut à droite, ou « … » en bas de la barre latérale.
- **Workspaces** : icônes en haut de la barre latérale (clic droit : renommer, icône, supprimer ; « + » pour en créer).
- **Historique / Fake My History** : Ctrl+H ou icône horloge de la barre latérale.
- **Favoris** : Ctrl+Maj+O ou icône étoile de la barre latérale.
- **Shaders** : icône éclair de la barre latérale, ou Easy Setup.
- **Split Screen, îlots, émojis, déplacer vers un espace** : clic droit sur un onglet.
- **Panic Button** : F12 (site réglable dans Easy Setup).
- **GX Mods** : Easy Setup → « Installer un mod… ».
