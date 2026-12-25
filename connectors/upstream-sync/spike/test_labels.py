"""`python test_labels.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

The CLI has no label delete, so a label is deleted with an `apply` line.
"""

import sys
import tempfile
import time
from pathlib import Path

from test_deletes import Case


def labels(c, side):
    """Label name -> color, and task title -> label names."""
    export = c.export(side)
    names = {x["id"]: x["name"] for x in export["labels"]}
    return ({x["name"]: x["color"] for x in export["labels"]},
            {t["title"]: sorted(names[i] for i in t["label_ids"]) for t in export["tasks"]})


def agree(c, check, name, expected):
    a, b = labels(c, c.upstream), labels(c, c.fork)
    check(name, a[1] == b[1] == {"Doomed": expected}, {"upstream": a[1], "server": b[1]})


def add_label(c, side, name):
    time.sleep(0.05)
    side.run("edit", "SHR-1", "--add-label", name)


def shared(c, *names):
    for name in names:
        c.upstream.run("label-add", "SHR", name)
    c.settle()


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def both_ways(c, check):
    shared(c, "Up")
    c.fork.run("label-add", "SHR", "Down")
    c.settle()
    check("labels reach both sides", set(labels(c, c.upstream)[0]) == set(labels(c, c.fork)[0]) >= {"Up", "Down"},
          [labels(c, c.upstream)[0], labels(c, c.fork)[0]])
    add_label(c, c.upstream, "Up")
    c.settle()
    agree(c, check, "upstream adds a label to a task", ["Up"])
    add_label(c, c.fork, "Down")
    c.settle()
    agree(c, check, "server adds a label to a task", ["Down", "Up"])
    time.sleep(0.05)
    c.upstream.run("edit", "SHR-1", "--remove-label", "Down")
    c.settle()
    agree(c, check, "upstream removes a label", ["Up"])
    time.sleep(0.05)
    c.fork.run("edit", "SHR-1", "--remove-label", "Up")
    c.settle()
    agree(c, check, "server removes a label", [])
    quiet(c, check)


def rename(c, check):
    shared(c, "Old")
    add_label(c, c.upstream, "Old")
    c.settle()
    time.sleep(0.05)
    c.upstream.run("label-edit", "SHR", "Old", "--name", "Mid")
    c.settle()
    agree(c, check, "upstream renames", ["Mid"])
    time.sleep(0.05)
    c.fork.run("label-edit", "SHR", "Mid", "--name", "New", "--color", "red")
    c.settle()
    agree(c, check, "server renames", ["New"])
    check("color matches", labels(c, c.upstream)[0] == labels(c, c.fork)[0], labels(c, c.upstream)[0])


def new_tasks(c, check):
    shared(c, "Tag")
    c.upstream.run("add", "SHR", "Up task", "--label", "Tag")
    c.fork.run("add", "SHR", "Down task", "--label", "Tag")
    c.settle()
    a, b = labels(c, c.upstream)[1], labels(c, c.fork)[1]
    check("new labelled tasks on both sides",
          a == b == {"Doomed": [], "Up task": ["Tag"], "Down task": ["Tag"]}, [a, b])


def concurrent(first, second):
    def case(c, check):
        shared(c, "A", "B")
        add_label(c, getattr(c, first), "A")
        add_label(c, getattr(c, second), "B")
        c.settle()
        agree(c, check, "both additions are kept", ["A", "B"])
        quiet(c, check)
    return case


def add_then_remove(first, second):
    """`first` adds A, then `second` adds and removes A: the later removal wins."""
    def case(c, check):
        shared(c, "A")
        add_label(c, getattr(c, first), "A")
        add_label(c, getattr(c, second), "A")
        time.sleep(0.05)
        getattr(c, second).run("edit", "SHR-1", "--remove-label", "A")
        c.settle()
        a, b = labels(c, c.upstream)[1], labels(c, c.fork)[1]
        check("the two sides agree", a == b, [a, b])
        quiet(c, check)
    return case


def delete_label(where):
    def case(c, check):
        shared(c, "Gone", "Stays")
        add_label(c, c.upstream, "Gone")
        add_label(c, c.upstream, "Stays")
        c.settle()
        side = getattr(c, where)
        label = next(x for x in c.export(side)["labels"] if x["name"] == "Gone")
        time.sleep(0.05)
        summary = c.delete_line(side, "label", label["id"], label["project_id"])
        assert not summary["refused"], summary
        c.settle()
        agree(c, check, "label is gone from the task", ["Stays"])
        check("label is gone on both sides",
              "Gone" not in labels(c, c.upstream)[0] and "Gone" not in labels(c, c.fork)[0],
              [labels(c, c.upstream)[0], labels(c, c.fork)[0]])
        quiet(c, check)
    return case


def server_task_delete(c, check):
    shared(c, "Tag")
    add_label(c, c.upstream, "Tag")
    c.settle()
    time.sleep(0.05)
    c.fork.run("delete", "SHR-1", "--yes")
    c.settle()
    check("archived copy upstream keeps its labels", labels(c, c.upstream)[1] == {"Doomed": ["Tag"]},
          labels(c, c.upstream)[1])
    time.sleep(0.05)
    c.upstream.run("restore", "SHR-1")
    c.settle()
    agree(c, check, "a revived task has its labels", ["Tag"])
    quiet(c, check)


def crashes(c, check):
    shared(c, "A", "B")
    add_label(c, c.upstream, "A")
    add_label(c, c.fork, "B")
    for point in ("after-push", "after-apply"):
        try:
            c.round(crash=point)
        except SystemExit:
            pass
    c.settle()
    agree(c, check, "both additions survive crashes", ["A", "B"])


def same_name(c, check):
    c.upstream.run("label-add", "SHR", "Same")
    c.fork.run("label-add", "SHR", "Same")
    c.settle()
    a = [x["id"] for x in c.export(c.upstream)["labels"] if x["name"] == "Same"]
    b = [x["id"] for x in c.export(c.fork)["labels"] if x["name"] == "Same"]
    check("same name made on both sides becomes one label", a == b and len(a) == 1, [a, b])
    quiet(c, check)


CASES = {
    "both ways": both_ways,
    "rename and recolor": rename,
    "new labelled tasks": new_tasks,
    "upstream adds A, later server adds B": concurrent("upstream", "fork"),
    "server adds A, later upstream adds B": concurrent("fork", "upstream"),
    "server adds, later upstream adds and removes": add_then_remove("fork", "upstream"),
    "upstream adds, later server adds and removes": add_then_remove("upstream", "fork"),
    "upstream deletes a label": delete_label("upstream"),
    "server deletes a label": delete_label("fork"),
    "server deletes a labelled task": server_task_delete,
    "crashes": crashes,
    "same label name on both sides": same_name,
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
                case(Case(folder, exes), check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:600]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
