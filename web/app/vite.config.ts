import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { defineConfig } from "vite";

// Relative asset URLs: the app works at a site root and in a subfolder alike.
export default defineConfig({
  base: "./",
  plugins: [{
    name: "openboard-offline-assets",
    generateBundle(_options, bundle) {
      const files = Object.keys(bundle).filter((name) => name.startsWith("assets/")).sort().map((name) => `./${name}`);
      const index = bundle["index.html"];
      const fingerprint = createHash("sha256").update(files.join("\n")).update(index?.type === "asset" ? index.source : "").update(readFileSync("public/assets/theme.js")).digest("hex").slice(0, 16);
      const source = `
const cacheName = ${JSON.stringify(`openboard-static-${fingerprint}`)};
const files = ${JSON.stringify(["./", "./assets/theme.js", ...files])};
// Everything is relative to the folder this file is served from.
const scope = new URL("./", self.location.href);
const home = scope.href;
const inScope = (path) => new URL(path, scope).pathname;
self.addEventListener("install", (event) => {
  event.waitUntil(caches.open(cacheName).then((cache) => cache.addAll(files.map((file) => new URL(file, scope).href))).then(() => self.skipWaiting()));
});
self.addEventListener("activate", (event) => {
  event.waitUntil(caches.keys().then((names) => Promise.all(names.filter((name) => name.startsWith("openboard-static-") && name !== cacheName).map((name) => caches.delete(name)))).then(() => self.clients.claim()));
});
self.addEventListener("fetch", (event) => {
  const url = new URL(event.request.url);
  if (event.request.method !== "GET" || url.origin !== self.location.origin || url.pathname.startsWith(inScope("v1/"))) return;
  if (event.request.mode === "navigate") {
    event.respondWith(fetch(event.request).then((response) => {
      if (response.ok) caches.open(cacheName).then((cache) => cache.put(home, response.clone()));
      return response;
    }).catch(() => caches.open(cacheName).then((cache) => cache.match(home))));
  } else if (url.pathname.startsWith(inScope("assets/"))) {
    event.respondWith(caches.open(cacheName).then((cache) => cache.match(event.request)).then((cached) => cached || fetch(event.request)));
  }
});`;
      this.emitFile({ type: "asset", fileName: "sw.js", source });
    },
  }],
});
