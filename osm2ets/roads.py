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

Alle übrigen Straßen folgen nach Rang (``ORDER``, Kreisverkehre zuerst): im geradesten Weg gleicher Klasse, Nummer und Bauart,
Einbahnstraßen mit einer oder zwei Spuren. Wo die Fläche einer Straße eine schon gebaute berührt, endet sie auf deren Höhe;
kreuzt sie auf einer Brücke, weicht sie in der Höhe aus.

``level`` bestimmt das Kernnetz (``LEVELS``), das ganz gebaut wird. Von allen anderen Straßen kommen die Abschnitte dazu, die
man von ihm aus sieht (sight.py). Was ``skip`` ausnimmt, wird nur unter Autobahnbrücken gebaut.
"""
from __future__ import annotations

import logging
import re

import numpy as np
import osmium

from .bridges import BODY, GRADE, add_crossings, clearance, hits
from .sight import Sight, eyes_on

log = logging.getLogger(__name__)

STEP = 5.0               # Abstand der Punkte auf der Linie (Spielmeter)
DIVIDED = ("motorway",)  # Klassen mit einer Linie je Richtungsfahrbahn
# die übrigen nach Rang
LINKS = ("motorway_link", "trunk_link", "primary_link", "secondary_link", "tertiary_link")
ORDER = ["trunk", "primary", "secondary", "tertiary", *LINKS, "unclassified", "residential", "living_street", "service", "track",
         "pedestrian", "cycleway", "footway", "path", "bridleway", "steps"]
FOOT = tuple(ORDER[-6:])
# Kernnetz je Stufe; in L5 alles
LEVELS = {"L1": ("motorway", "trunk", "motorway_link", "trunk_link")}
LEVELS["L2"] = (*LEVELS["L1"], "primary", "primary_link")
LEVELS["L3"] = (*LEVELS["L2"], "secondary", "secondary_link")
LEVELS["L4"] = (*LEVELS["L3"], "tertiary", "tertiary_link")
LEVELS["L5"] = (*DIVIDED, *ORDER)
# Sichtstücke (Echtmeter): Abstand der geprüften Stellen, geschlossene Lücken, bis zur nächsten Kreuzung weitergeführt,
# kürzere entfallen, hinter einer Brücke
LOOK, GAP, ROUND, SHORTEST, BEHIND = 10.0, 150.0, 100.0, 50.0, 20.0
CLASSIFIED = ("trunk", "primary", "secondary", "tertiary", *LINKS)
# Glättung von Lage und Höhe: Wellen, die kürzer sind, werden mindestens halbiert (Echtmeter)
WAVES = {"motorway": (100.0, 150.0), "trunk": (60.0, 120.0), "primary": (40.0, 100.0), "secondary": (40.0, 100.0), "tertiary": (40.0, 80.0), **{k: (30.0, 80.0) for k in LINKS}, "else": (15.0, 50.0)}
UNPAVED = ("track", "path", "bridleway")   # ohne Angabe unbefestigt
GROUND = ("grass", "ground", "dirt", "earth", "mud", "sand", "woodchips")
MIN_ROAD = 10.0          # kürzere Reste zwischen zwei Kreuzungen entfallen (Spielmeter)
SAMPLE = 1.0             # Abstand der Stellen, an denen die Breiten zweier Straßen verglichen werden (Spielmeter)
# so weit weicht die Linie zwischen zwei OSM-Punkten höchstens von deren Verbindung ab: Anteil der Welle oder des
# Punktabstands (Bogen mit rund 20° Richtungsänderung), dieser höchstens MAX_ARC Meter
BULGE, ARC, MAX_ARC = 1 / 30, 0.045, 2.0
NARROW, STEP_BESIDE = 5.0, 0.3   # so nah neben einer anderen Straße (Spielmeter) richtet sich die Höhe nach ihr, mit so viel Spiel (Echtmeter)
TURN = 100.0             # schärfer knickt keine Straße ab (Grad)
JOIN = 4.0               # so nah liegen die Enden zweier Straßen, die ineinander übergehen (Spielmeter)
SHOULDER = 1.0           # Bankett (Spielmeter)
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


def half_width(highway: str, lanes: int, oneway: bool, paved: bool = True) -> float:
    """Halbe Breite der Straßenvorlage samt Bankett (m), wie der Writer sie baut."""
    if highway in DIVIDED:
        return 9.0 if lanes <= 2 else 11.2
    if highway in FOOT:
        return 2.5 if paved else 0.6
    if highway not in CLASSIFIED:
        return 3.4
    return 6.25 if not oneway else 5.75


class _Reader(osmium.SimpleHandler):
    def __init__(self, classes, skip):
        super().__init__()
        self.classes, self.skip = classes, skip
        self.ways = []

    def way(self, w):
        t = w.tags
        hw = t.get("highway")
        if hw not in self.classes or len(w.nodes) < 2 or t.get("area") == "yes" \
                or (hw not in DIVIDED and t.get("tunnel") not in (None, "no")):
            return
        surface = t.get("surface")
        paved = surface.split(":")[0] in ("asphalt", "paved", "concrete", "sett", "paving_stones", "cobblestone", "chipseal") if surface \
            else hw not in UNPAVED or t.get("tracktype") == "grade1"
        ground = not paved and (surface in GROUND or not surface and t.get("tracktype") == "grade5")
        try:
            pts = [(n.lon, n.lat) for n in w.nodes]
        except osmium.InvalidLocationError:
            return
        refs = [n.ref for n in w.nodes]
        ring = t.get("junction") in ("roundabout", "circular")
        oneway = hw in DIVIDED or ring or t.get("oneway") in ("yes", "true", "1", "-1")
        # ohne Angabe hat nur die Autobahn zwei Spuren je Richtung; mehr als zwei sind sonst Abbiegespuren
        lanes = through_lanes(t.get("lanes"), t.get("placement")) if hw in DIVIDED or t.get("lanes") or t.get("placement") else 1
        lanes = lanes if hw in DIVIDED else 2 if not oneway else 1 if ring else min(lanes, 2)
        if t.get("oneway") == "-1":
            pts.reverse()
            refs.reverse()
        self.ways.append({"id": w.id, "highway": hw, "ref": t.get("ref"), "refs": refs, "ll": pts,
                          "lanes": lanes, "oneway": oneway, "ring": ring,
                          "skip": any(t.get(k) in v for k, v in self.skip.get(hw, {}).items()),
                          "bridge": t.get("bridge") not in (None, "no"), "paved": paved, "ground": ground, "maxheight": t.get("maxheight")})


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
    damping = _damping(s[-1] / (n - 1), wave, 3)
    # zwischen weit entfernten Punkten schwingt die Kurve aus: dort nach und nach an die gerade Verbindung ziehen
    fine = np.arange(0.5, n - 1)
    seg = np.clip(np.searchsorted(at, fine) - 1, 0, len(p) - 2)
    chord = np.column_stack([np.interp(fine, at, p[:, k]) for k in (0, 1)])
    pull = np.zeros(len(fine))
    for _ in range(8):
        q = _smooth(np.r_[at, fine], np.r_[w, pull], np.vstack([p, chord]) - c, n, damping, 3) + c
        d = p[seg + 1] - p[seg]
        v = (q[:-1] + q[1:]) / 2 - p[seg]
        off = np.abs(v[:, 0] * d[:, 1] - v[:, 1] * d[:, 0]) / np.maximum(np.hypot(*d.T), 1e-9)
        wide = np.isin(seg, seg[off > np.maximum(wave * BULGE, np.minimum(np.hypot(*d.T) * ARC, MAX_ARC))])
        if not wide.any():
            break
        pull[wide] = np.maximum(pull[wide] * 4, 0.01)
    # in engen Kurven rücken die Punkte zusammen: wieder gleichmäßig verteilen
    s = _length(q)
    n = max(5, int(round(s[-1] / STEP)) + 1)
    new = np.linspace(0, s[-1], n)
    at = np.interp(np.interp(at, np.arange(len(q)), s), new, np.arange(n))
    return np.column_stack([np.interp(new, s, q[:, k]) for k in (0, 1)]), at


def smooth_heights(h: np.ndarray, known: np.ndarray, wave: float, weight=None) -> np.ndarray:
    """Glattes Längsprofil (``weight``: Gewichte der Punkte). Wo keine Höhe bekannt ist (Brücken), führt es die Neigung beider Seiten weiter."""
    n = len(h)
    if n < 4 and known.sum() > 1:
        return np.interp(np.arange(n), np.flatnonzero(known), h[known])
    if known.sum() < 2:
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
    if known.sum() < 2:                                # ganz auf einer Brücke, ohne Nachbarn: von Ufer zu Ufer
        known[[0, -1]] = True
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


def _parts(p: np.ndarray, bridge: np.ndarray, refs: np.ndarray) -> list:
    """Teilt eine Straße an Knicken über ``TURN`` und wo sie wieder auf sich selbst trifft (Wendeschleifen): Dahinter beginnt
    eine neue, die an ihr endet wie an einer Kreuzung."""
    d = np.diff(p, axis=0)
    d /= np.hypot(*d.T)[:, None]
    _, first, times = np.unique(refs, return_inverse=True, return_counts=True)
    at = sorted({0, *(np.flatnonzero((d[:-1] * d[1:]).sum(axis=1) < np.cos(np.radians(TURN))) + 1).tolist(),
                 *np.flatnonzero(times[first] > 1).tolist(), len(p) - 1})
    return [(p[a:b + 1], bridge[a:b], refs[a:b + 1]) for a, b in zip(at, at[1:])]


def _straight_chains(ways: list) -> list:
    """Alle Straßen außer Autobahnen verbinden: An jedem Knoten setzt sich eine Straße im geradesten Weg gleicher Klasse,
    Nummer und Bauart fort (höchstens 45° Knick), auch wenn dort andere abzweigen; treffen sich nur zwei, auch um die Ecke.
    Einbahnstraßen nur in Fahrtrichtung."""
    def fits(a, b):
        return a[0] is not b[0] and all(a[0][k] == b[0][k] for k in ("highway", "ref", "oneway", "lanes", "paved", "ground")) \
            and (not a[0]["oneway"] or a[1] != b[1])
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
                       if i < j and fits(a, b))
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
        if chain[0]["oneway"] and end == 1:
            chain = [{**w, "refs": w["refs"][::-1], "p": w["p"][::-1]} for w in reversed(chain)]
        res.append(chain)
    return res


def _rings(ways: list) -> tuple[list, list]:
    """Kreisverkehre: geschlossene Ketten in Fahrtrichtung, dazu die Wege, die keinen schließen."""
    first = {}
    for w in ways:
        first.setdefault(w["refs"][0], w)
    res, rest, done = [], [], set()
    for w in sorted(ways, key=lambda w: w["id"]):
        if w["id"] in done:
            continue
        chain = [w]
        while chain[-1]["refs"][-1] != w["refs"][0]:
            f = first.get(chain[-1]["refs"][-1])
            if f is None or f in chain:
                break
            chain.append(f)
        if chain[-1]["refs"][-1] == w["refs"][0]:
            done |= {c["id"] for c in chain}
            res.append(chain)
        else:
            rest.append(w)
    return res, rest


class _Built:
    """Gebaute Straße mit ihrer Fläche: Stellen alle ``SAMPLE`` m mit Richtung, Höhe und Brücke."""

    def __init__(self, road: dict, refs):
        from scipy.spatial import cKDTree
        self.road, self.half, self.refs = road, road["half"], {int(r) for r in refs}
        o = np.array(road["line"])
        s = _length(o[:, [0, 2]])
        at = np.linspace(0, s[-1], max(2, int(s[-1] / SAMPLE) + 1))
        self.p = np.column_stack([np.interp(at, s, o[:, k]) for k in (0, 2)])
        self.y = np.interp(at, s, o[:, 1])
        d = np.gradient(self.p, axis=0)
        self.t = d / np.maximum(np.hypot(*d.T), 1e-9)[:, None]
        self.bridge = np.zeros(len(at), bool)
        for a, b in road["bridges"]:
            self.bridge |= (at >= a) & (at <= b)
        self.tree = cKDTree(self.p)
        self.lo, self.hi = self.p.min(axis=0) - self.half - 0.5, self.p.max(axis=0) + self.half + 0.5

    def touches(self, p: np.ndarray, margin: float) -> bool:
        return bool((p.max(axis=0) + margin >= self.lo).all() and (p.min(axis=0) - margin <= self.hi).all())

    def on(self, x: np.ndarray, half: float) -> tuple[np.ndarray, np.ndarray]:
        """Welche Punkte liegen neben der Straße (nicht vor oder hinter ihr), höchstens ``half`` von ihrer Mitte? Dazu die nächsten Stellen."""
        d, k = self.tree.query(x, distance_upper_bound=half + SAMPLE)
        near = k < len(self.p)
        k = np.where(near, k, 0)
        v = x - self.p[k]
        along = np.abs((v * self.t[k]).sum(axis=1))
        side = np.abs(v[:, 0] * self.t[k][:, 1] - v[:, 1] * self.t[k][:, 0])
        return near & (side < half) & (along < SAMPLE), k


def _pieces(p: np.ndarray, bridge: np.ndarray, refs: np.ndarray, half: float, built: list) -> list:
    """Teile einer Straße neben den Flächen der schon gebauten (wichtigeren): (Punkte, Brücke je Abschnitt, Höhen an beiden Enden).

    Treffen sich beide in einem OSM-Knoten, endet sie dort, wo ihre Fläche die andere samt Bankett berührt. Ohne gemeinsamen
    Knoten liegt eine von beiden auf einer Brücke, sonst sind sie sich in OSM näher als ihre Vorlagen breit sind: Dann
    entfällt sie, wo sich die Fahrbahnen überdecken."""
    s = _length(p)
    at = np.linspace(0, s[-1], max(2, int(s[-1] / SAMPLE) + 1))
    x = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
    d = np.gradient(x, axis=0)
    n = np.column_stack([-d[:, 1], d[:, 0]]) / np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    up = bridge[np.clip(np.searchsorted(s, at, side="right") - 1, 0, len(bridge) - 1)]
    step = s[-1] / (len(at) - 1)
    cut = np.full(len(at), -1)

    def cover(r, mine, other):
        on = [r.on(x + w * n, other) for w in (-mine, 0.0, mine)]
        return np.any([o[0] for o in on], axis=0), on

    near = [k for k, r in enumerate(built) if r.touches(p, half + 1)]

    def joined(i, by):
        """Ende einer anderen Straße, das diese hier geradeaus fortsetzt: Beide schließen lückenlos aneinander an."""
        out = d[i] / max(np.hypot(*d[i]), 1e-9) * (1 if i > len(x) / 2 else -1)
        for r in ([built[by]] if by is not None else [built[k] for k in near]):
            for k, sign in ((0, 1), (-1, -1)):
                v = r.p[k] - x[i]
                if np.hypot(*v) < JOIN and out @ r.t[k] * sign > 0.8 and abs(v[0] * out[1] - v[1] * out[0]) < 1.0:
                    return r.p[k]
        return None
    for k in near:
        r = built[k]
        wide, on = cover(r, half, r.half + 0.3)
        if not wide.any():
            continue
        tight = None
        joints = s[[int(ref) in r.refs for ref in refs]]
        for a, b in _runs(wide):
            reach = r.half + half + 5
            if len(joints) and ((joints > at[a] - reach) & (joints < at[b - 1] + reach)).any():
                cut[a:b] = k
                continue
            deck = np.concatenate([r.bridge[i[a:b][o[a:b]]] for o, i in on])
            if deck.all() != up[a:b].all():
                continue
            if deck.any() or up[a:b].any():
                j = np.concatenate([i[a:b][o[a:b]] for o, i in on])
                if hits(r.p[max(0, j.min() - 1):j.max() + 2], x[max(0, a - 1):b + 1]):
                    continue
            if tight is None:
                tight = cover(r, max(half - SHOULDER, 0.3), max(r.half - SHOULDER, 0.3))[0]
            cut[a:b][tight[a:b]] = k
    res = []
    for a, b in _runs(cut < 0):
        if (b - 1 - a) * step < MIN_ROAD:
            continue
        ends, meet = [], []
        for i, by in ((a, cut[a - 1] if a else -1), (b - 1, cut[b] if b < len(cut) else -1)):
            y = None
            if by >= 0:
                y = float(built[by].y[built[by].tree.query(x[i])[1]])
            elif i in (0, len(x) - 1):                 # geht hier in eine andere über
                far = [(*built[k].tree.query(x[i]), k) for k in near]
                if far and min(far)[0] < 2:
                    _, j, k = min(far)
                    y = float(built[k].y[j])
            ends.append(y)
            meet.append(joined(i, by if by >= 0 else None))
        u, v = at[a], at[b - 1]
        inner = (s > u + 0.05) & (s < v - 0.05)
        q = np.concatenate([[u], s[inner], [v]])
        seg = np.clip(np.searchsorted(s, (q[1:] + q[:-1]) / 2) - 1, 0, len(bridge) - 1)
        line = np.column_stack([np.interp(q, s, p[:, k]) for k in (0, 1)])
        for k, to in zip((0, -1), meet):
            if to is not None:
                line[k] = to
        res.append((line, bridge[seg], tuple(ends)))
    return res


def _shown(p: np.ndarray, bridge: np.ndarray, refs: np.ndarray, sight: Sight, joints: set, sh: float) -> list:
    """Abschnitte einer Straße, die man von der Strecke aus sieht, ohne kurze Lücken, wenn möglich bis zur nächsten Kreuzung."""
    s = _length(p) * sh
    at = np.linspace(0, s[-1], max(2, int(s[-1] / LOOK) + 1))
    seen = sight.seen(np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)]))
    spans: list = []
    for a, b in _runs(seen):
        a, b = at[a], at[b - 1]
        if spans and a - spans[-1][1] <= GAP:
            spans[-1][1] = b
        else:
            spans.append([a, b])
    stops = np.array(sorted({0.0, s[-1], *s[[int(r) in joints for r in refs]]}))
    res: list = []
    for a, b in spans:
        before, after = stops[stops <= a + 0.1].max(), stops[stops >= b - 0.1].min()
        a, b = before if a - before <= ROUND else a, after if after - b <= ROUND else b
        for i, j in _runs(bridge):                     # kein Ende auf oder dicht vor einer Brücke
            if s[i] < b + BEHIND and s[j] > a - BEHIND:
                a, b = min(a, max(0.0, s[i] - BEHIND)), max(b, min(s[-1], s[j] + BEHIND))
        if b - a < min(SHORTEST, s[-1] - 0.1):
            continue
        if res and a <= res[-1][1]:
            res[-1][1] = max(b, res[-1][1])
        else:
            res.append([a, b])
    out = []
    for a, b in res:
        inner = np.flatnonzero((s > a + 0.05) & (s < b - 0.05))
        q = np.concatenate([[a], s[inner], [b]])
        end = [refs[k] if abs(s[k] - x) < 0.06 else -1 for x, k in ((a, int(np.abs(s - a).argmin())), (b, int(np.abs(s - b).argmin())))]
        seg = np.clip(np.searchsorted(s, (q[1:] + q[:-1]) / 2) - 1, 0, len(bridge) - 1)
        out.append((np.column_stack([np.interp(q, s, p[:, k]) for k in (0, 1)]), bridge[seg], np.array([end[0], *refs[inner], end[1]])))
    return out


def _below(ways: list, chains: list) -> list:
    """Wege, die unter einer Brücke der ``chains`` hindurchführen."""
    decks = [w["p"] for c in chains for w in c if w["bridge"]]
    return [w for w in ways if not w["bridge"] and any(
        (w["p"].max(axis=0) >= d.min(axis=0)).all() and (w["p"].min(axis=0) <= d.max(axis=0)).all() and hits(d, w["p"]) for d in decks)]


def _apart(q: np.ndarray, line: np.ndarray) -> np.ndarray:
    """Abstand jedes Punkts zu den Punkten einer Linie."""
    from scipy.spatial import cKDTree
    return cKDTree(line).query(q)[0]


def _beside(line: np.ndarray, h: np.ndarray, bridges: list, half: float, others: list, built: list, profile) -> np.ndarray:
    """Dicht neben einer wichtigeren Straße ist kein Platz für eine Böschung: Der Höhenunterschied ist dort höchstens so groß
    wie der Abstand der Ränder (und ``STEP_BESIDE``), die Änderung läuft davor und dahinter mit ``GRADE`` aus."""
    s, sh, sv = _length(line), profile.scale_h, profile.scale_v
    apart = np.zeros(len(line), bool)                  # in zwei Ebenen
    for a, b in bridges:
        apart |= (s >= a) & (s <= b)
    for far, zone, *_ in others:
        apart |= far <= zone + EMBANKMENT_SIDE / sh
    grade = GRADE * sh / sv
    for r in built:
        if not r.touches(line, half + NARROW):
            continue
        d, k = r.tree.query(line)
        gap = np.maximum(d - r.half - half, 0.0)
        on = np.flatnonzero((gap < NARROW) & ~apart & ~r.bridge[k])
        if not len(on):
            continue
        room = (gap[on] * sh + STEP_BESIDE) / sv
        more = np.clip(h[on], r.y[k[on]] - room, r.y[k[on]] + room) - h[on]
        # nur die Änderung läuft mit GRADE aus, das eigene Gefälle bleibt
        way = grade * np.abs(s[:, None] - s[on])
        h = h + np.minimum(0.0, (np.minimum(more, 0.0) + way).min(axis=1)) + np.maximum(0.0, (np.maximum(more, 0.0) - way).max(axis=1))
    return h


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
    for b in built:
        if not b.touches(line, half):
            continue
        r = b.road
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


def road_entries(input_path: str, profile, projector, bounds, dem=None, grid=None, forests=()) -> tuple[list, dict]:
    cfg = getattr(profile, "roads", None) or {}
    stats = {"ways": 0, "roads": 0, "km": {}, "bridges": 0, "crossings": 0, "max_offset_m": {}}
    if not cfg.get("enabled"):
        return [], stats
    sh = profile.scale_h
    core = LEVELS[cfg["level"]]
    rd = _Reader(set(LEVELS["L5"]), cfg.get("skip") or {})
    rd.apply_file(input_path, locations=True)
    x0, z0, x1, z1 = bounds
    ways = []
    for w in rd.ways:
        ll = np.array(w["ll"], float)
        xy = projector.forward(ll[:, 0], ll[:, 1]) / sh
        w["p"] = np.column_stack([xy[:, 0], -xy[:, 1]])
        if (w["p"].max(axis=0) >= (x0, z0)).all() and (w["p"].min(axis=0) <= (x1, z1)).all():
            ways.append(w)
    chains = _chains([w for w in ways if w["highway"] in DIVIDED])
    below = {w["id"] for w in _below([w for w in ways if w["skip"]], chains)}
    ways = [w for w in ways if not w["skip"] or w["id"] in below]
    rings, rest = _rings([w for w in ways if w["ring"]])
    others = _straight_chains([w for w in ways if w["highway"] not in DIVIDED and not w["ring"]] + rest)
    count = np.unique(np.concatenate([w["refs"] for w in ways] or [[0]]), return_counts=True)
    joints = set(count[0][count[1] > 1].tolist())
    # wichtige zuerst: Die übrigen richten sich in Lage und Höhe nach ihnen
    others.sort(key=lambda c: (ORDER.index(c[0]["highway"]), -sum(_length(w["p"])[-1] for w in c)))
    out, built = [], []

    def add(chain, refs, half, q, br, wave, height, lap=None):
        """Straße entlang der OSM-Punkte q bauen; ``lap``: Punktnummern der Runde eines Kreisverkehrs."""
        w = chain[0]
        line, at = smooth_line(q, wave / sh)
        s = _length(line)
        on = np.interp(at, np.arange(len(line)), s)
        bridges = [[float(on[a]), float(on[b])] for a, b in _runs(br)]
        road = {"osm": [c["id"] for c in chain], "highway": w["highway"], "ref": w["ref"], "lanes": w["lanes"], "paved": w["paved"], "ground": w["ground"],
                "oneway": w["oneway"], "half": half, "ways": chain}
        h = height(line, bridges, road)
        near = np.column_stack([np.interp(at, np.arange(len(line)), line[:, k]) for k in (0, 1)])
        key = w["ref"] or w["highway"]
        parts = [(0, len(line) - 1, 0, len(q) - 1)]
        if lap:                  # in zwei Hälften, ein Straßenstück kann nicht an sich selbst anschließen
            u, v = (int(round(at[i])) for i in lap)
            mid = (u + v) // 2
            line, h = line.copy(), h.copy()
            line[v], h[v] = line[u], h[u]
            half_way = int(np.searchsorted(at, mid))
            parts = [(u, mid, lap[0], half_way - 1), (mid, v, half_way, lap[1])]
        for a, b, i, j in parts:
            stats["max_offset_m"][key] = round(max(stats["max_offset_m"].get(key, 0.0), float(np.hypot(*(near - q)[i:j + 1].T).max()) * sh), 2)
            stats["km"][key] = stats["km"].get(key, 0.0) + float(s[b] - s[a]) * sh / 1000
            stats["bridges"] += len(bridges)
            out.append({**road,
                        "line": [[round(float(x), 3), round(float(y), 3), round(float(z), 3)] for (x, z), y in zip(line[a:b + 1], h[a:b + 1])],
                        "bridges": [[round(a, 2), round(b, 2)] for a, b in bridges],
                        "points": [[round(float(x), 2), round(float(z), 2)] for x, z in q[i:j + 1]]})
            built.append(_Built(out[-1], refs))

    for chain in chains:
        w = chain[0]
        p, bridge, refs = _joined(chain)
        half = half_width(w["highway"], w["lanes"], True)
        for q, br in _clip(p, bridge, bounds) if len(p) > 1 else []:
            add(chain, refs, half, q, br, WAVES["motorway"][0], lambda line, bridges, road: road_heights(
                line, bridges, dem, grid, profile, WAVES["motorway"][1], _separated(line, bridges, road, half, built, profile.scale_v)))
    # Augen auf dem Kernnetz: Autobahnen auf ihrer Fahrbahn, alles andere auf dem Gelände
    eyes = [np.array(r["line"]) for r in out]
    for w in ways:
        if w["highway"] in core and w["highway"] not in DIVIDED:
            y = _grid_heights(grid, w["p"]) if grid else np.zeros(len(w["p"]))
            eyes.append(np.column_stack([w["p"][:, 0], y, w["p"][:, 1]]))
    sight = None if cfg["level"] == "L5" else Sight(
        np.vstack([eyes_on(e, sh) for e in eyes]) if eyes else np.zeros((0, 3)), grid, forests, profile, cfg["near_m"], cfg["sight_m"])
    for chain in rings:
        w = chain[0]
        p, _, refs = _joined(chain)
        if sight and w["highway"] not in core and not sight.seen(p).any():
            continue
        clipped = _clip(p, np.zeros(len(p) - 1, bool), bounds)
        if len(p) < 4 or len(clipped) != 1 or len(clipped[0][0]) != len(p):
            continue                                   # vom Kartenrand angeschnitten
        # drei Runden, die mittlere hat keinen Anfang
        q = np.vstack([p[:-1], p[:-1], p])
        add(chain, refs, half_width(w["highway"], 1, True), q, np.zeros(len(q) - 1, bool), WAVES["else"][0],
            lambda line, bridges, road: road_heights(line, bridges, dem, grid, profile, WAVES["else"][1]), (len(p) - 1, 2 * len(p) - 2))
    for chain in others:
        w = chain[0]
        wave, wave_h = WAVES.get(w["highway"], WAVES["else"])
        p, bridge, refs = _joined(chain)
        half = half_width(w["highway"], w["lanes"], w["oneway"], w["paved"])
        parts = _parts(p, bridge, refs) if len(p) > 1 else []
        if sight and w["highway"] not in core:
            parts = [q for part in parts for q in _shown(*part, sight, joints, sh)]
        for p, bridge, refs in parts:
            done = len(built)
            for part, on_bridge, y in _pieces(p, bridge, refs, half, built[:done]):
                for q, br in _clip(part, on_bridge, bounds):
                    if _length(q)[-1] < MIN_ROAD:
                        continue
                    ends = tuple(e if np.hypot(*(q[k] - part[k])) < 0.1 else None for k, e in zip((0, -1), y))

                    def height(line, bridges, road):
                        others = _separated(line, bridges, road, half, built[:done], profile.scale_v)
                        h = road_heights(line, bridges, dem, grid, profile, wave_h, others, ends)
                        return _beside(line, h, bridges, half, others, built[:done], profile)
                    add(chain, refs, half, q, br, wave, height)
    stats["ways"] = len({i for r in out for i in r["osm"]})
    stats["km"] = {k: round(v, 2) for k, v in stats["km"].items()}
    stats["roads"] = len(out)
    stats["crossings"] = add_crossings(input_path, out, profile, projector, (lambda p: _grid_heights(grid, p)) if grid else (lambda p: np.zeros(len(p))))
    for r in out:
        del r["half"], r["ways"]
    log.info("Straßen: %d (%s)", len(out), ", ".join(f"{k} {v} km" for k, v in stats["km"].items()))
    return out, stats
