// Optional, slower check: real PHP adapter, real shared client, temporary 5,000-task store.
import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

const dir = await mkdtemp(join(tmpdir(), "openboard-php-scale-"));
const suffix = process.platform === "win32" ? ".exe" : "";
const binary = resolve(`../../full/target/debug/openboard${suffix}`);
const fixture = resolve(`../../plugins/sync/target/release/examples/php_scale_check${suffix}`);
const secret = "temporary large store setup secret";
const socket = createServer();
await new Promise((resolve) => socket.listen(0, "127.0.0.1", resolve));
const port = socket.address().port;
await new Promise((resolve) => socket.close(resolve));
const env = { ...process.env, OPENBOARD_BINARY: binary, OPENBOARD_STORE: join(dir, "server.sqlite"), OPENBOARD_SETUP_SECRET: secret, OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1" };
const server = spawn("php", ["-S", `127.0.0.1:${port}`, "-t", resolve("dist"), resolve("../shared-hosting/dev-router.php")], { env, stdio: ["ignore", "ignore", "pipe"] });
let serverLog = "";
server.stderr.on("data", (chunk) => { serverLog = (serverLog + chunk).slice(-16000); });
try {
  for (let i = 0; i < 100; i++) {
    try { await fetch(`http://127.0.0.1:${port}/`); break; }
    catch { if (i === 99) throw new Error("PHP server did not start"); await new Promise((resolve) => setTimeout(resolve, 100)); }
  }
  const child = spawn(fixture, [`127.0.0.1:${port}`, join(dir, "client.sqlite"), join(dir, "server.sqlite")], { env, stdio: "inherit" });
  const code = await new Promise((resolve, reject) => { child.once("error", reject); child.once("exit", resolve); });
  if (code !== 0) throw new Error(`Scale check failed (${code}): ${serverLog}`);
} finally {
  if (server.exitCode === null) {
    const stopped = new Promise((resolve) => server.once("exit", resolve));
    server.kill(); await stopped;
  }
  await rm(dir, { recursive: true, force: true });
}
