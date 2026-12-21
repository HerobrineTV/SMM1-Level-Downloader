"""Darker ceiling above the arches for the ghost house render, as in the game (vertical gradient only).
python ghost_post.py in.png out.png"""
import sys
import numpy as np
from PIL import Image
a = np.asarray(Image.open(sys.argv[1]).convert('RGB')).astype(np.float32)
t = np.linspace(0, 1, a.shape[0])[:, None, None]    # 0 top, 1 bottom
f = np.clip(t / 0.3, 0, 1)
Image.fromarray((a * (0.35 + 0.65 * f * f * (3 - 2 * f))).clip(0, 255).astype(np.uint8)).save(sys.argv[2], optimize=True)
