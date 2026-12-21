"""NSMBU airship sky, matched to an in-game screenshot.
blender -b -P render_airship.py -- <texture folder> <out.png> <height px> <samples>

The rip's clouds are flat cards whose grey textures the game shader tints and pulls into wind-blown
streaks (the ind_* textures shift the lookup sideways). This rebuilds those cards at the size the
game shows. One unit is one tile, z = 0 is the course bottom, the frame repeats every FRAME tiles."""
import bpy, math, os, sys
tex, out, H, spp = sys.argv[sys.argv.index('--') + 1:][:4]
FRAME, TOP = 26.0, 27.0
VIEW = 15.2  # tiles of game view in the image; the viewer stretches them to the full course height
bpy.ops.wm.read_homefile(use_empty=True)
sc = bpy.context.scene


def ramp_node(nt, src, stops):
    r = nt.nodes.new('ShaderNodeValToRGB'); e = r.color_ramp.elements
    e[0].position, e[0].color = stops[0][0], (*stops[0][1], 1)
    e[1].position, e[1].color = stops[-1][0], (*stops[-1][1], 1)
    for p, c in stops[1:-1]:
        e.new(p).color = (*c, 1)
    nt.links.new(src, r.inputs[0])
    return r.outputs['Color']


def srgb(r, g, b):
    return tuple(((v / 255 + 0.055) / 1.055) ** 2.4 if v > 10 else v / 255 / 12.92 for v in (r, g, b))


def card(image, x, z, w, h, depth, stops=None, alpha=1.0, wind=0.0, flip=False, rot=0.0, fade=None, seed=0.0, repeat_u=1.0):
    """A camera-facing card centred at x with its bottom at z, repeated so the frame tiles."""
    m = bpy.data.materials.new(image or 'sky'); m.use_nodes = True
    nt = m.node_tree; nt.nodes.clear(); L = nt.links.new
    tc = nt.nodes.new('ShaderNodeTexCoord'); sep = nt.nodes.new('ShaderNodeSeparateXYZ'); L(tc.outputs['UV'], sep.inputs[0])
    if image:
        uv = tc.outputs['UV']
        if wind:
            # Streaks: noise stretched along the wind. Only its peaks pull the cloud sideways.
            mp = nt.nodes.new('ShaderNodeMapping'); mp.inputs['Scale'].default_value = (w * 0.35, h * 1.5, 1)
            mp.inputs['Location'].default_value = (seed, seed * 1.7, 0); L(uv, mp.inputs[0])
            nz = nt.nodes.new('ShaderNodeTexNoise'); nz.inputs['Scale'].default_value = 1.0; nz.inputs['Detail'].default_value = 1.5
            L(mp.outputs[0], nz.inputs['Vector'])
            mr = nt.nodes.new('ShaderNodeMapRange'); mr.inputs['From Min'].default_value = 0.52; mr.inputs['From Max'].default_value = 0.8
            mr.inputs['To Max'].default_value = wind / w; L(nz.outputs[0], mr.inputs[0])
            cb = nt.nodes.new('ShaderNodeCombineXYZ'); L(mr.outputs[0], cb.inputs[0])
            sb = nt.nodes.new('ShaderNodeVectorMath'); sb.operation = 'SUBTRACT'; L(uv, sb.inputs[0]); L(cb.outputs[0], sb.inputs[1])
            uv = sb.outputs[0]
        t = nt.nodes.new('ShaderNodeTexImage'); t.image = bpy.data.images.load(os.path.join(tex, image), check_existing=True)
        t.interpolation = 'Cubic'; t.extension = 'EXTEND' if repeat_u == 1.0 else 'REPEAT'
        L(uv, t.inputs[0]); a = t.outputs['Alpha']
        bw = nt.nodes.new('ShaderNodeRGBToBW'); L(t.outputs['Color'], bw.inputs[0])
        col = ramp_node(nt, bw.outputs[0], stops)
        mu = nt.nodes.new('ShaderNodeMath'); mu.operation = 'MULTIPLY'; mu.use_clamp = True; mu.inputs[1].default_value = alpha
        L(a, mu.inputs[0]); a = mu.outputs[0]
        if fade:
            fr = nt.nodes.new('ShaderNodeMapRange'); fr.interpolation_type = 'SMOOTHSTEP'
            fr.inputs['From Min'].default_value, fr.inputs['From Max'].default_value = fade
            # A wavy edge; whole waves per card width, so it still tiles.
            edge = sep.outputs['Y']
            for waves, amp, phase in ((1, 0.035, 0.4), (3, 0.02, 1.9)):
                an = nt.nodes.new('ShaderNodeMath'); an.operation = 'MULTIPLY_ADD'; an.inputs[1].default_value = 2 * math.pi * waves / repeat_u; an.inputs[2].default_value = phase
                L(sep.outputs['X'], an.inputs[0])
                sn = nt.nodes.new('ShaderNodeMath'); sn.operation = 'SINE'; L(an.outputs[0], sn.inputs[0])
                ad = nt.nodes.new('ShaderNodeMath'); ad.operation = 'MULTIPLY_ADD'; ad.inputs[1].default_value = amp
                L(sn.outputs[0], ad.inputs[0]); L(edge, ad.inputs[2]); edge = ad.outputs[0]
            L(edge, fr.inputs[0])
            fm = nt.nodes.new('ShaderNodeMath'); fm.operation = 'MULTIPLY'; L(a, fm.inputs[0]); L(fr.outputs[0], fm.inputs[1]); a = fm.outputs[0]
    else:
        col, a = ramp_node(nt, sep.outputs['Y'], stops), None
    em = nt.nodes.new('ShaderNodeEmission'); L(col, em.inputs[0])
    o = nt.nodes.new('ShaderNodeOutputMaterial')
    if a is None:
        L(em.outputs[0], o.inputs[0])
    else:
        tr = nt.nodes.new('ShaderNodeBsdfTransparent'); mx = nt.nodes.new('ShaderNodeMixShader')
        L(a, mx.inputs[0]); L(tr.outputs[0], mx.inputs[1]); L(em.outputs[0], mx.inputs[2]); L(mx.outputs[0], o.inputs[0])
    me = bpy.data.meshes.new('card')
    c, s = math.cos(math.radians(rot)), math.sin(math.radians(rot))
    pts = [(-w / 2, -h / 2), (w / 2, -h / 2), (w / 2, h / 2), (-w / 2, h / 2)]
    me.from_pydata([(px * c - pz * s, 0, px * s + pz * c) for px, pz in pts], [], [(0, 1, 2, 3)])
    uvl = me.uv_layers.new()
    for i, (u, v) in enumerate(((0, 0), (1, 0), (1, 1), (0, 1))):
        uvl.data[i].uv = ((1 - u if flip else u) * repeat_u, v)
    me.materials.append(m)
    for k in (-1, 0, 1):
        ob = bpy.data.objects.new('card', me); ob.location = (x + k * FRAME, -depth, z + h / 2); sc.collection.objects.link(ob)


# Sky: colours measured from the screenshot, a deeper blue above it.
card(None, FRAME / 2, 0, FRAME, TOP, 0, [(0.2, srgb(120, 215, 250)), (0.33, srgb(20, 175, 245)), (0.48, srgb(18, 130, 230)), (1.0, srgb(10, 90, 205))])
white = [(0, srgb(255, 255, 255)), (1, srgb(255, 255, 255))]
streak = [(0, srgb(150, 195, 245)), (1, srgb(175, 210, 250))]
for x, z, w, h, r, al in ((3.0, 12.6, 9, 1.1, -9, 0.6), (18.6, 12.0, 12, 1.5, 9, 0.7), (9.5, 11.4, 7, 0.35, -2, 0.6),
                          (8.0, 18.5, 15, 1.4, 7, 0.4), (21.0, 22.0, 13, 1.1, -8, 0.35)):
    card('sora_kumo2.png', x, z, w, h, 1, streak, alpha=al, rot=r)
# Back row and the cloud towers.
back = [(0.0, srgb(170, 182, 238)), (0.25, srgb(198, 211, 250)), (0.6, srgb(235, 240, 255))]
tower = [(0.0, srgb(172, 187, 243)), (0.08, srgb(196, 210, 251)), (0.17, srgb(222, 231, 253)), (0.32, srgb(250, 252, 255))]
card('kumo_nyudo_b.png', 5.0, 4.0, 13, 5.6, 2, back, alpha=3, wind=1.6, seed=3)
card('kumo_nyudo_b.png', 18.0, 4.0, 13, 5.6, 2, back, alpha=3, wind=1.6, seed=8, flip=True)
card('kumo_nyudo_a.png', 12.6, 3.6, 16, 9.4, 3, tower, alpha=3, wind=1.8, seed=1)
card('kumo_nyudo_a.png', 25.0, 3.4, 15, 8.2, 3, tower, alpha=3, wind=1.8, seed=5)
card('kumo_nyudo_b.png', 9.0, 3.4, 14, 4.4, 4, back, alpha=3, wind=1.4, seed=11)
card('kumo_nyudo_b.png', 22.0, 3.4, 14, 4.0, 4, back, alpha=3, wind=1.4, seed=14)
# Sea of clouds: two bands, the front one brighter.
sea = [(0.0, srgb(165, 225, 240)), (0.5, srgb(198, 250, 250)), (1.0, srgb(236, 255, 253))]
card('Hightest_backLong2.png', FRAME / 2, -1.0, FRAME, 7.6, 5, sea, alpha=1.6, fade=(0.91, 0.82), repeat_u=2.0)
# Near clouds with their shadow trailing to the right.
near = [(0.0, srgb(150, 185, 232)), (0.35, srgb(190, 214, 245)), (0.75, srgb(247, 251, 255))]
for i, (x, z, w, h) in enumerate(((6.8, 3.6, 10.5, 4.4), (8.2, 6.2, 2.2, 0.9), (12.1, 5.6, 2.4, 0.8), (18.5, 5.0, 3.6, 1.3),
                                  (20.6, 5.6, 2.8, 1.1), (2.4, 5.2, 2.2, 1.0), (15.5, 4.2, 3.2, 1.2))):
    card('kumoA5.png', x, z, w, h, 6 + i * 0.1, near, alpha=1.0, wind=0.9, seed=20 + i)

cd = bpy.data.cameras.new('cam'); cd.type = 'ORTHO'; cd.sensor_fit = 'HORIZONTAL'; cd.ortho_scale = FRAME
cam = bpy.data.objects.new('cam', cd); sc.collection.objects.link(cam); sc.camera = cam
cam.location = (FRAME / 2, -50, VIEW / 2); cam.rotation_euler = (math.radians(90), 0, 0)
sc.render.engine = 'CYCLES'; sc.cycles.samples = int(spp); sc.cycles.use_denoising = False
sc.cycles.max_bounces = 0; sc.cycles.transparent_max_bounces = 64
prefs = bpy.context.preferences.addons['cycles'].preferences
prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
for d in prefs.devices:
    d.use = d.type == 'OPTIX'
sc.cycles.device = 'GPU'; sc.view_settings.view_transform = 'Standard'
sc.render.resolution_y = int(H); sc.render.resolution_x = round(int(H) * FRAME / VIEW); sc.render.resolution_percentage = 100
sc.render.image_settings.file_format = 'PNG'; sc.render.filepath = os.path.abspath(out)
bpy.ops.render.render(write_still=True)
