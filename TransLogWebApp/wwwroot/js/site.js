// Follow the phone's light or dark setting. Not loaded on the Driver area (always dark).
(function () {
    var m = window.matchMedia('(prefers-color-scheme: dark)');
    function set() { document.documentElement.setAttribute('data-bs-theme', m.matches ? 'dark' : 'light'); }
    set();
    m.addEventListener('change', set);
})();
