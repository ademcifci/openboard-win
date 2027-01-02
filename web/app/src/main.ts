import { html, render, type TemplateResult } from "lit-html";
import { repeat } from "lit-html/directives/repeat.js";
import { live } from "lit-html/directives/live.js";
import { ifDefined } from "lit-html/directives/if-defined.js";
import { checklistLineIndexes, continueList, notesHtml, prefixLines, toggleChecklist, tokenizeCode, wrapSelection, type NotesEdit } from "./notes";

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
    pending.set(id, [(v) => ok(op.startsWith("export_") ? v : JSON.parse(v)), fail]);
    worker.postMessage({ id, op, args });
  });

// Everything the app asks of the server is relative to its own folder, so it also works in a subfolder (https://host/openboard/).
const appBase = new URL(".", document.baseURI).href;
const api = (path: string) => new URL(path, appBase);
const $ = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
async function whileSubmitting(form: HTMLFormElement, work: () => Promise<void>) {
  if (form.dataset.busy) return;
  form.dataset.busy = "true";
  form.setAttribute("aria-busy", "true");
  const controls = Array.from(form.elements).filter((element): element is HTMLButtonElement | HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement =>
    element instanceof HTMLButtonElement || element instanceof HTMLInputElement || element instanceof HTMLSelectElement || element instanceof HTMLTextAreaElement);
  const disabled = controls.map((element) => element.disabled);
  controls.forEach((element) => { element.disabled = true; });
  try { await work(); }
  finally {
    controls.forEach((element, index) => { element.disabled = disabled[index]; });
    delete form.dataset.busy;
    form.removeAttribute("aria-busy");
  }
}
// Per-browser preferences, like the desktop's per-PC ones.
const ui = (key: string) => localStorage.getItem(`openboard.ui.${key}`);
const setUi = (key: string, value: string) => localStorage.setItem(`openboard.ui.${key}`, value);
// Settings panel values; anything unknown falls back to the default.
const pick = <T extends string>(value: unknown, allowed: readonly T[], fallback: T): T => allowed.includes(value as T) ? value as T : fallback;
let settings = { confirmDelete: true, addToTop: false, sideParts: false, layout: "list" as "list" | "board", theme: "system" as "system" | "light" | "dark", launch: "last" as "home" | "last" };
try {
  const saved = JSON.parse(ui("settings") ?? "{}") ?? {};
  settings = { confirmDelete: saved.confirmDelete !== false, addToTop: saved.addToTop === true, sideParts: saved.sideParts === true, layout: pick(saved.layout, ["list", "board"], "list"), theme: pick(saved.theme, ["system", "light", "dark"], "system"), launch: pick(saved.launch, ["home", "last"], "last") };
} catch { /* a damaged value is the same as none */ }
// Card display options, per browser like the desktop's per-PC ones (BoardDisplayMenu); the defaults are the desktop's.
let doneWindow: "week" | "month" | "all" = "month"; // "Done lane shows", the desktop's DoneWindow; its default is 30 days
const display: Record<string, boolean> = { id: true, priority: true, due: true, labels: true, module: false, compact: false, backlog: true };
// Kept per project; the older browser-wide value ("display") is what a project starts from.
const displayDefaults = { ...display };
let displayBase: Record<string, unknown> = {};
let displays: Record<string, Record<string, unknown>> = {};
try { displayBase = JSON.parse(ui("display") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
try { displays = JSON.parse(ui("displays") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
function loadDisplay(id: string) {
  const saved = displays[id] ?? displayBase;
  for (const key of Object.keys(display)) display[key] = typeof saved[key] === "boolean" ? saved[key] as boolean : displayDefaults[key];
  doneWindow = pick(saved.doneWindow, ["week", "month", "all"], "month");
}
const systemDark = matchMedia("(prefers-color-scheme: dark)");
// Mirrored by the inline script in index.html.
const applyTheme = () => { document.documentElement.dataset.theme = settings.theme === "system" ? (systemDark.matches ? "dark" : "light") : settings.theme; };
systemDark.onchange = applyTheme;
applyTheme();
let layouts: Record<string, string> = {};
try { layouts = JSON.parse(ui("layouts") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
const layoutFor = (id: string): "list" | "board" => layouts[id] === "board" || layouts[id] === "list" ? layouts[id] as "list" | "board" : settings.layout;
// Done lane per project: Expanded, Collapsed (a narrow rail you can open or drop onto) or Hidden, as the desktop's.
let doneStates: Record<string, string> = {};
try { doneStates = JSON.parse(ui("donestates") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
const doneStateOf = (id: string) => pick(doneStates[id], ["expanded", "collapsed", "hidden"] as const, "expanded");
const setDoneState = (value: "expanded" | "collapsed" | "hidden") => {
  if (!projectId) return;
  doneStates[projectId] = value; setUi("donestates", JSON.stringify(doneStates));
  $("board-status").textContent = `Done lane ${value}.`;
};
// Swimlanes per project (Kanban only): None, Module, Priority or Label; every row is drawn, empty or not (the desktop's BoardSwimlanes).
let swimlanes: Record<string, string> = {};
try { swimlanes = JSON.parse(ui("swimlanes") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
const swimlaneOf = (id: string) => pick(swimlanes[id], ["none", "module", "priority", "label"] as const, "none");
type SwimRow = { key: string; title: string; mode: string; value?: string; priority?: string };
const swimlaneRows = (mode: string, labels: Named[], modules: Named[]): SwimRow[] => mode === "priority"
  ? ["urgent", "high", "medium", "low", "none"].map((p) => ({ key: `priority:${p}`, title: p === "none" ? "No priority" : capital(p), mode, priority: p }))
  : mode === "label" ? [...labels.map((l) => ({ key: `label:${l.id}`, title: l.name, mode, value: l.id })), { key: "label:none", title: "No label", mode }]
  : mode === "module" ? [...modules.map((m) => ({ key: `module:${m.id}`, title: m.name, mode, value: m.id })), { key: "module:none", title: "No module", mode }] : [];
// In Label mode a task with several labels is in several rows.
const inRow = (task: Task, row: SwimRow) => row.mode === "priority" ? task.priority === row.priority
  : row.mode === "label" ? (row.value ? task.label_ids.includes(row.value) : task.label_ids.length === 0) : (task.module_id || undefined) === row.value;
// What a drop into another row changes; null when it stays in its row.
const swimlaneChange = (from?: SwimRow, to?: SwimRow) => !to || from?.key === to.key ? null
  : to.mode === "priority" ? { kind: "priority", to: to.priority } : to.mode === "label" ? { kind: "label", from: from?.value, to: to.value } : { kind: "module", to: to.value };
// The core's lane index for a drop at `slot` of a cell: the cell's cards are a subsequence of the lane's.
const swimlaneIndex = (lane: string[], cell: string[], slot: number) => slot < cell.length ? Math.max(0, lane.indexOf(cell[slot])) : cell.length ? lane.indexOf(cell[cell.length - 1]) + 1 : lane.length;
let draggedRow: string | undefined; // the row a dragged card came from
let tabs: Record<string, string> = {};
try { tabs = JSON.parse(ui("tabs") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
// "tasks" is the Board tab (its stored name); a project with nothing remembered opens on Board, as on the desktop.
const tabFor = (id: string): "overview" | "tasks" | "modules" | "labels" => tabs[id] === "overview" || tabs[id] === "modules" || tabs[id] === "labels" ? tabs[id] as "overview" | "modules" | "labels" : "tasks";
let tab: "overview" | "tasks" | "modules" | "labels" = "tasks";
let projectId = ui("project") ?? "";
// Home is the start page until a project has been opened, and stays chosen once picked.
let home = settings.launch === "home" || ui("home") === "1" || !ui("project"); // a hash address still wins: openHash runs after this
let viewProject: string | undefined;
let first = true;
let view: "list" | "board" = "list";
let selectedTask = "";
// An explicit open (click, Enter, search, Home, pin, address): refresh() moves focus to the panel heading, unless focus went somewhere else meanwhile.
let focusPanel: { from: Element | null } | undefined;
const askPanelFocus = () => { focusPanel = { from: document.activeElement }; };
let draggedTask: Task | undefined;
let pickQueue: Promise<void> = Promise.resolve(), dueTimer = 0;
let panelNote = { id: "", text: "", error: "" }; // the panel's last save result, shown only for its task
let editing = false;
let linkTarget = "";
let linkKind = "blocks";
let linkError = "";
// As on the desktop (BoardFilters): any value within a category, every active category.
const kindFilter = new Set<string>();
const priorityFilter = new Set<string>();
const labelFilter = new Set<string>();
let moduleFilter = "";
let hideDone = false, dueSoon = false;
// Filters are remembered per project.
let filters: Record<string, any> = {};
try { filters = JSON.parse(ui("filters") ?? "{}") ?? {}; } catch { /* a damaged value is the same as none */ }
function loadFilters(id: string) {
  const saved = filters[id] ?? {};
  for (const [set, values] of [[kindFilter, saved.kinds], [priorityFilter, saved.priorities], [labelFilter, saved.labels]] as const) {
    set.clear();
    if (Array.isArray(values)) for (const value of values) set.add(String(value));
  }
  moduleFilter = typeof saved.module === "string" ? saved.module : "";
  hideDone = saved.hideDone === true;
  dueSoon = saved.dueSoon === true;
}
type Project = { id: string; name: string; key: string; notes: string; archived: boolean; color?: string; icon?: string; theme_colors?: string[]; theme_intensity?: number; theme_grain?: number; theme_mode?: "auto" | "light" | "dark" };
// The desktop's icon picker (IconPickerDialog) stores these emoji; older projects hold Mac symbol names, shown here as their emoji.
const iconPresets = ["📁", "🚀", "🎯", "💡", "🛠", "📱", "🌐", "✨", "📊", "🧪", "📝", "🎨", "🏠", "⭐", "🔥", "📦", "🧭", "💼", "🎮", "📌", "🚩", "🔖", "❤️", "⚡", "🔔", "📅", "✉️", "📄", "📚", "📷", "🏷️", "🔑", "🔒"];
const symbolIcons: Record<string, string> = { "star.fill": "⭐", "bookmark.fill": "🔖", "heart.fill": "❤️", "flag.fill": "🚩", "bolt.fill": "⚡", "bell.fill": "🔔",
  "lightbulb.fill": "💡", "folder.fill": "📁", calendar: "📅", "envelope.fill": "✉️", "doc.fill": "📄", "book.fill": "📚", "house.fill": "🏠", "briefcase.fill": "💼",
  "camera.fill": "📷", "gamecontroller.fill": "🎮", "chart.bar.fill": "📊", "flame.fill": "🔥", "tag.fill": "🏷️", "key.fill": "🔑", "lock.fill": "🔒", target: "🎯" };
// A symbol name we can't show (plain ASCII) falls back to the colour dot, as an unknown glyph does on the desktop.
const projectIcon = (icon = "") => symbolIcons[icon] ?? (/[^\x00-\x7f]/.test(icon) ? icon : "");
// Local "YYYY-MM-DD", `days` from today (toISOString would use UTC and can give yesterday or tomorrow).
const isoDay = (days: number) => {
  const date = new Date(); date.setDate(date.getDate() + days);
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, "0")}-${String(date.getDate()).padStart(2, "0")}`;
};
// The desktop's due-date presets, as buttons that fill a date field.
const duePresets = (field: () => HTMLInputElement | null | undefined) => html`<span class="presets" role="group" aria-label="Due date presets">${
  ([["Today", 0], ["Tomorrow", 1], ["In a week", 7], ["In two weeks", 14], ["No due date", -1]] as const).map(([text, days]) =>
    html`<button type="button" class="small" @click=${() => { const input = field(); if (input) { input.value = days < 0 ? "" : isoDay(days); input.dispatchEvent(new Event("change", { bubbles: true })); } }}>${text}</button>`)}</span>`;
// The desktop's colour tokens (ProjectTheme.TokenColors); unknown tokens fall back to indigo, as there.
const tokens: Record<string, string> = { indigo: "#6366f1", blue: "#3b82f6", teal: "#14b8a6", green: "#22c55e", yellow: "#eab308",
  orange: "#f97316", red: "#ef4444", pink: "#ec4899", purple: "#a855f7", gray: "#6b7280" };
const tokenColor = (token?: string) => tokens[token?.toLowerCase() ?? ""] ?? tokens.indigo;
const capital = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);
// "2026-12-16" as a local date ("16 Dec"); new Date("2026-12-16") is UTC and can show the day before.
const dueText = (date: string) => {
  const [y, m, d] = date.split("-").map(Number);
  // The year is shown unless it is this year, so "1 Jan" is never mistaken for next January.
  return Number.isFinite(d) ? new Date(y, m - 1, d).toLocaleDateString(undefined, y === new Date().getFullYear() ? { day: "numeric", month: "short" } : { day: "numeric", month: "short", year: "numeric" }) : date;
};
const projectEdits = new Map<string, { name: string; key: string; notes: string; color: string; icon: string; baseline: Project }>();
type Lane = { id: string; name: string; status: string };
type Task = { created_at: number; completed_at?: number | null; commit_id?: string | null; commit_date?: string | null; id: string; project_id: string; number: number; title: string; notes: string; lane_id: string; status: string; priority: string; kind: string; due_date?: string; label_ids: string[]; module_id?: string; parent_id?: string | null; agent?: string; agent_session?: string; claim_tag?: string };
type Named = { id: string; name: string };
type Label = Named & { color: string };
type Module = Named & { description: string; archived: boolean };
type Pin = { id: string; kind: "task" | "cycle" | "module"; item_id: string };
type OutsideLink = { id: string; connector: string; outside_id: string; url: string };
type Link = { id: string; kind: string; direction: string; display_id: string; title: string; target_ref: string };
type TaskChange = { seq?: number; at: number; field: string; old_value: string; new_value: string; actor?: string; outcome?: string };
const propertyDrafts = new Map<string, string>();
const propertyBaselines = new Map<string, string>();
let searchVersion = 0;
let refreshVersion = 0;
let projectSelectionVersion = 0;

// Opens a search result (from the sidebar search or the palette).
async function openFound(project: string, task = "", module = "") {
  if (editing) { $("search-status").textContent = "Save or cancel your edit first."; return; }
  projectSelectionVersion++; projectId = project; selectedTask = task; if (task) askPanelFocus(); setHome(false);
  $("task-detail").hidden = true;
  $<HTMLInputElement>("search").value = "";
  void search();
  await refresh();
  if (module) {
    setTab("modules");
    const row = $("tab-modules").querySelector(`[data-item-id="${CSS.escape(module)}"]`);
    const group = row?.closest("details"); if (group) group.open = true;
    row?.querySelector("button")?.focus();
  }
}
async function search() {
  const version = ++searchVersion;
  const query = $<HTMLInputElement>("search").value.trim();
  if (!query) { render([], $("search-results")); $("search-status").textContent = ""; return; }
  try {
    const [found, projects]: [{ projects: Project[]; tasks: Task[]; modules: (Module & { project_id: string })[] }, Project[]] = await Promise.all([call("search", { query }), call("projects")]);
    if (version !== searchVersion) return;
    const open = openFound;
    render([
      ...found.projects.map((project) => html`<li><button type="button" @click=${() => open(project.id)}>Project: ${project.name}</button></li>`),
      ...found.modules.map((module) => html`<li><button type="button" @click=${() => open(module.project_id, "", module.id)}>${module.archived ? "Archived module" : "Module"}: ${module.name}${projects.find((p) => p.id === module.project_id) ? ` (${projects.find((p) => p.id === module.project_id)!.name})` : ""}</button></li>`),
      ...found.tasks.map((task) => html`<li><button type="button" @click=${() => open(task.project_id, task.id)}>${projects.find((p) => p.id === task.project_id)?.key}-${task.number} ${task.title}</button></li>`),
    ], $("search-results"));
    $("search-status").textContent = `${found.projects.length + found.modules.length + found.tasks.length} results`;
  } catch (error) {
    if (version === searchVersion) $("search-status").textContent = `Search failed: ${(error as Error).message}`;
  }
}

$<HTMLInputElement>("search").oninput = () => { void search(); };
$<HTMLInputElement>("search").onkeydown = (event) => {
  if (event.key === "Escape") { $<HTMLInputElement>("search").value = ""; void search(); }
};
document.addEventListener("keydown", (event) => {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
    event.preventDefault(); openPalette();
  }
});
let syncToken = localStorage.getItem("openboard.sync.token") ?? "";
let socket: WebSocket | undefined;
let retry: ReturnType<typeof setTimeout> | undefined;
let syncing: Promise<void> | undefined;
let syncAgain = false;
let signoutStage = localStorage.getItem("openboard.sync.signout") ?? "";
if (signoutStage === "erase" || signoutStage === "manual") {
  syncToken = "";
  localStorage.removeItem("openboard.sync.token");
}

let unsent: boolean | undefined; // some change here has not reached the server; undefined: could not check
async function checkUnsent() {
  unsent = await call("sync_pending", { server: appBase.replace(/\/$/, "") }).catch(() => undefined); // the key worker.ts syncs under
  mirrorSync();
}
// A live region: writing the same words again on every poll would announce them again.
const setSyncStatus = (text: string) => { if ($("sync-status").textContent !== text) $("sync-status").textContent = text; };

async function syncNow() {
  if (!syncToken || signoutStage || !window.isSecureContext) return;
  void checkUnsent(); // every edit ends here, so the line follows it at once
  if (syncing) { syncAgain = true; await syncing; return; }
  const token = syncToken;
  const slow = setTimeout(() => setSyncStatus("Syncing…"), 1000); // not for every quick poll
  syncing ??= call("sync_once", { token, base: appBase }).then(async () => {
    clearTimeout(slow);
    setUi("lastSync", String(Date.now()));
    setSyncStatus("Synced");
    $("sync-form").hidden = true;
    await checkUnsent();
    await refresh();
  }).catch(async (error) => {
    clearTimeout(slow);
    setSyncStatus(!/could not reach the server/i.test(String(error.message)) ? `Sync failed: ${error.message}`
      : navigator.onLine ? "Can't reach the server. Changes are kept on this device; trying again."
      : "Offline. Changes are kept on this device and sync when the connection returns.");
    await checkUnsent();
    // The sign-in ran out (90 days) or another device removed this one: back to the sign-in card. Local changes stay and sync after signing in.
    if (/sign-in has expired|unpaired this one/i.test(String(error.message)) && syncToken === token) { // not "Sign in again." alone: a host that drops the Authorization header says that on every call
      syncToken = ""; localStorage.removeItem("openboard.sync.token");
      if (retry) clearTimeout(retry);
      socket?.close();
      setSignedIn(false);
      await probeServer();
      applyServerState();
      $("gate-status").textContent = "Your sign-in ended. Sign in again with a code from your authenticator app. Changes made here are kept and sync after you sign in.";
    } else if (/sign in again/i.test(String(error.message)) && syncToken === token && $("sync-form").hidden) {
      // A server restored from before this sign-in refuses the token: offer the form, keeping the token in case it is the host's fault.
      await probeServer();
      applyServerState();
      $("sync-form").hidden = false;
    }
  }).finally(() => {
    syncing = undefined;
    if (syncAgain) { syncAgain = false; void syncNow(); }
  });
  await syncing;
}

async function connectNotices() {
  if (!syncToken || !window.isSecureContext) return;
  const token = syncToken;
  try {
    const response = await fetch(api("v1/ticket"), { method: "POST", headers: { Authorization: `Bearer ${token}` }, cache: "no-store" });
    if (response.status === 404 || response.status === 405) return; // Hosts without WebSockets use the regular poll.
    if (!response.ok) throw new Error("Could not open change notifications.");
    const { ticket } = await response.json();
    if (syncToken !== token) return;
    const url = api("v1/changed");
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
  $("sync-now").hidden = !signedIn || !!signoutStage;
  $("sync-signout").hidden = !signedIn;
  $("sync-devices").hidden = !signedIn || !!signoutStage;
  $("sync-status").textContent = signedIn ? "Connecting…" : "Not signed in";
  void showLastBackup();
}

$("sync-now").onclick = () => { setSyncStatus("Syncing…"); void syncNow(); };

// An older server or sign-in sends no kind; an unknown one is shown as sent.
const kindText: Record<string, string> = { desktop: "Desktop", android: "Android", web: "Web", "upstream-bridge": "Upstream bridge" };
async function refreshDevices() {
  const token = syncToken;
  if (!token || signoutStage) return;
  try {
    const [response, me] = await Promise.all([
      fetch(api("v1/devices"), { headers: { Authorization: `Bearer ${token}` }, cache: "no-store" }), call("sync_identity"),
    ]);
    if (!response.ok) throw new Error("Could not load signed-in devices.");
    const result: { devices: { device: string; name: string; last_seen?: number; kind?: string | null }[] } = await response.json();
    if (token !== syncToken || signoutStage) return;
    const about = (device: { kind?: string | null; last_seen?: number }) => [device.kind && (kindText[device.kind] ?? device.kind), device.last_seen && `last seen ${new Date(device.last_seen * 1000).toLocaleString()}`].filter(Boolean).join(", ");
    render(result.devices.map((device) => html`<li>${device.name}${about(device) ? html` <span class="muted small">${about(device)}</span>` : null}${device.device === me ? " (this device)" : html`
      <button type="button" aria-label=${`Sign out ${device.name}`} @click=${async (event: Event) => {
        if (!window.confirm(`Sign out ${device.name}? Its unsynced changes will stay on that device until it signs in again.`)) return;
        const button = event.currentTarget as HTMLButtonElement;
        button.disabled = true;
        try {
          const revoked = await fetch(api(`v1/devices/${encodeURIComponent(device.device)}`), { method: "DELETE", headers: { Authorization: `Bearer ${token}` }, cache: "no-store" });
          if (!revoked.ok) throw new Error("Could not sign out the device.");
          $("devices-status").textContent = `${device.name} signed out.`;
          await refreshDevices();
        } catch (error) { $("devices-status").textContent = (error as Error).message; }
        finally { button.disabled = false; }
      }}>Sign out</button>`}</li>`), $("devices-list"));
  } catch (error) { if (token === syncToken) $("devices-status").textContent = (error as Error).message; }
}
$("devices-refresh").onclick = () => { void refreshDevices(); };
$<HTMLDetailsElement>("sync-devices").ontoggle = () => { if ($<HTMLDetailsElement>("sync-devices").open) void refreshDevices(); };
$("sync-rotate").onclick = async () => {
  if (!syncToken || signoutStage || !window.confirm("Rotate the sign-in key? The old authenticator key will stop working. Add the new key before signing out.")) return;
  const button = $<HTMLButtonElement>("sync-rotate");
  const signoutButton = $<HTMLButtonElement>("sync-signout");
  const token = syncToken;
  button.disabled = true;
  signoutButton.disabled = true;
  try {
    const response = await fetch(api("v1/totp/rotate"), { method: "POST", headers: { Authorization: `Bearer ${token}` }, cache: "no-store" });
    if (!response.ok) throw new Error("The server did not confirm the new key.");
    const result: { totp: string } = await response.json();
    const secret = new URL(result.totp).searchParams.get("secret");
    if (!secret) throw new Error("The server did not return a valid key.");
    if (syncToken !== token || signoutStage) return;
    $("sync-setup").textContent = `Add this setup key to your authenticator app: ${secret}`;
    $("sync-setup").hidden = false;
    $("devices-status").textContent = "The old sign-in key no longer works.";
  } catch (error) { $("devices-status").textContent = `${(error as Error).message} The key may have changed; retry while still signed in.`; }
  finally { button.disabled = false; signoutButton.disabled = false; }
};

// Whether the server this page came from is already set up: undefined when there is none (a plain static host).
let serverClaimed: boolean | undefined;
let gateHold = false; // a fresh claim keeps the card up until the setup key has been seen
async function probeServer() {
  try {
    const response = await fetch(api("v1/status"), { cache: "no-store", signal: AbortSignal.timeout(4000) });
    const status = response.ok ? await response.json() : undefined;
    serverClaimed = typeof status?.claimed === "boolean" ? status.claimed : undefined;
  } catch { serverClaimed = undefined; }
}
// Shows the right button and wording (Set up server only while unclaimed) and puts the sign-in card in front of everything while signed out.
function applyServerState() {
  const known = serverClaimed !== undefined;
  const form = $<HTMLFormElement>("sync-form");
  form.querySelector<HTMLElement>('button[value="login"]')!.hidden = known && !serverClaimed;
  form.querySelector<HTMLElement>('button[value="claim"]')!.hidden = known && !!serverClaimed;
  const label = known ? (serverClaimed ? "Sign-in code (from your authenticator app)" : "Setup secret (from the server's host)") : "Setup secret or sign-in code";
  form.querySelector("label[for=sync-code]")!.textContent = label;
  const gated = gateHold || (known && !syncToken && !signoutStage && localStorage.getItem("openboard.gate") !== "off"); // "off": work without signing in (the checks that test local features use it)
  const wasHidden = $("gate").hidden;
  $("gate").hidden = !gated;
  if (gated) $("app").dataset.gate = ""; else delete $("app").dataset.gate;
  if (!gated) return;
  $("gate-code-label").textContent = label;
  $("gate-submit").textContent = serverClaimed ? "Sign in" : "Set up server";
  $("gate-hint").textContent = serverClaimed ? "Enter the current code from your authenticator app." : "This server has not been set up yet. Enter the setup secret from its host.";
  if (wasHidden && !gateHold) $("gate-code").focus();
}

// One sign-in or claim, for Settings and for the sign-in card. `report` shows the outcome where the person is looking.
async function signIn(mode: "claim" | "login", name: string, secret: string, report: (text: string) => void): Promise<boolean> {
  if (!window.isSecureContext) { report("Sync requires HTTPS."); return false; }
  try {
    const device = await call("sync_identity");
    const response = await fetch(api(`v1/${mode}`), {
      method: "POST", headers: { "Content-Type": "application/json" }, cache: "no-store",
      body: JSON.stringify({ device, name, kind: "web", [mode === "claim" ? "secret" : "code"]: secret }),
    });
    const result = await response.json();
    if (!response.ok) throw new Error(result.error?.message ?? "Could not sign in.");
    syncToken = result.token;
    localStorage.setItem("openboard.sync.token", syncToken);
    if (result.totp) {
      const key = new URL(result.totp).searchParams.get("secret");
      const text = `Add this setup key to your authenticator app: ${key}`;
      $("sync-setup").textContent = text;
      $("sync-setup").hidden = false;
      if (!$("gate").hidden) { // from the card: show the key before letting go of it
        gateHold = true;
        $("gate-form").hidden = true; $("gate-setup").hidden = false;
        $("gate-setup-text").textContent = text;
        $("gate-setup-heading").focus();
      }
    }
    serverClaimed = true;
    setSignedIn(true);
    applyServerState();
    void syncNow();
    void connectNotices();
    return true;
  } catch (error) {
    report(`Sign in failed: ${(error as Error).message}`);
    return false;
  }
}
$<HTMLFormElement>("sync-form").onsubmit = async (event) => {
  event.preventDefault();
  const mode = (event.submitter as HTMLButtonElement | null)?.value === "claim" ? "claim" : "login";
  const code = $<HTMLInputElement>("sync-code");
  if (await signIn(mode, $<HTMLInputElement>("sync-name").value, code.value, (text) => { $("sync-status").textContent = text; })) code.value = "";
};
$<HTMLFormElement>("gate-form").onsubmit = async (event) => {
  event.preventDefault();
  const code = $<HTMLInputElement>("gate-code");
  $("gate-status").textContent = "";
  if (await signIn(serverClaimed ? "login" : "claim", $<HTMLInputElement>("gate-name").value, code.value, (text) => { $("gate-status").textContent = text; })) {
    code.value = "";
    if (!gateHold) $("project-title").focus();
  } else code.select();
};
$("gate-continue").onclick = () => { gateHold = false; applyServerState(); $("project-title").focus(); };

$("sync-signout").onclick = async () => {
  const main = $("app");
  main.inert = true;
  try {
    if (!signoutStage) {
      if (syncing) await syncing;
      // Do not discard a browser's unsent work when the server is unavailable.
      await call("sync_once", { token: syncToken, base: appBase });
      localStorage.setItem("openboard.sync.signout", "revoke");
      signoutStage = "revoke";
      main.dataset.signout = "";
      $("sync-now").hidden = true;
      $("sync-devices").hidden = true;
    }
    if (signoutStage === "revoke") {
      const device = await call("sync_identity");
      const response = await fetch(api(`v1/devices/${encodeURIComponent(device)}`), { method: "DELETE", headers: { Authorization: `Bearer ${syncToken}` }, cache: "no-store" });
      if (!response.ok && response.status !== 401 && response.status !== 404) throw new Error("The server could not sign out this device.");
      localStorage.setItem("openboard.sync.signout", "erase");
      signoutStage = "erase";
      syncToken = "";
      localStorage.removeItem("openboard.sync.token");
      localStorage.removeItem("openboard.ui.lastSync");
      if (retry) clearTimeout(retry);
      socket?.close();
    }
    try { await call("forget_local"); }
    catch (error) {
      localStorage.setItem("openboard.sync.signout", "manual");
      signoutStage = "manual";
      throw error;
    }
    localStorage.removeItem("openboard.sync.signout");
    location.reload();
  } catch (error) {
    $("sync-status").textContent = signoutStage === "manual"
      ? `Signed out, but local data could not be removed: ${(error as Error).message}. Clear this site's data in your browser.`
      : signoutStage === "revoke"
      ? `Sign out is incomplete; local data was kept: ${(error as Error).message}. Retry to finish.`
      : `Sign out failed; local data was kept: ${(error as Error).message}`;
    if (signoutStage === "revoke") $("sync-signout").textContent = "Retry sign out";
    if (signoutStage === "manual") $("sync-signout").hidden = true;
  } finally {
    main.inert = false;
  }
};

// The sidebar's status line mirrors #sync-status (which lives in Settings > Sync): a dot and words, never colour alone.
let lastSyncText = "";
const mirrorSync = () => {
  const text = ($("sync-status").textContent ?? "").trim() || "Not signed in";
  const at = new Date(Number(ui("lastSync")));
  const synced = text === "Synced";
  const failed = /fail|incomplete|could not|requires|interrupted|clear this/i.test(text);
  const state = failed ? "error" : synced ? (unsent ? "busy" : "ok") : text === "Connecting…" || text === "Syncing…" ? "busy" : "off";
  const away = /^(Offline|Can't reach the server)/.exec(text)?.[0];
  const time = at.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
  const line = failed ? "Sync needs attention" : away ?? (synced ? (unsent ? "Unsynced changes" : `Synced at ${at.toDateString() === new Date().toDateString() ? time : `${at.toLocaleDateString()}, ${time}`}`) : text);
  $("sync-dot").dataset.state = state;
  $("sync-line-text").textContent = unsent && (failed || away) ? `${line}, unsynced changes` : line;
  $("sync-detail").textContent = !syncToken ? "" : `${at.getTime() ? `Last successful sync: ${at.toLocaleString()}.` : "Not synced yet."} ${unsent === undefined ? "Could not check for unsynced changes." : unsent ? "Some changes on this device have not reached the server yet." : "All changes on this device have reached the server."}`;
  // The poll sets "Synced" every few seconds; announce settled changes only.
  if (text !== lastSyncText && text !== "Syncing…") { lastSyncText = text; $("sync-announce").textContent = text; }
};
new MutationObserver(mirrorSync).observe($("sync-status"), { childList: true, characterData: true, subtree: true });
setSignedIn(!!syncToken || !!signoutStage);
mirrorSync();
if (!syncToken && !signoutStage) { await probeServer(); applyServerState(); } // a static host has no /v1/status, and then nothing changes
if (signoutStage) {
  $("app").dataset.signout = "";
  $("sync-status").textContent = signoutStage === "manual" ? "Clear this site's data in your browser to finish signing out." : "Sign out was interrupted. Retry to finish removing local data.";
  $("sync-signout").textContent = "Retry sign out";
  if (signoutStage === "manual") $("sync-signout").hidden = true;
} else if (syncToken && window.isSecureContext) { void syncNow(); void connectNotices(); }
// Shared hosts generally cannot keep a WebSocket open. Poll while the page is
// visible so their peers receive updates promptly; a connected socket handles
// notices itself, and hidden pages catch up when they become visible again.
let pollTick = 0;
setInterval(() => {
  pollTick++;
  if (document.visibilityState === "visible" && (socket?.readyState !== WebSocket.OPEN || pollTick % 12 === 0)) void syncNow();
}, 5_000);
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState === "visible") void syncNow();
});

async function refresh() {
  const version = ++refreshVersion;
  const allProjects: Project[] = await call("projects_all");
  const projects = allProjects.filter((project) => !project.archived);
  if (version !== refreshVersion) return;
  if (!projects.some((p) => p.id === projectId)) projectId = projects[0]?.id ?? "";
  if (projectId) setUi("project", projectId);
  if (projectId !== viewProject) { viewProject = projectId; view = layoutFor(projectId); tab = tabFor(projectId); loadFilters(projectId); loadDisplay(projectId); applyTab(); $("project-setup-status").textContent = ""; }
  applyHome();
  const current = projects.find((p) => p.id === projectId);
  const args = { project_id: projectId };
  const [tasks, lanes, labels, modules, pins, archived, blocked]: [Task[], Lane[], Label[], Module[], Pin[], Task[], Record<string, number>] = projectId
    ? await Promise.all([call("tasks", args), call("lanes", args), call("labels", args), call("modules", args), call("pins", args), call("archived_tasks", args), call("blocked_counts", args)])
    : [[], [], [], [], [], [], {}];
  if (version !== refreshVersion) return;
  // A label or module deleted here or elsewhere drops out of the filter (desktop BoardFilters.Prune).
  for (const id of labelFilter) if (!labels.some((label) => label.id === id)) labelFilter.delete(id);
  if (!modules.some((module) => module.id === moduleFilter)) moduleFilter = "";
  const day = (offset: number) => { const date = new Date(); date.setDate(date.getDate() + offset); return date.toLocaleDateString("en-CA"); };
  const [today, weekOut] = [day(0), day(7)];
  const doneLanes = new Set(lanes.filter((lane) => lane.status === "done").map((lane) => lane.id));
  const doneCutoff = doneWindow === "all" ? 0 : Date.now() - (doneWindow === "week" ? 7 : 30) * 86400000; // completed_at is Unix milliseconds
  const visibleTasks = tasks.filter((task) => (!kindFilter.size || kindFilter.has(task.kind)) && (!priorityFilter.size || priorityFilter.has(task.priority))
    && (!labelFilter.size || task.label_ids.some((id) => labelFilter.has(id))) && (!moduleFilter || task.module_id === moduleFilter)
    && !(hideDone && doneLanes.has(task.lane_id)) && !(doneLanes.has(task.lane_id) && !!task.completed_at && task.completed_at < doneCutoff) && (!dueSoon || (!!task.due_date && task.due_date >= today && task.due_date <= weekOut)));
  const filtered = !!(kindFilter.size || priorityFilter.size || labelFilter.size || moduleFilter || hideDone || dueSoon);
  if (viewProject) { // not projectId: it can change while this refresh is still awaiting
    if (filtered) filters[viewProject] = { kinds: [...kindFilter], priorities: [...priorityFilter], labels: [...labelFilter], module: moduleFilter, hideDone, dueSoon };
    else delete filters[viewProject];
    setUi("filters", JSON.stringify(filters));
  }
  const setItems = (set: Set<string>, options: [string, string][]) => () => options.length ? options.map(([value, text]) => checkItem(text, set.has(value), () => { if (!set.delete(value)) set.add(value); }))
    : html`<span class="menu-heading" role="none">None in this project.</span>`;
  const pairs = (values: string[]): [string, string][] => values.map((value) => [value, capital(value)]);
  render(html`${toolbarMenu("Type", kindFilter.size, "Filter by type", setItems(kindFilter, pairs(kinds)))}
    ${toolbarMenu("Priority", priorityFilter.size, "Filter by priority", setItems(priorityFilter, pairs(priorities)))}
    ${toolbarMenu("Labels", labelFilter.size, "Filter by labels", setItems(labelFilter, labels.map((label) => [label.id, label.name])))}
    ${toolbarMenu("Module", moduleFilter ? 1 : 0, "Filter by module", () => [["", "All modules"], ...modules.map((module): [string, string] => [module.id, module.name])]
      .map(([id, name]) => checkItem(name, moduleFilter === id, () => { moduleFilter = id; }, true)))}
    ${toolbarMenu("Show", Number(hideDone) + Number(dueSoon), "Show", () => html`${checkItem("Hide done", hideDone, () => { hideDone = !hideDone; })}${checkItem("Due within a week", dueSoon, () => { dueSoon = !dueSoon; })}`)}
    ${toolbarMenu("Display", 0, "Card display", displayMenu)}`, $("filter-scope"));
  const chosen = (name: string, text: string[]) => text.length ? [`${name}: ${text.join(", ")}`] : [];
  const summary = [...chosen("Type", kinds.filter((kind) => kindFilter.has(kind)).map(capital)), ...chosen("Priority", priorities.filter((value) => priorityFilter.has(value)).map(capital)),
    ...chosen("Labels", labels.filter((label) => labelFilter.has(label.id)).map((label) => label.name)), ...chosen("Module", modules.filter((module) => module.id === moduleFilter).map((module) => module.name)),
    ...(hideDone ? ["Hide done"] : []), ...(dueSoon ? ["Due within a week"] : [])];
  $("filter-clear-wrap").hidden = !filtered;
  $("filter-line").classList.toggle("sr-only", !filtered);
  $("filter-status").textContent = filtered ? `Showing ${visibleTasks.length} of ${tasks.length} tasks${summary.length ? ` · ${summary.join(" · ")}` : ""}` : "";
  const setArchive = async (task: Task, restore: boolean) => {
    if (editing) return;
    const arm = expectFocus(restore ? "show" : "leave", task.id);
    try {
      arm();
      await call(restore ? "restore_task" : "archive_task", { id: task.id });
      if (selectedTask === task.id) selectedTask = "";
      await refresh();
      void syncNow();
    } catch (error) { $("status").textContent = `Could not ${restore ? "restore" : "archive"} task: ${(error as Error).message}`; }
  };
  const deleteTask = async (task: Task) => {
    if (editing) return;
    const arm = expectFocus("leave", task.id);
    if (settings.confirmDelete && !window.confirm(`Delete ${current?.key}-${task.number} “${task.title}”? This can't be undone. To keep it, archive it instead.`)) return;
    try {
      arm();
      await call("delete_task", { id: task.id });
      if (selectedTask === task.id) selectedTask = "";
      $("board-status").textContent = `${task.title} deleted.`;
      await refresh(); void syncNow();
    } catch (error) { $("status").textContent = `Could not delete task: ${(error as Error).message}`; }
  };
  const isDone = (task: Task) => lanes.find((lane) => lane.id === task.lane_id)?.status === "done";
  const markDone = async (task: Task) => {
    if (!current || editing || isDone(task)) return;
    const arm = expectFocus("leave", task.id);
    try {
      arm();
      await call("mark_done", { project_id: current.id, id: task.id, expected_lane: task.lane_id });
      $("board-status").textContent = `${task.title} marked done.`;
      await refresh(); void syncNow();
    } catch (error) { $("board-status").textContent = `Could not mark done: ${(error as Error).message}`; await refresh(); }
  };
  const held = (task: Task) => task.agent_session === "working" || task.agent_session === "blocked";
  // <main> is inert behind the open panel, so a message there would not be announced.
  const tell = (item: Task, text: string, error = "") => {
    if (selectedTask === item.id && !$("task-detail").hidden) panelNote = { id: item.id, text, error };
    else $("board-status").textContent = error || text;
  };
  const releaseTask = async (item: Task) => {
    if (!current || editing || !held(item)) return;
    try {
      await call("release_task", { project_id: current.id, id: item.id, expected: item.claim_tag });
      tell(item, `Released ${current.key}-${item.number} from ${item.agent}.`);
      await refresh(); void syncNow();
    } catch (error) { tell(item, "", `Could not release: ${(error as Error).message}`); await refresh(); }
  };
  const changeTask = async (task: Task, changes: Record<string, unknown>, done: string) => {
    if (!current || editing) return;
    const arm = expectFocus("keep", task.id);
    try {
      arm();
      await call("agent_update_task", { project_id: current.id, task_uuid: task.id, expected: task, changes: { id: `${current.key}-${task.number}`, ...changes } });
      tell(task, `${task.title}: ${done}.`);
      await refresh(); void syncNow();
    } catch (error) { tell(task, "", `Could not update task: ${(error as Error).message}`); await refresh(); }
  };
  const copyId = async (task: Task) => {
    const id = `${current?.key}-${task.number}`;
    try { await navigator.clipboard.writeText(id); $("board-status").textContent = `Copied ${id}.`; }
    catch { $("board-status").textContent = `Could not copy. The task ID is ${id}.`; }
  };
  const openTask = (task: Task) => { if (!editing) { setHome(false); selectedTask = task.id; askPanelFocus(); linkTarget = ""; linkError = ""; $("task-detail").hidden = true; void refresh(); } };
  const pinned = (kind: Pin["kind"], id: string) => pins.some((pin) => pin.kind === kind && pin.item_id === id);
  const togglePin = async (kind: Pin["kind"], id: string) => {
    if (!current) return;
    try { await call("set_pin", { project_id: current.id, kind, id, expected: pinned(kind, id) }); $("pins-status").textContent = "Pin updated."; await refresh(); void syncNow(); }
    catch (error) { $("pins-status").textContent = (error as Error).message; await refresh(); }
  };
  const setModuleArchived = async (module: Module, archived: boolean) => {
    if (!current) return;
    try {
      await call("set_module_archived", { project_id: current.id, id: module.id, archived });
      $("project-setup-status").textContent = `${archived ? "Archived" : "Restored"} ${module.name}.`;
      await refresh(); void syncNow();
      (archived ? $("archived-modules").querySelector("summary") : $("module-list").querySelector<HTMLElement>(`[data-item-id="${CSS.escape(module.id)}"] button`))?.focus();
    } catch (error) { $("project-setup-status").textContent = (error as Error).message; await refresh(); }
  };
  const movePin = async (pin: Pin, before: Pin) => {
    if (!current) return;
    try { await call("move_pin", { project_id: current.id, id: pin.id, index: pins.indexOf(before), expected: pins.map((item) => item.id) }); $("pins-status").textContent = "Pin moved."; await refresh(); void syncNow(); }
    catch (error) { $("pins-status").textContent = (error as Error).message; await refresh(); }
  };
  const moveTask = async (task: Task, lane: Lane, arm?: () => void) => {
    if (!current || editing || task.lane_id === lane.id) return;
    $("board-status").textContent = "";
    try {
      arm?.();
      await call("agent_update_task", { project_id: current.id, task_uuid: task.id, expected: task,
        changes: { id: `${current.key}-${task.number}`, status: lane.name } });
      $("board-status").textContent = `${task.title} moved to ${lane.name}.`;
      await refresh(); void syncNow();
    } catch (error) { $("board-status").textContent = `Could not move task: ${(error as Error).message}`; }
  };
  // A drop into a swimlane cell: the lane move and the row's module, priority or label change go in one call.
  const swimRows = swimlaneRows(view === "board" ? swimlaneOf(projectId) : "none", labels, modules);
  const dropToCell = async (task: Task, lane: Lane, rowKey: string, target?: Task, lower = false) => {
    const row = swimRows.find((item) => item.key === rowKey), from = swimRows.find((item) => item.key === draggedRow);
    if (!current || editing || !row) return;
    const laneOrder = tasks.filter((item) => item.lane_id === lane.id).map((item) => item.id);
    const rest = laneOrder.filter((id) => id !== task.id);
    const cell = rest.filter((id) => inRow(tasks.find((item) => item.id === id)!, row));
    const slot = target ? cell.indexOf(target.id) + (lower ? 1 : 0) : cell.length;
    try {
      await call("move_task_to", { project_id: current.id, lane_id: lane.id, id: task.id, index: swimlaneIndex(rest, cell, Math.max(0, slot)), expected: laneOrder, swimlane: swimlaneChange(from, row) ?? undefined });
      $("board-status").textContent = `${task.title} moved to ${lane.name}, ${row.title}.`;
      await refresh(); void syncNow();
    } catch (error) { $("board-status").textContent = `Could not move task: ${(error as Error).message}`; await refresh(); }
  };
  // One step among the cards shown in this lane (or swimlane cell); hidden cards keep their place.
  const shownBeside = (task: Task, button: HTMLElement) => {
    const row = swimRows.find((item) => item.key === button.closest<HTMLElement>("section")?.dataset.row);
    return visibleTasks.filter((item) => item.lane_id === task.lane_id && (!row || inRow(item, row))).map((item) => item.id);
  };
  const moveInLane = async (task: Task, slot: number, button: HTMLElement) => {
    if (!current || editing) return;
    const shown = shownBeside(task, button), expected = tasks.filter((item) => item.lane_id === task.lane_id).map((item) => item.id);
    const others = (ids: string[]) => ids.filter((id) => id !== task.id);
    try {
      await call("move_task_to", { project_id: current.id, lane_id: task.lane_id, id: task.id, expected, index: swimlaneIndex(others(expected), others(shown), slot) });
      $("board-status").textContent = `${task.title} moved to position ${slot + 1} of ${shown.length}.`;
      await refresh(); void syncNow();
      button.focus(); // its card moved in the page
    } catch (error) { $("board-status").textContent = `Could not move task: ${(error as Error).message}`; await refresh(); }
  };
  // Drop onto a card: insert above it, or below it from its lower half (as on the desktop board).
  const dropOnTask = async (event: DragEvent, target: Task) => {
    const task = draggedTask; draggedTask = undefined;
    if (!current || editing || !task || task.id === target.id || !tasks.some((item) => item.id === task.id)) return;
    event.preventDefault(); event.stopPropagation();
    const rowKey = (event.currentTarget as HTMLElement).closest<HTMLElement>("section")?.dataset.row;
    if (rowKey) { const lane = lanes.find((item) => item.id === target.lane_id); if (lane) await dropToCell(task, lane, rowKey, target, event.clientY > (event.currentTarget as HTMLElement).getBoundingClientRect().top + (event.currentTarget as HTMLElement).getBoundingClientRect().height / 2); return; }
    const box = (event.currentTarget as HTMLElement).getBoundingClientRect();
    const order = tasks.filter((item) => item.lane_id === target.lane_id).map((item) => item.id);
    const index = order.filter((id) => id !== task.id).indexOf(target.id) + (event.clientY > box.top + box.height / 2 ? 1 : 0);
    const lane = lanes.find((item) => item.id === target.lane_id);
    try {
      await call("move_task_to", { project_id: current.id, lane_id: target.lane_id, id: task.id, index, expected: order });
      $("board-status").textContent = `${task.title} moved${lane && lane.id !== task.lane_id ? ` to ${lane.name}` : ""}.`;
      await refresh(); void syncNow();
    } catch (error) { $("board-status").textContent = `Could not move task: ${(error as Error).message}`; await refresh(); }
  };
  // The List's one Tab stop, in reading order over headers and rows (the desktop's BoardNav.RouteList): Up/Down step, Home/End jump to the first header and the last row,
  // PageDown/PageUp go between headers, Enter or Space on a header goes to its first row, Esc on a row goes back to its header. Enter on a row opens the task (the button's click).
  function listKey(event: KeyboardEvent): boolean {
    if (editing || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return false;
    const from = event.currentTarget as HTMLElement, onHeader = from.matches("h2");
    if (onHeader && from.hasAttribute("data-collapsed") && (event.key === "Enter" || event.key === " ")) { event.preventDefault(); setDoneState("expanded"); void refresh(); return true; } // the collapsed Done group has no rows to enter
    const items = Array.from($("tasks").querySelectorAll<HTMLElement>("h2, button[data-task-id]"));
    const headers: HTMLElement[] = items.filter((item) => item.matches("h2"));
    const own: HTMLElement = from.closest("[data-lane-id]")!.querySelector("h2")!;
    const at = items.indexOf(from);
    const target: Record<string, HTMLElement | undefined> = { ArrowUp: items[at - 1], ArrowDown: items[at + 1], Home: items[0], End: items[items.length - 1],
      PageDown: headers[headers.indexOf(own) + 1], PageUp: onHeader ? headers[headers.indexOf(own) - 1] : own };
    if (onHeader) target.Enter = target[" "] = items[at + 1]; // a header is only drawn with rows, so the next item is its first row
    else target.Escape = own;
    if (!(event.key in target)) return false;
    event.preventDefault(); target[event.key]?.focus();
    return true;
  }
  // F2 and the card menu's Rename…: the task's edit form, with the title field focused.
  const renameTask = (task: Task, project: Project) => {
    if (editing) return;
    selectedTask = task.id; $("task-detail").hidden = false;
    editTask(task, project);
    $("task-detail").querySelector<HTMLInputElement>('input[name="title"]')?.focus();
  };
  const taskKey = async (event: KeyboardEvent, task: Task) => {
    if (!current || editing || event.altKey || event.metaKey || event.shiftKey) return;
    if (view === "list" && listKey(event)) return;
    if (!event.ctrlKey && ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
      const button = event.currentTarget as HTMLButtonElement;
      const section = button.closest<HTMLElement>("#board section");
      const buttons = Array.from((section ?? $("tasks")).querySelectorAll<HTMLButtonElement>("button[data-task-id]"));
      const position = buttons.indexOf(button);
      let target: HTMLButtonElement | undefined;
      if (event.key === "Home" || event.key === "End") {
        target = event.key === "Home" ? buttons[0] : buttons[buttons.length - 1];
      } else if (event.key === "ArrowUp" || event.key === "ArrowDown") {
        const step = event.key === "ArrowDown" ? 1 : -1;
        target = buttons[position + step];
        if (!target && section?.dataset.row) { // past the cell's last card: the same lane in the next row down or up that has cards
          const cells = Array.from($("board").querySelectorAll<HTMLElement>(`section[data-lane-id="${CSS.escape(section.dataset.laneId ?? "")}"]`));
          let candidates: HTMLButtonElement[] = [];
          for (let at = cells.indexOf(section) + step; cells[at] && !candidates.length; at += step) candidates = Array.from(cells[at].querySelectorAll<HTMLButtonElement>("button[data-task-id]"));
          target = step > 0 ? candidates[0] : candidates[candidates.length - 1];
        }
        if (!target && step < 0) target = section?.querySelector<HTMLButtonElement>(".board-lane-menu") ?? undefined; // Up from the first card: the lane's header menu
      } else if (section) {
        const sections = Array.from($("board").querySelectorAll<HTMLElement>("section")).filter((item) => item.dataset.row === section.dataset.row); // left and right stay in the row
        const step = event.key === "ArrowRight" ? 1 : -1; // skips lanes with no cards
        let candidates: HTMLButtonElement[] = [];
        for (let at = sections.indexOf(section) + step; sections[at] && !candidates.length; at += step) candidates = Array.from(sections[at].querySelectorAll<HTMLButtonElement>("button[data-task-id]"));
        if (candidates.length) target = candidates[Math.min(position, candidates.length - 1)];
      }
      if (target) { event.preventDefault(); target.focus(); }
      return;
    }
    if (event.key === "Delete" && !event.ctrlKey) { event.preventDefault(); await deleteTask(task); return; }
    if (event.key === "Enter" && event.ctrlKey) { event.preventDefault(); await markDone(task); return; }
    if (event.key === "F2" && !event.ctrlKey) { event.preventDefault(); renameTask(task, current); return; }
    if (!event.ctrlKey || (event.key !== "[" && event.key !== "]")) return;
    const index = lanes.findIndex((lane) => lane.id === task.lane_id);
    const next = lanes[index + (event.key === "]" ? 1 : -1)];
    if (index < 0 || !next) return;
    event.preventDefault();
    await moveTask(task, next);
  };
  // The lane header's menu button, reached by Up from the first card: Left and Right step between lanes, Down returns to the tasks.
  const laneKey = (event: KeyboardEvent) => {
    if (event.ctrlKey || event.altKey || event.metaKey || event.shiftKey || !["ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key)) return;
    event.preventDefault();
    const button = event.currentTarget as HTMLButtonElement, section = button.closest<HTMLElement>("section")!;
    if (event.key === "ArrowDown") { section.querySelector<HTMLElement>("button[data-task-id]")?.focus(); return; }
    const menus = Array.from($("board").querySelectorAll<HTMLElement>("section")).filter((item) => item.dataset.row === section.dataset.row)
      .flatMap((item) => Array.from(item.querySelectorAll<HTMLElement>(".board-lane-menu")));
    menus[menus.indexOf(button) + (event.key === "ArrowRight" ? 1 : -1)]?.focus();
  };
  // Subtasks: unarchived direct ones, done by their lane's status, as the desktop counts them (filters don't change the count).
  const subtasks = new Map<string, Task[]>();
  for (const item of tasks) if (item.parent_id) subtasks.set(item.parent_id, [...(subtasks.get(item.parent_id) ?? []), item]);
  const doneCount = (items: Task[]) => items.filter(isDone).length;
  const subtaskChip = (items: Task[]) => html`<span class="chip"><span aria-hidden="true">${doneCount(items)}/${items.length} subtasks</span><span class="sr-only">${doneCount(items)} of ${items.length} ${items.length === 1 ? "subtask" : "subtasks"} done</span></span>`;
  const taskRef = (item: Task) => html`<button type="button" class="link task-ref" @click=${() => openTask(item)}>${current?.key}-${item.number} ${item.title}</button>`;
  // The task panel's parent row and subtask list, read only. An archived parent is named but cannot be opened.
  const parentRow = (task: Task) => {
    if (!task.parent_id) return null;
    const parent = tasks.find((item) => item.id === task.parent_id), old = archived.find((item) => item.id === task.parent_id);
    return html`<dt>Parent</dt><dd>${parent ? taskRef(parent) : old ? `${current?.key}-${old.number} ${old.title} (archived)` : "Archived work item"}</dd>`;
  };
  const subtaskSection = (task: Task) => {
    const items = subtasks.get(task.id);
    if (!items) return null;
    const order = (item: Task) => lanes.findIndex((lane) => lane.id === item.lane_id);
    return html`<section class="detail-section" aria-labelledby="subtasks-heading"><h3 id="subtasks-heading">Subtasks</h3>
      <p class="muted small">${doneCount(items)} of ${items.length} done</p>
      <ul class="plain rows">${[...items].sort((a, b) => order(a) - order(b)).map((item) => {
        const lane = lanes.find((entry) => entry.id === item.lane_id)?.name ?? "";
        return html`<li>${taskRef(item)}<span class="muted small">${lane}${isDone(item) && lane.toLowerCase() !== "done" ? " (done)" : ""}</span></li>`;
      })}</ul></section>`;
  };
  // Priority, type (when not a plain task), labels and due date, like the desktop card.
  const cardMeta = (task: Task) => {
    const module = display.module ? modules.find((item) => item.id === task.module_id) : undefined;
    return html`<span class="card-meta">${blocked[task.id] ? html`<span class="chip blocked">Blocked</span>` : null}${held(task) ? html`<span class="chip">Held: ${task.agent}</span>` : null}${subtasks.has(task.id) ? subtaskChip(subtasks.get(task.id)!) : null}${display.priority && task.priority !== "none" ? html`<span class="chip prio-${task.priority}">${capital(task.priority)}</span>` : null}${task.kind !== "task" ? html`<span class="chip">${capital(task.kind)}</span>` : null}${module ? html`<span class="chip">${module.name}</span>` : null}${
      display.labels ? labels.filter((label) => task.label_ids.includes(label.id)).map((label) => html`<span class="chip"><span class="chip-dot" aria-hidden="true" style=${`background: ${tokenColor(label.color)}`}></span>${label.name}</span>`) : null}${
      display.due && task.due_date ? html`<span class="due">Due ${dueText(task.due_date)}</span>` : null}</span>`;
  };
  const taskButton = (task: Task) => html`<button type="button" data-task-id=${task.id} draggable=${view === "board" ? "true" : "false"} aria-keyshortcuts="F2 Delete Control+Enter Control+[ Control+] Control+Shift+L"
    @dragstart=${(event: DragEvent) => { if (editing || view !== "board") { event.preventDefault(); return; } draggedTask = task; draggedRow = (event.currentTarget as HTMLElement).closest<HTMLElement>("section")?.dataset.row; event.dataTransfer?.setData("text/plain", task.id); }}
    @dragend=${() => { draggedTask = undefined; }}
    @dragover=${(event: DragEvent) => { if (view === "board" && draggedTask && draggedTask.id !== task.id) { event.preventDefault(); event.stopPropagation(); } }}
    @drop=${(event: DragEvent) => { if (view === "board") void dropOnTask(event, task); }}
    @keydown=${(event: KeyboardEvent) => { void taskKey(event, task); }} @click=${() => openTask(task)} aria-current=${task.id === selectedTask ? "true" : "false"}
    >${display.id ? html`<span class="card-key">${current?.key}-${task.number}</span> ` : null}<span class="card-title">${task.title}</span>${cardMeta(task)}</button>`;
  // The card's "Task actions" menu: one popup, filled for the task it was opened from; priority, type and labels are inline radio/check groups.
  const openMenu = (task: Task, button: HTMLButtonElement) => {
    const wasOpen = menuOwner === button && !taskMenu.hidden;
    closeMenu();
    if (wasOpen || !current) return;
    const project = current;
    const id = `${project.key}-${task.number}`;
    const change = (changes: Record<string, unknown>, done: string) => changeTask(task, changes, done);
    const item = menuItem;
    const names = labels.filter((label) => task.label_ids.includes(label.id)).map((label) => label.name);
    const shown = shownBeside(task, button), at = shown.indexOf(task.id);
    // Move and Lane sit near the top: they are the way to move a card without dragging.
    render(html`${item("Open details", () => openTask(task))}
      ${item("Edit", () => renameTask(task, project))}
      ${item("Rename…", () => renameTask(task, project))}
      ${shown.length > 1 ? menuGroup("Move", html`${at > 0 ? item("Move up", () => moveInLane(task, at - 1, button)) : null}${at < shown.length - 1 ? item("Move down", () => moveInLane(task, at + 1, button)) : null}${
        at > 1 ? item("Move to top", () => moveInLane(task, 0, button)) : null}${at < shown.length - 2 ? item("Move to bottom", () => moveInLane(task, shown.length - 1, button)) : null}`) : null}
      ${menuGroup("Lane", lanes.map((lane) => item(lane.name, () => moveTask(task, lane, expectFocus(view === "board" ? "leave" : "keep", task.id)), task.lane_id === lane.id)))}
      ${isDone(task) ? null : item("Mark done", () => markDone(task))}
      ${held(task) ? item("Release from agent", () => releaseTask(task)) : null}
      ${item(pinned("task", task.id) ? "Unpin" : "Pin", () => togglePin("task", task.id))}
      ${item("Copy ID", () => copyId(task))}
      ${item("Add link…", () => addLinkTo(task.id))}
      ${menuGroup("Priority", ["none", "low", "medium", "high", "urgent"].map((value) => item(capital(value), () => change({ priority: value }, `priority ${value}`), task.priority === value)))}
      ${menuGroup("Type", ["task", "bug", "feature", "improvement"].map((value) => item(capital(value), () => change({ type: value }, `type ${value}`), task.kind === value)))}
      ${labels.length ? menuGroup("Labels", labels.map((label) => {
        const on = task.label_ids.includes(label.id);
        return html`<button type="button" role="menuitemcheckbox" tabindex="-1" aria-checked=${String(on)} @click=${async () => { closeMenu(true); await change({ labels: on ? names.filter((name) => name !== label.name) : [...names, label.name] }, `${on ? "removed" : "added"} label ${label.name}`); }}>${label.name}</button>`;
      })) : null}
      ${item("Archive", () => setArchive(task, false))}
      ${item("Delete…", () => deleteTask(task))}`, taskMenu);
    placeMenu(button, `Task actions for ${id}`, false);
  };
  const menuButton = (task: Task) => html`<button type="button" class="task-menu-button" aria-label=${`Task actions for ${current?.key}-${task.number}`} aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false"
    @click=${(event: Event) => openMenu(task, event.currentTarget as HTMLButtonElement)}
    @keydown=${(event: KeyboardEvent) => {
      if (event.key === "ArrowDown") { event.preventDefault(); openMenu(task, event.currentTarget as HTMLButtonElement); }
      else if (event.key === "Escape") (event.currentTarget as HTMLElement).closest("li")?.querySelector<HTMLElement>("button[data-task-id]")?.focus();
    }}><span aria-hidden="true">…</span></button>`;
  const moveProject = async (project: Project, index: number) => {
    try {
      await call("move_project", { id: project.id, index, expected: projects.map((item) => item.id) });
      $("project-archive-status").textContent = `${project.name} moved.`;
      await refresh(); void syncNow();
      $("projects").querySelector<HTMLElement>(`[data-project-id="${CSS.escape(project.id)}"] .row-menu`)?.focus(); // the row was moved in the DOM
    } catch (error) { $("project-archive-status").textContent = (error as Error).message; }
  };
  // Edit project… opens the project (when it is not the one shown), then its edit dialog; the draft lives in projectEdits so refreshes keep it.
  const editProject = async (project: Project) => {
    if (editing || document.querySelector("dialog[open]")) return;
    if (home || project.id !== projectId) { projectSelectionVersion++; projectId = project.id; selectedTask = ""; setHome(false); setTab("tasks"); $("task-detail").hidden = true; }
    if (!projectEdits.has(project.id)) projectEdits.set(project.id, { name: project.name, key: project.key, notes: project.notes, color: project.color ?? "", icon: project.icon ?? "", baseline: project });
    await refresh();
    editDialog.showModal();
    $("project-editor").querySelector<HTMLInputElement>("input")?.focus();
  };
  const exportProject = async (project: Project) => download(`openboard-${project.key}-${isoDay(0)}.json`, await call("export_project_json", { project_id: project.id }));
  // The row's "..." menu reuses the card menu's popup.
  const openProjectMenu = (project: Project, index: number, button: HTMLButtonElement) => {
    const wasOpen = menuOwner === button && !taskMenu.hidden;
    closeMenu();
    if (wasOpen) return;
    const item = menuItem;
    render(html`${index > 0 ? item("Move up", () => moveProject(project, index - 1)) : null}
      ${index < projects.length - 1 ? item("Move down", () => moveProject(project, index + 1)) : null}
      ${item("Edit project…", () => editProject(project))}
      ${item("Edit theme…", () => openThemeEditor(project))}
      ${item("Export project", () => exportProject(project))}
      ${item("Archive project", () => setProjectArchived(project, true))}
      ${item("Delete project…", () => openDeleteProject(project, button))}`, taskMenu);
    placeMenu(button, `Project actions for ${project.name}`, false);
  };
  // The header's "Project" menu: the current project's commands.
  const openProjectMore = (button: HTMLButtonElement) => {
    const wasOpen = menuOwner === button && !taskMenu.hidden;
    closeMenu();
    if (wasOpen || !current) return;
    const project = current;
    render(html`${menuItem("Edit project…", () => editProject(project))}
      ${menuItem("Edit theme…", () => openThemeEditor(project))}
      ${menuItem("Lanes…", () => openSheet("lanes-dialog"))}
      ${menuItem("Archived tasks…", () => openSheet("archived-dialog"))}
      ${menuItem("Export project", () => exportProject(project))}
      ${menuItem("Archive project", () => setProjectArchived(project, true))}
      ${menuItem("Delete project…", () => openDeleteProject(project, button))}`, taskMenu);
    placeMenu(button, `Project actions for ${project.name}`, false);
  };
  render(repeat(projects, (project) => project.id, (p, index) => html`<li data-project-id=${p.id} style=${`--row: ${tokenColor(p.color)}`}><button type="button" aria-current=${p.id === projectId && !home ? "true" : "false"} aria-keyshortcuts=${ifDefined(index < 9 ? `Alt+${index + 1}` : undefined)}
    @click=${() => { if (!editing) { projectSelectionVersion++; projectId = p.id; selectedTask = ""; setHome(false); $("task-detail").hidden = true; void refresh(); } }}>${projectIcon(p.icon) ? html`<span class="project-icon" aria-hidden="true">${projectIcon(p.icon)}</span>` : html`<span class="project-dot" aria-hidden="true" style=${`background: ${tokenColor(p.color)}`}></span>`}${p.name}</button>
    <button type="button" class="row-menu" aria-label=${`Project actions for ${p.name}`} aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false"
      @click=${(event: Event) => openProjectMenu(p, index, event.currentTarget as HTMLButtonElement)}
      @keydown=${(event: KeyboardEvent) => { if (event.key === "ArrowDown") { event.preventDefault(); openProjectMenu(p, index, event.currentTarget as HTMLButtonElement); } }}><span aria-hidden="true">…</span></button></li>`), $("projects"));
  applyProjectTheme(current);
  const atHome = home || !current;
  $("project-title").textContent = atHome ? greeting(new Date().getHours()) : current.name;
  $("home-date").textContent = new Date().toLocaleDateString(undefined, { weekday: "long", day: "numeric", month: "long", year: "numeric" });
  $("crumbs").hidden = atHome;
  $("crumb-project").textContent = current?.name ?? "";
  // "New task" opens the full form, like the desktop's New Task sheet; Enter in its title creates the task.
  const dialog = $<HTMLDialogElement>("new-task-dialog");
  $<HTMLButtonElement>("new-task").disabled = !current || !lanes.length;
  $("new-task").onclick = () => {
    if (!current || editing) return;
    const project = current;
    const from = document.activeElement; // the New task button, where dialog.close() returns focus
    const submit = async (event: SubmitEvent) => {
      event.preventDefault();
      const form = event.currentTarget as HTMLFormElement;
      const data = new FormData(form);
      const value = (name: string) => String(data.get(name) ?? "").trim();
      const args: Record<string, unknown> = { project: project.key, title: value("title"), notes: String(data.get("notes") ?? ""), status: value("status"), priority: value("priority"), type: value("type") };
      if (settings.addToTop) args.top = true;
      if (value("due")) args.due = value("due");
      if (value("module")) args.module = value("module");
      const picked = data.getAll("labels").map(String);
      if (picked.length) args.labels = picked;
      await whileSubmitting(form, async () => {
        try {
          const made = await call("create_task_with", args);
          expectFocus("show", made.id, from)();
          dialog.close();
          $("board-status").textContent = `${args.title} added.`;
          await refresh(); void syncNow();
        } catch (error) { form.querySelector<HTMLElement>("[role=alert]")!.textContent = (error as Error).message; }
      });
    };
    render(html`<form class="edit-form" @submit=${submit}>
      ${dialogHead("new-task-heading", html`New task in ${project.name}`, dialog)}
      <label>Title <input name="title" required autofocus></label>
      ${notesField("notes-new", "")}
      <div class="edit-grid"><label>Lane <select name="status">${lanes.map((lane) => html`<option value=${lane.name}>${lane.name}</option>`)}</select></label>
      <label>Priority <select name="priority">${["none", "low", "medium", "high", "urgent"].map((value) => html`<option value=${value}>${capital(value)}</option>`)}</select></label>
      <label>Type <select name="type">${["task", "bug", "feature", "improvement"].map((value) => html`<option value=${value}>${capital(value)}</option>`)}</select></label>
      <label>Due date <input name="due" type="date"></label>${duePresets(() => dialog.querySelector<HTMLInputElement>('input[name="due"]'))}
      <label>Module <select name="module"><option value="">None</option>${modules.map((module) => html`<option value=${module.name}>${module.name}</option>`)}</select></label></div>
      <fieldset class="label-picks"><legend>Labels</legend>${labels.length ? labels.map((label) => html`<label><input type="checkbox" name="labels" value=${label.name}><span class="chip-dot" aria-hidden="true" style=${`background: ${tokenColor(label.color)}`}></span>${label.name}</label>`) : html`<p class="muted small">No labels in this project.</p>`}</fieldset>
      <p role="alert"></p><div class="detail-actions"><button type="submit" class="primary">Create task</button><button type="button" @click=${() => dialog.close()}>Cancel</button></div>
    </form>`, dialog);
    // Empty it on close, so each open starts blank and its fields don't shadow the details form's.
    dialog.onclose = () => render(null, dialog);
    dialog.showModal();
  };
  const setProjectArchived = async (project: Project, archived: boolean) => {
    if (archived && (editing || projectEdits.has(project.id))) { $("project-archive-status").textContent = "Finish or cancel your edits first."; return; }
    try {
      await call("set_project_archived", { id: project.id, archived });
      $("project-archive-status").textContent = archived ? `${project.name} archived.` : `${project.name} restored.`;
      await refresh(); void syncNow();
      focusIfLost(() => $("projects").querySelector<HTMLElement>(archived ? 'li > button[aria-current="true"]' : `[data-project-id="${CSS.escape(project.id)}"] > button`) ?? $("home-button"));
    } catch (error) { $("project-archive-status").textContent = (error as Error).message; }
  };
  render(allProjects.filter((project) => project.archived).map((project) => html`<li><span class="row-name">${project.name}</span>
    <button type="button" @click=${() => setProjectArchived(project, false)} aria-label=${`Restore project ${project.name}`}>Restore</button></li>`), $("archived-projects"));
  $("archived-wrap").hidden = !allProjects.some((project) => project.archived);
  // Modules and labels under the projects, off by default as on the desktop; a module opens the Modules tab, a label filters the board.
  $("side-parts").hidden = !(current && settings.sideParts);
  const sideItem = (text: string, action: () => void) => html`<li><button type="button" @click=${action}>${text}</button></li>`;
  const openPart = () => { projectSelectionVersion++; setHome(false); };
  const activeModules = modules.filter((module) => !module.archived);
  render(html`<h2>Modules</h2><ul class="plain" aria-label="Modules in this project">${activeModules.length ? activeModules.map((module) => sideItem(module.name, () => {
      if (editing) return; openPart(); setTab("modules"); void refresh().then(() => $("module-list").querySelector<HTMLButtonElement>(`[data-item-id="${CSS.escape(module.id)}"] button`)?.focus());
    })) : html`<li class="muted small">None</li>`}</ul>
    <h2>Labels</h2><ul class="plain" aria-label="Labels in this project">${labels.length ? labels.map((label) => sideItem(label.name, () => {
      if (editing) return; openPart(); labelFilter.clear(); labelFilter.add(label.id); setTab("tasks"); void refresh();
    })) : html`<li class="muted small">None</li>`}</ul>`, $("side-parts"));
  // Cycle pins (made on the desktop) stay in the store but are not shown; moves count positions among all pins.
  const shown = pins.filter((pin) => pin.kind !== "cycle" && !(pin.kind === "module" && modules.some((module) => module.id === pin.item_id && module.archived)));
  $("pins-section").hidden = !current || !shown.length;
  render(shown.map((pin, index) => {
    const item = pin.kind === "task" ? tasks.find((task) => task.id === pin.item_id) : modules.find((item) => item.id === pin.item_id);
    const name = item ? ("title" in item ? item.title : item.name) : "Unavailable item";
    return html`<li><button type="button" ?disabled=${!item} @click=${() => {
      if (!item) return;
      if (pin.kind === "task") openTask(item as Task);
      else {
        setTab("modules");
        $("module-list").querySelector<HTMLButtonElement>(`[data-item-id="${CSS.escape(pin.item_id)}"] button`)?.focus();
      }
    }}>${name}</button>
    <button type="button" aria-label=${`Move ${name} pin up`} ?disabled=${index === 0} @click=${() => movePin(pin, shown[index - 1])}>Up</button>
    <button type="button" aria-label=${`Move ${name} pin down`} ?disabled=${index === shown.length - 1} @click=${() => movePin(pin, shown[index + 1])}>Down</button>
    ${item ? html`<button type="button" aria-label=${`Unpin ${name}`} @click=${() => togglePin(pin.kind, pin.item_id)}>Unpin</button>` : null}</li>`;
  }), $("pins"));
  const projectMenu = $<HTMLButtonElement>("project-menu");
  projectMenu.hidden = atHome;
  projectMenu.onclick = () => openProjectMore(projectMenu);
  projectMenu.onkeydown = (event) => { if (event.key === "ArrowDown") { event.preventDefault(); openProjectMore(projectMenu); } };
  render(dialogHead("lanes-heading", `Lanes in ${current?.name ?? ""}`, $<HTMLDialogElement>("lanes-dialog"), true), $("lanes-head"));
  render(dialogHead("archived-heading", `Archived tasks in ${current?.name ?? ""}`, $<HTMLDialogElement>("archived-dialog"), true), $("archived-head"));
  render(dialogHead("project-edit-heading", "Edit project", editDialog, true), $("project-edit-head"));
  const projectDraft = current && projectEdits.get(current.id);
  if (editDialog.open && !projectDraft) editDialog.close(); // the project went away (archived or deleted elsewhere)
  render(!current || !projectDraft ? null : html`<form @submit=${async (event: SubmitEvent) => {
    event.preventDefault();
    await whileSubmitting(event.currentTarget as HTMLFormElement, async () => {
      try {
        await call("update_project_fields", { id: current.id, name: projectDraft.name, key: projectDraft.key, notes: projectDraft.notes, color: projectDraft.color, icon: projectDraft.icon,
          expected_name: projectDraft.baseline.name, expected_key: projectDraft.baseline.key, expected_notes: projectDraft.baseline.notes,
          expected_color: projectDraft.baseline.color ?? "", expected_icon: projectDraft.baseline.icon ?? "" });
        editDialog.close(); void syncNow(); // closing drops the draft and refreshes
      } catch (error) { $("project-edit-error").textContent = (error as Error).message; }
    });
  }}>
    <label>Project name <input required .value=${projectDraft.name} @input=${(event: Event) => { projectDraft.name = (event.target as HTMLInputElement).value; }}></label>
    <label>Project key <input required .value=${projectDraft.key} @input=${(event: Event) => { projectDraft.key = (event.target as HTMLInputElement).value; }}></label>
    <label>Project colour <select @change=${(event: Event) => { projectDraft.color = (event.target as HTMLSelectElement).value; }}>
      ${projectDraft.color && !tokens[projectDraft.color] ? html`<option value=${projectDraft.color} selected>${capital(projectDraft.color)}</option>` : null}
      ${Object.keys(tokens).map((token) => html`<option value=${token} ?selected=${(projectDraft.color || "indigo") === token}>${capital(token)}</option>`)}</select></label>
    <label>Project icon <select @change=${(event: Event) => { projectDraft.icon = (event.target as HTMLSelectElement).value; }}>
      <option value="" ?selected=${!projectIcon(projectDraft.icon)}>None (colour dot)</option>
      ${projectDraft.icon && !iconPresets.includes(projectDraft.icon) && projectIcon(projectDraft.icon) ? html`<option value=${projectDraft.icon} selected>${projectIcon(projectDraft.icon)} (current)</option>` : null}
      ${iconPresets.map((icon) => html`<option value=${icon} ?selected=${projectDraft.icon === icon}>${icon}</option>`)}</select></label>
    <label>Project notes <textarea .value=${projectDraft.notes} @input=${(event: Event) => { projectDraft.notes = (event.target as HTMLTextAreaElement).value; }}></textarea></label>
    <div class="detail-actions"><button class="primary">Save project</button><button type="button" @click=${() => editDialog.close()}>Cancel</button></div>
  </form>`, $("project-editor"));
  const manage = async (kind: "lane" | "label" | "module", item: Named, remove: boolean) => {
    const note = $(kind === "lane" ? laneNoteId() : "project-setup-status");
    const args: Record<string, string> = { project_id: projectId, id: item.id, expected_name: item.name };
    const done = async (text: string) => { note.textContent = text; await refresh(); void syncNow(); };
    if (!remove) {
      ask({ heading: `Rename ${kind}`, label: `${capital(kind)} name`, submit: "Rename", value: item.name, run: async (name) => {
        if (name !== item.name) { await call(`rename_${kind}`, { ...args, name }); await done("Renamed."); }
      } });
      return;
    }
    if (kind === "lane") {
      const alternatives = lanes.filter((lane) => lane.id !== item.id);
      if (!alternatives.length) { note.textContent = "There is no other lane to move the tasks to."; return; }
      ask({ heading: `Delete lane “${item.name}”`, label: "Move its tasks to", submit: "Delete lane", options: alternatives.map((lane): [string, string] => [lane.id, lane.name]),
        fallback: () => laneNoteId() === "lane-status" ? $("lane-list").querySelector("button") ?? $("lane-form").querySelector("input") : $("board").querySelector<HTMLElement>(".board-lane-menu"),
        run: async (moveTo) => { await call("delete_lane", { ...args, move_to: moveTo }); propertyDrafts.delete(item.id); propertyBaselines.delete(item.id); await done("Deleted."); } });
      return;
    }
    if (!window.confirm(`Delete ${kind} “${item.name}”? It will be removed from tasks.`)) return;
    try {
      await call(`delete_${kind}`, args);
      propertyDrafts.delete(item.id); propertyBaselines.delete(item.id);
      await done("Deleted.");
    } catch (error) { note.textContent = (error as Error).message; }
  };
  const laneStatusText: Record<string, string> = { todo: "To do", doing: "In progress", done: "Done", backlog: "Backlog" };
  const manageButtons = (kind: "lane" | "label" | "module", item: Named, canDelete = true) => html`
    <button type="button" aria-label=${`Rename ${item.name}`} @click=${() => manage(kind, item, false)}>Rename</button>
    ${canDelete ? html`<button type="button" aria-label=${`Delete ${item.name}`} @click=${() => manage(kind, item, true)}>Delete</button>` : null}`;
  const saveProperty = async (event: SubmitEvent, operation: string, field: string, item: Named, expected: string) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement;
    const value = propertyDrafts.get(item.id) ?? expected;
    const baseline = propertyBaselines.get(item.id) ?? expected;
    await whileSubmitting(form, async () => {
      try {
        if (value !== baseline) await call(operation, { project_id: projectId, id: item.id, expected: baseline, [field]: value });
        propertyDrafts.delete(item.id);
        propertyBaselines.delete(item.id);
        $("project-setup-status").textContent = "Saved.";
        await refresh(); void syncNow();
      } catch (error) { $("project-setup-status").textContent = (error as Error).message; }
    });
  };
  const changed = (id: string, initial: string, event: Event) => {
    if (!propertyBaselines.has(id)) propertyBaselines.set(id, initial);
    propertyDrafts.set(id, (event.target as HTMLInputElement | HTMLSelectElement).value);
  };
  const colors = ["gray", "pink", "indigo", "blue", "green", "orange", "red"];
  const boardLanes = lanes.filter((lane) => lane.status !== "backlog");
  const laneNote = (text: string) => { $(laneNoteId()).textContent = text; };
  const moveLane = async (lane: Lane, index: number, opener: HTMLElement) => {
    try {
      await call("move_lane", { project_id: projectId, id: lane.id, index, expected: lanes.map((item) => item.id) });
      laneNote(`${lane.name} moved.`);
      await refresh(); void syncNow();
      opener.focus(); // its row or column was moved in the DOM
    } catch (error) { laneNote((error as Error).message); }
  };
  const laneStatuses: [string, string][] = [["todo", "To do"], ["doing", "In progress"], ["done", "Done"]];
  const setLaneStatus = async (lane: Lane, status: string) => {
    if (status === lane.status) return;
    try {
      await call("set_lane_status", { project_id: projectId, id: lane.id, expected: lane.status, status });
      laneNote(`${lane.name} is now ${laneStatuses.find(([value]) => value === status)?.[1]}.`);
      await refresh(); void syncNow();
      focusIfLost(() => $("board").querySelector<HTMLElement>(".board-lane-menu")); // a lane set to Done can collapse or hide
    } catch (error) { laneNote((error as Error).message); }
  };
  // The per-lane "…" menu, in the card menu's popup; the Backlog lane can only be renamed.
  const openLaneMenu = (lane: Lane, button: HTMLButtonElement) => {
    const wasOpen = menuOwner === button && !taskMenu.hidden;
    closeMenu();
    if (wasOpen) return;
    const at = boardLanes.indexOf(lane), board = at >= 0;
    render(html`${menuItem("Rename…", () => manage("lane", lane, false))}
      ${document.querySelector("dialog[open]") ? null : menuItem("Add lane…", () => openSheet("lanes-dialog"))}
      ${at > 0 ? menuItem("Move left", () => moveLane(lane, at - 1, button)) : null}
      ${board && at < boardLanes.length - 1 ? menuItem("Move right", () => moveLane(lane, at + 1, button)) : null}
      ${board ? menuGroup("Status", laneStatuses.map(([value, text]) => menuItem(text, () => setLaneStatus(lane, value), lane.status === value))) : null}
      ${board ? menuItem("Delete lane…", () => manage("lane", lane, true)) : null}`, taskMenu);
    placeMenu(button, `Lane actions for ${lane.name}`, false);
  };
  render(repeat(lanes, (lane) => lane.id, (lane) => html`<li data-lane-id=${lane.id}><span class="row-name">${lane.name}</span><span class="muted small">${laneStatusText[lane.status] ?? lane.status}</span>
    <button type="button" class="lane-menu" aria-label=${`Lane actions for ${lane.name}`} aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false"
      @click=${(event: Event) => openLaneMenu(lane, event.currentTarget as HTMLButtonElement)}
      @keydown=${(event: KeyboardEvent) => { if (event.key === "ArrowDown") { event.preventDefault(); openLaneMenu(lane, event.currentTarget as HTMLButtonElement); } }}><span aria-hidden="true">…</span></button></li>`), $("lane-list"));
  render(labels.map((label) => html`<li><span class="row-name"><span class="chip-dot" aria-hidden="true" style=${`background: ${tokenColor(label.color)}`}></span>${label.name}</span> ${manageButtons("label", label)}
    <form @submit=${(event: SubmitEvent) => saveProperty(event, "set_label_color", "color", label, label.color)}>
      <label>Color for ${label.name} <select .value=${propertyDrafts.get(label.id) ?? label.color} @change=${(event: Event) => changed(label.id, label.color, event)}>
        ${colors.includes(label.color) ? null : html`<option value=${label.color} ?selected=${(propertyDrafts.get(label.id) ?? label.color) === label.color}>${label.color}</option>`}
        ${colors.map((color) => html`<option value=${color} ?selected=${(propertyDrafts.get(label.id) ?? label.color) === color}>${capital(color)}</option>`)}</select></label><button>Save color</button></form></li>`), $("label-list"));
  const moduleRow = (module: Module) => html`<li data-item-id=${module.id}><span class="row-name">${module.name}</span> ${manageButtons("module", module)}
    ${module.archived ? null : html`<button type="button" aria-label=${`${pinned("module", module.id) ? "Unpin" : "Pin"} ${module.name}`} @click=${() => togglePin("module", module.id)}>${pinned("module", module.id) ? "Unpin" : "Pin"}</button>`}
    <button type="button" aria-label=${`${module.archived ? "Restore" : "Archive"} ${module.name}`} @click=${() => setModuleArchived(module, !module.archived)}>${module.archived ? "Restore" : "Archive"}</button>
    <form @submit=${(event: SubmitEvent) => saveProperty(event, "set_module_description", "description", module, module.description)}>
      <label>Description for ${module.name} <input .value=${propertyDrafts.get(module.id) ?? module.description} @input=${(event: Event) => changed(module.id, module.description, event)}></label><button>Save description</button></form></li>`;
  const archivedModules = modules.filter((module) => module.archived);
  render(repeat(activeModules, (module) => module.id, moduleRow), $("module-list"));
  render(repeat(archivedModules, (module) => module.id, moduleRow), $("archived-module-list"));
  $("archived-modules").hidden = !archivedModules.length;
  $("archived-modules").querySelector("summary")!.textContent = `Archived (${archivedModules.length})`;
  const activeTask = document.activeElement instanceof HTMLButtonElement && document.activeElement.closest("#board, #tasks")
    ? document.activeElement : null;
  const activeTaskId = activeTask?.dataset.taskId;
  // List: rows under a focusable header per lane, as on the desktop; empty lanes are not drawn, the backlog follows the Display setting.
  const doneState = doneStateOf(projectId);
  const listGroups = lanes.filter((lane) => (display.backlog || lane.status !== "backlog") && !(lane.status === "done" && doneState === "hidden")).map((lane) => ({ lane, items: visibleTasks.filter((task) => task.lane_id === lane.id) })).filter((group) => group.items.length);
  render(view === "list" ? repeat(listGroups, (group) => group.lane.id, ({ lane, items }) => html`<li data-lane-id=${lane.id}>
    <h2 tabindex="-1" aria-label=${`${lane.name}, ${items.length} ${items.length === 1 ? "task" : "tasks"}${lane.status === "done" && doneState === "collapsed" ? ", collapsed. Press Enter to expand" : ""}`} data-collapsed=${ifDefined(lane.status === "done" && doneState === "collapsed" ? "" : undefined)} @keydown=${listKey}>${lane.name}<span class="muted">${items.length}</span></h2>
    ${lane.status === "done" && doneState === "collapsed" ? null : html`<ul>${repeat(items, (task) => task.id, (task) => html`<li class="task-row">${taskButton(task)}${menuButton(task)}</li>`)}</ul>`}</li>`) : [], $("tasks"));
  $("board").classList.toggle("compact", display.compact);
  const rail = (lane: Lane) => lane.status === "done" && doneState === "collapsed";
  const shownLanes = lanes.filter((lane) => (display.backlog || lane.status !== "backlog") && !(lane.status === "done" && doneState === "hidden"));
  const laneCell = (lane: Lane, row?: SwimRow) => {
    const cellTasks = visibleTasks.filter((task) => task.lane_id === lane.id && (!row || inRow(task, row)));
    return html`<section data-lane-id=${lane.id} data-row=${ifDefined(row?.key)} class=${rail(lane) ? "rail" : ""}
    @dragover=${(event: DragEvent) => { if (draggedTask && tasks.some((task) => task.id === draggedTask?.id) && (draggedTask.lane_id !== lane.id || row)) event.preventDefault(); }}
    @drop=${(event: DragEvent) => { const task = draggedTask; draggedTask = undefined; if (task && tasks.some((item) => item.id === task.id)) { event.preventDefault(); void (row ? dropToCell(task, lane, row.key) : moveTask(task, lane)); } }}>${rail(lane) ? html`<button type="button" class="rail-button" aria-expanded="false" @click=${async () => { setDoneState("expanded"); await refresh(); document.querySelector<HTMLElement>(`#board section[data-lane-id="${CSS.escape(lane.id)}"] h2`)?.focus(); }}>${lane.name}, ${cellTasks.length} ${cellTasks.length === 1 ? "task" : "tasks"}</button>` : html`<h2 tabindex="-1" aria-label=${ifDefined(row ? `${lane.name}, ${row.title}, ${cellTasks.length} ${cellTasks.length === 1 ? "task" : "tasks"}` : undefined)}>${lane.name} <span class="muted" aria-hidden="true">${cellTasks.length}</span></h2>
    <button type="button" class="lane-menu board-lane-menu" tabindex="-1" aria-label=${`Lane actions for ${lane.name}${row ? `, ${row.title}` : ""}`} aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false"
      @click=${(event: Event) => openLaneMenu(lane, event.currentTarget as HTMLButtonElement)}
      @keydown=${laneKey}><span aria-hidden="true">…</span></button><ul>
    ${repeat(cellTasks, (task) => task.id, (task) => html`<li>${taskButton(task)}${menuButton(task)}</li>`)}</ul>`}</section>`;
  };
  $("board").classList.toggle("swimlanes", swimRows.length > 0);
  render(view !== "board" ? [] : swimRows.length ? repeat(swimRows, (row) => row.key, (row) => { const count = visibleTasks.filter((task) => inRow(task, row)).length;
    return html`<div class="swim-row" role="group" aria-label=${`${row.title}, ${count} ${count === 1 ? "task" : "tasks"}`}><div class="swim-title" aria-hidden="true">${row.title} <span class="muted">${count}</span></div>
      <div class="swim-cells">${repeat(shownLanes, (lane) => lane.id, (lane) => laneCell(lane, row))}</div></div>`; })
    : repeat(shownLanes, (lane) => lane.id, (lane) => laneCell(lane)), $("board"));
  if (activeTaskId && !activeTask?.isConnected && document.activeElement === document.body) {
    const container = $(view === "list" ? "tasks" : "board");
    container.querySelector<HTMLButtonElement>(`button[data-task-id="${CSS.escape(activeTaskId)}"]`)?.focus();
  }
  syncRoving();
  if (pendingFocus) {
    const { kind, at, from, target, lane, laneAt, self } = pendingFocus; pendingFocus = undefined;
    const now = document.activeElement;
    // Focus is free to take when it fell to the page, or still sits where the command started (the button that opened a dialog, the Restore button).
    if (Date.now() - at < 2000 && (!now || now === document.body || !now.isConnected || (kind !== "keep" && now === from))) {
      const task = target ? tasks.find((item) => item.id === target || `${current?.key}-${item.number}` === target) : undefined;
      const container = $(view === "list" ? "tasks" : "board");
      // A card that did not leave its place (Mark done in the List) keeps focus.
      const stayed = self ? container.querySelector<HTMLElement>(`button[data-task-id="${CSS.escape(self)}"]`) : null;
      const place = stayed && (view === "list" || stayed.closest<HTMLElement>("section")?.dataset.laneId === lane) ? stayed
        : task ? container.querySelector<HTMLElement>(`button[data-task-id="${CSS.escape(task.id)}"]`)
        : kind === "leave" ? (view === "list" // an emptied group is not drawn: the next group's header, else the last one's
          ? container.querySelector<HTMLElement>(`[data-lane-id="${CSS.escape(lane ?? "")}"] h2`) ?? Array.from(container.querySelectorAll<HTMLElement>("h2")).at(Math.min(laneAt ?? 0, container.children.length - 1)) ?? $("new-task")
          : container.querySelector<HTMLElement>(`section[data-lane-id="${CSS.escape(lane ?? "")}"] h2`)) : null;
      place?.focus();
    }
  }
  render(archived.length ? archived.map((task) => html`<li><span class="row-name">${current?.key}-${task.number} ${task.title}</span>
    <button type="button" @click=${async () => { await setArchive(task, true); $("archived-status").textContent = `${task.title} restored.`; focusIfLost(() => $("archived-tasks").querySelector("button") ?? $("archived-heading")); }} aria-label=${`Restore ${task.title}`}>Restore</button></li>`)
    : html`<li class="muted small">No archived tasks.</li>`, $("archived-tasks"));
  $("tasks").hidden = view !== "list";
  $("board").hidden = view !== "board";
  $("list-view").setAttribute("aria-pressed", String(view === "list"));
  $("board-view").setAttribute("aria-pressed", String(view === "board"));
  // Overview, as the desktop's OverviewPage: counts, progress, due soon, recently completed, and labels and modules with done counts.
  const open = tasks.filter((item) => !doneLanes.has(item.lane_id));
  const finished = tasks.length - open.length;
  const percent = tasks.length ? Math.round(100 * finished / tasks.length) : 0;
  const rows = (items: Task[], empty: string, showDue = false) => items.length ? html`<ul class="plain rows">${items.map((item) => html`<li><button type="button" class="due-row" @click=${() => { setTab("tasks"); openTask(item); }}><span class="card-key">${current?.key}-${item.number}</span> ${item.title}${showDue && item.due_date ? ` · ${item.due_date < today ? "Overdue · " : ""}${dueText(item.due_date)}` : ""}</button></li>`)}</ul>` : html`<p class="muted small">${empty}</p>`;
  const groups = (items: (Named & { match: (item: Task) => boolean })[], empty: string, pick: (id: string) => void) => items.length ? html`<ul class="plain rows">${items.map((group) => {
    const members = tasks.filter(group.match);
    return html`<li><button type="button" class="due-row" @click=${() => pick(group.id)}>${group.name} · ${members.filter((item) => doneLanes.has(item.lane_id)).length}/${members.length} done</button></li>`;
  })}</ul>` : html`<p class="muted small">${empty}</p>`;
  const stat = (name: string, value: number) => html`<div><dt>${name}</dt><dd>${value}</dd></div>`;
  const byName = <T extends Named>(items: T[]) => [...items].sort((a, b) => a.name.localeCompare(b.name));
  render(current && tab === "overview" ? html`<p class="muted">${current.key} · project overview</p>${current.notes ? html`<p class="overview-notes">${current.notes}</p>` : null}
    <dl class="stats">${stat("Open", open.length)}${stat("In progress", open.filter((item) => lanes.find((lane) => lane.id === item.lane_id)?.status === "doing").length)}
      ${stat("Overdue", open.filter((item) => item.due_date && item.due_date < today).length)}${stat("Done", finished)}</dl>
    <div class="progress"><label for="overview-progress">Progress</label><progress id="overview-progress" max="100" .value=${percent}></progress><span class="muted small">${percent}% complete · ${tasks.length} total</span></div>
    <div class="overview-grid">
      <section><h2 id="ov-due">Due soon</h2>${rows(open.filter((item) => item.due_date && item.due_date <= weekOut).sort((a, b) => a.due_date!.localeCompare(b.due_date!)).slice(0, 8), "Nothing due in the next 7 days.", true)}</section>
      <section><h2 id="ov-done">Recently completed</h2>${rows(tasks.filter((item) => doneLanes.has(item.lane_id)).sort((a, b) => (b.completed_at ?? 0) - (a.completed_at ?? 0)).slice(0, 8), "Nothing finished yet.")}</section>
      <section><h2 id="ov-labels">Labels</h2>${groups(byName(labels).map((label) => ({ ...label, match: (item: Task) => item.label_ids.includes(label.id) })), "No labels yet.",
        (id) => { setTab("tasks"); if (labelFilter.has(id)) labelFilter.delete(id); else labelFilter.add(id); void refresh(); })}</section>
      <section><h2 id="ov-modules">Modules</h2>${groups(byName(modules).map((module) => ({ ...module, match: (item: Task) => item.module_id === module.id })), "No modules yet.",
        (id) => { setTab("tasks"); moduleFilter = id; void refresh(); })}</section>
    </div>` : null, $("tab-overview"));
  const task = tasks.find((t) => t.id === selectedTask);
  const [links, history, outside]: [Link[], TaskChange[], OutsideLink[]] = task && !editing
    ? await Promise.all([call("links", { id: task.id }), call("task_history", { id: task.id }), call("outside_links", { id: task.id })]) : [[], [], []];
  if (version !== refreshVersion) return;
  // Adding takes the target's display id; removing takes the link's own id (it may point either way).
  const changeLink = async (args: { kind: string; target: string } | { link_id: string }) => {
    if (!task || !current) return;
    try {
      const id = `${current.key}-${task.number}`;
      await call("link_id" in args ? "unlink_task" : "link_task", { id, ...args });
      linkTarget = ""; linkError = "";
      await refresh(); void syncNow();
    } catch (error) { linkError = (error as Error).message; await refresh(); }
  };
  // A restore is a new edit that wins over other devices (the core's rule); the list redraws, so focus returns to its summary if it was lost.
  const seenSeq = Math.max(0, ...history.map((entry) => entry.seq ?? 0));
  const restoreChange = async (change: TaskChange) => {
    if (!task || editing || change.seq === undefined) return;
    try {
      await call("restore_change", { change: `t${change.seq}`, seen: seenSeq });
      panelNote = { id: task.id, text: `Restored ${change.field}.`, error: "" };
      await refresh(); void syncNow();
    } catch (error) { panelNote = { id: task.id, text: "", error: `Could not restore: ${(error as Error).message}` }; await refresh(); }
    focusIfLost(() => document.querySelector<HTMLElement>("#task-history summary"));
  };
  const copyValue = async (value: string, label = value) => {
    if (!task) return;
    let text = `Copied ${label}.`;
    try { await navigator.clipboard.writeText(value); } catch { text = `Could not copy. The ID is ${value}.`; }
    panelNote = { id: task.id, text, error: "" };
    document.querySelector(".autosave-status")!.textContent = text; // no redraw: it would drop focus from the button
  };
  const moveTaskEdge = async (edge: "top" | "bottom") => {
    if (!task || !current || editing) return;
    try {
      await call("move_task_edge", { project_id: current.id, lane_id: task.lane_id, id: task.id, edge,
        expected: tasks.filter((item) => item.lane_id === task.lane_id).map((item) => item.id) });
      $("board-status").textContent = `${task.title} moved to the ${edge} of its lane.`;
      await refresh(); void syncNow();
    } catch (error) { $("board-status").textContent = `Could not reorder task: ${(error as Error).message}`; }
  };
  // The panel's pickers save on change through the same conflict-checked call as Edit task. Saves run one after another, each against the task as the last save left it.
  let base = task as Task;
  const pick = (shown: Task, changes: Record<string, unknown>, text: string) => { pickQueue = pickQueue.then(async () => {
    if (!current || editing) return;
    try {
      await call("agent_update_task", { project_id: current.id, task_uuid: shown.id, expected: base, changes: { id: `${current.key}-${shown.number}`, ...changes } });
      base = (await call("tasks", { project_id: current.id }) as Task[]).find((item) => item.id === shown.id) ?? base;
      panelNote = { id: shown.id, text: `${text}.`, error: "" };
      await refresh(); void syncNow();
    } catch (error) { panelNote = { id: shown.id, text: "", error: `Could not update task: ${(error as Error).message}` }; await refresh(); } // refresh puts the pickers back to what is stored
  }); };
  // A typed date can pass through valid values on the way (year 0002 while typing 2026), so typing waits for a pause; leaving the field, a preset or the calendar saves at once.
  const dueChanged = (shown: Task, event: Event, leaving = false) => {
    const input = event.target as HTMLInputElement;
    clearTimeout(dueTimer);
    if (input.validity.badInput || input.value === (base.due_date ?? "")) return; // half-typed, or nothing new
    const save = () => pick(shown, { due: input.value }, input.value ? `Due date set to ${dueText(input.value)}` : "Due date cleared");
    if (leaving || !event.isTrusted || document.activeElement !== input) save(); else dueTimer = window.setTimeout(save, 800);
  };
  const openLabels = (shown: Task, button: HTMLButtonElement) => {
    const chosen = new Set(shown.label_ids);
    openToolbarMenu(button, `Labels for ${current?.key}-${shown.number}`, () => labels.map((label) => checkItem(label.name, chosen.has(label.id), () => {
      const on = chosen.has(label.id);
      if (on) chosen.delete(label.id); else chosen.add(label.id);
      pick(shown, { labels: labels.filter((item) => chosen.has(item.id)).map((item) => item.name) }, `${on ? "Removed" : "Added"} label ${label.name}`);
    })));
  };
  // The details panel's "More" menu: the card menu's commands that are not inline here. Focus falls back to the board when the task leaves it.
  const boardFocus = () => $(view === "list" ? "tasks" : "board").querySelector<HTMLElement>("button[data-task-id]") ?? $("new-task");
  const openMore = (button: HTMLButtonElement) => {
    const wasOpen = menuOwner === button && !taskMenu.hidden;
    closeMenu();
    if (wasOpen || !task) return;
    render(html`${menuItem("Copy ID", () => copyId(task))}
      ${menuItem(pinned("task", task.id) ? "Unpin task" : "Pin task", () => togglePin("task", task.id))}
      ${menuItem("Archive task", async () => { await setArchive(task, false); focusIfLost(boardFocus); })}
      ${menuItem("Move to top of lane", () => moveTaskEdge("top"))}
      ${menuItem("Move to bottom of lane", () => moveTaskEdge("bottom"))}
      ${menuItem("Delete task…", async () => { await deleteTask(task); focusIfLost(boardFocus); })}`, taskMenu);
    placeMenu(button, `More actions for ${current?.key}-${task.number}`, false);
  };
  // What the palette (Ctrl+K) can do with this project and this task, through the closures above.
  const here = current;
  palette.project = here ? [
    { name: "Edit project…", run: () => editProject(here) }, { name: "Edit theme…", run: () => openThemeEditor(here) }, { name: "Lanes…", run: () => openSheet("lanes-dialog") }, { name: "Archived tasks…", run: () => openSheet("archived-dialog") },
    { name: "Export project", run: () => exportProject(here) }, { name: "Archive project", run: () => setProjectArchived(here, true) },
    // Refresh before focusing: it lifts inert from <main> when the panel was open.
    { name: "New module…", run: async () => { selectedTask = ""; $("task-detail").hidden = true; setTab("modules"); await refresh(); $("module-form").querySelector("input")?.focus(); } }] : [];
  palette.task = (id) => {
    const item = tasks.find((candidate) => candidate.id === id);
    if (!item || !here) return [];
    const at = lanes.findIndex((lane) => lane.id === item.lane_id);
    return [
      ...(isDone(item) ? [] : [{ name: "Mark done", keys: "Ctrl+Enter", run: () => markDone(item) }]),
      ...(held(item) ? [{ name: "Release task from agent", run: () => releaseTask(item) }] : []),
      { name: "Edit task", keys: "F2", run: () => renameTask(item, here) },
      { name: pinned("task", item.id) ? "Unpin task" : "Pin task", run: () => togglePin("task", item.id) },
      { name: "Add link…", keys: "Ctrl+Shift+L", run: () => addLinkTo(item.id) },
      ...(lanes[at + 1] ? [{ name: "Move to next lane", keys: "Ctrl+]", run: () => moveTask(item, lanes[at + 1]) }] : []),
      ...(lanes[at - 1] ? [{ name: "Move to previous lane", keys: "Ctrl+[", run: () => moveTask(item, lanes[at - 1]) }] : []),
      { name: "Copy ID", run: () => copyId(item) }, { name: "Archive task", run: () => setArchive(item, false) }, { name: "Delete task…", keys: "Delete", run: () => deleteTask(item) },
      // Last, so Enter on a short query still picks the commands above.
      ...lanes.filter((lane) => lane.id !== item.lane_id).map((lane) => ({ name: `Move task to ${lane.name}`, run: () => moveTask(item, lane) })),
      ...priorities.filter((value) => value !== item.priority).map((value) => ({ name: `Set task priority to ${capital(value)}`, run: () => changeTask(item, { priority: value }, `priority ${value}`) }))];
  };
  if (!editing) $("task-detail").hidden = !task;
  if (!editing) render(task ? html`<div class="detail-head">
      <p class="muted small">${current?.key}-${task.number} · ${capital(task.kind)}</p>
      ${closeButton(() => { void closeDetails(task.id); })}
    </div>
    <h2 id="task-heading" tabindex="-1">${task.title}</h2>
    <dl>
    ${parentRow(task)}
    <dt><label for="pick-lane">Lane</label></dt><dd><select id="pick-lane" @change=${(event: Event) => { const lane = lanes.find((item) => item.id === (event.target as HTMLSelectElement).value); if (lane) pick(task, { status: lane.name }, `Lane set to ${lane.name}`); }}>
      ${lanes.map((lane) => html`<option value=${lane.id} .selected=${live(lane.id === task.lane_id)}>${lane.name}</option>`)}</select></dd>
    <dt><label for="pick-priority">Priority</label></dt><dd><select id="pick-priority" @change=${(event: Event) => { const value = (event.target as HTMLSelectElement).value; pick(task, { priority: value }, `Priority set to ${capital(value)}`); }}>
      ${priorities.map((value) => html`<option value=${value} .selected=${live(value === task.priority)}>${capital(value)}</option>`)}</select></dd>
    <dt><label for="pick-type">Type</label></dt><dd><select id="pick-type" @change=${(event: Event) => { const value = (event.target as HTMLSelectElement).value; pick(task, { type: value }, `Type set to ${capital(value)}`); }}>
      ${kinds.map((value) => html`<option value=${value} .selected=${live(value === task.kind)}>${capital(value)}</option>`)}</select></dd>
    <dt><label for="pick-due">Due</label></dt><dd><input id="pick-due" type="date" .value=${live(task.due_date ?? "")} @change=${(event: Event) => dueChanged(task, event)} @focusout=${(event: Event) => dueChanged(task, event, true)}>
      ${duePresets(() => $<HTMLInputElement>("pick-due"))}</dd>
    <dt id="pick-labels-label">Labels</dt><dd>${labels.length ? html`<button type="button" id="pick-labels" class="menu-button" aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false" aria-labelledby="pick-labels-label pick-labels"
        @click=${(event: Event) => openLabels(task, event.currentTarget as HTMLButtonElement)}
        @keydown=${(event: KeyboardEvent) => { if (event.key === "ArrowDown") { event.preventDefault(); openLabels(task, event.currentTarget as HTMLButtonElement); } }}>${labels.some((label) => task.label_ids.includes(label.id))
          ? html`<span class="chips">${labels.filter((label) => task.label_ids.includes(label.id)).map((label) => html`<span class="chip"><span class="chip-dot" aria-hidden="true" style=${`background: ${tokenColor(label.color)}`}></span>${label.name}</span>`)}</span>` : "None"} <span aria-hidden="true">▾</span></button>`
        : html`<span class="muted">No labels in this project.</span>`}</dd>
    <dt><label for="pick-module">Module</label></dt><dd><select id="pick-module" @change=${(event: Event) => { const module = modules.find((item) => item.id === (event.target as HTMLSelectElement).value); pick(task, { module: module?.name ?? "" }, module ? `Module set to ${module.name}` : "Module cleared"); }}>
      <option value="">None</option>${modules.map((module) => html`<option value=${module.id} .selected=${live(module.id === task.module_id)}>${module.name}</option>`)}</select></dd>
    ${held(task) ? html`<dt>Agent</dt><dd>Held by ${task.agent} (${task.agent_session}) <button type="button" class="small" aria-label="Release task from agent" @click=${() => { void releaseTask(task); }}>Release</button></dd>` : null}
    <dt>Created</dt><dd>${timeText(task.created_at)}</dd>
    ${task.completed_at != null ? html`<dt>Completed</dt><dd>${timeText(task.completed_at)}</dd>` : null}
    ${task.commit_id ? html`<dt>Commit</dt><dd><code>${task.commit_id.slice(0, 7)}</code>${task.commit_date ? `, ${dueText(task.commit_date.slice(0, 10))}` : ""}
      <button type="button" class="small" aria-label="Copy full commit ID" @click=${() => { void copyValue(task.commit_id!, "commit ID"); }}>Copy</button></dd>` : null}
    </dl>
    <p class="autosave-status muted small" role="status">${panelNote.id === task.id ? panelNote.text : ""}</p>
    <p class="small" role="alert">${panelNote.id === task.id ? panelNote.error : ""}</p>
    <section class="detail-section"><div class="notes-head"><h3 id="notes-heading">Notes</h3>${notesEdit?.id === task.id ? null
      : html`<button type="button" id="edit-notes" class="small" @click=${() => { void startNotes(task, current!); }}>${task.notes ? "Edit notes" : "Add notes"}</button>`}</div>
      ${notesEdit?.id === task.id ? notesEditor(notesEdit) : notesView(task, current!)}</section>
    ${subtaskSection(task)}
    <details id="task-links" class="detail-section" ?open=${links.length > 0 || outside.length > 0}><summary>Links</summary>
      ${links.length ? html`<ul class="plain rows">${links.map((link) => {
        const target = link.kind === "evidence" ? link.target_ref : link.display_id;
        const relation = link.kind === "blocks" && link.direction === "in" ? "Blocked by" : capital(link.kind);
        return html`<li><span class="row-name"><span class="muted small">${relation}</span> ${target} ${link.title}</span>
          <button type="button" class="small" aria-label=${`Remove link to ${target}`} @click=${() => changeLink({ link_id: link.id })}>Remove</button></li>`;
      })}</ul>` : html`<p class="muted small">No links.</p>`}
      ${outside.length ? html`<h4 class="muted small">Outside</h4><ul class="plain rows" aria-label="Outside links">${outside.map((link) => html`<li><span class="row-name">${link.connector}: ${webUrl(link.url)
          ? html`<a href=${webUrl(link.url)!} target="_blank" rel="noopener noreferrer">${link.outside_id}<span class="sr-only"> (opens in a new tab)</span></a>` : link.outside_id}</span>
          <button type="button" class="small" aria-label=${`Copy ID ${link.outside_id}`} @click=${() => { void copyValue(link.outside_id); }}>Copy ID</button></li>`)}</ul>` : null}
      <form class="link-form" @submit=${(event: SubmitEvent) => { event.preventDefault(); void changeLink({ kind: linkKind, target: linkTarget }); }}>
        <label>Link type <select .value=${linkKind} @change=${(event: Event) => { linkKind = (event.target as HTMLSelectElement).value; }}>
          <option value="blocks">Blocks</option><option value="relates">Relates</option><option value="evidence">Evidence</option></select></label>
        <label>Link target <input id="link-target" .value=${live(linkTarget)} placeholder=${linkKind === "evidence" ? "URL or path" : `${current?.key}-1`} @input=${(event: Event) => { linkTarget = (event.target as HTMLInputElement).value; }} required></label>
        <button type="submit">Add link</button><span role="alert">${linkError}</span>
      </form>
    </details>
    <details id="task-history" class="detail-section" ?open=${history.length > 0}><summary>History</summary>
      ${history.length ? html`<ol class="history">${history.map((change) => {
        const when = new Date(change.at);
        const source = historySource(change);
        return html`<li>${Number.isFinite(when.getTime()) ? html`<time class="muted small" datetime=${when.toISOString()}>${when.toLocaleString()}</time>` : html`<span class="muted small">Unknown date</span>`}
          <div><strong>${change.field}</strong> ${change.old_value ? html`${historyValue(change.field, change.old_value)} → ` : null}${historyValue(change.field, change.new_value)}</div>
          ${source ? html`<span class="history-source small ${change.outcome === "older" || change.outcome === "refused" ? "not-applied" : "muted"}">${source}</span>` : null}
          ${change.seq && change.field !== "created" ? html`<button type="button" class="small" aria-label=${`Restore this value: ${change.field}, ${Number.isFinite(when.getTime()) ? when.toLocaleString() : "unknown date"}`} @click=${() => { void restoreChange(change); }}>Restore this value</button>` : null}</li>`;
      })}</ol>` : html`<p class="muted small">No history yet.</p>`}
    </details>
    <div class="detail-actions">
      <button type="button" class="primary" @click=${() => editTask(task, current!)}>Edit task</button>
      ${isDone(task) ? null : html`<button type="button" @click=${async () => { await markDone(task); focusIfLost(() => $("task-detail").querySelector("button.primary")); }}>Mark done</button>`}
      <button type="button" class="menu-button" aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false" @click=${(event: Event) => openMore(event.currentTarget as HTMLButtonElement)}
        @keydown=${(event: KeyboardEvent) => { if (event.key === "ArrowDown") { event.preventDefault(); openMore(event.currentTarget as HTMLButtonElement); } }}>More <span aria-hidden="true">▾</span></button>
    </div>` : null, $("task-detail"));
  drawPreview();
  syncDrawer();
  if (focusPanel) {
    const { from } = focusPanel; focusPanel = undefined;
    const now = document.activeElement;
    if (task && !editing && (!now || now === document.body || now === from || !now.isConnected)) $("task-heading").focus();
  }
  if (home || !current) await renderHome(projects, version);
  $("status").textContent = `${routeNote ? `${routeNote} · ` : ""}${projects.length} ${projects.length === 1 ? "project" : "projects"}${home ? "" : `, ${tasks.length} ${tasks.length === 1 ? "task" : "tasks"}`}`;
  [routeProject, routeTask] = home ? [undefined, undefined] : [current, task];
  syncHash();
  if ($<HTMLInputElement>("search").value.trim()) void search();
  if (first) {
    first = false;
    $("status").dataset.firstList = String(Math.round(performance.now()));
  }
}

// Web addresses: #/ is Home, #/p/KEY[/board|list|modules|labels|overview], #/t/KEY-12. Only the fragment changes, so they work at a site root and in a subfolder.
let routeNote = "";
let restoring = true; // the next address write replaces the history entry (a restore); later ones add one (the user moved)
let routeProject: Project | undefined;
let routeTask: Task | undefined;
function syncHash() {
  const [project, task] = [routeProject, routeTask];
  const key = project && encodeURIComponent(project.key);
  const wanted = !project ? "#/" : task && tab === "tasks" ? `#/t/${key}-${task.number}` : `#/p/${key}/${tab === "tasks" ? view : tab}`;
  if (wanted !== location.hash) {
    if (!restoring) routeNote = "";
    history[restoring ? "replaceState" : "pushState"](null, "", wanted);
  }
  restoring = false;
  const sections = { overview: "Overview", tasks: "Board", modules: "Modules", labels: "Labels" };
  document.title = `${!project ? "Home" : task && tab === "tasks" ? `${project.key}-${task.number} ${task.title}` : `${sections[tab]} · ${project.name}`} · OpenBoard`;
}
async function openHash() {
  const route = location.hash.match(/^#\/(?:p\/([^/]+)(?:\/(board|list|modules|labels|overview))?|t\/([^/]+)-(\d+))?$/);
  if (!route || editing) return; // no address of ours: the remembered project stands
  const [, pKey, part, tKey, number] = route;
  let key: string;
  try { key = decodeURIComponent(pKey ?? tKey ?? ""); } catch { return; }
  restoring = true; routeNote = ""; projectSelectionVersion++;
  const project = key ? (await call("projects") as Project[]).find((item) => item.key.toLowerCase() === key.toLowerCase()) : undefined;
  if (!project) { if (key) routeNote = `No project ${key}`; setHome(true); return; }
  projectId = project.id; selectedTask = ""; setHome(false);
  $("task-detail").hidden = true;
  if (number) {
    const task = (await call("tasks", { project_id: project.id }) as Task[]).find((item) => item.number === Number(number));
    if (task) { selectedTask = task.id; askPanelFocus(); } else routeNote = `No task ${project.key}-${number}`;
    setTab("tasks");
  } else if (part === "board" || part === "list") {
    view = part; layouts[project.id] = part; setUi("layouts", JSON.stringify(layouts)); setTab("tasks");
  } else if (part) setTab(part === "overview" || part === "modules" || part === "labels" ? part : "tasks");
}

// As on the desktop: no remote images (show the alt text), and only http(s) links, opened in a new tab.
function cleanNotes(node: HTMLElement) {
  node.querySelectorAll("img").forEach((image) => image.replaceWith(image.alt));
  node.querySelectorAll("a").forEach((link) => {
    if (!/^https?:/i.test(link.getAttribute("href") ?? "")) link.replaceWith(...link.childNodes);
    else { link.target = "_blank"; link.rel = "noopener noreferrer"; }
  });
}
// Unix milliseconds as a local <time>; History also draws records with a bad date.
function timeText(at: number) {
  const when = new Date(at);
  return Number.isFinite(when.getTime()) ? html`<time datetime=${when.toISOString()}>${when.toLocaleString()}</time>` : "Unknown date";
}
// "actor · outcome", in the desktop's wording (SyncText.HistorySource); empty when there is neither.
const outcomes: Record<string, string> = { applied: "synced", older: "not applied: a newer edit won", refused: "refused", renumbered: "renumbered" };
const historySource = (change: TaskChange) => [change.actor, outcomes[change.outcome ?? ""]].filter(Boolean).join(" · ");
// A History value: notes show as the rendered text (read only, no checkboxes to tick), every other field as plain text.
function historyValue(field: string, value: string) {
  if (field !== "notes") return value;
  const node = document.createElement("div");
  node.className = "history-notes"; node.innerHTML = notesHtml(value); cleanNotes(node);
  node.querySelectorAll("input").forEach((box) => { box.disabled = true; });
  return node;
}

// Rendered notes, cleaned and with code blocks dressed up: the saved view and the preview while editing share it.
function notesNode(notes: string): HTMLElement {
  const node = document.createElement("div");
  node.className = "notes";
  if (notes) node.innerHTML = notesHtml(notes);
  cleanNotes(node);
  // Fenced code: a language label, a Copy button and colours. The pieces are text nodes, so the code can never become markup.
  node.querySelectorAll("pre > code").forEach((code) => {
    const pre = code.parentElement!;
    const language = /(?:^|\s)language-(\S+)/.exec(code.className)?.[1] ?? "";
    const text = (code.textContent ?? "").replace(/\n$/, "");
    const copy = document.createElement("button");
    copy.type = "button"; copy.className = "small"; copy.textContent = "Copy"; copy.title = `Copy ${language || "code"} to the clipboard`; copy.setAttribute("aria-live", "polite");
    copy.onclick = async () => {
      try { await navigator.clipboard.writeText(text); copy.textContent = "Copied"; } catch { copy.textContent = "Copy failed"; }
      setTimeout(() => { copy.textContent = "Copy"; }, 1500);
    };
    const label = document.createElement("span");
    label.className = "code-lang"; label.textContent = language || "code";
    const head = document.createElement("div");
    head.className = "code-head"; head.append(label, copy);
    const body = document.createElement("code");
    for (const token of tokenizeCode(text, language)) {
      if (!token.kind) { body.append(token.text); continue; }
      const span = document.createElement("span");
      span.className = `tok-${token.kind}`; span.textContent = token.text; body.append(span);
    }
    const block = document.createElement("div");
    block.className = "code-block";
    pre.replaceChildren(body);
    pre.replaceWith(block); block.append(head, pre);
  });
  return node;
}

// Kept while the task is unchanged, so background refreshes do not replace the DOM under the keyboard focus.
let renderedNotes: { key: string; id: string; node: HTMLElement } | undefined;
function notesView(task: Task, project: Project) {
  const key = JSON.stringify(task);
  if (renderedNotes?.key === key) return renderedNotes.node;
  const old = renderedNotes?.id === task.id ? Array.from(renderedNotes.node.querySelectorAll("input")) : [];
  const focused = old.indexOf(document.activeElement as HTMLInputElement);
  const node = notesNode(task.notes);
  // Clicking the text (not a link, button or box, and not a text selection) edits it, like the desktop's notes.
  node.onclick = (event) => { if (!(event.target as Element).closest("a, button, input") && !getSelection()?.toString()) void startNotes(task, project); };
  const boxes = Array.from(node.querySelectorAll<HTMLInputElement>('input[type="checkbox"]'));
  const lines = checklistLineIndexes(task.notes);
  // shortcut: boxes map to checklist lines by order; when the counts differ (an item inside a code block, say) they stay read-only. Use the parser's positions if that bites.
  boxes.forEach((box, n) => {
    box.setAttribute("aria-label", (box.nextSibling?.textContent ?? "").trim() || "Checklist item");
    if (boxes.length !== lines.length) return;
    box.disabled = false;
    box.onchange = async () => {
      const notes = toggleChecklist(task.notes, lines[n]);
      // A busy flag, not disabled: disabling the focused box would throw keyboard focus to the page.
      if (editing || notes === null || node.dataset.busy) { box.checked = !box.checked; return; }
      node.dataset.busy = "true";
      try { await call("agent_update_task", { project_id: project.id, task_uuid: task.id, expected: task, changes: { id: `${project.key}-${task.number}`, notes } }); void syncNow(); }
      catch (error) { $("board-status").textContent = `Could not update the checklist: ${(error as Error).message}`; }
      await refresh();
    };
  });
  if (focused >= 0) queueMicrotask(() => boxes[focused]?.focus());
  renderedNotes = { key, id: task.id, node };
  return node;
}

// The panel's Notes section is the editor, like the desktop's LiveMarkdownNotesControl: rendered Markdown until edited, then the toolbar and field.
// Edits save themselves after a pause and on leaving, through the conflict-checked call (`expected` is what the editor believes the store holds).
const AUTOSAVE_MS = 2000;
type NotesEdit_ = { id: string; task: Task; project: Project; base: Task; draft: string; timer: number; queue: Promise<void>; stopped: boolean };
let notesEdit: NotesEdit_ | undefined;
const notesDirty = (event: Event) => event.preventDefault(); // a reload or close inside the pause would drop the draft
let notesPreview = ui("notesPreview") === "1", previewTimer = 0;
let previewed: { box: HTMLElement; text: string } | undefined;
// Unchanged text keeps its nodes, so a background refresh does not take focus out of them.
function drawPreview() {
  const box = document.getElementById("notes-preview"), s = notesEdit;
  if (!box || !s || (previewed?.box === box && previewed.text === s.draft)) return;
  const node = notesNode(s.draft);
  node.querySelectorAll("input").forEach((input) => { input.disabled = true; });
  box.replaceChildren(node); previewed = { box, text: s.draft };
}
async function startNotes(task: Task, project: Project) {
  if (editing || notesEdit?.id === task.id) return;
  notesEdit = { id: task.id, task, project, base: task, draft: task.notes, timer: 0, queue: Promise.resolve(), stopped: false };
  await refresh();
  const area = $<HTMLTextAreaElement>("notes-edit");
  area.focus(); area.setSelectionRange(area.value.length, area.value.length);
}
function saveNotes() {
  const s = notesEdit;
  if (!s) return Promise.resolve();
  clearTimeout(s.timer); s.timer = 0; window.removeEventListener("beforeunload", notesDirty);
  s.queue = s.queue.then(async () => {
    const notes = s.draft; // typing may go on during the save
    if (s.stopped || notes === s.base.notes) return;
    const status = document.querySelector<HTMLElement>(".notes-editor .autosave-status");
    if (status) status.textContent = "Saving…";
    try {
      await call("agent_update_task", { project_id: s.project.id, task_uuid: s.id, expected: s.base, changes: { id: `${s.project.key}-${s.task.number}`, notes } });
      s.base = { ...s.base, notes }; if (status) status.textContent = "Saved"; void syncNow();
    } catch (error) {
      s.stopped = true; if (status) status.textContent = "";
      const alert = document.querySelector<HTMLElement>(".notes-editor [role=alert]"); if (alert) alert.textContent = (error as Error).message;
    }
  });
  return s.queue;
}
// Saves, then shows the rendered notes again. A conflict keeps the editor (and the draft) open unless `force` (Escape).
async function leaveNotes(force: boolean, focusButton: boolean) {
  const s = notesEdit;
  if (!s) return;
  await saveNotes();
  if (s.stopped && !force) return;
  notesEdit = undefined;
  await refresh();
  if (focusButton) $("edit-notes")?.focus();
}
function notesEditor(s: NotesEdit_) {
  return html`<div class="notes-editor"
    @input=${(event: Event) => {
      if (!(event.target instanceof HTMLTextAreaElement)) return; // nothing else in here may become the draft
      s.draft = event.target.value;
      clearTimeout(previewTimer); previewTimer = window.setTimeout(drawPreview, 250);
      clearTimeout(s.timer); window.addEventListener("beforeunload", notesDirty);
      s.timer = window.setTimeout(() => { void saveNotes(); }, AUTOSAVE_MS);
    }}
    @keydown=${(event: KeyboardEvent) => { if (event.key === "Escape") { event.preventDefault(); void leaveNotes(true, true); } }}
    @focusout=${(event: FocusEvent) => {
      const box = event.currentTarget as HTMLElement;
      void saveNotes();
      // after the new focus lands: still inside (a toolbar button, or the window lost focus) keeps editing
      setTimeout(() => { if (notesEdit === s && !box.contains(document.activeElement)) void leaveNotes(false, false); });
    }}>
    ${notesField("notes-edit", s.draft)}
    <button type="button" id="notes-preview-toggle" class="small" aria-pressed=${String(notesPreview)} @click=${() => { notesPreview = !notesPreview; setUi("notesPreview", notesPreview ? "1" : "0"); void refresh(); }}>Preview while editing</button>
    ${notesPreview ? html`<div id="notes-preview" role="region" aria-label="Notes preview"></div>` : null}
    <p class="autosave-status muted small" role="status"></p><p class="small" role="alert"></p>
  </div>`;
}
// The notes field with its formatting toolbar (desktop LiveMarkdownNotesControl): wrap the selection or prefix its lines.
function applyNotesEdit(area: HTMLTextAreaElement, edit: NotesEdit) {
  area.focus();
  area.setSelectionRange(edit.start, edit.end);
  // insertText keeps the browser's undo history; setRangeText is the fallback.
  if (!document.execCommand(edit.insert ? "insertText" : "delete", false, edit.insert)) area.setRangeText(edit.insert, edit.start, edit.end, "end");
  area.setSelectionRange(edit.selectStart, edit.selectEnd);
}
const noteTools: [string, string, string, (text: string, start: number, end: number) => NotesEdit][] = [
  ["Bold", "B", "Control+B", (t, s, e) => wrapSelection(t, s, e, "**", "**")],
  ["Italic", "I", "Control+I", (t, s, e) => wrapSelection(t, s, e, "*", "*")],
  ["Heading", "H", "", (t, s, e) => prefixLines(t, s, e, "## ")],
  ["Quote", ">", "", (t, s, e) => prefixLines(t, s, e, "> ")],
  ["Checklist", "[ ]", "", (t, s, e) => prefixLines(t, s, e, "- [ ] ")],
  ["Inline code", "</>", "", (t, s, e) => wrapSelection(t, s, e, "`", "`")],
];
// The one Close button, top right of every dialog and the task panel (APG dialog pattern): icon only, so the name is the label.
function closeButton(onClick: () => void) {
  return html`<button type="button" class="icon close-button" aria-label="Close" @click=${onClick}><svg viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" aria-hidden="true" focusable="false"><path d="M3.5 3.5l9 9m0-9l-9 9"/></svg></button>`;
}
// Every dialog's header: the heading (named by aria-labelledby on the dialog) with the Close button, which stays visible while the body scrolls.
function dialogHead(id: string, title: unknown, dialog: HTMLDialogElement, focusable = false) {
  return html`<div class="dlg-head"><h2 id=${id} tabindex=${ifDefined(focusable ? "-1" : undefined)}>${title}</h2>${closeButton(() => dialog.close())}</div>`;
}
function notesField(id: string, value: string) {
  const area = (from: Element) => from.closest(".notes-field")!.querySelector<HTMLTextAreaElement>("textarea")!;
  return html`<div class="notes-field"><label for=${id}>Notes</label>
    <div role="toolbar" aria-label="Format notes" aria-controls=${id}
      @focusin=${(event: FocusEvent) => event.currentTarget instanceof HTMLElement && event.currentTarget.querySelectorAll("button").forEach((button) => { button.tabIndex = button === event.target ? 0 : -1; })}
      @keydown=${(event: KeyboardEvent) => {
        const buttons = Array.from((event.currentTarget as HTMLElement).querySelectorAll("button"));
        const at = buttons.indexOf(event.target as HTMLButtonElement);
        const go = event.key === "ArrowRight" ? at + 1 : event.key === "ArrowLeft" ? at - 1 : event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 : -2;
        if (go === -2) return;
        event.preventDefault(); buttons[(go + buttons.length) % buttons.length].focus();
      }}>${noteTools.map(([name, text, keys, edit], index) => html`<button type="button" class="small" tabindex=${index === 0 ? 0 : -1} aria-label=${name} title=${keys ? `${name} (${keys.replace("Control", "Ctrl")})` : name}
        aria-keyshortcuts=${ifDefined(keys || undefined)} @click=${(event: Event) => { const field = area(event.currentTarget as Element); applyNotesEdit(field, edit(field.value, field.selectionStart, field.selectionEnd)); }}><span aria-hidden="true">${text}</span></button>`)}</div>
    <textarea id=${id} name="notes" .value=${value} @keydown=${(event: KeyboardEvent) => {
      const field = event.target as HTMLTextAreaElement;
      if (event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey && (event.key.toLowerCase() === "b" || event.key.toLowerCase() === "i")) {
        event.preventDefault();
        applyNotesEdit(field, noteTools[event.key.toLowerCase() === "b" ? 0 : 1][3](field.value, field.selectionStart, field.selectionEnd));
        return;
      }
      if (event.key !== "Enter" || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey || event.isComposing || field.selectionStart !== field.selectionEnd) return;
      const edit = continueList(field.value, field.selectionStart);
      if (!edit) return;
      event.preventDefault();
      applyNotesEdit(field, { ...edit, selectStart: edit.start + edit.insert.length, selectEnd: edit.start + edit.insert.length });
    }}></textarea></div>`;
}

function editTask(task: Task, project: Project) {
  editing = true;
  // The title saves itself after a pause and on blur (the desktop inspector's autosave), through the same
  // conflict-checked call as Save task. `base` is what this form believes the store holds; a conflict stops autosaving and keeps the draft.
  let base = task, timer = 0, queue: Promise<void> = Promise.resolve();
  const stopped = new Set<string>();
  const unsaved = (event: Event) => event.preventDefault(); // a reload or close inside the pause would drop the draft
  const settle = () => { clearTimeout(timer); timer = 0; window.removeEventListener("beforeunload", unsaved); };
  const autosave = (name: "title") => { queue = queue.then(async () => {
    const form = $("task-detail").querySelector("form");
    if (!editing || !form) return;
    const value = (form.elements.namedItem(name) as HTMLInputElement).value;
    if (stopped.has(name) || value === base[name] || (name === "title" && !value.trim())) return;
    const status = form.querySelector<HTMLElement>(".autosave-status")!;
    status.textContent = "Saving…";
    try {
      await call("agent_update_task", { project_id: project.id, task_uuid: task.id, expected: base, changes: { id: `${project.key}-${task.number}`, [name]: value } });
      base = { ...base, [name]: value }; status.textContent = "Saved"; void syncNow();
    } catch (error) { stopped.add(name); status.textContent = ""; form.querySelector<HTMLElement>("[role=alert]")!.textContent = (error as Error).message; }
  }); };
  const typed = (name: "title") => {
    settle(); window.addEventListener("beforeunload", unsaved);
    timer = window.setTimeout(() => { settle(); autosave(name); }, AUTOSAVE_MS);
  };
  const cancel = async () => { settle(); await queue; editing = false; void refresh(); };
  // The top-right Close does what its name says from the edit form too; Cancel edit is the way back to the details.
  const close = async () => { await cancel(); await closeDetails(task.id); };
  const save = async (event: SubmitEvent) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement;
    settle(); await queue;
    const values = new FormData(form);
    const changes: Record<string, unknown> = { id: `${project.key}-${task.number}` };
    const title = String(values.get("title") ?? "");
    if (title !== base.title) changes.title = title;
    try {
      if (Object.keys(changes).length > 1) await call("agent_update_task", { project_id: project.id, task_uuid: task.id, expected: base, changes });
      editing = false;
      await refresh();
      void syncNow();
    } catch (error) {
      const status = form.querySelector<HTMLElement>("[role=alert]");
      if (status) status.textContent = (error as Error).message;
    }
  };
  render(html`<div class="detail-head"><p class="muted small">Editing ${project.key}-${task.number}</p>${closeButton(close)}</div><h2 id="task-heading" tabindex="-1">${task.title}</h2>
    <form class="edit-form" @submit=${save} @input=${(event: Event) => { const name = (event.target as HTMLInputElement).name; if (name === "title") typed(name); }}
      @focusout=${(event: FocusEvent) => { const name = (event.target as HTMLInputElement).name; if (name === "title" && timer) { settle(); autosave(name); } }}>
      <label>Title <input name="title" .value=${task.title} required></label>
      <p class="autosave-status muted small" role="status"></p>
      <p role="alert"></p><div class="detail-actions"><button type="submit" class="primary">Save task</button><button type="button" @click=${cancel}>Cancel edit</button></div>
    </form>`, $("task-detail"));
}

// Focus after a command (windows/FOCUS.md). Call at the very start, before confirm(); call the result right before the
// command's own write, and the next render puts focus on the card (Show/Keep), or on the next card, the previous one
// or the lane header (Leave), unless it is older than 2 s or the user moved focus elsewhere meanwhile.
type PendingFocus = { kind: "leave" | "show" | "keep"; at: number; from: Element | null; target?: string; lane?: string; laneAt?: number; self?: string };
let pendingFocus: PendingFocus | undefined;
function expectFocus(kind: PendingFocus["kind"], id: string, from = document.activeElement): () => void {
  const pending: PendingFocus = { kind, at: 0, from, target: id };
  if (kind === "leave") {
    const card = from?.closest("#board, #tasks") ? from.closest("li")?.querySelector<HTMLElement>("button[data-task-id]") : null;
    if (!card || card.dataset.taskId !== id) return () => {}; // not on the board, or acting on another card: leave focus alone
    const scope = card.closest<HTMLElement>("[data-lane-id]")!; // the Kanban lane, or the List's group
    const cards = Array.from(scope.querySelectorAll<HTMLElement>("button[data-task-id]"));
    const at = cards.indexOf(card);
    pending.target = (cards[at + 1] ?? cards[at - 1])?.dataset.taskId;
    pending.lane = scope.dataset.laneId; pending.laneAt = Array.from(scope.parentElement!.children).indexOf(scope); pending.self = id;
  }
  return () => { pending.at = Date.now(); pendingFocus = pending; };
}

// The board (or list) is one Tab stop: the last focused card, else the first, with its "…" button right after it.
let rovingTask = "";
function syncRoving() {
  const container = $(view === "list" ? "tasks" : "board");
  const cards = Array.from(container.querySelectorAll<HTMLButtonElement>("button[data-task-id]"));
  const stop = cards.find((card) => card.dataset.taskId === rovingTask) ?? cards[0];
  for (const card of cards) {
    card.tabIndex = card === stop ? 0 : -1;
    card.closest("li")?.querySelector<HTMLElement>(".task-menu-button")?.setAttribute("tabindex", card === stop ? "0" : "-1");
  }
  // With no cards, the Kanban board's Tab stop is the first lane menu (arrow keys work there); the List's is its first header.
  const menus = container.querySelectorAll<HTMLElement>(".board-lane-menu");
  menus.forEach((button, index) => { button.tabIndex = stop || index ? -1 : 0; });
  container.querySelectorAll<HTMLElement>("h2").forEach((header, index) => { header.tabIndex = stop || index || menus.length ? -1 : 0; });
}
document.addEventListener("focusin", (event) => {
  const card = (event.target as HTMLElement).closest?.<HTMLElement>("#board button[data-task-id], #tasks button[data-task-id]");
  if (card) { rovingTask = card.dataset.taskId ?? ""; syncRoving(); }
});

const taskMenu = $("task-menu");
let menuOwner: HTMLButtonElement | undefined;
let menuTop = 0;
// Shows the popup under (left-aligned) or beside (right-aligned) its button and focuses its first item, or the checked one.
function placeMenu(button: HTMLButtonElement, label: string, left: boolean) {
  menuOwner = button;
  button.setAttribute("aria-expanded", "true");
  taskMenu.setAttribute("aria-label", label);
  button.after(taskMenu); // right after its button in the accessibility tree, and inside a modal dialog or the modal drawer (the rest of the page is inert)
  taskMenu.hidden = false;
  const box = button.getBoundingClientRect();
  menuTop = box.top;
  const x = left ? box.left : box.right - taskMenu.offsetWidth;
  taskMenu.style.left = `${Math.max(8, Math.min(x, innerWidth - taskMenu.offsetWidth - 8))}px`;
  taskMenu.style.top = `${Math.max(8, Math.min(box.bottom + 4, innerHeight - taskMenu.offsetHeight - 8))}px`;
  taskMenu.querySelector<HTMLElement>('[role^="menuitem"]')?.focus();
}
const menuItem = (text: string, action: () => unknown, checked?: boolean) => html`<button type="button" role=${checked === undefined ? "menuitem" : "menuitemradio"} tabindex="-1"
  aria-checked=${ifDefined(checked === undefined ? undefined : String(checked))} @click=${async () => { closeMenu(true); await action(); }}>${text}</button>`;
const menuGroup = (name: string, items: unknown) => html`<div role="group" aria-label=${name}><span class="menu-heading" aria-hidden="true">${name}</span>${items}</div>`;
// Toolbar menus (filters, Show, Display) reuse the card menu's popup but stay open while check items are toggled.
let menuBuild: (() => unknown) | undefined;
const checkItem = (text: string, on: boolean, toggle: () => void, radio = false) => html`<button type="button" role=${radio ? "menuitemradio" : "menuitemcheckbox"} tabindex="-1" aria-checked=${String(on)}
  @click=${() => { toggle(); render(menuBuild!() as TemplateResult, taskMenu); void refresh(); }}>${text}</button>`;
function openToolbarMenu(button: HTMLButtonElement, label: string, build: () => unknown) {
  const wasOpen = menuOwner === button && !taskMenu.hidden;
  closeMenu();
  if (wasOpen) return;
  menuBuild = build;
  render(build() as TemplateResult, taskMenu);
  placeMenu(button, label, true);
}
// No aria-expanded binding: placeMenu and closeMenu own it, so a re-render cannot reset an open menu's button.
const toolbarMenu = (name: string, count: number, label: string, build: () => unknown) => html`<button type="button" class="menu-button" ?data-active=${count > 0} aria-haspopup="menu" aria-controls="task-menu" aria-expanded="false"
  @click=${(event: Event) => openToolbarMenu(event.currentTarget as HTMLButtonElement, label, build)}
  @keydown=${(event: KeyboardEvent) => { if (event.key === "ArrowDown") { event.preventDefault(); openToolbarMenu(event.currentTarget as HTMLButtonElement, label, build); } }}>${name}${count ? ` (${count})` : ""} <span aria-hidden="true">▾</span></button>`;
const kinds = ["task", "bug", "feature", "improvement"], priorities = ["none", "low", "medium", "high", "urgent"];
const displayOptions: [string, string][] = [["id", "Task ID"], ["priority", "Priority"], ["due", "Due date"], ["labels", "Labels"], ["module", "Module"], ["compact", "Compact cards"], ["backlog", "Backlog column"]];
const saveDisplay = () => { if (!projectId) return; displays[projectId] = { ...display, doneWindow }; setUi("displays", JSON.stringify(displays)); };
const displayMenu = () => html`${displayOptions.map(([key, text]) => checkItem(text, display[key], () => { display[key] = !display[key]; saveDisplay(); }))}
  ${menuGroup("Swimlanes", ([["none", "None"], ["module", "Module"], ["priority", "Priority"], ["label", "Label"]] as const).map(([value, text]) => checkItem(text, swimlaneOf(projectId) === value, () => { if (projectId) { swimlanes[projectId] = value; setUi("swimlanes", JSON.stringify(swimlanes)); $("board-status").textContent = `Swimlanes: ${text}.`; } }, true)))}
  ${menuGroup("Done lane", ([["expanded", "Expanded"], ["collapsed", "Collapsed"], ["hidden", "Hidden"]] as const).map(([value, text]) => checkItem(text, doneStateOf(projectId) === value, () => setDoneState(value), true)))}
  ${menuGroup("Done lane shows", ([["week", "Last 7 days"], ["month", "Last 30 days"], ["all", "All completed"]] as const).map(([value, text]) => checkItem(text, doneWindow === value, () => { doneWindow = value; saveDisplay(); }, true)))}`;
function closeMenu(restoreFocus = false) {
  if (taskMenu.hidden) return;
  taskMenu.hidden = true; render(null, taskMenu);
  if (taskMenu.parentElement !== document.body) document.body.append(taskMenu);
  menuOwner?.setAttribute("aria-expanded", "false");
  if (restoreFocus) menuOwner?.focus();
}
taskMenu.addEventListener("keydown", (event) => {
  const items = Array.from(taskMenu.querySelectorAll<HTMLElement>('[role^="menuitem"]'));
  const at = items.indexOf(document.activeElement as HTMLElement);
  const go = (index: number) => { event.preventDefault(); items[(index + items.length) % items.length]?.focus(); };
  if (event.key === "ArrowDown") go(at + 1);
  else if (event.key === "ArrowUp") go(at < 0 ? -1 : at - 1);
  else if (event.key === "Home") go(0);
  else if (event.key === "End") go(-1);
  else if (event.key === "Escape" || event.key === "Tab") { event.preventDefault(); closeMenu(true); }
});
document.addEventListener("click", (event) => { if (!taskMenu.contains(event.target as Node) && !menuOwner?.contains(event.target as Node)) closeMenu(); });
addEventListener("resize", () => closeMenu());
// The menu is fixed, so it would float off its card once the card moves; scrolling that leaves the card in place (focusing a menu item) keeps it open.
addEventListener("scroll", () => { if (menuOwner && menuOwner.getBoundingClientRect().top !== menuTop) closeMenu(); }, true);
// Escape closes the details dialog and focus returns to the task's card or row.
document.addEventListener("keydown", (event) => {
  if (event.key !== "Escape" || event.defaultPrevented || editing || !selectedTask || $("task-detail").hidden || !taskMenu.hidden || document.querySelector("dialog[open]")) return;
  event.preventDefault();
  void closeDetails(selectedTask);
});
// Closing returns focus to the task's card or row, or to the board when it is gone.
async function closeDetails(id: string) {
  selectedTask = ""; await refresh();
  const container = $(view === "list" ? "tasks" : "board");
  (container.querySelector<HTMLElement>(`button[data-task-id="${CSS.escape(id)}"]`) ?? container.querySelector<HTMLElement>("button[data-task-id]") ?? $("project-title")).focus();
}
// The panel is a modal dialog at every width: the rest of the page is inert, focus is held inside and open focuses the panel if it is elsewhere.
function syncDrawer() {
  const aside = $("task-detail");
  const modal = !aside.hidden;
  for (const part of [$("skip-link"), $("sidebar"), document.querySelector("main")!]) part.inert = modal;
  const at = document.activeElement;
  if (modal && !aside.contains(at) && !at?.closest("dialog")) (aside.querySelector<HTMLElement>("h2[tabindex]") ?? aside.querySelector<HTMLElement>("button, input"))?.focus();
}
new MutationObserver(syncDrawer).observe($("task-detail"), { attributes: true, attributeFilter: ["hidden"] });
$("task-detail").addEventListener("keydown", (event) => {
  if (event.key !== "Tab" || event.defaultPrevented) return;
  const items = Array.from($("task-detail").querySelectorAll<HTMLElement>('button, input, select, textarea, summary, a[href], [tabindex="0"]')).filter((item) => !item.closest("[hidden]") && !(item as HTMLButtonElement).disabled && item.tabIndex >= 0 && item.checkVisibility());
  const at = items.indexOf(document.activeElement as HTMLElement);
  if (event.shiftKey ? at === 0 : at === items.length - 1) { event.preventDefault(); items[event.shiftKey ? items.length - 1 : 0]?.focus(); }
});
// The dimmed page beside the modal drawer is inert, so a click there lands on the page itself: it closes the drawer like Close does.
document.addEventListener("click", (event) => {
  const aside = $("task-detail"), target = event.target as Element;
  if (aside.hidden || editing || !selectedTask || getComputedStyle(aside).position !== "fixed" || aside.contains(target) || target.closest("dialog, #task-menu")) return;
  void closeDetails(selectedTask);
});
$("skip-link").onclick = (event) => { event.preventDefault(); $("project-title").focus(); }; // the address is the app's own route, so no #fragment jump
// Opens a task's details with the link target ready, for the menu and Ctrl+Shift+L.
async function addLinkTo(id: string) {
  if (editing || !id) return;
  selectedTask = id; linkTarget = ""; linkError = "";
  await refresh();
  const links = $("task-detail").querySelector<HTMLDetailsElement>("#task-links");
  if (links) links.open = true; // the form is inside it
  $("task-detail").querySelector<HTMLInputElement>("#link-target")?.focus();
}
// Alt+N and Ctrl+Shift+L, as the desktop's shortcuts; ignored while typing or in a dialog.
document.addEventListener("keydown", (event) => {
  if ((event.target as HTMLElement).closest?.("input, textarea, select, [contenteditable]") || document.querySelector("dialog[open]") || event.metaKey) return;
  if (event.altKey && !event.ctrlKey && !event.shiftKey && event.code === "KeyN") { event.preventDefault(); if (!$<HTMLButtonElement>("new-task").disabled) $("new-task").click(); }
  else if (event.altKey && !event.shiftKey && (event.ctrlKey ? event.code === "ArrowRight" || event.code === "ArrowLeft" : /^Digit[1-9]$/.test(event.code))) {
    // Alt+1..9 opens the Nth project; Ctrl+Alt+Right/Left cycles, wrapping (desktop CycleProject). Focus follows only from a project button.
    const buttons = Array.from(document.querySelectorAll<HTMLButtonElement>("#projects li > button:first-child"));
    const at = buttons.findIndex((button) => button.getAttribute("aria-current") === "true");
    const step = event.code === "ArrowRight" ? 1 : -1;
    const target = event.ctrlKey ? buttons[at < 0 ? (step > 0 ? 0 : buttons.length - 1) : (at + step + buttons.length) % buttons.length] : buttons[Number(event.code.slice(5)) - 1];
    if (!target) return;
    event.preventDefault();
    const follow = $("projects").contains(document.activeElement);
    target.click();
    if (follow) target.focus();
  }
  else if (event.ctrlKey && event.altKey && !event.shiftKey && event.code === "KeyO") { event.preventDefault(); openNewProject(); }
  else if (event.ctrlKey && event.shiftKey && !event.altKey && event.code === "KeyL") {
    event.preventDefault();
    void addLinkTo((document.activeElement as HTMLElement | null)?.closest<HTMLElement>("button[data-task-id]")?.dataset.taskId ?? selectedTask);
  }
});
// Home and the project tabs.
function applyHome() {
  const showing = home || !projectId;
  $("home").hidden = !showing; $("project-view").hidden = showing;
  $("home-date").hidden = $("home-search").hidden = !showing; document.querySelector(".content")!.classList.toggle("at-home", showing);
  $("home-button").setAttribute("aria-current", String(showing));
  $("project-tabs").hidden = showing; // the sections belong to an open project
}
function setHome(value: boolean) {
  home = value; setUi("home", value ? "1" : "0");
  if (value) { selectedTask = ""; $("task-detail").hidden = true; }
  applyHome();
}
function applyTab() {
  for (const name of ["overview", "tasks", "modules", "labels"]) $(`tab-${name}`).hidden = name !== tab;
  document.querySelectorAll<HTMLButtonElement>("#project-tabs button").forEach((button) => {
    if (button.dataset.tab === tab) button.setAttribute("aria-current", "page"); else button.removeAttribute("aria-current");
  });
}
function setTab(name: typeof tab) {
  tab = name; applyTab();
  $("project-setup-status").textContent = ""; // "Added." and the like belong to the tab they came from
  if (name === "overview") void refresh(); // the Overview is only rendered while shown
  if (!first) syncHash(); // before the first refresh there is no project to name
  if (projectId) { tabs[projectId] = name; setUi("tabs", JSON.stringify(tabs)); }
}
document.querySelectorAll<HTMLButtonElement>("#project-tabs button").forEach((button) => { button.onclick = () => setTab(button.dataset.tab as typeof tab); });
$("home-search").onclick = () => $("search").focus();
$("crumb-home").onclick = () => $("home-button").click();
$("home-button").onclick = () => { if (!editing) { projectSelectionVersion++; setHome(true); void refresh(); } };
// Like the desktop Home: counts across projects, Overdue, Due this week and In progress lists, then a tile per project.
const greeting = (hour: number) => hour >= 5 && hour < 12 ? "Good morning" : hour >= 12 && hour < 18 ? "Good afternoon" : "Good evening";
async function renderHome(projects: Project[], version: number) {
  const lists = await Promise.all(projects.map(async (project) => {
    const [tasks, lanes]: [Task[], Lane[]] = await Promise.all([call("tasks", { project_id: project.id }), call("lanes", { project_id: project.id })]);
    const status = new Map(lanes.map((lane) => [lane.id, lane.status]));
    return { project, tasks, status };
  }));
  if (version !== refreshVersion) return;
  const open = (id: string, task = "") => { if (editing) return; projectSelectionVersion++; projectId = id; selectedTask = task; if (task) askPanelFocus(); setHome(false); void refresh(); };
  const day = (offset: number) => { const date = new Date(); date.setDate(date.getDate() + offset); return date.toLocaleDateString("en-CA"); };
  const [today, weekOut] = [day(0), day(7)];
  const all = lists.flatMap(({ project, tasks, status }) => tasks.map((task) => ({ project, task, state: status.get(task.lane_id) })));
  const live = all.filter(({ state }) => state !== "done");
  const byDue = (a: { task: Task }, b: { task: Task }) => (a.task.due_date ?? "").localeCompare(b.task.due_date ?? "");
  const overdue = live.filter(({ task }) => task.due_date && task.due_date < today).sort(byDue);
  const week = live.filter(({ task }) => task.due_date && task.due_date >= today && task.due_date <= weekOut).sort(byDue);
  const doing = live.filter(({ state }) => state === "doing");
  const stat = (name: string, value: number) => html`<div><dt>${name}</dt><dd>${value}</dd></div>`;
  const card = (id: string, title: string, items: typeof all, empty: string, limit: number) => html`<section class="home-card" id=${id} aria-labelledby=${id}-h><h2 id=${id}-h>${title}${items.length ? html` <span class="muted small">(${items.length})</span>` : null}</h2>
    ${items.length ? html`<ul class="plain rows">${items.slice(0, limit).map(({ project, task }) => html`<li><button type="button" class="due-row" @click=${() => open(project.id, task.id)}><span class="card-key">${project.key}-${task.number}</span> <span class="home-row-title">${task.title}</span>
      <span class="muted small">${task.due_date ? html`${task.due_date < today ? html`<strong class="overdue">Overdue</strong> · ` : null}${dueText(task.due_date)}` : project.key}</span></button></li>`)}</ul>` : html`<p class="muted small">${empty}</p>`}</section>`;
  $("home-empty").hidden = projects.length > 0;
  render(projects.length ? html`<dl class="stats">${stat("Open", live.length)}${stat("In progress", doing.length)}${stat("Overdue", overdue.length)}${stat("Done", all.length - live.length)}</dl>
    <div class="home-pair">${card("home-overdue", "Overdue", overdue, "Nothing overdue — you're all caught up.", 8)}${card("home-week", "Due this week", week, "Nothing due this week.", 8)}</div>
    ${card("home-doing", "In progress", doing, "Nothing in progress right now.", 10)}
    <section aria-labelledby="home-projects"><h2 id="home-projects">Projects</h2>
      <ul class="plain tiles">${lists.map(({ project, tasks, status }) => {
        const finished = tasks.filter((task) => status.get(task.lane_id) === "done").length;
        return html`<li><button type="button" @click=${() => open(project.id)}>
          <span class="tile-name">${projectIcon(project.icon) ? html`<span class="project-icon" aria-hidden="true">${projectIcon(project.icon)}</span>` : html`<span class="project-dot" aria-hidden="true" style=${`background: ${tokenColor(project.color)}`}></span>`}${project.name}</span>
          <progress max="100" .value=${tasks.length ? Math.round(100 * finished / tasks.length) : 0} aria-hidden="true"></progress>
          <span class="muted small">${tasks.length - finished} open, ${finished} done</span></button></li>`;
      })}</ul></section>` : null, $("home-body"));
}
const setView = (next: "list" | "board") => {
  view = next;
  if (projectId) { layouts[projectId] = next; setUi("layouts", JSON.stringify(layouts)); }
  void refresh();
};
$("list-view").onclick = () => setView("list");
$("board-view").onclick = () => setView("board");
const applySidebar = (hidden: boolean) => {
  // An interrupted sign-out needs the Sync section, so the sidebar stays shown then.
  $("sidebar").hidden = hidden && !signoutStage;
  $("sidebar-toggle").setAttribute("aria-label", hidden ? "Show sidebar" : "Hide sidebar");
  $("sidebar-toggle").setAttribute("aria-expanded", String(!hidden));
};
const toggleSidebar = () => {
  const hidden = ui("sidebar") !== "hidden";
  setUi("sidebar", hidden ? "hidden" : "shown");
  applySidebar(hidden);
  // Hiding from inside the sidebar would drop focus to the page.
  if ($("sidebar").contains(document.activeElement)) $("sidebar-toggle").focus();
};
$("sidebar-toggle").onclick = toggleSidebar;
applySidebar(ui("sidebar") === "hidden");
applyHome(); applyTab();
document.addEventListener("keydown", (event) => {
  if (event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey && event.key === "\\") { event.preventDefault(); toggleSidebar(); }
});
$("filter-clear").onclick = () => {
  hideDone = false; dueSoon = false;
  kindFilter.clear(); priorityFilter.clear(); labelFilter.clear(); moduleFilter = "";
  $("filter-scope").querySelector("button")?.focus(); // the button hides itself; keep keyboard focus in the toolbar
  void refresh();
};

for (const [formId, operation] of [["lane-form", "create_lane"], ["label-form", "create_label"], ["module-form", "create_module"]] as const) {
  $<HTMLFormElement>(formId).onsubmit = async (event) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement;
    if (!projectId) return;
    const values = Object.fromEntries(new FormData(form));
    const note = $(formId === "lane-form" ? "lane-status" : "project-setup-status");
    let added = false;
    await whileSubmitting(form, async () => {
      try {
        await call(operation, { project_id: projectId, ...values });
        form.reset();
        note.textContent = "Added.";
        added = true;
        await refresh(); void syncNow();
      } catch (error) { note.textContent = (error as Error).message; }
    });
    if (added) form.querySelector("input")?.focus(); // the submit disabled the focused field; keep the next entry one keystroke away

  };
}

const editDialog = $<HTMLDialogElement>("project-edit-dialog");
// Closing the editor (Save, Cancel or Escape) drops the draft.
editDialog.onclose = () => { projectEdits.clear(); $("project-edit-error").textContent = ""; void refresh(); };
// The lanes and archived-tasks dialogs are static markup that refresh() fills; one dialog at a time.
const openSheet = (id: string) => { if (document.querySelector("dialog[open]")) return; const sheet = $<HTMLDialogElement>(id); sheet.showModal(); sheet.querySelector<HTMLElement>("h2")?.focus(); };
// New project asks for name, key, colour and icon up front; the key is suggested from the name until it is edited.
const deleteDialog = $<HTMLDialogElement>("delete-project-dialog");
// One small dialog for a name or a choice (Rename lane, label or module; which lane a deleted lane's tasks move to): the field has focus on open, Enter saves,
// Escape cancels, an error stays inside the dialog, and focus goes back to the opener (or `fallback` when it is gone).
const askDialog = $<HTMLDialogElement>("ask-dialog");
function ask(options: { heading: string; label: string; submit: string; value?: string; options?: [string, string][]; fallback?: () => HTMLElement | null; run: (value: string) => Promise<void> }) {
  if (askDialog.open) return;
  const opener = document.activeElement as HTMLElement | null;
  const field = () => askDialog.querySelector<HTMLInputElement | HTMLSelectElement>("#ask-field")!;
  render(html`<form class="edit-form" novalidate @submit=${async (event: SubmitEvent) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement, value = field().value.trim();
    let message = value ? "" : `Enter a ${options.label.toLowerCase()}.`;
    if (!message) await whileSubmitting(form, async () => { try { await options.run(value); askDialog.close(); } catch (error) { message = (error as Error).message; } });
    form.querySelector<HTMLElement>("[role=alert]")!.textContent = message;
    if (message) field().setAttribute("aria-invalid", "true"); else field().removeAttribute("aria-invalid");
    if (message) field().focus();
  }}>
    ${dialogHead("ask-heading", options.heading, askDialog, true)}
    <label for="ask-field">${options.label}${options.options
      ? html` <select id="ask-field" aria-describedby="ask-error">${options.options.map(([value, text]) => html`<option value=${value}>${text}</option>`)}</select>`
      : html` <input id="ask-field" aria-describedby="ask-error" autocomplete="off" .value=${options.value ?? ""}>`}</label>
    <p id="ask-error" role="alert"></p>
    <div class="detail-actions"><button type="submit" class="primary">${options.submit}</button><button type="button" @click=${() => askDialog.close()}>Cancel</button></div>
  </form>`, askDialog);
  askDialog.onclose = () => { render(null, askDialog); (opener?.isConnected ? opener : options.fallback?.())?.focus(); };
  askDialog.showModal();
  field().focus();
  if (field() instanceof HTMLInputElement) (field() as HTMLInputElement).select();
}
// After a command removed the element that had focus, put it somewhere sensible instead of on the page.
// Only http(s) addresses become links; javascript:, file: and the rest stay plain text (outside links come from connectors and imports).
function webUrl(value: string): string | null {
  try { const url = new URL(value); return url.protocol === "https:" || url.protocol === "http:" ? url.href : null; } catch { return null; }
}
// A theme set on the desktop (up to three #RRGGBB colours, intensity, grain) tints the sidebar. The mix is capped at 30% so the sidebar text keeps 4.5:1 on any colour in both schemes;
// forced colours turn it off (app.css). The desktop's forced light or dark sidebar is drawn; it is only chosen there.
// `root` takes the project colour and `bar` the tint: the app and its sidebar, or the theme editor's sample for both.
function applyProjectTheme(project?: Project, root = $("app"), bar = $("sidebar")) {
  const style = bar.style;
  if (project?.theme_mode === "light" || project?.theme_mode === "dark") bar.dataset.theme = project.theme_mode;
  else delete bar.dataset.theme;
  const colors = (project?.theme_colors ?? []).filter((color) => /^#[0-9a-f]{6}$/i.test(color)).slice(0, 3);
  root.style.setProperty("--project", colors[0] ?? tokenColor(project?.color));
  if (!colors.length) { for (const name of ["--tint", "--tint-flat", "--grain"]) style.removeProperty(name); return; }
  const mix = (color: string) => `color-mix(in srgb, ${color} ${6 + 24 * (project?.theme_intensity ?? 50) / 100}%, var(--shell))`;
  style.setProperty("--tint-flat", mix(colors[0]));
  style.setProperty("--tint", colors.length > 1 ? `linear-gradient(160deg, ${colors.map(mix).join(", ")})` : mix(colors[0]));
  const grain = project?.theme_grain ?? 0;
  if (!grain) { style.removeProperty("--grain"); return; }
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="160" height="160"><filter id="n"><feTurbulence type="fractalNoise" baseFrequency=".8" numOctaves="2" stitchTiles="stitch"/><feColorMatrix type="saturate" values="0"/></filter><rect width="100%" height="100%" filter="url(#n)" opacity="${(0.25 * grain / 100).toFixed(3)}"/></svg>`;
  style.setProperty("--grain", `url("data:image/svg+xml,${encodeURIComponent(svg)}")`);
}
// The desktop's presets (ThemeEditorDialog): colours only.
const themePresets: [string, string[]][] = [
  ["Indigo, purple and pink", ["#3E63DD", "#8E4EC6", "#D6409F"]],
  ["Blue, teal and green", ["#0090FF", "#12A594", "#46A758"]],
  ["Pale blue, lavender and lilac", ["#BBD8F2", "#C9C8F2", "#DCC6EE"]],
  ["Mist, lilac and rose", ["#E7E3EE", "#D9D2F1", "#ECDCEF"]],
];
// Edit theme…: colours, intensity and grain; saved with a check against what the editor started from.
const themeDialog = $<HTMLDialogElement>("theme-dialog");
function openThemeEditor(project: Project) {
  if (editing || document.querySelector("dialog[open]")) return;
  const start = { colors: project.theme_colors ?? [], intensity: project.theme_intensity ?? 50, grain: project.theme_grain ?? 0 };
  let colors = [...start.colors], intensity = start.intensity, grain = start.grain, error = "";
  const colorInputs = () => Array.from(themeDialog.querySelectorAll<HTMLInputElement>('input[type="color"]'));
  const same = (preset: string[]) => preset.length === colors.length && preset.every((color, i) => color === colors[i].toUpperCase());
  const paint = () => render(html`<form @submit=${async (event: SubmitEvent) => {
      event.preventDefault();
      try {
        await call("update_project_theme", { id: project.id, expected_colors: start.colors, expected_intensity: start.intensity, expected_grain: start.grain,
          theme_colors: colors.map((color) => color.toUpperCase()), theme_intensity: intensity, theme_grain: grain });
        themeDialog.close(); await refresh(); void syncNow();
      } catch (e) { error = (e as Error).message; draw(); }
    }}>
    ${dialogHead("theme-heading", `Theme for ${project.name}`, themeDialog, true)}
    <p class="muted small">Up to three colours tint the sidebar. With none, the project colour is used.</p>
    ${colors.length ? html`<ul class="plain rows">${colors.map((color, i) => html`<li><label>Colour ${i + 1} <input type="color" .value=${color.toLowerCase()} @input=${(event: Event) => { colors[i] = (event.target as HTMLInputElement).value; draw(); }}></label>
      <button type="button" class="small" aria-label=${`Remove colour ${i + 1}`} @click=${() => { colors.splice(i, 1); draw(); (themeDialog.querySelector<HTMLElement>("#theme-add") ?? themeDialog.querySelector<HTMLElement>("#theme-save"))?.focus(); }}>Remove</button></li>`)}</ul>` : null}
    ${colors.length < 3 ? html`<button type="button" id="theme-add" @click=${() => { colors.push(colors.at(-1) ?? tokenColor(project.color)); draw(); colorInputs().at(-1)?.focus(); }}>Add colour</button>` : null}
    <div class="theme-presets" role="group" aria-label="Presets">${themePresets.map(([name, preset]) => html`<button type="button" class="small" aria-pressed=${String(same(preset))} @click=${() => { colors = [...preset]; draw(); }}>${preset.map((color) => html`<span class="project-dot" aria-hidden="true" style=${`background: ${color}`}></span>`)}${name}</button>`)}</div>
    <div id="theme-sample" class="theme-sample">Sidebar preview</div>
    <label>Intensity <input type="range" min="0" max="100" .value=${String(intensity)} @input=${(event: Event) => { intensity = Number((event.target as HTMLInputElement).value); draw(); }}> <output>${intensity}</output></label>
    <label>Grain <input type="range" min="0" max="100" .value=${String(grain)} @input=${(event: Event) => { grain = Number((event.target as HTMLInputElement).value); draw(); }}> <output>${grain}</output></label>
    <p role="alert">${error}</p>
    <div class="detail-actions"><button type="submit" id="theme-save" class="primary">Save</button>
      <button type="button" @click=${() => { colors = []; intensity = 50; grain = 0; error = ""; draw(); }}>Reset</button>
      <button type="button" @click=${() => themeDialog.close()}>Cancel</button></div></form>`, themeDialog);
  const draw = () => {
    paint();
    const sample = $("theme-sample");
    applyProjectTheme({ ...project, theme_colors: colors, theme_intensity: intensity, theme_grain: grain }, sample, sample);
  };
  themeDialog.onclose = () => { if (!themeDialog.open) render(null, themeDialog); };
  draw();
  themeDialog.showModal();
  $("theme-heading").focus();
}
function focusIfLost(fallback: () => HTMLElement | null) {
  const now = document.activeElement;
  if (!now || now === document.body || !now.isConnected) fallback()?.focus();
}
function openDeleteProject(project: Project, from: HTMLElement) {
  if (editing || projectEdits.has(project.id) || document.querySelector("dialog[open]")) { $("project-archive-status").textContent = "Finish or cancel your edits first."; return; }
  const confirmButton = () => deleteDialog.querySelector<HTMLButtonElement>("button.danger")!;
  render(html`<form @submit=${async (event: SubmitEvent) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement;
    await whileSubmitting(form, async () => {
      try {
        await call("delete_project", { id: project.id });
        deleteDialog.close();
        projectSelectionVersion++; setHome(true);
        $("status").textContent = `${project.name} deleted.`;
        await refresh(); void syncNow();
        focusIfLost(() => $("home-button"));
      } catch (error) { form.querySelector<HTMLElement>("[role=alert]")!.textContent = `Could not delete project: ${(error as Error).message}`; }
    });
  }}>
    ${dialogHead("delete-project-heading", html`Delete ${project.name}?`, deleteDialog)}
    <p>This deletes the project and all its tasks on every device it syncs to. It cannot be undone. To keep it, archive it instead.</p>
    <label>Type <strong>${project.key}</strong> to confirm <input name="key" autocomplete="off" autofocus @input=${(event: Event) => { confirmButton().disabled = (event.target as HTMLInputElement).value.trim().toLowerCase() !== project.key.toLowerCase(); }}></label>
    <p role="alert"></p>
    <div class="detail-actions"><button type="submit" class="danger" disabled>Delete project</button><button type="button" @click=${() => deleteDialog.close()}>Cancel</button></div>
  </form>`, deleteDialog);
  deleteDialog.onclose = () => { render(null, deleteDialog); if (from.isConnected) from.focus(); };
  deleteDialog.showModal();
}
const projectDialog = $<HTMLDialogElement>("new-project-dialog");
const openNewProject = () => {
  if (editing || document.querySelector("dialog[open]")) return;
  let keyTouched = false, suggestion = 0;
  const submit = async (event: SubmitEvent) => {
    event.preventDefault();
    const form = event.currentTarget as HTMLFormElement;
    const data = new FormData(form);
    const selection = projectSelectionVersion;
    await whileSubmitting(form, async () => {
      try {
        const created = await call("create_project", { name: String(data.get("name")), key: String(data.get("key")), color: String(data.get("color")), icon: String(data.get("icon")) });
        projectDialog.close();
        if (selection === projectSelectionVersion && !editing) { projectId = created.id; setHome(false); $("task-detail").hidden = true; }
        await refresh(); void syncNow();
      } catch (error) { form.querySelector<HTMLElement>("[role=alert]")!.textContent = `Could not create project: ${(error as Error).message}`; }
    });
  };
  render(html`<form class="edit-form" @submit=${submit}>
    ${dialogHead("new-project-heading", "New project", projectDialog)}
    <label>Project name <input name="name" required autofocus @input=${async (event: Event) => {
      if (keyTouched) return;
      const [version, name, key] = [++suggestion, (event.target as HTMLInputElement).value, projectDialog.querySelector<HTMLInputElement>('input[name="key"]')!];
      const suggested = name.trim() ? await call("suggest_project_key", { name }).catch(() => "") : "";
      if (version === suggestion) key.value = suggested;
    }}></label>
    <label>Project key <input name="key" autocomplete="off" aria-describedby="new-project-key-hint" @input=${() => { keyTouched = true; }}></label>
    <p id="new-project-key-hint" class="muted small">Starts the task IDs, such as KEY-1. Letters and digits, up to 5, starting with a letter. Leave it empty to use the suggestion.</p>
    <div class="edit-grid"><label>Project colour <select name="color"><option value="">Automatic</option>${Object.keys(tokens).map((token) => html`<option value=${token}>${capital(token)}</option>`)}</select></label>
    <label>Project icon <select name="icon"><option value="">None (colour dot)</option>${iconPresets.map((icon) => html`<option value=${icon}>${icon}</option>`)}</select></label></div>
    <p role="alert"></p><div class="detail-actions"><button type="submit" class="primary">Create project</button><button type="button" @click=${() => projectDialog.close()}>Cancel</button></div>
  </form>`, projectDialog);
  projectDialog.onclose = () => render(null, projectDialog);
  projectDialog.showModal();
};
$("new-project").onclick = openNewProject;
const download = (name: string, json: string) => {
  const link = document.createElement("a");
  link.href = URL.createObjectURL(new Blob([json], { type: "application/json" }));
  link.download = name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 10_000);
};
// Only what the web handles (see the keydown handlers above); the settings dialog lists these.
const shortcuts: [string, string][] = [["Ctrl+K", "Commands and search"], ["Alt+N", "New task"], ["Ctrl+Alt+O", "New project"], ["Ctrl+Shift+L", "Add a link to the task"], ["Ctrl+\\", "Hide or show the sidebar"],
  ["Ctrl+,", "Settings"], ["F1", "Keyboard shortcuts"], ["Alt+1 to Alt+9", "Open the Nth project"], ["Ctrl+Alt+Left / Right", "Previous or next project"], ["F2", "Edit the focused task"],
  ["Ctrl+[ / Ctrl+]", "Move the focused task between lanes"], ["Delete", "Delete the focused task"], ["Ctrl+Enter", "Mark the focused task done"], ["Ctrl+B / Ctrl+I", "Bold or italic in notes"]];
const shortcutList = html`<dl class="shortcuts">${shortcuts.map(([keys, text]) => html`<dt><kbd>${keys}</kbd></dt><dd>${text}</dd>`)}</dl>`;
// Lane messages go to the Lanes dialog when it is open, else to the board (the lane menu is also on the Kanban board).
const laneNoteId = () => $<HTMLDialogElement>("lanes-dialog").open ? "lane-status" : "board-status";
const shortcutsDialog = $<HTMLDialogElement>("shortcuts-dialog");
const openShortcuts = () => {
  if (document.querySelector("dialog[open]")) return;
  render(html`<form @submit=${(event: Event) => event.preventDefault()}>
    ${dialogHead("shortcuts-heading", "Keyboard shortcuts", shortcutsDialog, true)}
    <ul class="help">
      <li>Tab enters the board or list as one stop, and Tab again reaches the card's actions button.</li>
      <li>Arrow keys, Home and End move between tasks.</li>
      <li>On the Kanban board, Up from a lane's first task reaches its Lane actions button; Left and Right move between lanes, Down goes back to the tasks.</li>
      <li>In the List, tasks sit under a header for each lane: Page Down and Page Up move between headers, Enter on a header goes to its first task, and Esc on a task goes back to its header.</li>
      <li>F2 edits the focused task, Ctrl+Enter marks it done and Delete deletes it.</li>
      <li>Ctrl+[ and Ctrl+] move the focused task between lanes.</li>
      <li>Alt+N adds a task, and Ctrl+Shift+L adds a link to the focused or open task.</li>
    </ul>
    ${shortcutList}
  </form>`, shortcutsDialog);
  shortcutsDialog.onclose = () => { if (!shortcutsDialog.open) render(null, shortcutsDialog); }; // F1 right after Escape reopens it before this event fires
  shortcutsDialog.showModal();
  $("shortcuts-heading").focus();
};
$("shortcuts-button").onclick = openShortcuts;
document.addEventListener("keydown", (event) => { if (event.key === "F1" && !event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey) { event.preventDefault(); openShortcuts(); } });
const settingsDialog = $<HTMLDialogElement>("settings-dialog");
// Pages as on the desktop, less Connections (no connectors or CLI here). Sync (#sync-section) and Data (#data-section) are moved in while the dialog is open.
const settingsSections = [["general", "General"], ["board", "Board"], ["appearance", "Appearance"], ["sync", "Sync"], ["data", "Data"], ["shortcuts", "Shortcuts"]] as const;
type SettingsSection = typeof settingsSections[number][0];
// What Settings search finds; each row carries its key as data-setting. Keywords follow the desktop's SettingsCatalog.
type Setting = { key: string; title: string; page: SettingsSection; words: string };
const settingsCatalog: Setting[] = [
  { key: "launch-page", title: "Open on launch", page: "general", words: "startup home last viewed project page" },
  { key: "confirm-deletes", title: "Confirm before deleting a task", page: "general", words: "delete tasks warning ask prompt safety" },
  { key: "default-layout", title: "Default layout", page: "board", words: "board kanban list view lanes project launch" },
  { key: "new-task-position", title: "Add new tasks to the top of the lane", page: "board", words: "position bottom order work item" },
  { key: "appearance", title: "Appearance", page: "appearance", words: "theme dark light mode colour color system contrast" },
  { key: "sidebar", title: "Show modules and labels in the sidebar", page: "appearance", words: "hide navigation planning" },
  { key: "sync", title: "Sync", page: "sync", words: "devices sign server network computers" },
  { key: "import-export", title: "Import and export", page: "data", words: "json merge backup file download" },
  { key: "sample-data", title: "Sample data", page: "data", words: "sample example demo projects load" },
  { key: "shortcuts", title: "Keyboard shortcuts", page: "shortcuts", words: "keys hotkeys search projects home tabs jump new task export lane link done rename delete arrows enter esc" },
];
const wordsOf = (text: string) => text.toLowerCase().split(/\s+/).filter(Boolean);
// The desktop's rule: every query word starts a word of the title, page or keywords.
function findSettings(query: string) {
  const wanted = wordsOf(query);
  return wanted.length ? settingsCatalog.filter((entry) => {
    const have = wordsOf(`${entry.title} ${entry.page} ${entry.words}`);
    return wanted.every((word) => have.some((candidate) => candidate.startsWith(word)));
  }) : [];
}
const openSettings = (section: SettingsSection = "general", key?: string) => {
  if (document.querySelector("dialog[open]")) return;
  let query = "";
  const pageName = (id: SettingsSection) => settingsSections.find(([page]) => page === id)![1];
  const goTo = (entry: { key: string; page: SettingsSection }) => {
    query = ""; section = entry.page; draw();
    const row = settingsDialog.querySelector<HTMLElement>(`[data-setting="${entry.key}"]`)!;
    const control = row.querySelector<HTMLElement>("input:checked")
      ?? Array.from(row.querySelectorAll<HTMLElement>("input, button, textarea, summary")).find((element) => element.checkVisibility());
    if (!control) row.tabIndex = -1;
    // Marked until focus leaves: a mouse pick may draw no focus ring.
    row.dataset.found = "";
    row.addEventListener("focusout", (event) => { if (!row.contains(event.relatedTarget as Node | null)) delete row.dataset.found; });
    (control ?? row).focus();
  };
  const radios = (name: keyof typeof settings, legend: string, key: string, options: [string, string][]) => html`<fieldset data-setting=${key}><legend>${legend}</legend>${options.map(([value, text]) =>
    html`<label><input type="radio" name=${name} value=${value} .checked=${settings[name] === value} @change=${() => change({ [name]: value })}> ${text}</label>`)}</fieldset>`;
  const change = (patch: Partial<typeof settings>) => {
    settings = { ...settings, ...patch };
    setUi("settings", JSON.stringify(settings));
    applyTheme();
    if (projectId && !(layouts[projectId] === "list" || layouts[projectId] === "board")) view = layoutFor(projectId);
    void refresh();
  };
  const choose = (next: SettingsSection) => { section = next; draw(); $(`settings-tab-${next}`).focus(); };
  const draw = () => { const matches = findSettings(query), searching = !!query.trim(); render(html`<div class="settings-body">
    ${dialogHead("settings-heading", "Settings", settingsDialog, true)}
    <label for="settings-search">Search settings</label>
    <input id="settings-search" type="search" autocomplete="off" .value=${live(query)} @input=${(event: Event) => { query = (event.target as HTMLInputElement).value; draw(); }}
      @keydown=${(event: KeyboardEvent) => { if (event.key === "Escape" && query) { event.preventDefault(); query = ""; draw(); } }}>
    <p class="muted small settings-count" role="status">${!searching ? "" : matches.length ? `${matches.length} ${matches.length === 1 ? "setting" : "settings"} found` : "No settings match"}</p>
    <ul class="plain rows" ?hidden=${!searching}>${matches.map((entry) => html`<li><button type="button" @click=${() => goTo(entry)}>${entry.title} <span class="muted small">${pageName(entry.page)}</span></button></li>`)}</ul>
    <div role="tablist" aria-label="Settings sections" ?hidden=${searching} @keydown=${(event: KeyboardEvent) => {
      const at = settingsSections.findIndex(([id]) => id === section);
      const go = event.key === "ArrowRight" ? at + 1 : event.key === "ArrowLeft" ? at - 1 : event.key === "Home" ? 0 : event.key === "End" ? settingsSections.length - 1 : -2;
      if (go === -2) return;
      event.preventDefault(); choose(settingsSections[(go + settingsSections.length) % settingsSections.length][0]);
    }}>${settingsSections.map(([id, text]) => html`<button type="button" role="tab" id=${`settings-tab-${id}`} aria-controls=${`settings-panel-${id}`} aria-selected=${String(section === id)} tabindex=${section === id ? 0 : -1} @click=${() => choose(id)}>${text}</button>`)}</div>
    <div role="tabpanel" id="settings-panel-general" aria-labelledby="settings-tab-general" ?hidden=${searching || section !== "general"}>
      ${radios("launch", "Open on launch", "launch-page", [["home", "Home"], ["last", "Last project"]])}
      <label data-setting="confirm-deletes"><input type="checkbox" .checked=${settings.confirmDelete} @change=${(event: Event) => change({ confirmDelete: (event.target as HTMLInputElement).checked })}> Confirm before deleting a task</label>
    </div>
    <div role="tabpanel" id="settings-panel-board" aria-labelledby="settings-tab-board" ?hidden=${searching || section !== "board"}>
      ${radios("layout", "Default layout", "default-layout", [["list", "List"], ["board", "Kanban"]])}
      <label data-setting="new-task-position"><input type="checkbox" .checked=${settings.addToTop} @change=${(event: Event) => change({ addToTop: (event.target as HTMLInputElement).checked })}> Add new tasks to the top of the lane</label>
    </div>
    <div role="tabpanel" id="settings-panel-appearance" aria-labelledby="settings-tab-appearance" ?hidden=${searching || section !== "appearance"}>
      ${radios("theme", "Appearance", "appearance", [["system", "System"], ["light", "Light"], ["dark", "Dark"]])}
      <label data-setting="sidebar"><input type="checkbox" .checked=${settings.sideParts} @change=${(event: Event) => change({ sideParts: (event.target as HTMLInputElement).checked })}> Show modules and labels in the sidebar</label>
    </div>
    <div role="tabpanel" id="settings-panel-sync" aria-labelledby="settings-tab-sync" ?hidden=${searching || section !== "sync"}></div>
    <div role="tabpanel" id="settings-panel-data" aria-labelledby="settings-tab-data" ?hidden=${searching || section !== "data"}></div>
    <div role="tabpanel" id="settings-panel-shortcuts" aria-labelledby="settings-tab-shortcuts" ?hidden=${searching || section !== "shortcuts"}><div data-setting="shortcuts">${shortcutList}</div></div>
  </div>`, settingsDialog); };
  draw();
  $("settings-panel-sync").append($("sync-section"));
  $("settings-panel-data").append($("data-section"));
  settingsDialog.onclose = () => { $("settings-parts").append($("sync-section"), $("data-section")); render(null, settingsDialog); };
  settingsDialog.showModal();
  const entry = settingsCatalog.find((setting) => setting.key === key);
  if (entry) goTo(entry); else $("settings-heading").focus();
};
$("settings").onclick = () => openSettings();
$("sync-line").onclick = () => openSettings("sync");
document.addEventListener("keydown", (event) => {
  if (event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey && event.key === ",") { event.preventDefault(); openSettings(); }
});
const backupAge = 7 * 24 * 60 * 60 * 1000;
async function exportAll() {
  const json: string = await call("export_json");
  $<HTMLTextAreaElement>("export-out").value = json;
  download(`openboard-${isoDay(0)}.json`, json);
  setUi("lastBackup", String(Date.now()));
  $("backup-notice").hidden = true;
  void showLastBackup();
}
async function showLastBackup() {
  const at = Number(ui("lastBackup"));
  const kept = await navigator.storage?.persisted?.().catch(() => false);
  $("last-backup").textContent = `${at ? `Last JSON export downloaded ${new Date(at).toLocaleDateString()}.` : "No JSON export downloaded yet."} ${kept ? "This browser has agreed to keep the data." : "The browser may clear this data, so keep a JSON export."}${syncToken ? " The sync server holds the other copy of your synced data. A JSON export is not a full server snapshot: whoever runs the server should schedule snapshots (see the web README)." : ""}`;
}
// Browser storage can be cleared, so a device that is not synced gets a reminder after a week without a download. The week starts at the first visit with tasks.
async function backupNotice() {
  const box = $("backup-notice");
  box.hidden = true;
  if (syncToken) return;
  const since = Math.max(Number(ui("lastBackup")), Number(ui("backupSnooze")));
  if (Date.now() - since < backupAge) return;
  let count = 0;
  for (const project of await call("projects") as Project[]) count += (await call("tasks", { project_id: project.id }) as Task[]).length;
  if (!count) return;
  if (!since) { setUi("backupSnooze", String(Date.now())); return; }
  render(html`<h2 id="backup-notice-heading">Back up your data</h2>
    <p>This browser holds the only copy of your tasks and may clear it. Download a JSON export and keep it somewhere safe.</p>
    <div class="detail-actions"><button type="button" class="primary" @click=${() => { void exportAll(); }}>Download JSON export</button>
      <button type="button" @click=${() => { setUi("backupSnooze", String(Date.now())); box.hidden = true; focusIfLost(() => $("project-title")); }}>Not now</button></div>`, box);
  box.hidden = false;
  $("status").textContent = "Back up your data: this browser holds the only copy of your tasks.";
}
$("export").onclick = exportAll;
$("import").onclick = () => $<HTMLInputElement>("import-file").click();
$<HTMLInputElement>("import-file").onchange = async (event) => {
  const input = event.target as HTMLInputElement;
  const file = input.files?.[0];
  input.value = "";
  $("transfer-error").textContent = ""; $("transfer-status").textContent = "";
  if (!file || editing) return;
  try { await importJson(await file.text()); }
  catch (error) { $("transfer-error").textContent = `Could not import: ${(error as Error).message}`; }
};
async function importJson(json: string) {
  const summary: { projects: number; tasks: number } = await call("import_json", { json });
  $("transfer-status").textContent = `Imported ${summary.projects} ${summary.projects === 1 ? "project" : "projects"} and ${summary.tasks} ${summary.tasks === 1 ? "task" : "tasks"}.`;
  await refresh(); void syncNow();
}
// The sample ids are fixed and an import replaces rows with the same id, so loading twice would undo edits to the samples, everywhere.
$("sample-data").onclick = async () => {
  $("transfer-error").textContent = ""; $("transfer-status").textContent = "";
  if (editing || !window.confirm(`Load sample data? This adds 5 projects with 56 tasks${syncToken ? " and sends them to every synced device" : ""}. To remove it, delete those projects.`)) return;
  try {
    // Samples another device already loaded and edited must be here before the check; syncNow reports failure only in the status line.
    if (syncToken) { await syncNow(); if ($("sync-status").textContent !== "Synced") throw new Error("this device has to sync first."); }
    const sample = (await import("../../../samples/sample-data.json")).default;
    const ids = new Set(sample.projects.map((project) => project.id));
    if ((await call("projects_all") as Project[]).some((project) => ids.has(project.id))) { $("transfer-status").textContent = "Sample data is already here."; return; }
    await importJson(JSON.stringify(sample));
  } catch (error) { $("transfer-error").textContent = `Could not load sample data: ${(error as Error).message}`; }
};

// Command palette (Ctrl+K), as the desktop's: commands and search results in one list. refresh() fills `palette` with what applies to the open project and task.
type Command = { name: string; keys?: string; run: () => unknown };
const palette = { project: [] as Command[], task: (_id: string): Command[] => [] };
const paletteDialog = $<HTMLDialogElement>("palette-dialog");
function paletteCommands(taskId: string): Command[] {
  const inProject = !!projectId && !home && !editing;
  const toggle = (name: string, on: boolean, flip: () => void): Command => ({ name: `${name}${on ? " (on)" : ""}`, run: () => { flip(); void refresh(); } });
  return [
    ...(editing ? [] : [{ name: "Go to Home", run: () => $("home-button").click() }, { name: "New project…", keys: "Ctrl+Alt+O", run: openNewProject }]),
    { name: "Settings", keys: "Ctrl+,", run: () => openSettings() }, { name: "Keyboard shortcuts", keys: "F1", run: openShortcuts },
    { name: "Hide or show sidebar", keys: "Ctrl+\\", run: toggleSidebar }, { name: "Export all data (JSON)", run: exportAll },
    ...(editing ? [] : [{ name: "Import data…", run: () => $("import").click() }]),
    ...(inProject ? [
      { name: "Show Overview", run: () => setTab("overview") }, { name: "Show Tasks", run: () => setTab("tasks") }, { name: "Show Modules", run: () => setTab("modules") }, { name: "Show Labels", run: () => setTab("labels") },
      { name: "Show as Kanban", run: () => setView("board") }, { name: "Show as List", run: () => setView("list") },
      toggle("Hide done", hideDone, () => { hideDone = !hideDone; }), toggle("Due within a week", dueSoon, () => { dueSoon = !dueSoon; }),
      { name: "Clear filters", run: () => $("filter-clear").click() },
      { name: doneStateOf(projectId) === "collapsed" ? "Expand done lane" : "Collapse done lane", run: () => { setDoneState(doneStateOf(projectId) === "collapsed" ? "expanded" : "collapsed"); void refresh(); } },
      ...palette.project, ...palette.task(taskId)] : []),
  ];
}
function openPalette() {
  if (document.querySelector("dialog[open]")) return;
  const taskId = (document.activeElement as HTMLElement | null)?.closest<HTMLElement>("button[data-task-id]")?.dataset.taskId ?? selectedTask;
  const commands = paletteCommands(taskId);
  let query = "", at = 0, found: { projects: Project[]; tasks: Task[]; modules: (Module & { project_id: string })[] } = { projects: [], tasks: [], modules: [] }, all: Project[] = [], searchVersion = 0;
  type Row = { i: number; group: string; label: string; keys?: string; run: () => unknown };
  const rows = (): Row[] => {
    const words = query.toLowerCase().split(/\s+/).filter(Boolean);
    const named = (id: string) => all.find((project) => project.id === id);
    return [
      ...commands.filter((command) => words.every((word) => command.name.toLowerCase().includes(word))).map((command) => ({ group: "Commands", label: command.name, keys: command.keys, run: command.run })),
      // Before the data rows: those arrive later and would move the row Enter is about to pick.
      ...findSettings(query).slice(0, 5).map((entry) => ({ group: "Settings", label: entry.title, run: () => openSettings(entry.page, entry.key) })),
      ...found.projects.map((project) => ({ group: "Projects", label: project.name, run: () => openFound(project.id) })),
      ...found.modules.map((module) => ({ group: "Modules", label: `${module.name}${named(module.project_id) ? ` (${named(module.project_id)!.name})` : ""}${module.archived ? " · archived" : ""}`, run: () => openFound(module.project_id, "", module.id) })),
      ...found.tasks.map((task) => ({ group: "Tasks", label: `${named(task.project_id)?.key}-${task.number} ${task.title}`, run: () => openFound(task.project_id, task.id) })),
    ].map((row, i) => ({ ...row, i }));
  };
  const choose = (row: Row) => { paletteDialog.close(); void Promise.resolve(row.run()).then(() => focusIfLost(() => $("project-title"))); };
  const draw = () => {
    const list = rows();
    at = Math.min(at, Math.max(list.length - 1, 0));
    render(html`<h2 id="palette-heading" class="sr-only">Command palette</h2>
      <input id="palette-input" type="text" role="combobox" aria-label="Run a command or search" aria-expanded="true" aria-controls="palette-list" aria-autocomplete="list" autocomplete="off" placeholder="Type a command, or search"
        aria-activedescendant=${ifDefined(list.length ? `palette-opt-${at}` : undefined)}
        @input=${(event: Event) => { query = (event.target as HTMLInputElement).value; at = 0; void find(); draw(); }}
        @keydown=${(event: KeyboardEvent) => {
          const move = event.key === "ArrowDown" ? at + 1 : event.key === "ArrowUp" ? at - 1 : event.key === "Home" ? 0 : event.key === "End" ? list.length - 1 : -1;
          if (move >= 0 || event.key === "ArrowUp") { event.preventDefault(); at = Math.max(0, Math.min(move, list.length - 1)); draw(); }
          else if (event.key === "Enter" && list[at]) { event.preventDefault(); choose(list[at]); }
        }}>
      <div id="palette-list" role="listbox" aria-label="Results">${["Commands", "Settings", "Projects", "Modules", "Tasks"].map((group) => list.some((row) => row.group === group) ? html`<div role="group" aria-label=${group}>
        <div class="palette-group" aria-hidden="true">${group}</div>${list.filter((row) => row.group === group).map((row) => html`<div role="option" id=${`palette-opt-${row.i}`} class="palette-option" aria-selected=${String(row.i === at)} @click=${() => choose(row)}>${row.label}${row.keys ? html`<kbd>${row.keys}</kbd>` : null}</div>`)}</div>` : null)}</div>
      <p id="palette-status" role="status" class="sr-only">${list.length} ${list.length === 1 ? "result" : "results"}</p>`, paletteDialog);
    document.getElementById(`palette-opt-${at}`)?.scrollIntoView({ block: "nearest" });
  };
  async function find() {
    const version = ++searchVersion, text = query.trim();
    if (!text) { found = { projects: [], tasks: [], modules: [] }; return; }
    try {
      const [result, projects] = await Promise.all([call("search", { query: text }), call("projects")]);
      if (version !== searchVersion) return;
      found = result; all = projects; found.tasks = found.tasks.slice(0, 20); draw();
    } catch { /* the commands still work */ }
  }
  paletteDialog.onclose = () => { if (!paletteDialog.open) render(null, paletteDialog); }; // the close event arrives late: not after a quick reopen
  void call("projects").then((projects: Project[]) => { all = projects; });
  draw();
  paletteDialog.showModal();
  $("palette-input").focus();
}

navigator.storage?.persist?.();
if (window.isSecureContext && "serviceWorker" in navigator) void navigator.serviceWorker.register("sw.js").catch(() => {});
window.addEventListener("online", () => { void syncNow(); });
window.addEventListener("offline", () => { void syncNow(); });
window.addEventListener("hashchange", () => { void openHash().then(() => refresh()); });
if (signoutStage) openSettings("sync"); // the interrupted sign-out is finished from Settings > Sync
else openHash().then(() => refresh()).then(backupNotice).catch((e) => ($("status").textContent = `Error: ${e.message}`));
