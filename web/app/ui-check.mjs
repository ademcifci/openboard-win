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

  console.log(`PASS ${target}: ui preferences`);
} catch (error) {
  console.error(error, errors);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (server.exitCode === null) { const stopped = new Promise((r) => server.once("exit", r)); server.kill(); await stopped; }
  await rm(dir, { recursive: true, force: true });
}
