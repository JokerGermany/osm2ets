# SPDX-License-Identifier: GPL-3.0-or-later
"""Zusätze je Detailstufe: kurze Verbindungen gleicher Stufe, Notfallbuchten, Zufahrten."""
import numpy as np
import pytest

from osm2ets.pipeline import build

from .conftest import write_osm

LAT = 50.0
DX = 1 / 71_500   # ≈ 1 m in Länge bei 50° N
DY = 1 / 111_200  # ≈ 1 m in Breite


def _pt(x_m, y_m):
    return (11.5 + x_m * DX, LAT + y_m * DY)


def _ways_in(model):
    out = {}
    for r in model["roads"]:
        for run in r["runs"]:
            for w in run["osm_ways"]:
                out.setdefault(w, set()).add(run["role"])
    return out


def _interchange(gap_m):
    """Autobahn W–O, zwei Rampen enden an einer Bundesstraße (N–S) im Abstand gap_m."""
    nodes = {1: _pt(-2000, 0), 2: _pt(-200, 0), 3: _pt(200, 0), 4: _pt(2000, 0),
             # Bundesstraße
             20: _pt(0, -1500), 21: _pt(0, -gap_m / 2), 22: _pt(0, gap_m / 2), 23: _pt(0, 1500)}
    ways = [(1, [1, 2, 3, 4], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [3, 22], {"highway": "motorway_link", "oneway": "no"}),
            (10, [20, 21], {"highway": "primary", "ref": "B 1"}),
            (11, [21, 22], {"highway": "primary", "ref": "B 1"}),
            (12, [22, 23], {"highway": "primary", "ref": "B 1"})]
    return nodes, ways


def test_short_link_between_two_ramps_in_l1(tmp_path, profile):
    nodes, ways = _interchange(300)
    model = build(str(write_osm(tmp_path / "a.osm", nodes, ways)), profile, "L1")
    w = _ways_in(model)
    assert w[11] == {"connector"}            # Bundesstraße zwischen den Rampen (300 m)
    # darüber hinaus nur die 50-m-Verlängerung der Bundesstraße
    for wid in (10, 12):
        km = sum(r["length_m"] for r in model["roads"] if wid in r["runs"][0]["osm_ways"])
        assert 49 <= km <= 51, (wid, km)
    assert model["stats"]["same_level_links"]["links"] == 1


def test_long_link_is_not_added(tmp_path, profile):
    nodes, ways = _interchange(700)
    model = build(str(write_osm(tmp_path / "b.osm", nodes, ways)), profile, "L1")
    # nicht verbunden: von Weg 11 nur die beiden 50-m-Verlängerungen an den Rampenenden
    km = sum(r["length_m"] for r in model["roads"] if 11 in r["runs"][0]["osm_ways"])
    assert km <= 101, km


def test_loop_at_same_road_is_rejected(tmp_path, profile):
    # Bundesstraße mit einer Schleife (Tankstelle): 100 m auf der Straße, 160 m über die Schleife
    nodes = {1: _pt(0, 0), 2: _pt(400, 0), 3: _pt(500, 0), 4: _pt(900, 0),
             5: _pt(420, 30), 6: _pt(480, 30)}
    ways = [(1, [1, 2, 3, 4], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 5, 6, 3], {"highway": "service"})]
    model = build(str(write_osm(tmp_path / "c.osm", nodes, ways)), profile, "L2")
    # keine Verbindung der Stufe – nur als Sichtstück (unmittelbar neben der Straße)
    assert _ways_in(model).get(2, set()) <= {"visible"}
    assert model["stats"]["same_level_links"]["rejected_loop"] == 1


def test_escape_lane_next_to_road(tmp_path, profile):
    nodes = {1: _pt(0, 0), 2: _pt(500, 0), 3: _pt(1000, 0), 4: _pt(600, 40),
             10: _pt(0, 300), 11: _pt(200, 320)}
    ways = [(1, [1, 2, 3], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 4], {"highway": "escape"}),
            (3, [10, 11], {"highway": "escape"})]   # nicht an der Strecke
    model = build(str(write_osm(tmp_path / "d.osm", nodes, ways)), profile, "L2")
    w = _ways_in(model)
    assert w[2] == {"connector"}
    assert 3 not in w


def test_industry_near_exit_whole_area_but_not_without_exit(tmp_path, profile):
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0),
             # Rampe endet an einer Gemeindestraße (Knoten 21)
             21: _pt(0, -150), 31: _pt(60, -150), 32: _pt(150, -150),
             # Gewerbegebiet am Ende der Gemeindestraße (200 m von der Rampe), zwei Straßen darin
             40: _pt(140, -250), 41: _pt(400, -250), 42: _pt(400, -50), 43: _pt(140, -50),
             51: _pt(300, -150), 52: _pt(300, -100), 53: _pt(300, -200),
             # Firma direkt neben der Autobahn, Zufahrt erst 2,5 km weiter über die Gemeindestraße
             60: _pt(2000, 40), 61: _pt(2100, 40), 62: _pt(2100, 120), 63: _pt(2000, 120),
             70: _pt(2050, 80), 71: _pt(2050, 400), 72: _pt(-200, 400)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),     # 150 m bis ins Gebiet
            (4, [40, 41, 42, 43, 40], {"landuse": "industrial"}),
            (5, [32, 51, 52], {"highway": "service"}),
            (6, [51, 53], {"highway": "service"}),
            (7, [60, 61, 62, 63, 60], {"landuse": "industrial"}),
            (8, [70, 71, 72, 21], {"highway": "unclassified"})]
    model = build(str(write_osm(tmp_path / "e.osm", nodes, ways)), profile, "L1")
    w = _ways_in(model)
    assert 3 in w                          # Zufahrt zum nahen Gebiet
    assert 5 in w and 6 in w               # ganzes Gebiet
    assert w.get(8, set()) <= {"visible"}  # Firma an der Autobahn ohne nahe Ausfahrt: keine Zufahrt


def test_rest_area_loop_on_motorway_is_kept(tmp_path, profile):
    # Rastplatz: Schleife von der Autobahn (Knoten 2) zurück auf die Autobahn (Knoten 3), 700 m
    nodes = {1: _pt(-2000, 0), 2: _pt(-300, 0), 3: _pt(300, 0), 4: _pt(2000, 0),
             5: _pt(-200, -60), 6: _pt(200, -60)}
    ways = [(1, [1, 2, 3, 4], {"highway": "motorway", "oneway": "yes", "ref": "A 9"}),
            (2, [2, 5, 6, 3], {"highway": "service"})]
    model = build(str(write_osm(tmp_path / "r.osm", nodes, ways)), profile, "L1")
    assert _ways_in(model)[2] == {"connector"}
    assert model["stats"]["same_level_links"]["rest_loops"] == 1


def test_fuel_station_loop_on_road_is_kept(tmp_path, profile):
    # Tankstelle an der Bundesstraße: Ein- und Ausfahrt 60 m auseinander (eine Schleife)
    nodes = {1: _pt(0, 0), 2: _pt(400, 0), 3: _pt(460, 0), 4: _pt(900, 0),
             5: _pt(410, 25), 6: _pt(450, 25),
             10: _pt(415, 30), 11: _pt(445, 30), 12: _pt(445, 45), 13: _pt(415, 45)}
    ways = [(1, [1, 2, 3, 4], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 5], {"highway": "service"}),
            (3, [5, 6], {"highway": "service"}),
            (4, [6, 3], {"highway": "service"}),
            (5, [10, 11, 12, 13, 10], {"amenity": "fuel", "building": "yes"})]
    model = build(str(write_osm(tmp_path / "f.osm", nodes, ways)), profile, "L2")
    w = _ways_in(model)
    assert w.get(2) == {"connector"} and w.get(3) == {"connector"} and w.get(4) == {"connector"}
    assert model["stats"]["services_access"]["connected"] == 1


def test_truck_stop_near_exit_with_both_accesses(tmp_path, profile):
    # Autohof 150 m hinter dem Rampenende, mit Ein- und Ausfahrt zur Gemeindestraße
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0),
             21: _pt(0, -150), 31: _pt(100, -150), 32: _pt(250, -150), 33: _pt(400, -150),
             40: _pt(140, -230), 41: _pt(210, -230),
             50: _pt(150, -260), 51: _pt(200, -260), 52: _pt(200, -300), 53: _pt(150, -300)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32, 33], {"highway": "unclassified"}),
            (4, [31, 40], {"highway": "service"}),
            (5, [40, 41], {"highway": "service"}),
            (6, [41, 32], {"highway": "service"}),
            (7, [50, 51, 52, 53, 50], {"amenity": "fuel", "name": "Autohof"})]
    model = build(str(write_osm(tmp_path / "t.osm", nodes, ways)), profile, "L1")
    w = _ways_in(model)
    assert 4 in w and 5 in w and 6 in w      # Schleife über den Autohof
    assert 3 in w                            # Zufahrt vom Rampenende


def test_private_ways_only_in_l5_and_marked(tmp_path, profile):
    nodes = {1: _pt(0, 0), 2: _pt(500, 0), 3: _pt(1000, 0), 4: _pt(500, 300), 5: _pt(700, 300)}
    ways = [(1, [1, 2, 3], {"highway": "primary", "ref": "B 1"}),
            (2, [2, 4, 5], {"highway": "service", "access": "private"}),            # Firmengelände
            (3, [4, 1], {"highway": "track", "access": "no", "motor_vehicle": "yes"})]   # Kfz frei
    path = str(write_osm(tmp_path / "p.osm", nodes, ways))
    assert _ways_in(build(path, profile, "L4")).get(2) == {"visible"}      # nur zu sehen, nicht befahrbar
    profile.extras["visible_closed"] = False
    assert 2 not in _ways_in(build(path, profile, "L4"))
    model = build(path, profile, "L5")
    access = {w: run.get("access") for r in model["roads"] for run in r["runs"] for w in run["osm_ways"]}
    assert access[2] == "private"
    assert access[3] is None and access[1] is None



def test_road_ends_are_extended_50_m(tmp_path, profile):
    # L1: Rampe endet an der Bundesstraße (T-Kreuzung); die geht in beide Richtungen weiter
    nodes = {1: _pt(-2000, 0), 2: _pt(-200, 0), 3: _pt(2000, 0),
             21: _pt(0, -300),
             30: _pt(-400, -300), 31: _pt(-20, -300), 32: _pt(400, -300),
             40: _pt(0, -320), 41: _pt(0, -600)}          # kurze Gemeindestraße an 21 (geradeaus)
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [30, 31, 21, 32], {"highway": "primary", "ref": "B 1"}),
            (4, [21, 40, 41], {"highway": "unclassified"})]
    profile.extras["same_level_max_m"] = 0          # nur die Verlängerung prüfen
    profile.industry["enabled"] = False
    model = build(str(write_osm(tmp_path / "x.osm", nodes, ways)), profile, "L1")
    ext = [r for r in model["roads"] if r["runs"][0]["role"] == "connector"]
    lengths = sorted(round(r["length_m"]) for r in ext)
    # drei Arme ab Knoten 21: B 1 nach West und Ost, Gemeindestraße nach Süden – je 50 m
    assert len(ext) == 3 and all(abs(L - 50) <= 1 for L in lengths), lengths
    assert all(r["end"]["kind"] == "cut" or r["start"]["kind"] == "cut" for r in ext)
    assert model["stats"]["end_extensions"]["ends"] == 1
    # ohne Verlängerung endet die Rampe einfach
    profile.extras["end_extension_m"] = 0
    model0 = build(str(write_osm(tmp_path / "y.osm", nodes, ways)), profile, "L1")
    assert not [r for r in model0["roads"] if r["runs"][0]["role"] == "connector"]


def test_short_gap_after_cut_end_is_closed(profile):
    """Angeschnittenes Ende 30 m vor einem Knoten, an dem ein anderes Stück der Karte endet: ganz aufnehmen."""
    from array import array

    from osm2ets.extras import close_end_gaps, extend_ends, local_xy
    from osm2ets.network import Network
    from osm2ets.osmread import Way

    def ll(x, y):
        return (11.5 + x / 71500.0, 50.0 + y / 111320.0)

    loc = {1: ll(0, 0), 2: ll(100, 0), 3: ll(180, 0), 4: ll(400, 0)}
    net = Network([Way(1, array("q", [1, 2]), {"highway": "primary"}),
                   Way(2, array("q", [2, 3]), {"highway": "unclassified"}),
                   Way(3, array("q", [3, 4]), {"highway": "unclassified"})], profile)
    for e in net.edges:
        if e.way.id == 1:
            e.role = "main"
    xy = local_xy(loc)
    ends = extend_ends(net, xy, loc, frozenset({"unclassified"}), 50.0)
    assert len(ends["partial"]) == 1                  # 50 von 80 m
    far = {e.way.id: e for e in net.edges}
    xy = local_xy({**loc, **ends["locations"]})
    assert close_end_gaps(net, dict(ends), {4}, xy) == 0          # an Knoten 3 endet nichts
    assert close_end_gaps(net, ends, {3}, xy) == 1                # Sichtstück ab Knoten 3: Lücke 30 m
    assert far[2].role == "connector" and not ends["partial"]
    # derselbe OSM-Weg geht als Sichtstück weiter: auch eine 70-m-Lücke wird geschlossen (sonst fehlt mitten in der
    # Straße ein Stück), bei einem anderen Weg nicht
    for same, closed in ((True, 1), (False, 0)):
        loc2 = {1: ll(0, 0), 2: ll(100, 0), 3: ll(220, 0), 4: ll(400, 0), 5: ll(220, 200)}
        net2 = Network([Way(1, array("q", [1, 2]), {"highway": "primary"}),
                        Way(2, array("q", [2, 3, 4]) if same else array("q", [2, 3]), {"highway": "unclassified"}),
                        Way(4, array("q", [3, 5]), {"highway": "track"})]
                       + ([] if same else [Way(3, array("q", [3, 4]), {"highway": "unclassified"})]), profile)
        for e in net2.edges:
            if e.way.id == 1:
                e.role = "main"
            elif 4 in e.node_ids() and 3 in e.node_ids():
                e.role = "visible"
        xy2 = local_xy(loc2)
        ends2 = extend_ends(net2, xy2, loc2, frozenset({"unclassified"}), 50.0)
        xy2 = local_xy({**loc2, **ends2["locations"]})
        assert close_end_gaps(net2, ends2, {3, 4}, xy2) == closed


def test_secret_paths_reach_map_over_other_ways():
    """Gesperrter Weg (blocked) ab Knoten 1, danach ein Feldweg (open) bis zur Straße der Karte (Knoten 9):
    beide werden übernommen; ein offener Weg direkt am Anschluss und ein zu weites Ziel nicht."""
    from types import SimpleNamespace as NS
    from osm2ets.extras import secret_paths

    def edge(i, nodes, role):
        return NS(idx=i, u=nodes[0], v=nodes[-1], role=role, node_ids=lambda reverse=False, n=nodes: n[::-1] if reverse else list(n))
    edges = [edge(0, [1, 2], "blocked"), edge(1, [2, 3, 9], "open"), edge(2, [1, 7], "open"), edge(3, [3, 8], "open")]
    adj = {}
    for e in edges:
        for k, n in enumerate((e.u, e.v)):
            adj.setdefault(n, []).append((e.idx, k))
    net = NS(edges=edges, adjacency=adj)
    xy = {1: (0, 0), 2: (100, 0), 3: (200, 0), 9: (300, 0), 7: (0, 50), 8: (900, 0)}
    assert secret_paths(net, xy, {1}, {7, 8, 9}, 500) == 2
    assert [e.role for e in edges] == ["connector", "connector", "open", "open"]


def test_company_area_with_building_exported_with_names(tmp_path, profile):
    # Rampe endet an einer Gemeindestraße; daneben Gewerbefläche mit Halle und Supermarkt (Marke), eine
    # Industriefläche nur mit Wohnhaus (keine Firma) und eine Gewerbefläche 2 km weiter (zu weit)
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0),
             21: _pt(0, -150), 31: _pt(60, -150), 32: _pt(150, -150),
             40: _pt(160, -260), 41: _pt(360, -260), 42: _pt(360, -160), 43: _pt(160, -160),
             44: _pt(200, -240), 45: _pt(260, -240), 46: _pt(260, -200), 47: _pt(200, -200),
             48: (*_pt(300, -220), {"shop": "supermarket", "brand": "EDEKA", "name": "EDEKA Müller"}),
             50: _pt(-100, -300), 51: _pt(-20, -300), 52: _pt(-20, -200), 53: _pt(-100, -200),
             54: _pt(-80, -280), 55: _pt(-60, -280), 56: _pt(-60, -260), 57: _pt(-80, -260),
             60: _pt(2000, -2000), 61: _pt(2100, -2000), 62: _pt(2100, -1900), 63: _pt(2000, -1900),
             64: _pt(2020, -1980), 65: _pt(2080, -1980), 66: _pt(2080, -1920), 67: _pt(2020, -1920)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),
            (4, [40, 41, 42, 43, 40], {"landuse": "commercial", "name": "Gewerbepark Ost"}),
            (5, [44, 45, 46, 47, 44], {"building": "warehouse", "operator": "Spedition Huber"}),
            (6, [50, 51, 52, 53, 50], {"landuse": "industrial"}),
            (7, [54, 55, 56, 57, 54], {"building": "house"}),
            (8, [60, 61, 62, 63, 60], {"landuse": "commercial"}),
            (9, [64, 65, 66, 67, 64], {"building": "industrial"})]
    model = build(str(write_osm(tmp_path / "co.osm", nodes, ways)), profile, "L1")
    cos = {c["osm_way"]: c for c in model["companies"]}
    assert set(cos) == {4}                      # Wohnhaus zählt nicht, 2 km weiter ist zu weit
    c = cos[4]
    assert c["landuse"] == "commercial" and 140 < c["reach_m"] < 160   # Rampenende → Gebiet
    assert c["names"][:3] == ["Gewerbepark Ost", "Spedition Huber", "EDEKA"]
    assert "EDEKA Müller" in c["names"]
    # dieselben Namen je Objekt mit dessen Tags: Fläche, Gebäude, Punkt (der Writer wählt danach den echten Namen)
    assert c["named"] == [
        {"name": "Gewerbepark Ost", "source": "area", "tags": {}},
        {"operator": "Spedition Huber", "source": "building", "tags": {"building": "warehouse"}},
        {"brand": "EDEKA", "name": "EDEKA Müller", "source": "poi", "tags": {"shop": "supermarket"}}]
    assert c["tags"]["shop"] == "supermarket" and c["tags"]["building"] == "warehouse"
    assert len(c["buildings"]) == 1 and c["buildings"][0]["building"] == "warehouse"
    assert 2200 < c["buildings"][0]["area"] < 2600   # 60 × 40 m


def test_estate_with_several_companies_gets_a_site_each(tmp_path, profile):
    """Gewerbegebiet mit zwei großen benannten Hallen: jede bekommt ihr eigenes Grundstück um die Halle, ohne die Nachbarhalle; mit
    einer benannten Halle oder ohne company_site_m2 bleibt es bei der ganzen Fläche."""
    from shapely.geometry import Polygon
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(200, -150), 32: _pt(500, -150),
             40: _pt(150, -400), 41: _pt(550, -400), 42: _pt(550, -160), 43: _pt(150, -160)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),
            (4, [40, 41, 42, 43, 40], {"landuse": "industrial", "name": "Gewerbepark Ost"})]
    for k, (wid, name) in enumerate(((5, "Käserei Huber"), (6, "Spedition Meier"))):
        x, n = 200 + 170 * k, 50 + 10 * k
        nodes.update({n: _pt(x, -260), n + 1: _pt(x + 100, -260), n + 2: _pt(x + 100, -200), n + 3: _pt(x, -200)})
        ways.append((wid, [n, n + 1, n + 2, n + 3, n], {"building": "industrial", "name": name}))
    path = str(write_osm(tmp_path / "gp.osm", nodes, ways))
    cos = {c["osm_way"]: c for c in build(path, profile, "L1")["companies"]}
    assert set(cos) == {5, 6} and cos[5]["names"] == ["Käserei Huber"] and cos[6]["names"] == ["Spedition Meier"]
    a, b = (Polygon(cos[k]["points"]) for k in (5, 6))
    halls = [Polygon([(x, z) for x, z in _game(profile, [nodes[i] for i in r])]) for r in ((50, 51, 52, 53), (60, 61, 62, 63))]
    assert a.contains(halls[0].centroid) and not a.intersects(halls[1]) and b.contains(halls[1].centroid) and not b.intersects(halls[0])
    assert all(len(c["buildings"]) == 1 for c in cos.values())
    profile.industry["company_site_m2"] = 0
    assert [c["osm_way"] for c in build(path, profile, "L1")["companies"]] == [4]
    profile.industry["company_site_m2"] = 1500.0
    ways[-1][2].pop("name")
    path = str(write_osm(tmp_path / "gp1.osm", nodes, ways))
    assert [c["osm_way"] for c in build(path, profile, "L1")["companies"]] == [4]


def _game(profile, lonlat):
    """(lon, lat)-Punkte in Spielkoordinaten (x, z)."""
    from osm2ets.geometry import Projector
    xy = Projector(profile.crs, profile.origin_lonlat).forward(np.array([p[0] for p in lonlat]), np.array([p[1] for p in lonlat]))
    return [(float(x) / profile.scale_h, float(-y) / profile.scale_h) for x, y in xy]


def test_car_parks_on_company_area_exported(tmp_path, profile):
    """Ebenerdige Parkplätze (auch Kundenparkplätze) zur Hälfte auf einer angebundenen Firmenfläche kommen mit
    surface/access ins Zwischenformat; Tiefgaragen und Parkplätze außerhalb nicht."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0),
             21: _pt(0, -150), 31: _pt(60, -150), 32: _pt(150, -150),
             40: _pt(160, -260), 41: _pt(360, -260), 42: _pt(360, -160), 43: _pt(160, -160),
             44: _pt(200, -240), 45: _pt(260, -240), 46: _pt(260, -200), 47: _pt(200, -200),
             70: _pt(280, -250), 71: _pt(340, -250), 72: _pt(340, -190), 73: _pt(280, -190),
             74: _pt(170, -190), 75: _pt(190, -190), 76: _pt(190, -170), 77: _pt(170, -170),
             78: _pt(-500, -400), 79: _pt(-450, -400), 80: _pt(-450, -350), 81: _pt(-500, -350)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),
            (4, [40, 41, 42, 43, 40], {"landuse": "retail"}),
            (5, [44, 45, 46, 47, 44], {"building": "retail", "shop": "supermarket"}),
            (10, [70, 71, 72, 73, 70], {"amenity": "parking", "access": "customers", "surface": "paving_stones"}),
            (11, [74, 75, 76, 77, 74], {"amenity": "parking", "parking": "underground"}),
            (12, [78, 79, 80, 81, 78], {"amenity": "parking"})]
    model = build(str(write_osm(tmp_path / "cp.osm", nodes, ways)), profile, "L1")
    assert {c["osm_way"] for c in model["companies"]} == {4}
    parks = model["car_parks"]
    assert [p["osm_way"] for p in parks] == [10]
    p = parks[0]
    assert p["company"] == 4 and p["surface"] == "paving_stones" and p["access"] == "customers"
    xs = [q[0] for q in p["points"]]; zs = [q[1] for q in p["points"]]
    assert 55 < max(xs) - min(xs) < 65 and 55 < max(zs) - min(zs) < 65


def test_car_park_with_own_entry_from_the_far_end(tmp_path, profile):
    """Parkplatz ohne Firma an einer Straße der Karte: die Fahrgasse beginnt in OSM auf dem Parkplatz am Feldweg und
    endet an der Straße – trotzdem wird die Einfahrt gebaut und der Parkplatz mit Fahrgasse und deren surface
    exportiert. Mit maxweight 3,5 t kein Lkw-Parkplatz."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(200, -150), 32: _pt(400, -150),
             40: _pt(150, -130), 41: _pt(250, -130), 42: _pt(250, -114), 43: _pt(150, -114),
             50: _pt(200, -122), 51: _pt(245, -122), 60: _pt(330, -60)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),
            (4, [51, 50, 31], {"highway": "service", "service": "parking_aisle", "surface": "gravel"}),
            (5, [51, 60], {"highway": "track"}),
            (10, [40, 41, 42, 43, 40], {"amenity": "parking", "maxweight": "3.5"})]
    from osm2ets.geometry import Projector
    from osm2ets.osmread import _car_only, read_ways
    from osm2ets.pipeline import _car_parks, _parking_entries
    path = str(write_osm(tmp_path / "pe.osm", nodes, ways))
    assert _car_only("3.5") and _car_only("3500 kg") and _car_only("3,5 t") and not _car_only("12") and not _car_only(None)
    roads = list(read_ways(path, frozenset({"unclassified", "track"}), frozenset(), frozenset()))
    assert [(w.id, w.nodes[0]) for w in _parking_entries(path, roads, frozenset())] == [(4, 31)]
    # führt die Gasse an ihrem anderen Ende ebenfalls von einer Straße herein, sind es zwei Einfahrten
    nodes |= {52: _pt(170, -122), 53: _pt(170, -60), 54: _pt(400, -60), 55: _pt(200, -128)}
    both = [w if w[0] != 4 else (4, [53, 52, 55, 50, 31], w[2]) for w in ways] + [(6, [53, 54], {"highway": "residential"})]
    two = str(write_osm(tmp_path / "pe2.osm", nodes, both)); streets = list(read_ways(two, frozenset({"unclassified", "residential"}), frozenset(), frozenset()))
    assert [(w.id, w.nodes[0]) for w in _parking_entries(two, streets, frozenset())] == [(4, 53), (4, 31)]
    # zweigt eine der beiden spitz von ihrer Straße ab, bleibt nur die andere
    nodes[54] = _pt(190, -110)
    two = str(write_osm(tmp_path / "pe3.osm", nodes, both))
    assert [(w.id, w.nodes[0]) for w in _parking_entries(two, streets, frozenset())] == [(4, 31)]
    # ihre unbefestigte Oberfläche steht im Zwischenformat, eine befestigte nicht
    def entry_surfaces(p):
        return {u["surface"] for r in build(p, profile, "L1")["roads"] for u in r["runs"] if u["service"] == "parking_entry"}
    assert entry_surfaces(path) == {"gravel"}
    hard = str(write_osm(tmp_path / "pe6.osm", nodes, [w if w[0] != 4 else (4, w[1], w[2] | {"surface": "asphalt"}) for w in ways]))
    assert entry_surfaces(hard) == {None}
    # die Gasse aus mehreren OSM-Wegen, ein Stück davon eine Brücke vor dem Parkplatz: eine Einfahrt durch alle, jedes Stück mit seinen Tags
    aisle = {"highway": "service", "service": "parking_aisle"}
    split = [w for w in ways if w[0] != 4] + [(4, [51, 50], aisle), (7, [56, 50], aisle | {"bridge": "yes"}), (8, [31, 56], aisle)]
    nodes[56] = _pt(200, -146)
    parts = str(write_osm(tmp_path / "pe4.osm", nodes, split))
    got = _parking_entries(parts, roads, frozenset())
    assert [(w.id, list(w.nodes), w.tags.get("bridge")) for w in got] == [(8, [31, 56], None), (7, [56, 50], "yes"), (4, [50, 51], None)]
    # zweigt dazwischen etwas ab, zählt das erste Stück für sich
    parts = str(write_osm(tmp_path / "pe5.osm", nodes, split + [(9, [56, 60], aisle)]))
    assert _parking_entries(parts, roads, frozenset()) == []
    model = build(path, profile, "L1")
    assert not any(a["kind"].startswith("parking") for a in model["areas"])
    projector = Projector(profile.crs, (11.5, LAT))
    assert _car_parks(path, projector, 1.0, []) == []
    (p,) = _car_parks(path, projector, 1.0, [], {4})
    assert p["osm_way"] == 10 and "company" not in p and p["surface"] == "gravel" and len(p["aisles"]) == 1


def test_car_park_strips_beside_an_aisle(tmp_path, profile):
    """Stellplatzstreifen neben einer Fahrgasse, die über eine Einfahrt (service=driveway) an der Straße hängt: Einfahrt und Gasse werden zusammen
    zur Parkplatzeinfahrt, der Streifen kommt ins Zwischenformat, das Autohaus daneben bekommt einen Hof. Geht die Einfahrt an der Gasse als
    Zufahrt weiter, zählt sie nicht."""
    from osm2ets.geometry import Projector
    from osm2ets.osmread import read_ways
    from osm2ets.pipeline import _car_parks, _dealer_yards, _parking_entries
    nodes = {31: _pt(200, -150), 32: _pt(400, -150), 33: _pt(300, -150), 34: _pt(300, -165), 35: _pt(285, -165), 36: _pt(220, -165), 37: _pt(320, -200),
             40: _pt(220, -156), 41: _pt(290, -156), 42: _pt(290, -161), 43: _pt(220, -161)}
    ways = [(3, [31, 33, 32], {"highway": "unclassified"}), (4, [33, 34], {"highway": "service", "service": "driveway"}),
            (5, [34, 35], {"highway": "service", "service": "parking_aisle"}), (6, [35, 36], {"highway": "service", "service": "parking_aisle"}),
            (10, [40, 41, 42, 43, 40], {"amenity": "parking"})]
    path = str(write_osm(tmp_path / "st.osm", nodes, ways))
    roads = list(read_ways(path, frozenset({"unclassified"}), frozenset(), frozenset()))
    assert [(w.id, list(w.nodes)) for w in _parking_entries(path, roads, frozenset())] == [(5, [33, 34, 35])]
    on = str(write_osm(tmp_path / "on.osm", nodes, ways + [(7, [34, 37], {"highway": "service", "service": "driveway"})]))
    assert _parking_entries(on, roads, frozenset()) == []
    projector = Projector(profile.crs, (11.5, LAT))

    def game(*pts):
        ll = [_pt(*p) for p in pts]
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll]))
        return [[float(x), float(-y)] for x, y in xy]

    parks = _car_parks(path, projector, 1.0, [], lanes=[game((285, -165), (220, -165))])
    assert [p["osm_way"] for p in parks] == [10] and _car_parks(path, projector, 1.0, [], lanes=[game((285, -190), (220, -190))]) == []

    def street(y):
        (ax, az), (bx, bz) = game((200, y), (400, y))
        return {"points": [[ax, 0, az], [bx, 0, bz]], "runs": [{"from": 0, "to": 1, "role": "core"}]}

    house = {"dealer": True, "center": game((255, -180))[0], "length": 50, "width": 20, "angle": 0}
    _dealer_yards([house], parks, [street(-150)])
    assert len(house["site"]) >= 6
    # eine Straße zwischen Haus und Parkplatz: kein Hof darüber
    house.pop("site")
    _dealer_yards([house], parks, [street(-165)])
    assert "site" not in house


def test_parking_bays_and_a_lot_behind_an_aisle(tmp_path, profile):
    """Parkbucht (parking=street_side) neben einer Straße der Karte kommt ins Zwischenformat, ein gewöhnlicher Parkplatz dort nicht. Beginnt die
    Fahrgasse eines Parkplatzes an einer befahrbaren Straße, gehört er dazu."""
    from osm2ets.geometry import Projector
    from osm2ets.pipeline import _car_parks
    nodes = {40: _pt(220, -154), 41: _pt(260, -154), 42: _pt(260, -156.5), 43: _pt(220, -156.5),
             50: _pt(300, -154), 51: _pt(340, -154), 52: _pt(340, -156.5), 53: _pt(300, -156.5),
             60: _pt(500, -200), 61: _pt(560, -200), 62: _pt(560, -260), 63: _pt(500, -260), 64: _pt(530, -190), 65: _pt(530, -250)}
    ways = [(10, [40, 41, 42, 43, 40], {"amenity": "parking", "parking": "street_side", "surface": "paving_stones"}),
            (11, [50, 51, 52, 53, 50], {"amenity": "parking", "parking": "surface"}),
            (12, [60, 61, 62, 63, 60], {"amenity": "parking"}), (13, [64, 65], {"highway": "service", "service": "parking_aisle"})]
    path = str(write_osm(tmp_path / "bay.osm", nodes, ways)); projector = Projector(profile.crs, (11.5, LAT))

    def street(y):
        ll = [_pt(200, y), _pt(400, y)]
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll]))
        return [[[float(x), float(-y)] for x, y in xy]]
    assert [(p["osm_way"], p.get("surface"), p.get("parking")) for p in _car_parks(path, projector, 1.0, [], streets=street(-150))] == [(10, "paving_stones", "street_side")]
    assert _car_parks(path, projector, 1.0, [], streets=street(-140)) == []
    (lot,) = _car_parks(path, projector, 1.0, [], joints={64})
    assert lot["osm_way"] == 12 and len(lot["aisles"]) == 1 and _car_parks(path, projector, 1.0, [], joints={99}) == []


def test_private_aisle_leads_from_a_road_onto_its_lot(tmp_path, profile):
    """Gesperrte Fahrgasse zwischen zwei Straßen über einen Parkplatz: Einfahrt nur von der Seite mit dem längeren Weg, sie endet mit einem neuen Knoten
    auf dem Platz; von ihr geht es auf den nächsten. Läuft ein Service-Weg der Karte neben dem Platz her, gibt es keine."""
    from osm2ets.geometry import Projector
    from osm2ets.pipeline import _car_parks, _closed_ways
    nodes = {1: _pt(0, 0), 2: _pt(0, 30), 3: _pt(0, 150), 4: _pt(-10, 40), 5: _pt(10, 40), 6: _pt(10, 140), 7: _pt(-10, 140),
             8: _pt(60, 30), 14: _pt(25, 20), 15: _pt(65, 20), 16: _pt(65, 40), 17: _pt(25, 40), 20: _pt(-13, 40), 21: _pt(-13, 140)}
    ways = [(1, [1, 2, 3], {"highway": "service", "service": "parking_aisle", "access": "private"}), (2, [4, 5, 6, 7, 4], {"amenity": "parking"}),
            (3, [2, 8], {"highway": "service", "service": "parking_aisle", "access": "private"}), (4, [14, 15, 16, 17, 14], {"amenity": "parking"})]
    path = str(write_osm(tmp_path / "private.osm", nodes, ways))

    def got(**kw):
        found, off, on_lots, spots = _closed_ways(path, frozenset({"service"}), frozenset({"private"}), frozenset({"parking_aisle"}), set(), **kw)
        return ({w.id: w for w in reversed(found) if w.tags.get("service") == "parking_entry"}, on_lots, spots) if "crossings" not in kw else \
            [(w.id, w.tags["service"], w.nodes[0]) for w in found if w.tags.get("service") in ("parking_entry", "parking_kerb")]
    entries, on_lots, spots = got(streets={1, 3})
    assert set(entries) == {1, 3} and not on_lots and list(entries[1].nodes[:2]) == [1, 2] and entries[1].nodes[-1] in spots and entries[3].nodes[0] == 2
    assert abs((spots[entries[1].nodes[-1]][1] - LAT) / (_pt(0, 50)[1] - LAT) - 1) < 0.02      # 10 m auf dem Platz
    assert got() == ({}, {1, 3}, {}) and got(streets={99})[0] == {}
    assert got(streets={1, 3}, service=[[20, 21]])[0] == {}
    # am anderen Ende liegt 13 m daneben eine Kreuzung: dort nur bis an den Bordstein, ohne sie eine zweite Einfahrt
    assert got(streets={1, 3}, crossings={21})[:2] == [(1, "parking_entry", 1), (1, "parking_kerb", 3)]
    assert got(streets={1, 3}, crossings={8})[:2] == [(1, "parking_entry", 1), (1, "parking_entry", 3)]
    # beide Plätze sind auch ohne Einfahrt Teil der Karte: der zweite über die Gasse des ersten
    projector = Projector(profile.crs, (11.5, LAT))
    assert [p["osm_way"] for p in _car_parks(path, projector, 1.0, [], joints={3})] == [2, 4]


def test_big_company_in_sight_reached_over_a_longer_way(tmp_path, profile):
    """Eine benannte Firma mit großem Gebäude neben der Strecke darf weiter weg sein (Weg) als andere; ohne Namen oder mit kleinem Gebäude nicht."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(0, -1400), 32: _pt(150, -1400), 33: _pt(150, -400),
             40: _pt(160, -400), 41: _pt(360, -400), 42: _pt(360, -200), 43: _pt(160, -200),
             44: _pt(200, -300), 45: _pt(300, -300), 46: _pt(300, -250), 47: _pt(200, -250)}
    kinds = profile.industry["company_far_kinds"]

    def reach(name, building, **conf):
        ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}), (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
                (3, [21, 31, 32, 33], {"highway": "unclassified"}), (4, [40, 41, 42, 43, 40], {"landuse": "industrial"}), (5, [44, 45, 46, 47, 44], building)]
        profile.industry.update({"company_max_m": 1000.0, "company_far_m": 3000.0, "company_far_m2": 4000.0, "company_far_near_m": 300.0, "company_far_kinds": kinds} | conf)
        return [round(c["reach_m"], -2) for c in build(str(write_osm(tmp_path / f"{name}.osm", nodes, ways)), profile, "L1")["companies"]]
    named = {"building": "industrial", "name": "Gießerei Huber"}
    assert reach("a", named) == [2400]
    assert reach("b", {"building": "industrial"}) == [] and reach("c", named, company_far_m2=6000.0) == []
    assert reach("d", named, company_far_near_m=100.0) == [] and reach("e", named, company_far_m=0.0) == []
    # nur Firmen, für die es ein Depot mit eigenem Haus gibt (Profil: company_far_kinds)
    assert reach("f", named | {"name": "Logistik Huber"}) == [] and reach("g", named | {"name": "Logistik Huber"}, company_far_kinds={}) == [2400]
    assert reach("h", {"building": "retail", "name": "Huber", "shop": "furniture"}) == [2400] and reach("i", {"building": "retail", "name": "Huber", "shop": "doityourself"}) == []


def test_company_kinds():
    """Art einer Firma nach OSM-Schlüssel oder Namen an der Fläche oder einem Gebäude; ein Laden darin zählt nicht."""
    from osm2ets.config import ConfigError, load_profile
    from osm2ets.industry import CompanyArea, Target, _big
    kinds = load_profile("de").industry["company_far_kinds"]

    def big(source="building", m2=5000.0, tags=None, **name):
        return _big(CompanyArea(Target("w1", "company", []), "industrial", [], names=list(name.values()), named=[{**name, "source": source, "tags": tags or {}}],
                                buildings=[(0, 0, m2, "industrial")]), 4000.0, kinds)
    assert big(name="Trompetter Guss") and big(operator="Eisenwerk Martinlamitz") and big(name="Huber", tags={"industrial": "foundry;machine_shop"})
    assert big(name="Möbel Huber", tags={"shop": "furniture"}) and not big("poi", name="Möbel Huber", tags={"shop": "furniture"})
    assert not big(name="Guss Huber", m2=900.0) and not big(name="Gussenstadt Logistik") and not big(name="Basell Bayreuth Chemie GmbH")
    from osm2ets.config import _company_kinds
    with pytest.raises(ConfigError):
        _company_kinds({"name": "("}, "industry.company_far_kinds")


def test_company_reached_over_the_aisle_around_it(tmp_path, profile):
    """Um einen Markt führt nur eine Fahrgasse (service=parking_aisle, Einbahn), an ihr hängt seine Rampe: Sie wird zur Straße hinein, die Gasse auf dem
    Parkplatz nicht. Zwischen ihr und der Straße liegt eine weitere kurze Gasse."""
    from osm2ets.industry import aisle_rests, read_company_areas
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(60, -150), 32: _pt(400, -150),
             40: _pt(160, -300), 41: _pt(360, -300), 42: _pt(360, -180), 43: _pt(160, -180), 44: _pt(200, -270), 45: _pt(300, -270), 46: _pt(300, -220), 47: _pt(200, -220),
             50: _pt(200, -150), 51: _pt(200, -175), 52: _pt(180, -200), 53: _pt(180, -285), 54: _pt(320, -285), 60: _pt(205, -152), 61: _pt(350, -152), 62: _pt(350, -178), 63: _pt(205, -178),
             64: _pt(340, -175)}
    aisle = {"highway": "service", "service": "parking_aisle", "oneway": "yes"}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}), (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 50, 32], {"highway": "unclassified"}), (4, [40, 41, 42, 43, 40], {"landuse": "retail"}),
            (5, [44, 45, 46, 47, 44], {"building": "retail", "name": "Möbel Huber", "shop": "furniture"}),
            (6, [50, 51], aisle), (7, [51, 52, 53, 54], aisle), (8, [51, 64], aisle), (9, [60, 61, 62, 63, 60], {"amenity": "parking"})]
    path = str(write_osm(tmp_path / "ring.osm", nodes, ways)); classes = frozenset({"unclassified", "service"})
    assert [(w.id, w.tags) for w, _ in aisle_rests(path, classes)] == [(6, {"highway": "service"}), (7, {"highway": "service"})]
    (ca,) = read_company_areas(path, classes, aisle_m2=4000.0)
    assert ca.gated and ca.entrances == [7] and [w.id for w in ca.aisles] == [6]
    assert not any(c.gated or c.aisles for m2 in (None, 6000.0) for c in read_company_areas(path, classes, aisle_m2=m2))
    model = build(path, profile, "L1")
    (c,) = model["companies"]
    assert c["gated"] and c["entrances"] == [7]
    runs = [(w, run["role"], run["oneway"]) for r in model["roads"] for run in r["runs"] for w in run["osm_ways"] or [] if w in (6, 7, 8)]
    assert {w for w, _, _ in runs} == {6, 7} and all(role == "connector" and not one for _, role, one in runs)


def test_parking_entry_starts_behind_a_works_road():
    """Führt eine Werkszufahrt über dieselbe Einfahrt wie eine Parkplatzeinfahrt, beginnt diese erst hinter ihr."""
    from osm2ets.osmread import Way
    from osm2ets.pipeline import _entry_rest
    way = Way(id=1, nodes=[1, 2, 3, 4], tags={"highway": "service", "parking_entry": "yes"})

    def rest(*pairs, w=way):
        return _entry_rest(w, {frozenset(p) for p in pairs})
    assert rest((9, 1), (3, 4)) is way and rest((2, 1), (2, 3)).nodes == [3, 4] and rest((1, 2), (2, 3), (3, 4)) is None
    other = Way(id=2, nodes=[1, 2], tags={"highway": "service"})
    assert rest((1, 2), w=other) is other


def test_transport_company_tag_and_own_area(tmp_path, profile):
    """company=transport: als Punkt in einer Gewerbefläche färbt er deren Tags; als eigene geschlossene Fläche
    (ohne landuse, ohne Gebäude) wird er selbst Firmenfläche (landuse "transport")."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(200, -150), 32: _pt(400, -150),
             40: _pt(160, -260), 41: _pt(260, -260), 42: _pt(260, -160), 43: _pt(160, -160),
             44: _pt(190, -240), 45: _pt(230, -240), 46: _pt(230, -200), 47: _pt(190, -200),
             48: (*_pt(240, -180), {"office": "company", "company": "transport", "name": "Spedition Meier"}),
             60: _pt(300, -280), 61: _pt(420, -280), 62: _pt(420, -160), 63: _pt(300, -160), 70: _pt(200, -100)}
    # Knoten 31 an der Gewerbefläche ist Kreuzung (Stichweg nach Norden): Zufahrten enden an Netzknoten
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31], {"highway": "unclassified"}),
            (7, [31, 32], {"highway": "unclassified"}),
            (8, [31, 70], {"highway": "residential"}),
            (4, [40, 41, 42, 43, 40], {"landuse": "commercial"}),
            (5, [44, 45, 46, 47, 44], {"building": "warehouse"}),
            (6, [60, 61, 62, 63, 60], {"company": "transport", "office": "company", "name": "Logistik Schmidt"})]
    model = build(str(write_osm(tmp_path / "tr.osm", nodes, ways)), profile, "L1")
    cos = {c["osm_way"]: c for c in model["companies"]}
    assert set(cos) == {4, 6}
    assert cos[4]["tags"]["company"] == "transport" and "Spedition Meier" in cos[4]["names"]
    assert cos[6]["landuse"] == "transport" and cos[6]["tags"]["company"] == "transport"
    assert cos[6]["buildings"] == [] and cos[6]["names"] == ["Logistik Schmidt"]


def test_company_area_with_road_in_reached_over_it(tmp_path, profile):
    """Führt eine Straße in die Firmenfläche (hier eine gesperrte Werkszufahrt), wird die Firma über sie angebunden:
    sie kommt ohne Sperre ins Netz (gated, entrances); ohne Straße hinein bleibt die Fläche wie bisher."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-200, 0), 3: _pt(3000, 0), 21: _pt(0, -150), 31: _pt(60, -150), 32: _pt(150, -150),
             40: _pt(160, -260), 41: _pt(360, -260), 42: _pt(360, -160), 43: _pt(160, -160),
             44: _pt(280, -240), 45: _pt(340, -240), 46: _pt(340, -200), 47: _pt(280, -200), 50: _pt(250, -210)}
    ways = [(1, [1, 2, 3], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 21], {"highway": "motorway_link", "oneway": "no"}),
            (3, [21, 31, 32], {"highway": "unclassified"}),
            (4, [40, 41, 42, 43, 40], {"landuse": "industrial"}),
            (5, [44, 45, 46, 47, 44], {"building": "industrial"})]
    model = build(str(write_osm(tmp_path / "g0.osm", nodes, ways)), profile, "L1")
    c = {c["osm_way"]: c for c in model["companies"]}[4]
    assert c["gated"] is False and c["entrances"] == []
    ways.append((9, [32, 50], {"highway": "service", "access": "private"}))
    model = build(str(write_osm(tmp_path / "g1.osm", nodes, ways)), profile, "L1")
    c = {c["osm_way"]: c for c in model["companies"]}[4]
    assert c["gated"] is True and c["entrances"] == [9]
    gate = [run for r in model["roads"] for run in r["runs"] if 9 in (run["osm_ways"] or [])]
    assert gate and all(run["role"] == "connector" and run["access"] is None for run in gate)


def test_crossing_markings(tmp_path):
    from osm2ets.osmread import read_stations
    osm = tmp_path / "m.osm"
    vals = {1: "zebra", 2: "dashes", 3: "no", 4: None}
    osm.write_text('<osm version="0.6">' + "".join(
        f'<node id="{i}" version="1" lat="50.0" lon="11.5"><tag k="highway" v="crossing"/>'
        + (f'<tag k="crossing:markings" v="{v}"/>' if v else "") + "</node>" for i, v in vals.items()) + "</osm>")
    assert [(s, k) for s, k, _ in read_stations(str(osm))] == [("n1", "zebra_crossing"), ("n2", "marked_crossing")]


def test_rest_area_with_parking_and_furniture(tmp_path, profile):
    """Rastplatz (highway=rest_area): seine Parkplätze mit hgv/capacity, Tische und Bänke auf ihm (samt ein paar Metern
    Rand) und die Art „toilets“ für das WC-Haus kommen ins Zwischenformat; Fremdes daneben und Rastplätze ohne
    Parkplatz nicht."""
    nodes = {1: _pt(-3000, 0), 2: _pt(-300, 0), 3: _pt(300, 0), 4: _pt(3000, 0), 5: _pt(-200, 40), 6: _pt(200, 40),
             10: _pt(-250, 15), 11: _pt(250, 15), 12: _pt(250, 120), 13: _pt(-250, 120),
             20: _pt(-60, 45), 21: _pt(0, 45), 22: _pt(0, 70), 23: _pt(-60, 70),
             24: _pt(40, 45), 25: _pt(70, 45), 26: _pt(70, 52), 27: _pt(40, 52),
             28: _pt(400, 45), 29: _pt(430, 45), 30: _pt(430, 60), 31: _pt(400, 60),
             40: _pt(100, 60), 41: _pt(110, 60), 42: _pt(110, 69), 43: _pt(100, 69),
             60: _pt(900, 300), 61: _pt(950, 300), 62: _pt(950, 340), 63: _pt(900, 340)}
    nodes |= {50: (*_pt(80, 80), {"leisure": "picnic_table"}), 51: (*_pt(90, 122), {"amenity": "bench"}),
              52: (*_pt(90, 160), {"amenity": "bench"}), 53: (*_pt(95, 80), {"amenity": "waste_basket"})}
    ways = [(1, [1, 2, 3, 4], {"highway": "motorway", "oneway": "no", "ref": "A 9"}),
            (2, [2, 5], {"highway": "motorway_link", "oneway": "yes"}),
            (3, [5, 6], {"highway": "service", "oneway": "yes"}),
            (4, [6, 3], {"highway": "motorway_link", "oneway": "yes"}),
            (10, [10, 11, 12, 13, 10], {"highway": "rest_area", "name": "Rotmaintal"}),
            (11, [20, 21, 22, 23, 20], {"amenity": "parking", "hgv": "designated", "capacity:hgv": "8"}),
            (12, [24, 25, 26, 27, 24], {"amenity": "parking", "access": "yes"}),
            (13, [28, 29, 30, 31, 28], {"amenity": "parking"}),
            (14, [40, 41, 42, 43, 40], {"building": "yes", "amenity": "toilets"}),
            (15, [60, 61, 62, 63, 60], {"highway": "rest_area"})]
    model = build(str(write_osm(tmp_path / "ra.osm", nodes, ways)), profile, "L1")
    (r,) = model["rest_areas"]
    assert r["osm_way"] == 10 and r["name"] == "Rotmaintal" and len(r["points"]) == 5
    assert [p["osm_way"] for p in r["parking"]] == [11, 12]
    assert r["parking"][0]["hgv"] == "designated" and r["parking"][0]["capacity_hgv"] == "8" and "hgv" not in r["parking"][1]
    assert [(f["osm_node"], f["kind"]) for f in r["furniture"]] == [(50, "picnic_table"), (51, "bench")]
    from osm2ets.buildings import kind_of
    assert kind_of({"building": "yes", "amenity": "toilets"}, None, 90) == "toilets"
    assert kind_of({"building": "toilets"}, "residential", 12) == "shed"


def test_steep_trim_drops_rest_with_free_end():
    """Feldweg am Fuß eines hohen Damms: Bleibt nach dem Weglassen nur ein kurzer Rest bis zu einem freien Wegende, entfällt er
    auch; hängt dort eine andere Straße, bleibt er."""
    from types import SimpleNamespace as NS

    import numpy as np

    from osm2ets.extras import trim_steep_visible
    from osm2ets.geometry import NO_NODE, Dense, Piece

    def piece(cid, highway, role, pts, first, last, z):
        xy = np.array(pts, float)
        ids = np.full(len(xy), NO_NODE, np.int64)
        ids[0], ids[-1] = first, last
        d = Dense(xy=xy, s=np.r_[0.0, np.cumsum(np.hypot(*np.diff(xy, axis=0).T))], seg_part=np.zeros(len(xy) - 1, np.int64),
                  node_ids=ids, z=np.full(len(xy), float(z)))
        d.set_scale(1.0)
        part = NS(edge=NS(role=role, highway=highway, way=NS(tags={})))
        p = Piece(chain=NS(id=cid, parts=[part]), index=0, lonlat=np.zeros((2, 2)), node_ids=ids, seg_part=d.seg_part)
        p.xy, p.dense = xy, d
        return p

    motorway = [(x, 0) for x in range(0, 401, 10)]
    track = [(x, -20) for x in range(100, 301, 10)] + [(310, -50), (315, -62)]
    for joined in (False, True):
        pieces = [piece(1, "motorway", "road", motorway, 1, 2, 10), piece(2, "track", "visible", track, 3, 4, 0)]
        if joined:
            pieces.append(piece(3, "track", "visible", [(315, -62), (320, -160)], 4, 5, 0))
        st = trim_steep_visible(pieces, 60, 1.0)
        rest = [p for p in pieces if p.chain.id == 2]
        assert st["pieces_split"] == 1
        assert len(rest) == (1 if joined else 0), [p.dense.xy.tolist() for p in rest]


def test_closed_way_between_two_ramps_is_used_once(tmp_path, profile):
    """Gesperrter Weg (vehicle=no, ohne access) von der Aus- zur Einfahrt: ein Stummel mit offenen Enden, nicht zusätzlich eine
    Verbindung der beiden Rampen auf derselben Linie (Bayreuth-Süd)."""
    nodes = {1: _pt(-1500, 0), 2: _pt(-300, 0), 3: _pt(300, 0), 4: _pt(1500, 0), 5: _pt(-60, -25), 6: _pt(60, -25),
             7: _pt(0, -120), 8: _pt(400, -120), 9: _pt(-400, -120)}
    ways = [(1, [1, 2, 3, 4], {"highway": "motorway", "oneway": "yes", "ref": "A 9"}),
            (2, [2, 5, 7], {"highway": "motorway_link", "oneway": "yes"}),
            (3, [7, 6, 3], {"highway": "motorway_link", "oneway": "yes"}),
            (4, [9, 7, 8], {"highway": "primary", "ref": "B 2"}),
            (5, [5, 6], {"highway": "service", "oneway": "yes", "vehicle": "no", "traffic_sign": "DE:250"})]
    model = build(str(write_osm(tmp_path / "s.osm", nodes, ways)), profile, "L1")
    closed = [r for r in model["roads"] if any(5 in run["osm_ways"] for run in r["runs"])]
    assert len(closed) == 1, [r["id"] for r in closed]
    assert abs(closed[0]["length_m"] - 120) < 3
    assert closed[0]["start"]["kind"] != "node" and closed[0]["end"]["kind"] != "node"


def test_steep_trim_keeps_the_way_to_a_junction_and_under_bridges():
    """Feldweg am Fuß eines 10 m hohen Damms, der nach 20 m an einem Knoten mit einem weiteren Weg endet: Er bleibt bis zum
    Knoten (sonst fehlte dort die Einmündung). Nach 60 m bleibt er nur, wo die Böschung höchstens 1 : 1 steil sein muss. Neben
    einer Brücke zählt der Höhenunterschied nicht."""
    from types import SimpleNamespace as NS

    import numpy as np

    from osm2ets.extras import trim_steep_visible
    from osm2ets.geometry import NO_NODE, Dense, Piece

    def piece(cid, highway, role, pts, first, last, z, tags=()):
        xy = np.array(pts, float)
        ids = np.full(len(xy), NO_NODE, np.int64)
        ids[0], ids[-1] = first, last
        d = Dense(xy=xy, s=np.r_[0.0, np.cumsum(np.hypot(*np.diff(xy, axis=0).T))], seg_part=np.zeros(len(xy) - 1, np.int64),
                  node_ids=ids, z=np.full(len(xy), float(z)))
        d.set_scale(1.0)
        p = Piece(chain=NS(id=cid, parts=[NS(edge=NS(role=role, highway=highway, way=NS(tags=dict(tags))))]), index=0,
                  lonlat=np.zeros((2, 2)), node_ids=ids, seg_part=d.seg_part)
        p.xy, p.dense = xy, d
        return p

    def cut(y, reach, joined=True, tags=()):
        """Länge, die vom Weg entfällt: an den Damm heran, dann ``reach`` m im Abstand y daneben her bis zum Knoten 4."""
        track = [(x, y - 60) for x in range(-100, 100, 10)] + [(100, y - 60 + k) for k in range(0, 60, 10)] + \
                [(100 + k, y) for k in range(0, reach + 1, 10)]
        pieces = [piece(1, "motorway", "road", [(x, 0) for x in range(-200, 401, 10)], 1, 2, 10, tags),
                  piece(2, "track", "visible", track, 3, 4, 0)]
        if joined:
            pieces.append(piece(3, "track", "visible", [(100 + reach, y), (100 + reach, y - 160)], 4, 5, 0))
        trim_steep_visible(pieces, 60, 1.0)
        return 260 + reach - sum(p.dense.s_game[-1] for p in pieces if p.chain.id == 2)

    assert cut(-14, 20) == 0 and cut(-14, 20, joined=False) == 40
    assert cut(-14, 60) == 80                                   # zu lang und zu steil
    assert cut(-22, 60) == 0 and cut(-22, 100) == 110           # flachere Böschung: bis 80 m
    assert cut(-14, 100) == 120 and cut(-14, 100, tags={"bridge": "yes"}) == 0


def test_driveway_between_street_and_service_road_is_part_of_the_net(profile):
    from array import array
    from osm2ets.extras import driveway_links, split_edges
    from osm2ets.network import ROLE_CONNECTOR, ROLE_VISIBLE, Network
    from osm2ets.osmread import Way
    w = lambda i, n, **t: Way(i, array("q", n), {"highway": "service", **t})  # noqa: E731
    loc = {1: _pt(-200, 0), 2: _pt(0, 0), 3: _pt(200, 0), 4: _pt(0, 30), 5: _pt(0, 200), 6: _pt(100, 0), 7: _pt(100, 40)}
    edges = Network([w(1, [1, 2, 6, 3], highway="tertiary"), w(2, [4, 5])], profile).edges
    for e in edges:
        e.role = ROLE_CONNECTOR
    drives = [w(3, [2, 4], service="driveway"), w(4, [6, 7], service="driveway")]
    got = driveway_links(drives, edges, loc, profile)
    assert [(e.way.id, e.role, e.way.tags.get("service")) for e in got] == [(3, ROLE_CONNECTOR, None)]
    assert driveway_links(drives, edges, loc, profile, max_m=20) == []
    edges[-1].role = ROLE_VISIBLE
    assert driveway_links(drives, edges, loc, profile)[0].role == ROLE_VISIBLE
    out = split_edges(edges + got, {2, 4}, got)
    assert sorted((e.u, e.v) for e in out if e.way.id == 1) == [(1, 2), (2, 3)]
    assert len({e.idx for e in out}) == len(out) == 4


def test_driveway_going_straight_on_at_the_corner_of_a_service_road(profile):
    """Der Service-Weg biegt an Knoten 2 rechtwinklig ab, die Zufahrt führt dort geradeaus weiter: Einmündung. Eine Zufahrt an gerader
    Strecke oder quer zur Ecke bleibt dem Writer."""
    from array import array
    from osm2ets.extras import corner_driveways, split_edges
    from osm2ets.network import ROLE_CONNECTOR, ROLE_VISIBLE, Network
    from osm2ets.osmread import Way
    w = lambda i, n, **t: Way(i, array("q", n), {"highway": "service", **t})  # noqa: E731
    loc = {1: _pt(-100, 0), 2: _pt(0, 0), 3: _pt(0, -100), 4: _pt(40, 5), 5: _pt(-50, 0), 6: _pt(-10, 40), 7: _pt(30, 35), 8: _pt(8, 1)}
    edges = Network([w(1, [1, 5, 2, 3])], profile).edges
    edges[0].role = ROLE_VISIBLE
    drives = [w(2, [2, 4], service="driveway"), w(3, [5, 6], service="driveway"), w(4, [2, 7], service="driveway"), w(5, [2, 8], service="driveway")]
    got = corner_driveways(drives, edges, loc, profile)
    assert [(e.way.id, e.role, e.way.tags.get("service")) for e in got] == [(2, ROLE_VISIBLE, None)]
    out = split_edges(edges + got, {2, 4}, got)
    assert sorted((e.u, e.v) for e in out) == [(1, 2), (2, 3), (2, 4)]
    edges[0].role = ROLE_CONNECTOR
    assert corner_driveways(drives[::-1], edges, loc, profile)[0].role == ROLE_CONNECTOR
    assert corner_driveways([w(6, [4, 2], service="driveway")], edges, loc, profile)[0].way.id == 6


def test_far_driveways_only_long_ones_at_a_road_of_the_map(tmp_path, monkeypatch):
    """Bis visible_driveway_m zählt jede Zufahrt, bis visible_driveway_far_m nur eine lange an einer Straße der Karte, auch an einem Sichtstück."""
    import numpy as np
    from osm2ets import pipeline
    from osm2ets.osmread import Way

    class Flat:
        def forward(self, lon, lat):
            return np.column_stack([lon, lat])

    def road(role, *pts):
        return {"points": [[x, 0, z] for x, z in pts], "runs": [{"role": role, "highway": "tertiary", "osm_ways": [1]}]}
    at = {1: (100, 0), 2: (100, 20), 3: (200, 100), 4: (200, 150), 5: (200, 60), 6: (230, 100), 7: (230, 150), 8: (200, 400), 9: (200, 460)}
    ways = [Way(id=i, nodes=n, tags={"highway": "service", "service": "driveway"}) for i, n in
            ((10, [1, 2]), (11, [3, 4]), (12, [3, 5]), (13, [6, 7]), (14, [8, 9]))]
    ways.append(Way(id=15, nodes=[3, 6], tags={"highway": "service", "service": "driveway"}))
    monkeypatch.setattr(pipeline, "read_ways", lambda *a: ways)
    monkeypatch.setattr(pipeline, "read_node_locations", lambda *a: at)
    roads = [road("core", (0, -100), (0, 200)), road("visible", (200, -100), (200, -400))]
    ids = lambda far: [w["osm_way"] for w in pipeline._driveways("", Flat(), 1.0, roads, 150.0, far)]
    assert [w.get("far", False) for w in pipeline._driveways("", Flat(), 1.0, roads, 150.0, 300.0)] == [False, True, True]
    assert ids(0.0) == [10] and ids(300.0) == [10, 11, 12]      # 13 hängt an nichts, 14 ist zu weit weg, 15 zu kurz
