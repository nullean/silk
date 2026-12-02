#!/usr/bin/env bash
# Regenerates docs/images/brand/png/* from the SVGs in docs/images/brand with headless Chrome (transparent background, fonts
# from Google Fonts, so it needs the network). The PNGs are committed; run this only after changing a brand SVG.
#
#   scripts/brand-png.sh            uses CHROME, or Google Chrome on macOS, or google-chrome / chromium on the PATH
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
brand="$root/docs/images/brand"
out="$brand/png"
chrome="${CHROME:-}"
if [[ -z "$chrome" ]]; then
  for c in "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" google-chrome chromium chromium-browser; do
    if [[ -x "$c" ]] || command -v "$c" >/dev/null 2>&1; then chrome="$c"; break; fi
  done
fi
[[ -n "$chrome" ]] || { echo "brand-png: no Chrome found; set CHROME" >&2; exit 2; }
mkdir -p "$out"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

fonts='<link href="https://fonts.googleapis.com/css2?family=JetBrains+Mono:wght@400;700&family=Space+Grotesk:wght@500;700&display=swap" rel="stylesheet">'

# shot <html body> <width> <height> <output png> [background css]
shot() {
  local html="$tmp/page-$4.html"
  printf '<!doctype html><meta charset="utf-8">%s<style>html,body{margin:0;padding:0;background:%s}svg{display:block}</style>%s' \
    "$fonts" "${5:-transparent}" "$1" > "$html"
  "$chrome" --headless=new --disable-gpu --hide-scrollbars --default-background-color=00000000 \
    --force-device-scale-factor=1 --window-size="$2,$3" --virtual-time-budget=8000 \
    --screenshot="$out/$4" "file://$html" >/dev/null 2>&1
  [[ -s "$out/$4" ]] || { echo "brand-png: $4 was not written" >&2; exit 1; }
  echo "brand-png: $4"
}

# the mark at each size
for size in 32 180 512; do
  svg="$(sed "s/width=\"96\" height=\"96\"/width=\"$size\" height=\"$size\"/" "$brand/mark.svg")"
  shot "$svg" "$size" "$size" "mark-$size.png"
done

# the lockup, for a dark background (light text) and for a light one (dark text), at twice the SVG's size
for variant in lockup:#f7f3ea lockup-light:#0b0a08; do
  name="${variant%%:*}"; color="${variant##*:}"
  svg="$(sed "s/width=\"276\" height=\"96\"/width=\"552\" height=\"192\"/; s/fill=\"currentColor\"/fill=\"$color\"/" "$brand/lockup.svg")"
  shot "$svg" 552 192 "$name.png"
done

# the social card, 1200x630
mark="$(sed 's/width="96" height="96"/width="168" height="168"/' "$brand/mark.svg")"
card="<div style=\"width:1200px;height:630px;box-sizing:border-box;padding:84px 96px;background:#0b0a08;color:#f7f3ea;display:flex;flex-direction:column;justify-content:center;gap:28px;font-family:'Space Grotesk',sans-serif\">
<div style=\"display:flex;align-items:center;gap:40px\">$mark<span style=\"font:700 132px/1 'JetBrains Mono',monospace\">silk</span></div>
<div style=\"font-weight:700;font-size:56px;line-height:1.15;max-width:960px\">Evaluate MCP servers and agent skills with the <span style=\"color:#a78bfa\">real agent</span></div>
<div style=\"font:400 28px/1.3 'JetBrains Mono',monospace;color:#a39b8d\">checks that are facts · a judge that quotes its evidence</div>
</div>"
shot "$card" 1200 630 "social-card.png" "#0b0a08"
