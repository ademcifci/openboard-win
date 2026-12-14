// Remembered project, layout and sidebar state, and the settings panel, in one browser with a temporary store.
import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { chromium, firefox } from "playwright";

const dir = await mkdtemp(join(tmpdir(), "openboard-web-ui-"));
const port = 18789;
const executable = resolve(process.env.OPENBOARD_TEST_EXECUTABLE || `../../core/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const server = spawn(executable, ["--store", join(dir, "store.sqlite"), "serve", "--bind", `127.0.0.1:${port}`, "--web-root", resolve("dist")], { env: { ...process.env, OPENBOARD_SETUP_SECRET: "a sufficiently long setup secret" }, stdio: ["ignore", "ignore", "pipe"] });
let errors = "";
server.stderr.on("data", (data) => { errors += data; });
const assert = (ok, message) => { if (!ok) throw new Error(message); };
let browser;
try {
  const origin = `http://127.0.0.1:${port}`;
  for (let i = 0; i < 100; i++) { try { await fetch(origin); break; } catch { await new Promise((r) => setTimeout(r, 100)); } }
  const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox" ? await firefox.launch({ headless: true }) : await chromium.launch({ channel: target, headless: true });
  const page = await (await browser.newContext()).newPage();
  page.on("pageerror", (e) => { throw e; });
  await page.goto(origin);
  for (const name of ["One", "Two"]) {
    await page.getByLabel("Project name").fill(name);
    await page.getByRole("button", { name: "Create project" }).click();
    await page.getByRole("button", { name, exact: true }).waitFor();
  }
  const current = () => page.locator('#projects button[aria-current="true"]').first().textContent().then((text) => text.trim());
  const reload = async () => { await page.reload(); await page.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 }); };

  // Item 2: project, layout per project, sidebar.
  await page.getByRole("button", { name: "Two", exact: true }).click();
  await page.getByRole("button", { name: "Board", exact: true }).click();
  await page.getByRole("button", { name: "One", exact: true }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached" });
  await page.getByRole("button", { name: "Two", exact: true }).click();
  await page.locator("#board:not([hidden])").waitFor({ state: "attached" });
  await reload();
  assert(await current() === "Two", "Reload did not keep the project");
  assert(await page.locator("#board:not([hidden])").count(), "Reload did not keep the project's layout");
  await page.getByRole("button", { name: "One", exact: true }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached", timeout: 5000 }).catch(() => { throw new Error("Another project did not keep its own layout"); });

  const toggle = page.getByRole("button", { name: /^(Hide|Show) sidebar$/ });
  await toggle.click();
  assert(await page.locator("#sidebar").isHidden() && await toggle.getAttribute("aria-expanded") === "false" && await toggle.textContent() === "Show sidebar", "Toggle did not hide the sidebar");
  assert(await toggle.evaluate((button) => document.activeElement === button), "Focus left the toggle");
  await reload();
  assert(await page.locator("#sidebar").isHidden(), "Reload did not keep the sidebar hidden");
  await page.keyboard.press("Control+\\");
  assert(await page.locator("#sidebar").isVisible() && await toggle.getAttribute("aria-expanded") === "true", "Ctrl+\\ did not show the sidebar");
  await page.getByLabel("Search projects and tasks").focus();
  await page.keyboard.press("Control+\\");
  assert(await page.locator("#sidebar").isHidden(), "Ctrl+\\ did not hide the sidebar");
  assert(await toggle.evaluate((button) => document.activeElement === button), "Focus was lost when Ctrl+\\ hid the sidebar");
  await page.keyboard.press("Control+\\");

  // Item 3: each setting changes behaviour and survives a reload.
  const settingsButton = page.getByRole("button", { name: "Settings" });
  const dialog = page.getByRole("dialog", { name: "Settings" });
  await settingsButton.focus();
  await settingsButton.click();
  await dialog.waitFor();
  await page.keyboard.press("Escape");
  await dialog.waitFor({ state: "hidden" });
  assert(await settingsButton.evaluate((button) => document.activeElement === button), "Focus did not return to Settings after Esc");
  await page.getByLabel("Search projects and tasks").focus();
  await page.keyboard.press("Control+,");
  await dialog.waitFor();
  await page.keyboard.press("Escape");
  const titles = () => page.locator("#tasks button[data-task-id] .card-title").allTextContents();
  const add = async (title) => {
    await page.getByLabel("Task title").fill(title);
    await page.getByRole("button", { name: "Add task" }).click();
    await page.locator("#tasks").getByRole("button", { name: title }).waitFor();
  };
  await add("A first");
  await add("B second");
  assert((await titles()).join() === "A first,B second", `Tasks should go to the bottom by default: ${await titles()}`);
  let confirms = 0;
  page.on("dialog", (d) => { confirms++; void d.dismiss(); });
  await page.locator("#tasks").getByRole("button", { name: "B second" }).press("Delete");
  await page.waitForTimeout(300);
  assert(confirms === 1 && (await titles()).length === 2, "Delete should ask first by default");
  await settingsButton.click();
  await dialog.getByLabel("Confirm before deleting a task").uncheck();
  await dialog.getByLabel("Add new tasks to the top of the lane").check();
  await dialog.getByLabel("Board").check();
  await dialog.getByLabel("Dark").check();
  await dialog.getByRole("button", { name: "Close" }).click();
  const theme = () => page.evaluate(() => document.documentElement.dataset.theme);
  assert(await theme() === "dark", "Appearance Dark did not apply");
  await reload();
  assert(await theme() === "dark", "Appearance did not survive reload");
  await settingsButton.click();
  assert(!(await dialog.getByLabel("Confirm before deleting a task").isChecked()) && await dialog.getByLabel("Add new tasks to the top of the lane").isChecked()
    && await dialog.getByLabel("Board").isChecked() && await dialog.getByLabel("Dark").isChecked(), "Settings did not survive reload");
  await dialog.getByLabel("System").check();
  for (const scheme of ["light", "dark"]) {
    await page.emulateMedia({ colorScheme: scheme });
    await page.waitForFunction((expected) => document.documentElement.dataset.theme === expected, scheme, { timeout: 3000 }).catch(() => { throw new Error(`System appearance did not follow a ${scheme} system`); });
  }
  await dialog.getByLabel("List").check();
  await dialog.getByRole("button", { name: "Close" }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached" }); // no remembered layout here, so the default applies at once
  await page.getByLabel("Task title").fill("C top");
  await page.getByRole("button", { name: "Add task" }).click();
  await page.locator("#tasks").getByRole("button", { name: "C top" }).waitFor();
  assert((await titles())[0] === "C top", `Quick add should go to the top: ${await titles()}`);
  await page.getByRole("button", { name: "New task…" }).click();
  await page.getByRole("dialog", { name: /New task in/ }).getByLabel("Title", { exact: true }).fill("D dialog");
  await page.getByRole("button", { name: "Create task" }).click();
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).waitFor();
  assert((await titles())[0] === "D dialog", `Dialog task should go to the top: ${await titles()}`);
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).press("Delete");
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).waitFor({ state: "detached" });
  assert(confirms === 1, "Delete still asked with the setting off");

  console.log(`PASS ${target}: ui preferences`);
} catch (error) {
  console.error(error, errors);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (server.exitCode === null) { const stopped = new Promise((r) => server.once("exit", r)); server.kill(); await stopped; }
  await rm(dir, { recursive: true, force: true });
}
