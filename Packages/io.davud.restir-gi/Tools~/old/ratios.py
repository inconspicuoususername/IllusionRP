# Total and local (smoothed) ratio of converged runs against a condition's reference.
import sys, os, numpy as np
sys.path.insert(0, os.path.dirname(__file__))
from noise import blur
d, cond = sys.argv[1], sys.argv[2]
def load(path):
    raw = open(path, 'rb').read(); w, h = np.frombuffer(raw[:8], np.int32)
    return np.frombuffer(raw[8:], np.float32).reshape(h, w, 4)[..., :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)
for sig in ['diffuse', 'specular']:
    ref = load(f'{d}/{cond}/ref_{sig}.bin'); v = ref > 1e-3; rs = blur(ref, 4.0)
    print(sig)
    for name in sys.argv[3:]:
        m = load(f'{d}/{cond}/{name}_{sig}.bin'); ms = blur(m, 4.0); vv = v & (rs > 1e-3); r = ms[vv] / rs[vv]
        print(f'  {name:18s} total {m[v].sum() / ref[v].sum():.3f}  local p5 {np.percentile(r, 5):.3f} p50 {np.percentile(r, 50):.3f} p95 {np.percentile(r, 95):.3f}')
