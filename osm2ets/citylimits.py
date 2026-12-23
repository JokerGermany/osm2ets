# SPDX-License-Identifier: GPL-3.0-or-later
"""Ortstafeln (traffic_sign=city_limit bzw. DE:310/DE:311) als Punkte in Spielkoordinaten, mit der Art der
Ortschaft (place=* gleichen Namens in der Nähe) für das Gebiet „innerorts“ im Spiel."""
from __future__ import annotations

import math

import numpy as np
import osmium

from .multipolygon import read_areas

PLACE_KINDS = ("city", "town", "village", "hamlet", "suburb", "quarter", "neighbourhood", "isolated_dwelling")
PLACE_REACH_M = 10000.0
RESIDENTIAL_REACH_M = 300.0
NEAR_REACH_M = 3000.0
NEAR_KINDS = ("city", "town", "village", "hamlet", "suburb")


BUILT_UP = frozenset({"residential", "commercial", "retail", "industrial"})


class _Residential(osmium.SimpleHandler):
    """Außenringe von landuse=residential (rings) und aller bebauten Flächen (built, lon/lat)."""
    def __init__(self):
        super().__init__()
        self.rings = []
        self.built = []

    def area(self, a):
        lu = a.tags.get("landuse")
        if lu not in BUILT_UP:
            return
        try:
            for outer in a.outer_rings():
                ring = [(n.lon, n.lat) for n in outer]
                self.built.append(ring)
                if lu == "residential":
                    self.rings.append(ring)
        except Exception:
            return


def _relation_outers(input_path: str) -> list:
    """Geschlossene Außen-Wege von Multipolygonen landuse=residential, auch wenn Glieder fehlen (Ausschnitt am
    Rand: osmium setzt solche Flächen nicht zusammen, die Innenringe sind dann egal; fehlende Knoten des
    Außenrings werden übersprungen, wenn mindestens 60 % vorhanden sind)."""
    outers = set()
    for r in osmium.FileProcessor(input_path, osmium.osm.RELATION):
        if r.tags.get("landuse") == "residential" and r.tags.get("type") == "multipolygon":
            outers.update(m.ref for m in r.members if m.type == "w" and m.role in ("outer", ""))
    rings = []
    if not outers:
        return rings
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if w.is_way() and w.id in outers and len(w.nodes) >= 4 and w.nodes[0].ref == w.nodes[-1].ref:
            # Knoten außerhalb des Ausschnitts fehlen: Ring aus den vorhandenen, wenn das die meisten sind
            ring = [(n.lon, n.lat) for n in w.nodes if n.location.valid()]
            if len(ring) >= 4 and len(ring) >= 0.6 * len(w.nodes):
                rings.append(ring)
    return rings


def _contains(ring, x, y) -> bool:
    c = False
    n = len(ring)
    for i in range(n):
        x1, y1 = ring[i - 1]
        x2, y2 = ring[i]
        if (y2 > y) != (y1 > y) and x < (x1 - x2) * (y - y2) / (y1 - y2) + x2:
            c = not c
    return c


def town_name(name):
    """Ortsname der Tafel aus name=*; Namen mit Ziffern (z. B. „U 47 (A 70)“ – Umleitungsstrecke statt Ort) zählen
    nicht, dann gilt die Tafel als namenlos (der nächste Ort auf der Ortsseite)."""
    if not name or any(ch.isdigit() for ch in str(name)):
        return None
    return str(name).strip() or None


def is_city_limit(value) -> bool:
    parts = [p.strip() for p in str(value or "").replace(",", ";").split(";")]
    return any(p in ("city_limit", "DE:310", "DE:311") or p.endswith(":city_limit") for p in parts)


def _population(v):
    try:
        return int(str(v).replace(".", "").replace(" ", "").split(";")[0])
    except (TypeError, ValueError):
        return None


def city_limit_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, name, position [x, z], direction, place, population, place_position}] – direction: OSM
    direction=* bzw. traffic_sign:direction (forward/backward, sonst None); place, population,
    near_places: nur bei Tafeln ohne name: die bis zu drei nächsten Orte (place=city/town/village/hamlet/suburb,
    höchstens 3 km) als {name, place, population, position};
    built_up: Außenringe bebauter Flächen (landuse=residential/commercial/retail/industrial), in denen die Tafel steht;
    ways: OSM-Straßen, auf denen der Tafel-Knoten liegt (leer = Knoten neben der Straße);
    residential: Außenringe von landuse=residential bis 300 m um die Tafel [[x, z], …];
    place_position: der nächste Ort gleichen Namens (place=city/town/village/…, höchstens 10 km entfernt),
    sonst None."""
    raw, places = [], []
    ways_of: dict[int, list[int]] = {}
    fp = osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY)
    for n in fp:
        if n.is_way():
            if "highway" in n.tags and ways_of:
                for nd in n.nodes:
                    if nd.ref in ways_of:
                        ways_of[nd.ref].append(n.id)
            continue
        if not n.location.valid():
            continue
        t = n.tags
        if "traffic_sign" in t and is_city_limit(t.get("traffic_sign")):
            d = t.get("traffic_sign:direction") or t.get("direction")
            raw.append((n.id, town_name(t.get("name")), n.location.lon, n.location.lat,
                        d if d in ("forward", "backward") else None))
            ways_of[n.id] = []
        if t.get("place") in PLACE_KINDS and t.get("name"):
            places.append((t.get("name"), t.get("place"), _population(t.get("population")),
                           n.location.lon, n.location.lat))
    out = []
    rings_xy, built_xy = [], []
    if raw:
        rd = _Residential()
        try:
            read_areas(rd, input_path)
        except RuntimeError:
            rd.rings = []
        extra = _relation_outers(input_path)
        rd.rings.extend(extra)
        rd.built.extend(extra)
        for ring in rd.rings:
            arr = np.array(ring, float)
            rings_xy.append(projector.forward(arr[:, 0], arr[:, 1]))
        built_xy = []
        for ring in rd.built:
            arr = np.array(ring, float)
            built_xy.append(projector.forward(arr[:, 0], arr[:, 1]))
    if raw:
        arr = np.array([[r[2], r[3]] for r in raw], float)
        xy = projector.forward(arr[:, 0], arr[:, 1])
        pxy = projector.forward(np.array([p[3] for p in places], float), np.array([p[4] for p in places], float)) \
            if places else np.zeros((0, 2))
        s = profile.scale_h
        for r, (x, y) in zip(raw, xy):
            kind, pop, at, best = None, None, None, PLACE_REACH_M
            for p, (px, py) in zip(places, pxy):
                if r[1] and p[0] == r[1]:
                    d = math.hypot(px - x, py - y)
                    if d < best:
                        best, kind, pop, at = d, p[1], p[2], [round(float(px / s), 1), round(float(-py / s), 1)]
            # Tafel ohne Namen: die nächsten Orte (der Writer nimmt den auf der Ortsseite)
            near = []
            if not r[1]:
                cand = sorted((math.hypot(px - x, py - y), p, px, py) for p, (px, py) in zip(places, pxy)
                              if p[1] in NEAR_KINDS)
                near = [{"name": p[0], "place": p[1], "population": p[2],
                         "position": [round(float(px / s), 1), round(float(-py / s), 1)]}
                        for d, p, px, py in cand[:3] if d <= NEAR_REACH_M]
            res = []
            for rxy in rings_xy:
                if (rxy[:, 0].min() - RESIDENTIAL_REACH_M <= x <= rxy[:, 0].max() + RESIDENTIAL_REACH_M and
                        rxy[:, 1].min() - RESIDENTIAL_REACH_M <= y <= rxy[:, 1].max() + RESIDENTIAL_REACH_M):
                    res.append([[round(float(px / s), 1), round(float(-py / s), 1)] for px, py in rxy])
            inside = [[[round(float(qx / s), 1), round(float(-qy / s), 1)] for qx, qy in b] for b in built_xy
                      if _contains(b, x, y)]
            out.append({"osm": r[0], "name": r[1], "position": [round(float(x / s), 2), round(float(-y / s), 2)],
                        "direction": r[4], "place": kind, "population": pop, "place_position": at,
                        "residential": res, "ways": sorted(set(ways_of.get(r[0], []))),
                        "built_up": inside, "near_places": near})
    return out, {"read": len(out), "with_place": sum(1 for e in out if e["place"])}


MAP_PLACE_KINDS = ("city", "town", "village")


def place_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """Orte für die Städtenamen der Weltkarte: place=city/town/village mit name als [{osm, name, place,
    population, position [x, z]}]."""
    raw = []
    fp = osmium.FileProcessor(input_path, osmium.osm.NODE).with_filter(osmium.filter.KeyFilter("place"))
    for n in fp:
        t = n.tags
        if t.get("place") in MAP_PLACE_KINDS and t.get("name") and n.location.valid():
            raw.append((n.id, t.get("name"), t.get("place"), _population(t.get("population")),
                        n.location.lon, n.location.lat))
    out = []
    if raw:
        arr = np.array([[r[4], r[5]] for r in raw], float)
        xy = projector.forward(arr[:, 0], arr[:, 1])
        s = profile.scale_h
        for r, (x, y) in zip(raw, xy):
            out.append({"osm": r[0], "name": r[1], "place": r[2], "population": r[3],
                        "position": [round(float(x / s), 1), round(float(-y / s), 1)]})
    by_kind = {}
    for e in out:
        by_kind[e["place"]] = by_kind.get(e["place"], 0) + 1
    return out, {"read": len(out), "by_kind": by_kind}
