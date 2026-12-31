# SPDX-License-Identifier: GPL-3.0-or-later
"""Höhenmodelle: ein oder mehrere Raster (GeoTIFF, VRT, ...) mit Vorrang abtasten."""
from __future__ import annotations

import logging
import math
from typing import Optional

import numpy as np

from .geometry import Projector

log = logging.getLogger(__name__)


#: GeoTIFF-Tag mit der Art des Höhenmodells ("dtm" = Geländemodell, "dsm" = Oberflächenmodell);
#: schreibt z. B. ``osm2ets dgm-bayern``
DEM_KIND_TAG = "OSM2ETS_DEM_KIND"
DEM_KINDS = ("dsm", "dtm")


def _dem_kind(tags: dict, explicit: Optional[str], path: str) -> str:
    kind = (explicit or tags.get(DEM_KIND_TAG) or "dsm").strip().lower()
    if kind not in DEM_KINDS:
        raise RuntimeError(f"{path}: unbekannte Art des Höhenmodells {kind!r} (dsm oder dtm)")
    return kind


class DemSampler:
    """Bilineares Abtasten eines Höhenmodells (GeoTIFF, VRT, ... via rasterio).

    ``kind``: ``"dsm"`` (Oberflächenmodell mit Bäumen und Gebäuden, z. B. Copernicus GLO-30) oder
    ``"dtm"`` (Geländemodell ohne Bewuchs und Bauwerke, z. B. DGM1). Ohne Angabe gilt der GeoTIFF-Tag
    ``OSM2ETS_DEM_KIND``, sonst ``"dsm"``.

    Raster feiner als ``min_res_m`` werden beim Lesen gemittelt: ein 1-m-DGM über 12 × 10 km wären
    sonst über 1 GB im Speicher, und feiner als das 10-m-Geländeraster braucht es niemand.

    ``fill``: Lücken mit dem nächstgelegenen Rasterwert füllen und Punkte außerhalb auf den Rand setzen
    (einzige bzw. letzte Quelle). Sonst liefern sie NaN, und in einem :class:`DemStack` springt die
    nächste Quelle ein.
    """

    def __init__(self, path: str, projector: Projector, xy_bounds: tuple[float, float, float, float],
                 margin_m: float = 500.0, kind: Optional[str] = None, min_res_m: float = 2.0,
                 fill: bool = True):
        try:
            import rasterio
            from affine import Affine
            from rasterio.enums import Resampling
            from rasterio.windows import Window, from_bounds
            from pyproj import Transformer
        except ImportError as exc:  # pragma: no cover
            raise RuntimeError("Für Geländemodelle wird rasterio benötigt: pip install 'osm2ets[dem]'") from exc

        self.path = path
        self.fill = fill
        ds = rasterio.open(path)
        if ds.crs is None:
            raise RuntimeError(f"{path}: Geländemodell hat kein Koordinatenbezugssystem")
        self.kind = _dem_kind(ds.tags(), kind, path)
        self._to_dem = Transformer.from_crs(projector.crs, ds.crs, always_xy=True)
        self._projector = projector

        # nur den benötigten Ausschnitt lesen
        minx, miny, maxx, maxy = xy_bounds
        corners = projector.absolute(np.array([
            [minx - margin_m, miny - margin_m], [maxx + margin_m, miny - margin_m],
            [minx - margin_m, maxy + margin_m], [maxx + margin_m, maxy + margin_m]]))
        cx, cy = self._to_dem.transform(corners[:, 0], corners[:, 1])
        window = from_bounds(min(cx), min(cy), max(cx), max(cy), transform=ds.transform)
        window = window.round_offsets().round_lengths()
        col_off = max(int(window.col_off), 0)
        row_off = max(int(window.row_off), 0)
        col_end = min(int(window.col_off + window.width), ds.width)
        row_end = min(int(window.row_off + window.height), ds.height)
        if col_end <= col_off or row_end <= row_off:
            raise RuntimeError(f"{path}: Geländemodell deckt das Gebiet nicht ab")
        win = Window(col_off, row_off, col_end - col_off, row_end - row_off)
        # Ränder des Ausschnitts, die zugleich Dateirand sind (dort endet das Modell wirklich)
        self._file_edge = (col_off == 0, row_off == 0, col_end == ds.width, row_end == ds.height)

        # Pixelgröße in Metern (geographische Systeme: grob über die Breite)
        px, py = abs(ds.transform.a), abs(ds.transform.e)
        if ds.crs.is_geographic:
            lat = math.radians(float(np.mean(cy)))
            px_m, py_m = px * 111320.0 * math.cos(lat), py * 110540.0
        else:
            px_m, py_m = px, py
        factor = 1
        if min_res_m > 0:
            factor = max(1, int(math.floor(min_res_m / max(min(px_m, py_m), 1e-9) + 1e-9)))
        if factor > 1:
            out_h = int(math.ceil(win.height / factor))
            out_w = int(math.ceil(win.width / factor))
            band = ds.read(1, window=win, out_shape=(out_h, out_w), masked=True,
                           resampling=Resampling.average)
            t = ds.window_transform(win)
            sx, sy = win.width / out_w, win.height / out_h
            self.transform = Affine(t.a * sx, t.b * sy, t.c, t.d * sx, t.e * sy, t.f)
        else:
            band = ds.read(1, window=win, masked=True)
            self.transform = ds.window_transform(win)
        # float32 genügt (Quellen sind float32 oder ganzzahlig); gerechnet wird in float64
        self.data = band.astype("float32").filled(np.nan)
        self.factor = factor
        self.pixel_m = 0.5 * (px_m * win.width / self.data.shape[1] + py_m * win.height / self.data.shape[0])
        self.inv = ~self.transform
        ds.close()
        self.missing = 0
        self._dist = None

    def _cr(self, xy: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Spalte/Zeile (Pixelmitten auf ganzen Zahlen) zu lokalen Projektionskoordinaten."""
        absxy = self._projector.absolute(xy)
        dx, dy = self._to_dem.transform(absxy[:, 0], absxy[:, 1])
        dx, dy = np.asarray(dx), np.asarray(dy)
        inv = self.inv  # affine.Affine; Koeffizienten direkt, unabhängig von der affine-Version
        col = inv.a * dx + inv.b * dy + inv.c
        row = inv.d * dx + inv.e * dy + inv.f
        # Pixelmitten liegen bei +0.5
        return col - 0.5, row - 0.5

    def sample_with_kind(self, xy: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Höhen und Anteil Geländemodell (0 = Oberflächenmodell, 1 = Geländemodell) je Punkt."""
        v = self.sample(xy)
        return v, np.full(len(v), 1.0 if self.kind == "dtm" else 0.0)

    def alpha(self, xy: np.ndarray, blend_m: float) -> np.ndarray:
        """Deckung 0…1: 0 außerhalb und in Lücken, steigt über ``blend_m`` Meter vom Rand auf 1."""
        if self._dist is None:
            from scipy import ndimage
            valid = np.isfinite(self.data)
            # grob genug rechnen: Übergänge sind Hunderte Meter breit
            step = max(1, int(blend_m / 20.0 / max(self.pixel_m, 1e-9)))
            coarse = valid[::step, ::step]
            left, top, right, bottom = self._file_edge
            padded = np.pad(coarse, 1, constant_values=True)
            if left:
                padded[:, 0] = False
            if top:
                padded[0, :] = False
            if right:
                padded[:, -1] = False
            if bottom:
                padded[-1, :] = False
            if padded.all():
                dist = np.full(coarse.shape, np.inf, dtype="float32")
            else:
                # Abstand zur Mitte des nächsten ungültigen Pixels minus eins: das äußerste gültige
                # Pixel bekommt 0 – so endet der Übergang genau am Rand, ohne Reststufe
                dist = ndimage.distance_transform_edt(padded)[1:-1, 1:-1].astype("float32")
                dist = np.maximum(dist - 1.0, 0.0) * (step * self.pixel_m)
            self._dist = (dist, step)
        dist, step = self._dist
        c, r = self._cr(xy)
        h, w = self.data.shape
        inside = (c >= -0.5) & (c <= w - 0.5) & (r >= -0.5) & (r <= h - 0.5)
        out = np.zeros(len(c))
        if inside.any():
            # bilinear im groben Abstandsfeld (Zelle i liegt auf Pixel i·step): stetiger Übergang
            dh, dw = dist.shape
            cc, rr = c[inside] / step, r[inside] / step
            c0 = np.clip(np.floor(cc).astype(int), 0, max(dw - 2, 0))
            r0 = np.clip(np.floor(rr).astype(int), 0, max(dh - 2, 0))
            c1, r1 = np.minimum(c0 + 1, dw - 1), np.minimum(r0 + 1, dh - 1)
            fc, fr = np.clip(cc - c0, 0.0, 1.0), np.clip(rr - r0, 0.0, 1.0)
            dd = dist.astype(np.float64)
            dd = np.where(np.isfinite(dd), dd, 1e12)
            d = (dd[r0, c0] * (1 - fc) * (1 - fr) + dd[r0, c1] * fc * (1 - fr)
                 + dd[r1, c0] * (1 - fc) * fr + dd[r1, c1] * fc * fr)
            out[inside] = np.clip(d / blend_m, 0.0, 1.0) if blend_m > 0 else (d > 0)
        return out

    def sample(self, xy: np.ndarray) -> np.ndarray:
        c, r = self._cr(xy)
        h, w = self.data.shape
        c0 = np.clip(np.floor(c).astype(int), 0, w - 2)
        r0 = np.clip(np.floor(r).astype(int), 0, h - 2)
        fc = np.clip(c - c0, 0.0, 1.0)
        fr = np.clip(r - r0, 0.0, 1.0)
        d = self.data
        v = (d[r0, c0].astype(np.float64) * (1 - fc) * (1 - fr) + d[r0, c0 + 1].astype(np.float64) * fc * (1 - fr)
             + d[r0 + 1, c0].astype(np.float64) * (1 - fc) * fr + d[r0 + 1, c0 + 1].astype(np.float64) * fc * fr)
        if not self.fill:
            # keine Ränder verlängern, keine Lücken füllen: dort gilt die nächste Quelle
            outside = (c < -0.5) | (c > w - 0.5) | (r < -0.5) | (r > h - 0.5)
            return np.where(outside, np.nan, v)
        bad = ~np.isfinite(v)
        if bad.any():
            # Lücken: nächster gültiger Nachbar, sonst 0
            near = d[np.clip(np.rint(r).astype(int), 0, h - 1), np.clip(np.rint(c).astype(int), 0, w - 1)]
            v = np.where(bad, near, v)
            still = ~np.isfinite(v)
            self.missing += int(still.sum())
            v = np.where(still, 0.0, v)
        return v


class DemStack:
    """Mehrere Höhenmodelle mit Vorrang, z. B. ein DGM1 eines Bundeslands vor Copernicus.

    An jeder Stelle gilt die erste Quelle mit Werten. Wo sie endet (Landesgrenze, Lücke, Dateirand),
    geht sie über ``blend_m`` Meter weich in die nächste über – keine Stufe an der Naht, auch wenn die
    Höhensysteme (DHHN2016, EGM2008) oder die Arten (Gelände-/Oberflächenmodell) verschieden sind.
    Die letzte Quelle füllt alle übrigen Punkte (wie eine einzelne :class:`DemSampler`).
    """

    def __init__(self, samplers: list[DemSampler], blend_m: float = 300.0):
        if not samplers:
            raise ValueError("DemStack ohne Quellen")
        self.samplers = samplers
        self.blend_m = blend_m
        for s in samplers[:-1]:
            s.fill = False
        samplers[-1].fill = True

    @property
    def missing(self) -> int:
        return sum(s.missing for s in self.samplers)

    def sample_with_kind(self, xy: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        n = len(xy)
        h = np.zeros(n)
        kind_w = np.zeros(n)
        rest = np.ones(n)
        last = len(self.samplers) - 1
        for i, s in enumerate(self.samplers):
            todo = rest > 0
            if not todo.any():
                break
            v = np.zeros(n)
            v[todo] = s.sample(xy[todo])
            if i == last:
                a = todo.astype(float)
            else:
                a = np.zeros(n)
                a[todo] = s.alpha(xy[todo], self.blend_m)
                ok = np.isfinite(v)
                a = np.where(ok, a, 0.0)
                v = np.where(ok, v, 0.0)
            w = rest * a
            h += w * v
            if s.kind == "dtm":
                kind_w += w
            rest = rest * (1.0 - a)
        return h, kind_w

    def sample(self, xy: np.ndarray) -> np.ndarray:
        return self.sample_with_kind(xy)[0]


def dem_sources(spec) -> list[tuple[str, Optional[str]]]:
    """Normalisiert die Angabe der Höhenmodelle: Pfad, Liste von Pfaden oder (Pfad, Art)."""
    if spec is None:
        return []
    if isinstance(spec, (str, bytes)) or hasattr(spec, "__fspath__"):
        return [(str(spec), None)]
    out = []
    for item in spec:
        if isinstance(item, (tuple, list)):
            path, kind = item[0], (item[1] if len(item) > 1 else None)
        else:
            path, kind = item, None
        out.append((str(path), kind))
    return out


def open_dem(spec, projector: Projector, xy_bounds: tuple[float, float, float, float],
             margin_m: float = 500.0, blend_m: float = 300.0):
    """Öffnet ein oder mehrere Höhenmodelle (Reihenfolge = Vorrang); ``None`` ohne Angabe.

    Quellen, die das Gebiet gar nicht abdecken, werden mit Hinweis übersprungen, solange eine übrig bleibt.
    """
    sources = dem_sources(spec)
    if not sources:
        return None
    samplers, skipped = [], []
    for path, kind in sources:
        try:
            samplers.append(DemSampler(path, projector, xy_bounds, margin_m, kind=kind, fill=False))
        except RuntimeError as exc:
            if "deckt das Gebiet nicht ab" not in str(exc):
                raise
            skipped.append(str(exc))
    if not samplers:
        raise RuntimeError("; ".join(skipped))
    for msg in skipped:
        log.warning("%s – übersprungen", msg)
    if len(samplers) == 1:
        samplers[0].fill = True
        return samplers[0]
    return DemStack(samplers, blend_m)


def dem_label(spec, dem=None) -> str:
    """Kurzbeschreibung der Quellen für das Zwischenformat, z. B. ``dem:dgm.tif(dtm)+glo30.tif``.

    Mit dem geöffneten Modell ``dem`` zählt die erkannte Art (Tag), sonst die angegebene."""
    from pathlib import Path
    found = {}
    if dem is not None:
        for s in getattr(dem, "samplers", [dem]):
            found[str(s.path)] = s.kind
    parts = []
    for path, kind in dem_sources(spec):
        kind = found.get(str(path), kind)
        parts.append(Path(path).name + ("(dtm)" if kind == "dtm" else ""))
    return "dem:" + "+".join(parts) if parts else "none"
