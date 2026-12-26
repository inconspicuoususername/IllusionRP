# Noise of a 64-frame raw average against its converged reference: relative RMS error, firefly share, and an image.
import sys, os, numpy as np
from PIL import Image
d = sys.argv[1]
def load(path):
    raw = open(path, 'rb').read(); w, h = np.frombuffer(raw[:8], np.int32)
    return np.frombuffer(raw[8:], np.float32).reshape(h, w, 4)[..., :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)
rows = []
for cond in ['lampOn', 'lampOff']:
    for sig in ['diffuse', 'specular']:
        ref, s = load(f'{d}/{cond}/ref_{sig}.bin'), load(f'{d}/{cond}/n64_{sig}.bin')
        v = ref > 1e-3
        rel = (s[v] - ref[v]) / ref[v]
        print(f'{cond:8s} {sig:9s} rel RMS {np.sqrt((rel ** 2).mean()):.3f}  >3x ref {100 * (s[v] > 3 * ref[v]).mean():.3f}%  >10x ref {100 * (s[v] > 10 * ref[v]).mean():.4f}%')
        if sig == 'diffuse':
            tone = lambda a: np.flipud(np.clip((a / (a + np.percentile(ref[v], 90))) ** (1 / 2.2) * 255, 0, 255).astype(np.uint8))
            rows.append(np.concatenate([tone(s), tone(ref)], 1))
Image.fromarray(np.concatenate(rows, 0)).save(f'{d}/noise_lamp.png')
