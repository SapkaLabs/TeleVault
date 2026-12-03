const assert = require("node:assert/strict");
const path = require("node:path");
const { test } = require("node:test");
const { build } = require("esbuild");
const { JSDOM } = require("jsdom");
const { act } = require("react");

const render = build({
  stdin: {
    contents: `
      import { createElement } from "react";
      import { renderToStaticMarkup } from "react-dom/server";
      import { Dashboard, WorkerResourceSample } from "./dashboard";
      import { loadDashboard } from "./reader-api";
      import { loadArchiveWork, WorkJobProgress, workStatusLabel } from "./work";
      import { AccountCard } from "./telegram-settings";
      import { WorkspaceNavigation } from "./workspace-navigation";
      export { loadCatalog } from "./discovery";
      export { loadArchiveWork, workStatusLabel };
      export function navigation(props) {
        return renderToStaticMarkup(createElement(WorkspaceNavigation, { navigate() {}, ...props }));
      }
      export function readDashboard(grant) { return loadDashboard(grant); }
      export function settingsAccount(account) {
        return renderToStaticMarkup(createElement(AccountCard, {
          account, configured: true, now: 1_900_000_000, disabled: false, navigate() {},
        }));
      }
      export function progress(job) { return renderToStaticMarkup(createElement(WorkJobProgress, { job })); }
      export function dashboardElement({ sample, receivedAt = performance.now(), ...props } = {}) {
        return createElement(Dashboard, {
          grant: {}, selected: null, report: sample ? { sample, receivedAt } : null, stale: false, error: "", navigate() {},
          lock() {}, retry() {}, mediaReady: false, ...props,
        });
      }
      export function dashboard(props) { return renderToStaticMarkup(dashboardElement(props)); }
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

test("Live sync keeps its own color when media, retries and other capture work need attention", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const retryAt = "2030-03-04T05:10:07Z";
  const base = { id: 1, name: "Studio", connection: "connected", capture: "receiving", selected_chats: 1,
    needs_attention: false, backfill_batches: null, last_capture_at: sampled_at,
    media: { verified: 20, running: 0, queued: 0, source_unavailable: 2, attention: 0 } };
  const sample = { sampled_at, accounts: [{ ...base, needs_attention: true, capture_work_needs_review: true,
    media: { ...base.media, attention: 1 }, capture_retry: { scope: "original_transfer", at: retryAt } },
    { ...base, id: 2, name: "Gallery" }] };
  const { document } = new JSDOM(dashboard({ sample })).window;
  const [studio, gallery] = document.querySelectorAll(".accounts-panel tbody tr");
  const state = studio.querySelector('[data-label="Capture state"]');
  assert.equal(state.textContent, "Live sync");
  assert.equal(state.querySelector(".capture-status").dataset.tone, "receiving");
  const work = studio.querySelector('[data-label="Current work"]');
  assert.match(work.textContent, /1 media file needs review/);
  assert.match(work.textContent, /Capture work needs review/);
  assert.match(work.textContent, /Next original download retry/);
  assert.equal(work.querySelector("time").dateTime, retryAt);
  assert.equal(studio.querySelector('[data-route-focus="activity-1"]').textContent, "Activity");
  assert.match(gallery.textContent, /Watching for new messages/);
  assert.doesNotMatch(gallery.textContent, /needs review|retry/i);
  const stale = dashboard({ sample, stale: true });
  assert.match(stale, /data-tone="unknown"[^>]*>Last reported · Live sync/);
  assert.doesNotMatch(stale, /data-tone="receiving"/);
});

test("Backfill, capture recovery and a persisted media retry remain visible together", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const retry_at = "2030-03-04T05:10:07Z";
  const account = { id: 1, name: "Studio", connection: "connected", capture: "backfilling", selected_chats: 1,
    needs_attention: true, backfill_batches: 12, last_capture_at: sampled_at, capture_work_needs_review: true,
    media: { verified: 1, running: 0, queued: 1, attention: 2, source_unavailable: 3,
      activity: { phase: "retry_wait", received: 0, retry_at }, sampled_at } };
  function row(changes = {}, props = {}) {
    const { document } = new JSDOM(dashboard({ sample: { sampled_at, accounts: [{ ...account, ...changes }] }, ...props })).window;
    return document.querySelector(".accounts-panel tbody tr");
  }
  const work = item => item.querySelector('[data-label="Current work"]');
  const deadlines = item => [...work(item).querySelectorAll("time")].map(time => time.dateTime);
  const mediaOnly = row();
  assert.deepEqual(deadlines(mediaOnly), [retry_at]);
  for (const text of ["Importing message history", "12 backfill batches captured in this job", "2 media files need review", "Capture work needs review"]) {
    assert.ok(work(mediaOnly).textContent.includes(text), text);
  }
  assert.match(mediaOnly.querySelector('[data-label="Media downloaded"]').textContent, /3 unavailable/);
  const captureAt = "2030-03-04T05:12:07Z";
  assert.deepEqual(deadlines(row({ capture_retry: { scope: "connection", at: captureAt } })), [captureAt, retry_at]);
  assert.deepEqual(deadlines(row({ capture_retry: { scope: "original_transfer", at: captureAt } })), [captureAt, retry_at]);
  const sameMinute = work(row({ capture_retry: { scope: "original_transfer", at: "2030-03-04T05:10:20Z" } }));
  assert.match(sameMinute.textContent, /Next Telegram transfer retry/);
  assert.match(sameMinute.textContent, /Next queued download retry/);
  const displayed = [...sameMinute.querySelectorAll("time")].map(time => time.textContent);
  assert.match(displayed[0], /5:10:20/);
  assert.match(displayed[1], /5:10:07/);
  const sameInstant = "2030-03-04T05:10:07.000Z";
  assert.deepEqual(deadlines(row({ capture_retry: { scope: "original_transfer", at: sameInstant } })), [retry_at]);
  for (const reported of ["2030-03-04T05:10:06.425Z", "2030-03-04T05:10:06.0000001Z"]) {
    assert.deepEqual(deadlines(row({ capture_retry: { scope: "original_transfer", at: reported } })), [retry_at]);
    assert.deepEqual(deadlines(row({ capture_retry: { scope: "connection", at: reported } })), [reported, retry_at]);
  }
  const elapsed = work(row({ media: null, capture_retry: { scope: "connection", at: "2030-03-04T05:06:06Z" } }));
  assert.match(elapsed.textContent, /Awaiting connection retry · eligible since/);
  assert.doesNotMatch(elapsed.textContent, /Next connection retry/);
  const staleCapture = work(row({ capture: "stale", backfill_batches: 1 })).textContent;
  assert.match(staleCapture, /No recent successful Telegram check/);
  assert.match(staleCapture, /1 backfill batch captured in this job/);
  for (const props of [{ stale: true }, { error: "Last refresh failed." }]) {
    const lastReport = work(row({}, props)).textContent;
    assert.match(lastReport, /Last report · Importing message history/);
    assert.match(lastReport, /12 backfill batches captured in this job/);
    assert.match(lastReport, /Previously scheduled original download retry/);
    assert.doesNotMatch(lastReport, /Next original download retry/);
  }
  const staleMedia = row({ media: { ...account.media, reports_stale: true } });
  assert.match(work(staleMedia).textContent, /Previously scheduled original download retry/);
  const mediaCount = staleMedia.querySelector('[data-label="Media downloaded"]');
  assert.match(mediaCount.textContent, /Download reports are stale\. Queue sampled/);
  assert.equal(mediaCount.querySelector("time").dateTime, sampled_at);
});

test("Workspace navigation opens an authorized account or offers a choice", async () => {
  const { navigation } = await render;
  const accounts = [{ id: 2, name: "Studio" }, { id: 3, name: "Gallery" }];
  const route = { kind: "dashboard", selected: null };
  const reader = navigation({ route, accounts, administrator: false });
  assert.match(reader, /aria-haspopup="menu"[^>]*>Viewer</);
  assert.doesNotMatch(reader, /Configuration|href="\/(2|3)"/);
  assert.match(navigation({ route, accounts: [accounts[1]], administrator: false }), /href="\/3"[^>]*>Viewer</);
  assert.match(navigation({ route: { ...route, selected: 2 }, accounts, administrator: true }), /href="\/2"[^>]*>Viewer</);
  assert.doesNotMatch(navigation({ route: { ...route, selected: 99 }, accounts: [], administrator: false }), /Viewer|99|Configuration/);
  const { document } = new JSDOM(navigation({ route, accounts: [accounts[0]], administrator: true })).window;
  assert.equal(document.querySelector('[data-route-focus="workspace-viewer"]').getAttribute("href"), "/2");
  assert.equal(document.querySelector('[data-route-focus="workspace-configuration"]').getAttribute("href"), "/configuration/telegram-accounts");
  const unavailable = navigation({ route: { kind: "viewer", account: 99 }, accounts: [accounts[0]], administrator: true });
  assert.match(unavailable, /aria-haspopup="menu"[^>]*>Viewer</);
  assert.doesNotMatch(unavailable, /href="\/2"|\?account=|99/);
});

test("Returning to the dashboard retains the age of a cached retry deadline", async t => {
  const { dashboard } = await render;
  let clock = 100;
  t.mock.method(performance, "now", () => clock);
  const sample = { sampled_at: "2030-03-04T05:00:00Z", accounts: [{
    id: 1, name: "Studio", connection: "connected", capture: "interrupted", selected_chats: 1, needs_attention: true,
    backfill_batches: null, last_capture_at: null, capture_retry: { scope: "connection", at: "2030-03-04T05:00:02Z" },
  }] };
  const cached = { sample, receivedAt: clock };
  assert.match(dashboard(cached), /Next connection retry/);
  clock += 5000;
  const reopened = dashboard(cached);
  assert.match(reopened, /Awaiting connection retry · eligible since/);
  assert.doesNotMatch(reopened, /Next connection retry/);
});

test("Account capture shows separate contact, change and retry times and retains the coverage warning", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const account = { id: 1, name: "Studio", connection: "connected", capture: "interrupted", selected_chats: 2,
    needs_attention: true, backfill_batches: null, last_capture_at: sampled_at,
    last_successful_contact_at: "2030-03-03T05:06:07Z", last_committed_change_at: "2030-03-02T05:06:07Z",
    capture_retry: { at: "2030-03-04T05:08:07Z", scope: "connection" }, has_known_capture_gap: true };
  const html = dashboard({ sample: { sampled_at, accounts: [account] }, selected: 1 });
  assert.match(html, /Last successful Telegram check.*datetime="2030-03-03T05:06:07Z"/i);
  assert.match(html, /Last committed message change.*datetime="2030-03-02T05:06:07Z"/i);
  assert.match(html, /Next connection retry.*datetime="2030-03-04T05:08:07Z"/i);
  assert.match(html, /Earlier capture coverage has gaps/);
});

test("Account media ratios and worker totals report progress across every queue", async t => {
  const { dashboard, readDashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const base = { connection: "connected", capture: "receiving", selected_chats: 1, needs_attention: false,
    backfill_batches: null, last_capture_at: sampled_at };
  const media = { queued: 130, running: 2, verified: 123, source_unavailable: 1, attention: 1, bytes_per_second: 1_000_000,
    activity: { phase: "receiving", receiving_files: 2, received: 42_000_000, expected: 60_000_000,
      last_data_at: "2030-03-04T05:06:05Z", retry_at: null } };
  const account = (id, name, activity, bytes_per_second = 0) =>
    ({ ...base, id, name, media: { ...media, running: 1, bytes_per_second, activity } });
  t.mock.method(globalThis, "fetch", async () => Response.json({ sampled_at, accounts: [
    { ...base, id: 1, name: "Studio", media },
    { ...base, id: 2, name: "Workshop", media: { ...media, queued: 0, running: 0, verified: 2,
      source_unavailable: 0, attention: 0, bytes_per_second: 400_000, activity: { phase: "idle", received: 0 } } },
    account(3, "Print room", { phase: "receiving", received: 650, expected: null, last_data_at: "2030-03-04T05:05:50Z" }, 400_000),
    account(4, "Gallery", { phase: "retry_wait", received: 0, retry_at: "2030-03-04T05:07:19Z" }),
    account(5, "Library", { phase: "verifying", received: 0 }),
    account(6, "Reception", { phase: "queued", received: 0 }),
    account(7, "Meeting room", { phase: "paused", received: 0 }),
  ] }));
  const sample = await readDashboard("synthetic");
  const { document } = new JSDOM(dashboard({ sample })).window;
  const table = document.querySelector(".accounts-panel table");
  assert.match(table.textContent, /Media downloaded/);
  assert.deepEqual([...table.querySelectorAll(".media-count")].map(count => count.textContent),
    ["123 / 257", "2 / 2", ...Array(5).fill("123 / 256")]);
  assert.doesNotMatch(table.textContent, /saved|Retry in|MB\/s/);
  const worker = document.querySelector(".worker-downloads");
  assert.equal(worker.querySelector(".combined-download-speed strong").textContent, "1.8 MB/s");
  assert.deepEqual([...worker.querySelectorAll(".worker-download-totals div")].map(metric =>
    [metric.querySelector("dt").textContent, metric.querySelector("dd").textContent]), [
    ["Files remaining", "787"], ["Files downloaded", "740"], ["Total files", (1539).toLocaleString()],
  ]);
  assert.match(worker.textContent, /6 need attention · 6 unavailable/);
  assert.deepEqual([...worker.querySelectorAll(".worker-queue-status")].map(status => status.textContent), [
    "2 files downloading · 42 MB of 60 MB saved", "Downloads complete", "Waiting for download data · 650 B saved · Last data 17 sec ago",
    "Retry in 1 min 12 sec", "Verifying files", "Queued for download", "Downloads paused",
  ]);
  const studioBar = worker.querySelector(".worker-queue progress");
  assert.equal(studioBar.max, 257);
  assert.equal(studioBar.value, 123);
  assert.match(dashboard({ sample, selected: 4 }), /123 \/ 256/);
  const stale = dashboard({ sample, stale: true });
  assert.match(stale, /Showing the last sample/);
  assert.doesNotMatch(stale, /1\.8 MB\/s|Last data|Retry in/);
});

test("Queue rows stay mounted as retries count down and progress or freshness changes", async t => {
  const { dashboardElement } = await render;
  const { window } = new JSDOM('<div id="fixture"></div>');
  const { document } = window;
  const globals = { window, document, IS_REACT_ACT_ENVIRONMENT: true };
  Object.assign(globalThis, globals);
  const root = require("react-dom/client").createRoot(document.querySelector("#fixture"));
  t.after(async () => {
    await act(async () => root.unmount());
    window.close();
    for (const key of Object.keys(globals)) delete globalThis[key];
  });
  let tick;
  let elapsed = 0;
  t.mock.method(performance, "now", () => elapsed);
  t.mock.method(window, "setInterval", callback => { tick = callback; return 25; });
  const stop = t.mock.method(window, "clearInterval");
  t.mock.method(globalThis, "fetch", async () => Response.json([]));
  const sample = { sampled_at: "2030-03-04T05:06:07Z", accounts: [{
    id: 1, name: "Studio", connection: "connected", capture: "receiving", selected_chats: 1,
    needs_attention: false, backfill_batches: null, last_capture_at: null,
    media: { queued: 1, running: 0, verified: 0, source_unavailable: 0, attention: 0,
      activity: { phase: "retry_wait", received: 0, retry_at: "2030-03-04T05:06:09Z" } },
  }] };
  const grant = {};
  const lock = () => {};
  await act(async () => root.render(dashboardElement({ sample, grant, lock })));
  const accountRow = document.querySelector(".accounts-panel tbody tr");
  const queue = document.querySelector(".worker-queue");
  const status = queue.querySelector(".worker-queue-status");
  assert.match(document.body.textContent, /Retry in 2 sec/);
  assert.match(accountRow.textContent, /Next original download retry/);
  elapsed = 1000;
  await act(async () => tick());
  assert.match(document.body.textContent, /Retry in 1 sec/);
  elapsed = 2000;
  await act(async () => tick());
  assert.match(document.body.textContent, /Waiting to retry/);
  assert.match(accountRow.textContent, /Awaiting original download retry · eligible since/);
  assert.strictEqual(document.querySelector(".worker-queue-status"), status);
  const [account] = sample.accounts;
  const updated = { ...sample, accounts: [{ ...account, media: { ...account.media, queued: 0, verified: 1,
    bytes_per_second: 500_000, activity: { phase: "idle", received: 0 } } }] };
  await act(async () => root.render(dashboardElement({ sample: updated, grant, lock })));
  assert.strictEqual(document.querySelector(".accounts-panel tbody tr"), accountRow);
  assert.strictEqual(document.querySelector(".worker-queue"), queue);
  assert.equal(status.textContent, "Downloads complete");
  await act(async () => root.render(dashboardElement({ sample: updated, grant, lock, stale: true })));
  assert.equal(status.textContent, "Showing the last sample");
  assert.strictEqual(document.querySelector(".worker-queue-status"), status);
  assert.doesNotMatch(document.body.textContent, /Retry in|Waiting to retry/);
  assert.deepEqual(stop.mock.calls.map(call => call.arguments), [[25]]);
});

test("The dashboard distinguishes a coverage result from the live indicator and missing worker metrics", async () => {
  const { dashboard } = await render;
  const sampled_at = "2030-03-04T05:06:07Z";
  const base = { name: "Studio", connection: "connected", capture: "receiving", selected_chats: 1, needs_attention: false,
    backfill_batches: null, last_capture_at: sampled_at, last_capture_kind: "live" };
  const sample = { sampled_at, accounts: [
    { ...base, id: 1, last_capture_coverage: "unverified" },
    { ...base, id: 2, last_capture_coverage: "ambiguous" },
  ] };
  const all = dashboard({ sample });
  assert.match(all, />Live sync</);
  assert.match(all, /Coverage could not be verified/);
  assert.match(all, /Ambiguous source changes/);
  const selected = dashboard({ sample, selected: 1 });
  assert.match(selected, /Coverage could not be verified/);
  assert.doesNotMatch(selected, /Ambiguous source changes/);
  assert.match(selected, /Processing counts unavailable/);
  assert.match(selected, /Transcript connector status unavailable/);
  assert.match(dashboard({ selected: 1, sample: { ...sample, transcript_connector_ready: false } }), /No transcript connector configured/);
});

test("Account work requests current jobs and renders known media totals and unknown backfill totals", async t => {
  const { dashboard, progress, loadArchiveWork, workStatusLabel } = await render;
  const sample = { sampled_at: "2030-03-04T05:06:07Z", accounts: [{ id: 2, name: "Workshop", connection: "connected",
    capture: "paused", selected_chats: 1, needs_attention: false, backfill_batches: null, last_capture_at: null }] };
  const view = dashboard({ sample, selected: 2 });
  assert.match(view, /href="\/configuration\/telegram-accounts\?account=2"[^>]*>Manage account/);
  assert.match(view, /href="\/"[^>]*>All accounts</);
  assert.match(view, /aria-pressed="true">Current work</);
  assert.match(view, /aria-pressed="false">All work</);
  assert.match(view, /aria-pressed="false">Downloaded media</);

  const base = { id: 18, account: 2, original: null, account_name: "Workshop", failures: 0,
    eligible_at: 0, condition: null };
  const media = { ...base, kind: "media", progress: 64, total: 128, status: "running", last_success_at: Date.parse(sample.sampled_at) / 1000 };
  const history = { ...base, kind: "backfill", progress: 3, total: null, status: "paused" };
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json([media, history]));
  const signal = new AbortController().signal;
  assert.deepEqual(await loadArchiveWork("synthetic", 2, 0, "current", signal), [media, history]);
  await loadArchiveWork("synthetic", 2, 18, "all", signal);
  const downloaded = { ...media, status: "complete", original: { id: 8, mime: null, name: "synthetic.bin" } };
  fetch.mock.mockImplementation(async () => Response.json([downloaded]));
  assert.deepEqual(await loadArchiveWork("synthetic", 2, 18, "downloaded", signal), [downloaded]);
  assert.deepEqual(fetch.mock.calls.map(call => call.arguments[0]), [
    "/api/v1/work?after=0&account=2&includeFinished=false", "/api/v1/work?after=18&account=2&includeFinished=true",
    "/api/v1/work?after=18&account=2&includeFinished=true&downloadedOnly=true",
  ]);
  assert.equal(fetch.mock.calls[0].arguments[1].signal, signal);
  assert.equal(fetch.mock.calls[0].arguments[1].headers.Authorization, "Bearer synthetic");
  assert.match(progress(media), /64 of 128 bytes saved/);
  assert.match(progress(media), /Last successful step.*2030/);
  assert.match(progress({ ...media, total: null }), /64 bytes saved · Total unknown/);
  assert.match(progress(history), /3 batches captured · Total unknown/);
  assert.match(progress(history), /Last success not recorded/);
  assert.doesNotMatch(progress({ ...history, status: "complete" }), /Last success not recorded/);
  assert.equal(workStatusLabel({ status: "needs_attention", failures: 4, condition: null }), "Automatic retries exhausted");
  assert.equal(workStatusLabel({ status: "needs_attention", failures: 1, condition: "original_missing" }), "Needs attention");
  assert.equal(workStatusLabel({ status: "retry_scheduled", failures: 2, condition: null }), "Retry scheduled");
  assert.equal(workStatusLabel(history), "Paused");
  fetch.mock.mockImplementation(async () => Response.json([{ ...media, account: 3 }]));
  await assert.rejects(loadArchiveWork("synthetic", 2, 0, "current", signal), /Unexpected account in the work page/);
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

test("Account settings preserve the scope of chat selection while a disconnected archive remains readable", async t => {
  const { settingsAccount, loadCatalog } = await render;
  const studio = { id: 2, name: "Synthetic studio", attempt: null, phase: { kind: "connected", paused: true } };
  const workshop = { id: 3, name: "Synthetic workshop", attempt: null,
    phase: { kind: "revoking", problem: { kind: "revocation_unconfirmed" } } };
  assert.match(settingsAccount(studio), /href="\/configuration\/capture-policy\?account=2"[^>]*>Review chat selection/);
  assert.match(settingsAccount(studio), /Resume capture/);
  const pending = settingsAccount(workshop);
  assert.match(pending, /href="\/configuration\/capture-policy\?account=3"[^>]*>Review chat selection/);
  assert.match(pending, /Source work is stopped and the archive is still available/);
  assert.match(pending, /Retry revocation/);
  assert.doesNotMatch(pending, /Resume capture|Add account/);

  const chat = { account: 2, account_name: studio.name, chat: 91, name: "Synthetic group", selected: true,
    desired_revision: 2, applied_revision: 1, peer_kind: "group" };
  let chats = [chat];
  const fetch = t.mock.method(globalThis, "fetch", async () => Response.json({ revisions: { desired: 2, applied: 1 }, chats, next: null }));
  const signal = new AbortController().signal;
  assert.deepEqual((await loadCatalog("synthetic", 2, 0, "", signal)).chats, [chat]);
  assert.equal(fetch.mock.calls[0].arguments[0], "/api/v1/telegram/accounts/2/policy?after=0&search=");
  assert.equal(fetch.mock.calls[0].arguments[1].headers.Authorization, "Bearer synthetic");
  chats = [{ ...chat, account: 3, account_name: workshop.name }];
  await assert.rejects(loadCatalog("synthetic", 2, 0, "", signal), /Unexpected account in the capture policy/);
});
