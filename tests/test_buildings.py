# SPDX-License-Identifier: GPL-3.0-or-later
"""Gebäude nahe der Strecke (buildings.building_entries) und ihre Regeln."""
import math

import numpy as np
import pytest

from osm2ets.buildings import DEALER_SIZES, greenhouse_rows, kind_of, market_body, market_site, min_rect, parse_height
from osm2ets.pipeline import build

from .conftest import write_osm
from .test_visible import _motorway, _pt


def _box(nodes, ways, wid, cx, cy, length, width, angle_deg=0.0, tags=None):
    """Rechteckiges Gebäude (Echtmeter; Mitte cx/cy, y nach Norden; Längsseite unter angle_deg gegen Osten)
    als geschlossener Weg mit den Knoten wid·10 …"""
    a = math.radians(angle_deg)
    u, n = (math.cos(a), math.sin(a)), (-math.sin(a), math.cos(a))
    ids = []
    for k, (fl, fw) in enumerate(((-1, -1), (1, -1), (1, 1), (-1, 1))):
        nodes[wid * 10 + k] = _pt(cx + fl * length / 2 * u[0] + fw * width / 2 * n[0],
                                  cy + fl * length / 2 * u[1] + fw * width / 2 * n[1])
        ids.append(wid * 10 + k)
    ways.append((wid, ids + [ids[0]], tags or {"building": "yes"}))


def test_kind_of_rules():
    """Art aus building=*, sonst aus eigenen Tags, umgebender landuse-Fläche und Grundfläche (m²)."""
    assert kind_of({"building": "house"}, None, 150) == "house"
    assert kind_of({"building": "house"}, None, 600) == "apartments"     # als Haus erfasster Block
    assert kind_of({"building": "garage"}, "residential", 18) == "garage"
    assert kind_of({"building": "yes"}, "residential", 10) == "shed"
    assert kind_of({"building": "yes"}, "residential", 30) == "garage"
    assert kind_of({"building": "yes"}, "residential", 140) == "house"
    assert kind_of({"building": "yes"}, "residential", 110, 22, 5) == "garage"     # Garagenzeile
    assert kind_of({"building": "yes"}, "residential", 110, 12, 9.2) == "house"
    assert kind_of({"building": "yes"}, "residential", 450) == "apartments"
    assert kind_of({"building": "yes"}, None, 900) == "industrial"       # große Halle im Freien
    assert kind_of({"building": "yes"}, "industrial", 2000) == "industrial"
    assert kind_of({"building": "yes"}, "farmyard", 400) == "farm"
    assert kind_of({"building": "yes", "shop": "supermarket"}, "retail", 1500) == "retail"
    assert kind_of({"building": "yes", "amenity": "place_of_worship"}, "religious", 300) == "church"
    assert kind_of({"building": "greenhouse"}, None, 300) == "greenhouse"
    assert kind_of({"building": "greenhouse"}, "residential", 12) == "shed"            # Gartengewächshaus
    assert kind_of({"building": "yes"}, "greenhouse_horticulture", 800) == "greenhouse"


def test_parse_height():
    """height in m (Komma oder Punkt, optional „m“), building:levels; Unlesbares und 0 zählen nicht."""
    assert parse_height({"height": "12.5"}) == (12.5, None)
    assert parse_height({"height": "7,5 m", "building:levels": "2"}) == (7.5, 2.0)
    assert parse_height({"height": "ca. 10", "building:levels": "0"}) == (None, None)


def test_min_rect_rotated_and_l_shape():
    """Kleinstes umschließendes Rechteck: gedrehtes Rechteck exakt, L-Form als Rechteck um die Hülle."""
    a = math.radians(30)
    u, n = np.array([math.cos(a), math.sin(a)]), np.array([-math.sin(a), math.cos(a)])
    c = np.array([5.0, -3.0])
    pts = np.array([c + sl * 10 * u + sw * 4 * n for sl, sw in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
    cx, cy, length, width, ang = min_rect(pts)
    assert (cx, cy) == pytest.approx((5.0, -3.0), abs=1e-3)
    assert (length, width) == pytest.approx((20.0, 8.0), abs=1e-3)
    assert math.degrees(ang) == pytest.approx(30.0, abs=1e-3)
    cx, cy, length, width, ang = min_rect(np.array([(0, 0), (12, 0), (12, 4), (4, 4), (4, 10), (0, 10)], float))
    assert (cx, cy, length, width) == pytest.approx((6.0, 5.0, 12.0, 10.0), abs=1e-3)
    assert abs(math.sin(ang)) < 1e-6


def test_buildings_near_route(tmp_path, profile):
    """Gebäude bis buildings.near_m neben Kern und Rampen kommen ins Zwischenformat, weiter entfernte
    nicht. Art aus landuse und Fläche, Richtung zur nächsten Straße – auch zu einer, die nicht in der Karte
    ist, aber nicht zur Autobahn. Ein Gebäude, das in einem größeren liegt, entfällt."""
    nodes, ways = {}, []
    _motorway(nodes, ways)                       # Fahrbahnen bei y = 0 und y = 30
    nodes.update({51: _pt(-300, 150), 52: _pt(300, 150)})
    ways.append((51, [51, 52], {"highway": "residential"}))     # Wohnstraße, in L1 nicht in der Karte
    nodes.update({61: _pt(-250, 110), 62: _pt(150, 110), 63: _pt(150, 145), 64: _pt(-250, 145)})
    ways.append((61, [61, 62, 63, 64, 61], {"landuse": "residential"}))
    _box(nodes, ways, 101, 0, 130, 12, 9, tags={"building": "yes", "building:levels": "2"})   # Haus
    _box(nodes, ways, 102, 20, 132, 6, 3.5)                       # Garage
    _box(nodes, ways, 103, 200, 70, 40, 20, angle_deg=15)          # Halle außerhalb des Wohngebiets
    _box(nodes, ways, 104, 200, 70, 6, 4)                          # in der Halle (doppelt erfasst)
    _box(nodes, ways, 105, 0, 1000, 12, 9, tags={"building": "house"})   # zu weit weg
    _box(nodes, ways, 106, 100, -15, 10, 8, tags={"building": "house"})  # südlich, nur die Autobahn nah
    model = build(str(write_osm(tmp_path / "g.osm", nodes, ways)), profile, "L1")
    by_id = {b["osm"]: b for b in model["buildings"]}
    assert set(by_id) == {"w101", "w102", "w103", "w106"}, sorted(by_id)
    house, garage, hall = by_id["w101"], by_id["w102"], by_id["w103"]
    # Spielkoordinaten (UTM, z = −Norden): Richtungen um die Meridiankonvergenz gedreht – Bezug ist die
    # Autobahn, die genau nach Osten läuft
    mw = next(r for r in model["roads"] if r["role"] == "core")["points"]
    east = math.degrees(math.atan2(mw[-1][2] - mw[0][2], mw[-1][0] - mw[0][0]))
    east = east if abs(east) < 90 else east - math.copysign(180, east)
    assert (house["kind"], house["landuse"], house["levels"]) == ("house", "residential", 2.0)
    assert (house["length"], house["width"]) == pytest.approx((12, 9), abs=0.1)
    assert math.dist(house["center"], by_id["w106"]["center"]) == pytest.approx(math.hypot(100, 145), abs=0.4)
    north = math.radians(east - 90)                                    # zur Wohnstraße im Norden
    assert house["street"] == pytest.approx([math.cos(north), math.sin(north)], abs=0.01)
    assert garage["kind"] == "garage"
    assert hall["kind"] == "industrial" and hall["angle"] - east == pytest.approx(-15, abs=0.1)
    assert by_id["w106"]["street"] is None                             # Autobahn zählt nicht als Straße
    assert model["stats"]["buildings"]["nested"] == 1


def test_buildings_along_access_roads_and_churches_from_afar(tmp_path, profile):
    """Auch an Zufahrten zu Firmen stehen Häuser; eine Kirche sieht man weiter als ein Haus."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(100, -700), 32: _pt(100, -900)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}), (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"})]
    _box(nodes, ways, 101, 100, -960, 150, 100, tags={"landuse": "industrial"})
    _box(nodes, ways, 102, 100, -950, 50, 40, tags={"building": "industrial", "name": "Huber"})
    _box(nodes, ways, 103, 130, -720, 12, 9, tags={"building": "house"})
    _box(nodes, ways, 104, -2000, 900, 12, 9, tags={"building": "house"})
    _box(nodes, ways, 105, -2000, 950, 25, 12, tags={"building": "church"})
    _box(nodes, ways, 106, -2000, 1900, 25, 12, tags={"building": "church"})
    model = build(str(write_osm(tmp_path / "z.osm", nodes, ways)), profile, "L1")
    assert [c["names"] for c in model["companies"]] == [["Huber"]]
    assert {b["osm"] for b in model["buildings"]} == {"w102", "w103", "w105"}


def test_angled_house_leaves_its_yard_free(tmp_path, profile):
    """Ein Wohnhaus mit deutlichem Winkel (Flügel 7 m breit) kommt als zwei Rechtecke, die Garage in seinem Hof bleibt stehen."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    for k, (x, y) in enumerate([(0, 0), (22, 0), (22, 7), (7, 7), (7, 20), (0, 20)]):
        nodes[200 + k] = _pt(x, 60 + y)
    ways.append((201, [200, 201, 202, 203, 204, 205, 200], {"building": "house"}))
    _box(nodes, ways, 202, 14, 72, 6, 4, tags={"building": "garage"})
    model = build(str(write_osm(tmp_path / "h.osm", nodes, ways)), profile, "L1")
    by_id = {b["osm"]: b for b in model["buildings"]}
    assert set(by_id) == {"w201/0", "w201/1", "w202"}
    assert sorted(by_id[k]["width"] for k in ("w201/0", "w201/1")) == pytest.approx([7, 7], abs=0.3)


def test_overlapping_neighbours_are_parted():
    """Zwei Rechtecke überdecken sich um 2 m: Gekürzt wird das, dessen Grundriss sein Rechteck schlechter füllt; Teile eines Gebäudes bleiben."""
    from osm2ets.buildings import part_neighbours

    def entry(osm, x, length, area):
        return {"osm": osm, "kind": "house", "center": [x, 0.0], "length": length, "width": 10.0, "angle": 0.0, "area": area, "fill": 1.0}
    a, b = entry("w1", 0.0, 20.0, 200.0), entry("w2", 16.0, 16.0, 120.0)
    assert part_neighbours([a, b]) == 1
    assert (a["length"], a["center"]) == (20.0, [0.0, 0.0])
    assert b["length"] == pytest.approx(14.0) and b["center"][0] == pytest.approx(17.0)
    assert part_neighbours([entry("w3/0", 0.0, 20.0, 200.0), entry("w3/1", 16.0, 16.0, 160.0)]) == 0


def test_angled_hall_becomes_two_rectangles(tmp_path, profile):
    """Eine große Halle mit Winkel kommt als zwei Rechtecke, die ihre Flügel genau treffen; dazwischen bleibt der Hof frei, und das Haus
    darin fällt nicht weg. Kleine Häuser mit Winkel und volle Rechtecke bleiben ein Stück."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    ell = [(0, 0), (80, 0), (80, 20), (20, 20), (20, 60), (0, 60)]
    turn = math.radians(25)
    for k, (x, y) in enumerate(ell):
        nodes[200 + k] = _pt(-200 + x * math.cos(turn) - y * math.sin(turn), 60 + x * math.sin(turn) + y * math.cos(turn))
        nodes[210 + k] = _pt(100 + x / 8, 60 + y / 8)
    ways += [(201, [200, 201, 202, 203, 204, 205, 200], {"building": "warehouse"}), (202, [210, 211, 212, 213, 214, 215, 210], {"building": "house"})]
    c = (-200 + 45 * math.cos(turn) - 40 * math.sin(turn), 60 + 45 * math.sin(turn) + 40 * math.cos(turn))
    _box(nodes, ways, 203, *c, 12, 9, angle_deg=25, tags={"building": "house"})
    model = build(str(write_osm(tmp_path / "w.osm", nodes, ways)), profile, "L1")
    by_id = {b["osm"]: b for b in model["buildings"]}
    assert set(by_id) == {"w201/0", "w201/1", "w202", "w203"} and model["stats"]["buildings"]["split"] == 1
    sizes = sorted((by_id[k]["length"], by_id[k]["width"]) for k in ("w201/0", "w201/1"))
    assert sizes in ([pytest.approx((40, 20), abs=0.4), pytest.approx((80, 20), abs=0.4)],
                     [pytest.approx((60, 20), abs=0.4), pytest.approx((60, 20), abs=0.4)])
    assert all(b["fill"] > 0.98 for k, b in by_id.items() if "/" in k)


def test_greenhouse_rows_fill_area():
    """Reihen entlang der Längsseite, 9,4 m breit, 2,5 m Weg, 1,5 m Rand, mittig; zu schmale Fläche: keine."""
    a = math.radians(30)
    u, v = np.array([math.cos(a), math.sin(a)]), np.array([-math.sin(a), math.cos(a)])
    g = np.array([u * su * 30 + v * sv * 20 for su, sv in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
    rows = greenhouse_rows(g)
    assert len(rows) == 3
    assert [r[2] for r in rows] == pytest.approx([57] * 3) and [r[3] for r in rows] == pytest.approx([9.4] * 3)
    assert all(math.degrees(r[4]) == pytest.approx(30, abs=0.01) for r in rows)
    offs = sorted(float(np.dot([r[0], r[1]], v)) for r in rows)
    assert offs == pytest.approx([-11.9, 0, 11.9], abs=1e-3)
    assert greenhouse_rows(np.array([(0, 0), (40, 0), (40, 11), (0, 11)], float)) == []


def test_greenhouse_area_without_buildings_gets_rows(tmp_path, profile):
    """Gewächshausfläche nahe der Strecke ohne Gebäude: Reihen (kind greenhouse); mit Gebäude darin: keine."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 401, 0, 120, 60, 40, tags={"landuse": "greenhouse_horticulture"})
    _box(nodes, ways, 402, 200, 120, 60, 40, tags={"landuse": "greenhouse_horticulture"})
    _box(nodes, ways, 403, 200, 120, 20, 10, tags={"building": "greenhouse"})
    model = build(str(write_osm(tmp_path / "g.osm", nodes, ways)), profile, "L1")
    rows = [b for b in model["buildings"] if b["osm"].startswith("w401/")]
    assert len(rows) == 3 and all(b["kind"] == "greenhouse" and b["length"] == pytest.approx(57, abs=0.5) for b in rows)
    assert not any(b["osm"].startswith("w402/") for b in model["buildings"])
    assert next(b for b in model["buildings"] if b["osm"] == "w403")["kind"] == "greenhouse"
    assert model["stats"]["buildings"]["greenhouse_rows"] == 3


def test_unsorted_file_falls_back_to_closed_ways(tmp_path, profile, caplog):
    """Nicht nach IDs sortierte Datei: osmium setzt dann keine Flächen zusammen – Gebäude aus geschlossenen
    Wegen kommen trotzdem (Multipolygone nicht), der Lauf bricht nicht ab."""
    nodes, ways = {}, []
    _box(nodes, ways, 101, 0, 80, 12, 9, tags={"building": "house"})
    _motorway(nodes, ways)                       # Wege 1 und 11 nach 101
    model = build(str(write_osm(tmp_path / "u.osm", nodes, ways)), profile, "L1")
    assert "nicht nach IDs sortiert" in caplog.text
    assert [b["osm"] for b in model["buildings"]] == ["w101"]
    assert model["buildings"][0]["kind"] == "house"



def test_forest_with_clearing_and_leaf_type(tmp_path, profile):
    """Wald als Multipolygon mit Lichtung und leaf_type; Wäldchen unter forests.min_area_m2 und Wälder
    weiter als forests.near_m von den Straßen der Karte entfallen; landcover=trees zählt als Wald."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 201, 0, 300, 400, 200, tags={})                       # Außenring
    _box(nodes, ways, 202, 0, 300, 50, 40, tags={})                         # Lichtung
    _box(nodes, ways, 203, 500, 300, 10, 10, tags={"natural": "wood"})      # 100 m² – zu klein
    _box(nodes, ways, 204, 0, -200, 200, 100, tags={"landcover": "trees"})  # südlich der Autobahn
    _box(nodes, ways, 205, 0, 2000, 300, 300, tags={"landuse": "forest"})   # zu weit weg
    rel = (301, [("w", 201, "outer"), ("w", 202, "inner")],
           {"type": "multipolygon", "landuse": "forest", "leaf_type": "needleleaved"})
    model = build(str(write_osm(tmp_path / "w.osm", nodes, ways, [rel])), profile, "L1")
    fo = {f["osm"]: f for f in model["forests"]}
    assert set(fo) == {"r301", "w204"}, sorted(fo)
    assert (fo["r301"]["leaf"], len(fo["r301"]["inner"])) == ("needleleaved", 1)
    assert fo["w204"]["leaf"] == "mixed"                               # ohne leaf_type
    xs = [p[0] for p in fo["r301"]["outer"]]
    assert max(xs) - min(xs) == pytest.approx(400, abs=10)          # um die Meridiankonvergenz gedreht
    assert model["forest_near_m"] == profile.forests["near_m"]


def test_trees_and_tree_rows_near_route(tmp_path, profile):
    """Einzelbäume (natural=tree) und Baumreihen (natural=tree_row) nahe der Strecke mit Blattwerk aus
    leaf_type, sonst aus der Gattung (genus) bzw. leaf_cycle; Höhe aus height."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    nodes.update({901: (*_pt(50, 80), {"natural": "tree", "genus": "Picea"}),
                  902: (*_pt(60, 80), {"natural": "tree", "height": "18 m"}),
                  903: (*_pt(70, 80), {"natural": "tree", "leaf_type": "leafless"}),
                  904: (*_pt(80, 2000), {"natural": "tree"})})                 # zu weit weg
    nodes.update({911: _pt(-100, 120), 912: _pt(100, 120)})
    ways.append((911, [911, 912], {"natural": "tree_row", "leaf_type": "needleleaved"}))
    path = write_osm(tmp_path / "t.osm", nodes, ways)
    model = build(str(path), profile, "L1")
    trees = {t["osm"]: t for t in model["trees"]}
    assert set(trees) == {"n901", "n902", "n903"}                       # n904 zu weit weg
    assert trees["n901"]["leaf"] == "needleleaved" and trees["n901"]["genus"] == "Picea"
    assert trees["n902"]["leaf"] == "broadleaved" and trees["n902"]["height"] == pytest.approx(18)
    assert trees["n903"]["leaf"] == "leafless"
    assert [(r["osm"], r["leaf"], len(r["points"])) for r in model["tree_rows"]] == [("w911", "needleleaved", 2)]


def test_market_body_of_a_supermarket(tmp_path, profile):
    """Supermarkt mit Rücksprung und Anbau: ein Rechteck auf seinem Hauptkörper, längs der Wände; Haupteingang und Punkt-Supermarkt."""
    ring = np.array([(0, 0), (20, 0), (20, 5), (76, 5), (76, 12), (64, 12), (64, 48), (25, 48), (25, 40), (0, 40)], dtype=float)
    x, z, length, width, ang, inside = market_body(ring)
    assert length == pytest.approx(64, abs=0.2) and 42 <= width <= 48 and abs(math.sin(2 * ang)) < 0.01
    assert x == pytest.approx(32, abs=0.2) and inside > 2400
    turn = np.array([[math.cos(0.3), math.sin(0.3)], [-math.sin(0.3), math.cos(0.3)]])
    assert market_body(ring @ turn)[2] == pytest.approx(64, abs=0.3)
    assert market_body(np.array([(0, 0), (60, 0), (60, 20), (0, 20)], dtype=float)) is None          # zu schmal
    assert market_body(np.array([(0, 0), (150, 0), (150, 90), (0, 90)], dtype=float)) is None        # viel zu groß
    land = np.array([(-30, -100), (100, -100), (100, 100), (-30, 100)], dtype=float)
    site = np.array(market_site(land, 0, 0, 60, 40, 0.0))          # 20 m rundum, links nur bis zur Grenze des Grundstücks
    assert site.min(axis=0) == pytest.approx([-30, -40]) and site.max(axis=0) == pytest.approx([50, 40])
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 701, 0, 100, 56, 45, tags={"building": "retail", "shop": "supermarket"})
    _box(nodes, ways, 702, 150, 100, 56, 45, tags={"building": "yes"})
    _box(nodes, ways, 703, 300, 100, 56, 45, tags={"building": "retail"})
    nodes[7029] = (*_pt(150, 100), {"shop": "supermarket"})
    nodes[7019] = (*_pt(10, 77.5), {"entrance": "main"})
    ways[-3] = (701, [7010, 7019, 7011, 7012, 7013, 7010], ways[-3][2])
    b = {e["osm"]: e for e in build(str(write_osm(tmp_path / "m.osm", nodes, ways)), profile, "L1")["buildings"]}
    assert b["w701"]["market"] and b["w702"]["market"] and "market" not in b["w703"]
    door = np.array(b["w701"]["entrance"]) - np.array(b["w701"]["center"])
    assert np.hypot(*door) == pytest.approx(math.hypot(10, 22.5), abs=0.5) and b["w702"]["entrance"] is None


def test_car_dealer(tmp_path, profile):
    """Autohaus am Gebäude oder als Punkt darin (nur shop=car): sein Hauptkörper als ein Rechteck statt zerlegt."""
    ring = np.array([(5, 13), (5, 0), (58, 0), (58, 26), (39, 26), (39, 23), (0, 23), (0, 13)], dtype=float)
    assert market_body(ring) is None and market_body(ring, 1.0, DEALER_SIZES)[2:4] == pytest.approx((58, 26), abs=0.2)
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 701, 0, 100, 56, 26, tags={"building": "commercial"})
    _box(nodes, ways, 702, 150, 100, 56, 26, tags={"building": "commercial"})
    nodes[7029] = (*_pt(5, 100), {"shop": "car"})
    nodes[7039] = (*_pt(155, 100), {"shop": "car_repair", "name": "Autohaus X", "email": "info@autohaus-x.de"})
    b = {e["osm"]: e for e in build(str(write_osm(tmp_path / "d.osm", nodes, ways)), profile, "L1")["buildings"]}
    assert b["w701"]["dealer"] and "dealer" not in b["w702"]


def test_markets_and_fuel_shops(tmp_path, profile):
    """Supermärkte bis market_m mit ihrer Marke, andere Läden so weit weg nicht; Tankstellen-Shop über Tag oder Punkt darin."""
    nodes, ways = {}, []
    _motorway(nodes, ways)
    _box(nodes, ways, 60, 0, 450, 40, 25, tags={"building": "retail", "shop": "supermarket", "brand": "Norma"})
    _box(nodes, ways, 61, 100, 450, 40, 25, tags={"building": "retail"})
    _box(nodes, ways, 62, 200, 450, 40, 25, tags={"building": "retail"})
    nodes[9001] = (*_pt(200, 450), {"shop": "supermarket", "name": "Dorfladen"})
    _box(nodes, ways, 63, 0, 900, 40, 25, tags={"building": "retail", "shop": "supermarket", "brand": "Lidl"})
    _box(nodes, ways, 64, 0, 100, 16, 8, tags={"building": "commercial", "amenity": "fuel"})
    _box(nodes, ways, 65, 100, 100, 16, 8, tags={"building": "yes"})
    nodes[9002] = (*_pt(100, 100), {"amenity": "fuel"})
    doc = build(str(write_osm(tmp_path / "m.osm", nodes, ways)), profile, "L1")
    got = {b["osm"].split("/")[0]: (b.get("brand"), b.get("fuel_shop")) for b in doc["buildings"]}
    assert got == {"w60": ("Norma", None), "w62": ("Dorfladen", None), "w64": (None, True), "w65": (None, True)}
