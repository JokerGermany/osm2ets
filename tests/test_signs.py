# SPDX-License-Identifier: GPL-3.0-or-later
"""Beschilderung (signs.sign_entries): Vorfahrt achten/Stopp, Ausfahrten, Wegweiser aus destination=*."""
import math

from osm2ets.pipeline import build
from osm2ets.signs import groups, has_sign, values, way_destinations

from .conftest import NODES, WAYS, write_osm


def test_values_and_groups():
    assert values("Hof; Berlin;none;Hof") == ["Hof", "Berlin"]
    assert values("Dreieck Bayreuth / Kulmbach") == ["Dreieck Bayreuth/Kulmbach"]
    assert values(None) == [] and values("none") == [] and groups("") == []
    # lange Striche trennen in OSM die Felder einer Tafel
    assert groups("München;Nürnberg__________Bayreuth-Nord") == [["München", "Nürnberg"], ["Bayreuth-Nord"]]


def test_destinations_by_direction_and_lane():
    d = way_destinations({"destination": "Hof;Berlin", "destination:ref": "A 9", "destination:colour": "blue", "oneway": "yes"})
    assert d == {"forward": {"to": ["Hof", "Berlin"], "ref": ["A 9"], "colour": ["blue"]}}
    assert way_destinations({"destination": "Hof", "oneway": "-1"}) == {"backward": {"to": ["Hof"]}}
    d = way_destinations({"destination:forward": "Hof", "destination:backward": "Bayreuth", "destination:ref:backward": "B 2"})
    assert d == {"forward": {"to": ["Hof"]}, "backward": {"to": ["Bayreuth"], "ref": ["B 2"]}}
    d = way_destinations({"destination:lanes": "Hof|Hof|Bayreuth", "destination:ref:lanes": "A 9||B 2"})["forward"]["lanes"]
    assert d == [{"to": [["Hof"]], "ref": ["A 9"]}, {"to": [["Hof"]]}, {"to": [["Bayreuth"]], "ref": ["B 2"]}]
    # Straßennamen und „none“ sind keine Ziele
    assert way_destinations({"destination:street": "Hauptstraße"}) == {}
    assert way_destinations({"destination": "none"}) == {}


def _signs(tmp_path, profile, tags=None, relations=(), nodes=None, ways=None):
    n, w = {**NODES, **(nodes or {})}, list(ways or WAYS)
    w = [(i, refs, {**t, **(tags or {}).get(i, {})}) for i, refs, t in w]
    return build(str(write_osm(tmp_path / "s.osm", n, w, relations)), profile, "L3")


def test_right_of_way_and_exit(tmp_path, profile):
    ramp = [(i, [2, 21, 23, 22] if i == 1003 else [53, 55, 32, 54] if i == 1008 else r, t) for i, r, t in WAYS]
    m = _signs(tmp_path, profile, {1003: {"destination": "Astadt;Bdorf", "destination:ref": "L 1"}}, ways=ramp, nodes={
        2: (*NODES[2], {"highway": "motorway_junction", "ref": "12", "name": "Testberg"}),
        23: (11.5029, 50.01095, {"highway": "give_way", "direction": "forward"}),
        55: (11.5029, 50.015, {"highway": "stop"}),
        91: (11.52, 50.0, {"highway": "give_way"})})          # an keiner Straße der Karte
    s = m["signs"]
    r = {e["osm"]: e for e in s["right_of_way"]}
    assert set(r) == {23, 55} and m["stats"]["signs"]["right_of_way_read"] == 3
    assert r[23]["kind"] == "give_way" and r[23]["ways"] == [1003]
    # gilt für die Fahrt die Rampe hinauf, nach Ostnordost (z zeigt nach Süden)
    dx, dz = r[23]["heading"]
    assert math.isclose(math.hypot(dx, dz), 1, abs_tol=1e-3) and dx > 0.8 and dz < 0
    assert r[55]["kind"] == "stop" and r[55]["heading"] is None    # keine Einbahnstraße, keine Richtung getaggt
    # Abzweig der Rampe mit Nummer und Name; die Wege, die dort ankommen und weiterführen
    assert [(e["osm"], e["ref"], e["name"], e["arriving"], e["leaving"]) for e in s["motorway_exits"]] == \
        [(2, ["12"], ["Testberg"], [1001], [1001, 1003])]
    d = {e["way"]: e for e in s["destinations"]}
    assert set(d) == {1003} and d[1003]["forward"] == {"to": ["Astadt", "Bdorf"], "ref": ["L 1"]}


def test_priority_sign_only_from_traffic_sign(tmp_path, profile):
    assert all(has_sign(v, "301") for v in ("DE:301", "DE:301,1002-10", "DE:274[70];DE:301", "DE:206,301"))
    assert not any(has_sign(v, "301") for v in (None, "DE:306", "DE:1301", "AT:301", "301", "DE:301.1", "yes"))
    ramp = [(i, [2, 21, 23, 22] if i == 1003 else [53, 55, 32, 54] if i == 1008 else r, t) for i, r, t in WAYS]
    m = _signs(tmp_path, profile, ways=ramp, nodes={
        23: (11.5029, 50.01095, {"traffic_sign": "DE:301"}),
        55: (11.5029, 50.015, {"traffic_sign": "DE:301", "traffic_sign:direction": "backward"}),
        91: (11.52, 50.0, {"traffic_sign": "DE:301"}), 92: (11.52, 50.0, {"traffic_sign": "DE:306"})})
    p = {e["osm"]: e for e in m["signs"]["priority"]}
    assert set(p) == {23, 55, 91} and not m["signs"]["right_of_way"]
    assert p[23]["ways"] == [1003] and p[23]["heading"][0] > 0.8 and p[55]["ways"] == [1008] and p[55]["heading"]
    assert p[91]["ways"] == [] and p[91]["heading"] is None          # neben der Straße


def test_destination_sign_relations(tmp_path, profile):
    m = _signs(tmp_path, profile, relations=[
        # Entfernungstafel hinter der Ausfahrt: weitestes Ziel zuerst
        (1, [("w", 1001, "from"), ("n", 3, "sign")], {"type": "destination_sign", "destination": "Hof", "distance": "53 km"}),
        (2, [("w", 1001, "from"), ("n", 3, "sign")], {"type": "destination_sign", "destination": "Berlin", "distance": "355"}),
        # Pfeil in die Wohnstraße
        (3, [("w", 1004, "from"), ("w", 1005, "to"), ("n", 33, "intersection")],
         {"type": "destination_sign", "destination": "Cweiler", "colour:back": "yellow"})])
    s = m["signs"]
    assert len(s["distance_signs"]) == 1
    e = s["distance_signs"][0]
    assert e["ref"] == ["A 99"] and [(t["name"], t["km"]) for t in e["targets"]] == [("Berlin", 355), ("Hof", 53)]
    assert e["heading"][1] < -0.9                               # nach Norden
    d = {x["way"]: x for x in s["destinations"]}
    assert d[1005]["leaving"] == {"to": ["Cweiler"], "colour": ["yellow"]}


def test_pedestrian_light_is_not_a_junction_light(tmp_path):
    """highway=traffic_signals mit crossing=* regelt den Überweg, ohne die Kreuzung."""
    from osm2ets.osmread import read_stations
    p = tmp_path / "a.osm"
    p.write_text('<osm version="0.6">'
                 '<node id="1" lat="50" lon="11"><tag k="highway" v="traffic_signals"/></node>'
                 '<node id="2" lat="50" lon="11.1"><tag k="highway" v="traffic_signals"/><tag k="crossing" v="traffic_signals"/></node>'
                 '<node id="3" lat="50" lon="11.2"><tag k="highway" v="traffic_signals"/><tag k="crossing" v="no"/></node></osm>', encoding="utf-8")
    assert {s: k for s, k, _ in read_stations(str(p))} == {"n1": "traffic_signals", "n2": "pedestrian_signals", "n3": "traffic_signals"}
