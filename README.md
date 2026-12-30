# osm2ets – OpenStreetMap → Euro Truck Simulator 2

[Deutsch](README.de.md) · **English**

Generates ETS2 map files from OpenStreetMap data at a selectable scale (default 1:1)
and in five detail levels. The coarsest level contains only motorways and expressways
with their ramps, plus short connecting pieces, emergency escape lanes and the access
roads to nearby industrial and commercial areas.

```mermaid
flowchart LR
    A[OSM file<br>.osm.pbf] --> B[osm2ets build<br>Python]
    B --> C[roads.ets.json<br>intermediate format]
    B --> D[roads.geojson<br>check in QGIS]
    B --> E[roads.report.txt]
    C --> F[osm2ets-writer write<br>C# + TruckLib]
    G[mapping.jsonc<br>OSM → road type] --> F
    F --> H[name.mbd + sectors<br>ETS2 map]
```

## Status (October 2026) – please read first

Early development version. Tested in the ETS2 1.61 editor (Linux, Proton) on an extract
near Bayreuth (A 9, A 70, B 85); larger areas have not been tested. Test map history:
v1–v46 (see commits).

| Area | Status |
|---|---|
| Road network L1–L5 from OSM, scale 1:N, fixed origin | implemented, tested |
| Real road templates (ger13/ger16 motorway, ger2 ramp, ger1/ger5/ger9/ger29) | implemented, drivable in game |
| Through roads connected at nodes, no invisible walls | implemented, checked in game |
| Motorway exit/entry with prefabs (2 lanes, ramp on the right) | implemented, checked in editor |
| At-grade T/X/fork junctions with prefabs | implemented, 39 of ~46 in the test area |
| Heights from a terrain model, bridges, tunnels, `maxheight` | implemented, checked against Street View at one crossing |
| Area-wide terrain between roads from the terrain model | implemented, gaps remain (see below) |
| 3-lane interchanges, left-hand ramps, motorway interchanges/triangles | not yet |
| Underpasses: open terrain under bridges over roads, stone slopes, bridge railings | implemented, not yet checked in game |
| Bridge bodies (deck, abutments, parapets) for all bridges: SCS bridge models per road type | implemented, not yet checked in game |
| Visible pieces: roads of higher levels under/over bridges and right next to the route | implemented, not yet checked in game |
| Railways: tracks near the route with AI trains, level crossings and platforms (no switches, overhead wires) | implemented, not yet checked in game |
| Lane markings and turn arrows from OSM; bus stops, street lamps, post boxes, containers, hydrants, emergency phones | implemented, not yet checked in game |
| Buildings: OSM `building=*` near the route as SCS models (base game, German models preferred) | implemented, not yet checked in game |
| Forests as tree walls (edges up to 300 m from the route, roads through forests), tree rows | implemented, not yet checked in game |
| Single trees (`natural=tree`) and apple trees in orchards as base-game tree models | implemented, not yet checked in game |
| Terrain material: grass everywhere, grass kinds/dirt/field materials by OSM land use and land cover | implemented, not yet checked in game |
| Water areas (ponds, basins, lakes, pools, river areas): lowered bed, flat transparent water | implemented, not yet checked in game |
| Watercourses (rivers, canals, streams, ditches mapped as lines): channel with banks, flowing transparent water | implemented, not yet checked in game |
| End of the map on motorways: barriers at the last exit from which one can still get somewhere | implemented, not yet checked in game |
| Levels that build on each other (load L1, add L2 …) | planned, not yet implemented |
| Companies (jobs): SCS depot on commercial/industrial/retail areas with a building, original company from the OSM name, else the real name from OSM (cargo of the SCS company), only on the navigation network | implemented; companies load in game (v341), jobs not yet checked |
| Garages (starting city, purchasable) at hauliers (`company=transport`), for testing on fields at places with a company | implemented; starting city selectable in game (v341), first job failed (v341) |
| Vegetation/land use, cities | not yet |
| All of Germany | not tested (run time, memory, editor limits unknown) |

### Area-wide terrain

With `--dem` the intermediate file carries a `terrain_grid` (10 m cells; surface models ground-filtered,
at road height up to 24 m from a road, blended into the terrain up to 110 m). The writer
fills the space between roads with ETS2 terrain items in west–east rows (40 m, plus finer
rows down to 1 m for leftovers next to roads). Vertex offsets follow the grid across each
strip. The fill mask uses the real lanes of placed prefabs (nav curves from the `.ppd`).

How fill and road terrain fit together:
- Road terrain (up to 60 m per side) is the visible surface next to a road: flat for the first
  3 m, then blending into the grid. Narrow sides use a compressed profile so that their outer
  edge reaches the grid height (at most 45° from the flat strip). On the inside of tight bends
  each column ends just before it would cross the neighbouring one, instead of the whole side
  getting narrower (`OSM2ETS_NO_LOCALFOLD=1`: as before). Prefab lanes limit road terrain to 3 m
  around their centre; lane points up to 3 m behind a prefab node only count beyond the node line,
  otherwise the terrain was missing on the last metres before every prefab
  (`OSM2ETS_PREFAB_NOBOUND=1`: as before).
- The fill runs underneath. Under asphalt it stays at least 0.3 m, under road terrain 0.1 m
  below the surface actually written (both quad diagonals checked). Beyond the edge of road
  terrain it continues the edge with at most 0.7 slope up or down, so the edge meets the fill.
- Road terrain that would cover the carriageway of another road is lowered there until it is clear (off: `OSM2ETS_NO_TERRAIN_SETTLE=1`).
  At the common node of two road pieces with terrain of different width the lower of the two heights counts; before, a slit stood across
  the road there (off: `OSM2ETS_NO_TERRAIN_SEAMS=1`). A free edge that then hangs more than 0.3 m above the ground beside it is lowered onto
  it, up to 4.5 m and not at bridge ends (off: `OSM2ETS_NO_TERRAIN_EDGES=1`).
- Finally (`TerrainSkirts.cs`; off: `OSM2ETS_NO_SKIRTS=1`) every free terrain edge that still lies more than 0.3 m above the surface beside it –
  next to abutments, at prefabs, between two fill rows – gets a 1 : 1 slope down to the ground, in front of a carriageway as steep as needed
  (the asphalt of the rural road reaches 5 m to either side, 1 m more than the templates reckon; the fill stays below it that far, too);
  it fans out around corners, and slits without terrain up to 1.5 m wide are bridged. Terrain is visible only from above, so one looked
  through the map at such steps. Test area L1: 108 m instead of 5.6 km of edge with a step above 0.4 m.
  Edges whose step is nowhere higher than 2 m stay open: the short steep slopes stood out as dark wedges in the grass, the open step hardly
  does (`OSM2ETS_SKIRT_LOW`, 0 = close them all).
- Between two carriageways the road terrain runs as a ramp from one height to the other, but only where the other one really lies beyond. Where it
  lies to the side (two arms of a junction) and the ground differs from the carriageway by more than 0.8 m, the terrain follows the
  ground (off: `OSM2ETS_RAMP_ANYWHERE=1`); before, a pit remained there.
- The fill quads are coarse (up to 16 m); after placing them every quad is checked against the
  surface above and lowered where it would poke through. This includes the road surface of
  prefabs (around their lane centres, 0.3 m margin at junction prefabs): on slopes a quad between
  a high corner beside a junction and a low one under it otherwise lay above the asphalt.
- Next to prefabs (which have no road terrain of their own) every grid query has an embankment as
  lower bound: at lane height up to 5 m from the lane centre, then falling at 0.7. Where a prefab
  lies at least 3 m above a road next to it, that road's terrain runs as a straight ramp up to the
  prefab edge (not within an underpass). Before, e.g. the terrain next to the merge prefab in
  front of the A 70 bridge ended 3–4 m below the prefab.
- Underpasses (as in the SCS map): under a bridge that crosses a road of the network (or a
  prefab) at least 3 m higher, the terrain lies at the level of the lower road; from both
  bridge ends it falls as a slope (1 : 1.5, steeper if the span is short), beyond the deck edges
  as a cone. This is an upper limit applied to every grid query, so road terrain and fill follow
  it; embankments of at-grade roads and prefabs next to it stay. Below the bridge the terrain keeps 0.3 m below the deck as written
  (between nodes of different pitch it sags; off: `OSM2ETS_UNDERPASS_NODECK=1`). The slope quads of the road terrain get the
  stone material of the SCS map (token `175`). Bridges without a bridge body (see below) carry the
  railing `railing_01_ger` (token `mod_ger_3`) at the model edges – motorway carriageways only on
  the outer (right) side, as in the SCS map; other roads on both sides.

Findings from editor tests that shaped this (useful if you work on it):
- Terrain vertex offsets are **absolute** positions (row distances 1,1,1,2,6,6,10,10,10,20,40,50… m),
  not deltas. For road terrain they are measured from the **road centre** along the road.
- `QuadData.Cols`/`Rows` count **quads**; vertices run 0..Cols and 0..Rows (checked against the original SCS map). Leaving out the last column caused walls at every piece end.
- Road terrain offsets are in **world axes** relative to the start node, positions along the game's Hermite curve (as in the SCS map); this allows wide road terrain (60 m) that follows curves.
- After `Prefab.Attach`, node rotations must be reset without roll – otherwise the first
  road piece is twisted and its edge folds down (this caused the "broken" exits).

### Known issues

- Gaps (black areas in the editor) remain in narrow gores between ramp and main road and
  close to some prefabs; fill rows run west–east and cannot follow diagonal gaps exactly.
- Where a minor road is lowered under a motorway, the terrain beside it has no cut slope yet.
- Bridge bodies: every bridge gets an SCS bridge model per road type with deck, abutments and
  parapets (`bridge_bodies` in `mapping.jsonc`; then without `mod_ger_3`): `ger13` → `dlc_no_5`
  (`shared_2lanes_x_1way`), `ger16`/`ger17` → `dlc_no_4` (`shared_3lanes_x_1way`), both on the
  left with offset 0; `ger2` → `dlc_no_14` (`shared_hw_exit`) on the right; `ger4` → `dlc_balt_38` (`balt_road_1_minim_deep_01`, as in the SCS map) on the left; all others up to 11 m
  wide → `dlc_no_6` (`shared_simple`, also used by the SCS editor tutorial for its bridge). There the asphalt edge
  `ger_sh_as_15` (`edge`, 1 m) closes the gap between carriageway and parapet for `ger1` and `ger3`. Roads with a sidewalk
  get `143` (`shared_simple_sidewalk_3m`, `sidewalk`; dimensions only inferred from the name). Foot and cycle paths (`un11_sw`)
  use the same narrow bridge as `ger4`, with a 4.5 m wide asphalt surface without markings and traffic (`surface`), so that no gap remains beside
  the path. If no road passes under a bridge of up to 30 m (just a brook or ditch), or close beside another bridge, the path runs on
  unchanged, without a body, with railings at its edge (`open`). Side and
  offset are derived from the model dimensions (the parapets then lie 1.2–1.4 m outside the model
  edge), not checked in game. Whether the `dlc_no_` models belong to the base game is unverified;
  base-game models of the same size: `92`, `128`, `13`. Straight bridges become one road item;
  bridges with a crest or curve and bridges over 200 m stay several items. That the game puts no abutments at
  the item joints is inferred from the SCS map (there the same bodies span up to 14 items and 1.3 km), not checked in
  game. Without a body: bridges covered by an interchange prefab (see below). The deck is 1.6 m deep (`depth`); at
  least 4.5 m or `maxheight` remain below (see heights, step 5). The abutments are always square to the bridge – a railing follows the
  road and cannot be skewed. Where the lower road crosses at an angle, it shifts sideways towards
  the bridge edges (half the body width · cot α, `half_width`); the writer then lengthens the
  bridge at its ends (at most 15 m per end, keeping at least 8 m of embankment before/after) until
  the lower road has 3 m to the abutment at all four corners. Test area L1: 9 bridges, 61 m in
  total. The flat floor below is widened by the same shift; the slopes stay parallel to the
  abutments (and get steeper there).
- Pillars below bridges from 60 m on (`bridge_pillar`, position across the bridge per body in `pillar_at`): beside the lower roads with 1.5 m to
  their model edge, and more where a span would exceed 45 m; above 12 m height the long model `dlc_no_90` and 60 m. The wide bodies (`dlc_no_4`)
  get two side by side; where a track runs lengthwise below, only the one beside it. Models, position and spacing as in the SCS map: there
  bridges below 45 m have practically no pillars, from 60 m on about half of them do. The foot of `dlc_no_90` reaches 49 m down there; whether
  it meets the ground everywhere below the Lanzendorf viaduct (up to 50 m) is unverified.
- Narrow bridges (`ger4` and foot ways, `BridgeDecks.cs`): the parapet of the body `dlc_balt_38` is 0.65 m high, a railing would stand
  half inside it. The body therefore sits on a road item of its own, without traffic and hidden on the map, 0.47 m below
  the carriageway (`drop`); the carriageway only carries the railing `blkw_1` on both sides
  (`railing_bridge_01_mk_blkw`, `rail`; the SCS map uses it only in the West Balkans, whether it exists without that DLC
  is unverified). Pillars (`pillar`, `dlc_no_262` = "Pillar box 01 lowbase", as in the SCS map under this body): one on
  the outer side of the lower roads with 1 m to their model edge, more only where a span would exceed 40 m. They are
  items of their own because road models (tab "Model") are tied to the height of the road. All dimensions come from
  editor screenshots with the camera position solved from the road nodes (±2 cm).
- One body for both carriageways of a bridge pair (`bridge_body`: railing `dlc_it_8`,
  `/model2/railing/bridge/it_hw3_lanes_2m_offset_deep_it.pmd`, **Italia DLC**, offset towards the
  other carriageway by half the distance + 2 m as in the SCS map) is off since v89: under the
  two-lane pairs of the A 70 (lines 12–15 m apart, the model is about 44 m wide) it only fitted
  from one side. The line is commented out in `mapping.jsonc`.
- Railing offset (1 m outside the model edge) and the model width of `ger17` are estimates.
- Visible pieces next to the route: where a track or minor road runs close to the motorway at a
  clearly different height, the road terrains meet with steps (test area L1: 577 instead of 41
  edge points with a step above 1 m, 11 instead of 4 walls). The worst places (no 1 : 1.5 slope
  fits between the edges) are left out by the pipeline; the ways end open there (bridges plus 60 m
  before and after them stay).
- A way that OSM maps as a short tunnel under a road (up to 80 m) becomes an open underpass: the
  upper road gets a bridge section there (with railing). Longer tunnels stay tunnels without a
  portal (the road disappears into the terrain).
- Where a structure lies under the outer prefab of an interchange (widening or lane end), that
  prefab moves beyond the structure; a road with an extra lane (`ger17`) with bridge body runs in
  between. Where it lies under the inner prefab (split or merge), that prefab moves up to 30 m away
  from the structure to the other side of the OSM node (entry upstream, exit downstream) – in the
  test area the entry on the A 70 bridge at x = −3270, z = −3143: 15 m. If that is not possible
  (structure too close to the node, another structure on the other side, roads too short), the
  prefab stays on the structure: terrain open below, but no railing and no body. End pieces of
  the extra-lane road up to 5.5 m between prefab and bridge become part of the bridge – as a road
  of their own, their terrain stood as a narrow tongue next to the underpass.
- Along interchange prefabs on a slope the edge of the terrain is uneven (teeth of about 0.5 m): the fill rows run west–east, the prefab at an angle.
- Junctions without a prefab: road piece between two junctions too short, or angle more
  than 40° off T/X. There one pair of roads runs through, the others end with their end face at its carriageway edge (from 60° with
  its middle, flatter with the nearer corner; `OSM2ETS_ROAD_EDGE=0`: half their width before it, as in the past). Asphalt continues into
  asphalt there even if a gravel track lies straighter (`OSM2ETS_NO_KEEP_SURFACE=1`: by angle only), and a road continues into a road, not into
  a foot or cycle way. A road that branches off there at less than 40° runs out underneath the other carriageway (5 cm lower) instead of ending
  in front of it, cut off at an angle (off: `OSM2ETS_NO_FLAT_MERGE=1`).
- Node clusters at motorway triangles are not yet handled as a whole.
- **Overlap check:** only a bridge or tunnel may overlap another road surface. The writer
  reports every violation (`<input>.overlaps.geojson`). Pieces of the same road that lie closer
  together along the road than its width count as neighbours (densely placed points in curves are no
  violation, only real folding back); so do the pieces of a connected road that still lie inside the
  rough prefab outline in front of the prefab node. Road ends count as straight end faces, not as half circles.
- **Bounding volumes:** TruckLib only writes placeholders; the writer computes them itself (`Kdop.cs`, otherwise
  only the editor does with "Map → Recompute map"). Format as in editor maps: five axes x, y, z, (x+z)/2, (x−z)/2,
  the diagonals from the corners of the axis-aligned box. The box is generous on purpose (nodes, curve bulge,
  terrain via the quad corners or the terrain width, prefabs via the .ppd points, buildings and trees via their
  model dimensions). Checked with `osm2ets-writer kdopcheck --map <map recomputed in the editor> --prefab-dir <dir>`:
  for the editor maps acker, wald, feldwege, autobahnauffahrt, ortsschild and for osm_l1o (36,274 items,
  recomputed in the editor) every editor box lies inside ours; on average roads 7×, terrain 3× the area. Whether
  the game loads the map correctly without the editor step has not been checked in game yet.

## Requirements

- Python ≥ 3.10
- .NET 10 SDK (TruckLib 0.5.1 targets .NET 10). On Ubuntu 24.04-based systems
  `dotnet-sdk-10.0` is in the package sources (`sudo apt install dotnet-sdk-10.0`).
- ETS2 **1.59–1.61**: TruckLib 0.5.1 writes map format 907 only. After a game update
  with a new map format, a new TruckLib version is required.
- Optional: `osmium-tool` to cut large OSM files, `rasterio` for terrain models.

## Installation

```sh
python3 -m venv .venv && . .venv/bin/activate
pip install .              # or: pip install '.[dem,test]'
dotnet build writer/Osm2Ets.Writer -c Release
```

## Workflow

### 1. Get and cut OSM data

Country and state extracts are available e.g. from Geofabrik (download.geofabrik.de).
Start with a small extract:

```sh
osmium extract -s smart -b 11.48,50.02,11.62,50.06 bayern-latest.osm.pbf -o test.osm.pbf
```

`-s smart` keeps forests, fields and water at the edge complete. Downloads via Overpass ("map") or JOSM and extracts without this
option contain only those ways of such multipolygons that touch the extract. An area that only lacks inner rings far outside is
assembled by osm2ets from what is there; if part of the outer ring is missing, the area is left out with a warning.

### 2. Build the intermediate format

```sh
osm2ets build -i test.osm.pbf -o build/test --lod L1 \
    [--bbox minLon,minLat,maxLon,maxLat] [--dem terrain.tif …] [--dtm dgm.tif …] [--scale 1] [--origin lon,lat]
```

Output: `roads.ets.json`, `roads.geojson` and `roads.report.txt`. The GeoJSON file shows
exactly the geometry that goes into the game, split into runs of equal attributes –
colour it in QGIS by `role` (`core` = core network, `link` = ramp, `connector` =
connecting road) or by `bridge`/`tunnel`. Among other things the report lists the
largest positional deviation from OSM and all grade-separated crossings with too little
clearance.

Elevation model: e.g. the free Copernicus DEM GLO-30 tiles (1° × 1°, GeoTIFF). Attribution
is required for distributed maps (see the Copernicus licence). GLO-30 is a surface model
(DSM): forest and buildings raise it by several metres, which the pipeline only partly
compensates (low percentile, strong smoothing) – terraces, embankments and narrow valleys are
lost on the way. A bare-earth model (DTM) is better; in Bavaria the DGM1 of the Bavarian
surveying administration (1 m, free under CC BY 4.0):

```sh
osm2ets dgm-bayern -i test.osm.pbf -o dgm_bayern.tif        # --res 2 (default), --margin 1000
osm2ets build -i test.osm.pbf -o build/test --lod L1 --dem dgm_bayern.tif
```

`dgm-bayern` determines the 1 km tiles (EPSG:25832, name = easting/northing in km, e.g.
`681_5542.tif`) for the extent from the OSM file header (or `--bbox`) plus a margin, downloads
missing ones from `download1.bayernwolke.de` into a cache folder (`<out>.kacheln`, existing
tiles are not downloaded again), mosaics them, averages to `--res` metres and writes a GeoTIFF
tagged `OSM2ETS_DEM_KIND=dtm`. Needs internet access and `rasterio`; there are no tiles outside
Bavaria (they stay empty). For the Bayreuth-Nord test area that is 182 tiles with a 1000 m
margin (132 with `--margin 500`).

`build` recognises a DTM by the tag or via `--dtm file` and filters it only lightly: roads
without the low percentile (smoothing only), terrain grid Gaussian 8 m (`dtm_terrain_sigma_m`)
instead of a 60 m percentile and 40 m Gaussian. Rasters finer than 2 m are averaged on read.
Several models (`--dem`/`--dtm` repeated) apply in the given order: at each point the first
source with data, blending softly into the next over `dem_blend_m` (300 m) at its edge (state
border, gap, end of file) – e.g. `--dem dgm_bayern.tif --dem glo30.tif`. Attribution for
distributed maps: "Datenquelle: Bayerische Vermessungsverwaltung – www.geodaten.bayern.de",
licence CC BY 4.0, modified (averaged, smoothed).

### 3. Choose road types

```sh
writer/Osm2Ets.Writer/bin/Release/net10.0/osm2ets-writer looks --game "<ETS2 game folder>" --filter ger
```

lists the road types (`road_look`) from the game's `.scs` archives. Enter the matching
names in `writer/Osm2Ets.Writer/mapping.jsonc`. One-way roads (e.g. every motorway
carriageway) are written in driving direction, i.e. from the red to the green node.

### 4. Write the map

```sh
osm2ets-writer write --input build/test/roads.ets.json \
    --out "<ETS2 user folder>/mod/user_map/map" --name osm_test --verify \
    [--game "<ETS2 game folder>" | --prefab-dir <folder with extracted .ppd files>]
```

User folder per the TruckLib docs on Windows `Documents\Euro Truck Simulator 2`. Under
Proton (Linux) it is inside the Wine prefix:
`steamapps/compatdata/227300/pfx/drive_c/users/steamuser/Documents/Euro Truck Simulator 2`.
The writer creates an empty `.layer` file per sector – the SCS wiki lists five required
files per sector, TruckLib writes `.layer` only when needed.

Exit codes: 0 = everything written, 1 = written but roads skipped (warnings),
2 = usage/input error, 3 = `--verify` failed, 4 = nothing written.

Steps 2 and 4 in one go: `scripts/build_map.sh test.osm.pbf osm_test --lod L1`.

`osm2ets-writer info --map <map.mbd>` shows item counts and the steepest road pieces. `OSM2ETS_TIME=1` prints the running time per stage.

### 5. Open and test in the editor

Per the SCS modding wiki: start the game with the launch option `-edit osm_test`
(optionally `-noworkshop`) and drive with **Run Map**. The writer computes the bounding volumes itself;
**Map → Recompute map** is no longer needed but does no harm. Alternatively use the console command
`preview osm_test` in the normal game.

Start point for Run Map: middle of the longest motorway carriageway, not on a bridge.

## Detail levels (profile `de`)

Each level contains the previous one. What counts is the OSM class (`highway=*`), not the
number in the `ref` tag.

| Level | Core network (with ramps) |
|---|---|
| L1 | motorway, trunk (+ motorway_link, trunk_link) |
| L2 | + primary (+ primary_link), mostly federal roads |
| L3 | + secondary (+ secondary_link), mostly state roads |
| L4 | + tertiary (+ tertiary_link), mostly district roads |
| L5 | + all other ways: unclassified, residential, living_street, service (incl. parking aisles, driveways), road, track, path, footway, cycleway, bridleway, pedestrian |

Ramps are only included if they touch the core network.

In addition, in every level (`extras` and `industry` in the profile):

1. **Industrial and commercial areas, companies** at most 300 m (along the road) from a
   junction or exit of the network. A reached area is included as a whole, with all roads
   inside it. No access starts on motorways or expressways themselves, only at ramp ends –
   so a company next to the motorway without a nearby exit does not pull in kilometres of
   roads. Targets: `landuse=industrial|commercial|retail|quarry|farmyard|port`,
   `industrial=*`, `man_made=works`, `building=warehouse|industrial`, `craft=*`,
   `office=company`. **Petrol stations, service areas and truck parking**
   (`amenity=fuel`, `highway=services|rest_area`, `amenity=parking` with
   `hgv=yes|designated`) are connected the same way, but also directly from the motorway
   carriageway and through all entries and exits, so the loop stays drivable.
   **Company areas** (`landuse=commercial|industrial|retail` as a closed way with at least one
   building that is not a house or outbuilding) up to `industry.company_max_m` (1000 m by road, also
   over accesses already connected) from the route are included with their access and written to the
   intermediate format with names, brands, category tags (`shop`, `industrial`, `craft`, `office`,
   `man_made`, `product`, `amenity`, `building`) and company buildings (`companies[]`); the writer
   places a depot there (see below). In an estate with several named company buildings of at least
   `industry.company_site_m2` (1500 m² footprint, 0 = off) each of them gets a site of its own: 50 m around the
   building, at most halfway to other buildings, not across public streets; at most `industry.company_sites_max`
   (4) per estate, the largest first. Furniture stores and foundries, whose building the writer replaces with a depot that has a
   house of its own (`industry.company_far_kinds`: OSM keys or name), may be up to `industry.company_far_m` (2000 m by road, 0 = off) away
   if they can be seen from the route: building of at least `industry.company_far_m2` (4000 m²), at most `industry.company_far_near_m`
   (300 m) beside it. If no other road leads in, the aisle around their building (`service=parking_aisle` beside the car parks) counts as the
   access, with its piece up to the next road.
2. **Short links within the level**: a path over other roads, at most 500 m long, that
   connects two roads of the level – e.g. the piece of federal road between two motorway
   ramps in L1. Loops attached to a motorway or expressway carriageway at both ends are
   rest areas and always count, up to 1.5 km. Other loops on the same road (e.g. village
   streets) only count if the path through the network is at least 1.5 times as long.
3. **Emergency escape lanes** (`highway=escape`) directly next to the route.
4. **Road ends continued**: where the selection ends but the road continues in OSM, the
   adjoining roads are included for 50 m (game metres), going straight on at further
   junctions. The road then ends open (`extras.end_extension_m`).
5. **Visible pieces** (role `visible`): roads of higher levels that can be seen from the route –
   so that e.g. in L1 the way a motorway bridge crosses lies under it, instead of a railing on
   flat ground. Higher levels continue these roads.
   - If such a road crosses a road of the level grade-separated (under a bridge, on a bridge
     above, through a tunnel), 200 m on both sides of the crossing are included
     (`extras.visible_crossing_m`), going straight on at junctions.
   - Sections at most 60 m next to a road of the level (`extras.visible_near_m`): parallel ways,
     branches at nodes of the network. Gaps up to 40 m are closed, isolated remains below 30 m
     dropped, as are sections so much higher or lower that no 1 : 1.5 slope fits in between –
     except around a grade-separated crossing (30 m along the way, 30 m / sin α at a skewed
     crossing), at bridges including 60 m before and after, beside and below bridges of the level (ways in the valley), and for
     gaps up to 40 m within a piece or before a node with further pieces (otherwise e.g. 16 m of the St 2183 next to the
     A 70 bridge or a junction went missing); up to 80 m where a 1 : 1 slope is enough, up to 160 m and also at a free end where 1 : 1.25 is.
     Where the way runs
     almost parallel (≤ 30°) to a road of a higher class and at most 3 m higher or lower, at least
     3 m of distance count: the writer leads it in a wider arc there (otherwise 40 m of the
     Fuhrmannshöhe next to the Bindlacher Berg ramp, only 1.3 m higher, went missing). Whole edges stay
     even when short: they connect two nodes (e.g. 6 m of track between a bridge end and a
     junction).
   - Open ends continue as long as they can be seen from a drivable road of the level
     (`extras.visible_sight_m`, default 300 m sight distance, 0 = off): line of sight from 2.5 m above the road, blocked
     by terrain, OSM buildings and forest (more than 10 m below the treetops, 15 m above the ground). Hidden gaps up to 40 m are bridged; at nodes it goes straight on, otherwise
     into all branches, at most four times the sight distance. The same holds for foot and cycle ways. Roads (no tracks, service roads or foot ways) go on while they can be seen from `extras.visible_sight_far_m` (400 m), so that a road beside the motorway does not end because its distance changes by a few metres. Of a roundabout in sight, the whole ring and the first 80 m of all its roads belong to the map (`extras.visible_round_arm_m`). Where the terrain is too steep the end stays open. Needs
     a terrain model. What counts is the terrain of the map (smoothed, and next to roads fitted to their height, `terrain.map_surface`), not the raw
     elevation model: a narrow bank beside the motorway, for instance, does not exist there and so hides nothing. On bridges the eye sits above the deck.
   - In addition, all roads, tracks, foot and cycle ways that can be seen from that distance, even if no part of them lies within
     `visible_near_m` (`extras.visible_stretch_m`, default 50 m, 0 = off): the residential street 70 m beside the motorway with
     its access roads, branches of shown ways, loops around halls. Checked every 10 m. Free-standing pieces of which less than
     `visible_stretch_m` can be seen are dropped. Where the level cuts off a road 50 m after the last junction
     (`end_extension_m`), it goes on as a visible piece. Only ways on company areas keep to the 60 m if they have
     an access road (the writer builds depot and yard there).
   - A drivable road that goes on as a visible piece is two roads with a common node in the intermediate format (`osm_node`,
     negative at a cut). Depots and garage only look for drivable ones; after that the writer joins the two and drops
     the cut point if it lies on the straight line between its neighbours.
   - If only a paved road and a gravel track branching off remain at a node, 60 m of the road going straight on are added
     (`extras.visible_through_m`, 0 = off), so that the writer can build a junction instead of the road bending into the track.
     The same where only two roads of the same kind remain that bend by more than 60° there, and where three meet of which no two lie opposite each other.
   - Hidden gaps of a road up to 150 m are included (`extras.visible_join_m`, 0 = off; not for tracks and foot ways): if it disappears behind houses
     and a shown piece or a shown road follows, it runs through, straight on at nodes. That way the junction at the other end has all its arms.
     An access road branching off does not count as the continuation, and a closed gap can be the target of the next one.
   - Where a piece ends in the middle of a way because the rest is hidden and at most 100 m are missing to the next node, the rest belongs to it
     (`extras.visible_round_m`, 0 = off). The same goes for a hidden gap of that length between two pieces of one way.
   - Closed roads and tracks (`access=no|private`) and parking aisles away from car parks that can be seen are included as well, without becoming
     drivable (`extras.visible_closed`, `false` = off). On company areas only next to the route. Left out are loops under 120 m around a house and
     ways at a petrol station or within 40 m of it: the writer replaces them by its prefab and needs the road in front for the access.
     If one ends open next to a way of the map, an ordinary way of up to 50 m between them (`extras.visible_link_m`) is included, too, such as the
     entry from a gate to the road: it goes on behind a crossing foot way up to the carriageway, and the piece behind the gate stays even if it
     is shorter than 15 m.
     Hidden closed ways between two shown ones are filled in up to 150 m (`extras.visible_join_m`), also across several OSM ways.
   - A driveway that continues a service road of the map straight on at its corner is joined to it there, so that the writer can build a junction.
   - Gaps in the network up to 50 m are closed (`extras.visible_link_m`, 0 = off): a piece that ends that close to a node
     which already has a road continues to it, e.g. the last 10 m of an asphalt track up to the main road. The same holds where exactly one foot
     or cycle way ends at the node: the short piece of track carries it on to the next way.
   - A path of up to 10 m from one track to another becomes a track itself. Where the two tracks run nearly parallel, the one farther from the
     drivable roads moves away at that point until 24 game metres lie between them, room for two junctions; side tracks on that side move along.
   - Classes: everything L5 shows (`extras.visible_highway`). At motorway carriageways the pieces
     end 15 m before (no at-grade junction). In the game: road type as usual, but not on the
     map/GPS, GPS avoids; AI traffic as usual (`visible` in `mapping.jsonc`).
   - Driveways (`service=driveway`) at most 150 m next to a drivable road of the level (up to 300 m if at least 40 m long and attached to a road of the map)
     (`extras.visible_driveway_m`, 0 = off; driveways up to 90 m that link a service road of the map to a street become
     ordinary roads) are a separate list `driveways[]` in the intermediate format, not part
     of the road network. The writer builds only the parts that can be seen
     from a drivable road (eye 2.5 m above the road; terrain, houses and forest hide), as a narrow way without
     traffic, not on the map or GPS; with an unpaved `surface` as a gravel way. They reach under the road edge and
     end before houses, car parks and company depots. If their road is missing in the level, the end stays open.
     Needs a terrain model; `OSM2ETS_NO_DRIVEWAYS=1` disables this.
     Where there is room they get a junction: the writer splits the road (or the other driveway) at the branch and
     places the matching T prefab, with at least 13 m per arm, 31 m next to a junction of a main road. If that does
     not fit but a side road joins on the opposite side at most 25 m away, the driveway becomes the fourth arm of that
     junction. Otherwise it ends at the road edge as above. `OSM2ETS_NO_DRIVEWAY_JUNCTIONS=1` disables only the junctions.
     If the road opposite is only a visible piece (residential or minor road without lane tags), it is built just as narrow (`narrow`
     in `mapping.jsonc`) so that the small junction `mod_ger_46` fits. Where a narrow road (`ger4`) otherwise meets a wide
     junction arm and is at least 35 m long, the 20 m transition `ch_4203b` goes in between
     (`OSM2ETS_NO_MINIM_TRANS=1` disables it). This also applies to the side arm of T junctions into 2+1 roads if the
     service road is at least 70 m long; shorter ones and car park entrances are built as wide as the arm.
   - Residential and minor roads (`residential`, `living_street`, `unclassified`, `road`) that are only visible pieces and have neither two lanes nor
     lane markings nor more than 5.5 m `width` in OSM are built narrow (`narrow`: `ger4`, 5 m without markings) instead of 10 m wide. That way the
     small junctions (`mod_ger_42`, `ger_14006`) fit where two nodes lie close together or houses stand beside them. Decided per OSM way; next to
     company areas they stay wide (off: `OSM2ETS_NO_NARROW_MINOR=1`).

6. **Railways** (role `rail`, in every level): like the visible pieces, only sections that can be
   seen from the route – at most 300 m next to a road of the level (core and ramps, not access
   roads or visible pieces; `railway.near_m`) and 300 m on both sides of a grade-separated crossing
   with it (`railway.crossing_m`). Gaps up to 300 m are closed, free-standing pieces under 200 m
   are dropped. Disused tracks (`railway=disused`, `railway.kinds`; with `service=*` too) are added beside every drivable road of the map from 40 m of
   length on: `blke31` without trains. The writer plans roads and junctions without them (`OldRails.cs`). Where there is room it builds a level
   crossing without barriers; between two T-junctions these move apart by up to 6 m each and the track by up to 8 m to the middle. Otherwise it stops at the carriageway; it passes under bridges. Dismantled ones (`abandoned`, `razed`) are left out. Otherwise only `railway=rail` without `service=*` (sidings, spurs and yards would need switch
   prefabs). Passing loops (`service=siding`) are added
   where they lie within 8 m of a shown track (`railway.sidings`): at its height, without trains (`blke31` "rail blke temp"), both running into
   each other at the switch. Tracks form their own network without connection to the roads; in the intermediate
   format they run as the pseudo class `highway=railway` with the number of tracks (`tracks`) as
   `lanes`. Heights: smoothing window 400 m, at most 2.5 % grade (also at structures and underpasses;
   `railway.smoothing_window_m`, `railway.max_grade`); railway bridges are not raised across the
   board, under a motorway the track is lowered, under other roads the road is raised, over a road
   (not a motorway) the road is lowered. In the game: SCS templates `blke34` "rail blke AI 01 tmpl"
   (one track) or `blke33` "rail blke double AI 01 tmpl" (`tracks` ≥ 2) with AI trains, not on the
   map/GPS. Limits:
   - Single-track templates have one lane only: AI trains run in line direction (following
     `railway:preferred_direction`, otherwise the OSM direction).
   - Lanes without overhead wire: diesel trains only; osm2ets places no overhead wires.
   - **Level crossings** (at visible pieces too; off: `OSM2ETS_NO_LEVELCROSSINGS=1`): prefab by number of tracks and angle –
     one track square `at_2i04h` or 60° skewed `ch_2y00a`, two tracks square `ger_2i03j` or 45° skewed `2i039`/`ger_2i03l`
     (mirrored). On narrow roads (`ger4`) the 4.8 m wide `un_14083` (one track, square), on visible pieces without `crossing:barrier` the shorter `blkw_1401b` without stop lines and barriers, with a saltire by `crossing:saltire`; with two tracks or a skewed track the
     wide one with the transition `ch_4203b` on both sides if there are 25 m of road up to the next junction, otherwise 35 m. It brings its own barriers and lights and moves them (except with `crossing:barrier=no`); for the narrow one `def/world/semaphore_model.osm2ets.sii` adds the German barrier of the game. Where the road has a sidewalk, the corners on that side get it too ("sidewalk", `ger_sw_a`; not on `ch_2y00a` and the narrow ones, the game has none there). Road and track share a deviation of up to 32° from the prefab. Two single
     tracks up to 9 m apart get the double-track prefab; they end at it unconnected (a node holds one road only), so trains do not
     run across. No prefab at farm tracks, one-way roads, roads with more than two lanes, from three tracks on, at sharper angles or too
     close to a junction or bridge: there the track stays interrupted 15 m on both sides at drivable roads
     (`railway.level_crossing_gap_m`), at visible pieces it runs through. At switches
     between lines only the straightest pair runs through.
   - **Platforms** (`railway=platform`, `railway.platforms`; area, multipolygon or line, not underground): if one lies within 4 m of a track that is shown
     anyway at most 300 m further along, the track runs on along it and up to 30 m beyond, before the next level crossing only up to 15 m from
     the road; passing loops come along. Platforms without a shown track are left out. How they are built: see "Platforms".
     Foot and cycle ways that end at most 1.5 m beside its outline are included up to the next way of the map (at most 150 m): a platform is not a
     node of the road network, so its access looks like a dead end otherwise.
   - Model widths (5 m and 11 m) estimated, shoulder edge `shldr_rail` not set; whether AI trains
     disappear cleanly at the open track ends is untested.
   - Farm tracks and footpaths are never pushed across a railway track to its other side.

7. **Buildings** (in every level): `building=*` up to 300 m next to core and ramps of the level
   (`buildings.near_m`), each as one SCS model – see "Buildings (SCS models)".

L5 adds all ways. Ways without truck traffic get their own flags in the game
(`mapping.jsonc`):

| Way | ETS2 road type | Flags |
|---|---|---|
| `track` (farm/forest track) | `blke27` "blke road 1 dirt minim tmpl", look 2_blke/no_lanes (as in the SCS map in Germany) | secret road, GPS avoids, no AI traffic |
| `track`, paved (`surface` asphalt/concrete/paved) | `ger4` (just under 5 m), wider ones (`lanes` > 1, `width` > 5 m) `ger3` (10 m); one-way `ger5` | as above, one-way with AI traffic |
| `path`, `footway`, `cycleway`, `bridleway`, `pedestrian` | `un11_sw` "un sidewalk road" (3 m) | not on map/GPS, GPS avoids, no AI traffic |
| the same as a trodden path (`informal=yes` without a paved `surface`, or `surface` = `ground`, `dirt`, `earth`, `mud`, `grass`; not on bridges or in tunnels) | `look29` "narrow way walkers" (1.2 m), road material 32 (earth) | as footways |
| `service` = `parking_aisle`, `driveway`, `drive-through`, `emergency_access` | `ger4` "ger road 1 minim" | as footways |
| other `service` ways | `ger4`, wider ones (`lanes` > 1, `width` > 5 m, short rest area access) `ger1` | as roads |
| anything with `access=private`/`no` (no motor vehicle exception), e.g. company premises | usual type | secret road (on the map once driven), not in GPS, no AI traffic (`restricted`) |

Two-way service roads have no lane markings (variant `no_lanes`). The writer sets no additional parts (`parking_at`, `parking_de`) on any road.

The writer places no junction prefabs on tracks, foot and cycle paths or parking aisles.
Exception: the start of an aisle that leads from a road into a car park (also through a `service=driveway` that ends at the aisle, and to a car park beside it) is built as its entrance (`service: parking_entry`), with a
junction. An aisle that comes in from a road at both ends gets two entrances; of two, one at a track or one that leaves its road at
less than 45° is left out. The aisle may consist of several ways in OSM (for example with a bridge over the ditch in front of the car park).
The entrance stays beside a depot. With `surface=gravel` or another unpaved surface it is a gravel road behind the junction. The road ends just behind the edge of the car park, the rest is its asphalt; if the aisle branches off a driveway right at the car
park, there is no piece of road at all. If the aisle is closed (`access=private|no`) or has no node on the car park, its entrance is only visible: from the end with the longer way to the car park (at
most 150 m), and unless another service road of the map runs beside it. The next car park reached over the aisles of such a one is included as well.
If its other end leads to a road too, there is a second entrance; within 25 m of a junction it only reaches the kerb (`service: parking_kerb`).
The model width of `ger4` and `blke27` (4.5 m) is estimated, not measured. Never included:
steps, construction, proposed roads, raceways, busways; in L1–L4 also parking aisles,
driveways and ways without motor vehicle access.

The former mechanism "connecting roads up to the next junction" (`connectors.depth`) can
still be configured in a profile, but is off in profile `de`.

## Scale and coordinates

- Projection `EPSG:25832` (ETRS89/UTM 32N), fixed origin = centre of Germany (override
  with `--origin`). Separately generated areas therefore fit together later.
- Game axes: x = east, z = south (north = −z), y = height; sectors 4 × 4 km.
- The report states the largest coordinate magnitude and the float32 resolution there
  (test area near Bayreuth: ~130 km from the origin → ~8 mm). Whether the engine stays
  clean at several hundred kilometres is unknown.
- `--scale N` scales positions; heights by default the same (grades are preserved).
  Bridge heights and ramps are in game metres, because vehicles are always 1:1.
  **At 1:19 interchanges no longer fit geometrically** (ramps too short); the report
  flags this as crossings with too little clearance. Pieces below 1.25 game metres are
  also dropped (at 1:19 everything below ~24 m in reality). Scaled maps would need a
  generalisation step that does not exist yet.

## Heights, bridges, tunnels (heuristic)

Computed on a shared graph of all roads; at an OSM node all roads have the same height.

1. Terrain along the road from the elevation model (`--dem`/`--dtm`, GeoTIFF/VRT): for surface
   models a ground-biased percentile (25 %), then smoothed (bare-earth models smoothing only) (120 m; motorway 200 m, trunk 180 m, ramps 140 m;
   bridges are bridged over so their ends are not pulled into the valley). Grade at most
   `terrain_max_grade` (6 %), on residential, minor and service roads `terrain_max_grade_minor` (10 %), on tracks, foot and cycle
   ways `terrain_max_grade_track` (15 %). Heights are settled in turn: motorways, trunk roads and rails first, then ramps and
   primary to tertiary roads, then minor roads, tracks and paths last. Each group joins the ones already settled and does not
   pull them along – a chain of tracks down into the valley had pulled the A 9 up to 8.7 m below the terrain.
   Without a model everything is at height 0. Lanes of rest areas follow a bare-earth
   model with a 30 m window (their ramps 60 m) and decide the height of their nodes; there is no level junction area there.
2. Parallel carriageways of motorways/trunk roads within 25 m are tied to the same height
   (no step in the median).
3. Bridges of at least `min_bridge_length_m` (8 m) that do not cross a road of the network (e.g. over a stream) stay at the
   height of their banks if there is a terrain model. Without one they are raised by `bridge_clearance_m × layer` (6.0 m) –
   except motorway/trunk bridges; the lift falls off at no more than `max_ramp_grade` (5 %). Bridges over a road of the
   network are only raised as far as step 5 requires.
4. Each structure is interpolated as a whole between its abutments or portals.
5. Headroom: under every bridge at least **4.5 m** are clear. If the lower road has `maxheight` (or `maxheight:physical`) in
   OSM, that value applies; `default` and the like count as no value.
   - Measured from the bottom of the structure (1.6 m below the carriageway) and over the whole overlap: the lower carriageway
     with both edges under the full structure width, using the actual height profiles of both roads. A way rising right behind
     the bridge otherwise had 4.4 m in the middle and 2.8 m at the edge. Each road gets 2 m more width for the axis offset in
     the writer, plus 0.3 m reserve; with a terrain model another 0.2 m when raising or lowering, for the grade limits applied
     afterwards.
   - A short tunnel (up to 80 m) below a road of the map is the same underpass. A junction right in front of its portal goes
     down with it, including its level area.
   - Foot and cycle ways under a bridge (nobody drives through), longer tunnels and crossings without a structure only need
     6.0 m between the carriageways, measured at the axis.
   - A tunnel below is lowered, and so is a minor road under a motorway/trunk road (the motorway stays on the terrain, as in
     reality, e.g. B 85 under A 70); otherwise the upper road is raised. After the grade limits it is checked again and any
     shortfall corrected at the crossing; crossing points then only move away from the other road.
   - The writer measures again at the end (`Headroom.cs`): it computes both roads as the curve the game draws through their
     points and lowers the lower one where a junction prefab, a curve or a spread steep piece had raised it. What cannot be
     lowered because of a junction or road end under the bridge is reported as a warning with place and height
     (off: `OSM2ETS_NO_HEADROOM=1`).

This is an approximation from OSM tags, not a survey.

## Intermediate format (`osm2ets/intermediate`, version 1)

- `roads[]`: `points` (game coordinates), `runs` (attribute runs: `highway`, `role`,
  `oneway`, `lanes`, `bridge`, `tunnel`, `layer`, `ref`, `maxspeed`, `maxheight` in m, `markings` = lane markings yes/no or null,
  `overtaking` = `no` or null, `roundabout` = true or null, `osm_ways`),
  `start`/`end` (OSM node or `cut` at the boundary). Tracks: `highway` = `railway`, `role` =
  `rail`, `lanes` = number of tracks.
- `buildings[]`: `osm` (e.g. `w123`, `r45`), `building`, `kind`, `landuse`, `center` [x, z],
  `length`/`width` (smallest enclosing rectangle), `angle` (direction of the long side in degrees,
  x-z plane), `area`, `fill` (footprint / rectangle), `height`, `levels`, `street` (unit vector
  [x, z] to the nearest street, or null). Pieces of a split building have a number after `osm` (`w123/0`).
- `forests[]`, `landcover[]`, `water[]`: areas with `osm`, `leaf` or `kind` and the rings `outer`/`inner`
  [x, z] (land cover with rows also `angle`, fields `crop`); `trees[]` (`pos`, `leaf`, `genus`, `height`) and `tree_rows[]` (`points`) – see the sections
  on forests, terrain material and water. `waterways[]`: watercourses with `osm`, `kind`, `name`, `width` and
  `points` [x, z] (see Watercourses).
- `companies[]`: company areas with `osm_way`, `landuse`, `points` [x, z] (outer ring), `names` (name/brand/operator
  of the area, then of the buildings and points inside), `named[]` (the same names per object: `brand`/`name`/
  `operator`, `source` = `area`|`building`|`poi`, the object's `tags`), `tags` (category key → values,
  `;`-separated), `reach_m` (length of the access) and `buildings[]` (`center`, `area`, `building`) – see Companies.
- `car_parks[]`: ground-level car parks on those areas, with an entrance of the map, with an aisle that begins at a road of the map, or beside a visible aisle (within 5 m for 10 m), with `osm_way`, `company` (OSM way of the company area),
  `points` [x, z], `surface`, `access`, `parking` (bays beside a road only: `street_side` …), `aisles` [x, z] – see Car parks on company areas.
- `rest_areas[]`: rest areas with `osm_way`, `name`, `points` [x, z], `parking[]` (`osm_way`, `points`, `hgv`, `capacity`, `capacity_hgv`,
  `surface`) and `furniture[]` (`osm_node`, `kind` = `picnic_table`|`bench`, `position` [x, z]) – see Rest areas.
- `signs`: signage from OSM (positions [x, z]): `priority[]` (`traffic_sign=DE:301`), `right_of_way[]` (`highway=give_way|stop`: `osm`, `kind`, `position`, `heading` = travel
  direction or null, `ways`), `motorway_exits[]` (ramps branching off: `osm`, `ref[]`, `name[]`, `position`, `arriving`/`leaving` = OSM ways),
  `destinations[]` (`way`, `start`, `end`, `forward`/`backward`/`leaving` with `to`, `ref`, `colour`, `symbol`, `lanes[]`), `distance_signs[]`
  and `sign_posts[]` – see Signs at junctions and exits.
- `turn_restrictions[]`: OSM relations `type=restriction` with a node as `via` whose ways are in the map: `osm`, `kind` (`restriction:hgv`, otherwise `restriction`), `node`,
  `from[]` and `to[]` (OSM ways). Left out: `except=hgv` and conditional ones.
- `street_items[]`: roadside objects with `osm`, `kind`, `position` [x, z], `bearing` (OSM `direction` in degrees or null), `shelter`,
  `shelter_position`, `bench`, `bin` and `timetable` for bus stops, `materials` for containers – see Roadside objects.
- `gates[]`: gates and lift gates (`barrier=gate`, `lift_gate`, `full-height_turnstile`) with `osm`, `kind`, `position` [x, z].
- `pitches[]`: football pitches and helipads (`sport=soccer`, `aeroway=helipad`) with `osm`, `kind` (`soccer`, `helipad`), `center` [x, z],
  `length`/`width`, `angle`; `loading_docks[]`: loading docks (`amenity=loading_dock` on the wall of a building) with `osm`, `building`, `position`
  [x, z] and `out` (unit vector away from the wall) – see Pitches, helipads and loading docks.
- `platforms[]`: platforms beside the tracks of the map (`railway=platform`) with `osm`, `ref`, `height` (m above the rail or null), `surface`,
  `shelter`, `bench`, `bin`, `lit` and `ring` (outline, points [x, z]) – see Platforms.
- `level_crossings[]`: level crossings (`railway=level_crossing`) with `osm`, `position` [x, z], `barrier` (`crossing:barrier` or null), `light` and `saltire`.
- `walls[]`: walls and fences (`barrier=wall`, `retaining_wall`, `fence`) with `osm`, `barrier`, `wall` (`fence_type` for fences), `material`, `height` (m), `layer`, `points` [x, z].
- `turn_arrows[]`: OSM ways of the map with `turn:lanes`: `way`, `points` [x, z], `forward`/`backward` (the directions of each lane, from the
  left) – see Lane markings.
- `driveways[]`: driveways near the route with `osm_way`, `points` [x, z], `surface`, `far` (more than 150 m away) – see Visible pieces.
- `junctions[]`: nodes with all adjoining road ends and their directions.
- `qa.low_clearance_crossings`: grade-separated crossings with < 4.5 m clearance.

## Tests

```sh
python3 -m pytest                                   # 164 tests, synthetic networks
OSM2ETS_REAL_EXTRACT=north-bayreuth.osm.gz python3 -m pytest -k real
dotnet run --project writer/Osm2Ets.Writer.Tests    # 160 writer tests: mapping, validation, save/load, connections, prefabs, terrain, buildings, water, watercourses, companies, company yards, storage, car parks, real company names, garages, routes, bounding volumes
dotnet run --project writer/Osm2Ets.Writer.Tests -- Firmenhof   # only tests with this text in their (German) name
```

The real extract is the OSM test file `core/files/north-bayreuth.osm.gz` from the
GraphHopper repository (A 9, A 70, B 85).

Note on TruckLib 0.5.1: when appending, no sector is registered for the midpoint of the
new piece, and `Map.Save` only writes registered sectors. A piece whose midpoint lies in
a sector without nodes would otherwise be silently lost on save. The writer registers
these sectors itself; a regression test covers this.

## Prefabs (interchanges and junctions)

With `--game <ETS2 game folder>` (or extracted `.ppd` files in `--prefab-dir`) the writer
places SCS prefabs. Game files are only read, never bundled. Single files can be copied
from the `.scs` archives with `osm2ets-writer extract --game … --paths list.txt --out …`.

- Exit: widening 2→3 + split 3→2+1; entry mirrored. The second prefab takes its direction
  from the joint of the first. Opposite exit/entry pairs are moved apart to ≥ 19 m.
- If a bridge or tunnel lies under the outer prefab (widening or lane end), that prefab moves
  beyond the structure and a road of type `ger17` ("ger hw2 ext one lane tmpl", 2 lanes plus the
  extra lane) runs over the structure between the two prefabs – as in the SCS map. A prefab is
  solid ground: on a bridge over a road the terrain underneath rose to the deck. A structure
  under the inner prefab (split/join) is still covered by it.
  Ramp points closer to the main road than the prefab's ramp node are dropped (otherwise
  the ramp swings back across the main road). Road terrain is cleared only on the gore side.
- Junctions: T/X (`ger_r1_x_r1_*_narrow_tmpl`), four-lane variants, forks/splits (single-lane
  one-way roads: `ger_road_1_one_way_joint_short(_mirrored)`, matching "ger road 1 one way";
  `OSM2ETS_FORK_2LANE=1`: the two-lane `ger_1lane_road_joint_short_*` used up to v246, where AI
  traffic fails). Tracks and
  footways at a junction of at least three drivable roads (not visible-only stubs) are detached from
  the node and cut back at the road edge so the prefab can be placed; when the prefab ends up
  elsewhere, ways running towards it are extended to its road edge, others end 2 m before another
  detached way (room for its road terrain). Road terrain avoids only the prefab lane centres (±3 m),
  not the whole prefab edge (`OSM2ETS_MINOR_FULL_PREFAB=1` for tracks/footways,
  `OSM2ETS_MAJOR_FULL_PREFAB=1` for other roads: as before); a short arm (under 30 m) to a
  node where only such ways branch off is joined with its continuation (`OSM2ETS_KEEP_MINOR_NODES=1`:
  no prefab, as before). T junctions of fuel station accesses are placed first; a junction next to one
  attaches to it directly. Arms
  meeting at a sharp angle are bent onto an arc; junctions closer than their prefab radii
  are connected prefab-to-prefab; one-way arms via `ChangeOrigin`. Where the road leaves the prefab at
  an angle or curving, it joins in an arc starting at the prefab node (points every 3 m) instead of
  8 m straight and then a kink (`OSM2ETS_JUNCTION_LEAD=1`: straight lead with the arc behind it,
  `OSM2ETS_NO_LEADSMOOTH=1`: no arc at all). When a junction is moved away from its OSM node – placed
  directly against a neighbouring prefab because the link is shorter than both prefabs, or moved away
  from a bridge – its arms take the sideways offset along and ease it out smoothly (over 8 times the
  offset, 30–80 m; if the road is too short, on across a plain node without a prefab; open ends move
  along, bridges and tunnels stay; `OSM2ETS_NO_ARMDRAG=1`: off). Before, the arm node lay up to 15 m
  beside the road (Fuhrmannshöhe at Bindlacher Berg: 7 m, two T prefabs needing 36 m on 29 m of OSM
  distance).
  Bridges up to 15 m over a stream, at most 30 m from a junction, are built as a culvert: the road lies on the ground, the stream
  runs under it, the junction stays in place (`OSM2ETS_NO_CULVERTS=1`: off).
  Every prefab needs one arm whose road ends at it; if all directions are taken, the writer moves the origin of neighbouring
  prefabs to other arms. At nodes without a prefab a road runs on into a road even if an access road or a track lies up to 30°
  straighter.
- Tight forks: where a two-way road splits into two one-way roads that still run close together in
  OSM, the split moves to where both models fit; up to there the two-way road continues – from its
  actual end in its own direction in an arc onto the midline, the last 16 m straight towards the
  fork prefab (before, the lane centring left a 1–2 m sideways offset at the old node and the road
  kinked by over 20° behind the prefab; `OSM2ETS_NO_TIGHTSPLIT=1`: off). Minor roads close beside a
  road of a higher class run in a wider arc until 5 m are free between the model edges; at a plain node joining two roads (no prefab, tracks do not count) the shift carries through instead of fading out towards the end
  (`OSM2ETS_NO_PARALLEL=1`: off).
- Secret roads: when a closed access reaches a road of the map within 500 m (`extras.restricted_secret_m`; also
  over ways otherwise not in the map), the whole way up to there is taken over. All closed ways are secret roads
  (no navigation, no AI traffic); one that leads from the motorway into a network which reaches a motorway again gets
  no barriers (otherwise the barrier at the motorway edge stays), and the network behind it counts as reachable and its dead ends get their barriers at the junction (`OSM2ETS_STUB_BARRIERS=1`: barriers on the
  accesses as before).
- Closed ways (access=no/private): at every entry from the rest of the network (also at branches cut back at
  the road edge and at stubs ending freely at the motorway edge: there beside the motorway, facing its traffic,
  along the access 3 m outside the edge, 1.5 m beside it, facing the motorway) a "no vehicles" sign (German sign 250; no German model exists, "no vehicles be" looks the
  same) stands 4 m into the way on the right (`speed_limits.no_through_traffic` in `mapping.jsonc`, empty = off).
- Closed accesses end 2 cm above the motorway surface; at links (ger2/ger13/ger16-18, lane widths from the template
  models) they reach only to the lanes' edge line (both end corners outside; lanes per side of the ETS2
  line, e.g. ger2 4.65 m left / 0.25 m right), at motorways into the shoulder as
  before. All their points on the carriageway are at most 2 cm above it (height linear on the nearest segment).
- A closed access whose cut end lies just beyond a motorway carriageway (the way crosses it): trimmed back to
  behind the crossing (searching up to 12 m from the end) instead of lying across the carriageway.
- Junction without prefab (stub too short for an arm): the branch is not trimmed free but led 0.5 m into the
  model edge of the other road at its height, level at the join and steeper toward the motorway (embankment, drivable);
  the other road's terrain is left out at the node on the branch's side (it covered the branch like a wall).
  Where a secret way reaches the map network only over sight-only roads (not on the map), the shortest such link
  (up to 600 m) becomes a secret road too.
  If the branch leads to the motorway (other end fitted to its edge) and the road at the node is 0.2-3 m above
  the motorway, the road is lowered there to motorway level (blending out over 60 m): the 30 m DEM smears hills or
  embankments between the carriageways and would otherwise lift the road.
  The branch ends 1 cm below the other road surface and counts as connected to it for the map display.
- Traffic lights: where OSM has `highway=traffic_signals` at the junction node or at the stop line
  in front of it (up to 12 m outside the prefab), the junction prefab gets the semaphore profile
  its traffic-light slots in the `.ppd` name (e.g. T with turn lane `cr_t1x1t`; otherwise `cr_1x1`; `OSM2ETS_SIGNAL_PROFILE` overrides,
  `OSM2ETS_NO_SIGNALS=1`: off) and the prefab flag "semaphores" (kDOP bit 19). Without this flag the game
  places no traffic lights despite the profile; the editor sets it when a profile is chosen there (TruckLib
  0.5.1 does not know it, from 0.5.3 on it is `Prefab.Semaphores`; `OSM2ETS_SIGNAL_NO_FLAG=1`: no flag, for
  comparison only). If the node also has `crossing=*`, it is a pedestrian light: a single one does not control the junction beside it,
  only two at the same junction do (`pedestrian_signals` in the intermediate format). The writer places no lights at the crossing itself.
  Prefabs without traffic-light slots in their `.ppd` (e.g. the cross
  with turn lanes on both roads) are reported.
- Country: all nodes of roads and prefabs carry the profile's country (forward and backward side), nodes
  of terrain, buildings and service items do not (the editor saves it the same way); one node of every
  connected network is marked as country border (`OSM2ETS_COUNTRY_BORDERS_ONLY=1`: border nodes only) (profile `de`: Germany, `country_id` 5 from the game's `def/country/germany.sui`;
  `OSM2ETS_COUNTRY_ID=<id>` overrides, `0`: no country). Without
  a country, country-specific models are missing, e.g. the traffic-light model `city_str` (only
  exists as `city_str.germany` etc.).
- Dead-end barriers at the junction where a road leads nowhere: open ends (OSM continues on ways
  outside the level) and networks that, also via visible-only stubs and further junctions, reach
  neither a motorway (unless closed at the end of the map) nor a fuel station. When a whole junction lies in such a network, the barrier
  stands in front of it instead of at its arms (`OSM2ETS_DEAD_END_NO_NETWORK=1`: open ends only; `OSM2ETS_NO_DEAD_ENDS=1`:
  no barriers). Footways, cycleways and bridleways do not count as a way out. A company junction
  in the middle of a road only counts as a destination for the side in front of it: if the road behind it leads nowhere,
  the barrier stands right behind the junction. Roads with the access of a truck parking or a company yard are
  destinations.
- End of the map on motorways and trunk roads: a carriageway that leads out of the map is closed at the last place from which one
  can still get somewhere else, as in the SCS map, and not only at the edge, where there is no way to turn round. "Somewhere else"
  means: in driving direction (one-way roads, navigation curves of the prefabs) to the largest part of the map in which one can
  drive in a loop over a motorway, or to a company or garage. The writer places the game's building schemes:
  - at the fork the direction blocker `scheme30`, from the gore diagonally forward to the outer edge of the closed carriageway
  - at ramps to the closed carriageway the dead end `scheme18` across their start
  - in between invisible walls `scheme29`, along the ramp up to the next barrier and in the median

  Everything behind it, rest areas included, and the carriageways that come from the edge (no barrier there) are not shown on the map; AI traffic still drives there, the barriers only stop the player.
  The terrain beside the road stays drivable (`boundary: false`). An exit that ends without a connection in OSM (e.g. because of road
  works) does not count as a way out. Once the OSM file reaches the next interchange, the barriers stand there after the
  next run. The log names every closure ("Kartenende: …"); without a loop over a motorway (e.g. a single interchange in the map)
  everything stays open. `OSM2ETS_NO_MAP_ENDS=1`: none of these barriers.
- Sidecar file `<name>.osm2ets.json`: all barriers with uid, building scheme (`scheme`), road and OSM node, so that a later level can
  remove them when it extends the map.
- T junction with a left-turn lane (OSM `lanes:forward`/`lanes:backward` 2/1 on one arm, side road
  on the left): `ger r1 turn x r1 t tmpl`. Its opposite arm gets the road with hatched centre
  `ger26` ("ger road 1 plus 1 tmpl") and, after 20 m, the 60 m transition
  `ger fork road 1 x 1 plus 1 tmpl` back to the normal two-lane road. A free right-turn slip
  whose end would lie in that stretch is dropped (no prefab for it; the T handles the turn).
- `lanes=3` without `lanes:forward/backward`: which direction has two lanes follows from the 2+1 road or the two carriageways straight ahead
  (`LaneSplit.cs`); without such a neighbour it becomes a 1+1 road.
- 2+1 ↔ 1+1 transitions (`ger fork road 1 x 2 plus 1 tmpl`, `ger fork road 1 x 1 plus 2 tmpl`)
  and the hatched transition are straight 60 m prefabs; they are tilted to the road's grade
  between their ends (up to 10 %; `OSM2ETS_NO_TRANSPITCH=1` places them level).
- 2+1 ↔ 1+1 change without a transition (no straight run, bridge end close by, or less than 63 m in
  total to the prefabs at the neighbouring nodes): only the road template changes. Where the two-lane
  road there is shorter than 50 m, its line runs straight through – the opposite lane stays in line,
  the extra lane is added on the outside. A 2+1 piece shorter than 100 m then runs evenly between the
  positions at its ends instead of being shifted to its own centre (that made an S-bend within a few
  metres). The searched ETS2 1.61 game files contain no German 1+1 ↔ 2+1 transition shorter than
  60 m. `OSM2ETS_NO_PLAIN21=1` disables this. If such a change lies between two prefabs at most 70 m
  apart, the connection is laid as one smooth curve between the prefab nodes (no kink at the prefab;
  `OSM2ETS_NO_PLAINSMOOTH=1` disables it).
  Test `OSM2ETS_UN_T=1`: if the change lies just behind a T junction, the 2+1 road starts there; the T
  is then the universal "un cross 1-1 / 2-1 t 1-1" without markings, look asp_rough_05 (no template
  change on the road).
- Short turn lane before a junction (2+1 piece under 90 m, at least 50 m of nearly straight two-lane road before it): the lane
  opens in a 50 m universal prefab ("un fork 1-1 trans 1-2 / alt" `un_14032`, other direction `un_14033`) that lies entirely on
  the two-lane road – the centred 60 m transition would take half of the turn lane. A track or footpath at the same node is
  detached for it and ends at the road edge. The 2+1 piece up to the junction runs as one curve.
  `OSM2ETS_NO_SIDE50=1` disables this.
- Side road on a through 2+1 road: universal T "un cross 1-2 t 1-1" (`un_14079`, mirrored `un_1407n`; off:
  `OSM2ETS_NO_T21=1`). Two T junctions close together between which the centre lane changes direction (back-to-back left turn
  lanes): a chain of a T with left turn lane (`un_14024`), the lane change (`un_1402w`, 50 m, tilted to the grade) and
  `un_14079`. If there is not enough room, the second T moves along the road, at most 15 m (`OSM2ETS_BACK2BACK=short`: it stays in
  place as a 15 m piece without rounded corners; `OSM2ETS_BACK2BACK=0`: no chain).
- Sidewalks from OSM `sidewalk=left/right/both` (also `sidewalk:left/right/both=yes`): German 3 m
  sidewalk `ger_sw_3m_a` as road edge on that side (not on motorways/trunks; `separate`/`no`: none).
  Takes precedence over `shoulder`.
- Where a gravel track continues a junction straight on and a paved road branches off to the side, `mod_ger_47` (side arm
  `ger4`: `mod_ger_45`) is placed with the transition `2y01o` to the track. If the road running through is
  narrow as well, `mod_ger_42` with `ch_4202a` is used. Track pieces without `surface` up to 60 m that
  turn into a road and meet a paved one at the other end count as part of that road.
  Where two paved ways go straight on and two tracks, service or narrow ways branch off to the sides, at least one of them gravel,
  the small crossing `mod_ger_46` (all narrow: `ger_14006`) is placed with the transition `ch_4202a` to the gravel; the paved pair is the through road.
  Where three gravel tracks meet a paved track or service road, narrow roads (`ger4`) get `ger_14006`, others `mod_ger_46`,
  whose wide arm matches the paved track (`ger3`) without a step in width; plus three transitions to the gravel.
- Main road with a gravel track and a paved way opposite: `mod_ger_46` (narrow side arms) if that way is narrow (`ger4`); a wide paved track
  (`ger3`, model 10 m wide) gets `mod_ger_44`, whose side arms are equally wide.
- On tracks and service roads the transition `ch_4203b` and the crossing `ger_14006` use the variant `no_lines` (no lane markings).
  The other small junctions only exist as `clean`; their markings are additional parts. T junctions with turning lanes (`un_14022`, `un_14023`, `un_14079`) use
  the variant `default` with the parts for priority, parking and stop lines.
- Where a road with a sidewalk at its edge (`sidewalk=both|left|right`) meets a junction prefab, the corner on that side becomes the 3 m sidewalk `sw_a`
  if the prefab has it, on a T junction also the straight side opposite (off: `OSM2ETS_NO_SW_CORNERS=1`). List `cornerK[]` of the prefab definition is the corner between the
  nodes K-1 and K (`Junctions.CornerNodes`).
- Prefabs without sidewalk corners (roundabouts, transitions, small junctions) get a separate sidewalk beside them (`WalksBeside.cs`, `un11_sw`; off:
  `OSM2ETS_NO_WALKS_BESIDE=1`): it follows the outer lane from one arm to the next and joins the sidewalks of the roads behind the prefab. It runs
  across the mouth of a track and is left out where a foot way, a road or a building already lies. A foot way that cuts such a corner through the grass to the same
  sidewalk takes this course itself (`Doubled`, `Reroute`).
- Beside such a sidewalk the road terrain starts at its outer edge, 10 cm higher, as in the SCS map (`TerrainClearance.Ground`; off:
  `OSM2ETS_NO_WALK_EDGE=1`). The game puts the first terrain row there; with the next row closer to the road the terrain folded back (black
  strips at the kerb, grass on the sidewalk).
- Where a foot way and a road hang together at one node without a junction, each gets its own node (`LookSplits.cs`; off:
  `OSM2ETS_NO_LOOK_SPLITS=1`). Otherwise the game looks for the look of one in the model of the other ("Unknown look name").
- Where a road changes between asphalt and gravel without a junction, a transition is placed: `2y01o` (10 m) on `ger1`/`ger3`,
  `ch_4202a` (5 m) on `ger4`. It follows the road; behind a bend only the gravel track makes up for the angle. No transition
  less than 20 m from a bridge or where the gravel curve would run into a neighbouring road (`OSM2ETS_NO_SURFACE_TRANS=1` = off).
- Where a paved road meets two gravel tracks, its last 17–20 m become gravel: the fork sits at the node, the transition before it. If the angles
  do not fit the fork, the transition stays (off: `OSM2ETS_NO_GRAVEL_ENDS=1`). If the road is too short for that (under 36–42 m), a small paved
  junction with transitions on both gravel tracks is placed: `mod_ger_42` on narrow roads (`ger4`), otherwise `mod_ger_45`, or `mod_ger_47` with
  the road as side arm (off: `OSM2ETS_NO_PAVED_T=1`).
- Gravel tracks whose branch gets no prefab at its OSM position move up to 60 m along the road: there the track leads out squarely and returns to
  its line in curves of 9 m radius. This applies to tracks that branch off at less than 15° and run beside the country road, and to tracks on a
  paved track or service road if the next junction is less than 16 m away or they branch off too flat. If two gravel tracks branch off
  on the same side, the flatter one is attached to the steeper one with a fork (off: `OSM2ETS_NO_BRANCH_MOVE=1`). In the same way a fork
  moves on whose two ways part at less than 40°: of three gravel tracks and of three narrow paved roads (there in curves of 12 m radius, 9 m if
  need be), and a track that lies that flat beside an arm of a junction as its fourth way.
- Where four gravel tracks meet, the gravel crossing `ch_2y01k` is placed.
- At moved and small junctions, paved arms that turn tighter than 16 m radius right behind the prefab are laid in a wider curve over up to 45 m,
  at most 4 m off their line. At a bend of the road a track moves so far that the curve fits and the piece up to the next junction gets
  at most 13 % steep (off: `OSM2ETS_NO_EASE=1`).
- Behind the connecting curve of a junction a drive is back on its line. On long straights without OSM points the curve reached to the next point and
  lay up to 15 m off; it now ends there as early as its radius allows: 12 m on drives that are only seen, 20 m on drivable ones; wider roads keep
  the wide curve (off: `OSM2ETS_NO_KEEPLINE=1`).
- Two drives side by side whose lines are only about 4 m apart in OSM: the shorter one that is only seen moves aside until 0.8 m of green lie
  between the carriageways, at most 3 m; beside its fixed ends the other one does (`LaneGaps.cs`; off: `OSM2ETS_NO_LANEGAPS=1`).
- If the wide curve onto a slanting junction arm would run through houses that the road passes by in OSM, a tighter curve (radius from 9 m)
  that stays closer to its line is used (off: `OSM2ETS_NO_AVOID_HOUSES=1`).
- Roads moved sideways next to a motorway or ramp keep their ends at prefabs; the shift fades out over 25 m there (`OSM2ETS_PUSH_PREFABENDS=0`: as
  before). An S-bend of 14° or more left at a prefab becomes a curve of up to 45 m (off: `OSM2ETS_NO_ENDCURVES=1`). Where a road between two
  close prefabs (up to 70 m) bends by more than 60°, one curve runs from prefab to prefab (off: `OSM2ETS_NO_PLAINSMOOTH=1`).
- Tracks and footways beside a road keep 2.5 m of grass to it. If the room up to the next road or driveway is too small for that, they run in the middle between
  both, as long as at least 0.3 m is left. In front of a car park that the way passes in OSM the strip gets narrower instead of leading the way across the parking
  spaces. They only move to the other side of a road if at least a quarter of the stretch beside it is too tight (not because of a single narrow spot) and clearly
  less of the way disappears under a carriageway there; beside a junction prefab they stay on the same side of all its lanes if that is better than giving way to
  each one separately (`MinorPush.cs`).
- Foot and cycle ways lie below the road, never on it: where one ends in the middle of a road or crosses it, it is interrupted between the edges;
  its ends reach 0.5 m under the edge and 12 cm lower. If the road itself ends at a way that
  continues, it turns square to it over the last metres and only reaches under its edge, the way runs through unchanged (off: `OSM2ETS_NO_FOOT_TEES=1`; stubs
  under 30 m stay, there the way is lowered). The interruption also holds for separate sidewalks at junctions without a prefab (off: `OSM2ETS_FOOT_EDGE=0`).
- If a foot or cycle way crosses a side road less than 40 m before its junction, the side road stays one piece there: otherwise the arm would be
  too short for the junction prefab. Across the surface of a junction a way runs underneath it (12 cm lower), also a sidewalk that crosses an arm.
  Where a way runs beside the road it keeps clear of the lanes beside a junction as well; a sidewalk only moves to the road edge, at most 5 m.
  A way that stops up to 8 m short of a carriageway (the road of the map lies beside its line, or the way gave way to it) goes on until it is
  under its edge.
- Foot and cycle ways that would run through a house on the map lead around it on the shorter side in one piece (1.3 m from the wall). If such a way turns a corner towards the aisle of a car park, the corner stays square so that the stalls reach up to it.
- A road with a free end beside a carriageway that lies 0.5 to 4.5 m higher or lower stops far enough away for a slope of 1 : 1.5
  in between, at most 40 m (off: `OSM2ETS_NO_STEP_ENDS=1`).
- If two junctions are at most 36 m apart and the link is a residential or minor road that is only a visible piece, the roads of that kind there are built narrow
  (`ger4`), each up to its next junction: there is no room for two wide junctions.
- Two junctions less than 9 m apart with at most four arms in total become one (off: `OSM2ETS_NO_COLLAPSE=1`).
- A triangle of drivable streets around an island with a side shorter than 24 m has no room for three prefabs: it becomes one T junction in the middle of
  the side that runs straightest (`Triangles.cs`; off: `OSM2ETS_NO_TRIANGLES=1`).
- Ways that are only visible give way to drivable junctions: if a junction of three drivable roads gets no prefab and such a way hangs on it or joins at most
  30 m beside it, the way ends at the road edge, the road runs through, and the planning starts again (at most three times). The same if the prefab for such a way takes
  the place of a building of 200 m² or more (off: `OSM2ETS_NO_YIELD=1`). Where a visible road leads through a building, it ends in front of either wall.
- A slip road that runs into a junction of three other roads at a sharp angle ends at the road edge. A drivable one only if its start can be
  reached over the other roads within 300 m; the junction then takes over the turn and the slip road is only visible. On a 2+1 road the same
  holds without a further side road (there is no prefab for it); a slip road cut off at both ends is dropped. If drives that are only visible join
  the road on the stretch its junction needs (40 m), they end at the road edge instead, and the slip road keeps its prefab. A short drive of
  that kind to a yard way that runs on beside the road moves behind the prefab instead (at most 40 m) and gets a junction on both sides there,
  unless a house is in the way. If the end of the slip road can also be reached over the junction (within 300 m), the slip road is dropped
  instead: the drives get their junctions, and from the last one to the junction the road has two lanes, the right one for turning
  (`un_14025`, 50 to 150 m, three-way junction with the side road on the right). That prefab has no places for traffic lights.
- Two drives less than 10 m apart on the same side of a road move apart until their junctions fit side by side (15.2 m, each by at most
  5.5 m; off: `OSM2ETS_NO_DRIVESPREAD=1`). If the next junction follows right behind one of them, that one moves less; if this junction then lay more
  than 4 m off its place, the drive runs through there and the third way ends at its edge. Without room, or if they are less than 6.5 m apart, one
  keeps the junction and the shorter one ends in front of it. A corner
  of a road with three or more lanes close to a crossing path is rounded as one road.
- A service road that leaves a road, runs less than 13 m beside it and joins it again is moved out to 15–18 m, so that both ends meet the road at a
  right angle and get a junction; closer only if houses or other roads are in the way.
- The open end of a visible piece that lies lengthwise on another carriageway is cut back until they no longer overlap, at most 70 m.
- Where three one-way roads meet (entries and exits of large roundabouts, bypasses, ramps of a main road), the writer picks a fork prefab by lane count and
  angle; the ring stays round and neighbouring roads give way (off: `OSM2ETS_NO_ONEWAY_FORKS=1`). The pipeline marks the ring with `roundabout` per run.
- A roundabout with a radius of 7–13 m and exactly three roads becomes the prefab `un_14099` (off: `OSM2ETS_NO_SMALL_ROUNDS=1`). Other ways run on under its edge. It turns by up to 8° towards a short
  third arm, so that the transition to a narrow road fits there: `un_1403j` and `un_1403k` in a row (30 m, asphalt `asp_rough_05` like all universal prefabs, as wide as arm and road), for which a T junction right
  behind it moves away by up to 7 m; without the room `ch_4203b` (20 m).
  With four roads at about right angles, each at least 50 m long, and a radius of 10.5–17 m it becomes `un_14001` (four arms, 40 m). Its marking parts are `_prki` and `_snga`–`_sngd`. A corner also gets a sidewalk if a foot or cycle way outside the map leads round it (`round_paths[]` in the intermediate file).
- Turn restrictions (`type=restriction`): which turns a junction offers is fixed in its prefab, so only cases with a fitting prefab are built (`TurnRules.cs`; off:
  `OSM2ETS_NO_TURNRULES=1`). It needs a single-lane one-way road that joins or leaves a two-lane road and is named in the relation. At a sharp angle with
  `only_right_turn` or `no_left_turn` it gets the merge `at_2i02j` (leaving: `at_23006`, both 44 m), which has no left turn at all; at 60° or more `ch_4201m`
  "ger r1 narrow x oneway in" (leaving: `ch_4201n` "… oneway out"), which keeps traffic out of the wrong end but still allows both turns. The one-way road becomes `ger2a`
  (`exit_lane` in `mapping.jsonc`), whose lane lies where these arms have theirs. If it is only visible, `ger2a` covers just the one-way part (over 60 m long: the last 10–20 m): `ger2a` has its lane left of the node line, other types have it on the line, so with a shared node
  the carriageway would jump by 2.2 m. The two pieces are separate roads whose lanes meet; both end nodes get the same direction so that no wedge stays open. If the one-way road begins on a paved yard, edge lines and grass edge start only where the yard ends (`BareOnYard`). All other restrictions (no U-turn, straight on only, between two-way roads) change nothing.
- A way that is only visible and ends beside a junction for lack of room (`YieldVisible`) dips under the road if it meets it at less than 40°, so it stays visible exactly up to the road edge
  (`Overlaps.TuckYields`). If a dead end branches off a road without a prefab, its barrier stands 0.5 m beside the asphalt (or sidewalk) of that road, across the whole mouth, instead of across the branch (`DeadEnds.AlongEdge`).
- Own junction prefabs (`OwnJunctions.cs`, `OwnShape.cs`, `OwnLanes.cs`; off: `OSM2ETS_NO_OWN_JUNCTIONS=1`): the junctions of the game have straight arms at right angles, so roads that meet differently had to swerve to
  their nodes. If the game's prefab does not fit, the writer computes one whose arms lie exactly on the roads. It does not fit if a node lies more than 0.75 m beside its road or an arm is more than 5° off (15° over the
  first 40 m), if an arm has another width or surface than the road, or if the link to the next junction is too short for both.
  - Junctions with three or four two-way arms of country roads (`ger1`, `ger3`), narrow roads (`ger4`) and gravel tracks (`blke27`) in any combination. Junctions with traffic lights, one-way roads, turn lanes or
    a bridge at the junction keep the game's prefabs.
  - Corners are rounded (7 m on wide, 5.5 m on narrow, 4.5 m on gravel roads; less where the next junction is close). Two junctions share a short link between them, down to direct contact at one node.
  - Lanes for every pair of arms, right of way for the through road, navigation network, terrain edges, sidewalks around the corners where a road has one, lines like the roads in front (centre line; outside of towns also edge
    lines and a broken line across the mouth). Asphalt and gravel meet inside the prefab, so no transition prefab is needed there.
  - At driveways, service roads and field tracks the sidewalk does not turn in but runs on across the mouth, lowered to the road (`OwnShape.WalkLine`); the driveway or track starts behind it. Separate foot paths that cross only such an arm pass over it at the same level (`WalkJoins.Level`).
  - Foot and cycle paths end at the back of such a corner, level with its surface (`WalkJoins.cs`). Before that they ran on below it or lay a few centimetres on top. Where a road covers the path right behind the corner, it stays below.
  - The prefab lies in the plane of its roads (up to 9 % along the through road, 4 % across), and the road heights behind it are smoothed over 40 m. Without this there was a kink at the edge of the flat area that osm2ets keeps around junctions.
  - Field tracks stay where they are in OSM: they are no longer moved along the road, led in at a right angle or split into two T junctions if an own prefab fits (off: `OSM2ETS_NO_KEEP=1`). Tracks for which the game had no
    prefab at all get a junction, too.
  - The files are in `prefab2/osm2ets/` (`k…`/`n…` = OSM node in base 36, `.ppd/.pmd/.pmg`) and `def/world/prefab.osm2ets.sii` of the mod; no game file is copied. The models take their look from materials that models of the
    game name in their `.pmd` (`ger_r1_x_r1_narrow_tmpl`, `at_r1_x_r1_t_minim_field_tmpl`, `ger_r1_minim_x_r1_t_minim_tmpl_sw_a_narrow`): only their paths are written, read from the game at build time, so run the writer again after a
    game update. The untextured mesh under the whole surface carries the wheels; the game only treats it as solid in a model part whose name starts with `coll`.
  - For looking at the shapes without building the map: `OSM2ETS_OWNDUMP=file.json` writes all of them (outline, nodes, lanes, reason), with `OSM2ETS_OWNSTOP=1` the writer stops right after that. `OSM2ETS_OWNDBG=node,node`
    prints the room per arm, `OSM2ETS_OWNDBG=keep` the tracks that are still moved.
- Own prefab for a narrow road (`ger4`) that ends beside a junction (`OwnTees.cs`; off: `OSM2ETS_NO_OWN_TEES=1`, then there are no own junctions either): where it meets a two-lane road at less than 40° and no prefab of the game fits,
  the writer computes a T of the same kind (files `tee_N`). If the materials of the game cannot be read, own textures are used instead, with `substance : "road"` in the asphalt material. It is flat, so its three nodes may
  differ by at most 0.25 m in height.
- Two carriageways of a classified road at most 9.5 m apart with crossings between them become one four-lane road (`ger29`) with the split `ch_4201a`, the
  transition `2i03b` and T junctions `un_1409t` (off: `OSM2ETS_NO_TWINMERGE=1`).
- Two junctions close together: the one with the more important road is placed first, the other turns and slides until the curve between them is wide enough
  (off: `OSM2ETS_NO_PAIRFIT=1`). Behind junctions the road gives like a band for up to 70 m so that no tight S-curve remains, without getting closer to
  houses or other roads (off: `OSM2ETS_NO_RELAX=1`).
- Two narrow accesses on the same side of a node become one, or the second branches off further on, or it ends beside it at the road edge. Cut-off road
  remainders under 15 m are extended to 18 m if there is room. Slip lanes arriving at a sharp angle end at the road edge
  (all off: `OSM2ETS_NO_SAMESIDE=1`).
- Two roads meeting at a corner become one (off: `OSM2ETS_NO_CORNERJOIN=1`). Foot ways and tracks are also detached from junctions whose roads are only
  in sight (off: `OSM2ETS_NO_VISIBLEDETACH=1`).
- If the through road has a turn lane in both directions but the side roads have none, `14bv0` is used.
- If a narrow paved access forks less than 9 m from its road into two branches to the left and right (loop around a pond), both
  branches join separately, 10 m to either side of the old junction. Merged into one, two of the four arms would lie on the same side, and there is
  no prefab for that (off: `OSM2ETS_NO_FORK_SPREAD=1`).
- Pieces steeper than 12 % (tracks and paths 16 %) spread their height over up to 250 m of road before them: at most 10 % (15 %), between fixed
  ends as flat as possible. Prefabs keep their height, bridges do not sink (off: `OSM2ETS_NO_GRADES=1`).
- Junctions of three narrow roads (`ger4`) follow the first 10 m of their arms if a different pair is opposite there than over 40 m
  (off: `OSM2ETS_NO_SMALL_AWAY=1`). A driveway branches off the road there, even if it goes straight on close to a corner of the road.
- Sharp corners between long straights (a service road around a building) become tight curves of 10 m radius, 14 m on drivable roads. The game puts a
  curve through the points; without points beside the corner the road swung up to 13 m off its line, sometimes into a house (off:
  `OSM2ETS_NO_CORNERS=1`). The same goes for an offset of two corners with a short piece (from 5 m) between them if a long straight would swing more
  than 2 m. The aisle that a car park entrance follows and the service road at its end stay one road, so this corner is rounded, too.
- Additional parts (`_midlines`, `_giveroad`, `_parking` …) are left out at junctions where only tracks and service roads meet
  (at least one track), unless OSM has a crossing with `crossing:markings` (other than `no`) there.
- Where three gravel tracks meet, the fork `dlc_blke_173` ("blke road dirt t junction", look 2_balt) is placed. Where a gravel
  track branches off a service road or a paved track (from 20 degrees to the road, from 35 m long), narrow roads (`ger4`) get
  `mod_ger_42` with the transition `ch_4202a`, others `at_2i02y`. If both are so close that no road piece fits in between, the
  prefabs are attached directly to each other; the fork moves at most 8 m for that. Behind it the tracks turn tightly (radius
  from 8 m if possible) back onto their OSM line. A fork that would put more than 55 m² extra into water is left out. Where the
  third track branches off at less than 45°, the fork moves up to 45 m towards it until its side arm meets it squarely
  (off: `OSM2ETS_NO_FORK_MOVE=1`); a paved track that turns to gravel right behind the fork pulls it up to 80°, just until
  the end of the side arm lies on it; of four tracks, the one leaving that close beside another branches off behind the junction. Roads that end at their own start node are split in the middle for this. Every paved arm with gravel right behind it gets a
  transition (`2y01o` or `ch_4202a`), also where the track runs along the wall of a house (which then moves aside a little). A wide paved track (`ger3`) joining from the side gets `mod_ger_47` instead of `mod_ger_67`.
  `OSM2ETS_NO_GRAVEL_T=1` disables this.
- Tracks (`highway=track`, two-way, from 35 m, before a gravel fork from 15 m) at a through country road (two opposite ordinary arms, each from
  15 m, branch steeper than 40 degrees): as in the SCS map (Germany) the T prefab `at_2i02y` "at r1 x r1 t minim
  field tmpl" (variant blke_2, look ger_1; node 0 = track). Alternatives: `OSM2ETS_FIELD_T=fr` -
  `fr_r1_x_ger_r1_minim_dirt_t` (`fr_42037`, French looks only); `OSM2ETS_FIELD_T=trans` - T junction
  (`mod_ger_67`, arms from 20 m) with the wide gravel -> country road transition (`ger_2i03k`,
  `ger_road_dirt_x_r1_end`, 10 m, variant blke_1), plus `OSM2ETS_FIELD_NARROW=1` for the narrow
  `ger_r1_dirt_x_r1_end` (`2y01o`, variant gravel).
  Where a track crosses the country road (one track on each side), two T prefabs sit back to back as in the SCS
  map: the arm with more free length (no bridge/tunnel/one-way) is split 20 m after the node and the track on that
  side starts there, across the road. If the other arm has a bridge or similar closer than 30 m, both T prefabs move
  away from it (at least 14 m of road to the bridge as at other junctions, shift at least 15 m) and both tracks start at the new nodes.
- Beside interchange prefabs, terrain of other roads ends at the edge of the hard shoulder (up to 6.5 m from the lane centre) and slopes down to
  it when the prefab lies 3 to 6 m lower (off: `OSM2ETS_NO_KITSHOULDER=1`).
- Truck parking (`amenity=parking` as area; not `access=private|no|permit|customers`, not underground/multi-storey/rooftop,
  not `hgv=no`): at least 25 m long and 15 m wide (main/cross direction) and 375 m² and with a map road (not motorway)
  inside or within 15 m of the edge, a `hud_parking` trigger ("Parking - Large vehicles", inset 1 m): parking
  icon / rest option. The pipeline connects such places up to `industry.parking_max_m` (500 m by road) from the route over the
  shortest public roads; farther ones are left out (listed in the log).
  Networks with such a parking place count as a destination for the dead-end barriers (like a fuel station): no
  barrier in front of them, but at their open ends (only network roads count, not sight-only roads at the place).
  Branches off a through road and trimmed branches (nearest road within 8 m) are checked like arms at nodes.
  If such a branch runs along the parking place, the barrier stands where it leaves it (2 m beyond).
  The rest symbol comes from the trigger; the former map overlay "Parking" is reported as obsolete by ETS2 1.62
  ("use appropriate parking trigger instead") and is no longer written.
  The area gets the gravel terrain material ("generic gravel 01 01") so the place is visible (not on rest areas, see below, and not where a car park
  has its own ground from `surface`).
- Fuel stations (`amenity=fuel`): the station's own service ways are replaced by a station prefab
  (fuelling only works at prefab refuel points). `gas_small_road_01_ger` where a straight two-lane
  road (≥ 188 m without junction) runs past; otherwise `gas_universal_03_balt` (category dlc_balt)
  with a 20 m access road joining the road in front of the site where the T junction prefab
  fits (20 m to a road end, 26 m to a 2+1 change, 45 m to another junction); otherwise unchanged.
  `OSM2ETS_NO_FUEL=1` / `OSM2ETS_NO_FUEL_BALT=1` disable them.
  Stations without room for that (or without ways of the map on the site) within 80 m of a road of the map get free-standing pumps with a roof
  (`fuel_roofs[]`, `FuelRoofs.cs`: gas station truck modern 01/02 global, as SCS places them) under the OSM roof (`building=roof` on or within 12 m of
  the station, else its own outline, which they then replace), up to four next to each other in the direction of the service way below, on asphalt
  that reaches to the lanes before, behind and around the pumps and around the shop. The service ways of the yard that hang on a road of the map become visible
  roads (`fuel.fuel_lanes`), except the drive-through below the roof and ways leaving the yard to nowhere. `OSM2ETS_NO_FUEL_ROOFS=1` disables them.
  The SCS prefabs are only the pumps; the roof above them (size as in OSM, 5 m clearance) and a mast by the road are models written into the mod
  (`FuelBrand.cs`, `model/osm2ets/fuel_*`, `def/world/model.osm2ets.sii`) in the colours of the brand (`fuel_brands` in mapping.jsonc) with its name
  (`brand`, else `name`) in plain letters. With `--logos` the image of a matching entry in logos.jsonc replaces the letters. The pumps keep the SCS brand.
  The shop (building with `amenity=fuel` on it or inside it) becomes gas shop 02 with its front to the pumps where it fits. Supermarkets (`shop=supermarket`,
  built up to `buildings.market_m` from the drivable roads) get the same kind of mast by the street,
  never on a car park, a yard or an aisle. `OSM2ETS_NO_MARKET_MASTS=1` disables these.
- Node roles and directions come from the `.ppd` files, variants/looks from the `.pmd`.

### Rest areas

Motorway rest areas (since v464) are built from the same parts SCS uses at German service areas (measured from `.ppd`/`.pmg`
files and the original map):

- **Lanes** (off: `OSM2ETS_NO_REST=1`): connected single-lane one-way service ways that a ramp leads into and another ramp leads out of
  become "ger gas road 1" (`ger10`, rule "Rastplatz-Fahrgasse" in `mapping.jsonc`). Forks are `mod_ger_14` (branch to the left) and
  `mod_ger_13` (right), merges `mod_ger_11` (from the right) and `ch_42039` (from the left), transitions to the ramps `mod_ger_10` and
  `mod_ger_9` (8 m each). Each fork is fitted to all three ways; where no road fits between two forks they connect directly. A two-way
  access joining a lane gets the universal T `un_1407z` or `un_14080` – there is no German one, its carriageway is narrower (look `asp_rough_04`, additional parts `_crs` and `_prk`). If at most 70 m of the access are paved, that part gets the full width of the arm. Corners of the
  lanes are rounded on the inside (25 m).
- **Heights:** the lanes follow a bare-earth model (DTM) with a short smoothing window. The prefabs lie in the plane through the lanes at
  their nodes, tilted up to 8 % along and 3.5 % across (SCS tilts prefabs up to 8 % across); the ground meets them and the lanes flush
  (6 cm lower).
- **Short on-ramps** (up to 100 m; off: `OSM2ETS_NO_SHORTRAMP=1`) onto a two-lane carriageway with an acceleration lane: OSM draws the ramp
  onto the axis of the carriageway. The writer lays it as one arc beside the carriageway and moves the merge downstream within the
  acceleration lane until the arc is wide enough.
- **Parking** (intermediate format `rest_areas[]`; off: `OSM2ETS_NO_REST_PARKING=1`): truck lots (`hgv=yes|designated`) get angled
  drive-through spaces "parking 45 angled truck" (`curve.blke_19`, 6 m wide, 45°, 15.4 m deep), to the left of the lane the trucks come from.
  Long strips beside a lane (from 40 m, on average less than 4.25 m deep) get trucks in line and their own `hud_parking` trigger. All other
  lots are car rows across the lane ("at parking lines") with as many spaces as possible at the back edge; they may stick out up to 2.5 m
  beyond the OSM outline, because the lanes of the map are wider than the real ones, and the asphalt grows with them. Parked vehicles come
  from the pools `traffic.parked.truck.trailer` and `traffic.parked.car.common`; about 60 % of the truck spaces are taken, at least two per
  block stay free. Ground by `surface` as on company car parks, asphalt shoulder `ger_sh_as_15` beside the lots.
- **Toilet buildings:** buildings with `amenity=toilets` or `building=toilets` from 40 m² (`kind` = `toilets`) become "gas wc 01 fr"
  (`dlc_fr_139`, used by the base game at German rest areas), front towards the lane, with paving up to the carriageway and a path to the
  nearest lot. They may give way to the forks.
- **Tables and benches** from OSM (`leisure=picnic_table`, `amenity=bench`): `dlc_fr_149` and `dlc_balt_605`, turned towards the lane; close
  to a lot they move away by up to 8 m.
- The traffic rule `rest_area` (no AI trucks, 30 km/h) covers the rest area, and each lot gets a light area on the game map.

This needs `highway=rest_area` as a closed way; lots count when at least half of them lies on it (up to 10 m beyond). Where a ramp ends at
the edge of the OSM extract, the motorway exit or entry is missing there. Unchecked in game: resting on the spaces, whether the pools spawn
vehicles there, and how the markings look.

### Companies (jobs)

On every connected company area (`companies[]`) the writer places a base-game depot prefab with a
company item, so cargo can be picked up and delivered there:

- **Company:** first the original company when a name, brand or operator on the area (or on buildings/points
  inside it) matches an SCS company: Krone (`krone_t`, Krone factory, needs the Krone DLC), Feldbinder
  (`feldbinder`/`feldbinder_t`, Feldbinder DLC), Posped, DAF/Volvo/Scania (truck dealers; Volvo only with a truck
  reference in the name). Otherwise by category: retail (`landuse=retail`, `shop=supermarket|…`, supermarket
  chains) → supermarket (Kaarfor, SellPlan, EuroGoodies), construction (`…bau`, Strabag, Züblin …) → heavy
  machinery service or construction site (Sanbuilders), vehicle builders and truck workshops → heavy machinery service, chemicals (`…chemie`, Basell, BASF …) → chemical plant
  (WGCC, NBFC), else grocery warehouse (Stokes). If the warehouse does not fit, the smaller supermarket is tried
  (then SellPlan). EuroGoodies (a grocery store) only for supermarkets (Aldi, Lidl, Rewe, Edeka …,
  `shop=supermarket|convenience`), other retail Kaarfor or SellPlan. A chain's logistics centre or wholesale store
  ("… Logistikzentrum", "… Großhandel") is a warehouse.
- **Prefabs** (base game, German/Austrian style; outline = largest map polygon of the `.ppd`): grocery warehouse
  `at_0j005` (60 × 80 m), supermarket `at_0j00a`/`at_0j00a1` (60 × 67 m, entrance on different sides), heavy
  machinery service `at_0j00c`/`at_0j00c1` (76 × 129 m), construction site `d_con_1a001` (86 × 90 m), chemical
  plant `d_che_plant3` (105 × 94 m), Krone factory `07005`, Feldbinder factories `de_2x003`/`de_2x004`, dealers
  `dealer3`/`dealer27`/`dealer29`, furniture store `at_0j00e` (IKA, 68 × 120 m), foundry `at_0j006` (ITCC, 98 × 125 m) and factory `at_0j008`
  (95 × 91 m). The prefab variant carries the company's signs.
- **Depots with a house of their own** (`HouseDepots.cs`): furniture stores (`shop=furniture` on a building of at least 4000 m²) and foundries, steel and iron
  works (`industrial=foundry|steelmaking|…` or by name; at least 3000 m²) get a depot whose house takes the place of the building from OSM: in line with it, at
  most 40 m beside it, the furniture store with its front to the car park. The building itself is dropped, and with it the outbuildings under the yard. The access
  leads from a road on the area (junction) or from the road leading in to one of the gates, in bends of at least 12 m radius; a ring road it is attached to stays complete. If none
  fits, a place beside the building is looked for as for the other companies.
- **Position:** a T junction (as for the fuel station) on a two-way 1+1 road of the navigation network in front of
  or on the area – service roads only as yard roads (junction on or within 15 m of the area); never on railways,
  sight-only pieces (role `visible`: GPS avoids them, often unconnected – v341 hung EuroGoodies and the garage on
  them, both were unreachable), ways with `access=*` or motorways/ramps –, the depot 20 m
  behind it, across the road; or straight on at the free end of an OSM access road (extended by up to 30 m, 15 m
  preference). The depot lies at least 75 % on the area, road centre lines stay 6 m (tracks/paths 2 m) outside,
  not on fuel/service areas, terrain below varies at most 8 m (above 5 m every metre costs 10 m of score; the
  terrain meets the flat yard with embankments) and its mean is at most 3 m off the access height. Score: distance from the depot centre to the largest company building, plus 20 m per 10 % outside the
  area, junction on a federal road (`primary`) +40 m, state road (`secondary`) +20 m, district road (`tertiary`) +10 m.
- **Ways on the area** give way to the depot: tracks, foot and cycle paths, and service/access/residential
  roads with a free end on the area are cut back before the depot; stubs of such roads under 60 m are removed.
  A place is preferred where the depot covers neither service roads of 60 m or more nor much (40 %) of a hall of at least 2500 m²;
  if there is none, covered service roads cost 0.3 m of score per metre, and where a depot covers much, the other depot types are tried beside it.
  Of a building of at least 800 m² the depot replaces only the part it covers; the rest stands beside it as up to three halls.
  It keeps off car parks (the covered share costs up to 60 m of score): of one with 1000 m² or more, two thirds or 2000 m² remain, otherwise there is no depot.
  It keeps off footways and cycleways that lead beyond the company area; it only covers more than 10 m of them if nothing else fits.
  Service ways of the plot between the road and the depot are cut back in front of the access; if that would cut off the access itself, another place is taken.
- **Surroundings:** OSM buildings (3 m margin), trees and parking triggers inside the depot are dropped; the
  terrain meets the yard with banks (the depot area counts like prefab lanes). Where the yard lies lower than its gates in front of loading docks
  (`DepotDef.Ground`, up to 1.5 m), so does the terrain below it; grass would stand in it otherwise. The depot is a destination for the
  dead-end barriers (like a fuel station).
- **Company and city:** TruckLib creates the company item with the prefab (CompanyPoint of the `.ppd`); the writer
  sets company and city once the cities exist: the nearest city of the map where the company and the depot prefab
  are still free (SCS: one `company_def` per company and city, each depot prefab once per city). It writes
  `def/company/<company>/editor/<city>.sii` (`company_def` with city and prefab) next to `def/city.<map>.sii`;
  companies and cargo themselves come from the game. Files of an earlier run for the same map are removed first.
- **Real names** (since v353; off: `OSM2ETS_NO_REAL_NAMES=1`): instead of Stokes, EuroGoodies etc. the company is
  named as in OSM when a named object on the area fits the kind of depot – for a grocery store the supermarket
  (`shop=supermarket|convenience` or a supermarket chain), for other retail the first shop, else a named building with `building=retail`, for construction,
  chemicals and warehouses a name of that trade, otherwise (not for retail) the first named company building or
  object. Shown is the brand, else the name, else the operator, without a leading "Fa."/"Firma" and a trailing "Niederlassung …",
  above 34 characters also without the legal form;
  several brands (`brand=Volvo;Renault`) count only without a name, and then the first one. Area names that
  name a place (Gewerbegebiet …, Fachmarktzentrum …), building labels (Halle 3, Lager, Verwaltung …), fuel
  stations, charging points, fast food and the like do not count as a company; the Python stage exports the names
  per object with its tags for this (`companies[].named`). The company gets its own token (`o2_` + name without
  legal form, at most 12 characters) and a definition in `def/company.<map>.sii` (`company_permanent`: name, sort
  name, trailer look of the SCS company). Cargo and look come from the SCS company the depot would otherwise have:
  the writer copies its `cargo_def` entries from the game's company definitions to `def/company/<company>/in|out` –
  only base-game cargo (files without `.dlc_…` in the name), so the company loads without cargo DLCs. It reads the
  definitions from an extracted `def/company` folder (`--company-defs`, default: `def/company` in `--prefab-dir`)
  or from the archives of the game folder (`--game`); without them the SCS names stay. Prefab and signs stay
  those of the SCS company; there is no logo of its own (untested what the game shows instead). Original
  companies (Krone, Scania …) have real names anyway. Map L1 (v353): ALDI Süd (like EuroGoodies) and Strabag AG
  (like Stokes) in Unterbrücklein; Stokes Harsdorf has no name in OSM.
- **Navigation routes:** at the end the writer checks the routes between all companies and garages, directed as in
  the game (one-way only forwards, no U-turns on roads, through prefabs only along their navigation curves, no
  roads with GPS avoid or "secret"), and lists per company the routes to companies in other cities with their
  length ("Navi-Wege zwischen Firmen verschiedener Städte …"); a missing one gets a warning (no jobs on that
  relation). Jobs only exist between companies of different cities.
- `OSM2ETS_NO_DEPOTS=1` turns the depots off, `industry.company_max_m: 0` already the inclusion of the areas.
  `OSM2ETS_DEPOTDBG=1` (or `2`) lists why positions were rejected.

### Garages

Without a garage the game presumably offers no starting city (headquarters), so a profile on the map needs at
least one. Prefab: `43001` ("Garage Medium 01", 75 × 101 m; the small and large variants carry "DO_NOT_USE" in
their name). TruckLib creates the garage items (garage, buy point) and the fuel pump with the prefab.

- **Hauliers:** garages stand where `company=transport` is set – as a point or area inside a company area
  (it tags that area) or as a closed area of its own (also without `landuse` and buildings). One garage per city
  (SCS: one per city): the city is the nearest future city of the map within 3 km (kind in `cities.size`, within
  `cities.near_road` of a road). If it already has a garage or there is none, the haulier becomes a warehouse
  (Stokes). Position and checks as for depots (terrain varying up to 10 m, mean up to 4 m off the access).
- **Fallback for testing:** if the map has no haulier with room for a garage, the writer places one garage for
  each of the largest future cities (city before town before village, then population, then buildings within
  1 km) on a field, a meadow (`landcover[]`) or a company area without a depot up to 1.5 km from the place
  centre, scored by the distance to the place; if no place had room, a second pass up to 5 km (on maps with only
  motorway and connecting roads the drivable network lies at the junctions, at Bayreuth-Nord 3 km from Harsdorf).
  Only at places that will presumably get a company (nearest place of a company depot; without any company, at
  all). At most 4 per map (`OSM2ETS_GARAGES=n`), places and garages at least 4 km apart.
  `OSM2ETS_GARAGE_FALLBACK=0` turns this off.
- **City:** the place the garage was searched for, else the nearest city within 3 km without a garage; without a
  city the garage items are removed (the prefab stays as scenery).

**First job:** after creating the profile the game generates the first job at a company in the headquarters
city. v341 and v342 (headquarters Harsdorf, map straight from the ZIP) stopped with "No valid offers found for
player's HQ city 'o2_harsdorf'" and "Error generating first job!". The save (`game.sii`) shows: all 8 job slots of
the 3 companies empty (no target, no cargo, 0 km) – the game found no job at all, not merely no suitable one; the
earlier presumption (too much high-value cargo for a new profile) is refuted. In Run Map mode with the map
recomputed in the editor the GPS finds the route (12 km Ramsenthal → Unterbrücklein). Since v343 the writer
computes the bounding volumes itself (see above); whether that was the missing part is still open. The log names
per garage which companies of its city have routes to other cities (otherwise a warning). With v343 jobs work
(the bounding volumes were the missing part).

**Company spawn points:** TruckLib keeps the order of the spawn points from the `.ppd`. For the warehouse
(`at_0j005`, Stokes) an unload spot comes before the trailer spots there. Jobs taken AT this depot failed with
"[take job] Failed to extract trailer!" (in Unterbrücklein every time, sometimes followed by a game crash); in
Harsdorf the first job only worked on the second attempt – then at the second entry of the list, the first trailer
spot. Never at EuroGoodies (`at_0j00a`, trailer spots first). Since v351 the writer moves the trailer spots of each
company to the front (each kind in `.ppd` order; `OSM2ETS_SPAWN_ORDER=ppd` keeps the `.ppd` order). Confirmed in
game (v351-test5): four jobs in a row taken at Stokes Unterbrücklein, all three trailer spots used, and the first
job in Harsdorf worked on the first attempt. Apparently the game counts trailer spots from the start of the list.

**Entrances as in OSM** (since v355): if a road leads at least 5 m into a company area (industrial, commercial, retail,
transport), the company is reached only through it – no new junction is added on roads around the area. The depot is
attached to that road with a junction, at its end, or freely on the area: then the road is kept from its OSM junction
onto the area and rerouted from there to the depot entrance (10 m clear of other roads on either side); the other service roads of the plot are dropped. The
junction outside stays as in OSM (a junction prefab must fit there). If only restricted ways lead in
(`access=private|no`, `service=driveway`), they are taken over as the works entrance without restriction. The yard
access also only leads to a road on the area. Intermediate: `companies[].gated`, `companies[].entrances`. If two roads lead in, a depot with two gates (warehouse
`at_0j004`, logistics halls `at_0j009` and `blkw_1a003` with both gates on one side) is preferred and both are connected – only if both fit. If the junction of a road leading in
is too close to another junction for a prefab, it moves up to 15 m along the outer road. If two service roads lead in, they are first joined on the plot into one
road (both outer junctions as in OSM) and the depot is attached to it (`OSM2ETS_GATE_JOIN=0`: off).

**Company yards** (since v352; off: `OSM2ETS_NO_YARDS=1`): the spawn points of a company – unload as well as trailer
spots – no longer sit inside the depot prefab but in a row on a yard of their own, levelled on the OSM company area,
with an asphalt surface and an access from a road of the map. The prefab stays for the entrance, the company point
and the "Trailer delivery" choice (TruckLib attaches the company item to it as a slave item; the smallest company
prefabs in the game data are about 40 × 36 m). Checked in game beforehand with test yards (v349–v351; v351-test6:
six spots in a row 70 m from the company point, three jobs taken there using each trailer spot once, and one
delivery to it): GPS, parking, delivery and rating work. When a job starts the truck stands 14–22 m in front of the
trailer spot (in its direction) – that area must be level and free. The spots must sit at terrain height: with the
prefab height on a slope (v349-test2) some were 2 m inside the terrain.

- Yard: 5 m across per spot, 6 m margin at the sides, 4 m behind and 34 m in front of the row of nodes (trailer,
  truck, manoeuvring) – 38 × 37 m for six spots (with storage 42 × 37 m, see below). The spots face the access: unload (easy, medium, hard), then the
  trailer spots; in the list the trailer spots come first (see above).
- Location: among all rectangles on the area (centre on a 4 m grid, direction in 15° steps, at least 90 % on the
  area, at most 6 m of relief underneath), clear of buildings (4 m), depots, other yards, lanes of other prefabs
  (8 m), roads and rails (3 m from the edge) and water, the one closest to the company point (up to 250 m) with
  little earthwork (cut/fill at most 3.5 m) and a short access wins. Towards roads beside it at most a 1 : 1 bank,
  towards prefab lanes 0.7 (height difference against distance to the level edge, 0.3 m slack).
- Access: 8 m wide from the middle of the front edge to the carriageway edge (2–60 m, at most 60° oblique) of a road
  of the map – no core road or ramp of the level, no motorway or `trunk`, no bridge or tunnel, no track or footway –,
  grade at most 10 %. The yard height is the mean of the terrain, limited towards the road height where needed.
- Terrain: yard level including a 1 m margin, access as a straight ramp, a 10 m transition around; finer fill rows in
  the yard. Road terrain ends in front of yard and access (its large quads – up to 60 m wide, rows up to 20 m – used
  to hang into the yard at a slant, up to 2 m deep); across its own access the terrain of the target road continues
  and follows the ramp. Nearby (10 m) road terrain reaches the grid height at the edge completely – also against
  the ramp to a neighbouring carriageway. In the yard the floor and ceiling of prefab lanes neither raise nor lower
  the fill terrain (beside it at most with a 0.7 bank), and lowering against poke-throughs (fill quads reaching
  under a lower prefab) also leaves the corners on the yard alone and only lowers those beside it. The log checks the
  written terrain in the yard (expected: fill terrain 15 cm below the yard height, no road terrain).
- Storage (since v354): behind the spots lies a 4 m deep strip (the yard is then 42 m long, the row of nodes 8 m in
  front of the back edge) with objects by the kind of company – logistics: 20/40 ft shipping containers (some
  stacked two high), pallets with boxes, empty pallets, IBC tanks; retail: pallets, cage pallets, a container;
  construction: site containers, toilets, cement bags, pipes, reinforcing steel, planks, formwork, cement silo;
  chemicals: IBC tanks and containers. Groups (rows of equal objects) are random by weight but fixed per area; long
  axis along the back edge, 0.5 m in front of it, 1 m free at the sides, 1.2–2.5 m between groups; objects too deep
  stand across or are left out. 4 m stay free towards the spots. If the longer yard does not fit on the area, it
  goes without the strip. The objects come from the catalogue `props.jsonc` next to the writer (`--props`),
  generated with `scripts/props_catalog.py <extracted>/def/world <extracted with asset/props/…>`: only models of
  the base-game definitions (`model.base_share.sii`), sizes from .pmg/.pmd as for the building catalogue; the
  selection (token, variant, set, weight, row, stack) is in the script.
- Surface: asphalt parking lot (terrain material `509`, land cover "yard") on yard and access; buildings, trees and
  truck parkings keep their distance as from a depot.
- Dead ends: a road at which a yard access ends is a destination – the barrier in front of it goes, barriers only
  stand at the branches behind it that lead nowhere (Stokes Unterbrücklein: instead of at the west arm of the
  T-junction, `c79p0d`, now at `c119p0` and `c278p0`).
- Without a suitable place the spots stay in the prefab (log: "kein Platz auf der Fläche").

Unchecked in game: the yards on the real company areas (v352: accesses of 27–53 m across terrain, up to 10 % grade)
and the objects in the storage strip (v354). Supermarkets (depot kind "retail") get no yard – their loading dock is
in the prefab (since v369).

**Depot position on the area** (since v367–v369): if the company area spans a road, a spot on the other side of the
road than the largest building scores 150 m worse; on that building's side 60 % on the area suffices and the terrain
may span 3 m more (`OSM2ETS_MAINSIDE_RELIEF`). The access from the junction to the depot is 20, 30, 40 or 50 m long;
longer ones score slightly better (0.5 per metre), so the depot sits further back and leaves room for the car park in
front. Depots connect with the small T `mod_ger_47` and need only 29 m to a junction with a prefab. The writer prefers the end of a road from OSM to a junction of its own (bonus 40). Since v372 this
includes service roads of the company area that are only in the network for show, if they hang on a navigable road
(no parking aisles, no restrictions): when the depot uses one it becomes drivable and enters the GPS; its end may be
shortened by 10, 20 or 30 m for that (at least 20 m remain).

**Car parks on company areas** (since v370; off: `OSM2ETS_NO_CARPARKS=1`): ground-level car parks from OSM
(`amenity=parking`, also `access=customers`/`private`, not underground, multi-storey or rooftop) lying at least half
on a connected company area with a placed depot (intermediate format: `car_parks`) get the ground by `surface` as
land cover: asphalt (also without the tag) `509`, paving stones `share_105`, sett `share_33`, concrete `share_144`,
grass pavers `share_13`, gravel `share_37`, dirt `0`, grass `82`. On top lie blocks of the parking-space marking
"parked cars 02 empty" (`778` from `model.base_vehicle.sii`, base game; two rows of 16 spaces back to back,
10.2 × 40.4 m, a flat decal 4 cm above ground): end to end lengthwise, 6.5 m aisles across, along the long side of the
area (or across it), offsets in 2 m steps – the layout with most blocks wins. A block lies fully on the area (0.5 m
margin), clear of depots and yards (1 m), buildings (1 m), roads (1.5 m from the carriageway edge, footways 0.5 m)
and prefab lanes (3 m), with at most 1.5 m cut/fill and the same bank rule towards roads as the yards. The terrain is
level under the blocks (mean terrain on the area, pulled to the depot height within 1 m) with a 10 m transition. Where, away from
the depot, more than a third of the road edges at a car park lie 0.4–2 m higher or lower, it follows them (plane fitted through road
edges and terrain); otherwise a step would stand along the road. If only the end of the aisle drops, the car park tilts with it when that makes the step much smaller.
Smaller areas get the ground only. Edge rows (since v371; off: `OSM2ETS_NO_CARPARK_ROWS=1`): along the edges of the area lie rows of five spaces
(15.5 × 5.05 m), with a 6.5 m aisle in front clear of blocks, buildings and depots. The marking is the curve "at parking
lines" (`curve.at_2i00j`, `base.scs`; since v374) with start `d0_p_l_s`, centre `d0_p_l`, end `d0_p_l_e`, as SCS
places it in Eindhoven: base line on the edge of the row, spaces to the left of the curve direction (inwards), 3.06 m
wide; length 0.218 m + 5 × 3.06 m so nothing is stretched; colour 1 (white), view distance 200. Parked cars (since v373;
off: `OSM2ETS_NO_PARKED_CARS=1`): one hookup from the pool `traffic.parked.car.common` per space – 2 × 16 in the
blocks on the marking's 2.5 m grid, 5 per edge row (front 0.3 m before the base line) – node at the front, parked forwards, fixed seed, as SCS does it
(e.g. Eindhoven); the game spawns a car there or none at runtime. Over each car park lies the context area
`commerce_s` ("[context][zone] Commercial zone - small"): per the SCS wiki more cars park there by day than at night.
Unchecked in game: how the marking and the grounds look, which way the cars face, whether the pool delivers cars without a country definition at the spot.

At straight edges, stalls open towards a visible aisle that runs outside along the edge (car parks without a company, if a second row fits behind them), and a row
at an edge that an OSM aisle comes too close to is placed if 4.2 m to the next row remain (`EdgeRows`). At last every row is extended by up to three stalls at its ends, as far as it still fits (`Extend`). Where the
edge is a curve of short segments, each gets one or two stalls. The last stall of a row opposite gives way if the edge gains at least three stalls by that
(`SwapGain`), and extended rows keep the exit of rows at the edge clear.
Rows also stand along an entrance that is built as a road. If two parallel aisles are up to 1 m too close for two rows back to back, both
get narrower, down to 6 m between the cars. If the OSM lines are even closer, the rows still go between them back to back, as near as 1.75 m to
the line, provided that the aisle stays at least 4.5 m wide up to the row opposite. On a narrow car park an aisle of 4.2 m in front of a row at the edge is
enough; a house or yard behind it does not matter.

Parking bays beside a road (`parking=street_side|on_kerb|half_on_kerb|layby`, at most 7 m from its centre) are included beside every road of the map, not only
beside aisles. One at most 4 m deep moves to the edge of the road as built, which is often wider than in OSM and may run a few metres beside its line behind a
junction (`KerbBays`), follows its curve and ends with it. The cars stand in it one behind the other in driving direction, level with the road beside them; speed
limit signs stay out of it.

Car parks without a depot beside them follow the slope of the ground. The whole area is used: rows on both sides of the aisles from OSM (including plain service
roads on the car park) and along a one-way loop, the inside of large car parks filled up, cars parked parallel to the kerb in strips about 4 m wide. Every seventh
place gets a van (`traffic.parked.van`). Where the sidewalk of a road of the map (`sidewalk=*`) reaches into a car park,
the asphalt ends at it and the rows along that edge move back in one straight line (`CarParks.StraightBehind`). Where a footway runs off at an angle behind
an edge, a short row there lines up with the footway instead if at least two more cars fit (`FootRows`). The asphalt reaches under all of it
(`ParkEdges.Attach`), and every terrain quad under a parking row is painted as car park (`Landcover.RowFloors`). A quad is
painted as a whole: grid points beside the outline move onto it, and where a quad still lies on both sides, its free point goes to the spot that leaves the least area
painted wrong (`ParkEdges.Polish`). Where a gap between two rows, or at a corner, is just too short for another stall, the rows beside it move along their line by up to 3 m and
push the next ones, if that makes room (`CloseUp`; off: `OSM2ETS_NO_SLIDE=1`). Where a junction reaches
into a narrow strip beside a road, its rows move back into the grass by up to 2.25 m and the asphalt with them (`BackRows`). Car parks of 6000 m² or more get slanted bays for trucks between parallel aisles, every fourth with only a trailer – not
those for customers or permit holders.

Unchecked: what the building looks like per upgrade level.

## Buildings (SCS models)

ETS2 has no free-form buildings; osm2ets puts a ready-made SCS model (map item "Model") on every
OSM building (`building=*`) up to 300 m next to a drivable road of the level (`buildings.near_m`), on churches up to
1500 m (`buildings.landmark_m`).
For each building the Python part writes to the intermediate format (`buildings[]`):

- the smallest enclosing rectangle (centre, length, width, direction of the long side),
- the kind `kind`: house, apartments, garage, shed, industrial, commercial, retail, farm, church,
  silo, greenhouse, toilets (toilet building of a rest area) – from `building=*` (`building=greenhouse` under 60 m² is a garden greenhouse → shed); for `building=yes` (most buildings in Germany) from `shop`/`amenity`/
  `office`, the surrounding `landuse` area and the footprint (e.g. in a residential area under
  15 m² shed, under 40 m² or narrow and long (row of garages) garage, under 300 m² house,
  otherwise apartments),
- height from `height` or storeys from `building:levels` (rarely mapped),
- the direction to the nearest street (`street`) – from all OSM streets within 60 m, including
  those not in the map; motorways, driveways and parking aisles do not count.

L- and U-shaped industrial, commercial, retail and apartment buildings of 800 m² or more become up to four rectangles.

Left out: `building=roof`, `carport`, `construction`, `ruins`, `no` and others (`buildings.exclude`),
`building:part`, and a building whose centre lies inside a larger one (mapped twice).

**Greenhouses**: the base game has four greenhouse modules in the shared library (`greenhouse1/2_10m/20m`,
`/asset/props/farm/`, tokens 4024, 5428–5430): 9.3–9.7 m wide, 10.2 or 21.7 m long, type 1 5.9 m high,
type 2 3.1 m, each with the variants full, open, roof_full, roof_win. They get their own scale range
0.7–1.45 (spans and lengths of real greenhouses vary more; the factor 2 between the limits means every
size can be met with n modules) and up to 30 modules along and 16 across; the height stays within ±15 %.
`landuse=greenhouse_horticulture` areas without any mapped building get rows of greenhouses
(`osm` = area/row): along the long side of the area, 9.4 m wide, 2.5 m path between rows, 1.5 m margin,
each row as long as the area reaches over its full width (at least 10 m); `building=yes` inside such an
area counts as greenhouse.

Supermarkets (`shop=supermarket` or `building=supermarket` on the building, or a supermarket node inside it) get one of the two SCS
supermarkets `shop_supermarket_01_de`/`02_de` if their main body fits 50 × 56 m or 40 × 56 m at 80–115 % per axis: `osm2ets build` takes the
largest fitting rectangle along the walls instead of splitting the outline (`market_body`; small annexes may be missing). The canopy with
the entrance turns to the main entrance in OSM (`entrance=main`, else the nearest car park, else the street), the gates to
`amenity=loading_dock`. The variant with gates at ground level is used, not the one with a sunken ramp.
The ground around it is asphalt (`OsmBuildings.PaveCourts`): its `landuse=retail|commercial` area up to 20 m from the building, and the court
in front of the gates up to a road or car park within 8 m.

Car dealers (`shop=car` on the building or a node inside it) get one of the SCS car dealer models the
same way (`ChooseDealer`: car dealer 01 de, car dealer, cardealer1–3 mid), with the glass front towards the street. If none fits at
80–115 % per axis, the building is treated like any other.
The yard between the building and its car parks (up to 20 m away, no driven road in between) is asphalt (`_dealer_yards`).

For each building the writer picks from the catalogue `writer/Osm2Ets.Writer/buildings.jsonc` the
model of its kind (otherwise of a related kind) and variant whose footprint fits best – scaled by at
most ±15 % per axis, height included (churches 0.75 to 1.4; houses, garages and sheds that get no model this way 0.72 to 1.25). German models come first, then Austria, Switzerland, without
country, Benelux; a different kind weighs more than a different country. Among almost equally good
models the choice is spread by OSM ID (first the model, then the variant), and so is the look
(colour, material) – all pieces of one building get the same. If OSM gives neither `height` nor `building:levels`, a usual height
per kind applies (house 11 m, apartments and offices 14 m, shop 9 m …): models more than twice as high are then ruled out. Long halls and terraces are assembled from up to 8 identical models
along the long side, wide halls, stores, offices and farms also from up to 4 rows across (greenhouses:
see above).
The long axis follows the OSM rectangle, the front faces the street. Height:
lowest terrain point under the building; on slopes the model is raised as far as its plinth
reaches; where that is not enough (up to 12 m height difference) the terrain under it is levelled
(2 m margin, 12 m transition). Buildings keep 2 m to carriageways and to the surface of junctions (its reach beside the
lanes is measured on the models), 8 m to the lanes of interchanges and 3 m to depots. Where a carriageway lies more than 2 m
above or below the terrain, its embankment counts as well (6 m plus one and a half times the height difference, at most 20 m).
A house that stands too close moves up to 3 m aside, if possible not into a neighbouring house. If that is not enough, it is cut on
the side facing the road (at least 55 % remain), moves up to 6 m or shrinks down to 80 %. After that only the axis of a track
counts, and finally it may move up to 8 m. Left out are buildings for which that is not enough, without a fitting model, or with more than 12 m height difference underneath. A road that ends inside a building in OSM
(hall gate) stops 1 m in front of the wall; if less than 15 m of a visible piece remain, it is dropped. A house does not make
way for a road that leads up to it and ends there (cutting at walls off: `OSM2ETS_NO_END_WALLS=1`). `--buildings <file>` uses another
catalogue, `OSM2ETS_NO_BUILDINGS=1` turns buildings off.

Catalogue:
`scripts/building_catalog.py <extracted>/def/world <extracted-pmg> [<extracted-pmd>] > writer/Osm2Ets.Writer/buildings.jsonc`
reads from folders extracted with `osm2ets-writer extract` the model definitions
(`/def/world/model*.sii`), the geometry (`.pmg`: bounding box per part) and the model description
(`.pmd`: looks, variants and which parts each variant shows). Each model and variant becomes one
entry with the box of its visible parts – variants often differ a lot (annexes, storeys). Models
without `.pmd` are left out, as are variants for rows, corners and slopes (`left`, `corner`, `row`,
`connect`, `slope` …), empty ones and ones that do not reach the ground, and looks for other
regions (`fr`, `south`). The repository only contains tokens, names of variants and looks, kind,
country and dimensions, no game files. Only base-game countries (de, at, ch, be/lux, nl, uk, cz)
and base-game models without country (American ones, shared with ATS, only as halls, silos and
tanks; the greenhouse modules from the shared library as greenhouses); DLC models, sprites, ruins, signs,
landmarks, lighthouses, corner houses and the like are left out.

Limits:
- The base game has no model for single garages and very small sheds: they get a scaled-down shed, or stay away
  below about 4.7 × 3.3 m (126 of 1560 buildings in the test area have no model).
- Which local axis is the front of an SCS model is unverified (catalogue: `front`, `"-z"` assumed;
  `"+z"` turns all buildings around).
- Houses, flats, sheds and halls from 90 m² that fill less than 78 % of their rectangle become up to three rectangles at least 6 m wide, so
  that the yard and what stands in it stays free. Of two buildings whose rectangles overlap by more than 2 m², one is cut back at that
  side (at most 40 %). Other shapes, roof shape, colour and material from OSM are not reproduced; some SCS
  models are clearly taller than village houses (e.g. `village_close_03_de`, 15.5 m).

## Forests and trees

Forests (`landuse=forest`, `natural=wood`, `landcover=trees`, also multipolygons with clearings), tree
rows (`natural=tree_row`) and single trees (`natural=tree`) go into the intermediate format (`forests[]`,
`tree_rows[]`, `trees[]`, plus `forest_near_m`) as far as they lie at most `forests.near_m` (300 m) from a
road of the map (railways do not count) – forests also when a road of the map runs through them.
Outlines are simplified to 5 m, forests under 500 m² are dropped. Foliage from `leaf_type`
(`broadleaved`, `needleleaved`, `mixed`, `leafless`); without it from the genus (`genus`) or
`leaf_cycle=evergreen`, otherwise mixed forest (forest) or broadleaved (tree).

The writer shows forests as tree walls, the inside stays empty. Walls stand
- at forest edges (also around clearings) up to 300 m from the roads of the map,
- on both sides of every road of the map that runs through a forest – where the forest edge is more
  than about 24 m away (otherwise the wall stands at the forest edge).

A wall consists of five parallel rows of 3D trees from base-game vegetation curves, 1.5 to 18.5 m from
the edge: undergrowth in front ("BI N - roadside forest undergrowth"), behind it by foliage spruce and fir
("BI spruce school tall", "silver firs 1 tall"), beech, birch and maple ("beech trees tall alley", "BI N -
roadside forest medium", "slim birches"), mixed forest (birch/larch/spruce, beech, spruce) or, for
`leafless`, semi-dry young trees ("sparse young trees semidry"). Each row is a chain of Curve items whose
nodes lie on the terrain; a piece is at most 60 m long and short enough that the line between its nodes
stays at most 0.3 m above or 1 m below the terrain. Kept free: 6 m beside carriageways (4 m beside paths),
12 m around prefab lanes, 4 m around buildings. Tree rows become one row (beech, spruce or mixed).
Single trees become base-game tree models (measured from the game files): beech (13.4 m high, for
`genus=Fagus`/`Carpinus`), oak (19.6 m, `Quercus`), large broadleaved tree (29.3 m), fir (28 m,
needleleaved) and dead trunks (7.8 and 4.5 m, `leafless`). With `height` the model whose height fits
best, scaled to the height (0.6–1.4); without data beech or oak by OSM ID, ±15 % size, rotation by OSM
ID. The trunk stands at least 1.5 m from the carriageway and the crown overhangs a carriageway by at
most 2 m (paths excepted); not on prefab lanes (6 m) and not in buildings. A tree in the way is moved
as little as possible (up to 10 m), at equal distance keeping its model rather than a smaller crown (beech
instead of oak); if that is not enough it is dropped. `OSM2ETS_NO_FORESTS=1` turns forests, tree rows, single trees and
orchard trees off.

**Orchards** (`landuse=orchard`, from `landcover[]`, up to 300 m from the route like the forests): apple
trees of the base game (`model.dlc_fr_314`/`315`, vegetation models "appletree 01/02 fr" – the files are in
`base.scs` despite the name; 5.9 and 6.4 m high, crowns about 8.5 × 6.8 and 5.0 × 4.5 m) in rows along the
long side of the area, 10 m apart within a row and 12 m between rows (the SCS building scheme
"apple trees 01 fr" uses 12 m), shifted by up to ±1.5 m, trunk at least 2 m inside the area, size
0.85–1.1, random rotation. Where the crown does not fit (road, building) the smaller tree is tried, else
the tree is left out. Single trees with `genus=Malus/Pyrus` also become apple trees; apple trees never
stand in for other broadleaved trees.

Limits: whether the trees of a curve stand on the terrain in game or follow the curve line is
unverified. Forests farther than 300 m from the route are missing (no far tree walls; the base-game far
wall models are flat walls 19–29 m high along the curve line).

## Terrain material (grass)

All terrain – fill terrain, road terrain, prefab terrain – gets the material "grass ger main"
(`terrain_mat.34`; before: TruckLib's default "dirt"); the game's German detail vegetation (grass tufts,
flowers) grows on it. Land cover areas from OSM (`landcover[]`, whole file, outlines simplified to 3 m,
under 100 m² dropped – `landcover` in the profile) paint the quads inside them differently:

| Kind | OSM | Material |
|---|---|---|
| `lawn` | `landuse=grass/village_green/greenery/recreation_ground`, `landcover=grass`, `leisure=park/garden/golf_course`, `leisure=pitch` (grass/no `surface`) | "grass green main" (82) |
| `meadow` | `landuse=meadow`, `natural=grassland` | "grass flowers main" (77) |
| `orchard` | `landuse=orchard` | "grass flowers main" (77), apple trees see "Forests and trees" |
| `farmland` | `landuse=farmland` | field materials, see below |
| `farmyard` | `landuse=farmyard` | "generic dirt gravel 01" (`share_516`) |
| `vineyard` | `landuse=vineyard` | "grassland grass rows 01 01" (`share_288`) |
| `nursery` | `landuse=plant_nursery` | "agricultural soil grass rows 01" (`share_331`) |
| `greenhouse` | `landuse=greenhouse_horticulture` | "generic gravel 01 01" (`share_37`); greenhouses see "Buildings" |
| `heath` | `natural=heath` | "grass droughty main" (80) |
| `scrub` | `natural=scrub` | "dirty grass" (24) |
| `bare` | `landuse=quarry/landfill/construction/brownfield`, `natural=bare_rock/scree/sand` | "dirt" (0) |

**Fields**: each `landuse=farmland` area gets one picture from the "agricultural …" materials of SCS's
shared material library (`terrain_material.base_share.sii`): wheat green, young, ripe, stubble, maize, rape,
green field, ploughed, row crops. `crop=*` from OSM decides where present (cereals → one of the wheat
pictures, maize, rape, potatoes/beet/vegetables → row crops, grass/clover → green field), otherwise the OSM
id picks one, weighted and reproducible. Fields within 80 m of a road of the map get the near variant,
up to 300 m "mid", beyond "far". Furrows and planting rows (fields, orchards, vineyards, nurseries) follow
the long side of the area: the Python side writes `angle` (smallest enclosing rectangle), the writer turns
the material per terrain side against the direction of the road or strip, in steps of 15°. (Earlier
versions said field textures only existed in DLCs – wrong: the legacy field materials carry `dlc_fr_…`
names, the shared library also has its own.)

The centre of each quad counts; where areas overlap the smaller one wins, already painted quads (stone
under bridges, bed of water) stay. `OSM2ETS_NO_LANDCOVER=1` keeps the old material. Unverified: the look of
the chosen materials, that the shared "agricultural" materials are available without DLCs, the direction of
the material rotation (`OSM2ETS_FIELD_ROT_SIGN=-1` turns the other way, `OSM2ETS_FIELD_ROT_OFFSET=90` turns
rows across) and the quad order (column by column, rows outwards within a column – derived from the SCS map
as for the stone under bridges). The first row of road terrain at the carriageway edge keeps the base
material.

## Speed limits

OSM `maxspeed`, `maxspeed:forward`, `maxspeed:backward` are read per direction (intermediate: `speed_forward`/
`speed_backward` per run). `none` and implicit rural/motorway limits (`DE:rural`, `DE:motorway`, also as
`source:maxspeed`/`maxspeed:type`) mean "no posted limit" (the game's country default applies); `DE:urban` = 50.
The writer places German signs whose sign model carries a traffic rule (table `speed_limits` in `mapping.jsonc`)
at every change and again after each prefab/road start (assumption: unverified whether the game resets limits at
junctions); end sign only after a numeric limit. Right side, 0.8 m outside the model edge, rotation = travel
direction (as in the SCS map); dual carriageways with 2+ lanes also on the left. Town signs: OSM nodes `traffic_sign=city_limit` (or `DE:310`) are snapped to the nearest map road (25 m; only to the OSM ways the node belongs to, if any); the
town start is the single trip leaving the point with a limit up to 50 (else derived from rural values, from
`landuse=residential` ahead, or the direction to the `place` node of the same name). A transition prefab with two nodes
(lane change) counts as through road: the sign stands before it, the urban area starts with the prefab, and a different limit
behind it applies right from its end (sign at least 4 m away from the town sign). A limit sign is dropped only if its stretch starts at the town
sign (within 10 m) with 50 (start) or 100/none (end). The town sign alone does not switch the game to "urban"
(tested), so – as in the SCS map – traffic areas with a `[context][urban]` rule (`village_area`, `city_area`,
`city_xl_area`) cover the roads between the town signs (flood over the road network up to the next town
signs, not over motorways or roads with rural limits, at most 8 km). Inside, 50 signs are omitted unless a
different limit precedes them. Town sign nodes on a way stay road vertices (a road item starts at the sign); areas
extend 2 m beyond. Town names use the SCS sign templates `sign_templ.694`/`695` (text fields as in the SCS map);
nameless signs (or names with digits) take the nearest `place` on the town side; long names use the narrow font or two lines.
The lettering is unverified in game; without it: drop the two `city_…_template` entries in `mapping.jsonc` (or
`OSM2ETS_NO_SIGN_BOARDS=1`, which also drops the direction signs).

Signs stand on the finished terrain (`Ground.cs`): they follow the ground from 1.2 m below to 1.5 m above the carriageway (down to 2.4 m
below they stand 1.2 m lower than the carriageway) and stay at carriageway height on higher slopes. Spots are preferred where the ground differs by at most 0.6 m (off: `OSM2ETS_NO_SIGN_GROUND=1`) and lies
at least 0.35 m below the lower edge of a board, underneath and up to 5 m in front of it. If the search range has none, the slope is lowered
there (off: `OSM2ETS_NO_SIGN_NICHES=1`). The space beside carriageways is checked on the curve as built (`RoadBands.cs`).

## Lane markings

**Lines:** The road templates have one variant per marking; without one the game takes the first, for `ger1` a solid centre line everywhere. `markings` in
`mapping.jsonc` picks it from OSM and the location (`Markings.cs`):

| Case | `ger1` |
|---|---|
| `lane_markings=no`; if not tagged, residential, minor and service roads without `lanes` ≥ 2 | `no_lanes`: no markings |
| `overtaking=no` | `single_de`: solid centre line |
| in towns (inside or up to 20 m beside residential, commercial and industrial areas) | `city_de`: centre line without edge lines |
| outside towns | `broken_de`: broken centre line, edge lines |
| outside towns over roughly the last 45 m before a junction | `warn_de`: warning line |

Templates with more lanes (`ger24`, `ger25`, `ger26`, `ger29`) only know "in towns" and "none". Motorways and ramps stay as they are. These are the
variants that the German roads of the SCS map carry as well.

**Turn arrows** (`TurnArrows.cs`) from `turn:lanes` (also `:forward`, `:backward`): before every arm of a junction prefab that carries such a way, the first one
6 m before it, at most three in a row at 22 m intervals, in the middle of the lane (`turn_arrows` in `mapping.jsonc`, checked against the arrows of the SCS
map). Only where the road of the map has as many lanes in that direction as the OSM way; the log counts the other arms. Off: `OSM2ETS_NO_TURN_ARROWS=1`.

## Roadside objects

`StreetItems.cs` places small objects from OSM that stand at most 60 m beside a road of the map (`street_items` in `mapping.jsonc`):

| OSM | Model |
|---|---|
| `highway=bus_stop` | bus stop sign (on the sidewalk of the road, if it has one); with `shelter=yes` or a separate `amenity=shelter` (`shelter_type=public_transport`, up to 30 m) a shelter; a bench with `bench=yes` (not with a shelter, which has one) and with `bin=yes` the sign that has a bin on its post. `departures_board=no`: sign without timetable, the bin stands beside it |
| `highway=street_lamp` | German street lamp `lamp_01_ger` |
| `amenity=post_box` | yellow post box; the game has no German one, it is the French one |
| `amenity=recycling` | one container per material (`recycling:*=yes`) side by side: glass in the large container, the rest in bins; a glass container if nothing is tagged. No recycling centres |
| `emergency=fire_hydrant` | pillar hydrant; `underground`, `wall`, `pipe` and `pond` are left out, there is nothing to see or no matching model |
| `emergency=phone` | orange emergency phone |

They stand where they are in OSM and, as in the German sectors of the SCS map, face the nearest road or the oncoming drivers; `direction` takes precedence. The
roads of the map are often wider than in reality: what would stand on the carriageway moves to its edge, at most 9 m, also beside junctions. If there is no
room (house, company depot) it is left out. The log counts what was placed and left out; `OSM2ETS_ITEMDBG=1` lists every object. Off:
`OSM2ETS_NO_STREET_ITEMS=1`.

## Platforms

`Platforms.cs` builds `railway=platform` beside the tracks of the map (`platforms` in `mapping.jsonc`). The base game has no ready model that fits (only a roof on
columns and Italian platforms roofed over their full length), so, as at stations of the SCS map, stretched kerb curves lie on top of each other: `blkw_14006` with a light
edge on top, `blkw_14004` below it down into the ground, four layers at most. Width and length come from OSM. The edge follows the track as built, 1.7 m from its centre; if
the platform lies more than 3 m away in OSM, the distance from OSM counts. With a track on the other side too it reaches up to that one. Height: `height=*`, otherwise 0.55 m above the
rail. It gets narrower beside roads, and there is a gap where a footway of the map crosses the track. Buildings, trees and terrain keep clear.

Paving follows `surface=*` (`platforms.surfaces`), paving stones if untagged. Equipment follows the OSM tags of the platform: `shelter=yes` a shelter, `bench=yes` a bench every 60 m, `bin=yes` a bin beside each, `lit=yes` a lamp every 25 m (unless street lamps
are mapped there). The shelter stands in the bay of the outline; a narrow platform without one gets a bay behind it. Each platform has one width, and its ends are
vertical. Footways that end at it lead right up to it (from the front to the middle of its end, from the side to its rear edge) and rise to its height before it, at
8 % where the way is long enough (`Platforms.Reach`). The log lists what was left out; `OSM2ETS_PLATFORMDBG=1` lists every piece. Off: `OSM2ETS_NO_PLATFORMS=1`.

## Walls

`Walls.cs` builds `barrier=wall` as curves on the finished terrain (`walls` in `mapping.jsonc`): `wall=noise_barrier` as a noise barrier, likewise walls without
`wall=*` that are at least 50 m long and run for 70 % within 40 m of a motorway or trunk road; `material=concrete` as a concrete wall, everything else as a stone
wall. The models were chosen by name only, `look` per model (default `default`; the stone wall only knows `light` and `dark`); `height` is read but not used. A wall too close to a road of the map moves up to 6 m to its edge. It stays open where a
road crosses it, inside houses, beside bridges with lower ground and on slopes above 70 %. Farther than 60 m (noise barriers 150 m) from any road and on bridges
(`layer` > 0) it is left out. Off: `OSM2ETS_NO_WALLS=1`.

Retaining walls (`barrier=retaining_wall`, lower on the right of the line) stand on the lower ground and are 1 or 2 m high, depending on the step in the terrain of the
map (`retaining_1m`, `retaining_2m`; `height` = model height by the name of the variant). Higher steps get up to four rows on top of each other. They do not change the
terrain itself.

## Fences, gates and lift gates

`Walls.cs` builds fences (`barrier=fence`) by the same rules as walls: `fence_type=wood|split_rail` as a wooden fence, everything else as a green wire fence. They also stay
open at gates (2.5 m either side), on company yards and parking rows and farther than 150 m from any road.

`Gates.cs` places `barrier=gate` and `barrier=lift_gate` (`gates` in `mapping.jsonc`) across the road of the map within 3 m, for gates in a fence also across
one that crosses it within 12 m, otherwise in the fence itself. They are closed
only where nobody can drive: on roads that are only visible, on roads with restricted access and in fences. On drivable roads, and on restricted
or only visible ones that lead through to a motorway in both directions (the arms without a dead-end barrier), they stand open: the barrier to the right of the carriageway, the gate as a sliding gate that is always open (gate item `sld_01`,
`gate_open` in `mapping.jsonc`), slid to the right or, without room there, to the left; without 20 m of room on
either side a 6 m wide swing gate (`rot_01`, `gate_open_narrow`) takes its place, and without room for that none. A gate inside a junction area moves along the road up to 12 m out of it; footways and company yards stay clear. Full-height turnstiles
(`barrier=full-height_turnstile`) stand only in a fence or on a footway; the fence comes within 1 m. The models were chosen by name;
their width and front were not measured, apart from the opening of the sliding gate (10 m), taken from its places in the SCS map. Off: `OSM2ETS_NO_GATES=1`.

## Pitches, helipads and loading docks

`Pitches.cs` puts a model on every pitch and helipad from OSM near the route (`pitches` in `mapping.jsonc`): of two football pitches the one that fits the area
better, stretched within its limits. Beside a road or a depot it shrinks to 70 % at the least, otherwise it is left out, as on ground that is too steep. The ground
below is levelled; buildings, trees and car parks keep clear. The size of the pitches was only read off SCS's own map (50 placements), not measured on the model.
At a loading dock a parked trailer stands with its rear at the wall of the building model, if the building is on the map and the space in front is free.
Off: `OSM2ETS_NO_PITCHES=1`.

## Signs at junctions and exits

Models in `mapping.jsonc` (`signs`), text boards with the templates from `/def/sign/templates.sii` (`SignBoards.cs`). Position, rotation and use of
the text fields were measured in the German sectors of the SCS map; TruckLib writes such signs byte for byte (checked on 3189 German boards).
They are not verified in game yet.

- **Give way/stop:** from `highway=give_way|stop` (`direction=forward|backward`, else the direction of the one-way road) on the arm the node leads
  to (within 30 m), nowhere else. Traffic with priority there gets
  "priority road" (sign 306): in towns (up to 50 km/h, residential roads) 10 m before the junction, outside right behind it. "Priority"
  (sign 301) only stands where OSM has `traffic_sign=DE:301`; that approach then gets no sign 306.
  `"derive": true` under `signs` in `mapping.jsonc` adds signs by road class where OSM says nothing: roads joining a higher one from `tertiary`
  up, ramps and motorway entries – unless the prefab itself gives that arm priority.
- **No entry** on both sides at the end of one-way roads, **motorway/end of motorway** at interchanges.
- **Maximum height** (sign 265) before bridges whose lower road has `maxheight` below 4.5 m: on the right, 8 m ahead, one per
  direction; with bridges close behind each other only before the first. If a junction lies right at the bridge, the sign stands
  behind it at the edge of the bridge, otherwise ahead of it on the road leading straight in. If there is no space at all, the log names the place. The
  game has no such sign with a number, so the writer computes model and picture itself and puts them into the mod next to the
  map: `model/osm2ets/max_height_38.*` (per height, rounded down to 10 cm) and `def/world/sign.osm2ets.sii`. **Both must be part
  of the mod**, otherwise the sign is missing. Setting `signs.max_height` (prefix of the names; omit or `null` = none).
- **Exits** (`highway=motorway_junction` and every other branching ramp): announcement with number and name at 1000 m, for interchanges also at
  2000 m, advance sign at 500 m, countdown markers at 300/200/100 m, exit sign at the start of the exit lane, "Ausfahrt" in the gore as
  soon as it holds the 3.8 m wide board with some distance (5.2 m, at most 100 m behind the fork, else at the widest spot). Where a ramp
  splits or the motorway ends there are two boards. Rest areas: P (and WC) with the name. Distances count from the start of the exit lane and
  are rounded on the board; where OSM has a sign on the approach (`traffic_sign=destination`), the board stands there.
- **Direction signs** from `destination`, `destination:ref`, `:colour`, `:symbol`, `:lanes`, per direction and from `destination_sign` relations:
  arrows at the far corner of the side road, a board opposite roads that end, an advance sign before roads leading to the motorway. Numbers only
  of A and B roads. Relations with `distance` become distance boards (the farthest and the two nearest targets).
- If a name does not fit even in the narrow font, the board is left out. The width of the game font is estimated (calibrated on the boards of
  the SCS map).

Off: `OSM2ETS_NO_SIGNS=1` (all), `OSM2ETS_NO_SIGN_BOARDS=1` (only boards with text, town names included). `OSM2ETS_SIGNDBG=1` logs the matching.

## Town names (world map)

For each place (OSM `place=city/town/village` with a name, that a company, garage or fuel station of the map belongs to, whose town sign stands on a drivable road, or with a drivable road within 400 m, larger
places up to 10 m × √population; a motorway just passing by does not count; hamlets and suburbs with a town sign count as a village) the writer sets a city
area (shown on the UI map) and writes its own city definition to `def/city.<mapname>.sii` (default `../def`
next to `--out`, or `--def-out`), built like the smallest SCS cities (`/def/city/*.sui`); tokens `o2_…`.
Places known only from town signs get the centre of their urban area. Put `def/` next to `map/` in the mod folder.

If the models (`.pmd`) are available in `--prefab-dir` or `--game`, the writer checks look and variant of every placed prefab and warns about names the
model does not have ("Unknown look name …" in the editor).

If the `--out` folder is called `map`, the writer also puts `manifest.sii`, `mod_description.txt` and `LIESMICH.txt` (readme) next to it,
so that the game lists the folder (or a ZIP of it) in the mod manager. Existing files are kept; `--mod-version v12` sets the version
shown (default 1.0). Pack the whole contents of the folder, with `manifest.sii` at the top level.

## Water

Water areas from OSM go into the intermediate format (`water[]`, whole file, outlines simplified to 1.5 m,
under 20 m² dropped – `water` in the profile):

| Kind | OSM | Water colour (`terrain_color.water.sii`) | Bed |
|---|---|---|---|
| `pond`, `basin`, `water` | `natural=water` + `water=pond/basin`, `landuse=basin`, `natural=water` without (known) `water=*` | "green_02 01m" | "muddy ground" (20) |
| `lake`, `reservoir`, `lock` | `water=lake/oxbow/reservoir/lock`, `landuse=reservoir` | "green_01 05m" | "muddy ground" |
| `wastewater` | `water=wastewater` | "brown_01 01m" | "muddy ground" |
| `river` | `water=river/stream/canal/ditch/drain`, `waterway=riverbank` | "green_02 01m", material with small waves | "riverbed wet 01 sandy soil 01" |
| `pool` | `leisure=swimming_pool` (not `indoor=yes`, `covered=yes`, `location=indoor/roof/underground`) | "blue_01 05m" | "artificial tiles 01" |
| `kneipp` | `amenity=kneipp_water_cure` | "clear_01 05m" | "pebble stones" (29) |

The writer (`Water.cs`) builds each area like this:

* **Water level**: 0.15 m below the lowest point of the shore (terrain grid every 2 m along the outline,
  including the slopes next to prefabs); roads (no bridges/tunnels) up to carriageway edge + 12 m from the
  shore count with their carriageway height − 0.5 m, so no water lies above a road. River areas take the
  lowest shore point within 150 m per place.
* **Bed**: every grid height is post-processed like the building pads: inside the outline it drops from
  0.35 m above the water level with the bank slope of the kind (0.35, wastewater 0.8, pools/Kneipp 2) down to the depth
  (ponds 1.2–4 m by size, lakes +1 m, pools 1.6 m, Kneipp 0.5 m); outside, up to the overhang of the water
  strips, at least shore height, and higher terrain is tilted towards the shore (slope 0.5, fading out over
  8 m). Prefab slopes and underpasses still apply on top. Edges where two areas touch are not shores.
* **Water surface**: flat terrain strips running east-west, 4 m wide (1 m next to other water closer than
  6 m – dams between fish ponds), each as long as the area reaches within the strip; material "transparent
  water calm 01" (`wtr_tran_15`), colour = palette/visible depth/foam as in `terrain_color.water.sii`, no
  collision, no detail vegetation.
* **Shore shape**: around each area (bounding box + 3 m) the fill terrain uses fine rows (1 m across, 4 m
  along, 2 m at small pools, pools and ponds next to other water); road terrain ends 7 m before the shore
  (at least 3 m wide) – its rows get 6–10 m wide further out. Quads inside the water get the bed material,
  quads up to 1.5 m outside lose their detail vegetation; trees keep 1–2 m away from water.
  The fine rows near water are merged without the height check used for the other fill pieces (centre line
  linear within ±0.4 m): their shape comes from the height points of every row, the centre line included.
  With the check, every row fell apart into several pieces at every shore and channel
  (`OSM2ETS_FILL_WATERLINEAR=1` turns it back on).

Test area Bayreuth-Nord: 257 of 273 areas (16 outside the terrain grid), 3286 water strips, 35 ha; the
map grows from 84 to 96 MB (fill terrain 31 900 → 39 900 pieces; 93 MB without the height check in the
fine rows). Checked offline against the written
terrain: water visible outside the OSM outlines 342 m² (sub-metre seams at the shore), 11 m of the 36.6 km
water edge end above terrain lower than the water level by more than 5 cm; about 5 % of the outlines stay
dry (shore slightly inside the outline, e.g. at roads on a dam right next to a basin). `OSM2ETS_NO_WATER=1`
switches water off. Unverified: that SCS builds water this way (flat terrain with water material), the
colour encoding (alpha 0 as in editor maps), depths and materials; flowing water has no stream direction
(the strips run east-west).

### Watercourses

Rivers, canals, streams and ditches mapped as lines go into the intermediate format (`waterways[]` with `osm`,
`kind`, `name`, `width` in m, `points` [x, z] in way direction; simplified to 0.5 m – `water.waterways` in the
profile, `kinds` selects the kinds):

| Kind | OSM | Width without `width=*` | Water (material) | Bed |
|---|---|---|---|---|
| `river` | `waterway=river` | 12 m | "transparent water small waves 01 stream" (`wtr_tran_03`) | river bed (`share_263`) |
| `canal` | `waterway=canal` | 10 m | "transparent water calm 01 stream" (`wtr_tran_02`) | "muddy ground" (20) |
| `stream`, `tidal_channel` | `waterway=stream`, `waterway=tidal_channel` | 2 m, 4 m | as canal | "pebble stones" (29) |
| `ditch`, `drain` | `waterway=ditch`, `waterway=drain` | 1.5 m | as canal | "muddy ground" (20) |

Left out: underground sections (`tunnel=*` except `no`, `location=underground`), penstocks
(`usage=penstock`), `waterway=derelict_canal` (abandoned canal, mostly dry) and sections inside a water area
(the area draws them); the other `usage=*` values (transmission, irrigation, headrace, tailrace, spillway)
change nothing. The writer (`Waterways.cs`) builds each watercourse like this:

* **Water level**: along the line every ≤ 2 m the terrain grid, the minimum over ±5 m, per kind 0.4 m
  (ditch) to 1 m (river) below it; then the monotone envelope max(running minimum forwards, running minimum
  backwards). The level thus falls in at least one direction, whatever the way direction: in the test data
  whole streams were drawn against the slope (Haselbach), and a running minimum in way direction dug gorges up
  to 78 m deep there.
* **Hidden**: where the level would lie more than 2.5 m (rivers and canals 4 m) below the terrain, under
  roads without bridge or tunnel and under prefabs (half carriageway + 1 m + half channel: culvert), leftovers
  under 20 m. Likewise whatever cannot be seen from any drivable road: line of sight from an eye 2.5 m above the
  carriageway (every 20 m, sight-only pieces excluded) to the line (terrain there + 0.5 m), at most 1000 m, not
  topped by the terrain grid, nor by forest (the map's OSM forest areas, assumed 15 m, the first 10 m at the
  roadside and 5 m at the stream left free) and buildings (their height, else levels × 3 + 2 m, else 8 m); checked every ~10 m, a visible point counts for
  ±10 m. Drawn sections run downhill (assumption: the material flows in item direction).
* **Channel**: the terrain grid is lowered to the bed up to half the width (at least 1.5 m so the 2 m grid
  hits it; 0.3 m below the level for ditches up to 1.5 m for canals), next to it a 2 m bank at least 0.35 m
  above the level, beyond it slope 0.6, back to the terrain after another 3 m (no step). Fill terrain with
  fine rows along the line (1 m across, 2 m along; 4 m for channels from 6 m width), road terrain ends 7 m
  before the channel (at least 3 m wide).
* **Water**: terrain items along the sections (≤ 25 m) at water level, as wide as the channel plus 1.5 m per
  side under the bank, no collision, no detail vegetation. Bed quads get the bed material, up to 1.5 m beside
  them no detail vegetation; trees keep their distance.

Test area Bayreuth-Nord (L1, before the sight check): 308 lines, 93.7 km drawn (streams 73.0, rivers 11.9, ditches 8.8 km) in 6518
water items; hidden 10.5 km too deep below the terrain and 0.2 km under roads. The cause of the hiding is the
terrain model: Copernicus GLO-30 is a surface model (forest, buildings), the grid is smoothed and blended to
road embankments; narrow valleys are missing. In the test area the elevation model is missing entirely south of
50.0° N – 17 % of the watercourses are hidden there, 6 % north of it. Checked offline against the written
terrain: centre line 99.5 % visible (median water depth there 0.5 m), 1.2 % of the water edge ends above
terrain lower than the water level by more than 5 cm. The map grows from 93 to 149 MB (fill terrain 39 900 →
59 300 pieces). With the sight check 24.4 km remain (no river from the L1 network: the Red and White Main lie
more than 500 m away in their valleys), the map has 108 MB. `OSM2ETS_NO_WATERWAYS=1` switches watercourses off. Unverified: flow direction and look of the
materials, colours, depths.

### Invisible terrain

Fill terrain is only built where it can be seen from the drivable network (`Viewshed.cs`): eyes 2.5 m above
the carriageway every 20 m (sight-only pieces excluded), rays up to 1200 m per eye over a 20 m raster; a cell
is visible if its terrain (+ 0.5 m) is not below the steepest viewing angle so far. Only terrain blocks, not
forest or buildings (you see the ground under trees). Visible cells are grown by 60 m (ridges, seams). So no
fill terrain is built behind mountains or further than ~1140 m from every road (fill terrain has a 1000 m view
distance). Test area Bayreuth-Nord (L1): 64.8 % of the area is left out – almost all because of distance (62 %
lies more than 1200 m from every road), ~3 % behind mountains; fill terrain 41 200 → 25 500 pieces, map 108 →
63 MB. Objects: per cell the height something must reach above the terrain to be seen is computed as well; models,
buildings and curves (trees, hedges, fences; at start, middle and end) with an assumed height of 25 m and the
water strips of basins (like terrain) are deleted where that is not enough. Roads, prefabs, signs, city and
traffic areas stay. Test area: 1771 water strips deleted, no models/curves (all lie close to roads), map 62 MB.
`OSM2ETS_FILL_ALL=1` fills everything again and deletes nothing. Unverified in game: whether a void is visible
anywhere (crests, bridges, free camera).

## Roadmap

1. Close remaining terrain gaps (gores, prefab edges), cut slopes next to lowered roads.
2. Remaining junctions: Y prefabs; switches, level crossings at farm tracks, overhead wires, sidings.
3. 3-lane interchanges, left-hand ramps, motorway interchanges.
4. Bridge models, terrain material/vegetation from OSM land use, higher-resolution DGM1;
   buildings: garages/sheds, check the front side.
5. Larger areas: measure run time and memory for a federal state or all of Germany.
6. Levels that build on each other: download L1, add L2 etc. for a denser network. For that,
   L(n+1) must take over the roads of L(n) unchanged (same UIDs, heights, prefabs) and only
   continue them; the visible pieces are the first step. Untested: how the game loads two map mods
   with the same sector files (presumably the higher one replaces the lower one completely – then
   an L2 package would have to bring the L1 content of its sectors along).

## Licences

- Python part (`osm2ets/`, `tests/`, `scripts/`): GPL-3.0-or-later (`LICENSE`).
- Writer (`writer/`): GPL-2.0-or-later (`writer/LICENSE`), because TruckLib is licensed
  "GPL v2" without "or later". GPL-3.0 code may not be distributed combined with
  GPL-2.0-only code. This is an assessment, not legal advice.
- Map data: © OpenStreetMap contributors, ODbL 1.0 (openstreetmap.org/copyright). A map
  generated from it needs this attribution. Whether a distributed ETS2 map counts as a
  "Produced Work" or a derivative database (then share-alike) is not settled here.
- Heights: depending on the model used, e.g. Copernicus DEM GLO-30 (© DLR e.V. 2010–2014 and
  © Airbus Defence and Space GmbH 2014–2018, Copernicus programme) or DGM1 Bayern
  ("Datenquelle: Bayerische Vermessungsverwaltung – www.geodaten.bayern.de", CC BY 4.0, with a
  note that the data was modified). `osm2ets dgm-bayern` writes source and licence as tags into
  the GeoTIFF.
