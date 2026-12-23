#!/bin/bash
# stills.sh: every pass for the 5 m concept stills -> bin/generator-5m/still. One Blender at a time; gives way to the game (run.sh). Run it again to continue: finished views are skipped.
cd "$(dirname "$0")/../../.."; O=bin/generator-5m/still; mkdir -p $O
r() {   # prop tag views res spp extra args
  local p=$1 t=$2 v= x; for x in ${3//,/ }; do [ -f $O/$p$t"_"$x.done ] || v=$v,$x; done; v=${v#,}; [ -z "$v" ] && return 0
  local res=$4 spp=$5 vv=$v; shift 5; bash tools/blender/gen5m/run.sh render --out $O --prop $p ${t:+--tag $t} --views $vv --res $res --spp $spp "$@" || exit 1
  for x in ${vv//,/ }; do touch $O/$p$t"_"$x.done; done; }
for p in A B C; do r $p "" beauty,rear34,front,rear,side 1600x1600 64; r $p "" close,detail,detail2,coretop 1400x1400 64; done
for p in A B C; do r $p "" room,room2 1920x1080 96 --scene room; r $p "" pair 1920x1080 64 --scene pair; done
r current "" beauty,rear34,front,side 1200x1200 64
for c in white:.72,.73,.74 red:.40,.022,.018 blue:.022,.075,.30 dark:.030,.032,.036; do for p in A B C; do r $p _${c%%:*} beauty 1000x1000 48 --paint ${c#*:}; done; done
echo stills done
