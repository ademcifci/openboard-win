"""What the suites share to drive the connector (`BRIDGE_BIN`, built with `test-hooks`): an `openboard`
store, a sync server behind a function, and one round of the connector's `sync`.

`server` is any function `(method, path, body, bearer) -> (status, dict)`; `http_server` makes the real one.
"""

import http.server
import json
import os
import secrets
import subprocess
import tempfile
import threading
import urllib.error
import urllib.parse
import urllib.request

PROTOCOL = 7
MAX_PUSH = 4 << 20  # bytes of changes in one request; the tests lower it


class Upstream:
    def __init__(self, exe, store):
        self.exe, self.store = str(exe), str(store)

    def run(self, *args, stdin=None):
        done = subprocess.run([self.exe, "--store", self.store, *args], input=stdin,
                              capture_output=True, encoding="utf-8")
        if done.returncode:
            raise RuntimeError(f"openboard {args}: {done.stderr}")
        return done.stdout


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    """A redirect would carry the token wherever it points."""

    def redirect_request(self, *args):
        return None


def http_server(base, context=None, timeout=60):
    """A `server` for a sync server at `base`: https, or plain http to this computer only."""
    base = base.rstrip("/")
    url = urllib.parse.urlsplit(base)
    if url.scheme != "https" and not (url.scheme == "http" and url.hostname in ("localhost", "127.0.0.1", "::1")):
        raise ValueError("The server address must start with https://.")
    opener = urllib.request.build_opener(_NoRedirect, urllib.request.HTTPSHandler(context=context))

    def server(method, path, body, bearer=None):
        headers = {"Content-Type": "application/json", "User-Agent": "openboard-upstream-sync"}
        if bearer:
            headers["Authorization"] = f"Bearer {bearer}"
        request = urllib.request.Request(base + path, json.dumps(body).encode(), headers, method=method)
        try:
            with opener.open(request, timeout=timeout) as reply:
                return reply.status, json.load(reply)
        except urllib.error.HTTPError as error:
            text = error.read().decode(errors="replace")
            try:
                return error.code, json.loads(text)
            except ValueError:  # a proxy's own page, or a redirect
                return error.code, {"error": text[:200]}

    server.base, server.context = base, context  # for the Rust connector
    return server


def new_device():
    """A name to sign in with. Keep it with the token, and use it again when signing in again."""
    return f"upstream-{secrets.token_hex(8)}"


def new_state(token, device):
    return {"instance": secrets.token_hex(4), "token": token, "device": device, "vector": {}, "seq": 0, "counters": {}, "stamps": {}, "pending": None, "ours": [], "inbox": None,
            "split": False, "order_h": {},  # an upload in parts, and the newest order sent per list
            "deleted": {},  # server tombstones: id -> HLC
            "based": False,  # whether rows older than the feed have gone up
            "held": {},  # line id -> {line, tries, due}: refused by upstream, to offer again
            "pairs": {}, "label_h": {},  # newest label change pushed, per task|label and per task
            "last": "", "mark": 0}  # to notice a restored backup: the last feed line read, and our mark on the server


def save_file(path, state):
    """Replaces the state file as a whole: a kill leaves the old state or the new one, never part of one."""
    temporary = f"{path}.tmp"
    with open(temporary, "w", encoding="utf-8") as out:
        out.write(json.dumps(state))  # json.dump would use the much slower pure Python encoder
        out.flush()
        os.fsync(out.fileno())
    os.replace(temporary, path)


def sync(upstream, server, state, save, crash=None):
    """One round. `save(state)` must be durable. `crash` names a point to fail at.

    A `server` that is a function is put behind HTTP on this computer; `http_server`'s is passed by address.
    """
    class Front(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            bearer = self.headers.get("Authorization", "").removeprefix("Bearer ")
            status, reply = server("POST", self.path, body, bearer)
            data = json.dumps(reply).encode()
            self.send_response(status)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *args):
            pass

    with tempfile.TemporaryDirectory() as folder:
        front, base, extra = None, getattr(server, "base", None), []
        if base is None:
            front = http.server.HTTPServer(("127.0.0.1", 0), Front)
            threading.Thread(target=front.serve_forever, daemon=True).start()
            base = f"http://127.0.0.1:{front.server_port}"
        elif getattr(server.context, "cafile", None):
            extra = ["--ca", server.context.cafile]
        path = os.path.join(folder, "state.json")
        save_file(path, state)
        with open(path, "rb") as before:
            given = before.read()
        env = {**os.environ, "BRIDGE_PUSH": str(MAX_PUSH), "BRIDGE_CRASH": crash or ""}
        try:
            done = subprocess.run([os.environ["BRIDGE_BIN"], "sync", "--openboard", upstream.exe, "--store", upstream.store, "--state", path,
                                   "--server", base, *extra], capture_output=True, encoding="utf-8", env=env)
        finally:
            if front:
                front.shutdown()
                front.server_close()
        with open(path, "rb") as after:
            kept = after.read()
        if kept != given:  # only what the connector itself saved
            state.clear()
            state.update(json.loads(kept))
            save(state)
    if done.returncode == 3:
        raise SystemExit(3)
    if done.returncode:
        raise RuntimeError(done.stderr.strip())
    return json.loads(done.stdout)
