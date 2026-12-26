"""`python test_https.py OPENBOARD-WITH-SERVE [UPSTREAM-OPENBOARD]`, on temporary stores only.

The bridge's own HTTP client against `openboard serve`, behind a TLS proxy with a throwaway certificate
(needs the `openssl` command). Everything stays on this computer.
"""

import http.client
import json
import os
import ssl
import subprocess
import sys
import tempfile
import threading
import urllib.error
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import bridge
from test_paging import decorated, full

SECRET = "spike-secret-0123456789abcdef"


class Serve:
    """`openboard serve` on a free loopback port."""

    def __init__(self, exe, store, port=0):
        self.process = subprocess.Popen(
            [exe, "--store", str(store), "serve", "--bind", f"127.0.0.1:{port}"], stderr=subprocess.PIPE,
            stdout=subprocess.DEVNULL, encoding="utf-8", env={**os.environ, "OPENBOARD_SETUP_SECRET": SECRET})
        line = self.process.stderr.readline()
        if "listening on" not in line:
            raise RuntimeError(line)
        self.port = int(line.strip().rsplit(":", 1)[1])
        threading.Thread(target=self.process.stderr.read, daemon=True).start()

    def stop(self):
        self.process.kill()
        self.process.wait()


def make_certificate(folder):
    """A private authority and a server certificate it signs, which every TLS library accepts. The
    returned certificate is the authority's: the one to trust."""
    path = lambda name: str(folder / name)
    (folder / "leaf.ext").write_text("basicConstraints=CA:FALSE\nsubjectAltName=DNS:localhost,IP:127.0.0.1\n"
                                     "keyUsage=digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\n"
                                     "subjectKeyIdentifier=hash\nauthorityKeyIdentifier=keyid\n")
    openssl = lambda *args: subprocess.run(["openssl", *args], check=True, capture_output=True)
    openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-keyout", path("ca.key"),
            "-out", path("ca.pem"), "-subj", "/CN=Test authority",
            "-addext", "keyUsage=critical,keyCertSign,cRLSign")
    openssl("req", "-newkey", "rsa:2048", "-nodes", "-keyout", path("key.pem"), "-out", path("leaf.csr"),
            "-subj", "/CN=localhost")
    openssl("x509", "-req", "-in", path("leaf.csr"), "-CA", path("ca.pem"), "-CAkey", path("ca.key"),
            "-CAcreateserial", "-days", "1", "-extfile", path("leaf.ext"), "-out", path("leaf.pem"))
    (folder / "cert.pem").write_text((folder / "leaf.pem").read_text() + (folder / "ca.pem").read_text())
    return path("ca.pem"), path("key.pem")


class Proxy:
    """TLS in front of the server. `redirect` answers 307 to that address instead; `seen` records what arrived."""

    def __init__(self, folder, target):
        certificate, key = make_certificate(folder)
        self.certificate, self.target, self.redirect, self.seen = certificate, target, None, []
        proxy = self

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self):
                body = self.rfile.read(int(self.headers["Content-Length"]))
                proxy.seen.append((self.path, len(body)))
                if proxy.redirect:
                    self.send_response(307)
                    self.send_header("Location", proxy.redirect + self.path)
                    self.end_headers()
                    return
                upstream = http.client.HTTPConnection("127.0.0.1", proxy.target, timeout=60)
                headers = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "connection")}
                try:
                    upstream.request("POST", self.path, body, headers)
                    reply = upstream.getresponse()
                    status, content = reply.status, reply.read()
                except OSError:
                    status, content = 502, b"<html>Bad gateway</html>"
                self.send_response(status)
                self.send_header("Content-Length", str(len(content)))
                self.end_headers()
                self.wfile.write(content)

            def log_message(self, *args):
                pass

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.handle_error = lambda *args: None  # a client that refuses the certificate
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(str(folder / "cert.pem"), key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        self.url = f"https://localhost:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()


class World:
    def __init__(self, folder, server_exe, upstream_exe):
        server_store, upstream_store = folder / "server.sqlite", folder / "upstream.sqlite"
        self.serve = Serve(server_exe, server_store)
        self.proxy = Proxy(folder, self.serve.port)
        self.trust = ssl.create_default_context(cafile=self.proxy.certificate)
        self.trust.cafile = str(self.proxy.certificate)  # for BRIDGE_BIN
        self.server = bridge.http_server(self.proxy.url, self.trust)
        device = bridge.new_device()
        status, reply = self.server("POST", "/v1/claim", {"secret": SECRET, "name": "bridge", "device": device})
        assert status == 200, (status, reply)
        upstream_store.touch()
        self.upstream = bridge.Upstream(upstream_exe, upstream_store)
        self.fork = bridge.Upstream(server_exe, server_store)
        self.state_file = folder / "state.json"
        bridge.save_file(self.state_file, bridge.new_state(reply["token"], device))

    def export(self, side):
        return json.loads(side.run("export"))

    def sync(self, server=None, token=None):
        state = json.loads(self.state_file.read_text(encoding="utf-8"))
        if token:
            state["token"] = token
        return bridge.sync(self.upstream, server or self.server, state,
                           lambda s: bridge.save_file(self.state_file, s))

    def settle(self):
        for _ in range(3):
            counts = self.sync()
        return counts

    def titles(self, side):
        return sorted(t["title"] for t in self.export(side)["tasks"])


def raises(action):
    try:
        action()
    except Exception as error:
        return f"{type(error).__name__}: {error}"
    return ""


def both_ways(w, check):
    w.upstream.run("project-add", "Shared", "--key", "SHR")
    w.upstream.run("add", "SHR", "From upstream")
    w.settle()
    w.fork.run("add", "SHR", "From the server")
    w.settle()
    check("both directions over https", w.titles(w.upstream) == w.titles(w.fork) ==
          ["From the server", "From upstream"], [w.titles(w.upstream), w.titles(w.fork)])


def untrusted_certificate(w, check):
    w.upstream.run("add", "SHR", "Held back")
    before = len(w.proxy.seen)
    error = raises(lambda: w.sync(bridge.http_server(w.proxy.url)))  # the system's own trust
    check("an untrusted certificate is refused", "CERTIFICATE_VERIFY_FAILED" in error or "invalid peer certificate" in error, error)
    check("and nothing was sent", len(w.proxy.seen) == before, w.proxy.seen[before:])
    w.settle()
    check("the change goes once it can", w.titles(w.fork).count("Held back") == 1, w.titles(w.fork))


def plain_http(w, check):
    error = raises(lambda: bridge.http_server("http://example.com"))
    check("plain http to another computer is refused", error.startswith("ValueError"), error)
    local = bridge.http_server(f"http://127.0.0.1:{w.serve.port}")
    check("plain http to this computer works", not raises(lambda: w.sync(local)))


def redirect(w, check):
    folder = Path(w.state_file).parent / "elsewhere"  # its certificate must not replace the first
    folder.mkdir()
    elsewhere = Proxy(folder, w.serve.port)
    w.proxy.redirect = elsewhere.url
    error = raises(lambda: w.sync())
    w.proxy.redirect = None
    check("a redirect is an error", "server 307" in error, error)
    check("and the token does not follow it", not elsewhere.seen, elsewhere.seen)


def wrong_token(w, check):
    error = raises(lambda: w.sync(token="0" * 64))
    check("a wrong token is reported as 401", "server 401" in error, error)
    check("and the next sign-in still works", not raises(w.sync))


def server_down(w, check):
    w.upstream.run("add", "SHR", "While down")
    port = w.serve.port
    w.serve.stop()
    error = raises(w.sync)
    check("a stopped server is an error", "server 502" in error, error)
    w.serve = Serve(w.fork.exe, w.fork.store, port)
    w.settle()
    check("sent once after it returns", w.titles(w.fork).count("While down") == 1, w.titles(w.fork))


def large(w, check):
    decorated(w, w.upstream, 1200, "x" * 2000)
    expected = full(w, w.upstream)
    before = len(w.proxy.seen)
    w.settle()
    sizes = [size for _, size in w.proxy.seen[before:]]
    print(f"     largest request {max(sizes)} bytes")
    check("a large upload arrives whole", full(w, w.fork)["tasks"] == full(w, w.upstream)["tasks"]
          and len(full(w, w.fork)["tasks"]) == len(expected["tasks"]), len(full(w, w.fork)["tasks"]))
    other = w.state_file.parent / "second.sqlite"
    other.touch()
    w.upstream = bridge.Upstream(w.upstream.exe, other)
    old = json.loads(w.state_file.read_text(encoding="utf-8"))  # the same sign-in, starting over
    bridge.save_file(w.state_file, bridge.new_state(old["token"], old["device"]))
    w.settle()
    check("a second, empty store downloads it all", full(w, w.upstream) == full(w, w.fork),
          [len(full(w, w.upstream)["tasks"]), len(full(w, w.fork)["tasks"])])


def main(server_exe, upstream_exe):
    failures = []

    def check(name, ok, detail=""):
        print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:400]}"), flush=True)
        if not ok:
            failures.append(name)

    with tempfile.TemporaryDirectory() as folder:
        world = World(Path(folder), server_exe, upstream_exe)
        try:
            for case in (both_ways, untrusted_certificate, plain_http, redirect, wrong_token, server_down, large):
                print(case.__name__.replace("_", " "), flush=True)
                try:
                    case(world, check)
                except Exception as error:
                    check("ran", False, f"{type(error).__name__}: {str(error)[:600]}")
        finally:
            world.serve.stop()

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main(exes[0], exes[-1]))
