# osm2ets – OpenStreetMap → Euro Truck Simulator 2

**Deutsch** · [English](README.md)

Erzeugt aus OpenStreetMap-Daten ETS2-Kartendateien in wählbarem Maßstab (Standard 1:1).

```mermaid
flowchart LR
    A[OSM-Datei<br>.osm.pbf] --> B[osm2ets build<br>Python]
    B --> C[map.ets.json<br>Zwischenformat]
    B --> D[map.geojson<br>Kontrolle in QGIS]
    B --> E[map.report.txt]
    C --> F[osm2ets-writer write<br>C# + TruckLib]
    F --> H[name.mbd + Sektoren<br>ETS2-Karte]
```

## Stand (Januar 2027) – bitte zuerst lesen

**Neuanfang: Dieser Stand erzeugt die Landschaft und die Straßen der Stufe L1 (Autobahnen) mit ihren Kreuzungen und Ampeln.** Schilder, Depots,
Gebäude und Gleise fehlen noch und werden Schritt für Schritt neu aufgebaut. Der frühere Generator liegt im Branch `old`.

| Teil | aus OSM bzw. Höhenmodell |
|---|---|
| Gelände | Höhenmodell (`--dem`, `--dtm`), Raster 10 m |
| Autobahnen | Richtungsfahrbahnen genau auf der OSM-Linie, mit Dämmen, Einschnitten und Brücken |
| Übrige Straßen (in L1: was man von der Strecke aus sieht) | Bundes-, Staats- und Kreisstraßen, Rampen, Kreisverkehre, Gemeinde- und Wohnstraßen, Zufahrten, Parkplatzgassen, Feldwege, Fuß- und Radwege |
| Kreuzungen | eigene Prefabs, geformt von den Straßen, die sich dort treffen, vom Feldweg bis zur Anschlussstelle, mit Linien, Verkehr, Karte und Navi |
| Bodenmaterial | Äcker, Wiesen, Rasen, Höfe, Obst- und Rebanlagen, Heide, Gebüsch, offener Boden |
| Wasserflächen | Teiche, Becken, Seen, Schwimmbecken, Flussflächen |
| Wasserläufe | Flüsse, Kanäle, Bäche, Gräben |
| Wald und Bäume | Waldränder, Baumreihen, Einzelbäume, Obstwiesen |

## Voraussetzungen

- Python ≥ 3.10
- .NET 10 SDK (TruckLib 0.5.1 zielt auf .NET 10). Auf Ubuntu 24.04-basierten Systemen
  liegt `dotnet-sdk-10.0` in den Paketquellen (`sudo apt install dotnet-sdk-10.0`).
- ETS2 **1.59–1.61**: TruckLib 0.5.1 schreibt nur Kartenformat 907. Nach einem
  Spielupdate mit neuem Kartenformat braucht es eine neue TruckLib-Version.
- Optional: `osmium-tool` zum Zuschneiden großer OSM-Dateien, `rasterio` für Geländemodelle.

## Installation

```sh
python3 -m venv .venv && . .venv/bin/activate
pip install .              # oder: pip install '.[dem,test]'
dotnet build writer/Osm2Ets.Writer -c Release
```

## Ablauf

### 1. OSM-Daten holen und zuschneiden

Länder- und Bundeslanddateien gibt es z. B. bei Geofabrik (download.geofabrik.de).
Für den Anfang einen kleinen Ausschnitt nehmen:

```sh
osmium extract -s smart -b 11.48,50.02,11.62,50.06 bayern-latest.osm.pbf -o test.osm.pbf
```

`-s smart` nimmt Wälder, Felder und Gewässer am Rand ganz mit. Downloads über Overpass („map“) oder JOSM und Ausschnitte ohne
diese Option enthalten von solchen Multipolygonen nur die Wege, die den Ausschnitt berühren. Eine Fläche, der nur
Innenringe weit draußen fehlen, setzt osm2ets aus dem Rest zusammen; fehlt ein Teil des Außenrings, entfällt sie mit einer Warnung.

### 2. Zwischenformat erzeugen

```sh
osm2ets build -i test.osm.pbf -o build/test \
    [--bbox minLon,minLat,maxLon,maxLat] [--dem gelaende.tif …] [--dtm dgm.tif …] [--level L1] [--scale 1] [--origin lon,lat]
```

Ergebnis: `map.ets.json`, `map.geojson` und `map.report.txt`. Die GeoJSON-Datei zeigt die Flächen, Linien, Kreuzungen und Bäume, die ins
Spiel gehen (in QGIS nach `layer` und `kind` einfärben). Kartengebiet ist `--bbox`, ohne Angabe der Ausschnitt aus dem Kopf der
OSM-Datei. Ohne Höhenmodell ist das Gelände eben.

Höhenmodell: z. B. die freien Kacheln des Copernicus DEM GLO-30 (1° × 1°, GeoTIFF). Für
weitergegebene Karten ist die Namensnennung Pflicht (siehe Copernicus-Lizenz). GLO-30 ist ein
Oberflächenmodell (DSM): Wald und Gebäude heben es um mehrere Meter an, die Pipeline gleicht
das nur teilweise aus (unteres Perzentil, kräftige Glättung) – Terrassen, Dämme und enge Täler
gehen dabei verloren. Besser ist ein Geländemodell (DGM, „DTM“), in Bayern das DGM1 der
Bayerischen Vermessungsverwaltung (1 m, frei unter CC BY 4.0):

```sh
osm2ets dgm-bayern -i test.osm.pbf -o dgm_bayern.tif        # --res 2 (Standard), --margin 1000
osm2ets build -i test.osm.pbf -o build/test --dem dgm_bayern.tif
```

`dgm-bayern` bestimmt die 1-km-Kacheln (EPSG:25832, Name = Ost-/Nordwert in km, z. B.
`681_5542.tif`) für den Ausschnitt aus dem Kopf der OSM-Datei (oder `--bbox`) plus Rand, lädt
fehlende von `download1.bayernwolke.de` in einen Zwischenordner (`<out>.kacheln`, Vorhandenes
wird nicht neu geladen), setzt sie zusammen, mittelt auf `--res` Meter und schreibt ein GeoTIFF
mit dem Tag `OSM2ETS_DEM_KIND=dtm`. Braucht Internet und `rasterio`; Kacheln außerhalb Bayerns
gibt es nicht (bleiben leer). Für das Testgebiet Bayreuth-Nord sind es mit 1000 m Rand 182
Kacheln (mit `--margin 500` 132).

`build` erkennt ein Geländemodell am Tag oder per `--dtm datei` und filtert es nur leicht:
Gauß 8 m (`dtm_terrain_sigma_m`)
statt Perzentil über 60 m und Gauß 40 m. Raster feiner als 2 m werden beim Lesen gemittelt.
Mehrere Modelle (`--dem`/`--dtm` mehrfach) gelten in der angegebenen Reihenfolge: an jeder
Stelle die erste Quelle mit Werten, an ihrem Rand (Landesgrenze, Lücke, Dateiende) über
`dem_blend_m` (300 m) weich in die nächste – z. B. `--dem dgm_bayern.tif --dem glo30.tif`.
Namensnennung für weitergegebene Karten: „Datenquelle: Bayerische Vermessungsverwaltung –
www.geodaten.bayern.de“, Lizenz CC BY 4.0, verändert (gemittelt, geglättet).

### 3. Karte schreiben

```sh
osm2ets-writer write --input build/test/map.ets.json \
    --out "<ETS2-Benutzerordner>/mod/user_map/map" --name osm_test --verify [--game "<ETS2-Ordner>"]
```

Neben den Ordner `map` legt der Writer die Kreuzungen in den Mod (`prefab2/osm2ets`, `def/world/prefab.osm2ets.sii`) und die Tunnel
(`model/osm2ets`, `def/world/model.osm2ets.sii`). Sie gehören zur Karte: immer alles kopieren. Mit `--game` liest er die Pfade der Straßenmaterialien aus dem installierten Spiel, sonst gelten die der Fassung 1.61.

Benutzerordner unter Windows `Dokumente\Euro Truck Simulator 2`; unter Proton (Linux) im Wine-Präfix:
`steamapps/compatdata/227300/pfx/drive_c/users/steamuser/Documents/Euro Truck Simulator 2`. Mit `--force` wird eine
vorhandene Karte überschrieben. Rückgabewerte: 0 = geschrieben, 2 = Aufruf- oder Eingabefehler, 3 = Prüfung mit `--verify`
fehlgeschlagen.

Schritte 2 und 3 in einem: `scripts/build_map.sh test.osm.pbf osm_test --dem dgm_bayern.tif`.

### 4. Im Editor ansehen

Spiel mit dem Startparameter `-edit osm_test` starten oder in der Konsole `edit osm_test`. Die Begrenzungskörper berechnet der
Writer selbst. Startpunkt ist die erste Straße, ohne Straßen die Mitte der Karte.

## Maßstab und Koordinaten

- Projektion `EPSG:25832` (ETRS89/UTM 32N), fester Ursprung = Mittelpunkt Deutschlands (änderbar mit `--origin`).
  Getrennt erzeugte Teilgebiete passen dadurch später aneinander.
- Spielachsen: x = Osten, z = Süden (Norden = −z), y = Höhe; Sektoren 4 × 4 km.
- `--scale N` verkleinert Lage und Höhe (Höhe einzeln mit `--vertical-scale`).

## Wie die Straßen entstehen

Dieselben Regeln für alle Straßen, ohne Sonderfälle:

- **Linie** (`roads.py`): Wege ohne Abzweig derselben Klasse sind eine Straße. Eine glatte Kurve folgt den OSM-Punkten auf wenige
  Dezimeter (der Bericht nennt die größte Abweichung); ganz genau durch jeden Punkt würde sie schlingern. Auch
  zwischen zwei Punkten bleibt sie nahe an deren Verbindung.
- **Spuren**: Die OSM-Linie liegt auf der Mitte der durchgehenden Spuren. Neben Ein- und Ausfädelspuren (`placement=*`) bekommt die Straße rechts eine
  Spur mehr.
- **Höhe**: Längsprofil aus dem Geländemodell unter der Linie, geglättet; über Brücken führt es die Neigung beider Seiten weiter.
- **Stücke** (`Roads.cs`): Straßenstücke des Spiels bis 100 m, höchstens 5 cm neben der Linie. Vorlagen `ger13` (2 Spuren) und
  `ger16` (3 Spuren), mit einer Spur mehr rechts `ger17` und `ger18`.
- **Gelände**: Es richtet sich nach der Fahrbahn: am Rand auf Fahrbahnhöhe, nach 16 m wieder auf dem Raster. Unter Brücken liegt es
  mindestens 1,9 m tiefer als die Fahrbahn.
- **Brücken** (`Bridges.cs`): Überbau, Geländer und Stützen wie an den deutschen Autobahnbrücken der SCS-Karte, alles aus dem
  Grundspiel. Brücken bis 140 m sind ein Straßenstück mit Widerlagern an beiden Enden. Längere tragen dazwischen nur das
  Mittelteil des Modells, sonst stünde an jedem Stoß ein Widerlager. Stützen gibt es ab 60 m Länge, neben den
  unteren Wegen, beide Fahrbahnen auf gemeinsamen Achsen; unter hohen Brücken eine je Fahrbahn und Felder bis 60 m.
- **Durchfahrten** (`bridges.py`): Höhenmodelle schütten kurze Unterführungen zu. Unter jeder Brücke bleibt deshalb über Straßen
  und Wegen aus OSM die Höhe aus `maxheight=*` frei, ohne Angabe 4,7 m wie bei neuen Brücken (mindestens nötig sind 4,5 m), über
  Gleisen 5,7 m, über Fuß- und Radwegen 2,5 m. Der Überbau ist dabei mit 1,7 m angenommen. Nach beiden Seiten steigt das Gelände mit höchstens 8 % wieder an.
  Die Höhe gilt über die ganze Breite des Wegs. Endet eine Brücke in OSM so knapp neben ihm, dass die Böschung des Widerlagers
  hineinragte, wird sie um bis zu 20 m verlängert.

- **Übrige Straßen**: Sie laufen an jedem Knoten im geradesten Weg gleicher Klasse, Nummer und Bauart weiter. Vorlagen `ger1`
  (Bundes-, Staats-, Kreisstraßen), `ger2`/`ger2a` (Rampen und Einbahnstraßen dieser Klassen mit einer Spur), `ger9` (mit zwei),
  `ger4` (alle kleineren), `blke27` (Schotter) und `ger37` (Erd- und Graswege, `grade5`). Straßen mit Gegenverkehr richten sich nach
  `lanes:forward` und `lanes:backward`. Hat eine Richtung mehr als eine Spur, besteht die Straße ganz aus eigenen Prefabs.
  Linksabbiegespuren liegen auf der OSM-Linie, die durchgehenden Spuren beider Richtungen daneben; so laufen sie gerade über eine Kreuzung, auch wo sich
  die Linksabbieger beider Richtungen gegenüberliegen. Rechtsabbiegespuren kommen außen dazu und gehen in die Rampe über, wo es eine gibt. Auch an Einbahnstraßen kommt die Linksabbiegespur neben die durchgehenden. Ohne `turn:lanes` ist die Linie die Mitte der Fahrbahn.
  Straßen mit mehr Spuren, als eine Vorlage hat, bestehen aus den eigenen Kreuzungs-Prefabs, egal wie viele es sind. `turn:lanes` bestimmt, welche
  Spur wohin führt, und malt die Pfeile. Hinter Linksabbiegespuren, im Keil an Aus- und Einfahrten und wo sich eine Straße in zwei Rampen teilt, liegen Sperrflächen. Auf Brücken bekommen sie einen eigenen Überbau aus Beton in ihrer Breite, in Tunneln eine ebenso breite Röhre. Zwischen Spuren mit verschiedenen Pfeilen liegt eine durchgezogene Linie.
- **Gehwege an der Straße** (`sidewalk=both|left|right|yes`, auch `sidewalk:left` usw.): Rinne, Bordstein und 3 m Pflaster wie `ger_sw_3m_a`, um die Ecken herum und
  abgesenkt über Zufahrten. Solche Straßen bestehen ganz aus eigenen Prefabs. `separate` ist in OSM ein eigener Weg. Über Brücken und durch Tunnel läuft er mit, wenn er dort eingetragen ist; Überbau und Röhre sind dann um ihn breiter. An Kreisverkehren liegt er außen.
- **Fuß- und Radwege**: befestigt 3 m breit (`un11_sw`), sonst als 1,2 m breiter Erdpfad (`look29`); nicht auf Karte und Navi. Über
  Brücken führt sie die schmale Straße `ger4`, für Wege gibt es keinen Überbau. Setzt eine solche Brücke eine Straße fort, sind beide verbunden.
- **Gesperrte Straßen**: Wo OSM Kraftfahrzeuge ausschließt (`motorcar`, `motor_vehicle`, `vehicle` oder `access` mit `no`, `agricultural`, `forestry`; Fuß- und Radwege immer), fährt
  kein KI-Verkehr, das Navi meidet die Straße, und an Kreuzungen führt keine Fahrlinie hinein. `private` zählt nicht dazu.
- **Baustellen** (`highway=construction`): ein Schotterstreifen ohne Verkehr und Navi, der am Ende einschwenkt und bündig an die Kante seiner Straße anschließt. Quer vor jedem Ende stehen rot-weiße Betonwände
  und die unsichtbare Wand des Spiels, dahinter Maschinen und Material. Die anderen Straßen behalten Form und Markierung, als gäbe es die Baustelle nicht.
- **Wechsel des Belags**: Wo Asphalt, Schotter und Erde ineinander übergehen, liegt ein Prefab mit Bruchkante, auch mitten auf der Strecke.
- **Kreuzungen**: eine Regel für alle, siehe [docs/junctions.md](docs/junctions.md) (englisch). Jede Kreuzung wird ein eigenes Prefab, geformt von den
  Straßen, die sich dort treffen; alle gehen ohne Knick daraus hervor. Das Verfahren und der erste Code stammen von [mattpadge](https://github.com/ffcro3)
  ([Commit](https://github.com/ffcro3/osm2ets/commit/e9a317a1abc7784142e494ff4cfb94a76f43b07a)). Fuß-, Rad- und Erdwege enden neben der Straße.
- **Straßen nebeneinander**: Liegen zwei Straßen in OSM enger nebeneinander, als die Vorlagen breit sind, rückt die unwichtigere um bis zu 5 m ab; reicht das
  nicht, entfällt sie auf diesem Stück. Dicht neben einer wichtigeren richtet sie sich nach deren Höhe.
- **Höhen an Kreuzungen in zwei Ebenen**: Die weniger wichtige Straße weicht aus, nach unten oder oben, mit Rampen von etwa 8 %.

### Stufen

`roads.level` im Profil oder `--level` bestimmt das Kernnetz, das ganz gebaut wird. Jede Stufe enthält die vorige, maßgeblich ist
die OSM-Klasse:

| Stufe | Kernnetz (mit Rampen) |
|---|---|
| L1 (Vorgabe) | `motorway`, `trunk` |
| L2 | + `primary` |
| L3 | + `secondary` |
| L4 | + `tertiary` |
| L5 | alle Straßen und Wege |

Von den anderen Straßen kommen die Abschnitte dazu, die man vom Kernnetz aus sieht (`sight.py`): alles bis 60 m daneben (`near_m`) und
bis 300 m bei freier Sicht (`sight_m`); Gelände und Wald verdecken. Lücken bis 150 m werden geschlossen, bis zur nächsten Kreuzung
geht es höchstens 100 m weiter, Stücke unter 50 m entfallen.

`roads.skip` kann Wege nach Merkmal ausnehmen (Vorgabe: nichts), außer unter Autobahnbrücken.

## Wie die Landschaft entsteht

- **Gelände** (`TerrainFill.cs`): Geländestreifen in West-Ost-Reihen auf den Rasterhöhen, 40 m Abstand; um Gewässer schmale
  Reihen mit feinem Raster, Reste mit 1-m-Reihen. Stufen über 2 m zwischen zwei Streifen bekommen eine Böschung
  (`TerrainSkirts.cs`).
- **Wasserflächen** (`Water.cs`): Spiegel 15 cm unter dem tiefsten Uferpunkt, Becken nach Art und Größe 0,5–5 m tief,
  darüber ebene Streifen mit durchsichtigem Wassermaterial.
- **Wasserläufe** (`Waterways.cs`): Der Spiegel folgt dem Gelände und fällt in einer Richtung; die Zeichenrichtung in OSM zählt
  nicht. Wo er mehr als 2,5 m (Flüsse und Kanäle 4 m) unter dem Gelände läge, entfällt das Stück.
- **Wald** (`Forests.cs`): fünf Reihen am Waldrand – vorn Unterholz, dahinter Bäume nach `leaf_type`; das Innere bleibt leer.
  Einzelbäume nach `genus`, `leaf_type` und `height`.
- **Tunnel** (`tunnels.py`, `Tunnels.cs`): Ein Weg mit `tunnel=yes` bis 150 m Länge führt in einer Betonröhre unter der Straße hindurch; die Straße
  darüber und ihr Damm bleiben unverändert. Die Portale stehen an den Enden des OSM-Wegs und rücken nur nach außen, wo die obere Straße keinen Platz
  lässt. Röhre, Stirnwände und Textur sind gerechnet, ein Modell je Tunnel.
- **Bodenmaterial** (`Landcover.cs`): überall Gras, in OSM-Flächen das passende Material; Äcker nach `crop`, sonst fest nach der
  OSM-Kennung gestreut, Furchen entlang der Längsseite.
  Eckpunkte des Geländes rücken auf den Umriss der Flächen; Grasstreifen unter 5 m neben Straßen werden geschlossen.

Aussehen der Materialien, Wasserfarben und Tiefen sind Annahmen und teils nicht im Spiel geprüft.

## Zwischenformat (`osm2ets/intermediate`, Version 10)

JSON mit `projection`, `terrain_grid` (`origin`, `cell`, `nx`, `nz`, `heights` zeilenweise von Norden), `road_types` (Vorlage und Querschnitt), `roads`
(`type`, `line` [x, y, z], `lanes`, `oneway`, `start` und `end` = Kreuzung und Knoten dort, `bridges` in Metern entlang der Linie, `crossings` = was darunter hindurchführt, `tunnels`),
`junctions` (siehe [docs/junctions.md](docs/junctions.md)), `forests`, `tree_rows`,
`trees`, `landcover`, `water` und `waterways`; Koordinaten [x, z] in Spielmetern. Dateien älterer Versionen nimmt der Writer nicht an.

## Tests

```sh
python -m pytest
dotnet run --project writer/Osm2Ets.Writer.Tests -c Release
```

## Lizenzen

- Python-Teil (`osm2ets/`, `tests/`, `scripts/`): GPL-3.0-or-later (`LICENSE`).
- Writer (`writer/`): GPL-2.0-or-later (`writer/LICENSE`), weil TruckLib unter
  „GPL v2" steht, ohne „or later". GPL-3.0-Code dürfte nicht mit GPL-2.0-only-Code
  zusammen verbreitet werden. Das ist eine Einschätzung, keine Rechtsberatung.
- Kartendaten: © OpenStreetMap contributors, ODbL 1.0 (openstreetmap.org/copyright).
  Eine daraus erzeugte Karte braucht diese Namensnennung. Ob eine verteilte ETS2-Karte
  als „Produced Work" oder als abgeleitete Datenbank (dann Share-Alike) gilt, ist hier
  nicht verbindlich geklärt.
- Höhen: je nach verwendetem Modell, z. B. Copernicus DEM GLO-30 (© DLR e.V. 2010–2014 und
  © Airbus Defence and Space GmbH 2014–2018, Copernicus-Programm) oder DGM1 Bayern
  („Datenquelle: Bayerische Vermessungsverwaltung – www.geodaten.bayern.de“, CC BY 4.0, mit dem
  Hinweis, dass die Daten verändert wurden). `osm2ets dgm-bayern` schreibt Quelle und Lizenz als
  Tags ins GeoTIFF.
