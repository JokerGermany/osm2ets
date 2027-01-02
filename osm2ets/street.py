# SPDX-License-Identifier: GPL-3.0-or-later
"""Gebaute Straße: Linie mit Höhen, OSM-Knoten und Straßentypen entlang der Linie und die Fläche samt Bankett."""
from __future__ import annotations

import numpy as np
from scipy.spatial import cKDTree

from .road_types import TYPES, RoadType

STEP = 5.0               # Abstand der Punkte einer Linie (Spielmeter)
SAMPLE = 1.0             # Abstand der Stellen, an denen die Breiten zweier Straßen verglichen werden (Spielmeter)


def length(p: np.ndarray) -> np.ndarray:
    """Weg entlang der Punkte (waagrecht)."""
    return np.concatenate([[0.0], np.cumsum(np.hypot(p[1:, 0] - p[:-1, 0], p[1:, -1] - p[:-1, -1]))])


def right_of(d: np.ndarray) -> np.ndarray:
    """Einheitsvektor rechts der Richtung d (x Ost, z Süd)."""
    n = np.stack([-d[..., 1], d[..., 0]], -1)
    return n / np.maximum(np.hypot(n[..., 0], n[..., 1]), 1e-9)[..., None]


class Curve:
    """Linie aus Punkten [x, y, z], dazwischen die Kurve, die auch der Writer legt (Hermite, Ableitung aus den Nachbarpunkten)."""

    def __init__(self, line: np.ndarray, closed: bool = False):
        self.p, self.closed = np.asarray(line, float), closed
        self.s = length(self.p)
        self.total = float(self.s[-1])
        n = len(self.p)
        step = np.diff(self.p, axis=0) / np.maximum(np.diff(self.s), 1e-9)[:, None]
        t = np.empty_like(self.p)
        if n > 2:
            t[1:-1] = (self.p[2:] - self.p[:-2]) / np.maximum(self.s[2:] - self.s[:-2], 1e-9)[:, None]
            t[0], t[-1] = 2 * step[0] - t[1], 2 * step[-1] - t[-2]
            if closed:
                t[0] = t[-1] = (self.p[1] - self.p[-2]) / (self.s[1] + self.s[-1] - self.s[-2])
        else:
            t[:] = step[0]
        self.t = t

    def at(self, s) -> tuple[np.ndarray, np.ndarray]:
        """Lage und Ableitung nach dem Weg; geschlossene Linien zählen über den Anfang hinaus weiter, offene enden gerade."""
        s = np.atleast_1d(np.asarray(s, float))
        over = np.zeros(len(s))
        if self.closed:
            s = np.mod(s, self.total)
        else:
            inside = np.clip(s, 0.0, self.total)
            over, s = s - inside, inside
        i = np.clip(np.searchsorted(self.s, s, side="right") - 1, 0, len(self.p) - 2)
        h = (self.s[i + 1] - self.s[i])[:, None]
        u = (s - self.s[i])[:, None] / np.maximum(h, 1e-9)
        a, b, ta, tb = self.p[i], self.p[i + 1], self.t[i] * h, self.t[i + 1] * h
        p = (2 * u**3 - 3 * u**2 + 1) * a + (u**3 - 2 * u**2 + u) * ta + (3 * u**2 - 2 * u**3) * b + (u**3 - u**2) * tb
        d = ((6 * u**2 - 6 * u) * (a - b) + (3 * u**2 - 4 * u + 1) * ta + (3 * u**2 - 2 * u) * tb) / np.maximum(h, 1e-9)
        return p + over[:, None] * d, d


class Street(Curve):
    """``refs``: OSM-Knoten und ihre Stelle auf der Linie, ``types``: Straßentypen [von, bis, Name] entlang der Linie."""

    def __init__(self, road: dict, line: np.ndarray, refs: list, types: list, closed: bool = False):
        super().__init__(line, closed)
        self.road, self.types = road, types
        self.refs: dict = {}
        for ref, s in refs:
            if ref >= 0:
                self.refs.setdefault(int(ref), []).append(float(s))
        at = np.linspace(0, self.total, max(2, int(self.total / SAMPLE) + 1))
        p, d = self.at(np.minimum(at, self.total - 1e-6) if closed else at)
        self.x, self.y = p[:, [0, 2]], p[:, 1]
        self.dir = d[:, [0, 2]] / np.maximum(np.hypot(d[:, 0], d[:, 2]), 1e-9)[:, None]
        wide = [self.type_at(s) for s in at]
        self.left, self.right = np.array([t.left + t.rim for t in wide]), np.array([t.right + t.rim for t in wide])
        self.half = float(max(self.left.max(), self.right.max()))
        self.level = np.zeros(len(at), int)          # 1 auf einer Brücke, −1 im Tunnel
        for spans, level in ((road["bridges"], 1), (road.get("tunnels", ()), -1)):
            for a, b in spans:
                self.level[(at >= a) & (at <= b)] = level
        self.tree = cKDTree(self.x)
        self.lo, self.hi = self.x.min(axis=0) - self.half - 0.5, self.x.max(axis=0) + self.half + 0.5

    def name_at(self, s: float) -> str:
        """Straßentyp an dieser Stelle."""
        return next((n for a, b, n in self.types if a <= s < b), self.types[-1][2])

    def type_at(self, s: float) -> RoadType:
        return TYPES[self.name_at(s)]

    def entry(self, a: float, b: float, start=None, end=None) -> dict:
        """Abschnitt von a bis b fürs Zwischenformat (``start``, ``end``: woran er anschließt)."""
        whole = a <= 0 and b >= self.total and not self.closed
        p = self.p if whole else self.at(np.linspace(a, b, max(2, int(round((b - a) / STEP)) + 1)))[0]
        if not whole and self.road.get("mouths"):            # sie schwenkt am Ende ein (roads._square): eigene Punkte statt grober Schritte
            p = self.at(np.concatenate([[a], self.s[(self.s > a + 0.3) & (self.s < b - 0.3)], [b]]))[0]
        laps = (0.0, self.total) if self.closed else (0.0,)
        bridges, tunnels = ([[max(u + lap, a) - a, min(v + lap, b) - a] for lap in laps for u, v in self.road.get(k, ())] for k in ("bridges", "tunnels"))
        points = [q for lap in laps for q, s in zip(self.road["points"], self.road["on"]) if a - 0.01 <= s + lap <= b + 0.01]
        # bündig an der Kante einer anderen Straße (roads._square): kein freies Ende, das Gelände bleibt darunter
        flush = self.road.get("flush") or (False, False)
        ends = [{"direction": [round(float(v), 5) for v in d / np.linalg.norm(d)]} if on else None
                for on, d in zip((flush[0] and a <= 0 and not self.closed, flush[1] and b >= self.total and not self.closed), self.at([a, b])[1])]
        start, end = start or ends[0], end or ends[1]
        return {**{k: self.road[k] for k in ("osm", "highway", "ref", "lanes", "oneway", "half", "ways")}, "closed": bool(self.road.get("closed")), "type": self.name_at(((a + b) / 2) % (self.total + 1e-9)),
                "line": [[round(float(v), 3) for v in q] for q in p], "bridges": [[round(float(u), 2), round(float(v), 2)] for u, v in bridges if v - u > 0.05],
                "tunnels": [self._tunnel(a, round(float(u), 2), round(float(v), 2)) for u, v in tunnels if v - u > 0.05],
                "points": [[round(float(v), 2) for v in q] for q in points], "start": start, "end": end}

    def _tunnel(self, a: float, u: float, v: float) -> dict:
        """Tunnel von u bis v auf dem Abschnitt ab a: Weg, lichte Höhe und Überdeckung (tunnels.py)."""
        from .bridges import clearance
        from .tunnels import cover, way_at
        w = way_at(self.road["ways"], self.at((a + (u + v) / 2) % (self.total + 1e-9))[0][0, [0, 2]])
        return {"osm": w["id"], "from": u, "to": v, "clear": clearance(w["highway"], w["maxheight"]), "cover": cover(w["highway"])}

    def touches(self, p: np.ndarray, margin: float) -> bool:
        return bool((p.max(axis=0) + margin >= self.lo).all() and (p.min(axis=0) - margin <= self.hi).all())

    def aside(self, x: np.ndarray, reach: float = np.inf) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """Je Punkt: Abstand nach rechts, Überstand vor oder hinter der Straße, nächste Stelle (−1: weiter als ``reach``)."""
        d, k = self.tree.query(x, distance_upper_bound=reach)
        far = k >= len(self.x)
        k = np.where(far, 0, k)
        v, t = x - self.x[k], self.dir[k]
        return v[:, 1] * t[:, 0] - v[:, 0] * t[:, 1], np.abs((v * t).sum(axis=1)), np.where(far, -1, k)

    def on(self, x: np.ndarray, margin: float = 0.0) -> tuple[np.ndarray, np.ndarray]:
        """Welche Punkte liegen neben oder auf der Straße (nicht vor oder hinter ihr), höchstens ``margin`` neben dem
        Bankett? Dazu die nächsten Stellen."""
        side, along, k = self.aside(x, self.half + max(margin, 0) + SAMPLE)
        return (k >= 0) & (along < SAMPLE) & (side < self.right[k] + margin) & (side > -self.left[k] - margin), np.maximum(k, 0)


class Area:
    """Fläche einer Kreuzung samt Bankett, abgefragt wie eine Straße."""

    def __init__(self, polygon, rim: np.ndarray, refs):
        import shapely
        self.polygon, self.refs, self.half = polygon, {int(r): [0.0] for r in refs}, 0.0
        shapely.prepare(polygon)
        self.x, self.y = rim[:, [0, 2]], rim[:, 1]
        self.tree = cKDTree(self.x)
        self.level = np.zeros(len(rim), int)
        self.lo, self.hi = self.x.min(axis=0) - 0.5, self.x.max(axis=0) + 0.5

    touches = Street.touches

    def on(self, x: np.ndarray, margin: float = 0.0) -> tuple[np.ndarray, np.ndarray]:
        import shapely
        g = self.polygon if abs(margin) < 1e-6 else self.polygon.buffer(margin)
        return shapely.contains_xy(g, x[:, 0], x[:, 1]), self.tree.query(x)[1]
