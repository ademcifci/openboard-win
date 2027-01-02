"""`python test_parents.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Parent items and logged time. Parents are set with `apply` lines, the same on both sides.
"""

import contextlib
import sqlite3
import sys
import tempfile
from pathlib import Path

import bridge
from test_deletes import Case
from test_planning import send


def set_parent(c, side, child, parent):
    task = c.task(side, child)
    new = c.task(side, parent)["id"] if parent else None
    send(c, side, "task", task["id"], "set", field="parent_id", old=task.get("parent_id"), new=new)


def parents(c, side):
    tasks = c.export(side)["tasks"]
    title = {t["id"]: t["title"] for t in tasks}
    return {t["title"]: title.get(t["parent_id"], t["parent_id"]) for t in tasks if t["parent_id"]}


def agree(c, check, name, expected):
    a, b = parents(c, c.upstream), parents(c, c.fork)
    check(name, a == b == expected, {"upstream": a, "server": b})


def times(c, side):
    """Logged time: an export holds the entries that have ended."""
    export = c.export(side)
    title = {t["id"]: t["title"] for t in export["tasks"]}
    return sorted((title[x["task_id"]], x["seconds"], x["note"])
                  for x in export["time_entries"])


def running(c, side):
    """A running timer is in no export, so this reads the store."""
    with contextlib.closing(sqlite3.connect(side.store)) as db:
        return db.execute("SELECT id FROM task_time_entry WHERE ended_at IS NULL").fetchall()


def same_time(c, check, name, expected):
    a, b = times(c, c.upstream), times(c, c.fork)
    check(name, a == b == expected, {"upstream": a, "server": b})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def two(c):
    c.upstream.run("add", "SHR", "Other")
    c.settle()


def children_before_parents(where):
    """Every child is made, and so listed, before its parent; each row goes in a request of its own."""
    def case(c, check):
        side = getattr(c, where)
        expected = {}
        for n in range(6):
            side.run("add", "SHR", f"Child {n}")
            side.run("add", "SHR", f"Parent {n}")
            set_parent(c, side, f"Child {n}", f"Parent {n}")
            expected[f"Child {n}"] = f"Parent {n}"
        limit, bridge.MAX_PUSH = bridge.MAX_PUSH, 1
        try:
            c.settle()
        finally:
            bridge.MAX_PUSH = limit
        agree(c, check, "every child keeps its parent", expected)
        quiet(c, check)
    return case


def both_ways(c, check):
    two(c)
    set_parent(c, c.upstream, "Doomed", "Other")
    c.settle()
    agree(c, check, "upstream sets a parent", {"Doomed": "Other"})
    history = c.fork.run("history", "SHR-1")
    check("History on the server names it", "SHR-2" in history, history)
    set_parent(c, c.fork, "Doomed", None)
    c.settle()
    agree(c, check, "server clears it", {})
    set_parent(c, c.fork, "Other", "Doomed")
    c.settle()
    agree(c, check, "server sets one", {"Other": "Doomed"})
    set_parent(c, c.upstream, "Other", None)
    c.settle()
    agree(c, check, "upstream clears it", {})
    quiet(c, check)


def parent_deleted(where):
    def case(c, check):
        two(c)
        set_parent(c, c.upstream, "Doomed", "Other")
        c.settle()
        getattr(c, where).run("delete", "SHR-2", "--yes")
        c.settle()
        agree(c, check, "the child lets go", {})
        check("and stays", c.task(c.upstream, "Doomed") and c.task(c.fork, "Doomed")
              and not c.task(c.upstream, "Doomed")["archived_at"], c.board(c.fork))
        quiet(c, check)
    return case


def deleted_while_assigned(deleter, assigner):
    """One side deletes an item while the other, not knowing, makes it a parent."""
    def case(c, check):
        two(c)
        getattr(c, deleter).run("delete", "SHR-2", "--yes")
        set_parent(c, getattr(c, assigner), "Doomed", "Other")
        c.settle()
        agree(c, check, "the child has no parent", {})
        check("and is kept", c.task(c.upstream, "Doomed") and c.task(c.fork, "Doomed"), c.board(c.fork))
        quiet(c, check)
    return case


def revived_child(parent_too):
    def case(c, check):
        two(c)
        set_parent(c, c.upstream, "Doomed", "Other")
        c.settle()
        c.fork.run("delete", "SHR-1", "--yes")
        if parent_too:
            c.fork.run("delete", "SHR-2", "--yes")
        c.settle()
        for n in ("SHR-2", "SHR-1") if parent_too else ("SHR-1",):
            c.upstream.run("restore", n)
        c.settle()
        check("back on the server", c.task(c.fork, "Doomed") is not None, c.board(c.fork))
        agree(c, check, "with its parent", {"Doomed": "Other"})
        quiet(c, check)
    return case


def loop(first, second):
    """Each side makes its item the other's child; the older parent goes."""
    def case(c, check):
        two(c)
        pairs = {"upstream": ("Doomed", "Other"), "fork": ("Other", "Doomed")}
        for side in (first, second):
            set_parent(c, getattr(c, side), *pairs[side])
        c.settle()
        child, parent = pairs[second]
        agree(c, check, "the newer parent stays", {child: parent})
        quiet(c, check)
    return case


def logged_time(c, check):
    c.upstream.run("time-log", "SHR-1", "1h", "--note", "upstream")
    c.fork.run("time-log", "SHR-1", "30m", "--note", "server")
    c.settle()
    expected = [("Doomed", 1800, "server"), ("Doomed", 3600, "upstream")]
    same_time(c, check, "time from both sides", expected)
    ids = {x["note"]: x["id"] for x in c.export(c.upstream)["time_entries"]}
    c.upstream.run("time-delete", "SHR-1", ids["server"])
    c.settle()
    same_time(c, check, "upstream deletes an entry", expected[1:])
    c.fork.run("time-delete", "SHR-1", ids["upstream"])
    c.settle()
    same_time(c, check, "server deletes an entry", [])
    quiet(c, check)


def running_timer(where):
    def case(c, check):
        side = getattr(c, where)
        other = c.fork if where == "upstream" else c.upstream
        side.run("time-start", "SHR-1", "--note", "running")
        quiet_counts = c.settle()
        check("a running timer does not travel", not running(c, other) and not times(c, other),
              running(c, other))
        check("and keeps running", len(running(c, side)) == 1, running(c, side))
        check("without being sent again", not quiet_counts["pushed"], quiet_counts)
        side.run("time-stop", "SHR-1")
        c.settle()
        same_time(c, check, "stopped, it arrives", [("Doomed", 1, "running")])
        check("and nothing runs", not running(c, side) and not running(c, other), running(c, other))
        quiet(c, check)
    return case


def time_on_a_deleted_task(c, check):
    c.upstream.run("time-log", "SHR-1", "1h")
    c.settle()
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    check("the archived copy keeps its time", times(c, c.upstream) == [("Doomed", 3600, "")], times(c, c.upstream))
    c.upstream.run("restore", "SHR-1")
    c.settle()
    same_time(c, check, "restored, its time returns", [("Doomed", 3600, "")])
    quiet(c, check)


CASES = {
    "children before parents, upstream": children_before_parents("upstream"),
    "children before parents, server": children_before_parents("fork"),
    "parents both ways": both_ways,
    "upstream deletes a parent": parent_deleted("upstream"),
    "server deletes a parent": parent_deleted("fork"),
    "server deletes, upstream assigns": deleted_while_assigned("fork", "upstream"),
    "upstream deletes, server assigns": deleted_while_assigned("upstream", "fork"),
    "revived child": revived_child(False),
    "revived child and parent": revived_child(True),
    "loop, server newer": loop("upstream", "fork"),
    "loop, upstream newer": loop("fork", "upstream"),
    "logged time": logged_time,
    "running timer upstream": running_timer("upstream"),
    "running timer on the server": running_timer("fork"),
    "time on a deleted task": time_on_a_deleted_task,
}


def main(exes):
    failures = []
    for title, case in CASES.items():
        print(title, flush=True)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:700]}"), flush=True)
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
