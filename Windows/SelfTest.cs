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
public static class SelfTest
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
        /// <summary>Lancée à part, après toutes les autres (ex. Adblock Plus Opera, qui plantait Plume au démarrage).</summary>
        public bool Last { get; set; }
        public int TimeoutSec { get; set; } = 240;
    }

    const string Example = "https://example.com/";
    const string YouTubeWatch = "https://www.youtube.com/watch?v=jNQXAC9IVRw";

    static List<Spec> DefaultList() => new()
    {
        new() { Key = "showdown-fr", Name = "Pokémon Showdown FR", Source = "jfnmkihlclfepcjmfeobaijabammoegd", Pages = new[] { "https://play.pokemonshowdown.com/" } },
        new() { Key = "premid", Name = "PreMiD", Source = "agjnjboanicjcpenljmaaigopkgdnihi", Pages = new[] { "https://www.youtube.com/" } },
        new() { Key = "proton-pass", Name = "Proton Pass", Source = "ghmbeldphafepmbegfdlkpapadhbakde", Pages = new[] { "https://account.proton.me/", Example }, Checks = new[] { "pass-installed" } },
        new() { Key = "proton-vpn", Name = "Proton VPN", Source = "jplgfhpmjnbigmhklmmbgecoobifkmpa", Checks = new[] { "proxy" } },
        new() { Key = "ublock-origin", Name = "uBlock Origin (Opera, complet MV2)", Source = "opera:ublock", Pages = new[] { Example }, Checks = new[] { "block-ads", "ubo-ready" } },
        new() { Key = "ublock-lite", Name = "uBlock Origin Lite", Source = "ddkjiahejlhfcafbddmgiahcphecmpfh", Pages = new[] { Example }, Checks = new[] { "block-ads" } },
        new() { Key = "shazam", Name = "Shazam", Source = "mmioliijnhnoblpgimnlajmefafdfilb", Pages = new[] { YouTubeWatch } },
        new() { Key = "acrobat", Name = "Adobe Acrobat", Source = "efaidnbmnnnibpcajpcglclefindmkaj", Pages = new[] { Example } },
        new() { Key = "dark-reader", Name = "Dark Reader", Source = "eimadpbcbfnmbkopoojfekhnkhdbieeh", Pages = new[] { Example }, Checks = new[] { "dark-page" } },
        new() { Key = "bitwarden", Name = "Bitwarden", Source = "nngceckbapebfimnlniiiahkandclblb", Pages = new[] { Example } },
        new() { Key = "sponsorblock", Name = "SponsorBlock", Source = "mnjggcdmjocbbbhaepdhchncahnbgone", Pages = new[] { YouTubeWatch } },
        new() { Key = "tampermonkey", Name = "Tampermonkey", Source = "dhdgffkkebhmkfjojejmpbldmpobfkfo", Pages = new[] { Example } },
        new() { Key = "return-youtube-dislike", Name = "Return YouTube Dislike", Source = "gebbhagfogifgggkldgodflihgfeippi", Pages = new[] { YouTubeWatch } },
        new() { Key = "privacy-badger", Name = "Privacy Badger", Source = "pkehgijcmpdhfbdbbnkijodmdjhbjlgp", Pages = new[] { Example }, Checks = new[] { "block-ads" } },
        new() { Key = "vimium", Name = "Vimium", Source = "dbepggeogbaibhgnhhndojpepiihcmeb", Pages = new[] { Example } },
        new() { Key = "stylus", Name = "Stylus", Source = "clngdbkpkpeebahjckkjfobafhncgmne", Pages = new[] { Example } },
        new() { Key = "google-translate", Name = "Google Traduction", Source = "aapbdbdomjkkjkaonfhkkikfgjllcleb", Pages = new[] { "https://www.wikipedia.org/" } },
        new() { Key = "grammarly", Name = "Grammarly", Source = "kbfnbcaeplbcioakkpcpgfkobkghlhen", Pages = new[] { Example } },
        new() { Key = "adblock-plus-opera", Name = "Adblock Plus (Opera)", Source = "opera:adblock-plus", Pages = new[] { Example }, Checks = new[] { "block-ads" }, Last = true, TimeoutSec = 300 },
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
        // Bloqueurs : requêtes vers des régies connues depuis la page (fetch et balise script), avec un contrôle réseau
        ["block-ads"] = new("main", Example, """
            // Chargé, mais peut-être remplacé par une ressource neutralisée (uBlock Origin redirige les scripts de régie vers des
            // versions vides, comme dans Chrome) : relu en CORS (les ressources neutralisées sont servies avec CORS ouvert) ;
            // quelques centaines d'octets au lieu des dizaines de Ko du vrai script = neutralisé
            var neut = function (u) { return fetch(u, { mode: 'cors', cache: 'no-store' }).then(function (r) { return r.text(); }).then(function (t) { return t.length < 3000 ? 'neutralisé (' + t.length + ' o)' : 'chargé'; }, function () { return 'chargé'; }); };
            var f = function (u) { return fetch(u, { mode: 'no-cors', cache: 'no-store' }).then(function () { return neut(u); }, function () { return 'bloqué'; }); };
            var s = function (u) { return new Promise(function (r) { var el = document.createElement('script'); el.src = u; el.onload = function () { r('chargé'); }; el.onerror = function () { r('bloqué'); }; document.head.appendChild(el); setTimeout(function () { r('délai'); }, 8000); }); };
            var ctl = await fetch('https://www.wikipedia.org/static/favicon/wikipedia.ico?' + Date.now(), { mode: 'no-cors', cache: 'no-store' }).then(function () { return 'chargé'; }, function () { return 'bloqué'; });
            var urls = ['https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js', 'https://www.google-analytics.com/analytics.js', 'https://securepubads.g.doubleclick.net/tag/js/gpt.js'];
            var out = [], all = true;
            for (var i = 0; i < urls.length; i++) {
              var a = await f(urls[i] + '?t=' + Date.now()), b = await s(urls[i] + '?s=' + Date.now());
              out.push(new URL(urls[i]).host + ' : fetch ' + a + ', script ' + b);
              if (a !== 'bloqué' && a.indexOf('neutralisé') !== 0) all = false;
            }
            if (ctl !== 'chargé') return { ok: false, msg: 'contrôle réseau en échec (' + ctl + ') : test non concluant. ' + out.join(' ; ') };
            return { ok: all, msg: out.join(' ; ') };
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
        // Proton VPN : chrome.proxy dans l'arrière-plan (aller-retour des réglages, et effet réel sur le réseau)
        ["proxy"] = new("bg", null, """
            var p = chrome.proxy;
            if (!p || !p.settings || typeof p.settings.get !== 'function') return { ok: false, msg: 'chrome.proxy absent ou incomplet' };
            var call = function (fn, arg) { return new Promise(function (r) { var done = false; try { fn.call(p.settings, arg, function (x) { done = true; var le = chrome.runtime.lastError; r({ v: x, e: le && (le.message || String(le)) }); }); } catch (e) { r({ e: 'exception ' + e }); } setTimeout(function () { if (!done) r({ e: 'pas de réponse en 5 s' }); }, 5000); }); };
            var net = function () { return fetch('https://example.org/?' + Date.now(), { cache: 'no-store', mode: 'no-cors' }).then(function () { return 'chargé'; }, function () { return 'échec'; }); };
            var before = await call(p.settings.get, {});
            var set = await call(p.settings.set, { value: { mode: 'fixed_servers', rules: { singleProxy: { scheme: 'http', host: '127.0.0.1', port: 9 }, bypassList: ['<local>'] } }, scope: 'regular' });
            var after = await call(p.settings.get, {});
            var through = await net();
            await call(p.settings.clear, { scope: 'regular' });
            var direct = await net();
            var roundTrip = !!(after.v && after.v.value && after.v.value.mode === 'fixed_servers');
            var applied = through === 'échec' && direct === 'chargé';
            var auth = !!(chrome.webRequest && chrome.webRequest.onAuthRequired && typeof chrome.webRequest.onAuthRequired.addListener === 'function');
            return { ok: roundTrip && applied, msg: 'get avant = ' + String(JSON.stringify(before)).slice(0, 160) + ' ; set = ' + String(JSON.stringify(set)).slice(0, 100) +
              ' ; get après = ' + String(JSON.stringify(after)).slice(0, 160) + ' ; réseau avec proxy factice : ' + through + ', après clear : ' + direct +
              ' ; appliqué au réseau : ' + applied + ' ; webRequest.onAuthRequired : ' + auth };
            """),
    };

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
                else r = RunChild(spec, outDir, deadline, Note);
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
        foreach (var s in list) if (results.TryGetValue(s.Key, out var r)) exts.Add(r.DeepClone());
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
        };
        AtomicWrite(Path.Combine(outDir, "report.json"), report.ToJsonString(JsonOut));

        var md = new StringBuilder("# Banc de test des extensions\n\n");
        md.Append($"Plume {report["plumeVersion"]} — {DateTime.Now:yyyy-MM-dd HH:mm} — {(partial ? "EN COURS" : "terminé")} en {report["durationSec"]} s\n\n");
        md.Append("| Extension | Statut | Install. | Arrière-plan | Popup | Options | Scripts de contenu | Vérifications | Erreurs | Problèmes |\n|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var s in list)
        {
            if (!results.TryGetValue(s.Key, out var r)) { md.Append($"| {s.Name} | en attente |||||||||\n"); continue; }
            string V(string k) => r[k]?.ToString() ?? "";
            var probs = (r["problems"] as JsonArray)?.Select(p => p?.ToString() ?? "").Take(6) ?? Enumerable.Empty<string>();
            md.Append($"| {s.Name} ({s.Key}) | {V("status")} | {(r["installed"]?.GetValue<bool>() == true ? "oui " + V("version") : "non")} | {r["background"]?["status"]} | {r["popup"]?["status"]} | {r["options"]?["status"]} | {V("contentSummary")} | {V("checksSummary")} | {V("errorCount")} | {Md(string.Join(" ; ", probs))} |\n");
        }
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
            lock (ResultLock) AtomicWrite(Path.Combine(_dir, "result.json"), text);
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
        try { _spec = JsonSerializer.Deserialize<Spec>(File.ReadAllText(Path.Combine(_dir, "spec.json")), JsonIn) ?? new(); } catch { }
        lock (ResultLock)
        {
            Result["key"] = _spec.Key;
            Result["name"] = _spec.Name;
            Result["source"] = _spec.Source;
            Result["finished"] = false;
        }
        try { File.WriteAllText(Path.Combine(Settings.Folder, "ext-trace.txt"), "on"); } catch { }
        s.AdBlock = false;
        s.SplashScreen = false;
        s.RestoreSession = false;
        s.HardwareAcceleration = false;
        s.ForceDarkAllSites = false;
        s.DarkSites = false;
        s.Save();
        Step("démarrage");
        // Filet ultime : quoi qu'il arrive, le Plume de test se ferme avant que le chef d'orchestre ne le tue
        _watchdog = new System.Threading.Timer(_ =>
        {
            AddProblem("délai de l'extension dépassé pendant l'étape « " + (Result["step"]?.ToString() ?? "?") + " »");
            Finish("BLOCAGE");
        }, null, TimeSpan.FromSeconds(Math.Max(60, _spec.TimeoutSec)), Timeout.InfiniteTimeSpan);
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
        try { CollectLog(); } catch (Exception ex) { AddProblem("lecture du journal impossible : " + ex.Message); }
        lock (ResultLock)
        {
            if (Result["problems"] is not JsonArray problems) Result["problems"] = problems = new JsonArray();
            Result["status"] = forcedStatus ?? (problems.Count == 0 ? "OK" : "ÉCHEC");
            Result["finished"] = forcedStatus != "BLOCAGE";
        }
        Save();
        if (exit) Environment.Exit(0);
    }

    public static void StartChild()
    {
        Application.Current.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await RunChildAsync(); }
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
        // Onglets ouverts tout seuls par l'extension (page de bienvenue…) : notés puis fermés
        var opened = main.ExtTabs().Where(t => !tabsBefore.Contains(t)).ToList();
        Set("tabsOpenedByExtension", new JsonArray(opened.Select(t => (JsonNode?)JsonValue.Create(t.RawUrl)).ToArray()));
        foreach (var t in opened) { try { if (main.ExtTabs().Count() > 1) main.ExtClose(t); } catch { } }

        // ── Popup et options, hors écran ──
        Step("popup");
        Set("popup", ext.Popup == null ? new JsonObject { ["status"] = "aucune" } : await TestPageAsync(ext, ext.Popup, "popup", 400, 600));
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
        foreach (var c in checks.Where(c => c.Check == null)) { checkResults.Add(new JsonObject { ["name"] = c.Name, ["ok"] = false, ["msg"] = "vérification inconnue" }); }
        var pageReports = new JsonArray();
        int pageIndex = 0;
        foreach (var url in pages)
        {
            Step("page " + url);
            var here = checks.Where(c => c.Check is { World: "main" } && c.Check.Url == url).Select(c => (c.Name, c.Check!)).ToList();
            pageReports.Add(await TestTabAsync(main, ext, url, ++pageIndex, here, checkResults));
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
            checkResults.Add(await RunCheckAsync(bg, name, check.Js, null));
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
    static async Task<JsonObject> TestPageAsync(ChromeExtension ext, string relative, string label, double w, double h)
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
                if (e.Level >= LogSeverity.Error || (e.Message ?? "").StartsWith("PLX-STACK", StringComparison.Ordinal)) { if (errors.Count < 40) errors.Add(Trunc(msg, 1500)); }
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
            string file = label + ".png";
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
        bool isBlank = rep["blank"]?.GetValue<bool>() ?? true;
        bool ok = rep["loaded"]?.GetValue<bool>() == true && !isBlank && errors.Count == 0;
        rep["status"] = ok ? "OK" : isBlank ? "BLANCHE" : rep["loaded"]?.GetValue<bool>() != true ? "NON CHARGÉE" : "ERREURS";
        if (!ok) AddProblem($"options : {rep["status"]}" + (errors.Count > 0 ? " — " + Trunc(errors[0], 300) : ""));
        AddErrorCount(errors.Count);
        return rep;
    }

    /// <summary>Visite d'une page dans un vrai onglet : scripts de contenu présentés, exceptions de leurs mondes, vérifications.</summary>
    static async Task<JsonObject> TestTabAsync(MainWindow main, ChromeExtension ext, string url, int index, List<(string Name, Check Check)> checks, JsonArray checkResults)
    {
        var rep = new JsonObject { ["url"] = url };
        bool expectIso = ExpectsIsolated(ext, url);
        rep["contentExpected"] = expectIso;
        rep["mainWorldScripts"] = ExpectsMain(ext, url);
        var world = ChromeExtensions.WorldName(ext);
        var errors = new List<string>();
        var contexts = new Dictionary<int, string>();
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
                                if (!contexts.TryGetValue(ctxId, out var name) || name != world) return;
                                var text = ed.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var desc) ? desc.GetString() : ed.GetProperty("text").GetString();
                                if (errors.Count < 40) errors.Add("exception : " + Trunc(text ?? "?", 1500));
                            }
                            else
                            {
                                if (p.GetProperty("type").GetString() is not ("error" or "assert")) return;
                                int ctxId = p.TryGetProperty("executionContextId", out var ci) ? ci.GetInt32() : 0;
                                if (!contexts.TryGetValue(ctxId, out var name) || name != world) return;
                                var parts = p.GetProperty("args").EnumerateArray().Select(a => a.TryGetProperty("value", out var v) ? v.ToString() : a.TryGetProperty("description", out var ds) ? ds.GetString() : a.GetProperty("type").GetString());
                                if (errors.Count < 40) errors.Add("console.error : " + Trunc(string.Join(" ", parts), 1500));
                            }
                        }
                    }
                    catch { }
                };
                var en = client.ExecuteDevToolsMethodAsync("Runtime.enable");
                await Task.WhenAny(en, Task.Delay(5000));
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
                await WaitUntil(() => ExtensionHost.SelfTestIsoCount(tab, ext.Id) > 0, 8000);
                int n = ExtensionHost.SelfTestIsoCount(tab, ext.Id);
                rep["isolatedContexts"] = n;
                rep["contentOk"] = n > 0;
                if (n == 0) AddProblem($"scripts de contenu : aucun monde isolé présenté sur {url}");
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

    static async Task<JsonObject> RunCheckAsync(ChromiumWebBrowser b, string name, string js, string? url)
    {
        var wrapped = "(async function(){try{\n" + js + "\n}catch(e){return {ok:false,msg:'exception : '+((e&&e.stack)||e)};}})()";
        var r = await EvalAsync(b, wrapped, 45_000);
        var o = new JsonObject { ["name"] = name, ["url"] = url };
        if (r.Error != null) { o["ok"] = false; o["msg"] = "évaluation impossible : " + r.Error; return o; }
        var obj = r.Value as JsonObject;
        try { o["ok"] = obj?["ok"]?.GetValue<bool>() == true; } catch { o["ok"] = false; }
        o["msg"] = obj?["msg"]?.ToString() ?? r.Value?.ToJsonString() ?? "pas de résultat";
        return o;
    }

    static int _errorCount;
    static void AddErrorCount(int n) { _errorCount += n; Set("errorCount", _errorCount); }

    static JsonArray ToArray(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    // ───────── Outils DevTools ─────────

    /// <summary>Évalue une expression (promesse attendue) dans le monde principal de la page ; valeur en JSON.</summary>
    static async Task<(JsonNode? Value, string? Error)> EvalAsync(ChromiumWebBrowser b, string expression, int timeoutMs)
    {
        try
        {
            if (!b.IsBrowserInitialized) return (null, "page pas prête");
            var client = b.GetDevToolsClient();
            var task = client.ExecuteDevToolsMethodAsync("Runtime.evaluate", new Dictionary<string, object>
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
            var task = client.ExecuteDevToolsMethodAsync("Page.captureScreenshot", new Dictionary<string, object> { ["format"] = "png" });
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
                if (lvl is "Error" or "Fatal" || msg.StartsWith("PLX-STACK", StringComparison.Ordinal)) Add(errors, ctx, msg);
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
}
