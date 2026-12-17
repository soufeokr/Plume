namespace Plume;

/// <summary>
/// Suite de l'API chrome.* (voir ExtensionApi.Core) : ce bloc est inséré dans __plx.api, juste avant la création du
/// Proxy « chrome ». Il a donc accès à ID, CTX, BASE, MAN, api, call, op, res, ev, wrap, fire… et remplace ou complète
/// les espaces de noms de base : alarmes persistantes, menus contextuels réels, cookies, téléchargements, identity,
/// userScripts, webNavigation, webRequest (observation), onglets et fenêtres complets, action par onglet, raccourcis.
/// </summary>
public static partial class ExtensionApi
{
    const string More = """
  // ───── Suite de l'API (ExtensionApi.More.cs) ─────
  var a0 = function (x) { return [x[0] || {}]; };
  // Espaces de noms inconnus : présents seulement si le manifeste les demande (comme Chrome, où ils sont alors undefined).
  // Sinon `if (chrome.mimeHandler)` serait vrai (Acrobat croyait que Chrome affichait lui-même les PDF).
  var PERMS = [].concat(MAN.permissions || [], MAN.optional_permissions || []).filter(function (x) { return typeof x === 'string' && x.indexOf('://') < 0; })
   .map(function (x) { return { webRequestBlocking: 'webRequest', declarativeNetRequestWithHostAccess: 'declarativeNetRequest', declarativeNetRequestFeedback: 'declarativeNetRequest' }[x] || x.split('.')[0]; });
  var NS_NEVER = { fileSystem: 1, mimeHandler: 1, mimeHandlerPrivate: 1, mimeHandlerViewGuestInternal: 1, webstorePrivate: 1, edgeCertVerifierPrivate: 1, socket: 1, sockets: 1, serial: 1, usb: 1, hid: 1, bluetooth: 1, syncFileSystem: 1, mediaGalleries: 1, devtools: 1, fileBrowserHandler: 1, chromeosInfoPrivate: 1 };
  function nsOk(k) { if (NS_NEVER[k]) return false; if (k === 'app' || k === 'csi' || k === 'loadTimes' || k === 'events' || k === 'types') return true; if (k === 'omnibox') return !!MAN.omnibox; return PERMS.indexOf(k) >= 0; }
  api.fileSystem = undefined; api.mimeHandler = undefined; api.mimeHandlerPrivate = undefined;
  // Méthode abrégée ({ func(a) { … } }) → « function func(a) { … } » ; fonctions classiques et fléchées inchangées
  function fnSrc(f) {
   var s = String(f), m = /^\s*(async\s+)?(\*?\s*)([A-Za-z_$][\w$]*)\s*\(/.exec(s);
   if (!m || m[3] === 'function' || (m[3] === 'async' && !m[1])) return s;
   var brace = s.indexOf('{'), arrow = s.indexOf('=>');
   if (arrow >= 0 && (brace < 0 || arrow < brace)) return s;
   return s.replace(/^(\s*)(async\s+)?/, '$1$2function ');
  }
  function errCb(cb, e) { if (typeof cb !== 'function') return; api.runtime.lastError = { message: String(e && e.message || e) }; try { cb(); } finally { api.runtime.lastError = undefined; } }

  // Évènements filtrés (webRequest, webNavigation) : chaque écouteur garde son filtre
  function filtered(name, test, first) {
   var list = [], hooked = false;
   function disp() { var a = arguments, l = list.slice(); for (var i = 0; i < l.length; i++) { try { if (test(l[i].filter, a)) l[i].f.apply(null, a); } catch (e) { console.error('[Plume extension]', e); } } }
   return { addListener: function (f, filter, extra) { if (typeof f !== 'function') return; if (!hooked) { hooked = true; ev(name).addListener(disp); } if (!list.some(function (x) { return x.f === f; })) list.push({ f: f, filter: filter, extra: extra }); if (first) first(filter, extra); },
    removeListener: function (f) { list = list.filter(function (x) { return x.f !== f; }); }, hasListener: function (f) { return list.some(function (x) { return x.f === f; }); }, hasListeners: function () { return list.length > 0; },
    addRules: function () {}, removeRules: function () {}, getRules: function (a, cb) { if (typeof cb === 'function') cb([]); } };
  }
  function patRe(p) {
   if (p === '<all_urls>') return /^(https?|wss?|file|ftp):/;
   var m = /^(\*|https?|wss?|file|ftp|chrome-extension):\/\/([^/]*)(\/.*)?$/.exec(String(p)); if (!m) return null;
   var esc = function (s) { return s.replace(/[.+?^${}()|[\]\\]/g, '\\$&'); };
   var sc = m[1] === '*' ? '(https?|wss?)' : esc(m[1]), h = m[2], hr = h === '*' ? '[^/]*' : h.indexOf('*.') === 0 ? '([^/]*\\.)?' + esc(h.slice(2)) : esc(h), path = m[3] || '/*';
   try { return new RegExp('^' + sc + '://' + hr + '(:\\d+)?' + path.split('*').map(esc).join('.*') + (/\*$/.test(path) ? '' : '([?#].*)?$')); } catch (e) { return null; }
  }
  function urlFilterOk(filters, u) {
   if (!filters || !filters.url || !filters.url.length) return true;
   var x; try { x = new URL(u); } catch (e) { return false; }
   var host = x.hostname, path = x.pathname, q = x.search.replace(/^\?/, ''), full = x.href;
   return filters.url.some(function (f) {
    if (!f) return true;
    if (f.schemes && f.schemes.indexOf(x.protocol.replace(':', '')) < 0) return false;
    if (f.hostEquals != null && host !== f.hostEquals) return false;
    if (f.hostContains != null && ('.' + host).indexOf(f.hostContains) < 0) return false;
    if (f.hostPrefix != null && host.indexOf(f.hostPrefix) !== 0) return false;
    if (f.hostSuffix != null && host.slice(-f.hostSuffix.length) !== f.hostSuffix) return false;
    if (f.pathEquals != null && path !== f.pathEquals) return false;
    if (f.pathContains != null && path.indexOf(f.pathContains) < 0) return false;
    if (f.pathPrefix != null && path.indexOf(f.pathPrefix) !== 0) return false;
    if (f.pathSuffix != null && path.slice(-f.pathSuffix.length) !== f.pathSuffix) return false;
    if (f.queryEquals != null && q !== f.queryEquals) return false;
    if (f.queryContains != null && q.indexOf(f.queryContains) < 0) return false;
    if (f.urlEquals != null && full !== f.urlEquals) return false;
    if (f.urlContains != null && full.indexOf(f.urlContains) < 0) return false;
    if (f.urlPrefix != null && full.indexOf(f.urlPrefix) !== 0) return false;
    if (f.urlSuffix != null && full.slice(-f.urlSuffix.length) !== f.urlSuffix) return false;
    if (f.urlMatches != null) { try { if (!new RegExp(f.urlMatches).test(full)) return false; } catch (e) { return false; } }
    if (f.originAndPathMatches != null) { try { if (!new RegExp(f.originAndPathMatches).test(x.origin + path)) return false; } catch (e) { return false; } }
    if (f.ports && !f.ports.some(function (p) { var port = +(x.port || (x.protocol === 'https:' ? 443 : 80)); return Array.isArray(p) ? port >= p[0] && port <= p[1] : port === p; })) return false;
    return true;
   });
  }

  // ── runtime ──
  var NONATIVE = 'Specified native messaging host not found.';
  api.runtime.sendNativeMessage = function () { return wrap(P.reject(new Error(NONATIVE)), arguments); };
  // Pas d'application native dans Plume : un vrai port, aussitôt fermé avec l'erreur de Chrome (Acrobat s'y abonne au démarrage)
  api.runtime.connectNative = function (app) {
   var nm = 'native.' + Date.now().toString(36) + Math.random().toString(36).slice(2), gone = false;
   var port = { name: String(app || ''), sender: undefined, onMessage: ev(nm + '.msg'), onDisconnect: ev(nm + '.close'), postMessage: function () {}, disconnect: function () { gone = true; } };
   setTimeout(function () { if (gone) return; gone = true; api.runtime.lastError = { message: NONATIVE }; try { fire(ID, nm + '.close', [port]); } finally { api.runtime.lastError = undefined; } }, 0);
   return port;
  };
  api.runtime.requestUpdateCheck = function () { var cb = last(arguments); if (cb) { setTimeout(function () { cb('no_update', {}); }, 0); return; } return P.resolve({ status: 'no_update' }); };
  api.runtime.getContexts = op('runtime.contexts', a0);
  api.runtime.setUninstallURL = op('runtime.uninstallUrl', function (x) { return [x[0] == null ? '' : String(x[0])]; });
  api.runtime.onUserScriptMessage = ev('runtime.onUserScriptMessage'); api.runtime.onUserScriptConnect = ev('runtime.onUserScriptConnect');
  api.runtime.restart = res(undefined); api.runtime.restartAfterDelay = res(undefined); api.runtime.getPackageDirectoryEntry = function () { return wrap(P.reject(new Error('Not supported')), arguments); };
  api.runtime.ContextType = { TAB: 'TAB', POPUP: 'POPUP', BACKGROUND: 'BACKGROUND', OFFSCREEN_DOCUMENT: 'OFFSCREEN_DOCUMENT', SIDE_PANEL: 'SIDE_PANEL', DEVELOPER_TOOLS: 'DEVELOPER_TOOLS' };
  api.runtime.OnInstalledReason = { INSTALL: 'install', UPDATE: 'update', CHROME_UPDATE: 'chrome_update', SHARED_MODULE_UPDATE: 'shared_module_update' };
  api.runtime.PlatformOs = { MAC: 'mac', WIN: 'win', ANDROID: 'android', CROS: 'cros', LINUX: 'linux', OPENBSD: 'openbsd', FUCHSIA: 'fuchsia' };

  // ── storage : getKeys, managed (valeurs par défaut demandées), constantes ──
  ['local', 'sync', 'session'].forEach(function (n) { var s = api.storage[n]; if (!s) return; s.getKeys = function () { return wrap(call(ID, CTX, 'storage.get', [n, null]).then(function (o) { return Object.keys(o || {}); }), arguments); }; });
  api.storage.managed = { get: function (k) { var o = {}; if (k && typeof k === 'object' && !Array.isArray(k)) for (var x in k) o[x] = k[x]; return wrap(P.resolve(o), arguments); }, getKeys: res([]), getBytesInUse: res(0), set: function () { return wrap(P.reject(new Error('This is a read-only store.')), arguments); }, remove: function () { return wrap(P.reject(new Error('This is a read-only store.')), arguments); }, clear: function () { return wrap(P.reject(new Error('This is a read-only store.')), arguments); }, onChanged: ev('storage.managed.onChanged') };
  if (api.storage.sync) { api.storage.sync.QUOTA_BYTES = 102400; api.storage.sync.QUOTA_BYTES_PER_ITEM = 8192; api.storage.sync.MAX_ITEMS = 512; api.storage.sync.MAX_WRITE_OPERATIONS_PER_HOUR = 1800; api.storage.sync.MAX_WRITE_OPERATIONS_PER_MINUTE = 120; }
  api.storage.AccessLevel = { TRUSTED_CONTEXTS: 'TRUSTED_CONTEXTS', TRUSTED_AND_UNTRUSTED_CONTEXTS: 'TRUSTED_AND_UNTRUSTED_CONTEXTS' };

  // ── alarmes : tenues par Plume (survivent à la fermeture de la popup et au redémarrage), données à l'arrière-plan ──
  api.alarms = {
   create: function (name, info) { if (name && typeof name === 'object') { info = name; name = ''; } if (typeof name !== 'string') name = ''; info = info && typeof info === 'object' ? info : {};
    return wrap(call(ID, CTX, 'alarms.create', [name, { when: info.when, delayInMinutes: info.delayInMinutes, periodInMinutes: info.periodInMinutes }]).then(function () { return undefined; }), arguments); },
   get: function (n) { if (typeof n !== 'string') n = ''; return wrap(call(ID, CTX, 'alarms.get', [n]).then(function (v) { return v == null ? undefined : v; }), arguments); },
   getAll: op('alarms.getAll', function () { return []; }),
   clear: function (n) { if (typeof n !== 'string') n = ''; return wrap(call(ID, CTX, 'alarms.clear', [n]), arguments); },
   clearAll: op('alarms.clearAll', function () { return []; }), onAlarm: ev('alarms.onAlarm') };

  // ── menus contextuels : entrées réelles du clic droit de Plume ──
  var menuFns = {};
  ev('contextMenus.onClicked').addListener(function (info, tab) { var f = info && menuFns[info.menuItemId]; if (typeof f === 'function') f(info, tab); });
  function menuProps(props) { var p = {}; for (var k in props) if (typeof props[k] !== 'function') p[k] = props[k]; return p; }
  api.contextMenus = {
   create: function (props, cb) {
    props = props || {}; var id = props.id != null ? props.id : 'plx_' + Date.now().toString(36) + Math.random().toString(36).slice(2, 7), p = menuProps(props);
    p.id = id; p.__auto = props.id == null; if (typeof props.onclick === 'function') menuFns[id] = props.onclick;
    call(ID, CTX, 'menus.create', [p]).then(function () { if (typeof cb === 'function') cb(); }, function (e) { errCb(cb, e); });
    return id;
   },
   update: function (id, props) { props = props || {}; if (typeof props.onclick === 'function') menuFns[id] = props.onclick; return wrap(call(ID, CTX, 'menus.update', [id, menuProps(props)]), arguments); },
   remove: function (id) { delete menuFns[id]; return wrap(call(ID, CTX, 'menus.remove', [id]), arguments); },
   removeAll: function () { menuFns = {}; return wrap(call(ID, CTX, 'menus.removeAll', []), arguments); },
   refresh: res(undefined), onClicked: ev('contextMenus.onClicked'), onShown: ev('contextMenus.onShown'), onHidden: ev('contextMenus.onHidden'),
   ACTION_MENU_TOP_LEVEL_LIMIT: 6,
   ContextType: { ALL: 'all', PAGE: 'page', FRAME: 'frame', SELECTION: 'selection', LINK: 'link', EDITABLE: 'editable', IMAGE: 'image', VIDEO: 'video', AUDIO: 'audio', LAUNCHER: 'launcher', BROWSER_ACTION: 'browser_action', PAGE_ACTION: 'page_action', ACTION: 'action' },
   ItemType: { NORMAL: 'normal', CHECKBOX: 'checkbox', RADIO: 'radio', SEPARATOR: 'separator' } };
  api.menus = api.contextMenus;

  // ── cookies (gestionnaire de cookies du moteur) ──
  api.cookies = { get: op('cookies.get', a0), getAll: op('cookies.getAll', a0), set: op('cookies.set', a0), remove: op('cookies.remove', a0),
   getAllCookieStores: op('cookies.stores', function () { return []; }), getPartitionKey: res({ partitionKey: {} }), onChanged: ev('cookies.onChanged'),
   OnChangedCause: { EVICTED: 'evicted', EXPIRED: 'expired', EXPLICIT: 'explicit', EXPIRED_OVERWRITE: 'expired_overwrite', OVERWRITE: 'overwrite' },
   SameSiteStatus: { NO_RESTRICTION: 'no_restriction', LAX: 'lax', STRICT: 'strict', UNSPECIFIED: 'unspecified' } };

  // ── téléchargements (gestionnaire de Plume) ──
  function dctl(what) { return function () { var a = plain(arguments); return wrap(call(ID, CTX, 'downloads.ctl', [what, a.length ? a[0] : null]), arguments); }; }
  api.downloads = { download: op('downloads.start', a0), search: op('downloads.search', a0), erase: op('downloads.erase', a0),
   pause: dctl('pause'), resume: dctl('resume'), cancel: dctl('cancel'), open: dctl('open'), show: dctl('show'), showDefaultFolder: dctl('folder'), removeFile: dctl('removeFile'),
   acceptDanger: res(undefined), getFileIcon: res(''), setShelfEnabled: res(undefined), setUiOptions: res(undefined), drag: function () {},
   onCreated: ev('downloads.onCreated'), onChanged: ev('downloads.onChanged'), onErased: ev('downloads.onErased'), onDeterminingFilename: ev('downloads.onDeterminingFilename'),
   State: { IN_PROGRESS: 'in_progress', INTERRUPTED: 'interrupted', COMPLETE: 'complete' },
   FilenameConflictAction: { UNIQUIFY: 'uniquify', OVERWRITE: 'overwrite', PROMPT: 'prompt' },
   DangerType: { FILE: 'file', URL: 'url', CONTENT: 'content', UNCOMMON: 'uncommon', HOST: 'host', UNWANTED: 'unwanted', SAFE: 'safe', ACCEPTED: 'accepted' } };

  // ── identity : connexion dans une vraie fenêtre, terminée par l'adresse https://<id>.chromiumapp.org/ ──
  api.identity = { getRedirectURL: function (p) { return 'https://' + ID + '.chromiumapp.org/' + String(p || '').replace(/^\//, ''); },
   launchWebAuthFlow: op('identity.auth', a0),
   getAuthToken: function () { return wrap(P.reject(new Error('OAuth2 not granted or revoked.')), arguments); },
   getAccounts: res([]), getProfileUserInfo: res({ email: '', id: '' }), removeCachedAuthToken: res(undefined), clearAllCachedAuthTokens: res(undefined),
   onSignInChanged: ev('identity.onSignInChanged') };

  // ── action : badge, titre, fenêtre et icône par onglet ──
  function tabOf(d) { return d && typeof d === 'object' && typeof d.tabId === 'number' ? d.tabId : null; }
  function pick(o) { if (!o || typeof o !== 'object') return o; var ks = Object.keys(o).filter(function (k) { return /^\d+$/.test(k); }).sort(function (a, b) { return Math.abs(a - 32) - Math.abs(b - 32); }); return ks.length ? o[ks[0]] : o; }
  function iconOf(d) {
   var img = d && d.imageData, path = d && d.path;
   if (img) {
    var one = img.width && img.data ? img : pick(img);
    try {
     var data = one instanceof ImageData ? one : new ImageData(new Uint8ClampedArray(one.data), one.width, one.height);
     if (typeof OffscreenCanvas === 'function') { var oc = new OffscreenCanvas(data.width, data.height); oc.getContext('2d').putImageData(data, 0, 0);
      return oc.convertToBlob().then(function (b) { return new P(function (ok) { var fr = new FileReader(); fr.onload = function () { ok(fr.result); }; fr.onerror = function () { ok(null); }; fr.readAsDataURL(b); }); }); }
     var cv = document.createElement('canvas'); cv.width = data.width; cv.height = data.height; cv.getContext('2d').putImageData(data, 0, 0); return P.resolve(cv.toDataURL());
    } catch (e) { return P.resolve(null); }
   }
   if (path) { var pth = typeof path === 'string' ? path : pick(path); if (typeof pth !== 'string') return P.resolve(null); return P.resolve(/^(data|https?):/.test(pth) ? pth : url(pth.replace(/^chrome-extension:\/\/[^/]+\//, ''))); }
   return P.resolve(null);
  }
  function aset(what, key) { return function (d) { d = d || {}; return wrap(call(ID, CTX, 'action.set2', [what, d[key] === undefined ? null : d[key], tabOf(d)]), arguments); }; }
  function aget(what) { return function (d) { return wrap(call(ID, CTX, 'action.get2', [what, tabOf(d)]), arguments); }; }
  var A = api.action;
  A.setBadgeText = aset('badge', 'text'); A.setBadgeBackgroundColor = aset('color', 'color'); A.setBadgeTextColor = aset('textcolor', 'color');
  A.setTitle = aset('title', 'title'); A.setPopup = aset('popup', 'popup');
  A.getBadgeText = aget('badge'); A.getBadgeBackgroundColor = aget('color'); A.getBadgeTextColor = aget('textcolor'); A.getTitle = aget('title'); A.getPopup = aget('popup');
  A.setIcon = function (d) { var a = arguments; d = d || {}; return wrap(iconOf(d).then(function (v) { return call(ID, CTX, 'action.set2', ['icon', v, tabOf(d)]); }), a); };
  A.enable = function (t) { return wrap(call(ID, CTX, 'action.set2', ['enabled', true, typeof t === 'number' ? t : null]), arguments); };
  A.disable = function (t) { return wrap(call(ID, CTX, 'action.set2', ['enabled', false, typeof t === 'number' ? t : null]), arguments); };
  A.isEnabled = function (t) { return wrap(call(ID, CTX, 'action.get2', ['enabled', typeof t === 'number' ? t : null]).then(function (v) { return v !== false; }), arguments); };
  A.show = A.enable; A.hide = A.disable; A.onUserSettingsChanged = ev('action.onUserSettingsChanged');

  // ── raccourcis clavier (manifeste « commands ») ──
  api.commands = { getAll: op('commands.all', function () { return []; }), onCommand: ev('commands.onCommand'), onChanged: ev('commands.onChanged') };

  // ── onglets ──
  var T = api.tabs;
  T.query = op('tabs.query2', a0);
  T.create = op('tabs.create2', a0);
  T.update = op('tabs.update2', function (x) { return typeof x[0] === 'number' ? [x[0], x[1] || {}] : [null, x[0] || {}]; });
  T.move = op('tabs.move', function (x) { return [x[0], x[1] || {}]; });
  T.duplicate = op('tabs.duplicate'); T.discard = op('tabs.discard', function (x) { return [x.length ? x[0] : null]; });
  T.goBack = op('tabs.nav', function (x) { return [typeof x[0] === 'number' ? x[0] : null, 'back']; });
  T.goForward = op('tabs.nav', function (x) { return [typeof x[0] === 'number' ? x[0] : null, 'forward']; });
  T.captureVisibleTab = op('tabs.capture', function (x) { for (var i = 0; i < x.length; i++) if (x[i] && typeof x[i] === 'object') return [x[i]]; return [{}]; });
  T.getZoom = op('tabs.zoom', function (x) { return [typeof x[0] === 'number' ? x[0] : null, null]; });
  T.setZoom = op('tabs.zoom', function (x) { return x.length > 1 ? [x[0], x[1]] : [null, x[0]]; });
  T.getZoomSettings = res({ mode: 'automatic', scope: 'per-origin', defaultZoomFactor: 1 }); T.setZoomSettings = res(undefined);
  T.group = op('tabs.group', a0); T.ungroup = res(undefined); T.highlight = op('tabs.highlight', a0);
  T.getSelected = function () { var a = plain(arguments); return wrap(call(ID, CTX, 'tabs.query2', [{ active: true }]).then(function (l) { return l && l[0]; }), arguments); };
  T.getAllInWindow = function () { return wrap(call(ID, CTX, 'tabs.query2', [{}]), arguments); };
  T.sendMessage = function () { var a = plain(arguments); return wrap(call(ID, CTX, 'tabs.sendMessage', [a[0], a[1], a.length > 2 && a[2] && typeof a[2] === 'object' ? a[2] : null]), arguments); };
  T.executeScript = function () { var a = plain(arguments), id = typeof a[0] === 'number' ? a[0] : null, d = (id === null ? a[0] : a[1]) || {};
   return wrap(call(ID, CTX, 'scripting.exec2', [{ tabId: id, allFrames: !!d.allFrames, frameIds: typeof d.frameId === 'number' ? [d.frameId] : null }, null, [], d.file ? [d.file] : [], 'ISOLATED', true, d.code ? String(d.code) : null])
    .then(function (x) { return (x || []).map(function (y) { return y.result; }); }), arguments); };
  T.onMoved = ev('tabs.onMoved'); T.onDetached = ev('tabs.onDetached'); T.onAttached = ev('tabs.onAttached'); T.onZoomChange = ev('tabs.onZoomChange');
  T.TAB_INDEX_NONE = -1; T.MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND = 2;
  T.TabStatus = { UNLOADED: 'unloaded', LOADING: 'loading', COMPLETE: 'complete' }; T.WindowType = { NORMAL: 'normal', POPUP: 'popup', PANEL: 'panel', APP: 'app', DEVTOOLS: 'devtools' };
  T.MutedInfoReason = { USER: 'user', CAPTURE: 'capture', EXTENSION: 'extension' }; T.ZoomSettingsMode = { AUTOMATIC: 'automatic', MANUAL: 'manual', DISABLED: 'disabled' };
  api.tabGroups = { get: res(undefined), query: res([]), update: res(undefined), move: res(undefined), onCreated: ev('tabGroups.onCreated'), onUpdated: ev('tabGroups.onUpdated'), onRemoved: ev('tabGroups.onRemoved'), onMoved: ev('tabGroups.onMoved'), TAB_GROUP_ID_NONE: -1 };

  // ── fenêtres (une fenêtre Plume ; windows.create ouvre ses pages dans des onglets, chacun vu comme une fenêtre à part) ──
  var W = api.windows;
  function wopt(x) { for (var i = 0; i < x.length; i++) if (x[i] && typeof x[i] === 'object') return x[i]; return {}; }
  W.getCurrent = op('windows.get', function (x) { return [null, wopt(x)]; }); W.getLastFocused = W.getCurrent;
  W.get = op('windows.get', function (x) { return [typeof x[0] === 'number' ? x[0] : null, wopt(x.slice(1))]; });
  W.getAll = op('windows.getAll', function (x) { return [wopt(x)]; });
  W.create = op('windows.create', a0); W.update = op('windows.update', function (x) { return [x[0], x[1] || {}]; }); W.remove = op('windows.remove');
  W.onBoundsChanged = ev('windows.onBoundsChanged');
  W.WindowType = { NORMAL: 'normal', POPUP: 'popup', PANEL: 'panel', APP: 'app', DEVTOOLS: 'devtools' }; W.CreateType = { NORMAL: 'normal', POPUP: 'popup', PANEL: 'panel' };
  W.WindowState = { NORMAL: 'normal', MINIMIZED: 'minimized', MAXIMIZED: 'maximized', FULLSCREEN: 'fullscreen', LOCKED_FULLSCREEN: 'locked_fullscreen' };

  // ── scripting : cadres (frameIds, allFrames), monde, fonction + arguments ou fichiers ──
  var S = api.scripting;
  S.executeScript = function () { var a = plain(arguments), d = a[0] || {}, t = d.target || {}, f = d.func || d['function'];
   return wrap(call(ID, CTX, 'scripting.exec2', [{ tabId: t.tabId, allFrames: !!t.allFrames, frameIds: Array.isArray(t.frameIds) ? t.frameIds : null, documentIds: Array.isArray(t.documentIds) ? t.documentIds : null },
    f ? fnSrc(f) : null, d.args || [], d.files || [], d.world === 'MAIN' ? 'MAIN' : 'ISOLATED', !!d.injectImmediately, null]), arguments); };

  // ── userScripts (comme dans Chrome quand l'utilisateur les autorise) ──
  function usTarget(t) { t = t || {}; return { tabId: t.tabId, allFrames: !!t.allFrames, frameIds: Array.isArray(t.frameIds) ? t.frameIds : null, documentIds: Array.isArray(t.documentIds) ? t.documentIds : null }; }
  api.userScripts = {
   register: op('userScripts.register', function (x) { return [x[0] || []]; }), update: op('userScripts.update', function (x) { return [x[0] || []]; }),
   unregister: op('userScripts.unregister', function (x) { return [x[0] || null]; }), getScripts: op('userScripts.get', function (x) { return [x[0] || null]; }),
   configureWorld: res(undefined), resetWorldConfiguration: res(undefined), getWorldConfigurations: res([]),
   execute: function () { var a = plain(arguments), d = a[0] || {}, js = Array.isArray(d.js) ? d.js : [];
    var files = js.filter(function (j) { return j && j.file; }).map(function (j) { return j.file; }), code = js.filter(function (j) { return j && j.code; }).map(function (j) { return String(j.code); }).join('\n;\n');
    return wrap(call(ID, CTX, 'scripting.exec2', [usTarget(d.target), null, [], files, d.world === 'MAIN' ? 'MAIN' : 'ISOLATED', !!d.injectImmediately, code || null]), arguments); },
   ExecutionWorld: { MAIN: 'MAIN', USER_SCRIPT: 'USER_SCRIPT' } };

  // ── webNavigation (évènements des cadres, lus par Plume dans le moteur) ──
  var navTest = function (filter, a) { return urlFilterOk(filter, a[0] && a[0].url); };
  api.webNavigation = { getFrame: op('webNavigation.getFrame', a0), getAllFrames: op('webNavigation.getAllFrames', a0), TransitionType: { LINK: 'link', TYPED: 'typed', AUTO_BOOKMARK: 'auto_bookmark', AUTO_SUBFRAME: 'auto_subframe', MANUAL_SUBFRAME: 'manual_subframe', GENERATED: 'generated', START_PAGE: 'start_page', FORM_SUBMIT: 'form_submit', RELOAD: 'reload', KEYWORD: 'keyword', KEYWORD_GENERATED: 'keyword_generated' } };
  ['onBeforeNavigate', 'onCommitted', 'onDOMContentLoaded', 'onCompleted', 'onErrorOccurred', 'onCreatedNavigationTarget', 'onReferenceFragmentUpdated', 'onTabReplaced', 'onHistoryStateUpdated']
   .forEach(function (n) { api.webNavigation[n] = filtered('webNavigation.' + n, navTest); });

  // ── webRequest (observation des requêtes de pages et de cadres ; pas de blocage) ──
  var reqTest = function (filter, a) {
   var d = a[0] || {}; if (!filter) return true;
   if (filter.types && filter.types.length && filter.types.indexOf(d.type) < 0) return false;
   if (typeof filter.tabId === 'number' && filter.tabId !== d.tabId) return false;
   if (filter.urls && filter.urls.length && !filter.urls.some(function (p) { var r = patRe(p); return r && r.test(d.url); })) return false;
   return true;
  };
  api.webRequest = { handlerBehaviorChanged: res(undefined), MAX_HANDLER_BEHAVIOR_CHANGED_CALLS_PER_10_MINUTES: 20,
   ResourceType: { MAIN_FRAME: 'main_frame', SUB_FRAME: 'sub_frame', STYLESHEET: 'stylesheet', SCRIPT: 'script', IMAGE: 'image', FONT: 'font', OBJECT: 'object', XMLHTTPREQUEST: 'xmlhttprequest', PING: 'ping', CSP_REPORT: 'csp_report', MEDIA: 'media', WEBSOCKET: 'websocket', WEBTRANSPORT: 'webtransport', WEBBUNDLE: 'webbundle', OTHER: 'other' },
   OnBeforeRequestOptions: { BLOCKING: 'blocking', REQUEST_BODY: 'requestBody', EXTRA_HEADERS: 'extraHeaders' }, OnHeadersReceivedOptions: { BLOCKING: 'blocking', RESPONSE_HEADERS: 'responseHeaders', EXTRA_HEADERS: 'extraHeaders' },
   OnBeforeSendHeadersOptions: { REQUEST_HEADERS: 'requestHeaders', BLOCKING: 'blocking', EXTRA_HEADERS: 'extraHeaders' } };
  ['onBeforeRequest', 'onBeforeSendHeaders', 'onSendHeaders', 'onHeadersReceived', 'onAuthRequired', 'onResponseStarted', 'onBeforeRedirect', 'onCompleted', 'onErrorOccurred', 'onActionIgnored']
   .forEach(function (n) { api.webRequest[n] = filtered('webRequest.' + n, reqTest, function (filter) { if (CTX === 'bg') call(ID, CTX, 'webRequest.listen', [n, filter && filter.types && filter.types.length ? filter.types : null]).catch(function () {}); }); });

  // ── panneau latéral ──
  api.sidePanel.setOptions = function (o) { o = o || {}; return wrap(call(ID, CTX, 'sidePanel.set2', [o.path === undefined ? null : o.path, typeof o.tabId === 'number' ? o.tabId : null, o.enabled === undefined ? null : !!o.enabled]), arguments); };
  api.sidePanel.getOptions = op('sidePanel.get', function (x) { return [x[0] && typeof x[0].tabId === 'number' ? x[0].tabId : null]; });
  api.sidePanel.setPanelBehavior = function (o) { return wrap(call(ID, CTX, 'sidePanel.behavior', [!!(o && o.openPanelOnActionClick)]), arguments); };
  api.sidePanel.getPanelBehavior = op('sidePanel.getBehavior', function () { return []; });
  api.sidePanel.close = op('sidePanel.close', function () { return []; });
  api.sidePanel.onOpened = ev('sidePanel.onOpened'); api.sidePanel.onClosed = ev('sidePanel.onClosed');
  api.sidePanel.Side = { LEFT: 'left', RIGHT: 'right' };
""";
}
