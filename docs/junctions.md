# Own junctions by one rule

Every junction becomes its own prefab, computed from the roads that meet there. There is no catalogue of game prefabs, no choice between
T, X and fork, and no arm is turned or moved to fit a template. A farm track, a roundabout, a motorway exit and the corner of a car park
come out of the same code.

The method and the first code for it (grouping, cutting, permitted movements, conflicts, the prefab itself) are by **mattpadge**
([ffcro3](https://github.com/ffcro3)), commit
[e9a317a](https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a).

![Junctions in the north of Bayreuth](junctions.png)

*Drawn from `map.ets.json`. Dark = prefab, light = road, yellow = driving lines, dots = nodes (red = origin).*

## The rule

1. **Nodes.** A junction starts wherever built roads share an OSM node, where a road changes its cross section, and where it bends tighter than
   the template of the game can (the inner edge would fold over).
2. **Group.** If two junctions overlap they become one, and the roads between them become inner roads. Repeated until nothing changes. Dual
   carriageways, staggered junctions, roundabouts and slip roads come out of this step without a rule of their own. If less than 5 m of road would be left between
   two junctions, the prefabs join directly. A road that links two others counts however short it is; any other piece under 10 m is left out.
3. **Cut.** Each arm ends at the first cross section that lies clear of all others, shoulder included, and stays clear for 4 m. The prefab node goes
   there, on the line of the road and in its direction, slope included, so the road continues without a kink.
4. **Surface.** Every road keeps its cross section, texture and markings inside the junction, the more important one on top. The corners between them
   get the largest radius (12 m at most) that fits both roads. The edge lines run on round the corners and islands. The asphalt texture is mirrored into them at the edge of the road. Where a two-way road splits into two one-way ramps, each starts on its own lane and the centre line divides into their left edge lines. Widths change gradually, a lane that is added or ends tapers over 45 m.
   Where an earth or gravel track joins an asphalt road, the transition follows the game's template "ger r1 x r1 minim dirt t": the asphalt reaches 1 to 2 m into the mouth and
   ends in a broken edge 3 cm high, in front of which the earth is dark, dirt lies across the seam, tyre tracks run along the driving lines onto the asphalt, and the earth fades into the grass over 1 m.
5. **Heights.** The smoothest surface through the profiles of all roads: exactly on the more important road, exactly at the height of every road at its mouth.
6. **Edge.** A shoulder of 1 m like that of the roads, narrower where another road is close, wider where only a slit would be left between two of them. Islands are
   grass; where separate roads of OSM enclose an area and 6 m² are left beside their lanes, there is always one. The outer edge is where the terrain starts.
7. **Traffic.** One driving line per lane and permitted movement, in the middle of the lane and on the surface. One-way roads and
   `type=restriction` relations (`no_*`, `only_*`, via node or via ways) are followed along the inner roads. No lane is left without a connection,
   since a dead lane stops the traffic behind it.
   Where a middle lane leads to both branches of a fork, no line lies in it until it has split, the wide dashes
   beside the exit lane run straight on along the left branch up to the nose, the lane line of the right branch starts where it parts from them, and the asphalt keeps the picture of the motorway up to the
   ends of the prefab.
   Behind the nose of a fork the two edge lines run on until they meet, unless there is a hatched area.
   Where a two-way road has a lane more before or behind a slip road, that lane belongs to the slip road: it goes on exactly from it, edge line
   included, and only its traffic uses it.
   Service roads that meet a motorway (emergency and maintenance access) join its surface, but without driving lines: only slip roads carry
   traffic onto a motorway. Its edge line runs on past them.
   Roads closed to motor vehicles join the surface in the same way, without driving lines.
   `turn:lanes` decides which lane leads where: each turn belongs to the exit closest to its direction, lanes that turn together stay in order. The tag counts
   at the junction where it ends, not at side roads before it. On the roads inside a junction, too, each path keeps to a lane that leads its way. The junction then reaches 28 m further into that road and shows two rows of arrows.
   Two-way roads with more than two lanes have a solid line between the directions, broken where somebody turns across it.
   Left-turn lanes lie in the middle of the road, on the OSM line; the through lanes beside them keep their line across the junction.
   Behind a lane that only turns left, both directions run straight for up to 14 m and then close up over 32 m; the space between them is hatched. The gore between
   two one-way roads that part or join is hatched too, up to the tip of the grass. Hatching covers what no driving line needs; stripes 1 m wide every 3.5 m at 28°, as in the prefabs of the game.
8. **Map and GPS.** Each arm is drawn to its OSM node, inner roads between the nodes, so a roundabout is a ring on the map too.

## In the map

The game puts a prefab at its origin node and turns it with that node, slope included: `position = origin + rotation · point of the model`.
The model is therefore written in the axes of the origin node (origin at 0, looking into the junction along −z), and every other node ends up within
6 mm of the end of its road.

A road has to *end* at the origin node. Two-way roads are turned round where necessary, so that every junction gets one (`network.py`).

The materials are those of the German road templates, so prefab and road look alike. The writer knows their paths in game version 1.61;
`write --game "<ETS2 folder>"` reads them from the installed game instead. No file of the game is copied.

## Look at it without the game

```sh
python scripts/junction_picture.py build/test/map.ets.json --out junctions.png --at 4588,1131 --at=-3650,-2950,200
```

`--at` takes x and z as shown in the editor and, if you like, the width in metres (default 120). Needs `matplotlib`.

## Files

| File | |
|---|---|
| `osm2ets/junctions.py` | nodes, grouping, cut, turn restrictions |
| `osm2ets/junction_shape.py` | surface, heights, markings, shoulder |
| `osm2ets/junction_lanes.py` | driving lines, navigation nodes, conflicts |
| `osm2ets/turn_lanes.py` | `turn:lanes`: exits and arrows |
| `osm2ets/spans.py`, `writer/Osm2Ets.Writer/Decks.cs` | bridges and tunnels of roads without a template |
| `osm2ets/junction_map.py` | map and GPS |
| `osm2ets/network.py` | the roads between the junctions, origin nodes, intermediate format |
| `writer/Osm2Ets.Writer/Junctions.cs`, `ModelFile.cs` | `.pmd`, `.pmg`, `.ppd`, definition, placement |
| `writer/Osm2Ets.Writer/JunctionArea.cs`, `Roads.cs` | terrain at the edge |
| `tests/test_junctions.py`, `writer/Osm2Ets.Writer.Tests` | |

`junctions[]` in the intermediate format: `name` (from an OSM node, so it stays the same in the next version), `osm`, `centre`, `origin`, `nodes` (position, direction
into the junction, road or neighbouring junction, edge of the terrain), `rim`, `meshes`, `curves`, `lanes`, `nav_nodes`, `conflicts` and `map_points`. Points count from
`centre`, `rim` from the origin of the map.

## Limits

- Right-hand traffic only.
- Six arms with traffic per prefab. With more, the least important ones touch the surface but have no connection.
- Four curves after and before each curve and at most 176 conflicts, as in the prefabs of the game. In large junctions some movements are therefore missing; every arm can
  still be entered and left.
- Sidewalks follow `sidewalk`, `sidewalk:left`, `sidewalk:right` and `sidewalk:both`: gutter, kerb and 3 m of pavement like `ger_sw_3m_a`, round the corner where both roads have one and
  lowered across side roads without markings. Such roads consist entirely of own prefabs. `separate` counts as none (drawn as its own way). They run on over bridges and through tunnels where OSM says so, with a deck or tube wider by their width, and round the outside of roundabouts.
- No signs yet, and stop lines only at traffic lights. Traffic lights have a phase for the main road and one for the roads that cross it. Where lanes lead only to the left (`turn:lanes`) and
  traffic comes from ahead, they get a light and a phase of their own; otherwise whoever turns left waits for the oncoming traffic. They need `highway=traffic_signals` at the junction or up to 30 m in front of it; lights for pedestrians only are left out. Hatching needs `turn:lanes` (behind a left-turn lane) or two one-way roads that part or join; there is none where a left-turn lane begins.
- A junction on a bridge has no superstructure; a stream below it runs in a culvert.
- Without `turn:lanes` the use of the lanes follows from their position. At most 12 lanes per direction. Four connections per lane, as above.
- Where a road has more lanes than any template of the game, it consists of junction prefabs. On bridges and in tunnels (`osm2ets/spans.py`) they have neither verge nor
  terrain and change exactly at the abutments or portals, 8 m beyond the ends in OSM. A helper line (`roads[]` with `ghost`) carries the rest: the writer builds the deck along it
  (`Decks.cs`, a concrete slab with kerbs, railings and abutments as wide as the road), the tube (`Tunnels.cs`), the pillars and the cut below. At a loose end the prefab reaches
  the end of the road and has an unconnected node there (`free`). Only where another carriageway overlaps the loose end does the most similar template remain.
- Foot paths, cycle paths and trails run over the verge up to the asphalt and end there, without a junction. They swing in over the last metres and meet its edge at a right angle, so that nothing lies on the carriageway; where the edge is curved, a narrow strip of verge stays. Beside a road they keep their own verge off the asphalt. A path that joins another path ends at its edge in the same way. The soft edge of a trail keeps its width there. Where a single road ends at a path that runs past, the path runs through: the road swings in, ends square at its edge and lies on its verge. A path bridge that goes on from the end of a road is built as a narrow road and joined to it.
