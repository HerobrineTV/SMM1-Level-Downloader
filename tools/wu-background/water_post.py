"""Underwater grade: game-like water gradient on the backdrop, saturated corals darkened with depth."""
import sys
from PIL import Image; import numpy as np
bg_p, fg_p, out_p = sys.argv[1:4]
bg = np.asarray(Image.open(bg_p).convert('RGB')).astype(float) / 255
fg = np.asarray(Image.open(fg_p).convert('RGBA')).astype(float) / 255
H = bg.shape[0]; t = (np.arange(H) / (H - 1))[:, None, None]
def grad(stops):
    xs = [s[0] for s in stops]; out = np.zeros((H, 1, 3))
    for c in range(3):
        out[:, 0, c] = np.interp(t[:, 0, 0], xs, [s[1][c] for s in stops])
    return out
water = grad([(0, (.30, .70, .76)), (.35, (.10, .60, .72)), (.65, (.05, .42, .56)), (1, (.02, .22, .33))])
# backdrop: keep its texture detail, replace its colour by the game's water gradient
lum = bg.mean(2, keepdims=True); rowmean = lum.mean(1, keepdims=True)
bgo = water * np.clip(lum / rowmean, 0.6, 1.6)
# corals: saturated, darker and bluer the deeper they sit
rgb, a = fg[..., :3], fg[..., 3:]
l = rgb.mean(2, keepdims=True); rgb = np.clip(l + (rgb - l) * 1.2, 0, 1)
shade = grad([(0, (.95, .95, .97)), (.5, (.72, .82, .9)), (1, (.38, .48, .6))])
fog = 0.12 + 0.3 * t
fgo = rgb * shade * (1 - fog) + water * fog
o = bgo * (1 - a) + fgo * a
Image.fromarray((np.clip(o, 0, 1) * 255).astype(np.uint8)).resize((2469, 1080), Image.LANCZOS).save(out_p, optimize=True)
