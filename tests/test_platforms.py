# SPDX-License-Identifier: GPL-3.0-or-later
"""Bahnsteige (platforms) und die Gleise, die an ihnen entlanglaufen (rail.rail_sections)."""
import math
from array import array

from pytest import approx
from shapely.geometry import box

from osm2ets.network import Network
from osm2ets.osmread import Way
from osm2ets.pipeline import build
from osm2ets.platforms import platform_height, platform_tracks, platform_ways, read_platforms

from .conftest import write_osm
from .test_visible import _motorway, _pt

PLATFORM = {"railway": "platform", "area": "yes", "public_transport": "platform"}


def _box(nodes, first, x0, x1, y0, y1):
    """Rechteck als vier Knoten ab ``first``; Knotenliste des geschlossenen Wegs."""
    nodes.update({first: _pt(x0, y0), first + 1: _pt(x1, y0), first + 2: _pt(x1, y1), first + 3: _pt(x0, y1)})
    return [first, first + 1, first + 2, first + 3, first]


def _rails(model):
    return [r for r in model["roads"] if r["role"] == "rail"]


def _ends(rails):
    """Südlichster und nördlichster Punkt der Gleise [x, z]."""
    pts = sorted(((p[0], p[2]) for r in rails for p in r["points"]), key=lambda q: q[1])
    return pts[-1], pts[0]


def _beyond(rails, ring):
    """So weit (m) reicht das Gleis im Süden über den Bahnsteig hinaus."""
    end = _ends(rails)[0]
    assert end[1] > max(q[1] for q in ring)
    return min(math.dist(end, q) for q in ring)


def test_track_runs_on_along_a_platform(tmp_path, profile):
    """Gleis unter der Autobahn hindurch: 300 m beiderseits in der Karte. Ein Bahnsteig 150 m hinter dem Ende (höchstens gap_m) gehört dazu, das
    Gleis läuft an ihm entlang und ein Stück weiter – auch über die Wegegrenze am Bahnsteig; einer 900 m weiter bleibt weg."""
    nodes = {21: _pt(0, -2000), 22: _pt(0, -550), 23: _pt(0, 2000)}
    ways = [(21, [21, 22], {"railway": "rail"}), (22, [22, 23], {"railway": "rail", "maxspeed": "80"})]
    _motorway(nodes, ways, bridge_x=0)
    ways += [(41, _box(nodes, 41, 2, 5, -460, -620), dict(PLATFORM, ref="1", height="0.55", shelter="yes", bench="no", lit="yes", surface="asphalt")),
             (51, _box(nodes, 51, 2, 5, 1250, 1400), PLATFORM)]
    path = str(write_osm(tmp_path / "p.osm", nodes, ways))
    model = build(path, profile, "L1")
    (p,) = model["platforms"]
    assert {k: p[k] for k in ("osm", "ref", "height", "surface", "shelter", "bench", "bin", "lit")} == \
        {"osm": "w41", "ref": "1", "height": 0.55, "surface": "asphalt", "shelter": True, "bench": False, "bin": False, "lit": True}
    sides = sorted(math.dist(a, b) for a, b in zip(p["ring"], p["ring"][1:] + p["ring"][:1]))
    assert len(sides) == 4 and abs(sides[0] - 3) < 0.05 and abs(sides[-1] - 160) < 0.5
    # 30 m hinter dem Bahnsteig hört das Gleis auf; nach Norden bleibt es wie ohne ihn
    assert 25 < _beyond(_rails(model), p["ring"]) < 40
    assert model["stats"]["platforms"] == {"read": 2, "near": 1} and model["stats"]["railway"]["stations"] == 1
    assert "platforms" not in model["stats"]["railway"]
    profile.railway["platforms"] = False
    without = build(path, profile, "L1")
    (south, north), (short, same) = _ends(_rails(model)), _ends(_rails(without))
    assert not without["platforms"] and south[1] - short[1] > 300 and math.dist(north, same) < 1


def test_platform_beside_a_passing_loop(tmp_path, profile):
    """Zwischen Bahnsteig und durchgehendem Gleis liegt ein Überholgleis: Beide laufen am ganzen Bahnsteig entlang, und er gehört dazu."""
    nodes = {21: _pt(0, -2000), 22: _pt(0, -700), 23: _pt(0, -200), 24: _pt(0, 2000), 31: _pt(5, -650), 32: _pt(5, -250)}
    ways = [(21, [21, 22, 23, 24], {"railway": "rail"}), (31, [22, 31, 32, 23], {"railway": "rail", "service": "siding"})]
    _motorway(nodes, ways, bridge_x=0)
    ways.append((41, _box(nodes, 41, 7, 10, -400, -550), PLATFORM))
    model = build(str(write_osm(tmp_path / "s.osm", nodes, ways)), profile, "L1")
    assert [p["osm"] for p in model["platforms"]] == ["w41"]
    side = [r for r in _rails(model) if r["runs"][0].get("service") == "siding"]
    ring = model["platforms"][0]["ring"]
    assert side and _beyond(side, ring) > 10 and _beyond(_rails(model), ring) > 20


def test_short_stub_stays_as_far_as_the_platform(tmp_path, profile):
    """Ein 160 m langer Weg des Gleises, hinter dem es aus der Sichtweite biegt, entfällt als kurzer Stummel – an einem Bahnsteig bleibt er bis
    dahinter."""
    nodes = {21: _pt(-700, -200), 22: _pt(0, -200), 23: _pt(160, -200), 24: _pt(160, -1500)}
    ways = [(21, [21, 22], {"railway": "rail"}), (22, [22, 23], {"railway": "rail", "maxspeed": "80"}), (23, [23, 24], {"railway": "rail"})]
    _motorway(nodes, ways)

    def length(name):
        model = build(str(write_osm(tmp_path / name, nodes, ways)), profile, "L1")
        return sum(r["length_m"] for r in _rails(model)), len(model["platforms"])
    assert length("a.osm") == (approx(700, abs=3), 0)
    ways.append((41, _box(nodes, 41, 20, 70, -205, -202), PLATFORM))
    got, count = length("b.osm")
    assert count == 1 and 800 < got < 812


def test_ways_lead_to_the_platforms(tmp_path, profile):
    """Ein Fußweg vom nächsten Weg der Karte zum Bahnsteig kommt in die Karte, auch wenn er dort in OSM als Sackgasse endet und noch 0,5 m fehlen: der
    kürzeste, nicht der auf dem Bahnsteig, nicht der über 150 m lange, und keiner zu einem Bahnsteig ohne Gleis der Karte."""
    import numpy as np

    from osm2ets.platforms import Platform
    xy = {1: (0, 0), 2: (0, 200), 10: (30, 0), 11: (30, 100), 12: (30, 200), 20: (6.4, 60), 21: (20, 60), 22: (30, 60), 23: (20, 90), 24: (30, 90),
          30: (4, 60), 31: (4, 140), 40: (6, 150), 41: (6, 400), 42: (30, 400), 50: (506, 60), 51: (530, 60)}
    rail = Network([Way(1, array("q", [1, 2]), {"highway": "railway", "railway": "rail"})], profile).edges
    road = Network([Way(2, array("q", [10, 22, 24, 11, 12, 51]), {"highway": "residential"})], profile).edges
    for e, role in ((rail[0], "rail"), (road[0], "visible")):
        e.role = role
    foot = {"highway": "footway"}
    ways = [Way(3, array("q", [20, 21, 22]), foot), Way(4, array("q", [21, 23, 24]), foot), Way(5, array("q", [30, 31]), foot),
            Way(6, array("q", [40, 41, 42, 12]), foot), Way(7, array("q", [50, 51]), foot)]
    plats = [Platform("w1", {}, ((2, 50), (6, 50), (6, 150), (2, 150)), True), Platform("w2", {}, ((502, 50), (506, 50), (506, 150), (502, 150)), True)]
    got = platform_ways(plats, ways, rail + road, xy, profile, lambda ll: np.asarray(ll, float))
    assert sorted((e.way.id, *sorted((e.u, e.v)), e.role) for e in got) == [(3, 20, 21, "visible"), (3, 21, 22, "visible")]
    # 1 m neben der Einmündung einer anderen Straße: er endet an deren Knoten, sonst bliebe dort ein Stück Straße, das für das Spiel zu kurz ist
    xy |= {25: (30, 61), 26: (90, 61)}
    streets = [Way(2, array("q", [10, 22, 25, 11, 12]), {"highway": "residential"}), Way(8, array("q", [25, 26]), {"highway": "residential"})]
    for more in ([], ways[:1]):         # die Straße am Fußweg geteilt oder nicht
        road = [e for e in Network(streets + more, profile).edges if e.highway == "residential"]
        for e in road:
            e.role = "visible"
        got = platform_ways(plats, ways[:1], rail + road, xy, profile, lambda ll: np.asarray(ll, float))
        assert [e.node_ids() for e in got] == [[20, 21, 25]] and list(ways[0].nodes) == [20, 21, 22]
    # in der ganzen Kette: Den Fußweg an der Autobahn sieht man, die Sackgasse von ihm zum Bahnsteig kommt nur seinetwegen dazu
    nodes = {21: _pt(0, -2000), 23: _pt(0, 2000), 31: _pt(60, -900), 32: _pt(60, -150), 33: _pt(60, 0), 34: _pt(5, -150)}
    ways = [(21, [21, 23], {"railway": "rail"}), (31, [31, 32, 33], foot), (32, [34, 32], dict(foot, surface="paving_stones"))]
    _motorway(nodes, ways, bridge_x=0)
    ways.append((41, _box(nodes, 41, 2, 5, -110, -250), PLATFORM))
    path = str(write_osm(tmp_path / "w.osm", nodes, sorted(ways)))
    for on in (True, False):
        profile.railway["platforms"] = on
        shown = {w: run for r in build(path, profile, "L1")["roads"] for run in r["runs"] for w in run["osm_ways"]}
        assert 31 in shown and (32 in shown) == on


def test_track_stops_before_the_next_level_crossing(profile):
    """Hinter dem Bahnsteig läuft das Gleis 30 m weiter, höchstens aber bis 15 m vor eine Straße, die es kreuzt; neben dem Bahnsteig und auf dem
    Weg zu ihm zählt ein Übergang nicht. Über einen Knoten geht es geradeaus, nicht in den Abzweig."""
    xy = {1: (0, 0), 2: (0, 300), 3: (0, 440), 4: (0, 800), 5: (60, 340), 6: (0, 350)}
    rail = {"highway": "railway", "railway": "rail"}
    net = Network([Way(1, array("q", [1, 2]), rail), Way(2, array("q", [2, 6, 3, 4]), rail), Way(3, array("q", [2, 5]), rail)], profile)
    at = {e.way.id: e.idx for e in net.edges}
    platform = box(2, 330, 5, 400)

    def reach(crossings):
        got, count = platform_tracks(net, xy, [(at[1], 0, 180)], [platform], 200, crossings=frozenset(crossings), before_m=15)
        assert count == 1 and at[3] not in {ei for ei, _, _ in got}
        assert min(a for ei, a, _ in got if ei == at[1]) == 180 and max(b for ei, _, b in got if ei == at[1]) == 300
        return 300 + max(b for ei, _, b in got if ei == at[2])
    assert 430 <= reach(()) < 440
    assert reach({3}) == 425
    assert 430 <= reach({6}) < 440
    # zu weit vom gezeigten Gleis entfernt
    assert platform_tracks(net, xy, [(at[1], 0, 50)], [platform], 200) == ([], 0)


def test_read_platforms(tmp_path):
    """Fläche, Linie und Multipolygon; nicht im Tunnel, unter der Erde oder im Gebäude; Bushaltestellen und Bahnsteigkanten zählen nicht."""
    nodes = {1: _pt(0, 0), 2: _pt(100, 0)}
    line = {"railway": "platform"}
    ways = [(1, _box(nodes, 11, 0, 100, 0, 3), PLATFORM), (2, [1, 2], dict(line, width="2.5")), (3, _box(nodes, 31, 0, 100, 10, 13), line)]
    ways += [(10 + k, _box(nodes, 100 + 10 * k, 0, 100, 20, 23), dict(PLATFORM, **t))
             for k, t in enumerate(({"layer": "-1"}, {"level": "-2"}, {"tunnel": "yes"}, {"location": "underground"}, {"indoor": "yes"}))]
    ways += [(20, _box(nodes, 200, 0, 100, 30, 33), {"highway": "platform", "public_transport": "platform"}), (21, [1, 2], {"railway": "platform_edge"})]
    # Außenring aus zwei Wegen, innen eine Treppe
    ring = _box(nodes, 300, 0, 100, 40, 50)
    ways += [(30, ring[:3], {}), (31, ring[2:], {}), (32, _box(nodes, 310, 40, 60, 44, 46), {})]
    rel = [(7, [("w", 30, "outer"), ("w", 31, "outer"), ("w", 32, "inner")], {"type": "multipolygon", "railway": "platform", "ref": "3/4"})]
    got = read_platforms(str(write_osm(tmp_path / "r.osm", nodes, ways, rel)))
    assert [(p.osm, p.area, len(p.line)) for p in got] == [("r7", True, 4), ("w1", True, 4), ("w2", False, 2), ("w3", True, 4)]
    assert got[0].tags["ref"] == "3/4"


def test_platform_height():
    """Meter, Zentimeter und Zahlen ohne Einheit; Unsinniges zählt als keine Angabe."""
    for raw, want in (("0.55", 0.55), ("0,76 m", 0.76), ("38 cm", 0.38), ("55", 0.55), ("3", None), ("hoch", None), (None, None)):
        assert platform_height({"height": raw} if raw else {}) == want, raw
