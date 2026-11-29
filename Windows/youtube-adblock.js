// Plume : bloqueur de pubs YouTube.
// Injecté au tout début de chaque page et de chaque cadre, avant les scripts du site.
// La configuration (bloqueur activé, sites exclus) est insérée par Plume à la place du commentaire ci-dessous.
(() => {
  'use strict';

  const config = /*PLUME_CONFIG*/{};

  const host = location.hostname;
  if (!/(^|\.)(youtube\.com|youtube-nocookie\.com)$/.test(host)) return;
  if (!config.enabled) return;

  // Liste blanche : comme pour le reste du bloqueur, elle porte sur le site affiché dans l'onglet.
  // Pour une vidéo intégrée dans un autre site, c'est donc ce site-là qui compte.
  let pageHost = host;
  try {
    const ancestors = location.ancestorOrigins;
    if (ancestors && ancestors.length) pageHost = new URL(ancestors[ancestors.length - 1]).hostname;
  } catch { }
  const matches = (h, d) => h === d || h.endsWith('.' + d);
  if ((config.whitelist || []).some(d => matches(pageHost, d))) return;

  // ── 1. Retirer les pubs des données du lecteur ──────────────────────────
  // YouTube décrit les pubs à jouer dans ces champs. Sans eux, le lecteur n'en lance aucune.
  const AD_KEYS = ['adPlacements', 'adSlots', 'playerAds', 'adBreakHeartbeatParams'];

  const prune = (data) => {
    try {
      if (data && typeof data === 'object') {
        for (const key of AD_KEYS) if (key in data) delete data[key];
        if (data.playerResponse && typeof data.playerResponse === 'object') prune(data.playerResponse);
      }
    } catch { }
    return data;
  };

  // Réponses reçues pendant la navigation (changement de vidéo sans recharger la page)
  const parse = JSON.parse;
  JSON.parse = function (...args) { return prune(parse.apply(this, args)); };

  const json = Response.prototype.json;
  Response.prototype.json = function () { return json.call(this).then(prune); };

  // Données de la première vidéo, écrites directement dans la page
  let initialPlayerResponse;
  try {
    Object.defineProperty(window, 'ytInitialPlayerResponse', {
      configurable: true,
      get: () => initialPlayerResponse,
      set: (value) => { initialPlayerResponse = prune(value); },
    });
  } catch { }

  // ── 2. Masquer les emplacements publicitaires ─────────────────────────────
  const CSS = `
    ytd-ad-slot-renderer,
    ytd-in-feed-ad-layout-renderer,
    ytd-promoted-sparkles-web-renderer,
    ytd-promoted-video-renderer,
    ytd-display-ad-renderer,
    ytd-companion-slot-renderer,
    ytd-action-companion-ad-renderer,
    ytd-player-legacy-desktop-watch-ads-renderer,
    ytd-banner-promo-renderer,
    ytd-statement-banner-renderer,
    ytd-merch-shelf-renderer,
    ytd-search-pyv-renderer,
    ytd-rich-item-renderer:has(ytd-ad-slot-renderer),
    ytd-rich-section-renderer:has(ytd-statement-banner-renderer),
    ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"],
    #masthead-ad,
    #player-ads,
    .ytp-ad-overlay-container,
    .ytp-ad-image-overlay,
    .ytp-featured-product,
    ytmusic-mealbar-promo-renderer,
    ad-slot-renderer,
    ytm-promoted-sparkles-web-renderer,
    ytm-companion-ad-renderer,
    tp-yt-paper-dialog:has(ytd-enforcement-message-view-model) {
      display: none !important;
    }`;

  const addStyle = () => {
    const style = document.createElement('style');
    style.textContent = CSS;
    (document.head || document.documentElement).appendChild(style);
  };
  if (document.documentElement) addStyle();
  else document.addEventListener('readystatechange', addStyle, { once: true });

  // ── 3. Filet de sécurité : passer une pub qui s'afficherait quand même ────
  let mutedByPlume = false;
  let speededByPlume = false;

  setInterval(() => {
    const player = document.querySelector('.html5-video-player');
    const video = player && player.querySelector('video');

    if (player && video && player.classList.contains('ad-showing')) {
      if (!video.muted) { video.muted = true; mutedByPlume = true; }
      if (video.playbackRate !== 16) { video.playbackRate = 16; speededByPlume = true; }
      if (isFinite(video.duration) && video.duration > 0) video.currentTime = video.duration;
      const skip = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern');
      if (skip) skip.click();
    } else if (video) {
      // Fin de la pub : on rend le son et la vitesse, seulement si c'est nous qui les avions changés
      if (mutedByPlume) { video.muted = false; mutedByPlume = false; }
      if (speededByPlume) { video.playbackRate = 1; speededByPlume = false; }
    }

    // Message « Les bloqueurs de publicité ne sont pas autorisés » : on le retire et la vidéo reprend
    const wall = document.querySelector('ytd-enforcement-message-view-model');
    if (wall) {
      const dialog = wall.closest('tp-yt-paper-dialog');
      (dialog || wall).remove();
      document.querySelector('tp-yt-iron-overlay-backdrop')?.remove();
      if (video && video.paused) video.play().catch(() => { });
    }
  }, 500);
})();
