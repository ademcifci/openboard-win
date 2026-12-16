import { strict as assert } from "node:assert";
import { spawn } from "node:child_process";
import { mkdtemp, mkdir, rm, writeFile, access } from "node:fs/promises";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";

const temp = await mkdtemp(join(tmpdir(), "openboard-php-check-"));
const webroot = join(temp, "public");
const privateDir = join(temp, "private");
await mkdir(webroot); await mkdir(privateDir);
await writeFile(join(webroot, "index.html"), "OpenBoard test");
const binary = resolve(`../../core/target/debug/openboard${process.platform === "win32" ? ".exe" : ""}`);
const router = resolve("../shared-hosting/dev-router.php");
const secret = "temporary adapter test secret";
let server;
async function start(extra = {}) {
  const socket = createServer();
  await new Promise((resolve) => socket.listen(0, "127.0.0.1", resolve));
  const port = socket.address().port;
  await new Promise((resolve) => socket.close(resolve));
  server = spawn("php", ["-S", `127.0.0.1:${port}`, "-t", webroot, router], {
    env: { ...process.env, OPENBOARD_BINARY: binary, OPENBOARD_STORE: join(privateDir, "store.sqlite"), OPENBOARD_SETUP_SECRET: secret, ...extra },
    stdio: "ignore",
  });
  const origin = `http://127.0.0.1:${port}`;
  for (let i = 0; i < 100; i++) {
    try { await fetch(origin); return origin; } catch { await new Promise((resolve) => setTimeout(resolve, 100)); }
  }
  throw new Error("PHP server did not start");
}
async function stop() {
  if (server && server.exitCode === null) {
    const stopped = new Promise((resolve) => server.once("exit", resolve));
    server.kill(); await stopped;
  }
  server = undefined;
}
try {
  let origin = await start({ OPENBOARD_ALLOW_INSECURE_LOOPBACK: "0" });
  assert.equal((await fetch(`${origin}/v1/devices`, { headers: { "X-Forwarded-Proto": "https" } })).status, 403);
  await stop();
  origin = await start({ OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1" });
  assert.equal((await fetch(`${origin}/v1/ticket`, { method: "POST" })).status, 404);
  assert.equal((await fetch(`${origin}/v1/devices`)).status, 401);
  assert.deepEqual(await (await fetch(`${origin}/v1/status`)).json(), { claimed: false }); // open to anyone: the page uses it to choose Sign in or Set up server
  assert.equal((await fetch(`${origin}/sync.php`)).status, 404);
  const claim = await fetch(`${origin}/v1/claim`, { method: "POST", body: JSON.stringify({ secret, device: "test-device", name: "Test" }) });
  assert.equal(claim.status, 200);
  const { token } = await claim.json();
  assert.equal((await fetch(`${origin}/v1/devices`, { headers: { Authorization: `Bearer ${token}` } })).status, 200);
  assert.deepEqual(await (await fetch(`${origin}/v1/status`)).json(), { claimed: true });
  assert.equal((await fetch(`${origin}/v1/sync`, { method: "POST", body: new Uint8Array([0xff]) })).status, 400);
  assert.equal((await fetch(`${origin}/v1/sync`, { method: "POST", body: "x".repeat(8 * 1024 * 1024 + 1) })).status, 413);
  assert.equal((await fetch(`${origin}/v1/devices/test-device`, { method: "DELETE", headers: { Authorization: `Bearer ${token}` } })).status, 200);
  assert.equal((await fetch(`${origin}/v1/devices`, { headers: { Authorization: `Bearer ${token}` } })).status, 401);
  await stop();
  // After the claim the setup secret can be removed: the server still answers, and no one can claim it again.
  origin = await start({ OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1", OPENBOARD_SETUP_SECRET: "" });
  assert.equal((await fetch(`${origin}/v1/devices`)).status, 401);
  const noSecret = await fetch(`${origin}/v1/claim`, { method: "POST", body: JSON.stringify({ secret, device: "another", name: "Other" }) });
  assert.equal(noSecret.status, 403);
  await stop();
  // A secret that is set but too short is still a configuration error.
  origin = await start({ OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1", OPENBOARD_SETUP_SECRET: "short" });
  assert.equal((await fetch(`${origin}/v1/devices`)).status, 503);
  await stop();
  const publicStore = join(webroot, "unsafe.sqlite");
  origin = await start({ OPENBOARD_ALLOW_INSECURE_LOOPBACK: "1", OPENBOARD_STORE: publicStore });
  assert.equal((await fetch(`${origin}/v1/devices`)).status, 503);
  await assert.rejects(access(publicStore));
  console.log("PASS PHP adapter: HTTPS, confinement, authentication, revocation and request bounds");
} finally {
  await stop();
  await rm(temp, { recursive: true, force: true });
}
