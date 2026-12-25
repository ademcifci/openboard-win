"""`python test_links.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Pins, item links and outside links. The CLI has no pin commands, so pins are `apply` lines.
"""

import sys
import tempfile
import time
from pathlib import Path

from test_deletes import Case
from test_planning import create, send


def setup(c):
    c.upstream.run("add", "SHR", "Other")
    c.settle()


def view(c, side):
    export = c.export(side)
    title = {t["id"]: t["title"] for t in export["tasks"]}
    name = {**title, **{x["id"]: x["name"] for k in ("modules", "cycles") for x in export[k]}}
    pins = sorted(export["pins"], key=lambda p: (p["sort_order"], p["id"]))
    return {
        "pins": [name.get(p["item_id"], "?") for p in pins],
        "links": sorted((title.get(x["source_item"]), x["kind"], title.get(x["target_item"]) or x["target_ref"])
                        for x in export["links"]),
        "outside": sorted((title.get(x["task_id"]), x["connector"], x["outside_id"], x["url"], x["agreed"])
                          for x in export["outside_links"]),
    }


def agree(c, check, name, key, expected):
    a, b = view(c, c.upstream)[key], view(c, c.fork)[key]
    check(name, a == b == expected, {"upstream": a, "server": b})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def step(c, side, *args):
    time.sleep(0.05)
    getattr(c, side).run(*args)


def pin(c, side, title, pin_id, order=0, kind="task", item=None):
    item = item or c.task(getattr(c, side), title)["id"]
    row = {"id": pin_id, "project_id": c.export(c.upstream)["projects"][0]["id"], "kind": kind, "item_id": item,
           "sort_order": order}
    send(c, getattr(c, side), "pin", pin_id, "create", new=row)


def item_links(c, check):
    step(c, "upstream", "link", "SHR-1", "blocks", "SHR-2")
    step(c, "fork", "link", "SHR-2", "evidence", "https://example.com/proof")
    c.settle()
    both = [("Doomed", "blocks", "Other"), ("Other", "evidence", "https://example.com/proof")]
    agree(c, check, "a link from each side", "links", both)
    ids = {x["kind"]: x["id"] for x in c.export(c.upstream)["links"]}
    step(c, "upstream", "unlink", "SHR-2", ids["evidence"])
    c.settle()
    agree(c, check, "upstream unlinks", "links", both[:1])
    step(c, "fork", "unlink", "SHR-1", ids["blocks"])
    c.settle()
    agree(c, check, "server unlinks", "links", [])
    quiet(c, check)


def outside_links(c, check):
    step(c, "upstream", "connect", "SHR-1", "github", "o/r#1", "--url", "https://example.com/1")
    step(c, "fork", "connect", "SHR-2", "github", "o/r#2")
    c.settle()
    one = ("Doomed", "github", "o/r#1", "https://example.com/1", "")
    two = ("Other", "github", "o/r#2", "", "")
    agree(c, check, "an outside link from each side", "outside", [one, two])
    step(c, "upstream", "connect-state", "SHR-1", "github", '{"a":1}')
    c.settle()
    agree(c, check, "upstream saves state", "outside", [(*one[:4], '{"a":1}'), two])
    step(c, "fork", "connect", "SHR-2", "github", "o/r#3")
    c.settle()
    three = ("Other", "github", "o/r#3", "", "")
    agree(c, check, "server moves a link", "outside", [(*one[:4], '{"a":1}'), three])
    step(c, "upstream", "disconnect", "SHR-2", "github")
    step(c, "fork", "disconnect", "SHR-1", "github")
    c.settle()
    agree(c, check, "disconnect from each side", "outside", [])
    quiet(c, check)


def pins(c, check):
    module = create(c, c.upstream, "module", "Module")
    cycle = create(c, c.fork, "cycle", "Cycle")
    c.settle()
    pin(c, "upstream", "Doomed", "pin-a")
    c.settle()
    pin(c, "fork", None, "pin-b", 1, "module", module)
    pin(c, "fork", None, "pin-c", 2, "cycle", cycle)
    c.settle()
    agree(c, check, "pins of each kind from each side", "pins", ["Doomed", "Module", "Cycle"])
    project = c.export(c.upstream)["projects"][0]["id"]
    for side, order, expected in (("upstream", ["pin-c", "pin-a", "pin-b"], ["Cycle", "Doomed", "Module"]),
                                  ("fork", ["pin-b", "pin-c", "pin-a"], ["Module", "Cycle", "Doomed"])):
        send(c, getattr(c, side), "project", project, "order", field="pins", old=[], new=order)
        c.settle()
        agree(c, check, f"{side} reorders", "pins", expected)
    send(c, c.upstream, "pin", "pin-b", "delete")
    send(c, c.fork, "pin", "pin-c", "delete")
    c.settle()
    agree(c, check, "unpinned from each side", "pins", ["Doomed"])
    quiet(c, check)


def same_pin(upstream_id, fork_id):
    def case(c, check):
        pin(c, "upstream", "Doomed", upstream_id)
        pin(c, "fork", "Doomed", fork_id)
        c.settle()
        agree(c, check, "one pin", "pins", ["Doomed"])
        ids = [[p["id"] for p in c.export(s)["pins"]] for s in (c.upstream, c.fork)]
        check("the lower id on both", ids == [["pin-a"], ["pin-a"]], ids)
        quiet(c, check)
    return case


def same_link(c, check):
    for side in ("upstream", "fork"):
        step(c, side, "link", "SHR-1", "blocks", "SHR-2")
    c.settle()
    agree(c, check, "one link", "links", [("Doomed", "blocks", "Other")])
    quiet(c, check)


def same_outside(c, check):
    step(c, "upstream", "connect", "SHR-1", "github", "o/r#1")
    step(c, "fork", "connect", "SHR-2", "github", "o/r#1")
    c.settle()
    a, b = view(c, c.upstream)["outside"], view(c, c.fork)["outside"]
    check("one outside link, the same one", a == b and len(a) == 1, [a, b])
    quiet(c, check)


def opposite_blocks(first, second):
    """The server drops the link with the higher id, whoever made it first, and both sides end up with the other."""
    def case(c, check):
        ends = {"upstream": ("SHR-1", "SHR-2"), "fork": ("SHR-2", "SHR-1")}
        for side in (first, second):
            step(c, side, "link", ends[side][0], "blocks", ends[side][1])
        sides = {"upstream": c.upstream, "fork": c.fork}
        made = [x for side in sides.values() for x in c.export(side)["links"]]
        kept = min(made, key=lambda x: x["id"])["id"]
        c.settle()
        for name, side in sides.items():
            left = [x["id"] for x in c.export(side)["links"]]
            check(f"{name} keeps the lower id", left == [kept], [kept, left])
        quiet(c, check)
    return case


def longer_cycle(c, check):
    step(c, "upstream", "add", "SHR", "Third")
    c.settle()
    step(c, "upstream", "link", "SHR-1", "blocks", "SHR-2")
    step(c, "fork", "link", "SHR-2", "blocks", "SHR-3")
    step(c, "fork", "link", "SHR-3", "blocks", "SHR-1")
    c.settle()
    a, b = view(c, c.upstream)["links"], view(c, c.fork)["links"]
    check("a cycle of three: sides agree on two links", a == b and len(a) == 2, [a, b])
    quiet(c, check)


def decorated(c):
    step(c, "upstream", "link", "SHR-1", "blocks", "SHR-2")
    step(c, "upstream", "connect", "SHR-1", "github", "o/r#1")
    pin(c, "upstream", "Doomed", "pin-a")
    c.settle()
    return view(c, c.upstream)


def server_task_delete(c, check):
    before = decorated(c)
    step(c, "fork", "delete", "SHR-1", "--yes")
    c.settle()
    after = view(c, c.upstream)
    check("the archived copy keeps its pin and links", after == before, after)
    step(c, "upstream", "restore", "SHR-1")
    c.settle()
    for key in ("pins", "links", "outside"):
        agree(c, check, f"a revived task has its {key}", key, before[key])
    quiet(c, check)


def both_ends_deleted(c, check):
    before = decorated(c)
    step(c, "fork", "delete", "SHR-1", "--yes")
    step(c, "fork", "delete", "SHR-2", "--yes")
    c.settle()
    step(c, "upstream", "restore", "SHR-1")
    c.settle()
    links = view(c, c.upstream)["links"], view(c, c.fork)["links"]
    check("no link to a task still deleted", links == (before["links"], []), links)
    step(c, "upstream", "restore", "SHR-2")
    c.settle()
    agree(c, check, "the link returns with its other end", "links", before["links"])
    quiet(c, check)


def edits_on_archived_copy(c, check):
    decorated(c)
    step(c, "fork", "delete", "SHR-1", "--yes")
    c.settle()
    step(c, "upstream", "connect-state", "SHR-1", "github", '{"a":1}')
    c.settle()
    step(c, "upstream", "add", "SHR", "Later")
    c.settle()
    check("the bridge still syncs", c.task(c.fork, "Later") is not None, view(c, c.fork))
    check("no outside link left on the server", not view(c, c.fork)["outside"], view(c, c.fork))


def edit_before_hearing_of_the_delete(c, check):
    decorated(c)
    step(c, "fork", "delete", "SHR-1", "--yes")
    step(c, "upstream", "connect-state", "SHR-1", "github", '{"a":1}')
    c.settle()
    step(c, "upstream", "add", "SHR", "Later")
    c.settle()
    check("the bridge still syncs", c.task(c.fork, "Later") is not None, view(c, c.fork))
    # Saving connector state is not a task edit, so the task stays deleted.
    server, upstream = view(c, c.fork), view(c, c.upstream)
    check("nothing of it on the server", c.task(c.fork, "Doomed") is None
          and not (server["pins"] or server["links"] or server["outside"]), server)
    check("the archived copy keeps the new state", [x[4] for x in upstream["outside"]] == ['{"a":1}'], upstream)


def upstream_task_delete(c, check):
    decorated(c)
    step(c, "upstream", "delete", "SHR-1", "--yes")
    c.settle()
    for key in ("pins", "links", "outside"):
        agree(c, check, f"its {key} go too", key, [])
    quiet(c, check)


def delete_pinned_module(c, check):
    module = create(c, c.upstream, "module", "Module")
    pin(c, "upstream", None, "pin-a", 0, "module", module)
    c.settle()
    send(c, c.fork, "module", module, "delete")
    c.settle()
    agree(c, check, "the pin goes with its module", "pins", [])
    quiet(c, check)


def crashes(c, check):
    pin(c, "upstream", "Doomed", "pin-b")
    pin(c, "fork", "Doomed", "pin-a")
    step(c, "upstream", "link", "SHR-1", "blocks", "SHR-2")
    for point in ("after-push", "after-apply"):
        try:
            c.round(crash=point)
        except SystemExit:
            pass
    c.settle()
    agree(c, check, "one pin after crashes", "pins", ["Doomed"])
    agree(c, check, "the link after crashes", "links", [("Doomed", "blocks", "Other")])


CASES = {
    "item links": item_links,
    "outside links": outside_links,
    "pins": pins,
    "same pin, upstream has the lower id": same_pin("pin-a", "pin-z"),
    "same pin, server has the lower id": same_pin("pin-z", "pin-a"),
    "same link on both sides": same_link,
    "same outside item on both sides": same_outside,
    "opposite blocks, upstream first": opposite_blocks("upstream", "fork"),
    "opposite blocks, server first": opposite_blocks("fork", "upstream"),
    "cycle of three": longer_cycle,
    "server deletes a task with a pin and links": server_task_delete,
    "both ends of a link deleted": both_ends_deleted,
    "edits on the archived copy": edits_on_archived_copy,
    "outside link edited before hearing of the delete": edit_before_hearing_of_the_delete,
    "upstream deletes a task with a pin and links": upstream_task_delete,
    "server deletes a pinned module": delete_pinned_module,
    "crashes": crashes,
}


def main(exes):
    failures = []
    for title, case in CASES.items():
        print(title)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {detail}"))
            if not ok:
                failures.append(name)

        with tempfile.TemporaryDirectory() as folder:
            try:
                c = Case(folder, exes)
                setup(c)
                case(c, check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:500]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
