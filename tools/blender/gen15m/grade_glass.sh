#!/bin/bash
# grade_glass.sh: compositing of the glass chamber stills, C1 and C2 from the same passes, two light jobs side by side -> bin/generator-1.5m/graded/C1_*.png, C2_*.png
cd "$(dirname "$0")/../../.."; C="bash tools/blender/gen15m/run.sh comp --in bin/generator-1.5m/still --out bin/generator-1.5m/graded --ss 2"; F=0
job() { local g=$1 o=() e; shift; for e in "$@"; do IFS=: read v st n env <<< "$e"; o+=(G_$v:$st:${g}_$n:${env:-studio}:$g); done; $C "${o[@]}"; }
both() { job C1 "$@" & a=$!; job C2 "$@" & b=$!; wait $a || F=1; wait $b || F=1; }
both beauty:ready:beauty beauty:off:off close:ready:close $(for s in off start2 charge warp shut shut2; do echo close:$s:st_$s; done)
both bay:ready:bright:bright bay:ready:dark:dark bay2:ready:bright2:bright bay2:warp:darkwarp:dark bay2:off:bright2off:bright horizontal:ready:horizontal
both family:ready:family stacked:ready:stacked detail:ready:detail detail2:ready:detail2 rear34:ready:rear34 angle1:ready:angle1 angle2:ready:angle2 angle3:ready:angle3
$C G_t1_close:ready:C1_t1:studio:C1 G_t2_close:ready:C1_t2:studio:C1 G_red_beauty:ready:C1_red:studio:C1 G_red_beauty:ready:C2_red:studio:C2 || F=1
echo graded $(ls bin/generator-1.5m/graded/C[12]_*.png | wc -l) failed=$F; exit $F
