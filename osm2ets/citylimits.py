# SPDX-License-Identifier: GPL-3.0-or-later
"""Ortstafeln (traffic_sign=city_limit bzw. DE:310/DE:311) als Punkte in Spielkoordinaten, mit der Art der
Ortschaft (place=* gleichen Namens in der Nähe) für das Gebiet „innerorts“ im Spiel."""
from __future__ import annotations

import math

import numpy as np
import osmium

PLACE_KINDS = ("city", "town", "village", "hamlet", "suburb", "quarter", "neighbourhood", "isolated_dwelling")
PLACE_REACH_M = 10000.0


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
    place_position: der nächste Ort gleichen Namens (place=city/town/village/…, höchstens 10 km entfernt),
    sonst None."""
    raw, places = [], []
    fp = osmium.FileProcessor(input_path, osmium.osm.NODE)
    for n in fp:
        if not n.location.valid():
            continue
        t = n.tags
        if "traffic_sign" in t and is_city_limit(t.get("traffic_sign")):
            d = t.get("traffic_sign:direction") or t.get("direction")
            raw.append((n.id, t.get("name"), n.location.lon, n.location.lat,
                        d if d in ("forward", "backward") else None))
        if t.get("place") in PLACE_KINDS and t.get("name"):
            places.append((t.get("name"), t.get("place"), _population(t.get("population")),
                           n.location.lon, n.location.lat))
    out = []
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
            out.append({"osm": r[0], "name": r[1], "position": [round(float(x / s), 2), round(float(-y / s), 2)],
                        "direction": r[4], "place": kind, "population": pop, "place_position": at})
    return out, {"read": len(out), "with_place": sum(1 for e in out if e["place"])}
