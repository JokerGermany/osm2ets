# SPDX-License-Identifier: GPL-3.0-or-later
"""Traffic inside a junction prefab: navigation curves, their connections, navigation nodes and conflicts (.ppd).

Every lane that arrives gets a short entry curve, every lane that leaves an exit curve. Entry and exit are joined wherever a
legal way through the junction exists: one-way roads and OSM turn restrictions are followed road by road along the inner roads.
Limits of the game: at most 4 curves after and before each curve.
"""
from __future__ import annotations

import collections
import heapq
import math

import numpy as np
from shapely.geometry import LineString

STRAIGHT = 35.0                     # up to this angle (degrees) a movement counts as straight on
FOLLOW_INNER = 22.0                 # inner roads longer than this (roundabout, large junction) are followed along their axis
MAX_LINKS, MAX_CURVES = 4, 240
NO_BLINKER, RIGHT, LEFT = 0, 2, 3
PRIORITY = {"straight": 12, "right": 10, "left": 4}


def _hermite(p0, d0, p1, d1):
    size, t = math.dist(p0, p1), np.linspace(0, 1, 25)[:, None]
    for _ in range(4):
        c = (2 * t**3 - 3 * t**2 + 1) * p0 + (t**3 - 2 * t**2 + t) * d0 * size + (-2 * t**3 + 3 * t**2) * p1 + (t**3 - t**2) * d1 * size
        size = float(np.hypot(*np.diff(c, axis=0).T).sum())
    return c, size


def _angle(a, b):
    """Turn from direction a to b in degrees, right positive."""
    return math.degrees(math.atan2(a[0] * b[1] - a[1] * b[0], a @ b))


def _turn(g):
    return "straight" if abs(g) < STRAIGHT else "right" if g > 0 else "left"


BLINKER = {"straight": NO_BLINKER, "right": RIGHT, "left": LEFT}


class _Ways:
    """Legal ways through the inner roads of a junction."""

    def __init__(self, j, roads, mouths):
        self.roads = roads
        self.next = collections.defaultdict(list)
        for k in j.inner:
            e = roads[k]
            self.next[e.a].append((e.b, e.length, k, 1))
            if e.two_way:
                self.next[e.b].append((e.a, e.length, k, -1))
        self.ruled = any(roads[k].rules for k in (*j.inner, *(m[3] for m in mouths)))

    def first(self, k, s):              # (node, next node) when a road is entered
        e = self.roads[k]
        return (e.a, e.after_a) if s > 0 else (e.b, e.before_b)

    def last(self, k, s):               # (node before, node) when it is left
        return self.first(k, -s)[::-1]

    def allowed(self, way, new):
        for i, (k, s) in enumerate(way):
            for arrival, only, inner, to in self.roads[k].rules:
                if arrival != self.last(k, s):
                    continue
                hit = self.first(*new) in to
                if inner is None:
                    if i == len(way) - 1 and hit != only:
                        return False
                elif i < len(way) - 1 and self.first(*way[i + 1]) in inner and self.first(*new)[0] in {a for a, _ in to} \
                        and self.first(*new) not in inner and hit != only:
                    return False
        return True

    def find(self, mi, mo, rules=True):
        """Inner roads between the arms mi and mo [(road, direction)], None if there is no (legal) way."""
        goal, heap, seen, n = (mo[3], mo[4]), [(0.0, 0, ((mi[3], -mi[4]),))], set(), 0
        rules = rules and self.ruled
        while heap:
            size, _, way = heapq.heappop(heap)
            here = self.last(*way[-1])[1]
            if here == self.first(*goal)[0] and (not rules or self.allowed(way, goal)):
                return way[1:]
            if way[-1] in seen and len(way) > 1:
                continue
            seen.add(way[-1])
            for _, w, k, s in self.next[here]:
                if (k, -s) != way[-1] and (k, s) not in seen and (not rules or self.allowed(way, (k, s))):
                    n += 1
                    heapq.heappush(heap, (size + w, n, way + ((k, s),)))
        return None


def connect(j, roads, mouths, origin) -> dict:
    """mouths: [(point, direction away from the junction, half width, road, +1 = the road starts here / -1 = it ends here)]"""
    from .junctions import at, right_of
    curves, lanes, links = [], [{"in": [], "out": []} for _ in mouths], []

    def new(p0, d0, p1, d1, kind, node):
        p0, d0, p1, d1 = (np.asarray(q, float) for q in (p0, d0, p1, d1))
        c, size = _hermite(p0, d0, p1, d1)
        curves.append({"p0": p0, "d0": d0, "p1": p1, "d1": d1, "length": size, "next": [], "previous": [], "leads": [0, 0, 0, 0],
                       "nav_node": 0, "blinker": NO_BLINKER, "priority": 0, "kind": kind, "node": node, "path": c})
        return len(curves) - 1

    def chain(*ids):
        for a, b in zip(ids, ids[1:]):
            curves[a]["next"].append(b)
            curves[b]["previous"].append(a)

    for i, (p, d, _, k, sent) in enumerate(mouths):
        e, p, d = roads[k], p - origin, np.asarray(d)
        if e.two_way or sent < 0:
            for x in e.lanes:
                q = p + right_of(-d) * x
                lanes[i]["in"].append(new(q, -d, q - d, -d, "in", i))
        if e.two_way or sent > 0:
            for x in e.lanes:
                q = p + right_of(d) * x
                lanes[i]["out"].append(new(q - d, d, q, d, "out", i))

    ways = _Ways(j, roads, mouths)
    n = range(len(mouths))
    ends = [(np.asarray(m[1]), m) for m in mouths]
    path = {(i, o): ways.find(mouths[i], mouths[o]) for i in n for o in n if lanes[i]["in"] and lanes[o]["out"]}
    banned = {io for io, q in path.items() if q is None and ways.ruled and ways.find(mouths[io[0]], mouths[io[1]], False) is not None}

    def link(ce, cs, i, li, o, lo, g, way=()):
        """Curves from entry ce to exit cs."""
        turn, a, b = _turn(g), curves[ce], curves[cs]
        stops = [(a["p1"], a["d1"])]
        if way and sum(roads[k].length for k, _ in way) > FOLLOW_INNER:
            axis = np.vstack([roads[k].line if s > 0 else roads[k].line[::-1] for k, s in way]) - origin
            size = float(np.hypot(*np.diff(axis, axis=0).T).sum())
            stops += [at(axis, t) for t in np.linspace(6, size - 6, min(5, max(1, int(size // 12))))]
        stops.append((b["p0"], b["d0"]))
        ids = []
        for (p0, d0), (p1, d1) in zip(stops, stops[1:]):
            c = new(p0, d0, p1, d1, "middle", o)
            curves[c].update(leads=[1 << o, 1 << lo, 1 << i, 1 << li], nav_node=o, blinker=BLINKER[turn], priority=PRIORITY[turn])
            ids.append(c)
        chain(ce, *ids, cs)
        links.append((ce, i, o, [*ids, cs]))

    for i in n:
        go = [(_angle(-ends[i][0], ends[o][0]), o, path[(i, o)]) for o in n if o != i and path.get((i, o)) is not None]
        if not go:
            continue
        arrive = lanes[i]["in"]
        for li, ce in enumerate(arrive):    # left lane: left and straight, right lane: right and straight
            use = [v for v in go if abs(v[0]) < STRAIGHT or len(arrive) == 1 or (v[0] >= STRAIGHT and li == len(arrive) - 1)
                   or (v[0] <= -STRAIGHT and li == 0)] or [min(go, key=lambda v: abs(v[0]))]
            for g, o, way in sorted(use, key=lambda v: abs(v[0]))[:MAX_LINKS]:
                leave = lanes[o]["out"]
                lo = len(leave) - 1 if g >= STRAIGHT or (len(arrive) == 1 and g > -STRAIGHT) else 0 if g <= -STRAIGHT else \
                    min(len(leave) - 1, round(li * (len(leave) - 1) / (len(arrive) - 1)))
                cs = leave[lo]
                if len(curves[ce]["next"]) < MAX_LINKS and len(curves[cs]["previous"]) < MAX_LINKS and len(curves) < MAX_CURVES:
                    link(ce, cs, i, li, o, lo, g, way)

    # an exit lane nobody reaches stops the traffic behind it: feed it from the entry that fits best
    for o in n:
        for lo, cs in enumerate(lanes[o]["out"]):
            if curves[cs]["previous"]:
                continue
            go = []
            for i in n:
                if i == o and any(lanes[z]["in"] and (z, o) not in banned for z in n if z != o):
                    continue                # turning back only where nothing else arrives
                if (i, o) in banned and not all((y, o) in banned for y in n if lanes[y]["in"]):
                    continue
                g = _angle(-ends[i][0], ends[o][0])
                go += [(path.get((i, o)) is None, abs(g) // STRAIGHT,
                        abs(li / max(1, len(lanes[i]["in"]) - 1) - lo / max(1, len(lanes[o]["out"]) - 1)), g, i, li, ce)
                       for li, ce in enumerate(lanes[i]["in"]) if len(curves[ce]["next"]) < MAX_LINKS]
            if go:
                *_, g, i, li, ce = min(go)
                link(ce, cs, i, li, o, lo, g)

    # an entry lane without a way on (everything ahead is one-way against it, banned or full) would stop the traffic, too:
    # another legal exit, otherwise it turns back
    for i in n:
        for li, ce in enumerate(lanes[i]["in"]):
            if curves[ce]["next"]:
                continue
            go = [(o == i, abs(_angle(-ends[i][0], ends[o][0])), o, lo, cs) for o in n if o == i or path.get((i, o)) is not None
                  for lo, cs in enumerate(lanes[o]["out"]) if len(curves[cs]["previous"]) < MAX_LINKS]
            if go:
                _, _, o, lo, cs = min(go)
                link(ce, cs, i, li, o, lo, _angle(-ends[i][0], ends[o][0]) if o != i else -180.0)

    # navigation nodes: one per arm, one per entry lane
    nav = [{"type": "physical", "index": i, "connections": []} for i in n]
    for i, m in enumerate(lanes):
        for li, ce in enumerate(m["in"]):
            to = {o: s for e, _, o, s in links if e == ce}
            curves[ce].update(nav_node=len(nav), leads=[sum(1 << o for o in to), 1, 1 << i, 1 << li])
            nav[i]["connections"].append({"to": len(nav), "length": curves[ce]["length"], "curves": [ce]})
            nav.append({"type": "lane", "index": ce, "connections": [
                {"to": o, "length": sum(curves[x]["length"] for x in s), "curves": s} for o, s in list(to.items())[:MAX_LINKS]]})
        for li, cs in enumerate(m["out"]):
            curves[cs].update(nav_node=i, leads=[1 << i, 1 << li, sum({1 << a for _, a, _, s in links if s[-1] == cs}), 1])

    # conflicts: curves that fork (0x1....), merge (0x2....) or cross; the first of each group carries the count
    conflicts = []
    for c in curves:
        for ids, flag, merge in ((c["next"], 0x10000, False), (c["previous"], 0x20000, True)):
            if len(ids) > 1:
                conflicts += [[k, curves[k]["length"] if merge else 0.0, 6.0, 0 if z else flag | len(ids) << 4] for z, k in enumerate(ids)]
    middle = [i for i, c in enumerate(curves) if c["kind"] == "middle"]
    for x, a in enumerate(middle):
        for b in middle[x + 1:]:
            p, q = curves[a], curves[b]
            if set(p["previous"]) & set(q["previous"]) or set(p["next"]) & set(q["next"]) or b in p["next"] or a in q["next"]:
                continue
            la, lb = LineString(p["path"]), LineString(q["path"])
            g = la.intersection(lb)
            if not g.is_empty:
                conflicts += [[a, la.project(g.centroid), 5.0, 0x20], [b, lb.project(g.centroid), 5.0, 0]]
    for k, *_ in conflicts:
        curves[k]["priority"] = curves[k]["priority"] or PRIORITY["left"]       # a curve with a conflict needs a priority
    out = [{k: v.tolist() if isinstance(v, np.ndarray) else v for k, v in c.items() if k not in ("kind", "node", "path")} for c in curves]
    return {"curves": out, "lanes": lanes, "nav_nodes": nav, "conflicts": conflicts, "links": [[i, o] for _, i, o, _ in links]}
