// Part 6b1 + 6b2: in-app camera + GPS, review screen, media list, offline queue. Part 6c: text notes. Part 6d: quick picks. Part 6e: voice notes. Part 6f1: video (and the camera switch fixed).
// Every photo is saved on the phone (queue.js, IndexedDB) the moment the driver taps Send, then sent when there is
// signal: by this page (on open, when signal returns, every 30 s) and by the service worker (Background Sync).
(function () {
    'use strict';

    // ---- Settings (one place, until the global/company setting exists) ----
    var PHOTO_MAX = 2048;   // long side in pixels
    var PHOTO_Q = 0.8;      // JPEG quality
    var THUMB_MAX = 480;
    var THUMB_Q = 0.75;
    var GPS_FRESH_MS = 30000;   // a fix younger than this is used at once
    var GPS_GOOD_M = 30;        // accuracy for a green badge
    var GPS_WAIT_MS = 10000;    // no fresh fix at the shutter: wait this long
    var SEND_EVERY_MS = 30000;

    var ME_KEY = 'tl.driver.me';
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
        $('anotherText').disabled = !hasVehicle();
        $('anotherVoice').disabled = !hasVehicle();
        $('anotherVideo').disabled = !hasVehicle();
        var canChoose = !!(me && me.canChoose);
        $('blockedLink').hidden = !canChoose;
        $('blockedText').textContent = canChoose
            ? 'Everything you send is saved with your vehicle. Choose yours first.'
            : 'Everything you send is saved with your vehicle. Ask your office to link one to you.';
        if (!hasVehicle() && (view === 'viewCamera' || view === 'viewText' || view === 'viewVoice')) { blockedFor = view; show('viewBlocked'); }
        else if (hasVehicle() && view === 'viewBlocked') show(blockedFor || 'viewCamera');
    }

    function refreshMe() {
        return fetch('/api/driver/me', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) {
            if (r.status === 401 || r.status === 404) { loggedOut = true; renderNote(); return null; }
            return r.ok ? r.json() : null;
        }).then(function (d) {
            if (!d) return;
            loggedOut = false;
            me = d;
            try { localStorage.setItem(ME_KEY, JSON.stringify(d)); } catch (e) { }
            TLQ.checkOwner(d.id).catch(function () { });
            applyVehicle();
            loadPicks();
        }).catch(function () { });
    }

    // ---- Part 6d: quick picks. Optional, one per item, tap again to unpick. Kept on the phone for offline use. ----
    var PICKS_KEY = 'tl.driver.picks';
    var picks = { photo: [], video: [], text: [] };
    var rvPick = null, txPick = null;   // { id, text } or null

    function cachedPicks() {
        try {
            var c = JSON.parse(localStorage.getItem(PICKS_KEY));
            // Never another driver's list (another login on this phone).
            if (c && c.picks && (!me || !c.userId || c.userId === me.id)) picks = c.picks;
        } catch (e) { }
    }

    function loadPicks() {
        return fetch('/api/driver/quickpicks', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) { return r.ok ? r.json() : null; }).then(function (p) {
            if (!p) return;
            picks = p;
            try { localStorage.setItem(PICKS_KEY, JSON.stringify({ userId: me && me.id, picks: p })); } catch (e) { }
            if (view === 'viewReview') drawReviewPicks();
            if (view === 'viewText') drawTextPicks();
            if (view === 'viewVReview') drawVideoPicks();
        }).catch(function () { });
    }

    function drawPicks(boxId, list, selected, onPick) {
        var box = $(boxId);
        box.textContent = '';
        list = list || [];
        box.hidden = list.length === 0;   // no picks set up by the office: no row at all
        list.forEach(function (p) {
            var on = !!selected && selected.id === p.id;
            var b = el('button', 'tl-pick', p.text);
            b.type = 'button';
            b.setAttribute('aria-pressed', on ? 'true' : 'false');
            b.addEventListener('click', function () { onPick(on ? null : { id: p.id, text: p.text }); });
            box.appendChild(b);
        });
    }
    function drawReviewPicks() {
        drawPicks('rvPicks', picks.photo, rvPick, function (p) { rvPick = p; drawReviewPicks(); });
    }
    function drawTextPicks() {
        drawPicks('txPicks', picks.text, txPick, function (p) { txPick = p; drawTextPicks(); textChanged(); });
    }

    // ---- Views ----
    var view = null, blockedFor = null;
    var VIEWS = ['viewBlocked', 'viewList', 'viewCamera', 'viewReview', 'viewText', 'viewVoice', 'viewVReview'];
    function show(id) {
        view = id;
        VIEWS.forEach(function (v) { $(v).hidden = v !== id; });
        document.body.classList.toggle('tl-noscroll', id === 'viewCamera' || id === 'viewReview' || id === 'viewVReview');
        // Part 6f1: leaving the camera while recording throws the recording away (Close button).
        if (id !== 'viewCamera' && vr.rec) { vr.discard = true; stopRecording(); }
        if (id !== 'viewVReview') $('vrVideo').pause();
        if (id === 'viewCamera') startCamera(); else stopCamera();
        if (id !== 'viewVoice') voiceReset();   // part 6e: never leave the microphone on
        if (id !== 'viewList') stopListAudio();
        if (id === 'viewList') { render(); loadList(); }
    }
    function openCamera() { setCamMode('photo'); blockedFor = 'viewCamera'; show(hasVehicle() ? 'viewCamera' : 'viewBlocked'); }
    // Part 6f1: the same camera screen, recording video.
    function openVideo() { setCamMode('video'); blockedFor = 'viewCamera'; show(hasVehicle() ? 'viewCamera' : 'viewBlocked'); }
    function openText() {
        blockedFor = 'viewText';
        if (!hasVehicle()) { show('viewBlocked'); return; }
        $('txText').value = '';
        txPick = null;
        drawTextPicks();
        $('txError').hidden = true;
        textChanged();
        show('viewText');
        $('txText').focus();
    }

    document.addEventListener('click', function (e) {
        var b = e.target.closest && e.target.closest('[data-go]');
        if (!b) return;
        if (b.getAttribute('data-go') === 'list') show('viewList');
    });
    $('another').addEventListener('click', openCamera);
    $('anotherText').addEventListener('click', openText);
    $('anotherVoice').addEventListener('click', function () { openVoice(); });
    $('anotherVideo').addEventListener('click', openVideo);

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
    // A position as plain data (the phone's own object cannot be stored).
    function plain(p) {
        if (!p) return null;
        var c = p.coords;
        return {
            lat: c.latitude, lng: c.longitude, accuracy: c.accuracy,
            altitude: num(c.altitude), altitudeAccuracy: num(c.altitudeAccuracy),
            heading: num(c.heading), speed: num(c.speed),
            at: new Date(p.timestamp).toISOString()
        };
    }
    function gpsColour(accuracy) {
        if (accuracy == null) return 'red';
        return accuracy <= GPS_GOOD_M ? 'green' : 'orange';
    }
    function badge() {
        var f = freshFix(), c = gpsColour(f ? f.coords.accuracy : null);
        if (f && Date.now() - f.timestamp > 15000) c = 'orange'; // getting old
        $('gpsBadge').className = 'tl-gps tl-gps-' + c;
        $('gpsBadgeText').textContent = f ? 'GPS ±' + Math.round(f.coords.accuracy) + ' m' : (gpsError ? 'GPS blocked' : 'No GPS');
    }
    setInterval(badge, 3000);

    // ---- Camera ----
    var stream = null, track = null, imageCapture = null, starting = false, busy = false;
    var facing = 'environment';   // back camera; the switch button turns to 'user' (selfie) and back
    var caps = {}, cameraCount = 0;
    var leftDeviceId = null;      // part 6f1 fix: the camera just switched away from (some phones ignore facingMode)
    var camMode = 'photo';        // part 6f1: 'photo' | 'video' (sound on, 480p, red button)

    function setCamMode(mode) {
        if (mode === camMode) return;
        camMode = mode;
        stopCamera();   // the stream differs (sound, size), so it starts again
        var v = mode === 'video';
        $('viewCamera').classList.toggle('tl-vmode', v);
        $('viewCamera').setAttribute('aria-label', v ? 'Video camera' : 'Camera');
        $('shutter').setAttribute('aria-label', v ? 'Start recording' : 'Take photo');
    }

    // Part 6f1 fix for the camera switch: ask for the side by name ("exact"), and when the phone will not, take
    // another camera by its id. An "ideal" side alone was ignored by some phones, so the switch did nothing.
    async function openStream() {
        var size = camMode === 'video'
            ? { width: { ideal: 854 }, height: { ideal: 480 }, frameRate: { ideal: 30, max: 30 } }
            : { width: { ideal: 1920 }, height: { ideal: 1080 } };
        var audio = camMode === 'video' ? { echoCancellation: true, noiseSuppression: true } : false;
        function ask(v) { return navigator.mediaDevices.getUserMedia({ audio: audio, video: Object.assign(v, size) }); }
        try {
            return await ask({ facingMode: { exact: facing } });
        } catch (e) {
            if (e && e.name === 'NotAllowedError') throw e;
        }
        if (leftDeviceId && navigator.mediaDevices.enumerateDevices) {
            try {
                var cams = (await navigator.mediaDevices.enumerateDevices()).filter(function (d) {
                    return d.kind === 'videoinput' && d.deviceId && d.deviceId !== leftDeviceId;
                });
                var words = facing === 'user' ? /front|user|selfie|face/i : /back|rear|environment|world/i;
                var pickCam = cams.filter(function (d) { return words.test(d.label); })[0] || cams[0];
                if (pickCam) return await ask({ deviceId: { exact: pickCam.deviceId } });
            } catch (e) {
                if (e && e.name === 'NotAllowedError') throw e;
            }
        }
        return ask({ facingMode: { ideal: facing } });
    }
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
            var s = await openStream();
            if (view !== 'viewCamera' || document.hidden) { s.getTracks().forEach(function (t) { t.stop(); }); return; }
            stream = s;
            track = s.getVideoTracks()[0];
            video.srcObject = s;
            // Mirror the preview for the selfie camera (by what the phone says it opened, when it says).
            var st = {};
            try { st = track.getSettings ? track.getSettings() : {}; } catch (e) { }
            if (st.facingMode === 'user' || st.facingMode === 'environment') facing = st.facingMode;
            video.classList.toggle('tl-mirror', facing === 'user');
            await video.play().catch(function () { });
            caps = {};
            try { caps = track.getCapabilities ? track.getCapabilities() : {}; } catch (e) { }
            countCameras();
            imageCapture = null;
            if ('ImageCapture' in window) { try { imageCapture = new ImageCapture(track); } catch (e) { } }
            setupTorch();
            $('shutter').disabled = false;
        } catch (e) {
            var n = e && e.name;
            if (camMode === 'video') {
                camMessage(n === 'NotAllowedError' ? 'The camera or microphone is blocked for TransLog. Allow both in the phone settings.'
                    : 'The video camera did not start. Close other camera apps and try again.');
                return;
            }
            camMessage(n === 'NotAllowedError' ? 'The camera is blocked for TransLog. Allow it in the phone settings, or use the phone camera.'
                : n === 'NotFoundError' || n === 'NoCamera' ? 'No camera found in the app. Use the phone camera.'
                : 'The camera did not start. Close other camera apps and try again, or use the phone camera.');
        } finally {
            starting = false;
        }
    }

    function stopCamera() {
        if (stream) stream.getTracks().forEach(function (t) { t.stop(); });
        stream = null; track = null; imageCapture = null; caps = {};
        video.srcObject = null;
        $('torch').hidden = true;
        $('torch').setAttribute('aria-pressed', 'false');
    }

    // Switch between back and selfie camera: the button shows only when the phone has more than one camera.
    function countCameras() {
        if (cameraCount || !navigator.mediaDevices.enumerateDevices) { $('switchCam').hidden = cameraCount < 2; return; }
        navigator.mediaDevices.enumerateDevices().then(function (list) {
            cameraCount = list.filter(function (d) { return d.kind === 'videoinput'; }).length;
            $('switchCam').hidden = cameraCount < 2;
        }).catch(function () { });
    }
    $('switchCam').addEventListener('click', function () {
        if (starting || busy || vr.rec) return;
        leftDeviceId = null;
        try { leftDeviceId = track && track.getSettings ? track.getSettings().deviceId || null : null; } catch (e) { }
        facing = facing === 'environment' ? 'user' : 'environment';
        stopCamera();
        // Give the phone a moment to let go of the camera before opening the other one.
        setTimeout(startCamera, 150);
    });

    // Tap to focus: a ring where the driver tapped, and focus (and light metering) sent there if the phone allows it.
    $('camTap').addEventListener('click', function (e) {
        if (!track || busy) return;
        var ring = el('div', 'tl-ring');
        ring.style.left = e.clientX + 'px';
        ring.style.top = e.clientY + 'px';
        $('viewCamera').appendChild(ring);
        setTimeout(function () { ring.remove(); }, 1400);

        // Where the tap falls on the picture (the preview is cropped to fill the screen).
        var vw = video.videoWidth, vh = video.videoHeight, box = video.getBoundingClientRect();
        if (!vw || !vh) return;
        var sc = Math.max(box.width / vw, box.height / vh);
        var ox = box.left + (box.width - vw * sc) / 2, oy = box.top + (box.height - vh * sc) / 2;
        var x = (e.clientX - ox) / sc / vw, y = (e.clientY - oy) / sc / vh;
        if (facing === 'user') x = 1 - x;   // the preview is a mirror
        var c = { pointsOfInterest: [{ x: Math.min(1, Math.max(0, x)), y: Math.min(1, Math.max(0, y)) }] };
        var modes = caps.focusMode || [];
        if (modes.indexOf('single-shot') >= 0) c.focusMode = 'single-shot';
        else if (modes.indexOf('continuous') >= 0) c.focusMode = 'continuous';
        var t = track;
        t.applyConstraints({ advanced: [c] }).then(function () {
            // After a single focus, go back to following the scene.
            if (c.focusMode === 'single-shot' && modes.indexOf('continuous') >= 0) {
                setTimeout(function () { if (track === t) t.applyConstraints({ advanced: [{ focusMode: 'continuous' }] }).catch(function () { }); }, 4000);
            }
        }).catch(function () { });
    });

    // Light (torch), only on phones that offer it.
    function setupTorch() {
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
            clientId: uuid(), source: source, capturedAt: capturedAt.toISOString(),
            gps: plain(gps), exif: exif, photo: photo, thumb: thumb,
            photoUrl: URL.createObjectURL(photo)
        };
    }

    $('shutter').addEventListener('click', async function () {
        if (camMode === 'video') { if (vr.rec) stopRecording(); else startRecording(); return; }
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

    // Part 10d: SHA-256 of a file as hex, or null when the phone cannot make one (the server checks too).
    async function fileHash(file) {
        try {
            var d = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
            return Array.prototype.map.call(new Uint8Array(d), function (b) { return ('0' + b.toString(16)).slice(-2); }).join('');
        } catch (e) {
            return null;
        }
    }

    // Part 10d: the same file still waiting on this phone (once sent, the server answers).
    async function sentBefore(hash) {
        try {
            var key = await TLQ.keyForNewItem();
            var list = await TLQ.all();
            return list.find(function (r) {
                // A sent item may since have been deleted by the office: then the server decides, not the phone.
                return r.sourceHash === hash && r.state === 'waiting' && (!key || !r.key || r.key === key);
            }) || null;
        } catch (e) {
            return null;
        }
    }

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
            // Part 10d: a fingerprint of the picked file, so the same picture is not sent twice.
            var hash = await fileHash(file);
            var before = hash ? await sentBefore(hash) : null;
            var bmp = await decode(file);
            var item = await makeItem(bmp, false, source, capturedAt, gps, exif);
            item.sourceHash = hash;
            openReview(item);
            if (before) {
                $('send').disabled = true;
                $('rvError').textContent = 'You already sent this photo (' + when(new Date(before.capturedAt)) + ').';
                $('rvError').hidden = false;
            }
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
        rvPick = null;
        drawReviewPicks();
        $('rvError').hidden = true;
        $('send').disabled = false;
        show('viewReview');
        // The phone's Back button on the review screen discards and returns to the camera.
        history.pushState({ tl: 'review' }, '');
        if (!item.gps) waitForGps(item);
        reviewGps();
    }

    // Decision G1: no fresh fix at the shutter, so wait up to 10 s (the driver can type, or even send, meanwhile).
    function waitForGps(item) {
        item.waitingGps = true;
        item.gpsUntil = Date.now() + GPS_WAIT_MS;
        nextFix(GPS_WAIT_MS).then(function (p) {
            item.waitingGps = false;
            if (p) item.gps = plain(p);
            reviewGps();
            if (item.saved) {
                // Already sent to the queue: add the position (or give up waiting) and let it go.
                TLQ.update(item.clientId, { gps: item.gps, gpsPending: false })
                    .then(sendNow).catch(function () { });
            }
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
            box.className = 'small mb-2 tl-gps-text-' + gpsColour(item.gps.accuracy);
            box.innerHTML = icon('geo-alt-fill') + ' Position found (±' + Math.round(item.gps.accuracy) + ' m)';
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
        leaveReview();
        openCamera();
    });

    $('send').addEventListener('click', async function () {
        if (!current) return;
        var item = current;
        $('send').disabled = true;
        var rec = {
            clientId: item.clientId,
            state: 'waiting',
            source: item.source,
            capturedAt: item.capturedAt,
            text: $('rvText').value.trim() || null,
            quickPickId: rvPick ? rvPick.id : null,
            quickPick: rvPick ? rvPick.text : null,
            gps: item.gps,
            gpsPending: !!item.waitingGps,
            exif: item.exif,
            sourceHash: item.sourceHash || null,
            photo: item.photo,
            thumb: item.thumb,
            savedAt: Date.now(),
            key: null
        };
        try {
            rec.key = await TLQ.keyForNewItem();
            await TLQ.add(rec);   // on the phone now: safe whatever happens next
        } catch (e) {
            $('send').disabled = false;
            $('rvError').textContent = 'The photo could not be saved on the phone. Is the phone storage full?';
            $('rvError').hidden = false;
            return;
        }
        item.saved = true;      // a position that is still coming is added to the saved item
        askPersist();
        URL.revokeObjectURL(item.photoUrl);
        leaveReview();
        show('viewList');      // decision K2: straight to the list, the item shows its own state
        sendNow();
        TLQ.requestSync();
    });

    window.addEventListener('popstate', function () {
        if (ignorePop) { ignorePop = false; return; }
        if (view === 'viewVReview' && vcur) { dropVReview(); openVideo(); return; }
        if (view === 'viewReview' && current) {
            URL.revokeObjectURL(current.photoUrl);
            current = null;
            clearInterval(gpsTimer);
            openCamera();
        }
    });

    // Only a photo still on the review screen, or a typed note (not saved yet), is lost when the page closes.
    window.addEventListener('beforeunload', function (e) {
        if (current || (view === 'viewText' && ($('txText').value.trim() || txPick)) ||
            (view === 'viewVoice' && (vc.blob || vc.rec)) || vr.rec || vcur) { e.preventDefault(); e.returnValue = ''; }
    });

    // Decision B1: ask Android to keep our storage when space runs low (no question is shown to the driver).
    var persistAsked = false;
    function askPersist() {
        if (persistAsked || !navigator.storage || !navigator.storage.persist) return;
        persistAsked = true;
        navigator.storage.persisted().then(function (p) { if (!p) return navigator.storage.persist(); }).catch(function () { });
    }

    // ---- Part 6c: text note ----
    // The position is the one at Send. No fresh fix then: the note is saved at once and waits up to 10 s for one
    // (the same as a photo), then goes with or without it.
    var txSending = false;

    function textChanged() {
        var n = $('txText').value.length;
        $('txCount').textContent = n + ' / 2000';
        // Part 6d: a note is its text, its quick pick, or both.
        $('txSend').disabled = txSending || ($('txText').value.trim().length === 0 && !txPick);
        textGps();
    }
    $('txText').addEventListener('input', textChanged);

    function textGps() {
        var f = freshFix(), box = $('txGps');
        if (f) {
            box.className = 'tl-gps-text-' + gpsColour(f.coords.accuracy);
            box.innerHTML = icon('geo-alt-fill') + ' GPS ±' + Math.round(f.coords.accuracy) + ' m';
        } else {
            box.className = 'tl-gps-text-orange';
            box.innerHTML = icon('geo-alt-fill') + ' ' + (gpsError ? 'GPS blocked' : 'Looking for GPS…');
        }
    }
    setInterval(function () { if (view === 'viewText') textGps(); }, 3000);

    $('txCancel').addEventListener('click', function () {
        $('txText').value = '';
        txPick = null;
        show('viewList');
    });

    $('txSend').addEventListener('click', async function () {
        var text = $('txText').value.trim();
        var pick = txPick;
        if ((!text && !pick) || txSending) return;
        txSending = true;
        $('txSend').disabled = true;
        var gps = freshFix();
        var rec = {
            clientId: uuid(),
            kind: 'text',
            state: 'waiting',
            source: 'camera',
            capturedAt: new Date().toISOString(),
            text: text || null,
            quickPickId: pick ? pick.id : null,
            quickPick: pick ? pick.text : null,
            gps: plain(gps),
            gpsPending: !gps,
            exif: null,
            photo: null,
            thumb: null,
            savedAt: Date.now(),
            key: null
        };
        try {
            rec.key = await TLQ.keyForNewItem();
            await TLQ.add(rec);   // on the phone now
        } catch (e) {
            txSending = false;
            textChanged();
            $('txError').textContent = 'The note could not be saved on the phone. Is the phone storage full?';
            $('txError').hidden = false;
            return;
        }
        txSending = false;
        $('txText').value = '';
        txPick = null;
        askPersist();
        if (!gps) {
            nextFix(GPS_WAIT_MS).then(function (p) {
                return TLQ.update(rec.clientId, { gps: plain(p), gpsPending: false });
            }).then(sendNow).catch(function () { });
        }
        show('viewList');
        sendNow();
        TLQ.requestSync();
    });


    // ---- Part 6e: voice note ----
    // Tap to record, tap to stop (stops by itself at 2 minutes), listen, record again or Send. The recording is kept
    // as the phone makes it (WebM/Opus on Android, MP4/AAC on iPhone). The position is the one at the start, or at
    // Send, or it waits up to 10 s after Send like a text note.
    var VOICE_MAX_S = 120;
    var vc = { rec: null, stream: null, chunks: [], start: 0, timer: null, blob: null, url: null, duration: 0, at: null, gps: null, sending: false };

    function voiceType() {
        if (!window.MediaRecorder || !MediaRecorder.isTypeSupported) return '';
        var list = ['audio/webm;codecs=opus', 'audio/mp4', 'audio/ogg;codecs=opus', 'audio/webm'];
        for (var i = 0; i < list.length; i++) if (MediaRecorder.isTypeSupported(list[i])) return list[i];
        return '';
    }
    function fmtLen(sec) {
        var s = Math.max(0, Math.round(sec || 0));
        return Math.floor(s / 60) + ':' + pad(s % 60);
    }
    function voiceError(text) {
        $('vcError').textContent = text || '';
        $('vcError').hidden = !text;
    }
    function voiceUi(state) {
        // state: 'idle' | 'rec' | 'done'
        var b = $('vcRec');
        b.hidden = state === 'done';
        b.classList.toggle('on', state === 'rec');
        b.setAttribute('aria-label', state === 'rec' ? 'Stop recording' : 'Start recording');
        b.innerHTML = icon(state === 'rec' ? 'stop-fill' : 'mic-fill');
        $('vcHint').textContent = state === 'rec' ? 'Recording… tap to stop.'
            : state === 'done' ? 'Listen, then Send or record again.' : 'Tap the button to start. Up to ' + VOICE_MAX_S / 60 + ' minutes.';
        $('vcAudio').hidden = state !== 'done';
        $('vcRedo').hidden = state !== 'done';
        $('vcSend').disabled = state !== 'done' || vc.sending;
    }
    function voiceTick() {
        var sec = (Date.now() - vc.start) / 1000;
        $('vcTime').textContent = fmtLen(Math.floor(sec));
        $('vcBar').style.width = Math.min(100, sec / VOICE_MAX_S * 100) + '%';
        if (sec >= VOICE_MAX_S) voiceStop();
    }

    // Drops the recorder, the microphone and any recording not sent yet.
    function voiceReset() {
        clearInterval(vc.timer);
        if (vc.rec) {
            vc.rec.ondataavailable = null;
            vc.rec.onstop = null;
            try { if (vc.rec.state !== 'inactive') vc.rec.stop(); } catch (e) { }
        }
        if (vc.stream) vc.stream.getTracks().forEach(function (t) { t.stop(); });
        if (vc.url) URL.revokeObjectURL(vc.url);
        var a = $('vcAudio');
        a.pause();
        a.removeAttribute('src');
        vc.rec = null; vc.stream = null; vc.chunks = []; vc.blob = null; vc.url = null; vc.duration = 0; vc.at = null; vc.gps = null;
        $('vcTime').textContent = '0:00';
        $('vcBar').style.width = '0';
        voiceError(null);
        voiceUi('idle');
    }

    function openVoice() {
        blockedFor = 'viewVoice';
        if (!hasVehicle()) { show('viewBlocked'); return; }
        show('viewVoice');
        voiceReset();
        voiceGps();
    }

    async function voiceStart() {
        voiceError(null);
        if (!window.MediaRecorder || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
            voiceError('This phone cannot record in the app. Type a text note instead.');
            return;
        }
        $('vcRec').disabled = true;
        try {
            var stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } });
        } catch (e) {
            $('vcRec').disabled = false;
            voiceError(e && e.name === 'NotAllowedError'
                ? 'The microphone is blocked for TransLog. Allow it in the phone settings.'
                : 'The microphone did not start. Close other apps that use it and try again.');
            return;
        }
        $('vcRec').disabled = false;
        if (view !== 'viewVoice' || document.hidden) { stream.getTracks().forEach(function (t) { t.stop(); }); return; }
        var type = voiceType();
        var rec;
        try {
            rec = type ? new MediaRecorder(stream, { mimeType: type, audioBitsPerSecond: 32000 }) : new MediaRecorder(stream);
        } catch (e) {
            try { rec = new MediaRecorder(stream); } catch (e2) {
                stream.getTracks().forEach(function (t) { t.stop(); });
                voiceError('This phone cannot record in the app. Type a text note instead.');
                return;
            }
        }
        vc.stream = stream;
        vc.rec = rec;
        vc.chunks = [];
        rec.ondataavailable = function (e) { if (e.data && e.data.size) vc.chunks.push(e.data); };
        rec.onstop = voiceStopped;
        rec.start(1000);
        vc.start = Date.now();
        vc.at = new Date();
        vc.gps = plain(freshFix());
        voiceUi('rec');
        clearInterval(vc.timer);
        vc.timer = setInterval(voiceTick, 250);
    }

    function voiceStop() {
        clearInterval(vc.timer);
        if (vc.rec && vc.rec.state !== 'inactive') {
            vc.duration = (Date.now() - vc.start) / 1000;
            try { vc.rec.stop(); } catch (e) { }
        }
    }

    function voiceStopped() {
        var rec = vc.rec;
        clearInterval(vc.timer);
        if (!vc.duration) vc.duration = (Date.now() - vc.start) / 1000;   // stopped by the phone, not by the driver
        if (vc.stream) vc.stream.getTracks().forEach(function (t) { t.stop(); });
        vc.stream = null;
        vc.rec = null;
        var blob = new Blob(vc.chunks, { type: (rec && rec.mimeType) || voiceType() || 'audio/webm' });
        vc.chunks = [];
        if (!blob.size || vc.duration < 0.5) {
            voiceReset();
            voiceError('Nothing was recorded. Tap the button and speak, then tap again to stop.');
            return;
        }
        vc.blob = blob;
        vc.url = URL.createObjectURL(blob);
        $('vcAudio').src = vc.url;
        $('vcTime').textContent = fmtLen(vc.duration);
        voiceUi('done');
    }

    function voiceGps() {
        var f = freshFix(), box = $('vcGps');
        if (vc.gps) {
            box.className = 'small mb-3 tl-gps-text-' + gpsColour(vc.gps.accuracy);
            box.innerHTML = icon('geo-alt-fill') + ' Position found (±' + Math.round(vc.gps.accuracy) + ' m)';
        } else if (f) {
            box.className = 'small mb-3 tl-gps-text-' + gpsColour(f.coords.accuracy);
            box.innerHTML = icon('geo-alt-fill') + ' GPS ±' + Math.round(f.coords.accuracy) + ' m';
        } else {
            box.className = 'small mb-3 tl-gps-text-orange';
            box.innerHTML = icon('geo-alt-fill') + ' ' + (gpsError ? 'GPS blocked' : 'Looking for GPS…');
        }
    }
    setInterval(function () { if (view === 'viewVoice') voiceGps(); }, 3000);

    $('vcRec').addEventListener('click', function () {
        if (vc.rec) voiceStop(); else voiceStart();
    });
    $('vcRedo').addEventListener('click', function () { voiceReset(); voiceStart(); });
    $('vcCancel').addEventListener('click', function () { voiceReset(); show('viewList'); });

    $('vcSend').addEventListener('click', async function () {
        if (!vc.blob || vc.sending) return;
        vc.sending = true;
        $('vcSend').disabled = true;
        var gps = vc.gps || plain(freshFix());
        var rec = {
            clientId: uuid(),
            kind: 'voice',
            state: 'waiting',
            source: 'camera',
            capturedAt: vc.at.toISOString(),
            text: null,
            audio: vc.blob,
            duration: Math.round(vc.duration * 10) / 10,
            gps: gps,
            gpsPending: !gps,
            exif: null,
            photo: null,
            thumb: null,
            savedAt: Date.now(),
            key: null
        };
        try {
            rec.key = await TLQ.keyForNewItem();
            await TLQ.add(rec);   // on the phone now
        } catch (e) {
            vc.sending = false;
            voiceUi('done');
            voiceError('The voice note could not be saved on the phone. Is the phone storage full?');
            return;
        }
        vc.sending = false;
        askPersist();
        if (!gps) {
            nextFix(GPS_WAIT_MS).then(function (p) {
                return TLQ.update(rec.clientId, { gps: plain(p), gpsPending: false });
            }).then(sendNow).catch(function () { });
        }
        vc.blob = null;   // saved: nothing to lose any more
        show('viewList');
        sendNow();
        TLQ.requestSync();
    });

    // ---- Part 6e: playing a voice note in the list (one at a time) ----
    var listAudio = new Audio();
    var listPlaying = null, listUrl = null;   // the list button that is playing
    function stopListAudio() {
        listAudio.pause();
        listAudio.removeAttribute('src');
        if (listUrl) { URL.revokeObjectURL(listUrl); listUrl = null; }
        if (listPlaying) listPlaying.classList.remove('tl-playing');
        listPlaying = null;
    }
    listAudio.addEventListener('ended', stopListAudio);
    listAudio.addEventListener('error', function () {
        if (listPlaying && !navigator.onLine) renderNoteText('Offline: this voice note plays again when you have signal.');
        stopListAudio();
    });
    function playVoice(btn, r) {
        if (listPlaying === btn) { stopListAudio(); return; }
        stopListAudio();
        var rec = r.rec;
        if (rec && rec.audio) {
            listUrl = URL.createObjectURL(rec.audio);
            listAudio.src = listUrl;
        } else if ((rec && rec.serverId) || r.id) {
            listAudio.src = '/files/media/' + (rec ? rec.serverId : r.id);
        } else {
            return;
        }
        listPlaying = btn;
        btn.classList.add('tl-playing');
        listAudio.play().catch(stopListAudio);
    }


    // ---- Part 6f1: video ----
    // The camera screen in video mode: tap the red button to record, tap again to stop (stops by itself at 5:00).
    // 480p, sound on, kept as the phone makes it (MP4 where the phone can, else WebM). A small picture from the start
    // is the preview in the list. Then a check screen: play it, quick pick, note, Send or Discard.
    // The position is the one at the start of recording, or at Send, or it waits up to 10 s like a text note.
    var VIDEO_MAX_S = 300;
    var vr = { rec: null, chunks: [], start: 0, timer: null, at: null, gps: null, thumb: null, duration: 0, discard: false };
    var vcur = null;    // the video on the check screen: { clientId, video, url, duration, capturedAt, gps, thumb }
    var vrPick = null;

    function videoType() {
        if (!window.MediaRecorder || !MediaRecorder.isTypeSupported) return '';
        var list = ['video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4;codecs=avc1,mp4a', 'video/mp4',
            'video/webm;codecs=vp8,opus', 'video/webm;codecs=vp9,opus', 'video/webm'];
        for (var i = 0; i < list.length; i++) if (MediaRecorder.isTypeSupported(list[i])) return list[i];
        return '';
    }

    function recUi(on) {
        $('viewCamera').classList.toggle('tl-recording', on);
        $('recTime').hidden = !on;
        $('shutter').setAttribute('aria-label', on ? 'Stop recording' : 'Start recording');
        $('switchCam').hidden = on || cameraCount < 2;
        if (!on) $('recTimeText').textContent = '0:00';
    }
    function recTick() {
        var sec = (Date.now() - vr.start) / 1000;
        $('recTimeText').textContent = fmtLen(Math.floor(sec));
        if (sec >= VIDEO_MAX_S) stopRecording();
    }

    function startRecording() {
        if (!stream || vr.rec || starting) return;
        if (!window.MediaRecorder) { camMessage('This phone cannot record video in the app.'); return; }
        var type = videoType();
        var opts = { videoBitsPerSecond: 1000000, audioBitsPerSecond: 64000 };
        if (type) opts.mimeType = type;
        var rec;
        try { rec = new MediaRecorder(stream, opts); } catch (e) {
            try { rec = new MediaRecorder(stream); } catch (e2) { camMessage('This phone cannot record video in the app.'); return; }
        }
        vr.rec = rec;
        vr.chunks = [];
        vr.discard = false;
        vr.thumb = null;
        vr.duration = 0;
        rec.ondataavailable = function (e) { if (e.data && e.data.size) vr.chunks.push(e.data); };
        rec.onstop = recordingStopped;
        try { rec.start(1000); } catch (e) { vr.rec = null; camMessage('The recording did not start. Try again.'); return; }
        vr.start = Date.now();
        vr.at = new Date();
        vr.gps = plain(freshFix());
        recUi(true);
        clearInterval(vr.timer);
        vr.timer = setInterval(recTick, 250);
        // The preview picture for the list: the first frame.
        createImageBitmap(video).then(function (bmp) { return encode(bmp, THUMB_MAX, THUMB_Q, false); })
            .then(function (b) { vr.thumb = b; }).catch(function () { });
    }

    function stopRecording() {
        clearInterval(vr.timer);
        if (vr.rec && vr.rec.state !== 'inactive') {
            vr.duration = (Date.now() - vr.start) / 1000;
            try { vr.rec.stop(); } catch (e) { }
        }
    }

    function recordingStopped() {
        var rec = vr.rec;
        vr.rec = null;
        clearInterval(vr.timer);
        recUi(false);
        if (!vr.duration) vr.duration = (Date.now() - vr.start) / 1000;
        var blob = new Blob(vr.chunks, { type: (rec && rec.mimeType) || videoType() || 'video/webm' });
        vr.chunks = [];
        if (vr.discard) { vr.discard = false; return; }
        if (!blob.size || vr.duration < 1) {
            if (view === 'viewCamera') camMessage('The video was too short. Tap the red button, film, then tap it again.');
            return;
        }
        openVReview({
            clientId: uuid(), video: blob, url: URL.createObjectURL(blob), duration: Math.round(vr.duration * 10) / 10,
            capturedAt: vr.at.toISOString(), gps: vr.gps, thumb: vr.thumb
        });
    }

    function openVReview(item) {
        vcur = item;
        $('vrVideo').src = item.url;
        $('vrText').value = '';
        vrPick = null;
        drawVideoPicks();
        $('vrError').hidden = true;
        $('vrSend').disabled = false;
        var mb = item.video.size / 1048576;
        $('vrInfo').textContent = fmtLen(item.duration) + ' · ' + (mb < 10 ? mb.toFixed(1) : Math.round(mb)) + ' MB' +
            (item.gps ? ' · position found' : '');
        show('viewVReview');
        history.pushState({ tl: 'vreview' }, '');
    }
    function drawVideoPicks() {
        drawPicks('vrPicks', picks.video, vrPick, function (p) { vrPick = p; drawVideoPicks(); });
    }

    function dropVReview() {
        if (!vcur) return;
        $('vrVideo').pause();
        $('vrVideo').removeAttribute('src');
        $('vrVideo').load();
        URL.revokeObjectURL(vcur.url);
        vcur = null;
    }
    function leaveVReview() {
        dropVReview();
        ignorePop = true;
        history.back();
    }

    $('vrDiscard').addEventListener('click', function () {
        if (!vcur) return;
        leaveVReview();
        openVideo();
    });

    $('vrSend').addEventListener('click', async function () {
        if (!vcur) return;
        var item = vcur;
        $('vrSend').disabled = true;
        var gps = item.gps || plain(freshFix());
        var rec = {
            clientId: item.clientId,
            kind: 'video',
            state: 'waiting',
            source: 'camera',
            capturedAt: item.capturedAt,
            text: $('vrText').value.trim() || null,
            quickPickId: vrPick ? vrPick.id : null,
            quickPick: vrPick ? vrPick.text : null,
            gps: gps,
            gpsPending: !gps,
            exif: null,
            photo: null,
            video: item.video,
            thumb: item.thumb,
            duration: item.duration,
            savedAt: Date.now(),
            key: null
        };
        try {
            rec.key = await TLQ.keyForNewItem();
            await TLQ.add(rec);   // on the phone now
        } catch (e) {
            $('vrSend').disabled = false;
            $('vrError').textContent = 'The video could not be saved on the phone. Is the phone storage full?';
            $('vrError').hidden = false;
            return;
        }
        askPersist();
        if (!gps) {
            nextFix(GPS_WAIT_MS).then(function (p) {
                return TLQ.update(rec.clientId, { gps: plain(p), gpsPending: false });
            }).then(sendNow).catch(function () { });
        }
        leaveVReview();
        show('viewList');
        sendNow();
        TLQ.requestSync();
    });

    // ---- Sending (the work is in queue.js) ----
    var lastRun = null, loggedOut = false, sendingId = null, sendProgress = null;

    function sendNow() {
        return TLQ.sendAll().then(function (r) {
            if (r && !r.busy) lastRun = r;
            renderNote();
        }).catch(function () { });
    }

    TLQ.onChange(function (msg) {
        if (msg && 'sending' in msg) sendingId = msg.sending;
        if (msg && 'progress' in msg) sendProgress = msg.progress;
        if (view === 'viewList') render();
    });

    window.addEventListener('online', function () { sendNow(); refreshMe(); if (view === 'viewList') loadList(); });
    window.addEventListener('offline', renderNote);
    setInterval(function () { if (!document.hidden) sendNow(); }, SEND_EVERY_MS);

    $('sendNow').addEventListener('click', function () { sendNow(); });

    var extraNote = null;
    function renderNoteText(text) {
        extraNote = text;
        renderNote();
        setTimeout(function () { if (extraNote === text) { extraNote = null; renderNote(); } }, 6000);
    }
    function renderNote() {
        var n = $('listNote'), parts = [];
        if (extraNote) parts.push(extraNote);
        if (!navigator.onLine) parts.push('You are offline. Everything waits on this phone and sends by itself when you have signal.');
        else if (lastRun && lastRun.needLogin || loggedOut) parts.push('Log in again so waiting items can be sent.');
        else if (lastRun && lastRun.error) parts.push(lastRun.error);
        if (listOffline && navigator.onLine) parts.push('Could not load the list from the server: showing what is on this phone.');
        n.textContent = parts.join(' ');
        n.hidden = parts.length === 0;
        $('loginLink').hidden = !(navigator.onLine && (loggedOut || (lastRun && lastRun.needLogin)));
    }

    // ---- The list: this phone's queue plus the server's last 7 days ----
    var serverRows = [], listOffline = false;
    var thumbUrls = {};     // clientId -> object URL of the thumbnail on the phone

    function loadList() {
        if (!navigator.onLine) { listOffline = false; renderNote(); return; }
        fetch('/api/driver/media/recent', {
            credentials: 'same-origin', cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' }
        }).then(function (r) {
            if (r.status === 401 || r.status === 404) { loggedOut = true; return null; }
            if (!r.ok) throw new Error();
            return r.json();
        }).then(function (d) {
            listOffline = false;
            if (d) { loggedOut = false; serverRows = d.items || []; }
            renderNote();
            render();
        }).catch(function () {
            listOffline = true;
            renderNote();
            render();
        });
    }

    var renderBusy = false, renderAgain = false;
    async function render() {
        if (renderBusy) { renderAgain = true; return; }
        renderBusy = true;
        try {
            var local = await TLQ.all();
            var mine = {}, rows = [], waiting = 0;
            local.forEach(function (r) {
                mine[r.clientId] = true;
                if (r.state === 'waiting') waiting++;
                if (!thumbUrls[r.clientId] && r.thumb) thumbUrls[r.clientId] = URL.createObjectURL(r.thumb);
                rows.push({
                    rec: r, kind: r.kind || 'photo', marker: r.marker, time: new Date(r.capturedAt), thumb: thumbUrls[r.clientId], text: r.text, pick: r.quickPick, duration: r.duration,
                    hasGps: !!r.gps || r.gpsPending, noVehicle: !!r.noVehicle, gallery: r.source === 'gallery'
                });
            });
            // Thumbnails of items no longer on the phone.
            Object.keys(thumbUrls).forEach(function (id) {
                if (!mine[id]) { URL.revokeObjectURL(thumbUrls[id]); delete thumbUrls[id]; }
            });
            serverRows.forEach(function (s) {
                if (mine[s.clientId]) return;
                var isText = s.kind === 'text' || s.kind === 'voice' || s.kind === 'marker';   // no picture
                rows.push({
                    id: s.id, kind: s.kind || 'photo', marker: s.marker, time: new Date(s.capturedAt),
                    thumb: isText ? null : '/files/media/' + s.id + (s.hasThumb ? '?thumb=1' : ''),
                    text: s.kind === 'marker' ? null : s.text, pick: s.pick, duration: s.duration, hasGps: s.hasGps, noVehicle: !s.vehicle, gallery: s.gallery
                });
            });
            rows.sort(function (a, b) { return b.time - a.time; });

            $('waitingBar').hidden = waiting === 0;
            $('waitingText').textContent = waiting === 1 ? '1 item waiting to send' : waiting + ' items waiting to send';

            var list = $('list');
            list.textContent = '';
            $('listEmpty').hidden = rows.length > 0;
            rows.forEach(function (r) { list.appendChild(row(r)); });
        } catch (e) {
            // The phone's storage could not be read: show the server list only.
        } finally {
            renderBusy = false;
            if (renderAgain) { renderAgain = false; render(); }
        }
    }

    function row(r) {
        var box = el('div', 'tl-mrow');

        var isText = r.kind === 'text';
        if (r.kind === 'marker') {
            // Part 8d: a Stop or On my way swipe from the home screen: a small row.
            box.className = 'tl-mrow tl-mrow-marker';
            var stop = r.marker === 'stop';
            var mk = el('div', 'tl-mthumb ' + (stop ? 'tl-mmark-stop' : 'tl-mmark-go'));
            mk.innerHTML = icon(stop ? 'stop-fill' : 'truck-front');
            box.appendChild(mk);
            var mm = el('div', 'flex-grow-1 min-w-0');
            var line = el('div');
            line.appendChild(el('span', 'fw-semibold', stop ? 'Stop' : 'On my way'));
            line.appendChild(el('span', 'text-secondary ms-2', when(r.time)));
            mm.appendChild(line);
            if (!r.hasGps) {
                var mt = el('div', 'tl-mtags');
                mt.appendChild(tag('geo-alt-fill', 'No GPS', 'text-warning'));
                mm.appendChild(mt);
            }
            box.appendChild(mm);
            box.appendChild(status(r));
            return box;
        }
        if (r.kind === 'voice') {
            // Part 6e: tap to play, tap again to stop.
            var vb = el('button', 'tl-mthumb tl-mvoice');
            vb.type = 'button';
            vb.setAttribute('aria-label', 'Play voice note');
            vb.innerHTML = icon('mic-fill');
            vb.appendChild(el('span', '', fmtLen(r.duration)));
            if (listPlaying && listPlaying.dataset.key === (r.rec ? r.rec.clientId : String(r.id))) {
                vb.classList.add('tl-playing');
                listPlaying = vb;
            }
            vb.dataset.key = r.rec ? r.rec.clientId : String(r.id);
            vb.addEventListener('click', function () { playVoice(vb, r); });
            box.appendChild(vb);
        } else if (isText) {
            // Part 6c: a text note has no picture.
            var nb = el('div', 'tl-mthumb tl-mnote');
            nb.innerHTML = icon('chat-square-text');
            box.appendChild(nb);
        } else {
            var tb = el('button', 'tl-mthumb');
            tb.type = 'button';
            tb.setAttribute('aria-label', 'Show photo');
            var img = el('img');
            if (r.thumb) img.src = r.thumb;
            img.alt = '';
            img.loading = 'lazy';
            img.onerror = function () { img.style.visibility = 'hidden'; };
            tb.appendChild(img);
            if (r.kind === 'video') {
                // Part 6f1: a play mark and the length over the picture.
                tb.classList.add('tl-mvideo');
                tb.setAttribute('aria-label', 'Play video');
                var pm = el('span', 'tl-mplay');
                pm.innerHTML = icon('camera-video-fill');
                tb.appendChild(pm);
                tb.appendChild(el('span', 'tl-mlen', fmtLen(r.duration)));
            }
            tb.addEventListener('click', function () { openViewer(r); });
            box.appendChild(tb);
        }

        var mid = el('div', 'flex-grow-1 min-w-0');
        mid.appendChild(el('div', 'fw-semibold', when(r.time)));
        if (r.pick) { var pk = el('div'); pk.appendChild(el('span', 'tl-mpick', r.pick)); mid.appendChild(pk); }
        if (r.text) mid.appendChild(el('div', isText ? 'tl-mtext' : 'small text-secondary text-truncate', r.text));
        var tags = el('div', 'tl-mtags');
        if (!r.hasGps) tags.appendChild(tag('geo-alt-fill', 'No GPS', 'text-warning'));
        if (r.noVehicle) tags.appendChild(tag('truck', 'No vehicle', 'text-warning'));
        if (r.gallery) tags.appendChild(tag('images', 'Gallery', 'text-secondary'));
        if (tags.childNodes.length) mid.appendChild(tags);
        box.appendChild(mid);
        box.appendChild(status(r));
        return box;
    }

    // Sent, waiting (with Delete), sending or not accepted, on the right of a row.
    function status(r) {
        var st = el('div', 'tl-mstatus');
        var rec = r.rec;
        if (!rec || rec.state === 'sent') {
            st.innerHTML = '<span class="text-success">' + icon('check-lg') + ' Sent</span>';
        } else if (rec.state === 'rejected') {
            st.innerHTML = '<div class="text-danger fw-semibold">' + icon('exclamation-triangle') + ' Not accepted</div>';
            var err = el('div', 'small text-secondary', rec.error);
            err.style.maxWidth = '10rem';
            st.appendChild(err);
            st.appendChild(deleteButton(rec));
        } else if (sendingId === rec.clientId) {
            var pct = sendProgress && sendProgress.id === rec.clientId ? ' ' + Math.round(sendProgress.part * 100) + '%' : '';
            st.innerHTML = '<span class="text-info"><span class="spinner-border spinner-border-sm"></span> Sending' + pct + '</span>';
        } else {
            st.innerHTML = rec.gpsPending && Date.now() - rec.savedAt < 12000
                ? '<div class="text-warning">' + icon('hourglass-split') + ' Getting position…</div>'
                : '<div class="text-warning">' + icon('clock-history') + ' Waiting</div>';
            st.appendChild(deleteButton(rec));
        }
        return st;
    }

    // Decision C1: an unsent item can be deleted, gone for good. Two taps, no pop-up.
    function deleteButton(rec) {
        var b = el('button', 'btn btn-sm btn-outline-danger mt-1');
        b.type = 'button';
        b.innerHTML = icon('trash') + ' Delete';
        var armed = false;
        b.addEventListener('click', function () {
            if (!armed) {
                armed = true;
                b.textContent = 'Tap again to delete';
                setTimeout(function () { if (armed) { armed = false; b.innerHTML = icon('trash') + ' Delete'; } }, 4000);
                return;
            }
            if (sendingId === rec.clientId) return;
            TLQ.remove(rec.clientId).catch(function () { });
        });
        return b;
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
        if (r.kind === 'video') { openVideoViewer(r); return; }
        $('viewerVideo').hidden = true;
        $('viewerImg').hidden = false;
        var img = $('viewerImg'), rec = r.rec, fallback = r.thumb;
        if (rec && rec.photo) {
            viewerUrl = URL.createObjectURL(rec.photo);
            img.src = viewerUrl;
        } else if ((rec && rec.serverId) || r.id) {
            img.src = navigator.onLine ? '/files/media/' + (rec ? rec.serverId : r.id) : fallback;
        } else {
            img.src = fallback;
        }
        // Offline or not reachable: show the thumbnail kept on the phone.
        img.onerror = function () { img.onerror = null; if (fallback) img.src = fallback; };
        $('viewer').hidden = false;
        document.body.classList.add('tl-noscroll');
    }
    // Part 6f1: a video from the phone (not sent yet) or from the server (needs signal).
    function openVideoViewer(r) {
        var v = $('viewerVideo'), rec = r.rec;
        if (rec && rec.video) {
            viewerUrl = URL.createObjectURL(rec.video);
            v.src = viewerUrl;
        } else if (((rec && rec.serverId) || r.id) && navigator.onLine) {
            v.src = '/files/media/' + (rec ? rec.serverId : r.id);
        } else {
            renderNoteText('Offline: this video plays again when you have signal.');
            return;
        }
        if (r.thumb) v.poster = r.thumb;
        $('viewerImg').hidden = true;
        v.hidden = false;
        $('viewer').hidden = false;
        document.body.classList.add('tl-noscroll');
        v.play().catch(function () { });
    }
    $('viewerClose').addEventListener('click', function () {
        $('viewer').hidden = true;
        var v = $('viewerVideo');
        v.pause();
        v.removeAttribute('src');
        v.removeAttribute('poster');
        v.load();
        v.hidden = true;
        $('viewerImg').hidden = false;
        $('viewerImg').removeAttribute('src');
        if (viewerUrl) { URL.revokeObjectURL(viewerUrl); viewerUrl = null; }
        document.body.classList.toggle('tl-noscroll', view === 'viewCamera' || view === 'viewReview' || view === 'viewVReview');
    });

    // ---- Battery: camera and GPS off while the app is in the background ----
    document.addEventListener('visibilitychange', function () {
        if (document.hidden) {
            voiceStop();          // part 6e: keep what was recorded so far
            stopRecording();      // part 6f1: the same for a video
            stopListAudio();
            stopCamera();
            stopGps();
        } else {
            startGps();
            if (view === 'viewCamera') startCamera();
            sendNow();
        }
    });

    // ---- Start ----
    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.register('/driver-sw.js', { scope: '/driver' }).catch(function () { });
    }
    startGps();
    badge();
    renderNote();
    var wantView = new URLSearchParams(location.search).get('view');
    function start() {
        applyVehicle();
        if (wantView === 'list') show('viewList');
        else if (wantView === 'text') openText();
        else if (wantView === 'voice') openVoice();
        else if (wantView === 'video') openVideo();
        else openCamera();
        sendNow();
        TLQ.countWaiting().then(function (n) { if (n > 0) TLQ.requestSync(); }).catch(function () { });
    }
    cachedPicks();
    if (me) {
        TLQ.checkOwner(me.id).catch(function () { });
        start();
        refreshMe();
    } else {
        refreshMe().then(start);
    }
})();
