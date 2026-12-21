"""NSMBU underwater corals on a transparent background, matched to an in-game screenshot.
blender -b -P render_water.py -- <WU_DV_water.fbx> <out.png> <height px> <samples>
water_post.py puts them on the graded backdrop.

The game's perspective camera cannot be tiled. So every island and every coral is scaled on the spot by
its distance to that camera, and an orthographic camera then sees each at the size the game shows."""
import os, sys
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__))
ns = {}; exec(open(os.path.join(HERE, 'blender_layers.py'), encoding='utf8').read(), ns)
model, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
DIST, CAM_Z, FAR = 5000.0, 70.0, 0.615   # game camera: reference distance, height; spacing of the far mushrooms
WATER = (0.02, 0.17, 0.24)
C = {'scene': 'L_water', 'model': model, 'tex': os.path.dirname(model),
     'frame_w': 8000, 'xc': 0, 'zc': 0, 'z_lo': -900, 'z_hi': 1040,
     'layers': [
         {'match': ['Front1', 'BG'], 'hide': True},
         {'match': ['Hiratake'], 's': 1.0, 'stretch': 1.0, 'alpha_mul': 0.88, 'tint': (0.42, 0.62, 0.72), 'fog': (0.15, (0.04, 0.27, 0.33))},
         {'match': ['pPlane71'], 's': 1.0, 'stretch': 1.0},
         {'match': ['Sekityu'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'tint': (0.42, 0.72, 1.35)},
         {'match': ['egg'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'emit': 2.8, 'sat': 0.8, 'tint': (1.3, 1.0, 1.0), 'fog': (0.06, WATER)},
         {'match': ['polySurface350'], 's': 1.0, 'stretch': 1.0, 'emit': 1.0, 'tint': (1.6, 0.8, 0.85), 'fog': (0.2, WATER)},
         {'match': ['polySurface367'], 's': 1.0, 'stretch': 1.0, 'tint': (0.35, 0.6, 0.75), 'fog': (0.15, WATER)},
         {'match': ['polySurface369'], 's': 1.0, 'stretch': 1.0, 'tint': (0.4, 0.8, 1.6), 'fog': (0.18, (0.06, 0.5, 0.42))},
         {'match': ['Sand10'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'emit': 3.4, 'fog': (0.08, (0.22, 0.12, 0.08))},
         {'match': ['pSphere836_10'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'tint': (1.0, 0.3, 0.62), 'fog': (0.12, WATER)},
         {'match': ['pSphere836_12'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'tint': (0.75, 0.75, 0.75), 'fog': (0.12, WATER)},
         {'match': ['pPlane10'], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'emit': 1.15, 'fog': (0.05, (0.25, 0.15, 0.08))},
         {'match': [''], 's': 1.0, 'stretch': 1.0, 'vcol': True, 'fog': (0.12, WATER)}]}
ns['build'](C)
import bpy, bmesh
sc = bpy.data.scenes['L_water']; sc.render.film_transparent = True
meshes = [o for o in sc.objects if o.type == 'MESH' and not o.hide_render]


def parts(o):
    bm = bmesh.new(); bm.from_mesh(o.data); bm.faces.ensure_lookup_table(); bm.verts.ensure_lookup_table()
    return bm, [(p, np.array([v.co[:] for v in {v for f in p for v in f.verts}])) for p in ns['_islands'](bm)]


# The rock islands: everything growing on one shares its centre.
rocks = []
for o in meshes:
    if o.name.startswith('Sekityu'):
        bm, ps = parts(o); bm.free()
        for _, co in ps:
            lo, hi = co[:, 0].min(), co[:, 0].max()
            for r in rocks:
                if lo < r[1] and hi > r[0]:
                    r[0], r[1] = min(lo, r[0]), max(hi, r[1]); break
            else:
                rocks.append([lo, hi])
print('ROCKS', [[round(v) for v in r] for r in rocks])
for o in meshes:
    if o.name.startswith('Sekityu'):
        # Its vertex colours are reddish, the game shows blue rock: use them as shading only.
        ca = o.data.color_attributes['Attribute']; v = np.empty(len(ca.data) * 4, np.float32); ca.data.foreach_get('color', v)
        v = v.reshape(-1, 4); v[:, :3] = np.clip(v[:, :3].min(1) ** 0.5 * 1.15, 0.3, 1)[:, None]; ca.data.foreach_set('color', v.ravel())
        dark = {l.vertex_index for l in o.data.loops if o.data.vertices[l.vertex_index].co.z < -365}   # the foot lies in shadow
        for i, c in enumerate(ca.data):
            if (o.data.loops[i].vertex_index if ca.domain == 'CORNER' else i) in dark:
                c.color = (0.03, 0.03, 0.03, 1)
    bm, ps = parts(o); dead = []
    far = o.name.startswith('Hiratake')
    moved = set()
    for i, (faces, co) in enumerate(ps):
        cx, cy = (co[:, 0].min() + co[:, 0].max()) / 2, co[:, 1].mean()
        # A few stray caps stand right in front of the camera; the game shows only a few fish at a time.
        if (far and cy < 7000) or (o.name.startswith('pPlane71') and i % 27):
            dead += faces; continue
        if not far and not o.name.startswith(('pSphere', 'pPlane44', 'Sand10', 'Maru', 'Stone')) and co[:, 2].max() > -500:
            r = min(rocks, key=lambda r: max(r[0] - cx, cx - r[1], 0))
            if max(r[0] - cx, cx - r[1]) < 60:
                cx = (r[0] + r[1]) / 2
        at = cx * (FAR if far else 1.0)
        if not -4000 <= at < 4000:
            dead += faces; continue
        for v in {v for f in faces for v in f.verts}:
            if v in moved:   # two parts can touch in a single vertex
                continue
            moved.add(v); s = DIST / v.co.y
            v.co.x = at + (v.co.x - cx) * s; v.co.z = CAM_Z + (v.co.z - CAM_Z) * s
    bmesh.ops.delete(bm, geom=dead, context='FACES'); bm.to_mesh(o.data); bm.free()
    for j in (-1, 1):
        c = o.copy(); c.location.x += j * 8000; sc.collection.objects.link(c)
ns['render'](C, os.path.abspath(out), int(H), int(spp))
# Second pass for water_post.py: red = how far a surface faces up, green = how edge-on it is,
# blue = distance to the camera (near 0, far 1).
for m in {o.active_material for o in sc.objects if o.type == 'MESH' and not o.hide_render}:
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
    geo = nt.nodes.new('ShaderNodeNewGeometry'); sep = nt.nodes.new('ShaderNodeSeparateXYZ')
    rng = nt.nodes.new('ShaderNodeMapRange')
    rng.inputs['From Min'].default_value = 3600; rng.inputs['From Max'].default_value = 12000
    nt.links.new(geo.outputs['Position'], sep.inputs[0]); nt.links.new(sep.outputs['Y'], rng.inputs['Value'])
    up = nt.nodes.new('ShaderNodeSeparateXYZ'); half = nt.nodes.new('ShaderNodeMapRange'); half.inputs['From Min'].default_value = -1
    nt.links.new(geo.outputs['Normal'], up.inputs[0]); nt.links.new(up.outputs['Z'], half.inputs['Value'])
    lw = nt.nodes.new('ShaderNodeLayerWeight'); lw.inputs['Blend'].default_value = 0.5
    rgb = nt.nodes.new('ShaderNodeCombineColor')
    nt.links.new(half.outputs[0], rgb.inputs[0]); nt.links.new(lw.outputs['Facing'], rgb.inputs[1]); nt.links.new(rng.outputs[0], rgb.inputs[2])
    nt.links.new(rgb.outputs[0], bsdf.inputs['Emission Color']); bsdf.inputs['Emission Strength'].default_value = 1
ns['render'](C, os.path.abspath(out).replace('.png', '_shape.png'), int(H), 16)
