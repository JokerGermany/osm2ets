# SPDX-License-Identifier: GPL-3.0-or-later
"""Höhenmodelle: DGM1-Bayern-Werkzeug (ohne Netz), mehrere Quellen mit Vorrang, Geländemodell-Filter."""
import numpy as np
import pytest

from osm2ets.geometry import Projector
from osm2ets.pipeline import build

from .conftest import write_osm

rasterio = pytest.importorskip("rasterio")
from rasterio.transform import from_origin  # noqa: E402

LAT = 50.0
DX = 1 / 71_500
DY = 1 / 111_200


def _pt(x_m, y_m, lon0=11.5):
    return (lon0 + x_m * DX, LAT + y_m * DY)


def _write_tif(path, data, x0, y1, cell, crs="EPSG:25832", tags=None, nodata=None):
    with rasterio.open(path, "w", driver="GTiff", width=data.shape[1], height=data.shape[0], count=1,
                       dtype="float32", crs=crs, transform=from_origin(x0, y1, cell, cell),
                       nodata=nodata) as ds:
        ds.write(data.astype("float32"), 1)
        if tags:
            ds.update_tags(**tags)
    return path


# --- Werkzeug dgm-bayern ---------------------------------------------------------------------------

def _tile_height(X, Y):
    """Testgelände: 1 % Anstieg nach Osten, Terrassen von 3 m alle 100 m nach Norden."""
    return 300.0 + 0.01 * (X - 681000.0) + np.where((Y % 200.0) < 100.0, 0.0, 3.0)


def _fake_server(tmp_path, tiles, skip=()):
    server = tmp_path / "server"
    server.mkdir()
    for col, row in tiles:
        if (col, row) in skip:
            continue
        x0, y1 = col * 1000.0, (row + 1) * 1000.0
        X, Y = np.meshgrid(x0 + np.arange(1000) + 0.5, y1 - np.arange(1000) - 0.5)
        _write_tif(server / f"{col}_{row}.tif", _tile_height(X, Y), x0, y1, 1.0)
    return server


def test_tiles_for_bbox_names_and_bounds():
    from osm2ets.dgm_bayern import tile_name, tiles_for_bbox
    from pyproj import Transformer
    bbox = (11.535, 50.005, 11.545, 50.012)
    tiles, (x0, y0, x1, y1) = tiles_for_bbox(bbox, 100.0)
    assert tiles == [(681, 5542), (682, 5542), (681, 5543), (682, 5543)]
    assert tile_name(681, 5542) == "681_5542.tif"
    tr = Transformer.from_crs("EPSG:4326", "EPSG:25832", always_xy=True)
    for lon, lat in ((bbox[0], bbox[1]), (bbox[2], bbox[3]), (bbox[0], bbox[3]), (bbox[2], bbox[1])):
        x, y = tr.transform(lon, lat)
        assert x0 + 99 < x < x1 - 99 and y0 + 99 < y < y1 - 99
    # jede Kachel schneidet den Ausschnitt
    for c, r in tiles:
        assert c * 1000 < x1 and (c + 1) * 1000 > x0 and r * 1000 < y1 and (r + 1) * 1000 > y0


def test_dgm_bayern_offline_mosaic_tags_and_cache(tmp_path):
    from osm2ets import dgm_bayern as dgm
    bbox = (11.535, 50.005, 11.545, 50.012)
    tiles, _ = dgm.tiles_for_bbox(bbox, 100.0)
    server = _fake_server(tmp_path, tiles, skip={(682, 5543)})
    out = tmp_path / "dgm.tif"
    msgs = []
    info = dgm.run(bbox, str(out), res=2.0, margin_m=100.0, base_url=server.as_uri() + "/", progress=msgs.append)
    assert info["missing"] == ["682_5543.tif"]
    assert info["loaded_or_cached"] == 3
    with rasterio.open(out) as ds:
        assert ds.tags()["OSM2ETS_DEM_KIND"] == "dtm"
        assert "Bayerische Vermessungsverwaltung" in ds.tags()["ATTRIBUTION"]
        assert ds.res == (2.0, 2.0) and ds.crs.to_epsg() == 25832
        assert ds.bounds.left % 2 == 0 and ds.bounds.top % 2 == 0
        band = ds.read(1, masked=True)
        # Mittel über 2 × 2 m: Ostanstieg exakt, Terrassenkanten liegen auf Pixelgrenzen
        rows, cols = np.nonzero(~band.mask)
        k = np.linspace(0, len(rows) - 1, 50).astype(int)
        xs, ys = rasterio.transform.xy(ds.transform, rows[k], cols[k])
        expect = _tile_height(np.array(xs), np.array(ys))
        assert np.allclose(band[rows[k], cols[k]], expect, atol=1e-3)
        # die fehlende Kachel (Nordost) bleibt leer
        x, y = 682500.0, 5543500.0
        if ds.bounds.right > x and ds.bounds.top > y:
            r, c = ds.index(x, y)
            assert band.mask[r, c]
    # zweiter Lauf: nichts neu laden
    msgs.clear()
    dgm.run(bbox, str(out), res=2.0, margin_m=100.0, base_url=server.as_uri() + "/", progress=msgs.append)
    assert any("(0 neu geladen)" in m for m in msgs)


def test_dgm_bayern_refuses_huge_area(tmp_path):
    from osm2ets import dgm_bayern as dgm
    with pytest.raises(RuntimeError, match="max-tiles"):
        dgm.run((10.0, 48.0, 12.0, 50.0), str(tmp_path / "x.tif"), max_tiles=600, progress=None)


# --- Abtaster und Stapel ---------------------------------------------------------------------------

def test_fine_raster_is_averaged_on_read(tmp_path):
    from osm2ets.elevation import DemSampler
    pr = Projector("EPSG:25832", (11.5, 50.0))
    ox, oy = pr.origin
    x0, y1 = ox - 300.0, oy + 300.0
    X, Y = np.meshgrid(x0 + np.arange(600) + 0.5, y1 - np.arange(600) - 0.5)
    path = _write_tif(tmp_path / "fein.tif", 400.0 + 0.02 * (X - ox) - 0.01 * (Y - oy), x0, y1, 1.0)
    s = DemSampler(str(path), pr, (-100.0, -100.0, 100.0, 100.0), margin_m=50.0, min_res_m=2.0)
    assert s.factor == 2 and s.pixel_m == pytest.approx(2.0)
    q = np.array([[0.0, 0.0], [37.3, -12.9], [-80.0, 66.6]])
    assert np.allclose(s.sample(q), 400.0 + 0.02 * q[:, 0] - 0.01 * q[:, 1], atol=1e-3)
    assert s.kind == "dsm"


def test_stack_prefers_first_source_and_blends_at_its_edge(tmp_path):
    from osm2ets.elevation import DemStack, open_dem
    pr = Projector("EPSG:25832", (11.5, 50.0))
    ox, oy = pr.origin
    # DGM nur westlich von x = 0 (Landesgrenze), 5 m Raster; Oberflächenmodell überall, 2 m höher
    x0, y1 = ox - 2000.0, oy + 1000.0
    w = 2000 // 5
    X, Y = np.meshgrid(x0 + (np.arange(w) + 0.5) * 5, y1 - (np.arange(400) + 0.5) * 5)
    dtm = _write_tif(tmp_path / "dgm.tif", 350.0 + 0.0 * X, x0, y1, 5.0, tags={"OSM2ETS_DEM_KIND": "dtm"})
    X2, _ = np.meshgrid(x0 + (np.arange(800) + 0.5) * 5, y1 - (np.arange(400) + 0.5) * 5)
    dsm = _write_tif(tmp_path / "dsm.tif", 352.0 + 0.0 * X2, x0, y1, 5.0)
    st = open_dem([str(dtm), str(dsm)], pr, (-1500.0, -500.0, 1500.0, 500.0), margin_m=100.0, blend_m=300.0)
    assert isinstance(st, DemStack)
    xs = np.arange(-1500.0, 1500.0, 5.0)
    h, kw = st.sample_with_kind(np.column_stack([xs, np.zeros_like(xs)]))
    assert np.allclose(h[xs < -400], 350.0) and np.allclose(kw[xs < -400], 1.0)
    assert np.allclose(h[xs > 100], 352.0) and np.allclose(kw[xs > 100], 0.0)
    assert np.abs(np.diff(h)).max() < 0.06          # kein Sprung an der Naht (2 m über 300 m)
    assert np.all(np.diff(kw) <= 1e-9)              # Anteil Geländemodell fällt monoton


def test_stack_skips_source_outside_area(tmp_path, caplog):
    from osm2ets.elevation import DemSampler, open_dem
    pr = Projector("EPSG:25832", (11.5, 50.0))
    ox, oy = pr.origin
    far = _write_tif(tmp_path / "weit.tif", np.full((10, 10), 1.0), ox + 50_000, oy + 50_000, 10.0)
    near = _write_tif(tmp_path / "nah.tif", np.full((100, 100), 420.0), ox - 500, oy + 500, 10.0)
    s = open_dem([str(far), str(near)], pr, (-100.0, -100.0, 100.0, 100.0), margin_m=50.0)
    assert isinstance(s, DemSampler) and s.fill
    assert s.sample(np.array([[0.0, 0.0]]))[0] == pytest.approx(420.0)
    assert "übersprungen" in caplog.text


# --- Geländemodell im Pipeline-Lauf -------------------------------------------------------------------

def _two_roads_osm(tmp_path):
    nodes = {1: _pt(-800, -350), 2: _pt(800, -350), 3: _pt(-800, 350), 4: _pt(800, 350)}
    ways = [(1, [1, 2], {"highway": "motorway", "ref": "A 1", "oneway": "no"}),
            (2, [3, 4], {"highway": "motorway", "ref": "A 2", "oneway": "no"})]
    return write_osm(tmp_path / "zwei.osm", nodes, ways)


def _terrace_dem(tmp_path, profile, kind_tag):
    """Hang mit 6 % nach Norden und einer ebenen Terrasse (120 × 120 m) in der Mitte zwischen den Straßen."""
    pr = Projector(profile.crs, profile.origin_lonlat)
    c = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    x0, y1, cell = c[0] - 1500.0, c[1] + 1000.0, 2.0
    nx, ny = int(3000 / cell), int(2000 / cell)
    X, Y = np.meshgrid(x0 + (np.arange(nx) + 0.5) * cell, y1 - (np.arange(ny) + 0.5) * cell)
    h = 400.0 + 0.06 * (Y - c[1])
    inside = (np.abs(X - c[0]) < 60) & (np.abs(Y - c[1]) < 60)
    h = np.where(inside, 400.0, h)
    tags = {"OSM2ETS_DEM_KIND": kind_tag} if kind_tag else None
    return _write_tif(tmp_path / f"terrasse_{kind_tag or 'dsm'}.tif", h, x0, y1, cell, crs=profile.crs, tags=tags), pr


def _grid_relief(model, pr, half=40.0):
    tg = model["terrain_grid"]
    ox, oz = tg["origin"]
    H = np.array(tg["heights"]).reshape(tg["nz"], tg["nx"])
    rel = pr.forward(np.array([11.5]), np.array([LAT]))[0]
    gx = ox + np.arange(tg["nx"]) * tg["cell"]
    gz = oz + np.arange(tg["nz"]) * tg["cell"]
    sel_x = np.abs(gx - rel[0]) <= half
    sel_z = np.abs(gz + rel[1]) <= half      # Spiel-z = −Nord
    block = H[np.ix_(sel_z, sel_x)]
    return float(block.max() - block.min())


def test_dtm_terrain_keeps_flat_terrace(tmp_path, profile):
    osm = _two_roads_osm(tmp_path)
    dtm_path, pr = _terrace_dem(tmp_path, profile, "dtm")
    dsm_path, _ = _terrace_dem(tmp_path, profile, None)
    m_dtm = build(str(osm), profile, "L1", dem_path=str(dtm_path))
    m_dsm = build(str(osm), profile, "L1", dem_path=str(dsm_path))
    assert m_dtm["elevation"]["source"] == "dem:terrasse_dtm.tif(dtm)"
    assert m_dsm["elevation"]["source"] == "dem:terrasse_dsm.tif"
    r_dtm, r_dsm = _grid_relief(m_dtm, pr), _grid_relief(m_dsm, pr)
    # Terrasse 80 × 80 m in der Mitte: im Geländemodell fast eben, das Oberflächenmodell-Filter
    # (Perzentil 60 m + Gauß 40 m) macht daraus wieder einen Hang
    assert r_dtm < 1.0
    assert r_dsm > 2.0 * r_dtm and r_dsm > 1.5
    # explizit per (Pfad, "dtm") wie mit dem Tag
    m_expl = build(str(osm), profile, "L1", dem_path=[(str(dsm_path), "dtm")])
    assert _grid_relief(m_expl, pr) == pytest.approx(r_dtm, abs=1e-6)
