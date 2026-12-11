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
};
$("task-form").onsubmit = async (e) => {
  e.preventDefault();
  const title = $<HTMLInputElement>("task-title");
  await call("create_task", { project_id: projectId, title: title.value });
  title.value = "";
  await refresh();
};
$("export").onclick = async () => {
  $<HTMLTextAreaElement>("export-out").value = await call("export_json");
};

navigator.storage?.persist?.();
refresh().catch((e) => ($("status").textContent = `Error: ${e.message}`));
