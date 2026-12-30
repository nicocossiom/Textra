// Generated from editor-web/pages/preview.ts
let cachedBlocks = null;
function changePage(d) {
    let b = document.querySelector('base');
    if (!b) {
        for (const l of document.querySelectorAll('link[href]'))
            l.href = l.href;
        b = document.createElement('base');
        document.head.prepend(b);
    }
    b.href = d.b;
    const nav = document.getElementById('contents');
    if (nav && d.nav != null)
        nav.innerHTML = d.nav;
    document.querySelector('main').innerHTML = d.main;
    cachedBlocks = null;
    if (d.title)
        document.title = d.title;
    if (d.root != null)
        document.body.dataset['root'] = d.root;
    document.documentElement.classList.toggle('dark', d.dark);
    if (d.top) {
        const r = document.getElementById('results');
        if (r)
            r.hidden = true;
        document.body.classList.remove('with-contents');
        const c = scroller();
        c.scrollTop = 0;
        synchronizedTop = 0;
        scrollTo(0, 0);
        nav?.querySelector('a.current')?.scrollIntoView({ block: 'nearest' });
    }
    return true;
}
function goToLine(n) { const bs = blocksWithLine(); let low = 0, high = bs.length; while (low < high) {
    const mid = (low + high) >>> 1;
    if (+bs[mid].dataset['line'] <= n)
        low = mid + 1;
    else
        high = mid;
} const best = low > 0 ? bs[low - 1] : null; if (best)
    best.scrollIntoView({ block: 'center' }); }
// scrolling in step with the editor: the Markdown line at the top, with decimals (how much of the block has gone by)
let synchronizedTop, pending = 0;
function scroller() { const m = document.querySelector('main'); return m && getComputedStyle(m).overflowY !== 'visible' && m.scrollHeight > m.clientHeight ? m : document.scrollingElement; }
function topOf(c) { return c === document.scrollingElement ? 0 : c.getBoundingClientRect().top; }
function blocksWithLine() { return cachedBlocks ?? (cachedBlocks = [...document.querySelectorAll('main [data-line]')].filter(e => !e.parentElement.closest('[data-line]'))); }
function scrollToLine(x, top, bottom) {
    const c = scroller();
    const move = (offset) => {
        c.scrollTop = offset;
        synchronizedTop = c.scrollTop;
    };
    if (top) {
        move(0);
        return;
    }
    if (bottom) {
        move(c.scrollHeight);
        return;
    }
    const bs = blocksWithLine();
    if (!bs.length)
        return;
    let low = 0, high = bs.length;
    while (low < high) {
        const mid = (low + high) >>> 1;
        if (+bs[mid].dataset['line'] <= x)
            low = mid + 1;
        else
            high = mid;
    }
    const k = Math.max(0, low - 1);
    const block = bs[k];
    const l0 = +block.dataset['line'], l1 = k + 1 < bs.length ? +bs[k + 1].dataset['line'] : l0 + 1;
    const f = Math.max(0, Math.min(1, (x - l0) / Math.max(1, l1 - l0)));
    const r = block.getBoundingClientRect(), end = k + 1 < bs.length ? bs[k + 1].getBoundingClientRect().top : r.bottom;
    move(c.scrollTop + r.top + (end - r.top) * f - topOf(c) - 8);
}
function topLine() {
    const c = scroller(), t = topOf(c) + 8, bs = blocksWithLine();
    if (!bs.length)
        return 0;
    let low = 0, high = bs.length - 1;
    while (low < high) {
        const mid = (low + high) >>> 1;
        const end = mid + 1 < bs.length ? bs[mid + 1].getBoundingClientRect().top : bs[mid].getBoundingClientRect().bottom;
        if (end > t)
            high = mid;
        else
            low = mid + 1;
    }
    const block = bs[low];
    const r = block.getBoundingClientRect(), end = low + 1 < bs.length ? bs[low + 1].getBoundingClientRect().top : r.bottom;
    if (end > t) {
        const l0 = +block.dataset['line'], l1 = low + 1 < bs.length ? +bs[low + 1].dataset['line'] : l0 + 1;
        return l0 + (l1 - l0) * Math.max(0, Math.min(1, (t - r.top) / Math.max(1, end - r.top)));
    }
    return +bs[bs.length - 1].dataset['line'];
}
document.addEventListener('scroll', e => {
    const c = scroller();
    if (e.target !== c && !(c === document.scrollingElement && e.target === document))
        return;
    if (pending)
        return;
    pending = requestAnimationFrame(() => { pending = 0; if (c.scrollTop === synchronizedTop)
        return; synchronizedTop = undefined; post({ type: 'scroll', line: topLine(), top: c.scrollTop <= 0, bottom: c.scrollTop + c.clientHeight >= c.scrollHeight - 2 }); });
}, true);
function post(m) { const t = JSON.stringify(m); if (window.invokeCSharpAction)
    window.invokeCSharpAction(t);
else
    window.chrome?.webview?.postMessage(t); }
post({ type: 'ready' });
document.addEventListener('click', e => { if (!(e.target instanceof Element))
    return; const a = e.target.closest('a'); if (a) {
    const h = a.getAttribute('href');
    if (h && !h.startsWith('#')) {
        e.preventDefault();
        post({ type: 'open', target: h.replace(/\.html(?=#|$)/, '.md') });
    }
    return;
} const b = e.target.closest('[data-line]'); if (b && !String(getSelection()))
    post({ type: 'line', line: +b.dataset['line'] }); });
