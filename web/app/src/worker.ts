import init, { open, call, forget_local } from "../../core-wasm/pkg/openboard_core_wasm.js";

const ready = init().then(() => open("openboard.sqlite"));
let syncing: Promise<void> | undefined;
let erasing = false;

async function syncOnce(token: string): Promise<void> {
  call("sync_begin", JSON.stringify({ server: self.location.origin, token }));
  try {
    for (;;) {
      const request = JSON.parse(call("sync_request", "{}"));
      const response = await fetch(request.path, {
        method: request.method,
        headers: { "Content-Type": "application/json", Authorization: `Bearer ${token}` },
        body: request.body,
        cache: "no-store",
      });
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
      syncing ??= syncOnce(token).finally(() => { syncing = undefined; });
      await syncing;
      self.postMessage({ id, result: "{}" });
      return;
    }
    self.postMessage({ id, result: call(op, JSON.stringify(args ?? {})) });
  } catch (error) {
    self.postMessage({ id, error: String(error) });
  }
};
