"""Lava glow and ceiling shade for the castle render (vertical gradients only, so tiling is kept).
python castle_post.py in.png out.png width height"""
import sys
import numpy as np
from PIL import Image
src, out, W, H = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
a = np.asarray(Image.open(src).convert('RGB').resize((W, H), Image.LANCZOS)).astype(np.float32) / 255
y = np.linspace(0, 1, H)[:, None, None]          # 0 top, 1 bottom
glow = np.clip((y - 0.5) / 0.5, 0, 1) ** 1.6     # lava light rises from the bottom
lava = np.array([1.0, 0.33, 0.06])
a = a * (1 + glow * np.array([1.6, 0.6, 0.1]))      # warm the lit surfaces
a = 1 - (1 - a) * (1 - glow * 0.7 * lava)         # screen in the orange haze
shade = np.clip(1 - y / 0.3, 0, 1) ** 2             # darker ceiling
a = a * (1 - 0.45 * shade)
Image.fromarray((a.clip(0, 1) * 255).astype(np.uint8)).save(out)
