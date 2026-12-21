"""NSMBU cave wall, matched to an in-game screenshot.
blender -b -P render_underground.py -- <Underground.obj> <out.png> <height px> <samples>
Writes out.png (the wall) and out_edge.png (only the facets that catch light from the side);
underground_post.py combines them."""
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ns = {}; exec(open(os.path.join(HERE, 'blender_layers.py'), encoding='utf8').read(), ns)
model, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
# The rock curtain is 925 units wide and repeats seamlessly. polySurface477 (fallen pillars) and
# polySurface460 (water streaks) are not part of what the game shows here.
C = {'scene': 'L_under', 'model': model, 'tex': os.path.dirname(model),
     'frame_w': 925, 'xc': 1890, 'zc': 0, 'z_lo': -222, 'z_hi': 253,
     'layers': [{'match': ['back'], 's': 1, 'stretch': 1.0, 'alpha': False, 'tint': (0.01, 0.02, 0.05)},
                {'match': ['polySurface181'], 's': 1.0, 'stretch': 1.0, 'alpha': False, 'emit': 0.05, 'lit': 1, 'fog': (0.5, (0.1, 0.1, 0.1))}],
     'lights': [((75, 0, 60), (1, 1, 1), 1.8), ((95, 0, -60), (1, 1, 1), 0.4)]}
ns['build'](C)
import bpy, math
sc = bpy.data.scenes['L_under']
for o in [o for o in sc.objects if o.name.startswith('polySurface181')]:
    for j in range(-4, 5):
        if j:
            c = o.copy(); c.location.x += j * 925; sc.collection.objects.link(c)
        # A lower copy just behind closes the gaps above the boulders.
        c = o.copy(); c.location.x += j * 925; c.location.y += 300; c.location.z -= 90; sc.collection.objects.link(c)
ns['render'](C, os.path.abspath(out), int(H), int(spp))
suns = [o for o in sc.objects if o.type == 'LIGHT']
suns[1].data.energy = 0; suns[0].data.energy = 3; suns[0].rotation_euler = (math.radians(88), 0, math.radians(88))
for m in {o.active_material for o in sc.objects if o.name.startswith('polySurface181')}:
    for n in m.node_tree.nodes:   # plain white: this pass is about the facets, not the texture
        if n.type == 'MIX' and n.blend_type == 'MIX':
            n.inputs['Factor'].default_value = 1; n.inputs['B'].default_value = (0.3, 0.3, 0.3, 1)
ns['render'](C, os.path.abspath(out).replace('.png', '_edge.png'), int(H), int(spp))
