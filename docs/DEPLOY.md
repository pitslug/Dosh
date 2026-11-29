# Deploying

One image, `ghcr.io/pitslug/dosh`, plus Postgres. The image is built and published by GitHub Actions on every push to `main`. The compose file is `deploy/compose.traefik.yml`.

## What the app needs

| Setting | Meaning |
|---|---|
| `DB_HOST`, `DB_PORT`, `DB_NAME`, `DB_USER`, `DB_PASSWORD` | Postgres connection. Migrations run at start-up. |
| `APP_NAME` | Display name, default "Dosh". |
| `AUTH_PASSWORD_ENABLED` | `true` (default) or `false`. |
| `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` | Single sign-on. On when the issuer and client id are both set. |
| `OIDC_SCOPES` | Default `openid profile email`. |
| `OIDC_LABEL` | Text on the sign-on button. |
| `OIDC_AUTO_CREATE` | Default `false`. When `true`, anyone the provider lets use this client gets an account. |
| `TRUSTED_PROXIES` | Addresses or CIDR ranges whose forwarded headers are believed. Default: loopback and the private IPv4 ranges. |
| `DATA_DIR` | Where sign-in keys are kept. Default `/config`. Must be writable. |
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

4. **Variables.** Add to the stack's `.env`: `DOSH_PORT` (a free host port) and `DOSH_OIDC_CLIENT_ID`.

5. **Folders.** Create `$DATADIR/dosh/config` and `$DATADIR/dosh/db`. The config folder must be writable by `PUID:PGID`.

6. **Compose.** Copy `deploy/compose.traefik.yml` to `compose/dosh.yml`, add it to the root file's `include:` list, and add the two secrets to the root `secrets:` block if your set-up needs them declared there as well.

7. **Start.**

   ```
   docker compose -f slugworx-docker.yml up -d dosh-db dosh
   ```

8. **First user.** Open the site. With password sign-in enabled it shows a one-time set-up screen: create your user there. Single sign-on is refused until that is done, so nobody at the identity provider can claim the instance first. Once single sign-on works you can set `AUTH_PASSWORD_ENABLED` to `"false"`.

## Things to know

- **A second single-sign-on user.** There is no invitation flow yet. Either keep `OIDC_AUTO_CREATE: "true"` with the client restricted at the provider, or add the person under Settings with a password.
- **Backups.** Everything is in the Postgres volume (`$DATADIR/dosh/db`). `$DATADIR/dosh/config` holds only the keys that sign session cookies; losing it signs everyone out and nothing more. A file-level copy of a running Postgres data directory is not a reliable backup: use `pg_dump` (`docker exec dosh-db pg_dump -U dosh dosh > dosh.sql`) or stop the container first.
- **Updating.** `docker compose pull dosh && docker compose up -d dosh`. Migrations apply on start. Take a `pg_dump` first.
- **Before exposing it to the internet,** read the sign-in items in `TODO.md`.
