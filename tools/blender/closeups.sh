#!/bin/bash
# closeups.sh PREFIX OUT [VARIANT...]: the texture review close-ups of the game models, one Blender job at a time. Gives way to the game.
cd "$(dirname "$0")/../.."; P=$1; O=$2; shift 2
game() { tasklist //FI "IMAGENAME eq SpaceEngineers2.exe" 2>/dev/null | grep -q SpaceEngineers2; }
for V in ${@:-Compact Standard Advanced}; do
  W=cu-winding,cu-corner,cu-label,cu-rotor; [ $V = Compact ] && W=cu-front,cu-corner,cu-winding,cu-top
  game && { echo "game running: not started"; exit 2; }
  "/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/render_game.py -- --variant $V --views ${VIEWS:-$W} --quick ${GEN:+--gen $GEN} --out "$O" --prefix "$P$V-" 2>&1 | grep -E "Error|line [0-9]|wrote" & id=$!
  while kill -0 $id 2>/dev/null; do sleep 2; game && { kill $id; echo "game started: stopped"; exit 2; }; done
done
