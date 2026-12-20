#!/usr/bin/env bash
# One visual iteration of the Capital generator: bake (gen_capital.py) -> export -> mod files -> render -> sheet comparisons.
#   tools/blender/preview_capital.sh <out-dir> [--quick]
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=$1; Q=${2:-}
B=${BLENDER:-"/c/Program Files/Blender Foundation/Blender 5.3/blender.exe"}
mkdir -p "$OUT"
"$B" -b --factory-startup --python tools/blender/gen_capital.py -- $Q > "$OUT/gen.log" 2>&1 || { tail -20 "$OUT/gen.log"; exit 1; }
grep -E "atlases|TEXEL atlas used|TEXEL below|game triangles" "$OUT/gen.log" || true
for try in 1 2 3; do
  node mod/make-generator-models.cjs > "$OUT/export.log" 2>&1 && break
  [ $try = 3 ] && { grep -v "^    at" "$OUT/export.log" | head -8; exit 1; }; sleep 2
done
grep "^Capital" "$OUT/export.log" | cut -c1-500
python tools/make-generator-mod.py > "$OUT/mod.log" 2>&1 || { tail -5 "$OUT/mod.log"; exit 1; }
"$B" -b --factory-startup --python tools/blender/render_game.py -- --variant Capital $Q --views concept,front,right,rear --out "$OUT" > "$OUT/render.log" 2>&1 || { tail -20 "$OUT/render.log"; exit 1; }
REF=planning/previews/ref-capital-sheet.png
python tools/blender/compare_concept.py $REF "$OUT/cap-game-front.png" "$OUT/cmp-front.png" "FRONT" --crop=40,50,520,520 > /dev/null
python tools/blender/compare_concept.py $REF "$OUT/cap-game-right.png" "$OUT/cmp-side.png" "RIGHT SIDE" --crop=600,50,940,520 > /dev/null
python tools/blender/compare_concept.py $REF "$OUT/cap-game-rear.png" "$OUT/cmp-rear.png" "REAR" --crop=1010,50,1500,520 > /dev/null
# the Capital sheet has no 3/4 view: its FRONT and RIGHT SIDE panels side by side are the reference
python -c "import sys; from PIL import Image; s=Image.open(sys.argv[1]).convert('RGB'); f=s.crop((40,80,520,520)); r=s.crop((600,80,940,520)); o=Image.new('RGB',(f.width+r.width,440),s.getpixel((5,5))); o.paste(f,(0,0)); o.paste(r,(f.width,0)); o.save(sys.argv[2])" $REF "$OUT/ref-cap-34.png"
python tools/blender/compare_concept.py "$OUT/ref-cap-34.png" "$OUT/cap-game-concept.png" "$OUT/cmp-34.png" "3/4 (Capital sheet FRONT + RIGHT SIDE)" --crop=0,0,820,440 > /dev/null
echo "previews in $OUT"
