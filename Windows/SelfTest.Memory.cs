using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;

namespace Plume;

/// <summary>
/// Banc de mémoire (clé « memoire ») : Plume avec les réglages de l'utilisateur, processus par processus, avec un seul onglet
/// Accès rapide puis cinq vrais sites ; sans extension, puis avec les siennes (Plume relancé). Chrome et Edge, présents sur la
/// machine de test, passent par les mêmes étapes pour comparer.
/// </summary>
public static partial class SelfTest
{
    const string MemoryKey = "memoire";
    static readonly string[] MemoryPages = { "https://fr.wikipedia.org/wiki/Chat", "https://www.youtube.com/", "https://github.com/chromiumembedded/cef", "https://developer.mozilla.org/fr/", "https://www.lemonde.fr/" };
    static readonly string[] MemoryExtensions = { PassId, "agjnjboanicjcpenljmaaigopkgdnihi", VpnId, "mmioliijnhnoblpgimnlajmefafdfilb", "efaidnbmnnnibpcajpcglclefindmkaj", "opera:ublock" };

    static void MemorySettings(Settings s)
    {
        BrowserSettings(s);
        s.LiveWallpaper = true;
        if (_phase == 4) s.ForceDarkAllSites = false;
        s.RamLimiter = false;
        s.UBlockOrigin = false;
    }

    static JsonObject RunMemory(Spec spec, string outDir, DateTime deadline, Action<string> note)
    {
        var dir = Path.Combine(outDir, spec.Key);
        var profile = Path.Combine(dir, "profile");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(dir, "spec.json"), System.Text.Json.JsonSerializer.Serialize(spec, JsonOut));
        var all = new JsonObject { ["key"] = spec.Key, ["name"] = spec.Name, ["status"] = "OK", ["problems"] = new JsonArray() };
        for (int phase = 1; phase <= 4; phase++)
        {
            // 1 : sans extension ; 2 : installation ; 3 : relancé avec elles ; 4 : sans extension ni mode sombre forcé (profil neuf)
            note($"mémoire, phase {phase}");
            var psi = new ProcessStartInfo(Environment.ProcessPath!, "--selftest-child") { UseShellExecute = false, WorkingDirectory = dir };
            psi.Environment["PLUME_PROFILE"] = phase == 4 ? Path.Combine(dir, "profile4") : profile;
            psi.Environment["PLUME_SELFTEST"] = dir;
            psi.Environment["PLUME_SELFTEST_PHASE"] = phase.ToString();
            using (var p = Process.Start(psi)!) if (!p.WaitForExit(400_000)) { try { p.Kill(true); } catch { } }
            Thread.Sleep(3000);
            try { all["phase" + phase] = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, $"result-p{phase}.json"))); } catch (Exception ex) { all["phase" + phase] = ex.Message; }
            foreach (var pb in (all["phase" + phase] as JsonObject)?["problems"] as JsonArray ?? new JsonArray()) ((JsonArray)all["problems"]!).Add(JsonValue.Create($"phase {phase} : {pb}"));
        }
        foreach (var (name, exe) in new[]
        {
            ("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe"), ("edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
        })
        {
            if (!File.Exists(exe)) { all[name] = "absent"; continue; }
            try { all[name] = MeasureOther(exe, Path.Combine(dir, name)); } catch (Exception ex) { all[name] = ex.Message; }
        }
        if (((JsonArray)all["problems"]!).Count > 0) all["status"] = "ÉCHEC";
        return all;
    }

    static JsonObject MeasureOther(string exe, string profile)
    {
        var o = new JsonObject();
        var name = Path.GetFileNameWithoutExtension(exe);
        Process Launch(string urls) => Process.Start(new ProcessStartInfo(exe, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --window-size=1280,820 {urls}") { UseShellExecute = false })!;
        var main = Launch("");
        Thread.Sleep(15_000);
        o["accueil15s"] = Census(main.Id);
        Thread.Sleep(110_000);
        o["accueil"] = Census(main.Id);
        foreach (var u in MemoryPages) { using (Launch(u)) { } Thread.Sleep(8000); }
        Thread.Sleep(100_000);
        o["cinqSites"] = Census(main.Id);
        foreach (var p in Process.GetProcessesByName(name)) using (p) try { p.Kill(true); } catch { }
        Thread.Sleep(2000);
        return o;
    }

    /// <summary>Mémoire d'un navigateur, processus par processus (Mo : part privée en mémoire vive, comme le Gestionnaire des tâches ; et mémoire réservée).</summary>
    static JsonObject Census(int root)
    {
        var all = Native.Processes();
        var mine = new HashSet<int> { root };
        for (bool more = true; more;) { more = false; foreach (var p in all) if (mine.Contains(p.Parent) && mine.Add(p.Pid)) more = true; }
        var rows = new JsonArray();
        long ws = 0, bytes = 0;
        foreach (var p in all.Where(p => mine.Contains(p.Pid)).OrderByDescending(p => p.PrivateWorkingSet))
        {
            var line = Native.CommandLine(p.Pid);
            var kind = p.Pid == root ? "principal" : Regex.Match(line, @"--utility-sub-type=(\S+)") is { Success: true } u ? u.Groups[1].Value : Regex.Match(line, @"--type=(\S+)") is { Success: true } t ? t.Groups[1].Value : p.Name;
            if (line.Contains("--extension-process")) kind += " (extension)";
            var id = Regex.Match(line, @"--renderer-client-id=(\d+)");
            if (id.Success) kind += " " + id.Groups[1].Value;
            rows.Add((JsonNode?)JsonValue.Create($"{kind} : {p.PrivateWorkingSet / 1048576.0:0.0} / {p.PrivateBytes / 1048576.0:0.0}"));
            ws += p.PrivateWorkingSet; bytes += p.PrivateBytes;
        }
        return new JsonObject { ["totalMo"] = ws / 1048576, ["reserveMo"] = bytes / 1048576, ["processus"] = rows };
    }

    static JsonObject OwnCensus(MainWindow main)
    {
        var o = Census(Environment.ProcessId);
        var gc = GC.GetGCMemoryInfo(GCKind.Any);
        o["menage"] = $"{MemoryCare.Stats.Count} fois, {MemoryCare.Stats.FreedMb} Mo rendus, {MemoryCare.Stats.MaxMs} ms au plus";
        o["net"] = $"tas {GC.GetTotalMemory(false) / 1048576} Mo, réservé {gc.TotalCommittedBytes / 1048576} Mo, gen0 {GC.CollectionCount(0)}, gen2 {GC.CollectionCount(2)}";
        o["pages"] = new JsonArray(main.ExtTabs().Where(t => t.Browser != null).Select(t => (t.RawUrl, B: t.Browser!)).Concat(ExtensionHost.OwnBrowsers().Select(b => (RawUrl: b.Address ?? "", B: b)))
            .Select(x => (JsonNode?)JsonValue.Create($"{GxEngine.RendererOf(x.B)} {Trunc(x.RawUrl, 90)}")).ToArray());
        return o;
    }

    /// <summary>Ce qui remplit le tas .NET, par type (outil dotnet-gcdump, installé par le workflow).</summary>
    static async Task<JsonNode?> HeapTypes()
    {
        try
        {
            var file = Path.Combine(_dir, $"tas-{_phase}.gcdump");
            string Run(string args)
            {
                using var p = Process.Start(new ProcessStartInfo("dotnet-gcdump", args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
                var text = p.StandardOutput.ReadToEndAsync();
                var err = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(90_000)) { p.Kill(true); return "délai"; }
                return text.Result + err.Result;
            }
            var first = await Task.Run(() => Run($"collect -p {Environment.ProcessId} -o \"{file}\""));
            if (!File.Exists(file)) return JsonValue.Create(Trunc(first, 500));
            var report = await Task.Run(() => Run($"report \"{file}\""));
            return new JsonArray(report.Split('\n').Take(45).Select(l => (JsonNode?)JsonValue.Create(Trunc(l.Trim(), 160))).ToArray());
        }
        catch (Exception ex) { return JsonValue.Create(ex.Message); }
    }

    static async Task RunMemoryAsync()
    {
        if (!await WaitUntil(() => Application.Current.MainWindow is MainWindow { IsLoaded: true }, 60_000)) { AddProblem("la fenêtre de Plume ne s'est pas ouverte"); return; }
        var main = (MainWindow)Application.Current.MainWindow;
        main.WindowState = WindowState.Normal;
        main.Width = 1280; main.Height = 820;
        if (_phase == 2)
        {
            await WaitUntil(() => ExtensionHost.SelfTestReady, 30_000);
            foreach (var source in MemoryExtensions)
            {
                Step("installation " + source);
                try { await ChromeExtensions.InstallFromStoreAsync(source.StartsWith("opera:") ? "https://addons.opera.com/extensions/details/" + source[6..] + "/" : source); }
                catch (Exception ex) { AddProblem("installation " + source + " : " + ex.Message); }
            }
            await Task.Delay(45_000); // premières données (listes, configuration)
            return;
        }
        Step("accueil");
        await Task.Delay(15_000);
        Set("accueil15s", OwnCensus(main));
        await Task.Delay(110_000);
        Set("accueil", OwnCensus(main));
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        await Task.Delay(1500);
        Set("accueilApresNettoyage", OwnCensus(main));
        if (_phase != 4) Set("tas", await HeapTypes());
        Set("scripts", new JsonArray(ChromeExtensions.IsolatedScripts().Select(s => (JsonNode?)JsonValue.Create($"{s.World} : {s.Source.Length / 1024} Ko"))
            .Concat(ChromeExtensions.Installed.Where(e => e.Enabled).SelectMany(e => e.Scripts.Select(s => (e, s)))
                .Select(x => (x.e, x.s, Kb: x.s.Js.Concat(x.s.Css).Sum(f => { try { return new FileInfo(Path.Combine(x.e.Folder, f.TrimStart('/'))).Length; } catch { return 0; } }) / 1024))
                .Where(x => x.Kb > 20).Select(x => (JsonNode?)JsonValue.Create($"{Trunc(x.e.Name, 14)} {x.Kb} Ko {x.s.RunAt} {x.s.World} cadres={x.s.AllFrames} {Trunc(string.Join(' ', x.s.Matches), 90)}"))).ToArray()));
        Step("sites");
        foreach (var url in MemoryPages) { await main.SelfTestNewTab(url, false); await Task.Delay(8000); }
        await Task.Delay(100_000);
        Set("cinqSites", OwnCensus(main));
        // Tas JavaScript de chaque page, script de Plume compris
        var heaps = new JsonArray();
        foreach (var t in main.ExtTabs().Where(t => t.Browser != null))
        {
            try
            {
                using var h = await t.DevToolsAsync("Runtime.getHeapUsage", new());
                heaps.Add((JsonNode?)JsonValue.Create($"{Trunc(t.RawUrl, 40)} : {h?.RootElement.GetProperty("usedSize").GetDouble() / 1048576:0.0} / {h?.RootElement.GetProperty("totalSize").GetDouble() / 1048576:0.0}"));
            }
            catch (Exception ex) { heaps.Add((JsonNode?)JsonValue.Create(ex.Message)); }
        }
        Set("tasPages", heaps);
    }
}
