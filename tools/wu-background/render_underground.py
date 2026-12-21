"""NSMBU cave wall, matched to an in-game screenshot.
blender -b -P render_underground.py -- <Underground.obj> <out.png> <height px> <samples>"""
import os, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ns = {}; exec(open(os.path.join(HERE, 'blender_layers.py'), encoding='utf8').read(), ns)
model, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
C = {'scene': 'L_under', 'model': model, 'tex': os.path.dirname(model),
     'frame_w': 1850, 'xc': 1500, 'zc': 0, 'z_lo': -250, 'z_hi': 90, 'pitch': 9,
     'layers': [{'match': ['back'], 's': 1, 'stretch': 1.0, 'alpha': False, 'tint': (0.01, 0.02, 0.05)},
                {'match': ['polySurface460'], 'hide': True},   # water streaks, not seen in the game
                {'match': [''], 's': 1.0, 'alpha': False, 'tint': (0.16, 0.36, 0.62), 'emit': 0.05, 'lit': 1}],
     'lights': [((75, 0, 60), (0.7, 0.9, 1.0), 1.8), ((95, 0, -60), (0.35, 0.35, 0.9), 0.5)]}
ns['build'](C)
ns['render'](C, os.path.abspath(out), int(H), int(spp))
