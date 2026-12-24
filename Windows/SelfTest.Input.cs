using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>Banc de test : menus déroulants à la vraie souris, et temps de réponse de Plume pendant qu'une page lourde bouge.</summary>
public static partial class SelfTest
{
    const string MenusPage = """
        <!doctype html><meta charset=utf-8><title>menus</title><style>body{margin:0;font:16px sans-serif;height:3000px}select{font-size:16px;width:200px}</style>
        <select id=haut style="position:fixed;left:40px;top:40px"></select>
        <div style="position:fixed;left:300px;top:30px;width:300px;height:200px;overflow:auto;background:#dee" onclick="event.stopPropagation()"><div style="height:60px"></div><select id=boite></select><div style="height:400px"></div></div>
        <select id=bas style="position:fixed;left:40px;bottom:20px"></select>
        <script>document.querySelectorAll('select').forEach(function(s){for(var i=0;i<8;i++)s.add(new Option('Choix '+i,i))});
        window.J=[];['mousedown','mouseup','change','blur','focus'].forEach(function(t){addEventListener(t,function(e){J.push(t+' '+(e.target.id||''))},true)})</script>
        """;

    static async Task ClickMouse(Point screen)
    {
        SetCursorPos((int)screen.X, (int)screen.Y);
        await Task.Delay(120);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        if (!_tap) await Task.Delay(50);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
        // Pavé tactile : les doigts qui se posent ou se lèvent envoient souvent un reste de défilement
        if (_jitter) { await Task.Delay(60); Notch(-2); await Task.Delay(20); Notch(1); }
    }

    /// <summary>Tapotement du pavé tactile : appui et relâchement au même instant, avec ou sans reste de défilement.</summary>
    static bool _tap, _jitter;

    static Image? PopupImage(ChromiumWebBrowser b) => b.Template?.FindName("PART_popupImage", b) as Image;

    /// <summary>Ouvre un menu déroulant à la souris, attend, choisit la 3e ligne ; ce qui s'affiche et ce que la page a reçu.</summary>
    static async Task<JsonObject> UseMenuAsync(MainWindow main, BrowserTab tab, string selector, string shot)
    {
        var o = new JsonObject();
        var b = tab.Browser!;
        var box = JsonNode.Parse(await Js(tab, $"(function(){{var e=document.querySelector({System.Text.Json.JsonSerializer.Serialize(selector)});if(!e)return'null';var r=e.getBoundingClientRect();return JSON.stringify([r.left+r.width/2,r.top+r.height/2,e.selectedIndex,e.options.length])}})()"));
        if (box is not JsonArray p) { o["erreur"] = "menu absent de la page"; return o; }
        double z = tab.ZoomFactor;
        o["avant"] = p[2]!.DeepClone();
        await ClickMouse(b.PointToScreen(new Point(p[0]!.GetValue<double>() * z, p[1]!.GetValue<double>() * z)));
        var image = PopupImage(b)!;
        bool Open() => image.Visibility == Visibility.Visible && image.Source != null;
        bool opened = await WaitUntil(Open, 3000, 20);
        await Task.Delay(700);
        o["ouvert"] = opened; o["encoreOuvert"] = Open();
        o["place"] = $"{Canvas.GetLeft(image):0},{Canvas.GetTop(image):0} {image.Width:0}x{image.Height:0} dans {b.ActualWidth:0}x{b.ActualHeight:0}";
        Shot(main, shot);
        if (Open())
        {
            // Ligne n° 3 : le menu montre toutes ses lignes s'il en a peu
            int rows = Math.Max(1, p[3]!.GetValue<int>());
            await ClickMouse(image.PointToScreen(new Point(image.Width / 2, image.Height * Math.Min(2.5, rows - 0.5) / rows)));
            await Task.Delay(500);
        }
        o["apres"] = await Js(tab, $"String(document.querySelector({System.Text.Json.JsonSerializer.Serialize(selector)})?.selectedIndex)");
        o["referme"] = !Open();
        return o;
    }

    static async Task Front(MainWindow main)
    {
        main.Topmost = true; main.Activate(); SetForegroundWindow(new WindowInteropHelper(main).Handle);
        await Task.Delay(400);
    }

    static async Task<JsonObject> MenusTestAsync(MainWindow main)
    {
        var o = new JsonObject();
        main.Left = 0; main.Top = 0; main.Width = 1000; main.Height = 720;
        await Front(main);
        try
        {
            foreach (var (name, focusOff, oldPaint, zoom) in new[] { ("maintenant", false, false, 1.0), ("zoom125", false, false, 1.25) })
            {
                PageFocus.Off = focusOff;
                var tab = await main.SelfTestNewTab(Page("/menus"), false);
                await Loaded(tab, Page("/menus"));
                if (zoom != 1) { tab.ZoomTouched = true; tab.ZoomFactor = zoom; }
                await Task.Delay(700);
                var r = new JsonObject();
                foreach (var id in new[] { "haut", "boite", "bas" })
                {
                    var m = await UseMenuAsync(main, tab, "#" + id, $"menu-{name}-{id}");
                    r[id] = m;
                    if (!focusOff && (m["encoreOuvert"]?.GetValue<bool>() != true || m["apres"]?.ToString() != "2")) AddProblem($"menu déroulant {id} ({name}) : {m.ToJsonString()}");
                }
                r["evenements"] = await Js(tab, "J.join(', ')");
                o[name] = r;
                if (zoom != 1) tab.ZoomFactor = 1;
                main.ExtClose(tab);
            }
            PageFocus.Off = false;
            // Vie d'un onglet : fenêtre agrandie, réduite puis rouverte, onglet caché plus de 30 s
            var life = await main.SelfTestNewTab(Page("/menus"), false);
            await Loaded(life, Page("/menus"));
            foreach (var what in new[] { "agrandie", "rouverte", "cache" })
            {
                if (what == "agrandie") main.WindowState = WindowState.Maximized;
                else if (what == "rouverte") { main.WindowState = WindowState.Minimized; await Task.Delay(2000); main.WindowState = WindowState.Maximized; main.Activate(); }
                else { var other = await main.SelfTestNewTab(Page("/anim?c=c81e1e"), false); await Task.Delay(36_000); main.ExtClose(other); main.ExtSelect(life); }
                await Task.Delay(1200);
                await Js(life, "document.querySelectorAll('select').forEach(function(s){s.selectedIndex=0});1");
                var m = await UseMenuAsync(main, life, "#haut", "menu-" + what);
                o[what] = m;
                if (m["apres"]?.ToString() != "2") AddProblem($"menu déroulant ({what}) : {m.ToJsonString()}");
            }
            main.WindowState = WindowState.Normal;
            main.ExtClose(life);
            foreach (var (name, jitter) in new[] { ("tapotement", false), ("tapotementEtReste", true) })
            {
                _tap = true; _jitter = jitter;
                var t3 = await main.SelfTestNewTab(Page("/menus"), false);
                await Loaded(t3, Page("/menus"));
                await Task.Delay(700);
                var r = new JsonObject();
                foreach (var id in new[] { "haut", "boite", "bas" }) { var m = await UseMenuAsync(main, t3, "#" + id, $"menu-{name}-{id}"); r[id] = m; if (m["apres"]?.ToString() != "2") AddProblem($"menu déroulant {id} ({name}) : {m.ToJsonString()}"); }
                r["evenements"] = await Js(t3, "J.join(', ')");
                o[name] = r;
                main.ExtClose(t3);
            }
            o["showdownTapotement"] = await ShowdownMenuAsync(main);
            _tap = _jitter = false;
        }
        catch (Exception ex) { AddProblem("menus : " + ex.Message); }
        finally { _tap = _jitter = false; PageFocus.Off = false; main.Topmost = false; main.WindowState = WindowState.Normal; }
        return o;
    }

    /// <summary>Le vrai Showdown : bouton des options, puis les menus « thème » et « arrière-plan ».</summary>
    static async Task<JsonObject> ShowdownMenuAsync(MainWindow main)
    {
        var o = new JsonObject();
        main.Left = 0; main.Top = 0; main.Width = 1000; main.Height = 720;
        await Front(main);
        try
        {
            var tab = await main.SelfTestNewTab("https://play.pokemonshowdown.com/", false);
            if (!await WaitUntil(() => tab.Browser is { IsBrowserInitialized: true } && !tab.IsLoading && tab.RawUrl.Contains("pokemonshowdown"), 40_000)) { o["erreur"] = "Showdown pas chargé"; return o; }
            string at = "null";
            for (int i = 0; i < 40 && at is "null" or ""; i++)
            {
                await Task.Delay(500);
                at = await Js(tab, "(function(){var e=document.querySelector('button[name=openOptions]');if(!e)return'null';var r=e.getBoundingClientRect();return JSON.stringify([r.left+r.width/2,r.top+r.height/2])})()");
            }
            if (JsonNode.Parse(at) is not JsonArray p) { o["erreur"] = "bouton des options absent"; Shot(main, "showdown"); return o; }
            await Task.Delay(2500);
            await ClickMouse(tab.Browser!.PointToScreen(new Point(p[0]!.GetValue<double>(), p[1]!.GetValue<double>())));
            await Task.Delay(1500);
            await Js(tab, "window.J=[];['mousedown','mouseup','click','change','blur','focus','focusin','focusout'].forEach(function(t){addEventListener(t,function(e){J.push(Math.round(performance.now())+' '+t+' '+(e.target.name||e.target.className||e.target.nodeName||'fenêtre'))},true)});new MutationObserver(function(l){J.push(Math.round(performance.now())+' DOM '+l.length+' '+(l[0].target.className||l[0].target.nodeName))}).observe(document.body,{childList:true,subtree:true,attributes:true});1");
            o["menus"] = await Js(tab, "Array.from(document.querySelectorAll('.ps-popup select')).map(function(e){return e.name}).join(',')");
            foreach (var name in new[] { "theme", "onepanel" })
            {
                o[name] = await UseMenuAsync(main, tab, $".ps-popup select[name={name}]", "showdown-" + name);
                o[name + "Evenements"] = Trunc(await Js(tab, "J.splice(0).join(', ')"), 1500);
                await Task.Delay(500);
            }
            main.ExtClose(tab);
        }
        catch (Exception ex) { o["exception"] = ex.Message; }
        finally { main.Topmost = false; }
        return o;
    }

    const string GesturePage = """
        <!doctype html><meta charset=utf-8><title>gestes</title><style>body{margin:0;font:20px sans-serif}#r{width:400px;height:120px;overflow-x:auto;background:#cde}#r div{width:1200px;height:80px}#c{width:400px;height:200px;background:#fc8}#v{height:900px}</style>
        <div id=t style="position:absolute;left:500px;top:0;width:400px;height:200px;background:#cfc;touch-action:none">doigts</div><div id=r><div>défile de côté</div></div><div id=c>carte</div><div id=v><p id=n></p></div><script>
        n.textContent=location.search;window.F=[];['touchstart','touchmove','touchend'].forEach(function(k){t.addEventListener(k,function(e){e.preventDefault();F.push(k)},{passive:false})});t.addEventListener('pointerdown',function(e){F.push(e.pointerType)});window.W=[];c.addEventListener('wheel',function(e){e.preventDefault();W.push([e.ctrlKey,Math.round(e.deltaX),Math.round(e.deltaY)])},{passive:false})</script>
        """;

    static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }

    /// <summary>Listes, choix et textes de Plume, dans une autre fenêtre que la principale.</summary>
    static async Task ListsPadAsync(MainWindow main, Action<string, bool, string> check)
    {
        ComboBox Combo() { var c = new ComboBox { Width = 200, Height = 34 }; for (int i = 0; i < 30; i++) c.Items.Add("Choix " + i); c.SelectedIndex = 5; c.Style = (Style)main.FindResource("GxCombo"); return c; }
        var combo = Combo();
        var lines = new ListBox { Height = 100, Width = 200 }; for (int i = 0; i < 200; i++) lines.Items.Add("Ligne " + i);
        var text = new TextBox { Height = 100, Width = 200, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = string.Join("\n", Enumerable.Range(0, 200)) };
        var side = new ScrollViewer { Width = 200, Height = 60, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new Border { Width = 2000, Height = 50, Background = System.Windows.Media.Brushes.Gray } };
        var stack = new StackPanel(); foreach (var e in new UIElement[] { combo, lines, text, side, new Border { Height = 3000 } }) stack.Children.Add(e);
        var page = new ScrollViewer { Content = stack };
        GxShell.SmoothScroll(page);
        var plain = new ScrollViewer { Content = new StackPanel { Children = { Combo(), new Border { Height = 3000 } } } };
        var grid = new Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new()); Grid.SetColumn(plain, 1); grid.Children.Add(page); grid.Children.Add(plain);
        var w = new Window { Left = 100, Top = 60, Width = 560, Height = 480, Content = grid, Topmost = true };
        w.Show(); w.Activate(); await Task.Delay(500);
        async Task Over(FrameworkElement e) { var p = e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2)); SetCursorPos((int)p.X, (int)p.Y); await Task.Delay(350); }
        async Task Pad(int step, int count) { for (int i = 0; i < count; i++) { Notch(step); await Task.Delay(10); } await Task.Delay(600); }
        try
        {
            var other = ((StackPanel)plain.Content).Children.OfType<ComboBox>().First();
            other.Focus(); await Over(other); await Pad(-9, 20);
            check("choix fermé", other.SelectedIndex == 5 && plain.VerticalOffset is > 80 and < 110, $"choix {other.SelectedIndex}, page {plain.VerticalOffset:0}");
            combo.IsDropDownOpen = true; await Task.Delay(400);
            var row = (FrameworkElement)combo.ItemContainerGenerator.ContainerFromIndex(2);
            var list = (ScrollViewer?)null;
            for (DependencyObject? d = row; d != null && list == null; d = System.Windows.Media.VisualTreeHelper.GetParent(d)) list = d as ScrollViewer;
            await Over(row); await Pad(-9, 20);
            check("choix ouvert", page.VerticalOffset == 0 && list?.VerticalOffset > 80 && combo.IsDropDownOpen, $"page {page.VerticalOffset:0}, liste {list?.VerticalOffset:0}, ouvert {combo.IsDropDownOpen}, lignes {list?.CanContentScroll}, hauteur {list?.ScrollableHeight:0}, défile encore {GxShell.SelfTestGliding(list!)}, dernier élément {row.ActualHeight:0}");
            combo.IsDropDownOpen = false; await Task.Delay(300);
            await Over(side); for (int i = 0; i < 30; i++) { HorizontalWheel(9); await Task.Delay(6); } await Task.Delay(600);
            check("glisser de côté, autre fenêtre", side.HorizontalOffset is > 230 and < 250, $"{side.HorizontalOffset:0} sur 243");
            await Over(page); Key(0x11, true); await Pad(9, 10); await Pad(-9, 20); Key(0x11, false);
            check("pincer une page de Plume", page.VerticalOffset == 0, $"{page.VerticalOffset:0}");
            // Listes et textes hors d'une page de Plume : chacun défile seul
            stack.Children.Remove(lines); stack.Children.Remove(text);
            grid.Children.Clear(); var alone = new StackPanel { Children = { lines, text } }; grid.Children.Add(alone); await Task.Delay(400);
            await Over(lines); await Pad(-6, 20);
            var ls = Descendants(lines).OfType<ScrollViewer>().First();
            check("liste ligne par ligne", ls.VerticalOffset == 3, $"{ls.VerticalOffset:0} lignes pour un cran");
            await Over(text); await Pad(-6, 20);
            check("texte de plusieurs lignes", text.VerticalOffset is > 60 and < 68, $"{text.VerticalOffset:0} px pour un cran");
        }
        finally { Key(0x11, false); w.Close(); }
    }

    /// <summary>Pincer et balayer, avec les petits pas qu'envoie un pavé tactile.</summary>
    static async Task<JsonObject> TouchpadTestAsync(MainWindow main)
    {
        var o = new JsonObject();
        main.Left = 0; main.Top = 0; main.Width = 1000; main.Height = 720;
        await Front(main);
        void Check(string name, bool ok, string detail) { o[name] = (ok ? "OK " : "ÉCHEC ") + detail; if (!ok) AddProblem($"pavé tactile, {name} : {detail}"); }
        try
        {
            var tab = await main.SelfTestNewTab(Page("/gestes?1"), false);
            await Loaded(tab, Page("/gestes?1"));
            tab.Navigate(Page("/gestes?2")); await Loaded(tab, Page("/gestes?2"));
            tab.Navigate(Page("/gestes?3")); await Loaded(tab, Page("/gestes?3"));
            await Task.Delay(600);
            void Cursor(double x, double y) { var p = tab.Browser!.PointToScreen(new Point(x, y)); SetCursorPos((int)p.X, (int)p.Y); }
            async Task Side(int step, int count) { for (int i = 0; i < count; i++) { HorizontalWheel(step); await Task.Delay(10); } for (int d = step; Math.Abs(d) > 1; d = d * 2 / 3) { HorizontalWheel(d); await Task.Delay(10); } }
            string At() => tab.RawUrl.Split('?').Last();

            Touchpad.Trace = new();
            // Pincer
            Cursor(600, 400); await Task.Delay(200);
            var paints = new Paints(tab.Browser!);
            var sw = Stopwatch.StartNew();
            Key(0x11, true); for (int i = 0; i < 40; i++) { Notch(9); await Task.Delay(10); } Key(0x11, false);
            double ms = sw.Elapsed.TotalMilliseconds;
            await Task.Delay(300);
            var v = await Js(tab, "[visualViewport.scale.toFixed(2),visualViewport.offsetLeft.toFixed(0),visualViewport.offsetTop.toFixed(0)].join(' ')");
            Shot(main, "pincement");
            double scale = double.TryParse(v.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture, out var sc) ? sc : 0;
            // Point sous la souris immobile : décalage = position × (1 − 1/échelle)
            var off = v.Split(' ').Skip(1).Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Check("pincer", scale is > 1.9 and < 2.2 && Math.Abs(tab.ZoomFactor - 1) < 0.01, $"échelle et décalage {v}, zoom de page {tab.ZoomFactor:0.00}, {paints.Count} images en {ms:0} ms");
            Check("pincer, point fixe", off.Length == 2 && Math.Abs(off[0] - 600 * (1 - 1 / scale)) < 25 && Math.Abs(off[1] - 400 * (1 - 1 / scale)) < 25, $"attendu {600 * (1 - 1 / scale):0} {400 * (1 - 1 / scale):0}");
            Key(0x11, true); for (int i = 0; i < 60; i++) { Notch(-9); await Task.Delay(10); } Key(0x11, false);
            await Task.Delay(300);
            Check("pincer, retour", await Js(tab, "visualViewport.scale.toFixed(2)") == "1.00", await Js(tab, "visualViewport.scale.toFixed(2)"));
            Cursor(200, 220); await Task.Delay(150);
            Key(0x11, true); for (int i = 0; i < 15; i++) { Notch(9); await Task.Delay(12); } Key(0x11, false);
            await Task.Delay(400);
            var map = await Js(tab, "W.length+' '+(W[0]||[]).join('/')+' échelle '+visualViewport.scale.toFixed(2)");
            Check("carte qui garde le pincement", map.Contains("true") && map.EndsWith("1.00"), map);
            Key(0x11, true); Notch(120); await Task.Delay(300); Key(0x11, false);
            Cursor(600, 400); await Task.Delay(100);
            Key(0x11, true); await Task.Delay(50); Notch(120); await Task.Delay(300); Key(0x11, false); await Task.Delay(400);
            Check("molette de souris", Math.Abs(tab.ZoomFactor - 1.1) < 0.02, $"zoom de page {tab.ZoomFactor:0.00}");
            tab.ZoomFactor = 1; await Task.Delay(400);

            // Balayer
            await Side(-6, 12); await Task.Delay(700);
            Check("petit balayage", At() == "3", At());
            var half = Task.Run(async () => { for (int i = 0; i < 40; i++) { HorizontalWheel(-9); await Task.Delay(12); } });
            await Task.Delay(300); Shot(main, "balayage"); await half; await Task.Delay(1200);
            Check("précédent", At() == "2", At());
            await Side(-12, 30); await Task.Delay(1200);
            Check("précédent encore", At() == "1", At());
            await Side(-12, 30); await Task.Delay(900);
            Check("rien avant", At() == "1", At());
            await Side(12, 30); await Task.Delay(1200);
            Check("suivant", At() == "2", At());
            for (int i = 0; i < 5; i++) { HorizontalWheel(-120); await Task.Delay(40); }
            await Task.Delay(900);
            Check("molette inclinable", At() == "2", At());
            Cursor(200, 50); await Task.Delay(150);
            await Side(12, 30); await Task.Delay(900);
            var left = await Js(tab, "String(r.scrollLeft)");
            Check("zone qui défile", At() == "2" && left != "0", At() + " défilée de " + left);
            Cursor(200, 220); await Task.Delay(300);
            await Side(-12, 30); await Task.Delay(900);
            Check("carte qui garde le balayage", At() == "2", At());
            Cursor(600, 400); await Task.Delay(300);
            for (int i = 0; i < 30; i++) { Notch(-9); HorizontalWheel(-3); await Task.Delay(10); }
            await Task.Delay(900);
            Check("défilement de biais", At() == "2", At());

            // La page suit les doigts : presque tout le chemin est fait dès le dernier pas, sans animation qui traîne
            await Js(tab, "scrollTo(0,0);v.style.height='6000px';1"); await Task.Delay(400);
            await Js(tab, "window.P=[];addEventListener('scroll',function(){P.push([performance.now(),scrollY])});window.E=[];addEventListener('wheel',function(e){E.push([performance.now(),e.deltaY])},{passive:true});1");
            foreach (bool old in new[] { true, false })
            {
            Wheel.SelfTestAnimated = old;
            await Js(tab, "scrollTo(0,0);1"); await Task.Delay(400); await Js(tab, "P=[];E=[];1");
            for (int i = 0; i < 40; i++) { Notch(-9); await Task.Delay(10); }
            await Task.Delay(700);
            // Retard moyen : écart entre ce que les doigts ont demandé et ce que la page a fait, à chaque image
            var lag = await Js(tab, "(function(){var s=0,n=0;P.forEach(function(p){if(p[0]>E[E.length-1][0])return;var w=0;E.forEach(function(e){if(e[0]<=p[0])w+=e[1]});s+=w-p[1];n++});return Math.round(scrollY)+' '+Math.round(s/Math.max(1,n))+' '+Math.round(P[P.length-1][0]-E[E.length-1][0])})()");
            var lags = lag.Split(' ').Select(int.Parse).ToArray();
            if (old) o["page collée aux doigts, avant"] = $"{lags[0]} px, retard moyen {lags[1]} px, fin {lags[2]} ms après le dernier pas";
            else Check("page collée aux doigts", Math.Abs(lags[0] - 300) <= 2 && lags[1] < 25 && lags[2] < 60, $"{lags[0]} px, retard moyen {lags[1]} px, fin {lags[2]} ms après le dernier pas");
            }

            // Raccourci pendant l'élan : pas de zoom
            for (int i = 0; i < 15; i++) { Notch(-9); await Task.Delay(10); }
            Key(0x11, true); for (int i = 0; i < 15; i++) { Notch(-9); await Task.Delay(10); } Key(0x11, false);
            await Task.Delay(500);
            var coast = await Js(tab, "Math.round(scrollY)+' '+visualViewport.scale.toFixed(2)");
            Check("Ctrl pendant l'élan", coast == "525 1.00" || coast == "524 1.00" || coast == "526 1.00", coast + $", zoom de page {tab.ZoomFactor:0.00}");
            // Changement d'onglet pendant l'élan : l'autre page ne bouge pas
            var other = await main.SelfTestNewTab(Page("/gestes?4"), false); await Loaded(other, Page("/gestes?4"));
            await Js(other, "v.style.height='6000px';1"); main.ExtSelect(tab); await Task.Delay(700);
            // D'un autre fil : l'élan envoyé par Windows ne s'arrête pas pendant que Plume change d'onglet
            var glide = Task.Run(() => { for (int i = 0; i < 60; i++) { Notch(-9); System.Threading.Thread.Sleep(8); } });
            await Task.Delay(200); main.ExtSelect(other); await glide;
            await Task.Delay(500);
            Check("élan et changement d'onglet", await Js(other, "String(scrollY)") == "0", "l'autre page a défilé de " + await Js(other, "String(scrollY)") + " ; " + string.Join(", ", Touchpad.Trace!.Where(x => x.StartsWith("élan")).Take(8)));
            // Nouveau geste aussitôt après : pris en compte
            for (int i = 0; i < 5; i++) { Notch(-4); await Task.Delay(8); }
            main.ExtSelect(tab); main.ExtSelect(other);
            for (int i = 0; i < 20; i++) { Notch(-15); await Task.Delay(8); }
            await Task.Delay(500);
            Check("nouveau geste après le changement", await Js(other, "scrollY>150?'oui':'non'") == "oui", await Js(other, "String(scrollY)"));
            main.ExtClose(other); main.ExtSelect(tab); await Task.Delay(700);

            // Pincer sur une zone qui bloque les doigts, puis Ctrl+0
            await Js(tab, "scrollTo(0,0);1"); await Task.Delay(300);
            Cursor(700, 100); await Task.Delay(200);
            Key(0x11, true); for (int i = 0; i < 40; i++) { Notch(9); await Task.Delay(10); } Key(0x11, false);
            await Task.Delay(500);
            var blocked = await Js(tab, "visualViewport.scale.toFixed(2)+' reçu : '+F.join(',')+' style '+t.style.touchAction");
            Check("pincer sur un carrousel tactile", blocked is ['2' or '1', ..] && !blocked.StartsWith("1.0") && blocked.Contains("reçu :  "), blocked);
            main.ResetZoom(); await Task.Delay(500);
            Check("Ctrl+0 après un pincement", await Js(tab, "visualViewport.scale.toFixed(2)") == "1.00", await Js(tab, "visualViewport.scale.toFixed(2)"));
            await Task.Delay(400);
            Check("zone tactile remise en état", await Js(tab, "t.style.touchAction") == "none", await Js(tab, "t.style.touchAction"));

            // Croix d'un onglet : la souris tremble de 6 px pendant l'appui
            var shaky = await main.SelfTestNewTab(Page("/gestes?5"), false); await Loaded(shaky, Page("/gestes?5")); await Task.Delay(500);
            SetCursorPos((int)shaky.Header.PointToScreen(new Point(20, 15)).X, (int)shaky.Header.PointToScreen(new Point(20, 15)).Y); await Task.Delay(400);
            var cross = Descendants(shaky.Header).OfType<System.Windows.Controls.Primitives.ButtonBase>().LastOrDefault(x => x.IsVisible && x.ActualWidth > 0);
            if (cross == null) Check("croix d'un onglet", false, $"bouton introuvable, onglet de {shaky.Header.ActualWidth:0} px");
            else
            {
                var c = cross.PointToScreen(new Point(cross.ActualWidth / 2 - 3, cross.ActualHeight / 2));
                SetCursorPos((int)c.X, (int)c.Y); await Task.Delay(200);
                mouse_event(2, 0, 0, 0, IntPtr.Zero); await Task.Delay(40);
                SetCursorPos((int)c.X + 6, (int)c.Y); await Task.Delay(40);
                mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(700);
                bool closed = PresentationSource.FromVisual(shaky.Header) == null;
                Check("croix d'un onglet", closed, closed ? "fermé" : "toujours là");
                if (!closed) main.ExtClose(shaky);
            }
            main.ExtClose(tab);
            await ListsPadAsync(main, Check);
        }
        catch (Exception ex) { AddProblem("pavé tactile : " + ex.Message); }
        finally { Wheel.SelfTestAnimated = false; o["trace"] = string.Join("\n", (Touchpad.Trace ?? new()).TakeLast(60)); Touchpad.Trace = null; Key(0x11, false); main.Topmost = false; main.Width = 1280; main.Height = 820; }
        return o;
    }
}
