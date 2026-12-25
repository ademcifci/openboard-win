"""Throwaway spike: two-way sync of projects (and their order), lanes, labels, modules, cycles, tasks,
pins, item links and outside links between an `openboard` store and a sync server, with no private shadow store. Upstream changes go up as cells that keep their clocks;
server cells come back as change lines for `openboard apply`.

A server delete wins over a later server edit. A task the server deleted is sent again, whole, if it
is still live upstream after the delete was applied there: it was restored, or edited after the delete
and before upstream heard of it. Editing the archived copy does not revive it.

Upstream changes a task's label list as one field; the server holds one row per task and label. The
bridge sends what was added and removed, and builds the list again on the way down.

The server allows one pin per item, one link per source, kind and target, and one outside link per
connector and item; of two, the lower id stays. The bridge applies the same rule upstream.
Upstream also refuses blocking links that make a cycle, which the server accepts: a link upstream
refuses for that is deleted from the server.

Both directions are split. What goes up is cut into requests under the server's size limit, parents
first. Reply pages are collected and applied together, so that rows which belong together (a task's
delete and its links', a new task and its lane's order) are never applied apart.

Each user's bridge signs in under its own `new_device` name: a second sign-in under the same name
revokes the first one's token.

`server` is any function `(method, path, body, bearer) -> (status, dict)`; `http_server` makes the real one.
"""

import hashlib
import json
import os
import secrets
import subprocess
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
            "pairs": {}, "label_h": {}}  # newest label change pushed, per task|label and per task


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


def clashes(entity, a, b):
    if entity == "outside":
        return a["connector"] == b["connector"] and (a["outside_id"] == b["outside_id"] or a["task_id"] == b["task_id"])
    same = ("kind", "item_id") if entity == "pin" else ("source_item", "kind", "target_item", "target_ref")
    return all(a.get(k) == b.get(k) for k in same)


def save_file(path, state):
    """Replaces the state file as a whole: a kill leaves the old state or the new one, never part of one."""
    temporary = f"{path}.tmp"
    with open(temporary, "w", encoding="utf-8") as out:
        json.dump(state, out)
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


def to_changes(state, lines):
    """Upstream change lines as one change set."""
    cells, orders, tombs = [], [], []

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

    def history(line, field, old, new):
        """One History row, only for what the change itself says."""
        sync_id = hashlib.sha256(f"{line['id']}|{field}".encode()).hexdigest()[:32]
        row = {"present": None, "task_id": line["entity_id"], "at": line["at"], "field": field,
               "old_value": old, "new_value": new, "actor": "upstream", "old_raw": "", "new_raw": ""}
        for c, v in row.items():
            cells.append({"t": "task_change", "r": sync_id, "c": c, "v": v, **stamp(line)})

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
            if t == "task":
                history(line, "restored" if line.get("revive") else "created", "", line["new"]["title"])
        elif op == "set" and line["field"] == "label_ids":
            old, new = set(line["old"] or []), set(line["new"])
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
            if t == "task" and line["field"] == "title":
                history(line, "title", line["old"], line["new"])
        elif op in ("archive", "restore"):
            field = "archived_at" if t == "task" else "archived"
            # `at` of the line is when it was recorded, which is not always the task's archive time.
            value = (line.get("archived_at") or line["at"] if op == "archive" else None) if t == "task" else op == "archive"
            cell(t, r, field, value, line)
        elif op == "delete":
            tombs.append({"t": TABLE.get(t, t), "r": r, **stamp(line)})
    # A task delete drops its outside links on the server with no tombstone, and a lone edit to a missing row
    # is refused for good. So an edited link goes whole, its other cells at their old stamps: the server
    # then knows what the row belonged to and drops it with its task.
    sent = {(x["r"], x["c"]) for x in cells if x["t"] == "outside_link"}
    for r in {r for r, _ in sent}:
        for key, old in state["stamps"].items():
            entity, row, c = key.split("|")
            if entity == "outside" and row == r and (r, c) not in sent:
                cells.append({"t": "outside_link", "r": r, "c": c, **old})
    return {"vector": {}, "cells": cells, "orders": orders, "tombstones": tombs}


def to_lines(state, changes, export, unsent=frozenset()):
    """Server cells the bridge did not push, as change lines for upstream. `unsent` names the lists whose
    order is still waiting to go up: the server's order for them is about to be replaced."""
    here = {t: {row["id"]: row for row in export_rows(export, t)} for t in ENTITIES}
    lines, moved = [], {}  # moved: (order, project) -> a stamp that moved one of its rows
    born = {}  # task created by these lines -> its clock, which its labels must follow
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
                twins = [x for x in here[t].values() if clashes(t, x, row)]
                if any(x["id"] < r for x in twins):
                    continue  # the server keeps ours and will drop this one
                for x in twins:
                    now = {"h": max(newest["h"], int(time.time() * 1000) * 65536), "d": "clash", "n": newest["n"]}
                    line(now, t, x["id"], project_of(t, x, x["id"]), "delete")
                    del here[t][x["id"]]
            here[t][r] = row
            if t == "task":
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
            line(order, entity, order["r"], project, "order", field=field, old=[], new=order["ids"])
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
    return to_changes(state, lines) if lines else None


def removals(state, lines, refusals):
    """Tombstones for the blocking links upstream refused because they close a cycle."""
    refused = {x["id"] for x in refusals if "blocking cycle" in x["reason"]}
    d = own(state) + "cycle"
    tombs = []
    for line in lines:
        if line["id"] in refused and line["entity"] == "link" and line["op"] == "create":
            state["counters"][d] = state["counters"].get(d, 0) + 1
            tombs.append({"t": "item_link", "r": line["entity_id"], "h": int(time.time() * 1000) * 65536, "d": d,
                          "n": state["counters"][d]})
    return tombs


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
    """An order line for each lane that new tasks went into.

    Upstream records none for tasks that came in through `apply`, and without one the server makes up
    an order and sends it back.
    """
    lanes = {x["new"]["lane_id"] for x in lines if x["entity"] == "task" and x["op"] == "create"}
    newest = max((x["clock"] for x in lines), default="")
    return [{"clock": newest, "entity": "lane", "entity_id": lane, "op": "order", "field": "tasks",
             "new": [t["id"] for t in sorted(export["tasks"], key=lambda t: t["sort_order"]) if t["lane_id"] == lane]}
            for lane in sorted(lanes)]


def sync(upstream, server, state, save, crash=None):
    """One round. `save(state)` must be durable. `crash` names a point to fail at, for tests."""
    counts = {"pushed": 0, "applied": 0, "older": 0, "refused": 0, "refusals": []}

    # 1. Journal what upstream changed before any request, so a retry sends the same stamps.
    if state["pending"] is None:
        lines = [json.loads(x) for x in upstream.run("changes", "--since", str(state["seq"])).splitlines()]
        if lines:
            state["seq"] = lines[-1]["seq"]
            theirs = [x for x in lines if x["device"] not in state["ours"]]
            export = json.loads(upstream.run("export"))
            state["pending"] = to_changes(state, archive_times(theirs, export) + lane_orders(theirs, export))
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
        status, reply = server("POST", "/v1/sync",
                               {"protocol": PROTOCOL, "device": state["device"], "vector": state["vector"],
                                "changes": changes}, state["token"])
        if status != 200:
            raise RuntimeError(f"server {status}: {reply}")
        if crash == "after-push":
            raise SystemExit(3)
        counts["pushed"] += len(changes["cells"]) + len(changes["orders"]) + len(changes["tombstones"])

        inbox = collect(state["inbox"], reply["changes"])
        through = reply["changes"].get("through") or {}
        if reply["more"]:
            # Held, not applied, until the last page. Saved with the cursor that asks for the next one.
            state["inbox"], state["pending"] = inbox, rest
            state["vector"].update(through)
            save(state)
            continue

        lines = to_lines(state, {key: list(held.values()) for key, held in inbox.items()},
                         json.loads(upstream.run("export")),
                         {f"{o['t']}|{o['r']}" for o in (rest or nothing())["orders"]})
        summary = {"refusals": []}
        if lines:
            save(state)  # the made-up device ids must survive a crash, or their lines echo back
            summary = json.loads(upstream.run("apply", stdin="".join(json.dumps(x) + "\n" for x in lines)))
            for key in ("applied", "older", "refused"):
                counts[key] += summary[key]
            counts["refusals"] += summary["refusals"]
        if crash == "after-apply":
            raise SystemExit(3)

        # 2. Only now move the cursors. Revivals and refused links are queued in the same save.
        queued = revivals(state, json.loads(upstream.run("export"))) if state["deleted"] else None
        tombs = removals(state, lines, summary["refusals"])
        if tombs:
            queued = queued or nothing()
            queued["tombstones"] += tombs
        if rest and queued:
            queued = {key: rest[key] + queued[key] for key in ("cells", "orders", "tombstones")}
        state["pending"], state["inbox"] = queued or rest, None
        state["vector"].update(through)
        save(state)
        if state["pending"] is None:
            state["split"] = False
            save(state)
            return counts
