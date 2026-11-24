const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");

const logic = build({
  stdin: {
    contents: `
      export * from "./pane-widths";
      export * from "./display-time";
      export * from "./timeline-groups";
    `,
    resolveDir: path.join(__dirname, "../.."),
  },
  bundle: true, format: "cjs", platform: "node", external: ["react", "react/jsx-runtime"], write: false,
}).then(result => {
  const module = { exports: {} };
  new Function("require", "module", result.outputFiles[0].text)(require, module);
  return module.exports;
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

test("The display zone and sender runs respect midnight, DST, identity and the 15-minute gap", async () => {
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
});
