# NSMBU (WU) course viewer backgrounds

The NSMBU style has no flat background sheet: the game draws a 3D model. These
scripts render the ripped model (OBJ + textures) to the tileable PNG the course
viewer uses (`AvaloniaApp/Assets/CourseViewer/background/WU-<theme>.png`).

Needs Python 3 with `numpy` and `pillow`.

```
python render_model.py "<model folder>" render.png 944 512 persp 127 368 3000 30.27
python make_tileable.py render.png WU-overworld.png 832 112
```

`render_model.py` draws the model with a perspective camera (looking down -Z),
sorts triangles back to front and blends them with their texture alpha. The raw
textures are colour data the game shader still tints, so the script grades them
(greens shifted toward yellow and brightened, clouds lit white, shadow decals
drawn as soft shade, light distance fog). The ground strips are repeated
sideways so the panel edges are only grass and sky.

`make_tileable.py` crossfades the extra 112 px on the right into the left edge,
so the panel repeats without a seam. A `*_x3.png` preview shows three copies.
