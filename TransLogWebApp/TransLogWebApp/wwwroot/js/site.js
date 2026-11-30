// Follow the phone's light/dark setting. Not loaded on the Driver area (always dark).
(function () {
    var m = window.matchMedia('(prefers-color-scheme: dark)');
    function apply() { document.documentElement.setAttribute('data-bs-theme', m.matches ? 'dark' : 'light'); }
    apply();
    if (m.addEventListener) { m.addEventListener('change', apply); }
})();
