"""Convert a skinned COLLADA rip (Blender 5 has no Collada importer) to OBJ + MTL.

Positions are moved by each controller's bind_shape_matrix (the rest pose). Usage:
python dae_to_obj.py in.dae out.obj
"""
import sys, os
import xml.etree.ElementTree as ET

src, out = sys.argv[1], sys.argv[2]
root = ET.parse(src).getroot()
NS = {'c': root.tag.split('}')[0][1:]}
q = lambda e, p: e.find(p, NS)
qa = lambda e, p: e.findall(p, NS)


def floats(e):
    return [float(x) for x in e.text.split()] if e is not None and e.text else []


images = {i.get('id'): q(i, 'c:init_from').text for i in qa(root, 'c:library_images/c:image')}
effect_tex = {}
for ef in qa(root, 'c:library_effects/c:effect'):
    params = {p.get('sid'): p for p in ef.iter('{%s}newparam' % NS['c'])}
    tex = next(ef.iter('{%s}texture' % NS['c']), None)
    img = None
    if tex is not None:
        s = params.get(tex.get('texture'))
        if s is not None:
            src_sid = next(s.iter('{%s}source' % NS['c'])).text
            surf = params.get(src_sid)
            img = images.get(next(surf.iter('{%s}init_from' % NS['c'])).text) if surf is not None else None
    effect_tex[ef.get('id')] = img
mat_tex = {m.get('id'): effect_tex.get(q(m, 'c:instance_effect').get('url')[1:]) for m in qa(root, 'c:library_materials/c:material')}

bind = {}
for c in qa(root, 'c:library_controllers/c:controller'):
    sk = q(c, 'c:skin')
    bind[sk.get('source')[1:]] = floats(q(sk, 'c:bind_shape_matrix'))
symbol_mat = {}
for im in root.iter('{%s}instance_material' % NS['c']):
    symbol_mat[im.get('symbol')] = im.get('target')[1:]

ov, ot, of = [], [], []
used = {}
vbase = tbase = 1
for g in qa(root, 'c:library_geometries/c:geometry'):
    mesh = q(g, 'c:mesh')
    sources = {s.get('id'): (floats(q(s, 'c:float_array')), int(q(s, 'c:technique_common/c:accessor').get('stride', '1'))) for s in qa(mesh, 'c:source')}
    vin = q(mesh, 'c:vertices/c:input[@semantic="POSITION"]').get('source')[1:]
    pos, _ = sources[vin]
    M = bind.get(g.get('id'))
    pts = [pos[i:i + 3] for i in range(0, len(pos), 3)]
    if M:
        pts = [(M[0] * x + M[1] * y + M[2] * z + M[3], M[4] * x + M[5] * y + M[6] * z + M[7], M[8] * x + M[9] * y + M[10] * z + M[11]) for x, y, z in pts]
    ov.extend('v %.4f %.4f %.4f' % p for p in pts)
    for tri in qa(mesh, 'c:triangles'):
        ins = {i.get('semantic'): i for i in qa(tri, 'c:input')}
        stride = max(int(i.get('offset')) for i in ins.values()) + 1
        p = [int(x) for x in q(tri, 'c:p').text.split()]
        vo = int(ins['VERTEX'].get('offset'))
        tco = None
        if 'TEXCOORD' in ins:
            tsrc, ts = sources[ins['TEXCOORD'].get('source')[1:]]
            tco = int(ins['TEXCOORD'].get('offset'))
            n_uv = len(tsrc) // ts
            ot.extend('vt %.5f %.5f' % (tsrc[i * ts], tsrc[i * ts + 1]) for i in range(n_uv))
        mat = symbol_mat.get(tri.get('material'), tri.get('material'))
        used[mat] = mat_tex.get(mat)
        of.append('o %s\nusemtl %s' % (g.get('name') or g.get('id'), mat))
        for k in range(0, len(p), stride * 3):
            corners = []
            for j in range(3):
                b = k + j * stride
                v = p[b + vo] + vbase
                corners.append('%d/%d' % (v, p[b + tco] + tbase) if tco is not None else '%d' % v)
            of.append('f ' + ' '.join(corners))
        if tco is not None:
            tbase += n_uv
    vbase += len(pts)

mtl = os.path.splitext(out)[0] + '.mtl'
with open(mtl, 'w') as f:
    for m, tex in used.items():
        f.write('newmtl %s\nKd 0.8 0.8 0.8\n' % m + ('map_Kd %s\n' % tex if tex else '') + '\n')
with open(out, 'w') as f:
    f.write('mtllib %s\n' % os.path.basename(mtl))
    f.write('\n'.join(ov) + '\n' + '\n'.join(ot) + '\n' + '\n'.join(of) + '\n')
print(len(ov), 'verts', len(used), 'materials', {m: t for m, t in used.items()})
