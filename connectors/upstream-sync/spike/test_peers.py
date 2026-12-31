"""`python test_peers.py OPENBOARD-WITH-SYNC [UPSTREAM-OPENBOARD]`, on temporary stores only.

Two upstream stores, each with its own bridge and its own sign-in, through one server.
"""

import base64
import hashlib
import hmac
import json
import struct
import sys
import tempfile
import time
import urllib.parse
from pathlib import Path

import bridge
from test_deletes import Case
from test_links import step
from test_paging import decorated, full


def code(otpauth):
    """The current one-time sign-in code."""
    seed = urllib.parse.parse_qs(urllib.parse.urlsplit(otpauth).query)["secret"][0]
    mac = hmac.new(base64.b32decode(seed + "=" * (-len(seed) % 8)), struct.pack(">Q", int(time.time()) // 30),
                   hashlib.sha1).digest()
    number = struct.unpack(">I", mac[mac[19] & 15:][:4])[0] & 0x7FFFFFFF
    return f"{number % 1_000_000:06}"


class Peers(Case):
    """`upstream` is one peer and `other` the second, each with its own state."""

    def __init__(self, folder, exes):
        super().__init__(folder, exes)
        store = Path(folder) / "other.sqlite"
        store.touch()
        self.other = bridge.Upstream(exes[1], store)
        self.other_state = Path(folder) / "other.json"
        device = bridge.new_device()
        status, reply = self.server("POST", "/v1/login",
                                    {"code": code(self.server.totp), "name": "second", "device": device})
        assert status == 200, (status, reply)
        bridge.save_file(self.other_state, bridge.new_state(reply["token"], device))

    def sync(self, upstream, state_file):
        state = json.loads(state_file.read_text(encoding="utf-8"))
        return bridge.sync(upstream, self.server, state, lambda s: bridge.save_file(state_file, s))

    def settle(self):
        for _ in range(3):
            counts = [self.sync(self.upstream, self.state_file)]
            if hasattr(self, "other"):
                counts.append(self.sync(self.other, self.other_state))
        return counts

    def titles(self, side):
        return sorted(t["title"] for t in self.export(side)["tasks"] if not t.get("archived_at"))


def lanes(c, side):
    """Each project's lanes as that side shows them."""
    export = c.export(side)
    return {p["name"]: [x["name"] for x in sorted(export["lanes"], key=lambda x: (x["sort_order"], x["id"]))
                        if x["project_id"] == p["id"]] for p in export["projects"]}


def lane_order(c, check, name):
    boards = [lanes(c, side) for side in (c.upstream, c.other, c.fork)]
    check(f"{name}: lanes in the order they were made", all(
        order == ["Backlog", "To Do", "In Progress", "Done"] for board in boards for order in board.values()), boards)


def same(c, check, name):
    boards = [full(c, side) for side in (c.upstream, c.other, c.fork)]
    for key in boards[0]:
        check(f"{name}: {key}", boards[0][key] == boards[1][key] == boards[2][key],
              {"one": boards[0][key][:6], "other": boards[1][key][:6], "server": boards[2][key][:6]})


def quiet(c, check):
    counts = c.settle()
    check("then quiet", not any(x[k] for x in counts for k in ("pushed", "applied", "refused")), counts)


def arrives(c, check):
    decorated(c, c.upstream, 8)
    c.settle()
    same(c, check, "one peer's board reaches the other")
    lane_order(c, check, "first sync")
    for side, name in ((c.upstream, "Later"), (c.other, "Theirs"), (c.fork, "Server's")):
        side.run("project-add", name, "--key", name[:3].upper())
        c.settle()
    lane_order(c, check, "projects made since")
    quiet(c, check)


def edits_both_ways(c, check):
    c.upstream.run("add", "SHR", "From one")
    c.settle()
    c.other.run("add", "SHR", "From the other")
    c.settle()
    same(c, check, "tasks from each")
    number = {t["title"]: f"SHR-{t['number']}" for t in c.export(c.upstream)["tasks"]}
    step(c, "upstream", "edit", number["From the other"], "--title", "Renamed by one")
    step(c, "other", "move", number["From one"], "done")
    c.settle()
    same(c, check, "each edits the other's")
    step(c, "upstream", "edit", number["Doomed"], "--title", "older")
    step(c, "other", "edit", number["Doomed"], "--title", "newer")
    c.settle()
    same(c, check, "both edit one task")
    check("the later edit wins", "newer" in c.titles(c.upstream), c.titles(c.upstream))
    quiet(c, check)


def offline_duplicates(c, check):
    c.settle()  # the second peer has the project before it adds to it
    c.upstream.run("add", "SHR", "Made by one")
    time.sleep(0.05)
    c.other.run("add", "SHR", "Made by the other")
    c.settle()
    c.settle()
    numbers = [{t["title"]: t["number"] for t in c.export(s)["tasks"]} for s in (c.upstream, c.other, c.fork)]
    check("same numbers everywhere, none twice", numbers[0] == numbers[1] == numbers[2]
          and len(set(numbers[0].values())) == len(numbers[0]), numbers)
    quiet(c, check)


def deletes(c, check):
    c.upstream.run("add", "SHR", "Goes")
    c.settle()
    number = next(f"SHR-{t['number']}" for t in c.export(c.upstream)["tasks"] if t["title"] == "Goes")
    step(c, "upstream", "delete", number, "--yes")
    c.settle()
    check("gone here and on the server, archived on the other",
          c.task(c.upstream, "Goes") is None and c.task(c.fork, "Goes") is None
          and bool((c.task(c.other, "Goes") or {}).get("archived_at")),
          [c.task(s, "Goes") for s in (c.upstream, c.other, c.fork)])
    step(c, "other", "restore", number)
    c.settle()
    check("restored by the other, it returns everywhere",
          all("Goes" in c.titles(s) for s in (c.upstream, c.other, c.fork)),
          [c.titles(s) for s in (c.upstream, c.other, c.fork)])
    quiet(c, check)


def starting_over(c, check):
    decorated(c, c.upstream, 8)
    c.settle()
    for path in (c.other_state, c.state_file):
        old = json.loads(path.read_text(encoding="utf-8"))
        bridge.save_file(path, bridge.new_state(old["token"], old["device"]))
    c.settle()
    same(c, check, "both bridges reset")
    step(c, "upstream", "add", "SHR", "After the reset")
    c.settle()
    check("changes still travel", "After the reset" in c.titles(c.other) and "After the reset" in c.titles(c.fork),
          [c.titles(c.other), c.titles(c.fork)])
    same(c, check, "and nothing is doubled")


def one_key(c, check):
    c.settle()
    c.upstream.run("project-add", "Website", "--key", "WEB")
    time.sleep(0.05)
    c.other.run("project-add", "Webshop", "--key", "WEB")
    c.settle()
    c.settle()
    keys = [{p["name"]: p["key"] for p in c.export(s)["projects"]} for s in (c.upstream, c.other, c.fork)]
    check("two projects with one key get the same two keys everywhere", keys[0] == keys[1] == keys[2]
          and (keys[0]["Website"], keys[0]["Webshop"]) == ("WEB", "WEB2"), keys)
    quiet(c, check)


CASES = {"one key": one_key, "a board reaches the second peer": arrives, "edits both ways": edits_both_ways,
         "offline duplicates": offline_duplicates, "deletes": deletes, "bridges reset": starting_over}


def main(exes):
    failures = []
    for title, case in CASES.items():
        print(title, flush=True)

        def check(name, ok, detail=""):
            print(("  ok   " if ok else "  FAIL ") + name + ("" if ok else f": {str(detail)[:500]}"), flush=True)
            if not ok:
                failures.append(name)

        with tempfile.TemporaryDirectory() as folder:
            try:
                case(Peers(folder, exes), check)
            except Exception as error:
                check("ran", False, f"{type(error).__name__}: {str(error)[:500]}")

    print(f"{len(failures)} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    exes = [str(Path(p).resolve()) for p in sys.argv[1:3]]
    sys.exit(main((exes[0], exes[-1])))
