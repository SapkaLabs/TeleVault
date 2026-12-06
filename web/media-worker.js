const mediaPath = /^\/api\/v1\/accounts\/[1-9]\d{0,18}\/media\/[1-9]\d{0,18}$/;
const exportPath = /^\/api\/v1\/reader\/accounts\/[1-9]\d{0,18}\/chats\/[1-9]\d{0,18}\/exports\/[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/;
const launchPath = /^\/open\/[a-f0-9]{32}$/;
const viewerPath = /^\/[1-9]\d{0,18}(?:\/[1-9]\d{0,18}(?:\/(?:messages|topics)\/[1-9]\d{0,18})?)?\/?$/;
const archivedLinkPath = /^\/message-links\/[a-f0-9]{32}\/?$/i;
const shellEntries = new Set(["/", "/configuration/telegram-accounts", "/configuration/capture-policy", "/configuration/storage", "/profile"]);

self.addEventListener("install", event => event.waitUntil(self.skipWaiting()));
self.addEventListener("activate", event => event.waitUntil(self.clients.claim()));

self.addEventListener("fetch", event => {
  const target = new URL(event.request.url);
  if (target.origin !== self.location.origin) return;
  if (mediaPath.test(target.pathname) || exportPath.test(target.pathname)) {
    event.respondWith(authorize(event, target));
  } else if (event.request.mode === "navigate" && event.request.method === "GET" &&
      (shellEntries.has(target.pathname) || viewerPath.test(target.pathname) || archivedLinkPath.test(target.pathname))) {
    event.respondWith(navigate(event.request));
  }
});

async function navigate(request) {
  try {
    const response = await fetch(request);
    if (response.status !== 503) return response;
  } catch { /* The worker is unreachable. The fallback never reads cached archive data. */ }
  return new Response(`<!doctype html><html lang="en"><meta charset="utf-8">
    <meta name="viewport" content="width=device-width, initial-scale=1">
    <meta name="color-scheme" content="light dark"><title>TeleVault · Worker unavailable</title>
    <main><h1>TeleVault worker is unavailable</h1>
    <p>Start the TeleVault desktop app, then try again here.</p>
    <p><a href="">Try again</a></p></main></html>`, {
    status: 503,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store",
      "Content-Security-Policy": "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'" },
  });
}

async function authorize(event, target) {
  if (!["GET", "HEAD"].includes(event.request.method) || !event.clientId) return denied();
  const client = await self.clients.get(event.clientId);
  if (!client || client.type !== "window") return denied();
  const opening = new URL(client.url);
  const linkedOriginal = archivedLinkPath.test(opening.pathname) && mediaPath.test(target.pathname) && !target.search &&
    /^[1-9]\d{0,18}$/.test(opening.searchParams.get("history") ?? "") &&
    opening.searchParams.get("original") === target.pathname.split("/").at(-1);
  if (opening.origin !== self.location.origin ||
      (opening.pathname !== "/" && !viewerPath.test(opening.pathname) && !launchPath.test(opening.pathname) && !linkedOriginal)) {
    return denied();
  }

  const grant = await new Promise(resolve => {
    const channel = new MessageChannel();
    const timer = setTimeout(() => finish(null), 1_500);
    function finish(value) {
      clearTimeout(timer);
      channel.port1.close();
      resolve(value);
    }
    channel.port1.onmessage = message => finish(message.data);
    try {
      client.postMessage("media-grant", [channel.port2]);
    } catch {
      finish(null);
    }
  });
  if (typeof grant !== "string" || !/^[a-f0-9]{64}$/.test(grant)) return denied();

  const headers = new Headers({ Authorization: "Bearer " + grant });
  for (const header of ["Range", "If-Range"]) {
    const value = event.request.headers.get(header);
    if (value !== null) headers.set(header, value);
  }
  return fetch(target, {
    headers, method: event.request.method, credentials: "omit", cache: "no-store", redirect: "error",
  });
}

function denied() {
  return new Response(null, { status: 401,
    headers: { "Cache-Control": "no-store", "X-TeleVault-Media-Client": "unavailable" } });
}
