# NSMBU (WU) course viewer backgrounds

The NSMBU style has no flat background sheet: the game draws a 3D model. These
scripts turn a Blender scene of that model into the tileable PNG the course
viewer uses (`AvaloniaApp/Assets/CourseViewer/background/WU-<theme>.png`).

## Overworld

Source: ThePalmetto's Blender scene `Overworld.blend` (built on KartMakerBrosU's
model rip), with the textures from the rip next to it. `render_overworld.py`
keeps the scene's own materials and adds what a repeating background needs:

- textures relinked to the rip folder (`TEX` at the top of the script)
- transmission switched off (the OBJ import made every material glass-like)
- ground strips repeated sideways and a floor plane, so the edges are only grass
- a sky gradient measured from ThePalmetto's render instead of the finite sky plane
- clouds limited to the frame, the nearest bush row removed
- an equirectangular panorama camera in Cycles

In Blender 5.x, with `Overworld.blend` open, run from the Python console:

```
ns = {}; exec(open('render_overworld.py').read(), ns)
ns['setup'](ns['DEFAULT_P'])
ns['render']('render.png', 9360, 2160, 96)
```

The viewer shows a 27 tile high part of it, at the size the game uses (the whole render would be
40 tiles high). Cut that part out, make it tileable and start the image just before the mountain:

```
python -c "from PIL import Image; Image.open('render.png').convert('RGB').crop((0,462,9360,1920)).save('crop.png')"
python make_tileable.py crop.png tiled.png 8560 800
python -c "from PIL import Image; import numpy as np; a=np.roll(np.asarray(Image.open('tiled.png')),-2924,1); Image.fromarray(a).resize((6341,1080),Image.LANCZOS).save('WU-overworld.png')"
```

`make_tileable.py` crossfades the extra 800 px on the right into the left edge
(over grass and sky only), so the panel repeats without a seam. A `*_x3.png`
preview shows three copies.

## Other themes

Each theme comes from its own model rip on The Models Resource. Like the game, the
renders treat the model as depth layers: an orthographic camera, with each layer
scaled by its own factor (nearer layers are bigger). Every layer repeats with a
period that fits the frame, so the result tiles.

- `blender_layers.py`: generic layered renderer, `build(cfg)` / `render(cfg, out, H, samples)`.
  `vcol` multiplies the texture by the mesh's vertex colours, as the game does.
- `render_water.py`: underwater corals on a transparent background (1080 px, 48 samples), and a second image with
  the shape of the surfaces and their distance, which the filter needs.
  `water_post.py` puts them on the backdrop (the rip's `BG` mesh rendered alone and made tileable),
  graded to the game's water colours, and is the underwater filter: sunlight from above, haze by depth,
  the light net on the rocks (`ami.png` from the rip), light shafts and a soft glow. Finally the image is rolled 1340 px
  to the left, so a course starts at the same big island as in the game.
- `render_underground.py`: the continuous cave wall and a second pass with only the side light (1080 px, 48 samples).
  `underground_post.py` combines both and grades them to the game's dark blue.
- `render_ghost.py`: ghost house, matched to an in-game screenshot (uses `blender_layers.py` and `flame.png`).
  `ghost_post.py` adds the darkness above the arches.
- `render_airship.py`: airship sky, built from the rip's cloud textures at the size the game shows.
- `render_castle.py`: castle scene with flames, soft window light and desaturated columns.
  `castle_post.py` adds the lava glow and downscales the render to 1080 px.
  `flame.png` is the flame card. The current image uses `build({'n_front': 1, 'z_lo': -400, 'z_hi': 440,
  'cam_y': 500, 'zc': -50, 'key_str': 9.0, 'mid_dim': 0.35, 'back_dim': 0.25,
  's': {'mid': 0.34, 'back': 0.25, 'cloud': 0.24, 'sky': 0.25}})`, rendered at 8846x2160.
  `beam_alpha` sets how strong the light shafts are.
- `dae_to_obj.py`: Blender 5 can no longer import COLLADA, so this converts the ghost house `.dae` to OBJ.

Every image fills the full course height of 27 tiles (`WuBackgroundTiles` in `CoursePreviewControl.cs`).
