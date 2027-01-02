# SPDX-License-Identifier: GPL-3.0-or-later
"""Gesamtablauf: OSM-Datei -> Zwischenmodell (Python-Dict, siehe export.py).

Stand: Landschaft (Gelände, Bodenbedeckung, Wasser, Wasserläufe, Wald und Bäume), Straßen und Kreuzungen."""
from __future__ import annotations

import logging
from dataclasses import replace
from datetime import datetime, timezone
from pathlib import Path
from typing import Optional

import numpy as np

from . import __version__
from .config import Profile
from .dgm_bayern import bbox_from_osm
from .elevation import dem_label, open_dem
from .forests import forest_entries
from .geometry import Projector
from .landcover import landcover_entries
from .road_types import table
from .roads import road_entries
from .terrain import build_grid
from .water import water_entries
from .waterways import waterway_entries

log = logging.getLogger(__name__)

FORMAT_NAME = "osm2ets/intermediate"
FORMAT_VERSION = 12
GRID_CELL_M = 10.0
MAX_GRID_POINTS = 20_000_000     # etwa 45 × 45 km; darüber fehlt fast immer --bbox


def with_overrides(profile: Profile, scale: Optional[float] = None, vertical_scale: Optional[float] = None,
                   origin: Optional[tuple[float, float]] = None) -> Profile:
    p = replace(profile)
    if scale is not None:
        if scale <= 0:
            raise ValueError("Maßstab muss > 0 sein")
        p.scale_h = float(scale)
        if vertical_scale is None:
            p.scale_v = float(scale)
    if vertical_scale is not None:
        if vertical_scale <= 0:
            raise ValueError("Höhenmaßstab muss > 0 sein")
        p.scale_v = float(vertical_scale)
    if origin is not None:
        p.origin_lonlat = (float(origin[0]), float(origin[1]))
    return p


def map_bounds(bbox, projector: Projector, scale: float) -> tuple[float, float, float, float]:
    """Kartengebiet x0, z0, x1, z1 (Spielmeter): Rechteck um den projizierten Ausschnitt (seine Ränder sind leicht gekrümmt)."""
    lon0, lat0, lon1, lat1 = bbox
    t = np.linspace(0.0, 1.0, 9)
    lon, lat = lon0 + t * (lon1 - lon0), lat0 + t * (lat1 - lat0)
    xy = projector.forward(np.concatenate([lon, lon, np.full(9, lon0), np.full(9, lon1)]),
                           np.concatenate([np.full(9, lat0), np.full(9, lat1), lat, lat])) / scale
    return float(xy[:, 0].min()), float(-xy[:, 1].max()), float(xy[:, 0].max()), float(-xy[:, 1].min())


def build(input_path: str, profile: Profile, bbox=None, dem_path=None) -> dict:
    """``bbox``: Kartengebiet minLon, minLat, maxLon, maxLat; ohne Angabe der Ausschnitt aus dem Kopf der OSM-Datei.
    ``dem_path``: ein Höhenmodell (Pfad) oder mehrere mit Vorrang in Reihenfolge, je Pfad oder
    (Pfad, Art) mit Art ``"dtm"`` (Geländemodell) bzw. ``"dsm"`` (Oberflächenmodell)."""
    area = bbox if bbox is not None else bbox_from_osm(input_path)
    minlon, minlat, maxlon, maxlat = area
    if not (minlon < maxlon and minlat < maxlat):
        raise ValueError("bbox: minlon,minlat,maxlon,maxlat mit min < max erwartet")
    projector = Projector(profile.crs, profile.origin_lonlat)
    s = profile.scale_h
    bounds = map_bounds(area, projector, s)
    x0, z0, x1, z1 = bounds
    if (x1 - x0) * (z1 - z0) / GRID_CELL_M ** 2 > MAX_GRID_POINTS:
        raise ValueError(f"Kartengebiet {(x1 - x0) / 1000:.0f} × {(z1 - z0) / 1000:.0f} km ist zu groß – mit --bbox eingrenzen")

    dem = open_dem(dem_path, projector, (x0 * s, -z1 * s, x1 * s, -z0 * s), blend_m=profile.dem_blend_m)
    terrain_grid = build_grid(bounds, dem, profile, cell=GRID_CELL_M)
    greenery, forest_stats = forest_entries(input_path, profile, projector, bounds)
    roads, junctions, works, road_stats = road_entries(input_path, profile, projector, bounds, dem, terrain_grid, greenery["forests"])
    landcover, landcover_stats = landcover_entries(input_path, profile, projector, bounds)
    water, water_stats = water_entries(input_path, profile, projector, bounds)
    waterways, waterway_stats = waterway_entries(input_path, profile, projector, water, bounds)

    model = {
        "format": FORMAT_NAME,
        "version": FORMAT_VERSION,
        "generator": f"osm2ets {__version__}",
        "created": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "source": {
            "file": Path(input_path).name,
            "attribution": "© OpenStreetMap contributors, ODbL 1.0 (https://www.openstreetmap.org/copyright)",
            "bbox": [round(float(v), 7) for v in area],
        },
        "profile": profile.name,
        "projection": {
            "crs": profile.crs,
            "origin_lonlat": list(profile.origin_lonlat),
            "origin_projected": [round(v, 3) for v in projector.origin],
            "scale": profile.scale_h,
            "vertical_scale": profile.scale_v,
            "axes": "x = Osten, y = Höhe, z = Süden (Norden = -z), Spielmeter",
        },
        "elevation": {"source": dem_label(dem_path, dem)},
        "terrain_grid": terrain_grid,
        "level": profile.roads.get("level"),
        "road_types": table({r["type"] for r in roads}),
        "roads": roads,
        "junctions": junctions,
        "works": works,
        "forests": greenery["forests"],
        "trees": greenery["trees"],
        "tree_rows": greenery["tree_rows"],
        "landcover": landcover,
        "water": water,
        "waterways": waterways,
    }
    h = np.asarray(terrain_grid["heights"])
    model["stats"] = {
        "bounds_game": {"x": [round(x0, 1), round(x1, 1)], "z": [round(z0, 1), round(z1, 1)],
                        "y": [round(float(h.min()), 1), round(float(h.max()), 1)]},
        "dem_missing_samples": getattr(dem, "missing", 0) if dem is not None else 0,
        "roads": road_stats,
        "forests": forest_stats,
        "landcover": landcover_stats,
        "water": water_stats,
        "waterways": waterway_stats,
    }
    model["_projector"] = projector   # nur intern (für GeoJSON), wird nicht serialisiert
    return model
