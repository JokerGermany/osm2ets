# SPDX-License-Identifier: GPL-3.0-or-later
"""Höhen: Geländemodell abtasten, glätten, Brücken und Tunnel einarbeiten.

Alle Rechnungen laufen auf einem gemeinsamen Graphen aus den verdichteten
Punkten aller Stücke; Punkte an gemeinsamen OSM-Knoten sind ein Knoten. Damit
haben alle Straßen an einer Kreuzung dieselbe Höhe.

Ablauf:
  1. Gelände entlang jedes Stücks abtasten und glätten (ohne Geländemodell: 0).
     Stückenden werden auf den ungeglätteten Wert am OSM-Knoten festgehalten.
  2. Brücken (Bauwerke ab `min_bridge_length_m`), unter denen keine Straße des
     Netzes liegt, werden um `bridge_clearance_m × layer` angehoben. Die Anhebung
     fällt entlang des Netzes mit höchstens `max_ramp_grade` ab – so entstehen
     Rampen, auch über Kreuzungen hinweg. Brücken über Straßen des Netzes hebt
     erst Schritt 4 an, und nur so weit, wie der Lichtraum es verlangt.
  3. Bauwerke als Ganzes: Brückendecks hängen nicht ins Tal durch, Tunnel
     steigen nicht über den Berg. Dafür wird jedes zusammenhängende Bauwerk
     (auch über Kreuzungen im Bauwerk hinweg) harmonisch zwischen seinen
     Widerlagern bzw. Portalen interpoliert.
  4. Höhenfreie Kreuzungen mit zu wenig Abstand: Liegt unten ein Tunnel, wird
     er abgesenkt, sonst wird die obere Straße angehoben (Rangfolge: layer,
     Brücke, aktuelle Höhe, Rampe).
"""
from __future__ import annotations

import heapq
import logging
import math
from typing import Optional

import numpy as np

from .geometry import NO_NODE, Piece, Projector, way_maxheight
from .network import is_bridge, is_tunnel, parse_layer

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


def smooth_along(s: np.ndarray, h: np.ndarray, window: float) -> np.ndarray:
    """Gleitender Mittelwert über die Bogenlänge (Fensterbreite in Metern)."""
    if len(s) < 3 or window <= 0 or s[-1] <= 0:
        return h.copy()
    step = max(min(window / 8.0, float(np.median(np.diff(s)))), 0.5)
    m = max(int(math.ceil(s[-1] / step)) + 1, 2)
    grid = np.linspace(0.0, s[-1], m)
    hg = np.interp(grid, s, h)
    k = max(1, int(round(window / (grid[1] - grid[0]))))
    if k % 2 == 0:
        k += 1
    pad = k // 2
    padded = np.pad(hg, pad, mode="edge")
    smoothed = np.convolve(padded, np.ones(k) / k, mode="valid")
    return np.interp(s, grid, smoothed)


def low_percentile_along(s: np.ndarray, h: np.ndarray, window: float, q: float) -> np.ndarray:
    """Gleitendes Perzentil q (0–100) über die Bogenlänge – unterdrückt Bäume/Gebäude im DSM."""
    if len(s) < 3 or window <= 0:
        return h.copy()
    out = np.empty_like(h)
    half = window / 2
    lo = 0
    hi = 0
    for i, si in enumerate(s):
        while s[lo] < si - half:
            lo += 1
        while hi < len(s) and s[hi] <= si + half:
            hi += 1
        out[i] = np.percentile(h[lo:hi], q)
    return out


def clamp_grade(z: np.ndarray, ea, eb, elen, grade: float, iterations: int = 200,
                fixed: Optional[np.ndarray] = None, only: Optional[np.ndarray] = None,
                ranks: Optional[tuple[np.ndarray, np.ndarray]] = None) -> int:
    """Begrenzt die Steigung jeder Kante auf grade, indem beide Enden aufeinander zu
    rücken (Relaxation über den gemeinsamen Graphen). `fixed` hält Punkte fest; `only`
    erlaubt je Punkt nur eine Richtung (+1 nur anheben, −1 nur absenken, 0 beide);
    `ranks` = (Rang je Punkt, Rang je Kante): Eine Kante bewegt nur Punkte, die nicht wichtiger sind als sie.
    Gibt die Zahl der Durchläufe zurück."""
    a = np.asarray(ea, np.int64)
    b = np.asarray(eb, np.int64)
    w = np.maximum(np.asarray(elen, float), 1e-6)
    grade = np.broadcast_to(np.asarray(grade, float), w.shape)
    if not (grade > 0).any():
        return 0
    fa = fixed[a] if fixed is not None else np.zeros(len(a), bool)
    fb = fixed[b] if fixed is not None else np.zeros(len(b), bool)
    if ranks is not None:
        fa, fb = fa | (ranks[0][a] < ranks[1]), fb | (ranks[0][b] < ranks[1])
    oa = only[a] if only is not None else np.zeros(len(a), np.int8)
    ob = only[b] if only is not None else np.zeros(len(b), np.int8)
    for it in range(iterations):
        dz = z[b] - z[a]
        excess = np.abs(dz) - grade * w
        bad = excess > 1e-3
        if not bad.any():
            return it
        # a rückt in Richtung von dz, b entgegengesetzt – je Ende nur, wo das erlaubt ist
        s = np.sign(dz)
        ca = ~fa & ((oa == 0) | (oa == s))
        cb = ~fb & ((ob == 0) | (ob == -s))
        bad &= ca | cb
        if not bad.any():
            return it
        # Anteil je Ende: unbeweglich = 0, sonst halb bzw. ganz
        share_a = np.where(ca, np.where(cb, 0.5, 1.0), 0.0)
        share_b = np.where(cb, np.where(ca, 0.5, 1.0), 0.0)
        corr = np.where(bad, s * excess, 0.0)
        delta = np.zeros_like(z)
        cnt = np.zeros_like(z)
        np.add.at(delta, a, corr * share_a)
        np.add.at(delta, b, -corr * share_b)
        np.add.at(cnt, a, (bad & ca).astype(float))
        np.add.at(cnt, b, (bad & cb).astype(float))
        z += np.where(cnt > 0, delta / np.maximum(cnt, 1), 0.0)
    return iterations


# Höchste Längsneigung nach RAA (Entwurfsklassen): EKA 1A 4 %, EKA 1B/2 4,5 %, Rampen ~6 %
MAJOR = {"motorway", "trunk"}
GRADE_BY_HIGHWAY = {"motorway": 0.06, "trunk": 0.06}
# Gleise (Pseudo-Klasse, osmread.RAIL_CLASS): Steigung und Glättungsfenster aus dem Profil
# (railway.max_grade, railway.smoothing_window_m), auch für Rampen an Brücken und Unterführungen;
# Gleisbrücken werden nicht pauschal angehoben, unter Straßenbrücken bleibt das Gleis liegen
# (außer unter Autobahnen/Kraftfahrstraßen), über Straßen ebenso (die Straße wird abgesenkt)
RAIL = "railway"
# Rang der Straßenklassen für die Höhe, klein = wichtig (alle anderen: MINOR_RANK). Wichtigere Straßen folgen dem Gelände,
# ohne sich nach den unwichtigeren zu richten; diese schließen an deren Höhe an (settle_grades)
RANK_BY_HIGHWAY = {"motorway": 0, "trunk": 0, RAIL: 0, "motorway_link": 1, "trunk_link": 1, "primary": 1, "primary_link": 1,
                   "secondary": 1, "secondary_link": 1, "tertiary": 1, "tertiary_link": 1,
                   "track": 3, "path": 3, "footway": 3, "cycleway": 3, "bridleway": 3, "steps": 3}
MINOR_RANK = 2
FOOT_WAYS = frozenset({"path", "footway", "cycleway", "bridleway", "steps", "pedestrian"})
# Steigung der Bindungen (0,5 m lang) zwischen Fahrbahnen, die sich überdecken: praktisch gleiche Höhe
TIE_GRADE = 0.06
# Glättungsfenster der Geländehöhe längs der Straße (m): Autobahnen weiträumiger
WINDOW_BY_HIGHWAY = {"motorway": 200.0, "trunk": 180.0, "motorway_link": 140.0, "trunk_link": 140.0}


# Bauwerk unter der Fahrbahn: die Brückenkörper (shared_simple, shared_2lanes_x_1way,
# shared_hw_exit, shared_3lanes_x_1way aus /model2/railing/bridge/, ETS2 1.61) reichen
# gemessen 1,57–1,59 m unter die Fahrbahn
DECK_THICKNESS_M = 1.6
SAG_WINDOW_M = 160.0      # Mulden in Autobahnprofilen auffüllen (Spielmeter)
SAG_MAX_RAISE_M = 3.0
# Reserve beim Anheben an Kreuzungen: mit Geländemodell verschieben Steigungsgrenzen und Hülle
# danach die Höhen um einige Zentimeter (ohne pauschales Anheben fehlte sonst bis 0,11 m Lichtraum)
CLEARANCE_MARGIN_M = 0.2
# Durchfahrtshöhe unter jeder Brücke ohne maxheight-Angabe: mindestens 4,5 m unter der Bauwerksunterkante (Bauwerk 1,6 m),
# und zwar über die ganze Breite der unteren Fahrbahn unter dem ganzen Bauwerk – beide Straßen steigen oder fallen auf diesem
# Stück (ein Feldweg unter der A 70 stieg gleich hinter der Achse wieder an: 4,4 m in der Mitte, 3,0 m am Rand)
MIN_HEADROOM_M = 4.5
# Kurze Tunnel der unteren Straße sind Unterführungen: Die Pipeline macht die Straße darüber zur Brücke (pipeline.implicit_bridges),
# also gilt dort dieselbe Durchfahrtshöhe. Längere liegen unter einem Berg
UNDERPASS_MAX_TUNNEL_M = 80.0
# Umsetzung im Writer: Einbahn-Fahrbahnen liegen dort bis rund 2 m seitlich versetzt (Fahrbahnmitte statt
# OSM-Linie), Bögen werden Hermite-Kurven. An der Rampe unter der A 9 bei Bayreuth-Nord wanderte der
# Kreuzungspunkt so 6 m die steigende Rampe hinauf – im Spiel 0,4 m weniger Lichtraum als berechnet.
# Daher die Breiten um den Versatz vergrößert und eine kleine Reserve für die Kurven.
LATERAL_SHIFT_M = 2.0
GEOMETRY_RESERVE_M = 0.3
MAJOR_LOWER = {"motorway", "motorway_link", "trunk", "trunk_link", "primary", "primary_link", RAIL}
# halbe Breite je Straßenklasse (Spielmeter, Modellrand; Autobahn: ger16 −9…8 m; Gleis: eingleisig
# etwa ±2,5 m, geschätzt wie in mapping.jsonc)
HALF_WIDTH_M = {"motorway": 9.0, "trunk": 8.0, "primary": 5.0, "motorway_link": 5.0,
                "trunk_link": 5.0, "primary_link": 4.0, "secondary": 4.0, "tertiary": 4.0, RAIL: 2.5}
# halbe Breite des Brückenkörpers ohne Versatz, wo er breiter ist als die Fahrbahn (bridge_bodies in mapping.jsonc des Writers)
DECK_HALF_M = {"motorway": 9.0, "trunk": 9.0, "motorway_link": 6.9, "trunk_link": 6.9}
DECK_HALF_DEFAULT_M = 6.6


def _maxheight(piece: Piece, seg: int) -> Optional[float]:
    tags = piece.chain.parts[piece.dense.seg_part[seg]].edge.way.tags
    return way_maxheight(tags)


def _seg_dir_slope(piece: Piece, seg: int):
    d = piece.dense
    a, b = np.asarray(d.xy[seg], float), np.asarray(d.xy[seg + 1], float)
    v = b - a
    n = float(np.hypot(*v)) or 1.0
    z = getattr(d, "z", None)
    return v / n, n


def _profile_at(piece: Piece, off: int, canon, z, seg: int, t: float, ds: float):
    """Punkt ds Meter (Lage-Bogenlänge) vom Punkt (seg, t) entlang des Stücks: (xy, Höhe, Richtung,
    Segment) – am Stückende festgehalten."""
    xy = np.asarray(piece.dense.xy, float)
    seglen = np.hypot(*np.diff(xy, axis=0).T)
    cum = np.concatenate([[0.0], np.cumsum(seglen)])
    s = min(max(cum[seg] + t * seglen[seg] + ds, 0.0), cum[-1])
    i = int(min(max(np.searchsorted(cum, s, side="right") - 1, 0), len(seglen) - 1))
    tt = (s - cum[i]) / seglen[i] if seglen[i] > 0 else 0.0
    h0, h1 = z[canon[off + i]], z[canon[off + i + 1]]
    d = (xy[i + 1] - xy[i]) / (seglen[i] or 1.0)
    return xy[i] + tt * (xy[i + 1] - xy[i]), float(h0 + tt * (h1 - h0)), d, i


def _worst_gap(pieces, offsets, canon, z, up, low):
    """Ungünstigste Stelle der Überdeckung: obere Straße (Stück, Segment, t) über unterer. Tastet die
    untere Fahrbahn (Mitte und beide Ränder) unter dem ganzen Bauwerk ab und misst mit den echten
    Höhenverläufen beider Straßen. Rückgabe (Höhenabstand der Achsen dort, Segment oben, Segment unten).

    Die frühere Pauschale (10 % Steigung über die halben Breiten, halbiert) reichte bei schräger
    Kreuzung nicht: A 9 über die Rampe bei Bayreuth-Nord – die Rampe steigt unter der fallenden Autobahn
    an, im Spiel blieben am Bauwerksrand 3,3 m."""
    (lu, su, tu), (ll, sl, tl) = up, low
    pu, pl = pieces[lu], pieces[ll]
    hw_up = DECK_HALF_M.get(_highway(pu, su), DECK_HALF_DEFAULT_M) + LATERAL_SHIFT_M
    hw_low = HALF_WIDTH_M.get(_highway(pl, sl), 4.0) + LATERAL_SHIFT_M
    c, _, du, _ = _profile_at(pu, offsets[lu], canon, z, su, tu, 0.0)
    _, _, dl, _ = _profile_at(pl, offsets[ll], canon, z, sl, tl, 0.0)
    sin = max(abs(float(du[0] * dl[1] - du[1] * dl[0])), 0.3)
    reach = (hw_up + hw_low) / sin + 2.0
    nu = np.array([-du[1], du[0]])
    best = (math.inf, su, sl)
    for ds in np.arange(-reach, reach + 0.01, 1.0):
        q, hl, dq, il = _profile_at(pl, offsets[ll], canon, z, sl, tl, float(ds))
        nq = np.array([-dq[1], dq[0]])
        for y in (-hw_low, 0.0, hw_low):
            p = q + y * nq
            b = float((p - c) @ nu)
            if abs(b) > hw_up:
                continue
            a = float((p - c) @ du)
            _, hu, _, iu = _profile_at(pu, offsets[lu], canon, z, su, tu, a)
            if hu - hl < best[0]:
                best = (hu - hl, iu, il)
    return best


def _highway(piece: Piece, seg: int) -> str:
    return piece.chain.parts[piece.dense.seg_part[seg]].edge.highway


def _piece_window(piece: Piece, default: float, extra: Optional[dict] = None) -> float:
    n = max(len(piece.dense.xy) - 1, 1)
    best = default
    for hw, win in {**WINDOW_BY_HIGHWAY, **(extra or {})}.items():
        share = sum(1 for j in range(n) if _highway(piece, j) == hw) / n
        if share >= 0.5:
            best = max(best, win)
    return best


# Fahrgassen von Rastplätzen folgen dem Geländemodell genau (dort ist die Fahrbahn schon drin, und dazwischen liegen
# Parkplätze); mit dem üblichen Fenster lagen die kurzen Stücke bis 1 m daneben. Ihre Rampen: halb so lang wie sonst
REST_WINDOW_M = 30.0
REST_RAMP_WINDOW_M = 60.0


def rest_lanes(pieces: list[Piece]) -> tuple[set[int], set[int]]:
    """Fahrgassen von Rastplätzen – zusammenhängende Einbahn-Service-Wege ohne Bauwerke, an denen wenigstens zwei Rampen
    (motorway_link/trunk_link) hängen – und diese Rampen, als Indizes in ``pieces``."""
    def service(part) -> bool:
        return part.edge.highway == "service" and part.edge.way.tags.get("oneway") in ("yes", "1", "true", "-1")

    def lane(p: Piece) -> bool:
        return all(service(part) for part in p.chain.parts) and not any(f[0] or f[1] for f in _segment_flags(p))

    def ramp(p: Piece) -> bool:       # am Ende darf ein Stück Service-Weg hängen
        link = [part.edge.highway.endswith("_link") for part in p.chain.parts]
        return any(link) and all(k or service(part) for k, part in zip(link, p.chain.parts))

    at: dict = {}
    for i, p in enumerate(pieces):
        if len(p.dense.xy) < 2:
            continue
        for st in (True, False):
            key = _endpoint_key(p, st)
            if key[0] == "n":
                at.setdefault(key, []).append(i)
    is_lane = [len(p.dense.xy) >= 2 and lane(p) for p in pieces]
    is_ramp = [len(p.dense.xy) >= 2 and ramp(p) for p in pieces]
    lanes: set[int] = set()
    ramps: set[int] = set()
    seen: set[int] = set()
    for i0 in range(len(pieces)):
        if not is_lane[i0] or i0 in seen:
            continue
        net, own, stack = {i0}, set(), [i0]
        while stack:
            p = pieces[stack.pop()]
            for st in (True, False):
                for j in at.get(_endpoint_key(p, st), ()):
                    if is_lane[j] and j not in net:
                        net.add(j)
                        stack.append(j)
                    elif is_ramp[j]:
                        own.add(j)
        seen |= net
        if len(own) >= 2:
            lanes |= net
            ramps |= own
    return lanes, ramps


def _road_width(piece: Piece, seg: int) -> float:
    """Geschätzte Fahrbahnbreite (Spielmeter) – passend zu mapping.jsonc des Writers."""
    edge = piece.chain.parts[piece.dense.seg_part[seg]].edge
    hw = edge.highway
    tags = edge.way.tags
    oneway = tags.get("oneway") in ("yes", "1", "true") or hw in ("motorway", "motorway_link")
    if hw in ("motorway", "trunk") and oneway:
        try:
            return 14.5 if int(str(tags.get("lanes", "2")).split(";")[0]) >= 3 else 11.0
        except ValueError:
            return 11.0
    if hw == RAIL:
        return 5.0
    if hw.endswith("_link") or oneway:
        return 6.5
    return 8.0


TWIN_HIGHWAYS = ("motorway", "trunk")


def align_partner_points(pieces: list[Piece], scale_h: float, max_gap: float = 25.0,
                         snap: float = 2.0, margin: float = 1.0) -> int:
    """Setzt auf nebeneinanderliegende Straßen Punkte genau gegenüber.

    Die Höhenbindung zwischen Richtungsfahrbahnen (`twin_ties`) und sich überdeckenden
    Fahrbahnen (`overlap_ties`) verbindet je Punkt den nächsten Punkt der anderen
    Straße. Liegen die verdichteten Punkte beider Straßen versetzt (z. B. alle 19 m
    gegen alle 16 m), wird ein Punkt an einen bis zu halben Punktabstand entfernten
    Partner gebunden und übernimmt dessen Höhe: Bei Gefälle entsteht eine Treppe
    (abwechselnd ebene und steile Abschnitte, bis ~0,5 m daneben). Das Spiel zieht
    die Fahrbahn als Hermite-Kurve durch diese Treppe; in den Mulden liegen Gelände
    und Füllgelände dann über dem Asphalt.

    Hier wird für jeden Punkt der Lotfußpunkt auf der Partnerstraße eingefügt (wenn
    dort nicht schon ein Punkt liegt), so dass die Bindung quer zur Fahrbahn wirkt.
    Gibt die Zahl der eingefügten Punkte zurück.
    """
    from scipy.spatial import cKDTree

    pos, owner, local = [], [], []
    for pi, p in enumerate(pieces):
        d = p.dense
        if len(d.xy) < 2:
            continue
        for j in range(len(d.xy)):
            pos.append(d.xy_game[j]); owner.append(pi); local.append(j)
    if not pos:
        return 0
    pos = np.asarray(pos, float)
    owner = np.asarray(owner)
    local = np.asarray(local)

    def tangent(p: Piece, j: int) -> np.ndarray:
        g = p.dense.xy_game
        t = g[min(j + 1, len(g) - 1)] - g[max(j - 1, 0)]
        n = float(np.hypot(*t))
        return t / n if n > 1e-9 else np.array([1.0, 0.0])

    tree = cKDTree(pos)
    # je (Punkt, andere Straße) der nächste Lotfußpunkt: (Abstand, Segment, t)
    best: dict[tuple[int, int], tuple[float, int, float]] = {}
    for i, k in tree.query_pairs(r=max_gap):
        if owner[i] == owner[k]:
            continue
        for a, b in ((i, k), (k, i)):
            pa, pb = pieces[owner[a]], pieces[owner[b]]
            g = pb.dense.xy_game
            m = len(g)
            P = pos[a]
            for s in (local[b] - 1, local[b]):
                if s < 0 or s >= m - 1:
                    continue
                A, B = g[s], g[s + 1]
                AB = B - A
                L2 = float(AB @ AB)
                if L2 < 1e-12:
                    continue
                t = min(max(float((P - A) @ AB) / L2, 0.0), 1.0)
                dist = float(np.hypot(*(P - (A + t * AB))))
                key = (int(a), int(owner[b]))
                if dist < best.get(key, (1e18, 0, 0.0))[0]:
                    best[key] = (dist, int(s), t)

    inserts: dict[int, list[tuple[int, float]]] = {}
    for (a, pb_i), (dist, s, t) in best.items():
        pa, pb = pieces[owner[a]], pieces[pb_i]
        ja = int(local[a])
        na = len(pa.dense.xy)
        g = pb.dense.xy_game
        seg_vec = g[s + 1] - g[s]
        seg_len = float(np.hypot(*seg_vec))
        if seg_len < 1e-9:
            continue
        cos = abs(float(tangent(pa, ja) @ (seg_vec / seg_len)))
        sa = min(ja, na - 2)
        twin = (_highway(pa, sa) in TWIN_HIGHWAYS and _highway(pb, s) in TWIN_HIGHWAYS
                and cos >= 0.95 and dist <= max_gap)
        wa = max(_road_width(pa, sa), _road_width(pa, max(ja - 1, 0)))
        overlap = cos >= 0.9 and dist < (wa + _road_width(pb, s)) / 2 + margin
        if not (twin or overlap):
            continue
        if t * seg_len < snap or (1 - t) * seg_len < snap:
            continue   # dort liegt schon ein Punkt
        inserts.setdefault(pb_i, []).append((s, t))

    added = 0
    for pi, lst in inserts.items():
        added += _insert_dense(pieces[pi].dense, lst, scale_h, snap)
    return added


def _insert_dense(d, inserts: list[tuple[int, float]], scale_h: float, snap: float) -> int:
    """Fügt Punkte (Segment, t) in eine verdichtete Linie ein (Abstand ≥ snap Spielmeter)."""
    by_seg: dict[int, list[float]] = {}
    for s, t in inserts:
        by_seg.setdefault(s, []).append(t)
    xy, ids, parts = [d.xy[0]], [d.node_ids[0]], []
    added = 0
    for s in range(len(d.xy) - 1):
        a, b = d.xy[s], d.xy[s + 1]
        seg_len = float(np.hypot(*(d.xy_game[s + 1] - d.xy_game[s])))
        last = 0.0
        for t in sorted(by_seg.get(s, ())):
            if (t - last) * seg_len < snap or (1 - t) * seg_len < snap:
                continue
            xy.append(a + t * (b - a)); ids.append(NO_NODE); parts.append(d.seg_part[s])
            last = t
            added += 1
        xy.append(b); ids.append(d.node_ids[s + 1]); parts.append(d.seg_part[s])
    if added:
        d.xy = np.asarray(xy, float)
        d.node_ids = np.asarray(ids, np.int64)
        d.seg_part = np.asarray(parts, np.int64)
        d.s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(d.xy, axis=0).T))])
        d.set_scale(scale_h)
    return added


def overlap_ties(pieces, offsets, canon, movable: np.ndarray, margin: float = 1.0):
    """Paare von Punkten verschiedener Straßen, deren Fahrbahnen sich überdecken.
    Ergebnis: (a, b, Gewicht) mit kleinem Gewicht – die Steigungsgrenze hält sie
    dann praktisch auf gleicher Höhe."""
    from scipy.spatial import cKDTree

    pos, width, owner, vid, kind = [], [], [], [], []
    for pi, (p, off) in enumerate(zip(pieces, offsets)):
        d = p.dense
        n = len(d.xy)
        for j in range(n):
            c = int(canon[off + j])
            if not movable[c]:
                continue
            w = max(_road_width(p, min(j, n - 2)), _road_width(p, max(j - 1, 0)))
            pos.append(d.xy_game[j]); width.append(w); owner.append(pi); vid.append(c)
            seg = min(j, n - 2)
            kind.append(2 if p.chain.parts[d.seg_part[seg]].edge.role == "visible"
                        else 1 if _highway(p, seg) in ("motorway", "trunk") else 0)
    if not pos:
        return []
    pos = np.asarray(pos); width = np.asarray(width)
    tree = cKDTree(pos)
    ties = {}
    for i, j in tree.query_pairs(r=float(width.max()) + margin):
        if owner[i] == owner[j] or vid[i] == vid[j]:
            continue
        # Sichtstück unter/neben einer Autobahn zieht deren Fahrbahn nicht herunter (A 70 vor der
        # Brücke über die St 2183: Weg schräg unter dem Brückenende, Fahrbahn sank 2 m ab)
        if {kind[i], kind[j]} == {1, 2}:
            continue
        dist = float(np.linalg.norm(pos[i] - pos[j]))
        need = (width[i] + width[j]) / 2 + margin
        if dist >= need:
            continue
        key = (min(vid[i], vid[j]), max(vid[i], vid[j]))
        ties[key] = min(ties.get(key, 1e9), 0.5)
    return [(a, b, w) for (a, b), w in ties.items()]


def twin_ties(pieces, offsets, canon, movable, max_gap: float = 25.0):
    """Richtungsfahrbahnen (Autobahn/Kraftfahrstraße, Einbahn) eng nebeneinander und etwa
    parallel: auf gleiche Höhe binden – sonst entstehen im Mittelstreifen Stufen."""
    from scipy.spatial import cKDTree

    pos, tang, owner, vid = [], [], [], []
    for pi, (p, off) in enumerate(zip(pieces, offsets)):
        d = p.dense
        n = len(d.xy)
        if n < 2:
            continue
        for j in range(n):
            seg = min(j, n - 2)
            if _highway(p, seg) not in ("motorway", "trunk"):
                continue
            c = int(canon[off + j])
            if not movable[c]:
                continue
            a, b = d.xy_game[max(j - 1, 0)], d.xy_game[min(j + 1, n - 1)]
            t = np.asarray(b, float) - np.asarray(a, float)
            nt = np.linalg.norm(t)
            if nt < 1e-6:
                continue
            pos.append(d.xy_game[j]); tang.append(t / nt); owner.append(pi); vid.append(c)
    if not pos:
        return []
    pos = np.asarray(pos, float); tang = np.asarray(tang)
    tree = cKDTree(pos)
    best: dict = {}
    for i, j in tree.query_pairs(r=max_gap):
        if owner[i] == owner[j] or vid[i] == vid[j]:
            continue
        if abs(float(tang[i] @ tang[j])) < 0.95:
            continue
        d = float(np.linalg.norm(pos[i] - pos[j]))
        # je Punkt nur der nächste Partner
        for x, y in ((i, j), (j, i)):
            if d < best.get(x, (1e9, -1))[0]:
                best[x] = (d, y)
    ties = {}
    for x, (d, y) in best.items():
        key = (min(vid[x], vid[y]), max(vid[x], vid[y]))
        ties[key] = 0.5
    return [(a, b, w) for (a, b), w in ties.items()]


def junction_plateaus(pieces, offsets, canon, adj, degree, movable, radius: float = 25.0, sloped=frozenset()):
    """Ebenerdige Kreuzungen normaler Straßen bekommen eine waagerechte Fläche
    (Radius ≈ Kreuzungs-Prefab), weil die Prefabs waagerecht eingesetzt werden. Nicht an den Punkten ``sloped``
    (Gabeln auf Rastplätzen: der Writer neigt deren Prefabs mit der Fahrgasse)."""
    motorway = set()
    for p, off in zip(pieces, offsets):
        for j, part_idx in enumerate(p.dense.seg_part):
            edge = p.chain.parts[part_idx].edge
            if edge.highway in ("motorway", "trunk") or edge.highway.endswith("motorway_link"):
                motorway.add(int(canon[off + j])); motorway.add(int(canon[off + j + 1]))
    ties = []
    for v, deg in degree.items():
        if deg < 3 or v in motorway or not movable[v] or v in sloped:
            continue
        dist = {v: 0.0}
        stack = [v]
        while stack:
            a = stack.pop()
            for b, w in adj.get(a, ()):
                nd = dist[a] + w
                if nd <= radius and nd < dist.get(b, 1e9):
                    dist[b] = nd
                    stack.append(b)
        ties += [(v, u, 0.5) for u in dist if u != v and movable[u]]
    return ties


def _reach(val: np.ndarray, adj: dict) -> np.ndarray:
    """Kleinster Wert val[u] + Weg(u, v) über alle Punkte u (Dijkstra; Kantenwert = erlaubter Höhenunterschied)."""
    heap = [(float(v), i) for i, v in enumerate(val) if v < math.inf]
    heapq.heapify(heap)
    while heap:
        v, i = heapq.heappop(heap)
        if v > val[i]:
            continue
        for j, w in adj.get(i, ()):
            if v + w < val[j]:
                val[j] = v + w
                heapq.heappush(heap, (v + w, j))
    return val


def settle_grades(z: np.ndarray, ea, eb, drop, erank, vrank: np.ndarray, up_only: Optional[np.ndarray] = None,
                  down_only: Optional[np.ndarray] = None) -> np.ndarray:
    """Steigungsgrenzen nach Straßenrang einhalten (`drop`: größter Höhenunterschied je Kante). Die wichtigsten Straßen
    zuerst und nur unter sich: Mittel aus oberer und unterer Hülle, höchstens so steil wie erlaubt. Dann Rang für Rang die
    nächsten ebenso, wo nötig so weit angehoben oder abgesenkt, dass sie die schon festen erreichen. So zieht eine Kette von
    Feldwegen hinunter ins Tal keine Autobahn mit, an der sie über eine Betriebszufahrt hängt."""
    ea, eb, erank = np.asarray(ea, np.int64), np.asarray(eb, np.int64), np.asarray(erank)
    drop = np.asarray(drop, float)
    out = z.copy()
    for level in np.unique(vrank):
        own = vrank == level
        inner: dict[int, list[tuple[int, float]]] = {}
        near = np.full(len(z), math.inf)    # Kegel um die festen Punkte: höchstens …
        far = np.full(len(z), math.inf)     # … und (negativ) mindestens so hoch
        for e in np.flatnonzero((erank == level) & (own[ea] | own[eb])):
            a, b, w = int(ea[e]), int(eb[e]), float(drop[e])
            if own[a] and own[b]:
                inner.setdefault(a, []).append((b, w))
                inner.setdefault(b, []).append((a, w))
                continue
            v, u = (a, b) if own[a] else (b, a)
            near[v] = min(near[v], out[u] + w)
            far[v] = min(far[v], w - out[u])
        hi, lo = _reach(near, inner), -_reach(far, inner)
        with np.errstate(invalid="ignore"):     # Punkte anderer Ränge (unendlich) zählen hier nicht
            mid = (_reach(np.where(own, out, math.inf), inner) - _reach(np.where(own, -out, math.inf), inner)) / 2
            new = np.where(lo > hi, (lo + hi) / 2, np.clip(mid, lo, np.maximum(lo, hi)))
        if up_only is not None:
            new = np.where(up_only, np.maximum(out, new), new)
        if down_only is not None:
            new = np.where(down_only, np.minimum(out, new), new)
        out[own] = new[own]
    return out


def pin_ends(s: np.ndarray, h: np.ndarray, start: float, end: float) -> np.ndarray:
    """Verschiebt das Profil linear so, dass es an den Enden die Pin-Werte trifft."""
    if s[-1] <= 0:
        return h.copy()
    t = s / s[-1]
    return h + (start - h[0]) * (1 - t) + (end - h[-1]) * t


def _endpoint_key(piece: Piece, at_start: bool):
    nid = piece.dense.node_ids[0 if at_start else -1]
    cut = piece.start_cut if at_start else piece.end_cut
    if nid != NO_NODE and not cut:
        return ("n", int(nid))
    return ("c", piece.key, at_start)


def _propagate(values: np.ndarray, adj: dict, seeds, grade: float) -> None:
    """Max-Ausbreitung: values(u) >= values(v) - grade·Abstand. Arbeitet in
    place und startet nur von `seeds` (Indizes mit erhöhtem Wert)."""
    heap = [(-float(values[v]), int(v)) for v in seeds if values[v] > 0]
    heapq.heapify(heap)
    while heap:
        negv, v = heapq.heappop(heap)
        val = -negv
        if val < values[v]:
            continue
        for u, w in adj.get(v, ()):
            nv = val - grade * w
            if nv > 0 and nv > values[u]:
                values[u] = nv
                heapq.heappush(heap, (-nv, u))


class _Structure:
    """Zusammenhängendes Bauwerk (Brücke oder Tunnel) im Punktgraphen."""

    MAX_INTERIOR = 4000  # darüber wird nicht interpoliert (Speicher)

    def __init__(self, vertices: np.ndarray, edges: list[int], length: float):
        self.vertices = vertices
        self.edges = edges
        self.length = length
        self.abutments = np.empty(0, np.int64)
        self.interior = np.empty(0, np.int64)
        self.operator: Optional[np.ndarray] = None

    def prepare(self, ea, eb, elen, degree, in_structure_edges: set[int], incident) -> None:
        verts = set(self.vertices.tolist())
        # Widerlager/Portal: Punkt mit einer Kante außerhalb des Bauwerks.
        # Enden mitten im Bauwerk (Zuschnitt, abgeschnittene Daten) sind keine
        # Widerlager – sie übernehmen die Höhe ihres Nachbarn (Neumann-Rand).
        # Nur wenn es gar kein echtes Widerlager gibt, dienen die Enden als Rand.
        abut = [v for v in self.vertices if any(e not in in_structure_edges for e in incident[v])]
        if not abut:
            abut = [v for v in self.vertices if degree[v] <= 1]
        self.abutments = np.array(sorted(abut), np.int64)
        self.interior = np.array(sorted(verts - set(abut)), np.int64)
        if not len(self.abutments) or not len(self.interior) or len(self.interior) > self.MAX_INTERIOR:
            self.operator = None
            return
        ii = {int(v): k for k, v in enumerate(self.interior)}
        ai = {int(v): k for k, v in enumerate(self.abutments)}
        n, m = len(self.interior), len(self.abutments)
        A = np.zeros((n, n))
        B = np.zeros((n, m))
        for e in self.edges:
            a, b = int(ea[e]), int(eb[e])
            w = 1.0 / max(float(elen[e]), 1e-6)
            for x, y in ((a, b), (b, a)):
                if x in ii:
                    A[ii[x], ii[x]] += w
                    if y in ii:
                        A[ii[x], ii[y]] -= w
                    else:
                        B[ii[x], ai[y]] -= w
        try:
            self.operator = np.linalg.solve(A, -B)  # H_innen = operator @ H_widerlager
        except np.linalg.LinAlgError:
            self.operator = None

    def interpolate(self, z: np.ndarray) -> Optional[np.ndarray]:
        if self.operator is None:
            return None
        return self.operator @ z[self.abutments]


def _components(edge_ids: list[int], ea, eb, elen) -> list[_Structure]:
    parent: dict[int, int] = {}

    def find(x):
        while parent.setdefault(x, x) != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    for e in edge_ids:
        ra, rb = find(int(ea[e])), find(int(eb[e]))
        if ra != rb:
            parent[ra] = rb
    groups: dict[int, list[int]] = {}
    for e in edge_ids:
        groups.setdefault(find(int(ea[e])), []).append(e)
    out = []
    for edges in groups.values():
        verts = np.unique(np.concatenate([ea[edges], eb[edges]]))
        out.append(_Structure(verts, edges, float(elen[edges].sum())))
    return out


def apply_elevation(pieces: list[Piece], profile, dem: Optional[DemSampler],
                    max_iterations: int = 8) -> dict:
    """Setzt piece.dense.z (Spielmeter) für alle Stücke. Gibt Kennzahlen zurück.

    Brückenhöhe und Rampensteigung gelten im Spiel (Fahrzeuge sind 1:1),
    das Gelände wird mit dem Höhenmaßstab umgerechnet.
    """
    from .qa import find_crossings

    rail_cfg = getattr(profile, "railway", None) or {}
    rail_window = float(rail_cfg.get("smoothing_window_m") or 0.0)
    rail_grade = float(rail_cfg.get("max_grade") or 0.0)
    extra_windows = {RAIL: rail_window} if rail_window > 0 else None

    # --- Punktgraph: gemeinsame Knoten zusammenlegen
    offsets: list[int] = []
    total = 0
    for p in pieces:
        offsets.append(total)
        total += len(p.dense.xy)
    canon = np.arange(total)
    first_by_key: dict = {}
    for p, off in zip(pieces, offsets):
        for at_start, local in ((True, 0), (False, len(p.dense.xy) - 1)):
            key = _endpoint_key(p, at_start)
            vid = off + local
            if key in first_by_key:
                canon[vid] = first_by_key[key]
            else:
                first_by_key[key] = vid

    # --- 1. Gelände (Spielmeter)
    # Copernicus & Co. sind Oberflächenmodelle (Bäume, Gebäude): erst ein
    # bodennahes Perzentil, dann glätten. Geländemodelle (DGM) haben weder Bäume
    # noch Gebäude – dort nur glätten (das Perzentil zöge die Straße auf Dämmen
    # in die Böschung). Enden auf den Mittelwert aller an einem Knoten treffenden
    # Straßen setzen (nicht auf Rohwerte – sonst Spitzen).
    base = np.zeros(total)
    smoothed = []
    end_sum: dict[int, float] = {}
    end_cnt: dict[int, int] = {}
    lanes, lane_ramps = rest_lanes(pieces)
    lane_ends = {int(canon[offsets[i] + k]) for i in lanes for k in (0, len(pieces[i].dense.xy) - 1)}
    for pi, (p, off) in enumerate(zip(pieces, offsets)):
        d = p.dense
        if dem is None:
            smoothed.append(None)
            continue
        raw, dtm_w = dem.sample_with_kind(d.xy)
        has_dtm = bool(dtm_w.any())
        has_dsm = bool((dtm_w < 1.0).any())
        win = _piece_window(p, profile.smoothing_window_m, extra_windows)
        if not has_dsm:
            win = REST_WINDOW_M if pi in lanes else min(win, REST_RAMP_WINDOW_M) if pi in lane_ramps else win
        if has_dsm:
            ground = low_percentile_along(d.s, raw, profile.smoothing_window_m / 2, 25.0)
        else:
            ground = raw.copy()
        ground_dtm = raw.copy() if has_dtm else None
        # unter Brücken liegt das Tal: dort für die Glättung linear zwischen den
        # Brückenenden überbrücken, sonst zieht das breite Fenster die Enden ins Tal
        fl = _segment_flags(p)
        under = np.zeros(len(ground), bool)
        for j, f in enumerate(fl):
            if f[0]:
                under[j] = under[j + 1] = True
        if under.any() and (~under).sum() >= 2:
            inner = under.copy()
            for j, f in enumerate(fl):   # Brückenenden selbst behalten
                if f[0] and (j == 0 or not fl[j - 1][0]):
                    inner[j] = False
                if f[0] and (j + 1 == len(fl) or not fl[j + 1][0]):
                    inner[j + 1] = False
            if inner.any():
                # Perzentil nur über Punkte außerhalb der Brücken: sonst zog das Fenster (± 30 m)
                # das Tal unter der Brücke in die Zufahrten – die A 70 sank vor ihrer Brücke über
                # die St 2183 um gut 2 m ab und stieg auf der Brücke wieder an
                keep = ~inner
                if has_dsm:
                    g2 = low_percentile_along(d.s[keep], raw[keep], profile.smoothing_window_m / 2, 25.0)
                    ground = np.interp(d.s, d.s[keep], g2)
                if has_dtm:
                    # im Geländemodell liegt unter der Brücke das Tal: ebenso überbrücken
                    ground_dtm = np.interp(d.s, d.s[keep], raw[keep])
        if has_dtm:
            ground = ground_dtm if not has_dsm else dtm_w * ground_dtm + (1.0 - dtm_w) * ground
        sm = smooth_along(d.s, ground, win)

        smoothed.append(sm)
        for idx in (0, len(d.xy) - 1):
            c = int(canon[off + idx])
            if c in lane_ends and pi not in lanes and not has_dsm:
                continue            # an Rastplätzen bestimmen die Fahrgassen die Höhe des Knotens
            end_sum[c] = end_sum.get(c, 0.0) + float(sm[idx])
            end_cnt[c] = end_cnt.get(c, 0) + 1
    for p, off, sm in zip(pieces, offsets, smoothed):
        if sm is None:
            continue
        d = p.dense
        c0, c1 = int(canon[off]), int(canon[off + len(d.xy) - 1])
        pinned = pin_ends(d.s, sm, end_sum[c0] / end_cnt[c0], end_sum[c1] / end_cnt[c1])
        base[canon[off:off + len(d.xy)]] = pinned / profile.scale_v

    # --- Kanten
    ea_l, eb_l, elen_l, flags_l, egrade_l, rail_l, erank_l, foot_l = [], [], [], [], [], [], [], []
    flags_by_piece = []
    for p, off in zip(pieces, offsets):
        flags = _segment_flags(p)
        flags_by_piece.append(flags)
        seg_len = np.diff(p.dense.s_game)
        for j in range(len(p.dense.xy) - 1):
            ea_l.append(int(canon[off + j]))
            eb_l.append(int(canon[off + j + 1]))
            elen_l.append(float(seg_len[j]))
            flags_l.append(flags[j])
            hw = _highway(p, j)
            rank = RANK_BY_HIGHWAY.get(hw, MINOR_RANK)
            gmax = rail_grade if hw == RAIL and rail_grade > 0 else GRADE_BY_HIGHWAY.get(hw, profile.terrain_max_grade)
            egrade_l.append(max(profile.terrain_max_grade_track if rank > MINOR_RANK else profile.terrain_max_grade_minor, profile.terrain_max_grade)
                            if rank >= MINOR_RANK else min(gmax, profile.terrain_max_grade))
            rail_l.append(hw == RAIL)
            erank_l.append(rank)
            foot_l.append(hw in FOOT_WAYS)
    ea = np.array(ea_l, np.int64)
    eb = np.array(eb_l, np.int64)
    elen = np.array(elen_l, float)
    erank = np.array(erank_l, np.int64)
    vrank = np.full(total, 9, np.int64)     # Rang eines Punkts: der der wichtigsten Straße dort
    np.minimum.at(vrank, ea, erank)
    np.minimum.at(vrank, eb, erank)
    adj: dict[int, list[tuple[int, float]]] = {}
    incident: dict[int, list[int]] = {}
    for e, (a, b, w) in enumerate(zip(ea_l, eb_l, elen_l)):
        adj.setdefault(a, []).append((b, w))
        adj.setdefault(b, []).append((a, w))
        incident.setdefault(a, []).append(e)
        incident.setdefault(b, []).append(e)
    degree = {v: len(es) for v, es in incident.items()}
    # Rampen an Bauwerken und Kreuzungen breiten sich mit max_ramp_grade aus; auf Gleisen mit deren
    # Steigung (Kanten dafür kürzer gewichtet: Abfall je Kante = max_ramp_grade · w · g/max_ramp_grade)
    adj_ramp: dict[int, list[tuple[int, float]]] = {}
    for e, (a, b, w) in enumerate(zip(ea_l, eb_l, elen_l)):
        g_e = min(rail_grade, profile.max_ramp_grade) if rail_l[e] and rail_grade > 0 else profile.max_ramp_grade
        w2 = w * g_e / profile.max_ramp_grade
        adj_ramp.setdefault(a, []).append((b, w2))
        adj_ramp.setdefault(b, []).append((a, w2))
    if dem is not None:
        # Kanten in Bauwerken nicht begrenzen – dort liegt das Tal unter der Brücke
        keep = np.array([e for e, f in enumerate(flags_l) if not (f[0] or f[1])], np.int64)
        base = settle_grades(base, ea[keep], eb[keep], (elen * np.array(egrade_l))[keep], erank[keep], vrank)

    # --- Bauwerke
    bridge_edges = [e for e, f in enumerate(flags_l) if f[0]]
    tunnel_edges = [e for e, f in enumerate(flags_l) if f[1]]
    min_bridge_game = profile.min_bridge_length_m / profile.scale_h
    bridges_all = _components(bridge_edges, ea, eb, elen)
    bridges = [b for b in bridges_all if b.length >= min_bridge_game]
    tunnels = _components(tunnel_edges, ea, eb, elen)
    for group in (bridges, tunnels):
        for st in group:
            st.prepare(ea, eb, elen, degree, set(st.edges), incident)

    # --- 2. Brücken anheben
    clearance = profile.bridge_clearance_m
    grade = profile.max_ramp_grade
    max_offset = clearance * profile.max_bridge_levels
    lift = np.zeros(total)
    sink = np.zeros(total)
    # Autobahn-/Kraftfahrstraßen-Brücken nicht pauschal anheben: dort wird stattdessen
    # die untere Straße abgesenkt (siehe höhenfreie Kreuzungen)
    major_edge = []
    for p in pieces:
        for j in range(len(p.dense.xy) - 1):
            major_edge.append(_highway(p, j) in MAJOR or _highway(p, j) == RAIL)
    # Kreuzt eine Brücke eine Straße des Netzes, ergibt sich ihre Höhe aus deren Höhe plus
    # Lichtraum (Schritt 4) – kein pauschales Anheben. Pauschal (+Lichtraum über die Linie
    # zwischen den Widerlagern) lag z. B. die BT 46 über der A 9 gut 4 m höher als nötig,
    # samt 120 m langen Dammrampen und Erdplateau neben der Anschlussrampe.
    crossings = find_crossings([p.dense.xy_game for p in pieces])
    # Punkte an höhenfreien Kreuzungen beim späteren Vereinfachen behalten, sonst gehen bis
    # 0,6 m Lichtraum verloren (Douglas-Peucker mit Höhentoleranz auf beiden Straßen)
    for la, sa, t, lb, sb, u in crossings:
        for pc, sc in ((pieces[la], sa), (pieces[lb], sb)):
            keep = getattr(pc.dense, "keep_idx", None)
            if keep is None:
                keep = set(); pc.dense.keep_idx = keep
            keep.update((sc, sc + 1))
    eoff = np.cumsum([0] + [len(p.dense.xy) - 1 for p in pieces])
    crossed = {int(eoff[la] + sa) for la, sa, _, _, _, _ in crossings} | \
              {int(eoff[lb] + sb) for _, _, _, lb, sb, _ in crossings}
    # nur unter einer Straße der Karte: Tunnel unter Gebäuden bleiben, wie sie sind
    underpass = {e for st in tunnels if st.length <= UNDERPASS_MAX_TUNNEL_M and any(e in crossed for e in st.edges) for e in st.edges}
    blanket_skipped = 0
    for st in bridges:
        if all(major_edge[e] for e in st.edges):
            continue
        if any(e in crossed for e in st.edges):
            blanket_skipped += 1
            continue
        if dem is not None and not any(major_edge[e] for e in st.edges):
            continue            # über einen Bach oder etwas, das nicht in der Karte ist: Die Ufer liegen im Geländemodell richtig
        for e in st.edges:
            value = min(clearance * max(flags_l[e][2], 1), max_offset)
            lift[ea[e]] = max(lift[ea[e]], value)
            lift[eb[e]] = max(lift[eb[e]], value)
    _propagate(lift, adj_ramp, np.flatnonzero(lift > 0), grade)

    def heights() -> np.ndarray:
        z = base + lift - sink
        for st in bridges:
            h = st.interpolate(z)
            if h is not None:
                z[st.interior] = np.maximum(z[st.interior], h)
        for st in tunnels:
            h = st.interpolate(z)
            if h is not None:
                z[st.interior] = np.minimum(z[st.interior], h)
        return z

    # --- 4. höhenfreie Kreuzungen
    margin = CLEARANCE_MARGIN_M if dem is not None else 0.0   # nur mit Hülle/Steigungsgrenze danach
    raised = sunk = 0
    sag_filled = 0
    maxheight_used = 0
    iterations = 0
    mh_crossings: set[int] = set()

    def shortfalls(z: np.ndarray, extra: float, sides: Optional[list] = None):
        """Je Kreuzung mit zu wenig Lichtraum: (Punkte, Fehlbetrag, absenken?).
        `sides` sammelt für jede Kreuzung (Punkte oben, Punkte unten)."""
        out = []
        for k, (la, sa, t, lb, sb, u) in enumerate(crossings):
            a0, a1 = int(canon[offsets[la] + sa]), int(canon[offsets[la] + sa + 1])
            b0, b1 = int(canon[offsets[lb] + sb]), int(canon[offsets[lb] + sb + 1])
            ha = z[a0] + t * (z[a1] - z[a0])
            hb = z[b0] + u * (z[b1] - z[b0])
            fa, fb = flags_by_piece[la][sa], flags_by_piece[lb][sb]
            ra = (_layer_eff(fa), fa[0], round(float(ha), 2), _is_link(pieces[la], sa))
            rb = (_layer_eff(fb), fb[0], round(float(hb), 2), _is_link(pieces[lb], sb))
            if ra >= rb:
                up, low, h_up, h_low, f_low = (a0, a1), (b0, b1), ha, hb, fb
            else:
                up, low, h_up, h_low, f_low = (b0, b1), (a0, a1), hb, ha, fa
            if sides is not None:
                sides.append((up, low))
            # eingetragene Durchfahrtshöhe der unteren Straße + Bauwerksdicke (maxheight an der Brücke selbst gilt für den
            # Verkehr auf ihr)
            mh = _maxheight(pieces[la], sa) if ra < rb else _maxheight(pieces[lb], sb)
            need = (mh + DECK_THICKNESS_M if mh is not None else clearance) + extra
            if mh is not None:
                mh_crossings.add(k)
            deficit = h_low + need - h_up
            hw_up = _highway(pieces[la if ra >= rb else lb], sa if ra >= rb else sb)
            hw_low = _highway(pieces[lb if ra >= rb else la], sb if ra >= rb else sa)
            # Tunnel oder untergeordnete Straße unter Autobahn: unten absenken, sonst oben anheben;
            # Gleis über einer Straße (nicht Autobahn): die Straße absenken, das Gleis bleibt
            lower = f_low[1] or (hw_up in MAJOR and hw_low not in MAJOR) \
                or (hw_up == RAIL and hw_low not in MAJOR and hw_low != RAIL)
            target = low if lower else up
            f_up, e_low = (fa, eoff[lb] + sb) if ra >= rb else (fb, eoff[la] + sa)
            if (f_up[0] or int(e_low) in underpass) and hw_low not in FOOT_WAYS or mh is None and hw_low in MAJOR_LOWER:
                # unter jeder Brücke: Durchfahrtshöhe (maxheight, sonst 4,5 m) über die ganze Überdeckung. Nicht für Fuß- und
                # Radwege: Dort fährt niemand durch, es bleibt bei der Höhe in der Mitte
                upk, lowk = ((la, sa, t), (lb, sb, u)) if ra >= rb else ((lb, sb, u), (la, sa, t))
                gap, iu, il = _worst_gap(pieces, offsets, canon, z, upk, lowk)
                d2 = (MIN_HEADROOM_M if mh is None else mh) + DECK_THICKNESS_M + GEOMETRY_RESERVE_M + extra - gap
                if d2 > deficit:
                    deficit = d2
                    lk, ik = (lowk[0], il) if lower else (upk[0], iu)
                    target = (int(canon[offsets[lk] + ik]), int(canon[offsets[lk] + ik + 1]))
            if deficit <= 1e-6:
                continue
            out.append((target, deficit, lower))
        return out

    for iterations in range(1, max_iterations + 1):
        z = heights()
        lift_seeds, sink_seeds = [], []
        # Stand zu Beginn des Durchgangs: mehrere Kreuzungen an denselben Punkten (Brücke über
        # beide Richtungsfahrbahnen) heben auf das Maximum ihrer Fehlbeträge, nicht auf die Summe
        lift0, sink0 = lift.copy(), sink.copy()
        for target, deficit, lower in shortfalls(z, margin):
            values, before, seeds = (sink, sink0, sink_seeds) if lower else (lift, lift0, lift_seeds)
            for vid in target:
                new = min(before[vid] + deficit, max_offset)
                if new > values[vid] + 1e-6:
                    values[vid] = new
                    seeds.append(vid)
        if not lift_seeds and not sink_seeds:
            break
        raised += len(set(lift_seeds))
        sunk += len(set(sink_seeds))
        _propagate(lift, adj_ramp, lift_seeds, grade)
        _propagate(sink, adj_ramp, sink_seeds, grade)
    maxheight_used = len(mh_crossings)

    z = heights()
    # Autobahnen und Kraftfahrstraßen: keine Mulden. Das Geländemodell sinkt vor Brücken über ein
    # Tal oft ab; die Fahrbahn folgte (A 70 vor der Brücke über die St 2183: 1,5 m runter, auf der
    # Brücke 5 m hoch). Höhe je Stück höchstens auf die obere Hülle eines langen Mittels anheben.
    if dem is not None:
        for p, off in zip(pieces, offsets):
            n = len(p.dense.xy)
            if n < 3 or sum(_highway(p, j) in ("motorway", "trunk") for j in range(n - 1)) < 0.5 * (n - 1):
                continue
            idx = canon[off:off + n]
            zz = z[idx]
            sm = smooth_along(p.dense.s_game, zz, SAG_WINDOW_M)
            up = np.clip(sm - zz, 0.0, SAG_MAX_RAISE_M)
            if up.max() > 0.2:
                z[idx] = zz + up
                sag_filled += int((up > 0.2).sum())
    clearance_repaired = 0
    if dem is not None:
        # Brückenrampen und Gelände zusammen dürfen nicht steiler werden als erlaubt;
        # Bauwerke selbst bleiben, wie sie sind.
        fixed = np.zeros(total, bool)
        for e, f in enumerate(flags_l):
            if f[0] or f[1]:
                fixed[ea[e]] = fixed[eb[e]] = True
        # Unterführungen (kurze Tunnel) dürfen sinken, nicht steigen: Liegt eine Kreuzung gleich vor dem Portal, gehört es zu
        # ihrer waagrechten Fläche und zieht sie mit hinunter
        dug = np.zeros(total, bool)
        for e in underpass:
            dug[ea[e]] = dug[eb[e]] = True
        for e, f in enumerate(flags_l):
            if f[0] or f[1] and e not in underpass:
                dug[ea[e]] = dug[eb[e]] = False
        # Überlagerungsregel: Fahrbahnen, die sich in der Draufsicht überdecken, müssen
        # gleich hoch liegen – außer eine davon ist Brücke/Tunnel (oder wurde an einer
        # höhenfreien Kreuzung angehoben). Dafür kurze Hilfskanten zwischen den Punkten.
        movable = ~fixed & (lift < 0.1) & (sink < 0.1)
        ties = overlap_ties(pieces, offsets, canon, movable)
        twins = twin_ties(pieces, offsets, canon, movable)
        ties += twins
        # auch an Kreuzungen, die neben einer Brücke angehoben oder abgesenkt sind: up_only/down_only halten den Lichtraum
        # (ohne Fuß- und Radwege: an ihren Abzweigen steht kein Prefab)
        adj_road: dict[int, list[tuple[int, float]]] = {}
        for a, b, w, foot in zip(ea_l, eb_l, elen_l, foot_l):
            if not foot:
                adj_road.setdefault(a, []).append((b, w))
                adj_road.setdefault(b, []).append((a, w))
        ties += junction_plateaus(pieces, offsets, canon, adj_road, {v: len(n) for v, n in adj_road.items()}, ~fixed | dug, sloped=lane_ends)
        # alle Kanten samt Bindungen; eine Bindung bewegt die unwichtigere der beiden Straßen
        ta, tb = np.array([t[0] for t in ties], np.int64), np.array([t[1] for t in ties], np.int64)
        all_a, all_b = np.concatenate([ea, ta]), np.concatenate([eb, tb])
        all_len = np.concatenate([elen, np.array([t[2] for t in ties], float)])
        all_grade = np.array(egrade_l + [TIE_GRADE] * len(ties))
        ranks = (vrank, np.concatenate([erank, np.maximum(vrank[ta], vrank[tb])]))
        before = sum(1 for a, b, _ in ties if abs(z[a] - z[b]) > 0.3)
        # Bauwerke nur festhalten, wo die Hülle sie absenken würde (Lichtraum bleibt);
        # anheben darf sie sie, damit kurze Brücken nicht steiler sind als ihre Rampen.
        # Ebenso an Kreuzungen angehobene Strecken (nicht absenken) und abgesenkte (nicht
        # wieder anheben) – sonst glättete die Hülle den Lichtraum zum Teil wieder weg.
        up_only = fixed & ~dug | (lift > 0.05)
        down_only = ~up_only & (dug | (sink > 0.05))
        z = settle_grades(z, all_a, all_b, all_len * all_grade, ranks[1], vrank, up_only, down_only)
        clamp_grade(z, all_a, all_b, all_len, all_grade, iterations=800, ranks=ranks)
        overlap_stats = (len(ties), before, sum(1 for a, b, _ in ties if abs(z[a] - z[b]) > 0.3))
        # Hülle und Steigungsgrenze verschieben auch Punkte an Kreuzungen (eine abgesenkte
        # Straße unter einer Autobahnbrücke hob die Hülle bis 0,75 m wieder an): Lichtraum
        # nachprüfen und Fehlbetrag an den Kreuzungspunkten ausgleichen, während die
        # Steigungsgrenze den Rest der Straßen nachzieht. Kreuzungspunkte bewegen sich dabei
        # nur vom anderen Weg weg – die untere Straße nur nach unten, die obere nur nach oben.
        # (Ganz festgehalten blieben Kanten zwischen zwei Kreuzungspunkten zu steil: 6,95 %
        # unter der A 70.)
        sides: list = []
        shortfalls(z, 0.0, sides)
        rise = np.zeros(total, bool)
        fall = np.zeros(total, bool)
        for up, low in sides:
            rise[list(up)] = True
            fall[list(low)] = True
        crit_only = rise.astype(np.int8) - fall.astype(np.int8)
        crit_fixed = rise & fall
        for _ in range(12):
            fix = np.zeros(total)
            for target, deficit, lower in shortfalls(z, 0.0):
                for vid in target:
                    d = -deficit if lower else deficit
                    if abs(d) > abs(fix[vid]):
                        fix[vid] = d
            if not fix.any():
                break
            clearance_repaired += int(np.count_nonzero(fix))
            z = z + fix
            clamp_grade(z, all_a, all_b, all_len, all_grade, iterations=800, fixed=crit_fixed, only=crit_only, ranks=ranks)
    else:
        overlap_stats = (0, 0, 0)
    for p, off in zip(pieces, offsets):
        p.dense.z = z[canon[off:off + len(p.dense.xy)]]

    return {
        "dem": dem.path if dem else None,
        "dem_missing_samples": dem.missing if dem else 0,
        "bridges": len(bridges),
        "bridges_ignored_short": len(bridges_all) - len(bridges),
        "bridges_over_network": blanket_skipped,
        "tunnels": len(tunnels),
        "structures_not_interpolated": sum(1 for st in bridges + tunnels
                                           if st.operator is None and len(st.interior)),
        "crossings_dense": len(crossings),
        "crossing_raised_points": raised,
        "crossing_maxheight_used": maxheight_used,
        "crossing_sunk_points": sunk,
        "crossing_repaired_points": clearance_repaired,
        "crossing_iterations": iterations,
        "sag_filled_points": sag_filled,
        "overlap_ties": overlap_stats[0],
        "twin_ties": len(twins) if dem is not None else 0,
        "overlap_steps_before": overlap_stats[1],
        "overlap_steps_after": overlap_stats[2],
        "max_lift_m": float(lift.max()) if total else 0.0,
        "max_sink_m": float(sink.max()) if total else 0.0,
    }


def _layer_eff(flags: tuple[bool, bool, int]) -> int:
    bridge, tunnel, layer = flags
    if layer != 0:
        return layer
    return 1 if bridge else (-1 if tunnel else 0)


def _is_link(piece: Piece, seg: int) -> bool:
    part = piece.chain.parts[piece.dense.seg_part[seg]]
    return part.edge.highway.endswith("_link")


def _segment_flags(p: Piece) -> list[tuple[bool, bool, int]]:
    cache = {}
    out = []
    for part_idx in p.dense.seg_part:
        if part_idx not in cache:
            tags = p.chain.parts[part_idx].edge.way.tags
            cache[part_idx] = (is_bridge(tags), is_tunnel(tags), parse_layer(tags))
        out.append(cache[part_idx])
    return out
