#!/bin/bash
# Waits for converge.cs output and moves it to conv/<dir>/<name>_{diffuse,specular}.bin.
C=/tmp/claude-1000/s/568808769111/scratchpad/conv; mode=$1; dir=$2; name=$3
for i in $(seq 1 90); do [ -f $C/${mode}_specular.bin ] && [ -f $C/${mode}_diffuse.bin ] && break; sleep 1; done; sleep 1
mkdir -p $C/$dir && mv $C/${mode}_diffuse.bin $C/$dir/${name}_diffuse.bin && mv $C/${mode}_specular.bin $C/$dir/${name}_specular.bin && echo "$dir/$name done"
