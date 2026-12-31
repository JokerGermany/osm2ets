# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßen aus OSM: ``roads[]`` mit ``osm`` (Weg-IDs), ``highway``, ``ref``, ``lanes``, ``line`` (Mitte der
durchgehenden Spuren in Fahrtrichtung, gleichmäßig etwa alle 5 m [x, y, z] in Spielkoordinaten), ``bridges`` (Abschnitte
[von, bis] in Metern entlang ``line``), ``crossings`` (was darunter hindurchführt, siehe bridges.py) und ``points`` (die OSM-Punkte [x, z], zur Kontrolle).

``line`` ist die glatte Kurve durch die OSM-Punkte: Ihre Krümmung ändert sich so gleichmäßig wie möglich, dabei weicht
sie nur wenige Dezimeter ab (``max_offset_m`` im Bericht). Eine Kurve genau durch jeden Punkt schlingerte, weil die
Punkte quer zur Straße nur auf Dezimeter genau sind.

Eine Regel für alle Richtungsfahrbahnen: Wege, die ohne Abzweig derselben Klasse aneinander anschließen, sind eine
Straße. ``lanes`` zählt die durchgehenden Spuren, auf deren Mitte die OSM-Linie liegt. Neben Ein- und
Ausfädelspuren steht diese Lage in ``placement=*``: ``right_of:n`` = Mitte von 2·n Spuren, ``middle_of:n`` = Mitte
von 2·n − 1 Spuren. Die zusätzlichen Spuren gehören zu den Kreuzungen (noch nicht gebaut).
"""
from __future__ import annotations

import logging
import re

import numpy as np
import osmium

from .bridges import add_crossings

log = logging.getLogger(__name__)

STEP = 5.0               # Abstand der Punkte auf der Linie (Spielmeter)
# Glättung: Wellen, die kürzer sind, werden mindestens halbiert (Echtmeter)
WAVE_LINE = 100.0
WAVE_HEIGHT = 150.0
BRIDGE_REACH = 10.0      # so weit neben einer Brücke zählt das Gelände nicht als Fahrbahnhöhe (Widerlager; Echtmeter)
MAP_EDGE = 40.0          # am Kartenrand endet das Gelände vorher (Spielmeter)
_PLACEMENT = re.compile(r"^(right_of|left_of|middle_of):(\d+)$")


def through_lanes(lanes, placement) -> int:
    """Durchgehende Spuren, auf deren Mitte die OSM-Linie liegt (ohne Angabe 2)."""
    m = _PLACEMENT.match(placement or "")
    if m:
        k = int(m.group(2))
        n = {"right_of": 2 * k, "middle_of": 2 * k - 1, "left_of": 2 * k - 2}[m.group(1)]
        if n >= 1:
            return n
    return int(lanes) if str(lanes or "").isdigit() and int(lanes) > 0 else 2


class _Reader(osmium.SimpleHandler):
    def __init__(self, classes):
        super().__init__()
        self.classes = classes
        self.ways = []

    def way(self, w):
        t = w.tags
        hw = t.get("highway")
        if hw not in self.classes or len(w.nodes) < 2 or t.get("area") == "yes":
            return
        try:
            pts = [(n.lon, n.lat) for n in w.nodes]
        except osmium.InvalidLocationError:
            return
        refs = [n.ref for n in w.nodes]
        if t.get("oneway") == "-1":
            pts.reverse()
            refs.reverse()
        self.ways.append({"id": w.id, "highway": hw, "ref": t.get("ref"), "refs": refs, "ll": pts,
                          "lanes": through_lanes(t.get("lanes"), t.get("placement")),
                          "bridge": t.get("bridge") not in (None, "no")})


def _chains(ways: list) -> list:
    """Wege zu durchgehenden Straßen verbinden: Ende = Anfang, dort kein anderer Weg, gleiche Klasse, Nummer und Spurzahl."""
    first, last = {}, {}
    for w in ways:
        first.setdefault(w["refs"][0], []).append(w)
        last.setdefault(w["refs"][-1], []).append(w)

    def follower(w):
        out, into = first.get(w["refs"][-1], []), last[w["refs"][-1]]
        same = len(out) == 1 and len(into) == 1 and out[0] is not w and \
            all(out[0][k] == w[k] for k in ("highway", "ref", "lanes"))
        return out[0] if same else None

    after = {w["id"]: follower(w) for w in ways}
    led = {f["id"] for f in after.values() if f}
    done, res = set(), []
    # erst die Anfänge, dann Ringe
    for w in sorted(ways, key=lambda w: (w["id"] in led, w["id"])):
        chain = []
        while w and w["id"] not in done:
            done.add(w["id"])
            chain.append(w)
            w = after[w["id"]]
        if chain:
            res.append(chain)
    return res


def _damping(step: float, wave: float, order: int) -> float:
    """Gewicht der Differenzen ``order``-ter Ordnung, das Wellen der Länge ``wave`` halbiert."""
    return float((2 * np.sin(np.pi * min(step / wave, 0.5))) ** (-2 * order))


def _smooth(at: np.ndarray, weight: np.ndarray, values: np.ndarray, n: int, damping: float, order: int) -> np.ndarray:
    """Werte an den Stellen 0…n−1 (kleinste Quadrate), die ``values`` an den Stellen ``at`` (auch dazwischen) treffen,
    mit möglichst kleinen Differenzen ``order``-ter Ordnung."""
    from scipy import sparse
    from scipy.sparse.linalg import spsolve
    i = np.minimum(at.astype(int), n - 2)
    u = at - i
    k = np.arange(len(at))
    a = sparse.csr_matrix((np.r_[1 - u, u], (np.r_[k, k], np.r_[i, i + 1])), shape=(len(at), n))
    d = sparse.identity(n, format="csr")
    for _ in range(order):
        d = d[1:] - d[:-1]
    w = sparse.diags(weight)
    m = (a.T @ w @ a + damping * d.T @ d).tocsc()
    return np.column_stack([spsolve(m, a.T @ (weight * v)) for v in values.T])


def smooth_line(p: np.ndarray, wave: float) -> tuple[np.ndarray, np.ndarray]:
    """Glatte Kurve durch die Punkte p, gleichmäßig alle ~STEP. Rückgabe: Kurve, Lage der Punkte p darauf (Nummern)."""
    s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(p, axis=0).T))])
    n = max(2, int(round(s[-1] / STEP)) + 1)
    at = s / s[-1] * (n - 1)
    if len(p) < 3 or n < 5:
        return np.column_stack([np.interp(np.arange(n), at, p[:, k]) for k in (0, 1)]), at
    w = np.ones(len(p))
    w[[0, -1]] = 1e4                    # Anfang und Ende fest
    # Abstände vom Schwerpunkt, damit die Zahlen klein bleiben
    c = p.mean(axis=0)
    return _smooth(at, w, p - c, n, _damping(s[-1] / (n - 1), wave, 3), 3) + c, at


def smooth_heights(h: np.ndarray, known: np.ndarray, wave: float) -> np.ndarray:
    """Glattes Längsprofil. Wo keine Höhe bekannt ist (Brücken), führt es die Neigung beider Seiten weiter."""
    n = len(h)
    if n < 4 or known.sum() < 2:
        return np.full(n, h[known].mean() if known.any() else 0.0)
    k = np.flatnonzero(known)
    return _smooth(k.astype(float), np.ones(len(k)), h[k, None], n, _damping(STEP, wave, 2), 2)[:, 0]


def _clip(p: np.ndarray, bridge: np.ndarray, bounds) -> list:
    """Teile der Linie im Kartengebiet (ohne Rand): (Punkte, Brücke je Abschnitt)."""
    x0, z0, x1, z1 = bounds
    lo, hi = np.array([x0, z0]) + MAP_EDGE, np.array([x1, z1]) - MAP_EDGE
    res, pts, seg = [], [], []
    for a, b, br in zip(p[:-1], p[1:], bridge):
        t0, t1, d = 0.0, 1.0, b - a
        for k in (0, 1):
            if abs(d[k]) < 1e-9:
                if not lo[k] <= a[k] <= hi[k]:
                    t1 = -1.0
                continue
            u, v = sorted(((lo[k] - a[k]) / d[k], (hi[k] - a[k]) / d[k]))
            t0, t1 = max(t0, u), min(t1, v)
        if t0 < t1:
            if not pts:
                pts.append(a + t0 * d)
            pts.append(a + t1 * d)
            seg.append(br)
        if (t0 >= t1 or t1 < 1.0) and pts:
            res.append((np.array(pts), np.array(seg)))
            pts, seg = [], []
    if pts:
        res.append((np.array(pts), np.array(seg)))
    return res


def _grid_heights(grid: dict, p: np.ndarray) -> np.ndarray:
    g = np.asarray(grid["heights"]).reshape(grid["nz"], grid["nx"])
    fx = np.clip((p[:, 0] - grid["origin"][0]) / grid["cell"], 0, grid["nx"] - 1.001)
    fz = np.clip((p[:, 1] - grid["origin"][1]) / grid["cell"], 0, grid["nz"] - 1.001)
    i, j = fx.astype(int), fz.astype(int)
    u, v = fx - i, fz - j
    return (g[j, i] * (1 - u) + g[j, i + 1] * u) * (1 - v) + (g[j + 1, i] * (1 - u) + g[j + 1, i + 1] * u) * v


def road_heights(q: np.ndarray, bridges: list, dem, grid: dict, profile) -> np.ndarray:
    """Fahrbahnhöhen an den Punkten der Linie. Geländemodelle direkt unter ihr (das Raster der Karte verwischt Dämme und
    Einschnitte), Oberflächenmodelle über das gefilterte Raster."""
    if dem is None:
        return np.zeros(len(q))
    h = _grid_heights(grid, q)
    if hasattr(dem, "sample_with_kind"):
        fine, dtm = dem.sample_with_kind(np.column_stack([q[:, 0], -q[:, 1]]) * profile.scale_h)
        h = np.where(dtm > 0, dtm * fine / profile.scale_v + (1 - dtm) * h, h)
    known = np.isfinite(h)
    s = _length(q)
    reach = BRIDGE_REACH / profile.scale_h
    for a, b in bridges:
        known &= (s < a - reach) | (s > b + reach)
    return smooth_heights(h, known, WAVE_HEIGHT / profile.scale_h)


def _length(q: np.ndarray) -> np.ndarray:
    return np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(q, axis=0).T))])


def _runs(mask: np.ndarray) -> list:
    """Zusammenhängende Abschnitte [von, bis] (Punktnummern) der wahren Werte."""
    e = np.flatnonzero(np.diff(np.concatenate([[0], mask.astype(int), [0]])))
    return [[int(a), int(b)] for a, b in zip(e[::2], e[1::2])]


def road_entries(input_path: str, profile, projector, bounds, dem=None, grid=None) -> tuple[list, dict]:
    cfg = getattr(profile, "roads", None) or {}
    stats = {"ways": 0, "roads": 0, "km": {}, "bridges": 0, "crossings": 0, "max_offset_m": 0.0}
    if not cfg.get("enabled"):
        return [], stats
    rd = _Reader(set(cfg["classes"]))
    rd.apply_file(input_path, locations=True)
    stats["ways"] = len(rd.ways)
    out = []
    for chain in _chains(rd.ways):
        ll = np.array([q for k, w in enumerate(chain) for q in (w["ll"] if k == 0 else w["ll"][1:])], float)
        bridge = np.concatenate([np.full(len(w["ll"]) - 1, w["bridge"]) for w in chain])
        xy = projector.forward(ll[:, 0], ll[:, 1]) / profile.scale_h
        p = np.column_stack([xy[:, 0], -xy[:, 1]])
        keep = np.append(True, np.hypot(*np.diff(p, axis=0).T) > 0.05)     # doppelte Punkte
        p, bridge = p[keep], bridge[keep[1:]]
        if len(p) < 2:
            continue
        for q, br in _clip(p, bridge, bounds):
            line, at = smooth_line(q, WAVE_LINE / profile.scale_h)
            s = _length(line)
            on = np.interp(at, np.arange(len(line)), s)
            bridges = [[float(on[a]), float(on[b])] for a, b in _runs(br)]
            h = road_heights(line, bridges, dem, grid, profile)
            near = np.column_stack([np.interp(at, np.arange(len(line)), line[:, k]) for k in (0, 1)])
            stats["max_offset_m"] = round(max(stats["max_offset_m"], float(np.hypot(*(near - q).T).max()) * profile.scale_h), 2)
            w = chain[0]
            out.append({"osm": [c["id"] for c in chain], "highway": w["highway"], "ref": w["ref"], "lanes": w["lanes"],
                        "line": [[round(float(x), 3), round(float(y), 3), round(float(z), 3)] for (x, z), y in zip(line, h)],
                        "bridges": [[round(a, 2), round(b, 2)] for a, b in bridges],
                        "points": [[round(float(x), 2), round(float(z), 2)] for x, z in q]})
            km = float(np.hypot(*np.diff(q, axis=0).T).sum()) * profile.scale_h / 1000
            key = w["ref"] or w["highway"]
            stats["km"][key] = round(stats["km"].get(key, 0) + km, 2)
            stats["bridges"] += len(bridges)
    stats["roads"] = len(out)
    stats["crossings"] = add_crossings(input_path, out, profile, projector, (lambda p: _grid_heights(grid, p)) if grid else (lambda p: np.zeros(len(p))))
    log.info("Straßen: %d (%s)", len(out), ", ".join(f"{k} {v} km" for k, v in stats["km"].items()))
    return out, stats
