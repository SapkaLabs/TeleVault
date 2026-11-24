async function signInFixture(page, launch) {
  const password = "synthetic-reader-fixture-password";
  if (new URL(launch).hash.startsWith("#setup=")) {
    await page.getByLabel("New password", { exact: true }).fill(password);
    await page.getByLabel("Confirm password").fill(password);
    await page.getByRole("button", { name: "Create administrator" }).click();
    await page.getByRole("button", { name: "I saved my codes" }).click();
  }
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

module.exports = { signInFixture };
