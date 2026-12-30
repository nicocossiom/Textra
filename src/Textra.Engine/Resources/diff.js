// Generated from editor-web/pages/diff.ts
(() => {
    const native = location.hash === '#studio';
    function send(state) {
        if (!native)
            return;
        const request = Number(new URLSearchParams(location.search).get('request'));
        const message = JSON.stringify({ type: 'diffState', request, ...state });
        if (window.invokeCSharpAction)
            window.invokeCSharpAction(message);
        else
            window.chrome?.webview?.postMessage(message);
    }
    const toolbar = document.getElementById('diff-bar');
    if (!toolbar) {
        send({ items: [], count: '' });
        return;
    }
    const words = JSON.parse(document.getElementById("diff-words").textContent);
    const fill = (t, ...a) => t.replace(/\{(\d+)\}/g, (_, n) => String(a[+n]));
    const bar = toolbar;
    const $ = (id) => bar.querySelector('#' + id);
    // The exported HTML also works on its own. Textra supplies the surrounding toolbar.
    if (native)
        bar.remove();
    function report() {
        if (!native)
            return;
        const items = [...bar.querySelectorAll('button')].map(b => ({
            id: b.id, label: b.textContent, title: b.title, pressed: b.getAttribute('aria-pressed') === 'true', disabled: b.disabled
        }));
        send({ items, count: $('count').textContent,
            added: bar.querySelector('.plus')?.textContent, removed: bar.querySelector('.minus')?.textContent });
    }
    const changes = () => [...document.querySelectorAll(document.body.classList.contains('source') ? '#source-view .change' : '#rendered-view .added, #rendered-view .removed, #rendered-view .changed')];
    let i = -1;
    const go = (d) => {
        const all = changes();
        if (!all.length)
            return;
        i = Math.max(0, Math.min(all.length - 1, i + d));
        document.querySelectorAll('.current').forEach(c => c.classList.remove('current'));
        const change = all[i]; // i is clamped to a non-empty list
        change.classList.add('current');
        change.scrollIntoView({ block: 'center', behavior: 'smooth' });
        paint();
    };
    const paint = () => {
        const n = changes().length;
        $('count').textContent = i < 0 ? fill(n === 1 ? words.one : words.other, n) : fill(words.position, i + 1, n);
        $('previous').disabled = i <= 0;
        $('next').disabled = i >= n - 1;
        report();
    };
    const press = (on, off, value) => { $(on).setAttribute('aria-pressed', String(value)); $(off).setAttribute('aria-pressed', String(!value)); };
    const mode = (only) => {
        document.body.classList.toggle('only-changes', only);
        press('only-changes', 'whole-topic', only);
        report();
        document.querySelector('.current')?.scrollIntoView({ block: 'center' });
    };
    const view = (source) => {
        document.body.classList.toggle('source', source);
        press('source', 'rendered', source);
        i = -1;
        document.querySelectorAll('.current').forEach(c => c.classList.remove('current'));
        paint();
    };
    const commands = {
        previous: () => go(-1), next: () => go(1),
        'only-changes': () => mode(true), 'whole-topic': () => mode(false)
    };
    if ($('source')) {
        commands['source'] = () => view(true);
        commands['rendered'] = () => view(false);
    }
    if (native)
        window.diffCommand = id => { if (Object.hasOwn(commands, id))
            commands[id](); };
    else
        for (const [id, execute] of Object.entries(commands))
            $(id).onclick = execute;
    document.querySelectorAll('tr.fold').forEach(f => f.onclick = () => {
        document.querySelectorAll(`tr.far[data-group="${f.dataset['group']}"]`).forEach(r => r.classList.remove('far'));
        f.remove();
    });
    document.addEventListener('keydown', e => {
        if (e.key === 'n' || e.key === 'N') {
            e.preventDefault();
            go(e.shiftKey ? -1 : 1);
        }
    });
    paint();
})();
