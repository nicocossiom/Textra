// Generated from editor-web/pages/host.ts
window.studioHost ?? (window.studioHost = (() => {
    let keys;
    function scroll(distance) {
        const main = document.querySelector('main');
        const target = main && main.scrollHeight > main.clientHeight ? main : document.scrollingElement;
        target?.scrollBy(0, distance);
    }
    function previewKeys(leader) {
        keys?.abort();
        if (!leader)
            return;
        keys = new AbortController();
        window.addEventListener('keydown', event => {
            const target = event.target;
            if (event.ctrlKey || event.metaKey || event.altKey || event.isComposing ||
                (target instanceof HTMLElement && target.isContentEditable) ||
                (target instanceof Element && target.closest('input, textarea, select')))
                return;
            if (event.key === leader || event.key === 'Escape') {
                const message = JSON.stringify({ type: 'previewFocus', escape: event.key === 'Escape' });
                if (window.invokeCSharpAction)
                    window.invokeCSharpAction(message);
                else
                    window.chrome?.webview?.postMessage(message);
            }
            else if (event.key === 'j' || event.key === 'k') {
                scroll(event.key === 'j' ? 64 : -64);
            }
            else
                return;
            event.preventDefault();
            event.stopImmediatePropagation();
        }, { capture: true, signal: keys.signal });
    }
    function theme(css, selection) {
        let style = document.getElementById('studio-theme');
        if (!style) {
            style = document.createElement('style');
            style.id = 'studio-theme';
            document.head.append(style);
        }
        style.textContent = css;
        document.documentElement.style.setProperty('--selection', selection);
    }
    function refreshImage(filename) {
        const version = Date.now();
        for (const image of document.images) {
            if (decodeURI(image.src).includes(filename))
                image.src = image.src.split('?')[0] + '?v=' + version;
        }
    }
    function blur() {
        const element = document.activeElement;
        if (element instanceof HTMLElement || element instanceof SVGElement)
            element.blur();
    }
    return { previewKeys, scroll, theme, refreshImage, blur };
})());
