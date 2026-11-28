# SPDX-License-Identifier: GPL-3.0-or-later
"""Ortstafeln (traffic_sign=city_limit bzw. DE:310/DE:311) als Punkte in Spielkoordinaten."""
from __future__ import annotations

import numpy as np
import osmium


def is_city_limit(value) -> bool:
    parts = [p.strip() for p in str(value or "").replace(",", ";").split(";")]
    return any(p in ("city_limit", "DE:310", "DE:311") or p.endswith(":city_limit") for p in parts)


def city_limit_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, name, position [x, z], direction}] – direction: OSM direction=* bzw. traffic_sign:direction
    (forward/backward, sonst None)."""
    raw = []
    fp = osmium.FileProcessor(input_path, osmium.osm.NODE).with_filter(osmium.filter.KeyFilter("traffic_sign"))
    for n in fp:
        if not is_city_limit(n.tags.get("traffic_sign")) or not n.location.valid():
            continue
        d = n.tags.get("traffic_sign:direction") or n.tags.get("direction")
        raw.append((n.id, n.tags.get("name"), n.location.lon, n.location.lat,
                    d if d in ("forward", "backward") else None))
    out = []
    if raw:
        arr = np.array([[r[2], r[3]] for r in raw], float)
        xy = projector.forward(arr[:, 0], arr[:, 1]) / profile.scale_h
        for r, (x, y) in zip(raw, xy):
            out.append({"osm": r[0], "name": r[1], "position": [round(float(x), 2), round(float(-y), 2)],
                        "direction": r[4]})
    return out, {"read": len(out)}
