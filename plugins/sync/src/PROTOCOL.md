# OpenBoard sync protocol

Protocol 7 runs over iroh and the HTTP binding. All participating devices and servers must use the same protocol.

The code: change capture and merge are in `apply.rs`, `changes.rs` and `mod.rs`; the conversation (what each side
says and checks) is in `exchange.rs`; the iroh transport, pairing and unpair are in `net.rs` (feature `sync-net`).

## 1. The change model

Sync is off until `enable`. Once on, triggers record one **cell** per (table, row, column) in `obsync_cell`. A change
set is JSON that carries cells between stores; a transport only moves it. The three agent claim fields are
stamped together, including unchanged fields, so a merged claim keeps its agent, session and key together.

| Term | Meaning |
| --- | --- |
| device | An opaque string naming one store's writer. On iroh it is the endpoint's public key as 64 lowercase hex characters. |
| counter | A number per device that goes up by one for each cell or tombstone it writes. |
| HLC | A hybrid logical clock, `unix milliseconds * 65536 + logical`. A new write gets `max(last HLC + 1, now * 65536)`, so a write is always later than anything this store has seen. |
| stamp | `(HLC, device)`. Stamps compare as a pair, HLC first, then device as text, so there is never a tie. |
| cell | One column of one row, with its value and the stamp of its last write. A `present` pseudo cell per row marks the row's incarnation. |
| order cell | `sort_order` of tasks and lanes is not a per-row cell. One cell per lane holds its task ids in order (`lane_tasks`), one per project its lane ids (`project_lanes`). Like any cell it is stamped when the edit happens, not when it is next sent; its ids are read from the live rows when a change set is made. |
| tombstone | The stamp of a delete, per row. |
| vector | Original writer counters for conflict context, plus `@openboard-relay:<device>:<epoch>` counters recording the received prefix of each store's forwarding sequence. |

Change set (all fields required; a value `v` is JSON null, number or string; `present` cells carry null):

```json
{ "vector": {"<device>": 12, "@openboard-relay:<sender>:<epoch>": 40},
  "through": {"@openboard-relay:<sender>:<epoch>": 20},
  "cells": [{"t": "task", "r": "<row id; composite keys joined by |>", "c": "title", "v": "x",
             "h": 123, "d": "<device>", "n": 7, "seen": {"<device>": 4}}],
  "orders": [{"t": "lane_tasks" | "project_lanes", "r": "<lane or project id>", "ids": ["..."],
              "h": 123, "d": "<device>", "n": 8}],
  "tombstones": [{"t": "task", "r": "<row id>", "h": 123, "d": "<device>", "n": 9}] }
```

`h` is the HLC, `d` the device, `n` the counter. `vector` is the sender's vector. `through` records the prefix of
the sender's forwarding sequence included in this page; supplemental row or order cells may come from after it.
The optional per-cell `seen` map records which earlier stamps of that same cell the writer had incorporated. It
distinguishes a sequential text edit from a concurrent one without treating unrelated device counters as proof.

Each store numbers its locally held cell and tombstone updates in a forwarding sequence, including updates it received
from others. `changes_since(vector)` sends its current entries after the recipient's forwarding counter for this store.
The original stamps still decide conflicts. When an old store upgrades, its existing entries are given forwarding
numbers and its cached HTTP vector is cleared, allowing the data to be forwarded even if its origin is offline.
Values are read from live rows. `apply(change set)` merges it and returns a summary JSON (`cells_applied`, `cells_lost`, `rows_inserted`,
`rows_deleted`, `tombstones`, `skipped`, `orphans_removed`, `renumbered`, `rescued`, `conflicts`, `clashes`,
`failed`). Applying is one SQLite transaction.

Merge rules, in short (each has a test named `ruleN_...` in `tests.rs`):

1. Per cell, the higher stamp wins. A claim's agent, session and key share a stamp and travel together.
2. An order cell wins whole; ids it does not name go last.
3. A row re-created after a delete beats the tombstone.
4. A delete beats edits to the row, and cascades are captured. A row that a cascade removes while a change set is
   applied gets a tombstone dated just after its `present` cell, so a later edit of it is skipped, not refused, and
   a re-stamped (rescued) row still beats it.
5. A task edited after its lane was deleted is rescued to Backlog. Logged time, like labels, links and pins, does not
   by itself rescue a task of a deleted project.
6. A unique clash (pins, links) keeps the lower id.
7. A project's next task number is the larger of the two.
8. Two tasks with one number: the later-created one is renumbered, by the device that created it.
9. A task's status follows its lane.
10. A title or notes value that loses is kept in the task's History.
11. History rows sync, including edits and deletes.
12. Two labels of one name (ASCII case ignored) in a project become one when a change set brings or renames one:
    the lower id stays, the other's assignments move to it, and a later assignment of the old id follows. A page that
    carries any label cell carries every pending label cell and label delete, so a swap of names is not seen halfway.
13. A change set that closes a loop of blocking links loses the loop's highest link id. Nothing is sent
    again: a client that refuses a loop itself must hold on to the refused link until the loop is broken.

14. Two projects with one key: the later-created one gets the next free key (`WEB`, then `WEB2`), by whichever
    device applies the change set that brings them together.
15. A change set that makes tasks parents of each other clears the oldest parent in the loop, with a History note.
16. A running timer (a time entry with no end) stays on its device: it gets no cells until it stops, when the whole row
    is stamped. A task that arrives done or archived stops the timer running on it.

Applying also refuses, with "The other PC has a newer OpenBoard ... Update OpenBoard on this PC.", a change set naming
a table, column or order this version does not know. The synced tables and columns are therefore tied to the protocol
number: a test (`synced_schema_is_pinned_to_the_protocol`) fails when they change, as a reminder to bump `PROTOCOL`.

## 2. Protocol 7 over iroh

One iroh endpoint per store, keyed by a secret key kept in the OS credential store. Two ALPNs:

| ALPN | Who may connect | Purpose |
| --- | --- | --- |
| `openboard/pair/1` | anyone | Pairing. One bounded request and reply. |
| `openboard/sync/1` | only keys in `obsync_peer` | Sync sessions and unpair notices. Others are refused after the QUIC handshake, before any stream is read (close code 403, reason `not paired`). |

### Frames

Every message on a stream is a frame: a 4-byte big-endian length, then that many bytes of UTF-8 JSON.

| Limit | Value |
| --- | --- |
| `MAX_MESSAGE` (sync frames) | 512 MiB. A frame over it is refused on read; the sender refuses to write one. |
| `MAX_PAIR_MESSAGE` (pair frames) | 4 KiB |

The reader allocates as bytes arrive, not from the length alone. A change set is one frame, so a store whose changes
exceed `MAX_MESSAGE` cannot sync (a known shortcut; see the paging question in part 4).

### Session

One bidirectional stream. The dialing side opens it; both sides then behave the same, so each can send before the
other has finished reading.

1. Each side sends `{"protocol": 7, "vector": {...}}` (Hello) with its vector.
2. Each side reads the other's first frame and checks it (below). On failure the session ends with an error.
3. Each side sends the change set for the other's vector, and reads the other's change set, at the same time
   (otherwise two large sets could fill each other's stream windows and both wait).
4. Each side applies what it got. Bad rows land in the summary's `failed` list; they do not end the session.
5. Each side sends `{"vector": {...}}` (Done) with its vector after applying, and reads the other's.
6. The dialer finishes its send side; the acceptor finishes and closes the connection (code 0, reason `done`).

The first frame is checked in this order, with these user-facing texts:

| Check | Text |
| --- | --- |
| `{"unpair": true}` | `The other device has unpaired this one.` |
| `protocol` missing or not 7 | `The other device speaks sync protocol {theirs}, this one speaks 7. Update OpenBoard on both PCs.` |
| not JSON of the expected shape | `The other device sent something this version does not understand: {reason}` |

Timeouts: 20 s to connect, 30 minutes for a whole session (a vanished peer ends sooner by the connection's idle
timeout). A failed peer is retried with backoff (`5 s << failures`, up to 300 s).

### Unpair

To unpair, a device connects on `openboard/sync/1`, opens a stream, sends the single frame `{"unpair":true}`, finishes
the stream and waits up to 3 s for the other side to acknowledge (5 s to connect). It is best effort; the device
removes the peer locally either way. A device receiving it as the first frame removes the peer from its allowed keys
and from `obsync_peer`, and closes the connection (code 0, reason `unpaired`). A device that is not told finds out at
its next session: the first frame it reads or the connection refusal is the unpair/`not paired` outcome above.

### Pairing

Device A shows a code; device B enters it.

Pairing code: `ob1-` followed by 112 lowercase hex characters, which are, in order:

| Bytes | Hex chars | Content |
| --- | --- | --- |
| 32 | 64 | A's endpoint id (public key) |
| 16 | 32 | one-time secret, from the OS random source |
| 8 | 16 | expiry, unix seconds, big-endian |

A keeps each secret until it is used or expires. The lifetime is 10 minutes, once.

1. B checks the prefix, length and expiry (`That pairing code has expired. Ask for a new one.`), then dials A's id on
   `openboard/pair/1`. It retries once a second for up to 20 s, because A may not have published its address yet.
2. B sends one frame, a pair request: `{"secret": "<32 hex>", "name": "<B's device name>"}`.
3. A compares the secret in constant time with its unused, unexpired ones and uses it up. On no match it closes the
   connection (code 403, reason `refused`), and B shows `The other PC refused the code. It may be wrong, expired or
   already used.`
4. On a match A turns sync on if needed (or rebinds a copied store to its own device id), stores B as a peer, allows
   B's key, and replies with one frame, a pair reply: `{"name": "<A's device name>"}`.
5. B does the same on its side with A's reply, and closes the connection (code 0, reason `paired`).

Names from a peer are stripped of control characters and cut to 64 characters; an empty one becomes
`Unnamed device`. Each side waits up to 10 s for the other's frame.

### Version policy today

`PROTOCOL` is 7 (7 adds the `task_time_entry` table and `task.parent_id`; 6 adds the `outside_link` and `entity_change` tables, the latter keyed by a `sync_id` like `task_change`, and a clash on an outside item keeps the lower id like a pin; 3 added the agent claim fields; 4 renames `item_link.source_id` to `source_item` and adds `task.commit_id`, `task.commit_date` and `task_change.actor`, `old_raw`, `new_raw`. History's `device`, `clock`, `origin`, `outcome` and `reason` stay on each device). A different number is refused by both sides with the update message above. The wire format has no
other negotiation.

### Rust version

The workspace declares `rust-version = "1.91"`. `cargo +1.91 check --locked` passes for the default build, with `--features sync-net`, `--features sync-http-client`, and for the wasm build in
`web/core-wasm`. A newer compiler is not needed for any of them, so no feature has a higher minimum than the
workspace's.

## 3. What is not covered

Pairing proves a code, not an identity beyond the key it creates: whoever holds a paired key may read and write the
whole store. There is no per-board access and no revocation other than unpair. Change sets travel under QUIC's TLS and are
not encrypted by OpenBoard beyond that.

Not synced, on purpose: a project's repository path (`project_repository`), attachments, the change feed and connector state
(`attachment`, `change_feed`, `field_clock`, `device`, `connector_state`). They belong to one PC. Rows that
sync writes bypass the change feed, so a connector on this PC does not see an edit that arrived by sync.

## 4. An HTTP binding (server and client logic built in W2a; the WebSocket and the network parts proposed)

**Built (feature `sync-http`, `sync/http.rs`):** 4.2 to 4.4, 4.6 to 4.8, with `handle` for the server and `client_sync`
for the client, neither with network code. **Built (W2b):** the desktop client (4.2 note). **W3 in progress:**
`openboard serve` exposes the HTTP handler, authenticated WebSocket notices and optional static files on loopback;
the optional `serve-iroh` feature and `--iroh` add paired desktop peers.
Lines marked *Built:* record what W2a settled that the proposal left open. The reason: a browser cannot speak iroh, so a web client needs
a transport it can use, and an always-on peer (a small server holding a copy of the board) needs one that proxies and
firewalls pass. The conversation from `exchange.rs` is reused; only the transport changes.

### 4.1 Shape

Base path `/v1`. All bodies are UTF-8 JSON. The server is an ordinary OpenBoard store in sync mode; to the merge it
is one more device. A client calls it; the server never calls a client.

### 4.2 Claiming the server, signing in, and tokens

*Decided (2026-12-11).* One person owns a server. A setup secret claims it once; after that every new device, browser
or PC, signs in with a time-based one-time code (TOTP, RFC 6238), the same codes an authenticator app shows.

**Setup secret (once per server).** The person running the server sets it, ideally a password-manager value:
`OPENBOARD_SETUP_SECRET` for `openboard serve` (with none set, it generates one on first start and prints it once),
the config file for `sync.php` (outside the web root), `wrangler secret put OPENBOARD_SETUP_SECRET` for Cloudflare. At
least 20 characters. The server keeps only a hash and compares in constant time. Until the server is claimed, nothing
but `POST /v1/claim` is answered.

`POST /v1/claim` with `{"secret": "<setup secret>", "name": "<device name>", "device": "<device id>", "kind": "<optional>"}`, reply `200`:

```json
{ "token": "<opaque>", "name": "<server's name>", "device": "<server's device id>",
  "totp": "otpauth://totp/OpenBoard:<server name>?secret=<base32>&issuer=OpenBoard&algorithm=SHA1&digits=6&period=30" }
```

The server is then claimed: the setup secret no longer works (`403 refused`). The claiming PC keeps the TOTP seed in
the OS credential store and can show the current code and the `otpauth://` URI as a QR code, so the person can also add
it to any authenticator app.

**Signing in a new device.** `POST /v1/login` with `{"code": "123456", "name": "<device name>", "device": "<device id>", "kind": "<optional>"}`.
The browser web app is served by the server, so it needs no address; a PC enters the server's URL and a code.

- Codes: 6 digits, SHA-1, 30-second steps (what authenticator apps support), the current step and one either side.
- A code that signed in once is refused for the rest of its window, so a seen code cannot be replayed.
- Throttle (the server has one owner, so it is server-wide): after 5 wrong codes, `429 locked` for 15 minutes; each
  further lockout doubles, up to 24 hours. A right code resets the count.
- Reply `200` as for claim, without `totp`. A wrong code is `403 refused`.
- *Built:* "refused for the rest of its window" is kept as the last accepted step: a code is taken only for a step
  later than the last one that signed in (the RFC 6238 advice), and rotating resets it. A wrong setup secret on
  `/v1/claim` counts toward the same lockout. A second sign-in by the same device id replaces its token. `now` comes
  from the caller, so a server in a CGI or a Worker needs no clock of its own.

**Tokens.** 32 random bytes, base64url, returned once. The server stores a hash, the device id and name, and when it
was last used. Every other call sends `Authorization: Bearer <token>`; an unknown token is `401 unauthorized`.

**Devices.** With a token: `GET /v1/devices` lists `{device, name, last_seen, kind}`; `DELETE /v1/devices/<device>` signs one
out (its next call gets `401 unpaired`). A token stops working 90 days after it was issued (`401 expired`, "Your sign-in has expired. Sign in again."); the device signs in again with a code and gets a new one. `POST /v1/totp/rotate` issues a new seed (returned as `totp`) and invalidates
the old one, for when a phone or code was lost; devices already signed in keep their tokens.

`kind` is optional at sign-in: `desktop`, `web`, `android` or `upstream-bridge` (any string is kept), `null` for a device
that sent none.

*Built:* `GET /v1/devices` replies `{"devices": [{device, name, last_seen, kind}]}` (`last_seen` is unix seconds, the
caller's clock); `DELETE /v1/devices/<id>` replies `{}`, or `404 not_found` for a device that is not signed in. A
signed-out token is kept, marked, so its next call is `401 unpaired` rather than `unauthorized`. An unknown
address or method is `404 not_found`.

**Seed storage.** The server must keep the seed itself to check codes; it lives in the store, outside the web root.
Anyone who can read the server's store can already read the board, so this adds no new exposure.

*Built (W2b, feature `sync-http-client`, `sync/client.rs`):* the desktop keeps one server per store. The address is in
`obsync_setting`; the token, and on the PC that claimed it (or rotated the seed) the `otpauth://` link, are in the OS
credential store like the iroh key (a key file elsewhere), never in the SQLite store. The client takes `https://`
addresses, and `http://` only for this PC (`localhost`, `127.0.0.1`, `[::1]`). `sync server forget` calls
`DELETE /v1/devices/<own device>` (best effort) and drops the token and seed. The background service syncs with the
server on the same schedule as iroh peers (after a local change, every 60 s, backoff when unreachable).

### 4.3 Sync

`POST /v1/sync`

```json
{ "protocol": 7, "device": "<client device id>", "vector": {"<device>": 12}, "changes": { ...change set... } }
```

reply:

```json
{ "protocol": 7, "vector": {"<device>": 15}, "changes": { ...change set... } }
```

The server (1) checks `protocol` and that `device` is the token's device, (2) computes
`changes_since(request vector)`, (3) applies `changes`, (4) replies with the changes from (2) and its vector after
(3). The client then applies the reply. One round trip replaces iroh's Hello, changes and Done frames: the request
carries the client's Hello and changes, the reply the server's changes and Done. The reply's `vector` plays the part of
Done.

*Decided (2026-12-11):* the server computes its reply before it applies, the same order as the iroh session (each side
computes its changes from the other's Hello before applying anything), so the merge behaves as it does over iroh and
the server never echoes the client's own changes back. The exchange is two steps in sequence, not two streams at once,
so no deadlock handling is needed.

Retrying a request after a lost reply should be safe, since applying a cell with an equal or older stamp changes
nothing. *Built and tested* (`a_retry_after_a_lost_reply_changes_nothing`). *Built:* the request carries no `more`;
the reply's `more` says the server cut its changes, and the client keeps its own cut to itself. The client sends
`changes_since(the server's last vector)` (the vector of the previous reply, kept per server URL), a page at a
time, and loops until neither its page nor the reply was cut. A `device` that is not the token's is `400`.
The reply's `vector` is the server's full vector after applying, not the page's; the request's `vector` is the
client's real one, which is what `apply` needs to tell a conflict from an edit made on top of another.

### 4.4 Paging

A change set is one request body, so the iroh limit applies in a smaller form (a proxy may cap bodies at a few
MiB). Paging would add `"more": true` in a reply and have the client post again with its updated vector.

The hard part is the shortcut already noted in `write_frame`: `apply` **removes an orphan** (a child row whose parent
the receiver never saw) **but keeps its stamp**, so the next `changes_since` will not resend it. Any cut must keep
parents with children, and the vector must not claim counters the page did not carry. Two ways, for review:

- (a) Cut by `(device, counter)` ascending, per device, and rely on creation order (assumed: a parent's `present` cell has a
  lower counter than its children on the same device). This does not cover a child made on one device whose parent
  came from another.
- (b) Change `apply` so an orphan's stamp is not kept, so a later page can bring the parent and the child again.
  This changes core behaviour and needs its own tests.

*Protocol 2:* pages follow the sender's own forwarding sequence. A page receipt advances only after the whole
page applies. Changes that cannot be built or safely resolved cause the transaction to fail, so a later item cannot
hide them. A page can include supplemental cells for a new row, its parents and its current order; those extras do
not advance the forwarding receipt. Cells in the same row with the same original stamp travel together; supplemental
group members do not advance the receipt. Unrelated rows can share a backfill stamp without forming one giant page. The limit counts
items, but both client requests and server responses shrink their pages to fit 8 MiB. A single change or indivisible
group that cannot fit is rejected with `413`; neither side silently advances past it.

The old origin-counter vector could not distinguish observing a later change from receiving every earlier change.
A forwarding counter is owned by the store that emits the page, not by the original writer; every accepted metadata
change gets a new local forwarding number. This also lets an upgraded relay send its retained data while its original
writer is offline. Opening a pre-protocol-2 store builds this sequence from the retained cells and tombstones and clears
its cached HTTP server vector. No migration can reconstruct an update that no surviving peer still has.
If forwarding metadata or a capture trigger is missing, reopening rebuilds the sequence under a new epoch so peers
request it again; old conflict ancestry is discarded because it can no longer be trusted.

### 4.5 WebSocket as a notice only

`GET /v1/changed` upgrades to a WebSocket. The server sends a text message `{"changed": true}` when its store has
changes the client may not have; carrying no data, so nothing needs authorising per message. On receipt the client
calls `POST /v1/sync`. Browsers cannot set headers on a WebSocket, so the token travels as a one-time ticket:
`POST /v1/ticket` (bearer token) returns `{"ticket": "<opaque>"}`, valid for 60 seconds and one use, passed as
`?ticket=`. The server sends an initial notice after sampling its clock to close the connection race, and checks
revocation while the socket is open. Without the WebSocket a client polls (for example every 60 s, as the desktop service does).

### 4.6 Signing out

`DELETE /v1/devices/<own device>` with the bearer token signs the caller out; any signed-in device can sign out another
the same way (4.2). A signed-out device's next request gets `401` with `{"error": {"code": "unpaired", ...}}`, which a
client shows as `The other device has unpaired this one.`

### 4.7 Errors

Non-2xx replies carry `{"error": {"code": "<short word>", "message": "<user-facing text>"}}`. The messages are the
existing ones from `exchange.rs` and `apply.rs`.

| Status | code | When |
| --- | --- | --- |
| 400 | `bad_request` | The body is not understood, or a change set is not valid. |
| 401 | `unauthorized` / `unpaired` | Unknown token / the server removed this device. |
| 403 | `refused` | Wrong setup secret or sign-in code, or the server is already claimed. |
| 409 | `protocol` | `protocol` differs from the server's; the reply includes the server's number. The text is the update message. |
| 413 | `too_large` | Body over the server's limit. |
| 429 | `locked` | Too many wrong sign-in codes; the reply says until when. |
| 5xx | `server` | The server could not read or write its store. Retry with the same backoff as iroh. |

### 4.8 Versioning

The path carries the HTTP binding's version (`/v1`); the body's `protocol` is the sync protocol number, the same one
as `exchange::PROTOCOL` and the same rule as today: both sides must match. A change that alters the synced tables or
columns bumps `protocol`; a change to the HTTP shape alone bumps the path.
