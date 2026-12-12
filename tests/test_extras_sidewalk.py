from osm2ets.extras import is_sidewalk_way


def test_sidewalk_tagged_ways_are_recognised():
    assert is_sidewalk_way({"highway": "footway", "footway": "sidewalk"})
    assert is_sidewalk_way({"highway": "cycleway", "cycleway": "sidewalk"})
    assert not is_sidewalk_way({"highway": "footway"})
    assert not is_sidewalk_way({"highway": "track", "footway": "sidewalk"})
