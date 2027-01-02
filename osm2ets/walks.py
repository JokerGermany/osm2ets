# SPDX-License-Identifier: GPL-3.0-or-later
"""Gehwege am Fahrbahnrand (``sidewalk``, ``sidewalk:left``, ``sidewalk:right``, ``sidewalk:both``).

Maße und Bilder wie am Straßenrand „ger_sidewalk_3m_a“ des Spiels: Rinne, Bordstein, 3 m Pflaster. Straßen mit Gehweg bestehen dort ganz aus eigenen Prefabs
(junctions.py), damit er ohne Naht um die Ecken läuft. Über eine Zufahrt ohne eigene Fahrbahnmarkierung läuft er abgesenkt weiter. ``separate`` ist in OSM als
eigener Weg gezeichnet und zählt hier nicht. Brücken und Tunnel mit Gehweg bestehen ebenfalls aus Prefabs (spans.py), Überbau und Röhre sind um ihn breiter.
"""
from __future__ import annotations

import numpy as np

WIDTH, KERB, GUTTER = 3.0, 0.1, 0.6          # Breite des Gehwegs, Höhe des Bordsteins, Breite der Rinne davor (m)
LEVEL, LOWER = 0.035, 1.0                    # so hoch liegt er vor einer Zufahrt; auf so vielen Metern senkt er sich dorthin
LEAD = 6.0                                   # so weit vor und hinter dem Gehweg besteht die Straße schon aus Prefabs (m)
CLEAR = 8.0                                  # so weit vor einer Brücke oder einem Tunnel ohne Gehweg endet er (m)
BEYOND = 14.0                                # so weit reicht er mindestens über eine Brücke oder einen Tunnel hinaus (m)
SHORTEST, MOUTH = 4.0, 45.0                  # kürzere Stücke entfallen; breitere Mündungen überquert er nicht (m)
TILE, SPREAD = 8.0, 0.064                    # Länge eines Bildes (m), sein Maßstab quer
YES = {"yes", "both", "left", "right"}


def sides(t) -> tuple[bool, bool]:
    """Gehweg links und rechts, in Richtung des Wegs."""
    v, res = t.get("sidewalk"), []
    for side in ("left", "right"):
        own = t.get(f"sidewalk:{side}") or t.get("sidewalk:both")
        res.append(own == "yes" if own else v in ("yes", "both", side))
    return tuple(res)


def carried(ranges: list, taken: list, crossings: list, keep: float) -> list:
    """Brücken und Tunnel [von, bis], über die ein Gehweg führt. Liegt eine Kreuzung auf ihnen oder dichter als ``keep`` m davor, bleibt es bei der Vorlage."""
    return [[u, v] for u, v in taken if sum(max(0.0, min(b, v) - max(a, u)) for a, b, *_ in ranges) > (v - u) / 2 and not any(u - keep < s < v + keep for s in crossings)]


def through(ranges: list, over: list, total: float) -> list:
    """Gehwege, die über die Brücken und Tunnel ``over`` ganz hinweg laufen."""
    res = list(ranges)
    for u, v in over:
        on = [r for r in ranges if r[0] < v and r[1] > u]
        res.append([max(0.0, u - BEYOND), min(total, v + BEYOND), any(r[2] for r in on), any(r[3] for r in on)])
    return sorted(res)


def spans(ranges: list, taken: list, total: float) -> tuple[list, list]:
    """Gehwege entlang einer Straße ohne die Stellen ``taken`` (Brücken und Tunnel ohne Gehweg): [von, bis, links?, rechts?], dazu die Abschnitte [von, bis], die deshalb aus
    Prefabs bestehen."""
    res = []
    for a, b, left, right in ranges:
        free = [(a, b)]
        for u, v in taken:
            free = [(x, y) for p, q in free for x, y in ((p, min(q, u - CLEAR)), (max(p, v + CLEAR), q)) if y > x]
        res += [[x, y, left, right] for x, y in free if y - x > SHORTEST]
    bare: list = []
    for a, b, *_ in sorted(res):
        a, b = (0.0 if a < LEAD + 3 else a - LEAD), (total if b > total - LEAD - 3 else b + LEAD)
        if bare and a < bare[-1][1] + 10:
            bare[-1][1] = max(b, bare[-1][1])
        else:
            bare.append([a, b])
    return res, bare


def along(street, s: np.ndarray, right: np.ndarray) -> np.ndarray:
    """Liegt dort auf dieser Seite einer Straße ein Gehweg?"""
    res = np.zeros(len(s), bool)
    if street.closed:
        s = s % street.total
    for a, b, *on in street.road.get("walks") or ():
        res |= (s > a - 0.01) & (s < b + 0.01) & np.where(right, on[1], on[0])
    return res
