# SPDX-License-Identifier: GPL-3.0-or-later
"""Baustellen (``highway=construction``): ein Schotterplanum, auf dem niemand fährt.

Sie sind gesperrt wie jede andere gesperrte Straße (kein Verkehr, keine Route) und bilden keine Kreuzung: Vor jeder Straße,
an die sie stoßen, schwenken sie ein und schließen rechtwinklig und bündig an deren Kante an. Die Straße behält Form, Rand und Linien. Dort steht quer eine
Absperrung, die auch den Spieler aufhält, dahinter stehen Maschinen und Material. Der Writer setzt beides (Works.cs); ``kind`` nennt, was es ist.
"""
from __future__ import annotations

import numpy as np
import shapely

from .road_types import TYPES

CLASSES = {"A": "trunk", "B": "primary", "St": "secondary", "S": "secondary", "L": "secondary", "K": "tertiary"}      # Anfang der Straßennummer
INSIDE, BESIDE = 2.5, 0.8     # so weit vor dem Ende der Baustelle steht die Absperrung, so weit ragt sie neben sie (m)
SHORT = 12.0                  # kürzere Stücke entfallen (m)
NEAR = 1.5                    # zwei Enden auf demselben OSM-Knoten so nah beieinander setzen einander fort (m)
REACH, SWINGS = 25.0, (8.0, 12.0, 16.0, 22.0, 30.0, 40.0, 55.0, 70.0)        # so weit vom Ende sucht sie die Fahrbahn; auf so vielen Metern schwenkt sie zu ihr ein
TIGHT, LIFT = 0.8, 0.02       # halbe Breite durch engsten Halbmesser höchstens; so viel liegt sie an der Kante über dem Bankett (m)
WIDEST = 60.0                 # so weit vom Ende liegt höchstens die Stelle, an der sie anschließt (m)
AHEAD = 15.0                  # ohne gemeinsamen Knoten nur an eine Straße, die so dicht vor ihr liegt (m)
EVERY, FIRST = 30.0, 14.0     # Abstand der Maschinen und des Materials, mindestens so weit von den Absperrungen (m)
JOINT = 45.0                  # so weit vom Ende liegt höchstens der OSM-Knoten, der sie mit der Straße verbindet (m)
OVER = 3.0                    # liegt eine andere Straße so viel höher oder tiefer, kreuzt sie nicht (m)
STAND = ("digger", "pipes", "roller", "cabin", "silo", "steel", "loader", "planks")


def planned(t) -> str | None:
    """Künftige Klasse eines Wegs im Bau; None, wenn keine Straße daraus wird."""
    kind = t.get("construction") or t.get("construction:highway")
    if not kind or kind in ("yes", "road", "minor", "widening", "highway"):
        ref = (t.get("ref") or "").split(" ")[0].rstrip("0123456789")
        kind = CLASSES.get(ref, "residential" if t.get("name") else "service")
    return {"motorway": "trunk", "motorway_link": "trunk_link"}.get(kind, kind)


def build(sites: list, others: list) -> tuple[list, list]:
    """Abschnitte der Baustellen zwischen den anderen Straßen und Wegen fürs Zwischenformat, dazu ihre Absperrungen und Ausstattung (``works[]``). Die anderen
    behalten Form, Rand und Linien; liegt eine Baustelle ganz auf ihnen, etwa die neue Brücke dicht neben der alten, entfällt sie. Wo eine Baustelle in die andere
    übergeht, steht keine Absperrung."""
    roads, res, done = [], [], []
    for st in sites:
        at, taken = _taken(st, others, done)
        osm = st.road["osm"][0]
        ends = {ref for o in sites if o is not st for ref in o.refs}
        onward = [s for ref in set(st.refs) & ends for s in st.refs[ref]]        # dort geht die Baustelle auf einem anderen Weg weiter
        for i, j in np.flatnonzero(np.diff(np.concatenate([[1], taken, [1]]))).reshape(-1, 2):
            a, b = at[i], at[j - 1]
            if b - a < SHORT:
                continue
            e = st.entry(a, b)
            line, half = np.array(e["line"]), st.type_at((a + b) / 2)
            open_ = []
            for end, tip, way in ((a, 0.0, -1), (b, st.total, 1)):
                line = line[::way]
                last = line[-1]
                if abs(end - tip) < 0.1 and any(np.hypot(*(o[k] - last)[[0, 2]]) < NEAR for o, *_ in done for k in (0, -1)):
                    shut = False                                                 # Ende an Ende
                else:
                    here = {ref for ref, where in st.refs.items() if any(abs(s - end) < JOINT for s in where)}
                    roads_, sites_ = _joined(here, others), [o[:2] for o in done if o[2] & here]
                    reach = WIDEST if roads_ or sites_ or any(abs(s - end) < JOINT for s in onward) else AHEAD
                    on_bridge = any(u - 1 < end < v + 1 for u, v in st.road["bridges"])
                    new, by = (None, None) if on_bridge else _attached(line, half, roads_ if reach == WIDEST else others, sites_, others, done, reach)
                    shut = by != "works" and not (new is None and abs(end - tip) < 0.1 and any(abs(s - tip) < 1 for s in onward))
                    if new is not None:
                        grown = _length(new)[-1] - _length(line)[-1]
                        if way < 0:
                            for span in e["bridges"]:
                                span[:] = [max(0.0, round(v + grown, 2)) for v in span]
                            for span in e["tunnels"]:
                                span.update({k: max(0.0, round(span[k] + grown, 2)) for k in ("from", "to")})
                        d = (new[-1] - new[-2]) / np.linalg.norm(new[-1] - new[-2])
                        line, e["start" if way < 0 else "end"] = new, {"direction": [round(float(v), 5) for v in d * way]}
                open_.append(shut)
                line = line[::way]
            e["line"] = np.round(line, 3).tolist()
            s = _length(line)
            for shut, x in zip(open_, (INSIDE, s[-1] - INSIDE)):
                if shut:
                    res.append({"osm": osm, "kind": "barrier", "line": np.round(_across(line, s, x, half), 3).tolist()})
            first, last = FIRST, s[-1] - FIRST
            n = int((last - first) // EVERY) + 1 if last >= first else 0
            for m, x in enumerate((first + last) / 2 + (np.arange(n) - (n - 1) / 2) * EVERY):
                k = (osm + m) % len(STAND)
                p, d = _at(line, s, x)
                res.append({"osm": osm, "kind": STAND[k], "position": np.round(p, 3).tolist(), "direction": (d * (-1 if k % 3 else 1)).round(5).tolist()})
            roads.append(e)
            done.append((line, half, set(st.refs)))
    return roads, res


def _joined(here: set, others: list) -> list:
    """Straßen an den OSM-Knoten ``here`` samt den Kreuzungen auf ihnen."""
    roads = [o for o in others if getattr(o, "road", None) and here & set(o.refs)]
    return roads + [o for o in others if getattr(o, "road", None) is None and any(set(o.refs) & set(r.refs) for r in roads)]


def _attached(line: np.ndarray, t, roads: list, sites: list, others: list, done: list, reach: float) -> tuple:
    """Linie, die an ihrem Ende zur nächsten Fahrbahn aus ``roads`` oder Baustelle aus ``sites`` einschwenkt und rechtwinklig an deren Kante endet, und woran („road“, „works“); sonst
    (None, None). Keine Stelle darf auf einer Fahrbahn, einem Weg oder einer anderen Baustelle liegen und kein Bogen enger sein, als die Baustelle breit ist."""
    tip, s, half = line[-1, [0, 2]], _length(line), max(t.left, t.right)
    flat = line[:, [0, 2]]
    best = None
    around = shapely.union_all([shape for _, shape, _ in _edges_near(tip, line[-1, 1], others, [o[:2] for o in done], True)] or [shapely.Polygon()]).buffer(-0.1)
    for kind, shape, height in _edges_near(tip, line[-1, 1], roads, sites):
        solid, rim, rest = shape.buffer(-0.02), shapely.boundary(shape), around.difference(shape.buffer(0.3))
        shapely.prepare(solid)
        shapely.prepare(rest)
        along = np.arange(0, rim.length, 0.5)
        edge = shapely.get_coordinates(shapely.line_interpolate_point(rim, along))
        # zur Fläche hin: wo in einem kleinen Kreis der Asphalt liegt
        out = shapely.get_coordinates(shapely.line_interpolate_point(rim, np.minimum(along + 0.5, rim.length))) - shapely.get_coordinates(shapely.line_interpolate_point(rim, np.maximum(along - 0.5, 0)))
        n = np.column_stack([-out[:, 1], out[:, 0]]) / np.maximum(np.hypot(*out.T), 1e-9)[:, None]
        n *= np.where(shapely.contains_xy(shape, *(edge + 0.3 * n).T), 1, -1)[:, None]
        near = np.flatnonzero(np.hypot(*(edge - tip).T) < reach)
        for swing in SWINGS:
            u = s[-1] - swing
            if u < 0.3 * s[-1]:
                break
            p = np.array([np.interp(u, s, flat[:, k]) for k in (0, 1)])
            v = p - np.array([np.interp(u - 0.5, s, flat[:, k]) for k in (0, 1)])
            v /= np.hypot(*v)
            for i in near:
                e, far = n[i], edge[i] - p
                size = float(np.hypot(*far))
                if size < 4 or far @ v < 0.2 * size or e @ v < (-0.1 if reach == WIDEST else 0.3):
                    continue
                cost = float(np.hypot(*(edge[i] - tip))) + 0.15 * swing
                if best is not None and cost >= best[0]:
                    continue
                w = np.linspace(0, 1, max(6, int(size / 0.75)))[:, None]
                c = (2 * w**3 - 3 * w**2 + 1) * p + (w**3 - 2 * w**2 + w) * v * size + (3 * w**2 - 2 * w**3) * edge[i] + (w**3 - w**2) * e * size
                f = np.gradient(c, axis=0)
                turn = np.abs(np.gradient(np.unwrap(np.arctan2(f[:, 1], f[:, 0])))) / np.maximum(np.hypot(*f.T), 1e-9)
                if turn.max() * (half + t.rim) > TIGHT:
                    continue
                side = np.column_stack([-f[:, 1], f[:, 0]]) / np.maximum(np.hypot(*f.T), 1e-9)[:, None]
                side[-1] = -e[1], e[0]
                body = (c[:, None] + side[:, None] * np.linspace(-t.left, t.right, 7)[:, None])
                if shapely.contains_xy(rest, body[..., 0], body[..., 1]).any() or shapely.contains_xy(solid, body[:-2, :, 0], body[:-2, :, 1]).any():
                    continue
                back = 0.0                                           # an einer gekrümmten Kante zurück, bis die ganze Breite neben der Fahrbahn liegt
                while back < 1.0 and shapely.contains_xy(solid, *(body[-1] - e * back).T).any():
                    back += 0.05
                if back >= 1.0:
                    continue
                best = cost, kind, u, np.vstack([c[1:-1], edge[i] - e * back]), height(edge[i])
    if best is None:
        return None, None
    _, kind, u, c, y = best
    keep = s < u - 0.3
    q = np.vstack([flat[keep], [np.interp(u, s, flat[:, k]) for k in (0, 1)], c])
    r = _length(np.column_stack([q[:, 0], np.zeros(len(q)), q[:, 1]]))
    start = float(np.interp(u, s, line[:, 1]))
    w = np.clip((r - u) / max(r[-1] - u, 1e-6), 0, 1)
    h = np.where(r <= u, np.interp(np.minimum(r, u), s, line[:, 1]), start + (y + LIFT - start) * w * w * (3 - 2 * w))
    return np.column_stack([q[:, 0], h, q[:, 1]]), kind


def _edges_near(tip: np.ndarray, y: float, others: list, sites: list, paths: bool = False):
    """Fahrbahnen, mit ``paths`` auch Wege, und frühere Baustellen um einen Punkt: (Art, Fläche, Höhe an einer Stelle)."""
    solid = []
    for o in others:
        road = getattr(o, "road", None)
        if road and not paths and not TYPES[road["type"]].drive or not o.touches(tip[None], WIDEST) or abs(float(o.y[o.tree.query(tip)[1]]) - y) > OVER:
            continue
        if road is None:
            solid.append(o.polygon.buffer(-1.0))
        else:
            near = np.hypot(*(o.x - tip).T) < WIDEST + 15
            near &= o.level == 0
            n = np.column_stack([-o.dir[:, 1], o.dir[:, 0]])
            a, b = o.x - n * (o.left - road["rim"])[:, None], o.x + n * (o.right - road["rim"])[:, None]
            cuts = np.flatnonzero(np.diff(np.concatenate([[0], near, [0]])))
            solid += [shapely.make_valid(shapely.Polygon(np.vstack([a[i:j], b[i:j][::-1]]))) for i, j in cuts.reshape(-1, 2) if j - i > 1]
    flat = [("road", shapely.union_all(solid).buffer(0.1).buffer(-0.1), others)] if solid else []
    for line, t in sites:
        q = shapely.LineString(line[:, [0, 2]])
        if q.distance(shapely.Point(tip)) < WIDEST:
            flat.append(("works", q.buffer((t.left + t.right) / 2, cap_style="flat"), line))
    for kind, shape, source in flat:
        def height(x, source=source, kind=kind):
            if kind == "works":
                return float(source[np.hypot(*(source[:, [0, 2]] - x).T).argmin(), 1])
            near = [o for o in source if o.touches(x[None], 1.0) and o.on(x[None], 0.3)[0][0]]
            return float(np.mean([o.y[o.tree.query(x)[1]] for o in near])) if near else y
        for part in shapely.get_parts(shape):
            if part.geom_type == "Polygon" and part.distance(shapely.Point(tip)) < REACH:
                yield kind, part, height


def _length(line: np.ndarray) -> np.ndarray:
    return np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(line[:, [0, 2]], axis=0).T))])


def _at(line: np.ndarray, s: np.ndarray, x: float) -> tuple[np.ndarray, np.ndarray]:
    """Punkt und Richtung x Meter vom Anfang."""
    p, q = (np.array([np.interp(v, s, line[:, k]) for k in range(3)]) for v in (max(x - 0.5, 0), min(x + 0.5, s[-1])))
    return np.array([np.interp(x, s, line[:, k]) for k in range(3)]), (q - p) / np.linalg.norm(q - p)


def _taken(st, others: list, done: list) -> tuple[np.ndarray, np.ndarray]:
    """Stellen alle halbe Meter, und ob die Baustelle dort auf der Fahrbahn einer anderen Straße, auf einem Weg oder einer früheren Baustelle liegt."""
    at = np.linspace(0, st.total, max(2, int(st.total / 0.5) + 1))
    p, d = st.at(at)
    side = np.column_stack([-d[:, 2], d[:, 0]]) / np.hypot(d[:, 0], d[:, 2])[:, None]
    t = st.type_at(st.total / 2)
    across = [p[:, [0, 2]] + side * x for x in np.linspace(-t.left, t.right, 7)]
    taken = np.zeros(len(at), bool)
    for o in others:
        if o.touches(st.x, st.half + 5):
            margin = -getattr(o, "road", {"rim": 1.0})["rim"]
            for q in across:
                on, k = o.on(q, margin)
                taken |= on & (np.abs(o.y[k] - p[:, 1]) < OVER)
    for line, u, _ in done:
        body = shapely.LineString(line[:, [0, 2]]).buffer((u.left + u.right) / 2 - 0.05, cap_style="flat")
        for q in across:
            taken |= shapely.contains_xy(body, *q.T)
    return at, taken


def _across(line: np.ndarray, s: np.ndarray, x: float, t) -> np.ndarray:
    """Linie quer über die Baustelle und etwas darüber hinaus: linkes und rechtes Ende [x, y, z]."""
    p, d = _at(line, s, x)
    d = d[[0, 2]] / np.hypot(*d[[0, 2]])
    return np.array([p + np.array([-d[1], 0, d[0]]) * v for v in (-t.left - BESIDE, t.right + BESIDE)])
