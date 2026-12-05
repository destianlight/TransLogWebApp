// TransLog driver app: the opening picture (detailed lion) shown for a moment when the installed app is opened.
// Loaded right after the #tlSplash block, before the rest of the page paints, so there is no flash.
// Only in the installed app (standalone), and only once per opening (sessionStorage is cleared when the app is closed).
// Tap to skip.
(function () {
    var el = document.getElementById('tlSplash');
    if (!el) return;
    var KEY = 'tl.splash';
    var SHOW_MS = 1600, FADE_MS = 350;
    var installed = false, seen = false;
    try {
        installed = window.matchMedia('(display-mode: standalone)').matches ||
            window.matchMedia('(display-mode: fullscreen)').matches || window.navigator.standalone === true;
        seen = sessionStorage.getItem(KEY) === '1';
    } catch (e) { }
    if (!installed || seen) { el.parentNode.removeChild(el); return; }
    try { sessionStorage.setItem(KEY, '1'); } catch (e) { }

    el.hidden = false;
    document.documentElement.classList.add('tl-splash-on');
    var done = false;
    function close() {
        if (done) return;
        done = true;
        el.classList.add('tl-splash-out');
        document.documentElement.classList.remove('tl-splash-on');
        setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, FADE_MS);
    }
    setTimeout(close, SHOW_MS);
    el.addEventListener('click', close);
})();
