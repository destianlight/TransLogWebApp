// GPS upgrade: draws the GPS log of one driver or vehicle for one day on an OpenStreetMap map (Leaflet).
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

    // The line follows the time order (Exif positions are left out: a gallery photo can be from anywhere).
    var path = fixes.filter(function (f) { return f.src !== "Photo's own"; }).map(function (f) { return [f.lat, f.lng]; });
    if (path.length > 1) L.polyline(path, { color: '#f7931e', weight: 3, opacity: 0.7 }).addTo(map);

    var markers = {};
    var marked = null;
    fixes.forEach(function (f, i) {
        var first = i === 0, last = i === fixes.length - 1;
        var m = L.circleMarker([f.lat, f.lng], {
            radius: f.mark ? 10 : (first || last ? 8 : 6),
            color: first ? '#198754' : last ? '#dc3545' : '#000',
            weight: first || last || f.mark ? 3 : 1,
            fillColor: colour(f),
            fillOpacity: 0.9
        }).bindPopup(popup(f)).addTo(map);
        // The accuracy circle, only where it is worth showing.
        if (f.acc != null && f.acc >= 30) {
            L.circle([f.lat, f.lng], { radius: f.acc, color: colour(f), weight: 1, fillOpacity: 0.05, interactive: false }).addTo(map);
        }
        markers[f.id] = m;
        if (f.mark) marked = m;
    });

    var bounds = L.latLngBounds(fixes.map(function (f) { return [f.lat, f.lng]; }));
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
