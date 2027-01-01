"""Writes fixture data with an `openboard` command and checks it against schema.json."""

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).parent


def main(openboard, out):
    openboard, out = Path(openboard).resolve(), Path(out)
    schema = json.loads((HERE / "schema.json").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory() as folder:
        store = Path(folder) / "OpenBoard.sqlite"
        store.touch()  # the command refuses a store that does not exist
        env = {k: v for k, v in os.environ.items() if not k.startswith("OPENBOARD")}

        def run(*args, stdin=None):
            done = subprocess.run(
                [str(openboard), "--store", str(store), *args],
                input=stdin, capture_output=True, encoding="utf-8", env=env,
            )
            if done.returncode:
                sys.exit(f"openboard {' '.join(args)}: {done.stderr}")
            return done.stdout

        run("project-add", "Fixture", "--key", "FIX")
        run("lane-add", "FIX", "Review", "--status", "doing")
        run("label-add", "FIX", "Docs", "--color", "blue")
        run("module-add", "FIX", "Launch", "--description", "First release")
        run("add", "FIX", "Write the guide", "--notes", "Unicode: é ✓ 漢", "--priority", "high",
            "--type", "feature", "--due", "2030-01-31", "--label", "Docs", "--module", "Launch")
        run("add", "FIX", "Publish it")
        run("add", "FIX", "Old idea")
        run("add", "FIX", "Mistake")
        run("edit", "FIX-2", "--parent", "FIX-1")
        run("time-log", "FIX-1", "1h30m", "--note", "Drafting")
        run("time-start", "FIX-1")  # exported with no end
        run("link", "FIX-1", "blocks", "FIX-2")
        run("link", "FIX-1", "evidence", "https://example.com/proof")
        run("connect", "FIX-2", "fixture", "outside-1", "--url", "https://example.com/1")
        run("edit", "FIX-1", "--title", "Write the user guide")
        run("move", "FIX-1", "Review")
        run("done", "FIX-2")
        run("archive", "FIX-3")
        run("restore", "FIX-3")
        run("archive", "FIX-3")
        run("delete", "FIX-4", "--yes")

        # No command makes cycles or pins, so they arrive as another device's changes.
        export = json.loads(run("export"))
        project = export["projects"][-1]["id"]
        task = next(t["id"] for t in export["tasks"] if t["number"] == 1)
        device, wall = "00000000000000f1", export["exported_at"]
        rows = [
            ("cycle", {"id": "fixture-cycle", "project_id": project, "name": "Sprint 1",
                       "start_date": "2030-01-01", "end_date": "2030-01-14", "sort_order": 0}),
            ("pin", {"id": "fixture-pin", "project_id": project, "kind": "task",
                     "item_id": task, "sort_order": 0}),
        ]
        lines = [
            {"id": f"{device}:{n}", "clock": f"{wall:013}-{n:04x}-{device}", "at": wall,
             "device": device, "actor": "fixture", "entity": entity, "entity_id": row["id"],
             "project_id": project, "op": "create", "new": row}
            for n, (entity, row) in enumerate(rows, 1)
        ]
        summary = json.loads(run("apply", stdin="".join(json.dumps(line) + "\n" for line in lines)))
        if summary["applied"] != len(lines):
            sys.exit(f"apply: {summary}")

        exported = run("export")
        changes = run("changes")

    check(schema, json.loads(exported), [json.loads(line) for line in changes.splitlines()])
    out.mkdir(parents=True, exist_ok=True)
    (out / f"export-{schema['export_version']}.json").write_text(exported, encoding="utf-8", newline="\n")
    (out / "changes.jsonl").write_text(changes, encoding="utf-8", newline="\n")


def check(schema, export, changes):
    """Fails on a field the schema does not list, and on a kind of item the fixtures miss."""
    problems = []

    def only(found, allowed, where):
        if extra := set(found) - set(allowed):
            problems.append(f"{where}: unlisted {sorted(extra)}")

    if export["version"] != schema["export_version"]:
        problems.append(f"export version {export['version']}")
    only(export, schema["export_keys"], "export")
    local = schema["not_carried"]["task_fields"]
    for name, entity in schema["entities"].items():
        rows = export.get(entity["export"], [])
        if not rows:
            problems.append(f"no {name} in the export")
        for row in rows:
            only(row, entity["fields"] + (local if name == "task" else []), name)
    line = schema["change_line"]
    for change in changes:
        only(change, line["always"] + line["sometimes"], "change line")
        only([change["op"]], line["ops"], "op")
        entity = schema["entities"].get(change["entity"])
        if not entity:
            problems.append(f"unlisted entity {change['entity']}")
            continue
        if change["op"] == "create":
            only(change["new"], entity["fields"], f"{change['entity']} create")
        elif change["op"] == "set":
            only([change["field"]], entity["fields"], f"{change['entity']} set")
        elif change["op"] == "order":
            only([change["field"]], line["order_fields"].get(change["entity"], []), "order")
    if problems:
        sys.exit("\n".join(sorted(set(problems))))


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("usage: fixtures.py PATH-TO-OPENBOARD OUT-DIR")
    main(*sys.argv[1:])
