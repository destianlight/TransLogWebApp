// TransLog driver app: "Install app" popup (Chrome on Android), on the driver login and driver home pages.
// Chrome fires beforeinstallprompt only when the app can be installed and is not installed yet,
// so nothing shows in the installed app or on iPhone.
// "Not now" waits 3 days before the popup comes up again. Elements with data-tl-install
// (menu item, button on home) stay available while Chrome allows installing, and open Chrome's install box straight away.
(function () {
    var SNOOZE_KEY = 'tl.install.snooze';
    var SNOOZE_MS = 3 * 24 * 60 * 60 * 1000;
    var deferred = null, modal = null, box = null;

    function installed() {
        try {
            return window.matchMedia('(display-mode: standalone)').matches ||
                window.matchMedia('(display-mode: fullscreen)').matches || window.navigator.standalone === true;
        } catch (e) { return false; }
    }
    function snoozed() {
        try { return Date.now() < Number(localStorage.getItem(SNOOZE_KEY) || 0); } catch (e) { return false; }
    }
    function snooze() {
        try { localStorage.setItem(SNOOZE_KEY, String(Date.now() + SNOOZE_MS)); } catch (e) { }
    }
    function triggers(show) {
        document.querySelectorAll('[data-tl-install]').forEach(function (el) {
            var li = el.closest('li');
            (li || el).hidden = !show;
        });
    }

    function build() {
        if (box) return;
        box = document.createElement('div');
        box.className = 'modal fade';
        box.id = 'tlInstall';
        box.tabIndex = -1;
        box.setAttribute('aria-labelledby', 'tlInstallTitle');
        box.setAttribute('aria-hidden', 'true');
        box.innerHTML =
            '<div class="modal-dialog modal-dialog-centered">' +
            '<div class="modal-content">' +
            '<div class="modal-body text-center p-4">' +
            '<svg class="mb-3" width="72" height="72" aria-hidden="true"><use href="/images/icons.svg#tl-mark"></use></svg>' +
            '<h2 class="h4 mb-2" id="tlInstallTitle">Install TransLog</h2>' +
            '<p class="mb-0 text-body-secondary">Put TransLog on your home screen. It opens like an app, works without signal, ' +
            'and sends your photos when signal comes back.</p>' +
            '</div>' +
            '<div class="modal-footer justify-content-center border-0 pt-0 pb-4 gap-2">' +
            '<button type="button" class="btn btn-outline-secondary px-4 py-2" data-tl-later>Not now</button>' +
            '<button type="button" class="btn btn-tl px-4 py-2" data-tl-go>Install</button>' +
            '</div></div></div>';
        document.body.appendChild(box);
        box.querySelector('[data-tl-later]').addEventListener('click', function () { snooze(); hide(); });
        box.querySelector('[data-tl-go]').addEventListener('click', install);
    }

    function show() {
        if (!deferred) return;
        build();
        if (window.bootstrap && bootstrap.Modal) {
            modal = modal || new bootstrap.Modal(box, { backdrop: 'static' });
            modal.show();
        }
    }
    function hide() { if (modal) modal.hide(); }

    function install() {
        if (!deferred) { hide(); return; }
        var ev = deferred;
        deferred = null;
        hide();
        // Chrome allows one prompt per event; the menu item comes back when Chrome offers installing again.
        triggers(false);
        ev.prompt();
        ev.userChoice.then(function (c) {
            if (!c || c.outcome !== 'accepted') snooze();
        }).catch(function () { });
    }

    triggers(false);
    if (installed()) return;

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferred = e;
        triggers(true);
        if (!snoozed()) setTimeout(show, 800);
    });
    window.addEventListener('appinstalled', function () {
        deferred = null;
        triggers(false);
        hide();
    });
    document.addEventListener('click', function (e) {
        var t = e.target.closest && e.target.closest('[data-tl-install]');
        if (!t) return;
        e.preventDefault();
        install();
    });

    // The login page may be the driver's first visit: register the app's service worker here too.
    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register('/driver-sw.js', { scope: '/driver' }).catch(function () { });
        });
    }
})();
