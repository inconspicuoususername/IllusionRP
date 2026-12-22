# Per lamp condition: noise of a 64-frame raw average (no reuse) against the converged reference, and the bias of each
# resampling mode against the reference after smoothing out the remaining noise.
import sys, os, numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(__file__))
from noise import blur
d = sys.argv[1]
def load(path):
    raw = open(path, 'rb').read(); w, h = np.frombuffer(raw[:8], np.int32)
    return np.frombuffer(raw[8:], np.float32).reshape(h, w, 4)[..., :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)
tiles = []
for cond in ['lampOn', 'lampOff']:
    for sig in ['diffuse', 'specular']:
        ref, n64 = load(f'{d}/{cond}/ref_{sig}.bin'), load(f'{d}/{cond}/n64_{sig}.bin')
        v = ref > 1e-3
        rel = (n64[v] - ref[v]) / ref[v]
        print(f'{cond} {sig}: 64-frame noise rel RMS {np.sqrt((rel ** 2).mean()):.3f}, pixels >3x ref {100 * (n64[v] > 3 * ref[v]).mean():.3f}%, >10x {100 * (n64[v] > 10 * ref[v]).mean():.4f}%')
        rs = blur(ref, 4.0)
        for mode in ['temporal', 'spatial', 'both']:
            m = load(f'{d}/{cond}/{mode}_{sig}.bin'); ms = blur(m, 4.0)
            vv = v & (rs > 1e-3); ratio = ms[vv] / rs[vv]
            print(f'    {mode:9s} total {m[v].sum() / ref[v].sum():.3f}  local p5 {np.percentile(ratio, 5):.3f} p50 {np.percentile(ratio, 50):.3f} p95 {np.percentile(ratio, 95):.3f}')
            if sig == 'diffuse' and mode == 'both':
                r = np.where(rs > 1e-3, ms / np.maximum(rs, 1e-9), 1.0)
                tiles.append(np.flipud(np.clip(128 + (r - 1.0) * 512, 0, 255).astype(np.uint8)))
        if sig == 'diffuse':
            tone = lambda a: np.flipud(np.clip((a / (a + np.percentile(ref[v], 90))) ** (1 / 2.2) * 255, 0, 255).astype(np.uint8))
            tiles.append(tone(n64))
Image.fromarray(np.concatenate([np.concatenate(tiles[0:2], 1), np.concatenate(tiles[2:4], 1)], 0)).save(f'{d}/analysis.png')
