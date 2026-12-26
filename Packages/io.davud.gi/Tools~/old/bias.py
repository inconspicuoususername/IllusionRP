# Compares converged raw RTGI per resampling mode against the None reference: overall mean ratio and a smoothed ratio image.
import sys, os, numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(__file__))
from noise import blur
d = sys.argv[1]
def load(name):
    raw = open(os.path.join(d, name), 'rb').read()
    w, h = np.frombuffer(raw[:8], np.int32)
    a = np.frombuffer(raw[8:], np.float32).reshape(h, w, 4)[..., :3]
    return a @ np.array([0.2126, 0.7152, 0.0722], np.float32)
for sig in ['diffuse', 'specular']:
    ref = load(f'None_{sig}.bin')
    valid = ref > 1e-4
    print(f'{sig}: reference mean {ref[valid].mean():.4g}')
    tiles = []
    for mode in ['Temporal', 'Spatial', 'TemporalAndSpatial']:
        m = load(f'{mode}_{sig}.bin')
        rs, ms = blur(ref, 3.0), blur(m, 3.0)
        ratio = np.where(rs > 1e-4, ms / np.maximum(rs, 1e-9), 1.0)
        v = valid & (rs > 1e-4)
        print(f'  {mode:20s} mean ratio {m[valid].sum() / ref[valid].sum():.3f}  smoothed ratio p5 {np.percentile(ratio[v], 5):.3f} p50 {np.percentile(ratio[v], 50):.3f} p95 {np.percentile(ratio[v], 95):.3f}')
        # Ratio image: grey 1.0, white +50% brighter, black 50% darker.
        img = np.clip(128 + (ratio - 1.0) * 256, 0, 255).astype(np.uint8)
        tiles.append(np.flipud(img))
    tone = lambda a: np.flipud(np.clip((a / (a + np.percentile(ref[valid], 90))) ** (1 / 2.2) * 255, 0, 255).astype(np.uint8))
    top = np.concatenate([tone(ref), tiles[0]], 1); bottom = np.concatenate(tiles[1:], 1)
    Image.fromarray(np.concatenate([top, bottom], 0)).save(os.path.join(d, f'bias_{sig}.png'))
