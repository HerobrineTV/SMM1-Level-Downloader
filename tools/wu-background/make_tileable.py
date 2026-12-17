import sys
import numpy as np
from PIL import Image
src, out, W, B = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
a = np.asarray(Image.open(src).convert('RGB')).astype(np.float32)
assert a.shape[1] == W + B
p = a[:, :W].copy()
t = (np.arange(B) + 0.5) / B
t = t * t * (3 - 2 * t)
p[:, :B] = a[:, W:W + B] * (1 - t)[None, :, None] + a[:, :B] * t[None, :, None]
Image.fromarray(p.clip(0, 255).astype(np.uint8)).save(out)
prev = np.concatenate([p, p, p], 1)
Image.fromarray(prev.astype(np.uint8)).resize((prev.shape[1] // 2, prev.shape[0] // 2)).save(out.replace('.png', '_x3.png'))
