# Contributing

Thanks for helping. OpenBoard is kept small on purpose: one person's projects, on their Windows PC, with
no accounts or servers. Changes that keep it lean are the easiest to take.

## Before you start

- **Bugs:** open an issue with what you did, what you expected, and what happened. A screenshot
  helps for anything you see.
- **Features:** open an issue first, so we can agree it fits before you write it.
- **Small fixes** (typos, wording, a broken link) can go straight to a pull request.

## Making a change

1. Build it: from `windows/`, run `.\build.ps1 -Run` (see [Build from source](README.md#build-from-source)).
2. Rules and data changes go in the Rust core (`core/`), each with a test: `cd core && cargo test`.
3. A new stored field needs a migration appended to `MIGRATIONS` in `core/src/db.rs`, so existing
   data keeps loading.
4. UI changes: build Release (`.\build.ps1`) and run `.\tools\test-vm.ps1` from `windows/`, then look at the
   result on screen in light and dark. It runs the UI tests in a Hyper-V VM, because they drive the real mouse
   and keyboard (see `windows/README.md`).
5. Every new action gets a menu item and a keyboard shortcut.

The Windows app follows Windows conventions and does not copy the Mac app's interface;
[windows/PARITY.md](windows/PARITY.md) says where the two differ. The original Mac code is kept in
[mac-reference/](mac-reference/README.md) for reading only: please don't send changes to it.

The second half of `AGENTS.md` (Working on OpenBoard's code) is the map of the code and its rules;
it's written for AI agents, and it's just as useful for people.

The tests use temporary stores and preferences; they never touch your real data.

## Pull requests

- One change per pull request, with a sentence on why.
- `cargo test` passes and `windows\build.ps1` builds without warnings (it treats warnings as errors).
- The release notes are written from pull request titles, so make yours read well as a line in a
  changelog: "Add due-date reminders", not "fix stuff".

By contributing you agree that your work is released under the [MIT license](LICENSE).
