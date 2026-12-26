"""`python test_loss.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Two ways data could be lost: rows older than upstream's change feed, and server changes upstream refuses.
A store is made "older than the feed" by emptying its feed tables.
"""

import json
import sqlite3
import sys
import tempfile
import time
from contextlib import closing
from pathlib import Path

import bridge
from test_spike import world


class Case:
    def __init__(self, folder, exes):
        self.upstream, self.fork, self.server, self.state_file = world(Path(folder), *exes)
        self.upstream.run("project-add", "Shared", "--key", "SHR")
        for title in ("Kept", "Edited", "Doomed"):
            self.upstream.run("add", "SHR", title)

    def state(self):
        return json.loads(self.state_file.read_text())

    def keep(self, state):
        self.state_file.write_text(json.dumps(state))

    def forget_feed(self):
        with closing(sqlite3.connect(self.upstream.store)) as db, db:
            db.execute("DELETE FROM change_feed")
            db.execute("DELETE FROM field_clock")

    def round(self):
        return bridge.sync(self.upstream, self.server, self.state(), self.keep)

    def settle(self):
        for _ in range(3):
            counts = self.round()
        return counts

    def titles(self, side):
        return sorted(t["title"] for t in json.loads(side.run("export"))["tasks"])

    def board(self, side):
        export = json.loads(side.run("export"))
        return {key: sorted((x["id"], x.get("title") or x.get("name"), x.get("lane_id"), x.get("sort_order"))
                            for x in export[key]) for key in ("projects", "lanes", "tasks")}

    def number(self, title):
        export = json.loads(self.upstream.run("export"))
        return next(f"SHR-{t['number']}" for t in export["tasks"] if t["title"] == title)

    def id(self, title):
        return next(t["id"] for t in json.loads(self.fork.run("export"))["tasks"] if t["title"] == title)


def quiet(counts):
    return not any(counts[k] for k in ("pushed", "applied", "refused"))


def old_board(c, check):
    c.forget_feed()
    c.settle()
    check("a board older than the feed arrives whole", c.board(c.upstream) == c.board(c.fork),
          [c.board(c.upstream), c.board(c.fork)])
    history = c.fork.run("history", "SHR-1")
    check("without History rows for it", "upstream" not in history, history)
    check("then quiet", quiet(c.round()))


def old_rows_edited(c, check):
    doomed, edited = c.number("Doomed"), c.number("Edited")
    c.forget_feed()
    c.upstream.run("edit", edited, "--title", "Edited since")
    c.upstream.run("edit", doomed, "--title", "Edited then deleted")
    c.upstream.run("delete", doomed, "--yes")
    c.settle()
    check("edits to old rows do not stop sync", c.titles(c.fork) == c.titles(c.upstream),
          [c.titles(c.upstream), c.titles(c.fork)])
    check("the later edit is what arrives", "Edited since" in c.titles(c.fork), c.titles(c.fork))


def old_rows_never_win(c, check):
    c.forget_feed()
    c.settle()
    c.fork.run("edit", "SHR-1", "--title", "Renamed on the server")
    c.fork.run("delete", "SHR-3", "--yes")
    old = c.state()
    c.keep(bridge.new_state(old["token"], old["device"]))  # starting over sends the old rows again
    c.settle()
    titles = c.titles(c.fork)
    check("a newer server edit survives", "Renamed on the server" in titles, titles)
    check("a server delete stays", "Doomed" not in titles, titles)


def refused(c, check):
    c.settle()
    wall = int(time.time() * 1000)
    state = c.state()
    cell = {"t": "task", "r": c.id("Kept"), "c": "title", "v": "", "h": wall * 65536, "d": "other", "n": 1}
    status, reply = c.server("POST", "/v1/sync", {"protocol": bridge.PROTOCOL, "device": state["device"],
                             "vector": {}, "changes": {"vector": {}, "cells": [cell], "orders": [], "tombstones": []}},
                             state["token"])
    assert status == 200, reply
    first = c.round()
    check("a change upstream refuses is kept", first["refused"] == 1 and len(c.state()["held"]) == 1,
          [first, c.state()["held"]])
    second, third = c.round(), c.round()
    check("offered once more, then left a while", (second["refused"], third["refused"]) == (1, 0),
          [second, third])
    check("still kept", len(c.state()["held"]) == 1, c.state()["held"])
    time.sleep(0.05)
    c.fork.run("edit", "SHR-1", "--title", "Fixed on the server")
    c.settle()
    check("a newer change replaces it", not c.state()["held"], c.state()["held"])
    check("and arrives", "Fixed on the server" in c.titles(c.upstream), c.titles(c.upstream))


def offered_again(c, check):
    c.settle()
    task = c.id("Kept")
    wall = int(time.time() * 1000) + 1000
    line = {"id": "0123456789abcdef:1", "clock": f"{wall:013}-0000-0123456789abcdef", "at": wall,
            "device": "0123456789abcdef", "actor": "sync", "entity": "task", "entity_id": task,
            "project_id": "", "op": "set", "field": "title", "old": "Kept", "new": "Held, then applied"}
    state = c.state()
    state["held"] = {line["id"]: {"line": line, "tries": 1, "due": 0}}
    c.keep(state)
    c.round()
    check("a kept change goes through when it can", "Held, then applied" in c.titles(c.upstream),
          c.titles(c.upstream))
    check("and is let go", not c.state()["held"], c.state()["held"])


def main(exes):
    failures = []

    def check(name, ok, detail=""):
        print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:600]}"), flush=True)
        if not ok:
            failures.append(name)

    for case in (old_board, old_rows_edited, old_rows_never_win, refused, offered_again):
        print(case.__name__.replace("_", " "), flush=True)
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
