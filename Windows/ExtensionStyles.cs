using System.Security.Cryptography;
using System.Text.Json;

namespace Plume;

/// <summary>
/// Feuilles de style ajoutées à une page par une extension (scripting.insertCSS / tabs.insertCSS) et retirées par
/// removeCSS. Elles sont adoptées par le document (document.adoptedStyleSheets : rien dans le DOM de la page), et
/// gardées dans une table au nom secret pour que removeCSS retire exactement celle qui a le même texte.
/// </summary>
public static class ExtensionStyles
{
    static readonly string Key = "__plcss_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    const string Code = """
(function (K, t, rm) {
 var m = window[K];
 if (!m) { m = new Map(); try { Object.defineProperty(window, K, { value: m }); } catch (e) { return; } }
 var l = m.get(t);
 if (rm) {
  if (!l || !l.length) return;
  var x = l.pop(); if (!l.length) m.delete(t);
  if (x.sheet) { try { var a = document.adoptedStyleSheets, i = a.indexOf(x.sheet); if (i >= 0) a.splice(i, 1); } catch (e) { try { document.adoptedStyleSheets = [].filter.call(document.adoptedStyleSheets, function (s) { return s !== x.sheet; }); } catch (e2) {} } }
  if (x.el) x.el.remove();
  return;
 }
 var it = {};
 try {
  var s = new CSSStyleSheet(); s.replaceSync(t); it.sheet = s;
  var add = function () { try { document.adoptedStyleSheets.push(s); } catch (e) { document.adoptedStyleSheets = [].concat([].slice.call(document.adoptedStyleSheets), [s]); } };
  if (document.documentElement) add(); else document.addEventListener('readystatechange', add, { once: true });
 } catch (e) {
  var st = document.createElement('style'); st.textContent = t; it.el = st; it.sheet = null;
  (document.head || document.documentElement).appendChild(st);
 }
 if (!l) m.set(t, l = []);
 l.push(it);
})
""";

    /// <summary>Script (monde de la page) qui ajoute, ou retire si remove, la feuille de style css.</summary>
    public static string Script(string css, bool remove) =>
        Code + "(" + JsonSerializer.Serialize(Key) + "," + JsonSerializer.Serialize(css) + "," + (remove ? "true" : "false") + ");";
}
