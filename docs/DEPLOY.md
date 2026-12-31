# Deploying

One image, `ghcr.io/pitslug/dosh`, plus Postgres. The image is built and published by GitHub Actions on every push to `main` (as `sha-<commit>`) and for every release (as its version, for example `0.1.0`, and as `latest`; see "Releases"). `latest` is always the newest release; pinning a version is still the safer choice for a database app, since an update then happens only when you change the tag. For a server on your home network, with nothing in front of it, the README's "Deploy with Docker" and `deploy/docker-compose.yml` are all you need (there the containers are the Compose services `dosh` and `db`, and the folders below are named volumes). The rest of this guide is for a server behind a reverse proxy, with `deploy/compose.traefik.yml`.

## What the app needs

| Setting | Meaning |
|---|---|
| `DB_HOST`, `DB_PORT`, `DB_NAME`, `DB_USER`, `DB_PASSWORD` | Postgres connection. Migrations run at start-up. Postgres 13 or later (the migrations use `gen_random_uuid()`, built in from 13); CI tests on 17 and the compose file pins 17. |
| `APP_NAME` | Display name, default "Dosh". |
| `AUTH_PASSWORD_ENABLED` | `true` (default) or `false`. |
| `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` | Single sign-on. On when the issuer and client id are both set. |
| `OIDC_SCOPES` | Default `openid profile email`. |
| `OIDC_LABEL` | Text on the sign-on button. |
| `OIDC_AUTO_CREATE` | Default `false`. When `true`, anyone the provider lets use this client gets an account. |
| `TRUSTED_PROXIES` | Addresses or CIDR ranges whose forwarded headers are believed. Default: loopback, the private IPv4 ranges and `fc00::/7`, with a warning at start-up. Set it to your reverse proxy's address (see "Before exposing it to the internet"). `none` believes no forwarded header at all, for an app reached only directly, as the Windows app is; it cannot be combined with an address. A malformed value stops start-up. |
| `DATA_DIR` | Where sign-in keys are kept. Default `/config`. Must be writable by the app and by nobody else. |
| `DB_SNAPSHOT` | `on` (default) or `off`. Whether start-up copies the database before applying migrations (see "Snapshots before an update"). Any other value stops start-up. |
| `UPDATE_CHECK` | `on` (default) or `off`. Whether the app asks GitHub once a day for the newest release, to show "New version available" above the version (see "Updating"). `off` makes no request at all. Any other value stops start-up. |
| `UPDATE_REPOSITORY` | The GitHub repository whose releases the check reads, as `owner/name`. Default `pitslug/Dosh`. |
| `TZ` | Time zone, used for "today". |

Any setting can be given as `NAME_FILE` pointing to a file, which is how secrets are passed.

The container listens on 8080, runs as a non-root user, and answers `GET /api/health`.

## First deployment behind Traefik

1. **Secrets.** Create two files in `$SECRETSDIR`, each holding one value and nothing else:
   - `dosh_db_password`: a long random password for the database.
   - `dosh_oidc_client_secret`: the client secret from the identity provider (step 2). If you are not using single sign-on yet, put any placeholder in it and leave `OIDC_ISSUER` unset.

   Make both readable by `PUID` alone, the user the app runs as: `sudo chown $PUID $SECRETSDIR/dosh_*` and `sudo chmod 600 $SECRETSDIR/dosh_*`, with your own values for the two names.

2. **Identity provider.** Create an OIDC client for the app:
   - Callback URL: `https://dosh.<your domain>/signin-oidc`
   - Restrict who may use the client (a group) if `OIDC_AUTO_CREATE` is `true`.
   - Put the client id in `.env` as `DOSH_OIDC_CLIENT_ID` and the secret in the file from step 1.

3. **Variables.** Add to the stack's `.env`: `DOSH_PORT` (a free host port), `DOSH_OIDC_CLIENT_ID` and `DOSH_TRUSTED_PROXIES` (the reverse proxy's fixed address as the app sees it, not the Docker network; see "Before exposing it to the internet"). The compose file requires it: without it `docker compose` stops with a message instead of starting the app on the wide default.

4. **Folders.** Create `$DATADIR/dosh/config` and `$DATADIR/dosh/db`. The config folder must be writable by `PUID:PGID` and by nobody else: `chmod 700 $DATADIR/dosh/config`. It holds the sign-in keys (see "Things to know").

5. **Compose.** Copy `deploy/compose.traefik.yml` to `compose/dosh.yml`, add it to the root file's `include:` list, and add the two secrets to the root `secrets:` block if your set-up needs them declared there as well. It expects a network named `docker_net` that Traefik is on: if yours has another name, change it in the file, in the `traefik.docker.network` label too, which takes the name `docker network ls` shows. The database is on a private network with the app alone, so a backup tool in another container has to use `docker exec dosh-db pg_dump`, as under "Things to know", or join `dosh_db_net`.

6. **Start.**

   ```
   docker compose up -d dosh-db dosh
   ```

7. **First user.** Open the site. With password sign-in enabled it shows a one-time set-up screen: create your user there. Single sign-on is refused until that is done, so nobody at the identity provider can claim the instance first. Once single sign-on works you can set `AUTH_PASSWORD_ENABLED` to `"false"`. If password sign-in is off and single sign-on is not set up, the app refuses to start: an error line just above the final one (the general start-up failure) says there is no way to sign in and names `AUTH_PASSWORD_ENABLED`.

## Setting up sign-in in the app

Password sign-in and single sign-on can be set up under Settings, "Signing in", by an administrator. Anything set in the container's environment wins and shows there as "Set by the server's configuration"; leave the `OIDC_*` variables and `AUTH_PASSWORD_ENABLED` out of the compose file if you would rather manage them in the app.

- The client secret is stored encrypted, using keys kept in `$DATADIR/dosh/config`. If that folder is lost, enter the secret again.
- Changes that affect who can get in (the provider, the secret, turning password sign-in off, adding people, setting passwords) ask for your password again.
- Password sign-in cannot be turned off until single sign-on works and your own account is connected to it.
- **Adding another person:** add them in Settings, Users, with a temporary password. They sign in with it, open Settings and choose "Connect single sign-on". With that, automatic account creation can stay off.

## If you are locked out

`AUTH_RESET_ADMIN_PASSWORD_FILE` names a file with a username on its first line and a new password on its second. At the next start that existing user is given the password, made an administrator, has two-step sign-in turned off, and password sign-in is turned on (for good, unless `AUTH_PASSWORD_ENABLED` is `"false"` in your compose file: step 2). Lines after the second are ignored, so a third line of random characters is added: the server keeps a hash of the whole file, and the random line stops anyone guessing the password from it. Anyone who can write to that path can become an administrator, so do not put it on a shared volume.

These steps keep the file in the config folder, where only the app's own user can read it. Run them in the folder you start Dosh from:

1. Make the file. Type your username, press Enter, then type a new password of at least 10 characters and press Enter. The random line is added for you:

   ```sh
   docker compose run --rm --no-deps --entrypoint sh dosh -c 'umask 077; read -r name; IFS= read -r word; printf "%s\n%s\n%s\n" "$name" "$word" "$(head -c 24 /dev/urandom | base64)" > /config/reset.txt'
   ```

2. Name it. With the README's `docker-compose.yml`, make `docker-compose.override.yml` beside it; with `deploy/compose.traefik.yml`, add the last line under `environment:` in your compose file instead:

   ```yaml
   services:
     dosh:
       environment:
         AUTH_RESET_ADMIN_PASSWORD_FILE: /config/reset.txt
   ```

   If your compose file sets `AUTH_PASSWORD_ENABLED` to `"false"`, change it to `"true"` now and leave it so until single sign-on works again. Otherwise password sign-in goes off again at step 4, and you are locked out once more.

3. Run `docker compose up -d dosh` and sign in with the new password. If it is not accepted, `docker compose logs dosh` says why: do step 1 again, then `docker compose restart dosh`.
4. Delete the file, because it holds your password: `docker compose exec dosh rm /config/reset.txt`. Then delete `docker-compose.override.yml` (or the line you added) and run `docker compose up -d dosh` again.
5. Change your password in Settings, Users, so the one that was in the file no longer works.

## Things to know

- **If someone had your password.** Change it. Turning two-step sign-in on (Settings, your own panel) signs your other browsers out and keeps a password alone from signing in, but it does not undo what someone already changed. So also check for anything they added: the single sign-on connected to your account, Users, invites, and the AI assistant's key.
- **Backups.** Everything is in the Postgres volume (`$DATADIR/dosh/db`). `$DATADIR/dosh/config` holds the keys that sign session cookies and encrypt a client secret saved in the app; losing it signs everyone out, means entering that secret again, and stops two-step sign-in from checking codes from an authenticator app: sign in with a backup code, or have an administrator turn it off for you, then turn it on again. A file-level copy of a running Postgres data directory is not a reliable backup: use `pg_dump` or stop the container first. Written this way, only you can read the file, which holds your budget and sign-ins: `(umask 077; docker exec dosh-db pg_dump -U dosh dosh > dosh.sql)`.
- **The config folder is a secret.** Anyone with a copy of `$DATADIR/dosh/config` and a database dump has full access to the instance: together they are enough to make a working session for anyone. Keep it out of backups that others can read, or keep those backups as carefully as the database itself. On Linux the app makes its key files readable by its own user only; the start-up "Data directory" line says whether they are, and a warning follows if they are not.
- **Updating.** When a newer release exists, the side panel shows "New version available: X.Y.Z" above the version, with a "What's new" link to its release notes (no button: a server is updated by pulling the image). The app learns this by asking GitHub's public releases list once a day (`GET https://api.github.com/repos/pitslug/Dosh/releases/latest`), sending nothing about your budget, your people or your instance; `UPDATE_CHECK=off` stops it. To update, `docker compose pull dosh && docker compose up -d dosh`. Migrations apply on start, after the app has copied the database (see "Snapshots before an update"). Still take a `pg_dump` first: the copy lives in the same volume. `latest` moves to each new release; to stay on one until you choose, use its version as the image tag (`ghcr.io/pitslug/dosh:0.1.0`) and change it to update.
- **Which version is running.** The foot of the accounts side panel says it ("Version 0.1.0"), and so does the start-up log line that begins `Started`. A build from a commit after a release says, for example, `0.1.1-dev.5+84f0219`: five commits after `v0.1.0`, at commit `84f0219` (the next patch number, so it sorts above the release it follows). A new image shows its version after a reload of the page.
- **Building the image yourself.** The web client is built with `npm run build` in `src/web` (the Dockerfile does this). The build refuses to include the invented development data: `vite build` stops with an error when `VITE_USE_FIXTURES` is `true` (which `--mode fixtures` sets), and `scripts/check-no-fixtures.mjs` then fails the build if any fixture text reached `dist`. `npm run dev:fixtures` is for trying the client without the API and is never deployed.
- **The update for needs by a date (`NeedsByDate`) is one-way: back up first** (`(umask 077; docker exec dosh-db pg_dump -U dosh dosh > dosh-before-needs.sql)`). Its migration drops every link from a transaction to a bill or pay and the account a bill or pay named; there is no way back except restoring that dump. Afterwards there are no overdue entries, no "Paid up to", no expected rows in the register and no "Matches" notes; existing needs by a date become top up. A month that asked for overdue dates asks only for its own; apart from that, and a start date part-way through a cycle, the only change in a month's Needed is that spending on the line since its cycle began no longer counts against it. Week and Fortnight figures now show what is still to allocate this month, so they fall as you allocate. Undo history from before the update is gone. A local sqlite database used for development (for example `.devdata/dev.db`) is never altered: delete it and let the app make a new one. Details: `docs/SPEC.md` 4.15, "Upgrade".
- **The update that keeps a loan's schedule only in its repayment need (`LoanScheduleHeldOnce`): back up first** (`(umask 077; docker exec dosh-db pg_dump -U dosh dosh > dosh-before-loan-schedule.sql)`). A loan's next repayment is then kept in one place: its repayment need when it has one (the date stored with its terms is cleared), otherwise its terms, as before. Nothing changes for a loan with a weekly, fortnightly or monthly need or no need. A closed loan, or one whose repayment need you switched off, now shows that need's own next date instead of an older stored one. A local sqlite database used for development is never altered: delete it. Details: `docs/SPEC.md` 4.8.
- **The update that adds provisional payees** marks, once at start-up, the payees only waiting bank feed rows name, so they leave the payee lists until a row is approved. A budget it cannot work logs `Provisional payees not marked at start-up for a budget` with the budget's id, and is tried again at the next start; the others are done.
- **The update that adds a category choice per payee (`PayeeCategoryChoice`): back up first** (`(umask 077; docker exec dosh-db pg_dump -U dosh dosh > dosh-before-payee-choice.sql)`). Payees' saved categories are removed. A row that arrives for a payee, and the register's fill, now follow each payee's choice in the Payees window, "Most used" (the default for every payee) or "Last used", read from its history; a payee with no history gives no category.
- **The update that adds payments from the bank (`PayeePaymentAccount`)** only adds a column to payees; nothing changes until a payee is set to be a payment in the Payees window, or a waiting bank row is made one.
- **The update that adds view only access to a budget (`ViewOnlyAccess`)** changes nothing for anyone who already has a budget: they can still edit it. **Before you run 1.0.0 or earlier on a database this update has touched, take view only people's budgets away** (Settings, Users, the person, Budgets: No access), and cancel any invite that gives view only. Earlier versions do not know about view only and let those people change everything. If you take away someone's administrator rights there, check their budgets too.
- **The update that adds server-side sessions** signs everyone out once: sessions made before it are not recorded on the server, so their cookies stop working. Sign in again.
- **Signing out** ends that session on the server, so a copied cookie stops working too. "Sign out everywhere", in your own account under Settings, Users, ends every session you have, on every device. A session lasts 30 days from its last use and never more than 90 days from sign-in.

## Snapshots before an update

When a new version has migrations to apply to a database that already has some, the app first copies the whole database inside the same Postgres server, as a database named `dosh_snap_<UTC date and time>` (for example `dosh_snap_20261206010203`), and only then migrates. Each copy carries a comment: `state=pending` or `state=good`, how many migrations were applied (`applied=`), the last of them (`last=`) and the version that took it (`version=`, for your information only). There is one copy per update attempt: while an update keeps failing, every restart reuses the same `pending` copy rather than taking another. When this version of Dosh, or a later one, next starts cleanly, the copy is marked `good` (an image from before this feature cannot do that, so going back to one leaves the copy marked `pending`); a `pending` copy more than a day old is never reused: the next update takes a fresh copy and warns about the old one, which is left for you to drop. and the two newest good copies (by migrations applied) are kept; older good copies are dropped. A fresh install and a start with nothing to migrate take none. The start-up line that begins `Database ready` names the copy (`Snapshot=...`), and a line `Database snapshot taken before migrating` (or `reused`) says so too.

- **What it protects against.** A bad update: a migration that goes wrong, or a new version you want to back out of. It lives in the same Postgres volume (`$DATADIR/dosh/db`), so it does not protect against losing or damaging that volume. Keep taking `pg_dump` backups.
- **Disk.** Each copy is as big as the database: up to two good copies plus one pending during an update, so allow for up to four times the database's size. A copy with no readable comment (left when the container is killed, or its database connection lost, between creating the copy and noting it) is never dropped or reused by the app: start-up warns while one exists, and you must drop it by hand (`docker exec dosh-db psql -U dosh -d postgres -c 'DROP DATABASE <name>'`).
- **The database user needs the right to create databases** (`CREATEDB`, and to own the database it copies). The compose file's `POSTGRES_USER` is a superuser, so this holds there. If you run Postgres yourself, `ALTER ROLE dosh CREATEDB;`.
- **If start-up stops** with "No snapshot of the database could be taken before migrating", nothing was migrated. Usually another program is connected to the database (a `psql` session, a backup tool, a database browser): close it and restart. If the user cannot create databases, grant it as above. To update anyway without a copy, set `DB_SNAPSHOT=off` for that one start (take a `pg_dump` first), then remove it.
- **Two databases on one Postgres server whose names share a beginning.** A copy's name keeps only the first 43 bytes of the database's name, so the copies of `dosh` and of a database named `dosh` plus more (or of two long names sharing their first 43 bytes) look alike. From the first release after 0.9.0 every copy's comment also names the database it was taken from (`source=`), and the app only reuses or drops copies of its own. Copies taken by an earlier release carry no `source=`: a database whose name is 43 bytes or fewer treats such a copy as its own if the name matches its prefix, so if another database on the server has a longer name starting with this one, drop or rename its older copies by hand before updating (`docker exec dosh-db psql -U dosh -d postgres -c 'SELECT datname, shobj_description(oid, ''pg_database'') FROM pg_database'` lists them with their comments). The app's own compose file runs one database per server, which this never touches.
- **A failing update** that keeps the container restarting, or a container killed mid-update, does not pile up copies: every attempt reuses the one `pending` copy, which stays the database as the old image left it.

**Going back to a snapshot.** A snapshot has the older schema, so it must be run with the image you were on before the update.

1. Stop the app: `docker compose stop dosh`.
2. List the snapshots with their comments:

   ```
   docker exec dosh-db psql -U dosh -d postgres -c "SELECT datname, shobj_description(oid, 'pg_database') FROM pg_database ORDER BY datname"
   ```

   If the update failed, restore the newest copy marked `state=pending`: the database as the old image left it. To go back after an update that worked, restore the `state=good` copy whose `last=` is the old image's last migration (normally the newest good copy).

3. Put the updated database aside and give the snapshot its name (use the snapshot name from step 2):

   ```
   docker exec dosh-db psql -U dosh -d postgres -c 'ALTER DATABASE dosh RENAME TO dosh_broken'
   docker exec dosh-db psql -U dosh -d postgres -c 'ALTER DATABASE dosh_snap_20261206010203 RENAME TO dosh'
   ```

4. Set the image back to the previous version's tag in the compose file (for example `ghcr.io/pitslug/dosh:0.2.0`) and start it: `docker compose up -d dosh`. Starting the newer image again would apply the same migrations again.
5. Once you are happy, drop the set-aside database: `docker exec dosh-db psql -U dosh -d postgres -c 'DROP DATABASE dosh_broken'`.

Anything entered between the update and going back is lost: it is only in `dosh_broken`. So are changes to who may see each budget: check them in Settings, Users. 1.0.0 and earlier have no view only access, so anyone with a budget there can change it: take away the budgets of anyone who should only look. 1.5.2 and earlier have no two-step sign-in and ask for the password alone. 1.8.0 and earlier have no Snooze, so a snoozed category is underfunded again. 1.7.1 and 1.7.0 have no critical savings and treat it as an important need, and there flexible savings counts as underfunded and is funded last. 1.6.1 and earlier have no savings and cannot show a budget that has a savings category: before going back, open Set Needs on each one and choose Spending. An older copy also brings back that day's two-step sign-in, with the backup codes used since: anyone who has it on makes new ones.

## The Windows app

For a household with no server: the same app, run on your own PC by a small program in the notification area (the tray). It runs only while you are signed in to Windows, is reached only from this PC (`http://127.0.0.1:<port>`), and keeps everything in a sqlite file in your Windows profile. Details: `docs/SPEC.md` 4.33 to 4.35.

Only your own Windows account can open it: another account on the same PC gets a page saying "Dosh cannot open here", and so does a browser you run as administrator, even your own. If you see that page on your own account, close the browser and open it the usual way. If it stays, a security or VPN program is probably passing your connections through itself: leave this PC's own address, `127.0.0.1`, out of it. If the program cannot leave that address out, have it leave your browser alone, or turn it off while you use Dosh.

This keeps other accounts out of Dosh, but it is not a wall between people who share a PC and do not trust each other: for that, use separate PCs, or run Dosh on a server. If the tray says another program is using Dosh's port and you do not know which program it is, do not open Dosh's pages in your browser. Clear the browser's data for `127.0.0.1` before you open Dosh again.

- **Installing.** Download `Dosh-<version>-Setup.exe` (for example `Dosh-1.0.0-Setup.exe`) from the release on GitHub and run it. No administrator rights are needed; it installs for your Windows account only, adds a Start menu entry and starts the app, which opens in your browser. Until the setup program is signed, Windows SmartScreen warns that it does not recognise it: choose **More info**, then **Run anyway**.
- **First start.** The set-up screen asks you to create the first user, as on a server. The tray then offers to keep a daily copy of your budget in `Documents\Dosh Backups` (see Backups). The app starts each time you sign in to Windows; to stop that, turn it off in Windows Settings, Apps, Startup. If it is not listed there, uninstall the app and install it again; your budget stays in `%LOCALAPPDATA%\DoshData`.
- **The tray's menu.** Open (also a double-click on the icon), Restart to update (only when an update is ready), More and Quit. More holds Check for updates, Reset password…, Backup folder… and Open logs folder.
- **Where things are.** Everything you own is in `%LOCALAPPDATA%\DoshData`: `budget.db` (with `budget.db-wal` and `budget.db-shm` beside it while it runs), `snapshots\`, `config\` (sign-in keys, protected with your Windows account's own key), `logs\` (14 days) and `desktop.json` (the port, the backup folder). The program itself is in `%LOCALAPPDATA%\Dosh`.
- **Updates.** The tray checks GitHub's releases once a day and downloads a new version quietly. The side panel then shows "New version available" above the version, and for an administrator an **Install** button: one click closes Dosh, installs the new version and opens Dosh again in a new tab. The old tab closes itself if your browser allows it; otherwise it says you can close it. If Dosh is checking for updates at that moment it says so: try again in a moment. The tray offers the same as **Restart to update**; clicking one of its notifications opens Dosh. Otherwise the update installs when you next quit the app or the next time it starts. To check at once, for example when you know a release is out, an administrator presses the small circular arrow beside the version at the foot of the side panel (it says "Checking…", then "Up to date", or shows the New version available box), or chooses **More**, then **Check for updates** in the tray. Before the new version changes the database it copies it into `snapshots\`.
- **Backups.** At first start the tray offers `Documents\Dosh Backups` (**Use this folder**), or **Choose another…**, or **Not now**; **Backup folder…** in the menu changes it later. With a folder set, the tray copies the budget there once a day while it runs, and as soon as it can after you choose a folder, keeping the newest 14 copies named `Dosh-backup-<id>-<date>-<time>.db`. If OneDrive's folder backup or File History is on (both can cover Documents; neither is on unless someone switched it on), the copies are safe if the PC is lost; otherwise they sit on the same disk as the budget, so choose a folder that is backed up. The live budget itself stays in `%LOCALAPPDATA%\DoshData`, never in Documents: a sync service can copy a database while it is being written; each backup is a complete copy, safe to sync. A copy holds the budget, not the keys: on another PC or Windows account every sign-in works with its password, but codes from an authenticator app cannot be checked, so anyone with two-step sign-in on needs a backup code, or **Reset password…** in the tray's menu, and then turns it on again. Single sign-on's client secret must be typed again in Settings, and the bank feed's keys made again (then pasted into openfeed again).
- **Restoring a backup or a snapshot.** Quit the app from the tray. In `%LOCALAPPDATA%\DoshData`, delete `budget.db-wal` and `budget.db-shm` if they are there, then copy the backup (or snapshot) over `budget.db`. Start the app from the Start menu. Never copy a file over `budget.db` while the app runs, or without deleting those two files first: an old `-wal` beside a different file damages it.
- **Which snapshot.** Each is named `budget_snap_<UTC date and time>_<migrations applied>_<pending or good>.db`. After an update that failed, restore the `pending` one. To go back after an update that worked, restore the `good` copy with the most migrations applied below the current version's, then install the previous release by hand (download its setup program from GitHub); there is no other way back a version. 1.0.0 and earlier have no view only access and let anyone with a budget change it. So before you install one of them, take away view only people's budgets (Settings, Users), and check who has which budget again once it runs, because a snapshot also brings back the access people had when it was taken. 1.5.2 and earlier have no two-step sign-in and ask for the password alone. 1.8.0 and earlier have no Snooze, so a snoozed category is underfunded again. 1.7.1 and 1.7.0 have no critical savings and treat it as an important need, and there flexible savings counts as underfunded and is funded last. 1.6.1 and earlier have no savings and cannot show a budget that has a savings category: before going back, open Set Needs on each one and choose Spending. An older copy also brings back that day's two-step sign-in, with the backup codes used since: anyone who has it on makes new ones.
- **Forgotten password.** Tray menu, **More**, **Reset password…**: give the username and a new password twice. The app restarts and says whether it worked. It changes only that person's password, turns off two-step sign-in if they had it on, and signs them out everywhere: it makes no one an administrator and does not turn a turned-off person back on or switch password sign-in on, and says so when either still stops them signing in. Anyone signed in to this Windows account can already read the budget file, so this opens nothing new.
- **Bank feed.** Works as on a server, with the public key pasted into openfeed (Settings, Bank feed), because the key's address on this PC is not reachable from outside. Connecting returns your browser to `http://127.0.0.1:<port>`.
- **If it will not start.** The tray says so and offers **Open logs folder** (also under **More** in its menu). If another program uses its port, it offers **Use another port** (you stay signed in; column and panel widths start afresh).
- **Upgrading to 1.4.0: single sign-on.** The app now answers only at `http://127.0.0.1:<port>`; a bookmark or an address with `localhost` is sent on there. If single sign-on is set up, register `http://127.0.0.1:<port>/signin-oidc` as a redirect address with your identity provider in place of the `localhost` one, or signing in through it fails with the provider's own redirect error.
- **Uninstalling.** Windows Settings, Apps, then uninstall it. The program goes; `%LOCALAPPDATA%\DoshData` stays, so reinstalling finds your budget. Delete that folder yourself to remove everything.

## Signing the Windows app (for the owner)

Unsigned, the setup program makes SmartScreen warn. The plan is the SignPath Foundation, which signs open-source projects free. Apply at signpath.org (open-source programme) with the repository's address, its licence (AGPL-3.0) and the release workflow (`.github/workflows/windows-release.yml`). Once approved, a SignPath job goes in that workflow, between the one that builds and the one that publishes, to sign the tray, the server's executable and the setup program; nothing else changes. Even signed, SmartScreen warns until the certificate has built a reputation.

## Signing the Android app (for the owner)

Android installs an update only when it is signed with the same key as the copy on the phone. The key is made once and cannot be made again: if it is lost, or its password forgotten, everyone has to remove the app and install it afresh. Until it is made, releases carry no Android app and everything else works as before.

1. In the repository's folder, with Android Studio installed and `gh` signed in, make the key. It asks for a password of at least 12 characters, twice:

   ```powershell
   pwsh .github/scripts/phone-key.ps1 -Folder "$HOME\Documents\Dosh signing key"
   ```

2. Copy `dosh-android-signing-key.p12` to a second place, such as a USB stick kept elsewhere, and keep its password with your other passwords.
3. Commit `src/phone/signing-cert.sha256`, which the script wrote. It is the key's public fingerprint, and it switches the Android app on: the next test build or release signs the app and publishes `Dosh-<version>.apk`, and stops if the key is not this one.

GitHub keeps the key and its password as the secrets `ANDROID_KEYSTORE_BASE64` and `ANDROID_KEYSTORE_PASSWORD`. Only the job that signs reads them, and it runs no one else's code.

## Releases

Versions are `X.Y.Z` (`docs/SPEC.md` 4.16). A ship that adds a feature raises the minor number (0.1.0 to 0.2.0), one with only fixes or refactors the patch number (0.1.0 to 0.1.1); 1.0.0 only when the owner says. To cut a release, once the pull request is merged and its run on `main` is green:

1. Find the merge commit on `main`: `git fetch origin && git log -1 --format=%H origin/main`.
2. Tag it and push the tag: `git tag v0.1.0 <commit> && git push origin v0.1.0`. The tag must be exactly `vX.Y.Z`, on a commit on `main` that holds its release notes (`docs/release-notes/vX.Y.Z.md`), above every other release tag (its image becomes `latest`), and with no GitHub Release of that name yet; anything else stops the image job before anything is published.
3. The tag's own CI run builds the image (the tests ran on the pull request that merged it; pushes to `main` and tags run no tests) and publishes `ghcr.io/pitslug/dosh:0.1.0`. Check it under the repository's Packages, then pull it on the server.

Do not move or reuse a tag once pushed: a version names one image. CI refuses a version already published: a moved or re-pushed tag stops the image job and nothing is overwritten. Tag a new version instead.

## Bank feed (openfeed)

Bank feeds come through openfeed (openfeed.au), an accredited Consumer Data Right recipient. Each instance registers as its own app in openfeed's developer portal, which asks for a privacy policy address and a public key. Dosh never sees bank sign-in details.

1. **Keys kept.** The bank feed keys are protected by the same keys as sign-in, so `DATA_DIR` must be a kept volume (the config folder above). Without one, Settings shows that keys cannot be made.
2. **Keys.** In Settings, Bank feed, press Set up bank feed (it asks for your password again). Settings then shows the public key two ways, each with a Copy button: its address (`https://dosh.<your domain>/.well-known/jwks.json`) and the key itself.
3. **Register the app at openfeed.** For the privacy policy, give the portal `https://pitslug.github.io/Dosh/privacy` (Settings, Bank feed shows it with Copy): one notice for every self-run copy, naming no one, so there is nothing to fill in. Read it: you are responsible for it being true of your copy. It says the data stays in your copy's database and your own backups and goes nowhere else. For the public key, choose one way:
   - **A public server.** Give the portal the key address. Open Settings through your public HTTPS address, not the published port: the address is built from the one you used, and Settings warns when it is not public or not HTTPS. openfeed must reach it from the internet over HTTPS without signing in. With Traefik as in this guide, Dosh's own router has no forward-auth (the app does its own sign-in), so nothing needs changing; a proxy with its own sign-in in front of the app must let `/.well-known/jwks.json` through. Replace keys then needs nothing more at openfeed: the address serves the new key at once.
   - **A private network (such as Tailscale), or no public address.** Copy the key and paste it into the portal instead (openfeed accepts the key set pasted as JSON). Nothing then needs to reach your server from the internet, and no reverse proxy rule is needed. After Replace keys, paste the new key into openfeed again.

Replace keys stops any bank connection made with the old ones until it is made again.

If information is accessed without permission, openfeed's developer terms require you to tell openfeed (Biza) within 48 hours, as well as the people affected and, where the law requires it, the Office of the Australian Information Commissioner. While the app is unverified openfeed allows up to 5 connected people; more needs openfeed's business verification.

### Connecting a bank

Once the app is registered at openfeed:

1. **App IDs.** In Settings, Bank feed, paste the client ID (it starts `app-`) and the App ID that openfeed's developer portal shows, and Save. Both are public; they are not secrets.
2. **HTTPS.** Open Dosh through an HTTPS address: your public one, or on a private network an HTTPS name of its own (Tailscale can give one; not yet tried with openfeed). Connecting through the plain-HTTP published port is refused, because openfeed sends your browser back to the address you started from.
3. **Connect.** As an admin, open an account's dialog (a new or existing cash account or card, or a loan you have already added), choose Connect a bank… in the Bank feed box, and agree to share at openfeed. You come back to the same dialog. Choose the bank account, a start date (it defaults to today), and Save. For an account with no transactions, Dosh writes a starting balance from the bank's current balance, dated the day before the start date. Bank rows arrive waiting for approval, like any import.
4. **Pulls.** The server pulls every linked account five minutes after start-up and every four hours after that. Sync now in the dialog pulls straight away. Only posted transactions come across; pending ones do not.
5. **When it stops.** The account's dot in the side panel turns red, and the account's page shows a red strip saying why. Its Fix… button opens the account's dialog: Reconnect for a connection openfeed no longer accepts or sharing that was stopped, a link to top up openfeed credits when they run out, or Sync now. Replacing keys or changing the client ID makes every connection need a reconnect. Budget settings lists the connections; Remove connection keeps every imported row. To revoke a grant at the bank's side, use openfeed's dashboard.

openfeed charges 1 credit per active connection per month, with 10 free (as of 7 December 2026), and nothing per pull. openfeed's portal and consent screens accept visitors from Australia only, so connect from here, not while travelling. The defaults for openfeed's addresses are right; `BANK_FEED_ISSUER`, `BANK_FEED_API` and `BANK_FEED_CONSENT` exist only for testing against another host.

**Check on your first real connection.** These are not in openfeed's documentation, and the tests assume them:

- **Card balances.** Whether a card's balance comes through negative when money is owed. Compare the starting balance Dosh writes with the card's statement.
- **Loan repayments.** Whether a repayment comes in positive on the loan, as openfeed documents for money in. Dosh takes the loan's own balance as money owed whichever sign it comes with.
- **Refresh tokens.** Whether the feed keeps working past the first day, and past the first week, without a reconnect.
- **History.** How far back the bank gives transactions. With a start date further back than that, the balance is still right, but the missing rows are folded into the starting balance, so those weeks show no spending.
- **Top up.** Where Top up should land. It opens openfeed's dashboard (`app.openfeed.au`).

## AI assistant

An administrator can let an AI assistant they use, such as Claude, read one budget and change nothing: Budget settings, AI assistant, Turn on. The key is shown once. What the assistant reads goes to the company that runs it. The address is this copy's own with `/mcp` on the end.

- **Claude Code**, on a computer that can open the address. Put your address and key in place of the two here:

  ```
  claude mcp add --transport http dosh http://127.0.0.1:5080/mcp --header "Authorization: Bearer YOUR_KEY"
  ```

  Then `/mcp` in Claude Code shows it connected.
- **Claude's website and apps** connect from Anthropic's servers, so the address has to be HTTPS, on the standard port, and reachable from the internet. At [claude.ai/customize/connectors](https://claude.ai/customize/connectors) choose Add custom connector and paste the address. Claude fills in a name of its own: change it to `Dosh`, because it can't be changed later. For the sign-in method choose API key, paste the key and send it as Authorization: Bearer. If it shows Request headers instead, choose authorization and enter `Bearer ` and then the key. A connector can't be edited: after New key, remove it and add it again.
- **A proxy with a sign-in of its own** in front of the app must let `/mcp` through without it. The key protects it.
- Over plain HTTP the key and the figures cross the network unencrypted. Use HTTPS for anything beyond this computer or a network you trust.
- An assistant can read a budget 60 times a minute.
- New key and Turn off stop the old key at once, and so does the person who made it no longer being an administrator. Changing a password or signing out everywhere does not.
- The app can hold back payees, notes and the names of pays, and does unless Include payees and notes is ticked. Names of accounts and categories are always readable.

## Logs

`docker logs` shows one line per entry, for example:

```
Dec 01 07:42:11.305 INF Started app=Dosh version=1.3.1 area=Startup
Dec 01 07:43:02.118 WRN Request refused method=POST path=/api/budgets/.../import/ynab/preview status=409 code=import-stopped ms=842 user=... trace=00-... area=Requests
```

The example compose files keep at most about 100 MB of log for each container, the newest, so a run of refused requests cannot fill the disk.

A refused request's `trace` is the `traceId` in the error the browser received, so the two can be matched. `LOG_LEVEL` (`trace`, `debug`, `information`, `warning`, `error`; default `information`) sets how much is written, and `LOG_FORMAT=json` writes one JSON object per line instead. Logs never contain amounts, names, memos, tokens, passwords or query strings. Details are in `docs/SPEC.md` section 6.1.

## Before exposing it to the internet

- **Pin `TRUSTED_PROXIES`.** Left unset, the app believes forwarded headers from any private address, so anything on your network that can reach the app directly can claim to be any visitor (the start-up "Trusted proxies" line then shows the default ranges, with a warning after it, at every start). Set it to the reverse proxy's own fixed address as the app sees it, not to a whole Docker network: traffic to the published port arrives from that network's gateway address, so a whole-network value would believe forwarded headers from anyone who can reach that port (published on `127.0.0.1`, as in the example, anything on the server itself; published on every interface, anyone on your network). Give the proxy container a fixed address on the network and name that. When an address that is not trusted sends forwarded headers, the app logs a warning with that address (never the header values), once per address and for at most 20 addresses per run, so a wrong value shows up in the log. A malformed value (`172.18.0.5/16` included: a range is written by its first address), or one with no entries at all such as `,`, stops start-up with an error line naming `TRUSTED_PROXIES`.
- **The published port is a fallback.** A published port is plain HTTP, so over your home network the password and the session cross it unencrypted. It is reachable by anything that can reach the host, and Docker's published ports bypass host firewalls such as ufw. So `deploy/compose.traefik.yml` publishes `DOSH_PORT` on `127.0.0.1` only: from the server itself, or through an SSH tunnel (`ssh -L 8080:127.0.0.1:<DOSH_PORT> <server>`), you can still sign in with a password when the proxy is down. Remove `127.0.0.1:` only if you want that fallback from the rest of your network. The session cookie is marked Secure only on HTTPS requests, which is what lets that work.
- **Give Dosh a host name of its own, and use HTTPS.** A browser sends the session cookie to every service on the same host name or address, whatever its port, so another service there could read it.
- **Name the addresses Dosh answers to.** Left alone, the app answers whatever host name a request gives; a proxy that passes on only your own names already deals with that. To have the app check as well, set `AllowedHosts` to every name or address people open it at, separated by semicolons, without `https://` or a port: `AllowedHosts: "budget.example.org;localhost"`. Keep `localhost` in the list, or the image's own health check is refused and the container is marked unhealthy. If your proxy sends the app a host name of its own, list that too.
- **Single sign-on needs HTTPS.** Over plain HTTP the app refuses to start a single-sign-on round trip and says "Single sign-on needs HTTPS", except on `localhost`. If you see that message through the proxy, the proxy is not in `TRUSTED_PROXIES`.
- **Behind a content delivery network,** the sign-in limits see the network's addresses, not your visitors', unless both the proxy and `TRUSTED_PROXIES` trust that network's published address ranges. Without that, one busy visitor can use up the limit for everyone coming through the same edge.
- **Treat the proxy's access logs as sensitive.** A single-sign-on return address carries a one-time code and state in its query string. They cannot be used on their own (redeeming the code needs the app's client secret and a value only the app holds), but keep those logs private and short-lived.
