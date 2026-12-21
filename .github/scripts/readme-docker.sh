#!/usr/bin/env bash
# Runs the README's Docker commands ("Deploy with Docker") against an image built here, so instructions a
# newcomer follows word for word are known to work. Usage: readme-docker.sh <image>
set -euo pipefail

image="$1"
root="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
cp "$root/deploy/docker-compose.yml" "$work/docker-compose.yml"
cd "$work"
trap 'code=$?; if [ $code -ne 0 ]; then docker compose logs --tail 60 || true; fi; docker compose down -v >/dev/null 2>&1 || true; exit $code' EXIT

# The compose file the README shows is the one people download.
sed -n '/^```yaml$/,/^```$/p' "$root/README.md" | sed '1d;$d' | diff - "$root/deploy/docker-compose.yml" \
  || { echo "::error::The docker-compose.yml shown in the README differs from deploy/docker-compose.yml."; exit 1; }

# The commands below must be the README's own.
for line in 'echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env' 'docker compose up -d' \
  'docker compose exec -T db pg_dump -U dosh dosh > dosh-backup-$(date +%F).sql' 'docker compose stop dosh' \
  'docker compose exec -T db dropdb -U dosh dosh' 'docker compose exec -T db createdb -U dosh dosh' \
  'docker compose exec -T db psql -q -v ON_ERROR_STOP=1 --single-transaction -U dosh dosh < dosh-backup-' 'docker compose start dosh'; do
  grep -qF "$line" "$root/README.md" || { echo "::error::The README no longer says: $line"; exit 1; }
done

answers() {
  for _ in $(seq 1 60); do
    if curl -fsS http://localhost:8080/api/health >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  echo "::error::Dosh did not answer on port 8080."; return 1
}
setup_needed() { curl -fsS http://localhost:8080/api/auth/config | grep -o '"needsSetup":[a-z]*'; }

docker tag "$image" ghcr.io/pitslug/dosh:latest
echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env
docker compose up -d
answers
[ "$(setup_needed)" = '"needsSetup":true' ] || { echo "::error::A new install did not offer the set-up screen."; exit 1; }

# The image's own HEALTHCHECK, run as written inside the running app (it uses bash's /dev/tcp; the image has no curl).
probe=$(docker image inspect --format '{{json .Config.Healthcheck.Test}}' "$image" \
  | python3 -c 'import json, sys; t = json.load(sys.stdin); assert t[:3] == ["CMD", "bash", "-c"], t; print(t[3])')
docker compose exec -T dosh bash -c "$probe" || { echo "::error::The image's health check fails on a running app."; exit 1; }

# A row of our own in the database shows that the restore brings back what the backup held, not an empty database.
marker() { docker compose exec -T db psql -qtA -U dosh dosh -c "$1"; }
marker 'CREATE TABLE readme_check (n int); INSERT INTO readme_check VALUES (7);'
backup="dosh-backup-$(date +%F).sql"
docker compose exec -T db pg_dump -U dosh dosh > "$backup"
marker 'DELETE FROM readme_check;'

docker compose stop dosh
docker compose exec -T db dropdb -U dosh dosh
docker compose exec -T db createdb -U dosh dosh
docker compose exec -T db psql -q -v ON_ERROR_STOP=1 --single-transaction -U dosh dosh < "$backup"
docker compose start dosh
answers
[ "$(marker 'SELECT n FROM readme_check;')" = 7 ] || { echo "::error::The restored database does not hold what was backed up."; exit 1; }
echo "The README's Docker instructions work."
