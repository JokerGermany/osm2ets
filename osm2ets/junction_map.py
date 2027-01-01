# SPDX-License-Identifier: GPL-3.0-or-later
"""Kreuzung auf der Übersichtskarte und im Navi des Spiels: Kartenpunkte des Prefabs (.ppd).

Jeder Arm führt zu seinem OSM-Knoten, innere Straßen verbinden die Knoten, gebogene Straßen mit Punkten dazwischen; ein
Kreisverkehr wird so ein Ring. Die Linie der Route läuft wie in den Modellen des Spiels immer über eine gemeinsame Mitte.
"""
from __future__ import annotations

import math

import numpy as np
from shapely.geometry import LineString

NEIGHBOURS = 6           # so viele Nachbarn fasst ein Kartenpunkt
SMOOTH = 1.0             # so weit dürfen die Linien neben der Straße liegen (m)
STRAIGHT = 254           # Wert der Mitte einer einfachen Kreuzung (wie an deutschen Einmündungen)


def map_points(shape, nodes: list, positions: list) -> list[dict]:
    """``nodes``: Arme mit Verkehr in der Reihenfolge der Knoten, ``positions``: deren Lage. Punkte mit ``position``, ``node`` (Knoten, an dem
    der Punkt liegt), ``route`` (gehört zur Linie der Route), ``oneway``, ``bend`` (Knick, 0…255) und ``next`` (Nachbarn)."""
    points: list[dict] = []

    def add(p, node=None, route=False, oneway=False) -> int:
        points.append({"position": np.asarray(p, float), "node": node, "route": route, "oneway": oneway, "bend": 0, "next": []})
        return len(points) - 1

    def join(a: int, b: int) -> None:
        points[a]["next"].append(b)
        points[b]["next"].append(a)
    arms = [add(p, k) for k, p in enumerate(positions)]
    inner: dict = {}

    def at(ref: int, p) -> int:
        """Punkt eines OSM-Knotens; sind seine Plätze belegt, ein weiterer an derselben Stelle."""
        k = inner.get(ref)
        if k is None or len(points[k]["next"]) >= NEIGHBOURS - 1:
            inner[ref] = add(p)
            if k is not None:
                join(k, inner[ref])
        return inner[ref]
    number = {m.arm: k for k, m in enumerate(nodes)}
    for b in shape.bands:
        if b.arm is not None and b.arm not in number:
            continue
        line = np.array(LineString(b.axis).simplify(SMOOTH).coords)
        y = b.p[[int(np.hypot(*(b.axis - q).T).argmin()) for q in line], 1]
        line = np.column_stack([line[:, 0], y, line[:, 1]])
        ends = (b.edge.a, b.edge.b)
        last = arms[number[b.arm]] if b.arm is not None and b.sign < 0 else at(ends[0], line[0])
        for q in line[1:-1]:
            k = add(q, oneway=b.edge.oneway)
            join(last, k)
            last = k
        join(last, arms[number[b.arm]] if b.arm is not None and b.sign > 0 else at(ends[1], line[-1]))
    if len(points) == len(arms) + 1:                 # alle Arme treffen sich in einem Punkt: eine Linie für Karte und Route
        for p in points:
            p["route"] = True
        points[-1]["bend"] = STRAIGHT
        return points
    for p in points[len(arms):]:
        p["bend"] = _bend(p["position"], [points[k]["position"] for k in p["next"]])
    middle = np.mean([points[k]["position"] for k in inner.values()], axis=0)
    route = [add(p, k, True) for k, p in enumerate(positions)]
    centre = add(middle, route=True)
    points[centre]["bend"] = STRAIGHT
    for k in route:
        join(k, centre)
    return points


def _bend(p, neighbours: list) -> int:
    """Knick der geradesten Linie durch einen Punkt: 255 · tan(halber Winkel), wie in den Modellen des Spiels gemessen."""
    d = [(q - p)[[0, 2]] for q in neighbours]
    turns = [math.pi - math.acos(float(np.clip(a @ b / max(np.hypot(*a) * np.hypot(*b), 1e-9), -1, 1))) for i, a in enumerate(d) for b in d[:i]]
    return min(254, int(255 * math.tan(min(min(turns), 3.0) / 2))) if turns else 0
