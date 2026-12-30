// Synchronous startup in the IE11 HTML Help host, before the first paint.
(function () {
  const root = document.documentElement;
  root.className += ' js';
  function preference(key: string) {
    try {
      const value = window.localStorage && localStorage.getItem(key);
      if (value) return value;
    } catch { /* Some HTML Help viewers disable storage. */ }
    const match = new RegExp('(?:^|; )' + key + '=([a-z]+)').exec(document.cookie);
    return match && match[1];
  }
  if (preference('textra-help-theme') === 'dark') root.className += ' dark';
  if (preference('textra-help-side') === 'open') root.className += ' side';
})();
