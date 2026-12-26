"""`python test_kill.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

The bridge runs as its own process and dies without any cleanup, then runs again until a run finishes.
With BRIDGE_BIN set that process is the Rust connector, built with its `test-hooks` feature.

Every step: it exits just before or just after the Nth state save, `openboard` call or server request,
for every N. Random kills: the process, or its whole tree, is terminated at moments that get later.
"""

import contextlib
import json
import os
import random
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import bridge
from test_deletes import Case
from test_https import Serve
from test_links import pin, step, view
from test_paging import decorated, full

DIED = 9


def run_bridge(state_file, server_exe, server_store, upstream_exe, upstream_store):
    """The child process: one `sync`. BRIDGE_DIE="3:after" exits after its third step."""
    die_at, _, when = os.environ.get("BRIDGE_DIE", "0:").partition(":")
    steps = [0]

    def stepping(function):
        def call(*args, **kwargs):
            steps[0] += 1
            if steps[0] == int(die_at) and when == "before":
                os._exit(DIED)
            result = function(*args, **kwargs)
            if steps[0] == int(die_at) and when == "after":
                os._exit(DIED)
            return result
        return call

    def server(method, path, body, bearer=None):
        request = {"method": method, "path": path, "bearer": bearer, "body": json.dumps(body)}
        done = subprocess.run([server_exe, "--store", server_store, "sync", "http"], input=json.dumps(request),
                              capture_output=True, encoding="utf-8")
        if done.returncode:
            raise RuntimeError(done.stderr)
        response = json.loads(done.stdout)
        return response["status"], json.loads(response["body"])

    bridge.MAX_PUSH = int(os.environ.get("BRIDGE_PUSH", bridge.MAX_PUSH))
    upstream = bridge.Upstream(upstream_exe, upstream_store)
    upstream.run = stepping(upstream.run)
    state = json.loads(Path(state_file).read_text(encoding="utf-8"))
    bridge.sync(upstream, stepping(server), state, stepping(lambda s: bridge.save_file(state_file, s)))


@contextlib.contextmanager
def board(exes):
    """A fresh case; the Rust connector also needs the server listening."""
    with tempfile.TemporaryDirectory() as folder:
        c = Case(folder, exes)
        c.serve = Serve(c.fork.exe, c.fork.store) if os.environ.get("BRIDGE_BIN") else None
        try:
            yield c
        finally:
            if c.serve:
                c.serve.stop()  # before its store is removed


def command(c):
    if c.serve:
        return [os.environ["BRIDGE_BIN"], "sync", "--openboard", c.upstream.exe, "--store", c.upstream.store,
                "--state", str(c.state_file), "--server", f"http://127.0.0.1:{c.serve.port}"]
    return [sys.executable, __file__, "--run", str(c.state_file), c.fork.exe, c.fork.store, c.upstream.exe,
            c.upstream.store]


def finish(c, **env):
    """One run to completion, which must succeed."""
    done = subprocess.run(command(c), env={**os.environ, **env}, capture_output=True, encoding="utf-8")
    if done.returncode not in (0, DIED):
        raise RuntimeError(done.stderr[-600:])
    return done.returncode


def settle(c):
    for _ in range(3):
        finish(c)


def outcome(c):
    """Both sides' boards, without the order of ties that depends on random ids.

    Upstream's archived copies of tasks deleted on the server are listed apart: the server has none.
    """
    a, b = full(c, c.upstream), full(c, c.fork)
    kept = {t[0] for t in a["tasks"] if t[4]}
    a = {"tasks": [t for t in a["tasks"] if t[0] not in kept],
         "links": [x for x in a["links"] if not kept & set(x)],
         "outside": [x for x in a["outside"] if x[0] not in kept],
         "pins": [x for x in a["pins"] if x not in kept]}
    # Of the two looping links the lower id stays, and ids are random: between runs, either direction is right.
    loop = {"Task 00004", "Task 00005"}
    got = {side: {k: sorted(tuple(sorted(x)) if k == "links" and set(x) == loop else x for x in v)
                  for k, v in rows.items()} for side, rows in (("up", a), ("server", b))}
    return a, b, {**got, "archived": sorted(kept)}


# What waits to be synced when the killing starts.

def mixed(c):
    """Both directions at once: edits, deletes, a revival, a clash and a blocking cycle, pushed in parts."""
    decorated(c, c.upstream, 6)
    settle(c)
    number = {t["title"]: f"SHR-{t['number']}" for t in c.export(c.upstream)["tasks"]}
    step(c, "fork", "delete", number["Task 00001"], "--yes")
    step(c, "upstream", "edit", number["Task 00001"], "--title", "Edited after the delete")
    step(c, "fork", "delete", number["Task 00002"], "--yes")
    step(c, "upstream", "delete", number["Task 00003"], "--yes")
    step(c, "upstream", "add", "SHR", "New upstream")
    step(c, "fork", "add", "SHR", "New on the server")
    step(c, "upstream", "link", number["Task 00004"], "blocks", number["Task 00005"])
    step(c, "fork", "link", number["Task 00005"], "blocks", number["Task 00004"])
    pin(c, "fork", "Doomed", "pin-server", 99)


def download(c):
    decorated(c, c.fork, 200)


SCENARIOS = {"mixed": (mixed, {"BRIDGE_PUSH": "2000"}), "download": (download, {})}


def every_step(exes, name, check):
    build, env = SCENARIOS[name]
    reference = None
    for when in ("before", "after"):
        n, points = 0, 0
        while True:
            with board(exes) as c:
                build(c)
                if reference is None:
                    finish(c, **env)
                    settle(c)
                    a, b, reference = outcome(c)
                    check(f"{name}, unkilled: sides agree", a == b, view(c, c.upstream))
                    if name == "mixed":
                        titles = {t[0] for t in b["tasks"]}
                        check("mixed, unkilled: the deletes and the revival landed",
                              reference["archived"] == ["Task 00002"] and "Edited after the delete" in titles
                              and not {"Task 00002", "Task 00003"} & titles, [reference["archived"], sorted(titles)])
                    continue
                n += 1
                died = finish(c, BRIDGE_DIE=f"{n}:{when}", **env)
                if died != DIED:
                    break
                points += 1
                finish(c, **env)
                settle(c)
                a, b, got = outcome(c)
                if a != b or got != reference:
                    check(f"{name}: dies {when} step {n}", False,
                          {k: (len(a[k]), len(b[k])) for k in a if a[k] != b[k] or got["up"][k] != reference["up"][k]})
        check(f"{name}: all {points} points, dying {when} each", points > 5, points)


def kill(process, tree):
    if tree and os.name == "nt":
        subprocess.run(["taskkill", "/T", "/F", "/PID", str(process.pid)], capture_output=True)
    elif tree:
        os.killpg(process.pid, 9)
    else:
        process.kill()  # its `openboard` child runs on
    process.wait()


def random_kills(exes, check, count, notes, side, label):
    with board(exes) as c:
        decorated(c, getattr(c, side), count, notes)
        expected = full(c, getattr(c, side))
        began, kills, errors, delay, mid = time.time(), 0, [], 0.3, 0
        for attempt in range(80):
            tree = attempt % 2 == 0
            process = subprocess.Popen(command(c), stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
                                       start_new_session=os.name != "nt")
            try:
                process.wait(delay * random.uniform(0.5, 1.5))
            except subprocess.TimeoutExpired:
                kill(process, tree)
                kills += 1
                state = json.loads(c.state_file.read_text(encoding="utf-8"))  # must never be half written
                mid += bool(state["pending"] or state["inbox"])
                delay *= 1.12
                continue
            if process.returncode == 0:
                break
            errors.append(process.stderr.read()[-300:])
        settle(c)
        print(f"     {kills} kills, {mid} with a transfer unfinished, {time.time() - began:.0f}s")
        for error in errors[:3]:
            print("     run failed:", error)
        check(f"{label}: no run failed by itself", not errors, len(errors))
        check(f"{label}: killed while a transfer was unfinished", mid > 0, kills)
        a, b = full(c, c.upstream), full(c, c.fork)
        for key in expected:
            check(f"{label}: {key}", a[key] == b[key] == expected[key],
                  {"expected": len(expected[key]), "upstream": len(a[key]), "server": len(b[key])})


def main(exes):
    failures = []

    def check(name, ok, detail=""):
        print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:400]}"), flush=True)
        if not ok:
            failures.append(name)

    seed = int(os.environ.get("KILL_SEED", time.time()))
    random.seed(seed)
    print("seed", seed)
    cases = {f"every step, {name}": lambda name=name: every_step(exes, name, check) for name in SCENARIOS}
    cases["random kills, download"] = lambda: random_kills(exes, check, 600, "", "fork", "download")
    cases["random kills, upload"] = lambda: random_kills(exes, check, 1200, "x" * 2000, "upstream", "upload")
    for title, case in cases.items():
        print(title, flush=True)
        try:
            case()
        except Exception as error:
            check("ran", False, f"{type(error).__name__}: {str(error)[:600]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    if sys.argv[1] == "--run":
        run_bridge(*sys.argv[2:])
    else:
        exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
        sys.exit(main((exes[0], exes[-1])))
