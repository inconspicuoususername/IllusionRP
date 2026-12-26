# Blotch metric for game view captures: band-pass (DoG 1.5 px - 10 px) energy of luminance on flat, non-edge pixels.
import sys, numpy as np
from PIL import Image

def blur(a, s):
    r = int(3 * s + 0.5)
    x = np.arange(-r, r + 1, dtype=np.float32)
    k = np.exp(-x * x / (2 * s * s)); k /= k.sum()
    a = np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode='edge'), k, 'valid'), 0, a)
    return np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode='edge'), k, 'valid'), 1, a)

def erode(m, n):
    for _ in range(n):
        m = m & np.roll(m, 1, 0) & np.roll(m, -1, 0) & np.roll(m, 1, 1) & np.roll(m, -1, 1)
    return m

def metric(path, scale=2):
    im = Image.open(path).convert('RGB')
    im = im.resize((im.width // scale, im.height // scale), Image.BOX)
    a = np.asarray(im, dtype=np.float32) / 255.0
    lum = a @ np.array([0.2126, 0.7152, 0.0722], dtype=np.float32)
    h, w = lum.shape
    mask = np.ones_like(lum, bool)
    mask[int(h*0.85):, :int(w*0.12)] = False
    mask[:int(h*0.15), int(w*0.8):] = False
    b1 = blur(lum, 1.0)
    gy, gx = np.gradient(b1)
    flat = erode((np.hypot(gx, gy) < 0.01) & mask, 6) & (lum > 0.03)
    low = blur(lum, 5.0)
    dog = blur(lum, 0.75) - low
    hp = lum - b1
    rel = dog[flat] / np.maximum(low[flat], 0.02)
    return flat.mean(), np.sqrt((dog[flat]**2).mean())*1000, np.sqrt((rel**2).mean())*1000, np.sqrt((hp[flat]**2).mean())*1000

if __name__ == "__main__":
  print(f"{'capture':34s} {'flat':>5s} {'blotch':>7s} {'rel':>7s} {'grain':>6s}")
  for p in sys.argv[1:]:
    f, b, r, g = metric(p)
    print(f"{p.split('/')[-1]:34s} {f:5.2f} {b:7.2f} {r:7.2f} {g:6.2f}")
