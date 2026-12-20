#!/usr/bin/env bash
# One visual iteration of the Standard generator (Git Bash / any POSIX shell; Claude Code or Codex):
#   tools/blender/preview.sh <out-dir> [texture-res=1024] [extra render args, e.g. --clay]
# bake (gen_standard.py) -> export (make-generator-models.cjs) -> render the exported FBX -> matched comparisons:
#   cmp-34.png (concept three-quarter), cmp-front.png and cmp-side.png (six-view sheet FRONT / RIGHT SIDE panels).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=$1; RES=${2:-1024}; shift $(( $# > 1 ? 2 : 1 )) || true
B=${BLENDER:-"/c/Program Files/Blender Foundation/Blender 5.3/blender.exe"}
mkdir -p "$OUT"
"$B" -b --factory-startup --python tools/blender/gen_standard.py -- --res "$RES" > "$OUT/gen.log" 2>&1 || { tail -20 "$OUT/gen.log"; exit 1; }
grep "game triangles" "$OUT/gen.log"
for try in 1 2 3; do   # Windows sometimes holds a just-written file for a moment (EBUSY/UNKNOWN): retry
  node mod/make-generator-models.cjs > "$OUT/export.log" 2>&1 && break
  [ $try = 3 ] && { grep -v "^    at" "$OUT/export.log" | head -8; exit 1; }; sleep 2
done
grep "^Standard" "$OUT/export.log" | cut -c1-400
"$B" -b --factory-startup --python tools/blender/render_game.py -- --quick --views concept,front,right --out "$OUT" "$@" > "$OUT/render.log" 2>&1 || { tail -20 "$OUT/render.log"; exit 1; }
REF=planning/previews
python tools/blender/compare_concept.py $REF/ref-standard-concept.png "$OUT/std-game-concept.png" "$OUT/cmp-34.png" "3/4"
python tools/blender/compare_concept.py $REF/ref-standard-sheet.png "$OUT/std-game-front.png" "$OUT/cmp-front.png" "FRONT" --crop=80,50,520,500
python tools/blender/compare_concept.py $REF/ref-standard-sheet.png "$OUT/std-game-right.png" "$OUT/cmp-side.png" "RIGHT SIDE" --crop=590,50,950,500
