const assert = require("node:assert/strict");
const { execFileSync, spawn } = require("node:child_process");
const { randomBytes } = require("node:crypto");
const { mkdtempDisposable } = require("node:fs/promises");
const { request } = require("node:http");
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
  ], { env, stdio: ["pipe", "pipe", "inherit"], windowsHide: true });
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

test("Windows executable path: named selection, live commit, rollback, relaunch, and restart", {
  skip: process.platform !== "win32",
  timeout: 90_000,
}, async () => {
  const executable = fixtureExecutable();
  const workspace = await mkdtempDisposable(join(tmpdir(), "televault-w1-"));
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
      body: JSON.stringify({ selected: true }),
    }), 404);
    assert.equal(await page.getByRole("button", { name: /Private chat/ }).count(), 0);
    await page.getByRole("button", { name: /Field Notes/ }).click();
    await page.getByText("No archived messages yet.").waitFor();
    await page.getByRole("button", { name: "Select for capture" }).click();
    await page.getByRole("button", { name: "Stop capturing this chat" }).waitFor();
    await page.getByText("Connected", { exact: true }).waitFor();
    initial.send({ op: "commit", text: "First durable synthetic message" });
    const committed = await initial.next("commit");
    assert.equal(committed.position, 1);
    await page.getByText("First durable synthetic message", { exact: true }).waitFor();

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
    const second = await open(context, handedOff.url);
    await second.getByRole("button", { name: /Field Notes/ }).click();
    await second.getByText("First durable synthetic message", { exact: true }).waitFor();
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
    const restarted = fixture();
    const restart = await restarted.next("launch");
    assert.equal(new URL(restart.url).origin === new URL(launch.url).origin, false, "restart uses a new origin");
    const recovered = await open(context, restart.url);
    await recovered.getByRole("button", { name: /Field Notes/ }).click();
    await recovered.getByText("First durable synthetic message", { exact: true }).waitFor();
    assert.equal(await recovered.getByText("Rolled back synthetic message", { exact: true }).count(), 0);
    restarted.send({ op: "commit", text: "Recovered checkpoint synthetic message" });
    assert.equal((await restarted.next("commit")).position, 2);
    await recovered.getByText("Recovered checkpoint synthetic message", { exact: true }).waitFor();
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
    await page.getByRole("button", { name: "Telegram accounts" }).click();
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
    await page.getByRole("button", { name: "Telegram accounts" }).click();
    first = page.getByRole("article", { name: "Fixture A", exact: true });
    second = page.getByRole("article", { name: "Fixture B", exact: true });
    await first.getByLabel("Telegram two-factor password").fill("wrong fixture password");
    await first.getByRole("button", { name: "Verify password" }).click();
    await first.getByText("Telegram rejected this password.", { exact: false }).waitFor();
    await first.getByLabel("Telegram two-factor password").fill("synthetic fixture only");
    await first.getByRole("button", { name: "Verify password" }).click();
    await first.getByText("Telegram connected").waitFor();
    await second.getByText("Telegram connected").waitFor();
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
    await page.getByRole("button", { name: "Telegram accounts" }).click();
    first = page.getByRole("article", { name: "Fixture A", exact: true });
    second = page.getByRole("article", { name: "Fixture B", exact: true });
    await first.getByText("Capture paused").waitFor();
    await second.getByText("Telegram connected").waitFor();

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
    await page.getByRole("button", { name: "Telegram accounts" }).click();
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
