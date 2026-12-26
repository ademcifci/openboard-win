# OpenBoard upstream sync connector

Unofficial. Will let the unchanged [OpenBoard](https://github.com/igorsyrbu/openboard) apps for
macOS, Windows and Linux sync with a self-hosted OpenBoard HTTP sync server.

**There is no installable connector yet.** This folder holds the baseline it is built against, and in
[`spike/`](spike/) a throwaway Python bridge that tries out the design. Each `spike/test_*.py` takes a
sync server's `openboard` command and the upstream one, and uses only new temporary stores.

[`connector/`](connector/) is the Rust version, so far one sync round with no sign-in or packaging.
Set `BRIDGE_BIN` to its binary, built with `--features test-hooks`, to run the same suites against it.

It trusts the system's certificates, or the one given with `--ca`. A server certificate that is itself
marked as a certificate authority (what plain `openssl req -x509` makes) is refused: use a certificate
signed by an authority, such as one from Let's Encrypt.

## Pinned baseline

- Upstream `02d10afa3a9b5ac0af4683f3002d7e167facbb81` (2026-12-24)
- Connector contract 1 (`CONNECTORS.md`), export format 15

## Where upstream runs connectors

| App | Setup | Scheduled runs |
| --- | --- | --- |
| macOS | Settings › Connectors | While the app is open |
| Windows | `openboard connector …` | Only under `openboard connector serve` |
| Linux | `openboard connector add`, then global settings in the app (project settings by CLI) | Only under `openboard connector serve` |

## Data

[`schema.json`](schema.json) lists the fields and change lines the connector will carry, and what it
leaves out. In short:

- Carried: projects, lanes, labels, cycles, modules, tasks, pins, item links, outside links.
- Not carried: claims, History, attachments (not in upstream's change feed, so neither the files nor
  their metadata), connector settings, secrets and state, anything about local folders.
- A task's `status` follows its lane. `sort_order` of projects, lanes, tasks and pins travels as
  `order` lines.

## Fixtures

`python fixtures.py PATH-TO-OPENBOARD OUT-DIR` drives an `openboard` command on a new temporary
store, writes `export-15.json` and `changes.jsonl`, and fails if either has a field `schema.json`
does not list. It never opens an existing store. CI runs it against the pinned upstream command on
Windows, macOS and Linux.
