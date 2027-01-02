# Server Sync for OpenBoard

Unofficial. A connector that syncs the [OpenBoard](https://github.com/igorsyrbu/openboard) apps for
macOS, Windows and Linux with your own OpenBoard HTTP sync server.

You need OpenBoard 0.3.0 (export format 17), the one tested. An older or newer format is refused. Your
sync server must speak sync protocol 7.

You also need a sync server reachable over `https://`, and its authenticator code.

| System | Program in this folder |
| --- | --- |
| macOS 15 or later, Apple Silicon or Intel | `bin/macos` |
| Linux x86_64 | `bin/linux` |
| Windows x64 (ARM64 runs it through emulation) | `bin/windows` |

## Check the download

Compare the zip's SHA-256 with the `.sha256` file beside it: `shasum -a 256 FILE` (macOS),
`sha256sum FILE` (Linux), `Get-FileHash FILE` (Windows). Then unzip it. You get a `server-sync` folder.

The programs are not signed by Apple or Microsoft.

## Before you start

Back up your board. Syncing changes it.

## macOS

1. Settings › Connectors › **Add Connector…**, choose the `server-sync` folder and add it.
2. Enter the **Server address** and the six-digit **Sign-in code**, then **Validate**.
3. Turn the connector on. It syncs while OpenBoard is open.

## Windows

In the app:

1. Settings › Connectors, put the `server-sync` folder's path in **Connector folder**, then **Review
   installation** and **Install or update**.
2. Open the **Server Sync** card, enter the **Server address** and the six-digit **Sign-in code**, save
   them and check the connector.
3. **Enable** it. It syncs while OpenBoard is open.

Or use PowerShell. Set `$openboard` to the command inside the
app's folder:

```powershell
$openboard = "C:\path\to\OpenBoard\bin\openboard.exe"
& $openboard connector add C:\path\to\server-sync --yes
& $openboard connector set server-sync server https://your.server/openboard
& $openboard connector set server-sync code 123456
& $openboard connector run server-sync --check
& $openboard connector enable server-sync
& $openboard connector serve
```

`connector serve` does the syncing, so leave that window open. To start it when you sign in, press
Win+R, enter `shell:startup`, and make a shortcut there to
`"C:\path\to\OpenBoard\bin\openboard.exe" connector serve`, set to run minimised.

## Linux

```bash
openboard connector add /path/to/server-sync --yes
openboard connector set server-sync server https://your.server/openboard
openboard connector set server-sync code 123456
openboard connector run server-sync --check
openboard connector enable server-sync
openboard connector serve
```

`connector serve` does the syncing, so keep it running, for example with a systemd user service.

## The first sync

If this computer and the server both hold data, nothing moves until you choose. **Merge** keeps both
and first saves a copy of this computer's board. **Not Now** leaves both alone; a **Merge Boards**
button stays (from a terminal: `openboard connector run server-sync --action merge`).

## Signing in again

A sign-in lasts 90 days. In the last 7 the status asks for a new code: set it, then Validate.

## What is not synced

A running timer (its time goes once it stops), attachments, agent claims, History, repository folders, and connector settings and secrets. Do not
run S3 Sync on the same board.

## Status, problems, removing

- `openboard connector show server-sync` and `openboard connector log server-sync`.
- A server certificate that is itself marked as a certificate authority is refused. Use one signed by
  an authority, such as Let's Encrypt.
- A restored backup, on either side, is noticed and everything is compared again. It is not an undo:
  a connected computer sends what it holds again.
- `openboard connector remove server-sync --yes` signs out and removes it. Your boards stay.
