# Taking upstream changes

**Baseline:** `core/` is synced to upstream `igorsyrbu/openboard` at `24ebdf1` (2027-01-01). Update this line in every intake.

`git merge-base` is not the baseline: intakes are single commits, not merges. Upstream is read-only: fetch only.

## Method
1. `git fetch upstream`, branch from `origin/main`.
2. Three-way merge each changed file: base = the baseline above, theirs = the new upstream commit, ours = `HEAD`.
   Run `git merge-file` on the committed versions (`git show REV:file`), not the working tree: on Windows its
   CRLF endings turn each file into one large conflict.
3. Copy new upstream files in whole.
4. In `AGENTS.md`, take only upstream's changes above the "built-in guide" marker (the app compiles that part in).

## Left out on purpose
- `core/src/ffi.rs`: replaced by `ffi_windows.rs`. Expect a modify/delete each time.
- `core/src/bin/openboard_thin.rs` and its `[[bin]]`: it calls `ob_cli_run` in upstream's `ffi.rs`.
- `save_project_labels` in `store.rs`: only upstream's `ffi.rs` calls it.
- Mac, Linux, site, CI and upstream's Windows app.

## Check after merging
- Fork edits in upstream files are marked `// openboard-win:`. `core/Cargo.toml` differs (browser build,
  `keyring` 4.2) without markers: compare it by hand.
- A new table must be synced or listed in `NOT_SYNCED` (`plugins/sync/src/tests.rs`).
- `MIGRATIONS` in `db.rs` stays upstream's list, in upstream's order.
- A new export `VERSION` in `transfer.rs`: fork tests assert the number.
- Run: `windows\tools\test-windows.ps1`, `cargo clippy --all-targets -- -D warnings` in `core/`,
  `cargo test --features sync-http-client` in `plugins/sync/`, and the wasm build of `web/core-wasm`.
