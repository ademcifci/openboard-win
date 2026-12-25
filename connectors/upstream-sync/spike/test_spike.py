"""`python test_spike.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

The server is the first command answering `sync http` on its own store; edits "on the other side" are
made on that store. No network and no credential store.
"""

import json
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import bridge

SECRET = "spike-secret-0123456789abcdef"


def world(folder, server_exe, upstream_exe):
    server_store, upstream_store = folder / "server.sqlite", folder / "upstream.sqlite"
    env = {**os.environ, "OPENBOARD_SETUP_SECRET": SECRET}

    def server(method, path, body, bearer=None):
        request = {"method": method, "path": path, "bearer": bearer, "body": json.dumps(body)}
        done = subprocess.run([server_exe, "--store", str(server_store), "sync", "http"],
                              input=json.dumps(request), capture_output=True, encoding="utf-8", env=env)
        if done.returncode:
            raise RuntimeError(done.stderr)
        response = json.loads(done.stdout)
        return response["status"], json.loads(response["body"])

    device = bridge.new_device()
    status, reply = server("POST", "/v1/claim", {"secret": SECRET, "name": "bridge", "device": device})
    assert status == 200, reply
    upstream_store.touch()
    state_file = folder / "state.json"
    state_file.write_text(json.dumps(bridge.new_state(reply["token"], device)))
    server.totp = reply["totp"]  # for a second sign-in
    return bridge.Upstream(upstream_exe, upstream_store), bridge.Upstream(server_exe, server_store), server, state_file


def main(server_exe, upstream_exe):
    failures = []

    def check(name, ok, detail=""):
        print(("ok   " if ok else "FAIL ") + name + ("" if ok else f": {detail}"))
        if not ok:
            failures.append(name)

    with tempfile.TemporaryDirectory() as folder:
        upstream, fork, server, state_file = world(Path(folder), server_exe, upstream_exe)

        def round_(crash=None):
            state = json.loads(state_file.read_text())
            save = lambda s: state_file.write_text(json.dumps(s))
            counts = bridge.sync(upstream, server, state, save, crash)
            if counts["refused"]:
                print("     refused:", counts["refusals"])
            return counts

        def board(side):
            export = json.loads(side.run("export"))
            return {key: sorted(({k: v for k, v in row.items() if k not in ("agent", "agent_session")}
                                 for row in export[key]), key=lambda row: row["id"])
                    for key in ("projects", "lanes", "tasks")}

        def same(name):
            a, b = board(upstream), board(fork)
            diff = {k: (a[k], b[k]) for k in a if a[k] != b[k]}
            check(name, not diff, json.dumps(diff, indent=1)[:1500])

        def titles(side):
            return sorted(t["title"] for t in board(side)["tasks"])

        def pause():
            time.sleep(0.05)

        def settle():
            round_()
            return round_()

        upstream.run("project-add", "Shared", "--key", "SHR")
        upstream.run("add", "SHR", "From upstream")
        settle()
        same("upstream project and task reach the server")

        fork.run("add", "SHR", "From the server")
        settle()
        same("server task reaches upstream")

        pause()
        upstream.run("edit", "SHR-1", "--title", "Renamed upstream")
        settle()
        same("upstream title edit")
        history = fork.run("history", "SHR-1")
        check("History on the server names upstream", "upstream" in history, history)
        check("a sequential edit is not reported as a clash", "replaced by sync" not in history, history)

        pause()
        fork.run("edit", "SHR-1", "--title", "Renamed on server")
        settle()
        same("server title edit")

        pause()
        upstream.run("move", "SHR-1", "doing")
        fork.run("done", "SHR-2")
        settle()
        same("status moves both ways")

        pause()
        upstream.run("edit", "SHR-1", "--title", "offline upstream, older")
        pause()
        fork.run("edit", "SHR-1", "--title", "offline server, newer")
        settle()
        same("competing edits, server newer: converge")
        check("newer server edit wins", "offline server, newer" in titles(upstream), titles(upstream))

        pause()
        fork.run("edit", "SHR-1", "--title", "offline server, older")
        pause()
        upstream.run("edit", "SHR-1", "--title", "offline upstream, newer")
        settle()
        same("competing edits, upstream newer: converge")
        check("newer upstream edit wins", "offline upstream, newer" in titles(fork), titles(fork))

        for point in ("after-push", "after-apply"):
            pause()
            upstream.run("add", "SHR", f"upstream {point}")
            fork.run("add", "SHR", f"server {point}")
            try:
                round_(crash=point)
            except SystemExit:
                pass
            settle()
            same(f"restart after a crash {point}")
            names = titles(fork)
            check(f"nothing lost or doubled {point}", len(names) == len(set(names))
                  and {f"upstream {point}", f"server {point}"} <= set(names), names)

        quiet = settle()
        check("no-change round is quiet", not any(quiet[k] for k in ("pushed", "applied", "older", "refused")), quiet)

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main(exes[0], exes[-1]))
