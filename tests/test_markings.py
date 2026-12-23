# SPDX-License-Identifier: GPL-3.0-or-later
"""Fahrbahnmarkierungen aus lane_markings, lanes und Straßenklasse; Überholverbot."""
from osm2ets.geometry import parse_markings
from osm2ets.pipeline import build

from .conftest import NODES, WAYS, write_osm


def test_parse_markings():
    # ausdrücklich
    assert parse_markings({"lane_markings": "no", "lanes": "2"}, "secondary") is False
    assert parse_markings({"lane_markings": "yes"}, "residential") is True
    # sonst: zwei Fahrstreifen oder eine Klasse, die fast immer markiert ist
    assert parse_markings({"lanes": "2"}, "residential") is True
    assert parse_markings({}, "tertiary") is True and parse_markings({}, "motorway") is True
    for highway in ("residential", "unclassified", "living_street", "service"):
        assert parse_markings({}, highway) is False
    # Feld- und Fußwege, Gleise: keine Aussage
    assert parse_markings({}, "track") is None and parse_markings({}, "footway") is None and parse_markings({}, "railway") is None


def test_markings_and_overtaking_split_runs(tmp_path, profile):
    ways = [(i, refs, {**t, "lane_markings": "no", "overtaking": "no"} if i == 1004 else t) for i, refs, t in WAYS]
    m = build(str(write_osm(tmp_path / "m.osm", NODES, ways)), profile, "L3")
    runs = [run for r in m["roads"] for run in r["runs"]]
    mine = [run for run in runs if 1004 in run["osm_ways"]]
    assert mine and all(run["markings"] is False and run["overtaking"] == "no" and run["osm_ways"] == [1004] for run in mine)
    assert all(run["overtaking"] is None for run in runs if 1004 not in run["osm_ways"])
