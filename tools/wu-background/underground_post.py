"""Cave grade, matched to an in-game screenshot: near-black blue, purple at the floor, a few facets
glowing blue at half height.
python underground_post.py wall.png out.png   (wall_edge.png lies next to wall.png)"""
import sys
import numpy as np
from PIL import Image
load = lambda p: np.asarray(Image.open(p).convert('RGB')).astype(np.float32).mean(2, keepdims=True) / 255
a, e = load(sys.argv[1]), load(sys.argv[1].replace('.png', '_edge.png'))
H, W = a.shape[:2]
t = np.linspace(0, 1, H, dtype=np.float32)[:, None, None]
x = np.arange(W, dtype=np.float32)[None, :, None] / W
print('levels', np.percentile(a, [5, 50, 95]).round(3), np.percentile(e, [50, 95, 99]).round(3))
l = np.clip(a / np.percentile(a, 90), 0, 1.4) ** 1.3
k = np.clip((t - 0.7) / 0.25, 0, 1)
o = np.array([.006, .02, .042]) + l * (np.array([.03, .088, .14]) * (1 - k) + np.array([.07, .088, .19]) * k)
o = o * (0.75 + 0.5 * np.clip(e / np.percentile(e, 95), 0, 1.2))       # each facet gets its own brightness
lo, hi = np.percentile(e, 90), np.percentile(e, 98)
glow = np.clip((e - lo) / max(hi - lo, 1e-3), 0, 1)
spots = sum(np.exp(-(((x - cx + 0.5) % 1 - 0.5) / 0.035) ** 2 - ((t - cy) / 0.24) ** 2) * s
            for cx, cy, s in ((.05, .45, .3), (.24, .5, .2), (.585, .46, .5)))
o = o + np.clip(glow, 0, 1) * (0.05 + spots) * (0.4 + 0.6 * l) * np.array([.05, .2, .42])
Image.fromarray((o.clip(0, 1) * 255).astype(np.uint8)).save(sys.argv[2], optimize=True)
