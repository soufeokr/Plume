# Intégration b1 + d1 + c1 + h1 + e1 (branche `integ`)

(Ce fichier n'est volontairement pas commité : integ est destinée à main, publiée.)

Commits : 3c35343 (b1+d1), 2e842cc + 14965bb (c1), efa57e8 (h1), 2d83a23 (e1). Poussé sur origin/integ, jamais sur main.
**CI verte : run 50127849655** (commit 2d83a23 ; Windows ✓, Android ✓, « Test des extensions » ✓ ; il a fallu un seul correctif de compilation, sur `out _` dans les lambdas `(_, e)` de BrowserTab.Frames.cs).

## Choix (une seule implémentation par sujet)
- **Cadres / frameId** : il n'y a qu'une numérotation, `FrameIds` (c1, WebRequest.cs). Elle est indexée par cadre CEF, avec 0 pour la page, et sert à webRequest, webNavigation, tabs.executeScript/insertCSS, scripting.executeScript (e1), contextMenus, sender.frameId, tabs.sendMessage/connect {frameId} et getFrame/getAllFrames.
  - BrowserTab.Frames.cs (b1) garde le suivi DevTools, qui donne le contexte → cadre et le documentId (loaderId). Il ne numérote plus rien lui-même. Un cadre DevTools est rapproché du cadre CEF qui a la même adresse, le même nom et le même parent, avec une seule attribution par cadre.
  - Un sous-cadre non rapproché reçoit un identifiant à part, stable, jamais 0.
  - Code retiré : `FrameIdForUrl` (b1), la numérotation CDP d'e1 (`FrameMap`, `CdpFrameNum`, `ContextFrames`) et `GetFramesAsync`.
  - sender : le contexte DevTools est utilisé d'abord (b1). À défaut, l'adresse annoncée par `content.hello` est rapprochée des cadres CEF (c1).
- **webNavigation** : les évènements d'ExtensionFrames (c1, depuis CEF) sont gardés.
  - e1 ajoute `onHistoryStateUpdated` et `onReferenceFragmentUpdated` (Page.navigatedWithinDocument) ainsi que les filtres `url:[UrlFilter]` côté JS.
  - Ses évènements CDP qui faisaient doublon ont été retirés (onCommitted, onCompleted, onDOMContentLoaded, onBeforeNavigate/onErrorOccurred de la page).
  - getFrame/getAllFrames sont unifiés (opération `webNavigation.*`) et donnent maintenant documentId et parentDocumentId.
- **webRequest** : seul WebRequest.cs (c1, bloquant) est gardé. Le webRequest d'observation d'e1 est retiré (`webRequest.listen`, `ExtensionHost.WebRequest`, hooks Engine).
  - onHeadersReceived avec responseHeaders, dont Acrobat a besoin pour les PDF, vient de c1.
  - `onAuthRequired` (d1) s'inscrit par `webRequest.add`, dans le même registre, avec les mêmes filtres et les mêmes permissions. `ExtensionNet.GetAuthCredentials` interroge `WebRequest.AuthListeners`, et l'évènement `webRequest.__auth` porte la liste des écouteurs concernés.
  - `net.auth.listen` et `AuthListeners` (d1) sont retirés. Les écouteurs disparaissent au rechargement de l'arrière-plan (`WebRequest.Drop` sur FrameLoadStart).
  - `webRequest.onErrorOccurred` n'est émis que par WebRequest.OnComplete. ExtensionNet.OnLoadFailed ne fait plus que `proxy.onProxyError`.
  - Engine.cs n'a qu'un seul `OnResourceLoadComplete`.
  - Les permissions d'hôte ignorent le chemin (« https://*/ » couvre tout https), comme Chrome.
  - Les onglets privés ne sont jamais montrés à webRequest ni à webNavigation (idée d'e1, appliquée à c1).
- **privacy** : ExtensionNet (d1) seul, avec `net.setting.*`, levelOfControl, onChange et persistance.
  - La prédiction réseau de c1 (`net.network_prediction_options`) est passée dans la table de d1.
  - Si le moteur refuse une préférence privacy, elle est gardée sans lastError. Un refus de proxy reste une erreur.
  - `privacy.get/set` et `ExtensionFrames.PrivacySet` (c1) sont retirés.
- **Proxy de l'API / espaces de noms** : un nom absent de l'objet `api` n'est un stub que s'il figure dans `CHROME_NS` (c1) **et** dans les permissions du manifeste (e1). Sinon il vaut undefined : API Firefox, `mimeHandler`, `fileSystem`…
  - `api.menus` (e1, alias Firefox) est retiré : uBO s'en sert pour détecter Firefox.
  - `chrome.webRequest`, `chrome.userScripts`, `chrome.proxy` et `chrome.privacy` n'existent qu'avec leur permission.
  - Toutes les API de b1, d1 et e1 sont posées sur `api`. Le banc d1-net le vérifie (30 espaces de noms).
- **contextMenus** : ExtensionMenus (c1) seul. Les menus d'e1 (C#, persistance, `AppendMenus`) sont retirés ; e1 apporte seulement `onShown/onHidden/refresh`.
- **action par onglet** : la version d'e1 (`action.set2/get2`) est gardée : badge, couleurs, titre, popup, icône et enable par onglet, plus l'icône dans le menu. `Badge()` lit d'abord l'état de l'onglet.
- **tabs** : e1 fournit query2/create2/update2/move… `tabs.sendMessage` (b1, frameId/documentId) et `tabs.executeScript` (c1) sont gardés. `tabs.onCreated` vient du seul `TabCreated(tab, opener, url)` de c1 ; le second appel d'e1 est retiré.
- **Messagerie** : celle de b1. Le drapeau script utilisateur d'e1 passe en dernier argument (`runtime.sendMessage` [msg, to, true] ; `port.open` a[5]) et vers `onUserScriptMessage/onUserScriptConnect`.
- **Fichiers des pages en onglet** : `TabPageFile` (b1) est gardé et `TabRootFile` (e1) retiré. `ExtensionPermissions` (PermissionHandler d'e1) est renommé `ExtensionPagePermissions` pour éviter le conflit avec la classe de c1.
- **Stockage** : la version de c1 (watchers) est gardée.
- **h1** : appliqué tel quel. `ExtensionHost` est partial chez h1 comme chez e1.

## Tests (code intégré)
- `node /tmp/b1/test/node/core.test.js /tmp/i1/harness/out/core.js` : 12/12. core.js est produit par le harnais C# de b1, recopié dans /tmp/i1/harness avec ExtensionApi.More.cs et un stub `OnUninstalled`.
- `node /tmp/i1/tests/c1-api.test.js` : 15/15. Copie de /tmp/c1/tests/api.test.js. Changements :
  - extraction Core + More ;
  - les tests privacy et « constante inconnue / API Firefox » reçoivent les permissions `privacy` et `history`, puisque ces API n'existent plus sans permission ;
  - une assertion inverse a été ajoutée : sans permission, privacy, proxy, history et userScripts valent undefined.
- `node /tmp/i1/tests/d1-net.test.js` : 7/7. Le banc de d1 (/tmp/d1/test/harness.js) n'avait que des `console.log` ; il est maintenant écrit en assertions, avec le nouveau contrat de `__auth` (3e argument : écouteurs).
- `node /tmp/i1/tests/e1-api.test.js` : 5/5. Ce sont les bancs `/tmp/e1/tools/harness.js` et `h2.js` écrits en assertions, avec les nouveaux contrats (webRequest par lot `wr`, userScripts avec sa permission). Le h3 d'e1 (`fnSrc`) passe.
- Banc Chrome de c1, uBO 1.77.4 complet (`/tmp/i1/harness-c1`, avec faux hôte et `net.setting.*`, `tabs.query2`, `alarms.*`, `action.get2` ajoutés) :
  - run-ubo : 72 listes, 10 sélectionnées, doubleclick → cancel ; ga/adsbygoogle/gtm → redirect web_accessible_resources ; 7 tabs.exec ;
  - run-pages : popup OK, tableau de bord 93 listes, logger OK.
- Banc Chrome de b1 `plumesim.js` (scripts produits par le code intégré) : fork → success ; pont installé avec `tardif=false` dans la page et l'iframe ; LATE=only → supported:false, comme attendu.
- Tous les scripts générés passent `node --check`.

## Banc « Test des extensions » sur integ (run 50127849655, Plume 0.0.140.0, 316 s, report.json complet)
Aucune correction d'extension n'a été faite ici. Le tableau ci-dessous rapporte les résultats.

| Extension | Statut | Arrière-plan | Popup | Options | Scripts de contenu | Vérif. | Problèmes (extraits) |
|---|---|---|---|---|---|---|---|
| Pokémon Showdown FR | OK | aucun | aucune | aucune | 1/1 OK |  | – |
| PreMiD | ÉCHEC | OK | ERREURS | aucune | non attendu sur ces pages |  | popup : ERREURS — [Sentry] You cannot use Sentry.init() in a browser extension, see: https://docs.sentry.io/platforms/javascript/best-practices/browser-extensions/ @ http |
| Proton Pass: Free Password Manager | ÉCHEC | ÉCHEC | OK | BLANCHE | 2/2 OK | 0/1 | arrière-plan : pas prêt ou API absente ({"ready":"complete","url":"https://plume.local/_generated_background_page.html","chrome":"object","runtime":"undefined","id":null, ; options : BLANCHE ; vérification pass-installed : pas de réponse en 10 s |
| Proton VPN: Fast & Secure | ÉCHEC | OK | OK | aucune | aucun | 0/1 | vérification proxy : get avant = {"v":{"value":{"mode":"system"},"levelOfControl":"controllable_by_this_extension"}} ; set = {} ; get après = {"v":{"value":{"mode":"fixed |
| uBlock Origin | ÉCHEC | ÉCHEC | BLANCHE | BLANCHE | 1/1 OK | 0/1 | arrière-plan : pas prêt ou API absente (page pas prête) ; popup : BLANCHE — PLX-STACK TypeError: Cannot read properties of null (reading 'cnameMap')     at cachePopupData (https://plume.local/ext/pplagadibammhlfglpgemniipnnhlmce ; options : BLANCHE |
| uBlock Origin Lite | ÉCHEC | OK | OK | OK | aucun | 0/1 | vérification block-ads : pagead2.googlesyndication.com : fetch chargé, script chargé ; www.google-analytics.com : fetch chargé, script chargé ; securepubads.g.doubleclick |
| Shazam : le nom des chansons en un clic | ÉCHEC | OK | ERREURS | aucune | non attendu sur ces pages |  | popup : ERREURS — PLX-STACK InvalidStateError: Cannot close a closed AudioContext. @ https://plume.local/ext/mmioliijnhnoblpgimnlajmefafdfilb/popup.html:784 |
| Adobe Acrobat : outils de modif., de conversion et de signature de PDF | ÉCHEC | OK | aucune | ERREURS | 1/1 OK |  | options : ERREURS — Error loading HTML from https://plume.local/ext/efaidnbmnnnibpcajpcglclefindmkaj/browser/js/preference-page.html: Error: Failed to load script: https: ; scripts de contenu sur https://example.com/ : 4 erreur(s) — exception : ReferenceError: initDcLocalStorage is not defined     at https://plume.local/ext/efaidnbmnnnibpcaj ; erreur [bg] ×12 : PLX-STACK Error: Could not establish connection. Receiving end does not exist.     at deliver (https://plume.local/ext/efaidnbmnnnibpcajpcglclefindmkaj/ |
| Dark Reader | ÉCHEC | OK | ERREURS | BLANCHE | 1/1 OK | 0/1 | popup : ERREURS — PLX-STACK TypeError: Cannot read properties of undefined (reading 'map')     at https://plume.local/ext/eimadpbcbfnmbkopoojfekhnkhdbieeh/ui/popup/index. ; options : BLANCHE — PLX-STACK TypeError: Cannot read properties of undefined (reading 'map')     at https://plume.local/ext/eimadpbcbfnmbkopoojfekhnkhdbieeh/ui/popup/inde ; vérification dark-page : fond rgb(238,238,238), luminance 0.93, styles Dark Reader : false |
| Gestionnaire de mots de passe Bitwarden | ÉCHEC | OK | OK | aucune | 1/1 OK |  | erreur [bg] : PLX-STACK Error: Could not establish connection. Receiving end does not exist.     at deliver (https://plume.local/ext/nngceckbapebfimnlniiiahkandclblb/__pl ; erreur [bg] : Uncaught (in promise) Error: Could not establish connection. Receiving end does not exist. @ https://plume.local/ext/nngceckbapebfimnlniiiahkandclblb/__plum |
| SponsorBlock pour YouTube - Supprime les publicités intégrées | ÉCHEC | OK | OK | OK | 1/1 OK |  | scripts de contenu sur https://www.youtube.com/watch?v=jNQXAC9IVRw : 1 erreur(s) — exception : TypeError: Failed to set the 'innerHTML' property on 'Element': This docume |
| Tampermonkey | ÉCHEC | OK | BLANCHE | BLANCHE | aucun |  | popup : BLANCHE ; options : BLANCHE |
| Return YouTube Dislike | ÉCHEC | OK | OK | OK | 1/1 OK |  | scripts de contenu sur https://www.youtube.com/watch?v=jNQXAC9IVRw : 2 erreur(s) — exception : TypeError: Failed to set the 'src' property on 'HTMLScriptElement': This do |
| Privacy Badger | ÉCHEC | OK | BLANCHE | BLANCHE | 1/1 OK | 1/1 | popup : BLANCHE ; options : BLANCHE — PLX-STACK TypeError: Cannot read properties of null (reading 'isAndroid')     at loadOptions (https://plume.local/js/options.js:53:21)     at https:// ; erreur [bg] : PLX-STACK SyntaxError: Cannot use import statement outside a module @ https://plume.local/ext/pkehgijcmpdhfbdbbnkijodmdjhbjlgp/__plume_background.html:1310 |
| Vimium | ÉCHEC | OK | OK | ERREURS | 1/1 OK |  | options : ERREURS — PLX-STACK TypeError: Cannot read properties of null (reading 'isEnabledForUrl')     at checkIfEnabledForUrl (https://plume.local/ext/dbepggeogbaibhgnh |
| Stylus | OK | OK | OK | aucune | 1/1 OK |  | – |
| Google Traduction | ÉCHEC | OK | ERREURS | OK | 1/1 OK |  | popup : ERREURS — Mixed Content: The page at 'https://plume.local/ext/aapbdbdomjkkjkaonfhkkikfgjllcleb/popup.html' was loaded over HTTPS, but requested an insecure styles ; erreur [bg] : PLX-STACK Error: Expected to deserialize an Array but got object: [object Object]     at module$exports$jspb.Message.deserializeWithCtor (https://plume.loca ; erreur [bg] : Uncaught (in promise) Error: Expected to deserialize an Array but got object: [object Object] @ https://plume.local/ext/aapbdbdomjkkjkaonfhkkikfgjllcleb/mai |
| Grammarly: AI Writing Assistant and Grammar Checker App | ÉCHEC | OK | BLANCHE | aucune | 1/1 OK |  | popup : BLANCHE ; erreur [bg] ×2 : grm ERROR [Cookies] ░░ failed to read a CSRFToken cookie Error: Condition was not met after 5 tries. Errors: '' @ https://plume.local/ext/kbfnbcaeplbcioa ; erreur [bg] : grm ERROR [universal.bg.mise.service] ░░ Failed to get Iterable client access token 401:Unauthorized @ https://plume.local/ext/kbfnbcaeplbcioakkpcpgfkobkghl |
| Adblock Plus - bloqueur de publicités gratuit | ÉCHEC | OK | OK | BLANCHE | 1/1 OK | 0/1 | options : BLANCHE ; vérification block-ads : pagead2.googlesyndication.com : fetch bloqué, script bloqué ; www.google-analytics.com : fetch chargé, script chargé ; securepubads.g.doubleclick |

### Avant / après (main, run h1 50068720183 = /tmp/h1/report-dernier.json → integ, run 50127849655)
| Extension | Statut main → integ | Arrière-plan | Popup | Options | Contenu | Vérif. |
|---|---|---|---|---|---|---|
| Pokémon Showdown FR | OK | aucun | aucune | aucune | 1/1 OK | – |
| PreMiD | ÉCHEC | OK | ERREURS | aucune | non attendu sur ces pages | – |
| Proton Pass: Free Password Manager | ÉCHEC | ÉCHEC | OK | BLANCHE | 2/2 OK | 0/1 |
| Proton VPN: Fast & Secure | ÉCHEC | OK | OK | aucune | aucun | 0/1 |
| uBlock Origin | ÉCHEC | OK → **ÉCHEC** | BLANCHE | BLANCHE | 1/1 OK | 0/1 |
| uBlock Origin Lite | ÉCHEC | OK | OK | OK | aucun | 0/1 |
| Shazam : le nom des chansons en un clic | ÉCHEC | OK | ERREURS | aucune | non attendu sur ces pages | – |
| Adobe Acrobat : outils de modif., de conversion et de signature de PDF | ÉCHEC | OK | aucune | ERREURS | 1/1 OK | – |
| Dark Reader | ÉCHEC | OK | ERREURS | BLANCHE | 1/1 OK | 0/1 |
| Gestionnaire de mots de passe Bitwarden | ÉCHEC | OK | BLANCHE → **OK** | aucune | 1/1 OK | – |
| SponsorBlock pour YouTube - Supprime les publicités intégrées | ÉCHEC | OK | OK | OK | 1/1 OK | – |
| Tampermonkey | ÉCHEC | OK | BLANCHE | BLANCHE | aucun | – |
| Return YouTube Dislike | ÉCHEC | OK | OK | OK | 1/1 OK | – |
| Privacy Badger | ÉCHEC | OK | BLANCHE | BLANCHE | 1/1 OK | 1/1 |
| Vimium | ÉCHEC | OK | OK | ERREURS | 1/1 OK | – |
| Stylus | ÉCHEC → **OK** | OK | OK | aucune | 1/1 OK | – |
| Google Traduction | ÉCHEC | OK | ERREURS | OK | 1/1 OK | – |
| Grammarly: AI Writing Assistant and Grammar Checker App | ÉCHEC | OK | BLANCHE | aucune | 1/1 OK | – |
| Adblock Plus - bloqueur de publicités gratuit | ÉCHEC | OK | ERREURS → **OK** | BLANCHE | 1/1 OK | 0/1 |

- **Régression, peut-être due à l'intégration : uBO complet.** Sur main, son arrière-plan était OK : il plantait plus loin, à broadcast.js:81. Sur integ, il est « pas prêt » au sondage.
  - Avec les correctifs de c1, uBO atteint maintenant `start.js:392` : `if (lastVersionInt === 0 && chromium) vAPI.app.restart()` (uBlock-issues#1547). C'est un redémarrage volontaire au premier lancement, qui appelle `runtime.reload` une fois (ops `bg runtime.reload: 1`).
  - Dans Plume, `runtime.reload` détruit l'arrière-plan et en recrée un (ExtensionHost, `case "runtime.reload"`).
  - Il reste à savoir si le banc sonde l'ancien navigateur (artefact du test), ou si le nouvel arrière-plan ne repart pas vraiment. La popup blanche (`cnameMap` null : aucune réponse de l'arrière-plan) penche pour la seconde hypothèse.
  - Le banc Chrome de c1 ne passe pas par ce chemin : le faux hôte part d'un stockage où lastVersion est déjà écrit, ou n'exécute pas reload.
- **Mieux** : Stylus (OK), popup de Bitwarden (BLANCHE → OK), popup d'Adblock Plus (ERREURS → OK). Proton VPN : `proxy.settings` répond et onAuthRequired est présent, mais l'effet réseau n'est pas constaté (« appliqué au réseau : false »).
- **Inchangé** : les autres extensions (détail dans le tableau précédent). Aucune correction d'extension n'a été faite ici.
- report.json extrait du journal du job : /tmp/i1/report.json (journal complet : /tmp/i1/selftest.log).

## Limites connues
- Rapprochement des cadres DevTools et CEF : il se fait par l'adresse, le nom et le parent. Deux iframes identiques (même adresse, même nom, même parent) reçoivent chacune un frameId distinct, mais l'attribution entre elles peut être inversée.
- Rien n'a été exécuté dans Plume sous Windows en dehors du banc h1.
