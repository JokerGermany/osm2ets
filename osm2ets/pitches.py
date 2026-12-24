# SPDX-License-Identifier: GPL-3.0-or-later
"""Fußballplätze (leisure=pitch, sport=soccer), Hubschrauberlandeplätze (aeroway=helipad) und Laderampen
(amenity=loading_dock) nahe der Strecke.

Plätze kommen als kleinstes umschließendes Rechteck ins Zwischenformat (Mitte, Länge, Breite, Richtung der Längsseite wie bei
den Gebäuden), Laderampen als Punkt an der Hauswand mit der Richtung nach draußen. Modell, Höhe und Boden wählt der Writer."""
from __future__ import annotations

import logging
import math

import numpy as np
import osmium

from .buildings import DRIVEN, min_rect
from .multipolygon import read_areas

log = logging.getLogger(__name__)

#: Landeplatz ohne Fläche in OSM (Knoten): Seitenlänge (Echtmeter)
HELIPAD_M = 20.0
#: Laderampe höchstens so weit (Echtmeter) von der Hauswand
DOCK_WALL_M = 6.0
#: kleinere Rechtecke (Echtmeter, Länge und Breite) sind kein Fußballplatz
PITCH_MIN_M = (15.0, 8.0)


def pitch_kind(tags) -> str | None:
    """soccer oder helipad, sonst None. Hallen (building=*, indoor=yes) nicht."""
    if tags.get("aeroway") == "helipad":
        return "helipad" if tags.get("building") in (None, "no") and tags.get("location") != "roof" else None
    if tags.get("leisure") == "pitch" and "soccer" in [s.strip() for s in (tags.get("sport") or "").split(";")] \
            and tags.get("building") in (None, "no") and tags.get("indoor") != "yes":
        return "soccer"
    return None


class _Areas(osmium.SimpleHandler):
    def __init__(self):
        super().__init__()
        self.found: list = []

    def area(self, a):
        kind = pitch_kind(a.tags)
        if kind is None:
            return
        try:
            ll = [(n.lon, n.lat) for n in next(iter(a.outer_rings()))]
        except Exception:      # unvollständige Multipolygone
            return
        if len(ll) >= 4:
            self.found.append((f"{'w' if a.from_way() else 'r'}{a.orig_id()}", kind, ll))


def pitch_entries(input_path: str, profile, projector, roads: list[dict]) -> tuple[list, list, dict]:
    """(Plätze, Laderampen, Kennzahlen): Plätze [{osm, kind, center, length, width, angle}], Laderampen [{osm, position, out}],
    beide höchstens ``buildings.near_m`` neben einer befahrbaren Straße (``roads`` in Spielkoordinaten)."""
    from shapely import STRtree
    from shapely.geometry import LineString, Point
    near = float((getattr(profile, "buildings", None) or {}).get("near_m", 300.0))
    lines = [LineString([(p[0], p[2]) for p in r["points"][run["from"]:run["to"] + 1]]) for r in roads for run in r["runs"]
             if run["role"] in DRIVEN and run["to"] > run["from"]]
    stats = {"soccer": 0, "helipad": 0, "loading_dock": 0}
    if not lines:
        return [], [], stats
    tree = STRtree(lines)
    scale = profile.scale_h

    def game(ll):
        xy = projector.forward(np.array([p[0] for p in ll], float), np.array([p[1] for p in ll], float)) / scale
        return np.column_stack([xy[:, 0], -xy[:, 1]])

    def close(p, reach):
        return len(tree.query(Point(p), predicate="dwithin", distance=near + reach)) > 0

    rd = _Areas()
    try:
        read_areas(rd, input_path)
    except RuntimeError as e:
        log.warning("Sportplätze: %s – OSM-Datei nicht nach IDs sortiert", e)
    pads, docks, walls = [], [], []
    for o in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not len(o.tags):
            continue
        if o.is_node():
            if o.location.valid():
                if o.tags.get("amenity") == "loading_dock":
                    docks.append((o.id, (o.location.lon, o.location.lat)))
                elif pitch_kind(o.tags) == "helipad":
                    pads.append((o.id, (o.location.lon, o.location.lat)))
        elif docks and o.tags.get("building") not in (None, "no"):
            ll = [(n.lon, n.lat) for n in o.nodes if n.location.valid()]
            if len(ll) >= 4 and any(min(p[0] for p in ll) - 2e-4 <= d[0] <= max(p[0] for p in ll) + 2e-4
                                    and min(p[1] for p in ll) - 2e-4 <= d[1] <= max(p[1] for p in ll) + 2e-4 for _, d in docks):
                walls.append((o.id, game(ll)))
    out = []
    for osm, kind, ll in rd.found:
        cx, cz, length, width, ang = min_rect(game(ll))
        if kind == "soccer" and (length * scale < PITCH_MIN_M[0] or width * scale < PITCH_MIN_M[1]) or length <= 0:
            continue
        if close((cx, cz), length / 2):
            out.append({"osm": osm, "kind": kind, "center": [round(cx, 2), round(cz, 2)], "length": round(length, 2),
                        "width": round(width, 2), "angle": round(math.degrees(ang), 2)})
    for nid, ll in pads:
        cx, cz = game([ll])[0]
        if close((cx, cz), HELIPAD_M / scale / 2):
            out.append({"osm": f"n{nid}", "kind": "helipad", "center": [round(float(cx), 2), round(float(cz), 2)],
                        "length": round(HELIPAD_M / scale, 2), "width": round(HELIPAD_M / scale, 2), "angle": 0.0})
    ramps = []
    for nid, ll in sorted(docks):
        p = game([ll])[0]
        best = _wall(p, walls, DOCK_WALL_M / scale) if close(p, 0.0) else None
        if best is not None:
            bid, q, n = best
            ramps.append({"osm": f"n{nid}", "building": f"w{bid}", "position": [round(float(q[0]), 2), round(float(q[1]), 2)],
                          "out": [round(float(n[0]), 4), round(float(n[1]), 4)]})
    out.sort(key=lambda e: (e["osm"][0], int(e["osm"][1:])))
    for e in out:
        stats[e["kind"]] += 1
    stats["loading_dock"] = len(ramps)
    log.info("%d Fußballplätze, %d Hubschrauberlandeplätze, %d Laderampen nahe der Strecke", stats["soccer"], stats["helipad"], len(ramps))
    return out, ramps, stats


def _wall(p, walls: list, reach: float):
    """Nächste Hauswand zu p: (OSM-Weg, Punkt auf der Wand, Richtung nach draußen) oder None. walls: [(OSM-Weg, Ring [[x, z]])]."""
    from shapely.geometry import Point, Polygon
    best = None
    for wid, ring in walls:
        for a, b in zip(ring[:-1], ring[1:]):
            d = b - a
            l2 = float(d @ d)
            if l2 < 0.25:
                continue
            q = a + d * min(1.0, max(0.0, float((p - a) @ d) / l2))
            dist = float(np.hypot(*(p - q)))
            # an einer Hausecke zählt die längere Wand
            if dist <= reach and (best is None or dist < best[0] - 0.05 or dist < best[0] + 0.05 and l2 > best[1]):
                best = (dist, l2, wid, q, np.array([-d[1], d[0]]) / math.sqrt(l2), ring)
    if best is None:
        return None
    _, _, wid, q, n, ring = best
    shape = Polygon(ring).buffer(0)
    return wid, q, -n if shape.contains(Point(q + 0.3 * n)) else n
