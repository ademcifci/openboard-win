import { spawn, spawnSync } from "node:child_process";
import { existsSync } from "node:fs";
import { mkdtemp, rename, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { createHmac } from "node:crypto";
import { chromium, firefox } from "playwright";

const dir = await mkdtemp(join(tmpdir(), "openboard-web-sync-"));
const secret = "a sufficiently long setup secret";
const port = 18787;
const executable = resolve(process.env.OPENBOARD_TEST_EXECUTABLE || `../../full/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const webroot = resolve(process.env.OPENBOARD_TEST_WEB_ROOT || "dist");
const router = resolve(process.env.OPENBOARD_TEST_ROUTER || "../shared-hosting/dev-router.php");
const phpHost = process.env.OPENBOARD_TEST_HOST === "php";
const store = join(dir, "store.sqlite");
const startServer = () => (phpHost
  ? spawn("php", ["-S", `127.0.0.1:${port}`, "-t", webroot, router], {
      env: { ...process.env, OPENBOARD_BINARY: executable, OPENBOARD_STORE: store, OPENBOARD_SETUP_SECRET: secret, OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1" }, stdio: ["ignore", "ignore", "pipe"],
    })
  : spawn(executable, ["--store", store, "serve", "--bind", `127.0.0.1:${port}`, "--web-root", webroot], { env: { ...process.env, OPENBOARD_SETUP_SECRET: secret }, stdio: ["ignore", "ignore", "pipe"] }));
let errors = "";
const watch = (child) => { child.stderr.on("data", (data) => { errors += data; }); return child; };
let server = watch(startServer());
const stopServer = async () => {
  if (server.exitCode !== null) return;
  const stopped = new Promise((r) => server.once("exit", r));
  server.kill();
  await stopped;
};
const cli = (...args) => {
  const run = spawnSync(executable, args, { encoding: "utf8" });
  if (run.status !== 0) throw new Error(`openboard ${args.join(" ")}: ${run.stderr}`);
  return run.stdout;
};
const serverTasks = () => [...cli("--store", store, "projects").matchAll(/"key":\s*"([^"]+)"/g)].map(([, key]) => cli("--store", store, "tasks", key, "--all")).join("");
// The open task panel is a modal dialog, so the board, sidebar and toolbar are inert until it is closed.
// The panel may close itself meanwhile (Archive), so a missed Close click is fine.
const closePanel = async (p) => { const d = p.locator("#task-detail"); if (await d.isVisible()) { await d.getByRole("button", { name: "Close", exact: true }).click({ timeout: 2000 }).catch(() => {}); await d.waitFor({ state: "hidden" }); } };
const addTask = async (p, title) => { // New task dialog; Enter in its title creates the task
  await closePanel(p);
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const dialog = p.getByRole("dialog", { name: /New task in/ });
  await dialog.getByLabel("Title", { exact: true }).fill(title);
  await dialog.getByLabel("Title", { exact: true }).press("Enter");
  await dialog.waitFor({ state: "hidden" });
};
const watchCsp = (context) => context.on("page", (page) => page.on("console", (message) => {
  if (/content.security.policy|refused to (load|execute|apply|connect|create)/i.test(message.text())) { console.error("CSP violation:", message.text()); process.exitCode = 1; }
}));
let browser;
let a, b;
function totp(base32, offsetSteps = 0) {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const char of base32) bits += alphabet.indexOf(char).toString(2).padStart(5, "0");
  const key = Buffer.from(bits.match(/.{8}/g).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000) + offsetSteps));
  const hash = createHmac("sha1", key).update(counter).digest();
  const offset = hash[hash.length - 1] & 15;
  return String((hash.readUInt32BE(offset) & 0x7fffffff) % 1000000).padStart(6, "0");
}
try {
  const prefix = (process.env.OPENBOARD_TEST_PREFIX ?? "").replace(/\/$/, ""); // a subfolder, with the PHP host: /openboard
  const origin = `http://127.0.0.1:${port}`;
  const appUrl = `${origin}${prefix}/`;
  for (let i = 0; i < 100; i++) {
    try { await fetch(origin); break; } catch { await new Promise((r) => setTimeout(r, 100)); }
  }
  // Sync and Export live in Settings (Sync and Data sections); the dialog is modal, so each use opens and closes it.
const withSettings = async (page, section, work) => {
  await page.getByRole("button", { name: "Settings" }).click();
  const dialog = page.getByRole("dialog", { name: "Settings" });
  await dialog.getByRole("tab", { name: section }).click();
  try { return await work(dialog); } finally { await page.keyboard.press("Escape"); await dialog.waitFor({ state: "hidden" }); }
};
const syncNow = (page) => withSettings(page, "Sync", (d) => d.getByRole("button", { name: "Sync now" }).click());
const exportedJson = (page) => withSettings(page, "Data", async (d) => {
  await d.getByRole("button", { name: "Export JSON" }).click();
  await page.waitForFunction(() => document.querySelector("#export-out").value.length > 0);
  return d.getByLabel("Exported JSON").inputValue();
});
// Same as syncNow + exportedJson without opening Settings, for a page whose edit dialog (and its draft) must stay open.
const quietExport = async (page) => {
  await page.evaluate(() => document.getElementById("sync-now").click());
  await page.waitForTimeout(1000);
  await page.evaluate(() => { document.getElementById("export-out").value = ""; document.getElementById("export").click(); });
  await page.waitForFunction(() => document.querySelector("#export-out").value.length > 0);
  return page.locator("#export-out").inputValue();
};
// A browser that is not signed in sees only the sign-in card, on a page served by a sync server.
const signIn = async (page, code, button, name) => {
  const gate = page.locator("#gate");
  await gate.waitFor({ timeout: 20000 });
  if (name) await gate.getByLabel("Device name").fill(name);
  await gate.getByLabel(/code/i).fill(code);
  await gate.getByRole("button", { name: button, exact: true }).click();
  await gate.waitFor({ state: "hidden", timeout: 30000 });
  await withSettings(page, "Sync", (d) => d.getByRole("button", { name: "Sync now" }).waitFor({ timeout: 30000 }));
};
const tab = async (page, name) => { await closePanel(page); await page.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name, exact: true }).click(); };
const projectMenu = async (page, item) => { await closePanel(page); await page.locator("#project-menu").click(); await page.getByRole("menuitem", { name: item, exact: true }).click(); };
const moreMenu = async (page, item) => { await page.locator("#task-detail").getByRole("button", { name: "More" }).click(); await page.getByRole("menuitem", { name: item, exact: true }).click(); };
const laneMenu = async (page, lane, item) => { await closePanel(page); await page.getByRole("button", { name: `Lane actions for ${lane}` }).last().click(); await page.getByRole("menuitem", { name: item, exact: true }).click(); };
const closeSheet = (page) => page.locator("dialog[open]").getByRole("button", { name: "Close", exact: true }).click();
const openLinks = async (page) => { if (!(await page.locator("#task-links").evaluate((d) => d.open))) await page.locator("#task-links > summary").click(); };
const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox"
    ? await firefox.launch({ headless: true })
    : await chromium.launch({ channel: target, headless: true });
  const newContext = browser.newContext.bind(browser);
  browser.newContext = async (options) => { const context = await newContext(options); watchCsp(context); return context; };
  a = await (await browser.newContext()).newPage();
  b = await (await browser.newContext()).newPage();
  for (const page of [a, b]) page.on("pageerror", (e) => console.error("Page error:", e));
  await a.goto(appUrl);
  // Not signed in and the server is not set up yet: only the card shows, offering Set up server and nothing else.
  const gateA = a.locator("#gate");
  await gateA.waitFor({ timeout: 20000 });
  if (await a.locator("#app").isVisible()) throw new Error("The board should be hidden behind the sign-in card");
  if (await gateA.getByRole("button", { name: "Sign in", exact: true }).count()) throw new Error("An unset-up server should not offer Sign in");
  await gateA.getByLabel(/setup secret/i).fill(secret);
  await gateA.getByRole("button", { name: "Set up server", exact: true }).click();
  await gateA.getByText("Add this setup key", { exact: false }).waitFor({ timeout: 20000 });
  await gateA.getByRole("button", { name: "Continue" }).click(); // the key stays up until it has been seen
  await gateA.waitFor({ state: "hidden" });
  const setup = (await a.locator("#sync-setup").textContent()).split(": ").at(-1);
  await a.getByRole("button", { name: "New project…" }).click();
  await a.getByLabel("Project name").fill("Synced project");
  await a.getByRole("button", { name: "Create project" }).click();
  await a.getByRole("button", { name: "Synced project", exact: true }).waitFor();
  await b.goto(appUrl);
  // The server is set up now: the card offers Sign in only, never Set up server.
  await b.locator("#gate").waitFor({ timeout: 20000 });
  if (await b.locator("#gate").getByRole("button", { name: "Set up server" }).count()) throw new Error("A set-up server should not offer Set up server");
  await signIn(b, totp(setup), "Sign in");
  await b.getByRole("button", { name: "Synced project", exact: true }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Synced project", exact: true }).click(); // a browser with nothing remembered starts on Home
  const temporaryContext = await browser.newContext();
  const temporaryDevice = await temporaryContext.newPage();
  await temporaryDevice.goto(appUrl);
  await signIn(temporaryDevice, totp(setup, 1), "Sign in", "Temporary test device");
  await withSettings(temporaryDevice, "Sync", (d) => d.getByRole("button", { name: "Sync now" }).waitFor());
  await withSettings(a, "Sync", async (d) => {
    await d.getByText("Signed-in devices", { exact: true }).click();
    await d.getByRole("button", { name: "Sign out Temporary test device" }).waitFor();
    const row = (name) => d.locator("li", { hasText: name });
    await row("Temporary test device").getByText(/^Web, last seen /).waitFor();
    // An older sign-in has no kind, and a later server may send one this build does not name.
    await a.route("**/v1/devices", (route) => route.fulfill({ json: { devices: [{ device: "x", name: "Old PC", last_seen: 1 }, { device: "y", name: "Bridge", kind: "upstream-bridge" }] } }));
    await d.getByRole("button", { name: "Refresh devices" }).click();
    await row("Old PC").getByText(/^last seen /).waitFor();
    await row("Bridge").getByText("Upstream bridge", { exact: true }).waitFor();
    await a.unroute("**/v1/devices");
    await d.getByRole("button", { name: "Refresh devices" }).click();
    a.once("dialog", (dialog) => dialog.accept());
    await d.getByRole("button", { name: "Sign out Temporary test device" }).click();
    await d.getByText("Temporary test device signed out.").waitFor();
  });
  // Signed out from another device: its next sync ends the sign-in and the sign-in card comes back (its local changes stay).
  await temporaryDevice.evaluate(() => document.getElementById("sync-now").click());
  await temporaryDevice.locator("#gate").waitFor({ timeout: 30000 });
  await temporaryDevice.locator("#gate-status").getByText("sign-in ended", { exact: false }).waitFor();
  await temporaryDevice.locator("#gate-status").getByText("are kept", { exact: false }).waitFor();
  await temporaryContext.close();
  await withSettings(a, "Sync", async (d) => {
    a.once("dialog", (dialog) => dialog.accept());
    await d.getByRole("button", { name: "Rotate sign-in key" }).click();
    await d.getByText("The old sign-in key no longer works.").waitFor();
  });
  const rotatedSetup = (await a.locator("#sync-setup").textContent()).split(": ").at(-1);
  if (!rotatedSetup || rotatedSetup === setup) throw new Error("Rotation did not provide a new setup key");
  const rotatedContext = await browser.newContext();
  const rotatedDevice = await rotatedContext.newPage();
  await rotatedDevice.goto(appUrl);
  await signIn(rotatedDevice, totp(rotatedSetup), "Sign in");
  await withSettings(rotatedDevice, "Sync", (d) => d.getByRole("button", { name: "Sync now" }).waitFor());
  await rotatedContext.close();
  await projectMenu(b, "Lanes…");
  await b.getByLabel("Lane name").fill("Review web");
  await b.getByLabel("Lane status").selectOption("doing");
  await b.getByRole("button", { name: "Add lane" }).click();
  await b.locator("#lane-list").getByText("Review web", { exact: true }).waitFor();
  const laneIndex = (page) => page.locator("#lane-list li").evaluateAll((rows) => rows.findIndex((row) => row.textContent.includes("Review web")));
  for (;;) {
    await b.getByRole("button", { name: "Lane actions for Review web" }).click();
    const move = b.getByRole("menuitem", { name: "Move left", exact: true });
    if (!(await move.count())) { await b.keyboard.press("Escape"); break; }
    const before = await laneIndex(b);
    await move.click();
    await b.waitForFunction((previous) => [...document.querySelectorAll("#lane-list li")].findIndex((row) => row.textContent.includes("Review web")) < previous, before);
  }
  await closeSheet(b);
  await tab(b, "Labels");
  await b.getByLabel("Label name").fill("Web label");
  await b.getByRole("button", { name: "Add label" }).click();
  await b.locator("#label-list").getByText("Web label", { exact: true }).waitFor();
  const exported = JSON.parse(await exportedJson(b));
  if (exported.labels.find((label) => label.name === "Web label")?.color !== "indigo") throw new Error("Label color is not a desktop-compatible token");
  await tab(b, "Modules");
  await b.getByLabel("Module name").fill("Web module");
  await b.getByRole("button", { name: "Add module" }).click();
  await b.locator("#module-list").getByText("Web module", { exact: true }).waitFor();
  await tab(b, "Board");
  for (const [oldName, newName, where] of [["Review web", "Review renamed", "Board"], ["Web label", "Label renamed", "Labels"], ["Web module", "Module renamed", "Modules"]]) {
    await tab(b, where);
    if (where === "Board") {
      await projectMenu(b, "Lanes…");
      await laneMenu(b, oldName, "Rename…");
    } else await b.getByRole("button", { name: `Rename ${oldName}` }).click();
    await b.locator("#ask-field").fill(newName);
    await b.locator("#ask-field").press("Enter");
    if (where === "Board") {
      await b.locator("#lane-list").getByText(newName, { exact: true }).waitFor();
      await closeSheet(b);
    } else await b.getByRole("button", { name: `Rename ${newName}` }).waitFor();
  }
  await tab(b, "Board");
  await projectMenu(b, "Lanes…");
  await b.getByRole("button", { name: "Lane actions for Review renamed" }).last().click();
  await b.getByRole("group", { name: "Status" }).getByRole("menuitemradio", { name: "Done", exact: true }).click();
  await b.locator("#lane-list li").filter({ hasText: "Review renamed" }).getByText("Done", { exact: true }).waitFor();
  await closeSheet(b);
  await tab(b, "Labels");
  const labelRow = b.locator("#label-list li").filter({ hasText: "Label renamed" });
  await labelRow.getByLabel("Color for Label renamed").selectOption("green");
  await labelRow.getByRole("button", { name: "Save color" }).click();
  await tab(b, "Modules");
  const moduleRow = b.locator("#module-list li").filter({ hasText: "Module renamed" });
  await moduleRow.getByLabel("Description for Module renamed").fill("Module details");
  await moduleRow.getByRole("button", { name: "Save description" }).click();
  await b.locator("#module-list").getByRole("button", { name: "Pin Module renamed" }).click();
  await a.waitForFunction(() => document.querySelector('#pins li:first-child button')?.textContent === 'Module renamed', null, { timeout: 30000 });
  await b.locator("#pins").getByRole("button", { name: "Module renamed", exact: true }).click();
  await b.waitForFunction(() => document.activeElement?.getAttribute('aria-label') === 'Rename Module renamed');
  await b.locator("#pins").getByRole("button", { name: "Unpin Module renamed" }).click();
  await a.waitForFunction(() => !document.querySelector('#pins')?.textContent.includes('Module renamed'), null, { timeout: 30000 });
  await tab(b, "Board");
  await b.getByRole("button", { name: "New task", exact: true }).click();
  const blank = b.getByRole("dialog", { name: /New task in/ });
  await blank.getByLabel("Title", { exact: true }).fill("   ");
  await blank.getByLabel("Title", { exact: true }).press("Enter");
  await blank.getByRole("alert").filter({ hasText: /\S/ }).waitFor();
  if ((await blank.getByLabel("Title", { exact: true }).inputValue()) !== "   ") throw new Error("Invalid input was discarded");
  await blank.getByLabel("Title", { exact: true }).fill("Created in browser two");
  await blank.getByLabel("Title", { exact: true }).press("Enter");
  await blank.waitFor({ state: "hidden" });
  await a.getByText("Created in browser two", { exact: false }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Kanban", exact: true }).click();
  const card = b.locator("#board").getByRole("button", { name: /Created in browser two/ });
  await card.waitFor();
  await card.focus();
  await b.keyboard.press("Enter");
  await b.locator("#task-detail").getByRole("heading", { name: /Created in browser two/ }).waitFor();
  await b.locator("#edit-notes").click(); // notes are edited in the panel and save on Escape
  await b.getByLabel("Notes", { exact: true }).fill("Shared notes");
  await b.keyboard.press("Escape");
  await b.locator("#task-detail .notes").getByText("Shared notes", { exact: true }).waitFor();
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.getByLabel("Title", { exact: true }).fill("Edited in browser two");
  await b.getByRole("button", { name: "Save task" }).click();
  await b.locator("#task-detail").getByRole("button", { name: "Edit task" }).waitFor(); // saved: the form is gone
  // The other fields are the panel's own pickers, which save on change.
  const picks = b.locator("#task-detail");
  await picks.getByLabel("Type", { exact: true }).selectOption("bug");
  await picks.getByLabel("Priority", { exact: true }).selectOption("high");
  await picks.getByLabel("Lane", { exact: true }).selectOption({ label: "Review renamed" });
  await picks.getByLabel("Module", { exact: true }).selectOption({ label: "Module renamed" });
  await picks.getByRole("button", { name: /^Labels/ }).click();
  await b.getByRole("menuitemcheckbox", { name: "Label renamed" }).click();
  await b.keyboard.press("Escape");
  await picks.getByRole("button", { name: /^Labels/ }).filter({ hasText: "Label renamed" }).waitFor();
  await closePanel(b);
  const filteredCard = b.locator("#board").getByRole("button", { name: /Edited in browser two/ });
  await filteredCard.waitFor();
  // Opens the toolbar menu if needed and returns one of its items; the menu stays open while items are toggled.
  const toolbar = b.getByRole("group", { name: "Filter and view tasks" });
  const filterBox = async (menu, name) => {
    const button = toolbar.getByRole("button", { name: new RegExp(`^${menu}`) });
    if ((await button.getAttribute("aria-expanded")) !== "true") await button.click();
    return b.getByRole("menu").getByText(name, { exact: true });
  };
  const isOn = async (item) => (await item.getAttribute("aria-checked")) === "true";
  const toggleOn = async (menu, name, on) => { const item = await filterBox(menu, name); if ((await isOn(item)) !== on) await item.click(); };
  await toggleOn("Type", "Bug", true);
  await toggleOn("Priority", "Low", true);
  await filteredCard.waitFor({ state: "hidden" });
  await toggleOn("Priority", "High", true); // Low or High: the high-priority bug shows again
  await filteredCard.waitFor();
  await toolbar.getByRole("button", { name: /^Priority \(2\)/ }).waitFor();
  await b.keyboard.press("Escape"); // an open menu would sit over the view buttons
  await b.getByRole("button", { name: "List", exact: true }).click();
  await b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ }).waitFor();
  await toggleOn("Type", "Bug", false);
  await toggleOn("Type", "Feature", true);
  await b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ }).waitFor({ state: "hidden" });
  const listed = b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ });
  await b.keyboard.press("Escape");
  await b.getByRole("button", { name: "Clear filters" }).click();
  await listed.waitFor();
  if (await isOn(await filterBox("Type", "Feature"))) throw new Error("Clear filters left the type filter set");
  await toggleOn("Labels", "Label renamed", true);
  await toggleOn("Module", "Module renamed", true);
  await listed.waitFor();
  await toggleOn("Show", "Hide done", true); // its lane counts as done
  await listed.waitFor({ state: "hidden" });
  await toggleOn("Show", "Hide done", false);
  await toggleOn("Show", "Due within a week", true); // it has no due date
  await listed.waitFor({ state: "hidden" });
  if (!(await b.getByRole("status").filter({ hasText: /^Showing \d+ of \d+ tasks · .*Labels: Label renamed · Module: Module renamed · Due within a week$/ }).count())) throw new Error("Filtered count is not announced");
  await b.keyboard.press("Escape");
  await b.getByRole("button", { name: "Clear filters" }).click();
  await listed.waitFor();
  if (await isOn(await filterBox("Labels", "Label renamed"))) throw new Error("Clear filters left the label filter set");
  await b.getByRole("button", { name: "Kanban", exact: true }).click();
  await a.getByRole("button", { name: /Edited in browser two/ }).waitFor({ timeout: 30000 });
  await a.getByRole("button", { name: /Edited in browser two/ }).click();
  await b.locator("#board").getByRole("button", { name: /Edited in browser two/ }).click(); // closing the panel earlier left it shut
  await moreMenu(b, "Pin task");
  await a.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).waitFor({ timeout: 30000 });
  // Two pins now (task, then module): moving the module up reorders them on the other browser too.
  await tab(b, "Modules");
  await b.locator("#module-list").getByRole("button", { name: "Pin Module renamed" }).click();
  await b.locator("#pins").getByRole("button", { name: "Move Module renamed pin up" }).click();
  await a.waitForFunction(() => document.querySelector('#pins li:first-child button')?.textContent === 'Module renamed', null, { timeout: 30000 });
  await b.locator("#pins").getByRole("button", { name: "Unpin Module renamed" }).click();
  await tab(b, "Board");
  await b.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).click();
  await a.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).waitFor({ state: "hidden", timeout: 30000 });
  await a.getByRole("heading", { name: /Edited in browser two/ }).waitFor();
  await a.locator("#task-detail").getByText("Label renamed", { exact: true }).waitFor();
  await a.locator("#task-detail").getByLabel("Module", { exact: true }).locator("option:checked").getByText("Module renamed", { exact: true }).waitFor({ state: "attached" });
  await a.locator("#task-history").getByText("Created in browser two", { exact: false }).waitFor();
  await a.waitForFunction(() => document.querySelector("#lane-list li:nth-child(2)")?.textContent.includes("Review renamed"));
  await projectMenu(a, "Edit project…");
  await a.locator("#project-editor").getByLabel("Project notes").fill("Shared project notes");
  await a.locator("#project-editor").getByLabel("Project colour").selectOption("green");
  await a.locator("#project-editor").getByLabel("Project icon").selectOption("🚀");
  await a.getByRole("button", { name: "Save project" }).click();
  await a.locator("#projects .project-icon").getByText("🚀").waitFor();
  let projectSynced = false;
  for (let attempt = 0; attempt < 30 && !projectSynced; attempt++) {
    await syncNow(b);
    const snapshot = JSON.parse(await exportedJson(b));
    projectSynced = snapshot.projects.some((project) => project.name === "Synced project" && project.notes === "Shared project notes" && project.color === "green" && project.icon === "🚀");
    if (!projectSynced) await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  if (!projectSynced) throw new Error("Project notes did not sync to the second browser");
  await projectMenu(b, "Edit project…");
  await b.locator("#project-editor").getByLabel("Project notes").fill("Unfinished project draft");
  await projectMenu(a, "Edit project…");
  await a.locator("#project-editor").getByLabel("Project notes").fill("Project changed elsewhere");
  await a.getByRole("button", { name: "Save project" }).click();
  let changedProjectSynced = false;
  for (let attempt = 0; attempt < 30 && !changedProjectSynced; attempt++) {
    const snapshot = JSON.parse(await quietExport(b));
    changedProjectSynced = snapshot.projects.some((project) => project.notes === "Project changed elsewhere");
    if (!changedProjectSynced) await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  if (!changedProjectSynced) throw new Error("Conflicting project change did not sync");
  await b.getByRole("button", { name: "Save project" }).click();
  await b.getByText("The project changed elsewhere", { exact: false }).waitFor();
  if (await b.locator("#project-editor").getByLabel("Project notes").inputValue() !== "Unfinished project draft") throw new Error("Project draft was lost after conflict");
  await b.locator("#project-editor").getByRole("button", { name: "Cancel" }).click();
  await a.waitForFunction(() => [...document.querySelectorAll("#label-list select")].some((select) => select.value === "green"));
  await a.waitForFunction(() => [...document.querySelectorAll("#module-list input")].some((input) => input.value === "Module details"));
  await a.waitForFunction(() => [...document.querySelectorAll("#lane-list li")].some((row) => row.textContent.includes("Review renamed") && row.textContent.includes("Done")));
  await a.locator("#tasks").getByRole("button", { name: /Edited in browser two/ }).click(); // projectMenu closed the panel; open it again
  await b.locator("#board").getByRole("button", { name: /Edited in browser two/ }).click();
  await a.getByRole("button", { name: "Edit task" }).click();
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.getByLabel("Title", { exact: true }).fill("Changed elsewhere");
  await b.getByRole("button", { name: "Save task" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ timeout: 30000 });
  // Autosave on blur hits the conflict: the message shows, the draft stays, and nothing was overwritten.
  await a.getByLabel("Title", { exact: true }).fill("An unfinished edit");
  await a.keyboard.press("Tab");
  await a.getByRole("alert").getByText("This task changed elsewhere", { exact: false }).waitFor();
  if (await a.getByLabel("Title", { exact: true }).inputValue() !== "An unfinished edit") throw new Error("Title draft was lost after the autosave conflict");
  await a.getByRole("button", { name: "Save task" }).click();
  await a.getByRole("alert").getByText("This task changed elsewhere", { exact: false }).waitFor();
  await a.getByRole("button", { name: "Cancel edit" }).click();
  await b.getByRole("button", { name: "Close", exact: true }).click();
  await b.getByLabel("Search projects and tasks").fill("Shared notes");
  await b.locator("#search-results").getByRole("button", { name: /Changed elsewhere/ }).click();
  await b.locator("#task-detail .notes").getByText("Shared notes", { exact: true }).waitFor();
  await moreMenu(b, "Archive task");
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ state: "detached", timeout: 30000 });
  await projectMenu(b, "Archived tasks…");
  await b.getByRole("button", { name: "Restore Changed elsewhere" }).click();
  await closeSheet(b);
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ timeout: 30000 });
  await addTask(b, "Deleted in browser");
  await a.locator("#tasks").getByRole("button", { name: /Deleted in browser/ }).waitFor({ timeout: 30000 });
  b.once("dialog", (dialog) => dialog.accept());
  await b.locator("#board").getByRole("button", { name: /Deleted in browser/ }).press("Delete");
  await b.locator("#board").getByRole("button", { name: /Deleted in browser/ }).waitFor({ state: "detached" });
  await a.locator("#tasks").getByRole("button", { name: /Deleted in browser/ }).waitFor({ state: "detached", timeout: 30000 });
  // New task dialog with fields and a due preset, then Copy ID and Ctrl+Enter mark done.
  await b.getByRole("button", { name: "New task", exact: true }).click();
  const newTask = b.getByRole("dialog", { name: /New task in/ });
  await newTask.getByLabel("Title", { exact: true }).fill("Dialog task");
  await newTask.getByLabel("Priority").selectOption("high");
  await newTask.getByRole("button", { name: "Tomorrow" }).click();
  if (!(await newTask.getByLabel("Due date", { exact: true }).inputValue())) throw new Error("Due preset did not fill the date");
  await newTask.getByRole("checkbox", { name: "Label renamed" }).check();
  await newTask.getByRole("button", { name: "Create task" }).click();
  await newTask.waitFor({ state: "hidden" });
  const dialogCard = a.locator("#tasks").getByRole("button", { name: /Dialog task/ });
  await dialogCard.getByText("High", { exact: true }).waitFor({ timeout: 30000 });
  await dialogCard.getByText("Label renamed").waitFor();
  await dialogCard.getByText(/^Due /).waitFor();
  const boardCard = b.locator("#board").getByRole("button", { name: /Dialog task/ });
  const dialogId = (await boardCard.textContent()).trim().split(" ")[0];
  await addTask(b, "Blocker task");
  await b.locator("#board").getByRole("button", { name: /Blocker task/ }).click();
  await openLinks(b);
  await b.getByLabel("Link target").fill(dialogId);
  await b.getByRole("button", { name: "Add link" }).click();
  await dialogCard.getByText("Blocked", { exact: true }).waitFor({ timeout: 30000 });
  await closePanel(b);
  await boardCard.click();
  await moreMenu(b, "Copy ID");
  await b.locator("#board-status").getByText(dialogId).waitFor();
  await b.getByRole("button", { name: "Mark done" }).waitFor();
  await closePanel(b);
  await boardCard.focus();
  await b.keyboard.press("Control+Enter");
  await boardCard.click(); // the panel shows the task as done: no Mark done button
  await b.locator("#task-detail").getByRole("heading", { name: "Dialog task" }).waitFor(); // the panel opens a refresh after the click; until then "Mark done" is trivially absent
  await b.getByRole("button", { name: "Mark done" }).waitFor({ state: "detached" });
  await closePanel(b);
  for (const title of ["Dialog task", "Blocker task"]) {
    b.once("dialog", (dialog) => dialog.accept());
    await b.locator("#board").getByRole("button", { name: new RegExp(title) }).press("Delete");
    await a.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor({ state: "detached", timeout: 30000 });
  }
  for (const title of ["Order one", "Order two"]) {
    await addTask(b, title);
    await b.locator("#board").getByRole("button", { name: new RegExp(title) }).waitFor();
  }
  const orderOf = (page, container) => page.locator(container).evaluate((root) => {
    const titles = Array.from(root.querySelectorAll("button[data-task-id]"), (button) => button.textContent);
    return titles.findIndex((text) => text.includes("Order one")) < titles.findIndex((text) => text.includes("Order two")) ? "one first" : "two first";
  });
  const before = await orderOf(b, "#board");
  const [upper, lower] = before === "one first" ? ["Order one", "Order two"] : ["Order two", "Order one"];
  await b.evaluate(() => { document.querySelector("#board-status").textContent = ""; });
  const lowerCard = b.locator("#board").getByRole("button", { name: new RegExp(lower) });
  const box = await lowerCard.boundingBox();
  await b.locator("#board").getByRole("button", { name: new RegExp(upper) }).dragTo(lowerCard, { targetPosition: { x: 5, y: box.height * 0.75 } });
  const after = before === "one first" ? "two first" : "one first";
  await b.waitForFunction(() => document.querySelector("#board-status")?.textContent);
  const dropStatus = await b.locator("#board-status").textContent();
  if (!dropStatus.includes("moved")) throw new Error(`Drop onto a card failed: ${dropStatus}`);
  for (let tries = 0; await orderOf(b, "#board") !== after; tries++) {
    if (tries === 50) throw new Error("Dropping a card below another did not reorder the lane");
    await b.waitForTimeout(100);
  }
  await a.waitForFunction((expected) => {
    const titles = Array.from(document.querySelectorAll("#tasks button[data-task-id]"), (button) => button.textContent);
    const one = titles.findIndex((text) => text.includes("Order one")), two = titles.findIndex((text) => text.includes("Order two"));
    return one >= 0 && two >= 0 && (one < two ? "one first" : "two first") === expected;
  }, after, { timeout: 30000 });
  await b.locator("#board").getByRole("button", { name: /Order one/ }).click();
  await b.locator("#edit-notes").click();
  const notesBox = b.getByLabel("Notes", { exact: true });
  await notesBox.fill("## Steps <b>raw</b>\n[Docs](https://example.com/docs)\n\n- [ ] Check me");
  await notesBox.press("End");
  await notesBox.press("Enter");
  await notesBox.pressSequentially("Second");
  await notesBox.press("Enter");
  await notesBox.press("Enter"); // an empty item ends the list
  if (await notesBox.inputValue() !== "## Steps <b>raw</b>\n[Docs](https://example.com/docs)\n\n- [ ] Check me\n- [ ] Second\n") throw new Error(`Enter did not continue the checklist: ${JSON.stringify(await notesBox.inputValue())}`);
  await b.keyboard.press("Escape");
  await b.locator("#task-detail .notes").getByRole("heading", { name: "Steps <b>raw</b>", level: 2 }).waitFor();
  await b.locator("#task-history .history-notes").getByRole("heading", { name: "Steps <b>raw</b>", level: 2 }).first().waitFor(); // History shows notes rendered, not as Markdown source
  if ((await b.locator("#task-history").textContent()).includes("## Steps")) throw new Error("History shows raw notes Markdown");
  if (await b.locator("#task-detail .notes b").count()) throw new Error("Raw HTML in notes was rendered");
  if (await b.locator("#task-detail .notes").getByRole("link", { name: "Docs" }).getAttribute("target") !== "_blank") throw new Error("Notes link does not open in a new tab");
  await b.locator("#task-detail").getByRole("checkbox", { name: "Check me" }).check();
  await b.locator("#task-detail").getByRole("checkbox", { name: "Check me", checked: true }).waitFor();
  await b.waitForFunction(() => document.activeElement?.getAttribute("aria-label") === "Check me" && !document.activeElement.disabled, null, { timeout: 5000 })
    .catch(() => { throw new Error("Focus left the checklist box after saving it"); });
  await closePanel(a); // a still has the earlier task open
  await a.locator("#tasks").getByRole("button", { name: /Order one/ }).click();
  await a.locator("#task-detail").getByRole("checkbox", { name: "Check me", checked: true }).waitFor({ timeout: 30000 });
  if (await a.locator("#task-detail").getByRole("checkbox", { name: "Second" }).isChecked()) throw new Error("The wrong checklist item was ticked");
  await a.getByRole("button", { name: "Close", exact: true }).click();
  await addTask(b, "Linked item");
  const linked = b.locator("#board").getByRole("button", { name: /Linked item/ });
  const linkedId = (await linked.textContent()).trim().split(" ")[0];
  const focusedTask = a.locator("#tasks").getByRole("button", { name: /Linked item/ });
  await focusedTask.waitFor({ timeout: 30000 });
  await focusedTask.focus();
  await closePanel(b);
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).click();
  await moreMenu(b, "Archive task");
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ state: "detached", timeout: 30000 });
  if (!(await focusedTask.evaluate((button) => document.activeElement === button))) throw new Error("A sync update moved keyboard focus away from the remaining task");
  await projectMenu(b, "Archived tasks…");
  await b.getByRole("button", { name: "Restore Changed elsewhere" }).click();
  await closeSheet(b);
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).waitFor();
  await a.getByRole("button", { name: "Kanban", exact: true }).click();
  const focusedCard = a.locator("#board").getByRole("button", { name: /Linked item/ });
  await focusedCard.focus();
  await linked.click();
  await b.locator("#task-detail").getByLabel("Lane", { exact: true }).selectOption({ label: "Review renamed" });
  await a.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  if (!(await focusedCard.evaluate((button) => document.activeElement === button))) throw new Error("Moving a task to another lane lost keyboard focus");
  await a.keyboard.press("Control+[");
  await a.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Linked item/ }).waitFor({ state: "detached" });
  if (!(await focusedCard.evaluate((button) => document.activeElement === button))) throw new Error("Keyboard lane move lost focus");
  await a.keyboard.press("Control+]");
  await a.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Linked item/ }).waitFor();
  const arrow = await focusedCard.evaluate((button) => {
    const buttons = [...button.closest("section").querySelectorAll("button[data-task-id]")];
    return buttons.indexOf(button) === 0 ? "ArrowDown" : "ArrowUp";
  });
  await a.keyboard.press(arrow);
  if (!(await a.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Changed elsewhere/ }).evaluate((button) => document.activeElement === button))) throw new Error("Arrow key did not move focus between task cards");
  await focusedCard.dragTo(a.locator('#board section:has(> h2:has-text("Backlog"))'));
  await b.locator('#board section:has(> h2:has-text("Backlog"))').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  await a.locator('#board section:has(> h2:has-text("Backlog"))').getByRole("button", { name: /Linked item/ }).waitFor(); // a has redrawn before the drag back
  await focusedCard.dragTo(a.locator('#board section:has(> h2:has-text("Review renamed"))'));
  await a.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Linked item/ }).waitFor();
  await focusedCard.focus();
  await a.keyboard.press("F2");
  await a.locator("#task-detail").getByLabel("Title", { exact: true }).waitFor();
  if (!(await a.locator("#task-detail").getByLabel("Title", { exact: true }).evaluate((input) => document.activeElement === input))) throw new Error("F2 did not focus the task title");
  await a.getByRole("button", { name: "Cancel edit" }).click();
  await closePanel(a);
  await a.getByRole("button", { name: "List", exact: true }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).click({ timeout: 30000 });
  await b.locator('#board section:has(> h2:has-text("Review renamed"))').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  await addTask(b, "Archived ordering fixture");
  await b.locator("#board").getByRole("button", { name: /Archived ordering fixture/ }).click();
  await b.locator("#task-detail").getByRole("heading", { name: /Archived ordering fixture/ }).waitFor();
  await b.locator("#task-detail").getByLabel("Lane", { exact: true }).selectOption({ label: "Review renamed" });
  await moreMenu(b, "Archive task");
  await closePanel(b);
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).click();
  await b.locator("#task-detail").getByRole("heading", { name: /Changed elsewhere/ }).waitFor();
  await moreMenu(b, "Move to bottom of lane");
  await a.waitForFunction(() => [...document.querySelectorAll('#tasks button[data-task-id]')].at(-1)?.textContent.includes("Changed elsewhere"), null, { timeout: 30000 });
  await openLinks(b);
  await b.getByLabel("Link target").fill(linkedId);
  await b.getByRole("button", { name: "Add link" }).click();
  await b.getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor();
  await a.locator("#task-detail").getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: `Remove link to ${linkedId}` }).click();
  await a.locator("#task-detail").getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor({ state: "detached", timeout: 30000 });
  await b.getByRole("button", { name: "Close", exact: true }).click();
  await closePanel(a); // a showed the same task; its sidebar and board are inert until the panel closes
  for (const name of ["Label renamed", "Module renamed"]) {
    await tab(b, name === "Label renamed" ? "Labels" : "Modules");
    b.once("dialog", (dialog) => dialog.accept());
    await b.getByRole("button", { name: `Delete ${name}` }).click();
    await b.getByRole("button", { name: `Delete ${name}` }).waitFor({ state: "detached" });
  }
  await tab(b, "Board");
  await projectMenu(b, "Lanes…");
  await laneMenu(b, "Review renamed", "Delete lane…");
  await b.locator("#ask-field").selectOption({ label: "Backlog" });
  await b.getByRole("button", { name: "Delete lane", exact: true }).click();
  await b.getByRole("button", { name: "Lane actions for Review renamed" }).last().waitFor({ state: "detached" });
  await closeSheet(b);
  await b.getByRole("button", { name: "List", exact: true }).click();
  await b.getByRole("button", { name: "New project…" }).click();
  await b.getByLabel("Project name").fill("Another project");
  await b.getByRole("button", { name: "Create project" }).click();
  await b.getByRole("button", { name: "Another project", exact: true }).waitFor();
  await projectMenu(b, "Archive project");
  await b.getByText("Archived projects", { exact: true }).click();
  await b.getByRole("button", { name: "Restore project Another project" }).waitFor();
  await a.getByText("Archived projects", { exact: true }).click();
  await a.getByRole("button", { name: "Restore project Another project" }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Restore project Another project" }).click();
  await a.getByRole("button", { name: "Another project", exact: true }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Project actions for Another project" }).click();
  await b.getByRole("menuitem", { name: "Move up" }).click();
  await a.waitForFunction(() => document.querySelector("#projects li:first-child button")?.textContent === "Another project", null, { timeout: 30000 });
  await b.getByRole("button", { name: "Another project", exact: true }).click();
  await projectMenu(b, "Edit project…");
  await b.locator("#project-editor").getByLabel("Project notes").fill("Draft while archived elsewhere");
  await a.getByRole("button", { name: "Another project", exact: true }).click();
  await projectMenu(a, "Archive project");
  // The edit dialog closes (and drops its draft) when the project is archived elsewhere; the rest of the page is usable again.
  await b.locator("#project-edit-dialog").waitFor({ state: "hidden", timeout: 30000 });
  await b.getByRole("button", { name: "Restore project Another project" }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Restore project Another project" }).click();
  await b.getByRole("button", { name: "Another project", exact: true }).click();
  // Delete project: needs the typed key, and the other browser (still on it) loses it.
  await a.getByRole("button", { name: "Another project", exact: true }).click();
  await projectMenu(a, "Delete project…");
  const deleteDialog = a.getByRole("dialog", { name: /Delete Another project/ });
  const deleteButton = deleteDialog.getByRole("button", { name: "Delete project" });
  if (await deleteButton.isEnabled()) throw new Error("Delete project should wait for the typed key");
  await deleteDialog.getByLabel(/Type/).fill(await deleteDialog.locator("strong").textContent());
  await deleteButton.click();
  await a.locator("#home:not([hidden])").waitFor();
  await a.getByRole("button", { name: "Another project", exact: true }).waitFor({ state: "detached" });
  await b.getByRole("button", { name: "Another project", exact: true }).waitFor({ state: "detached", timeout: 30000 });
  await a.getByRole("button", { name: "Synced project", exact: true }).click();
  await b.getByRole("button", { name: "Synced project", exact: true }).click();
  await b.waitForFunction(() => [...document.querySelectorAll("#projects button")].some((button) => button.textContent.endsWith("Synced project") && button.getAttribute("aria-current") === "true"));
  await b.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor();
  await b.reload();
  await b.getByText("Changed elsewhere", { exact: false }).waitFor({ timeout: 30000 });
  await b.evaluate(() => navigator.serviceWorker.ready);
  await b.waitForFunction(() => !!navigator.serviceWorker.controller);
  if (await b.evaluate(async () => !!(await caches.match(new URL("v1/devices", document.baseURI))))) throw new Error("The offline cache must not contain API responses");
  const secondTab = await b.context().newPage();
  await secondTab.goto(appUrl);
  await secondTab.locator("#status").getByText("The local store is in use", { exact: false }).waitFor({ timeout: 20000 });
  await secondTab.close();
  // An agent's hold: shown, and a release made from a menu that saw an older claim is refused.
  const heldCard = b.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ });
  const heldId = (await heldCard.locator(".card-key").textContent()).trim();
  cli("--store", store, "claim", heldId, "--agent", "claude");
  await b.locator("#tasks").getByRole("button", { name: /Held: claude/ }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: `Task actions for ${heldId}` }).click();
  cli("--store", store, "claim", heldId, "--agent", "claude", "--force"); // same name, new claim
  cli("--store", store, "edit", heldId, "--title", "Changed elsewhere again");
  await b.evaluate(() => window.dispatchEvent(new Event("online"))); // syncs without a click that would close the menu
  await b.locator("#tasks").getByRole("button", { name: /Changed elsewhere again/ }).waitFor({ timeout: 30000 });
  await b.getByRole("menuitem", { name: "Release from agent" }).click();
  await b.locator("#board-status").filter({ hasText: "The hold changed elsewhere" }).waitFor();
  await heldCard.filter({ hasText: "Held: claude" }).waitFor();
  await heldCard.click();
  await b.locator("#task-detail").getByRole("button", { name: "Release task from agent" }).click();
  await b.locator("#task-detail .autosave-status").filter({ hasText: `Released ${heldId} from claude.` }).waitFor();
  await b.waitForFunction(() => document.activeElement?.id === "task-heading");
  await closePanel(b);
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere again/ }).waitFor({ timeout: 30000 });
  await a.locator("#tasks").getByRole("button", { name: /Held: claude/ }).waitFor({ state: "detached", timeout: 30000 });
  await b.context().setOffline(true);
  await b.reload();
  await b.getByText("Changed elsewhere", { exact: false }).waitFor({ timeout: 30000 });
  await addTask(b, "Created offline");
  await b.locator("#tasks").getByRole("button", { name: /Created offline/ }).waitFor();
  const line = (page, text) => page.locator("#sync-line-text").filter({ hasText: text }).waitFor({ timeout: 30000 });
  await line(b, "Offline, unsynced changes");
  await b.reload(); // what is unsent is read from the store, not remembered by the page
  await line(b, "Offline, unsynced changes");
  await b.context().setOffline(false);
  await syncNow(b);
  await a.locator("#tasks").getByRole("button", { name: /Created offline/ }).waitFor({ timeout: 30000 });
  await line(b, "Synced at");
  await b.locator("#sync-detail").filter({ hasText: "All changes on this device have reached the server." }).waitFor({ state: "attached" });

  // Idle polling says nothing new to a screen reader.
  const announced = await b.evaluate(() => new Promise((done) => {
    let changes = 0;
    const observer = new MutationObserver((list) => { changes += list.length; });
    for (const id of ["sync-announce", "sync-status"]) observer.observe(document.getElementById(id), { childList: true, characterData: true, subtree: true });
    setTimeout(() => { observer.disconnect(); done(changes); }, 12000);
  }));
  if (announced) throw new Error(`Idle polling rewrote a live region ${announced} times`);

  // A failing server, then recovery: retried, not duplicated.
  await b.route("**/v1/sync", (route) => route.fulfill({ status: 500, contentType: "application/json", body: '{"error":{"message":"Test failure"}}' }));
  await addTask(b, "Failed then retried");
  await line(b, "Sync needs attention, unsynced changes");
  for (let i = 0; i < 3; i++) await syncNow(b);
  await b.unroute("**/v1/sync");
  await syncNow(b);
  await line(b, "Synced at");
  await a.locator("#tasks").getByRole("button", { name: /Failed then retried/ }).waitFor({ timeout: 30000 });
  if (await a.locator("#tasks").getByRole("button", { name: /Failed then retried/ }).count() !== 1) throw new Error("A retried task was duplicated");

  // A refused token offers the sign-in form and keeps the token.
  await b.route("**/v1/sync", (route) => route.fulfill({ status: 401, contentType: "application/json", body: '{"error":{"message":"Sign in again."}}' }));
  await withSettings(b, "Sync", async (d) => {
    await d.getByRole("button", { name: "Sync now" }).click();
    await d.locator("#sync-form").waitFor();
  });
  if (!(await b.evaluate(() => localStorage.getItem("openboard.sync.token")))) throw new Error("The token should be kept");
  await b.unroute("**/v1/sync");
  await withSettings(b, "Sync", async (d) => {
    await d.getByRole("button", { name: "Sync now" }).click();
    await d.locator("#sync-form").waitFor({ state: "hidden" });
  });

  // Restore drill: snapshot, change, restore the snapshot, and the change comes back from the device.
  const snapshot = join(dir, "snapshot.sqlite");
  cli("--store", store, "backup", snapshot);
  await addTask(b, "After the snapshot");
  await syncNow(b);
  await line(b, "Synced at");
  await stopServer();
  for (const suffix of ["", "-wal", "-shm"]) if (existsSync(store + suffix)) await rename(store + suffix, `${store}.aside${suffix}`);
  cli("--store", snapshot, "backup", store);
  if (serverTasks().includes("After the snapshot")) throw new Error("The snapshot should not hold the later task");
  server = watch(startServer());
  for (let i = 0; i < 100; i++) { try { await fetch(origin); break; } catch { await new Promise((r) => setTimeout(r, 100)); } }
  await syncNow(b);
  for (let i = 0; i < 30 && !serverTasks().includes("After the snapshot"); i++) await new Promise((r) => setTimeout(r, 1000));
  if (!serverTasks().includes("After the snapshot")) throw new Error("The restored server did not get the lost task back");
  await addTask(b, "After the restore");
  await a.locator("#tasks").getByRole("button", { name: /After the restore/ }).waitFor({ timeout: 30000 });
  await b.route("**/v1/sync", (route) => route.abort());
  const syncStatus = (text) => b.locator("#sync-status").filter({ hasText: text });
  await withSettings(b, "Sync", async (d) => {
    await d.getByRole("button", { name: "Sign out and remove local data" }).click();
    await syncStatus("Sign out failed; local data was kept").waitFor({ timeout: 30000 });
  });
  await b.getByText("Changed elsewhere", { exact: false }).waitFor();
  await b.unroute("**/v1/sync");
  await b.route("**/v1/devices/*", (route) => route.abort());
  await withSettings(b, "Sync", async (d) => {
    await d.getByRole("button", { name: "Sign out and remove local data" }).click();
    await syncStatus("Sign out is incomplete; local data was kept").waitFor({ timeout: 30000 });
  });
  await b.reload();
  // An interrupted sign-out opens Settings at Sync by itself, to be finished there.
  const finish = b.getByRole("dialog", { name: "Settings" });
  await finish.waitFor();
  await syncStatus("Sign out was interrupted").waitFor();
  await b.unroute("**/v1/devices/*");
  await finish.getByRole("button", { name: "Retry sign out" }).click();
  await b.locator("#gate").waitFor({ timeout: 30000 }); // signed out: only the sign-in card shows
  await b.waitForFunction(() => /\b0 projects/.test(document.querySelector("#status")?.textContent ?? ""), null, { timeout: 30000 }); // the local data is gone
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor();
  console.log(`PASS ${target}${phpHost ? " via PHP" : ""}: two browser stores sign in, sync in both directions and survive reload`);
} catch (error) {
  console.error(error);
  if (b && !b.isClosed()) console.error("Browser state:", await b.evaluate(() => ({
    status: document.querySelector("#status")?.textContent,
    sync: document.querySelector("#sync-status")?.textContent,
    projects: document.querySelector("#projects")?.textContent,
    tasks: document.querySelector("#tasks")?.textContent,
    selected: localStorage.getItem("openboard.ui.project"),
  })));
  console.error("Server:", errors);
  process.exitCode = 1;
} finally {
  await browser?.close();
  await stopServer();
  await rm(dir, { recursive: true, force: true });
}
