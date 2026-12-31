# SPDX-License-Identifier: GPL-3.0-or-later
"""Was unter den Brücken hindurchführt: lichte Höhe, Rampen, Anschlusswege, Brücken darüber, Gewässer."""
import numpy as np

from osm2ets.pipeline import build

from .conftest import box, pt, write_osm

BBOX = (*pt(-600, -400), *pt(600, 400))


def _crossings(tmp_path, profile, ways, extra=None):
    profile.origin_lonlat = pt(0, 0)
    nodes = {1: pt(-500, 0), 2: pt(-20, 0), 3: pt(20, 0), 4: pt(500, 0), 10: pt(0, -300), 11: pt(0, -30), 12: pt(0, 300), 13: pt(200, -30)}
    nodes.update(extra or {})
    mw = {"highway": "motorway", "oneway": "yes", "lanes": "2"}
    ways = [(1, [1, 2], mw), (2, [2, 3], {**mw, "bridge": "yes", "layer": "1"}), (3, [3, 4], mw), *ways]
    box(nodes, ways, 900, 300, 200, 50, 50, tags={"landuse": "meadow"})
    r, = build(str(write_osm(tmp_path / "b.osm", nodes, sorted(ways, key=lambda w: w[0]))), profile, bbox=BBOX)["roads"]
    return r["crossings"]


def test_clearance_and_ramps(tmp_path, profile):
    # unterer Weg aus zwei Teilen, dazu ein Abzweig, dem nicht gefolgt wird
    c, = _crossings(tmp_path, profile, [(10, [11, 12], {"highway": "secondary"}), (11, [10, 11], {"highway": "tertiary"}),
                                        (12, [11, 13], {"highway": "service"})])
    p = np.array(c["points"])
    assert c["osm"] == "w10" and c["lowers"] and np.abs(p[:, 0]).max() < 5       # Gitter leicht gedreht
    # Fahrbahn auf 0: Überbau 1,7 m, licht 4,5 m; danach höchstens 8 % bis ans Gelände
    assert np.allclose(p[np.abs(p[:, 2]) < 12, 1], -6.2)
    assert np.abs(np.diff(p[:, 1]) / np.diff(p[:, 2])).max() < 0.081
    assert p[0, 1] >= 0 and p[-1, 1] >= 0 and p[:, 2].min() < -80 and p[:, 2].max() > 80


def test_kinds(tmp_path, profile):
    def level(tags):
        c, = _crossings(tmp_path, profile, [(10, [10, 11, 12], tags)])
        return round(min(p[1] for p in c["points"]), 1), c["lowers"]
    assert level({"highway": "primary", "maxheight": "3.8"}) == (-5.5, True)
    assert level({"highway": "primary", "maxheight": "default"}) == (-6.2, True)
    assert level({"railway": "rail"}) == (-7.4, True)
    assert level({"highway": "path"}) == (-4.7, True)
    assert level({"waterway": "stream"})[1] is False


def test_ways_above_do_not_count(tmp_path, profile):
    assert _crossings(tmp_path, profile, [(10, [10, 11, 12], {"highway": "track", "bridge": "yes", "layer": "2"})]) == []
