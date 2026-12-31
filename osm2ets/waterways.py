# SPDX-License-Identifier: GPL-3.0-or-later
"""Wasserläufe aus OSM (Linien): ``waterways[]`` mit ``osm`` (Text), ``kind``, ``name``, ``width`` (Spielmeter) und
``points`` (Spielkoordinaten [x, z] in Wegrichtung).

Arten (``kind`` = waterway=*): river, canal, tidal_channel, stream, ditch, drain (Profil ``water.waterways.kinds``
schränkt ein). Breite aus ``width=*`` (Meter, 0,2–300), sonst je Art aus dem Profil (``water.waterways.width``).
Weggelassen: unterirdisch (``tunnel=*`` außer no, ``location=underground``), Druckrohrleitungen
(``usage=penstock``), ``waterway=derelict_canal`` (aufgegebener Kanal, meist trocken) und Abschnitte in einer
Wasserfläche (die zeichnet die Fläche). Die Wegrichtung dient nicht als Fließrichtung: in den Testdaten waren
ganze Bäche gegen das Gefälle gezeichnet; den Wasserspiegel bestimmt der Writer aus dem Gelände.
"""
from __future__ import annotations

import logging
import re

import numpy as np
import osmium

from .forests import _in_ring, _simplify
from .geometry import touches

log = logging.getLogger(__name__)

KINDS = ("river", "canal", "tidal_channel", "stream", "ditch", "drain")
_WIDTH = re.compile(r"^\s*(\d+(?:[.,]\d+)?)\s*(m)?\s*$")


def parse_width(raw) -> float | None:
    """Breite in m aus width=* (Zahl, optional „m“); unplausible Werte → None."""
    if raw is None:
        return None
    m = _WIDTH.match(str(raw))
    if not m:
        return None
    w = float(m.group(1).replace(",", "."))
    return w if 0.2 <= w <= 300 else None


def hidden(t) -> bool:
    """Unterirdisch oder geschlossen: nicht zeichnen."""
    tun = t.get("tunnel")
    return (tun is not None and tun != "no") or t.get("location") == "underground" or t.get("usage") == "penstock"


class _Reader(osmium.SimpleHandler):
    def __init__(self, kinds):
        super().__init__()
        self.kinds = kinds
        self.ways = []

    def way(self, w):
        kind = w.tags.get("waterway")
        if kind not in self.kinds or len(w.nodes) < 2:
            return
        try:
            pts = [(n.lon, n.lat) for n in w.nodes]
        except osmium.InvalidLocationError:
            return
        t = w.tags
        self.ways.append((w.id, kind, t.get("name"), parse_width(t.get("width") or t.get("est_width")),
                          hidden(t), pts))


def _split_outside(pts: np.ndarray, rings: list, step: float = 2.0) -> list:
    """Teile der Linie außerhalb der Wasserflächen. Nahe einer Fläche wird die Linie dafür alle ``step`` Einheiten
    abgetastet (die Knoten eines Bachs liegen oft weit vor und hinter einem Teich)."""
    if not rings:
        return [pts]
    lo, hi = pts.min(axis=0), pts.max(axis=0)
    near = [r for r in rings if not (r[1][0] < lo[0] or r[0][0] > hi[0] or r[1][1] < lo[1] or r[0][1] > hi[1])]
    if not near:
        return [pts]

    def inside(x, z):
        return any(_in_ring(r[2], x, z) for r in near if r[0][0] <= x <= r[1][0] and r[0][1] <= z <= r[1][1])

    dense = [pts[0]]
    for a, b in zip(pts[:-1], pts[1:]):
        n = max(1, int(np.ceil(np.hypot(*(b - a)) / step)))
        dense.extend(a + (b - a) * (k / n) for k in range(1, n + 1))
    parts, cur = [], []
    for q in dense:
        if inside(*q):
            if len(cur) >= 2:
                parts.append(np.array(cur))
            cur = []
        else:
            cur.append(q)
    if len(cur) >= 2:
        parts.append(np.array(cur))
    if len(parts) == 1 and len(parts[0]) == len(dense):
        return [pts]                                     # ganz außerhalb: Knoten wie gelesen
    return parts


def waterway_entries(input_path: str, profile, projector, water_areas=None, bounds=None) -> tuple[list, dict]:
    cfg = (getattr(profile, "water", None) or {}).get("waterways") or {}
    stats = {"read": 0, "kept": 0, "hidden": 0, "km": {}, "in_areas": 0}
    if not (getattr(profile, "water", None) or {}).get("enabled") or not cfg.get("enabled"):
        return [], stats
    kinds = cfg.get("kinds")
    rd = _Reader(KINDS if kinds is None else tuple(k for k in kinds if k in KINDS))
    try:
        rd.apply_file(input_path, locations=True)
    except RuntimeError as e:
        log.warning("Wasserläufe: %s – OSM-Datei nicht nach IDs sortiert (osmium sort), keine Wasserläufe", e)
        return [], stats
    scale = profile.scale_h
    tol = float(cfg.get("simplify_m", 0.5)) / scale
    widths = cfg.get("width") or {}
    rings = []
    for a in water_areas or []:
        r = np.array(a["outer"], float)
        if len(r) >= 3:
            rings.append((r.min(axis=0), r.max(axis=0), r))
    out = []
    stats["read"] = len(rd.ways)
    for oid, kind, name, width, hid, ll in rd.ways:
        arr = np.array(ll, float)
        xy = projector.forward(arr[:, 0], arr[:, 1]) / scale
        g = np.column_stack([xy[:, 0], -xy[:, 1]])
        if not touches(g, bounds):
            continue
        if hid:
            stats["hidden"] += 1
            km = float(np.sum(np.hypot(*np.diff(g, axis=0).T))) * scale / 1000
            stats["km"]["hidden"] = round(stats["km"].get("hidden", 0) + km, 2)
            continue
        w = width if width is not None else float(widths.get(kind, 2.0))
        parts = _split_outside(g, rings)
        if len(parts) != 1 or len(parts[0]) != len(g):
            stats["in_areas"] += 1
        for k, p in enumerate(parts):
            p = _simplify(p, tol) if len(p) > 2 else p
            out.append({"osm": str(oid) if len(parts) == 1 else f"{oid}/{k}", "kind": kind, "name": name,
                        "width": round(w / scale, 2),
                        "points": [[round(float(x), 2), round(float(z), 2)] for x, z in p]})
            km = float(np.sum(np.hypot(*np.diff(p, axis=0).T))) * scale / 1000
            stats["km"][kind] = round(stats["km"].get(kind, 0) + km, 2)
    stats["kept"] = len(out)
    log.info("Wasserläufe: %d Linien (%s)", len(out), ", ".join(f"{k} {v} km" for k, v in stats["km"].items()))
    return out, stats
