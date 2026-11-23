const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { once } = require("node:events");
const { request } = require("node:http");
const { createInterface } = require("node:readline");
const { setTimeout: delay } = require("node:timers/promises");
const { chromium } = require("playwright");

const [kind, size, dotnet, dll, assets, root, mode = "full"] = process.argv.slice(2);
assert.ok(["mvp", "overhaul"].includes(kind) && ["desktop", "scale"].includes(size));
assert.ok(dotnet && dll && assets && root && ["full", "reads"].includes(mode));

const timeline = "/api/v1/reader/accounts/1/chats/100001";
const search = "/api/v1/reader/accounts/1/search";
const last = size === "desktop" ? 2500 : 10000;
const pageTimeoutMs = size === "desktop" ? 30_000 : 240_000;
const lastMessage = "Synthetic message " + String(last).padStart(6, "0") + " paper";
const now = () => performance.timeOrigin + performance.now();
let phase = "opening Edge";

function openBackend() {
  const started = performance.now();
  const child = spawn(dotnet, [dll, "benchmark", "serve", assets, root, size], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  child.stderr.resume();
  const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
  const iterator = lines[Symbol.asyncIterator]();
  const exited = once(child, "exit");
  async function receive(prefix) {
    let line;
    do {
      const next = await iterator.next();
      if (next.done) throw new Error("The synthetic worker stopped while waiting for " + prefix);
      line = next.value;
      if (line === "TV_DENIED") throw new Error("The synthetic browser approval was denied.");
    } while (!line.startsWith(prefix));
    return line.slice(prefix.length).trim();
  }
  return {
    started,
    ready: () => receive("TV_READER ").then(value => JSON.parse(value).url),
    async command(text, response) {
      child.stdin.write(text + "\n");
      return receive(response);
    },
    async end(forced = false) {
      if (child.exitCode === null && child.signalCode === null) {
        if (forced) child.kill();
        else child.stdin.end("exit\n");
      }
      const [code] = await exited;
      if (!forced) assert.equal(code, 0, "Synthetic worker exit");
    },
  };
}

async function firstPage(context, backend) {
  phase = "waiting for worker readiness";
  const url = await backend.ready();
  const ready = performance.now() - backend.started;
  const page = await context.newPage();
  page.setDefaultTimeout(pageTimeoutMs);
  const origin = new URL(url).origin;
  let timelineResponse;
  page.on("response", response => {
    if (new URL(response.url()).pathname === timeline && response.request().method() === "POST") {
      timelineResponse = response;
    }
  });
  phase = "navigating to the launched page";
  await page.goto(url, { waitUntil: "domcontentloaded" });
  if (kind === "overhaul") {
    phase = "reading the approval code from Edge";
    const code = await page.getByLabel("Browser approval code").textContent();
    phase = "approving the Edge tab";
    await backend.command("approve " + code, "TV_APPROVED");
  }
  phase = "waiting for the archived message to render";
  const conversation = page.locator(".reader-conversation");
  const message = conversation.getByText(lastMessage, { exact: true });
  if (!(await message.isVisible())) {
    const account = page.getByLabel("Archive account");
    await account.waitFor();
    if (await account.inputValue() !== "1") await account.selectOption({ label: "Fixture A" });
    await page.getByRole("button", { name: /Benchmark chat 001.*Fixture A/ }).click();
  }
  await message.waitFor();
  const opened = performance.now() - backend.started;
  phase = "checking the first conversation response";
  assert.ok(timelineResponse?.ok(), "Expected a valid conversation response");
  assert.equal((await timelineResponse.json()).rows.length, 48);
  const authorization = await timelineResponse.request().headerValue("authorization");
  assert.ok(authorization, "Authorized requests observed in the synthetic reader");
  return { page, origin, authorization, ready, opened };
}

async function timedRead(browser, path, body) {
  return browser.page.evaluate(async ({ path, body, authorization }) => {
    const start = performance.now();
    const response = await fetch(path, {
      method: "POST", headers: { authorization, "content-type": "application/json" },
      body: JSON.stringify(body),
    });
    if (!response.ok) throw new Error("The reader returned an unexpected status.");
    const result = await response.json();
    return { ms: performance.now() - start, count: result.message_count ?? result.rows.length };
  }, { path, body, authorization: browser.authorization });
}

async function scopedSearch(browser, term) {
  return timedRead(browser, search, { text: term, chat: 100001 });
}

async function configureCapture(page, backend) {
  phase = "registering the synthetic Telegram application";
  await page.getByRole("button", { name: "Settings" }).click();
  await page.getByLabel("Application API ID").fill("1001");
  await page.getByLabel("Application API hash").fill("00112233445566778899aabbccddeeff");
  await page.getByRole("button", { name: "Save registration" }).click();
  await page.getByText("Telegram application registration is configured.").waitFor();
  for (const [name, phone] of [["Fixture A", "+15550100001"], ["Fixture B", "+15550100002"]]) {
    phase = "authorizing " + name;
    const account = page.getByRole("article", { name, exact: true });
    await account.getByLabel("Telegram phone number").fill(phone);
    await account.getByRole("button", { name: "Request login code" }).click();
    await account.getByLabel("Login code").fill("22222");
    await account.getByRole("button", { name: "Verify code" }).click();
    await account.getByText("Telegram connected").waitFor();
  }
  phase = "opening synthetic chat discovery";
  await page.getByRole("button", { name: "Discover chats" }).click();
  for (const account of ["Fixture B", "Fixture A"]) {
    phase = "discovering the capture chat for " + account;
    await page.getByLabel("Telegram account").selectOption({ label: account });
    await page.getByRole("button", { name: "Find chats", exact: true }).click();
    // The scale archive already fills the first catalog page before discovery.
    await page.getByLabel("Find by name").fill("Benchmark capture");
    const chat = page.getByRole("listitem").filter({ hasText: account + " · group" }).filter({ hasText: "Benchmark capture" });
    await chat.getByRole("button", { name: "Select for capture" }).click();
    phase = "waiting for the capture selection to apply for " + account;
    await page.getByRole("button", { name: "Save selection" }).click();
    await page.getByText("Desired 1 · Applied 1", { exact: false }).first().waitFor();
  }
  // Earlier seeded selections can start polling before the capture chat is selected.
  await backend.command("start-live", "TV_LIVE");
  phase = "opening the first live capture in the archive";
  await page.getByRole("button", { name: "Back to archive" }).click();
  await page.getByLabel("Archive account").selectOption({ label: "Fixture B" });
  await page.getByRole("button", { name: /Benchmark capture.*Fixture B/ }).click();
  phase = "waiting for the first live capture to render";
  await page.locator(".reader-conversation").getByText("Benchmark live 0", { exact: true }).waitFor();
}

async function memory(backend) {
  const [workingSet, privateBytes, managedAllocated, cpuMs] = (await backend.command("memory", "TV_MEMORY")).split(" ").map(Number);
  return { workingSet, privateBytes, managedAllocated, cpuMs };
}

async function observeProgress(backend, predicate, onSample = async () => {}) {
  const deadline = now() + 180_000;
  while (now() < deadline) {
    const count = Number(await backend.command("progress", "TV_PROGRESS"));
    if (predicate(count)) return count;
    await onSample();
    await delay(300);
  }
  throw new Error("The synthetic backfill missed its progress deadline.");
}

async function openSlowReader(browser) {
  const readCursor = () => browser.page.evaluate(async authorization => {
    const response = await fetch("/api/v1/archive", { headers: { authorization } });
    if (!response.ok) throw new Error("Could not read the archive high-water mark.");
    return (await response.json()).cursor;
  }, browser.authorization);
  const cursor = await readCursor();
  const position = new URLSearchParams({
    archive: cursor.archive, epoch: cursor.epoch, workspace: String(cursor.workspace), sequence: String(cursor.sequence),
  });
  const { host, port } = new URL(browser.origin);
  const response = await new Promise((resolve, reject) => {
    const connection = request({
      hostname: "127.0.0.1", port, path: "/api/v1/events?" + position,
      headers: { host, authorization: browser.authorization },
    }, resolve);
    connection.setTimeout(10_000, () => connection.destroy(new Error("Could not open the slow reader.")));
    connection.once("error", reject);
    connection.end();
  });
  assert.equal(response.statusCode, 200);
  response.socket.setTimeout(0);
  return {
    async finish() {
      response.destroy();
      // This is durable sequence lag, including events the transport may already have buffered.
      return Number((await readCursor()).sequence) - Number(cursor.sequence);
    },
    close: () => response.destroy(),
  };
}

async function main() {
  const browser = await chromium.launch({ channel: "msedge", args: ["--disable-background-networking"] });
  let backend = openBackend();
  let slow;
  try {
    const context = await browser.newContext();
    let reader = await firstPage(context, backend);
    const result = { kind, size, scenario: mode, workerReadyMs: reader.ready, firstArchivePageMs: reader.opened };
    await backend.command("sql idle-replay", "TV_SQL");
    const idleStart = await memory(backend);
    const idleBegan = performance.now();
    await delay(2_000);
    result.idle = await memory(backend);
    result.idleWindow = {
      ms: performance.now() - idleBegan,
      cpuMs: result.idle.cpuMs - idleStart.cpuMs,
      managedAllocated: result.idle.managedAllocated - idleStart.managedAllocated,
    };
    await backend.command("sql off", "TV_SQL");

    phase = "conversation and search";
    result.timelineMs = [];
    result.searchMs = [];
    for (let sample = 0; sample < 5; sample++) {
      await backend.command("sql timeline", "TV_SQL");
      const conversation = await timedRead(reader, timeline, { page: "latest" });
      await backend.command("sql search", "TV_SQL");
      const found = await scopedSearch(reader, "cobalt");
      await backend.command("sql off", "TV_SQL");
      assert.equal(conversation.count, 48);
      assert.equal(Number(found.count), Math.floor(last / 101));
      result.timelineMs.push(conversation.ms);
      result.searchMs.push(found.ms);
    }
    console.log(JSON.stringify({ phase: "reads", ...result }));
    if (mode === "reads") return;

    phase = "synthetic capture setup";
    await configureCapture(reader.page, backend);
    phase = "opening the paused notification reader";
    slow = await openSlowReader(reader);
    result.slowReaderStart = await memory(backend);
    result.backfillMemory = [];

    phase = "concurrent live and backfill";
    await backend.command("sql capture", "TV_SQL");
    const start = now();
    await backend.command("start-backfill", "TV_BACKFILL");
    const admittedBeforePulse = await observeProgress(backend, count => count >= 64);
    const visible = reader.page.locator(".reader-conversation").getByText("Benchmark live 1", { exact: true })
      .waitFor().then(() => now());
    const [_, lastUncommittedMs, firstCommittedMs] = (await backend.command("pulse", "TV_COMMITTED")).split(" ").map(Number);
    const visibleMs = await visible;
    // A separate read-only connection brackets the durable commit between the two observations.
    result.commitToDisplayMs = { lower: Math.max(0, visibleMs - firstCommittedMs), upper: Math.max(0, visibleMs - lastUncommittedMs) };
    const beforeStop = await observeProgress(backend, count => count >= 256, async () => {
      result.backfillMemory.push(await memory(backend));
    });
    assert.ok(beforeStop > admittedBeforePulse && beforeStop < 4096, "Backfill was active through the live measurement");
    result.backfillBeforeForcedStop = beforeStop;
    result.backfillBeforeForcedStopMs = now() - start;
    result.backfillMemory.push(await memory(backend));
    result.slowReaderDurableLag = await slow.finish();
    result.slowReaderEnd = await memory(backend);
    slow = null;
    await backend.command("sql off", "TV_SQL");
    console.log(JSON.stringify({ phase: "capture", ...result }));

    phase = "forced stop and recovery";
    const stopped = now();
    await backend.end(true);
    await context.close();
    const reopened = await browser.newContext();
    backend = openBackend();
    // The saved location now points to the independently capturing account's new chat.
    const recovered = await backend.ready();
    const recoveredPage = await reopened.newPage();
    recoveredPage.setDefaultTimeout(pageTimeoutMs);
    await recoveredPage.goto(recovered);
    if (kind === "overhaul") {
      const code = await recoveredPage.getByLabel("Browser approval code").textContent();
      await backend.command("approve " + code, "TV_APPROVED");
    }
    await recoveredPage.locator(".reader-conversation").getByText("Benchmark live 1", { exact: true }).waitFor();
    result.forcedStopToReaderMs = now() - stopped;
    await backend.command("start-backfill", "TV_BACKFILL");
    result.backfillAfterRestart = await observeProgress(backend, count => count > beforeStop);
    result.forcedStopToResumedWorkMs = now() - stopped;
    await observeProgress(backend, count => count === 4096);
    console.log(JSON.stringify({ phase: "complete", ...result }));
  } catch (error) {
    // Playwright errors may contain the bootstrap URL. Record the phase without that URL.
    console.error("Performance fixture failed during " + phase + " (" + error.name + ").");
    process.exitCode = 1;
  } finally {
    slow?.close();
    try { await browser.close(); }
    finally {
      if (process.exitCode) await backend.end(true);
      else await backend.end();
    }
  }
}

main();
