# Opera GX : système de design relevé (version 142.0.6098.36)

Valeurs relevées dans les ressources de l'installation locale d'Opera GX. Ce sont des mesures (couleurs,
tailles, durées) qui servent à recréer l'apparence avec le code de Plume. Aucun fichier d'Opera n'est copié dans ce dépôt.

## Couleurs

Toute l'interface est faite de deux couleurs déclinées en luminosité :

- **secondary-N** (fonds) : teinte ≈ 168°, saturation ≈ 8,5 %, luminosité N % en thème sombre (le second nombre,
  ex. `secondary-12-92`, est la luminosité en thème clair).

  | Nom | Couleur | Usage |
  |---|---|---|
  | secondary-04 | #090B0B | champs de saisie, fond des panneaux |
  | secondary-08 | #131615 | fond des pages, survol des champs |
  | secondary-12 | #1C2120 | haut des cartes, désactivé |
  | secondary-16 | #252C2B | élément de menu sélectionné, bordure des listes déroulantes |
  | secondary-20 | #2F3736 | survol des lignes, liseré des cartes |
  | secondary-24 | #384240 | survol des boutons et options |
  | secondary-32 | #4B5956 | bouton appuyé, bordure au survol |
  | secondary-76 | — | case à cocher vide |

- **primary-N** : couleur d'accent (primary-100 = accent pur, primary-80-120, primary-60…).
- Texte : niveaux text-1 (le plus clair) à text-8.

## Cartes (« gx-card-background »)

- Fond : dégradé **radial** en ellipse qui épouse les proportions de la carte, centré au milieu du bord haut
  (panneaux secondaires) ou du bord bas (panneau par défaut), couleur claire au centre → sombre au bord.
- Liseré 1 px : dégradé **vertical**, couleur du haut tenue jusqu'à 32 % de la hauteur puis fondu vers celle du bas.
- Coins : arrondi S 2 px, M 4 px, L 6 px, XL 8 px, XXL 12 px (+ facteur d'arrondi du thème) ;
  coins coupés S 8, M 16, L 24, XL 32, XXL 48 px.
- Survol d'une ligne de liste : dégradé radial depuis le bord gauche (121,64 % × 100 % à 0 % / 51,22 %),
  secondary-20 → secondary-12 à 24 %.
- Hauteur d'une ligne de liste : 41 px. Menu des paramètres : éléments de 35 px, police des titres 10 px gras.

## Espacements (px)

6xs 2 · 5xs 4 · 4xs 6 · 3xs 8 · 2xs 12 · xs 16 · s 24 · m 32 · l 40 · xl 48 · 2xl 64 · 3xl 80 · 4xl 96 · 5xl 160
(échelle numérotée : 1=2, 2=4, 3=8, 4=12, 5=16, 6=24, 7=32, 8=40, 9=48, 10=64, 11=80, 12=96, 13=160).

## Mise en page

- Pages GX : menu de gauche 264 px, marges 340 px, contenu entre 800 et 1320 px.
- Paramètres : colonne de contenu 694 px.

## Mouvement

- Durées : xxs 30 ms, xs 50 ms, s 100 ms, m 150 ms, l 200 ms, xl 250 ms, xxl 300 ms
  (jeu « lent » : 150/250/300/400/450/600/800 ms). Délais : s 150, m 250, l 300, xl 400 ms.
- Courbes : slide-in cubic-bezier(0.005, 1, 0.25, 0.95) ; slide-out cubic-bezier(0.705, -0.2, 0, 0.965) ;
  fill-in cubic-bezier(0.82, 0.005, 1, 0.06) ; fill-out cubic-bezier(0.25, 0.4, 0.98, 0.115).
- Fond d'une ligne de liste : transition de 50 ms.

## Polices

- Titres et menus : **Underwave** (gras), livrée avec Opera GX.
- Texte : **Inter**.
- Plume les lit dans le dossier d'Opera GX s'il est installé sur l'ordinateur ; sinon Chakra Petch / Segoe UI.
