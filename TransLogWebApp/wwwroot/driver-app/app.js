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

        // Part 6c: four capture tiles. All need a linked vehicle (decision B2). Part 6e: Voice is live. Part 6f1: Video is live.
        var grid = $('captureGrid');
        grid.textContent = '';
        var ok = !!d.vehicle;
        [
            { name: 'Photo', icon: 'camera-fill', href: '/driver/capture', sub: 'Slips, odometer, anything' },
            { name: 'Video', icon: 'camera-video-fill', href: '/driver/capture?view=video', sub: 'Up to 5 minutes' },
            { name: 'Voice', icon: 'mic-fill', href: '/driver/capture?view=voice', sub: 'Up to 2 minutes' },
            { name: 'Text', icon: 'chat-square-text', href: '/driver/capture?view=text', sub: 'Type a note' }
        ].forEach(function (t) {
            var live = ok && !t.soon;
            var tile = el(live ? 'a' : 'div', 'tl-captile' + (live ? '' : ' tl-off'));
            if (live) tile.href = t.href;
            tile.innerHTML = '<svg class="bi" aria-hidden="true"><use href="/images/icons.svg#' + t.icon + '"></use></svg>';
            tile.appendChild(el('span', '', t.name));
            tile.appendChild(el('small', '', t.soon ? 'Coming soon' : (ok ? t.sub : 'Link a vehicle first')));
            grid.appendChild(tile);
        });
        showWaiting();
        // Part 8d: the Stop / On my way bar (swipe.js) follows the driver and his vehicle.
        try { document.dispatchEvent(new CustomEvent('tl:me', { detail: d })); } catch (e) { }
    }

    // How many items still wait on this phone (badge on My media).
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
        // Part 11c: what needs internet is greyed out (not hidden, so nothing moves) while there is none.
        document.documentElement.classList.toggle('tl-nonet', off);
        $('offlineText').textContent = hasData
            ? 'You are offline. Showing what was saved on this phone.'
            : 'No connection yet. Connect once to load your details.';
    }

    function setNote(text) { $('note').textContent = text; }

    if (!navigator.onLine) document.documentElement.classList.add('tl-nonet');

    document.addEventListener('tl:gps-unavailable', function (e) {
        var reason = e.detail && e.detail.reason;
        $('gpsModalMessage').textContent = reason === 'blocked'
            ? 'Allow location access for TransLog in your browser or phone settings, then return to this page.'
            : reason === 'off'
                ? 'Turn on Location on your phone, then return to this page. If it is already on, try again in a moment.'
                : 'This browser cannot provide your location. Open TransLog in a browser that supports location services.';
        if (window.bootstrap && bootstrap.Modal) {
            bootstrap.Modal.getOrCreateInstance($('gpsModal')).show();
        }
    });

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
            loadPicks(d.id);
        }).catch(function () {
            var has = !!load();
            setOffline(true, has);
            if (!has) setNote('');
        });
    }
    // Part 6d: keep the company's quick picks on the phone, so the camera and text note have them offline.
    function loadPicks(userId) {
        fetch('/api/driver/quickpicks', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) { return r.ok ? r.json() : null; }).then(function (p) {
            if (p) try { localStorage.setItem('tl.driver.picks', JSON.stringify({ userId: userId, picks: p })); } catch (e) { }
        }).catch(function () { });
    }

    refresh();
    sendWaiting();
    window.addEventListener('online', function () { refresh(); sendWaiting(); });
    // gpsq1: keep sending from the home page too (as the camera page does), and when the app comes back to the front.
    setInterval(function () { if (!document.hidden) sendWaiting(); }, 30000);
    document.addEventListener('visibilitychange', function () { if (!document.hidden) sendWaiting(); });
    window.addEventListener('offline', function () { setOffline(true, !!load()); });

    // Part 11d: a tap on a greyed-out button opens a popup that says what needs internet.
    function showNoNet(a) {
        var what = '';
        var main = a.querySelector('span');
        if (main && main.firstChild && main.firstChild.nodeType === 3) what = main.firstChild.nodeValue;
        else what = a.textContent;
        what = (what || '').replace(/\s+/g, ' ').trim();
        $('noNetWhat').textContent = what || 'This';
        var m = $('noNetModal');
        if (window.bootstrap && bootstrap.Modal) {
            // Close the menu first if the tap came from it.
            var dd = a.closest('.dropdown-menu');
            if (dd) { var t = dd.parentNode.querySelector('[data-bs-toggle="dropdown"]'); if (t) bootstrap.Dropdown.getOrCreateInstance(t).hide(); }
            bootstrap.Modal.getOrCreateInstance(m).show();
        } else {
            setNote(($('noNetWhat').textContent) + ' needs internet. Try again when you have signal.');
        }
    }

    // Pages that need the server say so instead of showing a browser error.
    document.addEventListener('click', function (e) {
        var a = e.target.closest && e.target.closest('.needs-net');
        if (a && (!navigator.onLine || document.documentElement.classList.contains('tl-nonet'))) {
            e.preventDefault();
            showNoNet(a);
        }
    });

    // Install app: popup, menu item and button are handled by install.js.

    if ('serviceWorker' in navigator) {
        window.addEventListener('load', function () {
            navigator.serviceWorker.register('/driver-sw.js', { scope: '/driver' }).catch(function () { });
        });
    }
})();
