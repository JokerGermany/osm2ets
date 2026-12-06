# SPDX-License-Identifier: GPL-3.0-or-later
"""Digitales Geländemodell 1 m (DGM1) der Bayerischen Vermessungsverwaltung für ein Gebiet holen.

Die Kacheln (1 km × 1 km, GeoTIFF, ETRS89/UTM 32N = EPSG:25832, Rasterweite 1 m) sind seit 2023
frei unter CC BY 4.0. Dateiname ist der Ost- und Nordwert der linken unteren Ecke in Kilometern,
z. B. ``681_5542.tif`` – dasselbe Schema lädt das SAGA-GIS-Werkzeug „DGM1 Bayern“.

Ablauf: Kacheln für den Ausschnitt plus Rand bestimmen, fehlende laden (Zwischenordner; vorhandene
Kacheln werden nicht noch einmal geladen), zusammensetzen, auf die Zielauflösung mitteln (Standard
2 m – feiner nutzt das 10-m-Geländeraster der Pipeline nicht) und als GeoTIFF mit dem Tag
``OSM2ETS_DEM_KIND=dtm`` schreiben. ``osm2ets build --dem`` erkennt daran das Geländemodell.

Läuft dort, wo der Server erreichbar ist (eigener Rechner). Kacheln außerhalb Bayerns gibt es nicht
(HTTP 404); sie bleiben leer, ``build`` nimmt dort die nächste Quelle (``--dem`` mehrfach).
"""
from __future__ import annotations

import math
import os
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Callable, Optional

import numpy as np

BASE_URL = "https://download1.bayernwolke.de/a/dgm/dgm1/"
CRS = "EPSG:25832"
TILE_M = 1000.0
ATTRIBUTION = "Datenquelle: Bayerische Vermessungsverwaltung – www.geodaten.bayern.de"
LICENSE = "CC BY 4.0"
NODATA = -9999.0
USER_AGENT = "osm2ets-dgm-bayern/1.0 (Python urllib)"


def bbox_from_osm(path: str) -> tuple[float, float, float, float]:
    """Ausschnitt (minLon, minLat, maxLon, maxLat) aus dem Kopf der OSM-Datei, sonst über alle Knoten."""
    import osmium

    reader = osmium.io.Reader(str(path), osmium.osm.osm_entity_bits.NOTHING)
    try:
        box = reader.header().box()
    finally:
        reader.close()
    if box.valid():
        return (box.bottom_left.lon, box.bottom_left.lat, box.top_right.lon, box.top_right.lat)

    class _Bounds(osmium.SimpleHandler):
        def __init__(self):
            super().__init__()
            self.b = [math.inf, math.inf, -math.inf, -math.inf]

        def node(self, n):
            if n.location.valid():
                lon, lat = n.location.lon, n.location.lat
                b = self.b
                b[0], b[1], b[2], b[3] = min(b[0], lon), min(b[1], lat), max(b[2], lon), max(b[3], lat)

    h = _Bounds()
    h.apply_file(str(path))
    if not math.isfinite(h.b[0]):
        raise RuntimeError(f"{path}: keine Knoten mit Koordinaten")
    return tuple(h.b)


def tiles_for_bbox(bbox: tuple[float, float, float, float], margin_m: float = 1000.0):
    """Kacheln (Ost-km, Nord-km) und der zugehörige Ausschnitt in EPSG:25832 (mit Rand)."""
    from pyproj import Transformer

    lon0, lat0, lon1, lat1 = bbox
    if not (lon0 < lon1 and lat0 < lat1):
        raise ValueError("Ausschnitt: minLon < maxLon und minLat < maxLat erwartet")
    t = np.linspace(0.0, 1.0, 21)
    lons = np.concatenate([lon0 + (lon1 - lon0) * t, np.full(21, lon1), lon1 - (lon1 - lon0) * t, np.full(21, lon0)])
    lats = np.concatenate([np.full(21, lat0), lat0 + (lat1 - lat0) * t, np.full(21, lat1), lat1 - (lat1 - lat0) * t])
    tr = Transformer.from_crs("EPSG:4326", CRS, always_xy=True)
    x, y = tr.transform(lons, lats)
    xmin, xmax = float(np.min(x)) - margin_m, float(np.max(x)) + margin_m
    ymin, ymax = float(np.min(y)) - margin_m, float(np.max(y)) + margin_m
    cols = range(int(math.floor(xmin / TILE_M)), int(math.floor((xmax - 1e-6) / TILE_M)) + 1)
    rows = range(int(math.floor(ymin / TILE_M)), int(math.floor((ymax - 1e-6) / TILE_M)) + 1)
    tiles = [(c, r) for r in rows for c in cols]
    return tiles, (xmin, ymin, xmax, ymax)


def tile_name(col: int, row: int) -> str:
    return f"{col}_{row}.tif"


def _is_tiff(path: Path) -> bool:
    try:
        with open(path, "rb") as f:
            head = f.read(4)
    except OSError:
        return False
    return head in (b"II*\x00", b"MM\x00*", b"II+\x00", b"MM\x00+")


def fetch_tiles(tiles, cache_dir: str, base_url: str = BASE_URL, timeout: float = 120.0, retries: int = 2,
                progress: Optional[Callable[[str], None]] = print):
    """Lädt fehlende Kacheln in ``cache_dir``. Gibt (vorhandene Pfade, fehlende Kachelnamen) zurück.

    HTTP 404 (bzw. bei ``file://`` eine fehlende Datei) heißt: keine Kachel – außerhalb Bayerns.
    Andere Fehler werden nach ``retries`` Wiederholungen gemeldet."""
    cache = Path(cache_dir)
    cache.mkdir(parents=True, exist_ok=True)
    base = base_url if base_url.endswith("/") else base_url + "/"
    have, missing = [], []
    loaded = 0
    for i, (col, row) in enumerate(tiles, 1):
        name = tile_name(col, row)
        local = cache / name
        if local.exists() and _is_tiff(local):
            have.append(local)
            continue
        url = base + name
        part = local.with_suffix(".part")
        for attempt in range(retries + 1):
            try:
                req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
                with urllib.request.urlopen(req, timeout=timeout) as resp, open(part, "wb") as out:
                    while True:
                        chunk = resp.read(1 << 20)
                        if not chunk:
                            break
                        out.write(chunk)
                if not _is_tiff(part):
                    raise RuntimeError(f"{url}: Antwort ist kein GeoTIFF")
                os.replace(part, local)
                have.append(local)
                loaded += 1
                if progress:
                    progress(f"  [{i}/{len(tiles)}] {name} geladen ({local.stat().st_size / 1e6:.1f} MB)")
                break
            except urllib.error.HTTPError as exc:
                part.unlink(missing_ok=True)
                if exc.code == 404:
                    missing.append(name)
                    if progress:
                        progress(f"  [{i}/{len(tiles)}] {name} gibt es nicht (außerhalb Bayerns?)")
                    break
                if attempt == retries:
                    raise RuntimeError(f"{url}: HTTP {exc.code}") from exc
            except urllib.error.URLError as exc:
                part.unlink(missing_ok=True)
                if isinstance(exc.reason, FileNotFoundError) or url.startswith("file:") and "No such file" in str(exc):
                    missing.append(name)
                    if progress:
                        progress(f"  [{i}/{len(tiles)}] {name} gibt es nicht")
                    break
                if attempt == retries:
                    raise RuntimeError(f"{url}: {exc.reason}") from exc
            except (OSError, RuntimeError):
                part.unlink(missing_ok=True)
                if attempt == retries:
                    raise
            time.sleep(2.0 * (attempt + 1))
    if progress:
        progress(f"Kacheln: {len(have)} vorhanden ({loaded} neu geladen), {len(missing)} gibt es nicht")
    return have, missing


def mosaic(paths, bounds: tuple[float, float, float, float], res: float, out_path: str,
           tags: Optional[dict] = None) -> dict:
    """Setzt die Kacheln zusammen, mittelt auf ``res`` Meter und schreibt ein GeoTIFF (float32)."""
    import rasterio
    from rasterio.enums import Resampling
    from rasterio.merge import merge

    if not paths:
        raise RuntimeError("keine Kacheln zum Zusammensetzen")
    xmin, ymin, xmax, ymax = bounds
    # an der Zielauflösung ausrichten: Kachelgrenzen (volle km) fallen dann auf Pixelgrenzen
    xmin, ymin = math.floor(xmin / res) * res, math.floor(ymin / res) * res
    xmax, ymax = math.ceil(xmax / res) * res, math.ceil(ymax / res) * res
    srcs = [rasterio.open(p) for p in paths]
    try:
        arr, transform = merge(srcs, bounds=(xmin, ymin, xmax, ymax), res=(res, res), nodata=NODATA,
                               dtype="float32", resampling=Resampling.average)
    finally:
        for s in srcs:
            s.close()
    band = arr[0].astype("float32")
    valid = band != NODATA
    meta = {
        "driver": "GTiff", "width": band.shape[1], "height": band.shape[0], "count": 1,
        "dtype": "float32", "crs": CRS, "transform": transform, "nodata": NODATA,
        "compress": "deflate", "predictor": 3, "zlevel": 9, "tiled": True,
        "blockxsize": 256, "blockysize": 256, "BIGTIFF": "IF_SAFER",
    }
    Path(out_path).parent.mkdir(parents=True, exist_ok=True)
    with rasterio.open(out_path, "w", **meta) as dst:
        dst.write(band, 1)
        dst.update_tags(**(tags or {}))
    return {
        "width": int(band.shape[1]), "height": int(band.shape[0]), "res": res,
        "bounds": (xmin, ymin, xmax, ymax),
        "valid_share": float(valid.mean()) if band.size else 0.0,
        "min": float(band[valid].min()) if valid.any() else None,
        "max": float(band[valid].max()) if valid.any() else None,
    }


def run(bbox, out: str, res: float = 2.0, margin_m: float = 1000.0, cache_dir: Optional[str] = None,
        base_url: str = BASE_URL, max_tiles: int = 600, progress: Optional[Callable[[str], None]] = print) -> dict:
    tiles, bounds = tiles_for_bbox(bbox, margin_m)
    if len(tiles) > max_tiles:
        raise RuntimeError(f"{len(tiles)} Kacheln (je 1 km²) – mehr als --max-tiles {max_tiles}; "
                           "Ausschnitt verkleinern oder Grenze anheben")
    if res <= 0:
        raise ValueError("Auflösung muss > 0 sein")
    cache = cache_dir or (str(out) + ".kacheln")
    if progress:
        progress(f"DGM1 Bayern: {len(tiles)} Kacheln für {bbox} mit {margin_m:.0f} m Rand, Zwischenordner {cache}")
    have, missing = fetch_tiles(tiles, cache, base_url, progress=progress)
    tags = {
        "OSM2ETS_DEM_KIND": "dtm",
        "SOURCE": "DGM1 Bayern (Digitales Geländemodell, Rasterweite 1 m)",
        "LICENSE": LICENSE,
        "ATTRIBUTION": ATTRIBUTION,
        "PROCESSING": f"osm2ets dgm-bayern: {len(have)} Kacheln zusammengesetzt, auf {res:g} m gemittelt",
    }
    info = mosaic(have, bounds, res, out, tags)
    info.update({"tiles": len(tiles), "loaded_or_cached": len(have), "missing": missing, "out": str(out)})
    return info
