import { chromium } from "playwright";
import { spawn } from "node:child_process";
import { createServer, connect } from "node:net";
import { writeFile, access } from "node:fs/promises";
import { resolve } from "node:path";

const root = process.cwd();
const secret = "temporary isolated test secret 2026";
const server = spawn(resolve("openboard.exe"), ["--store", resolve("server.sqlite"), "serve", "--bind", "127.0.0.1:18787", "--web-root", resolve("dist")], { env: { ...process.env, OPENBOARD_SETUP_SECRET: secret }, stdio: "ignore" });
const proxy = createServer((socket) => {
  if (socket.remoteAddress !== process.env.TEST_DESKTOP_IP && socket.remoteAddress !== `::ffff:${process.env.TEST_DESKTOP_IP}`) { socket.destroy(); return; }
  const target = connect(18787, "127.0.0.1");
  socket.on("error", () => target.destroy()); target.on("error", () => socket.destroy());
  socket.pipe(target).pipe(socket);
});
const addTask = async (p, title) => { // New task dialog; Enter in its title creates the task
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const dialog = p.getByRole("dialog", { name: /New task in/ });
  await dialog.getByLabel("Title", { exact: true }).fill(title);
  await dialog.getByLabel("Title", { exact: true }).press("Enter");
  await dialog.waitFor({ state: "hidden" });
};
let browser;
async function signal(name) { await writeFile(resolve(name), "ready"); }
async function waitFor(name, timeout = 120000) {
  const end = Date.now() + timeout;
  while (Date.now() < end) { try { await access(resolve(name)); return; } catch { await new Promise((r) => setTimeout(r, 250)); } }
  throw new Error(`Timed out waiting for ${name}`);
}
try {
  await new Promise((ok, fail) => { proxy.once("error", fail); proxy.listen(18791, "0.0.0.0", ok); });
  for (let i = 0; i < 100; i++) { try { await fetch("http://127.0.0.1:18787/"); break; } catch { await new Promise((r) => setTimeout(r, 100)); } }
  browser = await chromium.launch({ channel: "msedge", headless: true });
  const page = await (await browser.newContext()).newPage();
  await page.goto("http://127.0.0.1:18787/");
  // Sync lives in Settings > Sync (the sidebar's status line opens it there).
  await page.locator("#sync-line").click();
  const settings = page.getByRole("dialog", { name: "Settings" });
  await settings.getByLabel("Setup secret or sign-in code").fill(secret);
  await settings.getByRole("button", { name: "Set up server" }).click();
  await settings.getByText("Add this setup key", { exact: false }).waitFor({ timeout: 30000 });
  const seed = (await page.locator("#sync-setup").textContent()).split(": ").at(-1);
  await page.keyboard.press("Escape");
  await settings.waitFor({ state: "hidden" });
  await page.getByRole("button", { name: "New project…" }).click();
  await page.getByLabel("Project name").fill("VM sync");
  await page.getByRole("button", { name: "Create project" }).click();
  await page.getByRole("button", { name: "VM sync", exact: true }).waitFor();
  await writeFile(resolve("seed.txt"), seed);
  await signal("browser-ready.txt");
  await page.getByRole("button", { name: /From desktop VM/ }).waitFor({ timeout: 120000 });
  await writeFile(resolve("browser-received.txt"), String(Date.now()));
  await addTask(page, "From browser VM");
  await page.getByRole("button", { name: /From browser VM/ }).waitFor();
  await writeFile(resolve("browser-sent.txt"), String(Date.now()));
  await waitFor("desktop-checked.txt");
  console.log("PASS browser received desktop task and sent a browser task");
} catch (error) { console.error(String(error)); process.exitCode = 1; }
finally { await browser?.close(); proxy.close(); server.kill(); }
