const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { once } = require("node:events");
const { join } = require("node:path");
const { createInterface } = require("node:readline");
const { test } = require("node:test");
const { chromium } = require("playwright");
const { signInFixture } = require("./fixture-sign-in.cjs");

test("Viewer counts and confirms own-message cleanup in groups, channels, and direct chats", { timeout: 45_000 }, async () => {
  const { TELEVAULT_READER_FIXTURE_DLL, TELEVAULT_READER_ASSETS, DOTNET_ROOT_X64 } = process.env;
  assert.ok(TELEVAULT_READER_FIXTURE_DLL && TELEVAULT_READER_ASSETS && DOTNET_ROOT_X64, "Provide the .NET reader fixture and assets.");
  const worker = spawn(join(DOTNET_ROOT_X64, "dotnet.exe"),
    [TELEVAULT_READER_FIXTURE_DLL, "own-message-preview", TELEVAULT_READER_ASSETS], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  const exited = once(worker, "exit");
  worker.stderr.resume();
  const lines = createInterface({ input: worker.stdout });
  let browser;
  try {
    const launch = await new Promise((resolve, reject) => {
      lines.on("line", line => {
        if (line.startsWith("TV_READER ")) resolve(JSON.parse(line.slice(10)).url);
      });
      worker.once("error", reject);
      worker.once("exit", code => reject(new Error("Preview fixture exited before startup (" + code + ")")));
    });
    browser = await chromium.launch({ channel: "msedge", args: ["--disable-background-networking"] });
    const page = await browser.newPage({ viewport: { width: 1120, height: 760 } });
    page.setDefaultTimeout(9_000);
    await page.goto(launch);
    await signInFixture(page, launch);
    await page.getByRole("link", { name: "Open viewer", exact: true }).first().click();
    await page.getByRole("link", { name: /Sketchbook/ }).click();
    await page.getByRole("button", { name: "Details", exact: true }).click();
    const trigger = page.getByRole("button", { name: "Count my messages" });
    await trigger.click();
    const dialog = page.getByRole("dialog", { name: "Count my messages" });
    await dialog.getByRole("button", { name: "Count messages" }).click();
    await dialog.getByRole("status").filter({ hasText: "Telegram asked us to wait. Retrying at" }).waitFor();
    await dialog.getByRole("heading", { name: "At least 2 messages" }).waitFor();
    await dialog.getByText("Results are incomplete.", { exact: false }).waitFor();
    assert.equal(await dialog.getByRole("listitem").count(), 0);
    assert.equal(await dialog.getByText("Retained fixture message", { exact: true }).count(), 0);
    assert.equal(await dialog.getByRole("button", { name: /confirm|^remove/i }).count(), 0);

    await page.setViewportSize({ width: 390, height: 740 });
    await dialog.getByLabel("Time scope").selectOption("range");
    await dialog.getByLabel("From (UTC, inclusive)").fill("1970-01-04T00:00:00");
    await dialog.getByLabel("To (UTC, exclusive)").fill("1970-01-04T00:00:01");
    await dialog.getByRole("button", { name: "Count messages" }).click();
    await dialog.getByRole("heading", { name: "At least 1 message" }).waitFor();
    assert.equal(await dialog.getByText("Uncaptured fixture message", { exact: true }).count(), 0);
    assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth), true);
    await page.keyboard.press("Escape");
    await dialog.waitFor({ state: "hidden" });
    assert.equal(await trigger.evaluate(element => document.activeElement === element), true);
    await page.getByRole("button", { name: "Back to conversation" }).click();
    await page.locator(".conversation").getByText("Retained fixture message", { exact: true }).waitFor();

    await page.setViewportSize({ width: 1120, height: 760 });
    await page.getByRole("link", { name: /Former group/ }).click();
    await page.getByRole("button", { name: "Details", exact: true }).click();
    await trigger.click();
    await dialog.getByRole("button", { name: "Count messages" }).click();
    await dialog.getByRole("alert").filter({ hasText: "TeleVault could not confirm current membership in this group." }).waitFor();
    assert.equal(await dialog.getByRole("listitem").count(), 0);
    await dialog.getByRole("button", { name: "Close" }).click();

    await page.getByRole("link", { name: /Cleanup supergroup/ }).click();
    await page.getByRole("button", { name: "Details", exact: true }).click();
    await trigger.click();
    await dialog.getByRole("button", { name: "Count messages" }).click();
    await dialog.getByRole("heading", { name: "2 messages", exact: true }).waitFor();
    await dialog.getByRole("button", { name: "Close" }).click();
    await page.getByRole("button", { name: "Back to conversation" }).click();
    await page.getByRole("button", { name: "More actions" }).click();
    await page.getByRole("menuitem", { name: "Delete messages from the chat" }).click();
    const cleanup = page.getByRole("dialog", { name: "Delete messages from the chat" });
    await cleanup.getByRole("button", { name: "Start", exact: true }).click();
    await cleanup.getByRole("heading", { name: "Confirm removing 2 messages?" }).waitFor();
    await cleanup.getByText(/1 without a backup.+Confirm to remove them anyway/).waitFor();
    assert.equal(await cleanup.getByRole("listitem").count(), 0);
    assert.equal(await cleanup.getByText("Messages and backups", { exact: true }).count(), 0);
    await cleanup.getByRole("button", { name: "Yes, remove" }).click();
    await cleanup.getByText("Removed 0 of 2", { exact: true }).waitFor();
    await cleanup.getByText("Removed 2 of 2", { exact: true }).waitFor();
    await cleanup.getByText("Removal completed.", { exact: true }).waitFor();
    await cleanup.getByRole("button", { name: "Close" }).click();
    await page.locator(".conversation").getByText("Retained fixture message", { exact: true }).waitFor();

    for (const chat of [/Sketchbook/, /Cleanup channel/, /Cleanup direct chat/]) {
      await page.getByRole("link", { name: chat }).click();
      await page.getByRole("button", { name: "More actions" }).click();
      await page.getByRole("menuitem", { name: "Delete messages from the chat" }).click();
      await cleanup.getByRole("button", { name: "Start", exact: true }).click();
      await cleanup.getByRole("heading", { name: "Confirm removing 2 messages?" }).waitFor();
      await cleanup.getByRole("button", { name: "Yes, remove" }).click();
      await cleanup.getByText("Removed 2 of 2", { exact: true }).waitFor();
      await cleanup.getByText("Removal completed.", { exact: true }).waitFor();
      await cleanup.getByRole("button", { name: "Close" }).click();
      await page.locator(".conversation").getByText("Retained fixture message", { exact: true }).waitFor();
    }

    await page.getByRole("button", { name: "Viewer menu", exact: true }).click();
    await page.getByRole("menuitem", { name: "Find a chat to clean up" }).click();
    await page.getByRole("textbox", { name: "Find by name" }).fill("Unbacked cleanup group");
    const unbacked = page.getByRole("listitem").filter({ has: page.getByRole("heading", { name: "Unbacked cleanup group" }) });
    await unbacked.getByText(/Backup off/).waitFor();
    await unbacked.getByRole("button", { name: "Delete my messages", exact: true }).click();
    await cleanup.getByRole("button", { name: "Start", exact: true }).click();
    await cleanup.getByRole("heading", { name: "Confirm removing 2 messages?" }).waitFor();
    await cleanup.getByText(/2 without a backup.+Confirm to remove them anyway/).waitFor();
    await cleanup.getByRole("button", { name: "Yes, remove" }).click();
    await cleanup.getByText("Removed 2 of 2", { exact: true }).waitFor();
    await cleanup.getByRole("button", { name: "Close" }).click();
    await unbacked.getByText(/Backup off/).waitFor();
    await unbacked.getByRole("button", {name: "Select for capture" }).waitFor();

    await page.goBack();
    await page.getByRole("link", { name: /Sketchbook/ }).click();
    await page.getByRole("button", { name: "Details", exact: true }).click();
    await trigger.click();
    await dialog.getByLabel("Time scope").selectOption("range");
    await dialog.getByLabel("From (UTC, inclusive)").fill("1970-01-04T00:00:02");
    await dialog.getByLabel("To (UTC, exclusive)").fill("1970-01-04T00:00:03");
    await dialog.getByRole("button", { name: "Count messages" }).click();
    await dialog.getByRole("alert").filter({ hasText: /Telegram rate-limited this count. Try again after .+ UTC/ }).waitFor();
  } finally {
    try { await browser?.close(); }
    finally {
      if (worker.exitCode === null) worker.stdin.end("exit\n");
      const [code] = await exited;
      assert.equal(code, 0, "Preview fixture exited cleanly.");
    }
  }
});
