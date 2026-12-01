const assert = require("node:assert/strict");
const path = require("node:path");
const { readFileSync } = require("node:fs");
const { gzipSync } = require("node:zlib");
const { test } = require("node:test");
const { build } = require("esbuild");
const { createElement } = require("react");
const { renderToStaticMarkup } = require("react-dom/server");

const logic = build({
  stdin: {
    contents: `
      export * from "./pane-widths";
      export * from "./display-time";
      export * from "./timeline-groups";
      export * from "./timeline-delivery";
      export * from "./reader-requests";
      export { followChanges, HttpError } from "./protocol";
      export * from "./search-results";
      export * from "./chat-roster";
      export * from "./chat-folder-navigation";
      export * from "./deleted-message-expansion";
      export * from "./message-link";
      export * from "./reader-route";
      export * from "./rich-text";
      export * from "./edit-marker";
      export * from "./revision-diff";
      export * from "./inline-media";
      export * from "./media-playback";
      export * from "./message-card";
      export * from "./chat-calendar";
      export * from "./reader-context";
      export * from "./reactions";
      export * from "./transcripts";
      export * from "./chat-export";
      export * from "./archive-changes";
      export { observeStatistics, scheduleStatisticsRefresh, StatisticsSample } from "./archive-statistics";
      export { ArchiveSearch, handleSearchKeys, looksLikeTelegramMessageLink } from "./archive-search";
      export * from "./changed-messages";
      export * from "./media-lightbox";
      export * from "./shared-media";
      export * from "./reader-wallpaper";
      export * from "./reader-notifications";
      export { createPreferenceRead } from "./reader-personal-settings";
      export * from "./archive-audio";
      export { issueArchivedMessageLink, jumpInCalendar, loadCalendar, loadChangeFeed, loadChatGroups, loadHistory, loadMessageInformation, loadPins, loadPreviousEdit, loadProfilePhotos, loadSharedMedia,
        mediaPreview, resolveArchivedMessageLink, resolveTelegramLink, searchArchive } from "./reader-api";
      export * from "./pinned-messages";
      export * from "./forum-topics";
      export * from "./peer-information";
      export * from "./message-information";
      export * from "./sticker-animation";
      export * from "./detail-recovery";
      export { observeViewerVersion, viewerVersionChanged } from "./viewer-version";
      export * from "./custom-emoji";
      export { handleActionMenuBlur, handleActionMenuKey, menuKey, MenuCommand } from "./action-menu";
      export { overlayForRoute } from "./viewer-overlays";
      export { ViewerMenuItems } from "./viewer-menu";
      export { Follow, SharedArchiveDashboard } from "./dashboard";
      export { ViewerAccess } from "./viewer-access";
      export * from "./viewer-keys";
    `,
    resolveDir: path.join(__dirname, "../.."),
  },
  bundle: true, format: "cjs", platform: "node", external: ["react", "react/jsx-runtime"], write: false,
}).then(result => {
  const module = { exports: {} };
  new Function("require", "module", result.outputFiles[0].text)(require, module);
  return module.exports;
});

test("Idle replay heartbeats refresh status without replaying archive changes", async t => {
  const { followChanges } = await logic;
  t.mock.method(globalThis, "fetch", async () => new Response(": connected\n\n: ignored\n\n: connected\n\n"));
  const calls = [];
  await followChanges({
    grant: "synthetic", mark: { archive: "archive", epoch: "epoch", workspace: 1, sequence: 0 },
    signal: new AbortController().signal, connected: () => calls.push("opened"),
    changed: async () => calls.push("change"), heartbeat: () => calls.push("heartbeat"),
  });
  assert.deepEqual(calls, ["opened", "heartbeat", "heartbeat"]);
});

test("A replay stream that stops sending frames aborts without advancing its last committed cursor", async t => {
  const { followChanges } = await logic;
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const caller = new AbortController();
  const encoder = new TextEncoder();
  const opening = Promise.withResolvers();
  const committed = Promise.withResolvers();
  let attempt;
  let source;
  const mark = { archive: "a".repeat(32), epoch: "b".repeat(32), workspace: 1, sequence: 7 };
  let last = mark;
  t.mock.method(globalThis, "fetch", async (_path, { signal }) => {
    attempt = signal;
    return new Response(new ReadableStream({ start(controller) {
      source = controller;
      controller.enqueue(encoder.encode(": connected\n\n"));
      signal.addEventListener("abort", () => controller.error(signal.reason), { once: true });
    } }));
  });
  const replay = followChanges({
    grant: "synthetic", mark, signal: caller.signal, connected: () => opening.resolve(),
    changed: async event => { last = event.cursor; committed.resolve(); },
  });

  try {
    await opening.promise;
    t.mock.timers.tick(20_000);
    source.enqueue(encoder.encode(`event: archive\ndata: ${JSON.stringify({
      version: 1, cursor: { ...mark, sequence: 8 }, account: 2, resource: "archive",
    })}\n\n`));
    await committed.promise;
    t.mock.timers.tick(20_000);
    assert.equal(attempt.aborted, false);
    t.mock.timers.tick(10_001);
    assert.equal(attempt.aborted, true);
    assert.equal(caller.signal.aborted, false);
    assert.equal(last.sequence, 8);
    await assert.rejects(replay, /Live archive updates timed out/);
  } finally {
    caller.abort();
    await replay.catch(() => undefined);
  }
});

test("A replay request that never receives headers stays disconnected and times out", async t => {
  const { followChanges } = await logic;
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const caller = new AbortController();
  const fetch = t.mock.method(globalThis, "fetch", (_path, { signal }) => new Promise((_, reject) => {
    signal.addEventListener("abort", () => reject(signal.reason), { once: true });
  }));
  const mark = { archive: "a".repeat(32), epoch: "b".repeat(32), workspace: 1, sequence: 8 };
  let connected = false;
  const replay = followChanges({
    grant: "synthetic", mark, signal: caller.signal, connected: () => { connected = true; }, changed: async () => {},
  });
  try {
    assert.equal(fetch.mock.calls.length, 1);
    t.mock.timers.tick(30_001);
    assert.equal(fetch.mock.calls[0].arguments[1].signal.aborted, true);
    await assert.rejects(replay, /Live archive updates timed out/);
    assert.equal(connected, false);
  } finally {
    caller.abort();
    await replay.catch(() => undefined);
  }
});

test("Live roster replay refreshes the loaded window from the head with fresh scoped cursors", async () => {
  const { refreshChatRoster, appendChatRoster } = await logic;
  const chat = (id, preview) => ({ chat: id, preview });
  const firstCursor = { chat: 11, time: 50 };
  const secondCursor = { chat: 5, time: 10 };
  const requests = [];
  const roster = await refreshChatRoster(async cursor => {
    requests.push(cursor);
    return cursor === null ? { chats: [chat(26, "New chat"), chat(11, "Edited preview")], next: firstCursor }
      : { chats: [chat(11, "Older duplicate"), chat(5, "Still visible")], next: secondCursor };
  }, 3);
  assert.deepEqual(requests, [null, firstCursor]);
  assert.deepEqual(roster, { chats: [chat(26, "New chat"), chat(11, "Edited preview"), chat(5, "Still visible")], next: secondCursor });
  assert.deepEqual(appendChatRoster(roster, { chats: [chat(5, "Duplicate"), chat(2, "Older chat")], next: null }), {
    chats: [...roster.chats, chat(2, "Older chat")], next: null,
  });
  const smaller = await refreshChatRoster(async cursor => {
    assert.equal(cursor, null);
    return { chats: [chat(5, "Only current chat")], next: null };
  }, roster.chats.length);
  assert.deepEqual(smaller.chats, [chat(5, "Only current chat")]);
});

test("Edited and deleted result replay keeps the loaded depth and deduplicates the same source message", async () => {
  const { refreshChangedMessages } = await logic;
  const row = (chat, message, observation) => ({ anchor: { chat, message }, observation, text: "Retained proof", time: 1700000000 });
  const cursor = { time: 1700000000, observation: 30 };
  const requests = [];
  const updated = await refreshChangedMessages(async after => {
    requests.push(after);
    return after === null ? { count: 3, next: cursor, messages: [row(91, 17, 31), row(91, 16, 30)] }
      : { count: 3, next: null, messages: [row(91, 16, 29), row(92, 16, 28)] };
  }, 3);
  assert.deepEqual(requests, [null, cursor]);
  assert.deepEqual(updated, { count: 3, next: null, messages: [row(91, 17, 31), row(91, 16, 30), row(92, 16, 28)] });
});

test("Deleted-only rows can open retained content in place while keeping a scoped Show in chat link", async () => {
  const { ChangedMessageResults } = await logic;
  const props = { grant: "synthetic", account: 2, folder: "archived", mediaReady: false, sequence: 1, active: true, lock() {}, navigate() {},
    rows: [{ anchor: { chat: 92, message: 17 }, observation: 310, text: "Retained proof", time: 1700000000 }] };
  const deleted = renderToStaticMarkup(createElement(ChangedMessageResults, { ...props, kind: "deleted" }));
  assert.match(deleted, /Observed deleted/);
  assert.match(deleted, /aria-expanded="false">Show retained content/);
  assert.match(deleted, /href="\/2\/92\/messages\/17\?folder=archived"[^>]*>Show in chat/);
  const edited = renderToStaticMarkup(createElement(ChangedMessageResults, { ...props, kind: "edited" }));
  assert.doesNotMatch(edited, /Show retained content/);
  for (const kind of ["deleted", "edited"]) {
    const rows = [{ ...props.rows[0], topic: 71 }];
    const forum = renderToStaticMarkup(createElement(ChangedMessageResults, { ...props, rows, kind }));
    assert.match(forum, /href="\/2\/92\/messages\/17\?folder=archived&amp;topic=71"[^>]*>Show in chat/);
  }
});

test("Refreshing paged changes keeps the latest account marker and uses the head's filters for older pages", async () => {
  const { refreshChangeFeed } = await logic;
  const filters = { kind: "transcript", period: "week" };
  const item = (commit, chat) => ({ cursor: { observed_at: 1700000000, commit, ordinal: 0, kind: "transcript" }, anchor: { chat, message: 17 } });
  const data = (items, next, unseen, through_commit) => ({ account: 2, chat: null, filters, items, next, unseen, through_commit });
  const previous = data([item(9, 92), item(7, 91), item(5, 92)], null, 2, 10);
  const head = data([item(11, 91), item(9, 92)], item(9, 92).cursor, 4, 12);
  const requests = [];
  const refreshed = await refreshChangeFeed(async (before, query) => {
    requests.push({ before, query });
    return before === null ? head : data([item(9, 92), item(8, 92)], null, null, 15);
  }, null, previous, () => true);
  assert.deepEqual(requests, [{ before: null, query: null }, { before: head.next, query: filters }]);
  assert.deepEqual(refreshed, data([item(11, 91), item(9, 92), item(8, 92)], null, 4, 12));

  const different = { ...head, filters: { kind: "edit", period: "month" } };
  const reset = await refreshChangeFeed(async before => {
    assert.equal(before, null);
    return different;
  }, null, previous, () => true);
  assert.equal(reset, different);
});

test("Live change refresh retains the loaded tail when new events fill the newer pages", async () => {
  const { refreshChangeFeed } = await logic;
  const filters = { kind: "all", period: "all" };
  const event = (commit, ordinal = 0, kind = "edit") => ({
    cursor: { observed_at: 1700000000, commit, ordinal, kind }, anchor: { chat: 91, message: 17 },
  });
  const page = (items, next) => ({ account: 2, chat: 91, filters, items, next, unseen: null, through_commit: 0 });
  const head = page([event(12), event(11)], event(11).cursor);
  const middle = page([event(8, 1, "reaction_withdrawal"), event(8, 0, "deletion")], event(8, 0, "deletion").cursor);
  const tail = page([event(8, 0), event(6)], null);
  const previous = page([...middle.items, ...tail.items], null);
  const pages = [head, middle, tail];
  const requests = [];
  const updated = await refreshChangeFeed(async (before, query) => {
    requests.push(before);
    assert.deepEqual(query, filters);
    return pages.shift();
  }, filters, previous, () => true);
  assert.deepEqual(requests, [null, head.next, middle.next]);
  assert.deepEqual(updated.items, [...head.items, ...previous.items]);

  const sparse = page([], event(10).cursor);
  const remaining = [head, sparse, tail];
  const stopped = await refreshChangeFeed(async () => remaining.shift(), filters, previous, () => true);
  assert.deepEqual(stopped.items, head.items);
  assert.deepEqual(stopped.next, sparse.next);
  assert.equal(remaining.length, 1);

  const newest = [head, middle, tail];
  const atTop = await refreshChangeFeed(async () => newest.shift(), filters, previous, () => false);
  assert.deepEqual(atTop.items, [...head.items, ...middle.items]);
  assert.equal(newest.length, 1);
});

test("Change feed scrolling retains the same visible event after an insertion", async () => {
  const { captureChangePosition, restoreChangePosition } = await logic;
  const event = (key, top, bottom) => ({ dataset: { changeEvent: key }, getBoundingClientRect: () => ({ top, bottom }) });
  const panel = { scrollTop: 260, getBoundingClientRect: () => ({ top: 55 }) };
  let events = [event("4:0:edit", -20, 45), event("3:0:deletion", 45, 180)];
  const container = { closest: () => panel, querySelectorAll: () => events };
  const position = captureChangePosition(container);
  assert.deepEqual(position, { key: "3:0:deletion", offset: -10 });
  events = [event("5:0:edit", -20, 45), event("4:0:edit", 45, 145), event("3:0:deletion", 145, 280)];
  restoreChangePosition(container, position);
  assert.equal(panel.scrollTop, 360);
  panel.scrollTop = 0;
  assert.equal(captureChangePosition(container), null);
});

test("The chat-scoped change feed has an All time filter and an explicit way to remove the chat", async () => {
  const { ArchiveChanges } = await logic;
  const view = renderToStaticMarkup(createElement(ArchiveChanges, { grant: "synthetic", account: 2, chat: 92,
    folder: "archived", tick: 1, active: true, lock() {}, navigate() {} }));
  assert.match(view, /href="\/2\?folder=archived&amp;view=changes"[^>]*><span class="visually-hidden">Remove chat filter for /);
  assert.match(view, /Time range <select[^>]+><option value="all" selected="">All time/);
  assert.doesNotMatch(view, /Mark account changes seen/);
});

test("Statistics refresh scheduling respects the chosen interval, hidden tabs, and cleanup", async () => {
  const { scheduleStatisticsRefresh } = await logic;
  const timers = new Map();
  let serial = 0;
  const scheduler = {
    setInterval(callback, delay) { timers.set(++serial, { callback, delay }); return serial; },
    clearInterval(timer) { timers.delete(timer); },
  };
  let visible = true;
  let refreshes = 0;
  const refresh = () => { refreshes++; };
  const noSchedule = scheduleStatisticsRefresh(0, refresh, scheduler, () => visible);
  assert.equal(noSchedule, undefined);
  assert.equal(timers.size, 0);
  const close = scheduleStatisticsRefresh(15, refresh, scheduler, () => visible);
  const active = timers.get(1);
  assert.equal(active.delay, 15 * 60_000);
  active.callback();
  assert.equal(refreshes, 1);
  visible = false;
  active.callback();
  assert.equal(refreshes, 1);
  close();
  assert.equal(timers.size, 0);
});

test("Statistics finish the current read and retain one queued recalculation", async () => {
  const { observeStatistics } = await logic;
  const pending = [];
  const data = [];
  const states = [];
  const statistics = observeStatistics((force, signal) => new Promise(resolve => pending.push({ force, signal, resolve })),
    reply => data.push(reply), error => assert.fail(error), busy => states.push(busy), () => new AbortController().signal);
  statistics.refresh();
  statistics.refresh(true);
  for (let revision = 0; revision < 10; revision++) statistics.refresh();
  assert.equal(pending.length, 1);
  assert.equal(pending[0].force, false);
  assert.equal(pending[0].signal.aborted, false);
  pending[0].resolve("snapshot");
  await new Promise(setImmediate);
  assert.deepEqual(data, ["snapshot"]);
  assert.equal(pending.length, 2);
  assert.equal(pending[1].force, true);
  statistics.close();
  assert.equal(pending[1].signal.aborted, true);
  pending[1].resolve("closed scope");
  await new Promise(setImmediate);
  statistics.refresh(true);
  assert.deepEqual(data, ["snapshot"]);
  assert.equal(pending.length, 2);
  assert.deepEqual(states, [true, false, true]);
});

test("A failed statistics refresh labels retained numbers as the last sample", async () => {
  const { StatisticsSample } = await logic;
  const sample = { sampled_at: "2030-03-04T05:06:07Z", counts: {
    chats: 1, messages: 0, media: 0, originals: 0, original_bytes: 0, oldest_sent_at: null,
  } };
  assert.match(renderToStaticMarkup(createElement(StatisticsSample, { sample: null, loading: true, error: false })),
    /Calculating statistics/);
  const cached = renderToStaticMarkup(createElement(StatisticsSample, { sample, loading: false, error: true }));
  assert.match(cached, /Showing the last sample/);
  assert.match(cached, /<dt>Messages<\/dt><dd>0<\/dd>/);
  assert.match(cached, /Oldest captured send time Unavailable/);
});

test("Change feed continuations pin the requested filters and reject an echo from another account or chat", async t => {
  const { loadChangeFeed } = await logic;
  const filters = { kind: "edit", period: "month" };
  const before = { observed_at: 1700000000, commit: 28, ordinal: 0, kind: "edit" };
  const page = { account: 2, chat: 91, chat_name: "Workshop", items: [], filters, next: null, through_commit: 0, unseen: null };
  const responses = [page, { ...page, account: 3 }, { ...page, chat: 92 },
    { ...page, unseen: 4 }, { ...page, through_commit: 41 },
    { ...page, filters: { ...filters, period: "week" } }, { ...page, next: before }];
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json(responses.shift()));
  const read = () => loadChangeFeed("synthetic", 2, 91, filters, before, new AbortController().signal);
  assert.deepEqual(await read(), page);
  const url = new URL(fetch.mock.calls[0].arguments[0], "http://synthetic.localhost");
  assert.equal(url.pathname, "/api/v1/reader/accounts/2/changes");
  assert.deepEqual(Object.fromEntries(url.searchParams), {
    chat: "91", kind: "edit", period: "month", at: "1700000000", before: "28", ordinal: "0", beforeKind: "edit",
  });
  for (let invalid = 0; invalid < 4; invalid++) {
    await assert.rejects(read, /Unexpected change feed scope/);
  }
  await assert.rejects(read, /Unexpected change feed filters/);
  await assert.rejects(read, /Unexpected change feed position/);
});

test("Shared media replay refreshes availability through the loaded depth and keeps filtered audio selected", async () => {
  const { refreshSharedMedia, ChatMedia } = await logic;
  const item = (id, state) => ({ media: { id, state } });
  const sample = (category, categories, items, next) => ({ category, categories, items, next });
  const requests = [];
  const refreshed = await refreshSharedMedia(async (category, after) => {
    requests.push([category, after]);
    return after === null ? sample("visual", ["visual", "audio"], [item(9, "missing"), item(7, "available")], 7)
      : sample("visual", ["visual", "audio"], [item(7, "missing"), item(4, "available")], null);
  }, "visual", { depth: 3 }, true);
  assert.deepEqual(requests, [["visual", null], ["visual", 7]]);
  assert.deepEqual(refreshed.items, [item(9, "missing"), item(7, "available"), item(4, "available")]);

  const emptyAudio = sample("audio", ["visual"], [], null);
  assert.equal(await refreshSharedMedia(async category => {
    assert.equal(category, "audio");
    return emptyAudio;
  }, "audio", { depth: 100 }, false), emptyAudio);
  const fallback = await refreshSharedMedia(async category => category === "audio" ? emptyAudio
    : sample("visual", ["visual"], [item(9, "available")], null), "audio", { depth: 100 }, true);
  assert.equal(fallback.category, "visual");

  const restored = renderToStaticMarkup(createElement(ChatMedia, { grant: "synthetic", scope: { account: 2, chat: 91 }, ready: false,
    lock() {}, open() {}, openRecording() {}, zoom() {}, restore: { category: "audio", filter: "packing list", depth: 81, scroll: 550 } }));
  assert.match(restored, /data-gallery-category="audio"/);
  assert.match(restored, /File name or transcript <input[^>]*value="packing list"/);
});

test("Shared media keeps the oldest loaded attachment when new captures fill the first page", async () => {
  const { refreshSharedMedia } = await logic;
  const pages = new Map([[null, { ids: [12, 11], next: 11 }], [11, { ids: [10, 9], next: 9 }],
    [9, { ids: [8, 7], next: 7 }], [7, { ids: [6, 5], next: null }]]);
  const requests = [];
  const received = await refreshSharedMedia(async (category, after) => {
    requests.push(after);
    const page = pages.get(after);
    return { category, categories: ["visual"], items: page.ids.map(id => ({ media: { id } })), next: page.next };
  }, "visual", { depth: 4, through: 7 }, true);
  assert.deepEqual(requests, [null, 11, 9]);
  assert.deepEqual(received.items.map(item => item.media.id), [12, 11, 10, 9, 8, 7]);
  assert.equal(received.next, 7);
});

test("Gallery scroll restoration follows the same visible tile when new media changes its position", async () => {
  const { captureGalleryPosition, restoreGalleryViewport } = await logic;
  const tile = (id, top, bottom) => ({ dataset: { galleryMedia: String(id) }, getBoundingClientRect: () => ({ top, bottom }) });
  const panel = { scrollTop: 280, getBoundingClientRect: () => ({ top: 60 }) };
  let tiles = [tile(12, -90, 35), tile(11, 35, 150), tile(10, 150, 260)];
  const gallery = { dataset: { galleryCategory: "visual" }, closest: () => panel, querySelectorAll: () => tiles };
  const position = captureGalleryPosition(gallery);
  assert.deepEqual(position, { category: "visual", filter: "", depth: 3, through: 10, scroll: 280,
    anchor: { media: "11", offset: -25 } });

  tiles = [tile(13, -90, 35), tile(12, 35, 150), tile(11, 150, 260), tile(10, 260, 370)];
  restoreGalleryViewport(gallery, position);
  assert.equal(panel.scrollTop, 395);
  tiles = tiles.filter(item => item.dataset.galleryMedia !== "11");
  restoreGalleryViewport(gallery, position);
  assert.equal(panel.scrollTop, 280);
});

test("Shared media requests keep the selected topic across filters and pages", async t => {
  const { loadSharedMedia } = await logic;
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ categories: ["audio"], category: "audio", items: [], next: null }));
  const signal = new AbortController().signal;
  await loadSharedMedia("synthetic", { account: 2, chat: 91 }, "audio", "packing list", 42, signal, 71);
  const [target, options] = fetch.mock.calls[0].arguments;
  const url = new URL(target, "https://synthetic.localhost");
  assert.equal(url.pathname, "/api/v1/reader/accounts/2/chats/91/media");
  assert.deepEqual(Object.fromEntries(url.searchParams), { after: "42", category: "audio", filter: "packing list", topic: "71" });
  assert.equal(options.headers.Authorization, "Bearer synthetic");
});

test("Change feed groups by display day while preserving capture order and chat identity", async () => {
  const { groupChanges, makeDisplayTime } = await logic;
  const display = makeDisplayTime("America/New_York");
  const midnight = Date.UTC(2024, 2, 10, 5) / 1000;
  const rows = [[midnight, 28, 91], [midnight, 27, 92], [midnight - 1, 26, 91]].map(([observed_at, commit, chat]) => ({
    cursor: { observed_at, commit, ordinal: 0, kind: "edit" },
    anchor: { chat, message: 17 },
  }));
  assert.deepEqual(groupChanges(rows, display.day).map(group => [group.day, group.items.map(row => row.anchor.chat)]),
    [["2024-03-10", [91, 92]], ["2024-03-09", [91]]]);
});

test("Search and change pages retain source topics on message and recording results", async t => {
  const { searchArchive, loadChangeFeed, viewerMessagePath, messageInTopic, recordingPath, ChangeList } = await logic;
  const message = { key: 101, anchor: { chat: 91, message: 19 }, observation: 99,
    chat_name: "Synthetic forum", text: "Synthetic retained proof", sent_at: 1000, deleted: true, topic: 71 };
  const transcript = { key: 102, anchor: { chat: 91, message: 18 }, recording: 85, chat_name: "Synthetic forum",
    excerpt: "Synthetic recording", source: "Synthetic connector", observed_at: 2000, topic: 1 };
  const filters = { kind: "all", period: "week" };
  const change = { cursor: { observed_at: 2000, commit: 42, ordinal: 0, kind: "transcript" },
    anchor: transcript.anchor, chat_name: transcript.chat_name, preview: transcript.excerpt, observation: null,
    recording: transcript.recording, source: transcript.source, provenance: "live", topic: 1 };
  const deleted = { ...change, cursor: { ...change.cursor, ordinal: 1, kind: "deletion" },
    anchor: message.anchor, observation: message.observation, recording: null, source: null, topic: message.topic };
  t.mock.method(globalThis, "fetch", async path => Response.json(path.endsWith("/search")
    ? { account: 2, chats: [], messages: [message], message_count: 1, chat_count: 0, chat_next: null, next: null,
      transcripts: [transcript], transcript_count: 1, transcript_next: null }
    : { account: 2, chat: null, chat_name: null, filters, items: [change, deleted], next: null, through_commit: 42, unseen: 2 }));
  const signal = new AbortController().signal;
  const search = await searchArchive("synthetic", 2, "proof", null, null, null, signal);
  assert.equal(viewerMessagePath(2, search.messages[0].anchor, null, search.messages[0].topic), "/2/91/messages/19?topic=71");
  assert.equal((await searchArchive("synthetic", 2, "proof", 91, null, null, signal)).messages[0].anchor.chat, 91);
  await assert.rejects(searchArchive("synthetic", 2, "proof", 92, null, null, signal), /Unexpected archive search scope/);
  await assert.rejects(searchArchive("synthetic", 3, "proof", null, null, null, signal), /Unexpected archive search scope/);
  const voice = search.transcripts[0];
  const destination = messageInTopic(recordingPath(2, voice.anchor.chat, voice.anchor.message, voice.recording), voice.topic);
  assert.equal(destination, "/2/91/messages/18?recording=85&topic=1");
  const changes = await loadChangeFeed("synthetic", 2, null, filters, null, signal);
  assert.equal(changes.items[0].topic, 1);
  const markup = renderToStaticMarkup(createElement(ChangeList, { items: changes.items, account: 2, folder: "archived", navigate() {} }));
  assert.match(markup, /href="\/2\/91\/messages\/18\?folder=archived&amp;recording=85&amp;topic=1"/);
  assert.match(markup, /href="\/2\/91\/messages\/19\?folder=archived&amp;history=99&amp;topic=71"/);
});

test("Account and chat search debounce independently and only submit the latest input", async () => {
  const { delayedSearch } = await logic;
  let id = 0, now = 0;
  const pending = new Map();
  const timer = {
    setTimeout(run, milliseconds) { pending.set(++id, { run, at: now + milliseconds }); return id; },
    clearTimeout(handle) { pending.delete(handle); },
  };
  function advance(milliseconds) {
    now += milliseconds;
    for (const [handle, task] of pending) {
      if (task.at > now) continue;
      pending.delete(handle);
      task.run();
    }
  }
  const acrossArchive = delayedSearch(timer);
  const inChat = delayedSearch(timer);
  const issued = [];
  acrossArchive.queue(() => issued.push("partial archive term"));
  inChat.queue(() => issued.push("scoped chat term"));
  advance(100);
  acrossArchive.queue(() => issued.push("final archive term"));
  advance(149);
  assert.deepEqual(issued, []);
  advance(1);
  assert.deepEqual(issued, ["scoped chat term"]);
  advance(100);
  assert.deepEqual(issued, ["scoped chat term", "final archive term"]);
  inChat.queue(() => issued.push("dismissed chat term"));
  inChat.cancel();
  advance(250);
  assert.deepEqual(issued, ["scoped chat term", "final archive term"]);
});

test("A live delivery keeps the anchor if the reader leaves the bottom while it is in flight", async () => {
  const { canFollowNewest, deliverTimeline, unseenLabel } = await logic;
  const anchor = message => ({ chat: 91, message });
  const item = (message, text) => ({ anchor: anchor(message), text });
  const prior = { rows: [item(17, "Reading"), item(18, "Earlier")], older: true, newer: false, newest: anchor(18) };
  const received = { rows: [item(18, "Edited"), item(19, "New")], older: false, newer: false, newest: anchor(19), arrivals: 100 };
  const bottom = { scrollHeight: 1000, clientHeight: 400, scrollTop: 600 };
  const moved = { ...bottom, scrollTop: 320 };
  assert.equal(canFollowNewest(bottom, prior.newer, false), true);
  assert.equal(canFollowNewest(bottom, prior.newer, true), false);
  assert.equal(canFollowNewest(moved, prior.newer, false), false);

  const request = { prior, received, page: { page: "latest" }, mode: "refresh", seen: anchor(18) };
  const continuedReading = deliverTimeline({ ...request, following: canFollowNewest(moved, prior.newer, false) });
  assert.equal(continuedReading.keepPosition, true);
  assert.deepEqual(continuedReading.timeline.rows, [item(17, "Reading"), item(18, "Edited")]);
  assert.equal(continuedReading.timeline.older, true);
  assert.equal(continuedReading.timeline.newer, true);
  assert.deepEqual(continuedReading.seen, anchor(18));
  assert.equal(unseenLabel(continuedReading.unseen), "99+");

  const following = deliverTimeline({ ...request, following: true });
  const jump = deliverTimeline({ ...request, following: false, mode: "replace" });
  assert.deepEqual(jump, following);
  assert.equal(jump.keepPosition, false);
  assert.deepEqual(jump.timeline.rows, received.rows);
  assert.deepEqual(jump.seen, anchor(19));
  assert.equal(jump.unseen, 0);
});

test("An older page still admits that new arrivals are waiting beyond the loaded tail", async () => {
  const { deliverTimeline } = await logic;
  const anchor = message => ({ chat: 91, message });
  const prior = { rows: [{ anchor: anchor(17) }, { anchor: anchor(18) }], older: true, newer: false, newest: anchor(18) };
  const received = { rows: [{ anchor: anchor(16) }], older: false, newer: true, newest: anchor(19), arrivals: 1 };
  const delivery = deliverTimeline({ prior, received, page: { page: "before", anchor: anchor(17) }, mode: "before",
    following: false, seen: anchor(18) });
  assert.deepEqual(delivery.timeline.rows.map(row => row.anchor.message), [16, 17, 18]);
  assert.equal(delivery.timeline.newer, true);
  assert.equal(delivery.timeline.older, false);
  assert.equal(delivery.keepPosition, true);
  assert.equal(delivery.unseen, 1);
});

test("Timeline replay fills a captured gap across a migration and updates the archive boundaries", async () => {
  const { deliverTimeline } = await logic;
  const item = (chat, message, text) => ({ anchor: { chat, message }, text });
  const old = item(95, 40, "Predecessor");
  const fill = item(95, 41, "Backfilled between loaded messages");
  const successor = item(91, 17, "Successor");
  const changed = { ...successor, text: "Edited successor" };
  const older = item(95, 38, "Earlier capture");
  const live = item(91, 18, "New live message");
  const migration = { predecessor: 95, successor: 91, state: "verified" };
  const prior = { chat: 91, migration, rows: [old, successor], oldest: old.anchor, newest: successor.anchor, older: false, newer: false };
  const received = { chat: 91, migration, rows: [older, old, fill, changed, live], oldest: older.anchor,
    newest: live.anchor, older: false, newer: false, arrivals: 1 };
  const request = { prior, received, page: { page: "around", anchor: successor.anchor }, mode: "refresh",
    following: false, seen: successor.anchor };
  const delivery = deliverTimeline(request);
  assert.deepEqual(delivery.timeline.rows, [old, fill, changed]);
  assert.equal(delivery.timeline.older, true);
  assert.equal(delivery.timeline.newer, true);
  assert.equal(delivery.keepPosition, true);
  assert.equal(delivery.unseen, 1);
  assert.deepEqual(delivery.seen, successor.anchor);

  const shortRefresh = deliverTimeline({ ...request, received: { ...received, rows: [changed, live], older: true, oldest: old.anchor } });
  assert.equal(shortRefresh.timeline.older, false);
  const earlierPage = deliverTimeline({ ...request, prior: delivery.timeline, received: { ...received, rows: [older] }, mode: "before",
    page: { page: "before", anchor: old.anchor } });
  assert.deepEqual(earlierPage.timeline.rows, [older, old, fill, changed]);
  assert.equal(earlierPage.timeline.older, false);
});

test("Timeline replay refreshes every loaded page with a bounded request around each uncovered anchor", async () => {
  const { deliverTimeline, refreshLoadedTimeline } = await logic;
  const anchor = message => ({ chat: 91, message });
  const row = (message, text = `Captured ${message}`, state = "unavailable") => ({ anchor: anchor(message), text, media: [{ state }] });
  const page = (rows, options = {}) => ({ account: 2, chat: 91, topic: 7, rows, oldest: anchor(12), newest: anchor(50),
    older: true, newer: true, arrivals: 1, ...options });
  const prior = page([17, 18, 25, 29, 31, 43].map(id => row(id)), { oldest: anchor(17), newest: anchor(43), older: false, newer: false });
  const visible = page([row(31, "Edited near reader"), row(43), row(50)]);
  const requested = [];
  const received = await refreshLoadedTimeline(async query => {
    requested.push(query);
    return query.anchor.message === 17
      ? page([row(12), row(17, "Edited in earlier page"), row(18, "Retained original", "available"), row(21), row(25)], { emoji: { smile: {} } })
      : page([row(28), row(29, "Edited in middle page"), row(31, "Edited near reader")], { arrivals: 2 });
  }, visible, prior);
  assert.deepEqual(requested, [{ page: "around", anchor: anchor(17) }, { page: "around", anchor: anchor(29) }]);
  const delivery = deliverTimeline({ prior, received, page: { page: "around", anchor: anchor(31) }, mode: "refresh",
    following: false, seen: anchor(43) });
  assert.deepEqual(delivery.timeline.rows.map(item => item.anchor.message), [17, 18, 21, 25, 28, 29, 31, 43]);
  assert.equal(delivery.timeline.rows[0].text, "Edited in earlier page");
  assert.equal(delivery.timeline.rows[1].media[0].state, "available");
  assert.equal(delivery.timeline.rows[5].text, "Edited in middle page");
  assert.deepEqual(delivery.timeline.emoji, { smile: {} });
  assert.equal(delivery.keepPosition, true);
  assert.equal(delivery.unseen, 2);
  await assert.rejects(refreshLoadedTimeline(async () => page([row(17)], { topic: 9 }), visible, prior), /Unexpected timeline refresh scope/);
  await assert.rejects(refreshLoadedTimeline(async () => page([row(18)]), visible, prior), /Timeline refresh omitted its anchor/);
});

test("Live commits wait for a selected timeline jump and coalesce into one refresh", async () => {
  const { readerRequests } = await logic;
  const requests = readerRequests();
  const jump = requests.begin();
  for (let event = 0; event < 3; event++) {
    requests.queueRefresh();
    assert.equal(requests.takeRefresh(), false);
    assert.equal(requests.tryBegin(), null);
    assert.equal(jump.aborted, false);
  }

  assert.equal(requests.finish(jump), true);
  assert.equal(requests.takeRefresh(), true);
  assert.equal(requests.takeRefresh(), false);
  const refresh = requests.tryBegin();
  assert.ok(refresh);
  requests.queueRefresh();
  assert.equal(requests.takeRefresh(), false);
  assert.equal(requests.finish(refresh), true);
  assert.equal(requests.takeRefresh(), true);
  assert.equal(requests.takeRefresh(), false);
});

test("A newer intentional request supersedes an old one and closing clears queued updates", async () => {
  const { readerRequests } = await logic;
  const requests = readerRequests();
  const old = requests.begin();
  requests.queueRefresh();
  const selected = requests.begin();
  assert.equal(old.aborted, true);
  assert.equal(selected.aborted, false);
  assert.equal(requests.finish(old), false);
  assert.equal(requests.takeRefresh(), false);

  requests.close();
  assert.equal(selected.aborted, true);
  assert.equal(requests.finish(selected), false);
  assert.equal(requests.takeRefresh(), false);
  const reopened = requests.begin();
  assert.equal(reopened.aborted, false);
  assert.equal(requests.finish(reopened), true);
});

test("A burst of account status refreshes keeps the active sample and reads one follow-up", async () => {
  const { coalescedReaderRead } = await logic;
  const pending = [];
  const values = [];
  const errors = [];
  const read = coalescedReaderRead(signal => new Promise((resolve, reject) => pending.push({ signal, resolve, reject })),
    value => values.push(value), error => errors.push(error), () => new AbortController().signal);
  read.refresh();
  for (let event = 0; event < 12; event++) read.refresh();
  assert.equal(pending.length, 1);
  assert.equal(pending[0].signal.aborted, false);
  pending[0].resolve("first");
  await new Promise(setImmediate);
  assert.deepEqual(values, ["first"]);
  assert.equal(pending.length, 2);

  read.refresh();
  const failure = new Error("Synthetic read failure");
  pending[1].reject(failure);
  await new Promise(setImmediate);
  assert.deepEqual(errors, [failure]);
  assert.equal(pending.length, 3);
  read.refresh();
  read.close();
  assert.equal(pending[2].signal.aborted, true);
  pending[2].resolve("old scope");
  await new Promise(setImmediate);
  read.refresh();
  assert.equal(pending.length, 3);
  assert.deepEqual(values, ["first"]);
});

test("A status read that reaches its deadline allows a queued refresh to finish", async () => {
  const { coalescedReaderRead } = await logic;
  const deadlines = [];
  const values = [];
  const failures = [];
  let calls = 0;
  const read = coalescedReaderRead(signal => {
    if (++calls > 1) return Promise.resolve("fresh sample");
    return new Promise((_resolve, reject) => {
      signal.addEventListener("abort", () => reject(signal.reason), { once: true });
    });
  }, value => values.push(value), failure => failures.push(failure), () => {
    const timer = new AbortController();
    deadlines.push(timer);
    return timer.signal;
  });
  read.refresh();
  read.refresh();
  const timeout = new DOMException("Synthetic deadline", "TimeoutError");
  deadlines[0].abort(timeout);
  await new Promise(setImmediate);
  assert.deepEqual(failures, [timeout]);
  assert.deepEqual(values, ["fresh sample"]);
  assert.equal(calls, 2);
  read.close();
});

test("Live folder updates keep one account read in flight and apply the newest counts", async t => {
  const { coalescedReaderRead, loadChatGroups } = await logic;
  const calls = [];
  t.mock.method(globalThis, "fetch", (url, { signal }) => {
    const response = Promise.withResolvers();
    calls.push({ url, signal, response });
    return response.promise;
  });
  const counts = [];
  const read = coalescedReaderRead(signal => loadChatGroups("synthetic", 3, signal),
    result => counts.push(result.archived_count), assert.fail);
  read.refresh();
  read.refresh();
  read.refresh();
  assert.equal(calls.length, 1);
  assert.equal(calls[0].signal.aborted, false);
  assert.match(calls[0].url, /\/accounts\/3\/chat-groups$/);
  calls[0].response.resolve(Response.json({ folders: [], archived_count: 1 }));
  await new Promise(setImmediate);
  assert.equal(calls.length, 2);
  calls[1].response.resolve(Response.json({ folders: [], archived_count: 2 }));
  await new Promise(setImmediate);
  assert.deepEqual(counts, [1, 2]);
  read.close();
});

test("Refreshing a paged search rebuilds the loaded sections from the first results and their new cursors", async () => {
  const { refreshSearchResults } = await logic;
  const message = (key, text) => ({ key, text });
  const transcript = (key, excerpt) => ({ key, excerpt });
  const page = (options = {}) => ({ account: 2, chats: [], chat_count: 0, chat_next: null, messages: [], message_count: 0, next: null,
    transcripts: [], transcript_count: 0, transcript_next: null, ...options });
  const previous = page({ messages: [message(9, "Old match"), message(8, "Older"), message(6, "Still matches")],
    chats: [{ id: 2, name: "Original name" }], transcripts: [transcript(61, "Previous"), transcript(60, "Stale")] });
  const first = page({ messages: [message(10, "New match"), message(8, "Updated")], message_count: 3, next: 8,
    chats: [{ id: 2, name: "Renamed" }], chat_count: 1, transcripts: [transcript(62, "New text")], transcript_count: 2, transcript_next: 62 });
  const requests = [];
  const result = await refreshSearchResults(async request => {
    requests.push(request);
    if (request.kind === "first") return first;
    if (request.kind === "messages") return page({ ...first, messages: [message(6, "Still matches")], next: null });
    return page({ ...first, transcripts: [transcript(61, "Previous")], transcript_next: null });
  }, previous);

  assert.deepEqual(requests, [{ kind: "first" }, { kind: "messages", after: 8 }, { kind: "transcripts", after: 62 }]);
  assert.deepEqual(result.messages, [message(10, "New match"), message(8, "Updated"), message(6, "Still matches")]);
  assert.deepEqual(result.chats, [{ id: 2, name: "Renamed" }]);
  assert.deepEqual(result.transcripts, [transcript(62, "New text"), transcript(61, "Previous")]);
  assert.equal(result.next, null);
  assert.equal(result.transcript_next, null);
});

test("Search distinguishes index outages, timeouts and unsupported or unavailable pasted links", async () => {
  const { HttpError, searchReadFailure } = await logic;
  assert.deepEqual(searchReadFailure(new HttpError(503), false), {
    message: "Archive search is currently unavailable.", retry: true,
  });
  assert.deepEqual(searchReadFailure(new DOMException("Synthetic deadline", "TimeoutError"), false), {
    message: "Search failed.", retry: true,
  });
  assert.deepEqual(searchReadFailure(new HttpError(400), true), {
    message: "Enter a supported Telegram message link.", retry: false,
  });
  assert.deepEqual(searchReadFailure(new HttpError(404), true), {
    message: "This message is unavailable in the current archive.", retry: false,
  });
  assert.deepEqual(searchReadFailure(new HttpError(503), true), {
    message: "Could not look up this Telegram link.", retry: true,
  });
});

test("Sign-in, the Viewer and the installed shell use the same Afterhours palette", () => {
  const css = readFileSync(path.join(__dirname, "../../app.css"), "utf8");
  const root = css.match(/:root\s*\{([^}]*)\}/)[1];
  assert.match(root, /color-scheme: dark/);
  for (const [role, color] of Object.entries({ canvas: "#17191b", paper: "#1c1f21", ink: "#f1f0eb",
    accent: "#f2be7d", good: "#9bd4c1", danger: "#f3a8a4", outgoing: "#30343b" })) {
    assert.match(root, new RegExp("--" + role + ": " + color, "i"));
  }
  assert.equal(css.match(/--canvas\s*:/g).length, 1);
  const manifest = JSON.parse(readFileSync(path.join(__dirname, "../../manifest.webmanifest"), "utf8"));
  assert.equal(manifest.theme_color, "#1c1f21");
  assert.equal(manifest.background_color, "#17191b");
  assert.match(readFileSync(path.join(__dirname, "../../index.html"), "utf8"), /name="theme-color" content="#1c1f21"/);
  assert.doesNotMatch(css, /data-theme|prefers-color-scheme/);
  assert.match(css, /:focus-visible\s*\{\s*outline: 2px solid var\(--accent\)/);
  assert.match(css, /@media \(prefers-reduced-motion: reduce\)\s*\{\s*\.archive [^}]*scroll-behavior: auto/);
});

test("A local wallpaper uses raster bytes, theme contrast, preview actions and a plain reset", async () => {
  const { plainWallpaper, wallpaperBlob, wallpaperSize, WallpaperSettings } = await logic;
  const image = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a4QAAAABJRU5ErkJggg==";
  const custom = { kind: "custom", mime: "image/png", image };
  const blob = wallpaperBlob(custom);
  assert.equal(blob.type, "image/png");
  assert.deepEqual(Buffer.from(await blob.arrayBuffer()), Buffer.from(image, "base64"));
  assert.equal(wallpaperBlob(plainWallpaper), null);
  assert.deepEqual(wallpaperSize(2800, 1400), { width: 1400, height: 700 });
  assert.deepEqual(wallpaperSize(8, 16), { width: 8, height: 16 });
  const markup = renderToStaticMarkup(createElement(WallpaperSettings, { saved: custom, saving: false, save() {} }));
  assert.match(markup, /data-wallpaper="custom"/);
  assert.match(markup, /accept="image\/jpeg,image\/png,image\/webp"/);
  assert.match(markup, /Reset wallpaper/);
  const css = readFileSync(path.join(__dirname, "../../app.css"), "utf8");
  assert.match(css, /\.wallpaper-surface\s*\{[^}]*background-color: var\(--chat-canvas\)/);
  assert.match(css, /\.wallpaper-sample > p\s*\{[^}]*background: var\(--bubble\)/);
  assert.match(css, /\.wallpaper-sample > p:last-child\s*\{[^}]*background: var\(--outgoing\)/);
  assert.match(css, /\.messages > li\[data-outgoing="true"\]\s*\{[^}]*background: var\(--outgoing\)/);
});

test("Personal settings can load and retry independently and a stale read cannot undo a saved wallpaper", async () => {
  const { createPreferenceRead, plainWallpaper } = await logic;
  const unavailable = [];
  const applied = [];
  const wallpaperReads = [];
  const deadline = () => new AbortController().signal;
  const wallpaper = createPreferenceRead(signal => {
    const reply = Promise.withResolvers();
    wallpaperReads.push({ signal, reply });
    return reply.promise;
  }, value => applied.push(["wallpaper", value]), () => unavailable.push("wallpaper"), deadline);
  const notifications = createPreferenceRead(async () => ({ enabled: true }),
    value => applied.push(["notifications", value]), () => unavailable.push("notifications"), deadline);

  const first = wallpaper.read();
  await notifications.read();
  wallpaperReads[0].reply.reject(new Error("Wallpaper unavailable"));
  await first;
  assert.deepEqual(unavailable, ["wallpaper"]);
  assert.deepEqual(applied, [["notifications", { enabled: true }]]);

  const retry = wallpaper.read();
  wallpaper.replace(plainWallpaper);
  assert.equal(wallpaperReads[1].signal.aborted, true);
  wallpaperReads[1].reply.resolve({ kind: "dots", mime: null, image: null });
  await retry;
  assert.deepEqual(applied, [["notifications", { enabled: true }], ["wallpaper", plainWallpaper]]);
  wallpaper.close();
  notifications.close();
});

test("Notifications require consent, keep committed events scoped and redact the delivered alert", async () => {
  const { readerNotifications, requestReaderNotifications } = await logic;
  let permission = "default";
  let requested = 0;
  let hidden = true;
  let clock = 0;
  let fail = false;
  let unavailable = 0;
  let closed = 0;
  const delivered = [];
  const service = {
    permission: () => permission,
    request: async () => { requested++; return permission = "granted"; },
    hidden: () => hidden,
    show: (title, options) => {
      if (fail) throw new Error("OS delivery unavailable");
      delivered.push({ title, ...options });
      return { close: () => { closed++; } };
    },
  };
  const subscriber = readerNotifications(service, () => { unavailable++; }, () => clock);
  const event = { account: 2, resource: "archive", message: "private words", chat_name: "private room" };
  subscriber.configure(2, true);
  subscriber.committed(event);
  assert.deepEqual(delivered, []);
  assert.equal(requested, 0);
  assert.equal(await requestReaderNotifications(service), "granted");
  assert.equal(requested, 1);
  subscriber.configure(2, false);
  subscriber.committed(event);
  subscriber.configure(2, true);
  hidden = false;
  subscriber.committed(event);
  hidden = true;
  subscriber.committed({ ...event, resource: "work" });
  subscriber.committed(event);
  subscriber.committed(event);
  assert.deepEqual(delivered, [{ title: "TeleVault", body: "An archive you’re viewing has changed.", tag: "televault-archive-change" }]);
  subscriber.configure(3, true);
  subscriber.committed(event);
  assert.equal(closed, 1);
  assert.equal(delivered.length, 1);
  fail = true;
  subscriber.committed({ ...event, account: 3 });
  assert.equal(unavailable, 1);
  assert.doesNotThrow(() => subscriber.committed({ ...event, account: 3 }));
  permission = "denied";
  assert.equal(await requestReaderNotifications(service), "denied");
  permission = "unavailable";
  assert.equal(await requestReaderNotifications(service), "unavailable");
  clock += 25_000;
  subscriber.committed({ ...event, account: 3 });
  assert.equal(unavailable, 1);
  assert.equal(requested, 1);
});

test("Notification permission and close failures stay inside the browser boundary", async () => {
  const { readerNotifications, requestReaderNotifications } = await logic;
  let brokenPermission = false;
  let brokenClose = false;
  let hidden = true;
  let unavailable = 0;
  let shown = 0;
  let closed = 0;
  const service = {
    permission() { if (brokenPermission) throw new Error("Permission unavailable"); return "granted"; },
    request() { assert.fail("Permission should not be requested during replay"); },
    hidden: () => hidden,
    show() { shown++; return { close() { if (brokenClose) throw new Error("Close unavailable"); closed++; } }; },
  };
  const subscriber = readerNotifications(service, () => { unavailable++; }, () => 0);
  const event = { resource: "archive", account: 2 };
  subscriber.configure(2, true);
  brokenPermission = true;
  assert.doesNotThrow(() => subscriber.committed(event));
  assert.equal(unavailable, 1);
  assert.equal(await requestReaderNotifications(service), "unavailable");
  brokenPermission = false;
  subscriber.committed(event);
  assert.equal(shown, 1);
  hidden = false;
  subscriber.visibilityChanged();
  subscriber.visibilityChanged();
  assert.equal(closed, 1);

  subscriber.configure(3, true);
  hidden = true;
  subscriber.committed({ ...event, account: 3 });
  assert.equal(shown, 2);
  brokenClose = true;
  assert.doesNotThrow(() => subscriber.configure(null, false));
  assert.equal(unavailable, 2);
  subscriber.committed({ ...event, account: 3 });
  assert.equal(shown, 2);
});

test("Lightbox admits scoped originals, supports arrow navigation, and restores focus", async () => {
  const { activateModal, lightboxKey, lightboxQueue, MediaLightbox, viewerMessagePath } = await logic;
  const item = (id, kind, state, preview) => ({
    anchor: { chat: 91, message: id + 10 }, media: { id, kind, state, preview, name: `Proof ${id}` },
    sender: "Archive <sender>", caption: "Caption <retained>", sent_at: 1000, deleted_at: 2000, topic: id === 4 ? 71 : 1,
  });
  const rows = [item(1, "photo", "available", "image/jpeg"), item(2, "round_video", "available", "video/mp4"),
    item(3, "animation", "unavailable", "image/gif"), item(4, "video", "available", "video/mp4")];
  assert.equal(lightboxQueue(rows, 2), null);
  assert.equal(lightboxQueue(rows, 3), null);
  const queue = lightboxQueue(rows, 4);
  assert.deepEqual(queue.items.map(row => row.media.id), [1, 4]);
  assert.equal(queue.index, 1);
  assert.equal(lightboxKey("ArrowLeft", 1, 2), 0);
  assert.equal(lightboxKey("ArrowRight", 1, 2), 1);
  assert.equal(lightboxKey("Tab", 1, 2), null);

  const calls = [];
  const dialog = { open: false, showModal() { this.open = true; calls.push("modal"); }, close() { this.open = false; calls.push("closed"); } };
  const trigger = { isConnected: true, dataset: { routeFocus: "gallery-preview-4" }, focus: options => calls.push(options) };
  activateModal(dialog, { focus: () => calls.push("focused close") }, trigger)();
  assert.deepEqual(calls, ["modal", "focused close", "closed", { preventScroll: true }]);
  trigger.isConnected = false;
  activateModal(dialog, { focus: () => calls.push("focused close") }, trigger)();
  assert.equal(calls.at(-1), "closed");

  const selected = queue.items[queue.index];
  assert.equal(viewerMessagePath(2, selected.anchor, null, selected.topic), "/2/91/messages/14?topic=71");
  const markup = renderToStaticMarkup(createElement(MediaLightbox, { account: 2, selection: { ...queue, trigger }, close() {}, show() {} }));
  assert.match(markup, /<dialog .*aria-labelledby="media-lightbox-title"/);
  assert.match(markup, /data-route-focus-source="gallery-preview-4"/);
  assert.match(markup, /Archive &lt;sender&gt;/);
  assert.match(markup, /Observed deleted/);
  assert.match(markup, /Caption &lt;retained&gt;/);
  assert.match(markup, />Show in chat</);
  assert.match(markup, /\/api\/v1\/accounts\/2\/media\/4/);
});

test("The lightbox requires explicit GIF playback when reduced motion is selected", async t => {
  const { MediaLightbox } = await logic;
  const preference = { matches: true };
  const matchMedia = t.mock.fn(query => {
    assert.equal(query, "(prefers-reduced-motion: reduce)");
    return preference;
  });
  const original = Object.getOwnPropertyDescriptor(globalThis, "matchMedia");
  Object.defineProperty(globalThis, "matchMedia", { value: matchMedia, configurable: true });
  t.after(() => original ? Object.defineProperty(globalThis, "matchMedia", original) : delete globalThis.matchMedia);
  const selection = { index: 0, trigger: { dataset: {} }, items: [{
    anchor: { chat: 91, message: 17 }, sender: null, sent_at: 110, deleted_at: null, caption: null,
    media: { id: 88, kind: "animation", state: "available", preview: "image/gif" },
  }] };
  const draw = () => renderToStaticMarkup(createElement(MediaLightbox, { account: 2, selection, close() {}, show() {} }));
  assert.match(draw(), />Play GIF</);
  assert.doesNotMatch(draw(), /\/accounts\/2\/media\/88/);
  preference.matches = false;
  assert.match(draw(), /src="\/api\/v1\/accounts\/2\/media\/88\?preview=1"/);
  assert.equal(matchMedia.mock.callCount(), 3);
});

test("A modal wraps Tab at its visible endpoints and reserves Escape for its own dismissal", async () => {
  const { cancelModal, handleModalKeys, viewerKey } = await logic;
  const document = { activeElement: null, defaultView: { getComputedStyle: element => ({ visibility: element.visibility }) } };
  const calls = [];
  const element = (id, { rendered = true, visibility = "visible", tabIndex = 0 } = {}) => ({
    id, visibility, tabIndex, getClientRects: () => rendered ? [{}] : [],
    focus() { document.activeElement = this; calls.push(id); },
  });
  const stops = [element("closed details", { rendered: false }), element("close"), element("entry"),
    element("confirm"), element("offscreen", { visibility: "hidden" }), element("programmatic", { tabIndex: -1 })];
  const dialog = { ownerDocument: document, querySelectorAll: () => stops, contains: focused => stops.includes(focused) };
  const press = (key, target, options = {}) => {
    document.activeElement = target;
    return { key, currentTarget: dialog, target,
      altKey: false, ctrlKey: false, metaKey: false, shiftKey: false, defaultPrevented: false, nativeEvent: { isComposing: false },
      preventDefault() { this.defaultPrevented = true; }, stopPropagation() { this.stopped = true; }, ...options };
  };
  const into = press("Tab", stops[3]);
  handleModalKeys(into);
  assert.deepEqual(calls, ["close"]);
  assert.equal(into.defaultPrevented, true);
  const back = press("Tab", stops[1], { shiftKey: true });
  handleModalKeys(back);
  assert.deepEqual(calls, ["close", "confirm"]);
  const between = press("Tab", stops[2]);
  handleModalKeys(between);
  assert.equal(between.defaultPrevented, false);
  const escape = press("Escape", stops[2]);
  handleModalKeys(escape);
  assert.equal(escape.stopped, true);
  assert.equal(escape.defaultPrevented, false);
  const cancel = press("native cancel", stops[2]);
  cancelModal(cancel, () => calls.push("dismiss inner modal"));
  if (!cancel.stopped) calls.push("dismiss parent");
  assert.equal(cancel.defaultPrevented, true);
  assert.deepEqual(calls, ["close", "confirm", "dismiss inner modal"]);
  const alreadyHandled = press("Escape", stops[2], { defaultPrevented: true });
  handleModalKeys(alreadyHandled);
  assert.equal(alreadyHandled.stopped, undefined);
  for (const modifier of ["altKey", "ctrlKey", "metaKey", "shiftKey"]) {
    assert.equal(viewerKey(press("ArrowLeft", stops[2], { [modifier]: true })), false);
  }
  assert.equal(viewerKey(press("ArrowUp", stops[2], { nativeEvent: { isComposing: true } })), false);
  assert.equal(viewerKey(press("PageDown", stops[2], { shiftKey: true }), true), true);
});

test("Timeline keyboard selection starts at the visible message and leaves controls and editing alone", async () => {
  const { timelineKey } = await logic;
  const currentTarget = {};
  const rows = [{}, {}, {}];
  const press = (key, target, modifiers = {}) => ({ key, target, currentTarget, defaultPrevented: false,
    altKey: false, ctrlKey: false, metaKey: false, shiftKey: false, nativeEvent: { isComposing: false }, ...modifiers });
  assert.deepEqual(timelineKey(press("ArrowDown", currentTarget), rows, 1), { kind: "focus", index: 1 });
  assert.deepEqual(timelineKey(press("ArrowUp", rows[1]), rows, -1), { kind: "focus", index: 0 });
  assert.deepEqual(timelineKey(press("ArrowDown", rows[2]), rows, -1), { kind: "focus", index: 2 });
  assert.deepEqual(timelineKey(press("Enter", rows[1]), rows, -1), { kind: "details", index: 1 });
  assert.equal(timelineKey(press("Enter", { tagName: "BUTTON" }), rows, -1), null);
  assert.equal(timelineKey(press("ArrowUp", { tagName: "INPUT" }), rows, -1), null);
  assert.equal(timelineKey(press("ArrowDown", rows[1], { shiftKey: true }), rows, -1), null);
});

test("Search keyboard traversal reaches hits from a tag heading and dismisses only the active search", async () => {
  const { ArchiveSearch, handleSearchKeys } = await logic;
  const view = { account: 2, chat: 91, topic: 71, initialScope: true, active: true, grant: "synthetic", tick: 0 };
  assert.match(renderToStaticMarkup(createElement(ArchiveSearch, view)), /<input[^>]*data-route-focus="search-entry"/);
  assert.match(renderToStaticMarkup(createElement(ArchiveSearch, { ...view, tag: { token: "#fixture", scope: "chat" } })),
    /<h1[^>]*data-route-focus="search-entry">#fixture<\/h1>/);
  const calls = [];
  const heading = { focus: () => calls.push("heading") };
  const hit = name => ({ focus: () => calls.push(name) });
  const matches = [hit("first"), hit("last")];
  const container = { querySelectorAll: () => matches };
  const press = (key, target, options = {}) => ({ key, target, currentTarget: container, defaultPrevented: false,
    nativeEvent: { isComposing: false }, preventDefault() { this.defaultPrevented = true; },
    stopPropagation() { this.stopped = true; }, ...options });
  const dismiss = () => calls.push("dismiss search");
  const run = event => { handleSearchKeys(event, heading, dismiss); return event; };
  assert.equal(run(press("ArrowDown", heading)).defaultPrevented, true);
  run(press("ArrowDown", matches[0]));
  run(press("ArrowDown", matches[1]));
  assert.deepEqual(calls, ["first", "last", "heading"]);
  assert.equal(run(press("ArrowUp", {})).defaultPrevented, false);
  assert.equal(run(press("Enter", matches[0])).defaultPrevented, false);
  assert.equal(run(press("Escape", heading, { nativeEvent: { isComposing: true } })).defaultPrevented, false);
  const escape = run(press("Escape", matches[0]));
  if (!escape.stopped) calls.push("dismiss outer surface");
  assert.equal(escape.defaultPrevented, true);
  assert.deepEqual(calls, ["first", "last", "heading", "dismiss search"]);
});

test("One audio queue keeps its original tracks, separates speeds, and releases media on scope change", async () => {
  const { admittedAudioQueue, advanceAudio, audioQueue, chooseAudioRate, seekAudio, stopAudio, MediaList, mediaPreview } = await logic;
  assert.equal(mediaPreview.parse("audio/mpeg"), "audio/mpeg");
  assert.equal(mediaPreview.parse("audio/mp4"), "audio/mp4");
  const clips = [
    { id: 10, kind: "voice", state: "available", preview: "audio/ogg" },
    { id: 11, kind: "voice", state: "pending", preview: null },
    { id: 12, kind: "audio", state: "available", preview: "audio/mpeg" },
    { id: 13, kind: "round_video", state: "available", preview: "video/mp4" },
  ];
  const grant = "synthetic signed-in tab";
  const start = audioQueue(2, grant, clips, 10);
  assert.deepEqual(start.tracks.map(track => track.id), [10, 12]);
  assert.equal(audioQueue(2, grant, clips, 11), null);
  const chatAfterNavigation = { account: 2, chat: 97 };
  assert.equal(admittedAudioQueue(start, chatAfterNavigation.account, grant, true), start);
  const next = advanceAudio(start, 1);
  assert.equal(next.tracks[next.index].id, 12);
  assert.equal(advanceAudio(next, 1), next);
  assert.equal(advanceAudio(next, -1).tracks[0].id, 10);
  assert.equal(admittedAudioQueue(next, 3, grant, true), null);
  assert.equal(admittedAudioQueue(next, 2, grant, false), null);
  assert.equal(admittedAudioQueue(next, 2, "replaced tab", true), null);

  const speeds = chooseAudioRate({ voice: 1, audio: 1 }, "voice", 1.5);
  assert.deepEqual(chooseAudioRate(speeds, "audio", 0.5), { voice: 1.5, audio: 0.5 });
  assert.equal(chooseAudioRate(speeds, "voice", 10), speeds);
  const operations = [];
  const clock = { currentTime: 0, duration: 30, pause: () => operations.push("pause"),
    removeAttribute: name => operations.push(name), load: () => operations.push("load") };
  seekAudio(clock, 12.5);
  assert.equal(clock.currentTime, 12.5);
  seekAudio(clock, 100);
  assert.equal(clock.currentTime, 30);
  seekAudio(clock, -3);
  assert.equal(clock.currentTime, 0);
  stopAudio(clock);
  assert.deepEqual(operations, ["pause", "src", "load"]);

  const noAccess = renderToStaticMarkup(createElement(MediaList, { items: [clips[0]], account: 2, ready: false }));
  assert.match(noAccess, /<button[^>]*disabled=""/);
  assert.doesNotMatch(noAccess, /<audio|Save original/);
});

test("Queued audio checks the scoped recording before reusing the media clock", async t => {
  const { loadAudioSource } = await logic;
  const audio = { src: "", playbackRate: 1 };
  const grant = "synthetic signed-in tab";
  const voice = { id: 10, kind: "voice" };
  const music = { id: 12, kind: "audio" };
  const url = id => `/api/v1/accounts/2/media/${id}?preview=1`;
  const controller = new AbortController();
  let rate = 1.5;
  let locks = 0;
  const load = (track, signal = controller.signal) =>
    loadAudioSource(audio, { account: 2, track, grant, signal, rate: () => rate, lock: () => { locks++; } });
  const preview = contentType => new Response(null, { headers: { "Content-Type": contentType } });
  const responses = [preview("audio/ogg"),
    new Response(null, { status: 401, headers: { "X-TeleVault-Media-Client": "unavailable" } }),
    new Response(null, { status: 401 }), preview("application/octet-stream"), preview("video/mp4")];
  const fetch = t.mock.method(globalThis, "fetch", async () => responses.shift());

  assert.equal(await load(voice), true);
  const [path, options] = fetch.mock.calls[0].arguments;
  assert.equal(path, url(10));
  assert.equal(options.method, "HEAD");
  assert.equal(options.headers.Authorization, `Bearer ${grant}`);
  assert.equal(options.signal, controller.signal);
  assert.deepEqual(audio, { src: url(10), playbackRate: 1.5 });

  audio.src = "";
  rate = 0.5;
  assert.equal(await load(music), false);
  assert.equal(locks, 0);
  assert.equal(await load(music), false);
  assert.equal(locks, 1);
  assert.equal(await load(music), false);
  assert.equal(locks, 1);
  assert.deepEqual(audio, { src: "", playbackRate: 1.5 });
  assert.equal(await load(music), true);
  assert.deepEqual(audio, { src: url(12), playbackRate: 0.5 });

  let finish;
  fetch.mock.mockImplementation(() => new Promise(resolve => { finish = resolve; }));
  const pending = load(voice);
  controller.abort();
  finish(preview("audio/ogg"));
  assert.equal(await pending, false);
  assert.equal(locks, 1);
  assert.deepEqual(audio, { src: url(12), playbackRate: 0.5 });
});

test("Pin navigation cycles or pages and the full view labels unavailable and older items", async () => {
  const { movePin, PinnedList, viewerPath } = await logic;
  assert.deepEqual(movePin(0, -1, 3, false), { index: 2, load: false });
  assert.deepEqual(movePin(2, 1, 3, false), { index: 0, load: false });
  assert.deepEqual(movePin(2, 1, 3, true), { index: 3, load: true });
  const pin = { id: 801, anchor: { chat: 91, message: 17 }, active: true, available: true,
    deleted: false, preview: null, media_kind: "photo", observed_at: 1_900_000_000 };
  const old = { ...pin, id: 800, anchor: { chat: 91, message: 3 }, active: false, preview: "Older retained message" };
  const missing = { ...pin, id: 799, active: false, available: false, media_kind: null };
  const view = renderToStaticMarkup(createElement(PinnedList, { page: { total: 3, current: 1, pins: [pin, old, missing], next: 799 }, jump() {} }));
  assert.match(view, /Photo/);
  assert.match(view, /Older retained message/);
  assert.match(view, /Previously pinned/);
  assert.match(view, /Content unavailable/);
  assert.equal(view.match(/>Show in chat</g).length, 2);
  assert.equal(viewerPath(2, old.anchor.chat, { kind: "messages", id: old.anchor.message }), "/2/91/messages/3");
});

test("Pin requests keep the forum topic on current and older pages", async t => {
  const { loadPins, viewerMessagePath } = await logic;
  const pin = { id: 801, anchor: { chat: 91, message: 19 }, active: false, available: true,
    deleted: true, preview: null, media_kind: "photo", observed_at: 1_900_000_000, topic: 71 };
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ total: 1, current: 0, pins: [pin], next: null }));
  const signal = new AbortController().signal;
  await loadPins("synthetic", { account: 2, chat: 91 }, true, null, signal, 71);
  const older = await loadPins("synthetic", { account: 2, chat: 91 }, false, 803, signal, 71);
  assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [
    "/api/v1/reader/accounts/2/chats/91/pins?current=true&topic=71",
    "/api/v1/reader/accounts/2/chats/91/pins?current=false&before=803&topic=71",
  ]);
  assert.equal(viewerMessagePath(2, older.pins[0].anchor, "archived", older.pins[0].topic), "/2/91/messages/19?folder=archived&topic=71");
});

test("Forum topics show General, counts, status and the whole-chat fallback", async () => {
  const { ForumTopicList } = await logic;
  const info = { forum: true, topics: [
    { id: 1, title: "General", icon_color: null, icon_emoji: null, pinned: false, closed: false, messages: 4 },
    { id: 71, title: "Design proofs", icon_color: 0xAABBCC, icon_emoji: "100", pinned: true, closed: true, messages: 2 },
  ] };
  const callbacks = { open() {}, all() {}, account: 2, mediaReady: false };
  const markup = renderToStaticMarkup(createElement(ForumTopicList, { ...callbacks, forum: info, selected: 71, resolved: 71 }));
  assert.match(markup, /General/);
  assert.match(markup, /aria-current="page"/);
  assert.match(markup, /2 messages · Pinned · Closed/);
  assert.match(markup, /background-color:#aabbcc/);
  const verified = { ...info, emoji: { 100: { media: 184, format: "image", fallback: "🧪" } } };
  const icon = renderToStaticMarkup(createElement(ForumTopicList, { ...callbacks, forum: verified, mediaReady: true }));
  assert.match(icon, /src="\/api\/v1\/accounts\/2\/media\/184\?preview=1"/);
  const waiting = renderToStaticMarkup(createElement(ForumTopicList, { ...callbacks, forum: verified }));
  assert.doesNotMatch(waiting, /\/media\/184/);
  assert.match(waiting, /◆/);
  const fallback = renderToStaticMarkup(createElement(ForumTopicList, { ...callbacks, forum: null, selected: 901, resolved: null }));
  assert.match(fallback, /Showing all messages/);
  assert.match(fallback, /View all messages/);
});

test("Profile photo pagination sends the original snapshot within the same chat and sender", async t => {
  const { loadProfilePhotos } = await logic;
  const grant = "a".repeat(64);
  const scope = { account: 7, chat: 18 };
  const signal = new AbortController().signal;
  const first = { total: 3, photos: [
    { id: 42, observed_at: 1700000000, thumbnail: null, current: true },
    { id: 40, observed_at: 1695000000, thumbnail: null, current: false },
  ], next: 40, snapshot: 42 };
  const older = { total: 3, photos: [{ id: 39, observed_at: 1690000000, thumbnail: null, current: false }], next: null, snapshot: 42 };
  const pages = [first, older, { ...older, snapshot: 43 }, { ...older, photos: [{ ...older.photos[0], id: 40 }] },
    { ...first, photos: first.photos.toReversed() },
    { ...first, photos: [first.photos[0], { ...first.photos[1], current: true }] },
    { ...first, next: 41 },
    { ...first, next: null },
    { ...older, total: 4, photos: [...older.photos, older.photos[0]] },
  ];
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json(pages.shift()));

  const page = await loadProfilePhotos(grant, scope, signal, 12, null);
  assert.deepEqual(page, first);
  const next = await loadProfilePhotos(grant, scope, signal, 12, { before: page.next, snapshot: page.snapshot });
  assert.deepEqual(next, older);
  await assert.rejects(loadProfilePhotos(grant, scope, signal, 12, { before: 40, snapshot: 42 }), /Unexpected profile photo page/);
  await assert.rejects(loadProfilePhotos(grant, scope, signal, 12, { before: 40, snapshot: 42 }), /Unexpected profile photo page/);
  for (let invalid = 0; invalid < 4; invalid++) {
    await assert.rejects(loadProfilePhotos(grant, scope, signal, 12, null), /Unexpected profile photo page/);
  }
  await assert.rejects(loadProfilePhotos(grant, scope, signal, 12, { before: 40, snapshot: 42 }), /Unexpected profile photo page/);
  const path = "/api/v1/reader/accounts/7/chats/18/profile-photos";
  assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [
    `${path}?message=12`, ...Array(3).fill(`${path}?message=12&before=40&snapshot=42`),
    ...Array(4).fill(`${path}?message=12`), `${path}?message=12&before=40&snapshot=42`,
  ]);
  assert.ok(fetch.mock.calls.every(call => call.arguments[1].headers.Authorization === `Bearer ${grant}`));
});

test("Peer information shows retained scope and photo history labels missing bytes", async () => {
  const { chooseProfilePhoto, handleProfilePhotoKey, PeerSummary, ProfilePhotoCaption, ProfilePhotoHistory } = await logic;
  const info = { account: "Synthetic Account A", topic: 71, oldest: { chat: 91, message: 17 },
    peer: { name: "Proof studio", kind: "group", participants: 21, avatar: null, has_photos: true,
      username: "proofs", bio: "Private <proofing>", telegram_id: "9007199254740994" },
    counts: { messages: 2, media: 4, originals: 3, original_bytes: 27 },
    history_counts: { edited: 2, deleted: 0 },
  };
  const html = renderToStaticMarkup(createElement(PeerSummary, { info, open() {}, first() {}, media() {}, edited() {}, deleted() {} }));
  for (const pattern of [/Synthetic Account A/, /21 members/, /Private &lt;proofing&gt;/, /9007199254740994/, /Archived topic/,
    /Oldest captured message/, /Shared media/, /Profile photo history/, /Edited messages in chat \(2\)/,
    /Deleted messages in chat \(0\)/]) assert.match(html, pattern);
  assert.doesNotMatch(html, /Copy message link/);
  const sender = renderToStaticMarkup(createElement(PeerSummary, { info: { ...info, topic: null, counts: null, history_counts: null },
    sourceMessage: { grant: "synthetic", lock() {}, scope: { account: 2, chat: 91 }, message: 17 } }));
  assert.match(sender, />Copy message link</);
  assert.deepEqual(chooseProfilePhoto(0, -1, 3, true), { index: 0, load: false });
  assert.deepEqual(chooseProfilePhoto(2, 1, 3, true), { index: 3, load: true });
  assert.deepEqual(chooseProfilePhoto(2, 1, 3, false), { index: 2, load: false });
  const missing = renderToStaticMarkup(createElement(ProfilePhotoCaption,
    { photo: { thumbnail: null, current: false, observed_at: 1900000000 }, name: "Proof studio", index: 1, total: 3 }));
  assert.match(missing, /Image bytes were unavailable/);
  assert.match(missing, /2 of 3/);
  assert.match(missing, /Earlier photo/);
  assert.match(missing, /figcaption aria-live="polite"/);
  const profile = renderToStaticMarkup(createElement(ProfilePhotoHistory,
    { grant: "synthetic", scope: { account: 2, chat: 91 }, lock() {}, name: "Proof studio", close() {}, trigger: null }));
  assert.match(profile, /<dialog[^>]*aria-labelledby/);
  assert.match(profile, /<h2[^>]*>Profile photo history<\/h2>/);
  const directions = [];
  const key = (value, options = {}) => {
    const event = { key: value, defaultPrevented: false, nativeEvent: { isComposing: false },
      preventDefault() { this.defaultPrevented = true; }, stopPropagation() { this.stopped = true; }, ...options };
    handleProfilePhotoKey(event, direction => directions.push(direction));
    return event;
  };
  assert.equal(key("ArrowRight").defaultPrevented, true);
  assert.equal(key("ArrowLeft").stopped, true);
  assert.equal(key("ArrowLeft", { altKey: true }).defaultPrevented, false);
  assert.equal(key("Escape").defaultPrevented, false);
  assert.deepEqual(directions, [1, -1]);
});

test("Pasted Telegram app links go to the scoped archive endpoint and keep the resolved forum topic", async t => {
  const { looksLikeTelegramMessageLink, resolveTelegramLink } = await logic;
  const link = "tg://privatepost?channel=411&thread=71&post=19";
  assert.equal(looksLikeTelegramMessageLink(link), true);
  assert.equal(looksLikeTelegramMessageLink("telegram.dog/ProofStudio/19"), true);
  assert.equal(looksLikeTelegramMessageLink("https://t.me.example/ProofStudio/19"), false);
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ chat: 91, message: 19, topic: 71 }));
  const signal = new AbortController().signal;
  const target = await resolveTelegramLink("synthetic", 2, link, signal, 91, 71);
  assert.deepEqual(target, { chat: 91, message: 19, topic: 71 });
  const [url, options] = fetch.mock.calls[0].arguments;
  assert.equal(url, "/api/v1/reader/accounts/2/telegram-message-link");
  assert.equal(options.method, "POST");
  assert.equal(options.headers.Authorization, "Bearer synthetic");
  assert.deepEqual(JSON.parse(options.body), { link, chat: 91, topic: 71 });
  await assert.rejects(resolveTelegramLink("synthetic", 2, link, signal, 92), /Unexpected Telegram link scope/);
});

test("Message details keep deleted provenance and select adjacent scoped messages", async t => {
  const { adjacentMessage, loadMessageInformation, MessageFacts, MessageInfoPanel } = await logic;
  const a = { chat: 90, message: 1 };
  const b = { chat: 91, message: 1 };
  const c = { chat: 91, message: 2 };
  const rows = [a, b, c].map(anchor => ({ anchor }));
  assert.equal(adjacentMessage(rows, b, -1), a);
  assert.equal(adjacentMessage(rows, b, 1), c);
  assert.equal(adjacentMessage(rows, c, 1), undefined);
  const info = {
    anchor: c, account: "Synthetic Account", chat: "Proofs", sender: "Synthetic <actor>",
    source_chat: "9007199254740994", source_sender: "9007199254740997",
    sent_at: 100, edited_at: 110, deleted_at: 160, observed_at: 160, provenance: "live", topic: 71,
    observation: 151, content_observation: 131, pin: "earlier", reply_to: 1,
    reply: { anchor: b, sender: "Synthetic reply", excerpt: null, deleted: true, topic: 72 },
    forward: { source_name: "Synthetic Forward", anchor: a, topic: 1 },
    media: [{ id: 8, kind: "voice", name: "clip.ogg", mime: "audio/ogg", length: 128,
      state: "available", duration_seconds: 19, preview: "audio/ogg", transcript: { source: "Synthetic captions" } }],
  };
  const props = { info, scope: { account: 2, chat: 91 }, local: { grant: "synthetic", lock() {} },
    ready: false, sender() {}, show() {}, history() {} };
  let response = { ...info, media: [] };
  t.mock.method(globalThis, "fetch", async () => Response.json(response));
  const loaded = await loadMessageInformation("synthetic", props.scope, c.message, new AbortController().signal);
  assert.equal(loaded.reply.topic, 72);
  assert.equal(loaded.forward.topic, 1);
  response = { ...info, media: [], reply_to: null,
    reply: { anchor: null, sender: null, excerpt: "Captured excerpt", deleted: false, topic: null } };
  const unavailable = await loadMessageInformation("synthetic", props.scope, c.message, new AbortController().signal);
  assert.equal(unavailable.reply.anchor, null);
  const unavailableMarkup = renderToStaticMarkup(createElement(MessageFacts, { ...props, info: unavailable }));
  assert.match(unavailableMarkup, /Replied-to message unavailable<blockquote aria-label="Captured quote">Captured excerpt/);
  const html = renderToStaticMarkup(createElement(MessageFacts, props));
  for (const pattern of [/Observed deleted/, /Previously pinned/, /Synthetic &lt;actor&gt;/, /Synthetic reply · Deleted in Telegram/,
    /Synthetic Forward/, /Synthetic captions/, /Retained content observation/, /audio\/ogg/, /19 sec/, /Copy message link/]) assert.match(html, pattern);
  assert.doesNotMatch(html, /Save original/);
  const allowed = renderToStaticMarkup(createElement(MessageFacts, { ...props, ready: true }));
  assert.match(allowed, /\/api\/v1\/accounts\/2\/media\/8/);
  assert.doesNotMatch(allowed, /Show in folder/);
  const desktop = renderToStaticMarkup(createElement(MessageFacts, { ...props,
    info: { ...info, local_file_actions: true }, local: { grant: "synthetic", lock() {} } }));
  assert.match(desktop, /Show in folder/);
  assert.match(desktop, /Copy archive path/);
  assert.match(desktop, /Open on desktop/);
  const metadataOnly = renderToStaticMarkup(createElement(MessageFacts, { ...props, local: { grant: "synthetic", lock() {} },
    info: { ...info, local_file_actions: true, media: [{ ...info.media[0], state: "unavailable" }] } }));
  assert.doesNotMatch(metadataOnly, /Show in folder|Copy archive path|Open on desktop/);
  for (const anchor of [a, b, { chat: 90, message: c.message }]) {
    response = { ...info, media: [], anchor };
    await assert.rejects(loadMessageInformation("synthetic", props.scope, c.message, new AbortController().signal),
      /Unexpected message details scope/);
  }
  const last = renderToStaticMarkup(createElement(MessageInfoPanel, { ...props, grant: "synthetic", lock() {},
    message: c.message, previous() {} }));
  assert.match(last, /aria-disabled="false">Previous message/);
  assert.match(last, /aria-disabled="true">Next message/);
  assert.doesNotMatch(last, /<button[^>]*\sdisabled=""/);
});

test("Animation visibility excludes hidden tabs and barely visible previews", async () => {
  const { observeMediaVisibility } = await logic;
  let visible, notify, disconnected = false;
  const page = {
    hidden: false,
    addEventListener: (name, callback) => { assert.equal(name, "visibilitychange"); notify = callback; },
    removeEventListener: (name, callback) => { assert.equal(name, "visibilitychange"); assert.equal(callback, notify); notify = undefined; },
  };
  const frame = { ownerDocument: page };
  class Observer {
    constructor(callback, options) { visible = callback; assert.equal(options.threshold, 0.2); }
    observe(element) { assert.equal(element, frame); }
    disconnect() { disconnected = true; }
  }
  const reports = [];
  const stop = observeMediaVisibility(frame, state => reports.push(state), Observer);
  visible([{ isIntersecting: true, intersectionRatio: 0.1 }]);
  visible([{ isIntersecting: true, intersectionRatio: 0.5 }]);
  page.hidden = true;
  notify();
  visible([{ isIntersecting: false, intersectionRatio: 0 }]);
  page.hidden = false;
  notify();
  visible([{ isIntersecting: true, intersectionRatio: 0.8 }]);
  stop();
  visible([{ isIntersecting: false, intersectionRatio: 0 }]);
  assert.deepEqual(reports, [false, true, false, false, false, true]);
  assert.equal(disconnected, true);
  assert.equal(notify, undefined);
});

test("Custom emoji visibility releases its animation slot when the tab is hidden", async () => {
  const { animationBudget, observeMediaVisibility, wantsEmojiAnimation } = await logic;
  const emoji = animationBudget(1);
  const sticker = animationBudget(1);
  const moving = Symbol(), waiting = Symbol(), separate = Symbol();
  const intersections = new Map();
  const tabListeners = new Set();
  const page = { hidden: false,
    addEventListener(_event, callback) { tabListeners.add(callback); },
    removeEventListener(_event, callback) { tabListeners.delete(callback); } };
  class Observer {
    constructor(callback) { this.callback = callback; }
    observe(frame) { intersections.set(frame, this.callback); }
    disconnect() {}
  }
  const frames = [{ ownerDocument: page }, { ownerDocument: page }];
  const disconnect = frames.map((frame, index) => observeMediaVisibility(frame,
    visible => emoji.update([moving, waiting][index], wantsEmojiAnimation(visible, false, false)), Observer));
  for (const frame of frames) intersections.get(frame)([{ isIntersecting: true, intersectionRatio: 1 }]);
  sticker.update(separate, true);
  assert.equal(emoji.active(moving), true);
  assert.equal(emoji.active(waiting), false);
  page.hidden = true;
  for (const notify of tabListeners) notify();
  assert.equal(emoji.active(moving), false);
  assert.equal(emoji.active(waiting), false);
  intersections.get(frames[0])([{ isIntersecting: false, intersectionRatio: 0 }]);
  page.hidden = false;
  for (const notify of tabListeners) notify();
  assert.equal(emoji.active(moving), false);
  assert.equal(emoji.active(waiting), true);
  assert.equal(sticker.active(separate), true);
  disconnect.forEach(stop => stop());
  assert.equal(tabListeners.size, 0);
});

test("Denied autoplay can be retried, while unsupported and stale video requests are handled separately", async () => {
  const { mediaPlayback } = await logic;
  const reports = [];
  const playback = mediaPlayback(failure => reports.push(failure));
  const clip = { paused: true, pause() { this.paused = true; },
    async play() { throw new DOMException("Synthetic autoplay policy", "NotAllowedError"); } };
  await playback.play(clip);
  assert.deepEqual(reports, ["blocked"]);
  clip.play = async () => { clip.paused = false; };
  await playback.play(clip);
  assert.deepEqual(reports, ["blocked", null]);
  playback.stop(clip);
  clip.play = async () => { throw new DOMException("Synthetic codec failure", "NotSupportedError"); };
  await playback.play(clip);
  assert.deepEqual(reports, ["blocked", null, "unavailable"]);
  let reject;
  clip.play = () => new Promise((_, fail) => { reject = fail; });
  const stale = playback.play(clip);
  playback.stop(clip);
  reject(new DOMException("Synthetic late failure", "NotSupportedError"));
  await stale;
  clip.play = async () => { throw new DOMException("Synthetic cancellation", "AbortError"); };
  await playback.play(clip);
  assert.deepEqual(reports, ["blocked", null, "unavailable"]);
});

test("Sticker playback caps visible animations and validates bounded local TGS input", async () => {
  const { animationBudget, decodeSticker, inlineStickerAnimation, MediaList, stickerFormat, wantsAnimation } = await logic;
  const pool = animationBudget(4);
  const actors = Array.from({ length: 6 }, () => Symbol());
  let changes = 0;
  const unsubscribe = pool.subscribe(() => changes++);
  actors.forEach(actor => pool.update(actor, true));
  assert.deepEqual(actors.map(pool.active), [true, true, true, true, false, false]);
  pool.update(actors[1], false);
  assert.deepEqual(actors.map(pool.active), [true, false, true, true, true, false]);
  assert.equal(changes, 5);
  unsubscribe();
  pool.update(actors[0], false);
  assert.equal(changes, 5);
  assert.equal(wantsAnimation(false, false, "play"), false);
  assert.equal(wantsAnimation(true, true, "system"), false);
  assert.equal(wantsAnimation(true, true, "play"), true);
  assert.equal(wantsAnimation(true, false, "pause"), false);

  const base = { w: 512, h: 512, fr: 60, ip: 0, op: 120, v: "5.7.0", layers: [{ ty: 4, shapes: [] }] };
  const input = new Blob([gzipSync(JSON.stringify(base))]).stream();
  assert.deepEqual(await decodeSticker(input), base);
  assert.throws(() => inlineStickerAnimation({ ...base, assets: [{ id: "external", p: "https://example.test/external.png" }] }));
  assert.throws(() => inlineStickerAnimation({ ...base, layers: [{ ty: 0, refId: "cycle" }],
    assets: [{ id: "cycle", layers: [{ ty: 0, refId: "cycle" }] }] }));
  assert.throws(() => inlineStickerAnimation({ ...base, layers: [{ ty: 4, ks: { x: "untrusted expression" } }] }));
  const oversized = new Blob([gzipSync(JSON.stringify({ ...base, filler: "a".repeat(600_000) }))]).stream();
  await assert.rejects(decodeSticker(oversized), /too large/);

  const item = { id: 91, state: "available", kind: "sticker", name: "Synthetic sticker", mime: "image/x-unsupported", preview: null };
  assert.equal(stickerFormat(item), "unsupported");
  assert.equal(stickerFormat({ ...item, preview: "image/webp" }), "image");
  assert.equal(stickerFormat({ ...item, preview: "video/webm" }), "video");
  assert.equal(stickerFormat({ ...item, mime: "application/x-tgsticker" }), "tgs");
  const readOnly = renderToStaticMarkup(createElement(MediaList, { items: [item], account: 2, ready: false, inline: true }));
  assert.doesNotMatch(readOnly, /Save original|<video/);
  const allowed = renderToStaticMarkup(createElement(MediaList, { items: [item], account: 2, ready: true, inline: true }));
  assert.match(allowed, /Sticker preview unavailable/);
  assert.match(allowed, /\/api\/v1\/accounts\/2\/media\/91/);
});

test("Export selections use display-zone dates and allow either end to be cleared", async () => {
  const { chatExportDefaults, validChatExportDates, makeDisplayTime, chatExportPath, exportLimitNote, generationError, HttpError } = await logic;
  const limits = { message_limit: 100_000, zip_byte_limit: 2 ** 31 };
  assert.equal(exportLimitNote("json", limits), "Up to 100,000 messages per export.");
  assert.equal(exportLimitNote("html_zip", limits), "Up to 100,000 messages and 2 GiB per ZIP.");
  assert.match(exportLimitNote("html_zip", { message_limit: 3, zip_byte_limit: 500 }), /3 messages and 500 bytes/);
  assert.match(await generationError(new HttpError(413), "html_zip"), /Narrow the date range or media selection/);
  assert.match(await generationError(new HttpError(413), "json"), /message limit.*Narrow the date range/);
  const detail = "The fixture ZIP exceeded its limit. Narrow the date range or media selection.";
  assert.equal(await generationError(new HttpError(413, Response.json({ detail }, { status: 413 })), "html_zip"), detail);
  const display = makeDisplayTime("America/New_York");
  const first = Date.UTC(2024, 2, 10, 4, 30) / 1000;
  const now = Date.UTC(2024, 2, 11, 2);
  assert.deepEqual(chatExportDefaults(first, now, display.day), { from: "2024-03-09", through: "2024-03-10" });
  assert.deepEqual(chatExportDefaults(null, now, display.day), { from: "", through: "2024-03-10" });
  assert.equal(validChatExportDates({ from: "2024-02-29", through: "" }), true);
  assert.equal(validChatExportDates({ from: "", through: "" }), true);
  assert.equal(validChatExportDates({ from: "2023-02-29", through: "" }), false);
  assert.equal(validChatExportDates({ from: "2024-03-11", through: "2024-03-10" }), false);
  assert.equal(chatExportPath({ account: 2, chat: 91 }), "/api/v1/reader/accounts/2/chats/91/exports");
});

test("Leaving an export dialog discards unused receipts and cancels in-flight work", async t => {
  const { createChatExportWorkflow, HttpError } = await logic;
  const scope = { account: 2, chat: 91 };
  const root = "/api/v1/reader/accounts/2/chats/91/exports";
  const receipt = { id: "12345678-1234-4234-8234-123456789abc", file_name: "chat-91.json", length: 180 };
  const dates = { from: "2024-02-01", through: "" };
  const path = root + "/" + receipt.id;
  const calls = [];
  let staged = () => Response.json(receipt);
  let headStatus = 204;
  t.mock.method(globalThis, "fetch", async (url, { method, headers, signal, body }) => {
    assert.equal(headers.Authorization, "Bearer synthetic");
    calls.push([method, url]);
    if (method === "HEAD") return new Response(null, { status: headStatus });
    if (method === "DELETE") return new Response(null, { status: 204 });
    assert.deepEqual(JSON.parse(body), { format: "json", from: "2024-02-01", through: null, zone: "UTC" });
    return staged(signal);
  });
  const workflow = createChatExportWorkflow("synthetic", scope);
  const generate = (signal) => workflow.generate("json", dates, "UTC", signal);
  let signal = workflow.begin();
  assert.deepEqual(await generate(signal), receipt);
  assert.equal(workflow.finish(signal), true);
  workflow.close();
  assert.deepEqual(calls.splice(0), [["POST", root], ["DELETE", path]]);

  const late = Promise.withResolvers();
  staged = () => late.promise;
  signal = workflow.begin();
  const outstanding = generate(signal);
  workflow.close();
  assert.equal(signal.aborted, true);
  late.resolve(Response.json(receipt));
  await assert.rejects(outstanding, { name: "AbortError" });
  assert.deepEqual(calls.splice(0), [["POST", root], ["DELETE", path]]);

  staged = () => Response.json(receipt);
  signal = workflow.begin();
  await generate(signal);
  workflow.finish(signal);
  headStatus = 401;
  signal = workflow.begin();
  await assert.rejects(workflow.checkDownload(receipt, signal), failure => failure instanceof HttpError && failure.status === 401);
  workflow.finish(signal);
  headStatus = 204;
  signal = workflow.begin();
  assert.equal(await workflow.checkDownload(receipt, signal), path);
  workflow.handoff();
  workflow.finish(signal);
  workflow.close();
  assert.deepEqual(calls, [["POST", root], ["HEAD", path], ["HEAD", path]]);
});

test("Retained transcript disclosure reports processing, expansion and escaped provenance", async () => {
  const { TranscriptDisclosure, TranscriptVersions } = await logic;
  const current = { id: 12, state: "available", source: "Synthetic connector", observed_at: 1_900_000_000, language: "en" };
  const earlier = { ...current, id: 11, state: "processing", language: null };
  const markup = renderToStaticMarkup(createElement(TranscriptVersions, {
    revisions: [{ summary: current, text: "Words <b>from</b> a recording." }, { summary: earlier, text: null }],
  }));
  assert.match(markup, /Latest observation · Available · Synthetic connector/);
  assert.match(markup, /Earlier observation · Processing · Synthetic connector/);
  assert.match(markup, /Words &lt;b&gt;from&lt;\/b&gt; a recording/);
  assert.match(markup, /<time dateTime="[^"]+"/);
  const access = { grant: {}, lock: () => {}, anchor: { chat: 91, message: 17 }, openRecording: () => {} };
  const props = { account: 2, recording: 11, summary: earlier, access };
  const closed = renderToStaticMarkup(createElement(TranscriptDisclosure, props));
  assert.match(closed, /aria-expanded="false"/);
  assert.match(closed, /Show transcript · Processing/);
  assert.match(closed, /Open recording/);
  const opened = renderToStaticMarkup(createElement(TranscriptDisclosure, { ...props, access: { ...access, expandAll: true } }));
  assert.match(opened, /aria-expanded="true"/);
  assert.match(opened, /Hide transcript · Processing/);
});

test("Reaction counts distinguish partial withdrawal, full withdrawal and a later return", async () => {
  const { reactionChanges, ReactionCard, ReactionHistoryList, RichText } = await logic;
  const ordinary = count => ({ kind: "emoji", value: "👍", count });
  const observations = [3, 4, 1, 0, 2].map((count, ordinal) => ({
    cursor: { batch: 17, ordinal }, observed_at: 1_900_000_000 + ordinal, provenance: "live",
    counts: count ? [ordinary(count)] : [], earlier: ordinal > 0,
  })).reverse();
  const changes = reactionChanges(observations);
  assert.deepEqual(changes.get("17:4"), [{ count: ordinary(2), prior: 0, kind: "returned" }]);
  assert.deepEqual(changes.get("17:3"), [{ count: ordinary(0), prior: 1, kind: "dropped" }]);
  assert.deepEqual(changes.get("17:2"), [{ count: ordinary(1), prior: 4, kind: "decreased" }]);
  const now = { ...observations[0], counts: [ordinary(2), { kind: "custom_emoji", value: "9223372036854775807", count: 1 }] };
  const props = { snapshot: now, fallbacks: new Map(), grant: {}, account: 2, anchor: { chat: 91, message: 17 }, lock: () => {} };
  const markup = renderToStaticMarkup(createElement(ReactionCard, props));
  assert.match(markup, /aria-label="👍, 2"/);
  assert.match(markup, /aria-label="Custom emoji, 1"/);
  assert.match(markup, /aria-expanded="false"/);
  assert.doesNotMatch(markup, /<img|<video/);
  const history = renderToStaticMarkup(createElement(ReactionHistoryList, { observations, fallbacks: new Map() }));
  assert.match(history, /Observed <time dateTime="[^"]+">/);
  assert.match(history, /Partially withdrawn · 4 → 1/);
  assert.match(history, /Fully withdrawn · 1 → 0/);
  assert.match(history, /Reappeared · 0 → 2/);
  const recent = observations.slice(0, 2);
  const partial = renderToStaticMarkup(createElement(ReactionHistoryList, { observations: recent, fallbacks: new Map() }));
  assert.match(partial, /Observed after absence · 0 → 2/);
  assert.doesNotMatch(partial, /Newly observed|Reappeared/);
  const firstSeen = reactionChanges([recent[0], { ...recent[1], earlier: false }]);
  assert.equal(firstSeen.get("17:4")[0].kind, "appeared");
  assert.match(renderToStaticMarkup(createElement(RichText, { text: "🙂 proof",
    entities: [{ kind: "custom_emoji", offset: 0, length: 2, value: "9223372036854775807" }] })), />🙂<\/span> proof/);
});

test("Captured revisions compare text, formatting, and attachments independently", async () => {
  const { capturedChanges, RevisionComparison } = await logic;
  const first = { id: 10, text: "First proof", seen_at: 1_700_000_000, media_signature: "one", media: [
    { id: 52, name: "paper.jpg", state: "unavailable", kind: "photo" },
  ] };
  const text = { ...first, id: 11, text: "Later proof" };
  const formatted = { ...text, id: 12, entities: [{ kind: "bold", offset: 0, length: 5 }] };
  const media = { ...formatted, id: 13, media_signature: "two" };
  assert.deepEqual(capturedChanges(first, text), { text: true, formatting: false, media: false });
  assert.deepEqual(capturedChanges(text, formatted), { text: false, formatting: true, media: false });
  assert.deepEqual(capturedChanges(formatted, media), { text: false, formatting: false, media: true });
  const markup = renderToStaticMarkup(createElement(RevisionComparison, { earlier: first, later: text, account: 2, mediaReady: true }));
  assert.match(markup, /<del>First<\/del>/);
  assert.match(markup, /<ins>Later<\/ins>/);
  assert.match(markup, /Original was not captured/);
  assert.doesNotMatch(markup, /<img|Save original/);
  const earlier = { ...first, text: "Draft proof stays in place Monday." };
  const later = { ...text, text: "Final proof stays in place Friday." };
  const separate = renderToStaticMarkup(createElement(RevisionComparison, { earlier, later, account: 2, mediaReady: false }));
  assert.match(separate, /<del>Draft<\/del> proof stays in place <del>Monday\.<\/del>/);
  assert.match(separate, /<ins>Final<\/ins> proof stays in place <ins>Friday\.<\/ins>/);
});

test("A targeted history refreshes the loaded depth using the selected revision and fresh cursors", async t => {
  const { loadHistory, refreshObservationHistory } = await logic;
  const anchor = { chat: 92, message: 17 };
  const selected = { around: 42 };
  const path = "/api/v1/reader/accounts/2/chats/92/messages/17/history";
  const media = { id: 8, name: "proof.jpg", preview: null, kind: "photo", state: "available", length: 750 };
  const revision = (id, attachments = []) => ({ id, text: `Proof ${id}`, sent_at: 1700000000, edited_at: 1700000001,
    seen_at: 1700000004, sender: null, provenance: "live", resolution: "confirmed", deleted: false, media: attachments });
  const data = (revisions, next, has_earlier = false) => ({ account: 2, anchor, revisions, next, has_earlier,
    current_observation: 45, first_seen_edited: true });
  const head = data([revision(40, [media]), revision(42), revision(43)], 43, true);
  const tail = data([revision(44), revision(45)], null);
  const signal = new AbortController().signal;
  const fetch = t.mock.method(globalThis, "fetch", async url => Response.json(url === `${path}?around=42` ? head : tail));
  const result = await refreshObservationHistory(position => loadHistory("synthetic", 2, anchor, position, signal), selected, 4);
  assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [`${path}?around=42`, `${path}?after=43`]);
  assert.ok(fetch.mock.calls.every(call => call.arguments[1].headers.Authorization === "Bearer synthetic"));
  assert.deepEqual(result.revisions.map(row => row.id), [40, 42, 43, 44, 45]);
  assert.equal(result.revisions[0].media[0].state, "available");
  assert.equal(result.has_earlier, true);
  assert.equal(result.first_seen_edited, true);
  assert.equal(result.current_observation, 45);
  assert.equal(result.next, null);
  fetch.mock.mockImplementation(async () => Response.json({ ...tail, anchor: { ...anchor, chat: 93 } }));
  await assert.rejects(loadHistory("synthetic", 2, anchor, selected, signal), /Unexpected history scope/);
});

test("Live pins refresh the loaded pages and keep the selected pin by identity", async () => {
  const { refreshPinPages, selectedPinIndex } = await logic;
  const page = (ids, next, current = 3) => ({ pins: ids.map(id => ({ id })), total: 5, current, next });
  const old = page([8, 7, 6, 5], 5);
  const requests = [];
  const refreshed = await refreshPinPages(async cursor => {
    requests.push(cursor);
    return cursor === null ? page([10, 9], 9, 2) : page([9, 7, 5], null, 2);
  }, old.pins.length);
  assert.deepEqual(requests, [null, 9]);
  assert.deepEqual(refreshed, page([10, 9, 7, 5], null, 2));
  assert.equal(selectedPinIndex(refreshed.pins, 7), 2);
  assert.equal(selectedPinIndex(refreshed.pins, 8), 0);
});

test("Deleted-message expansions belong to the signed-in account and original source chat", async () => {
  const { deletedMessageKey, rememberDeletedExpansion, deletedJumpTarget } = await logic;
  const original = { chat: 91, message: 27 };
  const migrated = { chat: 92, message: 27 };
  let choices = rememberDeletedExpansion(new Set(), 2, original, true);
  assert.ok(choices.has(deletedMessageKey(2, original)));
  assert.ok(!choices.has(deletedMessageKey(3, original)));
  assert.ok(!choices.has(deletedMessageKey(2, migrated)));
  choices = rememberDeletedExpansion(choices, 2, migrated, true);
  choices = rememberDeletedExpansion(choices, 2, original, false);
  assert.deepEqual([...choices], [deletedMessageKey(2, migrated)]);

  const page = { page: "around", anchor: original };
  const rows = [{ anchor: migrated, deleted: true }, { anchor: original, deleted: true }];
  assert.equal(deletedJumpTarget(rows, page, "replace", false), original);
  assert.equal(deletedJumpTarget(rows, page, "replace", true), undefined);
  assert.equal(deletedJumpTarget(rows, page, "refresh", false), undefined);
  assert.equal(deletedJumpTarget([{ anchor: original, deleted: false }], page, "replace", false), undefined);
});

test("Deleted-message and revision previews use the selected retained attachment and caption", async () => {
  const { retainedPreviewItems, lightboxQueue, MediaLightbox, RevisionComparison } = await logic;
  const anchor = { chat: 91, message: 27 };
  const earlier = { id: 10, text: "Earlier <caption>", sender: "First <sender>", sent_at: 330, seen_at: 410, media: [
    { id: 52, name: "paper.jpg", state: "available", kind: "photo", preview: "image/jpeg" },
    { id: 53, name: "round.mp4", state: "available", kind: "round_video", preview: "video/mp4" },
    { id: 54, name: "unavailable.gif", state: "unavailable", kind: "animation", preview: "image/gif" },
  ] };
  const later = { ...earlier, id: 11, text: "Later caption", seen_at: 480, media: [earlier.media[2]] };
  const items = retainedPreviewItems(anchor, earlier, 510);
  const queue = lightboxQueue(items, 52);
  assert.deepEqual(queue.items, [{ anchor, sender: earlier.sender, sent_at: 330, deleted_at: 510,
    caption: earlier.text, entities: undefined, media: earlier.media[0] }]);
  assert.equal(lightboxQueue(retainedPreviewItems(anchor, later, 510), 52), null);
  assert.equal(retainedPreviewItems(anchor, earlier, null)[0].deleted_at, null);

  const revisions = { earlier, later, account: 2, preview() {} };
  const comparison = renderToStaticMarkup(createElement(RevisionComparison, { ...revisions, mediaReady: true }));
  assert.equal([...comparison.matchAll(/>Open full preview</g)].length, 1);
  const unavailable = renderToStaticMarkup(createElement(RevisionComparison, { ...revisions, mediaReady: false }));
  assert.doesNotMatch(unavailable, /Open full preview|Save original/);
  const historical = { ...earlier, media: [
    { ...earlier.media[0], state: "repair", has_retained_original: true },
    { ...earlier.media[1], state: "repair", condition: "integrity_repair" },
  ] };
  const owner = renderToStaticMarkup(createElement(RevisionComparison, { ...revisions, earlier: historical, mediaReady: false,
    verify: { grant: "synthetic", scope: { account: 2, chat: anchor.chat }, message: anchor.message, lock() {} } }));
  assert.equal([...owner.matchAll(/>Verify original</g)].length, 1);
  assert.match(owner, /aria-label="Verify original paper.jpg"/);
  assert.doesNotMatch(owner, /Save original/);
  const reader = renderToStaticMarkup(createElement(RevisionComparison, { ...revisions, earlier: historical, mediaReady: true }));
  assert.doesNotMatch(reader, /Verify original/);
  assert.doesNotMatch(comparison, /Local file actions/);
  const desktop = renderToStaticMarkup(createElement(RevisionComparison, { ...revisions, mediaReady: false,
    desktop: { grant: "synthetic", scope: { account: 2, chat: anchor.chat }, message: anchor.message, lock() {} } }));
  assert.equal([...desktop.matchAll(/>Local file actions</g)].length, 2);
  assert.match(desktop, /Copy archive path/);
  assert.match(desktop, /Open on desktop/);
  assert.match(desktop, /Show in folder/);
  assert.doesNotMatch(desktop, /Save original/);
  const markup = renderToStaticMarkup(createElement(MediaLightbox, { account: 2,
    selection: { ...queue, trigger: { dataset: {} } }, close() {}, show() {} }));
  assert.match(markup, /First &lt;sender&gt;/);
  assert.match(markup, /Earlier &lt;caption&gt;/);
  assert.match(markup, /Observed deleted/);
});

test("Calendar keyboard traversal crosses months and years and retains a valid day", async () => {
  const { shiftCalendarDay } = await logic;
  assert.equal(shiftCalendarDay("2024-12-31", "ArrowRight"), "2025-01-01");
  assert.equal(shiftCalendarDay("2025-01-01", "ArrowLeft"), "2024-12-31");
  assert.equal(shiftCalendarDay("2024-01-31", "PageDown"), "2024-02-29");
  assert.equal(shiftCalendarDay("2024-02-29", "PageDown", true), "2025-02-28");
  assert.equal(shiftCalendarDay("2024-03-10", "ArrowUp"), "2024-03-03");
  assert.equal(shiftCalendarDay("2024-01-01", "Home"), "2023-12-31");
  assert.equal(shiftCalendarDay("2024-01-01", "Enter"), null);
});

test("The chat calendar starts on today from the injected clock", async () => {
  const { ChatCalendar } = await logic;
  const markup = renderToStaticMarkup(createElement(ChatCalendar, {
    initialDay: null, scope: { account: 2, chat: 5 }, grant: {}, lock: () => {}, cancel: () => {}, jump: () => {},
    now: () => Date.UTC(2024, 1, 29, 23, 0),
  }));
  assert.match(markup, /February 2024/);
  assert.match(markup, /data-day="2024-02-29"[^>]*aria-current="date"[^>]*tabindex="0"/);
  assert.match(markup, /Oldest captured message/);
});

test("Calendar requests keep their account, chat, topic and display zone across a retry and date jumps", async t => {
  const { HttpError, jumpInCalendar, loadCalendar } = await logic;
  const path = "/api/v1/reader/accounts/2/chats/91/calendar";
  const scope = { account: 2, chat: 91 };
  const zone = "America/New_York";
  const topic = 7;
  const signal = new AbortController().signal;
  const first = { anchor: { chat: 91, message: 17 }, sent_at: 1706850000, following_day: false };
  const next = { anchor: { chat: 91, message: 31 }, sent_at: 1707112800, following_day: true };
  const pending = [
    [path, { month: "2024-02", zone, topic: "7" }, new Response(null, { status: 503 })],
    [path, { month: "2024-02", zone, topic: "7" }, Response.json({ active_days: [2, 5] })],
    [path + "/jump", { zone, day: "2024-02-02", topic: "7" }, Response.json(first)],
    [path + "/jump", { zone, day: "2024-02-03", topic: "7" }, Response.json(next)],
    [path + "/jump", { zone, topic: "7" }, Response.json(first)],
    [path + "/jump", { zone, day: "2024-02-06", topic: "7" }, Response.json({ anchor: null, sent_at: null, following_day: false })],
    [path + "/jump", { zone, day: "2024-02-07", topic: "7" }, Response.json({ anchor: null, sent_at: null, following_day: true })],
  ];
  t.mock.method(globalThis, "fetch", async (url, init) => {
    const [expectedPath, expectedQuery, response] = pending.shift();
    const request = new URL(url, "https://archive.example.test");
    assert.equal(request.pathname, expectedPath);
    assert.deepEqual(Object.fromEntries(request.searchParams), expectedQuery);
    assert.equal(init.headers.Authorization, "Bearer synthetic");
    assert.equal(init.signal, signal);
    return response;
  });

  const loadMonth = () => loadCalendar("synthetic", scope, "2024-02", zone, signal, topic);
  const jump = day => jumpInCalendar("synthetic", scope, day, zone, signal, topic);
  await assert.rejects(loadMonth(), failure => failure instanceof HttpError && failure.status === 503);
  assert.deepEqual(await loadMonth(), { active_days: [2, 5] });
  assert.deepEqual(await jump("2024-02-02"), first);
  assert.deepEqual(await jump("2024-02-03"), next);
  assert.deepEqual(await jump(null), first);
  assert.equal((await jump("2024-02-06")).anchor, null);
  await assert.rejects(jump("2024-02-07"));
  assert.equal(pending.length, 0);
});

test("Captured map and phone actions validate destinations without loading remote content", async () => {
  const { capturedMapLink, capturedTelephone, MessageCard } = await logic;
  assert.equal(capturedMapLink(91, 22), null);
  assert.equal(capturedTelephone("javascript:alert(1)"), null);
  assert.equal(capturedTelephone("+1 (555) 010-0042"), "tel:+15550100042");
  const markup = renderToStaticMarkup(createElement(MessageCard, { account: 3, media: [], ready: true,
    now: () => 1_700_000_121_000, latestLocation: true,
    observed: 1_700_000_000, detail: { kind: "location", live: true, latitude: 12, longitude: -24,
      accuracy_meters: 10, expires_at: 1_700_000_120, venue: "Paper shop", address: null } }));
  assert.match(markup, /Open map/);
  assert.match(markup, /Last observed/);
  assert.match(markup, /Expired/);
  assert.doesNotMatch(markup, /<img|<iframe|src=/);
});

test("Location map previews use the archive asset for that observation and report missing bytes", async () => {
  const { MessageCard } = await logic;
  const detail = { kind: "location", live: true, latitude: 12, longitude: -24, accuracy_meters: null,
    expires_at: null, venue: null, address: null, map_position: 1, map_position_at: 1_700_000_000 };
  const render = state => renderToStaticMarkup(createElement(MessageCard, { account: 3, detail, ready: true,
    observed: 1_700_100_000, media: [
      { id: 92, position: 1, state, preview: "image/png" },
      { id: 93, position: 2, state: "available", preview: "image/png" },
    ] }));
  assert.match(render("available"), /<img[^>]*src="\/api\/v1\/accounts\/3\/media\/92\?preview=1"/);
  assert.match(render("available"), /Map for 12, -24.*Position at/);
  assert.doesNotMatch(render("available"), /media\/93/);
  assert.match(render("paused"), /Map preview unavailable/);
  assert.doesNotMatch(render("paused"), /<img/);
});

test("Earlier verified maps show their own positions beside the latest live location", async () => {
  const { MessageCard } = await logic;
  const detail = { kind: "location", live: true, latitude: 14, longitude: -24, accuracy_meters: null,
    expires_at: null, venue: null, address: null, map_position: 0, map_position_at: 1_700_100_000 };
  const earlierMap = { media: 91, latitude: 13, longitude: -24, observed_at: 1_700_001_000,
    position_at: 1_700_000_000, width: 480, height: 270 };
  const render = (state, ready = true) => renderToStaticMarkup(createElement(MessageCard, { account: 3, detail, ready, latestLocation: true,
    observed: 1_700_101_000, earlierMap, media: [{ id: 92, position: 0, state, preview: "image/png" }] }));

  const pending = render("pending");
  assert.match(pending, /Latest position 14, -24/);
  assert.match(pending, /Map preview is pending for the latest position/);
  assert.match(pending, /Earlier map for 13, -24.*Position at/);
  assert.match(pending, /<img[^>]*src="\/api\/v1\/accounts\/3\/media\/91\?preview=1"/);
  assert.doesNotMatch(pending, /media\/92/);
  assert.match(pending, /href="https:\/\/www.openstreetmap.org\/\?mlat=14/);
  assert.match(render("available"), /<img[^>]*src="\/api\/v1\/accounts\/3\/media\/92\?preview=1"/);
  assert.doesNotMatch(render("available"), /Earlier map|media\/91/);
  assert.doesNotMatch(render("pending", false), /<img/);
});

test("Detail recovery reports missing sources and preserves uncertainty about an edit", async () => {
  const { RecoveryResult } = await logic;
  const render = report => renderToStaticMarkup(createElement(RecoveryResult, { report }));
  assert.match(render({ requested: 3, status: "running", items: [] }), /Waiting to finish checking 3 messages/);
  const complete = render({ requested: 3, status: "complete", items: [
    { message: 18, outcome: "recovered" }, { message: 19, outcome: "unavailable" }, { message: 20, outcome: "edit_unverified" },
  ] });
  assert.match(complete, /3 checked · 1 with recovered details/);
  assert.match(complete, /Message 19 · Source unavailable/);
  assert.match(complete, /Message 20 · Edit classification could not be confirmed/);
});

test("Viewer version refresh waits for a different verified shell revision", async () => {
  const { viewerVersionChanged } = await logic;
  const revision = "a".repeat(64);
  assert.equal(viewerVersionChanged(undefined, revision), false);
  assert.equal(viewerVersionChanged(revision, revision), false);
  assert.equal(viewerVersionChanged(revision, "unavailable"), false);
  assert.equal(viewerVersionChanged(revision, "b".repeat(64)), true);
});

test("The first available version check compares against the shell already loaded", async () => {
  const { observeViewerVersion } = await logic;
  const loaded = "a".repeat(64);
  const next = "b".repeat(64);
  const pending = [];
  let notifications = 0;
  const check = observeViewerVersion(loaded, signal => new Promise(resolve => pending.push({ resolve, signal })),
    () => { notifications++; }, () => new AbortController().signal);
  check.refresh();
  check.refresh();
  check.refresh();
  assert.equal(pending.length, 1);
  pending[0].resolve(next);
  await new Promise(setImmediate);
  assert.equal(notifications, 1);
  assert.equal(pending.length, 2);
  check.close();
  assert.equal(pending[1].signal.aborted, true);
  pending[1].resolve("c".repeat(64));
  await new Promise(setImmediate);
  assert.equal(notifications, 1);
});

test("The mobile Back link returns to its account folder and prefers the originating chat", async () => {
  const { ChatListBack } = await logic;
  const destinations = [];
  const props = { scope: { account: 2, chat: 91 }, folder: "archived",
    returnTo: (path, focus) => destinations.push([path, focus]) };
  const back = ChatListBack(props);
  const markup = renderToStaticMarkup(back);
  assert.match(markup, /href="\/2\?folder=archived"[^>]*class="quiet compact-back"/);
  assert.match(markup, /data-route-focus="compact-chat-back">Back to chats/);
  back.props.navigate(back.props.to);
  assert.deepEqual(destinations, [["/2?folder=archived", "chat-91"]]);
});

test("Archived custom emoji read from the account and retain ordinary text for copying and fallback", async () => {
  const { CustomEmoji, RichText, reactionLabel, wantsEmojiAnimation, copyEmojiAsText } = await logic;
  const asset = { media: 92, format: "image", fallback: "🧪" };
  const heading = renderToStaticMarkup(createElement(RichText, { text: "🧪 proof",
    entities: [{ kind: "custom_emoji", offset: 0, length: 2, value: "100" }],
    emoji: { account: 3, ready: true, assets: { "100": asset } },
  }));
  assert.match(heading, /custom-emoji-fallback">🧪</);
  assert.match(heading, /src="\/api\/v1\/accounts\/3\/media\/92\?preview=1"/);
  assert.match(renderToStaticMarkup(createElement(CustomEmoji, { account: 3, fallback: "" })), /aria-label="Custom emoji">Custom emoji/);
  assert.equal(reactionLabel({ kind: "custom_emoji", value: "100" }, new Map(),
    { account: 3, ready: true, assets: { "100": asset } }), "🧪");
  assert.equal(wantsEmojiAnimation(true, false, false), true);
  assert.equal(wantsEmojiAnimation(false, false, false), false);
  assert.equal(wantsEmojiAnimation(true, true, false), false);
  assert.equal(wantsEmojiAnimation(true, false, true), false);
  assert.equal(wantsEmojiAnimation(true, false, false, "blocked"), false);
  assert.equal(wantsEmojiAnimation(true, false, false, "unavailable"), false);
  const recorded = new Map();
  let prevented = false;
  const selection = { toString: () => "🧪 proof", containsNode: () => true };
  copyEmojiAsText({
    currentTarget: { ownerDocument: { getSelection: () => selection }, querySelectorAll: () => [{}] },
    clipboardData: { setData: (format, value) => recorded.set(format, value) },
    preventDefault: () => { prevented = true; },
  });
  assert.deepEqual([...recorded], [["text/plain", "🧪 proof"]]);
  assert.equal(prevented, true);
});

test("Album reactions show matching totals once and keep distinct captured totals separate", async () => {
  const { albumReactionRows } = await logic;
  const count = n => [{ kind: "emoji", value: "👍", count: n }, { kind: "emoji", value: "🧪", count: 1 }];
  const first = { reactions: { counts: count(3), earlier: false } };
  const second = { reactions: { counts: count(3).reverse(), earlier: true } };
  const third = { reactions: { counts: count(2), earlier: false } };
  const empty = { reactions: { counts: [], earlier: false } };
  assert.deepEqual(albumReactionRows([first, second, third, empty]), [second, third]);
});

test("Viewer menu navigation wraps, closes on Escape, and leaves Tab and activation to the focused control", async () => {
  const { menuKey } = await logic;
  assert.deepEqual(menuKey("ArrowDown", 2, 3), { kind: "focus", index: 0 });
  assert.deepEqual(menuKey("ArrowUp", 0, 3), { kind: "focus", index: 2 });
  assert.deepEqual(menuKey("ArrowUp", -1, 3), { kind: "focus", index: 2 });
  assert.deepEqual(menuKey("End", 0, 3), { kind: "focus", index: 2 });
  assert.deepEqual(menuKey("Escape", -1, 0), { kind: "close" });
  for (const key of ["Enter", "Tab", "ArrowLeft", "a"]) assert.equal(menuKey(key, 1, 3), null);
});

test("Viewer menus offer the admitted account's destinations and honor the hidden Statistics preference", async () => {
  const { ViewerMenuItems } = await logic;
  const render = hideStatistics => renderToStaticMarkup(createElement(ViewerMenuItems,
    { account: 7, hideStatistics, navigate() {}, settings() {}, signOut() {} }));
  const shown = render(false);
  assert.match(shown, /href="\/7\?view=changes"[^>]*>What changed/);
  assert.match(shown, /href="\/7\?view=statistics"[^>]*>Statistics/);
  assert.match(shown, /href="\/\?account=7"[^>]*>Archive status/);
  assert.match(shown, /href="\/configuration\/telegram-accounts\?account=7"[^>]*>Configuration/);
  assert.match(shown, /href="\/"[^>]*>Dashboard/);
  assert.match(shown, /aria-haspopup="dialog">Wallpaper/);
  assert.match(shown, /aria-haspopup="dialog">Notifications/);
  assert.match(shown, /role="menuitem"[^>]*>Sign out/);
  assert.doesNotMatch(render(true), /view=statistics/);
});

test("A named reader can open a shared account and read a transcript with original-file actions hidden", async () => {
  const { MediaList, SharedArchiveDashboard, ViewerAccess, ViewerMenuItems } = await logic;
  const render = element => renderToStaticMarkup(createElement(ViewerAccess.Provider, { value: "reader" }, element));
  const navigate = () => {};
  const dashboard = render(createElement(SharedArchiveDashboard, {
    accounts: [{ id: 7, name: "Shared workshop" }], error: "", retry() {}, navigate,
  }));
  assert.match(dashboard, /Shared archives/);
  assert.match(dashboard, /href="\/7"[^>]*>Open viewer/);
  assert.doesNotMatch(dashboard, /Capture status|Worker memory|Configuration/);
  const menu = render(createElement(ViewerMenuItems, {
    account: 7, hideStatistics: false, navigate, settings() {}, signOut() {},
  }));
  assert.match(menu, /view=changes/);
  assert.match(menu, /view=statistics/);
  assert.doesNotMatch(menu, /Configuration|Archive status|Profile/);

  const anchor = { chat: 91, message: 17 };
  const media = render(createElement(MediaList, {
    account: 7, ready: true, inline: true, transcripts: { grant: "synthetic", anchor, lock() {} },
    desktop: { grant: "synthetic", scope: { account: 7, chat: 91 }, message: 17, lock() {} },
    items: [{ id: 4, name: "Workshop recording", state: "available", kind: "voice", preview: "audio/ogg",
      transcript: { state: "available", source: "Synthetic connector", observed_at: 1700000000, id: 5 } }],
  }));
  assert.match(media, /Workshop recording/);
  assert.match(media, /Show transcript/);
  assert.doesNotMatch(media, /Save original|Play audio|Local file actions|\/api\/v1\/accounts\/7\/media/);
});

test("A transient overlay stays on its opening route and never returns with Back or Forward", async () => {
  const { overlayForRoute, readerNavigation } = await logic;
  const location = new URL("https://synthetic.localhost/7/91");
  const entries = [location.pathname];
  let index = 0;
  const navigation = readerNavigation(location, {
    pushState(_state, _title, path) {
      entries.splice(++index, entries.length, path);
      location.href = new URL(path, location.origin);
    },
  });
  const route = navigation.current();
  const opener = { label: "Viewer menu" };
  const overlay = { route, value: { section: "wallpaper", opener } };
  assert.equal(overlayForRoute(route, overlay), overlay.value);
  const next = navigation.open("/7/92");
  assert.equal(overlayForRoute(next, overlay), null);
  location.href = new URL(entries[--index], location.origin);
  const back = navigation.current();
  assert.deepEqual(back, route);
  assert.equal(overlayForRoute(back, overlay), null);
  location.href = new URL(entries[++index], location.origin);
  assert.equal(overlayForRoute(navigation.current(), overlay), null);
});

test("Viewer menu items use arrow focus, exit on Tab, and activate links with Space", async () => {
  const { Follow, MenuCommand, handleActionMenuKey, handleActionMenuBlur } = await logic;
  const action = renderToStaticMarkup(createElement(MenuCommand, { opensDialog: true, onClick() {} }, "Export chat"));
  assert.match(action, /role="menuitem"[^>]*tabindex="-1"[^>]*aria-haspopup="dialog"/);
  const link = renderToStaticMarkup(createElement(Follow, { to: "/2/91?view=changes", menu: true, navigate() {} }, "What changed"));
  assert.match(link, /href="\/2\/91\?view=changes"[^>]*role="menuitem"[^>]*tabindex="-1"/);
  const outside = renderToStaticMarkup(createElement(Follow, { to: "/", navigate() {} }, "Dashboard"));
  assert.doesNotMatch(outside, /role="menuitem"|tabindex/);

  const calls = [];
  const page = { activeElement: null };
  const item = (name, isLink) => ({ matches: selector => isLink && selector === "a[href]",
    focus() { page.activeElement = this; calls.push(name); }, click() { calls.push(`activate ${name}`); } });
  const items = [item("first", true), item("last", false)];
  const panel = { ownerDocument: page, querySelectorAll: () => items };
  const opener = { focus: () => calls.push("opener") };
  const dismiss = () => { calls.push("dismiss"); opener.focus(); };
  const key = (value, focused, options = {}) => {
    page.activeElement = focused;
    const event = { key: value, nativeEvent: { isComposing: false }, defaultPrevented: false,
      preventDefault() { this.defaultPrevented = true; }, stopPropagation() { this.stopped = true; }, ...options };
    handleActionMenuKey(event, panel, dismiss);
    return event;
  };
  assert.equal(key("ArrowDown", items[1]).defaultPrevented, true);
  assert.equal(key(" ", items[0]).defaultPrevented, true);
  assert.equal(key(" ", items[1]).defaultPrevented, false);
  assert.equal(key("Enter", items[1]).defaultPrevented, false);
  assert.equal(key("Tab", items[0]).defaultPrevented, false);
  const root = { contains: target => target === opener || items.includes(target) };
  const blur = target => handleActionMenuBlur({ currentTarget: root, relatedTarget: target }, () => calls.push("close without moving focus"));
  blur(items[1]);
  blur({});
  blur(null);
  assert.equal(key("Tab", items[1], { shiftKey: true }).defaultPrevented, true);
  assert.equal(key("Escape", items[0]).stopped, true);
  assert.equal(key("ArrowDown", items[0], { altKey: true }).defaultPrevented, false);
  assert.deepEqual(calls, ["first", "activate first", "close without moving focus", "close without moving focus",
    "dismiss", "opener", "dismiss", "opener"]);
});

test("Viewer touch layout uses one pane and bounded bottom sheets on narrow and short landscape screens", () => {
  const css = readFileSync(path.join(__dirname, "../../app.css"), "utf8");
  const start = css.match(/@media \(max-width: 48rem\),\s*\(orientation: landscape\) and \(max-height: 30rem\) and \(pointer: coarse\)\s*\{/);
  assert.ok(start, "the phone styles apply on narrow screens and short touch landscape screens");
  const phone = css.slice(start.index, css.indexOf("@media (prefers-reduced-motion", start.index));
  assert.match(phone, /\.viewer-layout \{ grid-template-columns: minmax\(0, 1fr\)/);
  assert.match(phone, /\[data-context="true"\] > \.conversation \{ display: none/);
  assert.match(phone, /\.viewer-shell \.pane-resize \{ display: none/);
  assert.match(phone, /\.viewer-shell \.conversation-toolbar \.compact-back \{ display: inline-flex/);
  assert.match(phone, /\.context-back[^}]+min-width: 44px; min-height: 44px/);
  assert.match(phone, /:is\(\.chat-calendar, \.chat-export-dialog, \.media-lightbox\) \{[^}]+max-height:[^}]+100dvh[^}]+margin: auto 0 0/);
  assert.match(phone, /\.action-menu-backdrop \{[^}]+position: fixed; inset: 0/);
  assert.match(phone, /\.archive \.action-menu-panel \{[^}]+inset: auto 0 0;[^}]+max-height:[^}]+100dvh[^}]+overflow: auto/);
  assert.match(phone, /env\(safe-area-inset-bottom\)/);
});

test("The empty chat list exposes scoped discovery to administrators", async () => {
  const { EmptyChatList, ViewerAccess } = await logic;
  const empty = (role, folder) => renderToStaticMarkup(createElement(ViewerAccess.Provider, { value: role },
    createElement(EmptyChatList, { account: 7, folder, navigate() {} })));
  assert.match(empty("administrator", null), /href="\/configuration\/capture-policy\?account=7"[^>]*>Discover chats/);
  assert.doesNotMatch(empty("reader", null), /Discover chats|configuration/);
  assert.match(empty("reader", null), /No chats are available/);
  assert.doesNotMatch(empty("administrator", "archived"), /Discover chats/);
  assert.doesNotMatch(empty("administrator", 4), /Discover chats/);
});

test("Roster navigation labels captured folder counts and keeps Archived chats separate", async () => {
  const { ChatFolderTabs, ArchivedChatsEntry } = await logic;
  const groups = { archived_count: 2, folders: [{ id: 8, name: "Proofs", emoji: "🖨", chat_count: 1 }] };
  const options = { account: 2, groups, navigate() {}, returnTo() {} };
  const tabs = renderToStaticMarkup(createElement(ChatFolderTabs, { ...options, folder: 8 }));
  assert.ok(tabs.indexOf("All chats") < tabs.indexOf("Proofs"));
  assert.match(tabs, /href="\/2\?folder=8"[^>]*aria-current="page"/);
  assert.match(tabs, /Proofs<span[^>]*> 1<span class="visually-hidden"> chat<\/span>/);
  assert.equal(renderToStaticMarkup(createElement(ChatFolderTabs, { ...options, folder: null,
    groups: { archived_count: 0, folders: [] } })), "");
  const archived = renderToStaticMarkup(createElement(ChatFolderTabs, { ...options, folder: "archived" }));
  assert.match(archived, /href="\/2"[^>]*>‹ All chats/);
  assert.match(archived, /2 chats/);
  assert.doesNotMatch(archived, /Proofs|Telegram folders/);
  assert.doesNotMatch(renderToStaticMarkup(createElement(ChatFolderTabs, { ...options, folder: "archived", groups: null })), /0 chats/);
  assert.equal(renderToStaticMarkup(createElement(ArchivedChatsEntry, { account: 2, count: 0, navigate() {} })), "");
  assert.match(renderToStaticMarkup(createElement(ArchivedChatsEntry, { account: 2, count: 2, navigate() {} })),
    /href="\/2\?folder=archived"[^>]*data-route-focus="archived-chats"/);
});

test("Captured tags link to internal scoped search and preserve malformed entity text", async () => {
  const { RichText, tagSearchPath } = await logic;
  const render = (text, kind) => renderToStaticMarkup(createElement(RichText, { text,
    entities: [{ kind, offset: 0, length: text.length, value: null }],
    tagLink: { path: token => tagSearchPath("/2/91", { token, scope: "chat" }), navigate: () => {} } }));
  assert.match(render("#Proof_Set", "hashtag"), /href="\/2\/91\?search=chat&amp;tag=%23Proof_Set"/);
  assert.match(render("$USD", "cashtag"), /href="\/2\/91\?search=chat&amp;tag=%24USD"/);
  assert.doesNotMatch(render("#<img src=x>", "hashtag"), /<a |<img/);
});

test("Polls and special attachment cards show captured values with no remote controls", async () => {
  const { observedVoteShare, MessageCard } = await logic;
  assert.equal(observedVoteShare(2, 3), 67);
  assert.equal(observedVoteShare(null, 3), null);
  const draw = detail => renderToStaticMarkup(createElement(MessageCard, { account: 3, media: [], ready: true, detail }));
  const poll = draw({ kind: "poll", question: "Which proof?", closed: true, quiz: true,
    choices: [{ key: "a", text: "Blue" }], results: { total: 3, votes: [{ key: "a", count: 2, correct: true }] } });
  assert.match(poll, /<progress value="67"/);
  assert.match(poll, /3 voters · Closed/);
  assert.doesNotMatch(poll, /<button|<input/);
  for (const [media, label] of [["dice", "Dice"], ["invoice", "Invoice"], ["story", "Story"], ["giveaway", "Giveaway"],
    ["giveaway_results", "Giveaway results"], ["game", "Game"], ["unknown", "Unsupported attachment"]]) {
    assert.match(draw({ kind: "special", media, title: "<script>", amount: null, description: null, unit: null, ends_at: null }),
      new RegExp(`aria-label="${label}"`));
    assert.doesNotMatch(draw({ kind: "special", media, title: "<script>", amount: null, description: null, unit: null, ends_at: null }), /<script>|<a /);
  }
});

test("Link preview HTML uses only an authorized archive image and escapes stored text", async () => {
  const { MessageCard } = await logic;
  const detail = { kind: "web_preview", site: "Example", title: "<img src=https://remote.test/unsafe>", description: "Proof",
    url: "https://example.test/story", image_position: 1 };
  const draw = (ready, state = "available") => renderToStaticMarkup(createElement(MessageCard, { account: 5, ready, detail, changed: true,
    observed: 1_700_000_000, media: [
      { id: 42, position: 1, preview: "image/jpeg", state },
      { id: 43, position: 2, preview: "image/png", state: "available" },
    ] }));
  assert.match(draw(true), /src="\/api\/v1\/accounts\/5\/media\/42\?preview=1"/);
  assert.doesNotMatch(draw(true), /accounts\/5\/media\/43/);
  assert.match(draw(true), /Preview change observed/);
  assert.doesNotMatch(draw(true), /<img src="?https:\/\/remote.test/);
  assert.match(draw(false), /Preview image unavailable/);
  assert.doesNotMatch(draw(false), /<img/);
  assert.match(draw(true, "repair"), /Preview image unavailable/);
  assert.doesNotMatch(draw(true, "repair"), /<img/);
});

test("A copied message link uses the signed-in issue and resolve endpoints and has a selectable clipboard fallback", async t => {
  const { archivedMessageLink, readRoute, copyArchiveLink, issueArchivedMessageLink, resolveArchivedMessageLink } = await logic;
  const origin = "http://synthetic.localhost:41327";
  const opaque = "492f36ea98114e70ad08db185da69df0";
  const target = { account: 2, chat: 91, message: 17, topic: 71 };
  const fetch = t.mock.method(globalThis, "fetch", async (_url, options) =>
    Response.json(options.method === "POST" ? { handle: opaque } : target));
  const signal = new AbortController().signal;
  const { handle } = await issueArchivedMessageLink("synthetic", target, target.message, signal);
  const link = archivedMessageLink(origin, handle);
  assert.equal(link, origin + "/message-links/" + opaque);
  assert.deepEqual(readRoute(new URL(link).pathname), { kind: "message-link", handle: opaque });
  assert.deepEqual(await resolveArchivedMessageLink("synthetic", handle, signal), target);
  assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [
    "/api/v1/reader/accounts/2/chats/91/messages/17/link", "/api/v1/reader/message-links/" + opaque,
  ]);
  assert.ok(fetch.mock.calls.every(call => call.arguments[1].headers.Authorization === "Bearer synthetic"));
  const blocked = await copyArchiveLink(link, { async writeText() { throw new Error("denied"); } });
  assert.deepEqual(blocked, { kind: "select", link });
  let copied;
  assert.deepEqual(await copyArchiveLink(link, { async writeText(text) { copied = text; } }), { kind: "copied" });
  assert.equal(copied, link);
});

test("Pane resize preserves reading space, clips the requested size, and remembers widths", async () => {
  const { fitPanes, paneLimits, keyboardPaneWidth, readPaneWidths, savePaneWidths } = await logic;
  const preferred = { chats: 960, details: 640 };
  assert.deepEqual(fitPanes(preferred, 1920, true), { chats: 960, details: 600 });
  assert.deepEqual(fitPanes(preferred, 1200, true), { chats: 580, details: 260 });
  assert.equal(fitPanes(preferred, 1200, false).chats, 840);
  const limits = paneLimits("chats", 1200, 380);
  assert.equal(keyboardPaneWidth("chats", "ArrowRight", 388, limits), 404);
  assert.equal(keyboardPaneWidth("chats", "ArrowRight", 450, limits), 460);
  assert.equal(keyboardPaneWidth("details", "ArrowRight", 384, { min: 260, max: 480 }), 368);

  let value;
  const storage = () => ({ getItem: () => value ?? null, setItem: (_key, item) => { value = item; } });
  savePaneWidths(storage, { chats: 512, details: 320 });
  assert.deepEqual(readPaneWidths(storage), { chats: 512, details: 320 });
  assert.deepEqual(readPaneWidths(() => ({ getItem: () => "broken" })), { chats: 388, details: 384 });
});

test("The display zone and sender runs respect midnight, DST, identity and the 15-minute gap", async t => {
  const { makeDisplayTime, sameSenderRun } = await logic;
  const ny = makeDisplayTime("America/New_York");
  const seconds = time => Date.parse(time) / 1000;
  const before = seconds("2025-03-09T04:59:00Z");
  const midnight = seconds("2025-03-09T05:00:00Z");
  assert.equal(ny.day(before), "2025-03-08");
  assert.equal(ny.day(midnight), "2025-03-09");
  const spring = seconds("2025-03-09T06:59:00Z");
  assert.match(ny.dateTime(spring), /1:59 AM/);
  assert.match(ny.dateTime(spring + 60), /3:00 AM/);
  const message = { sent_at: before, anchor: { chat: 91 }, sender_key: "1:42", outgoing: false, deleted: false };
  assert.equal(sameSenderRun(message, { ...message, sent_at: midnight }, ny.day), false);
  const first = { ...message, sent_at: midnight };
  assert.equal(sameSenderRun(first, { ...first, sent_at: midnight + 900 }, ny.day), true);
  assert.equal(sameSenderRun(first, { ...first, sent_at: midnight + 901 }, ny.day), false);
  assert.equal(sameSenderRun(first, { ...first, sender_key: "1:43" }, ny.day), false);
  assert.equal(sameSenderRun(first, { ...first, deleted: true }, ny.day), false);
  const warning = t.mock.method(console, "warn", () => {});
  const fallback = makeDisplayTime("Synthetic/Private-Value");
  assert.equal(fallback.zone, "UTC");
  assert.equal(fallback.day(before), "2025-03-09");
  assert.deepEqual(warning.mock.calls.map(call => call.arguments), [["TeleVault Viewer time zone is invalid. Using UTC."]]);
});

test("Rich text keeps nested ranges, omits malformed ranges, and only makes permitted URLs clickable", async () => {
  const { textSpans, safeTextLink } = await logic;
  const text = "🎨 archive";
  const spans = textSpans(text, [
    { kind: "bold", offset: 0, length: 7, value: null },
    { kind: "italic", offset: 3, length: 2, value: null },
    { kind: "spoiler", offset: 5, length: 4, value: null },
    { kind: "code", offset: 1, length: 4, value: null },
    { kind: "underline", offset: -2, length: 3, value: null },
  ]);
  assert.deepEqual(spans.map(node => [node.entity.kind, node.children.map(child => child.entity.kind)]), [["bold", ["italic"]]]);
  assert.equal(safeTextLink({ kind: "url" }, "example.test/media"), "https://example.test/media");
  assert.equal(safeTextLink({ kind: "email" }, "studio@example.test"), "mailto:studio@example.test");
  assert.equal(safeTextLink({ kind: "text_url", value: "javascript:alert(1)" }, "click"), null);
  assert.equal(safeTextLink({ kind: "text_url", value: "https://example.test@invalid.test/" }, "click"), null);
});

test("A crossing or linked spoiler stays out of the rendered text until the reader reveals it", async () => {
  const { RichText, RevisionComparison } = await logic;
  const text = "Before secret-proof after";
  const entities = [
    { kind: "bold", offset: 0, length: 12 },
    { kind: "spoiler", offset: 7, length: 12 },
    { kind: "text_url", offset: 0, length: text.length, value: "https://example.test/hidden-target" },
  ];
  const markup = renderToStaticMarkup(createElement(RichText, { text, entities }));
  assert.match(markup, /<strong>Before <\/strong>/);
  assert.match(markup, /aria-label="Reveal spoiler">Spoiler<\/button>/);
  assert.match(markup, / after/);
  assert.doesNotMatch(markup, /secret-proof|hidden-target/);
  const original = { id: 10, text, entities, seen_at: 1700000000, media: [] };
  const later = { ...original, id: 11, text: "New caption", entities: [] };
  const comparison = renderToStaticMarkup(createElement(RevisionComparison, { earlier: original, later, account: 2, mediaReady: false }));
  assert.doesNotMatch(comparison, /secret-proof|hidden-target/);
});

test("An edit marker names its source time and requests the preceding text from the same captured message", async t => {
  const { EditMarker, loadPreviousEdit } = await logic;
  const anchor = { chat: 91, message: 17 };
  const row = { anchor, observation: 310, edited_at: 1700000100, revisions: 2 };
  const markup = renderToStaticMarkup(createElement(EditMarker, { grant: "synthetic", account: 2, row, lock() {}, history() {} }));
  assert.match(markup, /aria-label="Edited [^"]+\. 2 captured observations\. Open history\."/);
  assert.doesNotMatch(markup, /role="tooltip"/);
  const earlier = { text: "Earlier synthetic proof", observed_at: 1700000000 };
  const request = t.mock.method(globalThis, "fetch", async () => Response.json({ previous: earlier }));
  const signal = new AbortController().signal;
  assert.deepEqual(await loadPreviousEdit("synthetic", 2, anchor, row.observation, signal), { previous: earlier });
  assert.equal(request.mock.calls[0].arguments[0], "/api/v1/reader/accounts/2/chats/91/messages/17/previous-edit?current=310");
});

test("Editing one of two repeated words marks exactly one removal and keeps the original spacing", async () => {
  const { compareRevisionText } = await logic;
  const { earlier: parts } = compareRevisionText("Proof   proof proof ready", "Proof proof ready");
  assert.equal(parts.map(part => part.text).join(""), "Proof   proof proof ready");
  assert.deepEqual(parts.filter(part => part.changed && part.text.trim()).map(part => part.text), ["proof"]);
  const { earlier: moved } = compareRevisionText("one two one", "two one one");
  assert.deepEqual(moved.filter(part => part.changed && part.text.trim()).map(part => part.text), ["one"]);
});

test("Long captured text compares bounded regions and preserves both original versions", async () => {
  const { compareRevisionText, RevisionComparison } = await logic;
  const original = Array.from({ length: 600 }, (_, index) => `old-${index}`).join(" ");
  const replacement = Array.from({ length: 600 }, (_, index) => `new-${index}`).join(" ");
  const earlier = `Start ${original} End`;
  const later = `Start ${replacement} End`;
  const diff = compareRevisionText(earlier, later);
  assert.equal(diff.exact, false);
  assert.equal(diff.earlier.map(part => part.text).join(""), earlier);
  assert.equal(diff.later.map(part => part.text).join(""), later);
  assert.equal(diff.earlier[0].changed, false);
  assert.equal(diff.later.at(-1).changed, false);
  const revision = { id: 10, text: earlier, seen_at: 1700000000, media: [] };
  const markup = renderToStaticMarkup(createElement(RevisionComparison, {
    earlier: revision, later: { ...revision, id: 11, text: later }, account: 2, mediaReady: false,
  }));
  assert.match(markup, /Earlier text in changed region/);
  assert.match(markup, /<mark>old-0 /);
  assert.doesNotMatch(markup, /<del>|<ins>/);
});

test("Round video releases playback out of view and restarts muted, with a fresh reduced-motion choice", async () => {
  const { initialInlineMotion, updateInlineMotion, inlineMediaShouldPlay, releaseInlineVideo } = await logic;
  let state = initialInlineMotion;
  assert.equal(inlineMediaShouldPlay(true, false, state), false);
  state = updateInlineMotion(state, { kind: "visibility", visible: true });
  assert.equal(inlineMediaShouldPlay(true, false, state), true);
  assert.equal(state.muted, true);
  state = updateInlineMotion(state, { kind: "mute", muted: false });
  assert.equal(state.muted, false);
  state = updateInlineMotion(state, { kind: "play" });
  assert.equal(inlineMediaShouldPlay(true, true, state), true);
  state = updateInlineMotion(state, { kind: "visibility", visible: false });
  assert.equal(inlineMediaShouldPlay(true, false, state), false);
  state = updateInlineMotion(state, { kind: "visibility", visible: true });
  assert.equal(state.muted, true);
  assert.equal(inlineMediaShouldPlay(true, true, state), false);

  const calls = [];
  releaseInlineVideo({ pause: () => calls.push("pause"), removeAttribute: name => calls.push(name), load: () => calls.push("load") });
  assert.deepEqual(calls, ["pause", "src", "load"]);
});

test("Unavailable media explains its reason without offering a download", async () => {
  const { MediaList } = await logic;
  const base = { id: 17, name: "Synthetic photograph", kind: "photo", preview: "image/png", length: 128, width: 640, height: 480 };
  const view = (state, condition = null, ready = true) =>
    renderToStaticMarkup(createElement(MediaList, { account: 2, ready, inline: true, items: [{ ...base, state, condition }] }));
  const reasons = [
    ["filtered", null, "Downloads excluded by chat selection"],
    ["paused", null, "Paused"],
    ["retry_scheduled", null, "Download retry scheduled"],
    ["failed", null, "Download failed"],
    ["repair", "original_missing", "Original missing from the archive volume"],
    ["waiting", "storage_missing", "Archive volume unavailable"],
    ["unavailable", null, "Original was not captured"],
    ["unavailable", "source_size_limit", "Exceeds the Telegram web-file size limit"],
  ];
  for (const [state, condition, reason] of reasons) {
    const html = view(state, condition);
    assert.ok(html.includes(reason), state);
    assert.match(html, /Photo · /);
    assert.match(html, /aspect-ratio:1\.333/);
    assert.match(html, /128 bytes/);
    assert.doesNotMatch(html, /Save original|<img/);
  }
  const unavailable = view("available", null, false);
  assert.match(unavailable, /Preview and download unavailable in this tab/);
  assert.doesNotMatch(unavailable, /Save original/);
});

test("A round-video gallery tile opens its source and only offers original bytes when ready", async () => {
  const { MediaList } = await logic;
  const props = { account: 2, inline: true, gallery: true, openRoundVideo() {},
    items: [{ id: 51, kind: "round_video", name: "Proof clip", state: "available", preview: "video/mp4" }] };
  const ready = renderToStaticMarkup(createElement(MediaList, { ...props, ready: true }));
  assert.match(ready, /<button[^>]*data-route-focus="gallery-message-51"[^>]*aria-label="Show Proof clip in chat"/);
  assert.match(ready, /Save original/);
  assert.doesNotMatch(ready, /Open full preview|Preview original/);
  const restricted = renderToStaticMarkup(createElement(MediaList, { ...props, ready: false }));
  assert.match(restricted, /Show Proof clip in chat/);
  assert.doesNotMatch(restricted, /Save original|<video|<img/);
  const inline = renderToStaticMarkup(createElement(MediaList, { ...props, gallery: false, ready: false,
    items: [...props.items, { id: 52, kind: "photo", state: "pending", width: 1600, height: 400 }] }));
  assert.match(inline, /class="inline-media media-placeholder" data-round="true" style="aspect-ratio:1"/);
  assert.match(inline, /class="inline-media media-placeholder" data-round="false" style="aspect-ratio:4"/);
});

test("Album grouping keeps deleted members and scoped identities, and media reserves panorama space", async () => {
  const { groupAlbums, previewSize } = await logic;
  const asset = (chat, message, deleted = false) => ({ anchor: { chat, message }, album: "9223372036854775807", deleted });
  const rows = [asset(91, 17), asset(91, 18, true), asset(92, 17)];
  assert.deepEqual(groupAlbums(rows), [{ start: 0, rows: rows.slice(0, 2) }, { start: 2, rows: rows.slice(2) }]);
  assert.deepEqual(previewSize(480, 120), { ratio: 4, width: 480, height: 120 });
  assert.equal(previewSize(null, undefined).ratio, 4 / 3);
});
