"""Cave grade, matched to an in-game screenshot: near-black blue, greenish above, purple at the floor.
python underground_post.py in.png out.png"""
import sys
import numpy as np
from PIL import Image
a = np.asarray(Image.open(sys.argv[1]).convert('RGB')).astype(np.float32) / 255
t = np.linspace(0, 1, a.shape[0], dtype=np.float32)[:, None, None]
l = a.mean(2, keepdims=True)
l = np.clip((l - 0.012) / 0.085, 0, 2.2) ** 1.25       # deep cracks, brighter edges
top, bottom = np.array([.028, .075, .125]), np.array([.05, .068, .145])
k = np.clip((t - 0.55) / 0.4, 0, 1)
o = np.array([.008, .02, .045]) + l * (top * (1 - k) + bottom * k)
Image.fromarray((o.clip(0, 1) * 255).astype(np.uint8)).save(sys.argv[2], optimize=True)
