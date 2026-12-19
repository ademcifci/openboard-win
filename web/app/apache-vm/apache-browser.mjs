// Runs on the browser VM: the web app over HTTPS from the Apache server VM (self-signed certificate, so errors are ignored).
import { chromium } from "playwright";
import { writeFile, access } from "node:fs/promises";
import { resolve } from "node:path";

const base = `https://${process.env.TEST_SERVER_IP}:8443/`;
const secret = process.env.TEST_SETUP_SECRET;
const addTask = async (p, title) => {
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const dialog = p.getByRole("dialog", { name: /New task in/ });
  await dialog.getByLabel("Title", { exact: true }).fill(title);
  await dialog.getByLabel("Title", { exact: true }).press("Enter");
  await dialog.waitFor({ state: "hidden" });
};
let browser;
const signal = (name, text = "ready") => writeFile(resolve(name), text);
async function waitFor(name, timeout = 180000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) { try { await access(resolve(name)); return; } catch { await new Promise((r) => setTimeout(r, 250)); } }
  throw new Error(`Timed out waiting for ${name}`);
}
try {
  browser = await chromium.launch({ channel: "msedge", headless: true });
  const page = await (await browser.newContext({ ignoreHTTPSErrors: true })).newPage();
  const seen = [];
  page.on("response", async (r) => { if (r.url().includes("/v1/")) seen.push(`${r.status()} ${r.request().method()} ${r.url()} ${(await r.text().catch(() => "")).slice(0, 300)}`); });
  page.on("console", (m) => seen.push(`console ${m.type()}: ${m.text().slice(0, 200)}`));
  globalThis.seen = seen;
  const headers = (await page.goto(base)).headers();
  await signal("browser-headers.txt", JSON.stringify(headers));
  const gate = page.locator("#gate");
  await gate.getByLabel(/setup secret/i).fill(secret);
  await gate.getByRole("button", { name: "Set up server", exact: true }).click();
  await gate.getByText("Add this setup key", { exact: false }).waitFor({ timeout: 60000 });
  const seed = (await page.locator("#sync-setup").textContent()).split(": ").at(-1);
  await gate.getByRole("button", { name: "Continue" }).click();
  await gate.waitFor({ state: "hidden" });
  await page.getByRole("button", { name: "New project…" }).click();
  await page.getByLabel("Project name").fill("VM sync");
  await page.getByRole("button", { name: "Create project" }).click();
  await page.getByRole("button", { name: "VM sync", exact: true }).waitFor();
  await signal("seed.txt", seed);
  await signal("browser-ready.txt");
  await page.getByRole("button", { name: /From desktop VM/ }).waitFor({ timeout: 120000 });
  await signal("browser-received.txt", String(Date.now()));
  await addTask(page, "From browser VM");
  await page.getByRole("button", { name: /From browser VM/ }).waitFor();
  await signal("browser-sent.txt", String(Date.now()));
  await waitFor("desktop-checked.txt");
  console.log("PASS browser over HTTPS to Apache and PHP received the desktop task and sent one");
} catch (error) { console.error(String(error)); console.error((globalThis.seen ?? []).join("\n")); process.exitCode = 1; }
finally { await browser?.close(); }
