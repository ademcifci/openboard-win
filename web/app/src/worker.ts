import init, { open, call, forget_local } from "../../core-wasm/pkg/openboard_core_wasm.js";

const ready = init().then(async () => {
  // A navigation can start the new worker before the old worker releases its OPFS handles.
  // Retry only that lock error; another still-open tab eventually gets a clear error.
  for (let attempt = 0; ; attempt++) {
    try { await open("openboard.sqlite"); return; }
    catch (error) {
      if (!String(error).includes("NoModificationAllowedError")) throw error;
      if (attempt >= 39) throw new Error("The local store is in use. Close other OpenBoard tabs and try again.");
      await new Promise((resolve) => setTimeout(resolve, 250));
    }
  }
});
let syncing: Promise<void> | undefined;
let erasing = false;

// `base` is the app's folder URL, given by the page (the worker itself lives under assets/).
async function syncOnce(token: string, base: string): Promise<void> {
  call("sync_begin", JSON.stringify({ server: base.replace(/\/$/, ""), token }));
  try {
    for (;;) {
      const request = JSON.parse(call("sync_request", "{}"));
      const response = await fetch(new URL(request.path.replace(/^\//, ""), base), {
        method: request.method,
        headers: { "Content-Type": "application/json", Authorization: `Bearer ${token}` },
        body: request.body,
        cache: "no-store",
      }).catch(() => { throw new Error("Could not reach the server."); }); // browsers word this differently
      const done = JSON.parse(call("sync_accept", JSON.stringify({ status: response.status, body: await response.text() })));
      if (done) return;
    }
  } finally {
    call("sync_end", "{}");
  }
}

self.onmessage = async (e: MessageEvent<{ id: number; op: string; args: unknown }>) => {
  const { id, op, args } = e.data;
  try {
    await ready;
    if (op === "forget_local") {
      erasing = true;
      if (syncing) await syncing;
      await forget_local();
      self.postMessage({ id, result: "{}" });
      return;
    }
    if (erasing) throw new Error("Local data is being removed.");
    if (op === "sync_once") {
      const token = (args as { token?: unknown })?.token;
      if (typeof token !== "string" || !token) throw new Error("Sign in before syncing.");
      const base = (args as { base?: unknown })?.base;
      if (typeof base !== "string") throw new Error("Missing the app's address.");
      syncing ??= syncOnce(token, base).finally(() => { syncing = undefined; });
      await syncing;
      self.postMessage({ id, result: "{}" });
      return;
    }
    self.postMessage({ id, result: call(op, JSON.stringify(args ?? {})) });
  } catch (error) {
    self.postMessage({ id, error: String(error) });
  }
};
