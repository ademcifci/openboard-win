"""Throwaway spike: two-way sync of projects (and their order), lanes, labels, modules, cycles, tasks,
pins, item links and outside links between an `openboard` store and a sync server, with no private shadow store. Upstream changes go up as cells that keep their clocks;
server cells come back as change lines for `openboard apply`.

A server delete wins over a later server edit. A task the server deleted is sent again, whole, if it
is still live upstream after the delete was applied there: it was restored, or edited after the delete
and before upstream heard of it. Editing the archived copy does not revive it.

The first round also sends every row the feed has no `create` for (it is older than the feed), at the
oldest clock, so that any real edit wins over it. A server change upstream refuses is kept and offered
again, less and less often, until it goes through or something newer replaces it.

Upstream changes a task's label list as one field; the server holds one row per task and label. The
bridge sends what was added and removed, and builds the list again on the way down.

The server allows one pin per item, one link per source, kind and target, and one outside link per
connector and item; of two, the lower id stays. The bridge applies the same rule upstream.
The server also applies upstream's rules on labels (one per name) and blocking links (no loop), so two sides
that break one together are settled there and the result comes down like any other change. A link upstream
refuses as a loop before the server has settled it is held and offered again.

Upstream's task edits are written into the server's History as the app would word them. The server's
History stays on the server.

Both directions are split. What goes up is cut into requests under the server's size limit, parents
first. Reply pages are collected and applied together, so that rows which belong together (a task's
delete and its links', a new task and its lane's order) are never applied apart.

Each user's bridge signs in under its own `new_device` name: a second sign-in under the same name
revokes the first one's token.

`server` is any function `(method, path, body, bearer) -> (status, dict)`; `http_server` makes the real one.
"""

import hashlib
import http.server
import json
import os
import secrets
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

PROTOCOL = 6
MINE = "upstream:"  # starts the stamps any bridge pushes; `own` narrows it to one
ATTACHED = ("link", "outside", "pin")  # hang off other rows, one per target
ENTITIES = ("project", "lane", "label", "module", "cycle", "task", *ATTACHED)  # parents first
TABLE = {"link": "item_link", "outside": "outside_link"}  # upstream name -> server table
NAME = {table: name for name, table in TABLE.items()}
PIN_KINDS = ("task", "cycle", "module")
MAX_PUSH = 4 << 20  # bytes of changes in one request; the server refuses a body over 8 MiB
RANK = ("project", "lane", "label", "module", "cycle", "task", "task_label", "item_link", "outside_link", "pin",
        "task_change")  # server tables, parents first
LOCAL = {"project": {"next_number": 1}, "task": {"agent": "", "agent_session": "", "agent_claim": ""}}


class Upstream:
    def __init__(self, exe, store):
        self.exe, self.store = str(exe), str(store)

    def run(self, *args, stdin=None):
        done = subprocess.run([self.exe, "--store", self.store, *args], input=stdin,
                              capture_output=True, encoding="utf-8")
        if done.returncode:
            raise RuntimeError(f"openboard {args}: {done.stderr}")
        return done.stdout


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    """A redirect would carry the token wherever it points."""

    def redirect_request(self, *args):
        return None


def http_server(base, context=None, timeout=60):
    """A `server` for a sync server at `base`: https, or plain http to this computer only."""
    base = base.rstrip("/")
    url = urllib.parse.urlsplit(base)
    if url.scheme != "https" and not (url.scheme == "http" and url.hostname in ("localhost", "127.0.0.1", "::1")):
        raise ValueError("The server address must start with https://.")
    opener = urllib.request.build_opener(_NoRedirect, urllib.request.HTTPSHandler(context=context))

    def server(method, path, body, bearer=None):
        headers = {"Content-Type": "application/json", "User-Agent": "openboard-upstream-sync"}
        if bearer:
            headers["Authorization"] = f"Bearer {bearer}"
        request = urllib.request.Request(base + path, json.dumps(body).encode(), headers, method=method)
        try:
            with opener.open(request, timeout=timeout) as reply:
                return reply.status, json.load(reply)
        except urllib.error.HTTPError as error:
            text = error.read().decode(errors="replace")
            try:
                return error.code, json.loads(text)
            except ValueError:  # a proxy's own page, or a redirect
                return error.code, {"error": text[:200]}

    server.base, server.context = base, context  # for the Rust connector
    return server


def own(state):
    """What this bridge's stamps start with, so they alone are not sent back down to it. Another bridge's
    are changes like any other, and a bridge that starts over is another bridge."""
    return f"{MINE}{state['instance']}:"


def new_device():
    """A name to sign in with. Keep it with the token, and use it again when signing in again."""
    return f"upstream-{secrets.token_hex(8)}"


def new_state(token, device):
    return {"instance": secrets.token_hex(4), "token": token, "device": device, "vector": {}, "seq": 0, "counters": {}, "stamps": {}, "pending": None, "ours": [], "inbox": None,
            "split": False, "order_h": {},  # an upload in parts, and the newest order sent per list
            "deleted": {},  # server tombstones: id -> HLC
            "based": False,  # whether rows older than the feed have gone up
            "held": {},  # line id -> {line, tries, due}: refused by upstream, to offer again
            "pairs": {}, "label_h": {},  # newest label change pushed, per task|label and per task
            "last": "", "mark": 0}  # to notice a restored backup: the last feed line read, and our mark on the server


def mark_key(state):
    return "@openboard-relay:" + own(state) + "mark"  # the server takes receipts for relay keys only


def went_back(state, vector):
    """Whether the server holds less than it did: our mark, or its own count of changes, is lower."""
    if state.get("mark") and vector.get(mark_key(state), 0) < state["mark"]:
        return True
    return any(k.startswith("@openboard-relay:") and vector.get(k, 0) < n for k, n in state["vector"].items())


def rewind(state):
    """Forgets what was sent and received, so the next round compares everything again. Stamps come from
    the feed's own clocks, so what is sent twice changes nothing."""
    state.update(vector={}, seq=0, last="", mark=0, based=False, pending=None, inbox=None, split=False,
                 stamps={}, order_h={}, deleted={}, pairs={}, label_h={}, held={})


def export_rows(export, entity):
    return export[{"link": "links", "outside": "outside_links"}.get(entity, entity + "s")]


def refs(entity, row):
    """The rows a pin or link needs, as (entity, id)."""
    if entity == "pin":
        return [(row["kind"], row["item_id"])]
    if entity == "outside":
        return [("task", row["task_id"])]
    if entity == "link":
        return [("task", row[k]) for k in ("source_item", "target_item") if row.get(k)]
    return []


def tasks_of(entity, row):
    return {i for kind, i in refs(entity, row) if kind == "task"}


def clash_keys(entity, row):
    """Two pins or links that share any of these keys clash."""
    if entity == "outside":
        return [(row["connector"], k, row[k]) for k in ("outside_id", "task_id")]
    same = ("kind", "item_id") if entity == "pin" else ("source_item", "kind", "target_item", "target_ref")
    return [tuple(row.get(k) for k in same)]


def save_file(path, state):
    """Replaces the state file as a whole: a kill leaves the old state or the new one, never part of one."""
    temporary = f"{path}.tmp"
    with open(temporary, "w", encoding="utf-8") as out:
        out.write(json.dumps(state))  # json.dump would use the much slower pure Python encoder
        out.flush()
        os.fsync(out.fileno())
    os.replace(temporary, path)


def column(value):
    """An export value as the server's column holds it."""
    if isinstance(value, bool):
        return int(value)
    if isinstance(value, list):  # theme_colors; empty in this spike
        return ",".join(value)
    return value


def to_changes(state, lines, export):
    """Upstream change lines as one change set."""
    cells, orders, tombs = [], [], []
    typed = {}  # task -> its latest History row, while that is a title or notes edit
    # Kept in the state, so a row can still name a lane or label deleted in the same batch.
    names = state.setdefault("names", {})
    for key in ("lanes", "labels", "modules", "cycles"):
        names.update({x["id"]: x["name"] for x in export[key]})

    def stamp(line):
        wall, counter, device = line["clock"].split("-")
        d = own(state) + device
        state["counters"][d] = state["counters"].get(d, 0) + 1
        return {"h": int(wall) * 65536 + int(counter, 16), "d": d, "n": state["counters"][d]}

    def cell(t, r, c, v, line):
        key = f"{t}|{r}|{c}"
        t = TABLE.get(t, t)
        new = {"t": t, "r": r, "c": c, "v": column(v), **stamp(line)}
        # What this edit was made on top of, so the server does not report a sequential edit as a clash.
        old = state["stamps"].get(key)
        if old and line["op"] == "set" and old["v"] == column(line.get("old")):
            new["seen"] = {old["d"]: old["n"]}
        state["stamps"][key] = {"h": new["h"], "d": new["d"], "n": new["n"], "v": new["v"]}
        cells.append(new)

    def history(line, field, old="", new="", old_raw="", new_raw=""):
        """One History row. As in the app, typing within a minute extends the last title or notes row."""
        last = typed.pop(line["entity_id"], None)
        if field in ("title", "notes"):
            if last and last["field"]["v"] == field and line["at"] - last["at"]["v"] < 60_000:
                last["at"]["v"], last["new_value"]["v"] = line["at"], new
                typed[line["entity_id"]] = last
                return
        sync_id = hashlib.sha256(f"{line['id']}|{field}".encode()).hexdigest()[:32]
        row = {"present": None, "task_id": line["entity_id"], "at": line["at"], "field": field,
               "old_value": old, "new_value": new, "actor": "upstream", "old_raw": old_raw, "new_raw": new_raw}
        made = {c: {"t": "task_change", "r": sync_id, "c": c, "v": v, **stamp(line)} for c, v in row.items()}
        cells.extend(made.values())
        if field in ("title", "notes"):
            typed[line["entity_id"]] = made

    def edited(line):
        """The History row for one edited task field, worded as the app words it."""
        field, old, new = line["field"], line.get("old"), line.get("new")
        raw = lambda v: json.dumps(v, separators=(",", ":"))
        if field in ("title", "notes"):
            history(line, field, old or "", new or "")
        elif field in ("kind", "priority"):
            shown = lambda v: "No priority" if v == "none" else (v or "").capitalize()
            history(line, "type" if field == "kind" else field, shown(old), shown(new))
        elif field in ("due_date", "commit_id", "commit_date"):
            label = {"due_date": "due date", "commit_id": "commit ID", "commit_date": "commit date"}[field]
            history(line, label, old or "", new or "")
        elif field in ("lane_id", "module_id", "cycle_id"):
            label = "status" if field == "lane_id" else field[:-3]
            history(line, label, names.get(old, ""), names.get(new, ""), raw(old), raw(new))

    for line in lines:
        t, r, op = line["entity"], line["entity_id"], line["op"]
        if op == "order":
            if line["field"] in ("lanes", "tasks"):
                kind = "project_lanes" if line["field"] == "lanes" else "lane_tasks"
                orders.append({"t": kind, "r": r, "ids": line["new"], **stamp(line)})
            elif line["field"] in ("projects", "pins"):  # the server keeps these orders on each row
                for index, row_id in enumerate(line["new"]):
                    cell(line["field"][:-1], row_id, "sort_order", index, line)
            continue
        if t not in ENTITIES:
            continue  # out of the spike's scope
        if op == "create":
            row = {k: v for k, v in line["new"].items() if k not in ("id", "label_ids")}
            if t in ("task", "lane"):
                row.pop("sort_order", None)  # travels as an order
            if t == "pin":
                kind, item = row.pop("kind"), row.pop("item_id")
                row.update({f"{k}_id": item if k == kind else None for k in PIN_KINDS})
            for c, v in {"present": None, **row, **LOCAL.get(t, {})}.items():
                cell(t, r, c, v, line)
            if t == "task" and not line.get("base"):  # old rows are not news for History
                if line.get("revive"):
                    history(line, "restored")
                else:
                    history(line, "created", new=names.get(line["new"]["lane_id"], ""))
        elif op == "set" and line["field"] == "label_ids":
            old, new = set(line["old"] or []), set(line["new"])
            if old != new and "id" in line:  # a revival's labels line is the bridge's own, not an edit
                sides = [sorted(old), sorted(new)]
                history(line, "labels", *(", ".join(sorted(names.get(x, "") for x in s)) for s in sides),
                        *(json.dumps(s, separators=(",", ":")) for s in sides))
            for label in sorted(old ^ new):
                pair = f"{r}|{label}"
                stamped = stamp(line)
                state["pairs"][pair] = stamped["h"]
                state["label_h"][r] = max(stamped["h"], state["label_h"].get(r, 0))
                if label in new:
                    cells.append({"t": "task_label", "r": pair, "c": "present", "v": None, **stamped})
                else:
                    tombs.append({"t": "task_label", "r": pair, **stamped})
        elif op == "set":
            cell(t, r, line["field"], line["new"], line)
            if t == "task":
                edited(line)
        elif op in ("archive", "restore"):
            field = "archived_at" if t == "task" else "archived"
            # `at` of the line is when it was recorded, which is not always the task's archive time.
            value = (line.get("archived_at") or line["at"] if op == "archive" else None) if t == "task" else op == "archive"
            cell(t, r, field, value, line)
            if t == "task":
                history(line, "archived" if op == "archive" else "restored")
        elif op == "delete":
            tombs.append({"t": TABLE.get(t, t), "r": r, **stamp(line)})
    return {"vector": {}, "cells": cells, "orders": orders, "tombstones": tombs}


def to_lines(state, changes, export, unsent=frozenset()):
    """Server cells the bridge did not push, as change lines for upstream. `unsent` names the lists whose
    order is still waiting to go up: the server's order for them is about to be replaced."""
    here = {t: {row["id"]: row for row in export_rows(export, t)} for t in ENTITIES}
    lines, moved = [], {}  # moved: (order, project) -> a stamp that moved one of its rows
    born = {}  # row created by these lines -> its clock, which its labels and orders must follow
    taken = {}  # pin or link entity -> clash key -> ids, so each new one is not compared with all of them
    for t in ATTACHED:
        taken[t] = {}
        for x in here[t].values():
            for key in clash_keys(t, x):
                taken[t].setdefault(key, set()).add(x["id"])
    changes = {**changes, **{key: [{**x, "t": NAME.get(x["t"], x["t"])} for x in changes[key]]
                             for key in ("cells", "tombstones")}}

    def project_of(entity, row, entity_id):
        if entity == "project":
            return entity_id
        if entity in ("link", "outside"):
            return here["task"][min(tasks_of(entity, row))]["project_id"]
        return row["project_id"]

    def line(stamped, entity, entity_id, project_id, op, **rest):
        wall, counter = stamped["h"] >> 16, stamped["h"] & 0xFFFF
        device = hashlib.sha256(stamped["d"].encode()).hexdigest()[:16]
        if device not in state["ours"]:
            state["ours"].append(device)
        lines.append({"id": f"{device}:{stamped['n']}", "clock": f"{wall:013}-{counter:04x}-{device}",
                      "at": wall, "device": device, "actor": "sync", "entity": entity,
                      "entity_id": entity_id, "project_id": project_id, "op": op, **rest})

    for tomb in changes["tombstones"]:
        if tomb["t"] in ENTITIES and not tomb["d"].startswith(own(state)):
            state["deleted"][tomb["r"]] = tomb["h"]

    rows = {}
    for c in changes["cells"]:
        if c["t"] in ENTITIES:
            rows.setdefault((ENTITIES.index(c["t"]), c["r"]), []).append(c)
            if not c["d"].startswith(own(state)):
                mine = state["stamps"].get(f"{c['t']}|{c['r']}|{c['c']}")
                # The reply is from before this request: a position upstream has since changed is stale.
                if c["c"] == "sort_order" and mine and c["h"] < mine["h"]:
                    continue
                state["stamps"][f"{c['t']}|{c['r']}|{c['c']}"] = {k: c[k] for k in ("h", "d", "n", "v")}

    for (index, r), cells in sorted(rows.items(), key=lambda item: item[0][0]):
        t = ENTITIES[index]
        cells = [c for c in cells if not c["d"].startswith(own(state))]
        if not cells:
            continue
        if t in ("project", "pin"):
            cells = [c for c in cells if not (c["c"] == "sort_order" and
                     c["h"] < state["stamps"].get(f"{t}|{r}|sort_order", c)["h"])]
        values = {c["c"]: c["v"] for c in cells if c["c"] not in ("present", *LOCAL.get(t, {}))}
        if "archived" in values:
            values["archived"] = bool(values["archived"])
        if "theme_colors" in values:
            values["theme_colors"] = [v for v in (values["theme_colors"] or "").split(",") if v]
        old = here[t].get(r)
        if old is None:
            # A new row always has `present`. Without it this is an edit to a row deleted meanwhile.
            if not any(c["c"] == "present" for c in cells):
                continue
            row = {"id": r, **values}
            if t == "task":
                row["label_ids"] = []
            if t == "pin":
                targets = {k: row.pop(f"{k}_id", None) for k in PIN_KINDS}
                row["kind"], row["item_id"] = next((k, v) for k, v in targets.items() if v)
            if t not in ("link", "outside"):
                row.setdefault("sort_order", 0)
            newest = max(cells, key=lambda c: (c["h"], c["n"]))
            if t in ATTACHED:
                # Its target was deleted upstream meanwhile.
                if any(i not in here[kind] for kind, i in refs(t, row)):
                    continue
                twins = set().union(*(taken[t].get(key, set()) for key in clash_keys(t, row)))
                if any(i < r for i in twins):
                    continue  # the server keeps ours and will drop this one
                for x in [here[t][i] for i in sorted(twins) if i in here[t]]:
                    now = {"h": max(newest["h"], int(time.time() * 1000) * 65536), "d": "clash", "n": newest["n"]}
                    line(now, t, x["id"], project_of(t, x, x["id"]), "delete")
                    del here[t][x["id"]]
                    for key in clash_keys(t, x):
                        taken[t][key].discard(x["id"])
                for key in clash_keys(t, row):
                    taken[t].setdefault(key, set()).add(r)
            here[t][r] = row
            born[r] = newest["h"]
            line(newest, t, r, project_of(t, row, r), "create", new=row)
            continue
        project = project_of(t, old, r)
        if t in ("project", "pin"):
            for c in cells:
                if c["c"] == "sort_order" and c["v"] != old["sort_order"]:
                    old["sort_order"] = c["v"]
                    moved[("projects", "") if t == "project" else ("pins", project)] = c
            if t == "pin":
                continue
        # A move sets completed_at itself, so the lane goes first and the real time lands on top.
        for c in sorted(cells, key=lambda c: c["c"] != "lane_id"):
            field = c["c"]
            # Positions never travel as a field: projects and pins go as orders, lanes and tasks have their own.
            if field == "sort_order" or field not in values or old.get(field) == values[field]:
                continue
            # Deleted upstream meanwhile: the reply can still point a task at it.
            if field in ("module_id", "cycle_id") and values[field] and values[field] not in here[field[:-3]]:
                continue
            if field == "archived_at":  # upstream takes the archive time from the line's `at`
                line(c, t, r, project, "archive" if values[field] else "restore",
                     **({"at": values[field]} if values[field] else {}))
            elif field == "archived":
                line(c, t, r, project, "archive" if values[field] else "restore")
            else:
                line(c, t, r, project, "set", field=field, old=old.get(field), new=values[field])

    # Labels, after the rows they join: the newest server add or remove of each pair.
    pairs = {}
    for on, items in ((True, changes["cells"]), (False, changes["tombstones"])):
        for x in items:
            if x["t"] == "task_label" and not x["d"].startswith(own(state)) and x["h"] >= state["pairs"].get(x["r"], 0):
                if x["r"] not in pairs or x["h"] > pairs[x["r"]][0]["h"]:
                    pairs[x["r"]] = (x, on)
    by_task = {}
    for pair, change in pairs.items():
        task, label = pair.split("|")
        by_task.setdefault(task, []).append((label, *change))
    for task, edits in by_task.items():
        row = here["task"].get(task)
        # A deleted task keeps its labels on the archived copy upstream.
        if row is None or task in state["deleted"]:
            continue
        old = set(row["label_ids"])
        new = set(old)
        for label, _, on in edits:
            if not on:
                new.discard(label)
            elif label in here["label"]:
                new.add(label)
        if new != old:
            newest = max((x for _, x, _ in edits), key=lambda x: x["h"])
            # The server has already merged what upstream sent, so this must not lose to it.
            h = max(newest["h"], state["label_h"].get(task, 0) + 1, born.get(task, 0) + 1)
            line({**newest, "h": h}, "task", task, row["project_id"], "set", field="label_ids",
                 old=sorted(old), new=sorted(new))

    for (field, project), stamped in moved.items():
        rows_here = here["project" if field == "projects" else "pin"].values()
        tie = "created_at" if field == "projects" else "id"
        ids = [x["id"] for x in sorted(rows_here, key=lambda x: (x["sort_order"], x[tie]))
               if field == "projects" or x["project_id"] == project]
        line(stamped, "project", project, project, "order", field=field, old=[], new=ids)

    for order in changes["orders"]:
        key = f"{order['t']}|{order['r']}"
        if order["d"].startswith(own(state)) or key in unsent or order["h"] < state["order_h"].get(key, 0):
            continue
        entity, field = ("project", "lanes") if order["t"] == "project_lanes" else ("lane", "tasks")
        owner = here[entity].get(order["r"])
        if owner:
            project = order["r"] if entity == "project" else owner["project_id"]
            # Upstream ignores an order older than the row it orders, and the server's can be.
            stamped = {**order, "h": max(order["h"], born.get(order["r"], 0) + 1)}
            line(stamped, entity, order["r"], project, "order", field=field, old=[], new=order["ids"])
    for tomb in changes["tombstones"]:
        if tomb["t"] in ENTITIES and not tomb["d"].startswith(own(state)):
            old = here[tomb["t"]].get(tomb["r"])
            # A deleted task keeps its pins and links on the archived copy upstream.
            if old and not (tomb["t"] in ATTACHED and tasks_of(tomb["t"], old) & set(state["deleted"])):
                line(tomb, tomb["t"], tomb["r"], project_of(tomb["t"], old, tomb["r"]), "delete")
    return lines


def revivals(state, export):
    """The change set that sends deleted tasks upstream still has live, or None."""
    lines = []
    for task in export["tasks"]:
        tomb = state["deleted"].get(task["id"])
        # A task whose project or lane went too has nowhere to go on the server.
        if tomb is None or task.get("archived_at") or {task["project_id"], task["lane_id"]} & set(state["deleted"]):
            continue
        wall = max(int(time.time() * 1000), (tomb >> 16) + 1)  # newer than the tombstone
        stamped = {"clock": f"{wall:013}-0000-revive", "at": wall}
        # A module or cycle the server deleted must not come back as a pointer on the revived task.
        row = {k: None if k in ("module_id", "cycle_id") and v in state["deleted"] else v for k, v in task.items()}
        lines.append({**stamped, "id": f"revive:{task['id']}:{wall}", "entity": "task", "entity_id": task["id"],
                      "op": "create", "new": row, "revive": True})
        lane = sorted((t for t in export["tasks"] if t["lane_id"] == task["lane_id"]), key=lambda t: t["sort_order"])
        lines.append({**stamped, "entity": "lane", "entity_id": task["lane_id"], "op": "order", "field": "tasks",
                      "new": [t["id"] for t in lane]})
        kept = [label for label in task["label_ids"] if label not in state["deleted"]]
        if kept:
            lines.append({**stamped, "entity": "task", "entity_id": task["id"], "op": "set", "field": "label_ids",
                          "old": [], "new": kept})
        del state["deleted"][task["id"]]
        # Its pins and links went with it on the server. Ones to a task still deleted wait for that task.
        for entity in ATTACHED:
            for item in export_rows(export, entity):
                needed = refs(entity, item)
                if task["id"] in tasks_of(entity, item) and not any(i in state["deleted"] for _, i in needed):
                    lines.append({**stamped, "id": f"revive:{item['id']}:{wall}", "entity": entity,
                                  "entity_id": item["id"], "op": "create", "new": item})
    return to_changes(state, lines, export) if lines else None


def nothing():
    return {"vector": {}, "cells": [], "orders": [], "tombstones": []}


def split(changes):
    """The first request's worth of a change set, and the rest (None if it all fits).

    A row's cells stay together. Removed pins, links and labels go first, so a replacement does not clash
    with what it replaces; other deletes go last, after whatever moved out of the deleted row.
    """
    rows = {}
    for c in changes["cells"]:
        rows.setdefault((RANK.index(c["t"]), c["r"]), []).append(c)
    early = ("task_label", "item_link", "outside_link", "pin")
    units = [("tombstones", [x]) for x in changes["tombstones"] if x["t"] in early]
    units += [("cells", rows[key]) for key in sorted(rows)]
    units += [("orders", [x]) for x in changes["orders"]]
    units += [("tombstones", [x]) for x in changes["tombstones"] if x["t"] not in early]
    head, rest, size = nothing(), nothing(), 0
    for kind, items in units:
        if size <= MAX_PUSH:  # once over, the size only grows: no need to measure the others
            size += len(json.dumps(items))
        target = head if size <= MAX_PUSH or not any(head[k] for k in ("cells", "orders", "tombstones")) else rest
        target[kind] += items
    return head, rest if any(rest[k] for k in ("cells", "orders", "tombstones")) else None


def collect(inbox, changes):
    """Adds a reply page to those already held; a later copy of a cell, order or tombstone replaces it."""
    inbox = inbox or {"cells": {}, "orders": {}, "tombstones": {}}
    for key, fields in (("cells", "trc"), ("orders", "tr"), ("tombstones", "tr")):
        for x in changes[key]:
            inbox[key]["|".join(x[f] for f in fields)] = x
    return inbox


def archive_times(lines, export):
    """The archive lines with each task's own archive time, which the line does not carry."""
    times = {t["id"]: t.get("archived_at") for t in export["tasks"]}
    return [{**x, "archived_at": times.get(x["entity_id"])} if x["op"] == "archive" and x["entity"] == "task" else x
            for x in lines]


def lane_orders(lines, export):
    """An order line for each lane that new tasks went into, and for each project that got new lanes.

    Upstream records none for tasks that came in through `apply`, or for a new project's lanes, and
    without one the server makes up an order and sends it back.
    """
    lanes = {x["new"]["lane_id"] for x in lines if x["entity"] == "task" and x["op"] == "create"}
    newest = max((x["clock"] for x in lines), default="")
    projects = {x["new"]["project_id"] for x in lines if x["entity"] == "lane" and x["op"] == "create"}

    def orders(entity, field, owners, rows, key):
        return [{"clock": newest, "entity": entity, "entity_id": owner, "op": "order", "field": field,
                 "new": [x["id"] for x in sorted(export[rows], key=lambda x: x["sort_order"]) if x[key] == owner]}
                for owner in sorted(owners)]

    return (orders("project", "lanes", projects, "lanes", "project_id")
            + orders("lane", "tasks", lanes, "tasks", "lane_id"))


def _binary_sync(exe, upstream, server, state, save, crash):
    """The same round run by the Rust connector, so the suites judge both.

    A `server` that is a function is put behind HTTP on this computer; `http_server`'s is passed by address.
    """
    class Front(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            bearer = self.headers.get("Authorization", "").removeprefix("Bearer ")
            status, reply = server("POST", self.path, body, bearer)
            data = json.dumps(reply).encode()
            self.send_response(status)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *args):
            pass

    with tempfile.TemporaryDirectory() as folder:
        front, base, extra = None, getattr(server, "base", None), []
        if base is None:
            front = http.server.HTTPServer(("127.0.0.1", 0), Front)
            threading.Thread(target=front.serve_forever, daemon=True).start()
            base = f"http://127.0.0.1:{front.server_port}"
        elif getattr(server.context, "cafile", None):
            extra = ["--ca", server.context.cafile]
        path = os.path.join(folder, "state.json")
        save_file(path, state)
        with open(path, "rb") as before:
            given = before.read()
        env = {**os.environ, "BRIDGE_PUSH": str(MAX_PUSH), "BRIDGE_CRASH": crash or ""}
        try:
            done = subprocess.run([exe, "sync", "--openboard", upstream.exe, "--store", upstream.store, "--state", path,
                                   "--server", base, *extra], capture_output=True, encoding="utf-8", env=env)
        finally:
            if front:
                front.shutdown()
                front.server_close()
        with open(path, "rb") as after:
            kept = after.read()
        if kept != given:  # only what the connector itself saved
            state.clear()
            state.update(json.loads(kept))
            save(state)
    if done.returncode == 3:
        raise SystemExit(3)
    if done.returncode:
        raise RuntimeError(done.stderr.strip())
    return json.loads(done.stdout)


def older_than_feed(feed, lines, export):
    """What the first round sends besides `lines`, and `lines` without edits to rows that are gone.

    Rows with no `create` in the feed go up as `create` lines at the oldest clock. An edit to such a row
    that has since gone would reach the server with no row to land on, and it would refuse the page.
    """
    made = {x["entity_id"] for x in feed if x["op"] == "create"}
    here = {row["id"] for entity in ENTITIES for row in export_rows(export, entity)}
    lines = [x for x in lines if x["op"] == "delete" or not x["entity_id"] or x["entity_id"] in made | here]
    tasks = {t["id"]: t["project_id"] for t in export["tasks"]}
    base = []

    def line(entity, entity_id, project_id, op, counter=0, **rest):
        base.append({"clock": f"{1:013}-{counter:04x}-base", "entity": entity, "entity_id": entity_id,
                     "project_id": project_id, "op": op, **rest})

    old = [(entity, row) for entity in ENTITIES for row in export_rows(export, entity) if row["id"] not in made]
    for entity, row in old:
        project = row["id"] if entity == "project" else row.get("project_id") or tasks.get(
            row.get("source_item") or row.get("task_id"), "")
        line(entity, row["id"], project, "create", new=row, base=True, id=f"base:{row['id']}",
             at=row.get("created_at") or 0)
        if entity == "task" and row["label_ids"]:
            line(entity, row["id"], project, "set", 1, field="label_ids", old=[], new=sorted(row["label_ids"]), at=0)
    ordered = lambda rows: [x["id"] for x in sorted(rows, key=lambda x: x["sort_order"])]
    for project in sorted({row["project_id"] for entity, row in old if entity == "lane"}):
        line("project", project, project, "order", field="lanes",
             new=ordered(x for x in export["lanes"] if x["project_id"] == project))
    covered = {x["new"]["lane_id"] for x in lines if x["entity"] == "task" and x["op"] == "create"}
    for lane in sorted({row["lane_id"] for entity, row in old if entity == "task"} - covered):
        line("lane", lane, "", "order", field="tasks", new=ordered(x for x in export["tasks"] if x["lane_id"] == lane))
    return base, lines


def replaces(line):
    """What a line writes: a newer one that writes the same makes a held one pointless."""
    what = "archived" if line["op"] in ("archive", "restore") else line.get("field") or line["op"]
    return line["entity"], line["entity_id"], line["op"] == "order", what


def sync(upstream, server, state, save, crash=None):
    """One round. `save(state)` must be durable. `crash` names a point to fail at, for tests."""
    if os.environ.get("BRIDGE_BIN"):
        return _binary_sync(os.environ["BRIDGE_BIN"], upstream, server, state, save, crash)
    counts = {"pushed": 0, "applied": 0, "older": 0, "refused": 0, "refusals": [], "held": 0, "restored": False}

    def request(changes):
        status, reply = server("POST", "/v1/sync", {"protocol": PROTOCOL, "device": state["device"],
                                                    "vector": state["vector"], "changes": changes}, state["token"])
        if status != 200:
            raise RuntimeError(f"server {status}: {reply}")
        return reply

    # Asked before anything is sent, which would put the mark back.
    if state.get("mark") and went_back(state, request(nothing())["vector"]):
        rewind(state)
        state["resend"] = True  # the server was restored: what came from it goes back too
        counts["restored"] = True
        save(state)
    seen = dict(state["vector"])

    # 1. Journal what upstream changed before any request, so a retry sends the same stamps.
    if state["pending"] is None:
        read = lambda since: [json.loads(x) for x in upstream.run("changes", "--since", str(since)).splitlines()]
        since = state["seq"]
        lines = read(max(since - 1, 0))
        if since:
            # The last line read must still be there: a restored store has lost it, or has another in its place.
            if lines and lines[0]["seq"] == since and state.get("last") in (None, "", lines[0]["id"]):
                lines = lines[1:]
            else:
                rewind(state)
                # A new name for this side: what it sent before the backup must come back down.
                state["instance"] = secrets.token_hex(4)
                counts["restored"], since, seen = True, 0, {}
                lines = read(0)
        first = not state.get("based")
        if lines or first:
            if lines:
                state["seq"], state["last"] = lines[-1]["seq"], lines[-1]["id"]
            # Lines that came from the server are not echoed back, unless a restored server has lost them.
            theirs = [x for x in lines if state.get("resend") or x["device"] not in state["ours"]]
            export = json.loads(upstream.run("export"))
            base = []
            if first:
                base, theirs = older_than_feed(read(0) if since else lines, theirs, export)
                state["based"] = True
            state["pending"] = to_changes(
                state, base + archive_times(theirs, export) + lane_orders(theirs, export), export)
            state["resend"] = False
            save(state)

    while True:
        changes, rest = split(state["pending"] or nothing())
        # In a split upload, rows reach the server before the order that lists them, and it stamps an order of
        # its own. So the order is dated when it is sent, and the server's interim one is stale on the way down.
        state["split"] = state["split"] or rest is not None
        for order in changes["orders"]:
            if state["split"]:
                order["h"] = max(order["h"], int(time.time() * 1000) * 65536)
            key = f"{order['t']}|{order['r']}"
            state["order_h"][key] = max(order["h"], state["order_h"].get(key, 0))
        reply = request(changes)
        if crash == "after-push":
            raise SystemExit(3)
        counts["pushed"] += len(changes["cells"]) + len(changes["orders"]) + len(changes["tombstones"])

        inbox = collect(state["inbox"], reply["changes"])
        through = reply["changes"].get("through") or {}
        # The reply is from before these changes: what the server does about a new project (a taken key is
        # changed) is only in the next one, and applying the two apart would rename the wrong project.
        if reply["more"] or any(c["t"] == "project" and c["c"] == "present" for c in changes["cells"]):
            # Held, not applied, until the last page. Saved with the cursor that asks for the next one.
            state["inbox"], state["pending"] = inbox, rest
            state["vector"].update(through)
            save(state)
            continue

        held = state.setdefault("held", {})
        export = json.loads(upstream.run("export"))
        for entry in held.values():  # a row whose create was refused still takes the server's edits
            line = entry["line"]
            if line["op"] == "create":
                rows = export_rows(export, line["entity"])
                if all(x["id"] != line["entity_id"] for x in rows):
                    rows.append(dict(line["new"]))
        lines = to_lines(state, {key: list(pages.values()) for key, pages in inbox.items()}, export,
                         {f"{o['t']}|{o['r']}" for o in (rest or nothing())["orders"]})
        gone = {x["r"] for x in inbox["tombstones"].values()}
        coming = {replaces(x) for x in lines}
        for key, entry in list(held.items()):
            if entry["line"]["entity_id"] in gone or replaces(entry["line"]) in coming:
                del held[key]
        now = int(time.time() * 1000)
        again = [entry["line"] for entry in held.values() if entry["due"] <= now]
        # A link refused as a loop goes last, after what may break the loop; a refused create goes first.
        loop = lambda x: x["entity"] == "link"
        lines = [x for x in again if not loop(x)] + lines + [x for x in again if loop(x)]
        # A key is given up before another project arrives with it, so upstream renames nothing itself.
        lines.sort(key=lambda x: not (x["entity"] == "project" and x["op"] == "set" and x["field"] == "key"))
        summary = {"refusals": []}
        if lines:
            save(state)  # the made-up device ids must survive a crash, or their lines echo back
            if crash == "before-apply":
                raise SystemExit(3)
            summary = json.loads(upstream.run("apply", stdin="".join(json.dumps(x) + "\n" for x in lines)))
            for key in ("applied", "older", "refused"):
                counts[key] += summary[key]
            counts["refusals"] += summary["refusals"]
        if crash == "after-apply":
            raise SystemExit(3)
        reasons = {x["id"]: x["reason"] for x in summary["refusals"]}
        for line in lines:
            entry = held.pop(line["id"], None)
            if line["id"] not in reasons:
                continue
            tries = entry["tries"] + 1 if entry else 0
            # Again next round, then ever less often: upstream writes a History row for each refusal.
            wait = 0 if not tries or "blocking cycle" in reasons[line["id"]] else min(60_000 << tries - 1, 86_400_000)
            held[line["id"]] = {"line": line, "tries": tries, "due": now + wait}
        counts["held"] = len(held)

        # 2. Only now move the cursors. Revivals are queued in the same save.
        queued = revivals(state, json.loads(upstream.run("export"))) if state["deleted"] else None
        if rest and queued:
            queued = {key: rest[key] + queued[key] for key in ("cells", "orders", "tombstones")}
        state["pending"], state["inbox"] = queued or rest, None
        state["vector"].update(through)
        save(state)
        if state["pending"] is None:
            state["split"] = False
            save(state)
            if counts["pushed"] or state["vector"] != seen:
                # Left on the server after anything happened, so a later restore of an older copy shows.
                mark = max(state.get("mark", 0) + 1, int(time.time() * 1000))
                held_mark = {mark_key(state): mark}
                request({**nothing(), "vector": held_mark, "through": held_mark})
                state["mark"] = mark
                save(state)
            return counts
