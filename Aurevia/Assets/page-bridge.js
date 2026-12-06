// Aurevia page bridge: injected into every page after it loads (BrowserWindow.Features.cs).
// Talks to the browser through __aureviaBridge.post (CefGlue JS bridge).
(() => {
  if (window.__aurBridge) return 1;
  window.__aurBridge = 1;
  const send = (o) => {
    try {
      const msg = JSON.stringify(o);
      if (window.__aureviaBridge && typeof window.__aureviaBridge.post === 'function') window.__aureviaBridge.post(msg);
      else if (typeof invokeCSharpAction === 'function') invokeCSharpAction(msg);
    } catch (e) { /* bridge not available on this page */ }
  };

  // ---- video pop-out: a GX-style button appears over videos while the mouse is on them
  let btn = null, hideTimer = 0, current = null, lastMove = 0;
  const videoAt = (x, y) => [...document.querySelectorAll('video')].find((v) => {
    const r = v.getBoundingClientRect();
    return r.width >= 240 && r.height >= 135 && x >= r.left && x <= r.right && y >= r.top && y <= r.bottom;
  });
  const makeButton = () => {
    btn = document.createElement('div');
    btn.textContent = '⧉  Pop out';
    btn.style.cssText = 'position:fixed;z-index:2147483646;padding:6px 10px;border-radius:6px;background:rgba(20,20,24,.88);' +
      'color:#FFC94A;border:1px solid #FFC94A;font:600 12px system-ui,sans-serif;cursor:pointer;user-select:none;display:none';
    btn.addEventListener('click', (e) => {
      e.preventDefault(); e.stopPropagation();
      if (current) current.setAttribute('data-aur-pop', '1');
      btn.style.display = 'none';
      send({ t: 'popout' });
    }, true);
    document.documentElement.appendChild(btn);
  };
  document.addEventListener('mousemove', (e) => {
    const now = Date.now();
    if (now - lastMove < 120 || window.__aurPop) return;
    lastMove = now;
    const v = videoAt(e.clientX, e.clientY);
    if (!v) return;
    if (!btn) makeButton();
    current = v;
    const r = v.getBoundingClientRect();
    btn.style.top = Math.max(r.top, 0) + 12 + 'px';
    btn.style.left = Math.min(r.right, innerWidth) - 104 + 'px';
    btn.style.display = 'block';
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => { if (btn) btn.style.display = 'none'; }, 2500);
  }, { passive: true });

  // Called by the browser after it moved this page into the pop-out window: the video fills the view, the rest is hidden.
  window.__aurPopOut = () => {
    const vids = [...document.querySelectorAll('video')];
    const v = document.querySelector('video[data-aur-pop]') ||
      vids.sort((a, b) => (b.paused ? 0 : 1) - (a.paused ? 0 : 1) || b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];
    if (!v) return 'none';
    const playing = !v.paused;
    window.__aurPop = { v, parent: v.parentNode, next: v.nextSibling, style: v.getAttribute('style'), controls: v.controls };
    const st = document.createElement('style');
    st.id = '__aur_pop_style';
    st.textContent = 'html,body{overflow:hidden!important;background:#000!important}body>*:not(#__aur_pop_box){visibility:hidden!important}';
    const box = document.createElement('div');
    box.id = '__aur_pop_box';
    box.style.cssText = 'position:fixed;inset:0;z-index:2147483647;background:#000;visibility:visible';
    (document.head || document.documentElement).appendChild(st);
    document.body.appendChild(box);
    box.appendChild(v);
    v.setAttribute('style', 'width:100%!important;height:100%!important;object-fit:contain!important;position:static!important;' +
      'transform:none!important;max-width:none!important;max-height:none!important;visibility:visible!important');
    v.controls = true;
    if (playing) v.play().catch(() => {});
    return 'ok';
  };

  // Puts the video back where it was when the pop-out window closes.
  window.__aurPopIn = () => {
    const p = window.__aurPop;
    if (!p) return 0;
    const playing = !p.v.paused;
    if (p.parent) { if (p.next && p.next.parentNode === p.parent) p.parent.insertBefore(p.v, p.next); else p.parent.appendChild(p.v); }
    if (p.style === null) p.v.removeAttribute('style'); else p.v.setAttribute('style', p.style);
    p.v.controls = p.controls;
    p.v.removeAttribute('data-aur-pop');
    document.getElementById('__aur_pop_style')?.remove();
    document.getElementById('__aur_pop_box')?.remove();
    window.__aurPop = null;
    if (playing) p.v.play().catch(() => {});
    return 1;
  };
  return 1;
})()
