# SPDX-License-Identifier: GPL-3.0-or-later
"""Gesamtablauf (Landschaft und Autobahnen): Kartengebiet, Gelände, Maßstab, Wald, Dateien, Kommandozeile."""
import json

import numpy as np
import pytest

from osm2ets.cli import main
from osm2ets.config import ConfigError, load_profile
from osm2ets.geometry import Projector
from osm2ets.pipeline import build, with_overrides

from .conftest import box, pt, write_osm


def _land(tmp_path):
    nodes, ways = {}, []
    box(nodes, ways, 201, 0, 0, 2000, 1000, tags={"landuse": "farmland"})
    box(nodes, ways, 202, 300, 100, 200, 100, tags={"natural": "water", "water": "pond"})
    box(nodes, ways, 203, -400, 100, 300, 200, tags={"landuse": "forest", "leaf_type": "needleleaved"})
    nodes[1] = (*pt(10, 20), {"natural": "tree", "height": "12"})
    # Gleise und Gebäude in der Datei stören nicht und kommen nicht vor
    nodes.update({2: pt(-900, 0), 3: pt(900, 0)})
    ways += [(1, [2, 3], {"highway": "primary"}), (2, [2, 3], {"railway": "rail"})]
    box(nodes, ways, 204, 0, 300, 20, 10, tags={"building": "house"})
    return write_osm(tmp_path / "land.osm", nodes, sorted(ways, key=lambda w: w[0]))


def test_projector_roundtrip():
    pr = Projector("EPSG:25832", (11.5, 50.0))
    xy = pr.forward(np.array([11.5, 11.6]), np.array([50.0, 50.1]))
    assert xy[0] == pytest.approx([0, 0], abs=1e-6)
    assert pr.inverse(xy)[1] == pytest.approx([11.6, 50.1], abs=1e-8)


def test_landscape_only(tmp_path, profile):
    profile.roads["enabled"] = False
    m = build(str(_land(tmp_path)), profile)
    assert m["version"] == 12 and m["roads"] == [] and m["junctions"] == [] and "country" in m["road_types"]
    assert not {"buildings", "companies", "lod"} & set(m)
    assert [e["osm"] for e in m["landcover"]] == ["w201"] and [e["osm"] for e in m["water"]] == ["w202"]
    assert m["forests"][0]["leaf"] == "needleleaved" and m["trees"][0]["height"] == 12
    b, g = m["stats"]["bounds_game"], m["terrain_grid"]
    assert b["x"][1] - b["x"][0] == pytest.approx(2000, abs=70) and b["z"][1] - b["z"][0] == pytest.approx(1000, abs=70)
    assert g["origin"] == [pytest.approx(b["x"][0], abs=0.1), pytest.approx(b["z"][0], abs=0.1)]
    assert g["origin"][0] + g["cell"] * (g["nx"] - 1) >= b["x"][1] and len(g["heights"]) == g["nx"] * g["nz"]
    assert set(g["heights"]) == {0.0}                        # ohne Höhenmodell eben


def test_bbox_is_the_map_area(tmp_path, profile):
    """--bbox legt das Gebiet fest; was es nicht berührt, entfällt."""
    a, c = pt(200, 0), pt(500, 300)
    m = build(str(_land(tmp_path)), profile, bbox=(*a, *c))
    assert [e["osm"] for e in m["water"]] == ["w202"] and not m["forests"] and not m["trees"]
    assert m["stats"]["forests"]["kept"] == 0
    assert m["terrain_grid"]["nx"] == pytest.approx(32, abs=1)
    with pytest.raises(ValueError):
        build(str(_land(tmp_path)), profile, bbox=(*c, *a))
    with pytest.raises(ValueError, match="zu groß"):
        build(str(_land(tmp_path)), profile, bbox=(9.0, 47.5, 13.0, 50.5))


def test_scale(tmp_path, profile):
    osm = str(_land(tmp_path))
    a, b = build(osm, profile), build(osm, with_overrides(profile, scale=2))
    wa, wb = np.array(a["water"][0]["outer"]), np.array(b["water"][0]["outer"])
    assert np.abs(wa / 2 - wb).max() < 0.02 and b["trees"][0]["height"] == 6
    with pytest.raises(ValueError):
        with_overrides(profile, scale=0)


def test_dem_heights_at_their_place(tmp_path, profile):
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    pr = Projector(profile.crs, profile.origin_lonlat)
    e, n = pr.forward(*np.array([pt(0, 0)]).T)[0] + np.array(pr.origin)
    X, Y = np.meshgrid(e - 1995 + 10 * np.arange(400), n + 1495 - 10 * np.arange(300))
    h = 400 + 0.02 * (X - e) + 0.05 * (Y - n)
    path = tmp_path / "hang.tif"
    with rasterio.open(path, "w", driver="GTiff", width=400, height=300, count=1, dtype="float32", crs=profile.crs,
                       transform=from_origin(e - 2000, n + 1500, 10, 10)) as ds:
        ds.write(h.astype("float32"), 1)
        ds.update_tags(OSM2ETS_DEM_KIND="dtm")
    g = build(str(_land(tmp_path)), profile, dem_path=str(path))["terrain_grid"]
    H = np.reshape(g["heights"], (g["nz"], g["nx"]))
    i, j = 60, 30
    x, z = g["origin"][0] + i * 10, g["origin"][1] + j * 10
    want = 400 + 0.02 * (x + pr.origin[0] - e) + 0.05 * (-z + pr.origin[1] - n)
    assert H[j, i] == pytest.approx(want, abs=0.05)


def test_forest_with_clearing(tmp_path, profile):
    nodes, ways = {}, []
    box(nodes, ways, 201, 0, 200, 200, 150, tags={})
    box(nodes, ways, 202, 0, 200, 60, 40, tags={})
    box(nodes, ways, 203, 300, 200, 15, 15, tags={"landuse": "forest"})      # 225 m² – zu klein
    box(nodes, ways, 204, -300, 200, 80, 80, tags={"landcover": "trees"})
    rel = [(1, [("w", 201, "outer"), ("w", 202, "inner")], {"type": "multipolygon", "landuse": "forest"})]
    m = build(str(write_osm(tmp_path / "f.osm", nodes, ways, rel)), profile)
    fo = {f["osm"]: f for f in m["forests"]}
    assert set(fo) == {"r1", "w204"} and len(fo["r1"]["inner"]) == 1


def test_command_line_writes_all_files(tmp_path, capsys):
    assert main(["build", "-i", str(_land(tmp_path)), "-o", str(tmp_path / "out")]) == 0
    assert "Wälder:        1 Flächen" in capsys.readouterr().out
    m = json.loads((tmp_path / "out/map.ets.json").read_text(encoding="utf-8"))
    assert m["format"] == "osm2ets/intermediate" and not any(k.startswith("_") for k in m)
    gj = json.loads((tmp_path / "out/map.geojson").read_text(encoding="utf-8"))
    assert {f["properties"]["layer"] for f in gj["features"]} == {"forests", "landcover", "water", "trees"}
    ring = next(f for f in gj["features"] if f["properties"]["layer"] == "water")["geometry"]["coordinates"][0]
    assert ring[0] == ring[-1] and any(np.allclose(p, pt(200, 50), atol=2e-7) for p in ring)
    assert main(["build", "-i", str(tmp_path / "fehlt.osm"), "-o", str(tmp_path)]) == 2


def test_profile_errors(tmp_path):
    with pytest.raises(ConfigError):
        load_profile("gibtsnicht")
    p = tmp_path / "p.yaml"
    p.write_text("projection: {crs: 'EPSG:25832', origin_lonlat: [200, 50]}", encoding="utf-8")
    with pytest.raises(ConfigError):
        load_profile(str(p))
