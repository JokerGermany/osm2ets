# SPDX-License-Identifier: GPL-3.0-or-later
"""Was man von der Strecke aus sieht: Alles bis ``near`` neben ihr zählt immer, bis ``far`` nur mit freier Sicht. Das Auge
sitzt ``EYE`` m über der Fahrbahn; Gelände und Wald verdecken (Gebäude gibt es noch nicht)."""
from __future__ import annotations

import numpy as np

EYE, TARGET = 2.5, 0.5       # Höhe des Auges über der Fahrbahn und des Ziels über dem Gelände (Echtmeter)
WOOD = 15.0                  # Höhe des Waldes (Echtmeter)
APART = 25.0                 # Abstand der Augen (Echtmeter)
RAY = 10.0                   # Abstand der geprüften Stellen auf einem Sehstrahl (Echtmeter)
FREE = 15.0                  # so weit vor Auge und Ziel verdeckt nichts: Bankett und Böschung (Echtmeter)


def _mask(grid: dict, forests: list) -> np.ndarray:
    """Rasterpunkte im Wald."""
    x0, z0, c = *grid["origin"], grid["cell"]
    res = np.zeros((grid["nz"], grid["nx"]), bool)
    xs = x0 + np.arange(grid["nx"]) * c
    for f in forests:
        rings = [np.array(r, float) for r in (f["outer"], *f["inner"])]
        lo, hi = rings[0].min(axis=0), rings[0].max(axis=0)
        i0, i1 = np.searchsorted(xs, (lo[0], hi[0]))
        a = np.vstack(rings)
        b = np.vstack([np.roll(r, -1, axis=0) for r in rings])
        for j in range(max(0, int(np.ceil((lo[1] - z0) / c))), min(grid["nz"], int((hi[1] - z0) / c) + 1)):
            z = z0 + j * c
            k = (a[:, 1] > z) != (b[:, 1] > z)
            at = np.sort(a[k, 0] + (z - a[k, 1]) / (b[k, 1] - a[k, 1]) * (b[k, 0] - a[k, 0]))
            res[j, i0:i1] |= np.searchsorted(at, xs[i0:i1]) % 2 == 1
    return res


class Sight:
    def __init__(self, eyes: np.ndarray, grid: dict | None, forests: list, profile, near: float, far: float):
        """``eyes``: Punkte [x, y, z] auf den Fahrbahnen der Strecke."""
        from scipy.spatial import cKDTree
        self.sh, self.sv = profile.scale_h, profile.scale_v
        self.eyes, self.near, self.far = eyes, near / self.sh, far / self.sh
        self.tree = cKDTree(eyes[:, [0, 2]]) if len(eyes) else None
        self.grid = grid
        if grid is not None:
            self.ground = np.asarray(grid["heights"], float).reshape(grid["nz"], grid["nx"])
            self.top = self.ground + _mask(grid, forests) * WOOD / self.sv

    def _at(self, field: np.ndarray, p: np.ndarray) -> np.ndarray:
        g = self.grid
        i, j = (np.clip(np.rint((p[:, k] - g["origin"][k]) / g["cell"]).astype(int), 0, n - 1) for k, n in ((0, g["nx"]), (1, g["nz"])))
        return field[j, i]

    def seen(self, p: np.ndarray) -> np.ndarray:
        """Welche Punkte [x, z] sieht man?"""
        if self.tree is None:
            return np.zeros(len(p), bool)
        d, _ = self.tree.query(p)
        res = d <= self.near
        for k in np.flatnonzero(~res & (d <= self.far)):
            e = self.eyes[self.tree.query_ball_point(p[k], self.far)]
            if self.grid is None:
                res[k] = True
                continue
            y = float(self._at(self.ground, p[None, k])[0]) + TARGET / self.sv
            v = np.column_stack([p[k, 0] - e[:, 0], p[k, 1] - e[:, 2]])
            dist = np.hypot(*v.T)
            t = np.arange(FREE, self.far * self.sh - FREE, RAY) / self.sh
            on = t[None] < dist[:, None] - FREE / self.sh
            u = np.minimum(t[None] / dist[:, None], 1.0)
            x = np.stack([e[:, 0, None] + u * v[:, 0, None], e[:, 2, None] + u * v[:, 1, None]], axis=2)
            top = self._at(self.top, x.reshape(-1, 2)).reshape(u.shape)
            eye = e[:, 1, None] + EYE / self.sv
            res[k] = bool(((top <= eye + u * (y - eye)) | ~on).all(axis=1).any())
        return res


def eyes_on(line: np.ndarray, scale: float) -> np.ndarray:
    """Augen entlang einer Linie [x, y, z]."""
    s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(line[:, [0, 2]], axis=0).T))])
    at = np.linspace(0, s[-1], max(2, int(s[-1] * scale / APART) + 1))
    return np.column_stack([np.interp(at, s, line[:, k]) for k in range(3)])
