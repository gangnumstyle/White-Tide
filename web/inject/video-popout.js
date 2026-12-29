// White Tide: "Pop out" button on videos, like Edge's picture-in-picture button.
// Point at any video and a small button appears at the top center. Clicking it pops the
// video into its own always-on-top window and turns its sound on, e.g. Twitch's small muted
// stream preview during an ad. Clicking it again (or closing the little window) brings it back.
// Built without innerHTML or <style> tags so sites with strict security rules (Twitch, YouTube)
// still show it.
(() => {
  // Remember every video/audio player the page starts, including ones never put on the page
  // (e.g. `new Audio()`), so the browser can tell a quiet moment from the sound having stopped
  // and keep the tab's speaker icon showing (BrowserTab.MediaPlayingScript reads this).
  if (!window.__wtMedia && window.HTMLMediaElement && window.WeakRef) {
    const refs = new Set(), known = new WeakSet();
    Object.defineProperty(window, '__wtMedia', { value: refs });
    const play = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function () {
      if (!known.has(this)) {
        known.add(this);
        if (refs.size > 64) for (const r of refs) if (!r.deref()) refs.delete(r);
        refs.add(new WeakRef(this));
      }
      return play.apply(this, arguments);
    };
  }

  if (window.__whiteTidePopout || !document.pictureInPictureEnabled) return;
  window.__whiteTidePopout = true;

  const MIN_W = 120, MIN_H = 68;
  let host, btn, label, current = null, raf = 0, lastX = -1, lastY = -1, overBtn = false;

  function build() {
    host = document.createElement('div');
    host.style.cssText = 'position:fixed;left:0;top:0;width:0;height:0;z-index:2147483647;';
    const root = host.attachShadow({ mode: 'closed' });
    btn = document.createElement('button');
    btn.type = 'button';
    btn.title = 'Pop out video (picture in picture)';
    btn.style.cssText =
      'all:initial;position:fixed;display:none;align-items:center;gap:6px;box-sizing:border-box;' +
      'height:28px;padding:0 10px 0 8px;border-radius:14px;cursor:pointer;' +
      'background:rgba(16,22,30,.82);color:#fff;border:1px solid rgba(255,255,255,.25);' +
      'font:600 12px "Segoe UI",system-ui,sans-serif;box-shadow:0 2px 8px rgba(0,0,0,.4);';
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('width', '16'); svg.setAttribute('height', '16');
    svg.style.cssText = 'fill:none;stroke:#fff;stroke-width:2;stroke-linecap:round;stroke-linejoin:round;';
    for (const d of ['M3 6.5A2.5 2.5 0 0 1 5.5 4h13A2.5 2.5 0 0 1 21 6.5v4', 'M3 6.5v10A2.5 2.5 0 0 0 5.5 19H10']) {
      const p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
      p.setAttribute('d', d); svg.appendChild(p);
    }
    const r = document.createElementNS('http://www.w3.org/2000/svg', 'rect');
    for (const [k, v] of [['x', '13'], ['y', '13'], ['width', '8'], ['height', '6'], ['rx', '1.2']]) r.setAttribute(k, v);
    r.style.fill = '#fff';
    svg.appendChild(r);
    label = document.createElement('span');
    label.style.cssText = 'all:initial;color:#fff;font:600 12px "Segoe UI",system-ui,sans-serif;';
    btn.append(svg, label);
    btn.addEventListener('mouseenter', () => { overBtn = true; btn.style.background = 'rgba(40,52,68,.95)'; });
    btn.addEventListener('mouseleave', () => { overBtn = false; btn.style.background = 'rgba(16,22,30,.82)'; });
    // Keep the page (e.g. the video player) from reacting to clicks on the button.
    for (const t of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'dblclick'])
      btn.addEventListener(t, e => e.stopPropagation());
    btn.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); if (current) toggle(current); });
    root.appendChild(btn);
    place();
  }

  // Inside full screen only the full-screen element is drawn, so the button has to live there.
  function place() {
    const parent = document.fullscreenElement || document.documentElement;
    if (parent && host.parentNode !== parent) parent.appendChild(host);
  }

  function usable(v) {
    const r = v.getBoundingClientRect();
    return r.width >= MIN_W && r.height >= MIN_H && v.readyState > 0 &&
      getComputedStyle(v).visibility !== 'hidden' ? r : null;
  }

  // The smallest video under the pointer wins, so Twitch's preview beats the ad playing behind it.
  function videoAt(x, y) {
    let best = null, bestArea = Infinity, bestRect = null;
    for (const v of document.querySelectorAll('video')) {
      const r = usable(v);
      if (!r || x < r.left || x > r.right || y < r.top || y > r.bottom) continue;
      const a = r.width * r.height;
      if (a < bestArea) { best = v; bestArea = a; bestRect = r; }
    }
    return best ? [best, bestRect] : null;
  }

  function show(v, r) {
    current = v;
    label.textContent = document.pictureInPictureElement === v ? 'Back to tab' : 'Pop out';
    btn.style.display = 'inline-flex';
    // Top center: players keep their close (X) and menu buttons in the top corners, so the button
    // must not sit there (it used to cover the X on Twitch's mini player).
    const w = btn.offsetWidth || 90;
    btn.style.left = Math.round(r.left + (r.width - w) / 2) + 'px';
    btn.style.top = (r.top + 8) + 'px';
  }

  function hide() { if (!overBtn) { btn.style.display = 'none'; current = null; } }

  function update() {
    raf = 0;
    if (overBtn) return;
    const hit = videoAt(lastX, lastY);
    if (hit) show(hit[0], hit[1]); else hide();
  }

  async function toggle(v) {
    try {
      if (document.pictureInPictureElement === v) { await document.exitPictureInPicture(); return; }
      v.disablePictureInPicture = false;
      v.removeAttribute('disablepictureinpicture');
      // Turn the sound on: popping a muted preview out is how you watch it while an ad plays.
      v.muted = false;
      if (v.volume === 0) v.volume = 1;
      // Some players mute their preview again right away; undo that for a few seconds.
      const until = Date.now() + 4000;
      const keep = () => { if (Date.now() < until && v.muted && document.pictureInPictureElement === v) v.muted = false; };
      v.addEventListener('volumechange', keep);
      setTimeout(() => v.removeEventListener('volumechange', keep), 4500);
      await v.requestPictureInPicture();
      if (v.paused) v.play().catch(() => {});
    } catch (e) {
      label.textContent = "Can't pop out";
    }
    if (current === v) label.textContent = document.pictureInPictureElement === v ? 'Back to tab' : 'Pop out';
  }

  function init() {
    if (!document.documentElement) return;
    build();
    document.addEventListener('mousemove', e => {
      lastX = e.clientX; lastY = e.clientY;
      if (!raf) raf = requestAnimationFrame(update);
    }, { capture: true, passive: true });
    document.documentElement.addEventListener('mouseleave', () => { overBtn = false; hide(); });
    window.addEventListener('scroll', () => { if (current) update(); }, { capture: true, passive: true });
    document.addEventListener('fullscreenchange', () => { place(); hide(); });
    document.addEventListener('enterpictureinpicture', () => { if (current) update(); }, true);
    document.addEventListener('leavepictureinpicture', () => { if (current) update(); }, true);
  }

  if (document.documentElement) init();
  else document.addEventListener('readystatechange', init, { once: true });
})();
