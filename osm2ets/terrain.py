# SPDX-License-Identifier: GPL-3.0-or-later
"""Geländeraster für flächiges Gelände zwischen den Straßen.

Ergebnis (im Zwischenformat unter ``terrain_grid``): regelmäßiges Raster in
Spielkoordinaten mit Höhen in Spielmetern. Ein Oberflächenmodell (z. B.
Copernicus, mit Bäumen und Gebäuden) wird bodennah gefiltert und kräftig
geglättet, ein Geländemodell (DGM) nur leicht; nahe an Straßen geht die Höhe weich
in die Straßenhöhe über, damit das Gelände an den Geländestreifen der Straßen
anschließt. Brücken und Tunnel zählen dabei nicht.
"""
from __future__ import annotations

import numpy as np


def build_grid(roads: list[dict], dem, profile, cell: float = 10.0, margin: float = 150.0,
               blend_from: float = 24.0, blend_to: float = 110.0) -> dict | None:
    if dem is None or not roads:
        return None
    from scipy import ndimage
    from scipy.spatial import cKDTree

    pts = np.concatenate([np.asarray(r["points"], float) for r in roads])
    x0, x1 = pts[:, 0].min() - margin, pts[:, 0].max() + margin
    z0, z1 = pts[:, 2].min() - margin, pts[:, 2].max() + margin
    nx = int(np.ceil((x1 - x0) / cell)) + 1
    nz = int(np.ceil((z1 - z0) / cell)) + 1
    gx = x0 + np.arange(nx) * cell
    gz = z0 + np.arange(nz) * cell
    X, Z = np.meshgrid(gx, gz)                      # [nz, nx]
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

    # Straßenhöhen (ohne Bauwerke) dicht abtasten, je Straße getrennt
    per_road = []
    for r in roads:
        p = np.asarray(r["points"], float)
        seg_ok = np.zeros(len(p) - 1, bool)
        for run in r["runs"]:
            if not (run.get("bridge") or run.get("tunnel")):
                seg_ok[run["from"]:run["to"]] = True
        xy, hh = [], []
        for i in np.flatnonzero(seg_ok):
            a, b = p[i], p[i + 1]
            n = max(2, int(np.hypot(b[0] - a[0], b[2] - a[2]) / 5.0) + 1)
            t = np.linspace(0, 1, n)[:, None]
            q = a + (b - a) * t
            xy.append(q[:, [0, 2]])
            hh.append(q[:, 1])
        if xy:
            per_road.append((np.concatenate(xy), np.concatenate(hh)))
    if per_road:
        h = blend_roads(np.column_stack([X.ravel(), Z.ravel()]), per_road, h.ravel(),
                        blend_from, blend_to).reshape(nz, nx)

    return {
        "origin": [round(float(x0), 2), round(float(z0), 2)],
        "cell": cell,
        "nx": nx,
        "nz": nz,
        # zeilenweise (z), je Zeile nx Werte
        "heights": [round(float(v), 2) for v in h.ravel()],
    }


SURFACE_STEP_M = 5.0        # Abtastung der Straßen für map_surface
SURFACE_SMOOTH_M = 50.0     # Gauß entlang der Straße, wie die Höhen der Autobahn grob geglättet sind
SURFACE_SMOOTH_MINOR_M = 10.0   # Nebenstraßen und Feldwege folgen dem Gelände enger


def map_surface(lines: list, dem, profile, margin: float, minor=()):
    """Das Gelände, wie es in die Karte kommt, bevor die Straßen fertig sind (für die Sichtprüfung): das Raster aus ``build_grid``, geglättet
    und neben den Straßen an deren Höhe angeglichen. Schmale Wälle am Fahrbahnrand etwa, die das Höhenmodell kennt, gibt es dort nicht.

    ``lines``: [(Nx2 in Echtmetern, je Abschnitt True auf Brücken)], ``minor`` ebenso für die nur sichtbaren Wege: Auch an sie gleicht sich das
    Gelände an. Rückgabe: ``height(xy)`` in Echtmetern und je Linie aus ``lines`` Nx3 mit der
    Fahrbahnhöhe, dichter abgetastet; auf Brücken gerade von einem Ende zum anderen."""
    from scipy import ndimage
    from scipy.interpolate import RegularGridInterpolator
    roads, tops = [], []
    for k, (xy, bridge) in enumerate([*lines, *minor]):
        xy = np.asarray(xy, float)
        parts, flags = [], []
        for a, b, br in zip(xy, xy[1:], bridge):
            n = max(1, int(np.ceil(np.hypot(*(b - a)) / SURFACE_STEP_M)))
            parts.append(a + (np.arange(n) / n)[:, None] * (b - a))
            flags += [bool(br)] * n
        q = np.concatenate([*parts, xy[-1:]])
        s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(q, axis=0).T))])
        h = np.asarray(dem.sample(q), float)
        on = np.zeros(len(q), bool)                       # Punkte im Inneren von Brücken: Das Geländemodell zeigt dort das Tal
        on[1:-1] = np.array(flags[:-1], bool) & np.array(flags[1:], bool)
        ok = np.isfinite(h) & ~on
        if not ok.any():
            continue
        h = np.interp(s, s[ok], h[ok])
        h = ndimage.gaussian_filter1d(h, (SURFACE_SMOOTH_M if k < len(lines) else SURFACE_SMOOTH_MINOR_M) / SURFACE_STEP_M, mode="nearest")
        if k < len(lines):
            tops.append(np.column_stack([q, h]))
        roads.append({"points": np.column_stack([q[:, 0] / profile.scale_h, h / profile.scale_v, -q[:, 1] / profile.scale_h]),
                      "runs": [{"from": i, "to": i + 1, "bridge": f} for i, f in enumerate(flags)]})
    g = build_grid(roads, dem, profile, margin=margin / profile.scale_h)
    if g is None:
        return dem.sample, tops
    ax = [g["origin"][k] + np.arange(n) * g["cell"] for k, n in ((1, g["nz"]), (0, g["nx"]))]
    grid = RegularGridInterpolator(ax, np.reshape(g["heights"], (g["nz"], g["nx"])), bounds_error=False, fill_value=np.nan)

    def height(xy):
        xy = np.asarray(xy, float)
        return grid(np.column_stack([-xy[:, 1], xy[:, 0]]) / profile.scale_h) * profile.scale_v
    return height, tops


def blend_roads(q: np.ndarray, per_road: list, dem_h: np.ndarray, blend_from: float, blend_to: float,
                core: float = 6.0, sigma_along: float = 5.0) -> np.ndarray:
    """Geländehöhe nahe Straßen: stetiger Übergang zwischen mehreren Straßen.

    Früher galt die Höhe der *nächsten* Straße – auf der Mittelsenkrechten zwischen zwei
    unterschiedlich hohen Straßen entstand so eine Klippe (bis 12 m in einer Rasterzelle).
    Jetzt: je Straße eine entlang der Straße geglättete Höhe h_r (Gauß über die nächsten
    Abtastpunkte dieser Straße), dazwischen inverse Abstandsgewichtung
    u_r = 1/max(d_r − core, 0.25) · (1 − smoothstep(d_r / R)) · (1 + 100·(1 − d_r/core)²) mit endlicher Reichweite R
    (stetig, unabhängig davon, welche Straßen gerade „in der Nähe“ sind). Bis ``core`` Meter
    an einer Straße bleibt deren Höhe praktisch exakt. Weiter weg wie bisher weich ins
    Geländemodell (blend_from … blend_to, Abstand zur nächsten Straße).
    """
    from scipy.spatial import cKDTree

    R = blend_to + 30.0
    n = len(q)
    usum = np.zeros(n)
    uh = np.zeros(n)
    dmin = np.full(n, np.inf)
    for xy, hh in per_road:
        k = int(min(10, len(xy)))
        lo = xy.min(0) - R; hi = xy.max(0) + R
        sel = np.flatnonzero((q[:, 0] >= lo[0]) & (q[:, 0] <= hi[0]) & (q[:, 1] >= lo[1]) & (q[:, 1] <= hi[1]))
        if len(sel) == 0:
            continue
        d, idx = cKDTree(xy).query(q[sel], k=k, distance_upper_bound=R)
        if k == 1:
            d = d[:, None]; idx = idx[:, None]
        okl = np.isfinite(d[:, 0])
        if not okl.any():
            continue
        ok = sel[okl]
        d = d[okl]; idx = idx[okl]
        valid = np.isfinite(d)
        idx = np.where(valid, idx, 0)
        d0 = d[:, 0]
        wa = np.where(valid, np.exp(-(np.where(valid, d, 0) ** 2 - d0[:, None] ** 2) / (2 * sigma_along ** 2)), 0.0)
        hr = (wa * hh[idx]).sum(1) / wa.sum(1)
        t = np.clip(d0 / R, 0.0, 1.0)
        c = np.clip(1.0 - d0 / core, 0.0, 1.0)
        u = (1.0 / np.maximum(d0 - core, 0.25)) * (1.0 - t * t * (3 - 2 * t)) * (1.0 + 100.0 * c * c)
        usum[ok] += u
        uh[ok] += u * hr
        dmin[ok] = np.minimum(dmin[ok], d0)
    road_h = np.where(usum > 0, uh / np.maximum(usum, 1e-12), dem_h)
    w = np.clip((dmin - blend_from) / (blend_to - blend_from), 0.0, 1.0)
    w = np.where(np.isfinite(dmin), w * w * (3 - 2 * w), 1.0)   # weicher Übergang
    return road_h * (1 - w) + dem_h * w
