#!/bin/bash
# grade_stills.sh: compositing of all 5 m concept stills, three light jobs side by side -> bin/generator-5m/graded
cd "$(dirname "$0")/../../.."; C="bash tools/blender/gen5m/run.sh comp --in bin/generator-5m/still --out bin/generator-5m/graded --ss 2"; mkdir -p bin/generator-5m/graded; F=0
all() { for i in "$@"; do wait $i || F=1; done; }
P=(); for p in A B C; do $C $(for v in beauty rear34 front rear side close detail detail2 coretop; do echo ${p}_$v:ready; done) ${p}_beauty:off:${p}_off ${p}_beauty:warp:${p}_warp & P+=($!); done; all ${P[@]}
P=(); k=0; for p in A B C; do $C $(for s in off start1 start2 charge ready warp shut shut2; do echo ${p}_close:$s:${p}_st_$s; done) @-25_8:ready:${p}_c1:$k @65_8:ready:${p}_c2:$k @160_8:ready:${p}_c3:$k @-25_75:ready:${p}_c4:$k & P+=($!); k=$((k + 1)); done; all ${P[@]}
P=(); for p in A B C; do $C ${p}_room:ready:${p}_bright:bright ${p}_room:ready:${p}_dark:dark ${p}_room2:warp:${p}_darkwarp:dark ${p}_room2:off:${p}_brightoff:bright ${p}_pair:ready & P+=($!); done; all ${P[@]}
P=(); for p in A B C; do $C $(for c in white red blue dark; do echo ${p}_${c}_beauty:ready; done) & P+=($!); done; all ${P[@]}
$C current_beauty:ready current_beauty:off:current_off current_rear34:ready current_front:ready current_side:ready @-25_8:ready:q_c1:3 @65_8:ready:q_c2:3 @160_8:ready:q_c3:3 @-25_75:ready:q_c4:3 || F=1
echo graded $(ls bin/generator-5m/graded/*.png | wc -l) failed=$F; exit $F
