# SPDX-License-Identifier: GPL-3.0-or-later
"""Ampeln an Kreuzungen: wo wer hält, wer zusammen grün hat und wo die Masten stehen.

Gemessen an den deutschen Kreuzungen des Spiels: Der Mast steht an der Haltlinie, rund 3,7 m rechts der Mitte der rechten Spur und damit knapp neben der
Fahrbahn; jede Kurve, die an der Haltlinie beginnt, trägt die Nummer der Ampel. Die Nummer wählt im Profil (Writer, Signals.cs) Modell und Phase. Es gibt
mindestens zwei Phasen: die wichtigere Straße und die, die sie kreuzen. Hat eine Zufahrt eine eigene Spur nur für Linksabbieger und kommt ihr Verkehr entgegen, bekommt
diese Spur eine eigene Ampel mit Pfeil und eine eigene Phase, in der der Gegenverkehr hält. Sonst wartet, wer links abbiegt, den Gegenverkehr ab.
"""
from __future__ import annotations

import collections
import heapq
from dataclasses import dataclass

import numpy as np
import shapely
from shapely.geometry import LineString, Point
from shapely.ops import unary_union

from .junctions import turns_on
from .road_types import SOLID, TYPES
from .turn_lanes import left_only

REACH = 30.0                 # höchstens so weit vor ihrer Kreuzung ist eine Ampel in OSM eingetragen (m)
ACROSS = 40.0                # zwei Ampelknoten, die nicht weiter auseinander liegen, gehören zusammen: Zwischen ihnen hält niemand noch einmal (m)
BACK, MOST = 6.0, 45.0       # so weit vor der querenden Fahrbahn liegt die Haltlinie, höchstens so weit vor dem Knoten (m)
LEFT, AHEAD = 4, 6           # Nummern der Ampeln für Linksabbieger und für die übrigen Spuren daneben; +1 an der querenden Straße
BEHIND = 1.0                 # so weit dahinter steht der Mast für die Linksabbieger (m)
WIDE, POLE = 0.5, 0.7        # Breite der Haltlinie; so weit neben der Fahrbahn steht der Mast (m)


def signal_nodes(ways: list, lights: dict, scale: float) -> set:
    """OSM-Knoten der Kreuzungen mit Ampel. Oft steht ``highway=traffic_signals`` an ihnen selbst, sonst an den Haltlinien davor, dann gilt sie der nächsten
    Kreuzung. ``lights``: {Knoten: nur ein Überweg?}; eine Fußgängerampel neben einer Kreuzung regelt diese nicht."""
    arms, near = collections.Counter(), collections.defaultdict(list)
    for w in ways if lights else ():
        if TYPES[w["type"]].drive:
            for a, b, d in zip(w["refs"], w["refs"][1:], np.hypot(*np.diff(w["p"], axis=0).T)):
                for u, v in ((int(a), int(b)), (int(b), int(a))):
                    arms[u] += 1
                    near[u].append((v, float(d)))
    res = set()
    for light in set(lights) & set(near):
        heap, seen = [(0.0, light)], set()
        while heap:
            d, ref = heapq.heappop(heap)
            if arms[ref] > 2:
                res.add(ref)
                break
            if ref in seen or lights[light]:
                continue
            seen.add(ref)
            for to, size in near[ref]:
                if d + size <= REACH / scale:
                    heapq.heappush(heap, (d + size, to))
    return res


@dataclass
class Approach:
    """Zufahrt zu einer Ampel: auf ``band`` in Fahrtrichtung ``way``, Haltlinie bei ``s``."""
    band: object
    way: int
    s: float
    number: int = 0                      # der Ampel: Phase, + 2 mit Ausleger über mehreren Spuren; AHEAD …, wenn die Linksabbieger eine eigene haben
    left: int = 0                        # so viele Spuren links haben eine eigene Ampel

    @property
    def sides(self) -> tuple[float, float]:
        """Die Spuren, für die sie gilt, von der Mitte bis zum rechten Rand (Lage neben der Linie der Straße)."""
        t, s, b = self.band.edge.type, self.s, self.band
        lanes = t.lanes if self.way > 0 else t.back
        half = (abs(lanes[1] - lanes[0]) if len(lanes) > 1 else 2 * min(abs(lanes[0] - t.divider), 2.3) if t.back else 4.2) / 2
        rim = float(np.interp(s, b.s, b.right if self.way > 0 else b.left))
        end, start = lanes[-1] + half * self.way, lanes[0] - half * self.way
        # wo die Straße breiter oder schmaler wird, liegen ihre Linien woanders: von der Mittellinie bis zur Randlinie
        if t.back and t.lines:
            start = t.divider + float(np.ravel(b.drawn_apart(t.divider, b.before(np.array([s]))))[0])
        solid = max((x * self.way for x, _, dash in t.lines if dash == SOLID and x * self.way > 0), default=None)
        if solid is not None:
            line = rim - ((t.right if self.way > 0 else t.left) - solid) - 0.15
            if abs(line - abs(end)) < 2.5:
                return start, line * self.way
        return start, (min if self.way > 0 else max)(end, (rim - 0.15) * self.way)

    def light(self, p: np.ndarray) -> int:
        """Nummer der Ampel für die Spur an der Stelle p [x, z]."""
        if not self.left:
            return self.number
        lanes = np.array(self.band.edge.type.lanes if self.way > 0 else self.band.edge.type.back)
        return self.number - AHEAD + LEFT if np.abs(lanes - self.band.local(np.asarray(p)[None])[1][0]).argmin() < self.left else self.number

    @property
    def bar(self) -> LineString:
        a, b = self.sides
        return LineString(self.band.at(np.full(2, self.s), np.array([a - 1.0 * self.way, b + 1.0 * self.way])))


def approaches(shape) -> list[Approach]:
    """Zufahrten zu den Ampeln einer Kreuzung."""
    lit = shape.junction.nodes & set().union(*(b.edge.street.road.get("lights") or () for b in shape.bands))
    if not lit:
        return []
    # Zwischen zwei Ampelknoten kann die Straße unterteilt sein (Wechsel des Querschnitts, Anfang eines Gehwegs): Auch dort hält niemand
    near = collections.defaultdict(list)
    for b in shape.bands:
        if b.arm is None and b.edge.length < ACROSS:
            near[b.edge.a].append(b.edge.b)
            near[b.edge.b].append(b.edge.a)
    for n in [n for n in near if n < 0 and n not in lit]:
        part, rest = set(), [n]
        while rest:
            k = rest.pop()
            if k not in part and k not in lit:
                part.add(k)
                rest += near[k] if k < 0 else []
        if all(k < 0 for k in part) and len({m for k in part for m in near[k]} & lit) > 1:
            lit = lit | part
    res, group = [], {n: n for n in lit}
    inner = [b for b in shape.bands if b.arm is None and b.edge.a in lit and b.edge.b in lit and b.edge.length < ACROSS]
    for b in inner:
        old, new = group[b.edge.b], group[b.edge.a]
        group = {n: new if g == old else g for n, g in group.items()}
    heads = collections.defaultdict(list)
    for b in shape.bands:
        e = b.edge
        for node, way in ((e.b, 1), (e.a, -1)):
            # an Armen gibt es nur das Ende an der Kreuzung
            if node not in lit or b in inner or e.type.kind != "asphalt" or not (e.type.lanes if way > 0 else e.type.back) or e.street.road.get("closed") \
                    or b.arm is not None and b.sign != -way:
                continue
            at = e.s1 if way > 0 else e.s0
            others = unary_union([o.polygon for o in shape.bands if o is not b and node in (o.edge.a, o.edge.b) and o.edge.street is not e.street])
            room = min(MOST, e.length - 3.0 if b.arm is None else abs((b.s0 if way > 0 else b.s1) - at) - 3.0)
            if room < 2:
                continue
            a = Approach(b, way, at)
            d = 1.0
            while d < room - BACK:
                a.s = at - d * way
                if others.is_empty or a.bar.distance(others) > 0.5:
                    break
                d += 0.5
            a.s = at - min(d + BACK, room) * way
            res.append(a)
            heads[group[node]].append((a, b.d[b.tree.query(b.at(np.array([at]), 0.0))[1][0]][[0, 2]] * way))
    for g in heads.values():
        axis = min(g, key=lambda q: q[0].band.edge.number)[1]
        for a, d in g:
            lanes = a.band.edge.type.lanes if a.way > 0 else a.band.edge.type.back
            a.number = int(abs(axis @ d) < 0.7 * np.hypot(*axis) * np.hypot(*d)) + 2 * (len(lanes) > 1)
            own = turns_on(a.band.edge, a.way)
            d = d / np.hypot(*d)
            if own and len(own) == len(lanes) and 0 < left_only(own) < len(lanes) and any(d @ e < -0.7 * np.hypot(*e) for b, e in g if b is not a) \
                    and _turns_left(shape, lit, a, d):
                a.left, a.number = left_only(own), a.number % 2 + AHEAD
    return res


def _turns_left(shape, lit: set, a: Approach, d: np.ndarray) -> bool:
    """Führt an der Kreuzung eine andere Straße nach links weiter? ``d``: Richtung der Zufahrt."""
    for b in shape.bands:
        e = b.edge
        if e.street is a.band.edge.street or not e.type.drive or e.a in lit and e.b in lit:      # auch keine Verbindung zwischen zwei Fahrbahnen
            continue
        for node, way in ((e.a, 1), (e.b, -1)):
            if node in lit and (e.type.lanes if way > 0 else e.type.back):
                out = e.out(way, min(20.0, e.length))[1][0, [0, 2]]
                if (d[0] * out[1] - d[1] * out[0]) < -0.5 * np.hypot(*out):
                    return True
    return False


def poles(shape, found: list[Approach]) -> list[dict]:
    """Masten: Nummer der Ampel, Ort [x, y, z] und Richtung der Fahrt dort."""
    res = []
    for a in found:
        b, s = a.band, np.array([a.s])
        rim = float(np.interp(a.s, b.s, b.right if a.way > 0 else b.left))
        for aside in np.arange(POLE, 12.0, 0.5):             # neben einer weiteren Fahrbahn erst hinter ihr oder auf der Insel dazwischen
            p = b.at(s, (rim + aside) * a.way)[0]
            if not shape.polygon.buffer(0.3).intersects(Point(p)):
                break
        else:
            p = b.at(s, (rim + POLE) * a.way)[0]
        edge = np.array(shapely.shortest_line(shape.polygon, Point(p)).coords[0])[None]
        q = b.at(np.array([a.s - 0.5 * a.way, a.s + 0.5 * a.way]), 0.0)
        y = shape.y(q)
        d = np.array([q[1, 0] - q[0, 0], 0.0, q[1, 1] - q[0, 1]])
        d = d / np.linalg.norm(d)
        res.append({"id": a.number, "position": [float(p[0]), float(shape.y(edge)[0]), float(p[1])], "direction": d.round(5).tolist()})
        if a.left:
            at = np.array([p[0], float(shape.y(edge)[0]), p[1]]) + d * BEHIND
            res.append({"id": a.number - AHEAD + LEFT, "position": at.tolist(), "direction": d.round(5).tolist()})
    return res


def bars(shape, found: list[Approach], lift: float) -> tuple | None:
    """Haltlinien (Punkte [x, y, z, u, v], Dreiecke)."""
    verts, tris = [], []
    for a in found:
        x = np.linspace(*a.sides, 8)
        o = len(verts)
        for d in (0.0, WIDE):
            q = a.band.at(np.full(len(x), a.s - d * a.way), x)
            verts += np.column_stack([q[:, 0], shape.y(q) + lift, q[:, 1], np.full(len(x), 0.031), np.full(len(x), 0.2)]).tolist()
        for i in range(o, o + len(x) - 1):
            n = len(x)
            tris += [[i, i + 1, i + n + 1], [i, i + n + 1, i + n]]
    return (np.array(verts), np.array(tris, int)) if tris else None
