# Deploying

One image, `ghcr.io/pitslug/dosh`, plus Postgres. The image is built and published by GitHub Actions on every push to `main`. The compose file is `deploy/compose.traefik.yml`.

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
| `TRUSTED_PROXIES` | Addresses or CIDR ranges whose forwarded headers are believed. Default: loopback, the private IPv4 ranges and `fc00::/7`, with a warning at start-up. Set it to your reverse proxy's address (see "Before exposing it to the internet"). A malformed value stops start-up. |
| `DATA_DIR` | Where sign-in keys are kept. Default `/config`. Must be writable by the app and by nobody else. |
| `TZ` | Time zone, used for "today". |

Any setting can be given as `NAME_FILE` pointing to a file, which is how secrets are passed.

The container listens on 8080, runs as a non-root user, and answers `GET /api/health`.

## First deployment behind Traefik

1. **Registry access.** The repository is private, so the image is too. On the server, sign in once with a GitHub personal access token that has only `read:packages`:

   ```
   docker login ghcr.io -u pitslug
   ```

2. **Secrets.** Create two files in `$SECRETSDIR`, each holding one value and nothing else:
   - `dosh_db_password`: a long random password for the database.
   - `dosh_oidc_client_secret`: the client secret from the identity provider (step 3). If you are not using single sign-on yet, put any placeholder in it and leave `OIDC_ISSUER` unset.

3. **Identity provider.** Create an OIDC client for the app:
   - Callback URL: `https://dosh.<your domain>/signin-oidc`
   - Restrict who may use the client (a group) if `OIDC_AUTO_CREATE` is `true`.
   - Put the client id in `.env` as `DOSH_OIDC_CLIENT_ID` and the secret in the file from step 2.

4. **Variables.** Add to the stack's `.env`: `DOSH_PORT` (a free host port), `DOSH_OIDC_CLIENT_ID` and `DOSH_TRUSTED_PROXIES` (the reverse proxy's fixed address as the app sees it, not the Docker network; see "Before exposing it to the internet"). The compose file requires it: without it `docker compose` stops with a message instead of starting the app on the wide default.

5. **Folders.** Create `$DATADIR/dosh/config` and `$DATADIR/dosh/db`. The config folder must be writable by `PUID:PGID` and by nobody else: `chmod 700 $DATADIR/dosh/config`. It holds the sign-in keys (see "Things to know").

6. **Compose.** Copy `deploy/compose.traefik.yml` to `compose/dosh.yml`, add it to the root file's `include:` list, and add the two secrets to the root `secrets:` block if your set-up needs them declared there as well.

7. **Start.**

   ```
   docker compose -f slugworx-docker.yml up -d dosh-db dosh
   ```

8. **First user.** Open the site. With password sign-in enabled it shows a one-time set-up screen: create your user there. Single sign-on is refused until that is done, so nobody at the identity provider can claim the instance first. Once single sign-on works you can set `AUTH_PASSWORD_ENABLED` to `"false"`. If password sign-in is off and single sign-on is not set up, the app refuses to start: an error line just above the final one (the general start-up failure) says there is no way to sign in and names `AUTH_PASSWORD_ENABLED`.

## Setting up sign-in in the app

Password sign-in and single sign-on can be set up under Settings, "Signing in", by an administrator. Anything set in the container's environment wins and shows there as "Set by the server's configuration"; leave the `OIDC_*` variables and `AUTH_PASSWORD_ENABLED` out of the compose file if you would rather manage them in the app.

- The client secret is stored encrypted, using keys kept in `$DATADIR/dosh/config`. If that folder is lost, enter the secret again.
- Changes that affect who can get in (the provider, the secret, turning password sign-in off, adding people, setting passwords) ask for your password again.
- Password sign-in cannot be turned off until single sign-on works and your own account is connected to it.
- **Adding another person:** add them under "People" with a temporary password. They sign in with it, open Settings, "My sign-in", and choose "Connect single sign-on". With that, automatic account creation can stay off.

## If you are locked out

Create a file containing two lines, a username and a new password, somewhere only the server's owner can write. Point `AUTH_RESET_ADMIN_PASSWORD_FILE` at it and restart. That existing user is given the password, made an administrator, and password sign-in is turned on. Then remove the variable and the file. Anyone who can write to that path can become an administrator, so do not put it on a shared volume.

## Things to know

- **Backups.** Everything is in the Postgres volume (`$DATADIR/dosh/db`). `$DATADIR/dosh/config` holds the keys that sign session cookies and encrypt a client secret saved in the app; losing it signs everyone out and means entering that secret again, and nothing more. A file-level copy of a running Postgres data directory is not a reliable backup: use `pg_dump` (`docker exec dosh-db pg_dump -U dosh dosh > dosh.sql`) or stop the container first.
- **The config folder is a secret.** Anyone with a copy of `$DATADIR/dosh/config` and a database dump has full access to the instance: together they are enough to make a working session for anyone. Keep it out of backups that others can read, or keep those backups as carefully as the database itself. On Linux the app makes its key files readable by its own user only; the start-up "Data directory" line says whether they are, and a warning follows if they are not.
- **Updating.** `docker compose pull dosh && docker compose up -d dosh`. Migrations apply on start. Take a `pg_dump` first.
- **Building the image yourself.** The web client is built with `npm run build` in `src/web` (the Dockerfile does this). The build refuses to include the invented development data: `vite build` stops with an error when `VITE_USE_FIXTURES` is `true` (which `--mode fixtures` sets), and `scripts/check-no-fixtures.mjs` then fails the build if any fixture text reached `dist`. `npm run dev:fixtures` is for trying the client without the API and is never deployed.
- **The update for needs by a date (`NeedsByDate`) is one-way: back up first** (`docker exec dosh-db pg_dump -U dosh dosh > dosh-before-needs.sql`). Its migration drops every link from a transaction to a bill or pay and the account a bill or pay named; there is no way back except restoring that dump. Afterwards there are no overdue entries, no "Paid up to", no expected rows in the register and no "Matches" notes; existing needs by a date become top up. A month that asked for overdue dates asks only for its own; apart from that, and a start date part-way through a cycle, the only change in a month's Needed is that spending on the line since its cycle began no longer counts against it. Week and Fortnight figures now show what is still to allocate this month, so they fall as you allocate. Undo history from before the update is gone. A local sqlite database used for development (for example `.devdata/dev.db`) is never altered: delete it and let the app make a new one. Details: `docs/SPEC.md` 4.15, "Upgrade".
- **The update that keeps a loan's schedule only in its repayment need (`LoanScheduleHeldOnce`): back up first** (`docker exec dosh-db pg_dump -U dosh dosh > dosh-before-loan-schedule.sql`). A loan's next repayment is then kept in one place: its repayment need when it has one (the date stored with its terms is cleared), otherwise its terms, as before. Nothing changes for a loan with a weekly, fortnightly or monthly need or no need. A closed loan, or one whose repayment need you switched off, now shows that need's own next date instead of an older stored one. A local sqlite database used for development is never altered: delete it. Details: `docs/SPEC.md` 4.8.
- **The update that adds server-side sessions** signs everyone out once: sessions made before it are not recorded on the server, so their cookies stop working. Sign in again.
- **Signing out** ends that session on the server, so a copied cookie stops working too. "Sign out everywhere", in your own account under Settings, People, ends every session you have, on every device. A session lasts 30 days from its last use and never more than 90 days from sign-in.

## Before exposing it to the internet

- **Pin `TRUSTED_PROXIES`.** Left unset, the app believes forwarded headers from any private address, so anything on your network that can reach the app directly can claim to be any visitor (the start-up "Trusted proxies" line then shows the default ranges, with a warning after it, at every start). Set it to the reverse proxy's own fixed address as the app sees it, not to a whole Docker network: traffic to the published LAN port can arrive from that network's gateway address, so a whole-network value would believe forwarded headers from anyone on your LAN. Give the proxy container a fixed address on the network and name that. When an address that is not trusted sends forwarded headers, the app logs a warning with that address (never the header values), once per address and for at most 20 addresses per run, so a wrong value shows up in the log. A malformed value, or one with no entries at all such as `,`, stops start-up with an error line naming `TRUSTED_PROXIES`.
- **The LAN port is a fallback.** `DOSH_PORT` stays published so you can sign in with a password over plain HTTP on your own network when the proxy is down. The session cookie is marked Secure only on HTTPS requests, which is what lets that work.
- **Single sign-on needs HTTPS.** Over plain HTTP the app refuses to start a single-sign-on round trip and says "Single sign-on needs HTTPS", except on `localhost`. If you see that message through the proxy, the proxy is not in `TRUSTED_PROXIES`.
- **Behind a content delivery network,** the sign-in limits see the network's addresses, not your visitors', unless both the proxy and `TRUSTED_PROXIES` trust that network's published address ranges. Without that, one busy visitor can use up the limit for everyone coming through the same edge.
- **Treat the proxy's access logs as sensitive.** A single-sign-on return address carries a one-time code and state in its query string. They cannot be used on their own (redeeming the code needs the app's client secret and a value only the app holds), but keep those logs private and short-lived.
