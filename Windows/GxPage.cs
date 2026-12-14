using System.Text.Json;

namespace Plume;

/// <summary>Ce que Plume ajoute aux pages web : shaders (filtres visuels), styles des GX Mods, Video Popout.</summary>
public static class GxPage
{
    /// <summary>
    /// Shaders d'Opera GX reproduits par des filtres CSS (les shaders des mods sont écrits en SkSL pour le moteur
    /// d'Opera, que Chromium/Edge n'a pas).
    /// </summary>
    public static readonly (string Id, string Name, string Filter)[] Shaders =
    {
        ("", "Aucun", ""),
        ("nuit", "Anti lumière bleue", "sepia(.35) saturate(1.1) hue-rotate(-12deg) brightness(.95)"),
        ("rgx", "RGX (contraste, couleurs vives)", "contrast(1.15) saturate(1.3)"),
        ("doux", "Doux pour les yeux", "brightness(.88) contrast(.92) saturate(.85)"),
        ("retro", "Rétro", "sepia(.6) contrast(1.05) saturate(.9)"),
        ("neon", "Néon", "saturate(2) contrast(1.1) brightness(1.05)"),
        ("gris", "Noir et blanc", "grayscale(1)"),
        ("inverse", "Inversé", "invert(.9) hue-rotate(180deg)"),
    };

    public static string ShaderCss()
    {
        if (!App.Settings.ShadersEnabled) return "";
        var shader = Shaders.FirstOrDefault(s => s.Id == App.Settings.Shader);
        if (string.IsNullOrEmpty(shader.Filter)) return "";
        // Sur la racine du document, un filtre ne change pas le placement des éléments « fixed »
        return $"html {{ filter: {shader.Filter} !important; }}\n";
    }

    /// <summary>Script qui pose (ou retire, si css est vide) la feuille de style de Plume dans la page.</summary>
    public static string StyleScript(string css) =>
        "(() => { const css = " + JsonSerializer.Serialize(css) + "; let s = document.getElementById('__plume_gx');" +
        " if (!s) { if (!css) return; s = document.createElement('style'); s.id = '__plume_gx';" +
        " (document.head || document.documentElement).appendChild(s); } s.textContent = css; })();";

    public const string PauseMedia =
        "document.querySelectorAll('video,audio').forEach(m => { try { m.pause(); } catch (e) {} });";

    /// <summary>
    /// Video Popout : un bouton « Détacher » apparaît en haut des vidéos survolées ; la vidéo passe dans une fenêtre
    /// flottante, toujours au-dessus des autres applications (image dans l'image).
    /// </summary>
    public const string VideoPopoutScript = """
(() => {
  if (window.__plumePopout || !document.pictureInPictureEnabled) return;
  window.__plumePopout = true;
  let host, btn, current = null, hideTimer = 0, last = 0;
  function make() {
    host = document.createElement("div");
    host.style.cssText = "position:fixed;z-index:2147483647;left:0;top:0;width:0;height:0;";
    const root = host.attachShadow({ mode: "closed" });
    btn = document.createElement("button");
    btn.textContent = "⧉  Détacher la vidéo";
    btn.style.cssText = "position:fixed;display:none;transform:translateX(-50%);padding:7px 14px;border:1px solid rgba(255,255,255,.25);" +
      "border-radius:4px;background:rgba(14,12,21,.82);color:#fff;font:600 13px Bahnschrift,'Segoe UI',sans-serif;cursor:pointer;" +
      "backdrop-filter:blur(8px);box-shadow:0 4px 18px rgba(0,0,0,.4);";
    btn.onmouseenter = () => clearTimeout(hideTimer);
    btn.onclick = async e => {
      e.preventDefault(); e.stopPropagation();
      const v = current;
      hide();
      if (!v) return;
      try {
        if (document.pictureInPictureElement === v) await document.exitPictureInPicture();
        else { v.disablePictureInPicture = false; await v.requestPictureInPicture(); if (v.paused) v.play().catch(() => {}); }
      } catch (err) { console.warn("Plume Video Popout:", err); }
    };
    root.appendChild(btn);
    (document.body || document.documentElement).appendChild(host);
  }
  function hide() { if (btn) btn.style.display = "none"; current = null; }
  document.addEventListener("mousemove", e => {
    const now = Date.now();
    if (now - last < 120) return;
    last = now;
    if (document.fullscreenElement) return;
    for (const v of document.querySelectorAll("video")) {
      const r = v.getBoundingClientRect();
      if (r.width < 220 || r.height < 124 || !v.currentSrc) continue;
      if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) continue;
      if (!host || !host.isConnected) make();
      current = v;
      btn.textContent = document.pictureInPictureElement === v ? "⧉  Remettre dans la page" : "⧉  Détacher la vidéo";
      btn.style.left = Math.round(r.left + r.width / 2) + "px";
      btn.style.top = Math.round(Math.max(r.top, 0) + 12) + "px";
      btn.style.display = "block";
      clearTimeout(hideTimer);
      hideTimer = setTimeout(hide, 2200);
      return;
    }
  }, { passive: true, capture: true });
})();
""";
}
