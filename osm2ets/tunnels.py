# SPDX-License-Identifier: GPL-3.0-or-later
"""Unterführungen, die in OSM Tunnel sind (``tunnel=yes``): Die Straße darüber und ihr Damm laufen unverändert weiter, der untere Weg führt in
einer Röhre hindurch. ``tunnels[]`` je Straße: ``osm`` (Weg), ``from`` und ``to`` (Meter entlang ``line``, dort stehen die Portale), ``clear``
(lichte Höhe) und ``cover`` (Decke und Boden darüber, mindestens), beides in Metern.

Die Portale stehen, wo der Tunnel in OSM beginnt und endet. Läge die Stirnwand dort noch unter der oberen Straße oder deren Bankett, rücken sie nach
außen; bei schräger Kreuzung zählt die ganze Breite der Wand, bis die Böschung (1:1,5) vor ihr die Höhe der oberen Straße erreicht.
"""
from __future__ import annotations

import numpy as np
import shapely

from .road_types import FOOTWAYS, TYPES
from .street import length, right_of

LONGEST = 150.0          # längere Tunnel entfallen (Echtmeter)
COVER, FOOT_COVER = 0.8, 0.5     # Decke samt Überdeckung, unter der die obere Straße liegen kann (m)
EARTH = 2.5              # so viel höher als beide Enden liegt das Gelände über einem Tunnel, über dem keine Straße führt (m)
REACH = 3.0              # so weit vor den Portalen zeigt das Geländemodell schon den Damm (Echtmeter)
SLOPE, FLAT = 1.5, 0.5   # Böschung 1:1,5 und ebener Streifen neben dem Bankett (m), wie im Writer
WALL = 0.75              # so weit steht die Stirnwand mindestens neben dem Bankett der oberen Straße (m)
LONGER, ROOM = 12.0, 4.0         # so weit rückt ein Portal höchstens nach außen; so viel Straße bleibt bis zu einer Kreuzung (m)
WINGS = 16.0             # so weit seitlich der Mitte wird der Platz geprüft (m)


def cover(highway: str) -> float:
    return FOOT_COVER if highway in FOOTWAYS else COVER


def way_at(ways: list, x: np.ndarray) -> dict:
    """OSM-Weg, der an der Stelle x liegt."""
    def far(p):
        a, d = p[:-1], np.diff(p, axis=0)
        t = np.clip(((x - a) * d).sum(axis=1) / np.maximum((d ** 2).sum(axis=1), 1e-9), 0, 1)
        return float(np.hypot(*(a + t[:, None] * d - x).T).min())
    return min(ways, key=lambda w: far(w["p"]))


def _beside(line: np.ndarray, left: float, right: float, x: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Je Punkt [x, z]: Abstand zum Rand einer Straße (samt Bankett; auf ihr negativ), ihre Höhe an der nächsten Stelle und der Weg dorthin."""
    q = line[:, [0, 2]]
    a, d = q[:-1], np.diff(q, axis=0)
    u = np.clip(((x[:, None] - a) * d).sum(axis=2) / np.maximum((d ** 2).sum(axis=1), 1e-9), 0, 1)
    v = x[:, None] - (a + u[..., None] * d)
    far = np.hypot(v[..., 0], v[..., 1])
    k = far.argmin(axis=1)
    i = np.arange(len(x))
    u, v, far = u[i, k], v[i, k], far[i, k]
    on_right = (v * right_of(d)[k]).sum(axis=1) > 0
    s = length(line)
    return far - np.where(on_right, right, left), line[k, 1] + u * (line[k + 1, 1] - line[k, 1]), s[k] + u * (s[k + 1] - s[k])


def _lack(road: dict, at: float, outward: int, line: np.ndarray, s: np.ndarray, above: list, areas: list) -> float:
    """Wie viele Meter Platz an dieser Stelle für ein Portal fehlen (≤ 0: genug)."""
    p = np.array([np.interp(at, s, line[:, k]) for k in range(3)])
    d = np.array([np.interp(at + 1, s, line[:, k]) - np.interp(at - 1, s, line[:, k]) for k in (0, 2)])
    t = TYPES[road["type"]]
    half = max(t.left, t.right) + t.rim + max(road.get("beside") or (0.0,))
    side = np.arange(-WINGS, WINGS + 0.5, 1.0)
    x = p[[0, 2]] + right_of(d) * side[:, None]
    bank = p[1] + np.maximum(0.0, np.abs(side) - half - FLAT) / SLOPE + 0.3      # Gelände neben der Straße vor dem Portal
    worst = -np.inf

    def check(edge, y):
        nonlocal worst
        wall = (y > p[1] + 2.0) & (bank < y)        # so weit reicht die Stirnwand: bis das Gelände davor die Höhe der oberen Straße hat
        if wall.any():
            worst = max(worst, float((WALL - edge[wall]).max()))
    for other, l in above:
        o = TYPES[other["type"]]
        edge, y, u = _beside(l, o.left + o.rim, o.right + o.rim, x)
        free = np.zeros(len(x), bool)
        for a, b in other["bridges"]:
            free |= (u > a) & (u < b)
        check(np.where(free, np.inf, edge), y)
    for rim, ring in areas:
        points = shapely.points(x)
        inside = shapely.contains_xy(rim, x[:, 0], x[:, 1])
        edge = shapely.distance(shapely.boundary(rim), points) * np.where(inside, -1, 1)
        near = np.hypot(*(x[:, None] - ring[None][:, :, [0, 2]]).transpose(2, 0, 1)).argmin(axis=1)
        check(edge, ring[near, 1])
    return worst


def place_portals(roads: list, junctions: list) -> int:
    """Rückt die Portale aller Tunnel, wo nötig, nach außen; Rückgabe: Zahl der Tunnel."""
    count = 0
    lines = [np.array(r["line"]) for r in roads]
    rims = [np.array(j["rim"]) for j in junctions if not j.get("span")]
    shapes = [shapely.Polygon(p[:, [0, 2]]).buffer(0) for p in rims]
    for road, line in zip(roads, lines):
        s = length(line)
        for t in road["tunnels"]:
            # was über den Tunnel führt, auch knapp neben seinen Enden; was nur daneben liegt, schiebt kein Portal
            at = np.linspace(max(0.0, t["from"] - LONGER), min(float(s[-1]), t["to"] + LONGER), 40)
            axis = shapely.LineString(np.column_stack([np.interp(at, s, line[:, k]) for k in (0, 2)]))
            above = [(r, l) for r, l in zip(roads, lines) if r is not road and axis.crosses(shapely.LineString(l[:, [0, 2]]))]
            areas = [(a, p) for a, p in zip(shapes, rims) if axis.intersects(a)]
            for end, outward, at in (("from", -1, road["start"]), ("to", 1, road["end"])):
                room = ROOM if at and at.get("junction") is not None else 0.0
                last = room if outward < 0 else float(s[-1]) - room
                tries = [t[end] + outward * k / 2 for k in range(int(2 * LONGER) + 1)]
                tries = [x for x in tries if (x - last) * outward <= 0] or [last]
                lack = []
                for x in tries:
                    lack.append(_lack(road, x, outward, line, s, above, areas))
                    if lack[-1] <= 0:
                        break
                t[end] = round(float(tries[int(np.argmin(lack))]), 2)
            count += 1
        road["tunnels"] = [t for t in road["tunnels"] if t["to"] - t["from"] > ROOM]
    return count
