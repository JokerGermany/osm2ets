# SPDX-License-Identifier: GPL-3.0-or-later
"""Was unter den Brücken hindurchführt: lichte Höhe, Rampen, Anschlusswege, Brücken darüber, Gewässer."""
import numpy as np

from osm2ets.pipeline import build

from .conftest import box, pt, write_osm

BBOX = (*pt(-600, -400), *pt(600, 400))


def _roads(tmp_path, profile, ways, extra=None):
    profile.origin_lonlat = pt(0, 0)
    nodes = {1: pt(-500, 0), 2: pt(-20, 0), 3: pt(20, 0), 4: pt(500, 0), 10: pt(0, -300), 11: pt(0, -30), 12: pt(0, 300), 13: pt(200, -30)}
    nodes.update(extra or {})
    mw = {"highway": "motorway", "oneway": "yes", "lanes": "2"}
    ways = [(1, [1, 2], mw), (2, [2, 3], {**mw, "bridge": "yes", "layer": "1"}), (3, [3, 4], mw), *ways]
    box(nodes, ways, 900, 300, 200, 50, 50, tags={"landuse": "meadow"})
    r = build(str(write_osm(tmp_path / "b.osm", nodes, sorted(ways, key=lambda w: w[0]))), profile, bbox=BBOX)["roads"]
    return r


def _crossings(*args):
    return _roads(*args)[0]["crossings"]


def test_clearance_and_ramps(tmp_path, profile):
    # unterer Weg aus zwei Teilen, dazu ein Abzweig, dem nicht gefolgt wird
    c, = _crossings(tmp_path, profile, [(10, [11, 12], {"highway": "secondary"}), (11, [10, 11], {"highway": "tertiary"}),
                                        (12, [11, 13], {"highway": "service"})])
    p = np.array(c["points"])
    assert c["osm"] == "w10" and c["lowers"] and np.abs(p[:, 0]).max() < 5       # Gitter leicht gedreht
    # Fahrbahn auf 0: Überbau 1,7 m, licht 4,5 m; danach höchstens 8 % bis ans Gelände
    deep = p[np.abs(p[:, 2]) < 9, 1]
    assert deep.max() < -6.18 and deep.min() > -6.6
    for side in (p[p[:, 2] < -40], p[p[:, 2] > 40]):
        assert np.abs(np.diff(side[:, 1]) / np.diff(side[:, 2])).max() < 0.09


def test_kinds(tmp_path, profile):
    def level(tags):
        c, = _crossings(tmp_path, profile, [(10, [10, 11, 12], tags)])
        return round(min(p[1] for p in c["points"]), 1), c["lowers"]
    for tags, y in (({"maxheight": "3.8"}, -5.5), ({"maxheight": "default"}, -6.2)):
        got, lowers = level({"highway": "primary", **tags})        # gebaute Straße: ihr Längsprofil
        assert lowers and y - 0.4 < got <= y
    assert level({"railway": "rail"}) == (-7.4, True)
    assert level({"highway": "path"}) == (-4.7, True)
    assert level({"waterway": "stream"})[1] is False


def test_ways_above_do_not_count(tmp_path, profile):
    assert _crossings(tmp_path, profile, [(10, [10, 11, 12], {"highway": "track", "bridge": "yes", "layer": "2"})]) == []


def test_roads_below_are_built(tmp_path, profile):
    ways = [(10, [10, 11], {"highway": "secondary", "ref": "St 1"}), (11, [11, 12], {"highway": "secondary", "ref": "St 1", "lanes": "3"}),
            (12, [11, 13], {"highway": "secondary", "ref": "St 2"}), (13, [14, 15, 16], {"highway": "track"}),
            (14, [17, 18], {"highway": "tertiary"})]
    # Feldweg unter derselben Brücke, der hinter ihr die Staatsstraße quert; Kreisstraße abseits der Brücke
    extra = {14: pt(-12, -200), 15: pt(-12, 100), 16: pt(60, 200), 17: pt(300, -200), 18: pt(300, -100), 12: pt(0, 300)}
    roads = _roads(tmp_path, profile, ways, extra)
    st = [r for r in roads if r["highway"] == "secondary"]
    assert [sorted(r["osm"]) for r in st] == [[10, 11]] and not st[0]["oneway"] and st[0]["lanes"] == 2
    track = [r for r in roads if r["highway"] == "track"]
    assert track and not track[0]["paved"] and not [r for r in roads if r["highway"] == "tertiary"]


def test_minor_road_stops_at_junction(tmp_path, profile):
    ways = [(10, [10, 11, 12], {"highway": "secondary"}), (11, [13, 11, 19], {"highway": "service"}), (12, [19, 20], {"highway": "service"})]
    # der Service-Weg quert an Knoten 11 und unterquert die Autobahn neben der Staatsstraße
    roads = _roads(tmp_path, profile, ways, {19: pt(-14, -30), 20: pt(-14, 200), 13: pt(200, -30)})
    parts = [np.array(r["line"]) for r in roads if r["highway"] == "service"]
    assert len(parts) == 2                          # rechts bis vor die Staatsstraße, links um die Ecke und unter der Autobahn durch
    assert min(np.abs(q[:, 0]).min() for q in parts) > 5.5       # Gitter leicht gedreht
