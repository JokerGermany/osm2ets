# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßen: durchgehende Fahrbahnen, Spurzahl aus placement, glatte Linie, Brücken, Längsprofil, Kartenrand."""
import math

import numpy as np
import pytest

from osm2ets import roads
from osm2ets.pipeline import build
from osm2ets.road_types import BOTH, TYPES
from osm2ets.roads import _beside, closed, smooth_heights, smooth_line, through_lanes
from osm2ets.street import Curve

from .conftest import box, pt, write_osm

BBOX = (*pt(-1000, -500), *pt(1000, 500))


def _build(tmp_path, profile, nodes, ways, level="L5", **kw):
    profile.origin_lonlat = pt(0, 0)
    profile.roads["level"] = level
    ways = list(ways)
    box(nodes, ways, 900, 0, 0, 100, 100, tags={"landuse": "meadow"})
    return build(str(write_osm(tmp_path / "r.osm", nodes, sorted(ways, key=lambda w: w[0]))), profile, bbox=BBOX, **kw)


def test_through_lanes():
    assert [through_lanes(*a) for a in (("2", None), ("3", "right_of:1"), ("4", "middle_of:2"), ("5", "middle_of:2"),
                                        (None, None), ("x", "transition"))] == [2, 2, 3, 3, 2, 2]


def test_ways_join_to_one_road(tmp_path, profile):
    nodes = {k: pt(x, 0) for k, x in enumerate((-600, -300, 0, 100, 160, 300, 600))}
    nodes.update({20: pt(130, -200), 21: pt(130, 200)})
    mw = {"highway": "motorway", "ref": "A 1", "oneway": "yes", "lanes": "2"}
    ways = [(1, [0, 1], mw), (2, [1, 2], {**mw, "lanes": "3", "placement": "right_of:1"}),      # Ausfädelspur teilt die Straße nicht
            (3, [2, 3], mw), (4, [3, 4], {**mw, "bridge": "yes"}), (5, [4, 5], mw),
            (6, [5, 6], {**mw, "lanes": "3"}),                                                  # andere Spurzahl: neue Straße
            (7, [20, 21], {"highway": "secondary"})]
    m = _build(tmp_path, profile, nodes, ways)
    roads = [r for r in m["roads"] if r["ref"] == "A 1"]
    assert [(r["type"], r["lanes"]) for r in roads] == [("motorway2", 2), ("motorway2x", 2), ("motorway2", 2), ("motorway3", 3)]
    assert all(r["osm"] == [1, 2, 3, 4, 5] for r in roads[:3]) and roads[3]["osm"] == [6]
    # wo sich der Querschnitt ändert, liegt ein Prefab mit zwei Armen; die Straßen dazwischen hängen daran
    assert [len(j["nodes"]) for j in m["junctions"]] == [2, 2, 2]
    assert [(r["start"] and r["start"]["junction"], r["end"] and r["end"]["junction"]) for r in roads] == [(None, 0), (0, 1), (1, 2), (2, None)]
    (a, b), = roads[2]["bridges"]
    x0 = roads[2]["line"][0][0]
    assert abs(x0 + a - 100) < 2 and abs(x0 + b - 160) < 2 and not any(r["bridges"] for r in roads if r is not roads[2])


def test_line_is_smooth_and_close():
    rng = np.random.default_rng(1)
    t = np.arange(0, 1.2, 0.04)                                                # Bogen R 800, Punkte alle 32 m
    p = 800 * np.column_stack([np.sin(t), 1 - np.cos(t)]) + rng.normal(0, 0.1, (len(t), 2))
    q, at = smooth_line(p, 100.0)
    near = np.column_stack([np.interp(at, np.arange(len(q)), q[:, k]) for k in (0, 1)])
    assert np.hypot(*(near - p).T).max() < 0.4
    d = np.diff(q, axis=0)
    turn = np.diff(np.unwrap(np.arctan2(d[:, 1], d[:, 0]))) / np.hypot(*d.T).mean()
    assert turn.min() > 1 / 1400 and turn.max() < 1 / 560                      # kein Schlingern


def test_heights_span_unknown_part():
    s = np.arange(0, 1000, 5.0)
    known = (s < 400) | (s > 600)
    h = np.where(known, 0.03 * s, np.nan)
    assert np.abs(smooth_heights(np.where(known, h, 0), known, 150.0) - 0.03 * s).max() < 0.01


def test_road_ends_inside_map(tmp_path, profile):
    nodes = {1: pt(-3000, 0), 2: pt(-100, 0), 3: pt(3000, 10)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3], {"highway": "motorway", "oneway": "-1"})])
    r, = m["roads"]
    x = [q[0] for q in r["line"]]
    x0, x1 = m["stats"]["bounds_game"]["x"]
    assert x[0] > x[-1]                                                        # oneway=-1: Fahrt nach Westen
    assert math.isclose(x[0], x1 - 40, abs_tol=0.2) and math.isclose(x[-1], x0 + 40, abs_tol=0.2)


def test_roads_can_be_switched_off(tmp_path, profile):
    profile.roads["enabled"] = False
    assert _build(tmp_path, profile, {1: pt(0, 0), 2: pt(300, 0)}, [(1, [1, 2], {"highway": "motorway"})])["roads"] == []


def test_bridge_at_map_edge_keeps_its_slope():
    # Brücke bis zum Ende der Linie über einem Tal: Das Profil führt die Neigung davor weiter, statt ins Tal zu fallen
    from osm2ets.roads import road_heights
    q = np.column_stack([np.arange(0, 1000, 5.0), np.zeros(200)])

    class Dem:
        def sample(self, xy):
            return np.where(xy[:, 0] < 600, 0.02 * xy[:, 0], -30.0)

    class P:
        scale_h = scale_v = 1.0

    grid = {"origin": [-10, -10], "cell": 10.0, "nx": 110, "nz": 3, "heights": np.tile(np.where(np.arange(110) * 10 - 10 < 600, 0.02 * (np.arange(110) * 10 - 10), -30), 3).tolist()}
    y = road_heights(q, [[590.0, 995.0]], Dem(), grid, P())
    assert abs(y[-1] - 0.02 * q[-1, 0]) < 1.0


def _by(m, i):
    return [r for r in m["roads"] if i in r["osm"]]


def test_roads_meet_in_a_junction(tmp_path, profile):
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(300, 0), 4: pt(0, 200), 5: pt(0, -200)}
    ways = [(1, [1, 2, 3], {"highway": "secondary"}), (2, [4, 2, 5], {"highway": "residential"}), (3, [6, 7], {"highway": "track"})]
    for gap in (9, 5, 2):                       # Feldweg daneben: Platz genug; rückt ab, bis beide passen; viel zu nah
        nodes.update({6: pt(-300, gap), 7: pt(300, gap)})
        m = _build(tmp_path, profile, nodes, ways)
        j, = [j for j in m["junctions"] if 2 in j["osm"]]
        assert len(j["nodes"]) == 4 and len(_by(m, 1)) == 2 and len(_by(m, 2)) == 2
        for r in _by(m, 2):                     # Rand 6,25 m neben der Mitte, dazu die Ecke
            assert 6.25 <= min(abs(p[2]) for p in r["line"]) < 20
        beside = np.vstack([r["line"] for r in _by(m, 3)]) if gap > 2 else []
        assert bool(_by(m, 3)) == (gap > 2) and (gap == 2 or len(beside) > 80 and np.abs(beside[:, 2] + beside[:, 0] / 30).min() > 8.9)


def test_short_link_joins_two_roads(tmp_path, profile):
    nodes = {1: pt(-200, 0), 2: pt(0, 0), 3: pt(200, 0), 4: pt(-200, 9), 5: pt(0, 9), 6: pt(200, 9), 7: pt(100, 0), 8: pt(100, -9)}
    service = {"highway": "service"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 7, 3], service), (2, [4, 5, 6], service), (3, [2, 5], service), (4, [7, 8], service)])
    j, = m["junctions"]                         # das Stück zwischen beiden Straßen zählt, so kurz es ist; ein ebenso kurzer Stummel nicht
    assert j["osm"] == [2, 5] and len(j["nodes"]) == 4


def test_close_carriageways_move_apart(tmp_path, profile):
    nodes = {1: pt(-400, 0), 2: pt(400, 0), 3: pt(-400, 7.5), 4: pt(400, 7.5)}
    road = {"highway": "secondary", "oneway": "yes", "lanes": "2"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], road), (2, [4, 3], road)])
    (a,), (b,) = _by(m, 1), _by(m, 2)
    gap = [min(math.dist(p, q) for q in a["line"]) for p in b["line"][20:-20]]
    assert 9.5 < min(gap) and max(gap) < 10.5                                 # zwei Fahrbahnen von 9,5 m, in OSM 7,5 m auseinander


def test_ramp_leaves_the_motorway_in_a_junction(tmp_path, profile):
    nodes = {1: pt(-600, 0), 2: pt(-200, 0), 3: pt(600, 0), 4: pt(100, -30), 5: pt(300, -150)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3], {"highway": "motorway", "oneway": "yes"}),
                                          (2, [2, 4, 5], {"highway": "motorway_link", "oneway": "yes"})])
    (r,), (j,) = _by(m, 2), m["junctions"]
    assert r["type"] == "ramp" and r["start"]["junction"] == 0 and len(_by(m, 1)) == 2 and j["osm"] == [2]
    # erst wo Fahrbahnen und Bankette nebeneinander passen, beginnt die Rampe als eigene Straße
    assert 8 + 1 + 3.25 + 1 < min(math.dist(p, r["line"][0]) for p in _by(m, 1)[1]["line"]) < 18
    assert r["line"][0][0] < r["line"][-1][0]                                 # Fahrtrichtung bleibt


def test_underpass_is_a_tunnel(tmp_path, profile):
    nodes = {1: pt(-600, 0), 2: pt(600, 0), 3: pt(20, -300), 4: pt(0, -30), 5: pt(0, 30), 6: pt(20, 300), 7: pt(200, -60), 8: pt(200, -40)}
    low = {"highway": "unclassified"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "motorway", "oneway": "yes"}), (2, [3, 4], low),
                                          (3, [4, 5], {**low, "tunnel": "yes", "layer": "-1"}), (4, [5, 6], low),
                                          (5, [7, 8], {"highway": "service", "tunnel": "yes"})])
    (top,), (r,) = _by(m, 1), _by(m, 3)
    assert not top["bridges"] and not top["tunnels"] and top["crossings"] == []      # oben ändert sich nichts
    assert r["osm"] == [2, 3, 4] and not m["junctions"] and not _by(m, 5)            # durchgehend; ohne etwas darüber entfällt ein Tunnel
    (t,) = r["tunnels"]
    assert t["osm"] == 3 and (t["clear"], t["cover"]) == (4.7, 0.8) and abs(t["to"] - t["from"] - 60) < 1
    p = np.array(r["line"])
    s = np.concatenate([[0], np.cumsum(np.hypot(*np.diff(p[:, [0, 2]], axis=0).T))])
    assert sorted(round(abs(float(np.interp(t[k], s, p[:, 2])))) for k in ("from", "to")) == [30, 30]
    assert max(q[1] for q in r["line"] if abs(q[2]) < 9) < top["line"][0][1] - 5.4


def test_portals_make_room_for_the_road_above(tmp_path, profile):
    # in OSM endet der Tunnel schon unter dem Bankett; quer und schräg (60°)
    for dx in (0, 11.5):
        nodes = {1: pt(-600, 0), 2: pt(600, 0), 3: pt(-dx * 10, -200), 4: pt(-dx * 0.25, -5), 5: pt(dx * 0.25, 5), 6: pt(dx * 10, 200)}
        m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "secondary"}), (2, [3, 4], {"highway": "track", "tracktype": "grade1"}),
                                              (3, [4, 5], {"highway": "track", "tracktype": "grade1", "tunnel": "yes"}), (4, [5, 6], {"highway": "track", "tracktype": "grade1"})])
        (r,) = _by(m, 3)
        (t,) = r["tunnels"]
        p = np.array(r["line"])
        s = np.concatenate([[0], np.cumsum(np.hypot(*np.diff(p[:, [0, 2]], axis=0).T))])
        z = [abs(float(np.interp(t[k], s, p[:, 2]))) for k in ("from", "to")]
        # 5,25 m Fahrbahn, 1 m Bankett und Platz für die Stirnwand, deren Flügel bei schräger Kreuzung weiter hinausreichen
        assert all(6.9 < v < 8 if dx == 0 else 11 < v < 17 for v in z), z


def test_service_road_touches_the_motorway_without_traffic(tmp_path, profile):
    nodes = {1: pt(-600, 0), 2: pt(0, 0), 3: pt(600, 0), 4: pt(10, -30), 5: pt(10, -200), 6: pt(-200, -33), 7: pt(200, -33)}
    for cross in ([], [(3, [6, 4, 7], {"highway": "unclassified"})]):       # mit Querstraße dicht daneben: alles ein Prefab
        m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3], {"highway": "motorway", "oneway": "yes"}),
                                              (2, [2, 4, 5], {"highway": "service", "access": "no"}), *cross])
        j = next(j for j in m["junctions"] if 2 in j["osm"])
        assert len(_by(m, 1)) == 2 and len([n for n in j["nodes"] if m["roads"][n["road"]]["highway"] == "motorway"]) == 2
        if not cross:
            (r,) = _by(m, 2)
            loose = next(r[k] for k in ("start", "end") if r[k])
            assert len(j["nodes"]) == 2 and set(loose) == {"direction"}       # Fläche reicht bis an die Zufahrt, kein Knoten
            (gap,) = [g for n in j["nodes"] for g in n.get("gaps", [])]           # das Gelände spart sie aus
            assert m["roads"][gap["road"]] is r
            v = np.array(j["meshes"]["line"]["vertices"]).reshape(-1, j["meshes"]["line"]["stride"])[:, [0, 2]]
            x = np.sort(v[np.abs(v[:, 1] + j["centre"][2] + 4.3) < 0.3][:, 0])
            assert len(x) and np.diff(x).max() < 1.6                              # Randlinie ohne Unterbrechung
        end = [n for n, x in enumerate(j["nodes"]) if m["roads"][x["road"]]["highway"] == "motorway"]
        own = {(min(a, b), max(a, b)) for a, b in _ways(j)}
        assert tuple(end) in own and not any((a in end) != (b in end) for a, b in own)


def _ways(j):
    """Verbundene Knoten eines Prefabs (Knoten, Knoten)."""
    into = {c: z for z in range(len(j["nodes"])) for c in j["lanes"][z]["in"]}
    out = {c: z for z in range(len(j["nodes"])) for c in j["lanes"][z]["out"]}
    for c, a in into.items():
        seen, todo = set(), [c]
        while todo:
            k = todo.pop()
            if k in seen:
                continue
            seen.add(k)
            if k in out:
                yield a, out[k]
            todo += [x for x in j["curves"][k]["next"] if x >= 0]


def test_roundabout_is_built_round(tmp_path, profile):
    ring = {k: pt(25 * math.cos(k * math.pi / 4), 25 * math.sin(k * math.pi / 4)) for k in range(1, 9)}
    nodes = {**ring, 20: pt(300, 0), 21: pt(-300, 0)}
    tags = {"highway": "secondary", "junction": "roundabout"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3, 4, 5], tags), (2, [5, 6, 7, 8, 1], tags),
                                          (3, [8, 20], {"highway": "secondary"}), (4, [4, 21], {"highway": "secondary"})])
    a, b = _by(m, 1)                                                          # zwei Hälften zwischen den beiden Einmündungen
    assert {(r["start"]["junction"], r["end"]["junction"]) for r in (a, b)} == {(0, 1), (1, 0)} and len(m["junctions"]) == 2
    radius = [math.hypot(p[0], p[2]) for r in (a, b) for p in r["line"]]
    assert 23.4 < min(radius) and max(radius) < 26.5
    for i in (3, 4):
        r, = _by(m, i)
        assert 25 + 5.5 < min(math.hypot(p[0], p[2]) for p in r["line"]) < 45


def test_line_does_not_swing_between_distant_points():
    p = np.array([[0, 0], [100, 0], [100, 100], [0, 100], [0, 20.0]])
    q, _ = smooth_line(p, 15.0)
    assert q[:, 0].max() < 102.5 and q[:, 1].max() < 102.5 and q[:, 0].min() > -2.5


def test_paths_and_change_of_surface(tmp_path, profile):
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(300, 20), 4: pt(-300, 100), 5: pt(300, 100), 6: pt(-300, 200), 7: pt(300, 200)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "track", "tracktype": "grade5"}), (2, [2, 3], {"highway": "service", "service": "driveway"}),
                                          (3, [4, 5], {"highway": "path"}), (4, [6, 7], {"highway": "footway"})])
    (a,), (b,), (c,), (d,) = (_by(m, i) for i in (1, 2, 3, 4))
    assert [r["type"] for r in (a, b, c, d)] == ["earth", "narrow", "trail", "path"]
    j, = m["junctions"]                                                       # der Belag wechselt in einem Prefab mit Bruchkante
    assert len(j["nodes"]) == 2 and all(n["road"] is not None for n in j["nodes"]) and {"asphalt", "earth", "crumble"} <= set(j["meshes"])


def test_path_bridge_goes_on_from_the_road(tmp_path, profile):
    """Ein Fußweg auf einer Brücke setzt den Schotterweg fort: ein Prefab verbindet beide. Der Trampelpfad dahinter schließt auch um die Ecke ohne Lücke an."""
    nodes = {1: pt(-200, 0), 2: pt(-30, 0), 3: pt(30, 0), 4: pt(100, 70), 5: pt(200, 70), 6: pt(0, -200), 7: pt(0, 200)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "track", "tracktype": "grade3", "surface": "gravel"}),
                                          (2, [2, 3], {"highway": "path", "surface": "concrete", "bridge": "yes", "layer": "1"}), (3, [3, 4], {"highway": "path"}),
                                          (4, [4, 5], {"highway": "residential"}), (5, [6, 7], {"highway": "unclassified"})])
    (track,), (bridge,), (trail,), (road,) = (_by(m, i) for i in (1, 2, 3, 4))
    j, = m["junctions"]
    assert (bridge["type"], trail["type"]) == ("narrow", "trail") and [n["road"] for n in j["nodes"]] == [m["roads"].index(track)]        # für Kfz gesperrt: Ihr Verkehr endet davor
    assert bridge["closed"] and trail["closed"] and not track["closed"]
    (a, b), = bridge["bridges"]
    assert 50 < b - a < 56                                                    # am Trampelpfad liegt sie 5 m auf festem Boden auf
    for other in (bridge, road):
        p, q = min(((p, q) for p in (trail["line"][0], trail["line"][-1]) for q in (other["line"][0], other["line"][-1])), key=lambda e: math.dist(*e))
        assert math.dist(p[::2], q[::2]) < 0.05 and abs(p[1] - q[1]) < 0.3          # auf ebenem Gelände steigt er steil zur Brücke, die Glättung gibt etwas nach


def _sides(m, i, others, rim=True):
    """Ecken und Ränder eines Wegs: kleinster Abstand zur Mitte der Straßen ``others``, und der Abstand der Ecken an dem Ende, das näher an ihnen liegt."""
    from shapely import LineString, Point, distance, points
    (r,) = _by(m, i)
    t = TYPES[r["type"]]
    line = Curve(np.array(r["line"]))
    p, d = (q[:, [0, 2]] for q in line.at(np.linspace(0, line.total, 200)))
    n = np.stack([-d[:, 1], d[:, 0]], 1) / np.hypot(*d.T)[:, None]
    half = t.left + (t.rim if rim else 0)
    road = LineString([(q[0], q[2]) for o in others for q in sorted((q for r in _by(m, o) for q in r["line"]), key=lambda q: q[0])])
    both = np.stack([distance(road, points(p + n * k * half)) for k in (-1, 1)], 1)
    return both, both[0 if road.distance(Point(p[0])) < road.distance(Point(p[-1])) else -1]


def test_path_ends_flush_with_the_asphalt(tmp_path, profile):
    """Ein Weg schwenkt vor der Fahrbahn ein und endet auch bei schrägem Verlauf rechtwinklig an ihrer Kante, ohne Lücke und ohne auf ihr zu liegen."""
    nodes = {1: pt(-200, 0), 2: pt(0, 0), 3: pt(200, 0), 5: pt(-100, 0), 6: pt(-30, 90), 7: pt(70, 90), 8: pt(100, 0), 9: pt(100, 90)}
    road, path = {"highway": "residential"}, {"highway": "path", "surface": "asphalt"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 5, 2, 8, 3], road), (3, [5, 6], path), (4, [2, 7], {"highway": "path"}), (5, [8, 9], path)])
    for i in (3, 4, 5):
        every, end = _sides(m, i, [1])
        assert every.min() > 2.35 and end.max() < 2.6                          # Fahrbahn 2,4 m breit je Seite


def test_paths_join_each_other(tmp_path, profile):
    """Mündet ein Weg in einen anderen, endet er an dessen Kante, auch schräg und wenn dieser dort einen Knick hat, auf gleicher Höhe."""
    from shapely import LineString, Point
    nodes = {1: pt(-150, 0), 2: pt(0, 0), 3: pt(120, 60), 4: pt(40, -140), 5: pt(-80, 0), 6: pt(-140, 110)}
    for first, second in (("asphalt", "asphalt"), ("asphalt", "ground"), ("ground", "ground")):
        m = _build(tmp_path, profile, nodes, [(1, [1, 5, 2, 3], {"highway": "cycleway", "surface": first}), (2, [2, 4], {"highway": "path", "surface": second}), (3, [5, 6], {"highway": "path", "surface": second})])
        (main,) = _by(m, 1)
        c = Curve(np.array(main["line"]))
        x = c.at(np.arange(0, c.total, 0.1))[0]
        for i in (2, 3):
            (r,) = _by(m, i)
            e = min((r["line"][0], r["line"][-1]), key=lambda q: LineString(x[:, [0, 2]]).distance(Point(q[0], q[2])))
            far = np.hypot(*(x - e)[:, [0, 2]].T)
            assert (r["start"] is None) != (r["end"] is None)                  # am anderen Ende ist er frei
            assert -0.05 < far.min() - TYPES[main["type"]].left < 0.35 and abs(x[far.argmin(), 1] - e[1]) < 0.06


def test_path_ends_share_their_direction():
    """Zwei Wegstücke mit Knick dazwischen treffen sich in derselben Richtung."""
    a = {"type": "trail", "line": [[0, 0, 0], [10, 0, 0]], "start": None, "end": None}
    for line, end, sign in (([[10, 0, 0], [20, 0, 10]], "start", 1), ([[20, 0, 10], [10, 0, 0]], "end", -1)):
        one, b = dict(a), {"type": "trail", "line": line, "start": None, "end": None}
        roads._smooth_joints([one, b])
        d, e = np.array(one["end"]["direction"]), np.array(b[end]["direction"])
        assert np.allclose(d, e * sign, atol=1e-4) and np.allclose(d, [math.cos(math.pi / 8), 0, math.sin(math.pi / 8)], atol=1e-3)
        assert one["start"] is None


def test_path_runs_on_where_a_road_ends_at_it(tmp_path, profile):
    """Endet eine Straße an einem Weg, läuft er ohne Lücke durch; sie schwenkt ein, endet rechtwinklig an seinem Rand und liegt knapp über ihm.
    Kommt noch eine Straße dazu, gilt das nicht."""
    nodes = {1: pt(-200, 0), 2: pt(0, 0), 3: pt(-120, 130), 4: pt(120, -130), 5: pt(150, -20), 6: pt(-200, -150), 7: pt(-200, 150)}
    road = {"highway": "residential"}
    for path in ({"highway": "cycleway", "surface": "asphalt"}, {"highway": "path"}):
        m = _build(tmp_path, profile, nodes, [(1, [1, 2], road), (2, [3, 2, 4], path), (3, [6, 1, 7], road)])
        (r,), (w,) = _by(m, 1), _by(m, 2)
        p = np.array(r["line"])
        p = p if p[-1, 0] > p[0, 0] else p[::-1]
        end, d = (q[0] for q in Curve(p).at(Curve(p).total))
        x, t = Curve(np.array(w["line"])).at(np.linspace(0, Curve(np.array(w["line"])).total, 2000))
        far = np.hypot(*(x - end)[:, [0, 2]].T)
        k = far.argmin()
        across = abs(d[[0, 2]] @ t[k, [0, 2]]) / np.hypot(*d[[0, 2]]) / np.hypot(*t[k, [0, 2]])
        half = TYPES[w["type"]].left
        assert across < 0.1 and half - 0.5 < far[k] < half and 0.005 < end[1] - x[k, 1] < 0.05
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], road), (2, [3, 2, 4], path), (3, [2, 5], {"highway": "service"})])
    assert len(_by(m, 2)) == 2


def test_path_beside_a_road_keeps_its_verge_off_the_asphalt(tmp_path, profile):
    """Ein Gehweg dicht neben der Straße rückt ab, damit sein Bankett nicht auf ihr liegt."""
    nodes = {1: pt(-200, 0), 2: pt(200, 0), 3: pt(-150, 4.3), 4: pt(150, 4.3)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "residential"}), (2, [3, 4], {"highway": "footway", "surface": "asphalt"})])
    every, _ = _sides(m, 2, [1])
    assert 2.3 < every.min() < 2.8


def test_path_never_lies_on_a_wide_road(tmp_path, profile):
    """Ein Gehweg, der in OSM näher an der Straße liegt, als sie breit ist, liegt auch dann nicht auf ihr, wenn er in sie mündet."""
    nodes = {1: pt(-200, 0), 2: pt(0, 0), 3: pt(200, 0), 4: pt(-150, 7), 5: pt(-12, 7)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3], {"highway": "secondary", "lanes": "4"}), (2, [4, 5, 2], {"highway": "footway", "surface": "asphalt"})])
    assert not _by(m, 2)


def test_what_counts_as_closed():
    for tags, want in (({}, False), ({"motor_vehicle": "no"}, True), ({"vehicle": "no", "motor_vehicle": "yes"}, False), ({"access": "no"}, True), ({"access": "private"}, False),
                       ({"access": "no", "motor_vehicle": "destination"}, False), ({"vehicle": "agricultural;forestry"}, True), ({"vehicle": "destination;agricultural"}, False),
                       ({"hgv": "no"}, False), ({"motorcar": "no"}, True)):
        assert closed({"highway": "track", **tags}) == want, tags
    assert closed({"highway": "path"}) and not closed({"highway": "footway", "motor_vehicle": "destination"})


def test_no_traffic_into_closed_roads(tmp_path, profile):
    nodes = {1: pt(-200, 0), 2: pt(0, 0), 3: pt(200, 0), 4: pt(0, 200), 5: pt(0, 400)}
    road = {"highway": "residential"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], road), (2, [2, 3], road), (3, [2, 4], {**road, "motor_vehicle": "no"}), (4, [4, 5], road)])
    (main, *_), (shut,), (behind,) = _by(m, 1), _by(m, 3), _by(m, 4)
    assert [r["closed"] for r in (main, shut, behind)] == [False, True, False]
    roads = [{n["road"] for n in j["nodes"]} for j in m["junctions"]]
    assert all(m["roads"].index(shut) not in r for r in roads) and any(m["roads"].index(behind) in r for r in roads)          # sie stößt nur an
    assert not any(j["closed"] for j in m["junctions"])
    shut = _build(tmp_path, profile, nodes, [(i, r, {**road, "access": "no"}) for i, r in ((1, [1, 2]), (2, [2, 3]), (3, [2, 4]))])
    assert all(j["closed"] and len(j["nodes"]) == 3 for j in shut["junctions"])


def test_road_stays_up_where_a_bridge_begins(profile):
    """Neben einer Autobahn liegt ein Weg sonst höchstens so viel höher, wie Platz für eine Böschung ist."""
    from tests.test_junctions import street
    line, up = np.column_stack([np.arange(0, 205.0, 5), np.full(41, 13.0)]), np.full(41, 8.0)
    main = street(1, [(-50, 0), (250, 0)], [1, 2], "motorway2", True)
    main.road["tunnels"] = []
    args = line, up, [], [], 2.4, [], [main], profile
    free, held = _beside(*args), _beside(*args, (True, False))
    assert free[0] < 2 and held[0] > free[0] + 1.5 and abs(held[-1] - free[-1]) < 0.01


def test_skipped_ways(tmp_path, profile):
    profile.roads["skip"] = {"service": {"service": ["driveway"]}, "track": {"tracktype": ["grade5"]}}
    nodes = {1: pt(-300, 0), 2: pt(300, 0), 3: pt(-300, 100), 4: pt(300, 100), 5: pt(-300, 200), 6: pt(300, 200)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "service", "service": "driveway"}),
                                          (2, [3, 4], {"highway": "track", "tracktype": "grade5"}), (3, [5, 6], {"highway": "track", "tracktype": "grade2"})])
    assert [r["osm"] for r in m["roads"]] == [[3]]


def test_level_one_shows_only_what_is_seen_from_the_motorway(tmp_path, profile):
    nodes = {1: pt(-900, 0), 2: pt(900, 0), 3: pt(0, -480), 4: pt(0, 480), 5: pt(-900, 200), 6: pt(900, 200), 7: pt(-900, 400), 8: pt(900, 400),
             9: pt(-900, -200), 10: pt(900, -200)}
    ways = [(1, [1, 2], {"highway": "motorway", "oneway": "yes"}), (3, [5, 6], {"highway": "secondary"}), (4, [7, 8], {"highway": "secondary"}),
            (5, [9, 10], {"highway": "residential"})]
    box(nodes, ways, 800, 0, -120, 1900, 60, tags={"landuse": "forest"})
    assert {r["osm"][0] for r in _build(tmp_path, profile, nodes, ways, "L5")["roads"]} == {1, 3, 4, 5}
    # 400 m entfernt: zu weit; 200 m: gesehen, auf der anderen Seite steht Wald davor
    m = _build(tmp_path, profile, nodes, ways, "L1")
    assert m["level"] == "L1" and {r["osm"][0] for r in m["roads"]} == {1, 3}


def test_crossing_road_is_cut_beside_the_motorway(tmp_path, profile):
    nodes = {1: pt(-900, 0), 2: pt(900, 0), 3: pt(0, -480), 4: pt(0, -20), 5: pt(0, 20), 6: pt(0, 480)}
    road = {"highway": "tertiary"}
    ways = [(1, [1, 2], {"highway": "motorway", "oneway": "yes"}), (2, [3, 4], road), (3, [4, 5], {**road, "bridge": "yes", "layer": "1"}), (4, [5, 6], road)]
    r, = [r for r in _build(tmp_path, profile, nodes, ways, "L1")["roads"] if r["highway"] == "tertiary"]
    z = [p[2] for p in r["line"]]
    assert 280 < max(z) < 310 and -310 < min(z) < -280 and len(r["bridges"]) == 1


def test_ramps_start_on_their_side_of_the_centre_line():
    def way(refs, p, kind, oneway):
        return {"refs": refs, "p": np.array(p, float), "type": kind, "wide": kind, "oneway": oneway}
    trunk = way([1, 2], [(-100, 0), (0, 0)], "country", False)
    go, come = way([2, 3], [(0, 0), (80, 20)], "ramp", True), way([4, 2], [(80, -20), (0, 0)], "ramp", True)
    assert roads._lane_offsets([[trunk], [go], [come]]) == {(2, 0, True): 0.0, (2, 1, False): 2.25, (2, 2, True): 2.25}
    come["p"][0], go["p"][1] = (80, 20), (80, -20)          # über Kreuz: nicht anfassen
    assert roads._lane_offsets([[trunk], [go], [come]]) == {}


def test_ramp_goes_on_from_the_outer_lane():
    """Hat die Straße neben einer Rampe eine Spur mehr als hinter ihr, ist es deren: Die Rampe setzt sie fort, hinein wie hinaus, in beiden Richtungen."""
    def way(refs, p, wide, oneway=False):
        return {"refs": refs, "p": np.array(p, float), "type": "ramp" if oneway else "country", "wide": wide, "oneway": oneway}
    west, east = [(-100, 0), (0, 0)], [(0, 0), (100, 0)]
    come, go = way([4, 2], [(-80, 20), (0, 0)], "ramp", True), way([2, 4], [(0, 0), (80, 20)], "ramp", True)
    back = way([2, 4], [(0, 0), (-80, -20)], "ramp", True)
    for a, b, ramp, at in ((way([1, 2], west, "country"), way([2, 3], east, "one_two_m0"), come, 7.125), (way([1, 2], west, "one_two_m0"), way([2, 3], east, "country"), go, 7.125),
                           (way([1, 2], west, "two_one"), way([2, 3], east, "3_one_m-1"), back, 9.5)):
        found = roads._lane_offsets([[a, b], [ramp]])
        assert found[2, 1, ramp["refs"][-1] == 2] == at and found[2, 0, True] == found[2, 0, False] == 0
    assert roads._lane_offsets([[way([1, 2], west, "country"), way([2, 3], east, "country")], [come]]) == {}        # ohne zusätzliche Spur
    left = way([4, 2], [(-80, -20), (0, 0)], "ramp", True)
    assert roads._lane_offsets([[way([1, 2], west, "country"), way([2, 3], east, "one_two_m0")], [left]]) == {}


def test_ramp_becomes_the_added_lane(tmp_path, profile):
    """Eine Auffahrt führt auf die Spur, die hinter ihr dazukommt: Ihre Fahrlinie und ihr äußerer Rand laufen ohne Versatz weiter."""
    nodes = {1: pt(-400, 0), 2: pt(0, 0), 3: pt(400, 0), 4: pt(-60, -25), 5: pt(-160, -120)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "primary"}), (2, [2, 3], {"highway": "primary", "lanes": "3", "lanes:forward": "2", "turn:lanes:forward": "none|merge_to_left"}),
                                          (3, [5, 4, 2], {"highway": "motorway_link", "oneway": "yes"})])
    j = next(j for j in m["junctions"] if 2 in j["osm"])
    c = np.array(j["centre"])
    at = np.array([n["position"] for n in j["nodes"]]) + c
    into, out = int(at[:, 2].argmax()), int(at[:, 0].argmax())
    lane = [j["lanes"][into]["in"][0]]
    while j["curves"][lane[-1]]["next"]:
        lane.append(j["curves"][lane[-1]]["next"][0])
    assert lane[-1] == j["lanes"][out]["out"][1]                                  # die äußere Spur, und nur sie
    p = np.array([j["curves"][k]["p1"] for k in lane]) + c
    assert all(abs(z - 7.125) < 0.25 for x, _, z in p if -10 < x < 8)
    q = j["meshes"]["asphalt"]
    v = np.array(q["vertices"]).reshape(-1, q["stride"])[:, :3] + c
    edge = [v[np.abs(v[:, 0] - x) < 2.5][:, 2].max() for x in range(-20, 5, 4)]
    assert edge[-1] == pytest.approx(9.5, abs=0.15) and min(edge) > 9.3 and (np.diff(edge) < 0.1).all()         # keine Kerbe zwischen Rampe und Spur


def test_lanes_per_direction():
    for tags, want in (({"lanes": "3", "lanes:forward": "2", "lanes:backward": "1"}, (2, 1)), ({"lanes": "3", "lanes:backward": "2"}, (1, 2)),
                       ({"lanes:forward": "2"}, (2, 1)), ({"lanes": "4"}, (2, 2)), ({"lanes": "3"}, (1, 1)), ({"lanes": "2"}, (1, 1)), ({}, (1, 1)),
                       ({"lanes": "4", "lanes:forward": "3"}, (3, 1)), ({"lanes": "3", "lanes:both_ways": "1"}, (1, 1)), ({"lanes": "1"}, (1, 1))):
        assert roads.split_lanes(tags) == want, tags


def test_lanes_turn_with_the_way():
    """Läuft ein Weg gegen die Straße, tauschen seine Richtungen."""
    def way(k, refs, p, wide):
        return {"id": k, "refs": refs, "p": np.array(p, float), "highway": "tertiary", "ref": None, "oneway": False, "lanes": 2, "closed": False, "paved": True, "ground": False,
                "type": "country", "wide": wide, "bridge": False, "tunnel": False}
    (chain,) = roads._straight_chains([way(1, [1, 2], [(0, 0), (100, 0)], "country"), way(2, [3, 2], [(200, 0), (100, 0)], "one_two")])
    assert [w["wide"] for w in chain] == (["country", "two_one"] if chain[0]["id"] == 1 else ["one_two", "country"])


def test_through_lanes_keep_their_line():
    """Linksabbieger liegen auf der OSM-Linie, die durchgehenden Spuren beider Richtungen gleich weit daneben, auch gegenüber, wo die andere Richtung abbiegt."""
    for (ahead, back, middle), name in BOTH.items():
        t = TYPES[name]
        assert len(t.lanes) == ahead and len(t.back) == back and max(t.back) < t.divider < min(t.lanes)
        through, oncoming = t.lanes[max(0, middle)], -t.back[max(0, -middle)]
        assert abs(through - oncoming) < 0.3 and abs(through - 2.375 * (abs(middle) + 1)) < 0.4
        assert abs(t.right - t.divider - 4.75 * ahead) < 0.01 and abs(t.left + t.divider - 4.75 * back) < 0.01
    for tags, want in ((("left|through", None), 1), ((None, "left|through;right"), -1), (("none|merge_to_left", "left|through;right"), -1), (("through|right", None), 0),
                       ((None, "left|through|right"), -1), ((None, None), None), (("left|left", None), 1), (("left|right", None), 0), (("left|left|right", None), 1)):
        turns = tuple(roads.turn_lanes(v) for v in tags)
        ahead, back = (len(v.split("|")) if v else 1 for v in tags)
        assert roads.middle_lanes(ahead, back, turns) == (ahead - back if want is None else want), tags
    assert roads.middle_lanes(3, 1, (None, None)) == 2                          # ohne Angabe: Mitte der Fahrbahn


def test_connecting_piece_takes_its_lanes_from_its_neighbours(tmp_path, profile):
    """Drei Spuren kommen an, zwei und eine gehen weiter: Das Stück dazwischen ohne Angabe hat drei und gehört zur selben Straße."""
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(20, 12), 4: pt(300, 12), 5: pt(200, 150)}
    tags = {"highway": "primary", "oneway": "yes"}
    told = {**tags, "ref": "B 2"}
    ways = [(1, [1, 2], {**told, "lanes": "3"}), (2, [2, 3], tags), (3, [3, 4], {**told, "lanes": "2"}), (4, [3, 5], {**tags, "highway": "primary_link", "lanes": "1"})]
    m = _build(tmp_path, profile, nodes, ways)
    assert all(1 in r["osm"] for r in m["roads"] if 2 in r["osm"]) and not any(r["type"] == "one_lane" and 4 not in r["osm"] for r in m["roads"])
    for j in m["junctions"]:                                                    # jede Spur hinein geht weiter, keine wird eine
        ins, outs = (sum(len(l[k]) for l in j["lanes"]) for k in ("in", "out"))
        assert ins == outs == 3
    untold = _build(tmp_path, profile, nodes, [w if w[0] != 3 else (3, [3, 4], told) for w in ways])
    assert any(r["type"] == "one_lane" and 4 not in r["osm"] for r in untold["roads"])


def test_roundabout_with_sidewalk(tmp_path, profile):
    """Nur außen um den Kreisverkehr und um die Ecken in die Straßen: ganz aus Prefabs, der Gehweg ohne Lücke zwischen zwei Mündungen."""
    nodes = {k: pt(20 * np.cos(a), 20 * np.sin(a)) for k, a in enumerate(np.linspace(0, 2 * np.pi, 16, endpoint=False))}
    nodes |= {20: pt(300, 0), 21: pt(-300, 0), 22: pt(0, 300)}
    tags = {"highway": "secondary", "sidewalk": "both"}
    m = _build(tmp_path, profile, nodes, [(1, [*range(16), 0], {"highway": "secondary", "junction": "roundabout", "sidewalk": "both"}),
                                          (2, [0, 20], tags), (3, [8, 21], tags), (4, [4, 22], tags)])
    assert all("walk" in j["meshes"] for j in m["junctions"] if np.hypot(*np.array(j["centre"])[[0, 2]]) < 40) and not [r for r in m["roads"] if 1 in r["osm"]]
    at = []
    for j in m["junctions"]:
        if "walk" in j["meshes"]:
            q = j["meshes"]["walk"]
            v = np.array(q["vertices"]).reshape(-1, q["stride"])[:, [0, 2]] + np.array(j["centre"])[[0, 2]]
            at += v[np.array(q["triangles"]).reshape(-1, 3)].mean(axis=1).tolist()
    at = np.array(at)
    r, g = np.hypot(*at.T), np.degrees(np.arctan2(at[:, 1], at[:, 0])) % 360
    assert r.min() > 22                                                       # nichts auf der Insel
    for way in range(0, 360, 5):
        near = np.abs((g - way + 180) % 360 - 180) < 3
        mouth = min(abs((way - a + 180) % 360 - 180) for a in (0, 180, 270)) < 8
        assert near[r < 34].sum() == 0 if mouth else near.any(), way


def test_roundabout_takes_its_lanes_from_osm(tmp_path):
    from osm2ets.roads import _Reader
    nodes = "".join(f'<node id="{i}" lat="{50 + 0.0003 * np.cos(i * np.pi / 4)}" lon="{11 + 0.0004 * np.sin(i * np.pi / 4)}"/>' for i in range(8))
    f = tmp_path / "ring.osm"
    f.write_text(f'<osm version="0.6">{nodes}<way id="1">{"".join(f"""<nd ref="{i % 8}"/>""" for i in range(8, -1, -1))}<tag k="highway" v="primary"/>'
                 '<tag k="junction" v="roundabout"/><tag k="lanes" v="2"/></way></osm>')
    rd = _Reader({"primary"}, {})
    rd.apply_file(str(f), locations=True)
    (w,) = rd.ways
    assert w["ring"] and w["oneway"] and w["lanes"] == 2 and w["type"] == w["wide"] == "two_lanes"


def test_guides_of_bridges_come_after_all_roads(tmp_path, profile):
    """Der Überbau einer dreispurigen Brücke entsteht entlang einer Hilfslinie; der Writer erwartet sie hinter allen Straßen und Wegen."""
    nodes = {1: pt(-300, 0), 2: pt(-30, 0), 3: pt(30, 0), 4: pt(300, 0), 5: pt(-200, 100), 6: pt(200, 100), 7: pt(0, -200), 8: pt(0, 200)}
    wide = {"highway": "secondary", "lanes": "3", "lanes:forward": "2"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], wide), (2, [2, 3], {**wide, "bridge": "yes", "layer": "1"}), (3, [3, 4], wide), (4, [5, 6], {"highway": "cycleway"}),
                                          (5, [7, 8], {"highway": "tertiary"})])
    ghosts = [bool(r.get("ghost")) for r in m["roads"]]
    assert any(ghosts) and ghosts == sorted(ghosts) and m["roads"][ghosts.index(True) - 1]["type"] == "path"


def test_through_lanes_of_a_one_way_road_run_straight_past_a_left_turn_lane(tmp_path, profile):
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(300, 0), 4: pt(0, -150)}
    one = {"highway": "secondary", "oneway": "yes"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {**one, "lanes": "3", "turn:lanes": "left|through|through;right"}), (2, [2, 3], {**one, "lanes": "2"}),
                                          (3, [2, 4], {"highway": "tertiary"})])
    j = next(j for j in m["junctions"] if 2 in j["osm"])
    at = np.array([n["position"] for n in j["nodes"]])
    into, out = int(at[:, 0].argmin()), int(at[:, 0].argmax())
    assert [len(j["lanes"][k][w]) for k, w in ((into, "in"), (out, "out"))] == [3, 2]
    ahead = (at[out] - at[into]) / np.linalg.norm(at[out] - at[into])
    for first, last in zip(j["lanes"][into]["in"][1:], j["lanes"][out]["out"]):        # die mittlere führt auf die linke, die rechte auf die rechte
        v = np.array(j["curves"][last]["p1"]) - np.array(j["curves"][first]["p0"])
        assert abs(v[0] * ahead[2] - v[2] * ahead[0]) < 1.3
