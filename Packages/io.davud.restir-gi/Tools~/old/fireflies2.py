# For cosine-sampled diffuse rays the per-sample estimate is proportional to the hit's radiance, so classify by that.
import sys, numpy as np
exec(open(sys.argv[0].replace('fireflies2.py', 'ff_load.py')).read())
valid = img_p > 0
lit = valid & (img_l > 0)
print(f'samples that hit any light: {100 * lit.sum() / valid.sum():.1f}%')
vals = np.sort(img_l[valid])[::-1]; cs = np.cumsum(vals) / vals.sum()
for frac in [0.001, 0.01, 0.05]:
    k = max(int(frac * vals.size), 1); print(f'top {100 * frac:.1f}% of samples carry {100 * cs[k - 1]:.1f}% of the radiance')
top = valid & (img_l >= vals[int(0.001 * vals.size)])
for name, mask in [('flashlight spot', spot_f), ('scene lamp spot', spot_s)]:
    print(f'{name}: share of lit samples {100 * (mask & lit).sum() / lit.sum():.1f}%, of top 0.1% {100 * (mask & top).sum() / top.sum():.1f}%, radiance share {100 * img_l[mask & valid].sum() / img_l[valid].sum():.1f}%')
neither = top & ~spot_f & ~spot_s
print(f'top 0.1% outside both spots: {neither.sum()} samples; their hit positions (x, y, z) median {np.median(P[neither], axis=0)}, height range {P[neither][:, 1].min():.2f}..{P[neither][:, 1].max():.2f}')
