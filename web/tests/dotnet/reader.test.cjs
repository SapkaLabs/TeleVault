const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { createHash } = require("node:crypto");
const { once } = require("node:events");
const { readFile } = require("node:fs/promises");
const { join } = require("node:path");
const { createInterface } = require("node:readline");
const { test } = require("node:test");
const { chromium } = require("playwright");

function launchFixture() {
  const { TELEVAULT_READER_FIXTURE_DLL, TELEVAULT_READER_ASSETS, DOTNET_ROOT_X64 } = process.env;
  assert.ok(TELEVAULT_READER_FIXTURE_DLL && TELEVAULT_READER_ASSETS && DOTNET_ROOT_X64,
    "Provide the Windows test fixture, packaged reader assets and isolated x64 SDK.");
  const child = spawn(join(DOTNET_ROOT_X64, "dotnet.exe"),
    [TELEVAULT_READER_FIXTURE_DLL, TELEVAULT_READER_ASSETS], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  child.stderr.resume();
  const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
  const messages = lines[Symbol.asyncIterator]();
  const exited = once(child, "exit");
  async function next() {
    const { value, done } = await messages.next();
    if (done) throw new Error("The synthetic reader stopped during browser authorization.");
    return value;
  }
  return {
    async open(command) {
      if (command) child.stdin.write(command + "\n");
      while (true) {
        const value = await next();
        if (value.startsWith("TV_READER ")) return JSON.parse(value.slice(10)).url;
      }
    },
    async approve(code) {
      assert.match(code, /^[0-9]{8}$/);
      child.stdin.write("approve " + code + "\n");
      assert.equal(await next(), "TV_APPROVED");
    },
    async close() {
      if (child.exitCode === null && child.signalCode === null) child.stdin.end("exit\n");
      const [code] = await exited;
      assert.equal(code, 0, "Synthetic reader exit");
    },
  };
}

async function openTab(context, launch, backend) {
  const page = await context.newPage();
  page.setDefaultTimeout(12_000);
  await page.goto(launch);
  const code = await page.getByLabel("Browser approval code").textContent();
  await backend.approve(code);
  await page.getByRole("heading", { name: "Chats" }).waitFor();
  assert.equal(new URL(page.url()).hash, "");
  return page;
}

async function addAccount(page, name) {
  await page.getByLabel("Account label").fill(name);
  await page.getByRole("button", { name: "Add account" }).click();
  const account = page.getByRole("article", { name, exact: true });
  await account.waitFor();
  return account;
}

async function requestCode(account, phone) {
  await account.getByLabel("Telegram phone number").fill(phone);
  await account.getByRole("button", { name: "Request login code" }).click();
  await account.getByText("Enter the code from Telegram.").waitFor();
}

async function verifyCode(account, code) {
  await account.getByLabel("Login code").fill(code);
  await account.getByRole("button", { name: "Verify code" }).click();
}

async function selectGroup(page, account) {
  await page.getByLabel("Telegram account").selectOption({ label: account });
  await page.getByRole("button", { name: "Find chats", exact: true }).click();
  const group = page.getByRole("listitem").filter({ hasText: account + " · group" }).filter({ hasText: "Sketchbook" });
  await group.getByRole("button", { name: "Select for capture" }).click();
  await page.getByRole("button", { name: "Save selection" }).click();
  await page.getByText("Desired 1 · Applied 1", { exact: false }).waitFor();
}

test("ASP.NET reader supports protected setup, independent challenges, capture, media and browser reopen",
  { timeout: 120_000 }, async () => {
    const backend = launchFixture();
    let browser;
    let phase = "opening the synthetic reader";
    try {
      browser = await chromium.launch({ channel: "msedge", args: ["--disable-background-networking"], timeout: 15_000 });
      const context = await browser.newContext({ acceptDownloads: true });
      const firstLaunch = await backend.open();
      let page = await openTab(context, firstLaunch, backend);
      const firstOrigin = new URL(firstLaunch).origin;
      assert.equal(await page.evaluate(async () => (await fetch("/api/v1/archive", { credentials: "omit" })).status), 401);

      phase = "registering synthetic Telegram credentials";
      await page.getByRole("button", { name: "Settings" }).click();
      await page.getByLabel("Application API ID").fill("1001");
      await page.getByLabel("Application API hash").fill("ab1234cdab1234cdab1234cdab1234cd");
      await page.getByRole("button", { name: "Save registration" }).click();
      await page.getByText("Telegram application registration is configured.").waitFor();
      let first = await addAccount(page, "Fixture A");
      let second = await addAccount(page, "Fixture B");

      phase = "processing independent login challenges";
      await requestCode(first, "+15550100001");
      await verifyCode(first, "12345");
      await first.getByText("Telegram rejected this code.", { exact: false }).waitFor();
      await verifyCode(first, "00000");
      await first.getByText("This code has expired.", { exact: false }).waitFor();
      await first.getByRole("button", { name: "Resend by SMS" }).click();
      await first.getByText("Enter the code from SMS.").waitFor();
      await verifyCode(first, "111111");
      await first.getByLabel("Telegram two-factor password").waitFor();
      await requestCode(second, "+15550100002");
      await verifyCode(second, "22222");
      await second.getByText("Telegram connected").waitFor();

      phase = "resuming the same challenge in a newly authorized tab";
      await page.close();
      page = await openTab(context, await backend.open("open"), backend);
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

      phase = "discovering and selecting both account scopes";
      await page.getByRole("button", { name: "Discover chats" }).click();
      await selectGroup(page, "Fixture A");
      assert.equal(await page.getByRole("heading", { name: "Sketchbook", exact: true }).count(), 2);
      await page.getByRole("button", { name: "Load more from Telegram" }).click();
      await page.getByRole("heading", { name: "Later discovery", exact: true }).waitFor();
      await selectGroup(page, "Fixture B");
      await page.getByRole("button", { name: "Back to archive" }).click();

      phase = "reading the live capture and service-worker download";
      await page.getByLabel("Archive account").selectOption({ label: "Fixture A" });
      await page.getByRole("button", { name: /Sketchbook.*Fixture A/ }).click();
      const active = page.locator(".reader-conversation");
      await active.getByText("Pebble from Fixture A", { exact: true }).waitFor();
      await active.getByText("Earlier fixture message", { exact: true }).waitFor();
      assert.equal(await active.getByText("Pebble from Fixture B", { exact: true }).count(), 0);
      await active.getByRole("button", { name: "Preview original" }).click();
      const preview = active.getByRole("img", { name: "Synthetic.png" });
      assert.equal(await preview.evaluate(async image => {
        await image.decode();
        return image.naturalWidth;
      }), 1);
      const download = page.waitForEvent("download");
      await active.getByRole("link", { name: "Save original" }).click();
      const file = await download;
      assert.equal(file.suggestedFilename(), "Synthetic.png");
      const bytes = await readFile(await file.path());
      assert.equal(createHash("sha256").update(bytes).digest("hex"),
        "a3ddde277d24c767cf92bc0c94b6af6a36652e760d3096aea896f111b356aafa");

      phase = "switching accounts and restarting the browser authority";
      await page.getByLabel("Archive account").selectOption({ label: "Fixture B" });
      await page.getByRole("button", { name: /Sketchbook.*Fixture B/ }).click();
      await active.getByText("Pebble from Fixture B", { exact: true }).waitFor();
      assert.equal(await active.getByText("Pebble from Fixture A", { exact: true }).count(), 0);
      await page.getByRole("button", { name: "Lock tab" }).click();
      await page.getByText("Open TeleVault.exe to access your archive in a new browser tab.").waitFor();
      const restarted = await backend.open("restart");
      assert.notEqual(new URL(restarted).origin, firstOrigin);
      page = await openTab(context, restarted, backend);
      await page.getByRole("button", { name: "Settings" }).click();
      await page.getByRole("article", { name: "Fixture A", exact: true }).getByText("Telegram connected").waitFor();
      await page.getByRole("article", { name: "Fixture B", exact: true }).getByText("Telegram connected").waitFor();
    } catch {
      throw new Error("The synthetic Edge contract failed while " + phase + ".");
    } finally {
      try { await browser?.close(); }
      finally { await backend.close(); }
    }
  });
