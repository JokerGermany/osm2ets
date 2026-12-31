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

Dazu kommen die Straßen und Wege, die unter diesen Brücken hindurchführen (``below_bridges``), in ganzer Länge, bei kurzen auch die, auf die sie führen. Sie haben eine
gemeinsame Fahrbahn für beide Richtungen; Abbiegespuren gehören zu den Kreuzungen. Wo sie auf eine wichtigere gebaute Straße
treffen, enden sie vor deren Rand. In der Höhe richten sie sich nach ihr, wenn sie darunter oder darüber kreuzen.
"""
from __future__ import annotations

import logging
import re

import numpy as np
import osmium

from .bridges import BODY, GRADE, add_crossings, clearance, hits

log = logging.getLogger(__name__)

STEP = 5.0               # Abstand der Punkte auf der Linie (Spielmeter)
DIVIDED = ("motorway",)  # Klassen mit einer Linie je Richtungsfahrbahn
# die übrigen nach Rang
ORDER = ["primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "service", "track"]
CLASSIFIED = ("primary", "secondary", "tertiary")
# Glättung von Lage und Höhe: Wellen, die kürzer sind, werden mindestens halbiert (Echtmeter)
WAVES = {"motorway": (100.0, 150.0), "primary": (40.0, 100.0), "secondary": (40.0, 100.0), "tertiary": (40.0, 80.0), "else": (15.0, 50.0)}
UNPAVED = ("track",)     # ohne Angabe unbefestigt
SHORT = 200.0            # kürzere Straßen ziehen die nach, auf die sie führen (Echtmeter)
MIN_ROAD = 15.0          # kürzere Reste zwischen zwei Kreuzungen entfallen (Spielmeter)
ZONE = 3.0               # so weit neben der anderen Fahrbahn gilt die volle lichte Höhe (Spielmeter)
EMBANKMENT_SIDE = 12.0   # so weit neben ihr zeigt das Geländemodell ihren Damm (Echtmeter)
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


def half_width(highway: str, lanes: int, paved: bool) -> float:
    """Halbe Breite der Straßenvorlage samt Bankett (m), wie der Writer sie baut."""
    if highway in DIVIDED:
        return 9.0 if lanes <= 2 else 11.2
    return 6.25 if highway in CLASSIFIED else 3.25


class _Reader(osmium.SimpleHandler):
    def __init__(self, classes):
        super().__init__()
        self.classes = classes
        self.ways = []

    def way(self, w):
        t = w.tags
        hw = t.get("highway")
        if hw not in self.classes or len(w.nodes) < 2 or t.get("area") == "yes" or t.get("junction") in ("roundabout", "circular") \
                or (hw not in DIVIDED and t.get("tunnel") not in (None, "no")):
            return
        surface = t.get("surface")
        paved = surface.split(":")[0] in ("asphalt", "paved", "concrete", "sett", "paving_stones", "cobblestone", "chipseal") if surface \
            else hw not in UNPAVED or t.get("tracktype") == "grade1"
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
                          "bridge": t.get("bridge") not in (None, "no"), "paved": paved, "maxheight": t.get("maxheight")})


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


def smooth_heights(h: np.ndarray, known: np.ndarray, wave: float, weight=None) -> np.ndarray:
    """Glattes Längsprofil (``weight``: Gewichte der Punkte). Wo keine Höhe bekannt ist (Brücken), führt es die Neigung beider Seiten weiter."""
    n = len(h)
    if n < 4 or known.sum() < 2:
        return np.full(n, h[known].mean() if known.any() else 0.0)
    k = np.flatnonzero(known)
    return _smooth(k.astype(float), np.ones(len(k)) if weight is None else weight[k], h[k, None], n, _damping(STEP, wave, 2), 2)[:, 0]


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


def road_heights(q: np.ndarray, bridges: list, dem, grid: dict, profile, wave: float = 150.0, others: list = (),
                 ends: tuple = (None, None)) -> np.ndarray:
    """Fahrbahnhöhen an den Punkten der Linie. Geländemodelle direkt unter ihr (das Raster der Karte verwischt Dämme und
    Einschnitte), Oberflächenmodelle über das gefilterte Raster. ``wave``: Glättung (Echtmeter).

    ``others``: Kreuzungen mit schon gebauten Straßen in anderer Höhe: (Abstand der Punkte zu ihr, Halbmesser der Zone,
    Grenze, ob darunter). In der Zone gilt die Grenze, davor und dahinter eine Rampe mit ``GRADE``. Unter der anderen
    Straße zeigt das Geländemodell deren Damm, die Höhe dort folgt deshalb aus beiden Seiten.

    ``ends``: Höhen an Anfang und Ende, wo die Straße an eine gebaute stößt."""
    h = np.zeros(len(q)) if dem is None else _grid_heights(grid, q)
    if hasattr(dem, "sample_with_kind"):
        fine, dtm = dem.sample_with_kind(np.column_stack([q[:, 0], -q[:, 1]]) * profile.scale_h)
        h = np.where(dtm > 0, dtm * fine / profile.scale_v + (1 - dtm) * h, h)
    known = np.isfinite(h)
    s = _length(q)
    reach = BRIDGE_REACH / profile.scale_h
    for a, b in bridges:
        known &= (s < a - reach) | (s > b + reach)
    spanned = known.copy()
    for far, half, _, under in others:
        if under:
            known &= far > half + EMBANKMENT_SIDE / profile.scale_h
    if dem is None and not others:
        return h
    weight = np.ones(len(q))
    for k, y in zip((0, -1), ends):
        if y is not None:
            h[k], weight[k] = y, 100.0
        known[k] = spanned[k] or y is not None         # sonst liefe das Profil ins Leere (nicht am Kartenrand auf einer Brücke)
    wave /= profile.scale_h
    limits = [[s[far <= half], level, under, None] for far, half, level, under in others if (far <= half).any()]
    g = np.where(known, h, 0.0)
    if known.sum() > 1:
        g = smooth_heights(np.where(known, h, 0.0), known, wave, weight)
    # Grenzen einhalten: Die Glättung rundet die Knicke der Rampen aus, deshalb entsprechend tiefer bzw. höher ansetzen
    y = g
    for _ in range(8):
        worst = 0.0
        for zone in limits:
            inside = (s >= zone[0][0]) & (s <= zone[0][-1])
            over = float((y[inside] - zone[1]).max() if zone[2] else (zone[1] - y[inside]).max())
            if over > 0.01:
                zone[3] = 0.0 if zone[3] is None else zone[3] + over
                worst = max(worst, over)
        if worst <= 0.01:
            break
        y = np.where(known, h, g) if len(q) < 4 else g.copy()
        for at, level, under, more in limits:
            if more is None:
                continue
            ramp = GRADE * profile.scale_h / profile.scale_v * np.maximum(0.0, np.maximum(at[0] - s, s - at[-1]))
            y = np.minimum(y, level - more + ramp) if under else np.maximum(y, level + more - ramp)
        y = smooth_heights(y, np.ones(len(y), bool), wave, weight)
    return y


def _length(q: np.ndarray) -> np.ndarray:
    return np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(q, axis=0).T))])


def _runs(mask: np.ndarray) -> list:
    """Zusammenhängende Abschnitte [von, bis] (Punktnummern) der wahren Werte."""
    e = np.flatnonzero(np.diff(np.concatenate([[0], mask.astype(int), [0]])))
    return [[int(a), int(b)] for a, b in zip(e[::2], e[1::2])]


def _joined(chain: list) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Punkte, Brücke je Abschnitt und OSM-Knoten einer Kette von Wegen."""
    p = np.vstack([w["p"] if k == 0 else w["p"][1:] for k, w in enumerate(chain)])
    refs = np.concatenate([w["refs"] if k == 0 else w["refs"][1:] for k, w in enumerate(chain)])
    bridge = np.concatenate([np.full(len(w["p"]) - 1, w["bridge"]) for w in chain])
    keep = np.append(True, np.hypot(*np.diff(p, axis=0).T) > 0.05)     # doppelte Punkte
    return p[keep], bridge[keep[1:]], refs[keep]


def _straight_chains(ways: list) -> list:
    """Wege ohne getrennte Richtungsfahrbahnen verbinden: An jedem Knoten setzt sich eine Straße im geradesten Weg gleicher
    Klasse und Nummer fort (höchstens 45° Knick), auch wenn dort andere abzweigen; treffen sich nur zwei, auch um die Ecke."""
    at: dict = {}
    for w in ways:
        for end in (0, 1):
            at.setdefault(w["refs"][-end], []).append((w, end))

    def out(w, end):            # Richtung vom Ende weg
        d = (w["p"][1] - w["p"][0]) if end == 0 else (w["p"][-2] - w["p"][-1])
        return d / max(np.hypot(*d), 1e-9)

    joint = {}
    for ends in at.values():
        pairs = sorted((float(out(*a) @ out(*b)), i, j) for i, a in enumerate(ends) for j, b in enumerate(ends)
                       if i < j and a[0] is not b[0] and a[0]["highway"] == b[0]["highway"] and a[0]["ref"] == b[0]["ref"])
        used = set()
        for c, i, j in pairs:
            alone = sum(e[0]["highway"] == ends[i][0]["highway"] for e in ends) == 2
            if c < (0.3 if alone else -0.7) and not used & {i, j}:
                used |= {i, j}
                (a, ea), (b, eb) = ends[i], ends[j]
                joint[a["id"], ea] = (b, eb)
                joint[b["id"], eb] = (a, ea)
    done, res = set(), []
    # erst Wege mit freiem Ende, dann Ringe
    for w in sorted(ways, key=lambda w: ((w["id"], 0) in joint and (w["id"], 1) in joint, w["id"])):
        if w["id"] in done:
            continue
        end, chain = 0 if (w["id"], 0) not in joint else 1, []
        while w["id"] not in done:
            done.add(w["id"])
            chain.append(w if end == 0 else {**w, "refs": w["refs"][::-1], "p": w["p"][::-1]})
            if (w["id"], 1 - end) not in joint:
                break
            w, end = joint[w["id"], 1 - end]
        res.append(chain)
    return res


def _pieces(p: np.ndarray, bridge: np.ndarray, refs: np.ndarray, half: float, nodes: dict) -> list:
    """Teile einer Straße zwischen den Kreuzungen mit wichtigeren: ``nodes`` = deren Knoten mit (Richtung, halbe Breite,
    Ende der Straße). Vor dem Rand der anderen Fahrbahn endet sie. Wo beide enden, geht die eine in die andere über."""
    s = _length(p)
    gaps = []
    for i, ref in enumerate(refs):
        if ref not in nodes:
            continue
        for d, other, end in nodes[ref]:
            if end and i in (0, len(refs) - 1):
                continue
            e = p[min(i + 1, len(p) - 1)] - p[max(i - 1, 0)]
            e = e / max(np.hypot(*e), 1e-9)
            sin = max(abs(d[0] * e[1] - d[1] * e[0]), 0.35)
            gap = (other + half * abs(float(d @ e))) / sin + 0.5
            gaps.append((s[i] - gap, s[i] + gap))
    res, start = [], 0.0
    for a, b in [*sorted(gaps), (s[-1], s[-1])]:
        if a - start >= MIN_ROAD:
            inner = (s > start + 0.05) & (s < a - 0.05)
            at = np.concatenate([[start], s[inner], [a]])
            q = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
            seg = np.clip(np.searchsorted(s, (at[1:] + at[:-1]) / 2) - 1, 0, len(bridge) - 1)
            res.append((q, bridge[seg]))
        start = max(start, b)
    return res


def _below(ways: list, chains: list) -> list:
    """Wege, die unter einer Brücke der ``chains`` hindurchführen."""
    decks = [w["p"] for c in chains for w in c if w["bridge"]]
    return [w for w in ways if not w["bridge"] and any(
        (w["p"].max(axis=0) >= d.min(axis=0)).all() and (w["p"].min(axis=0) <= d.max(axis=0)).all() and hits(d, w["p"]) for d in decks)]


def _apart(q: np.ndarray, line: np.ndarray) -> np.ndarray:
    """Abstand jedes Punkts zu den Punkten einer Linie."""
    from scipy.spatial import cKDTree
    return cKDTree(line).query(q)[0]


def _end_heights(line: np.ndarray, half: float, built: list) -> tuple:
    """Höhe der gebauten Straßen, an denen die Linie anfängt bzw. endet (sonst None)."""
    res = []
    for x in (line[0], line[-1]):
        best = None
        for r in built:
            if r["oneway"]:
                continue
            o = np.array(r["line"])
            d = np.hypot(*(o[:, [0, 2]] - x).T)
            k = int(d.argmin())
            if d[k] < 2.9 * (r["half"] + half) and (best is None or d[k] < best[0]):
                best = (d[k], float(o[k, 1]))
        res.append(best and best[1])
    return tuple(res)


def _maxheight(ways: list, x: np.ndarray) -> str | None:
    """``maxheight`` des OSM-Wegs, der an der Stelle x liegt."""
    def far(p):
        a, d = p[:-1], np.diff(p, axis=0)
        t = np.clip(((x - a) * d).sum(axis=1) / np.maximum((d ** 2).sum(axis=1), 1e-9), 0, 1)
        return float(np.hypot(*(a + t[:, None] * d - x).T).min())
    return min(ways, key=lambda w: far(w["p"]))["maxheight"]


def _separated(line: np.ndarray, bridges: list, road: dict, half: float, built: list, sv: float) -> list:
    """Kreuzungen der Linie mit schon gebauten Straßen in anderer Höhe, siehe :func:`road_heights`."""
    s, res = _length(line), []
    for r in built:
        o = np.array(r["line"])
        q, y = o[:, [0, 2]], o[:, 1]
        so = _length(q)
        for at in hits(line, q):                   # Stelle auf der anderen Straße
            u = float(np.interp(at, np.arange(len(so)), so))
            x = np.array([np.interp(u, so, q[:, k]) for k in (0, 1)])
            near = np.hypot(*(q - x).T) < 150
            far = _apart(line, q[near])
            v = float(s[np.argmin(np.hypot(*(line - x).T))])
            far = np.where(np.abs(s - v) < 200, far, np.inf)
            if any(a - 1 <= u <= b + 1 for a, b in r["bridges"]):      # die andere ist oben
                zone = r["half"] + max(half, ZONE) + 0.5
                level = float(y[near][_apart(q[near], line) < zone].min()) - (BODY + clearance(road["highway"], _maxheight(road["ways"], x))) / sv
                res.append((far, zone, level, True))
            elif any(a - 1 <= v <= b + 1 for a, b in bridges):
                zone = r["half"] + max(half, ZONE) + 0.5
                level = float(y[near][_apart(q[near], line) < zone].max()) + (BODY + clearance(r["highway"], _maxheight(r["ways"], x))) / sv
                res.append((far, zone, level, False))
    return res


def road_entries(input_path: str, profile, projector, bounds, dem=None, grid=None) -> tuple[list, dict]:
    cfg = getattr(profile, "roads", None) or {}
    stats = {"ways": 0, "roads": 0, "km": {}, "bridges": 0, "crossings": 0, "max_offset_m": {}}
    if not cfg.get("enabled"):
        return [], stats
    sh = profile.scale_h
    main = set(cfg["classes"])
    rd = _Reader(main | (set(ORDER) if cfg.get("below_bridges", True) else set()))
    rd.apply_file(input_path, locations=True)
    for w in rd.ways:
        ll = np.array(w["ll"], float)
        xy = projector.forward(ll[:, 0], ll[:, 1]) / sh
        w["p"] = np.column_stack([xy[:, 0], -xy[:, 1]])
    split = [w for w in rd.ways if w["highway"] in DIVIDED]
    chains = _chains([w for w in split if w["highway"] in main])
    others = _straight_chains([w for w in rd.ways if w["highway"] not in DIVIDED])
    below = {w["id"] for w in _below([w for w in rd.ways if w["highway"] not in main], chains)}
    chosen = [c for c in others if c[0]["highway"] in main or any(w["id"] in below for w in c)]
    # kurze Verbindungen endeten sonst gleich hinter der Brücke: dazu die Straßen, auf die sie führen
    ends = {c[k]["refs"][k] for c in chosen if sum(_length(w["p"])[-1] for w in c) < SHORT / sh for k in (0, -1)}
    others = [c for c in others if any(c is d for d in chosen) or any(ends & set(w["refs"]) for w in c)]
    # wichtige zuerst: Die übrigen richten sich in Lage und Höhe nach ihnen
    others.sort(key=lambda c: (ORDER.index(c[0]["highway"]), -sum(_length(w["p"])[-1] for w in c)))
    nodes: dict = {}
    out = []
    for chain in chains + others:
        w = chain[0]
        stats["ways"] += len(chain)
        lanes = w["lanes"] if w["highway"] in DIVIDED else 2
        paved = all(c["paved"] for c in chain)
        half = half_width(w["highway"], lanes, paved)
        wave, wave_h = WAVES.get(w["highway"], WAVES["else"])
        p, bridge, refs = _joined(chain)
        if len(p) < 2:
            continue
        for part, on_bridge in _pieces(p, bridge, refs, half, nodes) if w["highway"] not in DIVIDED else [(p, bridge)]:
            for q, br in _clip(part, on_bridge, bounds):
                line, at = smooth_line(q, wave / sh)
                s = _length(line)
                on = np.interp(at, np.arange(len(line)), s)
                bridges = [[float(on[a]), float(on[b])] for a, b in _runs(br)]
                road = {"osm": [c["id"] for c in chain], "highway": w["highway"], "ref": w["ref"], "lanes": lanes, "paved": paved,
                        "oneway": w["highway"] in DIVIDED, "half": half, "ways": chain}
                h = road_heights(line, bridges, dem, grid, profile, wave_h, _separated(line, bridges, road, half, out, profile.scale_v),
                                 _end_heights(line, half, out) if w["highway"] not in DIVIDED else (None, None))
                near = np.column_stack([np.interp(at, np.arange(len(line)), line[:, k]) for k in (0, 1)])
                km = float(np.hypot(*np.diff(q, axis=0).T).sum()) * sh / 1000
                key = w["ref"] or w["highway"]
                stats["max_offset_m"][key] = round(max(stats["max_offset_m"].get(key, 0.0), float(np.hypot(*(near - q).T).max()) * sh), 2)
                stats["km"][key] = round(stats["km"].get(key, 0) + km, 2)
                stats["bridges"] += len(bridges)
                out.append({**road,
                            "line": [[round(float(x), 3), round(float(y), 3), round(float(z), 3)] for (x, z), y in zip(line, h)],
                            "bridges": [[round(a, 2), round(b, 2)] for a, b in bridges],
                            "points": [[round(float(x), 2), round(float(z), 2)] for x, z in q]})
        if w["highway"] not in DIVIDED:
            for i, ref in enumerate(refs):
                d = p[min(i + 1, len(p) - 1)] - p[max(i - 1, 0)]
                nodes.setdefault(ref, []).append((d / max(np.hypot(*d), 1e-9), half, i in (0, len(refs) - 1)))
    stats["roads"] = len(out)
    stats["crossings"] = add_crossings(input_path, out, profile, projector, (lambda p: _grid_heights(grid, p)) if grid else (lambda p: np.zeros(len(p))))
    for r in out:
        del r["half"], r["ways"]
    log.info("Straßen: %d (%s)", len(out), ", ".join(f"{k} {v} km" for k, v in stats["km"].items()))
    return out, stats
