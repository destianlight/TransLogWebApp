// Part 8d: the map tab of the timeline (office and driver). Draws the events of the day as numbered pins in their
// group colour (or, on the company's latest map, one pin per vehicle with its registration) and the GPS log as a line.
(function () {
    'use strict';
    var dataEl = document.getElementById('tlMapData');
    var mapEl = document.getElementById('tlMap');
    if (!dataEl || !mapEl || !window.L) return;

    var data = JSON.parse(dataEl.textContent || '{}');
    var pins = data.pins || [];
    var track = data.track || [];
    if (!pins.length) return;

    var map = L.map(mapEl, { scrollWheelZoom: false });
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        maxZoom: 19,
        attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
    }).addTo(map);

    function esc(s) {
        return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    // Only colours made by the server ("#RRGGBB") go into the style.
    function colour(c) { return /^#[0-9A-Fa-f]{6}$/.test(c || '') ? c : '#64748B'; }

    if (track.length > 1) {
        L.polyline(track, { color: '#f7931e', weight: 3, opacity: 0.6 }).addTo(map);
    }

    function popup(p) {
        var html = '<div class="tl-mappop">';
        if (p.thumb) html += '<img src="' + esc(p.thumb) + '" alt="" loading="lazy" />';
        html += '<div><strong>' + esc(p.type) + '</strong> <span class="text-body-secondary">' + esc(p.group) + '</span>';
        if (p.open) html += ' <span class="badge text-bg-success">Now</span>';
        if (p.review) html += ' <span class="badge text-bg-warning">Needs review</span>';
        html += '<br>' + esc(p.time);
        html += '<br>' + esc(p.veh) + (p.drv ? ' · ' + esc(p.drv) : '');
        if (p.place) html += '<br>' + esc(p.place);
        html += '<br><a href="' + esc(p.link) + '">' + (data.office ? 'Show in feed' : 'Show in timeline') + '</a>';
        html += '</div></div>';
        return html;
    }

    var markers = {};
    var bounds = [];
    pins.forEach(function (p) {
        var label = data.latest ? esc(p.veh) : String(p.no);
        var icon = L.divIcon({
            className: 'tl-mappin-wrap',
            html: '<span class="tl-mappin' + (data.latest ? ' tl-mappin-wide' : '') + (p.review ? ' tl-mappin-review' : '') +
                (p.open ? ' tl-mappin-open' : '') + '" style="background:' + colour(p.c) + '">' + label + '</span>',
            iconSize: null,
            iconAnchor: [0, 0]
        });
        var m = L.marker([p.lat, p.lng], { icon: icon, title: p.type, riseOnHover: true })
            .bindPopup(popup(p), { maxWidth: 260 })
            .addTo(map);
        markers[p.id] = m;
        bounds.push([p.lat, p.lng]);
    });
    track.forEach(function (t) { bounds.push(t); });

    if (bounds.length === 1) map.setView(bounds[0], 15);
    else map.fitBounds(L.latLngBounds(bounds).pad(0.15), { maxZoom: 16 });

    // "Map" in the list shows the event on the map.
    document.querySelectorAll('[data-tl-pin]').forEach(function (a) {
        a.addEventListener('click', function (e) {
            e.preventDefault();
            var m = markers[a.getAttribute('data-tl-pin')];
            if (!m) return;
            mapEl.scrollIntoView({ behavior: 'smooth', block: 'center' });
            map.setView(m.getLatLng(), Math.max(map.getZoom(), 15));
            m.openPopup();
        });
    });
})();
