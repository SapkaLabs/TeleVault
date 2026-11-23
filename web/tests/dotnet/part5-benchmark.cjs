const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { once } = require("node:events");
const { createInterface } = require("node:readline");
const { setTimeout: delay } = require("node:timers/promises");
const { chromium } = require("playwright");

const [kind, size, dotnet, dll, assets, root, mode = "full"] = process.argv.slice(2);
assert.ok(["mvp", "overhaul"].includes(kind) && ["desktop", "scale"].includes(size));
assert.ok(dotnet && dll && assets && root && ["full", "reads"].includes(mode));

const timeline = "/api/v1/reader/accounts/1/chats/100001";
const search = "/api/v1/reader/accounts/1/search";
const last = size === "desktop" ? 2500 : 10000;
const lastMessage = "Synthetic message " + String(last).padStart(6, "0") + " paper";
const now = () => performance.timeOrigin + performance.now();

function openBackend() {
  const started = performance.now();
  const child = spawn(dotnet, [dll, "benchmark", "serve", assets, root], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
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
  const url = await backend.ready();
  const ready = performance.now() - backend.started;
  const page = await context.newPage();
  const origin = new URL(url).origin;
  let authorization;
  page.on("request", request => {
    if (new URL(request.url()).origin === origin) {
      const header = request.headers().authorization;
      if (header?.startsWith("Bearer ")) authorization = header;
    }
  });
  const timelineResponse = page.waitForResponse(response => new URL(response.url()).pathname === timeline &&
    response.request().method() === "POST" && response.ok());
  await page.goto(url);
  if (kind === "overhaul") {
    const code = await page.getByLabel("Browser approval code").textContent();
    await backend.command("approve " + code, "TV_APPROVED");
  }
  await page.getByText(lastMessage, { exact: true }).first().waitFor();
  const opened = performance.now() - backend.started;
  const response = await timelineResponse;
  assert.equal((await response.json()).rows.length, 48);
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
    return { ms: performance.now() - start, count: result.messageCount ?? result.rows.length };
  }, { path, body, authorization: browser.authorization });
}

async function scopedSearch(browser, term) {
  return timedRead(browser, search, { text: term, chat: "100001" });
}

async function configureCapture(page) {
  await page.getByRole("button", { name: "Settings" }).click();
  await page.getByLabel("Application API ID").fill("1001");
  await page.getByLabel("Application API hash").fill("00112233445566778899aabbccddeeff");
  await page.getByRole("button", { name: "Save registration" }).click();
  await page.getByText("Telegram application registration is configured.").waitFor();
  for (const [name, phone] of [["Fixture A", "+15550100001"], ["Fixture B", "+15550100002"]]) {
    const account = page.getByRole("article", { name, exact: true });
    await account.getByLabel("Telegram phone number").fill(phone);
    await account.getByRole("button", { name: "Request login code" }).click();
    await account.getByLabel("Login code").fill("22222");
    await account.getByRole("button", { name: "Verify code" }).click();
    await account.getByText("Telegram connected").waitFor();
  }
  await page.getByRole("button", { name: "Discover chats" }).click();
  for (const account of ["Fixture B", "Fixture A"]) {
    await page.getByLabel("Telegram account").selectOption({ label: account });
    await page.getByRole("button", { name: "Find chats", exact: true }).click();
    const chat = page.getByRole("listitem").filter({ hasText: account + " · group" }).filter({ hasText: "Benchmark capture" });
    await chat.getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Save selection" }).click();
    await page.getByText("Desired 1 · Applied 1", { exact: false }).first().waitFor();
  }
  await page.getByRole("button", { name: "Back to archive" }).click();
  await page.getByLabel("Archive account").selectOption({ label: "Fixture B" });
  await page.getByRole("button", { name: /Benchmark capture.*Fixture B/ }).click();
  await page.locator(".reader-conversation").getByText("Benchmark live 0", { exact: true }).waitFor();
}

async function memory(backend) {
  const [workingSet, privateBytes, managedAllocated] = (await backend.command("memory", "TV_MEMORY")).split(" ").map(Number);
  return { workingSet, privateBytes, managedAllocated };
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
  const snapshot = await fetch(browser.origin + "/api/v1/archive", { headers: { authorization: browser.authorization } });
  assert.equal(snapshot.status, 200);
  const cursor = (await snapshot.json()).cursor;
  const position = new URLSearchParams({
    archive: cursor.archive, epoch: cursor.epoch, workspace: String(cursor.workspace), sequence: String(cursor.sequence),
  });
  const cancelled = new AbortController();
  const response = await fetch(browser.origin + "/api/v1/events?" + position, {
    headers: { authorization: browser.authorization }, signal: cancelled.signal,
  });
  assert.equal(response.status, 200);
  return {
    async finish() {
      cancelled.abort();
      const current = await fetch(browser.origin + "/api/v1/archive", { headers: { authorization: browser.authorization } });
      assert.equal(current.status, 200);
      // This is durable sequence lag, including events the transport may already have buffered.
      return Number((await current.json()).cursor.sequence) - Number(cursor.sequence);
    },
    close: () => cancelled.abort(),
  };
}

async function main() {
  const browser = await chromium.launch({ channel: "msedge", args: ["--disable-background-networking"] });
  let backend = openBackend();
  let slow;
  let phase = "first archive page";
  try {
    const context = await browser.newContext();
    let reader = await firstPage(context, backend);
    const result = { kind, size, scenario: mode, workerReadyMs: reader.ready, firstArchivePageMs: reader.opened };
    result.idle = await memory(backend);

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
    await configureCapture(reader.page);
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
    const [_, committedMs] = (await backend.command("pulse", "TV_COMMITTED")).split(" ").map(Number);
    result.commitObservedToDisplayMs = (await visible) - committedMs;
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
