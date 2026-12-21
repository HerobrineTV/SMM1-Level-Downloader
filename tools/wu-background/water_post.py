"""Underwater grade, matched to an in-game screenshot.
python water_post.py backdrop.png corals.png out.png
The backdrop covers the same area as the corals. It keeps its ripples and gets the game's water
colours and light shafts. The corals keep their colours and sink into the water with depth."""
import sys
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
bg_p, fg_p, out_p = sys.argv[1:4]
fgi = Image.open(fg_p).convert('RGBA'); W, H = fgi.size
bg = np.asarray(Image.open(bg_p).convert('RGB').resize((W, H), Image.LANCZOS)).astype(np.float32) / 255
fg = np.asarray(fgi).astype(np.float32) / 255
t = np.linspace(0, 1, H, dtype=np.float32)[:, None, None]


def grad(stops):
    xs = [s[0] for s in stops]
    return np.stack([np.interp(t[:, 0, 0], xs, [s[1][c] for s in stops]) for c in range(3)], -1)[:, None].astype(np.float32)


water = grad([(0, (.13, .60, .68)), (.25, (.05, .49, .59)), (.5, (.02, .32, .43)), (.75, (.01, .18, .27)), (1, (.0, .07, .13))])
lum = bg.mean(2, keepdims=True); rel = np.clip(lum / lum.mean(1, keepdims=True), 0.6, 1.6) ** (3 - 2 * t)
back = water * rel
# Light shafts falling to the left. Whole periods across the width, so the image still tiles.
x = np.arange(W, dtype=np.float32)[None, :, None] / W
u = x + t * 0.62 * H / W
wave = lambda k, p: 0.5 + 0.5 * np.sin(2 * np.pi * (k * u + p))
shaft = (wave(3, 0.43) * 0.7 + wave(10, 0.35) * 0.3) ** 3 * (0.7 + 0.3 * wave(41, 0.6))
shaft = shaft * np.clip(1 - t / 0.62, 0, 1) ** 1.2
ray = shaft * np.array([.68, .56, .36], np.float32)
back = back + ray
rgb, a = fg[..., :3], fg[..., 3:]
shade = grad([(0, (.95, 1, 1)), (.5, (.95, .98, 1)), (.85, (.85, .9, .95)), (.93, (.6, .68, .75)), (1, (.08, .13, .2))])
fog = 0.08 + 0.1 * t
front = rgb * shade * (1 - fog) + water * 1.15 * fog + ray * 0.35
o = back * (1 - a) + front * a
Image.fromarray((o.clip(0, 1) * 255).astype(np.uint8)).save(out_p, optimize=True)
