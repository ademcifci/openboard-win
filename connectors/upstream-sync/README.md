# OpenBoard upstream sync connector

Unofficial. Will let the unchanged [OpenBoard](https://github.com/igorsyrbu/openboard) apps for
macOS, Windows and Linux sync with a self-hosted OpenBoard HTTP sync server.

**There is no published release yet.** The "Package upstream sync connector" workflow builds the zip;
[`connector/README.md`](connector/README.md) is what goes in it. [`connector/`](connector/) is the connector, in Rust;
[`spike/`](spike/) holds its tests (named for the Python bridge they first drove, since removed). Each
`spike/test_*.py` takes a sync server's `openboard` command and the upstream one, and uses only new
temporary stores. Set `BRIDGE_BIN` to the Rust binary, built with `--features test-hooks`.
`test_host.py` installs it into upstream's connector host.

Before pushing, run what CI runs: `ci-suites.sh rust` from the repo root. `UPSTREAM` points it at your upstream command and `LOGS` at a log folder.

**Two boards that both hold data** are merged only when you say so: on first contact it asks **Merge**
or **Not Now**, and Merge saves a copy of this computer's board first. A **Merge Boards** button stays.
Two projects with the same key: the server gives the later one the next free key. Against a server that
does not, the two sides end up with different keys and the status says which, until one is renamed.

To build a zip for this system only: `cargo build --release` in `connector/`, then
`python package.py OUT-DIR windows=connector/target/release/openboard-http-sync.exe` (or `macos=`,
`linux=`). Install and use it as [`connector/README.md`](connector/README.md) says.

It trusts the system's certificates, or the one given with `--ca`. A server certificate that is itself
marked as a certificate authority (what plain `openssl req -x509` makes) is refused: use a certificate
signed by an authority, such as one from Let's Encrypt.

## Pinned baseline

- Upstream v0.3.0, `fb83880d1002b02a1ecb7f50915499e000391b03`
- Connector contract 1 (`CONNECTORS.md`), export format 17, server sync protocol 7

## Where upstream runs connectors

| App | Setup | Scheduled runs |
| --- | --- | --- |
| macOS | Settings › Connectors | While the app is open |
| Windows | Settings › Connectors, or `openboard connector …` | While the app is open, or under `openboard connector serve` |
| Linux | `openboard connector add`, then global settings in the app (project settings by CLI) | Only under `openboard connector serve` |

## Data

[`schema.json`](schema.json) lists the fields and change lines the connector will carry, and what it
leaves out. In short:

- Carried: projects, lanes, labels, cycles, modules, tasks and their parents, logged time, pins, item links,
  outside links. A running timer stays on its computer until it stops.
- Not carried: claims, History, attachments (not in upstream's change feed, so neither the files nor
  their metadata), connector settings, secrets and state, anything about local folders.
- A task's `status` follows its lane. `sort_order` of projects, lanes, tasks and pins travels as
  `order` lines.

**A restored backup**, on either side, is noticed: everything is compared again and the status says so.
What a connected computer had is sent to a restored server again, as the apps do, so restoring the server
alone does not undo a change that computer holds.

## Fixtures

`python fixtures.py PATH-TO-OPENBOARD OUT-DIR` drives an `openboard` command on a new temporary
store, writes `export-17.json` and `changes.jsonl`, and fails if either has a field `schema.json`
does not list. It never opens an existing store. CI runs it against the pinned upstream command on
Windows, macOS and Linux.
