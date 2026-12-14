import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { createHmac } from "node:crypto";
import { chromium, firefox } from "playwright";

const dir = await mkdtemp(join(tmpdir(), "openboard-web-sync-"));
const secret = "a sufficiently long setup secret";
const port = 18787;
const executable = resolve(process.env.OPENBOARD_TEST_EXECUTABLE || `../../core/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const webroot = resolve(process.env.OPENBOARD_TEST_WEB_ROOT || "dist");
const router = resolve(process.env.OPENBOARD_TEST_ROUTER || "../shared-hosting/dev-router.php");
const phpHost = process.env.OPENBOARD_TEST_HOST === "php";
const server = phpHost
  ? spawn("php", ["-S", `127.0.0.1:${port}`, "-t", webroot, router], {
      env: { ...process.env, OPENBOARD_BINARY: executable, OPENBOARD_STORE: join(dir, "store.sqlite"), OPENBOARD_SETUP_SECRET: secret, OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1" }, stdio: ["ignore", "ignore", "pipe"],
    })
  : spawn(executable, ["--store", join(dir, "store.sqlite"), "serve", "--bind", `127.0.0.1:${port}`, "--web-root", webroot], { env: { ...process.env, OPENBOARD_SETUP_SECRET: secret }, stdio: ["ignore", "ignore", "pipe"] });
let errors = "";
server.stderr.on("data", (data) => { errors += data; });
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
  // Export sits in a collapsed sidebar section.
const exportJson = async (page) => {
  if (!(await page.getByRole("button", { name: "Export JSON" }).isVisible())) await page.locator("summary", { hasText: "Export" }).click();
  await page.getByRole("button", { name: "Export JSON" }).click();
};
const tab = (page, name) => page.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name, exact: true }).click();
const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox"
    ? await firefox.launch({ headless: true })
    : await chromium.launch({ channel: target, headless: true });
  a = await (await browser.newContext()).newPage();
  b = await (await browser.newContext()).newPage();
  for (const page of [a, b]) page.on("pageerror", (e) => console.error("Page error:", e));
  await a.goto(appUrl);
  await a.getByLabel("Setup secret or sign-in code").fill(secret);
  await a.getByRole("button", { name: "Set up server" }).click();
  await a.getByText("Add this setup key", { exact: false }).waitFor({ timeout: 20000 });
  const setup = (await a.locator("#sync-setup").textContent()).split(": ").at(-1);
  await a.getByRole("button", { name: "New project…" }).click();
  await a.getByLabel("Project name").fill("Synced project");
  await a.getByRole("button", { name: "Create project" }).click();
  await a.getByRole("button", { name: "Synced project", exact: true }).waitFor();
  await b.goto(appUrl);
  await b.getByLabel("Setup secret or sign-in code").fill(totp(setup));
  await b.getByRole("button", { name: "Sign in", exact: true }).click();
  await b.getByRole("button", { name: "Synced project", exact: true }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Synced project", exact: true }).click(); // a browser with nothing remembered starts on Home
  const temporaryContext = await browser.newContext();
  const temporaryDevice = await temporaryContext.newPage();
  await temporaryDevice.goto(appUrl);
  await temporaryDevice.getByLabel("Device name").fill("Temporary test device");
  await temporaryDevice.getByLabel("Setup secret or sign-in code").fill(totp(setup, 1));
  await temporaryDevice.getByRole("button", { name: "Sign in", exact: true }).click();
  await temporaryDevice.getByRole("button", { name: "Sync now" }).waitFor();
  await a.getByText("Signed-in devices", { exact: true }).click();
  await a.getByRole("button", { name: "Sign out Temporary test device" }).waitFor();
  a.once("dialog", (dialog) => dialog.accept());
  await a.getByRole("button", { name: "Sign out Temporary test device" }).click();
  await a.getByText("Temporary test device signed out.").waitFor();
  await temporaryDevice.getByRole("button", { name: "Sync now" }).click();
  await temporaryDevice.getByText("Sync failed", { exact: false }).waitFor();
  await temporaryContext.close();
  a.once("dialog", (dialog) => dialog.accept());
  await a.getByRole("button", { name: "Rotate sign-in key" }).click();
  await a.getByText("The old sign-in key no longer works.").waitFor();
  const rotatedSetup = (await a.locator("#sync-setup").textContent()).split(": ").at(-1);
  if (!rotatedSetup || rotatedSetup === setup) throw new Error("Rotation did not provide a new setup key");
  const rotatedContext = await browser.newContext();
  const rotatedDevice = await rotatedContext.newPage();
  await rotatedDevice.goto(appUrl);
  await rotatedDevice.getByLabel("Setup secret or sign-in code").fill(totp(rotatedSetup));
  await rotatedDevice.getByRole("button", { name: "Sign in", exact: true }).click();
  await rotatedDevice.getByRole("button", { name: "Sync now" }).waitFor();
  await rotatedContext.close();
  await b.getByText("Manage Synced project", { exact: true }).click();
  await b.getByLabel("Lane name").fill("Review web");
  await b.getByLabel("Lane status").selectOption("doing");
  await b.getByRole("button", { name: "Add lane" }).click();
  await b.locator("#lane-list").getByText("Review web", { exact: true }).waitFor();
  while (await b.getByRole("button", { name: "Move lane Review web left" }).isEnabled()) {
    const move = b.getByRole("button", { name: "Move lane Review web left" });
    const before = await move.evaluate((button) => [...button.closest("ul").children].indexOf(button.closest("li")));
    await move.click();
    await b.waitForFunction((previous) => {
      const button = document.querySelector('[aria-label="Move lane Review web left"]');
      return button && [...button.closest("ul").children].indexOf(button.closest("li")) < previous;
    }, before);
  }
  await tab(b, "Labels");
  await b.getByLabel("Label name").fill("Web label");
  await b.getByRole("button", { name: "Add label" }).click();
  await b.locator("#label-list").getByText("Web label", { exact: true }).waitFor();
  await exportJson(b);
  await b.waitForFunction(() => document.querySelector("#export-out").value.length > 0);
  const exported = JSON.parse(await b.getByLabel("Export", { exact: true }).inputValue());
  if (exported.labels.find((label) => label.name === "Web label")?.color !== "indigo") throw new Error("Label color is not a desktop-compatible token");
  await tab(b, "Modules");
  await b.getByLabel("Module name").fill("Web module");
  await b.getByRole("button", { name: "Add module" }).click();
  await b.locator("#module-list").getByText("Web module", { exact: true }).waitFor();
  await tab(b, "Board");
  await b.getByLabel("Cycle name", { exact: true }).fill("Web cycle");
  await b.locator('#cycle-form input[name="start_date"]').fill("2026-12-01");
  await b.locator('#cycle-form input[name="end_date"]').fill("2026-11-30");
  await b.getByRole("button", { name: "Add cycle" }).click();
  await b.getByText("A cycle must end on or after", { exact: false }).waitFor();
  if (await b.getByLabel("Cycle name", { exact: true }).inputValue() !== "Web cycle") throw new Error("Invalid cycle draft was lost");
  await b.locator('#cycle-form input[name="end_date"]').fill("2026-12-14");
  await b.getByRole("button", { name: "Add cycle" }).click();
  await b.getByRole("button", { name: "Edit cycle Web cycle" }).click();
  await b.getByLabel("Name for Web cycle").fill("Cycle renamed");
  await b.getByRole("button", { name: "Save cycle" }).click();
  await b.getByRole("button", { name: "Edit cycle Cycle renamed" }).waitFor();
  for (const [oldName, newName, where] of [["Review web", "Review renamed", "Board"], ["Web label", "Label renamed", "Labels"], ["Web module", "Module renamed", "Modules"]]) {
    await tab(b, where);
    b.once("dialog", (dialog) => dialog.accept(newName));
    await b.getByRole("button", { name: `Rename ${oldName}` }).click();
    await b.getByRole("button", { name: `Rename ${newName}` }).waitFor();
  }
  await tab(b, "Board");
  const laneRow = b.locator("#lane-list li").filter({ hasText: "Review renamed" });
  await laneRow.getByLabel("Status for Review renamed").selectOption("done");
  await laneRow.getByRole("button", { name: "Save status" }).click();
  await tab(b, "Labels");
  const labelRow = b.locator("#label-list li").filter({ hasText: "Label renamed" });
  await labelRow.getByLabel("Color for Label renamed").selectOption("green");
  await labelRow.getByRole("button", { name: "Save color" }).click();
  await tab(b, "Modules");
  const moduleRow = b.locator("#module-list li").filter({ hasText: "Module renamed" });
  await moduleRow.getByLabel("Description for Module renamed").fill("Module details");
  await moduleRow.getByRole("button", { name: "Save description" }).click();
  await tab(b, "Board");
  await b.locator("#cycle-list").getByRole("button", { name: "Pin Cycle renamed" }).click();
  await tab(b, "Modules");
  await b.locator("#module-list").getByRole("button", { name: "Pin Module renamed" }).click();
  await b.locator("#pins").getByRole("button", { name: "Move Module renamed pin up" }).click();
  await b.waitForFunction(() => document.querySelector('#pins li:first-child button')?.textContent === 'Module renamed');
  await a.waitForFunction(() => document.querySelector('#pins li:first-child button')?.textContent === 'Module renamed', null, { timeout: 30000 });
  await b.locator("#pins").getByRole("button", { name: "Module renamed", exact: true }).click();
  await b.waitForFunction(() => document.activeElement?.getAttribute('aria-label') === 'Rename Module renamed');
  await b.locator("#pins").getByRole("button", { name: "Cycle renamed", exact: true }).click();
  await b.waitForFunction(() => document.activeElement?.getAttribute('aria-label') === 'Pin Cycle renamed' || document.activeElement?.getAttribute('aria-label') === 'Unpin Cycle renamed');
  await b.locator("#pins").getByRole("button", { name: "Unpin Module renamed" }).click();
  await a.waitForFunction(() => !document.querySelector('#pins')?.textContent.includes('Module renamed'), null, { timeout: 30000 });
  await b.getByLabel("Task title").fill("   ");
  await b.getByRole("button", { name: "Add task" }).click();
  await b.getByText("Could not create task", { exact: false }).waitFor();
  if ((await b.getByLabel("Task title").inputValue()) !== "   ") throw new Error("Invalid input was discarded");
  await b.getByLabel("Task title").fill("Created in browser two");
  await b.getByRole("button", { name: "Add task" }).click();
  await a.getByText("Created in browser two", { exact: false }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Kanban", exact: true }).click();
  const card = b.locator("#board").getByRole("button", { name: /Created in browser two/ });
  await card.waitFor();
  await card.focus();
  await b.keyboard.press("Enter");
  await b.getByRole("complementary", { name: "Task details" }).getByRole("heading", { name: /Created in browser two/ }).waitFor();
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.getByLabel("Title", { exact: true }).fill("Edited in browser two");
  await b.getByLabel("Notes", { exact: true }).fill("Shared notes");
  await b.locator('#task-detail select[name="type"]').selectOption("bug");
  await b.locator('#task-detail select[name="priority"]').selectOption("high");
  await b.locator("#task-detail").getByLabel("Lane").selectOption({ label: "Review renamed" });
  await b.locator("#task-detail").getByLabel("Module").selectOption({ label: "Module renamed" });
  await b.locator("#task-detail").getByRole("group", { name: "Labels" }).getByLabel("Label renamed").check();
  await b.getByRole("button", { name: "Save task" }).click();
  const filteredCard = b.locator("#board").getByRole("button", { name: /Edited in browser two/ });
  await filteredCard.waitFor();
  // Opens the filter menu (a disclosure) if needed and returns one of its check boxes.
  const filterBox = async (menu, name) => {
    const details = b.locator("details.filter-menu").filter({ has: b.locator("summary", { hasText: new RegExp(`^${menu}`) }) });
    if (!(await details.evaluate((element) => element.open))) await details.locator("summary").click();
    return b.getByRole("group", { name: `Filter by ${menu.toLowerCase()}` }).getByLabel(name, { exact: true });
  };
  await (await filterBox("Type", "Bug")).check();
  await (await filterBox("Priority", "Low")).check();
  await filteredCard.waitFor({ state: "hidden" });
  await (await filterBox("Priority", "High")).check(); // Low or High: the high-priority bug shows again
  await filteredCard.waitFor();
  await b.locator("details.filter-menu summary", { hasText: "Priority (2)" }).waitFor();
  await b.keyboard.press("Escape"); // the open menu would sit over the view buttons now that the toolbar has a Display menu
  await b.getByRole("button", { name: "List", exact: true }).click();
  await b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ }).waitFor();
  await (await filterBox("Type", "Bug")).uncheck();
  await (await filterBox("Type", "Feature")).check();
  await b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ }).waitFor({ state: "hidden" });
  const listed = b.locator("#tasks").getByRole("button", { name: /Edited in browser two/ });
  await b.getByRole("button", { name: "Clear filters" }).click();
  await listed.waitFor();
  if (await (await filterBox("Type", "Feature")).isChecked()) throw new Error("Clear filters left the type filter set");
  await (await filterBox("Labels", "Label renamed")).check();
  await b.getByLabel("Filter by module").selectOption({ label: "Module renamed" });
  await listed.waitFor();
  await b.getByLabel("Hide done").check(); // its lane counts as done
  await listed.waitFor({ state: "hidden" });
  await b.getByLabel("Hide done").uncheck();
  await b.getByLabel("Due within a week").check(); // it has no due date
  await listed.waitFor({ state: "hidden" });
  if (!(await b.getByRole("status").filter({ hasText: /^Showing \d+ of \d+ tasks\.$/ }).count())) throw new Error("Filtered count is not announced");
  await b.getByRole("button", { name: "Clear filters" }).click();
  await listed.waitFor();
  if (await (await filterBox("Labels", "Label renamed")).isChecked()) throw new Error("Clear filters left the label filter set");
  await b.getByRole("button", { name: "Kanban", exact: true }).click();
  await b.locator('#task-detail select').first().selectOption({ label: "Cycle renamed" });
  await a.getByRole("button", { name: /Edited in browser two/ }).waitFor({ timeout: 30000 });
  await a.getByRole("button", { name: /Edited in browser two/ }).click();
  await a.waitForFunction(() => {
    const select = document.querySelector('#task-detail select');
    return select && select.selectedOptions[0]?.textContent === 'Cycle renamed';
  }, null, { timeout: 30000 });
  await b.getByRole("button", { name: "Pin task", exact: true }).click();
  await a.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).waitFor({ timeout: 30000 });
  await b.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).click();
  await a.locator("#pins").getByRole("button", { name: "Unpin Edited in browser two" }).waitFor({ state: "hidden", timeout: 30000 });
  await b.getByRole("button", { name: "Edit cycle Cycle renamed" }).click();
  await b.getByLabel("Name for Cycle renamed").fill("Unfinished cycle draft");
  await a.getByText("Manage Synced project", { exact: true }).click();
  await a.getByRole("button", { name: "Edit cycle Cycle renamed" }).click();
  await a.getByLabel("Name for Cycle renamed").fill("Cycle changed remotely");
  await a.getByRole("button", { name: "Save cycle" }).click();
  await a.getByRole("button", { name: "Edit cycle Cycle changed remotely" }).waitFor();
  await b.getByRole("button", { name: "Sync now" }).click();
  await b.waitForFunction(() => document.querySelector("#cycle-list")?.textContent.includes("Cycle changed remotely"), null, { timeout: 30000 });
  await b.getByRole("button", { name: "Save cycle" }).click();
  await b.getByText("The cycle changed elsewhere", { exact: false }).waitFor();
  if (await b.locator('#cycle-list input').first().inputValue() !== "Unfinished cycle draft") throw new Error("Cycle draft was lost after conflict");
  await b.locator("#cycle-list").getByRole("button", { name: "Cancel" }).click();
  b.once("dialog", (dialog) => dialog.accept());
  await b.getByRole("button", { name: "Delete cycle Cycle changed remotely" }).click();
  await a.waitForFunction(() => {
    const select = document.querySelector('#task-detail select');
    return select && select.selectedOptions[0]?.textContent === 'None' && select.options.length === 1;
  }, null, { timeout: 30000 });
  if (await a.locator("#pins").getByRole("button", { name: /Cycle changed remotely/ }).count()) throw new Error("Deleting a cycle left its pin");
  await a.getByRole("heading", { name: /Edited in browser two/ }).waitFor();
  await a.getByRole("complementary", { name: "Task details" }).getByText("Label renamed", { exact: true }).waitFor();
  await a.getByRole("complementary", { name: "Task details" }).getByText("Module renamed", { exact: true }).waitFor();
  await a.getByText("History", { exact: true }).click();
  await a.locator("#task-history").getByText("Created in browser two", { exact: false }).waitFor();
  await a.waitForFunction(() => document.querySelector("#lane-list li:nth-child(2)")?.textContent.includes("Review renamed"));
  await a.getByRole("button", { name: "Edit project" }).click();
  await a.locator("#project-editor").getByLabel("Project notes").fill("Shared project notes");
  await a.locator("#project-editor").getByLabel("Project colour").selectOption("green");
  await a.locator("#project-editor").getByLabel("Project icon").selectOption("🚀");
  await a.getByRole("button", { name: "Save project" }).click();
  await a.locator("#projects .project-icon").getByText("🚀").waitFor();
  let projectSynced = false;
  for (let attempt = 0; attempt < 30 && !projectSynced; attempt++) {
    await b.getByRole("button", { name: "Sync now" }).click();
    await exportJson(b);
    const snapshot = JSON.parse(await b.getByLabel("Export", { exact: true }).inputValue());
    projectSynced = snapshot.projects.some((project) => project.name === "Synced project" && project.notes === "Shared project notes" && project.color === "green" && project.icon === "🚀");
    if (!projectSynced) await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  if (!projectSynced) throw new Error("Project notes did not sync to the second browser");
  await b.getByRole("button", { name: "Edit project" }).click();
  await b.locator("#project-editor").getByLabel("Project notes").fill("Unfinished project draft");
  await a.getByRole("button", { name: "Edit project" }).click();
  await a.locator("#project-editor").getByLabel("Project notes").fill("Project changed elsewhere");
  await a.getByRole("button", { name: "Save project" }).click();
  let changedProjectSynced = false;
  for (let attempt = 0; attempt < 30 && !changedProjectSynced; attempt++) {
    await b.getByRole("button", { name: "Sync now" }).click();
    await exportJson(b);
    const snapshot = JSON.parse(await b.getByLabel("Export", { exact: true }).inputValue());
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
  await a.waitForFunction(() => [...document.querySelectorAll("#lane-list li")].some((row) => row.textContent.includes("Review renamed") && row.querySelector("select")?.value === "done"));
  await a.getByRole("button", { name: "Edit task" }).click();
  await a.getByLabel("Title", { exact: true }).fill("An unfinished edit");
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.getByLabel("Title", { exact: true }).fill("Changed elsewhere");
  await b.getByRole("button", { name: "Save task" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ timeout: 30000 });
  await a.getByRole("button", { name: "Save task" }).click();
  await a.getByRole("alert").getByText("This task changed elsewhere", { exact: false }).waitFor();
  await a.getByRole("button", { name: "Cancel edit" }).click();
  await b.getByRole("button", { name: "Close details" }).click();
  await b.keyboard.press("Control+k");
  await b.getByLabel("Search projects and tasks").fill("Shared notes");
  await b.locator("#search-results").getByRole("button", { name: /Changed elsewhere/ }).click();
  await b.getByRole("complementary", { name: "Task details" }).getByText("Shared notes", { exact: true }).waitFor();
  await b.getByRole("button", { name: "Archive task" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ state: "detached", timeout: 30000 });
  await b.getByText("Archived tasks", { exact: true }).click();
  await b.getByRole("button", { name: "Restore Changed elsewhere" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ timeout: 30000 });
  await b.getByLabel("Task title").fill("Deleted in browser");
  await b.getByRole("button", { name: "Add task" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Deleted in browser/ }).waitFor({ timeout: 30000 });
  b.once("dialog", (dialog) => dialog.accept());
  await b.locator("#board").getByRole("button", { name: /Deleted in browser/ }).press("Delete");
  await b.locator("#board").getByRole("button", { name: /Deleted in browser/ }).waitFor({ state: "detached" });
  await a.locator("#tasks").getByRole("button", { name: /Deleted in browser/ }).waitFor({ state: "detached", timeout: 30000 });
  // New task dialog with fields and a due preset, then Copy ID and Ctrl+Enter mark done.
  await b.getByRole("button", { name: "New task…" }).click();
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
  await b.getByLabel("Task title").fill("Blocker task");
  await b.getByRole("button", { name: "Add task" }).click();
  await b.locator("#board").getByRole("button", { name: /Blocker task/ }).click();
  await b.getByLabel("Link target").fill(dialogId);
  await b.getByRole("button", { name: "Add link" }).click();
  await dialogCard.getByText("Blocked", { exact: true }).waitFor({ timeout: 30000 });
  await boardCard.click();
  await b.getByRole("button", { name: "Copy ID" }).click();
  await b.locator("#board-status").getByText(dialogId).waitFor();
  await b.getByRole("button", { name: "Mark done" }).waitFor();
  await boardCard.focus();
  await b.keyboard.press("Control+Enter");
  await b.getByRole("button", { name: "Mark done" }).waitFor({ state: "detached" });
  for (const title of ["Dialog task", "Blocker task"]) {
    b.once("dialog", (dialog) => dialog.accept());
    await b.locator("#board").getByRole("button", { name: new RegExp(title) }).press("Delete");
    await a.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor({ state: "detached", timeout: 30000 });
  }
  for (const title of ["Order one", "Order two"]) {
    await b.getByLabel("Task title").fill(title);
    await b.getByRole("button", { name: "Add task" }).click();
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
  await b.getByRole("button", { name: "Edit task" }).click();
  const notesBox = b.getByLabel("Notes", { exact: true });
  await notesBox.fill("## Steps <b>raw</b>\n[Docs](https://example.com/docs)\n\n- [ ] Check me");
  await notesBox.press("End");
  await notesBox.press("Enter");
  await notesBox.pressSequentially("Second");
  await notesBox.press("Enter");
  await notesBox.press("Enter"); // an empty item ends the list
  if (await notesBox.inputValue() !== "## Steps <b>raw</b>\n[Docs](https://example.com/docs)\n\n- [ ] Check me\n- [ ] Second\n") throw new Error(`Enter did not continue the checklist: ${JSON.stringify(await notesBox.inputValue())}`);
  await b.getByRole("button", { name: "Save task" }).click();
  await b.locator("#task-detail .notes").getByRole("heading", { name: "Steps <b>raw</b>", level: 2 }).waitFor();
  if (await b.locator("#task-detail .notes b").count()) throw new Error("Raw HTML in notes was rendered");
  if (await b.locator("#task-detail .notes").getByRole("link", { name: "Docs" }).getAttribute("target") !== "_blank") throw new Error("Notes link does not open in a new tab");
  await b.locator("#task-detail").getByRole("checkbox", { name: "Check me" }).check();
  await b.locator("#task-detail").getByRole("checkbox", { name: "Check me", checked: true }).waitFor();
  await b.waitForFunction(() => document.activeElement?.getAttribute("aria-label") === "Check me" && !document.activeElement.disabled, null, { timeout: 5000 })
    .catch(() => { throw new Error("Focus left the checklist box after saving it"); });
  await a.locator("#tasks").getByRole("button", { name: /Order one/ }).click();
  await a.locator("#task-detail").getByRole("checkbox", { name: "Check me", checked: true }).waitFor({ timeout: 30000 });
  if (await a.locator("#task-detail").getByRole("checkbox", { name: "Second" }).isChecked()) throw new Error("The wrong checklist item was ticked");
  await a.getByRole("button", { name: "Close details" }).click();
  await b.getByLabel("Task title").fill("Linked item");
  await b.getByRole("button", { name: "Add task" }).click();
  const linked = b.locator("#board").getByRole("button", { name: /Linked item/ });
  const linkedId = (await linked.textContent()).trim().split(" ")[0];
  const focusedTask = a.locator("#tasks").getByRole("button", { name: /Linked item/ });
  await focusedTask.waitFor({ timeout: 30000 });
  await focusedTask.focus();
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).click();
  await b.getByRole("button", { name: "Archive task" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).waitFor({ state: "detached", timeout: 30000 });
  if (!(await focusedTask.evaluate((button) => document.activeElement === button))) throw new Error("A sync update moved keyboard focus away from the remaining task");
  await b.getByRole("button", { name: "Restore Changed elsewhere" }).click();
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).waitFor();
  await a.getByRole("button", { name: "Kanban", exact: true }).click();
  const focusedCard = a.locator("#board").getByRole("button", { name: /Linked item/ });
  await focusedCard.focus();
  await linked.click();
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.locator("#task-detail").getByLabel("Lane").selectOption({ label: "Review renamed" });
  await b.getByRole("button", { name: "Save task" }).click();
  await a.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  if (!(await focusedCard.evaluate((button) => document.activeElement === button))) throw new Error("Moving a task to another lane lost keyboard focus");
  await a.keyboard.press("Control+[");
  await a.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Linked item/ }).waitFor({ state: "detached" });
  if (!(await focusedCard.evaluate((button) => document.activeElement === button))) throw new Error("Keyboard lane move lost focus");
  await a.keyboard.press("Control+]");
  await a.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Linked item/ }).waitFor();
  const arrow = await focusedCard.evaluate((button) => {
    const buttons = [...button.closest("section").querySelectorAll("button[data-task-id]")];
    return buttons.indexOf(button) === 0 ? "ArrowDown" : "ArrowUp";
  });
  await a.keyboard.press(arrow);
  if (!(await a.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Changed elsewhere/ }).evaluate((button) => document.activeElement === button))) throw new Error("Arrow key did not move focus between task cards");
  await focusedCard.dragTo(a.locator('#board section[aria-label="Backlog"]'));
  await b.locator('#board section[aria-label="Backlog"]').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  await focusedCard.dragTo(a.locator('#board section[aria-label="Review renamed"]'));
  await a.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Linked item/ }).waitFor();
  await focusedCard.focus();
  await a.keyboard.press("F2");
  await a.locator("#task-detail").getByLabel("Title", { exact: true }).waitFor();
  if (!(await a.locator("#task-detail").getByLabel("Title", { exact: true }).evaluate((input) => document.activeElement === input))) throw new Error("F2 did not focus the task title");
  await a.getByRole("button", { name: "Cancel edit" }).click();
  await a.getByRole("button", { name: "List", exact: true }).click();
  await a.locator("#tasks").getByRole("button", { name: /Changed elsewhere/ }).click({ timeout: 30000 });
  await b.locator('#board section[aria-label="Review renamed"]').getByRole("button", { name: /Linked item/ }).waitFor({ timeout: 30000 });
  await b.getByLabel("Task title").fill("Archived ordering fixture");
  await b.getByRole("button", { name: "Add task" }).click();
  await b.locator("#board").getByRole("button", { name: /Archived ordering fixture/ }).click();
  await b.getByRole("complementary", { name: "Task details" }).getByRole("heading", { name: /Archived ordering fixture/ }).waitFor();
  await b.getByRole("button", { name: "Edit task" }).click();
  await b.locator("#task-detail").getByLabel("Lane").selectOption({ label: "Review renamed" });
  await b.getByRole("button", { name: "Save task" }).click();
  await b.getByRole("button", { name: "Archive task" }).click();
  await b.locator("#board").getByRole("button", { name: /Changed elsewhere/ }).click();
  await b.getByRole("complementary", { name: "Task details" }).getByRole("heading", { name: /Changed elsewhere/ }).waitFor();
  await b.getByRole("button", { name: "Move to bottom of lane" }).click();
  await a.waitForFunction(() => [...document.querySelectorAll('#tasks button[data-task-id]')].at(-1)?.textContent.includes("Changed elsewhere"), null, { timeout: 30000 });
  await b.getByLabel("Link target").fill(linkedId);
  await b.getByRole("button", { name: "Add link" }).click();
  await b.getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor();
  await a.getByRole("complementary", { name: "Task details" }).getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: `Remove link to ${linkedId}` }).click();
  await a.getByRole("complementary", { name: "Task details" }).getByRole("button", { name: `Remove link to ${linkedId}` }).waitFor({ state: "detached", timeout: 30000 });
  await b.getByRole("button", { name: "Close details" }).click();
  for (const name of ["Label renamed", "Module renamed"]) {
    await tab(b, name === "Label renamed" ? "Labels" : "Modules");
    b.once("dialog", (dialog) => dialog.accept());
    await b.getByRole("button", { name: `Delete ${name}` }).click();
    await b.getByRole("button", { name: `Delete ${name}` }).waitFor({ state: "detached" });
  }
  const laneDialog = async (dialog) => {
    if (dialog.type() === "prompt") await dialog.accept("Backlog");
    else { await dialog.accept(); b.off("dialog", laneDialog); }
  };
  await tab(b, "Board");
  b.on("dialog", laneDialog);
  await b.getByRole("button", { name: "Delete Review renamed" }).click();
  await b.getByRole("button", { name: "Delete Review renamed" }).waitFor({ state: "detached" });
  await b.getByRole("button", { name: "List", exact: true }).click();
  await b.getByRole("button", { name: "New project…" }).click();
  await b.getByLabel("Project name").fill("Another project");
  await b.getByRole("button", { name: "Create project" }).click();
  await b.getByRole("button", { name: "Another project", exact: true }).waitFor();
  await b.getByRole("button", { name: "Archive project", exact: true }).click();
  await b.getByText("Archived projects", { exact: true }).click();
  await b.getByRole("button", { name: "Restore project Another project" }).waitFor();
  await a.getByText("Archived projects", { exact: true }).click();
  await a.getByRole("button", { name: "Restore project Another project" }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Restore project Another project" }).click();
  await a.getByRole("button", { name: "Another project", exact: true }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Move Another project up" }).click();
  await a.waitForFunction(() => document.querySelector("#projects li:first-child button")?.textContent === "Another project", null, { timeout: 30000 });
  await b.getByRole("button", { name: "Another project", exact: true }).click();
  await b.getByRole("button", { name: "Edit project" }).click();
  await b.locator("#project-editor").getByLabel("Project notes").fill("Draft while archived elsewhere");
  await a.getByRole("button", { name: "Another project", exact: true }).click();
  await a.getByRole("button", { name: "Archive project", exact: true }).click();
  await b.getByRole("button", { name: "Restore project Another project" }).waitFor({ timeout: 30000 });
  await b.getByRole("button", { name: "Restore project Another project" }).click();
  await b.getByRole("button", { name: "Another project", exact: true }).click();
  if (await b.locator("#project-editor").getByLabel("Project notes").inputValue() !== "Draft while archived elsewhere") throw new Error("Project draft was lost when another peer archived it");
  await b.locator("#project-editor").getByRole("button", { name: "Cancel" }).click();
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
  await b.context().setOffline(true);
  await b.reload();
  await b.getByText("Changed elsewhere", { exact: false }).waitFor({ timeout: 30000 });
  await b.getByLabel("Task title").fill("Created offline");
  await b.getByRole("button", { name: "Add task" }).click();
  await b.locator("#tasks").getByRole("button", { name: /Created offline/ }).waitFor();
  await b.context().setOffline(false);
  await b.getByRole("button", { name: "Sync now" }).click();
  await a.locator("#tasks").getByRole("button", { name: /Created offline/ }).waitFor({ timeout: 30000 });
  await b.route("**/v1/sync", (route) => route.abort());
  await b.getByRole("button", { name: "Sign out and remove local data" }).click();
  await b.getByText("Sign out failed; local data was kept", { exact: false }).waitFor({ timeout: 30000 });
  await b.getByText("Changed elsewhere", { exact: false }).waitFor();
  await b.unroute("**/v1/sync");
  await b.route("**/v1/devices/*", (route) => route.abort());
  await b.getByRole("button", { name: "Sign out and remove local data" }).click();
  await b.getByText("Sign out is incomplete; local data was kept", { exact: false }).waitFor({ timeout: 30000 });
  await b.reload();
  await b.getByText("Sign out was interrupted", { exact: false }).waitFor();
  await b.unroute("**/v1/devices/*");
  await b.getByRole("button", { name: "Retry sign out" }).click();
  await b.getByText("Not signed in", { exact: true }).waitFor({ timeout: 30000 });
  await b.getByText(/0 projects/).waitFor({ timeout: 30000 });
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
  if (server.exitCode === null) {
    const stopped = new Promise((r) => server.once("exit", r));
    server.kill();
    await stopped;
  }
  await rm(dir, { recursive: true, force: true });
}
