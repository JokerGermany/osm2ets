# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßen: durchgehende Fahrbahnen, Spurzahl aus placement, glatte Linie, Brücken, Längsprofil, Kartenrand."""
import math

import numpy as np

from osm2ets.pipeline import build
from osm2ets.roads import smooth_heights, smooth_line, through_lanes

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
    nodes = {k: pt(-600 + 300 * k, 0) for k in range(5)}
    mw = {"highway": "motorway", "ref": "A 1", "oneway": "yes"}
    ways = [(1, [0, 1], {**mw, "lanes": "2"}),
            (2, [1, 2], {**mw, "lanes": "3", "placement": "right_of:1"}),     # Ausfädelspur teilt die Straße nicht
            (3, [2, 3], {**mw, "lanes": "2", "bridge": "yes"}),
            (4, [3, 4], {**mw, "lanes": "3"}),                                 # andere Spurzahl: neue Straße
            (5, [1, 0], {"highway": "primary"})]
    m = _build(tmp_path, profile, nodes, ways)
    a, b = sorted(m["roads"], key=lambda r: r["osm"])
    assert a["osm"] == [1, 2, 3] and a["lanes"] == 2 and b["osm"] == [4] and b["lanes"] == 3
    (von, bis), = a["bridges"]
    assert abs(von - 600) < 2 and abs(bis - 900) < 2 and not b["bridges"]
    # die zweite Straße beginnt genau am Ende der ersten
    assert np.allclose(a["line"][-1], b["line"][0], atol=0.02)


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


def test_minor_roads_end_beside_the_major_one(tmp_path, profile):
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(300, 0), 4: pt(0, 200), 5: pt(0, -200), 6: pt(-300, 9), 7: pt(300, 9)}
    ways = [(1, [1, 2, 3], {"highway": "secondary"}), (2, [4, 2, 5], {"highway": "residential"}),
            (3, [6, 7], {"highway": "track"})]                              # 9 m daneben: Platz genug, 4 m: nicht
    m = _build(tmp_path, profile, nodes, ways)
    assert len(_by(m, 1)) == 1 and len(_by(m, 2)) == 2
    for r in _by(m, 2):                                                     # Rand 6,25 m neben der Mitte
        assert 6.25 <= min(abs(p[2]) for p in r["line"]) < 9
    assert sum(len(r["line"]) for r in _by(m, 3)) > 100
    nodes.update({6: pt(-300, 4), 7: pt(300, 4)})
    assert not _by(_build(tmp_path, profile, nodes, ways), 3)


def test_ramp_ends_where_it_meets_the_motorway(tmp_path, profile):
    nodes = {1: pt(-600, 0), 2: pt(-200, 0), 3: pt(600, 0), 4: pt(100, -30), 5: pt(300, -150)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3], {"highway": "motorway", "oneway": "yes"}),
                                          (2, [2, 4, 5], {"highway": "motorway_link", "oneway": "yes"})])
    r, = _by(m, 2)
    assert r["oneway"] and r["lanes"] == 1 and 9 + 5.5 < min(math.dist(p, r["line"][0]) for p in _by(m, 1)[0]["line"]) < 18
    assert r["line"][0][0] < r["line"][-1][0]                                 # Fahrtrichtung bleibt


def test_roundabout_is_built_round(tmp_path, profile):
    ring = {k: pt(15 * math.cos(k * math.pi / 4), 15 * math.sin(k * math.pi / 4)) for k in range(1, 9)}
    nodes = {**ring, 20: pt(300, 0), 21: pt(-300, 0)}
    tags = {"highway": "secondary", "junction": "roundabout"}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2, 3, 4, 5], tags), (2, [5, 6, 7, 8, 1], tags),
                                          (3, [8, 20], {"highway": "secondary"}), (4, [4, 21], {"highway": "secondary"})])
    a, b = _by(m, 1)                                                          # zwei Hälften, die aneinander anschließen
    assert np.allclose(a["line"][-1], b["line"][0]) and np.allclose(b["line"][-1], a["line"][0])
    radius = [math.hypot(p[0], p[2]) for r in (a, b) for p in r["line"]]
    assert 13.5 < min(radius) and max(radius) < 16.5
    for i in (3, 4):
        r, = _by(m, i)
        assert 15 + 5.5 < min(math.hypot(p[0], p[2]) for p in r["line"]) < 24


def test_line_does_not_swing_between_distant_points():
    p = np.array([[0, 0], [100, 0], [100, 100], [0, 100], [0, 20.0]])
    q, _ = smooth_line(p, 15.0)
    assert q[:, 0].max() < 102.5 and q[:, 1].max() < 102.5 and q[:, 0].min() > -2.5


def test_paths_and_change_of_surface(tmp_path, profile):
    nodes = {1: pt(-300, 0), 2: pt(0, 0), 3: pt(300, 20), 4: pt(-300, 100), 5: pt(300, 100), 6: pt(-300, 200), 7: pt(300, 200)}
    m = _build(tmp_path, profile, nodes, [(1, [1, 2], {"highway": "track", "tracktype": "grade5"}), (2, [2, 3], {"highway": "service", "service": "driveway"}),
                                          (3, [4, 5], {"highway": "path"}), (4, [6, 7], {"highway": "footway"})])
    (a,), (b,), (c,), (d,) = (_by(m, i) for i in (1, 2, 3, 4))
    assert a["ground"] and not a["paved"] and b["paved"] and not c["paved"] and d["paved"]
    ends = [(p, q) for p in (a["line"][0], a["line"][-1]) for q in (b["line"][0], b["line"][-1])]
    assert min(math.dist(p, q) for p, q in ends) < 0.05                       # der Belag wechselt ohne Lücke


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
