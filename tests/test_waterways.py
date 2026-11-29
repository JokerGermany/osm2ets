# SPDX-License-Identifier: GPL-3.0-or-later
"""Wasserläufe (waterways.waterway_entries): Arten, Breiten, Ausschlüsse, Schnitt an Wasserflächen."""
import dataclasses

from osm2ets.pipeline import build
from osm2ets.waterways import hidden, parse_width

from .conftest import write_osm
from .test_buildings import _box
from .test_visible import _motorway, _pt


def test_parse_width_and_hidden():
    assert parse_width("3") == 3.0 and parse_width("2,5 m") == 2.5 and parse_width("0.5m") == 0.5
    assert parse_width("0.1") is None and parse_width("500") is None and parse_width("approx 3") is None
    assert parse_width(None) is None
    assert hidden({"tunnel": "culvert"}) and hidden({"tunnel": "yes"}) and hidden({"location": "underground"})
    assert hidden({"usage": "penstock"})
    assert not hidden({"tunnel": "no"}) and not hidden({"usage": "headrace"}) and not hidden({})


def _line(nodes, ways, wid, pts, tags):
    ids = []
    for k, (x, y) in enumerate(pts):
        nodes[wid * 10 + k] = _pt(x, y)
        ids.append(wid * 10 + k)
    ways.append((wid, ids, tags))


def test_waterways_in_intermediate(tmp_path, profile):
    """Arten mit Breite aus width=* bzw. Profil; Durchlass, Druckrohr und aufgegebener Kanal entfallen; der Teil in
    einem Teich entfällt, der Bach wird dort geteilt."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _line(nodes, ways, 601, [(-300, 200), (300, 200)], {"waterway": "river", "name": "Roter Main"})
    _line(nodes, ways, 602, [(-300, 300), (0, 300), (300, 300)], {"waterway": "stream", "width": "3"})
    _line(nodes, ways, 603, [(-300, 400), (300, 400)], {"waterway": "ditch"})
    _line(nodes, ways, 604, [(-300, 500), (300, 500)], {"waterway": "stream", "tunnel": "culvert"})
    _line(nodes, ways, 605, [(-300, 600), (300, 600)], {"waterway": "canal", "usage": "penstock"})
    _line(nodes, ways, 606, [(-300, 700), (300, 700)], {"waterway": "derelict_canal"})
    _line(nodes, ways, 607, [(-300, 800), (300, 800)], {"waterway": "drain", "usage": "irrigation"})
    _box(nodes, ways, 608, 0, 300, 60, 40, tags={"natural": "water", "water": "pond"})     # über dem Bach 602
    model = build(str(write_osm(tmp_path / "ww.osm", nodes, ways)), profile, "L1")
    ww = {}
    for e in model["waterways"]:
        ww.setdefault(e["osm"].split("/")[0], []).append(e)
    assert set(ww) == {"601", "602", "603", "607"}, sorted(ww)
    river = ww["601"][0]
    assert river["kind"] == "river" and river["name"] == "Roter Main" and river["width"] == 12
    assert ww["603"][0]["width"] == 1.5 and ww["607"][0]["kind"] == "drain"
    assert len(ww["602"]) == 2 and all(e["width"] == 3 for e in ww["602"])
    for e in ww["602"]:                                                     # nichts im Teich (x −30 … 30)
        assert all(abs(x) >= 29 for x, _ in e["points"]), e["points"]
    assert all(set(e) == {"osm", "kind", "name", "width", "points"} for v in ww.values() for e in v)
    st = model["stats"]["waterways"]
    assert st["read"] == 6 and st["kept"] == 5 and st["hidden"] == 2 and st["in_areas"] == 1
    assert abs(st["km"]["river"] - 0.6) < 0.01 and abs(st["km"]["hidden"] - 1.2) < 0.01


def test_waterway_kinds_from_profile(tmp_path, profile):
    """water.waterways.kinds schränkt die Arten ein."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _line(nodes, ways, 601, [(-300, 200), (300, 200)], {"waterway": "river"})
    _line(nodes, ways, 603, [(-300, 400), (300, 400)], {"waterway": "ditch"})
    water = dict(profile.water)
    water["waterways"] = dict(water["waterways"], kinds=["river"])
    model = build(str(write_osm(tmp_path / "k.osm", nodes, ways)), dataclasses.replace(profile, water=water), "L1")
    assert [e["kind"] for e in model["waterways"]] == ["river"]
