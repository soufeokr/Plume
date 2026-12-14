# Opera GX : sous-fenêtres, personnalisation et paramètres, option par option

Complément de [OPERA-GX.md](OPERA-GX.md). Pour chaque élément : ce qu'il fait dans Opera GX, ce que cela implique,
et où il est dans Plume. Légende : ✅ repris · ◐ repris en partie · ✗ non repris (avec la raison).

Sources : aide officielle d'Opera (help.opera.com), pages « features » d'Opera GX (opera.com/gx/features),
forums d'Opera (réponses des modérateurs), articles Windows Report et ghacks. Les jeux, le GX Corner et les pubs
sont exclus volontairement.

---

## 1. Les sous-fenêtres (panneaux de la barre latérale)

Dans Opera GX, chaque outil de la barre latérale (messageries, Music Player, GX Control, GX Cleaner, historique,
favoris, téléchargements…) s'ouvre dans un **panneau** collé à la barre.

| Comportement d'Opera GX | Ce que cela implique | Plume |
|---|---|---|
| **Détaché** (par défaut), le panneau flotte au-dessus de la page | La page ne change pas de largeur, donc pas de remise en page du site | ✅ |
| Un clic ailleurs range le panneau détaché | On le consulte quelques secondes puis on revient à la page | ✅ |
| **Punaise** en haut à droite : le panneau est épinglé | Il reste ouvert et **la page rétrécit à côté** (elle n'est plus recouverte) | ✅ (nouveau : la page se décale ; réglable) |
| Largeur réglable en tirant le bord | Chaque panneau garde sa largeur | ✅ |
| Un seul panneau détaché à la fois | Ouvrir un panneau range l'autre, sauf s'il est épinglé | ✅ |
| Échap ferme le panneau (demande fréquente des utilisateurs) | | ✅ |
| Barre des messageries : retour, actualiser, ouvrir dans un onglet | On navigue dans WhatsApp/Discord sans quitter le panneau | ✅ (nouveau, + couper le son) |
| Les messageries restent connectées, badge de messages non lus | | ✅ |
| Zoom du panneau bloqué à 100 % (Opera 132+) | | ✅ (même comportement) |
| Raccourci pour afficher/masquer la barre latérale | | ◐ (option « Afficher la barre latérale ») |

## 2. Configuration facile (Easy Setup)

Bouton à droite de la barre d'adresse. Dans l'ordre d'Opera GX :

1. **Thème** : clair/sombre, thèmes prêts, couleur d'accent et couleurs secondaires. Plume : ✅ (cartes en forme
   d'onglet, Clair/Auto/Sombre, roue des teintes, couleur secondaire).
2. **Fond d'écran** : activer/désactiver, fonds intégrés, ajouter le sien, fonds animés. Plume : ✅ (Vagues GX
   animées, image ou vidéo perso, animation coupée par l'économiseur de batterie). « En obtenir plus » : ✗ (pas de
   GX Store ; les mods GX installés apportent leurs fonds).
3. **Apparence et page de démarrage** : barre latérale, barre des favoris, taille des tuiles, suggestions, fond de
   la page. Plume : ✅ (section « Mise en page »). GX Lights (éclairage RGB ASUS Aura…) : ✗ (pilotes propriétaires).
4. **Widgets** de la page de démarrage (météo, 4 liens rapides) : ✗ (les tuiles et suggestions jouent ce rôle).
5. **Animations** : réaction des tuiles au survol. Plume : ✅ (Soulever, Lueur, Zoom, Aucune).
6. **Fonctionnalités** : sons du navigateur et du clavier, musique d'ambiance, écran de démarrage, mode sombre forcé
   des pages, programme Early Bird. Plume : ✅ sauf Early Bird ✗ (Plume se met à jour depuis GitHub).
   Profils GX : ✗ (un seul profil ; la navigation privée isole ses données).
7. **IA et RGX** : chatbots dans la barre, « amélioration » des images/vidéos. ✗ (services en ligne ou traitement
   GPU propriétaire).
8. **Confidentialité et sécurité** : bloqueur de pubs, protection contre le pistage, effacer les données. Plume : ✅.
   VPN : ✗ (le VPN d'Opera passe par ses serveurs).

## 3. Paramètres (Alt+P dans Opera GX, Ctrl+, dans Plume)

Page dans un onglet, avec une barre de recherche qui filtre les réglages (✅).

### Au démarrage
| Opera GX | Effet | Plume |
|---|---|---|
| Commencer avec la page de démarrage | Les onglets d'avant ne reviennent pas (les épinglés restent) | ✅ « Ouvrir la page d'accueil » |
| Reprendre les onglets de la session précédente | | ✅ |
| Ouvrir une page ou un ensemble de pages | | ◐ (une adresse au choix) |
| Écran de démarrage (splash) | Animation et son à l'ouverture ; désactivé, il ne s'affiche qu'après une mise à jour | ✅ |

### Apparence
| Opera GX | Effet | Plume |
|---|---|---|
| Zoom des pages | Taille par défaut de tous les sites ; Ctrl+0 y revient | ✅ (nouveau) |
| Barre des favoris | | ✅ |
| Onglets verticaux | Tab Emojis indisponibles en mode vertical chez Opera | ✅ (onglets à gauche) |
| Forcer les pages sombres | Assombrit même les sites sans thème sombre ; liste de sites possible | ◐ (tous les sites, au redémarrage) |

### Page de démarrage
| Opera GX | Effet | Plume |
|---|---|---|
| Masquer la barre de recherche | | ✅ |
| Nombre de colonnes des tuiles | Opera propose de 3 à 11 colonnes | ✅ (Auto, 3 à 8) |
| Tuiles plus grandes | | ✅ |
| Suggestions de tuiles | Opera y met aussi des sites sponsorisés | ✅ (seulement ton historique, jamais de sponsor) |
| Animations des tuiles | | ✅ |

### Barre latérale
| Opera GX | Effet | Plume |
|---|---|---|
| Afficher la barre latérale | Masquée, elle n'apparaît plus que sur la page de démarrage | ◐ (masquée partout ; outils dans le menu) |
| Barre latérale étroite | | ✅ (icônes seules) |
| Gérer la barre (menu « … » en bas) : messageries, outils, extensions | | ✅ |
| Badges de notifications des messageries | | ✅ |

### GX Control
| Opera GX | Effet | Plume |
|---|---|---|
| Limiteur de RAM (+ limite stricte) | Au-delà, les onglets inactifs sont vidés de la mémoire ; Opera conseille ~50–60 % de la RAM | ✅ |
| Limiteur de processeur | Ralentit les onglets d'arrière-plan | ✅ |
| Limiteur de réseau | Plafonne le débit pour garder un bon ping | ✅ |
| Hot Tabs Killer | Liste les onglets les plus gourmands, fermeture en un clic | ✅ |
| Chaque limiteur a son interrupteur ; tout couper rend la gestion normale | | ✅ |

### GX Cleaner
| Opera GX | Effet | Plume |
|---|---|---|
| Cache, cookies, historique, téléchargements, onglets | | ✅ |
| Nettoyage Min / Moyen / Max | Min : le plus récent ; Max : presque tout | ✅ |
| Période par catégorie (plus d'une semaine, d'un mois…) | | ◐ (périodes dans « Effacer les données » : dernière heure, 24 h, tout) |

### Sons du navigateur (page « Configuration » des sons)
| Opera GX | Effet | Plume |
|---|---|---|
| Interrupteur général | Coupe tous les sons de l'interface | ✅ |
| Sons du clavier, 2 jeux de sons | | ✅ |
| Un volume par son, jusqu'à 200 % | | ✅ (nouveau : par famille — clics, survol, onglets, interrupteurs, limiteurs, frappe) |
| Mention « Moddé » quand un mod remplace un son | | ◐ (les mods s'appliquent, sans mention) |
| Musique d'ambiance adaptative, volume | Change selon ton activité, coupée par défaut | ✅ |

### Fonctions GX
| Opera GX | Effet | Plume |
|---|---|---|
| Panic Button (F12) | Coupe le son, met en pause, remplace tout par un site sage ; même touche pour revenir | ✅ |
| Site et touche du Panic Button | | ✅ (nouveau : F12, F9, F10, Pause, Arrêt défil) |
| Fake My History | Après 14 jours d'absence, historique remplacé ; « Redeem my soul » / « Pretend I'm already dead » le fait tout de suite | ✅ |
| Video Popout | Bouton en haut des vidéos ; fenêtre flottante redimensionnable, lecture/pause/volume/suivante, retour à l'onglet | ✅ (transparence réglable : ✗) |
| Tab Islands, Tab Traces, Tab Emojis | | ✅ |
| Économiseur de batterie | | ✅ |
| Shaders | Filtres visuels sur toutes les pages | ✅ |
| RGX, GX Lights, Early Bird, Profils, VPN, IA | | ✗ (voir §2) |

### Onglets
| Opera GX | Effet | Plume |
|---|---|---|
| Ctrl+Tab : sélecteur visuel des onglets (on tient Ctrl, on relâche pour choisir) | Ordre des derniers vus ; certains préfèrent le passage direct | ✅ (nouveau, désactivable) |
| Recherche dans les onglets (Ctrl+Espace, loupe en haut à droite) | | ✅ |
| Menu de l'onglet : actualiser tout, copier l'adresse, dupliquer, épingler, couper le son (de l'onglet, des autres), fermer les autres / en dessous / en double, rouvrir | | ✅ (complété) |
| Aperçu de l'onglet au survol | | ✗ (prévu) |
| Garder l'historique du bouton retour (clic long) | | ✗ (prévu) |

### Téléchargements
| Opera GX | Effet | Plume |
|---|---|---|
| Emplacement (« Modifier ») | | ✅ (nouveau dans la page) |
| Demander où enregistrer chaque fichier | | ✅ (nouveau dans la page) |

### Confidentialité
| Opera GX | Effet | Plume |
|---|---|---|
| Bloqueur de pubs, protection contre le pistage | | ✅ (+ GPC, liens nettoyés, HTTPS auto) |
| Effacer les données (période, catégories) | | ✅ |
| Cookies tiers, « Do Not Track » | | ◐ (GPC remplace DNT, abandonné par les navigateurs) |

## 4. Style d'Opera GX repris

Bordure de fenêtre à la couleur d'accent ; onglet actif rempli d'accent ; icônes de la barre latérale et boutons de
fenêtre en couleur d'accent ; barre d'adresse plate ; titres en capitales ; panneaux sans arrondi collés à la barre ;
page de démarrage « Vagues GX », recherche plate avec le moteur dans un carré, tuiles au coin coupé ; sélecteur
d'onglets Ctrl+Tab en cartes encadrées d'accent.
