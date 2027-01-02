# SPDX-License-Identifier: GPL-3.0-or-later
"""Abbiegespuren (``turn:lanes``): welche Ausfahrt zu welcher Richtung gehört und die Pfeile auf der Fahrbahn.

Winkel in Grad, rechts positiv. Maße in Spielmetern.
"""
from __future__ import annotations

import math

import numpy as np
import shapely
from shapely.affinity import translate
from shapely.geometry import LineString, Polygon
from shapely.ops import unary_union

ANGLES = {"sharp_left": -135, "left": -90, "slight_left": -35, "through": 0, "slight_right": 35, "right": 90, "sharp_right": 135, "reverse": -180,
          "merge_to_left": -35, "merge_to_right": 35}
LEFTWARDS, RIGHTWARDS = {"left", "slight_left", "sharp_left", "reverse"}, {"right", "slight_right", "sharp_right"}
AHEAD = 25.0                 # so weit weicht eine Ausfahrt höchstens ab, auf der es geradeaus weitergeht, wenn keine andere gerader liegt
LENGTH, STEM, HEAD, HALF = 5.0, 0.1, 1.4, 0.42      # Pfeil: Länge, halbe Breite des Schafts, Länge und halbe Breite der Spitze


def left_only(lanes: tuple | None) -> int:
    """So viele Spuren führen nur nach links."""
    return next((i for i, t in enumerate(lanes or ()) if not t or t - LEFTWARDS), len(lanes or ()))


def right_only(lanes: tuple | None) -> int:
    """So viele Spuren führen nur nach rechts."""
    return next((i for i, t in enumerate((lanes or ())[::-1]) if not t or t - RIGHTWARDS), len(lanes or ()))


def leads(lane, angle: float) -> bool:
    """Führt eine Spur in diese Richtung?"""
    return any(w * angle > 0 if abs(angle) > AHEAD else abs(w) <= AHEAD for w in (0 if t.startswith("merge") else ANGLES.get(t, 0) for t in lane or {"through"}))


def exits(lanes: tuple, angles: dict) -> dict:
    """Spuren je Ausfahrt: {Ausfahrt: [Nummern der Spuren]}. ``angles``: erlaubte Ausfahrten mit ihrem Winkel. Eine Spur ohne Angabe führt geradeaus;
    merge_to_* kündigt nur ihr Ende an."""
    if not angles:
        return {}
    order = sorted(angles, key=lambda o: angles[o])
    straight = min(order, key=lambda o: abs(angles[o]))
    res: dict = {}
    for i, lane in enumerate(lanes):
        for turn in lane or {"through"}:
            want = 0 if turn.startswith("merge") else ANGLES.get(turn)
            if want is None:
                continue
            if want == 0:
                hit = straight if abs(angles[straight]) < 60 else None
            else:
                side = [o for o in order if (o != straight or abs(angles[o]) > AHEAD) and angles[o] * want > 0]
                hit = min(side, key=lambda o: abs(angles[o] - want), default=None)
            if hit is not None and i not in res.setdefault(hit, []):
                res[hit].append(i)
    return {o: sorted(v) for o, v in res.items() if v}


def lane_pairs(into: list, angle: float, far: np.ndarray, near: float) -> set:
    """Verbindungen der Spuren ``into`` mit denen einer Ausfahrt: {(Spur hinein, Spur hinaus)}. Abbieger bleiben in ihrer Reihenfolge, links von der
    linken Spur an, rechts von der rechten; geradeaus geht es auf die nächste Spur, ``far``: seitlicher Abstand jeder von jeder."""
    n = far.shape[1]
    if angle < -45:
        return {(li, min(k, n - 1)) for k, li in enumerate(into)}
    if angle > 45:
        return {(li, max(n - len(into) + k, 0)) for k, li in enumerate(into)}
    res = {(li, int(far[li].argmin())) for li in into}
    for lo in range(n):
        li = min(into, key=lambda i: far[i, lo])
        if far[li, lo] < near:
            res.add((li, lo))
    return res


def _branch(angle: float, low: float) -> list:
    """Ast eines Pfeils: Schaft und Spitze, von unten nach oben (x rechts, y voraus)."""
    if angle == 0:
        line, end, way = [(0, 0), (0, LENGTH - HEAD)], (0, LENGTH - HEAD), 0.0
    else:
        r, a, side = 0.55 if abs(angle) < 180 else 0.45, math.radians(abs(angle)), math.copysign(1, angle)
        arc = [(side * r * (1 - math.cos(t)), low + r * math.sin(t)) for t in np.linspace(0, a, 10)]
        out = 0.25
        end = (arc[-1][0] + side * out * math.sin(a), arc[-1][1] + out * math.cos(a))
        line, way = [(0, 0), *arc, end], math.radians(angle)
    f, n = np.array([math.sin(way), math.cos(way)]), np.array([math.cos(way), -math.sin(way)])
    head = HEAD if angle == 0 else 0.95
    return [LineString(line).buffer(STEM, cap_style="flat", join_style="mitre"), Polygon([end - n * HALF, end + f * head, end + n * HALF])]


def arrow(turns) -> np.ndarray:
    """Dreiecke [(3 Punkte [x, y])] des Pfeils für eine Spur, seine Mitte bei (0, 0), y zeigt in Fahrtrichtung."""
    angles = sorted({ANGLES[t] for t in turns if t in ANGLES}, key=abs)
    if not angles:
        return np.empty((0, 3, 2))
    with_ahead = 0 in angles
    shape = unary_union([g for a in angles for g in _branch(a, 1.7 if with_ahead else 2.6)])
    shape = translate(shape.buffer(0), 0, -LENGTH / 2)
    tri = [shapely.constrained_delaunay_triangles(g) for g in getattr(shape, "geoms", [shape])]
    return shapely.get_coordinates(np.concatenate([shapely.get_parts(t) for t in tri])).reshape(-1, 4, 2)[:, :3]
