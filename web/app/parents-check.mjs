// Parent items, read only: card counts, the task panel, and that saving on the web keeps the parent. Serves dist with `vite preview`.
// There is no web control that sets a parent, so the check exports a store, adds parent_id to the JSON and imports it into a fresh one.
import { spawn, spawnSync } from "node:child_process";
import { chromium, firefox } from "playwright";

const port = 4174, origin = `http://127.0.0.1:${port}/`;
const assert = (ok, message) => { if (!ok) throw new Error(message); };
const server = spawn("npx", ["vite", "preview", "--host", "127.0.0.1", "--port", String(port), "--strictPort"], { shell: true, stdio: "ignore" });
let browser;
try {
  for (let tries = 0; ; tries++) {
    try { if ((await fetch(origin)).ok) break; } catch {}
    if (tries === 60) throw new Error("vite preview did not start");
    await new Promise((r) => setTimeout(r, 500));
  }
  const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox" ? await firefox.launch() : await chromium.launch({ channel: target });
  const open = async (options) => {
    const context = await browser.newContext(options);
    await context.addInitScript(() => { try { localStorage.setItem("openboard.gate", "off"); } catch {} });
    const page = await context.newPage();
    page.on("pageerror", (e) => { throw e; });
    await page.goto(origin); await page.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 });
    return page;
  };
  const panel = (page) => page.locator("#task-detail");
  const closePanel = async (page) => { await panel(page).getByRole("button", { name: "Close", exact: true }).click(); await panel(page).waitFor({ state: "hidden" }); };
  const exportData = async (page) => {
    await page.keyboard.press("Control+,");
    const settings = page.getByRole("dialog", { name: "Settings" });
    await settings.getByRole("tab", { name: "Data" }).click();
    await Promise.all([page.waitForEvent("download"), page.getByRole("button", { name: "Export JSON" }).click()]);
    const data = JSON.parse(await page.locator("#export-out").inputValue());
    await page.keyboard.press("Escape"); await settings.waitFor({ state: "hidden" });
    return data;
  };

  const source = await open();
  await source.getByRole("button", { name: "New project…" }).click();
  await source.getByLabel("Project name").fill("Tree");
  await source.getByRole("button", { name: "Create project" }).click();
  for (const title of ["Parent", "Child one", "Child two", "Grandchild"]) {
    await source.getByRole("button", { name: "New task", exact: true }).click();
    const dialog = source.getByRole("dialog", { name: /New task in/ });
    await dialog.getByLabel("Title", { exact: true }).fill(title);
    await dialog.getByLabel("Title", { exact: true }).press("Enter");
    await dialog.waitFor({ state: "hidden" });
    await source.locator("#tasks").getByRole("button", { name: title }).waitFor();
  }
  const data = await exportData(source);
  const tasksIn = (d) => d.tasks;
  const named = (d, title) => tasksIn(d).find((task) => task.title === title);
  const parentId = named(data, "Parent").id, childId = named(data, "Child one").id;
  named(data, "Child one").parent_id = parentId;
  named(data, "Child two").parent_id = parentId;
  named(data, "Grandchild").parent_id = childId; // not a direct subtask of Parent

  const page = await open();
  await page.keyboard.press("Control+,");
  await page.getByRole("dialog", { name: "Settings" }).getByRole("tab", { name: "Data" }).click();
  await page.locator("#import-file").setInputFiles({ name: "tree.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(data)) });
  await page.getByRole("dialog", { name: "Settings" }).getByText(/^Imported/).waitFor();
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: "Tree", exact: true }).click();

  const card = (title) => page.locator("#tasks button[data-task-id]").filter({ has: page.locator(".card-title", { hasText: new RegExp(`^${title}$`) }) });
  await card("Parent").getByText("0/2 subtasks").waitFor();
  assert(await page.getByRole("button", { name: /Parent.*0 of 2 subtasks done/ }).count() === 1, "The parent's card should say its count to a screen reader");
  assert(await card("Child two").getByText(/subtask/).count() === 0, "A card without subtasks should show no count");

  // Panel: Mark done on a subtask, from the keyboard, counts it.
  await card("Parent").press("Enter");
  const subtasks = panel(page).getByRole("region", { name: "Subtasks" });
  await subtasks.getByText("0 of 2 done").waitFor();
  assert(await subtasks.getByRole("listitem").count() === 2, "Only direct subtasks should be listed");
  await subtasks.getByRole("button", { name: /Child one$/ }).press("Enter");
  await panel(page).getByRole("heading", { name: "Child one" }).waitFor();
  await page.waitForFunction(() => document.activeElement?.id === "task-heading" && document.activeElement.textContent === "Child one");
  await panel(page).getByRole("button", { name: /Parent$/ }).waitFor();
  await panel(page).getByRole("button", { name: "Mark done" }).click();
  await panel(page).getByRole("button", { name: "Mark done" }).waitFor({ state: "detached" });

  // Saving on the web keeps the parent: a picker change and the edit form.
  await panel(page).getByLabel("Priority", { exact: true }).selectOption("high");
  await panel(page).getByText("Priority set to High").waitFor();
  await panel(page).getByRole("button", { name: "Edit task" }).click();
  await panel(page).getByLabel("Title", { exact: true }).fill("Child one renamed");
  await panel(page).getByRole("button", { name: /^Save/ }).click();
  await panel(page).getByRole("heading", { name: "Child one renamed" }).waitFor();
  await panel(page).getByRole("button", { name: /Parent$/ }).press("Enter");
  await subtasks.getByText("1 of 2 done").waitFor();
  assert((await subtasks.getByRole("listitem").filter({ hasText: "Child one renamed" }).textContent()).includes("Done"), "A done subtask should say its lane");

  // Reflow and forced colours: no sideways scroll at 320px, and the links stay visibly links.
  await page.setViewportSize({ width: 320, height: 640 });
  await page.emulateMedia({ forcedColors: "active" });
  assert(await panel(page).evaluate((aside) => aside.scrollWidth <= aside.clientWidth), "The panel should not scroll sideways at 320px");
  assert(await subtasks.getByRole("button").first().evaluate((b) => getComputedStyle(b).textDecorationLine === "underline"), "Subtask links should stay underlined");
  await closePanel(page);
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "The page should not scroll sideways at 320px");
  await page.emulateMedia({ forcedColors: "none" });
  await page.setViewportSize({ width: 1280, height: 800 });
  await card("Parent").getByText("1/2 subtasks").waitFor();

  // An archived subtask stops counting; an archived parent is named, not linked.
  const archive = async (title) => {
    await page.locator("#tasks .task-row").filter({ has: page.locator(".card-title", { hasText: new RegExp(`^${title}$`) }) }).locator(".task-menu-button").click();
    await page.locator("#task-menu").getByRole("menuitem", { name: "Archive" }).click();
    await card(title).waitFor({ state: "detached" });
  };
  await archive("Child two");
  await card("Parent").getByText("1/1 subtasks").waitFor();
  assert(await page.getByRole("button", { name: /1 of 1 subtask done/ }).count() === 1, "One subtask should read in the singular");
  await archive("Parent");
  await card("Child one renamed").press("Enter");
  await panel(page).getByText(/Parent \(archived\)/).waitFor();
  assert(await panel(page).getByRole("button", { name: /Parent/ }).count() === 0, "An archived parent should not be a button");
  await panel(page).getByLabel("Priority", { exact: true }).selectOption("low");
  await panel(page).getByText("Priority set to Low").waitFor();
  await closePanel(page);

  const after = await exportData(page);
  assert(named(after, "Child one renamed").parent_id === parentId, "Saving dropped the parent");
  assert(named(after, "Grandchild").parent_id === childId, "The grandchild lost its parent");
  console.log(`PASS ${target}: parents`);
} catch (error) {
  console.error(error);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (process.platform === "win32") spawnSync("taskkill", ["/pid", String(server.pid), "/t", "/f"]); else server.kill();
}
