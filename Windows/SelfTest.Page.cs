using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using CefSharp;
using Microsoft.Web.WebView2.Core;

namespace Plume;

/// <summary>
/// Banc de test (clé « defilement », compris aussi dans « navigateur ») : défilement des pages avec de vrais évènements de souris
/// de Windows, vidéos (H.264/AAC et VP9, page et cadre d'un autre site). Les mêmes pages passent ensuite dans Chrome et Edge :
/// ce sont eux la référence.
/// </summary>
public static partial class SelfTest
{
    const string PageKey = "defilement";

    // ───────── Pages ─────────

    static readonly Dictionary<string, JsonObject> Reports = new();
    static readonly List<string> Referers = new();

    const string ScrollPage = """
        <!doctype html><meta charset=utf-8><title>defilement</title>
        <style>html,body{margin:0;background:#101820;color:#ccd}#g{width:3000px;height:20000px;background:repeating-linear-gradient(#101820 0 50px,#24405c 50px 100px)}
        #n{position:fixed;left:40px;top:40px;width:220px;height:220px;overflow:auto;background:#333}#n div{height:4000px;background:repeating-linear-gradient(#333 0 20px,#555 20px 40px)}</style>
        <div id=g></div><div id=n><div></div></div>
        <script>
        var S=[],W=[],F=0,last='',sent='',n=document.getElementById('n'),k=new URLSearchParams(location.search).get('k');
        addEventListener('wheel',function(e){W.push([+e.timeStamp.toFixed(1),e.deltaX,e.deltaY,e.deltaMode,e.wheelDeltaX,e.wheelDeltaY,e.ctrlKey?1:0,e.shiftKey?1:0])},{passive:true});
        (function f(){F++;var a=[scrollX,scrollY,n.scrollTop,devicePixelRatio],s=a.join();if(s!=last){last=s;S.push([+performance.now().toFixed(1)].concat(a))}requestAnimationFrame(f)})();
        setInterval(function(){var g=[screenX,screenY,outerWidth,outerHeight,innerWidth,innerHeight,document.documentElement.clientWidth];
          var b=JSON.stringify({S:S,W:W,g:g});if(b!=sent){sent=b;fetch('/rapport?k='+k,{method:'POST',body:b})}},100);
        </script>
        """;

    const string VideoPage = """
        <!doctype html><meta charset=utf-8><title>video</title><body style="background:#101820;color:#ccd">
        <script>
        var q=new URLSearchParams(location.search),k=q.get('k'),cadre=q.has('cadre');
        function joue(v){return new Promise(function(r){var t=setTimeout(function(){r('arrêtée à '+v.currentTime+' s, état '+v.readyState)},7000);
          v.muted=true;v.onerror=function(){clearTimeout(t);r('erreur '+(v.error?v.error.code+' '+v.error.message:'?'))};
          v.ontimeupdate=function(){if(v.currentTime>.4){clearTimeout(t);r('ok')}};
          v.play().catch(function(e){if(!v.error)r('refus '+e.name+' '+e.message)})})}
        function neuve(){var v=document.createElement('video');v.width=160;document.body.appendChild(v);return v}
        async function flux(type,url){if(!window.MediaSource)return 'pas de MediaSource';if(!MediaSource.isTypeSupported(type))return 'format refusé';
          var v=neuve(),m=new MediaSource();v.src=URL.createObjectURL(m);await new Promise(function(r){m.onsourceopen=r});
          try{var b=m.addSourceBuffer(type);b.appendBuffer(await(await fetch(url)).arrayBuffer());b.onupdateend=function(){if(m.readyState=='open')m.endOfStream()}}catch(e){return 'exception '+e.message}
          return joue(v)}
        var H='video/mp4; codecs="avc1.42E01E, mp4a.40.2"',V='video/webm; codecs="vp9"';
        (async function(){
          var o={},t=document.createElement('video');
          o.formats={h264:MediaSource.isTypeSupported('video/mp4; codecs="avc1.42E01E"'),aac:MediaSource.isTypeSupported('audio/mp4; codecs="mp4a.40.2"'),mp3:t.canPlayType('audio/mpeg'),mp4:t.canPlayType(H),
            hls:t.canPlayType('application/vnd.apple.mpegurl'),vp9:MediaSource.isTypeSupported(V),av1:MediaSource.isTypeSupported('video/mp4; codecs="av01.0.05M.08"')};
          var a=neuve();a.src='/clip.webm';o.vp9=await joue(a);o.vp9Flux=await flux(V,'/clip.webm');
          var b=neuve();b.src='/clip.mp4';o.h264=await joue(b);o.h264Flux=await flux(H,'/clip.mp4');
          o.referer=document.referrer;
          if(cadre){parent.postMessage(o,'*');return}
          var f=document.createElement('iframe');f.allow='autoplay; fullscreen';f.src='http://127.0.0.1:'+location.port+'/video?cadre';
          o.cadre=await new Promise(function(r){addEventListener('message',function(e){r(e.data)});setTimeout(function(){r('cadre muet')},32000);document.body.appendChild(f)});
          fetch('/rapport?k='+k,{method:'POST',body:JSON.stringify(o)});
        })();
        </script>
        """;

    /// <summary>Lecteur dans un cadre d'un autre site : un clic demande le plein écran.</summary>
    const string FullPage = """
        <!doctype html><meta charset=utf-8><title>plein écran</title><body style="margin:0;background:#101820"><script>
        var q=new URLSearchParams(location.search);
        function dit(o){fetch('/rapport?k=plein',{method:'POST',body:JSON.stringify(o)})}
        if(q.has('cadre')){document.body.innerHTML='<div id=v style="height:100vh;background:#24405c"></div>';
          onclick=function(){v.requestFullscreen().then(function(){setTimeout(function(){dit({etat:!!document.fullscreenElement,largeur:innerWidth,ecran:screen.width})},600)},function(e){dit({etat:false,erreur:e.message})})}}
        else document.body.innerHTML='<iframe allowfullscreen style="border:0;width:600px;height:400px" src="http://127.0.0.1:'+location.port+'/plein?cadre"></iframe>';
        </script>
        """;

    /// <summary>Pages et fichiers de ce banc ; faux si l'adresse n'est pas à lui.</summary>
    static bool ServePage(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        byte[] bytes;
        string type = "text/html; charset=utf-8";
        switch (path)
        {
            case "/defilement": bytes = Encoding.UTF8.GetBytes(ScrollPage); break;
            case "/menus": bytes = Encoding.UTF8.GetBytes(MenusPage); break;
            case "/gestes": bytes = Encoding.UTF8.GetBytes(GesturePage); break;
            case "/plein": bytes = Encoding.UTF8.GetBytes(FullPage); break;
            case "/video":
                if (c.Request.Url!.Query.Contains("cadre")) lock (Referers) Referers.Add(c.Request.Headers["Referer"] ?? "aucun");
                bytes = Encoding.UTF8.GetBytes(VideoPage); break;
            case "/clip.mp4": bytes = Convert.FromBase64String(ClipMp4); type = "video/mp4"; break;
            case "/clip.webm": bytes = Convert.FromBase64String(ClipWebm); type = "video/webm"; break;
            case "/rapport":
                using (var r = new StreamReader(c.Request.InputStream, Encoding.UTF8))
                    if (JsonNode.Parse(r.ReadToEnd()) is JsonObject o) lock (Reports) Reports[c.Request.QueryString["k"] ?? ""] = o;
                bytes = Array.Empty<byte>(); break;
            default: return false;
        }
        c.Response.ContentType = type;
        c.Response.ContentLength64 = bytes.Length;
        c.Response.OutputStream.Write(bytes);
        c.Response.Close();
        return true;
    }

    static JsonObject? Report(string key) { lock (Reports) return Reports.GetValueOrDefault(key); }

    // ───────── Souris de Windows ─────────

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool SetSystemParameter(uint action, uint param, IntPtr value, uint ini);

    static void Notch(int delta) => mouse_event(0x0800, 0, 0, delta, IntPtr.Zero);
    static void HorizontalWheel(int delta) => mouse_event(0x1000, 0, 0, delta, IntPtr.Zero);
    static void Key(byte vk, bool down) => keybd_event(vk, 0, down ? 0u : 2u, IntPtr.Zero);
    /// <summary>Réglage « nombre de lignes par cran » de Windows (uint.MaxValue : un écran à la fois), pour cette session seulement.</summary>
    static void WheelLines(uint lines) => SetSystemParameter(0x0069, lines, IntPtr.Zero, 2);

    /// <summary>Déplacements de la page depuis l'état <paramref name="from"/> : distance, positions différentes, durée, retard au départ.</summary>
    static JsonObject Moves(JsonObject r, int from, int wheels, int axis)
    {
        var s = (JsonArray)r["S"]!;
        double At(int i, int k) => ((JsonArray)s[i]!)[k]!.GetValue<double>();
        var o = new JsonObject();
        if (from < 1 || s.Count < from) { o["rien"] = true; return o; }
        double start = At(from - 1, axis);
        var steps = new List<(double T, double V)>();
        double before = start;
        for (int i = from; i < s.Count; i++) { var v = At(i, axis); if (v != before) { steps.Add((At(i, 0), v)); before = v; } }
        o["px"] = Math.Round(before - start, 2);
        o["positions"] = steps.Count;
        o["ms"] = steps.Count > 0 ? Math.Round(steps[^1].T - steps[0].T) : 0;
        var w = (JsonArray)r["W"]!;
        if (w.Count > wheels)
        {
            var first = (JsonArray)w[wheels]!;
            o["evenements"] = w.Count - wheels;
            o["premier"] = first.DeepClone();
            if (steps.Count > 0) o["departMs"] = Math.Round(steps[0].T - first[0]!.GetValue<double>());
        }
        return o;
    }

    /// <summary>Les gestes, dans l'ordre. <paramref name="origin"/> : coin haut gauche de la page à l'écran, en pixels.</summary>
    static async Task<JsonObject> Gestures(string key, Func<Point> origin, Paints? paints, Action? middle = null)
    {
        var o = new JsonObject();
        var geo = (JsonArray)Report(key)!["g"]!;
        double G(int i) => geo[i]!.GetValue<double>();
        void Cursor(double x, double y) { var p = origin(); SetCursorPos((int)(p.X + x), (int)(p.Y + y)); }
        async Task Do(string name, int axis, Func<Task> act, int wait = 900)
        {
            await Task.Delay(250);
            var before = Report(key)!;
            int s = ((JsonArray)before["S"]!).Count, w = ((JsonArray)before["W"]!).Count, images = paints?.Count ?? 0;
            await act();
            await Task.Delay(wait);
            var m = Moves(Report(key)!, s, w, axis);
            if (paints != null) m["images"] = paints.Count - images;
            o[name] = m;
        }
        Cursor(500, 400); await Task.Delay(150);
        mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(300);
        await Do("cran", 2, () => { Notch(-120); return Task.CompletedTask; });
        await Do("cranHaut", 2, () => { Notch(120); return Task.CompletedTask; });
        await Do("barre", 2, async () =>
        {
            double x = G(4) - 7;
            Cursor(x, 26); await Task.Delay(100);
            mouse_event(2, 0, 0, 0, IntPtr.Zero); await Task.Delay(60);
            for (int i = 1; i <= 20; i++) { Cursor(x, 26 + i * 5); await Task.Delay(16); }
            mouse_event(4, 0, 0, 0, IntPtr.Zero);
            Cursor(500, 400);
        });
        await Do("cinqCrans", 2, async () => { for (int i = 0; i < 5; i++) { Notch(-120); await Task.Delay(45); } });
        await Do("paveTactile", 2, async () => { for (int i = 0; i < 40; i++) { Notch(-3); await Task.Delay(8); } });
        await Do("maj", 1, async () => { Key(0x10, true); await Task.Delay(40); Notch(-120); await Task.Delay(80); Key(0x10, false); });
        await Do("horizontale", 1, () => { HorizontalWheel(120); return Task.CompletedTask; });
        Cursor(120, 120); await Task.Delay(100);
        await Do("zoneInterne", 3, () => { Notch(-120); return Task.CompletedTask; });
        Cursor(500, 400); await Task.Delay(700);
        try
        {
            WheelLines(uint.MaxValue); await Task.Delay(300);
            await Do("unEcran", 2, () => { Notch(-120); return Task.CompletedTask; });
        }
        finally { WheelLines(3); }
        await Task.Delay(300);
        await Do("ctrl", 4, async () => { Key(0x11, true); await Task.Delay(40); Notch(-120); await Task.Delay(120); Key(0x11, false); });
        await Do("ctrlRetour", 4, async () => { Key(0x11, true); await Task.Delay(40); Notch(120); await Task.Delay(120); Key(0x11, false); });
        // Six crans rapides : 100 % → 90, 80, 75, 67, 50, 33 %, puis retour
        async Task Six(int delta) { Key(0x11, true); await Task.Delay(40); for (int i = 0; i < 6; i++) { Notch(delta); await Task.Delay(70); } await Task.Delay(60); Key(0x11, false); }
        await Do("ctrlSix", 4, () => Six(-120), 1200);
        middle?.Invoke();
        await Do("ctrlSixRetour", 4, () => Six(120), 1200);
        o["page"] = geo.DeepClone();
        return o;
    }

    static async Task RunPageAsync(MainWindow main)
    {
        Step("vidéos");
        var tab = await main.SelfTestNewTab(Page("/video?k=plume"), false);
        if (!await WaitUntil(() => Report("plume") != null, 75_000, 100)) AddProblem("vidéos : page de test muette");
        var video = Report("plume")?.DeepClone() as JsonObject;
        Set("videos", video);
        lock (Referers) Set("videosReferer", string.Join(" | ", Referers));
        if (video != null)
            foreach (var (where, o) in new[] { ("page", video), ("cadre d'un autre site", video["cadre"] as JsonObject) })
            {
                if (o == null) { AddProblem("vidéos : " + where + " muet"); continue; }
                foreach (var k in new[] { "vp9", "vp9Flux" }) if (o[k]?.ToString() != "ok") AddProblem($"vidéos, {where} : {k} {o[k]}");
                // Codecs du moteur compilé par nous (Windows/Moteur) : absents du moteur officiel, ce n'est alors pas une régression
                if (o["formats"]?["h264"]?.GetValue<bool>() == true)
                    foreach (var k in new[] { "h264", "h264Flux" }) if (o[k]?.ToString() != "ok") AddProblem($"vidéos, {where} : {k} {o[k]}");
            }

        Step("défilement");
        tab.Navigate(Page("/defilement?k=p-defilement"));
        if (!await WaitUntil(() => Report("p-defilement") != null, 15_000, 50)) { AddProblem("défilement : page de test muette"); return; }
        // Écran du banc : 1024 × 768. La barre de défilement doit y tenir
        main.Left = 0; main.Top = 0; main.Width = 1000; main.Height = 720;
        var hwnd = new WindowInteropHelper(main).Handle;
        main.Topmost = true; main.Activate(); SetForegroundWindow(hwnd);
        await Task.Delay(1200);
        var paints = new Paints(tab.Browser!);
        JsonObject plume;
        double zoomed = 0;
        try { plume = await Gestures("p-defilement", () => tab.Browser!.PointToScreen(new Point(0, 0)), paints, () => zoomed = tab.ZoomFactor); }
        finally { main.Topmost = false; }
        plume["premierPlan"] = GetForegroundWindow() == hwnd;
        plume["zoom"] = tab.ZoomFactor;
        plume["zoomApresSixCrans"] = Math.Round(zoomed, 2);
        // Même geste à 120 images/s (écran rapide) : le banc n'a ni écran rapide ni carte graphique, simple mesure
        plume["frequence"] = Wheel.FrameRate;
        tab.Browser!.GetBrowserHost().WindowlessFrameRate = 120;
        await Task.Delay(300);
        var r = Report("p-defilement")!;
        int s0 = ((JsonArray)r["S"]!).Count, w0 = ((JsonArray)r["W"]!).Count, i0 = paints.Count;
        main.Topmost = true; Notch(-120); await Task.Delay(900); main.Topmost = false;
        var fast = Moves(Report("p-defilement")!, s0, w0, 2);
        fast["images"] = paints.Count - i0;
        plume["cran120"] = fast;
        plume["listes"] = await ListTestAsync();
        Set("defilement", plume);

        // Attendu : ce que fait Chrome sur la même page (mesures « reference-chrome »)
        double Px(string name, string field = "px") => plume[name]?[field] is JsonNode v ? double.Parse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture) : 0;
        void Expect(string name, double px, double margin = 1.01) { if (Math.Abs(Px(name) - px) > margin) AddProblem($"défilement, {name} : {Px(name)} au lieu de {px}"); }
        if (!plume["premierPlan"]!.GetValue<bool>()) AddProblem("défilement : Plume n'était pas au premier plan, mesures sans valeur");
        Expect("cran", 100); Expect("cranHaut", -100); Expect("cinqCrans", 500); Expect("paveTactile", 100);
        Expect("maj", 100); Expect("horizontale", 100); Expect("zoneInterne", 100);
        Expect("ctrl", -0.1, 0.02); Expect("ctrlRetour", 0.1, 0.02);
        Expect("ctrlSix", -0.67, 0.02); Expect("ctrlSixRetour", 0.67, 0.02);
        if (Math.Abs(zoomed - 0.33) > 0.02 || Math.Abs(tab.ZoomFactor - 1) > 0.01) AddProblem($"Ctrl + molette : Plume croit la page à {zoomed:0.00} puis {tab.ZoomFactor:0.00}");
        if (Px("barre") < 1000) AddProblem($"défilement : la barre tirée de 100 px n'a déplacé la page que de {Px("barre")} px");
        if (Px("cran", "positions") < 7 || Px("cran", "ms") is < 110 or > 300) AddProblem($"défilement : cran pas animé comme Chrome ({plume["cran"]})");
        await FullscreenTestAsync(main, tab);
        // Hébergeurs vidéo courants, en cadre sur un autre site : la liste de Plume ne doit pas les bloquer
        await AdBlocker.EnsureLoadedAsync();
        var blocked = new[] { "video.sibnet.ru", "vidmoly.net", "sendvid.com", "vk.com", "ok.ru", "www.dailymotion.com", "player.vimeo.com", "www.youtube.com" }
            .Where(h => AdBlocker.ShouldBlock($"https://{h}/embed/1", h, "example.com", CoreWebView2WebResourceContext.Document)
                || AdBlocker.ShouldBlock($"https://{h}/v/master.m3u8", h, h, CoreWebView2WebResourceContext.XmlHttpRequest)
                || AdBlocker.ShouldBlock($"https://{h}/v/1.mp4", h, h, CoreWebView2WebResourceContext.Media)).ToList();
        // Contrôle : la liste est bien chargée
        if (!AdBlocker.ShouldBlock("https://securepubads.g.doubleclick.net/tag/js/gpt.js", "securepubads.g.doubleclick.net", "example.com", CoreWebView2WebResourceContext.Script)) AddProblem("bloqueur : régie connue pas bloquée, contrôle des lecteurs sans valeur");
        Set("lecteursBloques", string.Join(", ", blocked));
        if (blocked.Count > 0) AddProblem("lecteurs vidéo bloqués par la liste de Plume : " + string.Join(", ", blocked));
        if (!tab.ZoomTouched) AddProblem("Ctrl + molette : le zoom du moteur n'est pas repris par Plume");
        main.ExtClose(tab);
    }

    static async Task FullscreenTestAsync(MainWindow main, BrowserTab tab)
    {
        tab.Navigate(Page("/plein"));
        await Loaded(tab, Page("/plein"));
        await Task.Delay(1200);
        main.Topmost = true;
        var at = tab.Browser!.PointToScreen(new Point(300, 200));
        SetCursorPos((int)at.X, (int)at.Y); await Task.Delay(150);
        mouse_event(2, 0, 0, 0, IntPtr.Zero); await Task.Delay(40); mouse_event(4, 0, 0, 0, IntPtr.Zero);
        await WaitUntil(() => Report("plein") != null, 5000, 50);
        var o = Report("plein")?.DeepClone() as JsonObject;
        Set("pleinEcran", o);
        if (o?["etat"]?.GetValue<bool>() != true || o["largeur"]?.ToString() != o["ecran"]?.ToString()) AddProblem($"plein écran d'un lecteur en cadre : {o?.ToJsonString() ?? "aucune réponse"}");
        await Js(tab, "document.exitFullscreen(),1");
        await Task.Delay(600);
        main.Topmost = false;
    }

    /// <summary>Liste de Plume sans réglage particulier : un cran la fait glisser jusqu'au bout, puis plus rien ne tourne.</summary>
    static async Task<JsonObject> ListTestAsync()
    {
        var content = new System.Windows.Controls.Border { Height = 5000 };
        var list = new System.Windows.Controls.ScrollViewer { Content = content };
        var window = new Window { Width = 300, Height = 300, Content = list, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        await Task.Delay(300);
        var seen = new HashSet<double>();
        list.ScrollChanged += (_, _) => seen.Add(list.VerticalOffset);
        content.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        await Task.Delay(1200);
        var o = new JsonObject { ["px"] = list.VerticalOffset, ["positions"] = seen.Count, ["tourneEncore"] = GxShell.SelfTestGliding(list) };
        window.Close();
        if (o["px"]!.GetValue<double>() != 64 || seen.Count < 6) AddProblem($"liste de Plume : défilement pas doux ({o})");
        if (GxShell.SelfTestGliding(list)) AddProblem("liste de Plume : l'animation ne s'arrête jamais");
        return o;
    }

    /// <summary>Les mêmes gestes et vidéos dans Chrome et Edge.</summary>
    static async Task ReferenceAsync(MainWindow main)
    {
        main.WindowState = WindowState.Minimized;
        foreach (var (name, exe) in new[]
        {
            ("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe"), ("edge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
        })
        {
            if (!File.Exists(exe)) { Set("reference-" + name, "absent"); continue; }
            Step("référence " + name);
            var o = new JsonObject();
            try
            {
                Process Launch(string url) => Process.Start(new ProcessStartInfo(exe, $"--user-data-dir=\"{Path.Combine(_dir, name)}\" --no-first-run --no-default-browser-check --window-position=0,0 --window-size=1000,720 --enable-smooth-scrolling --new-window {url}") { UseShellExecute = false })!;
                using var p = Launch(Page("/video?k=" + name));
                await WaitUntil(() => Report(name) != null, 60_000, 100);
                o["videos"] = Report(name)?.DeepClone();
                using var p2 = Launch(Page("/defilement?k=d-" + name));
                if (await WaitUntil(() => Report("d-" + name) != null, 20_000, 50))
                {
                    await Task.Delay(2500);
                    p.Refresh();
                    if (p.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(p.MainWindowHandle);
                    await Task.Delay(500);
                    Point Origin()
                    {
                        var g = (JsonArray)Report("d-" + name)!["g"]!;
                        double V(int i) => g[i]!.GetValue<double>();
                        double side = Math.Max(0, (V(2) - V(4)) / 2);
                        return new Point(V(0) + side, V(1) + V(3) - V(5) - side);
                    }
                    foreach (var x in (await Gestures("d-" + name, Origin, null)).ToList()) o[x.Key] = x.Value?.DeepClone();
                }
                else o["defilement"] = "page muette";
            }
            catch (Exception ex) { o["erreur"] = ex.Message; }
            foreach (var x in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))) using (x) try { x.Kill(true); } catch { }
            Set("reference-" + name, o);
        }
        main.WindowState = WindowState.Normal;
    }

    static async Task RunPageOnlyAsync()
    {
        Step("fenêtre");
        if (!await WaitUntil(() => Application.Current.MainWindow is MainWindow { IsLoaded: true }, 60_000)) { AddProblem("la fenêtre de Plume ne s'est pas ouverte"); return; }
        var main = (MainWindow)Application.Current.MainWindow;
        main.WindowState = WindowState.Normal;
        await WaitUntil(() => main.ExtActiveTab() is { Browser: not null, IsLoading: false } t && t.RawUrl != "", 20_000, 50);
        StartWeb();
        await Task.Delay(1500);
        await RunPageAsync(main);
        await ReferenceAsync(main);
        Step("fin");
    }

    // Deux secondes d'image rouge et de son : H.264 + AAC, puis VP9 (faits avec ffmpeg)
    const string ClipMp4 =
        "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";
    const string ClipWebm =
        "GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZwEAAAAAAAKxEU2bdLpNu4tTq4QVSalmU6yBoU27i1OrhBZUrmtTrIHYTbuMU6uEElTDZ1OsggEeTbuMU6uEHFO7a1OsggKb7AEAAAAAAABZAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVSalmsirXsYMPQkBNgI1MYXZmNjAuMTYuMTAwV0GNTGF2ZjYwLjE2LjEwMESJiECfQAAAAAAAFlSua8GuAQAAAAAAADjXgQFzxYgQX7y1GCTCKpyBACK1nIN1" +
        "bmSIgQCGhVZfVlA5g4EBI+ODhAvrwgDgibCBQLqBJJqBAhJUw2dAgHNzoGPAgGfImkWjh0VOQ09ERVJEh41MYXZmNjAuMTYuMTAwc3PaY8CLY8WIEF+8tRgkwipnyKVFo4dFTkNPREVSRIeYTGF2YzYwLjMxLjEwMiBsaWJ2cHgtdnA5Z8ihRaOIRFVSQVRJT05Eh5Mw" +
        "MDowMDowMi4wMDAwMDAwMDAAH0O2dUDx54EAo6+BAACAgkmDQgAD8AI2ADgkHBhCAAAwYAAAE7//+aZQACP////fN8/////6zWAAAKOTgQDIAIYAQJKcAElAAAMgAABUcKOTgQGQAIYAQJKcAErAAAMgAABUcKOTgQJYAIYAQJKcAEnAAAMgAABUcKOTgQMgAIYAQJKc" +
        "AEigAAMgAABUcKOTgQPoAIYAQJKcAEeAAAMgAABUcKOTgQSwAIYAQJKcAEbgAAMgAABUcKOTgQV4AIYAQJKcAEZAAAMgAABUcKOTgQZAAIYAQJKcAEXAAAMgAABUcKOTgQcIAIYAQJKcAEVAAAMgAABUcBxTu2uRu4+zgQC3iveBAfGCAaTwgQM=";
}
