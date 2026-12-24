using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Banc de test du navigateur lui-même (clé « navigateur »), avec les réglages de l'utilisateur : changement d'onglet (image,
/// clic, clavier), blocages de l'interface, reprise après un plantage de page, mode sombre, pages de Plume, puis les mêmes
/// mesures avec uBlock Origin. Les pages de test sont servies par ce processus.
/// </summary>
public static partial class SelfTest
{
    const string BrowserKey = "navigateur";

    static void BrowserSettings(Settings s)
    {
        s.AdBlock = true;
        s.HardwareAcceleration = true;
        s.DarkSites = true;
        s.ForceDarkAllSites = true;
        s.RamLimiter = true;
        s.RamLimitMb = 2560;
        s.RamHardLimit = true;
        s.VideoPopout = true;
        s.HttpsOnly = true;
        try { File.Delete(Path.Combine(Settings.Folder, "ext-trace.txt")); } catch { }
    }

    // ───────── Pages de test ─────────

    static HttpListener? _web;
    static int _webPort;

    static void StartWeb()
    {
        for (int i = 0; i < 20 && _web == null; i++)
        {
            var port = Random.Shared.Next(20000, 60000);
            var l = new HttpListener();
            l.Prefixes.Add($"http://localhost:{port}/");
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { l.Start(); _web = l; _webPort = port; } catch { }
        }
        _ = Task.Run(async () =>
        {
            while (_web is { IsListening: true })
            {
                try { var c = await _web.GetContextAsync(); _ = Task.Run(() => Serve(c)); } catch { }
            }
        });
    }

    static void Serve(HttpListenerContext c)
    {
        try
        {
            if (ServePage(c)) return;
            var path = c.Request.Url!.AbsolutePath;
            string type = "text/html; charset=utf-8", body;
            const string text = "<h1 id=t>Titre</h1><p id=p>Texte de la page</p>";
            switch (path)
            {
                case "/champ":
                    body = "<!doctype html><title>champ</title><input id=c style='position:fixed;left:40px;top:80px;width:320px;height:80px;font-size:40px;outline:0'>";
                    break;
                case "/anim":
                    // Dessin sur un canevas (jamais recoloré par le mode sombre) : on sait quel onglet est à l'écran, et s'il bouge
                    var color = "#" + new string((c.Request.QueryString["c"] ?? "ff0000").Where(char.IsAsciiHexDigit).ToArray());
                    body = "<!doctype html><title>anim</title><style>html,body{margin:0;height:100%;overflow:hidden}canvas{position:fixed;inset:0}input{position:fixed;left:10px;top:10px;width:200px}</style>" +
                           "<canvas id=c></canvas><input id=i><script>window.clicks=0;window.keys=0;window.frames2=0;var v=document.getElementById('c'),x=v.getContext('2d');" +
                           "addEventListener('mousedown',function(){clicks++});addEventListener('keydown',function(){keys++});addEventListener('keypress',function(){keys++});" +
                           "(function d(t){v.width=innerWidth;v.height=innerHeight;x.fillStyle='" + color + "';x.fillRect(0,0,v.width,v.height);x.fillStyle='#fff';x.fillRect((t/4)%v.width,v.height-40,40,20);frames2++;requestAnimationFrame(d)})(0)</script>";
                    break;
                case "/light":
                    body = "<!doctype html><title>claire</title><link rel=stylesheet href='http://127.0.0.1:" + _webPort + "/cross.css'><style id=dyn></style><style>body{background:#fff;color:#111}</style>" +
                           text + "<div id=x class=cross>Autre serveur</div><div id=d class=dyn>Ajouté</div><iframe id=f src='/frame' style='width:300px;height:120px'></iframe>" +
                           "<script>setTimeout(function(){document.getElementById('dyn').sheet.insertRule('.dyn{background:#fafafa;color:#222;padding:9px}',0)},600);window.chromeSeen=typeof (window.chrome&&chrome.runtime)</script>";
                    break;
                case "/cross.css":
                    type = "text/css"; body = ".cross{background-color:#ffffff;color:#101010;padding:20px}";
                    break;
                case "/trans": body = "<!doctype html><title>transition</title><style>html,body{background:#fff;color:#111;transition:background .5s,color .5s}*{transition:background-color .4s}</style>" + text + "<iframe id=f src='/frame' style='width:48px;height:48px;border:0'></iframe>"; break;
                case "/frame": body = "<!doctype html><style>body{background:#fff;color:#000}</style><p id=p>Cadre</p>"; break;
                case "/dark": body = "<!doctype html><title>sombre</title><style>body{background:#101820;color:#d0d0e0}</style>" + text; break;
                case "/spa":
                    // Application qui n'affiche son thème sombre qu'une fois lancée
                    body = "<!doctype html><title>appli</title><style>.dark{background:#14202c;color:#ccd}#r{min-height:100vh}</style><div id=r></div><script>addEventListener('load',function(){setTimeout(function(){r.className='dark';r.innerHTML=" + System.Text.Json.JsonSerializer.Serialize(text) + "},300)})</script>";
                    break;
                case "/csp":
                    c.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'";
                    body = "<!doctype html><title>stricte</title><link rel=stylesheet href='/csp.css'>" + text;
                    break;
                case "/csp.css": type = "text/css"; body = "body{background:#ffffff;color:#111111}"; break;
                default: c.Response.StatusCode = 404; body = ""; break;
            }
            var bytes = Encoding.UTF8.GetBytes(body);
            c.Response.ContentType = type;
            c.Response.ContentLength64 = bytes.Length;
            c.Response.OutputStream.Write(bytes);
            c.Response.Close();
        }
        catch { }
    }

    static string Page(string path) => $"http://localhost:{_webPort}{path}";

    // ───────── Blocages de l'interface ─────────

    /// <summary>Un fil à part demande une réponse au fil de l'interface toutes les 10 ms et note les retards.</summary>
    sealed class Pulse : IDisposable
    {
        readonly CancellationTokenSource _stop = new();
        public double Max;
        public int Over50, Over200;
        public Pulse(Dispatcher ui)
        {
            var token = _stop.Token;
            new Thread(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    var sw = Stopwatch.StartNew();
                    try { ui.InvokeAsync(() => { }, DispatcherPriority.Input).Task.Wait(token); } catch { return; }
                    var ms = sw.Elapsed.TotalMilliseconds;
                    if (ms > Max) Max = ms;
                    if (ms > 50) Over50++;
                    if (ms > 200) Over200++;
                    Thread.Sleep(10);
                }
            }) { IsBackground = true }.Start();
        }
        public JsonObject Report() => new() { ["maxMs"] = Math.Round(Max), ["plus50ms"] = Over50, ["plus200ms"] = Over200 };
        public void Dispose() => _stop.Cancel();
    }

    // ───────── Images reçues du moteur ─────────

    sealed class Paints
    {
        public int Count;
        public (int R, int G, int B) Center;
        public int Bright;
        public bool LastBright;
        public readonly Stopwatch Since = Stopwatch.StartNew();
        public double First = -1;
        public void Reset() { Count = 0; Bright = 0; First = -1; Since.Restart(); }

        public unsafe Paints(ChromiumWebBrowser b)
        {
            b.Paint += (_, e) =>
            {
                try
                {
                    if (e.IsPopup || e.Width < 20 || e.Height < 20) return;
                    var p = (byte*)e.Buffer;
                    long at = ((long)(e.Height / 2) * e.Width + e.Width / 2) * 4;
                    Center = (p[at + 2], p[at + 1], p[at]);
                    long sum = 0; int n = 0;
                    for (int y = 5; y < e.Height; y += e.Height / 12 + 1)
                        for (int x = 5; x < e.Width; x += e.Width / 12 + 1) { long q = ((long)y * e.Width + x) * 4; sum += p[q] + p[q + 1] + p[q + 2]; n += 3; }
                    LastBright = n > 0 && sum / n > 180;
                    if (LastBright) Bright++;
                    if (First < 0) First = Since.Elapsed.TotalMilliseconds;
                    Count++;
                }
                catch { }
            };
        }
    }

    static bool Near((int R, int G, int B) a, string hex)
    {
        int v = Convert.ToInt32(hex, 16);
        return Math.Abs(a.R - (v >> 16)) < 12 && Math.Abs(a.G - (v >> 8 & 255)) < 12 && Math.Abs(a.B - (v & 255)) < 12;
    }

    static readonly JsonObject Shots = new();

    /// <summary>Capture de la fenêtre de Plume (réduite), dans le rapport.</summary>
    static void Shot(MainWindow main, string name)
    {
        try
        {
            var root = (FrameworkElement)main.Content;
            const double scale = 0.6;
            var bmp = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new JpegBitmapEncoder { QualityLevel = 55 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var b64 = Convert.ToBase64String(ms.ToArray());
            Shots[name] = new JsonArray(b64.Chunk(2000).Select(x => (JsonNode?)JsonValue.Create(new string(x))).ToArray());
        }
        catch (Exception ex) { Shots[name] = "échec : " + ex.Message; }
    }

    static async Task<string> Js(BrowserTab tab, string js) =>
        tab.Browser == null ? "" : (await EvalAsync(tab.Browser, js, 5000)).Value?.ToString() ?? "";

    static Task<bool> Loaded(BrowserTab tab, string url, int ms = 20_000) =>
        WaitUntil(() => tab.Browser is { IsBrowserInitialized: true } && !tab.IsLoading && (tab.Browser.Address ?? "").StartsWith(url, StringComparison.OrdinalIgnoreCase), ms, 50);

    /// <summary>Clic dans un champ après un changement de site : la page doit se savoir active et montrer la barre clignotante.</summary>
    static async Task<JsonObject> FocusTestAsync(MainWindow main)
    {
        var o = new JsonObject();
        var hwnd = new WindowInteropHelper(main).Handle;
        main.Topmost = true; main.Activate(); SetForegroundWindow(hwnd);
        try
        {
            foreach (var before in new[] { true, false })
            {
                PageFocus.Off = before;
                var tab = await main.SelfTestNewTab(Page("/champ"), false);
                await Loaded(tab, Page("/champ"));
                tab.FocusPage();
                await Task.Delay(500);
                // Autre site (localhost → 127.0.0.1), donc autre processus de page
                var other = $"http://127.0.0.1:{_webPort}/champ";
                tab.Navigate(other);
                await Loaded(tab, other);
                await Task.Delay(700);
                var r = new JsonObject { ["fenetreActive"] = main.IsActive, ["clavierWpf"] = tab.Browser!.IsKeyboardFocused, ["pageActive"] = await Js(tab, "String(document.hasFocus())") };
                // Vraie souris de Windows, au milieu du champ
                var at = tab.Browser!.PointToScreen(new Point(200, 120));
                SetCursorPos((int)at.X, (int)at.Y);
                await Task.Delay(100);
                mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                await Task.Delay(500);
                r["pageActiveApresClic"] = await Js(tab, "String(document.hasFocus())");
                r["champ"] = await Js(tab, "document.activeElement.id+' '+document.activeElement.matches(':focus')");
                Key(0x41, true); Key(0x41, false);
                await Task.Delay(300);
                r["texte"] = await Js(tab, "document.getElementById('c').value");
                // Barre clignotante : l'image du champ change toute seule
                var images = new HashSet<string>();
                for (int i = 0; i < 14; i++)
                {
                    var bmp = new RenderTargetBitmap(400, 200, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(tab.Browser);
                    var px = new byte[400 * 200 * 4];
                    bmp.CopyPixels(px, 1600, 0);
                    images.Add(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(px)));
                    await Task.Delay(130);
                }
                r["images"] = images.Count;
                Shot(main, before ? "focus-avant" : "focus");
                o[before ? "avant" : "maintenant"] = r;
                if (!before && (r["pageActiveApresClic"]!.ToString() != "true" || images.Count < 2)) AddProblem("champ de texte sans barre clignotante : " + r.ToJsonString());
                main.ExtClose(tab);
            }
        }
        catch (Exception ex) { AddProblem("focus : " + ex.Message); }
        finally { PageFocus.Off = false; main.Topmost = false; }
        return o;
    }

    // ───────── Déroulé ─────────

    static async Task RunBrowserAsync()
    {
        Step("fenêtre");
        if (!await WaitUntil(() => Application.Current.MainWindow is MainWindow { IsLoaded: true }, 60_000)) { AddProblem("la fenêtre de Plume ne s'est pas ouverte"); return; }
        var main = (MainWindow)Application.Current.MainWindow;
        main.Closing += (_, e) => { if (_finished != 1) { e.Cancel = true; AddProblem("fermeture demandée pendant le test"); } };
        main.WindowState = WindowState.Normal;
        main.Width = 1280; main.Height = 820;
        await WaitUntil(() => main.ExtActiveTab() is { Browser: not null, IsLoading: false } t && t.RawUrl != "", 20_000, 50);
        using (var self = Process.GetCurrentProcess()) Set("demarrageMs", Math.Round((DateTime.Now - self.StartTime).TotalMilliseconds));
        StartWeb();
        await Task.Delay(1500);
        Shot(main, "accueil");

        var colors = new[] { "c81e1e", "1e8c3c", "1e46c8", "b48c14" };
        Step("onglets");
        var tabs = new List<(BrowserTab Tab, Paints Paints, string Color)>();
        var opening = new JsonArray();
        foreach (var color in colors)
        {
            var sw = Stopwatch.StartNew();
            var tab = await main.SelfTestNewTab(Page("/anim?c=" + color), false);
            var paints = new Paints(tab.Browser!);
            bool shown = await WaitUntil(() => Near(paints.Center, color), 15_000, 15);
            opening.Add((JsonNode?)JsonValue.Create(shown ? Math.Round(sw.Elapsed.TotalMilliseconds) : -1));
            if (!shown) AddProblem($"onglet {color} : page jamais affichée");
            tabs.Add((tab, paints, color));
        }
        Set("ouvertureOngletMs", opening);

        Step("focus du clavier");
        Set("focus", await FocusTestAsync(main));
        Step("menus déroulants");
        Set("menus", await MenusTestAsync(main));
        Step("pavé tactile");
        Set("paveTactile", await TouchpadTestAsync(main));

        Set("changementOnglet", await SwitchTestAsync(main, tabs, 16));
        Step("onglets cachés 40 s (nettoyage mémoire)");
        await Task.Delay(40_000);
        Set("changementApresNettoyage", await SwitchTestAsync(main, tabs, 4));
        main.WindowState = WindowState.Minimized; await Task.Delay(1500); main.WindowState = WindowState.Normal; await Task.Delay(800);
        Set("changementApresReduction", await SwitchTestAsync(main, tabs, 4));

        // ── Image d'un onglet caché depuis longtemps ──
        {
            Step("image des onglets cachés");
            var first = tabs[0];
            main.ExtSelect(first.Tab);
            await WaitUntil(() => first.Tab.SelfTestHasPicture, 5000, 20);
            main.ExtSelect(tabs[2].Tab);
            bool released = await WaitUntil(() => !first.Tab.SelfTestHasPicture, 40_000);
            if (!released) AddProblem("image de l'onglet caché jamais rendue");
            first.Paints.Reset();
            var clock = Stopwatch.StartNew();
            main.ExtSelect(first.Tab);
            bool again = await WaitUntil(() => first.Tab.SelfTestHasPicture && Near(first.Paints.Center, first.Color), 5000, 5);
            Set("retourSansImageMs", again ? Math.Round(clock.Elapsed.TotalMilliseconds) : -1);
            if (!again) AddProblem("onglet resté vide après la remise de son image");
        }

        // ── Déchargement et retour ──
        Step("déchargement");
        main.ExtSelect(tabs[0].Tab);
        await Task.Delay(300);
        tabs[1].Tab.Unload();
        if (tabs[1].Tab.IsReady) AddProblem("déchargement : l'onglet caché est toujours là");
        main.ExtSelect(tabs[1].Tab);
        await WaitUntil(() => tabs[1].Tab.Browser != null, 5000, 20);
        if (tabs[1].Tab.Browser is { } back)
        {
            tabs[1] = (tabs[1].Tab, new Paints(back), tabs[1].Color);
            if (!await WaitUntil(() => Near(tabs[1].Paints.Center, tabs[1].Color), 10_000, 30)) AddProblem("déchargement : la page ne revient pas");
        }

        // ── Plantage du processus d'une page ──
        Step("plantage");
        var victim = tabs[1];
        if (!GxEngine.SelfTestKill(victim.Tab.Browser!)) AddProblem("plantage : processus de la page introuvable");
        else
        {
            await Task.Delay(400);
            victim.Paints.Reset();
            bool alive = await WaitUntil(() => victim.Paints.Count > 5, 10_000, 50);
            Set("repriseApresPlantageMs", alive ? Math.Round(victim.Paints.First) : -1);
            if (!alive) AddProblem("plantage : l'onglet affiché reste figé");
        }
        var hidden = tabs[2];
        if (GxEngine.SelfTestKill(hidden.Tab.Browser!))
        {
            await Task.Delay(700);
            hidden.Paints.Reset();
            main.ExtSelect(hidden.Tab);
            if (!await WaitUntil(() => hidden.Paints.Count > 5 && Near(hidden.Paints.Center, hidden.Color), 10_000, 50)) AddProblem("plantage : l'onglet caché reste figé au retour");
        }
        foreach (var t in tabs) main.ExtClose(t.Tab);

        await DarkTestAsync(main);
        await InterfaceTestAsync(main);
        await RunPageAsync(main);
        await HeavyTestAsync(main);
        Step("données des extensions");
        foreach (var defect in await ExtensionHost.SelfTestStorageAsync()) AddProblem("données des extensions : " + defect);
        Set("captures", Shots.DeepClone());
        Step("fin");
    }

    /// <summary>Passe d'un onglet à l'autre : la bonne page doit s'afficher vite, bouger, et répondre au clic et au clavier.</summary>
    static async Task<JsonObject> SwitchTestAsync(MainWindow main, List<(BrowserTab Tab, Paints Paints, string Color)> tabs, int times)
    {
        Step("changement d'onglet");
        var first = new List<double>();
        var rates = new List<double>();
        int wrong = 0, still = 0, deafMouse = 0, deafKeys = 0;
        using var pulse = new Pulse(main.Dispatcher);
        for (int i = 0; i < times; i++)
        {
            var (tab, paints, color) = tabs[i % tabs.Count];
            if (tab.IsActive) continue;
            paints.Reset();
            paints.Center = default;
            main.ExtSelect(tab);
            bool shown = await WaitUntil(() => Near(paints.Center, color), 3000, 10);
            if (!shown) { wrong++; continue; }
            first.Add(paints.First);
            int before = paints.Count;
            await Task.Delay(600);
            var rate = (paints.Count - before) / 0.6;
            rates.Add(rate);
            if (rate < 3) still++;
            var host = tab.Browser!.GetBrowserHost();
            int clicks = int.TryParse(await Js(tab, "clicks"), out var c0) ? c0 : 0, keys = int.TryParse(await Js(tab, "keys"), out var k0) ? k0 : 0;
            host.SendMouseClickEvent(300, 300, MouseButtonType.Left, false, 1, CefEventFlags.None);
            host.SendMouseClickEvent(300, 300, MouseButtonType.Left, true, 1, CefEventFlags.None);
            host.SendKeyEvent(new KeyEvent { Type = KeyEventType.Char, WindowsKeyCode = 'a', FocusOnEditableField = false });
            await Task.Delay(150);
            if (!int.TryParse(await Js(tab, "clicks"), out var c1) || c1 <= clicks) deafMouse++;
            if (!int.TryParse(await Js(tab, "keys"), out var k1) || k1 <= keys) deafKeys++;
        }
        if (wrong > 0) AddProblem($"changement d'onglet : {wrong} fois sur {times}, la page n'est pas apparue en 3 s");
        if (still > 0) AddProblem($"changement d'onglet : {still} fois, la page est restée figée");
        if (deafMouse > 0) AddProblem($"changement d'onglet : {deafMouse} fois, le clic n'a rien fait");
        if (deafKeys > 0) AddProblem($"changement d'onglet : {deafKeys} fois, le clavier n'a rien fait");
        return new JsonObject
        {
            ["premiereImageMs"] = new JsonArray(first.Select(f => (JsonNode?)JsonValue.Create(Math.Round(f))).ToArray()),
            ["imagesParSeconde"] = new JsonArray(rates.Select(f => (JsonNode?)JsonValue.Create(Math.Round(f))).ToArray()),
            ["interface"] = pulse.Report(),
        };
    }

    const string ColorsJs = """
        (function(){function L(c){var m=(c.match(/[\d.]+/g)||[]).map(Number);return m.length>3&&m[3]<.5?-1:Math.round((.2126*m[0]+.7152*m[1]+.0722*m[2])/2.55);}
        function S(d,q){var e=d.querySelector(q);if(!e)return null;var s=d.defaultView.getComputedStyle(e);return [L(s.backgroundColor),L(s.color)];}
        var o={fond:S(document,'body'),texte:S(document,'#t'),croise:S(document,'#x'),ajoute:S(document,'#d'),appli:S(document,'#r'),chrome:String(window.chromeSeen)};
        try{var f=document.getElementById('f');if(f)o.cadre=S(f.contentDocument,'body');}catch(e){}return o;})()
        """;

    static async Task DarkTestAsync(MainWindow main)
    {
        Step("mode sombre");
        var report = new JsonObject();
        var tab = await main.SelfTestNewTab("about:blank", false);
        await WaitUntil(() => tab.Browser is { IsBrowserInitialized: true }, 5000, 20);
        await Task.Delay(800);
        var paints = new Paints(tab.Browser!);
        async Task<JsonObject?> Look(string path, int wait = 2500)
        {
            paints.Reset();
            tab.Navigate(Page(path));
            await Loaded(tab, Page(path));
            await Task.Delay(wait);
            var o = (await EvalAsync(tab.Browser!, ColorsJs, 5000)).Value as JsonObject;
            if (o != null) { o["imagesClaires"] = paints.Bright; o["images"] = paints.Count; report[path] = o.DeepClone(); }
            else AddProblem($"mode sombre {path} : page muette");
            return o;
        }
        static int V(JsonObject? o, string k, int i) => o?[k] is JsonArray a && a.Count > i && a[i] is JsonNode n ? (int)n.GetValue<double>() : -2;
        void Expect(bool ok, string what) { if (!ok) AddProblem("mode sombre : " + what); }

        var light = await Look("/light");
        Expect(V(light, "fond", 0) is >= 0 and < 25, "page claire pas assombrie");
        Expect(V(light, "texte", 1) > 60, "texte illisible sur la page assombrie");
        Expect(V(light, "croise", 0) is >= 0 and < 30, "bloc stylé par un autre serveur resté clair");
        Expect(V(light, "ajoute", 0) is >= 0 and < 30, "style ajouté après coup resté clair");
        Expect(V(light, "cadre", 0) is >= 0 and < 30, "cadre (iframe) resté clair");
        Expect(light?["imagesClaires"]?.GetValue<int>() == 0, "éclair blanc au chargement");
        Expect(light?["chrome"]?.ToString() == "undefined", "la page voit un faux chrome.runtime");
        // Le bouton éteint puis rallume sur place
        App.Settings.DarkSites = false;
        main.ApplyAllProfiles(); main.ApplyNightMode();
        await Task.Delay(1500);
        var off = (await EvalAsync(tab.Browser!, ColorsJs, 5000)).Value as JsonObject;
        report["éteint"] = off?.DeepClone();
        Expect(V(off, "fond", 0) > 95, "éteint, la page reste sombre");
        App.Settings.DarkSites = true;
        main.ApplyAllProfiles(); main.ApplyNightMode();
        await Task.Delay(1500);
        var on = (await EvalAsync(tab.Browser!, ColorsJs, 5000)).Value as JsonObject;
        report["rallumé"] = on?.DeepClone();
        Expect(V(on, "fond", 0) is >= 0 and < 25, "rallumé, la page reste claire");

        var dark = await Look("/dark");
        Expect((await Js(tab, "getComputedStyle(document.body).backgroundColor")) == "rgb(16, 24, 32)", "page déjà sombre recolorée");
        await Look("/spa", 3500);
        Expect((await Js(tab, "getComputedStyle(document.getElementById('r')).backgroundColor")) == "rgb(20, 32, 44)", "application déjà sombre recolorée");
        // Fond animé (transition) : la page doit rester sombre, y compris quand le site change une classe
        await Look("/trans", 4000);
        await Js(tab, "document.body.className='un',1");
        await Task.Delay(1800);
        var trans = (await EvalAsync(tab.Browser!, ColorsJs, 5000)).Value as JsonObject;
        report["/trans"] = trans?.DeepClone();
        Expect(V(trans, "fond", 0) is >= 0 and < 25, "page à transition redevenue claire");
        Expect(V(trans, "cadre", 0) > 90, "cadre minuscule laissé avec un fond sombre");
        var csp = await Look("/csp");
        // Assombri par le moteur au moment du dessin : seule l'image le montre
        report["csp"] = $"{paints.Center.R},{paints.Center.G},{paints.Center.B}";
        Expect(paints.Center.R < 70 && paints.Center.G < 70, "site à politique stricte (CSP) pas assombri");
        await Look("/light");
        Expect(paints.Center.R < 70, "page suivante restée claire");

        // Vrais sites
        var sites = new JsonObject();
        foreach (var (name, url) in new[] { ("wikipedia", "https://fr.wikipedia.org/wiki/Navigateur_web"), ("github", "https://github.com/soufeokr/Plume"), ("youtube", "https://www.youtube.com/"), ("lemonde", "https://www.lemonde.fr/") })
        {
            Step("mode sombre " + name);
            using var pulse = new Pulse(main.Dispatcher);
            paints.Reset();
            var sw = Stopwatch.StartNew();
            tab.Navigate(url);
            await Loaded(tab, url[..15], 25_000);
            var ms = sw.ElapsedMilliseconds;
            if (main.AddressBar.Text != tab.Url) AddProblem($"barre d'adresse : « {main.AddressBar.Text} » alors que la page est {tab.Url}");
            await Task.Delay(3500);
            if (paints.LastBright) AddProblem($"mode sombre : {name} est resté clair");
            sites[name] = new JsonObject { ["chargeMs"] = ms, ["images"] = paints.Count, ["imagesClaires"] = paints.Bright, ["interface"] = pulse.Report() };
            Shot(main, name);
        }
        report["sites"] = sites;

        // Onglet privé : assombri aussi
        var priv = await main.SelfTestNewTab(Page("/light"), true);
        await Loaded(priv, Page("/light"));
        await Task.Delay(2000);
        var p = (await EvalAsync(priv.Browser!, ColorsJs, 5000)).Value as JsonObject;
        Expect(V(p, "fond", 0) is >= 0 and < 25, "onglet privé pas assombri");
        main.ExtClose(priv);
        main.ExtClose(tab);
        Set("modeSombre", report);
    }

    static async Task InterfaceTestAsync(MainWindow main)
    {
        Step("pages de Plume");
        using var pulse = new Pulse(main.Dispatcher);
        main.SelfTestOpenSettings();
        await WaitUntil(() => main.SelfTestSettings != null, 5000, 50);
        await Task.Delay(500);
        Shot(main, "parametres");
        foreach (var id in main.SelfTestSettings?.PageIds ?? Array.Empty<string>())
        {
            Step("paramètres : " + id);
            main.SelfTestSettings!.ShowPage(id);
            await Task.Delay(60);
        }
        main.OpenExtensionsPage();
        await Task.Delay(700);
        Shot(main, "extensions");
        main.OpenUpdatePage();
        await Task.Delay(500);
        foreach (var key in new[] { "control", "cleaner", "downloads", "history", "bookmarks", "easysetup" })
        {
            Step("panneau : " + key);
            main.GxToggleFlyout(key);
            await Task.Delay(key == "control" ? 2600 : 600);
            if (key is "control" or "easysetup" or "history" or "downloads") Shot(main, key);
            main.GxToggleFlyout(key);
            await Task.Delay(100);
        }
        Set("pagesDePlume", pulse.Report());
        lock (Crashes) if (Crashes.Count > 0) AddProblem($"{Crashes.Count} erreur(s) d'affichage : {Trunc(Crashes[0], 500)}");
    }

    /// <summary>Avec uBlock Origin (près de 30 Mo de données) : l'interface ne doit pas se bloquer.</summary>
    static async Task HeavyTestAsync(MainWindow main)
    {
        Step("uBlock Origin");
        var report = new JsonObject();
        try
        {
            var install = ChromeExtensions.InstallFromStoreAsync("https://addons.opera.com/extensions/details/ublock/");
            if (await Task.WhenAny(install, Task.Delay(90_000)) != install) throw new TimeoutException("installation bloquée");
            await install;
        }
        catch (Exception ex) { AddProblem("uBlock Origin : " + ex.Message); return; }
        var ubo = ChromeExtensions.Installed.First(e => e.Name.StartsWith("uBlock", StringComparison.OrdinalIgnoreCase));
        using (var pulse = new Pulse(main.Dispatcher))
        {
            bool ready = await WaitUntil(() => AdBlocker.Delegated, 60_000, 200);
            if (!ready) AddProblem("uBlock Origin ne filtre pas : le bloqueur de Plume ne lui laisse jamais la place");
            await Task.Delay(25_000); // téléchargement et compilation des listes
            report["demarrage"] = pulse.Report();
        }
        Step("navigation avec uBlock Origin");
        var pages = new List<BrowserTab>();
        using (var pulse = new Pulse(main.Dispatcher))
        {
            var sw = Stopwatch.StartNew();
            foreach (var url in new[] { "https://www.lemonde.fr/", "https://fr.wikipedia.org/wiki/France", "https://www.jeuxvideo.com/" })
            {
                var t = await main.SelfTestNewTab(url, false);
                await Loaded(t, url[..14], 20_000);
                await Task.Delay(1500);
                pages.Add(t);
            }
            report["troisPagesMs"] = sw.ElapsedMilliseconds;
            for (int i = 0; i < 9; i++) { main.ExtSelect(pages[i % 3]); await Task.Delay(350); }
            report["navigation"] = pulse.Report();
        }
        report["bloquees"] = new JsonArray(pages.Select(t => (JsonNode?)JsonValue.Create(t.BlockedCount)).ToArray());
        report["reseau"] = WebRequest.SelfTestStats();
        Shot(main, "jeuxvideo");
        main.SelfTestExtensionsPanel(true); await Task.Delay(400); main.SelfTestExtensionsPanel(false);
        report["memoire"] = await GxEngine.SelfTestAsync(main.ExtTabs().ToList());
        var data = Path.Combine(Settings.Folder, "extdata", ubo.Id + ".json");
        await WaitUntil(() => File.Exists(data) && new FileInfo(data).Length > 1_000_000, 20_000, 500);
        report["donneesMo"] = File.Exists(data) ? Math.Round(new FileInfo(data).Length / 1048576.0, 1) : 0;
        try { using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(data)); report["cles"] = doc.RootElement.GetProperty("local").EnumerateObject().Count(); }
        catch (Exception ex) { AddProblem("données de uBlock Origin illisibles : " + ex.Message); }
        // Onglet privé : filtré par Plume, invisible pour les extensions
        var before = main.ExtTabs().Count();
        var priv = await main.SelfTestNewTab(Page("/dark"), true);
        await Loaded(priv, Page("/dark"));
        if (main.ExtTabs().Count() != before) AddProblem("onglet privé visible par les extensions");
        Set("uBlockOrigin", report);
    }
}
