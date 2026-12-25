"""`python test_fields.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Every editable field in schema.json, changed on each side in turn, then the whole rows compared.
"""

import contextlib
import json
import sqlite3
import sys
import tempfile
import time
from pathlib import Path

from test_deletes import Case
from test_planning import create, send

LOCAL = ("agent", "agent_session", "agent_claim", "next_number")


def rows(c, side, key):
    export = c.export(side)
    return {x["id"]: {k: v for k, v in x.items() if k not in LOCAL} for x in export[key]}


def change(c, side, entity, key, entity_id, field, value):
    old = rows(c, side, key)[entity_id].get(field)
    send(c, side, entity, entity_id, "set", field=field, old=old, new=value)


def agree(c, check, label, table, entity_id, **expected):
    a, b = rows(c, c.upstream, table)[entity_id], rows(c, c.fork, table)[entity_id]
    differs = {k: (a.get(k), b.get(k)) for k in {*a, *b} if a.get(k) != b.get(k)}
    wrong = {k: (a.get(k), v) for k, v in expected.items() if a.get(k) != v}
    check(label, not differs and not wrong, {"upstream vs server": differs, "not as set": wrong})


def fields(c, check, entity, key, entity_id, cases):
    """`cases`: field -> (value set upstream, value then set on the server)."""
    for field, (up, down) in cases.items():
        for side, value in ((c.upstream, up), (c.fork, down)):
            change(c, side, entity, key, entity_id, field, value)
            c.settle()
            agree(c, check, f"{'upstream' if side is c.upstream else 'server'} sets {field}", key, entity_id,
                  **{field: value})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def project(c, check):
    pid = c.export(c.upstream)["projects"][0]["id"]
    fields(c, check, "project", "projects", pid, {
        "name": ("Renamed", "Renamed again"), "key": ("ABC", "XYZ"), "icon": ("star", "bolt"),
        "color": ("teal", "red"), "notes": ("line one\n\nline two, ünï 🎉", ""),
        "theme_colors": (["teal", "blue"], []), "theme_mode": ("dark", "light"),
        "theme_intensity": (80, 0), "theme_grain": (30, 0)})
    for side, op, value in ((c.upstream, "archive", True), (c.fork, "restore", False),
                            (c.fork, "archive", True), (c.upstream, "restore", False)):
        send(c, side, "project", pid, op)
        c.settle()
        agree(c, check, f"{'upstream' if side is c.upstream else 'server'} {op}s the project", "projects", pid,
              archived=value)
    quiet(c, check)


def lane(c, check):
    c.upstream.run("lane-add", "SHR", "Review", "--status", "doing")
    c.upstream.run("add", "SHR", "In review", "--status", "Review")
    c.settle()
    lane_id = next(k for k, v in rows(c, c.upstream, "lanes").items() if v["name"] == "Review")
    task_id = c.task(c.upstream, "In review")["id"]
    fields(c, check, "lane", "lanes", lane_id, {"name": ("Checking", "Verifying")})
    for side, status in ((c.upstream, "done"), (c.fork, "todo")):
        time.sleep(0.05)
        side.run("lane-edit", "SHR", "Verifying", "--status", status)
        c.settle()
        agree(c, check, f"lane status becomes {status}", "lanes", lane_id, status=status)
        agree(c, check, f"and its task follows to {status}", "tasks", task_id, status=status)
    for side, index in ((c.upstream, "0"), (c.fork, "2")):
        time.sleep(0.05)
        side.run("lane-edit", "SHR", "Verifying", "--index", index)
        c.settle()
        a, b = ([x["name"] for x in sorted(c.export(s)["lanes"], key=lambda x: x["sort_order"])]
                for s in (c.upstream, c.fork))
        check(f"lane moved to {index}", a == b, [a, b])
    quiet(c, check)


def task(c, check):
    tid = c.task(c.upstream, "Doomed")["id"]
    fields(c, check, "task", "tasks", tid, {
        "title": ("T ünï 🎉", "T two"), "notes": ("- [ ] a\n- [x] b", "x" * 20000),
        "priority": ("urgent", "low"), "kind": ("bug", "feature"), "due_date": ("2027-03-01", None),
        "commit_id": ("a" * 40, None), "commit_date": ("2026-12-01T10:00:00+11:00", None)})
    for command, check_done in (("done", True), ("move", False)):
        time.sleep(0.05)
        c.upstream.run(*((command, "SHR-1") if check_done else (command, "SHR-1", "todo")))
        c.settle()
        agree(c, check, "upstream finishes it" if check_done else "upstream reopens it", "tasks", tid)
        time.sleep(0.05)
        c.fork.run(*((command, "SHR-1") if check_done else (command, "SHR-1", "todo")))
        c.settle()
        agree(c, check, "server finishes it" if check_done else "server reopens it", "tasks", tid)
    # A line whose `at` is not the moment it was recorded: the archive time must still match.
    for side, name in ((c.upstream, "upstream"), (c.fork, "server")):
        send(c, side, "task", tid, "archive", at=1_700_000_000_000)
        c.settle()
        agree(c, check, f"{name} archives at an earlier time", "tasks", tid, archived_at=1_700_000_000_000)
        send(c, side, "task", tid, "restore")
        c.settle()
    for side, command in ((c.upstream, "archive"), (c.fork, "restore"), (c.fork, "archive"), (c.upstream, "restore")):
        time.sleep(0.05)
        side.run(command, "SHR-1")
        c.settle()
        agree(c, check, f"{'upstream' if side is c.upstream else 'server'} {command}s the task", "tasks", tid)
    quiet(c, check)


def history_rows(side, task_id):
    with contextlib.closing(sqlite3.connect(side.store)) as db:
        return db.execute("SELECT field, old_value, new_value FROM task_change WHERE task_id = ?"
                          " ORDER BY at, field", (task_id,)).fetchall()


def history(c, check):
    """The same edits, read back from upstream's History and from the server's."""
    c.upstream.run("add", "SHR", "Traced", "--status", "todo")
    module, cycle = create(c, c.upstream, "module", "M"), create(c, c.upstream, "cycle", "C")
    c.upstream.run("label-add", "SHR", "zeta")
    c.upstream.run("label-add", "SHR", "alpha")
    c.settle()
    tid = c.task(c.upstream, "Traced")["id"]
    labels = [x["id"] for x in c.export(c.upstream)["labels"] if x["name"] in ("zeta", "alpha")]
    for field, value in (("title", "Traced 2"), ("notes", "why"), ("kind", "bug"), ("priority", "urgent"),
                         ("priority", "none"), ("due_date", "2027-03-01"), ("due_date", None),
                         ("commit_id", "a" * 40), ("commit_date", "2026-12-01T10:00:00+11:00"),
                         ("module_id", module), ("cycle_id", cycle), ("module_id", None), ("label_ids", labels),
                         ("label_ids", labels[:1])):
        time.sleep(0.05)
        change(c, c.upstream, "task", "tasks", tid, field, value)
        c.settle()
    for command in (("done", "Traced 2"), ("archive", "Traced 2"), ("restore", "Traced 2")):
        time.sleep(0.05)
        ref = f"SHR-{c.task(c.upstream, command[1])['number']}"
        c.upstream.run(command[0], ref)
        c.settle()
    ours, theirs = history_rows(c.upstream, tid), history_rows(c.fork, tid)
    check("the server's History reads as upstream's", ours == theirs,
          {"missing": [x for x in ours if x not in theirs], "extra": [x for x in theirs if x not in ours]})
    check("and has a row for each edit", len({field for field, _, _ in theirs}) >= 13, theirs)


def planning(c, check):
    module, cycle = create(c, c.upstream, "module", "M"), create(c, c.upstream, "cycle", "C")
    c.settle()
    fields(c, check, "module", "modules", module, {"name": ("M1", "M2"), "description": ("d1", "d2")})
    fields(c, check, "cycle", "cycles", cycle, {"name": ("C1", "C2"), "start_date": ("2027-02-01", "2027-02-02"),
                                                "end_date": ("2027-03-01", "2027-03-02")})
    quiet(c, check)


CASES = {"project fields": project, "lane fields": lane, "task fields": task, "task history": history, "module and cycle fields": planning}


def main(exes):
    failures = []
    for title, case in CASES.items():
        print(title, flush=True)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:400]}"), flush=True)
            if not ok:
                failures.append(name)

        with tempfile.TemporaryDirectory() as folder:
            try:
                case(Case(folder, exes), check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:500]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
