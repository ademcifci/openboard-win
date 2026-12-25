"""`python test_planning.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Modules and cycles. The CLI has no cycle commands, so every edit on either side is an `apply` line.
"""

import json
import sys
import tempfile
import time
import uuid
from pathlib import Path

from test_deletes import Case

PEER = "0123456789abcdef"
FIELDS = {"module": {"description": "", "archived": False},
          "cycle": {"start_date": "2027-01-04", "end_date": "2027-01-15"}}


def send(c, side, entity, entity_id, op, **rest):
    time.sleep(0.05)
    wall = int(time.time() * 1000)
    line = {"id": f"{PEER}:{time.time_ns()}", "clock": f"{wall:013}-0000-{PEER}", "at": wall, "device": PEER,
            "actor": "test", "entity": entity, "entity_id": entity_id,
            "project_id": c.export(side)["projects"][0]["id"], "op": op, **rest}
    summary = json.loads(side.run("apply", stdin=json.dumps(line) + "\n"))
    assert not summary["refused"], summary


def create(c, side, kind, name):
    new_id = str(uuid.uuid4())
    row = {"id": new_id, "project_id": c.export(side)["projects"][0]["id"], "name": name, "sort_order": 0,
           **FIELDS[kind]}
    send(c, side, kind, new_id, "create", new=row)
    return new_id


def assign(c, side, kind, value, title="Doomed"):
    task = c.task(side, title)
    send(c, side, "task", task["id"], "set", field=f"{kind}_id", old=task.get(f"{kind}_id"), new=value)


def view(c, side, kind):
    export = c.export(side)
    rows = {x["id"]: {k: x.get(k) for k in ("name", *FIELDS[kind])} for x in export[kind + "s"]}
    return rows, {t["title"]: t.get(f"{kind}_id") for t in export["tasks"]}


def agree(c, check, kind, name, on_task=...):
    a, b = view(c, c.upstream, kind), view(c, c.fork, kind)
    ok = a == b and (on_task is ... or a[1].get("Doomed") == on_task)
    check(name, ok, {"upstream": a, "server": b})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def both_ways(c, check, kind):
    up = create(c, c.upstream, kind, "Up")
    down = create(c, c.fork, kind, "Down")
    c.settle()
    agree(c, check, kind, "created on both sides")
    assign(c, c.upstream, kind, up)
    c.settle()
    agree(c, check, kind, "upstream assigns", up)
    assign(c, c.fork, kind, down)
    c.settle()
    agree(c, check, kind, "server reassigns", down)
    assign(c, c.upstream, kind, None)
    c.settle()
    agree(c, check, kind, "upstream unassigns", None)
    assign(c, c.fork, kind, up)
    c.settle()
    agree(c, check, kind, "server assigns", up)
    send(c, c.upstream, kind, up, "set", field="name", old="Up", new="Up renamed")
    c.settle()
    agree(c, check, kind, "upstream renames", up)
    field = "description" if kind == "module" else "end_date"
    send(c, c.fork, kind, down, "set", field=field, old=FIELDS[kind][field], new="2027-01-22")
    c.settle()
    agree(c, check, kind, f"server edits {field}")
    if kind == "module":
        for side, op in ((c.upstream, "archive"), (c.fork, "restore"), (c.fork, "archive"), (c.upstream, "restore")):
            send(c, side, kind, up, op)
            c.settle()
            agree(c, check, kind, f"{'upstream' if side is c.upstream else 'server'} {op}s", up)
    quiet(c, check)


def new_tasks(c, check, kind):
    item = create(c, c.upstream, kind, "Item")
    c.settle()
    for side, title in ((c.upstream, "Up task"), (c.fork, "Down task")):
        side.run("add", "SHR", title)
        assign(c, side, kind, item, title)
    c.settle()
    agree(c, check, kind, "new tasks arrive assigned")
    check("both carry it", view(c, c.fork, kind)[1] == {"Doomed": None, "Up task": item, "Down task": item},
          view(c, c.fork, kind)[1])


def delete(where):
    def case(c, check, kind):
        item = create(c, c.upstream, kind, "Gone")
        assign(c, c.upstream, kind, item)
        c.settle()
        send(c, getattr(c, where), kind, item, "delete")
        c.settle()
        agree(c, check, kind, "deleted, and the task lets go of it", None)
        check("gone on both sides", not view(c, c.upstream, kind)[0] and not view(c, c.fork, kind)[0],
              [view(c, c.upstream, kind), view(c, c.fork, kind)])
        quiet(c, check)
    return case


def delete_against_assign(deleter, assigner, delete_first):
    def case(c, check, kind):
        item = create(c, c.upstream, kind, "Gone")
        c.settle()
        steps = [lambda: send(c, getattr(c, deleter), kind, item, "delete"),
                 lambda: assign(c, getattr(c, assigner), kind, item)]
        for step in steps if delete_first else reversed(steps):
            step()
        c.settle()
        agree(c, check, kind, "the two sides agree")
        quiet(c, check)
    return case


def revived_task(c, check, kind):
    stays = create(c, c.upstream, kind, "Stays")
    assign(c, c.upstream, kind, stays)
    c.settle()
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    c.settle()
    agree(c, check, kind, "a revived task keeps it", stays)


def revived_task_after_delete(c, check, kind):
    gone = create(c, c.upstream, kind, "Gone")
    assign(c, c.upstream, kind, gone)
    c.settle()
    c.fork.run("delete", "SHR-1", "--yes")
    send(c, c.fork, kind, gone, "delete")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    c.settle()
    agree(c, check, kind, "a revived task does not point at a deleted one", None)
    quiet(c, check)


CASES = {
    "both ways": both_ways,
    "new assigned tasks": new_tasks,
    "upstream deletes": delete("upstream"),
    "server deletes": delete("fork"),
    "server deletes, later upstream assigns": delete_against_assign("fork", "upstream", True),
    "upstream assigns, later server deletes": delete_against_assign("fork", "upstream", False),
    "upstream deletes, later server assigns": delete_against_assign("upstream", "fork", True),
    "server assigns, later upstream deletes": delete_against_assign("upstream", "fork", False),
    "revived task": revived_task,
    "revived task whose item was deleted": revived_task_after_delete,
}


def main(exes):
    failures = []
    for kind in FIELDS:
        for title, case in CASES.items():
            print(f"{kind}: {title}")

            def check(name, ok, detail=""):
                print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {detail}"))
                if not ok:
                    failures.append(name)

            with tempfile.TemporaryDirectory() as folder:
                try:
                    case(Case(folder, exes), check, kind)
                except Exception as error:
                    check("ran", False, f"{type(error).__name__}: {str(error)[:600]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
