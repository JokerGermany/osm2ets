# SPDX-License-Identifier: GPL-3.0-or-later
"""Brücken und Tunnel von Straßen, für deren Spurzahl das Spiel keine Vorlage hat oder auf denen ein Gehweg liegt (walks.py).

Die Fahrbahn besteht dort wie neben der Brücke aus Prefabs (junctions.py), aber aus eigenen: Sie enden genau an den Widerlagern bzw. Portalen und haben weder
Bankett noch Gelände. Überbau und Röhre baut der Writer als Modelle entlang einer Hilfslinie (``roads[]`` mit ``ghost``), die nicht als Straße in
die Karte kommt: Sie trägt die volle Breite, hält das Gelände unter der Brücke tief, lässt Wege hindurch und stellt die Stützen.
"""
from __future__ import annotations

from .road_types import BOTH, MOTORWAY, ONEWAY, TYPES

MORE, LAND, LANE = 8.0, 12.0, 50.0      # so weit (m) reichen sie über die Enden in OSM hinaus; so viel Straße gleicher Breite liegt mindestens davor, in einer
                                        # Richtung mehr: Dort entsteht oder endet eine Spur erst auf dem breiteren Teil (junctions.LANE_TAPER)
LEAST, NODE = 12.0, 15.0         # kürzeste Brücke dieser Art; so weit bleibt sie von einer Kreuzung weg, die auf ihr liegt (m)

_FAMILIES = [({**BOTH, (1, 1, 0): "country"}, ("country", "narrow")), ({**ONEWAY, (2, 0): "two_lanes", (1, 0): "ramp"}, ("two_lanes", "ramp", "one_lane")), (MOTORWAY, ())]


def widest(names) -> str | None:
    """Typ, der alle Spuren der genannten hat; None, wenn sie nicht zusammenpassen."""
    if len(names) == 1:
        return next(iter(names))
    for family, plain in _FAMILIES:
        size = {name: n for n, name in family.items()} | {"narrow": (1, 1, 0), "one_lane": (1, 0)}
        if all(n in size and (n in plain or n in family.values()) for n in names):
            first, second, *middle = zip(*(size[n] for n in names))
            return family[(max(first), max(second), *(max(0, *m) + min(0, *m) for m in middle))]
    return None


def plan(types: list, bridges: list, tunnels: list, walked: list = ()) -> tuple[list, list]:
    """Straßentypen entlang einer Straße und Abschnitte [von, bis, "bridge" | "tunnel"] ohne Vorlage
    oder mit Gehweg (``walked``: diese Brücken und Tunnel). Eine Brücke ist von einem Ende zum anderen gleich breit."""
    total, found = types[-1][1], []
    for a, b, kind in sorted([*((a, b, "bridge") for a, b in bridges), *((a, b, "tunnel") for a, b in tunnels)]):
        walk = [a, b] in walked
        a, b = max(0.0, a - MORE), min(total, b + MORE)
        if not walk and all(TYPES[n].template for u, v, n in types if u < b and v > a):
            continue
        if found and a - found[-1][1] < 2 * LAND and kind == found[-1][2]:
            found[-1][1] = b
        elif not found or a - found[-1][1] >= 2 * LAND:
            found.append([a, b, kind])
    for a, b, _ in found:
        name = widest({n for u, v, n in types if u < b and v > a})
        if name is None:
            continue
        land = LAND if name in BOTH.values() else LANE
        u, v = max(0.0, a - land), min(total, b + land)
        u, v = (0.0 if u < 1 else u), (total if total - v < 1 else v)
        parts = [[s, min(t, u), n] for s, t, n in types if s < u - 1e-6] + [[u, v, name]] + [[max(s, v), t, n] for s, t, n in types if t > v + 1e-6]
        types = []
        for s, t, n in parts:                                # gleiche Nachbarn und Schnipsel zusammenfassen
            if types and (types[-1][2] == n or t - s < 1):
                types[-1][1] = t
            else:
                types.append([s, t, n])
    return types, found


def clear_of(spans: list, crossings: list) -> list:
    """Abschnitte ohne die Stellen, an denen auf ihnen Kreuzungen liegen."""
    res = []
    for a, b, kind in spans:
        inside = sorted(s for s in crossings if a - NODE < s < b + NODE)
        for u, v in zip([a, *(s + NODE for s in inside)], [*(s - NODE for s in inside), b]):
            u, v = max(a, u), min(b, v)
            if v - u >= LEAST:
                res.append([u, v, kind])
    return res
