# Compares, per initial GI sample, the stored radiance (one light sample at the hit) with the shadowed direct light of
# every tracked light at the same hit.
import sys, numpy as np
d = sys.argv[1]
for name in sys.argv[2:]:
    meta = dict(l.split() for l in open(f'{d}/{name}_meta.txt')); w, h, row, n = (int(meta[k]) for k in ['width', 'height', 'rowpitch', 'arraypitch'])
    rec = np.frombuffer(open(f'{d}/{name}_secondary.bin', 'rb').read(), np.uint8)[:n * 48].reshape(n, 48)
    f = rec.view(np.float32).reshape(n, 12)
    idx = np.arange(n); by, rem = idx // row, idx % row; bx, pib = rem // 256, rem % 256
    x, y = bx * 16 + pib % 16, by * 16 + pib // 16; ok = (x < w) & (y < h)
    L = np.zeros((h, w), np.float32); L[y[ok], x[ok]] = (f[:, 8:11] @ np.array([0.2126, 0.7152, 0.0722], np.float32))[ok]
    allt = np.frombuffer(open(f'{d}/{name}_all.bin', 'rb').read(), np.float16).astype(np.float32).reshape(h, w, 2)
    E, traced = allt[..., 0], allt[..., 1] == 1.0
    lit, est = traced & (E > 1e-4), traced & (L > 1e-6)
    t = traced.sum()
    print(f'{name}: traced hits {t}')
    print(f'  lit by some tracked light: {100 * lit.sum() / t:.1f}%   estimate nonzero: {100 * est.sum() / t:.1f}%')
    print(f'  lit but estimate zero (light sample missed): {100 * (lit & ~est).sum() / t:.1f}% of hits, {100 * (lit & ~est).sum() / max(lit.sum(), 1):.1f}% of lit hits')
    print(f'  unlit and estimate zero: {100 * (~lit & ~est & traced).sum() / t:.1f}%   unlit but estimate nonzero: {100 * (~lit & est).sum() / t:.1f}%')
    both = lit & est
    r = L[both] / E[both]
    print(f'  estimate / all-light ratio where both nonzero: p5 {np.percentile(r, 5):.3g} p50 {np.percentile(r, 50):.3g} p95 {np.percentile(r, 95):.3g}  (a deterministic estimate would sit near albedo/pi)')
    # How noisy the estimate is: relative spread of L against E*k, k the median ratio, over all lit hits (zeros included).
    k = np.median(r); rel = (L[lit] - k * E[lit]) / np.maximum(k * E[lit], 1e-9)
    print(f'  relative RMS of the one-sample estimate against all lights (lit hits): {np.sqrt((rel ** 2).mean()):.2f}')
