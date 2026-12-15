using System.IO;
using System.Reflection;

namespace Plume;

/// <summary>
/// Mode sombre forcé des pages, comme le « Night Mode » de Brave : le moteur de Dark Reader (MIT,
/// https://darkreader.org) réécrit les couleurs de chaque page (styles, images de fond, SVG) au lieu
/// d'inverser bêtement l'affichage. Il tourne au tout début de chaque page et de ses cadres.
/// </summary>
public static class NightMode
{
    static readonly Lazy<string> Engine = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Plume.darkreader.js");
        if (s == null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    /// <summary>Le script à lancer dans chaque page (vide si le moteur manque).</summary>
    static bool _logged;

    public static string Script()
    {
        if (Engine.Value.Length == 0) { ChromeExtensions.Log("Mode sombre forcé : moteur Dark Reader introuvable"); return ""; }
        if (!_logged) { _logged = true; ChromeExtensions.Log($"Mode sombre forcé : moteur chargé ({Engine.Value.Length} car.)"); }
        // Pas sur les pages de Plume (déjà sombres) ; un seul exemplaire par page ; le moteur ne s'expose pas à la page
        return "(function(){try{if(location.host===" + System.Text.Json.JsonSerializer.Serialize(BrowserTab.StartHost) +
               "||location.protocol==='chrome:'||location.protocol==='devtools:'||window.__plumeNight)return;" +
               "Object.defineProperty(window,'__plumeNight',{value:1});" +
               "var exports={},module={exports:exports},define=undefined;\n" + Engine.Value +
               "\nvar DR=module.exports&&module.exports.enable?module.exports:exports;if(!DR||!DR.enable)return;" +
               "try{DR.setFetchMethod(window.fetch.bind(window));}catch(e){}" +
               "var go=function(){DR.enable({brightness:100,contrast:95,sepia:0,darkSchemeBackgroundColor:'#121416',darkSchemeTextColor:'#e4e6e8'});};" +
               // Au tout début de la page, <head> n'existe pas encore : on attend qu'il apparaisse (avant tout affichage)
               "if(document.head)go();else{var mo=new MutationObserver(function(){if(document.head){mo.disconnect();go();}});mo.observe(document,{childList:true,subtree:true});}" +
               "}catch(e){}})();";
    }
}
