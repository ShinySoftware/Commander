#!/usr/bin/env bash
# Puts the website together in one folder: the pages here, the docs (docs/build.py turns docs/pages into docs/*.html),
# plus the README's screenshots, the app icon and the ShinySoft logo, which live elsewhere in the repo so there's one copy of each. downloads.json, the releases the
# Download buttons offer, goes in when tools/website-downloads.py has written it; without it the buttons keep their
# links to GitHub's latest release.
#
#   website/build.sh <out-dir>     assemble (the Pages workflow uses this)
#   website/build.sh --serve       assemble into a temp folder and serve it on http://localhost:8080
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"

assemble() {
    local out="$1"
    rm -rf "$out"
    mkdir -p "$out/screenshots"
    cp "$HERE"/index.html "$HERE"/styles.css "$HERE"/site.js "$HERE"/downloads.js "$HERE"/social-card.png "$out/"
    if [[ -f "$HERE/downloads.json" ]]; then cp "$HERE/downloads.json" "$out/"; fi
    cp "$ROOT"/docs/screenshots/*.png "$out/screenshots/"
    cp "$ROOT"/src/ShinyCommander.Shared/Resources/AppIcon/appicon.png "$out/appicon.png"
    cp "$ROOT"/art/shinysoft-logo.png "$out/shinysoft-logo.png"
    python3 "$HERE/docs/build.py" "$out/docs"
}

if [[ "${1:-}" == "--serve" ]]; then
    out="$(mktemp -d)/site"
    assemble "$out"
    echo "serving $out on http://localhost:8080 (Ctrl+C to stop)"
    cd "$out" && exec python3 -m http.server 8080
fi

assemble "${1:?usage: website/build.sh <out-dir> | --serve}"
echo "website assembled in $1"
