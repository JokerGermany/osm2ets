# SPDX-License-Identifier: GPL-3.0-or-later
"""Sichtstücke: Straßen höherer Stufen, die man von der Strecke aus sieht (extras.visible_roads)."""
import math

import numpy as np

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
    Jetzt bleibt der Weg am Stück."""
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
    assert cuts == 2, [(r["id"], r["start"]["kind"], r["end"]["kind"]) for r in vis]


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
    low = Sight(flat, 300.0, [(box(-50, 50, 60, 60), 1.0)])
    low.add_eyes(road)
    assert low.seen((0, 100))
    hill = Sight(lambda xy: np.where(np.abs(xy[:, 1] - 80) < 15, 6.0, 0.0), 300.0)
    hill.add_eyes(road)
    assert hill.seen((0, 50)) and not hill.seen((0, 150))


def test_visible_piece_goes_on_while_in_sight(profile):
    """Abzweig an einer Straße der Stufe: ohne Sichtprüfung 60 m, mit ihr bis hinter den letzten sichtbaren Punkt –
    über den nächsten Knoten hinweg; ein Fußweg ebenso, aber nur geradeaus und nicht in die Straße."""
    from osm2ets.extras import local_xy, visible_roads
    from osm2ets.network import Network
    from osm2ets.osmread import Way
    from array import array

    def way(i, nodes, hw):
        return Way(id=i, nodes=array("q", nodes), tags={"highway": hw})

    loc = {1: _pt(-300, 0), 2: _pt(0, 0), 3: _pt(300, 0), 4: _pt(0, 100), 5: _pt(0, 500), 6: _pt(200, 0), 7: _pt(200, 400),
           8: _pt(100, 0), 9: _pt(100, 120), 10: _pt(20, 120), 11: _pt(180, 120), 12: _pt(100, 240)}
    side = []

    def run(**kw):
        net = Network([way(1, [1, 2, 6, 3], "secondary"), way(2, [2, 4], "track"), way(3, [4, 5], "track"), way(4, [6, 7], "footway")] + side, profile)
        for e in net.edges:
            if e.way.id == 1:
                e.role = "core"
        st = visible_roads(net, local_xy(loc), loc, frozenset({"track", "footway", "path"}), 0.0, 60.0, **kw)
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
    # Fußweg endet an einem Knoten mit Quer-Fußweg und geradeaus einem Feldweg: dort ist Schluss
    side[:] = [way(5, [8, 9], "path"), way(6, [9, 10], "path"), way(7, [9, 11], "path"), way(8, [9, 12], "track")]
    stop = run(in_sight=lambda lon, lat: (lat - LAT) / DY < 250, sight_m=300.0)
    assert 115 < stop["path"] < 125
    side.clear()
    # 30 m verdeckt um den Knoten bei 100 m: dahinter geht es weiter, bei 60 m Verdecktem nicht
    dip = run(in_sight=lambda lon, lat: not 80 < (lat - LAT) / DY < 110 and (lat - LAT) / DY < 250, sight_m=300.0)
    assert 250 < dip["track"] < 270
    far = run(in_sight=lambda lon, lat: not 80 < (lat - LAT) / DY < 140 and (lat - LAT) / DY < 250, sight_m=300.0)
    assert 80 < far["track"] < 100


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
                   .replace("visible_link_m: 50", "visible_link_m: 25"), encoding="utf-8")
    a, b = load_profile("de").extras, load_profile(str(own)).extras
    assert (a["visible_through_m"], a["visible_link_m"]) == (60, 50) and (b["visible_through_m"], b["visible_link_m"]) == (0, 25)
