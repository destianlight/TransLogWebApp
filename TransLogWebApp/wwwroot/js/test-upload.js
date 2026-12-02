// Test page for Part 6a: one photo -> upload key -> GPS -> preview -> POST /api/driver/media.
// The real camera and offline queue come in 6b; this only proves the server side.
(function () {
    'use strict';
    var KEY = 'tl.uploadKey';
    var APP_VERSION = 'test-6a';
    var $ = function (id) { return document.getElementById(id); };

    function status(text, cls) {
        var s = $('tuStatus');
        s.className = 'small ' + (cls || '');
        s.textContent = text;
    }

    function uuid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        var b = crypto.getRandomValues(new Uint8Array(16));
        b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80;
        var h = Array.prototype.map.call(b, function (x) { return ('0' + x.toString(16)).slice(-2); }).join('');
        return h.slice(0, 8) + '-' + h.slice(8, 12) + '-' + h.slice(12, 16) + '-' + h.slice(16, 20) + '-' + h.slice(20);
    }

    // The per-phone key: asked for once while logged in, then kept.
    async function getKey(fresh) {
        var k = null;
        try { k = localStorage.getItem(KEY); } catch (e) { }
        if (k && !fresh) return k;
        var r = await fetch('/api/driver/upload-key', {
            method: 'POST',
            headers: { 'X-Requested-With': 'XMLHttpRequest', 'X-App-Version': APP_VERSION },
            credentials: 'same-origin'
        });
        if (!r.ok) throw new Error('Could not get an upload key (' + r.status + '). Are you logged in?');
        k = (await r.json()).key;
        try { localStorage.setItem(KEY, k); } catch (e) { }
        return k;
    }

    function getGps() {
        return new Promise(function (resolve) {
            if (!navigator.geolocation) return resolve(null);
            navigator.geolocation.getCurrentPosition(
                function (p) { resolve(p); },
                function () { resolve(null); },
                { enableHighAccuracy: true, timeout: 15000, maximumAge: 30000 });
        });
    }

    // Draws the photo at most maxSide wide or high and returns a JPEG.
    async function toJpeg(file, maxSide, quality) {
        var bmp = await createImageBitmap(file);
        var scale = Math.min(1, maxSide / Math.max(bmp.width, bmp.height));
        var c = document.createElement('canvas');
        c.width = Math.round(bmp.width * scale);
        c.height = Math.round(bmp.height * scale);
        c.getContext('2d').drawImage(bmp, 0, 0, c.width, c.height);
        if (bmp.close) bmp.close();
        return new Promise(function (resolve) { c.toBlob(resolve, 'image/jpeg', quality); });
    }

    async function send(file, source) {
        if (!file) return;
        try {
            status('Getting position…');
            var capturedAt = new Date().toISOString();
            var gps = await getGps();

            status('Preparing photo…');
            // Camera photos are JPEG already and are sent untouched; anything else becomes a JPEG.
            var photo = file.type === 'image/jpeg' ? file : await toJpeg(file, 4000, 0.92);
            var thumb = await toJpeg(file, 480, 0.75);
            $('tuPreview').src = URL.createObjectURL(thumb);
            $('tuPreview').classList.remove('d-none');

            var f = new FormData();
            f.append('clientId', uuid());
            f.append('source', source);
            f.append('capturedAt', capturedAt);
            f.append('appVersion', APP_VERSION);
            var text = $('tuText').value.trim();
            if (text) f.append('text', text);
            if (gps) {
                var c = gps.coords;
                f.append('lat', c.latitude);
                f.append('lng', c.longitude);
                f.append('accuracy', c.accuracy);
                if (c.altitude != null) f.append('altitude', c.altitude);
                if (c.altitudeAccuracy != null) f.append('altitudeAccuracy', c.altitudeAccuracy);
                if (c.heading != null && !isNaN(c.heading)) f.append('heading', c.heading);
                if (c.speed != null) f.append('speed', c.speed);
                f.append('gpsAt', new Date(gps.timestamp).toISOString());
            }
            f.append('file', photo, 'photo.jpg');
            f.append('thumb', thumb, 'thumb.jpg');

            status('Sending ' + Math.round(photo.size / 1024) + ' KB…');
            var key = await getKey(false);
            var r = await fetch('/api/driver/media', { method: 'POST', headers: { 'X-Upload-Key': key }, body: f });
            if (r.status === 401) {
                // Key unknown or expired: get a new one and try once more.
                key = await getKey(true);
                r = await fetch('/api/driver/media', { method: 'POST', headers: { 'X-Upload-Key': key }, body: f });
            }
            var body = await r.json().catch(function () { return {}; });
            if (!r.ok) throw new Error(body.error || ('Upload failed (' + r.status + ').'));

            status('Sent. Number ' + body.id + (body.duplicate ? ' (already there)' : '') +
                (body.vehicle ? '' : '. No vehicle was linked at that time.') +
                (gps ? '' : ' No GPS position.'), 'text-success');
            $('tuText').value = '';
        } catch (e) {
            status(e.message || String(e), 'text-danger');
        }
    }

    $('tuCamera').addEventListener('change', function () { send(this.files[0], 'camera'); this.value = ''; });
    $('tuGallery').addEventListener('change', function () { send(this.files[0], 'gallery'); this.value = ''; });
})();
