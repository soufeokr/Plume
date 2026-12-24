using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Banc de test, profil combiné : toutes les extensions de l'utilisateur dans un seul Plume, comme chez lui.
/// Phase 1 : installation des 9 extensions, ouverture des onglets de la session, temps laissé aux extensions (listes de
/// filtres, configuration distante), puis fermeture normale de Plume (session, stockage des extensions, moteur).
/// Phase 2 : Plume relancé avec ces données (session restaurée) : temps de démarrage, arrière-plans prêts, popups,
/// scripts de contenu de chaque extension, interactions (trois bloqueurs ensemble, Proton Pass et Proton VPN sur
/// account.proton.me). Phase 3 : relance avec Adblock Plus sous son ancien identifiant (« opera-adblock-plus », celui
/// de l'installation de l'utilisateur) et le bloqueur de Plume actif, comme chez lui.
/// Chaque phase est un processus à part : un plantage est relevé (code de sortie, journal des évènements Windows,
/// crash.txt, journal du moteur, vidages mémoire si le workflow les active) sans arrêter le banc.
/// </summary>
public static partial class SelfTest
{
    const string PassId = "ghmbeldphafepmbegfdlkpapadhbakde";
    const string VpnId = "jplgfhpmjnbigmhklmmbgecoobifkmpa";
    const string UbolId = "ddkjiahejlhfcafbddmgiahcphecmpfh";
    const string AbpSource = "opera:adblock-plus";
    /// <summary>Identifiant d'Adblock Plus Opera dans les anciennes versions de Plume (dossier de l'utilisateur).</summary>
    const string AbpLegacyId = "opera-adblock-plus";
    const string PdfUrl = "https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf";
    const string ProtonAccount = "https://account.proton.me/";

    static Spec CombinedSpec() => new()
    {
        Key = "combine",
        Name = "Profil combiné : les 9 extensions de l'utilisateur, Plume relancé avec ses données",
        Sources = new[]
        {
            "jfnmkihlclfepcjmfeobaijabammoegd", "agjnjboanicjcpenljmaaigopkgdnihi", PassId, VpnId, "opera:ublock",
            UbolId, "mmioliijnhnoblpgimnlajmefafdfilb", "efaidnbmnnnibpcajpcglclefindmkaj", AbpSource,
        },
        // Onglets de la session (restaurés au redémarrage)
        Pages = new[] { "https://www.youtube.com/", ProtonAccount, "https://play.pokemonshowdown.com/", PdfUrl, "https://fr.wikipedia.org/" },
        Checks = new[] { "normal-requests", "block-ads", "proton-external" },
        Last = true,
        TimeoutSec = 600,
        WarmupSec = 90,
    };

    /// <summary>Délai d'une phase du profil combiné (watchdog interne ; le chef d'orchestre ajoute une marge).</summary>
    static int PhaseTimeoutSec(Spec spec, int phase) => phase switch { 1 => spec.TimeoutSec, 2 => 480, _ => 240 };

    /// <summary>Identifiant que Plume donne à une extension d'après sa source (magasin Chrome ou Opera).</summary>
    static string SourceId(string source) =>
        source.StartsWith("opera:", StringComparison.OrdinalIgnoreCase) ? ChromeExtensions.ChromeStyleId("opera:" + source[6..].ToLowerInvariant()) : source.ToLowerInvariant();

    /// <summary>Réglages de l'utilisateur qui comptent au démarrage (session restaurée, mode sombre forcé, HTTPS seulement).</summary>
    static void CombinedSettings(Settings s)
    {
        s.RestoreSession = true;
        s.ForceDarkAllSites = true;
        s.DarkSites = true;
        s.HttpsOnly = true;
        // Phase 2 : bloqueur de Plume coupé, pour que les blocages mesurés soient ceux des extensions ;
        // phase 3 : actif, comme chez l'utilisateur
        s.AdBlock = _phase == 3;
    }

    // ───────── Vérifications du profil combiné ─────────

    /// <summary>
    /// Trois bloqueurs ensemble (uBO complet : webRequest bloquant ; uBO Lite et Adblock Plus : DNR) : les requêtes normales
    /// passent vite (aucune n'attend indéfiniment un écouteur webRequest, aucune n'est bloquée à tort). Les régies : block-ads.
    /// </summary>
    const string BlockersTogetherJs = """
        var one = function (u) {
          var t0 = performance.now();
          var p = fetch(u, { mode: 'no-cors', cache: 'no-store' }).then(function () { return 'chargé'; }, function () { return 'bloqué'; });
          return Promise.race([p, new Promise(function (r) { setTimeout(function () { r('délai'); }, 15000); })])
            .then(function (s) { return { s: s, ms: Math.round(performance.now() - t0) }; });
        };
        var good = ['https://www.wikipedia.org/static/favicon/wikipedia.ico', 'https://upload.wikimedia.org/wikipedia/commons/6/63/Wikipedia-logo.png', 'https://example.org/'];
        var out = [], goodOk = true;
        for (var i = 0; i < good.length; i++) {
          var r = await one(good[i] + (good[i].indexOf('?') < 0 ? '?' : '&') + 't=' + Date.now());
          out.push(new URL(good[i]).host + ' : ' + r.s + ' en ' + r.ms + ' ms');
          if (r.s !== 'chargé' || r.ms > 8000) goodOk = false;
        }
        return { ok: goodOk, msg: (goodOk ? '' : 'requêtes normales gênées ; ') + out.join(' ; ') };
        """;

    /// <summary>
    /// account.proton.me parle à Proton Pass et à Proton VPN (externally_connectable vers deux extensions à la fois) ;
    /// une extension qui n'accepte pas ce site (uBO Lite) répond par une erreur, sans blocage.
    /// </summary>
    const string ProtonExternalJs = """
        if (!window.chrome || !chrome.runtime || typeof chrome.runtime.sendMessage !== 'function')
          return { ok: false, msg: 'chrome.runtime.sendMessage absent de la page (typeof chrome = ' + typeof window.chrome + ')' };
        var send = function (id, m) {
          return new Promise(function (r) {
            var t0 = performance.now(), done = false;
            setTimeout(function () { if (!done) r({ to: true, ms: 10000 }); }, 10000);
            try {
              chrome.runtime.sendMessage(id, m, function (res) {
                done = true;
                var le = chrome.runtime.lastError;
                r({ res: res, err: le ? (le.message || String(le)) : null, ms: Math.round(performance.now() - t0) });
              });
            } catch (e) { done = true; r({ err: 'exception : ' + e, ms: 0 }); }
          });
        };
        var all = await Promise.all([send('__PASS__', { type: 'pass-installed' }), send('__VPN__', { type: 'plume-selftest-ping' }), send('__OTHER__', { type: 'plume-selftest-ping' })]);
        var pass = all[0], vpn = all[1], other = all[2], vpnListens = __VPN_LISTENS__;
        var show = function (x) { return x.to ? 'pas de réponse en 10 s' : (x.err ? 'erreur « ' + x.err + ' »' : 'réponse ' + String(JSON.stringify(x.res)).slice(0, 160)) + ' (' + x.ms + ' ms)'; };
        var passOk = !pass.to && !pass.err && !!pass.res && typeof pass.res === 'object';
        var vpnOk = !vpn.to && !(vpn.err && /^exception/.test(vpn.err)) && !(vpnListens && vpn.err && /Receiving end does not exist/i.test(vpn.err));
        var otherOk = !other.to && !!other.err;
        return { ok: passOk && vpnOk && otherOk, msg: 'Pass : ' + show(pass) + ' ; VPN (onMessageExternal dans son code : ' + vpnListens + ') : ' + show(vpn) + ' ; extension non autorisée : ' + show(other) };
        """;

    // ───────── Chef d'orchestre ─────────

    /// <summary>Profil combiné : trois Plume lancés l'un après l'autre sur le même profil (installation, relance, ancien identifiant).</summary>
    static JsonObject RunCombined(Spec spec, string outDir, DateTime deadline, Action<string> note)
    {
        var dir = Path.Combine(outDir, spec.Key);
        var profile = Path.Combine(dir, "profile");
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "ext-trace.txt"), "on");
        File.WriteAllText(Path.Combine(dir, "spec.json"), System.Text.Json.JsonSerializer.Serialize(spec, JsonOut));
        var sw = Stopwatch.StartNew();
        var r = new JsonObject
        {
            ["key"] = spec.Key,
            ["name"] = spec.Name,
            ["sources"] = new JsonArray(spec.Sources.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
        };
        var problems = new JsonArray();
        var phases = new JsonArray();
        string[] titles = { "", "installation des extensions, puis fermeture", "redémarrage avec les données, tests", "redémarrage, Adblock Plus sous son ancien identifiant, bloqueur de Plume actif" };
        for (int phase = 1; phase <= 3; phase++)
        {
            int timeoutSec = PhaseTimeoutSec(spec, phase) + 60;
            if (DateTime.UtcNow + TimeSpan.FromSeconds(Math.Min(timeoutSec, 120)) > deadline)
            {
                problems.Add(JsonValue.Create($"phase {phase} pas lancée : délai global du banc dépassé"));
                break;
            }
            JsonObject? legacy = null;
            if (phase == 3) legacy = RenameAbpToLegacy(profile, spec);
            note($"{spec.Key} : phase {phase} ({titles[phase]})");
            var ph = RunPhase(spec, dir, profile, phase, timeoutSec, deadline);
            ph["title"] = titles[phase];
            if (legacy != null) ph["legacyAbp"] = legacy;
            phases.Add(ph);
            foreach (var p in (ph["problems"] as JsonArray ?? new JsonArray()).Take(40))
                problems.Add(JsonValue.Create($"phase {phase} : {p}"));
            note($"{spec.Key} : phase {phase} : {ph["status"]} en {ph["durationSec"]} s");
            if (phase == 1 && (ph["installs"] as JsonArray)?.OfType<JsonObject>().Any(i => i["installed"]?.GetValue<bool>() == true) != true)
            {
                problems.Add(JsonValue.Create("aucune extension installée : relances pas testées"));
                break;
            }
        }
        r["phases"] = phases;
        // Démarrages avec données existantes : ce qui plantait chez l'utilisateur
        r["startup"] = new JsonArray(phases.OfType<JsonObject>().Where(p => p["phase"]?.GetValue<int>() > 1)
            .Select(p => (JsonNode?)new JsonObject { ["phase"] = p["phase"]?.DeepClone(), ["status"] = p["status"]?.DeepClone(), ["startup"] = p["startup"]?.DeepClone() }).ToArray());
        r["durationSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
        r["problems"] = problems;
        var statuses = phases.OfType<JsonObject>().Select(p => p["status"]?.ToString() ?? "").ToList();
        r["status"] = statuses.Any(s => s.StartsWith("PLANTAGE")) ? "PLANTAGE" : statuses.Any(s => s == "BLOCAGE") ? "BLOCAGE"
                    : problems.Count == 0 && statuses.Count == 3 ? "OK" : "ÉCHEC";
        for (int i = 0; i < 5; i++)
        {
            try { Directory.Delete(profile, true); break; } catch { Thread.Sleep(1000); }
        }
        return r;
    }

    /// <summary>Une phase : un Plume sur le profil commun, attendu (délai borné) ; plantage analysé s'il y en a un.</summary>
    static JsonObject RunPhase(Spec spec, string dir, string profile, int phase, int timeoutSec, DateTime deadline)
    {
        var sw = Stopwatch.StartNew();
        var since = DateTime.UtcNow;
        int timeout = (int)Math.Min(timeoutSec * 1000.0, Math.Max(30_000, (deadline - DateTime.UtcNow).TotalMilliseconds));
        var cefLog = Path.Combine(profile, "cef.log");
        long cefStart = File.Exists(cefLog) ? new FileInfo(cefLog).Length : 0;
        int? exitCode = null;
        bool killed = false;
        string? startError = null;
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, "--selftest-child") { UseShellExecute = false, WorkingDirectory = dir };
            psi.Environment["PLUME_PROFILE"] = profile;
            psi.Environment["PLUME_SELFTEST"] = dir;
            psi.Environment["PLUME_SELFTEST_PHASE"] = phase.ToString();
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
        // Processus du moteur fermés, fichiers du profil libérés
        Thread.Sleep(2000);

        JsonObject r;
        try { r = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, $"result-p{phase}.json")))!.AsObject(); }
        catch { r = new JsonObject(); }
        r["phase"] = phase;
        r["durationSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
        r["exitCode"] = exitCode;
        if (exitCode is int code && code != 0) r["exitCodeHex"] = $"0x{code:X8}";
        var problems = r["problems"] as JsonArray ?? new JsonArray();
        bool finished = r["finished"]?.GetValue<bool>() == true;
        var step = r["step"]?.ToString() ?? "démarrage";
        bool early = step is "démarrage" or "fenêtre" or "extensions" or "arrière-plans" or "session";
        bool crashed = false;
        if (startError != null) problems.Add(JsonValue.Create("lancement impossible : " + startError));
        if (killed && finished) problems.Add(JsonValue.Create($"Plume ne s'est pas fermé après les tests (arrêté au bout de {timeout / 1000} s) : fermeture bloquée"));
        else if (killed) problems.Add(JsonValue.Create($"Plume bloqué : arrêté au bout de {timeout / 1000} s (dernière étape : {step})"));
        else if (!finished && startError == null)
        {
            crashed = true;
            problems.Add(JsonValue.Create($"Plume s'est fermé tout seul{(phase > 1 && early ? " AU DÉMARRAGE" : "")} (code {exitCode?.ToString() ?? "?"}{(exitCode is int c2 && c2 != 0 ? $" = 0x{c2:X8}" : "")}, dernière étape : {step}) : plantage"));
        }
        else if (exitCode is int c3 && c3 != 0) problems.Add(JsonValue.Create($"Plume s'est fermé avec le code {c3} (0x{c3:X8}) après les tests"));
        r["crash"] = crashed;
        // Indices du plantage : écrits par Plume (crash.txt), par le moteur (cef.log), par Windows (évènements, vidages)
        var forensic = Forensics(profile, since, cefLog, cefStart, crashed || killed || (exitCode is int c4 && c4 != 0));
        if (forensic.Count > 0) r["forensics"] = forensic;
        // Journal de Plume de cette phase, gardé à côté (le profil est effacé à la fin)
        var log = Path.Combine(profile, "ext-install.log");
        try
        {
            if (File.Exists(log + ".old")) { File.Copy(log + ".old", Path.Combine(dir, $"ext-install-p{phase}.old.log"), true); File.Delete(log + ".old"); }
            if (File.Exists(log))
            {
                File.Copy(log, Path.Combine(dir, $"ext-install-p{phase}.log"), true);
                if (!finished) r["logTail"] = new JsonArray(File.ReadLines(log).TakeLast(80).Select(l => (JsonNode?)JsonValue.Create(Trunc(l, 400))).ToArray());
                File.Delete(log);
            }
        }
        catch { }
        r["problems"] = problems;
        r["status"] = crashed ? (phase > 1 && early ? "PLANTAGE AU DÉMARRAGE" : "PLANTAGE") : killed && !finished ? "BLOCAGE"
                    : problems.Count == 0 ? "OK" : "ÉCHEC";
        r.Remove("finished");
        return r;
    }

    /// <summary>Indices d'un plantage : crash.txt, erreurs du moteur, journal des évènements Windows, vidages mémoire.</summary>
    static JsonObject Forensics(string profile, DateTime since, string cefLog, long cefStart, bool abnormal)
    {
        var o = new JsonObject();
        var crash = Path.Combine(profile, "crash.txt");
        if (File.Exists(crash))
        {
            try
            {
                var c = File.ReadAllText(crash);
                o["crashTxt"] = c.Length > 6000 ? c[..6000] + "…" : c;
                File.Move(crash, Path.Combine(profile, $"crash-{DateTime.UtcNow.Ticks}.txt"), true); // la phase suivante repart sans
            }
            catch { }
        }
        // Moteur (Chromium) : erreurs fatales et contrôles ratés (CHECK) de cette phase
        try
        {
            if (File.Exists(cefLog))
            {
                using var fs = new FileStream(cefLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (cefStart > 0 && cefStart <= fs.Length) fs.Seek(cefStart, SeekOrigin.Begin);
                using var rd = new StreamReader(fs);
                var lines = new List<string>();
                string? l;
                while ((l = rd.ReadLine()) != null) lines.Add(l);
                var fatal = lines.Where(x => x.Contains(":FATAL:") || x.Contains("Check failed") || x.Contains(":ERROR:")).Take(40).ToList();
                if (fatal.Count > 0) o["cefErrors"] = new JsonArray(fatal.Select(x => (JsonNode?)JsonValue.Create(Trunc(x, 500))).ToArray());
                if (abnormal) o["cefTail"] = new JsonArray(lines.TakeLast(30).Select(x => (JsonNode?)JsonValue.Create(Trunc(x, 500))).ToArray());
            }
        }
        catch (Exception ex) { o["cefLogError"] = ex.Message; }
        if (!abnormal) return o;
        // Windows : .NET Runtime (pile managée, dépassement de pile), Application Error (module fautif), rapport d'erreurs
        try
        {
            long ms = (long)(DateTime.UtcNow - since).TotalMilliseconds + 10_000;
            var psi = new ProcessStartInfo("wevtutil") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var a in new[] { "qe", "Application", "/rd:true", "/c:40", "/f:text",
                         $"/q:*[System[(Provider[@Name='.NET Runtime'] or Provider[@Name='Application Error'] or Provider[@Name='Windows Error Reporting']) and TimeCreated[timediff(@SystemTime) <= {ms}]]]" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15_000);
            var events = Regex.Split(text, @"(?=Event\[\d+\])").Where(e => e.Contains("Plume", StringComparison.OrdinalIgnoreCase)).Take(8)
                .Select(e => (JsonNode?)JsonValue.Create(Trunc(e.Trim(), 5000))).ToArray();
            o["windowsEvents"] = new JsonArray(events);
        }
        catch (Exception ex) { o["windowsEventsError"] = ex.Message; }
        // Vidages mémoire de Windows (WER LocalDumps, activés par le workflow) : analysés par le workflow après le banc
        try
        {
            var dumps = Environment.GetEnvironmentVariable("PLUME_DUMPS");
            if (!string.IsNullOrEmpty(dumps) && Directory.Exists(dumps))
                o["dumps"] = new JsonArray(new DirectoryInfo(dumps).GetFiles("*.dmp").Where(f => f.LastWriteTimeUtc >= since.AddSeconds(-5))
                    .Select(f => (JsonNode?)JsonValue.Create($"{f.Name} ({f.Length / 1024} Ko)")).ToArray());
        }
        catch { }
        return o;
    }

    /// <summary>
    /// Avant la phase 3 : Adblock Plus prend l'identifiant des anciennes versions de Plume (« opera-adblock-plus », celui du
    /// dossier de l'utilisateur), avec ses données et sa trace de démarrage, comme si Plume avait été mis à jour par-dessus.
    /// </summary>
    static JsonObject RenameAbpToLegacy(string profile, Spec spec)
    {
        var o = new JsonObject();
        if (!spec.Sources.Contains(AbpSource)) return o;
        var id = SourceId(AbpSource);
        try
        {
            var ext = Path.Combine(profile, "start", "ext");
            if (Directory.Exists(Path.Combine(ext, id)))
            {
                Directory.Move(Path.Combine(ext, id), Path.Combine(ext, AbpLegacyId));
                o["folder"] = $"{id} → {AbpLegacyId}";
            }
            else o["folder"] = "dossier d'Adblock Plus introuvable";
            var data = Path.Combine(profile, "extdata");
            var moved = new JsonArray();
            if (Directory.Exists(data))
                foreach (var f in Directory.GetFiles(data, id + ".*"))
                {
                    var name = AbpLegacyId + Path.GetFileName(f)[id.Length..];
                    File.Move(f, Path.Combine(data, name), true);
                    moved.Add(JsonValue.Create(name));
                }
            o["data"] = moved;
            foreach (var f in new[] { Path.Combine(profile, "settings.json"), Path.Combine(data, "_versions.json") })
                if (File.Exists(f)) File.WriteAllText(f, File.ReadAllText(f).Replace(id, AbpLegacyId));
        }
        catch (Exception ex) { o["error"] = ex.Message; }
        return o;
    }

    static void CompareWithSingle(JsonObject combined, List<Spec> list, Dictionary<string, JsonObject> results)
    {
        var p2 = (combined["phases"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => p["phase"]?.GetValue<int>() == 2);
        var per = p2?["perExtension"] as JsonObject;
        var rows = new JsonArray();
        foreach (var src in (combined["sources"] as JsonArray ?? new JsonArray()).Select(s => s?.ToString() ?? ""))
        {
            var single = list.FirstOrDefault(s => s.Sources.Length == 0 && string.Equals(s.Source, src, StringComparison.OrdinalIgnoreCase));
            JsonObject? sr = single != null && results.TryGetValue(single.Key, out var x) ? x : null;
            var cr = per?[src] as JsonObject;
            string? sBg = sr?["background"]?["status"]?.ToString(), sPop = sr?["popup"]?["status"]?.ToString();
            string? cBg = cr?["background"]?.ToString(), cPop = cr?["popup"]?.ToString();
            var row = new JsonObject
            {
                ["source"] = src,
                ["name"] = cr?["name"]?.DeepClone() ?? sr?["name"]?.DeepClone(),
                ["singleKey"] = single?.Key,
                ["single"] = sr == null ? null : new JsonObject { ["status"] = sr["status"]?.DeepClone(), ["background"] = sBg, ["popup"] = sPop, ["errorCount"] = sr["errorCount"]?.DeepClone() },
                ["combined"] = cr?.DeepClone(),
            };
            // Ce qui marche seul mais plus en combiné : problème d'interaction entre extensions
            var regress = new List<string>();
            if (sBg == "OK" && cBg != null && cBg != "OK") regress.Add("arrière-plan " + cBg);
            if (sPop == "OK" && cPop != null && cPop != "OK") regress.Add("popup " + cPop);
            if (regress.Count > 0) row["interactionRegression"] = string.Join(", ", regress);
            rows.Add(row);
        }
        combined["comparison"] = rows;
    }

    static void CombinedMarkdown(StringBuilder md, JsonObject c)
    {
        md.Append($"\n## {c["name"]} — {c["status"]} ({c["durationSec"]} s)\n\n| Phase | Statut | Durée | Démarrage | Problèmes |\n|---|---|---|---|---|\n");
        foreach (var p in (c["phases"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var st = p["startup"] as JsonObject;
            var start = st == null ? "" : $"fenêtre {st["windowSec"]} s, extensions {st["extensionsSec"]} s, arrière-plans {st["backgroundsReadySec"]} s";
            var probs = (p["problems"] as JsonArray)?.Select(x => x?.ToString() ?? "").Take(8) ?? Enumerable.Empty<string>();
            md.Append($"| {p["phase"]} ({p["title"]}) | {p["status"]} | {p["durationSec"]} s | {Md(start)} | {Md(string.Join(" ; ", probs))} |\n");
        }
        md.Append("\n| Extension | Seule : statut / arrière-plan / popup | Combiné : arrière-plan (prêt à) / popup / erreurs | Interaction |\n|---|---|---|---|\n");
        foreach (var row in (c["comparison"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var s = row["single"];
            var k = row["combined"];
            md.Append($"| {row["name"] ?? row["source"]} | {(s == null ? "non testée" : $"{s["status"]} / {s["background"]} / {s["popup"]}")} | " +
                      $"{(k == null ? "—" : $"{k["background"]} ({k["backgroundReadySec"]} s) / {k["popup"]} / {k["errorCount"]}")} | {row["interactionRegression"] ?? ""} |\n");
        }
    }

    // ───────── Plume de test du profil combiné (--selftest-child, PLUME_SELFTEST_PHASE) ─────────

    static DateTime _processStart = DateTime.UtcNow;
    static double SinceStart() => Math.Round((DateTime.UtcNow - _processStart).TotalSeconds, 1);

    static async Task RunCombinedChildAsync()
    {
        MainWindow? main = null;
        try
        {
            try { _processStart = Process.GetCurrentProcess().StartTime.ToUniversalTime(); } catch { }
            var startup = new JsonObject();
            Step("fenêtre");
            if (!await WaitUntil(() => Application.Current.MainWindow is MainWindow { IsLoaded: true }, 60_000)) AddProblem("la fenêtre de Plume ne s'est pas ouverte");
            else
            {
                main = (MainWindow)Application.Current.MainWindow;
                startup["windowSec"] = SinceStart();
                Set("startup", startup.DeepClone());
                main.Closing += (_, e) =>
                {
                    if (_finished == 1) return;
                    e.Cancel = true;
                    AddProblem("Plume a voulu fermer sa fenêtre pendant l'étape « " + (Result["step"]?.ToString() ?? "?") + " » : " + Trunc(Environment.StackTrace, 1500));
                };
                Step("extensions");
                if (!await WaitUntil(() => ExtensionHost.SelfTestReady, 30_000)) AddProblem("le système d'extensions n'a pas démarré");
                else
                {
                    startup["extensionsSec"] = SinceStart();
                    Set("startup", startup.DeepClone());
                    if (_phase == 1) await CombinedInstallAsync(main);
                    else await CombinedRestartAsync(main, startup, fullTests: _phase == 2);
                }
            }
        }
        catch (Exception ex) { AddProblem("erreur du banc : " + ex); }
        try { CollectCombinedLog(); } catch (Exception ex) { AddProblem("lecture du journal impossible : " + ex.Message); }
        Finish(null, exit: false);
        CloseCleanly(main);
    }

    /// <summary>Fermeture normale de Plume (comme le bouton ✕) : session, réglages, stockage des extensions et moteur écrits.</summary>
    static void CloseCleanly(MainWindow? main)
    {
        Set("closeRequestedSec", SinceStart());
        ChromeExtensions.Log("SELFTEST fermeture normale de Plume");
        // Filet : Plume qui ne se ferme pas est arrêté (le chef d'orchestre le note : code 4)
        new Thread(() => { Thread.Sleep(60_000); Environment.Exit(4); }) { IsBackground = true }.Start();
        try
        {
            if (main != null) main.Close();
            // Fenêtres annexes encore ouvertes : l'application se ferme quand même
            Application.Current.Dispatcher.BeginInvoke(new Action(() => { try { Application.Current.Shutdown(); } catch { } }), System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (Exception ex) { ChromeExtensions.Log("SELFTEST fermeture : " + ex.Message); try { Application.Current.Shutdown(); } catch { Environment.Exit(5); } }
    }

    static IEnumerable<(string Source, string Id)> CombinedIds() => _spec.Sources.Select(s => (s, SourceId(s)));

    /// <summary>Extensions du profil combiné installées (avec l'ancien identifiant d'ABP en phase 3).</summary>
    static List<(string Source, ChromeExtension Ext)> CombinedExtensions() =>
        CombinedIds().Select(x => (x.Source, Ext: ChromeExtensions.Installed.FirstOrDefault(e => e.Id == x.Id) ??
                                                  (x.Source == AbpSource ? ChromeExtensions.Installed.FirstOrDefault(e => e.Id == AbpLegacyId) : null)))
                     .Where(x => x.Ext != null).Select(x => (x.Source, x.Ext!)).ToList();

    /// <summary>Phase 1 : installation par le vrai code de Plume, onglets de la session, temps laissé aux extensions.</summary>
    static async Task CombinedInstallAsync(MainWindow main)
    {
        var tabsBefore = main.ExtTabs().ToHashSet();
        var installs = new JsonArray();
        foreach (var src in _spec.Sources)
        {
            Step("installation " + src);
            var source = src.StartsWith("opera:", StringComparison.OrdinalIgnoreCase) ? "https://addons.opera.com/extensions/details/" + src[6..] + "/" : src;
            var o = new JsonObject { ["source"] = src, ["id"] = SourceId(src) };
            var sw = Stopwatch.StartNew();
            try
            {
                var install = ChromeExtensions.InstallFromStoreAsync(source);
                if (await Task.WhenAny(install, Task.Delay(200_000)) != install) throw new TimeoutException("installation bloquée (200 s)");
                await install;
                var ext = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == SourceId(src));
                o["installed"] = ext != null;
                o["name"] = ext?.Name;
                o["version"] = ext?.Version;
                if (ext == null) AddProblem($"{src} : installée mais absente de la liste des extensions");
            }
            catch (Exception ex) { o["installed"] = false; o["error"] = ex.Message; AddProblem($"installation de {src} : {ex.Message}"); }
            o["sec"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
            installs.Add(o);
            Set("installs", installs.DeepClone());
        }
        Step("arrière-plans");
        var exts = CombinedExtensions();
        Set("backgrounds", await BackgroundsReadyAsync(exts, 90));

        // Onglets ouverts par les extensions (pages de bienvenue) : notés, fermés comme le ferait l'utilisateur
        Step("session");
        var opened = main.ExtTabs().Where(t => !tabsBefore.Contains(t)).ToList();
        Set("tabsOpenedByExtensions", new JsonArray(opened.Select(t => (JsonNode?)JsonValue.Create(t.RawUrl)).ToArray()));
        var session = new List<BrowserTab>();
        foreach (var url in _spec.Pages) session.Add(await main.ExtCreateTab(url, session.Count == 0));
        foreach (var t in main.ExtTabs().Where(t => !session.Contains(t)).ToList()) { try { main.ExtClose(t); } catch { } }
        Set("session", await SessionStateAsync(main, exts, 60));

        // Les extensions travaillent (listes de filtres, configuration distante, premier redémarrage de uBO)
        Step("préchauffage");
        await Task.Delay(Math.Clamp(_spec.WarmupSec, 10, 300) * 1000);
        Set("backgroundsAfterWarmup", await BackgroundsReadyAsync(exts, 20));
        Set("dnrExplain", ExplainDnr());
        Set("sessionAfterWarmup", new JsonArray(main.ExtTabs().Select(t => (JsonNode?)JsonValue.Create(t.RawUrl + " | " + t.Browser?.Address + " | " + t.Title)).ToArray()));
        Step("fin");
    }

    /// <summary>Phases 2 et 3 : Plume relancé avec ses données ; démarrage mesuré ; en phase 2, tous les tests.</summary>
    static async Task CombinedRestartAsync(MainWindow main, JsonObject startup, bool fullTests)
    {
        var exts = CombinedExtensions();
        Set("extensions", new JsonArray(exts.Select(x => (JsonNode?)new JsonObject { ["source"] = x.Source, ["id"] = x.Ext.Id, ["name"] = x.Ext.Name, ["version"] = x.Ext.Version, ["enabled"] = x.Ext.Enabled }).ToArray()));
        var missing = CombinedIds().Where(x => !exts.Any(e => e.Source == x.Source)).Select(x => x.Source).ToList();
        if (missing.Count > 0) AddProblem("extensions absentes au redémarrage : " + string.Join(", ", missing));

        Step("arrière-plans");
        var bgs = await BackgroundsReadyAsync(exts, 90);
        Set("backgrounds", bgs);
        double? allReady = bgs.Select(kv => kv.Value?["readySec"]?.GetValue<double>()).Where(v => v != null).Select(v => v!.Value).DefaultIfEmpty().Max();
        startup["backgroundsReadySec"] = allReady;
        Set("startup", startup.DeepClone());

        Step("session");
        var session = await SessionStateAsync(main, exts, 60);
        Set("session", session);
        startup["sessionLoadedSec"] = SinceStart();
        Set("startup", startup.DeepClone());

        if (!fullTests)
        {
            // Phase 3 : Plume reste ouvert un moment avec tout ce qui tourne (le plantage de l'utilisateur venait vite)
            Step("observation");
            await Task.Delay(45_000);
            Set("backgroundsAfter", await BackgroundsReadyAsync(exts, 15));
            Set("dnrExplain", ExplainDnr());
            Step("fin");
            return;
        }

        // ── Popups de chaque extension ──
        var per = new JsonObject();
        foreach (var (src, ext) in exts)
        {
            var row = new JsonObject { ["id"] = ext.Id, ["name"] = ext.Name };
            row["background"] = ext.Background == null ? "aucun" : bgs[ext.Id]?["ready"]?.GetValue<bool>() == true ? "OK" : "PAS PRÊT";
            row["backgroundReadySec"] = bgs[ext.Id]?["readySec"]?.DeepClone();
            if (ext.Popup != null)
            {
                Step("popup " + ext.Name);
                var safe = Regex.Replace(SourceId(src), "[^a-z0-9]+", "-");
                var pop = await TestPageAsync(ext, ext.Popup, "popup de " + ext.Name, 400, 600, "popup-" + safe);
                row["popup"] = pop["status"]?.DeepClone();
                row["popupDetail"] = pop;
            }
            else row["popup"] = "aucune";
            per[src] = row;
            Set("perExtension", per.DeepClone());
        }

        // ── Interactions, dans de nouveaux onglets (DevTools branché avant la navigation) ──
        var only = exts.Select(x => x.Ext).ToList();
        var vpn = exts.FirstOrDefault(x => x.Source == VpnId).Ext;
        bool vpnListens = vpn != null && ListensExternal(vpn);
        Set("vpnListensExternal", vpnListens);
        var checkResults = new JsonArray();
        var pages = new JsonArray();
        var blockers = new Check("main", Example, BlockersTogetherJs);
        var proton = new Check("main", ProtonAccount, ProtonExternalJs.Replace("__PASS__", PassId).Replace("__VPN__", VpnId).Replace("__OTHER__", UbolId)
                                                                         .Replace("__VPN_LISTENS__", vpnListens ? "true" : "false"));
        Step("page " + Example);
        pages.Add(await TestTabAsync(main, only, Example, 1, new() { ("normal-requests", blockers), ("block-ads", Checks["block-ads"]) }, checkResults));
        Set("pages", pages.DeepClone());
        Step("page " + ProtonAccount);
        pages.Add(await TestTabAsync(main, only, ProtonAccount, 2, new() { ("proton-external", proton) }, checkResults));
        Set("pages", pages.DeepClone());
        // Qui bloque quoi (règles DNR de chaque extension ; à défaut, un écouteur webRequest) et qui a reçu les messages externes
        Set("dnrExplain", ExplainDnr());
        foreach (var c in checkResults.OfType<JsonObject>().Where(c => c["name"]?.ToString() == "proton-external"))
        {
            var lines = ReadLogLines();
            bool Delivered(string id) => lines.Any(l => l.Contains("externe [" + id + "]") && l.Contains("accepté"));
            c["deliveredToPass"] = Delivered(PassId);
            c["deliveredToVpn"] = Delivered(VpnId);
            c["externalLog"] = new JsonArray(lines.Where(l => l.Contains("externe [")).TakeLast(12).Select(l => (JsonNode?)JsonValue.Create(Trunc(l, 300))).ToArray());
            // VPN : une absence de réponse est normale si son écouteur ne répond pas à un message inconnu ; il doit l'avoir reçu
            var msg = c["msg"]?.ToString() ?? "";
            bool vpnTimeoutOnly = msg.Contains("VPN (") && msg[msg.IndexOf("VPN (")..].StartsWith("VPN (onMessageExternal dans son code : true) : pas de réponse");
            if (c["ok"]?.GetValue<bool>() != true && vpnTimeoutOnly && Delivered(VpnId) && msg.StartsWith("Pass : réponse") && msg.Contains("extension non autorisée : erreur"))
                c["ok"] = true;
            c["msg"] = msg + $" ; livré à Pass : {Delivered(PassId)}, livré au VPN : {Delivered(VpnId)}";
        }
        Set("checks", checkResults.DeepClone());
        foreach (var c in checkResults.OfType<JsonObject>().Where(c => c["ok"]?.GetValue<bool>() != true))
            AddProblem($"vérification {c["name"]} : {c["msg"]}");
        Step("menus de Showdown");
        Set("menusShowdown", await ShowdownMenuAsync(main));
        // Arrière-plans toujours là après tout ça (aucun n'a planté pendant les tests)
        Set("backgroundsAfter", await BackgroundsReadyAsync(exts, 15));
        Step("fin");
    }

    /// <summary>
    /// Règles DNR qui décident de quelques requêtes de test, extension par extension (règle, liste, action, priorité) :
    /// pour savoir quel bloqueur bloque une requête normale ou laisse passer une régie quand ils sont ensemble.
    /// </summary>
    static JsonObject ExplainDnr()
    {
        var o = new JsonObject();
        try
        {
            var active = typeof(DeclarativeNetRequest).GetField("_active", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as DeclarativeNetRequest.ExtRules[];
            if (active == null) { o["error"] = "règles DNR inaccessibles"; return o; }
            o["extensions"] = new JsonArray(active.Select(x => (JsonNode?)JsonValue.Create($"{x.ExtId} : {x.Sets.Length} listes")).ToArray());
            var probes = new (string Url, string? Init, int Type)[]
            {
                ("https://www.youtube.com/", null, DeclarativeNetRequest.TMainFrame),
                ("https://www.wikipedia.org/static/favicon/wikipedia.ico", Example, DeclarativeNetRequest.TXhr),
                ("https://upload.wikimedia.org/wikipedia/commons/6/63/Wikipedia-logo.png", Example, DeclarativeNetRequest.TXhr),
                ("https://example.org/", Example, DeclarativeNetRequest.TXhr),
                ("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", Example, DeclarativeNetRequest.TXhr),
                ("https://www.google-analytics.com/analytics.js", Example, DeclarativeNetRequest.TScript),
                ("https://securepubads.g.doubleclick.net/tag/js/gpt.js", Example, DeclarativeNetRequest.TScript),
            };
            foreach (var (url, init, type) in probes)
            {
                var r = new DeclarativeNetRequest.Request(url, init, type, DeclarativeNetRequest.MethodIndex("GET"), 1);
                var per = new JsonObject();
                foreach (var x in active)
                {
                    DeclarativeNetRequest.Rule? best = null;
                    foreach (var set in x.Sets) set.Best(r, ref best);
                    if (best != null)
                        per[x.ExtId] = $"{best.Action} (règle {best.Id}, liste {best.Ruleset}, priorité {best.Priority}{(best.RegexSource != null ? ", regex " + Trunc(best.RegexSource, 120) : "")})";
                }
                var d = DeclarativeNetRequest.Decide(r, null);
                per["=> décision"] = d.Kind switch { 1 => "bloquée", 2 => "redirigée " + d.Url, _ => "autorisée" };
                o[url] = per;
            }
        }
        catch (Exception ex) { o["error"] = ex.Message; }
        // Écouteurs webRequest inscrits (extension, évènement, bloquant, filtre) et réglages réseau posés par les extensions (proxy…)
        try
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            if (typeof(WebRequest).GetField("_all", flags)?.GetValue(null) is Array all)
                o["webRequestListeners"] = new JsonArray(all.Cast<object>().Select(l =>
                {
                    string F(string n) => l.GetType().GetField(n)?.GetValue(l)?.ToString() ?? "";
                    return (JsonNode?)JsonValue.Create($"{F("Ext")} {F("Event")}{(F("Blocking") == "True" ? " bloquant" : "")} urls={Trunc(F("Urls"), 80)} types={F("Types")}");
                }).Distinct().Take(60).ToArray());
            if (typeof(ExtensionNet).GetField("Values", flags)?.GetValue(null) is System.Collections.IDictionary values)
                o["netSettings"] = Trunc(System.Text.Json.JsonSerializer.Serialize(values, new System.Text.Json.JsonSerializerOptions { IncludeFields = true }), 3000);
        }
        catch (Exception ex) { o["stateError"] = ex.Message; }
        // Proxy réellement en vigueur dans le moteur (préférence « proxy » du contexte global)
        try
        {
            var t = Cef.UIThreadTaskFactory.StartNew(() => System.Text.Json.JsonSerializer.Serialize(Cef.GetGlobalRequestContext().GetPreference("proxy")));
            o["engineProxy"] = t.Wait(5000) ? t.Result : "pas de réponse du moteur";
        }
        catch (Exception ex) { o["engineProxy"] = "illisible : " + ex.Message; }
        return o;
    }

    /// <summary>Le code de l'extension écoute-t-il runtime.onMessageExternal ? (fichiers JavaScript du paquet)</summary>
    static bool ListensExternal(ChromeExtension ext)
    {
        try
        {
            return Directory.EnumerateFiles(ext.Folder, "*.js", SearchOption.AllDirectories)
                .Any(f => new FileInfo(f).Length < 30_000_000 && File.ReadAllText(f).Contains("onMessageExternal", StringComparison.Ordinal));
        }
        catch { return false; }
    }

    /// <summary>Arrière-plans prêts (page chargée, chrome.runtime.id présent) : secondes depuis le lancement du processus.</summary>
    static async Task<JsonObject> BackgroundsReadyAsync(List<(string Source, ChromeExtension Ext)> exts, int timeoutSec)
    {
        var res = new JsonObject();
        var pending = exts.Where(x => x.Ext.Background != null).Select(x => x.Ext).ToList();
        var last = new Dictionary<string, string>();
        // Clé : identifiant (deux extensions peuvent porter le même nom non traduit)
        foreach (var x in exts.Where(x => x.Ext.Background == null)) res[x.Ext.Id] = new JsonObject { ["name"] = x.Ext.Name, ["ready"] = true, ["kind"] = "aucun" };
        var sw = Stopwatch.StartNew();
        while (pending.Count > 0 && sw.Elapsed.TotalSeconds < timeoutSec)
        {
            foreach (var e in pending.ToList())
            {
                var bg = ExtensionHost.SelfTestBackground(e.Id);
                if (bg is not { IsBrowserInitialized: true }) { last[e.Id] = "page cachée pas encore créée"; continue; }
                // API lue par la référence gardée par Plume en mode banc : Proton Pass masque volontairement chrome dans son arrière-plan
                var probe = await EvalAsync(bg, "(function(){var a=window.__plumeSelfTestApi||window.chrome;return {ready: document.readyState, id: (a && a.runtime && a.runtime.id) || null};})()", 3000);
                last[e.Id] = probe.Error ?? probe.Value?.ToJsonString() ?? "?";
                if (probe.Value is JsonObject po && po["ready"]?.ToString() == "complete" && po["id"]?.ToString() == e.Id)
                {
                    res[e.Id] = new JsonObject { ["name"] = e.Name, ["ready"] = true, ["readySec"] = SinceStart() };
                    pending.Remove(e);
                }
            }
            if (pending.Count > 0) await Task.Delay(500);
        }
        foreach (var e in pending)
        {
            res[e.Id] = new JsonObject { ["name"] = e.Name, ["ready"] = false, ["last"] = Trunc(last.GetValueOrDefault(e.Id, "?"), 400) };
            AddProblem($"arrière-plan de {e.Name} pas prêt après {timeoutSec} s ({Trunc(last.GetValueOrDefault(e.Id, "?"), 200)})");
        }
        return res;
    }

    /// <summary>Onglets ouverts (restaurés au démarrage) : chargés ? scripts de contenu de chaque extension présentés ?</summary>
    static async Task<JsonObject> SessionStateAsync(MainWindow main, List<(string Source, ChromeExtension Ext)> exts, int timeoutSec)
    {
        var tabs = main.ExtTabs().ToList();
        await WaitUntil(() => tabs.All(t => !t.IsLoading), timeoutSec * 1000, 500);
        await Task.Delay(3000); // scripts « document_idle »
        var o = new JsonObject { ["count"] = tabs.Count };
        var list = new JsonArray();
        foreach (var t in tabs)
        {
            var url = t.RawUrl;
            var row = new JsonObject { ["url"] = url, ["loading"] = t.IsLoading, ["title"] = t.Title };
            var iso = new JsonObject();
            foreach (var (_, e) in exts)
                if (ExpectsIsolated(e, url)) iso[e.Name + " (" + e.Id + ")"] = ExtensionHost.SelfTestIsoCount(t, e.Id);
            row["isolatedContexts"] = iso;
            var none = iso.Where(kv => kv.Value?.GetValue<int>() == 0).Select(kv => kv.Key).ToList();
            // Seuls les onglets chargés comptent (un onglet en arrière-plan peut attendre d'être affiché)
            if (none.Count > 0 && !t.IsLoading && t.Browser is { IsBrowserInitialized: true }) row["contentMissing"] = string.Join(", ", none);
            list.Add(row);
        }
        o["tabs"] = list;
        // Les pages de la session doivent être là (restaurées après le redémarrage)
        // (adresse de la page ou d'une visionneuse qui l'affiche, comme celle d'Acrobat pour le PDF ; consentement de YouTube…)
        var urls = tabs.SelectMany(t => new[] { t.RawUrl, t.Browser?.Address ?? "", t.Title }).Select(u => { try { return Uri.UnescapeDataString(u); } catch { return u; } }).ToList();
        var lost = _spec.Pages.Where(p => { var h = new Uri(p).Host; h = h.StartsWith("www.") ? h[4..] : h; return !urls.Any(u => u.Contains(h, StringComparison.OrdinalIgnoreCase)); }).ToList();
        if (lost.Count > 0) { o["missing"] = new JsonArray(lost.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()); AddProblem("onglets de la session absents : " + string.Join(", ", lost)); }
        return o;
    }

    /// <summary>Journal de Plume pour chacune des extensions du profil (erreurs, opérations, processus arrêtés, appels externes).</summary>
    static void CollectCombinedLog()
    {
        var lines = ReadLogLines();
        var logs = new JsonObject();
        int total = 0;
        foreach (var (src, id) in CombinedIds().Concat(_phase == 3 ? new[] { (AbpSource, AbpLegacyId) } : Array.Empty<(string, string)>()))
        {
            var name = ChromeExtensions.Installed.FirstOrDefault(e => e.Id == id)?.Name ?? src;
            // Erreurs connues de l'extension (prouvées identiques dans Chrome, voir DefaultList) : écartées ici aussi
            var spec = DefaultList().FirstOrDefault(x => x.Sources.Length == 0 && string.Equals(x.Source, src, StringComparison.OrdinalIgnoreCase));
            var known = spec == null ? new List<(string Ctx, Regex Re)>() :
                spec.Known.Select(k => (Ctx: k.Ctx, Re: new Regex(k.Pattern))).Concat(spec.KnownErrors.Select(k => (Ctx: "", Re: new Regex(Regex.Escape(k))))).ToList();
            var log = AnalyzeLog(lines, id, out var problems, out var count, (ctx, msg) => known.Any(k => (k.Ctx == "" || k.Ctx == ctx) && k.Re.IsMatch(msg)));
            if (count == 0 && problems.Count == 0 && (log["ops"] as JsonObject)?.Count == 0) continue;
            log["name"] = name;
            log["errorCount"] = count;
            logs[id] = log;
            total += count;
            lock (ResultLock)
            {
                if (Result["perExtension"]?[src] is JsonObject row) row["errorCount"] = count;
                if (Result["problems"] is not JsonArray probs) Result["problems"] = probs = new JsonArray();
                foreach (var p in problems.Take(4)) probs.Add(JsonValue.Create($"{name} : {p}"));
            }
        }
        // Erreurs du chef d'orchestre de Plume (onglets, moteur) notées dans le journal pendant cette phase
        var plume = lines.Where(l => l.Contains("SELFTEST") || l.Contains("DNR :") || l.Contains("en échec") || l.Contains("Proxy des extensions") || l.Contains("refusé par le moteur")).Take(60)
            .Select(l => (JsonNode?)JsonValue.Create(Trunc(l, 400))).ToArray();
        lock (ResultLock)
        {
            Result["logs"] = logs;
            Result["plumeLog"] = new JsonArray(plume);
            _errorCount += total;
            Result["errorCount"] = _errorCount;
        }
        Save();
    }
}
