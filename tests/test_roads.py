# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßen: durchgehende Fahrbahnen, Spurzahl aus placement, glatte Linie, Brücken, Längsprofil, Kartenrand."""
import math

import numpy as np

from osm2ets.pipeline import build
from osm2ets.roads import smooth_heights, smooth_line, through_lanes

from .conftest import box, pt, write_osm

BBOX = (*pt(-1000, -500), *pt(1000, 500))


def _build(tmp_path, profile, nodes, ways, **kw):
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
