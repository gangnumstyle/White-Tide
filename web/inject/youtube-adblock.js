// White Tide built-in YouTube ad blocking.
// Injected into every page before it runs; does nothing outside YouTube.
//
// YouTube's own data is left untouched on purpose: when the ad list is removed from a video's
// data, YouTube's player waits about 5 seconds before starting *any* video. Instead:
// 1) banner / feed / search ads are hidden with CSS,
// 2) when a video ad starts it is muted, hidden and fast-forwarded to its end,
// 3) when YouTube shows its "Skip" button, White Tide clicks it for real (YouTube ignores
//    clicks made by page scripts) by asking the browser with a "yt-skip" message.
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

  // ---------- 2 + 3. skip ads ----------
  const skipSelectors = '.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button';
  const host = window.chrome && window.chrome.webview;
  let restore = null;  // { muted, rate } while an ad is being skipped
  let lastSkipAsk = 0;

  const tick = () => {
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
