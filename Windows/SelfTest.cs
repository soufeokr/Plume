using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Banc de test automatique des extensions : plume.exe --selftest &lt;dossier-sortie&gt; [--list liste.json]
/// [--parallel 3] [--timeout-min 20] [--only clé1,clé2].
///
/// Le chef d'orchestre (ce processus, sans moteur) lance pour chaque extension un Plume complet et isolé
/// (plume.exe --selftest-child, profil dans &lt;sortie&gt;/&lt;clé&gt;/profile via PLUME_PROFILE : jamais %AppData%\Plume).
/// Ce Plume installe l'extension par le vrai code d'installation (ChromeExtensions), attend son arrière-plan,
/// ouvre sa popup et sa page d'options hors écran (captures PNG, page blanche détectée), visite les pages
/// de test, vérifie ses scripts de contenu (mondes isolés présentés) et lance les vérifications propres à
/// l'extension (JavaScript évalué par DevTools). Tout est écrit dans &lt;sortie&gt;/report.json (et summary.md) ;
/// le code de sortie est toujours 0. Une extension qui plante ou bloque Plume est rapportée comme telle.
/// </summary>
public static partial class SelfTest
{
    // ───────── Liste des extensions et vérifications ─────────

    public sealed class Spec
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Identifiant du Chrome Web Store, « opera:&lt;slug&gt; », ou adresse d'une page du magasin.</summary>
        public string Source { get; set; } = "";
        public string[] Pages { get; set; } = Array.Empty<string>();
        public string[] Checks { get; set; } = Array.Empty<string>();
        /// <summary>
        /// Erreurs journalisées par l'extension elle-même dans n'importe quel navigateur (prouvé par son code), relevées à part
        /// (knownErrors) au lieu de faire échouer le test. Toujours accompagnées d'une vérification qui prouve que la fonction
        /// concernée marche (ex. grammarly-session).
        /// </summary>
        public string[] KnownErrors { get; set; } = Array.Empty<string>();
        /// <summary>Lancée à part, après toutes les autres (ex. Adblock Plus Opera, qui plantait Plume au démarrage).</summary>
        public bool Last { get; set; }
        public int TimeoutSec { get; set; } = 240;
        /// <summary>Profil combiné (SelfTest.Combined.cs) : toutes ces extensions dans un seul Plume, relancé avec ses données.</summary>
        public string[] Sources { get; set; } = Array.Empty<string>();
        /// <summary>Profil combiné : temps laissé aux extensions avant la première fermeture (listes de filtres, configuration distante).</summary>
        public int WarmupSec { get; set; } = 90;
        /// <summary>
        /// Erreurs de l'extension elle-même, identiques dans Chrome (vérifiées dans son code) : notées à part (knownErrors),
        /// elles ne font pas échouer le test. Une entrée ne doit jamais couvrir un défaut de Plume.
        /// </summary>
        public KnownError[] Known { get; set; } = Array.Empty<KnownError>();
    }

    /// <summary>Erreur connue : contexte (popup, options, bg, content ; vide = tous), expression régulière, explication.</summary>
    public sealed class KnownError
    {
        public string Ctx { get; set; } = "";
        public string Pattern { get; set; } = "";
        public string Why { get; set; } = "";
    }

    const string Example = "https://example.com/";
    const string YouTubeWatch = "https://www.youtube.com/watch?v=jNQXAC9IVRw";

    static List<Spec> DefaultList() => new()
    {
        new() { Key = "showdown-fr", Name = "Pokémon Showdown FR", Source = "jfnmkihlclfepcjmfeobaijabammoegd", Pages = new[] { "https://play.pokemonshowdown.com/" } },
        new() { Key = "premid", Name = "PreMiD", Source = "agjnjboanicjcpenljmaaigopkgdnihi", Pages = new[] { "https://www.youtube.com/" }, Known = new KnownError[] {
            // Rapport d'erreurs de PreMiD vers ses développeurs : Sentry s'arrête si l'adresse n'est pas chrome-extension://. Rien d'autre n'en dépend.
            new() { Ctx = "popup", Pattern = @"\[Sentry\] You cannot use Sentry\.init\(\) in a browser extension", Why = "envoi des rapports d'erreur de PreMiD à ses développeurs, coupé ; sans effet pour l'utilisateur" },
            // Premier lancement : sa page d'accueil enregistre la langue, et watchLanguageChanges() appelle i18next.changeLanguage()
            // dans l'arrière-plan avant son init() (this.store encore indéfini). Lu dans son code, pas essayé dans Chrome.
            new() { Ctx = "bg", Pattern = @"reading 'hasLanguageSomeTranslations'", Why = "PreMiD change de langue avant d'avoir préparé ses traductions, au premier lancement seulement" } } },
        new() { Key = "proton-pass", Name = "Proton Pass", TimeoutSec = 330, Source = "ghmbeldphafepmbegfdlkpapadhbakde", Pages = new[] { "https://account.proton.me/", Example }, Checks = new[] { "pass-installed" }, Known = new KnownError[] {
            // settings.js : sans compte connecté, la page n'affiche qu'un symbole d'attente au centre (« authorized ? réglages : icône »)
            new() { Ctx = "options", Pattern = "^page vide$", Why = "réglages de Proton Pass : seulement un symbole d'attente tant qu'aucun compte n'est connecté, identique dans Chrome" } } },
        new() { Key = "proton-vpn", Name = "Proton VPN", Source = "jplgfhpmjnbigmhklmmbgecoobifkmpa", Checks = new[] { "proxy" } },
        new() { Key = "ublock-origin", Name = "uBlock Origin (Opera, complet MV2)", Source = "opera:ublock", Pages = new[] { Example }, Checks = new[] { "block-ads", "ubo-ready" } },
        new() { Key = "ublock-lite", Name = "uBlock Origin Lite", Source = "ddkjiahejlhfcafbddmgiahcphecmpfh", Pages = new[] { Example }, Checks = new[] { "block-ads" } },
        new() { Key = "shazam", Name = "Shazam", Source = "mmioliijnhnoblpgimnlajmefafdfilb", Pages = new[] { YouTubeWatch }, Known = new KnownError[] {
            // popup.bundle.js : à la fin d'une écoute (silence, morceau trouvé ou non), terminateAndCleanup() fait r.close(),
            // puis la popup renvoie « stopRecording » et son écouteur refait r.close() sur le même AudioContext : rejet non
            // intercepté, dans Chrome aussi (close() d'un contexte déjà fermé → InvalidStateError).
            new() { Ctx = "popup", Pattern = @"InvalidStateError: Cannot close a closed AudioContext\.", Why = "double r.close() de Shazam (terminateAndCleanup puis stopRecording), identique dans Chrome" } } },
        new() { Key = "acrobat", Name = "Adobe Acrobat", Source = "efaidnbmnnnibpcajpcglclefindmkaj", Pages = new[] { Example }, Known = new KnownError[] {
            // Le service worker envoie lui-même par runtime.sendMessage (promesse sans catch) des messages destinés à ses pages
            // (getFloodgateFlag, page_switched, webpage_to_pdf_eligibility, pdf_viewer_registry_changed) alors qu'aucune n'est
            // ouverte (ni popup, ni panneau latéral, ni document hors écran) : Chrome rejette de même (« Receiving end does not exist »).
            new() { Ctx = "bg", Pattern = @"Could not establish connection\. Receiving end does not exist\.", Why = "messages du service worker d'Acrobat vers ses pages alors qu'aucune n'est ouverte, rejet identique dans Chrome" } } },
        new() { Key = "dark-reader", Name = "Dark Reader", Source = "eimadpbcbfnmbkopoojfekhnkhdbieeh", Pages = new[] { Example }, Checks = new[] { "dark-page" } },
        new() { Key = "bitwarden", Name = "Bitwarden", Source = "nngceckbapebfimnlniiiahkandclblb", Pages = new[] { Example }, Known = new KnownError[] {
            // Le service worker diffuse ses messages internes (BrowserApi.sendMessage → chrome.runtime.sendMessage, promesse non
            // interceptée) même quand aucune de ses pages n'est ouverte (popup fermée) : Chrome rejette de même, l'erreur
            // « Could not establish connection » apparaît aussi dans la console du service worker de Bitwarden sous Chrome.
            new() { Ctx = "bg", Pattern = @"Could not establish connection\. Receiving end does not exist\.", Why = "diffusion des messages internes du service worker de Bitwarden sans page ouverte, rejet identique dans Chrome" } } },
        new() { Key = "sponsorblock", Name = "SponsorBlock", Source = "mnjggcdmjocbbbhaepdhchncahnbgone", Pages = new[] { YouTubeWatch } },
        new() { Key = "tampermonkey", Name = "Tampermonkey", Source = "dhdgffkkebhmkfjojejmpbldmpobfkfo", Pages = new[] { Example } },
        new() { Key = "return-youtube-dislike", Name = "Return YouTube Dislike", Source = "gebbhagfogifgggkldgodflihgfeippi", Pages = new[] { YouTubeWatch } },
        new() { Key = "privacy-badger", Name = "Privacy Badger", Source = "pkehgijcmpdhfbdbbnkijodmdjhbjlgp", Pages = new[] { Example }, Checks = new[] { "block-ads" } },
        new() { Key = "vimium", Name = "Vimium", Source = "dbepggeogbaibhgnhhndojpepiihcmeb", Pages = new[] { Example } },
        new() { Key = "stylus", Name = "Stylus", Source = "clngdbkpkpeebahjckkjfobafhncgmne", Pages = new[] { Example } },
        new() { Key = "google-translate", Name = "Google Traduction", Source = "aapbdbdomjkkjkaonfhkkikfgjllcleb", Pages = new[] { "https://www.wikipedia.org/" } },
        // Grammarly : au premier démarrage, l'arrière-plan lit les cookies de session avant que sa page d'inscription (ouverte à
        // l'installation) ne les crée : « CSRFToken » et le 401 d'Iterable sont journalisés dans Chrome aussi. « Manage storage
        // timeout » vient d'un Promise.race dont le setTimeout n'est jamais annulé : il s'écrit 3 s après chaque lecture, même
        // réussie. La vérification grammarly-session prouve ensuite que la session (cookies du site → extension) fonctionne.
        new() { Key = "grammarly", Name = "Grammarly", Source = "kbfnbcaeplbcioakkpcpgfkobkghlhen", Pages = new[] { Example }, Checks = new[] { "grammarly-session" },
                KnownErrors = new[] { "failed to read a CSRFToken cookie", "Failed to get Iterable client access token 401", "SideEffect getting Iterable client access token failed: bgFirstStart 401", "Manage storage timeout to get" } },
        new() { Key = "adblock-plus-opera", Name = "Adblock Plus (Opera)", Source = "opera:adblock-plus", Pages = new[] { Example }, Checks = new[] { "block-ads-easylist" }, Last = true, TimeoutSec = 300 },
        new() { Key = BrowserKey, Name = "Le navigateur lui-même", Source = "", TimeoutSec = 520, Last = true },
        new() { Key = PageKey, Name = "Défilement et vidéos, comparés à Chrome et Edge", Source = "", TimeoutSec = 300, Last = true },
        new() { Key = MemoryKey, Name = "Mémoire, comparée à Chrome et Edge", Source = "", TimeoutSec = 380, Last = true },
        // Les 9 extensions de l'utilisateur ensemble, Plume fermé puis relancé avec ses données (SelfTest.Combined.cs)
        CombinedSpec(),
    };

    /// <summary>Vérification propre à une extension : code JS (avec return) qui rend {ok, msg}, dans la page ou l'arrière-plan.</summary>
    sealed record Check(string World, string? Url, string Js);

    static readonly Dictionary<string, Check> Checks = new()
    {
        // Proton Pass : la page de connexion de Proton lui parle par externally_connectable (sans se connecter à un compte)
        ["pass-installed"] = new("main", "https://account.proton.me/", """
            if (!window.chrome || !chrome.runtime || typeof chrome.runtime.sendMessage !== 'function')
              return { ok: false, msg: 'chrome.runtime.sendMessage absent de la page (typeof chrome = ' + typeof window.chrome + ')' };
            return await new Promise(function (r) {
              setTimeout(function () { r({ ok: false, msg: 'pas de réponse en 10 s' }); }, 10000);
              try {
                chrome.runtime.sendMessage('ghmbeldphafepmbegfdlkpapadhbakde', { type: 'pass-installed' }, function (res) {
                  var le = chrome.runtime.lastError;
                  if (le) r({ ok: false, msg: 'lastError : ' + (le.message || le) });
                  else r({ ok: !!res && typeof res === 'object', msg: 'réponse : ' + String(JSON.stringify(res)).slice(0, 200) });
                });
              } catch (e) { r({ ok: false, msg: 'exception : ' + e }); }
            });
            """),
        // Bloqueurs : requêtes vers des régies connues depuis la page (fetch et balise script), avec un contrôle réseau.
        // Verdict final en C# (BlockVerdict) : une requête bloquée OU redirigée vers une ressource locale de l'extension
        // (« surrogate » de uBlock Origin : adsbygoogle.js neutralisé…) compte comme neutralisée, comme dans Chrome.
        ["block-ads"] = new("main", Example, BlockAdsJs),
        // Listes par défaut d'Adblock Plus (EasyList, ABP, publicités acceptables) : seule la régie publicitaire est visée,
        // Google Analytics (EasyPrivacy) et gpt.js (publicités acceptables) passent aussi dans Chrome
        ["block-ads-easylist"] = new("main", Example, BlockAdsJs),
        // Grammarly : la session créée par sa page d'inscription (cookies de grammarly.com) est vue par l'extension, et ses
        // appels authentifiés passent (jeton OAuth : réseau des extensions avec les cookies du navigateur)
        ["grammarly-session"] = new("bg", null, """
            var get = function (n) { return new Promise(function (r) { chrome.cookies.get({ url: 'https://grammarly.com/', name: n }, function (c) { r(c); }); }); };
            var g = null, t = null;
            for (var i = 0; i < 20 && !(g && t); i++) { g = await get('grauth'); t = await get('csrf-token'); if (!(g && t)) await new Promise(function (r) { setTimeout(r, 1000); }); }
            var info = await fetch('https://auth.grammarly.com/auth/v4/api/userinfo', { method: 'POST', credentials: 'include', headers: { 'x-csrf-token': t ? t.value : '' } }).then(function (r) { return r.status; }, function (e) { return 'échec ' + e; });
            return { ok: !!g && !!t && typeof info === 'number' && info < 500, msg: 'cookie grauth : ' + !!g + ', csrf-token : ' + !!t + ', userinfo (avec cookies) : ' + info };
            """),
        // uBlock Origin complet : moteur prêt à filtrer et listes chargées, dans l'arrière-plan (diagnostic de block-ads)
        ["ubo-ready"] = new("bg", null, """
            var u = self.µBlock;
            if (!u) return { ok: false, msg: 'µBlock absent de l\'arrière-plan' };
            for (var i = 0; i < 40 && !u.readyToFilter; i++) await new Promise(function (r) { setTimeout(r, 500); });
            var sel = (u.selectedFilterLists || []).length, avail = Object.keys(u.availableFilterLists || {}).length;
            return { ok: !!u.readyToFilter && sel > 0, msg: 'prêt : ' + !!u.readyToFilter + ', listes choisies ' + sel + '/' + avail + ', onglets suivis ' + (u.pageStores ? Array.from(u.pageStores.keys()).join('/') : '?') + ', requêtes ' + JSON.stringify(u.requestStats || null) + ', ' + JSON.stringify(u.supportStats || {}).slice(0, 300) };
            """),
        // Dark Reader : fond de la page sombre
        ["dark-page"] = new("main", Example, """
            var pick = function (el) { if (!el) return null; var m = (getComputedStyle(el).backgroundColor.match(/[\d.]+/g) || []).map(Number); return m.length >= 3 && (m.length < 4 || m[3] > 0) ? m : null; };
            var c, L, dr;
            for (var i = 0; i < 20; i++) {
              c = pick(document.body) || pick(document.documentElement) || [255, 255, 255];
              L = (0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2]) / 255;
              dr = !!document.querySelector('style.darkreader') || document.documentElement.hasAttribute('data-darkreader-mode') || document.documentElement.hasAttribute('data-darkreader-scheme');
              if (L < 0.35) break;
              await new Promise(function (r) { setTimeout(r, 500); });
            }
            return { ok: L < 0.35, msg: 'fond rgb(' + c.slice(0, 3).join(',') + '), luminance ' + L.toFixed(2) + ', styles Dark Reader : ' + dr };
            """),
        // Proton VPN : chrome.proxy dans l'arrière-plan (aller-retour des réglages) et effet réel sur le réseau, par les deux
        // chemins : fetch de l'arrière-plan (réseau des extensions, ExtensionCors) et image (réseau des pages, comme un onglet).
        // Puis un proxy factice qui exige une authentification (407) : les identifiants viennent de webRequest.onAuthRequired.
        ["proxy"] = new("bg", null, """
            var p = chrome.proxy;
            if (!p || !p.settings || typeof p.settings.get !== 'function') return { ok: false, msg: 'chrome.proxy absent ou incomplet' };
            var call = function (fn, arg) { return new Promise(function (r) { var done = false; try { fn.call(p.settings, arg, function (x) { done = true; var le = chrome.runtime.lastError; r({ v: x, e: le && (le.message || String(le)) }); }); } catch (e) { r({ e: 'exception ' + e }); } setTimeout(function () { if (!done) r({ e: 'pas de réponse en 5 s' }); }, 5000); }); };
            // Un site différent par phase : jamais une connexion déjà ouverte (keep-alive, H2) réutilisée d'une phase à l'autre
            var net = function (host) { var c = new AbortController(); setTimeout(function () { c.abort(); }, 15000); return fetch('https://' + host + '/?' + Date.now(), { cache: 'no-store', mode: 'no-cors', signal: c.signal }).then(function () { return 'chargé'; }, function () { return 'échec'; }); };
            var img = function (src) { return new Promise(function (r) { var i = new Image(); i.onload = function () { r('chargé'); }; i.onerror = function () { r('échec'); }; i.src = src + '?' + Date.now(); setTimeout(function () { r('délai'); }, 15000); }); };
            var fixed = function (port) { return { value: { mode: 'fixed_servers', rules: { singleProxy: { scheme: 'http', host: '127.0.0.1', port: port }, bypassList: ['<local>'] } }, scope: 'regular' }; };
            var before = await call(p.settings.get, {});
            var set = await call(p.settings.set, fixed(9));
            var after = await call(p.settings.get, {});
            await new Promise(function (r) { setTimeout(r, 500); });
            var through = await net('example.org'), throughImg = await img('https://www.wikipedia.org/static/favicon/wikipedia.ico');
            await call(p.settings.clear, { scope: 'regular' });
            await new Promise(function (r) { setTimeout(r, 500); });
            var direct = await net('example.com'), directImg = await img('https://www.wikipedia.org/static/favicon/wikipedia.ico');
            var roundTrip = !!(after.v && after.v.value && after.v.value.mode === 'fixed_servers');
            var applied = through === 'échec' && throughImg === 'échec' && direct === 'chargé' && directImg === 'chargé';
            var hasAuth = !!(chrome.webRequest && chrome.webRequest.onAuthRequired && typeof chrome.webRequest.onAuthRequired.addListener === 'function');
            var authMsg = 'onAuthRequired absent', authOk = false;
            if (hasAuth) {
              var asked = 0;
              var l = function (d, cb) { if (!d.isProxy || !d.challenger || d.challenger.port !== __AUTH_PORT__) { if (cb) cb({}); return {}; } asked++; var c = { authCredentials: { username: 'plume', password: 'selftest' } }; if (cb) cb(c); return c; };
              chrome.webRequest.onAuthRequired.addListener(l, { urls: ['<all_urls>'] }, ['asyncBlocking']);
              await call(p.settings.set, fixed(__AUTH_PORT__));
              await new Promise(function (r) { setTimeout(r, 500); });
              var aNet = await net('example.net'), aImg = await img('https://www.google.com/favicon.ico');
              await call(p.settings.clear, { scope: 'regular' });
              chrome.webRequest.onAuthRequired.removeListener(l);
              authOk = aNet === 'chargé' && aImg === 'chargé' && asked > 0;
              authMsg = 'proxy à authentification : fetch ' + aNet + ', image ' + aImg + ', identifiants demandés ' + asked + ' fois';
            }
            return { ok: roundTrip && applied && authOk, msg: 'get avant = ' + String(JSON.stringify(before)).slice(0, 120) + ' ; set = ' + String(JSON.stringify(set)).slice(0, 80) +
              ' ; get après = ' + String(JSON.stringify(after)).slice(0, 120) + ' ; proxy mort : fetch ' + through + ', image ' + throughImg + ' ; après clear : fetch ' + direct + ', image ' + directImg +
              ' ; appliqué au réseau : ' + applied + ' ; ' + authMsg };
            """),
    };

    const string BlockAdsJs = """
        var f = function (u) { return fetch(u, { mode: 'no-cors', cache: 'no-store' }).then(function () { return 'chargé'; }, function () { return 'bloqué'; }); };
        var s = function (u) { return new Promise(function (r) { var el = document.createElement('script'); el.src = u; el.onload = function () { r('chargé'); }; el.onerror = function () { r('bloqué'); }; document.head.appendChild(el); setTimeout(function () { r('délai'); }, 8000); }); };
        var ctl = await f('https://www.wikipedia.org/static/favicon/wikipedia.ico?' + Date.now());
        var urls = ['https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js', 'https://www.google-analytics.com/analytics.js', 'https://securepubads.g.doubleclick.net/tag/js/gpt.js'];
        var hosts = [];
        for (var i = 0; i < urls.length; i++) {
          var a = await f(urls[i] + '?t=' + Date.now()), b = await s(urls[i] + '?s=' + Date.now());
          hosts.push({ host: new URL(urls[i]).host, fetch: a, script: b });
        }
        return { ok: false, msg: 'verdict en C#', data: { control: ctl, hosts: hosts } };
        """;

    /// <summary>Pages candidates quand la liste n'en donne pas : la première où l'extension a des scripts de contenu.</summary>
    static readonly string[] CandidatePages = { Example, "https://www.wikipedia.org/", YouTubeWatch };

    static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly JsonSerializerOptions JsonIn = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // ───────── Chef d'orchestre (sans moteur) ─────────

    public static int Orchestrate(string[] args)
    {
        string Opt(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
        var outDir = Path.GetFullPath(args.Length > 1 && !args[1].StartsWith("--") ? args[1] : "selftest-out");
        Directory.CreateDirectory(outDir);
        var started = DateTime.UtcNow;
        var orchestratorLog = Path.Combine(outDir, "selftest.log");
        void Note(string line) { try { File.AppendAllText(orchestratorLog, $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}"); } catch { } }
        try
        {
            int parallel = Math.Clamp(int.TryParse(Opt("--parallel", "3"), out var pv) ? pv : 3, 1, 8);
            double globalMin = double.TryParse(Opt("--timeout-min", "20"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gm) ? gm : 20;
            var deadline = started + TimeSpan.FromMinutes(globalMin);
            var listFile = Opt("--list", "");
            var list = listFile != "" ? JsonSerializer.Deserialize<List<Spec>>(File.ReadAllText(listFile), JsonIn) ?? new() : DefaultList();
            var only = Opt("--only", "");
            if (only != "") { var keys = only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); list = list.Where(s => keys.Contains(s.Key)).ToList(); }
            foreach (var s in list.Where(s => s.Key == "")) s.Key = Regex.Replace(s.Source.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            File.WriteAllText(Path.Combine(outDir, "extensions.json"), JsonSerializer.Serialize(list, JsonOut));
            Note($"Banc de test : {list.Count} extensions, {parallel} en parallèle, délai global {globalMin} min");

            var results = new Dictionary<string, JsonObject>();
            var gate = new object();
            void RunOne(Spec spec)
            {
                JsonObject r;
                if (DateTime.UtcNow + TimeSpan.FromSeconds(30) > deadline)
                    r = new JsonObject { ["key"] = spec.Key, ["name"] = spec.Name, ["source"] = spec.Source, ["status"] = "NON TESTÉE", ["problems"] = new JsonArray("délai global du banc dépassé : pas lancée") };
                else if (spec.Key == MemoryKey) r = RunMemory(spec, outDir, deadline, Note);
                else r = spec.Sources.Length > 0 ? RunCombined(spec, outDir, deadline, Note) : RunChild(spec, outDir, deadline, Note);
                lock (gate) results[spec.Key] = r;
                lock (gate) WriteReport(outDir, list, results, started, partial: true);
            }
            var normal = list.Where(s => !s.Last).ToList();
            Parallel.ForEach(normal, new ParallelOptions { MaxDegreeOfParallelism = parallel }, RunOne);
            // Les extensions « à part » (qui peuvent planter Plume) : une par une, à la fin
            foreach (var s in list.Where(s => s.Last)) RunOne(s);
            lock (gate) WriteReport(outDir, list, results, started, partial: false);
            Note("Terminé");
        }
        catch (Exception ex)
        {
            Note("Erreur du banc : " + ex);
            try { File.WriteAllText(Path.Combine(outDir, "selftest-error.txt"), ex.ToString()); } catch { }
        }
        return 0; // le résultat est dans report.json
    }

    /// <summary>Lance un Plume isolé pour une extension, attend (délai borné) et lit son résultat.</summary>
    static JsonObject RunChild(Spec spec, string outDir, DateTime deadline, Action<string> note)
    {
        var dir = Path.Combine(outDir, spec.Key);
        var profile = Path.Combine(dir, "profile");
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "ext-trace.txt"), "on");
        File.WriteAllText(Path.Combine(dir, "spec.json"), JsonSerializer.Serialize(spec, JsonOut));
        var sw = Stopwatch.StartNew();
        int timeout = (int)Math.Min(TimeSpan.FromSeconds(spec.TimeoutSec + 45).TotalMilliseconds, Math.Max(30_000, (deadline - DateTime.UtcNow).TotalMilliseconds));
        note($"{spec.Key} : lancement (délai {timeout / 1000} s)");
        int? exitCode = null;
        bool killed = false;
        string? startError = null;
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, "--selftest-child") { UseShellExecute = false, WorkingDirectory = dir };
            psi.Environment["PLUME_PROFILE"] = profile;
            psi.Environment["PLUME_SELFTEST"] = dir;
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(timeout))
            {
                killed = true;
                try { p.Kill(entireProcessTree: true); } catch { }
                p.WaitForExit(10_000);
            }
            try { exitCode = p.ExitCode; } catch { }
        }
        catch (Exception ex) { startError = ex.Message; }
        // Laisse les processus du moteur se fermer avant de lire les fichiers du profil
        Thread.Sleep(1500);

        JsonObject r;
        try { r = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "result.json")))!.AsObject(); }
        catch { r = new JsonObject { ["key"] = spec.Key, ["name"] = spec.Name, ["source"] = spec.Source }; }
        r["durationSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
        r["exitCode"] = exitCode;
        var problems = r["problems"] as JsonArray ?? new JsonArray();
        bool finished = r["finished"]?.GetValue<bool>() == true;
        if (startError != null) problems.Add(JsonValue.Create("lancement impossible : " + startError));
        if (killed) problems.Add(JsonValue.Create($"Plume bloqué : arrêté au bout de {timeout / 1000} s (dernière étape : {r["step"]?.GetValue<string>() ?? "démarrage"})"));
        else if (!finished && startError == null && r["status"]?.ToString() != "BLOCAGE") problems.Add(JsonValue.Create($"Plume s'est fermé en plein test (code {exitCode?.ToString() ?? "?"}, dernière étape : {r["step"]?.GetValue<string>() ?? "démarrage"}) : plantage probable"));
        var crash = Path.Combine(profile, "crash.txt");
        if (File.Exists(crash)) { var c = File.ReadAllText(crash); r["crashTxt"] = c.Length > 6000 ? c[..6000] + "…" : c; }
        var log = Path.Combine(profile, "ext-install.log");
        try
        {
            if (File.Exists(log + ".old")) File.Copy(log + ".old", Path.Combine(dir, "ext-install.old.log"), true);
            if (File.Exists(log))
            {
                File.Copy(log, Path.Combine(dir, "ext-install.log"), true);
                if (!finished) r["logTail"] = new JsonArray(File.ReadLines(log).TakeLast(60).Select(l => (JsonNode?)JsonValue.Create(Trunc(l, 400))).ToArray());
            }
        }
        catch { }
        r["problems"] = problems;
        if (!finished || killed || startError != null) r["status"] = r["installed"]?.GetValue<bool>() == true ? "PLANTAGE/BLOCAGE" : "ÉCHEC";
        r.Remove("finished");
        // Diagnostic (PLUME_SELFTEST_KEEPEXT) : les fichiers de l'extension installée sont gardés dans <sortie>/<clé>/ext
        if (Environment.GetEnvironmentVariable("PLUME_SELFTEST_KEEPEXT") is { Length: > 0 })
        {
            try
            {
                var extRoot = Directory.EnumerateFiles(profile, "manifest.json", SearchOption.AllDirectories).Select(Path.GetDirectoryName).FirstOrDefault(d => d != null && Path.GetFileName(Path.GetDirectoryName(d)!) == "ext");
                if (extRoot != null)
                    foreach (var f in Directory.EnumerateFiles(extRoot, "*", SearchOption.AllDirectories))
                    {
                        var dest = Path.Combine(dir, "ext", Path.GetRelativePath(extRoot, f));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.Copy(f, dest, true);
                    }
            }
            catch { }
        }
        // Le profil (cache du moteur : des centaines de Mo) n'est pas gardé dans l'artefact
        for (int i = 0; i < 5; i++)
        {
            try { Directory.Delete(profile, true); break; } catch { Thread.Sleep(1000); }
        }
        note($"{spec.Key} : {r["status"]} en {sw.Elapsed.TotalSeconds:0} s");
        return r;
    }

    static void WriteReport(string outDir, List<Spec> list, Dictionary<string, JsonObject> results, DateTime started, bool partial)
    {
        var exts = new JsonArray();
        var combined = new JsonArray();
        foreach (var s in list) if (results.TryGetValue(s.Key, out var r)) (s.Sources.Length > 0 ? combined : exts).Add(r.DeepClone());
        // Profil combiné : chaque extension comparée à son test seul (même banc), pour isoler les problèmes d'interaction
        foreach (var c in combined.OfType<JsonObject>()) CompareWithSingle(c, list, results);
        var report = new JsonObject
        {
            ["generated"] = DateTime.UtcNow.ToString("o"),
            ["plumeVersion"] = typeof(SelfTest).Assembly.GetName().Version?.ToString(),
            ["partial"] = partial,
            ["durationSec"] = Math.Round((DateTime.UtcNow - started).TotalSeconds),
            ["summary"] = new JsonArray(list.Select(s => (JsonNode?)new JsonObject
            {
                ["key"] = s.Key,
                ["status"] = results.TryGetValue(s.Key, out var r) ? r["status"]?.DeepClone() : "EN ATTENTE",
                ["problems"] = results.TryGetValue(s.Key, out var r2) ? r2["problems"]?.DeepClone() : null,
            }).ToArray()),
            ["extensions"] = exts,
            ["combined"] = combined,
        };
        AtomicWrite(Path.Combine(outDir, "report.json"), report.ToJsonString(JsonOut));

        var md = new StringBuilder("# Banc de test des extensions\n\n");
        md.Append($"Plume {report["plumeVersion"]} — {DateTime.Now:yyyy-MM-dd HH:mm} — {(partial ? "EN COURS" : "terminé")} en {report["durationSec"]} s\n\n");
        md.Append("| Extension | Statut | Install. | Arrière-plan | Popup | Options | Scripts de contenu | Vérifications | Erreurs | Problèmes |\n|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var s in list.Where(s => s.Sources.Length == 0))
        {
            if (!results.TryGetValue(s.Key, out var r)) { md.Append($"| {s.Name} | en attente |||||||||\n"); continue; }
            string V(string k) => r[k]?.ToString() ?? "";
            var probs = (r["problems"] as JsonArray)?.Select(p => p?.ToString() ?? "").Take(6) ?? Enumerable.Empty<string>();
            md.Append($"| {s.Name} ({s.Key}) | {V("status")} | {(r["installed"]?.GetValue<bool>() == true ? "oui " + V("version") : "non")} | {r["background"]?["status"]} | {r["popup"]?["status"]} | {r["options"]?["status"]} | {V("contentSummary")} | {V("checksSummary")} | {V("errorCount")} | {Md(string.Join(" ; ", probs))} |\n");
        }
        foreach (var c in combined.OfType<JsonObject>()) CombinedMarkdown(md, c);
        AtomicWrite(Path.Combine(outDir, "summary.md"), md.ToString());
    }

    static string Md(string s) => Trunc(s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " "), 900);

    static void AtomicWrite(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    // ───────── Plume isolé qui teste une extension (--selftest-child) ─────────

    static string _dir = "";
    static Spec _spec = new();
    /// <summary>Phase du profil combiné (1 = installation, 2 = relance et tests, 3 = relance avec l'ancien identifiant d'ABP) ; 0 = test d'une extension.</summary>
    static int _phase;
    static string ResultFile => _phase > 0 ? $"result-p{_phase}.json" : "result.json";
    static readonly JsonObject Result = new();
    static readonly object ResultLock = new();
    static readonly List<string> Crashes = new();
    static System.Threading.Timer? _watchdog;

    static void Set(string key, JsonNode? value) { lock (ResultLock) { Result[key] = value; } Save(); }

    static void Step(string name)
    {
        Set("step", name);
        ChromeExtensions.Log("SELFTEST étape : " + name);
    }

    static int _saveErrors;

    static void Save()
    {
        if (_dir == "") return;
        try
        {
            string text;
            lock (ResultLock) text = Result.ToJsonString(JsonOut);
            lock (ResultLock) AtomicWrite(Path.Combine(_dir, ResultFile), text);
        }
        catch (Exception ex)
        {
            // Une seule fois par cause : le banc doit dire pourquoi son rapport n'avance plus
            if (Interlocked.Increment(ref _saveErrors) <= 3) ChromeExtensions.Log("SELFTEST rapport non écrit : " + ex);
        }
    }

    /// <summary>Réglages du Plume de test : le bloqueur de Plume coupé (il fausserait les tests des bloqueurs), pas d'écran d'accueil.</summary>
    public static void PrepareSettings(Settings s)
    {
        _dir = Environment.GetEnvironmentVariable("PLUME_SELFTEST") ?? Settings.Folder;
        _phase = int.TryParse(Environment.GetEnvironmentVariable("PLUME_SELFTEST_PHASE"), out var ph) ? ph : 0;
        try { _spec = JsonSerializer.Deserialize<Spec>(File.ReadAllText(Path.Combine(_dir, "spec.json")), JsonIn) ?? new(); } catch { }
        lock (ResultLock)
        {
            Result["key"] = _spec.Key;
            Result["name"] = _spec.Name;
            Result["source"] = _spec.Source;
            Result["finished"] = false;
            if (_phase > 0) Result["phase"] = _phase;
        }
        try { File.WriteAllText(Path.Combine(Settings.Folder, "ext-trace.txt"), "on"); } catch { }
        s.AdBlock = false;
        s.SplashScreen = false;
        s.RestoreSession = false;
        s.HardwareAcceleration = false;
        s.ForceDarkAllSites = false;
        s.DarkSites = false;
        if (_spec.Key is BrowserKey or PageKey) BrowserSettings(s); // le navigateur lui-même (SelfTest.Browser.cs)
        if (_spec.Key == MemoryKey) MemorySettings(s); // SelfTest.Memory.cs
        if (_spec.Sources.Length > 0) CombinedSettings(s); // réglages proches de ceux de l'utilisateur (SelfTest.Combined.cs)
        s.Save();
        Step("démarrage");
        // Filet ultime : quoi qu'il arrive, le Plume de test se ferme avant que le chef d'orchestre ne le tue
        _watchdog = new System.Threading.Timer(_ =>
        {
            AddProblem("délai de l'extension dépassé pendant l'étape « " + (Result["step"]?.ToString() ?? "?") + " »");
            Finish("BLOCAGE");
        }, null, TimeSpan.FromSeconds(Math.Max(60, _spec.Sources.Length > 0 ? PhaseTimeoutSec(_spec, _phase) : _spec.TimeoutSec)), Timeout.InfiniteTimeSpan);
    }

    public static void NoteCrash(string text)
    {
        lock (Crashes) Crashes.Add(Trunc(text, 3000));
        lock (ResultLock) Result["exceptions"] = new JsonArray(Crashes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
        Save();
    }

    public static void ChildFatal(string message)
    {
        AddProblem(message);
        Finish("ÉCHEC", exit: false);
    }

    static void AddProblem(string p)
    {
        lock (ResultLock)
        {
            if (Result["problems"] is not JsonArray a) Result["problems"] = a = new JsonArray();
            a.Add(JsonValue.Create(p));
        }
        Save();
    }

    static int _finished;

    static void Finish(string? forcedStatus, bool exit = true)
    {
        if (Interlocked.Exchange(ref _finished, 1) == 1) return;
        ChromeExtensions.FlushLog();
        try { CollectLog(); } catch (Exception ex) { AddProblem("lecture du journal impossible : " + ex.Message); }
        lock (ResultLock)
        {
            if (Result["problems"] is not JsonArray problems) Result["problems"] = problems = new JsonArray();
            Result["status"] = forcedStatus ?? (problems.Count == 0 ? "OK" : "ÉCHEC");
            Result["finished"] = forcedStatus != "BLOCAGE";
        }
        Save();
        ChromeExtensions.FlushLog();
        if (exit) Environment.Exit(0);
    }

    public static void StartChild()
    {
        Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_spec.Sources.Length > 0) { await RunCombinedChildAsync(); return; } // ferme Plume lui-même (SelfTest.Combined.cs)
            try { if (_spec.Key == BrowserKey) await RunBrowserAsync(); else if (_spec.Key == PageKey) await RunPageOnlyAsync(); else if (_spec.Key == MemoryKey) await RunMemoryAsync(); else await RunChildAsync(); }
            catch (Exception ex) { AddProblem("erreur du banc : " + ex); }
            Finish(null);
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs, int pollMs = 250)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { if (condition()) return true; } catch { }
            await Task.Delay(pollMs);
        }
        try { return condition(); } catch { return false; }
    }

    static async Task RunChildAsync()
    {
        var spec = _spec;
        Step("fenêtre");
        if (!await WaitUntil(() => Application.Current.MainWindow is MainWindow { IsLoaded: true }, 60_000)) { AddProblem("la fenêtre de Plume ne s'est pas ouverte"); return; }
        var main = (MainWindow)Application.Current.MainWindow;
        // Fermeture de la fenêtre pendant le test (dernier onglet fermé, page qui demande à fermer…) : refusée et notée
        main.Closing += (_, e) =>
        {
            if (_finished == 1) return;
            e.Cancel = true;
            AddProblem("Plume a voulu fermer sa fenêtre pendant l'étape « " + (Result["step"]?.ToString() ?? "?") + " » : " + Trunc(Environment.StackTrace, 1500));
        };
        if (!await WaitUntil(() => ExtensionHost.SelfTestReady, 30_000)) { AddProblem("le système d'extensions n'a pas démarré"); return; }

        // ── Installation par le vrai code de Plume ──
        Step("installation");
        var source = spec.Source.StartsWith("opera:", StringComparison.OrdinalIgnoreCase)
            ? "https://addons.opera.com/extensions/details/" + spec.Source[6..] + "/" : spec.Source;
        var target = ChromeExtensions.StoreDownload(source);
        if (target == null) { Set("installed", false); AddProblem("source invalide : " + spec.Source); return; }
        Set("id", target.Value.Id);
        var tabsBefore = main.ExtTabs().ToHashSet();
        try
        {
            var install = ChromeExtensions.InstallFromStoreAsync(source);
            int limit = Math.Clamp(_spec.TimeoutSec - 90, 60, 200);
            if (await Task.WhenAny(install, Task.Delay(limit * 1000)) != install) throw new TimeoutException($"installation bloquée ({limit} s)");
            await install;
        }
        catch (Exception ex)
        {
            Set("installed", false);
            Set("installError", ex.Message);
            AddProblem("installation : " + ex.Message);
            return;
        }
        var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == target.Value.Id);
        if (ext == null) { Set("installed", false); AddProblem("installée mais absente de la liste des extensions"); return; }
        int mv = 0;
        try { using var mdoc = JsonDocument.Parse(ext.ManifestJson); if (mdoc.RootElement.TryGetProperty("manifest_version", out var mve)) mv = mve.GetInt32(); } catch { }
        Set("installed", true);
        Set("name", ext.Name);
        Set("version", ext.Version);
        Set("manifestVersion", mv);
        Set("support", ext.Support);
        Set("contentScripts", ext.Scripts.Count);

        // ── Arrière-plan ──
        Step("arrière-plan");
        var bgReport = new JsonObject();
        ChromiumWebBrowser? bg = null;
        if (ext.Background == null) bgReport["status"] = "aucun";
        else
        {
            bgReport["kind"] = ext.Background.ServiceWorker != null ? "service_worker" : ext.Background.Page != null ? "page" : "scripts";
            bool exists = await WaitUntil(() => (bg = ExtensionHost.SelfTestBackground(ext.Id)) is { IsBrowserInitialized: true }, 30_000);
            if (!exists) { bgReport["status"] = "ABSENT"; AddProblem("arrière-plan : page cachée non créée"); }
            else
            {
                // L'arrière-plan peut être recréé pendant l'attente (runtime.reload : uBlock Origin redémarre une fois au premier
                // lancement) : on sonde toujours la page d'arrière-plan actuelle, et on recommence si elle a changé
                // API lue par la référence gardée par Plume (__plumeSelfTestApi) : Proton Pass masque volontairement chrome et
                // browser dans son arrière-plan (Proxy qui rend undefined, comme dans Chrome) ; « masked » le signale
                const string probeJs = "(function(){var a=window.__plumeSelfTestApi||window.chrome,g=window.chrome,rt=a&&a.runtime;" +
                    "return {ready: document.readyState, url: location.href, chrome: typeof g, runtime: typeof rt, id: (rt && rt.id) || null, browserId: (window.browser && browser.runtime && browser.runtime.id) || null, manifest: !!(rt && rt.getManifest && rt.getManifest().name), " +
                    "masked: !!(window.__plumeSelfTestApi && (!g || g !== window.__plumeSelfTestApi) && !(g && g.runtime)), browserType: typeof window.browser, nav: (performance.getEntriesByType('navigation')[0] || {}).type};})()";
                (JsonNode? Value, string? Error) probe = (null, "page pas prête");
                int recreated = 0;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    bg = ExtensionHost.SelfTestBackground(ext.Id) ?? bg;
                    var seen = bg;
                    await WaitUntil(() => bg!.IsBrowserInitialized, 15_000);
                    for (var t0 = Stopwatch.StartNew(); t0.ElapsedMilliseconds < 30_000;)
                    {
                        if ((await EvalAsync(bg!, "document.readyState", 3000)).Value?.ToString() == "complete") break;
                        await Task.Delay(500);
                    }
                    await Task.Delay(4000); // initialisation de l'extension (stockage, règles…)
                    if (ExtensionHost.SelfTestBackground(ext.Id) is { } now && now != seen) { recreated++; continue; }
                    probe = await EvalAsync(bg!, probeJs, 8000);
                    if (ExtensionHost.SelfTestBackground(ext.Id) is { } now2 && now2 != seen) { recreated++; continue; }
                    break;
                }
                if (recreated > 0) bgReport["recreated"] = recreated;
                bgReport["probe"] = probe.Value?.DeepClone();
                if (probe.Error != null) bgReport["probeError"] = probe.Error;
                bool ok = probe.Value is JsonObject po && po["ready"]?.ToString() == "complete" && po["id"]?.ToString() == ext.Id && po["manifest"]?.GetValue<bool>() == true;
                bgReport["status"] = ok ? "OK" : "ÉCHEC";
                if (!ok) AddProblem("arrière-plan : pas prêt ou API absente (" + (probe.Error ?? probe.Value?.ToJsonString() ?? "?") + ")");
            }
        }
        bgReport["offscreen"] = ExtensionHost.SelfTestHasOffscreen(ext.Id);
        Set("background", bgReport);
        // Onglets ouverts tout seuls par l'extension (page de bienvenue…) : chargés comme chez un utilisateur (la page de
        // bienvenue peut créer la session anonyme de l'extension : cookies de Grammarly…), notés puis fermés
        var opened = main.ExtTabs().Where(t => !tabsBefore.Contains(t)).ToList();
        if (opened.Count > 0)
        {
            await WaitUntil(() => opened.All(t => t.RawUrl != "" && !t.IsLoading), 25_000, 300);
            await Task.Delay(3000);
        }
        Set("tabsOpenedByExtension", new JsonArray(opened.Select(t => (JsonNode?)JsonValue.Create(t.RawUrl)).ToArray()));
        foreach (var t in opened) { try { if (main.ExtTabs().Count() > 1) main.ExtClose(t); } catch { } }

        // ── Popup et options, hors écran ──
        Step("popup");
        // Comme l'utilisateur : la popup s'ouvre au-dessus d'un site (onglet actif), pas de la page d'accueil de Plume
        // (Adblock Plus y lit l'état du site ; sur une page interne, son arrière-plan ne répond rien)
        BrowserTab? under = null;
        if (ext.Popup != null)
        {
            try
            {
                under = await main.ExtCreateTab(Example, true);
                await WaitUntil(() => (under.Browser?.Address ?? "").StartsWith(Example, StringComparison.OrdinalIgnoreCase) && !under.IsLoading, 20_000, 300);
                await Task.Delay(1500);
            }
            catch { }
        }
        Set("popup", ext.Popup == null ? new JsonObject { ["status"] = "aucune" } : await TestPageAsync(ext, ext.Popup, "popup", 400, 600));
        // La vraie fenêtre, ouverte par le bouton, et le panneau du puzzle
        var windowChecks = new List<JsonObject>();
        { Step("fenêtre d'action"); windowChecks.Add(await PopupWindowTestAsync(main, ext, "fenetre-" + spec.Key)); }
        Step("panneau des extensions");
        windowChecks.Add(await PanelTestAsync(main));
        Set("captures", Shots.DeepClone());
        if (under != null) { try { if (main.ExtTabs().Count() > 1) main.ExtClose(under); } catch { } }
        Step("options");
        // Plume ouvre toujours la page d'options dans un onglet (ExtensionHost.OpenOptions) : elle est testée là, avec son
        // onglet (sender.tab), comme l'utilisateur la voit
        Set("options", ext.Options == null ? new JsonObject { ["status"] = "aucune" } : await TestOptionsTabAsync(main, ext, ext.Options));

        // ── Pages de test : scripts de contenu, erreurs, vérifications « page » ──
        var checks = spec.Checks.Select(n => (Name: n, Check: Checks.GetValueOrDefault(n))).ToList();
        var pages = spec.Pages.ToList();
        foreach (var c in checks) if (c.Check is { World: "main", Url: { } u } && !pages.Contains(u)) pages.Add(u);
        if (pages.Count == 0 && ext.Scripts.Count > 0) pages.Add(CandidatePages.FirstOrDefault(u => ExpectsIsolated(ext, u)) ?? Example);
        var checkResults = new JsonArray();
        foreach (var c in windowChecks) checkResults.Add(c);
        if (spec.Key == "showdown-fr") { Step("menus déroulants de Showdown"); Set("menusShowdown", await ShowdownMenuAsync(main)); }
        if (spec.Key == "premid") { Step("connexion à Discord"); checkResults.Add(await PremidLoginTestAsync(main, ext)); }
        if (spec.Key == "proton-pass")
        {
            Step("remplissage automatique");
            checkResults.Add(await PassFillTestAsync(main, ext, "https://the-internet.herokuapp.com/login", "#username", "#password")); // sans CSP
            checkResults.Add(await PassFillTestAsync(main, ext, "https://en.wikipedia.org/w/index.php?title=Special:UserLogin", "#wpName1", "#wpPassword1"));
            // CSP stricte ; trois fois : l'ordre des messages (remplir, puis fermer la liste) se perdait une fois sur deux environ
            for (int i = 0; i < 3; i++) checkResults.Add(await PassFillTestAsync(main, ext, "https://github.com/login", "#login_field", "#password"));
            Set("captures", Shots.DeepClone());
        }
        foreach (var c in checks.Where(c => c.Check == null)) { checkResults.Add(new JsonObject { ["name"] = c.Name, ["ok"] = false, ["msg"] = "vérification inconnue" }); }
        var pageReports = new JsonArray();
        int pageIndex = 0;
        foreach (var url in pages)
        {
            Step("page " + url);
            var here = checks.Where(c => c.Check is { World: "main" } && c.Check.Url == url).Select(c => (c.Name, c.Check!)).ToList();
            pageReports.Add(await TestTabAsync(main, new[] { ext }, url, ++pageIndex, here, checkResults));
            Set("pages", pageReports.DeepClone());
        }
        var expected = pageReports.OfType<JsonObject>().Where(p => p["contentExpected"]?.GetValue<bool>() == true).ToList();
        Set("contentSummary", expected.Count == 0 ? (ext.Scripts.Count == 0 ? "aucun" : "non attendu sur ces pages")
            : $"{expected.Count(p => p["contentOk"]?.GetValue<bool>() == true)}/{expected.Count} OK");

        // ── Vérifications dans l'arrière-plan (à la fin : celle du proxy touche au réseau) ──
        foreach (var (name, check) in checks.Where(c => c.Check is { World: "bg" }).Select(c => (c.Name, c.Check!)))
        {
            Step("vérification " + name);
            bg = ExtensionHost.SelfTestBackground(ext.Id) ?? bg; // recréé entre-temps (runtime.reload)
            if (bg == null) { checkResults.Add(new JsonObject { ["name"] = name, ["ok"] = false, ["msg"] = "pas d'arrière-plan" }); continue; }
            if (name == "proxy")
            {
                using var fake = AuthProxy.Start();
                var res = await RunCheckAsync(bg, name, check.Js.Replace("__AUTH_PORT__", fake.Port.ToString()), null, 150_000);
                // Côté proxy : refus sans identifiants (407) puis tunnels ouverts avec les bons identifiants
                res["msg"] = res["msg"] + $" ; proxy factice : {fake.Challenges} réponse(s) 407, {fake.Tunnels} tunnel(s) authentifié(s), {fake.BadCredentials} identifiant(s) faux";
                if (fake.Tunnels == 0) res["ok"] = false;
                checkResults.Add(res);
                continue;
            }
            checkResults.Add(await RunCheckAsync(bg, name, check.Js, null));
        }
        // Onglet privé : le site ne doit voir aucune extension, même par le rattrapage des scripts
        if (ext.ExternalMatches.Length > 0 && pages.FirstOrDefault(u => ext.ExternalMatches.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(u, r))) is { } known)
        {
            Step("onglet privé");
            var priv = await main.SelfTestNewTab(known, true);
            await WaitUntil(() => priv.Browser is { IsBrowserInitialized: true } && !priv.IsLoading && priv.RawUrl.StartsWith("http"), 20_000);
            await Task.Delay(2500);
            var seen = (await EvalAsync(priv.Browser!, "String(typeof window.__plumeExtX)+'/'+(window.chrome&&chrome.runtime?typeof chrome.runtime.sendMessage:'aucun')", 5000)).Value?.ToString();
            checkResults.Add(new JsonObject { ["name"] = "onglet-prive", ["ok"] = seen == "undefined/aucun", ["msg"] = "pont/chrome.runtime vus par le site : " + seen });
            main.ExtClose(priv);
        }
        // Site hors des permissions de l'extension : la redirection est suivie (étape par étape), la réponse arrive
        const string redirecting = "https://github.com/soufeokr/Plume/releases/latest";
        if (ExtensionHost.SelfTestBackground(ext.Id) is { } asker && !ExtensionPermissions.Of(ext).Allows(redirecting, ExtensionNet.GrantedOf(ext.Id)))
        {
            Step("redirection");
            await EvalAsync(asker, "self.__redir='en cours';fetch('" + redirecting + "').then(function(r){return r.text().then(function(t){self.__redir=r.status+'/'+(t.length>5000)})},function(e){self.__redir='erreur '+e});1", 5000);
            await Task.Delay(6000);
            var got = (await EvalAsync(asker, "String(self.__redir)", 5000)).Value?.ToString();
            checkResults.Add(new JsonObject { ["name"] = "redirection", ["ok"] = got == "200/true", ["msg"] = "réponse après redirection : " + got });
        }
        if (ext.Background != null)
        {
            Step("veille");
            var (sleepOk, sleepMsg) = await ExtensionHost.SelfTestSleepAsync(ext);
            checkResults.Add(new JsonObject { ["name"] = "veille", ["ok"] = sleepOk, ["msg"] = sleepMsg });
            Set("memoire", await GxEngine.SelfTestAsync(main.ExtTabs().ToList()));
        }
        Set("checks", checkResults.DeepClone());
        Set("checksSummary", checkResults.Count == 0 ? "" : $"{checkResults.Count(c => c?["ok"]?.GetValue<bool>() == true)}/{checkResults.Count}");
        foreach (var c in checkResults.OfType<JsonObject>().Where(c => c["ok"]?.GetValue<bool>() != true))
            AddProblem($"vérification {c["name"]} : {c["msg"]}");
        Step("fin");
    }

    /// <summary>L'extension a des scripts de contenu (monde isolé) pour cette adresse, d'après son manifeste.</summary>
    static bool ExpectsIsolated(ChromeExtension ext, string url) =>
        ext.Scripts.Any(s => s.World != "MAIN" && (s.Js.Length > 0 || s.Css.Length > 0) &&
                             !s.Excludes.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(url, r)) &&
                             s.Matches.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(url, r)));

    static bool ExpectsMain(ChromeExtension ext, string url) =>
        ext.Scripts.Any(s => s.World == "MAIN" && s.Matches.Select(ChromeExtensions.PatternRegex).Any(r => r != null && Regex.IsMatch(url, r)));

    /// <summary>Popup ou page d'options dans une vue cachée : chargement, erreurs, capture, page blanche ?</summary>
    static async Task<JsonObject> TestPageAsync(ChromeExtension ext, string relative, string label, double w, double h, string? fileName = null)
    {
        var rep = new JsonObject { ["page"] = relative };
        var errors = new List<string>();
        var warnings = new List<string>();
        var view = ExtensionHost.SelfTestOpenPage(ext, relative, w, h);
        if (view == null) { rep["status"] = "INTROUVABLE"; AddProblem($"{label} : fichier {relative} introuvable"); return rep; }
        var loaded = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ConsoleMessage += (_, e) =>
        {
            var msg = $"{e.Message} @ {e.Source}:{e.Line}";
            lock (errors)
            {
                if (e.Level >= LogSeverity.Error || (e.Message ?? "").StartsWith("PLX-STACK", StringComparison.Ordinal)) { if (!Known(label, msg) && errors.Count < 40) errors.Add(Trunc(msg, 1500)); }
                else if (e.Level == LogSeverity.Warning && warnings.Count < 20) warnings.Add(Trunc(msg, 600));
            }
        };
        view.FrameLoadEnd += (_, e) => { if (e.Frame.IsMain) loaded.TrySetResult(null); };
        view.LoadError += (_, e) =>
        {
            if (e.ErrorCode == CefErrorCode.Aborted) return;
            lock (errors) errors.Add($"chargement raté {e.ErrorCode} {e.FailedUrl}");
            if (e.Frame.IsMain) loaded.TrySetResult(e.ErrorCode.ToString());
        };
        try
        {
            var done = await Task.WhenAny(loaded.Task, Task.Delay(25_000));
            rep["loaded"] = done == loaded.Task && loaded.Task.Result == null;
            await Task.Delay(3500); // rendu des frameworks (React, Svelte…) et appels à l'arrière-plan
            var dom = await EvalAsync(view, "({url: location.href, title: document.title, ready: document.readyState, text: ((document.body && document.body.innerText) || '').trim().length, elements: document.querySelectorAll('body *').length, chrome: typeof window.chrome, html: document.documentElement ? document.documentElement.outerHTML.slice(0, 600) : null})", 8000);
            rep["dom"] = dom.Value?.DeepClone();
            if (dom.Error != null) rep["domError"] = dom.Error;
            var png = await ScreenshotAsync(view);
            // Page encore vide : certaines attendent une réponse lente (réseau, délai interne) avant de s'afficher. On la
            // laisse jusqu'à 8 s de plus ; le délai est noté (renderedAfterSec) pour ne rien cacher.
            for (int extra = 1; png != null && AnalyzeImage(png).Blank && extra <= 8; extra++)
            {
                await Task.Delay(1000);
                var again = await ScreenshotAsync(view);
                if (again == null) break;
                png = again;
                if (!AnalyzeImage(png).Blank) rep["renderedAfterSec"] = 3.5 + extra;
            }
            string file = (fileName ?? label) + ".png";
            if (png != null)
            {
                await File.WriteAllBytesAsync(Path.Combine(_dir, file), png);
                var (blank, info) = AnalyzeImage(png);
                rep["screenshot"] = file;
                rep["image"] = info;
                rep["blank"] = blank;
            }
            else rep["screenshot"] = null;
        }
        finally { ExtensionHost.SelfTestClosePage(view); }
        lock (errors) { rep["errors"] = ToArray(errors); rep["warnings"] = ToArray(warnings); }
        bool isBlank = rep["blank"]?.GetValue<bool>() ?? true;
        bool ok = rep["loaded"]?.GetValue<bool>() == true && !isBlank && errors.Count == 0;
        rep["status"] = ok ? "OK" : isBlank ? "BLANCHE" : rep["loaded"]?.GetValue<bool>() != true ? "NON CHARGÉE" : "ERREURS";
        if (!ok) AddProblem($"{label} : {rep["status"]}" + (errors.Count > 0 ? " — " + Trunc(errors[0], 300) : ""));
        AddErrorCount(errors.Count);
        return rep;
    }

    /// <summary>Page d'options ouverte comme Plume l'ouvre (onglet) : chargement, erreurs de la page, capture, page blanche ?</summary>
    static async Task<JsonObject> TestOptionsTabAsync(MainWindow main, ChromeExtension ext, string relative)
    {
        var rep = new JsonObject { ["page"] = relative, ["inTab"] = true };
        var url = ExtensionHost.SelfTestPageUrl(ext, relative);
        if (url == null) { rep["status"] = "INTROUVABLE"; AddProblem($"options : fichier {relative} introuvable"); return rep; }
        var errors = new List<string>();
        var warnings = new List<string>();
        BrowserTab? tab = null;
        try
        {
            tab = await main.ExtCreateTab("about:blank", true);
            if (!await WaitUntil(() => tab.Browser is { IsBrowserInitialized: true }, 20_000)) { rep["status"] = "NON CHARGÉE"; AddProblem("options : onglet pas créé"); return rep; }
            var consoleAll = new List<string>();
            rep["console"] = null;
            tab.Browser!.ConsoleMessage += (_, e) =>
            {
                lock (consoleAll) if (consoleAll.Count < 30) consoleAll.Add(Trunc($"{e.Level}: {e.Message} @ {e.Source}:{e.Line}", 300));
                if (!(e.Source ?? "").StartsWith(url[..url.IndexOf("/ext/", StringComparison.Ordinal)], StringComparison.OrdinalIgnoreCase) && !(e.Message ?? "").StartsWith("PLX-STACK", StringComparison.Ordinal)) return;
                var msg = $"{e.Message} @ {e.Source}:{e.Line}";
                lock (errors)
                {
                    if (e.Level >= LogSeverity.Error || (e.Message ?? "").StartsWith("PLX-STACK", StringComparison.Ordinal)) { if (errors.Count < 40) errors.Add(Trunc(msg, 1500)); }
                    else if (e.Level == LogSeverity.Warning && warnings.Count < 20) warnings.Add(Trunc(msg, 600));
                }
            };
            var navs = new List<string>();
            tab.Browser!.FrameLoadStart += (_, e) => { if (e.Frame.IsMain) lock (navs) if (navs.Count < 10) navs.Add(e.Url); };
            tab.Navigate(url);
            var hostRoot = url[..url.IndexOf('/', 8)];
            bool started = await WaitUntil(() => (tab.Browser?.Address ?? "").StartsWith(hostRoot, StringComparison.OrdinalIgnoreCase), 12_000);
            // Onglet neuf dont la première navigation s'est perdue (scripts de page enregistrés en retard) : on la redonne,
            // comme l'utilisateur qui clique une seconde fois (Plume ouvre les options directement à leur adresse)
            if (!started) { rep["navigationRetry"] = true; tab.Navigate(url); started = await WaitUntil(() => (tab.Browser?.Address ?? "").StartsWith(hostRoot, StringComparison.OrdinalIgnoreCase), 12_000); }
            rep["loaded"] = started && await WaitUntil(() => !tab.IsLoading, 25_000, 300);
            await Task.Delay(3500); // rendu des frameworks et appels à l'arrière-plan
            // Page encore vide (initialisation qui attend l'arrière-plan) : jusqu'à 10 s de plus, comme un utilisateur patient
            for (int i = 0; i < 20; i++)
            {
                var t = await EvalAsync(tab.Browser!, "((document.body && document.body.innerText) || '').trim().length", 3000);
                if (t.Value is JsonValue v && v.TryGetValue<int>(out var n) && n > 0) break;
                await Task.Delay(500);
            }
            var dom = await EvalAsync(tab.Browser!, "({url: location.href, title: document.title, ready: document.readyState, text: ((document.body && document.body.innerText) || '').trim().length, elements: document.querySelectorAll('body *').length, chrome: typeof window.chrome, runtime: typeof (window.chrome && chrome.runtime), html: document.documentElement ? document.documentElement.outerHTML.slice(0, 600) : null})", 8000);
            rep["dom"] = dom.Value?.DeepClone();
            if (dom.Error != null) rep["domError"] = dom.Error;
            lock (navs) rep["navigations"] = ToArray(navs);
            lock (consoleAll) rep["console"] = ToArray(consoleAll);
            var png = await ScreenshotAsync(tab.Browser!);
            if (png != null)
            {
                await File.WriteAllBytesAsync(Path.Combine(_dir, "options.png"), png);
                var (blank, info) = AnalyzeImage(png);
                rep["screenshot"] = "options.png";
                rep["image"] = info;
                rep["blank"] = blank;
            }
            else rep["screenshot"] = null;
        }
        catch (Exception ex) { lock (errors) errors.Add("exception du banc : " + ex.Message); }
        finally { if (tab != null) { try { if (main.ExtTabs().Count() > 1) main.ExtClose(tab); } catch { } } }
        lock (errors) { rep["errors"] = ToArray(errors); rep["warnings"] = ToArray(warnings); }
        bool isBlank = (rep["blank"]?.GetValue<bool>() ?? true) && !(Known("options", "page vide") && errors.Count == 0);
        bool ok = rep["loaded"]?.GetValue<bool>() == true && !isBlank && errors.Count == 0;
        rep["status"] = ok ? "OK" : isBlank ? "BLANCHE" : rep["loaded"]?.GetValue<bool>() != true ? "NON CHARGÉE" : "ERREURS";
        if (!ok) AddProblem($"options : {rep["status"]}" + (errors.Count > 0 ? " — " + Trunc(errors[0], 300) : ""));
        AddErrorCount(errors.Count);
        return rep;
    }

    /// <summary>Visite d'une page dans un vrai onglet : scripts de contenu présentés, exceptions de leurs mondes, vérifications.</summary>
    static async Task<JsonObject> TestTabAsync(MainWindow main, IReadOnlyList<ChromeExtension> exts, string url, int index, List<(string Name, Check Check)> checks, JsonArray checkResults)
    {
        // Plusieurs extensions (profil combiné) : chacune est vérifiée, ses erreurs sont préfixées de son nom
        var ext = exts[0];
        var expecting = exts.Where(e => ExpectsIsolated(e, url)).ToList();
        var worlds = exts.ToDictionary(e => ChromeExtensions.WorldName(e), e => exts.Count > 1 ? e.Name + " : " : "");
        var rep = new JsonObject { ["url"] = url };
        bool expectIso = expecting.Count > 0;
        rep["contentExpected"] = expectIso;
        rep["mainWorldScripts"] = exts.Any(e => ExpectsMain(e, url));
        var errors = new List<string>();
        var contexts = new Dictionary<int, string>();
        var netLog = new List<NetEvent>();
        BrowserTab? tab = null;
        CefSharp.DevTools.DevToolsClient? client = null;
        try
        {
            tab = await main.ExtCreateTab("about:blank", true);
            if (!await WaitUntil(() => tab.Browser is { IsBrowserInitialized: true }, 20_000)) { rep["loaded"] = false; rep["error"] = "onglet pas créé"; AddProblem("page " + url + " : onglet pas créé"); return rep; }
            // Exceptions et console.error des mondes isolés de l'extension (DevTools, avant la navigation)
            try
            {
                client = tab.Browser!.GetDevToolsClient();
                client.DevToolsEvent += (_, e) =>
                {
                    try
                    {
                        if (e.EventName.StartsWith("Network.", StringComparison.Ordinal)) { NoteNetwork(netLog, e.EventName, e.ParametersAsJsonString); return; }
                        if (e.EventName is not ("Runtime.executionContextCreated" or "Runtime.exceptionThrown" or "Runtime.consoleAPICalled")) return;
                        using var d = JsonDocument.Parse(e.ParametersAsJsonString);
                        var p = d.RootElement;
                        lock (errors)
                        {
                            if (e.EventName == "Runtime.executionContextCreated")
                            {
                                var c = p.GetProperty("context");
                                contexts[c.GetProperty("id").GetInt32()] = c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                                return;
                            }
                            if (e.EventName == "Runtime.exceptionThrown")
                            {
                                var ed = p.GetProperty("exceptionDetails");
                                int ctxId = ed.TryGetProperty("executionContextId", out var ci) ? ci.GetInt32() : 0;
                                if (!contexts.TryGetValue(ctxId, out var name) || !worlds.TryGetValue(name, out var who)) return;
                                var text = ed.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var desc) ? desc.GetString() : ed.GetProperty("text").GetString();
                                if (!Known("content", text ?? "") && errors.Count < 40) errors.Add(who + "exception : " + Trunc(text ?? "?", 1500));
                            }
                            else
                            {
                                if (p.GetProperty("type").GetString() is not ("error" or "assert")) return;
                                int ctxId = p.TryGetProperty("executionContextId", out var ci) ? ci.GetInt32() : 0;
                                if (!contexts.TryGetValue(ctxId, out var name) || !worlds.TryGetValue(name, out var who)) return;
                                var parts = p.GetProperty("args").EnumerateArray().Select(a => a.TryGetProperty("value", out var v) ? v.ToString() : a.TryGetProperty("description", out var ds) ? ds.GetString() : a.GetProperty("type").GetString());
                                var line = string.Join(" ", parts);
                                if (!Known("content", line) && errors.Count < 40) errors.Add(who + "console.error : " + Trunc(line, 1500));
                            }
                        }
                    }
                    catch { }
                };
                var en = Engine.DevToolsCall(client, "Runtime.enable", null);
                await Task.WhenAny(en, Task.Delay(5000));
                var nen = Engine.DevToolsCall(client, "Network.enable", null);
                await Task.WhenAny(nen, Task.Delay(5000));
            }
            catch (Exception ex) { rep["devtoolsError"] = ex.Message; }

            tab.Navigate(url);
            var host = new Uri(url).Host;
            bool started = await WaitUntil(() => (tab.Browser?.Address ?? "").Contains(host, StringComparison.OrdinalIgnoreCase) || tab.IsLoading, 15_000);
            bool loaded = started && await WaitUntil(() => !tab.IsLoading, 40_000, 300);
            rep["loaded"] = loaded;
            rep["finalUrl"] = tab.Browser?.Address;
            await Task.Delay(5000); // scripts « document_idle » et premiers échanges avec l'arrière-plan
            if (expectIso)
            {
                await WaitUntil(() => expecting.All(e => ExtensionHost.SelfTestIsoCount(tab, e.Id) > 0), 8000);
                var missing = expecting.Where(e => ExtensionHost.SelfTestIsoCount(tab, e.Id) == 0).ToList();
                if (exts.Count == 1) rep["isolatedContexts"] = ExtensionHost.SelfTestIsoCount(tab, ext.Id);
                else rep["isolatedContexts"] = new JsonObject(expecting.Select(e => KeyValuePair.Create(e.Name + " (" + e.Id + ")", (JsonNode?)JsonValue.Create(ExtensionHost.SelfTestIsoCount(tab, e.Id)))));
                rep["contentOk"] = missing.Count == 0;
                if (missing.Count > 0) AddProblem($"scripts de contenu : aucun monde isolé présenté sur {url}" + (exts.Count > 1 ? " pour " + string.Join(", ", missing.Select(e => e.Name)) : ""));
            }
            if (rep["mainWorldScripts"]?.GetValue<bool>() == true)
            {
                var m = await EvalAsync(tab.Browser!, "typeof window.__plumeExt", 5000);
                rep["mainWorldRunner"] = m.Value?.ToString() ?? m.Error;
            }
            var png = await ScreenshotAsync(tab.Browser!);
            if (png != null)
            {
                var file = $"page{index}.png";
                await File.WriteAllBytesAsync(Path.Combine(_dir, file), png);
                rep["screenshot"] = file;
                rep["image"] = AnalyzeImage(png).Info;
            }
            foreach (var (name, check) in checks)
            {
                Step($"vérification {name} ({url})");
                var since = WebRequest.SelfTestDecisionCount();
                var res = await RunCheckAsync(tab.Browser!, name, check.Js, url);
                if (name.StartsWith("block-ads", StringComparison.Ordinal)) { await Task.Delay(1000); res = BlockVerdict(res, netLog, name == "block-ads-easylist" ? AdHostsEasyList : AdHostsAll); }
                // Bloqueur qui redirige les scripts de régie vers des ressources neutralisées (uBlock Origin) : la page ne voit
                // qu'un script chargé. Les décisions réelles de webRequest (annulée / redirigée) pour chaque régie font foi.
                if (name == "block-ads" && res["ok"]?.GetValue<bool>() != true && !(res["msg"]?.ToString() ?? "").StartsWith("contrôle réseau"))
                {
                    var dec = WebRequest.SelfTestDecisionsSince(since);
                    var hosts = new[] { "pagead2.googlesyndication.com", "www.google-analytics.com", "securepubads.g.doubleclick.net" };
                    var per = hosts.Select(h => (h, d: dec.Where(x => x.Host == h).Select(x => x.Action).Distinct().ToList())).ToList();
                    res["msg"] = res["msg"] + " ; décisions webRequest : " + string.Join(", ", per.Select(p => p.h + " " + (p.d.Count > 0 ? string.Join("/", p.d) : "aucune")));
                    if (per.All(p => p.d.Count > 0)) res["ok"] = true;
                }
                checkResults.Add(res);
            }
            await Task.Delay(500);
        }
        catch (Exception ex) { rep["error"] = ex.Message; AddProblem($"page {url} : {ex.Message}"); }
        finally
        {
            try { client?.Dispose(); } catch { }
            if (tab != null) { try { if (main.ExtTabs().Count() > 1) main.ExtClose(tab); } catch { } }
        }
        lock (errors) rep["errors"] = ToArray(errors);
        if (errors.Count > 0) AddProblem($"scripts de contenu sur {url} : {errors.Count} erreur(s) — {Trunc(errors[0], 300)}");
        AddErrorCount(errors.Count);
        return rep;
    }

    static async Task<JsonObject> RunCheckAsync(ChromiumWebBrowser b, string name, string js, string? url, int timeoutMs = 45_000)
    {
        var wrapped = "(async function(){try{\n" + js + "\n}catch(e){return {ok:false,msg:'exception : '+((e&&e.stack)||e)};}})()";
        var r = await EvalAsync(b, wrapped, timeoutMs);
        var o = new JsonObject { ["name"] = name, ["url"] = url };
        if (r.Error != null) { o["ok"] = false; o["msg"] = "évaluation impossible : " + r.Error; return o; }
        var obj = r.Value as JsonObject;
        try { o["ok"] = obj?["ok"]?.GetValue<bool>() == true; } catch { o["ok"] = false; }
        o["msg"] = obj?["msg"]?.ToString() ?? r.Value?.ToJsonString() ?? "pas de résultat";
        if (obj?["data"] is JsonNode data) o["data"] = data.DeepClone();
        return o;
    }

    // ───────── Réseau des pages de test (DevTools) : bloqué, redirigé vers une ressource locale, ou chargé ─────────

    sealed class NetEvent
    {
        public required string Id;
        public required string Url;
        public bool Redirected;
        public string? Failed;
        public string? ResponseUrl;
        public int Status;
    }

    static readonly string[] AdHostsAll = { "pagead2.googlesyndication.com", "www.google-analytics.com", "securepubads.g.doubleclick.net" };
    static readonly string[] AdHostsEasyList = { "pagead2.googlesyndication.com" };

    static void NoteNetwork(List<NetEvent> log, string name, string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var p = d.RootElement;
            var id = p.TryGetProperty("requestId", out var ri) ? ri.GetString() ?? "" : "";
            lock (log)
            {
                if (log.Count > 5000) return;
                switch (name)
                {
                    case "Network.requestWillBeSent":
                    {
                        var url = p.GetProperty("request").GetProperty("url").GetString() ?? "";
                        // Redirection (du serveur, ou d'une extension : DNR, webRequest) : nouvelle étape de la même requête
                        log.Add(new NetEvent { Id = id, Url = url, Redirected = p.TryGetProperty("redirectResponse", out _) });
                        break;
                    }
                    case "Network.responseReceived":
                        foreach (var ev in log.Where(x => x.Id == id)) { ev.ResponseUrl = p.GetProperty("response").GetProperty("url").GetString(); ev.Status = p.GetProperty("response").GetProperty("status").GetInt32(); }
                        break;
                    case "Network.loadingFailed":
                        foreach (var ev in log.Where(x => x.Id == id))
                            ev.Failed = (p.TryGetProperty("errorText", out var et) ? et.GetString() : "") + (p.TryGetProperty("blockedReason", out var br) ? " " + br.GetString() : "");
                        break;
                }
            }
        }
        catch { }
    }

    /// <summary>Adresse locale (ressource de l'extension, data:, about:) : la requête n'est pas partie vers le site visé.</summary>
    static bool IsLocal(string? url) => url != null &&
        (url.StartsWith("https://" + BrowserTab.StartHost + "/", StringComparison.OrdinalIgnoreCase) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
         url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("chrome-extension:", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Verdict des bloqueurs : par régie, « bloqué » (fetch et script en échec), « neutralisé » (toutes ses requêtes
    /// redirigées vers une ressource locale, ou en échec, d'après DevTools) ou « chargé ». Le contrôle réseau doit passer.
    /// </summary>
    static JsonObject BlockVerdict(JsonObject res, List<NetEvent> log, string[] required)
    {
        if (res["data"] is not JsonObject data) return res;
        var ctl = data["control"]?.ToString();
        var parts = new List<string>();
        bool all = true;
        foreach (var h in (data["hosts"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var host = h["host"]?.ToString() ?? "";
            string fetch = h["fetch"]?.ToString() ?? "?", script = h["script"]?.ToString() ?? "?";
            List<NetEvent[]> chains;
            lock (log)
                chains = log.GroupBy(e => e.Id).Select(g => g.ToArray())
                    .Where(c => Uri.TryCreate(c[0].Url, UriKind.Absolute, out var u) && u.Host.Equals(host, StringComparison.OrdinalIgnoreCase)).ToList();
            // Neutralisée : partie vers une ressource locale, ou en échec sans qu'aucune réponse du site visé ne soit arrivée
            bool Neutral(NetEvent[] c) => c.Skip(1).Any(e => IsLocal(e.Url)) || c.Any(e => IsLocal(e.ResponseUrl))
                                          || (c.Any(e => e.Failed != null) && c.All(e => e.ResponseUrl == null));
            string verdict = fetch == "bloqué" && script == "bloqué" ? "bloqué"
                : chains.Count > 0 && chains.All(Neutral) ? "neutralisé"
                : "chargé";
            var local = chains.SelectMany(c => c.Skip(1).Select(e => e.Url).Append(c[^1].ResponseUrl)).FirstOrDefault(IsLocal);
            parts.Add($"{host} : fetch {fetch}, script {script} → {verdict}" + (verdict == "neutralisé" && local != null ? $" (vers {Trunc(local, 120)})" : "") + $" [{chains.Count} requête(s) vues]");
            if (required.Contains(host) && verdict == "chargé") all = false;
            // Redirigée vers une ressource de l'extension que Plume refuse ensuite de servir : le site casse, au lieu d'être neutralisé
            if (chains.SelectMany(c => c).FirstOrDefault(e => IsLocal(e.ResponseUrl) && e.Status >= 400) is { } lost) { all = false; parts.Add($"ressource introuvable ({lost.Status}) : {Trunc(lost.ResponseUrl!, 120)}"); }
        }
        var msg = string.Join(" ; ", parts) + " ; exigé : " + string.Join(", ", required);
        if (ctl != "chargé") { res["ok"] = false; res["msg"] = $"contrôle réseau en échec ({ctl}) : test non concluant. " + msg; }
        else { res["ok"] = all; res["msg"] = msg; }
        res.Remove("data");
        return res;
    }

    /// <summary>
    /// Proxy HTTP factice (127.0.0.1, port libre) qui exige une authentification Basic plume:selftest (407 sinon),
    /// puis ouvre le tunnel CONNECT demandé : preuve que les identifiants de webRequest.onAuthRequired arrivent au proxy.
    /// </summary>
    sealed class AuthProxy : IDisposable
    {
        readonly System.Net.Sockets.TcpListener _listener;
        readonly CancellationTokenSource _stop = new();
        public int Port { get; }
        public int Challenges, Tunnels, BadCredentials;
        static readonly string Expected = Convert.ToBase64String(Encoding.ASCII.GetBytes("plume:selftest"));

        AuthProxy()
        {
            _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public static AuthProxy Start() => new();

        async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_stop.Token); } catch { return; }
                _ = Task.Run(() => Serve(c));
            }
        }

        async Task Serve(System.Net.Sockets.TcpClient c)
        {
            using (c)
            {
                try
                {
                    var s = c.GetStream();
                    // Plusieurs requêtes sur la même connexion (407 puis nouvel essai avec identifiants)
                    while (true)
                    {
                        var head = await ReadHead(s);
                        if (head == null) return;
                        var lines = head.Split("\r\n");
                        var first = lines[0].Split(' ');
                        var auth = lines.Skip(1).FirstOrDefault(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
                        var given = auth?.Split(':', 2)[1].Trim() ?? "";
                        if (given.Length == 0 || !given.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) || given[6..].Trim() != Expected)
                        {
                            if (given.Length > 0) Interlocked.Increment(ref BadCredentials);
                            Interlocked.Increment(ref Challenges);
                            var deny = Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"plume-selftest\"\r\nContent-Length: 0\r\nProxy-Connection: keep-alive\r\n\r\n");
                            await s.WriteAsync(deny);
                            continue;
                        }
                        if (first.Length < 2 || !first[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                        {
                            var no = Encoding.ASCII.GetBytes("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            await s.WriteAsync(no);
                            return;
                        }
                        var target = first[1];
                        int colon = target.LastIndexOf(':');
                        var host = colon > 0 ? target[..colon] : target;
                        int port = colon > 0 && int.TryParse(target[(colon + 1)..], out var pt) ? pt : 443;
                        using var up = new System.Net.Sockets.TcpClient();
                        await up.ConnectAsync(host, port, _stop.Token);
                        Interlocked.Increment(ref Tunnels);
                        await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
                        var us = up.GetStream();
                        await Task.WhenAny(s.CopyToAsync(us, _stop.Token), us.CopyToAsync(s, _stop.Token));
                        return;
                    }
                }
                catch { }
            }
        }

        static async Task<string?> ReadHead(System.Net.Sockets.NetworkStream s)
        {
            var buf = new List<byte>();
            var one = new byte[1];
            while (buf.Count < 16384)
            {
                int n = await s.ReadAsync(one);
                if (n == 0) return null;
                buf.Add(one[0]);
                int k = buf.Count;
                if (k >= 4 && buf[k - 4] == 13 && buf[k - 3] == 10 && buf[k - 2] == 13 && buf[k - 1] == 10)
                    return Encoding.ASCII.GetString(buf.ToArray(), 0, k - 4);
            }
            return null;
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _listener.Stop(); } catch { }
        }
    }

    static int _errorCount;
    static void AddErrorCount(int n) { _errorCount += n; Set("errorCount", _errorCount); }

    /// <summary>Erreur connue de l'extension (Spec.Known) ? Elle est alors notée dans knownErrors, à part.</summary>
    static bool Known(string ctx, string msg)
    {
        // Forme simple (KnownErrors : sous-chaînes, tout contexte) ramenée à la forme complète
        foreach (var t in _spec.KnownErrors)
            if (msg.Contains(t, StringComparison.Ordinal))
            {
                lock (ResultLock)
                {
                    if (Result["knownErrors"] is not JsonArray a0) Result["knownErrors"] = a0 = new JsonArray();
                    var e0 = a0.OfType<JsonObject>().FirstOrDefault(o => o["ctx"]?.ToString() == ctx && o["why"]?.ToString() == t);
                    if (e0 != null) e0["count"] = (e0["count"]?.GetValue<int>() ?? 0) + 1;
                    else a0.Add(new JsonObject { ["ctx"] = ctx, ["why"] = t, ["count"] = 1, ["msg"] = Trunc(msg, 300) });
                }
                return true;
            }
        foreach (var k in _spec.Known)
        {
            if (k.Ctx != "" && k.Ctx != ctx) continue;
            try { if (!Regex.IsMatch(msg, k.Pattern)) continue; } catch { continue; }
            lock (ResultLock)
            {
                if (Result["knownErrors"] is not JsonArray a) Result["knownErrors"] = a = new JsonArray();
                var entry = a.OfType<JsonObject>().FirstOrDefault(o => o["ctx"]?.ToString() == ctx && o["why"]?.ToString() == k.Why);
                if (entry != null) entry["count"] = (entry["count"]?.GetValue<int>() ?? 0) + 1;
                else a.Add(new JsonObject { ["ctx"] = ctx, ["why"] = k.Why, ["count"] = 1, ["msg"] = Trunc(msg, 300) });
            }
            return true;
        }
        return false;
    }

    static JsonArray ToArray(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    // ───────── Outils DevTools ─────────

    /// <summary>Évalue une expression (promesse attendue) dans le monde principal de la page ; valeur en JSON.</summary>
    static async Task<(JsonNode? Value, string? Error)> EvalAsync(ChromiumWebBrowser b, string expression, int timeoutMs)
    {
        try
        {
            if (!b.IsBrowserInitialized) return (null, "page pas prête");
            var client = b.GetDevToolsClient();
            var task = Engine.DevToolsCall(client, "Runtime.evaluate", new Dictionary<string, object>
            {
                ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true,
            });
            if (await Task.WhenAny(task, Task.Delay(timeoutMs)) != task) return (null, $"délai dépassé ({timeoutMs / 1000} s)");
            var res = task.Result;
            try { client.Dispose(); } catch { }
            if (!res.Success) return (null, "DevTools : " + Trunc(res.ResponseAsJsonString ?? "", 300));
            var root = JsonNode.Parse(res.ResponseAsJsonString)!;
            if (root["exceptionDetails"] is JsonNode ed)
                return (null, "exception : " + Trunc(ed["exception"]?["description"]?.ToString() ?? ed["text"]?.ToString() ?? "?", 800));
            return (root["result"]?["value"]?.DeepClone(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    static async Task<byte[]?> ScreenshotAsync(ChromiumWebBrowser b)
    {
        try
        {
            if (!b.IsBrowserInitialized) return null;
            var client = b.GetDevToolsClient();
            var task = Engine.DevToolsCall(client, "Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
            if (await Task.WhenAny(task, Task.Delay(15_000)) != task) return null;
            try { client.Dispose(); } catch { }
            if (!task.Result.Success) return null;
            using var doc = JsonDocument.Parse(task.Result.ResponseAsJsonString);
            return Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString() ?? "");
        }
        catch { return null; }
    }

    /// <summary>Page blanche ? (presque une seule couleur sur toute l'image)</summary>
    static (bool Blank, string Info) AnalyzeImage(byte[] png)
    {
        try
        {
            using var ms = new MemoryStream(png);
            var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var src = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            var counts = new Dictionary<int, int>();
            int n = 0;
            for (int y = 0; y < h; y += 2)
                for (int x = 0; x < w; x += 2)
                {
                    int i = (y * w + x) * 4;
                    int key = (px[i] >> 3) | ((px[i + 1] >> 3) << 5) | ((px[i + 2] >> 3) << 10);
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                    n++;
                }
            if (n == 0) return (true, "image vide");
            var top = counts.MaxBy(kv => kv.Value);
            double dominant = top.Value / (double)n;
            int b = (top.Key & 31) << 3, g = ((top.Key >> 5) & 31) << 3, r = ((top.Key >> 10) & 31) << 3;
            return (counts.Count <= 3 || dominant > 0.995, $"{w}x{h}, {counts.Count} couleurs, dominante rgb({r},{g},{b}) sur {dominant:P1}");
        }
        catch (Exception ex) { return (true, "image illisible : " + ex.Message); }
    }

    // ───────── Journal de Plume (ext-install.log) : erreurs de l'arrière-plan, opérations ─────────

    static readonly Regex TimeStamp = new(@"^\d\d:\d\d:\d\d\.\d{3} ", RegexOptions.Compiled);

    static void CollectLog()
    {
        var id = Result["id"]?.ToString();
        if (string.IsNullOrEmpty(id)) return;
        var file = Path.Combine(Settings.Folder, "ext-install.log");
        var lines = new List<string>();
        foreach (var f in new[] { file + ".old", file })
        {
            if (!File.Exists(f)) continue;
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            string? line;
            while ((line = rd.ReadLine()) != null)
            {
                if (TimeStamp.IsMatch(line) || lines.Count == 0) lines.Add(line);
                else lines[^1] += "\n" + line; // suite d'une pile d'appels sur plusieurs lignes
            }
        }
        var idRe = Regex.Escape(id);
        var console = new Regex(@"^\S+ \[" + idRe + @" (?<ctx>\w+)\] (?<lvl>\w+): (?<msg>.*)$", RegexOptions.Singleline);
        var loadFail = new Regex(@"^\S+ \[" + idRe + @" (?<ctx>\w+)\] (?<msg>chargement raté .*)$", RegexOptions.Singleline);
        var unhandled = new Regex(@"^\S+ \[" + idRe + @"\] opération non gérée : (?<op>.*)$");
        var opLine = new Regex(@"^\S+ op \[" + idRe + @" (?<ctx>\w+)(?: iso\d+)?\] (?<op>\S+)");
        var errors = new Dictionary<string, (string Ctx, string Msg, int Count)>();
        var warnings = new Dictionary<string, (string Ctx, string Msg, int Count)>();
        var ops = new Dictionary<string, int>();
        var unhandledOps = new SortedSet<string>();
        var other = new List<string>();
        void Add(Dictionary<string, (string, string, int)> d, string ctx, string msg)
        {
            var k = ctx + "|" + msg;
            d[k] = d.TryGetValue(k, out var v) ? (v.Item1, v.Item2, v.Item3 + 1) : (ctx, msg, 1);
        }
        foreach (var l in lines)
        {
            Match m;
            if ((m = opLine.Match(l)).Success) { var k = m.Groups["ctx"].Value + " " + m.Groups["op"].Value; ops[k] = ops.GetValueOrDefault(k) + 1; continue; }
            if ((m = unhandled.Match(l)).Success) { unhandledOps.Add(m.Groups["op"].Value.Trim()); continue; }
            if ((m = loadFail.Match(l)).Success) { if (m.Groups["ctx"].Value != "popup") Add(errors, m.Groups["ctx"].Value, m.Groups["msg"].Value); continue; }
            if ((m = console.Match(l)).Success)
            {
                var ctx = m.Groups["ctx"].Value;
                if (ctx == "popup") continue; // popup et options : relevées directement (TestPageAsync)
                var msg = Trunc(m.Groups["msg"].Value, 1500);
                var lvl = m.Groups["lvl"].Value;
                if (lvl is "Error" or "Fatal" || msg.StartsWith("PLX-STACK", StringComparison.Ordinal)) { if (!Known(ctx, msg)) Add(errors, ctx, msg); }
                else if (lvl == "Warning") Add(warnings, ctx, msg);
                continue;
            }
            if (l.Contains(id, StringComparison.Ordinal) && (l.Contains("échec", StringComparison.OrdinalIgnoreCase) || l.Contains("Échec") || l.Contains("introuvable") || l.Contains("illisible")))
                other.Add(Trunc(l, 600));
        }
        JsonArray Entries(Dictionary<string, (string Ctx, string Msg, int Count)> d, int max) =>
            new(d.Values.Take(max).Select(v => (JsonNode?)new JsonObject { ["ctx"] = v.Ctx, ["count"] = v.Count, ["msg"] = v.Msg }).ToArray());
        lock (ResultLock)
        {
            Result["extensionPageErrors"] = Entries(errors, 60);
            Result["extensionPageWarnings"] = Entries(warnings, 30);
            Result["unhandledOps"] = new JsonArray(unhandledOps.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray());
            Result["webRequest"] = WebRequest.SelfTestStats();
            Result["ops"] = new JsonObject(ops.OrderByDescending(kv => kv.Value).Take(80).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value))));
            if (other.Count > 0) Result["logNotes"] = new JsonArray(other.Take(20).Select(o => (JsonNode?)JsonValue.Create(o)).ToArray());
            Result["note"] = "Erreurs des pages d'extension relevées dans ext-install.log (200 messages au plus par page) ; popup et options relevées directement.";
            if (Result["problems"] is not JsonArray probs) Result["problems"] = probs = new JsonArray();
            foreach (var v in errors.Values.Take(5)) probs.Add(JsonValue.Create($"erreur [{v.Ctx}]{(v.Count > 1 ? " ×" + v.Count : "")} : {Trunc(v.Msg, 300)}"));
            if (errors.Count > 5) probs.Add(JsonValue.Create($"… et {errors.Count - 5} autres erreurs de pages d'extension"));
            if (unhandledOps.Count > 0) probs.Add(JsonValue.Create("opérations non gérées par Plume : " + string.Join(", ", unhandledOps)));
            _errorCount += errors.Values.Sum(v => v.Count);
            Result["errorCount"] = _errorCount;
        }
    }
    /// <summary>Lignes du journal de Plume (ext-install.log, et l'ancien s'il a tourné), piles d'appels recollées à leur ligne.</summary>
    static List<string> ReadLogLines()
    {
        var file = Path.Combine(Settings.Folder, "ext-install.log");
        var lines = new List<string>();
        foreach (var f in new[] { file + ".old", file })
        {
            if (!File.Exists(f)) continue;
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            string? line;
            while ((line = rd.ReadLine()) != null)
            {
                if (TimeStamp.IsMatch(line) || lines.Count == 0) lines.Add(line);
                else lines[^1] += "\n" + line; // suite d'une pile d'appels sur plusieurs lignes
            }
        }
        return lines;
    }

    /// <summary>
    /// Ce que le journal dit d'une extension : erreurs et avertissements de ses pages (arrière-plan, hors écran), opérations,
    /// opérations non gérées, processus de page arrêtés (plantage du moteur, l'arrière-plan repart), appels externes.
    /// </summary>
    static JsonObject AnalyzeLog(List<string> lines, string id, out List<string> problems, out int errorCount, Func<string, string, bool>? isKnown = null)
    {
        int knownCount = 0;
        var idRe = Regex.Escape(id);
        var console = new Regex(@"^\S+ \[" + idRe + @" (?<ctx>\w+)\] (?<lvl>\w+): (?<msg>.*)$", RegexOptions.Singleline);
        var loadFail = new Regex(@"^\S+ \[" + idRe + @" (?<ctx>\w+)\] (?<msg>chargement raté .*)$", RegexOptions.Singleline);
        var crashed = new Regex(@"^\S+ \[" + idRe + @" (?<ctx>\w+)\] processus de la page arrêté");
        var unhandled = new Regex(@"^\S+ \[" + idRe + @"\] opération non gérée : (?<op>.*)$");
        var opLine = new Regex(@"^\S+ op \[" + idRe + @" (?<ctx>\w+)(?: iso\d+)?\] (?<op>\S+)");
        var errors = new Dictionary<string, (string Ctx, string Msg, int Count)>();
        var warnings = new Dictionary<string, (string Ctx, string Msg, int Count)>();
        var ops = new Dictionary<string, int>();
        var pageCrashes = new Dictionary<string, int>();
        var unhandledOps = new SortedSet<string>();
        var other = new List<string>();
        var external = new List<string>();
        void Add(Dictionary<string, (string, string, int)> d, string ctx, string msg)
        {
            var k = ctx + "|" + msg;
            d[k] = d.TryGetValue(k, out var v) ? (v.Item1, v.Item2, v.Item3 + 1) : (ctx, msg, 1);
        }
        foreach (var l in lines)
        {
            if (!l.Contains(id, StringComparison.Ordinal)) continue;
            Match m;
            if ((m = opLine.Match(l)).Success) { var k = m.Groups["ctx"].Value + " " + m.Groups["op"].Value; ops[k] = ops.GetValueOrDefault(k) + 1; continue; }
            if ((m = unhandled.Match(l)).Success) { unhandledOps.Add(m.Groups["op"].Value.Trim()); continue; }
            if ((m = crashed.Match(l)).Success) { var c = m.Groups["ctx"].Value; pageCrashes[c] = pageCrashes.GetValueOrDefault(c) + 1; continue; }
            if ((m = loadFail.Match(l)).Success) { if (m.Groups["ctx"].Value != "popup") Add(errors, m.Groups["ctx"].Value, m.Groups["msg"].Value); continue; }
            if ((m = console.Match(l)).Success)
            {
                var ctx = m.Groups["ctx"].Value;
                if (ctx == "popup") continue; // popup et options : relevées directement (TestPageAsync)
                var msg = Trunc(m.Groups["msg"].Value, 1500);
                var lvl = m.Groups["lvl"].Value;
                if ((lvl is "Error" or "Fatal" || msg.StartsWith("PLX-STACK", StringComparison.Ordinal)) && isKnown?.Invoke(ctx, msg) == true) { knownCount++; continue; }
                if (lvl is "Error" or "Fatal" || msg.StartsWith("PLX-STACK", StringComparison.Ordinal)) Add(errors, ctx, msg);
                else if (lvl == "Warning") Add(warnings, ctx, msg);
                continue;
            }
            // externally_connectable : appels d'une page web vers l'extension (acceptés, refusés)
            if (l.Contains("extern", StringComparison.OrdinalIgnoreCase)) { if (external.Count < 30) external.Add(Trunc(l, 400)); continue; }
            if (l.Contains("échec", StringComparison.OrdinalIgnoreCase) || l.Contains("Échec") || l.Contains("introuvable") || l.Contains("illisible"))
                other.Add(Trunc(l, 600));
        }
        JsonArray Entries(Dictionary<string, (string Ctx, string Msg, int Count)> d, int max) =>
            new(d.Values.Take(max).Select(v => (JsonNode?)new JsonObject { ["ctx"] = v.Ctx, ["count"] = v.Count, ["msg"] = v.Msg }).ToArray());
        var o = new JsonObject
        {
            ["extensionPageErrors"] = Entries(errors, 60),
            ["extensionPageWarnings"] = Entries(warnings, 30),
            ["unhandledOps"] = new JsonArray(unhandledOps.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["ops"] = new JsonObject(ops.OrderByDescending(kv => kv.Value).Take(80).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))),
        };
        if (other.Count > 0) o["logNotes"] = new JsonArray(other.Take(20).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (knownCount > 0) o["knownErrors"] = knownCount;
        if (pageCrashes.Count > 0) o["pageCrashes"] = new JsonObject(pageCrashes.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value))));
        if (external.Count > 0) o["external"] = new JsonArray(external.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        problems = new List<string>();
        foreach (var v in errors.Values.Take(5)) problems.Add($"erreur [{v.Ctx}]{(v.Count > 1 ? " ×" + v.Count : "")} : {Trunc(v.Msg, 300)}");
        if (errors.Count > 5) problems.Add($"… et {errors.Count - 5} autres erreurs de pages d'extension");
        if (unhandledOps.Count > 0) problems.Add("opérations non gérées par Plume : " + string.Join(", ", unhandledOps));
        foreach (var (ctx, n) in pageCrashes) problems.Add($"processus de la page [{ctx}] arrêté {n} fois (plantage du moteur dans la page de l'extension)");
        errorCount = errors.Values.Sum(v => v.Count);
        return o;
    }
}
