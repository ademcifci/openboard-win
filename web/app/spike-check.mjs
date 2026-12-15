// Serves dist with `vite preview`, then per browser: create project + 2 tasks, reload, expect them listed, export JSON.
import { spawn, spawnSync } from "node:child_process";
import { chromium, firefox } from "playwright";

// New task dialog; Enter in its title creates the task
const addTask = async (p, title) => {
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const field = p.getByRole("dialog", { name: /New task in/ }).getByLabel("Title", { exact: true });
  await field.fill(title);
  await field.press("Enter");
  await p.getByRole("dialog").waitFor({ state: "hidden" });
};
const server = spawn("npx", ["vite", "preview", "--host", "127.0.0.1", "--port", "4173", "--strictPort"], { shell: true, stdio: "ignore" });
// Wait until the preview server answers (npx can take several seconds to start on Windows).
for (let tries = 0; ; tries++) {
  try { if ((await fetch("http://127.0.0.1:4173/")).ok) break; } catch {}
  if (tries === 60) throw new Error("vite preview did not start");
  await new Promise((r) => setTimeout(r, 500));
}
const targets = [["chrome", chromium, { channel: "chrome" }], ["msedge", chromium, { channel: "msedge" }], ["firefox", firefox, {}]];
let failed = false;
for (const [name, type, opts] of targets) {
  try {
    const browser = await type.launch(opts);
    const page = await (await browser.newContext()).newPage();
    await page.goto("http://127.0.0.1:4173/");
    const pn = "Spike " + Date.now();
    await page.getByRole("button", { name: "New project…" }).click();
    await page.getByLabel("Project name").fill(pn);
    await page.getByRole("button", { name: "Create project" }).click();
    await page.locator("#projects li").filter({ hasText: pn }).waitFor();
    for (const t of ["one", "two"]) {
      await addTask(page, t);
      await page.locator("#tasks .task-row").filter({ hasText: t }).waitFor();
    }
    const t0 = Date.now();
    await page.reload();
    await page.locator("#tasks .task-row").filter({ hasText: "two" }).waitFor({ timeout: 15000 });
    const reloadMs = Date.now() - t0;
    const first = await page.locator("#status").getAttribute("data-first-list");
    // Export lives in Settings > Data.
    await page.getByRole("button", { name: "Settings" }).click();
    await page.getByRole("tab", { name: "Data" }).click();
    await page.getByRole("button", { name: "Export JSON" }).click();
    await page.waitForFunction(() => document.getElementById("export-out").value);
    const json = await page.getByLabel("Exported JSON").inputValue();
    const titles = (JSON.parse(json).tasks ?? []).map((t) => t.title);
    if (!titles.includes("one") || !titles.includes("two")) throw new Error("export lacks tasks");
    console.log(`PASS ${name}: reload to list ${reloadMs} ms, first list at ${first} ms after load, export ${json.length} chars`);
    await browser.close();
  } catch (e) {
    failed = true;
    console.log(`FAIL ${name}: ${String(e).split("\n").slice(0,6).join(" | ")}`);
  }
}
// The server runs under a shell: end the whole tree, and wait for it, before exiting.
if (process.platform === "win32") spawnSync("taskkill", ["/F", "/T", "/PID", String(server.pid)]);
else server.kill();
process.exit(failed ? 1 : 0);
