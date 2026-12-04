// GPS upgrade (gps2b: one marker per spot): draws the GPS log of one driver or vehicle for one day on an OpenStreetMap map (Leaflet).
(function () {
    'use strict';
    var dataEl = document.getElementById('gpsData');
    var mapEl = document.getElementById('gpsMap');
    if (!dataEl || !mapEl || !window.L) return;

    var fixes = JSON.parse(dataEl.textContent || '[]');
    if (!fixes.length) return;

    var map = L.map(mapEl, { scrollWheelZoom: false });
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        maxZoom: 19,
        attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
    }).addTo(map);

    function colour(f) {
        if (f.src === 'Capture') return '#f7931e';
        if (f.src === "Photo's own") return '#0d6efd';
        return '#6c757d';
    }

    function esc(s) {
        return String(s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    function popup(f) {
        var html = '<strong>' + esc(f.t) + '</strong><br>' + esc(f.src);
        if (f.acc != null) html += ' · ± ' + Math.round(f.acc) + ' m';
        if (f.kmh != null) html += ' · ' + f.kmh + ' km/h';
        if (f.media != null) html += '<br><a href="/company/media/' + f.media + '">Item ' + f.media + '</a>';
        return html;
    }

    // gps2b: positions at the same spot one after another (within SAME_SPOT_M of the first one) are drawn as ONE
    // marker. A position with an item (photo, note…) is the one shown; otherwise the first. The list keeps them all.
    var SAME_SPOT_M = 25;
    function metres(a, b) {
        var R = 6371000, r = Math.PI / 180;
        var dLat = (b.lat - a.lat) * r, dLng = (b.lng - a.lng) * r;
        var h = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
            Math.cos(a.lat * r) * Math.cos(b.lat * r) * Math.sin(dLng / 2) * Math.sin(dLng / 2);
        return 2 * R * Math.asin(Math.sqrt(h));
    }

    var groups = [];
    var open = null;   // the group being filled (Exif positions never join one: a gallery photo can be from anywhere)
    fixes.forEach(function (f) {
        if (f.src === "Photo's own") { groups.push({ fixes: [f], exif: true }); return; }
        if (open && metres(open.fixes[0], f) <= SAME_SPOT_M) { open.fixes.push(f); return; }
        open = { fixes: [f], exif: false };
        groups.push(open);
    });
    groups.forEach(function (g) {
        g.main = g.fixes.filter(function (f) { return f.media != null; })[0] || g.fixes[0];
        g.mark = g.fixes.some(function (f) { return f.mark; });
        g.items = g.fixes.filter(function (f) { return f.media != null; });
    });

    function groupPopup(g) {
        if (g.fixes.length === 1) return popup(g.main);
        var a = g.fixes[0], b = g.fixes[g.fixes.length - 1];
        var html = '<strong>' + esc(a.t) + ' – ' + esc(b.t) + '</strong><br>' + g.fixes.length + ' positions at this spot';
        if (g.main.acc != null) html += ' · ± ' + Math.round(g.main.acc) + ' m';
        g.items.forEach(function (f) {
            html += '<br><a href="/company/media/' + f.media + '">Item ' + f.media + '</a> ' + esc(f.t);
        });
        return html;
    }

    // The line follows the time order, one point per spot.
    var path = groups.filter(function (g) { return !g.exif; }).map(function (g) { return [g.main.lat, g.main.lng]; });
    if (path.length > 1) L.polyline(path, { color: '#f7931e', weight: 3, opacity: 0.7 }).addTo(map);

    var markers = {};   // fix id -> its group's marker (for the list)
    var marked = null;
    groups.forEach(function (g, i) {
        var f = g.main;
        var first = i === 0, last = i === groups.length - 1;
        // Colour: an item at this spot wins.
        var fill = g.items.length ? colour(g.items[0]) : colour(f);
        var m = L.circleMarker([f.lat, f.lng], {
            radius: g.mark ? 10 : (first || last ? 8 : (g.fixes.length > 1 ? 7 : 6)),
            color: first ? '#198754' : last ? '#dc3545' : '#000',
            weight: first || last || g.mark ? 3 : 1,
            fillColor: fill,
            fillOpacity: 0.9
        }).bindPopup(groupPopup(g)).addTo(map);
        // The accuracy circle, only where it is worth showing.
        if (f.acc != null && f.acc >= 30) {
            L.circle([f.lat, f.lng], { radius: f.acc, color: fill, weight: 1, fillOpacity: 0.05, interactive: false }).addTo(map);
        }
        g.fixes.forEach(function (x) { markers[x.id] = m; });
        if (g.mark) marked = m;
    });

    var bounds = L.latLngBounds(groups.map(function (g) { return [g.main.lat, g.main.lng]; }));
    map.fitBounds(bounds.pad(0.15), { maxZoom: 16 });
    if (marked) {
        map.setView(marked.getLatLng(), Math.max(map.getZoom(), 14));
        marked.openPopup();
    }

    // A position in the list shows it on the map.
    document.querySelectorAll('.tl-gps-go').forEach(function (a) {
        a.addEventListener('click', function (e) {
            e.preventDefault();
            var m = markers[a.getAttribute('data-id')];
            if (!m) return;
            map.setView(m.getLatLng(), Math.max(map.getZoom(), 15));
            m.openPopup();
            mapEl.scrollIntoView({ behavior: 'smooth', block: 'center' });
        });
    });
})();
