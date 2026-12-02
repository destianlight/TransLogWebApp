// The driver home. This page is a static file: it shows what the phone saved last time straight away,
// then asks the server for fresh details. Offline, the saved details stay on screen.
(function () {
    'use strict';
    var KEY = 'tl.driver.me';
    var $ = function (id) { return document.getElementById(id); };

    function load() { try { return JSON.parse(localStorage.getItem(KEY)); } catch (e) { return null; } }
    function save(d) { try { localStorage.setItem(KEY, JSON.stringify(d)); } catch (e) { } }
    function wipe() { try { localStorage.removeItem(KEY); } catch (e) { } }

    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text !== undefined) e.textContent = text;
        return e;
    }

    function render(d) {
        $('hello').textContent = 'Hello, ' + d.name;
        $('navName').textContent = d.name;
        $('company').textContent = d.company || '';

        var av = $('avatar');
        av.textContent = '';
        if (d.photoUrl) {
            var img = el('img', 'tl-avatar tl-avatar-lg');
            img.src = d.photoUrl;
            img.alt = 'Photo of ' + d.name;
            av.appendChild(img);
        } else {
            av.appendChild(el('span', 'tl-avatar tl-avatar-lg', d.initials || '?'));
        }

        var card = $('vehicleCard');
        card.textContent = '';
        var tag = d.canChoose ? 'a' : 'div';
        var box = el(tag, 'tl-card tl-bigbtn mb-3' + (d.canChoose ? ' tl-card-link needs-net' : ''));
        if (d.canChoose) box.href = '/driver/vehicle';
        box.innerHTML = '<svg class="bi" aria-hidden="true"><use href="/images/icons.svg#truck"></use></svg>';
        var txt = el('span', '', d.vehicle || 'No vehicle yet');
        var sub = el('span', 'd-block small fw-normal text-body-secondary',
            d.canChoose ? (d.vehicle ? 'My vehicle, tap to change' : 'Tap to choose your vehicle')
                        : (d.vehicle ? 'My vehicle, set by your office' : 'Your office will link a vehicle to you'));
        txt.appendChild(sub);
        box.appendChild(txt);
        card.appendChild(box);

        // Part 6b1: the camera needs a linked vehicle (decision B2).
        var cam = $('cameraCard');
        cam.textContent = '';
        var ok = !!d.vehicle;
        // Part 6b2: works offline (no "needs internet"), shows how many photos still wait on the phone.
        var cbox = el(ok ? 'a' : 'div', 'tl-card tl-bigbtn mb-3' + (ok ? ' tl-card-link' : ' opacity-50'));
        if (ok) cbox.href = '/driver/capture';
        cbox.innerHTML = '<svg class="bi" aria-hidden="true"><use href="/images/icons.svg#camera-fill"></use></svg>';
        var ctxt = el('span', 'flex-grow-1', 'Camera');
        ctxt.appendChild(el('span', 'd-block small fw-normal text-body-secondary',
            ok ? 'Photograph slips, the odometer, anything' : 'Link a vehicle first'));
        cbox.appendChild(ctxt);
        var wb = el('span', 'badge rounded-pill text-bg-warning ms-auto', '');
        wb.id = 'waitingBadge';
        wb.hidden = true;
        cbox.appendChild(wb);
        cam.appendChild(cbox);
        showWaiting();
    }

    // How many photos still wait on this phone (badge on the Camera tile).
    function showWaiting() {
        if (!window.TLQ) return;
        TLQ.countWaiting().then(function (n) {
            var b = $('waitingBadge');
            if (!b) return;
            b.textContent = n + ' waiting';
            b.hidden = n === 0;
        }).catch(function () { });
    }
    function sendWaiting() {
        if (!window.TLQ) return;
        TLQ.sendAll().catch(function () { }).then(showWaiting);
    }
    if (window.TLQ) TLQ.onChange(showWaiting);

    function setOffline(off, hasData) {
        $('offline').hidden = !off;
        $('offlineText').textContent = hasData
            ? 'You are offline. Showing what was saved on this phone.'
            : 'No connection yet. Connect once to load your details.';
    }

    function setNote(text) { $('note').textContent = text; }

    var saved = load();
    if (saved) { render(saved); setNote(''); }

    function refresh() {
        fetch('/api/driver/me', {
            credentials: 'same-origin',
            cache: 'no-store',
            headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) {
            if (r.status === 401 || r.status === 404) {
                wipe();
                location.href = '/driver/login?ReturnUrl=%2Fdriver';
                return null;
            }
            if (!r.ok) throw new Error('bad ' + r.status);
            return r.json();
        }).then(function (d) {
            if (!d) return;
            if (window.TLQ) TLQ.checkOwner(d.id).catch(function () { });
            save(d);
            render(d);
            setNote('');
            setOffline(false, true);
        }).catch(function () {
            var has = !!load();
            setOffline(true, has);
            if (!has) setNote('');
        });
    }
    refresh();
    sendWaiting();
    window.addEventListener('online', function () { refresh(); sendWaiting(); });
    window.addEventListener('offline', function () { setOffline(true, !!load()); });

    // Pages that need the server say so instead of showing a browser error.
    document.addEventListener('click', function (e) {
        var a = e.target.closest && e.target.closest('.needs-net');
        if (a && !navigator.onLine) {
            e.preventDefault();
            setNote('That needs internet. Try again when you have signal.');
        }
    });

    // Install button (Chrome on Android).
    var deferred = null;
    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferred = e;
        $('install').hidden = false;
    });
    $('install').addEventListener('click', function () {
        if (!deferred) return;
        deferred.prompt();
        deferred.userChoice.then(function () { deferred = null; $('install').hidden = true; });
    });
    window.addEventListener('appinstalled', function () { $('install').hidden = true; });

    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register('/driver-sw.js', { scope: '/driver' }).catch(function () { });
        });
    }
})();
