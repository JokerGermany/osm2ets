# SPDX-License-Identifier: GPL-3.0-or-later
"""Was unter den Brücken hindurchführt: ``crossings[]`` je Straße mit ``osm``, ``kind``, ``half`` (halbe Breite der Sohle, m)
und ``points`` ([x, y, z] entlang des unteren Wegs, y = so hoch darf das Gelände dort höchstens liegen).

Höhenmodelle schütten kurze Unterführungen zu. Eine Regel für alle: Unter der Brücke bleibt die lichte Höhe des unteren
Wegs frei (``maxheight=*``, sonst nach seiner Art), nach beiden Seiten steigt die Grenze mit ``GRADE`` an, bis sie das
Gelände erreicht. Liegt das Gelände ohnehin tiefer, ändert sich nichts. Gewässer senken nichts ab.
"""
from __future__ import annotations

import osmium
import numpy as np

STEP = 2.5
BODY = 1.7              # Unterkante des Überbaus unter der Fahrbahn (m)
GRADE = 0.08            # Neigung der Rampen des unteren Wegs
EMBANKMENT = 14.0       # so weit neben der Brücke reicht der Damm der Straße
MAX_LENGTH = 150.0      # höchstens je Seite
# lichte Höhe und halbe Breite der Sohle (Fahrbahn und Seitenstreifen), Meter; sonst wie tertiary
CLEAR = {"railway": 5.7, "path": 3.0, "footway": 3.0, "cycleway": 3.0, "pedestrian": 3.0, "bridleway": 3.0, "steps": 3.0}
HALF = {"railway": 4.0, "motorway_link": 6.0, "trunk": 6.0, "primary": 5.5, "secondary": 5.5, "service": 3.5, "track": 3.0, "motorway": 9.0,
        "path": 2.0, "footway": 2.0, "cycleway": 2.0, "pedestrian": 2.0, "bridleway": 2.0, "steps": 2.0, "waterway": 3.0}


def clearance(kind: str, maxheight) -> float:
    """Lichte Höhe über einem Weg dieser Art (m)."""
    return _height(maxheight) or CLEAR.get(kind, 4.5)


class _Lower(osmium.SimpleHandler):
    def __init__(self):
        super().__init__()
        self.ways = []

    def way(self, w):
        t = w.tags
        hw, rw, ww = t.get("highway"), t.get("railway"), t.get("waterway")
        if hw and hw not in ("proposed", "construction", "platform", "rest_area", "services"):
            kind = hw
        elif rw in ("rail", "light_rail", "narrow_gauge", "tram", "disused", "preserved"):
            kind = "railway"
        elif ww in ("river", "stream", "canal", "ditch", "drain"):
            kind = "waterway"
        else:
            return
        if len(w.nodes) < 2 or t.get("area") == "yes":
            return
        try:
            ll = [(n.lon, n.lat) for n in w.nodes]
        except osmium.InvalidLocationError:
            return
        layer = t.get("layer", "")
        self.ways.append({"id": w.id, "kind": kind, "refs": [n.ref for n in w.nodes], "ll": ll,
                          "over": t.get("bridge") not in (None, "no") or (layer.isdigit() and int(layer) > 0),
                          "clear": clearance(kind, t.get("maxheight"))})


def _height(value) -> float | None:
    try:
        h = float((value or "").replace(",", ".").removesuffix("m").strip())
    except ValueError:
        return None
    return h if 1.5 <= h <= 10 else None


def hits(p: np.ndarray, q: np.ndarray) -> list:
    """Schnitte der Linien p und q: (Nummer des Abschnitts von q samt Anteil)."""
    a, d = p[:-1, None], np.diff(p, axis=0)[:, None]
    b, e = q[None, :-1], np.diff(q, axis=0)[None]
    det = d[..., 0] * e[..., 1] - d[..., 1] * e[..., 0]
    with np.errstate(divide="ignore", invalid="ignore"):
        u = ((b - a)[..., 0] * e[..., 1] - (b - a)[..., 1] * e[..., 0]) / det
        v = ((b - a)[..., 0] * d[..., 1] - (b - a)[..., 1] * d[..., 0]) / det
    ok = (u >= 0) & (u < 1) & (v >= 0) & (v < 1)
    return [float(k + v[i, k]) for i, k in zip(*np.nonzero(ok))]


def _trace(way: dict, at: float, forward: bool, ends: dict) -> np.ndarray:
    """Punkte vom Schnitt aus in einer Richtung, über Wegenden hinweg in den geradesten Anschluss gleicher Art."""
    p = way["p"]
    k = int(at)
    x = p[k] + (at - k) * (p[k + 1] - p[k])
    out = [x, *(p[k + 1:] if forward else p[k::-1])]
    node, seen = way["refs"][-1 if forward else 0], {way["id"]}
    while np.hypot(*np.diff(out, axis=0).T).sum() < MAX_LENGTH:
        d = out[-1] - out[-2]
        best, turn = None, 0.5
        for w, q, end in ends.get(node, []):
            if w["id"] in seen or (w["kind"] == "railway") != (way["kind"] == "railway"):
                continue
            e = q[1] - q[0]
            c = float(d @ e / max(np.hypot(*d) * np.hypot(*e), 1e-9))
            if c > turn:
                best, turn = (w, q, end), c
        if not best:
            break
        w, q, node = best
        seen.add(w["id"])
        out += list(q[1:])
    return np.array(out)


def add_crossings(input_path: str, roads: list, profile, projector, ground) -> int:
    """Ergänzt ``crossings`` an allen Straßen mit Brücken; ``ground``: Geländehöhen an Punkten (x, z)."""
    for r in roads:
        r["crossings"] = []
    if not any(r["bridges"] for r in roads):
        return 0
    s = profile.scale_h
    rd = _Lower()
    rd.apply_file(input_path, locations=True)
    ends: dict = {}
    for w in rd.ways:
        ll = np.array(w["ll"], float)
        xy = projector.forward(ll[:, 0], ll[:, 1]) / s
        w["p"] = np.column_stack([xy[:, 0], -xy[:, 1]])
        ends.setdefault(w["refs"][0], []).append((w, w["p"], w["refs"][-1]))
        ends.setdefault(w["refs"][-1], []).append((w, w["p"][::-1], w["refs"][0]))
    count = 0
    built = {i: b for b in roads for i in b["osm"]}
    lines = {id(b): np.array(b["line"]) for b in roads}
    for r in roads:
        own = set(r["osm"])
        half_deck = r["half"] + 1.5
        line = np.array(r["line"])
        q, y = line[:, [0, 2]], line[:, 1]
        at = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(q, axis=0).T))])
        for a, b in r["bridges"]:
            t = np.linspace(a, b, max(2, int((b - a) / STEP) + 1))
            deck, dy = np.column_stack([np.interp(t, at, q[:, k]) for k in (0, 1)]), np.interp(t, at, y)
            lo, hi = deck.min(axis=0), deck.max(axis=0)
            for w in rd.ways:
                if w["over"] or w["id"] in own or (w["p"].max(axis=0) < lo).any() or (w["p"].min(axis=0) > hi).any():
                    continue
                for hit in hits(deck, w["p"]):
                    r["crossings"].append(_crossing(w, hit, ends, deck, dy, q, half_deck, ground, s, profile.scale_v))
                    if w["id"] in built:           # gebaute Straße: ihre Fahrbahn bestimmt die Höhe
                        same = [b for b in roads if w["id"] in b["osm"]]
                        _follow(r["crossings"][-1], [(b, lines[id(b)]) for b in same])
                    count += 1
    return count


def _crossing(w, hit, ends, deck, dy, q, half_deck, ground, s, sv) -> dict:
    sides = []
    for forward in (False, True):
        p = _trace(w, hit, forward, ends)
        d = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(p, axis=0).T))])
        t = np.arange(0.0, min(d[-1], MAX_LENGTH / s) + 1e-6, STEP)
        p = np.column_stack([np.interp(t, d, p[:, k]) for k in (0, 1)])
        far = np.sqrt(((p[:, None] - q[None]) ** 2).sum(axis=2).min(axis=1))
        below = far <= half_deck
        s0 = t[len(t) - 1 - np.argmax(below[::-1])] if below.any() else 0.0
        # niedrigste Stelle der Fahrbahn über dem unteren Weg, bis an die Brückenränder
        over = np.unique(((deck[:, None] - p[None, below]) ** 2).sum(axis=2).argmin(axis=0))
        level = float(dy[over].min() if len(over) else dy.min()) - (BODY + w["clear"]) / sv
        y = level + GRADE * np.maximum(0.0, t - s0) * s / sv
        done = np.flatnonzero((far > half_deck + EMBANKMENT / s) & (y >= ground(p)))
        n = int(done[0]) + 1 if len(done) else len(p)
        sides.append(np.column_stack([p[:n, 0], y[:n], p[:n, 1]]))
    pts = np.vstack([sides[0][:0:-1], sides[1]])
    low = w["kind"] != "waterway"
    return {"osm": f"w{w['id']}", "kind": w["kind"], "half": round(HALF.get(w["kind"], 4.5) / s, 2), "lowers": low,
            "points": [[round(float(v), 2) for v in p] for p in pts]}


def _follow(crossing: dict, roads: list) -> None:
    """Höhen eines unteren Wegs, der selbst gebaut ist: von seiner Fahrbahn."""
    pts = np.array(crossing["points"])
    best = np.full(len(pts), np.inf)
    for road, line in roads:
        d = ((pts[:, None, [0, 2]] - line[None][:, :, [0, 2]]) ** 2).sum(axis=2)
        k = d.argmin(axis=1)
        near = d[np.arange(len(pts)), k]
        closer = (near < best) & (near < 25)
        pts[closer] = line[k[closer]]
        best = np.where(closer, near, best)
        crossing["half"] = round(road["half"] + 0.5, 2)
    crossing["points"] = [[round(float(v), 2) for v in p] for p in pts[np.append(True, np.hypot(*np.diff(pts[:, [0, 2]], axis=0).T) > 0.05)]]
