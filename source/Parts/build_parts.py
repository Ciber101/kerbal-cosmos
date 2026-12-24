#!/usr/bin/env python3
"""Kerbal Cosmos: builds the warp drive parts (models, textures, sounds) from nothing but this script.
usage: build_parts.py <out dir> [--sounds]      needs numpy; ffmpeg for the sounds.
Models are KSP .mu files (the layout KSP's own part loader reads), textures are DDS (BC1 / BC3) with mip maps.
Everything is lofted, lathed or boxed out of a few profiles and mapped onto one trim sheet: strips of plating, composite, coil
windings, light strips and metal edges, 512 pixels a metre."""
import sys, os, struct, math
import numpy as np

TAU = 2 * math.pi
SHEET = 2048; PPM = 512.0                       # trim sheet size, pixels a metre
# strips of the sheet (pixel rows, v upwards)
S_HULL, S_DARK, S_COIL, S_GLOW, S_LINE, S_EDGE, S_CAP = (0, 512), (512, 832), (832, 1088), (1088, 1216), (1216, 1280), (1280, 1536), (1536, 2048)

# ================================================================ textures
def noise(rng, shape, cells):
    """smooth random field, repeating in u"""
    h, w = shape; gy = max(2, int(round(cells * h / w))); g = rng.random((gy + 2, cells))
    y = np.linspace(0, gy, h, endpoint=False); x = np.linspace(0, cells, w, endpoint=False); yi = y.astype(int); xi = x.astype(int); fy = y - yi; fx = x - xi; fy = (fy * fy * (3 - 2 * fy))[:, None]; fx = (fx * fx * (3 - 2 * fx))[None, :]
    a = g[yi][:, xi]; b = g[yi][:, (xi + 1) % cells]; c = g[yi + 1][:, xi]; d = g[yi + 1][:, (xi + 1) % cells]
    return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy

def fbm(rng, shape, cells, n=5):
    r = np.zeros(shape); a = 0.5; t = 0
    for k in range(n): r += a * noise(rng, shape, cells << k); t += a; a *= 0.55
    return r / t

def split(rng, x0, y0, x1, y1, smin, out, depth=0):
    w, h = x1 - x0, y1 - y0
    if depth > 6 or (w < 2 * smin and h < 2 * smin) or (depth > 1 and rng.random() < 0.24): out.append((x0, y0, x1, y1)); return
    if (w > h * 1.15 and w >= 2 * smin) or h < 2 * smin: c = int(x0 + w * rng.uniform(0.32, 0.68)); split(rng, x0, y0, c, y1, smin, out, depth + 1); split(rng, c, y0, x1, y1, smin, out, depth + 1)
    else: c = int(y0 + h * rng.uniform(0.32, 0.68)); split(rng, x0, y0, x1, c, smin, out, depth + 1); split(rng, x0, c, x1, y1, smin, out, depth + 1)

class Sheet:
    def __init__(self):
        n = SHEET; self.col = np.zeros((n, n, 3)); self.spec = np.zeros((n, n)); self.h = np.zeros((n, n)); self.em = np.zeros((n, n, 3))
    def plates(self, rng, rows, base, var, spec, smin, groove=1.0, rivets=True, step=0.35):
        y0, y1 = rows; H = y1 - y0; W = SHEET; col = np.ones((H, W, 3)) * np.array(base); sp = np.full((H, W), spec); h = np.zeros((H, W)); boxes = []
        for k in range(4): split(rng, k * W // 4, 0, (k + 1) * W // 4, H, smin, boxes)
        for (a, b, c, d) in boxes:
            t = 1 + rng.normal(0, var); tint = 1 + rng.normal(0, var * 0.25, 3); col[b:d, a:c] *= t * tint; sp[b:d, a:c] *= 1 + rng.normal(0, 0.12); h[b:d, a:c] += rng.uniform(-step, step)
            if rng.random() < 0.10 and (c - a) > 70 and (d - b) > 60:                                   # a hatch with a darker field
                m = 14; col[b + m:d - m, a + m:c - m] *= 0.62; h[b + m:d - m, a + m:c - m] -= 1.6; sp[b + m:d - m, a + m:c - m] *= 0.7
                for q in range(b + m + 6, d - m - 6, 9): h[q:q + 4, a + m + 6:c - m - 6] += 1.5
        for (a, b, c, d) in boxes:                                                                       # joints
            for s in (a, c): h[b:d, max(0, s - 1):s + 1] -= 2.6 * groove; col[b:d, max(0, s - 1):s + 1] *= 0.62; sp[b:d, max(0, s - 1):s + 1] *= 0.5; col[b:d, s + 1:s + 3] *= 1.05
            for s in (b, d): h[max(0, s - 1):s + 1, a:c] -= 2.6 * groove; col[max(0, s - 1):s + 1, a:c] *= 0.62; sp[max(0, s - 1):s + 1, a:c] *= 0.5; col[s + 1:s + 3, a:c] *= 1.05
            if rivets and (c - a) > 60 and (d - b) > 60:
                for x in range(a + 12, c - 8, 24):
                    for y in (b + 9, d - 10): self.dot(h, col, x, y)
                for y in range(b + 33, d - 20, 24):
                    for x in (a + 10, c - 11): self.dot(h, col, x, y)
        # wear: lighter along the joints, dirt in soft patches, fine scratches
        n1 = fbm(rng, (H, W), 8); n2 = fbm(rng, (H, W), 64, 4); col *= (0.86 + 0.28 * n1)[..., None]; col *= (0.94 + 0.12 * n2)[..., None]; sp *= 0.75 + 0.5 * n2; h += (n2 - 0.5) * 0.35
        for _ in range(60): x, y, L = rng.integers(0, W), rng.integers(0, H), rng.integers(12, 90); xs = np.arange(x, x + L) % W; ys = np.clip((y + np.linspace(0, rng.normal(0, 5), L)).astype(int), 0, H - 1); col[ys, xs] *= 1.18; sp[ys, xs] *= 1.3
        self.col[y0:y1] = col; self.spec[y0:y1] = sp; self.h[y0:y1] = h
    @staticmethod
    def dot(h, col, x, y):
        if 3 <= y < h.shape[0] - 3 and 3 <= x < h.shape[1] - 3: h[y - 1:y + 2, x - 1:x + 2] += 1.1; h[y, x] += 0.6; col[y + 2, x - 1:x + 2] *= 0.75

def build_sheet():
    rng = np.random.default_rng(20); s = Sheet(); W = SHEET; X = np.arange(W)
    s.plates(rng, S_HULL, (0.66, 0.67, 0.68), 0.035, 0.34, 120)
    s.plates(rng, S_CAP, (0.50, 0.515, 0.53), 0.04, 0.36, 84)
    # the core of a containment cell: 512 x 512, closes on itself in u
    n = 512; a = fbm(rng, (n, n), 4, 5); b = fbm(rng, (n, n), 6, 5); ii = np.arange(n); wx = (ii[None, :] + ((a - 0.5) * 150).astype(int)) % n; wy = np.clip(ii[:, None] + ((b - 0.5) * 150).astype(int), 0, n - 1); c = fbm(rng, (n, n), 5, 6)[wy, wx]; vein = np.exp(-np.abs(c - 0.5) / 0.045); body = np.clip((c - 0.25) / 0.5, 0, 1)
    y0 = S_CAP[0]; s.em[y0:y0 + n, :n] = (0.10 + 0.30 * body)[..., None] * np.array([0.25, 0.62, 1.0]) + (vein ** 1.5)[..., None] * np.array([0.62, 0.90, 1.0]) * 0.75; s.col[y0:y0 + n, :n] = np.array([0.05, 0.08, 0.10]); s.h[y0:y0 + n, :n] = 0; s.spec[y0:y0 + n, :n] = 0.5
    # composite with ribs and vents
    y0, y1 = S_DARK; H = y1 - y0; s.plates(rng, S_DARK, (0.115, 0.12, 0.13), 0.10, 0.24, 80, rivets=False); c = s.col[y0:y1]; h = s.h[y0:y1]
    for k in range(0, W, 256): a = k + 40; band = slice(46, H - 46); ribs = (np.sin((X[a:a + 176] - a) / 11.0 * TAU) > 0.15).astype(float); h[band, a:a + 176] += -2.0 + 3.0 * ribs[None, :]; c[band, a:a + 176] *= (0.55 + 0.75 * ribs)[None, :, None]
    # coil windings: copper wire wound in close turns, straps every half metre
    y0, y1 = S_COIL; H = y1 - y0; Y = np.arange(H); turn = (X % 8) / 8.0; prof = np.sqrt(np.clip(1 - (2 * turn - 1) ** 2, 0, 1)); h = s.h[y0:y1]; h[:] = 3.2 * prof[None, :]; n = fbm(rng, (H, W), 32, 4); base = np.array([0.46, 0.27, 0.17]); wire = rng.normal(1, 0.10, W // 8).repeat(8)
    s.col[y0:y1] = base * ((0.45 + 0.62 * prof) * wire)[None, :, None] * (0.8 + 0.4 * n)[..., None]; s.spec[y0:y1] = (0.35 + 0.35 * prof)[None, :] * (0.8 + 0.4 * n)
    for k in range(0, W, 256): s.col[y0:y1, k:k + 44] = np.array([0.33, 0.34, 0.36]) * (0.9 + 0.2 * n[:, k:k + 44, None]); h[:, k:k + 44] = 5.0; h[:, k:k + 3] = 1; h[:, k + 41:k + 44] = 1; s.spec[y0:y1, k:k + 44] = 0.45
    for e in (slice(0, 10), slice(H - 10, H)): s.col[y0:y1][e] = np.array([0.30, 0.31, 0.33]); h[e] = 5.5; s.spec[y0:y1][e] = 0.45
    # light strip: a lit channel in a dark frame, with thin cross bars
    y0, y1 = S_GLOW; H = y1 - y0; Y = (np.arange(H) + 0.5) / H; s.col[y0:y1] = 0.10; s.spec[y0:y1] = 0.35; ch = np.clip((0.5 - np.abs(Y - 0.5) - 0.17) / 0.05, 0, 1); core = np.exp(-((Y - 0.5) / 0.13) ** 2); bar = 1 - 0.75 * ((X % 128) < 7); s.h[y0:y1] = (3 * (1 - ch))[:, None]
    s.em[y0:y1] = (ch[:, None] * bar[None, :])[..., None] * ((0.34 + 0.66 * core)[:, None, None] * np.array([0.42, 0.80, 1.0]) + (0.5 * core ** 3)[:, None, None] * np.array([1, 0.6, 0.2])); s.col[y0:y1] += (ch[:, None] * bar[None, :])[..., None] * np.array([0.10, 0.17, 0.22])
    y0, y1 = S_LINE; H = y1 - y0; Y = (np.arange(H) + 0.5) / H; s.col[y0:y1] = np.array([0.20, 0.205, 0.215]); s.spec[y0:y1] = 0.4; ch = np.clip((0.5 - np.abs(Y - 0.5) - 0.36) / 0.05, 0, 1); dash = ((X % 256) > 26).astype(float); s.em[y0:y1] = (ch[:, None] * dash[None, :])[..., None] * np.array([0.42, 0.80, 1.0]) * 0.9; s.h[y0:y1] = (2 * (1 - ch))[:, None]
    # metal edges: brushed, bolts
    y0, y1 = S_EDGE; H = y1 - y0; n = fbm(rng, (H, W), 16, 5); br = rng.normal(1, 0.035, (H, 1)).repeat(W, 1); s.col[y0:y1] = np.array([0.36, 0.37, 0.39]) * (br * (0.85 + 0.3 * n))[..., None]; s.spec[y0:y1] = 0.5 * (0.8 + 0.4 * n); s.h[y0:y1] = 0
    for k in range(32, W, 128):
        for y in (40, H - 40):
            yy, xx = np.mgrid[-9:10, -9:10]; r = np.hypot(xx, yy); s.h[y0 + y - 9:y0 + y + 10, k - 9:k + 10] += np.where(r < 7, 2.6, np.where(r < 9, -1.5, 0)); s.col[y0 + y - 9:y0 + y + 10, k - 9:k + 10] *= np.where((r >= 7) & (r < 9), 0.55, 1)[..., None]
    for k in range(0, W, 512): s.h[y0:y1, k:k + 3] -= 3; s.col[y0:y1, k:k + 3] *= 0.45
    gx = np.roll(s.h, -1, 1) - np.roll(s.h, 1, 1); gy = np.roll(s.h, -1, 0) - np.roll(s.h, 1, 0); nx, ny = -gx * 0.28, -gy * 0.28; L = np.sqrt(nx * nx + ny * ny + 1); nrm = np.stack([nx / L, ny / L, 1 / L], -1)
    return np.clip(s.col, 0, 1), np.clip(s.spec, 0, 1), nrm, np.clip(s.em, 0, 1)

# ---------------------------------------------------------------- DDS (range fit)
def blocks(a): h, w, c = a.shape; return a.reshape(h // 4, 4, w // 4, 4, c).transpose(0, 2, 1, 3, 4).reshape(-1, 16, c)
def bc1(rgb):
    """n x 16 x 3 floats 0..255 -> n x 8 bytes"""
    mean = rgb.mean(1, keepdims=True); d = rgb - mean; cov = np.einsum('nki,nkj->nij', d, d); v = np.ones((len(rgb), 3)) * np.array([0.6, 0.7, 0.4])
    for _ in range(8): v = np.einsum('nij,nj->ni', cov, v); v /= np.maximum(np.linalg.norm(v, axis=1, keepdims=True), 1e-9)
    t = np.einsum('nki,ni->nk', d, v); a = mean[:, 0] + v * t.max(1, keepdims=True); b = mean[:, 0] + v * t.min(1, keepdims=True); q = np.array([31, 63, 31]) / 255.0
    ia = np.clip(np.round(a * q), 0, [31, 63, 31]).astype(np.int64); ib = np.clip(np.round(b * q), 0, [31, 63, 31]).astype(np.int64); pack = lambda i: (i[:, 0] << 11) | (i[:, 1] << 5) | i[:, 2]; ca, cb = pack(ia), pack(ib); swap = ca < cb; ca, cb = np.where(swap, cb, ca), np.where(swap, ca, cb); un = lambda c: np.stack([(c >> 11) * 255 / 31, ((c >> 5) & 63) * 255 / 63, (c & 31) * 255 / 31], -1)
    A, B = un(ca), un(cb); pal = np.stack([A, B, (2 * A + B) / 3, (A + 2 * B) / 3], 1); idx = ((rgb[:, :, None, :] - pal[:, None]) ** 2).sum(-1).argmin(-1); idx[ca == cb] = 0; bits = (idx << (2 * np.arange(16))).sum(1); out = np.zeros(len(rgb), dtype=[('a', '<u2'), ('b', '<u2'), ('i', '<u4')]); out['a'], out['b'], out['i'] = ca, cb, bits
    return out.view(np.uint8).reshape(-1, 8)
def bc4(a):
    hi, lo = np.round(a.max(1)).astype(np.int64), np.round(a.min(1)).astype(np.int64); same = hi == lo; hi2 = np.where(same, np.minimum(hi + 1, 255), hi); lo2 = np.where(same & (hi == 255), 254, lo); w = np.array([[7, 0], [0, 7], [6, 1], [5, 2], [4, 3], [3, 4], [2, 5], [1, 6]]) / 7.0
    pal = hi2[:, None] * w[None, :, 0] + lo2[:, None] * w[None, :, 1]; idx = np.abs(a[:, :, None] - pal[:, None]).argmin(-1).astype(np.uint64); bits = (idx << (3 * np.arange(16, dtype=np.uint64))).sum(1); out = np.zeros((len(a), 8), np.uint8); out[:, 0], out[:, 1] = hi2, lo2
    for k in range(6): out[:, 2 + k] = (bits >> np.uint64(8 * k)) & np.uint64(255)
    return out
def write_dds(path, img, normal=False):
    """img: h x w x 3 (BC1) or x 4 (BC3), 0..1, row 0 = v 0 (as KSP expects)"""
    img = img * 255.0; h, w, c = img.shape; data = []; n = 0; a = img
    while True:
        b = blocks(a); data.append((bc1(b) if c == 3 else np.concatenate([bc4(b[:, :, 3]), bc1(b[:, :, :3])], 1)).tobytes()); n += 1
        if min(a.shape[:2]) <= 4: break
        a = (a[0::2, 0::2] + a[1::2, 0::2] + a[0::2, 1::2] + a[1::2, 1::2]) / 4
    data += [data[-1]] * 2; n += 2                                   # 2 x 2 and 1 x 1, a block each: KSP's loader wants the whole chain
    fl = 0x4 | (0x80000000 if normal else 0); hdr = struct.pack('<4s7I44x', b'DDS ', 124, 0xA1007, h, w, len(data[0]), 0, n) + struct.pack('<2I4s5I', 32, fl, b'DXT1' if c == 3 else b'DXT5', 0, 0, 0, 0, 0) + struct.pack('<5I', 0x401008, 0, 0, 0, 0); assert len(hdr) == 128
    with open(path, 'wb') as f: f.write(hdr); [f.write(d) for d in data]
def swizzle(nrm): e = nrm * 0.5 + 0.5; return np.stack([e[..., 1], e[..., 1], e[..., 1], e[..., 0]], -1)

# ================================================================ shapes
class Geo:
    def __init__(self): self.P, self.N, self.UV, self.T = [], [], [], []; self.n = 0
    def add(self, P, N, UV, tri): self.P.append(np.asarray(P, float)); self.N.append(np.asarray(N, float)); self.UV.append(np.asarray(UV, float)); self.T.append(np.asarray(tri, int) + self.n); self.n += len(P)
    def quad(self, p, uv, n=None):
        """four corners in order; the normal by the corners' winding"""
        p = np.asarray(p, float); m = np.cross(p[1] - p[0], p[2] - p[0]) if n is None else np.asarray(n, float); L = np.linalg.norm(m)
        if L < 1e-12: m = np.cross(p[2] - p[0], p[3] - p[0]); L = np.linalg.norm(m)
        self.add(p, np.tile(m / L, (4, 1)), uv, [[0, 1, 2], [0, 2, 3]])
    def grid(self, P, UV, N=None, flip=False):
        """rows x cols x 3 smooth surface"""
        P = np.asarray(P, float); r, c = P.shape[:2]
        if N is None:
            du = np.zeros_like(P); dv = np.zeros_like(P); du[:, 1:-1] = P[:, 2:] - P[:, :-2]; du[:, 0] = P[:, 1] - P[:, 0]; du[:, -1] = P[:, -1] - P[:, -2]; dv[1:-1] = P[2:] - P[:-2]; dv[0] = P[1] - P[0]; dv[-1] = P[-1] - P[-2]; N = np.cross(du, dv); N /= np.maximum(np.linalg.norm(N, axis=-1, keepdims=True), 1e-12)
            if flip: N = -N
        i, j = np.meshgrid(np.arange(r - 1), np.arange(c - 1), indexing='ij'); a = (i * c + j).ravel(); q = [a, a + 1, a + c + 1, a, a + c + 1, a + c]; t = np.stack(q, -1).reshape(-1, 3)
        if flip: t = t[:, ::-1]
        self.add(P.reshape(-1, 3), N.reshape(-1, 3), np.asarray(UV).reshape(-1, 2), t)
    def merge(self, g, M=np.eye(3), t=(0, 0, 0)):
        for P, N, UV, T0, in zip(g.P, g.N, g.UV, g.T_local()): self.add(P @ M.T + np.array(t), N @ M.T, UV, T0)
    def T_local(self):
        o = 0; r = []
        for P, T in zip(self.P, self.T): r.append(T - o); o += len(P)
        return r
    def done(self):
        P, N, UV, T = np.concatenate(self.P), np.concatenate(self.N), np.concatenate(self.UV), np.concatenate(self.T); a, b, c = P[T[:, 0]], P[T[:, 1]], P[T[:, 2]]; f = np.cross(b - a, c - a); keep = np.linalg.norm(f, axis=1) > 1e-10; T, f = T[keep], f[keep]; bad = np.einsum('ij,ij->i', f, N[T].sum(1)) < 0; T[bad] = T[bad][:, ::-1]
        # tangents: along u
        a, b, c = P[T[:, 0]], P[T[:, 1]], P[T[:, 2]]; ua, ub, uc = UV[T[:, 0]], UV[T[:, 1]], UV[T[:, 2]]; e1, e2 = b - a, c - a; d1, d2 = ub - ua, uc - ua; det = d1[:, 0] * d2[:, 1] - d2[:, 0] * d1[:, 1]; det = np.where(np.abs(det) < 1e-12, 1e-12, det); tu = (e1 * d2[:, 1:2] - e2 * d1[:, 1:2]) / det[:, None]; tv = (e2 * d1[:, 0:1] - e1 * d2[:, 0:1]) / det[:, None]; TU = np.zeros_like(P); TV = np.zeros_like(P); w = np.linalg.norm(np.cross(e1, e2), axis=1, keepdims=True)
        for k in range(3): np.add.at(TU, T[:, k], tu / np.maximum(np.linalg.norm(tu, axis=1, keepdims=True), 1e-12) * w); np.add.at(TV, T[:, k], tv / np.maximum(np.linalg.norm(tv, axis=1, keepdims=True), 1e-12) * w)
        TU -= N * np.einsum('ij,ij->i', TU, N)[:, None]; L = np.linalg.norm(TU, axis=1, keepdims=True); alt = np.cross(N, np.where(np.abs(N[:, :1]) < 0.8, [[1.0, 0, 0]], [[0, 1.0, 0]])); TU = np.where(L > 1e-9, TU / np.maximum(L, 1e-9), alt / np.linalg.norm(alt, axis=1, keepdims=True)); sg = np.where(np.einsum('ij,ij->i', np.cross(N, TU), TV) < 0, -1.0, 1.0)
        return P, N, np.concatenate([TU, sg[:, None]], 1), UV, T

def V(strip, f, inset=3): """v of a strip, f 0..1"""; return (strip[0] + inset + (strip[1] - strip[0] - 2 * inset) * f) / SHEET

def sweep(g, prof, seg, a0=0.0, a1=TAU):
    """a closed outline (r, y) turned round the y axis. prof: list of (r0, y0, r1, y1, strip, v0, v1): flat bands, each with its own strip"""
    n = seg + 1; ang = np.linspace(a0, a1, n); ca, sa = np.cos(ang), np.sin(ang)
    for (r0, y0, r1, y1, strip, v0, v1) in prof:
        rm = 0.5 * (r0 + r1); L = rm * (a1 - a0); rep = max(1, round(L * PPM / SHEET * 4)) / 4 if abs(a1 - a0 - TAU) > 1e-6 else max(1, round(L * PPM / SHEET)); u = np.linspace(0, rep, n); dr, dy = r1 - r0, y1 - y0; q = math.hypot(dr, dy); nr, ny = dy / q, -dr / q
        P = np.zeros((2, n, 3)); P[0] = np.stack([r0 * ca, np.full(n, y0), r0 * sa], -1); P[1] = np.stack([r1 * ca, np.full(n, y1), r1 * sa], -1); N = np.tile(np.stack([nr * ca, np.full(n, ny), nr * sa], -1), (2, 1, 1)); uv = np.zeros((2, n, 2)); uv[:, :, 0] = u; uv[0, :, 1] = V(strip, v0); uv[1, :, 1] = V(strip, v1); g.grid(P, uv, N)

def outline(pts, strips):
    """corners (r, y) going round (up on the outside) with a strip for each side -> bands"""
    r = []
    for i, st in enumerate(strips):
        if st is None: continue
        a, b = pts[i], pts[(i + 1) % len(pts)]; r.append((a[0], a[1], b[0], b[1], st[0], st[1], st[2]))
    return r

def loft(g, rings, strips, caps=(None, None)):
    """rings: list of m corners (k x m x 3), flat sides between them; strips: (strip, v0, v1, u0) for each side"""
    R = np.asarray(rings, float); k, m = R.shape[:2]
    for s in range(m):
        if strips[s] is None: continue
        st, v0, v1 = strips[s][:3]; u0 = strips[s][3] if len(strips[s]) > 3 else 0; mid = 0.5 * (R[:, s] + R[:, (s + 1) % m]); L = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(mid, axis=0), axis=1))]) * PPM / SHEET
        for i in range(k - 1): g.quad([R[i, s], R[i, (s + 1) % m], R[i + 1, (s + 1) % m], R[i + 1, s]], [(u0 + L[i], V(st, v0)), (u0 + L[i], V(st, v1)), (u0 + L[i + 1], V(st, v1)), (u0 + L[i + 1], V(st, v0))])
    for e, st in ((0, caps[0]), (k - 1, caps[1])):
        if st is None: continue
        c = R[e].mean(0); ax = R[e, 0] - c; ax /= np.linalg.norm(ax); nn = np.cross(R[e, 1] - R[e, 0], R[e, 2] - R[e, 0]); nn /= np.linalg.norm(nn); ay = np.cross(nn, ax); out = R[e].mean(0) - R[1 if e == 0 else k - 2].mean(0); nn = nn if np.dot(nn, out) > 0 else -nn; uv = [(0.3 + np.dot(p - c, ax) * PPM / SHEET, V(st, 0.5) + np.dot(p - c, ay) * PPM / SHEET) for p in R[e]]
        g.add(R[e], np.tile(nn, (m, 1)), uv, [[0, i, i + 1] for i in range(1, m - 1)])

def box(g, c, half, ch, strips, M=np.eye(3)):
    """a block with chamfered edges along y; strips: sides, edges, top and bottom"""
    x, y, z = half; o = [(x, -z + ch), (x, z - ch), (x - ch, z), (-x + ch, z), (-x, z - ch), (-x, -z + ch), (-x + ch, -z), (x - ch, -z)]; side, edge, top = strips; rings = []
    for (yy, s) in ((-y, ch), (-y + ch, 0), (y - ch, 0), (y, ch)): rings.append([np.array([px - math.copysign(s, px) * (abs(px) > 1e-9), yy, pz - math.copysign(s, pz) * (abs(pz) > 1e-9)]) @ M.T + np.array(c) for px, pz in o])
    R = np.array(rings); wx, wz = 2 * (x - ch), 2 * (z - ch)
    for i in range(3):
        for s in range(8):
            a, b = R[i, s], R[i, (s + 1) % 8]; d, e = R[i + 1, s], R[i + 1, (s + 1) % 8]; main = i == 1 and s % 2 == 0; st, v0, v1 = side if main else edge; w = np.linalg.norm(b - a) * PPM / SHEET; g.quad([a, b, e, d], [(0.02, V(st, v0)), (0.02 + w, V(st, v0)), (0.02 + w, V(st, v1)), (0.02, V(st, v1))])
    for e, sgn in ((0, -1), (3, 1)):
        p = R[e]; cc = p.mean(0); st, v0, v1 = top; nn = np.array([0, sgn, 0]) @ M.T; ax = np.array([1.0, 0, 0]) @ M.T; az = np.array([0, 0, 1.0]) @ M.T; g.add(p, np.tile(nn, (8, 1)), [(0.1 + np.dot(q - cc, ax) * PPM / SHEET, V(st, 0.5 * (v0 + v1)) + np.dot(q - cc, az) * PPM / SHEET) for q in p], [[0, i, i + 1] for i in range(1, 7)])

def rot_y(a): c, s = math.cos(a), math.sin(a); return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])

def disc(g, r0, r1, y, up, strip, seg=64):
    """flat ring, plates mapped straight on"""
    ang = np.linspace(0, TAU, seg + 1); P = np.zeros((2, seg + 1, 3)); 
    for k, r in enumerate((r0, r1)): P[k] = np.stack([r * np.cos(ang), np.full(seg + 1, y), r * np.sin(ang)], -1)
    vm = 0.5 * (strip[0] + strip[1]) / SHEET; span = 0.5 * (strip[1] - strip[0] - 8) / SHEET; k = min(PPM / SHEET, span / r1); uv = np.stack([0.5 + P[..., 0] * k, vm + P[..., 2] * k], -1); g.grid(P, uv, np.tile([0, 1.0 if up else -1.0, 0], (2, seg + 1, 1)))

HUL, DRK, COI, GLO, LIN, EDG, CAP = S_HULL, S_DARK, S_COIL, S_GLOW, S_LINE, S_EDGE, S_CAP

def warp_ring():
    """hub 2.5 m across, 1 m tall; ring 10 m across"""
    g = Geo(); RM = 4.35; hw, hh, ch = 0.33, 0.52, 0.17
    # the ring: outside up, top, inside down (with the lit channel), bottom
    pts = [(RM + hw, -hh + ch), (RM + hw, -0.09), (RM + hw, 0.09), (RM + hw, hh - ch), (RM + hw - ch, hh), (RM - hw + ch, hh), (RM - hw, hh - ch), (RM - hw, 0.15), (RM - hw + 0.09, 0.12), (RM - hw + 0.09, -0.12), (RM - hw, -0.15), (RM - hw, -hh + ch), (RM - hw + ch, -hh), (RM + hw - ch, -hh)]
    sweep(g, outline(pts, [(HUL, 0.02, 0.30), (LIN, 0, 1), (HUL, 0.34, 0.62), (EDG, 0.0, 0.45), (HUL, 0.66, 0.98), (EDG, 0.5, 0.95), (DRK, 0.0, 0.32), (EDG, 0.1, 0.2), (GLO, 0, 1), (EDG, 0.1, 0.2), (DRK, 0.62, 0.94), (EDG, 0.0, 0.45), (HUL, 0.1, 0.42), (EDG, 0.5, 0.95)]), 120)
    # twelve coils round it, a frame on each side
    for k in range(12):
        a = TAU * (k + 0.5) / 12; M = rot_y(a); c = M @ np.array([RM, 0, 0]); b = Geo(); w, t = hw + 0.10, hh + 0.10
        o = [(w, -t + ch), (w, t - ch), (w - ch, t), (-w + ch, t), (-w, t - ch), (-w, -t + ch), (-w + ch, -t), (w - ch, -t)]; ring = lambda z, s: [np.array([x * s, y * s, z]) for x, y in o]
        coil = [(COI, 0.0, 1.0), (EDG, 0.0, 0.4), (COI, 0.0, 0.9), (EDG, 0.0, 0.4), (COI, 0.0, 1.0), (EDG, 0.0, 0.4), (COI, 0.0, 0.9), (EDG, 0.0, 0.4)]; loft(b, [ring(-0.30, 1), ring(0.30, 1)], [(s[0], s[1], s[2], 0.03) if s[0] is COI else s for s in coil])
        frame = [(EDG, 0.0, 0.9), (EDG, 0.3, 0.6), (EDG, 0.0, 0.7), (EDG, 0.3, 0.6)] * 2
        for z in (-0.36, 0.36): loft(b, [ring(z - 0.07, 1.02), ring(z - 0.05, 1.10), ring(z + 0.05, 1.10), ring(z + 0.07, 1.02)], frame, (DRK, DRK))
        g.merge(b, M, c)
        # a junction box outside, with a light
        b = Geo(); box(b, (hw + 0.20, 0, 0), (0.12, 0.30, 0.17), 0.04, ((DRK, 0.1, 0.9), (EDG, 0.4, 0.6), (DRK, 0.2, 0.6))); b.quad([(hw + 0.322, -0.2, -0.05), (hw + 0.322, 0.2, -0.05), (hw + 0.322, 0.2, 0.05), (hw + 0.322, -0.2, 0.05)], [(0.2, V(LIN, 0.38)), (0.3, V(LIN, 0.38)), (0.3, V(LIN, 0.62)), (0.2, V(LIN, 0.62))], (1, 0, 0)); g.merge(b, M, c)
    # plates between the coils: raised shields outside
    for k in range(12):
        a = TAU * k / 12; d = 0.085; g2 = Geo(); r0, r1 = RM + hw, RM + hw + 0.05; sweep(g2, [(r1, -0.30, r1, 0.30, HUL, 0.1, 0.7), (r1, 0.30, r0, 0.36, EDG, 0.4, 0.55), (r0, -0.36, r1, -0.30, EDG, 0.4, 0.55)], 6, a - d, a + d)
        for s in (-1, 1):
            q = a + s * d; e = a + s * (d + 0.012); p = lambda r, y, an: (r * math.cos(an), y, r * math.sin(an)); g2.quad([p(r1, -0.30, q), p(r1, 0.30, q), p(r0, 0.36, e), p(r0, -0.36, e)], [(0, V(EDG, 0.4)), (0.15, V(EDG, 0.4)), (0.15, V(EDG, 0.5)), (0, V(EDG, 0.5))])
        g.merge(g2)
    # four spokes: a flat hexagon that narrows towards the ring, lit along both faces, a pipe above and below
    for k in range(4):
        a = TAU * k / 4; M = rot_y(a); b = Geo(); X = [1.10, 1.45, 2.4, 3.5, RM - hw + 0.05]; W = [0.36, 0.30, 0.22, 0.20, 0.27]; Hh = [0.42, 0.40, 0.30, 0.27, 0.40]; rings = []
        for x, w, h in zip(X, W, Hh): rings.append([np.array([x, y, z]) for y, z in [(-h * 0.62, w), (-0.05, w), (0.05, w), (h * 0.62, w), (h, w * 0.45), (h, -w * 0.45), (h * 0.62, -w), (0.05, -w), (-0.05, -w), (-h * 0.62, -w), (-h, -w * 0.45), (-h, w * 0.45)]])
        loft(b, rings, [(HUL, 0.05, 0.40), (LIN, 0, 1), (HUL, 0.5, 0.85), (EDG, 0.1, 0.6), (DRK, 0.2, 0.8), (EDG, 0.1, 0.6), (HUL, 0.5, 0.85), (LIN, 0, 1), (HUL, 0.05, 0.40), (EDG, 0.1, 0.6), (DRK, 0.2, 0.8), (EDG, 0.1, 0.6)])
        for y in (-1, 1):
            pr = [[np.array([x, y * (h + 0.075) + 0.05 * math.cos(q), 0.05 * math.sin(q)]) for q in np.linspace(0, TAU, 9)[:-1]] for x, h in zip(X, Hh)]; loft(b, pr, [(COI, 0.3, 0.42)] * 8)
            for x, h in ((1.7, 0.38), (2.4, 0.30), (3.1, 0.28)): box(b, (x, y * (h + 0.06), 0), (0.05, 0.10, 0.11), 0.02, ((EDG, 0.4, 0.6), (EDG, 0.4, 0.6), (EDG, 0.4, 0.6)))
        box(b, (1.30, 0, 0), (0.16, 0.47, 0.44), 0.06, ((DRK, 0.0, 1.0), (EDG, 0.3, 0.5), (DRK, 0.2, 0.7))); box(b, (RM - hw - 0.10, 0, 0), (0.13, 0.46, 0.36), 0.05, ((DRK, 0.0, 1.0), (EDG, 0.3, 0.5), (DRK, 0.2, 0.7))); g.merge(b, M)
    # the hub
    H = [(1.25, -0.5), (1.25, -0.38), (1.17, -0.34), (1.17, -0.13), (1.12, -0.10), (1.12, 0.10), (1.17, 0.13), (1.17, 0.34), (1.25, 0.38), (1.25, 0.5)]
    sweep(g, [(H[i][0], H[i][1], H[i + 1][0], H[i + 1][1]) + s for i, s in enumerate([(EDG, 0.0, 0.3), (EDG, 0.4, 0.5), (HUL, 0.1, 0.32), (EDG, 0.4, 0.5), (GLO, 0, 1), (EDG, 0.4, 0.5), (HUL, 0.4, 0.62), (EDG, 0.4, 0.5), (EDG, 0.6, 0.9)])], 64)
    for y, up in ((0.5, True), (-0.5, False)): s = 1 if up else -1; disc(g, 1.08, 1.25, y, up, EDG); disc(g, 0.0001, 1.02, y - s * 0.05, up, CAP); sweep(g, [(1.08, y, 1.02, y - s * 0.05, EDG, 0.4, 0.55)] if up else [(1.02, y - s * 0.05, 1.08, y, EDG, 0.4, 0.55)], 64)
    # colliders: twelve boxes round the ring, the spokes, the hub
    col = [('hull', (1.25, 0.5))]
    for k in range(12): a = TAU * (k + 0.5) / 12; col.append(('box', rot_y(a), rot_y(a) @ np.array([RM, 0, 0]), (2 * hw + 0.25, 2 * hh + 0.2, 2 * RM * math.sin(TAU / 24) + 0.25)))
    for k in range(4): a = TAU * k / 4; col.append(('box', rot_y(a), rot_y(a) @ np.array([2.55, 0, 0]), (2.8, 0.75, 0.5)))
    return g, col

def cell():
    """containment cell: a glowing core held between two plates; 2.5 m across, 2 m tall"""
    g = Geo(); T = 1.0
    for s in (1, -1):
        o = [(1.25, T - 0.20), (1.25, T), (1.08, T), (1.02, T - 0.05), (0.0001, T - 0.05)]; b = [(1.25, T - 0.20, 1.25, T, EDG, 0.05, 0.5), (1.08, T, 1.02, T - 0.05, EDG, 0.4, 0.55), (0.62, T - 0.34, 1.16, T - 0.26, HUL, 0.1, 0.6), (1.16, T - 0.26, 1.25, T - 0.20, EDG, 0.4, 0.5), (0.50, T - 0.40, 0.62, T - 0.34, EDG, 0.1, 0.3), (0.42, T - 0.40, 0.50, T - 0.40, GLO, 0.2, 0.8)]
        q = Geo(); sweep(q, b, 64); disc(q, 1.08, 1.25, T, True, EDG); disc(q, 0.0001, 1.02, T - 0.05, True, CAP); disc(q, 0.0001, 0.42, T - 0.36, False, CAP, 32); sweep(q, [(0.42, T - 0.36, 0.42, T - 0.40, EDG, 0.4, 0.5)][:0] or [(0.40, T - 0.36, 0.42, T - 0.40, EDG, 0.4, 0.5)], 32); g.merge(q, np.diag([1, s, s]))
    for k in range(6):                                                                                  # posts
        a = TAU * k / 6; M = rot_y(a); b = Geo(); rings = []
        for y, x, w in ((-0.80, 1.02, 0.15), (-0.55, 1.05, 0.11), (0.0, 1.10, 0.09), (0.55, 1.05, 0.11), (0.80, 1.02, 0.15)): rings.append([np.array([x + dx, y, z]) for dx, z in [(0.09, -w), (0.09, w), (0.03, w + 0.04), (-0.07, w * 0.7), (-0.07, -w * 0.7), (0.03, -w - 0.04)]])
        loft(b, rings, [(HUL, 0.1, 0.4), (EDG, 0.1, 0.3), (DRK, 0.1, 0.5), (GLO, 0.12, 0.88), (DRK, 0.1, 0.5), (EDG, 0.1, 0.3)]); g.merge(b, M)
    # the core, in the middle of the light strip; two coils round it
    n, m = 24, 40; th = np.linspace(0, math.pi, n + 1); ph = np.linspace(0, TAU, m + 1); P = np.stack([np.sin(th)[:, None] * np.cos(ph)[None], np.repeat(np.cos(th)[:, None], m + 1, 1), np.sin(th)[:, None] * np.sin(ph)[None]], -1); uv = np.zeros((n + 1, m + 1, 2)); uv[..., 0] = np.repeat((np.arange(m + 1) / m)[None], n + 1, 0) * 0.25; uv[..., 1] = np.repeat((S_CAP[0] + 4 + 504 * np.arange(n + 1) / n)[:, None], m + 1, 1) / SHEET; g.grid(P * 0.50, uv, P)
    for (tilt, R) in ((0.0, 0.70), (1.05, 0.70), (-1.05, 0.70)):
        b = Geo(); sweep(b, outline([(R + 0.05, -0.06), (R + 0.05, 0.06), (R, 0.09), (R - 0.05, 0.06), (R - 0.05, -0.06), (R, -0.09)], [(COI, 0.3, 0.6), (EDG, 0.2, 0.3), (EDG, 0.2, 0.3), (LIN, 0, 1), (EDG, 0.2, 0.3), (EDG, 0.2, 0.3)]), 64); c, s = math.cos(tilt), math.sin(tilt); g.merge(b, np.array([[1, 0, 0], [0, c, -s], [0, s, c]]))
    return g, [('hull', (1.25, 1.0))]

# ================================================================ .mu
class Mu:
    def __init__(self): self.b = bytearray()
    def i(self, *v): self.b += struct.pack('<%di' % len(v), *v)
    def f(self, *v): self.b += struct.pack('<%df' % len(v), *[float(x) for x in v])
    def bo(self, v): self.b += b'\1' if v else b'\0'
    def s(self, t):
        e = t.encode(); n = len(e)
        while n >= 0x80: self.b.append(n & 0x7f | 0x80); n >>= 7
        self.b.append(n); self.b += e
    def node(self, name, pos=(0, 0, 0), rot=(0, 0, 0, 1)): self.s(name); self.f(*pos); self.f(*rot); self.f(1, 1, 1)
    def mesh(self, P, N=None, Tn=None, UV=None, T=()):
        self.i(13, len(P), 1); self.i(14); self.b += np.asarray(P, '<f4').tobytes()
        if UV is not None: self.i(15); self.b += np.asarray(UV, '<f4').tobytes()
        if N is not None: self.i(17); self.b += np.asarray(N, '<f4').tobytes()
        if Tn is not None: self.i(18); self.b += np.asarray(Tn, '<f4').tobytes()
        T = np.asarray(T, '<i4').ravel(); self.i(19, len(T)); self.b += T.tobytes(); self.i(22)

def quat(M):
    """rotation matrix about y -> quaternion"""
    a = math.atan2(M[0, 2], M[0, 0]); return (0, math.sin(a / 2), 0, math.cos(a / 2))

def write_mu(path, name, geo, cols, tex):
    P, N, Tn, UV, T = geo.done(); parts = []; T = np.asarray(T); assert len(P) < 65000, len(P)
    m = Mu(); m.i(76543, 3); m.s(name); m.node(name); m.i(24); m.s('Untagged'); m.i(0)
    m.i(0); m.node('mesh'); m.i(24); m.s('Untagged'); m.i(0); m.i(7); m.mesh(P, N, Tn, UV, T); m.i(8); m.bo(True); m.bo(True); m.i(1, 0); m.i(1)
    for k, c in enumerate(cols):
        m.i(0)
        if c[0] == 'hull':
            r, h = c[1]; a = np.linspace(0, TAU, 17)[:-1]; q = [(r * math.cos(x), y, r * math.sin(x)) for y in (-h, h) for x in a]; t = []
            for i in range(16): j = (i + 1) % 16; t += [[i, i + 16, j], [j, i + 16, j + 16]]
            t += [[0, i, i + 1] for i in range(1, 15)] + [[16, 16 + i + 1, 16 + i] for i in range(1, 15)]; m.node('collider%d' % k); m.i(24); m.s('Untagged'); m.i(0); m.i(25); m.bo(False); m.bo(True); m.mesh(q, T=t)
        else: m.node('collider%d' % k, c[2], quat(c[1])); m.i(24); m.s('Untagged'); m.i(0); m.i(28); m.bo(False); m.f(*c[3]); m.f(0, 0, 0)
        m.i(1)
    # one material: KSP/Emissive/Bumped Specular
    m.i(10, 1); m.s('warp'); m.i(7); tr = lambda i: (m.i(i), m.f(1, 1, 0, 0)); tr(0); tr(1); m.f(0.55, 0.56, 0.58, 1); m.f(0.32); tr(2); m.f(0.04, 0.06, 0.09, 1)
    m.i(12, 3); [(m.s(t + '.dds'), m.i(1 if i == 1 else 0)) for i, t in enumerate(tex)]; open(path, 'wb').write(m.b); return P, N, Tn, UV, T

# ================================================================ sounds
def sounds(out):
    import subprocess, wave
    sr = 44100; rng = np.random.default_rng(3)
    def lp(x, fc):
        """soft low pass by FFT"""
        F = np.fft.rfft(x); f = np.fft.rfftfreq(len(x), 1 / sr); return np.fft.irfft(F / (1 + (f / fc) ** 4) ** 0.5, len(x))
    def save(name, x, q=5):
        x = x / np.abs(x).max() * 0.86; w = wave.open('/tmp/_kc.wav', 'wb'); w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr); w.writeframes((x * 32767).astype('<i2').tobytes()); w.close(); subprocess.check_call(['ffmpeg', '-y', '-loglevel', 'error', '-i', '/tmp/_kc.wav', '-c:a', 'libvorbis', '-q:a', str(q), os.path.join(out, name + '.ogg')])
    t = np.arange(int(7.4 * sr)) / sr; u = np.clip(t / 7.0, 0, 1)
    # spool up: a stack of partials climbing two octaves, beating, with rising air
    ph = TAU * np.cumsum(46 * 2 ** (2.0 * u ** 1.6)) / sr; x = sum(np.sin(ph * k * (1 + d)) * a for k, a, d in ((1, 1, 0), (1, 0.8, 0.006), (2, 0.55, 0.002), (3, 0.35, -0.003), (4.01, 0.22, 0), (6.02, 0.12, 0), (8.03, 0.08 * 1, 0))); wh = lp(rng.normal(0, 1, len(t)), 900) * 6; x = x * (0.15 + 0.85 * u ** 1.5) * (1 + 0.18 * np.sin(TAU * np.cumsum(3 + 9 * u) / sr)) + wh * u ** 2 * 0.5; x *= np.clip(t / 0.25, 0, 1) * np.clip((7.4 - t) / 0.35, 0, 1); save('warp_spool', np.tanh(x * 0.55))
    # going in: the climb lets go: a deep drop, a wash of noise falling away
    t = np.arange(int(2.8 * sr)) / sr; f = 30 + 190 * np.exp(-t / 0.16); x = np.sin(TAU * np.cumsum(f) / sr) * np.exp(-t / 0.55) * 1.5; n = rng.normal(0, 1, len(t)); a = lp(n, 5200) * 1.1; b = lp(n, 380) * 5; k = np.exp(-t / 0.22); x += (a * k + b * (1 - k)) * np.exp(-t / 0.7) * 0.9; g = TAU * np.cumsum(900 * np.exp(-t / 0.35) + 90) / sr; x += 0.35 * np.sin(g) * np.exp(-t / 0.4); x *= np.clip(t / 0.004, 0, 1) * np.clip((2.8 - t) / 0.3, 0, 1); save('warp_in', np.tanh(x))
    # coming out: the same the other way round, a suck and a thud
    t = np.arange(int(2.4 * sr)) / sr; s = 0.42; r = np.clip(t / s, 0, 1); n = rng.normal(0, 1, len(t)); x = lp(n, 2600) * (r ** 3) * (t < s) * 1.2 + np.sin(TAU * np.cumsum(60 + 500 * r ** 3) / sr) * r ** 2 * (t < s) * 0.6; q = np.clip(t - s, 0, None); on = t >= s; x += on * (np.sin(TAU * np.cumsum(28 + 110 * np.exp(-q / 0.09)) / sr) * np.exp(-q / 0.4) * 1.8 + lp(n, 700) * 4 * np.exp(-q / 0.32) * 0.8); x *= np.clip((2.4 - t) / 0.3, 0, 1); save('warp_out', np.tanh(x))
    # the field, held: a seamless loop of six seconds (whole numbers of cycles; the noise closes on itself)
    L = 6.0; t = np.arange(int(L * sr)) / sr; c = lambda f: round(f * L) / L; x = sum(np.sin(TAU * c(f) * t + p) * a for f, a, p in ((42, 1.0, 0), (42.67, 0.8, 1), (84.2, 0.5, 2), (126.5, 0.30, 0.5), (168.9, 0.16, 3), (253, 0.10, 1.5), (337.3, 0.05, 0))); F = np.fft.rfft(rng.normal(0, 1, len(t))); f = np.fft.rfftfreq(len(t), 1 / sr); w = np.fft.irfft(F * np.exp(-((f - 240) / 200) ** 2), len(t)); x += w / np.abs(w).max() * 0.9 * (1 + 0.4 * np.sin(TAU * c(0.5) * t)); x *= 1 + 0.12 * np.sin(TAU * c(1.33) * t); save('warp_hold', np.tanh(x * 0.6))

if __name__ == '__main__':
    out = sys.argv[1]; os.makedirs(os.path.join(out, 'Sounds'), exist_ok=True); col, spec, nrm, em = build_sheet(); tex = ('kc_warp_D', 'kc_warp_N', 'kc_warp_E')
    write_dds(os.path.join(out, tex[0] + '.dds'), np.concatenate([col, spec[..., None]], -1)); write_dds(os.path.join(out, tex[1] + '.dds'), swizzle(nrm), True); write_dds(os.path.join(out, tex[2] + '.dds'), em)
    dump = os.environ.get('KC_DUMP')
    for name, make in (('kc_warp_ring', warp_ring), ('kc_exotic_cell', cell)):
        g, c = make(); m = write_mu(os.path.join(out, name + '.mu'), name, g, c, tex); print(name, len(m[0]), 'vertices', len(m[4]), 'triangles', 'size', np.ptp(m[0], axis=0).round(2))
        if dump: np.savez(os.path.join(dump, name + '.npz'), P=m[0], N=m[1], T=m[2], UV=m[3], I=m[4])
    if dump: np.savez(os.path.join(dump, 'sheet.npz'), col=col, spec=spec, nrm=nrm, em=em)
    if '--sounds' in sys.argv: sounds(os.path.join(out, 'Sounds'))
