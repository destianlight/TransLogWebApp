// Log out: wipe what this phone saved about the driver (details and photos), then let the form post.
(function () {
    var form = document.getElementById('logoutForm');
    if (!form) return;
    form.addEventListener('submit', function () {
        try { localStorage.removeItem('tl.driver.me'); } catch (e) { }
        try { if (window.caches) caches.delete('tl-photos'); } catch (e) { }
    });
})();
