# Repo rules

These instructions apply throughout the `openboard` repository.

## Model preferences

- Use Opus for planning and auditing.
- Use Sonnet for implementation and tests.
- Apply these preferences when the client supports model selection or
  subagent routing. Otherwise, continue with the active model.
- Use ponytail for agents and subagents alike

## Building a Windows port of Openboard

We are building a port of the Openboard app for the Windows Platform

1. It is not a clone of the Mac app.
2. We follow Windows platform guideance and do not try to port in Mac specific features.
3. The Mac app's code lives in `mac-reference/` and is reference only: read it, but never edit, build or fix
   it. The maintainer works on Windows only. The shared Rust core stays in `core/`.

## Android app and connectors

The repo also holds an Android app and the connectors that sync with the upstream apps. They are not part of the Windows port.

1. The Android app lives in `android/`, and the connectors for syncing with upstream apps live in `connectors/`. Do not mix their code into `windows/`.
2. The same rules apply there: follow the platform's own guidance (Android, not Windows or Mac), and keep `mac-reference/` reference only.
3. Both use the shared Rust core in `core/` and the sync plugin in `plugins/sync/`. A new core capability goes in a new fork-owned file. Edit an upstream-owned core file only for a one-line `mod` or `cfg` change, and keep that change additive so upstream merges stay easy.
4. The plan is in the git-ignored `docs/OpenBoard-Android-and-Unified-Sync-Plan.md`. Do not link it from tracked files.

## Upstream repo

- Upstream is `https://github.com/igorsyrbu/openboard` (git remote `upstream`, push URL disabled).
- Never push to it, and never open a PR, issue or comment against it, unless the maintainer says so in that message.
- Fetching from it and taking its changes selectively is fine. Keep core changes additive so they stay compatible.
