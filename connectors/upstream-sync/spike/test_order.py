"""`python test_order.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Project order and task numbers. The CLI cannot reorder projects, so that is an `apply` line.
"""

import sys
import tempfile
import time
from pathlib import Path

from test_deletes import Case
from test_planning import send


def projects(c, side):
    rows = sorted(c.export(side)["projects"], key=lambda p: (p["sort_order"], p["created_at"]))
    return [p["name"] for p in rows]


def reorder(c, side, *names):
    ids = {p["name"]: p["id"] for p in c.export(side)["projects"]}
    send(c, side, "project", "", "order", field="projects", old=[], new=[ids[n] for n in names])


def same_order(c, check, name, expected=None):
    a, b = projects(c, c.upstream), projects(c, c.fork)
    check(name, a == b and (expected is None or a == expected), {"upstream": a, "server": b})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(counts[k] for k in ("pushed", "applied", "refused")), counts)


def three(c):
    c.upstream.run("project-add", "B", "--key", "BB")
    c.settle()
    c.fork.run("project-add", "C", "--key", "CC")
    c.settle()


def order_both_ways(c, check):
    three(c)
    same_order(c, check, "new projects from each side", ["Shared", "B", "C"])
    reorder(c, c.upstream, "C", "Shared", "B")
    c.settle()
    same_order(c, check, "upstream reorders", ["C", "Shared", "B"])
    reorder(c, c.fork, "B", "C", "Shared")
    c.settle()
    same_order(c, check, "server reorders", ["B", "C", "Shared"])
    quiet(c, check)


def competing_orders(first, second):
    def case(c, check):
        three(c)
        orders = {first: ("C", "B", "Shared"), second: ("B", "Shared", "C")}
        for side in (first, second):
            reorder(c, getattr(c, side), *orders[side])
        c.settle()
        same_order(c, check, "the later order wins", list(orders[second]))
        quiet(c, check)
    return case


def new_on_both_sides(c, check):
    c.upstream.run("project-add", "Up", "--key", "UP")
    time.sleep(0.05)
    c.fork.run("project-add", "Down", "--key", "DN")
    c.settle()
    same_order(c, check, "projects made offline on both sides")
    quiet(c, check)


def numbers(c, side):
    return {t["title"]: t["number"] for t in c.export(side)["tasks"]}


def duplicates(first, second, count=1):
    """Both sides make tasks offline, so they take the same numbers."""
    def case(c, check):
        for side in (first, second):
            for i in range(count):
                time.sleep(0.05)
                getattr(c, side).run("add", "SHR", f"{side} {i}")
        for _ in range(3):
            c.settle()
        a, b = numbers(c, c.upstream), numbers(c, c.fork)
        check("the two sides give each task the same number", a == b, [a, b])
        check("no number is used twice", len(set(a.values())) == len(a) and len(set(b.values())) == len(b), [a, b])
        check("the earlier tasks keep theirs",
              all(a[f"{first} {i}"] == b[f"{first} {i}"] == i + 2 for i in range(count)), [a, b])
        quiet(c, check)
        time.sleep(0.05)
        c.upstream.run("add", "SHR", "next up")
        c.settle()
        c.fork.run("add", "SHR", "next down")
        c.settle()
        a, b = numbers(c, c.upstream), numbers(c, c.fork)
        check("later tasks get fresh numbers", a == b and len(set(a.values())) == len(a), [a, b])
    return case


CASES = {
    "project order both ways": order_both_ways,
    "competing orders, server later": competing_orders("upstream", "fork"),
    "competing orders, upstream later": competing_orders("fork", "upstream"),
    "projects made on both sides": new_on_both_sides,
    "same number, upstream task first": duplicates("upstream", "fork"),
    "same number, server task first": duplicates("fork", "upstream"),
    "three each, upstream first": duplicates("upstream", "fork", 3),
    "three each, server first": duplicates("fork", "upstream", 3),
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
                check("ran", False, f"{type(error).__name__}: {str(error)[:500]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
