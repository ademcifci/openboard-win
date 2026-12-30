"""`python test_restore.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

A store put back from a backup, on either side: the bridge notices, and both boards meet again.
"""

import json
import sqlite3
import sys
import tempfile
from contextlib import closing
from pathlib import Path

from test_loss import Case, quiet


def copy(source, target):
    """The whole of one store over another, as restoring a backup does."""
    with closing(sqlite3.connect(source)) as a, closing(sqlite3.connect(target)) as b:
        a.backup(b)


def add(side, title):
    side.run("add", "SHR", title)


def live(side):
    """Titles on the board: upstream keeps a task deleted on the server as an archived copy."""
    return sorted(t["title"] for t in json.loads(side.run("export"))["tasks"] if not t.get("archived_at"))


def meet(c, check, expected):
    c.settle()
    ours, theirs = live(c.upstream), live(c.fork)
    check("both sides have the same tasks", ours == theirs, [ours, theirs])
    check("with nothing lost", set(expected) <= set(theirs), theirs)
    check("then quiet", quiet(c.round()))


def server_restored(c, check):
    c.settle()
    backup = c.upstream.store + ".backup"
    copy(c.fork.store, backup)
    add(c.upstream, "Sent after the backup")
    c.settle()
    copy(backup, c.fork.store)
    add(c.fork, "Made on the server after")
    meet(c, check, ["Sent after the backup", "Made on the server after"])


def server_restored_then_busy(c, check):
    """Other devices push the server's counters past where they were before the bridge looks."""
    c.settle()
    backup = c.upstream.store + ".backup"
    copy(c.fork.store, backup)
    add(c.upstream, "Sent after the backup")
    c.settle()
    copy(backup, c.fork.store)
    for n in range(8):
        add(c.fork, f"Busy {n}")
    meet(c, check, ["Sent after the backup", "Busy 7"])


def server_restored_after_receiving(c, check):
    """What came from the server after the backup goes back to it, without undoing anything newer."""
    c.settle()
    backup = c.upstream.store + ".backup"
    copy(c.fork.store, backup)
    add(c.fork, "Received after the backup")
    c.fork.run("edit", "SHR-1", "--title", "Renamed after the backup")
    c.settle()
    copy(backup, c.fork.store)
    add(c.fork, "Made on the server after")
    meet(c, check, ["Received after the backup", "Renamed after the backup", "Made on the server after"])


def upstream_restored(c, check):
    c.settle()
    backup = c.upstream.store + ".backup"
    copy(c.upstream.store, backup)
    add(c.upstream, "Made here after the backup")
    add(c.fork, "Made there after the backup")
    c.fork.run("delete", "SHR-3", "--yes")  # "Doomed"
    c.settle()
    copy(backup, c.upstream.store)
    add(c.upstream, "Made after restoring")
    meet(c, check, ["Made here after the backup", "Made there after the backup", "Made after restoring"])
    check("a task deleted on the server stays deleted", "Doomed" not in c.titles(c.fork), c.titles(c.fork))


def main(exes):
    failures = []

    def check(name, ok, detail=""):
        print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:600]}"), flush=True)
        if not ok:
            failures.append(name)

    for case in (server_restored, server_restored_then_busy, server_restored_after_receiving, upstream_restored):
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
