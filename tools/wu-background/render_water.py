"""NSMBU underwater corals on a transparent background, matched to an in-game screenshot.
blender -b -P render_water.py -- <WU_DV_water.fbx> <out.png> <height px> <samples>
water_post.py puts them on the graded backdrop."""
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ns = {}; exec(open(os.path.join(HERE, 'blender_layers.py'), encoding='utf8').read(), ns)
model, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
C = {'scene': 'L_water', 'model': model, 'tex': os.path.dirname(model),
     'frame_w': 8000, 'xc': 0, 'zc': 0, 'z_lo': -1000, 'z_hi': 1300,
     'layers': [
         {'match': ['Front1', 'BG'], 'hide': True},
         {'match': ['Hiratake'], 's': 0.7, 'tint': (0.62, 0.62, 0.62), 'fog': (0.55, (0.03, 0.21, 0.26))},
         {'match': ['Sekityu'], 's': 1.0, 'vcol': True, 'tint': (0.42, 0.5, 0.68)},
         {'match': ['pPlane71'], 's': 1.0},
         {'match': ['egg'], 's': 1.0, 'vcol': True, 'emit': 2.6, 'sat': 0.8},
         {'match': ['polySurface350'], 's': 1.0, 'emit': 0.9, 'tint': (0.7, 0.8, 1.0)},
         {'match': ['polySurface367'], 's': 1.0, 'tint': (0.45, 0.62, 0.6)},
         {'match': ['Sand10'], 's': 1.0, 'vcol': True, 'emit': 1.6, 'fog': (0.12, (0.05, 0.1, 0.12))},
         {'match': [''], 's': 1.0, 'vcol': True}]}
ns['build'](C)
import bpy, bmesh
sc = bpy.data.scenes['L_water']; sc.render.film_transparent = True
import numpy as np
for me in {o.data for o in sc.objects if o.type == 'MESH' and o.name.startswith('Sekityu')}:
    # Rock: the vertex colours are reddish, the game shows blue rock. Use them as shading only.
    ca = me.color_attributes['Attribute']; v = np.empty(len(ca.data) * 4, np.float32); ca.data.foreach_get('color', v)
    v = v.reshape(-1, 4); g = v[:, :3].min(1); print('ROCK', np.percentile(g, [5, 25, 50, 75, 95]).round(3))
    v[:, :3] = np.clip(g ** 0.5 * 1.15, 0.12, 1)[:, None]; ca.data.foreach_set('color', v.ravel())
seen = set()
for o in sc.objects:
    if o.type != 'MESH' or o.data.name in seen or not o.name.startswith(('Hiratake', 'pPlane71')):
        continue
    seen.add(o.data.name)
    bm = bmesh.new(); bm.from_mesh(o.data); bm.faces.ensure_lookup_table()
    if o.name.startswith('Hiratake'):   # a few stray caps stand right in front of the camera
        dead = [f for f in bm.faces if f.calc_center_median().y < 7000]
    else:                               # the game shows only two or three fish at a time
        dead = [f for i, part in enumerate(ns['_islands'](bm)) if i % 9 for f in part]
    bmesh.ops.delete(bm, geom=dead, context='FACES'); bm.to_mesh(o.data); bm.free()
ns['render'](C, os.path.abspath(out), int(H), int(spp))
