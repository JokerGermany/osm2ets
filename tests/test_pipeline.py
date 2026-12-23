# SPDX-License-Identifier: GPL-3.0-or-later
"""End-to-end-Tests über die Kommandozeile und Prüfung der Ausgabe-Invarianten."""
import json
import os
from pathlib import Path

import numpy as np
import pytest

from osm2ets.cli import main
from osm2ets.config import ConfigError, load_profile
from osm2ets.pipeline import build, with_overrides
from osm2ets.qa import crossing_clearances

from .conftest import write_osm

REAL_EXTRACT = os.environ.get("OSM2ETS_REAL_EXTRACT")


def check_invariants(model: dict, profile) -> None:
    roads = {r["id"]: r for r in model["roads"]}
    assert roads, "keine Straßen"
    for r in model["roads"]:
        pts = np.asarray(r["points"], float)
        assert pts.shape[1] == 3 and len(pts) >= 2 and np.isfinite(pts).all()
        seg = np.linalg.norm(np.diff(pts, axis=0), axis=1)
        # Rundung auf mm in der Ausgabe
        assert seg.min() >= profile.min_segment_game_m - 0.01, (r["id"], seg.min())
        assert seg.max() <= profile.max_segment_game_m + 0.01, (r["id"], seg.max())
        # Läufe decken alle Abschnitte lückenlos ab
        pos = 0
        for run in r["runs"]:
            assert run["from"] == pos and run["to"] > run["from"]
            pos = run["to"]
        assert pos == len(pts) - 1
        assert abs(r["length_m"] - seg.sum()) < 0.05
    for j in model["junctions"]:
        for e in j["ends"]:
            road = roads[e["road"]]
            p = road["points"][0 if e["at"] == "start" else -1]
            assert np.allclose(p, j["position"], atol=0.002)
            info = road["start" if e["at"] == "start" else "end"]
            # "open": geht in OSM auf befahrbaren Wegen außerhalb der Karte weiter (Sperrbaken, Issue #2)
            assert {k: v for k, v in info.items() if k != "open"} == {"kind": "node", "osm_node": j["osm_node"]}
        assert j["degree"] == len(j["ends"])


def test_synthetic_end_to_end(synthetic_osm, tmp_path, profile, capsys):
    # L3: Autobahn, Bundesstraße (primary) und Landesstraße (secondary) mit Kreuzung 32
    rc = main(["build", "-i", str(synthetic_osm), "-o", str(tmp_path / "out"), "--name", "t", "-l", "L3"])
    assert rc == 0
    out = capsys.readouterr().out
    assert "Kreuzungen" in out
    model = json.loads((tmp_path / "out" / "t.ets.json").read_text())
    assert model["format"] == "osm2ets/intermediate" and model["version"] == 1
    check_invariants(model, profile)
    gj = json.loads((tmp_path / "out" / "t.geojson").read_text())
    assert gj["type"] == "FeatureCollection" and gj["features"]

    by_osm = {}
    for r in model["roads"]:
        by_osm[(r["start"].get("osm_node"), r["end"].get("osm_node"))] = r
    # Autobahn Nord: Richtung = OSM-Richtung, also Süd -> Nord (z nimmt ab)
    nb = by_osm[(1, 2)]
    assert nb["points"][0][2] > nb["points"][-1][2]
    assert all(run["oneway"] for run in nb["runs"])
    # Brücke der Bundesstraße über der Autobahn: 4,5 m lichte Höhe + 1,6 m Bauwerk + 0,3 m Reserve, und das
    # über der ganzen Autobahnbreite – die Brückenrampe fällt zum Rand hin, daher in der Mitte höher
    # (Issue #1); die Autobahn darunter auf 0
    b = next(r for r in model["roads"] if any(run["bridge"] for run in r["runs"]))
    assert max(p[1] for p in b["points"]) == pytest.approx(7.0, abs=0.1)
    assert max(p[1] for p in nb["points"]) == pytest.approx(0.0, abs=0.01)
    # Kreuzungsknoten 32 liegt für alle angrenzenden Straßen auf derselben Höhe 0
    j32 = next(j for j in model["junctions"] if j["osm_node"] == 32)
    assert j32["kind"] == "junction" and j32["position"][1] == pytest.approx(0.0, abs=0.01)
    # höhenfreie Kreuzungen: Bundesstraße über beide Richtungsfahrbahnen
    clearances = crossing_clearances(model["roads"])
    assert len(clearances) == 2
    assert min(c["clearance_m"] for c in clearances) >= 5.9
    # Rampensteigung eingehalten (kleine Toleranz für die Vereinfachung)
    assert model["stats"]["max_grade"] <= profile.max_ramp_grade + 0.005


def test_crossing_without_node_gets_separated(tmp_path, profile):
    nodes = {1: (11.50, 50.00), 2: (11.51, 50.00), 3: (11.505, 49.995), 4: (11.505, 50.005)}
    ways = [(1, [1, 2], {"highway": "primary", "ref": "B 1"}),
            (2, [3, 4], {"highway": "primary", "ref": "B 2"})]
    path = write_osm(tmp_path / "x.osm", nodes, ways)
    model = build(str(path), profile, "L2")
    c = crossing_clearances(model["roads"])
    assert len(c) == 1 and c[0]["clearance_m"] >= profile.bridge_clearance_m - 0.3
    assert model["stats"]["elevation"]["crossing_raised_points"] >= 1
    assert model["stats"]["crossings_low_clearance"] == 0


def test_piece_below_minimum_is_dropped(tmp_path, profile):
    """Zwei Einmündungen im Abstand von 1 m: Das Stück dazwischen ist kürzer als das Spielminimum und
    entfällt, der Rest der Karte entsteht."""
    dx, dy = 1 / 71_600, 1 / 111_200
    nodes = {i: (11.5 + x * dx, 50.0 + y * dy) for i, (x, y) in
             {1: (0, -400), 2: (0, 0), 3: (0, 1), 4: (0, 400), 5: (300, 0), 6: (-300, 1)}.items()}
    ways = [(1, [1, 2, 3, 4], {"highway": "primary"}), (2, [2, 5], {"highway": "primary"}),
            (3, [3, 6], {"highway": "primary"})]
    model = build(str(write_osm(tmp_path / "short.osm", nodes, ways)), profile, "L3")
    assert model["stats"]["pieces_dropped_too_short"] == 1
    assert {w for r in model["roads"] for run in r["runs"] for w in run["osm_ways"]} == {1, 2, 3}


def test_bbox_clipping(synthetic_osm, profile):
    model = build(str(synthetic_osm), profile, "L1", bbox=(11.499, 49.999, 11.5035, 50.012))
    check_invariants(model, profile)
    kinds = {r["start"]["kind"] for r in model["roads"]} | {r["end"]["kind"] for r in model["roads"]}
    assert "cut" in kinds
    lonlat_max = model["_projector"].inverse(np.concatenate([p.result.xy_real for p in model["_pieces"]]))
    assert lonlat_max[:, 1].max() <= 50.012 + 1e-6 and lonlat_max[:, 0].max() <= 11.5035 + 1e-6


def test_scale_parameter(synthetic_osm, profile, monkeypatch):
    # Lücken in Straßen schließt die Pipeline bis zu festen Echtmetern; bei 1:19 reicht die Verlängerung der Enden
    # 19-mal so weit und erreicht dann ein Sichtstück desselben Wegs – hier nur der Maßstab der Projektion
    import osm2ets.extras
    monkeypatch.setattr(osm2ets.extras, "SAME_WAY_GAP_M", 0.0)
    monkeypatch.setattr(osm2ets.extras, "JUNCTION_EXTEND", 1.0)
    p19 = with_overrides(profile, scale=19)
    m1 = build(str(synthetic_osm), profile, "L1")
    m19 = build(str(synthetic_osm), p19, "L1")
    assert m19["projection"]["scale"] == 19
    check_invariants(m19, p19)
    ext1 = m1["stats"]["bounds_game"]["z"][1] - m1["stats"]["bounds_game"]["z"][0]
    ext19 = m19["stats"]["bounds_game"]["z"][1] - m19["stats"]["bounds_game"]["z"][0]
    assert ext19 == pytest.approx(ext1 / 19, rel=0.02)


def test_profile_validation():
    from importlib import resources

    import yaml

    from osm2ets.config import parse_profile, validate_geometry

    p = load_profile("de")
    too_short = with_overrides(p)
    too_short.min_segment_game_m = 0.5
    with pytest.raises(ConfigError):
        validate_geometry(too_short)
    too_long = with_overrides(p)
    too_long.max_segment_game_m = 1500
    with pytest.raises(ConfigError):
        validate_geometry(too_long)
    with pytest.raises(ValueError):
        with_overrides(p, scale=0)
    # YAML-Falle: unquotiertes "no" wird zu False
    data = yaml.safe_load(resources.files("osm2ets").joinpath("profiles", "de.yaml").read_text(encoding="utf-8"))
    data["network"]["exclude_access"] = [False]
    with pytest.raises(ConfigError):
        parse_profile(data)
    with pytest.raises(ConfigError):
        p.lod("L9")


def test_dem(synthetic_osm, tmp_path, profile):
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    from osm2ets.geometry import Projector

    pr = Projector(profile.crs, profile.origin_lonlat)
    xy = pr.forward(np.array([11.49, 11.53]), np.array([49.99, 50.04])) + np.array(pr.origin)
    x0, y1 = xy[0, 0] - 500, xy[1, 1] + 500
    w, h = int((xy[1, 0] - xy[0, 0] + 1000) / 10), int((xy[1, 1] - xy[0, 1] + 1000) / 10)
    cols = np.arange(w)
    # Ebene: 300 m + 1 % Anstieg nach Osten
    data = np.tile(300.0 + 0.01 * (cols * 10.0 + 5.0), (h, 1)).astype("float32")
    dem_path = tmp_path / "dem.tif"
    with rasterio.open(dem_path, "w", driver="GTiff", width=w, height=h, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, 10.0, 10.0)) as ds:
        ds.write(data, 1)

    model = build(str(synthetic_osm), profile, "L3", dem_path=str(dem_path))
    check_invariants(model, profile)
    # Höhe am Knoten 32 = Gelände dort (keine Brücke in der Nähe des Knotens)
    j32 = next(j for j in model["junctions"] if j["osm_node"] == 32)
    e32 = pr.forward(np.array([11.5030]), np.array([50.015]))[0] + np.array(pr.origin)
    expected = 300.0 + 0.01 * (e32[0] - x0)
    assert j32["position"][1] == pytest.approx(expected, abs=0.3)
    assert model["stats"]["elevation"]["dem_missing_samples"] == 0
    assert min(c["clearance_m"] for c in crossing_clearances(model["roads"])) >= 5.95


def test_bridge_over_road_only_as_high_as_needed(synthetic_osm, tmp_path, profile):
    """Die Bundesstraße überquert die Autobahn, die in einem 6 m tiefen Einschnitt liegt.
    Ihre Widerlager liegen auf Geländehöhe; pauschal um den Lichtraum angehoben lag die
    Brücke 12 m über der Autobahn (samt Dammrampen). Nötig sind nur 6 m."""
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    from osm2ets.geometry import Projector

    pr = Projector(profile.crs, profile.origin_lonlat)
    xy = pr.forward(np.array([11.49, 11.53]), np.array([49.99, 50.04])) + np.array(pr.origin)
    mw = pr.forward(np.array([11.50015]), np.array([50.01]))[0] + np.array(pr.origin)
    x0, y1 = xy[0, 0] - 500, xy[1, 1] + 500
    w, h = int((xy[1, 0] - xy[0, 0] + 1000) / 10), int((xy[1, 1] - xy[0, 1] + 1000) / 10)
    xs = x0 + (np.arange(w) + 0.5) * 10.0
    ys = y1 - (np.arange(h) + 0.5) * 10.0
    # Einschnitt ±25 m um die Mitte zwischen beiden Fahrbahnen (Länge 11,50015°) – je Zeile
    # projiziert, die Längenlinie läuft in UTM schräg
    lat = np.linspace(49.98, 50.05, 200)
    cx = pr.forward(np.full_like(lat, 11.50015), lat)[:, 0] + pr.origin[0]
    cy = pr.forward(np.full_like(lat, 11.50015), lat)[:, 1] + pr.origin[1]
    center = np.interp(ys, cy, cx)
    data = np.where(np.abs(xs[None, :] - center[:, None]) <= 25.0, 294.0, 300.0).astype("float32")
    dem_path = tmp_path / "trench.tif"
    with rasterio.open(dem_path, "w", driver="GTiff", width=w, height=h, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, 10.0, 10.0)) as ds:
        ds.write(data, 1)

    model = build(str(synthetic_osm), profile, "L3", dem_path=str(dem_path))
    check_invariants(model, profile)
    clear = [c["clearance_m"] for c in crossing_clearances(model["roads"])]
    assert clear, "keine höhenfreie Kreuzung gefunden"
    assert min(clear) >= 5.95
    assert max(clear) <= 7.5, f"Brücke zu hoch über der Autobahn: {max(clear):.2f} m"
    assert model["stats"]["elevation"]["bridges_over_network"] >= 1


@pytest.mark.skipif(not REAL_EXTRACT, reason="OSM2ETS_REAL_EXTRACT nicht gesetzt")
def test_real_extract(profile):
    model = build(REAL_EXTRACT, profile, "L1")
    check_invariants(model, profile)
    assert model["stats"]["crossings_low_clearance"] == 0
