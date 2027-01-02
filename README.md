# osm2ets – OpenStreetMap → Euro Truck Simulator 2

[Deutsch](README.de.md) · **English**

Generates ETS2 map files from OpenStreetMap data at a selectable scale (default 1:1).

```mermaid
flowchart LR
    A[OSM file<br>.osm.pbf] --> B[osm2ets build<br>Python]
    B --> C[map.ets.json<br>intermediate format]
    B --> D[map.geojson<br>check in QGIS]
    B --> E[map.report.txt]
    C --> F[osm2ets-writer write<br>C# + TruckLib]
    F --> H[name.mbd + sectors<br>ETS2 map]
```

## Status (January 2027) – please read first

**Fresh start: this version generates the landscape and the roads of level L1 (motorways) with their junctions.**
Signs, depots, buildings and railway tracks are still missing and are being rebuilt step by step. The previous generator is in the branch
`old`.

| Part | from OSM or the elevation model |
|---|---|
| Terrain | elevation model (`--dem`, `--dtm`), 10 m grid |
| Motorways | carriageways exactly on the OSM line, with embankments, cuttings and bridges |
| Other roads (in L1: what is visible from the route) | classified roads, ramps, roundabouts, local and residential roads, service roads, parking aisles, tracks, foot and cycle paths |
| Junctions | own prefabs shaped by the roads that meet there, from the farm track to the motorway exit, with markings, traffic, map and GPS |
| Ground material | fields, meadows, lawns, farmyards, orchards and vineyards, heath, scrub, bare ground |
| Water areas | ponds, basins, lakes, swimming pools, river areas |
| Watercourses | rivers, canals, streams, ditches |
| Forest and trees | forest edges, tree rows, single trees, orchards |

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
osm2ets build -i test.osm.pbf -o build/test \
    [--bbox minLon,minLat,maxLon,maxLat] [--dem terrain.tif …] [--dtm dgm.tif …] [--level L1] [--scale 1] [--origin lon,lat]
```

Output: `map.ets.json`, `map.geojson` and `map.report.txt`. The GeoJSON file shows the areas, lines, junctions and trees that go into the game
(colour it in QGIS by `layer` and `kind`). The map area is `--bbox`; without it, the extent from the OSM file header. Without an
elevation model the terrain is flat.

Elevation model: e.g. the free Copernicus DEM GLO-30 tiles (1° × 1°, GeoTIFF). Attribution
is required for distributed maps (see the Copernicus licence). GLO-30 is a surface model
(DSM): forest and buildings raise it by several metres, which the pipeline only partly
compensates (low percentile, strong smoothing) – terraces, embankments and narrow valleys are
lost on the way. A bare-earth model (DTM) is better; in Bavaria the DGM1 of the Bavarian
surveying administration (1 m, free under CC BY 4.0):

```sh
osm2ets dgm-bayern -i test.osm.pbf -o dgm_bayern.tif        # --res 2 (default), --margin 1000
osm2ets build -i test.osm.pbf -o build/test --dem dgm_bayern.tif
```

`dgm-bayern` determines the 1 km tiles (EPSG:25832, name = easting/northing in km, e.g.
`681_5542.tif`) for the extent from the OSM file header (or `--bbox`) plus a margin, downloads
missing ones from `download1.bayernwolke.de` into a cache folder (`<out>.kacheln`, existing
tiles are not downloaded again), mosaics them, averages to `--res` metres and writes a GeoTIFF
tagged `OSM2ETS_DEM_KIND=dtm`. Needs internet access and `rasterio`; there are no tiles outside
Bavaria (they stay empty). For the Bayreuth-Nord test area that is 182 tiles with a 1000 m
margin (132 with `--margin 500`).

`build` recognises a DTM by the tag or via `--dtm file` and filters it only lightly: Gaussian
8 m (`dtm_terrain_sigma_m`)
instead of a 60 m percentile and 40 m Gaussian. Rasters finer than 2 m are averaged on read.
Several models (`--dem`/`--dtm` repeated) apply in the given order: at each point the first
source with data, blending softly into the next over `dem_blend_m` (300 m) at its edge (state
border, gap, end of file) – e.g. `--dem dgm_bayern.tif --dem glo30.tif`. Attribution for
distributed maps: "Datenquelle: Bayerische Vermessungsverwaltung – www.geodaten.bayern.de",
licence CC BY 4.0, modified (averaged, smoothed).

### 3. Write the map

```sh
osm2ets-writer write --input build/test/map.ets.json \
    --out "<ETS2 user folder>/mod/user_map/map" --name osm_test --verify [--game "<ETS2 folder>"]
```

Beside the folder `map`, the writer puts the junctions into the mod (`prefab2/osm2ets`, `def/world/prefab.osm2ets.sii`) and the tunnels
(`model/osm2ets`, `def/world/model.osm2ets.sii`). They belong to the map: always copy everything. `--game` reads the paths of the road materials from the installed game; without it those of version 1.61 are used.

User folder on Windows: `Documents\Euro Truck Simulator 2`; under Proton (Linux) inside the Wine prefix:
`steamapps/compatdata/227300/pfx/drive_c/users/steamuser/Documents/Euro Truck Simulator 2`. `--force` overwrites an existing
map. Exit codes: 0 = written, 2 = usage or input error, 3 = `--verify` failed.

Steps 2 and 3 in one go: `scripts/build_map.sh test.osm.pbf osm_test --dem dgm_bayern.tif`.

### 4. Look at it in the editor

Start the game with the launch option `-edit osm_test` or type `edit osm_test` in the console. The writer computes the bounding
volumes itself. The start point is the first road, or the middle of the map if there are no roads.

## Scale and coordinates

- Projection `EPSG:25832` (ETRS89/UTM 32N), fixed origin = centre of Germany (override with `--origin`). Separately generated
  areas therefore fit together later.
- Game axes: x = east, z = south (north = −z), y = height; sectors 4 × 4 km.
- `--scale N` scales positions and heights (heights separately with `--vertical-scale`).

## How the roads are made

The same rules for all roads, without special cases:

- **Line** (`roads.py`): ways without a branch of the same class form one road. A smooth curve follows the OSM points to within a few
  decimetres (the report states the largest offset); passing exactly through every point would make it wobble. Between
  two points it stays close to the straight connection as well.
- **Lanes**: the OSM line lies on the middle of the through lanes. Beside acceleration and deceleration lanes (`placement=*`) the road gets one
  lane more on the right.
- **Height**: smoothed profile of the terrain model below the line; across bridges it continues the slope of both sides.
- **Pieces** (`Roads.cs`): game road pieces of up to 100 m, at most 5 cm beside the line. Templates `ger13` (2 lanes) and `ger16`
  (3 lanes), with one lane more on the right `ger17` and `ger18`.
- **Terrain**: it follows the carriageway: road height at the edge, back on the grid after 16 m. Below bridges it lies at least 1.9 m
  under the deck.
- **Bridges** (`Bridges.cs`): superstructure, railings and pillars as on the German motorway bridges of the SCS map, all from the base
  game. Bridges up to 140 m are one road piece with abutments at both ends. Longer ones carry only the centre part of the model in
  between, otherwise there would be an abutment at every joint. Pillars stand from 60 m of length on, beside the ways below,
  on common axes for both carriageways; tall bridges have one per carriageway and spans of up to 60 m.
- **Clearance below bridges** (`bridges.py`): elevation models fill short underpasses. Below every bridge the height from `maxheight=*` therefore stays
  free above roads and paths from OSM, without a value 4.7 m as for new bridges (the required minimum is 4.5 m), 5.7 m above railways,
  2.5 m above foot and cycle paths.
  The superstructure is assumed to be 1.7 m deep. To both sides the terrain rises again by at most 8 %.
  The height applies across the full width of the way. Where a bridge ends so close to it in OSM that the abutment slope would
  reach in, the bridge is extended by up to 20 m.

- **Other roads**: at every node they continue in the straightest way of the same class, number and type. Templates `ger1` (classified
  roads), `ger2`/`ger2a` (ramps and one-way roads of these classes with one lane), `ger9` (with two), `ger4` (all smaller ones),
  `blke27` (gravel) and `ger37` (earth and grass tracks, `grade5`). Two-way roads follow `lanes:forward` and
  `lanes:backward`. With more than one lane in a direction the road consists entirely of own prefabs.
  Left-turn lanes lie on the OSM line, the through lanes of both directions beside it, so they run straight through a junction even where the
  left-turn lanes of both directions face each other. Right-turn lanes come outside and go on as the slip road where there is one. Without `turn:lanes` the line is the middle of the road.
  Roads with more lanes than any template consist of our own junction prefabs, whatever their number. `turn:lanes` decides which lane leads
  where and paints the arrows. Behind left-turn lanes and in the gores of ramps there is hatching. On bridges they get a concrete deck of their own, in tunnels a tube, each as wide as the road.
- **Foot and cycle paths**: paved ones 3 m wide (`un11_sw`), others as an earth trail 1.2 m wide (`look29`); not on the map or in the
  GPS. Across bridges they use the narrow road `ger4`, there is no superstructure for paths. Where such a bridge goes on from a road, both are joined.
- **Closed roads**: where OSM excludes motor vehicles (`motorcar`, `motor_vehicle`, `vehicle` or `access` set to `no`, `agricultural`, `forestry`; always on foot and cycle paths)
  there is no AI traffic, the GPS avoids the road, and no driving line leads into it at junctions. `private` does not count.
- **Construction sites** (`highway=construction`): a gravel strip without traffic or navigation that swings in and ends flush at the edge of the road it joins. A red and white concrete barrier with
  the game's invisible wall stands across each end, machines and material behind it. Other roads keep their shape and markings as if the site were not there.
- **Change of surface**: where asphalt, gravel and earth meet there is a prefab with a broken edge, also between junctions.
- **Junctions**: one rule for all of them, see [docs/junctions.md](docs/junctions.md). Every junction becomes its own prefab, shaped by the roads that meet
  there; they all continue from it without a kink. The method and the first code are by [mattpadge](https://github.com/ffcro3)
  ([commit](https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a)). Foot paths, cycle paths and trails end at the edge of the asphalt.
- **Roads side by side**: where two roads are closer together in OSM than the templates are wide, the less important one moves aside by up to 5 m; if that
  is not enough, it is left out along that part. Close beside a more important road it follows its height.
- **Heights where roads cross on two levels**: the less important road gives way, downwards or upwards, with ramps of about 8 %.

### Levels

`roads.level` in the profile or `--level` selects the core network, which is built completely. Each level includes the previous one; the
OSM class decides:

| Level | Core network (with ramps) |
|---|---|
| L1 (default) | `motorway`, `trunk` |
| L2 | + `primary` |
| L3 | + `secondary` |
| L4 | + `tertiary` |
| L5 | all roads and paths |

Of the other roads, the parts visible from the core network are added (`sight.py`): everything within 60 m (`near_m`) and up to 300 m with
a clear view (`sight_m`); terrain and forest block it. Gaps of up to 150 m are closed, parts continue to the next junction if it is at
most 100 m away, parts below 50 m are left out.

`roads.skip` can leave out ways by tag (default: none), except below motorway bridges.

## How the landscape is made

- **Terrain** (`TerrainFill.cs`): terrain strips in west-east rows on the grid heights, 40 m apart; narrow rows with a fine grid
  around water, 1 m rows for what is left. Steps above 2 m between two strips get a slope (`TerrainSkirts.cs`).
- **Water areas** (`Water.cs`): level 15 cm below the lowest point of the bank, basins 0.5–5 m deep by kind and size, covered by
  flat strips of transparent water material.
- **Watercourses** (`Waterways.cs`): the level follows the terrain and falls in one direction; the drawing direction in OSM does not
  matter. Where it would lie more than 2.5 m (rivers and canals 4 m) below the terrain, that part is left out.
- **Forest** (`Forests.cs`): five rows along the forest edge – undergrowth in front, trees by `leaf_type` behind; the inside stays
  empty. Single trees by `genus`, `leaf_type` and `height`.
- **Tunnels** (`tunnels.py`, `Tunnels.cs`): a way with `tunnel=yes` of up to 150 m runs below the road in a concrete tube; the road above and its
  embankment stay as they are. The portals stand at the ends of the way in OSM and move outwards only where the road above leaves no room. Tube,
  front walls and texture are computed, one model per tunnel.
- **Ground material** (`Landcover.cs`): grass everywhere, the matching material inside OSM areas; fields by `crop`, otherwise fixed
  by OSM id, furrows along the long side.
  Terrain vertices are moved onto the outline of each area, and grass strips narrower than 5 m beside a road are closed.

The look of materials, water colours and depths are assumptions and partly untested in the game.

## Intermediate format (`osm2ets/intermediate`, version 10)

JSON with `projection`, `terrain_grid` (`origin`, `cell`, `nx`, `nz`, `heights` row by row from the north), `road_types` (template and cross section), `roads`
(`type`, `line` [x, y, z], `lanes`, `oneway`, `start` and `end` = junction and node there, `bridges` in metres along the line, `crossings` = what passes below, `tunnels`), `junctions`
(see [docs/junctions.md](docs/junctions.md)), `forests`, `tree_rows`,
`trees`, `landcover`, `water` and `waterways`; coordinates [x, z] in game metres. The writer rejects files of older versions.

## Tests

```sh
python -m pytest
dotnet run --project writer/Osm2Ets.Writer.Tests -c Release
```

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
