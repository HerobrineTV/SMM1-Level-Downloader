"""Turn the Palmetto Overworld.blend scene into a tileable panorama (run inside Blender after opening the file).

Keeps Palmetto's own materials and colours; adds what a repeating background needs:
textures relinked to wu-assets, glass transmission off, ground strips repeated sideways,
a floor plane, a sky gradient instead of the finite sky plane, clouds limited to the frame,
and an equirectangular camera.
"""
import bpy, math, os

TEX = r'D:\Projekte\wu-assets\model-overworld'
GROUND = ('file13SG', 'file14SG', 'file15SG', 'file16SG', 'file17SG', 'file4SG', 'file2SG', 'file11SG')


def setup(P):
    sc = bpy.context.scene
    for i in bpy.data.images:
        if i.filepath:
            p = os.path.join(TEX, os.path.basename(i.filepath.replace('\\', '/')))
            if os.path.exists(p):
                i.filepath = p; i.reload()
    for m in bpy.data.materials:
        if m.use_nodes:
            for n in m.node_tree.nodes:
                if n.type == 'BSDF_PRINCIPLED':
                    for s in ('Transmission Weight', 'Coat Weight', 'Sheen Weight', 'Subsurface Weight'):
                        if s in n.inputs:
                            n.inputs[s].default_value = 0.0
    for o in list(sc.objects):
        mat = o.active_material.name.split('.')[0] if (o.type == 'MESH' and o.active_material) else ''
        if o.name in ('Cube',) or mat == 'file20SG':
            o.hide_render = True
            continue
        if mat == 'file21SG':
            xs = [(o.matrix_world @ v.co).x for v in o.data.vertices]
            cx = sum(xs) / len(xs)
            o.hide_render = not (P['cloud_x'][0] < cx < P['cloud_x'][1])
            continue
        if mat in GROUND:
            xs = [(o.matrix_world @ v.co).x for v in o.data.vertices]
            period = (max(xs) - min(xs)) * 0.97
            for k in range(-P['copies'], P['copies'] + 1):
                if k:
                    c = o.copy(); c.location.x += k * period; sc.collection.objects.link(c)
        if mat == 'file4SG':  # bushes: drop the nearest row
            import bmesh
            bm = bmesh.new(); bm.from_mesh(o.data)
            dead = [f for f in bm.faces if (o.matrix_world @ f.calc_center_median()).y < P['bush_min_y']]
            bmesh.ops.delete(bm, geom=dead, context='FACES'); bm.to_mesh(o.data); bm.free()

    near = next(o for o in sc.objects if o.active_material and o.active_material.name.startswith('file17SG'))
    me = bpy.data.meshes.new('floor')
    me.from_pydata([(-20000, -2000, 0), (20000, -2000, 0), (20000, 1150, 0), (-20000, 1150, 0)], [], [(0, 1, 2, 3)])
    floor = bpy.data.objects.new('floor', me); floor.location.z = P['floor_z']; sc.collection.objects.link(floor)
    fm = near.active_material.copy(); fnt = fm.node_tree
    ftex = next(n for n in fnt.nodes if n.type == 'TEX_IMAGE')
    tc = fnt.nodes.new('ShaderNodeTexCoord'); mp = fnt.nodes.new('ShaderNodeMapping')
    mp.inputs['Scale'].default_value = (1 / 260.0, 1 / 260.0, 1)
    fnt.links.new(tc.outputs['Object'], mp.inputs['Vector']); fnt.links.new(mp.outputs['Vector'], ftex.inputs['Vector'])
    me.materials.append(fm)

    w = sc.world; wn, wl = w.node_tree.nodes, w.node_tree.links
    bg = next(n for n in wn if n.type == 'BACKGROUND'); out = next(n for n in wn if n.type == 'OUTPUT_WORLD')
    tcw = wn.new('ShaderNodeTexCoord'); sep = wn.new('ShaderNodeSeparateXYZ'); wl.new(tcw.outputs['Generated'], sep.inputs[0])
    mr = wn.new('ShaderNodeMapRange'); mr.inputs['From Max'].default_value = math.sin(math.radians(P['lat_hi']))
    wl.new(sep.outputs['Z'], mr.inputs['Value'])
    ramp = wn.new('ShaderNodeValToRGB'); ramp.color_ramp.interpolation = 'LINEAR'
    # Sky stops (fraction of the way from horizon to frame top, sRGB 0-255), taken from Palmetto's render.
    lin = lambda c: tuple(((v / 255) ** 2.2) for v in c) + (1,)
    els = ramp.color_ramp.elements
    stops = P['sky_stops']
    els[0].position, els[0].color = stops[0][0], lin(stops[0][1])
    els[1].position, els[1].color = stops[-1][0], lin(stops[-1][1])
    for pos, c in stops[1:-1]:
        e = els.new(pos); e.color = lin(c)
    wl.new(mr.outputs['Result'], ramp.inputs['Fac'])
    sky = wn.new('ShaderNodeBackground'); wl.new(ramp.outputs['Color'], sky.inputs['Color'])
    lp = wn.new('ShaderNodeLightPath'); mix = wn.new('ShaderNodeMixShader')
    wl.new(lp.outputs['Is Camera Ray'], mix.inputs[0]); wl.new(bg.outputs[0], mix.inputs[1]); wl.new(sky.outputs[0], mix.inputs[2])
    wl.new(mix.outputs[0], out.inputs['Surface'])

    cd = bpy.data.cameras.new('pano'); cd.type = 'PANO'; cd.panorama_type = 'EQUIRECTANGULAR'
    cd.longitude_min, cd.longitude_max = math.radians(-P['lon'] / 2), math.radians(P['lon'] / 2)
    cd.latitude_min, cd.latitude_max = math.radians(P['lat_lo']), math.radians(P['lat_hi'])
    cd.clip_start, cd.clip_end = 0.5, 30000
    cam = bpy.data.objects.new('pano', cd); sc.collection.objects.link(cam)
    cam.location = P['cam']; cam.rotation_euler = (math.radians(90), 0, math.radians(P['yaw']))
    sc.camera = cam
    sc.render.engine = 'CYCLES'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    prefs.compute_device_type = 'OPTIX'; prefs.get_devices()
    for d in prefs.devices:
        d.use = d.type == 'OPTIX'
    sc.cycles.device = 'GPU'; sc.cycles.use_denoising = True; sc.cycles.transparent_max_bounces = 64


def render(path, W, H, samples):
    sc = bpy.context.scene
    sc.cycles.samples = samples
    sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage = W, H, 100
    sc.render.image_settings.file_format = 'PNG'; sc.render.filepath = path
    bpy.ops.render.render(write_still=True)


# Settings used for background/WU-overworld.png.
DEFAULT_P = dict(
    cam=(120, -60, 12), yaw=-3, lon=156, lat_lo=-15, lat_hi=21, copies=4, floor_z=-95, bush_min_y=200,
    cloud_x=(-1100, 1400),
    sky_stops=[(0.0, (170, 250, 255)), (0.08, (141, 248, 255)), (0.18, (67, 213, 253)), (0.32, (40, 170, 255)),
               (0.5, (26, 126, 255)), (0.8, (19, 106, 254)), (1.0, (16, 98, 254))],
)
