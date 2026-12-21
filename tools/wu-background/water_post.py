"""Underwater grade, matched to an in-game screenshot.
python water_post.py backdrop.png corals.png caustics.png out.png
corals_shape.png (up / edge / depth) lies next to corals.png. caustics.png is the rip's light net (ami.png).
The backdrop covers the same area as the corals. Everything is computed so that the image still tiles."""
import sys
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
bg_p, fg_p, net_p, out_p = sys.argv[1:5]
F = np.float32
fgi = Image.open(fg_p).convert('RGBA'); W, H = fgi.size
bg = np.asarray(Image.open(bg_p).convert('RGB').resize((W, H), Image.LANCZOS)).astype(F) / 255
fg = np.asarray(fgi).astype(F) / 255
shp = np.asarray(Image.open(fg_p.replace('.png', '_shape.png')).convert('RGB')).astype(F) / 255
shp = np.where(shp > 0.04045, ((shp + 0.055) / 1.055) ** 2.4, shp / 12.92).astype(F)
up, edge, dep = shp[..., :1], shp[..., 1:2], shp[..., 2:]
t = np.linspace(0, 1, H, dtype=F)[:, None, None]
x = np.arange(W, dtype=F)[None, :, None] / W


def grad(stops):
    xs = [s[0] for s in stops]
    return np.stack([np.interp(t[:, 0, 0], xs, [s[1][c] for s in stops]) for c in range(3)], -1)[:, None].astype(F)


def blur(a, sigma):
    """Gaussian blur, periodic in x."""
    pad = int(3 * sigma); a = np.pad(a, ((pad, pad), (0, 0), (0, 0)), 'edge')
    fy = np.exp(-2 * (np.pi * np.fft.fftfreq(a.shape[0]) * sigma) ** 2)[:, None, None]
    fx = np.exp(-2 * (np.pi * np.fft.rfftfreq(a.shape[1]) * sigma) ** 2)[None, :, None]
    return np.fft.irfft2(np.fft.rfft2(a, axes=(0, 1)) * fy * fx, a.shape[:2], axes=(0, 1))[pad:-pad].astype(F)


water = grad([(0, (.20, .62, .68)), (.1, (.12, .60, .68)), (.22, (.04, .54, .67)), (.3, (.04, .46, .61)), (.41, (.015, .32, .45)),
              (.52, (.01, .235, .35)), (.65, (.0, .185, .29)), (.9, (.0, .09, .14)), (1, (.0, .05, .08))])
# The ripples of the surface show best in the red channel; further down the silhouettes need the brightness.
red = blur(bg[..., :1], 3 * H / 1080) + 0.08; lum = bg.mean(2, keepdims=True)
ripple = np.clip(red / np.median(red, 1, keepdims=True), 0.8, 1.6) ** 1.2
shadow = np.clip(lum / np.median(lum, 1, keepdims=True), 0.72, 1.15)
k = np.clip((t - 0.22) / 0.14, 0, 1); rel = ripple * (1 - k) + shadow * k
back = water * rel
# Light shafts falling to the left, whole periods across the width.
u = x + t * 0.62 * H / W
wave = lambda k, p: 0.5 + 0.5 * np.sin(2 * np.pi * (k * u + p))
shaft = (wave(3, 0.43) * 0.7 + wave(10, 0.35) * 0.3) ** 3 * (0.7 + 0.3 * wave(41, 0.6))
ray = shaft * np.clip(1 - t / 0.75, 0, 1) ** 1.1 * np.array([.55, .52, .36], F)
back = back + ray

# Caustics: the light net wanders over everything near, strongest close to the surface.
net = np.asarray(Image.open(net_p).convert('L')).astype(F) / 255
n = net.shape[0]; reps = round(W / 430)
X = x[..., 0] * reps * n + 14 * np.sin(2 * np.pi * (2 * t[..., 0] + 5 * x[..., 0]))
Y = t[..., 0] * H / W * reps * n * 1.7 + 12 * np.sin(2 * np.pi * 9 * x[..., 0])
xi, yi = np.floor(X).astype(int), np.floor(Y).astype(int); fx, fy = X - xi, Y - yi
g = lambda i, j: net[j % n, i % n]
caus = ((g(xi, yi) * (1 - fx) + g(xi + 1, yi) * fx) * (1 - fy) + (g(xi, yi + 1) * (1 - fx) + g(xi + 1, yi + 1) * fx) * fy)[..., None]
caus = np.clip((caus - np.percentile(net, 70)) / (net.max() - np.percentile(net, 70)), 0, 1)

rgb, a = fg[..., :3], fg[..., 3:]
# Water swallows red first and light with depth below the surface.
light = grad([(0, (1.0, 1.0, 1.0)), (.4, (.92, .94, .96)), (.75, (.72, .78, .8)), (.92, (.46, .56, .62)), (1, (.06, .14, .22))])
haze = np.clip(0.04 + 0.6 * dep, 0, 0.5)
# Sunlight from above: bright tops, dark undersides, a cool rim where a surface turns away.
m = rgb.mean(2, keepdims=True); rgb = np.clip(m + (rgb - m) * (1 + 0.25 * np.clip(1 - dep * 2, 0, 1)), 0, 1.1)
lit = rgb * light * (0.48 + 1.05 * up)
lit = lit + edge ** 3 * np.clip(up * 1.6, 0.25, 1) * np.clip(1.15 - t, 0, 1) * np.array([.30, .50, .55], F)
near = np.clip(1 - dep * 3, 0, 1)
lit = lit + caus * near * np.clip(1 - t / 0.85, 0, 1) * (0.3 + lit) * np.array([.55, 1.1, 1.25], F)
front = lit * (1 - haze) + water * 1.15 * haze + ray * (0.3 + 0.7 * np.clip(dep * 3, 0, 1))
o = back * (1 - a) + front * a
# Soft glow: water scatters light around bright things and takes the hard edge off the render.
s = H / 1080
o = o * 0.85 + blur(o, 1.6 * s) * 0.15
glow = blur(np.clip(o - 0.18, 0, None), 18 * s)
o = 1 - (1 - np.clip(o, 0, 1)) * (1 - np.clip(glow * 0.18, 0, 1))
Image.fromarray((np.clip(o, 0, 1) * 255).astype(np.uint8)).save(out_p, optimize=True)
