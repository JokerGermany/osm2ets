# SPDX-License-Identifier: GPL-3.0-or-later
"""Sichtlinie von den Straßen der Karte aus: Gelände, OSM-Gebäude und Wald verdecken.

Damit enden Sichtstücke (extras.visible_roads) dort, wo man sie nicht mehr sieht, statt in fester Entfernung.
Gerechnet wird in Echtmetern (Projektion der Karte)."""
from __future__ import annotations

import logging

import numpy as np

log = logging.getLogger(__name__)

EYE_M = 2.5             # Auge des Fahrers über der Fahrbahn
TARGET_M = 0.5          # so hoch über dem Boden muss die Straße am Ziel zu sehen sein
EYE_STEP_M = 10.0
RAY_STEP_M = 5.0
TERRAIN_TOL_M = 0.3     # Geländemodell und Fahrbahn weichen etwas voneinander ab
FOREST_IN_M = 10.0      # so tief sieht man in einen Wald hinein
FOREST_H_M = 15.0
BATCH = 24


class Sight:
    """``height(xy)``: Geländehöhe; ``buildings``: [(Ring Nx2, Höhe)]; ``forests``: [(Außenring, [Innenringe])]."""

    def __init__(self, height, range_m: float, buildings=(), forests=()):
        from shapely import STRtree
        from shapely.geometry import Polygon
        from shapely.validation import make_valid
        self.height = height
        self.range_m = range_m
        self.eyes = np.zeros((0, 3))

        def poly(outer, inner=()):
            g = Polygon(outer, inner)
            return g if g.is_valid else make_valid(g)

        self.b_geo = [poly(r) for r, _ in buildings if len(r) >= 4]
        self.b_h = np.array([h for r, h in buildings if len(r) >= 4], float)
        self.f_geo = [poly(o, i) for o, i in forests if len(o) >= 4]
        self.b_tree = STRtree(self.b_geo) if self.b_geo else None
        self.f_tree = STRtree(self.f_geo) if self.f_geo else None
        self.checked = 0

    def add_eyes(self, lines) -> None:
        """Augen alle EYE_STEP_M entlang der Straßenlinien (Nx2 in Echtmetern)."""
        out = [self.eyes[:, :2]]
        for p in lines:
            p = np.asarray(p, float)
            for a, b in zip(p, p[1:]):
                n = max(1, int(np.ceil(np.hypot(*(b - a)) / EYE_STEP_M)))
                out.append(a + (np.arange(n) / n)[:, None] * (b - a))
            out.append(p[-1:])
        xy = np.concatenate(out)
        self.eyes = np.column_stack([xy, np.asarray(self.height(xy), float) + EYE_M])
        self.eyes = self.eyes[np.isfinite(self.eyes[:, 2])]

    def seen(self, q) -> bool:
        """Sieht man den Punkt (x, y) von irgendeinem Auge in höchstens ``range_m`` Entfernung?"""
        q = np.asarray(q, float)
        self.checked += 1
        d = np.hypot(self.eyes[:, 0] - q[0], self.eyes[:, 1] - q[1])
        idx = np.flatnonzero(d <= self.range_m)
        if not len(idx):
            return False
        idx = idx[np.argsort(d[idx])]
        z = float(np.asarray(self.height(q[None, :]), float)[0]) + TARGET_M
        if not np.isfinite(z):
            return False
        for k in range(0, len(idx), BATCH):
            if self._any_free(self.eyes[idx[k:k + BATCH]], d[idx[k:k + BATCH]], q, z):
                return True
        return False

    def _any_free(self, eyes, dist, q, z) -> bool:
        import shapely
        n = max(2, int(np.ceil(dist.max() / RAY_STEP_M)))
        t = np.arange(1, n) / n                                  # 0 = Auge, 1 = Ziel
        pts = eyes[:, None, :2] + t[None, :, None] * (q - eyes[:, None, :2])
        ray = eyes[:, 2:3] + t[None, :] * (z - eyes[:, 2:3])
        g = np.asarray(self.height(pts.reshape(-1, 2)), float).reshape(ray.shape)
        free = ~(np.nan_to_num(g, nan=-1e9) > ray + TERRAIN_TOL_M).any(axis=1)
        if not free.any():
            return False
        eyes, dist = eyes[free], dist[free]
        rays = shapely.linestrings(np.stack([eyes[:, :2], np.repeat(q[None, :], len(eyes), axis=0)], axis=1))
        blocked = np.zeros(len(eyes), bool)
        for tree, geo, forest in ((self.b_tree, self.b_geo, False), (self.f_tree, self.f_geo, True)):
            if tree is None or blocked.all():
                continue
            for i, j in zip(*tree.query(rays, predicate="intersects")):
                if blocked[i]:
                    continue
                cut = rays[i].intersection(geo[j])
                if forest and cut.length < FOREST_IN_M or not forest and cut.length < 0.5:
                    continue
                m = np.array(cut.centroid.coords[0])
                u = np.hypot(*(m - eyes[i, :2])) / max(dist[i], 1e-6)
                top = float(np.asarray(self.height(m[None, :]), float)[0]) + (FOREST_H_M if forest else self.b_h[j])
                if top > eyes[i, 2] + u * (z - eyes[i, 2]):
                    blocked[i] = True
        return not blocked.all()


def read_sight(input_path: str, height, projector, range_m: float) -> Sight:
    """Sichtprüfung mit den Gebäuden und Wäldern der OSM-Datei. Ist die Datei nicht nach IDs sortiert, zählen nur
    Gebäude aus geschlossenen Wegen."""
    from . import buildings as B
    from . import forests as F
    from .multipolygon import read_areas

    def fwd(ll):
        a = np.asarray(ll, float)
        return projector.forward(a[:, 0], a[:, 1])

    rd = B._AreaReader(frozenset())
    try:
        read_areas(rd, input_path)
    except RuntimeError:
        rd = B._Reader(frozenset(), closed_ways=True)
        rd.apply_file(input_path, locations=True)
    blds = []
    for _, tags, ll in rd.buildings:
        h, levels = B.parse_height({k: v for k, v in tags.items() if v is not None})
        blds.append((fwd(ll), h if h is not None else levels * 3 + 2 if levels is not None else 8.0))
    fr = F._Reader()
    try:
        read_areas(fr, input_path)
    except RuntimeError:
        fr.forests = []
    return Sight(height, range_m, blds, [(fwd(o), [fwd(r) for r in inner if len(r) >= 4]) for _, _, o, inner in fr.forests])
