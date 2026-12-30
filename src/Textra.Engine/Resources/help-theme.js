// Generated from editor-web/pages/help-theme.ts
(() => {
    let theme = null;
    try {
        theme = localStorage.getItem('textra-help-theme');
    }
    catch { /* storage disabled */ }
    if (theme ? theme === 'dark' : matchMedia('(prefers-color-scheme: dark)').matches)
        document.documentElement.classList.add('dark');
})();
