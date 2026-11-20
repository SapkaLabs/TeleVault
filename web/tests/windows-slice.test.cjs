const assert = require("node:assert/strict");
const { execFileSync, spawn } = require("node:child_process");
const { randomBytes } = require("node:crypto");
const { mkdtempDisposable } = require("node:fs/promises");
const { createServer, request } = require("node:http");
const { createConnection } = require("node:net");
const { tmpdir } = require("node:os");
const { join } = require("node:path");
const { createInterface } = require("node:readline");
const { test } = require("node:test");
const { chromium } = require("playwright");

function fixtureExecutable() {
  const output = execFileSync("cargo", [
    "test", "--locked", "--lib", "--no-run", "--message-format=json",
  ], { cwd: join(__dirname, "../.."), encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] });
  const executable = output.trim().split(/\r?\n/).map(line => JSON.parse(line))
    .find(entry => entry.reason === "compiler-artifact" && entry.target.name === "televault" && entry.executable);
  assert.ok(executable, "Windows test executable was built");
  return executable.executable;
}

function start(executable, env) {
  const processHandle = spawn(executable, [
    "--exact", "windows::tests::fixture_process", "--ignored", "--nocapture",
  ], { env, stdio: ["pipe", "pipe", "inherit"], windowsHide: env.TV_W1_NATIVE_DESKTOP !== "1" });
  const exited = new Promise((resolve, reject) => {
    processHandle.on("error", () => reject(new Error("Could not start Windows fixture")));
    processHandle.on("exit", (code, signal) => resolve({ code, signal }));
  });
  const reader = createInterface({ input: processHandle.stdout, crlfDelay: Infinity });
  const messages = [];
  let wake;
  reader.on("line", line => {
    const position = line.indexOf("TV_W1 ");
    if (position === -1) return;
    messages.push(JSON.parse(line.slice(position + 6)));
    wake?.();
  });

  return {
    pid: processHandle.pid,
    exited,
    send(message) {
      processHandle.stdin.write(JSON.stringify(message) + "\n");
    },
    async next(expected) {
      let timeout;
      try {
        return await Promise.race([
          new Promise((resolve, reject) => {
            wake = () => {
              const message = messages.shift();
              if (!message) return;
              if (message.kind !== expected) reject(new Error(`Expected fixture outcome ${expected}`));
              else resolve(message);
            };
            wake();
          }),
          exited.then(({ code }) => {
            throw new Error(`Windows fixture exited with status ${code} while waiting for ${expected}`);
          }),
          new Promise((_, reject) => {
            timeout = setTimeout(() => reject(new Error(`No Windows fixture outcome ${expected}`)), 12_000);
          }),
        ]);
      } finally {
        wake = undefined;
        clearTimeout(timeout);
      }
    },
    kill() {
      processHandle.kill();
    },
  };
}

async function open(context, url, captureArchiveRequest) {
  const page = await context.newPage();
  try {
    captureArchiveRequest?.(page.waitForRequest(request => new URL(request.url()).pathname === "/api/v1/archive"));
    await page.goto(url);
    await page.getByRole("heading", { name: "Chats" }).waitFor();
  } catch {
    throw new Error("The Edge reader did not authorize its Windows launch");
  }
  assert.equal(new URL(page.url()).hash.length, 0, "bootstrap fragment cleared");
  return page;
}

function status(origin, endpoint, { hostname = "127.0.0.1", method = "GET", body, ...headers } = {}) {
  const { host, port } = new URL(origin);
  return new Promise((resolve, reject) => {
    const connection = request({ hostname, port, method, path: endpoint, headers: { Host: host, ...headers } }, response => {
      response.resume();
      resolve(response.statusCode);
    });
    connection.once("error", () => reject(new Error("Could not reach the Windows fixture HTTP listener")));
    connection.end(body);
  });
}

function checkTrayFixture(backend, action, handle = 0) {
  const script = join(__dirname, "../../scripts/windows/test-tray-fixture.ps1");
  return Number(execFileSync("powershell.exe", [
    "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
    "-FixtureProcessId", String(backend.pid), "-Action", action, "-WindowHandle", String(handle),
  ], { encoding: "utf8", windowsHide: true, timeout: 12_000 }).trim());
}

test("Windows executable path: named selection, live commit, rollback, relaunch, and restart", {
  skip: process.platform !== "win32",
  timeout: 90_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-w1-"));
  const verifyTray = process.env.TV_W1_VERIFY_TRAY === "1";
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
    TV_W1_NATIVE_DESKTOP: verifyTray ? "1" : "0",
  };
  const processes = [];
  const fixture = () => {
    const backend = start(executable, env);
    processes.push(backend);
    return backend;
  };
  let browser;
  let phase = "opening Edge";
  try {
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext();
    phase = "first launch";
    const initial = fixture();
    const launch = await initial.next("launch");
    assert.equal(await status(launch.url, "/api/v1/archive"), 401);
    assert.equal(await status(launch.url, "/api/v1/archive", { hostname: "::1" }), 401);
    assert.equal(await status(launch.url, "/api/v1/archive", { Host: "unrelated.localhost" }), 403);
    assert.equal(await status(launch.url, "/api/v1/accounts/1/chats/1/selection", {
      method: "PUT", Origin: "http://unrelated.localhost:443",
    }), 403);
    let archiveRequest;
    const page = await open(context, launch.url, request => { archiveRequest = request; });
    const auth = await (await archiveRequest).headerValue("authorization");
    assert.ok(auth && auth.startsWith("Bearer "), "browser protects archive requests with a tab grant");
    assert.equal(await status(launch.url, "/api/v1/accounts/2/chats/1", { Authorization: auth }), 404);
    assert.equal(await status(launch.url, "/api/v1/accounts/2/chats/1/selection", {
      method: "PUT",
      Origin: new URL(launch.url).origin,
      Authorization: auth,
      "Content-Type": "application/json",
      body: JSON.stringify({ selected: true, expected_revision: 0 }),
    }), 404);
    assert.equal(await page.getByRole("button", { name: /Private chat/ }).count(), 0);
    await page.getByRole("button", { name: /Field Notes/ }).click();
    await page.getByText("No archived messages yet.").waitFor();
    await page.getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    await page.getByText("Connected", { exact: true }).waitFor();
    const hiddenWindow = verifyTray ? checkTrayFixture(initial, "Hide") : 0;
    if (verifyTray) assert.ok(hiddenWindow, "the native fixture window was hidden before capture");
    initial.send({ op: "commit", text: "First durable synthetic message" });
    const committed = await initial.next("commit");
    assert.equal(committed.position, 1);
    await page.getByRole("region", { name: "Conversation" }).getByText("First durable synthetic message", { exact: true }).waitFor();

    const firstCommitToVisibleMs = Date.now() - committed.committed_millis;
    assert.ok(Number.isSafeInteger(firstCommitToVisibleMs) && firstCommitToVisibleMs >= 0);
    initial.send({ op: "rollback", text: "Rolled back synthetic message" });
    const rolledBack = await initial.next("rollback");
    assert.equal(rolledBack.position, committed.position);
    assert.equal(rolledBack.cursor, committed.cursor);
    assert.equal(await page.getByText("Rolled back synthetic message", { exact: true }).count(), 0);

    phase = "second launch";
    const reopen = fixture();
    const handedOff = await Promise.race([
      initial.next("launch"),
      reopen.exited.then(async ({ code }) => {
        if (code !== 0) throw new Error("Second Windows launch failed before handoff");
        return new Promise(() => {});
      }),
    ]);
    assert.equal(new URL(handedOff.url).origin === new URL(launch.url).origin, true, "second launch retained the running origin");
    assert.equal((await reopen.exited).code, 0);
    if (verifyTray) assert.equal(checkTrayFixture(initial, "Restored", hiddenWindow), hiddenWindow);
    const second = await open(context, handedOff.url);
    await second.getByRole("button", { name: /Field Notes/ }).click();
    await second.getByRole("region", { name: "Conversation" }).getByText("First durable synthetic message", { exact: true }).waitFor();
    if (verifyTray) console.log("Capture committed while the native window was hidden and the restored reader displayed it.");
    await second.getByRole("button", { name: /Unselected Chat/ }).click();
    await second.getByText("No archived messages yet.").waitFor();
    assert.equal(await second.getByText("excluded payload", { exact: true }).count(), 0);
    await second.getByRole("button", { name: "Lock tab" }).click();
    await second.getByRole("heading", { name: "Archive locked" }).waitFor();
    await page.reload();
    await page.getByRole("heading", { name: "Archive locked" }).waitFor();

    // End the backend process without waiting for the database connection to close.
    initial.kill();
    await initial.exited;
    phase = "restart";
    const restartStarted = performance.now();
    const restarted = fixture();
    const restart = await restarted.next("launch");
    assert.equal(new URL(restart.url).origin === new URL(launch.url).origin, false, "restart uses a new origin");
    const recovered = await open(context, restart.url);
    await recovered.getByRole("button", { name: /Field Notes/ }).click();
    await recovered.getByRole("region", { name: "Conversation" }).getByText("First durable synthetic message", { exact: true }).waitFor();
    const restartToRetainedMessageMs = Math.round(performance.now() - restartStarted);
    assert.equal(await recovered.getByText("Rolled back synthetic message", { exact: true }).count(), 0);
    restarted.send({ op: "commit", text: "Recovered checkpoint synthetic message" });
    const nextCommit = await restarted.next("commit");
    assert.equal(nextCommit.position, 2);
    await recovered.getByRole("region", { name: "Conversation" }).getByText("Recovered checkpoint synthetic message", { exact: true }).waitFor();
    const recoveredCommitToVisibleMs = Date.now() - nextCommit.committed_millis;
    assert.ok(Number.isSafeInteger(recoveredCommitToVisibleMs) && recoveredCommitToVisibleMs >= 0);
    console.log(JSON.stringify({
      evidence: "commit-to-visible-and-restart",
      firstCommitToVisibleMs,
      recoveredCommitToVisibleMs,
      restartToRetainedMessageMs,
      rollbackPosition: rolledBack.position,
      resumedPosition: nextCommit.position,
    }));
    restarted.send({ op: "shutdown" });
    assert.equal((await restarted.exited).code, 0);
    console.log(`Edge ${browser.version()} on Windows, dual loopback, position 1 survived rollback and restart`);
  } catch (error) {
    throw new Error(`Windows fixture failed during ${phase}`, { cause: error });
  } finally {
    await browser?.close();
    for (const backend of processes) backend.kill();
    await Promise.allSettled(processes.map(backend => backend.exited));
    await workspace.remove();
  }
});

function rawHttp(url, wire, timeout = 10_000) {
  const { port } = new URL(url);
  return new Promise((resolve, reject) => {
    const socket = createConnection({ host: "127.0.0.1", port: Number(port) });
    const chunks = [];
    let size = 0;
    socket.setTimeout(timeout);
    socket.on("connect", () => socket.write(wire));
    socket.on("data", chunk => {
      size += chunk.length;
      if (size > 2 * 1024 * 1024) socket.destroy(new Error("HTTP fixture reply exceeded its limit"));
      else chunks.push(chunk);
    });
    socket.on("timeout", () => socket.destroy(new Error("HTTP fixture reply timed out")));
    socket.on("error", () => reject(new Error("Windows fixture HTTP exchange failed")));
    socket.on("end", () => resolve(Buffer.concat(chunks).toString("ascii")));
  });
}

test("Windows HTTP body deadlines and request admission protect bootstrap exchange", {
  skip: process.platform !== "win32",
  timeout: 45_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-http-"));
  const backend = start(executable, {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
  });
  let browser;
  try {
    const launch = await backend.next("launch");
    const { origin, host, hash } = new URL(launch.url);
    const endpoint = "/api/v1/access/bootstrap";
    const json = JSON.stringify({ bootstrap: hash.slice(1) });
    const headers = { method: "POST", "Content-Type": "application/json", body: json };
    assert.equal(await status(origin, endpoint, headers), 403);
    assert.equal(await status(origin, endpoint, { ...headers, Origin: "null" }), 403);
    assert.equal(await status(origin, endpoint, {
      ...headers,
      Origin: origin,
      body: " ".repeat(16 * 1024 + 1),
      "Content-Length": 16 * 1024 + 1,
    }), 413);
    const started = performance.now();
    const stalled = await rawHttp(origin, [
      `POST ${endpoint} HTTP/1.1`,
      `Host: ${host}`,
      `Origin: ${origin}`,
      "Content-Type: application/json",
      `Content-Length: ${json.length}`,
      "Connection: close",
      "",
      json.slice(0, -1),
    ].join("\r\n"));
    assert.equal(stalled.startsWith("HTTP/1.1 408 "), true);
    assert.ok(performance.now() - started >= 4_900, "incomplete body held until the configured deadline");

    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext();
    await open(context, launch.url);
    assert.equal(await status(origin, endpoint, { ...headers, Origin: origin }), 401);

    const get = `GET /api/v1/archive HTTP/1.1\r\nHost: ${host}\r\n`;
    const first = await rawHttp(origin, (get + "\r\n").repeat(1199)
      + get + "Connection: close\r\n\r\n");
    const replies = Array.from(first.matchAll(/^HTTP\/1\.1 (\d{3}) /gm), reply => reply[1]);
    assert.equal(replies.length, 1200);
    assert.ok(replies.includes("401") && replies.includes("429"), "burst crosses the request budget");
    assert.ok(replies.every(code => code === "401" || code === "429"));
    assert.match(first, /^retry-after: 1\r$/im);

    backend.send({ op: "shutdown" });
    assert.equal((await backend.exited).code, 0);
  } finally {
    await browser?.close();
    backend.kill();
    await backend.exited;
    await workspace.remove();
  }
});

test("Edge restores only the sanitized launch location in a disposable profile", {
  skip: process.platform !== "win32",
  timeout: 70_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-restore-"));
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
  };
  const primary = start(executable, env);
  const processes = [primary];
  let context;
  const profile = join(workspace.path, "edge");
  const proxyProbe = "http://televault-proxy-fixture.invalid/";
  let proxyProbeSeen = false;
  let proxyLocalRequests = 0;
  const proxy = createServer((req, res) => {
    if (req.url === proxyProbe) proxyProbeSeen = true;
    if (req.url.includes(".localhost")) proxyLocalRequests++;
    res.writeHead(502, { "Content-Type": "text/plain" }).end("Synthetic proxy");
  });
  try {
    await new Promise((resolve, reject) => {
      proxy.once("error", reject);
      proxy.listen(0, "127.0.0.1", resolve);
    });
    const launch = await primary.next("launch");
    const expected = new URL(launch.url);
    const args = [`--proxy-server=http://127.0.0.1:${proxy.address().port}`];
    const options = { channel: "msedge", args, ignoreDefaultArgs: ["about:blank"] };
    context = await chromium.launchPersistentContext(profile, options);
    const probe = await context.newPage();
    const proxyResponse = await probe.goto(proxyProbe);
    assert.equal(proxyResponse.status(), 502);
    assert.equal(proxyProbeSeen, true);
    await probe.close();

    const { page, authorization } = await authorizedPage(context, launch);
    assert.equal(proxyLocalRequests, 0, "Edge's default proxy bypass kept localhost requests on loopback");
    const session = await context.newCDPSession(page);
    try {
      const { entries, currentIndex } = await session.send("Page.getNavigationHistory");
      const current = new URL(entries[currentIndex].url);
      assert.equal(current.origin === expected.origin && current.pathname === expected.pathname, true);
      assert.equal(current.hash.length, 0);
      assert.equal(entries.some(({ url }) => url.includes(expected.hash)), false);
    } finally {
      await session.detach();
    }
    const copied = await context.newPage();
    await copied.goto(launch.url).catch(() => { throw new Error("Could not open the copied launch link in Edge"); });
    await copied.getByRole("heading", { name: "Archive locked" }).waitFor();
    assert.equal(new URL(copied.url()).hash.length, 0);
    await copied.close();

    await page.waitForFunction(() => navigator.serviceWorker.controller !== null);
    assert.deepEqual(await page.evaluate(async () => ({
      local: localStorage.length,
      session: sessionStorage.length,
      indexes: (await indexedDB.databases()).length,
      caches: (await caches.keys()).length,
      cookies: document.cookie.length,
    })), { local: 0, session: 0, indexes: 0, caches: 0, cookies: 0 });
    assert.equal((await context.cookies(expected.origin)).length, 0);
    await context.close();
    context = await chromium.launchPersistentContext(profile, {
      ...options,
      args: [...args, "--restore-last-session"],
    });
    const restored = await Promise.any(context.pages().map(async tab => {
      await tab.waitForURL(url => url.origin === expected.origin && url.pathname === expected.pathname, { timeout: 10_000 });
      return tab;
    })).catch(() => { throw new Error("Edge did not restore the previous launch location"); });
    await restored.getByRole("heading", { name: "Archive locked" }).waitFor();
    assert.equal(new URL(restored.url()).hash.length, 0);
    assert.equal(await restored.evaluate(async () => (await fetch("/api/v1/archive")).status), 401);
    const second = start(executable, env);
    processes.push(second);
    const reopen = await primary.next("launch");
    assert.equal((await second.exited).code, 0);
    assert.equal(new URL(reopen.url).origin === expected.origin, true);
    await open(context, reopen.url);

    primary.send({ op: "shutdown" });
    assert.equal((await primary.exited).code, 0);
    await assert.rejects(status(launch.url, "/api/v1/archive", { Authorization: authorization }));
    const restarted = start(executable, env);
    processes.push(restarted);
    const next = await restarted.next("launch");
    assert.equal(new URL(next.url).origin === expected.origin, false);
    assert.equal(await status(next.url, "/api/v1/archive", { Authorization: authorization }), 401);
    const fresh = await open(context, next.url);
    await fresh.waitForFunction(() => navigator.serviceWorker.controller?.scriptURL === location.origin + "/media-worker.js");
    restarted.send({ op: "shutdown" });
    assert.equal((await restarted.exited).code, 0);
  } finally {
    await context?.close();
    proxy.closeAllConnections();
    await new Promise(resolve => proxy.close(() => resolve()));
    for (const backend of processes) backend.kill();
    await Promise.allSettled(processes.map(backend => backend.exited));
    await workspace.remove();
  }
});

test("browser Telegram setup and independent account recovery use protected test sessions", {
  skip: process.platform !== "win32",
  timeout: 120_000,
}, async () => {
  const { readdir, readFile, rename } = require("node:fs/promises");
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-w2-"));
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
  };
  const processes = [];
  const fixture = () => {
    const backend = start(executable, env);
    processes.push(backend);
    return backend;
  };
  let browser;
  let phase = "opening synthetic registration";
  try {
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext();
    const backend = fixture();
    const launch = await backend.next("launch");
    let page = await open(context, launch.url);
    assert.equal(await status(launch.url, "/api/v1/telegram/setup"), 401);
    await page.getByRole("button", { name: "Settings" }).click();
    const hash = "a18f4c02a18f4c02a18f4c02a18f4c02";
    await page.getByLabel("Application API ID").fill("1001");
    await page.getByLabel("Application API hash").fill(hash);
    await page.getByRole("button", { name: "Save registration" }).click();
    await page.getByText("Telegram application registration is configured.").waitFor();
    assert.equal(await page.getByText(hash, { exact: true }).count(), 0);

    async function add(name) {
      await page.getByLabel("Account label").fill(name);
      await page.getByRole("button", { name: "Add account" }).click();
      const account = page.getByRole("article", { name, exact: true });
      await account.waitFor();
      return account;
    }

    async function phone(account, number) {
      await account.getByLabel("Telegram phone number").fill(number);
      await account.getByRole("button", { name: "Request login code" }).click();
    }

    async function submitCode(account, code) {
      await account.getByLabel("Login code").fill(code);
      await account.getByRole("button", { name: "Verify code" }).click();
    }

    phase = "running two independent login challenges";
    let first = await add("Fixture A");
    let second = await add("Fixture B");
    await phone(first, "+15550100001");
    await first.getByText("Enter the code from Telegram.").waitFor();
    await submitCode(first, "12345");
    await first.getByText("Telegram rejected this code.", { exact: false }).waitFor();
    await submitCode(first, "00000");
    await first.getByText("This code has expired.", { exact: false }).waitFor();
    await first.getByRole("button", { name: "Resend by SMS" }).click();
    await first.getByText("Enter the code from SMS.").waitFor();
    await submitCode(first, "111111");
    await first.getByLabel("Telegram two-factor password").waitFor();
    await phone(second, "+15550100002");
    await second.getByText("Enter the code from Telegram.").waitFor();
    await submitCode(second, "22222");
    await second.getByText("Telegram connected").waitFor();

    phase = "resuming the same password challenge after tab closure";
    await page.close();
    const reopening = fixture();
    const nextLaunch = await backend.next("launch");
    assert.equal((await reopening.exited).code, 0);
    page = await open(context, nextLaunch.url);
    await page.getByRole("button", { name: "Settings" }).click();
    first = page.getByRole("article", { name: "Fixture A", exact: true });
    second = page.getByRole("article", { name: "Fixture B", exact: true });
    await first.getByLabel("Telegram two-factor password").fill("wrong fixture password");
    await first.getByRole("button", { name: "Verify password" }).click();
    await first.getByText("Telegram rejected this password.", { exact: false }).waitFor();
    await first.getByLabel("Telegram two-factor password").fill("synthetic fixture only");
    await first.getByRole("button", { name: "Verify password" }).click();
    await first.getByText("Telegram connected").waitFor();
    await second.getByText("Telegram connected").waitFor();
    phase = "discovering same-name chats and retaining a stale selection draft";
    await page.getByRole("button", { name: "Discover chats" }).click();
    await page.getByLabel("Telegram account").selectOption({ label: "Fixture A" });
    await page.getByRole("button", { name: "Find chats", exact: true }).click();
    await page.getByRole("heading", { name: "Sketchbook", exact: true }).first().waitFor();
    assert.equal(await page.getByRole("heading", { name: "Sketchbook", exact: true }).count(), 2);
    await page.getByRole("button", { name: "Load more from Telegram" }).click();
    await page.getByRole("heading", { name: "Later discovery", exact: true }).waitFor();
    await page.getByLabel("Find by name").fill("Sketch");
    await page.getByRole("heading", { name: "Later discovery", exact: true }).waitFor({ state: "hidden" });

    const group = page.getByRole("listitem").filter({ hasText: "Fixture A · group" });
    const channel = page.getByRole("listitem").filter({ hasText: "Fixture A · channel" });
    let inFlight;
    let sent;
    const held = new Promise(resolve => { sent = resolve; });
    await page.route("**/telegram/accounts/*/selection", route => {
      inFlight = route;
      sent();
    }, { times: 1 });
    await group.getByRole("button", { name: "Select for capture" }).click();
    const pressed = page.getByRole("button", { name: "Save selection" }).click();
    await held;

    const competing = fixture();
    const otherLaunch = await backend.next("launch");
    assert.equal((await competing.exited).code, 0);
    const otherPage = await open(context, otherLaunch.url);
    await otherPage.getByRole("button", { name: "Discover chats" }).click();
    await otherPage.getByLabel("Telegram account").selectOption({ label: "Fixture A" });
    await otherPage.getByRole("listitem").filter({ hasText: "Fixture A · channel" })
      .getByRole("button", { name: "Select for capture" }).click();
    await otherPage.getByRole("button", { name: "Save selection" }).click();
    await otherPage.getByText("Desired 1 · Applied 1", { exact: false }).waitFor();
    await inFlight.continue();
    await pressed;
    await page.getByText("Your draft is still available.", { exact: false }).waitFor();
    await channel.getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    await page.getByRole("button", { name: "Reapply selection" }).click();
    await page.getByText("Desired 2 · Applied 2", { exact: false }).waitFor();
    await group.getByRole("button", { name: "Stop capturing this chat" }).click();
    await page.getByRole("button", { name: "Save selection" }).click();
    await page.getByText("Desired 3 · Applied 3", { exact: false }).waitFor();
    await group.getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Save selection" }).click();
    await page.getByText("Desired 4 · Applied 4", { exact: false }).waitFor();

    await page.getByLabel("Telegram account").selectOption({ label: "Fixture B" });
    await page.getByRole("button", { name: "Find chats", exact: true }).click();
    const otherGroup = page.getByRole("listitem").filter({ hasText: "Fixture B · group" });
    await otherGroup.getByRole("button", { name: "Select for capture" }).waitFor();
    await page.getByText("Desired 0 · Applied 0", { exact: false }).waitFor();
    await otherPage.close();
    await page.getByRole("button", { name: "Settings" }).click();
    await first.getByRole("button", { name: "Pause capture" }).click();
    await first.getByText("Capture paused").waitFor();

    phase = "checking cancelled and unsupported attempts";
    const late = await add("Fixture late");
    await phone(late, "+15550100003");
    await late.getByText("Waiting for Telegram…").waitFor();
    await late.getByRole("button", { name: "Cancel login" }).click();
    await late.getByText("Waiting for Telegram to revoke this session.").waitFor();
    await late.getByRole("button", { name: "Request login code" }).waitFor();
    assert.equal(await late.getByText("Telegram connected").count(), 0);

    const unsupported = await add("Fixture unsupported");
    await phone(unsupported, "+15550100009");
    await unsupported.getByText("This Telegram login method is unavailable here.", { exact: false }).waitFor();
    await unsupported.getByRole("button", { name: "Cancel login" }).click();
    await unsupported.getByRole("button", { name: "Request login code" }).waitFor();

    phase = "checking protected state and restarting the backend";
    const privateRoot = join(env.TV_W1_ROOT, "protected");
    const [archiveIdentity] = await readdir(privateRoot);
    const credentials = join(privateRoot, archiveIdentity);
    const files = await readdir(credentials);
    assert.equal(files.filter(item => item.startsWith("session-")).length, 2);
    for (const file of files.filter(item => item.endsWith(".dpapi"))) {
      const bytes = await readFile(join(credentials, file));
      assert.equal(bytes.includes(Buffer.from(hash)), false);
      assert.equal(bytes.includes(Buffer.alloc(256, 0x4d)), false);
    }
    backend.kill();
    await backend.exited;
    const restarted = fixture();
    const after = await restarted.next("launch");
    await page.close();
    page = await open(context, after.url);
    await page.getByRole("button", { name: "Settings" }).click();
    first = page.getByRole("article", { name: "Fixture A", exact: true });
    second = page.getByRole("article", { name: "Fixture B", exact: true });
    await first.getByText("Capture paused").waitFor();
    await second.getByText("Telegram connected").waitFor();

    await page.getByRole("button", { name: "Discover chats" }).click();
    await page.getByLabel("Telegram account").selectOption({ label: "Fixture A" });
    await page.getByText("Desired 4 · Applied 4", { exact: false }).waitFor();
    await page.getByRole("listitem").filter({ hasText: "Fixture A · group" })
      .getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    assert.ok(await page.getByRole("button", { name: "Find chats", exact: true }).isDisabled());
    await page.getByRole("button", { name: "Settings" }).click();

    phase = "leaving the second account connected during revocation retry";
    page.once("dialog", dialog => dialog.accept());
    await first.getByRole("button", { name: "Disconnect", exact: true }).click();
    await first.getByText("Telegram has not confirmed revocation.", { exact: false }).waitFor();
    await second.getByText("Telegram connected").waitFor();
    await first.getByRole("button", { name: "Retry revocation" }).click();
    await first.getByRole("button", { name: "Request login code" }).waitFor();
    await second.getByText("Telegram connected").waitFor();

    restarted.send({ op: "shutdown" });
    assert.equal((await restarted.exited).code, 0);

    phase = "recovering the archive without the old protected session directory";
    await rename(privateRoot, join(workspace.path, "disposable-protected-source"));
    const restored = fixture();
    const recovery = await restored.next("launch");
    page = await open(context, recovery.url);
    await page.getByRole("button", { name: "Settings" }).click();
    await page.getByText("Windows could not unlock the saved registration.", { exact: false }).waitFor();
    second = page.getByRole("article", { name: "Fixture B", exact: true });
    await second.getByText("Sign in again to restore access to this account.", { exact: false }).waitFor();
    assert.equal(await second.getByText("Telegram connected").count(), 0);
    await page.getByLabel("Application API ID").fill("1001");
    await page.getByLabel("Application API hash").fill(hash);
    await page.getByRole("button", { name: "Save registration" }).click();
    await phone(second, "+15550100002");
    await second.getByText("Enter the code from Telegram.").waitFor();
    await submitCode(second, "22222");
    await second.getByText("Telegram connected").waitFor();
    restored.send({ op: "shutdown" });
    assert.equal((await restored.exited).code, 0);
    console.log("Windows DPAPI account recovery, 2FA/resend, cancellation, revocation retry, and fresh login passed.");
  } catch (error) {
    throw new Error(`Protected account fixture failed during ${phase}`, { cause: error });
  } finally {
    await browser?.close();
    for (const backend of processes) backend.kill();
    await Promise.allSettled(processes.map(backend => backend.exited));
    await workspace.remove();
  }
});

function replayPath(cursor) {
  return "/api/v1/events?" + new URLSearchParams({
    archive: cursor.archive,
    epoch: cursor.epoch,
    workspace: String(cursor.workspace),
    sequence: String(cursor.sequence),
  });
}

async function authorizedPage(context, launch) {
  let incoming;
  const page = await open(context, launch.url, request => { incoming = request; });
  const headers = await incoming;
  const authorization = await headers.headerValue("authorization");
  assert.ok(authorization?.startsWith("Bearer "), "fixture acquired a scoped tab grant");
  const response = await headers.response();
  const { cursor } = await response.json();
  return { page, authorization, cursor };
}

function streamAt(origin, cursor, authorization) {
  const { host, port } = new URL(origin);
  return new Promise((resolve, reject) => {
    const connection = request({
      hostname: "127.0.0.1", port, path: replayPath(cursor),
      headers: { Host: host, Authorization: authorization },
    }, resolve);
    connection.setTimeout(10_000, () => connection.destroy(new Error("Fixture stream did not respond")));
    connection.once("error", () => reject(new Error("Could not open fixture replay")));
    connection.end();
  });
}

function matchingFrame(body, predicate) {
  return new Promise((resolve, reject) => {
    let text = "";
    const deadline = setTimeout(() => {
      body.destroy();
      reject(new Error("Expected replay frame did not arrive"));
    }, 8_000);
    body.on("data", chunk => {
      text += chunk.toString();
      if (text.length > 16_384) {
        clearTimeout(deadline);
        body.destroy();
        reject(new Error("Unexpected fixture replay volume"));
      } else if (predicate(text)) {
        clearTimeout(deadline);
        body.destroy();
        resolve(text);
      }
    });
    body.once("error", () => {
      clearTimeout(deadline);
      reject(new Error("Fixture replay disconnected"));
    });
  });
}

test("retained replay crosses a process restart and resnapshots an expired stream", {
  skip: process.platform !== "win32",
  timeout: 90_000,
}, async () => {
  const { finished } = require("node:stream/promises");
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-replay-"));
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
  };
  const processes = [];
  const sockets = [];
  const fixture = () => {
    const backend = start(executable, env);
    processes.push(backend);
    return backend;
  };
  let browser;
  let phase = "starting replay fixture";
  try {
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext();
    const backend = fixture();
    const launch = await backend.next("launch");
    const first = await authorizedPage(context, launch);
    await first.page.getByRole("button", { name: /Field Notes/ }).click();
    await first.page.getByRole("button", { name: "Select for capture" }).click();
    await first.page.getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    backend.send({ op: "commit", text: "Replay survives the backend restart" });
    await backend.next("commit");
    await first.page.getByRole("region", { name: "Conversation" }).getByText("Replay survives the backend restart", { exact: true }).waitFor();

    phase = "manual retry and recording an interrupted claim";
    backend.send({ op: "seed_work", crashed: false });
    await backend.next("work");
    await first.page.getByRole("button", { name: "Capture status" }).click();
    await first.page.getByText("Source unavailable", { exact: true }).waitFor();
    await first.page.getByRole("button", { name: "Retry", exact: true }).click();
    await first.page.getByRole("listitem").filter({ hasText: "Save original media" }).getByText("Ready", { exact: true }).waitFor();
    backend.send({ op: "seed_work", crashed: true });
    await backend.next("work");
    await first.page.getByText("Running", { exact: true }).waitFor();

    phase = "replaying with a new grant and the original cursor";
    backend.kill();
    await backend.exited;
    await first.page.close();
    const restarted = fixture();
    const fresh = await restarted.next("launch");
    const second = await authorizedPage(context, fresh);
    assert.equal(second.cursor.archive === first.cursor.archive, true, "archive identity survives");
    assert.equal(second.cursor.epoch === first.cursor.epoch, true, "healthy restart preserves its epoch");
    assert.ok(second.cursor.sequence > first.cursor.sequence);

    const replay = await streamAt(fresh.url, first.cursor, second.authorization);
    sockets.push(replay);
    assert.equal(replay.statusCode, 200);
    const frame = await matchingFrame(replay, text => text.includes("event: archive\n") && text.includes("\n\n"));
    assert.ok(frame.includes(`id: ${first.cursor.sequence + 1}\n`), "replay starts after the supplied mark");
    assert.equal(await status(fresh.url, replayPath({ ...first.cursor, workspace: 2 }), {
      Authorization: second.authorization,
    }), 403);
    assert.equal(await status(fresh.url, replayPath({ ...first.cursor, epoch: "bad" }), {
      Authorization: second.authorization,
    }), 400);
    assert.equal(await status(fresh.url, replayPath({ ...first.cursor, sequence: Number.MAX_SAFE_INTEGER }), {
      Authorization: second.authorization,
    }), 409);

    await second.page.getByRole("button", { name: "Capture status" }).click();
    await second.page.getByText("Retry scheduled", { exact: true }).waitFor();
    await second.page.getByRole("button", { name: "Back to archive" }).click();
    await second.page.getByRole("button", { name: /Field Notes/ }).click();
    await second.page.getByRole("region", { name: "Conversation" }).getByText("Replay survives the backend restart", { exact: true }).waitFor();

    phase = "resnapshotting a rotated epoch without losing the conversation";
    restarted.send({ op: "rotate_stream" });
    await restarted.next("rotated");
    await second.page.getByText("The archive view refreshed after a gap in live updates.").waitFor();
    await second.page.getByRole("region", { name: "Conversation" }).getByText("Replay survives the backend restart", { exact: true }).waitFor();
    assert.equal(await status(fresh.url, replayPath(first.cursor), { Authorization: second.authorization }), 410);

    phase = "enforcing stream limits and revoking existing streams";
    const current = await second.page.evaluate(async authorization => {
      const response = await fetch("/api/v1/archive", { headers: { Authorization: authorization } });
      return (await response.json()).cursor;
    }, second.authorization);
    const openStreams = [];
    for (let i = 0; i < 3; i += 1) {
      const active = await streamAt(fresh.url, current, second.authorization);
      assert.equal(active.statusCode, 200);
      sockets.push(active);
      active.resume();
      openStreams.push(finished(active));
    }
    assert.equal(await status(fresh.url, replayPath(current), { Authorization: second.authorization }), 429);
    await second.page.getByRole("button", { name: "Lock tab" }).click();
    await second.page.getByRole("heading", { name: "Archive locked" }).waitFor();
    await Promise.all(openStreams);
    assert.equal(await status(fresh.url, replayPath(current), { Authorization: second.authorization }), 401);
    restarted.send({ op: "shutdown" });
    assert.equal((await restarted.exited).code, 0);
    console.log("Persisted browser replay, interrupted work, resnapshot, and revoked stream limits passed.");
  } catch (error) {
    throw new Error(`Durable replay fixture failed during ${phase}`, { cause: error });
  } finally {
    for (const body of sockets) body.destroy();
    await browser?.close();
    for (const backend of processes) backend.kill();
    await Promise.allSettled(processes.map(backend => backend.exited));
    await workspace.remove();
  }
});


test("selected accounts receive live observations and history through the Windows backend", {
  skip: process.platform !== "win32",
  timeout: 100_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-capture-"));
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
    TV_W2_CAPTURE: "1",
    TV_W2_READER: "1",
    TV_W2_MEDIA: "1",
  };
  const processes = [];
  function fixture() {
    const backend = start(executable, env);
    processes.push(backend);
    return backend;
  }
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext();
    const backend = fixture();
    const launch = await backend.next("launch");
    const authorized = await authorizedPage(context, launch);
    let page = authorized.page;
    await page.getByRole("button", { name: "Settings" }).click();
    await page.getByLabel("Application API ID").fill("1001");
    await page.getByLabel("Application API hash").fill("a18f4c02a18f4c02a18f4c02a18f4c02");
    await page.getByRole("button", { name: "Save registration" }).click();
    await page.getByText("Telegram application registration is configured.").waitFor();
    for (const [name, phone] of [["Pine", "+15550100001"], ["Cedar", "+15550100002"]]) {
      await page.getByLabel("Account label").fill(name);
      await page.getByRole("button", { name: "Add account" }).click();
      const account = page.getByRole("article", { name, exact: true });
      await account.getByLabel("Telegram phone number").fill(phone);
      await account.getByRole("button", { name: "Request login code" }).click();
      await account.getByLabel("Login code").fill("22222");
      await account.getByRole("button", { name: "Verify code" }).click();
      await account.getByText("Telegram connected").waitFor();
    }

    await page.getByRole("button", { name: "Discover chats" }).click();
    for (const name of ["Pine", "Cedar"]) {
      await page.getByLabel("Telegram account").selectOption({ label: name });
      await page.getByRole("button", { name: "Find chats", exact: true }).click();
      await page.getByRole("listitem").filter({ hasText: name + " · group" })
        .getByRole("button", { name: "Select for capture" }).click();
      await page.getByRole("button", { name: "Save selection" }).click();
    }
    await page.getByRole("button", { name: "Back to archive" }).click();
    async function checkConversation(name, account, otherAccount) {
      await page.getByLabel("Archive account").selectOption({ label: name });
      const navigation = page.getByRole("navigation", { name: "Chats" });
      await navigation.getByRole("button", { name: new RegExp("Sketchbook " + name + " · Selected") }).click();
      const timeline = page.getByRole("list", { name: "Archived messages" });
      await timeline.getByText("Live fixture text for account " + account).waitFor();
      await timeline.getByText("History fixture text for account " + account).waitFor();
      await timeline.locator('[data-message$=":125"]').getByText("Deleted in Telegram", { exact: true }).waitFor();
      assert.equal(await timeline.getByText("Live fixture text for account " + otherAccount).count(), 0);
    }
    await checkConversation("Pine", 2, 3);
    const deleted = page.locator('[data-message$=":125"]');
    assert.equal(await deleted.getByText("abc", { exact: true }).count(), 0);
    await deleted.getByRole("button", { name: "View captured history" }).click();
    const history = page.getByRole("complementary", { name: "Conversation context" });
    const observations = history.getByRole("list", { name: "Captured observations" });
    await observations.getByText("Original unavailable", { exact: true }).waitFor();
    assert.deepEqual(await observations.locator(".message-body").allTextContents(), ["abc", "abc123", "abc"]);
    assert.equal(await observations.getByText("older-original.txt", { exact: true }).count(), 1);
    try {
      await observations.getByText("Verified original", { exact: true }).waitFor();
    } catch {
      const state = await page.evaluate(async bearer => {
        const response = await fetch("/api/v1/work?account=2", { headers: { Authorization: bearer } });
        if (!response.ok) return { status: response.status };
        const jobs = await response.json();
        return { media: jobs.filter(job => job.kind === "media").map(({ status, condition, progress }) => ({ status, condition, progress })) };
      }, authorized.authorization).catch(() => ({ unavailable: true }));
      assert.fail("Retained original was not visible. Synthetic work state " + JSON.stringify(state));
    }
    await history.getByRole("button", { name: "Back to conversation" }).click();

    await page.getByRole("button", { name: "Search this chat" }).click();
    const search = page.getByRole("region", { name: "Search results" });
    await search.getByLabel("Search words").fill("abc123");
    await search.getByRole("button", { name: "Search", exact: true }).click();
    await search.getByText("No matching messages.").waitFor();
    const searchRoute = "**/api/v1/reader/accounts/2/search";
    const failSubmittedSearch = route => route.request().postDataJSON()?.text === "abc"
      ? route.fulfill({ status: 503 })
      : route.continue();
    await page.route(searchRoute, failSubmittedSearch);
    const backgroundSearch = page.waitForResponse(response =>
      new URL(response.url()).pathname === "/api/v1/reader/accounts/2/search"
      && response.request().postDataJSON()?.text === "abc123");
    backend.send({ op: "rotate_stream" });
    await backend.next("rotated");
    assert.equal((await backgroundSearch).status(), 200);
    await search.getByLabel("Search words").fill("abc");
    await search.getByRole("button", { name: "Search", exact: true }).click();
    await search.getByRole("alert").getByText("Search failed. Try again.").waitFor();
    await page.unroute(searchRoute, failSubmittedSearch);
    await search.getByRole("button", { name: "Search", exact: true }).click();
    const hit = search.getByRole("button", { name: /Deleted in Telegram.*abc/ });
    await hit.click();
    await history.getByText("Search match", { exact: false }).waitFor();
    await page.getByRole("button", { name: "Back to search results" }).click();
    await hit.waitFor();
    assert.equal(await search.getByLabel("Search words").inputValue(), "abc");
    await search.getByRole("button", { name: "Back to archive" }).click();

    const fromPine = page.route("**/api/v1/reader/accounts/2/chats", async route => {
      await blockedRoster;
      await route.continue().catch(() => {});
    });
    let releaseRoster;
    const blockedRoster = new Promise(resolve => { releaseRoster = resolve; });
    await fromPine;
    await page.getByLabel("Archive account").selectOption({ label: "Sample account" });
    const heldRoster = page.waitForRequest(request => new URL(request.url()).pathname === "/api/v1/reader/accounts/2/chats");
    await page.getByLabel("Archive account").selectOption({ label: "Pine" });
    await heldRoster;
    await page.getByRole("status").filter({ hasText: "Loading chats…" }).waitFor();
    await checkConversation("Cedar", 3, 2);
    releaseRoster();
    await page.unroute("**/api/v1/reader/accounts/2/chats");
    assert.equal(await page.getByRole("navigation").getByRole("button", { name: /Sketchbook Pine/ }).count(), 0);

    const measuredBackfill = [];
    for (const [label, id] of [["Pine", 2], ["Cedar", 3]]) {
      await page.getByLabel("Archive account").selectOption({ label });
      const finished = page.waitForResponse(async response => {
        const url = new URL(response.url());
        if (url.pathname !== "/api/v1/work" || url.searchParams.get("account") !== String(id) || !response.ok()) return false;
        const jobs = await response.json().catch(() => []);
        return jobs.some(job => job.kind === "backfill" && job.status === "complete");
      });
      await page.getByRole("button", { name: "Capture status", exact: true }).click();
      const jobs = await (await finished).json();
      const scoped = jobs.filter(job => job.kind === "backfill" && job.status === "complete");
      const row = page.getByRole("region", { name: "Capture status" }).getByRole("listitem")
        .filter({ hasText: "Capture earlier messages" });
      await row.getByText("Complete", { exact: true }).waitFor();
      assert.ok(scoped.every(job => job.account === id && job.progress > 0));
      measuredBackfill.push({ account: label, completedJobs: scoped.length, committedProgress: scoped.map(job => job.progress) });
      await page.getByRole("button", { name: "Back to archive" }).click();
    }
    console.log(JSON.stringify({ evidence: "two-account-backfill", accounts: measuredBackfill }));
    await page.getByRole("button", { name: "Settings" }).click();
    const pine = page.getByRole("article", { name: "Pine", exact: true });
    await pine.getByText("Receiving Telegram updates").waitFor();
    await pine.getByText("Archive coverage is unverified.", { exact: false }).waitFor();

    backend.kill();
    await backend.exited;
    const restarted = fixture();
    await page.close();
    page = await open(context, (await restarted.next("launch")).url);
    await checkConversation("Pine", 2, 3);
    await checkConversation("Cedar", 3, 2);
    await page.getByRole("button", { name: "Settings" }).click();
    const pineAccount = page.getByRole("article", { name: "Pine", exact: true });
    const cedarAccount = page.getByRole("article", { name: "Cedar", exact: true });
    await pineAccount.getByRole("button", { name: "Pause capture" }).click();
    await pineAccount.getByText("Capture paused").waitFor();
    await cedarAccount.getByText("Receiving Telegram updates").waitFor();
    await pineAccount.getByRole("button", { name: "Resume capture" }).click();

    await pineAccount.getByRole("button", { name: "Pause capture" }).waitFor();
    const disconnect = pineAccount.getByRole("button", { name: "Disconnect", exact: true }).and(page.locator("button:enabled"));
    async function confirmDisconnect(accept) {
      await disconnect.waitFor();
      const handled = page.waitForEvent("dialog").then(dialog => accept ? dialog.accept() : dialog.dismiss());
      await Promise.all([handled, disconnect.press("Enter")]);
    }
    await confirmDisconnect(false);
    await pineAccount.getByText("Telegram connected").waitFor();
    await confirmDisconnect(true);
    const revocation = pineAccount.getByRole("button", { name: "Retry revocation" });
    await revocation.waitFor();
    await revocation.click();
    await pineAccount.getByRole("button", { name: "Request login code" }).waitFor();
    await cedarAccount.getByText("Receiving Telegram updates").waitFor();
    await page.getByRole("button", { name: "Back to archive" }).click();
    await checkConversation("Pine", 2, 3);
    restarted.send({ op: "shutdown" });
    assert.equal((await restarted.exited).code, 0);
  } finally {
    await browser?.close();
    for (const backend of processes) backend.kill();
    await Promise.allSettled(processes.map(backend => backend.exited));
    await workspace.remove();
  }
});



test("retained originals authorize native Edge media, ranges, downloads and revocation", {
  skip: process.platform !== "win32",
  timeout: 120_000,
}, async () => {
  const { readFile, writeFile } = require("node:fs/promises");
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-media-"));
  const releaseMedia = join(workspace.path, "resume-media");
  const verifyService = process.env.TV_W1_VERIFY_SERVICE === "1";
  const env = {
    ...process.env,
    TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
    TV_W2_CAPTURE: "1",
    TV_W2_MEDIA: "1",
    TV_W2_MEDIA_RELEASE: releaseMedia,
    TV_W1_NATIVE_DESKTOP: verifyService ? "1" : "0",
  };
  let browser;
  const backend = start(executable, env);
  const opened = [];
  let phase = "launching the retained media fixture";
  function serviceAction(action) {
    const script = join(__dirname, "../../scripts/windows/test-service-fixture.ps1");
    execFileSync("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
      "-FixtureProcessId", String(backend.pid), "-Action", action], {
      encoding: "utf8", windowsHide: true, timeout: 25_000,
    });
  }
  function read(origin, path, headers, method = "GET") {
    const { host, port } = new URL(origin);
    return new Promise((resolve, reject) => {
      const connection = request({
        hostname: "127.0.0.1", port, method, path, headers: { Host: host, ...headers },
      }, answer => {
        opened.push(answer);
        resolve(answer);
      });
      connection.setTimeout(8_000, () => connection.destroy(new Error("Media endpoint timed out")));
      connection.on("error", reject);
      connection.end();
    });
  }
  async function body(response) {
    const chunks = [];
    for await (const chunk of response) chunks.push(chunk);
    return Buffer.concat(chunks);
  }
  try {
    let launch = await backend.next("launch");
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext({ acceptDownloads: true });
    let { page, authorization } = await authorizedPage(context, launch);
    let auth = { Authorization: authorization };
    const audioLength = 2 * 512 * 1024 + 8_192;
    const attachmentLength = 16 * 1024 * 1024 + 167;

    phase = "capturing selected synthetic originals";
    await page.getByRole("button", { name: "Settings" }).click();
    await page.getByLabel("Application API ID").fill("1001");
    await page.getByLabel("Application API hash").fill("a18f4c02a18f4c02a18f4c02a18f4c02");
    await page.getByRole("button", { name: "Save registration" }).click();
    await page.getByText("Telegram application registration is configured.").waitFor();
    await page.getByLabel("Account label").fill("Pine");
    await page.getByRole("button", { name: "Add account" }).click();
    const account = page.getByRole("article", { name: "Pine", exact: true });
    await account.getByLabel("Telegram phone number").fill("+15550100001");
    await account.getByRole("button", { name: "Request login code" }).click();
    await account.getByLabel("Login code").fill("22222");
    await account.getByRole("button", { name: "Verify code" }).click();
    await account.getByText("Telegram connected").waitFor();
    if (verifyService) {
      await page.getByLabel("Account label").fill("Cedar");
      await page.getByRole("button", { name: "Add account" }).click();
      const cedar = page.getByRole("article", { name: "Cedar", exact: true });
      await cedar.getByLabel("Telegram phone number").fill("+15550100002");
      await cedar.getByRole("button", { name: "Request login code" }).click();
      await cedar.getByLabel("Login code").fill("22222");
      await cedar.getByRole("button", { name: "Verify code" }).click();
      await cedar.getByText("Telegram connected").waitFor();
      await cedar.getByRole("button", { name: "Pause capture" }).click();
      await cedar.getByText("Capture paused").waitFor();
    }
    await page.getByRole("button", { name: "Discover chats" }).click();
    await page.getByLabel("Telegram account").selectOption({ label: "Pine" });
    await page.getByRole("button", { name: "Find chats", exact: true }).click();
    await page.getByRole("listitem").filter({ hasText: "Pine · group" })
      .getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Save selection" }).click();
    await page.getByLabel("Archive account").selectOption({ label: "Pine" });
    await page.getByRole("button", { name: "Capture status" }).click();
    phase = "deselecting and resuming an original with durable progress";
    async function requireMediaJob(matches) {
      const deadline = Date.now() + 12_000;
      while (Date.now() < deadline) {
        const response = await read(launch.url, "/api/v1/work?account=2", auth);
        assert.equal(response.statusCode, 200);
        const jobs = JSON.parse((await body(response)).toString("utf8"));
        const job = jobs.find(item => matches(item, jobs));
        if (job) return job;
        await new Promise(resolve => setTimeout(resolve, 25));
      }
      assert.fail("Expected media job status and progress");
    }
    const running = await requireMediaJob((job, jobs) =>
      jobs.some(item => item.original?.mime === "audio/wav") &&
      job.kind === "media" && job.status === "running" && job.progress === 4);
    if (verifyService) {
      phase = "cancelling Stop while a selected original is downloading";
      serviceAction("Cancel");
      assert.equal(await status(launch.url, "/api/v1/archive", auth), 200);
      const downloading = await requireMediaJob(job => job.id === running.id && job.status === "running");
      assert.ok(!downloading.original);

      phase = "stopping the resident service with active work";
      const oldLaunch = launch;
      serviceAction("Stop");
      await assert.rejects(status(oldLaunch.url, "/api/v1/archive", auth));
      const reopenedWhileStopped = start(executable, env);
      assert.equal((await reopenedWhileStopped.exited).code, 0);
      await assert.rejects(status(oldLaunch.url, "/api/v1/archive", auth));

      phase = "starting fresh browser access and recovering eligible work";
      serviceAction("Start");
      launch = await backend.next("launch");
      assert.equal(new URL(launch.url).origin === new URL(oldLaunch.url).origin, false);
      assert.equal(await status(launch.url, "/api/v1/archive", auth), 401);
      await page.close();
      ({ page, authorization } = await authorizedPage(context, launch));
      auth = { Authorization: authorization };
      await page.getByRole("button", { name: "Settings" }).click();
      await page.getByRole("article", { name: "Cedar", exact: true }).getByText("Capture paused").waitFor();
      await page.getByRole("article", { name: "Pine", exact: true }).getByText("Receiving Telegram updates").waitFor();
      const resumed = await requireMediaJob(job => job.id === running.id && job.status === "running");
      assert.ok(resumed.progress >= running.progress);
      assert.ok(!resumed.original);
      await page.getByRole("button", { name: "Back to archive" }).click();
      await page.getByLabel("Archive account").selectOption({ label: "Pine" });
      await page.getByRole("button", { name: "Capture status" }).click();
      console.log("Native Stop/Start preserved the paused account and resumed only the eligible incomplete original with fresh browser access.");
    }
    await page.getByRole("button", { name: "Back to archive" }).click();
    await page.getByRole("button", { name: /Sketchbook Pine/ }).click();
    await page.getByRole("button", { name: "Stop capturing this chat" }).click();
    await page.getByRole("button", { name: "Select for capture" }).waitFor();
    const paused = await requireMediaJob(job => job.id === running.id && job.status === "paused");
    assert.ok(paused.progress >= running.progress, "deselection preserved the committed media progress");
    await page.getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    await writeFile(releaseMedia, "resume synthetic original", { flag: "wx" });
    await page.getByRole("button", { name: "Capture status" }).click();
    const saveLinks = page.getByRole("link", { name: "Save original" });
    await saveLinks.nth(1).waitFor();

    phase = "checking native preview and original attachment behavior";
    const audioRow = page.getByRole("listitem").filter({ has: page.getByRole("button", { name: "Preview original" }) });
    const audioPath = await audioRow.getByRole("link", { name: "Save original" }).getAttribute("href");
    const attachmentLink = page.getByRole("listitem").filter({ has: saveLinks }).filter({ hasNot: page.getByRole("button", { name: /^(Preview original|Hide preview)$/ }) }).getByRole("link", { name: "Save original" });
    const activePath = await attachmentLink.getAttribute("href");
    assert.ok(audioPath && activePath && audioPath !== activePath);

    const preview = page.waitForResponse(response => new URL(response.url()).pathname === audioPath && response.status() === 206);
    await audioRow.getByRole("button", { name: "Preview original" }).click();
    await preview;
    await page.waitForFunction(() => document.querySelector("audio").readyState >= 1);
    const activeResponse = await read(launch.url, activePath + "?preview=1", { ...auth, Range: "bytes=0-127" });
    assert.equal(activeResponse.statusCode, 206);
    assert.equal(activeResponse.headers["content-type"], "application/octet-stream");
    assert.match(activeResponse.headers["content-disposition"], /^attachment/i);
    assert.equal(activeResponse.headers["x-content-type-options"], "nosniff");
    assert.match((await body(activeResponse)).toString("utf8"), /^<!doctype html>/);
    const [download] = await Promise.all([page.waitForEvent("download"), attachmentLink.click()]);
    assert.equal(await download.failure(), null);
    assert.match(download.suggestedFilename(), /^synthetic\.html$/);
    const retained = await readFile(await download.path());
    assert.equal(retained.length, attachmentLength);
    assert.match(retained.subarray(0, 96).toString("utf8"), /^<!doctype html>/);
    assert.equal(await page.evaluate(() => globalThis.fixtureAttachmentExecuted === true), false);
    await download.delete();

    phase = "checking range framing and explicit account ownership";
    const crossBlock = await read(launch.url, audioPath, { ...auth, Range: "bytes=524286-524291" });
    assert.equal(crossBlock.statusCode, 206);
    assert.equal(crossBlock.headers["content-range"], "bytes 524286-524291/" + audioLength);
    assert.deepEqual(await body(crossBlock), Buffer.alloc(6));
    const openEnded = await read(launch.url, audioPath, { ...auth, Range: `bytes=${audioLength - 4}-` });
    assert.equal(openEnded.statusCode, 206);
    assert.equal(openEnded.headers["content-range"], `bytes ${audioLength - 4}-${audioLength - 1}/${audioLength}`);
    assert.deepEqual(await body(openEnded), Buffer.alloc(4));
    const tag = crossBlock.headers.etag;
    assert.ok(tag, "the verified original has a strong validator");
    const matchedRange = await read(launch.url, audioPath, { ...auth, Range: "bytes=0-3", "If-Range": tag });
    assert.equal(matchedRange.statusCode, 206);
    assert.equal((await body(matchedRange)).toString("ascii"), "RIFF");
    const staleRange = await read(launch.url, audioPath, { ...auth, Range: "bytes=0-3", "If-Range": '"unrelated"' }, "HEAD");
    assert.equal(staleRange.statusCode, 200);
    assert.equal(Number(staleRange.headers["content-length"]), audioLength);
    assert.equal(staleRange.headers["content-range"], undefined);
    assert.equal((await body(staleRange)).length, 0);
    const rangedHead = await read(launch.url, audioPath, { ...auth, Range: "bytes=0-3" }, "HEAD");
    assert.equal(rangedHead.statusCode, 206);
    assert.equal(Number(rangedHead.headers["content-length"]), 4);
    assert.equal((await body(rangedHead)).length, 0);
    for (const range of ["bytes=-0", "bytes=4-1", `bytes=${audioLength}-`, "items=0-5"]) {
      const invalid = await read(launch.url, audioPath, { ...auth, Range: range });
      assert.equal(invalid.statusCode, 416);
      assert.equal(invalid.headers["content-range"], "bytes */" + audioLength);
      invalid.resume();
    }
    const suffix = await read(launch.url, activePath, { ...auth, Range: "bytes=-7" });
    assert.equal(suffix.statusCode, 206);
    assert.equal((await body(suffix)).toString("utf8"), "xxxxxxx");
    const unsatisfied = await read(launch.url, audioPath, { ...auth, Range: "bytes=0-1,4-5" });
    assert.equal(unsatisfied.statusCode, 416);
    assert.equal(unsatisfied.headers["content-range"], "bytes */" + audioLength);
    unsatisfied.resume();
    assert.equal(await status(launch.url, audioPath), 401);
    assert.equal(await status(launch.url, audioPath.replace("/accounts/2/", "/accounts/3/"), auth), 404);
    const head = await read(launch.url, audioPath, auth, "HEAD");
    assert.equal(head.statusCode, 200);
    assert.equal(Number(head.headers["content-length"]), audioLength);
    assert.equal((await body(head)).length, 0);

    const ungranted = await context.newPage();
    await ungranted.goto(new URL("/", launch.url).href);
    await ungranted.getByRole("heading", { name: "Archive locked" }).waitFor();
    const statusFromOtherTab = await ungranted.evaluate(async path => (await fetch(path)).status, audioPath);
    assert.equal(statusFromOtherTab, 401);
    await ungranted.close();

    phase = "restarting the service worker during an active reader tab";
    const session = await context.newCDPSession(page);
    try {
      let running;
      let stopped;
      const workerRunning = new Promise(resolve => { running = resolve; });
      const workerStopped = new Promise(resolve => { stopped = resolve; });
      session.on("ServiceWorker.workerVersionUpdated", ({ versions }) => {
        for (const version of versions) {
          if (version.scriptURL !== new URL("/media-worker.js", launch.url).href) continue;
          if (version.runningStatus === "running") running(version.versionId);
          if (version.runningStatus === "stopped") stopped(version.versionId);
        }
      });
      await session.send("ServiceWorker.enable");
      const versionId = await workerRunning;
      await session.send("ServiceWorker.stopWorker", { versionId });
      assert.equal(await workerStopped, versionId, "Edge stopped the registered service worker");
      const routed = page.waitForResponse(response =>
        new URL(response.url()).pathname === audioPath && response.fromServiceWorker());
      const reply = await page.evaluate(async path => {
        const response = await fetch(path, { headers: { Range: "bytes=0-3" }, cache: "no-store" });
        return { status: response.status, bytes: (await response.arrayBuffer()).byteLength };
      }, audioPath);
      await routed;
      assert.deepEqual(reply, { status: 206, bytes: 4 }, "the restarted worker asks the initiating tab for a grant");
    } finally {
      await session.detach();
    }

    phase = "revoking authorization during a bounded transfer";
    const pending = await read(launch.url, activePath, auth);
    assert.equal(pending.statusCode, 200);
    let received = 0;
    await new Promise(resolve => pending.once("data", bytes => {
      received += bytes.length;
      pending.pause();
      resolve();
    }));
    pending.on("data", bytes => { received += bytes.length; });
    const stopped = new Promise(resolve => {
      for (const event of ["end", "aborted", "close", "error"]) pending.once(event, resolve);
    });
    await page.getByRole("button", { name: "Lock tab" }).click();
    await page.getByRole("heading", { name: "Archive locked" }).waitFor();
    pending.resume();
    await stopped;
    assert.ok(received < attachmentLength, "revocation stopped further chunk admission");
    assert.equal(await status(launch.url, activePath, auth), 401);
    backend.send({ op: "shutdown" });
    assert.equal((await backend.exited).code, 0);
  } catch (error) {
    throw new Error("Retained media fixture failed while " + phase, { cause: error });
  } finally {
    for (const response of opened) response.destroy();
    await browser?.close();
    backend.kill();
    await backend.exited;
    await workspace.remove();
  }
});

test("Windows Edge reader keeps its anchor, focus and search context through live changes", {
  skip: process.platform !== "win32",
  timeout: 90_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-reader-"));
  const backend = start(executable, {
    ...process.env, TV_W1_ROOT: join(workspace.path, "profile"),
    TV_W1_PIPE_INSTANCE: randomBytes(16).toString("hex"),
  });
  let browser;
  let phase = "opening the empty conversation";
  try {
    const launch = await backend.next("launch");
    browser = await chromium.launch({ channel: "msedge" });
    const context = await browser.newContext({ viewport: { width: 1440, height: 800 } });
    const { page, authorization } = await authorizedPage(context, launch);
    const rail = page.getByRole("navigation", { name: "Chats" });
    await rail.getByRole("button", { name: /Field Notes/ }).focus();
    await page.keyboard.press("Enter");
    await page.getByText("No archived messages yet.").waitFor();
    await page.getByRole("button", { name: "Select for capture" }).click();

    await page.getByRole("button", { name: "Stop capturing this chat" }).waitFor();

    async function seed(first, count) {
      backend.send({ op: "seed_timeline", first, count });
      await backend.next("timeline");
    }

    phase = "paging a synthetic timeline";
    await seed(160, 64);
    await seed(180, 1);
    const timeline = page.getByRole("list", { name: "Archived messages" });
    await timeline.getByText("Pebble synthetic message 223", { exact: true }).waitFor();
    await timeline.getByText("Unknown time").first().waitFor();
    const anchor = timeline.locator('[data-message="1:180"]');
    await anchor.scrollIntoViewIfNeeded();
    const historyButton = anchor.getByRole("button", { name: "View captured history" });
    await historyButton.focus();
    await page.keyboard.press("Enter");
    const panel = page.getByRole("complementary", { name: "Conversation context" });
    await panel.getByRole("heading", { name: "Captured history" }).waitFor();
    assert.ok(await panel.getByRole("heading").evaluate(heading => document.activeElement === heading));
    const frame = page.getByLabel("Message timeline");
    const offset = () => anchor.evaluate(row => row.getBoundingClientRect().top - row.closest(".timeline").getBoundingClientRect().top);
    const before = await offset();

    phase = "keeping the anchor through earlier and newer commits";
    await seed(96, 64);
    await seed(224, 3);
    await page.getByRole("button", { name: "Go to newest" }).waitFor();
    assert.ok(Math.abs((await offset()) - before) <= 2);
    await panel.getByRole("button", { name: "Back to conversation" }).click();
    await page.waitForFunction(() => document.activeElement?.closest('[data-message="1:180"]') !== null);
    assert.ok(Math.abs((await offset()) - before) <= 2);
    await frame.getByRole("button", { name: "Load earlier messages" }).click();
    await timeline.getByText("Pebble synthetic message 160", { exact: true }).waitFor();
    assert.ok(await anchor.count());
    await page.getByRole("button", { name: "Go to newest" }).click();
    await timeline.getByText("Pebble synthetic message 226", { exact: true }).waitFor();

    phase = "searching without URL text and returning to the focused result";
    await page.getByRole("button", { name: "Search this chat" }).click();
    const results = page.getByRole("region", { name: "Search results" });
    await results.getByLabel("Search words").fill("Pebble 180");
    const searched = page.waitForRequest(request => new URL(request.url()).pathname.endsWith("/search"));
    await results.getByRole("button", { name: "Search", exact: true }).click();
    const searchRequest = await searched;
    assert.equal(searchRequest.method(), "POST");
    assert.equal(new URL(searchRequest.url()).search, "");
    const found = results.getByRole("button", { name: /Pebble synthetic message 180/ });
    await found.focus();
    await page.keyboard.press("Enter");
    await page.getByRole("button", { name: "Back to search results" }).waitFor();
    await page.waitForFunction(() => document.activeElement?.getAttribute("data-message") === "1:180");
    await page.getByRole("button", { name: "Back to search results" }).click();
    await page.waitForFunction(() => document.activeElement?.classList.contains("search-hit"));
    await results.getByRole("button", { name: "Back to archive" }).click();

    phase = "operating the narrow and zoomed reader with the keyboard";
    await page.setViewportSize({ width: 360, height: 720 });
    const protocol = await context.newCDPSession(page);
    await protocol.send("Emulation.setPageScaleFactor", { pageScaleFactor: 1.5 });
    assert.ok(await page.evaluate(() => visualViewport.scale > 1));
    const back = page.getByRole("button", { name: "Back to chats" });
    await back.focus();
    await page.keyboard.press("Enter");
    await rail.getByLabel("Archive account").waitFor();
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth === window.innerWidth));
    const navigation = rail.getByRole("button", { name: "Discover chats" });
    await navigation.focus();
    await page.keyboard.press("Enter");
    await page.getByRole("heading", { name: "Discover chats" }).waitFor();
    await rail.getByRole("button", { name: "Settings" }).focus();
    await page.keyboard.press("Enter");
    const diagnosticsPath = "/api/v1/reader/storage/runtime";
    assert.equal(await status(launch.url, diagnosticsPath), 401);
    const runtimeSection = page.getByText("SQLite runtime", { exact: true });
    await runtimeSection.focus();
    await page.keyboard.press("Enter");
    await page.getByText("Journal mode WAL", { exact: true }).waitFor();
    await page.getByText("Synchronous FULL", { exact: true }).waitFor();
    await page.getByText("Foreign keys enabled", { exact: true }).waitFor();
    await page.getByText("FTS5 available", { exact: true }).waitFor();
    await page.getByText("ENABLE_FTS5", { exact: true }).waitFor();
    await page.getByLabel("Theme").selectOption("dark");
    await page.waitForSelector('.archive[data-theme="dark"]');
    assert.equal(await status(launch.url, "/api/v1/reader/preferences"), 401);
    const themeResult = await page.evaluate(async bearer => {
      const response = await fetch("/api/v1/reader/preferences", { headers: { Authorization: bearer } });
      return (await response.json()).theme;
    }, authorization);
    assert.equal(themeResult, "dark");

    await page.getByRole("button", { name: "Lock tab" }).focus();
    await page.keyboard.press("Enter");
    await page.getByRole("heading", { name: "Archive locked" }).waitFor();
    assert.equal(await status(launch.url, "/api/v1/reader/accounts", { Authorization: authorization }), 401);
    backend.send({ op: "shutdown" });
    assert.equal((await backend.exited).code, 0);
    console.log("Windows Edge kept timeline and search focus after earlier and newer commits and passed a 360px, 150% visual-zoom walkthrough.");
  } catch (error) {
    throw new Error("Reader fixture failed while " + phase, { cause: error });
  } finally {
    await browser?.close();
    backend.kill();
    await backend.exited;
    await workspace.remove();
  }
});
