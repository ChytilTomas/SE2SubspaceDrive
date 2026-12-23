#!/bin/bash
# grade_stills.sh: compositing of all stills, three light jobs side by side, -> bin/generator-hybrid/graded
cd "$(dirname "$0")/../../.."; C="bash tools/blender/hybrid/run.sh comp --in bin/generator-hybrid/still --out bin/generator-hybrid/graded"; h=hybrid
$C --ss 2 ${h}_beauty:ready:beauty ${h}_beauty:off:off ${h}_front:ready:front ${h}_rear:ready:rear ${h}_side:ready:side ${h}_rear34:ready:rear34 &
$C --ss 2 ${h}_close:ready:close ${h}_coil:ready:coil ${h}_bearing:ready:bearing ${h}_base:ready:base ${h}_hatch:ready:hatch ${h}_coretop:ready:coretop ${h}_corerear:ready:corerear ${h}_far:ready:far ${h}_front:ready:hy_front ${h}_side:ready:hy_side ${h}_beauty:ready:hy_beauty &
$C --ss 2 $(for s in off start1 start2 charge ready warp shut shut2; do echo ${h}_close:$s:st_$s; done) $(for s in "-25_8:ready:c1" "65_8:ready:c2" "160_8:ready:c3" "-25_75:ready:c4" "-25_-60:ready:c5" "-25_8:warp:c6"; do echo @$s; done) & wait
$C --ss 2 ${h}_room:ready:room_bright:bright ${h}_room:ready:room_dark:dark ${h}_room2:warp:room2_dark:dark ${h}_bay:ready:bay ${h}_bay2:charge:bay2 &
$C --ss 2 $(for p in white red blue dark; do echo ${h}_${p}_beauty:ready:${p}_beauty ${h}_${p}_bearing:ready:${p}_bearing; done) current_beauty:ready:cur_beauty current_beauty:off:cur_off current_front:ready:cur_front current_side:ready:cur_side current_rear:ready:cur_rear &
wait; echo graded $(ls bin/generator-hybrid/graded | wc -l)
