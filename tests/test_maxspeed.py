from types import SimpleNamespace

import pytest

from osm2ets.geometry import RUN_FIELDS, parse_speed_dir, run_key, speed_value


def _part(tags, oneway=0, reverse=False, highway="primary"):
    way = SimpleNamespace(tags={"highway": highway, **tags})
    edge = SimpleNamespace(way=way, highway=highway, oneway=oneway)
    return SimpleNamespace(edge=edge, reverse=reverse, direction=(-oneway if reverse else oneway))


def _run(part):
    return dict(zip(RUN_FIELDS, run_key(part, "core")))


@pytest.mark.parametrize("raw, source, expected", [
    ("50", None, 50),
    (" 80 km/h", None, 80),
    ("30 mph", None, 48),
    ("none", None, 0),
    ("DE:urban", None, 50),
    ("DE:rural", None, 0),
    ("DE:motorway", None, 0),
    ("DE:zone30", None, 30),
    ("DE:zone:20", None, 20),
    ("100", "DE:rural", 0),          # Regelgeschwindigkeit außerorts: kein Schild
    ("50", "DE:urban", 50),          # innerorts: Schild (das Spiel kennt die Ortschaft nicht)
    ("100", "sign", 100),
    (None, None, None),
    ("walk", None, None),
    ("signals", None, None),
    ("50;30", None, None),
    ("0", None, None),
])
def test_speed_value(raw, source, expected):
    assert speed_value(raw, source) == expected


def test_direction_tags_override_and_keep_own_source():
    tags = {"maxspeed": "100", "source:maxspeed": "DE:rural", "maxspeed:backward": "70"}
    assert parse_speed_dir(tags) == (0, 70)
    assert parse_speed_dir({"maxspeed:forward": "80", "maxspeed:backward": "100"}) == (80, 100)
    assert parse_speed_dir({"maxspeed": "50"}) == (50, 50)


def test_run_fields_follow_chain_direction():
    tags = {"maxspeed:forward": "80", "maxspeed:backward": "100"}
    r = _run(_part(tags))
    assert (r["speed_forward"], r["speed_backward"]) == (80, 100)
    r = _run(_part(tags, reverse=True))
    assert (r["speed_forward"], r["speed_backward"]) == (100, 80)


def test_oneway_against_way_direction_uses_backward_value():
    # oneway=-1: die Kette läuft gegen die Wegrichtung (umgedrehtes Stück), Fahrtrichtung = Kette
    r = _run(_part({"oneway": "-1", "maxspeed:backward": "60", "maxspeed": "100"}, oneway=-1, reverse=True))
    assert r["speed_forward"] == 60


def test_railway_has_no_road_speed():
    r = _run(_part({"maxspeed": "120"}, highway="railway"))
    assert (r["speed_forward"], r["speed_backward"]) == (None, None)


def test_city_limit_values():
    from osm2ets.citylimits import is_city_limit
    assert is_city_limit("city_limit") and is_city_limit("DE:310;DE:274:30") and is_city_limit("city_limit;DE:274:30")
    assert not is_city_limit("DE:274:30") and not is_city_limit(None)
