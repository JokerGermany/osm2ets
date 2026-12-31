# SPDX-License-Identifier: GPL-3.0-or-later
"""Own junctions: arms on their roads, closed outline, kerb never on asphalt, legal movements only, no dead lane."""
import math

import numpy as np
import pytest
import shapely

from osm2ets.junctions import KERB, Neighbours, build, find_junctions, length, read_roads


def star(angles, tags=None, size=150.0):
    """Roads from node 0 outwards at these angles (degrees, clockwise from north)."""
    xy = {0: (0.0, 0.0)}
    ways = []
    for i, a in enumerate(angles, 1):
        xy[i] = (size * math.sin(math.radians(a)), -size * math.cos(math.radians(a)))
        t = {"highway": "residential", **((tags or {}).get(i, {}))}
        ways.append((i, [i, 0] if t.pop("arrive", None) else [0, i], t))
    return ways, xy


def prefabs(ways, xy, relations=()):
    roads = read_roads(ways, xy, relations)
    js = find_junctions(roads)
    near = Neighbours(roads)
    return roads, js, [build(j, roads, near.of(j)) for j in js]


def check(roads, j, p):
    assert p is not None
    u, o = p["asphalt"], np.array(p["origin"])
    for n in p["nodes"]:                    # nodes on the axis of their road, looking along it
        e = roads[n["road"]]
        q = np.array(n["position"]) + o
        assert shapely.LineString(e.line).distance(shapely.Point(q)) < 0.01
        assert u.boundary.distance(shapely.Point(q)) < 0.05
    area = sum(shapely.Polygon(np.array(p["meshes"]["asphalt"]["vertices"])[t][:, [0, 2]]).area for t in p["meshes"]["asphalt"]["triangles"])
    assert abs(area - u.area) < 0.01 * u.area
    ground = u.buffer(-0.05)
    for name in ("kerb", "sidewalk"):       # nothing raised on the asphalt
        m = p["meshes"].get(name)
        if m:
            v = np.array(m["vertices"])
            for t in m["triangles"]:
                if v[t][:, 1].max() >= KERB / 2:
                    assert shapely.Polygon(v[t][:, [0, 2]] + o).intersection(ground).area < 0.01
    for lanes in p["lanes"]:
        assert all(p["curves"][c]["next"] for c in lanes["in"]) and all(p["curves"][c]["previous"] for c in lanes["out"])
    for i, c in enumerate(p["curves"]):
        assert len(c["next"]) <= 4 and len(c["previous"]) <= 4
        for k in c["next"]:                 # curves meet end to start in the same direction
            q = p["curves"][k]
            assert i in q["previous"] and math.dist(c["p1"], q["p0"]) < 0.01 and np.dot(c["d1"], q["d0"]) > 0.999


@pytest.mark.parametrize("angles", [(0, 90, 180, 270), (0, 100, 180), (10, 60, 200), (0, 25, 180), (0, 72, 144, 216, 288),
                                    (0, 50, 110, 180, 230, 300), (30, 150, 270)])
def test_any_angle(angles):
    roads, js, ps = prefabs(*star(angles))
    assert len(js) == 1 and len(ps[0]["nodes"]) == len(angles)
    check(roads, js[0], ps[0])
    links, n = {tuple(q) for q in ps[0]["links"]}, len(angles)
    if n < 6:
        assert links == {(i, o) for i in range(n) for o in range(n) if i != o}
    else:                                   # the game allows four curves after and before each one: some movements are missing
        assert all(2 <= sum(i == k for i, _ in links) <= 4 for k in range(n)) and {o for _, o in links} == set(range(n))


def test_more_than_six_arms():
    roads, js, ps = prefabs(*star(range(0, 360, 45), {1: {"highway": "primary"}, 5: {"highway": "primary"}}))
    check(roads, js[0], ps[0])
    assert len(js[0].arms) == 8 and len(ps[0]["nodes"]) == 6
    assert sum(roads[n["road"]].highway == "primary" for n in ps[0]["nodes"]) == 2      # the main road keeps its traffic


def test_one_way_and_restriction():
    one = {"oneway": "yes", "lanes": "1"}
    ways, xy = star((0, 90, 180, 270), {2: one, 4: {**one, "arrive": True}})
    no_left = {"tags": {"type": "restriction", "restriction": "no_right_turn"},
               "members": [{"type": "way", "ref": 3, "role": "from"}, {"type": "node", "ref": 0, "role": "via"}, {"type": "way", "ref": 2, "role": "to"}]}
    roads, js, (p,) = prefabs(ways, xy, [no_left])
    check(roads, js[0], p)
    way = {}
    for i, n in enumerate(p["nodes"]):
        way[i] = 1 + int(np.argmin([math.dist(roads[n["road"]].line[-1 if n["at_start"] else 0], xy[k]) for k in (1, 2, 3, 4)]))
    links = {(way[i], way[o]) for i, o in p["links"]}
    assert links == {(1, 2), (1, 3), (3, 1), (4, 1), (4, 2), (4, 3)}        # nothing into 4, nothing out of 2, 3 -> 2 banned


def test_dual_carriageway_becomes_one_junction():
    one = {"highway": "primary", "oneway": "yes", "lanes": "2"}
    xy = {0: (-200, 6), 1: (0, 6), 2: (200, 6), 3: (200, -6), 4: (0, -6), 5: (-200, -6), 6: (0, 150), 7: (0, -150)}
    ways = [(1, [0, 1, 2], one), (2, [3, 4, 5], one), (3, [6, 1, 4, 7], {"highway": "residential"})]
    roads, js, ps = prefabs(ways, {k: tuple(map(float, v)) for k, v in xy.items()})
    assert len(js) == 1 and js[0].nodes == {1, 4} and len(js[0].arms) == 6
    check(roads, js[0], ps[0])


def test_road_left_between_junctions():
    ways, xy = star((0, 90, 180))
    xy.update({10: (150.0, -120.0), 11: (150.0, 120.0)})
    ways += [(10, [10, 2, 11], {"highway": "residential"})]
    roads, js, ps = prefabs(ways, xy)
    assert len(js) == 2
    k = next(k for k, _ in js[0].arms if any(k == q for q, _ in js[1].arms))
    assert length(roads[k].line) - sum(t for j in js for t, (q, _) in zip(j.cuts, j.arms) if q == k) >= 5
    for j, p in zip(js, ps):
        check(roads, j, p)
