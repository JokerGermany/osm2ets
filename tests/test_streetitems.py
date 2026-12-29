# SPDX-License-Identifier: GPL-3.0-or-later
"""Objekte an der Straße (streetitems): Bushaltestellen, Laternen, Briefkästen, Container, Hydranten, Notrufsäulen; Abbiegepfeile."""
import numpy as np
import pytest

from osm2ets.pipeline import build
from osm2ets.streetitems import bearing, kind_of, turn_lanes, way_turns

from .conftest import NODES, WAYS, write_osm


def test_kinds():
    assert kind_of({"highway": "bus_stop"}) == "bus_stop" and kind_of({"highway": "street_lamp"}) == "street_lamp"
    assert kind_of({"amenity": "post_box"}) == "post_box" and kind_of({"emergency": "phone"}) == "emergency_phone"
    assert kind_of({"amenity": "recycling", "recycling_type": "container"}) == "recycling"
    assert kind_of({"amenity": "recycling", "recycling_type": "centre"}) is None        # Wertstoffhof
    # Unterflurhydranten sieht man nicht
    assert kind_of({"emergency": "fire_hydrant", "fire_hydrant:type": "pillar"}) == "hydrant" == kind_of({"emergency": "fire_hydrant"})
    assert kind_of({"emergency": "fire_hydrant", "fire_hydrant:type": "underground"}) is None
    assert kind_of({"highway": "crossing"}) is None and kind_of({}) is None


def test_bearing():
    assert bearing("135") == 135 and bearing("-90") == 270 and bearing("SE") == 135 and bearing("n") == 0
    assert bearing("forward") is None and bearing(None) is None and bearing("nan") is None


def test_turn_lanes():
    assert turn_lanes("left|through;right") == [["left"], ["through", "right"]]
    assert turn_lanes("none|none|merge_to_left") == [[], [], ["merge_left"]]
    assert turn_lanes("|slight_right;right") == [[], ["right"]]
    assert turn_lanes("none|none") is None and turn_lanes("reverse") is None and turn_lanes(None) is None
    # Einbahnstraße gegen die Wegrichtung
    assert way_turns({"turn:lanes": "through|right"}) == {"forward": [["through"], ["right"]]}
    assert way_turns({"turn:lanes": "through", "oneway": "-1"}) == {"backward": [["through"]]}
    assert way_turns({"turn:lanes:forward": "left|through", "turn:lanes:backward": "none"}) == {"forward": [["left"], ["through"]]}


def test_entries(tmp_path, profile):
    lon, lat = NODES[2][:2]
    nodes = {**NODES, 900: (lon, lat + 0.001, {"highway": "bus_stop", "shelter": "yes", "bench": "yes", "bin": "no"}),
             901: (lon + 0.01, lat, {"highway": "bus_stop", "direction": "90", "departures_board": "no"}), 902: (lon + 0.0101, lat, {"amenity": "shelter", "shelter_type": "public_transport"}),
             903: (lon, lat + 0.002, {"amenity": "recycling", "recycling:glass": "yes", "recycling:clothes": "no", "recycling:paper": "yes"}),
             904: (lon, lat + 0.003, {"amenity": "shelter", "shelter_type": "picnic_shelter"})}
    # Laterne auf dem Weg; Containerplatz als Fläche
    lamp = WAYS[0][1][1]
    nodes[lamp] = (*NODES[lamp][:2], {"highway": "street_lamp"})
    nodes |= {910: (lon + 0.02, lat), 911: (lon + 0.0202, lat), 912: (lon + 0.0202, lat + 0.0002), 913: (lon + 0.02, lat + 0.0002)}
    ways = [(i, r, {**t, "turn:lanes": "through|right"} if i == 1001 else t) for i, r, t in WAYS] + [(1900, [910, 911, 912, 913, 910], {"amenity": "recycling"})]
    m = build(str(write_osm(tmp_path / "i.osm", nodes, ways)), profile, "L3")
    e = {x["osm"]: x for x in m["street_items"]}
    assert set(e) == {"n900", "n901", "n903", f"n{lamp}", "w1900"} and m["stats"]["street_items"]["by_kind"] == {"bus_stop": 2, "recycling": 2, "street_lamp": 1}
    assert (e["n900"]["bench"], e["n900"]["bin"], e["n901"]["bench"]) == (True, False, False)
    assert e["n900"]["timetable"] and not e["n901"]["timetable"]
    assert e["n900"]["shelter"] and e["n900"]["shelter_position"] is None
    # eigenes Wartehäuschen 7 m weiter östlich
    s = e["n901"]
    assert s["shelter"] and s["bearing"] == 90 and 6 < s["shelter_position"][0] - s["position"][0] < 8 and abs(s["shelter_position"][1] - s["position"][1]) < 1
    assert e["n903"]["materials"] == ["glass", "paper"]
    # die Fläche an ihrer Mitte
    assert e["w1900"]["position"][0] > e["n901"]["position"][0] and e["w1900"]["kind"] == "recycling"
    t = {x["way"]: x for x in m["turn_arrows"]}
    assert set(t) == {1001} and t[1001]["forward"] == [["through"], ["right"]] and len(t[1001]["points"]) == len(dict((i, r) for i, r, _ in WAYS)[1001])


def test_walls(tmp_path, profile):
    lon, lat = NODES[2][:2]
    nodes = {**NODES, 920: (lon, lat + 0.001), 921: (lon + 0.001, lat + 0.001), 922: (lon + 0.001, lat + 0.002), 923: (lon, lat + 0.003, {"barrier": "lift_gate"}), 924: (lon, lat + 0.004, {"barrier": "full-height_turnstile"}),
             925: (lon, lat + 0.005, {"barrier": "turnstile"})}
    ways = list(WAYS) + [(1920, [920, 921, 922], {"barrier": "wall", "wall": "noise_barrier", "height": "3,5 m", "layer": "1"}), (1921, [920, 922], {"barrier": "wall"}),
                         (1922, [920, 921], {"barrier": "fence", "fence_type": "wood"}), (1925, [920, 921], {"barrier": "gate"}), (1923, [920, 921, 922, 920], {"barrier": "wall", "area": "yes"}), (1924, [922, 921], {"barrier": "retaining_wall"})]
    m = build(str(write_osm(tmp_path / "w.osm", nodes, ways)), profile, "L3")
    a, b, f, c = m["walls"]
    assert (f["barrier"], f["wall"]) == ("fence", "wood")
    g = {x["osm"]: x for x in m["gates"]}
    assert set(g) == {"n923", "n924", "w1925"} and g["n924"]["kind"] == "full-height_turnstile" and g["n923"]["kind"] == "lift_gate" and g["w1925"]["kind"] == "gate"
    assert g["w1925"]["position"][0] == pytest.approx((f["points"][0][0] + f["points"][1][0]) / 2, abs=0.05) and m["stats"]["gates"]["by_kind"] == {"gate": 1, "lift_gate": 1, "full-height_turnstile": 1}
    assert (a["barrier"], b["barrier"], c["barrier"]) == ("wall", "wall", "retaining_wall") and c["points"][0] == a["points"][2]
    assert (a["osm"], a["wall"], a["height"], a["layer"], len(a["points"])) == ("w1920", "noise_barrier", 3.5, 1, 3)
    assert (b["osm"], b["wall"], b["height"], b["layer"]) == ("w1921", None, None, 0) and m["stats"]["walls"]["read"] == 4


def test_level_crossings(tmp_path, profile):
    lon, lat = NODES[2][:2]
    nodes = {**NODES, 900: (lon, lat + 0.001, {"railway": "level_crossing", "crossing:barrier": "half", "crossing:light": "yes", "crossing:saltire": "yes"}),
             901: (lon, lat + 0.002, {"railway": "level_crossing"}), 902: (lon, lat + 0.003, {"railway": "crossing"})}
    got = build(str(write_osm(tmp_path / "a.osm", nodes, WAYS)), profile, "L1")["level_crossings"]
    assert [(e["osm"], e["barrier"], e["light"], e["saltire"]) for e in got] == [("n900", "half", True, True), ("n901", None, False, False)]
    assert got[0]["position"][1] > got[1]["position"][1]        # weiter nördlich = kleineres z


def test_round_paths(tmp_path, profile):
    """Fußweg um einen Kreisverkehr, der nicht in der Karte liegt: mit Lage; Überweg, gezeigter und weit entfernter Weg nicht."""
    from osm2ets.geometry import Projector
    from osm2ets.streetitems import round_path_entries

    lon, lat = NODES[2][:2]
    d = 0.0002          # 14 m nach Osten, 22 m nach Norden
    nodes = {1: (lon + d, lat), 2: (lon, lat + d), 3: (lon + 0.01, lat), 4: (lon + 0.01, lat + d)}
    ways = [(10, [1, 2], {"highway": "path"}), (11, [2, 1], {"highway": "footway", "footway": "crossing"}), (12, [1, 2], {"highway": "footway"}),
            (13, [3, 4], {"highway": "path"}), (14, [1, 2], {"highway": "service"})]
    pr = Projector(profile.crs, profile.origin_lonlat)
    x, y = (float(v) / profile.scale_h for v in pr.forward(np.array([lon]), np.array([lat]))[0])
    roads = [{"points": [[x - 13, 0, -y], [x + 13, 0, -y]], "runs": [{"roundabout": True, "osm_ways": [5], "from": 0, "to": 1}]},
             {"points": [[x, 0, -y], [x, 0, -y + 5]], "runs": [{"roundabout": None, "osm_ways": [12], "from": 0, "to": 1}]}]
    f = str(write_osm(tmp_path / "r.osm", nodes, ways))
    got = round_path_entries(f, profile, pr, roads)
    assert [e["osm"] for e in got] == ["w10"] and 10 < got[0]["points"][0][0] - x < 18
    assert round_path_entries(f, profile, pr, roads[1:]) == []


def test_turn_restrictions(tmp_path):
    """Abbiege-Relationen: nur bekannte Arten mit einem Knoten als via, deren Wege in der Karte liegen; Ausnahmen für Lkw zählen nicht."""
    from osm2ets.streetitems import turn_restriction_entries

    def rel(i, tags, via=("node", 2), to=11):
        t = "".join(f'<tag k="{k}" v="{v}"/>' for k, v in {"type": "restriction", **tags}.items())
        return (f'<relation id="{i}" version="1"><member type="way" ref="10" role="from"/><member type="{via[0]}" ref="{via[1]}" role="via"/>'
                f'<member type="way" ref="{to}" role="to"/>{t}</relation>')

    right = {"restriction": "only_right_turn"}
    f = tmp_path / "t.osm"
    f.write_text('<osm version="0.6">' + "".join([
        rel(1, right), rel(2, {"restriction:hgv": "no_left_turn", "restriction": "no_u_turn"}), rel(3, {**right, "except": "bus; hgv"}), rel(4, {**right, "except": "bus"}),
        rel(5, right, ("way", 12)), rel(6, right, to=99), rel(7, {"restriction:conditional": "no_left_turn @ (Mo-Fr)"}), rel(8, {"type": "route"})]) + "</osm>")
    roads = [{"runs": [{"osm_ways": [10]}, {"osm_ways": [11, 12]}]}]
    got = turn_restriction_entries(str(f), roads)
    assert [(e["osm"], e["kind"]) for e in got] == [("r1", "only_right_turn"), ("r2", "no_left_turn"), ("r4", "only_right_turn")]
    assert got[0] == {"osm": "r1", "kind": "only_right_turn", "node": 2, "from": [10], "to": [11]}
