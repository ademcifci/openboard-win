import init, { open, call } from "../../core-wasm/pkg/openboard_core_wasm.js";

const ready = init().then(() => open("openboard.sqlite"));

self.onmessage = async (e: MessageEvent<{ id: number; op: string; args: unknown }>) => {
  const { id, op, args } = e.data;
  try {
    await ready;
    self.postMessage({ id, result: call(op, JSON.stringify(args ?? {})) });
  } catch (error) {
    self.postMessage({ id, error: String(error) });
  }
};
