const assert = require("node:assert/strict");
const { spawn } = require("node:child_process");
const { once } = require("node:events");
const { join } = require("node:path");
const { createInterface } = require("node:readline");
const { test } = require("node:test");
const { chromium } = require("playwright");
const { signInFixture } = require("./fixture-sign-in.cjs");

test("Viewer reopens archived group profiles after the worker restarts", { timeout: 45_000 }, async () => {
  const { TELEVAULT_READER_FIXTURE_DLL, TELEVAULT_READER_ASSETS, DOTNET_ROOT_X64 } = process.env;
  assert.ok(TELEVAULT_READER_FIXTURE_DLL && TELEVAULT_READER_ASSETS && DOTNET_ROOT_X64,
    "Provide the synthetic reader fixture, assets and .NET SDK.");
  const worker = spawn(join(DOTNET_ROOT_X64, "dotnet.exe"),
    [TELEVAULT_READER_FIXTURE_DLL, "own-message-preview", TELEVAULT_READER_ASSETS], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  const exited = once(worker, "exit");
  worker.stderr.resume();
  const lines = createInterface({ input: worker.stdout })[Symbol.asyncIterator]();
  async function launchUrl() {
    for (let next = await lines.next(); !next.done; next = await lines.next()) {
      if (next.value.startsWith("TV_READER ")) return JSON.parse(next.value.slice(10)).url;
    }
    throw new Error("The synthetic reader exited before reporting its URL.");
  }

  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", args: ["--disable-background-networking"] });
    const page = await browser.newPage({ viewport: { width: 1120, height: 760 } });
    page.setDefaultTimeout(9_000);
    for (let run = 0; run < 2; run++) {
      const url = await launchUrl();
      await page.goto(url);
      await signInFixture(page, url);
      await page.getByRole("link", { name: "Open viewer", exact: true }).first().click();
      await page.getByRole("link", { name: /Sketchbook/ }).click();
      await page.getByRole("button", { name: "Details", exact: true }).click();
      const trigger = page.getByRole("button", { name: "Group profiles", exact: true });
      await trigger.click();
      const dialog = page.getByRole("dialog", { name: "Group profiles" });
      await dialog.getByText("Partial roster observed", { exact: true }).waitFor();
      await dialog.getByText("2 profiles captured", { exact: true }).waitFor();
      await dialog.getByText("Message history · Backfill complete", { exact: true }).waitFor();
      await dialog.getByText(/^Roster checked /).waitFor();
      const roster = dialog.getByRole("row").filter({ hasText: "Synthetic roster member" });
      await roster.getByText("Membership evidence", { exact: true }).waitFor();
      await roster.getByText("Current member", { exact: true }).waitFor();
      const row = dialog.getByRole("row").filter({ hasText: "Synthetic group author" });
      await row.getByText("Seen in messages", { exact: true }).waitFor();
      await row.getByText("Unknown", { exact: true }).waitFor();
      await row.getByText("@fixture_author", { exact: true }).waitFor();
      assert.equal(await row.count(), 1);
      await row.getByRole("button", { name: "History for Synthetic group author" }).click();
      await dialog.getByRole("heading", { name: "History for Synthetic group author" }).waitFor();
      await dialog.getByText("Profile observed", { exact: true }).waitFor();
      await dialog.getByRole("button", { name: "Back to profiles", exact: true }).click();
      await row.getByText("Seen in messages", { exact: true }).waitFor();
      await page.keyboard.press("Escape");
      await dialog.waitFor({ state: "hidden" });
      assert.equal(await trigger.evaluate(element => document.activeElement === element), true);
      if (run === 0) worker.stdin.write("restart\n");
    }
  } finally {
    try { await browser?.close(); }
    finally {
      if (worker.exitCode === null) worker.stdin.end("exit\n");
      const [code] = await exited;
      assert.equal(code, 0, "Synthetic reader exit");
    }
  }
});
