const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");

const contract = build({
  stdin: { contents: 'export * from "./reader-route"; export * from "./reader-history";', resolveDir: path.join(__dirname, "../..") },
  bundle: true, format: "esm", platform: "node", write: false,
}).then(result => import(`data:text/javascript;base64,${Buffer.from(result.outputFiles[0].contents).toString("base64")}`));

function memoryHistory() {
  const entries = [{ url: "/", state: null }];
  let position = 0;
  const location = new URL("http://synthetic.localhost/");
  return {
    location,
    history: {
      get state() { return entries[position].state; },
      replaceState(state, _title, url = entries[position].url) {
        entries[position] = { url, state };
        location.href = new URL(url, location.origin);
      },
      pushState(state, _title, url) {
        entries.splice(++position, entries.length, { url, state });
        location.href = new URL(url, location.origin);
      },
    },
    move(delta) {
      position += delta;
      location.href = new URL(entries[position].url, location.origin);
    },
  };
}

test("Archive original links require a message handle and the exact observation and media revision", async () => {
  const { readRoute } = await contract;
  const handle = "492f36ea98114e70ad08db185da69df0";
  const path = "/message-links/" + handle;
  assert.deepEqual(readRoute(path, "?history=401&original=52"),
    { kind: "message-link", handle, selection: { kind: "original", observation: 401, media: 52 } });
  assert.deepEqual(readRoute(path, "?history=401"),
    { kind: "message-link", handle, selection: { kind: "observation", observation: 401 } });
  assert.deepEqual(readRoute(path, "?original=52"), { kind: "missing" });
  assert.deepEqual(readRoute(path, "?history=401&original=0"), { kind: "missing" });
  assert.deepEqual(readRoute(path, "?history=401&original=9007199254740992"), { kind: "missing" });
});

test("Account and chat change feeds and historical observations round-trip through navigation", async () => {
  const { changeFeedPath, observationPath, readRoute, readerNavigation } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  assert.equal(routes.open(changeFeedPath(2)).changes, true);
  const chat = routes.open(changeFeedPath(2, 91, "archived"));
  assert.equal(chat.chat, 91);
  assert.equal(chat.folder, "archived");
  assert.equal(chat.changes, true);
  const selected = routes.open(observationPath(2, 91, 17, 401, "archived"));
  assert.equal(selected.observation, 401);
  assert.deepEqual(selected.target, { kind: "messages", id: 17 });
  assert.equal(selected.changes, undefined);
  assert.deepEqual(selected, readRoute(browser.location.pathname, browser.location.search));
  browser.move(-1);
  assert.deepEqual(routes.current(), chat);
  browser.move(-1);
  assert.equal(routes.current().chat, null);
  browser.move(1);
  assert.deepEqual(routes.current(), chat);
  browser.move(1);
  assert.deepEqual(routes.current(), selected);
});

test("A shared-media deep link reopens the scoped gallery when Back returns from its source message", async () => {
  const { sharedMediaPath, messageInTopic, recordingPath, viewerMessagePath, viewerPath, readerNavigation, readRoute } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const original = messageInTopic(viewerPath(2, 91, { kind: "messages", id: 17 }, "archived"), 71);
  const galleryUrl = sharedMediaPath(original);
  const gallery = routes.open(galleryUrl);
  assert.equal(gallery.gallery, true);
  assert.equal(gallery.account, 2);
  assert.equal(gallery.topic, 71);
  assert.equal(readRoute("/2", "?view=media").gallery, undefined);
  const source = routes.open(viewerPath(2, 92, { kind: "messages", id: 16 }, "archived"));
  assert.equal(source.gallery, undefined);
  browser.move(-1);
  assert.deepEqual(routes.current(), gallery);
  browser.move(1);
  assert.deepEqual(routes.current(), source);

  const general = { chat: 91, message: 18 };
  const wholeGallery = routes.open(sharedMediaPath(viewerPath(2, general.chat, undefined, "archived")));
  const inTopic = routes.open(viewerMessagePath(2, general, "archived", 1));
  assert.deepEqual(inTopic.target, { kind: "messages", id: 18 });
  assert.equal(inTopic.topic, 1);
  assert.equal(inTopic.folder, "archived");
  browser.move(-1);
  assert.deepEqual(routes.current(), wholeGallery);
  browser.move(1);
  assert.deepEqual(routes.current(), inTopic);
  browser.move(-1);
  const recording = routes.open(messageInTopic(recordingPath(2, general.chat, general.message, 42, "archived"), 1));
  assert.deepEqual(recording, { ...inTopic, recording: 42 });
  browser.move(-1);
  assert.deepEqual(routes.current(), wholeGallery);
  browser.move(1);
  assert.deepEqual(routes.current(), recording);
});

test("A copied message link resolves in the same history entry and keeps later navigation reversible", async () => {
  const { archivedMessageLink, viewerMessagePath, readerNavigation } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const handle = "492f36ea98114e70ad08db185da69df0";
  const link = archivedMessageLink(browser.location.origin, handle);
  assert.equal(link, `http://synthetic.localhost/message-links/${handle}`);
  assert.deepEqual(routes.open(link, { teleVaultEntry: "entry-copy" }), { kind: "message-link", handle });
  const path = viewerMessagePath(2, { chat: 91, message: 19 }, null, 71);
  const resolved = routes.replace(path, browser.history.state);
  assert.deepEqual(resolved.target, { kind: "messages", id: 19 });
  assert.equal(resolved.topic, 71);
  assert.deepEqual(browser.history.state, { teleVaultEntry: "entry-copy" });
  browser.move(-1);
  assert.equal(routes.current().kind, "dashboard");
  browser.move(1);
  assert.deepEqual(routes.current(), resolved);
});

test("Following a forum pin restores the prior reading position and pin opener on Back", async () => {
  const { viewerPath, viewerMessagePath, readerEntries, readerNavigation } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  let entry = 0;
  const positions = readerEntries(browser.history, () => String(++entry));
  positions.attach(browser.history.state);
  const topic = viewerPath(2, 91, { kind: "topics", id: 71 }, "archived");
  const origin = routes.open(topic, positions.next("/"));
  const reading = { focus: "all-pins", anchor: { chat: 91, message: 210, offset: 16 } };
  positions.remember(reading);
  const pinPath = viewerMessagePath(2, { chat: 91, message: 19 }, "archived", 71);
  const pin = routes.open(pinPath, positions.next(topic));
  assert.deepEqual(pin.target, { kind: "messages", id: 19 });
  assert.equal(pin.topic, 71);
  browser.move(-1);
  assert.deepEqual(routes.current(), origin);
  assert.deepEqual(positions.attach(browser.history.state), reading);
  browser.move(1);
  assert.deepEqual(routes.current(), pin);
});

test("A changed-message filter preserves its message, folder, topic and observation on Back and Forward", async () => {
  const { changedMessagesPath, messageInTopic, observationPath, readerNavigation } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const back = messageInTopic(observationPath(2, 91, 17, 401, "archived"), 71);
  const original = routes.open(back);
  const filter = routes.open(changedMessagesPath(back, "deleted"));
  assert.deepEqual(filter, { ...original, filter: "deleted" });
  browser.move(-1);
  assert.deepEqual(routes.current(), original);
  browser.move(1);
  assert.deepEqual(routes.current(), filter);
  assert.deepEqual(routes.open(back), original);
});

test("After a fresh sign-in, older browser entries cannot acquire a newer route's position", async () => {
  const { readerEntries, readerNavigation } = await contract;
  const browser = memoryHistory();
  let serial = 0;
  const allocate = () => `entry-${++serial}`;
  const navigation = readerNavigation(browser.location, browser.history);
  let entries = readerEntries(browser.history, allocate);
  entries.attach(browser.history.state);
  navigation.open("/2", entries.next());
  const beforeLock = browser.history.state;
  navigation.open("/2/91/messages/17?topic=71", entries.next());
  const direct = browser.history.state;

  entries = readerEntries(browser.history, allocate);
  assert.equal(entries.attach(browser.history.state), undefined);
  assert.deepEqual(browser.history.state, direct);
  assert.deepEqual(navigation.current().target, { kind: "messages", id: 17 });
  assert.equal(navigation.current().topic, 71);
  navigation.open("/2/92", entries.next());
  entries.remember({ focus: "chat-92", offset: 180 });
  assert.deepEqual(Object.keys(browser.history.state), ["teleVaultEntry"]);

  browser.move(-1);
  assert.equal(entries.attach(browser.history.state), undefined);
  browser.move(-1);
  assert.deepEqual(browser.history.state, beforeLock);
  assert.equal(entries.attach(browser.history.state), undefined);
  assert.equal(navigation.current().chat, null);
  browser.move(1);
  entries.attach(browser.history.state);
  browser.move(1);
  assert.deepEqual(entries.attach(browser.history.state), { focus: "chat-92", offset: 180 });
  assert.equal(navigation.current().chat, 92);
});

test("Route focus reaches a delayed visible trigger while respecting intervening user focus", async () => {
  const { restoreReaderFocus } = await contract;
  const body = {};
  const view = { body, activeElement: body };
  const element = (key, hidden = false) => ({ dataset: { routeFocus: key },
    getClientRects: () => [{}],
    closest: () => hidden ? {} : null, focus: () => { view.activeElement = elementByKey.get(key); } });
  const heading = element("heading");
  const hiddenHeading = element("hidden", true);
  const preferred = element("chat-91");
  const elementByKey = new Map([["heading", heading], ["hidden", hiddenHeading], ["chat-91", preferred]]);
  let visible = [];
  view.querySelectorAll = selector => selector === "[data-route-focus]" ? visible : [hiddenHeading, heading];
  let pending;
  const observe = callback => { pending = callback; return () => { pending = undefined; }; };

  const cleanup = restoreReaderFocus(view, "chat-91", observe);
  assert.equal(view.activeElement, heading);
  visible = [preferred];
  pending();
  assert.equal(view.activeElement, preferred);
  assert.equal(pending, undefined);
  cleanup();

  visible = [];
  restoreReaderFocus(view, "chat-91", observe);
  const user = {};
  view.activeElement = user;
  visible = [preferred];
  pending();
  assert.equal(view.activeElement, user);
  assert.equal(pending, undefined);
});

test("Back from a lightbox source route restores focus to the opener in the gallery", async () => {
  const { readerEntries, readerFocusKey, readerNavigation, restoreReaderFocus, sharedMediaPath, viewerPath } = await contract;
  const browser = memoryHistory();
  const navigation = readerNavigation(browser.location, browser.history);
  const entries = readerEntries(browser.history, (() => { let id = 0; return () => String(++id); })());
  const gallery = sharedMediaPath(viewerPath(2, 91));
  navigation.open(gallery, entries.next("/"));
  const modal = { dataset: { routeFocusSource: "gallery-preview-32" } };
  const insideModal = { dataset: {}, closest: selector => selector === "[data-route-focus-source]" ? modal : null };
  entries.remember({ focus: readerFocusKey(insideModal), through: 31 });

  navigation.open(viewerPath(2, 91, { kind: "messages", id: 17 }), entries.next(gallery));
  browser.move(-1);
  assert.equal(navigation.current().gallery, true);
  const position = entries.attach(browser.history.state);
  assert.deepEqual(position, { focus: "gallery-preview-32", through: 31 });
  const body = {};
  const page = { body, activeElement: body };
  const button = { dataset: { routeFocus: "gallery-preview-32" }, getClientRects: () => [{}],
    closest: () => null, focus: () => { page.activeElement = button; } };
  page.querySelectorAll = selector => selector === "[data-route-focus]" ? [button] : [];
  restoreReaderFocus(page, position.focus);
  assert.equal(page.activeElement, button);
});

test("Dashboard, viewer, chat and message resolve on Back, Forward and reload", async () => {
  const { readRoute, readerNavigation, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  assert.deepEqual(routes.current(), { kind: "dashboard", selected: null });
  assert.equal(routes.open(viewerPath(2)).account, 2);
  assert.equal(routes.open(viewerPath(2, 91)).chat, 91);
  const messagePath = viewerPath(2, 91, { kind: "messages", id: 17 });
  assert.equal(messagePath, "/2/91/messages/17");
  assert.deepEqual(routes.open(messagePath).target, { kind: "messages", id: 17 });
  assert.deepEqual(readRoute(messagePath), routes.current());
  browser.move(-1);
  assert.deepEqual(routes.current(), { kind: "viewer", account: 2, chat: 91, target: null, search: null, folder: null, filter: null, statistics: false });
  browser.move(-1);
  assert.equal(routes.current().chat, null);
  browser.move(-1);
  assert.equal(routes.current().kind, "dashboard");
  browser.move(1);
  assert.equal(routes.current().account, 2);
  browser.move(1);
  assert.equal(routes.current().chat, 91);
  browser.move(1);
  assert.deepEqual(routes.current().target, { kind: "messages", id: 17 });
});

test("Account work, configuration, topic and search retain their scope", async () => {
  const { readRoute } = await contract;
  assert.deepEqual(readRoute("/", "?account=2"), { kind: "dashboard", selected: 2 });
  assert.deepEqual(readRoute("/configuration/telegram-accounts"), { kind: "configuration", section: "telegram-accounts" });
  assert.deepEqual(readRoute("/2/91/topics/17", "?search=chat"),
    { kind: "viewer", account: 2, chat: 91, target: { kind: "topics", id: 17 }, search: "chat", folder: null, filter: null, statistics: false });
  assert.deepEqual(readRoute("/2/91", "?folder=archived"),
    { kind: "viewer", account: 2, chat: 91, target: null, search: null, folder: "archived", filter: null, statistics: false });
  assert.equal(readRoute("/2/91", "?show=edited").filter, "edited");
  assert.equal(readRoute("/2/91", "?show=deleted").filter, "deleted");
  assert.equal(readRoute("/2", "?view=statistics").statistics, true);
  assert.equal(readRoute("/2", "?folder=8").folder, 8);
  for (const invalid of ["/api/v1/reader/dashboard", "/2/0", "/2/91/17", "/2/91/messages", "/9007199254740993", "/2/91/messages/17/other"]) {
    assert.equal(readRoute(invalid).kind, "missing", invalid);
  }
});

test("Configuration routes round-trip without losing their selected account", async () => {
  const { configurationPath, readerNavigation, readRoute } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const account = { kind: "configuration", section: "telegram-accounts", account: 2 };
  const policy = { kind: "configuration", section: "capture-policy", account: 2 };
  const readers = { kind: "configuration", section: "local-readers" };
  assert.deepEqual(readRoute("/configuration/telegram-accounts", "?account=2"), account);
  assert.deepEqual(routes.open(configurationPath("telegram-accounts", 2)), account);
  assert.deepEqual(routes.open(configurationPath("capture-policy", 2)), policy);
  assert.deepEqual(readRoute(browser.location.pathname, browser.location.search), policy);
  browser.move(-1);
  assert.deepEqual(routes.current(), account);
  browser.move(1);
  assert.deepEqual(routes.current(), policy);
  assert.deepEqual(routes.open("/configuration/local-readers"), readers);
  assert.deepEqual(readRoute(browser.location.pathname, browser.location.search), readers);
  browser.move(-1);
  assert.deepEqual(routes.current(), policy);
  browser.move(1);
  assert.deepEqual(routes.current(), readers);
  assert.equal(readRoute("/configuration/capture-policy", "?account=0").kind, "missing");
});

test("Archived chats can return to the saved all-chats list and remain reachable with Forward", async () => {
  const { readerEntries, readerNavigation, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  let serial = 0;
  const entries = readerEntries(browser.history, () => `entry-${++serial}`);
  entries.attach(browser.history.state);
  const all = viewerPath(2);
  const original = routes.open(all, entries.next("/"));
  const position = { focus: "archived-chats", chats: 213, rosterDepth: 75 };
  entries.remember(position);
  const archived = routes.open(viewerPath(2, null, undefined, "archived"), entries.next(all));
  assert.equal(entries.canReturnTo(all), true);
  assert.equal(entries.canReturnTo(viewerPath(3)), false);
  browser.move(-1);
  assert.deepEqual(routes.current(), original);
  assert.deepEqual(entries.attach(browser.history.state), position);
  browser.move(1);
  assert.deepEqual(routes.current(), archived);
});

test("Forum search and message links preserve the topic and folder through Back and Forward", async () => {
  const { messageInTopic, readerEntries, readerNavigation, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const topicPath = viewerPath(2, 91, { kind: "topics", id: 71 }, 8);
  let serial = 0;
  const entries = readerEntries(browser.history, () => `entry-${++serial}`);
  entries.attach(browser.history.state);
  const allPath = viewerPath(2, 91, undefined, 8);
  const all = routes.open(allPath, entries.next("/"));
  const reading = { anchor: { chat: 91, message: 18, offset: 22 } };
  entries.remember(reading);

  const topic = routes.open(topicPath, entries.next(allPath));
  assert.equal(entries.canReturnTo(allPath), true);
  browser.move(-1);
  assert.deepEqual(routes.current(), all);
  assert.deepEqual(entries.attach(browser.history.state), reading);
  browser.move(1);
  assert.deepEqual(routes.current(), topic);
  entries.attach(browser.history.state);
  const search = routes.open(topicPath + "&search=chat");
  assert.deepEqual(topic.target, { kind: "topics", id: 71 });
  assert.equal(search.search, "chat");
  const message = routes.open(messageInTopic(viewerPath(2, 91, { kind: "messages", id: 17 }, 8), 71));
  assert.equal(message.topic, 71);
  assert.equal(message.folder, 8);
  browser.move(-1);
  assert.deepEqual(routes.current(), search);
  browser.move(-1);
  assert.deepEqual(routes.current(), topic);
  browser.move(1);
  assert.deepEqual(routes.current(), search);
  browser.move(1);
  assert.deepEqual(routes.current(), message);
});

test("Closing scoped search can return to the retained revision or recording and its opener", async () => {
  const { messageInTopic, observationPath, readerEntries, readerNavigation, recordingPath, viewerSearchPath } = await contract;
  for (const path of [observationPath(2, 91, 17, 401, "archived"), recordingPath(2, 91, 17, 801, "archived")]) {
    const browser = memoryHistory();
    const routes = readerNavigation(browser.location, browser.history);
    let serial = 0;
    const allocate = () => `entry-${++serial}`;
    const entries = readerEntries(browser.history, allocate);
    entries.attach(browser.history.state);
    const origin = messageInTopic(path, 71);
    const original = routes.open(origin, entries.next("/"));
    const position = { focus: "chat-search", anchor: { chat: 91, message: 17, offset: 30 } };
    entries.remember(position);
    const searchPath = viewerSearchPath(origin, "chat");
    const search = routes.open(searchPath, entries.next(origin));
    assert.deepEqual(search, { ...original, search: "chat" });
    assert.equal(entries.canReturnTo(origin), true);
    const reordered = new URL(origin, browser.location.origin);
    reordered.searchParams.sort();
    assert.equal(entries.canReturnTo(reordered.pathname + reordered.search), true);
    assert.equal(entries.canReturnTo("/2/92"), false);

    browser.move(-1);
    assert.deepEqual(routes.current(), original);
    assert.deepEqual(entries.attach(browser.history.state), position);
    browser.move(1);
    entries.attach(browser.history.state);
    assert.deepEqual(routes.current(), search);
    assert.equal(entries.canReturnTo(origin), true);

    const newSession = readerEntries(browser.history, allocate);
    newSession.attach(browser.history.state);
    assert.equal(newSession.canReturnTo(origin), false);
  }
});

test("A reply or forward uses the source topic and keeps the origin in browser history", async () => {
  const { readerEntries, readerNavigation, viewerMessagePath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  let serial = 0;
  const entries = readerEntries(browser.history, () => `entry-${++serial}`);
  entries.attach(browser.history.state);
  const origin = viewerMessagePath(2, { chat: 91, message: 23 }, 8, 72);
  const previous = routes.open(origin, entries.next("/"));
  const position = { focus: "reply-91:23", anchor: { chat: 91, message: 23, offset: 19 } };
  entries.remember(position);
  const reply = routes.open(viewerMessagePath(2, { chat: 91, message: 19 }, 8, 71), entries.next(origin));
  assert.equal(reply.topic, 71);
  assert.equal(reply.folder, 8);
  browser.move(-1);
  assert.deepEqual(routes.current(), previous);
  assert.deepEqual(entries.attach(browser.history.state), position);
  browser.move(1);
  assert.deepEqual(routes.current(), reply);
  const forwarded = routes.open(viewerMessagePath(2, { chat: 94, message: 18 }, 8, 1));
  assert.deepEqual({ account: forwarded.account, chat: forwarded.chat, topic: forwarded.topic, target: forwarded.target },
    { account: 2, chat: 94, topic: 1, target: { kind: "messages", id: 18 } });
  assert.equal(viewerMessagePath(2, { chat: 94, message: 18 }, null), "/2/94/messages/18");
});

test("Tag scopes and message results use reversible account routes", async () => {
  const { readRoute, readerNavigation, tagSearchPath, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const chat = viewerPath(2, 91, undefined, 8);
  routes.open(chat);
  const token = "$USD";
  for (const scope of ["chat", "mine", "all"]) {
    assert.deepEqual(routes.open(tagSearchPath(chat, { token, scope })).search, { token, scope });
  }
  routes.open(viewerPath(2, 92, { kind: "messages", id: 17 }, 8));
  browser.move(-1);
  assert.equal(routes.current().chat, 91);
  assert.deepEqual(routes.current().search, { token, scope: "all" });
  browser.move(1);
  assert.equal(routes.current().target.id, 17);
  assert.equal(readRoute("/2", "?search=chat&tag=%24USD").search, null);
  assert.equal(readRoute("/2/91", "?search=all&tag=%23Invalid%20OR%20*").search, null);
});

test("Recording links reopen the scoped message, recording revision, and folder", async () => {
  const { readRoute, readerNavigation, recordingPath, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  routes.open(viewerPath(2, 91, undefined, 8));
  const path = recordingPath(2, 91, 17, 801, 8);
  assert.equal(path, "/2/91/messages/17?folder=8&recording=801");
  const opened = routes.open(path);
  assert.equal(opened.account, 2);
  assert.equal(opened.chat, 91);
  assert.equal(opened.recording, 801);
  assert.equal(opened.folder, 8);
  assert.deepEqual(opened.target, { kind: "messages", id: 17 });
  browser.move(-1);
  assert.equal(routes.current().recording, undefined);
  browser.move(1);
  assert.deepEqual(routes.current(), opened);
  assert.equal(readRoute("/2/91/topics/17", "?recording=801").recording, undefined);
  assert.equal(readRoute("/2/91/messages/17", "?recording=NaN").recording, undefined);
});
