const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");
const { JSDOM } = require("jsdom");
const { act, createElement, useCallback, useState } = require("react");

const components = build({
  stdin: {
    contents: `
      export { Conversation } from "./conversation";
      export { DisplayTimeProvider } from "./display-time";
      export { EditMarker } from "./edit-marker";
      export { ChatActionsMenu, ViewerMenu } from "./viewer-menu";
      export { lightboxQueue, MediaLightbox } from "./media-lightbox";
      export { MediaList } from "./reader-context";
      export { MessageCard } from "./message-card";
      export { PinStrip } from "./pinned-messages";
      export { TelegramSettings } from "./telegram-settings";
      export { RichText } from "./rich-text";
      export { ViewerAccess, ViewerThumbnailAccess } from "./viewer-access";
      export { readRoute, viewerMessagePath } from "./reader-route";
      export { rememberDeletedExpansion } from "./deleted-message-expansion";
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
  const globals = { window, document, HTMLElement: window.HTMLElement, HTMLMediaElement: window.HTMLMediaElement, Element: window.Element,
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

function dialogLayout(window) {
  Object.defineProperties(window.HTMLDialogElement.prototype, {
    showModal: { value() { this.open = true; }, configurable: true },
    close: { value() { this.open = false; }, configurable: true },
  });
  Object.defineProperty(window.HTMLElement.prototype, "getClientRects", {
    value() { return [new window.DOMRect(0, 0, 20, 20)]; }, configurable: true,
  });
}

test("Telegram settings confirm erasure of one disconnected account and offer a scoped cleanup retry", async t => {
  const { TelegramSettings } = await components;
  const { document, window, render } = mount(t);
  dialogLayout(window);
  const disconnected = { id: 7, name: "Workshop archive", attempt: null, phase: { kind: "disconnected" },
    archive_erasure: { revision: 4, cleanup_pending: false } };
  const connected = { id: 8, name: "Other archive", attempt: null, phase: { kind: "connected", paused: false } };
  const commands = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === "/api/v1/telegram/setup")
      return Response.json({ registered: true, registration_unavailable: false, accounts: [disconnected, connected] });
    assert.equal(url, "/api/v1/telegram/accounts/7/archive-erasure");
    assert.equal(options.method, "POST");
    commands.push(JSON.parse(options.body));
    disconnected.archive_erasure = commands.length === 1
      ? { revision: 5, cleanup_pending: true } : { revision: 5, cleanup_pending: false };
    return commands.length === 1 ? Response.json({ state: "cleanup_pending" }, { status: 202 }) : Response.json({ state: "complete" });
  });
  await render(createElement(TelegramSettings, { grant, lock: () => assert.fail("Unexpected lock"), navigate() {} }));
  const button = (label, root = document) => [...root.querySelectorAll("button")].find(item => item.textContent === label);
  const dialog = () => document.querySelector("dialog");
  const click = item => act(async () => item.click());
  const type = value => act(async () => {
    const input = dialog().querySelector("input");
    Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value").set.call(input, value);
    input.dispatchEvent(new window.Event("input", { bubbles: true }));
  });
  assert.equal(button("Delete archive…", document.querySelector('[aria-label="Other archive"]')), undefined);
  await click(button("Delete archive…"));
  assert.match(dialog().textContent, /Delete archive for Workshop archive/);
  assert.equal(button("Permanently delete archive").disabled, true);
  await type("Other archive");
  assert.equal(button("Permanently delete archive").disabled, true);
  assert.deepEqual(commands, []);
  await click(button("Close", dialog()));
  assert.equal(dialog(), null);
  assert.deepEqual(commands, []);

  await click(button("Delete archive…"));
  await type("Workshop archive");
  await click(button("Permanently delete archive"));
  assert.deepEqual(commands, [{ revision: 4, confirmation: "Workshop archive" }]);
  assert.match(document.body.textContent, /File cleanup is pending for Workshop archive/);
  assert.equal(button("Request login code", document.querySelector('[aria-label="Workshop archive"]')), undefined);
  await click(button("Retry file cleanup"));
  await type("Workshop archive");
  await click(button("Finish deleting archive"));
  assert.deepEqual(commands, [{ revision: 4, confirmation: "Workshop archive" }, { revision: 5, confirmation: "Workshop archive" }]);
  assert.match(document.body.textContent, /Archive deleted for Workshop archive/);
  assert.ok(button("Request login code", document.querySelector('[aria-label="Workshop archive"]')));
});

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

test("Captured history opens at the edited message, pages from the first capture, and restores the edit control", async t => {
  const { Conversation, DisplayTimeProvider, readRoute } = await components;
  const { document, window, render } = mount(t);
  timelineLayout(window);
  const scrolled = [];
  const frames = [];
  window.HTMLElement.prototype.scrollIntoView = function () { scrolled.push(this); };
  window.requestAnimationFrame = callback => frames.push(callback);
  const note = message(17, "2025-11-25T05:03:00Z", "Robin", "person:101");
  const oldMedia = { id: 21, name: "draft.jpg", state: "unavailable", kind: "photo", preview: null };
  const newMedia = { id: 22, name: "final.jpg", state: "available", kind: "photo", preview: "image/jpeg" };
  const first = { id: 41, text: "Draft schedule", sent_at: note.sent_at, edited_at: note.sent_at,
    seen_at: note.sent_at + 10, sender: note.sender, provenance: "live", resolution: "confirmed", deleted: false,
    media_signature: "draft", media: [oldMedia] };
  const rewritten = { ...first, id: 42, text: "Final schedule", seen_at: first.seen_at + 10 };
  const formatted = { ...rewritten, id: 43, seen_at: rewritten.seen_at + 10,
    entities: [{ kind: "bold", offset: 0, length: 5, value: null }] };
  const replaced = { ...formatted, id: 44, seen_at: formatted.seen_at + 10, media_signature: "final", media: [newMedia] };
  const row = { ...note, text: replaced.text, observation: replaced.id, edited_at: replaced.seen_at, revisions: 4 };
  const endpoint = `${chatEndpoint}/messages/17`;
  const requested = [];
  const historyPages = new Map([
    [`${endpoint}/history?around=44`, { revisions: [formatted, replaced], next: null, has_earlier: true }],
    [`${endpoint}/history`, { revisions: [first, rewritten, formatted], next: 43 }],
    [`${endpoint}/history?after=43`, { revisions: [replaced], next: null }],
  ]);
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === `${chatEndpoint}/topics`) return Response.json({ forum: false, topics: [] });
    if (url === `${chatEndpoint}/pins?current=true`) return Response.json({ total: 0, current: 0, pins: [], next: null });
    if (url === `${endpoint}/previous-edit?current=44`)
      return Response.json({ previous: { text: formatted.text, observed_at: formatted.seen_at } });
    const page = historyPages.get(url);
    if (page) {
      requested.push(url);
      return Response.json({ account: scope.account, anchor: row.anchor, current_observation: replaced.id,
        first_seen_edited: true, ...page });
    }
    assert.equal(url, chatEndpoint);
    return Response.json({ ...scope, rows: [row], older: false, newer: false, newest: row.anchor, migration: null,
      summary: { ...scope, account_name: "Workshop archive", name: "Planning group", peer_kind: "group",
        selected: true, desired_revision: 1, applied_revision: 1 } });
  });
  const route = readRoute("/7/92");
  await render(createElement(DisplayTimeProvider, { children: () => createElement(Conversation, conversationProps(route)) }));
  const edited = document.querySelector(".edit-marker button");
  const click = element => act(async () => element.click());
  const panel = () => document.querySelector(".reader-context");
  const rows = () => [...panel().querySelectorAll(".revision-list > li")];
  const button = label => [...panel().querySelectorAll("button")].find(element => element.textContent === label);
  await click(edited);
  assert.equal(panel().querySelector("h2").textContent, "Captured history");
  assert.equal(document.activeElement.closest(".revision-list") !== null, true, "The history receives focus");
  assert.equal(document.activeElement.dataset.highlight, "true");
  assert.deepEqual(scrolled.map(element => element.dataset.highlight), ["true"]);
  assert.match(panel().querySelector(".history-coverage").textContent,
    /already edited when first captured.*Earlier or intermediate changes may be missing/);
  assert.match(rows()[1].textContent, /Current archived state.*Selected observation/);

  await click(button("Show history from the beginning"));
  assert.equal(rows().length, 3);
  await click(button("More observations"));
  const [initial, textEdit, formattingEdit, mediaEdit] = rows();
  assert.match(initial.textContent, /Draft schedule/);
  assert.match(textEdit.textContent, /Text changed/);
  assert.match(formattingEdit.textContent, /Formatting changed/);
  assert.equal(formattingEdit.querySelector(".message-body strong").textContent, "Final");
  assert.match(mediaEdit.textContent, /Attachments changed/);
  assert.match(mediaEdit.textContent, /final\.jpg/);
  assert.equal(button("More observations"), undefined);
  assert.deepEqual(requested, [...historyPages.keys()]);

  await click(textEdit.querySelector("button[aria-expanded]"));
  assert.equal(textEdit.querySelector("del").textContent, "Draft");
  assert.equal(textEdit.querySelector("ins").textContent, "Final");
  assert.match(textEdit.querySelector('[aria-label="Earlier captured version"]').textContent, /Original was not captured/);
  await click(button("Back to conversation"));
  await act(async () => { for (const callback of frames.splice(0)) callback(0); });
  assert.equal(panel(), null);
  assert.equal(document.activeElement === edited, true, "Focus returns to the edit control");
});

test("Service events keep their source identity and only verified migrations provide navigation", async t => {
  const { Conversation, DisplayTimeProvider, readRoute } = await components;
  const { document, window, render } = mount(t);
  timelineLayout(window);
  const predecessor = 91;
  const openedChats = [];
  const actorRequests = [];
  let verified = true;
  const joined = { ...message(14, "2025-11-25T04:58:00Z", "Robin", "person:101"),
    anchor: { chat: predecessor, message: 14 }, detail: { kind: "service", event: "joined", title: null } };
  const deleted = { ...message(14, "2025-11-25T05:01:00Z", "Avery", "person:102"), deleted: true,
    detail: { kind: "service", event: "title_changed", title: "Planning group" } };
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === `${chatEndpoint}/topics`) return Response.json({ forum: false, topics: [] });
    if (url === `${chatEndpoint}/pins?current=true`) return Response.json({ total: 0, current: 0, pins: [], next: null });
    if (url === "/api/v1/reader/accounts/7/chats/91/information?message=14") {
      actorRequests.push(url);
      return Response.json({ account: "Workshop archive", oldest: null, topic: null, topic_title: null,
        counts: null, history_counts: null, peer: { name: "Robin", kind: "person", telegram_id: "101",
          username: null, bio: null, participants: null, avatar: null, has_photos: false } });
    }
    if (url === `${chatEndpoint}/information?message=14`) {
      actorRequests.push(url);
      return new Response(null, { status: 404 });
    }
    assert.equal(url, chatEndpoint);
    return Response.json({ ...scope, rows: verified ? [joined, deleted] : [deleted], older: false, newer: false,
      newest: deleted.anchor, migration: { predecessor, predecessor_name: "Old planning group",
        successor: verified ? scope.chat : null, successor_name: verified ? "Planning group" : null,
        state: verified ? "verified" : "unverified" },
      summary: { ...scope, account_name: "Workshop archive", name: "Planning group", peer_kind: "group",
        selected: true, desired_revision: 1, applied_revision: 1 } });
  });
  const route = readRoute("/7/92");
  const draw = key => render(createElement(DisplayTimeProvider, { children: () => createElement(Conversation, {
    key, ...conversationProps(route, { openChat: chat => openedChats.push(chat) }),
  }) }));
  const click = element => act(async () => element.click());
  const actor = (row, name) => [...row.querySelectorAll("button")].find(button => button.textContent === name);
  await draw("verified");
  const serviceRows = [...document.querySelectorAll('[data-service="true"]')];
  assert.deepEqual(serviceRows.map(row => row.dataset.message), ["91:14", "92:14"]);
  assert.match(serviceRows[0].textContent, /Member joined/);
  assert.match(serviceRows[1].textContent, /Service event deleted in Telegram/);
  const banner = document.querySelector(".migration");
  assert.match(banner.textContent, /Old planning group moved to Planning group/);
  await click(banner.querySelector("button"));
  assert.deepEqual(openedChats, [predecessor]);

  await click(actor(serviceRows[0], "Robin"));
  assert.equal(document.querySelector(".peer-information h3").textContent, "Robin");
  await click(actor(serviceRows[1], "Avery"));
  assert.match(document.querySelector('[role="alert"]').textContent, /Could not load archived information/);
  assert.equal(document.querySelector(".peer-information"), null);
  assert.deepEqual([...new Set(actorRequests)], [
    "/api/v1/reader/accounts/7/chats/91/information?message=14", `${chatEndpoint}/information?message=14`,
  ]);

  verified = false;
  await draw("unverified");
  assert.equal(document.querySelector(".migration"), null);
  assert.deepEqual([...document.querySelectorAll('[data-service="true"]')].map(row => row.dataset.message), ["92:14"]);
});

test("The pin strip pages captured history and opens an older forum message in its source topic", async t => {
  const { DisplayTimeProvider, PinStrip } = await components;
  const { document, window, render } = mount(t);
  dialogLayout(window);
  const observed_at = Date.parse("2025-11-25T05:03:00Z") / 1000;
  const pin = (id, message, fields) => ({ id, anchor: { chat: scope.chat, message }, observed_at,
    active: true, available: true, deleted: false, preview: null, media_kind: null, topic: 71, ...fields });
  const photo = pin(302, 83, { media_kind: "photo" });
  const current = pin(301, 77, { preview: "Workshop notes" });
  const older = pin(300, 19, { preview: "First meeting", active: false });
  const missing = pin(299, 10, { active: false, available: false });
  const pages = new Map([
    ["current=true&topic=71", { pins: [photo, current], next: null }],
    ["current=false&topic=71", { pins: [photo, current], next: 301 }],
    ["current=false&before=301&topic=71", { pins: [older, missing], next: null }],
  ]);
  const fetch = t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.ok(url.startsWith(`${chatEndpoint}/pins?`));
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    const page = pages.get(url.split("?")[1]);
    assert.ok(page, `Unexpected pins request ${url}`);
    return Response.json({ total: 4, current: 2, ...page });
  });
  const jumps = [];
  await render(createElement(DisplayTimeProvider, { children: () => createElement(PinStrip, {
    grant, scope, topic: 71, lock: () => assert.fail("Unexpected lock"),
    jump: (anchor, topic) => jumps.push({ anchor, topic }),
  }) }));
  const click = element => act(async () => element.click());
  const button = label => [...document.querySelectorAll("button")].find(element => element.textContent === label);
  const preview = document.querySelector(".pin-preview");
  assert.match(preview.textContent, /Pinned message 1 of 2.*Photo/);
  await click(document.querySelector('[aria-label="Next pinned message"]'));
  assert.match(preview.textContent, /Pinned message 2 of 2.*Workshop notes/);
  await click(document.querySelector('[aria-label="Previous pinned message"]'));
  assert.match(preview.textContent, /Pinned message 1 of 2.*Photo/);

  const allPins = button("All pins");
  await click(allPins);
  assert.equal(document.activeElement, button("Close"));
  assert.equal(document.querySelectorAll(".pinned-list li").length, 2);
  await click(button("Load older pins"));
  assert.equal(button("Load older pins"), undefined);
  const items = document.querySelectorAll(".pinned-list li");
  assert.match(items[2].textContent, /First meeting.*Previously pinned/);
  assert.match(items[3].textContent, /Message not captured.*Content unavailable/);
  assert.equal(items[3].querySelector("button"), null);
  await click(items[2].querySelector("button"));
  assert.deepEqual(jumps, [{ anchor: { chat: scope.chat, message: 19 }, topic: 71 }]);
  assert.equal(document.querySelector("dialog"), null);
  assert.equal(document.activeElement, allPins);
  assert.equal(fetch.mock.callCount(), 3);
});

test("The media lightbox traps focus, navigates authorized previews, and returns to the source message", async t => {
  const { DisplayTimeProvider, lightboxQueue, MediaLightbox } = await components;
  const { document, window, render } = mount(t);
  dialogLayout(window);
  const renderErrors = t.mock.method(console, "error");
  const sent_at = Date.parse("2025-11-25T05:03:00Z") / 1000;
  const item = (id, name, kind, preview, fields = {}) => ({ anchor: { chat: scope.chat, message: id + 10 },
    sender: "Robin", sent_at, deleted_at: null, caption: null,
    media: { id, name, kind, preview, state: "available" }, ...fields });
  const photo = item(21, "plan.jpg", "photo", "image/jpeg");
  const round = item(22, "round.mp4", "round_video", "video/mp4");
  const gif = item(23, "motion.gif", "animation", "image/gif");
  const video = item(24, "walkthrough.mp4", "video", "video/mp4", {
    topic: 71, caption: "Prototype walkthrough", deleted_at: sent_at + 60,
  });
  const targets = [];
  function Gallery() {
    const [selection, select] = useState(null);
    return createElement("div", null, createElement("button", { "data-route-focus": "gallery-preview-21",
      onClick: event => select({ ...lightboxQueue([photo, round, gif, video], 21), trigger: event.currentTarget }),
    }, "Open photo"), selection && createElement(MediaLightbox, { account: scope.account, selection,
      close: () => select(null), show: (anchor, topic) => targets.push({ anchor, topic }),
    }));
  }
  await render(createElement(DisplayTimeProvider, { children: () => createElement(Gallery) }));
  const trigger = document.querySelector("[data-route-focus]");
  const dialog = () => document.querySelector("dialog");
  const title = () => dialog().querySelector("h2").textContent;
  const control = label => [...dialog().querySelectorAll("button")].find(button => button.textContent === label);
  const click = button => act(async () => button.click());
  const press = (key, shiftKey = false) => act(async () => document.activeElement.dispatchEvent(new window.KeyboardEvent(
    "keydown", { key, shiftKey, bubbles: true, cancelable: true })));
  await click(trigger);
  assert.equal(title(), "plan.jpg");
  assert.equal(document.activeElement.textContent, "Close preview");
  await press("Tab", true);
  assert.equal(document.activeElement.textContent, "Show in chat");
  await press("Tab");
  assert.equal(document.activeElement.textContent, "Close preview");
  await press("ArrowRight");
  assert.equal(title(), "motion.gif");
  assert.ok(control("Play GIF"));
  await press("ArrowRight");
  assert.equal(title(), "walkthrough.mp4");
  assert.match(dialog().textContent, /Robin.*Observed deleted.*Prototype walkthrough/);
  assert.equal(dialog().querySelector("video").getAttribute("src"), "/api/v1/accounts/7/media/24?preview=1");
  await press("ArrowLeft");
  assert.equal(title(), "motion.gif");
  await press("Escape");
  // A native dialog emits cancel after Escape. The synthetic DOM does not perform that default action.
  await act(async () => dialog().dispatchEvent(new window.Event("cancel", { cancelable: true })));
  assert.equal(dialog(), null);
  assert.equal(document.activeElement === trigger, true);

  await click(trigger);
  await press("ArrowRight");
  await press("ArrowRight");
  await click(control("Show in chat"));
  assert.deepEqual(targets, [{ anchor: video.anchor, topic: 71 }]);
  assert.equal(dialog(), null);
  assert.equal(document.activeElement === trigger, true);
  assert.deepEqual(renderErrors.mock.calls.map(call => call.arguments), []);
});

test("Chat information toggles from either control and opens scoped archive shortcuts", async t => {
  const { Conversation, DisplayTimeProvider, readRoute } = await components;
  const { document, window, render } = mount(t);
  timelineLayout(window);
  window.HTMLElement.prototype.scrollIntoView = () => {};
  const frames = [];
  window.requestAnimationFrame = callback => frames.push(callback);
  const earliest = message(11, "2025-11-25T04:58:00Z", "Robin", "person:101");
  const latest = message(17, "2025-11-25T05:03:00Z", "Robin", "person:101");
  const reads = [];
  const shortcuts = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === `${chatEndpoint}/topics`) return Response.json({ forum: false, topics: [] });
    if (url === `${chatEndpoint}/pins?current=true`) return Response.json({ total: 0, current: 0, pins: [], next: null });
    if (url === `${chatEndpoint}/information?`) return Response.json({ account: "Workshop archive", oldest: earliest.anchor,
      topic: null, topic_title: null, history_counts: { edited: 2, deleted: 1 },
      counts: { chats: 1, messages: 8, media: 3, originals: 2, original_bytes: 1024, oldest_sent_at: earliest.sent_at },
      peer: { name: "Planning group", kind: "group", telegram_id: "901", username: "studio_plans",
        bio: "Plans and sketches", participants: 12, avatar: null, has_photos: false } });
    assert.equal(url, chatEndpoint);
    const request = JSON.parse(options.body);
    reads.push(request);
    return Response.json({ ...scope, rows: request.page === "around" ? [earliest, latest] : [latest],
      older: false, newer: false, newest: latest.anchor, migration: null,
      summary: { ...scope, account_name: "Workshop archive", name: "Planning group", peer_kind: "group",
        selected: true, desired_revision: 1, applied_revision: 1 } });
  });
  const route = readRoute("/7/92");
  await render(createElement(DisplayTimeProvider, { children: () => createElement(Conversation, conversationProps(route, {
    openGallery: () => shortcuts.push("media"), openHistoryFilter: filter => shortcuts.push(filter),
  })) }));
  const header = document.querySelector(".conversation-name");
  const details = document.querySelector(".conversation-actions button");
  const panel = () => document.querySelector(".reader-context");
  const button = label => [...panel().querySelectorAll("button")].find(element => element.textContent === label);
  const click = element => act(async () => element.click());
  const flushFrames = () => act(async () => { for (const callback of frames.splice(0)) callback(0); });
  await click(header);
  assert.equal(header.getAttribute("aria-expanded"), "true");
  assert.equal(details.getAttribute("aria-expanded"), "true");
  assert.equal(document.activeElement.textContent, "Chat details");
  for (const text of ["Planning group", "Group · 12 members", "Workshop archive", "@studio_plans", "Plans and sketches",
    "901", "8 messages · 3 attachments", "Verified originals"]) assert.ok(panel().textContent.includes(text), text);
  await click(header);
  await flushFrames();
  assert.equal(panel(), null);
  assert.equal(document.activeElement === header, true);

  await click(details);
  await click(button("Edited messages in chat (2)"));
  await click(button("Deleted messages in chat (1)"));
  await click(button("Shared media"));
  assert.deepEqual(shortcuts, ["edited", "deleted", "media"]);
  await click(button("Oldest captured message"));
  await flushFrames();
  assert.equal(panel(), null);
  assert.deepEqual(reads.at(-1), { page: "around", anchor: earliest.anchor, seen_through: latest.anchor });
  assert.equal(document.querySelector('[data-message="92:11"] .message-body').textContent, earliest.text);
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
  assert.match(document.body.textContent, /Video · Verified original · Original downloads disabled/);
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

test("Inline previews reserve their dimensions and respect motion and sound controls", async t => {
  const { MediaList } = await components;
  const { document, window, render } = mount(t);
  Object.defineProperty(document, "hidden", { value: false });
  const preferenceChanges = new Set();
  const motion = { matches: true, addEventListener(_, listener) { preferenceChanges.add(listener); },
    removeEventListener(_, listener) { preferenceChanges.delete(listener); } };
  const intersections = new Map();
  const original = { matchMedia: globalThis.matchMedia, IntersectionObserver: globalThis.IntersectionObserver };
  globalThis.matchMedia = () => motion;
  globalThis.IntersectionObserver = class {
    constructor(callback) { this.callback = callback; }
    observe(frame) { this.frame = frame; intersections.set(frame, this.callback); }
    disconnect() { intersections.delete(this.frame); }
  };
  t.after(() => {
    for (const [key, value] of Object.entries(original)) {
      if (value === undefined) delete globalThis[key];
      else globalThis[key] = value;
    }
  });
  const pause = t.mock.method(window.HTMLMediaElement.prototype, "pause", () => {});
  t.mock.method(window.HTMLMediaElement.prototype, "load", () => {});
  let playable = true;
  const playback = [];
  t.mock.method(window.HTMLMediaElement.prototype, "play", async function () {
    if (!playable) throw new Error("Unsupported format");
    playback.push(this.muted);
  });
  const items = [
    { id: 51, name: "Panorama", kind: "photo", preview: "image/jpeg", state: "available", width: 480, height: 120 },
    { id: 52, name: "Archived clip", kind: "video", preview: "video/mp4", state: "available" },
    { id: 53, name: "Archive animation", kind: "animation", preview: "image/gif", state: "available", width: 200, height: 100 },
    { id: 54, name: "Missing photo", kind: "photo", preview: "image/jpeg", state: "unavailable" },
    { id: 55, name: "Recorded note", kind: "round_video", preview: "video/mp4", state: "available" },
  ];
  await render(createElement(MediaList, { account: 7, inline: true, ready: true, items }));
  const [panorama, clip, animation, missing, round] = [...document.querySelectorAll(".media-item")];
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

  const visibility = (item, visible) => act(async () => intersections.get(item.querySelector(".inline-media"))([
    { isIntersecting: visible, intersectionRatio: visible ? 0.8 : 0 },
  ]));
  assert.equal(ratio(animation), 2);
  assert.equal(animation.querySelector("img"), null);
  await visibility(animation, true);
  assert.equal(animation.querySelector("img"), null);
  await act(async () => animation.querySelector(".inline-media button").click());
  assert.equal(animation.querySelector("img").getAttribute("src"), "/api/v1/accounts/7/media/53?preview=1");
  await visibility(animation, false);
  await visibility(animation, true);
  assert.equal(animation.querySelector("img"), null);

  await visibility(round, true);
  assert.equal(ratio(round), 1);
  assert.equal(round.querySelector(".inline-media").dataset.round, "true");
  assert.equal(round.querySelector(".round-play").textContent, "Play round video");
  assert.deepEqual(playback, []);
  await act(async () => {
    motion.matches = false;
    preferenceChanges.forEach(notify => notify());
  });
  assert.deepEqual(playback, [true]);
  const sound = round.querySelector('[aria-label="Unmute round video"]');
  await act(async () => {
    sound.focus();
    sound.dispatchEvent(new window.MouseEvent("click", { detail: 0, bubbles: true }));
  });
  assert.equal(document.activeElement, sound);
  assert.equal(round.querySelector("video").muted, false);
  assert.equal(sound.getAttribute("aria-label"), "Mute round video");
  await visibility(round, false);
  assert.equal(round.querySelector("video"), null);
  assert.ok(pause.mock.callCount() > 0);
  playable = false;
  await visibility(round, true);
  assert.match(round.textContent, /could not be previewed/);
  const openRoundVideo = t.mock.fn();
  await render(createElement(MediaList, { account: 7, inline: true, gallery: true, ready: false,
    items: [items.at(-1)], openRoundVideo }));
  await act(async () => document.querySelector(".gallery-round-source").click());
  assert.equal(openRoundVideo.mock.callCount(), 1);
  assert.equal(document.querySelector("video"), null);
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

test("Reply and forward controls open archived originals and disclose retained content after a deleted reply jump", async t => {
  const { Conversation, readRoute, viewerMessagePath, rememberDeletedExpansion } = await components;
  const { document, render } = mount(t);
  const sample = id => message(id, "2025-11-25T09:00:00Z", "Robin", "person:101");
  const original = sample(11);
  const deleted = { ...sample(12), text: null, deleted: true, observed_at: original.sent_at + 3600 };
  const forwarded = { ...sample(33), anchor: { chat: 93, message: 33 } };
  const rows = [
    { ...sample(17), reply_to: 11, reply: { anchor: original.anchor, sender: "Robin", excerpt: "Original quote", deleted: false } },
    { ...sample(18), reply_to: 12, reply: { anchor: deleted.anchor, sender: "Robin", excerpt: "Deleted quote", deleted: true } },
    { ...sample(19), reply_to: 99, reply: { anchor: null, sender: null, excerpt: "Stored quote only", deleted: false } },
    { ...sample(20), forward: { anchor: forwarded.anchor, source_name: "Synthetic source chat", topic: 71 } },
    { ...sample(21), forward: { anchor: null, source_name: "Synthetic unretained source" } },
    { ...sample(22), forward: { anchor: null, source_name: null } },
  ];
  const read = [];
  const paths = [];
  const lock = () => {};
  t.mock.method(globalThis, "fetch", async (url, options) => {
    if (url.endsWith("/topics")) return Response.json({ forum: false, topics: [] });
    if (url.includes("/pins?")) return Response.json({ total: 0, current: 0, pins: [], next: null });
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === `${chatEndpoint}/messages/12/retained`) {
      read.push("retained");
      return Response.json({ account: 7, anchor: deleted.anchor, next: null, revisions: [{
        id: 43, text: "Retained deleted message", sent_at: deleted.sent_at, edited_at: null, seen_at: deleted.sent_at,
        sender: "Robin", provenance: "live", resolution: "confirmed", deleted: false, media: [],
      }] });
    }
    const chat = Number(url.split("/").at(-1));
    assert.equal(url, `/api/v1/reader/accounts/7/chats/${chat}`);
    assert.equal(options.method, "POST");
    const request = JSON.parse(options.body);
    read.push(request);
    const target = request.anchor?.message;
    const messages = chat === 93 ? [forwarded] : target === 11 ? [original] : target === 12 ? [deleted] : rows;
    return Response.json({ account: 7, chat, rows: messages, older: false, newer: false,
      newest: messages.at(-1).anchor, topic: request.topic, migration: null,
      summary: { account: 7, chat, account_name: "Workshop archive", name: "Synthetic group",
        peer_kind: "group", selected: true, desired_revision: 1, applied_revision: 1 } });
  });
  function RoutedConversation() {
    const [route, setRoute] = useState(() => readRoute("/7/92", "?folder=archived"));
    const [opened, setOpened] = useState(() => new Set());
    const remember = useCallback((account, anchor, expanded) =>
      setOpened(value => rememberDeletedExpansion(value, account, anchor, expanded)), []);
    const message = route.target?.id;
    return createElement("div", null,
      createElement("button", { onClick: () => setRoute(readRoute("/7/92", "?folder=archived")) }, "Return to fixture timeline"),
      createElement(Conversation, { key: `${route.chat}:${message ?? ""}`, ...conversationProps(route, {
        scope: { account: route.account, chat: route.chat }, message, topic: route.topic, lock,
        deletedExpansions: { opened, remember },
        openMessage(anchor, topic) {
          const path = viewerMessagePath(route.account, anchor, route.folder, topic);
          paths.push(path);
          const url = new URL(path, "https://synthetic.localhost");
          setRoute(readRoute(url.pathname, url.search));
        },
      }) }));
  }
  await render(createElement(RoutedConversation));
  const row = (id, chat = 92) => document.querySelector(`[data-message="${chat}:${id}"]`);
  const click = element => act(async () => element.click());
  const reset = () => click([...document.querySelectorAll("button")].find(item => item.textContent === "Return to fixture timeline"));

  assert.match(row(17).querySelector(".message-quote").textContent, /Robin.*Original quote/);
  assert.match(row(18).querySelector(".message-quote").textContent, /Deleted in Telegram.*Deleted quote/);
  assert.match(row(19).textContent, /Replied-to message unavailable/);
  assert.equal(row(19).querySelector("blockquote").textContent, "Stored quote only");
  assert.equal(row(19).querySelector(".message-quote"), null);
  assert.equal(row(20).querySelector(".forwarded-source").textContent, "Forwarded from Synthetic source chat");
  assert.match(row(21).textContent, /Synthetic unretained source · Original unavailable/);
  assert.match(row(22).textContent, /Forwarded message/);
  assert.equal(row(21).querySelector(".forwarded-source"), null);
  assert.equal(row(22).querySelector(".forwarded-source"), null);
  assert.doesNotMatch(row(22).textContent, /Synthetic source chat|Synthetic unretained source/);

  await click(row(17).querySelector(".message-quote"));
  assert.equal(row(11).querySelector(".message-body").textContent, "Archived note 11");
  assert.deepEqual(read.at(-1), { page: "around", anchor: original.anchor });
  await reset();
  await click(row(18).querySelector(".message-quote"));
  assert.match(row(12).textContent, /Retained deleted message/);
  assert.ok(row(12).querySelector("button[aria-expanded='true']"));
  assert.match(row(12).querySelector(".message-meta").textContent, /9:00 AM/);
  assert.match(row(12).textContent, /Observed deleted .*10:00 AM/);
  assert.deepEqual(read.slice(-2), [{ page: "around", anchor: deleted.anchor }, "retained"]);
  const expansion = label => [...row(12).querySelectorAll("button")].find(item => item.textContent === label);
  await click(expansion("Hide retained content"));
  assert.doesNotMatch(row(12).textContent, /Retained deleted message/);
  await click(expansion("Show retained content"));
  assert.match(row(12).textContent, /Retained deleted message/);
  await reset();
  await click(row(20).querySelector(".forwarded-source"));
  assert.ok(row(33, 93));
  assert.deepEqual(read.at(-1), { page: "around", anchor: forwarded.anchor, topic: 71 });
  assert.deepEqual(paths, ["/7/92/messages/11?folder=archived", "/7/92/messages/12?folder=archived",
    "/7/93/messages/33?folder=archived&topic=71"]);
});

test("Keyboard focus opens a previous-edit preview, and Escape closes it without opening history", async t => {
  const { EditMarker } = await components;
  const { document, window, render } = mount(t);
  const base = message(18, "2025-11-25T09:00:00Z", "Robin", "person:101");
  const row = { ...base, text: "Proof ready", observation: 44, edited_at: base.sent_at + 3600, revisions: 2 };
  const firstSeen = { ...row, anchor: { chat: 92, message: 19 }, observation: 45, revisions: 1 };
  const fetch = t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(options.headers.Authorization, `Bearer ${grant}`);
    if (url === `${chatEndpoint}/messages/18/previous-edit?current=44`)
      return Response.json({ previous: { text: "Proof almost ready", observed_at: base.sent_at } });
    assert.equal(url, `${chatEndpoint}/messages/19/previous-edit?current=45`);
    return Response.json({ previous: null });
  });
  const history = t.mock.fn();
  const lock = () => {};
  await render(createElement("div", null, ...[row, firstSeen].map(item =>
    createElement(EditMarker, { key: item.observation, grant, account: 7, row: item, lock, history }))));
  const [genuine, withoutPrevious] = [...document.querySelectorAll("button")];
  assert.match(genuine.getAttribute("aria-label"), /Edited .*10:00 AM.*2 captured observations/);
  assert.equal(fetch.mock.callCount(), 0);
  await act(async () => genuine.focus());
  const tooltip = () => document.querySelector('[role="tooltip"]');
  assert.equal(genuine.getAttribute("aria-describedby"), tooltip().id);
  assert.match(tooltip().textContent, /Previous version observed .*9:00 AM/);
  assert.equal(tooltip().querySelector("del").textContent.trim(), "almost");
  const escape = new window.KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true });
  await act(async () => genuine.dispatchEvent(escape));
  assert.equal(escape.defaultPrevented, true);
  assert.equal(document.activeElement, genuine);
  assert.equal(tooltip(), null);
  assert.equal(history.mock.callCount(), 0);
  await act(async () => withoutPrevious.focus());
  assert.match(tooltip().textContent, /No earlier version was captured/);
  await act(async () => withoutPrevious.click());
  assert.equal(history.mock.callCount(), 1);
});

test("Archived text renders formatting, gives spoilers a native activation control, and copies visible emoji as text", async t => {
  const { RichText } = await components;
  const { document, window, render } = mount(t);
  const formats = [
    ["bold", "strong", "Bold"], ["italic", "em", "Italic"], ["underline", "u", "Underline"],
    ["strike", "s", "Strike"], ["code", "code", "Inline code"], ["pre", "pre", "Preformatted"],
    ["quote", "blockquote", "Archived quote"], ["mention", ".archive-entity", "@synthetic"],
  ];
  const text = [...formats.map(([, , value]) => value), "https://example.test/notes", "workshop@example.test",
    "Open in Telegram", "Blocked target", "Hidden <proof>", "🧪", "<img src=x>"].join(" ");
  const entity = (kind, word, value = null) => ({ kind, offset: text.indexOf(word), length: word.length, value });
  const entities = [
    ...formats.map(([kind, , word]) => entity(kind, word)),
    entity("url", "https://example.test/notes"), entity("email", "workshop@example.test"),
    entity("text_url", "Open in Telegram", "tg://resolve?domain=synthetic"),
    entity("text_url", "Blocked target", "javascript:test"),
    entity("spoiler", "Hidden <proof>"), entity("custom_emoji", "🧪", "115"),
    { kind: "underline", offset: -1, length: 1, value: null },
    { kind: "bold", offset: text.indexOf("🧪") + 1, length: 1, value: null },
  ];
  await render(createElement(RichText, { text, entities }));
  const body = document.querySelector(".message-body");
  for (const [, selector, word] of formats)
    assert.ok([...body.querySelectorAll(selector)].some(node => node.textContent === word));
  assert.deepEqual([...body.querySelectorAll("a")].map(anchor => anchor.getAttribute("href")),
    ["https://example.test/notes", "mailto:workshop@example.test", "tg://resolve?domain=synthetic"]);
  assert.equal(body.querySelector("img"), null);
  assert.match(body.textContent, /<img src=x>/);
  assert.doesNotMatch(body.textContent, /Hidden <proof>/);

  const spoiler = body.querySelector('button[aria-label="Reveal spoiler"]');
  assert.equal(spoiler.tabIndex, 0);
  assert.equal(spoiler.type, "button");
  await act(async () => {
    spoiler.focus();
    // Browsers dispatch a click with detail 0 when a focused native button is activated by keyboard.
    spoiler.dispatchEvent(new window.MouseEvent("click", { detail: 0, bubbles: true }));
  });
  assert.equal(document.activeElement, spoiler);
  assert.equal(spoiler.getAttribute("aria-expanded"), "true");
  assert.match(body.textContent, /Hidden <proof>/);
  assert.equal(body.querySelector("proof"), null);
  await act(async () => spoiler.click());

  const range = document.createRange();
  range.selectNodeContents(body);
  const selection = window.getSelection();
  selection.removeAllRanges();
  selection.addRange(range);
  assert.ok(selection.containsNode(body.querySelector("[data-custom-emoji]"), true));
  const copy = new window.Event("copy", { bubbles: true, cancelable: true });
  const copied = new Map();
  Object.defineProperty(copy, "clipboardData", { value: { setData: (format, data) => copied.set(format, data) } });
  await act(async () => body.dispatchEvent(copy));
  assert.equal(copy.defaultPrevented, true);
  assert.deepEqual([...copied.keys()], ["text/plain"]);
  assert.match(copied.get("text/plain"), /🧪 <img src=x>/);
  assert.doesNotMatch(copied.get("text/plain"), /Hidden <proof>/);
});

test("Archived location and contact cards only provide explicit map and telephone actions", async t => {
  const { MessageCard } = await components;
  const { document, render } = mount(t);
  const destination = [];
  const clipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");
  Object.defineProperty(navigator, "clipboard", { configurable: true, value: { async writeText(value) { destination.push(value); } } });
  t.after(() => {
    if (clipboard) Object.defineProperty(navigator, "clipboard", clipboard);
    else delete navigator.clipboard;
  });
  const fetch = t.mock.method(globalThis, "fetch", () => assert.fail("Archived cards fetched remote content"));
  const observed = Date.parse("2025-11-25T12:00:00Z") / 1000;
  const location = { kind: "location", live: true, latitude: 48.5, longitude: 30.3, accuracy_meters: 25,
    expires_at: observed + 60, venue: "Synthetic venue", address: "10 Example Walk", map_position: 0 };
  const contact = { kind: "contact", first: "Synthetic", last: "Contact", phone: "+1 (555) 010-0042", vcard: "FN:Synthetic Contact" };
  const props = { account: 7, ready: true, media: [] };
  await render(createElement("section", null,
    createElement(MessageCard, { ...props, detail: location, observed, latestLocation: true, now: () => (observed + 120) * 1000 }),
    createElement(MessageCard, { ...props, detail: { ...location, live: false, latitude: null, longitude: null, map_position: null } }),
    createElement(MessageCard, { ...props, detail: contact })));

  const [map, unavailable, person] = [...document.querySelectorAll(".message-card")];
  assert.match(map.textContent, /Synthetic venue.*10 Example Walk.*Accuracy 25 m/);
  assert.match(map.textContent, /Last observed .*Expired .*Map preview unavailable/);
  assert.match(unavailable.textContent, /Coordinates unavailable/);
  assert.equal(unavailable.querySelector("a, img"), null);
  const href = new URL(map.querySelector("a").getAttribute("href"));
  assert.equal(href.hostname, "www.openstreetmap.org");
  assert.equal(href.searchParams.get("mlat"), "48.5");
  assert.equal(href.searchParams.get("mlon"), "30.3");
  assert.equal(person.querySelector("a").getAttribute("href"), "tel:+15550100042");
  assert.equal(person.querySelector("pre").textContent, contact.vcard);
  assert.equal(document.querySelector("img, iframe"), null);
  await act(async () => map.querySelector("button").click());
  await act(async () => person.querySelector("button").click());
  assert.deepEqual(destination, ["48.5, 30.3", contact.phone]);
  assert.match(map.textContent, /Copied/);
  assert.match(person.textContent, /Copied/);
  assert.equal(fetch.mock.callCount(), 0);
});
