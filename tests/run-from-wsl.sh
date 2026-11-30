#!/usr/bin/env bash
# Runs the end-to-end tests from WSL using the Windows installs of Node.js, Edge and Firefox
# (headless; nothing touches your normal browser profiles). Screenshots: build/e2e-shots/.
#   tests/run-from-wsl.sh                  both browsers, offline suite
#   tests/run-from-wsl.sh firefox          one browser
#   tests/run-from-wsl.sh --live [browser] real websites from tests/live-sites.json (needs internet)
set -uo pipefail
cd "$(dirname "$0")/.."
NODE="/mnt/c/Program Files/nodejs/node.exe"
EDGE='C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
FIREFOX='C:\Program Files\Mozilla Firefox\firefox.exe'
EXTRA=()
if [ "${1:-}" = "--live" ]; then EXTRA=(--live); shift; fi
[ -d tests/vendor ] || node tests/fetch-players.mjs || exit 1
RUN="$(wslpath -w "$PWD/tests/e2e/run.mjs")"
status=0
for b in ${1:-chromium firefox}; do
  exe=$EDGE; [ "$b" = firefox ] && exe=$FIREFOX
  echo "=================== $b"
  (cd /mnt/c && "$NODE" "$RUN" --browser "$b" --exe "$exe" "${EXTRA[@]}") || status=1
done
exit $status
