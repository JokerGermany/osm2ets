# SPDX-License-Identifier: GPL-3.0-or-later
"""Junctions by one rule: every junction becomes its own prefab, shaped by the roads that really meet there.

No catalogue of game prefabs, no snapping of arms to fixed angles. For each junction:

1. ``read_roads``      OSM ways -> roads between branching nodes, with lanes, width and turn restrictions
2. ``find_junctions``  nodes too close to leave room for a road between them become one junction; every arm is cut where its
                       cross section is alone on the asphalt (that is where the prefab ends and the road starts)
3. ``build``           asphalt = union of the road surfaces with rounded corners; kerb and sidewalk follow its outline;
                       nodes, navigation curves and conflicts come from the arms (see junction_lanes.py)

Coordinates: metres, x = east, z = south, y = up. A junction prefab is local to ``origin`` (axes as in the world) and flat;
height and tilt belong to whoever places it. Right-hand traffic.
"""
from __future__ import annotations

import collections
import math
from dataclasses import dataclass, field

import numpy as np
import shapely
from scipy.ndimage import gaussian_filter1d
from scipy.spatial import cKDTree
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

KERB = 0.10                 # height of kerb and sidewalk (m)
KERB_WIDTH = 1.0            # 0.5 m gutter + 0.5 m kerb top
SIDEWALK = 2.0
KERB_STEP = 1.2             # longest kerb segment; asphalt and kerb share these points, so there is no gap between them
CORNER_RADII = (6.0, 4.5, 3.3)      # tried in this order until the arms fit
MAX_NODES = 6               # arms with traffic per prefab; further ones only touch the asphalt
MIN_ROAD = 5.0              # shortest road left between two junctions
STUB = 22.0                 # dead ends shorter than this are dropped
SHARPEST = 20.0             # largest turn of an axis within 2 m (degrees)
CLASSES = {"motorway": 7, "trunk": 6, "primary": 5, "secondary": 4, "tertiary": 3, "unclassified": 1, "residential": 1,
           "living_street": 1}
NO_SIDEWALK = {"motorway", "trunk"}


@dataclass(eq=False)
class Road:
    """A road between two branching nodes. One-way roads always run a -> b."""
    a: int
    b: int
    after_a: int            # OSM node next to a / before b: they identify the turn in restrictions
    before_b: int
    line: np.ndarray        # axis (n x 2: x, z)
    two_way: bool
    lane_count: int         # per direction
    highway: str = "unclassified"
    name: str = ""
    bridge: float = 0.0     # share of the length on bridges
    rules: list = field(default_factory=list)
    half: float = 3.75      # half width of the asphalt
    lanes: list = field(default_factory=list)       # lane centres, metres to the right of the axis in driving direction
    walk_right: float = 0.0     # sidewalk width, seen a -> b
    walk_left: float = 0.0
    swallowed: bool = False

    @property
    def weight(self) -> int:
        return CLASSES.get(self.highway.removesuffix("_link"), 1)

    @property
    def has_kerb(self) -> bool:
        return self.highway.removesuffix("_link") not in NO_SIDEWALK

    @property
    def length(self) -> float:
        return length(self.line)


# ---- lines ---------------------------------------------------------------------------------------------------------------

def length(p) -> float:
    return float(np.hypot(*np.diff(p, axis=0).T).sum())


def _along(p) -> np.ndarray:
    return np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(p, axis=0).T))])


def resample(p, n: int) -> np.ndarray:
    s = _along(p)
    t = np.linspace(0, s[-1], n)
    return np.column_stack([np.interp(t, s, p[:, k]) for k in (0, 1)])


def _dense(p, step: float) -> np.ndarray:
    return resample(p, max(1, int(round(length(p) / step))) + 1)


def right_of(d) -> np.ndarray:
    """Unit vector to the right of driving direction d (x east, z south)."""
    d = np.asarray(d)
    return np.stack([-d[..., 1], d[..., 0]], -1)


def at(p, t: float):
    """Point and direction t metres along the line."""
    s = _along(p)

    def f(v):
        return np.array([np.interp(v, s, p[:, 0]), np.interp(v, s, p[:, 1])])
    d = f(min(s[-1], t + 1)) - f(max(0, t - 1))
    return f(t), d / max(1e-9, np.hypot(*d))


def piece(p, a: float, b: float) -> np.ndarray:
    """Part of the line from a to b metres."""
    s = _along(p)
    m = (s > a + .05) & (s < b - .05)
    ends = [np.array([[np.interp(v, s, p[:, 0]), np.interp(v, s, p[:, 1])]]) for v in (a, b)]
    return np.vstack([ends[0], p[m], ends[1]])


def round_corners(p, sigma: float = 5.0) -> np.ndarray:
    """Round the corners of the OSM line; both ends stay in place."""
    q = _dense(p, 1.0)
    n = len(q)
    if n < 4:
        return q
    k = min(n - 1, int(4 * sigma))
    g = gaussian_filter1d(np.vstack([2 * q[0] - q[k:0:-1], q, 2 * q[-1] - q[-2:-k - 2:-1]]), sigma, axis=0)[k:k + n]
    g[0], g[-1] = q[0], q[-1]
    return g


def open_bends(p, rounds: int = 300) -> np.ndarray:
    """Widen only the bends no truck can drive (more than SHARPEST within 2 m); the rest of the road does not move."""
    n = max(4, int(round(length(p))) + 1)
    q = resample(p, n)
    if n < 6:
        return p
    w = np.exp(-.5 * (np.arange(-3, 4) / 1.5) ** 2)
    w /= w.sum()
    moved = False
    for _ in range(rounds):
        d = q[2:] - q[:-2]
        turn = np.diff(np.arctan2(d[:, 1], d[:, 0]))
        turn = np.degrees(np.abs((turn[:-1] + turn[1:] + math.pi) % (2 * math.pi) - math.pi))
        sharp = np.flatnonzero(turn > SHARPEST) + 2
        if not len(sharp):
            break
        moved = True
        i = np.arange(n)
        k = np.exp(-(np.abs(i[:, None] - sharp).min(1) / 5.0) ** 2) * np.clip(np.minimum(i, i[::-1]) / 2, 0, 1)
        e = np.vstack([2 * q[0] - q[3:0:-1], q, 2 * q[-1] - q[-2:-5:-1]])
        q = resample(q + (np.column_stack([np.convolve(e[:, c], w, mode="valid") for c in (0, 1)]) - q) * k[:, None], n)
    return q if moved else p


# ---- 1. roads ------------------------------------------------------------------------------------------------------------

def _profile(t: dict) -> tuple[bool, int]:
    """(two-way?, lanes per direction)"""
    n = int(t["lanes"][0]) if t.get("lanes", "")[:1].isdigit() else 0
    link = t["highway"].endswith("_link")
    if t.get("oneway") in ("yes", "-1", "true") or t.get("junction") in ("roundabout", "circular") or t["highway"] == "motorway":
        return False, 3 if n >= 3 else 1 if n == 1 or (link and n < 2) else 2
    return True, 2 if n >= 4 else 1


def _segments(nodes, one_way):
    s = list(zip(nodes, nodes[1:]))
    return s if one_way else s + [(b, a) for a, b in s]


def turn_rules(ways: dict, relations) -> dict:
    """OSM restrictions (no_* and only_*, via node or via ways) by arrival (node before, node):
    [(arrival, is_only, inner segments or None, {(node, next node), ...})]. ways: {id: (nodes in driving direction, one-way)}."""
    out = collections.defaultdict(list)
    for r in relations:
        t = r.get("tags", {})
        kind = t.get("restriction:hgv") or t.get("restriction") or ""
        if kind[:3] not in ("no_", "onl") or "hgv" in t.get("except", ""):
            continue

        def refs(role, typ):
            return [m["ref"] for m in r.get("members", []) if m["role"] == role and m["type"] == typ]
        inner, via = None, set(refs("via", "node"))
        if refs("via", "way"):
            if any(w not in ways for w in refs("via", "way")):
                continue
            via = {n for w in refs("via", "way") for n in ways[w][0]}
            inner = {s for w in refs("via", "way") for s in _segments(ways[w][0], False)}
        enter = [(w, a, b) for w in refs("from", "way") if w in ways for a, b in _segments(*ways[w])
                 if b in via and (a, b) not in (inner or ())]
        leave = [(w, a, b) for w in refs("to", "way") if w in ways for a, b in _segments(*ways[w])
                 if a in via and (a, b) not in (inner or ())]
        turn_back = kind.endswith("u_turn")
        for w, u, n in enter:
            to = {(a, b) for x, a, b in leave if (a != n if inner else a == n)
                  and (b == u or not turn_back or x != w or inner) and (b != u or turn_back)}
            if to:
                out[(u, n)].append(((u, n), kind[:3] == "onl", inner, to))
    return out


def _join(roads: list) -> list:
    """A node left with two roads of the same kind is no junction any more."""
    while True:
        at_node = collections.defaultdict(list)
        for i, e in enumerate(roads):
            at_node[e.a].append(i)
            at_node[e.b].append(i)
        used, new = set(), []
        for n, v in at_node.items():
            if len(v) != 2 or v[0] == v[1] or used & set(v):
                continue
            e, f = roads[v[0]], roads[v[1]]
            if e.two_way != f.two_way:
                continue
            if e.two_way:
                e = e if e.b == n else _reversed(e)
                f = f if f.a == n else _reversed(f)
            else:
                if e.b != n:
                    e, f = f, e
                if e.b != n or f.a != n:
                    continue
            if e.a == f.b:
                continue
            m = max((e, f), key=lambda q: q.length)
            new.append(Road(e.a, f.b, e.after_a, f.before_b, np.vstack([e.line, f.line[1:]]), m.two_way, m.lane_count,
                            m.highway, m.name, m.bridge))
            used |= set(v)
        if not new:
            return roads
        roads = [e for i, e in enumerate(roads) if i not in used] + new


def _reversed(e: Road) -> Road:
    return Road(e.b, e.a, e.before_b, e.after_a, e.line[::-1], e.two_way, e.lane_count, e.highway, e.name, e.bridge)


def read_roads(ways, xy: dict, relations=()) -> list[Road]:
    """ways: [(id, nodes, tags)], xy: {node: (x, z)}, relations: restrictions as in Overpass JSON."""
    seg, driven = {}, {}
    for wid, nodes, t in ways:
        if t.get("highway", "").removesuffix("_link") not in CLASSES or t.get("area") == "yes":
            continue
        nodes = list(nodes)[::-1] if t.get("oneway") == "-1" else list(nodes)
        driven[wid] = (nodes, not _profile(t)[0])
        for a, b in zip(nodes, nodes[1:]):
            if a != b:
                seg.setdefault(frozenset((a, b)), (a, b, t))
    near = collections.defaultdict(list)
    for a, b, t in seg.values():
        near[a].append((b, 1, t))
        near[b].append((a, -1, t))

    def two_way(q):
        return _profile(q[2])[0]
    branching = {n for n, v in near.items() if len(v) != 2 or two_way(v[0]) != two_way(v[1])
                 or (not two_way(v[0]) and v[0][1] == v[1][1])}
    roads, seen = [], set()

    def walk(n, m, sign, t):
        chain, parts = [n, m], [(math.dist(xy[n], xy[m]), t)]
        seen.add(frozenset((n, m)))
        while chain[-1] not in branching and chain[-1] != n:
            go = [q for q in near[chain[-1]] if frozenset((chain[-1], q[0])) not in seen]
            if not go:
                break
            seen.add(frozenset((chain[-1], go[0][0])))
            parts.append((math.dist(xy[chain[-1]], xy[go[0][0]]), go[0][2]))
            chain.append(go[0][0])

        def most(f):
            c = collections.Counter()
            for size, q in parts:
                c[f(q)] += size
            return c.most_common(1)[0][0]
        both, count = most(_profile)
        e = Road(chain[0], chain[-1], chain[1], chain[-2], np.array([xy[i] for i in chain], float), both, count,
                 most(lambda q: q["highway"]), most(lambda q: q.get("name", "")),
                 sum(s for s, q in parts if q.get("bridge", "no") != "no") / max(1e-9, sum(s for s, _ in parts)))
        roads.append(_reversed(e) if not both and sign < 0 else e)

    for n in list(branching):
        for m, sign, t in near[n]:
            if frozenset((n, m)) not in seen:
                walk(n, m, sign, t)
    for key, (a, b, t) in seg.items():      # closed rings without a branch
        if key not in seen:
            branching.add(a)
            walk(a, b, 1, t)
    while True:                             # stubs, and short one-way roads that lead nowhere
        deg = collections.Counter(n for e in roads for n in (e.a, e.b))
        keep = [e for e in roads if not (e.length < STUB and min(deg[e.a], deg[e.b]) == 1)]
        flow = collections.defaultdict(set)
        for e in keep:
            flow[e.a] |= {1, -1} if e.two_way else {1}
            flow[e.b] |= {1, -1} if e.two_way else {-1}
        keep = [e for e in keep if e.two_way or e.length >= 70 or min(len(flow[e.a]), len(flow[e.b])) > 1]
        if len(keep) == len(roads):
            break
        roads = keep
    roads = _join(roads)
    rules = turn_rules(driven, relations)
    for e in roads:
        e.rules = rules.get((e.before_b, e.b), []) + (rules.get((e.after_a, e.a), []) if e.two_way else [])
        e.line = open_bends(round_corners(e.line))
    _widths(roads)
    return roads


def _parallels(roads: list, reach: float = 24.0) -> list:
    """Per road, (right, left): distances from its sample points to the axis of a parallel road on that side (99 = none)."""
    pts, dirs, own = [], [], []
    for i, e in enumerate(roads):
        q = _dense(e.line, 4.0)
        d = np.gradient(q, axis=0)
        pts.append(q)
        dirs.append(d / np.maximum(1e-9, np.hypot(*d.T))[:, None])
        own.append(np.full(len(q), i))
    if not pts:
        return []
    p, d, own = np.vstack(pts), np.vstack(dirs), np.concatenate(own)
    gap = np.full((len(p), 2), 99.0)
    pairs = cKDTree(p).query_pairs(reach, output_type="ndarray")
    k, v = np.concatenate([pairs, pairs[:, ::-1]]).T
    w = p[v] - p[k]
    ok = (own[k] != own[v]) & (np.abs((d[v] * d[k]).sum(1)) > .9) & (np.abs((w * d[k]).sum(1)) < 3)
    k, w = k[ok], w[ok]
    side = (w * right_of(d[k])).sum(1)
    for c, s in enumerate((side, -side)):
        np.minimum.at(gap[:, c], k[s > 1.5], s[s > 1.5])
    ends = np.cumsum([len(q) for q in pts])[:-1]
    return np.split(gap, ends)


def _widths(roads: list) -> None:
    """Width from class and lanes, never into a parallel carriageway; sidewalks only where nothing runs beside the road."""
    gaps = _parallels(roads)
    for e, g in zip(roads, gaps):
        room = float(np.percentile(g.min(1), 10))
        w = min((2 if e.two_way else 1) * e.lane_count * 3.3 + 1.0, max(room, 2 * e.lane_count * 1.5))
        if not e.two_way and e.lane_count * 2.7 > w:
            e.lane_count = max(1, int(w // 2.7))
        e.half = max(2.75 if e.two_way else 2.6, round(w / 2 * 8) / 8)
        n, h = e.lane_count, e.half
        if e.two_way:
            e.lanes = [min(2.25, h / 2)] if n == 1 else [.1 + (h - .2) / n * (i + .5) for i in range(n)]
        else:
            e.lanes = [(i - (n - 1) / 2) * min(3.6, (2 * h - .4) / n) for i in range(n)]
    for e, g in zip(roads, gaps):
        for side, name in enumerate(("walk_right", "walk_left")):
            free = g[:, side] - 2 * e.half
            setattr(e, name, SIDEWALK if e.has_kerb and np.mean(free < 26) <= .3
                    and np.percentile(free, 10) >= 2 * (KERB_WIDTH + SIDEWALK) else 0.0)


# ---- 2. where each junction ends -----------------------------------------------------------------------------------------

class Junction:
    """nodes: OSM nodes in it; inner: roads between them; arms: [(road, +1 = leaves at a, -1 = arrives at b)]."""

    def __init__(self):
        self.nodes, self.inner, self.arms = set(), [], []
        self.cuts, self.lines, self.asphalt = [], [], None

    def __repr__(self):
        return f"Junction({sorted(self.nodes)}, {len(self.arms)} arms)"


def _strip(p, half: float):
    # 4 mm: a point per metre on a straight road would become a triangle each
    return LineString(p).simplify(.004).buffer(half, cap_style="flat", join_style="round")


def _parts(g):
    return getattr(g, "geoms", [g])


def _biggest(g):
    return g if g.geom_type == "Polygon" else max(g.geoms, key=lambda q: q.area)


def _shape(j: Junction, roads: list, radius: float, reach: float):
    """Asphalt with corners of this radius, and per arm the distance at which its cross section stands alone."""
    lines = []
    for k, sent in j.arms:
        e = roads[k]
        q = e.line if sent > 0 else e.line[::-1]
        lines.append(piece(q, 0, min(reach, length(q) / 2 - .5 if e.a == e.b else length(q))))
    inner = [roads[k] for k in j.inner]
    if inner and not any(roads[k].two_way for k, _ in j.arms):
        radius = min(radius, 1.5)           # a U-turn link between two carriageways: a wide corner would eat the median
    # corners are rounded only near the nodes, otherwise narrow medians would fill up
    around = max(roads[k].half for k, _ in j.arms) + radius + 3
    core = unary_union([Point(q[0]).buffer(around) for q in lines] + [LineString(e.line).buffer(around) for e in inner])
    strips = [_strip(q, roads[k].half) for q, (k, _) in zip(lines, j.arms)]
    inside = [_strip(e.line, e.half) for e in inner]
    caps = [Point(q[0]).buffer(min(roads[k].half for k, _ in j.arms)) for q in lines]
    caps += [Point(e.line[z]).buffer(e.half) for e in inner for z in (0, -1)]
    u = unary_union(strips + inside + caps)
    islands = [Polygon(h).buffer(-.8).buffer(.8) for g in _parts(u) for h in g.interiors]
    islands = [h for h in islands if h.area > 14]
    fill = u.buffer(radius, quad_segs=6).buffer(-radius, quad_segs=6).difference(u).buffer(-.02, quad_segs=2).buffer(.03, quad_segs=2)
    corners = []
    near = core.buffer(8.0)
    for g in _parts(fill):
        if g.is_empty or not g.intersects(core):
            continue
        d = g.intersection(core)            # a corner enters whole, a long gap between two roads is cut off
        corners.append(g if g.within(near) and d.area > .4 * g.area else d)
    u = u.union(unary_union(corners)).buffer(.02, quad_segs=2).buffer(-.02, quad_segs=2).simplify(.004)
    if islands:
        u = u.difference(unary_union(islands))
    u = _biggest(u.buffer(-.01, quad_segs=2).buffer(.01, quad_segs=2).simplify(.002))

    cuts = []
    for i, (q, (k, sent)) in enumerate(zip(lines, j.arms)):
        e = roads[k]
        right, left = (e.walk_right, e.walk_left) if sent > 0 else (e.walk_left, e.walk_right)
        others = unary_union(strips[:i] + strips[i + 1:] + inside)
        t = np.arange(1.0, length(q), 1.0)
        good = np.zeros(len(t), bool)
        if len(t):
            s = _along(q)

            def f(v):
                return np.column_stack([np.interp(v, s, q[:, 0]), np.interp(v, s, q[:, 1])])
            d = f(np.minimum(s[-1], t + 1)) - f(np.maximum(0, t - 1))
            n = right_of(d / np.maximum(1e-9, np.hypot(*d.T))[:, None])
            sec = shapely.linestrings(np.stack([f(t) - n * (e.half + 1.5 + left), f(t) + n * (e.half + 1.5 + right)], 1))
            good = (np.abs(shapely.length(shapely.intersection(u, sec)) - 2 * e.half) < .12) \
                & (shapely.length(shapely.intersection(others, sec)) < .12)
        # first cut that stays clear for 4 m
        first = next((i for i in range(len(t)) if good[i:i + 5].all()), None)
        cuts.append((t[first] if first is not None else length(q)) + .5)
    return cuts, u, lines


def _measure(j: Junction, roads: list) -> None:
    for radius in CORNER_RADII:
        j.cuts, j.asphalt, j.lines = _shape(j, roads, radius, 70.0)
        if all(t < roads[k].length / 2 - 2 for t, (k, _) in zip(j.cuts, j.arms)):
            break
    for reach, at_least in ((110.0, 76.0), (200.0, 230.0)):       # carriageways that run side by side for long
        before = 70.0 if reach == 110.0 else 110.0
        if any(t > before and roads[k].length > at_least for t, (k, _) in zip(j.cuts, j.arms)):
            j.cuts, j.asphalt, j.lines = _shape(j, roads, radius, reach)


def find_junctions(roads: list) -> list[Junction]:
    """Group nodes until every road between two junctions keeps at least MIN_ROAD. May shorten self-loops in ``roads``."""
    owner = {n: n for e in roads for n in (e.a, e.b)}

    def root(n):
        while owner[n] != n:
            n = owner[n]
        return n

    def make(which, js):
        for r in which:
            js[r] = Junction()
        for n in owner:
            if root(n) in which:
                js[root(n)].nodes.add(n)
        for k, e in enumerate(roads):
            a, b = root(e.a), root(e.b)
            if a == b and e.a != e.b and (e.length < 60 or e.swallowed):
                if a in which:
                    js[a].inner.append(k)
                continue
            if a in which:
                js[a].arms.append((k, 1))
            if b in which:
                js[b].arms.append((k, -1))
        for r in which:
            j = js[r]
            if len(j.arms) < 2:
                continue
            if not any(roads[k].two_way for k, _ in j.arms) and len({s for _, s in j.arms}) == 1:
                j.arms = j.arms[:1]         # one-way roads that only arrive (or only leave)
                continue
            _measure(j, roads)

    js: dict = {}
    make({root(n) for n in owner}, js)
    for _ in range(12):
        cut = {arm: t for j in js.values() if len(j.arms) > 1 for t, arm in zip(j.cuts, j.arms)}
        changed = set()
        for k, e in enumerate(roads):
            if (k, 1) not in cut or (k, -1) not in cut or cut[(k, 1)] + cut[(k, -1)] <= e.length - MIN_ROAD:
                continue
            a, b = root(e.a), root(e.b)
            if e.a == e.b:                  # a loop too narrow for both directions: a dead end drawn twice
                e.line = piece(e.line, 0, e.length / 2)
                e.b = min(owner) - 1 if min(owner) < 0 else -1
                owner[e.b] = e.b
                changed |= {a, e.b}
                continue
            if a == b:
                e.swallowed = True
            else:
                owner[b] = a
            changed.add(a)
        if not changed:
            break
        for r in [r for r in js if root(r) != r]:
            del js[r]
        make({root(n) for n in changed}, js)
    return [j for j in js.values() if len(j.arms) > 1]


# ---- 3. prefab -----------------------------------------------------------------------------------------------------------

class Mesh:
    """Per material: vertices (x, y, z, u, v, alpha, nx, ny, nz) and triangles, facing up."""

    def __init__(self):
        self.v, self.t = collections.defaultdict(list), collections.defaultdict(list)

    def add(self, mat, vs, ts):
        o = len(self.v[mat])
        self.v[mat] += [tuple(map(float, q)) for q in vs]
        for a, b, c in ts:
            (px, py, pz), (qx, qy, qz), (rx, ry, rz) = vs[a][:3], vs[b][:3], vs[c][:3]     # np.cross is slow for single triangles
            ux, uy, uz, vx, vy, vz = qx - px, qy - py, qz - pz, rx - px, ry - py, rz - pz
            x, y, z = uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx
            if x * x + y * y + z * z > 1e-14:
                down = x * vs[a][6] + y * vs[a][7] + z * vs[a][8] < 0
                self.t[mat].append((o + a, o + b, o + c) if down else (o + a, o + c, o + b))

    def area(self, mat, poly, y, uv):
        for g in _parts(poly):
            if g.geom_type != "Polygon" or g.area < .01:
                continue
            tri = shapely.get_coordinates(shapely.constrained_delaunay_triangles(g)).reshape(-1, 4, 2)[:, :3].reshape(-1, 2)
            self.add(mat, [(x, y, z, *uv(x, z), 255, 0, 1, 0) for x, z in tri], [(i, i + 1, i + 2) for i in range(0, len(tri), 3)])

    def ribbon(self, mat, a, ya, ua, b, yb, ub, normals, alpha=(255, 255)):
        s = _along(a) / 2.0
        vs = []
        for p, q, v, n, y0, y1 in zip(a, b, s, normals, np.broadcast_to(ya, len(a)), np.broadcast_to(yb, len(a))):
            vs += [(p[0], y0, p[1], ua, v, alpha[0], *n), (q[0], y1, q[1], ub, v, alpha[1], *n)]
        self.add(mat, vs, [t for k in range(0, 2 * len(a) - 2, 2) for t in ((k, k + 1, k + 2), (k + 1, k + 3, k + 2))])

    def keep_clear(self, ground):
        """No kerb or sidewalk on top of asphalt: cut raised triangles at ``ground``."""
        ground = ground.buffer(-.02, quad_segs=2)
        shapely.prepare(ground)
        for mat in ("kerb", "sidewalk"):
            vs, out = self.v[mat], []
            if not self.t[mat]:
                continue
            corners = np.array(vs)[np.array(self.t[mat])]
            touches = shapely.intersects(ground, shapely.polygons(corners[:, :, [0, 2]]))
            for t, p, hit in zip(self.t[mat], corners, touches):
                if not hit:
                    out.append(t)
                    continue
                flat = p[:, [0, 2]]
                g = Polygon(flat)
                if p[:, 1].max() < .05:
                    out.append(t)
                    continue
                if g.area < 1e-4:           # upright face of the kerb
                    line = LineString(flat)
                    if not line.length or line.intersection(ground).length <= .08 * line.length:
                        out.append(t)
                    continue
                if g.intersection(ground).area < 1e-3:
                    out.append(t)
                    continue
                for q in _parts(g.difference(ground)):
                    if q.geom_type != "Polygon" or q.area < .005:
                        continue
                    for h in shapely.constrained_delaunay_triangles(q).geoms:
                        o = len(vs)
                        for x, z in list(h.exterior.coords)[:3]:
                            w = np.linalg.solve(np.column_stack([flat, np.ones(3)]).T, [x, z, 1])
                            vs.append(tuple(float(c) for c in w @ p))
                        a, b, c = (np.array(vs[o + i][:3]) for i in range(3))
                        out.append((o, o + 1, o + 2) if np.cross(b - a, c - a) @ p[0, 6:9] < 0 else (o, o + 2, o + 1))
            self.t[mat] = out

    def slits(self, width=.08) -> list:
        """Gaps inside the prefab narrower than 2 x width."""
        g = [shapely.polygons(np.array(self.v[m])[:, [0, 2]][np.array(self.t[m])]) for m in self.t if self.t[m]]
        if not g:
            return []
        g = np.concatenate(g)
        u = shapely.union_all(g[shapely.area(g) > 1e-7], grid_size=1e-4)
        f = u.buffer(width, join_style="mitre").buffer(-width, join_style="mitre").difference(u)
        return [q for q in shapely.get_parts(f) if q.area > 3e-4 and q.boundary.intersection(u.buffer(.002)).length > .9 * q.length]


def _normals(p):
    d = np.diff(p, axis=0)
    d /= np.maximum(1e-9, np.hypot(*d.T))[:, None]
    m = np.vstack([d[:1], (d[1:] + d[:-1]) / 2, d[-1:]])
    return right_of(m / np.maximum(1e-9, np.hypot(*m.T))[:, None])


def _split(p, step):
    return np.vstack([a + (b - a) * np.linspace(0, 1, max(1, math.ceil(math.dist(a, b) / step - 1e-6)), endpoint=False)[:, None]
                      for a, b in zip(p, p[1:])] + [p[-1:]])


def _clean_outline(x, corner: dict, mouths: int, holes):
    """One outline for asphalt and kerb: straight mouths, no points closer than 5 cm, one at least every KERB_STEP."""
    n, fixed = len(x), set(corner.values())
    keep = np.ones(n, bool)
    for i in range(mouths):
        a, b = corner[(i, 1)], corner[(i, -1)]
        chord = LineString([x[a], x[b]])
        for u, v in ((a, b), (b, a)):
            m = [(u + k) % n for k in range(1, (v - u) % n)]
            if m and not fixed & set(m) and max(chord.distance(Point(x[k])) for k in m) < .3:
                keep[m] = False
    k = [i for i in range(n) if keep[i]]
    start = next(i for i, v in enumerate(k) if v in fixed)
    out = []
    for i in k[start:] + k[:start]:
        while out and math.dist(x[i], x[out[-1]]) <= .05 and i in fixed and out[-1] not in fixed:
            out.pop()
        if i in fixed or math.dist(x[i], x[out[-1]]) > .05:
            out.append(i)
    while len(out) > 3 and out[-1] not in fixed and math.dist(x[out[-1]], x[out[0]]) <= .05:
        out.pop()
    y = x[out]
    if len(out) < 3 or Polygon(y, holes).buffer(0).geom_type != "Polygon":
        return x, corner
    index = {v: q for q, v in enumerate(out)}
    mouth = {frozenset((index[corner[(i, 1)]], index[corner[(i, -1)]])) for i in range(mouths)}
    z, new = [], {}
    for i in range(len(y)):
        k = (i + 1) % len(y)
        new[i] = len(z)
        parts = 1 if frozenset((i, k)) in mouth else max(1, math.ceil(math.dist(y[i], y[k]) / KERB_STEP))
        z += list(y[i] + (y[k] - y[i]) * np.linspace(0, 1, parts, endpoint=False)[:, None])
    return np.array(z), {q: new[index[v]] for q, v in corner.items()}


def build(j: Junction, roads: list, around=()) -> dict | None:
    """The prefab of a junction, or None if its outline does not close. ``around``: asphalt of other roads at the same level
    nearby (see ``neighbours``); kerbs give way to it."""
    from .junction_lanes import connect
    origin = np.mean([at(q, min(t, length(q)))[0] for q, t in zip(j.lines, j.cuts)], axis=0)
    u, mouths, rest = j.asphalt, [], {}
    for q, t, (k, sent) in zip(j.lines, j.cuts, j.arms):
        p, d = at(q, min(t, length(q)))
        mouths.append((p, d, roads[k].half, k, sent))
        r = LineString(piece(q, min(t, length(q) - .1), length(q)))
        u = u.difference(r.buffer(roads[k].half + 1.5, cap_style="flat"))
        rest[k] = r.buffer(roads[k].half, cap_style="flat")

    def quad(m, back):
        p, d, h, *_ = m
        n = right_of(d) * h
        return Polygon([p + n, p - n, p - n - d * back, p + n - d * back])

    def reached(g):                         # mouths connected to the same asphalt
        return max(sum(q.distance(Point(m[0])) < .16 for m in mouths) for q in _parts(g))
    others, taken = [], []
    protect = unary_union([quad(m, 2) for m in mouths]).buffer(.02)
    whole = reached(u)
    for g in around:
        if g.distance(u) > 1.6:
            others.append(g)
            continue
        for grow in (1.52, .05):            # first with room for a kerb; a road that would split the junction passes above or below
            b = g.buffer(grow, quad_segs=4)
            if reached(u.difference(unary_union(taken + [b]).difference(protect)).buffer(-.05, quad_segs=2)) >= whole:
                others.append(g)
                taken.append(b)
                break
    if taken:
        u = u.difference(unary_union(taken).difference(protect)).buffer(-.05, quad_segs=2).buffer(.05, join_style="mitre").simplify(.002)
    u = unary_union([u, *(quad(m, .6) for m in mouths)]).buffer(.01, join_style="mitre").buffer(-.01, join_style="mitre")
    if u.geom_type != "Polygon":
        u = max(u.geoms, key=lambda g: sum(g.distance(Point(m[0])) < .1 for m in mouths) * 1e6 + g.area)

    # the exact corners of every mouth become points of the outline
    x = np.array(u.exterior.coords)[:-1]
    if not u.exterior.is_ccw:
        x = x[::-1]
    corner = {}
    for i, (p, d, h, *_) in enumerate(mouths):
        for side in (1, -1):
            q = p + side * h * right_of(d)
            n = int(np.argmin(np.hypot(*(x - q).T)))
            if math.dist(x[n], q) >= .3:
                return None
            x[n] = q
            corner[(i, side)] = n
    holes = [h.coords for h in u.interiors]
    x, corner = _clean_outline(x, corner, len(mouths), holes)
    u = Polygon(x, holes).buffer(0)
    if u.geom_type != "Polygon":
        return None

    def local(g):
        return shapely.affinity.translate(g, *-origin)
    mesh = Mesh()
    mesh.area("asphalt", local(u), 0.0, lambda a, b: (a / 12, b / 12))
    outline, blocked = Polygon(x), unary_union([u.buffer(-.03, quad_segs=2), *others, *(g.buffer(-.03, quad_segs=2) for g in rest.values())])
    shapely.prepare(blocked)

    def edge(p, first, last, walk, kerb, ends):
        """Kerb and sidewalk (or a soft shoulder) along the outline, only as wide as there is room. -> outer line, its height"""
        p = p - origin
        p = _split(p[np.r_[True, np.hypot(*np.diff(p, axis=0).T) > .05]], KERB_STEP)
        n = -_normals(p)
        mid = len(p) // 2
        if outline.contains(Point(p[mid] + origin + n[mid] * .3)):
            n = -n
        n[0], n[-1] = first, last
        up = [(0, 1, 0)] * len(p)
        if not kerb:
            mesh.ribbon("shoulder", p, 0, .944, p + n, 0, 1.0, up, (255, 0))
            return p + n, np.zeros(len(p))
        rays = shapely.linestrings(np.stack([p + origin + n * .06, p + origin + n * (1.2 + walk)], 1))
        room = np.full(len(p), 99.0)
        hit = np.flatnonzero(shapely.intersects(blocked, rays))
        room[hit] = shapely.distance(shapely.intersection(blocked, rays[hit]), shapely.points(p[hit] + origin))
        room = np.minimum.reduce([room, np.r_[room[1:], room[-1]], np.r_[room[0], room[:-1]]])
        kw = np.clip((room - .05) / 1.0, .1, 1)[:, None]
        sw = np.where(room > 1.1 + walk, walk, np.clip(room - 1.15, 0, walk))[:, None]
        face = [(-a, 0, -b) for a, b in n]
        tip = Polygon(p) if len(p) > 3 else None
        if tip is not None and math.dist(p[0], p[-1]) < 2 * (1 + walk) + .5 and tip.is_valid \
                and tip.intersection(local(u)).area < .1 * tip.area:       # nose of a median: filled as one island
            mesh.ribbon("kerb", p, 0, .453, p, KERB, .656, face)
            mesh.area("kerb", tip, KERB, lambda a, b: (.8, b / 2))
            return np.array([p[0], p[-1]]), np.full(2, KERB)
        s = _along(p)
        for c, dist in zip(ends, (s, s[-1] - s)):       # at each mouth the sidewalk has the width of the road's
            if c is not None:
                sw = np.minimum(sw, (c + (walk - c) * np.clip(dist / 3.0, 0, 1))[:, None])
        a, b, c = p + n * .5 * kw, p + n * kw, p + n * (kw + sw)
        mesh.ribbon("kerb", p, 0, 0, a, 0, .453, up)
        mesh.ribbon("kerb", a, 0, .453, a, KERB, .656, face)
        mesh.ribbon("kerb", a, KERB, .656, b, KERB, 1.0, up)
        if not walk:
            return b, np.full(len(p), KERB)
        vs = [(q[0], KERB, q[1], q[0] * .22, q[1] * .22, 255, 0, 1, 0) for v, w in zip(b, c) for q in (v, w)]
        mesh.add("sidewalk", vs, [t for i in range(0, 2 * len(b) - 2, 2) for t in ((i, i + 1, i + 2), (i + 1, i + 3, i + 2))])
        return c, np.full(len(p), KERB)

    def walk_of(i, side):
        e = roads[mouths[i][3]]
        return (e.walk_right if side * mouths[i][4] > 0 else e.walk_left) if e.has_kerb else 0.0
    beside, by_point = {}, {v: q for q, v in corner.items()}
    for key, start in corner.items():       # from the corner of one mouth to the next mouth
        i, side = key
        seq = [start, (start + 1) % len(x)]
        while seq[-1] not in by_point:
            seq.append((seq[-1] + 1) % len(x))
        to = by_point[seq[-1]]
        if to == key or to == (i, -side) and (len(seq) == 2 or len(mouths) > 1 and
                                              max(LineString(x[[seq[0], seq[-1]]]).distance(Point(x[q])) for q in seq) < .3):
            continue                        # the mouth itself
        kerb = [roads[mouths[q][3]].has_kerb for q in (i, to[0])]
        walks = [walk_of(*q) for q in (key, to)]
        line, y = edge(x[seq], right_of(mouths[i][1]) * side, right_of(mouths[to[0]][1]) * to[1], max(walks), any(kerb),
                       [w if k else None for w, k in zip(walks, kerb)])
        beside[key], beside[to] = (line, y), (line[::-1], y[::-1])
    for h in u.interiors:                   # islands
        g = Polygon(h)
        inner = g.buffer(-1.0)
        if inner.is_empty:
            mesh.area("asphalt", local(g), 0.0, lambda a, b: (a / 12, b / 12))
            continue
        top, inner = _biggest(g.buffer(-.5)), _biggest(inner)
        mesh.area("kerb", local(g.difference(top)), 0.0, lambda a, b: (.2, b / 2))
        mesh.area("kerb", local(top.difference(inner)), KERB, lambda a, b: (.8, b / 2))
        mesh.area("sidewalk", local(inner), KERB, lambda a, b: (a * .22, b * .22))
        q = np.array(top.exterior.coords) - origin
        mesh.ribbon("kerb", q, 0, .453, q, KERB, .656, [(a, 0, b) for a, b in _normals(q) * (1 if top.exterior.is_ccw else -1)])
    mesh.keep_clear(local(unary_union([u, *(g.buffer(.03, quad_segs=2) for g in others), *rest.values()])))
    for g in mesh.slits():
        mesh.area("kerb", g, KERB, lambda a, b: (.8, b / 2))

    # Nodes go round the junction. The game takes six; the smaller roads beyond that touch the asphalt without traffic.
    mid = np.array(u.centroid.coords[0])
    order = sorted(range(len(mouths)), key=lambda i: math.atan2(*(mouths[i][0] - mid)[::-1]))
    if len(order) > MAX_NODES:
        rank = sorted(order, key=lambda i: (-roads[mouths[i][3]].weight, -mouths[i][2]))
        for sent in (1, -1):                # at least one way in and one way out
            def usable(i):
                return roads[mouths[i][3]].two_way or mouths[i][4] == sent
            if not any(usable(i) for i in rank[:MAX_NODES]):
                first = next((i for i in rank if usable(i)), None)
                rank = rank if first is None else [first] + [i for i in rank if i != first]
        order = [i for i in order if i in rank[:MAX_NODES]]
    nodes = []
    for i in order:
        p, d, h, k, sent = mouths[i]
        line, y = beside.get((i, -1), ((), ()))         # terrain starts here, on the right of who drives in
        nodes.append({"position": (p - origin).tolist(), "direction": (-d).tolist(), "road": k, "at_start": sent > 0,
                      "terrain": [[float(a), float(v), float(b)] for (a, b), v in zip(line, y)]})
    return {"origin": origin.tolist(), "asphalt": u, "nodes": nodes,
            "meshes": {m: {"vertices": np.round(np.array(mesh.v[m]), 4).tolist(), "triangles": [list(t) for t in mesh.t[m]]}
                       for m in mesh.v if mesh.t[m]},
            **connect(j, roads, [mouths[i] for i in order], origin)}


class Neighbours:
    """Asphalt of the roads that are not part of a junction but run beside it at the same level."""

    def __init__(self, roads: list):
        self.roads, self.strips = roads, [_strip(e.line, e.half) for e in roads]
        self.tree = shapely.STRtree(self.strips)

    def of(self, j: Junction) -> list:
        own = {k for k, _ in j.arms} | set(j.inner)
        high = sum(self.roads[k].bridge > .5 for k in own) > len(own) / 2
        box = shapely.box(*(np.array(j.asphalt.bounds) + [-15, -15, 15, 15]))
        return [shapely.intersection(self.strips[i], box).simplify(.005) for i in
                self.tree.query(j.asphalt.buffer(8), predicate="intersects")
                if i not in own and (self.roads[i].bridge > .5) == high]
