const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");
const { JSDOM } = require("jsdom");
const { act, createElement } = require("react");

const components = build({
  stdin: {
    contents: `
      export { Conversation } from "./conversation";
      export { DisplayTimeProvider } from "./display-time";
      export { ChatActionsMenu, ViewerMenu } from "./viewer-menu";
      export { MediaList } from "./reader-context";
      export { MessageCard } from "./message-card";
      export { ViewerAccess, ViewerThumbnailAccess } from "./viewer-access";
      export { readRoute } from "./reader-route";
    `,
    resolveDir: path.join(__dirname, "../.."),
  },
  bundle: true, format: "cjs", platform: "node", external: ["react", "react/jsx-runtime"], write: false,
}).then(result => {
  const module = { exports: {} };
  new Function("require", "module", result.outputFiles[0].text)(require, module);
  return module.exports;
});

const grant = "a".repeat(64);
const scope = { account: 7, chat: 92 };
const chatEndpoint = "/api/v1/reader/accounts/7/chats/92";

function mount(t) {
  const { window } = new JSDOM('<div id="fixture"></div>', { url: "https://synthetic.localhost/7/92" });
  const { document } = window;
  const globals = { window, document, HTMLElement: window.HTMLElement, Element: window.Element,
    Node: window.Node, IS_REACT_ACT_ENVIRONMENT: true };
  const original = Object.fromEntries(Object.keys(globals).map(key => [key, Object.getOwnPropertyDescriptor(globalThis, key)]));
  Object.assign(globalThis, globals);
  const { createRoot } = require("react-dom/client");
  const root = createRoot(document.querySelector("#fixture"));
  t.after(async () => {
    try { await act(async () => root.unmount()); }
    finally {
      for (const [key, descriptor] of Object.entries(original)) {
        if (descriptor) Object.defineProperty(globalThis, key, descriptor);
        else delete globalThis[key];
      }
      window.close();
    }
  });
  return { document, window, render: element => act(async () => root.render(element)) };
}

function message(id, time, sender, senderKey, outgoing = false) {
  const sentAt = Date.parse(time) / 1000;
  return { anchor: { chat: scope.chat, message: id }, observation: id, text: `Archived note ${id}`,
    sent_at: sentAt, observed_at: sentAt, edited_at: null, sender, sender_key: senderKey,
    outgoing, reply_to: null, deleted: false, revisions: 1, media: [] };
}

function conversationProps(route, overrides = {}) {
  const noop = () => {};
  return {
    grant, scope, route, active: true, mediaReady: false, wallpaper: { kind: "plain", mime: null, image: null },
    restoringEntry: false, deletedExpansions: { opened: new Set(), remember: noop },
    gallery: false, openGallery: noop, closeGallery: noop, openMessage: noop, openRecording: noop,
    openChat: noop, openExport: noop, openChanges: noop, openTopic: noop, openAllMessages: noop,
    openHistoryFilter: noop, reportContext: noop, tagLink: noop, expandTranscripts: false, lock: noop,
    ...overrides,
  };
}

function timelineLayout(window) {
  // The DOM unit test supplies deterministic geometry. Rows are 40 px tall in an 80 px viewport.
  Object.defineProperties(window.HTMLElement.prototype, {
    clientHeight: { configurable: true, get() { return this.matches(".timeline") ? 80 : 0; } },
    scrollHeight: { configurable: true, get() { return this.querySelectorAll("[data-message]").length * 40; } },
    getBoundingClientRect: { configurable: true, value() {
      const frame = this.closest(".timeline");
      const index = frame ? [...frame.querySelectorAll("[data-message]")].indexOf(this) : -1;
      const top = index === -1 ? 0 : index * 40 - frame.scrollTop;
      return new window.DOMRect(0, top, 320, index === -1 ? 80 : 40);
    } },
  });
}

test("The conversation renders chronological sender runs and keeps the restored row in place when earlier history loads", async t => {
  const { Conversation, DisplayTimeProvider, readRoute } = await components;
  const { document, window, render } = mount(t);
  const route = readRoute("/7/92");
  window.localStorage.setItem("televault.viewer.time-zone", "America/New_York");
  timelineLayout(window);
  const earlier = message(11, "2025-11-25T04:57:00Z", "Robin", "person:101");
  const rows = [
    message(12, "2025-11-25T04:58:00Z", "Robin", "person:101"),
    message(13, "2025-11-25T04:59:00Z", "Robin", "person:101"),
    message(14, "2025-11-25T05:01:00Z", "Robin", "person:101"),
    message(15, "2025-11-25T05:03:00Z", "Avery", "person:102"),
    message(16, "2025-11-25T05:20:00Z", "Avery", "person:102"),
    message(17, "2025-11-25T05:21:00Z", "Sam", "person:103", true),
  ];
  const requestPages = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    if (url === `${chatEndpoint}/topics`) return Response.json({ forum: false, topics: [] });
    if (url === `${chatEndpoint}/pins?current=true`) return Response.json({ total: 0, current: 0, pins: [], next: null });
    assert.equal(url, chatEndpoint);
    assert.equal(options.method, "POST");
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    const request = JSON.parse(options.body);
    requestPages.push(request);
    const before = request.page === "before";
    return Response.json({ ...scope, rows: before ? [earlier] : rows,
      older: !before, newer: false, oldest: earlier.anchor, newest: rows.at(-1).anchor, migration: null,
      summary: { ...scope, account_name: "Workshop archive", name: "Planning group", peer_kind: "group",
        selected: true, desired_revision: 1, applied_revision: 1 } });
  });

  await render(createElement(DisplayTimeProvider, { children: () => createElement(Conversation, conversationProps(route, {
    restoringEntry: true, restore: { ...rows[1].anchor, offset: 5 },
  })) }));

  const frame = document.querySelector('[aria-label="Message timeline"]');
  const rendered = () => [...frame.querySelectorAll("[data-message]")];
  assert.equal(document.querySelector(".conversation-heading h1").textContent, "Planning group");
  assert.equal(document.querySelector(".conversation-heading p").textContent, "Group · Workshop archive");
  assert.deepEqual(rendered().map(row => row.dataset.message), ["92:12", "92:13", "92:14", "92:15", "92:16", "92:17"]);
  assert.deepEqual(rendered().map(row => row.dataset.runStart), ["true", "false", "true", "true", "true", "true"]);
  assert.deepEqual(rendered().map(row => row.dataset.outgoing), ["false", "false", "false", "false", "false", "true"]);
  assert.deepEqual(rendered().map(row => row.querySelector(".message-avatar")?.textContent ?? null),
    [null, "RO", "RO", "AV", "AV", null]);
  assert.deepEqual([...frame.querySelectorAll(".message-day")].map(day => day.textContent),
    ["November 24, 2025", "November 25, 2025"]);
  assert.equal(frame.querySelector(".timeline-boundary"), null);
  assert.equal(document.querySelector(".conversation").querySelector("textarea, [contenteditable]"), null);
  const restoredRow = frame.querySelector('[data-message="92:13"]');
  assert.equal(restoredRow.getBoundingClientRect().top, 5);
  await act(async () => frame.querySelector(".page-messages").click());
  assert.deepEqual(requestPages, [
    { page: "around", anchor: { chat: 92, message: 13 } },
    { page: "before", anchor: { chat: 92, message: 12 }, seen_through: { chat: 92, message: 17 } },
  ]);
  assert.equal(rendered()[0].dataset.message, "92:11");
  assert.equal(restoredRow.getBoundingClientRect().top, 5);
  assert.equal(frame.querySelector(".page-messages"), null);
  assert.match(frame.querySelector(".timeline-boundary").textContent, /Earlier Telegram messages may be unavailable/);
});

test("Viewer and chat menus show actual grants and contextual routes and return focus when dismissed", async t => {
  const { ChatActionsMenu, ViewerAccess, ViewerMenu, readRoute } = await components;
  const { document, window, render } = mount(t);
  const route = readRoute("/7/92", "?folder=archived");
  const actions = [];
  const counts = t.mock.method(globalThis, "fetch", async url =>
    url === `${chatEndpoint}/history-counts` ? Response.json({ edited: 2, deleted: 0 }) : new Response(null, { status: 404 }));
  const noop = () => {};
  const navigate = target => actions.push(target);
  const draw = (kind, mediaClient = "ready", hideStatistics = false) => render(createElement(ViewerAccess.Provider, { value: kind },
    createElement(ViewerMenu, { route, account: scope.account, readerName: kind === "reader" ? "Avery" : null,
      mediaClient, hideStatistics, navigate, settings: noop, signOut: noop }),
    createElement(ChatActionsMenu, { route, scope, folder: "archived", back: "/7/92?folder=archived",
      statisticsPath: hideStatistics ? undefined : "/7/92?folder=archived&view=statistics", grant, lock: noop, sequence: 1, navigate,
      expandTranscripts: false, toggleTranscripts: noop, openExport: trigger => actions.push(trigger) })));
  const trigger = label => [...document.querySelectorAll('button[aria-haspopup="menu"]')].find(button => button.textContent === label);
  const menu = () => document.querySelector('[role="menu"]');
  const item = label => [...menu().querySelectorAll('[role="menuitem"]')].find(element => element.textContent === label);
  const key = (element, key) => act(async () => element.dispatchEvent(new window.KeyboardEvent("keydown",
    { key, bubbles: true, cancelable: true })));
  const click = element => act(async () => element.click());
  const description = () => document.getElementById(menu().getAttribute("aria-describedby")).textContent;

  await draw("administrator");
  const viewer = trigger("Viewer menu");
  const chat = trigger("More actions");
  await key(viewer, "ArrowDown");
  assert.equal(document.activeElement, item("What changed"));
  assert.match(description(), /Local administrator.*Original downloads allowed/);
  assert.equal(item("Configuration").getAttribute("href"), "/configuration/telegram-accounts?account=7");
  for (const [state, label] of [["connecting", /Preparing downloads/], ["unavailable", /Downloads unavailable in this tab/]]) {
    await draw("administrator", state);
    assert.match(description(), label);
  }
  await key(document.activeElement, "Escape");
  assert.equal(menu(), null);
  assert.equal(document.activeElement, viewer);

  await click(chat);
  assert.equal(item("Edited messages (2)").getAttribute("href"), "/7/92?folder=archived&show=edited");
  assert.equal(item("Deleted messages (0)").getAttribute("href"), "/7/92?folder=archived&show=deleted");
  assert.equal(item("Chat statistics").getAttribute("href"), "/7/92?folder=archived&view=statistics");
  assert.equal(counts.mock.calls[0].arguments[0], `${chatEndpoint}/history-counts`);
  await click(item("Export chat"));
  assert.deepEqual(actions.splice(0), [chat]);
  assert.equal(document.activeElement, chat);

  await draw("reader", "unavailable", true);
  await click(viewer);
  assert.match(description(), /Avery.*Read-only access.*Downloads disabled/);
  assert.ok(item("Dashboard"));
  assert.equal(item("Configuration"), undefined);
  assert.equal(item("Statistics"), undefined);
  await key(document.activeElement, "Escape");
  await click(chat);
  assert.equal(item("Export chat"), undefined);
  assert.equal(item("Chat statistics"), undefined);
  assert.ok(item("Expand all transcripts"));
  assert.equal(document.activeElement, item("What changed in this chat"));
  await key(document.activeElement, "ArrowDown");
  assert.equal(document.activeElement, item("Edited messages (2)"));
  await key(document.activeElement, " ");
  assert.deepEqual(actions, ["/7/92?folder=archived&show=edited"]);
  assert.equal(menu(), null);
  assert.equal(document.activeElement, chat);
});

test("A named reader can open retained attachment thumbnails without loading original media", async t => {
  const { MediaList, MessageCard, ViewerAccess, ViewerThumbnailAccess } = await components;
  const { document, render } = mount(t);
  const calls = [];
  const fetch = t.mock.method(globalThis, "fetch", async (url, options) => {
    calls.push(url);
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    assert.equal(options.cache, "no-store");
    if (url.endsWith("/51/thumbnail") || url.endsWith("/52/thumbnail"))
      return new Response(new Uint8Array([0xff, 0xd8, 0xff, 0xd9]), { headers: { "Content-Type": "image/jpeg" } });
    return new Response(null, { status: url.endsWith("/53/thumbnail") ? 404 : 401 });
  });
  let objectNumber = 0;
  t.mock.method(URL, "createObjectURL", blob => {
    assert.equal(blob.type, "image/jpeg");
    return `blob:synthetic-${++objectNumber}`;
  });
  const disposed = t.mock.method(URL, "revokeObjectURL", () => {});
  const lock = t.mock.fn();
  const attachment = (id, name, has_thumbnail = true) => ({ id, name, has_thumbnail, position: 0,
    state: "available", kind: "video", preview: "video/mp4" });
  await render(createElement(ViewerAccess.Provider, { value: "reader" },
    createElement(ViewerThumbnailAccess.Provider, { value: { grant, lock } },
      createElement(MediaList, { account: 7, inline: true, ready: true, items: [
        attachment(51, "Workshop recording"), attachment(53, "Missing recording"), attachment(54, "Revoked recording"),
        attachment(55, "Older recording", false),
      ] }),
      createElement(MessageCard, { account: 7, ready: false, media: [attachment(52, "Preview")],
        detail: { kind: "web_preview", site: null, title: "Synthetic page", description: null, url: null, image_position: 0 },
      }))));

  const thumbnail = id => document.querySelector(`img[alt="${id} thumbnail"]`);
  const control = name => [...document.querySelectorAll(".retained-thumbnail button")].find(button => button.ariaLabel.endsWith(name));
  const click = element => act(async () => element.click());
  assert.equal(fetch.mock.callCount(), 0);
  assert.equal(control("Older recording"), undefined);
  assert.doesNotMatch(document.body.textContent, /Save original|Open full preview|Play audio/);
  assert.equal(document.querySelector("video, audio"), null);

  await click(control("Workshop recording"));
  assert.equal(thumbnail("Workshop recording").getAttribute("src"), "blob:synthetic-1");
  await click(control("Workshop recording"));
  assert.equal(thumbnail("Workshop recording"), null);
  assert.equal(disposed.mock.calls[0].arguments[0], "blob:synthetic-1");
  await click(control("link preview"));
  assert.equal(thumbnail("link preview").getAttribute("src"), "blob:synthetic-2");
  assert.doesNotMatch(document.body.textContent, /Preview image unavailable/);
  await click(control("Missing recording"));
  assert.match(document.body.textContent, /Thumbnail unavailable/);
  await click(control("Revoked recording"));
  assert.equal(lock.mock.callCount(), 1);
  assert.deepEqual(calls, [51, 52, 53, 54].map(id => `/api/v1/reader/accounts/7/media/${id}/thumbnail`));
});

test("The read-only poll card shows current, earlier, and unavailable results at the correct chat scope", async t => {
  const { MessageCard } = await components;
  const { document, render } = mount(t);
  const observed = Date.parse("2025-11-25T12:00:00Z") / 1000;
  const quiz = {
    kind: "poll", question: "Which proof?", quiz: true, closed: true,
    choices: [{ key: "a", text: "Blue" }],
    results: { total: 3, votes: [{ key: "a", count: 2, correct: true }] },
  };
  const earlier = { ...quiz, closed: false, results: { total: 1, votes: [{ key: "a", count: 1, correct: null }] } };
  const next = { batch: 18, ordinal: 0 };
  const endpoint = `${chatEndpoint}/messages/19/poll-history`;
  const fetch = t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === endpoint) return Response.json({ observations: [{ cursor: next, observed_at: observed, detail: quiz }], next });
    assert.equal(url, `${endpoint}?batch=18&ordinal=0`);
    return Response.json({ observations: [{ cursor: { batch: 17, ordinal: 0 }, observed_at: observed - 3600, detail: earlier }], next: null });
  });
  await render(createElement("section", null,
    createElement(MessageCard, { detail: quiz, media: [], ready: false, account: scope.account, observed,
      poll: { grant, account: scope.account, anchor: { chat: scope.chat, message: 19 }, lock: () => {} },
    }),
    createElement(MessageCard, { detail: { ...quiz, question: null, quiz: null, closed: null, choices: [], results: null },
      media: [], ready: false, account: scope.account,
    })));

  const button = label => [...document.querySelectorAll("button")].find(item => item.textContent === label);
  const current = document.querySelector('[aria-label="Quiz"]');
  const unavailable = document.querySelector('[aria-label="Poll"]');
  assert.equal(fetch.mock.callCount(), 0);
  assert.equal(current.querySelector("progress").value, 67);
  assert.match(current.textContent, /3 voters · Closed/);
  assert.match(unavailable.textContent, /Poll details unavailable/);
  assert.equal(unavailable.querySelector("button, progress"), null);
  await act(async () => button("View poll observations").click());
  await act(async () => button("Load older observations").click());
  const history = [...document.querySelectorAll(".poll-history > ol > li")];
  assert.equal(history.length, 2);
  assert.match(history[0].textContent, /Observed .*12:00 PM/);
  assert.match(history[1].textContent, /Observed .*11:00 AM/);
  assert.match(history[0].textContent, /3 voters · Closed/);
  assert.match(history[1].textContent, /1 voter/);
  assert.doesNotMatch(history[1].textContent, /Closed/);
  assert.equal(history[1].querySelector("progress").value, 100);
  assert.equal(current.querySelector("input, select, textarea"), null);
  assert.deepEqual([...current.querySelectorAll("button")].map(item => item.textContent), ["Hide poll observations"]);
});

test("Inline archive previews reserve their dimensions and gate GIF playback by visibility and reduced motion", async t => {
  const { MediaList } = await components;
  const { document, window, render } = mount(t);
  Object.defineProperty(document, "hidden", { value: false });
  const motion = { matches: true, addEventListener() {}, removeEventListener() {} };
  let intersection;
  const original = { matchMedia: globalThis.matchMedia, IntersectionObserver: globalThis.IntersectionObserver };
  globalThis.matchMedia = () => motion;
  globalThis.IntersectionObserver = class {
    constructor(callback) { intersection = callback; }
    observe() {}
    disconnect() { intersection = undefined; }
  };
  t.after(() => {
    for (const [key, value] of Object.entries(original)) {
      if (value === undefined) delete globalThis[key];
      else globalThis[key] = value;
    }
  });
  t.mock.method(window.HTMLMediaElement.prototype, "pause", () => {});
  t.mock.method(window.HTMLMediaElement.prototype, "load", () => {});
  const items = [
    { id: 51, name: "Panorama", kind: "photo", preview: "image/jpeg", state: "available", width: 480, height: 120 },
    { id: 52, name: "Archived clip", kind: "video", preview: "video/mp4", state: "available" },
    { id: 53, name: "Archive animation", kind: "animation", preview: "image/gif", state: "available", width: 200, height: 100 },
    { id: 54, name: "Missing photo", kind: "photo", preview: "image/jpeg", state: "unavailable" },
  ];
  await render(createElement(MediaList, { account: 7, inline: true, ready: true, items }));
  const [panorama, clip, animation, missing] = [...document.querySelectorAll(".media-item")];
  const ratio = item => {
    const [width, height = 1] = item.querySelector(".inline-media").style.aspectRatio.split("/").map(Number);
    return width / height;
  };
  const photo = panorama.querySelector("img");
  assert.equal(photo.width, 480);
  assert.equal(photo.height, 120);
  assert.equal(ratio(panorama), 4);
  assert.equal(photo.getAttribute("src"), "/api/v1/accounts/7/media/51?preview=1");
  assert.equal(clip.querySelector("video").controls, true);
  assert.ok(clip.querySelector("video").getAttribute("src").endsWith("/media/52?preview=1"));
  assert.ok(Math.abs(ratio(clip) - 4 / 3) < 0.00001);
  assert.equal(missing.querySelector("img, video, a"), null);
  assert.match(missing.textContent, /Original was not captured/);

  const visibility = visible => act(async () => intersection([{ isIntersecting: visible, intersectionRatio: visible ? 0.8 : 0 }]));
  assert.equal(ratio(animation), 2);
  assert.equal(animation.querySelector("img"), null);
  await visibility(true);
  assert.equal(animation.querySelector("img"), null);
  await act(async () => animation.querySelector(".inline-media button").click());
  assert.equal(animation.querySelector("img").getAttribute("src"), "/api/v1/accounts/7/media/53?preview=1");
  await visibility(false);
  await visibility(true);
  assert.equal(animation.querySelector("img"), null);
});

test("Conversation albums render representative sizes, preserve attachments and captions, and fold a deleted member", async t => {
  const { Conversation, readRoute } = await components;
  const { document, render } = mount(t);
  const originalMatch = globalThis.matchMedia;
  globalThis.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
  t.after(() => {
    if (originalMatch === undefined) delete globalThis.matchMedia;
    else globalThis.matchMedia = originalMatch;
  });
  const sizes = [2, 3, 6];
  const rows = sizes.flatMap((size, albumIndex) => Array.from({ length: size }, (_, i) => {
    const id = 10 + albumIndex * 10 + i;
    const row = message(id, "2025-11-25T09:00:00Z", "Robin", "person:101");
    const deleted = id === 11;
    return {
      ...row, album: String(albumIndex + 100), deleted, deleted_media_kind: deleted ? "photo" : null,
      text: deleted ? null : i === 0 ? `Caption for album ${albumIndex + 1}` : null,
      media: deleted ? [] : [{ id: id + 100, position: 0, name: `Photo ${id}`, preview: "image/jpeg", state: "available", kind: "photo" }],
      reactions: albumIndex === 1 ? { cursor: { batch: id, ordinal: 0 }, observed_at: row.sent_at,
        provenance: "live", counts: [{ kind: "emoji", value: "👍", count: 2 }], earlier: false } : null,
    };
  }));
  t.mock.method(globalThis, "fetch", async url => {
    if (url === `${chatEndpoint}/topics`) return Response.json({ forum: false, topics: [] });
    if (url === `${chatEndpoint}/pins?current=true`) return Response.json({ total: 0, current: 0, pins: [], next: null });
    assert.equal(url, chatEndpoint);
    return Response.json({ ...scope, rows, older: false, newer: false, newest: rows.at(-1).anchor, migration: null,
      summary: { ...scope, account_name: "Workshop archive", name: "Planning group", peer_kind: "group",
        selected: true, desired_revision: 1, applied_revision: 1 } });
  });
  const retained = [];
  await render(createElement(Conversation, conversationProps(readRoute("/7/92"), {
    mediaReady: true, deletedExpansions: { opened: new Set(), remember: (...args) => retained.push(args) },
  })));
  const albums = [...document.querySelectorAll(".media-album")];
  assert.deepEqual(albums.map(album => album.getAttribute("aria-label")), sizes.map(size => `Album, ${size} messages`));
  assert.deepEqual(albums.map(album => album.querySelector(".album-tiles").dataset.size), ["2", "3", "5"]);
  assert.deepEqual(albums.map(album => [...album.querySelectorAll("[data-message]")].map(row => row.dataset.message)),
    [["92:10", "92:11"], ["92:20", "92:21", "92:22"], ["92:30", "92:31", "92:32", "92:33", "92:34", "92:35"]]);
  assert.deepEqual(albums.map(album => [...album.querySelectorAll(".message-body")].map(body => body.textContent)),
    [["Caption for album 1"], ["Caption for album 2"], ["Caption for album 3"]]);
  const reactions = albums[1].querySelectorAll(".album-reactions .reaction-counts li");
  assert.equal(reactions.length, 1);
  assert.equal(reactions[0].getAttribute("aria-label"), "👍, 2");
  assert.ok(reactions[0].closest('[aria-label="Album reactions"]'));
  assert.deepEqual([...albums[1].querySelectorAll('a[href*="/media/"]')].map(link => link.getAttribute("href")),
    [120, 121, 122].map(id => `/api/v1/accounts/7/media/${id}`));
  const deleted = albums[0].querySelector('[data-message="92:11"]');
  assert.match(deleted.textContent, /Deleted photo.*Observed deleted/);
  assert.equal(deleted.querySelector("img"), null);
  const show = [...deleted.querySelectorAll("button")].find(button => button.textContent === "Show retained content");
  await act(async () => show.click());
  assert.deepEqual(retained, [[7, { chat: 92, message: 11 }, true]]);
});
