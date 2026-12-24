#!/usr/bin/env bash
# Runs the README's Docker commands ("Deploy with Docker"), then docs/DEPLOY.md's "If you are locked out", against an
# image built here, so instructions a newcomer follows word for word are known to work. Usage: readme-docker.sh <image>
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
for line in '(umask 077; echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env)' 'docker compose up -d' \
  '(umask 077; docker compose exec -T db pg_dump -U dosh dosh > dosh-backup-$(date +%F).sql)' 'docker compose stop dosh' \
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
(umask 077; echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env)
[ "$(stat -c %a .env)" = 600 ] || { echo "::error::Other users can read the .env the README makes."; exit 1; }
docker compose up -d
answers
[ "$(setup_needed)" = '"needsSetup":true' ] || { echo "::error::A new install did not offer the set-up screen."; exit 1; }
# Only a built image shows whether every file of the phone version reached it (docs/SPEC.md 4.44).
bash "$root/.github/scripts/phone-served-check.sh" http://localhost:8080

# A row of our own in the database shows that the restore brings back what the backup held, not an empty database.
marker() { docker compose exec -T db psql -qtA -U dosh dosh -c "$1"; }
marker 'CREATE TABLE readme_check (n int); INSERT INTO readme_check VALUES (7);'
backup="dosh-backup-$(date +%F).sql"
(umask 077; docker compose exec -T db pg_dump -U dosh dosh > "$backup")
[ "$(stat -c %a "$backup")" = 600 ] || { echo "::error::Other users can read the backup the README makes."; exit 1; }
marker 'DELETE FROM readme_check;'

docker compose stop dosh
docker compose exec -T db dropdb -U dosh dosh
docker compose exec -T db createdb -U dosh dosh
docker compose exec -T db psql -q -v ON_ERROR_STOP=1 --single-transaction -U dosh dosh < "$backup"
docker compose start dosh
answers
[ "$(marker 'SELECT n FROM readme_check;')" = 7 ] || { echo "::error::The restored database does not hold what was backed up."; exit 1; }
echo "The README's Docker instructions work."

# "If you are locked out" (docs/DEPLOY.md): its own command makes the file, and the password in it then signs in.
post() { curl -fsS -o /dev/null -H 'X-Requested-With: fetch' -H 'Content-Type: application/json' -d "$2" "http://localhost:8080/api/auth/$1"; }
post setup '{"username":"readme","displayName":"Readme","password":"the-forgotten-one"}'
make_reset=$(grep -o "docker compose run --rm --no-deps --entrypoint sh dosh -c '.*'" "$root/docs/DEPLOY.md") \
  || { echo "::error::docs/DEPLOY.md no longer says how to make reset.txt."; exit 1; }
grep -qF 'AUTH_RESET_ADMIN_PASSWORD_FILE: /config/reset.txt' "$root/docs/DEPLOY.md" \
  || { echo "::error::docs/DEPLOY.md no longer names /config/reset.txt."; exit 1; }
# -T, since nothing here is a terminal; the rest is word for word.
printf 'readme\nthe-new-one-typed\n' | eval "${make_reset/run --rm/run --rm -T}"
[ "$(docker compose exec -T dosh stat -c %a /config/reset.txt)" = 600 ] || { echo "::error::Other users can read reset.txt."; exit 1; }
[ "$(docker compose exec -T dosh sh -c 'wc -l < /config/reset.txt')" -eq 3 ] || { echo "::error::reset.txt is not three lines."; exit 1; }
printf 'services:\n  dosh:\n    environment:\n      AUTH_RESET_ADMIN_PASSWORD_FILE: /config/reset.txt\n' > docker-compose.override.yml
docker compose up -d dosh
answers
post login '{"username":"readme","password":"the-new-one-typed"}' || { echo "::error::The password in reset.txt does not sign in."; exit 1; }
docker compose exec -T dosh rm /config/reset.txt
rm docker-compose.override.yml
docker compose up -d dosh
answers
echo "The guide's way back in works."
