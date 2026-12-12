import { html, render } from "lit-html";

const worker = new Worker(new URL("./worker.ts", import.meta.url), { type: "module" });
let next = 0;
const pending = new Map<number, [(v: string) => void, (e: Error) => void]>();
worker.onmessage = (e) => {
  const [ok, fail] = pending.get(e.data.id)!;
  pending.delete(e.data.id);
  e.data.error ? fail(new Error(e.data.error)) : ok(e.data.result);
};
const call = (op: string, args: object = {}) =>
  new Promise<any>((ok, fail) => {
    const id = next++;
    pending.set(id, [(v) => ok(op === "export_json" ? v : JSON.parse(v)), fail]);
    worker.postMessage({ id, op, args });
  });

const $ = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
let projectId = "";
let first = true;
let syncToken = localStorage.getItem("openboard.sync.token") ?? "";
let socket: WebSocket | undefined;
let retry: ReturnType<typeof setTimeout> | undefined;
let syncing: Promise<void> | undefined;

async function syncNow() {
  if (!syncToken || !window.isSecureContext) return;
  syncing ??= call("sync_once", { token: syncToken }).then(async () => {
    $("sync-status").textContent = "Synced";
    await refresh();
  }).catch((error) => {
    $("sync-status").textContent = `Sync failed: ${error.message}`;
  }).finally(() => { syncing = undefined; });
  await syncing;
}

async function connectNotices() {
  if (!syncToken || !window.isSecureContext) return;
  const token = syncToken;
  try {
    const response = await fetch("/v1/ticket", { method: "POST", headers: { Authorization: `Bearer ${token}` }, cache: "no-store" });
    if (!response.ok) throw new Error("Could not open change notifications.");
    const { ticket } = await response.json();
    if (syncToken !== token) return;
    const url = new URL("/v1/changed", location.href);
    url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
    url.searchParams.set("ticket", ticket);
    socket = new WebSocket(url);
    socket.onmessage = () => { void syncNow(); };
    socket.onclose = () => { if (syncToken === token) retry = setTimeout(connectNotices, 5000); };
    socket.onerror = () => socket?.close();
  } catch {
    if (syncToken === token) retry = setTimeout(connectNotices, 5000);
  }
}

function setSignedIn(signedIn: boolean) {
  $<HTMLFormElement>("sync-form").hidden = signedIn;
  $("sync-signout").hidden = !signedIn;
  $("sync-status").textContent = signedIn ? "Connecting…" : "Not signed in";
}

$<HTMLFormElement>("sync-form").onsubmit = async (event) => {
  event.preventDefault();
  if (!window.isSecureContext) { $("sync-status").textContent = "Sync requires HTTPS."; return; }
  const mode = (event.submitter as HTMLButtonElement | null)?.value === "claim" ? "claim" : "login";
  const code = $<HTMLInputElement>("sync-code");
  try {
    const device = await call("sync_identity");
    const response = await fetch(`/v1/${mode}`, {
      method: "POST", headers: { "Content-Type": "application/json" }, cache: "no-store",
      body: JSON.stringify({ device, name: $<HTMLInputElement>("sync-name").value, [mode === "claim" ? "secret" : "code"]: code.value }),
    });
    const result = await response.json();
    if (!response.ok) throw new Error(result.error?.message ?? "Could not sign in.");
    syncToken = result.token;
    localStorage.setItem("openboard.sync.token", syncToken);
    code.value = "";
    if (result.totp) {
      const secret = new URL(result.totp).searchParams.get("secret");
      $("sync-setup").textContent = `Add this setup key to your authenticator app: ${secret}`;
      $("sync-setup").hidden = false;
    }
    setSignedIn(true);
    void syncNow();
    void connectNotices();
  } catch (error) {
    $("sync-status").textContent = `Sign in failed: ${(error as Error).message}`;
  }
};

$("sync-signout").onclick = async () => {
  try {
    const device = await call("sync_identity");
    const response = await fetch(`/v1/devices/${encodeURIComponent(device)}`, { method: "DELETE", headers: { Authorization: `Bearer ${syncToken}` }, cache: "no-store" });
    if (!response.ok && response.status !== 401) throw new Error("The server could not sign out this device.");
    syncToken = "";
    localStorage.removeItem("openboard.sync.token");
    if (retry) clearTimeout(retry);
    socket?.close();
    $("sync-setup").hidden = true;
    setSignedIn(false);
  } catch (error) {
    $("sync-status").textContent = `Sign out failed: ${(error as Error).message}`;
  }
};

setSignedIn(!!syncToken);
if (syncToken && window.isSecureContext) { void syncNow(); void connectNotices(); }
setInterval(() => { void syncNow(); }, 60_000);

async function refresh() {
  const projects: { id: string; name: string }[] = await call("projects");
  if (!projectId && projects.length) projectId = projects[0].id;
  const tasks: { id: string; title: string }[] = projectId ? await call("tasks", { project_id: projectId }) : [];
  render(projects.map((p) => html`<li>${p.name}${p.id === projectId ? " (selected)" : ""}</li>`), $("projects"));
  render(tasks.map((t) => html`<li>${t.title}</li>`), $("tasks"));
  $("status").textContent = `${projects.length} projects, ${tasks.length} tasks`;
  if (first) {
    first = false;
    $("status").dataset.firstList = String(Math.round(performance.now()));
  }
}

$("project-form").onsubmit = async (e) => {
  e.preventDefault();
  const name = $<HTMLInputElement>("project-name");
  projectId = (await call("create_project", { name: name.value })).id;
  name.value = "";
  await refresh();
  void syncNow();
};
$("task-form").onsubmit = async (e) => {
  e.preventDefault();
  const title = $<HTMLInputElement>("task-title");
  await call("create_task", { project_id: projectId, title: title.value });
  title.value = "";
  await refresh();
  void syncNow();
};
$("export").onclick = async () => {
  $<HTMLTextAreaElement>("export-out").value = await call("export_json");
};

navigator.storage?.persist?.();
refresh().catch((e) => ($("status").textContent = `Error: ${e.message}`));
