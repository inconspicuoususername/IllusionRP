d = sys.argv[1]
meta = {}; spots = {}
for line in open(f'{d}/meta.txt'):
    p = line.split()
    if p[0] == 'spot': spots[p[1]] = np.array(list(map(float, p[2:])))
    elif p[0] == 'camera': meta['camera'] = np.array(list(map(float, p[1:])))
    else: meta[p[0]] = int(p[1])
w, h, row, n = meta['width'], meta['height'], meta['rowpitch'], meta['arraypitch']
rec = np.frombuffer(open(f'{d}/secondary.bin', 'rb').read(), np.uint8)[:n * 48].reshape(n, 48)
f = rec.view(np.float32).reshape(n, 12)
pos, radiance, pdf = f[:, 0:3], f[:, 8:11], f[:, 11]
idx = np.arange(n); by, rem = idx // row, idx % row; bx, pib = rem // 256, rem % 256
x, y = bx * 16 + pib % 16, by * 16 + pib // 16; ok = (x < w) & (y < h)
img_l = np.zeros((h, w), np.float32); img_p = np.zeros((h, w), np.float32); P = np.zeros((h, w, 3), np.float32)
lum = radiance @ np.array([0.2126, 0.7152, 0.0722], np.float32)
img_l[y[ok], x[ok]] = lum[ok]; img_p[y[ok], x[ok]] = pdf[ok]; P[y[ok], x[ok]] = pos[ok]
def in_spot(s, P):
    v = P - s[:3]; dist = np.linalg.norm(v, axis=-1); cosang = (v @ s[3:6]) / np.maximum(dist, 1e-6)
    return (cosang > s[6]) & (dist < s[7])
spot_f = in_spot(spots['flashlight'], P); spot_s = in_spot(spots['scene'], P)
