// White Tide: "Add to White Tide" button on Microsoft Edge Add-ons and Chrome Web Store extension pages.
// The stores' own buttons only work inside Edge and Chrome. This button asks White Tide to install
// the extension; White Tide reads which extension from the page address itself and asks you first.
// Built without innerHTML or <style> tags so the stores' security rules don't block it.
(() => {
  if (window.top !== window || window.__whiteTideStore) return;
  const host = location.hostname;
  if (host !== 'microsoftedge.microsoft.com' && host !== 'chromewebstore.google.com' && host !== 'chrome.google.com') return;
  window.__whiteTideStore = true;

  const isDetail = () => /^\/(addons\/detail|detail|webstore\/detail)\/(.+\/)?[a-p]{32}\/?$/.test(location.pathname);
  let wrap, btn, note, busy = false;

  function build() {
    wrap = document.createElement('div');
    wrap.style.cssText = 'position:fixed;right:24px;bottom:24px;z-index:2147483647;';
    const root = wrap.attachShadow({ mode: 'closed' });
    const box = document.createElement('div');
    box.style.cssText =
      'display:flex;flex-direction:column;align-items:stretch;gap:6px;padding:12px;border-radius:14px;' +
      'background:#0f1722;border:1px solid rgba(255,255,255,.18);box-shadow:0 6px 24px rgba(0,0,0,.35);' +
      'font:13px "Segoe UI",system-ui,sans-serif;color:#dfe7f1;max-width:280px;';
    btn = document.createElement('button');
    btn.type = 'button';
    btn.style.cssText =
      'all:initial;box-sizing:border-box;text-align:center;cursor:pointer;padding:10px 18px;border-radius:10px;' +
      'background:#3fa8f4;color:#06121f;font:600 14px "Segoe UI",system-ui,sans-serif;';
    btn.textContent = 'Add to White Tide';
    btn.addEventListener('mouseenter', () => { if (!busy) btn.style.background = '#62b9f7'; });
    btn.addEventListener('mouseleave', () => { btn.style.background = busy ? '#6d7c8c' : '#3fa8f4'; });
    btn.addEventListener('click', e => {
      e.preventDefault(); e.stopPropagation();
      if (busy || !window.chrome?.webview) return;
      setBusy(true, 'Getting the extension...');
      window.chrome.webview.postMessage({ wt: 'store-install' });
    });
    note = document.createElement('div');
    note.style.cssText = 'all:initial;color:#9fb0c3;font:12px "Segoe UI",system-ui,sans-serif;white-space:normal;';
    note.textContent = "This store's own button only works in Edge or Chrome.";
    box.append(btn, note);
    root.appendChild(box);
  }

  function setBusy(b, text) {
    busy = b;
    btn.style.background = b ? '#6d7c8c' : '#3fa8f4';
    btn.style.cursor = b ? 'default' : 'pointer';
    if (text != null) note.textContent = text;
  }

  // White Tide reports back how the install went.
  window.chrome?.webview?.addEventListener('message', e => {
    const m = e.data;
    if (!m || m.wt !== 'store-install-status' || !btn) return;
    setBusy(false, m.text || '');
    if (m.done) btn.textContent = 'Added to White Tide';
  });

  function sync() {
    if (!document.documentElement) return;
    if (isDetail()) {
      if (!wrap) build();
      if (!wrap.isConnected) document.documentElement.appendChild(wrap);
    } else if (wrap?.isConnected) {
      wrap.remove();
      wrap = null; // a different extension's page gets a fresh button
    }
  }

  let last = '';
  setInterval(() => {
    if (location.pathname !== last) { if (wrap) { wrap.remove(); wrap = null; } last = location.pathname; }
    sync();
  }, 700);
})();
