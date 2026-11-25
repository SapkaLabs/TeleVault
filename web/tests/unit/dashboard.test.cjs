const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");

const render = build({
  stdin: {
    contents: `
      import { createElement } from "react";
      import { renderToStaticMarkup } from "react-dom/server";
      import { Dashboard, WorkerResourceSample } from "./dashboard";
      export function dashboard(props) {
        return renderToStaticMarkup(createElement(Dashboard, {
          grant: {}, selected: null, sample: null, stale: false, error: "", navigate() {},
          lock() {}, retry() {}, mediaReady: false, ...props,
        }));
      }
      export function worker(props) {
        return renderToStaticMarkup(createElement(WorkerResourceSample, { navigate() {}, ...props }));
      }
    `,
    resolveDir: path.join(__dirname, "../.."),
  },
  bundle: true, format: "cjs", platform: "node", external: ["react", "react-dom/server", "react/jsx-runtime"], write: false,
}).then(result => {
  const exports = {};
  new Function("require", "module", result.outputFiles[0].text)(require, { set exports(value) { Object.assign(exports, value); } });
  return exports;
});

test("The dashboard has distinct loading, empty, stale and scoped populated states", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const loading = dashboard();
  assert.match(loading, /Loading account dashboard/);
  assert.doesNotMatch(loading, /No Telegram accounts/);

  const empty = dashboard({ sample: { sampled_at, accounts: [] } });
  assert.match(empty, /No Telegram accounts are available/);
  assert.doesNotMatch(empty, /Loading account dashboard|Add account/);

  const sample = {
    sampled_at,
    accounts: [
      { id: 1, name: "Studio", connection: "connected", capture: "receiving", selected_chats: 1, needs_attention: false, backfill_batches: null, last_capture_at: sampled_at },
      { id: 2, name: "Workshop", connection: "connected", capture: "paused", selected_chats: 0, needs_attention: true, backfill_batches: null, last_capture_at: null },
    ],
  };
  const stale = dashboard({ sample, stale: true });
  assert.match(stale, /Showing the last sample from/);
  assert.match(stale, /<dt>Accounts<\/dt><dd>2<\/dd>/);
  assert.match(stale, /<dt>Capturing<\/dt><dd>1<\/dd>/);
  assert.match(stale, /<dt>Paused<\/dt><dd>1<\/dd>/);
  assert.match(stale, /<dt>Needs attention<\/dt><dd>1<\/dd>/);
  assert.match(stale, /href="\/1"[^>]*>Open viewer/);
  assert.match(stale, /href="\/\?account=2"[^>]*>.*?Workshop/);
  assert.match(stale, /href="\/configuration\/telegram-accounts"[^>]*>Manage accounts/);
  assert.doesNotMatch(stale, /Add account/);
});

test("A stale Telegram capture check is separate from Paused and Off", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const account = { id: 1, name: "Studio", connection: "connected", capture: "stale", selected_chats: 1,
    needs_attention: true, backfill_batches: null, last_capture_at: null, last_capture_check_at: sampled_at };
  const inactive = { ...account, needs_attention: false, last_capture_check_at: null };
  const sample = { sampled_at, accounts: [account, { ...inactive, id: 2, name: "Workshop", capture: "paused" },
    { ...inactive, id: 3, name: "Print room", capture: "off" }] };
  const summary = dashboard({ sample });
  assert.match(summary, />Capture check stale</);
  assert.match(summary, />Paused</);
  assert.match(summary, />Off</);
  assert.match(summary, /<dt>Capturing<\/dt><dd>0<\/dd>/);
  assert.match(dashboard({ sample, selected: 1 }), /Last successful Telegram check/);
});

test("Shared worker metrics show separate owner storage totals and sample times", async () => {
  const { worker } = await render;
  const sample = { folder: "Synthetic archive", low_space: true, free_bytes: null,
    process_bytes: 32 * 2 ** 20, database_bytes: 128, verified_media_bytes: null,
    sampled_at: "2030-03-04T05:06:07Z", details_sampled_at: "2030-03-04T05:05:47Z" };
  const html = worker({ sample, stale: false, failed: false });
  assert.match(html, /Shared across accounts/);
  assert.match(html, /<dt>Process memory<\/dt><dd>32 MiB<\/dd>/);
  assert.match(html, /<dt>Free space on archive volume<\/dt><dd>Unknown<\/dd>/);
  assert.match(html, /<dt>Database and journal<\/dt><dd>128 B<\/dd>/);
  assert.match(html, /<dt>Verified media<\/dt><dd>Unknown<\/dd>/);
  assert.match(html, /Storage totals sampled/);
  assert.match(html, /href="\/configuration\/storage"[^>]*>Storage details/);

  const scoped = worker({ sample: { ...sample, folder: null }, stale: false, failed: true });
  assert.match(scoped, /Showing the resource sample from/);
  assert.doesNotMatch(scoped, /Database and journal|Verified media|Storage totals sampled|Storage details/);
  assert.match(worker({ sample: null, stale: false, failed: true }), /Resource sample unavailable/);
});
