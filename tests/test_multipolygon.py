# SPDX-License-Identifier: GPL-3.0-or-later
"""Multipolygone am Rand eines Ausschnitts (multipolygon.partial_areas): Mitgliedswege fehlen in der Datei."""
import logging

from osm2ets.multipolygon import close_rings, partial_areas
from osm2ets.pipeline import build

from .conftest import write_osm
from .test_buildings import _box
from .test_visible import _motorway


def test_close_rings_joins_ways_in_any_direction():
    rings, left = close_rings([[1, 2, 3], [5, 4, 3], [5, 6, 1], [10, 11, 12, 10], [20, 21]])
    assert left == 1 and len(rings) == 2
    assert set(rings[0]) == {1, 2, 3, 4, 5, 6} and rings[0][0] == rings[0][-1]
    assert close_rings([[1, 2, 1]]) == ([], 1)                  # kein Ring


def test_forest_with_members_outside_the_extract(tmp_path, profile, caplog):
    """Fehlt nur eine Lichtung weit draußen, zählt der Wald samt der vorhandenen Lichtung – auch aus zwei Außenwegen;
    ohne geschlossenen Außenring fehlt er mit einer Meldung. Vollständige Relationen bleiben bei osmium."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 401, 0, 300, 400, 200, tags={})                       # Außenring
    _box(nodes, ways, 402, 50, 300, 60, 40, tags={})                        # Lichtung
    _box(nodes, ways, 403, -500, 300, 300, 200, tags={})                    # zweiter Wald: Ring in zwei Hälften
    ways[-1:] = [(403, [4030, 4031, 4032], {}), (404, [4030, 4033, 4032], {})]
    _box(nodes, ways, 405, 500, 300, 200, 200, tags={})                     # dritter Wald: vollständig
    mp = {"type": "multipolygon", "landuse": "forest"}
    rel = [(501, [("w", 401, "outer"), ("w", 402, "inner"), ("w", 999, "inner")], mp),
           (502, [("w", 403, "outer"), ("w", 404, "outer"), ("w", 999, "inner")], mp),
           (503, [("w", 405, "outer")], mp),
           (504, [("w", 403, "outer"), ("w", 998, "outer")], mp)]
    path = str(write_osm(tmp_path / "f.osm", nodes, ways, rel))
    with caplog.at_level(logging.WARNING):
        part = {a.orig_id(): a for a in partial_areas(path)}
    assert set(part) == {501, 502}
    assert len(list(part[501].inner_rings(next(part[501].outer_rings())))) == 1
    assert "r504" in caplog.text and "smart" in caplog.text
    model = build(path, profile, "L1")
    f = {e["osm"]: e for e in model["forests"]}
    assert set(f) == {"r501", "r502", "r503"}, sorted(f)
    assert len(f["r501"]["inner"]) == 1 and not f["r502"]["inner"]
    o = f["r502"]["outer"]
    assert 59000 < 0.5 * abs(sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(o, o[1:] + o[:1]))) < 61000
