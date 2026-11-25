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
      export { ViewerAccess } from "./viewer-access";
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

  const noop = () => {};
  await render(createElement(DisplayTimeProvider, { children: () => createElement(Conversation, {
    grant, scope, route, active: true, mediaReady: false, wallpaper: { kind: "plain", mime: null, image: null },
    restoringEntry: true, restore: { ...rows[1].anchor, offset: 5 }, deletedExpansions: { opened: new Set(), remember: noop },
    gallery: false, openGallery: noop, closeGallery: noop, openMessage: noop, openRecording: noop,
    openChat: noop, openExport: noop, openChanges: noop, openTopic: noop, openAllMessages: noop,
    openHistoryFilter: noop, reportContext: noop, tagLink: noop, expandTranscripts: false, lock: noop,
  }) }));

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
