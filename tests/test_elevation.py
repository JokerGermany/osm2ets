# SPDX-License-Identifier: GPL-3.0-or-later
"""Höhen: Tunnel, kurze Brücken, Bauwerke über Kreuzungen hinweg, kurze Stücke."""
import numpy as np
import pytest

from osm2ets.geometry import Projector
from osm2ets.pipeline import build
from osm2ets.qa import crossing_clearances

from .conftest import write_osm

LAT = 50.0
DX = 1 / 71_500   # ≈ 1 m in Länge bei 50° N (grob, genügt für Testgeometrie)
DY = 1 / 111_200  # ≈ 1 m in Breite


def _pt(x_m, y_m, lon0=11.5):
    return (lon0 + x_m * DX, LAT + y_m * DY)


def test_tunnel_under_road_is_lowered(tmp_path, profile):
    nodes = {1: _pt(-300, 0), 2: _pt(300, 0),                     # B-Straße oben
             10: _pt(0, -400), 11: _pt(0, -60), 12: _pt(0, 60), 13: _pt(0, 400)}
    ways = [(1, [1, 2], {"highway": "primary", "ref": "B 1"}),
            (2, [10, 11], {"highway": "primary", "ref": "B 2"}),
            (3, [11, 12], {"highway": "primary", "ref": "B 2", "tunnel": "yes", "layer": "-1"}),
            (4, [12, 13], {"highway": "primary", "ref": "B 2"})]
    model = build(str(write_osm(tmp_path / "t.osm", nodes, ways)), profile, "L2")
    c = crossing_clearances(model["roads"])
    assert len(c) == 1 and c[0]["clearance_m"] >= profile.bridge_clearance_m - 0.3
    upper = next(r for r in model["roads"] if r["runs"][0]["ref"] == "B 1")
    assert max(abs(p[1]) for p in upper["points"]) < 0.01, "obere Straße darf nicht angehoben werden"
    assert model["stats"]["elevation"]["crossing_sunk_points"] >= 1


def test_short_bridge_is_not_lifted(tmp_path, profile):
    nodes = {1: _pt(0, 0), 2: _pt(200, 0), 3: _pt(204, 0), 4: _pt(400, 0)}
    ways = [(1, [1, 2], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 3], {"highway": "primary", "ref": "B 1", "bridge": "yes", "layer": "1"}),
            (3, [3, 4], {"highway": "primary", "ref": "B 1"})]
    model = build(str(write_osm(tmp_path / "b.osm", nodes, ways)), profile, "L2")
    assert max(p[1] for r in model["roads"] for p in r["points"]) < 0.01
    assert model["stats"]["elevation"]["bridges_ignored_short"] == 1


def test_bridge_over_a_stream_stays_on_its_banks(tmp_path, profile):
    """Brücke über etwas, das nicht in der Karte ist: Mit Geländemodell liegt sie auf Höhe der Ufer, ohne ist sie pauschal angehoben."""
    nodes = {1: _pt(-300, 0), 2: _pt(-15, 0), 3: _pt(15, 0), 4: _pt(300, 0)}
    ways = [(1, [1, 2], {"highway": "tertiary"}), (2, [2, 3], {"highway": "tertiary", "bridge": "yes", "layer": "1"}), (3, [3, 4], {"highway": "tertiary"})]
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    pr = Projector(profile.crs, profile.origin_lonlat)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    z = np.full((400, 400), 100, "float32")
    z[:, 198:202] = 97                                          # Bachbett, 20 m breit
    with rasterio.open(tmp_path / "f.tif", "w", driver="GTiff", width=400, height=400, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(center[0] - 1000, center[1] + 1000, 5, 5)) as ds:
        ds.write(z, 1)
        ds.update_tags(OSM2ETS_DEM_KIND="dtm")
    osm = str(write_osm(tmp_path / "b.osm", nodes, ways))

    def rise(**kw):
        y = [p[1] for r in build(osm, profile, "L4", **kw)["roads"] for p in r["points"]]
        return max(y) - min(y)

    assert rise(dem_path=str(tmp_path / "f.tif")) < 0.6
    assert rise() > 3


def test_short_piece_between_junctions_is_kept(tmp_path, profile):
    # Bundesstraße 1-2-3-4, Knoten 2 und 3 nur 3 m auseinander, je eine Seitenstraße
    nodes = {1: _pt(0, 0), 2: _pt(200, 0), 3: _pt(203, 0), 4: _pt(400, 0),
             5: _pt(200, 100), 6: _pt(203, -100)}
    ways = [(1, [1, 2, 3, 4], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 5], {"highway": "residential"}),
            (3, [3, 6], {"highway": "residential"})]
    # L5: die Seitenstraßen gehören dazu, 2 und 3 sind also Kreuzungen
    model = build(str(write_osm(tmp_path / "s.osm", nodes, ways)), profile, "L5")
    short = [r for r in model["roads"] if r["start"].get("osm_node") in (2, 3) and r["end"].get("osm_node") in (2, 3)]
    assert len(short) == 1 and len(short[0]["points"]) == 2
    assert short[0]["length_m"] == pytest.approx(3.0, abs=0.2)
    kinds = {j["osm_node"]: j["kind"] for j in model["junctions"]}
    assert kinds[2] == "junction" and kinds[3] == "junction"


def test_everything_too_short_gives_clear_error(tmp_path, profile):
    nodes = {1: _pt(0, 0), 2: _pt(1, 0)}
    ways = [(1, [1, 2], {"highway": "primary", "ref": "B 1"})]
    with pytest.raises(RuntimeError, match="Spielminimum"):
        build(str(write_osm(tmp_path / "x.osm", nodes, ways)), profile, "L2")


def test_viaduct_junction_follows_deck(tmp_path, profile):
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin

    # Tal: 300 m Hochfläche, dazwischen 40 m tiefer (x = -150 … 150 m)
    pr = Projector(profile.crs, profile.origin_lonlat)
    nodes = {1: _pt(-600, 0), 2: _pt(-200, 0), 3: _pt(0, 0), 4: _pt(200, 0), 5: _pt(600, 0),
             6: _pt(-100, -120)}
    ways = [(1, [1, 2], {"highway": "motorway", "ref": "A 1"}),
            (2, [2, 3], {"highway": "motorway", "ref": "A 1", "bridge": "viaduct", "layer": "1"}),
            (3, [3, 4], {"highway": "motorway", "ref": "A 1", "bridge": "viaduct", "layer": "1"}),
            (4, [4, 5], {"highway": "motorway", "ref": "A 1"}),
            # Rampe, die auf dem Viadukt einmündet und im Datenausschnitt endet
            (5, [6, 3], {"highway": "motorway_link", "bridge": "viaduct", "layer": "1"})]
    osm = write_osm(tmp_path / "v.osm", nodes, ways)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    x0, y1, cell = center[0] - 1000, center[1] + 1000, 5.0
    n = int(2000 / cell)
    xs = x0 + (np.arange(n) + 0.5) * cell
    row = np.where(np.abs(xs - center[0]) < 150, 260.0, 300.0)
    data = np.tile(row, (n, 1)).astype("float32")
    dem = tmp_path / "dem.tif"
    with rasterio.open(dem, "w", driver="GTiff", width=n, height=n, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, cell, cell)) as ds:
        ds.write(data, 1)
    model = build(str(osm), profile, "L1", dem_path=str(dem))
    j3 = next(j for j in model["junctions"] if j["osm_node"] == 3)
    # Höhe am Widerlager (Beginn des Brückenlaufs). Die Geländeglättung zieht es
    # nahe der Talkante etwas herunter, daher nicht exakt 300 + 6,5 m.
    main = next(r for r in model["roads"] if r["end"].get("osm_node") == 3 and r["runs"][0]["highway"] == "motorway")
    abutment = next(main["points"][run["from"]][1] for run in main["runs"] if run["bridge"])
    assert abutment > 294.0  # Autobahn-Glättung (400 m) und 4-%-Grenze ziehen etwas mehr
    # Kreuzung im Bauwerk liegt auf Deckhöhe, nicht auf Talboden + 6,5 m (= 266,5 m)
    assert j3["position"][1] == pytest.approx(abutment, abs=0.5)
    # Die im Ausschnitt endende Rampe hängt nicht ins Tal
    ramp = next(r for r in model["roads"] if r["runs"][0]["highway"] == "motorway_link")
    assert min(p[1] for p in ramp["points"]) > abutment - 1.0


def test_parse_maxheight():
    from osm2ets.geometry import parse_maxheight
    assert parse_maxheight("3.8") == 3.8
    assert parse_maxheight("4,2 m") == 4.2
    assert parse_maxheight("12'6\"") == 3.81
    for v in (None, "", "none", "default", "below_default", "abc", "40"):
        assert parse_maxheight(v) is None


def test_clamp_grade_one_way_points():
    """Kreuzungspunkte dürfen beim Begrenzen der Steigung nur vom anderen Weg weg: zwei
    abgesenkte Punkte (nur nach unten) mit zu steiler Kante zwischen sich – der höhere sinkt,
    der tiefere bleibt; ganz festgehalten bliebe die Kante zu steil."""
    from osm2ets.elevation import clamp_grade
    ea, eb, elen = [0, 1, 2], [1, 2, 3], [10.0, 10.0, 10.0]
    z = np.array([0.0, 0.0, 2.0, 2.0])
    only = np.array([0, -1, -1, 0], np.int8)
    clamp_grade(z, ea, eb, elen, 0.06, iterations=500, only=only)
    g = np.abs(np.diff(z)) / 10.0
    assert g.max() <= 0.0601
    assert z[1] <= 1e-9, "Punkt 1 darf nur sinken"
    assert z[2] < 2.0
    # ganz festgehalten: Kante 1–2 bleibt bei 20 %
    z2 = np.array([0.0, 0.0, 2.0, 2.0])
    clamp_grade(z2, ea, eb, elen, 0.06, iterations=500, fixed=np.array([False, True, True, False]))
    assert abs(z2[2] - z2[1]) == pytest.approx(2.0)
    # nur nach oben: der tiefere steigt, der höhere bleibt
    z3 = np.array([0.0, 0.0, 2.0, 2.0])
    clamp_grade(z3, ea, eb, elen, 0.06, iterations=500, only=np.array([0, 1, 1, 0], np.int8))
    assert np.abs(np.diff(z3)).max() / 10.0 <= 0.0601
    assert z3[2] >= 2.0 - 1e-9 and z3[1] > 0.0


def test_terrain_grid_no_cliff_between_roads():
    """Zwei parallele Straßen 50 m auseinander, 12 m Höhenunterschied: kein Sprung im Raster."""
    import numpy as np
    from osm2ets.terrain import blend_roads
    xs = np.arange(0, 300, 5.0)
    a = (np.column_stack([xs, np.zeros_like(xs)]), np.full(len(xs), 472.0))
    b = (np.column_stack([xs, np.full_like(xs, 50.0)]), np.full(len(xs), 460.0))
    zs = np.arange(-60, 111, 1.0)
    q = np.column_stack([np.full_like(zs, 150.0), zs])
    h = blend_roads(q, [a, b], np.full(len(zs), 450.0), 24.0, 110.0)
    assert abs(h[zs == 0][0] - 472.0) < 0.05 and abs(h[zs == 50][0] - 460.0) < 0.05
    between = (zs >= 0) & (zs <= 50)
    assert np.abs(np.diff(h[between])).max() < 1.0      # früher: 12 m auf einen Schritt
    assert np.abs(np.diff(h)).max() < 1.0


def _twin_slope_model(tmp_path, profile, monkeypatch):
    """Zwei Richtungsfahrbahnen 16 m nebeneinander auf 4 % Gefälle, mit verschieden
    dichten OSM-Knoten (190 m bzw. 160 m) – die verdichteten Punkte liegen versetzt.
    Gibt das Modell und die verdichteten Höhenprofile (vor der Vereinfachung) zurück."""
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    import osm2ets.pipeline as pipeline

    dense = {}
    real_finalize = pipeline.finalize_piece

    def capture(p, prof, part_run, runs):
        dense[p.key] = (p.dense.xy.copy(), p.dense.z.copy())
        return real_finalize(p, prof, part_run, runs)

    monkeypatch.setattr(pipeline, "finalize_piece", capture)
    pr = Projector(profile.crs, profile.origin_lonlat)
    nodes, ways = {}, []
    north = [_pt(16, y) for y in range(-950, 951, 190)]
    south = [_pt(0, y) for y in range(960, -961, -160)]
    for k, p in enumerate(north):
        nodes[100 + k] = p
    for k, p in enumerate(south):
        nodes[200 + k] = p
    ways.append((1, [100 + k for k in range(len(north))], {"highway": "motorway", "ref": "A 1", "lanes": "2"}))
    ways.append((2, [200 + k for k in range(len(south))], {"highway": "motorway", "ref": "A 1", "lanes": "2"}))
    osm = write_osm(tmp_path / "twin.osm", nodes, ways)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    x0, y1, cell = center[0] - 1500, center[1] + 1500, 5.0
    n = int(3000 / cell)
    ys = y1 - (np.arange(n) + 0.5) * cell
    col = 300.0 + 0.04 * (ys - center[1])
    data = np.tile(col[:, None], (1, n)).astype("float32")
    dem = tmp_path / "slope.tif"
    with rasterio.open(dem, "w", driver="GTiff", width=n, height=n, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, cell, cell)) as ds:
        ds.write(data, 1)
    model = build(str(osm), profile, "L1", dem_path=str(dem))
    rel = pr.forward(np.array([11.5]), np.array([LAT]))[0]
    return model, {k: (xy - rel, z) for k, (xy, z) in dense.items()}


def test_twin_carriageways_have_no_height_steps(tmp_path, profile, monkeypatch):
    model, dense = _twin_slope_model(tmp_path, profile, monkeypatch)
    assert len(dense) == 2
    lines = []
    for key, (xy, z) in dense.items():
        mid = np.abs(xy[:, 1]) < 700          # Enden (festgehaltene Höhen) auslassen
        s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(xy, axis=0).T))])
        slope = np.diff(z[mid]) / np.diff(s[mid])
        # keine Treppe: gleichmäßiges Gefälle zwischen den verdichteten Punkten. Vorher wurde
        # jeder Punkt an den NÄCHSTEN Punkt der Gegenfahrbahn gebunden (bis ~10 m versetzt)
        # und übernahm dessen Höhe – abwechselnd fast ebene und zu steile Abschnitte.
        assert np.ptp(slope) < 0.01, f"{key}: Steigungen {np.round(slope, 3)}"
        lines.append((xy[:, 1], z))
    # beide Fahrbahnen auf gleicher Höhe quer zur Fahrtrichtung
    (ya, za), (yb, zb) = lines
    order = np.argsort(yb)
    mid = np.abs(ya) < 700
    assert np.max(np.abs(za[mid] - np.interp(ya[mid], yb[order], zb[order]))) < 0.1
    assert model["stats"]["elevation"]["aligned_points"] > 0


def test_rest_area_lanes_follow_the_ground(tmp_path, profile):
    """Fahrgassen eines Rastplatzes liegen samt ihren Gabeln auf dem Geländemodell (kurzes Glättungsfenster, keine waagerechte
    Fläche an den Knoten – der Writer neigt die Prefabs); ohne zweite Rampe ist es kein Rastplatz."""
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin

    pr = Projector(profile.crs, profile.origin_lonlat)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    n, cell = 1800, 2.0
    x0, y1 = center[0] - 1800, center[1] + 1800

    def ground(x, y):       # neben der Autobahn Wellen von 120 m Länge und ±1 m
        return 100 + np.sin(2 * np.pi * x / 120) * np.clip((y - 20) / 15, 0, 1)

    xs, ys = x0 + (np.arange(n) + 0.5) * cell - center[0], y1 - (np.arange(n) + 0.5) * cell - center[1]
    dem = tmp_path / "dgm.tif"
    with rasterio.open(dem, "w", driver="GTiff", width=n, height=n, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(x0, y1, cell, cell)) as ds:
        ds.write(ground(*np.meshgrid(xs, ys)).astype("float32"), 1)
        ds.update_tags(OSM2ETS_DEM_KIND="dtm")
    nodes = {1: _pt(-1500, 0), 2: _pt(-400, 0), 3: _pt(400, 0), 4: _pt(1500, 0),
             5: _pt(-200, 45), 6: _pt(200, 45), 7: _pt(-150, 90), 8: _pt(150, 90)}
    main = [(1, [1, 2, 3, 4], {"highway": "motorway", "oneway": "yes", "ref": "A 1"}),
            (2, [2, 5], {"highway": "motorway_link", "oneway": "yes"}),
            (3, [5, 6], {"highway": "service", "oneway": "yes"}),
            (4, [5, 7, 8, 6], {"highway": "service", "oneway": "yes"})]

    def worst(name, ways):
        model = build(str(write_osm(tmp_path / name, nodes, ways)), profile, "L5", dem_path=str(dem))
        rel = pr.forward(np.array([11.5]), np.array([LAT]))[0]
        pts = [p for r in model["roads"] if all(k["highway"] == "service" for k in r["runs"]) for p in r["points"]]
        assert pts
        return max(abs(p[1] - ground(p[0] - rel[0], -p[2] - rel[1])) for p in pts)

    assert worst("r.osm", main + [(5, [6, 3], {"highway": "motorway_link", "oneway": "yes"})]) < 0.25
    assert worst("n.osm", main) > 0.5


def test_major_worst_oblique_grades():
    """Lichtraum über Autobahn/Rampe an der ungünstigsten Stelle der Überdeckung: schräg gekreuzt, untere
    Straße steigt, obere fällt – kleiner als an den Achsen (A 9 über die Rampe bei Bayreuth-Nord)."""
    from types import SimpleNamespace as NS
    from osm2ets import elevation as el

    def piece(hw, xy):
        edge = NS(highway=hw, way=NS(tags={}))
        return NS(dense=NS(xy=np.array(xy, float), seg_part=[0] * (len(xy) - 1)), chain=NS(parts=[NS(edge=edge)]))

    up = piece("motorway", [(0, -40), (-5, 40)])            # Autobahn fast in +y
    low = piece("motorway_link", [(30, 20), (-30, -20)])    # Rampe schräg darunter
    canon = np.arange(4)
    # Kreuzungspunkt beider Achsen
    m = np.column_stack([[-5, 80], [60, 40]]); t, u = np.linalg.solve(m, [30, 60])
    z0 = np.array([10.0, 10.0, 0.0, 0.0])
    gap0, _, _ = el._worst_gap([up, low], [0, 2], canon, z0, (0, 0, t), (1, 0, u))
    assert gap0 == pytest.approx(10.0)
    z = np.array([10.0, 7.6, 0.0, 3.6])                     # oben fallend, unten steigend
    gap, _, _ = el._worst_gap([up, low], [0, 2], canon, z, (0, 0, t), (1, 0, u))
    hu = 10.0 - 2.4 * t; hl = 3.6 * u
    # Fläche fein abgetastet (Breiten samt Versatz im Writer): kleinster Abstand der Fahrbahnen
    du = np.array([-5, 80.]) / np.hypot(5, 80); dl = np.array([-60, -40.]) / np.hypot(60, 40)
    nu = np.array([-du[1], du[0]]); nl = np.array([-dl[1], dl[0]])
    c = np.array([0, -40.]) + t * np.array([-5, 80.])
    gu, gl = -2.4 / np.hypot(5, 80), 3.6 / np.hypot(60, 40)
    hwu = el.DECK_HALF_M["motorway"] + el.LATERAL_SHIFT_M
    hwl = el.HALF_WIDTH_M["motorway_link"] + el.LATERAL_SHIFT_M
    ref = min((hu + gu * float((x * dl + y * nl) @ du)) - (hl + gl * x)
              for x in np.linspace(-40, 40, 801) for y in (-hwl, 0, hwl) if abs(float((x * dl + y * nl) @ nu)) <= hwu)
    assert gap == pytest.approx(ref, abs=0.05)
    assert gap < hu - hl - 0.3


def _headroom(tmp_path, profile, name, low, up=None, lows=None):
    """Autobahn (y = 0) über einem Weg (x = 0), der in einer Mulde liegt und gleich hinter der Autobahn mit 12 % ansteigt.
    Rückgabe: Modell, kleinste lichte Höhe unter dem 1,58 m dicken Bauwerk (9,4 m beiderseits der Achse)."""
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin

    pr = Projector(profile.crs, profile.origin_lonlat)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    n, cell = 1000, 2.0
    x0, y1 = center[0] - 1000, center[1] + 1000
    xs, ys = np.meshgrid(x0 + (np.arange(n) + 0.5) * cell - center[0], y1 - (np.arange(n) + 0.5) * cell - center[1])
    ground = 100 + 0.12 * np.clip(ys, 0, 100) + np.where((np.abs(ys) < 25) & (np.abs(xs) > 25), 6.0 - 0.12 * np.clip(ys, 0, 100), 0)
    dem = tmp_path / "damm.tif"
    if not dem.exists():
        with rasterio.open(dem, "w", driver="GTiff", width=n, height=n, count=1, dtype="float32",
                           crs=profile.crs, transform=from_origin(x0, y1, cell, cell)) as ds:
            ds.write(ground.astype("float32"), 1)
            ds.update_tags(OSM2ETS_DEM_KIND="dtm")
    nodes = {1: _pt(-900, 0), 2: _pt(-20, 0), 3: _pt(20, 0), 4: _pt(900, 0),
             11: _pt(0, -400), 12: _pt(0, -15), 13: _pt(0, 15), 14: _pt(0, 400)}
    mw = {"highway": "motorway", "oneway": "yes", "ref": "A 1"}
    ways = [(1, [1, 2], mw), (2, [2, 3], {**mw, **({"bridge": "yes", "layer": "1"} if up is None else up)}), (3, [3, 4], mw),
            (4, [11, 12], low), (5, [12, 13], {**low, **(lows or {})}), (6, [13, 14], low)]
    model = build(str(write_osm(tmp_path / name, nodes, ways)), profile, "L5", dem_path=str(dem))
    rel = pr.forward(np.array([11.5]), np.array([LAT]))[0]

    def height(motorway, s):
        pts = np.array([p for r in model["roads"] if (r["runs"][0]["highway"] == "motorway") == motorway for p in r["points"]])
        along = pts[:, 0] - rel[0] if motorway else -pts[:, 2] - rel[1]
        order = np.argsort(along)
        return np.interp(s, along[order], pts[order, 1])

    return model, float((height(True, 0.0) - 1.58 - height(False, np.linspace(-9.4, 9.4, 39))).min())


def test_headroom_under_every_bridge(tmp_path, profile):
    """Ohne maxheight sind unter jeder Brücke mindestens 4,5 m frei, unter dem ganzen Bauwerk und nicht nur an der Achse; mit
    maxheight dessen Wert. Ein kurzer Tunnel unter einer Straße ohne bridge=* ist dieselbe Unterführung."""
    for k, tags in enumerate(({"highway": "track"}, {"highway": "unclassified"}, {"highway": "tertiary", "maxheight": "default"})):
        assert _headroom(tmp_path, profile, f"o{k}.osm", tags)[1] >= 4.5, tags
    model, clear = _headroom(tmp_path, profile, "m.osm", {"highway": "unclassified"}, lows={"maxheight": "3.8"})
    assert 3.8 <= clear < 4.45
    assert {run["maxheight"] for r in model["roads"] for run in r["runs"]} == {None, 3.8}
    # maxheight an der Brücke gilt für den Verkehr auf ihr
    assert _headroom(tmp_path, profile, "b.osm", {"highway": "track"}, up={"bridge": "yes", "layer": "1", "maxheight": "3.5"})[1] >= 4.5
    model, clear = _headroom(tmp_path, profile, "t.osm", {"highway": "track"}, up={}, lows={"tunnel": "yes", "layer": "-1"})
    assert clear >= 4.5 and model["stats"]["elevation"]["implicit_bridges"] == 1


def test_underpass_next_to_a_junction(tmp_path, profile):
    """Kreuzung gleich vor dem Tunnelportal: Sie bekommt ihre waagrechte Fläche auf der Höhe des Portals (der Writer setzt dort
    ein waagrechtes Prefab), statt über einer Rampe von wenigen Metern zu liegen."""
    nodes = {1: _pt(-600, 0), 2: _pt(600, 0), 11: _pt(0, -400), 12: _pt(0, -14), 13: _pt(0, 14), 14: _pt(0, 24), 15: _pt(0, 400), 16: _pt(400, 24)}
    ways = [(1, [1, 2], {"highway": "motorway", "oneway": "yes", "ref": "A 1"}), (2, [11, 12], {"highway": "track"}),
            (3, [12, 13], {"highway": "track", "tunnel": "yes", "layer": "-1"}), (4, [13, 14, 15], {"highway": "track"}),
            (5, [14, 16], {"highway": "track"})]
    rasterio = pytest.importorskip("rasterio")
    from rasterio.transform import from_origin
    pr = Projector(profile.crs, profile.origin_lonlat)
    center = pr.forward(np.array([11.5]), np.array([LAT]))[0] + np.array(pr.origin)
    with rasterio.open(tmp_path / "f.tif", "w", driver="GTiff", width=400, height=400, count=1, dtype="float32",
                       crs=profile.crs, transform=from_origin(center[0] - 1000, center[1] + 1000, 5, 5)) as ds:
        ds.write(np.full((400, 400), 100, "float32"), 1)
        ds.update_tags(OSM2ETS_DEM_KIND="dtm")
    model = build(str(write_osm(tmp_path / "j.osm", nodes, ways)), profile, "L5", dem_path=str(tmp_path / "f.tif"))
    j = next(j for j in model["junctions"] if j["osm_node"] == 14)
    top = np.mean([p[1] for r in model["roads"] if r["runs"][0]["highway"] == "motorway" for p in r["points"]])
    assert j["position"][1] <= top - 4.5 - 1.6 + 0.1, "Kreuzung liegt höher als die Durchfahrt"


def test_steep_track_does_not_pull_the_motorway_down():
    """Höhen nach Straßenrang: Autobahn (Rang 0) am Hang, daran über eine Zufahrt (Rang 2) eine Kette von Feldwegen (Rang 3),
    die mit 30 % ins Tal führt. Die Autobahn bleibt, wo sie ist; Zufahrt und Feldweg schließen dort an und fallen
    höchstens so steil wie erlaubt. Früher galt eine Hülle für alle: Die Autobahn lag meterweit unter dem Gelände."""
    from osm2ets.elevation import settle_grades
    # 0–20 Autobahn, 21–23 Zufahrt ab Punkt 10, 24–43 Feldweg
    z = np.concatenate([np.full(21, 100.0), [98.0, 96.0, 94.0], 94.0 - 3.0 * np.arange(1, 21)])
    chain = [10] + list(range(21, 44))
    ea = list(range(20)) + chain[:-1]
    eb = list(range(1, 21)) + chain[1:]
    erank = np.array([0] * 20 + [2] * 3 + [3] * 20)
    grade = np.array([0.06] * 20 + [0.10] * 3 + [0.15] * 20)
    vrank = np.array([0] * 21 + [2] * 3 + [3] * 20)
    out = settle_grades(z, ea, eb, grade * 10.0, erank, vrank)
    assert np.allclose(out[:21], 100.0)
    drop = np.abs(out[np.array(ea)] - out[np.array(eb)])
    assert np.all(drop <= grade * 10.0 + 1e-6), drop
    assert out[43] < 75.0, "der Weg folgt dem Gelände, soweit er darf"
    # allein in der Hülle für alle läge die Autobahn deutlich tiefer
    one = settle_grades(z, ea, eb, np.full(43, 0.6), np.zeros(43, int), np.zeros(44, int))
    assert one[10] < 90.0


def test_less_important_road_reaches_two_fixed_ones():
    """Nebenstraße zwischen zwei festen Straßen 9 m übereinander: Sie steigt gleichmäßig auf ganzer Länge (100 m, höchstens
    10 %), die beiden festen bleiben; mit nur 60 m reicht die Grenze nicht – dann trägt sie den Rest in der Mitte."""
    from osm2ets.elevation import settle_grades
    for n, ok in ((10, True), (6, False)):
        z = np.concatenate([np.full(n, 0.0), [9.0]])
        ea, eb = np.arange(n), np.arange(1, n + 1)
        vrank = np.full(n + 1, 2)
        vrank[[0, n]] = 0
        out = settle_grades(z, ea, eb, np.full(n, 1.0), np.full(n, 2), vrank)
        assert out[0] == 0.0 and out[n] == 9.0
        assert (np.abs(np.diff(out)).max() <= 1.0 + 1e-9) == ok
        assert np.all(np.diff(out) >= -1e-9)
