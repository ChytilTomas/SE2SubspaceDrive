#!/bin/bash
# build.sh: regenerate the hybrid model; print its report
cd "$(dirname "$0")/../../.."; "/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/hybrid/gen_hybrid.py 2>&1 | grep -E "Error|error:|line [0-9]+|REPORT|saved|outside" | cut -c1-700
