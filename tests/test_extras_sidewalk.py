from osm2ets.extras import is_sidewalk_way


def test_sidewalk_tagged_ways_are_recognised():
    assert is_sidewalk_way({"highway": "footway", "footway": "sidewalk"})
    assert is_sidewalk_way({"highway": "cycleway", "cycleway": "sidewalk"})
    assert not is_sidewalk_way({"highway": "footway"})
    assert not is_sidewalk_way({"highway": "track", "footway": "sidewalk"})



def test_sidewalk_ways_selection():
    from osm2ets.extras import separate_sides
    assert separate_sides({"sidewalk": "separate"}) == {"left", "right"}
    assert separate_sides({"sidewalk:left": "separate"}) == {"left"}
    assert separate_sides({"sidewalk:both": "separate"}) == {"left", "right"}
    assert separate_sides({"sidewalk": "both"}) == set()
