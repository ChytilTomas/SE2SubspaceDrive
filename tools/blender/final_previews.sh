#!/usr/bin/env bash
# Final preview set of both generators, rendered from the exported game-ready assets (FBX + baked PNGs in mod/), after the full
# bake and a passing SDK check (tools/sdk-check.ps1). Layout and names: planning/ART_STANDARDS.md "Preview folders".
#   tools/blender/final_previews.sh [out-dir=planning/previews/final]
set -euo pipefail
cd "$(dirname "$0")/../.."
F=${1:-planning/previews/final}
B=${BLENDER:-"/c/Program Files/Blender Foundation/Blender 5.3/blender.exe"}
R() { "$B" -b --factory-startup --python tools/blender/render_game.py -- "$@"; }
P=planning/previews
TMP="$F/.tmp"; mkdir -p "$F"/{standard,capital,comparison,details} "$TMP"
VIEWS=front,rear,left,right,top,bottom,front-34,rear-34
R --views $VIEWS --out "$F/standard" --prefix standard- > "$TMP/std.log" 2>&1
R --variant Capital --views $VIEWS --out "$F/capital" --prefix capital- > "$TMP/cap.log" 2>&1
R --pair --out "$TMP" > "$TMP/pair.log" 2>&1
mv "$TMP/pair-game-pair.png" "$F/comparison/standard-capital-front-34.png"
mv "$TMP/pair-game-pair-rear.png" "$F/comparison/standard-capital-rear-34.png"
# close-ups (default prefixes, so compare_closeups.py finds them), then montages against the sheet regions
R --close --out "$TMP" > "$TMP/std-cu.log" 2>&1
R --variant Capital --close --out "$TMP" > "$TMP/cap-cu.log" 2>&1
python tools/blender/compare_closeups.py "$TMP" "$TMP" > /dev/null
for f in "$TMP"/std-game-cu-*.png; do n=$(basename "$f" .png); mv "$f" "$F/details/standard-${n#std-game-cu-}.png"; done
for f in "$TMP"/cap-game-cu-*.png; do n=$(basename "$f" .png); mv "$f" "$F/details/capital-${n#cap-game-cu-}.png"; done
mv "$TMP/compare-capital-connections.png" "$F/details/capital-vs-sheet-connections.png"
mv "$TMP/compare-capital-detailing-connections.png" "$F/details/capital-vs-sheet-detailing.png"
mv "$TMP/compare-standard-connections.png" "$F/details/standard-vs-sheet-connections.png"
mv "$TMP/compare-standard-detailing-connections.png" "$F/details/standard-vs-sheet-detailing.png"
# matched comparisons with the original references: <generator>-vs-<reference>-<view>.png
C="python tools/blender/compare_concept.py"
cmp() { $C "$1" "$2" "$F/comparison/$3.png" "$4" "--crop=$5" > /dev/null; }
cmp $P/ref-standard-concept.png "$F/standard/standard-front-34.png" standard-vs-concept-front-34 "FRONT 3/4" 20,330,580,900
cmp $P/ref-standard-concept.png "$F/capital/capital-front-34.png" capital-vs-concept-front-34 "FRONT 3/4" 610,0,1510,930
cmp $P/ref-standard-concept.png "$F/comparison/standard-capital-front-34.png" standard-capital-vs-concept-front-34 "both, FRONT 3/4" 0,0,1536,940
for v in "front 60,45,540,495" "right 570,45,970,495" "rear 1000,45,1520,495" "left 30,535,510,970" "top 530,535,990,965" "bottom 1010,535,1520,965"; do
  set -- $v; cmp $P/ref-standard-sheet.png "$F/standard/standard-$1.png" "standard-vs-sheet-$1" "${1^^}" "$2"
done
for v in "front 20,85,530,530" "right 545,85,990,530" "rear 1005,85,1520,530" "left 20,570,530,1010" "top 545,570,990,1010" "bottom 1005,570,1520,1010"; do
  set -- $v; cmp $P/ref-capital-sheet.png "$F/capital/capital-$1.png" "capital-vs-sheet-$1" "${1^^}" "$2"
done
rm -rf "$TMP"
ls -R "$F"
