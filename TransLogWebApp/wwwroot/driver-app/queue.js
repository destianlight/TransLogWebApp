// Part 6b2: the phone's media queue (IndexedDB) and the sender.
// Shared by the pages (window.TLQ) and the service worker (importScripts, for Background Sync).
//
// One record per item (photo, or text note from part 6c), key clientId:
//   kind: 'photo' (also when missing: items saved before 6c) | 'text' (no photo or thumb, the note is in text)
//         | 'voice' (part 6e: audio Blob as the phone recorded it, duration in seconds; no thumb)
//         | 'video' (part 6f1: video Blob as recorded, thumb, duration; sent in 2 MB pieces first, then the item)
//         | 'marker' (part 8d: a Stop or On my way swipe on the home screen: marker 'stop' | 'onmyway', no file)
//   holdUntil (ms, part 8d): not sent before this time (the swipe's Undo time)
//   state: 'waiting' (not on the server yet) | 'sent' | 'rejected' (the server said no; only Delete helps)
//   photo (Blob, dropped once sent), thumb (Blob, kept 7 days for the offline list), key (upload key of the driver who took it)
//   capturedAt (ISO), source, text, gps {lat,lng,accuracy,altitude,altitudeAccuracy,heading,speed,at}, gpsPending, exif {time,lat,lng}
//   sourceHash (part 10d: SHA-256 of the picked file, so it is not sent twice)
//   savedAt (ms), serverId, noVehicle, sentAt (ISO), error
//   quickPickId, quickPick (part 6d: the pick's id and its text, for the list)
//
// GPS upgrade (gps2): polled positions wait in kv 'gpsQueue' (an array, oldest first, at most GPS_MAX) as
//   { id, key, at, lat, lng, accuracy, altitude, altitudeAccuracy, speed, heading } and go up in batches to /api/driver/gps.
(function (g) {
    'use strict';

    var DB_NAME = 'translog';
    var DB_VERSION = 1;
    var KEEP_DAYS = 7;          // sent items stay on the phone (thumbnail only) this long
    var GPS_GRACE_MS = 12000;   // an item still waiting for its position is held back this long
    var APP_VERSION = '10d';
    var CHUNK = 2 * 1024 * 1024;   // part 6f1: a video goes up in pieces of this size
    var GPS_MAX = 5000;     // gps2: most positions kept on the phone while offline (oldest dropped)
    var GPS_BATCH = 200;    // gps2: positions per call

    // ---- Database ----
    var dbp = null;
    function open() {
        if (dbp) return dbp;
        dbp = new Promise(function (resolve, reject) {
            var r = indexedDB.open(DB_NAME, DB_VERSION);
            r.onupgradeneeded = function () {
                var d = r.result;
                if (!d.objectStoreNames.contains('media')) d.createObjectStore('media', { keyPath: 'clientId' });
                if (!d.objectStoreNames.contains('kv')) d.createObjectStore('kv');
            };
            r.onsuccess = function () {
                var d = r.result;
                d.onversionchange = function () { d.close(); dbp = null; };
                resolve(d);
            };
            r.onerror = function () { dbp = null; reject(r.error); };
        });
        return dbp;
    }

    // Runs fn(store) in one transaction; resolves with the last request's result once the transaction is done.
    function tx(storeName, mode, fn) {
        return open().then(function (d) {
            return new Promise(function (resolve, reject) {
                var t = d.transaction(storeName, mode);
                var out;
                var req = fn(t.objectStore(storeName));
                if (req) req.onsuccess = function () { out = req.result; };
                t.oncomplete = function () { resolve(out); };
                t.onerror = t.onabort = function () { reject(t.error); };
            });
        });
    }

    function all() {
        return tx('media', 'readonly', function (s) { return s.getAll(); }).then(function (l) { return l || []; });
    }
    function get(id) { return tx('media', 'readonly', function (s) { return s.get(id); }); }
    function add(rec) { return tx('media', 'readwrite', function (s) { return s.put(rec); }).then(notify); }
    function remove(id) { return tx('media', 'readwrite', function (s) { return s.delete(id); }).then(notify); }
    function update(id, patch, quiet) {
        return open().then(function (d) {
            return new Promise(function (resolve, reject) {
                var t = d.transaction('media', 'readwrite');
                var s = t.objectStore('media');
                var r = s.get(id);
                r.onsuccess = function () {
                    if (!r.result) return;
                    var x = r.result;
                    for (var k in patch) x[k] = patch[k];
                    s.put(x);
                };
                t.oncomplete = function () { if (!quiet) notify(); resolve(); };
                t.onerror = t.onabort = function () { reject(t.error); };
            });
        });
    }
    function kvGet(k) { return tx('kv', 'readonly', function (s) { return s.get(k); }); }
    function kvSet(k, v) {
        return tx('kv', 'readwrite', function (s) { return v == null ? s.delete(k) : s.put(v, k); });
    }

    // gps2: read, change and write one kv value in one transaction (pages and the worker may touch it at the same time).
    function kvChange(k, fn) {
        return open().then(function (d) {
            return new Promise(function (resolve, reject) {
                var t = d.transaction('kv', 'readwrite');
                var s = t.objectStore('kv');
                var out;
                var r = s.get(k);
                r.onsuccess = function () {
                    out = fn(r.result);
                    if (out == null) s.delete(k); else s.put(out, k);
                };
                t.oncomplete = function () { resolve(out); };
                t.onerror = t.onabort = function () { reject(t.error); };
            });
        });
    }

    // ---- Change notices: this page (listeners) and other pages / the service worker (BroadcastChannel) ----
    var listeners = [];
    var sending = null;     // clientId being uploaded right now (by this page or worker)
    var progress = null;    // part 6f1: { id, part } of a video going up (0..1)
    var bc = null;
    try { bc = new BroadcastChannel('tl-queue'); } catch (e) { }
    function fire(msg) { listeners.forEach(function (f) { try { f(msg); } catch (e) { } }); }
    function notify() {
        var msg = { type: 'changed', sending: sending, progress: progress };
        fire(msg);
        if (bc) try { bc.postMessage(msg); } catch (e) { }
    }
    if (bc) bc.onmessage = function (e) {
        var m = e.data || {};
        if ('progress' in m) progress = m.progress;
        fire(m);
    };
    function onChange(f) { listeners.push(f); }

    // ---- Upload key (per phone and driver; works without the login cookie for 90 days) ----
    // Stored as { key, userId }.
    async function currentKey() {
        var k = await kvGet('uploadKey');
        return k && k.key ? k : null;
    }

    // Asks the server for a new key with the login cookie. Null = not logged in. Throws when offline.
    async function freshKey() {
        var r = await fetch('/api/driver/upload-key', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'X-App-Version': APP_VERSION }
        });
        if (r.status === 401 || r.status === 404) return null;
        if (!r.ok) throw new Error('server ' + r.status);
        var body = await r.json();
        var old = await currentKey();
        var k = { key: body.key, userId: body.userId };
        await kvSet('uploadKey', k);
        // Waiting items of the same driver move to the new key.
        if (old && old.userId === k.userId) {
            var list = await all();
            for (var i = 0; i < list.length; i++) {
                if (list[i].state === 'waiting' && list[i].key === old.key) await update(list[i].clientId, { key: k.key }, true);
            }
        }
        return k;
    }

    // Pages call this with the logged-in driver: a key of another driver is dropped (his waiting items keep their own key).
    async function checkOwner(userId) {
        if (!userId) return;
        var k = await currentKey();
        if (k && k.userId && k.userId !== userId) await kvSet('uploadKey', null);
        // Part 6b1 kept the key in localStorage: move it over once.
        try {
            var old = g.localStorage && g.localStorage.getItem('tl.uploadKey');
            if (old) {
                g.localStorage.removeItem('tl.uploadKey');
                if (!(await currentKey())) await kvSet('uploadKey', { key: old, userId: userId });
            }
        } catch (e) { }
    }

    // The key a new item is saved with (may be null offline before the first key: it is filled in when sending).
    async function keyForNewItem() {
        var k = await currentKey();
        return k ? k.key : null;
    }

    // ---- Sending ----
    function form(r) {
        var f = new FormData();
        f.append('clientId', r.clientId);
        f.append('kind', r.kind || 'photo');
        f.append('source', r.source);
        f.append('capturedAt', r.capturedAt);
        f.append('appVersion', APP_VERSION);
        if (r.text) f.append('text', r.text);
        if (r.quickPickId) f.append('quickPickId', r.quickPickId);   // part 6d
        if (r.marker) f.append('marker', r.marker);                  // part 8d
        if (r.sourceHash) f.append('sourceHash', r.sourceHash);      // part 10d
        var p = r.gps;
        if (p) {
            f.append('lat', p.lat);
            f.append('lng', p.lng);
            f.append('accuracy', p.accuracy);
            if (p.altitude != null) f.append('altitude', p.altitude);
            if (p.altitudeAccuracy != null) f.append('altitudeAccuracy', p.altitudeAccuracy);
            if (p.heading != null) f.append('heading', p.heading);
            if (p.speed != null) f.append('speed', p.speed);
            f.append('gpsAt', p.at);
        }
        var x = r.exif;
        if (x) {
            if (x.time) f.append('exifTime', x.time);
            if (x.lat != null && x.lng != null) { f.append('exifLat', x.lat); f.append('exifLng', x.lng); }
        }
        if (r.photo) f.append('file', r.photo, 'photo.jpg');
        if (r.thumb) f.append('thumb', r.thumb, 'thumb.jpg');
        if (r.audio) {
            // Part 6e: sent as recorded (WebM on Android, MP4 on iPhone); the server reads the type from the bytes.
            var t = r.audio.type || '';
            f.append('file', r.audio, 'voice.' + (t.indexOf('mp4') >= 0 ? 'm4a' : t.indexOf('ogg') >= 0 ? 'ogg' : 'webm'));
            if (r.duration) f.append('duration', r.duration);
        }
        if (r.video) {
            // Part 6f1: the video itself went up in pieces before; here only how many.
            f.append('chunks', Math.ceil(r.video.size / CHUNK));
            if (r.duration) f.append('duration', r.duration);
        }
        return f;
    }

    function post(key, r) {
        return fetch('/api/driver/media', { method: 'POST', headers: { 'X-Upload-Key': key }, body: form(r) });
    }

    // Part 6f1: sends the video's pieces the server does not have yet. Returns null when all are there,
    // otherwise the response that stopped it (401, 413, 5xx…). Throws when offline.
    async function sendPieces(key, r) {
        var total = Math.ceil(r.video.size / CHUNK);
        var url = '/api/driver/media/chunks/' + r.clientId;
        var st = await fetch(url, { headers: { 'X-Upload-Key': key }, cache: 'no-store' });
        if (!st.ok) return st;
        var info = await st.json().catch(function () { return {}; });
        if (info.done) return null;
        var have = {};
        (info.received || []).forEach(function (i) { have[i] = true; });
        for (var i = 0; i < total; i++) {
            if (have[i]) continue;
            var part = r.video.slice(i * CHUNK, Math.min(r.video.size, (i + 1) * CHUNK));
            // Part 6f1a: sent as a form upload; the web firewall refuses a raw application/octet-stream body (403).
            var fd = new FormData();
            fd.append('part', part, 'part' + i + '.bin');
            var res = await fetch(url + '?index=' + i + '&total=' + total, {
                method: 'POST',
                headers: { 'X-Upload-Key': key },
                body: fd
            });
            if (!res.ok) return res;
            progress = { id: r.clientId, part: (i + 1) / total };
            notify();
        }
        return null;
    }

    // One go with one key: the video's pieces first (part 6f1), then the item.
    async function attempt(key, r) {
        if (r.video) {
            var stop = await sendPieces(key, r);
            if (stop) return stop;
        }
        return post(key, r);
    }

    // One item. Returns { ok, id, noVehicle } | { rejected, error } | { needLogin } | { later, error }. Throws when offline.
    async function sendOne(r) {
        var key = r.key;
        if (!key) {
            var cur = await currentKey() || await freshKey();
            if (!cur) return { needLogin: true };
            key = cur.key;
            await update(r.clientId, { key: key }, true);
        }
        var res = await attempt(key, r);
        if (res.status === 401) {
            // Expired or unknown key. Only renew it when it is this driver's current key, never with another login.
            var now = await currentKey();
            if (now && now.key !== key) return { rejected: true, error: 'The upload key of this item is no longer valid.' };
            var nk = await freshKey();
            if (!nk) return { needLogin: true };
            res = await attempt(nk.key, r);
            if (res.status === 401) return { needLogin: true };
        }
        var body = await res.json().catch(function () { return {}; });
        if (res.ok) return { ok: true, id: body.id, noVehicle: !body.duplicate && !body.vehicle };
        if (res.status === 400 || res.status === 413 || res.status === 415)
            return { rejected: true, error: body.error || 'The server did not accept this item (' + res.status + ').' };
        return { later: true, error: 'Server problem (' + res.status + '). It will try again.' };
    }

    // ---- gps2: polled positions ----
    // Adds one position (from gps.js) to the phone's list, with the driver's current upload key.
    async function addFix(fix) {
        var k = await currentKey();
        fix.key = k ? k.key : null;
        await kvChange('gpsQueue', function (list) {
            list = list || [];
            list.push(fix);
            if (list.length > GPS_MAX) list = list.slice(list.length - GPS_MAX);
            return list;
        });
    }

    function countFixes() {
        return kvGet('gpsQueue').then(function (l) { return (l || []).length; });
    }

    // Takes ids off the list (sent, or refused for good).
    function dropFixes(ids) {
        var gone = {};
        ids.forEach(function (id) { gone[id] = true; });
        return kvChange('gpsQueue', function (list) {
            list = (list || []).filter(function (f) { return !gone[f.id]; });
            return list.length ? list : null;
        });
    }

    // Sends the waiting positions in batches. Returns { sent, left, offline, needLogin }. Never throws.
    var fixesRunning = null;
    function sendFixes() {
        if (!fixesRunning) {
            fixesRunning = runFixes().catch(function () { return { sent: 0, left: -1, offline: true }; })
                .then(function (r) { fixesRunning = null; return r; });
        }
        return fixesRunning;
    }

    async function runFixes() {
        var out = { sent: 0, left: 0, offline: false, needLogin: false };
        var cur = await currentKey();
        for (var round = 0; round < 50; round++) {
            var list = (await kvGet('gpsQueue')) || [];
            if (!list.length) break;
            // Positions saved before the phone had a key go with the current key.
            var key = list[0].key || (cur && cur.key);
            if (!key) {
                cur = await freshKey();
                if (!cur) { out.needLogin = true; out.left = list.length; break; }
                key = cur.key;
            }
            var batch = list.filter(function (f) { return (f.key || (cur && cur.key)) === key; }).slice(0, GPS_BATCH);
            var res;
            try {
                res = await postFixes(key, batch);
                if (res.status === 401 && cur && cur.key === key) {
                    // This driver's key ran out: renew it with the login (only for his own current key).
                    var nk = await freshKey();
                    if (!nk) { out.needLogin = true; out.left = list.length; break; }
                    cur = nk;
                    res = await postFixes(nk.key, batch);
                }
            } catch (e) {
                out.offline = true;
                out.left = list.length;
                break;
            }
            if (res.ok || res.status === 400 || res.status === 401 || res.status === 413) {
                // Stored, or never going to be (bad batch, or another driver's key that is no longer valid): off the list.
                await dropFixes(batch.map(function (f) { return f.id; }));
                if (res.ok) out.sent += batch.length;
                continue;
            }
            out.left = list.length;   // 409 or a server problem: try again next time
            break;
        }
        return out;
    }

    function postFixes(key, batch) {
        return fetch('/api/driver/gps', {
            method: 'POST',
            headers: { 'X-Upload-Key': key, 'Content-Type': 'application/json' },
            body: JSON.stringify({
                fixes: batch.map(function (f) {
                    return {
                        id: f.id, at: f.at, lat: f.lat, lng: f.lng, accuracy: f.accuracy, altitude: f.altitude,
                        altitudeAccuracy: f.altitudeAccuracy, speed: f.speed, heading: f.heading
                    };
                })
            })
        });
    }

    async function cleanup() {
        var limit = Date.now() - KEEP_DAYS * 86400000;
        var list = await all();
        for (var i = 0; i < list.length; i++) {
            var r = list[i];
            if (r.state === 'sent' && Date.parse(r.capturedAt) < limit) {
                await tx('media', 'readwrite', function (s) { return s.delete(r.clientId); });
            }
        }
    }

    async function run() {
        var out = { sent: 0, left: 0, offline: false, needLogin: false, error: null };
        await cleanup();
        var list = (await all())
            .filter(function (r) { return r.state === 'waiting'; })
            .sort(function (a, b) { return a.capturedAt < b.capturedAt ? -1 : 1; });
        for (var i = 0; i < list.length; i++) {
            var r = list[i];
            // Part 8d: a swipe waits out its Undo time.
            if (r.holdUntil && Date.now() < r.holdUntil) {
                out.left++;
                if (!out.heldUntil || r.holdUntil < out.heldUntil) out.heldUntil = r.holdUntil;
                continue;
            }
            // Still waiting for its position on the review screen (the page may close: then it goes without).
            if (r.gpsPending && Date.now() - r.savedAt < GPS_GRACE_MS) {
                out.left++;
                var until = r.savedAt + GPS_GRACE_MS;
                if (!out.heldUntil || until < out.heldUntil) out.heldUntil = until;
                continue;
            }
            r = await get(r.clientId);   // fresh copy (the position may have arrived)
            if (!r || r.state !== 'waiting') continue;
            sending = r.clientId;
            notify();
            var res;
            try {
                res = await sendOne(r);
            } catch (e) {
                out.offline = true;
                out.left += list.length - i;
                break;
            } finally {
                sending = null;
                progress = null;
            }
            if (res.ok) {
                await update(r.clientId, {
                    state: 'sent', photo: null, audio: null, video: null, serverId: res.id, noVehicle: res.noVehicle,
                    sentAt: new Date().toISOString(), error: null, gpsPending: false
                }, true);
                out.sent++;
            } else if (res.rejected) {
                await update(r.clientId, { state: 'rejected', error: res.error }, true);
            } else {
                if (res.needLogin) out.needLogin = true;
                out.error = res.error || null;
                out.left += list.length - i;
                break;
            }
        }
        // gps2: the polled positions go too (also from the service worker, after the app is closed).
        if (!out.offline && !out.needLogin) {
            var gf = await sendFixes();
            if (gf.offline) out.offline = true;
            out.gpsLeft = gf.left > 0 ? gf.left : 0;
        }
        await kvSet('lastRun', { at: Date.now(), offline: out.offline, needLogin: out.needLogin, error: out.error });
        notify();
        return out;
    }

    // Only one sender at a time across pages and the service worker.
    var running = null;
    function sendAll() {
        if (running) return running;
        var locks = g.navigator && g.navigator.locks;
        var p = locks ? locks.request('tl-send', { ifAvailable: true }, function (lock) {
            return lock ? run() : { busy: true };
        }) : run();
        running = Promise.resolve(p).then(function (r) { running = null; retryHeld(r); return r; }, function (e) { running = null; throw e; });
        return running;
    }

    // gpsq1: an item held back while its page waited for a position must still go when that wait is over,
    // whatever page is open (the page that waited may be gone). One timer, at the end of the wait.
    var heldTimer = null;
    function retryHeld(r) {
        if (!r || !r.heldUntil || r.offline || r.needLogin) return;
        if (heldTimer) clearTimeout(heldTimer);
        heldTimer = setTimeout(function () { heldTimer = null; sendAll().catch(function () { }); },
            Math.max(500, r.heldUntil - Date.now() + 300));
    }

    // Asks the service worker to send when the phone has signal again, also after the app is closed (Android Chrome).
    function requestSync() {
        if (!g.navigator || !g.navigator.serviceWorker) return;
        g.navigator.serviceWorker.ready.then(function (reg) {
            if (reg.sync) return reg.sync.register('tl-send');
        }).catch(function () { });
    }

    async function countWaiting() {
        var list = await all();
        return list.filter(function (r) { return r.state === 'waiting'; }).length;
    }

    g.TLQ = {
        APP_VERSION: APP_VERSION,
        all: all, get: get, add: add, update: update, remove: remove,
        kvGet: kvGet, onChange: onChange, sending: function () { return sending; },
        progress: function () { return progress; },
        checkOwner: checkOwner, keyForNewItem: keyForNewItem,
        sendAll: sendAll, requestSync: requestSync, countWaiting: countWaiting,
        addFix: addFix, sendFixes: sendFixes, countFixes: countFixes
    };
})(self);