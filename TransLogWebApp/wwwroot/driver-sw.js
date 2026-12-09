// TransLog driver app service worker. Keep this file at the site root and never fingerprint it.
// Pages and files of the app: network first (so a deploy shows at once), the saved copy when the phone has no signal.
// Driver photos: saved copy first (each photo has its own address). Everything else goes to the network untouched.
var SHELL = 'tl-shell-v18'; // 8e: slide bar shows one side, flips back when the truck drives off
var PHOTOS = 'tl-photos';

// Part 6b2: the media queue (IndexedDB) and its sender, shared with the pages.
importScripts('/driver-app/queue.js');

// Background Sync (Android Chrome): send waiting photos when the phone has signal again, also with the app closed.
// A throw tells the phone to try again later.
self.addEventListener('sync', function (event) {
    if (event.tag !== 'tl-send') return;
    event.waitUntil(self.TLQ.sendAll().then(function (r) {
        if (r && (r.offline || ((r.left > 0 || r.gpsLeft > 0) && !r.needLogin))) throw new Error('try again later');
    }));
});
var SLOW_MS = 3000;
var PRECACHE = [
    '/driver',
    '/driver-app/home.css',
    '/driver-app/app.js',
    '/driver/capture',
    '/driver-app/capture.css',
    '/driver-app/capture.js',
    '/driver-app/queue.js',
    '/driver-app/gps.js',
    '/driver-app/swipe.js',
    '/driver-app/install.js',
    '/lib/exifr/lite.umd.js',
    '/css/site.css',
    '/lib/bootstrap/dist/css/bootstrap.min.css',
    '/lib/bootstrap/dist/js/bootstrap.bundle.min.js',
    '/images/icons.svg',
    '/images/favicon.svg',
    '/images/icon-192.png'
];

self.addEventListener('install', function (event) {
    event.waitUntil(
        caches.open(SHELL).then(function (cache) {
            return Promise.all(PRECACHE.map(function (url) {
                return fetch(url, { credentials: 'same-origin', cache: 'no-cache' }).then(function (res) {
                    // A login redirect must never be kept as the home page.
                    if (res.ok && res.type === 'basic' && !res.redirected) return cache.put(url, res);
                }).catch(function () { });
            }));
        }).then(function () { return self.skipWaiting(); })
    );
});

self.addEventListener('activate', function (event) {
    event.waitUntil(
        caches.keys().then(function (keys) {
            return Promise.all(keys.filter(function (k) { return k !== SHELL && k !== PHOTOS; })
                .map(function (k) { return caches.delete(k); }));
        }).then(function () { return self.clients.claim(); })
    );
});

function isAppPath(p) {
    return p === '/driver' || p === '/driver/' || p === '/driver/capture' || p === '/driver.webmanifest' ||
        p.indexOf('/driver-app/') === 0 || p.indexOf('/css/') === 0 || p.indexOf('/lib/') === 0 ||
        p.indexOf('/fonts/') === 0 || p.indexOf('/images/') === 0 || p.indexOf('/js/') === 0;
}

function networkFirst(req) {
    return caches.open(SHELL).then(function (cache) {
        var key = new URL(req.url).pathname;
        // Part 6e: always ask the server (no-cache), so the phone's browser cache never hands back an old file.
        var net = fetch(req.url, { credentials: 'same-origin', cache: 'no-cache' }).then(function (res) {
            // A followed redirect (for example to the login page) cannot be handed to a page load: send a plain redirect instead.
            if (res.redirected) return Response.redirect(res.url, 302);
            if (res.ok && res.type === 'basic') cache.put(key, res.clone());
            return res;
        });
        var slow = new Promise(function (_, reject) { setTimeout(function () { reject(new Error('slow')); }, SLOW_MS); });
        return Promise.race([net, slow]).catch(function () {
            return cache.match(key).then(function (hit) {
                if (hit) return hit;
                return net.catch(function () {
                    return new Response('You are offline.', { status: 503, headers: { 'Content-Type': 'text/plain' } });
                });
            });
        });
    });
}

function photoFirst(req) {
    return caches.open(PHOTOS).then(function (cache) {
        return cache.match(req.url).then(function (hit) {
            if (hit) return hit;
            return fetch(req).then(function (res) {
                if (res.ok && res.type === 'basic') {
                    var path = new URL(req.url).pathname;
                    // Keep one picture per driver: drop older versions of the same address.
                    cache.keys().then(function (keys) {
                        keys.forEach(function (k) { if (new URL(k.url).pathname === path && k.url !== req.url) cache.delete(k); });
                    });
                    cache.put(req.url, res.clone());
                }
                return res;
            });
        });
    });
}

self.addEventListener('fetch', function (event) {
    var req = event.request;
    if (req.method !== 'GET') return;
    var url = new URL(req.url);
    if (url.origin !== self.location.origin) return;
    if (url.pathname.indexOf('/files/user/') === 0) {
        event.respondWith(photoFirst(req));
    } else if (isAppPath(url.pathname)) {
        event.respondWith(networkFirst(req));
    }
});