// Part 12a: the SysAdmin Places map (POI heat map). One circle per spot: size = confirmed events, colour = the busiest
// type's group. Data from #placesData.
(function () {
    var el = document.getElementById('placesMap');
    var data = document.getElementById('placesData');
    if (!el || !data || typeof L === 'undefined') return;
    var spots = JSON.parse(data.textContent || '[]');
    if (!spots.length) return;

    var map = L.map(el);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        maxZoom: 19,
        attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
    }).addTo(map);

    function esc(s) {
        return String(s).replace(/[&<>"']/g, function (c) {
            return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
        });
    }

    var bounds = [];
    // Smallest last, so small circles stay clickable on top of big ones.
    spots.slice().sort(function (a, b) { return b.n - a.n; }).forEach(function (s) {
        var radius = Math.min(28, 5 + 3 * Math.sqrt(s.n));
        L.circleMarker([s.lat, s.lng], {
            radius: radius,
            color: s.colour,
            weight: 2,
            fillColor: s.colour,
            fillOpacity: 0.35
        }).addTo(map).bindPopup(
            '<strong>' + esc(s.top) + '</strong> · ' + s.n + ' confirmed<br>' +
            esc(s.text) + '<br><span style="color:#6c757d">Last: ' + esc(s.last) + '</span>');
        bounds.push([s.lat, s.lng]);
    });

    if (bounds.length === 1) map.setView(bounds[0], 15);
    else map.fitBounds(bounds, { padding: [30, 30], maxZoom: 15 });
})();
