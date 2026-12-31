# SPDX-License-Identifier: GPL-3.0-or-later
"""Geländeraster der Karte.

Ergebnis (im Zwischenformat unter ``terrain_grid``): regelmäßiges Raster in
Spielkoordinaten mit Höhen in Spielmetern über das ganze Kartengebiet. Ein
Oberflächenmodell (z. B. Copernicus, mit Bäumen und Gebäuden) wird bodennah
gefiltert und kräftig geglättet, ein Geländemodell (DGM) nur leicht. Ohne
Höhenmodell ist das Gelände eben (Höhe 0).
"""
from __future__ import annotations

import numpy as np


def build_grid(bounds: tuple[float, float, float, float], dem, profile, cell: float = 10.0) -> dict:
    """``bounds``: x0, z0, x1, z1 des Kartengebiets in Spielmetern."""
    x0, z0, x1, z1 = bounds
    if not (x1 > x0 and z1 > z0):
        raise ValueError("Kartengebiet ist leer")
    nx = int(np.ceil((x1 - x0) / cell)) + 1
    nz = int(np.ceil((z1 - z0) / cell)) + 1
    gx = x0 + np.arange(nx) * cell
    gz = z0 + np.arange(nz) * cell
    X, Z = np.meshgrid(gx, gz)                      # [nz, nx]
    if dem is None:
        return _grid(x0, z0, cell, np.zeros((nz, nx)))
    from scipy import ndimage
    # Spiel → projiziert (echt): x = x·Maßstab, y(Nord) = −z·Maßstab
    xy = np.column_stack([X.ravel() * profile.scale_h, -Z.ravel() * profile.scale_h])
    if hasattr(dem, "sample_with_kind"):
        h, dtm_w = dem.sample_with_kind(xy)
    else:  # einfache Abtaster (Tests)
        h, dtm_w = dem.sample(xy), np.zeros(len(xy))
    h = h.reshape(nz, nx) / profile.scale_v
    dtm_w = dtm_w.reshape(nz, nx)

    h_dsm = h_dtm = None
    if (dtm_w < 1.0).any():
        # Oberflächenmodell: bodennah (25-%-Perzentil über ~60 m), dann kräftig glätten
        size = max(3, int(round(60.0 / cell)) | 1)
        h_dsm = ndimage.percentile_filter(h, 25, size=size)
        h_dsm = ndimage.gaussian_filter(h_dsm, sigma=max(1.0, 40.0 / cell))
    if dtm_w.any():
        # Geländemodell: nur leicht glätten – Terrassen, Dämme und Täler bleiben erhalten
        sigma_m = float(getattr(profile, "dtm_terrain_sigma_m", 8.0))
        h_dtm = ndimage.gaussian_filter(h, sigma=max(0.3, sigma_m / cell)) if sigma_m > 0 else h
    if h_dtm is None:
        h = h_dsm
    elif h_dsm is None:
        h = h_dtm
    else:
        h = dtm_w * h_dtm + (1.0 - dtm_w) * h_dsm
    return _grid(x0, z0, cell, h)


def _grid(x0: float, z0: float, cell: float, h: np.ndarray) -> dict:
    nz, nx = h.shape
    return {
        "origin": [round(float(x0), 2), round(float(z0), 2)],
        "cell": cell,
        "nx": nx,
        "nz": nz,
        # zeilenweise (z), je Zeile nx Werte
        "heights": [round(float(v), 2) for v in h.ravel()],
    }
