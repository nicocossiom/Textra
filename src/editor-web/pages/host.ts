// Installed on the first desktop configuration after each WebView2 navigation.
// Reconfiguration must retain the previous listener so it can be removed.
interface Window {
  studioHost: {
    previewKeys(leader: string | null): void;
    scroll(distance: number): void;
    theme(css: string, selection: string): void;
    refreshImage(filename: string): void;
    blur(): void;
  };
}

window.studioHost ??= (() => {
  let keys: AbortController | undefined;

  function scroll(distance: number) {
    const main = document.querySelector('main');
    const target = main && main.scrollHeight > main.clientHeight ? main : document.scrollingElement;
    target?.scrollBy(0, distance);
  }

  function previewKeys(leader: string | null) {
    keys?.abort();
    if (!leader) return;
    keys = new AbortController();
    window.addEventListener('keydown', event => {
      const target = event.target;
      if (event.ctrlKey || event.metaKey || event.altKey || event.isComposing ||
          (target instanceof HTMLElement && target.isContentEditable) ||
          (target instanceof Element && target.closest('input, textarea, select'))) return;
      if (event.key === leader || event.key === 'Escape') {
        const message = JSON.stringify({ type: 'previewFocus', escape: event.key === 'Escape' });
        if (window.invokeCSharpAction) window.invokeCSharpAction(message);
        else window.chrome?.webview?.postMessage(message);
      } else if (event.key === 'j' || event.key === 'k') {
        scroll(event.key === 'j' ? 64 : -64);
      } else return;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, { capture: true, signal: keys.signal });
  }

  function theme(css: string, selection: string) {
    let style = document.getElementById('studio-theme');
    if (!style) {
      style = document.createElement('style');
      style.id = 'studio-theme';
      document.head.append(style);
    }
    style.textContent = css;
    document.documentElement.style.setProperty('--selection', selection);
  }

  function refreshImage(filename: string) {
    const version = Date.now();
    for (const image of document.images) {
      if (decodeURI(image.src).includes(filename)) image.src = image.src.split('?')[0] + '?v=' + version;
    }
  }

  function blur() {
    const element = document.activeElement;
    if (element instanceof HTMLElement || element instanceof SVGElement) element.blur();
  }

  return { previewKeys, scroll, theme, refreshImage, blur };
})();
