// Part 10a: the photo on a document page. Turn and zoom happen in the browser only; the thumbnails switch photos.
(function () {
    var box = document.querySelector('[data-docview]');
    if (!box) return;
    var img = box.querySelector('[data-docimg]');
    var open = document.querySelector('[data-docopen]');
    var turn = 0;
    var zoomed = false;

    function apply() {
        img.style.transform = turn ? 'rotate(' + turn + 'deg)' : '';
        box.classList.toggle('zoomed', zoomed);
    }

    document.querySelectorAll('[data-docrotate]').forEach(function (b) {
        b.addEventListener('click', function () {
            turn = (turn + parseInt(b.getAttribute('data-docrotate'), 10) + 360) % 360;
            apply();
        });
    });

    var zoomBtn = document.querySelector('[data-doczoom]');
    function toggleZoom() { zoomed = !zoomed; apply(); }
    if (zoomBtn) zoomBtn.addEventListener('click', toggleZoom);
    img.addEventListener('click', toggleZoom);

    document.querySelectorAll('[data-docthumb]').forEach(function (b) {
        b.addEventListener('click', function () {
            var src = b.getAttribute('data-src');
            img.src = src;
            if (open) open.href = src;
            turn = 0;
            zoomed = false;
            apply();
            document.querySelectorAll('[data-docthumb]').forEach(function (x) { x.classList.toggle('active', x === b); });
        });
    });
})();
