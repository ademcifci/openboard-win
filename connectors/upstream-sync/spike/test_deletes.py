"""`python test_deletes.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Each case starts from a fresh board shared by both sides. The CLI has no lane or project delete, so a
lane is deleted with an `apply` line and a project with tombstones sent straight to the server.
"""

import json
import sys
import tempfile
import time
from pathlib import Path

import bridge
from test_spike import world

SHOWN = ("title", "name", "lane_id", "archived", "archived_at")


class Case:
    def __init__(self, folder, exes):
        self.upstream, self.fork, self.server, self.state_file = world(Path(folder), *exes)
        self.token = json.loads(self.state_file.read_text())["token"]
        self.upstream.run("project-add", "Shared", "--key", "SHR")
        self.upstream.run("add", "SHR", "Doomed")
        self.settle()

    def round(self, crash=None):
        state = json.loads(self.state_file.read_text())
        counts = bridge.sync(self.upstream, self.server, state,
                             lambda s: self.state_file.write_text(json.dumps(s)), crash)
        for refusal in counts["refusals"]:
            print("     refused:", refusal)
        return counts

    def settle(self):
        for _ in range(3):
            counts = self.round()
        return counts

    def export(self, side):
        return json.loads(side.run("export"))

    def board(self, side):
        export = self.export(side)
        return {key: {row["id"]: {k: row.get(k) for k in SHOWN if k in row} for row in export[key]}
                for key in ("projects", "lanes", "tasks")}

    def task(self, side, title):
        return next((t for t in self.export(side)["tasks"] if t["title"] == title), None)

    def delete_line(self, side, entity, entity_id, project_id):
        wall = int(time.time() * 1000)
        line = {"id": f"0123456789abcdef:{wall}", "clock": f"{wall:013}-0000-0123456789abcdef", "at": wall,
                "device": "0123456789abcdef", "actor": "test", "entity": entity, "entity_id": entity_id,
                "project_id": project_id, "op": "delete"}
        return json.loads(side.run("apply", stdin=json.dumps(line) + "\n"))


def state_of(task):
    return "gone" if task is None else "archived" if task.get("archived_at") else "live"


def upstream_delete(c, check):
    c.upstream.run("delete", "SHR-1", "--yes")
    c.settle()
    check("gone on the server", c.task(c.fork, "Doomed") is None, c.board(c.fork)["tasks"])
    check("stays gone upstream", c.task(c.upstream, "Doomed") is None, c.board(c.upstream)["tasks"])


def server_delete(c, check):
    c.fork.run("delete", "SHR-1", "--yes")
    quiet = c.settle()
    check("upstream keeps it archived", state_of(c.task(c.upstream, "Doomed")) == "archived",
          state_of(c.task(c.upstream, "Doomed")))
    check("not resurrected on the server", c.task(c.fork, "Doomed") is None, c.board(c.fork)["tasks"])
    check("then quiet", not any(quiet[k] for k in ("pushed", "applied", "refused")), quiet)


def restore_after_server_delete(c, check):
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    c.settle()
    task = c.task(c.fork, "Doomed")
    check("restoring upstream brings it back on the server", state_of(task) == "live",
          {"server": state_of(task), "upstream": state_of(c.task(c.upstream, "Doomed"))})
    check("both boards match", c.board(c.upstream) == c.board(c.fork), [c.board(c.upstream), c.board(c.fork)])
    history = c.fork.run("history", "SHR-1")
    check("History says restored", "restored" in history, history)
    quiet = c.settle()
    check("then quiet", not any(quiet[k] for k in ("pushed", "applied", "refused")), quiet)


def crash_while_reviving(c, check):
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    for point in ("after-push", "after-apply"):
        try:
            c.round(crash=point)
        except SystemExit:
            pass
    c.settle()
    titles = [t["title"] for t in c.export(c.fork)["tasks"]]
    check("revived once after crashes", titles == ["Doomed"], titles)


def crash_before_a_delete_is_applied(c, check):
    c.fork.run("delete", "SHR-1", "--yes")
    state = json.loads(c.state_file.read_text())

    def die_on_first_save(s):  # the save that precedes `apply`
        c.state_file.write_text(json.dumps(s))
        raise SystemExit(3)

    try:
        bridge.sync(c.upstream, c.server, state, die_on_first_save)
    except SystemExit:
        pass
    assert state_of(c.task(c.upstream, "Doomed")) == "live", "the crash came too late"
    c.settle()
    check("the delete still lands", state_of(c.task(c.upstream, "Doomed")) == "archived"
          and c.task(c.fork, "Doomed") is None, c.board(c.fork)["tasks"])


def edit_after_server_delete(c, check):
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("edit", "SHR-1", "--title", "Edited while archived")
    c.settle()
    task = c.task(c.fork, "Edited while archived")
    check("editing the archived copy leaves no broken row on the server",
          task is None or bool(task.get("project_id") and task.get("lane_id")), task)
    print("     server:", state_of(task), "/ upstream:",
          state_of(c.task(c.upstream, "Edited while archived")))


def versus(first, second):
    """`first` then, later, `second`, neither side having seen the other."""
    def case(c, check):
        for side, what in (first, second):
            store = c.upstream if side == "upstream" else c.fork
            if what == "delete":
                store.run("delete", "SHR-1", "--yes")
            else:
                store.run("edit", "SHR-1", "--title", "Edited")
            time.sleep(0.05)
        c.settle()
        a = c.task(c.upstream, "Edited") or c.task(c.upstream, "Doomed")
        b = c.task(c.fork, "Edited") or c.task(c.fork, "Doomed")
        a_state, b_state = state_of(a), state_of(b)
        # Upstream archives what it was told to delete, so archived there and gone here agrees.
        agreed = (a_state, b_state) in (("live", "live"), ("gone", "gone"), ("archived", "gone")) and (
            a_state != "live" or a["title"] == b["title"])
        check("the two sides agree", agreed, {"upstream": a_state, "server": b_state})
        # A server delete beats a later server edit; an upstream edit after a server delete revives.
        if second == ("upstream", "edit"):
            check("the later edit keeps the task", b_state == "live", {"server": b_state})
        else:
            check("the later delete removes it", b_state == "gone", {"server": b_state})
    return case


def lane_delete(where):
    def case(c, check):
        c.upstream.run("lane-add", "SHR", "Review", "--status", "doing")
        c.settle()
        side = c.upstream if where == "upstream" else c.fork
        export = c.export(side)
        lane = next(x for x in export["lanes"] if x["name"] == "Review")
        summary = c.delete_line(side, "lane", lane["id"], lane["project_id"])
        assert not summary["refused"], summary
        c.settle()
        for name, other in (("upstream", c.upstream), ("the server", c.fork)):
            lanes = [x["name"] for x in c.export(other)["lanes"]]
            check(f"lane gone on {name}", "Review" not in lanes, lanes)
    return case


def server_project_delete(c, check):
    export = c.export(c.fork)
    wall = int(time.time() * 1000) * 65536
    rows = [(t, row["id"]) for t in ("project", "lane", "task") for row in export[t + "s"]]
    tombs = [{"t": t, "r": r, "h": wall, "d": "peer", "n": n} for n, (t, r) in enumerate(rows, 1)]
    status, reply = c.server("POST", "/v1/sync", {
        "protocol": bridge.PROTOCOL, "device": json.loads(c.state_file.read_text())["device"], "vector": {},
        "changes": {"vector": {}, "cells": [], "orders": [], "tombstones": tombs}}, c.token)
    assert status == 200, reply
    assert not c.export(c.fork)["projects"], "the server kept the project"
    c.settle()
    board = c.board(c.upstream)
    check("upstream project is archived", all(p.get("archived") for p in board["projects"].values()),
          board["projects"])
    check("upstream tasks are archived", all(t.get("archived_at") for t in board["tasks"].values()),
          board["tasks"])
    check("nothing comes back on the server", not c.export(c.fork)["projects"], c.board(c.fork))
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    c.settle()
    check("restoring a task of a deleted project does not stall the bridge",
          not c.export(c.fork)["tasks"] and not c.export(c.fork)["projects"], c.board(c.fork))


CASES = {
    "upstream deletes a task": upstream_delete,
    "server deletes a task": server_delete,
    "restore upstream after a server delete": restore_after_server_delete,
    "edit upstream after a server delete": edit_after_server_delete,
    "crashes while reviving": crash_while_reviving,
    "crash before a server delete is applied": crash_before_a_delete_is_applied,
    "server delete, later upstream edit": versus(("fork", "delete"), ("upstream", "edit")),
    "upstream edit, later server delete": versus(("upstream", "edit"), ("fork", "delete")),
    "upstream delete, later server edit": versus(("upstream", "delete"), ("fork", "edit")),
    "server edit, later upstream delete": versus(("fork", "edit"), ("upstream", "delete")),
    "upstream deletes an empty lane": lane_delete("upstream"),
    "server deletes an empty lane": lane_delete("fork"),
    "server deletes a project": server_project_delete,
}


def main(exes):
    failures = []
    for title, case in CASES.items():
        print(title)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {detail}"))
            if not ok:
                failures.append(f"{title}: {name}")

        with tempfile.TemporaryDirectory() as folder:
            try:
                case(Case(folder, exes), check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:600]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
