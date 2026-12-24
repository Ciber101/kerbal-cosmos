#!/usr/bin/env python3
"""Kerbal Cosmos: the player's own SpaceEngine catalogs (data/catalogs/Catalogs.pak) -> stars.bin, multistars.bin, dso.bin.

    python build_catalog.py <Catalogs.pak> <output folder>        (setup.py runs it)

Same objects, names, classes and distances as SpaceEngine, so a star or galaxy clicked in KSP is the one SE shows.
Frame: SE catalogs are ICRS/J2000 (RA hours, Dec degrees, Dist parsecs); RSS's inertial frame is FK4/B1950 mean
equator & equinox, so every position is precessed J2000 -> B1950 (IAU 1976).
SE applies no proper motion, neither do we.

Stars: stars/HIPPARCOS.csv and the other tables + every Star / StarBarycenter in stars/*.sc. SE semantics reproduced:
RemoveStar "X" deletes catalog entries carrying alias X; an .sc object sharing an alias with a CSV row replaces it.
StarBarycenter magnitudes = flux sum of their components (planets/*.sc Star with ParentBody chains).
Missing V magnitudes are derived (Lum -> RadSol+Teff with Torres 2010 bolometric correction -> spectral-class table).

stars.bin  b'KCST' u32 version=2 u32 count, records (52 B, little endian):
  f64 x,y,z (pc, equatorial B1950, X=equinox Z=north)  f32 absMagV  f32 teff  f32 massSol(-1)  f32 radSol(-1)
  i32 nameIdx  i32 classIdx(-1)  u8 kind  u8 flags  u16 planets
  kind: 0 star 1 multiple-star barycenter 2 white dwarf 3 brown dwarf 4 neutron star 5 black hole
  flags: bit0 = listed in SE's exoplanet-host catalogs
then u32 n strings (u16 len + UTF-8). Names keep SE's full 'Name/Alias/...' string.

dso.bin   b'KCDS' u32 version=2 u32 count, records (68 B):
  f64 x,y,z (pc B1950)  f32 radius(pc)  f32 absMagV  f32 u[3], v[3] (model in-plane axes, B1950 equatorial; normal = u x v)
  i32 nameIdx  i32 typeIdx  u8 kind  u8 pad[3]
  kind: 0 galaxy 1 quasar 2 open cluster 3 globular cluster 4 other cluster 5 nebula
then strings as above.
"""
import math, struct, sys, collections
import numpy as np
import csv, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import kc_catalog as C

# RSS frame = FK4/B1950 mean equator & equinox; the catalogs are J2000: IAU 1976 precession J2000 -> B1950.0
def _precession(T):
    a = math.radians(1 / 3600.0)
    zeta = (2306.2181 * T + 0.30188 * T * T + 0.017998 * T ** 3) * a
    z = (2306.2181 * T + 1.09468 * T * T + 0.018203 * T ** 3) * a
    theta = (2004.3109 * T - 0.42665 * T * T - 0.041833 * T ** 3) * a
    def Rz(x): c, s_ = math.cos(x), math.sin(x); return np.array([[c, -s_, 0], [s_, c, 0], [0, 0, 1]])
    def Ry(x): c, s_ = math.cos(x), math.sin(x); return np.array([[c, 0, -s_], [0, 1, 0], [s_, 0, c]])
    return Rz(z) @ Ry(theta) @ Rz(zeta)          # mean J2000 -> mean of date (Lieske 1977 form)
P = _precession((2433282.4235 - 2451545.0) / 36525.0)

PAK = sys.argv[1]      # <SpaceEngine>/data/catalogs/Catalogs.pak
OUT = sys.argv[2]
try: pak = C.Pak(PAK)
except Exception as e: sys.exit('Cannot read %s: %s' % (PAK, e))
bad = collections.Counter()          # lines that could not be read, by file (skipped)
if not pak.names('stars/'): sys.exit('There are no star catalogs in %s: this version of SpaceEngine keeps them in a way Kerbal Cosmos does not know yet.' % PAK)


def xyz(ra_h, dec_d, dist_pc):
    a = math.radians(ra_h * 15.0); d = math.radians(dec_d)
    v = np.array([math.cos(d) * math.cos(a), math.cos(d) * math.sin(a), math.sin(d)]) * dist_pc
    return P @ v


# ---------- spectral class -> (Teff, Mv main sequence) ----------
SEQ = [('O', 0, 46000, -6.0), ('O', 5, 41400, -5.7), ('B', 0, 31400, -4.0), ('B', 5, 15700, -1.1), ('A', 0, 9700, 0.6),
       ('A', 5, 8100, 1.9), ('F', 0, 7220, 2.5), ('F', 5, 6550, 3.4), ('G', 0, 5920, 4.4), ('G', 2, 5770, 4.8),
       ('G', 5, 5660, 5.1), ('K', 0, 5280, 5.9), ('K', 5, 4450, 7.3), ('M', 0, 3850, 8.9), ('M', 5, 3060, 14.3),
       ('M', 9, 2400, 19.0), ('L', 0, 2250, 20.0), ('L', 9, 1400, 24.0), ('T', 0, 1300, 25.0), ('T', 9, 600, 30.0),
       ('Y', 0, 450, 32.0), ('Y', 9, 250, 35.0)]
ORDER = 'OBAFGKMLTY'


def seq_key(L, n): return ORDER.index(L) * 10 + n


def class_info(cls):
    """-> (teff, Mv, kind) from an SE/MK class string; None fields when unknown."""
    if not cls: return None, None, 0
    c = cls.strip().replace(' ', '')
    if c.startswith('D'):                                    # white dwarf, DA2 -> T = 50400/2
        m = [ch for ch in c[1:] if ch.isdigit() or ch == '.']
        try: t = 50400.0 / float(''.join(m)) if m else 10000.0
        except ValueError: t = 10000.0
        return t, None, 2
    if c[:1] in ('Q', 'X'): return None, 99.0, 4 if c[:1] == 'Q' else 5
    if c.startswith('sd'): c = c[2:]
    if c[:1] in ('C', 'N', 'R', 'S'): return 3500.0, -1.0, 0  # carbon / S giants
    if c[:2] == 'WR' or c[:1] == 'W': return 50000.0, -5.0, 0
    L = c[:1]
    if L not in ORDER: return None, None, 0
    i = 1; s = ''
    while i < len(c) and (c[i].isdigit() or c[i] == '.'): s += c[i]; i += 1
    try: sub = float(s) if s else 5.0
    except ValueError: sub = 5.0
    k = seq_key(L, sub)
    pts = [(seq_key(a, b), t, m) for a, b, t, m in SEQ]
    if k <= pts[0][0]: t, mv = pts[0][1], pts[0][2]
    elif k >= pts[-1][0]: t, mv = pts[-1][1], pts[-1][2]
    else:
        for (k0, t0, m0), (k1, t1, m1) in zip(pts, pts[1:]):
            if k0 <= k <= k1:
                f = (k - k0) / (k1 - k0) if k1 > k0 else 0
                t, mv = t0 + (t1 - t0) * f, m0 + (m1 - m0) * f; break
    lum = c[i:]
    kind = 3 if L in 'LTY' else 0
    if lum.startswith('Ia0') or lum.startswith('0'): mv = -8.0; t *= 0.9
    elif lum.startswith('Ia') or lum.startswith('I') and not lum.startswith('IV') and not lum.startswith('II'):
        mv = -6.5; t *= 0.9
    elif lum.startswith('III'): mv = min(mv, 0.7 if L in 'GKM' else mv - 1.5); t *= 0.92 if L in 'GKM' else 1.0
    elif lum.startswith('II'): mv = -2.5
    elif lum.startswith('IV'): mv = mv - 1.2
    return t, mv, kind


def bc_v(teff):
    """Torres (2010) bolometric correction (Flower 1996 fit), Mbol_sun = 4.74."""
    lt = math.log10(max(teff, 2300.0))
    if lt < 3.70:
        return -0.190537291496456e5 + 0.155144866764412e5 * lt - 0.421278819301717e4 * lt ** 2 + 0.381476328422343e3 * lt ** 3
    if lt < 3.90:
        return (-0.370510203809015e5 + 0.385672629965804e5 * lt - 0.150651486316025e5 * lt ** 2
                + 0.261724637119416e4 * lt ** 3 - 0.170623810323864e3 * lt ** 4)
    return (-0.118115450538963e6 + 0.137145973583929e6 * lt - 0.636233812100225e5 * lt ** 2
            + 0.147412923562646e5 * lt ** 3 - 0.170587278406872e4 * lt ** 4 + 0.788731721804990e2 * lt ** 5)


def abs_mag(d, dist, cls_teff, cls_mv, kind):
    """V absolute magnitude for an SE object dict d (or None)."""
    m = C.f1(d, 'AppMagn')
    if m is None: m = C.f1(d, 'AppMagnV')
    if m is not None and dist > 0: return m - 5 * math.log10(dist / 10.0), 'V'
    a = C.f1(d, 'AbsMagn')
    if a is not None: return a, 'V'
    lum = C.f1(d, 'Lum')
    if lum: return 4.83 - 2.5 * math.log10(lum), 'Lum'
    teff = C.f1(d, 'Teff') or C.f1(d, 'Temperature') or cls_teff
    rad = C.f1(d, 'RadSol')
    if rad is None and kind == 2: rad = 0.0125
    if rad and teff:
        L = rad ** 2 * (teff / 5772.0) ** 4
        return 4.74 - 2.5 * math.log10(L) - bc_v(teff), 'RT'
    if cls_mv is not None: return cls_mv, 'class'
    j = C.f1(d, 'AppMagnJ')
    if j is not None and dist > 0: return j + 5.0 - 5 * math.log10(dist / 10.0), 'J'
    return 99.0, 'none'


def file_kind(fn):
    if 'WhiteDwarf' in fn: return 2
    if 'BrownDwarf' in fn or 'Planemo' in fn: return 3
    if 'NeutronStar' in fn: return 4
    if 'BlackHole' in fn: return 5
    return 0


def aliases(name): return [a.strip() for a in name.split('/') if a.strip()]



# ---------- display names (SE abbreviations -> full Bayer / Flamsteed names) ----------
GREEK = {'ALF': 'Alpha', 'BET': 'Beta', 'GAM': 'Gamma', 'DEL': 'Delta', 'EPS': 'Epsilon', 'ZET': 'Zeta', 'ETA': 'Eta',
         'TET': 'Theta', 'THE': 'Theta', 'IOT': 'Iota', 'KAP': 'Kappa', 'LAM': 'Lambda', 'MU': 'Mu', 'NU': 'Nu', 'XI': 'Xi',
         'OMI': 'Omicron', 'PI': 'Pi', 'RHO': 'Rho', 'SIG': 'Sigma', 'TAU': 'Tau', 'UPS': 'Upsilon', 'PHI': 'Phi',
         'CHI': 'Chi', 'KHI': 'Chi', 'PSI': 'Psi', 'OME': 'Omega'}
GEN = dict(And='Andromedae', Ant='Antliae', Aps='Apodis', Aqr='Aquarii', Aql='Aquilae', Ara='Arae', Ari='Arietis',
           Aur='Aurigae', Boo='Bootis', Cae='Caeli', Cam='Camelopardalis', Cnc='Cancri', CVn='Canum Venaticorum',
           CMa='Canis Majoris', CMi='Canis Minoris', Cap='Capricorni', Car='Carinae', Cas='Cassiopeiae', Cen='Centauri',
           Cep='Cephei', Cet='Ceti', Cha='Chamaeleontis', Cir='Circini', Col='Columbae', Com='Comae Berenices',
           CrA='Coronae Australis', CrB='Coronae Borealis', Crv='Corvi', Crt='Crateris', Cru='Crucis', Cyg='Cygni',
           Del='Delphini', Dor='Doradus', Dra='Draconis', Equ='Equulei', Eri='Eridani', For='Fornacis', Gem='Geminorum',
           Gru='Gruis', Her='Herculis', Hor='Horologii', Hya='Hydrae', Hyi='Hydri', Ind='Indi', Lac='Lacertae',
           Leo='Leonis', LMi='Leonis Minoris', Lep='Leporis', Lib='Librae', Lup='Lupi', Lyn='Lyncis', Lyr='Lyrae',
           Men='Mensae', Mic='Microscopii', Mon='Monocerotis', Mus='Muscae', Nor='Normae', Oct='Octantis', Oph='Ophiuchi',
           Ori='Orionis', Pav='Pavonis', Peg='Pegasi', Per='Persei', Phe='Phoenicis', Pic='Pictoris', Psc='Piscium',
           PsA='Piscis Austrini', Pup='Puppis', Pyx='Pyxidis', Ret='Reticuli', Sge='Sagittae', Sgr='Sagittarii',
           Sco='Scorpii', Scl='Sculptoris', Sct='Scuti', Ser='Serpentis', Sex='Sextantis', Tau='Tauri', Tel='Telescopii',
           Tri='Trianguli', TrA='Trianguli Australis', Tuc='Tucanae', UMa='Ursae Majoris', UMi='Ursae Minoris',
           Vel='Velorum', Vir='Virginis', Vol='Volantis', Vul='Vulpeculae')
GEN_LC = {k.lower(): v for k, v in GEN.items()}
SUP = {'1': '¹', '2': '²', '3': '³', '4': '⁴', '5': '⁵', '6': '⁶', '7': '⁷', '8': '⁸', '9': '⁹'}


def expand(alias):
    """'ALF Cen' -> 'Alpha Centauri', 'TET1 Ori C' -> 'Theta1 Orionis C', '61 Cyg' -> '61 Cygni'."""
    parts = alias.split(' ')
    if len(parts) < 2: return None
    head, con = parts[0], parts[1]
    g = GEN_LC.get(con.lower())
    if g is None: return None
    letters = ''.join(ch for ch in head if ch.isalpha()); digits = head[len(letters):]
    if letters and letters.upper() in GREEK and digits.isdigit() | (digits == ''):
        first = GREEK[letters.upper()] + digits
    elif head.isdigit() and not letters:
        first = head
    else:
        return None
    return ' '.join([first, g] + parts[2:])


def display_name(full):
    al = aliases(full)
    if not al: return full
    e = expand(al[0])
    return (e + '/' + full) if e and e not in al else full


# ---------- stars ----------
stars = []          # dict(name, ra, dec, dist, d, kind, src, fn)
alias_ix = {}       # alias -> index in stars (CSV rows only)
def num_or_none(x):
    try: return float(str(x).split('//')[0].strip())
    except (TypeError, ValueError): return None


for csvfn in sorted((n for n in pak.names('stars/') if n.endswith('.csv')), key=lambda n: (n != 'stars/HIPPARCOS.csv', n)):
    # SE loads every stars/*.csv; cluster files (Pleiades.csv, Orion-Nebula.csv) hold members HIPPARCOS.csv omits,
    # some 'positioned to match nebula model'. A later CSV row replaces an earlier one sharing an alias.
    for r in pak.csv(csvfn):
        if not r.get('Name') or num_or_none(r.get('RA')) is None: continue
        if num_or_none(r.get('Dec')) is None: bad[csvfn] += 1; continue
        d = {'AppMagn': [r.get('AppMagn') or ''], 'Class': [r.get('SpecClass') or '']}
        for k_src, k_dst in (('MassSol', 'MassSol'), ('RadSol', 'RadSol'), ('Temperature', 'Teff')):
            v = num_or_none(r.get(k_src))
            if v is not None: d[k_dst] = [str(v)]
        for a in aliases(r['Name']):
            i = alias_ix.get(a)
            if i is not None and stars[i]['alive'] and stars[i]['fn'] != csvfn: stars[i]['alive'] = False
        stars.append(dict(type='Star', name=r['Name'], ra=num_or_none(r['RA']), dec=num_or_none(r['Dec']), dist=num_or_none(r.get('Dist')) or 0.0, d=d,
                          fn=csvfn, alive=True))
        for a in aliases(r['Name']): alias_ix[a] = len(stars) - 1
n_csv = len(stars)
removed = replaced = 0
nodist = []
solved = []
host_names = set()
for fn in pak.names('stars/'):
    if not fn.endswith('.sc'): continue
    for typ, name, d in C.parse_sc(pak.text(fn)):
        if typ in ('RemoveStar', 'Remove'):
            i = alias_ix.get(name.strip())
            if i is not None and stars[i]['alive']: stars[i]['alive'] = False; removed += 1
            continue
        if typ not in ('Star', 'StarBarycenter') or 'RA' not in d or 'Dec' not in d: continue
        for a in aliases(name):
            i = alias_ix.get(a)
            if i is not None and stars[i]['alive']: stars[i]['alive'] = False; replaced += 1
        dist = C.f1(d, 'Dist', 0.0)
        if not dist and C.f1(d, 'Parallax'): dist = 1000.0 / C.f1(d, 'Parallax')     # mas -> pc
        if not dist and name != 'Solar System':                                      # SE's star solver: from m and class
            m_ = C.f1(d, 'AppMagn'); _, mv_, _ = class_info(d['Class'][0] if d.get('Class') else None)
            if m_ is not None and mv_ is not None: dist = 10 ** ((m_ - mv_ + 5) / 5.0); solved.append(name)
            else: nodist.append(name); continue
        try: ra, dec = C.ra_hours(d['RA']), C.dec_deg(d['Dec'])
        except (IndexError, ValueError, TypeError): bad[fn] += 1; continue
        stars.append(dict(type=typ, name=name, ra=ra, dec=dec, dist=dist, d=d, fn=fn, alive=True))
        if 'ExoPlanetsSuns' in fn: host_names.add(aliases(name)[0])
print('csv', n_csv, 'sc', len(stars) - n_csv, 'removed', removed, 'replaced', replaced, 'distance from m+class', len(solved), 'skipped (no distance/magnitude)', len(nodist))

# components & planets from planets/*.sc
parent = {}         # alias -> parent name (Barycenter / Star with ParentBody)
comps = collections.defaultdict(list)   # top-level name -> component dicts
planets_of = collections.Counter()
comp_names = collections.defaultdict(list)
pl_objs = []
for fn in pak.names('planets/'):
    if not fn.endswith('.sc'): continue
    for typ, name, d in C.parse_sc(pak.text(fn)):
        pb = d.get('ParentBody')
        if pb: parent[aliases(name)[0]] = pb[0]
        pl_objs.append((typ, name, d))
top_alias = {}
for s in stars:
    if s['alive']:
        for a in aliases(s['name']): top_alias.setdefault(a, s)


def top_of(nm, depth=0):
    if nm in top_alias: return top_alias[nm]
    if depth > 8 or nm not in parent: return None
    return top_of(parent[nm], depth + 1)


for typ, name, d in pl_objs:
    pb = d.get('ParentBody')
    if not pb: continue
    t = top_of(pb[0])
    if t is None: continue
    if typ == 'Star': comps[id(t)].append(d); comp_names[id(t)].append(aliases(name)[0])
    elif typ in ('Planet', 'DwarfPlanet'): planets_of[id(t)] += 1

recs = []; strings = []; sidx = {}


def S_(s):
    if s is None or s == '': return -1
    if s not in sidx: sidx[s] = len(strings); strings.append(s)
    return sidx[s]


def star_name(s):
    """'Display/Alias/...' plus '|Comp A;Comp B' for barycenters. A barycenter with one catalogued component
    (e.g. TRAPPIST-1's '2MASS J2306...') is shown by its component's name, as SE's search does."""
    cn = comp_names.get(id(s), [])
    full = s['name']
    if s['type'] == 'StarBarycenter' and len(cn) == 1 and cn[0] not in aliases(full): full = cn[0] + '/' + full
    full = display_name(full)
    return full + ('|' + ';'.join(cn) if len(cn) > 1 else '')


how = collections.Counter(); kinds = collections.Counter(); rec_s = []
for s in stars:
    if not s['alive']: continue
    d = s['d']; dist = s['dist']
    cls = d['Class'][0] if d.get('Class') else None
    cteff, cmv, ckind = class_info(cls)
    kind = file_kind(s['fn']) or ckind
    if s['type'] == 'StarBarycenter':
        kind = 1 if kind == 0 else kind
        flux = 0.0; teffs = []; parts = comps.get(id(s), [])
        for cd in parts:
            ccls = cd['Class'][0] if cd.get('Class') else None
            ct, cm, ck = class_info(ccls)
            M, src = abs_mag(cd, dist, ct, cm, ck)
            if M < 90: flux += 10 ** (-0.4 * M); teffs.append((10 ** (-0.4 * M), C.f1(cd, 'Teff') or ct or 5800))
            if cls is None and ccls: cls = ccls
        own = C.f1(d, 'AppMagn')
        if own is not None and dist > 0:                                # the system's own catalogued magnitude wins
            M = own - 5 * math.log10(dist / 10.0); src = 'V'
            teff = max(teffs)[1] if teffs else (C.f1(d, 'Teff') or cteff or 5800)
        elif flux > 0:
            M = -2.5 * math.log10(flux); src = 'comps'
            teff = max(teffs)[1]
        else:
            M, src = abs_mag(d, dist, cteff, cmv, kind); teff = C.f1(d, 'Teff') or cteff or 5800
        if s['name'] == 'Solar System': s['name'] = 'Sun/Solar System'; M, src, teff, cls = 4.83, 'Sun', 5772.0, 'G2V'
    else:
        M, src = abs_mag(d, dist, cteff, cmv, kind)
        teff = C.f1(d, 'Teff') or cteff or 5800
    if kind in (4, 5): M = 99.0
    how[src] += 1; kinds[kind] += 1
    p = xyz(s['ra'], s['dec'], dist)
    flags = 1 if aliases(s['name'])[0] in host_names else 0
    recs.append((p[0], p[1], p[2], M, float(teff), C.f1(d, 'MassSol', -1.0), C.f1(d, 'RadSol', -1.0),
                 S_(star_name(s)), S_(cls), kind, flags, min(planets_of.get(id(s), 0), 65535)))
    rec_s.append(s)
order = sorted(range(len(recs)), key=lambda k: recs[k][3])
recs = [recs[k] for k in order]; rec_s = [rec_s[k] for k in order]
with open(OUT + '/stars.bin', 'wb') as o:
    o.write(b'KCST' + struct.pack('<II', 2, len(recs)))
    for t in recs: o.write(struct.pack('<dddffffiiBBH', *t))
    o.write(struct.pack('<I', len(strings)))
    for s_ in strings:
        b = s_.encode('utf-8'); o.write(struct.pack('<H', len(b)) + b)
print('stars', len(recs), 'strings', len(strings), 'mag source', dict(how), 'kinds', dict(kinds),
      'with planets', sum(1 for r in recs if r[11]))



# ---------- multiple-star systems: planets/*.sc Star / Barycenter objects with ParentBody chains -> multistars.bin ----------
# SE: each component orbits its parent (a StarBarycenter of stars.bin, or a nested Barycenter) on a Keplerian orbit;
# RefPlane default for stars and barycenters is "Extrasolar" (the sky plane seen from Earth).
rec_of = {}
for k, s in enumerate(rec_s):
    for a in aliases(s['name']): rec_of.setdefault(a, k)
nodes = []; node_of = {}
for typ, name, d in pl_objs:
    if typ not in ('Star', 'Barycenter') or not d.get('ParentBody'): continue
    nd = dict(typ=typ, name=name, d=d, pb=d['ParentBody'][0])
    for a in aliases(name): node_of.setdefault(a, len(nodes))
    nodes.append(nd)


def resolve(nd, depth=0):
    """-> (stars.bin index, parent node index or -1)"""
    pb = nd['pb']
    if pb in node_of and nodes[node_of[pb]] is not nd:
        j = node_of[pb]; sysk, _ = resolve(nodes[j], depth + 1) if depth < 8 else (-1, -1)
        return sysk, j
    return rec_of.get(pb, -1), -1


REF = {'static': 0, 'fixed': 1, 'equator': 2, 'ecliptic': 3, 'laplace': 4, 'extrasolar': 5}
out = []; keep = {}
for j, nd in enumerate(nodes):
    sysk, pj = resolve(nd)
    if sysk < 0: continue
    nd['sys'] = sysk; nd['pj'] = pj
for j, nd in enumerate(nodes):
    if 'sys' in nd: keep[j] = len(keep)


def mass_of(nd):
    m = C.f1(nd['d'], 'MassSol')
    if m: return m
    if nd['typ'] == 'Barycenter':
        return sum(mass_of(c) for c in nodes if c.get('pj') == node_of.get(aliases(nd['name'])[0]) and 'sys' in c) or 1.0
    ct, cm, ck = class_info(nd['d']['Class'][0] if nd['d'].get('Class') else None)
    return 1.0


ms_strings = []; n_orb = 0; n_noorb = 0
recs_ms = []
for j, nd in enumerate(nodes):
    if j not in keep: continue
    d = nd['d']; s = rec_s[nd['sys']]; dist = s['dist']
    cls = d['Class'][0] if d.get('Class') else None
    ct, cm, ck = class_info(cls)
    kind = ck
    if nd['typ'] == 'Barycenter': M, teff = 99.0, 0.0
    else:
        M, _ = abs_mag(d, dist, ct, cm, ck); teff = C.f1(d, 'Teff') or C.f1(d, 'Temperature') or ct or 5800.0
        if kind in (4, 5): M = 99.0
        elif M > 90 and (C.f1(d, 'MassSol') or 0) > 0: M = 4.83 - 2.5 * math.log10(C.f1(d, 'MassSol') ** 3.5)   # main-sequence mass-luminosity
    rad = C.f1(d, 'RadSol') or ((C.f1(d, 'Radius') or 0) / 695700.0) or -1.0
    mass = C.f1(d, 'MassSol') or -1.0
    o = d.get('Orbit'); o = o[0] if o and isinstance(o[0], dict) else {}
    g = lambda *ks: next((C.f1(o, k_) for k_ in ks if C.f1(o, k_) is not None), None)
    Pd = g('PeriodDays'); Py = g('Period')
    if Pd is None and Py is not None: Pd = Py * 365.24218985
    a = g('SemiMajorAxis', 'Separation'); akm = g('SemiMajorAxisKm', 'SeparationKm')
    if a is None and akm is not None: a = akm * 6.684587122268446e-09
    e = g('Eccentricity') or 0.0; inc = g('Inclination') or 0.0
    node = g('AscendingNode', 'PositionAngle') or 0.0
    w = g('ArgOfPericenter', 'ArgOfPericen', 'ArgOfPeriapsis')
    lp = g('LongOfPericenter', 'LongOfPericen', 'LongOfPeriapsis')
    if w is None: w = (lp - node) if lp is not None else 0.0
    M0 = g('MeanAnomaly')
    if M0 is None:
        ml = g('MeanLongitude'); M0 = (ml - (lp if lp is not None else node + w)) if ml is not None else 0.0
    ep = g('Epoch') or 2451545.0
    rp = o.get('RefPlane') or o.get('Type'); rp = REF.get(str(rp[0]).lower(), 5) if rp else 5
    if a is None or a <= 0: n_noorb += 1; a = 0.0
    else: n_orb += 1
    if (Pd is None or Pd <= 0) and a > 0:                     # Kepler with the parent's total mass
        pj = nd['pj']
        sibs = [c for c in nodes if 'sys' in c and c['pj'] == pj and (pj >= 0 or c['sys'] == nd['sys'])]
        Mt = sum(mass_of(c) for c in sibs) or 1.0; mi = mass_of(nd)
        arel = a * Mt / max(Mt - mi, 1e-3) if len(sibs) > 1 else a
        Pd = math.sqrt(arel ** 3 / Mt) * 365.24218985
    ms_strings.append(display_name(nd['name']))
    recs_ms.append((nd['sys'], keep.get(nd['pj'], -1) if nd['pj'] >= 0 else -1, 1 if nd['typ'] == 'Barycenter' else 0, kind,
                    M, float(teff), float(rad), float(mass), Pd or 0.0, a, e, inc, node, w, M0, ep, rp, len(ms_strings) - 1))
with open(OUT + '/multistars.bin', 'wb') as f:
    f.write(b'KCMS' + struct.pack('<II', 1, len(recs_ms)))
    for t in recs_ms: f.write(struct.pack('<iiBBffffddddddddBi', *t))
    f.write(struct.pack('<I', len(ms_strings)))
    for s_ in ms_strings:
        b = s_.encode('utf-8'); f.write(struct.pack('<H', len(b)) + b)
print('multistars', len(recs_ms), 'with orbit', n_orb, 'no orbit', n_noorb, 'systems', len(set(r[0] for r in recs_ms)))

# ---------- deep sky ----------
dso = []; dstr = []; didx = {}


def D_(s):
    if s is None or s == '': return -1
    if s not in didx: didx[s] = len(dstr); dstr.append(s)
    return didx[s]


seen = {}
bad_q = []
# SE Quat conventions, fitted against real position angles / inclinations (M31, M33, M104, M101 for .sc;
# 13 edge-on/inclined NGC galaxies for NGC-IC.csv). SE frame (x,y,z) -> equatorial J2000 (X,Y,Z) = (z, x, y).
FA = np.array([[0, 0, 1], [1, 0, 0], [0, 1, 0]], float)          # .sc objects: model z = disk normal (MW z -> SGP, 0.6 deg)
FB = np.array([[0, 0, 1], [1, 0, 0], [0, -1, 0]], float)         # NGC-IC.csv: model y = disk normal


def qmat(q):
    w, x, y, z = q; n = math.sqrt(w * w + x * x + y * y + z * z); w, x, y, z = w / n, x / n, y / n, z / n
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def axes(q, csv):
    """-> (u, v) in-plane unit axes (B1950 equatorial); normal = u x v."""
    R = qmat(q).T
    if csv: u, v = FB @ R[:, 0], FB @ R[:, 2]
    else: u, v = FA @ R[:, 0], FA @ R[:, 1]
    u = P @ u; v = P @ v
    return u / np.linalg.norm(u), v / np.linalg.norm(v)


def add_dso(name, kind, typ, ra, dec, dist, radius, absmag, q, csv=False):
    key = aliases(name)[0]
    if key in seen: dso[seen[key]] = None
    p = xyz(ra, dec, dist)
    try: q = tuple(float(x) for x in q) if q and len(q) == 4 else None
    except (TypeError, ValueError): bad_q.append(name); q = None
    if q is not None and sum(x * x for x in q) < 1e-12: q = None
    if q is None:                                                     # no orientation: face-on to Sol
        l = p / max(np.linalg.norm(p), 1e-30); u = np.cross([0, 0, 1.0], l)
        u = u / np.linalg.norm(u) if np.linalg.norm(u) > 1e-9 else np.array([1.0, 0, 0]); v = np.cross(l, u)
    else: u, v = axes(q, csv)
    seen[key] = len(dso)
    dso.append((p[0], p[1], p[2], radius, absmag, u[0], u[1], u[2], v[0], v[1], v[2], D_(display_name(name)), D_(typ), kind))


for fn in ('galaxies/NGC-IC.csv', 'galaxies/NGC-IC_fixed.csv'):
    if not pak.has(fn): print('no', fn, 'in this version'); continue
    for r in pak.csv(fn):
        try:
            q = tuple(num_or_none(r.get('Quat.' + k)) for k in 'wxyz'); q = q if None not in q else None
            add_dso(r['Name'], 0, r.get('Type'), float(r['RA']), float(r['Dec']), float(r['Dist']), float(r['Radius']), float(r['AbsMagn']), q, csv=True)
        except (KeyError, TypeError, ValueError): bad[fn] += 1
CL = {'Open': 2, 'Globular': 3}
for fn in pak.names('galaxies/') + pak.names('clusters/') + pak.names('nebulae/'):
    if not fn.endswith('.sc'): continue
    for typ, name, d in C.parse_sc(pak.text(fn)):
        if typ not in ('Galaxy', 'Quasar', 'Cluster', 'Nebula') or 'RA' not in d: continue
        dist = C.f1(d, 'Dist', 0.0); rad = C.f1(d, 'Radius', 0.0)
        t = d['Type'][0] if d.get('Type') else ''
        kind = {'Galaxy': 0, 'Quasar': 1, 'Nebula': 5}.get(typ, CL.get(t, 4))
        M = C.f1(d, 'AbsMagn')
        if M is None:
            m = C.f1(d, 'AppMagn')
            M = m - 5 * math.log10(dist / 10.0) if m is not None and dist > 0 else 99.0
        q = d['Quat'][0] if d.get('Quat') and isinstance(d['Quat'][0], tuple) else None
        try: add_dso(name, kind, t, C.ra_hours(d['RA']), C.dec_deg(d['Dec']), dist, rad, M, q)
        except (IndexError, KeyError, TypeError, ValueError): bad[fn] += 1
dso = [x for x in dso if x is not None]
with open(OUT + '/dso.bin', 'wb') as o:
    o.write(b'KCDS' + struct.pack('<II', 2, len(dso)))
    for t in dso: o.write(struct.pack('<dddffffffffiiBxxx', *t))
    o.write(struct.pack('<I', len(dstr)))
    for s_ in dstr:
        b = s_.encode('utf-8'); o.write(struct.pack('<H', len(b)) + b)
print('dso', len(dso), collections.Counter(x[13] for x in dso), 'unparsable Quat:', bad_q[:5])
if bad: print('lines that could not be read (left out):', dict(bad))
mw = next((x for x in dso if dstr[x[11]].split('/')[0] == 'Milky Way'), None)
if mw is None: sys.exit('The Milky Way is not in these catalogs: this version of SpaceEngine keeps them in a way Kerbal Cosmos does not know yet.')
nrm = np.cross(mw[5:8], mw[8:11])
print('Milky Way centre (pc B1950) %.1f %.1f %.1f radius %.0f normal %s' % (mw[0], mw[1], mw[2], mw[3], np.round(nrm, 4)))


# ---------- to check by eye (-v) ----------
def show(nm):
    for t in recs:
        if nm in aliases(strings[t[7]].split('|')[0]):
            dd = math.sqrt(t[0] ** 2 + t[1] ** 2 + t[2] ** 2)
            ra = math.degrees(math.atan2(t[1], t[0])) % 360 / 15; de = math.degrees(math.asin(t[2] / dd)) if dd else 0
            m = t[3] + 5 * math.log10(dd / 10) if dd > 0 else t[3]
            print('%-22s %8.3f pc RA(B1950) %7.4fh Dec %+8.4f m %6.2f M %6.2f T %6.0f cls %s kind %d planets %d' %
                  (nm, dd, ra, de, m, t[3], t[4], strings[t[8]] if t[8] >= 0 else '-', t[9], t[11])); return
    print(nm, 'not found')


for nm in [] if '-v' not in sys.argv else ['Sun', 'Sirius', 'Vega', 'Alpha Centauri', 'Proxima Cen', "Barnard's Star", 'Polaris', 'Alpha Orionis', 'Canopus', 'Arcturus', 'Tau Ceti', 'Ran', 'TRAPPIST-1', '61 Cygni', 'Betelgeuse System', 'Luhman 16']:
    show(nm)
