// Part 11c: the charts of the expense report (office and driver). Data comes from the json block #expenseChartData,
// built on the server (ExpenseReport.ChartJson). Chart.js 4 (wwwroot/lib/chartjs). Colours are fixed per group, so the
// charts look the same every time; categories are shades of their group's colour.
(function () {
    'use strict';
    var dataEl = document.getElementById('expenseChartData');
    if (!dataEl || typeof Chart === 'undefined') return;
    var data;
    try { data = JSON.parse(dataEl.textContent); } catch (e) { return; }

    var FIXED = { 'Fuel': '#F97316', 'Vehicle': '#2563EB', 'Driver': '#16A34A', 'Road': '#9333EA', 'Other': '#64748B', 'Not in the list': '#EAB308' };
    var EXTRA = ['#0EA5E9', '#DB2777', '#65A30D', '#B45309', '#0D9488', '#7C3AED', '#DC2626'];
    var SMALL = '#94A3B8';
    var colours = {};
    var extra = 0;
    (data.groups || []).forEach(function (g) {
        colours[g] = FIXED[g] || EXTRA[extra++ % EXTRA.length];
    });
    function groupColour(g) { return colours[g] || FIXED[g] || SMALL; }

    // A colour mixed with white (0 = as is, 1 = white).
    function lighter(hex, amount) {
        var n = parseInt(hex.slice(1), 16), r = n >> 16, g = (n >> 8) & 255, b = n & 255;
        function mix(c) { return Math.round(c + (255 - c) * amount); }
        return 'rgb(' + mix(r) + ',' + mix(g) + ',' + mix(b) + ')';
    }

    var css = getComputedStyle(document.documentElement);
    var text = (css.getPropertyValue('--bs-body-color') || '#333').trim();
    var grid = (css.getPropertyValue('--bs-border-color') || '#ddd').trim();
    Chart.defaults.color = text;
    Chart.defaults.borderColor = grid;
    Chart.defaults.font.family = getComputedStyle(document.body).fontFamily;

    // "R 1 234.50", as on the pages.
    function rand(v) {
        v = Number(v);
        var p = Math.abs(v).toFixed(2).split('.');
        p[0] = p[0].replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
        return (v < 0 ? '-' : '') + 'R ' + p.join('.');
    }
    function randShort(v) {
        v = Number(v);
        if (Math.abs(v) >= 1000000) return 'R ' + (v / 1000000).toFixed(1) + 'm';
        if (Math.abs(v) >= 1000) return 'R ' + Math.round(v / 1000) + 'k';
        return 'R ' + Math.round(v);
    }
    var money = { callbacks: { label: function (c) { return (c.dataset.label ? c.dataset.label + ': ' : c.label + ': ') + rand(c.raw); } } };

    // 1. Donut: the rows of the table; a tap opens the row's documents.
    var donutEl = document.getElementById('expenseDonut');
    if (donutEl && data.donut && data.donut.length) {
        var shade = {};
        var bg = data.donut.map(function (s) {
            if (!s.group) return SMALL;
            var i = shade[s.group] = (shade[s.group] === undefined ? 0 : shade[s.group] + 1);
            return lighter(groupColour(s.group), Math.min(i * 0.22, 0.7));
        });
        new Chart(donutEl, {
            type: 'doughnut',
            data: { labels: data.donut.map(function (s) { return s.label; }), datasets: [{ data: data.donut.map(function (s) { return s.value; }), backgroundColor: bg, borderWidth: 1 }] },
            options: {
                maintainAspectRatio: false, cutout: '58%',
                plugins: { legend: { position: 'bottom', labels: { boxWidth: 12, padding: 10 } }, tooltip: money },
                onClick: function (e, items) {
                    if (!items.length) return;
                    var s = data.donut[items[0].index];
                    if (s.link) window.location.href = s.link + '#picked';
                },
                onHover: function (e, items) {
                    e.native.target.style.cursor = items.length && data.donut[items[0].index].link ? 'pointer' : 'default';
                }
            }
        });
    }

    function stacked(el, labels, series, horizontal) {
        new Chart(el, {
            type: 'bar',
            data: {
                labels: labels,
                datasets: series.map(function (s) { return { label: s.group, data: s.values, backgroundColor: groupColour(s.group), borderRadius: 3, maxBarThickness: 36 }; })
            },
            options: {
                maintainAspectRatio: false,
                indexAxis: horizontal ? 'y' : 'x',
                scales: {
                    x: { stacked: true, grid: { display: !!horizontal }, ticks: horizontal ? { callback: function (v) { return randShort(v); } } : { maxRotation: 0, autoSkip: true } },
                    y: { stacked: true, grid: { display: !horizontal }, ticks: horizontal ? {} : { callback: function (v) { return randShort(v); } } }
                },
                plugins: { legend: { position: 'bottom', labels: { boxWidth: 12, padding: 10 } }, tooltip: money }
            }
        });
    }

    // 2. Bars over time, stacked by group.
    var timeEl = document.getElementById('expenseTime');
    if (timeEl && data.time && data.time.labels.length) stacked(timeEl, data.time.labels, data.time.series, false);

    // 3. Bars per vehicle (office), stacked by group; the box grows with the number of vehicles.
    var vehEl = document.getElementById('expenseVehicles');
    if (vehEl && data.vehicles && data.vehicles.labels.length) {
        vehEl.parentElement.style.height = (80 + data.vehicles.labels.length * 30) + 'px';
        stacked(vehEl, data.vehicles.labels, data.vehicles.series, true);
    }
})();
