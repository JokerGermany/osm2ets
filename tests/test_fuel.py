"""Tankstellen als Zapfsäulen-Dach (osm2ets.fuel)."""
import pytest

from osm2ets.fuel import fuel_roofs
from osm2ets.geometry import Projector
from tests.conftest import write_osm
from tests.test_extras import LAT, _pt


def _rect(nodes, wid, x0, y0, x1, y1):
    ids = [wid * 10 + k for k in range(4)]
    for i, p in zip(ids, ((x0, y0), (x1, y0), (x1, y1), (x0, y1))):
        nodes[i] = _pt(*p)
    return ids + ids[:1]


def test_fuel_roofs(tmp_path, profile):
    """Dach neben dem Shop (building=roof) samt Durchfahrt; Punkt und zweiter Punkt unter einem Dach; Tankstelle als Gebäude; weit weg: keine."""
    proj = Projector(profile.crs, (11.5, LAT))
    nodes = {1: _pt(0, 30), 2: _pt(400, 30), 3: _pt(100, 5), 4: _pt(100, -25)}
    ways = [(11, _rect(nodes, 11, 110, -15, 120, 0), {"amenity": "fuel", "building": "commercial"}),
            (12, _rect(nodes, 12, 90, -15, 106, -6), {"building": "roof"}),
            (13, [3, 4], {"highway": "service"}),
            (14, _rect(nodes, 14, 200, -9, 226, 0), {"building": "roof"}),
            (15, _rect(nodes, 15, 300, -9, 316, 0), {"amenity": "fuel", "building": "yes"}),
            (16, _rect(nodes, 16, 300, -409, 316, -400), {"amenity": "fuel"}),
            (17, _rect(nodes, 17, 60, -60, 330, 25), {"landuse": "retail"})]
    nodes[21] = (*_pt(205, -4), {"amenity": "fuel", "name": "Frei", "brand": "JET"})
    nodes[22] = (*_pt(220, -4), {"amenity": "fuel"})
    path = str(write_osm(tmp_path / "f.osm", nodes, ways))
    import numpy as np
    xy = proj.forward(np.array([nodes[1][0], nodes[2][0]]), np.array([nodes[1][1], nodes[2][1]]))
    road = {"points": [[float(x), 0.0, float(-y)] for x, y in xy], "runs": [{"from": 0, "to": 1}]}
    out = {e["osm_way"]: e for e in fuel_roofs(path, proj, 1.0, [road])}
    assert set(out) == {11, -21, 15}
    assert out[11]["building"] is None and out[11]["across"] is True and (out[11]["length"], out[11]["width"]) == pytest.approx((16, 9), abs=0.2)
    assert out[-21]["brand"] == "JET" and out[11]["brand"] is None
    assert out[-21]["across"] is None and out[-21]["length"] == pytest.approx(26, abs=0.3)
    assert out[15]["building"] == "w15" and len(out[15]["site"]) >= 4
    # der Hof endet an der Grenze der Gewerbefläche vor der Straße
    from shapely.geometry import LineString, Polygon
    assert LineString([(p[0], p[2]) for p in road["points"]]).distance(Polygon(out[15]["site"])) > 3


def test_fuel_lanes(tmp_path, profile):
    """Fahrwege auf dem Hof kommen dazu, wenn sie an der Karte hängen; nicht die Durchfahrt unter dem Dach und nichts, was den Hof ins Leere verlässt."""
    from osm2ets.fuel import fuel_lanes
    from osm2ets.network import ROLE_VISIBLE, Network
    from osm2ets.osmread import Way
    nodes = {1: _pt(0, 40), 2: _pt(80, 40), 3: _pt(200, 40), 4: _pt(80, 25), 5: _pt(80, 0), 6: _pt(110, 25), 7: _pt(110, 0), 8: _pt(300, -200)}
    ways = [(10, [1, 2, 3], {"highway": "tertiary"}),
            (11, _rect(nodes, 11, 118, 0, 126, 16), {"amenity": "fuel", "building": "commercial"}),
            (12, _rect(nodes, 12, 96, -4, 107, 18), {"building": "roof"}),
            (13, [2, 4, 5], {"highway": "service", "service": "driveway"}),
            (14, [4, 6, 7], {"highway": "service", "service": "parking_aisle"}),
            (15, [5, 7], {"highway": "service", "service": "drive-through"}),
            (16, [7, 8], {"highway": "service"})]
    path = str(write_osm(tmp_path / "l.osm", nodes, ways))
    from array import array

    def edges(role, more=()):
        es = Network([Way(id=10, nodes=array("q", [1, 2, 3]), tags={"highway": "tertiary"}), *more], profile).edges
        for e in es:
            e.role = role
        return es
    got = fuel_lanes(path, edges(ROLE_VISIBLE), profile)
    assert {e.way.id for e in got} == {13, 14} and all(e.role == ROLE_VISIBLE for e in got)
    # schon ein befahrbarer Weg auf dem Hof: dort setzt der Writer vielleicht die ganze Anlage
    assert not fuel_lanes(path, edges("connector", [Way(id=13, nodes=array("q", [2, 4, 5]), tags={"highway": "service"})]), profile)
