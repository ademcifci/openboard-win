# Shared-hosting adapter (work in progress)

`sync.php` forwards the HTTP sync protocol to a local OpenBoard executable. It does not hold a WebSocket open;
the browser polls every five seconds while the page is visible and also offers **Sync now**. Hidden pages catch up
when shown again. All clients and the server must speak the
same sync protocol version.

This has been exercised with PHP 8.2 and a temporary store on Windows. It has **not** been certified on a particular
hosting provider. Before relying on it, run `host-check.php` on the actual host and filesystem, verify the web
server's PHP environment and limits, and test recovery from a backup.

## Host requirements

- PHP 8.1 or newer with `proc_open` enabled. The supplied host check also needs the PHP SQLite3 extension to test
  cross-process file locking; a missing extension means that check is unverified, not that the Rust binary needs it.
- A native OpenBoard executable for the host OS and architecture, built with `cargo build --release --features
  sync-http` in `full/`, and permission for PHP to execute it. The executable and database directory must be outside the web
  root. The database directory must be writable by the PHP account and, on Unix, not accessible to group or others
  (for example, mode `0700`). The database and its backups must remain on one host; do not use shared/network storage.
- PHP temporary files must be outside the web root and private to the PHP account: request and response files contain
  board data. The adapter checks Unix permissions. On Windows it cannot inspect ACLs; have the host administrator
  verify the private database and temporary-file ACLs, then set `OPENBOARD_WINDOWS_ACL_CHECKED=1` in the server's
  private environment. The local loopback-only test exception does not require this flag.
- HTTPS must terminate at the web server, with PHP's `HTTPS` server variable correctly set. If a trusted proxy
  terminates TLS, the web server must set that variable based on trusted proxy configuration. The adapter never
  trusts a client-supplied `X-Forwarded-Proto` header. Do not expose the unprotected backend to the public.
- The web server must pass `OPENBOARD_BINARY`, `OPENBOARD_STORE`, and `OPENBOARD_SETUP_SECRET` to PHP and to child
  processes. Use a private server/FastCGI environment outside the web root; never put secrets in public files.
  The setup secret needs at least 20 characters. It can remain configured after claiming; the core refuses a second
  claim. Each subsequent device signs in with a code from the authenticator app.
- Ensure the PHP and host request-body, memory, CPU, process-count and execution-time limits allow the workload.
  The adapter limits request bodies to 8 MiB, response envelopes to 24 MiB and each child to 30 seconds. PHP or the
  host may impose lower limits. The timeout and temporary-file behavior must be tested under that host's web SAPI;
  the CLI check does not establish them. The PHP temporary directory needs enough private free space for the request
  and response. `tmpfile()` contents are removed when closed, but storage behavior depends on the host.

## Install and check

1. Build the web assets (`npm run wasm` and `npm run build` from `web/app/`) and put `dist/` at the HTTPS site root.
   Place `sync.php` alongside the built assets and configure the web server to execute it as PHP. Keep the binary,
   store, secret, backups, `host-check.php` and the development router outside the web root.
2. Route `/v1/*` to `sync.php` while retaining the original request URI and Authorization header. For Apache 2.4
   with per-directory `mod_rewrite`, `apache.htaccess.example` is a starting point; the host may need its own FastCGI
   authorization-header configuration. Do not use the development router in production.
3. Run `php host-check.php <openboard-binary> <private-directory> <web-root>` as the same account and on the same
   filesystem that PHP will use. The check creates and removes a temporary store, runs the binary and tests a write
   lock between two PHP processes. It reports failure if the SQLite3 extension is absent or if Windows ACL privacy is
   unverified. CLI and web PHP environments can differ, so also check the web SAPI and run the full sync flow there.
4. Verify HTTPS, claim/sign-in, two-way sync, sign-out, backups and restoration on the target host. Do not consider the
   host supported merely because the local development check passes.

For local testing only, set `OPENBOARD_ALLOW_INSECURE_LOOPBACK=1`, the three configuration variables above, and run
`php -S 127.0.0.1:8787 -t web/app/dist web/shared-hosting/dev-router.php` from the repository root. The insecure
exception accepts only loopback requests to a loopback server name; never enable it in production.

Local tests from `web/app/`: `node php-adapter-check.mjs`, and `OPENBOARD_TEST_HOST=php npm run sync-check` (PowerShell:
`$env:OPENBOARD_TEST_HOST='php'; npm.cmd run sync-check`). The browser test uses the application's normal polling and
manually syncs for targeted checks.
Set `OPENBOARD_TEST_BROWSER` to `chrome`, `msedge` or `firefox`.

For the slower 5,000-task local test, build the normal debug server and `cargo build --release --features sync-http
--example php_scale_check` in `plugins/sync/`, then run `npm run php-scale-check`. A Windows local run completed in 183
requests, sending 331.4 MB and receiving 71.1 MB over 168 seconds. That high first-sync traffic is a known limitation;
it does not establish that a provider's process, time, bandwidth or storage limits will allow the same workload.

## Local deploy (Windows)

```powershell
web\shared-hosting\deploy-local.ps1 -PublicDir D:\xampp\htdocs\openboard -PrivateDir D:\openboard-private
```

This builds the wasm, the app and the release `openboard.exe` (add `-SkipBuild` to reuse existing builds), then mirrors
`web/app/dist` into `-PublicDir` (stale files there are removed), adds `sync.php` and `apache.htaccess.example` as
`.htaccess`, and copies `openboard.exe` into `-PrivateDir`. It only ever copies one file into `-PrivateDir`: `data\`
and the setup secret are never touched or deleted. It refuses identical or nested folders and a drive root as
`-PublicDir`. Keep `-PrivateDir` outside the web root and set the `OPENBOARD_*` variables as described above.

Subfolder hosting: the app uses relative URLs and `sync.php` strips its own folder from the request path, so the same
files work at a site root or in a folder such as `/openboard/`. The `.htaccess` needs no change: its rules are
per-directory, so `^v1` matches relative to the folder and `sync.php` resolves there. Add `RewriteBase /openboard/`
only if the host maps the directory to its URL oddly (for example behind an `Alias`).

## Deploy to a Linux shared host (cPanel)

You need the built app (`npm run wasm` and `npm run build` in `web\app`) and a Linux x86_64 `openboard` at `web\dist-linux\openboard`
(`build-linux.ps1` makes it with Docker on this PC, or build it on any Linux machine with `cargo build --release --features sync-http --bin openboard --target x86_64-unknown-linux-musl` in `full/`). Then:

```powershell
web\shared-hosting\prepare-host-files.ps1 -PrivateDir /home/me/openboard-private
```

It fills `web\host-upload\` (git-ignored) and prints what to do: copy `public\` into the site folder, copy `private\` to the
private path (outside the web root), create `data\`, set the permissions, and claim the server with the printed setup secret.
The `.htaccess` it writes carries `OPENBOARD_BINARY` and `OPENBOARD_STORE`; `sync.php` reads the secret from `setup-secret`
next to the binary, so it never sits in the web root. Re-running keeps the secret. Nothing here has run on a real cPanel host.

## Scheduled snapshots

If your host offers cron (not tested on a real host), a daily job like this keeps two weeks of full server snapshots
outside the web root. Cron needs `%` escaped:

```
umask 077; P=/home/me/openboard-private; mkdir -p "$P/backups" && "$P/openboard" --store "$P/data/openboard.sqlite" backup "$P/backups/openboard-$(date +\%F-\%H\%M).sqlite" && find "$P/backups" -name 'openboard-*.sqlite' -mtime +14 -delete
```

Old snapshots are pruned only after a new one succeeds. Snapshots on the same account are lost with the account, so copy
them elsewhere, encrypted. Restoring is described in [the web README](../README.md).

## Hardening notes

- **Headers.** The `.htaccess` sets a Content-Security-Policy (no inline scripts), clickjacking and referrer headers and, on HTTPS, HSTS. They need
  `mod_headers`; without it the lines are skipped silently. Check with your browser's developer tools (Network, any response).
- **Sign-ins last 90 days.** After that a device signs in again with a code (the web app returns to its sign-in card, local changes stay and sync
  afterwards). The Windows app shows "Your sign-in has expired" and needs Forget server, then signing in again.
- **Lockout is per address.** Five wrong codes lock that address for 15 minutes (doubling to 24 h); 50 wrong in a row from anyone locks everyone.
  `sync.php` uses `REMOTE_ADDR`: behind Cloudflare or another proxy that is the proxy's address unless the host restores the real one.
- **The setup secret can go once the server is claimed.** Delete `setup-secret` in the private folder; the server keeps working and nobody can
  claim it (without a secret, `/v1/claim` is refused). To set up again, put a 20+ character secret back.
- **Data is not encrypted on the host.** The store is a plain SQLite file in the private folder; protect the account and encrypt backups.

## Real Apache check (two VMs)

`web/app/two-vm-apache-check.ps1` runs this adapter on a real Apache 2.4 and PHP 8.2 (copied from a local XAMPP) in one Hyper-V VM and
uses it from a second: `host-check.php`, the `.htaccess` rewrite and headers, HTTPS with a throwaway certificate, the web app claiming the
server and syncing from headless Edge, and the CLI client syncing over loopback HTTP. It passed on 2026-12-19 with 0.9.7 on Windows
(Apache Lounge 2.4.58, PHP 8.2.12). Not covered: a Linux host, FastCGI, suEXEC, and a public certificate (the CLI client trusts only public CAs, so
it cannot use the self-signed HTTPS port). `host-check.php` reports `ready: false` on Windows until the ACLs are checked by hand; that is expected.
