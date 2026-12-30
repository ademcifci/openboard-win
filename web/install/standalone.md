# OpenBoard sync server

This runs your own sync server and its web app. You need a computer that stays on, and a name such as
`openboard.example.com` pointing at it if other devices are to reach it.

- `private/`: the server program. Keep it, your data and your backups away from `public/`.
- `public/`: the web app.

Check the zip against the `.sha256` file beside it: `sha256sum FILE` (Linux), `shasum -a 256 FILE`
(macOS), `Get-FileHash FILE` (Windows). The program is not signed by Apple or Microsoft.

The examples put the unzipped folder at `/opt/openboard` (Linux, macOS) or `C:\openboard` (Windows).
Make a `data` folder in it. Only the account that runs the server should be able to read `data`.

## 1. Start it

Linux and macOS (on macOS, first run `xattr -dr com.apple.quarantine /opt/openboard`):

```bash
cd /opt/openboard
mkdir -p data && chmod 700 data
chmod +x private/openboard
private/openboard --store data/openboard.sqlite serve --web-root public
```

Windows, in PowerShell:

```powershell
cd C:\openboard
mkdir data
icacls data /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" "${env:USERNAME}:(OI)(CI)F"
.\private\openboard.exe --store data\openboard.sqlite serve --web-root public
```

The first start prints a **setup secret**, once. Copy it. The server listens on
`http://127.0.0.1:8787`, on this computer only.

## 2. Set it up

On the server computer, open <http://127.0.0.1:8787>. Or do step 3 first and open your HTTPS address.

1. Enter a device name and the setup secret, then **Set up server**.
2. Add the key it shows to an authenticator app. It is shown once, and you need a code from it to sign
   in every other device.

Set the server up before you let other people reach it.

## 3. HTTPS for other devices

Put an HTTPS reverse proxy in front. [Caddy](https://caddyserver.com) gets a certificate by itself; this
is its whole `Caddyfile`:

```
openboard.example.com {
    reverse_proxy 127.0.0.1:8787
}
```

Another proxy must pass `X-Forwarded-For` (so wrong sign-in codes are counted per visitor) and, for live
updates, WebSocket upgrades.

## 4. Keep it running

Stop the copy from step 1 (Ctrl+C) first.

Linux, as `/etc/systemd/system/openboard.service`, with an `openboard` user that owns `data`
(`useradd -r openboard; chown openboard /opt/openboard/data /opt/openboard/data/*`). Then
`systemctl enable --now openboard`:

```ini
[Service]
User=openboard
ExecStart=/opt/openboard/private/openboard --store /opt/openboard/data/openboard.sqlite serve --web-root /opt/openboard/public
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

Windows, from an administrator PowerShell, starts it with the computer:

```powershell
$run = New-ScheduledTaskAction -Execute C:\openboard\private\openboard.exe -Argument "--store C:\openboard\data\openboard.sqlite serve --web-root C:\openboard\public"
$keep = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask "OpenBoard server" -Action $run -Settings $keep -Trigger (New-ScheduledTaskTrigger -AtStartup) -User SYSTEM
Start-ScheduledTask "OpenBoard server"
```

On macOS, run the same command from a `launchd` agent, or leave a terminal open.

## 5. Connect devices

Give each device the server's `https://` address and a current code from your authenticator. A sign-in
lasts 90 days; then it asks for a code again and nothing waiting is lost. The unmodified OpenBoard apps
connect through the separate Server Sync connector.

## Back up

The `backup` command is safe while the server runs:

```bash
private/openboard --store data/openboard.sqlite backup backups/openboard-2026-01-31.sqlite
```

Make the `backups` folder first, run this daily (cron or Task Scheduler), and copy the files off the
computer, encrypted: they hold your boards and the sign-in key. The web app's JSON export holds board
data only, and importing it merges rather than rolls back.

## Restore

1. Stop the server (`systemctl stop openboard`, or `Stop-ScheduledTask "OpenBoard server"`).
2. Move `openboard.sqlite`, `openboard.sqlite-wal` and `openboard.sqlite-shm` out of `data`, together.
3. `private/openboard --store BACKUP-FILE backup data/openboard.sqlite`. Do not copy the file by hand:
   this command makes devices compare everything again. On Linux, `chown openboard data/*` after.
4. Start the server. Devices send back what the backup had not got. Check the signed-in devices and
   rotate the sign-in key (both in Settings), since an old backup can bring old sign-ins back.

## Upgrade

1. Back up.
2. Stop the server.
3. Replace `private/` and `public/` with the new ones. Keep `data` and `backups`.
4. Start the server.

The server and every app must speak the same sync protocol. If they differ, the app says to update
both, and keeps its changes until you do.
