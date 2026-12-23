#!/bin/bash
# stills_glass.sh: every pass for the glass chamber comparison (model G, both variants from the same passes) -> bin/generator-1.5m/still, with the cameras, lights, sizes and samples the
# original concept C was rendered with (stills.sh). One Blender at a time; gives way to the game (run.sh). Run it again to continue: finished views are skipped.
cd "$(dirname "$0")/../../.."; O=bin/generator-1.5m/still; mkdir -p $O
r() {   # tag views res spp extra args
  local t=$1 v= x; for x in ${2//,/ }; do [ -f $O/G$t"_"$x.done ] || v=$v,$x; done; v=${v#,}; [ -z "$v" ] && return 0
  local res=$3 spp=$4; shift 4; for x in ${v//,/ }; do bash tools/blender/gen15m/run.sh render --out $O --prop G ${t:+--tag $t} --views $x --res $res --spp $spp "$@" || exit 1; touch $O/G$t"_"$x.done; done; }
r "" beauty,close 1400x1400 48; r "" bay,bay2 1920x1080 48 --scene bay; r "" horizontal 1620x1080 48 --scene horizontal; r "" family 1920x1080 48 --scene family
r "" detail,detail2,rear34,angle1,angle2,angle3 1400x1400 48; r "" stacked 1620x1080 48 --scene stacked
r _t1 close 900x900 40 --turn 20; r _t2 close 900x900 40 --turn 40; r _red beauty 900x900 40 --paint .40,.022,.018
echo stills done
