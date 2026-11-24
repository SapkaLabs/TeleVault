const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");

const contract = build({
  entryPoints: [path.join(__dirname, "../../reader-route.ts")],
  bundle: true, format: "esm", platform: "node", write: false,
}).then(result => import(`data:text/javascript;base64,${Buffer.from(result.outputFiles[0].contents).toString("base64")}`));

function memoryHistory() {
  const entries = ["/"];
  let position = 0;
  const location = new URL("http://synthetic.localhost/");
  return {
    location,
    history: {
      pushState(_state, _title, url) {
        entries.splice(++position, entries.length, url);
        location.href = new URL(url, location.origin);
      },
    },
    move(delta) {
      position += delta;
      location.href = new URL(entries[position], location.origin);
    },
  };
}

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

test("Forum search and message links preserve the topic and folder through Back and Forward", async () => {
  const { messageInTopic, readerNavigation, viewerPath } = await contract;
  const browser = memoryHistory();
  const routes = readerNavigation(browser.location, browser.history);
  const topicPath = viewerPath(2, 91, { kind: "topics", id: 71 }, 8);
  const topic = routes.open(topicPath);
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
