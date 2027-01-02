# SPDX-License-Identifier: GPL-3.0-or-later
"""Baustellen: Klasse, Absperrungen, Ausstattung."""
import numpy as np
import pytest

from osm2ets.street import Street
from osm2ets.works import build, planned


def _street(number, a, b, refs, works=False):
    line = np.column_stack([np.linspace(a[0], b[0], 41), np.zeros(41), np.linspace(a[1], b[1], 41)])
    total = float(np.hypot(b[0] - a[0], b[1] - a[1]))
    return Street({"osm": [number], "type": "country", "bridges": [], "tunnels": [], "works": works, "closed": works, "highway": "primary", "ref": None, "lanes": 2, "oneway": False, "half": 6.25, "rim": 1.0, "ways": [], "points": [], "on": []}, line, [(refs[0], 0.0), (refs[1], total)], [[0.0, total, "country"]])


def test_planned_class():
    assert planned({"construction": "secondary"}) == "secondary" and planned({"construction:highway": "tertiary"}) == "tertiary"
    assert planned({"ref": "B 2"}) == "primary" and planned({"construction": "yes", "ref": "St 2183"}) == "secondary"
    assert planned({"name": "Cottenbach"}) == "residential" and planned({}) == "service"


def _ends(roads):
    return [np.array(r["line"])[k] for r in roads for k in (0, -1)]


def test_works_reach_the_edge_of_the_road_at_a_right_angle():
    for x in (0, 60, 110):                                                  # gerade, schräg und sehr spitz
        road, shut = _street(1, (-200, 0), (200, 0), (1, 2)), _street(2, (0, 0), (x, 100 if x < 100 else 40), (1, 4), True)
        road.refs[1] = [200.0]
        roads, res = build([shut], [road])
        assert len(roads) == 1 and roads[0]["closed"] and roads[0]["start"] and not roads[0]["end"]
        line = np.array(roads[0]["line"])
        assert 5.24 < line[0, 2] < 5.35 and abs(roads[0]["start"]["direction"][0]) < 0.1 and line[1:, 2].min() > line[0, 2]
        d = np.diff(line[:, [0, 2]], axis=0)
        turn = np.abs(np.diff(np.unwrap(np.arctan2(d[:, 1], d[:, 0])))) / np.hypot(*d.T)[1:]
        assert turn.max() < 0.16                                             # kein Bogen enger als die Baustelle breit
        barriers = [np.array(w["line"]) for w in res if w["kind"] == "barrier"]
        assert len(barriers) == 2 and all(np.hypot(*(b[1] - b[0])[[0, 2]]) == pytest.approx(12.1, abs=0.01) for b in barriers)
        assert barriers[0][:, 2].min() > 5.3 and barriers[0][:, 2].max() < 11
        assert all(w["position"][2] > 9 for w in res if w["kind"] != "barrier")
    assert not [r for r in build([_street(2, (0, 30), (0, 150), (3, 4), True)], [_street(1, (-100, 0), (100, 0), (1, 2))])[0] if r["start"]]     # zu weit weg


def test_works_that_meet_have_no_barrier_between():
    a, b = _street(1, (0, 0), (0, 100), (1, 2), True), _street(2, (0, 100), (0, 200), (2, 3), True)
    roads, res = build([a, b], [])
    assert len(roads) == 2 and sorted(round(w["line"][0][2], 1) for w in res if w["kind"] == "barrier") == [2.5, 197.5]
    a, b = _street(1, (-100, 0), (100, 0), (1, 2), True), _street(2, (50, 0), (-40, 80), (5, 4), True)       # eine mündet in die andere
    a.refs[5] = [150.0]
    roads, res = build([a, b], [])
    assert len(roads) == 2 and len([w for w in res if w["kind"] == "barrier"]) == 3 and abs(np.array(roads[1]["line"])[0, 2] - 5.25) < 0.4


def test_works_on_top_of_a_road_are_left_out():
    assert build([_street(2, (-50, 4), (50, 4), (3, 4), True)], [_street(1, (-100, 0), (100, 0), (1, 2))]) == ([], [])
