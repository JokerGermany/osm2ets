# Own junctions by one rule

Every junction becomes its own prefab, computed from the roads that meet there. There is no catalogue of game prefabs, no choice between
T, X and fork, and no arm is turned or moved to fit a template.

![Six junctions in Bayreuth](junctions.png)

*Central Bayreuth, from OSM only: Luitpoldplatz/Hohenzollernring (7 arms, 8 OSM nodes), Casselmannstraße/Carl-Schüller-Straße, Am Mainflecklein,
Wilhelmsplatz (a roundabout), Erlanger Straße, Friedrichstraße/Ludwigstraße. Dark = prefab, light = road, yellow = navigation curves, dots = nodes (red = origin).*

## The rule

1. **Group.** Every branching OSM node starts as its own junction. Where two of them leave less than 5 m of road between them they become one, and
   the roads between them become inner roads. Repeated until nothing changes. Dual carriageways, staggered junctions and small squares come out of this step
   without a rule of their own.
2. **Cut.** Each arm ends at the first cross section, clear for 4 m, that touches no other arm and no rounded corner. The prefab node goes there, on the axis of
   the road and in its direction, so the road continues without a kink.
3. **Asphalt.** Union of the road surfaces, corners rounded with 6 m (4.5 or 3.3 m if the arms have no room). Real islands stay open.
4. **Kerb and sidewalk.** They follow the outline and share its points, so there is no slit. Where another road runs close by they get narrower or end.
5. **Traffic.** One curve per lane and permitted movement. One-way roads and `type=restriction` relations (`no_*`, `only_*`, via node or via ways) are followed
   along the inner roads. No entry or exit lane is left without a connection, since a dead lane stops the traffic behind it.

## Try it

```sh
python scripts/junction_demo.py area.osm.pbf --out build/junctions --center 11.5713,49.9456 --radius 700 \
    --picture 11.577704,49.947240,57
osm2ets-writer junctions --input build/junctions/junctions.json --game "<ETS2 game folder>" --out build/junctions/prefab
```

The first command writes `junctions.json` and pictures (needs `matplotlib`), the second `.pmd`, `.pmg` and `.ppd`.

| Central Bayreuth, 1.4 × 1.4 km | |
|---|---|
| Roads | 229 (21.1 km) |
| Junctions | 102, all closed |
| Lanes without connection | 0 |
| Time, one process | about 15 s |

## Files

| File | |
|---|---|
| `osm2ets/junctions.py` | roads from OSM ways, grouping, cut, meshes |
| `osm2ets/junction_lanes.py` | navigation curves, navigation nodes, conflicts |
| `writer/Osm2Ets.Writer/JunctionPrefab.cs` | JSON → prefab |
| `scripts/junction_demo.py`, `tests/test_junctions.py` | |

## Connecting it to the generator

Not done here: nothing in `build` or `write` calls this code yet.

- `read_roads` builds its own road list. `roads.py` could deliver it instead: a `Road` needs its axis, half width, lane positions and the OSM nodes at both ends.
- Each road is shortened by `Junction.cuts` at both ends. Roads in `Junction.inner` are not built at all.
- The prefab is flat. In my generator each junction lies on an inclined plane through the heights of its arms, and the roads adapt to it.
- `nodes[].terrain` is the outer edge of the sidewalk, where the terrain has to begin.
- The origin node of a prefab needs a road that ends there, so sometimes a two-way road has to be reversed.

## Limits

- Right-hand traffic only.
- Six nodes per prefab. With more arms the smaller roads touch the asphalt but have no traffic.
- Four curves after and before each curve, so with six arms some movements are missing. Every arm can still be entered and left.
- No traffic lights, stop lines or lane markings.
- Curves are drawn from entry to exit. Around a narrow median a U-turn can cross the kerb.
- Lane use comes from the number of lanes, not from `turn:lanes`.
