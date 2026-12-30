// Generated from editor-web/pages/help.ts
// Search without a server over window.SEARCH_INDEX (resources/search-index.js).
(() => {
    const field = document.getElementById('search');
    const results = document.getElementById('results');
    // read every time: the preview changes page without reloading
    const root = () => document.body.dataset['root'] || '';
    const plain = (s) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const index = (window.SEARCH_INDEX || []).map((e) => ({ ...e, pt: plain(e.t), pc: plain(e.c) }));
    field.addEventListener('input', () => {
        const words = plain(field.value).split(/\s+/).filter(Boolean);
        results.replaceChildren();
        results.hidden = !words.length;
        if (!words.length)
            return;
        const found = index
            .filter((e) => words.every((p) => e.pt.includes(p) || e.pc.includes(p)))
            .sort((a, b) => words.filter((p) => b.pt.includes(p)).length - words.filter((p) => a.pt.includes(p)).length)
            .slice(0, 20);
        for (const e of found) {
            const a = document.createElement('a');
            a.href = root() + e.u;
            a.textContent = e.t;
            const i = Math.max(0, e.pc.indexOf(words[0]) - 40);
            const s = document.createElement('small');
            s.textContent = '…' + e.c.slice(i, i + 110) + '…';
            a.append(s);
            const li = document.createElement('li');
            li.append(a);
            results.append(li);
        }
        // the words come in the manual's language, from the page
        if (!found.length)
            results.append(Object.assign(document.createElement('li'), { textContent: results.dataset['noResults'] || '' }));
    });
    // results close with Escape and on a click outside; they come back on entering the field
    const closeResults = () => { results.hidden = true; };
    field.addEventListener('focus', () => { if (field.value.trim())
        field.dispatchEvent(new Event('input')); });
    field.addEventListener('keydown', (e) => { if (e.key === 'Escape') {
        e.preventDefault();
        if (results.hidden) {
            field.value = '';
            field.blur();
        }
        closeResults();
    } });
    // contents in narrow windows: opens over the text and closes with Escape or on a click outside
    const button = document.getElementById('open-contents');
    const nav = document.getElementById('contents');
    const contentsOpen = (open) => {
        document.body.classList.toggle('with-contents', open);
        button?.setAttribute('aria-expanded', String(open));
        if (open)
            nav?.querySelector('a.current')?.scrollIntoView({ block: 'nearest' });
    };
    button?.addEventListener('click', () => contentsOpen(!document.body.classList.contains('with-contents')));
    document.addEventListener('keydown', (e) => {
        if (e.key !== 'Escape')
            return;
        if (!results.hidden)
            closeResults();
        else
            contentsOpen(false);
    });
    document.addEventListener('pointerdown', (e) => {
        if (!(e.target instanceof Node))
            return;
        if (!results.hidden && !results.contains(e.target) && e.target !== field)
            closeResults();
        if (document.body.classList.contains('with-contents') && !nav?.contains(e.target) && !button?.contains(e.target))
            contentsOpen(false);
    });
    document.querySelector('nav a.current')?.scrollIntoView({ block: 'nearest' });
})();
// Light or dark: the reader's choice, kept for the next pages; until they choose, the one Windows uses.
(() => {
    const button = document.getElementById('theme');
    button?.addEventListener('click', () => {
        const dark = document.documentElement.classList.toggle('dark');
        try {
            localStorage.setItem('textra-help-theme', dark ? 'dark' : 'light');
        }
        catch { }
    });
    matchMedia('(prefers-color-scheme: dark)').addEventListener('change', (e) => {
        let chosen = null;
        try {
            chosen = localStorage.getItem('textra-help-theme');
        }
        catch { }
        if (button && !chosen)
            document.documentElement.classList.toggle('dark', e.matches);
    });
})();
