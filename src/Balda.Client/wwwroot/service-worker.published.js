// Production service worker (v2): caches Blazor WASM shell and handles Web Push notifications.
self.importScripts("./service-worker-assets.js");
self.addEventListener("install", event => event.waitUntil(onInstall(event)));
self.addEventListener("activate", event => event.waitUntil(onActivate(event)));
self.addEventListener("fetch", event => event.respondWith(onFetch(event)));

const cacheNamePrefix = "balda-offline-cache-";
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
const offlineAssetsInclude = [/\.dll$/, /\.pdb$/, /\.wasm/, /\.html/, /\.js$/, /\.json$/, /\.css$/, /\.woff$/, /\.png$/, /\.jpe?g$/, /\.gif$/, /\.ico$/, /\.blat$/, /\.dat$/, /\.svg$/, /\.webmanifest$/];
const offlineAssetsExclude = [/^service-worker\.js$/, /^service-worker-assets\.js$/];

async function onInstall() {
  const assetsRequests = self.assetsManifest.assets
    .filter(asset => offlineAssetsInclude.some(pattern => pattern.test(asset.url)))
    .filter(asset => !offlineAssetsExclude.some(pattern => pattern.test(asset.url)))
    .map(asset => new Request(asset.url, { integrity: asset.hash, cache: "no-cache" }));

  const cache = await caches.open(cacheName);
  await cache.addAll(assetsRequests);
  await self.skipWaiting();
}

async function onActivate() {
  const cacheKeys = await caches.keys();
  await Promise.all(
    cacheKeys
      .filter(key => key.startsWith(cacheNamePrefix) && key !== cacheName)
      .map(key => caches.delete(key))
  );
  await self.clients.claim();
}

async function onFetch(event) {
  if (event.request.method !== "GET") {
    return fetch(event.request);
  }

  const url = new URL(event.request.url);
  if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/hubs/") || url.pathname.startsWith("/auth/") || url.pathname.startsWith("/signin-oidc") || url.pathname.startsWith("/signout-callback-oidc") || url.pathname === "/healthz") {
    return fetch(event.request);
  }

  const shouldServeIndexHtml = event.request.mode === "navigate";
  const request = shouldServeIndexHtml ? "index.html" : event.request;
  const cache = await caches.open(cacheName);
  const cachedResponse = await cache.match(request);
  return cachedResponse || fetch(event.request);
}

self.addEventListener("push", event => {
  if (!event.data) return;
  let data = { title: "Балда", body: "Ваш ход!", url: "/" };
  try {
    data = { ...data, ...event.data.json() };
  } catch (_) {
    data.body = event.data.text();
  }

  event.waitUntil(
    self.registration.showNotification(data.title, {
      body: data.body,
      icon: "/icons/icon-192.png",
      badge: "/icons/icon-192.png",
      tag: data.gameId ? `balda-${data.gameId}` : "balda-turn",
      renotify: true,
      data: { url: data.url || "/" }
    })
  );
});

self.addEventListener("notificationclick", event => {
  event.notification.close();
  const targetUrl = (event.notification.data && event.notification.data.url) || "/";

  event.waitUntil(
    self.clients.matchAll({ type: "window", includeUncontrolled: true }).then(clients => {
      for (const client of clients) {
        if ("focus" in client) {
          client.navigate(targetUrl);
          return client.focus();
        }
      }
      return self.clients.openWindow(targetUrl);
    })
  );
});
