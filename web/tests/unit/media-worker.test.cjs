const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");
const { MessageChannel } = require("node:worker_threads");

const script = fs.readFileSync(path.join(__dirname, "../../media-worker.js"), "utf8");
const origin = "http://synthetic.localhost:32100";
const media = origin + "/api/v1/accounts/2/media/17?preview=1";
const grant = "a".repeat(64);

function worker(clientUrl, bearer = grant, online = true) {
  const events = new Map();
  const network = [];
  const client = { type: "window", url: clientUrl, postMessage(message, [port]) {
    assert.equal(message, "media-grant");
    port.postMessage(bearer);
    port.close();
  } };
  const self = {
    location: { origin },
    clients: { get: async id => id === "viewer" ? client : undefined },
    addEventListener: (name, handle) => events.set(name, handle),
  };
  vm.runInNewContext(script, {
    self, URL, Headers, Response, MessageChannel, setTimeout, clearTimeout,
    fetch: async (target, options) => {
      network.push({ target, options });
      if (!online) throw new TypeError("Synthetic worker unreachable");
      if (target.mode === "navigate") return new Response("synthetic sign-in shell", { status: 200 });
      return new Response("synthetic bytes", { status: 206 });
    },
  });
  return {
    network,
    request(url = media, clientId = "viewer", method = "GET", mode = "same-origin") {
      let response;
      const request = { url, method, mode, headers: new Headers({ Range: "bytes=0-14", "If-Range": '"test"' }) };
      events.get("fetch")({ request, clientId, respondWith: value => { response = value; } });
      return response;
    },
  };
}

test("The media worker obtains the signed-in tab grant on all scoped Viewer routes", async () => {
  for (const page of ["/", "/2", "/2/91", "/2/91/messages/17?folder=8", "/2/91/topics/13"]) {
    const service = worker(origin + page);
    assert.equal((await service.request()).status, 206, page);
    assert.equal(service.network.length, 1);
    const { target, options } = service.network[0];
    assert.equal(target.href, media);
    assert.equal(options.headers.get("Authorization"), "Bearer " + grant);
    assert.equal(options.headers.get("Range"), "bytes=0-14");
    assert.equal(options.headers.get("If-Range"), '"test"');
    assert.equal(options.cache, "no-store");
    assert.equal(options.credentials, "omit");
    assert.equal(options.redirect, "error");
  }
});

test("An exact original link relays the signed-in tab grant only for its requested download", async () => {
  const link = origin + "/message-links/492f36ea98114e70ad08db185da69df0";
  const download = origin + "/api/v1/accounts/2/media/17";
  const original = worker(link + "?history=401&original=17");
  assert.equal((await original.request(download, "viewer", "GET", "navigate")).status, 206);
  assert.equal(original.network[0].options.headers.get("Authorization"), "Bearer " + grant);
  assert.equal((await original.request(origin + "/api/v1/accounts/2/media/18")).status, 401);
  assert.equal((await original.request(media)).status, 401);
  assert.equal((await original.request(origin +
    "/api/v1/reader/accounts/2/chats/91/exports/01234567-89ab-cdef-0123-456789abcdef")).status, 401);
  assert.equal(original.network.length, 1);
  for (const client of [worker(link), worker(link + "?original=17"), worker(link + "?history=401&original=17", null)]) {
    assert.equal((await client.request(download, "viewer", "GET", "navigate")).status, 401);
    assert.equal(client.network.length, 0);
  }
  assert.equal((await original.request(download, "", "GET", "navigate")).status, 401);
});

test("Installable Viewer navigates to sign-in online and uses only a public unavailable page offline", async () => {
  for (const path of ["/", "/2", "/2/91", "/2/91/messages/17?folder=8", "/2/91/topics/13",
    "/message-links/492f36ea98114e70ad08db185da69df0", "/configuration/telegram-accounts"]) {
    const online = worker(origin + path);
    assert.equal(await (await online.request(origin + path, "", "GET", "navigate")).text(), "synthetic sign-in shell");
    const offline = worker(origin + path, null, false);
    const response = await offline.request(origin + path, "", "GET", "navigate");
    assert.equal(response.status, 503);
    assert.equal(response.headers.get("Cache-Control"), "no-store");
    const html = await response.text();
    assert.match(html, /TeleVault worker is unavailable/);
    assert.doesNotMatch(html, /<script|<form|Bearer|synthetic sign-in shell/);
  }
  const offline = worker(origin, null, false);
  for (const path of ["/api/v1/access/status", "/viewer-version", "/configuration/unknown", "/app.js", "/manifest.webmanifest"])
    assert.equal(offline.request(origin + path, "", "GET", "navigate"), undefined, path);
  assert.equal(offline.request("https://other.example/2/91", "", "GET", "navigate"), undefined);
  assert.equal(offline.network.length, 0);
  assert.doesNotMatch(script, /\bcaches\b|IndexedDB|localStorage/);
});

test("The shipped manifest uses a credential-free root entry, standalone display, and real icon sizes", () => {
  const assets = path.join(__dirname, "../..");
  const manifest = JSON.parse(fs.readFileSync(path.join(assets, "manifest.webmanifest"), "utf8"));
  assert.equal(manifest.id, "/");
  assert.equal(manifest.start_url, "/");
  assert.equal(manifest.scope, "/");
  assert.equal(manifest.display, "standalone");
  assert.deepEqual(manifest.icons.map(icon => icon.sizes), ["192x192", "512x512"]);
  for (const icon of manifest.icons) {
    const bytes = fs.readFileSync(path.join(assets, icon.src));
    assert.equal(bytes.toString("ascii", 12, 16), "IHDR");
    assert.equal(`${bytes.readUInt32BE(16)}x${bytes.readUInt32BE(20)}`, icon.sizes);
  }
  assert.match(fs.readFileSync(path.join(assets, "index.html"), "utf8"), /rel="manifest" href="\/manifest.webmanifest"/);
});

test("Unknown routes, other origins, and missing tab grants cannot use the media worker", async () => {
  for (const url of [origin + "/2/91/unknown/17", origin + "/configuration/storage", "http://other.localhost/2/91"]) {
    const service = worker(url);
    assert.equal((await service.request()).status, 401);
    assert.equal(service.network.length, 0);
  }
  const locked = worker(origin + "/2/91", null);
  const missingGrant = await locked.request();
  assert.equal(missingGrant.status, 401);
  assert.equal(missingGrant.headers.get("X-TeleVault-Media-Client"), "unavailable");
  assert.equal(locked.network.length, 0);
  const service = worker(origin + "/2/91");
  assert.equal((await service.request(media, "")).status, 401);
  assert.equal((await service.request(media, "viewer", "POST")).status, 401);
  assert.equal(service.request("http://other.localhost/api/v1/accounts/2/media/17"), undefined);
  assert.equal(service.request(origin + "/2/91/messages/17"), undefined);
  assert.equal(service.network.length, 0);
});

test("Only a specific export receipt can use the authorized download worker", async () => {
  const service = worker(origin + "/2/91");
  const exports = origin + "/api/v1/reader/accounts/2/chats/91/exports";
  const receipt = exports + "/01234567-89ab-cdef-0123-456789abcdef";
  assert.equal((await service.request(receipt)).status, 206);
  assert.equal(service.network[0].options.headers.get("Authorization"), "Bearer " + grant);
  assert.equal(service.network[0].options.cache, "no-store");
  assert.equal(service.request(exports), undefined);
  assert.equal(service.request(exports + "/invalid"), undefined);
  assert.equal((await service.request(receipt, "viewer", "POST")).status, 401);
  assert.equal(service.network.length, 1);
});
