"""`python test_paging.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Boards big enough to need several reply pages (the server sends 1000 items at a time) and, for the
upload, more than the 8 MiB the server takes in one request.
"""

import json
import sys
import tempfile
import time
import uuid
from pathlib import Path

from test_deletes import Case

PEER = "0123456789abcdef"


class Board:
    """Many `apply` lines in one call."""

    def __init__(self, c, side):
        export = c.export(side)
        self.side, self.lines, self.wall = side, [], int(time.time() * 1000)
        self.project = export["projects"][0]["id"]
        self.lanes = {x["name"]: x["id"] for x in export["lanes"]}

    def add(self, entity, entity_id, op, **rest):
        n = len(self.lines)
        wall = self.wall + n // 1000
        self.lines.append({"id": f"{PEER}:{wall}{n}", "clock": f"{wall:013}-{n % 1000:04x}-{PEER}", "at": wall,
                           "device": PEER, "actor": "test", "entity": entity, "entity_id": entity_id,
                           "project_id": self.project, "op": op, **rest})

    def create(self, entity, **row):
        row = {"id": str(uuid.uuid4()), **row}
        self.add(entity, row["id"], "create", new=row)
        return row["id"]

    def send(self):
        time.sleep(1)
        summary = json.loads(self.side.run("apply", stdin="".join(json.dumps(x) + "\n" for x in self.lines)))
        assert not summary["refused"], summary["refusals"][:3]
        self.lines = []


def decorated(c, side, count, notes=""):
    """`count` tasks, each with a label, a module, a link to the one before, an outside link and, some, a pin."""
    board = Board(c, side)
    project = board.project
    lane = board.lanes["To Do"]  # "Doomed" is there already
    label = board.create("label", project_id=project, name="Tag", color="red", sort_order=0)
    module = board.create("module", project_id=project, name="Module", description="", sort_order=0, archived=False)
    previous, ids = None, []
    for i in range(count):
        task = board.create("task", project_id=project, lane_id=lane, number=100 + i, title=f"Task {i:05}",
                            notes=notes, status="backlog", priority="none", due_date=None, sort_order=i + 10,  # clear of "Doomed"
                            created_at=board.wall, completed_at=None, commit_id=None, commit_date=None,
                            label_ids=[], kind="task", cycle_id=None, module_id=module, archived_at=None)
        ids.append(task)
        board.add("task", task, "set", field="label_ids", old=[], new=[label])
        if previous:
            board.create("link", source_item=task, kind="relates", target_item=previous, target_ref=None,
                         created_at=board.wall)
        board.create("outside", task_id=task, connector="github", outside_id=f"o/r#{i}", url="", agreed="",
                     created_at=board.wall, updated_at=board.wall)
        if i % 5 == 0:
            board.create("pin", project_id=project, kind="task", item_id=task, sort_order=i)
        previous = task
    board.send()
    return ids


def full(c, side):
    export = c.export(side)
    title = {t["id"]: t["title"] for t in export["tasks"]}
    lane = {x["id"]: x["name"] for x in export["lanes"]}
    label = {x["id"]: x["name"] for x in export["labels"]}
    module = {x["id"]: x["name"] for x in export["modules"]}
    tasks = sorted(export["tasks"], key=lambda t: (lane[t["lane_id"]], t["sort_order"], t["id"]))
    return {
        "tasks": [(t["title"], lane[t["lane_id"]], module.get(t["module_id"]),
                   tuple(label[i] for i in t["label_ids"]), bool(t.get("archived_at"))) for t in tasks],
        "links": sorted((title[x["source_item"]], title[x["target_item"]]) for x in export["links"]),
        "outside": sorted((title[x["task_id"]], x["outside_id"]) for x in export["outside_links"]),
        "pins": [title[p["item_id"]] for p in sorted(export["pins"], key=lambda p: (p["sort_order"], p["id"]))],
    }


def compare(c, check, name, expected):
    a, b = full(c, c.upstream), full(c, c.fork)
    for key in expected:
        ok = a[key] == b[key] == expected[key]
        first = next((i for i, (x, y) in enumerate(zip(a[key], b[key])) if x != y), None)
        check(f"{name}: {key}", ok, {"expected": len(expected[key]), "upstream": len(a[key]), "server": len(b[key]),
                                     "first difference": None if first is None else (a[key][first], b[key][first])})


def count_requests(c):
    """Sizes of the requests the bridge makes from now on."""
    sizes, server = [], c.server

    def counting(method, path, body, bearer=None):
        sizes.append(len(json.dumps(body)))
        return server(method, path, body, bearer)

    c.server = counting
    return sizes


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def download(c, check):
    decorated(c, c.fork, 200)
    expected = full(c, c.fork)
    requests = count_requests(c)
    c.settle()
    check("took several pages", len(requests) > 5, len(requests))
    compare(c, check, "downloaded", expected)
    quiet(c, check)


def delete_and_revive_across_pages(c, check):
    ids = decorated(c, c.upstream, 200)
    c.settle()
    before = full(c, c.upstream)
    for task in ids:
        key = next(t for t in c.export(c.fork)["tasks"] if t["id"] == task)
        c.fork.run("delete", f"SHR-{key['number']}", "--yes")
    c.settle()
    after = full(c, c.upstream)
    for key in ("links", "outside", "pins"):
        check(f"archived copies keep their {key}", after[key] == before[key], [len(before[key]), len(after[key])])
    check("archived copies keep their labels", all(t[3] == ("Tag",) for t in after["tasks"] if t[0] != "Doomed"),
          sum(t[3] != ("Tag",) for t in after["tasks"]))
    for t in c.export(c.upstream)["tasks"]:
        if t.get("archived_at"):
            c.upstream.run("restore", f"SHR-{t['number']}")
    c.settle()
    compare(c, check, "revived", before)
    quiet(c, check)


def big_upload(c, check):
    decorated(c, c.upstream, 1200, notes="x" * 2000)
    expected = full(c, c.upstream)
    requests = count_requests(c)
    for point in ("after-push", None):
        try:
            c.round(crash=point)
        except SystemExit:
            pass
    c.settle()
    check("no request over the server's limit", max(requests) <= 8 << 20, max(requests))
    compare(c, check, "uploaded", expected)
    quiet(c, check)


def order_of_applied_tasks(c, check):
    decorated(c, c.upstream, 20)
    expected = full(c, c.upstream)
    c.settle()
    compare(c, check, "uploaded", expected)
    quiet(c, check)


CASES = {"order of tasks that came in through apply": order_of_applied_tasks, "download in pages": download, "delete and revive in pages": delete_and_revive_across_pages,
         "upload larger than one request": big_upload}


def main(exes, only):
    failures = []
    for title, case in CASES.items():
        if only and only not in title:
            continue
        print(title, flush=True)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:400]}"), flush=True)
            if not ok:
                failures.append(name)

        with tempfile.TemporaryDirectory() as folder:
            try:
                case(Case(folder, exes), check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:400]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1]), sys.argv[3] if len(sys.argv) > 3 else ""))
