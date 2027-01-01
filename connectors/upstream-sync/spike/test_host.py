"""`python test_host.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, with BRIDGE_BIN built with `test-hooks`.

Installs the Rust connector into upstream's own connector host and drives it from there. The store, the
connectors folder, the connector's state and every secret are temporary; no password store is used.
"""

import contextlib
import json
import os
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import bridge
from test_https import SECRET, Serve
from test_peers import code

HERE = Path(__file__).resolve().parent


def package(folder):
    """The connector as it installs: the manifest and the program."""
    manifest = HERE.parent / "connector" / "connector.json"
    system = {"win32": "windows", "darwin": "macos"}.get(sys.platform, "linux")
    program = folder / json.loads(manifest.read_text(encoding="utf-8"))["run"][system]
    program.parent.mkdir(parents=True)
    shutil.copy(manifest, folder)
    binary = Path(os.environ["BRIDGE_BIN"])
    if os.name == "nt":
        binary = binary.with_suffix(".exe")  # CI passes the path without it
    shutil.copy(binary, program)
    return folder


def join(folder, exes, server, url, claimed, check):
    """A second computer, with a board of its own, meets the server that holds the first one's."""
    server_exe, upstream_exe = exes
    other = bridge.Upstream(upstream_exe, folder / "other" / "upstream.sqlite")
    fork = bridge.Upstream(server_exe, folder / "server.sqlite")
    Path(other.store).parent.mkdir()
    Path(other.store).touch()
    other.run("project-add", "Mine", "--key", "MINE")
    other.run("add", "MINE", "Only on the second computer")
    other.run("project-add", "Also shared", "--key", "SHR")  # the same key as the first computer's
    first = os.environ["OPENBOARD_CONNECTORS"]
    os.environ["OPENBOARD_CONNECTORS"] = str(folder / "other" / "connectors")

    def host(*args):
        done = subprocess.run([upstream_exe, "--store", other.store, "connector", *args],
                              capture_output=True, encoding="utf-8")
        return done.returncode, done.stdout + done.stderr

    def titles(side):
        return sorted(t["title"] for t in json.loads(side.run("export"))["tasks"])

    host("add", str(folder / "package"), "--yes")
    host("set", "server-sync", "server", url)
    time.sleep(30 - time.time() % 30 + 0.5)  # the server takes each code once
    host("set", "server-sync", "code", code(claimed["totp"]))
    done, out = host("run", "server-sync", "--check")
    check("the second computer signs in", done == 0, out)

    mine, theirs = titles(other), titles(fork)
    done, out = host("run", "server-sync")
    check("two boards with data: it asks", "Merge the two boards?" in out, out)
    done, out = host("run", "server-sync")
    check("and asks again until answered", "Merge the two boards?" in out, out)
    check("with nothing moved", (titles(other), titles(fork)) == (mine, theirs), [titles(other), titles(fork)])
    done, out = host("run", "server-sync", "--action", "not-now")
    done, out = host("run", "server-sync")
    check("Not Now stops the asking", "Merge the two boards?" not in out and "Not syncing" in out, out)
    check("and still moves nothing", (titles(other), titles(fork)) == (mine, theirs), titles(fork))
    done, out = host("run", "server-sync", "--action", "merge")
    host("run", "server-sync")
    both = sorted(mine + theirs)
    check("Merge puts both on both", titles(other) == both and titles(fork) == both,
          [out, titles(other), titles(fork)])
    copies = list((folder / "home").rglob("*.before-merge.json"))
    check("after saving a copy of the board", len(copies) == 1 and "Only on the second computer"
          in copies[0].read_text(encoding="utf-8"), copies)

    done, out = host("run", "server-sync")
    keys = [{p["id"]: p["key"] for p in json.loads(s.run("export"))["projects"]} for s in (other, fork)]
    check("two projects with one key get the same two keys on both sides",
          keys[0] == keys[1] and len(set(keys[0].values())) == len(keys[0]), keys)
    check("with nothing left to rename by hand", "share a key" not in out, out)

    done, out = host("remove", "server-sync", "--yes")
    empty(folder, exes, url, claimed, fork, check)
    os.environ["OPENBOARD_CONNECTORS"] = first


def empty(folder, exes, url, claimed, fork, check):
    """A third computer with nothing on it: nothing to merge, so nothing to ask."""
    upstream_exe = exes[1]
    store = folder / "third" / "upstream.sqlite"
    store.parent.mkdir()
    store.touch()
    third = bridge.Upstream(upstream_exe, store)
    os.environ["OPENBOARD_CONNECTORS"] = str(folder / "third" / "connectors")

    def host(*args):
        done = subprocess.run([upstream_exe, "--store", str(store), "connector", *args],
                              capture_output=True, encoding="utf-8")
        return done.returncode, done.stdout + done.stderr

    host("add", str(folder / "package"), "--yes")
    host("set", "server-sync", "server", url)
    time.sleep(30 - time.time() % 30 + 0.5)
    host("set", "server-sync", "code", code(claimed["totp"]))
    host("run", "server-sync", "--check")
    done, out = host("run", "server-sync")
    titles = lambda side: sorted(t["title"] for t in json.loads(side.run("export"))["tasks"])
    check("an empty computer is not asked", done == 0 and "Merge the two boards?" not in out, out)
    check("and gets the whole board", titles(third) == titles(fork) and titles(third), [titles(third), titles(fork)])
    host("remove", "server-sync", "--yes")


def sign_in_ages(folder, host, upstream, fork, claimed, titles, check):
    """The last week of a sign-in, and after it. Ages the connector's and the server's records of it."""
    token = next((folder / "home").rglob("*.token"))
    since = token.with_suffix(".since")

    def age(days):
        then = time.time() - days * 24 * 60 * 60
        since.write_text(str(int(then * 1000)))
        with contextlib.closing(sqlite3.connect(folder / "server.sqlite")) as db, db:
            db.execute("UPDATE obsync_http_token SET issued = ? WHERE device = ?",
                       (int(then), token.with_suffix(".device").read_text()))

    def validate():
        time.sleep(30 - time.time() % 30 + 0.5)
        host("set", "server-sync", "code", code(claimed["totp"]))
        return host("run", "server-sync", "--check")

    age(82)
    done, out = host("run", "server-sync")
    check("no warning with eight days left", done == 0 and "ign in again" not in out, out)
    age(84)
    done, out = host("run", "server-sync")
    check("warns in the last week", done == 0 and "ign in again within 6 days" in out, out)
    before = token.read_text()
    done, out = validate()
    check("a new code signs in again early", done == 0 and token.read_text() != before, out)
    done, out = host("run", "server-sync")
    check("which ends the warning", done == 0 and "ign in again" not in out, out)

    age(91)
    upstream.run("add", "SHR", "Made while signed out")
    before = titles(upstream)
    done, out = host("run", "server-sync")
    check("an expired sign-in asks for a code", done != 0 and "sign-in ended" in out and not token.exists(), out)
    done, out = validate()
    check("a new code signs in", done == 0 and token.exists(), out)
    done, out = host("run", "server-sync")
    check("and what was waiting is sent once", done == 0 and titles(upstream) == before
          and titles(fork).count("Made while signed out") == 1, [out, titles(upstream), titles(fork)])
    check("with nothing duplicated", len(titles(fork)) == len(set(titles(fork))), titles(fork))

    with contextlib.closing(sqlite3.connect(folder / "server.sqlite")) as db, db:
        db.execute("UPDATE obsync_http_token SET revoked = 1 WHERE device = ?",
                   (token.with_suffix(".device").read_text(),))
    done, out = host("run", "server-sync")
    check("a revoked sign-in asks for a code", done != 0 and "sign-in ended" in out and not token.exists(), out)
    done, out = validate()
    check("and a new code signs in", done == 0 and token.exists(), out)


def main(server_exe, upstream_exe):
    failures = []

    def check(name, ok, detail=""):
        print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:700]}"), flush=True)
        if not ok:
            failures.append(name)

    exes = (server_exe, upstream_exe)
    with tempfile.TemporaryDirectory() as folder:
        folder = Path(folder)
        os.environ.update(OPENBOARD_CONNECTORS=str(folder / "connectors"), OPENBOARD_SECRETS="file",
                          OPENBOARD_SERVER_SYNC_HOME=str(folder / "home"), BRIDGE_TOKEN_FILE="1")
        serve = Serve(server_exe, folder / "server.sqlite")
        try:
            url = f"http://127.0.0.1:{serve.port}"
            server = bridge.http_server(url)
            status, claimed = server("POST", "/v1/claim", {"secret": SECRET, "name": "owner",
                                                           "device": bridge.new_device()})
            assert status == 200, claimed
            upstream = bridge.Upstream(upstream_exe, folder / "upstream.sqlite")
            fork = bridge.Upstream(server_exe, folder / "server.sqlite")
            Path(upstream.store).touch()

            def host(*args):
                done = subprocess.run([upstream_exe, "--store", upstream.store, "connector", *args],
                                      capture_output=True, encoding="utf-8")
                return done.returncode, done.stdout + done.stderr

            def titles(side):
                return sorted(t["title"] for t in json.loads(side.run("export"))["tasks"])

            upstream.run("project-add", "Shared", "--key", "SHR")
            upstream.run("add", "SHR", "From upstream")
            done, out = host("add", str(package(folder / "package")), "--yes")
            check("upstream accepts the connector", done == 0, out)
            done, out = host("set", "server-sync", "server", url)
            check("the server address is set", done == 0, out)

            done, out = host("run", "server-sync")
            check("without a sign-in it asks for a code", done != 0 and "Not signed in" in out, out)
            done, out = host("set", "server-sync", "code", "000000")
            done, out = host("run", "server-sync", "--check")
            check("a wrong code is refused", done != 0 and "not right" in out, out)
            done, out = host("run", "server-sync", "--check")
            check("and is not sent twice", done != 0 and "used already" in out, out)
            host("set", "server-sync", "code", code(claimed["totp"]))
            done, out = host("run", "server-sync", "--check")
            check("the right code signs in", done == 0 and "Signed in" in out, out)
            done, out = host("show", "server-sync")
            kept = [s for s in json.loads(out)["settings"] if s["key"] == "code"]
            check("the used code is not shown", done == 0 and kept[0].get("value") == "saved", kept)
            done, out = host("run", "server-sync", "--check")
            check("checking again needs no new code", done == 0 and "Signed in" in out, out)

            done, out = host("run", "server-sync")
            check("a run sends the board", done == 0 and titles(fork) == ["From upstream"], [out, titles(fork)])
            fork.run("add", "SHR", "From the server")
            done, out = host("run", "server-sync")
            check("and receives from the server", done == 0 and len(titles(upstream)) == 2, [out, titles(upstream)])
            done, out = host("run", "server-sync")
            check("then is up to date", done == 0 and "Up to date" in out, out)
            port = serve.port
            serve.stop()
            upstream.run("add", "SHR", "While the server is down")
            done, out = host("run", "server-sync")
            check("a stopped server is said plainly", done != 0 and "Can't reach your server" in out, out)
            serve = Serve(server_exe, folder / "server.sqlite", port)
            done, out = host("run", "server-sync")
            check("and the change goes when it returns", done == 0 and "While the server is down" in titles(fork),
                  [out, titles(fork)])
            saved = "".join(p.read_text(errors="replace") for p in (folder / "home").rglob("*.json"))
            check("the token is not in the state file", '"token"' not in saved and saved, saved[:200])

            token = next((folder / "home").rglob("*.token")).read_text()
            done, log = host("log", "server-sync")
            check("nor in the log", token not in log, "token found")

            join(folder, exes, server, url, claimed, check)
            sign_in_ages(folder, host, upstream, fork, claimed, titles, check)

            token = next((folder / "home").rglob("*.token")).read_text()  # signed in again since
            done, out = host("remove", "server-sync", "--yes")
            check("removing signs out", done == 0 and not list((folder / "home").rglob("*.token")), out)
            status, _ = server("GET", "/v1/devices", {}, token)
            check("on the server too", status == 401, status)
        finally:
            serve.stop()

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main(exes[0], exes[-1]))
