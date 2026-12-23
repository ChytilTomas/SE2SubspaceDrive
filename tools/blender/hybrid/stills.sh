#!/bin/bash
# stills.sh: every pass for the still previews -> bin/generator-hybrid/still (one Blender at a time, gives way to the game: run.sh)
cd "$(dirname "$0")/../../.."; R="bash tools/blender/hybrid/run.sh render --out bin/generator-hybrid/still"
$R --prop hybrid --views beauty,front,rear,side,rear34 --res 1600x1600 --spp 80 && $R --prop hybrid --views close,coil,bearing,base,hatch,coretop,corerear,far --res 1400x1400 --spp 80 || exit 1
$R --prop hybrid --scene room --views room,room2 --res 1920x1080 --spp 128 && $R --prop hybrid --scene bay --views bay,bay2 --res 1920x1080 --spp 96 || exit 1
for p in white:.72,.73,.74 red:.40,.022,.018 blue:.022,.075,.30 dark:.030,.032,.036; do $R --prop hybrid --views beauty,bearing --res 1000x1000 --spp 64 --paint ${p#*:} --tag _${p%%:*} || exit 1; done
$R --prop current --views beauty,front,rear,side,close --res 1000x1000 --spp 64; echo stills done
