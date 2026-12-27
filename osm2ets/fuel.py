# SPDX-License-Identifier: GPL-2.0-or-later
"""Dächer über den Zapfsäulen (amenity=fuel) samt Hof, für Tankstellen ohne Platz für eine ganze Anlage (Writer: FuelRoofs)."""
from __future__ import annotations

import logging
import math

import numpy as np
import osmium

from .buildings import min_rect, split_shape

log = logging.getLogger(__name__)

ROAD_NEAR_M = 80.0      # nur, wenn so nah eine Straße der Karte liegt
ROOF_NEAR_M = 12.0      # so weit neben einem Dach darf der Punkt der Tankstelle liegen
YARD_M = 30.0           # Hof höchstens so weit um das Dach, sonst bis zur nächsten Straße
DEFAULT = (16.0, 9.0)   # Punkt ohne Dach
YARD_LANDUSE = ("commercial", "retail", "industrial")


class _Reader(osmium.SimpleHandler):
    def __init__(self):
        super().__init__()
        self.nodes, self.ways, self.roofs, self.land, self.lanes = [], [], [], [], []

    def node(self, n):
        if n.tags.get("amenity") == "fuel":
            self.nodes.append((-n.id, [(n.location.lon, n.location.lat)], n.tags.get("brand") or n.tags.get("name")))

    def way(self, w):
        t = w.tags
        if t.get("highway") == "service" and len(w.nodes) > 1 and all(n.location.valid() for n in w.nodes):
            self.lanes.append([(n.lon, n.lat) for n in w.nodes])
        fuel, roof, land = t.get("amenity") == "fuel", t.get("building") == "roof", t.get("landuse") in YARD_LANDUSE
        if not (fuel or roof or land) or len(w.nodes) < 4 or w.nodes[0].ref != w.nodes[-1].ref:
            return
        if any(not n.location.valid() for n in w.nodes):
            return
        ll = [(n.lon, n.lat) for n in w.nodes]
        if fuel:
            self.ways.append((w.id, ll, t.get("brand") or t.get("name")))
        elif roof:
            self.roofs.append((w.id, ll))
        if land:
            self.land.append(ll)


def _main_rect(ring: np.ndarray, scale: float) -> tuple[float, float, float, float, float]:
    """Größtes Rechteck eines Umrisses: Mitte x, z, Länge, Breite, Winkel (rad); ein Dach mit Gang zum Laden besteht aus zweien."""
    parts = split_shape(ring, scale)
    return min_rect(max(parts, key=lambda p: p[1])[0] if parts else ring)


def _yard(rect, lines, land, scale: float) -> list | None:
    """Rechteck um das Dach: je Seite bis zur nächsten Straße davor, höchstens YARD_M, nur auf der Gewerbefläche."""
    from shapely.affinity import rotate, translate
    from shapely.geometry import box
    cx, cz, length, width, ang = rect
    hl, hw, far = length / 2, width / 2, YARD_M / scale

    def place(x0, z0, x1, z1):
        return translate(rotate(box(x0, z0, x1, z1), ang, origin=(0, 0), use_radians=True), cx, cz)

    def reach(strip, dist):
        d = [dist(p) for ls in lines if ls.intersects(strip) for p in _coords(ls.intersection(strip))]
        return max(0.0, min([far, *d]))

    u, n = (math.cos(ang), math.sin(ang)), (-math.sin(ang), math.cos(ang))
    along = lambda p: (p[0] - cx) * u[0] + (p[1] - cz) * u[1]      # noqa: E731
    cross = lambda p: (p[0] - cx) * n[0] + (p[1] - cz) * n[1]      # noqa: E731
    e = reach(place(hl, -hw, hl + far, hw), lambda p: along(p) - hl)
    w = reach(place(-hl - far, -hw, -hl, hw), lambda p: -along(p) - hl)
    s = reach(place(-hl, hw, hl, hw + far), lambda p: cross(p) - hw)
    o = reach(place(-hl, -hw - far, hl, -hw), lambda p: -cross(p) - hw)
    yard = place(-hl - w, -hw - o, hl + e, hw + s)
    # quer über die Ecken laufende Straßen: nur das Stück mit dem Dach
    for ls in lines:
        if ls.crosses(yard):
            rest = yard.difference(ls.buffer(0.05))
            keep = [g for g in getattr(rest, "geoms", [rest]) if g.intersects(place(-hl, -hw, hl, hw))]
            if keep:
                yard = max(keep, key=lambda g: g.area)
    own = [g for g in land if g.intersects(place(-hl, -hw, hl, hw))]
    if own:
        cut = yard.intersection(max(own, key=lambda g: g.intersection(yard).area))
        cut = max(getattr(cut, "geoms", [cut]), key=lambda g: g.area)
        if cut.geom_type == "Polygon" and cut.area > length * width:
            yard = cut
    if yard.geom_type != "Polygon" or yard.is_empty:
        return None
    return [[round(x, 2), round(z, 2)] for x, z in list(yard.simplify(0.3).exterior.coords)[:-1]]


def _across(rect, lanes) -> bool | None:
    """Läuft die Durchfahrt unter dem Dach (highway=service) quer zu seiner Längsseite? None: keine Durchfahrt."""
    from shapely.affinity import rotate, translate
    from shapely.geometry import box
    cx, cz, length, width, ang = rect
    roof = translate(rotate(box(-length / 2, -width / 2, length / 2, width / 2), ang, origin=(0, 0), use_radians=True), cx, cz)
    best = None
    for ls in lanes:
        if ls.intersects(roof) and (part := ls.intersection(roof)).length > 0.4 * min(length, width):
            p = _coords(part)
            d = (p[-1][0] - p[0][0], p[-1][1] - p[0][1])
            if best is None or part.length > best[0]:
                best = (part.length, abs(d[0] * math.cos(ang) + d[1] * math.sin(ang)) < abs(d[1] * math.cos(ang) - d[0] * math.sin(ang)))
    return best and best[1]


def _coords(g):
    return [c for p in getattr(g, "geoms", [g]) for c in p.coords]


def fuel_roofs(input_path: str, projector, scale: float, roads: list[dict]) -> list[dict]:
    """Je Tankstelle ein Dach: ``osm_way`` (Punkte negativ), Rechteck (center, length, width, angle in Grad), ``building`` (OSM-Kennung des Gebäudes,
    wenn es kein eigenes Dach daneben gibt: Das Dach ersetzt es), ``brand`` (Marke, sonst Name), ``across`` (Durchfahrt quer zur Längsseite) und ``site`` (Hof). Zwei Punkte unter demselben Dach ergeben eines."""
    from shapely.geometry import LineString, Point, Polygon
    rd = _Reader()
    rd.apply_file(input_path, locations=True)
    if not rd.nodes and not rd.ways:
        return []

    def game(ll):
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale
        return np.column_stack([xy[:, 0], -xy[:, 1]])

    lines = [LineString(pts) for r in roads for run in r["runs"]
             if len(pts := [(p[0], p[2]) for p in r["points"][run["from"]:run["to"] + 1]]) > 1]
    roofs = [(i, game(ll)) for i, ll in rd.roofs]
    land = [Polygon(game(ll)).buffer(0) for ll in rd.land]
    lanes = [LineString(game(ll)) for ll in rd.lanes]
    out, used = [], set()
    for sid, ll, brand in rd.ways + rd.nodes:
        g = game(ll)
        at = Point(g.mean(axis=0)) if len(g) == 1 else Polygon(g).buffer(0).centroid
        close = [ls for ls in lines if ls.distance(at) <= ROAD_NEAR_M / scale]
        if not close:
            continue
        near = min(((Polygon(r).buffer(0).distance(at), i, r) for i, r in roofs), key=lambda t: t[:2], default=None)
        if near and near[0] <= ROOF_NEAR_M / scale:
            key, rect, own = near[1], _main_rect(near[2], scale), None
        elif len(g) > 1:
            key, rect, own = sid, _main_rect(g, scale), f"w{sid}"
        else:
            ls = min(close, key=lambda s: s.distance(at))
            t = ls.project(at)
            a, b = ls.interpolate(max(0, t - 5)), ls.interpolate(min(ls.length, t + 5))
            own, key, rect = None, sid, (at.x, at.y, DEFAULT[0] / scale, DEFAULT[1] / scale, math.atan2(b.y - a.y, b.x - a.x))
        if key in used:
            continue
        used.add(key)
        cx, cz, length, width, ang = (float(v) for v in rect)
        out.append({"osm_way": sid, "brand": brand, "building": own, "across": _across(rect, lanes), "center": [round(cx, 2), round(cz, 2)], "length": round(length, 2),
                    "width": round(width, 2), "angle": round(math.degrees(ang), 2),
                    "site": _yard((cx, cz, length, width, ang), [s for s in close if s.distance(at) <= 60 / scale], land, scale)})
    log.info("%d Tankstellendächer", len(out))
    return out
