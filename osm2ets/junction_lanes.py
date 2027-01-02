# SPDX-License-Identifier: GPL-3.0-or-later
"""Verkehr in einer Kreuzung: Fahrlinien, ihre Verbindungen, das Netz fürs Navi und die Stellen, an denen sie sich treffen (.ppd).

Erlaubte Wege (Einbahnstraßen, Abbiegeverbote, Straße für Straße durch die inneren Straßen gesucht), die Spurwahl beim Abbiegen und die
Regel, dass keine Spur ohne Anschluss bleibt, stammen von mattpadge (https://github.com/ffcro3),
https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a

Jede Fahrlinie folgt der Mitte ihrer Spur auf der Straße, aus der sie kommt, und geht in einem Bogen auf die nächste über. Geradeaus
führt jede Spur auf die, die neben oder vor ihr liegt; so verteilen sich auch an Anschlussstellen die Spuren von selbst. Alle Kurven liegen
auf der Fläche der Kreuzung (Hermite wie im Spiel: Tangenten so lang wie die Kurve).
"""
from __future__ import annotations

import collections
import heapq
import math

import numpy as np
import shapely
from scipy.spatial import cKDTree
from shapely.geometry import LineString

from .junction_shape import Mouth, Shape
from .junctions import MAX_NODES, OPENS, barred, ends_at, lane_ramp, split, turns_at, turns_on
from .signals import approaches
from .street import right_of
from .turn_lanes import exits, lane_pairs, leads

STRAIGHT = 35.0                     # bis zu diesem Winkel (Grad) geht es geradeaus
STUB = 1.0                          # gemeinsames Stück aller Wege an einem Knoten (m)
NEXT_LANE = 3.4                     # so weit seitlich (m) darf die Spur liegen, auf der es geradeaus weitergeht
ASTRAY = 50.0                       # wer stärker abbiegt (Grad), setzt keine Spur der anderen Straße fort
SECOND_LANE = 5.5                   # ebenso, wenn es nur dort geradeaus weitergeht und dort mehr oder weniger Spuren sind
MAX_LINKS, MAX_PARTS = 4, 7         # Nachfolger je Kurve; Kurven je Weg (eine Verbindung im Navi-Netz fasst acht, die letzte ist das Stück am Knoten)
OFF, STEEP = 0.05, 0.04             # größte Abweichung einer Kurve von der Spurmitte und von der Fahrbahn (m)
ASIDE = 0.3                         # so weit neben der Fahrbahn (m) lässt eine Verbindung sich verschmerzen
MAX_CONFLICTS = 176                 # mehr Kreuzungspunkte hat kein Prefab des Spiels
AWAY, ONWARD = 8.0, 20.0            # so weit hinter dem Knoten zählt die Richtung, in die man abbiegt (m); bis zu diesem Winkel geht es auf der Straße weiter (Grad)
LATER = 10.0                 # so viel weiter hinten liegt ein zweiter Abzweig mindestens (m)
NO_BLINKER, RIGHT, LEFT = 0, 2, 4   # Werte wie in der .ppd


def angle(a, b) -> float:
    """Drehung von Richtung a nach b in Grad, rechts positiv."""
    return math.degrees(math.atan2(a[0] * b[1] - a[1] * b[0], a @ b))


def hermite(p0, d0, p1, d1, size: float, t: np.ndarray) -> np.ndarray:
    t = t[:, None]
    return (2 * t**3 - 3 * t**2 + 1) * p0 + (t**3 - 2 * t**2 + t) * d0 * size + (3 * t**2 - 2 * t**3) * p1 + (t**3 - t**2) * d1 * size


def curve(p0, d0, p1, d1) -> tuple[np.ndarray, float]:
    """Kurve des Spiels zwischen zwei Punkten: Punkte darauf und ihre Länge."""
    size, t = float(np.linalg.norm(p1 - p0)), np.linspace(0, 1, 17)
    for _ in range(5):
        c = hermite(p0, d0, p1, d1, size, t)
        size = float(np.linalg.norm(np.diff(c, axis=0), axis=1).sum())
    return c, size


# ---- erlaubte Wege (mattpadge) -------------------------------------------------------------------------------------------

class Ways:
    """Wege durch die inneren Straßen einer Kreuzung."""

    def __init__(self, shape: Shape):
        self.edges = {id(b.edge): b.edge for b in shape.bands}
        self.next, self.every = collections.defaultdict(list), collections.defaultdict(list)         # erlaubte Richtungen, alle
        for e in (b.edge for b in shape.bands if b.arm is None):
            for a, to, s in ((e.a, e.b, 1), (e.b, e.a, -1)):
                self.every[a].append((to, e.length, e, s))
                if s > 0 or not e.oneway:
                    self.next[a].append((to, e.length, e, s))
        self.ruled = any(e.rules for e in self.edges.values())

    @staticmethod
    def first(e, s):                    # (Knoten, nächster Knoten) am Anfang der Straße
        return (e.a, e.after_a) if s > 0 else (e.b, e.before_b)

    @classmethod
    def last(cls, e, s):                # (Knoten davor, Knoten) an ihrem Ende
        return cls.first(e, -s)[::-1]

    def allowed(self, way, new) -> bool:
        for i, (e, s) in enumerate(way):
            for arrival, only, inner, to in e.rules:
                if arrival != self.last(e, s):
                    continue
                hit = self.first(*new) in to
                if inner is None:
                    if i == len(way) - 1 and hit != only:
                        return False
                elif i < len(way) - 1 and self.first(*way[i + 1]) in inner and self.first(*new)[0] in {a for a, _ in to} \
                        and self.first(*new) not in inner and hit != only:
                    return False
        return True

    def find(self, mi: Mouth, mo: Mouth, rules: bool = True, oneway: bool = True, least: int = 0):
        """Innere Straßen zwischen zwei Armen [(Straße, Richtung)], mindestens ``least``; None: kein (erlaubter) Weg. Auch gegen Verbote und Einbahnstraßen:
        ``rules``, ``oneway`` falsch."""
        goal, heap, seen, n = (mo.edge, mo.sign), [(0.0, 0, ((mi.edge, -mi.sign),))], set(), 0
        rules = rules and self.ruled
        while heap:
            size, _, way = heapq.heappop(heap)
            here = self.last(*way[-1])[1]
            if len(way) > least and here == self.first(*goal)[0] and not barred(way[-1][0], mo.edge) and (not rules or self.allowed(way, goal)):
                return list(way[1:])
            key = (id(way[-1][0]), way[-1][1])
            if key in seen and len(way) > 1:
                continue
            seen.add(key)
            for _, w, e, s in (self.next if oneway else self.every)[here]:
                if (e is not way[-1][0] or s != -way[-1][1]) and (id(e), s) not in seen and not barred(way[-1][0], e) and (not rules or self.allowed(way, (e, s))):
                    n += 1
                    heapq.heappush(heap, (size + w, n, way + ((e, s),)))
        return None


# ---- Spuren --------------------------------------------------------------------------------------------------------------

def lanes_of(mouth: Mouth) -> tuple[list, list]:
    """Spuren in die Kreuzung hinein und hinaus: Abstand nach rechts in Fahrtrichtung, von links nach rechts."""
    e = mouth.edge
    along, against = list(e.type.lanes), [] if e.oneway else [-x for x in e.type.back]
    return (against, along) if mouth.sign > 0 else (along, against)


class Rail:
    """Mitte einer Spur auf einer Straße, alle 0,5 m; davor und dahinter gerade verlängert."""
    BEYOND = 14.0

    def __init__(self, edge, s0: float, s1: float, side):
        """Von s0 bis s1 auf der Linie der Straße (auch rückwärts), ``side`` m (oder je Stelle) rechts in Fahrtrichtung."""
        n = max(2, int(abs(s1 - s0) / 0.5) + 1)
        s = np.linspace(s0, s1, n)
        p, d = edge.street.at(s)
        d = d[:, [0, 2]] * (1 if s1 >= s0 else -1)
        q = p[:, [0, 2]] + right_of(d) * np.broadcast_to(side(s) if callable(side) else side, n)[:, None]
        t = d / np.maximum(np.hypot(*d.T), 1e-9)[:, None]
        k = np.arange(0.5, self.BEYOND, 0.5)[:, None]
        self.p = np.vstack([q[0] - k[::-1] * t[0], q, q[-1] + k * t[-1]])
        step = np.hypot(*np.diff(self.p, axis=0).T)
        self.s = np.concatenate([[0.0], np.cumsum(step)])
        self.s -= self.s[len(k)]
        self.length = float(self.s[len(k) + n - 1])

    def at(self, s: float) -> tuple[np.ndarray, np.ndarray]:
        def f(v):
            return np.array([np.interp(v, self.s, self.p[:, 0]), np.interp(v, self.s, self.p[:, 1])])
        d = f(s + 0.4) - f(s - 0.4)
        return f(s), d / max(np.hypot(*d), 1e-9)


def _meet(a: Rail, b: Rail) -> tuple[float, float] | None:
    """Schnitt zweier Spuren (Wege auf beiden), dem Übergang am nächsten."""
    p, q = a.p[:-1, None], b.p[None, :-1]
    r, s = np.diff(a.p, axis=0)[:, None], np.diff(b.p, axis=0)[None]
    den = r[..., 0] * s[..., 1] - r[..., 1] * s[..., 0]
    w = q - p
    with np.errstate(divide="ignore", invalid="ignore"):
        t = (w[..., 0] * s[..., 1] - w[..., 1] * s[..., 0]) / den
        u = (w[..., 0] * r[..., 1] - w[..., 1] * r[..., 0]) / den
    i, j = np.nonzero((t >= 0) & (t <= 1) & (u >= 0) & (u <= 1))
    if not len(i):
        return None
    sa = a.s[i] + t[i, j] * np.diff(a.s)[i]
    sb = b.s[j] + u[i, j] * np.diff(b.s)[j]
    k = int((np.abs(a.length - sa) + np.abs(sb)).argmin())
    return float(sa[k]), float(sb[k])


def _path(rails: list, radius: float) -> list:
    """Weg über mehrere Spuren: Liste von Punktfolgen; wo zwei sich schneiden, ein Bogen, sonst ein sanfter Spurwechsel.
    Rückgabe: [(Punkt, Richtung)] an den Stützstellen und dazwischen je die Punkte der Spur oder None für einen Bogen."""
    cuts = []                                # je Übergang: bis wohin die eine, ab wo die andere Spur gilt
    for k, (a, b) in enumerate(zip(rails, rails[1:])):
        # innere Straßen teilen sich die Übergänge an beiden Enden
        room_a = a.length - STUB if k == 0 else a.length / 2
        room_b = b.length - STUB if k == len(rails) - 2 else b.length / 2
        hit = _meet(a, b)
        bend = 0.0
        if hit:
            bend = abs(angle(a.at(hit[0])[1], b.at(hit[1])[1]))
        if hit and 12 < bend < 170:
            want = max(3.0, radius * math.tan(math.radians(min(bend, 150)) / 2))
            x, y = hit
            ta, tb = min(want, x - (a.length - room_a)), min(want, room_b - y)
            ta, tb = min(ta, 2 * max(tb, 1.0)), min(tb, 2 * max(ta, 1.0))
            if ta > 0.5 and tb > 0.5:
                cuts.append((x - ta, y + tb))
                continue
        gap = float(np.hypot(*(a.at(a.length)[0] - b.at(0.0)[0])))
        need = max(2.0, 5.0 * gap, min(8.0, 40.0 * gap))         # auch ein kleiner Versatz ohne Ruck
        cuts.append((a.length - min(need / 2, room_a), min(need / 2, room_b)))
    pieces = []
    for k, r in enumerate(rails):
        lo = STUB if k == 0 else cuts[k - 1][1]
        hi = r.length - STUB if k == len(rails) - 1 else cuts[k][0]
        pieces.append((r, lo, hi))
    return pieces


class Traffic:
    """Alle Kurven einer Kreuzung."""

    def __init__(self, shape: Shape):
        self.shape = shape
        self.curves: list = []
        # Zufahrten an der Autobahn berühren nur die Fläche
        order = [i for i in shape.order if not self._closed(shape, shape.mouths[i])] or shape.order
        if len(order) > MAX_NODES:           # die kleineren berühren nur die Fläche; eine Straße hinein und eine hinaus muss bleiben
            rank = sorted(order, key=lambda i: (shape.mouths[i].edge.type.kind != "asphalt", shape.mouths[i].edge.number))
            for hinein in (0, 1):
                if not any(lanes_of(shape.mouths[i])[hinein] for i in rank[:MAX_NODES]):
                    first = next((i for i in rank if lanes_of(shape.mouths[i])[hinein]), None)
                    rank = rank if first is None else [first] + [i for i in rank if i != first]
            order = [i for i in order if i in rank[:MAX_NODES]]
        self.nodes = [shape.mouths[i] for i in order]
        self.lanes = [{"in": [], "out": []} for _ in self.nodes]
        self.links: list = []                # (Kurve hinein, Arm, Spur, Arm, Spur, [Kurven ... Kurve hinaus])
        main = min(m.edge.number for m in self.nodes)
        self.main = {i for i, m in enumerate(self.nodes) if m.edge.number == main}
        if len(self.main) == 1:              # die wichtigste Straße endet hier: ihre beste Fortsetzung hat mit ihr Vorfahrt
            i, = self.main
            on = [(abs(angle(-m.out, self.nodes[i].out)), k) for k, m in enumerate(self.nodes) if k != i]
            if on and min(on)[0] < STRAIGHT:
                self.main.add(min(on)[1])
        self.lights = approaches(shape)
        self._stubs()
        self._connect()
        self._navigation()
        self._conflicts()

    @staticmethod
    def _closed(shape: Shape, m: Mouth) -> bool:
        node = m.edge.a if m.sign > 0 else m.edge.b
        if m.edge.street.road.get("closed"):         # gesperrt: kein Verkehr hinein, außer alle sind es
            return not all(b.edge.street.road.get("closed") for b in shape.bands)
        return m.edge.street.road["highway"] != "motorway" and any(node in (b.edge.a, b.edge.b) and not b.edge.street.road.get("closed") and barred(m.edge, b.edge) for b in shape.bands)

    def turns(self, i: int) -> tuple | None:
        """Richtungen der Spuren an einem Arm aus ``turn:lanes``."""
        j = self.shape.junction
        return turns_at(j, self.shape.edges_, j.arms[self.nodes[i].arm])

    def ways(self) -> list:
        """Alle Wege: (Punkte [x, y, z], Belag der ersten, Belag der letzten Straße)."""
        return [(np.vstack([self.curves[c]["path"] for c in (start, *ids)]), self.nodes[i].edge.type.kind, self.nodes[o].edge.type.kind)
                for start, i, _, o, _, ids in self.links]

    # ---- Kurven ----------------------------------------------------------------------------------------------------------

    def _lift(self, p: np.ndarray, d: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Punkt und Richtung [x, z] auf die Fläche der Kreuzung legen."""
        y = self.shape.y(np.vstack([p, p - d * 0.5, p + d * 0.5]))
        v = np.array([d[0], y[2] - y[1], d[1]])
        return np.array([p[0], y[0], p[1]]), v / np.linalg.norm(v)

    def _add(self, p0, d0, p1, d1, **more) -> int:
        c, size = curve(p0, d0, p1, d1)
        self.curves.append({"p0": p0, "d0": d0, "p1": p1, "d1": d1, "length": size, "next": [], "previous": [], "leads": [0, 0, 0, 0],
                            "nav_node": 0, "blinker": NO_BLINKER, "priority": 0, "path": c, **more})
        return len(self.curves) - 1

    def _chain(self, *ids) -> None:
        for a, b in zip(ids, ids[1:]):
            self.curves[a]["next"].append(b)
            self.curves[b]["previous"].append(a)

    def _stubs(self) -> None:
        """Je Spur an jedem Knoten ein kurzes Stück, das alle ihre Wege teilen; es liegt genau auf der Straße dahinter."""
        for i, m in enumerate(self.nodes):
            into, out = lanes_of(m)
            inward = -m.slope
            for x in into:
                q = np.array([m.p[0], m.p[1], m.p[2]]) + np.array([-m.across[0], 0, -m.across[1]]) * x
                p1, d1 = self._lift((q + inward * STUB)[[0, 2]], -m.out)
                self.lanes[i]["in"].append(self._add(q, inward, p1, d1))
            for x in out:
                q = np.array([m.p[0], m.p[1], m.p[2]]) + np.array([m.across[0], 0, m.across[1]]) * x
                p0, d0 = self._lift((q + inward * STUB)[[0, 2]], m.out)
                self.lanes[i]["out"].append(self._add(p0, d0, q, m.slope))

    def _rails(self, i: int, li: int, way: list, o: int, lo: int, shortest: float) -> list:
        """Spuren eines Wegs: auf dem ersten Arm, auf den inneren Straßen ab ``shortest`` Metern, auf dem letzten Arm."""
        res = []
        m, n = self.nodes[i], self.nodes[o]
        x, y = lanes_of(m)[0][li], lanes_of(n)[1][lo]
        cut = self._cut(m)
        res.append(Rail(m.edge, *((m.edge.s0 + cut, m.edge.s0) if m.sign > 0 else (m.edge.s1 - cut, m.edge.s1)), self._lane(m, x, y, n, False)))
        shown = turns_on(m.edge, -m.sign)
        arrow = shown[li] if shown and len(shown) == len(lanes_of(m)[0]) else None
        for z, (e, s) in enumerate(way):
            if e.street is not m.edge.street:
                arrow = None
            if e.length < shortest:          # kurze Verbindungen schneidet der Bogen
                continue
            own = self._inner_lane(e, s, [*way[z + 1:], (n.edge, n.sign)], lo, arrow)
            res.append(Rail(e, *((e.s0, e.s1) if s > 0 else (e.s1, e.s0)), self._drift(e, s, own) or own))
        cut = self._cut(n)
        res.append(Rail(n.edge, *((n.edge.s0, n.edge.s0 + cut) if n.sign > 0 else (n.edge.s1, n.edge.s1 - cut)), self._lane(n, y, x, m, True)))
        return res

    @staticmethod
    def _inner_lane(e, s: int, rest: list, lo: int, arrow=None) -> float:
        """Spur, auf der ein Weg eine innere Straße entlangläuft: dieselbe Nummer wie auf dem letzten Arm oder die nächste, die in seine Richtung führt
        (``turn:lanes``). ``rest``: die Straßen danach [(Straße, Richtung)], ``arrow``: die Pfeile der Spur, auf der er auf dieser Straße ankommt; er bleibt
        unter ihnen, wenn sie geradeaus führen, auch wenn er hinter der Kreuzung abbiegt, oder dorthin, wo er die Straße verlässt."""
        side = (e.type.lanes if s > 0 else [-x for x in e.type.back]) or (0.0,)
        k, lanes = min(len(side) - 1, lo), turns_on(e, s)
        if lanes and len(lanes) == len(side):
            here, turn, leaves = (e, s), None, 0.0
            for f, r in rest:                # bis der Weg die Straße verlässt (:func:`_departure`) oder dort schon die nächste Angabe gilt
                ahead = -here[0].out(-here[1], 0.0)[1][0, [0, 2]]
                g = angle(ahead, f.out(r, min(AWAY, f.length))[1][0, [0, 2]])
                if f.street is not e.street and abs(g) > ONWARD:
                    leaves, turn = g, g if turn is None else turn
                    break
                if f.street is e.street and turns_on(f, r, False) not in (None, lanes):
                    turn = 0.0 if turn is None else turn
                here = f, r
            turn = turn or 0.0
            same = [i for i, lane in enumerate(lanes) if lane and lane & arrow] if arrow and (leads(arrow, 0.0) or leads(arrow, leaves)) else []
            k = min([i for i in same or range(len(lanes)) if leads(lanes[i], turn)] or same, key=lambda i: abs(i - k), default=k)
        return side[k]

    def _drift(self, e, s: int, own: float):
        """Seitliche Lage einer Spur in Richtung ``s``, die von einer Linksabbiegespur wegführt oder zu ihr hin (junctions._straight_on); None, wenn dort
        keine liegt."""
        tapers = [(way, t) for b in self.shape.bands if b.edge is e for way in (s, -s) for t in (b.taper.get((b.number, way)),) if t and t.drift]
        if not tapers:
            return None

        def side(at):
            return own + sum(t.drift[way != s] * t.left(np.abs(at - (e.s0 if way > 0 else e.s1))) for way, t in tapers)
        return side

    def _lane(self, m: Mouth, own: float, other: float, n: Mouth, leaving: bool):
        """Seitliche Lage einer Spur auf einem Arm; verzieht sich dort die Breite, beginnt sie am Knoten auf der Spur davor."""
        taper = next(b.taper.get((b.number, b.sign)) for b in self.shape.bands if b.arm == m.arm)
        part = split(self.shape.junction, self.shape.edges_)
        opens = bool(part and part[1] and leaving and part[0] == self.shape.junction.arms[m.arm])
        if (taper is None or taper.length < 1) and not opens:
            return own
        if taper and taper.drift:
            return self._drift(m.edge, m.sign if leaving else -m.sign, own)
        out = [x.edge.out(x.sign, 0.0)[1][0, [0, 2]] if part else x.out for x in (m, n)]         # hinter einer Aufteilung kann eine Kurve folgen
        if abs(angle(-out[0], out[1])) > ASTRAY:                            # wer abbiegt, kommt auf seiner Spur
            return own
        # Äste einer Gabelung beginnen am Knoten neben ihrem Stamm, schon auf dessen Spur: von dort aus zählen
        (p, d), q = m.edge.out(m.sign, 0.0), n.edge.out(n.sign, 0.0)[0]
        shift = (p[0, [0, 2]] - q[0, [0, 2]]) @ right_of(d[0, [0, 2]]) * (m.sign if m.edge.oneway else 1 if leaving else -1)
        if abs(shift) > 8:
            return own
        other -= shift
        if part and part[1] and not leaving and m.edge.oneway and other < own - 1:       # erst hinter dem Knoten
            return own
        if opens and own > other - 1:            # nur wer nach links hinüber muss
            return own

        def side(s):
            u = np.clip(np.abs(s - (m.edge.s0 if m.sign > 0 else m.edge.s1)) / (OPENS if opens else taper[1] + taper[2]), 0, 1)
            return other + (own - other) * u * u * (3 - 2 * u)
        return side

    def _cut(self, m: Mouth) -> float:
        return float(min(self.shape.junction.cuts[m.arm], m.edge.length))

    def _fit(self, rail: Rail, lo: float, hi: float) -> list:
        """Stützstellen auf einer Spur, zwischen denen die Kurven dicht genug an ihr und an der Fahrbahn bleiben."""
        stops, at = [lo], lo
        while at < hi - 0.05:
            size = hi - at
            while size > 2.5:
                (p0, d0), (p1, d1) = self._lift(*rail.at(at)), self._lift(*rail.at(at + size))
                c, _ = curve(p0, d0, p1, d1)
                want = np.array([rail.at(at + size * u)[0] for u in np.linspace(0, 1, 9)])
                off = float(shapely.distance(LineString(c[:, [0, 2]]), shapely.points(want)).max())
                high = np.abs(self.shape.y(c[:, [0, 2]]) - c[:, 1]).max()
                if off < OFF and high < STEEP:
                    break
                size *= 0.7
            at = min(hi, at + size)
            if hi - at < 1.0:
                at = hi
            stops.append(at)
        return stops

    def _stops(self, i: int, li: int, rails: list, o: int, lo: int, radius: float) -> list:
        """Stützstellen eines Wegs von Stück zu Stück an beiden Knoten: [(Punkt, Richtung)]."""
        entry, leave = self.curves[self.lanes[i]["in"][li]], self.curves[self.lanes[o]["out"][lo]]
        stops = []
        for rail, a, b in _path(rails, radius):
            stops += [self._lift(*rail.at(s)) for s in (self._fit(rail, a, b) if b - a > 0.3 else [(a + b) / 2])]
        last = leave["p0"], leave["d0"]
        clean = [(entry["p1"], entry["d1"])]
        for p, d in stops:                   # zu kurze Stücke zusammenfassen
            if np.linalg.norm(p - clean[-1][0]) > 0.8 and np.linalg.norm(p - last[0]) > 0.8:
                clean.append((p, d))
        clean.append(last)
        full = []
        for a, b in zip(clean, clean[1:]):   # enge Bögen in zwei Kurven
            full.append(a)
            if abs(angle(a[1][[0, 2]], b[1][[0, 2]])) > 100:
                full.append(self._halfway(a, b))
        full.append(clean[-1])
        while len(full) - 1 > MAX_PARTS:     # zu viele: Die entfällt, ohne die sich der Weg am wenigsten ändert
            def change(k):
                old = LineString(np.vstack([curve(*full[k - 1], *full[k])[0], curve(*full[k], *full[k + 1])[0]])[:, [0, 2]])
                return shapely.distance(old, shapely.points(curve(*full[k - 1], *full[k + 1])[0][:, [0, 2]])).max()
            del full[min(range(1, len(full) - 1), key=change)]
        return full

    def _link(self, i: int, li: int, way: list, o: int, lo: int, turn: float, needed: bool = False) -> bool:
        """Kurven von einer Spur hinein zu einer hinaus. Führt kein Weg über die Fahrbahn, entfällt die Verbindung (falsch), wenn sie nicht nötig ist."""
        m, n = self.nodes[i], self.nodes[o]
        radius = min(m.edge.type.corner, n.edge.type.corner) + (2 if turn > 0 else 4)
        best = None
        for share, shortest in ((1.0, 8.0), (0.7, 8.0), (1.0, 3.0), (0.6, 3.0), (0.4, 8.0), (0.35, 1.0)) if way else ((1.0, 8.0), (0.7, 8.0), (0.5, 8.0), (0.35, 8.0)):
            stops = self._stops(i, li, self._rails(i, li, way, o, lo, shortest), o, lo, radius * share)
            path = np.vstack([curve(*a, *b)[0] for a, b in zip(stops, stops[1:])])
            off = float(shapely.distance(self.shape.polygon, shapely.points(path[:, [0, 2]])).max())
            if best is None or off < best[0] - 0.02:
                best = off, stops
            if off < 0.05:                   # der weiteste Bogen, der auf der Fahrbahn bleibt
                break
        off, full = best
        if off > ASIDE and not needed:
            return False
        full, held = self._held(full, [(m.edge, -m.sign), *way])
        straight = abs(turn) < STRAIGHT
        main = (i in self.main) + (o in self.main)
        priority = 12 if main == 2 else (11 if turn > 0 else 10) if i in self.main else 6 if straight else 5 if turn > 0 else 4
        ids = [self._add(*a, *b, leads=[1 << o, 1 << lo, 1 << i, 1 << li], nav_node=o, priority=priority,
                         blinker=NO_BLINKER if straight and main != 1 else RIGHT if turn > 0 else LEFT) for a, b in zip(full, full[1:])]
        if held:
            self.curves[ids[held[0]]]["light"] = held[1]
        ce, cs = self.lanes[i]["in"][li], self.lanes[o]["out"][lo]
        self._chain(ce, *ids, cs)
        self.links.append((ce, i, li, o, lo, [*ids, cs]))
        return True

    def _held(self, full: list, way: list) -> tuple[list, tuple | None]:
        """Teilt den Weg an der ersten Haltlinie, über die er führt: Die Kurve dahinter trägt die Nummer der Ampel. Rückgabe: Stützstellen, (Nummer dieser Kurve,
        Nummer der Ampel)."""
        light = next((a for e, s in way for a in self.lights if a.band.edge is e and a.way == s), None)
        if light is None:
            return full, None
        bar = light.bar
        for k, (a, b) in enumerate(zip(full, full[1:])):
            c, size = curve(*a, *b)
            line = LineString(c[:, [0, 2]])
            hit = line.intersection(bar)
            if hit.is_empty:
                continue
            at = line.project(hit if hit.geom_type == "Point" else hit.centroid)
            spot = np.array(line.interpolate(at).coords[0])
            if at < 0.8 or line.length - at < 0.8:          # dort beginnt schon eine Kurve
                k += at >= 0.8
                return full, (k, light.light(spot)) if k < len(full) - 1 else None
            fine = np.linspace(0, 1, 101)
            p = hermite(a[0], a[1], b[0], b[1], size, fine)
            i = int(np.clip(np.searchsorted(np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(p[:, [0, 2]], axis=0).T))]), at), 1, 99))
            d = p[i + 1] - p[i - 1]
            full = [*full[:k + 1], self._lift(p[i, [0, 2]], d[[0, 2]] / np.hypot(*d[[0, 2]])), *full[k + 1:]]
            k += 1
            while len(full) - 1 > MAX_PARTS:
                def change(z):
                    old = LineString(np.vstack([curve(*full[z - 1], *full[z])[0], curve(*full[z], *full[z + 1])[0]])[:, [0, 2]])
                    return shapely.distance(old, shapely.points(curve(*full[z - 1], *full[z + 1])[0][:, [0, 2]])).max()
                z = min((z for z in range(1, len(full) - 1) if z != k), key=change)
                del full[z]
                k -= z < k
            return full, (k, light.light(spot))
        return full, None

    def _halfway(self, a, b):
        """Mitte eines Bogens von mehr als 100°."""
        (p, d), (q, e) = ((x[0][[0, 2]], x[1][[0, 2]] / np.hypot(*x[1][[0, 2]])) for x in (a, b))
        turn = math.radians(abs(angle(d, e)))
        h = np.hypot(*(q - p)) / (2 * max(0.15, math.sin(turn / 2))) * 4 / 3 * math.tan(turn / 4)
        u, v = p + d * h, q - e * h
        g = q + v - u - p
        return self._lift((p + 3 * u + 3 * v + q) / 8, g / max(np.hypot(*g), 1e-9))

    # ---- Verbindungen ----------------------------------------------------------------------------------------------------

    def _aside(self, i: int, o: int) -> np.ndarray:
        """Seitlicher Abstand jeder Spur hinaus (o) von jeder Spur hinein (i), am Knoten zwischen beiden Armen."""
        a, b = self.nodes[i], self.nodes[o]
        pa, da = a.edge.out(a.sign, 0.0)
        pb, db = b.edge.out(b.sign, 0.0)
        d = db[0, [0, 2]] / np.hypot(*db[0, [0, 2]]) - da[0, [0, 2]] / np.hypot(*da[0, [0, 2]])
        n = right_of(d if np.hypot(*d) > 0.1 else db[0, [0, 2]])
        return np.array([[float((pb[0, [0, 2]] - pa[0, [0, 2]]) @ n) + y - x for y in lanes_of(b)[1]] for x in lanes_of(a)[0]])

    def _ramps(self) -> dict:
        """Arme, deren äußere Spuren eine Rampe fortsetzt (junctions.lane_ramp): {(Arm, kommt die Rampe dort an?): (sie, der schmalere Teil der Straße, übrige Spuren)}."""
        j, edges, res = self.shape.junction, self.shape.edges_, {}
        for found in map(lane_ramp, ends_at(j, edges).values()):
            if found:
                (_, f, r), (wide, *_), (_, g, _), _ = found
                z = next((z for z, m in enumerate(self.nodes) if j.arms[m.arm] == wide), None)
                if z is not None:
                    res[z, r < 0] = f, g, len(self.lanes[z]["out" if r < 0 else "in"]) - len(f.type.lanes)
        return res

    def _parted(self, i: int, o: int, way: list, pairs: set, ramps: dict) -> set:
        """Verbindungen zweier Arme, bei denen auf den äußeren Spuren nur fährt, wer über deren Rampe kommt oder geht."""
        for z, near, k in ((o, way[-1][0] if way else self.nodes[i].edge, 1), (i, way[0][0] if way else self.nodes[o].edge, 0)):
            ramp, thin, rest = ramps.get((z, k == 1), (None, None, 0))
            if near is ramp and ramp:
                pairs = {(a, max(b, rest)) if k else (max(a, rest), b) for a, b in pairs}
            elif near is thin and thin:
                pairs = {(a, min(b, rest - 1)) if k else (min(a, rest - 1), b) for a, b in pairs}
        return pairs

    def _departure(self, i: int, o: int, way: list) -> tuple:
        """Wo ein Weg die Straße verlässt, auf der er ankommt: (Winkel dort, Straße, auf die er abbiegt, Weg bis dorthin). Ihre Richtung am anderen Ende der Kreuzung sagt nichts
        darüber, in welche die Pfeile zeigen."""
        m, n = self.nodes[i], self.nodes[o]
        here, far = (m.edge, -m.sign), 0.0
        for e, s in [*way, (n.edge, n.sign)]:
            ahead = -here[0].out(-here[1], 0.0)[1][0, [0, 2]]
            g = angle(ahead, e.out(s, min(AWAY, e.length))[1][0, [0, 2]])
            if e.street is not here[0].street and abs(g) > ONWARD:
                return g, id(e.street), far
            here, far = (e, s), far + e.length
        return 0.0 if n.edge.street is m.edge.street else angle(-m.out, n.out), id(n.edge.street), far

    def _connect(self) -> None:
        ways, n = Ways(self.shape), range(len(self.nodes))
        path = {(i, o): ways.find(self.nodes[i], self.nodes[o]) for i in n for o in n if self.lanes[i]["in"] and self.lanes[o]["out"]}
        ramps = self._ramps()
        banned = {io for io, q in path.items() if q is None and ways.ruled and ways.find(self.nodes[io[0]], self.nodes[io[1]], False) is not None}
        turn = {(i, o): angle(-self.nodes[i].out, self.nodes[o].out) for i in n for o in n}
        todo, done = [], set()
        for i in n:
            go = [(turn[i, o], o) for o in n if o != i and path.get((i, o)) is not None and abs(turn[i, o]) < 165]
            into = range(len(self.lanes[i]["in"]))
            ahead = sum(abs(g) < STRAIGHT for g, _ in go)
            lanes = self.turns(i)
            if lanes is not None and len(go) > 1:                # turn:lanes: jede Spur nur dorthin, wohin sie zeigt
                leave = {o: self._departure(i, o, path[i, o]) for _, o in go}
                # Die Pfeile gelten dem ersten Abzweig einer Seite; wer erst dahinter abbiegt, fährt hier geradeaus
                late = [o for o, (g, street, far) in leave.items() if any(x * g > 0 and min(abs(x), abs(g)) > ONWARD and near < far - LATER and other != street
                                                                          for x, other, near in leave.values())]
                on = [li for li, lane in enumerate(lanes) if leads(lane, 0.0)]
                late = late if on else []
                to = exits(lanes, {o: g for o, (g, *_) in leave.items() if o not in late})
                to.update({o: on for o in late})
                leave.update({o: (0.0, *leave[o][1:]) for o in late})
                for o in [o for o in leave if o not in to]:      # wer auf derselben Straße abbiegt und erst dahinter woandershin fährt
                    to.update({o: to[x] for x in list(to) if leave[x][1] == leave[o][1]})
                served = {li for v in to.values() for li in v}
                if to and len(served) == len(into):
                    for o, li in to.items():
                        far = np.abs(self._aside(i, o)) if not path[i, o] else np.abs(np.subtract.outer(np.linspace(0, 1, len(into)), np.linspace(0, 1, len(self.lanes[o]["out"])))) * 4.5
                        todo += [(abs(turn[i, o]), i, a, o, b) for a, b in self._parted(i, o, path[i, o], lane_pairs(li, leave[o][0], far, SECOND_LANE), ramps)]
                    continue
            for g, o in go:
                out = range(len(self.lanes[o]["out"]))
                if abs(g) < STRAIGHT:
                    far = np.abs(self._aside(i, o)) if not path[i, o] else np.abs(np.subtract.outer(np.linspace(0, 1, len(into)), np.linspace(0, 1, len(out)))) * 4.5
                    pairs = {(li, int(far[li].argmin())) for li in into} | {(int(far[:, lo].argmin()), lo) for lo in out}
                    pairs = {(li, lo) for li, lo in pairs if far[li, lo] < (NEXT_LANE if ahead > 1 or len(into) == len(out) else SECOND_LANE)} or {min(pairs, key=lambda q: far[q])}
                else:                        # rechts ab von der rechten Spur auf die rechte, links von der linken auf die linke
                    pairs = {(len(into) - 1, len(out) - 1) if g > 0 else (0, 0)}
                todo += [(abs(g), i, li, o, lo) for li, lo in self._parted(i, o, path[i, o], pairs, ramps)]

        def room(i, li, o, lo):
            return len(self.curves[self.lanes[i]["in"][li]]["next"]) < MAX_LINKS and len(self.curves[self.lanes[o]["out"][lo]]["previous"]) < MAX_LINKS
        def fill(spare: bool) -> None:
            """Verbindungen nach der Größe der Abbiegung setzen, erst nur für Spuren, die noch keine haben, dann alle übrigen (``spare``)."""
            for q in sorted(todo):
                _, i, li, o, lo = q
                served = self.curves[self.lanes[i]["in"][li]]["next"] and self.curves[self.lanes[o]["out"][lo]]["previous"]
                if (spare or not served) and room(i, li, o, lo) and q not in done:
                    done.add(q)
                    self._link(i, li, path[i, o], o, lo, turn[i, o])

        def way(i, o):                       # ohne erlaubten Weg (in OSM enden dort nur Einbahnstraßen): der kürzeste über die Straßen
            return path[i, o] if path.get((i, o)) is not None else ways.find(self.nodes[i], self.nodes[o], False, False) or []

        def fit(i, li, o, lo):
            legal = path.get((i, o)) is not None
            return not legal, i == o, 0 if legal else len(way(i, o)), abs(turn[i, o]) // STRAIGHT, abs(self._aside(i, o)[li, lo]), i, li, o, lo

        def serve(go) -> None:
            """Für eine Spur ohne Verbindung die beste nehmen, möglichst eine auf der Fahrbahn."""
            any(self._link(i, li, along, o, lo, turn[i, o] if i != o else -180.0, needed) for needed in (False, True) for *_, i, li, o, lo in sorted(go)
                for along in ([q for q in [ways.find(self.nodes[i], self.nodes[o], least=1)] if q] if i == o else []) + [way(i, o)])       # wer wendet, fährt um die Schleife, wo es eine gibt
        fill(False)
        # eine Spur, auf die keiner führt, hielte den Verkehr dahinter an, und eine, auf der es nicht weitergeht, ebenso
        for o in n:
            for lo, cs in enumerate(self.lanes[o]["out"]):
                if not self.curves[cs]["previous"]:
                    serve([fit(i, li, o, lo) for i in n for li in range(len(self.lanes[i]["in"]))
                           if room(i, li, o, lo) and ((i, o) not in banned or all((y, o) in banned for y in n if self.lanes[y]["in"]))])
        for i in n:
            for li, ce in enumerate(self.lanes[i]["in"]):
                if not self.curves[ce]["next"]:
                    serve([fit(i, li, o, lo) for o in n for lo in range(len(self.lanes[o]["out"])) if room(i, li, o, lo)])
        fill(True)

    def _navigation(self) -> None:
        """Navi-Netz: ein Knoten je Arm und einer je Spur hinein."""
        nav = [{"type": "physical", "index": i, "connections": []} for i in range(len(self.nodes))]
        for i, m in enumerate(self.lanes):
            for li, ce in enumerate(m["in"]):
                to, lanes = {}, 0
                for e, _, _, o, lo, ids in self.links:
                    if e == ce:
                        to.setdefault(o, ids)
                        lanes |= 1 << lo
                self.curves[ce].update(nav_node=len(nav), leads=[sum(1 << o for o in to), lanes, 1 << i, 1 << li])
                nav[i]["connections"].append({"to": len(nav), "length": self.curves[ce]["length"], "curves": [ce]})
                nav.append({"type": "lane", "index": ce, "connections": [
                    {"to": o, "length": sum(self.curves[x]["length"] for x in ids), "curves": ids} for o, ids in to.items()]})
            for lo, cs in enumerate(m["out"]):
                come = [(j, lj) for _, j, lj, _, _, ids in self.links if ids[-1] == cs]
                self.curves[cs].update(nav_node=i, leads=[1 << i, 1 << lo, sum({1 << j for j, _ in come}), sum({1 << lj for _, lj in come})])
        self.nav = nav

    def _conflicts(self) -> None:
        """Stellen, an denen sich Wege teilen (0x1…), vereinen (0x2…) oder kreuzen; die erste jeder Gruppe trägt deren Größe."""
        self.conflicts: list = []
        paths = []
        for _, i, li, o, lo, ids in self.links:
            pts = np.vstack([self.curves[c]["path"] for c in ids[:-1]])
            at = np.concatenate([np.linspace(0, self.curves[c]["length"], len(self.curves[c]["path"])) for c in ids[:-1]])
            own = np.concatenate([np.full(len(self.curves[c]["path"]), c) for c in ids[:-1]])
            paths.append((pts[:, [0, 2]], at, own, np.concatenate([[0.0], np.cumsum(np.linalg.norm(np.diff(pts, axis=0), axis=1))])))

        def reach(group, end):               # so weit vom gemeinsamen Punkt liegen die Wege noch dicht beieinander
            far = 3.0
            for a in range(len(group)):
                for b in range(a):
                    (p, *_, s), (q, *_) = paths[group[a]], paths[group[b]]
                    near = cKDTree(q).query(p)[0] < 2.6
                    run = near[::-1] if end else near
                    k = int(np.argmin(run)) if not run.all() else len(run) - 1
                    far = max(far, float(s[-1] - s[len(s) - 1 - k] if end else s[k]))
            return min(far, 45.0)
        for key, end, flag in (((1, 2), False, 0x10000), ((3, 4), True, 0x20000)):
            groups = collections.defaultdict(list)
            for k, x in enumerate(self.links):
                groups[x[key[0]], x[key[1]]].append(k)
            for g in groups.values():
                if len(g) > 1:
                    r = reach(g, end)
                    for z, k in enumerate(g):
                        c = self.links[k][5][-2 if end else 0]
                        self.conflicts.append([c, self.curves[c]["length"] if end else 0.0, r, 0 if z else flag | len(g) << 4])
        crossings = []
        for a in range(len(self.links)):
            for b in range(a):
                if self.links[a][1:3] == self.links[b][1:3] or self.links[a][3:5] == self.links[b][3:5]:
                    continue
                (p, at, own, _), (q, bt, owq, _) = paths[a], paths[b]
                if (p.max(axis=0) < q.min(axis=0)).any() or (q.max(axis=0) < p.min(axis=0)).any():
                    continue
                hit = _crossing(p, q)
                if hit:
                    i, j = hit
                    rank = max(self.curves[own[i]]["priority"], self.curves[owq[j]]["priority"])
                    crossings.append((-rank, [int(own[i]), float(at[i]), 5.0, 0x20], [int(owq[j]), float(bt[j]), 5.0, 0]))
        # reicht der Platz nicht, zählen zuerst die Wege mit Vorfahrt
        for _, a, b in sorted(crossings, key=lambda x: x[0])[:max(0, (MAX_CONFLICTS - len(self.conflicts)) // 2)]:
            self.conflicts += [a, b]

    def entry(self) -> dict:
        """Fürs Zwischenformat, Punkte in Spielkoordinaten."""
        def r(v):
            return [round(float(x), 4) for x in v]
        return {"curves": [{"p0": r(c["p0"]), "d0": r(c["d0"]), "p1": r(c["p1"]), "d1": r(c["d1"]), "length": round(c["length"], 4), "next": c["next"],
                            "previous": c["previous"], "leads": c["leads"], "nav_node": c["nav_node"], "blinker": c["blinker"], "priority": c["priority"],
                            **({"light": c["light"]} if "light" in c else {})} for c in self.curves],
                "lanes": self.lanes, "nav_nodes": self.nav, "conflicts": [[int(c), round(float(s), 3), round(float(r_), 2), int(f)] for c, s, r_, f in self.conflicts]}


def _crossing(p: np.ndarray, q: np.ndarray) -> tuple[int, int] | None:
    """Schnitt zweier Punktfolgen (Nummern der Punkte davor)."""
    a, r, b, s = p[:-1, None], np.diff(p, axis=0)[:, None], q[None, :-1], np.diff(q, axis=0)[None]
    den = r[..., 0] * s[..., 1] - r[..., 1] * s[..., 0]
    w = b - a
    with np.errstate(divide="ignore", invalid="ignore"):
        t = (w[..., 0] * s[..., 1] - w[..., 1] * s[..., 0]) / den
        u = (w[..., 0] * r[..., 1] - w[..., 1] * r[..., 0]) / den
    i, j = np.nonzero((t >= 0) & (t <= 1) & (u >= 0) & (u <= 1))
    return (int(i[0]), int(j[0])) if len(i) else None
