#!/usr/bin/env python3
"""KerbalCosmos M3: SpaceEngine deep-sky model presets + textures -> KSP PluginData.

Inputs (extracted from SpaceEngine's own paks, unencrypted): models/galaxies/Galaxies-sprite.pak (*.pst),
models/nebulae/Nebulae-sprite.pak (*.pst), textures/galaxies/GalaxiesTex.pak, textures/nebulae/NebulaeTex.pak,
textures/common/Common.pak (sprites_gal.png, sprites_neb.png, galaxy_bulge.tif).
Outputs (GameData/KerbalCosmos/PluginData/):
  dso_models.cfg   every GalaxyModel/NebulaModel as an KC_DSO_MODEL ConfigNode (all SE keys kept verbatim)
  Textures/<name>.png  RGB, alpha premultiplied, <= 512 px (Milky Way 1024), for additive rendering
  tex_stats.cfg    mean luminance per texture (brightness normalisation)
"""
import os, re, sys, glob
import numpy as np
from PIL import Image
SRC = sys.argv[1]
OUT = sys.argv[2]
os.makedirs(OUT + '/Textures', exist_ok=True)


def strip(t):
    t = re.sub(r'/\*.*?\*/', ' ', t, flags=re.S)
    return '\n'.join(l.split('//')[0] for l in t.replace('\r', '').split('\n'))


models = []
for fn in sorted(glob.glob(SRC + '/models/*.pst')):
    t = strip(open(fn, encoding='utf-8', errors='replace').read())
    for m in re.finditer(r'(GalaxyModel|NebulaModel|GroupModel)\s+"([^"]*)"\s*\{(.*?)\n\}', t, re.S):
        kind, name, body = m.group(1), m.group(2), m.group(3)
        kv = []
        for line in body.split('\n'):
            line = line.strip()
            if not line or line in ('{', '}'): continue
            k = line.split()[0]; v = line[len(k):].strip()
            v = v.replace('"', '').replace('(', '').replace(')', '').replace(',', ' ')
            v = ' '.join(v.split()).replace('.*', '')
            kv.append((k, v))
        models.append((kind, name, os.path.basename(fn), kv))
# --- projection orientation solver ---------------------------------------------------------------------------------
# SE's CubeMap models are three orthogonal projections (+X, +Y, +Z views) and Cylindrical models a front + side view.
# A coherent 3D reconstruction needs the images' axes to agree: the marginal of two projections along their shared axis
# must match. For each model we pick the transpose/flip of each image (relative to the +Z / front image) that maximises
# that agreement, and store it as cubeOrient / sideOrient. Layout after orientation:
#   Z: rows = y (top = +y), cols = x;  X: rows = y, cols = z;  Y: rows = z (top = +z), cols = x;  side: rows = z, cols = x.
def _load_gray(name, s=128):
    p = SRC + '/small/nebulae/' + name + '.png'
    if not os.path.exists(p): p = SRC + '/small/galaxies/' + name + '.png'
    if not os.path.exists(p): return None
    im = Image.open(p).convert('RGBA'); a = np.asarray(im.resize((s, s), Image.BILINEAR), np.float32) / 255.0
    return a[..., :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)


def _orient(A, k):
    t, fu, fv = k & 1, (k >> 1) & 1, (k >> 2) & 1
    B = A.T if t else A
    if fu: B = B[:, ::-1]
    if fv: B = B[::-1, :]
    return B


def _corr(a, b):
    a = a - a.mean(); b = b - b.mean(); d = np.sqrt((a * a).sum() * (b * b).sum())
    return float((a * b).sum() / d) if d > 0 else 0.0


# SE's projection convention, measured on the Pleiades: SE positioned the Pleiades stars to match its nebula model, and
# sampling the three images at the 41 catalogue stars (B1950, model axes from the Quat) peaks sharply at
# Z k=4 (0.56 vs 0.27 next), X k=5 (0.84), Y k=4 (0.81). One loader convention applies to every CubeMap model.
CUBE_KX, CUBE_KY, CUBE_KZ = 5, 4, 4
solved = 0
for idx, (kind, name, src, kv) in enumerate(models):
    d = dict(kv)
    if d.get('Method') == 'CubeMap':
        kv.append(('cubeOrient', '%d %d %d' % (CUBE_KX, CUBE_KY, CUBE_KZ))); solved += 1
    elif d.get('Method') == 'Cylindrical':
        F, S = _load_gray(d.get('FrontImage', '')), _load_gray(d.get('SideImage', ''))
        if F is None or S is None: continue
        F = _orient(F, CUBE_KZ)                                   # front = +Z view, same convention as CubeMap
        best = (-9, 0)
        for ks in range(8):
            So = _orient(S, ks); sc = _corr(F.sum(0), So.sum(0))
            if sc > best[0]: best = (sc, ks)
        kv.append(('frontOrient', '%d' % CUBE_KZ)); kv.append(('sideOrient', '%d' % best[1])); kv.append(('sideFit', '%.3f' % best[0])); solved += 1
    elif d.get('Method') == 'SpiralGalaxy':
        kv.append(('frontOrient', '%d' % CUBE_KZ))
print('projection orientations solved', solved)

with open(OUT + '/dso_models.cfg', 'w', encoding='utf-8') as o:
    o.write('// SpaceEngine deep-sky model presets (Galaxies-sprite.pak, Nebulae-sprite.pak), converted verbatim\n')
    for kind, name, src, kv in models:
        o.write('KC_DSO_MODEL\n{\n\tkind = %s\n\tmodel = %s\n\tsource = %s\n' % (kind, name, src))
        for k, v in kv: o.write('\t%s = %s\n' % (k, v))
        o.write('}\n')
print('models', len(models))

# SE galaxy / nebula PNGs: RGB = emission colour map, A = absorption (dust) map (M31: RGB disk with dust holes punched,
# A = the dust lanes). RGB is kept as is; a non-trivial alpha is written separately as <name>_a.png.
stats = {}
for sub in ('galaxies', 'nebulae'):
    for p in sorted(glob.glob(SRC + '/small/' + sub + '/*.png')):
        im = Image.open(p); im.load()
        a = np.asarray(im.convert('RGBA'), np.float32) / 255.0
        name = os.path.splitext(os.path.basename(p))[0]
        rgb = a[..., :3]; alpha = a[..., 3]
        Image.fromarray((np.clip(rgb, 0, 1) * 255 + 0.5).astype(np.uint8), 'RGB').save(OUT + '/Textures/' + name + '.png', optimize=True)
        lum = rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32)
        stats[name] = (float(lum.mean()), im.size[0], im.size[1], float(np.percentile(lum, 99.5)))
        if alpha.max() > 1.5 / 255 and alpha.min() < 250 / 255:
            Image.fromarray((alpha * 255 + 0.5).astype(np.uint8), 'L').save(OUT + '/Textures/' + name + '_a.png', optimize=True)
            stats[name + '_a'] = (float(alpha.mean()), im.size[0], im.size[1], float(np.percentile(alpha, 99.5)))
for n, f in (('sprites_gal', 'sprites_gal.png'), ('sprites_neb', 'sprites_neb.png')):
    im = Image.open(SRC + '/' + f).convert('L'); im.convert('RGB').save(OUT + '/Textures/' + n + '.png', optimize=True)
    g = np.asarray(im, np.float32) / 255; stats[n] = (float(g.mean()), im.size[0], im.size[1], float(np.percentile(g, 99.5)))
b = np.asarray(Image.open(SRC + '/galaxy_bulge.tif'), np.float32)
print('bulge profile', b.shape, b.min(), b.max())
np.savetxt(OUT + '/galaxy_bulge.txt', b[b.shape[0] // 2], fmt='%.6g')
with open(OUT + '/tex_stats.cfg', 'w') as o:
    o.write('KC_TEX_STATS\n{\n')
    for n, (m, w, h, pk) in sorted(stats.items()): o.write('\t%s = %.6f %d %d %.6f\n' % (n.replace(' ', '_'), m, w, h, pk))
    o.write('}\n')
print('textures', len(stats))
