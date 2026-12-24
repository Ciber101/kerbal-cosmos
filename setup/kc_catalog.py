#!/usr/bin/env python3
"""SpaceEngine catalog reader (Catalogs.pak = zip of .sc / .csv files shipped with SpaceEngine).

SE script grammar (as used by the shipped catalogs): '//' and '/* */' comments, CRLF lines,
top-level statements  `Type "Name/Alias/..." { Key value... ; Nested { ... } }`  or `RemoveStar "Name"`,
plain `Key value` lines (LogLevel, OctreeSize ...). Values on a line: numbers, quoted strings, ( vectors ).
Coordinates: RA in hours (decimal or 'h m s'), Dec in degrees (decimal or 'd m s', sign on the first token),
Dist in parsecs, ICRS / J2000.
"""
import re, zipfile, io, csv

TOKEN = re.compile(r'"[^"]*"|\(|\)|\{|\}|[^\s(){}",]+')


def strip_comments(text):
    text = re.sub(r'/\*.*?\*/', ' ', text, flags=re.S)
    out = []
    for line in text.replace('\r', '').split('\n'):
        # remove // comments that are not inside quotes
        q = False; cut = len(line)
        for i, ch in enumerate(line):
            if ch == '"': q = not q
            elif ch == '/' and not q and line[i:i + 2] == '//': cut = i; break
        out.append(line[:cut])
    return out


def parse_sc(text):
    """Returns list of (type, name, dict). dict values: list of tokens (str/float/tuple) or nested dict list."""
    lines = strip_comments(text)
    objs = []
    stack = []          # stack of dicts
    pending = None      # (type, name) waiting for '{'  or nested key waiting for '{'
    for raw in lines:
        toks = TOKEN.findall(raw)
        i = 0
        while i < len(toks):
            t = toks[i]
            if t == '{':
                if pending is None: pending = ('?', '')
                d = {}
                if not stack:
                    objs.append((pending[0], pending[1], d))
                else:
                    stack[-1].setdefault(pending[0], []).append(d)
                stack.append(d); pending = None; i += 1; continue
            if t == '}':
                if stack: stack.pop()
                i += 1; continue
            # statement starts here; rest of line are values
            key = t; vals = []; i += 1
            while i < len(toks) and toks[i] not in ('{', '}'):
                v = toks[i]
                if v == '(':
                    vec = []; i += 1
                    while i < len(toks) and toks[i] != ')':
                        vec.append(num(toks[i])); i += 1
                    vals.append(tuple(vec))
                elif v.startswith('"'): vals.append(v[1:-1])
                else: vals.append(v)
                i += 1
            if not stack:
                if key in ('RemoveStar', 'Remove') and vals:
                    objs.append((key, vals[0], {}))
                elif vals and isinstance(vals[0], str) and key[0].isupper() and _is_name_stmt(toks, raw):
                    pending = (key, vals[0])
                else:
                    pending = (key, vals[0] if vals and isinstance(vals[0], str) else '')
            else:
                if vals:
                    stack[-1][key] = vals
                else:
                    pending = (key, '')            # nested block name, '{' follows
    return objs


def _is_name_stmt(toks, raw):
    return '"' in raw


def num(s):
    try: return float(s)
    except Exception: return s


def f1(d, k, default=None):
    v = d.get(k)
    if not v or isinstance(v[0], dict): return default
    x = num(v[0]) if isinstance(v[0], str) else v[0]
    return x if isinstance(x, float) else default


def ra_hours(vals):
    xs = [float(v) for v in vals if _isnum(v)]
    if len(xs) >= 3: return xs[0] + xs[1] / 60 + xs[2] / 3600
    if len(xs) == 2: return xs[0] + xs[1] / 60
    return xs[0]


def dec_deg(vals):
    raw = [v for v in vals if _isnum(v)]
    xs = [abs(float(v)) for v in raw]
    neg = str(raw[0]).strip().startswith('-')
    if len(xs) >= 3: d = xs[0] + xs[1] / 60 + xs[2] / 3600
    elif len(xs) == 2: d = xs[0] + xs[1] / 60
    else: d = xs[0]
    return -d if neg else d


def _isnum(v):
    try: float(v); return True
    except Exception: return False


class Pak:
    def __init__(self, path):
        self.z = zipfile.ZipFile(path)
        if any(i.flag_bits & 1 for i in self.z.infolist()): raise ValueError('its files are encrypted')
        self.all = set(self.z.namelist())

    def has(self, name): return name in self.all

    def names(self, prefix):
        return sorted(n for n in self.z.namelist() if n.startswith(prefix))

    def text(self, name):
        return self.z.read(name).decode('utf-8', errors='replace')

    def csv(self, name):
        return list(csv.DictReader(io.StringIO(self.text(name).replace('\r', ''))))
