// White Tide built-in YouTube ad blocking.
// Injected into every page before it runs; does nothing outside YouTube.
//
// YouTube's own data is left untouched on purpose: when the ad list is removed from a video's
// data, YouTube's player waits about 5 seconds before starting *any* video. Instead:
// 1) banner / feed / search ads are hidden with CSS,
// 2) when a video ad starts it is muted, hidden and fast-forwarded to its end,
// 3) when YouTube shows its "Skip" button, White Tide clicks it for real (YouTube ignores
//    clicks made by page scripts) by asking the browser with a "yt-skip" message.
// Shorts are different: ad Shorts arrive as entries in the list of upcoming Shorts, so those
// entries are taken out of that list (4), and any ad Short that still shows up is skipped (5).
(() => {
  if (!/(^|\.)youtube(-nocookie)?\.com$/.test(location.hostname)) return;
  if (window.__whiteTideYtAdblock) return;
  window.__whiteTideYtAdblock = true;

  // ---------- 1. hide ad elements, and the ad video while it is being skipped ----------
  const css = `
    #masthead-ad, ytd-banner-promo-renderer, ytd-statement-banner-renderer,
    ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, ytd-promoted-sparkles-web-renderer,
    ytd-promoted-video-renderer, ytd-display-ad-renderer, ytd-compact-promoted-video-renderer,
    ytd-action-companion-ad-renderer, ytd-player-legacy-desktop-watch-ads-renderer,
    ytd-video-masthead-ad-v3-renderer, ytd-search-pyv-renderer, ytd-companion-slot-renderer,
    ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"],
    #player-ads, .ytp-ad-overlay-container, .ytp-ad-overlay-slot, .ytp-ad-image-overlay,
    ytd-rich-item-renderer:has(ytd-ad-slot-renderer), ytd-rich-section-renderer:has(ytd-statement-banner-renderer),
    ytm-promoted-sparkles-web-renderer, ytm-companion-ad-renderer, ad-slot-renderer,
    tp-yt-paper-dialog:has(ytd-enforcement-message-view-model), ytd-enforcement-message-view-model
    { display: none !important; }
    .ad-showing video, .ad-showing .video-ads { opacity: 0 !important; }`;
  const addStyle = () => {
    const s = document.createElement('style');
    s.id = 'white-tide-yt-adblock';
    s.textContent = css;
    (document.head || document.documentElement).appendChild(s);
  };
  if (document.documentElement) addStyle();
  else document.addEventListener('DOMContentLoaded', addStyle, { once: true });

  // ---------- 4. take ad Shorts out of the list of upcoming Shorts ----------
  // Only the Shorts list is changed (not a video's own data, see above), and only when it has ads.
  const isAdEntry = (entry) => {
    const ep = entry && entry.command && entry.command.reelWatchEndpoint;
    if (ep && ep.adClientParams && (ep.adClientParams.isAd === true || ep.adClientParams.isAd === 'true')) return true;
    return !!(entry && (entry.adSlotRenderer || entry.reelAdRenderer));
  };
  const pruneShortsList = (text) => {
    if (!/"(isAd|adSlotRenderer|reelAdRenderer)"/.test(text)) return null;
    let data;
    try { data = JSON.parse(text); } catch { return null; }
    if (!data || !Array.isArray(data.entries)) return null;
    const kept = data.entries.filter(e => !isAdEntry(e));
    if (kept.length === data.entries.length) return null;
    data.entries = kept;
    return JSON.stringify(data);
  };
  const isShortsList = (url) => typeof url === 'string' && url.includes('/youtubei/v1/reel/reel_watch_sequence');
  const origFetch = window.fetch;
  if (typeof origFetch === 'function') {
    window.fetch = function (input, init) {
      const url = typeof input === 'string' ? input : (input && input.url);
      const p = origFetch.apply(this, arguments);
      if (!isShortsList(url)) return p;
      return p.then(async (res) => {
        try {
          if (!res.ok) return res;
          const pruned = pruneShortsList(await res.clone().text());
          if (pruned == null) return res;
          return new Response(pruned, { status: res.status, statusText: res.statusText, headers: res.headers });
        } catch { return res; }
      });
    };
  }

  // ---------- 5. an ad Short on screen anyway: mute it and go to the next Short ----------
  const adShortSelector = 'ytd-ad-slot-renderer, ad-slot-renderer, ad-badge-view-model, ad-avatar-lockup-view-model, ' +
    'ad-button-view-model, ytd-reel-player-overlay-renderer ytd-ad-slot-renderer';
  let lastShortSkip = 0;
  const shortsTick = () => {
    if (!location.pathname.startsWith('/shorts')) return;
    const active = document.querySelector('.reel-video-in-sequence-new ytd-reel-video-renderer-cow, ytd-reel-video-renderer[is-active]');
    const item = active && (active.closest('.reel-video-in-sequence-new') || active);
    if (!item) return;
    let ad = !!item.querySelector(adShortSelector);
    if (!ad) {
      for (const b of item.querySelectorAll('badge-shape, .badge-shape-wiz__text, .yt-badge-shape__text, span')) {
        if (b.children.length === 0 && b.textContent.trim() === 'Sponsored' && b.getClientRects().length) { ad = true; break; }
      }
    }
    if (!ad) return;
    const v = item.querySelector('video') || document.querySelector('#shorts-player video');
    if (v) v.muted = true;
    const now = Date.now();
    if (now - lastShortSkip < 1200) return;
    lastShortSkip = now;
    const next = document.querySelector('#navigation-button-down button');
    if (next) next.click();
  };

  // ---------- 2 + 3. skip ads ----------
  const skipSelectors = '.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button';
  const host = window.chrome && window.chrome.webview;
  let restore = null;  // { muted, rate } while an ad is being skipped
  let lastSkipAsk = 0;

  const tick = () => {
    shortsTick();
    const player = document.querySelector('#movie_player, .html5-video-player');
    const video = player && player.querySelector('video');
    if (!video) return;
    watch(player);

    const ad = player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting');
    if (ad) {
      if (!restore) restore = { muted: video.muted, rate: video.playbackRate || 1 };
      video.muted = true;
      if (isFinite(video.duration) && video.duration > 0 && video.currentTime < video.duration - 0.2)
        video.currentTime = video.duration - 0.1;
      if (video.playbackRate < 16) video.playbackRate = 16;
      const skip = [...document.querySelectorAll(skipSelectors)].find(b => b.getClientRects().length);
      if (skip) {
        try { skip.click(); } catch { }
        const now = Date.now();
        if (host && now - lastSkipAsk > 400) { lastSkipAsk = now; try { host.postMessage({ wt: 'yt-skip' }); } catch { } }
      }
    } else if (restore) {
      video.muted = restore.muted;
      video.playbackRate = restore.rate;
      restore = null;
    }

    // "Ad blockers are not allowed" pop-up: remove it and keep playing.
    const nag = document.querySelector('ytd-enforcement-message-view-model');
    if (nag) {
      const dlg = nag.closest('tp-yt-paper-dialog');
      if (dlg) dlg.remove(); else nag.remove();
      document.querySelectorAll('tp-yt-iron-overlay-backdrop').forEach(b => b.remove());
      if (video.paused) video.play().catch(() => { });
    }
  };

  // React the moment the player switches into an ad (and to the skip button appearing),
  // with a slow timer as a fallback.
  let watched = null;
  const watch = (player) => {
    if (watched === player) return;
    watched = player;
    let queued = false;
    const soon = () => { if (!queued) { queued = true; setTimeout(() => { queued = false; tick(); }, 30); } };
    new MutationObserver(soon).observe(player, { attributes: true, attributeFilter: ['class'], childList: true, subtree: true });
  };
  setInterval(tick, 250);
})();
