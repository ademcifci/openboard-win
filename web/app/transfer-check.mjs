// Export one project and the whole store as downloads, then import the project back after deleting a task; it must sync.
import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { createHmac } from "node:crypto";
import { chromium, firefox } from "playwright";

const dir = await mkdtemp(join(tmpdir(), "openboard-web-transfer-"));
const secret = "a sufficiently long setup secret";
const port = 18788;
const executable = resolve(process.env.OPENBOARD_TEST_EXECUTABLE || `../../core/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const server = spawn(executable, ["--store", join(dir, "store.sqlite"), "serve", "--bind", `127.0.0.1:${port}`, "--web-root", resolve("dist")], { env: { ...process.env, OPENBOARD_SETUP_SECRET: secret }, stdio: ["ignore", "ignore", "pipe"] });
let errors = "";
server.stderr.on("data", (data) => { errors += data; });
function totp(base32) {
  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const char of base32) bits += alphabet.indexOf(char).toString(2).padStart(5, "0");
  const key = Buffer.from(bits.match(/.{8}/g).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const hash = createHmac("sha1", key).update(counter).digest();
  const offset = hash[hash.length - 1] & 15;
  return String((hash.readUInt32BE(offset) & 0x7fffffff) % 1000000).padStart(6, "0");
}
const addTask = async (p, title) => { // New task dialog; Enter in its title creates the task
  await p.getByRole("button", { name: "New task", exact: true }).click();
  const dialog = p.getByRole("dialog", { name: /New task in/ });
  await dialog.getByLabel("Title", { exact: true }).fill(title);
  await dialog.getByLabel("Title", { exact: true }).press("Enter");
  await dialog.waitFor({ state: "hidden" });
};
let browser;
try {
  const origin = `http://127.0.0.1:${port}`;
  for (let i = 0; i < 100; i++) { try { await fetch(origin); break; } catch { await new Promise((r) => setTimeout(r, 100)); } }
  const target = process.env.OPENBOARD_TEST_BROWSER || "chrome";
  browser = target === "firefox" ? await firefox.launch({ headless: true }) : await chromium.launch({ channel: target, headless: true });
  const a = await (await browser.newContext({ acceptDownloads: true })).newPage();
  const b = await (await browser.newContext()).newPage();
  for (const page of [a, b]) page.on("pageerror", (e) => { throw e; });
  await a.goto(origin);
  await a.getByLabel("Setup secret or sign-in code").fill(secret);
  await a.getByRole("button", { name: "Set up server" }).click();
  await a.getByText("Add this setup key", { exact: false }).waitFor({ timeout: 20000 });
  const setup = (await a.locator("#sync-setup").textContent()).split(": ").at(-1);
  await a.getByRole("button", { name: "New project…" }).click();
  await a.getByLabel("Project name").fill("Transfer project");
  await a.getByRole("button", { name: "Create project" }).click();
  await a.getByRole("button", { name: "Transfer project", exact: true }).waitFor();
  for (const title of ["Keep me", "Delete me"]) {
    await addTask(a, title);
    await a.locator("#tasks").getByRole("button", { name: new RegExp(title) }).waitFor();
  }
  await b.goto(origin);
  await b.getByLabel("Setup secret or sign-in code").fill(totp(setup));
  await b.getByRole("button", { name: "Sign in", exact: true }).click();
  await b.getByRole("button", { name: "Transfer project", exact: true }).click(); // nothing remembered: it starts on Home
  await b.locator("#tasks").getByRole("button", { name: /Delete me/ }).waitFor({ timeout: 30000 });

  // Both exports download a file with the planned name.
  await a.getByText("Manage Transfer project", { exact: true }).click();
  const [projectDownload] = await Promise.all([a.waitForEvent("download"), a.getByRole("button", { name: "Export project" }).click()]);
  if (!/^openboard-[A-Z0-9]+-\d{4}-\d{2}-\d{2}\.json$/.test(projectDownload.suggestedFilename())) throw new Error(`Project export name: ${projectDownload.suggestedFilename()}`);
  const file = join(dir, "project.json");
  await projectDownload.saveAs(file);
  await a.locator("summary", { hasText: "Export" }).click();
  const [allDownload] = await Promise.all([a.waitForEvent("download"), a.getByRole("button", { name: "Export JSON" }).click()]);
  if (!/^openboard-\d{4}-\d{2}-\d{2}\.json$/.test(allDownload.suggestedFilename())) throw new Error(`Export name: ${allDownload.suggestedFilename()}`);

  // Delete a task, let it sync away, then import the project file: it comes back here and on the other browser.
  a.once("dialog", (dialog) => dialog.accept());
  await a.locator("#tasks").getByRole("button", { name: /Delete me/ }).press("Delete");
  await a.locator("#tasks").getByRole("button", { name: /Delete me/ }).waitFor({ state: "detached" });
  await b.locator("#tasks").getByRole("button", { name: /Delete me/ }).waitFor({ state: "detached", timeout: 30000 });
  const [chooser] = await Promise.all([a.waitForEvent("filechooser"), a.getByRole("button", { name: "Import JSON…" }).click()]);
  await chooser.setFiles(file);
  await a.locator("#transfer-status").getByText(/^Imported 1 project and \d+ tasks\.$/).waitFor();
  await a.locator("#tasks").getByRole("button", { name: /Delete me/ }).waitFor();
  await b.locator("#tasks").getByRole("button", { name: /Delete me/ }).waitFor({ timeout: 30000 });
  await b.locator("#tasks").getByRole("button", { name: /Keep me/ }).waitFor();

  // A file that is not an export is refused in an alert.
  const [bad] = await Promise.all([a.waitForEvent("filechooser"), a.getByRole("button", { name: "Import JSON…" }).click()]);
  await bad.setFiles({ name: "bad.json", mimeType: "application/json", buffer: Buffer.from("not json") });
  await a.locator("#transfer-error").getByText("Could not import", { exact: false }).waitFor();
  console.log(`PASS ${target}: export downloads, import restores a deleted task and syncs`);
} catch (error) {
  console.error(error, errors);
  process.exitCode = 1;
} finally {
  await browser?.close();
  if (server.exitCode === null) { const stopped = new Promise((r) => server.once("exit", r)); server.kill(); await stopped; }
  await rm(dir, { recursive: true, force: true });
}
