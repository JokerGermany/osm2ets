# SPDX-License-Identifier: GPL-3.0-or-later
"""Kreuzungen nach einer Regel: Jede Kreuzung wird ein eigenes Prefab, geformt von den Straßen, die sich dort treffen. Kein
Katalog, keine Unterscheidung nach Einmündung, Kreuzung, Kreisverkehr oder Anschlussstelle.

Das Verfahren und der erste Code dafür (Gruppieren, Abschneiden, erlaubte Wege) stammen von mattpadge (https://github.com/ffcro3),
https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a

1. Knoten: wo sich gebaute Straßen in einem OSM-Knoten treffen, eine ihren Querschnitt ändert oder enger knickt, als ihre Vorlage es kann.
2. Gruppieren: Überschneiden sich zwei Kreuzungen, werden sie eine, die Straßen dazwischen innere Straßen; so oft, bis sich
   nichts mehr ändert. Bleiben weniger als ``MIN_ROAD`` Meter Straße dazwischen, grenzen sie direkt aneinander.
3. Abschneiden: Jeder Arm endet am ersten Querschnitt, der samt Bankett frei neben allen anderen liegt und es bleibt. Dort steht der
   Knoten des Prefabs, auf der Linie der Straße und in ihrer Richtung.
4. Fläche: alle Straßen zusammen, in den Ecken ausgerundet (junction_shape.py), Höhen stetig zwischen ihren Längsprofilen.
5. Verkehr: eine Fahrlinie je Spur und erlaubtem Weg (junction_lanes.py).
"""
from __future__ import annotations

import collections
import copy
import itertools
import logging
import math
from dataclasses import dataclass, field
from typing import NamedTuple

import numpy as np
import shapely
from shapely.geometry import Point, Polygon
from shapely.ops import unary_union

from .road_types import MANY, MIRROR, NEAREST, SOLID, TYPES, WIDE, RoadType
from .spans import clear_of
from .street import Street, right_of
from .turn_lanes import left_only, right_only

log = logging.getLogger(__name__)

MAX_NODES = 6            # so viele Arme mit Verkehr fasst ein Prefab; weitere berühren nur die Fläche
MIN_ROAD = 5.0           # kürzeste Straße zwischen zwei Kreuzungen (Spielmeter, wie alle Maße hier)
CLEAR, APART = 1.0, 0.2  # so weit liegen die Querschnitte an den Mündungen samt Bankett auseinander, und die Fahrbahnen beider Richtungen
WHOLE = 90.0             # so lang sind Straßen ohne Vorlage höchstens zwischen zwei Kreuzungen, aus denen sie bestehen (m)
APPROACH = 28.0          # so weit reichen Kreuzungen in Straßen mit Abbiegespuren hinein, damit deren Pfeile Platz haben (m)
OPENS = 26.0             # so lang verzieht sich hinter einer Rampe die Spur für Linksabbieger zur Mitte; davor liegt eine Sperrfläche (m)
OPENING = 14.0           # so weit beiderseits des Knotens, an dem eine Spur entsteht, ohne dass die Fahrbahn breiter wird (m)
STAYS = 4                # so viele Meter muss ein Querschnitt frei bleiben
REACH, SIDE_BY_SIDE = 70.0, 260.0      # so weit wird ein Arm untersucht; Richtungsfahrbahnen und Rampen laufen lange nebeneinander
ROUND = 12.0             # größter Halbmesser der Ecken; je Ecke gilt der kleinere ihrer beiden Straßen
STEPS = (1.0, 0.8, 0.64, 0.5, 0.4, 0.3, 0.22, 0.16, 0.11, 0.08, 0.045)      # so weit verkleinert, bis der Bogen nicht zu weit ausholt
LONGEST = 1.35           # höchstens so weit vom Scheitel beginnt der Bogen (Vielfaches des Halbmessers)
SCALES = (1.0, 0.7, 0.45)              # Ecken im Ganzen, wenn der Platz bis zur nächsten Kreuzung nicht reicht
ISLAND = 14.0            # kleinere Löcher in der Fläche werden geschlossen (m²)
TAPER, LANE_TAPER = 6.0, 45.0          # Länge der Verziehung: je Meter Breite; für eine zusätzliche Fahrspur
AFTER, SHIFT, SHORT = 14.0, 32.0, 24.0    # hinter einer Linksabbiegespur geradeaus; dann je Spur so lang verziehen; weniger Platz reicht dafür nicht (m)
SHORT_TAPER, ONWARD = 8.0, 13.0        # kürzeste Verziehung hinter einer Einmündung; so viel bleibt bis zum nächsten Knoten (m)
BEND = 30.0              # so viel Grad darf die Richtung wechseln, wo zwei gleiche Straßen ohne Kreuzung aneinander anschließen
TIGHT = 0.6              # Radius am inneren Bankettrand (m), unter dem sich die Vorlage einer Straße in der Kurve überschlägt


@dataclass(eq=False)
class Edge:
    """Straße zwischen zwei Knoten, in Richtung ihrer Linie."""
    number: int              # Nummer der gebauten Straße: kleiner = wichtiger
    street: Street
    s0: float                # Abschnitt auf ihrer Linie
    s1: float
    a: int                   # OSM-Knoten an beiden Enden, negativ: freies Ende oder Wechsel des Querschnitts
    b: int
    name: str                # Straßentyp
    type: RoadType
    oneway: bool
    after_a: int = -1        # OSM-Knoten neben a und b, für Abbiegeverbote
    before_b: int = -1
    rules: list = field(default_factory=list)
    swallowed: bool = False
    last: bool = False       # endet frei und besteht ganz aus Kreuzungen
    bare: bool = False       # besteht aus Prefabs, obwohl es eine Vorlage gibt (walks.py)

    @property
    def length(self) -> float:
        return self.s1 - self.s0

    @property
    def template(self) -> str:
        """Vorlage des Spiels, aus der sie besteht, leer: aus Prefabs."""
        return "" if self.bare else self.type.template

    def out(self, sign: int, t) -> tuple[np.ndarray, np.ndarray]:
        """Lage und Richtung nach außen, t Meter vom Knoten a (``sign`` 1) bzw. b (−1)."""
        p, d = self.street.at(self.s0 + np.asarray(t) if sign > 0 else self.s1 - np.asarray(t))
        return p, d * sign

    def sides(self, sign: int) -> tuple[float, float]:
        """Linker und rechter Rand, vom Knoten aus nach außen gesehen."""
        return (self.type.left, self.type.right) if sign > 0 else (self.type.right, self.type.left)


def barred(e, f) -> bool:
    """Kein Verkehr zwischen der Autobahn und Straßen, die keine Rampen sind (Betriebszufahrten, in OSM meist gesperrt), und keiner auf gesperrte Straßen."""
    if bool(e.street.road.get("closed")) != bool(f.street.road.get("closed")):
        return True
    a, b = (x.street.road["highway"] for x in (e, f))
    return (a == "motorway") != (b == "motorway") and not (a if b == "motorway" else b).endswith("_link")


class Junction:
    """``nodes``: OSM-Knoten darin, ``inner``: Straßen zwischen ihnen, ``arms``: [(Kante, 1 = beginnt hier, −1 = endet hier)]."""

    def __init__(self):
        self.nodes: set = set()
        self.inner: list = []
        self.arms: list = []
        self.cuts: list = []                 # Länge jedes Arms
        self.scale = SCALES[0]
        self.area = None                     # Fläche bis weit in die Arme hinein
        self.corners: list = []
        self.stop: list = []                 # Länge jedes Arms ohne den Platz für Abbiegepfeile
        self.open: set = set()               # Arme, die bis zum freien Ende einer Straße ohne Vorlage reichen
        self.span: tuple | None = None       # liegt ganz auf einer Brücke oder in einem Tunnel: (Straße, Nummer des Abschnitts, Art)
        self.stuck: set = set()              # Arme ohne freien Querschnitt

    def __repr__(self):
        return f"Junction({sorted(self.nodes)}, {len(self.arms)} Arme)"


def turns_on(e: Edge, s: int, end: bool = True) -> tuple | None:
    """Richtungen der Spuren einer Straße in Richtung ``s``, an ihrem Ende oder am Anfang (``turn:lanes``)."""
    here = e.s1 - 1.0 if (s > 0) == end else e.s0 + 1.0
    return next((t[s < 0] for a, b, t in e.street.road.get("turns") or () if a - 0.5 <= here <= b + 0.5 and t[s < 0]), None)


def turns_at(j: Junction, edges: list, arm: tuple) -> tuple | None:
    """Richtungen der Spuren, auf denen man über den Arm ankommt (``turn:lanes``, von links nach rechts), wenn sie dieser Kreuzung gelten: Die Angabe endet
    hier. An Einmündungen davor läuft sie weiter."""
    k, s = arm
    e = edges[k]
    spans, side = e.street.road.get("turns") or (), 1 if s > 0 else 0           # am Anfang der Kante kommt man gegen ihre Richtung an
    here = e.s0 if s > 0 else e.s1
    span = next(((a, b, t[side]) for a, b, t in spans if a - 0.5 <= here + s * 1.0 <= b + 0.5 and t[side]), None)
    if span is None or len(span[2]) != (len(e.type.back) if s > 0 else len(e.type.lanes)):
        return None
    far = here                                                                  # so weit reicht die Kreuzung auf dieser Straße
    for _ in j.inner:
        far = next((f.s0 if s > 0 else f.s1 for f in (edges[i] for i in j.inner) if f.street is e.street and abs((f.s1 if s > 0 else f.s0) - far) < 0.05), far)
    end = span[0] if s > 0 else span[1]
    if (end - here) * -s < -3 or (end - far) * -s > 3:
        return None
    if len(j.arms) < 3 and any(a - 1 <= end - s * 1.0 <= b + 1 and t[side] for a, b, t in spans if (a, b) != (span[0], span[1])):
        return None                                                             # nur ein Wechsel der Angabe mitten auf der Straße
    return span[2]


# ---- Abbiegeverbote (mattpadge) ------------------------------------------------------------------------------------------

def _segments(nodes, oneway):
    s = list(zip(nodes, nodes[1:]))
    return s if oneway else s + [(b, a) for a, b in s]


def turn_rules(ways: list, relations: list) -> dict:
    """Verbote und Gebote aus OSM (no_*, only_*, über einen Knoten oder über Wege) nach der Ankunft (Knoten davor, Knoten):
    [(Ankunft, ist Gebot, innere Abschnitte oder None, {(Knoten, nächster Knoten), ...})]."""
    lines = {w["id"]: ([int(r) for r in w["refs"]], w["oneway"]) for w in ways}
    out = collections.defaultdict(list)
    for r in relations:
        t = r["tags"]
        kind = t.get("restriction:hgv") or t.get("restriction") or ""
        if kind[:3] not in ("no_", "onl") or "hgv" in t.get("except", ""):
            continue

        def refs(role, typ):
            return [m["ref"] for m in r["members"] if m["role"] == role and m["type"] == typ]
        inner, via = None, set(refs("via", "node"))
        if refs("via", "way"):
            if any(w not in lines for w in refs("via", "way")):
                continue
            via = {n for w in refs("via", "way") for n in lines[w][0]}
            inner = {s for w in refs("via", "way") for s in _segments(lines[w][0], False)}
        enter = [(w, a, b) for w in refs("from", "way") if w in lines for a, b in _segments(*lines[w]) if b in via and (a, b) not in (inner or ())]
        leave = [(w, a, b) for w in refs("to", "way") if w in lines for a, b in _segments(*lines[w]) if a in via and (a, b) not in (inner or ())]
        turn_back = kind.endswith("u_turn")
        for w, u, n in enter:
            to = {(a, b) for x, a, b in leave if (a != n if inner else a == n)
                  and (b == u or not turn_back or x != w or inner) and (b != u or turn_back)}
            if to:
                out[(u, n)].append(((u, n), kind[:3] == "onl", inner, to))
    return out


# ---- Knoten und Kanten ---------------------------------------------------------------------------------------------------

def _bends(st: Street) -> list:
    """Stellen, an denen eine Straße so eng knickt, dass ihre Vorlage sich überschlüge (Ecken in Parkplätzen und Höfen)."""
    at = np.arange(0.0, st.total, 0.5)
    if len(at) < 6:
        return []
    d = st.at(at)[1][:, [0, 2]]
    turn = np.gradient(np.unwrap(np.arctan2(d[:, 1], d[:, 0])), at)
    inner = np.array([t.right if r > 0 else t.left for t, r in zip(map(st.type_at, at), turn)]) + st.road["rim"] + TIGHT
    tight = np.abs(turn) * inner > 1
    res: list = []
    for i in np.flatnonzero(tight):
        if res and at[i] - at[res[-1][-1]] < 2.0 and turn[i] * turn[res[-1][-1]] > 0:
            res[-1].append(i)
        else:
            res.append([i])
    return [float(at[r][np.argmax(np.abs(turn[r]))]) for r in res if np.abs(turn[r]).sum() * 0.5 > math.radians(20)]


def _edges(streets: list, rules: dict) -> tuple[list[Edge], set]:
    """Straßen an allen Knoten teilen, an denen sich mehrere treffen, eine ihren Querschnitt wechselt oder zu eng knickt; dazu die Knicke."""
    meet = collections.defaultdict(set)
    for i, st in enumerate(streets):
        for ref, at in st.refs.items():
            meet[ref] |= {(i, s) for s in at}
    free = iter(range(-1, -10 ** 9, -1))
    edges, bends = [], set()
    for i, st in enumerate(streets):
        stops = [(s, ref) for ref, at in st.refs.items() for s in at if len(meet[ref]) > 1]
        for a, *_ in st.types[1:]:
            if not any(abs(s - a) < 1.0 for s, _ in stops):
                stops.append((a, next((r for r, at in st.refs.items() if min(abs(s - a) for s in at) < 1.0), next(free))))
        st.spans = [] if st.closed else clear_of(st.road.get("spans") or [], [s for s, _ in stops if 0.5 < s < st.total - 0.5 and not any(abs(s - t[0]) < 1.0 for t in st.types[1:])])
        for a, b, _ in st.spans:                             # Brücken und Tunnel: eigene Prefabs
            n = int((b - a) // WHOLE) + 1
            stops += [(a + (b - a) * (i + 0.5) / n, next(free)) for i in range(n)]
        bare = [] if st.closed else st.road.get("bare") or []
        for x in (x for ends in bare for x in ends):
            if 3.0 < x < st.total - 3.0 and all(abs(x - s) > 3.0 for s, _ in stops):
                stops.append((x, next(free)))
        for a, b, name in [*st.types, *((a, b, None) for a, b in bare)]:             # ohne Vorlage: lange Abschnitte in Stücke
            if (name is None or not TYPES[name].template) and not st.closed:
                inside = sorted({a, b, *(s for s, _ in stops if a < s < b)})
                stops += [(u + (v - u) * i / n, next(free)) for u, v in zip(inside, inside[1:]) for n in [int((v - u) // WHOLE) + 1] for i in range(1, n)]
        for s in _bends(st):
            if all(abs(s - q) > 3.0 for q, _ in stops) and (st.closed or 3.0 < s < st.total - 3.0):
                bends.add(next(free))
                stops.append((s, min(bends)))
        stops.sort()
        if st.closed:
            if not stops:
                stops = [(0.0, next(free))]
            if len(stops) == 1:
                stops.append((stops[0][0] + st.total / 2, next(free)))
            stops.append((stops[0][0] + st.total, stops[0][1]))
        else:
            if not stops or stops[0][0] > 0.5:
                stops.insert(0, (0.0, next(free)))
            if stops[-1][0] < st.total - 0.5:
                stops.append((st.total, next(free)))
            stops[0], stops[-1] = (0.0, stops[0][1]), (st.total, stops[-1][1])
        laps = (0.0, st.total) if st.closed else (0.0,)
        known = sorted((s + lap, ref) for ref, at in st.refs.items() for s in at for lap in laps)
        for (s0, a), (s1, b) in zip(stops, stops[1:]):
            if s1 - s0 < 0.05:
                continue
            name = st.name_at(((s0 + s1) / 2) % (st.total + 1e-9))
            e = Edge(i, st, s0, s1, a, b, name, st.type_at(((s0 + s1) / 2) % (st.total + 1e-9)), st.road["oneway"])
            e.bare = st.closed and bool(st.road.get("walks")) or any(a - 3.0 <= s0 and s1 <= b + 3.0 for a, b in bare)
            e.after_a = next((r for s, r in known if s > s0 + 0.01), -1)
            e.before_b = next((r for s, r in reversed(known) if s < s1 - 0.01), -1)
            e.rules = rules.get((e.before_b, b), []) + ([] if e.oneway else rules.get((e.after_a, a), []))
            edges.append(e)
    # Straßen ohne Vorlage enden mit einem Prefab; steht an ihnen keine Kreuzung, zu der es gehören kann, bekommen sie dafür einen Knoten
    ends = collections.Counter(n for e in edges for n in (e.a, e.b))
    for e in [e for e in edges if not e.template and min(ends[e.a], ends[e.b]) < 2]:
        u, v = e.s0, e.s1
        border = [s for span in e.street.spans for s in span[:2] if u + 1 < s < v - 1]
        if border and ends[e.a] < 2 <= ends[e.b]:
            v = min(border)
        elif border and ends[e.b] < 2 <= ends[e.a]:
            u = max(border)
        elif max(ends[e.a], ends[e.b]) > 1:
            continue
        if v - u > MIN_ROAD:
            f = copy.copy(e)
            e.s1 = f.s0 = (u + v) / 2
            e.b = f.a = next(free)
            e.rules, f.rules = [r for r in e.rules if r in rules.get((e.after_a, e.a), [])], [r for r in e.rules if r in rules.get((e.before_b, f.b), [])]
            edges.append(f)
    ends = collections.Counter(n for e in edges for n in (e.a, e.b))
    for e in edges:
        e.last = not e.template and min(ends[e.a], ends[e.b]) < 2 <= max(ends[e.a], ends[e.b])
    # Ragt eine andere Fahrbahn in ein solches Ende, weil beide breiter sind, als OSM sie auseinander zeichnet, passt keine Mündung dorthin: die ähnlichste Vorlage
    for e in [e for e in edges if e.last and _crowded(e, 1 if ends[e.a] < 2 else -1, edges)]:
        e.bare = e.last = False
        e.name = e.name if e.type.template else NEAREST[e.name]
        e.type = TYPES[e.name]
    return edges, bends


def _crowded(e: Edge, sign: int, edges: list) -> bool:
    """Liegt auf den letzten Metern am freien Ende (``sign``: 1 am Anfang) eine andere Fahrbahn gleicher Höhe an oder auf dieser?"""
    def strip(f, s, t):
        p, d = f.out(s, t)
        return band(p, d, *(np.full(len(t), w) for w in f.sides(s)))
    own, y = strip(e, sign, np.linspace(0, min(5.0, e.length), 6)), e.out(sign, 0.0)[0][0, 1]
    for f in edges:
        if f is e or f.street is e.street and min(abs(f.s1 - e.s0), abs(f.s0 - e.s1)) < 0.05 or not f.street.touches(np.array(own.exterior.coords), 0.3):
            continue
        t = np.linspace(0, f.length, max(2, int(f.length / 2)))
        p = f.out(1, t)[0]
        near = np.hypot(p[:, 0] - own.centroid.x, p[:, 2] - own.centroid.y)
        if near.min() < 60 and abs(p[near.argmin(), 1] - y) < 2 and strip(f, 1, t).distance(own) < 0.3:
            return True
    return False


def _links(edges: list, bends: set) -> dict:
    """Knoten, an denen sich nur zwei Arme gleichen Querschnitts treffen und etwa geradeaus weitergehen: keine Kreuzung."""
    at = collections.defaultdict(list)
    for k, e in enumerate(edges):
        at[e.a].append((k, 1))
        at[e.b].append((k, -1))
    res = {}
    for n, arms in at.items():
        if len(arms) != 2 or arms[0][0] == arms[1][0] or n in bends:
            continue
        (i, si), (j, sj) = arms
        e, f = edges[i], edges[j]
        if (e.oneway or f.oneway) and si == sj:
            continue
        (_, d), (_, g) = e.out(si, 1.0), f.out(sj, 1.0)
        straight = -float(d[0, [0, 2]] @ g[0, [0, 2]]) > math.cos(math.radians(BEND))
        same = e.sides(si) == f.sides(-sj) and (e.type.centre * si, e.type.rim) == (f.type.centre * -sj, f.type.rim) and e.type.kind == f.type.kind \
            and bool(e.street.road.get("closed")) == bool(f.street.road.get("closed"))       # anderer Belag: Übergang mit Bruchkante; gesperrt: Der Verkehr endet davor
        if straight and same and e.template and f.template:
            res[n] = arms
    return res


# ---- Form und Ende jedes Arms --------------------------------------------------------------------------------------------

def band(p: np.ndarray, d: np.ndarray, left, right):
    """Fläche zwischen den Rändern einer Linie (Punkte [x, y, z], Richtungen)."""
    q, n = p[:, [0, 2]], right_of(d[:, [0, 2]])
    a, b = q - n * np.broadcast_to(left, len(q))[:, None], q + n * np.broadcast_to(right, len(q))[:, None]
    g = Polygon(np.vstack([a, b[::-1]]))
    if g.is_valid and g.area > 0:
        return g
    quads = shapely.polygons(np.stack([a[:-1], a[1:], b[1:], b[:-1]], 1))
    return unary_union(shapely.buffer(shapely.make_valid(quads), 0.002, quad_segs=1)).buffer(-0.002, quad_segs=1)


def parts(g) -> list:
    return [q for q in getattr(g, "geoms", [g]) if q.geom_type == "Polygon" and not q.is_empty]


def line_margin(kind, right: bool) -> float | None:
    """Abstand der Randlinie vom Rand der Fahrbahn."""
    at = [x for x, _, dash in kind.lines if dash == SOLID and (x > 0) == right]
    return None if not at else (kind.right if right else kind.left) - max(map(abs, at))


class Taper(NamedTuple):
    """Verziehung am Ende einer Straße, vom Knoten aus gesehen."""
    start: tuple             # Ränder am Knoten
    length: float            # bis zur eigenen Breite
    hold: float              # Weg davor; negativ: hat schon auf dem Stück davor begonnen
    drift: tuple = ()        # so weit rechts ihrer Lage (in Fahrtrichtung) liegen am Knoten die Spuren, die von ihm wegführen, und die zu ihm (_straight_on)
    other: str = ""          # Typ derselben Straße vor dem Wechsel: Linien und Belag gehen aus seinen über
    fork: tuple | None = None                  # an Gabelungen (:func:`_fork`): (Seite des äußeren Rands, −1 links, 1 rechts; so weit rechts des Stamms
    #                                            liegt der Ast; so viel weiter zählt der Stamm längs; Kante des anderen Asts, wenn sich beide eine Spur teilen), in Richtung der Straße

    def left(self, t):
        """Wie viel vom Querschnitt davor t Meter vom Knoten noch da ist (1 … 0)."""
        u = np.clip((t - self.hold) / max(self.length, 0.01), 0, 1)
        return 1 - u * u * (3 - 2 * u)


def _taper(j: Junction, edges: list) -> dict:
    return {k: Taper(*t) for k, t in (_own_taper(j, edges) | _straight_on(j, edges)).items()}


def _raised(e: Edge, sign: int, length: float) -> bool:
    """Liegt die Straße auf den ersten Metern auf einer Brücke oder in einem Tunnel?"""
    a, b = (e.s0, e.s0 + length) if sign > 0 else (e.s1 - length, e.s1)
    return any(u < b - 1 and v > a + 1 for u, v in [*e.street.road.get("bridges", ()), *e.street.road.get("tunnels", ())])


def _widens(thin: tuple, wide: tuple, length: float) -> bool:
    """Gehört die Verziehung auf den breiteren Teil, weil der schmale auf einer Brücke oder in einem Tunnel liegt? Beide: (Kante, Ende)."""
    return _raised(*thin, length) and not _raised(*wide, length) and wide[0].length > length + ONWARD and not wide[0].oneway and wide[0].type.kind == thin[0].type.kind


def _straight_on(j: Junction, edges: list) -> dict:
    """Hinter einer Linksabbiegespur laufen beide Richtungen erst gerade weiter und dann langsam zusammen; dazwischen bleibt Platz für eine Sperrfläche.
    Je Straßenende bis dorthin wie :func:`_own_taper`, dazu so weit rechts ihrer Lage beginnen und enden die Spuren (m). Der Weg davor kann negativ sein."""
    res: dict = {}
    ends = [*j.arms, *((k, s) for k in j.inner for s in (1, -1))]
    if len(j.arms) < 3:
        return res
    for k, s in j.arms:
        e, turns = edges[k], turns_at(j, edges, (k, s))
        if turns is None or e.oneway:
            continue
        left = left_only(turns)
        chain, room, at, here = [], 0.0, e.s0 if s > 0 else e.s1, e.a if s > 0 else e.b
        while True:                                              # dieselbe Straße jenseits des Knotens, auch über innere Stücke
            n = next(((m, r) for m, r in ends if r == -s and edges[m].street is e.street and (edges[m].a if r > 0 else edges[m].b) == here
                      and abs((edges[m].s0 if r > 0 else edges[m].s1) - at) < 0.05), None)
            if n is None or n in [c[0] for c in chain]:
                break
            f = edges[n[0]]
            chain.append((n, room))
            room += f.length
            at, here = (f.s1, f.b) if n[1] > 0 else (f.s0, f.a)
            if n in j.arms:
                room -= ONWARD
                break
        if not chain or any(edges[m].name != edges[chain[0][0][0]].name for (m, _), _ in chain):
            continue
        f, r = edges[chain[0][0][0]], chain[0][0][1]
        into, out = [-x for x in e.type.back] if s > 0 else list(e.type.lanes), list(f.type.lanes) if r > 0 else [-x for x in f.type.back]
        extra = len(into) - len(out)
        if f.type.kind != "asphalt" or not f.type.lines or not 0 < extra <= left < len(turns) or right_only(turns[left:left + 1]) or room < SHORT:
            continue
        drift = into[extra] - out[0], abs(e.type.divider) - abs(f.type.divider)
        if min(drift) < 0.5:                                     # gegenüber liegen die Linksabbieger der anderen Richtung, oder sie gehen hier noch weiter
            continue
        other = e.sides(s)[::-1]
        length = min(room, AFTER + SHIFT * extra)
        hold = min(AFTER, length / 3)
        for end, before in chain:
            if before < length:
                res[end] = (other, length - hold, hold - before, drift, e.name)
    return res


def _seen(f: Edge, same: bool) -> str:
    """Typ einer Straße aus der Richtung einer anderen: ``same``, wenn beide gleich gerichtet sind."""
    return f.name if same else MIRROR.get(f.name, f.name)


def _own_taper(j: Junction, edges: list) -> dict:
    """Wo zwei Arme verschiedener Breite geradeaus ineinander übergehen: je Ende einer Straße (Kante, 1 oder −1) ihre Ränder am Knoten, vom Knoten aus
    gesehen, die Länge bis zur eigenen Breite und der Weg davor (:func:`_hold`)."""
    res: dict = {}
    forks = _fork(j, edges)
    if forks or len(j.nodes) > 1 or j.inner:
        return _steps(j, edges) | forks
    ends = [edges[k].out(s, 2.0)[1][0, [0, 2]] for k, s in j.arms]
    pairs = [(float(ends[a] @ ends[b]), a, b) for a in range(len(ends)) for b in range(a)]
    if not pairs or min(pairs)[0] > -math.cos(math.radians(BEND)):
        return res
    _, a, b = min(pairs)
    (ea, sa), (eb, sb) = ((edges[k], s) for k, s in (j.arms[a], j.arms[b]))
    wa, wb = ea.sides(sa), eb.sides(sb)[::-1]        # beide vom Arm a aus gesehen
    gap = max(abs(wa[0] - wb[0]), abs(wa[1] - wb[1]))
    if gap < 0.05:
        return res
    if {ea.name, eb.name} & MANY:
        gap = max(gap, abs(sum(wa) - sum(wb)))       # was auf beiden Seiten dazukommt, zählt zusammen
    seen = [_seen(f, sa != sb) for f in (ea, eb)]
    wide_a = sum(wa) > sum(wb)
    if ea.type.lanes and eb.type.lanes and len(ea.type.lanes) != len(eb.type.lanes) and ea.oneway and eb.oneway:
        # eine Spur mehr: Sie entsteht oder endet auf dem breiten Arm (an Gabelungen nimmt sie der andere Ast auf)
        if len(j.arms) == 2:
            wide = ea if wide_a else eb
            res[j.arms[a if wide_a else b]] = ((wb if wide_a else wa[::-1]), min(LANE_TAPER, 0.9 * wide.length) if wide.last else LANE_TAPER, 0.0, (), seen[wide_a])
        return res
    length = min(30.0, max(8.0, TAPER * gap))
    wide, thin = (a, b) if wide_a else (b, a)
    (et, st), (ew, sw) = ((edges[j.arms[n][0]], j.arms[n][1]) for n in (thin, wide))
    if _widens((et, st), (ew, sw), length):
        res[j.arms[wide]] = et.sides(st)[::-1], length, 0.0, (), seen[wide_a]
        return res
    hold = _hold(j, edges, wide, thin)
    if hold:
        length = max(SHORT_TAPER, min(length, edges[j.arms[thin][0]].length - ONWARD - hold))
    res[j.arms[thin]] = (wa[::-1] if wide_a else wb), length, hold, (), seen[not wide_a]
    return res


def _steps(j: Junction, edges: list) -> dict:
    """Ändert eine Straße mit Gegenverkehr ihre Spurzahl irgendwo in einer größeren Kreuzung, läuft der schmalere Teil von der Breite des anderen aus."""
    res: dict = {}
    at = collections.defaultdict(list)
    for k, s in [*j.arms, *((k, s) for k in j.inner for s in (1, -1))]:
        at[edges[k].a if s > 0 else edges[k].b].append((k, s))
    for ends in at.values():
        for k, s in ends:
            for m, r in ends:
                e, f = edges[k], edges[m]
                if r == -s and len(ends) == 2 and e.oneway and f.oneway and e.type.kind == f.type.kind and len(e.type.lanes) > len(f.type.lanes) > 0:
                    res[k, s] = f.sides(r)[::-1], min(LANE_TAPER, 0.5 * e.length), 0.0, (), f.name           # die zweite Spur entsteht oder endet erst hier
                    continue
                if r != -s or e.street is not f.street or e.oneway or e.type.kind != f.type.kind or abs((e.s0 if s > 0 else e.s1) - (f.s0 if r > 0 else f.s1)) > 0.05:
                    continue
                own, other = e.sides(s), f.sides(r)[::-1]
                gap, more = max(w - x for x, w in zip(own, other)), sum(other) - sum(own)
                if gap > 0.5 and (more > 0.05 or more > -0.05 and k > m):
                    size = min(30.0, max(8.0, TAPER * (max(gap, more) if {e.name, f.name} & MANY else gap)))
                    if _widens((e, s), (f, r), size):
                        res[m, r] = own[::-1], size, 0.0, (), e.name
                    else:
                        res[k, s] = other, min(size, 0.9 * e.length), 0.0, (), f.name
    return res


def _hold(j: Junction, edges: list, wide: int, thin: int) -> float:
    """So viele Meter hinter dem Knoten behält die durchgehende Straße Querschnitt und Linien des wichtigeren, breiteren Arms: bis an den
    Einmündungen vorbei. Sonst wechselte sie mitten in der Kreuzung, und eine unwichtigere liefe über sie hinweg."""
    (ew, _), (et, st) = ((edges[k], s) for k, s in (j.arms[wide], j.arms[thin]))
    others = [(edges[k], s) for k, s in j.arms if k not in (j.arms[wide][0], j.arms[thin][0])]
    if not others or ew.number != min(edges[k].number for k, _ in j.arms) or ew.type.left != ew.type.right or ew.type.divider or ew.type.kind != et.type.kind or et.oneway:
        return 0.0
    d = et.out(st, 2.0)[1][0, [0, 2]]
    d = d / np.hypot(*d)
    need = 0.0
    for e, s in others:
        g = e.out(s, 2.0)[1][0, [0, 2]]
        g = g / np.hypot(*g)
        sin = max(0.5, abs(float(d[0] * g[1] - d[1] * g[0])))
        need = max(need, (max(e.sides(s)) + max(0.0, float(d @ g)) * ew.type.left) / sin + 0.6 * min(e.type.corner, et.type.corner))
    hold = min(need, 20.0, et.length - ONWARD - SHORT_TAPER)
    return hold if hold > 3.0 else 0.0


def _fork(j: Junction, edges: list) -> dict:
    """Wo sich eine Einbahnstraße teilt oder zwei sich vereinen, läuft der äußere Rand der beiden Äste stetig aus dem des Stamms."""
    res: dict = {}
    for arms in ends_at(j, edges).values():
        if len(arms) == 3 and sum(e.oneway for _, e, _ in arms) == 2:
            res |= _facing(arms)
            continue
        if len(arms) == 3 and sum(e.oneway for _, e, _ in arms) == 1:
            res |= _outer_lane(arms)
            continue
        if len(arms) != 3 or not all(e.oneway for _, e, _ in arms):
            continue
        trunk = [a for a in arms if sum(b[2] == a[2] for b in arms) == 1]
        if len(trunk) != 1:
            continue
        (_, e, s), = trunk
        p, d = e.out(s, 0.0)
        d = -d[0, [0, 2]]                              # vom Stamm zu den Ästen
        left, right = e.sides(-s)
        branches = [(i, f, r) for i, f, r in arms if (f, r) != (e, s)]
        at = [(float((f.out(r, 0.0)[0][0, [0, 2]] - p[0, [0, 2]]) @ right_of(d)), float((f.out(r, min(40.0, f.length))[0][0, [0, 2]] - p[0, [0, 2]]) @ right_of(d))) for _, f, r in branches]
        if any(f.out(r, 2.0)[1][0, [0, 2]] @ d < math.cos(math.radians(BEND)) * np.hypot(*d) for _, f, r in branches):
            continue
        outer = np.argsort([x for _, x in at])
        both = sum(len(f.type.lanes) for _, f, _ in branches) > len(e.type.lanes)               # die mittlere Spur führt auf beide Äste
        for side, q in ((0, outer[0]), (1, outer[-1])):
            i, f, r = branches[q]
            own = list(f.sides(r))
            start = list(own)
            start[side] = right - at[q][0] if side else left + at[q][0]
            # auch wenn nur die Randlinie anders liegt (an Rampen neben einem breiten Seitenstreifen)
            lines = [line_margin(t, (side == 1) == (w > 0)) for t, w in ((e.type, -s), (f.type, r))]
            gap = max(abs(start[side] - own[side]), abs(lines[0] - lines[1]) if None not in lines else 0.0)
            if gap > 0.05 or (e.street.road["highway"] == "motorway") != (f.street.road["highway"] == "motorway"):
                fork = (1 if side else -1) * r, at[q][0] * r, (e.s0 if s > 0 else e.s1) - (f.s0 if r > 0 else f.s1), branches[1 - q][0][0] if both else None
                res[i] = tuple(start), min(40.0, max(15.0, 2 * TAPER * gap), f.length), 0.0, (), e.name, fork
    return res


def lane_ramp(arms: list) -> tuple | None:
    """Setzt eine Rampe die rechten Spuren einer Straße mit Gegenverkehr fort (roads._lane_offsets)? ``arms``: [((Kante, Ende), Straße, Ende)] an einem Knoten.
    Rückgabe: (Rampe, breiterer Teil der Straße, schmalerer, Lage der Rampe rechts von deren Linie, vom breiteren Teil aus gesehen)."""
    if len(arms) != 3 or sum(e.oneway for _, e, _ in arms) != 1:
        return None
    ramp, = (a for a in arms if a[1].oneway)
    _, f, r = ramp
    for wide, thin in itertools.permutations([a for a in arms if a is not ramp]):
        (_, e, s), (_, g, q) = wide, thin
        many, few = (x.type.lanes if (w < 0) == (r > 0) else x.type.back for x, w in ((e, s), (g, -q)))
        if e.street is not g.street or s == q or len(many) != len(few) + len(f.type.lanes):
            continue
        p, d = e.out(s, 0.0)
        at = float((f.out(r, 0.0)[0][0, [0, 2]] - p[0, [0, 2]]) @ right_of(-d[0, [0, 2]]))
        if abs(abs(at) - abs(np.mean(many[len(few):])) + np.mean(f.type.lanes)) < 0.3:
            return ramp, wide, thin, at
    return None


def ends_at(j: Junction, edges: list) -> dict:
    """Straßenenden an jedem Knoten einer Kreuzung: {Knoten: [((Kante, Ende), Straße, Ende)]}."""
    res = collections.defaultdict(list)
    for k, s in [*j.arms, *((k, s) for k in j.inner for s in (1, -1))]:
        res[edges[k].a if s > 0 else edges[k].b].append(((k, s), edges[k], s))
    return res


def _outer_lane(arms: list) -> dict:
    """Der äußere Rand einer solchen Rampe (:func:`lane_ramp`) läuft stetig aus dem der Straße heraus, und deren schmalerer Teil behält daneben seinen."""
    found = lane_ramp(arms)
    if found is None:
        return {}
    (i, f, r), (_, e, s), (m, g, q), at = found
    side = 1 if r > 0 else 0                                   # sie liegt rechts in ihrer Fahrtrichtung: führt sie weg, auch vom breiteren Teil aus gesehen
    rims, start = e.sides(-s), list(f.sides(r))
    start[side] = rims[side] - at * (1 if side else -1)
    gap = abs(start[side] - f.sides(r)[side])
    phase = (e.s0 if s > 0 else e.s1) - (f.s0 if r > 0 else f.s1)
    beside = list(g.sides(q))
    other = abs(beside[1 - side] - rims[1 - side])             # auf der anderen Seite kann auch eine Spur enden
    beside[1 - side] = rims[1 - side]
    return {i: (tuple(start), min(40.0, max(15.0, 2 * TAPER * gap), f.length), 0.0, (), _seen(e, (s < 0) == (r > 0)), ((1 if side else -1) * r, at * r, phase, None)),
            m: (tuple(beside), min(30.0, max(8.0, TAPER * other)) if other > 0.05 else 0.1, 0.0, (), e.name if other > 0.05 else "", ((-1 if side else 1) * q, 0.0, 0.0, None))}


def split(j: Junction, edges: list) -> tuple | None:
    """Teilt sich hier nur eine Straße mit Gegenverkehr in zwei Einbahnstraßen? (Ende der Straße, Zahl ihrer Linksabbiegespuren, die hinter der
    ankommenden Einbahnstraße erst entstehen)."""
    if len(j.arms) != 3 or len(j.nodes) != 1 or sum(edges[k].oneway for k, _ in j.arms) != 2 or sum(s for k, s in j.arms if edges[k].oneway) != 0:
        return None
    (k, s), = ((k, s) for k, s in j.arms if not edges[k].oneway)
    (m, _), = ((m, r) for m, r in j.arms if edges[m].oneway and r < 0)
    t = edges[k].type
    lanes, left = (t.lanes, -t.divider) if s > 0 else (t.back, t.divider)
    return (k, s), max(0, min(round(2 * left / WIDE), len(lanes) - len(edges[m].type.lanes)))


def _facing(arms: list) -> dict:
    """Teilt sich eine Straße mit Gegenverkehr in zwei Einbahnstraßen (roads._lane_offsets), wird jede vom Rand des Stamms und von der Mittellinie
    aus auf ihre Breite weiter."""
    (_, e, s), = [a for a in arms if not a[1].oneway]
    branches = [a for a in arms if a[1].oneway]
    if sum(r for *_, r in branches) != 0:
        return {}
    p, d = e.out(s, 0.0)
    d = -d[0, [0, 2]]
    divider = -e.type.divider * s                                                      # Mittellinie des Stamms, zu den Ästen gesehen
    res = {}
    for i, f, r in branches:
        q, g = f.out(r, 0.0)
        at = (float((q[0, [0, 2]] - p[0, [0, 2]]) @ right_of(d)) - divider) * r            # rechts der Mittellinie, in Fahrtrichtung
        if at < 1 or g[0, [0, 2]] @ d < math.cos(math.radians(BEND)) * np.hypot(*d):
            return {}
        start = list(f.sides(r))
        side = 1 if r > 0 else 0
        gap = start[side] - (e.sides(s)[0 if r > 0 else 1] - divider * r - at)
        start[side], start[1 - side] = start[side] - gap, min(start[1 - side], at)
        res[i] = (tuple(start), min(40.0, max(15.0, 2 * TAPER * abs(gap)), f.length), 0.0, (), _seen(e, (s < 0) == (r > 0)))
    return res


def widths(edge: Edge, number: int, sign: int, t: np.ndarray, taper: dict) -> tuple[np.ndarray, np.ndarray]:
    """Linker und rechter Rand t Meter vom Knoten, mit den Verziehungen an beiden Enden der Straße (Kante ``number``)."""
    res = [np.full(len(t), float(x)) for x in edge.sides(sign)]
    for end, way in ((sign, t), (-sign, edge.length - t)):
        if (number, end) in taper:
            start, length, hold = taper[number, end][:3]
            u = np.clip((way - hold) / length, 0, 1)
            for side, (at, own) in enumerate(zip(start, edge.sides(end))):
                res[side if end == sign else 1 - side] += (at - own) * (1 - u * u * (3 - 2 * u))
    return res[0], res[1]


def caps(ends: list) -> list:
    """Am Knoten rund, sonst fehlte zwischen zwei abknickenden Straßen außen eine Ecke; so weit, wie die schmalste dort reicht.
    ``ends``: Straßenenden (OSM-Knoten, Lage, kleinster Abstand zum Rand)."""
    least: dict = {}
    for n, p, r in ends:
        least[n] = (p, min(r, least[n][1]) if n in least else r)
    return [Point(p).buffer(r, quad_segs=8) for p, r in least.values()]


def _corners(area, strips: list, types: list, nodes: np.ndarray, scale: float) -> list:
    """Ausgerundete Ecken zwischen den Straßen: je Ecke der größte Bogen, der zu ihren beiden Straßen passt und nicht zu weit ausholt."""
    near, found = area.intersection(unary_union([Point(n).buffer(ROUND + 24, quad_segs=6) for n in nodes])), []
    grown = [s.buffer(0.05, quad_segs=1) for s in strips]
    islands = [h for g in parts(near) for h in map(Polygon, g.interiors) if h.buffer(-1.0).area >= ISLAND]
    largest, long = max(t.corner for t in types), any(t.corner >= ROUND for t in types) and len(strips) > 2
    for f in STEPS:
        r = ROUND * f * scale
        if r > largest * scale + 1e-6:
            continue
        u = near if r > 2 or not long else area          # auch die Spitze zwischen Fahrbahn und Rampe, weit hinter dem Knoten
        left = False
        for g in parts(u.buffer(r, quad_segs=8).buffer(-r, quad_segs=8).difference(u)):
            if g.area < 0.02 or any(g.intersection(h).area > 0.3 * g.area for h in found):
                continue
            left = True
            x = np.array(g.exterior.coords)
            apex = x[np.min(np.hypot(*(x[:, None] - nodes[None]).transpose(2, 0, 1)), axis=1).argmin()]
            touch = sorted(((g.boundary.intersection(s).length, k) for k, s in enumerate(grown) if s.intersects(g)), reverse=True)[:2]
            most = min((types[k].corner for _, k in touch), default=ROUND) * scale
            if r > most + 1e-6 or np.hypot(*(x - apex).T).max() > LONGEST * most + 0.1 or any(g.intersection(h).area > 0.7 * h.area for h in islands):
                continue
            # zwischen zwei Straßen, die nah aneinander vorbeilaufen, entstünde an jeder eine Spitze ohne zweite Straße
            if len(touch) < 2 or _into(g, grown[touch[0][1]]) @ _into(g, grown[touch[1][1]]) > math.cos(math.radians(10)):
                continue
            found.append(g)
        if not left and r > 2:               # alle Ecken haben ihren Bogen
            break
    return found


def _into(g, strip) -> np.ndarray:
    """Richtung vom Rand einer Straße in die Ecke g hinein, die an ihr liegt."""
    line = g.boundary.intersection(strip)
    line = max(getattr(line, "geoms", [line]), key=lambda q: q.length)
    a, b = np.array(line.coords[0]), np.array(line.coords[-1])
    n = np.array([a[1] - b[1], b[0] - a[0]])
    c = np.array(g.centroid.coords[0]) - (a + b) / 2
    return n * np.sign(n @ c) / max(np.hypot(*n), 1e-9)


def _shape(j: Junction, edges: list, scale: float, reach: float) -> list:
    """Fläche mit ausgerundeten Ecken und je Arm der Abstand vom Knoten, ab dem sein Querschnitt frei liegt."""
    taper = _taper(j, edges)
    strips, lines, ends = [], [], []
    for i, (k, s) in enumerate(j.arms):
        e = edges[k]
        far = min(reach, e.length)
        t = np.linspace(0, far, max(2, int(far) + 1))
        p, d = e.out(s, t)
        left, right = widths(e, k, s, t, taper)
        strips.append(band(p, d, left, right).simplify(0.002))
        ends.append((e.a if s > 0 else e.b, p[0, [0, 2]], min(left[0], right[0])))
        lines.append((t, p, d))
    inside = []
    for k in j.inner:
        e = edges[k]
        t = np.linspace(0, e.length, max(2, int(e.length) + 1))
        p, d = e.out(1, t)
        left, right = widths(e, k, 1, t, taper)
        inside.append(band(p, d, left, right).simplify(0.002))
        ends += [(n, p[z, [0, 2]], min(left[z], right[z])) for n, z in ((e.a, 0), (e.b, -1))]
    nodes = np.array([p[0, [0, 2]] for _, p, _ in lines] + [edges[k].out(s, 0.0)[0][0, [0, 2]] for k in j.inner for s in (1, -1)])
    used = [edges[k] for k, _ in j.arms] + [edges[k] for k in j.inner]
    u = unary_union(strips + inside + caps(ends))
    j.corners = _corners(u, strips + inside, [e.type for e in used], nodes, scale)
    u = unary_union([u, *(g.buffer(0.006, quad_segs=1) for g in j.corners)])
    holes = [Polygon(h) for g in parts(u) for h in g.interiors]
    j.area = unary_union([u, *(h for h in holes if h.buffer(-1.0).area < ISLAND)])
    cuts, j.stuck = [], set()
    ahead = [d[min(10, len(d) - 1), [0, 2]] / np.hypot(*d[min(10, len(d) - 1), [0, 2]]) for _, _, d in lines]
    for i, ((t, p, d), (k, s)) in enumerate(zip(lines, j.arms)):
        e = edges[k]
        left, right = e.sides(s)
        # die Gegenfahrbahn darf links bis dicht an die Fahrbahn reichen, dazwischen liegt kein Bankett
        facing = [m for m, (q, r) in enumerate(j.arms) if r != s and e.oneway and edges[q].oneway and ahead[i] @ ahead[m] > 0.9]
        others = unary_union([g for m, g in enumerate(strips) if m != i and m not in facing] + inside + j.corners)
        n = right_of(d[:, [0, 2]])
        q = p[:, [0, 2]]
        sections = shapely.linestrings(np.stack([q - n * (left + e.type.rim), q + n * (right + e.type.rim)], 1))
        free = shapely.distance(sections, others) > CLEAR + e.type.rim * 0.5
        if facing:
            paved = shapely.linestrings(np.stack([q - n * left, q + n * right], 1))
            free &= shapely.distance(paved, unary_union([strips[m] for m in facing])) > APART
        free &= t >= 1.0
        if (k, s) in taper:
            free &= t >= taper[k, s][1] + taper[k, s][2]
        first = next((m for m in range(len(t)) if free[m:m + STAYS + 1].all() and free[m]), None)
        if first is None:
            j.stuck.add(i)
        cuts.append(float(t[first] if first is not None else t[-1]))
    # Ecken, die erst hinter dem Ende eines Arms liegen, gehören nicht dazu
    for i, ((t, p, d), (k, s)) in enumerate(zip(lines, j.arms)):
        keep = t <= max(cuts[i], 1.0) + 0.01
        left, right = widths(edges[k], k, s, t, taper)
        end = band(p[keep], d[keep], left[keep], right[keep])
        j.corners = [g for g in j.corners if g.distance(strips[i]) > 0.05 or g.distance(end) < 0.05]
    return cuts


def _measure(j: Junction, edges: list, ends: dict) -> None:
    """Arme so lang wie nötig; reicht der Platz bis zur nächsten Kreuzung nicht, mit kleineren Ecken. ``ends``: Kreuzung am anderen Ende?"""
    reach = SIDE_BY_SIDE if sum(edges[k].oneway for k, _ in j.arms) > 1 or any(t.fork for t in _taper(j, edges).values()) else REACH
    for j.scale in SCALES:
        j.cuts = _shape(j, edges, j.scale, reach)
        if all(c <= edges[k].length / 2 if ends.get((k, -s)) else c <= edges[k].length - 3 for c, (k, s) in zip(j.cuts, j.arms)):
            break


def _swaps(j: Junction, edges: list) -> bool:
    """Wechselt eine Straße hier nur ihre Spuren? Liegen zwischen zwei Kreuzungen deren Linksabbieger hintereinander, entsteht hier für jede Richtung eine
    neue Spur; der Weg auf sie braucht Platz."""
    if len(j.arms) != 2 or j.inner:
        return False
    (e, s), (f, r) = ((edges[k], s) for k, s in j.arms)
    return e.name in MANY and f.name in MANY and _seen(f, s != r) != e.name


def find_junctions(edges: list, links: dict) -> list[Junction]:
    """Knoten gruppieren, bis sich keine zwei Kreuzungen mehr überschneiden."""
    owner = {n: n for e in edges for n in (e.a, e.b)}
    degree = collections.Counter(n for e in edges for n in (e.a, e.b))

    def root(n):
        while owner[n] != n:
            n = owner[n]
        return n

    js: dict = {}
    groups = collections.defaultdict(set)
    for n in owner:
        groups[n].add(n)

    def make(which):
        for r in which:
            js.pop(r, None)
            nodes = groups[r]
            if len(nodes) == 1 and (r in links or degree[r] < 2):       # glatter Übergang oder freies Ende
                continue
            js[r] = Junction()
            js[r].nodes = set(nodes)
        for k, e in enumerate(edges):
            a, b = root(e.a), root(e.b)
            if a == b and (e.a != e.b or e.swallowed) and (e.length < 60 or e.swallowed):
                if a in which and a in js:
                    js[a].inner.append(k)
                continue
            if a in which and a in js:
                js[a].arms.append((k, 1))
            if b in which and b in js:
                js[b].arms.append((k, -1))
        ends = {(k, s): True for j in js.values() for k, s in j.arms}
        for r in which:
            if r in js:
                _measure(js[r], edges, ends)

    make(set(groups))
    for _ in range(12):
        cut = {arm: c for j in js.values() for c, arm in zip(j.cuts, j.arms)}
        changed = set()
        for k, e in enumerate(edges):
            a, b = root(e.a), root(e.b)
            at_a, at_b = (k, 1) in cut, (k, -1) in cut
            if not at_a and not at_b or e.last or cut.get((k, 1), 0) + cut.get((k, -1), 0) <= e.length - (0.0 if at_a and at_b else 3.0):
                continue
            e.swallowed = True
            if a != b:
                owner[b] = a
                groups[a] |= groups.pop(b)
                js.pop(b, None)
            changed.add(a)
        if not changed:
            break
        make({root(n) for n in changed})
    at = {arm: (j, i) for j in js.values() for i, arm in enumerate(j.arms)}
    for j in js.values():
        j.stop = list(j.cuts)
    for (k, s), (j, i) in at.items():
        e = edges[k]
        want = APPROACH if turns_at(j, edges, (k, s)) is not None else OPENING - j.cuts[i] if _swaps(j, edges) else 0.0
        part = split(j, edges)
        if part and part[1] and part[0] == (k, s):
            want = max(want, OPENS + 4.0 - j.cuts[i])
        if want <= 0:
            continue
        other = at.get((k, -s))
        room = e.length - j.cuts[i] - (other[0].cuts[other[1]] if other else 0.0) - MIN_ROAD
        q = np.arange(j.cuts[i], j.cuts[i] + max(0.0, min(want, room)) + 1.0)
        flat = e.street.level[np.clip(((e.s0 + q if s > 0 else e.s1 - q) / e.street.total * (len(e.street.level) - 1)).astype(int), 0, len(e.street.level) - 1)] == 0
        more = len(q) if flat.all() else int(np.argmin(flat))                  # nicht auf Brücken und in Tunnel
        j.cuts[i] += max(0.0, min(want, room, more - 2.0))
    for k, e in enumerate(edges):
        for s in (1, -1):
            if not e.template and (k, s) in at and (k, -s) not in at:      # bis zum freien Ende
                j, i = at[k, s]
                j.cuts[i] = e.length
                j.open.add(i)
        if (k, 1) in at and (k, -1) in at:
            (ja, ia), (jb, ib) = at[k, 1], at[k, -1]
            rest = e.length - ja.cuts[ia] - jb.cuts[ib]
            border = next(((z, i, v - e.s0) for z, span in enumerate(e.street.spans) for i, v in enumerate(span[:2]) if e.s0 + 1 < v < e.s1 - 1), None)
            if border and ja.stop[ia] + jb.stop[ib] <= e.length:                # Widerlager oder Portal: genau dort wechselt das Prefab
                z, i, at_ = border
                ja.cuts[ia] = min(max(at_, ja.stop[ia]), e.length - jb.stop[ib])
                jb.cuts[ib] = e.length - ja.cuts[ia]
            elif 0 <= rest < (MIN_ROAD if e.template else math.inf):      # zu kurz für eine Straße oder ohne Vorlage: beide Prefabs treffen sich in der Mitte
                ja.cuts[ia] += rest / 2
                jb.cuts[ib] = e.length - ja.cuts[ia]
    for j in js.values():
        on = {(id(e.street), z) for k, s in j.arms for e in (edges[k],) for z, (a, b, _) in enumerate(e.street.spans) if a - 0.01 <= (e.s0 if s > 0 else e.s1) <= b + 0.01}
        if len(on) == 1 and not j.inner and all(edges[k].street is edges[j.arms[0][0]].street for k, _ in j.arms):
            street, z = edges[j.arms[0][0]].street, next(iter(on))[1]
            if all(street.spans[z][0] - 0.01 <= (edges[k].s0 if s > 0 else edges[k].s1) <= street.spans[z][1] + 0.01 for k, s in j.arms):
                j.span = street, z, street.spans[z][2]
    return list(js.values())
