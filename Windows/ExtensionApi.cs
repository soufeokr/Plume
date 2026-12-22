namespace Plume;

/// <summary>
/// API chrome.* écrite pour Plume, partagée par toutes les parties d'une extension : scripts de page,
/// arrière-plan (service worker ou page d'arrière-plan), fenêtre d'action (popup) et page d'options.
/// Les appels qui demandent le navigateur (stockage, messages, onglets…) passent par le pont de CefSharp
/// (CefSharp.PostMessage) jusqu'à ExtensionHost, qui répond par une fonction au nom secret.
/// Tout ce que Plume ne sait pas faire existe quand même (fonctions qui ne font rien, évènements muets) :
/// une extension ne plante pas sur une fonction absente.
/// </summary>
public static partial class ExtensionApi
{
    /// <summary>Le code de l'API, prêt à être injecté (jeton et nom du répartiteur de cette session).</summary>
    public static string For() => Core.Replace("/*__PLX_MORE__*/", More).Replace("__TOKEN__", ExtensionHost.Token).Replace("__DISPATCH__", ExtensionHost.DispatchName);

    /// <summary>
    /// Fonction __plx.api(id, ctx, base, msgs, manifest) et répartiteur. Le jeton remplace __TOKEN__ et le nom
    /// du répartiteur __DISPATCH__ (voir For).
    /// Le texte est enveloppé dans une fonction : rien n'est exposé à la page à part le dispatcher, au nom secret.
    /// </summary>
    public const string Core = """
var __plx = (function(){
 var TOKEN = "__TOKEN__", DNAME = '__pxd___DISPATCH__';
 var CLOSED = 'The message port closed before a response was received.';
 var CS = window.CefSharp || window.cefSharp;
 // Monde isolé (scripts de contenu) : liaison secrète du moteur, invisible pour la page ; sinon le pont de CefSharp
 var IP = typeof __plxIsoPost === 'function' ? __plxIsoPost : null;
 var post = IP ? function (s) { IP(s); } : (CS && (CS.PostMessage || CS.postMessage) ? (CS.PostMessage || CS.postMessage).bind(CS) : null);
 var stringify = JSON.stringify, parse = JSON.parse, P = Promise;
 var reg = {}, pending = {}, seq = Math.floor(Math.random() * 1e9);
 function call(ext, ctx, op, args) {
  return new P(function (ok, ko) {
   if (!post) { ko(new Error('Plume : pont des extensions indisponible')); return; }
   var id = ++seq; pending[id] = [ok, ko];
   // Enveloppe écrite à la main : aucun objet portant le jeton ne passe par JSON.stringify (qu'une page pourrait détourner)
   try { post('{"p":"plx","t":"' + TOKEN + '","ext":' + stringify(String(ext)) + ',"ctx":' + stringify(String(ctx)) + ',"op":' + stringify(String(op)) + ',"a":' + stringify(args) + ',"cb":' + id + '}'); }
   catch (e) { delete pending[id]; ko(e); }
   // Envois auxquels Plume ne répond jamais : ne pas garder leur promesse (elles s'accumulaient en mémoire, une par message)
   if (op === 'reply' || op === 'port.post' || op === 'port.close' || op === 'port.accept') { delete pending[id]; ok(); }
  });
 }
 // Envoi sans réponse attendue (réponses de webRequest bloquant : traitées par Plume sans passer par l'interface)
 function raw(ext, ctx, op, args) {
  if (!post) return;
  try { post('{"p":"plx","t":"' + TOKEN + '","ext":' + stringify(String(ext)) + ',"ctx":' + stringify(String(ctx)) + ',"op":"' + op + '","a":' + stringify(args) + ',"cb":0}'); } catch (e) {}
 }
 function R(ext) { return reg[ext] || (reg[ext] = { ev: {}, ports: {}, wr: {}, wrs: {}, ctx: 'content' }); }
 // chrome.webRequest : Plume envoie la requête (détails) avec la liste des écouteurs concernés ;
 // phase de la requête = onBeforeRequest, puis onBeforeSendHeaders (en-têtes modifiables), puis onSendHeaders, en un seul aller-retour
 function hcopy(a) { return Array.isArray(a) ? a.map(function (h) { return { name: h && h.name, value: h && h.value }; }) : []; }
 function wrCall(f, d) { try { return f(d); } catch (e) { console.error('[Plume webRequest]', e); return null; } }
 function wrDeliver(o) {
  var r = R(o.ext), wr = r.wr, d = o.d || {}, out = null, i, v, f;
  if (o.t === 'e') { var l = o.l || []; for (i = 0; i < l.length; i++) { f = wr[l[i]]; if (f) wrCall(f, Object.assign({}, d)); } return; }
  var b = o.b || [];
  for (i = 0; i < b.length && !out; i++) {
   f = wr[b[i]]; if (!f) continue;
   v = wrCall(f, Object.assign({}, d));
   if (v && typeof v === 'object') { if (v.cancel === true) out = { cancel: true }; else if (typeof v.redirectUrl === 'string' && v.redirectUrl) out = { redirectUrl: v.redirectUrl }; }
  }
  if (!out) {
   var h = o.h || [], changed = false, s = o.s || [], n = o.n || [];
   for (i = 0; i < s.length && !out; i++) {
    f = wr[s[i]]; if (!f) continue;
    v = wrCall(f, Object.assign({}, d, { requestHeaders: hcopy(h) }));
    if (v && typeof v === 'object') { if (v.cancel === true) out = { cancel: true }; else if (Array.isArray(v.requestHeaders)) { h = v.requestHeaders; changed = true; } }
   }
   if (!out) {
    for (i = 0; i < n.length; i++) { f = wr[n[i]]; if (f) wrCall(f, Object.assign({}, d, { requestHeaders: hcopy(h) })); }
    if (changed) out = { requestHeaders: hcopy(h) };
   }
  }
  if (o.id) raw(o.ext, r.ctx, 'wr.r', [o.id, out]);
 }
 function fire(ext, name, args) {
  var l = (R(ext).ev[name] || []).slice();
  for (var i = 0; i < l.length; i++) { try { l[i].apply(null, args); } catch (e) { console.error('[Plume extension]', e); } }
 }
 function makePort(ext, ctx, id, name, sender) {
  var r = R(ext), p = { name: name || '', sender: sender, _id: id,
   postMessage: function (m) { if (p._closed) throw new Error('Attempting to use a disconnected port object'); call(ext, ctx, 'port.post', [id, m === undefined ? null : m]); },
   disconnect: function () { if (p._closed) return; p._closed = true; delete r.ports[id]; call(ext, ctx, 'port.close', [id]); } };
  p.onMessage = evt(ext, 'port.' + id + '.msg'); p.onDisconnect = evt(ext, 'port.' + id + '.close');
  r.ports[id] = p; return p;
 }
 function evt(ext, name) {
  var r = R(ext);
  function l() { return r.ev[name] || (r.ev[name] = []); }
  return { addListener: function (f) { if (l().indexOf(f) < 0) l().push(f); }, removeListener: function (f) { var a = l(), i = a.indexOf(f); if (i >= 0) a.splice(i, 1); },
   hasListener: function (f) { return l().indexOf(f) >= 0; }, hasListeners: function () { return l().length > 0; },
   addRules: function () {}, removeRules: function () {}, getRules: function (a, cb) { if (typeof cb === 'function') cb([]); } };
 }
 // Écouteurs de chrome.storage.onChanged : Plume n'envoie les changements (parfois volumineux) qu'aux parties qui écoutent
 function evtWatched(ext, name) {
  var e = evt(ext, name), add = e.addListener, r = R(ext);
  e.addListener = function (f) { add(f); if (!r.sw) { r.sw = 1; call(ext, r.ctx, 'storage.watch', []).catch(function () {}); } };
  return e;
 }
 function deliver(o) {
  try {
   if (o.k === 'res') { var p = pending[o.cb]; if (!p) return; delete pending[o.cb];
    // Personne n'a répondu (Chrome : rappel sans valeur avec lastError, promesse résolue sans valeur ; voir wrap)
    if (o.noResponse) { var nr = new Error(CLOSED); nr.plxNoResponse = true; p[1](nr); } else if (o.error) p[1](new Error(o.error)); else p[0](o.value); return; }
   var r = R(o.ext);
   if (o.k === 'msg') {
    var done = false, async = false;
    var respond = function (v) { if (done) return; done = true; call(o.ext, r.ctx, 'reply', [o.reply, v === undefined ? null : v, false]); };
    var ls = (r.ev[o.external ? 'runtime.onMessageExternal' : o.us ? 'runtime.onUserScriptMessage' : 'runtime.onMessage'] || []).slice();
    // Aucun écouteur ici : ce contexte ne compte pas comme destinataire (s'il n'y en a aucun : « Could not establish connection »)
    if (!ls.length) { call(o.ext, r.ctx, 'reply', [o.reply, null, true, true]); return; }
    for (var i = 0; i < ls.length; i++) {
     try {
      var res = ls[i](o.msg, o.sender, respond);
      if (res === true) async = true;
      // Écouteur qui renvoie une promesse (webextension-polyfill, extensions écrites pour Firefox) : sa valeur est la réponse
      else if (res && typeof res.then === 'function') { async = true; res.then(function (v) { respond(v); }, function () { respond(); }); }
     }
     catch (e) { console.error('[Plume extension]', e); }
    }
    if (!async && !done) { done = true; call(o.ext, r.ctx, 'reply', [o.reply, null, true]); }
    return;
   }
   if (o.k === 'port.open') {
    var evn = o.external ? 'runtime.onConnectExternal' : o.us ? 'runtime.onUserScriptConnect' : 'runtime.onConnect';
    // Personne n'écoute ici : l'autre côté l'apprend (onDisconnect avec lastError si aucun contexte n'écoute)
    if (!(r.ev[evn] || []).length) { call(o.ext, r.ctx, 'port.close', [o.port, 'nolistener']); return; }
    var port = makePort(o.ext, r.ctx, o.port, o.name, o.sender); fire(o.ext, evn, [port]);
    // Port accepté : les messages envoyés entre-temps par l'autre côté arrivent maintenant
    if (!port._closed) call(o.ext, r.ctx, 'port.accept', [o.port]).catch(function () {}); return; }
   if (o.k === 'port.msg') { var pt = r.ports[o.port]; if (pt) fire(o.ext, 'port.' + o.port + '.msg', [o.msg, pt]); return; }
   if (o.k === 'port.close') { var pc = r.ports[o.port]; if (pc) { delete r.ports[o.port]; pc._closed = true;
    if (o.error && r.le) r.le(o.error, function () { fire(o.ext, 'port.' + o.port + '.close', [pc]); }); else fire(o.ext, 'port.' + o.port + '.close', [pc]); } return; }
   if (o.k === 'event') { fire(o.ext, o.name, o.args || []); return; }
   if (o.k === 'wr') { wrDeliver(o); return; }
   // Mise en veille de l'arrière-plan : évènements écoutés et occupation (requêtes filtrées, WebSocket ouvert)
   if (o.k === 'sleepq') {
    var on = Object.keys(r.ev).filter(function (n) { return r.ev[n].length && n.indexOf('port.') !== 0; });
    var busy = Object.keys(r.wr).length ? 'filtrage du réseau (webRequest)' : (r.ws || []).some(function (s) { return s.readyState < 2; }) ? 'connexion ouverte (WebSocket)' : '';
    raw(o.ext, r.ctx, 'bg.sleep', [on, busy]); return;
   }
  } catch (e) { console.error('[Plume extension]', e); }
 }
 // Un seul répartiteur par page (nom secret, sans le jeton) ; un second exemplaire de l'API (scripting.executeScript)
 // s'y inscrit en prouvant qu'il connaît le jeton : une page web ne peut ni l'imiter ni écouter les réponses.
 var existing = window[DNAME];
 if (typeof existing === 'function') existing({ k: '__reg', t: TOKEN, fn: deliver });
 else {
  var extra = [];
  Object.defineProperty(window, DNAME, { value: function (s) {
   var o = typeof s === 'string' ? parse(s) : s;
   if (o && o.k === '__reg') { if (o.t === TOKEN && typeof o.fn === 'function') extra.push(o.fn); return; }
   // Lot d'évènements (webRequest) : livrés dans l'ordre
   var list = Array.isArray(o) ? o : [o];
   for (var j = 0; j < list.length; j++) { deliver(list[j]); for (var i = 0; i < extra.length; i++) { try { extra[i](list[j]); } catch (e) {} } }
  }, enumerable: false, configurable: false, writable: false });
 }

 function api(ID, CTX, BASE, MSGS, MAN, OPT) {
  var r = R(ID); r.ctx = CTX;
  var api = {};
  function last(args) { for (var i = args.length - 1; i >= 0; i--) if (typeof args[i] === 'function') return args[i]; return null; }
  function plain(args) { return [].slice.call(args).filter(function (x) { return typeof x !== 'function'; }); }
  // Comme Chrome : avec un rappel, rien n'est renvoyé et l'erreur passe par runtime.lastError (effacé après le rappel) ;
  // sans rappel, une promesse. « Personne n'a répondu » : erreur pour le rappel, promesse résolue sans valeur.
  function withError(msg, f) { api.runtime.lastError = { message: msg }; try { f(); } finally { api.runtime.lastError = undefined; } }
  r.le = withError;
  function wrap(p, args) {
   var cb = last(args);
   if (cb) { p.then(function (v) { cb(v); }, function (e) { withError(String(e && e.message || e), function () { cb(); }); }); return; }
   return p.then(null, function (e) { if (e && e.plxNoResponse) return undefined; throw e; });
  }
  function op(name, map) { return function () { var a = plain(arguments); return wrap(call(ID, CTX, name, map ? map(a) : a), arguments); }; }
  function res(v) { return function () { return wrap(P.resolve(typeof v === 'function' ? v.apply(null, arguments) : v), arguments); }; }
  function ev(name) { return evt(ID, name); }
  // Noms que lisent les outils (webpack, JSON, Promise…) pour reconnaître un objet : jamais une fonction muette.
  // Sinon `import browser from 'webextension-polyfill'` (webpack : m.__esModule ? m.default : m) recevait un faux
  // chrome où storage.session.get(), runtime.connect()… ne font rien et renvoient undefined (Proton Pass).
  function probe(k) { return typeof k === 'symbol' || k === 'then' || k === 'default' || k === '__esModule' || k === 'toJSON' || k === 'constructor' || k === 'prototype'; }
  function stub(path) {
   return new Proxy(function () {}, {
    // Lue comme un nombre ou un texte (constante inconnue : « X.MAX - 1 », `${X}`) : NaN ou '' plutôt qu'une erreur
    get: function (t, k) { if (k === Symbol.toPrimitive) return function (hint) { return hint === 'number' ? NaN : ''; };
     if (probe(k)) return undefined; if (/^on[A-Z]/.test(k)) return ev(path + '.' + k); return stub(path + '.' + k); },
    apply: function (t, self, args) { var cb = last(args); if (cb) setTimeout(function () { cb(); }, 0); return P.resolve(); }
   });
  }
  function area(n) {
   var a = { get: op('storage.get', function (x) { return [n, x.length ? x[0] : null]; }), set: op('storage.set', function (x) { return [n, x[0] || {}]; }),
    remove: op('storage.remove', function (x) { return [n, x[0]]; }), clear: op('storage.clear', function () { return [n]; }),
    getBytesInUse: op('storage.bytes', function (x) { return [n, x.length ? x[0] : null]; }), setAccessLevel: res(undefined), onChanged: evtWatched(ID, 'storage.' + n + '.onChanged'),
    QUOTA_BYTES: n === 'sync' ? 102400 : 10485760 };
   if (n === 'sync') { a.QUOTA_BYTES_PER_ITEM = 8192; a.MAX_ITEMS = 512; a.MAX_WRITE_OPERATIONS_PER_HOUR = 1800; a.MAX_WRITE_OPERATIONS_PER_MINUTE = 120; a.MAX_SUSTAINED_WRITE_OPERATIONS_PER_MINUTE = 1000000; }
   return a;
  }
  var url = function (p) { return BASE + String(p || '').replace(/^\//, ''); };
  // tabs.sendMessage(tabId, message, [{ frameId, documentId }], [rappel])
  var tabMsg = function () { var a = plain(arguments), o = a[2] && typeof a[2] === 'object' ? a[2] : {}; return wrap(call(ID, CTX, 'tabs.sendMessage', [a[0], a[1] === undefined ? null : a[1], typeof o.frameId === 'number' ? o.frameId : null, typeof o.documentId === 'string' ? o.documentId : null]), arguments); };
  var exec = function () { var a = plain(arguments), d = a[0] || {}; return wrap(call(ID, CTX, 'scripting.exec', [d.target && d.target.tabId, d.func ? String(d.func) : null, d.args || [], d.files || [], !!(d.target && d.target.allFrames), d.world === 'MAIN' ? 'MAIN' : 'ISOLATED']), arguments); };
  // tabs.executeScript (MV2) : code ou fichier, dans le monde isolé de l'extension, cadre choisi (frameId) ou tous (allFrames) ;
  // renvoie la valeur de la dernière expression de chaque cadre, comme Chrome
  function tdet(a) { var id = typeof a[0] === 'number' ? a[0] : null, d = (id === null ? a[0] : a[1]) || {}; return [id, d]; }
  var exec2 = function () { var t = tdet(plain(arguments)), d = t[1]; return wrap(call(ID, CTX, 'tabs.exec', [t[0], d.code != null ? String(d.code) : null, d.file ? String(d.file) : null, !!d.allFrames, typeof d.frameId === 'number' ? d.frameId : null, d.runAt || 'document_idle', !!d.matchAboutBlank]), arguments); };
  var css = function () { var a = plain(arguments), d = a[0] || {}; return wrap(call(ID, CTX, 'scripting.css', [d.target && d.target.tabId, d.css || null, d.files || []]), arguments); };
  var uncss = function () { var a = plain(arguments), d = a[0] || {}; return wrap(call(ID, CTX, 'scripting.uncss', [d.target && d.target.tabId, d.css || null, d.files || []]), arguments); };
  function cssOp(remove) { return function () { var t = tdet(plain(arguments)), d = t[1]; return wrap(call(ID, CTX, 'tabs.css', [t[0], d.code != null ? String(d.code) : null, d.file ? String(d.file) : null, !!d.allFrames, typeof d.frameId === 'number' ? d.frameId : null, remove, !!d.matchAboutBlank]).then(function () {}), arguments); }; }
  var uncss2 = cssOp(true);
  // chrome.declarativeNetRequest : règles réseau appliquées par Plume aux onglets (voir DeclarativeNetRequest.cs)
  function dnrOp(name) { return op('dnr.' + name, function (x) { return [x.length && x[0] != null ? x[0] : null]; }); }
  var dnr = {
   updateEnabledRulesets: dnrOp('updateEnabledRulesets'), getEnabledRulesets: dnrOp('getEnabledRulesets'),
   updateDynamicRules: dnrOp('updateDynamicRules'), getDynamicRules: dnrOp('getDynamicRules'),
   updateSessionRules: dnrOp('updateSessionRules'), getSessionRules: dnrOp('getSessionRules'),
   updateStaticRules: dnrOp('updateStaticRules'), getDisabledRuleIds: dnrOp('getDisabledRuleIds'),
   getAvailableStaticRuleCount: dnrOp('getAvailableStaticRuleCount'), isRegexSupported: dnrOp('isRegexSupported'),
   testMatchOutcome: dnrOp('testMatchOutcome'), getMatchedRules: dnrOp('getMatchedRules'), setExtensionActionOptions: dnrOp('setExtensionActionOptions'),
   onRuleMatchedDebug: ev('declarativeNetRequest.onRuleMatchedDebug'),
   MAX_NUMBER_OF_STATIC_RULESETS: 100, MAX_NUMBER_OF_ENABLED_STATIC_RULESETS: 50, GUARANTEED_MINIMUM_STATIC_RULES: 30000,
   MAX_NUMBER_OF_DYNAMIC_RULES: 30000, MAX_NUMBER_OF_UNSAFE_DYNAMIC_RULES: 5000, MAX_NUMBER_OF_SESSION_RULES: 5000,
   MAX_NUMBER_OF_UNSAFE_SESSION_RULES: 5000, MAX_NUMBER_OF_DYNAMIC_AND_SESSION_RULES: 5000, MAX_NUMBER_OF_REGEX_RULES: 1000,
   MAX_GETMATCHEDRULES_CALLS_PER_INTERVAL: 20, GETMATCHEDRULES_QUOTA_INTERVAL: 10, DYNAMIC_RULESET_ID: '_dynamic', SESSION_RULESET_ID: '_session',
   RuleActionType: { BLOCK: 'block', REDIRECT: 'redirect', ALLOW: 'allow', UPGRADE_SCHEME: 'upgradeScheme', MODIFY_HEADERS: 'modifyHeaders', ALLOW_ALL_REQUESTS: 'allowAllRequests' },
   ResourceType: { MAIN_FRAME: 'main_frame', SUB_FRAME: 'sub_frame', STYLESHEET: 'stylesheet', SCRIPT: 'script', IMAGE: 'image', FONT: 'font', OBJECT: 'object', XMLHTTPREQUEST: 'xmlhttprequest', PING: 'ping', CSP_REPORT: 'csp_report', MEDIA: 'media', WEBSOCKET: 'websocket', WEBTRANSPORT: 'webtransport', WEBBUNDLE: 'webbundle', OTHER: 'other' },
   RequestMethod: { CONNECT: 'connect', DELETE: 'delete', GET: 'get', HEAD: 'head', OPTIONS: 'options', PATCH: 'patch', POST: 'post', PUT: 'put', OTHER: 'other' },
   DomainType: { FIRST_PARTY: 'firstParty', THIRD_PARTY: 'thirdParty' },
   HeaderOperation: { APPEND: 'append', SET: 'set', REMOVE: 'remove' },
   UnsupportedRegexReason: { SYNTAX_ERROR: 'syntaxError', MEMORY_LIMIT_EXCEEDED: 'memoryLimitExceeded' }
  };
  var css2 = cssOp(false);
  // chrome.contextMenus : entrées ajoutées au menu clic droit des pages par Plume ; un clic arrive par contextMenus.onClicked
  var menuClicks = {}, menuHooked = false, menuSeq = 0;
  function menuHook() { if (menuHooked) return; menuHooked = true; ev('contextMenus.onClicked').addListener(function (info, tab) { var f = menuClicks[info && info.menuItemId]; if (typeof f === 'function') { try { f(info, tab); } catch (e) { console.error('[Plume extension]', e); } } }); }
  function menuProps(p) { var o = {}; ['id', 'title', 'type', 'contexts', 'documentUrlPatterns', 'targetUrlPatterns', 'parentId', 'enabled', 'visible', 'checked'].forEach(function (k) { if (p && p[k] !== undefined) o[k] = p[k]; }); return o; }
  function menuDone(p, cb) { p.then(function () { if (typeof cb === 'function') cb(); }, function (e) { api.runtime.lastError = { message: String(e && e.message || e) }; try { if (typeof cb === 'function') cb(); } finally { api.runtime.lastError = undefined; } }); }
  var contextMenus = {
   create: function (p, cb) { p = p || {}; var id = p.id != null ? p.id : ++menuSeq; if (typeof p.onclick === 'function') { menuClicks[id] = p.onclick; menuHook(); } var o = menuProps(p); o.id = id; menuDone(call(ID, CTX, 'menus.create', [o]), cb); return id; },
   update: function (id, p) { if (p && typeof p.onclick === 'function') { menuClicks[id] = p.onclick; menuHook(); } return wrap(call(ID, CTX, 'menus.update', [id, menuProps(p)]), arguments); },
   remove: function (id) { delete menuClicks[id]; return wrap(call(ID, CTX, 'menus.remove', [id]), arguments); },
   removeAll: function () { menuClicks = {}; return wrap(call(ID, CTX, 'menus.removeAll', []), arguments); },
   onClicked: ev('contextMenus.onClicked'), ACTION_MENU_TOP_LEVEL_LIMIT: 6,
   ContextType: { ALL: 'all', PAGE: 'page', FRAME: 'frame', SELECTION: 'selection', LINK: 'link', EDITABLE: 'editable', IMAGE: 'image', VIDEO: 'video', AUDIO: 'audio', LAUNCHER: 'launcher', BROWSER_ACTION: 'browser_action', PAGE_ACTION: 'page_action', ACTION: 'action' },
   ItemType: { NORMAL: 'normal', CHECKBOX: 'checkbox', RADIO: 'radio', SEPARATOR: 'separator' }
  };
  // chrome.webRequest : écouteurs inscrits chez Plume avec leur filtre (adresses, types, onglet) ; les requêtes des onglets
  // leur parviennent depuis le moteur réseau, et les réponses bloquantes (annuler, rediriger, en-têtes) y sont appliquées
  var wrSeq = 0, wrPre = CTX + '-' + Math.random().toString(36).slice(2, 8) + '-';
  function wrEv(name) {
   var list = [];
   function find(f) { for (var i = 0; i < list.length; i++) if (list[i].f === f) return i; return -1; }
   return {
    addListener: function (f, filter, spec) {
     if (typeof f !== 'function' || find(f) >= 0) return;
     var lid = wrPre + (++wrSeq); list.push({ f: f, lid: lid }); r.wr[lid] = f; r.wrs[lid] = Array.isArray(spec) ? spec.slice() : [];
     call(ID, CTX, 'webRequest.add', [name, lid, filter && typeof filter === 'object' ? filter : {}, Array.isArray(spec) ? spec : []]).catch(function (e) { console.warn('[Plume webRequest]', e && e.message || e); });
    },
    removeListener: function (f) { var i = find(f); if (i < 0) return; var lid = list[i].lid; list.splice(i, 1); delete r.wr[lid]; delete r.wrs[lid]; call(ID, CTX, 'webRequest.remove', [lid]).catch(function () {}); },
    hasListener: function (f) { return find(f) >= 0; }, hasListeners: function () { return list.length > 0; },
    addRules: function () {}, removeRules: function () {}, getRules: function (a, cb) { if (typeof cb === 'function') cb([]); }
   };
  }
  function opts(names) { var o = {}; names.forEach(function (n) { o[n.replace(/[A-Z]/g, function (c) { return '_' + c; }).toUpperCase()] = n; }); return o; }
  var webRequest = {
   onBeforeRequest: wrEv('onBeforeRequest'), onBeforeSendHeaders: wrEv('onBeforeSendHeaders'), onSendHeaders: wrEv('onSendHeaders'),
   onHeadersReceived: wrEv('onHeadersReceived'), onAuthRequired: wrEv('onAuthRequired'), onResponseStarted: wrEv('onResponseStarted'),
   onBeforeRedirect: wrEv('onBeforeRedirect'), onCompleted: wrEv('onCompleted'), onErrorOccurred: wrEv('onErrorOccurred'), onActionIgnored: ev('webRequest.onActionIgnored'),
   // Plume n'a pas de cache de décisions : rien à vider
   handlerBehaviorChanged: res(undefined),
   MAX_HANDLER_BEHAVIOR_CHANGED_CALLS_PER_10_MINUTES: 20,
   ResourceType: { MAIN_FRAME: 'main_frame', SUB_FRAME: 'sub_frame', STYLESHEET: 'stylesheet', SCRIPT: 'script', IMAGE: 'image', FONT: 'font', OBJECT: 'object', XMLHTTPREQUEST: 'xmlhttprequest', PING: 'ping', CSP_REPORT: 'csp_report', MEDIA: 'media', WEBSOCKET: 'websocket', WEBBUNDLE: 'webbundle', OTHER: 'other' },
   OnBeforeRequestOptions: opts(['blocking', 'requestBody', 'extraHeaders']), OnBeforeSendHeadersOptions: opts(['requestHeaders', 'blocking', 'extraHeaders']),
   OnSendHeadersOptions: opts(['requestHeaders', 'extraHeaders']), OnHeadersReceivedOptions: opts(['blocking', 'responseHeaders', 'extraHeaders']),
   OnAuthRequiredOptions: opts(['responseHeaders', 'blocking', 'asyncBlocking', 'extraHeaders']), OnResponseStartedOptions: opts(['responseHeaders', 'extraHeaders']),
   OnBeforeRedirectOptions: opts(['responseHeaders', 'extraHeaders']), OnCompletedOptions: opts(['responseHeaders', 'extraHeaders']), OnErrorOccurredOptions: opts(['extraHeaders'])
  };
  var action = { setBadgeText: op('action.set', function (x) { return ['badge', x[0] || {}]; }), setBadgeBackgroundColor: op('action.set', function (x) { return ['color', x[0] || {}]; }),
   setBadgeTextColor: res(undefined), setTitle: op('action.set', function (x) { return ['title', x[0] || {}]; }), setIcon: res(undefined),
   getBadgeText: op('action.get', function (x) { return ['badge', x[0] || {}]; }), getTitle: op('action.get', function (x) { return ['title', x[0] || {}]; }),
   setPopup: op('action.set', function (x) { return ['popup', x[0] || {}]; }), getPopup: op('action.get', function (x) { return ['popup', x[0] || {}]; }),
   enable: res(undefined), disable: res(undefined), openPopup: op('action.open'), getUserSettings: res({ isOnToolbar: true }), onClicked: ev('action.onClicked') };
  var alarms = {}, alarmEv = ev('alarms.onAlarm');
  // chrome.idle : activité réelle de l'utilisateur (dernière saisie clavier/souris, lue par Plume)
  var idleEv = ev('idle.onStateChanged'), idleIv = 60, idleCur = null;
  function idleQuery(t) { return call(ID, CTX, 'idle.query', [Math.max(15, +t || idleIv)]).then(function (s) { return s === 'idle' || s === 'locked' ? s : 'active'; }, function () { return 'active'; }); }
  var idle = { queryState: function () { var a = plain(arguments); return wrap(idleQuery(a[0]), arguments); },
   setDetectionInterval: function (s) { idleIv = Math.max(15, +s || 60); }, getAutoLockDelay: res(0), onStateChanged: idleEv,
   IdleState: { ACTIVE: 'active', IDLE: 'idle', LOCKED: 'locked' } };
  if (CTX === 'bg') setInterval(function () { if (!idleEv.hasListeners()) { idleCur = null; return; } idleQuery(idleIv).then(function (s) { if (idleCur !== null && s !== idleCur) fire(ID, 'idle.onStateChanged', [s]); idleCur = s; }); }, 15000);
  var tabCapture = (function () {
   // chrome.tabCapture : Plume relève le son des lecteurs audio/vidéo de l'onglet (voir ExtensionHost, CaptureScript)
   // et le rejoue ici dans un MediaStream (AudioContext → MediaStreamAudioDestinationNode)
   var capEv = ev('tabCapture.onStatusChanged');
   // L'extension rejoue-t-elle le son capturé (vers les haut-parleurs) ? Chrome coupe l'onglet pendant une capture et
   // l'extension le fait entendre elle-même (Shazam : source.connect(ctx.destination)). Plume le joue lui-même tant que
   // l'extension ne le fait pas : le son ne disparaît jamais pour l'utilisateur.
   function capHooks() {
    if (window.__plxCapHooks) return;
    try { Object.defineProperty(window, '__plxCapHooks', { value: true }); } catch (e) { return; }
    function replay(key) { call(ID, CTX, 'tabCapture.replay', [key, true]).catch(function () {}); }
    try {
     var AC0 = window.AudioContext || window.webkitAudioContext, cms = AC0 && AC0.prototype.createMediaStreamSource;
     if (cms) AC0.prototype.createMediaStreamSource = function (s) { var n = cms.apply(this, arguments); try { if (s && s.__plxCap) n.__plxCap = s.__plxCap; } catch (e) {} return n; };
     var con = AudioNode.prototype.connect;
     AudioNode.prototype.connect = function (dst) {
      var r = con.apply(this, arguments);
      // Un nœud de traitement (ScriptProcessor, AudioWorklet) relié à la destination pour tourner n'est pas un rejeu
      try { if (this.__plxCap && dst && typeof dst === 'object') { if (typeof AudioDestinationNode !== 'undefined' && dst instanceof AudioDestinationNode) replay(this.__plxCap); else if (dst instanceof AudioNode && !(typeof ScriptProcessorNode !== 'undefined' && dst instanceof ScriptProcessorNode) && !(typeof AudioWorkletNode !== 'undefined' && dst instanceof AudioWorkletNode)) dst.__plxCap = this.__plxCap; } } catch (e) {}
      return r;
     };
     var d = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'srcObject');
     if (d && d.set) Object.defineProperty(HTMLMediaElement.prototype, 'srcObject', { configurable: true, enumerable: d.enumerable, get: d.get, set: function (v) { try { if (v && v.__plxCap) replay(v.__plxCap); } catch (e) {} return d.set.call(this, v); } });
    } catch (e) {}
   }
   function open(tabId) {
    return call(ID, CTX, 'tabCapture.start', [tabId == null ? null : tabId]).then(function (info) {
     var AC = window.AudioContext || window.webkitAudioContext, ac;
     try { ac = new AC({ sampleRate: info.rate }); } catch (e) { ac = new AC(); }
     var dest = ac.createMediaStreamDestination(), t0 = 0, stopped = false, stops = [];
     dest.channelCount = 2;
     function end() {
      if (stopped) return; stopped = true;
      call(ID, CTX, 'tabCapture.stop', [info.key]).catch(function () {});
      stops.forEach(function (f) { try { f(); } catch (e) {} });
      try { ac.close(); } catch (e) {}
      fire(ID, 'tabCapture.onStatusChanged', [{ tabId: info.tabId, status: 'stopped', fullscreen: false }]);
     }
     dest.stream.getTracks().forEach(function (t) { var s0 = t.stop.bind(t); stops.push(s0); t.stop = function () { s0(); end(); }; });
     try { ac.resume(); } catch (e) {}
     try { Object.defineProperty(dest.stream, '__plxCap', { value: info.key }); } catch (e) {}
     capHooks();
     function play(b64) {
      var bin = atob(b64), n = bin.length >> 2; if (!n) return;
      var u = new Uint8Array(n * 4); for (var i = 0; i < u.length; i++) u[i] = bin.charCodeAt(i);
      var v = new Int16Array(u.buffer), buf = ac.createBuffer(2, n, info.rate), L = buf.getChannelData(0), R = buf.getChannelData(1);
      for (var j = 0; j < n; j++) { L[j] = v[2 * j] / 32768; R[j] = v[2 * j + 1] / 32768; }
      var src = ac.createBufferSource(); src.buffer = buf; src.connect(dest);
      var now = ac.currentTime; if (t0 < now + 0.03) t0 = now + 0.12;
      src.start(t0); t0 += buf.duration;
     }
     (function pull() {
      if (stopped) return;
      call(ID, CTX, 'tabCapture.read', [info.key]).then(function (b64) { if (stopped) return; if (b64) try { play(b64); } catch (e) { console.error('[Plume tabCapture]', e); } setTimeout(pull, 60); }, end);
     })();
     addEventListener('pagehide', end);
     fire(ID, 'tabCapture.onStatusChanged', [{ tabId: info.tabId, status: 'active', fullscreen: false }]);
     return dest.stream;
    });
   }
   // getUserMedia({ audio: { mandatory: { chromeMediaSource: 'tab', chromeMediaSourceId } } }) avec un identifiant de getMediaStreamId
   var md = navigator.mediaDevices;
   if (CTX !== 'content' && CTX !== 'userscript' && md && md.getUserMedia && !md.__plumeTab) {
    var gum = md.getUserMedia.bind(md);
    try { Object.defineProperty(md, '__plumeTab', { value: true }); } catch (e) {}
    md.getUserMedia = function (c) {
     var a = c && c.audio, m = a && (a.mandatory || a), sid = m && m.chromeMediaSourceId;
     if (m && m.chromeMediaSource === 'tab' && typeof sid === 'string' && sid.indexOf('plume-tab:') === 0) { var tid = parseInt(sid.slice(10), 10); return open(isNaN(tid) ? null : tid); }
     return gum(c);
    };
   }
   return {
    capture: function (o, cb) {
     var p = o && o.audio ? open(null) : P.reject(new Error('Plume ne sait capturer que le son d\'un onglet (audio: true).'));
     p.then(function (s) { if (typeof cb === 'function') cb(s); }, function (e) {
      console.warn('[Plume tabCapture]', e && e.message || e);
      if (typeof cb === 'function') { api.runtime.lastError = { message: String(e && e.message || e) }; try { cb(null); } finally { api.runtime.lastError = undefined; } }
     });
    },
    getMediaStreamId: function () { var a = plain(arguments), o = a[0] || {}; return wrap(P.resolve('plume-tab:' + (o.targetTabId != null ? o.targetTabId : '')), arguments); },
    getCapturedTabs: op('tabCapture.list'), onStatusChanged: capEv
   };
  })();
  // Manifeste traduit (« __MSG_nom__ » → texte), comme celui que renvoie Chrome
  var LMAN = (function loc(v) {
   if (typeof v === 'string') { var mm = /^__MSG_(.+)__$/.exec(v); return mm ? (MSGS[mm[1]] || MSGS[mm[1].toLowerCase()] || v) : v; }
   if (Array.isArray(v)) return v.map(loc);
   if (v && typeof v === 'object') { var o = {}; for (var k in v) o[k] = loc(v[k]); return o; }
   return v;
  })(MAN);
  api = {
   runtime: { id: ID, getURL: url, getManifest: function () { return parse(stringify(LMAN)); },
    // sendMessage([idExtension], message, [options], [rappel]) : un premier argument chaîne n'est un identifiant que s'il en a la forme
    // (32 lettres a→p) ou vaut celui de l'extension ; un autre identifiant vise une autre extension (runtime.onMessageExternal)
    sendMessage: function () { var a = plain(arguments), to = null; if (a.length > 1 && typeof a[0] === 'string' && (a[0] === ID || /^[a-p]{32}$/.test(a[0]))) { to = a.shift(); if (to === ID) to = null; }
     var m0 = a[0] === undefined ? null : a[0];
     // Depuis un script utilisateur (userScripts) : 3e argument vrai → runtime.onUserScriptMessage
     return wrap(call(ID, CTX, 'runtime.sendMessage', CTX === 'userscript' ? [m0, to, true] : to ? [m0, to] : [m0]), arguments); },
    connect: function () { var a = plain(arguments), info = a.find ? a.find(function (x) { return x && typeof x === 'object'; }) : null; var id = CTX + '-' + Date.now().toString(36) + Math.random().toString(36).slice(2); var p = makePort(ID, CTX, id, info && info.name, undefined); call(ID, CTX, 'port.open', CTX === 'userscript' ? [id, info && info.name || '', null, null, null, true] : [id, info && info.name || '', null]); return p; },
    onMessage: ev('runtime.onMessage'), onConnect: ev('runtime.onConnect'), onInstalled: ev('runtime.onInstalled'), onStartup: ev('runtime.onStartup'),
    onSuspend: ev('runtime.onSuspend'), onSuspendCanceled: ev('runtime.onSuspendCanceled'), onUpdateAvailable: ev('runtime.onUpdateAvailable'), onMessageExternal: ev('runtime.onMessageExternal'), onConnectExternal: ev('runtime.onConnectExternal'),
    openOptionsPage: op('runtime.options'), getPlatformInfo: res({ os: 'win', arch: 'x86-64', nacl_arch: 'x86-64' }), setUninstallURL: res(undefined),
    reload: op('runtime.reload'), requestUpdateCheck: res(['no_update']), getContexts: res([]), lastError: undefined,
    getBackgroundPage: res(function () { return CTX === 'bg' ? window : null; }), sendNativeMessage: function () { return wrap(P.reject(new Error('Messages natifs non pris en charge')), arguments); } },
   storage: { local: area('local'), sync: area('sync'), session: area('session'), managed: { get: res({}), getBytesInUse: res(0), onChanged: ev('storage.managed.onChanged') }, onChanged: evtWatched(ID, 'storage.onChanged') },
   i18n: { getMessage: function (k, s) { var m = MSGS[k] || MSGS[String(k).toLowerCase()] || ''; if (s != null) [].concat(s).forEach(function (v, i) { m = m.split('$' + (i + 1)).join(v); }); return m; },
    getUILanguage: function () { return navigator.language; }, getAcceptLanguages: res([navigator.language]), detectLanguage: res({ isReliable: false, languages: [] }) },
   tabs: { query: op('tabs.query', function (x) { return [x[0] || {}]; }), get: op('tabs.get'),
    // Hors d'un onglet (popup, arrière-plan), Chrome renvoie undefined, pas null (Proton Pass s'y fie pour savoir s'il est dans la popup)
    getCurrent: function () { return wrap(call(ID, CTX, 'tabs.current', []).then(function (v) { return v == null ? undefined : v; }), arguments); }, create: op('tabs.create', function (x) { return [x[0] || {}]; }),
    update: op('tabs.update', function (x) { return typeof x[0] === 'number' ? [x[0], x[1] || {}] : [null, x[0] || {}]; }), remove: op('tabs.remove'), reload: op('tabs.reload'),
    sendMessage: tabMsg, connect: function (tabId, info) { var id = CTX + '-' + Date.now().toString(36) + Math.random().toString(36).slice(2); var p = makePort(ID, CTX, id, info && info.name, undefined); call(ID, CTX, 'port.open', [id, info && info.name || '', tabId, info && typeof info.frameId === 'number' ? info.frameId : null, info && typeof info.documentId === 'string' ? info.documentId : null]); return p; },
    executeScript: exec2, insertCSS: css2, removeCSS: uncss2,
    // Anciennes API MV2 des onglets
    getSelected: function () { return wrap(call(ID, CTX, 'tabs.query', [{ active: true }]).then(function (t) { return t && t[0]; }), arguments); },
    getAllInWindow: function () { return wrap(call(ID, CTX, 'tabs.query', [{}]), arguments); },
    sendRequest: function () { return tabMsg.apply(null, arguments); }, captureVisibleTab: res(''), detectLanguage: res('und'), setZoom: res(undefined), getZoom: res(1),
    onUpdated: ev('tabs.onUpdated'), onActivated: ev('tabs.onActivated'), onRemoved: ev('tabs.onRemoved'), onCreated: ev('tabs.onCreated'), onReplaced: ev('tabs.onReplaced'), onHighlighted: ev('tabs.onHighlighted'),
    TAB_ID_NONE: -1 },
   windows: { getCurrent: res({ id: 1, focused: true, type: 'normal', state: 'normal' }), getLastFocused: res({ id: 1, focused: true, type: 'normal' }), getAll: res([{ id: 1, focused: true, type: 'normal' }]),
    get: res({ id: 1, focused: true, type: 'normal' }), create: op('tabs.create', function (x) { var d = x[0] || {}; return [{ url: [].concat(d.url || [])[0] }]; }), update: res({ id: 1 }), remove: res(undefined),
    onFocusChanged: ev('windows.onFocusChanged'), onRemoved: ev('windows.onRemoved'), onCreated: ev('windows.onCreated'), WINDOW_ID_CURRENT: -2, WINDOW_ID_NONE: -1 },
   scripting: { executeScript: exec, insertCSS: css, removeCSS: uncss,
    // Scripts de page déclarés à l'exécution : gardés par Plume et injectés comme ceux du manifeste
    registerContentScripts: op('scripting.register', function (x) { return [x[0] || []]; }), updateContentScripts: op('scripting.update', function (x) { return [x[0] || []]; }),
    unregisterContentScripts: op('scripting.unregister', function (x) { return [x[0] || null]; }), getRegisteredContentScripts: op('scripting.registered', function (x) { return [x[0] || null]; }),
    ExecutionWorld: { ISOLATED: 'ISOLATED', MAIN: 'MAIN' } },
   // Pas d'API userScripts (comme Chrome quand l'utilisateur ne l'a pas autorisée) : les extensions passent à leur solution de repli
   userScripts: undefined,
   idle: idle,
   declarativeNetRequest: dnr,
   // chrome.dom (uBlock Origin Lite) : la racine fantôme ouverte d'un élément (les racines fermées restent inaccessibles)
   dom: { openOrClosedShadowRoot: function (e) { return e && e.shadowRoot || null; } },
   tabCapture: tabCapture,
   action: action, browserAction: action, pageAction: action,
   alarms: { create: function (name, info) { if (typeof name === 'object') { info = name; name = ''; } info = info || {}; var old = alarms[name]; if (old) { clearTimeout(old.t); clearInterval(old.i); }
     var d = info.when ? Math.max(0, info.when - Date.now()) : (info.delayInMinutes || info.periodInMinutes || 0) * 60000; var a = { name: name, scheduledTime: Date.now() + d, periodInMinutes: info.periodInMinutes };
     a.t = setTimeout(function () { fire(ID, 'alarms.onAlarm', [{ name: name, scheduledTime: a.scheduledTime, periodInMinutes: a.periodInMinutes }]); if (info.periodInMinutes) a.i = setInterval(function () { fire(ID, 'alarms.onAlarm', [{ name: name, scheduledTime: Date.now(), periodInMinutes: a.periodInMinutes }]); }, info.periodInMinutes * 60000); else delete alarms[name]; }, d);
     alarms[name] = a; return P.resolve(); },
    get: function (n, cb) { if (typeof n === 'function') { cb = n; n = ''; } var a = alarms[n || ''], v = a ? { name: a.name, scheduledTime: a.scheduledTime, periodInMinutes: a.periodInMinutes } : undefined; if (cb) cb(v); return P.resolve(v); },
    getAll: function (cb) { var v = Object.keys(alarms).map(function (k) { var a = alarms[k]; return { name: a.name, scheduledTime: a.scheduledTime, periodInMinutes: a.periodInMinutes }; }); if (cb) cb(v); return P.resolve(v); },
    clear: function (n, cb) { if (typeof n === 'function') { cb = n; n = ''; } var a = alarms[n || '']; if (a) { clearTimeout(a.t); clearInterval(a.i); delete alarms[n || '']; } if (cb) cb(!!a); return P.resolve(!!a); },
    clearAll: function (cb) { Object.keys(alarms).forEach(function (k) { clearTimeout(alarms[k].t); clearInterval(alarms[k].i); }); alarms = {}; if (cb) cb(true); return P.resolve(true); }, onAlarm: alarmEv },
   notifications: { create: function () { var a = plain(arguments), id = typeof a[0] === 'string' ? a.shift() : 'n' + Date.now(); var o = a[0] || {}; return wrap(call(ID, CTX, 'notify', [o.title || '', o.message || '']).then(function () { return id; }), arguments); },
    clear: res(true), update: res(true), getAll: res({}), onClicked: ev('notifications.onClicked'), onClosed: ev('notifications.onClosed'), onButtonClicked: ev('notifications.onButtonClicked') },
   contextMenus: contextMenus,
   permissions: { contains: res(true), request: res(true), remove: res(true), getAll: res({ permissions: (MAN.permissions || []).filter(function (x) { return x.indexOf('://') < 0; }), origins: ['<all_urls>'] }), onAdded: ev('permissions.onAdded'), onRemoved: ev('permissions.onRemoved') },
   extension: { getURL: url, getBackgroundPage: function () { return CTX === 'bg' ? window : null; }, getViews: function (o) { var t = o && o.type; return (CTX === 'bg' && (!t || t === 'background')) || (CTX === 'popup' && (!t || t === 'popup')) || (CTX === 'page' && (!t || t === 'tab')) ? [window] : []; }, isAllowedIncognitoAccess: res(false), isAllowedFileSchemeAccess: res(false), inIncognitoContext: false,
    // Anciennes API MV2 (sendRequest / onRequest) : par les messages de runtime
    onRequest: ev('runtime.onMessage'), onRequestExternal: ev('runtime.onMessageExternal'), sendRequest: function () { return api.runtime.sendMessage.apply(null, arguments); },
    connect: function () { return api.runtime.connect.apply(null, arguments); }, onConnect: ev('runtime.onConnect'),
    setUpdateUrlData: function () {}, getExtensionTabs: function () { return []; } },
   management: { getSelf: res({ id: ID, name: MAN.name, version: MAN.version, enabled: true, installType: 'normal', type: 'extension' }), getAll: res([]), onEnabled: ev('management.onEnabled'), onDisabled: ev('management.onDisabled') },
   downloads: { download: op('downloads.download', function (x) { return [x[0] || {}]; }), search: res([]), onChanged: ev('downloads.onChanged'), onCreated: ev('downloads.onCreated') },
   cookies: { get: res(null), getAll: res([]), set: res(null), remove: res(null), getAllCookieStores: res([{ id: '0', tabIds: [] }]), onChanged: ev('cookies.onChanged') },
   webRequest: [].concat(MAN.permissions || [], MAN.optional_permissions || []).indexOf('webRequest') >= 0 ? webRequest : undefined,
   webNavigation: { getFrame: op('webNavigation.getFrame', function (x) { return [x[0] || {}]; }), getAllFrames: op('webNavigation.getAllFrames', function (x) { return [x[0] || {}]; }),
    onErrorOccurred: ev('webNavigation.onErrorOccurred'), onReferenceFragmentUpdated: ev('webNavigation.onReferenceFragmentUpdated'), onTabReplaced: ev('webNavigation.onTabReplaced'), onCommitted: ev('webNavigation.onCommitted'), onCompleted: ev('webNavigation.onCompleted'), onBeforeNavigate: ev('webNavigation.onBeforeNavigate'), onDOMContentLoaded: ev('webNavigation.onDOMContentLoaded'), onHistoryStateUpdated: ev('webNavigation.onHistoryStateUpdated'), onCreatedNavigationTarget: ev('webNavigation.onCreatedNavigationTarget') },
   commands: { getAll: res([]), onCommand: ev('commands.onCommand') },
   offscreen: { createDocument: function (o) { return wrap(call(ID, CTX, 'offscreen.create', [String((o && o.url) || '')]), arguments); }, closeDocument: function () { return wrap(call(ID, CTX, 'offscreen.close', []), arguments); },
    hasDocument: function () { return wrap(call(ID, CTX, 'offscreen.has', []), arguments); },
    Reason: { TESTING: 'TESTING', AUDIO_PLAYBACK: 'AUDIO_PLAYBACK', IFRAME_SCRIPTING: 'IFRAME_SCRIPTING', DOM_SCRAPING: 'DOM_SCRAPING', BLOBS: 'BLOBS', DOM_PARSER: 'DOM_PARSER', USER_MEDIA: 'USER_MEDIA', DISPLAY_MEDIA: 'DISPLAY_MEDIA', WEB_RTC: 'WEB_RTC', CLIPBOARD: 'CLIPBOARD', LOCAL_STORAGE: 'LOCAL_STORAGE', WORKERS: 'WORKERS', BATTERY_STATUS: 'BATTERY_STATUS', MATCH_MEDIA: 'MATCH_MEDIA', GEOLOCATION: 'GEOLOCATION' } },
   sidePanel: { setOptions: function (o) { return wrap(call(ID, CTX, 'sidePanel.set', [o && o.path || null]), arguments); }, setPanelBehavior: res(undefined),
    open: function () { return wrap(call(ID, CTX, 'sidePanel.open', []), arguments); }, getOptions: res({}), getPanelBehavior: res({ openPanelOnActionClick: false }) },
   // Barre latérale d'Opera (opr.sidebarAction)
   sidebarAction: { setPanel: function (o) { return wrap(call(ID, CTX, 'sidePanel.set', [o && o.panel || null]), arguments); }, getPanel: res(''),
    setTitle: function (o) { return wrap(call(ID, CTX, 'action.set', ['title', { title: (o && o.title) || '' }]), arguments); }, getTitle: res(''),
    setIcon: res(undefined), setBadgeText: function (o) { return wrap(call(ID, CTX, 'action.set', ['badge', { text: (o && o.text) || '' }]), arguments); }, getBadgeText: res(''),
    setBadgeBackgroundColor: res(undefined), open: function () { return wrap(call(ID, CTX, 'sidePanel.open', []), arguments); }, close: res(undefined),
    onFocus: ev('sidebarAction.onFocus'), onBlur: ev('sidebarAction.onBlur') },
   identity: { getRedirectURL: function (p) { return 'https://' + ID + '.chromiumapp.org/' + (p || ''); }, launchWebAuthFlow: function () { return wrap(P.reject(new Error('Connexion par extension non prise en charge')), arguments); }, getAuthToken: function () { return wrap(P.reject(new Error('Non pris en charge')), arguments); } }
  };
  /*__PLX_MORE__*/
  // ───── Réseau et système (voir ExtensionNet.cs) : chrome.proxy et chrome.privacy reliés au moteur, webRequest.onAuthRequired
  // (identifiants des proxys des VPN), notifications de Plume, permissions gardées, management.getSelf complet.
  (function () {
   var perms = (MAN.permissions || []).concat(MAN.optional_permissions || []);
   function has(p) { return perms.indexOf(p) >= 0; }
   // chrome.types.ChromeSetting : get / set / clear / onChange, état gardé par Plume (le dernier réglage posé l'emporte)
   function setting(name) {
    return {
     get: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.setting.get', [name, a[0] || {}]), arguments); },
     set: function () { var a = plain(arguments), d = a[0] || {}; return wrap(call(ID, CTX, 'net.setting.set', [name, d.value === undefined ? null : d.value, d.scope || 'regular']).then(function () {}), arguments); },
     clear: function () { var a = plain(arguments), d = a[0] || {}; return wrap(call(ID, CTX, 'net.setting.clear', [name, d.scope || 'regular']).then(function () {}), arguments); },
     onChange: ev('setting.' + name + '.onChange')
    };
   }
   function group(prefix, names) { var o = {}; names.forEach(function (n) { o[n] = setting(prefix + n); }); return o; }
   // Sans permission, pas d'API (comme dans Chrome). Jamais de proxy.onRequest : il n'existe que dans Firefox, et les VPN
   // (Proton VPN…) s'en servent pour reconnaître Firefox.
   api.proxy = has('proxy') ? { settings: setting('proxy'), onProxyError: ev('proxy.onProxyError'),
    Mode: { DIRECT: 'direct', AUTO_DETECT: 'auto_detect', PAC_SCRIPT: 'pac_script', FIXED_SERVERS: 'fixed_servers', SYSTEM: 'system' },
    Scheme: { HTTP: 'http', HTTPS: 'https', QUIC: 'quic', SOCKS4: 'socks4', SOCKS5: 'socks5' } } : undefined;
   if (has('privacy')) api.privacy = {
    network: group('privacy.network.', ['networkPredictionEnabled', 'webRTCIPHandlingPolicy']),
    services: group('privacy.services.', ['alternateErrorPagesEnabled', 'autofillEnabled', 'autofillAddressEnabled', 'autofillCreditCardEnabled', 'passwordSavingEnabled', 'safeBrowsingEnabled', 'safeBrowsingExtendedReportingEnabled', 'searchSuggestEnabled', 'spellingServiceEnabled', 'translationServiceEnabled']),
    websites: group('privacy.websites.', ['thirdPartyCookiesAllowed', 'hyperlinkAuditingEnabled', 'referrersEnabled', 'doNotTrackEnabled', 'protectedContentEnabled', 'topicsEnabled', 'fledgeEnabled', 'adMeasurementEnabled', 'relatedWebsiteSetsEnabled']),
    IPHandlingPolicy: { DEFAULT: 'default', DEFAULT_PUBLIC_AND_PRIVATE_INTERFACES: 'default_public_and_private_interfaces', DEFAULT_PUBLIC_INTERFACE_ONLY: 'default_public_interface_only', DISABLE_NON_PROXIED_UDP: 'disable_non_proxied_udp' } };
   // webRequest.onAuthRequired : écouteur inscrit chez Plume comme les autres évènements de webRequest (même filtre, voir
   // WebRequest.cs). Plume transmet les demandes d'identifiants du moteur (sites et proxys) à l'arrière-plan, avec les
   // écouteurs concernés ; « blocking », « asyncBlocking » ou promesse (style Firefox).
   if (CTX === 'bg' && api.webRequest) ev('webRequest.__auth').addListener(function (d, key, lids) {
    var ls = [].concat(lids || []).map(function (l) { return { f: r.wr[l], spec: r.wrs[l] || [] }; }).filter(function (x) { return typeof x.f === 'function'; });
    if (!ls.length) { call(ID, CTX, 'net.auth.reply', [key, null, false, true]).catch(function () {}); return; }
    P.all(ls.map(function (x) {
     return new P(function (ok) {
      var async = x.spec.indexOf('asyncBlocking') >= 0, block = x.spec.indexOf('blocking') >= 0, done = false;
      function cb(v) { if (!done) { done = true; ok(v && typeof v === 'object' ? v : {}); } }
      var v;
      try { v = x.f(parse(stringify(d)), async ? cb : undefined); } catch (e) { console.error('[Plume extension]', e); cb({}); return; }
      // Promesse (style Firefox) acceptée aussi
      if (v && typeof v.then === 'function') { v.then(cb, function () { cb({}); }); return; }
      if (async && v === undefined) return;
      cb(block || async ? v : {});
     });
    })).then(function (rs) {
     var cred = null, cancel = false;
     rs.forEach(function (v) { if (v.authCredentials && !cred) cred = v.authCredentials; if (v.cancel) cancel = true; });
     call(ID, CTX, 'net.auth.reply', [key, cred ? { username: String(cred.username == null ? '' : cred.username), password: String(cred.password == null ? '' : cred.password) } : null, cancel && !cred, false]).catch(function () {});
    });
   });
   // chrome.notifications : vraies fenêtres de notification (clic, boutons, fermeture renvoyés à l'extension)
   function img(u) { if (typeof u !== 'string' || !u || /^(data|https?|chrome-extension):/i.test(u)) return u || ''; if (u.charAt(0) === '/') return url(u); try { return new URL(u, location.href.indexOf(BASE) === 0 ? location.href : BASE).href; } catch (e) { return url(u); } }
   function nopts(o) {
    o = o || {}; var r = {};
    ['type', 'title', 'message', 'contextMessage', 'requireInteraction', 'silent', 'priority', 'progress', 'eventTime'].forEach(function (k) { if (o[k] !== undefined) r[k] = o[k]; });
    if (o.iconUrl) r.iconUrl = img(o.iconUrl); if (o.imageUrl) r.imageUrl = img(o.imageUrl);
    if (o.items) r.items = [].concat(o.items).map(function (i) { return { title: String(i && i.title || ''), message: String(i && i.message || '') }; });
    if (o.buttons) r.buttons = [].concat(o.buttons).map(function (b) { return { title: String(b && b.title || '') }; });
    return r;
   }
   api.notifications = {
    create: function () {
     var a = plain(arguments), id = '';
     if (typeof a[0] === 'string' || (a[0] == null && a.length > 1)) id = a.shift() || '';
     if (!id) id = 'plume-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 8);
     return wrap(call(ID, CTX, 'net.notif.create', [id, nopts(a[0]), false]).then(function () { return id; }), arguments);
    },
    update: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.notif.create', [String(a[0]), nopts(a[1]), true]), arguments); },
    clear: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.notif.clear', [String(a[0])]), arguments); },
    getAll: function () { return wrap(call(ID, CTX, 'net.notif.all', []), arguments); },
    getPermissionLevel: res('granted'),
    onClicked: ev('notifications.onClicked'), onClosed: ev('notifications.onClosed'), onButtonClicked: ev('notifications.onButtonClicked'),
    onPermissionLevelChanged: ev('notifications.onPermissionLevelChanged'), onShowSettings: ev('notifications.onShowSettings'),
    TemplateType: { BASIC: 'basic', IMAGE: 'image', LIST: 'list', PROGRESS: 'progress' }, PermissionLevel: { GRANTED: 'granted', DENIED: 'denied' }
   };
   // chrome.permissions : permissions du manifeste + facultatives accordées (gardées par Plume)
   function pq(o) { o = o || {}; return { permissions: [].concat(o.permissions || []), origins: [].concat(o.origins || []) }; }
   api.permissions = {
    contains: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.perm.contains', [pq(a[0])]), arguments); },
    request: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.perm.request', [pq(a[0])]), arguments); },
    remove: function () { var a = plain(arguments); return wrap(call(ID, CTX, 'net.perm.remove', [pq(a[0])]), arguments); },
    getAll: function () { return wrap(call(ID, CTX, 'net.perm.all', []), arguments); },
    addHostAccessRequest: res(undefined), removeHostAccessRequest: res(undefined),
    onAdded: ev('permissions.onAdded'), onRemoved: ev('permissions.onRemoved')
   };
   // chrome.management.getSelf : fiche complète de l'extension
   var opt = MAN.options_ui && MAN.options_ui.page || MAN.options_page;
   var self = { id: ID, name: LMAN.name, shortName: LMAN.short_name || LMAN.name, description: LMAN.description || '', version: MAN.version, versionName: MAN.version_name,
    mayDisable: true, mayEnable: true, enabled: true, isApp: false, type: 'extension', installType: 'normal', offlineEnabled: !!MAN.offline_enabled,
    homepageUrl: MAN.homepage_url || '', updateUrl: MAN.update_url || '', optionsUrl: opt ? url(opt) : '',
    permissions: perms.filter(function (p) { return p.indexOf('://') < 0 && p !== '<all_urls>'; }),
    hostPermissions: (MAN.host_permissions || []).concat((MAN.permissions || []).filter(function (p) { return p.indexOf('://') >= 0 || p === '<all_urls>'; })),
    icons: Object.keys(MAN.icons || {}).map(function (s) { return { size: +s, url: url(MAN.icons[s]) }; }) };
   api.management.getSelf = res(function () { return parse(stringify(self)); });
   if (!api.management.getPermissionWarningsByManifest) api.management.getPermissionWarningsByManifest = res([]);
   if (!api.management.getPermissionWarningsById) api.management.getPermissionWarningsById = res([]);
   // chrome.i18n : messages prédéfinis (@@extension_id, @@ui_locale…) et vraies langues du navigateur
   var getMsg = api.i18n.getMessage;
   var pre = { '@@extension_id': ID, '@@ui_locale': String(navigator.language || 'fr').replace('-', '_'), '@@bidi_dir': 'ltr', '@@bidi_reversed_dir': 'rtl', '@@bidi_start_edge': 'left', '@@bidi_end_edge': 'right' };
   api.i18n.getMessage = function (k, s) { return Object.prototype.hasOwnProperty.call(pre, k) ? pre[k] : getMsg(k, s); };
   api.i18n.getAcceptLanguages = res(function () { var l = [].slice.call(navigator.languages || []); return l.length ? l : [navigator.language || 'fr']; });
   api.runtime.getPlatformInfo = res(function () { return { os: 'win', arch: 'x86-64', nacl_arch: 'x86-64' }; });
   if (!api.runtime.PlatformOs) { api.runtime.PlatformOs = { MAC: 'mac', WIN: 'win', ANDROID: 'android', CROS: 'cros', LINUX: 'linux', OPENBSD: 'openbsd', FUCHSIA: 'fuchsia' }; api.runtime.PlatformArch = { ARM: 'arm', ARM64: 'arm64', X86_32: 'x86-32', X86_64: 'x86-64', MIPS: 'mips', MIPS64: 'mips64' }; }
  })();
  // Espace de noms de Chrome que Plume ne fait pas (encore) : présent, mais muet. Tout autre nom (API propres à Firefox :
  // publicSuffix, menus, dns…) vaut undefined, comme dans Chrome : sinon la détection « browser.publicSuffix ? … » se trompe
  // (uBlock Origin croyait avoir l'API publicSuffix de Firefox et recevait des promesses au lieu de noms de domaine)
  var CHROME_NS = /^(accessibilityFeatures|audio|bookmarks|browsingData|certificateProvider|contentSettings|debugger|declarativeContent|desktopCapture|devtools|documentScan|enterprise|events|extensionTypes|fileBrowserHandler|fileSystemProvider|fontSettings|gcm|history|input|instanceID|loginState|omnibox|pageCapture|platformKeys|power|printerProvider|printing|printingMetrics|processes|proxy|readingList|search|sessions|system|systemLog|tabGroups|topSites|tts|ttsEngine|types|vpnProvider|wallpaper|webAuthenticationProxy|app|csi|loadTimes)$/;
  try { Object.defineProperty(api.extension, 'lastError', { get: function () { return api.runtime.lastError; }, enumerable: true }); } catch (e) {}
  var full = new Proxy(api, { get: function (t, k) { if (k in t) return t[k]; if (probe(k) || typeof k !== 'string' || !nsOk(k)) return undefined; return stub(k); } });
  // Service worker lu comme un script de page : importScripts, self.clients, skipWaiting…
  if (CTX === 'bg') {
   var swBase = OPT && OPT.sw ? new URL(OPT.sw, BASE).href : location.href;
   // Page d'arrière-plan générée par Plume : même adresse que la page générée de Chrome (/_generated_background_page.html).
   // Les bibliothèques (WXT, @webext-core/proxy-service…) savent ainsi qu'elles tournent dans l'arrière-plan
   // (dans un vrai service worker, « window » n'existe pas). La page porte un <base> : les adresses relatives restent celles de l'extension.
   if (/\/__plume_background\.html$/.test(location.pathname)) { try { history.replaceState(history.state, '', '/_generated_background_page.html' + location.search + location.hash); } catch (e) {} }
   window.importScripts = function () { for (var i = 0; i < arguments.length; i++) { var a0 = String(arguments[i]), u = a0.charAt(0) === '/' && a0.charAt(1) !== '/' ? BASE + a0.slice(1) : new URL(a0, swBase).href; var x = new XMLHttpRequest(); x.open('GET', u, false); x.send(); if (x.status >= 400) throw new Error('importScripts: ' + u); (0, eval)(x.responseText + '\n//# sourceURL=' + u); } };
   window.skipWaiting = function () { return P.resolve(); };
   window.clients = { claim: function () { return P.resolve(); }, matchAll: function () { return P.resolve([]); }, openWindow: function (u) { return full.tabs.create({ url: u }); } };
   window.registration = { scope: BASE, showNotification: function (t, o) { return full.notifications.create({ title: t, message: (o && o.body) || '' }); }, unregister: function () { return P.resolve(true); } };
   // Réveil après une veille : comme Chrome, ni « install » ni « activate »
   if (!(OPT && OPT.wake)) addEventListener('load', function () { try { dispatchEvent(new Event('install')); dispatchEvent(new Event('activate')); } catch (e) {} });
   // Connexions ouvertes par l'arrière-plan : il ne dort pas tant qu'il y en a une
   try {
    r.ws = [];
    var trackConn = function (n) {
     var C0 = window[n]; if (typeof C0 !== 'function') return;
     var C = new Proxy(C0, { construct: function (t, a, nt) { var s = Reflect.construct(t, a, nt === C ? t : nt); r.ws = r.ws.filter(function (x) { return x.readyState < 2; }); r.ws.push(s); return s; } });
     window[n] = C;
    };
    trackConn('WebSocket'); trackConn('EventSource');
   } catch (e) {}
  }
  // Popup : sa taille suit son contenu, comme dans Chrome
  if (CTX === 'popup') {
   var send = function () { var d = document.documentElement, b = document.body; if (!b) return; call(ID, CTX, 'popup.size', [Math.max(d.scrollWidth, b.scrollWidth), Math.max(d.scrollHeight, b.scrollHeight)]); };
   addEventListener('load', function () { send(); try { new ResizeObserver(send).observe(document.body); } catch (e) {} });
  }
  // API propre à Opera : opr.sidebarAction, opr.addons
  try { if (!window.opr || !window.opr.sidebarAction) window.opr = { sidebarAction: api.sidebarAction, addons: api.management }; } catch (e) {}
  // Script de contenu dans son monde isolé : il se présente, pour recevoir messages et évènements
  if (CTX === 'content' && IP) { try { call(ID, CTX, 'content.hello', [window === window.top, location.href]).catch(function () {}); } catch (e) {} }
  return full;
 }
 return { api: api };
})();
""";
}
