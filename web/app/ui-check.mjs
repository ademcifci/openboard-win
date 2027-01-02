// Remembered project, layout and sidebar state, and the settings panel, in one browser with a temporary store.
import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { chromium, firefox } from "playwright";

const dir = await mkdtemp(join(tmpdir(), "openboard-web-ui-"));
const port = 18789;
const executable = resolve(process.env.OPENBOARD_TEST_EXECUTABLE || `../../full/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const external = process.env.OPENBOARD_TEST_ORIGIN; // a web server somewhere else (the Apache VM): nothing is started here
const server = external ? undefined : spawn(executable, ["--store", join(dir, "store.sqlite"), "serve", "--bind", `127.0.0.1:${port}`, "--web-root", resolve("dist")], { env: { ...process.env, OPENBOARD_SETUP_SECRET: "a sufficiently long setup secret" }, stdio: ["ignore", "ignore", "pipe"] });
let errors = "";
server?.stderr.on("data", (data) => { errors += data; });
const addTask = async (p, title) => { // New task dialog; Enter in its title creates the task
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const dialog = p.getByRole("dialog", { name: /New task in/ });
  await dialog.getByLabel("Title", { exact: true }).fill(title);
  await dialog.getByLabel("Title", { exact: true }).press("Enter");
  await dialog.waitFor({ state: "hidden" });
};
const assert = (ok, message) => { if (!ok) throw new Error(message); };
// The details panel is a modal dialog at every width, so the board, sidebar and toolbar are inert until it is closed.
const closePanel = async (p) => { const d = p.locator("#task-detail"); if (await d.isVisible()) { await d.getByRole("button", { name: "Close", exact: true }).click(); await d.waitFor({ state: "hidden" }); } };
const watchCsp = (context) => context.on("page", (page) => page.on("console", (message) => {
  if (/content.security.policy|refused to (load|execute|apply|connect|create)/i.test(message.text())) { console.error("CSP violation:", message.text()); process.exitCode = 1; }
}));
let browser;
try {
  const origin = external ?? `http://127.0.0.1:${port}`;
  for (let i = 0; i < 100 && !external; i++) { try { await fetch(origin); break; } catch { await new Promise((r) => setTimeout(r, 100)); } }
  const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox" ? await firefox.launch({ headless: true }) : await chromium.launch({ channel: target, headless: true });
  const newContext = browser.newContext.bind(browser); // these checks test local features: skip the sign-in card
  browser.newContext = async (options) => { const context = await newContext({ ignoreHTTPSErrors: !!external, ...options }); await context.addInitScript(() => { try { localStorage.setItem("openboard.gate", "off"); } catch {} }); watchCsp(context); return context; };
  const page = await (await browser.newContext()).newPage();
  page.on("pageerror", (e) => { throw e; });
  await page.goto(origin); await page.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  for (const name of ["One", "Two"]) {
    await page.getByRole("button", { name: "New project…" }).click();
    await page.getByLabel("Project name").fill(name);
    await page.getByRole("button", { name: "Create project" }).click();
    await page.getByRole("button", { name, exact: true }).waitFor();
  }
  const current = () => page.locator('#projects button[aria-current="true"]').first().textContent().then((text) => text.trim());
  const reload = async () => { await page.reload(); await page.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 }); };

  // Item 2: project, layout per project, sidebar.
  await page.getByRole("button", { name: "Two", exact: true }).click();
  await page.getByRole("button", { name: "Kanban", exact: true }).click();
  await page.getByRole("button", { name: "One", exact: true }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached" });
  await page.getByRole("button", { name: "Two", exact: true }).click();
  await page.locator("#board:not([hidden])").waitFor({ state: "attached" });
  await reload();
  assert(await current() === "Two", "Reload did not keep the project");
  assert(await page.locator("#board:not([hidden])").count(), "Reload did not keep the project's layout");
  await page.getByRole("button", { name: "One", exact: true }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached", timeout: 5000 }).catch(() => { throw new Error("Another project did not keep its own layout"); });

  // Alt+1..9 and Ctrl+Alt+arrows switch project (current is One, the first in the sidebar).
  const projectsAre = async (name, why) => { await page.waitForFunction((n) => document.querySelector('#projects button[aria-current="true"]')?.textContent.trim() === n, name, { timeout: 5000 }).catch(() => { throw new Error(why); }); };
  assert(await page.getByRole("button", { name: "Two", exact: true }).getAttribute("aria-keyshortcuts") === "Alt+2", "Project buttons should advertise Alt+digit");
  await page.locator("body").click({ position: { x: 1, y: 1 } });
  await page.keyboard.press("Alt+2"); await projectsAre("Two", "Alt+2 did not open Two");
  await page.keyboard.press("Control+Alt+ArrowLeft"); await projectsAre("One", "Ctrl+Alt+Left did not go to One");
  await page.keyboard.press("Control+Alt+ArrowLeft"); await projectsAre("Two", "Ctrl+Alt+Left did not wrap to Two");
  await page.keyboard.press("Control+Alt+ArrowRight"); await projectsAre("One", "Ctrl+Alt+Right did not wrap to One");
  await page.keyboard.press("Alt+9"); // no ninth project: nothing happens
  await page.getByLabel("Search projects and tasks").focus();
  await page.keyboard.press("Alt+2"); await page.waitForTimeout(200);
  assert(await current() === "One", "Alt+2 fired while typing in a field");
  await page.getByRole("button", { name: "Two", exact: true }).click();
  await page.getByRole("button", { name: "Two", exact: true }).focus();
  await page.keyboard.press("Alt+1"); await projectsAre("One", "Alt+1 did not open One");
  assert(await page.evaluate(() => document.activeElement?.textContent.trim() === "One"), "Focus did not follow to the project button");

  const toggle = page.getByRole("button", { name: /^(Hide|Show) sidebar$/ });
  await toggle.click();
  assert(await page.locator("#sidebar").isHidden() && await toggle.getAttribute("aria-expanded") === "false" && await toggle.getAttribute("aria-label") === "Show sidebar", "Toggle did not hide the sidebar");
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
    await addTask(page, title);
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
  const settingsTab = (name) => dialog.getByRole("tab", { name }).click();
  await settingsTab("Board");
  await dialog.getByLabel("Add new tasks to the top of the lane").check();
  await dialog.getByLabel("Kanban").check();
  await settingsTab("Appearance");
  await dialog.getByLabel("Dark").check();
  await dialog.getByRole("button", { name: "Close" }).click();
  const theme = () => page.evaluate(() => document.documentElement.dataset.theme);
  assert(await theme() === "dark", "Appearance Dark did not apply");
  await reload();
  assert(await theme() === "dark", "Appearance did not survive reload");
  await settingsButton.click();
  assert(!(await dialog.getByLabel("Confirm before deleting a task").isChecked()) && await dialog.getByLabel("Add new tasks to the top of the lane").isChecked()
    && await dialog.getByLabel("Kanban").isChecked() && await dialog.getByLabel("Dark").isChecked(), "Settings did not survive reload");
  await settingsTab("Appearance");
  await dialog.getByLabel("System").check();
  for (const scheme of ["light", "dark"]) {
    await page.emulateMedia({ colorScheme: scheme });
    await page.waitForFunction((expected) => document.documentElement.dataset.theme === expected, scheme, { timeout: 3000 }).catch(() => { throw new Error(`System appearance did not follow a ${scheme} system`); });
  }
  await settingsTab("Board");
  await dialog.getByLabel("List").check();
  await dialog.getByRole("button", { name: "Close" }).click();
  await page.locator("#tasks:not([hidden])").waitFor({ state: "attached" }); // no remembered layout here, so the default applies at once
  await addTask(page, "C top");
  await page.locator("#tasks").getByRole("button", { name: "C top" }).waitFor();
  assert((await titles())[0] === "C top", `Quick add should go to the top: ${await titles()}`);
  await page.getByRole("button", { name: "New task", exact: true }).click();
  await page.getByRole("dialog", { name: /New task in/ }).getByLabel("Title", { exact: true }).fill("D dialog");
  await page.getByRole("button", { name: "Create task" }).click();
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).waitFor();
  assert((await titles())[0] === "D dialog", `Dialog task should go to the top: ${await titles()}`);
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).press("Delete");
  await page.locator("#tasks").getByRole("button", { name: "D dialog" }).waitFor({ state: "detached" });
  assert(confirms === 1, "Delete still asked with the setting off");

  // Open on launch: Home wins without an address, an address still wins over Home.
  await settingsButton.click();
  await dialog.getByLabel("Home", { exact: true }).check();
  await dialog.getByRole("button", { name: "Close" }).click();
  const fresh = async (path) => { await page.goto("about:blank"); await page.goto(origin + path); await page.locator("#projects button").first().waitFor({ timeout: 20000 }); };
  await fresh("/");
  assert(await page.locator("#home:not([hidden])").count() === 1, "Open on launch Home should show Home with no address");
  await fresh("/#/p/Two/list");
  assert(await current() === "Two" && await page.locator("#home:not([hidden])").count() === 0, "A hash address should win over Open on launch Home");
  await settingsButton.click();
  await dialog.getByLabel("Last project").check();
  await dialog.getByRole("button", { name: "Close" }).click();
  await fresh("/");
  assert(await page.locator("#home:not([hidden])").count() === 0, "Open on launch Last project should not show Home");

  // Item 4: card actions menu and the New task / Add link shortcuts, in a fresh store.
  const m = await (await browser.newContext()).newPage();
  m.on("pageerror", (e) => { throw e; });
  await m.goto(origin); await m.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await m.getByRole("button", { name: "New project…" }).click();
  await m.getByLabel("Project name").fill("Menu");
  await m.getByRole("button", { name: "Create project" }).click();
  await m.getByRole("button", { name: "Menu", exact: true }).waitFor();
  const sections = m.getByRole("navigation", { name: "Project sections" });
  await sections.getByRole("button", { name: "Labels", exact: true }).click();
  await m.getByLabel("Label name").fill("Urgent bits");
  await m.getByRole("button", { name: "Add label" }).click();
  await m.locator("#label-list").getByText("Urgent bits", { exact: true }).waitFor();
  await sections.getByRole("button", { name: "Board", exact: true }).click();
  for (const title of ["Alpha", "Beta", "Gamma"]) {
    await addTask(m, title);
    await m.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor();
  }
  await m.getByRole("button", { name: "Kanban", exact: true }).click();
  const card = (title) => m.locator("#board").getByRole("button", { name: new RegExp(title) });
  const actions = (title) => m.locator("#board li").filter({ hasText: title }).getByRole("button", { name: /^Task actions for/ });
  const menu = m.getByRole("menu");
  const focusedName = () => m.evaluate(() => document.activeElement?.getAttribute("aria-label") ?? document.activeElement?.textContent.trim());
  await card("Alpha").focus();
  await m.keyboard.press("Tab");
  assert(/^Task actions for [A-Z]+-\d+$/.test(await focusedName()), `Tab from a card should reach its actions button: ${await focusedName()}`);
  await m.keyboard.press("Enter");
  await menu.waitFor();
  assert(await actions("Alpha").getAttribute("aria-expanded") === "true" && await focusedName() === "Open details", "Menu did not open on its first item");
  await m.keyboard.press("ArrowDown");
  assert(await focusedName() === "Edit", "ArrowDown did not move to the next item");
  await m.keyboard.press("End");
  assert(await focusedName() === "Delete…", "End did not move to the last item");
  await m.keyboard.press("Escape");
  await menu.waitFor({ state: "hidden" });
  assert(await actions("Alpha").evaluate((button) => document.activeElement === button) && await actions("Alpha").getAttribute("aria-expanded") === "false", "Esc did not return focus to the actions button");
  const choose = async (title, name, role = "menuitem") => { await actions(title).click(); await menu.getByRole(role, { name, exact: true }).click(); };
  await choose("Alpha", "High", "menuitemradio");
  await card("Alpha").getByText("High", { exact: true }).waitFor();
  await choose("Alpha", "Bug", "menuitemradio");
  await card("Alpha").getByText("Bug", { exact: true }).waitFor();
  await choose("Alpha", "Urgent bits", "menuitemcheckbox");
  await card("Alpha").getByText("Urgent bits").waitFor();
  await choose("Alpha", "Urgent bits", "menuitemcheckbox");
  await card("Alpha").getByText("Urgent bits").waitFor({ state: "detached" });
  await choose("Alpha", "Pin");
  await m.locator("#pins").getByRole("button", { name: "Unpin Alpha" }).waitFor();
  await choose("Alpha", "Unpin");
  await m.locator("#pins").getByRole("button", { name: "Unpin Alpha" }).waitFor({ state: "detached" });
  await choose("Alpha", "Copy ID");
  await m.locator("#board-status").getByText(/^(Copied|Could not copy)/).waitFor();
  await choose("Alpha", "Open details");
  await m.locator("#task-detail").getByRole("heading", { name: "Alpha" }).waitFor();
  const det = m.locator("#task-detail");
  assert(await det.getByText("Order and delete").count() === 0 && await det.getByRole("button", { name: "Copy ID" }).count() === 0, "The details panel keeps Copy ID and ordering in the More menu");
  assert(!(await m.locator("#task-links").evaluate((d) => d.open)), "Links should be collapsed when the task has none");
  await det.getByRole("button", { name: "More" }).click();
  assert(await det.getByRole("button", { name: "More" }).getAttribute("aria-expanded") === "true", "More should report expanded");
  assert((await m.getByRole("menuitem").allTextContents()).join("|") === "Copy ID|Pin task|Archive task|Move to top of lane|Move to bottom of lane|Delete task…", "The More menu lists the task commands");
  await m.keyboard.press("Escape");
  assert(await det.getByRole("button", { name: "More" }).evaluate((b) => document.activeElement === b), "Escape in the More menu should return focus to More");
  await closePanel(m);
  await choose("Beta", "Edit");
  await m.waitForFunction(() => document.activeElement?.getAttribute("name") === "title", null, { timeout: 5000 }).catch(() => { throw new Error("Edit from the menu did not focus the title"); });
  await m.getByRole("button", { name: "Cancel edit" }).click();
  await closePanel(m);
  await choose("Beta", "Edit");
  await det.getByRole("button", { name: "Close", exact: true }).click(); // from the edit form, Close closes the panel, not just the form
  await det.waitFor({ state: "hidden", timeout: 5000 }).catch(() => { throw new Error("Close in the edit form left the panel open"); });
  await choose("Beta", "Add link…");
  await m.waitForFunction(() => document.activeElement?.id === "link-target", null, { timeout: 5000 }).catch(() => { throw new Error("Add link from the menu did not focus the link target"); });
  await closePanel(m);
  await choose("Gamma", "Mark done");
  await m.locator("#board-status").getByText("Gamma marked done.").waitFor();
  await actions("Gamma").click();
  assert(await menu.getByRole("menuitem", { name: "Mark done" }).count() === 0, "A done task still offers Mark done");
  await m.keyboard.press("Escape");
  await choose("Gamma", "Archive");
  await card("Gamma").waitFor({ state: "detached" });
  m.once("dialog", (d) => d.accept());
  await choose("Beta", "Delete…");
  await card("Beta").waitFor({ state: "detached" });
  // Shortcuts: Alt+N opens New task, Ctrl+Shift+L focuses the link target of the focused card.
  await m.locator("body").click({ position: { x: 1, y: 1 } });
  await m.keyboard.press("Alt+n");
  await m.getByRole("dialog", { name: /New task in/ }).waitFor();
  await m.keyboard.press("Alt+n"); // a dialog is open: ignored
  await m.keyboard.press("Escape");
  await m.getByRole("dialog", { name: /New task in/ }).waitFor({ state: "hidden" });
  await m.getByLabel("Search projects and tasks").focus();
  await m.keyboard.press("Alt+n"); // typing in a field: ignored
  assert(await m.getByRole("dialog", { name: /New task in/ }).count() === 0 || !(await m.getByRole("dialog", { name: /New task in/ }).isVisible()), "Alt+N fired while typing");
  await card("Alpha").focus();
  await m.keyboard.press("Control+Shift+L");
  await m.waitForFunction(() => document.activeElement?.id === "link-target", null, { timeout: 5000 }).catch(() => { throw new Error("Ctrl+Shift+L did not focus the link target"); });
  await closePanel(m);

  // Display menu: chips and the backlog lane can be hidden, and the choice survives a reload.
  const displayButton = m.getByRole("button", { name: /^Display/ });
  const displayBox = (name) => m.getByRole("menu").getByRole("menuitemcheckbox", { name });
  const openDisplay = async () => { if (await displayButton.getAttribute("aria-expanded") !== "true") await displayButton.click(); };
  await card("Alpha").getByText("High", { exact: true }).waitFor();
  await openDisplay();
  assert(await displayBox("Priority").isChecked() && !(await displayBox("Module").isChecked()) && await displayBox("Backlog column").isChecked(), "Display defaults should match the desktop");
  await displayBox("Priority").uncheck();
  await card("Alpha").getByText("High", { exact: true }).waitFor({ state: "detached" });
  await displayBox("Compact cards").check();
  await m.locator("#board.compact").waitFor({ timeout: 5000 }).catch(() => { throw new Error("Compact cards did not set the board class"); });
  await displayBox("Backlog column").uncheck();
  await m.locator('#board section:has(> h2:has-text("Backlog"))').waitFor({ state: "detached", timeout: 5000 }).catch(() => { throw new Error("The backlog lane should be hidden in Kanban"); });
  await m.keyboard.press("Escape");
  assert(await displayButton.getAttribute("aria-expanded") === "false" && await displayButton.evaluate((b) => document.activeElement === b), "Esc did not close the Display menu and return focus to its button");
  await m.getByRole("button", { name: "New task", exact: true }).click();
  const stash = m.getByRole("dialog", { name: /New task in/ });
  await stash.getByLabel("Title", { exact: true }).fill("Stashed");
  await stash.getByLabel("Lane").selectOption({ label: "Backlog" });
  await stash.getByRole("button", { name: "Create task" }).click();
  await m.locator("#board-status").getByText("Stashed added.").waitFor();
  assert(await card("Stashed").count() === 0, "A backlog task showed in Kanban with the backlog hidden");
  await m.getByRole("button", { name: "List", exact: true }).click();
  await m.locator("#tasks:not([hidden])").waitFor({ state: "attached" });
  assert(await m.locator("#tasks").getByRole("button", { name: /Stashed/ }).count() === 0 && await m.locator('#tasks h2:has-text("Backlog")').count() === 0, "The hidden backlog lane should not show in the List either");
  await m.getByRole("button", { name: "Kanban", exact: true }).click();
  await m.waitForFunction(() => location.hash.endsWith("/board")); // the address (and so a reload) follows the async refresh
  await m.reload();
  await m.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
  await m.locator("#board.compact").waitFor({ timeout: 5000 }).catch(() => { throw new Error("Compact did not survive a reload"); });
  assert(await m.locator('#board section:has(> h2:has-text("Backlog"))').count() === 0 && await card("Alpha").count() === 0, "Hidden backlog did not survive a reload");
  await openDisplay();
  await displayBox("Backlog column").check();
  await m.locator('#board section:has(> h2:has-text("Backlog"))').waitFor();
  await m.getByRole("button", { name: "List", exact: true }).click();
  await m.locator("#tasks").getByRole("button", { name: /Alpha/ }).waitFor();
  assert(await m.locator("#tasks").getByText("High", { exact: true }).count() === 0, "Hidden priority did not survive a reload");
  await m.getByRole("button", { name: "Kanban", exact: true }).click();

  // App shell header: breadcrumb, shortcuts dialog (button and F1), filter status line.
  await m.getByRole("navigation", { name: "Breadcrumb" }).getByRole("button", { name: "Projects", exact: true }).waitFor();
  await m.getByRole("button", { name: "Keyboard shortcuts" }).click();
  const help = m.getByRole("dialog", { name: "Keyboard shortcuts" });
  await help.waitFor();
  await m.keyboard.press("Escape");
  await help.waitFor({ state: "hidden" });
  await m.keyboard.press("F1");
  await help.waitFor();
  await m.keyboard.press("Escape");
  const filterBar = m.getByRole("group", { name: "Filter and view tasks" });
  await filterBar.getByRole("button", { name: /^Priority/ }).click();
  await m.getByRole("menu").getByRole("menuitemcheckbox", { name: "High" }).click();
  assert(await m.getByRole("menu").getByRole("menuitemcheckbox", { name: "High" }).getAttribute("aria-checked") === "true" && await filterBar.getByRole("button", { name: /^Priority \(1\)/ }).getAttribute("aria-expanded") === "true", "A filter item should toggle and keep its menu open");
  await m.keyboard.press("Escape");
  await m.locator("#filter-status").getByText(/^Showing \d+ of \d+ tasks · Priority: High$/).waitFor();
  await m.getByRole("button", { name: "Clear filters" }).click();
  await m.getByRole("button", { name: "Clear filters" }).waitFor({ state: "hidden" });
  await m.getByRole("navigation", { name: "Breadcrumb" }).getByRole("button", { name: "Projects", exact: true }).click();
  await m.getByRole("heading", { name: /^Good (morning|afternoon|evening)$/, level: 1 }).waitFor();
  await m.getByRole("button", { name: "Menu", exact: true }).click();
  await m.getByRole("heading", { name: "Menu", level: 1 }).waitFor();

  // Item 5: Home, project tabs, at the smallest window and on a phone, in a fresh store.
  const h = await (await browser.newContext({ viewport: { width: 800, height: 600 } })).newPage();
  h.on("pageerror", (e) => { throw e; });
  await h.goto(origin); await h.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await h.getByRole("heading", { name: /^Good (morning|afternoon|evening)$/, level: 1 }).waitFor();
  await h.getByRole("heading", { name: "No projects yet", level: 2 }).waitFor();
  assert(/New project in the sidebar.*Settings › Data/.test(await h.locator("#home-empty").textContent()) && await h.locator("#home .stats").count() === 0, "Empty Home should point to New project and Settings › Data");
  for (const name of ["P1", "P2"]) {
    await h.getByRole("button", { name: "New project…" }).click();
    await h.getByLabel("Project name").fill(name);
    await h.getByRole("button", { name: "Create project" }).click();
    await h.getByRole("heading", { name, level: 1 }).waitFor();
  }
  await h.getByRole("button", { name: "P1", exact: true }).click();
  await h.getByRole("heading", { name: "P1", level: 1 }).waitFor();
  await h.getByRole("button", { name: "New task", exact: true }).click();
  const due = h.getByRole("dialog", { name: /New task in/ });
  await due.getByLabel("Title", { exact: true }).fill("Due tomorrow");
  await due.getByRole("button", { name: "Tomorrow" }).click();
  await due.getByRole("button", { name: "Create task" }).click();
  await h.locator("#tasks").getByRole("button", { name: /Due tomorrow/ }).waitFor();
  await addTask(h, "No date");
  await h.locator("#tasks").getByRole("button", { name: /No date/ }).waitFor();
  await h.getByRole("button", { name: /^New task/ }).click();
  const late = h.getByRole("dialog", { name: /New task in/ });
  await late.getByLabel("Title", { exact: true }).fill("Long overdue");
  await late.getByLabel("Due date", { exact: true }).fill("2020-01-01");
  await late.getByRole("button", { name: "Create task" }).click();
  await h.locator("#tasks").getByRole("button", { name: /Long overdue/ }).waitFor();
  await h.getByRole("button", { name: "Home", exact: true }).click();
  await h.getByRole("heading", { name: /^Good (morning|afternoon|evening)$/, level: 1 }).waitFor();
  await h.getByRole("button", { name: /^P1\s*3 open, 0 done$/ }).waitFor();
  await h.getByRole("button", { name: /^P2\s*0 open, 0 done$/ }).waitFor();
  // Home mirrors the desktop: stats, Overdue, Due this week, In progress, Projects.
  const homeStats = (await h.locator("#home .stats > div").allTextContents()).map((t) => t.replace(/\s+/g, " ").trim());
  assert(homeStats.join("|") === "Open3|In progress0|Overdue1|Done0", `Home stat row: ${homeStats}`);
  assert((await h.locator("#home-body h2").allTextContents()).map((t) => t.replace(/\s+/g, " ").trim()).join("|") === "Overdue (1)|Due this week (1)|In progress|Projects", "Home h2 order");
  assert(await h.locator("#home-date").isVisible() && await h.locator("#project-title").evaluate((e) => e.tagName) === "H1", "Home greeting is the h1 with a date under it");
  const homeRows = async (id) => (await h.locator(`#${id} li`).allTextContents()).map((t) => t.replace(/\s+/g, " ").trim());
  const lateRows = await homeRows("home-overdue"), soonRows = await homeRows("home-week");
  assert(lateRows.length === 1 && /^P1-3 Long overdue Overdue · 1 Jan 2020$/.test(lateRows[0]) && soonRows.length === 1 && /^P1-1 Due tomorrow /.test(soonRows[0]) && !/Overdue/.test(soonRows[0]), `Home due rows: ${lateRows} / ${soonRows}`);
  assert((await h.locator("#home-doing > p").textContent()) === "Nothing in progress right now.", "Home In progress empty text");
  await h.getByRole("button", { name: "Search", exact: true }).click();
  assert(await h.evaluate(() => document.activeElement?.id) === "search", "Home Search should focus the sidebar search");
  await h.locator("#home-overdue").getByRole("button", { name: /Long overdue/ }).click();
  await h.getByRole("heading", { name: "Long overdue" }).waitFor();
  assert(await h.evaluate(() => document.activeElement?.closest("#task-detail") !== null), "Opening a task from Home should focus the task panel");
  await h.keyboard.press("Escape"); // the panel is a modal drawer at 800 px
  await h.getByRole("button", { name: "Home", exact: true }).click();
  await h.locator("#home:not([hidden]) #home-projects").waitFor(); await h.waitForFunction(() => document.querySelector("#projects [aria-current=true]") === null);
  await h.getByRole("button", { name: /^P2\s*0 open, 0 done$/ }).click();
  await h.getByRole("heading", { name: "P2", level: 1 }).waitFor();
  await h.getByRole("button", { name: "Home", exact: true }).click();
  await h.locator("#home:not([hidden]) #home-projects").waitFor(); await h.waitForFunction(() => document.querySelector("#projects [aria-current=true]") === null);
  assert(await h.locator('#projects [aria-current]:not([aria-current="false"])').count() === 0 && await h.locator("#home-button").getAttribute("aria-current") === "true", "A project is marked current on Home");
  assert(await h.locator("#status").textContent() === "2 projects", `Home status should only count projects: ${await h.locator("#status").textContent()}`);
  await h.reload();
  await h.getByRole("heading", { name: /^Good (morning|afternoon|evening)$/, level: 1 }).waitFor();
  await h.getByRole("button", { name: /Due tomorrow/ }).click();
  await h.locator("#task-detail").getByRole("heading", { name: "Due tomorrow" }).waitFor();
  const tabs = h.getByRole("navigation", { name: "Project sections" });
  const currentTab = async () => (await tabs.locator('[aria-current="page"]').allTextContents()).join();
  assert(await currentTab() === "Board", "The Board tab should be current by default");
  // At 800 px the details panel is a drawer over the right edge: Escape closes it and focus returns to the card.
  await h.keyboard.press("Escape");
  await h.locator("#task-detail").waitFor({ state: "hidden" });
  assert(await h.getByRole("button", { name: /Due tomorrow/ }).evaluate((card) => document.activeElement === card), "Escape did not return focus to the card");
  await tabs.getByRole("button", { name: "Modules", exact: true }).click();
  await h.getByLabel("Module name").fill("Search");
  await h.getByRole("button", { name: "Add module" }).click();
  await h.locator("#module-list").getByText("Search", { exact: true }).waitFor();
  await h.locator("#project-setup-status").getByText("Added.").waitFor();
  await tabs.getByRole("button", { name: "Overview", exact: true }).click();
  assert(await h.locator("#project-setup-status").textContent() === "", "A stale status stayed after switching tabs");
  await tabs.getByRole("button", { name: "Modules", exact: true }).click();
  assert(await currentTab() === "Modules" && await h.locator("#tab-tasks").isHidden(), "Modules tab did not show");
  await h.reload();
  await h.locator("#module-list").getByText("Search", { exact: true }).waitFor({ state: "visible" });
  assert(await currentTab() === "Modules", "Reload did not keep the project's tab");
  await h.getByRole("button", { name: "P2", exact: true }).click();
  await h.getByRole("heading", { name: "P2", level: 1 }).waitFor();
  assert(await currentTab() === "Board", "Another project should start on its own tab");
  await h.getByRole("button", { name: "P1", exact: true }).click();
  await h.getByRole("heading", { name: "P1", level: 1 }).waitFor();
  assert(await currentTab() === "Modules", "Switching back lost the project's tab");
  for (const [width, height] of [[800, 600], [390, 844], [320, 568]]) {
    await h.setViewportSize({ width, height });
    await tabs.getByRole("button", { name: "Labels", exact: true }).click();
    await h.getByLabel("Label name").waitFor();
    for (const button of await tabs.getByRole("button").all()) {
      const box = await button.boundingBox();
      assert(box && box.x >= 0 && box.x + box.width <= width, `A tab is outside the ${width}px window`);
    }
    assert(await h.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `The page scrolls sideways at ${width}px`);
  }

  // Item 6: notes toolbar and code blocks (h is on the 800x600 window by now, with the Tasks tab remembered as Labels).
  await h.addInitScript(() => { window.__copied = ""; Object.defineProperty(navigator, "clipboard", { value: { writeText: async (text) => { window.__copied = text; } }, configurable: true }); });
  await h.reload();
  await h.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
  await tabs.getByRole("button", { name: "Board", exact: true }).click();
  const detail = h.locator("#task-detail");
  await h.locator("#tasks").getByRole("button", { name: /No date/ }).click();
  await detail.getByRole("button", { name: "Edit task" }).waitFor();
  await detail.locator("#edit-notes").click();
  const notes = detail.getByLabel("Notes", { exact: true });
  await h.waitForFunction(() => document.activeElement?.id === "notes-edit", null, { timeout: 5000 }).catch(() => { throw new Error("Edit notes should focus the notes field"); });
  const bar = detail.getByRole("toolbar", { name: "Format notes" });
  await notes.fill("say hello now");
  await notes.evaluate((area) => area.setSelectionRange(4, 9));
  await bar.getByRole("button", { name: "Bold" }).click();
  assert(await notes.inputValue() === "say **hello** now", `Bold: ${await notes.inputValue()}`);
  await notes.press("Control+i");
  assert(await notes.inputValue() === "say ***hello*** now", `Ctrl+I: ${await notes.inputValue()}`);
  await notes.fill("one\ntwo");
  await notes.evaluate((area) => area.setSelectionRange(0, 7));
  await bar.getByRole("button", { name: "Checklist" }).click();
  assert(await notes.inputValue() === "- [ ] one\n- [ ] two", `Checklist: ${await notes.inputValue()}`);
  assert(await bar.getByRole("button").evaluateAll((buttons) => buttons.filter((button) => button.tabIndex === 0).length) === 1, "The toolbar should be one tab stop");
  await bar.getByRole("button").first().focus();
  await h.keyboard.press("ArrowRight");
  assert(await h.evaluate(() => document.activeElement?.getAttribute("aria-label")) === "Italic", "ArrowRight did not move along the toolbar");
  await h.keyboard.press("End");
  assert(await h.evaluate(() => document.activeElement?.getAttribute("aria-label")) === "Inline code", "End did not reach the last button");
  await notes.fill('```js\nif (ok) { return "<b>x</b>"; } // done\n```\n\n```\nlet plain = 1\n```');
  await h.keyboard.press("Escape"); // saves and shows the rendered notes
  await h.waitForFunction(() => document.activeElement?.id === "edit-notes", null, { timeout: 5000 }).catch(() => { throw new Error("Escape should return focus to Edit notes"); });
  const block = detail.locator(".code-block").first();
  await block.waitFor();
  assert(await block.locator(".code-lang").textContent() === "js", "The code block lost its language label");
  assert(await detail.locator(".notes b").count() === 0, "Raw HTML in a code block was rendered");
  assert(await block.locator(".tok-keyword").first().textContent() === "if" && await block.locator(".tok-string").count() === 1 && await block.locator(".tok-comment").count() === 1, "Code was not coloured");
  assert(await detail.locator(".code-block").nth(1).locator("[class^=tok-]").count() === 0, "A block with no language should stay plain");
  await block.getByRole("button", { name: "Copy", exact: true }).click();
  await block.getByRole("button", { name: "Copied" }).waitFor();
  assert(await h.evaluate(() => window.__copied) === 'if (ok) { return "<b>x</b>"; } // done', "Copy did not copy the code");
  const colour = (selector) => block.locator(selector).first().evaluate((element) => getComputedStyle(element).color);
  for (const scheme of ["light", "dark"]) {
    await h.emulateMedia({ colorScheme: scheme });
    await h.waitForFunction((expected) => document.documentElement.dataset.theme === expected, scheme);
    const [keyword, comment, base] = [await colour(".tok-keyword"), await colour(".tok-comment"), await block.locator("pre").evaluate((pre) => getComputedStyle(pre).color)];
    assert(keyword !== base && comment !== base && keyword !== comment, `Code colours are not distinct in ${scheme}`);
  }

  // Notes in the panel: the rendered view, Edit notes, autosave while typing, Escape back to the view; clicking the text edits; boxes in the view save.
  await detail.locator("#edit-notes").click();
  const noteBox = detail.locator("#notes-edit"), noteSaved = detail.locator(".notes-editor .autosave-status");
  await noteBox.fill("- [ ] first box\n- [ ] second box\n\nSaved by pause");
  assert(await noteSaved.textContent() === "", "Notes announced saving before the pause ended");
  await noteSaved.getByText("Saved", { exact: true }).waitFor({ timeout: 6000 });
  await h.keyboard.press("Escape");
  await detail.locator(".notes").getByText("Saved by pause", { exact: true }).waitFor();
  assert(await detail.locator("#notes-edit").count() === 0 && await h.evaluate(() => document.activeElement?.id) === "edit-notes", "Escape in notes should show the rendered view with focus on Edit notes");
  assert(await detail.isVisible(), "Escape in the notes editor must not close the panel");
  await detail.locator(".notes input[type=checkbox]").first().check();
  await h.waitForFunction(() => document.querySelector("#task-detail .notes input[type=checkbox]")?.checked && !document.querySelector("#notes-edit") && !document.querySelector("#task-detail .notes[data-busy]"), null, { timeout: 5000 });
  assert(await detail.locator(".notes input[type=checkbox]").first().isChecked(), "A box in the rendered notes should save");
  await detail.locator(".notes").getByText("Saved by pause", { exact: true }).click(); // anywhere in the text that is not a link, button or box
  await detail.locator("#notes-edit").waitFor();
  await h.waitForFunction(() => document.activeElement?.id === "notes-edit", null, { timeout: 5000 }).catch(() => { throw new Error("Clicking the notes should edit them"); });
  await noteBox.fill("Saved on blur");
  await h.keyboard.press("Tab"); await h.keyboard.press("Shift+Tab"); // inside the toolbar and field: still editing
  assert(await detail.locator("#notes-edit").count() === 1, "Moving inside the notes editor should keep editing");
  await detail.getByRole("button", { name: "Edit task" }).focus();
  await detail.locator(".notes").getByText("Saved on blur", { exact: true }).waitFor();
  assert(await detail.locator("#notes-edit").count() === 0, "Leaving the notes editor should show the rendered view");
  // Preview while editing: off by default, follows the typing, escapes raw HTML, and focus inside it keeps editing.
  await detail.locator("#edit-notes").click();
  const previewToggle = detail.getByRole("button", { name: "Preview while editing" }), preview = detail.getByRole("region", { name: "Notes preview" });
  assert(await previewToggle.getAttribute("aria-pressed") === "false" && await preview.count() === 0, "The preview should be off by default");
  await previewToggle.click();
  const previewText = "**bold** <b>raw</b> [a link](https://example.com)\n\n- [ ] box";
  await noteBox.fill(previewText);
  await preview.locator("strong", { hasText: "bold" }).waitFor();
  assert(await preview.locator("b").count() === 0 && (await preview.textContent()).includes("<b>raw</b>") && await preview.locator("input[type=checkbox]").isDisabled(), "The preview should show raw HTML as text and keep boxes read-only");
  await preview.getByRole("link", { name: "a link" }).focus();
  await h.waitForTimeout(200);
  assert(await noteBox.count() === 1 && await noteBox.inputValue() === previewText, "Focus in the preview should keep editing and leave the draft alone");
  await noteBox.focus(); await h.keyboard.press("Escape");
  await detail.locator("#edit-notes").click();
  await preview.locator("strong", { hasText: "bold" }).waitFor(); // still on, and the saved note is what was typed
  assert(await noteBox.inputValue() === previewText, "The saved note should equal what was typed");
  await previewToggle.click(); await preview.waitFor({ state: "detached" });
  await noteBox.fill("Saved on blur"); await h.keyboard.press("Escape");
  await detail.locator(".notes").getByText("Saved on blur", { exact: true }).waitFor();
  // Autosave: the Edit task form keeps title only (after a pause, not per keystroke).
  await detail.getByRole("button", { name: "Edit task" }).click();
  assert(await detail.locator(".edit-form").getByLabel("Notes").count() === 0, "The Edit task form should not have a notes field");
  const saved = detail.locator(".autosave-status");
  await detail.getByLabel("Title", { exact: true }).fill("Autosaved title");
  assert(await saved.textContent() === "", "Autosave announced before the pause ended");
  await saved.getByText("Saved", { exact: true }).waitFor({ timeout: 6000 });
  await detail.getByRole("button", { name: "Cancel edit" }).click();
  await detail.getByRole("heading", { name: "Autosaved title" }).waitFor();
  await detail.locator(".notes").getByText("Saved on blur", { exact: true }).waitFor();

  // Web addresses: #/p/KEY/view, #/t/KEY-N, #/ for Home; reload, Back and typed addresses open them.
  const a = await (await browser.newContext()).newPage();
  a.on("pageerror", (e) => { throw e; });
  await a.goto(origin); await a.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  for (const name of ["One", "Two"]) {
    await a.getByRole("button", { name: "New project…" }).click();
    await a.getByLabel("Project name").fill(name);
    await a.getByRole("button", { name: "Create project" }).click();
    await a.getByRole("heading", { name, level: 1 }).waitFor();
  }
  const hash = () => a.evaluate(() => location.hash);
  const hashIs = (expected, why) => a.waitForFunction((h) => location.hash === h, expected, { timeout: 5000 }).catch(async () => { throw new Error(`${why}: ${await hash()}`); });
  await hashIs("#/p/TWO/list", "The address should name the open project and view");
  await a.getByRole("button", { name: "One", exact: true }).click();
  await a.getByRole("heading", { name: "One", level: 1 }).waitFor();
  await addTask(a, "First");
  await a.locator("#tasks").getByRole("button", { name: /First/ }).click();
  await hashIs("#/t/ONE-1", "Opening a task should put it in the address");
  await a.reload();
  await a.locator("#task-detail").getByRole("heading", { name: "First" }).waitFor({ timeout: 20000 });
  await a.evaluate(() => { location.hash = "#/p/TWO/list"; }); // the open panel is modal, so the sidebar is inert: switch by address
  await a.getByRole("heading", { name: "Two", level: 1 }).waitFor();
  await hashIs("#/p/TWO/list", "Switching project should change the address");
  await a.goBack();
  await a.locator("#task-detail").getByRole("heading", { name: "First" }).waitFor({ timeout: 5000 }).catch(() => { throw new Error("Back did not return to the task"); });
  await a.evaluate(() => { location.hash = "#/p/NOPE"; });
  await a.locator("#status").getByText("No project NOPE").waitFor({ timeout: 5000 });
  await a.getByRole("heading", { name: /^Good (morning|afternoon|evening)$/, level: 1 }).waitFor();
  await hashIs("#/", "An unknown project should show Home");
  await a.evaluate(() => { location.hash = "#/p/two/modules"; });
  await a.locator("#project-tabs").locator('[aria-current="page"]', { hasText: "Modules" }).waitFor({ timeout: 5000 });
  await hashIs("#/p/TWO/modules", "A typed address should be normalised");
  await a.getByRole("button", { name: "Board", exact: true }).click();
  await hashIs("#/p/TWO/list", "The Board tab should show the view in the address");
  assert(await a.evaluate(() => location.pathname) === "/", "The address changed the path");

  // Overview tab (desktop OverviewPage): numbers on a small seeded project, and label/module rows open the filtered Board.
  const o = await (await browser.newContext({ viewport: { width: 800, height: 600 } })).newPage();
  o.on("pageerror", (e) => { throw e; });
  await o.goto(origin); await o.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await o.getByRole("button", { name: "New project…" }).click();
  await o.getByLabel("Project name").fill("Ov");
  await o.getByRole("button", { name: "Create project" }).click();
  await o.getByRole("heading", { name: "Ov", level: 1 }).waitFor();
  const sectionTabs = o.getByRole("navigation", { name: "Project sections" });
  assert((await sectionTabs.getByRole("button").allTextContents()).join() === "Overview,Board,Modules,Labels", "The tabs should be Overview, Board, Modules, Labels");
  assert(await sectionTabs.locator('[aria-current="page"]').textContent() === "Board", "A new project should open on Board");
  await sectionTabs.getByRole("button", { name: "Labels", exact: true }).click();
  await o.getByLabel("Label name").fill("Bug fix");
  await o.getByRole("button", { name: "Add label" }).click();
  await o.locator("#label-list").getByText("Bug fix", { exact: true }).waitFor();
  await sectionTabs.getByRole("button", { name: "Modules", exact: true }).click();
  await o.getByLabel("Module name").fill("Search");
  await o.getByRole("button", { name: "Add module" }).click();
  await o.locator("#module-list").getByText("Search", { exact: true }).waitFor();
  await sectionTabs.getByRole("button", { name: "Board", exact: true }).click();
  const seed = async (title, fill) => {
    await o.getByRole("button", { name: /^New task/ }).click();
    const dialog = o.getByRole("dialog", { name: /New task in/ });
    await dialog.getByLabel("Title", { exact: true }).fill(title);
    await fill(dialog);
    await dialog.getByRole("button", { name: "Create task" }).click();
    await o.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor();
  };
  await seed("Late one", (d) => d.getByLabel("Due date", { exact: true }).fill("2020-01-01"));
  await seed("Moving one", async (d) => {
    await d.getByLabel("Lane").selectOption({ label: "In Progress" });
    await d.getByRole("button", { name: "Tomorrow" }).click();
    await d.getByRole("checkbox", { name: "Bug fix" }).check();
    await d.getByLabel("Module").selectOption({ label: "Search" });
  });
  await seed("Finished one", (d) => d.getByLabel("Lane").selectOption({ label: "Done" }));
  await sectionTabs.getByRole("button", { name: "Overview", exact: true }).click();
  const overview = o.locator("#tab-overview");
  await overview.locator("dl.stats").waitFor();
  const stats = await overview.locator("dl.stats > div").evaluateAll((items) => items.map((item) => `${item.querySelector("dt").textContent}=${item.querySelector("dd").textContent}`).join());
  assert(stats === "Open=2,In progress=1,Overdue=1,Done=1", `Overview numbers: ${stats}`);
  await overview.getByText("33% complete · 3 total").waitFor();
  assert(await overview.locator("#overview-progress").getAttribute("value") === "33", "The progress bar should show 33");
  const list = (name) => overview.locator("section").filter({ has: o.getByRole("heading", { name, exact: true }) }).getByRole("listitem").allTextContents();
  assert((await list("Due soon")).map((text) => text.replace(/\s+/g, " ").trim()).join("|").match(/Late one.*\|.*Moving one/), "Due soon should list the late task, then tomorrow's");
  const lateRow = (await list("Due soon"))[0].replace(/\s+/g, " ");
  assert(/Late one · Overdue · 1 Jan 2020$/.test(lateRow) && !/Overdue/.test((await list("Due soon"))[1]), `Overview should mark the overdue row and show its year: ${lateRow}`);
  assert((await list("Recently completed")).join().includes("Finished one"), "Recently completed should list the done task");
  assert((await list("Labels")).join().includes("Bug fix · 0/1 done") && (await list("Modules")).join().includes("Search · 0/1 done"), "Label and module rows should show their done counts");
  await o.reload();
  await sectionTabs.locator('[aria-current="page"]', { hasText: "Overview" }).waitFor({ timeout: 10000 }).catch(() => { throw new Error("Reload did not keep the Overview tab"); });
  await overview.getByRole("button", { name: /^Bug fix/ }).click();
  await sectionTabs.locator('[aria-current="page"]', { hasText: "Board" }).waitFor({ timeout: 5000 }).catch(() => { throw new Error("A label row should open the Board"); });
  await o.getByRole("group", { name: "Filter and view tasks" }).getByRole("button", { name: /^Labels \(1\)/ }).waitFor();
  await o.locator("#tasks").getByRole("button", { name: /Moving one/ }).waitFor();
  assert(await o.locator("#tasks").getByRole("button", { name: /Late one/ }).count() === 0, "The label filter should hide the other tasks");
  await sectionTabs.getByRole("button", { name: "Overview", exact: true }).click();
  await overview.getByRole("button", { name: /^Search/ }).click();
  await o.getByRole("group", { name: "Filter and view tasks" }).getByRole("button", { name: /^Module \(1\)/ }).waitFor({ timeout: 5000 })
    .catch(() => { throw new Error("A module row should set the module filter"); });
  // Search finds modules and opens them on the Modules tab.
  await o.getByLabel("Search projects and tasks").fill("Search");
  await o.getByRole("button", { name: /^Module: Search/ }).click();
  await sectionTabs.locator('[aria-current="page"]', { hasText: "Modules" }).waitFor({ timeout: 5000 }).catch(() => { throw new Error("A module search result should open the Modules tab"); });
  assert(await o.evaluate(() => document.activeElement?.closest("#module-list li")?.textContent.includes("Search")), "The module should be focused");
  assert(await o.getByLabel("Search projects and tasks").inputValue() === "", "Search should clear after opening a result");
  // An archived module is still found, and opening it opens the Archived group.
  await o.getByRole("button", { name: "Archive Search" }).click();
  await o.locator("#project-setup-status").getByText("Archived Search.").waitFor();
  await o.getByLabel("Search projects and tasks").fill("Search");
  await o.getByRole("button", { name: /^Archived module: Search/ }).click();
  await o.waitForFunction(() => document.activeElement?.closest("#archived-modules[open] li")?.textContent.includes("Search"), null, { timeout: 5000 });
  await o.getByRole("button", { name: "Restore Search" }).click();
  await o.locator("#project-setup-status").getByText("Restored Search.").waitFor();
  // Item 7: the web shows no cycles anywhere (data and sync are untouched).
  assert(await o.evaluate(() => !document.querySelector("#cycle-list, #cycle-form, #task-cycle") && !/\bcycles?\b/i.test(document.querySelector("main").innerText)), "Cycle UI should be gone");
  // Settings: shortcuts list, and modules and labels in the sidebar.
  await o.setViewportSize({ width: 800, height: 600 });
  const oSettings = o.getByRole("dialog", { name: "Settings" });
  assert(await o.locator("#side-parts").isHidden(), "Modules and labels should be off in the sidebar by default");
  await o.getByRole("button", { name: "Settings" }).click();
  await oSettings.getByRole("tab", { name: "Shortcuts" }).click();
  assert(await oSettings.locator("dl.shortcuts dt", { hasText: "Alt+1 to Alt+9" }).count() === 1 && await oSettings.locator("dl.shortcuts dt", { hasText: "Ctrl+Alt+Left / Right" }).count() === 1, "Shortcuts list is missing the project shortcuts");
  await oSettings.getByRole("tab", { name: "Appearance" }).click();
  await oSettings.getByLabel("Show modules and labels in the sidebar").check();
  await oSettings.getByRole("button", { name: "Close" }).click();
  const parts = o.locator("#side-parts");
  await parts.getByRole("button", { name: "Search", exact: true }).waitFor();
  await parts.getByRole("button", { name: "Search", exact: true }).click();
  await sectionTabs.locator('[aria-current="page"]', { hasText: "Modules" }).waitFor({ timeout: 5000 }).catch(() => { throw new Error("A sidebar module should open the Modules tab"); });
  await o.waitForFunction(() => document.activeElement?.closest("#module-list li")?.textContent.includes("Search"), null, { timeout: 5000 });
  await parts.getByRole("button", { name: "Bug fix", exact: true }).click();
  await o.getByRole("group", { name: "Filter and view tasks" }).getByRole("button", { name: /^Labels \(1\)/ }).waitFor({ timeout: 5000 }).catch(() => { throw new Error("A sidebar label should filter the board by it"); });
  await o.reload();
  await parts.getByRole("button", { name: "Bug fix", exact: true }).waitFor({ timeout: 10000 }).catch(() => { throw new Error("The sidebar setting did not survive reload"); });
  await sectionTabs.getByRole("button", { name: "Overview", exact: true }).click();
  await o.setViewportSize({ width: 390, height: 844 });
  assert(await o.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "Overview scrolls sideways at 390px");

  // Item 5: New project asks for key, colour and icon up front; errors stay in the dialog.
  const n = await (await browser.newContext()).newPage();
  n.on("pageerror", (e) => { throw e; });
  await n.setViewportSize({ width: 800, height: 600 });
  await n.goto(origin); await n.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  const opener = n.getByRole("button", { name: "New project…" });
  const pd = n.getByRole("dialog", { name: "New project" });
  await opener.click();
  await pd.waitFor();
  await n.keyboard.press("Escape");
  await pd.waitFor({ state: "hidden" });
  assert(await opener.evaluate((button) => document.activeElement === button), "Focus did not return to New project after Esc");
  await n.getByRole("button", { name: "Settings" }).focus();
  await n.keyboard.press("Control+Alt+O");
  await pd.waitFor();
  await pd.getByLabel("Project name").fill("Web stuff");
  await n.waitForFunction(() => document.querySelector('#new-project-dialog input[name="key"]').value === "WS", null, { timeout: 5000 }).catch(() => { throw new Error("The key was not suggested from the name"); });
  await pd.getByLabel("Project key").fill("toolong");
  await pd.getByRole("button", { name: "Create project" }).click();
  await pd.getByText("A project key is 1 to 5 letters", { exact: false }).waitFor();
  assert(await pd.getByLabel("Project name").inputValue() === "Web stuff", "A refused key lost the name");
  assert(await n.locator("#projects li").count() === 0, "A refused key still created a project");
  await pd.getByLabel("Project key").fill("webx");
  await pd.getByLabel("Project colour").selectOption("red");
  await pd.getByLabel("Project icon").selectOption("🚀");
  await pd.getByRole("button", { name: "Create project" }).click();
  await pd.waitFor({ state: "hidden" });
  await n.locator("#projects").getByRole("button", { name: "Web stuff", exact: true }).waitFor();
  assert(/^#\/p\/WEBX\//.test(await n.evaluate(() => location.hash)), `The address should name the new project: ${await n.evaluate(() => location.hash)}`);
  await n.locator("#project-menu").click();
  assert(await n.locator("#project-menu").getAttribute("aria-expanded") === "true", "The Project button should report its menu as expanded");
  assert((await n.getByRole("menuitem").allTextContents()).join("|") === "Edit project…|Edit theme…|Lanes…|Archived tasks…|Export project|Archive project|Delete project…", "The Project menu lists the project commands");
  await n.getByRole("menuitem", { name: "Edit project…" }).click();
  await n.getByLabel("Project key").waitFor();
  const got = await n.evaluate(() => [...document.querySelectorAll("#project-editor input, #project-editor select")].map((f) => f.value).join());
  assert(got === "Web stuff,WEBX,red,🚀", `The new project should have its key, colour and icon: ${got}`);
  await n.keyboard.press("Escape");
  await n.locator("#project-edit-dialog").waitFor({ state: "hidden" });
  assert(await n.locator("#project-menu").evaluate((b) => document.activeElement === b), "Escape in the edit dialog should return focus to the Project button");
  assert(await n.locator("#project-menu").getAttribute("aria-expanded") === "false", "The Project button should report its menu as collapsed");
  await n.setViewportSize({ width: 390, height: 844 });
  await n.getByRole("button", { name: "New project…" }).click();
  assert(await n.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "New project dialog scrolls sideways at 390px");

  // Focus after commands (windows/FOCUS.md), Kanban in a fresh store; and the card menu closing when the page scrolls.
  const f = await (await browser.newContext()).newPage();
  f.on("pageerror", (e) => { throw e; });
  await f.goto(origin); await f.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await f.getByRole("button", { name: "New project…" }).click();
  await f.getByLabel("Project name").fill("Focus");
  await f.getByRole("button", { name: "Create project" }).click();
  await f.getByRole("button", { name: "Focus", exact: true }).waitFor();
  const quick = async (title) => { await addTask(f, title); await f.locator("button[data-task-id]").filter({ hasText: title }).waitFor(); };
  for (const title of ["Row A", "Row B", "Row C", "Row D"]) await quick(title);
  assert(await f.evaluate(() => document.activeElement?.matches("#tasks button[data-task-id]")), "Creating a task should focus its card");
  await f.getByRole("button", { name: "Kanban", exact: true }).click();
  const fcard = (title) => f.locator("#board button[data-task-id]").filter({ hasText: title });
  const fmenu = f.getByRole("menu");
  const fchoose = async (title, name) => { await fcard(title).locator("xpath=..").getByRole("button", { name: /^Task actions for/ }).click(); await fmenu.getByRole("menuitem", { name, exact: true }).click(); };
  const focusIs = async (title, why) => { await f.waitForFunction((t) => document.activeElement?.matches("#board button[data-task-id]") && document.activeElement.textContent.includes(t), title, { timeout: 5000 }).catch(async () => { throw new Error(`${why}: ${await f.evaluate(() => document.activeElement?.outerHTML.slice(0, 80))}`); }); };
  f.on("dialog", (d) => d.accept());
  await fcard("Row B").focus(); await f.keyboard.press("Delete");
  await focusIs("Row C", "Delete on a middle card should focus the next one");
  await fcard("Row D").focus(); await f.keyboard.press("Delete");
  await focusIs("Row C", "Delete on the last card should focus the previous one");
  await fcard("Row C").focus(); await f.keyboard.press("Delete");
  await focusIs("Row A", "Delete on the last card should focus the previous one");
  await fcard("Row A").focus(); await f.keyboard.press("Delete");
  await f.waitForFunction(() => document.activeElement?.matches("#board section h2"), null, { timeout: 5000 }).catch(() => { throw new Error("Delete on the only card should focus the lane header"); });
  for (const title of ["Item 1", "Item 2", "Item 3"]) await quick(title);
  await fchoose("Item 1", "Mark done");
  await focusIs("Item 2", "Mark done from the menu should focus the next card");
  await fchoose("Item 2", "Archive");
  await focusIs("Item 3", "Archive from the menu should focus the next card");
  await f.getByRole("button", { name: "New task", exact: true }).click();
  await f.getByRole("dialog", { name: /New task in/ }).getByLabel("Title").fill("Added");
  await f.getByRole("button", { name: "Create task" }).click();
  await focusIs("Added", "New task should focus the new card");
  await f.locator("#project-menu").click();
  await f.getByRole("menuitem", { name: "Archived tasks…" }).click();
  await f.getByRole("button", { name: "Restore Item 2" }).click();
  await f.waitForFunction(() => document.activeElement?.matches("#archived-dialog #archived-heading"), null, { timeout: 5000 }).catch(() => { throw new Error("Restoring the last archived task should focus Close in the dialog"); });
  await f.keyboard.press("Escape");
  await f.locator("#archived-dialog").waitFor({ state: "hidden" });
  assert(await f.locator("#project-menu").evaluate((b) => document.activeElement === b), "Closing the archived dialog should return focus to the Project button");
  await fcard("Item 2").waitFor();
  await fcard("Item 3").locator("xpath=..").getByRole("button", { name: /^Task actions for/ }).click();
  await fmenu.waitFor();
  await f.evaluate(() => { document.querySelector(".content").style.paddingBottom = "2000px"; }); // make the content scrollable at any height
  await f.evaluate(() => document.querySelector(".content").scrollBy(0, 150));
  await fmenu.waitFor({ state: "hidden", timeout: 5000 }).catch(() => { throw new Error("Scrolling should close the card menu"); });
  // List: a row that stays in the list after Mark done keeps focus.
  await f.getByRole("button", { name: "List", exact: true }).click();
  await f.evaluate(() => document.querySelector(".content").scrollTo(0, 0));
  const row = f.locator("#tasks .task-row").filter({ hasText: "Item 3" });
  await row.getByRole("button", { name: /^Task actions for/ }).click();
  await fmenu.getByRole("menuitem", { name: "Mark done", exact: true }).click();
  await f.waitForFunction(() => document.activeElement?.matches("#tasks button[data-task-id]") && document.activeElement.textContent.includes("Item 3"), null, { timeout: 5000 }).catch(async () => { throw new Error(`Mark done in the List should keep focus on the row: ${await f.evaluate(() => document.activeElement?.outerHTML.slice(0, 80))}`); });

  // Move to lane from the card menu: Keep in the List, Leave in Kanban.
  const moveVia = async (scope, lane) => {
    await scope.locator("xpath=..").getByRole("button", { name: /^Task actions for/ }).click();
    await fmenu.getByRole("group", { name: "Lane" }).getByRole("menuitemradio", { name: lane, exact: true }).click();
  };
  await moveVia(f.locator("#tasks button[data-task-id]").filter({ hasText: "Item 3" }), "Backlog");
  await f.waitForFunction(() => (row => row?.textContent.includes("Item 3") && row.closest("[data-lane-id]").querySelector("h2").textContent.startsWith("Backlog"))(document.activeElement?.closest("#tasks .task-row")), null, { timeout: 5000 })
    .catch(async () => { throw new Error(`Lane move in the List should keep focus in the moved row: ${await f.evaluate(() => document.activeElement?.outerHTML.slice(0, 80))}`); });
  await f.getByRole("button", { name: "Kanban", exact: true }).click();
  await moveVia(fcard("Item 3"), "In Progress");
  await f.locator("#board section", { has: f.getByRole("heading", { name: /^In Progress/ }) }).locator("button[data-task-id]", { hasText: "Item 3" }).waitFor({ timeout: 5000 });
  await f.waitForFunction(() => document.activeElement !== document.body && !document.activeElement.textContent.includes("Item 3"), null, { timeout: 5000 })
    .catch(async () => { throw new Error(`Lane move in Kanban should leave focus on a neighbour: ${await f.evaluate(() => document.activeElement?.outerHTML.slice(0, 80))}`); });

  // Board and list are one Tab stop (roving tabindex): the card, then its actions button, then out of the board.
  await quick("Item 4"); await quick("Item 5");
  for (const [layout, host] of [["Kanban", "#board"], ["List", "#tasks"]]) {
    await f.getByRole("button", { name: layout, exact: true }).click();
    const cardOf = (text) => f.locator(`${host} button[data-task-id]`).filter({ hasText: text }).first();
    const stops = () => f.locator(`${host} button[data-task-id][tabindex="0"]`);
    const title = () => f.evaluate(() => document.activeElement?.querySelector(".card-title")?.textContent);
    const lane = () => f.evaluate(() => document.activeElement?.closest("section")?.dataset.laneId);
    const inside = () => f.evaluate((h) => !!document.activeElement?.closest(h), host);
    await stops().first().waitFor({ timeout: 5000 });
    await f.getByRole("button", { name: "New task", exact: true }).focus();
    await f.keyboard.press("Tab");
    assert(await inside() && await f.evaluate(() => document.activeElement.matches("button[data-task-id]")) && await stops().count() === 1, `${layout}: Tab from the control before should land on the one card stop: ${await f.evaluate(() => document.activeElement?.outerHTML.slice(0, 120))} stops ${await stops().count()}`);
    await f.keyboard.press("Tab");
    assert(await f.evaluate(() => document.activeElement.matches(".task-menu-button")), `${layout}: next Tab should reach the card's actions button`);
    await f.keyboard.press("Tab");
    assert(!await inside(), `${layout}: the third Tab should leave the board`);
    await cardOf("Item 4").focus();
    const first = layout === "Kanban" ? await f.evaluate(() => document.activeElement.closest("section").querySelector("button[data-task-id] .card-title").textContent) : await f.locator("#tasks .card-title").first().textContent();
    await f.keyboard.press("Home");
    assert(layout === "List" ? await f.evaluate(() => document.activeElement?.matches("#tasks > li:first-child > h2")) : await title() === first, `${layout}: Home should go to the first card (the List's first header): ${await title()}`);
    await f.keyboard.press("End"); const last = await title(); assert(last !== first, `${layout}: End should go to the last card`);
    await f.keyboard.press("ArrowUp"); assert(await title() !== last, `${layout}: Up should move`);
    await f.keyboard.press("ArrowDown"); assert(await title() === last, `${layout}: Down should move`);
    if (layout === "Kanban") {
      const from = await lane();
      await f.keyboard.press("ArrowRight"); assert(await lane() !== from, "Right should move to the next lane");
      await f.keyboard.press("ArrowLeft"); assert(await lane() === from, "Left should move back");
    }
    // The stop survives a re-render (switching away and back) and, after Delete, is the focused card.
    await cardOf(last).focus();
    await f.getByRole("button", { name: layout === "Kanban" ? "List" : "Kanban", exact: true }).click();
    await f.getByRole("button", { name: layout, exact: true }).click();
    await stops().first().waitFor({ timeout: 5000 });
    assert(await stops().count() === 1 && (await stops().first().textContent()).includes(last), `${layout}: the stop should survive a re-render: ${await stops().count()} ${await stops().allTextContents()} want ${last}`);
    await cardOf(last).focus(); await f.keyboard.press("Delete");
    await f.waitForFunction((h) => document.activeElement?.matches(`${h} button[data-task-id][tabindex="0"]`), host, { timeout: 5000 }).catch(() => { throw new Error(`${layout}: after Delete the focused card should be the Tab stop`); });
    assert(await stops().count() === 1, `${layout}: exactly one stop after Delete`);
    await f.keyboard.press("Tab"); await f.keyboard.press("Escape");
    assert(await f.evaluate(() => document.activeElement.matches("button[data-task-id]")), `${layout}: Esc on the actions button should return to the card`);
  }

  // Done lane shows: the page's clock runs ahead of the (worker-side) completion time.
  const dw = await (await browser.newContext()).newPage();
  dw.on("pageerror", (e) => { throw e; });
  await dw.goto(origin); await dw.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await dw.getByRole("button", { name: "New project…" }).click();
  await dw.getByLabel("Project name").fill("Window");
  await dw.getByRole("button", { name: "Create project" }).click();
  await dw.getByRole("heading", { name: "Window", level: 1 }).waitFor();
  await dw.getByRole("button", { name: /^New task/ }).click();
  const dwDialog = dw.getByRole("dialog", { name: /New task in/ });
  await dwDialog.getByLabel("Title", { exact: true }).fill("Old news");
  await dwDialog.getByLabel("Lane").selectOption({ label: "Done" });
  await dwDialog.getByRole("button", { name: "Create task" }).click();
  const oldNews = dw.locator("#tasks").getByRole("button", { name: /Old news/ });
  await oldNews.waitFor();
  const chooseWindow = async (name) => { await dw.getByRole("button", { name: /^Display/ }).click(); await dw.getByRole("menuitemradio", { name }).click(); await dw.keyboard.press("Escape"); };
  await dw.clock.setFixedTime(Date.now() + 8 * 864e5);
  await chooseWindow("Last 30 days");
  assert(await oldNews.count() === 1, "A task done 8 days ago should show under Last 30 days");
  await chooseWindow("Last 7 days");
  await oldNews.waitFor({ state: "detached", timeout: 5000 }).catch(() => { throw new Error("A task done 8 days ago should hide under Last 7 days"); });
  await dw.reload();
  await dw.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
  assert(await dw.locator("#tasks").getByRole("button", { name: /Old news/ }).count() === 0, "Reload should keep Last 7 days");
  await chooseWindow("All completed");
  await dw.clock.setFixedTime(Date.now() + 400 * 864e5);
  await chooseWindow("Last 30 days");
  await chooseWindow("All completed");
  await oldNews.waitFor({ timeout: 5000 }).catch(() => { throw new Error("All completed should show a task done long ago"); });

  // Grouped List: a focusable header per lane (empty lanes hidden), roving keys across headers and rows.
  const gl = await (await browser.newContext()).newPage();
  gl.on("pageerror", (e) => { throw e; });
  await gl.goto(origin); await gl.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await gl.getByRole("button", { name: "New project…" }).click();
  await gl.getByLabel("Project name").fill("Grouped");
  await gl.getByRole("button", { name: "Create project" }).click();
  await gl.getByRole("heading", { name: "Grouped", level: 1 }).waitFor();
  for (const [title, lane] of [["G1", "To Do"], ["G2", "To Do"], ["G3", "In Progress"], ["G4", "In Progress"], ["G5", "Backlog"]]) {
    await gl.getByRole("button", { name: /^New task/ }).click();
    const gd = gl.getByRole("dialog", { name: /New task in/ });
    await gd.getByLabel("Title", { exact: true }).fill(title);
    await gd.getByLabel("Lane").selectOption({ label: lane });
    await gd.getByRole("button", { name: "Create task" }).click();
    await gl.locator("#tasks").getByRole("button", { name: title }).waitFor();
  }
  const headers = () => gl.locator("#tasks h2").evaluateAll((hs) => hs.map((h) => h.getAttribute("aria-label")));
  assert(JSON.stringify(await headers()) === JSON.stringify(["Backlog, 1 task", "To Do, 2 tasks", "In Progress, 2 tasks"]), `List headers: ${await headers()}`);
  assert(await gl.getByRole("heading", { name: "To Do, 2 tasks" }).count() === 1 && await gl.getByRole("heading", { name: "Backlog, 1 task" }).count() === 1, "A header's name should be the lane and its task count");
  assert(await gl.evaluate(() => [...document.querySelectorAll("#tasks > li")].every((li, i, all) => li.firstElementChild.matches("h2") && li.dataset.laneId && all.length === 3)) && await gl.locator("#tasks .lane-name").count() === 0, "Groups should be list items (position in set) holding a header and rows, with no lane column");
  assert(await gl.locator("#tasks h2[tabindex='0'], #tasks button[data-task-id][tabindex='0']").count() === 1, "The List should be one Tab stop");
  const at = () => gl.evaluate(() => { const a = document.activeElement; return a?.matches("h2") ? `H:${a.getAttribute("aria-label")}` : a?.matches("button[data-task-id]") ? a.querySelector(".card-title").textContent : `?${a?.tagName}`; });
  await gl.locator("#tasks").getByRole("button", { name: "G1" }).focus();
  await gl.keyboard.press("ArrowUp"); assert(await at() === "H:To Do, 2 tasks", `Up from a first row should reach its header: ${await at()}`);
  await gl.keyboard.press("ArrowUp"); assert(await at() === "G5", `Up from a header should reach the previous lane's last row: ${await at()}`);
  await gl.keyboard.press("ArrowDown"); await gl.keyboard.press("ArrowDown"); assert(await at() === "G1", `Down from a header should reach its first row: ${await at()}`);
  await gl.keyboard.press("ArrowDown"); await gl.keyboard.press("ArrowDown"); assert(await at() === "H:In Progress, 2 tasks", `Down from a last row should reach the next header: ${await at()}`);
  await gl.keyboard.press("PageUp"); assert(await at() === "H:To Do, 2 tasks", `PageUp on a header should reach the previous header: ${await at()}`);
  await gl.keyboard.press("PageDown"); await gl.keyboard.press("PageDown"); assert(await at() === "H:In Progress, 2 tasks", `PageDown on the last header should stay: ${await at()}`);
  await gl.keyboard.press("Enter"); assert(await at() === "G3", `Enter on a header should go to its first row: ${await at()}`);
  await gl.keyboard.press("ArrowDown"); await gl.keyboard.press("PageUp"); assert(await at() === "H:In Progress, 2 tasks", `PageUp on a row should reach its header: ${await at()}`);
  await gl.keyboard.press("Home"); assert(await at() === "H:Backlog, 1 task", `Home should reach the first header: ${await at()}`);
  await gl.keyboard.press("End"); assert(await at() === "G4", `End should reach the last row: ${await at()}`);
  await gl.keyboard.press("Escape"); assert(await at() === "H:In Progress, 2 tasks", `Esc on a row should reach its header: ${await at()}`);
  await gl.keyboard.press("Space"); assert(await at() === "G3", `Space on a header should go to its first row: ${await at()}`);
  await gl.keyboard.press("Enter");
  await gl.waitForFunction(() => document.activeElement?.id === "task-heading", null, { timeout: 5000 }).catch(() => { throw new Error("Enter on a row should open the task and focus the panel heading"); });
  assert(await gl.locator("#task-detail h2").textContent() === "G3", "Enter on a row opened the wrong task");
  await gl.getByRole("button", { name: "Close", exact: true }).click();
  await gl.waitForFunction(() => document.activeElement?.matches("#tasks button[data-task-id]"), null, { timeout: 5000 }); // closing hands focus back to the row
  // Deleting the only row of a lane drops the group: focus lands on the next group's header.
  gl.on("dialog", (d) => d.accept());
  await gl.locator("#tasks").getByRole("button", { name: "G5" }).focus(); await gl.keyboard.press("Delete");
  await gl.waitForFunction(() => document.activeElement?.matches("#tasks h2") && document.activeElement.textContent.startsWith("To Do"), null, { timeout: 5000 }).catch(async () => { throw new Error(`Deleting the last row of a lane should focus the next header: ${await at()}`); });
  // Filters hide emptied lanes.
  await gl.getByRole("group", { name: "Filter and view tasks" }).getByRole("button", { name: /^Priority/ }).click();
  await gl.getByRole("menu").getByRole("menuitemcheckbox", { name: "High" }).click();
  await gl.keyboard.press("Escape");
  await gl.locator("#tasks h2").first().waitFor({ state: "detached", timeout: 5000 }).catch(() => { throw new Error("A filter matching nothing should draw no lane headers"); });
  await gl.close();

  // Rename dialog (lane, module, label) instead of window.prompt: field focused and selected, Enter saves, Escape cancels, focus returns to the opener.
  const rn = await (await browser.newContext()).newPage();
  rn.on("pageerror", (e) => { throw e; });
  rn.on("dialog", (d) => { throw new Error(`A native ${d.type()} dialog opened: ${d.message()}`); });
  await rn.goto(origin); await rn.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await rn.getByRole("button", { name: "New project…" }).click();
  await rn.getByLabel("Project name").fill("Renames");
  await rn.getByRole("button", { name: "Create project" }).click();
  await rn.getByRole("heading", { name: "Renames", level: 1 }).waitFor();
  await addTask(rn, "Rename me");
  const rnTabs = rn.getByRole("navigation", { name: "Project sections" });
  const askBox = rn.locator("#ask-dialog");
  const inField = () => rn.evaluate(() => document.activeElement?.id === "ask-field" && document.activeElement.closest("dialog")?.id === "ask-dialog" && document.activeElement.selectionStart === 0 && document.activeElement.selectionEnd === document.activeElement.value.length);
  const dialogGone = (why) => askBox.waitFor({ state: "hidden", timeout: 5000 }).catch(() => { throw new Error(why); });
  const focusedLabel = (label) => rn.waitForFunction((l) => document.activeElement?.getAttribute("aria-label") === l, label, { timeout: 5000 }).catch(async () => { throw new Error(`Focus should return to ${label}: ${await rn.evaluate(() => document.activeElement?.outerHTML.slice(0, 100))}`); });
  const renameVia = async (heading, opener, value, fieldValue) => {
    await opener();
    await rn.getByRole("dialog", { name: heading }).waitFor();
    assert(await inField() && await rn.locator("#ask-field").inputValue() === fieldValue, `${heading}: the name field should be focused, selected and prefilled: ${await rn.evaluate(() => document.activeElement?.outerHTML.slice(0, 100))}`);
    await rn.keyboard.press("Escape");
    await dialogGone(`${heading}: Escape should close the dialog`);
    await opener();
    await rn.getByRole("dialog", { name: heading }).getByRole("button", { name: "Close", exact: true }).click(); // the top-right Close, like Escape
    await dialogGone(`${heading}: Close should close the dialog`);
    await opener();
    await rn.locator("#ask-field").fill(value);
    await rn.keyboard.press("Enter");
    await dialogGone(`${heading}: Enter should save and close`);
  };
  await rn.locator("#project-menu").click();
  await rn.getByRole("menuitem", { name: "Lanes…" }).click();
  const laneRename = async () => { await rn.getByRole("button", { name: "Lane actions for To Do" }).click(); await rn.getByRole("menuitem", { name: "Rename…", exact: true }).click(); };
  await renameVia("Rename lane", laneRename, "Doing soon", "To Do");
  await rn.locator("#lane-list").getByText("Doing soon", { exact: true }).waitFor();
  await focusedLabel("Lane actions for Doing soon");
  // The Escape pass above must have left the lane alone, and an empty name is refused inside the dialog.
  await rn.getByRole("button", { name: "Lane actions for Doing soon" }).click(); await rn.getByRole("menuitem", { name: "Rename…", exact: true }).click();
  await rn.locator("#ask-field").fill(""); await rn.keyboard.press("Enter");
  assert(await askBox.isVisible() && (await askBox.getByRole("alert").textContent()).includes("Enter a lane name") && await rn.locator("#ask-field").getAttribute("aria-invalid") === "true" && await rn.evaluate(() => document.activeElement?.id === "ask-field"), "An empty name should show an error in the dialog and keep focus on the field");
  await askBox.getByRole("button", { name: "Cancel" }).click();
  await dialogGone("Cancel should close the dialog");
  await focusedLabel("Lane actions for Doing soon");
  // Deleting a lane asks where its tasks go in the same kind of dialog.
  await rn.getByRole("button", { name: "Lane actions for Doing soon" }).click(); await rn.getByRole("menuitem", { name: "Delete lane…", exact: true }).click();
  await rn.getByRole("dialog", { name: /^Delete lane/ }).waitFor();
  assert(await rn.evaluate(() => document.activeElement?.matches("select#ask-field")), "Delete lane should focus the lane choice");
  await rn.locator("#ask-field").selectOption({ label: "In Progress" });
  await rn.getByRole("button", { name: "Delete lane", exact: true }).click();
  await dialogGone("Delete lane should close the dialog");
  await rn.locator("#lane-list").getByText("Doing soon", { exact: true }).waitFor({ state: "detached" });
  await rn.keyboard.press("Escape");
  await rnTabs.getByRole("button", { name: "Modules" }).click();
  await rn.getByLabel("Module name").fill("Mod one");
  await rn.getByRole("button", { name: "Add module" }).click();
  await rn.getByRole("button", { name: "Rename Mod one" }).waitFor();
  await renameVia("Rename module", () => rn.getByRole("button", { name: "Rename Mod one" }).click(), "Mod two", "Mod one");
  await focusedLabel("Rename Mod two");
  // Archive and restore a module: it moves into the Archived group, and focus follows.
  await rn.getByRole("button", { name: "Archive Mod two" }).click();
  await rn.locator("#project-setup-status").getByText("Archived Mod two.").waitFor();
  const archivedSummary = rn.locator("#archived-modules summary");
  await rn.waitForFunction(() => document.activeElement?.matches("#archived-modules summary"), null, { timeout: 5000 });
  assert(await archivedSummary.textContent() === "Archived (1)" && await rn.locator("#module-list li").count() === 0, "An archived module should leave the list");
  await archivedSummary.click();
  assert(await rn.getByRole("button", { name: "Pin Mod two" }).count() === 0, "An archived module cannot be pinned");
  await rn.getByRole("button", { name: "Restore Mod two" }).click();
  await rn.locator("#project-setup-status").getByText("Restored Mod two.").waitFor();
  await focusedLabel("Rename Mod two");
  assert(await rn.locator("#archived-modules").isHidden(), "The Archived group should hide when empty");
  await rnTabs.getByRole("button", { name: "Labels" }).click();
  await rn.getByLabel("Label name").fill("Lab one");
  await rn.getByRole("button", { name: "Add label" }).click();
  await rn.getByRole("button", { name: "Rename Lab one" }).waitFor();
  await renameVia("Rename label", () => rn.getByRole("button", { name: "Rename Lab one" }).click(), "Lab two", "Lab one");
  await focusedLabel("Rename Lab two");
  // The card menu's Rename… does what F2 does: the edit form with the title field focused.
  await rnTabs.getByRole("button", { name: "Board", exact: true }).click();
  const renameCard = rn.locator("#tasks .task-row", { hasText: "Rename me" });
  await renameCard.getByRole("button", { name: /^Task actions for/ }).click();
  await rn.getByRole("menuitem", { name: "Rename…", exact: true }).click();
  await rn.waitForFunction(() => document.activeElement?.matches('#task-detail input[name="title"]'), null, { timeout: 5000 }).catch(() => { throw new Error("Rename… on a card should focus the title field of the edit form"); });
  await rn.getByRole("button", { name: "Cancel edit" }).click();
  await rn.close();

  // Task panel pickers: Lane, Priority, Type, Due (field and presets), Labels (menu button) and Module save on change and keep focus.
  const pk = await (await browser.newContext()).newPage();
  pk.on("pageerror", (e) => { throw e; });
  await pk.goto(origin); await pk.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await pk.getByRole("button", { name: "New project…" }).click();
  await pk.getByLabel("Project name").fill("Pickers");
  await pk.getByRole("button", { name: "Create project" }).click();
  await pk.getByRole("heading", { name: "Pickers", level: 1 }).waitFor();
  const pkTabs = pk.getByRole("navigation", { name: "Project sections" });
  await pkTabs.getByRole("button", { name: "Labels" }).click();
  for (const name of ["Bug", "Polish"]) { await pk.getByLabel("Label name").fill(name); await pk.getByRole("button", { name: "Add label" }).click(); await pk.getByRole("button", { name: `Rename ${name}` }).waitFor(); }
  await pkTabs.getByRole("button", { name: "Modules" }).click();
  await pk.getByLabel("Module name").fill("Core");
  await pk.getByRole("button", { name: "Add module" }).click();
  await pk.getByRole("button", { name: "Rename Core" }).waitFor();
  await pkTabs.getByRole("button", { name: "Board", exact: true }).click();
  await addTask(pk, "Pick me");
  await pk.locator("#tasks").getByRole("button", { name: /Pick me/ }).click();
  await pk.waitForFunction(() => document.activeElement?.id === "task-heading", null, { timeout: 5000 });
  const pickPanel = pk.locator("#task-detail");
  const panelStatus = pickPanel.locator("p[role=status]"), panelAlert = pickPanel.locator("p[role=alert]");
  const pickStays = (id, why) => pk.waitForFunction((i) => document.activeElement?.id === i, id, { timeout: 5000 }).catch(async () => { throw new Error(`${why}: focus is on ${await pk.evaluate(() => document.activeElement?.outerHTML.slice(0, 80))}`); });
  const pickChoose = async (label, option) => { const select = pickPanel.getByLabel(label, { exact: true }); await select.focus(); await select.selectOption(option); }; // selectOption alone does not focus
  const pickSaved = (text) => panelStatus.getByText(text, { exact: false }).waitFor({ timeout: 5000 }).catch(async () => { throw new Error(`Expected "${text}" in the pickPanel status, got "${await panelStatus.textContent()}" / "${await panelAlert.textContent()}"`); });
  for (const label of ["Lane", "Priority", "Type", "Due", "Module"]) await pickPanel.getByLabel(label, { exact: true }).waitFor();
  assert(await pickPanel.getByRole("button", { name: /^Labels/ }).getAttribute("aria-haspopup") === "menu" && await pickPanel.getByRole("combobox").count() === 4, "The pickPanel should have four selects and a Labels menu button");
  await pickChoose("Priority", "high");
  await pickSaved("Priority set to High"); await pickStays("pick-priority", "Priority");
  assert(await pk.locator("#tasks .task-row", { hasText: "Pick me" }).getByText("High", { exact: true }).count() === 1, "The row should show the pickSaved priority");
  await pickChoose("Type", "bug");
  await pickSaved("Type set to Bug"); await pickStays("pick-type", "Type");
  await pickChoose("Module", { label: "Core" });
  await pickSaved("Module set to Core"); await pickStays("pick-module", "Module");
  await pickChoose("Lane", { label: "In Progress" });
  await pickSaved("Lane set to In Progress"); await pickStays("pick-lane", "Lane");
  await pk.locator('#tasks h2[aria-label="In Progress, 1 task"]').waitFor({ timeout: 5000 });
  // Arrow keys on a closed select change it at once; two quick presses must both save without a conflict.
  await pickPanel.getByLabel("Priority", { exact: true }).focus();
  await pk.keyboard.press("ArrowDown"); await pk.keyboard.press("ArrowDown");
  await pk.waitForFunction(() => document.getElementById("pick-priority").value === "urgent" || document.getElementById("pick-priority").value === "medium", null, { timeout: 5000 });
  await pk.waitForTimeout(500);
  assert(await panelAlert.textContent() === "" && await pk.evaluate(() => document.activeElement?.id) === "pick-priority", `Quick arrow presses should save without an error: ${await panelAlert.textContent()}`);
  // Due: presets save at once, a typed date saves when focus leaves the field, "No due date" clears.
  await pickPanel.getByRole("group", { name: "Due date presets" }).getByRole("button", { name: "Tomorrow" }).click();
  await pickSaved("Due date set to");
  const pickDue = pickPanel.getByLabel("Due", { exact: true });
  assert(/^\d{4}-\d{2}-\d{2}$/.test(await pickDue.inputValue()), "The Tomorrow preset should fill the date");
  await pickDue.fill("2031-05-06"); await pickDue.press("Tab");
  await pickSaved("6 May 2031");
  await pickPanel.getByRole("button", { name: "No due date" }).click();
  await pickSaved("Due date cleared");
  assert(await pickDue.inputValue() === "", "No due date should clear the field");
  // Labels: a menu button with checkbox items; the menu pickStays open between toggles and Escape returns to the button.
  const labelsButton = pickPanel.getByRole("button", { name: /^Labels/ });
  await labelsButton.focus(); await pk.keyboard.press("Enter");
  const labelsMenu = pk.getByRole("menu", { name: /^Labels for/ });
  await labelsMenu.waitFor();
  assert(await labelsButton.getAttribute("aria-expanded") === "true" && await pk.evaluate(() => document.activeElement?.getAttribute("role") === "menuitemcheckbox" && document.activeElement.textContent === "Bug"), "Enter on Labels should open the menu with focus on the first item");
  await pk.keyboard.press("Space");
  await pickSaved("Added label Bug");
  assert(await labelsMenu.isVisible() && await labelsMenu.getByRole("menuitemcheckbox", { name: "Bug" }).getAttribute("aria-checked") === "true", "The menu should stay open with Bug checked");
  await pk.keyboard.press("ArrowDown"); await pk.keyboard.press("Space");
  await pickSaved("Added label Polish");
  assert(await panelAlert.textContent() === "", `Two label toggles in a row should not conflict: ${await panelAlert.textContent()}`);
  await pk.keyboard.press("Escape");
  await labelsMenu.waitFor({ state: "hidden" });
  await pickStays("pick-labels", "Escape in the labels menu");
  assert((await labelsButton.textContent()).includes("Bug") && (await labelsButton.textContent()).includes("Polish"), "The Labels button should list the chosen labels");
  await pk.reload();
  await pk.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
  await pickPanel.getByLabel("Priority", { exact: true }).waitFor({ timeout: 5000 }).catch(() => pk.locator("#tasks").getByRole("button", { name: /Pick me/ }).click()); // the address reopens the modal panel, and the board behind it is inert
  assert(await pickPanel.getByLabel("Priority", { exact: true }).inputValue() !== "none" && await pickPanel.getByLabel("Type", { exact: true }).inputValue() === "bug" && await pickPanel.getByLabel("Lane", { exact: true }).locator("option:checked").textContent() === "In Progress"
    && await pickPanel.getByLabel("Module", { exact: true }).locator("option:checked").textContent() === "Core" && (await pickPanel.getByRole("button", { name: /^Labels/ }).textContent()).includes("Polish"), "Picker values should survive a reload");
  // The panel is a modal at every width, including 800 px: the same pickers work inside it.
  await pk.setViewportSize({ width: 800, height: 600 });
  await pk.waitForFunction(() => document.getElementById("task-detail").getAttribute("aria-modal") === "true", null, { timeout: 5000 });
  await pickChoose("Type", "feature");
  await pickSaved("Type set to Feature"); await pickStays("pick-type", "Type in the drawer");
  await labelsButton.click();
  await labelsMenu.waitFor();
  assert(await labelsMenu.evaluate((m) => document.getElementById("task-detail").contains(m)), "The labels menu should sit inside the modal drawer");
  await pk.keyboard.press("Escape");
  await pickStays("pick-labels", "Escape in the drawer's labels menu");
  await pk.close();

  // Sidebar: a "..." menu per project row, empty groups hidden, a sync status line, Settings with General, Sync and Data; details drawer at 800 px.
  const sb = await (await browser.newContext({ viewport: { width: 800, height: 600 }, acceptDownloads: true })).newPage();
  sb.on("pageerror", (e) => { throw e; });
  await sb.goto(origin); await sb.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  for (const name of ["Side one", "Side two"]) {
    await sb.getByRole("button", { name: "New project…" }).click();
    await sb.getByLabel("Project name").fill(name);
    await sb.getByRole("button", { name: "Create project" }).click();
    await sb.getByRole("button", { name, exact: true }).waitFor();
  }
  assert(await sb.locator("#pins-section").isHidden() && await sb.locator("#archived-wrap").isHidden(), "Empty Pinned and Archived groups should be hidden");
  assert(await sb.locator("#sync-line").textContent().then((t) => t.trim() === "Not signed in"), "The sidebar should end with the sync status line");
  assert((await sb.locator("#sync-detail").textContent()) === "", "Signed out, there is no sync detail");
  const rowMenu = (name) => sb.getByRole("button", { name: `Project actions for ${name}` });
  const popup = sb.getByRole("menu");
  assert(await rowMenu("Side two").getAttribute("aria-haspopup") === "menu", "The row menu button should say it opens a menu");
  await rowMenu("Side two").focus();
  await sb.keyboard.press("Enter");
  await popup.waitFor();
  assert(await popup.getByRole("menuitem").allTextContents().then((t) => t.join("|") === "Move up|Edit project…|Edit theme…|Export project|Archive project|Delete project…"), "The last project's menu has no Move down");
  await popup.getByRole("menuitem", { name: "Move up" }).click();
  await sb.waitForFunction(() => document.querySelector("#projects li:first-child button")?.textContent.trim() === "Side two");
  assert(await rowMenu("Side two").evaluate((b) => document.activeElement === b), "Focus should stay on the moved row's menu button");
  await rowMenu("Side one").click();
  const [download] = await Promise.all([sb.waitForEvent("download"), popup.getByRole("menuitem", { name: "Export project" }).click()]);
  assert(/^openboard-.*\.json$/.test(download.suggestedFilename()), "Export project from the row menu should download a file");
  await rowMenu("Side one").click();
  await popup.getByRole("menuitem", { name: "Delete project…" }).click();
  const deleting = sb.getByRole("dialog", { name: /Delete Side one/ });
  await deleting.getByRole("button", { name: "Cancel" }).click();
  assert(await rowMenu("Side one").evaluate((b) => document.activeElement === b), "Cancel in Delete project should return focus to the row's menu button");
  await rowMenu("Side one").click();
  await popup.getByRole("menuitem", { name: "Edit project…" }).click();
  await sb.getByRole("heading", { name: "Side one", level: 1 }).waitFor();
  await sb.locator("#project-editor input").first().waitFor();
  await sb.waitForFunction(() => document.activeElement?.matches("#project-edit-dialog #project-editor input"), null, { timeout: 5000 }).catch(() => { throw new Error("Edit project… should open the project's edit dialog with the name focused"); });
  await sb.getByRole("button", { name: "Cancel", exact: true }).click();
  await sb.locator("#project-edit-dialog").waitFor({ state: "hidden" });
  assert(await rowMenu("Side one").evaluate((b) => document.activeElement === b), "Cancel in the edit dialog should return focus to the row's menu button");
  await rowMenu("Side two").click();
  await popup.getByRole("menuitem", { name: "Archive project" }).click();
  await sb.locator("#archived-wrap").waitFor();
  assert(await sb.locator('#projects button[aria-current="true"]').evaluate((b) => document.activeElement === b), "After Archive project focus should land on the current project");
  await sb.locator("#archived-wrap summary").click();
  await sb.getByRole("button", { name: "Restore project Side two" }).click();
  await sb.locator("#archived-wrap").waitFor({ state: "hidden" });
  assert(await sb.getByRole("button", { name: "Side two", exact: true }).evaluate((b) => document.activeElement === b), "After Restore focus should land on the restored project");
  // Settings: the status line opens it at Sync; Sync and Data hold what the sidebar used to.
  const syncDialog = sb.getByRole("dialog", { name: "Settings" });
  await sb.locator("#sync-line").click();
  await syncDialog.waitFor();
  assert(await syncDialog.getByRole("tab", { name: "Sync" }).getAttribute("aria-selected") === "true", "The status line should open Settings at Sync");
  await syncDialog.getByLabel(/setup secret/i).waitFor();
  assert(await sb.evaluate(() => document.activeElement?.id === "settings-heading"), "Settings should open with focus on its heading");
  await syncDialog.getByRole("tab", { name: "Sync" }).focus();
  await sb.keyboard.press("ArrowRight");
  await syncDialog.getByRole("button", { name: "Export JSON" }).waitFor();
  await syncDialog.getByRole("button", { name: "Import JSON…" }).waitFor();
  await sb.keyboard.press("Home");
  await syncDialog.getByLabel("Confirm before deleting a task").waitFor();
  await sb.keyboard.press("Escape");
  assert(await sb.locator("#sync-line").evaluate((b) => document.activeElement === b), "Focus should return to the status line");
  await sb.waitForFunction(() => document.querySelector("#sync-section")?.closest("#settings-parts"), null, { timeout: 5000 }).catch(() => { throw new Error("Closing Settings should put Sync back"); });
  // The details panel is a drawer below 1100 px: over the right edge, 360 px at most, and the board keeps its width.
  await sb.getByRole("button", { name: "Side one", exact: true }).click();
  await addTask(sb, "Drawer task");
  const widthBefore = await sb.locator(".content").evaluate((e) => e.getBoundingClientRect().width);
  await sb.locator("#tasks").getByRole("button", { name: /Drawer task/ }).click();
  const drawer = sb.locator("#task-detail");
  await drawer.waitFor();
  const box = await drawer.evaluate((e) => ({ position: getComputedStyle(e).position, width: e.getBoundingClientRect().width, right: e.getBoundingClientRect().right, height: e.getBoundingClientRect().height }));
  assert(box.position === "fixed" && box.width <= 360 && box.right === 800 && box.height === 600, `The details panel should be a right drawer: ${JSON.stringify(box)}`);
  assert(await sb.locator(".content").evaluate((e) => e.getBoundingClientRect().width) === widthBefore, "The drawer should not take a column");
  await drawer.getByRole("button", { name: "Close", exact: true }).click();
  await drawer.waitFor({ state: "hidden" });
  assert(await sb.getByRole("button", { name: /Drawer task/ }).evaluate((b) => document.activeElement === b), "Close details should return focus to the card");

  // Accessibility: skip link, landmarks, page titles, and where focus lands when something opens or closes.
  const x = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
  x.on("pageerror", (e) => { throw e; });
  await x.goto(origin); await x.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await x.getByRole("button", { name: "New project…" }).click();
  assert(await x.evaluate(() => document.activeElement?.getAttribute("name") === "name"), "New project should focus Project name");
  await x.keyboard.press("Escape");
  assert(await x.evaluate(() => document.activeElement?.id === "new-project"), "Escape in New project should return focus to its button");
  await x.getByRole("button", { name: "New project…" }).click();
  await x.getByLabel("Project name").fill("Access");
  await x.getByRole("button", { name: "Create project" }).click();
  await x.getByRole("heading", { name: "Access", level: 1 }).waitFor();
  for (const name of ["Alpha", "Beta", "Gamma"]) { await addTask(x, name); await x.locator("#tasks").getByRole("button", { name: new RegExp(name) }).waitFor(); }
  const focusId = async () => { await x.waitForTimeout(150); return x.evaluate(() => document.activeElement?.id ?? ""); }; // the settled focus
  const onCard = (name) => x.waitForFunction((n) => document.activeElement?.matches("button[data-task-id]") && document.activeElement.textContent.includes(n), name, { timeout: 3000 }).then(() => true, () => false);
  const focusIn = (selector) => x.evaluate((sel) => !!document.activeElement?.closest(sel), selector);
  // The open task panel is a modal dialog at every width: named by the task, the rest of the page inert, Tab and Shift+Tab wrap inside it.
  const assertModalPanel = async (width) => {
    assert(await x.evaluate(() => { const d = document.getElementById("task-detail"); return d.getAttribute("role") === "dialog" && d.getAttribute("aria-modal") === "true" && !!document.getElementById(d.getAttribute("aria-labelledby")) && document.getElementById("sidebar").inert && document.querySelector("main").inert && document.getElementById("skip-link").inert; }), `At ${width}px the open task panel should be a modal dialog with the rest of the page inert`);
    for (const shift of [false, true]) for (let i = 0; i < 40; i++) {
      await x.keyboard.press(shift ? "Shift+Tab" : "Tab");
      assert(await focusIn("#task-detail"), `At ${width}px focus left the task panel (${shift ? "Shift+" : ""}Tab press ${i + 1})`);
    }
  };
  // Skip link, titles, landmarks, headings.
  await x.reload(); await x.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
  await x.keyboard.press("Tab");
  assert(await focusId() === "skip-link" && await x.locator("#skip-link").isVisible(), "The skip link should be the first Tab stop, and visible when focused");
  const hashBefore = await x.evaluate(() => location.hash);
  await x.keyboard.press("Enter");
  assert(await focusId() === "project-title" && await x.evaluate(() => location.hash) === hashBefore, "The skip link should focus the h1 and leave the address alone");
  assert(await x.evaluate(() => document.querySelectorAll("main").length === 1 && !document.querySelector("main").querySelector("#sidebar, #task-detail, nav#sidebar") && document.querySelector("main").contains(document.getElementById("project-title"))), "There should be one main that holds the h1 but neither the sidebar nor the details aside");
  assert(await x.locator("#board, #tasks").getByRole("region").count() === 0, "Lanes and rows should not be landmarks");
  await x.getByRole("button", { name: "Kanban", exact: true }).click();
  await x.locator("#board section h2").first().waitFor();
  assert(await x.evaluate(() => { const levels = [...document.querySelectorAll("main h1, main h2, main h3")].filter((h) => h.checkVisibility()).map((h) => +h.tagName[1]); return levels[0] === 1 && levels.slice(1).every((l, i) => l <= levels[i] + 1); }), "Headings in main should start at h1 and not skip a level");
  assert(await x.title() === "Board · Access · OpenBoard", `Board title: ${await x.title()}`);
  await x.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name: "Overview" }).click();
  assert(await x.title() === "Overview · Access · OpenBoard" && await x.evaluate(() => document.activeElement?.textContent.trim() === "Overview"), `Overview title and focus: ${await x.title()}`);
  await x.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name: "Board", exact: true }).click();
  await x.getByRole("button", { name: "Home", exact: true }).click();
  await x.waitForFunction(() => document.title === "Home · OpenBoard", null, { timeout: 5000 }).catch(() => {});
  assert(await x.title() === "Home · OpenBoard" && await focusId() === "home-button", `Home title and focus: ${await x.title()} ${await focusId()}`);
  const empties = (await x.locator("#home-body section > p").allTextContents()).join("|");
  assert(empties === "Nothing overdue — you're all caught up.|Nothing due this week.|Nothing in progress right now.", `Home empty texts: ${empties}`);
  await x.getByRole("button", { name: "Access", exact: true }).click();
  assert(await x.evaluate(() => document.activeElement?.textContent.trim() === "Access"), "A project row should keep focus when activated");
  // Every menu button names its popup.
  assert(await x.evaluate(() => [...document.querySelectorAll('[aria-haspopup="menu"]')].every((b) => b.getAttribute("aria-controls") === "task-menu") && document.querySelectorAll('[aria-haspopup="menu"]').length > 8), "Menu buttons should have aria-controls=task-menu");
  // Task panel at 1440: focus goes to its heading on an explicit open, stays on the board for arrow keys, and returns on close.
  const xcard = (name) => x.locator("#board").getByRole("button", { name: new RegExp(name) });
  await xcard("Alpha").click();
  const taskId = (await x.locator("#task-detail .detail-head p").textContent()).split(" · ")[0]; // KEY-1
  assert(await focusId() === "task-heading" && await x.title() === `${taskId} Alpha · OpenBoard`, `Click should focus the panel heading (${await focusId()}) and title the page: ${await x.title()}`);
  await assertModalPanel(1440);
  await x.keyboard.press("Escape");
  assert(await onCard("Alpha") && await x.locator("#task-detail").isHidden(), "Escape should close the panel and return focus to the card");
  await x.keyboard.press("Enter");
  assert(await focusId() === "task-heading", "Enter on a card should focus the panel heading");
  await x.getByRole("button", { name: "Close", exact: true }).click();
  assert(await onCard("Alpha"), "Close should return focus to the card");
  await xcard("Alpha").click(); await x.locator("#task-detail").waitFor(); await focusId(); await xcard("Beta").focus(); // the board is inert behind the modal panel, so focus() does nothing
  assert(await focusIn("#task-detail") && await x.locator("#task-detail h2").textContent() === "Alpha", "The board behind the open panel should not take focus");
  await x.getByRole("button", { name: "Close", exact: true }).click();
  await x.getByLabel("Search projects and tasks").fill("Gamma");
  await x.locator("#search-results").getByRole("button", { name: /Gamma/ }).click();
  assert(await focusId() === "task-heading" && await x.locator("#task-detail h2").textContent() === "Gamma", "Opening a task from search should focus the panel heading");
  await x.evaluate((id) => { location.hash = `#/t/${id}`; }, taskId);
  await x.waitForFunction(() => document.querySelector("#task-detail h2")?.textContent === "Alpha" && document.activeElement?.id === "task-heading", null, { timeout: 5000 }).catch(() => { throw new Error("An address #/t/KEY-1 should open the task and focus its heading"); });
  await x.locator("#task-detail").getByRole("button", { name: /^More/ }).click();
  await x.getByRole("menuitem", { name: "Pin task" }).click();
  await x.locator("#pins").getByRole("button", { name: "Alpha", exact: true }).waitFor();
  await x.getByRole("button", { name: "Close", exact: true }).click();
  await x.locator("#pins").getByRole("button", { name: "Alpha", exact: true }).click();
  assert(await focusId() === "task-heading", "A pin should open the task with focus on its heading");
  await x.getByRole("button", { name: "Close", exact: true }).click();
  assert(await onCard("Alpha"), "Close should return focus to the pinned task's card");
  // Menus: Enter opens with focus on the first item, Escape returns to the button, an item that opens a dialog hands focus to it.
  const menuButton = x.locator("#project-menu");
  await menuButton.focus(); await x.keyboard.press("Enter");
  assert(await x.evaluate(() => document.activeElement?.getAttribute("role") === "menuitem" && document.activeElement.previousElementSibling === null && document.getElementById("project-menu").nextElementSibling === document.getElementById("task-menu")), "The menu should open on its first item, right after its button");
  await x.keyboard.press("Escape");
  assert(await focusId() === "project-menu", `Escape should return focus to the menu button, not #${await focusId()}`);
  // Dialogs: where focus starts, and where it returns.
  const dialogs = [
    ["New task", () => x.locator("#new-task").click(), (a) => a.name === "title" && a.tag === "INPUT", "new-task"],
    ["Keyboard shortcuts", () => x.locator("#shortcuts-button").click(), (a) => a.id === "shortcuts-heading", "shortcuts-button"],
    ["Settings", () => x.locator("#settings").click(), (a) => a.id === "settings-heading", "settings"],
    ["Lanes", async () => { await menuButton.click(); await x.getByRole("menuitem", { name: /Lanes/ }).click(); }, (a) => a.id === "lanes-heading", "project-menu"],
    ["Archived tasks", async () => { await menuButton.click(); await x.getByRole("menuitem", { name: /Archived tasks/ }).click(); }, (a) => a.id === "archived-heading", "project-menu"],
    ["Edit project", async () => { await menuButton.click(); await x.getByRole("menuitem", { name: /Edit project/ }).click(); }, (a) => a.tag === "INPUT" && !!a.insideEditor, "project-menu"],
    ["Delete project", async () => { await menuButton.click(); await x.getByRole("menuitem", { name: /Delete project/ }).click(); }, (a) => a.name === "key", "project-menu"],
    ["New project", () => x.locator("#new-project").click(), (a) => a.name === "name", "new-project"],
  ];
  for (const [name, open, initial, back] of dialogs) {
    await open();
    await x.locator("dialog[open]").waitFor();
    await x.waitForTimeout(100);
    const at = await x.evaluate(() => ({ id: document.activeElement?.id, name: document.activeElement?.getAttribute("name"), tag: document.activeElement?.tagName, insideEditor: !!document.activeElement?.closest("#project-editor"), inDialog: !!document.activeElement?.closest("dialog[open]") }));
    assert(at.inDialog && initial(at), `${name}: wrong initial focus ${JSON.stringify(at)}`);
    // APG: labelled by its heading, an icon-only Close top right (the only Close: no bottom one), 24 px or more.
    const dlg = x.locator("dialog[open]"), closeBtn = dlg.getByRole("button", { name: "Close", exact: true });
    assert(await dlg.getAttribute("aria-labelledby") && await closeBtn.count() === 1, `${name}: needs aria-labelledby and exactly one Close button`);
    const [cb, db] = [await closeBtn.boundingBox(), await dlg.boundingBox()];
    assert(cb.width >= 24 && cb.height >= 24 && cb.x + cb.width >= db.x + db.width - 24 && cb.y <= db.y + 24, `${name}: Close should be top right, at least 24 px ${JSON.stringify([cb, db])}`);
    assert(await closeBtn.evaluate((b) => !b.textContent.trim() && b.querySelector("svg[aria-hidden=true]") !== null), `${name}: Close should be an icon with a hidden glyph`);
    await x.keyboard.press("Escape");
    await x.locator("dialog[open]").waitFor({ state: "detached" }).catch(() => {});
    assert(await focusId() === back, `${name}: focus should return to #${back}, not #${await focusId()}`);
    await open();
    await x.locator("dialog[open]").waitFor();
    await x.locator("dialog[open]").getByRole("button", { name: "Close", exact: true }).click();
    await x.locator("dialog[open]").waitFor({ state: "detached" }).catch(() => {});
    assert(await focusId() === back, `${name}: Close should return focus to #${back}, not #${await focusId()}`);
  }
  // Below 1100 px the details panel is a modal drawer: background inert, focus held, Escape returns to the card.
  await x.setViewportSize({ width: 800, height: 600 });
  await xcard("Beta").click();
  await x.waitForFunction(() => document.activeElement?.id === "task-heading").catch(() => { throw new Error("The drawer should take focus to its heading"); });
  assert(await x.evaluate(() => { const d = document.getElementById("task-detail"); return d.getAttribute("role") === "dialog" && d.getAttribute("aria-modal") === "true" && document.getElementById("sidebar").inert && document.querySelector("main").inert && document.getElementById("skip-link").inert; }), "The drawer should be a modal dialog with the rest of the page inert");
  await x.getByRole("dialog", { name: "Beta" }).waitFor({ timeout: 3000 }).catch(() => { throw new Error("The modal drawer should be a dialog named by the task title"); });
  for (const shift of [false, true]) for (let i = 0; i < 40; i++) {
    await x.keyboard.press(shift ? "Shift+Tab" : "Tab");
    assert(await focusIn("#task-detail"), `Focus left the modal drawer (${shift ? "Shift+" : ""}Tab press ${i + 1})`);
  }
  await x.keyboard.press("Escape");
  assert(await onCard("Beta") && await x.evaluate(() => !document.getElementById("sidebar").inert && !document.querySelector("main").inert && document.getElementById("task-detail").hidden), "Escape should close the drawer, lift the inert state and return focus to the card");
  await xcard("Beta").click();
  await x.getByRole("button", { name: "Close", exact: true }).click();
  assert(await onCard("Beta"), "Close details in the drawer should return focus to the card");
  // Clicking the dimmed page beside the modal drawer closes it, like Close; a click inside it does not.
  await xcard("Beta").click();
  await x.locator("#task-detail").waitFor();
  await x.locator("#task-detail h2").click();
  assert(await x.locator("#task-detail").isVisible(), "A click inside the drawer should keep it open");
  await x.mouse.click(40, 300);
  await x.locator("#task-detail").waitFor({ state: "hidden", timeout: 3000 }).catch(() => { throw new Error("A click on the dimmed page should close the drawer"); });
  assert(await onCard("Beta"), "Closing the drawer by its backdrop should return focus to the card");
  // Phone width: the panel is stacked in the page, and still a modal dialog; the board's lanes stack and never scroll sideways, even at 320 px.
  await x.setViewportSize({ width: 320, height: 568 });
  await x.getByRole("button", { name: "Kanban", exact: true }).click().catch(() => {});
  assert(await x.evaluate(() => { const b = document.getElementById("board"); return !b || b.scrollWidth <= b.clientWidth; }), "The board scrolls sideways at 320px");
  await x.setViewportSize({ width: 390, height: 844 });
  await xcard("Beta").click();
  await x.waitForFunction(() => document.activeElement?.id === "task-heading").catch(() => { throw new Error("The panel should take focus to its heading at 390px"); });
  await assertModalPanel(390);
  await x.keyboard.press("Escape");
  assert(await onCard("Beta") && await x.evaluate(() => !document.getElementById("sidebar").inert && !document.querySelector("main").inert), "At 390px Escape should close the panel, lift the inert state and return focus to the card");
  // Widening with the panel open keeps it a modal.
  await xcard("Beta").click(); await x.locator("#task-detail").waitFor();
  await x.setViewportSize({ width: 1440, height: 900 });
  assert(await x.evaluate(() => document.getElementById("sidebar").inert && document.getElementById("task-detail").getAttribute("role") === "dialog"), "Widening the window should leave the open panel modal");
  await x.close();

  // Windows High Contrast (Chromium only): focus, the current card and label dots stay visible in the system palette.
  if (target !== "firefox") {
    const shots = process.env.OPENBOARD_HC_SHOTS;
    const hc = await (await browser.newContext({ viewport: { width: 1280, height: 800 }, forcedColors: "active" })).newPage();
    hc.on("pageerror", (e) => { throw e; });
    await hc.goto(origin); await hc.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
    await hc.getByRole("button", { name: "New project…" }).click();
    await hc.getByLabel("Project name").fill("Contrast");
    await hc.getByRole("button", { name: "Create project" }).click();
    await hc.getByRole("heading", { name: "Contrast", level: 1 }).waitFor();
    await hc.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name: "Labels", exact: true }).click();
    await hc.getByLabel("Label name").fill("Urgent fix");
    await hc.getByRole("button", { name: "Add label" }).click();
    await hc.locator("#label-list").getByText("Urgent fix", { exact: true }).waitFor();
    await hc.getByRole("navigation", { name: "Project sections" }).getByRole("button", { name: "Board", exact: true }).click();
    for (const [title, label] of [["Painted", true], ["Plain", false]]) {
      await hc.getByRole("button", { name: /^New task/ }).click();
      const dialog = hc.getByRole("dialog", { name: /New task in/ });
      await dialog.getByLabel("Title", { exact: true }).fill(title);
      if (label) await dialog.getByRole("checkbox", { name: "Urgent fix" }).check();
      await dialog.getByRole("button", { name: "Create task" }).click();
      await hc.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor();
    }
    await hc.getByRole("button", { name: "Kanban", exact: true }).click();
    await hc.locator("#board").getByRole("button", { name: /Painted/ }).click(); // selected
    // The panel opens after a redraw: wait for it, or it takes focus away partway through the checks below.
    await hc.locator("#task-detail").waitFor();
    const style = (selector, prop) => hc.locator(selector).first().evaluate((element, p) => getComputedStyle(element)[p], prop);
    assert(parseFloat(await style('#board button[aria-current="true"]', "borderTopWidth")) >= 1, "Forced colours: the current card has no border");
    await closePanel(hc);
    await hc.locator("#board").getByRole("button", { name: /Plain/ }).focus(); // focused
    await hc.keyboard.press("Shift+Tab"); await hc.keyboard.press("Tab"); // keyboard focus, so :focus-visible applies
    assert(await style('#board button[data-task-id]:focus', "outlineStyle") !== "none", "Forced colours: the focused card has no outline");
    assert(await style("#board .chip-dot", "backgroundColor") !== await style("#board", "backgroundColor") && await style("#board .chip-dot", "backgroundColor") !== "rgba(0, 0, 0, 0)", "Forced colours: the label dot lost its colour");
    assert(await hc.evaluate(() => getComputedStyle(document.getElementById("sidebar")).getPropertyValue("--tint").trim()) === "Canvas", "Forced colours should turn the sidebar tint off");
    for (const scheme of ["light", "dark"]) {
      await hc.emulateMedia({ colorScheme: scheme, forcedColors: "active" });
      if (shots) await hc.screenshot({ path: join(shots, `forced-colors-${scheme}.png`) });
    }
  }

  // Web parity A: the backup reminder, Restore this value, Outside links and the command palette.
  const w = await (await browser.newContext({ viewport: { width: 1280, height: 800 }, acceptDownloads: true, permissions: target === "firefox" ? [] : ["clipboard-read", "clipboard-write"] })).newPage();
  w.on("pageerror", (e) => console.error("pageerror on the palette page:", e));
  await w.goto(origin); await w.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 }); // the buttons work once the wasm core is up
  await w.getByRole("button", { name: "New project…" }).click();
  await w.getByLabel("Project name").fill("Parity");
  await w.getByRole("button", { name: "Create project" }).click();
  await w.getByRole("button", { name: "Parity", exact: true }).waitFor();
  await addTask(w, "Restore me");
  const wreload = async () => { await w.reload(); await w.locator("#status").getByText(/projects?, \d+ tasks?|^Back up your data/).waitFor({ timeout: 20000 }); };
  // Backup reminder: a week after the first visit with tasks, or after the last download or snooze; never when signed in to sync.
  const old = String(Date.now() - 8 * 24 * 3600 * 1000);
  await w.evaluate(() => localStorage.removeItem("openboard.ui.backupSnooze")); await wreload();
  assert(await w.locator("#backup-notice").isHidden(), "The reminder should wait a week from the first visit with tasks");
  await w.evaluate((at) => localStorage.setItem("openboard.ui.backupSnooze", at), old); await wreload();
  await w.getByRole("region", { name: "Back up your data" }).waitFor();
  assert((await w.locator("#status").textContent()).startsWith("Back up your data"), "The reminder should be announced through the status line");
  await w.getByRole("button", { name: "Not now" }).click();
  assert(await w.locator("#backup-notice").isHidden(), "Not now should hide the reminder"); await wreload();
  assert(await w.locator("#backup-notice").isHidden(), "Not now should snooze the reminder across a reload");
  await w.evaluate((at) => localStorage.setItem("openboard.ui.backupSnooze", at), old); await wreload();
  const [backup] = await Promise.all([w.waitForEvent("download"), w.getByRole("button", { name: "Download JSON export" }).click()]);
  assert(/^openboard-.*\.json$/.test(backup.suggestedFilename()), "Download JSON export should save a file");
  assert(await w.locator("#backup-notice").isHidden(), "Downloading should hide the reminder");
  await w.getByRole("button", { name: "Settings" }).click();
  await w.getByRole("tab", { name: "Data" }).click();
  assert(/Last JSON export downloaded/.test(await w.locator("#last-backup").textContent()), "Settings > Data should show the last backup");
  await w.keyboard.press("Escape");
  // Restore this value: change the priority, then put it back from History.
  await w.getByRole("button", { name: /Restore me/ }).click();
  const panel = w.locator("#task-detail");
  await panel.locator("#pick-priority").selectOption("high");
  await panel.locator("#task-history summary").waitFor();
  await panel.getByText("Priority set to High.").waitFor();
  await panel.locator("#pick-priority").selectOption("low");
  await panel.getByText("Priority set to Low.").waitFor();
  assert(await panel.getByRole("button", { name: /^Restore this value: created/ }).count() === 0, "The created entry has nothing to restore");
  await panel.getByRole("button", { name: /^Restore this value: priority/i }).last().click(); // the oldest entry set High
  await panel.getByText("Restored priority.").waitFor();
  assert(await panel.locator("#pick-priority").inputValue() === "high", "Restore this value should put that entry's value back");
  // Outside links: add two through an import (the file shape a synced or exported store has); only the https one is a link.
  await closePanel(w);
  const outsideTask = await w.locator("button[data-task-id]").first().getAttribute("data-task-id");
  await w.getByRole("button", { name: "Settings" }).click(); await w.getByRole("tab", { name: "Data" }).click();
  await Promise.all([w.waitForEvent("download"), w.getByRole("button", { name: "Export JSON" }).click()]);
  const file = JSON.parse(await w.locator("#export-out").inputValue());
  file.outside_links = [{ id: "ol-1", task_id: outsideTask, connector: "github", outside_id: "owner/repo#24", url: "https://example.com/pull/24", agreed: "{}", created_at: 1 },
    { id: "ol-2", task_id: outsideTask, connector: "jira", outside_id: "owner/repo#25", url: "javascript:alert(1)", agreed: "{}", created_at: 1 }];
  // A finished task with a commit and a refused history entry, as a synced or exported store has them.
  const doneLane = file.lanes.find((lane) => lane.status === "done" && lane.project_id === file.tasks.find((task) => task.id === outsideTask).project_id);
  file.tasks.push({ ...file.tasks.find((task) => task.id === outsideTask), id: "committed-1", number: 900, title: "Committed one", lane_id: doneLane.id,
    completed_at: Date.now(), commit_id: "0123456789abcdef0123456789abcdef01234567", commit_date: "2026-12-05T10:00:00+11:00" });
  (file.history ??= []).push({ task_id: "committed-1", at: Date.now(), field: "priority", old_value: "low", new_value: "urgent", actor: "cli", outcome: "older" });
  await w.locator("#import-file").setInputFiles({ name: "outside.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(file)) });
  await w.locator("#transfer-status, #transfer-error").getByText(/./).first().waitFor();
  assert(/Imported/.test(await w.locator("#transfer-status").textContent()), `Import failed: ${await w.locator("#transfer-error").textContent()}`);
  await w.keyboard.press("Escape");
  await w.getByRole("button", { name: /Restore me/ }).click();
  const links = w.locator("#task-detail").getByRole("list", { name: "Outside links" });
  await links.waitFor();
  assert(await links.getByRole("link").count() === 1 && await links.getByRole("link").getAttribute("href") === "https://example.com/pull/24", "Only the https outside link should be a link");
  assert(await links.getByRole("link").getAttribute("rel") === "noopener noreferrer", "An outside link should not leak the opener");
  assert((await links.textContent()).includes("owner/repo#25") && await links.locator("a", { hasText: "#25" }).count() === 0, "A javascript: address should stay plain text");
  if (target !== "firefox") {
    await links.getByRole("button", { name: "Copy ID owner/repo#24" }).click();
    assert(await w.evaluate(() => navigator.clipboard.readText()) === "owner/repo#24", "Copy ID should copy the outside id");
  }
  await closePanel(w);
  await w.getByRole("button", { name: /Restore me/ }).click();
  const facts = w.locator("#task-detail dl").first();
  await facts.getByText("Created", { exact: true }).waitFor();
  assert(await facts.getByText("Completed", { exact: true }).count() === 0, "An open task has no Completed time");
  await closePanel(w);
  await w.getByRole("button", { name: /Committed one/ }).click();
  await w.locator("#task-detail").getByText("cli · not applied: a newer edit won").waitFor();
  assert(await facts.getByText("Completed", { exact: true }).count() === 1 && await facts.locator("code").textContent() === "0123456", "Completed time and short commit hash should show");
  if (target !== "firefox") {
    await facts.getByRole("button", { name: "Copy full commit ID" }).click();
    assert(await w.evaluate(() => navigator.clipboard.readText()) === "0123456789abcdef0123456789abcdef01234567", "Copy should copy the full commit ID");
  }
  await closePanel(w);
  w.once("dialog", (d) => void d.accept()); // later steps count one done task
  await w.getByRole("button", { name: /Committed one/ }).press("Delete");
  await w.getByRole("button", { name: /Committed one/ }).waitFor({ state: "detached" });
  // Command palette: Ctrl+K opens it with focus in the box; a command runs on Enter; search results are listed; Esc puts focus back.
  await w.getByRole("button", { name: "Kanban", exact: true }).click();
  await w.locator("#board button[data-task-id]").first().focus(); // the board's card: the List's rows are still there until the switch has redrawn
  const cardBefore = await w.locator("#board button[data-task-id]").first().elementHandle();
  await w.keyboard.press("Control+k");
  const palette = w.getByRole("dialog", { name: "Command palette" });
  const openPalette = async () => { await w.keyboard.press("Control+k"); await palette.waitFor({ timeout: 8000 }).catch(async () => { throw new Error(`Ctrl+K did not open the palette; open dialogs: ${await w.evaluate(() => [...document.querySelectorAll("dialog[open]")].map((d) => d.id).join(",") || "none")}; focus: ${await w.evaluate(() => document.activeElement?.outerHTML.slice(0, 100))}`); }); };
  await palette.waitFor();
  assert(await w.evaluate(() => document.activeElement?.id) === "palette-input", "Ctrl+K should focus the palette's box");
  assert(await palette.getByRole("option", { name: /^Mark done/ }).count() === 1, "Commands for the focused task should be listed");
  await w.keyboard.press("Escape"); await palette.waitFor({ state: "hidden" });
  assert(await w.evaluate(() => document.activeElement?.hasAttribute("data-task-id")), `Esc should return focus to the card; focus is on ${await w.evaluate(() => document.activeElement?.outerHTML.slice(0, 120))}; the card is ${await cardBefore.evaluate((e) => e.isConnected) ? "still in the page" : "gone"}`);
  await openPalette();
  await palette.getByRole("combobox").fill("show as list");
  await palette.getByRole("option", { name: /Show as List/ }).waitFor();
  await w.keyboard.press("Enter"); await palette.waitFor({ state: "hidden" });
  await w.locator("#tasks:not([hidden])").waitFor({ state: "attached" });
  await openPalette();
  await palette.getByRole("combobox").fill("restore me");
  await palette.getByRole("option", { name: /Restore me/ }).waitFor();
  assert(await palette.getByRole("group", { name: "Tasks" }).count() === 1, "Search results should be grouped as Tasks");
  await w.keyboard.press("ArrowDown"); await w.keyboard.press("ArrowUp");
  await w.keyboard.press("Enter");
  await w.locator("#task-detail").getByRole("heading", { name: "Restore me" }).waitFor();
  await closePanel(w);
  for (const size of [{ width: 800, height: 600 }, { width: 390, height: 800 }]) {
    await w.setViewportSize(size); await w.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done)))); await openPalette();
    assert(await w.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), `The palette should not scroll sideways at ${size.width} wide`);
    const box = await palette.boundingBox(); assert(box.x >= 0 && box.x + box.width <= size.width, `The palette should fit ${size.width} wide`);
    await w.keyboard.press("Escape"); await palette.waitFor({ state: "hidden" });
  }

  // Done lane states and the board's lane menu.
  await w.setViewportSize({ width: 1280, height: 800 });
  await w.getByRole("button", { name: "Kanban", exact: true }).click();
  const heads = () => w.locator("#board section h2").allTextContents().then((all) => all.map((text) => text.trim()));
  await w.getByRole("button", { name: "Lane actions for To Do" }).click();
  assert(await w.getByRole("menuitem", { name: "Add lane…" }).count() === 1, "The board's lane menu should offer Add lane…");
  await w.getByRole("menuitem", { name: "Move right" }).click();
  await w.waitForFunction(() => { const names = [...document.querySelectorAll("#board section h2")].map((h) => h.textContent.trim()); return names.findIndex((n) => n.startsWith("In Progress")) < names.findIndex((n) => n.startsWith("To Do")); });
  await w.getByRole("button", { name: "Lane actions for To Do" }).click();
  await w.getByRole("menuitem", { name: "Move left" }).click();
  await w.waitForFunction(() => { const names = [...document.querySelectorAll("#board section h2")].map((h) => h.textContent.trim()); return names.findIndex((n) => n.startsWith("To Do")) < names.findIndex((n) => n.startsWith("In Progress")); });
  await w.locator("#board button[data-task-id]").first().focus();
  await w.keyboard.press("Control+Enter"); // one done task, so the rail has a count
  await w.locator('#board section[data-lane-id] h2', { hasText: /^Done\s*1/ }).waitFor();
  const doneMenu = async (name) => { await w.getByRole("button", { name: /^Display/ }).click(); await w.getByRole("menuitemradio", { name, exact: true }).click(); await w.keyboard.press("Escape"); };
  await doneMenu("Collapsed");
  const rail = w.getByRole("button", { name: "Done, 1 task" });
  await rail.waitFor();
  assert(await rail.getAttribute("aria-expanded") === "false", "The collapsed Done rail should report that it is collapsed");
  await wreload();
  await w.getByRole("button", { name: "Done, 1 task" }).waitFor(); // kept per project across a reload
  await w.getByRole("button", { name: "Done, 1 task" }).click();
  await w.locator('#board section[data-lane-id] h2', { hasText: /^Done\s*1/ }).waitFor();
  assert(await w.evaluate(() => document.activeElement?.tagName === "H2"), "Opening the rail should leave focus on the lane's heading");
  await doneMenu("Hidden");
  await w.locator("#board section h2", { hasText: /^Done/ }).waitFor({ state: "detached" });
  await openPalette(); await w.getByRole("combobox").fill("done lane");
  assert(await w.getByRole("option", { name: /Collapse done lane/ }).count() === 1, "The palette should offer the Done lane command");
  await w.keyboard.press("Escape");
  await doneMenu("Expanded");

  // Web parity B: the project theme (editor, gradient, grain) and swimlanes (rows, keyboard, drop).
  const sw = await (await browser.newContext({ viewport: { width: 1280, height: 800 } })).newPage();
  sw.on("pageerror", (e) => console.error("pageerror on the swimlane page:", e));
  await sw.goto(origin); await sw.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 });
  await sw.getByRole("button", { name: "New project…" }).click();
  await sw.getByLabel("Project name").fill("Rows");
  await sw.getByRole("button", { name: "Create project" }).click();
  await sw.getByRole("button", { name: "Rows", exact: true }).waitFor();
  await addTask(sw, "Alpha"); await addTask(sw, "Beta");
  const swReload = async () => { await sw.reload(); await sw.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 }); };
  const appStyle = (name) => sw.evaluate((n) => document.getElementById(n === "--project" ? "app" : "sidebar").style.getPropertyValue(n), name);
  // Theme: two colours, full intensity and some grain tint the sidebar; Reset puts the project colour back.
  await sw.locator("#project-menu").click();
  await sw.getByRole("menuitem", { name: "Edit theme…" }).click();
  const themeDialog = sw.getByRole("dialog", { name: "Theme for Rows" });
  await themeDialog.getByRole("button", { name: "Add colour" }).click();
  await themeDialog.getByRole("button", { name: "Add colour" }).click();
  await themeDialog.locator('input[type="color"]').nth(0).fill("#ff0000");
  await themeDialog.locator('input[type="color"]').nth(1).fill("#0000ff");
  await themeDialog.getByLabel("Intensity").fill("100"); await themeDialog.getByLabel("Grain").fill("40");
  await themeDialog.getByRole("button", { name: "Save" }).click(); await themeDialog.waitFor({ state: "hidden" });
  await sw.waitForFunction(() => document.getElementById("sidebar").style.getPropertyValue("--tint").includes("linear-gradient"), null, { timeout: 5000 }).catch(() => {}); // drawn by the refresh after the dialog closes
  assert((await appStyle("--tint")).includes("linear-gradient") && (await appStyle("--grain")).includes("data:image/svg+xml") && (await appStyle("--project")).toLowerCase() === "#ff0000", "A saved theme should tint the sidebar with a gradient and grain");
  await swReload();
  assert((await appStyle("--tint")).includes("linear-gradient"), "The theme should survive a reload");
  const lum = (css) => sw.evaluate((c) => { const probe = document.createElement("i"); probe.style.color = c; document.body.append(probe); const shown = getComputedStyle(probe).color, scale = shown.startsWith("color(") ? 1 : 255; const [r, g, b] = shown.match(/[\d.]+/g).slice(0, 3).map(Number).map((v) => { v /= scale; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }); probe.remove(); return 0.2126 * r + 0.7152 * g + 0.0722 * b; }, css);
  const backs = await sw.evaluate(() => ["#ff0000", "#0000ff"].map((c) => { const probe = document.createElement("i"); probe.style.color = `color-mix(in srgb, ${c} 30%, var(--shell))`; document.body.append(probe); const v = getComputedStyle(probe).color; probe.remove(); return v; }));
  for (const back of backs) { const text = await lum(await sw.evaluate(() => getComputedStyle(document.getElementById("sidebar")).color)), bg = await lum(back); assert((Math.max(text, bg) + 0.05) / (Math.min(text, bg) + 0.05) >= 4.5, `The sidebar text should keep 4.5:1 on ${back} at full intensity`); }
  await sw.locator("#project-menu").click(); await sw.getByRole("menuitem", { name: "Edit theme…" }).click();
  await themeDialog.getByRole("button", { name: "Reset" }).click(); await themeDialog.getByRole("button", { name: "Save" }).click(); await themeDialog.waitFor({ state: "hidden" });
  await sw.waitForFunction(() => !document.getElementById("sidebar").style.getPropertyValue("--tint"), null, { timeout: 5000 }).catch(() => {}); // drawn by the refresh after the dialog closes
  assert(await appStyle("--tint") === "" && await appStyle("--grain") === "", "Reset should put the project colour back");
  // Swimlanes by priority: rows for every priority, arrow keys between rows, and a drop that reassigns the priority.
  await sw.getByRole("button", { name: /Beta/ }).click();
  await sw.locator("#task-detail #pick-priority").selectOption("high");
  await sw.getByText("Priority set to High.").waitFor(); await closePanel(sw);
  await sw.getByRole("button", { name: "Kanban", exact: true }).click();
  await sw.getByRole("button", { name: /^Display/ }).click();
  await sw.getByRole("menuitemradio", { name: "Priority", exact: true }).click(); await sw.keyboard.press("Escape");
  for (const name of ["Urgent, 0 tasks", "High, 1 task", "Medium, 0 tasks", "Low, 0 tasks", "No priority, 1 task"]) await sw.getByRole("group", { name }).waitFor();
  assert(await sw.getByRole("group", { name: "High, 1 task" }).getByRole("button", { name: /Beta/ }).count() === 1, "Beta should be in the High row");
  await sw.getByRole("button", { name: /Beta/ }).focus();
  await sw.keyboard.press("ArrowDown");
  assert(await sw.evaluate(() => document.activeElement?.textContent.includes("Alpha")), "ArrowDown at the end of a cell should go to the same lane in the next row with cards");
  await sw.keyboard.press("ArrowUp");
  assert(await sw.evaluate(() => document.activeElement?.textContent.includes("Beta")), "ArrowUp should come back");
  await swReload();
  assert(await sw.getByRole("group", { name: "High, 1 task" }).count() === 1, "The swimlane choice should survive a reload, per project");
  const laneId = await sw.getByRole("button", { name: /Beta/ }).evaluate((el) => el.closest("section").dataset.laneId);
  await sw.evaluate((lane) => { const dt = new DataTransfer(); const card = [...document.querySelectorAll("#board button[data-task-id]")].find((b) => b.textContent.includes("Beta")); const cell = document.querySelector(`#board section[data-row="priority:low"][data-lane-id="${lane}"]`);
    card.dispatchEvent(new DragEvent("dragstart", { bubbles: true, dataTransfer: dt })); cell.dispatchEvent(new DragEvent("dragover", { bubbles: true, cancelable: true, dataTransfer: dt })); cell.dispatchEvent(new DragEvent("drop", { bubbles: true, cancelable: true, dataTransfer: dt })); card.dispatchEvent(new DragEvent("dragend", { bubbles: true })); }, laneId);
  await sw.getByRole("group", { name: "Low, 1 task" }).getByRole("button", { name: /Beta/ }).waitFor();
  await sw.getByRole("button", { name: /^Display/ }).click(); await sw.getByRole("menuitemradio", { name: "None", exact: true }).click(); await sw.keyboard.press("Escape");
  await sw.locator(".swim-row").first().waitFor({ state: "detached", timeout: 10000 }).catch(() => { throw new Error("None should draw the plain board again"); });

  // Lane menu by keyboard, palette commands, and filters and card display kept per project.
  const boardCard = (name) => sw.locator("#board").getByRole("button", { name }).first();
  const focused = () => sw.evaluate(() => document.activeElement?.getAttribute("aria-label") ?? document.activeElement?.textContent ?? "");
  const press = async (key, want) => { await sw.keyboard.press(key); await sw.waitForFunction((w) => (document.activeElement?.getAttribute("aria-label") ?? document.activeElement?.textContent ?? "").includes(w), want, { timeout: 5000 }).catch(async () => { throw new Error(`${key} should focus ${want}; focus is on ${await focused()}`); }); };
  const display = async (name) => { await sw.getByRole("button", { name: /^Display/ }).click(); await sw.getByRole("menuitemradio", { name, exact: true }).click(); await sw.keyboard.press("Escape"); };
  // Alpha and Beta are in the Backlog lane, the board's first.
  await boardCard(/Alpha/).focus();
  await press("ArrowUp", "Lane actions for Backlog");
  await press("ArrowRight", "Lane actions for To Do");
  await press("ArrowLeft", "Lane actions for Backlog");
  await sw.keyboard.press("ArrowDown");
  assert(await sw.evaluate(() => document.activeElement?.hasAttribute("data-task-id")), "Down from the lane menu should return to the tasks");
  await press("ArrowUp", "Lane actions for Backlog");
  await press("ArrowRight", "Lane actions for To Do");
  await sw.keyboard.press("Enter"); await sw.getByRole("menuitem", { name: "Rename…" }).waitFor();
  await press("Escape", "Lane actions for To Do");
  await sw.keyboard.press("Enter"); await sw.getByRole("menuitem", { name: "Move right" }).click();
  await sw.locator("#board-status").filter({ hasText: "To Do moved." }).waitFor();
  await sw.waitForFunction(() => document.activeElement?.getAttribute("aria-label") === "Lane actions for To Do");
  await sw.keyboard.press("Enter"); await sw.getByRole("menuitem", { name: "Move left" }).click();
  await sw.waitForFunction(() => { const names = [...document.querySelectorAll("#board section h2")].map((h) => h.textContent.trim()); return names.findIndex((n) => n.startsWith("To Do")) < names.findIndex((n) => n.startsWith("In Progress")); });
  await display("Priority"); await sw.locator(".swim-row").first().waitFor();
  await boardCard(/Beta/).focus();
  await press("ArrowUp", "Lane actions for Backlog, Low");
  await display("None"); await sw.locator(".swim-row").first().waitFor({ state: "detached" });

  const palettePick = async (query) => { await sw.keyboard.press("Control+k"); const box = sw.getByRole("dialog").getByRole("combobox"); await box.fill(query); await box.press("Enter"); };
  await boardCard(/Beta/).focus();
  await sw.keyboard.press("Control+k");
  await sw.getByRole("dialog").getByRole("combobox").fill("release task");
  assert(await sw.getByRole("option", { name: /Release task from agent/ }).count() === 0, "The palette should not offer Release for a task nobody holds");
  await sw.keyboard.press("Escape");
  await boardCard(/Beta/).focus(); await palettePick("set task priority to urgent");
  await boardCard(/Beta.*Urgent|Urgent.*Beta/).waitFor();
  await boardCard(/Beta/).focus(); await palettePick("move task to in progress");
  await sw.locator("#board section", { hasText: "In Progress" }).getByRole("button", { name: /Beta/ }).first().waitFor();
  await palettePick("new module");
  await sw.waitForFunction(() => !!document.activeElement?.closest("#module-form"));
  await sw.locator('#project-tabs [data-tab="tasks"]').click();

  await sw.evaluate(() => localStorage.setItem("openboard.ui.display", JSON.stringify({ compact: true }))); // the old browser-wide value
  await sw.getByRole("button", { name: "New project…" }).click();
  await sw.getByLabel("Project name").fill("Other");
  await sw.getByRole("button", { name: "Create project" }).click();
  const open = async (name) => { await sw.getByRole("button", { name, exact: true }).click(); await sw.locator(`#projects button[aria-current="true"]`, { hasText: name }).waitFor(); };
  await swReload();
  await open("Other");
  await sw.getByRole("button", { name: "Kanban", exact: true }).click();
  await sw.locator("#board.compact").waitFor();
  assert(await sw.locator('#board .board-lane-menu[tabindex="0"]').count() === 1 && await sw.locator('#board h2[tabindex="0"]').count() === 0, "An empty board's Tab stop should be a lane menu");
  await open("Rows");
  await sw.locator("#board.compact").waitFor();
  await sw.getByRole("button", { name: /^Display/ }).click(); await sw.getByRole("menuitemcheckbox", { name: "Compact cards" }).click(); await sw.keyboard.press("Escape");
  await sw.getByRole("button", { name: /^Priority/ }).click(); await sw.getByRole("menuitemcheckbox", { name: "Low", exact: true }).click(); await sw.keyboard.press("Escape");
  const filterLine = (text) => sw.waitForFunction((t) => document.getElementById("filter-status").textContent.includes(t) && (t !== "" || !document.getElementById("filter-status").textContent), text);
  await filterLine("Priority: Low");
  await open("Other");
  await filterLine("");
  assert(await sw.locator("#board.compact").count() === 1, "Another project should keep its own card display");
  await swReload();
  await open("Rows");
  await filterLine("Priority: Low");
  assert(await sw.locator("#board.compact").count() === 0, "A project's card display should survive a reload");
  await sw.locator("#filter-clear").click(); await filterLine("");
  await swReload(); await filterLine("");

  // Sample data, settings search, theme presets and the desktop's forced sidebar mode, in a fresh store.
  const v = await (await browser.newContext({ viewport: { width: 1280, height: 800 }, colorScheme: "light" })).newPage();
  v.on("pageerror", (e) => { throw e; });
  await v.goto(origin); await v.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 });
  const vSettings = v.getByRole("dialog", { name: "Settings" });
  const search = vSettings.getByRole("searchbox", { name: "Search settings" });
  await v.keyboard.press("Control+,");
  await search.fill("dark");
  await vSettings.getByRole("status").filter({ hasText: "1 setting found" }).waitFor();
  assert(await vSettings.getByRole("tab").count() === 0, "Searching should hide the pages");
  await vSettings.getByRole("button", { name: /^Appearance/ }).click();
  await v.waitForFunction(() => !!document.activeElement?.closest('[data-setting="appearance"][data-found]'), null, { timeout: 5000 }).catch(() => { throw new Error("A found setting should take focus and be marked"); });
  await search.fill("zzz");
  await vSettings.getByRole("status").filter({ hasText: "No settings match" }).waitFor();
  await search.press("Escape");
  assert(await vSettings.isVisible() && await search.inputValue() === "", "Escape should clear the search before closing");
  await v.keyboard.press("Escape"); await vSettings.waitFor({ state: "hidden" });
  await v.keyboard.press("Control+k");
  const vBox = v.getByRole("dialog").getByRole("combobox");
  await vBox.fill("sample");
  await v.getByRole("option", { name: "Sample data" }).waitFor();
  await vBox.press("Enter");
  await v.waitForFunction(() => document.activeElement?.id === "sample-data", null, { timeout: 5000 }).catch(() => { throw new Error("A settings result in the palette should focus the setting"); });
  await v.setViewportSize({ width: 320, height: 640 });
  for (const tab of ["General", "Data", "Shortcuts"]) {
    await vSettings.getByRole("tab", { name: tab }).click();
    assert(await v.evaluate(() => { const d = document.getElementById("settings-dialog"); return d.scrollWidth <= d.clientWidth; }), `Settings ${tab} should not scroll sideways at 320 px`);
  }
  await v.setViewportSize({ width: 1280, height: 800 });
  await vSettings.getByRole("tab", { name: "Data" }).click();
  const sampleButton = vSettings.getByRole("button", { name: "Load sample data…" }), transfer = v.locator("#transfer-status");
  v.once("dialog", (d) => { void d.dismiss(); });
  await sampleButton.click(); await v.waitForTimeout(300);
  assert(await v.locator("#projects > li").count() === 0 && await transfer.textContent() === "", "Declining should add nothing");
  v.once("dialog", (d) => { void d.accept(); });
  await sampleButton.click();
  await transfer.getByText("Imported 5 projects and 56 tasks.").waitFor({ timeout: 20000 });
  v.once("dialog", (d) => { void d.accept(); });
  await sampleButton.click();
  await transfer.getByText("Sample data is already here.").waitFor({ timeout: 20000 });
  await v.keyboard.press("Escape"); await vSettings.waitFor({ state: "hidden" });
  assert(await v.locator("#projects > li").count() === 4 && await v.locator("#archived-projects > li").count() === 1, "Sample data should add four active projects and one archived");

  await v.locator("#projects button").first().click();
  await v.locator("#project-menu").click(); await v.getByRole("menuitem", { name: "Edit theme…" }).click();
  const vTheme = v.getByRole("dialog", { name: /^Theme for/ });
  const tint = (id) => v.evaluate((i) => document.getElementById(i).style.getPropertyValue("--tint"), id);
  const before = await tint("sidebar");
  await vTheme.getByRole("button", { name: "Blue, teal and green" }).click();
  assert((await tint("theme-sample")).includes("#0090FF") && await tint("sidebar") === before && await vTheme.getByRole("button", { name: "Blue, teal and green" }).getAttribute("aria-pressed") === "true", "A preset should change the sample, not the sidebar");
  await vTheme.getByRole("button", { name: "Cancel" }).click(); await vTheme.waitFor({ state: "hidden" });
  assert(await tint("sidebar") === before, "Cancel should leave the theme alone");

  // A project with no colours, forced dark on a light page: its own colour tints a dark sidebar, readable on a phone too.
  await v.keyboard.press("Control+,"); await vSettings.getByRole("tab", { name: "Data" }).click();
  const exportData = async () => { await Promise.all([v.waitForEvent("download"), v.getByRole("button", { name: "Export JSON" }).click()]); return JSON.parse(await v.locator("#export-out").inputValue()); };
  const data = await exportData();
  const themed = data.projects.find((project) => !project.archived);
  const currentName = (await v.locator("#project-title").textContent()).trim();
  Object.assign(data.projects.find((project) => project.name === currentName) ?? themed, { theme_mode: "dark", theme_colors: [], color: "green" });
  await v.locator("#import-file").setInputFiles({ name: "dark.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(data)) });
  await transfer.getByText(/^Imported/).waitFor();
  await v.keyboard.press("Escape"); await vSettings.waitFor({ state: "hidden" });
  await v.waitForFunction(() => document.getElementById("sidebar").dataset.theme === "dark" && document.documentElement.dataset.theme === "light", null, { timeout: 5000 }).catch(() => { throw new Error("A forced dark sidebar should be drawn on a light page"); });
  const tinted = await v.evaluate(() => {
    const sidebar = document.getElementById("sidebar");
    const probe = document.createElement("i"); probe.style.color = "color-mix(in srgb, #6366f1 16%, #242329)"; document.body.append(probe);
    const indigo = getComputedStyle(probe).color; probe.remove();
    return { indigo, shown: getComputedStyle(sidebar).backgroundColor };
  });
  assert(tinted.shown !== tinted.indigo, `An unthemed green project should not be tinted indigo: ${tinted.shown}`);
  await v.setViewportSize({ width: 390, height: 844 });
  const ratio = await v.evaluate(() => {
    const lum = (css) => { const scale = css.startsWith("color(") ? 1 : 255; const [r, g, b] = css.match(/[\d.]+/g).slice(0, 3).map(Number).map((n) => { n /= scale; return n <= 0.03928 ? n / 12.92 : ((n + 0.055) / 1.055) ** 2.4; }); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
    const foot = getComputedStyle(document.getElementById("sidebar-foot"));
    const [hi, lo] = [lum(foot.color), lum(foot.backgroundColor)].sort((a, b) => b - a);
    return (hi + 0.05) / (lo + 0.05);
  });
  assert(ratio >= 4.5, `The forced sidebar's foot text should keep 4.5:1 on a phone: ${ratio}`);
  await v.setViewportSize({ width: 1280, height: 800 });
  await v.locator("#project-menu").click(); await v.getByRole("menuitem", { name: "Edit theme…" }).click();
  assert(await v.evaluate(() => document.getElementById("theme-sample").dataset.theme) === "dark", "The sample should follow the sidebar mode");
  await vTheme.getByRole("button", { name: "Mist, lilac and rose" }).click();
  await vTheme.getByRole("button", { name: "Save" }).click(); await vTheme.waitFor({ state: "hidden" });
  await v.keyboard.press("Control+,"); await vSettings.getByRole("tab", { name: "Data" }).click();
  assert((await exportData()).projects.find((project) => project.name === currentName).theme_mode === "dark", "Saving colours should keep the sidebar mode");

  // Touch at phone width: cards and lanes move without dragging, on 44 px targets. Firefox has no mobile emulation.
  if (target !== "firefox") {
    const t = await (await browser.newContext({ viewport: { width: 320, height: 568 }, hasTouch: true, isMobile: true })).newPage();
    t.on("pageerror", (e) => { throw e; });
    await t.goto(origin); await t.locator("#status").getByText(/projects?/).waitFor({ timeout: 60000 });
    assert(await t.evaluate(() => matchMedia("(pointer: coarse)").matches), "The touch checks need a coarse pointer");
    await t.getByRole("button", { name: "New project…" }).tap();
    await t.getByLabel("Project name").fill("Touch");
    await t.getByRole("button", { name: "Create project" }).tap();
    await t.getByRole("heading", { name: "Touch", level: 1 }).waitFor();
    for (const name of ["One", "Two", "Three"]) await addTask(t, name);
    await t.getByRole("button", { name: "Kanban", exact: true }).tap();
    const menu = t.locator("#task-menu");
    const order = () => t.locator("#board section").first().locator("button[data-task-id] .card-title").allTextContents();
    const ordered = (want) => t.waitForFunction((w) => [...document.querySelector("#board section").querySelectorAll("button[data-task-id] .card-title")].map((c) => c.textContent).join() === w, want, { timeout: 10000 }).catch(async () => { throw new Error(`Cards should read ${want}: ${await order()}`); });
    const dots = (name) => t.locator("#board li", { hasText: name }).locator(".task-menu-button");
    const big = async (locator, what) => { const box = await locator.boundingBox(); assert(box.width >= 44 && box.height >= 44, `${what} should be at least 44 px: ${box.width} x ${box.height}`); };
    const choose = async (card, item) => { await dots(card).tap(); await menu.getByRole("menuitem", { name: item, exact: true }).tap(); };
    const said = (text) => t.locator("#board-status").getByText(text).waitFor({ timeout: 10000 });
    assert(await t.evaluate(() => document.documentElement.scrollWidth <= innerWidth), "The page should not scroll sideways at 320px");
    await big(dots("One"), "The card menu button"); await big(t.locator(".board-lane-menu").first(), "The lane menu button");
    await dots("One").tap();
    await big(menu.getByRole("menuitem", { name: "Open details" }), "A menu item");
    assert(await menu.getByRole("menuitem", { name: "Move up" }).count() === 0, "The first card should not offer Move up");
    await t.keyboard.press("Escape");
    await dots("Three").tap();
    assert(await menu.getByRole("menuitem", { name: "Move down" }).count() === 0, "The last card should not offer Move down");
    await menu.getByRole("menuitem", { name: "Move up", exact: true }).tap();
    await said("Three moved to position 2 of 3.");
    await ordered("One,Three,Two");
    await t.waitForFunction(() => document.activeElement?.classList.contains("task-menu-button") && document.activeElement.closest("li").textContent.includes("Three")).catch(() => { throw new Error("Focus should stay on the moved card's menu button"); });
    await t.reload(); await t.locator("#status").getByText(/projects?, \d+ tasks?/).waitFor({ timeout: 20000 });
    await t.locator("#board").waitFor();
    await ordered("One,Three,Two"); // the new order survived the reload
    await choose("One", "Move to bottom"); await said("One moved to position 3 of 3.");
    await ordered("Three,Two,One");
    await dots("One").tap(); await menu.getByRole("menuitemradio", { name: "To Do", exact: true }).tap(); await said("One moved to To Do.");
    await t.getByRole("button", { name: "Lane actions for To Do" }).tap(); await menu.getByRole("menuitem", { name: "Move right" }).tap();
    await t.waitForFunction(() => document.querySelectorAll("#board section h2")[2]?.textContent.includes("To Do")).catch(() => { throw new Error("The lane should move by tap"); });
    // Compact cards: the title stays clear of the menu button.
    await t.getByRole("button", { name: /^Display/ }).tap(); await t.getByRole("menuitemcheckbox", { name: /Compact/ }).tap(); await t.keyboard.press("Escape");
    await t.locator("#board.compact").waitFor();
    assert(await t.locator("#board li", { hasText: "Three" }).evaluate((li) => { const card = li.querySelector("button[data-task-id]"); return card.getBoundingClientRect().right - parseFloat(getComputedStyle(card).paddingRight) <= li.querySelector(".task-menu-button").getBoundingClientRect().left + 0.5; }), "A compact card's title should not run under its menu button");
    // Priority swimlanes: Move up stays in the row and leaves the priority alone.
    await t.getByRole("button", { name: /^Display/ }).tap(); await t.getByRole("menuitemradio", { name: "Priority", exact: true }).tap(); await t.keyboard.press("Escape");
    const none = t.getByRole("group", { name: "No priority, 3 tasks" });
    await none.waitFor();
    await choose("Two", "Move up"); await said("Two moved to position 1 of 2.");
    await none.waitFor();
  }

  console.log(`PASS ${target}: ui preferences`);
} catch (error) {
  console.error(error, errors);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (server && server.exitCode === null) { const stopped = new Promise((r) => server.once("exit", r)); server.kill(); await stopped; }
  await rm(dir, { recursive: true, force: true });
}
