using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Plume;

/// <summary>
/// Mode sombre forcé des pages, comme le « Night Mode » de Brave : le moteur de Dark Reader (MIT,
/// https://darkreader.org) réécrit les couleurs de chaque page (styles, images de fond, SVG) au lieu
/// d'inverser bêtement l'affichage.
///
/// Il tourne dans un monde JavaScript à part (comme les scripts de contenu d'une extension) : dans la page elle-même, il
/// créait un faux chrome.runtime et remplaçait sendMessage, ce qui gênait les sites qui parlent à une extension (Proton).
/// Une page déjà sombre garde ses propres couleurs. Les feuilles de style d'un autre serveur, que la page n'a pas le droit
/// de relire, sont fournies par Plume à ce seul monde (sinon ces parties de la page restaient claires).
/// </summary>
public static class NightMode
{
    /// <summary>Monde isolé et liaison (nom secret) par laquelle il demande une feuille de style.</summary>
    public const string World = "plume_night";
    public static readonly string Binding = "__plxn_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    /// <summary>Pages assombries de force : le réglage, et le mode sombre des sites (le bouton de la barre) allumé.</summary>
    public static bool Enabled => App.Settings.ForceDarkAllSites && App.Settings.DarkSites;

    static readonly Lazy<string> _script = new(Build);

    /// <summary>Le script à lancer dans chaque page et ses cadres (vide si le moteur manque ou si le mode est coupé).</summary>
    public static string Script() => Enabled ? _script.Value : "";

    static string Build()
    {
        string engine;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.darkreader.js"))
        {
            if (s == null) { ChromeExtensions.Log("Mode sombre forcé : moteur Dark Reader introuvable"); return ""; }
            using var r = new StreamReader(s);
            engine = r.ReadToEnd();
        }
        // Banc de test : ses pages viennent de l'ordinateur lui-même, que Dark Reader refuse d'habitude (à raison)
        if (App.SelfTestMode) engine = engine.Replace("function shouldIgnoreCors(url) {", "function shouldIgnoreCors(url) {return false;");
        return Wrapper.Replace("__HOST__", JsonSerializer.Serialize(BrowserTab.StartHost)).Replace("__BINDING__", JsonSerializer.Serialize(Binding)).Replace("__GENERIC__", FixJson(_fixes.Value.Generic)).Replace("/*__ENGINE__*/", engine);
    }

    const string Wrapper = """
(function(){try{
if(location.host===__HOST__||location.protocol==='plume-ext:'||location.protocol==='chrome:'||location.protocol==='devtools:'||globalThis.__plumeNightSet)return;
if(document.contentType&&!/html/.test(document.contentType))return;
var post=globalThis[__BINDING__],waiting={},seq=0,realFetch=window.fetch.bind(window),create=document.createElement.bind(document);
// Site à politique stricte (CSP) : les styles ajoutés portent le nonce de la page
document.createElement=function(t,o){var e=create(t,o);if(/^(style|script)$/i.test(t)){var n=document.querySelector('style[nonce],script[nonce],link[nonce]');if(n&&n.nonce)e.nonce=n.nonce;}return e;};
Object.defineProperty(globalThis,'__plumeCss',{value:function(i,text){var w=waiting[i];if(!w)return;delete waiting[i];
 if(text===null)w[1](new Error('Plume : feuille de style indisponible'));else w[0](new Response(text,{status:200,headers:{'Content-Type':'text/css'}}));}});
var load=function(url){
 return realFetch(url,{cache:'force-cache',credentials:'omit'}).then(function(r){if(!r.ok)throw new Error('HTTP '+r.status);return r;}).catch(function(e){
  if(typeof post!=='function'||!/^https?:/i.test(url)||/\.(png|jpe?g|gif|webp|avif|svg|ico|woff2?)([?#]|$)/i.test(url))throw e;
  return new Promise(function(ok,ko){var i=++seq;waiting[i]=[ok,ko];post(JSON.stringify({i:i,u:String(url)}));setTimeout(function(){if(waiting[i]){delete waiting[i];ko(e);}},15000);});
 });
};
var DR=(function(){var exports={},module={exports:exports},define=undefined;
/*__ENGINE__*/
return module.exports&&module.exports.enable?module.exports:exports;})();
if(!DR||!DR.enable)return;
DR.setFetchMethod(load);
var options={brightness:100,contrast:95,sepia:0,darkSchemeBackgroundColor:'#121416',darkSchemeTextColor:'#e4e6e8'};
var generic=__GENERIC__,site=null,strict=false;
function fixes(){if(!site)return generic;var o={};for(var k in generic)o[k]=Array.isArray(generic[k])?generic[k].concat(site[k]||[]):typeof generic[k]==='string'?generic[k]+'\n'+(site[k]||''):generic[k]||site[k];return o;}
function ask(o){if(typeof post==='function')try{post(JSON.stringify(o));}catch(e){}}
var small=false,wanted=true,on=false,cover=null,top0=window===window.top;
// Fond sombre en attendant la première décision (prise avant le premier affichage) : pas d'éclair blanc
function coverPage(){if(cover||on||!wanted||!document.documentElement)return;cover=document.createElement('style');cover.className='plume-night-cover';cover.textContent='html{background-color:#121416!important}';(document.head||document.documentElement).appendChild(cover);}
function uncover(){if(cover){cover.remove();cover=null;}}
function lum(c){var m=(c||'').match(/[\d.]+/g);if(!m||m.length<3)return null;m=m.map(Number);if(m.length>3&&m[3]<0.5)return null;if(/^color\(/.test(c))m=[m[0]*255,m[1]*255,m[2]*255];return (0.2126*m[0]+0.7152*m[1]+0.0722*m[2])/255;}
var loading=function(){return document.readyState==='loading';};
function canvasLum(){var s='';try{s=getComputedStyle(document.documentElement).colorScheme||'';}catch(e){}return /dark/.test(s)&&(!/light/.test(s)||matchMedia('(prefers-color-scheme: dark)').matches)?(loading()?null:0.07):1;} // page encore vide : son seul « color-scheme » ne suffit pas à la dire sombre
// Fond réellement visible sous un point ; comme le moteur, le fond de <body> vaut pour toute la page si <html> n'en a pas
function lumOf(el){for(;el;el=el.parentElement){var s=getComputedStyle(el),l=lum(s.backgroundColor);if(l!==null)return l;if(el===document.documentElement&&document.body&&(l=lum(getComputedStyle(document.body).backgroundColor))!==null)return l;if(s.backgroundImage!=='none'&&el!==document.body&&el!==document.documentElement&&el.clientWidth>innerWidth/2)return null;}guessed=true;return canvasLum();}
// La page est-elle sombre d'elle-même ? Mesurée sans les styles ajoutés par Plume, en neuf points de l'écran
function nativeDark(){
 guessed=false;mark=themeMark();
 // Sans transitions : sinon la couleur lue est encore celle d'avant la mesure (page prise pour sombre, puis rendue blanche)
 var still=on||cover?document.createElement('style'):null;if(still){still.textContent='*,*::before,*::after{transition:none!important}';(document.head||document.documentElement).appendChild(still);}
 var off=[];if(cover&&cover.sheet){cover.sheet.disabled=true;off.push(cover.sheet);}
 document.querySelectorAll('style.darkreader').forEach(function(s){if(s.sheet&&!s.sheet.disabled){s.sheet.disabled=true;off.push(s.sheet);}});
 try{
  var dark=0,light=0,w=innerWidth,h=innerHeight;
  if(w>0&&h>0)for(var x=1;x<6;x+=2)for(var y=1;y<6;y+=2){var el=document.elementFromPoint(w*x/6,h*y/6),l=el?lumOf(el):null;if(l===null)continue;if(l<0.35)dark++;else light++;}
  if(!dark&&!light){var b=lumOf(document.body||document.documentElement);if(b!==null&&b<0.35)dark++;}
  return dark>light;
 }finally{var nav=performance.getEntriesByType('navigation')[0];if(nav&&nav.loadEventEnd&&performance.now()-nav.loadEventEnd>1000)guessed=false;off.forEach(function(s){s.disabled=false;});if(still)try{void getComputedStyle(document.documentElement).backgroundColor;void getComputedStyle(document.body||document.documentElement).backgroundColor;void document.documentElement.offsetHeight;}catch(e){}if(still)still.remove();}
}
// Mesurer coupe puis remet tous les styles : le moteur recalcule la page entière, et garde ensuite 30 à 130 Mo de plus sur une
// longue page. Page déjà assombrie : seulement si la première mesure n'était qu'une supposition (page encore vide), ou si un
// signe de thème a changé (classe « dark », data-theme…).
var guessed=false,mark='';
function themeMark(){var o='';[document.documentElement,document.body].forEach(function(e){if(!e)return;for(var i=0;i<e.attributes.length;i++){var a=e.attributes[i];if(a.name==='class')o+=(a.value.match(/\S*(dark|night|light|theme|mode|black|dim)\S*/gi)||[]).join(' ')+';';else if(a.name!=='style'&&/theme|mode|dark|scheme/i.test(a.name)&&!/darkreader/.test(a.name))o+=a.name+'='+a.value+';';}});var m=document.querySelector('meta[name="color-scheme"]');return o+(m?m.content:'');}
function recheck(){if(!on||guessed||mark!==themeMark())decide();}
function decide(){
 if(!wanted||!document.body)return;
 // Cadre minuscule (mesure d'audience, bouton…) : laissé tel quel ; revu s'il grandit
 if(!top0&&(innerWidth<60||innerHeight<30)){uncover();if(!small){small=true;addEventListener('resize',function(){soon(150);});}return;}
if(strict)return;
 if(nativeDark()){if(on){on=false;DR.disable();}uncover();}
 else if(!on)start();
}
function start(){
 on=true;
 try{DR.enable(options,fixes());}catch(e){}
 uncover();
 // Site à politique stricte : aucun style ajouté n'est permis. Le moteur assombrit alors lui-même la page.
 var s=document.querySelector('style.darkreader');
 if(top0&&!strict&&s&&s.isConnected&&!s.sheet){strict=true;try{DR.disable();}catch(e){}ask({csp:1});}
}
// Corrections de Dark Reader propres à ce site (logos, icônes…), données par Plume
Object.defineProperty(globalThis,'__plumeFix',{value:function(f){site=f;if(on&&!strict)try{DR.enable(options,fixes());}catch(e){}}});
if(location.hostname)ask({h:location.hostname,p:location.pathname});
var asked=0;function soon(ms,f){clearTimeout(asked);asked=setTimeout(f||decide,ms);}
Object.defineProperty(globalThis,'__plumeNightSet',{value:function(v){wanted=!!v;if(wanted)decide();else{uncover();if(on){on=false;if(strict){strict=false;ask({csp:0});}else DR.disable();}}return on;}});
coverPage();
if(!cover){var mo=new MutationObserver(function(){if(document.documentElement){mo.disconnect();coverPage();}});mo.observe(document,{childList:true});}
var tries=0;(function first(){if(document.body&&document.head){decide();return;}if(++tries<1200)requestAnimationFrame(first);})();
document.addEventListener('DOMContentLoaded',recheck,{once:true});
addEventListener('load',function(){soon(1200,recheck);},{once:true});
// Le site change lui-même de thème (bouton clair / sombre)
document.addEventListener('DOMContentLoaded',function(){var ob=new MutationObserver(function(){soon(400,recheck);}),o={attributes:true,attributeFilter:['class','data-theme','data-color-mode','data-bs-theme','data-mode','theme','dark']};ob.observe(document.documentElement,o);if(document.body)ob.observe(document.body,o);},{once:true});
}catch(e){console.warn('[Plume mode sombre]',e);}})();
""";

    // ───────── Corrections par site (dynamic-theme-fixes.config de Dark Reader, licence MIT) ─────────

    sealed class Fix
    {
        public readonly List<string> Invert = new(), InlineStyle = new(), Images = new(), CssUrl = new();
        public readonly System.Text.StringBuilder Css = new();
    }

    static readonly Lazy<(Fix Generic, List<(string[] Sites, Fix Fix)> Sites)> _fixes = new(LoadFixes);

    static (Fix, List<(string[], Fix)>) LoadFixes()
    {
        var generic = new Fix();
        var list = new List<(string[], Fix)>();
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.darkreader-fixes.config");
            if (s == null) return (generic, list);
            using var r = new StreamReader(s);
            var sites = new List<string>();
            var fix = new Fix();
            string part = "";
            void End()
            {
                if (sites.Count == 1 && sites[0] == "*") generic = fix;
                else if (sites.Count > 0) list.Add((sites.ToArray(), fix));
                sites = new(); fix = new Fix(); part = "";
            }
            while (r.ReadLine() is { } line)
            {
                var t = line.Trim();
                if (t.Length > 10 && t.All(c => c == '=')) { End(); continue; }
                if (t is "INVERT" or "CSS" or "IGNORE INLINE STYLE" or "IGNORE IMAGE ANALYSIS" or "IGNORE CSS URL") { part = t; continue; }
                if (t == "") continue;
                switch (part)
                {
                    case "": sites.Add(t); break;
                    case "INVERT": fix.Invert.Add(t); break;
                    case "CSS": fix.Css.Append(line).Append('\n'); break;
                    case "IGNORE INLINE STYLE": fix.InlineStyle.Add(t); break;
                    case "IGNORE IMAGE ANALYSIS": fix.Images.Add(t); break;
                    default: fix.CssUrl.Add(t); break;
                }
            }
            End();
        }
        catch (Exception ex) { ChromeExtensions.Log("Mode sombre (corrections) : " + ex.Message); }
        return (generic, list);
    }

    static string FixJson(Fix f) => JsonSerializer.Serialize(new
    {
        invert = f.Invert, css = f.Css.ToString(), ignoreInlineStyle = f.InlineStyle, ignoreImageAnalysis = f.Images, ignoreCSSUrl = f.CssUrl,
        disableStyleSheetsProxy = false, disableCustomElementRegistryProxy = false,
    });

    /// <summary>Correction la plus précise pour ce site, ou null.</summary>
    static Fix? FixFor(string host, string path)
    {
        Fix? best = null;
        int score = -1;
        foreach (var (sites, fix) in _fixes.Value.Sites)
            foreach (var site in sites)
                if (site.Length > score && Matches(site, host, path)) { best = fix; score = site.Length; }
        return best;
    }

    /// <summary>« wikipedia.org », « *.wikipedia.org », « google.* », « site.com/dossier » : motif de Dark Reader.</summary>
    static bool Matches(string pattern, string host, string path)
    {
        if (pattern.StartsWith('/') || pattern.StartsWith('^')) return false; // expressions régulières (rares)
        int slash = pattern.IndexOf('/');
        var wanted = (slash < 0 ? pattern : pattern[..slash]).Split('.');
        if (host.StartsWith("www.", StringComparison.Ordinal) && wanted[0] != "www") host = host[4..];
        var labels = host.Split('.');
        if (wanted[^1] == "*" ? labels.Length < wanted.Length || labels.Length > wanted.Length + 1 : labels.Length < wanted.Length) return false;
        if (wanted[^1] != "*" && labels.Length > wanted.Length && wanted[0] != "*") return false;
        // Un « * » en tête vaut pour tous les sous-domaines ; à la fin, pour toute extension (.fr, .co.uk)
        if (wanted[^1] != "*") { int skip = labels.Length - wanted.Length; for (int i = wanted[0] == "*" ? 1 : 0; i < wanted.Length; i++) if (!Same(wanted[i], labels[i + skip])) return false; }
        else for (int i = 0; i < wanted.Length - 1; i++) if (!Same(wanted[i], labels[i])) return false;
        if (slash < 0) return true;
        var dir = pattern[slash..].TrimEnd('*', '$');
        return !dir.Contains('*') && path.StartsWith(dir, StringComparison.Ordinal);
        static bool Same(string w, string l) => w == "*" || w.Equals(l, StringComparison.OrdinalIgnoreCase);
    }

    // ───────── Feuilles de style d'un autre serveur ─────────

    static readonly ConcurrentDictionary<string, string> Cache = new();
    static long _cacheSize;
    static int _running;

    /// <summary>
    /// Demande du monde isolé (jamais de la page, qui ne voit pas la liaison) : le texte d'une feuille de style. Lue par le
    /// réseau du moteur (donc par le VPN s'il y en a un), sans cookies ni identifiants, sans redirection, jamais sur le réseau
    /// local, et seulement si c'est bien du CSS.
    /// </summary>
    public static async Task ServeAsync(BrowserTab tab, string payload, int contextId)
    {
        int id = 0;
        string? css = null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("csp", out var csp)) { await tab.SetAutoDarkAsync(csp.GetInt32() == 1); return; }
            if (doc.RootElement.TryGetProperty("h", out var h))
            {
                string host = h.GetString() ?? "", path = doc.RootElement.TryGetProperty("p", out var p) ? p.GetString() ?? "/" : "/";
                var fix = await Task.Run(() => FixFor(host, path)); // la première fois, lecture de tout le fichier
                if (fix != null) (await tab.EvaluateInContextAsync(contextId, $"__plumeFix({FixJson(fix)})"))?.Dispose();
                return;
            }
            id = doc.RootElement.GetProperty("i").GetInt32();
            var url = doc.RootElement.GetProperty("u").GetString() ?? "";
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.UserInfo == "" && (App.SelfTestMode || !BrowserTab.IsLocalHost(u.Host)))
            {
                if (!tab.IsPrivate && Cache.TryGetValue(url, out var known)) css = known;
                else if (Interlocked.Increment(ref _running) <= 40)
                {
                    try { css = await ExtensionCors.FetchCssAsync(url, tab.IsPrivate); }
                    finally { Interlocked.Decrement(ref _running); }
                    if (css != null && !tab.IsPrivate && css.Length < 500_000)
                    {
                        if (Interlocked.Add(ref _cacheSize, css.Length) > 2_000_000) { Cache.Clear(); Interlocked.Exchange(ref _cacheSize, css.Length); }
                        Cache[url] = css;
                    }
                }
                else Interlocked.Decrement(ref _running);
            }
        }
        catch (Exception ex) { ChromeExtensions.Log("Mode sombre (feuille de style) : " + ex.Message); }
        if (id == 0) return;
        // Texte parfois gros : préparé hors du fil de l'interface
        var call = css == null ? $"__plumeCss({id},null)" : await Task.Run(() => $"__plumeCss({id},{JsonSerializer.Serialize(css)})");
        (await tab.EvaluateInContextAsync(contextId, call))?.Dispose();
    }
}
