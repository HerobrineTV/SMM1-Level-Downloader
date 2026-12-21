"""NSMBU castle background, staged like the game (live Blender via MCP).

The game draws the castle as depth layers: a big pillar row in front, a colonnade behind,
the window wall far back. An orthographic camera with each layer scaled by its perspective
factor (focal / depth) gives that look and still tiles exactly: every layer's scale is rounded
so a whole number of its periods fits the frame.

exec(open(path).read(), ns); ns['build'](P); ns['render'](out, W, H, samples)
"""
import bpy, bmesh, math

MODEL = r'Castle\WU_DV_castle.obj'  # path to the castle rip
DEFAULTS = dict(
    cam_y=-520.0, zc=-100.0, n_front=2,
    periods=dict(front=3440.0, mid=3440.0, back=2280.0, cloud=2070.0),
    z_lo=-900.0, z_hi=900.0,
    self_stone=0.18, stone_tint=(0.62, 0.78, 0.72),
    key_rot=(150.0, 0.0, -15.0), key_col=(1.0, 0.42, 0.12), key_str=4.0,
    fill_rot=(60.0, 0.0, 30.0), fill_col=(0.55, 0.75, 1.0), fill_str=0.5,
    win_col=(1.0, 0.6, 0.42), win_str=0.9, beam_col=(1.0, 0.6, 0.45), beam_str=0.5,
    back_dim=0.55, mid_dim=0.8, glow_back=400.0,
    sky_col=(0.9, 0.35, 0.15), cloud_col=(0.08, 0.02, 0.03),
    torch_col=(1.0, 0.55, 0.2), torch_str=3.0,
    stone_sat=0.72, beam_alpha=0.00008,
    flame_img='flame.png', flame_str=0.8, flame_h=1.7, flame_aspect=798/1176, flame_sink=0.1, beam_shear=(0.45, 0.9),
)


def _scene():
    win = bpy.context.window_manager.windows[0]
    sc = bpy.data.scenes.get('Castle2') or bpy.data.scenes.new('Castle2')
    win.scene = sc
    return win, sc


def _islands(bm):
    seen, out = set(), []
    for f in bm.faces:
        if f.index in seen:
            continue
        stack, part = [f], []
        seen.add(f.index)
        while stack:
            a = stack.pop(); part.append(a)
            for e in a.edges:
                for b in e.link_faces:
                    if b.index not in seen:
                        seen.add(b.index); stack.append(b)
        out.append(part)
    return out


def _split_by_depth(sc, ob, limit=3000.0):
    """Arch and dish objects hold both the front row and the colonnade: split them."""
    near = ob.copy(); near.data = ob.data.copy(); sc.collection.objects.link(near)
    for target, keep_near in ((ob, False), (near, True)):
        bm = bmesh.new(); bm.from_mesh(target.data); bm.faces.ensure_lookup_table()
        dead = []
        for part in _islands(bm):
            ys = [v.co.y for f in part for v in f.verts]
            is_near = (sum(ys) / len(ys)) < limit
            if is_near != keep_near:
                dead.extend(part)
        bmesh.ops.delete(bm, geom=dead, context='FACES')
        bm.to_mesh(target.data); bm.free()
    return near


def _mat(mat, P, kind):
    nt = mat.node_tree
    bsdf = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
    tex = next((n for n in nt.nodes if n.type == 'TEX_IMAGE'), None)
    for l in list(nt.links):
        if l.to_node == bsdf:
            nt.links.remove(l)
    for s in ('Transmission Weight', 'Coat Weight', 'Sheen Weight', 'Subsurface Weight', 'Specular IOR Level', 'Metallic'):
        if s in bsdf.inputs:
            bsdf.inputs[s].default_value = 0.0
    bsdf.inputs['Roughness'].default_value = 1.0
    bsdf.inputs['Base Color'].default_value = (0, 0, 0, 1)

    def tinted(rgb, sat=1.0):
        if tex is None:
            c = nt.nodes.new('ShaderNodeRGB'); c.outputs[0].default_value = (*rgb, 1)
            return c.outputs[0]
        m = nt.nodes.new('ShaderNodeMix'); m.data_type = 'RGBA'; m.blend_type = 'MULTIPLY'
        m.inputs['Factor'].default_value = 1.0; m.inputs['B'].default_value = (*rgb, 1)
        src = tex.outputs['Color']
        if sat != 1.0:
            hs = nt.nodes.new('ShaderNodeHueSaturation'); hs.inputs['Saturation'].default_value = sat
            nt.links.new(src, hs.inputs['Color']); src = hs.outputs['Color']
        nt.links.new(src, m.inputs['A'])
        return m.outputs['Result']

    if tex is not None:
        tex.interpolation = 'Cubic'
        nt.links.new(tex.outputs['Alpha'], bsdf.inputs['Alpha'])
    if kind == 'sky':
        bsdf.inputs['Emission Color'].default_value = (*P['sky_col'], 1); bsdf.inputs['Emission Strength'].default_value = 1.0
    elif kind == 'cloud':
        nt.links.new(tinted(P['cloud_col']), bsdf.inputs['Emission Color']); bsdf.inputs['Emission Strength'].default_value = 1.0
    elif kind == 'window':
        nt.links.new(tinted(P['win_col']), bsdf.inputs['Emission Color']); bsdf.inputs['Emission Strength'].default_value = P['win_str']
    elif kind == 'beam':
        # Additive shafts: light is added on top and blocks nothing, so the window tracery
        # and everything behind stays visible however many shaft faces overlap.
        am = nt.nodes.new('ShaderNodeMath'); am.operation = 'MULTIPLY'; am.inputs[1].default_value = P['beam_alpha']
        nt.links.new(tex.outputs['Alpha'], am.inputs[0])
        em = nt.nodes.new('ShaderNodeEmission'); nt.links.new(tinted(P['beam_col']), em.inputs['Color'])
        nt.links.new(am.outputs[0], em.inputs['Strength'])
        tr = nt.nodes.new('ShaderNodeBsdfTransparent')
        add = nt.nodes.new('ShaderNodeAddShader')
        nt.links.new(em.outputs[0], add.inputs[0]); nt.links.new(tr.outputs[0], add.inputs[1])
        out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
        nt.links.new(add.outputs[0], out.inputs['Surface'])
    elif kind == 'torch':
        nt.links.new(tinted(P['torch_col']), bsdf.inputs['Emission Color']); bsdf.inputs['Emission Strength'].default_value = P['torch_str']
    else:
        dim = {'back': P['back_dim'], 'mid': P['mid_dim']}.get(kind, 1.0)
        col = tinted(tuple(c * dim for c in P['stone_tint']), P['stone_sat'])
        nt.links.new(col, bsdf.inputs['Base Color']); nt.links.new(col, bsdf.inputs['Emission Color'])
        bsdf.inputs['Emission Strength'].default_value = P['self_stone']


def _flame_material(P):
    """Additive flame card: the image's black background adds no light."""
    m = bpy.data.materials.get('castle_flame') or bpy.data.materials.new('castle_flame')
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    tex = nt.nodes.new('ShaderNodeTexImage'); tex.image = bpy.data.images.load(P['flame_img'], check_existing=True)
    tex.extension = 'CLIP'
    em = nt.nodes.new('ShaderNodeEmission'); em.inputs['Strength'].default_value = P['flame_str']
    nt.links.new(tex.outputs['Color'], em.inputs['Color'])
    tr = nt.nodes.new('ShaderNodeBsdfTransparent')
    add = nt.nodes.new('ShaderNodeAddShader')
    nt.links.new(em.outputs[0], add.inputs[0]); nt.links.new(tr.outputs[0], add.inputs[1])
    out = nt.nodes.new('ShaderNodeOutputMaterial'); nt.links.new(add.outputs[0], out.inputs['Surface'])
    return m


def _add_flames(o, P):
    """Put a camera-facing flame card on top of every torch cup in the mesh."""
    me = o.data
    bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table()
    cups = []
    for part in _islands(bm):
        vs = {v for f in part for v in f.verts}
        xs = [v.co.x for v in vs]; ys = [v.co.y for v in vs]; zs = [v.co.z for v in vs]
        cups.append(((min(xs) + max(xs)) / 2, min(ys), max(zs), max(xs) - min(xs)))
    # A sconce is several islands (cup, stem, wall plate): only the topmost one gets a flame.
    cups = [c for c in cups if not any(abs(o[0] - c[0]) < max(o[3], c[3]) and o[2] > c[2] for o in cups)]
    me.materials.append(_flame_material(P))
    slot = len(me.materials) - 1
    uv = bm.loops.layers.uv.active or bm.loops.layers.uv.new()
    aspect = P['flame_aspect']
    for cx, y, top, w in cups:
        h = w * P['flame_h']; hw = h * aspect / 2; z0 = top - h * P['flame_sink']
        y -= 2.0
        vs = [bm.verts.new((cx - hw, y, z0)), bm.verts.new((cx + hw, y, z0)),
              bm.verts.new((cx + hw, y, z0 + h)), bm.verts.new((cx - hw, y, z0 + h))]
        f = bm.faces.new(vs); f.material_index = slot
        for loop, (u, v) in zip(f.loops, ((0, 0), (1, 0), (1, 1), (0, 1))):
            loop[uv].uv = (u, v)
    bm.to_mesh(me); bm.free()


def build(P=None):
    P = dict(DEFAULTS, **(P or {}))
    win, sc = _scene()
    for o in list(sc.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    with bpy.context.temp_override(window=win, scene=sc):
        bpy.ops.wm.obj_import(filepath=MODEL, use_split_groups=True, use_split_objects=True)
    obs = [o for o in sc.objects if o.type == 'MESH']
    from mathutils import Matrix
    for o in obs:  # bake the import rotation so vertex y is depth
        o.data.transform(o.matrix_world); o.matrix_world = Matrix.Identity(4)
    for o in list(obs):
        if o.name.startswith(('Arch01', 'Dish01')):
            obs.append(_split_by_depth(sc, o))

    yf = 1200.0
    focal = yf - P['cam_y']
    frame_w = P['n_front'] * P['periods']['front']
    xc = frame_w / 2
    for o in obs:
        if o.name.startswith('Yougan'):
            o.hide_render = True
            continue
        ys = [v.co.y for v in o.data.vertices]
        if not ys:
            continue
        y = sum(ys) / len(ys)
        mname = o.active_material.name.split('.')[0] if o.active_material else ''
        if y < 3000:
            layer, kind = 'front', 'stone'
        elif y < 7000:
            layer, kind = 'mid', 'mid'
        else:
            layer, kind = ('cloud' if o.name.startswith('kumo') else 'back'), 'back'
        if mname == 'kabe_oku':
            layer, kind = 'sky', 'sky'
        elif o.name.startswith('kumo'):
            kind = 'cloud'
        elif mname == 'mado_light':
            kind = 'window'
        elif mname == 'mado_hikari':
            kind, layer = 'beam', 'back'
            # Seen straight on, the shafts cover their own window. Lean them down and sideways so
            # they fall from the window across the room, as the game's slanted view shows them.
            kx, kz = P['beam_shear']
            y0 = max(ys)
            for v in o.data.vertices:
                d = v.co.y - y0
                v.co.x += kx * d; v.co.z += kz * d
        elif mname == 'shokudai':
            kind = 'torch'
        if o.active_material and o.active_material.use_nodes:
            # Front and colonnade halves of a split object share one material: give each its own.
            o.active_material = o.active_material.copy()
            _mat(o.active_material, P, kind)
        if kind == 'torch' and P.get('flame_img'):
            _add_flames(o, P)
        o.visible_shadow = kind not in ('beam', 'window', 'sky', 'cloud')
        depth = (9300.0 if layer in ('back', 'sky') else 9674.0 if layer == 'cloud' else y) - P['cam_y']
        s = focal / depth
        if layer == 'front':
            s = 1.0
        s = P.get('s', {}).get(layer, s)
        per = P['periods'].get(layer)
        if per:
            n = max(1, round(frame_w / (per * s)))
            s = frame_w / (n * per)
        o['layer'] = layer; o['s'] = s
        o.scale = (s * (6 if layer == 'sky' else 1), 1, s)
        # The glow plane sits in front of the window tracery in the rip; put it behind so the tracery shows.
        o.location = (xc * (1 - s), P['glow_back'] if kind == 'window' else 0, P['zc'] * (1 - s))
        if per:
            step = per * s
            k = int(math.ceil((frame_w * 1.5) / step)) + 3
            for j in range(-k, k + 1):
                if j:
                    c = o.copy(); c.location.x += j * step; sc.collection.objects.link(c)

    cd = bpy.data.cameras.get('c2cam') or bpy.data.cameras.new('c2cam')
    cd.type = 'ORTHO'; cd.sensor_fit = 'HORIZONTAL'; cd.ortho_scale = frame_w
    cd.clip_start, cd.clip_end = 1, 100000
    cam = bpy.data.objects.new('c2cam', cd); sc.collection.objects.link(cam)
    cam.location = (xc, -20000, (P['z_lo'] + P['z_hi']) / 2); cam.rotation_euler = (math.radians(90), 0, 0)
    sc.camera = cam
    for name in ('key', 'fill'):
        ld = bpy.data.lights.new('c2_' + name, 'SUN'); ld.energy = P[name + '_str']; ld.color = P[name + '_col']
        ld.angle = math.radians(15)
        lo = bpy.data.objects.new('c2_' + name, ld); lo.rotation_euler = tuple(math.radians(a) for a in P[name + '_rot'])
        sc.collection.objects.link(lo)
    w = bpy.data.worlds.get('c2world') or bpy.data.worlds.new('c2world')
    sc.world = w; w.use_nodes = True
    w.node_tree.nodes['Background'].inputs['Color'].default_value = (0.004, 0.006, 0.008, 1)
    sc.render.engine = 'CYCLES'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
    for d in prefs.devices:
        d.use = d.type == 'OPTIX'
    sc.cycles.device = 'GPU'; sc.cycles.use_denoising = True
    sc.cycles.transparent_max_bounces = 512; sc.cycles.max_bounces = 0
    sc.view_settings.view_transform = 'Standard'
    return P, frame_w


def render(out_path, W, H, samples=64):
    win, sc = _scene()
    sc.cycles.samples = samples
    sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage = W, H, 100
    sc.render.image_settings.file_format = 'PNG'; sc.render.filepath = out_path
    with bpy.context.temp_override(window=win, scene=sc):
        bpy.ops.render.render(write_still=True)
