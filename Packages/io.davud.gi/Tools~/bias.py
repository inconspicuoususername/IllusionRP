# Compares accumulations (readback.cs / snapshot.cs files) against a reference: overall mean ratio, mean ratio per
# screen block (bias that cancels out overall shows here), relative RMS error and the share of pixels far above it.
# Usage: python3 -I bias.py reference.bin other.bin [other.bin ...]
import sys
import numpy as np


def load(path):
    data = open(path, "rb").read()
    w, h = np.frombuffer(data[:8], np.int32)
    rgba = np.frombuffer(data[8:], np.float32).reshape(h, w, 4)
    return rgba[..., 0] * 0.2126 + rgba[..., 1] * 0.7152 + rgba[..., 2] * 0.0722


def blocks(img, n=8):
    h, w = img.shape
    return img[: h // n * n, : w // n * n].reshape(n, h // n, n, w // n).mean(axis=(1, 3))


reference = load(sys.argv[1])
lit = reference > np.percentile(reference, 5)
ref_blocks = blocks(reference)
for path in sys.argv[2:]:
    img = load(path)
    ratio = img[lit].mean() / reference[lit].mean()
    block_ratio = blocks(img) / np.maximum(ref_blocks, 1e-9)
    valid = ref_blocks > ref_blocks.mean() * 0.05
    rms = np.sqrt(((img - reference)[lit] ** 2).mean()) / reference[lit].mean()
    over = (img[lit] > 3 * reference[lit] + 1e-6).mean()
    print(f"{path.split('/')[-1]}: mean {ratio:.4f}, blocks {np.percentile(block_ratio[valid], 5):.3f}-{np.percentile(block_ratio[valid], 95):.3f} "
          f"(5-95%), rel RMS {rms:.3f}, >3x {over * 100:.2f}%")
