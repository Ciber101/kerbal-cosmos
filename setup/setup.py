#!/usr/bin/env python3
"""Kerbal Cosmos setup: builds the mod's data from YOUR OWN copy of SpaceEngine. Nothing of SpaceEngine is shipped with
Kerbal Cosmos; this reads the unencrypted data files of your install and writes the results into KSP's GameData.

    python setup.py --se "<SpaceEngine folder>" --ksp "<Kerbal Space Program folder>"

"Kerbal Cosmos Setup.exe" runs it for you. By hand (Linux, or when the exe cannot run): copy GameData/KerbalCosmos into KSP's
GameData first, then run this with Python 3.8 or newer that has numpy and pillow (pip install numpy pillow).

What it makes (in GameData/KerbalCosmos/PluginData):
  stars.bin, multistars.bin, dso.bin   the star, multiple-star and deep-sky catalogs (data/catalogs/Catalogs.pak)
  dso_models.cfg, Textures/, tex_stats.cfg, galaxy_bulge.txt   galaxy and nebula model presets and pictures
                                       (models/*-sprite.pak, textures/galaxies, textures/nebulae, textures/common)
  wiki.txt                             object descriptions (data/locale/eng-db.cfg)
SpaceEngine's own folder is only read, nothing is written there.
Everything is made in a folder of its own first and put into place at the end: a run that was stopped half way changes nothing.
When neither SpaceEngine nor this tool has changed since the last time, there is nothing to do (--force builds it anyway)."""
import argparse, csv, glob, hashlib, io, os, re, shutil, subprocess, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
FILES = ('stars.bin', 'multistars.bin', 'dso.bin', 'dso_models.cfg', 'tex_stats.cfg', 'galaxy_bulge.txt', 'wiki.txt')
PAKS = ('catalogs/Catalogs.pak', 'models/galaxies/Galaxies-sprite.pak', 'models/nebulae/Nebulae-sprite.pak', 'textures/common/Common.pak',
        'textures/galaxies/GalaxiesTex.pak', 'textures/nebulae/NebulaeTex.pak', 'locale/eng-db.cfg')
SCRIPT = 'KerbalCosmos_ModelHarvest'


def log(*a):
    print(*a, flush=True)


def stop(text):
    raise SystemExit('STOPPED: ' + text)


def find_se(path):
    p = os.path.abspath(path)
    for c in (p, os.path.join(p, 'SpaceEngine'), os.path.dirname(p), os.path.dirname(os.path.dirname(p))):
        if os.path.isfile(os.path.join(c, 'data', 'catalogs', 'Catalogs.pak')): return c
    stop('SpaceEngine is not in %s (there is no data/catalogs/Catalogs.pak). Choose the folder that has "data" and "system" in it.' % path)


def open_pak(p):
    try: z = zipfile.ZipFile(p)
    except (OSError, zipfile.BadZipFile) as e: stop('cannot read %s (%s). In Steam: SpaceEngine > Properties > Installed files > Verify.' % (p, e))
    if any(i.flag_bits & 1 for i in z.infolist()): stop('%s is encrypted: not used' % p)
    return z


def stamp(se):
    """What the data depends on: SpaceEngine's files (size and date) and the programs that read them."""
    h = hashlib.sha1()
    for p in PAKS:
        f = os.path.join(se, 'data', *p.split('/'))
        h.update(('%s %s\n' % (p, '%d %d' % (os.path.getsize(f), int(os.path.getmtime(f))) if os.path.exists(f) else '-')).encode())
    for f in sorted(glob.glob(os.path.join(HERE, '*.py'))): h.update(open(f, 'rb').read().replace(b'\r', b''))
    return h.hexdigest()


def prepare_dso_source(se, src):
    """Presets, sprite sheets and pictures, pictures reduced to at most 512 px (the Milky Way 1024)."""
    from PIL import Image
    Image.MAX_IMAGE_PIXELS = None
    os.makedirs(os.path.join(src, 'models'), exist_ok=True)
    for pak in ('models/galaxies/Galaxies-sprite.pak', 'models/nebulae/Nebulae-sprite.pak'):
        p = os.path.join(se, 'data', pak)
        if not os.path.exists(p): log('  missing ' + pak); continue
        z = open_pak(p); kind = 'gal' if 'galaxies' in pak else 'neb'
        for n in z.namelist():
            if n.lower().endswith('.pst'):
                open(os.path.join(src, 'models', kind + '_' + os.path.basename(n)), 'wb').write(z.read(n))
    z = open_pak(os.path.join(se, 'data', 'textures', 'common', 'Common.pak'))
    for n in ('sprites_gal.png', 'sprites_neb.png', 'galaxy_bulge.tif'):
        try: open(os.path.join(src, n), 'wb').write(z.read(n))
        except KeyError: stop('%s is not in Common.pak: this version of SpaceEngine keeps its pictures in a way Kerbal Cosmos does not know yet.' % n)
    for pak, sub in (('textures/galaxies/GalaxiesTex.pak', 'galaxies'), ('textures/nebulae/NebulaeTex.pak', 'nebulae')):
        p = os.path.join(se, 'data', pak); d = os.path.join(src, 'small', sub); os.makedirs(d, exist_ok=True)
        if not os.path.exists(p): log('  missing ' + pak); continue
        z = open_pak(p); k = 0
        for n in z.namelist():
            base, ext = os.path.splitext(os.path.basename(n))
            if ext.lower() not in ('.png', '.jpg', '.jpeg') or base.endswith(('_small', '_sys')): continue
            try: im = Image.open(io.BytesIO(z.read(n))); im.load()
            except Exception as e: log('  left out %s: %s' % (n, e)); continue
            im = im.convert('RGBA')
            lim = 1024 if base.lower() == 'milkyway' else 512
            if max(im.size) > lim:
                s = lim / max(im.size); im = im.resize((max(1, round(im.size[0] * s)), max(1, round(im.size[1] * s))), Image.LANCZOS)
            im.save(os.path.join(d, base + '.png')); k += 1
        log('  %d %s pictures' % (k, sub))


def build_wiki(se, out):
    p = os.path.join(se, 'data', 'locale', 'eng-db.cfg')
    t = open(p, encoding='utf-8', errors='replace').read() if os.path.exists(p) else ''
    if not t: log('  no eng-db.cfg: no descriptions')
    n = 0
    with open(os.path.join(out, 'wiki.txt'), 'w', encoding='utf-8') as o:
        o.write('# object descriptions, one per block: "### Name|LocName" then text\n')
        for m in re.finditer(r'RObject\s*\{(.*?)\n\}', t.replace('\r', ''), re.S):
            b = m.group(1)
            nm = re.search(r'\bName\s+"([^"]*)"', b); ln = re.search(r'\bLocName\s+"([^"]*)"', b); ds = re.search(r'\bDescr\s+"(.*?)"\s*(?:\n\s*\w|\Z)', b, re.S)
            if not nm or not ds: continue
            text = re.sub(r'\[/?sup\]', '', ds.group(1)).strip()
            o.write('### %s|%s\n%s\n' % (nm.group(1), ln.group(1) if ln else nm.group(1), text)); n += 1
    log('  %d descriptions' % n)


def write_harvest(se, out):
    """A SpaceEngine script that flies past every galaxy and nebula with a model preset, plus a dozen catalog galaxies of
    each type, so SpaceEngine builds and saves their particle models (read by Kerbal Cosmos at startup)."""
    cfg = open(os.path.join(out, 'dso_models.cfg'), encoding='utf-8', errors='replace').read()
    objs, types = [], set()
    for blk in re.findall(r'\{(.*?)\}', cfg, re.S):
        kind = re.search(r'kind\s*=\s*(\w+)', blk); o = re.search(r'UseForObject\s*=\s*(.+)', blk); t = re.search(r'UseForType\s*=\s*(\S+)', blk)
        if o: objs.append(((kind.group(1) if kind else ''), o.group(1).strip()))
        if t: types.add(t.group(1).strip())
    z = open_pak(os.path.join(se, 'data', 'catalogs', 'Catalogs.pak')); bytype = {}
    rows = csv.DictReader(io.StringIO(z.read('galaxies/NGC-IC.csv').decode('utf-8', 'replace').replace('\r', ''))) if 'galaxies/NGC-IC.csv' in z.namelist() else []
    for r in rows:
        ty = (r.get('Type') or '').strip()
        if ty in types and r.get('Name') and len(bytype.setdefault(ty, [])) < 12: bytype[ty].append(r['Name'].split('/')[0])
    lines = ['// Kerbal Cosmos: lets SpaceEngine build and save its galaxy and nebula models on this PC.',
             '// In SpaceEngine open the console (~) and type:  run ' + SCRIPT,
             '// Then leave it running (about 30 to 60 minutes). It returns to Earth when done.',
             'Set ShowCatPlanets false', 'Set ShowProcPlanets false', '']
    visit = [('// %s' % ('nebula' if k == 'NebulaModel' else 'galaxy'), n) for k, n in objs]
    for ty in sorted(bytype): visit += [('// type ' + ty, n) for n in bytype[ty]]
    for tag, name in visit:
        lines += [tag, 'Select "%s"' % name.replace('"', ''), 'Goto', '{', '\tTime 1', '\tDistRad 2.5', '}', 'Wait 2.5',
                  'WaitTrigger "LoadingComplete" { MaxWaitTime 15 }', 'Wait 3', '']
    lines += ['Select "Earth"', 'Goto', '{', '\tTime 1', '}', 'Print "Kerbal Cosmos: model harvest done. You can close SpaceEngine."']
    f = os.path.join(out, SCRIPT + '.se'); open(f, 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
    log('  a script that lets SpaceEngine fly past %d objects: %s' % (len(visit), f))


def steam_libraries(se):
    """Steam's folders on Linux: the one SpaceEngine lies in, the usual ones, and the libraries named in them."""
    home = os.path.expanduser('~'); tops = [os.path.dirname(os.path.dirname(os.path.dirname(se)))]
    tops += [os.path.join(home, *p.split('/')) for p in ('.local/share/Steam', '.steam/steam', '.steam/root', '.var/app/com.valvesoftware.Steam/.local/share/Steam', '.var/app/com.valvesoftware.Steam/data/Steam', 'snap/steam/common/.local/share/Steam')]
    for t in list(tops):
        f = os.path.join(t, 'steamapps', 'libraryfolders.vdf')
        if os.path.isfile(f): tops += re.findall(r'"path"\s+"([^"]+)"', open(f, encoding='utf-8', errors='replace').read())
    return list(dict.fromkeys(os.path.realpath(t) for t in tops if os.path.isdir(os.path.join(t, 'steamapps'))))


def bring_models(se, out):
    """Linux: Proton gives every game a Windows of its own, so KSP cannot see what SpaceEngine has saved in its one. The models are copied
    to where Kerbal Cosmos looks as well (PluginData/Models)."""
    if os.name == 'nt': return
    n = 0
    for lib in steam_libraries(se):
        for d in glob.glob(os.path.join(glob.escape(lib), 'steamapps', 'compatdata', '314650', 'pfx', 'drive_c', 'users', '*', 'AppData', 'Local', 'Cosmographic', 'SpaceEngine', 'models')):
            for sub in ('galaxies', 'nebulae'):
                for f in glob.glob(os.path.join(glob.escape(d), sub, '*.nm')):
                    to = os.path.join(out, 'Models', sub, os.path.basename(f))
                    if os.path.exists(to) and os.path.getsize(to) == os.path.getsize(f) and os.path.getmtime(to) >= os.path.getmtime(f): continue
                    os.makedirs(os.path.dirname(to), exist_ok=True); shutil.copyfile(f, to + '.part'); os.replace(to + '.part', to); n += 1
    if n: log('  %d galaxy and nebula models copied from the Windows that Proton made for SpaceEngine' % n)


def models_saved(out):
    """The galaxy and nebula models SpaceEngine has saved on this PC, how many there are presets for, and whether the Milky Way is there."""
    have, milky = 0, False
    for top in (os.path.join(os.environ.get('LOCALAPPDATA') or '', 'Cosmographic', 'SpaceEngine', 'models'), os.path.join(out, 'Models')):
        for sub in ('galaxies', 'nebulae'):
            d = os.path.join(top, sub); f = [x.lower() for x in os.listdir(d) if x.lower().endswith('.nm')] if os.path.isdir(d) else []
            have += len(f); milky |= 'milkyway.nm' in f
    return have, open(os.path.join(out, 'dso_models.cfg'), encoding='utf-8', errors='replace').read().count('KC_DSO_MODEL'), milky


def put(tmp, out):
    """The finished data into place."""
    for f in FILES: os.replace(os.path.join(tmp, f), os.path.join(out, f))
    new, tex, old = os.path.join(tmp, 'Textures'), os.path.join(out, 'Textures'), os.path.join(out, 'Textures.old')
    shutil.rmtree(old, ignore_errors=True)
    if os.path.isdir(tex): os.rename(tex, old)
    os.rename(new, tex); shutil.rmtree(old, ignore_errors=True)


def main():
    for s in (sys.stdout, sys.stderr):
        try: s.reconfigure(encoding='utf-8', errors='replace')
        except AttributeError: pass
    ap = argparse.ArgumentParser(description='Builds the data of Kerbal Cosmos from your own SpaceEngine.')
    ap.add_argument('--se', default=os.environ.get('KC_SE'), help='SpaceEngine folder'); ap.add_argument('--ksp', default=os.environ.get('KC_KSP'), help='Kerbal Space Program folder')
    ap.add_argument('--force', action='store_true', help='build it even if nothing has changed')
    a = ap.parse_args()
    if not a.se or not a.ksp: ap.error('--se and --ksp are needed')
    try: import numpy, PIL.Image                                                               # noqa: F401
    except ImportError as e: stop('Python needs numpy and pillow (%s). Type:  %s -m pip install numpy pillow' % (e, os.path.basename(sys.executable)))
    se = find_se(a.se); gd = os.path.join(a.ksp, 'GameData', 'KerbalCosmos')
    if not os.path.isdir(gd): stop('GameData/KerbalCosmos is not in %s: copy the mod there first' % a.ksp)
    out = os.path.join(gd, 'PluginData'); os.makedirs(out, exist_ok=True); mark = os.path.join(out, 'built.txt'); st = stamp(se)
    log('SpaceEngine: ' + se); log('KSP: ' + a.ksp)
    have = all(os.path.isfile(os.path.join(out, f)) for f in FILES) and os.path.isdir(os.path.join(out, 'Textures'))
    if have and not a.force and os.path.isfile(mark) and open(mark).read().strip() == st: log('The data is up to date: SpaceEngine has not changed.')
    else:
        if shutil.disk_usage(out).free < 1 << 30: stop('less than 1 GB is free on the disk of %s' % out)
        tmp = os.path.join(out, 'build'); shutil.rmtree(tmp, ignore_errors=True); src = os.path.join(tmp, 'src'); os.makedirs(os.path.join(tmp, 'Textures')); os.makedirs(src)
        env = dict(os.environ, PYTHONIOENCODING='utf-8')
        try:
            log('[1/4] star and deep-sky catalogs')
            if subprocess.run([sys.executable, '-u', os.path.join(HERE, 'build_catalog.py'), os.path.join(se, 'data', 'catalogs', 'Catalogs.pak'), tmp], env=env).returncode: stop('the catalogs could not be built (see above)')
            log('[2/4] galaxy and nebula pictures')
            prepare_dso_source(se, src)
            if subprocess.run([sys.executable, '-u', os.path.join(HERE, 'build_dso_assets.py'), src, tmp], env=env).returncode: stop('the pictures could not be built (see above)')
            log('[3/4] descriptions')
            build_wiki(se, tmp)
            if os.path.isfile(mark): os.remove(mark)
            put(tmp, out); shutil.rmtree(os.path.join(out, 'Cache'), ignore_errors=True)       # what the game had made from the old data
            open(mark, 'w').write(st)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
    log('[4/4] galaxy and nebula models')
    write_harvest(se, out)
    bring_models(se, out)
    n, of, milky = models_saved(out)
    log('  SpaceEngine has saved %d of its %d models on this PC so far%s.' % (n, of, '' if milky else ', the Milky Way is not one of them'))
    if n < 0.5 * of or not milky:
        log('')
        log('ONE MORE STEP, only once and when you like, for galaxies and nebulae up close%s:' % ('' if milky else ' and the band of the Milky Way'))
        log('  press "Galaxies up close..." in the setup. (By hand: copy the script named above into SpaceEngine/addons/scripts, start')
        log('  SpaceEngine, press ~ , type  run ' + SCRIPT + '  and leave it running until it is back at the Earth, 30 to 60 minutes.)')
        log('  SpaceEngine saves its models while it flies past everything; Kerbal Cosmos finds them the next time KSP starts.')
        if os.name != 'nt': log('  On Linux run this program once more afterwards: it copies the models to where KSP can see them.')
    log('')
    log('done')


if __name__ == '__main__':
    main()
