"""Software-render the NSMBU background model (OBJ + textures) to a PNG.

Usage: python -I render_wu.py <model_dir> <out.png> <W> <H> <mode> [params...]
mode ortho:  x0 x1 y0 y1            (world window)
mode persp:  camx camy camz fov_deg  (looking down -Z)
Optional env-less extra arg: comma list of groups to skip.
"""
import sys, os, math
import numpy as np
from PIL import Image

model_dir, out, W, H, mode = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4]), sys.argv[5]
params = list(map(float, sys.argv[6:10]))
skip = set(sys.argv[10].split(',')) if len(sys.argv) > 10 else set()
SS = 2  # supersampling
W2, H2 = W * SS, H * SS

mtl = {}
cur = None
for line in open(os.path.join(model_dir, 'WU_DV_plain.mtl')):
    p = line.split()
    if not p:
        continue
    if p[0] == 'newmtl':
        cur = p[1]
    elif p[0] == 'map_Kd':
        mtl[cur] = p[1]

tex_cache = {}
def tex(name):
    if name not in tex_cache:
        im = Image.open(os.path.join(model_dir, name)).convert('RGBA')
        tex_cache[name] = np.asarray(im).astype(np.float32) / 255.0
    return tex_cache[name]

V, VT = [], []
tris = []  # (group, mtl, (vi..), (ti..))
g = m = None
for line in open(os.path.join(model_dir, 'WU_DV_plain.obj')):
    if line.startswith('v '):
        V.append([float(x) for x in line.split()[1:4]])
    elif line.startswith('vt '):
        VT.append([float(x) for x in line.split()[1:3]])
    elif line.startswith('g '):
        g = line.split()[1]
    elif line.startswith('usemtl'):
        m = line.split()[1]
    elif line.startswith('f '):
        ps = [q.split('/') for q in line.split()[1:]]
        vi = [int(q[0]) - 1 for q in ps]
        ti = [int(q[1]) - 1 for q in ps]
        for k in range(1, len(vi) - 1):
            tris.append((g, m, (vi[0], vi[k], vi[k + 1]), (ti[0], ti[k], ti[k + 1])))
V = np.array(V); VT = np.array(VT)

# The ground strips end inside the frame; repeat them sideways so the panel
# edges are all grass and the crossfade seam stays invisible.
FIXED = ('mountain', 'shiro', 'Tree', 'leaf', 'hana', 'pCylinder13', 'polySurface2996',
         'polySurface2999', 'sora', 'kumo_')
extra = []
for gname in sorted({t[0] for t in tris}):
    if gname.startswith(FIXED):
        continue
    gt = [t for t in tris if t[0] == gname]
    xs_ = V[[i for t in gt for i in t[2]], 0]
    period = (xs_.max() - xs_.min()) * 0.97
    for k in (-2, -1, 1, 2):
        base = len(V)
        idx = sorted({i for t in gt for i in t[2]})
        remap = {i: base + n for n, i in enumerate(idx)}
        shifted = V[idx].copy(); shifted[:, 0] += k * period
        V = np.vstack([V, shifted])
        extra += [(gname + f'#{k}', m_, tuple(remap[i] for i in vi_), ti_) for _, m_, vi_, ti_ in gt]
tris += extra

# project
if mode == 'ortho':
    x0, x1, y0, y1 = params
    sx = (V[:, 0] - x0) / (x1 - x0) * W2
    sy = (y1 - V[:, 1]) / (y1 - y0) * H2
    depth = -V[:, 2]
    inv_w = np.ones(len(V))
else:
    cx, cy, cz, fov = params
    f = (W2 / 2) / math.tan(math.radians(fov) / 2)
    d = cz - V[:, 2]
    sx = W2 / 2 + (V[:, 0] - cx) / d * f
    sy = H2 / 2 - (V[:, 1] - cy) / d * f
    depth = d
    inv_w = 1.0 / d

img = np.zeros((H2, W2, 3), np.float32)
# Backdrop: the sky gradient texture stretched from the screen top down to the
# far tree line, plain grass green below it (hides gaps between ground layers).
sky = tex('DV_ishiyama_sky.png')[:, 0, :3]
sky_i = np.where(np.array([g == 'sora__mt_sora_all' for g, *_ in tris]))[0]
if mode == 'ortho':
    hz = (y1 - 0) / (y1 - y0) * H2
else:
    hz = H2 / 2 - (0 - cy) / (cz + 650) * f
hz = int(hz)
rows = np.clip((np.arange(H2) / max(hz, 1)) * (len(sky) - 1), 0, len(sky) - 1).astype(int)
img[:] = sky[rows][:, None, :]
img[hz:] = np.array([0.24, 0.60, 0.22], np.float32)
skip.add('sora__mt_sora_all')
GRADE = os.environ.get('WU_GRADE', '1') == '1'
FOG = np.array([0.80, 0.92, 1.0], np.float32)

def hue_shift_lift(rgb, shift, lift, sat):
    # rotate hue in YIQ space, then brighten and saturate
    yiq = np.array([[0.299, 0.587, 0.114], [0.596, -0.274, -0.322], [0.211, -0.523, 0.312]], np.float32)
    inv = np.linalg.inv(yiq)
    q = rgb @ yiq.T
    cs, sn = math.cos(shift), math.sin(shift)
    i2 = q[..., 1] * cs - q[..., 2] * sn
    q2 = q[..., 1] * sn + q[..., 2] * cs
    q = np.stack([q[..., 0] * lift, i2 * sat, q2 * sat], -1)
    return np.clip(q @ inv.T, 0, 1)

def grade(grp, texname, c, d):
    if not GRADE:
        return c
    rgb = c[..., :3]
    n = texname.lower()
    if n.startswith('kumo_05'):
        lum = rgb.mean(-1, keepdims=True)
        shade = np.array([0.62, 0.74, 0.93], np.float32)
        rgb = shade + (1 - shade) * np.clip(lum * 1.25, 0, 1) ** 0.8
    elif 'kumokage' in n or 'hapa_kage' in n:
        rgb = np.zeros_like(rgb) + np.array([0.05, 0.25, 0.10], np.float32)
        c[..., 3] *= 0.30
    elif any(k in n for k in ('kusa', 'ha_l', 'tree_leaf')):
        rgb = hue_shift_lift(rgb, math.radians(30), 1.35, 1.1)
    elif 'shiro' not in n and 'sky' not in n:
        rgb = np.clip(rgb * 1.05, 0, 1)
    if mode != 'ortho' and 'sky' not in n:
        f = np.clip((d - cz - 300) / 1800, 0, 0.30)
        rgb = rgb * (1 - f) + FOG * f
    c[..., :3] = rgb
    return c

order = sorted(range(len(tris)), key=lambda i: -max(depth[j] for j in tris[i][2]))
for i in order:
    grp, mt, vi, ti = tris[i]
    if grp in skip or mt not in mtl:
        continue
    t = tex(mtl[mt]); th, tw = t.shape[:2]
    px = sx[list(vi)]; py = sy[list(vi)]
    if (depth[list(vi)] <= 1).any():
        continue
    minx = max(int(math.floor(px.min())), 0); maxx = min(int(math.ceil(px.max())), W2 - 1)
    miny = max(int(math.floor(py.min())), 0); maxy = min(int(math.ceil(py.max())), H2 - 1)
    if minx > maxx or miny > maxy:
        continue
    area = (px[1] - px[0]) * (py[2] - py[0]) - (px[2] - px[0]) * (py[1] - py[0])
    if abs(area) < 1e-9:
        continue
    xs, ys = np.meshgrid(np.arange(minx, maxx + 1) + 0.5, np.arange(miny, maxy + 1) + 0.5)
    w0 = ((px[1] - xs) * (py[2] - ys) - (px[2] - xs) * (py[1] - ys)) / area
    w1 = ((px[2] - xs) * (py[0] - ys) - (px[0] - xs) * (py[2] - ys)) / area
    w2 = 1 - w0 - w1
    inside = (w0 >= -1e-6) & (w1 >= -1e-6) & (w2 >= -1e-6)
    if not inside.any():
        continue
    iw = inv_w[list(vi)]
    uv = VT[list(ti)]
    den = w0 * iw[0] + w1 * iw[1] + w2 * iw[2]
    u = (w0 * uv[0, 0] * iw[0] + w1 * uv[1, 0] * iw[1] + w2 * uv[2, 0] * iw[2]) / den
    v = (w0 * uv[0, 1] * iw[0] + w1 * uv[1, 1] * iw[1] + w2 * uv[2, 1] * iw[2]) / den
    tx = (np.mod(u, 1.0) * tw).astype(int) % tw
    ty = (np.mod(1.0 - v, 1.0) * th).astype(int) % th
    c = t[ty, tx].copy()
    c = grade(grp, mtl[mt], c, float(depth[list(vi)].mean()))
    a = c[..., 3] * inside
    region = img[miny:maxy + 1, minx:maxx + 1]
    region[:] = region * (1 - a[..., None]) + c[..., :3] * a[..., None]

out_img = Image.fromarray((np.clip(img, 0, 1) * 255).astype(np.uint8))
out_img = out_img.resize((W, H), Image.LANCZOS)
out_img.save(out)
print('saved', out)
