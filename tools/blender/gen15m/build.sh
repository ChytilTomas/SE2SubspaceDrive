#!/bin/bash
# build.sh A|B|C: regenerate a 1.5 m concept model (CPU) and print its report
cd "$(dirname "$0")/../../.."; "/c/Program Files/Blender Foundation/Blender 5.3/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/gen15m/gen_${1,,}.py 2>&1 | grep -E "Error|error:|line [0-9]+|REPORT|saved|OUTSIDE" | cut -c1-600
