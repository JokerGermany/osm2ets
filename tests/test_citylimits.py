# SPDX-License-Identifier: GPL-3.0-or-later
"""Ortstafeln (citylimits.city_limit_entries): Punkte, Ort gleichen Namens."""
from osm2ets.citylimits import is_city_limit
from osm2ets.pipeline import build

from .conftest import write_osm
from .test_visible import _motorway, _pt


def test_town_name_without_digits():
    from osm2ets.citylimits import town_name
    assert town_name("Bindlach") == "Bindlach" and town_name(" Theta ") == "Theta"
    assert town_name("U 47 (A 70)") is None and town_name("") is None and town_name(None) is None


def test_city_limit_values():
    assert is_city_limit("city_limit") and is_city_limit("DE:310;DE:274:30") and is_city_limit("city_limit;DE:274:30")
    assert not is_city_limit("DE:274:30") and not is_city_limit(None)


def test_city_limits_with_place(tmp_path, profile):
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes[901] = (*_pt(100, 200), {"traffic_sign": "city_limit", "name": "Testdorf"})
    nodes[902] = (*_pt(400, 600), {"place": "village", "name": "Testdorf"})
    nodes[903] = (*_pt(-300, 200), {"traffic_sign": "DE:310", "name": "Anderswo"})
    nodes[904] = (*_pt(0, 12000), {"place": "town", "name": "Anderswo"})        # über 10 km weg: nicht zugeordnet
    nodes[905] = (*_pt(500, 200), {"traffic_sign": "DE:274:30"})                 # kein Ortsschild
    model = build(str(write_osm(tmp_path / "c.osm", nodes, ways)), profile, "L1")
    cl = {e["osm"]: e for e in model["city_limits"]}
    assert set(cl) == {901, 903}
    a = cl[901]
    assert a["name"] == "Testdorf" and a["place"] == "village" and a["population"] is None and a["ways"] == []
    # Lage: x nach Osten, z nach Süden (place 400 m östlich, 400 m nördlich vom Schild)
    dx = a["place_position"][0] - a["position"][0]
    dz = a["place_position"][1] - a["position"][1]
    assert 250 < dx < 450 and -450 < dz < -250, (dx, dz)
    assert cl[903]["place"] is None and cl[903]["place_position"] is None
    assert model["stats"]["city_limits"] == {"read": 2, "with_place": 1}


def test_city_limit_on_way(tmp_path, profile):
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes[901] = (*_pt(100, 200), {"traffic_sign": "city_limit"})
    nodes[910] = _pt(0, 200)
    nodes[911] = _pt(300, 200)
    ways.append((77, [910, 901, 911], {"highway": "unclassified"}))
    model = build(str(write_osm(tmp_path / "c.osm", nodes, ways)), profile, "L1")
    assert model["city_limits"][0]["ways"] == [77]


def test_city_limit_inside_built_up(tmp_path, profile):
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes[901] = (*_pt(100, 200), {"traffic_sign": "city_limit"})
    for k, (x, y) in enumerate([(0, 100), (400, 100), (400, 300), (0, 300), (0, 100)]):
        nodes[920 + k] = _pt(x, y)
    ways.append((78, [920, 921, 922, 923, 920], {"landuse": "industrial"}))
    model = build(str(write_osm(tmp_path / "c.osm", nodes, ways)), profile, "L1")
    assert len(model["city_limits"][0]["built_up"]) == 1


def test_city_limit_node_stays_road_vertex_and_near_places(tmp_path, profile):
    """Tafel-Knoten auf einer Straße bleibt Scheitel der Straßenlinie (dort beginnt im Spiel ein neues Stück);
    Tafel ohne Namen bekommt die nächsten Orte mit."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes[950] = (*_pt(123, 0), {"traffic_sign": "city_limit"})
    nodes[951] = (*_pt(900, 500), {"place": "village", "name": "Nahdorf"})
    ways[0] = (1, [1, 950, 4], ways[0][2])
    model = build(str(write_osm(tmp_path / "c.osm", nodes, ways)), profile, "L1")
    cl = model["city_limits"][0]
    assert cl["ways"] == [1]
    x, z = cl["position"]
    best = min(((p[0] - x) ** 2 + (p[2] - z) ** 2) ** 0.5 for r in model["roads"] for p in r["points"])
    assert best < 0.5, best
    assert [n["name"] for n in cl["near_places"]] == ["Nahdorf"]


def test_places_for_world_map(tmp_path, profile):
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes[960] = (*_pt(100, 300), {"place": "village", "name": "Dorf", "population": "1.234"})
    nodes[961] = (*_pt(200, 300), {"place": "hamlet", "name": "Weiler"})          # Weiler: kein Stadtname
    nodes[962] = (*_pt(300, 300), {"place": "town"})                               # ohne Namen
    model = build(str(write_osm(tmp_path / "p.osm", nodes, ways)), profile, "L1")
    assert [(p["name"], p["place"], p["population"]) for p in model["places"]] == [("Dorf", "village", 1234)]
    assert model["stats"]["places"] == {"read": 1, "by_kind": {"village": 1}}
