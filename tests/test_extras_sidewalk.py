from osm2ets.extras import is_sidewalk_way


def test_sidewalk_tagged_ways_are_recognised():
    assert is_sidewalk_way({"highway": "footway", "footway": "sidewalk"})
    assert is_sidewalk_way({"highway": "cycleway", "cycleway": "sidewalk"})
    assert not is_sidewalk_way({"highway": "footway"})
    assert not is_sidewalk_way({"highway": "track", "footway": "sidewalk"})


def test_separate_sidewalk_counts():
    from osm2ets.geometry import parse_sidewalk
    assert parse_sidewalk({"sidewalk": "separate"}) == "both"
    assert parse_sidewalk({"sidewalk:left": "separate"}) == "left"
    assert parse_sidewalk({"sidewalk:left": "separate"}, reverse=True) == "right"
