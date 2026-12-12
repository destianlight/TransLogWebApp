// GPS upgrade (gps2, gps2a): logs the phone's position while the driver app is open (home and capture pages) and sends it
// to the server's GPS log. A web page cannot track in the background: when the app is closed or the screen is off,
// nothing is logged (the Android app does that later). Positions wait on the phone (queue.js) while there is no signal.
//
// Adaptive, like the plan for the Android app:
//   parked: a position every 5 minutes, or sooner once the truck moved more than 100 m
//   moving (over ~10 km/h): a position every 60 s, or every 300 m
//   never two positions within 60 s, on any page
// Settings are here in one place for now (a company setting can take them over later).
(function () {
    'use strict';
    if (!window.TLQ) return;
    if (!navigator.geolocation) {
        document.dispatchEvent(new CustomEvent('tl:gps-unavailable', { detail: { reason: 'unsupported' } }));
        return;
    }

    var PARKED_MS = 5 * 60 * 1000;    // parked: at most this long between positions
    var PARKED_M = 100;               // parked: moved this far = a new position (after MIN_GAP_MS)
    var MOVING_MS = 60 * 1000;        // moving: a position this often
    var MOVING_M = 300;               // moving: or every this many metres
    var MOVING_SPEED = 2.8;           // m/s (~10 km/h): above this the truck counts as moving
    var MIN_GAP_MS = 60 * 1000;       // never two positions closer than this (gps2a: was 20 s)
    var WORST_ACCURACY = 1000;        // metres: rougher positions are skipped
    var SEND_EVERY_MS = 2 * 60 * 1000;

    // gps2a: the last position saved is kept on the phone (not per page), so moving between home and capture,
    // or the app coming back to the screen, does not save the same spot again.
    var LAST_KEY = 'tl.gps.last';
    function loadLast() { try { return JSON.parse(localStorage.getItem(LAST_KEY)); } catch (e) { return null; } }
    function saveLast(v) { try { localStorage.setItem(LAST_KEY, JSON.stringify(v)); } catch (e) { } }
    var watchId = null;

    // Part 8d: the latest raw position (any accuracy) and those waiting for the next one, for the Stop / On my way swipe.
    // Part 8e: and those that follow every position (the slide bar checks whether the truck left a Stop).
    var latest = null, waiters = [], watchers = [];
    function raw(p) {
        latest = p;
        waiters.splice(0).forEach(function (f) { f(p); });
        watchers.forEach(function (f) { try { f(p); } catch (e) { } });
        onFix(p);
    }
    window.TLGPS = {
        // A position no older than maxAgeMs and no rougher than WORST_ACCURACY, or null.
        fresh: function (maxAgeMs) {
            if (!latest || Date.now() - latest.timestamp > maxAgeMs) return null;
            var a = latest.coords.accuracy;
            return a != null && a > WORST_ACCURACY ? null : latest;
        },
        // Part 8e: fn(position) for every position from now on (any accuracy; the caller filters).
        watch: function (fn) { watchers.push(fn); if (latest) { try { fn(latest); } catch (e) { } } },
        // The next position, or null after ms.
        next: function (ms) {
            return new Promise(function (resolve) {
                var done = false;
                var take = function (p) { if (!done) { done = true; resolve(p); } };
                waiters.push(take);
                setTimeout(function () {
                    var i = waiters.indexOf(take);
                    if (i >= 0) waiters.splice(i, 1);
                    take(null);
                }, ms);
            });
        }
    };

    function metres(a, b) {
        var R = 6371000, r = Math.PI / 180;
        var dLat = (b.lat - a.lat) * r, dLng = (b.lng - a.lng) * r;
        var h = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
            Math.cos(a.lat * r) * Math.cos(b.lat * r) * Math.sin(dLng / 2) * Math.sin(dLng / 2);
        return 2 * R * Math.asin(Math.sqrt(h));
    }

    function uuid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var v = Math.random() * 16 | 0;
            return (c === 'x' ? v : (v & 3 | 8)).toString(16);
        });
    }

    function num(v) { return typeof v === 'number' && isFinite(v) ? v : null; }

    function onFix(p) {
        var c = p.coords;
        if (c.accuracy != null && c.accuracy > WORST_ACCURACY) return;
        var now = { at: p.timestamp || Date.now(), lat: c.latitude, lng: c.longitude };
        var last = loadLast();
        // A last time in the future (phone clock changed) is ignored.
        if (last && last.at > now.at + 60000) last = null;
        if (last) {
            var gap = now.at - last.at;
            if (gap < MIN_GAP_MS) return;
            var moved = metres(last, now);
            var moving = num(c.speed) != null && c.speed > MOVING_SPEED;
            var due = moving
                ? gap >= MOVING_MS || moved >= MOVING_M
                : gap >= PARKED_MS || moved >= PARKED_M;
            if (!due) return;
        }
        saveLast(now);
        TLQ.addFix({
            id: uuid(),
            at: new Date(now.at).toISOString(),
            lat: c.latitude,
            lng: c.longitude,
            accuracy: num(c.accuracy),
            altitude: num(c.altitude),
            altitudeAccuracy: num(c.altitudeAccuracy),
            speed: num(c.speed),
            heading: num(c.heading)
        }).then(function () {
            // No signal: ask the phone to send them when it has signal again (also after the app is closed).
            if (!navigator.onLine) TLQ.requestSync();
        }).catch(function () { });
    }

    function start() {
        if (watchId !== null) return;
        watchId = navigator.geolocation.watchPosition(raw, function (error) {
            if (error && (error.code === error.PERMISSION_DENIED || error.code === error.POSITION_UNAVAILABLE)) {
                document.dispatchEvent(new CustomEvent('tl:gps-unavailable', {
                    detail: { reason: error.code === error.PERMISSION_DENIED ? 'blocked' : 'off' }
                }));
            }
        }, {
            enableHighAccuracy: true, maximumAge: 15000, timeout: 60000
        });
    }

    function stop() {
        if (watchId !== null) navigator.geolocation.clearWatch(watchId);
        watchId = null;
    }

    function send() {
        if (document.hidden || !navigator.onLine) return;
        TLQ.sendFixes().then(function (r) {
            if (r && r.left > 0) TLQ.requestSync();
        });
    }

    // The phone stops GPS for hidden pages anyway; stopping the watch saves battery and starts fresh on return.
    document.addEventListener('visibilitychange', function () {
        if (document.hidden) stop(); else { start(); send(); }
    });
    window.addEventListener('online', send);

    start();
    setTimeout(send, 5000);
    setInterval(send, SEND_EVERY_MS);
})();
