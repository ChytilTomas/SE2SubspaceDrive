#!/bin/bash
# run.sh render|comp ARGS...: one Blender job. Gives way to the game: refuses while SpaceEngineers2 runs, and stops our own Blender if it starts.
cd "$(dirname "$0")/../../.."; B="/c/Program Files/Blender Foundation/Blender 5.3/blender.exe"; J=$1; shift
game() { tasklist //FI "IMAGENAME eq SpaceEngineers2.exe" 2>/dev/null | grep -q SpaceEngineers2; }
game && { echo "game running: not started"; exit 2; }
"$B" -b --factory-startup --python-exit-code 1 --python tools/blender/gen15m/$J.py -- "$@" > >(grep -E "Error|line [0-9]+|REPORT|OUTSIDE|saved|CHECK|VIEW|BENCH|error" | grep -v HIP) 2>&1 & id=$!
n=0; while kill -0 $id 2>/dev/null; do sleep .5; n=$((n + 1)); [ $((n % 6)) = 0 ] && game && { kill $id; echo "game started: stopped"; exit 2; }; done; wait $id
