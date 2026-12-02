// Part 6b1: in-app camera + GPS, review screen, media list. Sends straight to the server while online.
// The offline queue (IndexedDB, waiting list) comes in 6b2: for now an unsent photo lives only while this page is open.
(function () {
    'use strict';

    // ---- Settings (one place, until the global/company setting exists) ----
    var APP_VERSION = '6b1';
    var PHOTO_MAX = 2048;   // long side in pixels
    var PHOTO_Q = 0.8;      // JPEG quality
    var THUMB_MAX = 480;
    var THUMB_Q = 0.75;
    var GPS_FRESH_MS = 30000;   // a fix younger than this is used at once
    var GPS_GOOD_M = 30;        // accuracy for a green badge
    var GPS_WAIT_MS = 10000;    // no fresh fix at the shutter: wait this long on the review screen

    var ME_KEY = 'tl.driver.me';
    var KEY_KEY = 'tl.uploadKey';
    var $ = function (id) { return document.getElementById(id); };

    // ---- Small helpers ----
    function uuid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        var b = crypto.getRandomValues(new Uint8Array(16));
        b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80;
        var h = Array.prototype.map.call(b, function (x) { return ('0' + x.toString(16)).slice(-2); }).join('');
        return h.slice(0, 8) + '-' + h.slice(8, 12) + '-' + h.slice(12, 16) + '-' + h.slice(16, 20) + '-' + h.slice(20);
    }
    function pad(n) { return (n < 10 ? '0' : '') + n; }
    // A time without a zone, as the photo's EXIF wrote it ("2026-12-02T14:32:10").
    function localIso(d) {
        return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()) +
            'T' + pad(d.getHours()) + ':' + pad(d.getMinutes()) + ':' + pad(d.getSeconds());
    }
    function num(v) { return typeof v === 'number' && isFinite(v) ? v : null; }
    function icon(name) {
        return '<svg class="bi" aria-hidden="true"><use href="/images/icons.svg#' + name + '"></use></svg>';
    }
    function el(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text !== undefined && text !== null) e.textContent = text;
        return e;
    }
    var fmtTime = new Intl.DateTimeFormat('en-ZA', { timeZone: 'Africa/Johannesburg', hour: '2-digit', minute: '2-digit', hour12: false });
    var fmtDay = new Intl.DateTimeFormat('en-ZA', { timeZone: 'Africa/Johannesburg', day: 'numeric', month: 'short' });
    var fmtKey = new Intl.DateTimeFormat('en-CA', { timeZone: 'Africa/Johannesburg' });
    function when(d) {
        return (fmtKey.format(d) === fmtKey.format(new Date()) ? 'Today' : fmtDay.format(d)) + ' ' + fmtTime.format(d);
    }
    function toLogin() { location.href = '/driver/login?ReturnUrl=%2Fdriver%2Fcapture'; }

    // ---- The driver and his vehicle (decision B2: no vehicle, no camera) ----
    var me = null;
    try { me = JSON.parse(localStorage.getItem(ME_KEY)); } catch (e) { }
    function hasVehicle() { return !!(me && me.vehicle); }

    function applyVehicle() {
        $('vehicleText').textContent = hasVehicle() ? me.vehicle : 'No vehicle';
        $('another').disabled = !hasVehicle();
        var canChoose = !!(me && me.canChoose);
        $('blockedLink').hidden = !canChoose;
        $('blockedText').textContent = canChoose
            ? 'Photos are always saved with your vehicle. Choose yours first.'
            : 'Photos are always saved with your vehicle. Ask your office to link one to you.';
        if (!hasVehicle() && view === 'viewCamera') show('viewBlocked');
        else if (hasVehicle() && view === 'viewBlocked') show('viewCamera');
    }

    function refreshMe() {
        return fetch('/api/driver/me', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) {
            if (r.status === 401 || r.status === 404) { toLogin(); return null; }
            return r.ok ? r.json() : null;
        }).then(function (d) {
            if (!d) return;
            me = d;
            try { localStorage.setItem(ME_KEY, JSON.stringify(d)); } catch (e) { }
            applyVehicle();
        }).catch(function () { });
    }

    // ---- Views ----
    var view = null;
    var VIEWS = ['viewBlocked', 'viewList', 'viewCamera', 'viewReview'];
    function show(id) {
        view = id;
        VIEWS.forEach(function (v) { $(v).hidden = v !== id; });
        document.body.classList.toggle('tl-noscroll', id === 'viewCamera' || id === 'viewReview');
        if (id === 'viewCamera') startCamera(); else stopCamera();
        if (id === 'viewList') loadList();
    }
    function openCamera() { show(hasVehicle() ? 'viewCamera' : 'viewBlocked'); }

    document.addEventListener('click', function (e) {
        var b = e.target.closest && e.target.closest('[data-go]');
        if (!b) return;
        if (b.getAttribute('data-go') === 'list') show('viewList');
    });
    $('another').addEventListener('click', openCamera);

    // ---- GPS: watched while the page is open, so a fix is usually ready at the shutter ----
    var fix = null, gpsError = null, watchId = null, fixWaiters = [];

    function startGps() {
        if (!navigator.geolocation) { gpsError = 'This phone gives no position.'; badge(); return; }
        if (watchId !== null) return;
        watchId = navigator.geolocation.watchPosition(function (p) {
            fix = p;
            gpsError = null;
            badge();
            fixWaiters.splice(0).forEach(function (f) { f(p); });
        }, function (e) {
            gpsError = e.code === 1 ? 'Location is blocked for TransLog. Allow it in the phone settings.' : null;
            badge();
        }, { enableHighAccuracy: true, maximumAge: 0, timeout: 30000 });
    }
    function stopGps() {
        if (watchId !== null && navigator.geolocation) navigator.geolocation.clearWatch(watchId);
        watchId = null;
    }
    function freshFix() { return fix && Date.now() - fix.timestamp <= GPS_FRESH_MS ? fix : null; }
    // The next position from the watch, or null after ms.
    function nextFix(ms) {
        return new Promise(function (resolve) {
            var done = false;
            var take = function (p) { if (!done) { done = true; resolve(p); } };
            fixWaiters.push(take);
            setTimeout(function () {
                var i = fixWaiters.indexOf(take);
                if (i >= 0) fixWaiters.splice(i, 1);
                take(null);
            }, ms);
        });
    }
    function gpsColour(p) {
        if (!p) return 'red';
        return p.coords.accuracy <= GPS_GOOD_M ? 'green' : 'orange';
    }
    function badge() {
        var f = freshFix(), c = gpsColour(f);
        if (f && Date.now() - f.timestamp > 15000) c = 'orange'; // getting old
        $('gpsBadge').className = 'tl-gps tl-gps-' + c;
        $('gpsBadgeText').textContent = f ? 'GPS ±' + Math.round(f.coords.accuracy) + ' m' : (gpsError ? 'GPS blocked' : 'No GPS');
    }
    setInterval(badge, 3000);

    // ---- Camera ----
    var stream = null, track = null, imageCapture = null, starting = false, busy = false;
    var video = $('camVideo');

    function camMessage(text) {
        $('camMsg').hidden = !text;
        $('camMsgText').textContent = text || '';
    }

    async function startCamera() {
        if (stream || starting) return;
        starting = true;
        camMessage(null);
        $('shutter').disabled = true;
        try {
            if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia)
                throw { name: 'NoCamera' };
            var s = await navigator.mediaDevices.getUserMedia({
                audio: false,
                video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1080 } }
            });
            if (view !== 'viewCamera' || document.hidden) { s.getTracks().forEach(function (t) { t.stop(); }); return; }
            stream = s;
            track = s.getVideoTracks()[0];
            video.srcObject = s;
            await video.play().catch(function () { });
            imageCapture = null;
            if ('ImageCapture' in window) { try { imageCapture = new ImageCapture(track); } catch (e) { } }
            setupTorch();
            $('shutter').disabled = false;
        } catch (e) {
            var n = e && e.name;
            camMessage(n === 'NotAllowedError' ? 'The camera is blocked for TransLog. Allow it in the phone settings, or use the phone camera.'
                : n === 'NotFoundError' || n === 'NoCamera' ? 'No camera found in the app. Use the phone camera.'
                : 'The camera did not start. Close other camera apps and try again, or use the phone camera.');
        } finally {
            starting = false;
        }
    }

    function stopCamera() {
        if (stream) stream.getTracks().forEach(function (t) { t.stop(); });
        stream = null; track = null; imageCapture = null;
        video.srcObject = null;
        $('torch').hidden = true;
        $('torch').setAttribute('aria-pressed', 'false');
    }

    // Light (torch), only on phones that offer it.
    function setupTorch() {
        var caps = {};
        try { caps = track.getCapabilities ? track.getCapabilities() : {}; } catch (e) { }
        $('torch').hidden = !caps.torch;
        $('torch').setAttribute('aria-pressed', 'false');
    }
    $('torch').addEventListener('click', function () {
        if (!track) return;
        var on = this.getAttribute('aria-pressed') !== 'true';
        var btn = this;
        track.applyConstraints({ advanced: [{ torch: on }] })
            .then(function () { btn.setAttribute('aria-pressed', on ? 'true' : 'false'); })
            .catch(function () { btn.hidden = true; });
    });

    function decode(blob) {
        return createImageBitmap(blob, { imageOrientation: 'from-image' })
            .catch(function () { return createImageBitmap(blob); });
    }

    // A still from the camera: a full photo where the phone allows it, otherwise the preview frame.
    async function grab() {
        var portrait = video.videoHeight > video.videoWidth;
        if (imageCapture) {
            try {
                var blob = await imageCapture.takePhoto();
                var bmp = await decode(blob);
                // Some phones hand the photo over sideways: turn it to match what the driver saw.
                var rotate = video.videoWidth > 0 && bmp.width !== bmp.height && (bmp.height > bmp.width) !== portrait;
                return { bitmap: bmp, rotate: rotate };
            } catch (e) { /* fall back to the preview frame */ }
        }
        return { bitmap: await createImageBitmap(video), rotate: false };
    }

    // Draws the picture at most max pixels on the long side (turned a quarter right when asked) and makes a JPEG.
    function encode(bmp, max, quality, rotate) {
        var s = Math.min(1, max / Math.max(bmp.width, bmp.height));
        var w = Math.round(bmp.width * s), h = Math.round(bmp.height * s);
        var c = document.createElement('canvas');
        c.width = rotate ? h : w;
        c.height = rotate ? w : h;
        var g = c.getContext('2d');
        if (rotate) { g.translate(c.width, 0); g.rotate(Math.PI / 2); }
        g.drawImage(bmp, 0, 0, w, h);
        return new Promise(function (resolve, reject) {
            c.toBlob(function (b) { b ? resolve(b) : reject(new Error('no jpeg')); }, 'image/jpeg', quality);
        });
    }

    async function makeItem(bmp, rotate, source, capturedAt, gps, exif) {
        try {
            var photo = await encode(bmp, PHOTO_MAX, PHOTO_Q, rotate);
            var thumb = await encode(bmp, THUMB_MAX, THUMB_Q, rotate);
        } finally {
            if (bmp.close) bmp.close();
        }
        return {
            clientId: uuid(), source: source, capturedAt: capturedAt, gps: gps, exif: exif,
            photo: photo, photoUrl: URL.createObjectURL(photo),
            thumb: thumb, thumbUrl: URL.createObjectURL(thumb),
            text: '', state: 'review', gpsReady: null, waitingGps: false, error: null
        };
    }

    $('shutter').addEventListener('click', async function () {
        if (!track || busy) return;
        busy = true;
        $('shutter').disabled = true;
        var capturedAt = new Date();
        var gps = freshFix();
        var flash = $('camFlash');
        flash.classList.add('on');
        setTimeout(function () { flash.classList.remove('on'); }, 60);
        $('camBusy').hidden = false;
        try {
            var g = await grab();
            openReview(await makeItem(g.bitmap, g.rotate, 'camera', capturedAt, gps, null));
        } catch (e) {
            camMessage('The photo could not be taken. Try again, or use the phone camera.');
        } finally {
            busy = false;
            $('camBusy').hidden = true;
            $('shutter').disabled = !track;
        }
    });

    // Phone camera and gallery: read the photo's own time and place (EXIF) on the phone, then the same review.
    async function fromFile(file, source) {
        if (!file) return;
        var capturedAt = new Date();
        var gps = freshFix();
        var exif = null;
        $('camBusy').hidden = false;
        try {
            if (window.exifr) {
                var x = await exifr.parse(file, { tiff: true, exif: true, gps: true }).catch(function () { return null; });
                if (x) {
                    var t = x.DateTimeOriginal || x.CreateDate || x.ModifyDate;
                    exif = {
                        time: t instanceof Date && !isNaN(t) ? localIso(t) : null,
                        lat: num(x.latitude),
                        lng: num(x.longitude)
                    };
                }
            }
            var bmp = await decode(file);
            openReview(await makeItem(bmp, false, source, capturedAt, gps, exif));
        } catch (e) {
            if (view !== 'viewCamera') show('viewCamera');
            camMessage('That photo could not be opened. Try another one.');
        } finally {
            $('camBusy').hidden = true;
        }
    }
    document.querySelectorAll('input[type=file][data-source]').forEach(function (inp) {
        inp.addEventListener('change', function () {
            var f = this.files && this.files[0];
            var src = this.getAttribute('data-source');
            this.value = '';
            fromFile(f, src);
        });
    });

    // ---- Review ----
    var current = null, ignorePop = false, gpsTimer = null;

    function openReview(item) {
        current = item;
        $('rvImg').src = item.photoUrl;
        $('rvText').value = '';
        show('viewReview');
        // The phone's Back button on the review screen discards and returns to the camera.
        history.pushState({ tl: 'review' }, '');
        if (!item.gps) waitForGps(item);
        reviewGps();
    }

    // Decision G1: no fresh fix at the shutter, so wait up to 10 s here (the driver can type meanwhile).
    function waitForGps(item) {
        item.waitingGps = true;
        item.gpsUntil = Date.now() + GPS_WAIT_MS;
        item.gpsReady = nextFix(GPS_WAIT_MS).then(function (p) {
            if (p) item.gps = p;
            item.waitingGps = false;
            reviewGps();
            render();
        });
        clearInterval(gpsTimer);
        gpsTimer = setInterval(function () {
            reviewGps();
            if (!item.waitingGps) clearInterval(gpsTimer);
        }, 500);
    }

    function reviewGps() {
        var item = current, box = $('rvGps');
        if (!item) return;
        if (item.gps) {
            box.className = 'small mb-2 tl-gps-text-' + gpsColour(item.gps);
            box.innerHTML = icon('geo-alt-fill') + ' Position found (±' + Math.round(item.gps.coords.accuracy) + ' m)';
        } else if (item.waitingGps) {
            var left = Math.max(0, Math.ceil((item.gpsUntil - Date.now()) / 1000));
            box.className = 'small mb-2 tl-gps-text-orange';
            box.innerHTML = icon('hourglass-split') + ' Getting position… ' + left + ' s';
        } else {
            box.className = 'small mb-2 tl-gps-text-red';
            box.innerHTML = icon('exclamation-triangle') + ' No position. ' +
                (gpsError || 'Check that location is on.') + ' The photo will be sent without it.';
        }
    }

    function leaveReview() {
        current = null;
        clearInterval(gpsTimer);
        $('rvImg').removeAttribute('src');
        ignorePop = true;
        history.back();
    }

    $('discard').addEventListener('click', function () {
        if (!current) return;
        URL.revokeObjectURL(current.photoUrl);
        URL.revokeObjectURL(current.thumbUrl);
        leaveReview();
        openCamera();
    });

    $('send').addEventListener('click', function () {
        if (!current) return;
        var item = current;
        item.text = $('rvText').value.trim();
        URL.revokeObjectURL(item.photoUrl);
        item.photoUrl = null;
        items.unshift(item);
        leaveReview();
        show('viewList');      // decision K2: straight to the list, the item shows its own state
        queue(item);
    });

    window.addEventListener('popstate', function () {
        if (ignorePop) { ignorePop = false; return; }
        if (view === 'viewReview' && current) {
            URL.revokeObjectURL(current.photoUrl);
            URL.revokeObjectURL(current.thumbUrl);
            current = null;
            clearInterval(gpsTimer);
            openCamera();
        }
    });

    // ---- Sending (one at a time) ----
    var items = [];          // what this visit took, newest first
    var chain = Promise.resolve();

    async function getKey(fresh) {
        var k = null;
        try { k = localStorage.getItem(KEY_KEY); } catch (e) { }
        if (k && !fresh) return k;
        var r = await fetch('/api/driver/upload-key', {
            method: 'POST',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'X-App-Version': APP_VERSION },
            credentials: 'same-origin'
        });
        if (r.status === 401 || r.status === 404) throw new Error('Log in again to send.');
        if (!r.ok) throw new Error('Could not get an upload key (' + r.status + ').');
        k = (await r.json()).key;
        try { localStorage.setItem(KEY_KEY, k); } catch (e) { }
        return k;
    }

    function form(item) {
        var f = new FormData();
        f.append('clientId', item.clientId);
        f.append('source', item.source);
        f.append('capturedAt', item.capturedAt.toISOString());
        f.append('appVersion', APP_VERSION);
        if (item.text) f.append('text', item.text);
        var p = item.gps;
        if (p) {
            var c = p.coords;
            f.append('lat', c.latitude);
            f.append('lng', c.longitude);
            f.append('accuracy', c.accuracy);
            if (c.altitude != null) f.append('altitude', c.altitude);
            if (c.altitudeAccuracy != null) f.append('altitudeAccuracy', c.altitudeAccuracy);
            if (c.heading != null && !isNaN(c.heading)) f.append('heading', c.heading);
            if (c.speed != null && !isNaN(c.speed)) f.append('speed', c.speed);
            f.append('gpsAt', new Date(p.timestamp).toISOString());
        }
        if (item.exif) {
            if (item.exif.time) f.append('exifTime', item.exif.time);
            if (item.exif.lat != null && item.exif.lng != null) {
                f.append('exifLat', item.exif.lat);
                f.append('exifLng', item.exif.lng);
            }
        }
        f.append('file', item.photo, 'photo.jpg');
        f.append('thumb', item.thumb, 'thumb.jpg');
        return f;
    }

    function post(key, item) {
        return fetch('/api/driver/media', { method: 'POST', headers: { 'X-Upload-Key': key }, body: form(item) });
    }

    async function upload(item) {
        try {
            if (item.gpsReady) await item.gpsReady;
            item.state = 'sending';
            render();
            var key = await getKey(false);
            var r = await post(key, item);
            if (r.status === 401) {
                // Key unknown or expired: get a new one and try once more.
                key = await getKey(true);
                r = await post(key, item);
            }
            var body = await r.json().catch(function () { return {}; });
            if (!r.ok) throw new Error(body.error || ('Sending failed (' + r.status + ').'));
            item.state = 'sent';
            item.id = body.id;
            item.noVehicle = !body.duplicate && !body.vehicle;
            item.photo = null;   // the server has it now
        } catch (e) {
            item.state = 'failed';
            item.error = !navigator.onLine || e instanceof TypeError ? 'No connection. Tap Retry when you have signal.'
                : (e.message || 'Sending failed.');
        }
        render();
    }

    function queue(item) {
        item.state = item.waitingGps ? 'gps' : 'queued';
        item.error = null;
        render();
        chain = chain.then(function () { return upload(item); });
    }

    // Unsent photos are lost when the page closes (until 6b2): warn first.
    window.addEventListener('beforeunload', function (e) {
        var open = current || items.some(function (i) { return i.state !== 'sent'; });
        if (open) { e.preventDefault(); e.returnValue = ''; }
    });

    // ---- The list ----
    var serverRows = [];

    function loadList() {
        fetch('/api/driver/media/recent', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) {
            if (r.status === 401 || r.status === 404) { toLogin(); return null; }
            if (!r.ok) throw new Error();
            return r.json();
        }).then(function (d) {
            if (!d) return;
            serverRows = d.items || [];
            $('listNote').hidden = true;
            render();
        }).catch(function () {
            $('listNote').textContent = 'No connection: only photos from this visit are shown.';
            $('listNote').hidden = false;
            render();
        });
    }

    function render() {
        var mine = {};
        items.forEach(function (i) { mine[i.clientId] = true; });
        var rows = items.map(function (i) {
            return {
                local: i, time: i.capturedAt, thumb: i.thumbUrl, text: i.text,
                hasGps: !!i.gps || i.waitingGps, noVehicle: !!i.noVehicle, gallery: i.source === 'gallery'
            };
        });
        serverRows.forEach(function (s) {
            if (mine[s.clientId]) return;
            rows.push({
                id: s.id, time: new Date(s.capturedAt),
                thumb: '/files/media/' + s.id + (s.hasThumb ? '?thumb=1' : ''),
                text: s.text, hasGps: s.hasGps, noVehicle: !s.vehicle, gallery: s.gallery
            });
        });
        rows.sort(function (a, b) { return b.time - a.time; });

        var list = $('list');
        list.textContent = '';
        $('listEmpty').hidden = rows.length > 0;
        rows.forEach(function (r) { list.appendChild(row(r)); });
    }

    function row(r) {
        var box = el('div', 'tl-mrow');

        var tb = el('button', 'tl-mthumb');
        tb.type = 'button';
        tb.setAttribute('aria-label', 'Show photo');
        var img = el('img');
        img.src = r.thumb;
        img.alt = '';
        img.loading = 'lazy';
        tb.appendChild(img);
        tb.addEventListener('click', function () { openViewer(r); });
        box.appendChild(tb);

        var mid = el('div', 'flex-grow-1 min-w-0');
        mid.appendChild(el('div', 'fw-semibold', when(r.time)));
        if (r.text) mid.appendChild(el('div', 'small text-secondary text-truncate', r.text));
        var tags = el('div', 'tl-mtags');
        if (!r.hasGps) tags.appendChild(tag('geo-alt-fill', 'No GPS', 'text-warning'));
        if (r.noVehicle) tags.appendChild(tag('truck', 'No vehicle', 'text-warning'));
        if (r.gallery) tags.appendChild(tag('images', 'Gallery', 'text-secondary'));
        if (tags.childNodes.length) mid.appendChild(tags);
        box.appendChild(mid);

        var st = el('div', 'tl-mstatus');
        var i = r.local;
        if (!i || i.state === 'sent') {
            st.innerHTML = '<span class="text-success">' + icon('check-lg') + ' Sent</span>';
        } else if (i.state === 'failed') {
            st.innerHTML = '<div class="text-danger fw-semibold">' + icon('exclamation-triangle') + ' Failed</div>';
            var err = el('div', 'small text-secondary', i.error);
            err.style.maxWidth = '9rem';
            st.appendChild(err);
            var retry = el('button', 'btn btn-sm btn-tl mt-1');
            retry.type = 'button';
            retry.innerHTML = icon('arrow-repeat') + ' Retry';
            retry.addEventListener('click', function () { queue(i); });
            st.appendChild(retry);
        } else if (i.state === 'gps' && i.waitingGps) {
            st.innerHTML = '<span class="text-warning">' + icon('hourglass-split') + ' Getting position…</span>';
        } else {
            st.innerHTML = '<span class="text-info"><span class="spinner-border spinner-border-sm"></span> Sending</span>';
        }
        box.appendChild(st);
        return box;
    }

    function tag(name, text, cls) {
        var t = el('span', 'tl-mtag ' + cls);
        t.innerHTML = icon(name);
        t.appendChild(document.createTextNode(text));
        return t;
    }

    // ---- Big view ----
    var viewerUrl = null;
    function openViewer(r) {
        var src;
        if (r.local && r.local.photo) {
            viewerUrl = URL.createObjectURL(r.local.photo);
            src = viewerUrl;
        } else if (r.local && r.local.id) {
            src = '/files/media/' + r.local.id;
        } else if (r.id) {
            src = '/files/media/' + r.id;
        } else {
            src = r.thumb;
        }
        $('viewerImg').src = src;
        $('viewer').hidden = false;
        document.body.classList.add('tl-noscroll');
    }
    $('viewerClose').addEventListener('click', function () {
        $('viewer').hidden = true;
        $('viewerImg').removeAttribute('src');
        if (viewerUrl) { URL.revokeObjectURL(viewerUrl); viewerUrl = null; }
        document.body.classList.toggle('tl-noscroll', view === 'viewCamera' || view === 'viewReview');
    });

    // ---- Battery: camera and GPS off while the app is in the background ----
    document.addEventListener('visibilitychange', function () {
        if (document.hidden) {
            stopCamera();
            stopGps();
        } else {
            startGps();
            if (view === 'viewCamera') startCamera();
        }
    });

    // ---- Start ----
    startGps();
    badge();
    var wantList = new URLSearchParams(location.search).get('view') === 'list';
    function start() {
        applyVehicle();
        if (wantList) show('viewList'); else openCamera();
    }
    if (me) {
        start();
        refreshMe();
    } else {
        refreshMe().then(start);
    }
})();
