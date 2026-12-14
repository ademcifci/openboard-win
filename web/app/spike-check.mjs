// Serves dist with `vite preview`, then per browser: create project + 2 tasks, reload, expect them listed, export JSON.
import { spawn } from "node:child_process";
import { chromium, firefox } from "playwright";

const server = spawn("npx", ["vite", "preview", "--port", "4173", "--strictPort"], { shell: true, stdio: "ignore" });
await new Promise((r) => setTimeout(r, 4000));
const targets = [["chrome", chromium, { channel: "chrome" }], ["msedge", chromium, { channel: "msedge" }], ["firefox", firefox, {}]];
let failed = false;
for (const [name, type, opts] of targets) {
  try {
    const browser = await type.launch(opts);
    const page = await (await browser.newContext()).newPage();
    await page.goto("http://localhost:4173/");
    const pn = "Spike " + Date.now();
    await page.getByLabel("Project name").fill(pn);
    await page.getByRole("button", { name: "Create project" }).click();
    await page.getByRole("listitem").filter({ hasText: pn }).waitFor();
    for (const t of ["one", "two"]) {
      await page.getByLabel("Task title").fill(t);
      await page.getByRole("button", { name: "Add task" }).click();
      await page.getByRole("listitem").filter({ hasText: t }).waitFor();
    }
    const t0 = Date.now();
    await page.reload();
    await page.getByRole("listitem").filter({ hasText: "two" }).waitFor({ timeout: 15000 });
    const reloadMs = Date.now() - t0;
    const first = await page.locator("#status").getAttribute("data-first-list");
    await page.locator("summary", { hasText: "Export" }).click();
  await page.getByRole("button", { name: "Export JSON" }).click();
    await page.waitForFunction(() => document.getElementById("export-out").value);
    const json = await page.getByLabel("Export", { exact: true }).inputValue();
    const titles = (JSON.parse(json).tasks ?? []).map((t) => t.title);
    if (!titles.includes("one") || !titles.includes("two")) throw new Error("export lacks tasks");
    console.log(`PASS ${name}: reload to list ${reloadMs} ms, first list at ${first} ms after load, export ${json.length} chars`);
    await browser.close();
  } catch (e) {
    failed = true;
    console.log(`FAIL ${name}: ${String(e).split("\n").slice(0,6).join(" | ")}`);
  }
}
server.kill();
if (process.platform === "win32") spawn("taskkill", ["/F", "/T", "/PID", String(server.pid)]);
process.exit(failed ? 1 : 0);
