#!/usr/bin/env bash
# Checks the phone version a running server serves (docs/SPEC.md 4.44): the page, its manifest and icons, its script, and every
# file the script names. A published server has lost files the export held (its fonts), which a check of the export cannot see.
# Usage: phone-served-check.sh <server address>, for example http://localhost:8080
set -euo pipefail

server="${1:?Usage: phone-served-check.sh <server address>}"
fail=0
# Each address must answer 200 itself: a page sent in place of a missing file would be 200 too, so its type is looked at.
served() {
  local answer
  answer="$(curl -sS -o /dev/null -w '%{http_code} %{content_type}' "$server$1")"
  case "$answer" in
    "200 text/html"*) echo "::error::$1 answered with a page, not the file."; fail=1 ;;
    "200 "*) ;;
    *) echo "::error::$1 answered $answer."; fail=1 ;;
  esac
}

page="$(curl -fsS "$server/phone/")"
scripts="$(printf '%s' "$page" | grep -oE 'src="/phone/[^"]+\.js"' | sed 's/^src="//;s/"$//')" || true
[ -n "$scripts" ] || { echo "::error::The phone version's page names no script."; exit 1; }
for path in $(printf '%s' "$page" | grep -oE 'href="/phone/[^"]+"' | sed 's/^href="//;s/"$//') $scripts; do served "$path"; done

fonts=0
for script in $scripts; do
  for path in $(curl -fsS "$server$script" | grep -oE '"/phone/assets/[^"]+"' | tr -d '"' | sort -u); do
    served "$path"
    case "$path" in *.ttf) fonts=$((fonts + 1)) ;; esac
  done
done
[ "$fonts" -gt 0 ] || { echo "::error::The phone version's script names no font."; fail=1; }

[ "$fail" = 0 ] && echo "The phone version is served whole ($fonts fonts)."
exit "$fail"
