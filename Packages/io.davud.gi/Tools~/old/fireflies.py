# Classifies the initial GI samples of one frame: which ones are fireflies (contribution far above their neighborhood)
# and what they have in common.
import sys, numpy as np
d = sys.argv[1]
meta = {}
spots = {}
for line in open(f'{d}/meta.txt'):
    p = line.split()
    if p[0] == 'spot': spots[p[1]] = np.array(list(map(float, p[2:])))
    elif p[0] == 'camera': meta['camera'] = np.array(list(map(float, p[1:])))
    else: meta[p[0]] = int(p[1])
w, h, row = meta['width'], meta['height'], meta['rowpitch']
raw = np.frombuffer(open(f'{d}/secondary.bin', 'rb').read(), np.uint8)
n = meta['arraypitch']
rec = raw[:n * 48].reshape(n, 48)
f = rec.view(np.float32).reshape(n, 12); u = rec.view(np.uint32).reshape(n, 12)
pos, radiance, pdf = f[:, 0:3], f[:, 8:11], f[:, 11]
idx = np.arange(n); by, rem = idx // row, idx % row; bx, pib = rem // 256, rem % 256
x, y = bx * 16 + pib % 16, by * 16 + pib // 16
ok = (x < w) & (y < h)
img_c = np.zeros((h, w), np.float32); img_l = np.zeros((h, w), np.float32); img_p = np.zeros((h, w), np.float32)
lum = radiance @ np.array([0.2126, 0.7152, 0.0722], np.float32)
contrib = np.where(pdf > 0, lum / np.maximum(pdf, 1e-12), 0.0)
img_c[y[ok], x[ok]] = contrib[ok]; img_l[y[ok], x[ok]] = lum[ok]; img_p[y[ok], x[ok]] = pdf[ok]
P = np.zeros((h, w, 3), np.float32); P[y[ok], x[ok]] = pos[ok]
def in_spot(s, P):
    v = P - s[:3]; dist = np.linalg.norm(v, axis=-1); cosang = (v @ s[3:6]) / np.maximum(dist, 1e-6)
    return (cosang > s[6]) & (dist < s[7])
spot_f = in_spot(spots['flashlight'], P); spot_s = in_spot(spots['scene'], P)
valid = img_p > 0
# Neighborhood median via block medians (16x16) as the local level.
loc = np.zeros_like(img_c)
for by0 in range(0, h, 16):
    for bx0 in range(0, w, 16):
        blk = img_c[by0:by0+16, bx0:bx0+16]; vv = blk[blk > 0]
        loc[by0:by0+16, bx0:bx0+16] = np.median(vv) if vv.size else 0
ratio = np.where(loc > 0, img_c / np.maximum(loc, 1e-12), 0)
ff = valid & (ratio > 20)
print(f'valid samples {valid.sum()}, fireflies (>20x block median) {ff.sum()} = {100 * ff.mean():.3f}% of pixels')
tot = img_c[valid].sum()
print(f'share of total contribution carried by fireflies: {100 * img_c[ff].sum() / tot:.1f}%')
for name, mask in [('hit lands in flashlight spot', spot_f), ('hit lands in scene lamp spot', spot_s)]:
    print(f'{name}: all samples {100 * (mask & valid).sum() / valid.sum():.2f}%, fireflies {100 * (mask & ff).sum() / max(ff.sum(), 1):.1f}%')
cam = meta['camera']; dist = np.linalg.norm(P - cam, axis=-1)
print('median pdf: all %.3g, fireflies %.3g' % (np.median(img_p[valid]), np.median(img_p[ff]) if ff.any() else 0))
print('median radiance: all %.3g, fireflies %.3g' % (np.median(img_l[valid]), np.median(img_l[ff]) if ff.any() else 0))
print('median hit distance from camera: all %.2f, fireflies %.2f' % (np.median(dist[valid]), np.median(dist[ff]) if ff.any() else 0))
# Radiance vs pdf: is the firefly a bright hit (radiance) or an unlikely one (pdf)?
q = np.percentile(img_l[valid], 99)
print(f'fireflies with radiance above the 99th percentile of all hits: {100 * (img_l[ff] > q).mean():.1f}%')
qp = np.percentile(img_p[valid], 1)
print(f'fireflies with pdf below the 1st percentile of all samples: {100 * (img_p[ff] < qp).mean():.1f}%')
