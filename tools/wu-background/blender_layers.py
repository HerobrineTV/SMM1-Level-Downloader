"""Generic layered NSMBU background renderer (live Blender via MCP).

The game draws these backgrounds as depth layers with their own parallax. We use an orthographic
camera and give each layer its own scale (bigger = nearer). To tile, every layer is reduced to a
window of world width frame_w / s around its centre (islands outside are dropped) and repeated with
that period, so the panel repeats without a seam. Periodic layers can give their own period instead.

ns = {}; exec(open(path).read(), ns)
ns['build'](CFG); ns['render'](out, W, H, samples)
"""
import bpy, bmesh, math, os
from mathutils import Matrix


def _scene(name):
    win = bpy.context.window_manager.windows[0]
    sc = bpy.data.scenes.get(name) or bpy.data.scenes.new(name)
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


def _trim(ob, lo, hi):
    bm = bmesh.new(); bm.from_mesh(ob.data); bm.faces.ensure_lookup_table()
    dead = []
    for part in _islands(bm):
        xs = [v.co.x for f in part for v in f.verts]
        cx = sum(xs) / len(xs)
        if not lo <= cx < hi:
            dead.extend(part)
    bmesh.ops.delete(bm, geom=dead, context='FACES')
    bm.to_mesh(ob.data); bm.free()


def _material(mat, L):
    nt = mat.node_tree
    bsdf = next((n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED'), None)
    if bsdf is None:
        bsdf = nt.nodes.new('ShaderNodeBsdfPrincipled')
        out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
        nt.links.new(bsdf.outputs[0], out.inputs['Surface'])
    tex = next((n for n in nt.nodes if n.type == 'TEX_IMAGE'), None)
    for l in list(nt.links):
        if l.to_node == bsdf:
            nt.links.remove(l)
    for s in ('Transmission Weight', 'Coat Weight', 'Sheen Weight', 'Subsurface Weight', 'Specular IOR Level', 'Metallic'):
        if s in bsdf.inputs:
            bsdf.inputs[s].default_value = 0.0
    bsdf.inputs['Roughness'].default_value = 1.0
    bsdf.inputs['Base Color'].default_value = (0, 0, 0, 1)
    bsdf.inputs['Alpha'].default_value = 1.0  # the FBX importer leaves 0 on some materials
    if tex is None:
        c = nt.nodes.new('ShaderNodeRGB'); c.outputs[0].default_value = (*L.get('flat', (0.5, 0.5, 0.5)), 1)
        col = c.outputs[0]
    else:
        tex.interpolation = 'Cubic'
        col = tex.outputs['Color']
        if L.get('alpha', True):
            a = tex.outputs['Alpha']
            if L.get('alpha_mul', 1.0) != 1.0:
                m = nt.nodes.new('ShaderNodeMath'); m.operation = 'MULTIPLY'; m.inputs[1].default_value = L['alpha_mul']
                nt.links.new(a, m.inputs[0]); a = m.outputs[0]
            nt.links.new(a, bsdf.inputs['Alpha'])
    if L.get('ramp'):
        # Grey game textures: map brightness onto colours (the game shader does this).
        bw = nt.nodes.new('ShaderNodeRGBToBW'); nt.links.new(col, bw.inputs[0])
        ramp = nt.nodes.new('ShaderNodeValToRGB'); els = ramp.color_ramp.elements
        stops = L['ramp']
        els[0].position, els[0].color = stops[0][0], (*stops[0][1], 1)
        els[1].position, els[1].color = stops[-1][0], (*stops[-1][1], 1)
        for p, c in stops[1:-1]:
            e = els.new(p); e.color = (*c, 1)
        src = bw.outputs[0]
        if L.get('ramp_by') == 'z':
            tc = nt.nodes.new('ShaderNodeTexCoord'); sep = nt.nodes.new('ShaderNodeSeparateXYZ')
            nt.links.new(tc.outputs['Generated'], sep.inputs[0]); src = sep.outputs['Z']
        nt.links.new(src, ramp.inputs['Fac'])
        col = ramp.outputs['Color']
    if L.get('vcol'):
        # The game multiplies the texture by the mesh's vertex colours: that is what makes one coral red, the next blue.
        vc = nt.nodes.new('ShaderNodeVertexColor'); vc.layer_name = 'Attribute'
        m = nt.nodes.new('ShaderNodeMix'); m.data_type = 'RGBA'; m.blend_type = 'MULTIPLY'
        m.inputs['Factor'].default_value = 1.0
        nt.links.new(col, m.inputs['A']); nt.links.new(vc.outputs['Color'], m.inputs['B']); col = m.outputs['Result']
    if L.get('sat', 1.0) != 1.0:
        hs = nt.nodes.new('ShaderNodeHueSaturation'); hs.inputs['Saturation'].default_value = L['sat']
        nt.links.new(col, hs.inputs['Color']); col = hs.outputs['Color']
    if L.get('tint'):
        m = nt.nodes.new('ShaderNodeMix'); m.data_type = 'RGBA'; m.blend_type = 'MULTIPLY'
        m.inputs['Factor'].default_value = 1.0; m.inputs['B'].default_value = (*L['tint'], 1)
        nt.links.new(col, m.inputs['A']); col = m.outputs['Result']
    if L.get('fog'):
        m = nt.nodes.new('ShaderNodeMix'); m.data_type = 'RGBA'; m.blend_type = 'MIX'
        m.inputs['Factor'].default_value = L['fog'][0]; m.inputs['B'].default_value = (*L['fog'][1], 1)
        nt.links.new(col, m.inputs['A']); col = m.outputs['Result']
    if L.get('additive'):
        # Light shafts: add light on top and block nothing behind them.
        am = nt.nodes.new('ShaderNodeMath'); am.operation = 'MULTIPLY'; am.inputs[1].default_value = L['additive']
        nt.links.new(tex.outputs['Alpha'], am.inputs[0])
        em = nt.nodes.new('ShaderNodeEmission')
        nt.links.new(col, em.inputs['Color']); nt.links.new(am.outputs[0], em.inputs['Strength'])
        tr = nt.nodes.new('ShaderNodeBsdfTransparent'); add = nt.nodes.new('ShaderNodeAddShader')
        nt.links.new(em.outputs[0], add.inputs[0]); nt.links.new(tr.outputs[0], add.inputs[1])
        out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
        nt.links.new(add.outputs[0], out.inputs['Surface'])
        return
    nt.links.new(col, bsdf.inputs['Emission Color'])
    if L.get('lit', 0) > 0:
        nt.links.new(col, bsdf.inputs['Base Color'])
    bsdf.inputs['Emission Strength'].default_value = L.get('emit', 1.0)


def build(C):
    win, sc = _scene(C['scene'])
    for o in list(sc.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    with bpy.context.temp_override(window=win, scene=sc):
        if C['model'].lower().endswith('.fbx'):
            bpy.ops.import_scene.fbx(filepath=C['model'])
        else:
            bpy.ops.wm.obj_import(filepath=C['model'], use_split_groups=True, use_split_objects=True)
    for o in list(sc.objects):
        if o.type != 'MESH':
            bpy.data.objects.remove(o, do_unlink=True)
    for o in sc.objects:
        o.data = o.data.copy()
        o.data.transform(o.matrix_world); o.parent = None; o.matrix_world = Matrix.Identity(4)
    for img in bpy.data.images:
        if img.filepath and not os.path.exists(bpy.path.abspath(img.filepath)):
            p = os.path.join(C['tex'], os.path.splitext(os.path.basename(img.filepath.replace('\\', '/')))[0] + '.png')
            if os.path.exists(p):
                img.filepath = p; img.reload()

    frame_w = C['frame_w']; xc = C.get('xc', 0.0); zc = C.get('zc', 0.0)
    for o in list(sc.objects):
        L = next((L for L in C['layers'] if o.name.startswith(tuple(L['match']))), None)
        if L is None or L.get('hide'):
            o.hide_render = True
            continue
        if o.active_material and o.active_material.use_nodes:
            o.active_material = o.active_material.copy()
            _material(o.active_material, L)
        o.visible_shadow = L.get('shadow', False)
        if L.get('shear'):
            # Lean light shafts down and sideways: seen straight on they would cover their own window.
            y0 = max(v.co.y for v in o.data.vertices)
            for v in o.data.vertices:
                d = v.co.y - y0
                v.co.x += L['shear'][0] * d; v.co.z += L['shear'][1] * d
        s = L['s']; sz = L.get('sz', s)
        if L.get('stretch'):
            o.scale = (L['stretch'], 1, sz); o.location = (xc * (1 - L['stretch']), L.get('dy', 0), zc * (1 - sz))
            continue
        period = L.get('period')
        if period:
            n = max(1, round(frame_w / (period * s)))
            s = frame_w / (n * period); sz = L.get('sz', s)
            win_w = period
        else:
            win_w = frame_w / s
            c0 = L.get('cx', xc)
            _trim(o, c0 - win_w / 2, c0 + win_w / 2)
            # Shift so the window centre lands on the frame centre.
            o.data.transform(Matrix.Translation((xc - c0, 0, 0)))
        o.scale = (s, 1, sz)
        o.location = (xc * (1 - s) + L.get('dx', 0), L.get('dy', 0), zc * (1 - sz) + L.get('dz', 0))
        step = win_w * s
        k = int(math.ceil(frame_w / step)) + 2
        for j in range(-k, k + 1):
            if j:
                c = o.copy(); c.location.x += j * step; sc.collection.objects.link(c)

    cd = bpy.data.cameras.new(C['scene'] + '_cam'); cd.type = 'ORTHO'; cd.sensor_fit = 'HORIZONTAL'
    cd.ortho_scale = frame_w; cd.clip_start, cd.clip_end = 1, 1e6
    cam = bpy.data.objects.new(C['scene'] + '_cam', cd); sc.collection.objects.link(cam)
    # An orthographic camera may look down a little (pitch) and still tile sideways.
    pitch = math.radians(C.get('pitch', 0))
    cam.location = (xc, -1e5 * math.cos(pitch), (C['z_lo'] + C['z_hi']) / 2 + 1e5 * math.sin(pitch))
    cam.rotation_euler = (math.radians(90) - pitch, 0, 0)
    sc.camera = cam
    for i, (rot, col, en) in enumerate(C.get('lights', [])):
        ld = bpy.data.lights.new('%s_l%d' % (C['scene'], i), 'SUN'); ld.energy = en; ld.color = col; ld.angle = math.radians(15)
        lo = bpy.data.objects.new(ld.name, ld); lo.rotation_euler = tuple(math.radians(a) for a in rot)
        sc.collection.objects.link(lo)
    w = bpy.data.worlds.new(C['scene'] + '_w'); sc.world = w; w.use_nodes = True
    w.node_tree.nodes['Background'].inputs['Color'].default_value = (*C.get('world', (0, 0, 0)), 1)
    w.node_tree.nodes['Background'].inputs['Strength'].default_value = C.get('world_str', 1.0)
    sc.render.engine = 'CYCLES'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
    for d in prefs.devices:
        d.use = d.type == 'OPTIX'
    sc.cycles.device = 'GPU'; sc.cycles.use_denoising = True
    sc.cycles.transparent_max_bounces = 128; sc.cycles.max_bounces = 0
    sc.view_settings.view_transform = 'Standard'
    return frame_w


def render(C, out_path, H, samples=64):
    win, sc = _scene(C['scene'])
    W = round(H * C['frame_w'] / (C['z_hi'] - C['z_lo']))
    sc.cycles.samples = samples
    sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage = W, H, 100
    sc.render.image_settings.file_format = 'PNG'; sc.render.filepath = out_path
    with bpy.context.temp_override(window=win, scene=sc):
        bpy.ops.render.render(write_still=True)
    return W
