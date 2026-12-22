# Error of the GI in motion (motion.cs) against the converged GI at the same pose, by pixel age: the number of frames
# since that direction entered the view at the left edge. "old" pixels were already visible before the turn.
#   rel: per-pixel error / local reference level (RMS)
#   blotch: band-pass error (0.75-5 px at half resolution) / local level, the blob pattern
#   low: low-frequency error (5 px blur) / local level, mostly lag and bias
#   bias: mean(motion) / mean(reference) - 1, in percent
# The floor row compares ref2 with ref (still frames 60 apart), the residual of a converged still view.
# usage: python3 -I motion.py <folder> [<folder> ...]   (writes <folder>/frame_<ref>.png for each reference)
import sys, os, json, math, numpy as np
from PIL import Image

def blur(a, s):
    r = int(3 * s + 0.5)
    x = np.arange(-r, r + 1, dtype=np.float32)
    k = np.exp(-x * x / (2 * s * s)); k /= k.sum()
    a = np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode='edge'), k, 'valid'), 0, a)
    return np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode='edge'), k, 'valid'), 1, a)

def load(path):
    raw = open(path, 'rb').read()
    w, h = np.frombuffer(raw[:8], np.int32)
    return np.frombuffer(raw[8:], np.float16).astype(np.float32).reshape(h, w)[::-1]  # readback rows are bottom-up

BINS = [(0, 1), (1, 2), (2, 3), (3, 4), (4, 6), (6, 9), (9, 14), (14, 20), (20, 1e9)]
GROUPS = {"0-2": [(0, 1), (1, 2), (2, 3)], "3-8": [(3, 4), (4, 6), (6, 9)], "9-19": [(9, 14), (14, 20)]}

def analyse(folder):
    meta = json.load(open(f"{folder}/meta.json"))
    turn = math.radians(meta["turn"])
    rows = {b: [] for b in BINS + ["old", "floor"]}
    for r in meta["refs"]:
        m, ref = load(f"{folder}/m_{r:03d}.bin"), load(f"{folder}/ref_{r:03d}.bin")
        h, w = ref.shape
        f = (h / 2) / math.tan(math.radians(meta["fov"]) / 2)
        a = np.arctan((np.arange(w) + 0.5 - w / 2) / f)
        age = np.broadcast_to((a + math.atan((w / 2) / f)) / turn, (h, w))
        level = np.maximum(blur(ref, 5.0), 1e-4)
        valid = (ref > 1e-4) & np.isfinite(m)
        # skip geometric edges, where the reference itself changes fast
        gy, gx = np.gradient(blur(ref, 1.0))
        valid &= np.hypot(gx, gy) / level < 0.05
        e = np.where(np.isfinite(m), m - ref, 0)
        low = blur(e, 5.0)
        band = blur(e, 0.75) - low
        parts = (e / level, band / level, low / level)
        for b in BINS:
            sel = valid & (age >= b[0]) & (age < b[1]) & (age < r)
            if sel.sum() > 200: rows[b].append((sel, parts, m, ref))
        sel = valid & (age >= r)
        if sel.sum() > 200: rows["old"].append((sel, parts, m, ref))
        if os.path.exists(f"{folder}/ref2_{r:03d}.bin"):
            ref2 = load(f"{folder}/ref2_{r:03d}.bin")
            e2 = ref2 - ref
            low2 = blur(e2, 5.0)
            rows["floor"].append((valid, (e2 / level, (blur(e2, 0.75) - low2) / level, low2 / level), ref2, ref))
        # picture: motion | reference | band error, tone mapped by the reference level
        scale = np.percentile(ref[valid], 95) if valid.any() else 1
        tm = lambda x: np.clip(np.sqrt(np.maximum(x, 0) / scale) * 255, 0, 255)
        pic = np.concatenate([tm(m), tm(ref), np.clip(128 + band / level * 400, 0, 255)], axis=1).astype(np.uint8)
        Image.fromarray(pic).save(f"{folder}/frame_{r:03d}.png")
    print(f"{folder}  ({meta['signal']}, lamp {meta['lamp']}, turn {meta['turn']} deg/frame, relax '{meta['relax']}')")
    print(f"  {'age':>8s} {'pixels':>8s} {'rel':>7s} {'blotch':>7s} {'low':>7s} {'bias%':>7s}")
    for g, keys in GROUPS.items():
        rows["sum " + g] = [it for k in keys for it in rows[k]]
    for key, items in rows.items():
        if not items: continue
        rms = lambda k: math.sqrt(sum(float((p[k][s] ** 2).sum()) for s, p, _, _ in items) / sum(int(s.sum()) for s, _, _, _ in items))
        bias = sum(float(m[s].sum()) for s, _, m, _ in items) / max(sum(float(r[s].sum()) for s, _, _, r in items), 1e-9) - 1
        n = sum(int(s.sum()) for s, _, _, _ in items)
        name = key if isinstance(key, str) else (f"{key[0]}-{key[1] - 1}" if key[1] - key[0] > 1 and key[1] < 1e8 else (f"{key[0]}+" if key[1] > 1e8 else f"{key[0]}"))
        print(f"  {name:>8s} {n:8d} {rms(0):7.3f} {rms(1):7.3f} {rms(2):7.3f} {bias * 100:7.1f}")

if __name__ == "__main__":
    for folder in sys.argv[1:]:
        analyse(folder)
