// Profile photo: used on the office driver page and on the driver's own photo page.
// The photo comes from the phone camera or the gallery. The browser applies the photo's own orientation, shows the
// centre square, and Save sends one small JPEG (300 px) to data-url with the anti-forgery token.
// Markup: an element with data-photo-form, data-url and data-done (where to go after saving).
(function () {
    'use strict';

    var SIZE = 300;

    function toBlob(c, q) { return new Promise(function (r) { c.toBlob(r, 'image/jpeg', q); }); }

    // Draws the centre square of the bitmap into the canvas.
    function centre(bmp, canvas) {
        var side = Math.min(bmp.width, bmp.height);
        var sx = (bmp.width - side) / 2, sy = (bmp.height - side) / 2;
        canvas.width = canvas.height = SIZE;
        var g = canvas.getContext('2d');
        g.imageSmoothingQuality = 'high';
        g.clearRect(0, 0, SIZE, SIZE);
        g.drawImage(bmp, sx, sy, side, side, 0, 0, SIZE, SIZE);
    }

    function decode(file) {
        return createImageBitmap(file, { imageOrientation: 'from-image' }).catch(function () { return createImageBitmap(file); });
    }

    function token() {
        var el = document.querySelector('input[name="__RequestVerificationToken"]');
        return el ? el.value : '';
    }

    function setup(box) {
        var q = function (sel) { return box.querySelector(sel); };
        var current = q('[data-current]'), canvas = q('[data-preview]'), pick = q('[data-pick]'), review = q('[data-review]');
        var status = q('[data-status]'), save = q('[data-save]');
        var bmp = null, busy = false;

        function say(text, bad) {
            status.textContent = text || '';
            status.className = 'small mt-3 ' + (bad ? 'text-danger' : 'text-body-secondary');
        }

        function showReview(on) {
            canvas.hidden = !on;
            if (current) current.hidden = on;
            review.hidden = !on;
            pick.hidden = on;
        }

        box.querySelectorAll('input[type=file]').forEach(function (input) {
            input.addEventListener('change', function () {
                var file = input.files && input.files[0];
                input.value = '';
                if (!file) return;
                say('Opening…');
                decode(file).then(function (b) {
                    if (bmp && bmp.close) bmp.close();
                    bmp = b;
                    centre(bmp, canvas);
                    showReview(true);
                    say('This is how it will look. Save it, or choose again.');
                }, function () {
                    say('This photo cannot be opened. Try another one, or take a new photo.', true);
                });
            });
        });

        box.addEventListener('click', function (e) {
            var b = e.target.closest('[data-act="again"]');
            if (!b || busy) return;
            showReview(false);
            say('');
        });

        save.addEventListener('click', function () {
            if (!bmp || busy) return;
            busy = true;
            save.disabled = true;
            say('Saving…');
            toBlob(canvas, 0.85).then(function (blob) {
                var fd = new FormData();
                fd.append('photo', blob, 'photo.jpg');
                return fetch(box.getAttribute('data-url'), {
                    method: 'POST',
                    body: fd,
                    headers: { 'RequestVerificationToken': token() },
                    credentials: 'same-origin'
                });
            }).then(function (r) {
                return r.json().catch(function () { return null; }).then(function (json) {
                    if (r.ok && json && json.ok) {
                        say('Saved.');
                        location.href = box.getAttribute('data-done') || location.href;
                        return;
                    }
                    throw new Error(json && json.error ? json.error : 'The photo was not saved (' + r.status + '). Try again.');
                });
            }).catch(function (e) {
                say(e && e.message && e.message !== 'Failed to fetch' ? e.message : 'No signal. Try again.', true);
                busy = false;
                save.disabled = false;
            });
        });
    }

    document.querySelectorAll('[data-photo-form]').forEach(setup);
})();
