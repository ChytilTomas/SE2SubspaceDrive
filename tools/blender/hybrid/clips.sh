#!/bin/bash
# clips.sh "startup charging ..." [WxH] [spp]: the 60 fps clips in resumable 60-frame chunks -> bin/generator-hybrid/clip/f. One path-traced render at
# a time (the light real-time compositing of the previous chunk runs beside it); passes are deleted once composited; gives way to the game.
cd "$(dirname "$0")/../../.."; D=bin/generator-hybrid/clip; mkdir -p $D/f; R=${2:-1600x900}; S=${3:-24}
game() { tasklist //FI "IMAGENAME eq SpaceEngineers2.exe" 2>/dev/null | grep -q SpaceEngineers2; }
len() { python -c "import sys; sys.path.insert(0, 'tools/blender/hybrid'); from timeline import CLIPS; print(CLIPS['$1']['len'] * 60)"; }
comp() { bash tools/blender/hybrid/run.sh comp --in $D --out $D/f --ss 2 --clip $1,$2,$3 && for i in $(seq $2 $(($3 - 1))); do rm -f $D/$1_$(printf %04d $i)_lit.exr $D/$1_$(printf %04d $i).json; done; }
for c in $1; do N=$(len $c); X=""; [ $c = showcase ] && X="--scene room"
  for s in $(seq 0 60 $((N - 1))); do e=$((s + 60)); [ $e -gt $N ] && e=$N; [ -f $D/f/${c}_$(printf %04d $((e - 1))).png ] && continue
    until bash tools/blender/hybrid/run.sh render --prop hybrid --out $D $X --clip $c,$s,$e --res $R --spp $S; do game || { echo "failed $c $s"; exit 1; }; while game; do sleep 15; done; done
    wait; (until comp $c $s $e; do game || { echo "comp failed $c $s"; break; }; while game; do sleep 15; done; done) &
  done; wait; echo "clip $c: $(ls $D/f/${c}_*.png | wc -l) of $N frames"; python tools/blender/hybrid/sheets.py clips $c; done
