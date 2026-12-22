# Step response of the GI to a light that moved once (lightstep.cs): each capture after the step against the last one.
#   rel: per-pixel error / local level (RMS); low: 5 px blurred error / local level; mean: mean(capture) / mean(last).
# s_0000 is the frame before the step, so its row shows how far the light moved the GI.
# usage: python3 -I lightstep.py <folder> [<folder> ...]
import sys, os, json, math, numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from motion import blur, load

for folder in sys.argv[1:]:
    meta = json.load(open(f"{folder}/meta.json"))
    last = max(meta["after"])
    ref = load(f"{folder}/s_{last:04d}.bin")
    level = np.maximum(blur(ref, 5.0), 1e-4)
    valid = ref > 1e-4
    print(f"{folder}  (lamp {meta['angle']} deg, {meta['signal']}, relax '{meta['relax']}')")
    print(f"  {'after':>6s} {'rel':>7s} {'low':>7s} {'mean':>7s}")
    for k in [0] + meta["after"][:-1]:
        m = load(f"{folder}/s_{k:04d}.bin")
        e = m - ref
        rms = lambda a: math.sqrt(float((a[valid] ** 2).mean()))
        print(f"  {k:6d} {rms(e / level):7.3f} {rms(blur(e, 5.0) / level):7.3f} {m[valid].mean() / ref[valid].mean():7.3f}")
