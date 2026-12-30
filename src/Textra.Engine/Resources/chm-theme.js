// Generated from editor-web/pages/chm-theme.ts
// Synchronous startup in the IE11 HTML Help host, before the first paint.
(function () {
    var root = document.documentElement;
    root.className += ' js';
    function preference(key) {
        try {
            var value = window.localStorage && localStorage.getItem(key);
            if (value)
                return value;
        }
        catch ( /* Some HTML Help viewers disable storage. */_a) { /* Some HTML Help viewers disable storage. */ }
        var match = new RegExp('(?:^|; )' + key + '=([a-z]+)').exec(document.cookie);
        return match && match[1];
    }
    if (preference('textra-help-theme') === 'dark')
        root.className += ' dark';
    if (preference('textra-help-side') === 'open')
        root.className += ' side';
})();
