#!/bin/bash
# bake.sh 1.5m|2.5m|5m [--uvonly | --tally ...]: production bake of one generator. One Blender job at a time; gives way to the game.
cd "$(dirname "$0")/../.."; case $1 in 1.5m) S=gen15m/gen_g.py;; 2.5m) S=hybrid/gen_hybrid.py;; 5m) S=gen5m/gen_c.py;; *) echo "which one?"; exit 1;; esac
mkdir -p bin/texhd; L=bin/texhd/bake-$1.log; shift; game() { tasklist //FI "IMAGENAME eq SpaceEngineers2.exe" 2>/dev/null | grep -q SpaceEngineers2; }
game && { echo "game running: not started"; exit 2; }
"/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/$S -- --bake --nocheck "$@" > $L 2>&1 & P=$!
while kill -0 $P 2>/dev/null; do game && { kill $P; echo "game started: stopped"; exit 2; }; sleep 2; done
wait $P; C=$?; grep -E "Error|line [0-9]+, in|parts|hidden|shared|TEXEL|TALL|triangles|FLAT|normals" $L | cut -c1-190; echo "exit $C"; exit $C
