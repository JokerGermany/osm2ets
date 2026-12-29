# SPDX-License-Identifier: GPL-3.0-or-later
"""Sichtstücke: Straßen höherer Stufen, die man von der Strecke aus sieht (extras.visible_roads)."""
import math

import numpy as np
import pytest

from osm2ets.pipeline import build, implicit_bridges
from osm2ets.qa import crossing_clearances

from .conftest import write_osm

LAT = 50.0
DX = 1 / 71_500   # ≈ 1 m in Länge bei 50° N
DY = 1 / 111_200  # ≈ 1 m in Breite


def _pt(x_m, y_m, lon0=11.5):
    return (lon0 + x_m * DX, LAT + y_m * DY)


def _motorway(nodes, ways, bridge_x=None):
    """Zwei Richtungsfahrbahnen längs x (y = 0 und y = 30), optional mit Brücke bei bridge_x ± 10."""
    mw = {"highway": "motorway", "ref": "A 1", "oneway": "yes", "lanes": "2"}
    br = dict(mw, bridge="yes", layer="1")
    nodes.update({1: _pt(-800, 0), 4: _pt(800, 0), 11: _pt(800, 30), 14: _pt(-800, 30)})
    if bridge_x is None:
        ways += [(1, [1, 4], mw), (11, [11, 14], mw)]
        return
    nodes.update({2: _pt(bridge_x - 10, 0), 3: _pt(bridge_x + 10, 0),
                  12: _pt(bridge_x + 10, 30), 13: _pt(bridge_x - 10, 30)})
    ways += [(1, [1, 2], mw), (2, [2, 3], br), (3, [3, 4], mw),
             (11, [11, 12], mw), (12, [12, 13], br), (13, [13, 14], mw)]


def _visible(model):
    return [r for r in model["roads"] if r["runs"][0]["role"] == "visible"]


def test_l1_shows_the_road_under_a_motorway_bridge(tmp_path, profile):
    """Die Autobahn führt über einen Wirtschaftsweg, der erst zu L5 gehört. Auch in L1 liegt er
    unter der Brücke – beiderseits ein Stück (visible_crossing_m) mit offenem Ende –, die Brücke
    bleibt Brücke und hat Lichtraum. Höhere Stufen setzen den Weg fort."""
    nodes, ways = {21: _pt(0, -600), 22: _pt(0, 600)}, [(21, [21, 22], {"highway": "service"})]
    _motorway(nodes, ways, bridge_x=0)
    model = build(str(write_osm(tmp_path / "v.osm", nodes, ways)), profile, "L1")
    vis = _visible(model)
    assert vis and all(run["highway"] == "service" for r in vis for run in r["runs"])
    length = sum(r["length_m"] for r in vis)
    assert 380 < length < 460, length            # 200 m beiderseits der beiden Kreuzungen
    assert {r["start"]["kind"] for r in vis} | {r["end"]["kind"] for r in vis} == {"cut"}
    bridges = [run for r in model["roads"] for run in r["runs"] if run["highway"] == "motorway" and run["bridge"]]
    assert len(bridges) == 2
    clear = crossing_clearances(model["roads"])
    assert len(clear) == 2 and min(c["clearance_m"] for c in clear) >= profile.bridge_clearance_m - 0.3
    assert model["stats"]["visible_roads"]["crossings"] == 2


def test_near_track_is_shown_far_track_is_not(tmp_path, profile):
    """Ein Feldweg 40 m neben der Fahrbahn gehört dazu, einer 150 m daneben nicht."""
    nodes = {31: _pt(-300, -40), 32: _pt(300, -40), 41: _pt(-300, -150), 42: _pt(300, -150)}
    ways = [(31, [31, 32], {"highway": "track"}), (41, [41, 42], {"highway": "track"})]
    _motorway(nodes, ways)
    model = build(str(write_osm(tmp_path / "n.osm", nodes, ways)), profile, "L1")
    vis = _visible(model)
    assert [w for r in vis for run in r["runs"] for w in run["osm_ways"]] == [31]
    assert vis[0]["length_m"] > 500


def test_short_tunnel_under_road_becomes_open_underpass():
    """Ein Weg, der in OSM als kurzer Tunnel unter der Autobahn liegt: Die Autobahn wird darüber zur
    Brücke (lang genug für die Böschungen), der Weg zum normalen Abschnitt – offene Unterführung."""
    upper = {"id": "u", "points": [[-100.0, 10.0, 0.0], [100.0, 10.0, 0.0]],
             "runs": [{"highway": "motorway", "role": "core", "bridge": False, "tunnel": False, "layer": 0,
                       "osm_ways": [1], "from": 0, "to": 1}]}
    lower = {"id": "l", "points": [[0.0, 3.0, -60.0], [0.0, 3.0, -15.0], [0.0, 3.0, 15.0], [0.0, 3.0, 60.0]],
             "runs": [{"highway": "track", "role": "visible", "bridge": False, "tunnel": False, "layer": 0,
                       "osm_ways": [2], "from": 0, "to": 1},
                      {"highway": "track", "role": "visible", "bridge": False, "tunnel": True, "layer": -1,
                       "osm_ways": [3], "from": 1, "to": 2},
                      {"highway": "track", "role": "visible", "bridge": False, "tunnel": False, "layer": 0,
                       "osm_ways": [4], "from": 2, "to": 3}]}
    assert implicit_bridges([upper, lower]) == 1
    br = [r for r in upper["runs"] if r["bridge"]]
    assert len(br) == 1 and br[0]["osm_ways"] == [1] and br[0]["layer"] == 1
    xs = [p[0] for p in upper["points"][br[0]["from"]:br[0]["to"] + 1]]
    # halbe Länge: 4 m Weg + 1,5 m flach + 7 m Höhe / 0,67 ≈ 16 m
    assert -18 < min(xs) < -14 and 14 < max(xs) < 18
    assert not any(r["tunnel"] for r in lower["runs"])
    assert upper["runs"][0]["from"] == 0 and upper["runs"][-1]["to"] == len(upper["points"]) - 1
    assert np.allclose([p[1] for p in upper["points"]], 10.0)


def test_short_dangling_stub_is_dropped(tmp_path, profile):
    """Ein 12-m-Feldweg, der vom Weg unter der Brücke abzweigt und gleich endet, entfällt – sein
    Straßengelände stand sonst als Keil neben der Einmündung."""
    nodes = {21: _pt(0, -600), 23: _pt(0, -45), 22: _pt(0, 600), 24: _pt(12, -45)}
    ways = [(21, [21, 23, 22], {"highway": "service"}), (31, [23, 24], {"highway": "track"})]
    _motorway(nodes, ways, bridge_x=0)
    model = build(str(write_osm(tmp_path / "s.osm", nodes, ways)), profile, "L1")
    ways_in = {w for r in _visible(model) for run in r["runs"] for w in run["osm_ways"]}
    assert 21 in ways_in and 31 not in ways_in


def test_short_edge_between_bridge_and_junction_is_kept(tmp_path, profile):
    """Ein Feldweg führt auf einer Brücke über die Autobahn; das Brückenende liegt 6 m vor einer
    Einmündung. Das 6-m-Stück dazwischen gehört dazu – fehlte es, endete die Brücke frei in der Luft
    (A 70 bei Bayreuth: 13 m über dem Weg)."""
    nodes = {51: _pt(0, -40), 52: _pt(0, 70), 53: _pt(0, -300), 61: _pt(0, 76),
             63: _pt(300, 76), 65: _pt(-300, 76), 67: _pt(0, 300)}
    track = {"highway": "track"}
    ways = [(50, [51, 52], dict(track, bridge="yes", layer="1")), (54, [53, 51], track),
            (60, [52, 61], track), (62, [61, 63], track), (64, [61, 65], track), (66, [61, 67], track)]
    _motorway(nodes, ways)
    model = build(str(write_osm(tmp_path / "j.osm", nodes, ways)), profile, "L1")
    vis = _visible(model)
    ways_in = {w for r in vis for run in r["runs"] for w in run["osm_ways"]}
    assert {50, 60} <= ways_in
    # kein Brückenende ohne anschließende Straße
    ends: dict = {}
    for r in model["roads"]:
        for e in (r["start"], r["end"]):
            if e["kind"] == "node":
                ends[e["osm_node"]] = ends.get(e["osm_node"], 0) + 1
    for r in vis:
        for e, run in ((r["start"], r["runs"][0]), (r["end"], r["runs"][-1])):
            if run["bridge"]:
                assert e["kind"] == "node" and ends[e["osm_node"]] >= 2, (r["id"], e)


def test_skewed_way_under_bridge_has_no_gap(tmp_path, profile):
    """Ein Weg unterquert die Autobahn sehr schräg (20°). Neben der Brücke liegt er tiefer als die
    Fahrbahn daneben; früher fiel dort ein Stück heraus (Loch in der Straße, St 2183 unter der A 70).
    Jetzt bleibt der Weg am Stück. Ein Ende liegt höchstens 100 m vor dem Wegende und geht bis dorthin weiter."""
    import math
    a = math.radians(20)
    nodes = {21: _pt(-300 * math.cos(a), -300 * math.sin(a)), 22: _pt(300 * math.cos(a), 300 * math.sin(a))}
    ways = [(21, [21, 22], {"highway": "service"})]
    _motorway(nodes, ways, bridge_x=0)
    model = build(str(write_osm(tmp_path / "k.osm", nodes, ways)), profile, "L1")
    vis = [r for r in _visible(model) if any(21 in run["osm_ways"] for run in r["runs"])]
    assert vis
    # höchstens die beiden offenen Enden (200 m ab den Kreuzungen) – kein Loch dazwischen
    cuts = sum(e["kind"] == "cut" for r in vis for e in (r["start"], r["end"]))
    assert len(vis) == 1 and cuts <= 2, [(r["id"], r["start"]["kind"], r["end"]["kind"]) for r in vis]


def test_short_rest_of_a_way_belongs_to_the_visible_piece(tmp_path, profile):
    """Ein Weg unterquert die Autobahn und endet 250 m hinter der Kreuzung am Hof: Die letzten Meter gehören dazu. Fehlen mehr als
    visible_round_m, bleibt das Ende offen."""
    for end, kinds in ((250, ["cut", "node"]), (420, ["cut", "cut"])):
        nodes, ways = {21: _pt(0, -600), 22: _pt(0, 30 + end)}, [(21, [21, 22], {"highway": "service"})]
        _motorway(nodes, ways, bridge_x=0)
        vis = _visible(build(str(write_osm(tmp_path / f"r{end}.osm", nodes, ways)), profile, "L1"))
        assert sorted(e["kind"] for r in vis for e in (r["start"], r["end"])) == kinds, end


def test_hidden_gap_within_a_way_is_closed(tmp_path, profile):
    """Ein Feldweg neben der Autobahn macht einen Bogen, der zu weit weg ist: Bis visible_round_m läuft er durch, eine längere Lücke bleibt."""
    for wide, pieces in ((15, 1), (90, 2)):
        nodes = {21: _pt(-400, -40), 22: _pt(-wide - 35, -40), 23: _pt(-wide, -80), 24: _pt(wide, -80), 25: _pt(wide + 35, -40), 26: _pt(400, -40)}
        ways = [(21, [21, 22, 23, 24, 25, 26], {"highway": "track"})]
        _motorway(nodes, ways)
        assert len(_visible(build(str(write_osm(tmp_path / f"g{wide}.osm", nodes, ways)), profile, "L1"))) == pieces, wide


def test_closed_ways_and_aisles_off_car_parks_are_shown(tmp_path, profile):
    """Gesperrte Wege und Fahrgassen neben der Strecke sieht man auch, sie sind nur nicht befahrbar; Gassen auf einem Parkplatz, Wege
    weit weg, kleine Umfahrten und Wege an einer Tankstelle (dort baut der Writer) nicht. visible_closed: false lässt sie weg."""
    nodes = {21: _pt(-300, -40), 22: _pt(-100, -40), 31: _pt(100, -40), 32: _pt(200, -40), 41: _pt(300, -40), 42: _pt(400, -40),
             45: _pt(290, -50), 46: _pt(410, -50), 47: _pt(410, -30), 48: _pt(290, -30), 51: _pt(-300, -700), 52: _pt(-100, -700)}
    ways = [(21, [21, 22], {"highway": "track", "access": "no"}),
            (31, [31, 32], {"highway": "service", "service": "parking_aisle"}),
            (41, [41, 42], {"highway": "service", "service": "parking_aisle"}), (45, [45, 46, 47, 48, 45], {"amenity": "parking"}),
            (51, [51, 52], {"highway": "service", "access": "private"}),
            # Umfahrt um ein Haus (80 m im Kreis) und ein gesperrter Weg auf dem Gelände einer Tankstelle
            (61, [61, 62, 63, 64, 61], {"highway": "service", "access": "private"}),
            (71, [71, 72], {"highway": "service", "access": "private"}), (75, [75, 76, 77, 78, 75], {"amenity": "fuel"})]
    nodes.update({61: _pt(-400, -30), 62: _pt(-375, -30), 63: _pt(-375, -45), 64: _pt(-400, -45), 71: _pt(520, -35), 72: _pt(600, -35),
                  75: _pt(540, -60), 76: _pt(580, -60), 77: _pt(580, -40), 78: _pt(540, -40)})
    _motorway(nodes, ways)
    path = str(write_osm(tmp_path / "c.osm", nodes, ways))

    def shown(model):
        return {w for r in _visible(model) for run in r["runs"] for w in run["osm_ways"]}

    model = build(path, profile, "L1")
    assert shown(model) == {21, 31} and model["stats"]["visible_roads"]["closed"] == 2
    assert all(run.get("access") is None and run.get("service") is None for r in _visible(model) for run in r["runs"])
    profile.extras["visible_closed"] = False
    assert shown(build(path, profile, "L1")) == set()


def test_closed_ways_fill_a_gap_together(profile):
    """Zwischen zwei gezeigten Wegen liegen zwei gesperrte hintereinander, beide verdeckt: Bis 150 m füllen sie die Lücke zusammen, länger nicht;
    eine Sackgasse daneben bleibt weg."""
    from array import array

    from osm2ets.extras import closed_roads
    from osm2ets.geometry import Projector
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    pr = Projector(profile.crs, profile.origin_lonlat)
    nodes = {81: _pt(-300, 0), 82: _pt(0, 0), 83: _pt(70, 0), 84: _pt(140, 0), 85: _pt(300, 0), 86: _pt(70, 40)}
    W = {i: Way(id=i, nodes=array("q", n), tags={"highway": "track"}) for i, n in ((1, [81, 82]), (2, [84, 85]), (3, [82, 83]), (4, [83, 84]), (5, [83, 86]))}
    roads = Network([W[1], W[2]], profile).edges
    for e in roads:
        e.role = "visible"

    def got(link_m):
        out = closed_roads([W[3], W[4], W[5]], roads, nodes, profile, lambda ll: pr.forward(ll[:, 0], ll[:, 1]), seen=lambda lon, lat: False, link_m=link_m)
        return {e.way.id for e in out}
    assert got(150.0) == {3, 4}
    assert got(100.0) == set()


def test_entry_behind_a_gate_keeps_its_road(profile):
    """Vom Tor eines gesperrten Hofs führt ein gewöhnlicher Weg über den Gehweg zur Straße: Das 6 m lange Stück zwischen Tor und Hof bleibt, und der Weg
    schließt es bis zur Straße an, nicht nur bis zum Gehweg. Führt er nirgends hin oder ist er zu lang, fällt der Stummel weg."""
    from array import array

    from osm2ets.extras import closed_links, closed_roads
    from osm2ets.geometry import Projector
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    pr = Projector(profile.crs, profile.origin_lonlat)

    def xy(ll):
        return pr.forward(ll[:, 0], ll[:, 1])

    def got(entry, open_m=50.0):
        nodes = {81: _pt(-300, 0), 82: _pt(0, 0), 83: _pt(300, 0), 91: _pt(-300, 4), 92: _pt(0, 4), 93: _pt(300, 4),
                 84: _pt(0, 7), 85: _pt(0, 13), 86: _pt(-60, 13), 87: _pt(60, 13), 88: _pt(0, -20)}
        W = {i: Way(id=i, nodes=array("q", n), tags=t) for i, n, t in (
            (1, [81, 82, 83], {"highway": "tertiary"}), (2, [91, 92, 93], {"highway": "footway"}), (3, entry, {"highway": "service"}),
            (4, [84, 85], {"highway": "service", "access": "private"}), (5, [86, 85, 87], {"highway": "service", "access": "private"}))}
        roads = Network([W[1], W[2]], profile).edges
        for e in roads:
            e.role = "visible"
        found = closed_roads([W[4], W[5]], roads, nodes, profile, xy, seen=lambda lon, lat: True, open_ways=[W[3]] if entry else [], open_m=open_m)
        links = closed_links([W[3]], found, roads, nodes, profile, xy, open_m) if entry else []
        return {e.way.id for e in found}, {frozenset((e.u, e.v)) for e in links}
    assert got([]) == ({5}, set())
    assert got([82, 92, 84]) == ({4, 5}, {frozenset((82, 92)), frozenset((92, 84))})
    assert got([82, 92, 84], open_m=5.0) == ({4, 5}, {frozenset((92, 84))})
    assert got([82, 92, 84], open_m=2.0) == ({5}, set())


def test_car_park_deck_reaches_the_road_over_a_short_bridge(profile):
    """Gesperrter Weg vom Parkdeck: ein 6 m langes Stück Fahrgasse und ein 10 m langer Steg verbinden ihn mit der Straße. Über eine längere
    Brücke kommt er nicht hin, und eine Fahrgasse auf dem Platz bleibt für sich weg."""
    from array import array

    from osm2ets.extras import closed_roads
    from osm2ets.geometry import Projector
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    pr = Projector(profile.crs, profile.origin_lonlat)

    def got(bridge):
        nodes = {81: _pt(-300, 0), 82: _pt(0, 0), 83: _pt(300, 0), 84: _pt(0, bridge), 85: _pt(0, bridge + 6), 86: _pt(0, bridge + 90), 87: _pt(8, bridge + 6)}
        W = {i: Way(id=i, nodes=array("q", n), tags={"highway": "service", **t}) for i, n, t in (
            (1, [81, 82, 83], {}), (2, [82, 84], {"bridge": "yes", "layer": "1"}), (3, [84, 85], {}), (4, [85, 86], {}), (5, [85, 87], {}))}
        roads = Network([W[1]], profile).edges
        for e in roads:
            e.role = "visible"
        out = closed_roads([W[2], W[3], W[4], W[5]], roads, nodes, profile, lambda ll: pr.forward(ll[:, 0], ll[:, 1]), seen=lambda lon, lat: True,
                           on_lots=frozenset({3, 5}))
        assert not any("bridge" in e.way.tags for e in out)
        return {e.way.id for e in out}
    assert got(10.0) == {2, 3, 4}
    assert 2 not in got(30.0)


def test_short_path_links_two_tracks(tmp_path, profile):
    """Ein 6 m langer Pfad zwischen zwei Feldwegen neben der Autobahn wird Feldweg; der weiter entfernte rückt samt Abzweig so weit weg,
    dass zwei Einmündungen Platz haben. Ein Pfad von 14 m bleibt, wie er ist."""
    def model(d):
        nodes = {911: _pt(-300, -40), 912: _pt(0, -40), 913: _pt(300, -40), 921: _pt(-300, -80), 922: _pt(0, -40 - d), 923: _pt(300, -80),
                 931: _pt(30, -60 - d), 932: _pt(60, -140)}
        ways = [(911, [911, 912, 913], {"highway": "track"}), (921, [921, 922, 923], {"highway": "track"}),
                (931, [912, 922], {"highway": "path"}), (932, [922, 931, 932], {"highway": "track"})]
        _motorway(nodes, ways)
        roads = _visible(build(str(write_osm(tmp_path / "p.osm", nodes, ways)), profile, "L1"))
        return {n: r[k]["osm_node"] and r["points"][i] for r in roads for k, i in (("start", 0), ("end", -1)) if (n := r[k].get("osm_node"))}, \
            {w for r in roads for x in r["runs"] if x["highway"] == "track" for w in x["osm_ways"]}
    at, tracks = model(6.0)
    assert 931 in tracks and {912, 922} <= set(at)
    from osm2ets.extras import TRACK_LINK_ROOM_M
    a, b = at[912], at[922]
    assert abs(((a[0] - b[0]) ** 2 + (a[2] - b[2]) ** 2) ** 0.5 - TRACK_LINK_ROOM_M) < 1.5
    assert 931 not in model(14.0)[1]


def test_closed_way_is_linked_to_the_map(tmp_path, profile):
    """Zwischen einem gesperrten Weg und einem gezeigten liegen 15 m eines gewöhnlichen Wegs: Er gehört dazu, sonst endete der
    gesperrte Weg offen daneben. Ein kurzer Weg, der nirgends hinführt, nicht."""
    nodes = {811: _pt(-300, -30), 812: _pt(0, -30), 813: _pt(300, -30), 821: _pt(10, -41), 822: _pt(200, -90), 823: _pt(205, -105)}
    ways = [(811, [811, 812, 813], {"highway": "track"}), (812, [812, 821], {"highway": "track", "surface": "asphalt"}),
            (821, [821, 822], {"highway": "track", "access": "no"}), (822, [822, 823], {"highway": "track"})]
    _motorway(nodes, ways)
    from array import array

    from osm2ets.extras import closed_links
    from osm2ets.geometry import Projector
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    pr = Projector(profile.crs, profile.origin_lonlat)
    W = {i: Way(id=i, nodes=array("q", n), tags=t) for i, n, t in ways if i in (811, 812, 821, 822)}
    net = lambda *w: Network([W[i] for i in w], profile).edges
    got = closed_links([W[812], W[822]], net(821), net(811), nodes, profile, lambda ll: pr.forward(ll[:, 0], ll[:, 1]), 50.0)
    assert [(e.way.id, e.role) for e in got] == [(812, "visible")]
    assert not closed_links([W[812]], net(821), net(811), nodes, profile, lambda ll: pr.forward(ll[:, 0], ll[:, 1]), 10.0)
    model = build(str(write_osm(tmp_path / "l.osm", nodes, ways)), profile, "L1")
    ends = [{r[k]["osm_node"] for k in ("start", "end")} for r in _visible(model) if any(821 in x["osm_ways"] for x in r["runs"])]
    assert ends and any(812 in e for e in ends)


def test_parallel_way_slightly_higher_is_kept_for_bending(tmp_path, profile):
    """Ein Weg 12 m neben der Fahrbahn, aber 2 m höher: Ohne Ausweichen hätte zwischen den Rändern keine
    Böschung Platz – der Writer führt ihn aber in größerem Bogen (ParallelClearance), also bleibt er. 5 m höher
    (mehr als BEND_DY) entfällt er weiter."""
    rasterio = __import__("pytest").importorskip("rasterio")
    from rasterio.transform import from_origin

    from osm2ets.geometry import Projector

    nodes = {31: _pt(-500, -12), 32: _pt(-100, -12), 41: _pt(100, -12), 42: _pt(500, -12)}
    ways = [(31, [31, 32], {"highway": "service"}), (41, [41, 42], {"highway": "service"})]
    _motorway(nodes, ways)
    pr = Projector(profile.crs, profile.origin_lonlat)
    ends = np.array([_pt(-800, 0), _pt(800, 0)])
    p = pr.forward(ends[:, 0], ends[:, 1]) + np.array(pr.origin)
    x0, y1 = p[:, 0].min() - 200, p[:, 1].max() + 200
    w, h = int((p[:, 0].max() - p[:, 0].min() + 400) / 2), 200
    xs = x0 + (np.arange(w) + 0.5) * 2.0
    ys = y1 - (np.arange(h) + 0.5) * 2.0
    u = (p[1] - p[0]) / np.linalg.norm(p[1] - p[0])
    X, Y = np.meshgrid(xs, ys)
    along = (X - p[0, 0]) * u[0] + (Y - p[0, 1]) * u[1]          # 0 … 1600 entlang der Fahrbahn
    side = (X - p[0, 0]) * -u[1] + (Y - p[0, 1]) * u[0]          # > 0 nördlich
    data = np.where(side < -6, np.where(along < 800, 302.0, 305.0), 300.0).astype("float32")
    dem = tmp_path / "step.tif"
    with rasterio.open(dem, "w", driver="GTiff", width=w, height=h, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, 2.0, 2.0)) as ds:
        ds.write(data, 1)
    model = build(str(write_osm(tmp_path / "b.osm", nodes, ways)), profile, "L1", dem_path=str(dem))
    kept = {w for r in _visible(model) for run in r["runs"] for w in run["osm_ways"]}
    assert kept == {31}, kept


def test_short_steep_bank_does_not_cut_a_way(tmp_path, profile):
    """Ein Feldweg 25 m neben der Fahrbahn liegt auf 20 m Länge etwas zu tief für die übliche Böschung: Er läuft durch. Ist die Stelle
    200 m lang, wird er dort unterbrochen."""
    rasterio = __import__("pytest").importorskip("rasterio")
    from rasterio.transform import from_origin

    from osm2ets.geometry import Projector
    nodes = {31: _pt(-500, -25), 32: _pt(500, -25)}
    ways = [(31, [31, 32], {"highway": "track"})]
    _motorway(nodes, ways)
    pr = Projector(profile.crs, profile.origin_lonlat)
    ends = np.array([_pt(-800, 0), _pt(800, 0)])
    p = pr.forward(ends[:, 0], ends[:, 1]) + np.array(pr.origin)
    x0, y1 = p[:, 0].min() - 200, p[:, 1].max() + 200
    w, h = int((p[:, 0].max() - p[:, 0].min() + 400) / 2), 200
    u = (p[1] - p[0]) / np.linalg.norm(p[1] - p[0])
    X, Y = np.meshgrid(x0 + (np.arange(w) + 0.5) * 2.0, y1 - (np.arange(h) + 0.5) * 2.0)
    along = (X - p[0, 0]) * u[0] + (Y - p[0, 1]) * u[1] - 800
    side = (X - p[0, 0]) * -u[1] + (Y - p[0, 1]) * u[0]
    osm = str(write_osm(tmp_path / "b.osm", nodes, ways))
    pieces = {}
    for length in (20, 200):
        data = np.where(side < -15, np.where(np.abs(along) < length / 2, 288.0, 292.0), 300.0).astype("float32")
        dem = tmp_path / f"d{length}.tif"
        with rasterio.open(dem, "w", driver="GTiff", width=w, height=h, count=1, dtype="float32",
                           crs=profile.crs, transform=from_origin(x0, y1, 2.0, 2.0)) as ds:
            ds.write(data, 1)
        pieces[length] = sum(1 for r in _visible(build(osm, profile, "L1", dem_path=str(dem))) if any(31 in x["osm_ways"] for x in r["runs"]))
    assert pieces == {20: 1, 200: 2}


def test_driveways_near_the_road_are_a_separate_list(tmp_path, profile):
    """Grundstückszufahrten: eigene Liste, kein Teil des Straßennetzes; nur nahe einer Straße der Stufe, Schalter 0 = aus."""
    dw = {"highway": "service", "service": "driveway"}
    nodes = {31: _pt(0, -40), 32: _pt(0, -80), 41: _pt(100, -400), 42: _pt(140, -400), 51: _pt(-100, -40), 52: _pt(-100, -60)}
    ways = [(31, [31, 32], dict(dw, surface="gravel", access="private")), (41, [41, 42], dw), (51, [51, 52], dict(dw, bridge="yes"))]
    _motorway(nodes, ways)
    path = str(write_osm(tmp_path / "d.osm", nodes, ways))
    model = build(path, profile, "L1")
    assert [(d["osm_way"], d["surface"], len(d["points"])) for d in model["driveways"]] == [(31, "gravel", 2)]
    assert not any(31 in run["osm_ways"] for r in model["roads"] for run in r["runs"])
    profile.extras["visible_driveway_m"] = 0
    assert build(path, profile, "L1")["driveways"] == []


def test_line_of_sight_buildings_terrain_and_forest():
    """Sichtlinie: frei, hinter einem Haus, über ein niedriges Haus hinweg, hinter einem Hügel, im Wald, zu weit."""
    from osm2ets.sight import Sight

    def box(x0, y0, x1, y1):
        return np.array([[x0, y0], [x1, y0], [x1, y1], [x0, y1], [x0, y0]], float)

    flat = lambda xy: np.zeros(len(xy))                              # noqa: E731
    road = [np.array([[0.0, 0.0], [10.0, 0.0]])]
    s = Sight(flat, 300.0, [(box(-50, 50, 60, 60), 8.0)], [(box(100, -20, 200, 20), [])])
    s.add_eyes(road)
    assert s.seen((0, 40)) and not s.seen((0, 100)) and s.seen((0, -200)) and not s.seen((0, -320))
    assert not s.seen((180, 0))
    wide = Sight(flat, 300.0, far_m=400.0)
    wide.add_eyes(road)
    assert not wide.seen((0, -320)) and wide.seen((0, -320), far=True) and not wide.seen((0, -420), far=True)
    low = Sight(flat, 300.0, [(box(-50, 50, 60, 60), 1.0)])
    low.add_eyes(road)
    assert low.seen((0, 100))
    hill = Sight(lambda xy: np.where(np.abs(xy[:, 1] - 80) < 15, 6.0, 0.0), 300.0)
    hill.add_eyes(road)
    assert hill.seen((0, 50)) and not hill.seen((0, 150))
    # Waldhang gegenüber: Die Sichtlinie läuft über den Wipfeln und taucht erst vor dem Ziel in sie ein
    slope = lambda xy: np.interp(xy[:, 1], [30, 50, 120, 220], [0, -40, -40, 10])  # noqa: E731
    bare, wood = Sight(slope, 300.0), Sight(slope, 300.0, [], [(box(-50, 60, 60, 300), [])])
    bare.add_eyes(road)
    wood.add_eyes(road)
    assert bare.seen((0, 180)) and not wood.seen((0, 180))


def test_sight_uses_the_terrain_of_the_map(profile):
    """Ein schmaler 5-m-Wall neben der Straße steht im Höhenmodell, nicht aber im Gelände der Karte: Der Weg dahinter ist zu sehen. Hinter einem
    breiten Hügel weiter weg bleibt er verdeckt; auf einer Brücke sitzt das Auge auf der Fahrbahn, nicht im Tal."""
    from types import SimpleNamespace

    from osm2ets.sight import EYE_M, Sight, shown_lines
    from osm2ets.terrain import map_surface

    def look(height, bridge=False, y=80.0):
        dem = SimpleNamespace(sample=height, sample_with_kind=lambda xy: (height(xy), np.ones(len(xy))))
        way = (np.array([[-60.0, y], [60.0, y]]), [False])
        road = (np.array([[-200.0, 0.0], [-30.0, 0.0], [30.0, 0.0], [200.0, 0.0]]), [False, bridge, False])
        surface, tops = map_surface([road], dem, profile, 350.0, [way])
        s = Sight(surface, 300.0)
        s.add_eyes(tops)
        return s, len(shown_lines(s, [way]))

    wall = lambda xy: np.interp(np.abs(xy[:, 1] - 17), [0, 8], [5.0, 0.0])                      # noqa: E731
    raw = Sight(wall, 300.0)
    raw.add_eyes([np.array([[-200.0, 0.0], [200.0, 0.0]])])
    assert not raw.seen((0, 80)) and look(wall)[1] == 1
    assert look(lambda xy: np.interp(np.abs(xy[:, 1] - 150), [20, 60], [25.0, 0.0]), y=260.0)[1] == 0
    valley = lambda xy: np.where(np.abs(xy[:, 0]) < 28, -12.0, 0.0)                             # noqa: E731
    eyes = look(valley, bridge=True)[0].eyes
    assert eyes[np.abs(eyes[:, 0]) < 20, 2].min() > EYE_M - 2


def test_visible_piece_goes_on_while_in_sight(profile):
    """Abzweig an einer Straße der Stufe: ohne Sichtprüfung 60 m, mit ihr bis hinter den letzten sichtbaren Punkt –
    über den nächsten Knoten hinweg; ein Fußweg ebenso."""
    from osm2ets.extras import local_xy, visible_roads
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    from array import array

    def way(i, nodes, hw):
        return Way(id=i, nodes=array("q", nodes), tags={"highway": hw})

    loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(300, 0), 4: _pt(0, 100), 5: _pt(0, 500), 6: _pt(200, 0), 7: _pt(200, 400),
           8: _pt(100, 0), 9: _pt(100, 120), 10: _pt(20, 120), 11: _pt(180, 120), 12: _pt(100, 240)}
    side = []

    def run(classes=frozenset({"track", "footway", "path"}), **kw):
        net = Network([way(1, [1, 2, 8, 6, 3] if "tertiary" in classes else [1, 2, 6, 3], "secondary"), way(2, [2, 4], "track"), way(3, [4, 5], "track"), way(4, [6, 7], "footway")] + side, profile)
        for e in net.edges:
            if e.way.id == 1:
                e.role = "core"
        st = visible_roads(net, local_xy(loc), loc, frozenset(classes), 0.0, 60.0, **kw)
        ll = {**loc, **st["locations"]}
        top = {}
        for e in [e for e in net.edges if e.role == "visible"] + st["partial"]:
            for n in e.node_ids():
                top[e.highway] = max(top.get(e.highway, 0.0), (ll[n][1] - LAT) / DY)
        return top

    plain = run()
    assert 55 < plain["track"] < 70 and 55 < plain["footway"] < 70
    seen = run(in_sight=lambda lon, lat: (lat - LAT) / DY < 250, sight_m=300.0)
    assert 250 < seen["track"] < 270 and 250 < seen["footway"] < 270
    # Fußweg endet an einem Knoten mit Quer-Fußweg und geradeaus einem Feldweg: der Feldweg zählt als Fortsetzung
    side[:] = [way(5, [8, 9], "path"), way(6, [9, 10], "path"), way(7, [9, 11], "path"), way(8, [9, 12], "track")]
    stop = run(in_sight=lambda lon, lat: (lat - LAT) / DY < 250, sight_m=300.0)
    assert 115 < stop["path"] < 125
    side.clear()
    # 30 m verdeckt um den Knoten bei 100 m: dahinter geht es weiter, bei 60 m Verdecktem nicht
    dip = run(in_sight=lambda lon, lat: not 80 < (lat - LAT) / DY < 110 and (lat - LAT) / DY < 250, sight_m=300.0)
    assert 250 < dip["track"] < 270
    far = run(in_sight=lambda lon, lat: not 80 < (lat - LAT) / DY < 140 and (lat - LAT) / DY < 250, sight_m=300.0)
    assert 80 < far["track"] < 100
    # eine Straße geht hinter der Sichtweite weiter, solange man sie aus der größeren Entfernung sieht, Fußweg und Feldweg nicht
    side[:] = [way(5, [8, 9], "tertiary"), way(8, [9, 12], "tertiary")]
    net_far = run(in_sight=lambda lon, lat: (lat - LAT) / DY < 100, in_far_sight=lambda lon, lat: (lat - LAT) / DY < 200, sight_m=300.0,
                  classes={"track", "footway", "path", "tertiary"})
    assert 200 < net_far["tertiary"] < 220 and net_far["track"] < 120 and net_far["footway"] < 120


def test_roundabout_comes_with_all_its_roads(profile):
    """Von einem Kreisverkehr ist nur eine Straße zu sehen: Der ganze Ring und der Anfang der anderen Straßen gehören dazu."""
    from array import array

    from osm2ets.extras import local_xy, visible_roads
    from osm2ets.network import Network
    from osm2ets.osmread import Way

    def way(i, nodes, **tags):
        return Way(id=i, nodes=array("q", nodes), tags={"highway": "tertiary", **tags})

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(0, 0), 10: _pt(0, 187), 11: _pt(13, 200), 12: _pt(0, 213), 13: _pt(-13, 200),
           20: _pt(20, 200), 21: _pt(300, 200), 22: _pt(0, 500), 23: _pt(-300, 200)}
    ways = [way(1, [1, 3, 2], highway="secondary"), way(2, [3, 10]), way(3, [10, 11, 12, 13, 10], junction="roundabout", oneway="yes"),
            way(4, [11, 20]), way(5, [20, 21]), way(6, [12, 22]), way(7, [13, 23], highway="footway")]

    def run(**kw):
        net = Network(ways, profile)
        for e in net.edges:
            if e.way.id == 1:
                e.role = "core"
        st = visible_roads(net, local_xy(loc), loc, frozenset({"tertiary", "footway"}), 0.0, 60.0,
                           in_sight=lambda lon, lat: (lat - LAT) / DY < 195, sight_m=300.0, **kw)
        ll = {**loc, **st["locations"]}
        out = {}
        for e in [e for e in net.edges if e.role == "visible"] + st["partial"]:
            p = [((ll[n][0] - 11.5) / DX, (ll[n][1] - LAT) / DY) for n in e.node_ids()]
            out[e.way.id] = out.get(e.way.id, 0) + sum(math.dist(a, b) for a, b in zip(p, p[1:]))
        return out

    got = run(round_arm_m=80.0)
    assert 70 < got[3] < 76 and 75 < got[4] + got[5] < 85 and 75 < got[6] < 85 and 7 not in got
    assert not {5, 6} & set(run())


def test_hidden_through_road_gives_a_junction(profile):
    """Straße und abzweigender Schotterweg: Die geradeaus weiterführende, sonst verborgene Straße kommt 60 m weit dazu."""
    from array import array

    from osm2ets.extras import local_xy, visible_roads
    from osm2ets.network import Network
    from osm2ets.osmread import Way

    def run(side_tags, side=(200, 50), **kw):
        loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(300, 0), 4: _pt(0, 50), 5: _pt(0, 400), 6: _pt(*side)}
        tags = [(1, [1, 2, 3], {"highway": "secondary"}), (2, [2, 4, 5], {"highway": "unclassified"}), (3, [4, 6], side_tags)]
        net = Network([Way(id=i, nodes=array("q", n), tags=t) for i, n, t in tags], profile)
        for e in net.edges:
            if e.way.id == 1:
                e.role = "core"
        st = visible_roads(net, local_xy(loc), loc, frozenset({"track", "unclassified"}), 0.0, 50.5, **kw)
        ll = {**loc, **st["locations"]}
        shown = [e for e in net.edges if e.role == "visible"] + st["partial"]
        return max((ll[n][1] - LAT) / DY for e in shown if e.way.id == 2 for n in e.node_ids()), st["through"]

    gravel, paved = {"highway": "track"}, {"highway": "track", "surface": "asphalt"}
    assert run(gravel)[0] < 55
    for tags in (gravel, paved):                                   # quer abzweigend: auch zwei Straßen, die scharf umknicken
        top, n = run(tags, through_m=60.0)
        assert 108 < top < 112 and n == 1
    # zwei befestigte Straßen, die sanft ineinander übergehen, sind eine Kurve
    assert run(paved, side=(28, 100), through_m=60.0) == (run(paved, side=(28, 100))[0], 0)


def test_short_gaps_up_to_a_shown_road_are_closed(profile):
    """Lücken im Netz: eine 39-m-Kante zwischen zwei gezeigten Wegen und der Rest eines Wegs 40 m vor der nächsten Straße."""
    from array import array

    from osm2ets.extras import local_xy, visible_roads
    from osm2ets.network import Network
    from osm2ets.osmread import Way

    # 1 Strecke; 2 und 3 zweigen ab (ganz in der Nähe), 4 verbindet sie im Bogen darüber, 5 führt 300 m weit weg;
    # 6 geht vom Ende von 2 zu einer zweiten Strecke (7): nah sind die 46 m an ihr, dazwischen fehlen 40 m
    loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(300, 0), 4: _pt(0, 45), 5: _pt(25, 45), 6: _pt(25, 0), 7: _pt(-300, 66),
           8: _pt(12.5, 60), 9: _pt(-10, 131), 10: _pt(-200, 131), 11: _pt(200, 131)}

    def run(**kw):
        tags = [(1, [1, 2, 6, 3], "secondary"), (2, [2, 4], "track"), (3, [6, 5], "track"), (4, [4, 8, 5], "track"), (5, [4, 7], "track"),
                (6, [4, 9], "track"), (7, [10, 9, 11], "secondary")]
        net = Network([Way(id=i, nodes=array("q", n), tags={"highway": h}) for i, n, h in tags], profile)
        for e in net.edges:
            if e.way.id in (1, 7):
                e.role = "core"
        st = visible_roads(net, local_xy(loc), loc, frozenset({"track"}), 0.0, 46.0, min_m=10.0, tol_m=2.0, gap_m=20.0, **kw)
        ll = {**loc, **st["locations"]}
        length = {}
        for e in [e for e in net.edges if e.role == "visible"] + st["partial"]:
            pts = [ll[n] for n in e.node_ids()]
            length[e.way.id] = length.get(e.way.id, 0) + sum(math.hypot((q[0] - p[0]) / DX, (q[1] - p[1]) / DY) for p, q in zip(pts, pts[1:]))
        return length, st["links"]

    before, n0 = run()
    after, n1 = run(link_m=50.0)
    assert n0 == 0 and 4 not in before and before[6] < 60
    assert n1 == 2 and 38 < after[4] < 40 and 85 < after[6] < 88
    assert after.get(5, 0) == before.get(5, 0) < 60                # lange Kante bleibt weg


def test_profile_passes_the_network_settings_on(tmp_path):
    """Die Einstellungen für Lücken und Einmündungen kommen aus dem Profil an (0 = aus)."""
    from pathlib import Path

    import osm2ets
    from osm2ets.config import load_profile

    shipped = Path(osm2ets.__file__).parent / "profiles" / "de.yaml"
    own = tmp_path / "own.yaml"
    own.write_text(shipped.read_text(encoding="utf-8").replace("visible_through_m: 60", "visible_through_m: 0")
                   .replace("visible_link_m: 50", "visible_link_m: 25").replace("visible_stretch_m: 50", "visible_stretch_m: 0").replace("visible_join_m: 150", "visible_join_m: 0"), encoding="utf-8")
    a, b = load_profile("de").extras, load_profile(str(own)).extras
    assert (a["visible_through_m"], a["visible_link_m"], a["visible_stretch_m"]) == (60, 50, 50)
    assert (a["visible_join_m"], b["visible_join_m"]) == (150, 0)
    assert (b["visible_through_m"], b["visible_link_m"], b["visible_stretch_m"]) == (0, 25, 0)


def _net(loc, ways, profile, core=(1,)):
    from array import array

    from osm2ets.network import Network
    from osm2ets.osmread import Way
    net = Network([Way(id=i, nodes=array("q", n), tags=t) for i, n, t in ways], profile)
    for e in net.edges:
        if e.way.id in core:
            e.role = "core"
    return net


def _shown(net, st, loc):
    """Gezeigte Länge (m) je OSM-Weg."""
    ll, out = {**loc, **st["locations"]}, {}
    for e in [e for e in net.edges if e.role == "visible"] + st["partial"]:
        pts = [ll[n] for n in e.node_ids()]
        out[e.way.id] = out.get(e.way.id, 0) + sum(math.hypot((q[0] - p[0]) / DX, (q[1] - p[1]) / DY) for p, q in zip(pts, pts[1:]))
    return out


def test_roads_seen_from_afar_are_shown(profile):
    """Wohnstraße mit einer Zufahrt 100 m neben der Strecke, dazu eine Runde um eine Halle: nirgends in visible_near_m, aber zu
    sehen, ebenso ein Fußweg. Ohne visible_stretch_m fehlten sie samt allen Abzweigen; kurze freistehende Stücke bleiben weg."""
    from osm2ets.extras import local_xy, visible_roads

    road, track, foot = {"highway": "residential"}, {"highway": "track"}, {"highway": "footway"}
    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(-200, 100), 4: _pt(0, 100), 5: _pt(200, 100), 6: _pt(0, 160),
           7: _pt(-200, 130), 8: _pt(200, 130), 11: _pt(-280, -150), 12: _pt(-240, -150), 13: _pt(100, -150), 14: _pt(160, -150),
           21: _pt(-150, -100), 22: _pt(-110, -100), 23: _pt(-110, -140), 24: _pt(-150, -140)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [3, 4, 5], road), (3, [4, 6], {"highway": "service"}), (4, [7, 8], foot),
            (5, [11, 12], track), (6, [13, 14], track), (7, [21, 22, 23, 24, 21], {"highway": "service"})]

    def run(in_sight=lambda lon, lat: True, skip=(), **kw):
        net = _net(loc, ways, profile)
        st = visible_roads(net, local_xy(loc), loc, frozenset({"residential", "service", "track", "footway"}), 0.0, 60.0, in_sight=in_sight,
                           sight_m=300.0, near_only=frozenset(e.idx for e in net.edges if e.way.id in skip), **kw)
        return _shown(net, st, loc), st

    assert run()[0] == {}
    far, st = run(stretch_m=50.0)
    assert sorted(far) == [2, 3, 4, 6, 7] and abs(far[4] - 400) < 2
    assert abs(far[2] - 400) < 2 and abs(far[3] - 60) < 1 and abs(far[6] - 60) < 1 and abs(far[7] - 160) < 2
    assert abs(st["seen_m"] - 1120) < 5          # samt dem weggelassenen 40-m-Stück
    # nur bis x = 50 zu sehen: dort endet die Wohnstraße, ihre Zufahrt bleibt ganz
    half = run(in_sight=lambda lon, lat: (lon - 11.5) / DX < 50, stretch_m=50.0)[0]
    assert 245 < half[2] < 265 and abs(half[3] - 60) < 1 and 6 not in half
    # Wege einer Firmenfläche mit Depot nur, wenn sie nah an der Strecke liegen
    assert sorted(run(skip=(3, 7), stretch_m=50.0)[0]) == [2, 4, 6]


def test_short_far_pieces_leave_nothing_behind(profile):
    """Ein Stern aus kurzen Stücken, zusammen gerade lang genug: Seine Arme entfallen als Stummel, das 2-m-Stück dazwischen bleibt
    nicht allein in der Wiese stehen."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 31: _pt(-100, 200), 32: _pt(-98, 200), 33: _pt(-100, 213), 34: _pt(-112, 200),
           35: _pt(-98, 196), 36: _pt(-78, 200)}
    road = {"highway": "residential"}
    ways = [(1, [1, 2], {"highway": "secondary"}), (8, [31, 32], road), (9, [31, 33], road), (10, [31, 34], road), (11, [32, 35], road),
            (12, [32, 36], road)]
    net = _net(loc, ways, profile)
    st = visible_roads(net, local_xy(loc), loc, frozenset({"residential"}), 0.0, 60.0, in_sight=lambda lon, lat: True, sight_m=300.0, stretch_m=50.0)
    assert st["seen_m"] > 50 and _shown(net, st, loc) == {}


def test_hidden_part_of_a_road_is_closed(profile):
    """Dorfstraße, 110 m hinter Häusern verschwunden, über einen Knoten hinweg bis zur gezeigten Querstraße: läuft durch. Zu lange
    Lücken, Feldwege und Straßen, hinter denen nichts mehr kommt, bleiben offen."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(500, 0), 3: _pt(-200, 100), 4: _pt(60, 100), 5: _pt(150, 100), 6: _pt(150, 40), 7: _pt(150, 160), 8: _pt(60, 200)}

    def run(hidden=(40, 145), join=150.0, hw="residential", cross=True):
        ways = [(1, [1, 2], {"highway": "secondary"}), (2, [3, 4, 5], {"highway": hw}), (4, [4, 8], {"highway": "service"})]
        if cross:
            ways.append((3, [6, 5, 7], {"highway": "residential"}))
        net = _net(loc, ways, profile)

        def seen(lon, lat):
            x, y = (lon - 11.5) / DX, (lat - LAT) / DY
            return y < 170 and not (y > 95 and hidden[0] < x < hidden[1] and abs(y - 100) < 3) and not 50 < x < 70
        return _shown(net, visible_roads(net, local_xy(loc), loc, frozenset({"residential", "service", "track"}), 0.0, 60.0, in_sight=seen, sight_m=300.0,
                                         stretch_m=50.0, link_m=0.0, join_m=join), loc)

    assert abs(run()[2] - 350) < 2 and 4 not in run()
    assert run(join=0.0)[2] < 260 and run(join=80.0)[2] < 260 and run(hw="track")[2] < 260 and run(hidden=(40, 160), cross=False)[2] < 260
    assert abs(run(hidden=(40, 160))[2] - 350) < 2


def test_hidden_road_behind_a_driveway_reaches_the_hidden_cross_road(profile):
    """Nebenstraße nach Norden, am Knoten 4 zweigt eine gezeigte Einfahrt ab, dahinter verdecken Häuser sie bis zur Querstraße, die dort
    selbst verdeckt ist: beide Lücken werden geschlossen, unabhängig von der Reihenfolge der Wege."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(0, 0), 4: _pt(0, 60), 5: _pt(0, 120), 6: _pt(-60, 60), 7: _pt(-200, 120), 8: _pt(200, 120)}
    side, drive, cross = {"highway": "residential"}, {"highway": "service", "service": "driveway"}, {"highway": "residential"}
    for a, b in ((2, 4), (4, 2)):
        net = _net(loc, [(1, [1, 3, 2], {"highway": "secondary"}), (a, [3, 4, 5], side), (3, [4, 6], drive), (b, [7, 5, 8], cross)], profile)

        def seen(lon, lat):
            x, y = (lon - 11.5) / DX, (lat - LAT) / DY
            return y < 62 or abs(x) > 50
        got = _shown(net, visible_roads(net, local_xy(loc), loc, frozenset({"residential", "service"}), 0.0, 60.0, in_sight=seen, sight_m=300.0,
                                        stretch_m=50.0, link_m=0.0, join_m=150.0), loc)
        assert abs(got[a] - 120) < 2 and abs(got[b] - 400) < 2


def test_three_roads_without_an_opposite_pair_get_the_through_road(profile):
    """Landstraße, die hinter einer Kreuzung nicht mehr zu sehen ist, und zwei Seitenstraßen, beide zur selben Seite: Ohne ihre Fortsetzung läge
    kein Paar gegenüber, 60 m davon kommen dazu."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(0, 100), 4: _pt(0, 200), 5: _pt(0, 400), 6: _pt(150, 180)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [3, 4, 5], {"highway": "tertiary"}), (3, [4, 6], {"highway": "residential"}),
            (4, [4, 7], {"highway": "residential"})]
    for x, y, want in ((100, 110, 160), (-150, 200, 100)):             # Seitenstraßen gegenüber: Einmündung geht auch so
        ll = {**loc, 7: _pt(x, y)}
        net = _net(ll, ways, profile)
        st = visible_roads(net, local_xy(ll), ll, frozenset({"tertiary", "residential"}), 0.0, 60.0,
                           in_sight=lambda lon, lat: (lat - LAT) / DY < 200.5, sight_m=300.0, stretch_m=50.0, through_m=60.0)
        assert abs(_shown(net, st, ll)[2] - want) < 5


def test_no_stub_between_a_road_and_a_footway(profile):
    """5 m Zufahrt zwischen Straße und Radweg daneben, dahinter nicht mehr zu sehen: kein Stummel. Sieht man sie weiter, kommt sie ganz."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(-100, 100), 4: _pt(0, 100), 5: _pt(100, 100), 6: _pt(-100, 105), 7: _pt(0, 105),
           8: _pt(100, 105), 9: _pt(0, 200)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [3, 4, 5], {"highway": "tertiary"}), (3, [6, 7, 8], {"highway": "path"}),
            (4, [4, 7], {"highway": "service"}), (5, [7, 9], {"highway": "service"})]
    for far, want in ((106, [2, 3]), (300, [2, 3, 4, 5])):
        net = _net(loc, ways, profile)
        st = visible_roads(net, local_xy(loc), loc, frozenset({"tertiary", "service", "path"}), 0.0, 60.0,
                           in_sight=lambda lon, lat: (lat - LAT) / DY < far, sight_m=300.0, stretch_m=50.0, link_m=50.0)
        assert sorted(_shown(net, st, loc)) == want


def test_track_that_carries_a_path_on_to_the_next_road(profile):
    """Ein Fußweg endet 20 m vor einem Feldweg, ein kurzes Stück Feldweg führt hin: Es gehört dazu. Läuft der Fußweg dort weiter, bleibt es ein Stummel."""
    from osm2ets.extras import local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(300, 0), 3: _pt(0, 30), 4: _pt(0, 100), -5: _pt(0, 100), 5: _pt(0, 120), 6: _pt(-150, 120), 7: _pt(150, 120), 8: _pt(60, 100)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [3, -5], {"highway": "path"}), (3, [4, 5], {"highway": "track"}), (4, [6, 5, 7], {"highway": "track"})]
    for on, want in (([], [2, 3, 4]), ([(5, [-5, 8], {"highway": "path"})], [2, 4, 5])):
        net = _net(loc, ways + on, profile)
        st = visible_roads(net, local_xy(loc), loc, frozenset({"track", "path"}), 0.0, 150.0, link_m=50.0, twins={-5: 4})
        assert sorted(_shown(net, st, loc)) == want


def test_road_goes_on_behind_its_cut_end(profile):
    """Eine Straße, die die Stufe nach 50 m abschneidet (extend_ends), geht ab dem Schnittknoten als Sichtstück weiter, solange man
    sie sieht – auch ihre Abzweige; der Schnittknoten verbindet beide."""
    from osm2ets.extras import extend_ends, local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(0, 150), 4: _pt(0, 600), 5: _pt(100, 150)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [2, 3, 4], {"highway": "tertiary"}), (3, [3, 5], {"highway": "service"})]
    classes = frozenset({"tertiary", "service"})
    net = _net(loc, ways, profile)
    ends = extend_ends(net, local_xy(loc), loc, classes, 50.0)
    (part,), (src,) = ends["partial"], ends["partial_src"]
    cut = part.node_ids()[-1]
    assert cut < 0 and net.edges[src].way.id == 2
    ll = {**loc, **ends["locations"]}
    kw = dict(extra_edges=[part], blocked=frozenset([src]), in_sight=lambda lon, lat: (lat - LAT) / DY < 300, sight_m=300.0, stretch_m=50.0)
    st = visible_roads(net, local_xy(ll), ll, classes, 0.0, 40.0, rests={src: [(cut, 2)]}, **kw)
    shown = _shown(net, st, ll)
    assert abs(shown[3] - 100) < 1 and 245 < shown[2] < 265      # von 50 m bis hinter den letzten sichtbaren Punkt (300 m)
    assert sum(cut in e.node_ids() for e in st["partial"]) == 1 and st["continued"] == {src}


def test_short_rest_behind_a_cut_end_stays(profile):
    """Von einer weitergeführten Straße bleiben 20 m bis zum nächsten OSM-Weg, dahinter 11 m und dann ein langes Stück: alles gehört
    dazu, sonst fehlte mitten in der Straße ein Stück."""
    from osm2ets.extras import extend_ends, local_xy, visible_roads

    loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(0, 70), 4: _pt(0, 81), 5: _pt(0, 160)}
    ways = [(1, [1, 2], {"highway": "secondary"}), (2, [2, 3], {"highway": "tertiary"}), (3, [3, 4], {"highway": "tertiary"}), (4, [4, 5], {"highway": "tertiary"})]
    classes = frozenset({"tertiary"})
    net = _net(loc, ways, profile)
    ends = extend_ends(net, local_xy(loc), loc, classes, 50.0)
    (part,), (src,) = ends["partial"], ends["partial_src"]
    ll = {**loc, **ends["locations"]}
    st = visible_roads(net, local_xy(ll), ll, classes, 0.0, 40.0, rests={src: [(part.node_ids()[-1], 2)]}, extra_edges=[part], blocked=frozenset([src]),
                       in_sight=lambda lon, lat: True, sight_m=300.0, stretch_m=50.0)
    shown = _shown(net, st, ll)
    assert abs(shown[2] - 20) < 1 and abs(shown[3] - 11) < 1 and abs(shown[4] - 79) < 1


def test_drivable_road_and_its_visible_rest_share_a_node(tmp_path, profile):
    """Ganzer Lauf mit Geländemodell: Von der Landstraße an der Ausfahrt gehören zur Stufe 50 m, dahinter geht sie als eigenes Stück
    mit der Rolle visible weiter. Beide hängen an einem gemeinsamen Knoten, dort ist kein offenes Ende (sonst Sperrbake und Lücke)."""
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin

    nodes = {1: _pt(-800, 0), 5: _pt(0, 0), 4: _pt(800, 0), 11: _pt(800, 30), 14: _pt(-800, 30), 21: _pt(150, -60), 22: _pt(170, -900), 23: _pt(700, -300)}
    mw, st = {"highway": "motorway", "ref": "A 1", "oneway": "yes", "lanes": "2"}, {"highway": "secondary", "ref": "St 1"}
    ways = [(1, [1, 5, 4], mw), (11, [11, 14], mw), (21, [5, 21], {"highway": "motorway_link", "oneway": "yes"}), (22, [21, 22], st), (23, [21, 23], st)]
    dem = tmp_path / "flat.tif"
    with rasterio.open(dem, "w", driver="GTiff", width=400, height=400, count=1, dtype="float32", crs="EPSG:4326",
                       transform=from_origin(11.5 - 2000 * DX, LAT + 2000 * DY, 10 * DX, 10 * DY)) as ds:
        ds.write(np.full((400, 400), 300.0, "float32"), 1)
    model = build(str(write_osm(tmp_path / "e.osm", nodes, ways)), profile, "L1", dem_path=str(dem))
    st1 = [r for r in model["roads"] if 22 in r["runs"][0]["osm_ways"]]
    drive, seen = [next(r for r in st1 if r["role"] == role) for role in ("connector", "visible")]
    assert 45 < drive["length_m"] < 55 and seen["length_m"] > 200
    mine, theirs = [{r[k].get("osm_node"): r[k] for k in ("start", "end")} for r in (drive, seen)]
    common = set(mine) & set(theirs) - {None}
    assert len(common) == 1 and next(iter(common)) < 0
    assert all(e["kind"] == "node" and not e.get("open") for ends in (mine, theirs) for n, e in ends.items() if n in common)
    assert [e.get("open") for n, e in theirs.items() if n not in common] == [True]


def test_short_path_from_a_track_to_a_path(tmp_path, profile):
    """Ein kurzer Trampelpfad aus zwei OSM-Wegen führt vom Ende eines Feldwegs zu einem anderen Pfad: Er bleibt, obwohl Fußwege am Feldweg
    einen eigenen Knoten haben. informal steht im Zwischenformat, außer bei befestigter Oberfläche."""
    nodes = {911: _pt(-300, -40), 912: _pt(0, -40), 921: _pt(4, -38), 931: _pt(18, -32), 932: _pt(-60, -25), 933: _pt(300, -32)}
    ways = [(911, [911, 912], {"highway": "track"}), (921, [912, 921], {"highway": "path", "informal": "yes", "surface": "dirt"}),
            (922, [921, 931], {"highway": "path", "informal": "yes"}), (931, [932, 931, 933], {"highway": "path", "informal": "yes", "surface": "asphalt"})]
    _motorway(nodes, ways)
    roads = _visible(build(str(write_osm(tmp_path / "p.osm", nodes, ways)), profile, "L1"))
    runs = {w: (r, x) for r in roads for x in r["runs"] for w in x["osm_ways"]}
    assert {911, 921, 931} <= set(runs)
    link, run = runs[921]
    assert link["end"].get("osm_node") == 931 and math.dist(link["points"][0], runs[911][0]["points"][-1]) < 0.5
    assert run["surface"] == "ground" and runs[931][1]["surface"] is None
    assert run["informal"] is True and not runs[931][1]["informal"] and not runs[911][1]["informal"]
