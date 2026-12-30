# OpenBoard sync server on shared hosting

For a Linux x86_64 host with Apache and PHP, such as cPanel. It has not been certified on any provider:
run the host check, and try a backup and restore before you rely on it.

You need PHP 8.1 or newer with `proc_open`, permission to run a program from PHP, and HTTPS on your
site. Check the zip against the `.sha256` file beside it.

## Install

The examples use `/home/YOU/openboard-private` for the private folder. It must be outside the web root.

1. Upload the **contents** of `public/` to the site folder, such as `public_html/openboard`.
2. Upload the **folder** `private/` as `/home/YOU/openboard-private`, and make `data` inside it.
3. Set permissions: the private folder, `data` and `openboard` to `700`.
4. In the private folder, create a file `setup-secret` holding at least 20 random characters, as from a
   password manager. Set it to `600`.
5. Copy `htaccess.example` to the site folder as `.htaccess` and change the two paths at the end. Turn on
   "Show hidden files" to see it.
6. Check the host, in the Terminal:

   ```bash
   cd /home/YOU/openboard-private
   php host-check.php ./openboard . /home/YOU/public_html
   ```

   It should report `"ready": true`. Web PHP can differ from the Terminal's, so also do the next step.

## Set it up

Open your site over `https://`. Enter a device name and the setup secret, then **Set up server**. Add the
key it shows to an authenticator app: it is shown once, and every other device signs in with a code from
it. Then delete `setup-secret`; the server keeps working.

Each device gets your site's address and a current code. A sign-in lasts 90 days. The unmodified
OpenBoard apps connect through the separate Server Sync connector.

## Back up

A daily cron job that keeps two weeks (cron needs `%` escaped):

```
umask 077; P=/home/YOU/openboard-private; mkdir -p "$P/backups" && "$P/openboard" --store "$P/data/openboard.sqlite" backup "$P/backups/openboard-$(date +\%F).sqlite" && find "$P/backups" -name 'openboard-*.sqlite' -mtime +14 -delete
```

Copy backups off the account, encrypted: they hold your boards and the sign-in key.

## Restore

1. Rename `sync.php` in the site folder, so the server is offline.
2. Move `openboard.sqlite`, `openboard.sqlite-wal` and `openboard.sqlite-shm` out of `data`, together.
3. `./openboard --store BACKUP-FILE backup data/openboard.sqlite`. Do not copy the file by hand: this
   command makes devices compare everything again.
4. Put `sync.php` back. Devices send back what the backup had not got. Check the signed-in devices and
   rotate the sign-in key (both in Settings).

## Upgrade

1. Back up.
2. Rename `sync.php`.
3. Replace `openboard` in the private folder (set it to `700`) and the site files. Keep `data`,
   `backups` and your `.htaccess`.
4. Make sure `sync.php` is there again.

The server and every app must speak the same sync protocol. If they differ, the app says to update both.
