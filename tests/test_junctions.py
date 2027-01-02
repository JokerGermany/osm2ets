# SPDX-License-Identifier: GPL-3.0-or-later
"""Kreuzungen: Arme auf ihren Straßen, geschlossene Fläche, stetige Höhen, nur erlaubte Wege, keine Spur ohne Anschluss.

Nach den Tests von mattpadge (https://github.com/ffcro3),
https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a
"""
import json
import math
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest
import shapely

from osm2ets import walks
from osm2ets.junction_lanes import Traffic, curve
from osm2ets.junctions import turn_rules
from osm2ets.network import connect_streets
from osm2ets.pipeline import FORMAT_NAME, FORMAT_VERSION
from osm2ets.road_types import TYPES, table
from osm2ets.spans import clear_of, plan
from osm2ets.street import Street

EXAMPLE = Path(__file__).parents[1] / "writer/Osm2Ets.Writer.Tests/kreuzungen.json"
SPANS = EXAMPLE.with_name("bruecken.json")


def street(way, points, refs, kind="narrow", oneway=False, height=lambda p: 0.0 * p[:, 0]):
    """Gebaute Straße entlang gerader Strecken zwischen den Punkten (OSM-Knoten ``refs``), alle 5 m ein Punkt."""
    p = np.array(points, float)
    s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(p, axis=0).T))])
    at = np.unique(np.concatenate([s, np.arange(0, s[-1], 5.0)]))
    at = at[np.append(True, np.diff(at) > 0.5)]
    q = np.column_stack([np.interp(at, s, p[:, k]) for k in (0, 1)])
    t = TYPES[kind]
    road = {"chain": way, "osm": [way], "highway": "service", "ref": None, "type": kind, "lanes": max(1, len(t.lanes)), "oneway": oneway,
            "half": t.half, "rim": t.rim, "ways": [], "bridges": [], "points": p, "on": s}
    return Street(road, np.column_stack([q[:, 0], height(q), q[:, 1]]), list(zip(refs, s)), [[0.0, float(s[-1]), kind]])


def ahead(angle, size=150.0):
    return size * math.sin(math.radians(angle)), -size * math.cos(math.radians(angle))


def star(angles, kinds=None, size=150.0, **kw):
    """Straßen von Knoten 0 aus in diese Richtungen (Grad im Uhrzeigersinn von Norden), Nummern ab 1."""
    return [street(i, [(0, 0), ahead(a, size)], [0, i], (kinds or {}).get(i, "narrow"), **kw) for i, a in enumerate(angles, 1)]


def mesh(j, name):
    m = j["meshes"][name]
    return np.array(m["vertices"]).reshape(-1, m["stride"]), np.array(m["triangles"]).reshape(-1, 3)


def surface(j):
    """Fahrbahn einer Kreuzung (Lage ab ihrer Mitte)."""
    tris = [v[t][:, :, [0, 2]] for v, t in (mesh(j, n) for n in ("asphalt", "gravel", "earth") if n in j["meshes"])]
    return shapely.union_all([shapely.Polygon(q).buffer(1e-4) for t in tris for q in t])


def paths(j):
    """Je Weg: (Knoten hinein, Knoten hinaus, Punkte)."""
    c = j["curves"]
    res = []
    for i, lanes in enumerate(j["lanes"]):
        for first in lanes["in"]:
            stack = [[first]]
            while stack:
                way = stack.pop()
                if not c[way[-1]]["next"]:
                    o = next(k for k, l in enumerate(j["lanes"]) if way[-1] in l["out"])
                    res.append((i, o, np.vstack([curve(*(np.array(c[k][q]) for q in ("p0", "d0", "p1", "d1")))[0] for k in way])))
                stack += [way + [n] for n in c[way[-1]]["next"]]
    return res


def check(roads, junctions):
    """Was für jede Kreuzung gilt."""
    for number, j in enumerate(junctions):
        u, centre = surface(j), np.array(j["centre"])
        assert u.geom_type == "Polygon" and u.is_valid
        v, t = mesh(j, "verge")
        for name in j["meshes"]:                                        # jedes Dreieck hat eine Fläche und liegt etwa waagrecht
            q, k = mesh(j, name)
            n = np.cross(q[k[:, 1], :3] - q[k[:, 0], :3], q[k[:, 2], :3] - q[k[:, 0], :3])
            assert k.max() < len(q) and np.isfinite(q).all() and (name == "kerb" or (np.abs(n[:, 1]) >= 0.5 * np.linalg.norm(n, axis=1) - 1e-3).all())
        assert len(j["meshes"]["verge"]["nodes"]) == len(t) and set(j["meshes"]["verge"]["nodes"]) <= set(range(len(j["nodes"])))
        origin = j["nodes"][j["origin"]]
        assert origin["direct"] or roads[origin["road"]]["end"] and roads[origin["road"]]["end"].get("junction") == number
        for k, n in enumerate(j["nodes"]):
            p = np.array(n["position"])
            assert u.boundary.distance(shapely.Point(p[[0, 2]])) < 0.03 and math.isclose(np.linalg.norm(n["direction"]), 1, abs_tol=1e-4)
            if n["road"] is not None:                                   # die Straße beginnt oder endet genau dort, in derselben Richtung
                r = roads[n["road"]]
                end = "start" if (r["start"] or {}).get("junction") == number and r["start"]["node"] == k else "end"
                assert (r[end]["junction"], r[end]["node"]) == (number, k)
                x, d = np.array(r["line"][0 if end == "start" else -1]) - centre, np.array(r[end]["direction"]) * (-1 if end == "start" else 1)
                right = np.array([-d[2], d[0]]) / math.hypot(d[0], d[2])
                side = (x - p)[[0, 2]] @ right
                assert np.hypot(*((x - p)[[0, 2]] - right * side)) < 0.01 and abs(abs(side) - abs(TYPES[r["type"]].centre)) < 0.01
                assert abs(x[1] - p[1]) < 0.01 and np.dot(d, n["direction"]) > 0.9999
            assert len(n["terrain"]) != 1                               # Geländekante: außen neben der Fahrbahn, bis zum nächsten Knoten
            edge = shapely.points(np.array(n["terrain"]).reshape(-1, 3)[:, [0, 2]])
            assert (shapely.distance(u, edge) < (1.45 if "walk" not in j["meshes"] else 4.45)).all() and not shapely.contains(u.buffer(-0.05), edge).any()
        c = j["curves"]
        for lanes in j["lanes"]:
            assert all(c[k]["next"] for k in lanes["in"]) and all(c[k]["previous"] for k in lanes["out"])
        for i, q in enumerate(c):
            assert len(q["next"]) <= 4 and len(q["previous"]) <= 4
            for k in q["next"]:                                         # Kurven gehen ohne Knick ineinander über
                assert i in c[k]["previous"] and math.dist(q["p1"], c[k]["p0"]) < 0.01 and np.dot(q["d1"], c[k]["d0"]) > 0.999
        for _, _, way in paths(j):
            assert shapely.distance(u, shapely.points(way[:, [0, 2]])).max() < 0.1


def links(j):
    return {(a, b) for a, b, _ in paths(j)}


@pytest.mark.parametrize("angles", [(0, 90, 180, 270), (0, 100, 180), (10, 60, 200), (0, 25, 180), (0, 72, 144, 216, 288),
                                    (0, 50, 110, 180, 230, 300), (30, 150, 270)])
def test_any_angle(angles):
    roads, (j,) = connect_streets(star(angles), {})
    check(roads, [j])
    n = len(angles)
    assert len(j["nodes"]) == n and len(roads) == n
    if n < 6:
        assert links(j) == {(i, o) for i in range(n) for o in range(n) if i != o}
    else:                                                               # mehr als vier Nachfolger hat keine Kurve
        assert all(2 <= sum(i == k for i, _ in links(j)) <= 4 for k in range(n)) and {o for _, o in links(j)} == set(range(n))


def test_more_than_six_arms():
    roads, (j,) = connect_streets(star(range(0, 360, 45), {1: "country", 5: "country"}), {})
    check(roads, [j])
    assert len(j["nodes"]) == 6 and len(roads) == 8
    assert sum(roads[n["road"]]["type"] == "country" for n in j["nodes"]) == 2          # die wichtige Straße behält ihren Verkehr
    assert sum(r["start"] is None and "junction" not in r["end"] or r["end"] is None and "junction" not in r["start"] for r in roads) == 2


def test_one_way_and_restriction():
    roads = star((0, 90, 180, 270))
    roads[1] = street(2, [(0, 0), ahead(90)], [0, 2], "one_lane", True)
    roads[3] = street(4, [ahead(270), (0, 0)], [4, 0], "one_lane", True)
    ways = [{"id": k, "refs": refs, "oneway": one} for k, refs, one in ((1, [0, 1], False), (2, [0, 2], True), (3, [0, 3], False), (4, [4, 0], True))]
    banned = {"tags": {"type": "restriction", "restriction": "no_right_turn"},
              "members": [{"type": "way", "ref": 3, "role": "from"}, {"type": "node", "ref": 0, "role": "via"}, {"type": "way", "ref": 2, "role": "to"}]}
    roads, (j,) = connect_streets(roads, turn_rules(ways, [banned]))
    check(roads, [j])
    way = [roads[n["road"]]["osm"][0] for n in j["nodes"]]
    # nichts in 4 hinein, nichts aus 2 heraus, 3 → 2 verboten
    assert {(way[a], way[b]) for a, b in links(j)} == {(1, 2), (1, 3), (3, 1), (4, 1), (4, 2), (4, 3)}


def test_one_ways_that_meet_head_on():
    """Lücke in OSM: Aus 3 darf niemand heraus. Statt stehen zu bleiben, fährt der Verkehr auf die Hauptstraße, über die Fahrbahn."""
    roads, (j,) = connect_streets([street(1, [(0, -100), (0, 0), (0, 100)], [1, 0, 2], "country"), street(2, [(-80, 0), (0, 0), (9, 0)], [5, 0, 3], oneway=True),
                                   street(3, [(90, 10), (9, 0)], [4, 3], oneway=True)], {})
    check(roads, [j])
    way = [roads[n["road"]]["osm"][0] for n in j["nodes"]]
    assert sorted(way) == [1, 1, 2, 3] and {way[b] for a, b in links(j) if way[a] == 3} == {1}


def test_dual_carriageway_becomes_one_junction():
    roads = [street(1, [(-200, 6), (0, 6), (200, 6)], [10, 1, 12], "two_lanes", True), street(2, [(200, -6), (0, -6), (-200, -6)], [13, 4, 15], "two_lanes", True),
             street(3, [(0, 150), (0, 6), (0, -6), (0, -150)], [16, 1, 4, 17])]
    roads, (j,) = connect_streets(roads, {})
    check(roads, [j])
    assert j["osm"] == [1, 4] and len(j["nodes"]) == 6
    # 2,5 m zwischen den Fahrbahnen: Die Bankette treffen sich, für Gelände bleibt nichts
    assert sorted(len(n["terrain"]) > 0 for n in j["nodes"]) == [False, False, True, True, True, True]


def test_road_left_between_junctions():
    def side(gap):
        x = 150 + gap
        return connect_streets(star((0, 180), {1: "country", 2: "country"}) + [street(3, [(0, 0), (x, 0)], [0, 3]), street(4, [(x, -120), (x, 0), (x, 120)], [5, 3, 6])], {})
    roads, js = side(0)
    check(roads, js)
    between, = [r for r in roads if r["osm"] == [3]]
    assert len(js) == 2 and math.dist(between["line"][0], between["line"][-1]) >= 5 and between["start"] and between["end"]
    roads, js = side(-131)                                              # zu nah für eine Straße: Die Prefabs grenzen aneinander
    check(roads, js)
    assert len(js) == 2 and not [r for r in roads if r["osm"] == [3]]
    a, b = ([(k, n["direct"]) for k, n in enumerate(j["nodes"]) if n["direct"]] for j in js)
    assert a == [(b[0][1][1], [1, b[0][0]])] and b == [(a[0][1][1], [0, a[0][0]])]
    assert not (js[0]["origin"] == a[0][0] and js[1]["origin"] == b[0][0])              # zwei Ursprünge dürfen sich nicht treffen


def test_roundabout_keeps_its_island():
    ring = [(9 * math.sin(k * math.pi / 8), -9 * math.cos(k * math.pi / 8)) for k in range(17)][::-1]
    s = street(1, ring, [1, *range(100, 115), 1], "one_lane", True)
    ring = Street(s.road, np.vstack([s.p[:-1], s.p[:1]]), [(1, 0.0), (2, s.total / 2)], s.types, closed=True)
    at = {n: ring.at(ring.refs[n][0])[0][0, [0, 2]] for n in (1, 2)}
    roads, (j,) = connect_streets([ring, *(street(k + 1, [at[k], at[k] * 15], [k, k + 2], "country") for k in (1, 2))], {})
    check(roads, [j])
    island, = surface(j).interiors
    assert 60 < shapely.Polygon(island).area < 150
    v, t = mesh(j, "verge")                                             # mit Gras gefüllt
    assert shapely.union_all([shapely.Polygon(q) for q in v[t][:, :, [0, 2]]]).contains(shapely.Point(-np.array(j["centre"])[[0, 2]]))
    way = [roads[n["road"]]["osm"][0] for n in j["nodes"]]
    assert {(way[a], way[b]) for a, b in links(j)} == {(2, 3), (3, 2)}


def test_heights_follow_the_roads():
    slope = {"height": lambda p: 100 + 0.06 * p[:, 0] - 0.03 * p[:, 1]}
    roads, (j,) = connect_streets(star((0, 80, 180, 260), {1: "country", 3: "country"}, **slope), {})
    check(roads, [j])
    for name in ("asphalt", "verge"):
        v, _ = mesh(j, name)
        want = 100 + 0.06 * (v[:, 0] + j["centre"][0]) - 0.03 * (v[:, 2] + j["centre"][2]) - j["centre"][1]
        assert np.abs(v[:, 1] - want).max() < 0.45                      # quer liegen die Straßen waagrecht, dazwischen gleicht die Fläche aus
    main = [n for n in j["nodes"] if roads[n["road"]]["type"] == "country"]
    assert all(abs(abs(n["direction"][1]) - 0.03) < 0.002 for n in main)


def test_change_of_surface_and_width():
    roads, (j,) = connect_streets([street(1, [(-100, 0), (0, 0)], [1, 0], "country"), street(2, [(0, 0), (100, 0)], [0, 2], "gravel")], {})
    check(roads, [j])
    assert {"asphalt", "gravel", "verge", "gravel_edge", "line"} <= set(j["meshes"]) and len(j["nodes"]) == 2


def test_unpaved_track_joins_the_road():
    """Ein Erdweg mündet wie jede Straße; zwischen zwei unbefestigten liegt der durchgehende oben."""
    for main, side in (("narrow", "earth"), ("narrow", "gravel"), ("earth", "gravel")):
        roads, (j,) = connect_streets([street(1, [(-100, 0), (0, 0), (100, 0)], [1, 0, 2], main), street(2, [(0, 0), (0, 100)], [0, 3], side)], {})
        assert len(j["nodes"]) == 3 and len(roads) == 3
        name = "asphalt" if main == "narrow" else main
        assert ("earth_verge" in j["meshes"]) == ("earth" in (main, side))
        if name == "asphalt":                  # er ragt mit ausgebrochener Kante in die Mündung, höher als die Erde; Schmutz zieht auf ihn
            v, t = mesh(j, "asphalt")
            z = v[:, 2] + j["centre"][2]
            assert 4 < z.max() < 5.2 and {"crumble", "tracks"} <= set(j["meshes"])
            v, _ = mesh(j, side)                # an der Kante dunkel, zur Mündung hin normal
            assert v[:, 5].min() == 59 and v[v[:, 2] + j["centre"][2] > 6, 5].min() == 128 and v[:, 5].max() == 128
            v, _ = mesh(j, "tracks")
            assert v[:, 2].min() + j["centre"][2] < 0 and v[:, 5].max() <= 200 and v[:3, 5].max() == 0
            assert (v[:, 1] > mesh(j, "crumble")[0][:, 1].min()).all()
        else:
            assert "tracks" not in j["meshes"]
        v, _ = mesh(j, side)
        assert name in j["meshes"] and v[:, 2].min() + j["centre"][2] > 2.3


@pytest.mark.parametrize("wide, lanes", [("one_two", 3), ("two_one", 3), ("two_two", 4)])
def test_road_gets_more_lanes(wide, lanes):
    """Zusätzliche Spuren entstehen außen, jede hat Anschluss, die Mitte bleibt."""
    roads, js = connect_streets([street(1, [(-120, 0), (0, 0)], [1, 0], "country"), street(2, [(0, 0), (120, 0)], [0, 2], wide)], {})
    assert {r["type"] for r in roads} == {"country"}                        # die mehrspurige besteht ganz aus Prefabs
    j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
    assert len(j["nodes"]) == 2
    for n in j["lanes"]:
        assert len(n["in"]) + len(n["out"]) in (2, lanes)
    for c in j["curves"]:
        assert c["next"] or c["previous"]
        assert np.array(c["d0"]) @ np.array(c["d1"]) > 0.5                 # niemand wendet
    v, t = mesh(j, "asphalt")
    x = v[:, [0, 2]] + np.array(j["centre"])[[0, 2]]
    end = x[x[:, 0] > x[:, 0].max() - 0.05][:, 1]
    assert np.allclose([-end.min(), end.max()], [TYPES[wide].left, TYPES[wide].right], atol=0.02)


def test_road_without_template_is_all_junction():
    """Drei Spuren in einer Richtung hat keine Vorlage: Die Kreuzungen an beiden Enden treffen sich, lange Abschnitte bekommen welche dazwischen."""
    for length, count in ((60, 2), (250, 4)):
        roads, js = connect_streets([street(1, [(-120, 0), (0, 0)], [1, 0], "country"), street(2, [(0, 0), (length, 0)], [0, 2], "one_3"),
                                     street(3, [(length, 0), (length + 120, 0)], [2, 3], "country")], {})
        assert len(js) == count and {r["type"] for r in roads} == {"country"}
        assert sum(n["direct"] is not None for j in js for n in j["nodes"]) == 2 * (count - 1)
        for j in js:
            for n, lanes in zip(j["nodes"], j["lanes"]):
                assert len(lanes["in"]) + len(lanes["out"]) == (4 if n["direct"] else 2)
    roads, js = connect_streets([street(1, [(-120, 0), (0, 0)], [1, 0], "country"), street(2, [(0, 0), (60, 0)], [0, 2], "one_3")], {})
    (j,) = js                                                                  # bis zum freien Ende, dort mit allen Spuren
    (n,), (m,) = [n for n in j["nodes"] if n.get("free")], [n for n in j["nodes"] if not n.get("free")]
    assert [r["type"] for r in roads] == ["country"] and abs(n["position"][0] + j["centre"][0] - 60) < 0.05 and m["road"] == 0 and n["road"] is n["direct"] is None
    assert [len(lanes["in"]) + len(lanes["out"]) for lanes in j["lanes"]] == [4 if n.get("free") else 2 for n in j["nodes"]]
    # besteht die ganze Straße aus Prefabs, liegt ein Ursprung am freien Ende
    roads, js = connect_streets([street(1, [(0, 0), (60, 0)], [0, 1], "one_3"), street(2, [(0, 60), (200, 60)], [2, 3], "two_3"),
                                 street(3, [(0, 120), (80, 120)], [4, 5], "oneway4", True)], {})
    assert not roads and sum(bool(n.get("free")) for j in js for n in j["nodes"]) == 6 and len(js) == 4
    for j in js:
        n = j["nodes"][j["origin"]]
        assert n.get("free") or js[n["direct"][0]]["origin"] != n["direct"][1]
        assert all(c["next"] or c["previous"] for c in j["curves"])


def test_edge_lines_run_on_where_lanes_end():
    """Landstraße (Linie 0,68 m neben dem Rand) und drei Spuren (0,2 m): Die Randlinien gehen ohne Versatz ineinander über."""
    for wide in ("one_two", "two_one", "two_two"):
        s = street(1, [(-120, 0), (0, 0), (120, 0)], [1, 0, 2], "country")
        main = Street(s.road, s.p, [(1, 0.0), (0, 120.0), (2, 240.0)], [[0.0, 120.0, wide], [120.0, 240.0, "country"]])
        _, js = connect_streets([main], {})
        j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
        v, _ = mesh(j, "line")
        x = v[:, [0, 2]] + np.array(j["centre"])[[0, 2]]
        for side in (-1, 1):
            q = x[(side * x[:, 1] > 3) & ((x[:, 0] > -12) | (side * x[:, 1] > 5))]                     # ohne die Linien zwischen den Spuren
            assert max(np.ptp(q[np.abs(q[:, 0] - at) < 0.05][:, 1]) for at in q[:, 0]) < 0.35          # zwei Linien nebeneinander wären ein Versatz
            at = np.sort(x[side * x[:, 1] > 3][:, 0])
            assert np.diff(at).max() < 1.6


def test_one_lane_becomes_two():
    """Rampe mit Seitenstreifen und zwei Spuren: Randlinien und Bild des Belags gehen ohne Versatz ineinander über, die Leitlinie beginnt erst dahinter."""
    for first in ("ramp", "one_lane"):
        s = street(1, [(-120, 0), (0, 0), (120, 0)], [1, 0, 2], first, True)
        main = Street(s.road, s.p, [(1, 0.0), (0, 120.0), (2, 240.0)], [[0.0, 120.0, first], [120.0, 240.0, "two_lanes"]])
        _, (j,) = connect_streets([main], {})
        c = np.array(j["centre"])[[0, 2]]
        v, _ = mesh(j, "line")
        x = v[:, [0, 2]] + c
        for side, near in ((-1, 2), (1, 2)):
            q = x[side * x[:, 1] > near]
            assert max(np.ptp(q[np.abs(q[:, 0] - at) < 0.05][:, 1]) for at in q[:, 0]) < 0.35
        assert x[np.abs(x[:, 1]) < 1][:, 0].min() > 15
        q = j["meshes"]["asphalt"]
        v = np.array(q["vertices"]).reshape(-1, q["stride"])
        x, u = v[:, [0, 2]] + c, v[:, 3] % 1
        at = np.abs(x[:, 0]) < 0.01
        left, right = (np.ptp(u[at & (np.abs(x[:, 1] - z) < 0.01)]) for z in (-2.25, 2.25))
        assert max(left, right) < 0.02


def test_middle_lane_leads_to_both_ramps():
    """Drei Spuren der Autobahn teilen sich auf zweimal zwei auf: In der gemeinsamen Spur liegt erst eine Linie, wenn sie sich teilt, und das Bild des Belags läuft durch."""
    trunk = street(1, [(-200, 0), (0, 0)], [1, 0], "motorway2x", True)
    left = street(2, [(0, 0), (260, 0)], [0, 2], "two_lanes", True)
    right = street(3, [(0, 4.5), (60, 7), (260, 40)], [0, 4, 3], "two_lanes", True)
    trunk.road["highway"], left.road["highway"], right.road["highway"] = "motorway", "motorway_link", "motorway_link"
    _, (j,) = connect_streets([trunk, left, right], {})
    c = np.array(j["centre"])[[0, 2]]
    v, t = mesh(j, "line")
    x = v[:, [0, 2]] + c
    white = shapely.union_all(shapely.polygons(x[t]))
    assert not ((x[:, 0] > -20) & (x[:, 0] < 40) & (x[:, 1] > 0.3) & (x[:, 1] < 4.2)).any()
    at = np.arange(0.0, 75.0, 0.25)                                            # die breite Strichlinie läuft am Knoten vorbei geradeaus weiter
    on = shapely.contains_xy(white, at, np.full(len(at), 4.5))
    assert 0.45 < on.mean() < 0.65 and max(np.diff(at[on])) < 4.2              # 4 m Strich, 3,5 m Lücke
    p = right.at(np.arange(2.0, 200.0, 0.25))[0]                               # die Leitlinie des rechten Asts beginnt, wo sie sich von ihr löst
    on = shapely.contains_xy(white, p[:, 0], p[:, 2]) & (p[:, 2] > 5.0)
    assert 5.3 < p[on][0, 2] < 6.8
    q = j["meshes"]["asphalt"]
    v = np.array(q["vertices"]).reshape(-1, q["stride"])
    x = v[:, [0, 2]] + c
    at = np.abs(x[:, 0]) < 0.01
    for z in (-4.5, 0.0, 4.5, 9.0):
        near = at & (np.abs(x[:, 1] - z) < 0.01)
        assert near.any() and np.ptp(v[near][:, 3:5] % 1, axis=0).max() < 0.02


def test_edge_lines_meet_behind_the_nose_of_a_fork():
    """An der Spitze zwischen zwei Ästen laufen ihre Randlinien weiter, bis sie sich treffen; keine läuft quer um die Spitze."""
    trunk = street(1, [(-200, 0), (0, 0)], [1, 0], "motorway2x", True)
    left = street(2, [(0, 0), (260, 0)], [0, 2], "two_lanes", True)
    right = street(3, [(0, 6.75), (60, 10), (260, 45)], [0, 4, 3], "ramp", True)
    trunk.road["highway"], left.road["highway"], right.road["highway"] = "motorway", "motorway_link", "motorway_link"
    _, (j,) = connect_streets([trunk, left, right], {})
    v, t = mesh(j, "line")
    x = v[:, [0, 2]] + np.array(j["centre"])[[0, 2]]
    size = np.ptp(x[t], axis=1)                                                # alle Linien laufen längs, nur der Rand einer Sperrfläche hat ein kurzes Ende
    assert (size[:, 1] < 0.95 + 0.35 * size[:, 0]).all()


def _hatched(j):
    """Flächen der Pfeile und Sperrstreifen [(Mitte x, z)] und ihre Größe (m²)."""
    v, t = mesh(j, "arrow")
    p = (v[:, [0, 2]] + np.array(j["centre"])[[0, 2]])[t]
    a, b = p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]
    return p.mean(axis=1), np.abs(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0]) / 2


def test_hatching_behind_a_left_turn_lane():
    """Hinter der Linksabbiegespur laufen beide Richtungen gerade weiter, dazwischen liegt eine Sperrfläche, über die niemand fährt."""
    def turning(lanes):
        s = street(1, [(-120, 0), (0, 0), (120, 0)], [1, 0, 2], "country")
        s.road["turns"] = [[0.0, 120.0, (lanes, None)]]
        main = Street(s.road, s.p, [(1, 0.0), (0, 120.0), (2, 240.0)], [[0.0, 120.0, "one_two"], [120.0, 240.0, "country"]])
        _, js = connect_streets([main, street(3, [(0, 0), (0, -90)], [0, 3], "country")], {})
        return max(js, key=lambda j: len(j["nodes"]))
    j = turning((frozenset({"left"}), frozenset({"through"})))
    at, area = _hatched(j)
    behind = at[:, 0] > 2
    assert area[behind].sum() > 12
    assert np.abs(at[behind, 1]).max() < 2.6 and at[behind, 1].min() < -1 and at[behind, 1].max() > 1 and at[behind, 0].max() < 50
    c = np.array(j["centre"])[[0, 2]]
    for q in j["curves"]:
        p = curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] + c
        assert shapely.distance(shapely.LineString(p), shapely.points(at[behind])).min() > 1.8
    both = frozenset({"left", "through"})                                   # führt auch die linke Spur geradeaus, fehlt der Platz
    at, _ = _hatched(turning((both, frozenset({"through"}))))
    assert at[:, 0].max() < 2


def _turn_lanes_back_to_back(*sides):
    """Straße von West nach Ost: erst Linksabbieger nach Osten, ab der Mitte nach Westen; ``sides``: Straßen, die sie dort kreuzen."""
    s = street(1, [(-150, 0), (0, 0), (150, 0)], [1, 0, 2], "country")
    s.road["turns"] = [[0.0, 150.0, ((frozenset({"left"}), frozenset({"through"})), None)], [150.0, 300.0, (None, (frozenset({"left"}), frozenset({"through"})))]] if sides else []
    _, js = connect_streets([Street(s.road, s.p, [(1, 0.0), (0, 150.0), (2, 300.0)], [[0.0, 150.0, "one_two"], [150.0, 300.0, "two_one"]]), *sides], {})
    j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
    c = np.array(j["centre"])[[0, 2]]
    return j, c, [curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] + c for q in j["curves"]]


def test_through_lanes_run_straight_where_left_turn_lanes_face_each_other():
    j, c, paths = _turn_lanes_back_to_back(street(2, [(0, 0), (0, -120)], [0, 3], "country"), street(3, [(0, 120), (0, 0)], [4, 0], "country"))
    v, _ = mesh(j, "asphalt")
    x = v[:, [0, 2]] + c
    assert x[:, 0].min() < -28 and x[:, 0].max() > 28
    for side in (x[x[:, 0] < -25], x[x[:, 0] > 25]):                           # gleich breit und in einer Flucht
        assert abs(side[:, 1].min() + 7.125) < 0.02 and abs(side[:, 1].max() - 7.125) < 0.02
    straight = [p for p in paths if np.ptp(p[:, 0]) > 15 and np.ptp(p[:, 1]) < 1]
    assert len(straight) > 1 and all(4.2 < abs(p[:, 1]).min() and abs(p[:, 1]).max() < 4.9 for p in straight if abs(p[:, 1]).min() > 2)
    assert not any((np.abs(p[:, 0]).min() < 4) & (np.abs(p[:, 1]) < 3).all() & (np.ptp(p[:, 0]) > 8) for p in paths)      # niemand fährt geradeaus über den Linksabbieger gegenüber


def test_centre_line_runs_through_where_left_turn_lanes_begin():
    """Von drei auf vier Spuren: Die Grenze zwischen den Richtungen wandert, springt aber nicht."""
    s = street(1, [(-150, 0), (0, 0), (150, 0)], [1, 0, 2], "country")
    _, js = connect_streets([Street(s.road, s.p, [(1, 0.0), (0, 150.0), (2, 300.0)], [[0.0, 150.0, "two_one_m0"], [150.0, 300.0, "two_two_m1"]])], {})
    j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
    v, tris = mesh(j, "line")
    g = shapely.union_all([shapely.Polygon(q).buffer(1e-3) for q in v[:, [0, 2]][tris] + np.array(j["centre"])[[0, 2]]])
    at = [[q.centroid.y for q in getattr(g.intersection(shapely.LineString([(x, -3.6), (x, 1.2)])), "geoms", [g.intersection(shapely.LineString([(x, -3.6), (x, 1.2)]))]) if not q.is_empty]
          for x in np.arange(-25, 20, 0.5)]
    assert all(len(y) == 1 for y in at) and np.abs(np.diff([y[0] for y in at])).max() < 0.2


def test_inner_lane_follows_the_arrows():
    """Zwischen zwei Knoten einer Kreuzung: Nach links geht es von der linken Spur, auch wenn die Querstraße erst schräg beginnt, und wer unter dem Pfeil
    geradeaus ankommt, bleibt unter ihm, auch wenn er hinter der Kreuzung links abbiegt."""
    left, on = (frozenset({k}) for k in ("left", "through"))

    def piece(road, s0, s1, *bearings):                                    # Richtungen am Anfang und danach, Grad links von Osten
        def out(s, t):
            g = math.radians(bearings[0] if s < 0 or t < 5 else bearings[-1])
            return np.zeros((1, 3)), np.array([[math.cos(g), 0.0, -math.sin(g)]]) * s
        return SimpleNamespace(street=road, s0=s0, s1=s1, length=s1 - s0, type=TYPES["one_two"], out=out)
    main, side = (SimpleNamespace(road={"turns": turns}) for turns in ([[0.0, 40.0, ((left, on), None)]], []))
    here, behind, across = piece(main, 0.0, 40.0, 0), piece(main, 40.0, 62.0, 0), piece(side, 0.0, 50.0, 5, 80)
    a, b = TYPES["one_two"].lanes
    assert Traffic._inner_lane(here, 1, [(across, 1)], 1) == a
    assert Traffic._inner_lane(here, 1, [(behind, 1)], 0) == b
    assert Traffic._inner_lane(here, 1, [(behind, 1), (across, 1)], 0, on) == b
    main.road["turns"].append([40.0, 62.0, ((left, frozenset({"right"})), None)])          # dort gilt schon die nächste Angabe
    assert Traffic._inner_lane(here, 1, [(behind, 1), (across, 1)], 1, left) == a and Traffic._inner_lane(here, 1, [(behind, 1), (across, 1)], 0) == b
    main.road["turns"].pop()
    assert Traffic._inner_lane(here, 1, [(behind, 1)], 0, left) == b       # kein Weg nach links: auf die Spur, die weiterführt


def test_arrows_belong_to_the_first_way_off():
    """Hinter der Kreuzung geht es noch einmal nach links: Dorthin fährt man erst geradeaus, die Linksabbiegespur gehört der ersten Straße."""
    left, on = (frozenset({k}) for k in ("left", "through"))
    main = street(1, [(-150, 0), (0, 0)], [1, 0], "one_two")
    main.road["turns"] = [[0.0, 150.0, ((left, on), None)]]
    _, js = connect_streets([main, street(2, [(0, 0), (22, 0), (150, 0)], [0, 5, 2], "country"), street(3, [(0, 0), (40, -60), (40, -150)], [0, 6, 3], "country"),
                             street(4, [(22, 0), (22, 120)], [5, 4], "narrow"), street(7, [(0, 0), (0, 120)], [0, 8], "narrow"), street(9, [(22, 0), (24, -18), (70, -18)], [5, 9, 10], "narrow")], {})
    j = max(js, key=lambda j: len(j["nodes"]))
    at = [(np.array(n["position"]) + j["centre"])[[0, 2]] for n in j["nodes"]]
    west, north, second = min(range(len(at)), key=lambda k: at[k][0]), min(range(len(at)), key=lambda k: at[k][1]), min(range(len(at)), key=lambda k: np.hypot(*(at[k] - [50, -18])))
    lane = {o: {bool(p[0, 2] + j["centre"][2] < 2) for i, k, p in paths(j) if (i, k) == (west, o)} for o in (north, second)}
    assert len({west, north, second}) == 3 and lane == {north: {True}, second: {False}}


def test_traffic_turns_round_on_a_loop():
    """Am Ende der Zufahrt liegt eine Schleife in einer Richtung: Der Verkehr fährt um sie herum, statt an ihr zu wenden."""
    loop = [(18 * math.sin(a), 22 + 18 * math.cos(a)) for a in np.linspace(0, 2 * math.pi, 40)]
    _, js = connect_streets([street(1, [(0, 160), (0, 40)], [1, 0], "narrow"), street(2, loop, [0, *range(10, 48), 0], "narrow", True)], {})
    (j,) = [j for j in js if len(j["nodes"]) == 1]
    p = np.vstack([curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] for q in j["curves"]]) + np.array(j["centre"])[[0, 2]]
    assert p[:, 1].min() < 8 and p[:, 0].max() > 15 and p[:, 0].min() < -15



def test_traffic_lights_stop_every_way_into_the_junction():
    """Je Zufahrt ein Mast rechts neben der Fahrbahn; jeder Weg trägt genau einmal die Nummer seiner Ampel, querende Straßen haben verschiedene Phasen."""
    roads = [street(1, [(-120, 0), (0, 0), (120, 0)], [1, 0, 2], "one_two"), street(2, [(0, -100), (0, 0), (0, 100)], [3, 0, 4], "country")]
    for r in roads:
        r.road["lights"] = {0}
    _, js = connect_streets(roads, {})
    j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
    assert all("lights" not in k for k in js if k is not j)
    c = np.array(j["centre"])[[0, 2]]
    v, t = mesh(j, "asphalt")
    ground = shapely.union_all(shapely.polygons((v[:, [0, 2]] + c)[t]))
    assert sorted(q["id"] for q in j["lights"]) == [0, 1, 1, 2]
    for q in j["lights"]:
        p, d = np.array(q["position"])[[0, 2]] + c, np.array(q["direction"])[[0, 2]]
        assert p @ d < -8 and abs(d[0]) == pytest.approx(1 - q["id"] % 2, abs=0.01) and np.array([-d[1], d[0]]) @ p > 2       # davor, rechts, mit Blick zur Kreuzung
        assert 0.3 < shapely.distance(ground, shapely.Point(p)) < 2
    for k, lanes in enumerate(j["lanes"]):
        for first in lanes["in"]:
            def follow(n, seen):
                q = j["curves"][n]
                seen = seen + [q["light"]] if "light" in q else seen
                return [s for m in q["next"] for s in follow(m, seen)] if q["next"] else [seen]
            across = abs(j["nodes"][k]["direction"][2]) > 0.9
            assert all(len(s) == 1 and s[0] % 2 == across for s in follow(first, []))


def test_left_turners_get_their_own_phase_where_traffic_comes_towards_them():
    left, on = (frozenset({k}) for k in ("left", "through"))
    for facing, ids in ((True, [0, 1, 1, 4, 6]), (False, [1, 1, 2])):       # kommt niemand entgegen, biegt man ohne sie ab
        main = street(1, [(-120, 0), (0, 0)] + [(120, 0)] * facing, [1, 0] + [2] * facing, "one_two")
        main.road["turns"] = [[0.0, 120.0, ((left, on), None)]]
        roads = [main, street(2, [(0, -100), (0, 0), (0, 100)], [3, 0, 4], "country")]
        for r in roads:
            r.road["lights"] = {0}
        _, js = connect_streets(roads, {})
        j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
        assert sorted(q["id"] for q in j["lights"]) == ids
        if facing:
            a, b = (next(q for q in j["lights"] if q["id"] == k) for k in (4, 6))
            assert np.hypot(*(np.array(a["position"]) - b["position"])[[0, 2]]) == pytest.approx(1.0, abs=0.01) and a["direction"] == b["direction"]
            for q in j["curves"]:
                if q.get("light") in (4, 6):                                # die linke Spur hält an ihrer Ampel, die andere an der daneben
                    assert (q["p0"][2] + j["centre"][2] < 2) == (q["light"] == 4)
            assert {4, 6} <= {q.get("light") for q in j["curves"]}


def test_nobody_stops_between_the_carriageways_of_a_junction_with_lights():
    """Zwei Richtungsfahrbahnen, beide Knoten mit Ampel; dazwischen beginnt ein Gehweg und teilt die querende Straße."""
    roads = [street(1, [(120, -9), (0, -9), (-120, -9)], [1, 2, 3], "two_lanes", True), street(2, [(-120, 9), (0, 9), (120, 9)], [4, 5, 6], "two_lanes", True),
             street(3, [(0, 100), (0, 9), (0, -9), (0, -100)], [7, 5, 2, 8], "country")]
    roads[2].road["walks"], roads[2].road["bare"] = walks.spans([[10.0, 91.0, True, False]], [], roads[2].total)
    for r in roads:
        r.road["lights"] = {2, 5}
    _, js = connect_streets(roads, {})
    (j,) = [j for j in js if "lights" in j]
    at = np.array([q["position"] for q in j["lights"]])[:, [0, 2]] + np.array(j["centre"])[[0, 2]]
    assert len(at) == 4 and (np.abs(at).max(axis=1) > 9).all()


def test_left_turn_lane_leads_to_the_road_on_the_left():
    """Die Zufahrt rechts dreht hinter der Kreuzung nach links; für den Pfeil zählt, wohin man abbiegt."""
    main = street(1, [(0, 150), (0, 0)], [1, 0], "one_two")
    main.road["turns"] = [[0.0, 150.0, ((frozenset({"left"}), frozenset({"through", "right"})), None)]]
    loop = [(0, 0), (20, 0), (34, -6), (40, -20), (36, -34), (22, -40), (8, -44)]
    _, js = connect_streets([main, street(2, [(0, 0), (-150, 0)], [0, 3], "country"), street(3, [(0, 0), (0, 0.1 - 20), (-30, -150)], [0, 9, 4], "country"), street(4, loop, [0, 5, 6, 7, 8, 10, 11])], {})
    j = min(js, key=lambda j: np.hypot(*j["centre"][::2]))
    c = np.array(j["centre"])
    at = [np.array(n["position"]) + c for n in j["nodes"]]
    start = max(range(len(at)), key=lambda k: at[k][2])
    k = j["lanes"][start]["in"][0]
    while j["curves"][k]["next"]:
        (k,) = j["curves"][k]["next"]
    assert (np.array(j["curves"][k]["p1"]) + c)[0] < -5


def test_lights_at_stop_lines_belong_to_the_next_junction():
    from osm2ets.signals import signal_nodes
    ways = [{"type": "country", "refs": refs, "p": np.array(p, float)} for refs, p in (([1, 2, 3, 4], [(-90, 0), (-12, 0), (0, 0), (62, 0)]), ([3, 5], [(0, 0), (0, 80)]))]
    assert signal_nodes(ways, {3: True}, 1) == signal_nodes(ways, {2: False}, 1) == {3}
    assert signal_nodes(ways, {1: False, 77: False}, 1) == signal_nodes(ways, {2: True}, 1) == set()           # zu weit weg, nur ein Überweg


def test_solid_line_between_the_directions_opens_for_turning_traffic():
    j, c, paths = _turn_lanes_back_to_back(street(2, [(0, 0), (0, -120)], [0, 3], "country"))
    v, t = mesh(j, "line")
    white = shapely.union_all(shapely.polygons((v[:, [0, 2]] + c)[t]))
    for side, x in ((-2.375, np.arange(-40.0, -22.0, 0.25)), (2.375, np.arange(22.0, 40.0, 0.25))):       # vor den Linksabbiegern beider Richtungen
        assert shapely.contains_xy(white, x, np.full(len(x), side)).all()
        x = np.linspace(0, np.sign(x[0]) * 9, 60)
        assert 0.2 < shapely.contains_xy(white, x, np.full(len(x), side)).mean() < 0.9
    crossing = [p for p in paths for side in (-2.375, 2.375) if (p[:, 1].min() < side - 0.1) and (p[:, 1].max() > side + 0.1)]
    assert crossing


def test_line_between_lanes_with_different_arrows_is_solid():
    j, c, _ = _turn_lanes_back_to_back(street(2, [(0, 0), (0, -120)], [0, 3], "country"), street(3, [(0, 120), (0, 0)], [4, 0], "country"))
    v, t = mesh(j, "line")
    white = shapely.union_all(shapely.polygons((v[:, [0, 2]] + c)[t]))
    for side, x in ((2.375, np.arange(-34.0, -22.0, 0.25)), (-2.375, np.arange(22.0, 34.0, 0.25))):
        assert shapely.contains_xy(white, x, np.full(len(x), side)).all()


def test_line_between_the_directions_runs_on_where_left_turn_lanes_follow_each_other():
    j, c, paths = _turn_lanes_back_to_back()
    v, t = mesh(j, "line")
    white = shapely.union_all(shapely.polygons((v[:, [0, 2]] + c)[t]))
    middle = max(shapely.get_parts(white.intersection(shapely.box(-13, -4, 13, 4))), key=lambda g: g.length)
    assert np.ptp(np.array(middle.bounds)[[0, 2]]) > 24 and np.ptp(np.array(middle.bounds)[[1, 3]]) > 4          # in einem Zug von der einen Seite auf die andere
    assert all(shapely.distance(shapely.LineString(p), middle) > 1 for p in paths)


def test_new_lanes_in_the_middle_have_room_to_open():
    j, c, paths = _turn_lanes_back_to_back()
    at = np.array([n["position"] for n in j["nodes"]])
    assert len(at) == 2 and np.ptp(at[:, 0]) > 24
    d = np.concatenate([np.diff(p, axis=0) for p in paths])
    assert np.degrees(np.arctan2(np.abs(d[:, 1]), np.abs(d[:, 0]))).max() < 25     # sanft auf die neue Spur


def test_overlapping_loose_ends_keep_the_template():
    """Gegenläufige Fahrbahnen, enger gezeichnet als breit: Die Kreuzung davor bleibt heil und hat alle vier Mündungen."""
    for gap, other, kinds in ((13.0, "oneway3", {"country", "two_lanes"}), (11.0, "two_lanes", {"country", "two_lanes"}), (18.0, "oneway3", {"country"})):
        roads, js = connect_streets([street(1, [(0, 0), (0, 120)], [1, 9], "country"), street(2, [(-120, 0), (0, 0)], [2, 1], "country"),
                                     street(3, [(0, 0), (30, gap / 2), (110, gap / 2)], [1, 3, 4], "oneway3", True),
                                     street(5, [(112, -gap / 2), (30, -gap / 2), (0, 0)], [5, 6, 1], other, True)], {})
        assert {r["type"] for r in roads} == kinds and max(len(j["nodes"]) for j in js) == 4


def spans():
    """Karte für die Tests des Writers: 3 + 1 Spuren über eine Brücke, 4 + 2 durch einen Tunnel unter einem Damm und eine lose Straße aus Prefabs."""
    def wide(way, z, kind, span, art, y):
        s = street(way, [(-200, z), (200, z)], [10 * way, 10 * way + 1], "country", height=lambda p: 0 * p[:, 0] + y)
        s.road["tunnels" if art == "tunnel" else "bridges"] = [[200 - span, 200 + span]]
        s.road["ways"] = [{"id": way, "p": np.array([[-200.0, z], [200.0, z]]), "highway": "primary", "maxheight": None}]
        types, s.road["spans"] = plan([[0.0, 120.0, "country"], [120.0, 280.0, kind], [280.0, 400.0, "country"]], s.road["bridges"], s.road.get("tunnels", []))
        return Street({**s.road, "tunnels": s.road.get("tunnels", [])}, s.p, [(10 * way, 0.0), (10 * way + 1, 400.0)], types)
    roads, junctions = connect_streets([wide(1, -80.0, "one_3", 32, "bridge", 10.0), wide(2, 80.0, "two_4", 15, "tunnel", 10.0),
                                        street(3, [(0, 30), (0, 130)], [30, 31], "country", height=lambda p: 0 * p[:, 0] + 16.5),
                                        street(4, [(-160, 0), (-60, 0)], [40, 41], "two_3", height=lambda p: 0 * p[:, 0] + 10.0)], {})
    for j in junctions:
        del j["area"]
    x, z = np.meshgrid(np.arange(-250, 260, 10.0), np.arange(-200, 210, 10.0))
    heights = 10 - 10 * ((np.abs(x) < 25) & (z < -40)) + 6.5 * ((np.abs(x) < 9) & (z > 20) & (z < 140))
    for r in roads:
        r["crossings"], r["ways"] = [], []
    return {"format": FORMAT_NAME, "version": FORMAT_VERSION, "road_types": table({r["type"] for r in roads}), "roads": roads, "junctions": junctions,
            "terrain_grid": {"origin": [-250.0, -200.0], "cell": 10.0, "nx": x.shape[1], "nz": x.shape[0], "heights": heights.ravel().tolist()}}


def test_bridge_and_tunnel_without_template():
    """Auf ihnen liegen eigene Prefabs ohne Bankett und Gelände, die genau an ihren Enden beginnen; die Hilfslinie trägt Überbau und Röhre."""
    m = spans()
    ghosts = sorted((r for r in m["roads"] if r.get("ghost")), key=lambda r: r["type"])
    assert [r.get("ghost", False) for r in m["roads"]] == sorted(r.get("ghost", False) for r in m["roads"])           # hinter allen Straßen
    assert [(r["type"], bool(r["bridges"]), bool(r["tunnels"])) for r in ghosts] == [("one_3", True, False), ("two_4", False, True)]
    for r, half in zip(ghosts, (40, 23)):                                     # 8 m über die Enden in OSM hinaus
        assert np.allclose([r["line"][0][0], r["line"][-1][0]], [-half, half], atol=0.05)
    for j in m["junctions"]:
        x = [n["position"][0] + j["centre"][0] for n in j["nodes"]]
        if j.get("span"):
            assert all(not n["terrain"] for n in j["nodes"]) and not {"verge", "edge"} & set(j["meshes"])
            assert max(map(abs, x)) < {"bridge": 40.05, "tunnel": 23.05}[j["span"]]
        elif abs(j["centre"][2]) > 50:
            assert min(map(abs, x)) > {True: 39.95, False: 22.95}[j["centre"][2] < 0]
    assert SPANS.exists() and len(json.loads(SPANS.read_text(encoding="utf-8"))["junctions"]) == len(m["junctions"])


def test_span_is_as_wide_as_its_widest_part():
    types, found = plan([[0.0, 100.0, "motorway3"], [100.0, 120.0, "motorway4"], [120.0, 400.0, "motorway3x"]], [[90.0, 150.0]], [])
    assert found == [[82.0, 158.0, "bridge"]] and types == [[0.0, 32.0, "motorway3"], [32.0, 208.0, "motorway4x"], [208.0, 400.0, "motorway3x"]]
    same = [[0.0, 400.0, "motorway3"]]
    assert plan(same, [[90.0, 150.0]], []) == (same, [])                       # mit Vorlage bleibt es bei der Brücke des Spiels
    assert clear_of([[0.0, 100.0, "bridge"]], [50.0]) == [[0.0, 35.0, "bridge"], [65.0, 100.0, "bridge"]]


def test_two_way_road_splits_into_ramps():
    """Jede Rampe beginnt auf ihrer Spur; die Mittellinie teilt sich in ihre linken Randlinien, nichts kreuzt sich."""
    from shapely.geometry import LineString
    ramps = [street(2, [(0, 2.25), (40, 4), (120, 40)], [0, 3], "ramp", True), street(3, [(120, -40), (40, -4), (0, -2.25)], [4, 0], "ramp", True)]
    _, (j,) = connect_streets([street(1, [(-100, 0), (0, 0)], [1, 0], "country"), *ramps], {})
    assert len(j["nodes"]) == 3
    c = np.array(j["centre"])[[0, 2]]
    paths = [np.vstack([curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] + c for q in j["curves"] if (q["p0"][2] + c[1] > 0) == right]) for right in (True, False)]
    for p, side in zip(paths, (1, -1)):
        near = p[p[:, 0] < 15]
        assert np.abs(near[:, 1] - side * 2.25).max() < 0.8              # ohne Schwenk von der Spur auf die Rampe
    v, t = mesh(j, "line")
    x = v[t][:, :, [0, 2]].mean(axis=1) + c
    assert ((x[:, 0] > 2) & (x[:, 0] < 20) & (np.abs(x[:, 1]) < 1.5)).any()          # die geteilte Mittellinie


def test_hatching_where_a_road_splits_into_ramps():
    """Kommt hinter der Rampe erst eine Spur für Linksabbieger dazu, liegt davor zwischen beiden Richtungen eine Sperrfläche; kein Weg führt hindurch."""
    from shapely.geometry import LineString, MultiPoint
    arc = [(x, 4.75 + 0.0025 * x * x) for x in range(0, 125, 5)]
    ramps = [street(2, arc, [0, *range(100, 123), 3], "ramp", True), street(3, [(x, -z) for x, z in arc[::-1]], [4, *range(200, 223), 0], "ramp", True)]
    _, js = connect_streets([street(1, [(-150, 0), (0, 0)], [1, 0], "3_one_m-1"), *ramps], {})
    j = max(js, key=lambda j: len(j["nodes"]))
    c = np.array(j["centre"])[[0, 2]]
    assert len(j["nodes"]) == 3
    v, t = mesh(j, "arrow")
    bars = MultiPoint(v[:, [0, 2]] + c).convex_hull
    assert bars.area > 20 and bars.bounds[2] - bars.bounds[0] > 8
    for q in j["curves"]:
        assert LineString(curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] + c).distance(bars) > 1


def test_exit_leaves_the_right_lane():
    out = [(0, 2.25), (60, 4), (120, 12), (180, 30), (240, 60)]         # beginnt auf der rechten Spur
    roads = [street(1, [(-300, 0), (0, 0), (400, 0)], [1, 0, 2], "motorway2", True), street(2, out, [0, 3], "ramp", True)]
    roads, (j,) = connect_streets(roads, {})
    check(roads, [j])
    assert len(j["nodes"]) == 3 and links(j) == {(a, b) for a, b, _ in paths(j)} and len(paths(j)) == 3      # zwei Spuren geradeaus, eine hinaus
    lanes = {i: l for i, l in enumerate(j["lanes"]) if l["in"]}
    (k, into), = lanes.items()
    off = next(i for i, n in enumerate(j["nodes"]) if roads[n["road"]]["osm"] == [2])
    assert len(into["in"]) == 2 and {a[1] for a in _ends(j, into["in"][0])} == {o for o in range(3) if o not in (k, off)}
    assert off in {a[1] for a in _ends(j, into["in"][1])}


def _ends(j, first):
    """Spuren hinaus, zu denen eine Spur hinein führt: (Kurve, Knoten)."""
    res, stack = set(), [first]
    while stack:
        k = stack.pop()
        stack += j["curves"][k]["next"]
        res |= {(k, o) for o, l in enumerate(j["lanes"]) if k in l["out"]}
    return res


def test_tight_bend_becomes_a_corner():
    roads, (j,) = connect_streets([street(1, [(0, -60), (0, 0), (60, 0)], [1, 2, 3])], {})
    check(roads, [j])
    assert j["osm"] == [] and len(j["nodes"]) == 2 and len(roads) == 2
    roads, js = connect_streets([street(1, [(0, -60), (0, 0), (20, 60)], [1, 2, 3], "trail")], {})      # Pfade knicken, ohne sich zu überschlagen
    assert len(js) <= 1


def test_map_points_reach_every_arm():
    for streets in (star((0, 90, 200)), star((0, 45, 90, 135, 180, 270))):
        _, (j,) = connect_streets(streets, {})
        p = j["map_points"]
        for route in (True, False):
            seen, stack = set(), [next(k for k, q in enumerate(p) if q["node"] == 0 and (q["route"] or not route))]
            while stack:
                k = stack.pop()
                if k not in seen:
                    seen.add(k)
                    stack += p[k]["next"]
            assert {p[k]["node"] for k in seen} >= set(range(len(j["nodes"])))
        assert all(len(q["next"]) <= 6 and all(k in p[n]["next"] for n in q["next"]) for k, q in enumerate(p))


def _walked(s, left, right):
    s.road["walks"], s.road["bare"] = walks.spans([[0.0, s.total, left, right]], [], s.total)
    return s


def test_sidewalk_runs_over_bridges_and_through_tunnels():
    """Mit Gehweg bestehen Brücke und Tunnel aus Prefabs, auch wo es eine Vorlage gibt; Überbau und Röhre werden um ihn breiter."""
    for art in ("bridges", "tunnels"):
        s = street(1, [(-200, 0), (200, 0)], [1, 2], "country")
        s.road["tunnels"] = []
        s.road[art] = [[180.0, 220.0]]
        s.road["ways"] = [{"id": 1, "p": np.array([[-200.0, 0.0], [200.0, 0.0]]), "highway": "primary", "maxheight": None}]
        own = [[100.0, 300.0, False, True]]
        over = walks.carried(own, s.road[art], [], 15.0)
        assert over == [[180.0, 220.0]] and not walks.carried(own, s.road[art], [230.0], 15.0) and not walks.carried([[100.0, 190.0, True, True]], s.road[art], [], 15.0)
        s.road["walks"], s.road["bare"] = walks.spans(walks.through(own, over, 400.0), [], 400.0)
        types, s.road["spans"] = plan([[0.0, 400.0, "country"]], s.road["bridges"], s.road["tunnels"], over)
        assert types == [[0.0, 400.0, "country"]] and plan(types, s.road["bridges"], s.road["tunnels"])[1] == []
        roads, js = connect_streets([Street(s.road, s.p, [(1, 0.0), (2, 400.0)], types)], {})
        ghost, = (r for r in roads if r.get("ghost"))
        assert ghost["beside"] == [0.0, 3.0] and ghost["half"] == TYPES["country"].half + 3 and ghost[art] and ghost["type"] == "country"
        walked = shapely.union_all([shapely.box(v[:, 0].min(), -1, v[:, 0].max(), 1) for j in js if "walk" in j["meshes"] for v in [mesh(j, "walk")[0] + [*j["centre"], 0, 0, 0]]])
        assert walked.buffer(0.02).contains(shapely.box(-99, -0.5, 99, 0.5))                 # ohne Lücke vom einen Ende zum anderen
        assert any(j.get("span") and "walk" in j["meshes"] and "verge" not in j["meshes"] for j in js)


def test_sidewalk_runs_round_the_corner_and_lowered_across_a_driveway():
    roads, js = connect_streets([_walked(street(1, [(-100, 0), (0, 0), (40, 0), (100, 0)], [1, 0, 4, 2], "country"), True, True), _walked(street(2, [(0, 0), (0, 90)], [0, 3]), True, True),
                                 street(3, [(40, 0), (40, -60)], [4, 5])], {})
    assert [r["type"] for r in roads] == ["narrow"]                             # Straßen mit Gehweg bestehen ganz aus Prefabs
    grounds, tops = [], []
    for j in js:
        c = np.array(j["centre"])
        v, t = mesh(j, "walk")
        tops.append((v[:, :3] + c, v[t][:, :, [0, 2]] + c[[0, 2]]))
        v, t = mesh(j, "asphalt")
        grounds.append(v[t][:, :, [0, 2]] + c[[0, 2]])
    p, top = np.vstack([p for p, _ in tops]), shapely.union_all(shapely.polygons(np.vstack([t for _, t in tops])))
    ground = shapely.union_all(shapely.polygons(np.vstack(grounds)))
    half = TYPES["country"].right
    for x, z in ((-60, half + 1.5), (-60, -half - 1.5), (40, -half - 1.5), (80, -half - 1.5), (TYPES["narrow"].right + 1.5, 40), (TYPES["narrow"].right + 1.5, half + 1.5)):
        assert top.contains(shapely.Point(x, z)), (x, z)
    assert not top.contains(shapely.Point(0, half + 1.5))                       # nicht über die Straße
    across = (np.abs(p[:, 0] - 40) < 3) & (p[:, 2] < 0)
    assert np.allclose(p[across, 1], walks.LEVEL) and p[:, 1].max() == pytest.approx(walks.KERB)
    beside = top.difference(shapely.box(28, -20, 52, 0))
    assert beside.intersection(ground).area < 0.5


def test_sidewalk_ends_on_the_road_and_leaves_out_bridges():
    assert walks.sides({"sidewalk": "both"}) == walks.sides({"sidewalk": "yes"}) == walks.sides({"sidewalk:both": "yes"}) == (True, True)
    assert walks.sides({"sidewalk": "left"}) == (True, False) and walks.sides({"sidewalk:right": "yes", "sidewalk:left": "separate"}) == (False, True)
    assert walks.sides({"sidewalk": "separate"}) == walks.sides({"sidewalk": "no"}) == walks.sides({}) == (False, False)
    own, bare = walks.spans([[20.0, 200.0, True, False]], [[90.0, 110.0]], 300.0)
    assert own == [[20.0, 82.0, True, False], [118.0, 200.0, True, False]] and bare == [[14.0, 88.0], [112.0, 206.0]]
    s = street(1, [(0, 0), (160, 0)], [0, 1], "country")
    s.road["walks"], s.road["bare"] = walks.spans([[40.0, 110.0, False, True]], [], s.total)
    roads, js = connect_streets([s], {})
    assert len(roads) == 2 and {r["type"] for r in roads} == {"country"}
    p = np.vstack([mesh(j, "walk")[0][:, :3] + np.array(j["centre"]) for j in js if "walk" in j["meshes"]])
    assert abs(p[:, 0].min() - 40) < 1.1 and abs(p[:, 0].max() - 110) < 1.1 and p[:, 2].min() > 5
    assert p[p[:, 0] < p[:, 0].min() + 0.1][:, 1].max() == pytest.approx(walks.LEVEL)


def example():
    """Kleine Karte für die Tests des Writers: drei Kreuzungen am Hang, zwei davon ohne Straße dazwischen, mit Schotter und Einbahnstraße."""
    def ground(x, z):
        return 10 + 0.04 * x - 0.02 * z
    slope = {"height": lambda p: ground(p[:, 0], p[:, 1])}
    built = [
        street(1, [(-95, 0), (0, 0), (110, 0), (195, 0)], [10, 1, 2, 11], "country", **slope),
        street(2, [(0, 0), (0, 24), (0, 90)], [1, 3, 12], **slope), street(3, [(0, 24), (60, 50)], [3, 13], **slope),
        street(6, [(0, 24), (-60, 45)], [3, 16], "earth", **slope),
        street(4, [(110, 0), (130, -85)], [2, 14], "gravel", **slope), street(5, [(95, 85), (110, 0)], [15, 2], "one_lane", True, **slope)]
    built[0].road["lights"] = {1}
    built[0].road["walks"], built[0].road["bare"] = walks.spans([[45.0, 250.0, True, True]], [], built[0].total)
    roads, junctions = connect_streets(built, {})
    for j in junctions:
        del j["area"]
    x, z = np.meshgrid(np.arange(-160, 270, 10.0), np.arange(-160, 170, 10.0))
    heights = ground(x, z) + 1.5 * np.sin(x / 25) * np.cos(z / 30)
    return {"format": FORMAT_NAME, "version": FORMAT_VERSION, "road_types": table(), "roads": roads, "junctions": junctions,
            "terrain_grid": {"origin": [-160.0, -160.0], "cell": 10.0, "nx": x.shape[1], "nz": x.shape[0], "heights": np.round(heights, 2).ravel().tolist()}}


def test_example_for_the_writer():
    """Passt die Datei nicht mehr zum Generator, schreibt ``python -m tests.test_junctions`` sie neu."""
    new, old = example(), json.loads(EXAMPLE.read_text(encoding="utf-8"))
    check(new["roads"], new["junctions"])
    assert sum(n["direct"] is not None for j in new["junctions"] for n in j["nodes"]) >= 2

    def keys(v):
        return {k: keys(w) for k, w in v.items()} if isinstance(v, dict) else keys(v[0]) if isinstance(v, list) and v else type(v).__name__
    assert keys(old) == keys(new) and old["version"] == new["version"] and old["road_types"] == new["road_types"]
    for a, b in zip(old["junctions"], new["junctions"], strict=True):
        assert (a["name"], a["origin"], [(n["road"], n["direct"]) for n in a["nodes"]]) == (b["name"], b["origin"], [(n["road"], n["direct"]) for n in b["nodes"]])
        assert np.allclose([n["position"] for n in a["nodes"]], [n["position"] for n in b["nodes"]], atol=0.02) and len(a["curves"]) == len(b["curves"])


if __name__ == "__main__":
    EXAMPLE.write_text(json.dumps(example(), separators=(",", ":")) + "\n", encoding="utf-8")
    SPANS.write_text(json.dumps(spans(), separators=(",", ":")) + "\n", encoding="utf-8")


def test_corner_does_not_stretch_the_asphalt():
    from osm2ets.junction_shape import TILES
    _, (j,) = connect_streets(star((0, 90, 180), {}), {})
    m = j["meshes"]["asphalt"]
    v, t = np.array(m["vertices"]).reshape(-1, m["stride"]), np.array(m["triangles"]).reshape(-1, 3)
    a, b, c = (v[t[:, k]] for k in range(3))
    def cross(p, q):
        return np.abs(p[:, 0] * q[:, 1] - p[:, 1] * q[:, 0])
    ground, image = cross((b - a)[:, [0, 2]], (c - a)[:, [0, 2]]), cross((b - a)[:, 3:], (c - a)[:, 3:])
    tiles, along = TILES["narrow"]
    want = abs(tiles[1][1] - tiles[0][1]) / (tiles[1][0] - tiles[0][0]) * along
    big = ground > 0.2
    flat = image[big] / ground[big] < 0.3 * want
    assert ground[big][flat].sum() < 0.03 * ground.sum()


def test_main_road_keeps_its_width_past_the_side_road():
    """Die Landstraße (nach Osten) geht nach Westen in eine schmale über; von Süden mündet eine andere Landstraße."""
    roads, junctions, *_ = connect_streets(star([90, 180, 270], {1: "country", 2: "country"}), {})
    check(roads, junctions)
    j, = junctions
    x0, z0 = j["centre"][0], j["centre"][2]
    area = surface(j)
    for x in (4.0, 0.0, -6.0):                     # an der ganzen Mündung vorbei so breit wie vorher
        assert area.covers(shapely.Point(x - x0, -5.0 - z0))
    assert not area.covers(shapely.Point(-28.0 - x0, -4.0 - z0))
    v, t = mesh(j, "line")
    marks = v[t][:, :, [0, 2]].mean(axis=1) + [x0, z0]
    assert marks[np.abs(marks[:, 1]) < 4, 0].min() < -5          # ihre Linien enden nicht in der Mitte der Mündung
    side = marks[(np.abs(marks[:, 0]) < 1) & (marks[:, 1] > 0.5)]
    assert side[:, 1].min() > 4.0                                # die der einmündenden Straße an ihrem Rand


def test_island_between_separate_roads():
    """Abbiegefahrbahn neben einer Einmündung: Dazwischen liegt eine Insel, keine Fahrspur führt über sie."""
    roads, junctions, *_ = connect_streets([
        street(1, [(-150, 0), (0, 0), (25, 0), (150, 0)], [1, 2, 3, 4], "country"),
        street(2, [(0, 0), (0, -22), (0, -150)], [2, 5, 6], "country"),
        street(3, [(25, 0), (0, -22)], [3, 5], "one_lane", oneway=True)], {})
    check(roads, junctions)
    j, = junctions
    holes = [shapely.Polygon(h) for g in shapely.get_parts(surface(j)) for h in g.interiors if shapely.Polygon(h).area > 5]
    assert len(holes) == 1
    assert min(shapely.LineString(p[:, [0, 2]]).distance(holes[0]) for *_, p in paths(j)) > 1.5


def test_edge_line_runs_round_the_corners():
    """Zwei Landstraßen: Die Randlinie läuft auf beiden Seiten der Einmündung ohne Lücke von der einen in die andere."""
    _, junctions, *_ = connect_streets(star([90, 180, 270], {i: "country" for i in (1, 2, 3)}), {})
    j, = junctions
    v, t = mesh(j, "line")
    lines = shapely.union_all([shapely.Polygon(q).buffer(0.05) for q in v[t][:, :, [0, 2]]])
    for n in range(len(j["nodes"])):
        q = np.array(j["nodes"][n]["position"])[[0, 2]]
        d = np.array(j["nodes"][n]["direction"])[[0, 2]]
        for side in (1, -1):
            start = shapely.Point(q + d * 0.5 + side * 4.57 * np.array([-d[1], d[0]]))
            part, = [g for g in lines.geoms if g.distance(start) < 0.3]
            others = [m for m in range(len(j["nodes"])) if part.distance(shapely.Point(np.array(j["nodes"][m]["position"])[[0, 2]])) < 6]
            assert len(others) == 2
