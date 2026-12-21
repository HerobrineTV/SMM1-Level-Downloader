"""NSMBU ghost house background, matched to an in-game screenshot.
blender -b -P render_ghost.py -- <ghost.obj> <out.png> <height px> <samples>

The frame holds three pillar pairs and two periods of the window wall, so it tiles. The viewer stretches it to the full course height. The wall is drawn at 1.5x: that gives the window size and spacing the game shows."""
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ns = {}; exec(open(os.path.join(HERE, 'blender_layers.py'), encoding='utf8').read(), ns)
model, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
WALL = dict(s=1.5, period=1430, dx=-310, dz=30)
C = {'scene': 'L_ghost', 'model': model, 'tex': os.path.dirname(model),
     'frame_w': 4290, 'xc': 1800, 'zc': -150, 'z_lo': -845, 'z_hi': 665,
     'layers': [
         {'match': ['haikei'], 's': 1, 'stretch': 3.0, 'alpha': False, 'flat': (0.02, 0.025, 0.09)},
         {'match': ['pPlane23'], 'hide': True},
         {'match': ['hashira'], 's': 2.0, 'period': 682.5, 'emit': 1.0, 'sat': 0.4, 'tint': (0.92, 0.98, 0.95)},
         {'match': ['polySurface35', 'polySurface34'], 'hide': True},
         dict(WALL, match=['polySurface3704__hikari'], additive=0.0035, tint=(0.25, 0.75, 0.85), shear=(0.5, 0.45)),
         dict(WALL, match=['polySurface3781'], dy=13, emit=0.16, tint=(0.16, 0.2, 0.6)),
         dict(WALL, match=['polySurface3704__garasu'], emit=0.3, tint=(0.4, 0.5, 1.0), alpha_mul=0.4),
         dict(WALL, match=['polySurface3704__kabe'], emit=0.24, tint=(0.8, 0.84, 1.0)),
         {'match': ['kabeyabure'], 'hide': True},
         {'match': ['polySurface2838'], 's': 3.0, 'period': 1430, 'dx': 190, 'dz': -130, 'dy': 300, 'emit': 0.4, 'alpha_mul': 0.22, 'tint': (0.75, 0.8, 0.85)},
         dict(WALL, match=['polySurface3704'], emit=0.42, sat=0.8, tint=(0.88, 0.92, 0.95)),
         {'match': [''], 'hide': True}],
     'world': (0, 0, 0)}
ns['build'](C)

# The candles burn in the game, but the rip has no flame: put a pale flame card on each.
import bpy
sc = bpy.data.scenes['L_ghost']
# The wall ends below the arch tops: a raised copy behind it fills the rest.
for o in [o for o in sc.objects if o.name.startswith('polySurface3704__kabe')]:
    c = o.copy(); c.location.z += 260; c.location.y += 60; sc.collection.objects.link(c)
fm = bpy.data.materials.new('ghost_flame'); fm.use_nodes = True
nt = fm.node_tree; b = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
ft = nt.nodes.new('ShaderNodeTexImage'); ft.image = bpy.data.images.load(os.path.join(HERE, 'flame.png')); ft.extension = 'CLIP'
nt.links.new(ft.outputs['Color'], b.inputs['Base Color'])
ns['_material'](fm, {'additive': 0.55, 'sat': 0.0, 'tint': (0.85, 0.88, 1.0)})
w, h = 75, 110
me = bpy.data.meshes.new('flame'); me.from_pydata([(-w / 2, 0, 0), (w / 2, 0, 0), (w / 2, 0, h), (-w / 2, 0, h)], [], [(0, 1, 2, 3)])
uv = me.uv_layers.new()
for i, c in enumerate(((0, 0), (1, 0), (1, 1), (0, 1))):
    uv.data[i].uv = c
me.materials.append(fm)
for i in range(3):
    o = bpy.data.objects.new('flame', me); o.location = (523 + i * 1430, -2000, -135); sc.collection.objects.link(o)
ns['render'](C, os.path.abspath(out), int(H), int(spp))
