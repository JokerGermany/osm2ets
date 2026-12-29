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
FOREST_IN_M = 10.0      # so weit sieht man zwischen Bäumen hindurch (Strecke unterhalb der Wipfel)
FOREST_H_M = 15.0
BATCH = 24


class Sight:
    """``height(xy)``: Geländehöhe; ``buildings``: [(Ring Nx2, Höhe)]; ``forests``: [(Außenring, [Innenringe])]."""

    def __init__(self, height, range_m: float, buildings=(), forests=(), far_m: float = 0.0):
        import shapely
        from shapely import STRtree
        from shapely.geometry import Polygon
        from shapely.validation import make_valid
        self.height = height
        self.range_m = range_m
        self.far_m = max(far_m, range_m)        # so weit reicht seen(…, far=True)
        self.eyes = np.zeros((0, 3))

        def poly(outer, inner=()):
            g = Polygon(outer, inner)
            return g if g.is_valid else make_valid(g)

        self.b_geo = [poly(r) for r, _ in buildings if len(r) >= 4]
        self.b_h = np.array([h for r, h in buildings if len(r) >= 4], float)
        self.f_geo = [poly(o, i) for o, i in forests if len(o) >= 4]
        shapely.prepare(self.f_geo)
        self.b_tree = STRtree(self.b_geo) if self.b_geo else None
        self.f_tree = STRtree(self.f_geo) if self.f_geo else None
        self.checked = 0
        self._cells: dict = {}

    def add_eyes(self, lines) -> None:
        """Augen alle EYE_STEP_M entlang der Straßenlinien (in Echtmetern: Nx2 auf dem Gelände oder Nx3 mit der Fahrbahnhöhe)."""
        out = []
        for p in lines:
            p = np.asarray(p, float)
            if p.shape[1] == 2:
                p = np.column_stack([p, np.full(len(p), np.nan)])
            for a, b in zip(p, p[1:]):
                n = max(1, int(np.ceil(np.hypot(*(b - a)[:2]) / EYE_STEP_M)))
                out.append(a + (np.arange(n) / n)[:, None] * (b - a))
            out.append(p[-1:])
        if not out:
            return
        new = np.concatenate(out)
        ground = np.isnan(new[:, 2])
        if ground.any():
            new[ground, 2] = np.asarray(self.height(new[ground, :2]), float)
        new[:, 2] += EYE_M
        self.eyes = np.concatenate([self.eyes, new])
        self.eyes = self.eyes[np.isfinite(self.eyes[:, 2])]
        # Raster mit der (größeren) Sichtweite als Zellengröße: je Punkt nur die Augen der Nachbarzellen prüfen
        self._cells = {}
        key = np.floor(self.eyes[:, :2] / self.far_m).astype(int)
        order = np.lexsort((key[:, 1], key[:, 0]))
        if len(order):
            cut = np.flatnonzero((np.diff(key[order], axis=0) != 0).any(axis=1)) + 1
            for part in np.split(order, cut):
                self._cells[tuple(key[part[0]])] = np.sort(part)

    def _near(self, q, reach):
        """Augen in höchstens ``reach`` m Entfernung (Nummern, Abstände), das nächste zuerst."""
        i, j = (int(np.floor(c / self.far_m)) for c in q)
        near = [self._cells[k] for k in ((i + a, j + b) for a in (-1, 0, 1) for b in (-1, 0, 1)) if k in self._cells]
        if not near:
            return np.zeros(0, int), np.zeros(0)
        idx = np.sort(np.concatenate(near))
        d = np.hypot(self.eyes[idx, 0] - q[0], self.eyes[idx, 1] - q[1])
        idx, d = idx[d <= reach], d[d <= reach]
        order = np.argsort(d)
        return idx[order], d[order]

    def seen(self, q, far: bool = False) -> bool:
        """Sieht man den Punkt (x, y) von irgendeinem Auge in höchstens ``range_m`` (``far``: ``far_m``) Entfernung?"""
        q = np.asarray(q, float)
        self.checked += 1
        idx, d = self._near(q, self.far_m if far else self.range_m)
        if not len(idx):
            return False
        z = float(np.asarray(self.height(q[None, :]), float)[0]) + TARGET_M
        if not np.isfinite(z):
            return False
        for k in range(0, len(idx), BATCH):
            if self._any_free(self.eyes[idx[k:k + BATCH]], d[k:k + BATCH], q, z):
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
        eyes, dist, pts, ray, g = eyes[free], dist[free], pts[free], ray[free], g[free]
        rays = shapely.linestrings(np.stack([eyes[:, :2], np.repeat(q[None, :], len(eyes), axis=0)], axis=1))
        blocked = np.zeros(len(eyes), bool)
        for tree, geo, forest in ((self.b_tree, self.b_geo, False), (self.f_tree, self.f_geo, True)):
            if tree is None or blocked.all():
                continue
            for i, j in zip(*tree.query(rays, predicate="intersects")):
                if blocked[i]:
                    continue
                cut = rays[i].intersection(geo[j])
                if cut.length < (FOREST_IN_M if forest else 0.5):
                    continue
                if forest:
                    # am Hang läuft die Sichtlinie erst über den Wipfeln und taucht vor dem Ziel in sie ein: Es zählt, wie weit
                    # sie im Wald tiefer liegt als die Bäume
                    low = shapely.contains_xy(geo[j], pts[i, :, 0], pts[i, :, 1]) & (ray[i] < g[i] + FOREST_H_M)
                    blocked[i] = low.sum() * dist[i] / n >= FOREST_IN_M
                    continue
                m = np.array(cut.centroid.coords[0])
                u = np.hypot(*(m - eyes[i, :2])) / max(dist[i], 1e-6)
                top = float(np.asarray(self.height(m[None, :]), float)[0]) + self.b_h[j]
                if top > eyes[i, 2] + u * (z - eyes[i, 2]):
                    blocked[i] = True
        return not blocked.all()


SHOWN_STEP_M = 20.0     # Prüfpunkte für shown_lines
SHOWN_MIN_M = 50.0      # so viel von einem Weg (oder die Hälfte) muss zu sehen sein


def shown_lines(sight: Sight, lines: list) -> list:
    """Die Linien (Nx2, Brücken), von denen man mindestens SHOWN_MIN_M oder die Hälfte sieht."""
    out = []
    for xy, bridge in lines:
        s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(xy, axis=0).T))])
        t = np.linspace(0, s[-1], max(2, int(np.ceil(s[-1] / SHOWN_STEP_M)) + 1))
        got = np.mean([sight.seen((np.interp(u, s, xy[:, 0]), np.interp(u, s, xy[:, 1]))) for u in t])
        if got >= 0.5 or got * s[-1] >= SHOWN_MIN_M:
            out.append((xy, bridge))
    return out


def read_sight(input_path: str, height, projector, range_m: float, far_m: float = 0.0) -> Sight:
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
    return Sight(height, range_m, blds, [(fwd(o), [fwd(r) for r in inner if len(r) >= 4]) for _, _, o, inner in fr.forests], far_m)
