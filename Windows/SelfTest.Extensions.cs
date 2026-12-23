using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.Wpf;

namespace Plume;

/// <summary>
/// Banc de test : ce que l'utilisateur voit et fait avec ses extensions. Le panneau du bouton puzzle, les vraies fenêtres
/// d'action à leur taille, la connexion de PreMiD à Discord (sans compte).
/// </summary>
public static partial class SelfTest
{
    /// <summary>Capture d'un élément affiché (fenêtre surgissante comprise), dans le rapport.</summary>
    static void ShotOf(FrameworkElement el, string name)
    {
        try
        {
            el.UpdateLayout();
            var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(el.ActualWidth)), Math.Max(1, (int)Math.Ceiling(el.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(el);
            var enc = new JpegBitmapEncoder { QualityLevel = 60 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            Shots[name] = new JsonArray(Convert.ToBase64String(ms.ToArray()).Chunk(2000).Select(x => (JsonNode?)JsonValue.Create(new string(x))).ToArray());
        }
        catch (Exception ex) { Shots[name] = "échec : " + ex.Message; }
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Descendants<T>(c)) yield return d;
        }
    }

    /// <summary>Panneau du bouton puzzle : textes dans une police de texte, noms visibles et alignés à gauche.</summary>
    static async Task<JsonObject> PanelTestAsync(MainWindow main)
    {
        main.SelfTestExtensionsPanel(true);
        await Task.Delay(700);
        var defects = new List<string>();
        if (main.SelfTestExtensionsPanelCard is not { } card) return new JsonObject { ["name"] = "panneau", ["ok"] = false, ["msg"] = "panneau pas ouvert" };
        ShotOf(card, "panneau");
        var texts = Descendants<TextBlock>(card).Where(t => t.Text.Length > 0).ToList();
        foreach (var t in texts)
        {
            if (t.FontFamily.Source.Contains("Icons") || t.FontFamily.Source.Contains("MDL2")) defects.Add($"« {t.Text} » en police d'icônes");
            if (t.ActualWidth < 5) defects.Add($"« {t.Text} » invisible");
        }
        foreach (var name in ChromeExtensions.Installed.Where(e => e.Enabled).Select(e => e.Name).Append("Gérer les extensions"))
        {
            var t = texts.FirstOrDefault(x => x.Text == name);
            if (t == null) { defects.Add($"« {name} » absent"); continue; }
            var x0 = t.TransformToAncestor(card).Transform(new Point(0, 0)).X;
            if (x0 > 70) defects.Add($"« {name} » pas à gauche ({x0:0} px)");
        }
        main.SelfTestExtensionsPanel(false);
        return new JsonObject { ["name"] = "panneau", ["ok"] = defects.Count == 0, ["msg"] = defects.Count == 0 ? $"{texts.Count} textes" : string.Join(" ; ", defects.Take(6)) };
    }

    /// <summary>Place réellement occupée par la page : bords des éléments visibles.</summary>
    const string BoundsJs = """
        (function () {
          var l = 1e9, t = 1e9, r = 0, b = 0, w = innerWidth, h = innerHeight;
          document.querySelectorAll('body *').forEach(function (e) {
            var s = getComputedStyle(e); if (s.visibility === 'hidden' || s.display === 'none' || s.opacity === '0') return;
            var leaf = !e.children.length || /^(IMG|SVG|CANVAS|IFRAME|INPUT|BUTTON)$/i.test(e.tagName) || (s.backgroundColor !== 'rgba(0, 0, 0, 0)' && s.backgroundColor !== 'transparent');
            if (!leaf) return;
            var q = e.getBoundingClientRect(); if (q.width < 1 || q.height < 1) return;
            l = Math.min(l, q.left); t = Math.min(t, q.top); r = Math.max(r, q.right); b = Math.max(b, q.bottom);
          });
          var d = document.documentElement;
          return { largeur: w, hauteur: h, gauche: Math.round(l), haut: Math.round(t), droite: Math.round(r), bas: Math.round(b), defileL: d.scrollWidth, defileH: d.scrollHeight, dpr: devicePixelRatio };
        })()
        """;

    /// <summary>La vraie fenêtre d'action, ouverte comme par un clic : sa taille doit être celle de son contenu.</summary>
    static async Task<JsonObject> PopupWindowTestAsync(MainWindow main, ChromeExtension ext, string shot)
    {
        ExtensionHost.SelfTestKeepPopup = true;
        ExtensionHost.SelfTestSizes.Clear();
        ExtensionHost.OpenAction(ext, main.ExtToolbarButton!);
        if (ExtensionHost.SelfTestPopup is not { } p) return new JsonObject { ["name"] = "fenetre", ["ok"] = ext.Popup == null, ["msg"] = "pas de fenêtre (clic transmis à l'extension)" };
        await Task.Delay(6000);
        var box = (await EvalAsync(p.View, BoundsJs, 5000)).Value as JsonObject;
        ShotOf(p.Card, shot);
        int N(string k) => box?[k]?.GetValue<double>() is double v ? (int)v : -1;
        double w = p.View.ActualWidth, h = p.View.ActualHeight;
        var defects = new List<string>();
        if (box == null) defects.Add("page muette");
        else
        {
            if (ExtensionHost.SelfTestSizes.Count == 0) defects.Add("taille jamais donnée par le moteur");
            if (Math.Abs(N("largeur") - w) > 1 || Math.Abs(N("hauteur") - h) > 1) defects.Add($"page en {N("largeur")}x{N("hauteur")} dans {w}x{h}");
            if (N("gauche") > 40) defects.Add($"{N("gauche")} px vides à gauche");
            if (w - N("droite") > 40) defects.Add($"{w - N("droite")} px vides à droite");
            if (h - N("bas") > 60) defects.Add($"{h - N("bas")} px vides en bas");
            if (N("defileL") > w + 1 && w < 800) defects.Add("contenu coupé en largeur");
            if (N("defileH") > h + 1 && h < 600) defects.Add("contenu coupé en hauteur");
        }
        if (p.Card.Opacity < 1) defects.Add("fenêtre restée cachée");
        // Contenu ajouté puis retiré : la fenêtre grandit et rétrécit
        double grown = 0, back = 0;
        // (Proton Pass recopie la taille de sa fenêtre dans son style : agrandie, elle le reste, dans Chrome aussi)
        if (box != null && w < 700 && h < 500 && ext.Id != "ghmbeldphafepmbegfdlkpapadhbakde")
        {
            await EvalAsync(p.View, "(function(){var e=document.createElement('div');e.id='plume-banc';e.style.cssText='width:'+(innerWidth+90)+'px;height:70px;flex:none';document.body.appendChild(e);})()", 3000);
            await Task.Delay(1200);
            grown = p.View.ActualWidth;
            double grownH = p.View.ActualHeight;
            await EvalAsync(p.View, "document.getElementById('plume-banc').remove()", 3000);
            await Task.Delay(1200);
            back = p.View.ActualWidth;
            if (grown <= w && grownH <= h) defects.Add("ne grandit pas");
            if (back > w + 1) defects.Add($"ne rétrécit pas ({back})");
        }
        var res = new JsonObject { ["name"] = "fenetre", ["ok"] = defects.Count == 0,
            ["msg"] = $"{w}x{h}, grandie {grown}, revenue {back} ; tailles : {string.Join(" ", ExtensionHost.SelfTestSizes.TakeLast(12))}" + (defects.Count > 0 ? " ; " + string.Join(" ; ", defects) : ""), ["data"] = box?.DeepClone() };
        ExtensionHost.SelfTestClosePopup();
        ExtensionHost.SelfTestKeepPopup = false;
        return res;
    }

    /// <summary>
    /// PreMiD et Discord, sans compte : Discord renvoie vers https://login.premid.app/?code=…, un site qui n'existe pas, et
    /// PreMiD y lit le code par tabs.onUpdated. D'abord un refus, puis un code faux (vraie réponse de Discord), puis une
    /// connexion réussie avec les réponses de Discord simulées dans l'arrière-plan.
    /// </summary>
    static async Task<JsonObject> PremidLoginTestAsync(MainWindow main, ChromeExtension ext)
    {
        var defects = new List<string>();
        var notes = new List<string>();
        var bg = ExtensionHost.SelfTestBackground(ext.Id);
        if (bg == null) return new JsonObject { ["name"] = "discord", ["ok"] = false, ["msg"] = "pas d'arrière-plan" };
        const string Api = "(window.__plumeSelfTestApi||chrome)";
        async Task<BrowserTab> Return(string query)
        {
            var tab = await main.ExtCreateTab(Example, true);
            await Loaded(tab, Example);
            // Comme le bouton « Autoriser » de Discord : la page elle-même part vers l'adresse de retour
            await Js(tab, "location.href='https://login.premid.app/?" + query + "';1");
            return tab;
        }
        async Task Arm() => await EvalAsync(bg, $"{Api}.storage.local.set({{discordOAuth2:{{accounts:{{}},codeVerifier:'plume-banc-plume-banc-plume-banc-plume-banc',state:'banc'}},'discordOAuth2$':{{v:2}}}})", 5000);

        // Témoin dans l'arrière-plan : évènements reçus pour l'adresse de retour, et réponses de Discord (corps compris)
        await EvalAsync(bg, """
            (function(){ if(self.__bancVu)return; var v=self.__bancVu=[], t0=Date.now(), c=window.__plumeSelfTestApi||chrome;
              c.tabs.onUpdated.addListener(function(id,i,t){ var u=t&&t.url||''; if(u.indexOf('login.premid.app')>=0||u.indexOf('oauth2.html')>=0||u.indexOf('discord.com')>=0) v.push((Date.now()-t0)+' onglet '+id+' '+i.status+' '+u.split('?')[0]); });
              var f=self.fetch; self.fetch=function(q,o){ var u=String(q&&q.url||q), p=f.apply(self,arguments); if(u.indexOf('discord.com')<0)return p;
                var n=(Date.now()-t0)+' '+(q&&q.method||o&&o.method||'GET')+' '+u.split('?')[0]; v.push(n+' …');
                return p.then(function(r){ r.clone().text().then(function(x){ v.push((Date.now()-t0)+' → '+r.status+' '+x.slice(0,200)); }); return r; }, function(e){ v.push((Date.now()-t0)+' → '+e); throw e; }); };
              })()
            """, 5000);
        async Task<string> Seen(string label) => label + " : " + (await EvalAsync(bg, "(function(){var x=self.__bancVu.splice(0).join(' | ');return x})()", 5000)).Value;
        async Task<string> Stored() => (await EvalAsync(bg, $"{Api}.storage.local.get('discordOAuth2').then(function(x){{var a=x.discordOAuth2||{{}};return Object.keys(a).join(',')+' '+(a.state||'')}})", 5000)).Value?.ToString() ?? "";

        var t1 = await Return("error=access_denied&error_description=Banc");
        bool refused = await WaitUntil(() => t1.RawUrl.Contains("/oauth2.html?error=access_denied"), 15_000);
        if (!refused) defects.Add("refus : PreMiD n'a pas repris la main (" + t1.RawUrl + ")");
        await Task.Delay(1500);
        if (t1.Browser != null && await ScreenshotAsync(t1.Browser) is { } png) notes.Add("page du refus " + AnalyzeImage(png).Info);
        notes.Add(await Seen("refus"));

        // Comme l'utilisateur : bouton « Réessayer » de la page de PreMiD, vraie page de Discord, puis retour avec un code
        await Js(t1, "document.querySelectorAll('button')[1].click();1");
        BrowserTab? t0 = null;
        if (await WaitUntil(() => (t0 = main.ExtTabs().FirstOrDefault(t => t.RawUrl.Contains("discord.com/"))) is { IsLoading: false }, 30_000))
        {
            await Task.Delay(3000);
            var stored = await Stored();
            notes.Add("page de Discord : " + Trunc(t0!.RawUrl, 90) + " ; gardé : " + stored.Split(' ')[0]);
            await Js(t0, "location.href='https://login.premid.app/?code=plume-banc-vrai&state=" + stored.Split(' ').Last() + "';1");
            await Task.Delay(9000);
            var real = await Seen("vrai parcours");
            notes.Add(real);
            // Demande bien reçue par Discord : il refuse le code (« invalid_… »), pas la demande elle-même
            if (!real.Contains("invalid")) defects.Add("Discord n'a pas compris la demande");
            notes.Add("adresse finale : " + Trunc(t0.RawUrl, 120) + " ; gardé : " + (await Stored()).Split(' ')[0]);
            main.ExtClose(t0);
        }
        else defects.Add("page de connexion de Discord jamais ouverte (" + string.Join(" ", main.ExtTabs().Select(t => Trunc(t.RawUrl, 60))) + ")");
        if (main.ExtTabs().Contains(t1)) main.ExtClose(t1);

        await Arm();
        var t2 = await Return("code=plume-banc&state=banc");
        if (!await WaitUntil(() => t2.RawUrl.Contains("/oauth2.html?code=plume-banc"), 15_000)) defects.Add("code : PreMiD n'a pas repris la main (" + t2.RawUrl + ")");
        await Task.Delay(4000);
        notes.Add(await Seen("code faux"));
        var asked = File.ReadLines(Path.Combine(Settings.Folder, "ext-install.log")).LastOrDefault(l => l.Contains("oauth2/token")) ?? "aucune demande à Discord";
        notes.Add("code faux : " + Trunc(asked, 160));
        if (!asked.Contains("→ 400")) defects.Add("échange du code : " + Trunc(asked, 160));
        main.ExtClose(t2);

        await Arm();
        await EvalAsync(bg, """
            (function(){ if(self.__bancFetch)return; var f=self.__bancFetch=self.fetch; self.fetch=function(q,o){ var u=String(q&&q.url||q), j=function(x){return Promise.resolve(new Response(JSON.stringify(x),{status:200,headers:{'content-type':'application/json'}}));};
              if(u.indexOf('discord.com/api')>0){ if(u.indexOf('/oauth2/token')>0)return j({access_token:'banc',token_type:'Bearer',expires_in:604800,refresh_token:'banc',scope:'identify activities.write'}); if(u.indexOf('/users/@me')>0)return j({id:'1',username:'banc',global_name:'Banc',discriminator:'0',avatar:null}); return Promise.reject(new TypeError('banc')); }
              return f.apply(self,arguments); }; })()
            """, 5000);
        var t3 = await Return("code=plume-banc2&state=banc");
        bool closed = await WaitUntil(() => !main.ExtTabs().Contains(t3), 15_000);
        notes.Add(await Seen("connexion simulée"));
        var account = (await EvalAsync(bg, $"{Api}.storage.local.get('discordOAuth2').then(function(x){{var a=x.discordOAuth2;return a&&a.accounts&&a.accounts['1']?a.accounts['1'].user.username+'/'+a.currentAccountId+'/'+('codeVerifier' in a):'aucun'}})", 5000)).Value?.ToString();
        if (!closed) { defects.Add("connexion simulée : onglet pas refermé (" + t3.RawUrl + ")"); main.ExtClose(t3); }
        if (account != "banc/1/false") defects.Add("connexion simulée : compte pas enregistré (" + account + ")");
        await EvalAsync(bg, $"self.fetch=self.__bancFetch;{Api}.storage.local.remove(['discordOAuth2','discordOAuth2$'])", 5000);
        return new JsonObject { ["name"] = "discord", ["ok"] = defects.Count == 0, ["msg"] = (defects.Count == 0 ? "refus, code faux et connexion simulée ; " : string.Join(" ; ", defects) + " ; ") + string.Join(" ; ", notes) };
    }

    /// <summary>Compte simulé : l'arrière-plan de Proton Pass répond comme s'il était connecté, avec un seul identifiant (inventé).</summary>
    const string PassStubJs = """
        (function () {
          var c = window.__plumeSelfTestApi || chrome, V = c.runtime.getManifest().version, seen = self.__bancVus = [];
          var set = { autofill: { login: true, identity: true, twofa: true, twofaCopy: false, cc: true }, autosave: { prompt: false, passwordSuggest: false }, autosuggest: { password: true, email: true, passwordCopy: false },
            disallowedDomains: {}, loadDomainImages: false, passkeys: { get: true, create: true }, passwordOptions: null, showUsernameField: false, locale: 'fr_FR' };
          c.runtime.onMessage.addListener(function (m, s, reply) {
            if (!m || !s) return;
            seen.push(m.type + '@' + s.frameId + '/' + (s.origin || '?'));
            if (m.type === 'CLIENT_INIT' && m.sender === 'contentscript') reply({ type: 'success', settings: set, features: {}, state: { authorized: true, booted: true, localID: 0, status: 'READY', UID: 'banc' } });
            else if (m.type === 'AUTOFILL_LOGIN_QUERY') reply({ type: 'success', needsUpgrade: false, items: [{ itemId: 'i1', shareId: 's1', name: 'Compte du banc', userIdentifier: 'banc@example.com', url: null }] });
            else if (m.type === 'AUTH_CHECK') reply({ type: 'success', ok: true, status: 'READY', locked: false });
            else if (m.type === 'AUTOFILL_ACTION') {
              var p = m.payload; reply({ type: 'success' });
              c.tabs.sendMessage(s.tab.id, { type: 'AUTOFILL_SEQUENCE', sender: 'background', version: V, payload: { status: 'fill', type: 'login', credentials: { userIdentifier: 'banc@example.com', password: 'Banc-1234' }, field: { fieldId: p.fieldId, frameId: p.frameId, formId: p.formId }, itemId: p.itemId, shareId: p.shareId } }, { frameId: p.frameId });
            }
          });
          return 1;
        })()
        """;

    /// <summary>Rectangle (page) d'un nœud trouvé dans tout le document, cadres et racines fermées comprises.</summary>
    static async Task<Rect?> NodeBoxAsync(ChromiumWebBrowser b, Func<JsonNode, bool> match)
    {
        try
        {
            using var client = b.GetDevToolsClient();
            var doc = JsonNode.Parse((await Engine.DevToolsCall(client, "DOM.getDocument", new Dictionary<string, object> { ["depth"] = -1, ["pierce"] = true })).ResponseAsJsonString);
            JsonNode? Find(JsonNode? n)
            {
                if (n == null) return null;
                if (match(n)) return n;
                foreach (var key in new[] { "shadowRoots", "children" })
                    if (n[key] is JsonArray a) foreach (var x in a) if (Find(x) is { } hit) return hit;
                return Find(n["contentDocument"]);
            }
            if (Find(doc?["root"])?["nodeId"]?.GetValue<int>() is not int id) return null;
            var q = JsonNode.Parse((await Engine.DevToolsCall(client, "DOM.getBoxModel", new Dictionary<string, object> { ["nodeId"] = id })).ResponseAsJsonString)?["model"]?["border"]?.AsArray().Select(v => v!.GetValue<double>()).ToArray();
            return q is { Length: 8 } ? new Rect(new Point(q[0], q[1]), new Point(q[4], q[5])) : null;
        }
        catch { return null; }
    }

    static void ClickAt(ChromiumWebBrowser b, double x, double y)
    {
        var h = b.GetBrowserHost();
        h.SendFocusEvent(true);
        h.SendMouseMoveEvent((int)x, (int)y, false, CefEventFlags.None);
        h.SendMouseClickEvent((int)x, (int)y, MouseButtonType.Left, false, 1, CefEventFlags.None);
        h.SendMouseClickEvent((int)x, (int)y, MouseButtonType.Left, true, 1, CefEventFlags.LeftMouseButton);
    }

    /// <summary>
    /// Proton Pass sur une vraie page de connexion, compte simulé : icône dans le champ, clic (vraie souris), liste affichée,
    /// choix de l'identifiant, champs remplis. Ne prouve rien du déverrouillage ni du coffre d'un vrai compte.
    /// </summary>
    static async Task<JsonObject> PassFillTestAsync(MainWindow main, ChromeExtension ext, string url, string userField, string passField)
    {
        var defects = new List<string>();
        var name = "remplissage " + new Uri(url).Host;
        var bg = ExtensionHost.SelfTestBackground(ext.Id);
        if (bg == null) return new JsonObject { ["name"] = name, ["ok"] = false, ["msg"] = "pas d'arrière-plan" };
        if ((await EvalAsync(bg, "!!self.__bancVus", 3000)).Value?.ToString() != "true") await EvalAsync(bg, PassStubJs, 5000);
        else await EvalAsync(bg, "self.__bancVus.length=0", 3000);
        var tab = await main.ExtCreateTab(url, true);
        await Loaded(tab, url);
        var b = tab.Browser!;
        await Js(tab, "window.__bancCsp=[];document.addEventListener('securitypolicyviolation',function(e){__bancCsp.push(e.effectiveDirective+' '+e.blockedURI)});1");
        const string Icons = "document.querySelectorAll('[data-protonpass-role=icon]').length";
        // Comme l'utilisateur : un clic dans le champ (l'icône suit le champ choisi)
        await Task.Delay(3000);
        var at0 = (await Js(tab, $"(function(){{var r=document.querySelector('{userField}').getBoundingClientRect();return Math.round(r.left+30)+';'+Math.round(r.top+r.height/2)}})()")).Split(';');
        if (at0.Length == 2) ClickAt(b, double.Parse(at0[0]), double.Parse(at0[1]));
        bool icon = false;
        for (int i = 0; i < 40 && !icon; i++) { await Task.Delay(300); icon = int.TryParse(await Js(tab, Icons), out var n) && n > 0; }
        if (!icon) { defects.Add("pas d'icône dans les champs"); ShotOf(main, "pass-sans-icone"); defects.Add(await Js(tab, "[].slice.call(document.querySelectorAll('*')).filter(function(e){return e.tagName.indexOf('PROTON')==0}).map(function(e){return e.outerHTML.slice(0,200)+' '+(customElements.get(e.tagName.toLowerCase())?'défini':'inconnu')}).join(' | ')+' actif='+document.activeElement.tagName+'#'+document.activeElement.id+' focus='+document.hasFocus()")); }
        string filled = "", body = "";
        Rect? frameBox = null;
        if (icon)
        {
            await Task.Delay(2000);
            var box = await NodeBoxAsync(b, n => (n["nodeName"]?.ToString() ?? "").StartsWith("PROTONPASS-CONTROL", StringComparison.OrdinalIgnoreCase));
            var button = await NodeBoxAsync(b, n => n["nodeName"]?.ToString() == "BUTTON" && n["attributes"] is JsonArray a && a.Any(x => (x?.ToString() ?? "").Contains("protonpass", StringComparison.OrdinalIgnoreCase))) ?? box;
            if (button is not { } at) defects.Add("icône sans place dans la page");
            else
            {
                // La liste s'est ouverte toute seule au clic dans le champ ; l'icône la ferme, puis la rouvre
                const string Open = "String(!!document.querySelector('[data-protonpass-role=root]:popover-open'))";
                bool alone = await Js(tab, Open) == "true";
                if (alone) { ClickAt(b, at.X + at.Width / 2, at.Y + at.Height / 2); await Task.Delay(1200); if (await Js(tab, Open) == "true") defects.Add("l'icône ne ferme pas la liste"); }
                else defects.Add("liste pas ouverte au clic dans le champ");
                ClickAt(b, at.X + at.Width / 2, at.Y + at.Height / 2);
                IFrame? drop = null;
                for (int i = 0; i < 30 && !body.Contains("banc@example.com"); i++)
                {
                    await Task.Delay(300);
                    try
                    {
                        drop = b.GetBrowser().GetFrameIdentifiers().Select(id => b.GetBrowser().GetFrameByIdentifier(id)).FirstOrDefault(f => f is { IsValid: true } && f.Url.Contains("/dropdown.html"));
                        if (drop != null) body = (await drop.EvaluateScriptAsync("document.documentElement?(document.getElementById('root')||document.body).innerText:'document vidé'", timeout: TimeSpan.FromSeconds(3))).Result?.ToString() ?? "";
                    }
                    catch { }
                }
                frameBox = await NodeBoxAsync(b, n => n["nodeName"]?.ToString() == "IFRAME" && n["attributes"] is JsonArray a && a.Any(x => (x?.ToString() ?? "").Contains("/dropdown.html")));
                ShotOf(main, "pass-" + new Uri(url).Host);
                var csp = await Js(tab, "(window.__bancCsp||[]).filter(function(x){return x.indexOf('plume')>=0}).join(', ')");
                if (csp != "") defects.Add("refusé par la CSP du site : " + csp);
                // Ce qu'un site apprend des extensions : les fichiers ouverts à tous, rien d'autre (comme Chrome)
                var spy = await Js(tab, "(function(){var B='https://plume.local/ext/ghmbeldphafepmbegfdlkpapadhbakde/',S='plume-ext://ghmbeldphafepmbegfdlkpapadhbakde/',o=window.__bancVu={};" +
                    "function s(n,u){var e=new Image();e.onload=function(){o[n]=1};e.onerror=function(){o[n]=0};e.src=u;}" +
                    "s('ouvert',B+'assets/protonpass-icon-active.svg');s('devine',S+'assets/protonpass-icon-active.svg');" +
                    "['manifest.json','popup.js','onboarding.html'].forEach(function(f){fetch(B+f).then(function(r){o[f]=r.ok?1:0},function(){o[f]=0})});return 1})()");
                await Task.Delay(1500);
                spy = await Js(tab, "JSON.stringify(window.__bancVu)");
                // … ni ouvrir ses pages privées (window.open), ni rien dans un onglet privé
                if (ChromeExtensions.Installed.FirstOrDefault(e => e.Folder.EndsWith("ghmbeldphafepmbegfdlkpapadhbakde")) is { } pass)
                {
                    var site = ExtensionWar.SiteUrl(pass);
                    if (ExtensionWar.MayOpen(site + "onboarding.html", false, url) || ExtensionWar.MayOpen(site + "popup.html", false, url)) defects.Add("un site peut ouvrir une page privée de l'extension");
                    if (!ExtensionWar.MayOpen(site + "dropdown.html", false, url) || ExtensionWar.MayOpen(site + "dropdown.html", true, url)) defects.Add("page ouverte aux sites mal filtrée");
                }
                foreach (var f in new[] { "devine", "manifest.json", "popup.js", "onboarding.html" }) if (!spy.Contains($"\"{f}\":0")) defects.Add("le site voit " + f + " : " + spy);
                // Appel d'un site permis depuis le cadre de l'extension, avec un en-tête qui demande une pré-vérification CORS
                if (drop != null)
                {
                    var call = (await drop.EvaluateScriptAsync("fetch('https://example.com/',{headers:{'x-banc':'1'}}).then(function(r){return 'réponse '+r.status},function(e){return 'refus '+e})", timeout: TimeSpan.FromSeconds(10))).Result?.ToString();
                    if (call != "réponse 200") defects.Add("appel depuis le cadre : " + call);
                }
                if (drop == null) defects.Add("liste jamais créée, cadre dans la page : " + frameBox);
                else if (!body.Contains("banc@example.com")) defects.Add("liste sans identifiant : « " + Trunc(body.Replace("\n", " "), 120) + " »");
                else if (frameBox is not { Width: > 50, Height: > 30 } fb) defects.Add("liste sans taille : " + frameBox);
                else
                {
                    await Task.Delay(600); // fin de l'ouverture : Proton Pass ignore un clic dans les 150 ms qui suivent un changement au premier plan
                    var rel = (await drop.EvaluateScriptAsync("(function(){var e=[].slice.call(document.querySelectorAll('button')).filter(function(x){return x.innerText.indexOf('banc@example.com')>=0})[0];if(!e)return '';var r=e.getBoundingClientRect();return (r.left+r.width/2)+';'+(r.top+r.height/2)})()")).Result?.ToString()?.Split(';');
                    if (rel is not { Length: 2 }) defects.Add("identifiant sans bouton");
                    else
                    {
                        var ic = System.Globalization.CultureInfo.InvariantCulture;
                        ClickAt(b, fb.X + double.Parse(rel[0], ic), fb.Y + double.Parse(rel[1], ic));
                        var js = $"document.querySelector('{userField}').value+'/'+(document.querySelector('{passField}')||{{value:'aucun'}}).value";
                        for (int i = 0; i < 20 && !filled.Contains("banc@example.com"); i++) { await Task.Delay(250); filled = await Js(tab, js); }
                        if (filled != "banc@example.com/Banc-1234") { ShotOf(main, "pass-choix-" + new Uri(url).Host); defects.Add($"champs : {filled}, liste ouverte : {await Js(tab, Open)}, clic en {fb.X}+{rel[0]} {fb.Y}+{rel[1]}, dessous : " + await Js(tab, $"(function(){{var e=document.elementFromPoint({(fb.X + double.Parse(rel[0], ic)).ToString(ic)},{(fb.Y + double.Parse(rel[1], ic)).ToString(ic)});return e?e.tagName:'rien'}})()")); }
                    }
                }
            }
        }
        var seen = (await EvalAsync(bg, "self.__bancVus.join(' ')", 3000)).Value?.ToString() ?? "";
        main.ExtClose(tab);
        return new JsonObject { ["name"] = name, ["ok"] = defects.Count == 0, ["msg"] = (defects.Count == 0 ? $"icône, liste {frameBox}, champs remplis" : string.Join(" ; ", defects)) + " ; derniers messages : " + (seen.Length > 500 ? seen[^500..] : seen) };
    }
}
