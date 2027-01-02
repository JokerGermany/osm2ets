# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßen aus OSM: ``roads[]`` mit ``osm`` (Weg-IDs), ``highway``, ``ref``, ``type`` (Straßentyp, siehe road_types.py), ``line`` (Mitte der
durchgehenden Spuren in Fahrtrichtung, gleichmäßig etwa alle 5 m [x, y, z] in Spielkoordinaten), ``bridges`` (Abschnitte
[von, bis] in Metern entlang ``line``), ``crossings`` (was darunter hindurchführt, siehe bridges.py), ``points`` (die OSM-Punkte [x, z], zur
Kontrolle) und ``start``/``end`` (woran sie anschließen). Die Kreuzungen dazwischen stehen in ``junctions[]``, siehe junctions.py.

``line`` ist die glatte Kurve durch die OSM-Punkte: Ihre Krümmung ändert sich so gleichmäßig wie möglich, dabei weicht
sie nur wenige Dezimeter ab (``max_offset_m`` im Bericht). Eine Kurve genau durch jeden Punkt schlingerte, weil die
Punkte quer zur Straße nur auf Dezimeter genau sind.

Eine Regel für alle Richtungsfahrbahnen: Wege, die ohne Abzweig derselben Klasse aneinander anschließen, sind eine
Straße. Die OSM-Linie liegt auf der Mitte der durchgehenden Spuren. Neben Ein- und Ausfädelspuren steht diese Lage in
``placement=*``: ``right_of:n`` = Mitte von 2·n Spuren, ``middle_of:n`` = Mitte von 2·n − 1 Spuren. Dort bekommt die Straße rechts
eine Spur mehr.

Alle übrigen Straßen folgen nach Rang (``ORDER``, Kreisverkehre zuerst): im geradesten Weg gleicher Klasse, Nummer und Bauart,
Einbahnstraßen mit einer oder zwei Spuren. Treffen sich befestigte Straßen in einem OSM-Knoten, laufen alle bis dorthin und
liegen auf der Höhe der wichtigeren; wo jede von ihnen aufhört, entscheidet die Kreuzung. Einbahnstraßen, die sich teilen oder vereinen, beginnen
auf der Spur, die sie fortsetzen (``_lane_offsets``). An der Autobahn gilt das nur für ihre Rampen. Alles andere (Wirtschaftswege an der Autobahn, Erdwege, Fuß- und Radwege)
endet, wo seine Fläche eine schon gebaute berührt; kreuzt eine Straße auf einer Brücke, weicht sie in der Höhe aus.

``level`` bestimmt das Kernnetz (``LEVELS``), das ganz gebaut wird. Von allen anderen Straßen kommen die Abschnitte dazu, die
man von ihm aus sieht (sight.py). Was ``skip`` ausnimmt, wird nur unter Autobahnbrücken gebaut.
"""
from __future__ import annotations

import collections
import logging
import re

import numpy as np
import osmium
import shapely

from . import walks, works
from .bridges import BODY, GRADE, add_crossings, clearance, hits
from .junctions import turn_rules
from .network import connect_streets
from .road_types import SIDEWAYS, BOTH, FOOTWAYS, MIRROR, MOST, TYPES, WIDE, type_of
from .signals import signal_nodes
from .sight import Sight, eyes_on
from .spans import NODE as CROSSED, plan
from .street import SAMPLE, Area, Curve, Street, length as _length, right_of
from .tunnels import EARTH, LONGEST, REACH as TUNNEL_REACH, cover, place_portals, way_at
from .turn_lanes import left_only, right_only

log = logging.getLogger(__name__)

STEP = 5.0               # Abstand der Punkte auf der Linie (Spielmeter)
DIVIDED = ("motorway",)  # Klassen mit einer Linie je Richtungsfahrbahn
# die übrigen nach Rang
LINKS = ("motorway_link", "trunk_link", "primary_link", "secondary_link", "tertiary_link")
ORDER = ["trunk", "primary", "secondary", "tertiary", *LINKS, "unclassified", "residential", "living_street", "service", "track", *FOOTWAYS]
# Kernnetz je Stufe; in L5 alles
LEVELS = {"L1": ("motorway", "trunk", "motorway_link", "trunk_link")}
LEVELS["L2"] = (*LEVELS["L1"], "primary", "primary_link")
LEVELS["L3"] = (*LEVELS["L2"], "secondary", "secondary_link")
LEVELS["L4"] = (*LEVELS["L3"], "tertiary", "tertiary_link")
LEVELS["L5"] = (*DIVIDED, *ORDER)
# Sichtstücke (Echtmeter): Abstand der geprüften Stellen, geschlossene Lücken, bis zur nächsten Kreuzung weitergeführt,
# kürzere entfallen, hinter einer Brücke
LOOK, GAP, ROUND, SHORTEST, BEHIND = 10.0, 150.0, 100.0, 50.0, 20.0
# Glättung von Lage und Höhe: Wellen, die kürzer sind, werden mindestens halbiert (Echtmeter)
WAVES = {"motorway": (100.0, 150.0), "trunk": (60.0, 120.0), "primary": (40.0, 100.0), "secondary": (40.0, 100.0), "tertiary": (40.0, 80.0), **{k: (30.0, 80.0) for k in LINKS}, "else": (15.0, 50.0)}
UNPAVED = ("track", "path", "bridleway")   # ohne Angabe unbefestigt
GROUND = ("grass", "ground", "dirt", "earth", "mud", "sand", "woodchips")
MIN_ROAD = 10.0          # kürzere Reste einer Straße entfallen (Spielmeter)
# So weit hinter einer Kreuzung dürfen sich zwei Straßen noch berühren, sonst entfällt die unwichtigere dort; dasselbe für Einbahnstraßen, die sich
# teilen (Spielmeter)
PARALLEL, SPLIT = 45.0, 200.0
FORK = 45.0              # so viel Grad weichen die Äste einer Gabelung höchstens von ihrem Stamm ab
SPREAD_APART = 9.0         # die Gegenfahrbahn derselben Straße weiter: Vor Kreuzungen brauchen deren Abbiegespuren Platz
STEEP = 1 / 8              # und vor einem gemeinsamen Knoten schräger
SPREAD, SLANT = 5.0, 1 / 15    # so weit rückt eine Straße höchstens von einer anderen ab, die ihr zu nahe liegt (Spielmeter), und so schräg
LANE_FADE = 40.0         # auf so vielen Metern wechselt eine Straße seitlich auf die Spur, an die sie anschließt (Spielmeter)
# so weit weicht die Linie zwischen zwei OSM-Punkten höchstens von deren Verbindung ab: Anteil der Welle oder des
# Punktabstands (Bogen mit rund 20° Richtungsänderung), dieser höchstens MAX_ARC Meter
BULGE, ARC, MAX_ARC = 1 / 30, 0.045, 2.0
NARROW, STEP_BESIDE = 5.0, 0.3   # so nah neben einer anderen Straße (Spielmeter) richtet sich die Höhe nach ihr, mit so viel Spiel (Echtmeter)
TURN = 100.0             # schärfer knickt keine Straße ab (Grad)
STUB = 2.0               # kürzere Wegenden, die zwei Wege sich teilen, entfallen (Spielmeter)
JOIN = 4.0               # so nah liegen die Enden zweier Straßen, die ineinander übergehen (Spielmeter)
SHOULDER = 1.0           # Bankett (Spielmeter)
MEETS = 0.45             # so steil trifft eine Straße mindestens auf einen Weg, der an ihrem Ende durchläuft (Sinus)
ZONE = 3.0               # so weit neben der anderen Fahrbahn gilt die volle lichte Höhe (Spielmeter)
LIFT = 0.02              # so viel liegt ein Weg an der Fahrbahn, an der er endet, über dem Bankett (Spielmeter)
ALONG, ASIDE = 8.0, 1.2  # liegt ein Weg länger mit einer Kante auf der Fahrbahn, endet er schon an ihrem Bankett; so weit rückt er von ihr ab, damit sein Bankett nicht auf ihr liegt
UNDER, FADE = 3.5, 25.0  # so weit beiderseits des Endes einer Straße liegt ein durchlaufender Weg knapp unter ihr, auf so vielen Metern kehrt er auf seine Höhe zurück
LEVEL = 1.8              # so weit neben einer Straße hält das Gelände deren Höhe (Writer: Flat), ein Weg, der dort endet, ebenso
SWING = (6.0, 8.0, 11.0, 15.0)   # auf so viel Metern schwenkt er davor ein, bis er rechtwinklig auf ihre Kante trifft
LANDING = 5.0            # so weit liegt eine Brücke, an die ein schmaler Weg stößt, am Ende auf dem Boden auf (Echtmeter)
HELD = 25.0              # so weit vor einer Brücke drückt eine Straße daneben den Weg nicht hinab (Echtmeter)
EMBANKMENT_SIDE = 12.0   # so weit neben ihr zeigt das Geländemodell ihren Damm (Echtmeter)
OUTSIDE = 5.0            # so weit vor einem Portal hat das Geländemodell die Höhe des Wegs (Echtmeter)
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


def _extra(lanes, through: int, placement) -> int:
    """Ein- und Ausfädelspuren rechts der durchgehenden."""
    return max(0, int(lanes) - through) if placement and str(lanes or "").isdigit() else 0


def closed(t) -> bool:
    """Ist der Weg für Kraftfahrzeuge gesperrt? Es gilt die genaueste Angabe; land- und forstwirtschaftlicher Verkehr allein zählt als gesperrt, ``private`` nicht.
    Fuß-, Rad- und Reitwege sind es ohne Freigabe immer."""
    tag = next((t.get(k) for k in ("motorcar", "motor_vehicle", "vehicle") if t.get(k)), None)
    if tag is None and t.get("highway") in FOOTWAYS:
        return True
    return {v.strip() for v in (tag or t.get("access") or "yes").split(";")} <= {"no", "agricultural", "forestry", "emergency"}


def _count(v) -> int:
    return int(v) if str(v or "").isdigit() else 0


def split_lanes(t) -> tuple[int, int]:
    """Spuren in und gegen die Richtung eines Wegs mit Gegenverkehr aus ``lanes``, ``lanes:forward`` und ``lanes:backward``; fehlt eine Angabe, ergibt sie
    sich aus den anderen. Eine ungerade Zahl ohne Aufteilung sagt nicht, wohin die dritte Spur gehört: eine je Richtung."""
    total, ahead, back = _count(t.get("lanes")), _count(t.get("lanes:forward")), _count(t.get("lanes:backward"))
    total = max(0, total - _count(t.get("lanes:both_ways")))
    if not ahead and not back:                  # Abbiegespuren zählen auch
        ahead, back = (len(t.get(k).split("|")) if t.get(k) else 0 for k in ("turn:lanes:forward", "turn:lanes:backward"))
    if not ahead and not back:
        ahead = back = total // 2 if total % 2 == 0 else 1
    ahead, back = ahead or total - back, back or total - ahead
    return max(1, ahead), max(1, back)


def middle_lanes(ahead: int, back: int, turns: tuple) -> int:
    """So viele Spuren liegen zwischen den durchgehenden beider Richtungen (road_types._both): die Linksabbieger, die der Gegenrichtung negativ. Eine
    bleibt immer als durchgehende übrig, auch von „left|right“. Ohne ``turn:lanes`` liegt die OSM-Linie in der Mitte der Fahrbahn."""
    turns = [t if t and len(t) == n else None for t, n in zip(turns, (ahead, back))]
    left, right = (max(0, min(left_only(t), n - right_only(t) - 1)) for t, n in zip(turns, (ahead, back)))
    return left - right if any(turns) else ahead - back


def turn_lanes(value) -> tuple | None:
    """``turn:lanes`` als Richtungen je Spur, von links nach rechts; None, wenn nichts drinsteht."""
    lanes = tuple(frozenset(v.strip() for v in lane.split(";") if v.strip() not in ("", "none")) for lane in (value or "").split("|"))
    return lanes if any(lanes) else None


class _Reader(osmium.SimpleHandler):
    def __init__(self, classes, skip):
        super().__init__()
        self.classes, self.skip = classes, skip
        self.ways, self.restrictions, self.signals = [], [], {}

    def node(self, n):
        if n.tags.get("highway") == "traffic_signals":
            self.signals[n.id] = "crossing" in n.tags

    def relation(self, r):
        if r.tags.get("type") == "restriction":
            self.restrictions.append({"tags": dict(r.tags), "members": [
                {"type": {"n": "node", "w": "way", "r": "relation"}[m.type], "ref": m.ref, "role": m.role} for m in r.members]})

    def way(self, w):
        t = w.tags
        hw, building = t.get("highway"), t.get("highway") == "construction"
        if building:                                     # Baustelle: eine gesperrte Straße ihrer künftigen Klasse
            hw = works.planned(t)
            if hw in FOOTWAYS:
                return
        if hw not in self.classes or len(w.nodes) < 2 or t.get("area") == "yes" \
                or (hw not in DIVIDED and t.get("tunnel") not in (None, "no", "yes")):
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
        # ohne Angabe hat nur die Autobahn zwei Spuren je Richtung
        lanes = through_lanes(t.get("lanes") or t.get("lanes:forward"), t.get("placement")) if hw in DIVIDED or t.get("lanes") or t.get("lanes:forward") or t.get("placement") else 1
        extra = _extra(t.get("lanes"), lanes, t.get("placement")) if oneway and not ring else 0
        count = lanes
        lanes = min(lanes, 3) if hw in DIVIDED else 2 if not oneway else min(lanes, MOST if ring else 2)
        # Straßen verbinden sich nach ihrem Grundtyp, an Abschnitten mit mehr Spuren gilt der breitere
        kind = type_of(hw, lanes, oneway, paved, ground)
        wide = type_of(hw, count if oneway and not ring else lanes, oneway, paved, ground, extra)
        turns = (turn_lanes(t.get("turn:lanes") or t.get("turn:lanes:forward")), None) if oneway \
            else (turn_lanes(t.get("turn:lanes:forward")), turn_lanes(t.get("turn:lanes:backward")))
        if not oneway and paved and hw not in FOOTWAYS:
            ahead, back = (min(n, MOST) for n in split_lanes(t))
            wide = BOTH.get((ahead, back, middle_lanes(ahead, back, turns)), kind)
        if building:
            turns, kind, oneway = (None, None), "gravel", False          # noch ohne Decke und Markierung
            wide = kind
        if t.get("oneway") == "-1":
            pts.reverse()
            refs.reverse()
        self.ways.append({"id": w.id, "highway": hw, "ref": t.get("ref"), "refs": refs, "ll": pts,
                          "lanes": lanes, "count": count, "told": bool(t.get("lanes") or t.get("lanes:forward") or t.get("turn:lanes")), "extra": extra, "oneway": oneway, "ring": ring,
                          "type": kind, "wide": wide, "turns": turns, "closed": building or closed(t), "works": building, "walks": (False, False) if building else walks.sides(t)[::-1 if t.get("oneway") == "-1" else 1] if hw not in DIVIDED and hw not in FOOTWAYS else (False, False),
                          "skip": any(t.get(k) in v for k, v in self.skip.get(hw, {}).items()),
                          "bridge": t.get("bridge") not in (None, "no"), "paved": paved, "ground": ground, "maxheight": t.get("maxheight"),
                          "tunnel": hw not in DIVIDED and t.get("tunnel") == "yes"})


def _untold_lanes(ways: list) -> None:
    """Einbahnstraße ohne Spurzahl, in die genau eine andere übergeht und die selbst nur in Einbahnstraßen übergeht (Verbindungsstück, Umleitung): Sie hat so viele Spuren,
    wie ankommen und weitergehen."""
    at = collections.defaultdict(list)
    for w in ways:
        if TYPES[w["type"]].drive:
            for ref in set(w["refs"]):
                at[ref].append(w)
    for w in ways:
        if w["told"] or not w["oneway"] or w["ring"] or w["highway"] in DIVIDED or not w["paved"]:
            continue
        before, after = ([o for o in at[w["refs"][k]] if o is not w] for k in (0, -1))
        if len(before) == 1 and after and all(o["oneway"] and not o["ring"] for o in before + after) and before[0]["refs"][-1] == w["refs"][0] \
                and all(o["refs"][0] == w["refs"][-1] for o in after) and before[0]["told"] and all(o["told"] for o in after):
            count = min(before[0]["count"], sum(o["count"] for o in after))
            if count > w["count"] and before[0]["highway"] not in DIVIDED:
                w.update(count=count, lanes=min(count, 2), type=type_of(w["highway"], min(count, 2), True), wide=type_of(w["highway"], count, True))
                if before[0]["highway"] == w["highway"] and not w["ref"]:        # dieselbe Straße: Ihre Linie läuft in einem Zug durch
                    w["ref"] = before[0]["ref"]


def _unstubbed(ways: list) -> list:
    """Doppelt gezeichnete Wegenden: Haben zwei Wege dasselbe kurze letzte Stück zu einem Knoten, an dem sonst nichts liegt, gehört es zu keinem
    von beiden; sie gehen schon am Knoten davor ineinander über."""
    used, ends = {}, {}
    for w in ways:
        for ref in set(w["refs"]):
            used[ref] = used.get(ref, 0) + 1
        for end, inner in ((0, 1), (-1, -2)) if len(w["refs"]) > 2 else ():
            ends.setdefault((w["refs"][end], w["refs"][inner]), []).append((w, end))
    for (ref, _), pair in ends.items():
        if len(pair) == 2 and used[ref] == 2 and np.hypot(*(pair[0][0]["p"][pair[0][1]] - pair[0][0]["p"][1 if pair[0][1] == 0 else -2])) < STUB:
            for w, end in pair:
                keep = slice(1, None) if end == 0 else slice(None, -1)
                w["refs"], w["p"], w["ll"] = w["refs"][keep], w["p"][keep], w["ll"][keep]
    return ways


def _carried(ways: list) -> None:
    """Brücken von Fuß- und Radwegen, die am Ende einer Straße beginnen und sie fortsetzen, werden wie der Überbau, den sie ohnehin bekommen, eine schmale
    Straße: So gehen beide mit einem Prefab ineinander über, in Höhe, Breite und Belag."""
    ends: dict = {}
    for w in ways:
        for ref in {w["refs"][0], w["refs"][-1]}:
            ends.setdefault(ref, []).append(w)
    inside = {r for w in ways for r in w["refs"][1:-1]}
    for w in ways:
        deck = TYPES[w["type"]].deck
        if w["bridge"] and deck and any(len(ends[r]) == 2 and r not in inside and any(TYPES[v["type"]].drive for v in ends[r] if v is not w) for r in (w["refs"][0], w["refs"][-1])):
            w["type"] = w["wide"] = deck
            w["landings"] = [w["p"][k] for k, r in ((0, w["refs"][0]), (-1, w["refs"][-1])) if not any(TYPES[v["type"]].drive for v in ends[r] if v is not w)]


def _chains(ways: list) -> list:
    """Wege zu durchgehenden Straßen verbinden: Ende = Anfang, dort kein anderer Weg, gleiche Klasse, Nummer und Spurzahl."""
    first, last = {}, {}
    for w in ways:
        first.setdefault(w["refs"][0], []).append(w)
        last.setdefault(w["refs"][-1], []).append(w)

    def follower(w):
        out, into = first.get(w["refs"][-1], []), last[w["refs"][-1]]
        same = len(out) == 1 and len(into) == 1 and out[0] is not w and \
            all(out[0][k] == w[k] for k in ("highway", "ref", "lanes")) and TYPES[out[0]["type"]].drive == TYPES[w["type"]].drive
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
    n = int(round(s[-1] / min(STEP, wave / 6))) + 1        # dicht genug für die Welle, sonst schlingert die Kurve zwischen nahen Punkten
    if len(p) < 3 or n < 5:
        n = max(2, int(round(s[-1] / STEP)) + 1)
        at = s / s[-1] * (n - 1)
        return np.column_stack([np.interp(np.arange(n), at, p[:, k]) for k in (0, 1)]), at
    at = s / s[-1] * (n - 1)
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


def _clip(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, bounds) -> list:
    """Teile der Linie im Kartengebiet (ohne Rand): (Punkte, Abschnitte, OSM-Knoten, −1 am Rand)."""
    x0, z0, x1, z1 = bounds
    lo, hi = np.array([x0, z0]) + MAP_EDGE, np.array([x1, z1]) - MAP_EDGE
    res, pts, part, ids = [], [], [], []
    for a, b, g, ra, rb in zip(p[:-1], p[1:], seg, refs[:-1], refs[1:]):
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
                ids.append(ra if t0 == 0 else -1)
            pts.append(a + t1 * d)
            ids.append(rb if t1 == 1 else -1)
            part.append(g)
        if (t0 >= t1 or t1 < 1.0) and pts:
            res.append((np.array(pts), np.array(part), np.array(ids)))
            pts, part, ids = [], [], []
    if pts:
        res.append((np.array(pts), np.array(part), np.array(ids)))
    return res


def _grid_heights(grid: dict, p: np.ndarray) -> np.ndarray:
    g = np.asarray(grid["heights"]).reshape(grid["nz"], grid["nx"])
    fx = np.clip((p[:, 0] - grid["origin"][0]) / grid["cell"], 0, grid["nx"] - 1.001)
    fz = np.clip((p[:, 1] - grid["origin"][1]) / grid["cell"], 0, grid["nz"] - 1.001)
    i, j = fx.astype(int), fz.astype(int)
    u, v = fx - i, fz - j
    return (g[j, i] * (1 - u) + g[j, i + 1] * u) * (1 - v) + (g[j + 1, i] * (1 - u) + g[j + 1, i + 1] * u) * v


def road_heights(q: np.ndarray, bridges: list, dem, grid: dict, profile, wave: float = 150.0, others: list = (),
                 pins: np.ndarray | None = None, tunnels: list = ()) -> np.ndarray:
    """Fahrbahnhöhen an den Punkten der Linie. Geländemodelle direkt unter ihr (das Raster der Karte verwischt Dämme und
    Einschnitte), Oberflächenmodelle über das gefilterte Raster. ``wave``: Glättung (Echtmeter).

    ``others``: Kreuzungen mit schon gebauten Straßen in anderer Höhe: (Abstand der Punkte zu ihr, Halbmesser der Zone,
    Grenze, ob darunter). In der Zone gilt die Grenze, davor und dahinter eine Rampe mit ``GRADE``. Unter der anderen
    Straße zeigt das Geländemodell deren Damm, die Höhe dort folgt deshalb aus beiden Seiten.

    ``tunnels``: dort zeigt das Geländemodell den Berg darüber, die Höhe folgt aus beiden Enden; beginnt die Straße mit dem Tunnel, aus dem
    Gelände vor dem Portal.

    ``pins``: vorgegebene Höhen (sonst NaN), wo die Straße an eine gebaute stößt oder sie auf gleicher Höhe kreuzt."""
    def ground(x):
        y = np.zeros(len(x)) if dem is None else _grid_heights(grid, x)
        if hasattr(dem, "sample_with_kind"):
            fine, dtm = dem.sample_with_kind(np.column_stack([x[:, 0], -x[:, 1]]) * profile.scale_h)
            y = np.where(dtm > 0, dtm * fine / profile.scale_v + (1 - dtm) * y, y)
        return y
    h = ground(q)
    known = np.isfinite(h)
    s = _length(q)
    pins = np.full(len(q), np.nan) if pins is None else pins.copy()
    for k, inner in ((0, 1), (-1, -2)):
        if _in([[a - 0.1, b + 0.1] for a, b in tunnels], s[k]) and np.isnan(pins[k]):
            out = q[k] - q[inner]
            pins[k] = ground(q[[k]] + out / np.hypot(*out) * OUTSIDE / profile.scale_h)[0]
    for spans, reach in ((bridges, BRIDGE_REACH / profile.scale_h), (tunnels, TUNNEL_REACH / profile.scale_h)):
        for a, b in spans:
            known &= (s < a - reach) | (s > b + reach)
    spanned = known.copy()
    for far, half, _, under in others:
        if under and not _in(tunnels, s[int(np.argmin(far))]):       # vor einem Tunnelportal stimmt das Gelände
            known &= far > half + EMBANKMENT_SIDE / profile.scale_h
    weight = np.ones(len(q))
    pinned = np.isfinite(pins)
    if dem is None and not others and not len(tunnels) and not (pinned.any() and np.abs(h[pinned] - pins[pinned]).max() > 1e-6):
        return h
    h[pinned], weight[pinned] = pins[pinned] if pinned.any() else 0.0, 100.0
    known |= pinned
    for k in (0, -1):                                  # sonst liefe das Profil ins Leere (nicht am Kartenrand auf einer Brücke)
        known[k] = spanned[k] or pinned[k]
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


def _runs(mask: np.ndarray) -> list:
    """Zusammenhängende Abschnitte [von, bis] (Punktnummern) der wahren Werte."""
    e = np.flatnonzero(np.diff(np.concatenate([[0], mask.astype(int), [0]])))
    return [[int(a), int(b)] for a, b in zip(e[::2], e[1::2])]


def _around(mask: np.ndarray, k: int) -> np.ndarray:
    """Zusammenhängende wahre Werte um die Stelle k (die selbst immer dazugehört)."""
    res = np.zeros(len(mask), bool)
    res[k] = True
    for a, b in _runs(mask):
        if a <= k + 1 and b >= k:
            res[a:b] = True
    return res


def _level(seg: np.ndarray) -> np.ndarray:
    """Ebene je Abschnitt: 1 auf einer Brücke, −1 im Tunnel, sonst 0."""
    return seg[..., 0] - seg[..., 2]


def _joined(chain: list) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Punkte, Abschnitte (Brücke, Nummer des breiteren Typs oder 0, Tunnel, Nummer des Wegs ab 1) und OSM-Knoten einer Kette von Wegen."""
    p = np.vstack([w["p"] if k == 0 else w["p"][1:] for k, w in enumerate(chain)])
    refs = np.concatenate([w["refs"] if k == 0 else w["refs"][1:] for k, w in enumerate(chain)])
    seg = np.vstack([np.tile([int(w["bridge"]), list(TYPES).index(w["wide"]) + 1 if w["wide"] != w["type"] else 0, int(w["tunnel"]), k + 1], (len(w["p"]) - 1, 1)) for k, w in enumerate(chain)])
    keep = np.append(True, np.hypot(*np.diff(p, axis=0).T) > 0.05)     # doppelte Punkte
    return p[keep], seg[keep[1:]], refs[keep]


def _aligned(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, chain: list, taken: set) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Hat eine Einbahnstraße vor einer Kreuzung Linksabbiegespuren (``turn:lanes``), liegen ihre durchgehenden Spuren in der Flucht derer davor und dahinter: Die
    Linie läuft in deren Mitte und dafür neben der aus OSM; davor und dahinter kehrt sie auf ``LANE_FADE`` m zu ihr zurück. An Straßen, die schon gebaut sind
    (``taken``: OSM-Knoten), auf Brücken und in Tunneln bleibt alles in der Mitte."""
    if not chain[0]["oneway"] or chain[0]["highway"] in DIVIDED:
        return p, seg, refs
    s, runs = _length(p), []
    for k, w in enumerate(chain, 1):
        on = np.flatnonzero(seg[:, 3] == k)
        if len(on):
            n, turns = len(TYPES[w["wide"]].lanes), w["turns"][0]
            if runs and runs[-1][2] == n and runs[-1][3] == turns:
                runs[-1][1] = on[-1] + 1
            else:
                runs.append([on[0], on[-1] + 1, n, turns])
    found = []
    for i, (a, b, n, turns) in enumerate(runs):
        if not turns or len(turns) != n:
            continue
        left, right = left_only(turns), right_only(turns)
        if left <= right or (n, left - right) not in SIDEWAYS or n - left - right not in {runs[j][2] for j in (i - 1, i + 1) if 0 <= j < len(runs)}:
            continue
        near = (s > s[a] - LANE_FADE) & (s < s[b] + LANE_FADE)
        if taken & set(refs[near].tolist()) or seg[near[1:] & near[:-1]][:, [0, 2]].any() or found and found[-1][2] != left - right and s[a] - found[-1][1] < 15:
            continue
        found.append((s[a], s[b], left - right))
        seg = seg.copy()
        seg[a:b, 1] = list(TYPES).index(SIDEWAYS[n, left - right]) + 1
    if not found:
        return p, seg, refs

    def side(at):
        """Versatz nach rechts: auf den Abschnitten fest, dazwischen sanft von einem zum nächsten."""
        knots = []
        for (_, b, k), (c, _, m) in zip([(0, -np.inf, 0), *found], [*found, (np.inf, 0, 0)]):
            if c - b > 2 * LANE_FADE:
                knots += [(b, k), (b + LANE_FADE, 0), (c - LANE_FADE, 0), (c, m)]
            else:
                knots += [(b, k), (c, m)]
        knots = [(x, v) for x, v in knots if np.isfinite(x)]
        res = np.full(len(at), 2.25 * knots[0][1])
        for (x, v), (y, w) in zip(knots, knots[1:]):
            u = np.clip((at - x) / max(y - x, 1e-6), 0, 1)
            res += 2.25 * (w - v) * u * u * (3 - 2 * u)
        return res
    more = np.arange(5.0, s[-1] - 2, 5.0)                         # Zwischenpunkte, damit die Linie dem Versatz folgt
    more = more[np.abs(more[:, None] - s).min(axis=1) > 1.0] if len(more) else more
    order = np.argsort(np.concatenate([s, more]), kind="stable")
    at = np.concatenate([s, more])[order]
    q = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
    d = np.gradient(q, axis=0)
    d /= np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    seg = seg[np.clip(np.searchsorted(s, (at[1:] + at[:-1]) / 2) - 1, 0, len(seg) - 1)]
    return q + right_of(d) * side(at)[:, None], seg, np.concatenate([refs, -10**9 - 1000 * int(refs[0]) - np.arange(len(more))])[order]       # eigene Nummern: Keine andere Straße teilt diese Punkte


def _mouths(ways: list, chains: list, scale: float) -> dict:
    """OSM-Knoten, an denen eine einzige Straße endet und nur ein Weg daran vorbeiläuft: {Knoten: (Richtung des Wegs dort, seine Fläche)}. Dort läuft der
    Weg durch, und die Straße liegt auf seinem Bankett auf."""
    roads, arms, res = {}, {}, {}
    for w in ways:
        for i, ref in enumerate(w["refs"]):
            out = [w["p"][k] for k in (i - 1, i + 1) if 0 <= k < len(w["refs"])]
            if TYPES[w["type"]].drive:
                roads[int(ref)] = roads.get(int(ref), 0) + len(out)
            else:
                arms.setdefault(int(ref), []).extend((q, w["p"][i], TYPES[w["type"]].left, w["bridge"] or w["tunnel"]) for q in out)
    for ref, a in arms.items():
        if roads.get(ref) != 1 or len(a) != 2 or any(up for *_, up in a):
            continue
        d, e = ((q - p) / max(np.hypot(*(q - p)), 1e-9) for q, p, *_ in a)
        if d @ e < -0.3:
            line, way = np.array([a[0][0], a[0][1], a[1][0]]), (d - e) / np.hypot(*(d - e))
            for chain in chains:                              # so, wie er gebaut wird: in Knicken läuft er neben seinen OSM-Punkten
                if TYPES[chain[0]["type"]].drive or not any(ref in w["refs"] for w in chain):
                    continue
                p, seg, refs = _joined(chain)
                part = next((q for q, _, ids in _parts(p, seg, refs) if ref in ids[1:-1]), None)
                if part is not None:
                    fine = Curve(smooth_line(part, WAVES.get(chain[0]["highway"], WAVES["else"])[0] / scale)[0])
                    x, t = fine.at(np.arange(0, fine.total, 0.5))
                    far = np.hypot(*(x - a[0][1]).T)
                    k = int(far.argmin())
                    line, way = x[far < 30], t[k] / np.hypot(*t[k])
            res[ref] = way, shapely.LineString(line).buffer(a[0][2] - 0.1, join_style="mitre")      # etwas schmaler: kein Spalt zwischen beiden
    return res


def _onto_path(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, mouths: dict) -> set:
    """Knoten an den Enden einer Straße, an denen ein Weg durchläuft (:func:`_mouths`)."""
    found = set()
    for k, n in ((0, 1), (-1, -2)):
        if int(refs[k]) in mouths and not seg[k, 0] and not seg[k, 2]:
            way, d = mouths[int(refs[k])][0], p[n] - p[k]
            if abs(d[0] * way[1] - d[1] * way[0]) > MEETS * np.hypot(*d):          # sonst läuft sie eher an ihm entlang
                found.add(int(refs[k]))
    return found


def _parts(p: np.ndarray, seg: np.ndarray, refs: np.ndarray) -> list:
    """Teilt eine Straße an Knicken über ``TURN`` und wo sie wieder auf sich selbst trifft (Wendeschleifen): Dahinter beginnt
    eine neue, die an ihr endet wie an einer Kreuzung."""
    d = np.diff(p, axis=0)
    d /= np.hypot(*d.T)[:, None]
    _, first, times = np.unique(refs, return_inverse=True, return_counts=True)
    at = sorted({0, *(np.flatnonzero((d[:-1] * d[1:]).sum(axis=1) < np.cos(np.radians(TURN))) + 1).tolist(),
                 *np.flatnonzero(times[first] > 1).tolist(), len(p) - 1})
    return [(p[a:b + 1], seg[a:b], refs[a:b + 1]) for a, b in zip(at, at[1:])]


def _reversed(w: dict) -> dict:
    return {**w, "refs": w["refs"][::-1], "p": w["p"][::-1], "wide": MIRROR.get(w["wide"], w["wide"]), "turns": w.get("turns", (None, None))[::-1], "walks": w.get("walks", (False, False))[::-1]}


def _straight_chains(ways: list) -> list:
    """Alle Straßen außer Autobahnen verbinden: An jedem Knoten setzt sich eine Straße im geradesten Weg gleicher Klasse,
    Nummer und Bauart fort (höchstens 45° Knick), auch wenn dort andere abzweigen; treffen sich nur zwei, auch um die Ecke.
    Einbahnstraßen nur in Fahrtrichtung."""
    def fits(a, b):
        return a[0] is not b[0] and all(a[0][k] == b[0][k] for k in ("highway", "ref", "oneway", "lanes", "paved", "ground", "closed")) \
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
            chain.append(w if end == 0 else _reversed(w))
            if (w["id"], 1 - end) not in joint:
                break
            w, end = joint[w["id"], 1 - end]
        if chain[0]["oneway"] and end == 1:
            chain = [_reversed(w) for w in reversed(chain)]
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


def _meets(w: dict, r) -> bool:
    """Bilden beide Straßen an einem gemeinsamen OSM-Knoten eine Kreuzung? Auch Betriebszufahrten an der Autobahn, dort aber ohne Verkehr
    (junction_lanes.py)."""
    return not isinstance(r, Area) and TYPES[w["type"]].drive and TYPES[r.road["type"]].drive


def _paths(w: dict, r) -> bool:
    """Sind beide Wege, auf denen niemand fährt? Dann endet der später gebaute an der Kante des anderen."""
    return isinstance(r, Street) and not TYPES[w["type"]].drive and not TYPES[r.road["type"]].drive


def _snapped(p: np.ndarray, refs: np.ndarray, way: dict, built: list) -> np.ndarray:
    """Gemeinsame Knoten auf die glatte Linie der schon gebauten Straße legen."""
    p = p.copy()
    for i, ref in enumerate(refs):
        r = next((r for r in built if int(ref) in r.refs and (_meets(way, r) or _paths(way, r))), None)
        if r is not None:
            p[i] = r.at(r.refs[int(ref)][0])[0][0, [0, 2]]
    return p


def _pieces(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, way: dict, built: list, least: float = MIN_ROAD) -> list:
    """Teile einer Straße neben den Flächen der schon gebauten (wichtigeren): (Punkte, Abschnitte, OSM-Knoten, Höhen an beiden
    Enden, und ob ein Weg dort auf eine Fahrbahn trifft).

    Wo sie sich in einer Kreuzung treffen (:func:`_meets`), läuft sie durch; nur wo sie dahinter lange dicht neben der anderen bleibt, entfällt sie.
    Sonst endet sie an einem gemeinsamen OSM-Knoten dort, wo ihre Fläche die andere samt Bankett berührt. Ohne gemeinsamen
    Knoten liegt eine von beiden auf einer Brücke oder im Tunnel, oder sie sind sich in OSM näher als ihre Vorlagen breit sind: Dann
    entfällt sie, wo sich die Fahrbahnen außerhalb einer Kreuzung überdecken. Teile unter ``least`` Metern entfallen."""
    s = _length(p)
    at = np.linspace(0, s[-1], max(2, int(s[-1] / SAMPLE) + 1))
    x = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
    d = np.gradient(x, axis=0)
    n = right_of(d)
    off = _level(seg[np.clip(np.searchsorted(s, at, side="right") - 1, 0, len(seg) - 1)]) != 0       # auf einer Brücke oder im Tunnel
    step = s[-1] / (len(at) - 1)
    cut = np.full(len(at), -1)
    t = TYPES[way["type"]]
    near = [k for k, r in enumerate(built) if r.touches(p, t.half + 1)]
    meeting = s[[any(int(ref) in built[k].refs and _meets(way, built[k]) for k in near) for ref in refs]]

    def cover(r, rim, margin):
        on = [r.on(x + w * n, margin) for w in (-t.left - rim, 0.0, t.right + rim)]
        return np.any([o[0] for o in on], axis=0), on

    def joined(i, by):
        """Ende einer anderen Straße (Ort, Höhe), das diese hier fortsetzt: Beide schließen lückenlos aneinander an. Wege dürfen dort auch abknicken."""
        straight, aside = (0.8, 1.0) if t.drive else (0.2, 3.5)
        out = d[i] / max(np.hypot(*d[i]), 1e-9) * (1 if i > len(x) / 2 else -1)
        for r in ([built[by]] if by is not None else [built[k] for k in near]):
            for k, sign in ((0, 1), (-1, -1)) if isinstance(r, Street) else ():
                v = r.x[k] - x[i]
                if np.hypot(*v) < JOIN and out @ r.dir[k] * sign > straight and abs(v[0] * out[1] - v[1] * out[0]) < aside:
                    return r.x[k], float(r.y[k])
        return None, None

    def to_edge(r, on, a, b, here):
        """Wo ein Weg auf der Fahrbahn der anderen Straße liegt: bis an ihre Kante (den Rest macht :func:`_square`)."""
        rim = 1.0 if isinstance(r, Area) else r.road["rim"]
        on = r.on(x[a:b], -rim)[0]
        runs = [(i, j) for i, j in _runs(on) if (here > at[a + i] - 1).any() and (here < at[a + j - 1] + 1).any()]
        if not runs:
            return a, b
        i, j = runs[0][0], runs[-1][1]
        edge = np.any([r.on(x[a:b] + w * n[a:b], -rim)[0] for w in (-t.left, t.right)], axis=0)
        return a + (i if a > 0 and edge[:i].sum() * step < ALONG else 0), a + j if b < len(x) and edge[j:].sum() * step < ALONG else b

    through = set()                                  # Straßenenden, unter denen dieser Weg durchläuft
    if not t.drive:
        through = {ref for k in near if isinstance(built[k], Street) for ref in built[k].road["mouths"]}
    crossed = np.zeros(len(at), bool)
    shared: set = set()                              # Knoten, die dieser Weg mit einer Straße teilt
    if not t.drive:
        for r in (built[k] for k in near):
            if isinstance(r, Area):
                crossed |= r.on(x)[0]
            else:
                shared |= set(r.refs)
    for k in near:
        r = built[k]
        wide, on = cover(r, t.rim, 0.3)
        if not wide.any():
            continue
        tight = None
        joints = s[[int(ref) in r.refs for ref in refs]]
        if not t.drive and isinstance(r, Area):
            joints = s[[int(ref) in r.refs or int(ref) in shared and inside for ref, inside in zip(refs, r.on(p)[0])]]
        for a, b in _runs(wide):
            reach = r.half + t.half + 5
            here = joints[(joints > at[a] - reach) & (joints < at[b - 1] + reach)]
            if len(here) and _meets(way, r):
                # Rampen laufen lange neben ihrer Fahrbahn her, auch Richtungsfahrbahnen trennen sich langsam
                far = np.inf if way["highway"].endswith("_link") else SPLIT if way["oneway"] and r.road["oneway"] else PARALLEL
                if at[b - 1] - here[-1] > far:
                    cut[a:b][at[a:b] > here[-1]] = k
                if here[0] - at[a] > far:
                    cut[a:b][at[a:b] < here[0]] = k
                continue
            if len(here):
                if through and all(int(refs[int(np.abs(s - v).argmin())]) in through for v in here):
                    continue
                if t.drive:
                    cut[a:b] = k
                else:                               # Wege laufen über das Bankett bis an die Fahrbahn; in einer Kreuzung zählt deren Form, nicht die der Straßen
                    a, b = to_edge(r, on, a, b, here)
                    cut[a:b][~crossed[a:b] | isinstance(r, Area)] = k
                continue
            other = np.concatenate([r.level[i[a:b][o[a:b]]] for o, i in on]) != 0
            if other.all() != off[a:b].all():
                continue
            if other.any() or off[a:b].any():
                j = np.concatenate([i[a:b][o[a:b]] for o, i in on])
                if hits(r.x[max(0, j.min() - 1):j.max() + 2], x[max(0, a - 1):b + 1]):
                    continue
            if tight is None:
                tight = cover(r, 0.0, -SHOULDER)[0]
            for i, j in _runs(tight[a:b]):
                i, j = a + i, a + j
                # nahe einer Kreuzung mit einer dritten Straße liegen alle in deren Fläche
                if not (np.abs(meeting[:, None] - at[[i, j - 1]]).max(axis=1) < PARALLEL).any():
                    cut[i:j] = k
    res = []
    for a, b in _runs(cut < 0):
        if (b - 1 - a) * step < least:
            continue
        ends, meet, onto = [], [], []
        for i, by in ((a, cut[a - 1] if a else -1), (b - 1, cut[b] if b < len(cut) else -1)):
            y = None
            own = refs[0 if i == 0 else -1] if i in (0, len(x) - 1) else -1
            crossing = by < 0 and any(int(own) in built[k].refs and _meets(way, built[k]) for k in near)
            if by >= 0:
                y = float(built[by].y[built[by].tree.query(x[i])[1]]) + (0.0 if t.drive else LIFT)
            elif i in (0, len(x) - 1) and not crossing:                 # geht hier in eine andere über
                far = [(*built[k].tree.query(x[i]), k) for k in near]
                if far and min(far)[0] < 2:
                    _, j, k = min(far)
                    y = float(built[k].y[j])
            to, level = (None, None) if crossing or by < 0 and int(own) in through else joined(i, by if by >= 0 else None)
            ends.append(y if level is None else level)
            meet.append(to)
            onto.append(by >= 0 and to is None and not t.drive)
        u, v = at[a], at[b - 1]
        inner = np.flatnonzero((s > u + 0.05) & (s < v - 0.05))
        q = np.concatenate([[u], s[inner], [v]])
        part = seg[np.clip(np.searchsorted(s, (q[1:] + q[:-1]) / 2) - 1, 0, len(seg) - 1)]
        line = np.column_stack([np.interp(q, s, p[:, k]) for k in (0, 1)])
        ids = np.array([refs[0] if a == 0 else -1, *refs[inner], refs[-1] if b == len(x) else -1])
        for k, to in zip((0, -1), meet):
            if to is not None:
                line[k] = to
        res.append((line, part, ids, tuple(ends), onto))
    return res


def _beside_road(line: np.ndarray, t, built: list, moves: tuple) -> np.ndarray:
    """Weg neben einer Fahrbahn so weit abgerückt, dass auch sein Bankett nicht auf ihr liegt; ``moves``: Darf sich der Anfang, das Ende bewegen?"""
    s = _length(line)
    d = np.gradient(line, axis=0)
    d = d / np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    n, push, half = right_of(d), np.zeros(len(line)), max(t.left, t.right) + t.rim
    inside = np.zeros(len(line), bool)
    for r in [r for r in built if r.touches(line, half)]:
        if isinstance(r, Area):
            inside |= r.on(line)[0]
            asphalt, p = r.polygon.buffer(-SHOULDER), shapely.points(line)
            far = shapely.distance(asphalt, p)
            near = shapely.get_coordinates(shapely.line_interpolate_point(shapely.boundary(asphalt), shapely.line_locate_point(shapely.boundary(asphalt), p))) if asphalt.geom_type == "Polygon" else line
            away = ((line - near) * n).sum(axis=1)
            want = np.where((far > 0) & (far < half) & (np.abs(away) > 0.85 * far), (half - far) * np.sign(away), 0.0)
        elif TYPES[r.road["type"]].drive:
            side, along, k = r.aside(line, r.half + half)
            edge = np.where(side > 0, r.right[k], r.left[k]) - r.road["rim"]
            same = (d * r.dir[k]).sum(axis=1)
            near = (k >= 0) & (along < 2 * SAMPLE) & (np.abs(side) > edge) & (np.abs(side) < edge + half) & (np.abs(same) > 0.85) & (r.level[k] == 0) & ~inside
            want = np.where(near, (edge + half - np.abs(side)) * np.sign(side) * np.sign(same), 0.0)
        else:
            continue
        push = np.where(np.abs(want) > np.abs(push), want, push)
    if not push.any():
        return line
    slope = np.abs(s[:, None] - s) * 0.1                            # davor und dahinter läuft es aus
    more = np.maximum(push - slope, 0).max(axis=1) + np.minimum(push + slope, 0).min(axis=1)
    for free, at in zip(moves, (0.0, s[-1])):
        if not free:
            more *= np.clip(np.abs(s - at) / 8, 0, 1)
    return line + n * np.clip(more, -ASIDE, ASIDE)[:, None]


def _paved(built: list, line: np.ndarray):
    """Abfrage, ob Punkte nahe der Linie auf einer Fahrbahn liegen; in einer Kreuzung zählt deren Form, nicht die der Straßen."""
    near = [r for r in built if r.touches(line, 3.0)]
    areas = [(r, r.polygon.buffer(-SHOULDER)) for r in near if isinstance(r, Area)]
    streets = [r for r in near if isinstance(r, Street)]

    def on(q: np.ndarray) -> np.ndarray:
        res, inside = np.zeros(len(q), bool), np.zeros(len(q), bool)
        for r, asphalt in areas:
            inside |= r.on(q)[0]
            res |= shapely.contains_xy(asphalt, q[:, 0], q[:, 1])
        for r in streets:
            over, k = r.on(q, -r.road["rim"])
            res |= over & (r.level[k] == 0) & ~inside
        return res
    return on


def _square(line: np.ndarray, paved, t, over: np.ndarray | None = None) -> np.ndarray:
    """Weg, der (am Ende der Linie) auf eine Fahrbahn stößt: Auf den letzten Metern schwenkt er ein und endet rechtwinklig an ihrer Kante, ohne
    Lücke und ohne auf ihr zu liegen. Eine Vorlage kann nur quer zu ihrer Linie enden. Geht das nicht ganz, weil er zu dicht neben ihr herkommt,
    gilt die beste Lage. ``over``: Richtung des Wegs, auf dem eine Straße endet. Sie darf auf ihm liegen und reicht so weit, dass ihre ganze
    Breite anschließt."""
    s = _length(line)
    d = line[-1] - line[-2]
    d = d / max(np.hypot(*d), 1e-9)
    ray = np.arange(-min(6.0 if over is not None else 3.0, s[-1] / 2), 3.5, 0.02)
    hit = np.flatnonzero(paved(line[-1] + d * ray[:, None]))
    if not len(hit) or hit[0] == 0:
        return line
    edge = line[-1] + d * ray[hit[0]]
    # senkrecht zur Kante: wohin in einem Kreis um die Stelle der Asphalt liegt
    g = np.linspace(-1, 1, 41) * max(1.0, t.left)
    disc = np.stack(np.meshgrid(g, g), -1).reshape(-1, 2)
    disc = disc[np.hypot(*disc.T) <= g[-1]]
    n = disc[paved(edge + disc)].mean(axis=0) if over is None else right_of(over) * (np.sign(right_of(over) @ d) or 1)
    n = n / max(np.hypot(*n), 1e-9)
    turn = float(np.arctan2(d[0] * n[1] - d[1] * n[0], d @ n))
    if abs(turn) > np.radians(75):                                    # läuft fast neben ihr her
        return line
    across = np.linspace(-t.left - t.rim, t.right + t.rim, 15)
    ahead = np.arange(0, 6.0 if over is not None else 2.0, 0.05)
    best = None
    for share in (1.0, 0.75, 0.5, 0.25, 0.0):
        a = turn * share
        e = np.array([d[0] * np.cos(a) - d[1] * np.sin(a), d[0] * np.sin(a) + d[1] * np.cos(a)])
        # so weit zurück, bis der ganze Querschnitt neben der Fahrbahn liegt
        row = (edge - e * np.arange(0, 3.0, 0.02)[:, None])[:, None] + right_of(e) * across[:, None]
        off = ~paved(row.reshape(-1, 2)).reshape(row.shape[:2]).any(axis=1)
        if not off.any():
            continue
        end = edge - e * 0.02 * int(np.argmax(off))
        front = paved((end + right_of(e) * across[1:-1, None] + e * ahead[:, None, None]).reshape(-1, 2)).reshape(len(ahead), -1)
        gap = float(np.where(front.any(axis=0), ahead[front.argmax(axis=0)], ahead[-1]).mean())
        if over is not None:
            if not front.any(axis=0).all():
                continue
            touch = ahead[front.argmax(axis=0)]
            end, gap = end + e * touch.max(), float(touch.max() - touch.mean())
        for swing in (*SWING, 20.0, 26.0) if over is not None else SWING:
            u = max(s[-1] - swing, s[-1] * 0.4)                       # kurze Wege behalten ihren Anfang
            p = np.array([np.interp(u, s, line[:, k]) for k in (0, 1)])
            q = np.array([np.interp(max(u - 0.5, 0), s, line[:, k]) for k in (0, 1)])
            v = (p - q) / max(np.hypot(*(p - q)), 1e-9)
            long = np.hypot(*(end - p))
            # dieselbe Kurve, die das Spiel zwischen zwei Knoten legt
            w = np.linspace(0, 1, max(4, int(long / 0.75)) + 1)[:, None]
            c = (2 * w**3 - 3 * w**2 + 1) * p + (w**3 - 2 * w**2 + w) * v * long + (3 * w**2 - 2 * w**3) * end + (w**3 - w**2) * e * long
            f = np.gradient(c, axis=0)
            bend = np.abs(np.gradient(np.unwrap(np.arctan2(f[:, 1], f[:, 0])))) / np.maximum(np.hypot(*f.T), 1e-9)
            if bend.max() * (max(t.left, t.right) + t.rim) > 0.9:     # innen überschlüge sich das Bankett
                continue
            body = (c[:-1, None] + right_of(f)[:-1, None] * across[:, None]).reshape(-1, 2)
            cost = gap + (20 if over is None else 1) * float(paved(body).mean()) + 0.002 * swing
            if best is None or cost < best[0]:
                best = cost, np.vstack([line[s < u - 0.3], c])
    return line if best is None else best[1]


def _pins(line: np.ndarray, refs: np.ndarray, on: np.ndarray, way: dict, built: list, ends: tuple) -> np.ndarray:
    """Höhen der schon gebauten Straßen, wo die Linie an gemeinsamen Knoten auf ihnen liegt; ``ends``: Höhen an beiden Enden."""
    res = np.full(len(line), np.nan)
    for k, y in zip((0, -1), ends):
        if y is not None:
            res[k] = y
    s = _length(line)
    for r in built:
        at = [on[i] for i, ref in enumerate(refs) if int(ref) in r.refs] if _meets(way, r) else []
        if not at:
            continue
        side, along, k = r.aside(line, r.half)
        rim = r.road["rim"]
        inside = (k >= 0) & (along < 2 * SAMPLE) & (side < r.right[k] - rim) & (side > rim - r.left[k]) & np.isnan(res)
        for v in at:
            i = int(np.abs(s - v).argmin())
            res[i] = float(r.y[max(k[i], 0)]) if np.isnan(res[i]) else res[i]
            for step in (1, -1):
                j = i + step
                while 0 <= j < len(line) and inside[j]:
                    res[j] = r.y[k[j]]
                    j += step
    return res


def _lane_offsets(chains: list) -> dict:
    """Wo sich eine Einbahnstraße teilt oder zwei sich vereinen, verteilen sich die Spuren des Stamms auf die Äste: der linke Ast bekommt
    die linken Spuren, der rechte die rechten, fehlt eine, teilen sie sich die mittlere. Rückgabe: je Knoten und Kette (Nummer in
    ``chains``, kommt an?) die Lage ihrer Mitte rechts der Mitte des Stamms, in ihrer Fahrtrichtung (m). Teilt sich eine Straße mit Gegenverkehr in zwei
    Einbahnstraßen, beginnt jede mit ihrer linken Spur auf der des Stamms, ihre linke Randlinie setzt dessen Mittellinie fort. Hat eine Straße mit
    Gegenverkehr hinter einer Rampe rechts um deren Spuren mehr oder weniger, sind es ihre: Die Rampe setzt sie fort."""
    at: dict = {}
    for c, chain in enumerate(chains):
        for w in chain:
            if not TYPES[w["type"]].drive:
                continue
            for i, ref in enumerate(w["refs"]):
                for k, into in ((i - 1, True), (i + 1, False)):
                    if 0 <= k < len(w["refs"]):
                        at.setdefault(int(ref), []).append((c, into, w, i))
    res: dict = {}

    def away(a, reach=40.0):                     # Punkt des Arms ``reach`` m vom Knoten
        _, into, w, i = a
        q = w["p"][i::-1] if into else w["p"][i:]
        s = _length(q)
        return np.array([np.interp(min(reach, s[-1]), s, q[:, k]) for k in (0, 1)]) - w["p"][i]
    for ref, arms in at.items():
        both = [a for a in arms if not a[2]["oneway"]]
        if len(arms) == 3 and len(both) == 1:
            (trunk,), (come,), (go,) = both, *([[a for a in arms if a[2]["oneway"] and a[1] == into] or [None]][0][:1] for into in (True, False))
            if come is None or go is None or come[0] == go[0] or not TYPES[trunk[2]["wide"]].lines:
                continue
            v = -away(trunk, 20.0)
            v /= max(np.hypot(*v), 1e-9)
            to = [away(a) for a in (come, go)]
            if any(o @ v < np.cos(np.radians(FORK)) * np.hypot(*o) for o in to) or (to[1] - to[0]) @ right_of(v) <= 0:
                continue
            wide = TYPES[trunk[2]["wide"]]
            for c, into, w, _ in (come, go):
                t = TYPES[w["type"]]
                # Spuren des Stamms in dieser Richtung; hat er mehr, beginnt sie auf der ersten neben den Linksabbiegern
                lanes, left = (wide.lanes, -2 * wide.divider / WIDE) if into != trunk[1] else ([-x for x in wide.back], 2 * wide.divider / WIDE)
                res[ref, c, into] = lanes[max(0, min(round(left), len(lanes) - len(t.lanes)))] - t.lanes[0]
            res[ref, trunk[0], trunk[1]] = 0.0
            continue
        if len(arms) == 3 and len(both) == 2:
            ramp, = (a for a in arms if a[2]["oneway"])
            into, own, near = ramp[1], TYPES[ramp[2]["wide"]], np.cos(np.radians(FORK))

            def unit(v):
                return v / max(np.hypot(*v), 1e-9)

            def lanes(a, toward):                # Spuren des Arms zum Knoten hin oder von ihm weg, rechts in Fahrtrichtung
                t = TYPES[a[2]["wide"]]
                return t.lanes if a[1] == toward else [-x for x in t.back]
            for wide, thin in (both, both[::-1]):
                # die Rampe läuft rechts neben dem schmaleren Teil her
                many, few = lanes(wide, not into), lanes(thin, into)
                out, v, through = unit(away(ramp)), unit(away(thin)), unit(-away(wide))
                if len(many) == len(few) + len(own.lanes) and out @ v > near and v @ through > near and out @ right_of(v) * (-1 if into else 1) > 0 \
                        and TYPES[wide[2]["wide"]].lines:
                    res[ref, ramp[0], into] = float(np.mean(many[len(few):]) - np.mean(own.lanes))
                    res[ref, wide[0], wide[1]] = res[ref, thin[0], thin[1]] = 0.0
            continue
        if len(arms) < 3 or both:
            continue
        single = [[a for a in arms if a[1] == into] for into in (True, False)]
        trunk = next((g[0] for g in single if len(g) == 1), None)
        if trunk is None:
            continue
        branches = [a for a in arms if a is not trunk]
        v = away(trunk, 20.0) * (-1 if trunk[1] else 1)          # Fahrtrichtung am Stamm
        v /= max(np.hypot(*v), 1e-9)
        out = [away(a) * (-1 if a[1] else 1) for a in branches]
        if any(o @ v < np.cos(np.radians(FORK)) * np.hypot(*o) for o in out):
            continue
        # quer zur Fahrt, in beiden Fahrtrichtungen links nach rechts
        side = [float(away(a) @ right_of(v)) for a in branches]
        order = np.argsort(side)
        lanes = TYPES[trunk[2]["wide"]].lanes
        for rank, i in enumerate(order):
            c, into, w, _ = branches[i]
            n = min(len(TYPES[w["wide"]].lanes), len(lanes))
            first = round((len(lanes) - n) * rank / (len(order) - 1))
            res[ref, c, into] = float(np.mean(lanes[first:first + n]))
        res[ref, trunk[0], trunk[1]] = 0.0
        # die durchlaufende Kette bleibt, wo sie ist
        fixed = next((res[ref, c, into] for c, into, *_ in branches if c == trunk[0]), 0.0)
        for c, into, *_ in branches:
            res[ref, c, into] -= fixed
    return res


def _on_lane(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, chain: int, offsets: dict, built: list) -> tuple:
    """Beide Enden einer Einbahnstraße auf die Spur der schon gebauten legen, die sie fortsetzen: neben ihr bleibt sie auf dieser Spur,
    bis ihre OSM-Linie weiter außen liegt; schließt sie an deren Ende an, wechselt sie auf ``LANE_FADE`` m dorthin."""
    for end in (0, -1):
        key = (int(refs[end]), chain, end == -1)
        if key not in offsets:
            continue
        r, theirs = next(((r, v) for r in built for (ref, c, into), v in offsets.items() if ref == key[0] and c == r.road["chain"] and ref in r.refs), (None, 0))
        if r is None:
            continue
        rel, node = offsets[key] - theirs, r.refs[key[0]][0]
        facing = not r.road["oneway"] and not 1 < node < r.total - 1         # Stamm mit Gegenverkehr, der hier endet
        if end == -1:
            p, seg, refs = p[::-1], seg[::-1], refs[::-1]
        way = 1 if (p[1] - p[0]) @ r.at(node)[1][0, [0, 2]] * (-1 if end == -1 else 1) > 0 else -1       # fährt man dort in Richtung ihrer Linie?
        s = _length(p)
        inner = np.arange(5.0, min(s[-1] - 2, 200.0), 5.0)
        inner = inner[np.abs(inner[:, None] - s).min(axis=1) > 1.0] if len(inner) else inner
        at = np.concatenate([s, inner])
        order = np.argsort(at, kind="stable")
        q = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])[order]
        ids = np.concatenate([refs, np.full(len(inner), -1)])[order]
        at = at[order]
        part = seg[np.clip(np.searchsorted(s, (at[1:] + at[:-1]) / 2) - 1, 0, len(seg) - 1)]
        side, along, k = r.aside(q, 60.0)
        beside = (k >= 0) & (along < 2 * SAMPLE)
        if beside[1:4].all() and not facing:
            outside = np.flatnonzero(~beside | (side * np.sign(rel) * way >= abs(rel)) if rel else ~beside | (np.abs(side) > 1.0))
            last = int(outside[outside > 0][0]) if (outside > 0).any() else len(q) - 1
            q[:last] = r.x[k[:last]] + right_of(r.dir[k[:last]]) * rel * way
        else:
            d = np.gradient(q, axis=0) * (-1 if end == -1 else 1)
            q = q + right_of(d) * (rel * np.clip(1 - at / LANE_FADE, 0, 1))[:, None]
        p, seg, refs = (q[::-1], part[::-1], ids[::-1]) if end == -1 else (q, part, ids)
    return p, seg, refs


def _spread(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, way: dict, built: list) -> tuple:
    """Liegen zwei Straßen in OSM enger nebeneinander, als ihre Vorlagen breit sind (Richtungsfahrbahnen in der Stadt: Die Spuren des Spiels
    messen 4,5 m), rückt die später gebaute so weit ab, dass beide mit ihren rechten Banketten Platz haben. An gemeinsamen Knoten bleibt sie."""
    s, t = _length(p), TYPES[way["type"]]
    at = np.linspace(0, s[-1], max(2, int(s[-1] / SAMPLE) + 1))
    x = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
    d = np.gradient(x, axis=0)
    d /= np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    level = _level(seg[np.clip(np.searchsorted(s, at, side="right") - 1, 0, len(seg) - 1)])
    push, fixed = np.zeros((2, len(at))), []                       # nach rechts, nach links
    for r in built:
        if isinstance(r, Area) or not TYPES[r.road["type"]].drive or not r.touches(p, t.half + 1):
            continue
        joints = s[[int(ref) in r.refs for ref in refs]]
        fixed += list(joints)
        side, along, k = r.aside(x, max(r.half, float(r.left.max()), float(r.right.max())) + t.half + 1)
        close, k = (k >= 0) & (along < SAMPLE), np.maximum(k, 0)
        same = (d * r.dir[k]).sum(axis=1)
        right = (side > 0) == (same < 0)                           # die andere liegt rechts
        need = np.where(right, t.right + t.rim, t.left) + np.where(side > 0, r.right[k], r.left[k] - r.road["rim"]) + 0.3
        lack = need - np.abs(side)
        for a, b in _runs(close & (np.abs(same) > 0.94) & (np.abs(side) > 1.5) & (r.level[k] == level) & (lack > 0)):
            reach = r.half + t.half + 5
            here = joints[(joints > at[a] - reach) & (joints < at[b - 1] + reach)]
            # hinter einer Gabelung liegen sie in deren Fläche nebeneinander
            if len(here) and (way["highway"].endswith("_link") or max(at[b - 1] - here[-1], here[0] - at[a]) <= PARALLEL) or lack[a:b].max() > (SPREAD_APART if way["oneway"] and r.road["oneway"] and same[a] < 0 else SPREAD):
                continue
            for z, away in enumerate((~right, right)):
                push[z, a:b] = np.maximum(push[z, a:b], np.where(away, lack, 0)[a:b])
    if not push.any():
        return p, seg, refs
    lead = SLANT * at
    push = np.maximum(np.maximum.accumulate(push + lead, axis=1) - lead, np.maximum.accumulate((push - lead)[:, ::-1], axis=1)[:, ::-1] + lead)
    if fixed:
        push = np.minimum(push, (STEEP if way["oneway"] else SLANT) * np.abs(at[:, None] - np.array(fixed)).min(axis=1))
    net = push[0] - push[1]
    more = np.arange(STEP, s[-1] - 1, STEP)
    more = more[(np.abs(np.interp(more, at, net)) > 0.02) & (np.abs(more[:, None] - s).min(axis=1) > 1.0)]
    new = np.concatenate([s, more])
    order = np.argsort(new, kind="stable")
    new, ids = new[order], np.concatenate([refs, np.full(len(more), -1)])[order]
    part = seg[np.clip(np.searchsorted(s, (new[1:] + new[:-1]) / 2) - 1, 0, len(seg) - 1)]
    q = np.column_stack([np.interp(new, s, p[:, k]) for k in (0, 1)])
    n = right_of(np.column_stack([np.interp(new, at, d[:, k]) for k in (0, 1)]))
    return q + n * np.interp(new, at, net)[:, None], part, ids


def _shown(p: np.ndarray, seg: np.ndarray, refs: np.ndarray, sight: Sight, joints: set, sh: float) -> list:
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
        for i, j in _runs(_level(seg) != 0):           # kein Ende auf oder dicht vor einer Brücke oder einem Tunnel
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
        part = seg[np.clip(np.searchsorted(s, (q[1:] + q[:-1]) / 2) - 1, 0, len(seg) - 1)]
        out.append((np.column_stack([np.interp(q, s, p[:, k]) for k in (0, 1)]), part, np.array([end[0], *refs[inner], end[1]])))
    return out


def _passable(ways: list, dem, grid: dict, profile) -> list:
    """Alle Wege ohne die Tunnel, über denen weder eine Straße noch ein Damm liegt (Durchfahrten unter Häusern), und ohne lange Tunnel."""
    def buried(t) -> bool:
        if _length(t["p"])[-1] * profile.scale_h > LONGEST:
            return False
        lo, hi = t["p"].min(axis=0), t["p"].max(axis=0)
        for w in ways:
            if not w["tunnel"] and not set(w["refs"]) & set(t["refs"]) and (w["p"].max(axis=0) >= lo).all() and (w["p"].min(axis=0) <= hi).all() and hits(t["p"], w["p"]):
                return True
        if grid is None:
            return False
        s = _length(t["p"])
        q = np.column_stack([np.interp(np.linspace(0, s[-1], 9), s, t["p"][:, k]) for k in (0, 1)])
        h = road_heights(q, [], dem, grid, profile, wave=0.01)
        return bool(h[3:6].min() > max(h[0], h[-1]) + EARTH / profile.scale_v)
    return [w for w in ways if not w["tunnel"] or buried(w)]


def _below(ways: list, chains: list) -> list:
    """Wege, die unter einer Brücke der ``chains`` hindurchführen."""
    decks = [w["p"] for c in chains for w in c if w["bridge"]]
    return [w for w in ways if not w["bridge"] and any(
        (w["p"].max(axis=0) >= d.min(axis=0)).all() and (w["p"].min(axis=0) <= d.max(axis=0)).all() and hits(d, w["p"]) for d in decks)]


def _apart(q: np.ndarray, line: np.ndarray) -> np.ndarray:
    """Abstand jedes Punkts zu den Punkten einer Linie."""
    from scipy.spatial import cKDTree
    return cKDTree(line).query(q)[0]


def _beside(line: np.ndarray, h: np.ndarray, bridges: list, tunnels: list, half: float, others: list, built: list, profile, held=(False, False)) -> np.ndarray:
    """Dicht neben einer wichtigeren Straße ist kein Platz für eine Böschung: Der Höhenunterschied ist dort höchstens so groß
    wie der Abstand der Ränder (und ``STEP_BESIDE``), die Änderung läuft davor und dahinter mit ``GRADE`` aus. Vor einem Tunnel nicht:
    Dort steht eine Stirnwand. ``held``: Am Anfang bzw. Ende schließt eine Brücke an, dort bleibt die Straße oben."""
    s, sh, sv = _length(line), profile.scale_h, profile.scale_v
    apart = np.zeros(len(line), bool)                  # in zwei Ebenen
    for a, b in bridges:
        apart |= (s >= a) & (s <= b)
    for a, b in tunnels:
        apart |= (s >= a - EMBANKMENT_SIDE / sh) & (s <= b + EMBANKMENT_SIDE / sh)
    for p in (r.at(u)[0][0, [0, 2]] for r in built for t in r.road["tunnels"] for u in t):        # schließt an den Tunnel einer anderen an
        if min(np.hypot(*(line[0] - p)), np.hypot(*(line[-1] - p))) < JOIN:
            apart |= np.hypot(*(line - p).T) < EMBANKMENT_SIDE / sh
    for end, at in zip(held, (0.0, s[-1])):
        if end:
            apart |= np.abs(s - at) < HELD / sh
    for far, zone, *_ in others:
        apart |= far <= zone + EMBANKMENT_SIDE / sh
    grade = GRADE * sh / sv
    for r in built:
        if not r.touches(line, half + NARROW):
            continue
        d, k = r.tree.query(line)
        gap = np.maximum(d - r.half - half, 0.0)
        on = np.flatnonzero((gap < NARROW) & ~apart & (r.level[k] == 0))
        if not len(on):
            continue
        room = (gap[on] * sh + STEP_BESIDE) / sv
        more = np.clip(h[on], r.y[k[on]] - room, r.y[k[on]] + room) - h[on]
        # nur die Änderung läuft mit GRADE aus, das eigene Gefälle bleibt
        way = grade * np.abs(s[:, None] - s[on])
        h = h + np.minimum(0.0, (np.minimum(more, 0.0) + way).min(axis=1)) + np.maximum(0.0, (np.maximum(more, 0.0) - way).max(axis=1))
    return h


def _under(line: np.ndarray, h: np.ndarray, refs: np.ndarray, on: np.ndarray, built: list) -> np.ndarray:
    """Höhen eines Wegs, der am Ende einer Straße durchläuft: dort knapp unter ihrer Fläche."""
    s = _length(line)
    for r in built:
        for ref, at in zip(refs, on):
            if int(ref) not in r.road["mouths"]:
                continue
            k, n = (0, 1) if r.refs[int(ref)][0] < r.total / 2 else (-1, -2)
            d = r.x[k] - r.x[n]
            d = d / max(np.hypot(*d), 1e-9)
            plane = r.y[k] + (r.y[k] - r.y[n]) / max(np.hypot(*(r.x[k] - r.x[n])), 1e-9) * np.clip((line - r.x[k]) @ d, -UNDER, UNDER) - LIFT
            fade = np.clip(np.where(s < at, at, s[-1] - at) - UNDER, 1.0, FADE)         # an seinen Enden schließt er an etwas anderes an
            u = np.clip((np.abs(s - at) - UNDER) / np.where(fade < FADE, np.maximum(fade - LEVEL, 1.0), FADE), 0, 1)
            part = 1 - np.where(fade < FADE, u, u * u * (3 - 2 * u))                     # auf kurzer Strecke gleichmäßig steigend
            ends = np.where(s < at, h[0], h[-1])
            h = np.where(fade < FADE, plane * part + ends * (1 - part), h + (plane - h) * part)
    return h


def _smooth_joints(paths: list) -> None:
    """Zwei Wege, die Ende an Ende liegen, bekommen dort dieselbe Richtung; sonst klafft an der Außenseite des Knicks ein Keil."""
    at: dict = {}
    for r in paths:
        line = np.array(r["line"])
        for end, p, q in (("start", line[0], line[1]), ("end", line[-1], line[-2])):
            if r[end] is None:
                at.setdefault((r["type"], *np.round(p[[0, 2]], 1)), []).append((r, end, (p - q) / max(np.linalg.norm(p - q), 1e-9)))
    for ends in at.values():
        if len(ends) == 2 and ends[0][0] is not ends[1][0]:
            (_, _, d), (_, _, e) = ends
            if d @ e < 0:                                    # beide zeigen auf den gemeinsamen Punkt, Knicke bis 90°
                way = (d - e) / np.linalg.norm(d - e)
                for (r, end, _), sign in zip(ends, (1, -1)):
                    r[end] = {"direction": [round(float(v), 5) for v in way * sign * (1 if end == "end" else -1)]}


def _in(spans: list, at: float) -> bool:
    return any(a - 1 <= at <= b + 1 for a, b in spans)


def _separated(line: np.ndarray, bridges: list, road: dict, half: float, built: list, sv: float) -> list:
    """Kreuzungen der Linie mit schon gebauten Straßen in anderer Höhe, siehe :func:`road_heights`."""
    s, res = _length(line), []
    for b in built:
        if not b.touches(line, half):
            continue
        r = b.road
        q, y, so = b.p[:, [0, 2]], b.p[:, 1], b.s
        for at in hits(line, q):                   # Stelle auf der anderen Straße
            u = float(np.interp(at, np.arange(len(so)), so))
            x = np.array([np.interp(u, so, q[:, k]) for k in (0, 1)])
            near = np.hypot(*(q - x).T) < 150
            far = _apart(line, q[near])
            v = float(s[np.argmin(np.hypot(*(line - x).T))])
            far = np.where(np.abs(s - v) < 200, far, np.inf)
            # wer liegt oben, und wie viel Platz braucht der untere bis zur Fahrbahn des oberen?
            own_tunnel, other_tunnel = _in(road["tunnels"], v), _in(r["tunnels"], u)
            if own_tunnel or other_tunnel:
                over, low = own_tunnel, way_at((road if own_tunnel else r)["ways"], x)
                room = clearance(low["highway"], low["maxheight"]) + cover(low["highway"])
            elif _in(r["bridges"], u) or _in(bridges, v):
                over = _in(r["bridges"], u)
                low = road if over else r
                room = BODY + clearance(low["highway"], way_at(low["ways"], x)["maxheight"])
            else:
                continue
            zone = r["half"] + max(half, ZONE) + 0.5
            # nur um diese Stelle: Anderswo können beide auf gleicher Höhe nebeneinander liegen oder sich treffen
            k = int(np.argmin(np.hypot(*(line - x).T)))
            far = np.where(_around(far <= zone, k), far, np.maximum(far, zone + 0.01))
            far = np.where(_around(far <= zone + EMBANKMENT_SIDE, k), far, np.inf)
            high = y[near][_around(_apart(q[near], line) < zone, int(np.argmin(np.hypot(*(q[near] - x).T))))]
            res.append((far, zone, float(high.min()) - room / sv if over else float(high.max()) + room / sv, over))
    return res


def road_entries(input_path: str, profile, projector, bounds, dem=None, grid=None, forests=()) -> tuple[list, list, list, dict]:
    """Straßen, Kreuzungen, Baustellen (``roads[]``, ``junctions[]``, ``works[]``) und Zahlen für den Bericht."""
    cfg = getattr(profile, "roads", None) or {}
    stats = {"ways": 0, "roads": 0, "km": {}, "bridges": 0, "tunnels": 0, "crossings": 0, "max_offset_m": {}, "junctions": {}}
    if not cfg.get("enabled"):
        return [], [], [], stats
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
    shut = [w for w in ways if w["works"]]                   # Baustellen zuletzt: Keine andere Straße richtet sich nach ihnen
    _untold_lanes([w for w in ways if not w["works"]])
    ways = _passable(_unstubbed([w for w in ways if not w["works"]]), dem, grid, profile)
    chains = _chains([w for w in ways if w["highway"] in DIVIDED])
    below = {w["id"] for w in _below([w for w in ways if w["skip"]], chains)}
    ways = [w for w in ways if not w["skip"] or w["id"] in below]
    _carried(ways)
    abutments = {int(r): w["id"] for w in ways if w["bridge"] for r in (w["refs"][0], w["refs"][-1])}
    rings, rest = _rings([w for w in ways if w["ring"]])
    for ring in rings:                                       # überall gleich breit, nach der Zahl der Spuren auf dem größten Teil
        sizes = collections.Counter()
        for w in ring:
            sizes[w["lanes"]] += float(_length(w["p"])[-1])
        most = next(w for w in ring if w["lanes"] == sizes.most_common(1)[0][0])
        for w in ring:
            w.update({k: most[k] for k in ("lanes", "type", "wide")})
    others = _straight_chains([w for w in ways if w["highway"] not in DIVIDED and not w["ring"]] + rest)
    lights = signal_nodes(ways, rd.signals, sh)
    count = np.unique(np.concatenate([w["refs"] for w in ways] or [[0]]), return_counts=True)
    joints = set(count[0][count[1] > 1].tolist())
    arms = collections.Counter(int(r) for w in ways if TYPES[w["type"]].drive for k in (slice(1, None), slice(None, -1)) for r in w["refs"][k])
    # befestigte und wichtige zuerst, Zubringer mit Gegenverkehr vor ihren Rampen: Die übrigen richten sich in Lage und Höhe nach ihnen
    others.sort(key=lambda c: (not TYPES[c[0]["type"]].drive, ORDER.index(c[0]["highway"]), c[0]["highway"] in LINKS and c[0]["oneway"], -sum(_length(w["p"])[-1] for w in c)))
    every = chains + rings + others
    passing = _mouths(ways, every, sh)
    offsets = _lane_offsets(every)
    shut = _straight_chains(shut)
    others += shut
    every += shut
    built: list = []
    sites: list = []

    def add(number, q, seg, refs, wave, height, lap=None, square=(), moves=(), mouths={}) -> Street:
        """Straße entlang der OSM-Punkte q bauen; ``square``: Trifft sie am Anfang, am Ende auf eine Fahrbahn? ``moves``: Darf sich das Ende bewegen? ``mouths``: Knoten an
        ihren Enden, an denen ein Weg durchläuft (:func:`_mouths`). ``lap``: Punktnummern der mittleren Runde eines Kreisverkehrs."""
        chain = every[number]
        w = chain[0]
        line, at = smooth_line(q, wave / sh)
        if square and not seg[:, [0, 2]].any():
            line = _beside_road(line, TYPES[w["type"]], [r for r in reversed(built) if r.touches(line, 5.0)], moves)
        flush = [False, False]
        for k in (0, -1):
            under = int(refs[k]) in mouths                    # eine Straße an einem Weg, der an ihrem Ende durchläuft
            if (under or square and square[k]) and not seg[k, 0] and not seg[k, 2]:           # rechtwinklig an die Kante, an der sie endet
                old, way = line[::-1] if k == 0 else line, _length(line)
                if under:
                    along, band = mouths[int(refs[k])]
                    new = _square(old, lambda x: shapely.contains_xy(band, x[:, 0], x[:, 1]), TYPES[w["type"]], along)
                else:
                    new = _square(old, _paved(built, np.vstack([old[-3:], old[-1] + [[4, 4], [-4, -4]]])), TYPES[w["type"]])
                if new is not old:
                    flush[k] = True
                    on_ = np.interp(at, np.arange(len(line)), way)
                    line = new[::-1] if k == 0 else new
                    grown = _length(line)
                    on_ = np.clip(on_ + (grown[-1] - way[-1] if k == 0 else 0), 0, grown[-1])
                    at = np.interp(on_, grown, np.arange(len(line)))
                    at[k] = (0, len(line) - 1)[k]
        s = _length(line)
        on = np.interp(at, np.arange(len(line)), s)
        bridges = [[float(on[a]), float(on[b])] for a, b in _runs(seg[:, 0])]
        for x in [x for c in chain for x in c.get("landings", ())]:       # der schmale Weg stößt an festen Boden in der Breite der Brücke
            for b in bridges:
                if b[1] - b[0] > 4 * LANDING:
                    b[0] += LANDING / sh * (np.hypot(*(line[0] - x)) < 1 and b[0] < 1)
                    b[1] -= LANDING / sh * (np.hypot(*(line[-1] - x)) < 1 and b[1] > s[-1] - 1)
        road = {"chain": number, "osm": [c["id"] for c in chain], "highway": w["highway"], "ref": w["ref"], "type": w["type"], "lanes": w["lanes"], "closed": w["closed"], "works": w["works"],
                "oneway": w["oneway"], "half": TYPES[w["type"]].half, "lights": lights & {int(r) for r in refs}, "mouths": set(mouths), "flush": flush, "rim": TYPES[w["type"]].rim, "ways": chain, "bridges": bridges,
                "tunnels": [[float(on[a]), float(on[b])] for a, b in _runs(seg[:, 2])]}
        h = height(line, bridges, road, refs, on)
        near = np.column_stack([np.interp(at, np.arange(len(line)), line[:, k]) for k in (0, 1)])
        line, i, j = np.column_stack([line[:, 0], h, line[:, 1]]), 0, len(q)
        if lap:
            i, j = lap
            u, v = (int(round(at[k])) for k in lap)
            line, on = line[u:v + 1].copy(), on - s[u]
            line[-1] = line[0]
        road["points"], road["on"] = q[i:j], on[i:j]
        key = w["ref"] or w["highway"]
        stats["max_offset_m"][key] = round(max(stats["max_offset_m"].get(key, 0.0), float(np.hypot(*(near - q)[i:j].T).max()) * sh), 2)
        over = []                                                # Brücken und Tunnel mit Gehweg
        if TYPES[w["type"]].kind == "asphalt" and any(any(c.get("walks", ())) for c in chain):
            total = float(_length(line)[-1])
            own = [[float(on[a]), float(on[b]), *chain[k - 1]["walks"]] for k in np.unique(seg[:, 3]) if k for a, b in _runs(seg[:, 3] == k) if any(chain[k - 1]["walks"])]
            if lap:                                            # nur außen: Auf der Insel geht niemand, auch wenn beide Seiten eingetragen sind
                road["walks"] = [[max(a, 0.0), min(b, total), False, True] for a, b, _, outside in own if outside and a < total - 0.1 and b > 0.1]
            else:
                taken = [*bridges, *road["tunnels"]]
                over = walks.carried(own, taken, [float(x) for ref, x in zip(refs, on) if arms[int(ref)] > 2], CROSSED)
                road["walks"], road["bare"] = walks.spans(walks.through(own, over, total), [x for x in taken if x not in over], total)
        # Zusatzspuren: Abschnitte mit dem breiteren Straßentyp
        types = [[0.0, float(_length(line)[-1]), w["type"]]]
        for a, b, wide in sorted((a, b, list(TYPES)[k - 1]) for k in np.unique(seg[:, 1]) if k for a, b in _runs(seg[:, 1] == k)):
            head = types.pop()
            types += [part for part in ([head[0], float(on[a]), w["type"]], [float(on[a]), float(on[b]), wide], [float(on[b]), head[1], w["type"]]) if part[1] - part[0] > 1]
        types, road["spans"] = (types, []) if lap else plan(types, bridges, road["tunnels"], over)
        road["turns"] = []                                       # Abbiegespuren: [von, bis, (in Richtung, dagegen)]
        for k, c in enumerate(chain):
            for a, b in _runs(seg[:, 3] == k + 1) if any(c.get("turns", ())) and not lap else ():
                last = road["turns"][-1] if road["turns"] else None
                if last and last[2] == c["turns"] and abs(last[1] - on[a]) < 0.5:
                    last[1] = float(on[b])
                else:
                    road["turns"].append([float(on[a]), float(on[b]), c["turns"]])
        road["half"] = max(TYPES[name].half for *_, name in types)
        built.append(Street(road, line, [*zip(refs[i:j], on[i:j])], types, closed=lap is not None))
        return built[-1]

    for number, chain in enumerate(chains):
        p, seg, refs = _joined(chain)
        half = TYPES[chain[0]["type"]].half
        for q, part, ids in _clip(p, seg, refs, bounds) if len(p) > 1 else []:
            q, part, ids = _on_lane(q, part, ids, number, offsets, built)
            add(number, q, part, ids, WAVES["motorway"][0], lambda line, bridges, road, *_: road_heights(
                line, bridges, dem, grid, profile, WAVES["motorway"][1], _separated(line, bridges, road, half, built, profile.scale_v)))
    # Augen auf dem Kernnetz: Autobahnen auf ihrer Fahrbahn, alles andere auf dem Gelände
    eyes = [r.p for r in built]
    for w in ways:
        if w["highway"] in core and w["highway"] not in DIVIDED:
            y = _grid_heights(grid, w["p"]) if grid else np.zeros(len(w["p"]))
            eyes.append(np.column_stack([w["p"][:, 0], y, w["p"][:, 1]]))
    sight = None if cfg["level"] == "L5" else Sight(
        np.vstack([eyes_on(e, sh) for e in eyes]) if eyes else np.zeros((0, 3)), grid, forests, profile, cfg["near_m"], cfg["sight_m"])
    for number, chain in enumerate(rings, len(chains)):
        w = chain[0]
        p, seg, refs = _joined(chain)
        if sight and w["highway"] not in core and not sight.seen(p).any():
            continue
        clipped = _clip(p, seg, refs, bounds)
        if len(p) < 4 or len(clipped) != 1 or len(clipped[0][0]) != len(p):
            continue                                   # vom Kartenrand angeschnitten
        # drei Runden, die mittlere hat keinen Anfang
        q, n = np.vstack([p[:-1], p[:-1], p]), len(p) - 1
        add(number, q, np.vstack([seg * [0, 0, 0, 1]] * 3), np.concatenate([refs[:-1], refs[:-1], refs]), WAVES["else"][0],
            lambda line, bridges, road, *_: road_heights(line, bridges, dem, grid, profile, WAVES["else"][1]), (n, 2 * n))
    out, junctions, streets = [], [], None
    for number, chain in enumerate(others, len(chains) + len(rings)):
        w = chain[0]
        if streets is None and (w["works"] or not TYPES[w["type"]].drive):
            streets = list(built)
            out, junctions = connect_streets(streets, turn_rules(ways, rd.restrictions))
            areas = [(j.pop("area"), j) for j in junctions]
            built += [Area(a, np.array(j["rim"]), j["osm"]) for a, j in areas if not j.get("span")]
            known = len(built)
        wave, wave_h = WAVES.get(w["highway"], WAVES["else"])
        p, seg, refs = _joined(chain)
        if TYPES[w["type"]].drive and len(p) > 1:
            p, seg, refs = _aligned(p, seg, refs, chain, {ref for r in built if isinstance(r, Street) for ref in r.refs})
        half = TYPES[w["type"]].half
        ends_on: set = set()
        if TYPES[w["type"]].drive and len(p) > 1 and not w["works"]:
            ends_on = _onto_path(p, seg, refs, passing)
        parts = _parts(p, seg, refs) if len(p) > 1 else []
        if sight and w["highway"] not in core:
            parts = [q for part in parts for q in _shown(*part, sight, joints, sh)]
        for p, seg, refs in parts:
            done = len(built)
            p = _snapped(p, refs, w, built)
            if w["oneway"]:
                p, seg, refs = _on_lane(p, seg, refs, number, offsets, built)
            if TYPES[w["type"]].drive:
                p, seg, refs = _spread(p, seg, refs, w, built)
            # ein Stück zwischen zwei anderen Straßen bleibt ganz, so kurz es auch ist
            least = min(MIN_ROAD, _length(p)[-1] - 0.1) if TYPES[w["type"]].drive and min(arms[int(refs[0])], arms[int(refs[-1])]) > 1 else MIN_ROAD
            for q0, part0, ids0, y, onto in _pieces(p, seg, refs, w, built[:done], least):
                for q, part, ids in _clip(q0, part0, ids0, bounds):
                    if _length(q)[-1] < least:
                        continue
                    ends = tuple(e if np.hypot(*(q[k] - q0[k])) < 0.1 else None for k, e in zip((0, -1), y))

                    own = {c["id"] for c in chain} | {w["id"]}

                    def height(line, bridges, road, refs, on):
                        others_ = [r for r in built[:done] if isinstance(r, Street)]
                        levels = _separated(line, bridges, road, half, others_, profile.scale_v)
                        h = road_heights(line, bridges, dem, grid, profile, wave_h, levels, _pins(line, refs, on, w, built[:done], ends), road["tunnels"])
                        h = _beside(line, h, bridges, road["tunnels"], half, levels, others_, profile,
                                    [abutments.get(int(refs[k]), w["id"]) not in own for k in (0, -1)])
                        return h if TYPES[w["type"]].drive else _under(line, h, refs, on, others_)
                    square = (False, False) if w["works"] else () if TYPES[w["type"]].drive else [s and e is not None for s, e in zip(onto, ends)]
                    add(number, q, part, ids, wave, height, mouths={k: passing[k] for k in ends_on & {int(ids[0]), int(ids[-1])}}, square=square, moves=[s or ids[k] not in joints for s, k in zip(square, (0, -1))])
                    if w["works"]:
                        sites.append(built.pop())
    if streets is None:
        streets = list(built)
        out, junctions = connect_streets(streets, turn_rules(ways, rd.restrictions))
        known = len(built)
        for j in junctions:
            del j["area"]
    paths = [r.entry(0.0, r.total) for r in built[known:]]
    _smooth_joints(paths)
    closures, equipment = works.build(sites, built)
    paths += closures
    out = sorted(out + paths, key=lambda r: bool(r.get("ghost")))        # der Writer erwartet die Hilfslinien am Ende
    stats["ways"] = len({i for r in out for i in r["osm"]})
    for r in out:
        if r.get("ghost"):
            continue
        key = r["ref"] or r["highway"]
        stats["km"][key] = stats["km"].get(key, 0.0) + _length(np.array(r["line"]))[-1] * sh / 1000
    stats["km"] = {k: round(float(v), 2) for k, v in stats["km"].items()}
    stats["roads"] = sum(not r.get("ghost") for r in out)
    stats["bridges"] = sum(len(r["bridges"]) for r in out)
    for j in junctions:
        stats["junctions"][len(j["nodes"])] = stats["junctions"].get(len(j["nodes"]), 0) + 1
    stats["crossings"] = add_crossings(input_path, out, profile, projector, (lambda p: _grid_heights(grid, p)) if grid else (lambda p: np.zeros(len(p))))
    stats["tunnels"] = place_portals(out, junctions)
    for r in out:
        del r["half"], r["ways"]
    log.info("Straßen: %d (%s), %d Kreuzungen", len(out), ", ".join(f"{k} {v} km" for k, v in stats["km"].items()), len(junctions))
    return out, junctions, equipment, stats
