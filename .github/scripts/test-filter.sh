#!/usr/bin/env bash
# Prints the dotnet test filter for one share of a split test run (CI, 13 December 2026: one runner took 50 minutes
# for the Postgres run, so the run is split across runners that start together). Tested by test-filter.test.sh.
#
#   test-filter.sh <share> <total> "<namespaces>;<namespaces>;..."
#
# Each named share is a list of API test namespaces (Budgeting.Api.Tests.<name>), separated from the next share by ';'.
# The share after the last named one takes everything the named shares leave (other projects included), so a new
# namespace, or a name spelt wrongly here, still runs in that last share. <total> is the number of shares the CI matrix
# runs: it must be the named shares plus one, or the last share (or a named one) would have no runner and its tests
# would silently not run.
set -euo pipefail

share="$1"
total="$2"
IFS=';' read -r -a named <<< "$3"
count=${#named[@]}

if (( count == 0 )); then
  echo "There are no named shares." >&2
  exit 1
fi
for list in "${named[@]}"; do
  if [[ -z "${list// /}" ]]; then
    echo "A named share lists no namespace." >&2
    exit 1
  fi
done
if ! [[ "$total" =~ ^[0-9]+$ ]] || (( total != count + 1 )); then
  echo "The matrix runs $total shares, but there are $count named shares and the rest: it must run $((count + 1))." >&2
  exit 1
fi
if ! [[ "$share" =~ ^[0-9]+$ ]] || (( share < 1 || share > total )); then
  echo "Share $share does not exist: there are $total shares." >&2
  exit 1
fi

clauses=()
if (( share <= count )); then
  for name in ${named[share - 1]}; do clauses+=("FullyQualifiedName~Budgeting.Api.Tests.$name."); done
  (IFS='|'; echo "${clauses[*]}")
else
  for list in "${named[@]}"; do
    for name in $list; do clauses+=("FullyQualifiedName!~Budgeting.Api.Tests.$name."); done
  done
  (IFS='&'; echo "${clauses[*]}")
fi
