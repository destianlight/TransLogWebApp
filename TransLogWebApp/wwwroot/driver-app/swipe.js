// Part 8d: the Stop / On my way slide bar on the driver home. Drag the knob left for Stop, right for On my way.
// A swipe is saved on the phone at once (it works offline) and sent in the background like a photo: no page reload.
// It waits 5 seconds first, so Undo can take it back, and up to 10 seconds for a GPS position.
(function () {
    'use strict';
    var box = document.getElementById('swipeBar');
    if (!box || !window.TLQ) return;

    var HOLD_MS = 5000;          // Undo time
    var GPS_FRESH_MS = 30000;    // a position this young is used at once
    var GPS_WAIT_MS = 10000;     // otherwise wait this long for one
    var GPS_WORST_M = 1000;      // rougher positions are not used
    var COMMIT = 0.7;            // how far (part of the way to the end) the knob must go
    var LAST_KEY = 'tl.swipe.last';

    var me = null;               // the driver (from app.js): id, vehicle, lastSwipe
    var undo = null;             // { clientId, prev, timer }

    function readMe() { try { return JSON.parse(localStorage.getItem('tl.driver.me')); } catch (e) { return null; } }
    function loadLast() { try { return JSON.parse(localStorage.getItem(LAST_KEY)); } catch (e) { return null; } }
    function saveLast(v) {
        try { if (v) localStorage.setItem(LAST_KEY, JSON.stringify(v)); else localStorage.removeItem(LAST_KEY); } catch (e) { }
    }

    function uuid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var v = Math.random() * 16 | 0;
            return (c === 'x' ? v : (v & 3 | 8)).toString(16);
        });
    }
    function num(v) { return typeof v === 'number' && isFinite(v) ? v : null; }
    function plain(p) {
        if (!p || (p.coords.accuracy != null && p.coords.accuracy > GPS_WORST_M)) return null;
        var c = p.coords;
        return {
            lat: c.latitude, lng: c.longitude, accuracy: c.accuracy,
            altitude: num(c.altitude), altitudeAccuracy: num(c.altitudeAccuracy),
            heading: num(c.heading), speed: num(c.speed),
            at: new Date(p.timestamp).toISOString()
        };
    }

    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text !== undefined) e.textContent = text;
        return e;
    }
    function icon(name) { return '<svg class="bi" aria-hidden="true"><use href="/images/icons.svg#' + name + '"></use></svg>'; }

    function pad(n) { return n < 10 ? '0' + n : '' + n; }
    function when(iso) {
        var d = new Date(iso), now = new Date();
        var t = pad(d.getHours()) + ':' + pad(d.getMinutes());
        if (d.toDateString() === now.toDateString()) return t;
        var y = new Date(now); y.setDate(now.getDate() - 1);
        if (d.toDateString() === y.toDateString()) return 'yesterday ' + t;
        return d.getDate() + ' ' + ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][d.getMonth()] + ' ' + t;
    }

    // The last swipe: this phone's, or the server's when that one is newer (another phone).
    function last() {
        if (!me) return null;
        var local = loadLast();
        if (local && local.userId !== me.id) local = null;
        var server = me.lastSwipe ? { type: me.lastSwipe.type, at: me.lastSwipe.at, userId: me.id } : null;
        if (!local) return server;
        if (!server) return local;
        return Date.parse(server.at) > Date.parse(local.at) ? server : local;
    }

    // ---- The bar ----
    var knob = null, track = null;

    function render() {
        box.textContent = '';
        if (!me) { box.hidden = true; return; }
        box.hidden = false;
        var ok = !!me.vehicle;
        var l = last();

        var wrap = el('div', 'tl-swipe' + (ok ? '' : ' tl-off') +
            (l && l.type === 'stop' ? ' tl-swipe-stopped' : l && l.type === 'onmyway' ? ' tl-swipe-moving' : ''));
        var status = el('div', 'tl-swipe-status');
        if (!ok) status.textContent = 'Link a vehicle first';
        else if (l && l.type === 'stop') status.innerHTML = icon('stop-fill') + ' <span></span>';
        else if (l && l.type === 'onmyway') status.innerHTML = icon('truck-front') + ' <span></span>';
        else status.textContent = 'Slide left when you stop, right when you drive on';
        var span = status.querySelector('span');
        if (span) span.textContent = l.type === 'stop' ? 'Stopped at ' + when(l.at) : 'On my way since ' + when(l.at);
        wrap.appendChild(status);

        track = el('div', 'tl-swipe-track');
        var left = el('span', 'tl-swipe-left');
        left.innerHTML = '&#9664; Stop';
        var right = el('span', 'tl-swipe-right');
        right.innerHTML = 'On my way &#9654;';
        track.appendChild(left);
        track.appendChild(right);
        knob = el('div', 'tl-swipe-knob');
        knob.innerHTML = icon('truck');
        knob.setAttribute('role', 'slider');
        knob.setAttribute('aria-label', 'Slide left for Stop, right for On my way');
        knob.setAttribute('aria-valuemin', '-1');
        knob.setAttribute('aria-valuemax', '1');
        knob.setAttribute('aria-valuenow', '0');
        if (ok) knob.tabIndex = 0;
        track.appendChild(knob);
        wrap.appendChild(track);
        box.appendChild(wrap);
        if (ok) wire();
    }

    function wire() {
        var startX = 0, dx = 0, max = 0, dragging = false, id = null;

        function setPos(x, animate) {
            knob.style.transition = animate ? 'transform .2s ease' : 'none';
            knob.style.transform = 'translateX(' + x + 'px)';
            var part = max ? x / max : 0;
            track.style.setProperty('--tl-left', Math.max(0, -part).toFixed(2));
            track.style.setProperty('--tl-right', Math.max(0, part).toFixed(2));
            track.classList.toggle('tl-go-left', part <= -COMMIT);
            track.classList.toggle('tl-go-right', part >= COMMIT);
        }

        knob.addEventListener('pointerdown', function (e) {
            if (undo) return;   // one at a time: Undo or wait first
            dragging = true;
            id = e.pointerId;
            startX = e.clientX;
            dx = 0;
            max = (track.clientWidth - knob.offsetWidth) / 2;
            try { knob.setPointerCapture(id); } catch (x) { }
            e.preventDefault();
        });
        knob.addEventListener('pointermove', function (e) {
            if (!dragging || e.pointerId !== id) return;
            dx = Math.max(-max, Math.min(max, e.clientX - startX));
            setPos(dx, false);
        });
        function end(e) {
            if (!dragging || (e && e.pointerId !== id)) return;
            dragging = false;
            var part = max ? dx / max : 0;
            setPos(0, true);
            if (part <= -COMMIT) swipe('stop');
            else if (part >= COMMIT) swipe('onmyway');
        }
        knob.addEventListener('pointerup', end);
        knob.addEventListener('pointercancel', function () { dragging = false; setPos(0, true); });
        // Keyboard: arrow keys do the same.
        knob.addEventListener('keydown', function (e) {
            if (e.key === 'ArrowLeft') { e.preventDefault(); swipe('stop'); }
            else if (e.key === 'ArrowRight') { e.preventDefault(); swipe('onmyway'); }
        });
    }

    // ---- A swipe ----
    var busy = false;
    async function swipe(type) {
        if (busy || undo || !me || !me.vehicle) return;
        busy = true;
        var fix = window.TLGPS ? window.TLGPS.fresh(GPS_FRESH_MS) : null;
        var gps = plain(fix);
        var now = Date.now();
        var rec = {
            clientId: uuid(),
            kind: 'marker',
            marker: type,
            state: 'waiting',
            source: 'camera',
            capturedAt: new Date(now).toISOString(),
            text: null,
            gps: gps,
            gpsPending: !gps && !!window.TLGPS,
            exif: null,
            photo: null,
            thumb: null,
            savedAt: now,
            holdUntil: now + HOLD_MS,
            key: null
        };
        try {
            rec.key = await TLQ.keyForNewItem();
            await TLQ.add(rec);
        } catch (e) {
            busy = false;
            toast('Could not save it on the phone. Is the phone storage full?', null);
            return;
        }
        busy = false;
        try { if (navigator.vibrate) navigator.vibrate(40); } catch (e) { }

        var prev = loadLast();
        saveLast({ type: type, at: rec.capturedAt, userId: me.id });
        render();

        // No position yet: wait for one (the queue holds the swipe up to 12 s for it).
        if (rec.gpsPending) {
            window.TLGPS.next(GPS_WAIT_MS).then(function (p) {
                return TLQ.update(rec.clientId, { gps: plain(p), gpsPending: false }, true);
            }).catch(function () { });
        }

        var timer = setTimeout(function () {
            undo = null;
            hideToast();
            TLQ.sendAll().catch(function () { });
            if (!navigator.onLine) TLQ.requestSync();
        }, HOLD_MS);
        undo = { clientId: rec.clientId, prev: prev, timer: timer };
        toast(type === 'stop' ? 'Stop saved' : 'On my way saved', doUndo);
    }

    function doUndo() {
        if (!undo) return;
        var u = undo;
        undo = null;
        clearTimeout(u.timer);
        hideToast();
        TLQ.remove(u.clientId).catch(function () { });
        saveLast(u.prev);
        render();
    }

    // ---- Undo toast ----
    var toastEl = null;
    function toast(text, onUndo) {
        hideToast();
        toastEl = el('div', 'tl-swipe-toast');
        toastEl.setAttribute('role', 'status');
        toastEl.appendChild(el('span', 'flex-grow-1', text));
        if (onUndo) {
            var b = el('button', 'btn btn-sm btn-warning px-3 fw-semibold', 'Undo');
            b.type = 'button';
            b.addEventListener('click', onUndo);
            toastEl.appendChild(b);
            var bar = el('span', 'tl-swipe-toastbar');
            bar.style.animationDuration = HOLD_MS + 'ms';
            toastEl.appendChild(bar);
        } else {
            setTimeout(hideToast, 4000);
        }
        document.body.appendChild(toastEl);
    }
    function hideToast() {
        if (toastEl && toastEl.parentNode) toastEl.parentNode.removeChild(toastEl);
        toastEl = null;
    }

    // app.js tells us who the driver is each time it shows the home page (saved copy first, then the server's).
    document.addEventListener('tl:me', function (e) { me = e.detail || null; if (!undo) render(); });
    me = readMe();
    render();
})();
