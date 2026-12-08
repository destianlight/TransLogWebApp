// Part 8c: the timeline feed. Loads the next batch when the bottom comes into view (or on "Load more"), and opens the
// correction panel of an event.
(function () {
    var feed = document.getElementById('tlFeed');
    if (!feed) return;
    var busy = false;

    function more() { return feed.querySelector('[data-tl-more]'); }

    function setText(box, text) {
        var t = box.querySelector('.tl-more-text');
        if (t) t.textContent = text;
    }

    function load() {
        var box = more();
        if (!box || busy) return;
        busy = true;
        setText(box, 'Loading…');
        fetch(box.getAttribute('data-tl-more'), { credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) throw new Error(r.status); return r.text(); })
            .then(function (html) {
                var tpl = document.createElement('template');
                tpl.innerHTML = html;
                box.replaceWith(tpl.content);
                busy = false;
                watch();
            })
            .catch(function () {
                busy = false;
                setText(box, 'Could not load. Tap to try again.');
            });
    }

    var io = 'IntersectionObserver' in window
        ? new IntersectionObserver(function (entries) {
            entries.forEach(function (e) { if (e.isIntersecting) { io.unobserve(e.target); load(); } });
        }, { rootMargin: '600px 0px' })
        : null;

    function watch() {
        var box = more();
        if (box && io) io.observe(box);
    }

    feed.addEventListener('click', function (ev) {
        var box = ev.target.closest('[data-tl-more]');
        if (box) { ev.preventDefault(); load(); return; }

        var btn = ev.target.closest('[data-tl-edit]');
        if (!btn) return;
        ev.preventDefault();
        var panel = btn.parentElement.querySelector('.tl-evedit');
        if (!panel) return;
        if (!panel.hidden) { panel.hidden = true; return; }
        panel.hidden = false;
        if (panel.getAttribute('data-loaded')) return;
        panel.textContent = 'Loading…';
        fetch(btn.getAttribute('data-tl-edit'), { credentials: 'same-origin' })
            .then(function (r) { if (!r.ok) throw new Error(r.status); return r.text(); })
            .then(function (html) { panel.innerHTML = html; panel.setAttribute('data-loaded', '1'); })
            .catch(function () { panel.textContent = 'Could not load. Tap Correct twice to try again.'; });
    });

    watch();
})();
