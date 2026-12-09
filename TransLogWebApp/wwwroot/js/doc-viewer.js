// Part 10a: the photo on a document page. Turn and zoom happen in the browser only; the thumbnails switch photos.
// Part 10b: the edit form (add and remove lines, the lines' sum) and "are you sure" on Read again.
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

// Part 10b: the editor.
(function () {
    // "Are you sure?" where a form asks for it (Read again over changes made by hand).
    document.querySelectorAll('form[data-confirm]').forEach(function (f) {
        var text = f.getAttribute('data-confirm');
        if (!text) return;
        f.addEventListener('submit', function (e) {
            if (!window.confirm(text)) e.preventDefault();
        });
    });

    var form = document.querySelector('[data-doceditform]');
    if (!form) return;
    var box = form.querySelector('[data-lines]');
    var tpl = form.querySelector('[data-linetemplate]');
    var sum = form.querySelector('[data-linesum]');
    var next = parseInt(box.getAttribute('data-linecount'), 10) || 0;

    function num(v) {
        if (!v) return null;
        v = String(v).replace(/[^0-9,.\-]/g, '');
        if (v.indexOf(',') >= 0 && v.indexOf('.') < 0) v = v.replace(',', '.');
        else v = v.replace(/,/g, '');
        var n = parseFloat(v);
        return isNaN(n) ? null : n;
    }

    // The lines' totals added up, to compare with the document's total.
    function showSum() {
        if (!sum) return;
        var total = 0, any = false;
        box.querySelectorAll('[data-line]').forEach(function (row) {
            var rm = row.querySelector('[data-lineremove]');
            if (rm && rm.checked) return;
            var t = row.querySelector('input[name$=".LineTotal"]');
            var n = t ? num(t.value) : null;
            if (n !== null) { total += n; any = true; }
        });
        sum.textContent = any ? 'Lines add up to R ' + total.toFixed(2) : '';
    }

    function wire(row) {
        var rm = row.querySelector('[data-lineremove]');
        if (rm) rm.addEventListener('change', function () { row.classList.toggle('removed', rm.checked); showSum(); });
        var t = row.querySelector('input[name$=".LineTotal"]');
        if (t) t.addEventListener('input', showSum);
    }

    box.querySelectorAll('[data-line]').forEach(wire);
    var add = form.querySelector('[data-lineadd]');
    if (add && tpl) {
        add.addEventListener('click', function () {
            var html = tpl.innerHTML.replace(/__i__/g, String(next++));
            var holder = document.createElement('div');
            holder.innerHTML = html.trim();
            var row = holder.firstElementChild;
            box.appendChild(row);
            wire(row);
            var first = row.querySelector('input');
            if (first) first.focus();
        });
    }
    showSum();
})();
