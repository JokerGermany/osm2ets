# SPDX-License-Identifier: GPL-3.0-or-later
"""Aus den gebauten Straßen das Netz fürs Spiel: ``junctions[]`` (Kreuzungen als eigene Prefabs) und die Straßen dazwischen.

Jede Straße endet an den Mündungen ihrer Kreuzungen (``start``, ``end``: {"junction", "node"}) oder geht ohne Kreuzung in eine andere über
({"road"}). Ein Prefab hängt im Spiel an seinem Ursprungsknoten, und dort muss eine Straße enden: Straßen in beiden Richtungen werden so
gedreht, dass jede Kreuzung eine bekommt (``_origins``).
"""
from __future__ import annotations

import collections
import logging

import numpy as np
import shapely
from shapely.errors import GEOSException
from shapely.geometry import Polygon
from shapely.ops import unary_union

from . import walks
from .junction_lanes import Traffic
from .junction_map import map_points
from .junction_shape import LIFT, Shape
from .junctions import MIN_ROAD, Edge, Junction, _edges, _links, find_junctions, parts
from .road_types import MIRROR, NEAREST, TYPES
from .signals import bars, poles

log = logging.getLogger(__name__)

SAME_LEVEL = 2.5         # höher oder tiefer liegende Straßen stören das Bankett nicht (m)
DIGITS = "0123456789abcdefghijklmnopqrstuvwxyz"


def connect_streets(streets: list, rules: dict) -> tuple[list, list]:
    """Kreuzungen und die Straßen dazwischen, beide fürs Zwischenformat; die Kreuzungen dazu mit ``area`` (Fläche samt Bankett)."""
    edges, bends = _edges(streets, rules)
    links = _links(edges, bends)
    made = []
    for j in find_junctions(edges, links):
        if not j.arms:
            continue
        try:
            shape = Shape(j, edges)
            made.append((j, shape, Traffic(shape)))
        except (ValueError, IndexError, GEOSException) as ex:       # geht nicht auf: Die Straßen enden dort, ohne Prefab
            log.warning("Kreuzung %s: %s", sorted(j.nodes)[-1], ex)
            made.append((j, None, None))
    arms = {}                                    # (Kante, Ende) -> (Kreuzung, Knoten, Länge des Arms)
    junctions = []
    for j, shape, traffic in made:
        number = len(junctions) if shape else None
        nodes = {m.arm: z for z, m in enumerate(traffic.nodes)} if shape else {}
        for i, (arm, cut) in enumerate(zip(j.arms, j.cuts)):
            arms[arm] = (number, nodes.get(i), min(cut, edges[arm[0]].length))
        if shape:
            junctions.append((j, shape, traffic))
    inner = {k for j, *_ in made for k in j.inner}
    pieces, direct = _pieces(edges, arms, inner)
    _link(pieces, links, {n for j, *_ in made for n in j.nodes})
    origins = _origins(pieces, direct, junctions)
    around = _Around(streets)
    names: set = set()
    out = [_junction(j, s, t, pieces, direct, number, origins.get(number), around, names) for number, (j, s, t) in enumerate(junctions)]
    return [p.entry() for p in pieces] + _ghosts([j for j, *_ in junctions], edges), out


def _ghosts(junctions: list, edges: list) -> list:
    """Hilfslinien für Brücken und Tunnel, deren Fahrbahn aus Prefabs besteht (spans.py)."""
    reach: dict = {}
    for j in junctions:
        if j.span:
            street, z, kind = j.span
            key = id(street), z
            for (k, s), cut in zip(j.arms, j.cuts):
                at = edges[k].s0 if s > 0 else edges[k].s1
                _, _, a, b = reach.get(key, (street, kind, at, at))
                reach[key] = street, kind, min(a, at, at + s * cut), max(b, at, at + s * cut)
    res = []
    for street, kind, a, b in reach.values():
        r = street.entry(a, b)
        size = float(np.hypot(*np.diff(np.array(r["line"])[:, [0, 2]], axis=0).T).sum())
        ends = street.at(np.array([a, min(b, street.total - 1e-6)]))[1]
        r["start"], r["end"] = ({"direction": [round(float(v), 5) for v in d / np.linalg.norm(d)]} for d in ends)
        at = np.linspace(a, b, max(2, int(b - a)))
        beside = [walks.WIDTH * bool(walks.along(street, at, np.full(len(at), right)).any()) for right in (False, True)]
        r["half"] += max(beside)
        r.update(ghost=True, beside=beside, points=[], bridges=[[0.0, round(size, 2)]] if kind == "bridge" else [], tunnels=[street._tunnel(a, 0.0, round(size, 2))] if kind == "tunnel" else [])
        res.append(r)
    return res


# ---- Straßen zwischen den Kreuzungen ---------------------------------------------------------------------------------------

class Piece:
    """Straße zwischen zwei Kreuzungen (oder freien Enden), in Fahrtrichtung."""

    def __init__(self, edge: Edge, s0: float, s1: float, start, end):
        self.edge, self.s0, self.s1 = edge, s0, s1
        self.start, self.end = start, end        # (Kreuzung, Knoten) oder None
        self.before = self.after = None          # Straßen, in die sie ohne Kreuzung übergeht
        self.flipped = False
        self.number = -1
        self.dirs: list = [None, None]
        self.fix: dict = {}
        self.touches = (False, False)            # endet an der Fläche einer Kreuzung ohne Knoten (am Anfang der Kante, an ihrem Ende)

    def flip(self) -> None:
        self.flipped = not self.flipped
        self.start, self.end = self.end, self.start
        self.before, self.after = self.after, self.before

    def tangent(self, at_end: bool) -> np.ndarray:
        """Richtung der Fahrt am Anfang oder Ende [x, y, z], Länge 1."""
        s = self.s1 if at_end != self.flipped else self.s0
        d = self.edge.street.at(s)[1][0] * (-1 if self.flipped else 1)
        return d / np.linalg.norm(d)

    def entry(self) -> dict:
        r = self.edge.street.entry(self.s0, self.s1)
        r["type"] = r["type"] if TYPES[r["type"]].template else NEAREST[r["type"]]
        if self.flipped:
            length = self.s1 - self.s0
            r["type"] = MIRROR.get(r["type"], r["type"])
            r["line"], r["points"] = r["line"][::-1], r["points"][::-1]
            r["bridges"] = [[round(length - b, 2), round(length - a, 2)] for a, b in reversed(r["bridges"])]
            r["tunnels"] = [{**t, "from": round(length - t["to"], 2), "to": round(length - t["from"], 2)} for t in reversed(r["tunnels"])]
        for k, p in self.fix.items():
            r["line"][k] = p
        for key, node, other, end in (("start", self.start, self.before, False), ("end", self.end, self.after, True)):
            r[key] = {"junction": node[0], "node": node[1]} if node else {"road": other.number} if other else None
            if r[key] is None and self.touches[end != self.flipped]:
                r[key] = {}                      # kein Knoten, aber auch kein freies Ende
            d = self.tangent(end) if node or r[key] == {} else self.dirs[end]
            if d is not None:
                r[key]["direction"] = [round(float(v), 5) for v in d]
        return r


def _pieces(edges: list, arms: dict, inner: set) -> tuple[list, dict]:
    """Straßen von Mündung zu Mündung; wo nichts dazwischen bleibt, hängen zwei Kreuzungen direkt aneinander ((Kreuzung, Knoten) -> ebenso)."""
    pieces, direct = [], {}
    for k, e in enumerate(edges):
        if k in inner:
            continue
        ja, na, ca = arms.get((k, 1), (None, None, 0.0))
        jb, nb, cb = arms.get((k, -1), (None, None, 0.0))
        start = (ja, na) if na is not None else None
        end = (jb, nb) if nb is not None else None
        if e.length - ca - cb < 0.05:
            if start and end:
                direct[start], direct[end] = end, start
            continue
        if not (k, 1) in arms and not (k, -1) in arms and e.length < MIN_ROAD:
            continue
        p = Piece(e, e.s0 + ca, e.s1 - cb, start, end)
        p.nodes = {e.a: 0, e.b: 1}
        p.ends = ((k, 1) not in arms, (k, -1) not in arms)       # frei für einen glatten Übergang?
        p.touches = tuple((k, s) in arms and arms[k, s][0] is not None and n is None for s, n in ((1, na), (-1, nb)))
        p.number = len(pieces)
        pieces.append(p)
    return pieces, direct


def _link(pieces: list, links: dict, taken: set) -> None:
    """Glatte Übergänge zwischen zwei Straßen: beide teilen sich Punkt und Richtung."""
    at = collections.defaultdict(list)
    for p in pieces:
        if p.ends[0]:
            at[p.edge.a].append((p, 0))
        if p.ends[1]:
            at[p.edge.b].append((p, 1))
    for n in links:
        if n in taken or len(at[n]) != 2 or at[n][0][0] is at[n][1][0]:
            continue
        (p, i), (q, k) = at[n]
        for a, b, side in ((p, q, i), (q, p, k)):
            if side:
                a.after = b
            else:
                a.before = b


def _chain(p: Piece) -> list:
    """Alle Straßen, die ohne Kreuzung aneinander hängen: [(Straße, gegen die Kette gerichtet)], in Reihenfolge."""
    def walk(q, came, forward):
        res = []
        while q is not None and q is not p:
            against = (q.before is not came) if forward else (q.after is not came)
            res.append((q, against))
            came, q = q, (q.before if against else q.after) if forward else (q.after if against else q.before)
        return res, q is p
    after, ring = walk(p.after, p, True)
    if ring:
        return [(p, False), *after]
    before, _ = walk(p.before, p, False)
    return [*reversed(before), (p, False), *after]


def _origins(pieces: list, direct: dict, junctions: list) -> dict:
    """Je Kreuzung der Knoten, an dem eine Straße endet (oder eine andere Kreuzung direkt anschließt); dreht dafür Straßen um."""
    wires, seen = [], set()                      # (Ende an Kreuzung, darf dort enden?) je Kette
    for p in pieces:
        if id(p) in seen:
            continue
        chain = _chain(p)
        seen |= {id(q) for q, _ in chain}
        ways = {against for q, against in chain if q.edge.oneway}
        if len(ways) > 1:                        # Einbahnstraßen gegeneinander: Diese hier endet allein, die übrigen kommen noch dran
            for q in (p.before, p.after):
                if q is not None:
                    q.before, q.after = (None if q.before is p else q.before), (None if q.after is p else q.after)
            p.before = p.after = None
            seen -= {id(q) for q, _ in chain} - {id(p)}
            chain, ways = [(p, False)], {False} if p.edge.oneway else set()
        if ways == {True}:
            chain = [(q, not against) for q, against in reversed(chain)]
        for q, against in chain:
            if against:
                q.flip()
        wires.append(([q for q, _ in chain], bool(ways)))
    options = collections.defaultdict(list)      # Kreuzung -> [(Verbindung, Knoten)]
    for w, (chain, fixed) in enumerate(wires):
        if chain[-1].end:
            options[chain[-1].end[0]].append((w, chain[-1].end[1]))
        if chain[0].start and not fixed:
            options[chain[0].start[0]].append((w, chain[0].start[1]))
    for a, b in direct.items():
        options[a[0]].append((("direct", *sorted((a, b))), a[1]))
    for j, (junction, _, traffic) in enumerate(junctions):       # am freien Ende einer Straße aus Prefabs schließt nichts an
        options[j] += [(("free", j, z), z) for z, m in enumerate(traffic.nodes) if m.arm in junction.open]
    used: dict = {}                              # Verbindung -> (Kreuzung, Knoten)

    def place(j, tried) -> bool:
        for w, node in options[j]:
            if w in tried:
                continue
            tried.add(w)
            if w not in used or place(used[w][0], tried):
                used[w] = (j, node)
                return True
        return False
    res = {}
    for j in sorted(range(len(junctions)), key=lambda j: len(options[j])):
        if not place(j, set()):                  # nur Einbahnstraßen, die hier beginnen: Eine davon hängt nicht am Prefab
            p = next((p for p in pieces if p.start and p.start[0] == j), None)
            log.warning("Kreuzung %s: keine Straße kann an ihr enden", sorted(junctions[j][0].nodes)[-1])
            res[j] = p.start[1] if p else 0
            if p:
                p.start = None
    for w, (j, node) in used.items():
        res[j] = node
        if isinstance(w, tuple):
            continue
        chain, _ = wires[w]
        if chain[-1].end != (j, node):
            for q in chain:
                q.flip()
    for p in pieces:                             # an glatten Übergängen gemeinsame Richtung und genau derselbe Punkt
        if p.after is not None:
            q = p.after
            d = p.tangent(True) + q.tangent(False)
            p.dirs[1] = q.dirs[0] = d / np.linalg.norm(d)
            x = p.edge.street.at(p.s0 if p.flipped else p.s1)[0][0]
            p.fix[-1] = q.fix[0] = [round(float(v), 3) for v in x]
    return res


# ---- Kreuzungen fürs Zwischenformat ---------------------------------------------------------------------------------------

class _Around:
    """Andere Straßen auf gleicher Höhe neben einer Kreuzung."""

    def __init__(self, streets: list):
        from .junctions import band
        self.streets = streets
        self.strips = [band(np.column_stack([s.x[:, 0], s.y, s.x[:, 1]]), np.column_stack([s.dir[:, 0], s.y * 0, s.dir[:, 1]]),
                            s.left - s.road["rim"], s.right - s.road["rim"]) for s in streets]
        self.tree = shapely.STRtree(self.strips)

    def of(self, shape: Shape) -> list:
        own = {id(b.edge.street) for b in shape.bands}
        level = float(np.mean([m.p[1] for m in shape.mouths]))
        zone = shape.polygon.buffer(7.0)
        res = []
        for i in self.tree.query(zone, predicate="intersects"):
            s = self.streets[i]
            if id(s) in own:
                continue
            near = shapely.contains_xy(zone.buffer(8.0), s.x[:, 0], s.x[:, 1])
            if near.any() and np.abs(s.y[near] - level).min() < SAME_LEVEL:
                res.append(self.strips[i].intersection(zone))
        return res


def _name(nodes, names: set) -> str:
    """Kennung aus der Nummer eines OSM-Knotens, damit sie in der nächsten Fassung dieselbe ist (höchstens 9 Zeichen)."""
    for n in sorted(nodes, reverse=True):
        v, s = abs(int(n)), ""
        while v:
            s, v = DIGITS[v % 36] + s, v // 36
        name = ("k" if n >= 0 else "n") + s[-8:]
        if name not in names:
            break
    while name in names:
        name = name[:-1] + DIGITS[(DIGITS.index(name[-1]) + 1) % 36]
    names.add(name)
    return name


def _clean(p: np.ndarray) -> np.ndarray:
    """Geländekante ohne hin und zurück laufende Spitzen (in engen Winkeln treffen sich die Bankette beider Straßen) und ohne Punkte, die
    fast aufeinander liegen; leer, wenn nichts übrig bleibt (zwischen zwei Fahrbahnen, deren Bankette sich überall treffen)."""
    keep, i = [], 0
    while i < len(p):
        keep.append(i)
        far = np.hypot(*(p[i + 2:] - p[i])[:, [0, 2]].T) if i + 2 < len(p) else np.zeros(0)
        back = np.flatnonzero(far < 0.3)
        i = i + 2 + int(back[-1]) + 1 if len(back) else i + 1
    p = p[keep] if len(keep) > 1 else p[[0, -1]]
    res = [p[0]]
    for a, b in zip(p[1:-1], p[2:]):
        u, v = (b - res[-1])[[0, 2]], (a - res[-1])[[0, 2]]
        gap, aside = np.hypot(*v), abs(u[0] * v[1] - u[1] * v[0]) / max(np.hypot(*u), 1e-9)
        if gap > 0.3 or gap > 0.05 and aside > 0.03:
            res.append(a)
    res = np.array([*res, p[-1]])
    return res if np.hypot(*np.ptp(res[:, [0, 2]], axis=0)) > 0.1 else res[:0]


def _terrain(rims: list, roads: list, local) -> dict:
    """Geländekante eines Knotens. Arme ohne Knoten unterbrechen sie (``gaps``: letzter Punkt davor, Straße dort): Zwei Punkte dicht hinter den
    Ecken der Mündung, an denen der Writer den Streifen auf nichts zusammenzieht, sonst läge er quer über der Straße."""
    clean = [_clean(r) for r in rims]
    if not any(len(c) for c in clean):
        return {"terrain": []}
    clean = [c if len(c) else r[:1] for c, r in zip(clean, rims)]
    points, gaps = list(clean[0]), []
    for c, road in zip(clean[1:], roads):
        a, b = points[-1], c[0]
        step = (b - a) * 0.03 / max(np.linalg.norm(b - a), 0.1)
        gaps.append({"at": len(points) - 1, "road": road})
        points += [a + step, b - step, *c]
    return {"terrain": local(np.array(points)), **({"gaps": gaps} if gaps else {})}


def _both(a: tuple | None, b: tuple | None) -> tuple | None:
    """Zwei Netze als eines."""
    return a or b if a is None or b is None else (np.vstack([a[0], b[0]]), np.vstack([a[1], b[1] + len(a[0])]))


def _junction(j: Junction, shape: Shape, traffic: Traffic, pieces: list, direct: dict, number: int, origin, around: _Around, names: set) -> dict:
    shape.verge(around.of(shape))
    centre = np.round(np.mean([m.p for m in shape.mouths], axis=0), 2)

    def local(v):
        return np.round(np.asarray(v) - centre, 3).tolist()
    outer = []                                   # Außenkante des Banketts je Rand, im Uhrzeigersinn
    for (_, out, _), y in zip(shape.verges[:len(shape.rims)], shape.verge_y):
        outer.append(np.column_stack([out[:, 0], y, out[:, 1]]))
    at = {shape.order[k]: k for k in range(len(shape.order))}
    nodes, places, owner = [], [], {}            # owner: Rand → Knoten, zu dessen Gelände er gehört
    for z, m in enumerate(traffic.nodes):
        # Gelände von der rechten Seite dessen, der hineinfährt, bis zum nächsten Arm mit Knoten
        k = at[m.arm]
        rim, loose, owner[k] = [outer[k][::-1]], [], z
        while shape.order[k - 1] not in {n.arm for n in traffic.nodes}:
            k = (k - 1) % len(shape.order)
            rim.append(outer[k][::-1])
            loose.append(shape.order[k])
            owner[k] = z
        centre_line = m.edge.type.centre * m.sign
        p = m.p - np.array([m.across[0], 0, m.across[1]]) * centre_line
        places.append(p)
        road = next((q.number for q in pieces if (number, z) in (q.start, q.end)), None)
        nodes.append({"position": local(p), "direction": [round(float(v), 5) for v in -m.slope], "road": road,
                      "direct": list(direct[number, z]) if (number, z) in direct else None, **({"free": True} if m.arm in j.open else {}), **_terrain(rim, [next((q.number for q in pieces if q.edge is edge and q.touches[s < 0]), None)
                                         for edge, s in ((shape.mouths[i].edge, shape.mouths[i].sign) for i in loose)], local)})
    meshes = {}
    shape.find_hatches(traffic.ways())
    for name, mesh in {**shape.pavement(), **shape.edges(), **shape.pavements(), "line": shape.lines(), "arrow": _both(_both(shape.arrows(), shape.hatch()), bars(shape, traffic.lights, LIFT)), "crumble": shape.crumble(), "tracks": shape.tracks(traffic.ways())}.items():
        if mesh is None or not len(mesh[1]) or j.span and name in ("verge", "earth_verge", "edge", "gravel_edge"):
            continue
        v, t = mesh
        v = np.column_stack([v[:, :3] - centre, v[:, 3:]])
        if name in shape.verge_rims:
            # ohne eigene Geländekante (Inseln, schmale Schlitze) gilt der nächste Knoten, der eine hat
            with_terrain = [z for z, n in enumerate(nodes) if n["terrain"]] or [0]
            middle = v[np.asarray(t)][:, :, [0, 2]].mean(axis=1)
            spot = np.array([nodes[z]["position"] for z in with_terrain])[:, [0, 2]]
            nearest = np.array(with_terrain)[np.hypot(*(middle[:, None] - spot[None]).transpose(2, 0, 1)).argmin(axis=1)]
            part = [owner[k] if owner.get(k) in with_terrain else int(near) for k, near in zip(shape.verge_rims[name], nearest, strict=True)]
        meshes[name] = {**({"nodes": part} if name in shape.verge_rims else {}), "vertices": np.round(v, 3).ravel().tolist(), "stride": v.shape[1], "triangles": np.asarray(t).ravel().tolist()}
    ring = np.vstack(outer)
    lanes = traffic.entry()
    for c in lanes["curves"]:
        c["p0"], c["p1"] = (local(c[k]) for k in ("p0", "p1"))
    lights = [{**q, "position": local(q["position"])} for q in poles(shape, traffic.lights)]
    points = [{**q, "position": local(q["position"])} for q in map_points(shape, traffic.nodes, places)]
    if j.span:                                   # auf Brücken und in Tunneln schließt kein Gelände an
        for n in nodes:
            n["terrain"] = []
            n.pop("gaps", None)
    area = unary_union([shape.polygon, *parts(Polygon(ring[:, [0, 2]]).buffer(0))])
    return {"name": _name(j.nodes, names), "osm": sorted(int(n) for n in j.nodes if n >= 0), "centre": centre.tolist(), "origin": origin, "closed": all(bool(edges_[k].street.road.get("closed")) for edges_ in (shape.edges_,) for k, _ in j.arms), "nodes": nodes,
            "rim": np.round(ring, 3).tolist(), "meshes": meshes, **lanes, "map_points": points, "area": area, **({"lights": lights} if lights else {}), **({"span": j.span[2]} if j.span else {})}
