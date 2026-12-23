#!/bin/bash
# stills.sh: every pass for the 1.5 m concept stills -> bin/generator-1.5m/still. One Blender at a time; gives way to the game (run.sh). Run it again to continue: finished views are skipped.
cd "$(dirname "$0")/../../.."; O=bin/generator-1.5m/still; mkdir -p $O
r() {   # prop tag views res spp extra args
  local p=$1 t=$2 v= x; for x in ${3//,/ }; do [ -f $O/$p$t"_"$x.done ] || v=$v,$x; done; v=${v#,}; [ -z "$v" ] && return 0
  local res=$4 spp=$5 vv=$v; shift 5; bash tools/blender/gen15m/run.sh render --out $O --prop $p ${t:+--tag $t} --views $vv --res $res --spp $spp "$@" || exit 1
  for x in ${vv//,/ }; do touch $O/$p$t"_"$x.done; done; }
for p in A B C; do r $p "" beauty,close,rear34,detail,detail2 1400x1400 48; r $p "" front,rear,side,top,bottom 1100x1100 48; done
for p in A B C; do for s in vertical horizontal inverted stacked; do r $p "" $s 1620x1080 48 --scene $s; done; r $p "" bay,bay2 1920x1080 48 --scene bay; r $p "" family 1920x1080 48 --scene family; done
r A "" ortho 2400x2400 32 --scene ortho
for c in white:.72,.73,.74 red:.40,.022,.018 blue:.022,.075,.30 dark:.030,.032,.036; do for p in A B C; do r $p _${c%%:*} beauty 900x900 40 --paint ${c#*:}; done; done
echo stills done
