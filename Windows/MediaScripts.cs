namespace Plume;

/// <summary>Scripts de page partagés par Plume et Plume Chromium.</summary>
public static class MediaScripts
{
    /// <summary>
    /// Script de page : garde les commandes que le site déclare à Media Session (lecture, pause, suivant…)
    /// pour que Plume puisse les déclencher, et décrit le titre en cours.
    /// </summary>
    public const string MediaSession = """
        (() => {
          if (window.__plumeMS) return;
          const handlers = {};
          window.__plumeMS = handlers;
          const ms = navigator.mediaSession;
          if (ms && ms.setActionHandler) {
            const original = ms.setActionHandler.bind(ms);
            ms.setActionHandler = (action, handler) => { handlers[action] = handler; try { return original(action, handler); } catch (e) {} };
          }
          const media = () => { const all = [...document.querySelectorAll('video,audio')]; return all.find(m => !m.paused) || all.find(m => m.currentSrc) || null; };
          window.__plumeCmd = (action) => {
            const h = handlers[action];
            if (h) { try { h({ action }); return true; } catch (e) {} }
            const m = media();
            if (!m) return false;
            if (action === 'play') { m.play(); return true; }
            if (action === 'pause') { m.pause(); return true; }
            return false;
          };
          window.__plumeInfo = () => {
            const md = ms && ms.metadata, m = media();
            let art = '';
            if (md && md.artwork && md.artwork.length) art = md.artwork[md.artwork.length - 1].src || '';
            return JSON.stringify({ t: md ? md.title : '', a: md ? md.artist : '', al: md ? md.album : '', art,
              pos: m ? m.currentTime || 0 : 0, dur: m && isFinite(m.duration) ? m.duration : 0, paused: m ? m.paused : true });
          };
        })();
        """;

}
