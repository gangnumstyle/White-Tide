// White Tide: translate web pages into your language.
// Tells White Tide which language the page says it's in (from its lang attribute, or a guess from the
// writing system: Japanese, Cyrillic, Arabic...). Nothing leaves your computer until a page is
// translated: then White Tide sends the page's text to Google Translate in batches, starting with
// what's on screen and continuing as you scroll, and puts the translations into the page's own text
// (links, buttons and sign-ins keep working). "Show original" puts every piece back.
// Built without innerHTML or <style> tags so sites' security rules don't block it.
(() => {
  if (window.top !== window || window.__whiteTideTranslate) return;
  if (location.protocol !== 'http:' && location.protocol !== 'https:') return;
  window.__whiteTideTranslate = true;
  // In tabs a page opened (window.open) the link to White Tide appears a little after this script
  // first runs, so connect once the page has loaded (nothing happens before then anyway).
  let wv = null;
  const post = m => { try { wv?.postMessage(m); } catch { } };

  // ---------- what language is the page in ----------
  const SKIP = new Set(['SCRIPT', 'STYLE', 'NOSCRIPT', 'TEXTAREA', 'CODE', 'PRE', 'KBD', 'SAMP', 'VAR',
    'SVG', 'MATH', 'TEMPLATE', 'IFRAME', 'CANVAS', 'HEAD', 'TITLE']);
  const LETTER = /\p{L}/u;

  function skipped(el) {
    for (let e = el; e && e !== document.body; e = e.parentElement) {
      if (SKIP.has(e.tagName) || e.isContentEditable) return true;
      if (e.getAttribute('translate') === 'no' || e.classList?.contains('notranslate')) return true;
    }
    return !el;
  }

  function sampleText(max) {
    if (!document.body) return '';
    let out = '';
    const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n = w.nextNode(); n && out.length < max; n = w.nextNode()) {
      const p = n.parentElement;
      if (!p || SKIP.has(p.tagName)) continue;
      const t = n.data.trim();
      if (t.length > 1 && LETTER.test(t)) out += t + ' ';
    }
    return out.slice(0, max);
  }

  // The writing system most of the page's letters use.
  function writingSystem(text) {
    const count = re => (text.match(re) || []).length;
    const letters = count(/\p{L}/gu) || 1;
    const kana = count(/[\u3040-\u30ff]/g), hangul = count(/[\uac00-\ud7af\u1100-\u11ff]/g);
    const han = count(/[\u4e00-\u9fff]/g), cyr = count(/[\u0400-\u04ff]/g), arabic = count(/[\u0600-\u06ff]/g);
    const hebrew = count(/[\u0590-\u05ff]/g), thai = count(/[\u0e00-\u0e7f]/g), greek = count(/[\u0370-\u03ff]/g);
    const deva = count(/[\u0900-\u097f]/g), latin = count(/[A-Za-z\u00c0-\u024f]/g);
    if (kana > letters * 0.05) return 'ja';
    const best = [['ko', hangul], ['zh', han], ['cyrillic', cyr], ['arabic', arabic], ['he', hebrew], ['th', thai],
      ['el', greek], ['devanagari', deva], ['latin', latin]].sort((a, b) => b[1] - a[1])[0];
    return best[1] > letters * 0.4 ? best[0] : '';
  }

  function declaredLang() {
    const l = document.documentElement.getAttribute('lang') || document.documentElement.getAttribute('xml:lang') ||
      document.querySelector('meta[http-equiv="content-language" i]')?.getAttribute('content') || '';
    return l.split(',')[0].trim();
  }

  function reportPage() {
    if (!document.body) return;
    post({ wt: 'tr-page', lang: declaredLang(), script: writingSystem(sampleText(1500)) });
  }

  // ---------- talking to White Tide ----------
  let seq = 0;
  const waiting = new Map();
  function ask(from, to, texts, format) {
    return new Promise((resolve, reject) => {
      const id = ++seq;
      waiting.set(id, { resolve, reject });
      post({ wt: 'tr-req', id, from, to, texts, format: format || 'text' });
      setTimeout(() => { if (waiting.delete(id)) reject(new Error('no answer')); }, 40000);
    });
  }

  const onMessage = e => {
    const m = e.data;
    if (!m || typeof m.wt !== 'string') return;
    if (m.wt === 'tr-res') {
      const w = waiting.get(m.id);
      if (!w) return;
      waiting.delete(m.id);
      if (m.error) w.reject(new Error(m.error)); else w.resolve(m);
    } else if (m.wt === 'tr-cmd') {
      if (m.action === 'offer') offer(m);
      else if (m.action === 'translate') start(m);
      else if (m.action === 'restore') restore(true);
      else if (m.action === 'same') bubble.note('This page is already in ' + m.toName + '.', 3500);
    }
  };

  // ---------- translating ----------
  // Text goes to Google a paragraph at a time, each piece of text in it marked <a i=N>...</a>, so
  // Google sees whole sentences and says which words belong to which piece (a link's words stay
  // in the link). Pieces are the page's own text nodes: only their text changes.
  const INLINE = new Set(['A', 'ABBR', 'B', 'BDI', 'BDO', 'BIG', 'CITE', 'DATA', 'DEL', 'DFN', 'EM', 'FONT', 'I', 'INS',
    'LABEL', 'MARK', 'NOBR', 'Q', 'S', 'SMALL', 'SPAN', 'STRONG', 'SUB', 'SUP', 'TIME', 'TT', 'U']);
  let active = false, from = '', to = '', names = {}, runId = 0, failed = false;
  const original = new Map();    // text node -> its original text
  const written = new WeakMap();  // text node -> the translation we put there
  const waitingNodes = new Set(); // text nodes waiting to be translated
  let queue = [];                 // paragraphs (lists of text nodes) ready to send
  const textsOf = new Map();      // paragraph element -> its waiting text nodes, until it scrolls near the screen
  let io = null, mo = null, inFlight = 0, pumpTimer = 0, mutTimer = 0;
  const pendingRoots = new Set();

  const srcOf = n => original.has(n) ? original.get(n) : n.data;
  const esc = t => t.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  const ENT = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: '\u00a0' };
  const decode = t => t.replace(/<[^>]*>/g, '').replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e) =>
    e[0] !== '#' ? (ENT[e.toLowerCase()] ?? m) : String.fromCodePoint(e[1] === 'x' || e[1] === 'X' ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10)));

  function paragraphOf(el) {
    let e = el;
    while (INLINE.has(e.tagName) && e.parentElement && e.parentElement !== document.documentElement) e = e.parentElement;
    return e;
  }

  function track(node) {
    if (original.has(node) || waitingNodes.has(node)) return;
    const t = node.data;
    if (t.trim().length < 2 || t.length > 9000 || !LETTER.test(t)) return; // giant blocks: over Google's limit
    const p = node.parentElement;
    if (p?.tagName === 'TITLE') { waitingNodes.add(node); queue.push([node]); return; } // the tab's title
    if (!p || skipped(p)) return;
    const para = paragraphOf(p);
    let list = textsOf.get(para);
    if (!list) { list = []; textsOf.set(para, list); io.observe(para); }
    list.push(node);
    waitingNodes.add(node);
  }

  function collect(root) {
    if (!root) return;
    if (root.nodeType === Node.TEXT_NODE) { track(root); return; }
    if (root.nodeType !== Node.ELEMENT_NODE && root.nodeType !== Node.DOCUMENT_FRAGMENT_NODE) return;
    if (root.nodeType === Node.ELEMENT_NODE && SKIP.has(root.tagName)) return;
    const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let n = w.nextNode(); n; n = w.nextNode()) track(n);
  }

  // A paragraph's text nodes, cut into pieces Google takes in one go.
  function enqueue(nodes) {
    let cur = [], chars = 0;
    for (const n of nodes) {
      const len = srcOf(n).length;
      if (cur.length && (cur.length >= 40 || chars + len > 4000)) { queue.push(cur); cur = []; chars = 0; }
      cur.push(n);
      chars += len;
    }
    if (cur.length) queue.push(cur);
  }

  function schedulePump() {
    if (!pumpTimer) pumpTimer = setTimeout(() => { pumpTimer = 0; pump(); }, 30);
  }

  function pump() {
    if (!active) return;
    while (inFlight < 3 && queue.length) {
      const batch = [];
      let chars = 0;
      while (queue.length) {
        const seg = queue[0].filter(n => n.isConnected);
        const len = seg.reduce((a, n) => a + srcOf(n).length, 0);
        if (batch.length && (batch.length >= 25 || chars + len > 6000)) break;
        queue.shift();
        if (seg.length) { batch.push(seg); chars += len; }
      }
      if (batch.length) send(batch);
    }
    bubble.progress(inFlight > 0 || queue.length > 0);
  }

  function send(segs) {
    const my = runId;
    const texts = segs.map(seg => seg.map((n, i) => `<a i=${i}>${esc(srcOf(n))}</a>`).join(''));
    inFlight++;
    ask(from, to, texts, 'html').then(res => {
      if (my !== runId) return;
      segs.forEach((seg, k) => {
        const html = res.texts?.[k];
        if (typeof html === 'string') apply(seg, html);
        seg.forEach(n => waitingNodes.delete(n));
      });
    }, err => {
      if (my !== runId) return;
      queue.unshift(...segs); // try them again
      if (!failed) { failed = true; bubble.error(err.message); }
    }).finally(() => {
      if (my !== runId) return;
      inFlight--;
      if (!failed) schedulePump(); else bubble.progress(false);
    });
  }

  // Puts Google's answer for one paragraph back into its text nodes.
  function apply(seg, html) {
    const src = seg.map(srcOf);
    const out = new Array(seg.length).fill(null);
    const re = /<a\s+i\s*=\s*"?(\d+)"?\s*>([\s\S]*?)<\/a>/gi;
    let m, last = 0, prev = -1;
    const gap = (text, next) => {
      const words = decode(text).replace(/\s+/g, ' ').trim();
      const ws = /\s/.test(text) || words.length > 0;
      if (words) {
        if (prev >= 0) out[prev] += ' ' + words;
        else if (next >= 0) out[next] = words + ' ' + (out[next] ?? '');
      }
      if (prev < 0 || next < 0 || !ws) return;
      // Google puts a space between every pair of pieces. Each piece keeps the spaces it had (below);
      // add one only where the translation needs it.
      if (next !== prev + 1) { if (!/\s$/.test(out[prev])) out[prev] += ' '; return; } // reordered
      if (/['’]$/.test(src[prev]) && /[\p{L}\p{N}]$/u.test(out[prev])) out[prev] += ' '; // "d'" + "Europe" → "of" + "Europe"
      // "<button>Done</button>, to check" can come back without its comma: keep the words apart.
      else if (/^\p{P}\s/u.test(src[next]) && /^[\p{L}\p{N}]/u.test(out[next] || '')) pendingLead[next] = true;
    };
    const pendingLead = [];
    while ((m = re.exec(html))) {
      const i = +m[1];
      const text = decode(m[2]).replace(/\s+/g, ' ').trim();
      if (!(i >= 0 && i < seg.length)) { last = re.lastIndex; continue; }
      if (out[i] !== null) {
        // Google split a piece and moved part of it ("<2>country.</2> <3>The Kremlin</3> <2>is located here</2>"):
        // keep the reading order by adding those words to the piece before them.
        const words = decode(html.slice(last, m.index)).replace(/\s+/g, ' ').trim();
        if (prev >= 0) out[prev] = (out[prev] + ' ' + words + ' ' + text).replace(/\s+/g, ' ').trimStart();
        last = re.lastIndex;
        continue;
      }
      const before = html.slice(last, m.index);
      out[i] = text;
      gap(before, i);
      prev = i;
      last = re.lastIndex;
    }
    if (prev < 0) return; // nothing usable came back
    gap(html.slice(last), -1);
    seg.forEach((n, i) => {
      if (out[i] === null || !n.isConnected) return; // Google dropped this piece: leave it as it was
      const s = src[i];
      if (!original.has(n)) { if (n.data !== s) return; }
      else if (n.data !== written.get(n)) return; // the page changed it meanwhile
      let t = out[i];
      if (/^\s/.test(s) && !/^\s/.test(t)) t = s.match(/^\s+/)[0] + t;
      else if (pendingLead[i] && !/^\s/.test(t)) t = ' ' + t;
      if (/\s$/.test(s) && !/\s$/.test(t)) t += s.match(/\s+$/)[0];
      if (!original.has(n)) original.set(n, s);
      written.set(n, t);
      if (n.data !== t) n.data = t;
    });
  }

  function onMutations(list) {
    for (const m of list) {
      if (m.type === 'characterData') {
        const n = m.target;
        if (written.get(n) === n.data) continue; // our own change
        if (original.has(n)) { original.delete(n); written.delete(n); }
        waitingNodes.delete(n);
        pendingRoots.add(n);
      } else for (const a of m.addedNodes) pendingRoots.add(a);
    }
    if (!mutTimer) mutTimer = setTimeout(() => {
      mutTimer = 0;
      if (!active) { pendingRoots.clear(); return; }
      for (const r of pendingRoots) if (r.isConnected) collect(r);
      pendingRoots.clear();
      schedulePump();
    }, 250);
  }

  async function start(m) {
    if (active && from === m.from && to === m.to) return;
    if (active) restore(false);
    to = m.to; names = { from: m.fromName || '', to: m.toName || '' };
    from = m.from || '';
    active = true; failed = false;
    const my = ++runId;
    bubble.translating(names, !!m.auto);
    if (!from) {
      // The page doesn't say: ask Google which language one longer sample is in.
      try {
        const res = await ask('auto', to, [sampleText(1200) || document.title], 'text');
        if (my !== runId) return;
        from = res.lang || '';
        names.from = res.langName || '';
      } catch (e) { if (my === runId) { active = false; bubble.error(e.message); } return; }
      if (!from || from === to || from.split('-')[0] === to.split('-')[0]) {
        active = false;
        bubble.note('This page is already in ' + names.to + '.', 3500);
        post({ wt: 'tr-state', on: false, from, to, same: true });
        return;
      }
    }
    post({ wt: 'tr-state', on: true, from, to });
    io = new IntersectionObserver(entries => {
      for (const en of entries) {
        if (!en.isIntersecting) continue;
        io.unobserve(en.target);
        const list = textsOf.get(en.target);
        textsOf.delete(en.target);
        if (list) enqueue(list);
      }
      schedulePump();
    }, { rootMargin: '100% 0px 100% 0px' });
    mo = new MutationObserver(onMutations);
    mo.observe(document.documentElement, { childList: true, subtree: true, characterData: true });
    const title = document.querySelector('title');
    if (title?.firstChild) track(title.firstChild);
    collect(document.body);
    setTimeout(pump, 200); // by then the observer has said what's on screen (it calls pump itself too)
  }

  function restore(tell) {
    runId++;
    active = false;
    io?.disconnect(); mo?.disconnect(); io = mo = null;
    clearTimeout(pumpTimer); clearTimeout(mutTimer); pumpTimer = mutTimer = 0;
    for (const [n, src] of original) if (n.isConnected && n.data === written.get(n)) n.data = src;
    original.clear(); waitingNodes.clear(); queue = []; textsOf.clear(); pendingRoots.clear();
    inFlight = 0;
    bubble.hide();
    if (tell) post({ wt: 'tr-state', on: false, from, to });
  }

  // ---------- the bubble (top right of the page) ----------
  let lastOffer = null;
  function offer(m) {
    if (active) return;
    lastOffer = m;
    bubble.offer(m);
  }

  const bubble = (() => {
    let host, box, text, sub, actions, hideTimer = 0, hovering = false;
    const FONT = '"Segoe UI",system-ui,sans-serif';
    function build() {
      host = document.createElement('div');
      host.style.cssText = 'all:initial;position:fixed;top:12px;right:16px;z-index:2147483647;';
      const root = host.attachShadow({ mode: 'closed' });
      box = document.createElement('div');
      box.style.cssText =
        'display:flex;flex-direction:column;gap:8px;padding:12px 14px;border-radius:12px;min-width:250px;max-width:340px;' +
        'background:#0f1722;border:1px solid rgba(255,255,255,.18);box-shadow:0 6px 24px rgba(0,0,0,.35);' +
        `font:13px ${FONT};color:#dfe7f1;box-sizing:border-box;`;
      const top = document.createElement('div');
      top.style.cssText = 'display:flex;align-items:flex-start;gap:10px;';
      const icon = document.createElement('div');
      icon.textContent = '文A';
      icon.style.cssText = `all:initial;flex:none;font:600 12px ${FONT};color:#06121f;background:#3fa8f4;border-radius:6px;padding:3px 5px;margin-top:1px;`;
      const words = document.createElement('div');
      words.style.cssText = 'all:initial;flex:1;display:flex;flex-direction:column;gap:2px;';
      text = document.createElement('div');
      text.style.cssText = `all:initial;font:600 13.5px ${FONT};color:#eef4fa;white-space:normal;`;
      sub = document.createElement('div');
      sub.style.cssText = `all:initial;font:12px ${FONT};color:#9fb0c3;white-space:normal;`;
      words.append(text, sub);
      const close = document.createElement('button');
      close.type = 'button';
      close.textContent = '✕';
      close.title = 'Close';
      close.style.cssText = `all:initial;cursor:pointer;flex:none;color:#9fb0c3;font:13px ${FONT};padding:0 2px;line-height:18px;`;
      close.addEventListener('click', e => { e.stopPropagation(); hide(); });
      top.append(icon, words, close);
      actions = document.createElement('div');
      actions.style.cssText = 'all:initial;display:flex;flex-wrap:wrap;gap:6px;';
      box.append(top, actions);
      root.appendChild(box);
      host.addEventListener('mouseenter', () => { hovering = true; clearTimeout(hideTimer); });
      host.addEventListener('mouseleave', () => { hovering = false; });
    }
    function button(label, primary, onClick) {
      const b = document.createElement('button');
      b.type = 'button';
      b.textContent = label;
      const bg = primary ? '#3fa8f4' : 'rgba(255,255,255,.08)', hover = primary ? '#62b9f7' : 'rgba(255,255,255,.16)';
      b.style.cssText = `all:initial;box-sizing:border-box;cursor:pointer;padding:6px 12px;border-radius:8px;background:${bg};` +
        `color:${primary ? '#06121f' : '#dfe7f1'};font:${primary ? 600 : 400} 12.5px ${FONT};`;
      b.addEventListener('mouseenter', () => { b.style.background = hover; });
      b.addEventListener('mouseleave', () => { b.style.background = bg; });
      b.addEventListener('click', e => { e.preventDefault(); e.stopPropagation(); onClick(); });
      return b;
    }
    function show(title, subtitle, buttons, autoHideMs) {
      if (!document.documentElement) return;
      if (!host) build();
      text.textContent = title;
      sub.textContent = subtitle || '';
      sub.style.display = subtitle ? '' : 'none';
      actions.replaceChildren(...buttons);
      actions.style.display = buttons.length ? 'flex' : 'none';
      if (!host.isConnected) document.documentElement.appendChild(host);
      clearTimeout(hideTimer);
      if (autoHideMs) {
        const tick = () => { if (hovering) hideTimer = setTimeout(tick, 1500); else hide(); };
        hideTimer = setTimeout(tick, autoHideMs);
      }
    }
    function hide() { clearTimeout(hideTimer); host?.remove(); }
    let mode = '';
    return {
      hide,
      offer(m) {
        mode = 'offer';
        const fromName = m.fromName || 'another language';
        show('Translate this page?', m.fromName ? `${m.fromName} → ${m.toName}` : `Into ${m.toName}`, [
          button('Translate', true, () => start(m)),
          ...(m.from ? [button('Always translate ' + fromName, false, () => { post({ wt: 'tr-choice', choice: 'always', lang: m.from }); start({ ...m, auto: true }); })] : []),
          ...(m.from ? [button('Never translate ' + fromName, false, () => { post({ wt: 'tr-choice', choice: 'never', lang: m.from }); hide(); })] : []),
        ], 0);
      },
      translating(n, auto) {
        mode = 'working';
        show('Translating…', n.from ? `${n.from} → ${n.to}` : `Into ${n.to}`, [button('Show original', false, () => restore(true))], 0);
      },
      progress(busy) {
        if (mode !== 'working' || busy || failed) return;
        mode = 'done';
        show(`Translated into ${names.to}`, names.from ? `From ${names.from}` : '',
          [button('Show original', false, () => restore(true))], 5000);
      },
      error(msg) {
        mode = 'error';
        show("Couldn't translate this page", msg || '', [
          button('Try again', true, () => { failed = false; mode = 'working'; show('Translating…', '', [], 0); if (active) schedulePump(); else if (lastOffer) start(lastOffer); }),
          button('Show original', false, () => restore(true)),
        ], 0);
      },
      note(msg, ms) { mode = 'note'; show(msg, '', [], ms); },
    };
  })();

  // ---------- go ----------
  const go = () => setTimeout(() => {
    wv = window.chrome?.webview;
    if (!wv) return;
    wv.addEventListener('message', onMessage);
    reportPage();
  }, 400);
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', go, { once: true });
  else go();
})();
