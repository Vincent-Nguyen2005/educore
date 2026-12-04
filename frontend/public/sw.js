/* The build replaces the placeholder with a hash of its generated app shell. */
const CACHE = 'educore-shell-__CACHE_VERSION__'
const PREFIX = 'educore-shell-'

self.addEventListener('install', event => {
  event.waitUntil((async () => {
    const cache = await caches.open(CACHE)
    const index = await fetch('/', { cache: 'no-store' })
    if (!index.ok) throw new Error('Cannot cache application shell')
    const html = await index.clone().text()
    const assets = [...html.matchAll(/(?:src|href)="(\/assets\/[^\"]+)"/g)].map(match => match[1])
    if (!assets.length) throw new Error('Application shell has no build assets')
    await cache.put('/', index)
    await cache.addAll(assets)
    await self.skipWaiting()
  })())
})

self.addEventListener('activate', event => {
  event.waitUntil((async () => {
    for (const key of await caches.keys()) {
      if (key.startsWith(PREFIX) && key !== CACHE) await caches.delete(key)
    }
    await self.clients.claim()
  })())
})

self.addEventListener('fetch', event => {
  const request = event.request
  const url = new URL(request.url)
  if (request.method !== 'GET' || url.origin !== self.location.origin) return
  if (url.pathname === '/api' || url.pathname.startsWith('/api/')) return
  // API, authentication, and exam data never pass through the shell cache.
  if (request.mode === 'navigate') {
    event.respondWith((async () => {
      try { return await fetch(request) }
      catch { return await (await caches.open(CACHE)).match('/') || Response.error() }
    })())
  } else if (url.pathname.startsWith('/assets/')) {
    event.respondWith((async () => {
      const cache = await caches.open(CACHE)
      return await cache.match(request) || await fetch(request)
    })())
  }
})
