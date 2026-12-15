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
  sync-http`, and permission for PHP to execute it. The executable and database directory must be outside the web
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
--example php_scale_check` in `core/`, then run `npm run php-scale-check`. A Windows local run completed in 183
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

```powershell
web\shared-hosting\deploy-cpanel.ps1 -SshTarget me@host.example -PublicDir /home/me/public_html/openboard `
  -PrivateDir /home/me/openboard-private -SiteUrl https://host.example/openboard
```

Needs SSH access (key login avoids repeated prompts), Docker Desktop for the Linux build, and PHP 8.1+ with `proc_open` on the host.
`build-linux.ps1` builds a static musl `openboard` (no glibc dependency; x86_64 only) into `web\dist-linux\`. The deploy script builds the
app, uploads it, creates the private folder (mode 0700), generates `setup-secret` there on the first run, installs the binary, runs
`host-check.php`, and checks the site. The secret is read from `setup-secret` next to the binary, so it never sits in the web root.
Re-running updates the app and binary only; `data\` and `setup-secret` are kept. `-StageOnly` builds a local folder to upload by hand
(edit the two paths in its `.htaccess`). Not tested against a real cPanel host, only the host side in a Debian PHP 8.2 container.
