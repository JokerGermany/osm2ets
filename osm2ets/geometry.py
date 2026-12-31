# SPDX-License-Identifier: GPL-3.0-or-later
"""Geometrie: Projektion und kleinstes umschließendes Rechteck."""
from __future__ import annotations

import math

import numpy as np
from pyproj import Transformer


class Projector:
    """WGS84 (lon/lat) <-> projizierte Meter relativ zum Ursprung."""

    def __init__(self, crs: str, origin_lonlat: tuple[float, float]):
        self.crs = crs
        self._fwd = Transformer.from_crs("EPSG:4326", crs, always_xy=True)
        self._inv = Transformer.from_crs(crs, "EPSG:4326", always_xy=True)
        e0, n0 = self._fwd.transform(origin_lonlat[0], origin_lonlat[1])
        if not (math.isfinite(e0) and math.isfinite(n0)):
            raise ValueError(f"Ursprung {origin_lonlat} lässt sich nicht nach {crs} projizieren")
        self.origin = (float(e0), float(n0))

    def forward(self, lon: np.ndarray, lat: np.ndarray) -> np.ndarray:
        e, n = self._fwd.transform(np.asarray(lon, float), np.asarray(lat, float))
        return np.column_stack([np.asarray(e) - self.origin[0], np.asarray(n) - self.origin[1]])

    def inverse(self, xy: np.ndarray) -> np.ndarray:
        lon, lat = self._inv.transform(xy[:, 0] + self.origin[0], xy[:, 1] + self.origin[1])
        return np.column_stack([lon, lat])

    def absolute(self, xy: np.ndarray) -> np.ndarray:
        """Relative Meter -> absolute Koordinaten im Ziel-KBS (für DEM-Abfragen)."""
        return xy + np.asarray(self.origin)


def touches(points, bounds) -> bool:
    """Reicht der umschließende Kasten der Punkte (x, z) ins Kartengebiet x0, z0, x1, z1? Ohne Gebiet immer."""
    if bounds is None:
        return True
    p = np.asarray(points, float)
    x0, z0, x1, z1 = bounds
    return bool(p[:, 0].max() >= x0 and p[:, 0].min() <= x1 and p[:, 1].max() >= z0 and p[:, 1].min() <= z1)


def min_rect(xy: np.ndarray) -> tuple[float, float, float, float, float]:
    """Kleinstes umschließendes Rechteck: (Mitte x, Mitte y, Länge, Breite, Winkel der Längsseite)."""
    pts = np.unique(np.round(xy, 3), axis=0)
    if len(pts) < 3:
        c = pts.mean(axis=0)
        return float(c[0]), float(c[1]), 0.0, 0.0, 0.0
    hull = _hull(pts)
    best = None
    for i in range(len(hull)):
        e = hull[(i + 1) % len(hull)] - hull[i]
        ang = math.atan2(e[1], e[0])
        ca, sa = math.cos(ang), math.sin(ang)
        rot = hull @ np.array([[ca, -sa], [sa, ca]])       # in Kantenrichtung drehen
        lo, hi = rot.min(axis=0), rot.max(axis=0)
        area = float(np.prod(hi - lo))
        if best is None or area < best[0] - 1e-9:
            best = (area, ang, lo, hi)
    _, ang, lo, hi = best
    ca, sa = math.cos(ang), math.sin(ang)
    mid = (lo + hi) / 2
    cx, cy = mid[0] * ca - mid[1] * sa, mid[0] * sa + mid[1] * ca
    a, b = float(hi[0] - lo[0]), float(hi[1] - lo[1])
    if b > a:                       # Länge = längere Seite
        a, b, ang = b, a, ang + math.pi / 2
    ang = (ang + math.pi / 2) % math.pi - math.pi / 2   # Richtung ohne Vorzeichen: −90°…90°
    return float(cx), float(cy), a, b, ang


def _hull(p: np.ndarray) -> np.ndarray:
    p = p[np.lexsort((p[:, 1], p[:, 0]))]

    def half(pts):
        out = []
        for q in pts:
            while len(out) >= 2:
                a, b = out[-1] - out[-2], q - out[-2]
                if a[0] * b[1] - a[1] * b[0] > 0:
                    break
                out.pop()
            out.append(q)
        return out
    lower, upper = half(p), half(p[::-1])
    return np.array(lower[:-1] + upper[:-1])
