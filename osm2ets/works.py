# SPDX-License-Identifier: GPL-3.0-or-later
"""Baustellen (``highway=construction``): ein Schotterplanum, auf dem niemand fährt.

Sie sind gesperrt wie jede andere gesperrte Straße (kein Verkehr, keine Route) und mit keiner verbunden: Sie enden kurz vor jeder Straße, an die sie stoßen. Dort
steht quer eine Absperrung, die auch den Spieler aufhält, dahinter stehen Maschinen und Material. Der Writer setzt beides (Works.cs); ``kind`` nennt, was es ist.
"""
from __future__ import annotations

import numpy as np

from .road_types import TYPES

CLASSES = {"A": "trunk", "B": "primary", "St": "secondary", "S": "secondary", "L": "secondary", "K": "tertiary"}      # Anfang der Straßennummer
CLEAR, BESIDE = 1.0, 1.0      # so weit steht die Absperrung hinter dem Bankett der anderen Straße, so weit ragt sie neben die eigene (m)
SHORT = 12.0                  # kürzere Stücke zwischen zwei Straßen entfallen (m)
EVERY, FIRST = 30.0, 14.0     # Abstand der Maschinen und des Materials, mindestens so weit von den Absperrungen (m)
JOINT = 6.0                   # so nah an einem gemeinsamen Knoten dürfen sich zwei Baustellen berühren (m)
OVER = 3.0                    # liegt eine andere Straße so viel höher oder tiefer, kreuzt sie nicht (m)
STAND = ("digger", "pipes", "roller", "cabin", "dumper", "steel", "loader", "planks")


def planned(t) -> str | None:
    """Künftige Klasse eines Wegs im Bau; None, wenn keine Straße daraus wird."""
    kind = t.get("construction") or t.get("construction:highway")
    if not kind or kind in ("yes", "road", "minor", "widening", "highway"):
        ref = (t.get("ref") or "").split(" ")[0].rstrip("0123456789")
        kind = CLASSES.get(ref, "residential" if t.get("name") else "service")
    return {"motorway": "trunk", "motorway_link": "trunk_link"}.get(kind, kind)


def build(sites: list, others: list) -> tuple[list, list]:
    """Abschnitte der Baustellen zwischen den anderen Straßen und Wegen fürs Zwischenformat, dazu ihre Absperrungen und Ausstattung (``works[]``). Die anderen
    behalten Form, Rand und Linien; liegt eine Baustelle ganz auf ihnen, etwa die neue Brücke dicht neben der alten, entfällt sie."""
    roads, res = [], []
    for number, st in enumerate(sites):
        at, across, taken = _taken(st, others, sites[:number])
        osm = st.road["osm"][0]
        ends = {ref for o in sites if o is not st for ref in o.refs}
        onward = [s for ref in set(st.refs) & ends for s in st.refs[ref]]        # dort geht die Baustelle auf einem anderen Weg weiter
        for i, j in np.flatnonzero(np.diff(np.concatenate([[1], taken, [1]]))).reshape(-1, 2):
            a, b, j = at[i], at[j - 1], j - 1
            if b - a < SHORT:
                continue
            roads.append(st.entry(a, b))
            shut = [(k, way) for k, end, tip, way in ((i, a, 0.0, 1), (j, b, st.total, -1)) if not (abs(end - tip) < 0.1 and any(abs(s - tip) < 1 for s in onward))]
            res += [{"osm": osm, "kind": "barrier", "line": np.round(across[k + 2 * way], 3).tolist()} for k, way in shut]
            first, last = a + FIRST, b - FIRST
            n = int((last - first) // EVERY) + 1 if last >= first else 0
            for m, s in enumerate((first + last) / 2 + (np.arange(n) - (n - 1) / 2) * EVERY):
                k = (osm + m) % len(STAND)
                p, d = st.at(np.array([s]))
                res.append({"osm": osm, "kind": STAND[k], "position": np.round(p[0], 3).tolist(),
                            "direction": [round(float(v), 5) for v in d[0] / np.linalg.norm(d[0]) * (-1 if k % 3 else 1)]})
    return roads, res


def _taken(st, others: list, sites: list) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Stellen alle halbe Meter, die Linien dort quer über die Straße, und ob die Baustelle dort eine andere Straße oder
    eine frühere Baustelle berührt; an deren Ende darf sie anschließen."""
    at = np.linspace(0, st.total, max(2, int(st.total / 0.5) + 1))
    across = np.array([_across(st, s) for s in at])
    taken = np.zeros(len(at), bool)
    beside = BESIDE / np.hypot(*(across[0, 1] - across[0, 0])[[0, 2]])
    for o in [*others, *sites]:
        if o.touches(st.x, st.half + 5):
            new = np.zeros(len(at), bool)
            road = getattr(o, "road", None)
            clear = 0.0 if road and not TYPES[road["type"]].drive else CLEAR
            for x in np.linspace(beside, 1 - beside, 7):
                q = across[:, 0] * (1 - x) + across[:, 1] * x
                on, k = o.on(q[:, [0, 2]], clear)
                new |= on & (np.abs(o.y[k] - q[:, 1]) < OVER)
            if road and road.get("works"):
                for s in [s for ref in set(o.refs) & set(st.refs) for s in st.refs[ref]]:
                    new &= np.abs(at - s) > JOINT
            taken |= new
    return at, across, taken


def _across(st, s: float) -> np.ndarray:
    """Linie quer über die Straße und etwas darüber hinaus: linkes und rechtes Ende [x, y, z]."""
    p, d = st.at(np.array([s]))
    d, t = d[0, [0, 2]] / np.hypot(*d[0, [0, 2]]), st.type_at(s)
    return np.array([p[0] + np.array([-d[1], 0, d[0]]) * x for x in (-t.left - BESIDE, t.right + BESIDE)])
