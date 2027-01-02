# SPDX-License-Identifier: GPL-3.0-or-later
"""turn:lanes: Ausfahrten, Verkehr und Pfeile; Straßen mit beliebig vielen Spuren."""
import numpy as np
import pytest

from osm2ets.junction_shape import TILES
from osm2ets.network import connect_streets
from osm2ets.road_types import BOTH, MOTORWAY, NEAREST, ONEWAY, TYPES
from osm2ets.roads import turn_lanes
from osm2ets.turn_lanes import ANGLES, arrow, exits

from .test_junctions import mesh, street


def test_read():
    assert turn_lanes("left|through;right") == ({"left"}, {"through", "right"})
    assert turn_lanes("none||slight_right") == (set(), set(), {"slight_right"})
    assert turn_lanes("none|none") is None and turn_lanes(None) is None


def test_exits():
    cross = {"w": -88, "n": 3, "e": 92}
    assert exits(turn_lanes("left|through|through;right"), cross) == {"w": [0], "n": [1, 2], "e": [2]}
    assert exits(turn_lanes("left|through|right"), cross) == {"w": [0], "n": [1], "e": [2]}
    assert exits(turn_lanes("left|right"), {"w": -60, "e": 70}) == {"w": [0], "e": [1]}
    assert exits(turn_lanes("none|none|slight_right"), {"main": 1, "ramp": 12}) == {"main": [0, 1], "ramp": [2]}
    assert exits(turn_lanes("none|merge_to_left"), {"main": 0}) == {"main": [0, 1]}


def test_every_arrow_points_its_way():
    for turn, angle in ANGLES.items():
        t = arrow({turn})
        assert len(t) and abs(t[:, :, 1]).max() <= 2.51
        assert np.sign(round(t[:, :, 0].max() + t[:, :, 0].min(), 3)) == np.sign(angle)
    assert not len(arrow({"none"}))


def test_any_number_of_lanes():
    """Jede Spurzahl hat Typ, Bild und für Stellen ohne Kreuzungen einen ähnlichen mit Vorlage."""
    for name in (*BOTH.values(), *ONEWAY.values(), *MOTORWAY.values()):
        t = TYPES[name]
        assert TYPES[NEAREST[name]].template
        x = [a for a, _ in TILES[name][0]]
        assert x == sorted(x) and x[0] == pytest.approx(-t.left) and x[-1] == pytest.approx(t.right)
        assert all(-t.left < a < t.right for a in (*t.lanes, *t.back)) and list(t.lanes) == sorted(t.lanes)
    for (a, b, _), name in BOTH.items():
        assert (len(TYPES[name].lanes), len(TYPES[name].back)) == (a, b)


@pytest.mark.parametrize("main, tags", [("one_two", "left|through;right"), ("one_3_m1", "left|through|right"), ("two_5_m2", "left|left|through|through|right")])
def test_lanes_lead_where_they_point(main, tags):
    lanes = turn_lanes(tags)
    way = street(1, [(-150, 0), (0, 0)], [1, 0], main)
    way.road["turns"] = [[0.0, way.total, (lanes, None)]]
    _, js = connect_streets([way, street(2, [(0, 0), (150, 0)], [0, 2], "two_two"), street(3, [(0, -150), (0, 0)], [3, 0], "country"),
                             street(4, [(0, 0), (0, 150)], [0, 4], "country"), street(5, [(-300, 0), (-150, 0)], [5, 1], "country")], {})
    j = max(js, key=lambda j: len(j["nodes"]))
    at = [np.array(n["position"])[[0, 2]] + np.array(j["centre"])[[0, 2]] for n in j["nodes"]]
    name = {k: "left" if p[1] < -5 else "right" if p[1] > 5 else "through" if p[0] > 0 else "start" for k, p in enumerate(at)}
    i = next(k for k, v in name.items() if v == "start")
    out = {c: k for k, n in enumerate(j["lanes"]) for c in n["out"]}
    for lane, first in zip(lanes, j["lanes"][i]["in"]):
        todo, found = [first], set()
        while todo:
            c = todo.pop()
            found |= {name[out[c]]} if c in out else set()
            todo += j["curves"][c]["next"]
        assert found == lane
    v, t = mesh(j, "arrow")
    x = v[t][:, :, [0, 2]].mean(axis=1) + np.array(j["centre"])[[0, 2]]
    assert (x[:, 0] < 0).all() and (x[:, 1] > TYPES[main].divider).all()     # nur auf der rechten Seite, vor der Kreuzung
