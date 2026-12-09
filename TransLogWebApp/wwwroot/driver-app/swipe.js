// Part 8d: the Stop / On my way slide bar on the driver home.
// Part 8e: one side at a time. Driving: the knob sits on the right, slide it left for Stop. Stopped: it sits on the left,
// slide it right for On my way. While stopped, the phone's GPS is watched: once the truck is further than the event
// distance from the Stop for 2 minutes (or 3 times that distance at once), the bar shows Stop again by itself. Nothing is
// sent for that: the timeline already ends the Stop from the GPS log. The server works out the same (/api/driver/me).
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
    // Part 8e: leaving a Stop (same numbers as Pwa/SwipeState.cs)
    var OUT_FOR_MS = 2 * 60 * 1000;   // out of range this long = left
    var FAR_FACTOR = 3;               // this many times the distance = left at once
    var LEAVE_WORST_M = 50;           // rougher positions are ignored (drift)
    var STOP_WORST_M = 100;           // the swipe's own position is used when at least this good
    var STOP_FIX_WAIT_MS = 10 * 60 * 1000; // otherwise the first good position within this time
    var DEFAULT_METRES = 300;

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
    // Part 8e: the same swipe on both sides is merged (stop position, when the truck left).
    function last() {
        if (!me) return null;
        var local = loadLast();
        if (local && local.userId !== me.id) local = null;
        var sv = me.lastSwipe;
        var server = sv ? { type: sv.type, at: sv.at, userId: me.id, lat: sv.lat, lng: sv.lng, movedAt: sv.movedAt } : null;
        if (!local) return server;
        if (!server) return local;
        var ls = Date.parse(local.at), ss = Date.parse(server.at);
        if (Math.abs(ls - ss) < 1000) {
            if (local.lat == null && server.lat != null) { local.lat = server.lat; local.lng = server.lng; }
            if (!local.movedAt && server.movedAt) local.movedAt = server.movedAt;
            return local;
        }
        return ss > ls ? server : local;
    }

    // 'stopped' or 'moving' (also when there is no swipe yet).
    function state(l) { return l && l.type === 'stop' && !l.movedAt ? 'stopped' : 'moving'; }

    function metres(aLat, aLng, bLat, bLng) {
        var R = 6371000, r = Math.PI / 180;
        var dLat = (bLat - aLat) * r, dLng = (bLng - aLng) * r;
        var h = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
            Math.cos(aLat * r) * Math.cos(bLat * r) * Math.sin(dLng / 2) * Math.sin(dLng / 2);
        return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
    }

    // ---- Part 8e: has the truck left the Stop? ----
    function onPosition(p) {
        if (!me || !p || !p.coords) return;
        var c = p.coords;
        if (c.accuracy != null && c.accuracy > LEAVE_WORST_M) return;
        var l = last();
        if (state(l) !== 'stopped') return;
        var at = p.timestamp || Date.now();
        var stopAt = Date.parse(l.at);
        if (at < stopAt) return;
        if (l.lat == null || l.lng == null) {
            // The Stop had no good position: the first good one soon after it is the stop.
            if (at - stopAt > STOP_FIX_WAIT_MS) return;
            l.lat = c.latitude; l.lng = c.longitude;
            saveLast(l);
            return;
        }
        var limit = num(me.moveMetres) || DEFAULT_METRES;
        var d = metres(l.lat, l.lng, c.latitude, c.longitude);
        if (d <= limit) {
            if (l.outSince) { l.outSince = null; saveLast(l); }
            return;
        }
        var since = l.outSince ? Date.parse(l.outSince) : at;
        if (d >= limit * FAR_FACTOR || at - since >= OUT_FOR_MS) {
            l.movedAt = new Date(since).toISOString();
            l.outSince = null;
            saveLast(l);
            if (!undo) render();
            return;
        }
        if (!l.outSince) { l.outSince = new Date(at).toISOString(); saveLast(l); }
    }

    // ---- The bar ----
    var knob = null, track = null;

    function render() {
        box.textContent = '';
        if (!me) { box.hidden = true; return; }
        box.hidden = false;
        var ok = !!me.vehicle;
        var l = last();
        var st = state(l);
        var target = st === 'stopped' ? 'onmyway' : 'stop';

        var wrap = el('div', 'tl-swipe' + (ok ? '' : ' tl-off') + (st === 'stopped' ? ' tl-swipe-stopped' : ' tl-swipe-moving'));
        var status = el('div', 'tl-swipe-status');
        if (!ok) status.textContent = 'Link a vehicle first';
        else if (!l) status.textContent = 'Slide left when you stop';
        else {
            status.innerHTML = icon(st === 'stopped' ? 'stop-fill' : 'truck-front') + ' <span></span>';
            status.querySelector('span').textContent =
                st === 'stopped' ? 'Stopped at ' + when(l.at)
                    : l.type === 'stop' ? 'Drove on at ' + when(l.movedAt)
                        : 'On my way since ' + when(l.at);
        }
        wrap.appendChild(status);

        track = el('div', 'tl-swipe-track tl-to-' + (target === 'stop' ? 'left' : 'right'));
        var label = el('span', 'tl-swipe-label ' + (target === 'stop' ? 'tl-swipe-left' : 'tl-swipe-right'));
        label.innerHTML = target === 'stop' ? '&#9664;&nbsp; Stop' : 'On my way &nbsp;&#9654;';
        track.appendChild(label);
        knob = el('div', 'tl-swipe-knob');
        knob.innerHTML = icon('truck');
        knob.setAttribute('role', 'slider');
        knob.setAttribute('aria-label', target === 'stop' ? 'Slide left for Stop' : 'Slide right for On my way');
        knob.setAttribute('aria-valuemin', '0');
        knob.setAttribute('aria-valuemax', '1');
        knob.setAttribute('aria-valuenow', '0');
        if (ok) knob.tabIndex = 0;
        track.appendChild(knob);
        wrap.appendChild(track);
        box.appendChild(wrap);
        if (ok) wire(target);
    }

    // target: 'stop' (drag left) or 'onmyway' (drag right). Only that way moves the knob.
    function wire(target) {
        var dir = target === 'stop' ? -1 : 1;
        var startX = 0, dx = 0, max = 0, dragging = false, id = null;

        function setPos(x, animate) {
            knob.style.transition = animate ? 'transform .2s ease' : 'none';
            knob.style.transform = 'translateX(' + x + 'px)';
            var part = max ? Math.abs(x) / max : 0;
            track.style.setProperty('--tl-fill', part.toFixed(2));
            knob.setAttribute('aria-valuenow', part.toFixed(2));
            track.classList.toggle('tl-go', part >= COMMIT);
        }

        knob.addEventListener('pointerdown', function (e) {
            if (undo) return;   // one at a time: Undo or wait first
            dragging = true;
            id = e.pointerId;
            startX = e.clientX;
            dx = 0;
            // The knob rests at one end; it may travel to the same gap at the other end.
            var gap = dir > 0 ? knob.offsetLeft : track.clientWidth - knob.offsetLeft - knob.offsetWidth;
            max = Math.max(0, track.clientWidth - knob.offsetWidth - 2 * gap);
            try { knob.setPointerCapture(id); } catch (x) { }
            e.preventDefault();
        });
        knob.addEventListener('pointermove', function (e) {
            if (!dragging || e.pointerId !== id) return;
            var raw = (e.clientX - startX) * dir;          // distance in the allowed way
            dx = Math.max(0, Math.min(max, raw)) * dir;
            setPos(dx, false);
        });
        function end(e) {
            if (!dragging || (e && e.pointerId !== id)) return;
            dragging = false;
            var part = max ? Math.abs(dx) / max : 0;
            setPos(0, true);
            if (part >= COMMIT) swipe(target);
        }
        knob.addEventListener('pointerup', end);
        knob.addEventListener('pointercancel', function () { dragging = false; setPos(0, true); });
        // Keyboard: the arrow key of the allowed way does the same.
        knob.addEventListener('keydown', function (e) {
            if ((e.key === 'ArrowLeft' && dir < 0) || (e.key === 'ArrowRight' && dir > 0)) { e.preventDefault(); swipe(target); }
        });
    }

    // ---- A swipe ----
    var busy = false;
    async function swipe(type) {
        if (busy || undo || !me || !me.vehicle) return;
        // Part 8e: only the side the bar shows (no two Stops in a row on the bar).
        if ((type === 'stop') !== (state(last()) === 'moving')) return;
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
        var good = gps && (gps.accuracy == null || gps.accuracy <= STOP_WORST_M);
        saveLast({ type: type, at: rec.capturedAt, userId: me.id,
            lat: good ? gps.lat : null, lng: good ? gps.lng : null, movedAt: null, outSince: null });
        render();

        // No position yet: wait for one (the queue holds the swipe up to 12 s for it).
        if (rec.gpsPending) {
            window.TLGPS.next(GPS_WAIT_MS).then(function (p) {
                var g = plain(p);
                // Part 8e: the Stop's position for the bar too (onPosition may already have taken one).
                var l = loadLast();
                if (g && l && l.at === rec.capturedAt && l.lat == null && (g.accuracy == null || g.accuracy <= STOP_WORST_M)) {
                    l.lat = g.lat; l.lng = g.lng; saveLast(l);
                }
                return TLQ.update(rec.clientId, { gps: g, gpsPending: false }, true);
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
    // Part 8e: every phone position checks whether the truck left the Stop.
    if (window.TLGPS && window.TLGPS.watch) window.TLGPS.watch(onPosition);
})();
