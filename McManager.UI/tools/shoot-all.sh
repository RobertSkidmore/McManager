#!/usr/bin/env bash
# Render every screen: full-screen 1920 (light+dark), 1440 window (light), phone (light+dark); then contact sheets.
set -u
cd "$(dirname "$0")/.."
rm -rf shots sheets
cap() { systemd-run --user --scope -q -p MemoryMax=10G -p MemorySwapMax=0 "$@"; }
cap node tools/shots.mjs --theme both --size 1920x1080 --out shots/full
cap node tools/shots.mjs --theme light --size 1440x900 --out shots/window
cap node tools/shots.mjs --theme both --phone --out shots
for d in shots/full/light shots/full/dark shots/window/light shots/phone-light shots/phone-dark; do
  python3 tools/sheets.py "$d" "sheets/${d#shots/}" >/dev/null
done
echo DONE
