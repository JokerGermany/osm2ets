# SPDX-License-Identifier: GPL-3.0-or-later
"""Baustellen: Klasse, Absperrungen, Ausstattung."""
import numpy as np

from osm2ets.street import Street
from osm2ets.works import build, planned


def _street(number, a, b, refs, works=False):
    line = np.column_stack([np.linspace(a[0], b[0], 41), np.zeros(41), np.linspace(a[1], b[1], 41)])
    total = float(np.hypot(b[0] - a[0], b[1] - a[1]))
    return Street({"osm": [number], "type": "country", "bridges": [], "tunnels": [], "works": works, "closed": works, "highway": "primary", "ref": None, "lanes": 2, "oneway": False, "half": 6.25, "ways": [], "points": [], "on": []}, line, [(refs[0], 0.0), (refs[1], total)], [[0.0, total, "country"]])


def test_planned_class():
    assert planned({"construction": "secondary"}) == "secondary" and planned({"construction:highway": "tertiary"}) == "tertiary"
    assert planned({"ref": "B 2"}) == "primary" and planned({"construction": "yes", "ref": "St 2183"}) == "secondary"
    assert planned({"name": "Cottenbach"}) == "residential" and planned({}) == "service"


def test_barriers_stand_clear_of_the_roads():
    road, shut = _street(1, (-100, 0), (100, 0), (1, 2)), _street(2, (0, 0), (0, 150), (3, 4), True)
    roads, res = build([shut], [road])
    assert len(roads) == 1 and roads[0]["closed"] and 7 < roads[0]["line"][0][2] < 8.5
    barriers = [np.array(w["line"]) for w in res if w["kind"] == "barrier"]
    assert len(barriers) == 2 and all(abs(np.ptp(b[:, 0]) - 12.5) < 0.01 for b in barriers)       # Fahrbahn und je 1 m daneben
    assert 8 < barriers[0][0, 2] < 9.5 and abs(barriers[1][0, 2] - 149) < 0.1
    at = sorted(w["position"][2] for w in res if w["kind"] != "barrier")
    assert len(at) == 4 and at[0] > barriers[0][0, 2] + 10 and at[-1] < 137


def test_works_go_on_without_a_barrier_between():
    a, b = _street(1, (0, 0), (0, 100), (1, 2), True), _street(2, (0, 100), (0, 200), (2, 3), True)
    roads, res = build([a, b], [])
    assert len(roads) == 2 and sorted(round(w["line"][0][2]) for w in res if w["kind"] == "barrier") == [1, 199]


def test_works_on_top_of_a_road_are_left_out():
    assert build([_street(2, (-50, 4), (50, 4), (3, 4), True)], [_street(1, (-100, 0), (100, 0), (1, 2))]) == ([], [])
