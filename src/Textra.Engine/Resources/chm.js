// Generated from editor-web/pages/chm.ts
// Pages of the CHM help, drawn by Internet Explorer 11 inside the HTML Help viewer.
(function () {
    var _a;
    var html = document.documentElement;
    // light or dark, kept between pages and sessions where the viewer allows it
    function save(theme) {
        try {
            if (window.localStorage)
                localStorage.setItem("textra-help-theme", theme);
        }
        catch (e) { }
        document.cookie = "textra-help-theme=" + theme + "; expires=Fri, 31 Dec 2100 00:00:00 GMT; path=/";
    }
    var button = document.getElementById("theme");
    if (button)
        button.onclick = function () {
            var dark = !/(^| )dark( |$)/.test(html.className);
            html.className = dark ? html.className + " dark" : html.className.replace(/(^| )dark( |$)/g, " ");
            save(dark ? "dark" : "light");
            return false;
        };
    // our own contents beside the page, opened and closed with the button; the current topic in view
    var side = document.getElementById("side-toggle");
    if (side)
        side.onclick = function () {
            var open = !/(^| )side( |$)/.test(html.className);
            html.className = open ? html.className + " side" : html.className.replace(/(^| )side( |$)/g, " ");
            try {
                if (window.localStorage)
                    localStorage.setItem("textra-help-side", open ? "open" : "closed");
            }
            catch (e) { }
            document.cookie = "textra-help-side=" + (open ? "open" : "closed") + "; expires=Fri, 31 Dec 2100 00:00:00 GMT; path=/";
            return false;
        };
    var current = (_a = document.getElementById("side")) === null || _a === void 0 ? void 0 : _a.getElementsByTagName("a");
    for (var k = 0; current && k < current.length; k++)
        if (/(^| )current( |$)/.test(current[k].className)) {
            try {
                current[k].scrollIntoView(false);
            }
            catch (e) { }
            break;
        }
    // <details> folds here by script: IE has no <details>; without scripts the sections stay open
    var all = document.getElementsByTagName("summary");
    for (var i = 0; i < all.length; i++) {
        var s = all[i];
        s.tabIndex = 0;
        s.onclick = function () {
            var d = this.parentElement;
            if (d.getAttribute("open") === null)
                d.setAttribute("open", "");
            else
                d.removeAttribute("open");
            return false;
        };
        s.onkeydown = function (e) { e = e || window.event; if (e.keyCode === 13 || e.keyCode === 32) {
            this.click();
            return false;
        } return true; };
    }
    // web pages: the links have target="_blank", which the viewer hands to the default browser. No ActiveX object here:
    // the viewer blocks those and asks whether to show "blocked content".
})();
