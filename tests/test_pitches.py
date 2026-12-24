# SPDX-License-Identifier: GPL-3.0-or-later
"""Fußballplätze, Hubschrauberlandeplätze und Laderampen (osm2ets.pitches)."""
import math

import pytest

from osm2ets.pipeline import build
from osm2ets.pitches import pitch_kind

from .conftest import write_osm
from .test_buildings import _box
from .test_visible import _motorway, _pt


def test_pitch_kind():
    assert pitch_kind({"leisure": "pitch", "sport": "tennis; soccer"}) == "soccer"
    assert pitch_kind({"leisure": "pitch", "sport": "tennis"}) is None and pitch_kind({"leisure": "pitch"}) is None
    assert pitch_kind({"leisure": "pitch", "sport": "soccer", "indoor": "yes"}) is None
    assert pitch_kind({"aeroway": "helipad"}) == "helipad" and pitch_kind({"aeroway": "helipad", "location": "roof"}) is None


def test_pitches_and_loading_docks_near_the_route(tmp_path, profile):
    """Plätze als Rechteck bis buildings.near_m neben der Strecke, Laderampen als Punkt an der Hauswand mit der Richtung nach draußen;
    eine Rampe ohne Haus entfällt."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 101, 0, -100, 100, 64, angle_deg=20, tags={"leisure": "pitch", "sport": "soccer"})
    _box(nodes, ways, 102, 0, -900, 100, 64, tags={"leisure": "pitch", "sport": "soccer"})       # zu weit
    _box(nodes, ways, 103, 300, -100, 12, 6, tags={"leisure": "pitch", "sport": "soccer"})        # Bolzplatz-Käfig: zu klein
    _box(nodes, ways, 104, -300, -80, 60, 30, tags={"building": "warehouse"})
    nodes.update({90: (*_pt(200, -60), {"aeroway": "helipad"}), 91: (*_pt(-290, -95.5), {"amenity": "loading_dock"}),
                  92: (*_pt(400, -60), {"amenity": "loading_dock"})})
    m = build(str(write_osm(tmp_path / "p.osm", nodes, ways)), profile, "L1")
    pad, pitch = m["pitches"]
    assert (pad["osm"], pad["kind"], pad["length"]) == ("n90", "helipad", 20.0) and (pitch["osm"], pitch["kind"]) == ("w101", "soccer")
    assert (pitch["length"], pitch["width"]) == pytest.approx((100, 64), abs=0.5)
    mw = next(r for r in m["roads"] if r["role"] == "core")["points"]
    east = math.atan2(mw[-1][2] - mw[0][2], mw[-1][0] - mw[0][0])
    assert math.sin(math.radians(pitch["angle"]) - east + math.radians(20)) == pytest.approx(0, abs=0.01)
    (dock,) = m["loading_docks"]
    assert (dock["osm"], dock["building"]) == ("n91", "w104")
    wall = next(b for b in m["buildings"] if b["osm"] == "w104")
    d = [dock["position"][k] - wall["center"][k] for k in (0, 1)]
    out = dock["out"]
    assert d[0] * out[0] + d[1] * out[1] == pytest.approx(15, abs=0.1)              # Wand, 15 m vor der Hausmitte
    assert m["stats"]["pitches"] == {"soccer": 1, "helipad": 1, "loading_dock": 1}
