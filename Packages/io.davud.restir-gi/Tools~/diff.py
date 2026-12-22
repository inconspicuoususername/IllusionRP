# Error of a frame in motion against the converged frame at the same pose, on flat surfaces.
# blotch: band-pass (0.75-5 px at half resolution) error, the plaster pattern; grain: per-pixel error; lag: low-frequency error.
import sys, os, numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(__file__))
from noise import blur, erode

def load(p):
    im = Image.open(p).convert('RGB')
    im = im.resize((im.width // 2, im.height // 2), Image.BOX)
    return np.asarray(im, dtype=np.float32) / 255.0 @ np.array([0.2126, 0.7152, 0.0722], dtype=np.float32)

def run(name, folder):
    m, r = load(f"{folder}/{name}_motion.png"), load(f"{folder}/{name}_ref.png")
    r2 = load(f"{folder}/{name}_ref2.png") if os.path.exists(f"{folder}/{name}_ref2.png") else r
    h, w = r.shape
    mask = np.ones_like(r, bool)
    mask[int(h*0.85):, :int(w*0.12)] = False
    mask[:int(h*0.15), int(w*0.8):] = False
    gy, gx = np.gradient(blur(r, 1.0))
    my, mx = np.gradient(blur(m, 1.0))
    flat = erode((np.hypot(gx, gy) < 0.01) & (np.hypot(mx, my) < 0.01) & mask, 12) & (r > 0.02)
    e = m - r
    low = blur(e, 5.0)
    band = blur(e, 0.75) - low
    grain = e - blur(e, 0.75)
    denom = np.maximum(blur(r, 5.0), 0.02)
    rms = lambda a: float(np.sqrt((a[flat] ** 2).mean()) * 1000)
    Image.fromarray(np.clip(128 + band * 2000, 0, 255).astype(np.uint8)).save(f"{folder}/{name}_band.png")
    e2 = r2 - r
    floor = blur(e2, 0.75) - blur(e2, 5.0)
    return flat.mean(), rms(band), rms(band / denom), rms(grain), rms(low), rms(floor)

folder = sys.argv[1]
print(f"{'run':28s} {'flat':>5s} {'blotch':>7s} {'b_rel':>7s} {'grain':>6s} {'lowfreq':>7s} {'floor':>6s}  (x1000, luminance 0-1)")
for n in sys.argv[2:]:
    f, b, br, g, l, fl = run(n, folder)
    print(f"{n:28s} {f:5.2f} {b:7.2f} {br:7.2f} {g:6.2f} {l:7.2f} {fl:6.2f}")
