# osm2ets – OpenStreetMap → Euro Truck Simulator 2

**Deutsch** · [English](README.md)

Erzeugt aus OpenStreetMap-Daten ETS2-Kartendateien in wählbarem Maßstab (Standard 1:1)
und in fünf Detailstufen. Die gröbste Stufe enthält nur Autobahnen und Kraftfahrstraßen
mit ihren Rampen, dazu kurze Verbindungsstücke, Notfallbuchten und die Zufahrten zu
nahen Industrie- und Gewerbegebieten.

```mermaid
flowchart LR
    A[OSM-Datei<br>.osm.pbf] --> B[osm2ets build<br>Python]
    B --> C[roads.ets.json<br>Zwischenformat]
    B --> D[roads.geojson<br>Kontrolle in QGIS]
    B --> E[roads.report.txt]
    C --> F[osm2ets-writer write<br>C# + TruckLib]
    G[mapping.jsonc<br>OSM → Straßentyp] --> F
    F --> H[name.mbd + Sektoren<br>ETS2-Karte]
```

## Stand (Oktober 2026) – bitte zuerst lesen

Frühe Entwicklungsversion. Getestet im Editor von ETS2 1.61 (Linux, Proton) an einem
Ausschnitt bei Bayreuth (A 9, A 70, B 85); größere Gebiete sind ungetestet. Testkarten
v1–v46 (siehe Commits).

| Bereich | Stand |
|---|---|
| Straßennetz L1–L5 aus OSM, Maßstab 1:N, fester Ursprung | umgesetzt, getestet |
| Echte Straßenvorlagen (ger13/ger16 Autobahn, ger2 Rampe, ger1/ger5/ger9/ger29) | umgesetzt, im Spiel befahrbar |
| Durchgehende Straßen an Knoten verbunden, keine unsichtbaren Wände | umgesetzt, im Spiel geprüft |
| Autobahn-Aus-/Einfahrt mit Prefabs (2 Spuren, Rampe rechts) | umgesetzt, im Editor geprüft |
| Ebenerdige T-/X-/Gabel-Kreuzungen mit Prefabs | umgesetzt, 39 von ~46 im Testgebiet |
| Höhen aus Geländemodell, Brücken, Tunnel, `maxheight` | umgesetzt, an einer Kreuzung mit Street View abgeglichen |
| Flächiges Gelände zwischen den Straßen aus dem Geländemodell | umgesetzt, Lücken bleiben (siehe unten) |
| 3-spurige Anschlussstellen, Rampen links, Autobahnkreuze/-dreiecke | noch nicht |
| Unterführungen: offenes Gelände unter Brücken über Straßen, Steinböschungen, Brückengeländer | umgesetzt, im Spiel noch nicht geprüft |
| Brückenkörper (Überbau, Widerlager, Brüstung) für alle Brücken: SCS-Brückenmodelle je Straßentyp | umgesetzt, im Spiel noch nicht geprüft |
| Sichtstücke: Straßen höherer Stufen unter/über Brücken und unmittelbar neben der Strecke | umgesetzt, im Spiel noch nicht geprüft |
| Eisenbahn: Gleise nahe der Strecke mit KI-Zügen, Bahnübergängen und Bahnsteigen (ohne Weichen, Oberleitung) | umgesetzt, im Spiel noch nicht geprüft |
| Fahrbahnmarkierungen und Richtungspfeile nach OSM; Haltestellen, Laternen, Briefkästen, Container, Hydranten, Notrufsäulen | umgesetzt, im Spiel noch nicht geprüft |
| Gebäude: OSM-`building=*` nahe der Strecke als SCS-Modelle (Grundspiel, deutsche bevorzugt) | umgesetzt, im Spiel noch nicht geprüft |
| Wälder als Waldwände (Ränder bis 300 m neben der Strecke, Straßen durch Wald), Baumreihen | umgesetzt, im Spiel noch nicht geprüft |
| Einzelbäume (`natural=tree`) und Apfelbäume in Obstwiesen als Baummodelle des Grundspiels | umgesetzt, im Spiel noch nicht geprüft |
| Geländematerial: überall Gras, Grasarten/Erde/Feldmaterial nach OSM-Landnutzung und -Bodenbedeckung | umgesetzt, im Spiel noch nicht geprüft |
| Wasserflächen (Teiche, Becken, Seen, Schwimmbecken, Flussflächen): abgesenkter Grund, ebenes durchsichtiges Wasser | umgesetzt, im Spiel noch nicht geprüft |
| Wasserläufe (Flüsse, Kanäle, Bäche, Gräben als Linie): Rinne mit Böschung, fließendes durchsichtiges Wasser | umgesetzt, im Spiel noch nicht geprüft |
| Kartenende an Autobahnen: Sperren an der letzten Ausfahrt, von der aus man noch weiterkommt | umgesetzt, im Spiel noch nicht geprüft |
| Stufen, die aufeinander aufbauen (L1 laden, L2 dazupacken …) | geplant, noch nicht umgesetzt |
| Firmen (Aufträge): SCS-Depot auf Gewerbe-/Industrie-/Handelsflächen mit Gebäude, Originalfirma nach OSM-Name, sonst echter Name aus OSM (Fracht der SCS-Firma), nur am Navi-Netz | umgesetzt; Firmen laden im Spiel (v341), Aufträge noch ungeprüft |
| Garagen (Startstadt, kaufbar) an Speditionen (`company=transport`), zum Testen auf Äckern an Orten mit Firma | umgesetzt; Startstadt im Spiel wählbar (v341), erster Auftrag scheiterte (v341) |
| Bewuchs/Landnutzung, Städte | noch nicht |
| Ganz Deutschland | nicht getestet (Laufzeit, Speicher, Editor-Grenzen unbekannt) |

### Flächiges Gelände

Mit `--dem` enthält das Zwischenformat ein `terrain_grid` (10-m-Zellen; Oberflächenmodelle bodennah gefiltert,
bis 24 m neben einer Straße auf Straßenhöhe, bis 110 m weich ins Gelände). Der Writer füllt
den Raum zwischen den Straßen mit Terrain-Items in West-Ost-Reihen (40 m, dazu feinere Reihen
bis 1 m für Reste an Straßen). Höhenpunkte folgen dem Raster quer über jeden Streifen. Die
Freifläche berücksichtigt die echten Fahrspuren gesetzter Prefabs (Navigationskurven aus der `.ppd`).

Wie Füll- und Straßengelände zusammenpassen:
- Das Straßengelände (bis 60 m je Seite) ist neben der Straße die sichtbare Fläche: 3 m flach,
  dann weich ins Raster. Schmale Seiten bekommen einen gestauchten Verlauf, damit ihr Außenrand
  die Rasterhöhe erreicht (höchstens 45° ab dem flachen Streifen). Auf der Innenseite enger
  Krümmungen endet jede Spalte kurz vor dem Schnittpunkt mit der Nachbarspalte, statt dass die
  ganze Seite schmaler wird (`OSM2ETS_NO_LOCALFOLD=1`: wie bisher). Prefab-Spuren begrenzen das
  Straßengelände mit 3 m um ihre Mitte; Spurpunkte bis 3 m hinter einem Prefab-Knoten gelten nur
  jenseits der Knotenlinie, sonst fehlte das Gelände auf den letzten Metern vor jedem Prefab
  (`OSM2ETS_PREFAB_NOBOUND=1`: wie bisher).
- Das Füllgelände liegt darunter: unter Asphalt mindestens 0,3 m, unter Straßengelände 0,1 m
  unter der tatsächlich geschriebenen Oberfläche (beide Quad-Diagonalen geprüft). Hinter dem
  Rand des Straßengeländes setzt es diesen mit höchstens 0,7 Steigung nach oben oder unten fort,
  so dass der Rand auf das Füllgelände trifft.
- Läge Straßengelände über der Fahrbahn einer anderen Straße, wird es dort gesenkt, bis sie frei ist (aus: `OSM2ETS_NO_TERRAIN_SETTLE=1`).
  Am gemeinsamen Knoten zweier Straßenstücke mit verschieden breitem Gelände gilt die tiefere der beiden Höhen, sonst stand dort ein Schlitz
  quer zur Straße (aus: `OSM2ETS_NO_TERRAIN_SEAMS=1`). Schwebt ein freier Rand danach mehr als 0,3 m über dem Boden daneben, senkt er sich auf
  ihn, bis 4,5 m und nicht an Brückenenden (aus: `OSM2ETS_NO_TERRAIN_EDGES=1`).
- Zum Schluss (`TerrainSkirts.cs`; aus: `OSM2ETS_NO_SKIRTS=1`) bekommt jeder freie Geländerand, der noch mehr als 0,3 m über der Fläche
  daneben liegt – neben Widerlagern, an Prefabs, zwischen zwei Füllreihen –, eine Böschung 1 : 1 bis auf den Boden, vor einer Fahrbahn so
  steil wie nötig (der Asphalt der Landstraße reicht 5 m zu jeder Seite, 1 m weiter, als die Vorlagen rechnen; bis dorthin bleibt auch das
  Füllgelände darunter); an Ecken läuft sie als Fächer herum, Spalten ohne Gelände bis 1,5 m werden überbrückt.
  Kanten, deren Stufe nirgends höher als 2 m ist, bleiben offen: Die kurzen
  steilen Böschungen fielen als dunkle Keile im Gras auf, die offene Stufe kaum (`OSM2ETS_SKIRT_LOW`, 0 = alle schließen). Gelände ist nur von oben
  sichtbar, an solchen Stufen sah man deshalb durch die Karte. Testgebiet L1: 108 m statt 5,6 km Kante mit mehr als 0,4 m Stufe.
- Zwischen zwei Fahrbahnen läuft das Straßengelände als Rampe von der einen zur anderen Höhe, aber nur, wo die andere wirklich jenseits liegt.
  Liegt sie seitlich (zwei Arme einer Einmündung) und weicht der Boden mehr als 0,8 m von der Fahrbahn ab, folgt das Gelände dem Boden
  (aus: `OSM2ETS_RAMP_ANYWHERE=1`); vorher blieb dort eine Grube stehen.
- Die Füllquads sind grob (bis 16 m); nach dem Setzen wird jedes Quad gegen die Fläche darüber
  geprüft und dort abgesenkt, wo es durchstoßen würde. Dazu zählt auch die Fahrbahn der Prefabs
  (um ihre Spurmitten, bei Kreuzungs-Prefabs 0,3 m Abstand): am Hang lag ein Quad zwischen einer
  hohen Ecke neben einer Kreuzung und einer tiefen darunter sonst über dem Asphalt.
- Neben Prefabs (ohne eigenes Straßengelände) gilt für jede Rasterabfrage eine Böschung als
  Untergrenze: bis 5 m neben der Spurmitte auf Spurhöhe, dann mit 0,7 fallend. Liegt ein Prefab
  mindestens 3 m höher als eine Straße daneben, läuft deren Straßengelände als gerade Rampe bis an
  den Prefab-Rand (nicht im Bereich einer Unterführung). Sonst endete z. B. das Gelände neben der
  Zusammenführung vor der A-70-Brücke 3–4 m unter dem Prefab.
- Unterführungen (wie in der SCS-Karte): Unter einer Brücke, die eine Straße des Netzes (oder ein
  Prefab) mindestens 3 m höher überquert, liegt das Gelände auf Höhe der unteren Straße; von beiden
  Brückenenden fällt es als Böschung ab (1 : 1,5, steiler bei kurzer Brücke), seitlich über die
  Brückenränder hinaus als Kegel. Das ist eine Obergrenze für jede Rasterabfrage, Straßen- und
  Füllgelände folgen ihr; Dämme ebenerdiger Straßen und Prefabs daneben bleiben stehen. Unter der Brücke bleibt das Gelände 0,3 m unter
  der Fahrbahn, wie sie in der Karte steht (zwischen verschieden geneigten Knoten hängt sie durch; aus: `OSM2ETS_UNDERPASS_NODECK=1`).
  Die Böschungsquads des
  Straßengeländes bekommen das Steinmaterial der SCS-Karte (Token `175`). Brücken ohne Brückenkörper
  (siehe unten) tragen am Modellrand das Geländer `railing_01_ger` (Token `mod_ger_3`) –
  Richtungsfahrbahnen von Autobahnen nur außen (rechts) wie in der SCS-Karte, andere Straßen auf
  beiden Seiten.

Erkenntnisse aus Editor-Tests (nützlich für Weiterarbeit):
- Höhenpunkte (vertex offsets) sind **absolute** Lagen (Zeilenabstände 1,1,1,2,6,6,10,10,10,20,40,50… m),
  keine Verschiebungen. Beim Straßengelände zählen sie ab **Straßenmitte** entlang der Straße.
- `QuadData.Cols`/`Rows` zählen **Quads**; die Eckpunkte laufen 0..Cols und 0..Rows (mit der SCS-Originalkarte abgeglichen). Fehlte die letzte Spalte, entstand an jedem Stückende eine Wand.
- Höhenpunkte des Straßengeländes stehen in **Weltachsen** ab dem Anfangsknoten, Lage entlang der Hermite-Kurve des Spiels (wie in der SCS-Karte); damit funktioniert breites Straßengelände (60 m) auch in Kurven.
- Nach `Prefab.Attach` müssen die Knotendrehungen ohne Rollen neu gesetzt werden – sonst ist
  das erste Straßenstück verdreht und sein Rand klappt nach unten (Ursache der „kaputten" Ausfahrten).

### Bekannte Probleme

- Lücken (schwarz im Editor) bleiben in schmalen Zwickeln zwischen Rampe und Hauptfahrbahn
  und an manchen Prefabs; die Füllreihen laufen West-Ost und folgen schrägen Lücken nicht genau.
- Wo eine untergeordnete Straße unter einer Autobahn abgesenkt wird, fehlt noch die Einschnittsböschung.
- Brückenkörper: Jede Brücke bekommt je Straßentyp ein Brückenmodell der SCS-Karte mit Überbau,
  Widerlagern und Brüstung (`bridge_bodies` in `mapping.jsonc`; dann ohne `mod_ger_3`):
  `ger13` → `dlc_no_5` (`shared_2lanes_x_1way`), `ger16`/`ger17` → `dlc_no_4`
  (`shared_3lanes_x_1way`), jeweils links mit Versatz 0; `ger2` → `dlc_no_14` (`shared_hw_exit`)
  rechts; `ger4` → `dlc_balt_38` (`balt_road_1_minim_deep_01`, siehe unten); alle anderen bis 11 m Breite → `dlc_no_6` (`shared_simple`, damit baut auch das
  SCS-Editor-Tutorial seine Brücke). Dort schließt der Asphaltrand `ger_sh_as_15` (`edge`, 1 m) bei `ger1` und `ger3` die
  Lücke zwischen Fahrbahn und Brüstung. Straßen mit Gehweg bekommen `143` (`shared_simple_sidewalk_3m`,
  `sidewalk`; Maße nur aus dem Namen geschlossen). Fuß- und Radwege (`un11_sw`) führen über dieselbe schmale Brücke wie `ger4`, mit einer 4,5 m
  breiten Asphaltfläche ohne Markierung und Verkehr (`surface`), damit neben dem Weg keine Lücke bleibt. Kreuzt unter einer bis
  30 m langen Brücke keine Straße (nur Bach oder Graben) oder liegt sie dicht neben einer anderen Brücke, läuft der Weg unverändert durch, ohne
  Körper, mit Geländer am Rand (`open`). Seite und Versatz sind aus den Modellmaßen abgeleitet (die
  Brüstungen liegen dann 1,2–1,4 m außerhalb des Modellrands), im Spiel ungeprüft. Ob die
  `dlc_no_`-Modelle zum Grundspiel gehören, ist ungeprüft; gleich große Modelle des Grundspiels:
  `92`, `128`, `13`. Gerade Brücken werden ein Straßenstück; Brücken mit Kuppe oder Kurve bleiben
  mehrere Stücke, ebenso Brücken über 200 m. Dass das Spiel an den Stückgrenzen dann kein Widerlager setzt, ist aus der SCS-Karte
  geschlossen (dort laufen dieselben Körper über bis zu 14 Stücke und 1,3 km), im Spiel ungeprüft.
  Ohne Körper: Brücken, die ein Anschluss-Prefab überdeckt (siehe unten).
  Der Überbau ist 1,6 m dick (`depth`), darunter bleiben mindestens 4,5 m oder `maxheight` (siehe Höhen, Schritt 5).
  Die Widerlager stehen immer quer zur Brücke – ein Railing folgt der Straße und lässt
  sich nicht schräg stellen. Kreuzt die untere Straße schräg, rückt sie zu den Brückenkanten hin
  seitlich (halbe Körperbreite · cot α, `half_width`); der Writer verlängert die Brücke dann an den
  Enden (je Ende höchstens 15 m, davor bzw. dahinter bleiben mindestens 8 m Damm), bis die untere
  Straße an allen vier Ecken 3 m Platz bis zum Widerlager hat. Im Testgebiet L1: 9 Brücken,
  zusammen 61 m. Die flache Sohle darunter ist um denselben Versatz breiter; die Böschungen bleiben
  parallel zu den Widerlagern (werden dort aber steiler).
- Stützen unter Brücken ab 60 m (`bridge_pillar`, Lage quer zur Brücke je Körper in `pillar_at`): neben den unteren Straßen mit 1,5 m Platz zu
  deren Modellrand und weitere, wo ein Feld sonst länger als 45 m wäre, bei mehr als 12 m Höhe das lange Modell `dlc_no_90` und 60 m. Unter
  den breiten Körpern (`dlc_no_4`) stehen je zwei nebeneinander; läuft ein Weg längs darunter, nur die neben ihm. Modelle, Lage und
  Abstände wie in der SCS-Karte: Dort haben Brücken unter 45 m praktisch keine Stützen, ab 60 m rund die Hälfte. Der Fuß von `dlc_no_90`
  reicht dort bis 49 m hinab; ob er unter der Talbrücke Lanzendorf (bis 50 m) überall den Boden erreicht, ist ungeprüft.
- Schmale Brücken (`ger4` und Fußwege, `BridgeDecks.cs`): Der Körper `dlc_balt_38` hat eine 0,65 m hohe Brüstung, ein Geländer
  stünde halb darin. Er hängt deshalb an einem eigenen Straßenstück ohne Verkehr und ohne Karteneintrag, das 0,47 m
  unter der Fahrbahn liegt (`drop`); die Fahrbahn trägt beiderseits nur das Geländer `blkw_1`
  (`railing_bridge_01_mk_blkw`, `rail`; in der SCS-Karte nur auf dem Westbalkan, ob es ohne dieses DLC vorhanden ist,
  ist ungeprüft). Dazu Stützen (`pillar`, `dlc_no_262` = „Pillar box 01 lowbase“, wie in der SCS-Karte unter
  diesem Körper): je eine außen neben den unteren Straßen mit 1 m Platz bis zu deren Modellrand, weitere nur, wo ein
  Feld länger als 40 m wäre. Sie sind eigene Objekte, weil Modelle an der Straße (Reiter „Model“) fest an der
  Fahrbahnhöhe hängen. Alle Maße stammen aus Editorbildern mit zurückgerechneter Kameralage (±2 cm).
- Ein Körper für beide Richtungsfahrbahnen eines Brückenpaars (`bridge_body`: Railing `dlc_it_8`,
  `/model2/railing/bridge/it_hw3_lanes_2m_offset_deep_it.pmd`, **Italia-DLC**, zur Gegenfahrbahn
  hin um den halben Abstand + 2 m versetzt wie in der SCS-Karte) ist seit v89 aus: unter den
  zweispurigen Paaren der A 70 (Linien 12–15 m auseinander, das Modell ist rund 44 m breit) passte
  er nur von einer Seite. Die Zeile steht auskommentiert in `mapping.jsonc`.
- Geländerabstand (1 m außerhalb des Modellrands) und Modellbreite von `ger17` sind geschätzt.
- Sichtstücke neben der Strecke: Wo ein Feldweg oder eine Nebenstraße dicht neben der Autobahn
  deutlich höher oder tiefer liegt, stoßen die Straßengelände mit Stufen aneinander (Testgebiet L1:
  577 statt 41 Randpunkte mit mehr als 1 m Stufe, 11 statt 4 Wände). Die ärgsten Stellen (keine
  Böschung 1 : 1,5 zwischen den Rändern möglich) lässt die Pipeline aus; dort enden die Wege offen
  (Brücken samt 60 m davor und dahinter bleiben).
- Ein Weg, der in OSM als kurzer Tunnel unter einer Straße liegt (bis 80 m), wird zur offenen
  Unterführung: die obere Straße bekommt dort einen Brückenabschnitt (mit Geländer). Längere Tunnel
  bleiben Tunnel ohne Portal (die Straße verschwindet im Gelände).
- Liegt ein Bauwerk unter dem äußeren Prefab einer Anschlussstelle (Aufweitung bzw. Spurende),
  rückt dieses hinter das Bauwerk; dazwischen läuft eine Straße mit Zusatzspur (`ger17`) samt
  Brückenkörper. Liegt es unter dem inneren Prefab (Teilung bzw. Zusammenführung), rückt dieses bis
  zu 30 m vom Bauwerk weg auf die andere Seite des OSM-Knotens (Einfahrt stromauf, Ausfahrt stromab)
  – im Testgebiet die Einfahrt auf der A-70-Brücke bei x = −3270, z = −3143: 15 m. Geht das nicht
  (Bauwerk zu dicht am Knoten, auf der anderen Seite ein weiteres Bauwerk, Straßen zu kurz),
  bleibt das Prefab über dem Bauwerk: Gelände darunter offen, aber ohne Geländer und Körper.
  Endstücke der Zusatzspur-Straße bis 5,5 m zwischen Prefab und Brücke gehören zur Brücke – als
  eigene Straße stand ihr Gelände als schmale Zunge neben der Unterführung.
- An der Seite von Anschluss-Prefabs im Hang ist der Geländerand uneben (Zacken um 0,5 m): Die Füllreihen laufen West-Ost, das Prefab schräg.
- Kreuzungen ohne Prefab: Straßenstück zwischen zwei Kreuzungen zu kurz oder Winkel mehr als
  40° von T/X entfernt. Dort läuft ein Straßenpaar durch, die übrigen enden mit ihrer Stirnseite an seinem Fahrbahnrand (ab 60° mit
  deren Mitte, flacher mit der näheren Ecke; `OSM2ETS_ROAD_EDGE=0`: wie früher um ihre halbe Breite davor). Asphalt läuft dabei in Asphalt
  weiter, auch wenn ein Schotterweg gerader liegt (`OSM2ETS_NO_KEEP_SURFACE=1`: nur nach dem Winkel), ebenso eine Straße in eine Straße
  und nicht in einen Fuß- oder Radweg. Zweigt eine Straße dort flacher als 40° ab, läuft sie unter der anderen Fahrbahn aus (5 cm tiefer), statt
  schräg abgeschnitten davor zu enden (aus: `OSM2ETS_NO_FLAT_MERGE=1`).
- Knotenhäufungen an Autobahndreiecken werden noch nicht als Ganzes behandelt.
- **Überlagerungsprüfung:** Nur eine Brücke oder ein Tunnel darf eine andere Fahrbahn überlagern.
  Der Writer meldet jeden Verstoß (`<input>.overlaps.geojson`). Stücke derselben Straße, die entlang
  der Straße näher beieinander liegen als ihre Breite, gelten als Nachbarn (dicht gesetzte Punkte in
  Bögen sind kein Verstoß, nur echtes Zurückfalten); ebenso die Stücke einer angeschlossenen Straße, die
  vor dem Prefab-Knoten noch im groben Prefab-Umriss liegen. Straßenenden zählen als gerade Stirnseite, nicht als Halbkreis.
- **Begrenzungskörper:** TruckLib schreibt nur Platzhalter; der Writer berechnet sie selbst (`Kdop.cs`, sonst erst
  im Editor per „Map → Recompute map“). Format wie in Editor-Karten: fünf Achsen x, y, z, (x+z)/2, (x−z)/2, die
  Diagonalen aus den Ecken der achsparallelen Box. Die Box ist bewusst großzügig (Knoten, Kurvenbogen, Gelände über
  die Quad-Ecken oder die Geländebreite, Prefabs über die .ppd-Punkte, Gebäude und Bäume über ihre Modellmaße).
  Geprüft mit `osm2ets-writer kdopcheck --map <im Editor nachgerechnete Karte> --prefab-dir <ordner>`: an den
  Editor-Karten acker, wald, feldwege, autobahnauffahrt, ortsschild und an osm_l1o (36 274 Items, im Editor
  nachgerechnet) liegt jede Editor-Box in unserer; Fläche im Mittel Straßen 7×, Gelände 3× so groß. Ob das Spiel
  die Karte damit ohne Editor-Schritt richtig lädt, ist im Spiel noch nicht geprüft.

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
osm2ets build -i test.osm.pbf -o build/test --lod L1 \
    [--bbox minLon,minLat,maxLon,maxLat] [--dem gelaende.tif …] [--dtm dgm.tif …] [--scale 1] [--origin lon,lat]
```

Ergebnis: `roads.ets.json`, `roads.geojson` und `roads.report.txt`. Die GeoJSON-Datei
zeigt genau die Geometrie, die ins Spiel geht, aufgeteilt in Abschnitte gleicher
Attribute – in QGIS nach `role` einfärben (`core` = Kernnetz, `link` = Rampe,
`connector` = Anschlussstraße) oder nach `bridge`/`tunnel`. Der Bericht nennt u. a.
die größte Lageabweichung von OSM und alle höhenfreien Kreuzungen mit zu wenig Abstand.

Höhenmodell: z. B. die freien Kacheln des Copernicus DEM GLO-30 (1° × 1°, GeoTIFF). Für
weitergegebene Karten ist die Namensnennung Pflicht (siehe Copernicus-Lizenz). GLO-30 ist ein
Oberflächenmodell (DSM): Wald und Gebäude heben es um mehrere Meter an, die Pipeline gleicht
das nur teilweise aus (unteres Perzentil, kräftige Glättung) – Terrassen, Dämme und enge Täler
gehen dabei verloren. Besser ist ein Geländemodell (DGM, „DTM“), in Bayern das DGM1 der
Bayerischen Vermessungsverwaltung (1 m, frei unter CC BY 4.0):

```sh
osm2ets dgm-bayern -i test.osm.pbf -o dgm_bayern.tif        # --res 2 (Standard), --margin 1000
osm2ets build -i test.osm.pbf -o build/test --lod L1 --dem dgm_bayern.tif
```

`dgm-bayern` bestimmt die 1-km-Kacheln (EPSG:25832, Name = Ost-/Nordwert in km, z. B.
`681_5542.tif`) für den Ausschnitt aus dem Kopf der OSM-Datei (oder `--bbox`) plus Rand, lädt
fehlende von `download1.bayernwolke.de` in einen Zwischenordner (`<out>.kacheln`, Vorhandenes
wird nicht neu geladen), setzt sie zusammen, mittelt auf `--res` Meter und schreibt ein GeoTIFF
mit dem Tag `OSM2ETS_DEM_KIND=dtm`. Braucht Internet und `rasterio`; Kacheln außerhalb Bayerns
gibt es nicht (bleiben leer). Für das Testgebiet Bayreuth-Nord sind es mit 1000 m Rand 182
Kacheln (mit `--margin 500` 132).

`build` erkennt ein Geländemodell am Tag oder per `--dtm datei` und filtert es nur leicht:
Straßen ohne unteres Perzentil (nur geglättet), Geländeraster Gauß 8 m (`dtm_terrain_sigma_m`)
statt Perzentil über 60 m und Gauß 40 m. Raster feiner als 2 m werden beim Lesen gemittelt.
Mehrere Modelle (`--dem`/`--dtm` mehrfach) gelten in der angegebenen Reihenfolge: an jeder
Stelle die erste Quelle mit Werten, an ihrem Rand (Landesgrenze, Lücke, Dateiende) über
`dem_blend_m` (300 m) weich in die nächste – z. B. `--dem dgm_bayern.tif --dem glo30.tif`.
Namensnennung für weitergegebene Karten: „Datenquelle: Bayerische Vermessungsverwaltung –
www.geodaten.bayern.de“, Lizenz CC BY 4.0, verändert (gemittelt, geglättet).

### 3. Straßentypen festlegen

```sh
writer/Osm2Ets.Writer/bin/Release/net10.0/osm2ets-writer looks --game "<ETS2-Spielordner>" --filter ger
```

listet die Straßentypen (`road_look`) aus den `.scs`-Archiven des Spiels. Die passenden
Namen in `writer/Osm2Ets.Writer/mapping.jsonc` eintragen. Einbahn-Straßen (z. B. jede
Autobahn-Richtungsfahrbahn) werden in Fahrtrichtung geschrieben, also vom roten zum
grünen Knoten. Ob eine gewählte Vorlage diese Richtung erwartet, im Editor prüfen.

### 4. Karte schreiben

```sh
osm2ets-writer write --input build/test/roads.ets.json \
    --out "<ETS2-Benutzerordner>/mod/user_map/map" --name osm_test --verify
```

Benutzerordner laut TruckLib-Doku unter Windows `Dokumente\Euro Truck Simulator 2`;
unter Proton (Linux) im Wine-Präfix:
`steamapps/compatdata/227300/pfx/drive_c/users/steamuser/Documents/Euro Truck Simulator 2`. Der Writer legt je Sektor eine leere `.layer`-Datei an – das SCS-Wiki
nennt fünf Pflichtdateien je Sektor, TruckLib schreibt `.layer` nur bei Bedarf.

Rückgabewerte: 0 = alles geschrieben, 1 = geschrieben, aber Straßen übersprungen
(Warnungen), 3 = Prüfung mit `--verify` fehlgeschlagen, 4 = nichts geschrieben.

Schritte 2 und 4 in einem: `scripts/build_map.sh test.osm.pbf osm_test --lod L1`. `OSM2ETS_TIME=1` gibt die Laufzeit je Abschnitt aus.

### 5. Im Editor öffnen und testen

Laut SCS-Modding-Wiki: Spiel mit dem Startparameter `-edit osm_test` starten (optional
`-noworkshop`) und mit **Run Map** losfahren. Die Begrenzungskörper berechnet der Writer selbst; **Map → Recompute
map** ist damit nicht mehr nötig, schadet aber nicht. Alternativ im normalen Spiel über die Konsole
`preview osm_test`.

Startpunkt für Run Map: Mitte der längsten Autobahnfahrbahn, nicht auf einer Brücke.

## Detailstufen (Profil `de`)

Jede Stufe enthält die vorige. Maßgeblich ist die OSM-Klasse (`highway=*`), nicht die
Nummer im `ref`-Tag.

| Stufe | Kernnetz (mit Rampen) |
|---|---|
| L1 | motorway, trunk (+ motorway_link, trunk_link) |
| L2 | + primary (+ primary_link), meist Bundesstraßen |
| L3 | + secondary (+ secondary_link), meist Landes-/Staatsstraßen |
| L4 | + tertiary (+ tertiary_link), meist Kreisstraßen |
| L5 | + alle übrigen Wege: unclassified, residential, living_street, service (auch Parkplatzgassen, Grundstückszufahrten), road, track, path, footway, cycleway, bridleway, pedestrian |

Rampen gehören nur dazu, wenn sie das Kernnetz berühren.

Zusätzlich in jeder Stufe (`extras` und `industry` im Profil):

1. **Industrie, Gewerbe, Firmen** höchstens 300 m (Weg entlang der Straße) von einer
   Kreuzung oder Abfahrt des Netzes. Ein erreichtes Gebiet wird ganz aufgenommen, mit
   allen Straßen darin. Auf Autobahnen und Kraftfahrstraßen selbst beginnt keine
   Zufahrt, nur an Rampenenden. Eine Firma neben der Autobahn ohne nahe Ausfahrt zieht
   so keine kilometerlangen Straßen nach sich. Ziele: `landuse=industrial|commercial|
   retail|quarry|farmyard|port`, `industrial=*`, `man_made=works`,
   `building=warehouse|industrial`, `craft=*`, `office=company`.
   **Tankstellen, Rastanlagen und Lkw-Parkplätze** (`amenity=fuel`,
   `highway=services|rest_area`, `amenity=parking` mit `hgv=yes|designated`) werden
   ebenso angebunden, aber auch direkt von der Autobahnfahrbahn aus und über alle Zu- und
   Abfahrten, damit die Schleife befahrbar bleibt.
   **Firmenflächen** (`landuse=commercial|industrial|retail` als geschlossener Weg mit mindestens
   einem Gebäude, das kein Wohnhaus/Nebengebäude ist) bis `industry.company_max_m` (1000 m Weg, auch
   über schon angebundene Zufahrten) von der Strecke werden samt Zufahrt aufgenommen und mit Namen,
   Marken, Kategorie-Tags (`shop`, `industrial`, `craft`, `office`, `man_made`, `product`, `amenity`,
   `building`) und Firmengebäuden ins Zwischenformat geschrieben (`companies[]`); der Writer setzt dort
   ein Depot (siehe unten). Stehen in einem Gewerbegebiet mehrere benannte Firmengebäude mit mindestens
   `industry.company_site_m2` (1500 m² Grundfläche, 0 = aus), bekommt jedes ein eigenes Grundstück: 50 m um das
   Gebäude, höchstens halb bis zu anderen Gebäuden, nicht über öffentliche Straßen; je Gebiet höchstens
   `industry.company_sites_max` (4), die größten zuerst. Möbelhäuser und Gießereien, deren Gebäude der Writer
   durch ein Depot mit eigenem Haus ersetzt (`industry.company_far_kinds`: OSM-Schlüssel oder Name), dürfen bis `industry.company_far_m`
   (2000 m Weg, 0 = aus) entfernt sein, wenn man sie von der Strecke aus sieht: Gebäude ab `industry.company_far_m2` (4000 m²), höchstens
   `industry.company_far_near_m` (300 m) neben ihr. Führt keine andere Straße hinein, zählt bei ihnen auch die Fahrgasse um das Gebäude
   (`service=parking_aisle` neben den Parkplätzen) als Zufahrt, samt ihrem Stück bis zur nächsten Straße.
2. **Kurze Verbindungen gleicher Stufe**: ein Weg über andere Straßen, höchstens 500 m
   lang, der zwei Straßen der Stufe verbindet, z. B. das Stück Bundesstraße zwischen zwei
   Autobahnrampen in L1. Schleifen, die an beiden Enden an einer Autobahn- oder
   Kraftfahrstraßenfahrbahn hängen, sind Rastplätze und zählen immer, bis 1,5 km. Andere
   Schleifen an derselben Straße (z. B. Dorfstraßen) zählen nur, wenn der Weg über das
   Netz mindestens 1,5-mal so lang ist.
3. **Notfallbuchten** (`highway=escape`), die direkt an der Strecke liegen.
4. **Straßenenden weitergeführt**: Wo die Auswahl endet, die Straße in OSM aber
   weitergeht, werden die anschließenden Straßen 50 m (Spielmeter) mitgenommen, an
   weiteren Abzweigen nur geradeaus. Danach endet die Straße offen
   (`extras.end_extension_m`).
5. **Sichtstücke** (Rolle `visible`): Straßen höherer Stufen, die man von der Strecke aus
   sieht – damit z. B. unter einer Autobahnbrücke auch in L1 der Weg liegt, über den sie führt,
   statt eines Geländers auf ebenem Boden. Höhere Stufen setzen diese Straßen fort.
   - Kreuzt eine solche Straße eine Straße der Stufe höhenfrei (unter einer Brücke, auf einer
     Brücke darüber, durch einen Tunnel), wird sie beiderseits der Kreuzung 200 m mitgenommen
     (`extras.visible_crossing_m`), an Abzweigen nur geradeaus.
   - Abschnitte höchstens 60 m neben einer Straße der Stufe (`extras.visible_near_m`):
     Parallelwege, Abzweige an Knoten des Netzes. Lücken bis 40 m werden geschlossen,
     freistehende Reste unter 30 m entfallen, ebenso Abschnitte, die so viel höher oder tiefer
     liegen, dass keine Böschung 1 : 1,5 dazwischen passt – außer rund um eine höhenfreie
     Kreuzung (30 m längs des Wegs, bei schräger Kreuzung 30 m / sin α), an Brücken samt 60 m davor
     und dahinter, neben und unter Brücken der Stufe (Wege im Tal) und bei Lücken bis 40 m mitten in einem Stück
     oder vor einem Knoten mit weiteren Stücken (sonst fehlte z. B. ein 16-m-Stück der St 2183 neben der
     A-70-Brücke oder eine Einmündung); bis 80 m, wo eine Böschung 1 : 1 reicht, bis 160 m und auch am freien Ende, wo 1 : 1,25 reicht.
     Läuft der Weg fast parallel (≤ 30°) neben einer Straße
     höherer Klasse und höchstens 3 m höher oder tiefer, zählen mindestens 3 m Abstand: Dort führt
     ihn der Writer in größerem Bogen (sonst fehlten 40 m der Fuhrmannshöhe neben der Rampe am
     Bindlacher Berg, nur 1,3 m höher). Ganze Kanten bleiben auch, wenn sie kurz sind: Sie
     verbinden zwei Knoten (z. B. 6 m Feldweg zwischen Brückenende und Einmündung).
   - Offene Enden gehen weiter, solange man sie von einer befahrbaren Straße der Stufe
     aus sieht (`extras.visible_sight_m`, Vorgabe 300 m Sichtweite, 0 = aus): Sichtlinie von 2,5 m über der Fahrbahn,
     verdeckt durch Gelände, OSM-Gebäude und Wald (mehr als 10 m unterhalb der Wipfel, 15 m über dem Boden). Verdeckte Lücken bis 40 m zählen mit, an Knoten geht es geradeaus,
     sonst in alle Abzweige, höchstens viermal die Sichtweite. Für Fuß- und Radwege gilt dasselbe. An zu steilen Stellen bleibt das Ende offen. Nur mit
     Geländemodell. Es zählt das Gelände der Karte (geglättet und neben Straßen an deren Höhe angeglichen, `terrain.map_surface`), nicht das rohe
     Höhenmodell: Einen schmalen Wall neben der Autobahn etwa gibt es dort nicht, also verdeckt er auch nichts. Auf Brücken sitzt das Auge über der Fahrbahn.
   - Dazu kommen alle Straßen, Feld-, Fuß- und Radwege, die man auf diese Entfernung sieht, auch wenn kein Stück davon in
     `visible_near_m` liegt (`extras.visible_stretch_m`, Vorgabe 50 m, 0 = aus): die Wohnstraße 70 m neben der Autobahn mit
     ihren Zufahrten, Abzweige gezeigter Wege, Umfahrungen von Hallen. Geprüft wird alle 10 m. Freistehende Stücke, von
     denen man weniger als `visible_stretch_m` sieht, entfallen. Wo die Stufe eine Straße 50 m hinter der letzten Kreuzung
     abschneidet (`end_extension_m`), geht sie als Sichtstück weiter. Nur bei den 60 m bleiben Wege auf
     Firmenflächen mit Zufahrt (dort baut der Writer Depot und Hof).
   - Eine befahrbare Straße, die als Sichtstück weitergeht, steht im Zwischenformat als zwei Straßen mit gemeinsamem Knoten
     (`osm_node`, am Schnitt negativ). Depots und Garage suchen nur befahrbare; danach fügt der Writer beide zusammen. Der Schnittpunkt
     entfällt dabei, wenn er auf der Geraden zwischen seinen Nachbarn liegt.
   - Bleiben an einem Knoten nur eine befestigte Straße und ein seitlich abzweigender Schotterweg übrig, kommen 60 m der
     geradeaus weiterführenden Straße dazu (`extras.visible_through_m`, 0 = aus). So kann der Writer eine Einmündung bauen,
     sonst knickte die Straße dort in den Schotterweg ab. Dasselbe, wo nur zwei gleichartige Straßen übrig bleiben, die
     dort um mehr als 60° umknicken, und wo drei zusammentreffen, von denen keine zwei einander gegenüberliegen.
   - Verdeckte Lücken einer Straße bis 150 m gehören dazu (`extras.visible_join_m`, 0 = aus; nicht bei Feld- und Fußwegen): Verschwindet sie hinter
     Häusern und kommt danach wieder ein gezeigtes Stück oder eine gezeigte Straße, läuft sie durch, an Knoten geradeaus. So hat auch die Kreuzung
     am anderen Ende alle Arme. Eine abzweigende Einfahrt zählt nicht als Fortsetzung, und eine geschlossene Lücke kann das Ziel der nächsten sein.
   - Hört ein Stück mitten auf einem Weg auf, weil der Rest verdeckt ist, und fehlen bis zum nächsten Knoten höchstens 100 m, gehört der Rest dazu
     (`extras.visible_round_m`, 0 = aus). Ebenso eine verdeckte Lücke bis zu dieser Länge zwischen zwei Stücken desselben Wegs.
   - Gesperrte Straßen und Feldwege (`access=no|private`) und Fahrgassen abseits der Parkplätze, die man sieht, kommen ebenso dazu, ohne befahrbar
     zu werden (`extras.visible_closed`, `false` = aus). Auf Firmenflächen nur dicht an der Strecke. Nicht dabei sind Umfahrten unter 120 m um ein
     Haus und Wege an einer Tankstelle oder bis 40 m daneben: Der Writer ersetzt sie durch sein Prefab und braucht die Straße davor für die Zufahrt.
     Endet so ein Weg offen neben einem Weg der Karte, kommt ein gewöhnlicher Weg bis 50 m dazwischen (`extras.visible_link_m`) auch dazu, etwa die
     Einfahrt vom Tor zur Straße: hinter einem querenden Fußweg weiter bis zur Fahrbahn, und das Stück hinter dem Tor bleibt, auch wenn es kürzer
     als 15 m ist.
     Verdeckte gesperrte Wege zwischen zwei gezeigten kommen bis 150 m dazu (`extras.visible_join_m`), auch über mehrere OSM-Wege hinweg.
   - Setzt eine Grundstückszufahrt einen Service-Weg der Karte an seiner Ecke geradeaus fort, hängt sie dort an ihm, damit der Writer eine
     Einmündung bauen kann.
   - Lücken im Netz bis 50 m werden geschlossen (`extras.visible_link_m`, 0 = aus): Endet ein Stück so dicht vor einem
     Knoten, an dem schon eine Straße liegt, geht es bis dorthin weiter – etwa die letzten 10 m eines asphaltierten
     Feldwegs bis zur Landstraße. Hört an dem Knoten genau ein Fuß- oder Radweg auf, gilt das ebenso: Das kurze Stück Feldweg führt ihn
     bis zum nächsten Weg weiter.
   - Ein Pfad bis 10 m von einem Feldweg zu einem anderen wird selbst Feldweg. Laufen die beiden dort fast parallel, rückt der von den
     befahrbaren Straßen weiter entfernte an dieser Stelle weg, bis 24 Spielmeter dazwischen liegen, Platz für zwei Einmündungen; Abzweige
     auf derselben Seite gehen mit.
   - Klassen: alles, was L5 zeigt (`extras.visible_highway`). An Autobahnfahrbahnen enden die
     Stücke 15 m davor (keine ebenerdige Einmündung). Im Spiel: Straßentyp wie sonst, aber nicht
     auf Karte/Navi, Navi meidet; KI-Verkehr wie sonst (`visible` in `mapping.jsonc`).
   - Grundstückszufahrten (`service=driveway`) höchstens 150 m neben einer befahrbaren Straße der Stufe (bis 300 m, wenn sie mindestens 40 m lang sind und an einer Straße der Karte hängen)
     (`extras.visible_driveway_m`, 0 = aus; Zufahrten bis 90 m, über die ein Service-Weg der Karte erst an eine Straße kommt, werden
     gewöhnliche Straßen) stehen als eigene Liste `driveways[]` im Zwischenformat, nicht im
     Straßennetz. Der Writer baut nur die Teile, die man von
     einer befahrbaren Straße aus sieht (Auge 2,5 m über der Fahrbahn; Gelände, Häuser und Wald verdecken), als
     schmalen Weg ohne Verkehr, nicht auf Karte und Navi; bei unbefestigter `surface` als Schotterweg. Sie reichen
     bis unter den Fahrbahnrand und enden vor Häusern, Parkplätzen und Firmen-Depots. Fehlt die zugehörige Straße
     in der Stufe, bleibt das Ende offen. Braucht ein Geländemodell; `OSM2ETS_NO_DRIVEWAYS=1` schaltet das ab.
     Wo Platz ist, bekommen sie eine Kreuzung: Der Writer teilt die Straße (oder die andere Zufahrt) am Abzweig und
     setzt das passende T-Prefab, je Arm mit mindestens 13 m, an Kreuzungen der Landstraße 31 m. Reicht das nicht,
     liegt aber höchstens 25 m daneben auf der Gegenseite eine Einmündung, wird die Zufahrt deren vierter Arm. Sonst
     endet sie wie oben am Fahrbahnrand. `OSM2ETS_NO_DRIVEWAY_JUNCTIONS=1` schaltet nur die Kreuzungen ab.
     Ist die Straße gegenüber nur ein Sichtstück (Wohn- oder Nebenstraße ohne Spurangabe), wird sie ebenso schmal gebaut (`narrow` in
     `mapping.jsonc`), damit die kleine Kreuzung `mod_ger_46` passt. Hängt sonst eine schmale Straße (`ger4`) an einem
     breiten Kreuzungsarm und ist sie mindestens 35 m lang, kommt der 20-m-Übergang `ch_4203b` dazwischen
     (`OSM2ETS_NO_MINIM_TRANS=1` schaltet ihn ab). Das gilt auch für den Seitenarm der Einmündungen in 2+1-Straßen, wenn der
     Service-Weg mindestens 70 m lang ist; kürzere und Parkplatz-Zufahrten werden ganz in Armbreite gebaut.
   - Wohn- und Nebenstraßen (`residential`, `living_street`, `unclassified`, `road`), die nur Sichtstück sind und in OSM weder zwei Fahrstreifen
     noch eine Markierung noch mehr als 5,5 m `width` haben, baut der Writer schmal (`narrow`: `ger4`, 5 m ohne Markierung) statt 10 m breit. So
     haben die kleinen Kreuzungen (`mod_ger_42`, `ger_14006`) Platz, wo zwei Knoten dicht beieinander oder Häuser daneben liegen. Entschieden wird je
     OSM-Weg; an Firmenflächen bleiben sie breit (aus: `OSM2ETS_NO_NARROW_MINOR=1`).

6. **Eisenbahn** (Rolle `rail`, in allen Stufen): Wie die Sichtstücke nur Abschnitte, die man von
   der Strecke aus sieht – höchstens 300 m neben einer Straße der Stufe (Kern und Rampen, nicht
   Zufahrten oder Sichtstücke; `railway.near_m`) und 300 m beiderseits einer höhenfreien Kreuzung
   mit ihr (`railway.crossing_m`). Lücken bis 300 m werden geschlossen, freistehende Stücke unter
   200 m entfallen. Stillgelegte Gleise (`railway=disused`, `railway.kinds`; auch mit `service=*`) kommen dazu, neben jeder befahrbaren Straße der Karte und ab 40 m
   Länge: `blke31` ohne Züge. Der Writer plant Straßen und Kreuzungen ohne sie (`OldRails.cs`). Wo Platz ist, baut er einen Bahnübergang ohne Schranken; zwischen
   zwei Einmündungen rücken diese dafür je bis 6 m auseinander und das Gleis bis 8 m in die Mitte. Sonst hört es an der Fahrbahn auf, unter Brücken läuft es durch; abgebaute (`abandoned`, `razed`) bleiben weg. Sonst nur `railway=rail` ohne `service=*` (Anschluss-, Abstell-, Rangiergleise
   bräuchten Weichen-Prefabs); Überholgleise (`service=siding`) kommen dazu, wo sie höchstens 8 m neben einem gezeigten Gleis
   liegen (`railway.sidings`): auf dessen Höhe, ohne Züge (`blke31` „rail blke temp“), an der Weiche laufen beide ineinander. Gleise sind ein eigenes Netz ohne Verbindung zu den Straßen; im
   Zwischenformat laufen sie als Pseudo-Klasse `highway=railway` mit der Gleiszahl (`tracks`) als
   `lanes`. Höhen: Glättungsfenster 400 m, höchstens 2,5 % Steigung (auch an Bauwerken und
   Unterführungen; `railway.smoothing_window_m`, `railway.max_grade`); Gleisbrücken werden nicht
   pauschal angehoben, unter einer Autobahn wird das Gleis abgesenkt, unter anderen Straßen die
   Straße angehoben, über einer Straße (nicht Autobahn) die Straße abgesenkt. Im Spiel: SCS-Vorlagen
   `blke34` „rail blke AI 01 tmpl“ (ein Gleis) bzw. `blke33` „rail blke double AI 01 tmpl“
   (`tracks` ≥ 2) mit KI-Zügen, nicht auf Karte/Navi. Grenzen:
   - Eingleisige Vorlagen haben nur eine Fahrspur: KI-Züge fahren in Linienrichtung (nach
     `railway:preferred_direction`, sonst in OSM-Richtung).
   - Spuren ohne Oberleitung: nur Dieselzüge; Oberleitungen setzt osm2ets nicht.
   - **Bahnübergänge** (auch an Sichtstücken; aus: `OSM2ETS_NO_LEVELCROSSINGS=1`): Prefab je nach Gleiszahl und Winkel –
     eingleisig quer `at_2i04h` oder 60° schräg `ch_2y00a`, zweigleisig quer `ger_2i03j` oder 45° schräg `2i039`/`ger_2i03l`
     (gespiegelt). An schmalen Straßen (`ger4`) das 4,80 m breite `un_14083` (eingleisig, quer), an Sichtstücken ohne `crossing:barrier` das kürzere `blkw_1401b` ohne Haltlinien und Schranken, nach `crossing:saltire` mit Andreaskreuz; bei zwei Gleisen oder schrägem Gleis das
     breite mit dem Übergang `ch_4203b` an beiden Seiten, wenn bis zur nächsten Kreuzung 25 m, sonst 35 m Straße da sind. Schranken und Lichter bringt es selbst mit und bewegt sie (außer bei `crossing:barrier=no`); für das schmale ergänzt `def/world/semaphore_model.osm2ets.sii` die deutsche Schranke des Spiels. Hat die Straße einen Gehweg, bekommen die Ecken auf dieser Seite ihn auch („sidewalk“, `ger_sw_a`; nicht an `ch_2y00a` und den schmalen, das Spiel hat dort keine). Bis 32° Abweichung vom Prefab teilen sich Straße und Gleis. Zwei
     einzelne Gleise bis 9 m nebeneinander bekommen das zweigleisige Prefab; daran hängen sie ohne Verbindung (ein Knoten
     fasst nur eine Straße), Züge fahren dort nicht hinüber. Kein Prefab an Feldwegen, Einbahnstraßen, Straßen
     mit mehr als zwei Spuren, ab drei Gleisen, bei spitzerem Winkel oder zu nah an einer Kreuzung oder Brücke: Dort bleibt das Gleis an befahrbaren
     Straßen beiderseits 15 m unterbrochen (`railway.level_crossing_gap_m`), an Sichtstücken läuft es durch. An Weichen
     zwischen Strecken läuft nur das geradeste Paar durch.
   - **Bahnsteige** (`railway=platform`, `railway.platforms`; Fläche, Multipolygon oder Linie, nicht unterirdisch): Liegt einer höchstens 4 m
     neben einem Gleis, das höchstens 300 m weiter ohnehin gezeigt wird, läuft es an ihm entlang und bis 30 m dahinter, vor dem nächsten Bahnübergang
     nur bis 15 m an die Straße; Überholgleise kommen mit. Bahnsteige ohne gezeigtes Gleis entfallen. Aufbau im Writer: siehe „Bahnsteige“.
     Fuß- und Radwege, die höchstens 1,5 m neben seinem Umriss enden, kommen bis zum nächsten Weg der Karte dazu (höchstens 150 m): Ein Bahnsteig
     ist kein Knoten des Wegenetzes, sein Zugang sieht sonst wie eine Sackgasse aus.
   - Modellbreiten (5 m bzw. 11 m) geschätzt, Randstreifen `shldr_rail` nicht gesetzt; ob KI-Züge an
     den offenen Gleisenden sauber verschwinden, ist ungeprüft.
   - Feld-/Fußwege werden nie über ein Gleis hinweg auf dessen andere Seite geschoben.

7. **Gebäude** (in allen Stufen): `building=*` bis 300 m neben Kern und Rampen der Stufe
   (`buildings.near_m`), je als ein SCS-Modell – siehe „Gebäude (SCS-Modelle)“.

In L5 kommen alle Wege dazu. Wege ohne Lkw-Verkehr bekommen im Spiel eigene Schalter
(`mapping.jsonc`):

| Weg | ETS2-Straßentyp | Schalter |
|---|---|---|
| `track` (Feld-/Waldweg) | `blke27` „blke road 1 dirt minim tmpl“, Look 2_blke/no_lanes (wie in der SCS-Karte in Deutschland) | Geheimstraße, Navi meidet, kein KI-Verkehr |
| `track`, asphaltiert (`surface` asphalt/concrete/paved) | `ger4` (knapp 5 m), breitere (`lanes` > 1, `width` > 5 m) `ger3` (10 m); Einbahn `ger5` | wie oben, Einbahn mit KI-Verkehr |
| `path`, `footway`, `cycleway`, `bridleway`, `pedestrian` | `un11_sw` „un sidewalk road“ (3 m) | nicht auf Karte/Navi, Navi meidet, kein KI-Verkehr |
| dieselben als Trampelpfad (`informal=yes` ohne befestigte `surface`, oder `surface` = `ground`, `dirt`, `earth`, `mud`, `grass`; nicht auf Brücken und in Tunneln) | `look29` „narrow way walkers“ (1,2 m), Belag 32 (Erde) | wie Fußwege |
| `service` = `parking_aisle`, `driveway`, `drive-through`, `emergency_access` | `ger4` „ger road 1 minim“ | wie Fußwege |
| übrige `service`-Wege | `ger4`, breitere (`lanes` > 1, `width` > 5 m, kurze Rastplatz-Zufahrt) `ger1` | wie Straßen |
| alles mit `access=private`/`no` (ohne Kfz-Freigabe), z. B. Firmengelände | Typ wie sonst | Geheimstraße (nach dem Befahren auf der Karte), nicht im Navi, kein KI-Verkehr (`restricted`) |

Service-Wege in beide Richtungen haben keine Fahrbahnmarkierung (Variante `no_lanes`). Zusatzteile (`parking_at`, `parking_de`) setzt der Writer an
keiner Straße.

An Feld-, Fuß- und Radwegen sowie Parkplatzgassen setzt der Writer keine Kreuzungs-Prefabs.
Ausnahme: Der Anfang einer Gasse, die von einer Straße auf einen Parkplatz führt, wird als dessen Einfahrt gebaut (`service: parking_entry`), mit Kreuzung,
auch wenn sie in OSM aus mehreren Wegen besteht (etwa mit einer Brücke über den Graben davor). Neben einem Depot bleibt sie stehen.
Mit `surface=gravel` oder einer anderen unbefestigten Oberfläche ist sie hinter der Kreuzung ein Schotterweg.
Die Straße endet kurz hinter dem Rand des Platzes, der Rest ist sein Asphalt; zweigt die Gasse direkt am Platz von einer Zufahrt ab, gibt es gar kein Stück
Straße. Ist die Gasse gesperrt (`access=private|no`) oder liegt keiner ihrer Knoten auf dem Platz, sieht man die Einfahrt nur: von der Seite mit dem längeren Weg bis zum Platz (höchstens 150 m) und wenn
kein anderer Service-Weg der Karte neben ihm herführt. Über die Gassen eines solchen Platzes kommt auch der nächste dazu. Führt sie
am anderen Ende ebenfalls auf eine Straße, ist dort eine zweite Einfahrt; höchstens 25 m neben einer Kreuzung reicht sie nur bis an den Bordstein (`service: parking_kerb`).
Die Modellbreite von `ger4` und `blke27` (4,5 m) ist geschätzt, nicht vermessen. Nie dabei:
Treppen, Baustellen, geplante Straßen, Rennstrecken, Busspuren; in L1–L4 außerdem
Parkplatzgassen, Grundstückszufahrten und Wege ohne Kfz-Zugang.

Der frühere Mechanismus „Anschlussstraßen bis zur nächsten Kreuzung“
(`connectors.depth`) ist weiter im Profil einstellbar, im Profil `de` aber aus.

## Maßstab und Koordinaten

- Projektion `EPSG:25832` (ETRS89/UTM 32N), fester Ursprung = Mittelpunkt Deutschlands.
  Getrennt erzeugte Teilgebiete passen dadurch später aneinander.
- Spielachsen: x = Osten, z = Süden (Norden = −z), y = Höhe; Sektoren 4 × 4 km.
- Der Bericht nennt den größten Koordinatenbetrag und die Float32-Auflösung dort
  (Testgebiet bei Bayreuth: ~130 km vom Ursprung → ~8 mm). Ob die Engine bei mehreren
  hundert Kilometern sauber bleibt, ist ungeklärt – das ist ein Punkt für den Spieltest.
- `--scale N` skaliert die Lage, Höhen standardmäßig gleich (Steigungen bleiben).
  Brückenhöhen und Rampen gelten in Spielmetern, weil Fahrzeuge immer 1:1 sind.
  **Bei 1:19 passen Anschlussstellen geometrisch nicht mehr** (Rampen zu kurz); der
  Bericht meldet das als Kreuzungen mit zu wenig Höhenabstand. Außerdem fallen Stücke
  unter 1,25 Spielmetern weg (bei 1:19 alles unter ~24 m in echt). Für skalierte Karten
  bräuchte es eine Generalisierung, die es noch nicht gibt.

## Höhen, Brücken, Tunnel (Heuristik)

Berechnet auf einem gemeinsamen Graphen aller Straßen; an einem OSM-Knoten haben alle Straßen dieselbe Höhe.

1. Gelände entlang der Straße aus dem Höhenmodell (`--dem`/`--dtm`, GeoTIFF/VRT): bei Oberflächen-
   modellen bodennahes Perzentil (25 %), dann geglättet (Geländemodelle nur geglättet) (120 m; Autobahn 200 m, Kraftfahrstraße 180 m, Rampen 140 m; unter
   Brücken wird überbrückt, damit die Enden nicht ins Tal gezogen werden). Steigung höchstens
   `terrain_max_grade` (6 %), auf Wohn- und Nebenstraßen und Service-Wegen `terrain_max_grade_minor` (10 %), auf Feld-, Fuß- und
   Radwegen `terrain_max_grade_track` (15 %). Die Höhen entstehen der Reihe nach: erst Autobahnen, Kraftfahrstraßen und Gleise,
   dann Rampen und Bundes- bis Kreisstraßen, dann Nebenstraßen, zuletzt die Wege. Jede Gruppe schließt an die schon festen an und
   zieht sie nicht mit – eine Kette von Feldwegen hinunter ins Tal hatte die A 9 stellenweise bis 8,7 m unter das Gelände gezogen.
   Ohne Modell liegt alles auf Höhe 0. Fahrgassen von Rastplätzen folgen einem
   Geländemodell mit 30 m Fenster (ihre Rampen 60 m) und bestimmen die Höhe ihrer Knoten; dort gibt es keine waagerechte Kreuzungsfläche.
2. Parallele Richtungsfahrbahnen von Autobahnen/Kraftfahrstraßen bis 25 m Abstand liegen gleich
   hoch (keine Stufe im Mittelstreifen).
3. Brücken ab `min_bridge_length_m` (8 m), die keine Straße des Netzes kreuzen (z. B. über einen Bach), bleiben mit
   Geländemodell auf der Höhe ihrer Ufer. Ohne Geländemodell werden sie um `bridge_clearance_m × layer` (6,0 m)
   angehoben – außer Brücken von Autobahnen/Kraftfahrstraßen; die Anhebung fällt mit höchstens `max_ramp_grade` (5 %) ab.
   Brücken über eine Straße des Netzes werden nur so weit angehoben, wie Schritt 5 es verlangt.
4. Jedes Bauwerk wird als Ganzes zwischen Widerlagern bzw. Portalen interpoliert.
5. Durchfahrtshöhe: Unter jeder Brücke sind mindestens **4,5 m** frei. Trägt die untere Straße in OSM `maxheight` (oder
   `maxheight:physical`), gilt dieser Wert; `default` und Ähnliches zählt als keine Angabe.
   - Gemessen wird ab der Unterkante des Bauwerks (1,6 m unter der Fahrbahn) und über die ganze Überdeckung: untere Fahrbahn
     mit beiden Rändern unter der ganzen Bauwerksbreite, mit den echten Höhenverläufen beider Straßen. Ein Weg, der gleich
     hinter der Brücke ansteigt, hatte sonst in der Mitte 4,4 m und am Rand 2,8 m. Dazu 2 m mehr Breite je Straße für den
     Versatz der Fahrbahnachsen im Writer und 0,3 m Reserve, mit Geländemodell beim Anheben und Absenken noch 0,2 m für die
     danach angewandten Steigungsgrenzen.
   - Ein kurzer Tunnel (bis 80 m) unter einer Straße der Karte ist dieselbe Unterführung. Eine Kreuzung gleich vor seinem Portal
     geht mit ihrer waagerechten Fläche mit hinunter.
   - Fuß- und Radwege unter einer Brücke (dort fährt niemand durch), längere Tunnel und Kreuzungen ohne Bauwerk brauchen nur
     6,0 m zwischen den Fahrbahnen, an der Achse gemessen.
   - Ein Tunnel unten wird abgesenkt, ebenso eine untergeordnete Straße unter einer Autobahn/Kraftfahrstraße (die Autobahn
     bleibt auf Geländehöhe, wie in Wirklichkeit, z. B. B 85 unter A 70); sonst wird die obere Straße angehoben. Nach den
     Steigungsgrenzen wird noch einmal geprüft und an der Kreuzung nachgebessert; Kreuzungspunkte bewegen sich dabei nur vom
     anderen Weg weg.
   - Der Writer misst zum Schluss nach (`Headroom.cs`): Er rechnet beide Straßen als die Kurve, die das Spiel durch ihre Punkte
     legt, und senkt die untere wieder, wo ein Kreuzungs-Prefab, ein Bogen oder ein verteiltes Steilstück sie angehoben hat.
     Was wegen einer Kreuzung oder eines Straßenendes unter der Brücke nicht geht, meldet er als Warnung mit Ort und Höhe
     (aus: `OSM2ETS_NO_HEADROOM=1`).

Das ist eine Näherung aus OSM-Tags, keine Vermessung.

## Zwischenformat (`osm2ets/intermediate`, Version 1)

- `roads[]`: `points` (Spielkoordinaten), `runs` (Attributabschnitte: `highway`, `role`,
  `oneway`, `lanes`, `bridge`, `tunnel`, `layer`, `ref`, `maxspeed`, `maxheight` in m, `markings` = Fahrbahnmarkierung ja/nein oder
  null, `overtaking` = `no` oder null, `roundabout` = true oder null, `osm_ways`),
  `start`/`end` (OSM-Knoten oder `cut` am Rand). Gleise: `highway` = `railway`, `role` = `rail`,
  `lanes` = Gleiszahl.
- `buildings[]`: `osm` (z. B. `w123`, `r45`), `building`, `kind`, `landuse`, `center` [x, z],
  `length`/`width` (kleinstes umschließendes Rechteck), `angle` (Richtung der Längsseite in Grad,
  x-z-Ebene), `area`, `fill` (Grundfläche / Rechteck), `height`, `levels`, `street` (Einheitsvektor
  [x, z] zur nächsten Straße oder null). Teile eines zerlegten Gebäudes tragen hinter `osm` eine Nummer (`w123/0`).
- `forests[]`, `landcover[]`, `water[]`: Flächen mit `osm`, `leaf` bzw. `kind` und den Ringen
  `outer`/`inner` [x, z] (Bodenbedeckung mit Reihen zusätzlich `angle`, Äcker `crop`); `trees[]` (`pos`, `leaf`, `genus`, `height`) und `tree_rows[]` (`points`) –
  siehe die Abschnitte zu Wäldern, Geländematerial und Wasser. `waterways[]`: Wasserläufe mit `osm`, `kind`,
  `name`, `width` und `points` [x, z] (siehe Wasserläufe).
- `companies[]`: Firmenflächen mit `osm_way`, `landuse`, `points` [x, z] (Außenring), `names` (Name/Marke/Betreiber
  der Fläche, dann der Gebäude und Punkte darin), `named[]` (dieselben Namen je Objekt: `brand`/`name`/`operator`,
  `source` = `area`|`building`|`poi`, `tags` des Objekts), `tags` (Kategorie-Schlüssel → Werte, `;`-getrennt),
  `reach_m` (Weglänge der Zufahrt) und `buildings[]` (`center`, `area`, `building`) – siehe Firmen.
- `car_parks[]`: ebenerdige Parkplätze auf diesen Flächen mit `osm_way`, `company` (OSM-Weg der Firmenfläche),
  `points` [x, z], `surface`, `access`, `parking` (nur Parkbuchten an einer Straße: `street_side` …), `aisles` [x, z] – siehe Parkplätze auf Firmenflächen.
- `rest_areas[]`: Rastplätze mit `osm_way`, `name`, `points` [x, z], `parking[]` (`osm_way`, `points`, `hgv`, `capacity`, `capacity_hgv`,
  `surface`) und `furniture[]` (`osm_node`, `kind` = `picnic_table`|`bench`, `position` [x, z]) – siehe Rastplätze.
- `signs`: Beschilderung aus OSM (Positionen [x, z]): `priority[]` (`traffic_sign=DE:301`), `right_of_way[]` (`highway=give_way|stop`: `osm`, `kind`, `position`, `heading`
  = Fahrtrichtung oder null, `ways`), `motorway_exits[]` (Abzweige von Rampen: `osm`, `ref[]`, `name[]`, `position`, `arriving`/`leaving` =
  OSM-Wege), `destinations[]` (`way`, `start`, `end`, `forward`/`backward`/`leaving` mit `to`, `ref`, `colour`, `symbol`, `lanes[]`),
  `distance_signs[]` und `sign_posts[]` – siehe Schilder an Kreuzungen und Ausfahrten.
- `street_items[]`: Objekte an der Straße mit `osm`, `kind`, `position` [x, z], `bearing` (OSM `direction` in Grad oder null), bei Haltestellen
  `shelter` und `shelter_position`, bei Containern `materials` – siehe Objekte an der Straße.
- `gates[]`: Tore und Schranken (`barrier=gate`, `lift_gate`, `full-height_turnstile`) mit `osm`, `kind`, `position` [x, z].
- `pitches[]`: Fußballplätze und Hubschrauberlandeplätze (`sport=soccer`, `aeroway=helipad`) mit `osm`, `kind` (`soccer`, `helipad`), `center` [x, z],
  `length`/`width`, `angle`; `loading_docks[]`: Laderampen (`amenity=loading_dock` an der Wand eines Gebäudes) mit `osm`, `building`, `position`
  [x, z] und `out` (Einheitsvektor von der Wand weg) – siehe Sportplätze, Landeplätze und Laderampen.
- `platforms[]`: Bahnsteige neben den Gleisen der Karte (`railway=platform`) mit `osm`, `ref`, `height` (m über Schienenoberkante oder null), `surface`,
  `shelter`, `bench`, `bin`, `lit` und `ring` (Umriss, Punkte [x, z]) – siehe Bahnsteige.
- `level_crossings[]`: Bahnübergänge (`railway=level_crossing`) mit `osm`, `position` [x, z], `barrier` (`crossing:barrier` oder null), `light` und `saltire`.
- `walls[]`: Mauern und Zäune (`barrier=wall`, `retaining_wall`, `fence`) mit `osm`, `barrier`, `wall` (bei Zäunen `fence_type`), `material`, `height` (m), `layer`, `points` [x, z].
- `turn_arrows[]`: OSM-Wege der Karte mit `turn:lanes`: `way`, `points` [x, z], `forward`/`backward` (je Fahrstreifen von links seine Richtungen) –
  siehe Fahrbahnmarkierungen.
- `driveways[]`: Grundstückszufahrten nahe der Strecke mit `osm_way`, `points` [x, z], `surface`, `far` (weiter als 150 m) – siehe Sichtstücke.
- `junctions[]`: Knoten mit allen angrenzenden Straßenenden und deren Richtung –
  Grundlage für die geplanten Kreuzungs-Prefabs.
- `qa.low_clearance_crossings`: höhenfreie Kreuzungen mit < 4,5 m Abstand.

## Tests

```sh
python3 -m pytest                                   # 164 Tests, synthetische Netze
OSM2ETS_REAL_EXTRACT=north-bayreuth.osm.gz python3 -m pytest -k real
dotnet run --project writer/Osm2Ets.Writer.Tests    # 160 Writer-Tests: Zuordnung, Prüfung, Speichern/Laden, Verbinden, Prefabs, Gelände, Gebäude, Wasser, Wasserläufe, Firmen, Firmenhöfe, Lager, Parkplätze, echte Firmennamen, Garagen, Navi-Wege, Begrenzungskörper
dotnet run --project writer/Osm2Ets.Writer.Tests -- Firmenhof   # nur Tests mit diesem Text im Namen
```

Als echter Ausschnitt dient die OSM-Testdatei `core/files/north-bayreuth.osm.gz`
aus dem GraphHopper-Repository (A 9, A 70, B 85).

Hinweis zu TruckLib 0.5.1: Beim Anhängen wird kein Sektor für den Mittelpunkt des neuen
Stücks angelegt, und `Map.Save` schreibt nur angelegte Sektoren. Ein Stück, dessen
Mittelpunkt in einem Sektor ohne Knoten liegt, ginge sonst beim Speichern still verloren.
Der Writer legt diese Sektoren selbst an; ein Regressionstest deckt das ab.

## Prefabs (Anschlussstellen und Kreuzungen)

Mit `--game <ETS2-Spielordner>` (oder entpackten `.ppd`-Dateien in `--prefab-dir`) setzt der
Writer SCS-Prefabs. Spieldateien werden nur gelesen, nie mitgeliefert. Einzelne Dateien lassen
sich mit `osm2ets-writer extract --game … --paths liste.txt --out …` aus den `.scs`-Archiven kopieren.

- Ausfahrt: Aufweitung 2→3 + Teilung 3→2+1; Einfahrt gespiegelt. Das zweite Prefab übernimmt
  die Richtung an der Fuge vom ersten. Gegenüberliegende Aus-/Einfahrten werden auf ≥ 19 m
  auseinandergerückt. Rampenpunkte, die näher an der Hauptfahrbahn liegen als der Rampenknoten
  des Prefabs, entfallen (sonst schwenkt die Rampe über die Hauptfahrbahn zurück).
  Straßengelände wird nur zur Zwickelseite entfernt.
- Liegt unter dem äußeren Prefab (Aufweitung bzw. Spurende) eine Brücke oder ein Tunnel, rückt es
  hinter das Bauwerk; dazwischen läuft eine Straße `ger17` ("ger hw2 ext one lane tmpl", zwei Spuren
  plus Zusatzspur) über das Bauwerk – wie in der SCS-Karte. Ein Prefab ist massiver Boden: auf einer
  Brücke über eine Straße stieg das Gelände darunter bis an die Fahrbahn. Ein Bauwerk unter dem
  inneren Prefab (Teilung/Einmündung) bleibt weiterhin überdeckt.
- Kreuzungen: T/X (`ger_r1_x_r1_*_narrow_tmpl`), vierstreifige Varianten, Gabelungen
  (einspurige Einbahnstraßen: `ger_road_1_one_way_joint_short(_mirrored)`, passend zu
  „ger road 1 one way“; `OSM2ETS_FORK_2LANE=1`: die zweispurigen `ger_1lane_road_joint_short_*`
  von bis v246, an denen der KI-Verkehr scheitert).
  Feld- und Fußwege an einer Kreuzung aus mindestens drei Straßen
  werden vom Knoten gelöst und am Fahrbahnrand gekürzt, damit das Prefab gesetzt werden kann; liegt
  das Prefab danach woanders, werden auf das Prefab zulaufende Wege bis an dessen Fahrbahnrand
  verlängert, andere enden 2 m vor einem anderen gelösten Weg (Platz für dessen Straßengelände).
  Straßengelände meidet am Prefab nur die Spurmitten (±3 m), nicht den ganzen Prefab-Rand
  (`OSM2ETS_MINOR_FULL_PREFAB=1` für Feld-/Fußwege, `OSM2ETS_MAJOR_FULL_PREFAB=1` für die übrigen
  Straßen: wie bisher); ein
  kurzer Arm (unter 30 m) zu einem Knoten, an dem nur solche Wege abzweigen, wird mit seiner
  Fortsetzung verbunden (`OSM2ETS_KEEP_MINOR_NODES=1`: wie bisher kein Prefab). Einmündungen von
  Tankstellen-Zufahrten werden zuerst gesetzt; eine Kreuzung daneben schließt direkt an sie an.
  Spitzwinklige Arme werden auf einen Bogen gelegt; zu nahe Kreuzungen werden Prefab an Prefab
  verbunden; Einbahn-Arme über `ChangeOrigin`. Läuft die Straße schräg oder gekrümmt aus dem Prefab,
  schließt sie in einem Bogen ab dem Prefab-Knoten an (Punkte alle 3 m) statt 8 m gerade und dann mit
  Knick (`OSM2ETS_JUNCTION_LEAD=1`: gerader Einlauf mit Bogen dahinter, `OSM2ETS_NO_LEADSMOOTH=1`: ganz
  ohne Bogen). Wird eine Kreuzung von ihrem OSM-Knoten weggerückt – direkt an ein Nachbar-Prefab gesetzt,
  weil die Verbindung kürzer ist als beide Prefabs, oder von einer Brücke weg –, ziehen ihre Arme den
  seitlichen Versatz mit und gleichen ihn weich aus (über das 8-Fache des Versatzes, 30–80 m; reicht die
  Straße nicht, über einen einfachen Knoten ohne Prefab hinaus; offene Enden wandern mit, Brücken und
  Tunnel bleiben liegen; `OSM2ETS_NO_ARMDRAG=1`: aus). Sonst lag der Arm-Knoten bis 15 m neben der
  Straße (Fuhrmannshöhe am Bindlacher Berg: 7 m, zwei T-Prefabs mit 36 m auf 29 m OSM-Abstand).
  Brücken bis 15 m über einen Bach, höchstens 30 m von einer Kreuzung, baut der Writer als Durchlass: Die Straße liegt auf dem
  Boden, der Bach läuft darunter durch, die Kreuzung bleibt an ihrem Platz (`OSM2ETS_NO_CULVERTS=1`: aus).
  Jedes Prefab braucht einen Arm, dessen Straße an ihm endet; sind alle Richtungen schon vergeben, legt der Writer den Ursprung
  der Nachbar-Prefabs auf andere Arme. An Knoten ohne Prefab geht eine Straße in eine Straße über, auch wenn eine Zufahrt oder ein
  Feldweg bis 30° gerader liegt.
- Zu enge Gabelungen: Teilt sich eine Zweirichtungsstraße in zwei Einbahnstraßen, die in OSM noch
  dicht nebeneinander laufen, wandert die Teilung dorthin, wo beide Modelle Platz haben; bis dahin
  läuft die Zweirichtungsstraße weiter – vom tatsächlichen Ende in ihrer Richtung in einem Bogen auf
  die Mittellinie, die letzten 16 m gerade auf das Gabel-Prefab zu (vorher seitlicher Versatz von
  1–2 m am alten Knoten durch die Mittenverschiebung und ein Knick von gut 20° hinter dem Prefab;
  `OSM2ETS_NO_TIGHTSPLIT=1`: aus). Nebenstraßen dicht neben einer Straße höherer Klasse laufen in
  größerem Bogen, bis 5 m zwischen den Modellrändern frei sind; an einem einfachen Knoten zweier Straßen (ohne Prefab, Feldwege zählen nicht) läuft die Verschiebung durch, statt zum Ende hin auszuklingen (`OSM2ETS_NO_PARALLEL=1`: aus).
- Geheimwege: Erreicht eine gesperrte Zufahrt innerhalb von 500 m (`extras.restricted_secret_m`; auch über Wege,
  die sonst nicht in der Karte sind) eine Straße der Karte, wird der ganze Weg bis dorthin übernommen. Alle
  gesperrten Wege sind Geheimstraßen (kein Navi, kein KI-Verkehr); führt einer von der Autobahn in ein Netz, das
  wieder an eine Autobahn anschließt, bekommt er keine Sperrbaken (sonst bleibt die Sperre am Autobahnrand), und das Netz dahinter gilt als erreichbar, und dessen Sackgassen bekommen ihre Sperren an der Kreuzung
  (`OSM2ETS_STUB_BARRIERS=1`: Sperren wie bisher auf den Zufahrten).
- Gesperrte Wege (access=no/private): an jeder Einfahrt vom übrigen Netz (auch an am Fahrbahnrand gekürzten
  Abzweigen und an Stichwegen, die frei am Autobahnrand enden: dort neben der Autobahn, quer zu ihr und
  an der Zufahrt 3 m außerhalb des Rands, 1,5 m neben ihr, Bildseite zur Autobahn, von der Autobahn aus sichtbar) steht 3 m im Weg rechts ein Schild „Durchfahrt verboten“ (Zeichen 250; mangels deutschem Modell
  „no vehicles be“, gleiches Bild; `speed_limits.no_through_traffic` in `mapping.jsonc`, leer = aus).
- Gesperrte Zufahrten enden 2 cm über der Autobahnfahrbahn; an Rampen (ger2/ger13/ger16–18, Spurbreiten aus den
  Vorlagenmodellen) reichen sie nur bis an die Randlinie der Fahrspuren (beide Ecken des Endes außerhalb; Spuren je Seite der
  ETS2-Linie, z. B. ger2 4,65 m links / 0,25 m rechts), an
  Autobahnen wie bisher in den Seitenstreifen. Alle ihre Punkte auf der Fahrbahn liegen höchstens 2 cm darüber
  (Höhe linear auf dem nächsten Abschnitt der Autobahn).
- Gesperrte Zufahrt, deren abgeschnittenes Ende knapp jenseits einer Autobahnfahrbahn liegt (Weg quert sie): bis
  hinter die Querung gekürzt (Suche bis 12 m vom Ende), statt quer über der Fahrbahn zu liegen.
- Kreuzung ohne Prefab (Stichweg zu kurz für einen Arm): der Abzweig wird nicht frei gekürzt, sondern bis
  0,5 m in den Modellrand der anderen Straße geführt und auf deren Höhe gebracht; dazwischen am Anschluss eben, zur Autobahn hin steiler (Böschung, befahrbar);
  das Straßengelände der anderen Straße entfällt am Knoten auf der Seite des Abzweigs (es lag sonst als Wand darüber).
  Läuft der Anschluss eines Geheimwegs an das Kartennetz über Sichtstraßen (nicht auf der Karte), wird der kürzeste
  solche Anschluss (bis 600 m) ebenfalls Geheimstraße.
  Führt der Abzweig zur Autobahn (anderes Ende an ihren Rand geführt) und liegt die Straße am Knoten 0,2–3 m
  höher als die Autobahn, wird sie dort auf Autobahnhöhe gesenkt (über 60 m auslaufend): das 30-m-Höhenmodell
  verschmiert Hügel/Böschungen zwischen den Fahrbahnen und hebt die Straße sonst an.
  Der Abzweig endet 1 cm unter der Oberfläche der anderen Fahrbahn und gilt für die Kartenanzeige als mit ihr verbunden.
- Ampeln: Hat OSM am Kreuzungsknoten oder an der Haltlinie davor (bis 12 m außerhalb des Prefabs)
  `highway=traffic_signals`, bekommt das Kreuzungs-Prefab das Ampelprofil, das seine Ampelplätze in der
  `.ppd` nennen (z. B. Einmündung mit Abbiegespur `cr_t1x1t`; sonst `cr_1x1`; `OSM2ETS_SIGNAL_PROFILE` überschreibt, `OSM2ETS_NO_SIGNALS=1`: aus),
  und das Prefab-Flag „Ampeln“ (kDOP-Bit 19). Ohne dieses Flag stellt das Spiel trotz Profil keine Ampeln
  auf; der Editor setzt es, wenn man dort ein Profil wählt (TruckLib 0.5.1 kennt es nicht, ab 0.5.3 heißt
  es `Prefab.Semaphores`; `OSM2ETS_SIGNAL_NO_FLAG=1`: ohne Flag, nur zum Vergleich).
  Trägt der Knoten auch `crossing=*`, ist es eine Fußgängerampel: Eine allein regelt die Einmündung daneben nicht, erst zwei an
  derselben Kreuzung (`pedestrian_signals` im Zwischenformat). Eine Ampel am Überweg selbst setzt der Writer nicht.
  Prefabs ohne Ampelplätze in der `.ppd` (z. B. Kreuzung mit Abbiegespuren auf beiden Straßen)
  werden gemeldet.
- Land: Alle Knoten von Straßen und Prefabs tragen das Land des Profils (Vorder- und Rückseite), Knoten
  von Gelände, Gebäuden und Service-Items nicht (so speichert es auch der Editor); in jedem
  zusammenhängenden Netz ist einer davon als Ländergrenze markiert (`OSM2ETS_COUNTRY_BORDERS_ONLY=1`:
  nur die Grenzknoten) (Profil `de`: Deutschland, `country_id` 5 aus `def/country/germany.sui` des
  Spiels; `OSM2ETS_COUNTRY_ID=<id>` überschreibt, `0`: kein Land). Ohne
  Land fehlen länderabhängige Modelle, z. B. das Ampelmodell `city_str` (nur als
  `city_str.germany` usw. vorhanden).
- Sperrbaken („dead end“) an der Kreuzung, an der eine Straße ins Nichts abzweigt: offene Enden
  (in OSM geht es auf Wegen außerhalb der Stufe weiter) und Netze, die – auch über Sichtstücke und
  weitere Kreuzungen – weder eine (nicht am Kartenende gesperrte) Autobahn noch eine Tankstelle erreichen. Liegt eine Kreuzung ganz
  in so einem Netz, steht die Sperre vor ihr statt an ihren Armen (`OSM2ETS_DEAD_END_NO_NETWORK=1`:
  nur offene Enden; `OSM2ETS_NO_DEAD_ENDS=1`: keine Sperren). Fuß-, Rad- und Reitwege zählen dabei
  nicht als Ausweg. Eine Firmen-Einmündung mitten in einer Straße ist nur für die Seite davor ein
  Ziel: Führt die Straße dahinter ins Nichts, steht die Sperre direkt hinter der Einmündung. Straßen mit
  der Zufahrt eines Lkw-Parkplatzes oder Firmenhofs sind Ziele.
- Kartenende an Autobahnen und Schnellstraßen: Eine Fahrbahn, die aus der Karte hinausführt, ist schon dort gesperrt,
  wo man zuletzt noch anders weiterkommt – wie in der SCS-Karte, nicht erst am Rand, wo man nicht mehr wenden kann.
  „Weiter“ heißt: in Fahrtrichtung (Einbahnstraßen, Navigationskurven der Prefabs) zum größten Teil der Karte, in dem man
  über eine Autobahn im Kreis fahren kann, oder zu einer Firma oder Garage. Gesetzt werden die Baupläne des Spiels:
  - an der Gabelung die Richtungssperre `scheme30` („direction blocker“) von der Trenninsel schräg nach vorn zum äußeren Rand
    der gesperrten Fahrbahn
  - an Auffahrten zur gesperrten Fahrbahn `scheme18` („dead end“) quer über den Anfang
  - dazwischen unsichtbare Wände `scheme29` neben der Rampe bis zur nächsten Sperre und im Mittelstreifen

  Alles dahinter, auch Rastplätze, und die Fahrbahnen, die vom Kartenrand kommen (dort steht keine Sperre), stehen nicht auf der Karte; der KI-Verkehr fährt dort weiter, die Sperren halten nur den Spieler
  auf. Neben der Fahrbahn bleibt das Gelände befahrbar (`boundary: false`). Endet eine Ausfahrt in OSM ohne Anschluss (z. B. wegen
  einer Baustelle), zählt sie nicht als Ausweg. Reicht die OSM-Datei bis zur nächsten Anschlussstelle, stehen die Sperren beim nächsten
  Lauf von selbst dort. Das Protokoll nennt jede Sperre („Kartenende: …“); ohne Runde über eine Autobahn (z. B. nur eine
  Anschlussstelle in der Karte) bleibt alles offen. `OSM2ETS_NO_MAP_ENDS=1`: keine dieser Sperren.
- Begleitdatei `<name>.osm2ets.json`: alle Sperren mit uid, Bauplan (`scheme`), Straße und OSM-Knoten, damit eine spätere Stufe sie
  beim Weiterbauen entfernen kann.
- Einmündung mit Linksabbiegespur (OSM `lanes:forward`/`lanes:backward` 2/1 an einem Arm,
  Nebenstraße links): `ger r1 turn x r1 t tmpl`. Der gegenüberliegende Arm bekommt die Straße mit
  Sperrfläche `ger26` ("ger road 1 plus 1 tmpl") und nach 20 m den 60-m-Übergang
  `ger fork road 1 x 1 plus 1 tmpl` zurück zur normalen Landstraße. Ein freier Rechtsabbieger,
  dessen Ende in diesem Bereich läge, entfällt (kein Prefab dafür; die Einmündung übernimmt das
  Abbiegen).
- `lanes=3` ohne `lanes:forward/backward`: Welche Richtung zwei Spuren hat, folgt aus der geradeaus anschließenden 2+1-Straße oder den
  zwei Richtungsfahrbahnen (`LaneSplit.cs`); ohne solchen Nachbarn wird es eine Landstraße 1+1.
- Übergänge 2+1 ↔ 1+1 (`ger fork road 1 x 2 plus 1 tmpl`, `ger fork road 1 x 1 plus 2 tmpl`) und der
  Übergang mit Sperrfläche sind gerade 60-m-Prefabs; sie werden nach dem Gefälle der Straße zwischen
  ihren Enden geneigt (bis 10 %; `OSM2ETS_NO_TRANSPITCH=1` setzt sie eben).
- Wechsel 2+1 ↔ 1+1 ohne Übergang (kein gerader Durchgang, Brückenende dicht dahinter oder zusammen
  weniger als 63 m bis zu den Prefabs an den Nachbarknoten): Nur die Straßenvorlage wechselt. Ist die
  Landstraße dort kürzer als 50 m, läuft ihre Linie gerade durch – die Spur der Gegenrichtung bleibt in
  der Flucht, die zusätzliche Spur kommt außen hinzu. Ein 2+1-Stück unter 100 m läuft dann gleichmäßig
  zwischen den Lagen an seinen Enden, statt auf seine eigene Mitte versetzt zu werden (das ergab einen
  S-Bogen auf wenigen Metern). In den durchsuchten Spieldateien (ETS2 1.61) gibt es keinen deutschen
  Übergang 1+1 ↔ 2+1 unter 60 m. `OSM2ETS_NO_PLAIN21=1` schaltet das ab. Liegt ein solcher Wechsel
  zwischen zwei Prefabs, die zusammen höchstens 70 m auseinander sind, wird die Verbindung als ein glatter
  Bogen zwischen den Prefab-Knoten gelegt (kein Knick am Prefab; `OSM2ETS_NO_PLAINSMOOTH=1` schaltet das ab).
  Test `OSM2ETS_UN_T=1`: Liegt der Wechsel kurz hinter einer Einmündung, beginnt die 2+1-Straße schon
  dort; die Einmündung ist dann die Universal-Einmündung „un cross 1-1 / 2-1 t 1-1“ in der Variante
  ohne Markierung (kein Vorlagenwechsel auf der Straße).
- Kurze Abbiegespur vor einer Kreuzung (2+1-Stück unter 90 m, davor mindestens 50 m fast gerade Landstraße): Die Spur öffnet
  sich in einem 50-m-Universal-Prefab („un fork 1-1 trans 1-2 / alt“ `un_14032`, in Gegenrichtung `un_14033`), das ganz auf
  der Landstraße liegt – der mittige 60-m-Übergang nähme der Abbiegespur die Hälfte. Ein Feld- oder Fußweg am selben
  Knoten wird dafür gelöst und endet am Fahrbahnrand. Das 2+1-Stück bis zur Kreuzung läuft als ein Bogen.
  `OSM2ETS_NO_SIDE50=1` schaltet das ab.
- Einmündung in eine durchgehende 2+1-Straße: Universal-Einmündung „un cross 1-2 t 1-1“ (`un_14079`, gespiegelt
  `un_1407n`; aus: `OSM2ETS_NO_T21=1`). Zwei Einmündungen dicht hintereinander, zwischen denen die mittlere Spur die Richtung
  wechselt (Linksabbiegespuren Rücken an Rücken): eine Kette aus Einmündung mit Linksabbiegespur (`un_14024`),
  Richtungswechsel (`un_1402w`, 50 m, nach dem Gefälle geneigt) und `un_14079`. Fehlt dafür Platz, rückt die zweite Einmündung auf
  der Straße weiter, höchstens 15 m (`OSM2ETS_BACK2BACK=short`: sie bleibt am Ort, als 15-m-Teil ohne ausgerundete
  Ecken; `OSM2ETS_BACK2BACK=0`: keine Kette).
- Gehwege nach OSM `sidewalk=left/right/both` (auch `sidewalk:left/right/both=yes`): deutscher
  3-m-Gehweg `ger_sw_3m_a` als Straßenrand auf der angegebenen Seite (nicht an Autobahn/Kraftfahrstraße;
  `separate`/`no`: kein Gehweg). Hat Vorrang vor `shoulder`.
- Führt ein Schotterweg an einer Einmündung geradeaus weiter und geht seitlich eine befestigte Straße ab, kommt
  `mod_ger_47` (Seitenarm `ger4`: `mod_ger_45`) mit dem Übergang `2y01o` zum Schotterweg.
  Ist auch die durchgehende Straße schmal, kommt `mod_ger_42` mit `ch_4202a`. Feldwegstücke ohne `surface` bis
  60 m, die in eine Straße übergehen und am anderen Ende auf eine befestigte treffen, zählen als Teil der Straße.
  Kreuzen sich zwei befestigte Wege geradeaus und zwei Feld-, Service- oder schmal gebaute Wege seitlich, davon mindestens einer Schotter,
  kommt die kleine Kreuzung `mod_ger_46` (alle schmal: `ger_14006`) mit dem Übergang `ch_4202a` zum Schotter; durchgehend ist das befestigte Paar.
  Treffen drei Schotterwege auf einen asphaltierten Feld- oder Service-Weg, kommt an schmalen Wegen (`ger4`) `ger_14006`, sonst
  `mod_ger_46`, dessen breiter Arm ohne Breitensprung an den Feldweg (`ger3`) passt; dazu drei Übergänge zum Schotter.
- Landstraße mit Schotterweg und befestigtem Weg gegenüber: `mod_ger_46` (schmale Seitenarme), wenn dieser schmal ist (`ger4`); ein
  breiter asphaltierter Feldweg (`ger3`, 10 m Modellbreite) bekommt `mod_ger_44`, dessen Seitenarme ebenso breit sind.
- An Feld- und Service-Wegen haben der Übergang `ch_4203b` und die Kreuzung `ger_14006` die Variante `no_lines` (ohne
  Fahrbahnmarkierung). Die anderen kleinen Kreuzungen gibt es nur als `clean`; dort sind die Markierungen Zusatzteile. Einmündungen mit
  Abbiegespur (`un_14022`, `un_14023`, `un_14079`) bekommen die Variante `default` mit den Teilen für Vorfahrt, Parken und Haltlinien.
- Trifft eine Straße mit Gehweg am Fahrbahnrand (`sidewalk=both|left|right`) auf ein Kreuzungs-Prefab, wird die Ecke auf dieser Seite der 3-m-Gehweg
  `sw_a`, wenn das Prefab ihn hat, an der Einmündung auch die gerade Seite gegenüber (aus: `OSM2ETS_NO_SW_CORNERS=1`). Die Liste `cornerK[]` der
  Prefab-Definition ist die Ecke zwischen den Knoten K−1 und K (`Junctions.CornerNodes`).
- Wechselt eine Straße ohne Kreuzung zwischen Asphalt und Schotter, sitzt dort ein Übergang: `2y01o` (10 m) an `ger1`/`ger3`,
  `ch_4202a` (5 m) an `ger4`. Er liegt in Richtung der Straße, hinter einem Knick gleicht der Schotterweg allein aus. Ohne
  Übergang bleibt der Wechsel unter 20 m vor einer Brücke und wo der Schotterbogen in eine Nachbarstraße liefe
  (`OSM2ETS_NO_SURFACE_TRANS=1` schaltet ab).
- Trifft eine befestigte Straße auf zwei Schotterwege, wird ihr Ende auf den letzten 17–20 m zu Schotter: Am Knoten sitzt die Gabelung, davor der
  Übergang. Passen die Winkel nicht zur Gabelung, bleibt der Übergang (aus: `OSM2ETS_NO_GRAVEL_ENDS=1`). Ist die Straße dafür zu kurz (unter
  36–42 m), kommt eine kleine befestigte Einmündung mit Übergängen an beiden Schotterwegen: `mod_ger_42` an schmalen Wegen (`ger4`), sonst
  `mod_ger_45`, mit der Straße als Seitenarm `mod_ger_47` (aus: `OSM2ETS_NO_PAVED_T=1`).
- Schotterwege, deren Abzweig an seiner OSM-Stelle kein Prefab bekommt, rücken bis 60 m weiter: Der Weg führt dort quer hinaus und in Bögen mit
  9 m Radius auf seine Linie zurück. Das gilt für Wege, die unter 15° abzweigen und neben der Landstraße herlaufen, und für Wege an einem
  asphaltierten Feldweg oder Service-Weg, wenn die nächste Kreuzung unter 16 m entfernt ist oder sie zu flach abzweigen. Zweigen zwei
  Schotterwege auf derselben Seite ab, hängt der flachere mit einer Gabelung am steileren (aus: `OSM2ETS_NO_BRANCH_MOVE=1`). Ebenso rückt eine
  Gabelung weiter, deren zwei Wege unter 40° auseinandergehen: von drei Schotterwegen und von drei schmalen befestigten Straßen (dort in Bögen mit 12 m,
  notfalls 9 m Radius), und ein Feldweg, der als vierter Weg einer Einmündung so flach neben einem ihrer Arme liegt.
- Treffen sich vier Schotterwege, sitzt dort die Schotterkreuzung `ch_2y01k`.
- An versetzten und kleinen Einmündungen werden befestigte Arme, die dicht hinter dem Prefab enger als 16 m Radius biegen, auf bis zu 45 m in
  einem weiteren Bogen geführt, höchstens 4 m neben ihrer Linie. An einem Knick der Straße rückt ein Feldweg so weit, dass der Bogen
  Platz hat und das Stück bis zur nächsten Kreuzung höchstens 13 % steil wird (aus: `OSM2ETS_NO_EASE=1`).
- Hinter dem Anschlussbogen einer Kreuzung liegt eine Zufahrt wieder auf ihrer Linie. Auf langen Geraden ohne OSM-Punkte reichte der Bogen bis zum
  nächsten Punkt und lag bis 15 m daneben; dort endet er jetzt so früh, wie es sein Radius zulässt: 12 m auf Zufahrten, die man nur sieht, 20 m auf
  befahrbaren; breitere Straßen behalten den weiten Bogen (aus: `OSM2ETS_NO_KEEPLINE=1`).
- Zwei Zufahrten nebeneinander, deren Linien in OSM nur rund 4 m auseinanderliegen: Die kürzere, die man nur sieht, rückt ab, bis 0,8 m Grün zwischen den
  Fahrbahnen liegen, höchstens 3 m; neben ihren festen Enden die andere (`LaneGaps.cs`; aus: `OSM2ETS_NO_LANEGAPS=1`).
- Liefe der weite Anschlussbogen eines schrägen Kreuzungsarms durch Häuser, an denen die Straße in OSM vorbeiführt, kommt ein engerer
  Bogen (Radius ab 9 m), der näher an ihrer Linie bleibt (aus: `OSM2ETS_NO_AVOID_HOUSES=1`).
- Straßen, die neben einer Autobahn oder Rampe zur Seite rücken, behalten ihre Enden an Prefabs; die Verschiebung läuft dort auf 25 m aus
  (`OSM2ETS_PUSH_PREFABENDS=0`: wie früher). Bleibt am Prefab ein S-Knick ab 14°, wird er ein Bogen bis 45 m Länge (aus: `OSM2ETS_NO_ENDCURVES=1`).
  Knickt eine Straße zwischen zwei nahen Prefabs (bis 70 m) über 60° ab, liegt dort ein Bogen von Prefab zu Prefab (aus: `OSM2ETS_NO_PLAINSMOOTH=1`).
- Feld- und Fußwege neben einer Straße halten 2,5 m Grün zu ihr. Reicht der Platz bis zur nächsten Straße oder Zufahrt dafür nicht, laufen sie in der Mitte
  dazwischen, solange mindestens 0,3 m Luft bleiben. Vor einem Parkplatz, neben dem der Weg in OSM läuft, wird der Streifen schmaler, statt dass der Weg über
  die Stellplätze führt. Auf die andere Seite einer Straße wechseln sie nur, wenn mindestens ein Viertel der Strecke daneben zu eng ist (nicht wegen einer
  einzelnen Engstelle) und dort deutlich weniger vom Weg unter einer Fahrbahn verschwindet; neben einem Kreuzungs-Prefab bleiben sie an allen Spuren auf
  derselben Seite, wenn das besser ist, als jeder einzeln auszuweichen (`MinorPush.cs`).
- Fuß- und Radwege liegen unter der Straße, nie darauf: Wo einer mitten auf ihr endet oder sie quert, ist er zwischen den Rändern unterbrochen;
  seine Enden reichen 0,5 m weit und 12 cm tiefer unter den Fahrbahnrand. Endet die Straße selbst an einem Weg, der weiterläuft, biegt sie auf den
  letzten Metern rechtwinklig ein und reicht nur unter dessen Rand, der Weg läuft unverändert durch (aus: `OSM2ETS_NO_FOOT_TEES=1`; Stichwege unter 30 m bleiben,
  dort ist der Weg abgesenkt). Das Unterbrechen gilt auch für eigene Gehwege an Einmündungen ohne Prefab (aus: `OSM2ETS_FOOT_EDGE=0`).
- Quert ein Fuß- oder Radweg eine Nebenstraße weniger als 40 m vor ihrer Einmündung, bleibt sie dort ein Stück: Sonst wäre der Arm zu kurz für
  das Kreuzungs-Prefab. Über die Fläche einer Kreuzung läuft ein Weg darunter hindurch (12 cm tiefer), auch ein Gehweg, der einen Arm quert.
  Läuft er neben der Straße her, hält er auch neben der Kreuzung Abstand von den Fahrspuren; ein Gehweg rückt nur an den Fahrbahnrand, höchstens 5 m.
  Hört ein Weg bis 8 m vor einer Fahrbahn auf (die Straße der Karte liegt neben ihrer Linie, oder er ist ihr ausgewichen), läuft er bis unter ihren
  Rand weiter.
- Fuß- und Radwege, die in der Karte durch ein Haus liefen, führen in einem Stück auf der kürzeren Seite darum herum (1,3 m neben der Wand). Biegt ein solcher Weg auf einem Parkplatz um eine Ecke zur Fahrgasse, bleibt die Ecke eckig, damit die Stellplätze bis an ihn heranreichen.
- Endet eine Straße frei neben einer Fahrbahn, die 0,5 bis 4,5 m höher oder tiefer liegt, hört sie so weit davor auf, dass eine Böschung
  1 : 1,5 dazwischen passt, höchstens 40 m (aus: `OSM2ETS_NO_STEP_ENDS=1`).
- Liegen zwei Kreuzungen höchstens 36 m auseinander und ist die Verbindung eine Wohn- oder Nebenstraße, die nur Sichtstück ist, werden die Straßen dieser Art
  dort schmal gebaut (`ger4`), jede bis zu ihrer nächsten Kreuzung: Für zwei breite Kreuzungen reichte der Platz nicht.
- Zwei Kreuzungen mit weniger als 9 m Abstand und zusammen höchstens vier Armen werden eine (aus: `OSM2ETS_NO_COLLAPSE=1`).
- Ein Dreieck aus befahrbaren Straßen um eine Insel, von dem eine Seite kürzer als 24 m ist, hat keinen Platz für drei Prefabs: Es wird eine Einmündung in
  der Mitte der Seite, die am geradesten durchläuft (`Triangles.cs`; aus: `OSM2ETS_NO_TRIANGLES=1`).
- Wege, die man nur sieht, weichen befahrbaren Kreuzungen: Bekommt eine Kreuzung aus drei befahrbaren Straßen kein Prefab und hängt so ein Weg an ihr oder mündet
  höchstens 30 m daneben, endet er am Fahrbahnrand, die Straße läuft durch, und die Planung beginnt von vorn (höchstens dreimal). Dasselbe, wenn das
  Prefab für so einen Weg einem Gebäude ab 200 m² den Platz nimmt (aus: `OSM2ETS_NO_YIELD=1`). Führt eine solche Straße durch ein Gebäude, endet sie vor
  seinen Wänden.
- Ein freier Rechtsabbieger, der spitz in eine Kreuzung mit drei anderen Straßen läuft, endet am Fahrbahnrand. Ein befahrbarer nur, wenn man auf den anderen
  Straßen nach höchstens 300 m an seinen Anfang kommt; dann übernimmt die Kreuzung das Abbiegen, und man sieht ihn nur noch. An einer
  2+1-Straße gilt das auch ohne weitere Straße (dafür gibt es kein Prefab); ein an beiden Enden gelöster entfällt. Münden neben einem auf dem Stück, das seine
  Einmündung braucht (40 m), Grundstückszufahrten, die man nur sieht, enden stattdessen sie am Fahrbahnrand, und er behält sein Prefab.
  Führt so eine kurze Zufahrt zu einem Hofweg, der neben der Straße weiterläuft, rückt sie hinter das Prefab (höchstens 40 m) und bekommt dort auf beiden Seiten
  eine Einmündung, wenn kein Haus im Weg steht. Kommt man auch über die Kreuzung an das Ende des Abbiegers (höchstens 300 m), entfällt stattdessen er: Die
  Zufahrten bekommen ihre Einmündungen, und die Straße hat von der letzten bis zur Kreuzung zwei Spuren, die rechte zum Abbiegen (`un_14025`, 50 bis 150 m,
  Einmündung rechts mit drei Armen). Dieses Prefab hat keine Ampelplätze.
- Zwei Zufahrten weniger als 10 m nebeneinander auf derselben Seite einer Straße rücken auseinander, bis ihre Einmündungen direkt
  aneinander passen (15,2 m, jede höchstens 5,5 m; aus: `OSM2ETS_NO_DRIVESPREAD=1`). Kommt gleich hinter einer die nächste Kreuzung, rückt sie weniger;
  läge diese Kreuzung danach mehr als 4 m neben ihrer Stelle, läuft die Zufahrt dort durch, und der dritte Weg endet an ihrem Rand. Fehlt der Platz
  oder liegen sie unter 6,5 m auseinander, behält eine die Einmündung, die kürzere endet davor.
  Die Ecke einer Straße mit drei oder mehr Spuren dicht neben einem querenden Weg wird als eine Straße gerundet.
- Ein Service-Weg, der von einer Straße abgeht, weniger als 13 m neben ihr herläuft und wieder in sie mündet, rückt auf 15 bis 18 m hinaus. So mündet
  er an beiden Enden quer und bekommt eine Kreuzung; Häuser und andere Straßen begrenzen den Abstand.
- Das offene Ende eines Sichtstücks, das längs auf einer anderen Fahrbahn liegt, wird zurückgenommen, bis sich beide nicht mehr überdecken, höchstens 70 m.
- Laufen an einem Knoten drei Einbahnstraßen zusammen (Ein- und Ausfahrten großer Kreisverkehre, Bypässe, Rampen einer Bundesstraße), wählt der Writer nach
  Spurzahl und Winkel ein Gabel-Prefab; der Ring bleibt rund, Nachbarstraßen weichen ihm aus (aus: `OSM2ETS_NO_ONEWAY_FORKS=1`). Der Kreisverkehr kommt
  als `roundabout` je Lauf aus der Pipeline.
- Ein Kreisverkehr mit 7–13 m Radius und genau drei Straßen wird das Prefab `un_14099` (aus: `OSM2ETS_NO_SMALL_ROUNDS=1`). Weitere Wege laufen bis unter seinen Rand. Nach einem kurzen dritten
  Arm dreht es sich bis 8°, damit dort der Übergang zu einer schmalen Straße passt: `un_1403j` und `un_1403k` hintereinander (30 m, Asphalt wie alle Universal-Prefabs `asp_rough_05`, gleich breit wie Arm und Straße), wofür eine Einmündung
  gleich dahinter bis 7 m abrückt; ohne Platz `ch_4203b` (20 m).
- Zwei Fahrbahnen einer klassifizierten Straße, höchstens 9,5 m auseinander und mit Kreuzungen dazwischen, werden eine vierspurige Straße (`ger29`) mit
  Teilung `ch_4201a`, Übergang `2i03b` und Einmündungen `un_1409t` (aus: `OSM2ETS_NO_TWINMERGE=1`).
- Zwei Kreuzungen dicht hintereinander: Die mit der wichtigeren Straße steht zuerst, die andere dreht und schiebt sich, bis der Bogen dazwischen weit
  genug ist (aus: `OSM2ETS_NO_PAIRFIT=1`). Hinter Kreuzungen gibt die Straße auf bis zu 70 m wie ein Band nach, damit kein enger S-Bogen entsteht;
  Häusern und Nachbarstraßen kommt sie dabei nicht näher (aus: `OSM2ETS_NO_RELAX=1`).
- Zwei schmale Zufahrten auf derselben Seite eines Knotens werden eine, oder die zweite zweigt dahinter ab, oder sie endet daneben am Fahrbahnrand.
  Abgeschnittene Straßenreste unter 15 m werden auf 18 m verlängert, wenn Platz ist. Spitz einlaufende freie Rechtsabbieger enden am Fahrbahnrand
  (alles aus: `OSM2ETS_NO_SAMESIDE=1`).
- Stoßen zwei Straßen an einer Ecke aneinander, werden sie eine (aus: `OSM2ETS_NO_CORNERJOIN=1`). Fuß- und Feldwege werden auch von Kreuzungen gelöst,
  deren Straßen nur in Sichtweite liegen (aus: `OSM2ETS_NO_VISIBLEDETACH=1`).
- Haben beide Richtungen der durchgehenden Straße vor der Kreuzung eine Abbiegespur, die Seitenstraßen aber nicht, kommt `14bv0`.
- Gabelt sich eine schmale, befestigte Zufahrt weniger als 9 m neben ihrem Weg in zwei Äste nach links und rechts (Runde um einen Teich), münden
  beide Äste einzeln, je 10 m neben der alten Einmündung. Zusammengefasst lägen zwei der vier Arme auf derselben Seite, dafür gibt es
  kein Prefab (aus: `OSM2ETS_NO_FORK_SPREAD=1`).
- Stücke über 12 % Steigung (Feld- und Fußwege 16 %) verteilen ihre Höhe auf bis zu 250 m Strecke davor: höchstens 10 % (15 %), zwischen festen
  Enden so flach, wie es geht. Prefabs bleiben auf ihrer Höhe, Brücken sinken nicht (aus: `OSM2ETS_NO_GRADES=1`).
- Einmündungen dreier schmaler Straßen (`ger4`) richten sich nach den ersten 10 m ihrer Arme, wenn dort ein anderes Paar gegenüberliegt als
  über 40 m (aus: `OSM2ETS_NO_SMALL_AWAY=1`). Eine Grundstückszufahrt zweigt dabei von der Straße ab, auch wenn sie dicht neben einer Ecke geradeaus
  weiterführt.
- Scharfe Ecken zwischen langen Geraden (ein Service-Weg um ein Gebäude) werden enge Bögen mit 10 m, auf befahrbaren Straßen 14 m Radius. Das Spiel legt
  eine Kurve durch die Punkte; ohne Punkte neben der Ecke schwang die Straße bis zu 13 m neben ihre Linie, mitunter in ein Haus (aus:
  `OSM2ETS_NO_CORNERS=1`).
- Zusatzteile (Additional Parts wie `_midlines`, `_giveroad`, `_parking`) entfallen an Kreuzungen, an denen nur Feld- und
  Service-Wege (mindestens ein Feldweg) zusammentreffen, außer OSM hat dort einen Übergang mit `crossing:markings`
  (nicht `no`).
- Treffen sich drei Schotterwege, sitzt dort die Gabelung `dlc_blke_173` („blke road dirt t junction“, Look 2_balt). Zweigt ein
  Schotterweg seitlich von einem Service-Weg oder asphaltierten Feldweg ab (ab 20° zur Straße, ab 35 m lang), kommt an
  schmalen Straßen (`ger4`) `mod_ger_42` mit dem Übergang `ch_4202a`, sonst `at_2i02y`. Liegen beide Stellen so dicht
  beieinander, dass kein Straßenstück dazwischen passt, hängen die Prefabs direkt aneinander; die Gabelung rückt dafür höchstens
  8 m. Die Wege biegen dahinter eng (Radius möglichst ab 8 m) auf ihre OSM-Linie ein. Läge eine Gabelung dabei mit mehr als
  55 m² zusätzlich in einem Gewässer, entfällt sie. Zweigt der dritte Weg flacher als 45° ab, rückt die Gabelung ihm bis 45 m
  entgegen, bis ihr Seitenarm quer auf ihn trifft (aus: `OSM2ETS_NO_FORK_MOVE=1`); einem Asphaltweg, der gleich hinter der Gabelung in Schotter
  übergeht, kommt sie bis 80° entgegen, nur bis das Ende des Seitenarms auf ihm liegt; von vier Schotterwegen zweigt der, der so
  flach neben einem anderen abgeht, erst hinter der Einmündung ab. Straßen, die an ihrem Anfangsknoten wieder
  enden, werden dafür in der Mitte geteilt. An jedem Asphalt-Arm, hinter dem gleich Schotter beginnt, sitzt ein Übergang (`2y01o` bzw. `ch_4202a`), auch wo der
  Weg an einer Hauswand entlangführt (das Haus rückt dann ein Stück zur Seite). Mündet ein
  breiter asphaltierter Feldweg (`ger3`) seitlich ein, kommt `mod_ger_47` statt `mod_ger_67`. Aus: `OSM2ETS_NO_GRAVEL_T=1`.
- Feldwege (`highway=track`, zweirichtungs, ab 35 m, vor einer Schotter-Gabelung ab 15 m) an einer durchgehenden Landstraße (zwei gegenüberliegende
  gewöhnliche Arme, je ab 15 m, Abzweig steiler als 40°): wie in der SCS-Karte (Deutschland) das T-Prefab
  `at_2i02y` „at r1 x r1 t minim field tmpl“ (Variante blke_2, Look ger_1; Knoten 0 = Feldweg). Alternativen:
  `OSM2ETS_FIELD_T=fr` – `fr_r1_x_ger_r1_minim_dirt_t` (`fr_42037`, nur französische Looks);
  `OSM2ETS_FIELD_T=trans` – T-Einmündung (`mod_ger_67`, Arme ab 20 m) mit dem Übergang breiter Schotterweg →
  Landstraße (`ger_2i03k`, `ger_road_dirt_x_r1_end`, 10 m, Variante blke_1), mit zusätzlich `OSM2ETS_FIELD_NARROW=1`
  der schmale `ger_r1_dirt_x_r1_end` (`2y01o`, Variante gravel).
  Kreuzt ein Feldweg die Landstraße (je ein Feldweg auf beiden Seiten), entstehen wie in der SCS-Karte zwei
  T-Prefabs direkt hintereinander: der Arm mit mehr freier Strecke (ohne Brücke/Tunnel/Einbahn) wird 20 m nach dem Knoten geteilt, der
  Feldweg in seine Richtung setzt dort quer an. Liegt auf dem anderen Arm eine Brücke o. Ä. näher als 30 m, rücken
  beide T-Prefabs davon weg (mindestens 14 m Straße bis zur Brücke wie an anderen Kreuzungen, Verschiebung mindestens 15 m), beide Feldwege setzen an den neuen Knoten an.
- Neben Anschluss-Prefabs endet das Gelände anderer Straßen am Rand des Seitenstreifens (bis 6,5 m neben der Spurmitte) und läuft als Böschung
  dorthin hinunter, wenn das Prefab 3 bis 6 m tiefer liegt (aus: `OSM2ETS_NO_KITSHOULDER=1`).
- Lkw-Parkplätze (`amenity=parking` als Fläche; nicht `access=private|no|permit|customers`, nicht Tief-/Parkhaus/Dach,
  nicht `hgv=no`): mindestens 25 m lang und 15 m breit (Haupt-/Querrichtung) und 375 m² groß und mit einer Straße der Karte
  (keine Autobahn) innen oder höchstens 15 m vom Rand ein Auslöser `hud_parking` („Parking - Large vehicles“,
  1 m nach innen versetzt): Parkplatz-Symbol/Rastmöglichkeit. Die Pipeline bindet solche Plätze bis `industry.parking_max_m` (500 m Weg) von der Strecke über den
  kürzesten Weg aus öffentlichen Straßen an; weiter entfernte bleiben weg (das Protokoll nennt sie).
  Netze mit einem solchen Parkplatz gelten für die Sperrbaken als Ziel (wie eine Tankstelle): keine Sperre
  vor ihnen, dafür an ihren offenen Enden (Ziel sind nur Netzstraßen, keine Sichtstraßen am Platz). Abzweige von
  einer durchgehenden Straße und frei gekürzte Abzweige (nächste Straße bis 8 m) werden wie Arme an Knoten geprüft.
  Läuft ein solcher Abzweig am Parkplatz entlang, steht die Sperre erst dort, wo er ihn verlässt (2 m dahinter).
  Das Rastplatz-Symbol kommt vom Auslöser; die frühere Kartenüberlagerung „Parking“ meldet ETS2 1.62 als veraltet
  („use appropriate parking trigger instead“), sie entfällt.
  Die Fläche bekommt das Geländematerial Schotter („generic gravel 01 01“), damit der Platz sichtbar ist (nicht auf Rastplätzen, siehe unten, und nicht,
  wo ein Pkw-Parkplatz seinen Untergrund nach `surface` hat).
- Tankstellen (`amenity=fuel`): Die Wege auf dem Gelände werden durch ein Tankstellen-Prefab ersetzt
  (getankt wird nur an Tankpunkten in Prefabs). `gas_small_road_01_ger`, wo eine gerade Landstraße 1+1
  (mindestens 188 m ohne Abzweig) vorbeiführt; sonst `gas_universal_03_balt` (Kategorie dlc_balt) mit
  20 m Zufahrt, die vor dem Gelände dort einmündet, wo das T-Prefab Platz hat (20 m bis zu einem
  Straßenende, 26 m bis zu einem Wechsel 2+1, 45 m bis zur nächsten Kreuzung); sonst bleibt alles wie in OSM.
  `OSM2ETS_NO_FUEL=1` bzw. `OSM2ETS_NO_FUEL_BALT=1` schalten das ab.
- Knotenrollen und Richtungen kommen aus den `.ppd`-Dateien, Varianten/Looks aus den `.pmd`.

### Rastplätze

Rastplätze und Raststätten an Autobahnen (seit v464) entstehen aus denselben Teilen, mit denen SCS deutsche Raststätten baut
(Maße aus `.ppd`/`.pmg` und der Originalkarte):

- **Fahrgassen** (aus: `OSM2ETS_NO_REST=1`): Zusammenhängende einspurige Einbahn-Service-Wege, in die eine Rampe mündet und aus
  denen eine hinausführt, werden „ger gas road 1“ (`ger10`, Regel „Rastplatz-Fahrgasse“ in `mapping.jsonc`). Gabeln sind
  `mod_ger_14` (Abzweig links) und `mod_ger_13` (rechts), Einmündungen `mod_ger_11` (von rechts) und `ch_42039` (von links), Übergänge
  zu den Rampen `mod_ger_10` und `mod_ger_9` (je 8 m). Jede Gabel wird nach allen drei Wegen eingepasst; ist zwischen zwei Gabeln kein
  Platz für eine Straße, hängen sie direkt aneinander. Mündet eine Zufahrt mit Gegenverkehr, sitzt dort die Universal-Einmündung
  `un_1407z` bzw. `un_14080` – eine deutsche gibt es nicht, ihre Fahrbahn ist schmaler (Look `asp_rough_04`, Zusatzteile `_crs` und `_prk`). Sind höchstens 70 m der Zufahrt befestigt, bekommt dieses Stück die volle Breite des Arms. Ecken der Fahrgassen sind innen gerundet (25 m).
- **Höhen:** Die Fahrgassen folgen einem Geländemodell ohne Bewuchs (DGM) mit kurzem Glättungsfenster. Die Prefabs liegen in der Ebene
  durch die Fahrgassen an ihren Knoten, längs bis 8 %, quer bis 3,5 % geneigt (SCS neigt Prefabs quer bis 8 %); der Boden schließt
  daran und an den Fahrgassen bündig an (6 cm tiefer).
- **Kurze Auffahrten** (bis 100 m; aus: `OSM2ETS_NO_SHORTRAMP=1`) auf eine zweispurige Fahrbahn mit Beschleunigungsstreifen: OSM führt
  die Rampe bis auf die Achse der Fahrbahn. Der Writer legt sie als einen Bogen neben die Fahrbahn und rückt die Einmündung innerhalb des
  Beschleunigungsstreifens stromab, bis der Bogen weit genug ist.
- **Parkplätze** (Zwischenformat `rest_areas[]`; aus: `OSM2ETS_NO_REST_PARKING=1`): Lkw-Plätze (`hgv=yes|designated`) sind schräge
  Durchfahrstände „parking 45 angled truck“ (`curve.blke_19`, 6 m breit, 45°, 15,4 m tief), links der Fahrgasse, aus der die Lkw
  kommen. Lange Streifen neben der Fahrgasse (ab 40 m, im Mittel unter 4,25 m tief) bekommen Lkw hintereinander und einen eigenen Auslöser
  `hud_parking`. Alle übrigen Plätze sind Pkw-Reihen quer zur Gasse („at parking lines“) mit möglichst vielen Stellplätzen am hinteren
  Rand; sie dürfen bis 2,5 m über den OSM-Umriss ragen, weil die Fahrgassen der Karte breiter sind als die echten, der Asphalt
  wächst mit. Abgestellte Fahrzeuge kommen aus den Pools `traffic.parked.truck.trailer` und `traffic.parked.car.common`; rund 60 % der
  Lkw-Plätze sind belegt, mindestens zwei je Block bleiben frei. Untergrund nach `surface` wie bei den Firmenparkplätzen, neben
  den Plätzen Asphalt-Seitenstreifen `ger_sh_as_15`.
- **WC-Häuser:** Gebäude mit `amenity=toilets` oder `building=toilets` ab 40 m² (`kind` = `toilets`) werden „gas wc 01 fr“
  (`dlc_fr_139`, steht im Grundspiel an deutschen Rastplätzen), Vorderseite zur Fahrgasse, mit Pflaster bis an die Fahrbahn und einem Weg zum
  nächsten Parkplatz. Sie dürfen vor den Gabeln ausweichen.
- **Tische und Bänke** aus OSM (`leisure=picnic_table`, `amenity=bench`): `dlc_fr_149` und `dlc_balt_605`, zur Fahrgasse gedreht; dicht am
  Parkplatz rücken sie bis 8 m weg.
- Über dem Rastplatz liegt die Verkehrsregel `rest_area` (keine KI-Lkw, 30 km/h), je Parkplatz eine helle Fläche in der Spielkarte.

Voraussetzung ist `highway=rest_area` als geschlossener Weg; Parkplätze zählen dazu, wenn sie mindestens zur Hälfte auf ihm liegen (bis 10 m
darüber hinaus). Endet eine Rampe am Rand des OSM-Ausschnitts, fehlt dort die Aus- oder Auffahrt an der Autobahn. Ungeprüft im Spiel: das
Rasten auf den Plätzen, ob die Pools dort Fahrzeuge setzen, und das Aussehen der Markierungen.

### Firmen (Aufträge)

Auf jede angebundene Firmenfläche (`companies[]`) setzt der Writer ein Depot-Prefab des Grundspiels mit
Firmen-Item, damit dort Fracht abgeholt und abgeliefert werden kann:

- **Firma:** zuerst die Originalfirma, wenn Name, Marke oder Betreiber auf der Fläche (oder an Gebäuden/Punkten
  darin) zu einer SCS-Firma passt: Krone (`krone_t`, Krone-Werk, setzt das Krone-DLC voraus), Feldbinder
  (`feldbinder`/`feldbinder_t`, Feldbinder-DLC), Posped, DAF/Volvo/Scania (Lkw-Händler; Volvo nur mit Lkw-Bezug im
  Namen). Sonst nach Kategorie: Handel (`landuse=retail`, `shop=supermarket|…`, Supermarktketten) → Supermarkt
  (Kaarfor, SellPlan, EuroGoodies), Bau (`…bau`, Strabag, Züblin …) → Baumaschinen-Service bzw. Baustelle
  (Sanbuilders), Fahrzeugbau und Lkw-Werkstätten → Baumaschinen-Service, Chemie (`…chemie`, Basell, BASF …) → Chemiewerk (WGCC, NBFC), sonst Großhandelslager
  (Stokes). Passt das Lager nicht, wird der kleinere Supermarkt versucht (dann SellPlan). EuroGoodies (ein
  Lebensmittelmarkt) nur für Supermärkte (Aldi, Lidl, Rewe, Edeka …, `shop=supermarket|convenience`), übriger
  Handel Kaarfor bzw. SellPlan. Logistikzentrum und Großhandel einer Kette („… Logistikzentrum“, „… Großhandel“) sind
  Lager.
- **Prefabs** (Grundspiel, deutsche/österreichische Ausführung; Umriss = größtes Kartenpolygon der `.ppd`):
  Großhandelslager `at_0j005` (60 × 80 m), Supermarkt `at_0j00a`/`at_0j00a1` (60 × 67 m, Eingang auf
  verschiedenen Seiten), Baumaschinen-Service `at_0j00c`/`at_0j00c1` (76 × 129 m), Baustelle `d_con_1a001`
  (86 × 90 m), Chemiewerk `d_che_plant3` (105 × 94 m), Krone-Werk `07005`, Feldbinder-Werke `de_2x003`/`de_2x004`,
  Händler `dealer3`/`dealer27`/`dealer29`, Möbelhaus `at_0j00e` (IKA, 68 × 120 m), Gießerei `at_0j006` (ITCC, 98 × 125 m) und Fabrik `at_0j008`
  (95 × 91 m). Die Prefab-Variante bringt die Schilder der Firma.
- **Depots mit eigenem Haus** (`HouseDepots.cs`): Möbelhäuser (`shop=furniture` an einem Gebäude ab 4000 m²) und Gießereien, Stahl- und Eisenwerke
  (`industrial=foundry|steelmaking|…` oder am Namen: Guss, Gießerei, Stahlwerk …; ab 3000 m²) bekommen ein Depot, dessen Haus an die Stelle des Gebäudes aus OSM
  kommt: gerade zu ihm, höchstens 40 m daneben, das Möbelhaus mit der Ladenfront zum Parkplatz. Das Gebäude selbst entfällt, mit ihm die Nebengebäude unter dem
  Hof. Die Zufahrt führt von einer Straße auf der Fläche (Einmündung) oder über die Straße hinein zu einem der Tore, in Bögen ab 12 m Radius; eine
  Umfahrung, an der sie hängt, bleibt ganz. Passt keines, wird wie bei den übrigen Firmen ein Platz daneben gesucht.
- **Lage:** Einmündung (T-Prefab wie bei der Tankstelle) an einer Zweirichtungsstraße 1+1 des Navi-Netzes vor
  oder auf der Fläche – Service-Wege nur als Hofstraße (Einmündung auf oder bis 15 m an der Fläche); nie an
  Gleisen, Sichtstücken (Rolle `visible`: GPS meidet sie, oft ohne Anschluss – v341 hängte EuroGoodies und die
  Garage daran, beide waren unerreichbar), Wegen mit `access=*` oder Autobahnen/Rampen –, Depot
  20 m dahinter quer zur Straße; oder geradeaus am freien Ende einer Zufahrt aus OSM (bis 30 m verlängert,
  Vorrang 15 m). Das Depot liegt zu mindestens 75 % auf der Fläche, Straßenachsen bleiben 6 m (Feld-/Fußwege
  2 m) außerhalb, nicht auf Tank- und Rastanlagen, Gelände darunter höchstens 8 m Unterschied (über 5 m kostet
  jeder Meter 10 m Wertung; das Gelände schließt mit Böschungen an den ebenen Hof an) und im Mittel höchstens
  3 m neben der Zufahrtshöhe. Wertung: Abstand der Depotmitte zum größten Firmengebäude, je 10 % außerhalb der
  Fläche 20 m dazu, Einmündung an einer Bundesstraße (`primary`) +40 m, Landes-/Staatsstraße (`secondary`)
  +20 m, Kreisstraße (`tertiary`) +10 m.
- **Wege auf der Fläche** weichen dem Depot: Feld-, Fuß- und Radwege sowie Service-/Erschließungs-/Wohnstraßen
  mit freiem Ende auf der Fläche werden vor dem Depot gekürzt; Stummel solcher Straßen unter 60 m entfallen.
  Zuerst sucht der Writer eine Stelle, an der das Depot weder Service-Wege ab 60 m noch viel (40 %) von einer Halle ab 2500 m² überdeckt. Gibt es keine,
  kostet jeder überdeckte Meter Service-Weg 0,3 m Wertung, und überdeckt ein Depot viel, werden daneben auch die übrigen Depots versucht.
  Von einem Gebäude ab 800 m² ersetzt das Depot nur den Teil, den es überdeckt; der Rest steht als bis zu drei Hallen daneben.
  Parkplätze lässt es möglichst frei (der überdeckte Anteil kostet bis 60 m Wertung): Von einem ab 1000 m² bleiben zwei Drittel oder 2000 m², sonst gibt es kein Depot.
  Service-Wege des Grundstücks zwischen Straße und Depot enden vor der Zufahrt; verlöre sie dadurch selbst ihren Anschluss, wird eine andere Stelle genommen.
- **Umgebung:** OSM-Gebäude (3 m Abstand), Bäume und Parkplatz-Auslöser im Depot entfallen; das Gelände
  schließt mit Böschungen an den Hof an (Depotfläche zählt wie Prefab-Spuren). Wo der Hof vor Laderampen tiefer liegt als seine Tore
  (`DepotDef.Ground`, bis 1,5 m), liegt auch das Gelände darunter tiefer, sonst stünde Gras darin. Das Depot ist für die
  Sperrbaken ein Ziel (wie eine Tankstelle).
- **Firma und Stadt:** TruckLib legt das Firmen-Item mit dem Prefab an (CompanyPoint der `.ppd`); Firma und
  Stadt setzt der Writer, sobald die Städte stehen: nächste Stadt der Karte, in der die Firma und das
  Depot-Prefab noch frei sind (SCS: eine `company_def` je Firma und Stadt, jedes Depot-Prefab einmal je Stadt).
  Dazu schreibt er `def/company/<firma>/editor/<stadt>.sii` (`company_def` mit Stadt und Prefab) neben
  `def/city.<karte>.sii`; Firmen und Fracht selbst kommen aus dem Spiel. Alte Dateien eines früheren Laufs
  für dieselbe Karte werden vorher entfernt.
- **Echte Namen** (seit v353; aus: `OSM2ETS_NO_REAL_NAMES=1`): Statt Stokes, EuroGoodies usw. heißt die Firma wie
  in OSM, wenn auf der Fläche ein benanntes Objekt zur Art des Depots passt – für einen Lebensmittelmarkt der
  Supermarkt (`shop=supermarket|convenience` oder Supermarktkette), für übrigen Handel der erste Laden, sonst ein benanntes Gebäude mit `building=retail`, für Bau,
  Chemie und Lager ein Name dieser Branche, sonst (nicht bei Handel) das erste benannte Firmengebäude oder
  -objekt. Gezeigt wird die Marke, sonst der Name, sonst der Betreiber, ohne „Fa.“/„Firma“ davor und
  „Niederlassung …“ dahinter, über 34 Zeichen auch ohne Rechtsform; mehrere Marken (`brand=Volvo;Renault`) nur, wenn ein Name fehlt, und dann die erste. Nicht als
  Firma zählen Flächennamen, die einen Ort nennen (Gewerbegebiet …, Fachmarktzentrum …), Gebäudebezeichnungen
  (Halle 3, Lager, Verwaltung …), Tankstellen, Ladesäulen, Imbisse und Ähnliches; die Python-Stufe gibt dafür
  die Namen je Objekt mit dessen Tags aus (`companies[].named`). Die Firma bekommt ein eigenes Token
  (`o2_` + Name ohne Rechtsform, höchstens 12 Zeichen) und eine Definition in `def/company.<karte>.sii`
  (`company_permanent`: Name, Sortiername, Anhänger-Look der SCS-Firma). Fracht und Look übernimmt sie von der
  SCS-Firma, die das Depot sonst hätte: Der Writer kopiert deren `cargo_def`-Einträge aus den
  Firmen-Definitionen des Spiels nach `def/company/<firma>/in|out` – nur Ladungen des Grundspiels (Dateien
  ohne `.dlc_…` im Namen), damit die Firma ohne Ladungs-DLCs lädt. Die Definitionen liest er aus einem
  entpackten Ordner `def/company` (`--company-defs`, Vorgabe: `def/company` im `--prefab-dir`) oder aus den
  Archiven des Spielordners (`--game`); ohne sie bleiben die SCS-Namen. Prefab und Schilder bleiben die der
  SCS-Firma; ein eigenes Logo gibt es nicht (ungeprüft, was das Spiel stattdessen zeigt). Originalfirmen
  (Krone, Scania …) heißen ohnehin echt. Karte L1 (v353): ALDI Süd (wie EuroGoodies) und Strabag AG (wie
  Stokes) in Unterbrücklein; Stokes Harsdorf hat in OSM keinen Namen.
- **Navi-Wege:** Am Ende prüft der Writer die Wege zwischen allen Firmen und Garagen gerichtet wie im Spiel
  (Einbahn nur vorwärts, kein Wenden auf der Straße, durch Prefabs nur entlang ihrer Navigationskurven, ohne
  Straßen mit GPS-Meiden oder „geheim“) und nennt im Protokoll je Firma die Wege zu Firmen in anderen Städten mit
  Länge („Navi-Wege zwischen Firmen verschiedener Städte …“); fehlt einer, steht dort eine Warnung (auf dieser
  Strecke gibt es keine Aufträge). Aufträge gibt es nur zwischen Firmen verschiedener Städte.
- `OSM2ETS_NO_DEPOTS=1` schaltet die Depots ab, `industry.company_max_m: 0` schon die Aufnahme der Flächen.
  `OSM2ETS_DEPOTDBG=1` (bzw. `2`) nennt die Gründe, warum Stellen verworfen wurden.

### Garagen

Ohne Garage bietet das Spiel vermutlich keine Startstadt (Firmensitz) an – ein Profil auf der Karte braucht also
mindestens eine. Prefab: `43001` („Garage Medium 01“, 75 × 101 m; die kleine und große Variante tragen im Spiel
„DO_NOT_USE“ im Namen). TruckLib legt die Garagen-Items (Garage, Kaufpunkt) und die Zapfsäule mit dem Prefab an.

- **Speditionen:** Garagen stehen dort, wo `company=transport` gesetzt ist – als Punkt oder Fläche in einer
  Firmenfläche (färbt deren Tags) oder als eigene geschlossene Fläche (auch ohne `landuse` und Gebäude). Je Stadt
  eine Garage (SCS: eine je Stadt): Stadt ist die nächste künftige Stadt der Karte bis 3 km (Art in `cities.size`,
  bis `cities.near_road` an einer Straße). Hat sie schon eine Garage oder gibt es keine, wird die Spedition ein
  Lager (Stokes). Lage und Prüfungen wie bei den Depots (Gelände bis 10 m Unterschied, im Mittel bis 4 m neben der
  Zufahrt).
- **Ersatz zum Testen:** Gibt es auf der Karte keine Spedition mit Platz für eine Garage, setzt der Writer für die
  größten künftigen Städte (Stadt vor Kleinstadt vor Dorf, dann Einwohner, dann Gebäude im Umkreis von 1 km) je
  eine Garage auf einen Acker, eine Wiese (`landcover[]`) oder eine Firmenfläche ohne Depot bis 1,5 km vom
  Ortsmittelpunkt, Wertung nach dem Abstand zum Ort; war bei keinem Ort Platz, im zweiten Versuch bis 5 km (auf
  Karten nur mit Autobahn und Anschlussstraßen liegt das befahrbare Netz an den Anschlussstellen, bei
  Bayreuth-Nord 3 km von Harsdorf). Nur an Orten, denen voraussichtlich eine Firma zufällt (nächster Ort eines
  Firmen-Depots; gibt es keine Firma, an allen). Höchstens 4 je Karte (`OSM2ETS_GARAGES=n`), Orte und Garagen
  mindestens 4 km auseinander. `OSM2ETS_GARAGE_FALLBACK=0` schaltet das ab.
- **Stadt:** der Ort, für den die Garage gesucht wurde, sonst die nächste Stadt bis 3 km ohne Garage; ohne Stadt
  werden die Garagen-Items entfernt (das Prefab bleibt als Kulisse).

**Erster Auftrag:** Nach dem Anlegen des Profils erzeugt das Spiel den ersten Auftrag bei einer Firma in der Stadt
des Firmensitzes. v341 und v342 (Firmensitz Harsdorf, Karte direkt aus der ZIP) brachen mit „No valid offers found
for player's HQ city 'o2_harsdorf'“ und „Error generating first job!“ ab. Der Spielstand (`game.sii`) zeigt: alle
8 Auftragsplätze der 3 Firmen leer (kein Ziel, keine Fracht, 0 km) – das Spiel fand überhaupt keinen Auftrag,
nicht nur keinen passenden; die frühere Vermutung (zu viel Wertfracht für ein neues Profil) ist damit widerlegt.
Im Run-Map-Modus mit der im Editor nachgerechneten Karte findet das Navi den Weg (12 km Ramsenthal →
Unterbrücklein). Seit v343 berechnet der Writer die Begrenzungskörper selbst (siehe oben); ob das der fehlende
Teil war, ist noch offen. Das Protokoll nennt je Garage, welche Firmen ihrer Stadt Wege in andere Städte haben
(sonst Warnung). Mit v343 klappen die Aufträge (Begrenzungskörper waren der fehlende Teil).

**Abstellplätze der Firmen:** TruckLib übernimmt die Reihenfolge der Abstellplätze aus der `.ppd`. Beim Lager
(`at_0j005`, Stokes) steht dort ein Abladeplatz vor den Auflieger-Plätzen. Aufträge AB diesem Depot scheiterten mit
„[take job] Failed to extract trailer!“ (in Unterbrücklein jedes Mal, danach teils Absturz des Spiels), in Harsdorf
klappte der erste Auftrag erst im zweiten Versuch – dann am zweiten Platz der Liste, dem ersten Auflieger-Platz. Bei
EuroGoodies (`at_0j00a`, Auflieger-Plätze vorn) nie. Seit v351 sortiert der Writer je Firma die Auflieger-Plätze nach
vorn (je Art in der Reihenfolge der `.ppd`; `OSM2ETS_SPAWN_ORDER=ppd` lässt sie wie in der `.ppd`). Im Spiel
bestätigt (v351-test5): vier Aufträge nacheinander ab Stokes Unterbrücklein, alle drei Auflieger-Plätze kamen dran,
und der erste Auftrag in Harsdorf klappte gleich im ersten Versuch. Offenbar zählt das Spiel die Auflieger-Plätze
vom Anfang der Liste.

**Einfahrten wie in OSM** (seit v355): Führt eine Straße mindestens 5 m in eine Firmenfläche (Industrie, Gewerbe, Handel,
Spedition), erreicht man die Firma nur über sie – an Straßen außen herum entsteht keine neue Einmündung. Das Depot kommt
mit Einmündung an diese Straße, an ihr Ende oder frei auf die Fläche: dann bleibt die Straße vom OSM-Anschluss bis auf
die Fläche und wird von dort zum Depoteingang umgelegt (10 m links und rechts frei von anderen Straßen); die übrigen Service-Wege des Grundstücks entfallen. Die
Kreuzung draußen bleibt wie in OSM (dort muss ein Kreuzungs-Prefab passen). Führen nur gesperrte Wege hinein
(`access=private|no`, `service=driveway`), werden sie als Werkszufahrt ohne Sperre übernommen. Auch die Zufahrt des
Hofs führt nur zu einer Straße auf der Fläche. Zwischenformat: `companies[].gated`, `companies[].entrances`. Führen zwei Straßen hinein, kommt bevorzugt ein Depot mit zwei
Toren (Lager `at_0j004`, Logistikhallen `at_0j009` und `blkw_1a003` mit beiden Toren an einer Seite) und beide werden angeschlossen – nur wenn beide passen. Liegt die Einmündung einer
Straße hinein zu dicht an einer Kreuzung für ein Prefab, rückt sie bis 15 m längs der Straße draußen. Führen zwei Service-Wege hinein, werden sie zuerst auf dem Grundstück
zu einer Straße verbunden (beide Kreuzungen draußen wie in OSM) und das Depot hängt daran (`OSM2ETS_GATE_JOIN=0`: aus).

**Firmenhöfe** (seit v352; aus: `OSM2ETS_NO_YARDS=1`): Die Abstellplätze einer Firma – Abladen wie Auflieger – stehen
nicht mehr im Depot-Prefab, sondern in einer Reihe auf einem eigenen, eingeebneten Hof auf der OSM-Firmenfläche, mit
Asphaltbelag und einer Zufahrt von einer Straße der Karte. Das Prefab bleibt für Einfahrt, Firmenpunkt und die
Auswahl „Trailer delivery“ (TruckLib hängt das Firmen-Item als Slave-Item daran; die kleinsten Firmen-Prefabs der
Spieldaten sind rund 40 × 36 m groß). Im Spiel vorab mit Testhöfen geprüft (v349–v351; v351-test6: sechs Plätze in
einer Reihe 70 m vom Firmenpunkt, drei Aufträge ab der Firma, jeder Auflieger-Platz einmal, und eine Lieferung
dorthin): Navi, Einparken, Abliefern und Bewertung klappen. Beim Auftragsstart steht der Lkw 14–22 m vor dem
Auflieger-Platz (in dessen Richtung) – dort muss es eben und frei sein. Die Plätze müssen auf der Geländehöhe
stehen: Mit der Prefab-Höhe am Hang (v349-test2) lagen sie teils 2 m im Gelände.

- Hof: je Platz 5 m quer, seitlich 6 m Rand, 4 m hinter und 34 m vor der Knotenreihe (Auflieger, Lkw, Rangieren) –
  bei sechs Plätzen 38 × 37 m (mit Lager 42 × 37 m, siehe unten). Die Plätze zeigen zur Zufahrt: Abladen (leicht, mittel, schwer), dann die
  Auflieger-Plätze; in der Liste stehen die Auflieger-Plätze weiter vorn (siehe oben).
- Lage: Unter allen Rechtecken auf der Fläche (Mitte im 4-m-Raster, Richtung in 15°-Schritten, mindestens 90 % auf
  der Fläche, Geländeunterschied darunter höchstens 6 m), frei von Gebäuden (4 m Abstand), Depots, anderen Höfen,
  Spuren anderer Prefabs (8 m), Straßen und Gleisen (3 m vom Rand) und Wasser, gewinnt das nächste am Firmenpunkt
  (bis 250 m) mit wenig Erdarbeit (Auf-/Abtrag höchstens 3,5 m) und kurzer Zufahrt. Zu Straßen daneben höchstens
  eine Böschung 1 : 1, zu Prefab-Spuren 0,7 (Höhenunterschied gegen Abstand bis an den ebenen Rand, 0,3 m Spiel).
- Zufahrt: 8 m breit von der Mitte der Vorderkante bis an den Fahrbahnrand (2–60 m, höchstens 60° schräg) einer
  Straße der Karte – keine Hauptstrecke oder Rampe der Stufe, keine Autobahn oder Schnellstraße (`trunk`), keine
  Brücke, kein Tunnel, kein Feld- oder Fußweg –, Steigung höchstens 10 %. Die Hofhöhe ist das Mittel des Geländes,
  so weit nötig zur Straßenhöhe hin begrenzt.
- Gelände: Hof samt 1 m Rand eben, Zufahrt als gerade Rampe, ringsum 10 m Übergang; im Hof feinere Füllreihen.
  Straßengelände endet vor Hof und Zufahrt (seine großen Quads – bis 60 m breit, Reihen bis 20 m – hingen sonst schräg
  in den Hof, bis 2 m tief), über die eigene Zufahrt läuft das Gelände der Zielstraße weiter und folgt der Rampe. In
  der Nähe (10 m) läuft Straßengelände bis an den Rand ganz auf die Rasterhöhe – auch gegen die Rampe zu einer
  Nachbarfahrbahn. Im Hof heben und senken Boden und Decke der Prefab-Spuren das Füllgelände nicht (daneben höchstens
  mit Böschung 0,7), und auch das Absenken gegen Durchstoßungen (Füllquads, die bis unter ein tieferes Prefab
  reichen) lässt die Ecken auf dem Hof stehen und senkt nur die daneben. Das Protokoll prüft das geschriebene Gelände
  im Hof (erwartet: Füllgelände 15 cm unter der Hofhöhe, kein Straßengelände).
- Lager (seit v354): Hinter den Plätzen liegt ein 4 m tiefer Streifen (Hof dann 42 m lang, die Knotenreihe 8 m vor
  der Hinterkante) mit Objekten nach der Art der Firma – Logistik: Seecontainer 20/40 Fuß (zum Teil doppelt
  gestapelt), Paletten mit Kartons, leere Paletten, IBC-Tanks; Handel: Paletten, Gitterboxen, ein Container; Bau:
  Baucontainer, Toiletten, Zementsäcke, Rohre, Baustahl, Bretter, Schalung, Zementsilo; Chemie: IBC-Tanks und
  Container. Gruppen (Reihen gleicher Objekte) nach Gewicht zufällig, aber fest je Fläche; Längsachse entlang der
  Hinterkante, 0,5 m davor, seitlich 1 m frei, 1,2–2,5 m zwischen den Gruppen; zu tiefe Objekte stehen quer oder
  bleiben weg. Zu den Plätzen bleiben 4 m frei. Passt der längere Hof nicht auf die Fläche, bleibt er ohne Streifen.
  Die Objekte kommen aus dem Katalog `props.jsonc` neben dem Writer (`--props`), erzeugt mit
  `scripts/props_catalog.py <entpackt>/def/world <entpackt mit asset/props/…>`: nur Modelle der Grundspiel-
  Definitionen (`model.base_share.sii`), Maße aus .pmg/.pmd wie beim Gebäudekatalog; die Auswahl (Kürzel, Variante,
  Satz, Gewicht, Reihe, Stapel) steht im Skript.
- Belag: Asphalt-Parkplatz (Geländematerial `509`, Bodenbedeckung „yard“) auf Hof und Zufahrt; Gebäude, Bäume und
  Lkw-Parkplätze halten Abstand wie zu einem Depot.
- Sackgassen: Eine Straße, an der eine Hofzufahrt endet, ist ein Ziel – die Sperre davor entfällt, Sperren stehen
  erst an den Abzweigen dahinter, die ins Nichts führen (Stokes Unterbrücklein: statt am Westarm der Einmündung,
  `c79p0d`, jetzt an `c119p0` und `c278p0`).
- Ohne passende Stelle bleiben die Plätze im Prefab (Protokoll: „kein Platz auf der Fläche“).

Ungeprüft im Spiel: die Höfe auf den echten Firmenflächen (v352: Zufahrten 27–53 m über Gelände, bis 10 % Steigung)
und die Objekte im Lager (v354). Supermärkte (Depot-Art „retail“) bekommen keinen Hof – ihre Laderampe ist im
Prefab (seit v369).

**Lage des Depots auf der Fläche** (seit v367–v369): Liegt die Firmenfläche über eine Straße hinweg, zählt eine
Stelle auf der anderen Straßenseite als das größte Gebäude 150 m schlechter; auf dessen Seite genügen 60 % auf der
Fläche, und das Gelände darf 3 m mehr Spanne haben (`OSM2ETS_MAINSIDE_RELIEF`). Die Zufahrt von der Einmündung zum
Depot ist 20, 30, 40 oder 50 m lang; längere werten etwas besser (0,5 je Meter), damit das Depot weiter hinten steht
und vorn Platz für den Parkplatz bleibt. Depots hängen mit dem kleinen T `mod_ger_47` an der Straße und brauchen
nur 29 m bis zu einer Kreuzung mit Prefab. Lieber als eine eigene Einmündung nimmt der Writer das Ende einer Straße aus OSM (Bonus 40). Dazu
zählen seit v372 auch Service-Wege der Firmenfläche, die nur zur Ansicht im Netz sind, wenn sie an einer Navi-Straße
hängen (keine Fahrgassen, keine Sperren): Hängt das Depot daran, werden sie befahrbar und kommen ins Navi; ihr Ende
darf dafür um 10, 20 oder 30 m gekürzt werden (mind. 20 m bleiben).

**Parkplätze auf Firmenflächen** (seit v370; aus: `OSM2ETS_NO_CARPARKS=1`): Ebenerdige Parkplätze aus OSM
(`amenity=parking`, auch `access=customers`/`private`, nicht Tiefgarage, Parkhaus, Dach), die zur Hälfte auf einer
angebundenen Firmenfläche mit gesetztem Depot liegen (Zwischenformat: `car_parks`), bekommen den Untergrund nach
`surface` als Bodenbedeckung: Asphalt (auch ohne Angabe) `509`, Pflaster `share_105`, Kopfsteinpflaster
`share_33`, Beton `share_144`, Rasengitter `share_13`, Schotter `share_37`, Erde `0`, Gras `82`. Darauf liegen
Blöcke der Stellplatz-Markierung „parked cars 02 empty“ (`778` aus `model.base_vehicle.sii`, Grundspiel; zwei
Reihen à 16 Plätze Rücken an Rücken, 10,2 × 40,4 m, flaches Decal 4 cm über dem Boden): längs aneinander, quer mit
6,5 m Fahrgasse, an der Längsseite der Fläche (oder quer dazu), Versatz in 2-m-Schritten – die Lage mit den meisten
Blöcken gewinnt. Ein Block liegt ganz auf der Fläche (0,5 m Rand), frei von Depots und Höfen (1 m), Gebäuden (1 m),
Straßen (1,5 m vom Fahrbahnrand, Fußwege 0,5 m) und Prefab-Spuren (3 m), mit höchstens 1,5 m Auf-/Abtrag und
Böschung zu Straßen daneben wie bei den Höfen. Unter den Blöcken ist das Gelände eben (Mittel des Geländes auf der
Fläche, bis 1 m an die Depothöhe gezogen), ringsum 10 m Übergang. Fällt die Fahrgasse nur an einem Ende des Platzes ab, neigt er sich mit, wenn die Stufe dadurch viel kleiner wird. Liegen abseits des Depots mehr als ein Drittel der Straßenränder am Platz
um 0,4–2 m höher oder tiefer, folgt er ihnen (Ausgleichsebene durch Straßenränder und Gelände), sonst stünde längs der Straße eine Stufe. Kleinere Flächen bekommen nur den Untergrund.
Randreihen (seit v371; aus: `OSM2ETS_NO_CARPARK_ROWS=1`): Entlang der Kanten der Fläche liegen Reihen à fünf Plätze
(15,5 × 5,05 m), davor 6,5 m Fahrgasse frei von Blöcken, Gebäuden und Depots. Die Markierung ist die Kurve „at parking
lines“ (`curve.at_2i00j`, `base.scs`; seit v374) mit Anfang `d0_p_l_s`, Mitte `d0_p_l`, Ende `d0_p_l_e`, wie SCS sie
in Eindhoven setzt: Grundlinie auf dem Rand der Reihe, Plätze links in Fahrtrichtung der Kurve (nach innen), 3,06 m
breit; Länge 0,218 m + 5 × 3,06 m, damit nichts gestreckt wird; Farbe 1 (weiß), Sichtweite 200. Geparkte Autos (seit v373;
aus: `OSM2ETS_NO_PARKED_CARS=1`): je Stellplatz – in den Blöcken 2 × 16 im Raster der Markierung (2,5 m), in den
Randreihen 5 (Front 0,3 m vor der Grundlinie) – ein Hookup aus dem Pool `traffic.parked.car.common` (Knoten an der Front, vorwärts eingeparkt, fester
Seed), wie SCS es macht (z. B. Eindhoven); das Spiel setzt dort zur Laufzeit ein Auto oder keins. Über jedem
Parkplatz liegt die Kontextfläche `commerce_s` („[context][zone] Commercial zone - small“): laut SCS-Wiki parken dort
tagsüber mehr Autos als nachts.
Ungeprüft im Spiel: Aussehen der Markierung und der Untergründe, Richtung der Autos, ob der Pool ohne Landesangabe am Ort Autos liefert.

Parkbuchten an einer Straße (`parking=street_side|on_kerb|half_on_kerb|layby`, höchstens 7 m neben ihrer Mitte) kommen neben jeder Straße der Karte dazu,
nicht nur neben Fahrgassen. Eine höchstens 4 m tiefe rückt an den Rand der gebauten Straße, die oft breiter ist als in OSM und hinter einer Kreuzung ein paar Meter
neben ihrer Linie laufen kann (`KerbBays`), folgt ihr im Bogen und endet mit ihr. Die Autos stehen darin hintereinander in Fahrtrichtung, auf der Höhe der Straße
daneben; Tempolimit-Schilder stehen nicht darin.

Parkplätze ohne Depot daneben folgen der Neigung des Geländes. Belegt wird die ganze Fläche: Reihen beiderseits der Fahrgassen aus OSM (auch gewöhnlicher
Service-Wege auf dem Platz) und entlang einer Einbahn-Schleife, das Innere großer Plätze aufgefüllt, in rund 4 m breiten Streifen Autos längs am Bordstein.
Liegen zwei parallele Fahrgassen in OSM etwas zu dicht für zwei Reihen Rücken an Rücken, rücken diese bis auf 1,75 m an die Linien heran, solange jede
Gasse bis zur Reihe gegenüber mindestens 4,5 m breit bleibt (`LaneFor`). Auf einem schmalen Platz genügt vor einer Reihe am Rand eine Gasse von 4,2 m; ein Haus
oder Hof dahinter stört nicht.
Auf jedem siebten Platz steht ein Transporter (`traffic.parked.van`). Läuft hinter einer Kante ein Fußweg schräg weg, richtet sich eine kurze Reihe
dort nach dem Fußweg, wenn so mindestens zwei Autos mehr passen (`FootRows`). Der Asphalt reicht bis unter die ganze Reihe
(`ParkEdges.Attach`), und jedes Geländeviereck unter Stellplätzen wird als Parkplatz bemalt (`Landcover.RowFloors`). Ein Viereck wird immer ganz
bemalt: Rasterpunkte neben dem Umriss rücken auf ihn, und wo eines noch auf beiden Seiten liegt, geht sein freier Punkt dorthin, wo am wenigsten falsch bemalt ist
(`ParkEdges.Polish`). Fehlt in einer Lücke zwischen zwei Reihen oder an einer Ecke nur ein Stück für den nächsten Platz, rücken die Reihen daneben auf ihrer Linie um bis zu
3 m und schieben die nächsten an, wenn dadurch Platz wird (`CloseUp`; aus: `OSM2ETS_NO_SLIDE=1`). Ragt eine Kreuzung in einen
schmalen Streifen an der Straße, rücken seine Reihen bis zu 2,25 m nach hinten ins Gras, der Asphalt wächst mit (`BackRows`). Plätze ab 6000 m² bekommen zwischen parallelen Fahrgassen schräge Stände für Lkw, jeder vierte nur
mit einem Auflieger – nicht auf Plätzen für Kunden oder mit Berechtigung.

Ungeprüft: wie das Gebäude je Ausbaustufe aussieht.

## Gebäude (SCS-Modelle)

ETS2 kennt keine frei geformten Gebäude; osm2ets setzt auf jedes OSM-Gebäude (`building=*`) bis
300 m neben einer befahrbaren Straße der Stufe (`buildings.near_m`), auf Kirchen bis 1500 m (`buildings.landmark_m`), ein fertiges
SCS-Modell (Map-Item „Model“). Der Python-Teil schreibt je Gebäude ins Zwischenformat (`buildings[]`):

- das kleinste umschließende Rechteck (Mitte, Länge, Breite, Richtung der Längsseite),
- die Art `kind`: house, apartments, garage, shed, industrial, commercial, retail, farm, church,
  silo, greenhouse, toilets (WC-Haus eines Rastplatzes) – aus `building=*` (`building=greenhouse` unter 60 m² ist ein Gartengewächshaus →
  shed); bei `building=yes` (in Deutschland die meisten) aus `shop`/`amenity`/
  `office`, der umgebenden `landuse`-Fläche und der Grundfläche (z. B. im Wohngebiet unter 15 m²
  Schuppen, unter 40 m² oder schmal und lang (Garagenzeile) Garage, unter 300 m² Haus, sonst
  Mehrfamilienhaus),
- Höhe aus `height` bzw. Stockwerke aus `building:levels` (selten erfasst),
- die Richtung zur nächsten Straße (`street`) – aus allen OSM-Straßen bis 60 m, auch solchen, die
  nicht in der Karte sind; Autobahnen, Einfahrten und Parkplatzgassen zählen nicht.

L- und U-förmige Industrie-, Gewerbe- und Handelsgebäude und Mehrfamilienhäuser ab 800 m² werden bis zu vier Rechtecke.

Nicht übernommen: `building=roof`, `carport`, `construction`, `ruins`, `no` u. a. (`buildings.exclude`),
`building:part` und Gebäude, deren Mitte in einem größeren liegt (doppelt erfasst).

**Gewächshäuser**: Das Grundspiel hat in der gemeinsamen Bibliothek vier Gewächshaus-Module
(`greenhouse1/2_10m/20m`, `/asset/props/farm/`, Kürzel 4024, 5428–5430): 9,3–9,7 m breit, 10,2 bzw. 21,7 m
lang, Typ 1 5,9 m hoch, Typ 2 3,1 m, je mit den Varianten full, open, roof_full, roof_win. Sie bekommen einen
eigenen Maßstabsbereich 0,7–1,45 (Spannweiten und Längen echter Gewächshäuser schwanken stärker; mit dem
Faktor 2 zwischen den Grenzen lässt sich jede Größe mit n Modulen treffen) und bis zu 30 Module längs und 16
quer; die Höhe bleibt bei ±15 %. Gewächshausflächen (`landuse=greenhouse_horticulture`) ohne jedes erfasste
Gebäude bekommen Reihen von Gewächshäusern (`osm` = Fläche/Reihe): entlang der Längsseite der Fläche, 9,4 m
breit, 2,5 m Weg dazwischen, 1,5 m Rand, jede Reihe so lang, wie die Fläche über ihre ganze Breite reicht
(mindestens 10 m); `building=yes` in einer solchen Fläche zählt als Gewächshaus.

Der Writer wählt aus dem Katalog `writer/Osm2Ets.Writer/buildings.jsonc` je Gebäude das Modell
seiner Art (sonst einer verwandten) samt Variante, dessen Grundfläche am besten passt – je Achse
höchstens ±15 % skaliert, auch in der Höhe (Kirchen 0,75 bis 1,4; Häuser, Garagen und Schuppen, für die so nichts passt, 0,72 bis 1,25). Deutsche Modelle haben Vorrang, danach Österreich, Schweiz,
ohne Land, Benelux; eine andere Art wiegt schwerer als ein anderes Land. Unter fast gleich guten
Modellen wird nach OSM-ID gestreut (erst das Modell, dann die Variante), ebenso beim Look (Farbe,
Material) – alle Stücke eines Gebäudes bekommen denselben. Nennt OSM weder `height` noch `building:levels`, gilt eine übliche
Höhe je Art (Wohnhaus 11 m, Mehrfamilienhaus und Büro 14 m, Laden 9 m …): Modelle, die mehr als doppelt so hoch sind, kommen dann
nicht in Frage. Lange Hallen und Reihenhäuser werden aus bis zu 8 gleichen Modellen längs
zusammengesetzt, breite Hallen, Märkte, Büros und Höfe zusätzlich aus bis zu 4 Reihen quer
(Gewächshäuser: siehe oben).
Die Längsachse folgt dem OSM-Rechteck, die Vorderseite zeigt zur Straße. Höhe:
tiefster Geländepunkt unter dem Gebäude; am Hang wird das Modell angehoben, soweit sein Sockel
reicht; reicht das nicht (bis 12 m Höhenunterschied), wird das Gelände darunter eingeebnet (2 m Rand,
12 m Übergang). Gebäude halten 2 m Abstand zu Fahrbahnen und zur Fläche von Kreuzungen (ihre Breite neben den
Spuren ist an den Modellen gemessen), 8 m zu den Spuren von Anschlussstellen und 3 m zu Depots. Liegt eine Fahrbahn mehr
als 2 m über oder unter dem Gelände, zählt ihre Böschung mit (6 m und das Anderthalbfache des Höhenunterschieds, höchstens
20 m). Steht ein Haus zu nah, rückt es bis 3 m zur Seite, möglichst nicht in ein Nachbarhaus. Reicht das nicht, wird es an der Seite zur
Straße gekürzt (mindestens 55 % bleiben), rückt bis 6 m weit oder wird bis auf 80 % kleiner. Danach zählt von einem Feldweg nur
noch die Achse, zuletzt darf es bis 8 m weit rücken. Weggelassen werden Gebäude, für die
auch das nicht reicht, ohne passendes Modell oder mit mehr als 12 m Höhenunterschied darunter. Eine Straße, die in OSM im
Gebäude endet (Hallentor), hört 1 m vor der Wand auf; bleiben dann weniger als 15 m eines Sichtstücks, entfällt sie. Einer
Straße, die auf ein Haus zuführt und davor endet, weicht das Haus nicht aus (Kürzen an Wänden aus: `OSM2ETS_NO_END_WALLS=1`). `--buildings <Datei>` nimmt einen anderen Katalog,
`OSM2ETS_NO_BUILDINGS=1` schaltet die Gebäude ab.

Katalog:
`scripts/building_catalog.py <entpackt>/def/world <entpackt-pmg> [<entpackt-pmd>] > writer/Osm2Ets.Writer/buildings.jsonc`
liest aus mit `osm2ets-writer extract` entpackten Ordnern die Modelldefinitionen (`/def/world/model*.sii`),
die Geometrie (`.pmg`: Bounding-Box je Teil) und die Modellbeschreibung (`.pmd`: Looks, Varianten und
welche Teile je Variante sichtbar sind). Je Modell und Variante entsteht ein Eintrag mit der Box der
sichtbaren Teile – Varianten unterscheiden sich oft deutlich (Anbauten, Stockwerke). Modelle ohne
`.pmd` bleiben weg, ebenso Varianten für Reihen, Ecken und Hänge (`left`, `corner`, `row`, `connect`,
`slope` …), leere und solche, die nicht bis zum Boden reichen, und Looks für andere Gegenden (`fr`,
`south`). Im Repository stehen nur Kürzel, Namen von Variante und Looks, Art, Land und Maße, keine
Spieldateien. Nur Grundspiel-Länder (de, at, ch, be/lux, nl, uk, cz) und Grundspielmodelle ohne Land
(amerikanische, mit ATS geteilte nur als Hallen, Silos und Tanks; die Gewächshaus-Module der gemeinsamen
Bibliothek als Gewächshäuser); DLC-Modelle, Sprites, Ruinen,
Schilder, Wahrzeichen, Leuchttürme, Eckhäuser u. Ä. bleiben weg.

Grenzen:
- Für Einzelgaragen und sehr kleine Schuppen hat das Grundspiel kein Modell: Sie bekommen einen verkleinerten Schuppen oder fehlen
  unter etwa 4,7 × 3,3 m (im Testgebiet haben 126 von 1560 Gebäuden kein Modell).
- Welche lokale Achse die Vorderseite eines SCS-Modells ist, ist ungeprüft (Katalog: `front`, `"-z"`
  angenommen; `"+z"` dreht alle Gebäude um).
- Häuser, Wohnblocks, Schuppen und Hallen ab 90 m², die ihr Rechteck zu weniger als 78 % füllen, werden bis zu drei Rechtecke ab 6 m
  Breite: Der Hof und was darin steht, bleibt frei. Überdecken sich die Rechtecke zweier Gebäude um mehr als 2 m², wird eins an dieser
  Seite gekürzt (höchstens 40 %). Andere Formen, Dachform, Farbe und Material aus OSM werden nicht nachgebildet; manche
  SCS-Modelle sind deutlich höher als Häuser im Dorf (z. B. `village_close_03_de` mit 15,5 m).

## Wälder und Bäume

Wälder (`landuse=forest`, `natural=wood`, `landcover=trees`, auch Multipolygone mit Lichtungen),
Baumreihen (`natural=tree_row`) und Einzelbäume (`natural=tree`) kommen ins Zwischenformat (`forests[]`,
`tree_rows[]`, `trees[]`, dazu `forest_near_m`), soweit sie höchstens `forests.near_m` (300 m) neben einer
Straße der Karte liegen (Gleise zählen nicht) – Wälder auch, wenn eine Straße der Karte durch sie führt.
Umrisse werden auf 5 m vereinfacht, Wälder unter 500 m² entfallen; zu unvollständigen Relationen am Rand der Datei siehe Ablauf, Schritt 1.
Blattwerk aus `leaf_type`
(`broadleaved`, `needleleaved`, `mixed`, `leafless`); fehlt es, aus der Gattung (`genus`) bzw.
`leaf_cycle=evergreen`, sonst Mischwald (Wald) bzw. Laubbaum (Baum).

Der Writer stellt Wälder als Waldwände dar, das Innere bleibt leer. Wände stehen
- an Waldrändern (auch um Lichtungen) bis 300 m neben den Straßen der Karte,
- beiderseits jeder Straße der Karte, die durch einen Wald führt – dort, wo der Waldrand weiter als
  gut 24 m entfernt ist (sonst steht die Wand am Waldrand).

Eine Wand sind fünf parallele Reihen 3D-Bäume aus Vegetationskurven des Grundspiels, 1,5 bis 18,5 m vom
Rand: vorn Unterholz („BI N - roadside forest undergrowth“), dahinter nach Blattwerk Fichte und Tanne
(„BI spruce school tall“, „silver firs 1 tall“), Buche, Birke und Ahorn („beech trees tall alley“, „BI N -
roadside forest medium“, „slim birches“), Mischwald (Birke/Lärche/Fichte, Buche, Fichte) bzw. bei
`leafless` halbtrockene junge Bäume („sparse young trees semidry“). Jede Reihe ist eine Kette von
Curve-Items; ihre Knoten liegen auf dem Gelände, ein Stück ist höchstens 60 m lang und so kurz, dass die
Linie zwischen den Knoten höchstens 0,3 m über bzw. 1 m unter dem Gelände liegt. Frei bleiben 6 m neben
Fahrbahnen (4 m neben Wegen), 12 m um Prefab-Spuren und 4 m um Gebäude. Baumreihen werden als eine Reihe
gesetzt (Buche, Fichte oder Mischung).

Einzelbäume werden Baummodelle des Grundspiels (vermessen aus den Spieldateien): Buche (13,4 m hoch, für
`genus=Fagus`/`Carpinus`), Eiche (19,6 m, `Quercus`), großer Laubbaum (29,3 m), Tanne (28 m, Nadelbaum)
und abgestorbene Stämme (7,8 bzw. 4,5 m, `leafless`). Mit `height` das Modell, dessen Höhe am besten passt,
auf die Höhe skaliert (0,6–1,4); ohne Angaben Buche oder Eiche nach OSM-ID, ±15 % Größe, Drehung nach
OSM-ID. Der Stamm steht mindestens 1,5 m neben der Fahrbahn, und die Krone ragt höchstens 2 m über eine
Fahrbahn (Wege ausgenommen); nicht auf Prefab-Spuren (6 m) und nicht in Gebäuden. Steht ein Baum im Weg,
wird er so wenig wie möglich verschoben (bis 10 m), bei gleichem Weg lieber mit seinem Modell als mit
kleinerer Krone (Buche statt Eiche); reicht das nicht, fällt er weg. `OSM2ETS_NO_FORESTS=1` schaltet Wälder, Baumreihen,
Einzelbäume und Obstbäume ab.

**Obstwiesen** (`landuse=orchard`, aus `landcover[]`, wie die Wälder bis 300 m neben der Strecke):
Apfelbäume des Grundspiels (`model.dlc_fr_314`/`315`, Vegetationsmodelle „appletree 01/02 fr“ – die
Dateien liegen trotz des Namens in `base.scs`; 5,9 und 6,4 m hoch, Kronen etwa 8,5 × 6,8 und 5,0 × 4,5 m) in
Reihen entlang der Längsseite der Fläche, 10 m Abstand in der Reihe und 12 m zwischen den Reihen (das
SCS-Gebäudeschema „apple trees 01 fr“ nimmt 12 m), bis ±1,5 m versetzt, Stamm mindestens 2 m innerhalb der
Fläche, Größe 0,85–1,1, zufällig gedreht. Passt die Krone nicht (Straße, Gebäude), wird der kleinere Baum
versucht, sonst fällt er weg. Einzelbäume mit `genus=Malus/Pyrus` werden ebenfalls Apfelbäume; andere
Laubbäume vertreten Apfelbäume nie.

Grenzen: Ob die Bäume einer Kurve im Spiel auf dem Gelände stehen oder der Kurvenlinie folgen, ist
ungeprüft. Wälder weiter als 300 m von der Strecke fehlen (keine Fern-Waldwände; die Fernwand-Modelle
des Grundspiels sind flache, 19–29 m hohe Wände entlang der Kurvenlinie).

## Geländematerial (Gras)

Das ganze Gelände – Füllgelände, Straßengelände, Gelände der Prefabs – bekommt das Material „grass ger
main“ (`terrain_mat.34`; vorher TruckLibs Vorgabe „dirt“); darauf wächst die deutsche Detailvegetation des
Spiels (Grasbüschel, Blumen). Flächen der Bodenbedeckung aus OSM (`landcover[]`, ganze Datei, Umrisse auf
3 m vereinfacht, unter 100 m² weggelassen – `landcover` im Profil) färben die Quads darin anders ein:

| Art | OSM | Material |
|---|---|---|
| `lawn` | `landuse=grass/village_green/greenery/recreation_ground`, `landcover=grass`, `leisure=park/garden/golf_course`, `leisure=pitch` (Rasen/ohne `surface`) | „grass green main“ (82) |
| `meadow` | `landuse=meadow`, `natural=grassland` | „grass flowers main“ (77) |
| `orchard` | `landuse=orchard` | „grass flowers main“ (77), Apfelbäume siehe „Wälder und Bäume“ |
| `farmland` | `landuse=farmland` | Feldmaterial, siehe unten |
| `farmyard` | `landuse=farmyard` | „generic dirt gravel 01“ (`share_516`) |
| `vineyard` | `landuse=vineyard` | „grassland grass rows 01 01“ (`share_288`) |
| `nursery` | `landuse=plant_nursery` | „agricultural soil grass rows 01“ (`share_331`) |
| `greenhouse` | `landuse=greenhouse_horticulture` | „generic gravel 01 01“ (`share_37`); Gewächshäuser siehe „Gebäude“ |
| `heath` | `natural=heath` | „grass droughty main“ (80) |
| `scrub` | `natural=scrub` | „dirty grass“ (24) |
| `bare` | `landuse=quarry/landfill/construction/brownfield`, `natural=bare_rock/scree/sand` | „dirt“ (0) |

**Äcker**: jede `landuse=farmland`-Fläche bekommt ein Bild aus den „agricultural …“-Materialien der
gemeinsamen SCS-Materialbibliothek (`terrain_material.base_share.sii`): Weizen grün, jung, reif, Stoppeln,
Mais, Raps, grünes Feld, gepflügt, Reihenkultur. `crop=*` aus OSM entscheidet, wo angegeben (Getreide →
eines der Weizenbilder, Mais, Raps, Kartoffeln/Rüben/Gemüse → Reihenkultur, Gras/Klee → grünes Feld), sonst
wählt die OSM-Kennung gewichtet und reproduzierbar. Äcker bis 80 m neben einer Straße der Karte bekommen die
nahe Variante, bis 300 m „mid“, darüber „far“. Furchen und Pflanzreihen (Äcker, Obst- und Rebanlagen,
Baumschulen) folgen der Längsseite der Fläche: die Python-Seite schreibt `angle` (kleinstes umschließendes
Rechteck), der Writer dreht das Material je Geländeseite gegen die Richtung der Straße bzw. des Streifens,
in 15°-Schritten. (Frühere Versionen sagten, Feldtexturen gebe es nur in DLCs – falsch: die alten
Feldmaterialien heißen `dlc_fr_…`, die gemeinsame Bibliothek hat eigene.)

Je Quad zählt seine Mitte; in Überschneidungen gilt die kleinere Fläche, schon bemalte Quads (Stein unter
Brücken, Grund im Wasser) bleiben. `OSM2ETS_NO_LANDCOVER=1` lässt alles beim alten Material. Ungeprüft: das
Aussehen der gewählten Materialien, dass die gemeinsamen „agricultural“-Materialien ohne DLCs vorhanden sind,
die Richtung der Materialdrehung (`OSM2ETS_FIELD_ROT_SIGN=-1` dreht andersherum, `OSM2ETS_FIELD_ROT_OFFSET=90`
legt die Reihen quer) und die Reihenfolge der Quads (Spalte für Spalte, je Spalte die Reihen nach außen –
aus der SCS-Karte abgeleitet wie für das Steinmaterial unter Brücken). Die erste Reihe des Straßengeländes
am Fahrbahnrand bleibt beim Grundmaterial.

## Tempolimits

OSM `maxspeed`, `maxspeed:forward`, `maxspeed:backward` (Richtungswerte gehen vor) werden je Fahrtrichtung
gelesen (Zwischenformat: `speed_forward`/`speed_backward` je Lauf). `none` sowie die Regelgeschwindigkeit
außerorts/Autobahn (`DE:rural`, `DE:motorway`, auch als `source:maxspeed`/`maxspeed:type`) zählen als „keine
Begrenzung“ (im Spiel gilt dann die Regelgeschwindigkeit des Landes); `DE:urban` = 50, `DE:zone30` = 30;
`walk`, `signals`, mehrere Werte = unbekannt. Gleise bekommen keine Werte.

Das Spiel setzt Tempolimits über Schilder, deren Modell eine Verkehrsregel trägt (`traffic_rule.limit_NN`,
`limit_end`). Der Writer setzt deutsche Schilder (Tabelle `speed_limits` in `mapping.jsonc`) an jedem Wechsel
und nach jedem Prefab bzw. am Straßenanfang erneut (Annahme: ungeprüft, ob das Spiel Begrenzungen an
Kreuzungen zurücksetzt); Ende-Schild („no limits de“) nur, wenn davor eine Zahl galt. Lage wie in der SCS-Karte:
rechts, 0,8 m außerhalb des Modellrands, Drehung = Fahrtrichtung; Richtungsfahrbahnen ab 2 Spuren auch links.
Nicht auf Brücken, Fahrbahnen oder in Prefabs (dann bis 40 m weiter). 110 km/h: kein deutsches Modell.
Ortstafeln: OSM-Knoten mit `traffic_sign=city_limit` (auch `DE:310`) werden auf die nächste Straße der Karte
(bis 25 m) gelegt – liegt der Knoten in OSM auf Straßen, nur auf deren Stücke (sonst fing eine nahe
Landstraße die Tafel einer Nebenstraße, die nicht in der Karte ist). Ortsanfang ist die einzige am Punkt beginnende Fahrt mit einer Begrenzung bis 50 km/h (an
Kreuzungen die richtige Straße), sonst die Gegenrichtung der einzigen mit außerorts-Wert, sonst die ins Wohngebiet
führende (`landuse=residential`, auch aus unvollständigen Multipolygonen am Ausschnittsrand – kleinster
mittlerer Abstand der Punkte 30–120 m voraus zum Wohngebiet, höchstens 20 m, Gegenrichtung mindestens 10 m mehr), sonst – steht die Tafel in einer bebauten Fläche (`landuse=residential/commercial/retail/industrial`) –
die Fahrt mit dem längeren Weg bis zu deren Rand (kürzerer Weg = Ortsausgang, mindestens 30 m Unterschied).
Steht die Tafel in einem Kreuzungs-Prefab, zählen die Fahrten, die das Prefab verlassen, sonst die zum Ort (`place`-Knoten gleichen Namens) weisende; Ortsende die Gegenrichtung; sonst „unklar“, dann keine Tafel.
Ein Übergangs-Prefab mit zwei Knoten (Spurwechsel) zählt als durchlaufende Straße: Die Tafel steht davor, „innerorts“ beginnt mit dem
Prefab, ein anderes Tempolimit dahinter gilt gleich ab seinem Ende (Schild mindestens 4 m neben der Ortstafel).
Modelle „city 90x60 de enter/exit“ mit `traffic_rule.city_start`/`city_end`. Ein Tempolimit-Schild entfällt
nur, wenn sein Abschnitt an der Tafel beginnt (bis 10 m: OSM teilt den Weg oft am Kreuzungsknoten neben dem
Tafel-Knoten) und dort 50 (Ortsanfang) bzw. 100/keine Begrenzung (Ortsende) gemappt ist – sonst bleibt es.

Innerorts: Die Ortstafel allein schaltet das Spiel nicht auf „innerorts“ (getestet: dahinter weiter 60 für
Lkw). Wie in der SCS-Karte legt osm2ets deshalb Verkehrsflächen mit einer Regel `[context][urban]`
(`village_area`, für `place=town/city` `city_area`, ab 500 000 Einwohnern `city_xl_area`) über die Straßen
zwischen den Ortstafeln: vom Ortsanfang über das Straßennetz (auch durch Prefabs) bis zu den nächsten
Ortstafeln, nicht auf Autobahnen/Kraftfahrstraßen, Wege ohne Kfz-Verkehr und Straßen mit außerorts-Werten
(0 oder ab 70 km/h), höchstens 8 km weit. Flächen: Streifen um die Straßenmodelle, Hülle um die Prefabs. Dort
gilt die Regelgeschwindigkeit innerorts des Spiels; 50er-Schilder entfallen, außer nach einer anderen
Begrenzung (z. B. Ende einer 30-Zone).

Lage und Beschriftung: Liegt der Tafel-Knoten auf einer OSM-Straße, bleibt er Scheitel der Straßenlinie – an der
Tafel beginnt im Spiel ein neues Straßenstück. Die Verkehrsflächen reichen 2 m darüber hinaus (im Spiel zählte
ein Stück erst, wenn es ganz in der Fläche liegt; in der SCS-Karte liegt der Rand ebenso einige Meter vor der
Tafel). Ortsname über die Schildvorlagen der SCS-Karte (`sign_templ.694` „de_city_small“, `695`
„de_city_small_exit“, Tafel `sign_board.148`), Textfelder belegt wie dort; Schriftgröße nach Namenslänge
(geschätzt), lange Namen in der schmalen Schrift oder zweizeilig. Name aus `name` der Tafel, ohne Namen (oder mit Ziffern, z. B.
„U 47 (A 70)“) der nächste Ort (`place`, bis 3 km) auf der Ortsseite. Im Spiel ist die Beschriftung noch nicht geprüft; ohne sie: die beiden
`city_…_template` in `mapping.jsonc` weglassen (oder `OSM2ETS_NO_SIGN_BOARDS=1`, dann fehlen auch die Wegweiser).

Schilder stehen auf dem fertigen Gelände (`Ground.cs`): bis 1,2 m unter und 1,5 m über der Fahrbahn folgen sie dem Boden (bis 2,4 m
darunter stehen sie 1,2 m tiefer als die Fahrbahn), an höheren Böschungen bleiben sie auf Fahrbahnhöhe. Gesucht wird zuerst eine Stelle, an der der Boden höchstens 0,6 m abweicht (aus: `OSM2ETS_NO_SIGN_GROUND=1`)
und unter und bis 5 m vor einer Tafel mindestens 0,35 m tiefer liegt als ihre Unterkante. Gibt es im Suchbereich keine, wird der Hang dort so weit
abgesenkt (aus: `OSM2ETS_NO_SIGN_NICHES=1`). Den Platz neben Fahrbahnen prüft der Writer auf der gebauten Kurve (`RoadBands.cs`).

## Fahrbahnmarkierungen

**Linien:** Die Straßenvorlagen haben je Markierung eine Variante; ohne Angabe nimmt das Spiel die erste, bei `ger1` eine überall durchgezogene
Mittellinie. `markings` in `mapping.jsonc` wählt sie nach OSM und Lage (`Markings.cs`):

| Fall | `ger1` |
|---|---|
| `lane_markings=no`; ohne Angabe Wohn-, Gemeinde- und Service-Straßen ohne `lanes` ≥ 2 | `no_lanes`: keine Markierung |
| `overtaking=no` | `single_de`: durchgezogene Mittellinie |
| innerorts (in oder bis 20 m neben Wohn-, Gewerbe- und Industrieflächen) | `city_de`: Mittellinie ohne Randlinien |
| außerorts | `broken_de`: unterbrochene Mittellinie, Randlinien |
| außerorts auf den letzten rund 45 m vor einer Kreuzung | `warn_de`: Warnlinie |

Mehrstreifige Vorlagen (`ger24`, `ger25`, `ger26`, `ger29`) kennen nur „innerorts“ und „ohne“. Autobahnen und Rampen bleiben, wie sie sind. Die Varianten sind
die, die auch die deutschen Straßen der SCS-Karte tragen.

**Richtungspfeile** (`TurnArrows.cs`) nach `turn:lanes` (auch `:forward`, `:backward`): vor jedem Arm eines Kreuzungs-Prefabs, auf dem ein solcher Weg liegt, der
erste 6 m davor, höchstens drei hintereinander im Abstand von 22 m, in der Mitte des Fahrstreifens (`turn_arrows` in `mapping.jsonc`, an den Pfeilen der
SCS-Karte nachgemessen). Nur wo die Straße der Karte in dieser Richtung so viele Fahrstreifen hat wie der OSM-Weg; das Protokoll nennt die übrigen Arme.
Aus: `OSM2ETS_NO_TURN_ARROWS=1`.

## Objekte an der Straße

`StreetItems.cs` setzt kleine Objekte aus OSM, die höchstens 60 m neben einer Straße der Karte stehen (`street_items` in `mapping.jsonc`):

| OSM | Modell |
|---|---|
| `highway=bus_stop` | Haltestellenschild; mit `shelter=yes` oder eigenem `amenity=shelter` (`shelter_type=public_transport`, bis 30 m) ein Wartehäuschen |
| `highway=street_lamp` | deutsche Straßenlaterne `lamp_01_ger` |
| `amenity=post_box` | gelber Briefkasten; ein deutscher fehlt im Spiel, es ist der französische |
| `amenity=recycling` | nebeneinander je Wertstoff (`recycling:*=yes`) ein Behälter: Glas im großen Container, der Rest in Tonnen; ohne Angabe ein Glascontainer. Keine Wertstoffhöfe |
| `emergency=fire_hydrant` | Überflurhydrant; `underground`, `wall`, `pipe` und `pond` entfallen, davon sieht man nichts oder kein passendes Modell |
| `emergency=phone` | orange Notrufsäule |

Sie stehen, wo sie in OSM stehen, und blicken wie in den deutschen Sektoren der SCS-Karte zur nächsten Straße oder den Fahrern entgegen; `direction` geht vor.
Die Straßen der Karte sind oft breiter als in Wirklichkeit: Was auf der Fahrbahn stünde, rückt höchstens 9 m an ihren Rand, auch neben Kreuzungen. Findet sich
dort kein Platz (Haus, Firmen-Depot), entfällt es. Das Protokoll zählt gesetzte und weggelassene; `OSM2ETS_ITEMDBG=1` nennt jedes einzeln. Aus:
`OSM2ETS_NO_STREET_ITEMS=1`.

## Bahnsteige

`Platforms.cs` baut `railway=platform` neben den Gleisen der Karte (`platforms` in `mapping.jsonc`). Ein passendes fertiges Modell hat das Grundspiel nicht (nur ein Dach
auf Säulen und italienische Bahnsteige mit Dach auf ganzer Länge); wie an Bahnhöfen der SCS-Karte liegen deshalb gestreckte Bordstein-Kurven übereinander: oben
`blkw_14006` mit heller Kante, darunter `blkw_14004` bis in den Boden, höchstens vier Lagen. Breite und Länge kommen aus OSM. Die Kante folgt dem gebauten Gleis,
1,7 m neben dessen Mitte; liegt der Bahnsteig in OSM weiter als 3 m daneben, gilt der Abstand aus OSM. Liegt auf der anderen Seite auch ein Gleis, reicht er bis dorthin. Höhe:
`height=*`, sonst 0,55 m über der Schiene. Neben Straßen wird er schmaler, wo ein Fußweg der Karte das Gleis quert, bleibt eine Lücke. Gebäude, Bäume und Gelände halten Abstand.

Belag nach `surface=*` (`platforms.surfaces`), ohne Angabe Pflaster. Ausstattung nach den OSM-Merkmalen des Bahnsteigs: `shelter=yes` ein Wartehäuschen, `bench=yes` alle 60 m eine Bank, `bin=yes` daneben je ein Abfalleimer, `lit=yes` alle 25 m eine Lampe
(außer dort sind schon Laternen gemappt). Das Häuschen steht in der Ausbuchtung des Umrisses; hat ein schmaler Bahnsteig keine, bekommt er dahinter eine. Breiten sind je Bahnsteig
gleichbleibend, Enden senkrecht. Fußwege, die an ihm enden, führen bis an ihn heran (von vorn auf die Mitte seines Endes, von der Seite an die Hinterkante) und
steigen davor auf seine Höhe, mit 8 % Neigung, wo der Weg lang genug ist (`Platforms.Reach`). Das Protokoll nennt weggelassene; `OSM2ETS_PLATFORMDBG=1` nennt jedes Stück. Aus: `OSM2ETS_NO_PLATFORMS=1`.

## Mauern

`Walls.cs` baut `barrier=wall` als Kurven auf dem fertigen Gelände (`walls` in `mapping.jsonc`): `wall=noise_barrier` als Lärmschutzwand, ebenso Mauern ohne
`wall=*`, die mindestens 50 m lang sind und zu 70 % höchstens 40 m neben einer Autobahn oder Kraftfahrstraße herlaufen; `material=concrete` als Betonmauer, alles
andere als Steinmauer. Modelle nur nach ihren Namen gewählt, `look` je Modell (Standard `default`; die Steinmauer kennt nur `light` und `dark`); `height` wird gelesen, aber nicht umgesetzt. Steht die Mauer zu nah an einer Straße der Karte, rückt
sie bis 6 m an den Rand. Offen bleibt sie, wo eine Straße sie kreuzt, in Häusern, neben Brücken mit tiefer liegendem Boden und an Böschungen über 70 %. Weiter als
60 m (Lärmschutz 150 m) von jeder Straße und auf Brücken (`layer` > 0) entfällt sie. Aus: `OSM2ETS_NO_WALLS=1`.

Stützmauern (`barrier=retaining_wall`, rechts der Linie tiefer) stehen auf dem tieferen Boden und sind 1 oder 2 m hoch, je nach Geländestufe der Karte
(`retaining_1m`, `retaining_2m`; `height` = Modellhöhe nach dem Namen der Variante). Bei höheren Stufen kommen bis zu vier Reihen übereinander. Das Gelände selbst ändern
sie nicht.

## Zäune, Tore und Schranken

Zäune (`barrier=fence`) baut `Walls.cs` nach denselben Regeln wie Mauern: `fence_type=wood|split_rail` als Holzzaun, alles andere als grünen Drahtzaun. Offen bleiben sie
auch an Toren (2,5 m beiderseits), auf Firmenhöfen und Stellplätzen und weiter als 150 m von jeder Straße.

`Gates.cs` setzt `barrier=gate` und `barrier=lift_gate` (`gates` in `mapping.jsonc`) quer über die Straße der Karte, die höchstens 3 m entfernt ist; im Zaun auch über eine,
die ihn bis 12 m daneben kreuzt, sonst in den Zaun selbst. Geschlossen stehen sie nur, wo man nicht fahren kann: auf Straßen, die nur zu sehen sind, auf gesperrten Straßen und in Zäunen. Auf befahrbaren Straßen
und auf gesperrten oder nur sichtbaren, über die man in beide Richtungen bis zu einer Autobahn durchkommt (dort steht auch kein Dead End), stehen sie offen: die Schranke rechts neben der Fahrbahn, das Tor als dauerhaft offenes Schiebetor (Gate-Item `sld_01`,
`gate_open` in `mapping.jsonc`), nach rechts aufgeschoben oder, wenn dort kein Platz ist, nach links; ohne 20 m Platz auf einer Seite steht dort
ein 6 m breites Drehtor (`rot_01`, `gate_open_narrow`), und passt auch das nicht, keins. Aus einer Kreuzungsfläche rückt ein Tor auf der Straße bis 12 m heraus; Fußwege und Firmenhöfe bleiben frei. Mannshohe Drehkreuze (`barrier=full-height_turnstile`) stehen nur im Zaun oder auf einem Fußweg; der Zaun reicht
bis 1 m heran. Die Modelle sind nach
ihren Namen gewählt, Breite und Vorderseite nicht gemessen, bis auf die Durchfahrt des Schiebetors (10 m) nach seinen Plätzen in der SCS-Karte. Aus: `OSM2ETS_NO_GATES=1`.

## Sportplätze, Landeplätze und Laderampen

`Pitches.cs` setzt auf jeden Fußballplatz und Hubschrauberlandeplatz aus OSM nahe der Strecke ein Modell (`pitches` in `mapping.jsonc`): von zwei Fußballplätzen
den, der besser auf die Fläche passt, gestreckt in seinen Grenzen. Neben einer Straße oder einem Depot schrumpft er höchstens auf 70 %, sonst entfällt er, ebenso
auf zu steilem Gelände. Der Boden darunter wird eben; Gebäude, Bäume und Parkplätze halten Abstand. Die Maße der Fußballplätze sind nur aus der Karte von
SCS abgelesen (50 Stück), nicht am Modell gemessen. An einer Laderampe steht ein abgestellter Auflieger mit dem Heck an der Wand des Gebäudemodells, wenn das Gebäude in
der Karte steht und der Platz davor frei ist. Aus: `OSM2ETS_NO_PITCHES=1`.

## Schilder an Kreuzungen und Ausfahrten

Modelle in `mapping.jsonc` (`signs`), Texttafeln mit den Vorlagen aus `/def/sign/templates.sii` (`SignBoards.cs`). Lage, Drehung und Belegung der
Textfelder sind an den deutschen Sektoren der SCS-Karte gemessen; TruckLib schreibt solche Schilder byte-gleich (geprüft an 3189 deutschen
Tafeln). Im Spiel sind sie noch nicht geprüft.

- **Vorfahrt achten/Stopp:** aus `highway=give_way|stop` (`direction=forward|backward`, sonst die Richtung der Einbahnstraße) am Arm der
  Kreuzung, auf den der Knoten zuführt (bis 30 m), sonst keines. Wer dort Vorfahrt hat, bekommt
  „Vorfahrtstraße“ (Zeichen 306): innerorts (bis 50 km/h, Wohnstraßen) 10 m vor der Kreuzung, außerorts gleich dahinter. „Vorfahrt“ (Zeichen 301)
  steht nur, wo OSM `traffic_sign=DE:301` hat; auf dieser Zufahrt entfällt Zeichen 306. Mit `"derive": true` unter `signs` in `mapping.jsonc` kommen Schilder nach der Straßenklasse dazu, wo OSM nichts
  sagt: an Straßen, die in eine höhere ab `tertiary` münden, an Rampen und Einfahrten der Autobahn – außer das Prefab gibt dem Arm Vorfahrt.
- **Einfahrt verboten** beiderseits am Ende von Einbahnstraßen, **Autobahn/Ende der Autobahn** an Anschlussstellen.
- **Durchfahrtshöhe** (Zeichen 265) vor Brücken, deren untere Straße `maxheight` unter 4,5 m hat: rechts, 8 m davor, je Richtung
  eins; bei Brücken dicht hintereinander nur vor der ersten. Liegt direkt an der Brücke eine Kreuzung, steht es dahinter am
  Rand der Brücke, sonst davor an der Straße, die geradeaus hineinführt. Findet sich gar kein Platz, nennt das Protokoll die Stelle. Das Spiel hat kein
  solches Schild mit Zahl. Der Writer rechnet deshalb Modell und Bild selbst und legt sie neben die Karte ins Mod:
  `model/osm2ets/max_height_38.*` (je Höhe, abgerundet auf 10 cm) und `def/world/sign.osm2ets.sii`. **Beides gehört mit ins Mod**, sonst
  fehlt das Schild. Einstellung `signs.max_height` (Vorsilbe der Namen; weglassen oder `null` = keine).
- **Ausfahrten** (`highway=motorway_junction` und jede andere abzweigende Rampe): Ankündigung mit Nummer und Name 1000 m, an Kreuzen und
  Dreiecken auch 2000 m vorher, Vorwegweiser 500 m, Baken 300/200/100 m, Wegweiser am Beginn des Ausfahrtstreifens, „Ausfahrt“ auf der
  Trenninsel, sobald sie die 3,8 m breite Tafel samt Abstand fasst (5,2 m, höchstens 100 m hinter der Gabelung, sonst an der breitesten Stelle). Gabelt sich eine Rampe oder endet die Autobahn, stehen dort zwei Tafeln. Rastplätze: P (und WC) mit Name. Entfernungen zählen
  ab dem Beginn des Ausfahrtstreifens und stehen gerundet auf der Tafel; hat OSM auf der Zufahrt einen Wegweiser
  (`traffic_sign=destination`), steht die Tafel dort.
- **Wegweiser** nach `destination`, `destination:ref`, `:colour`, `:symbol`, `:lanes`, je Richtung und aus Relationen `destination_sign`: Pfeile an
  der abgewandten Ecke der Einmündung, gegenüber endenden Straßen eine Tafel, vor Einmündungen zur Autobahn ein Vorwegweiser. Nummern nur von
  Autobahnen und Bundesstraßen. Relationen mit `distance` werden Entfernungstafeln (das weiteste und die zwei nächsten Ziele).
- Passt ein Name selbst in der schmalen Schrift nicht, entfällt die Tafel. Die Breite der Spielschrift ist geschätzt (an den Tafeln der SCS-Karte
  geeicht).

Aus: `OSM2ETS_NO_SIGNS=1` (alle), `OSM2ETS_NO_SIGN_BOARDS=1` (nur Tafeln mit Text, auch Ortsnamen). `OSM2ETS_SIGNDBG=1` protokolliert die Zuordnung.

## Städtenamen (Weltkarte)

Je Ort (OSM `place=city/town/village` mit Namen, zu dem eine Firma, Garage oder Tankstelle der Karte gehört, dessen Ortstafel an einer befahrbaren Straße steht oder bis 400 m neben dem eine liegt, bei größeren Orten bis
10 m × √Einwohner; eine Autobahn, die nur vorbeiführt, zählt nicht; Weiler und Ortsteile mit Ortstafel zählen als Dorf) setzt der Writer
eine Stadtfläche (CityArea, „auf der Karte anzeigen“) und schreibt eine eigene Stadt-Definition nach
`def/city.<kartenname>.sii` (Standard: `../def` neben dem `--out`-Ordner, sonst `--def-out`). Orte, die nur über
ihre Ortstafeln bekannt sind (`place`-Knoten außerhalb des Ausschnitts), bekommen die Mitte ihres Gebiets
„innerorts“. Aufbau der Definition wie die kleinsten SCS-Städte (`/def/city/*.sui`, z. B. almaraz.sui): Name,
Land, Einwohner, Beschriftungsversatz; Token `o2_…` (Umlaute umschrieben), damit keine SCS-Stadt überschrieben
wird. Weiler (`hamlet`) bekommen keinen Namen. Der Ordner `def/` gehört in den Mod-Ordner neben `map/`.

Liegen die Modelle (`.pmd`) in `--prefab-dir` oder `--game` vor, prüft der Writer Look und Variante jedes gesetzten Prefabs und warnt vor Namen, die es
im Modell nicht gibt (im Editor „Unknown look name …“).

Heißt der `--out`-Ordner `map`, legt der Writer daneben auch `manifest.sii`, `mod_description.txt` und `LIESMICH.txt` an, damit das
Spiel den Ordner (oder das ZIP daraus) im Mod-Manager als Mod führt. Vorhandene Dateien bleiben unverändert; `--mod-version v12` setzt
die angezeigte Version (Vorgabe 1.0). Beim Packen den ganzen Inhalt des Ordners nehmen, `manifest.sii` liegt ganz oben.

## Wasser

Wasserflächen aus OSM kommen ins Zwischenformat (`water[]`, ganze Datei, Umrisse auf 1,5 m vereinfacht,
unter 20 m² weggelassen – `water` im Profil):

| Art | OSM | Wasserfarbe (`terrain_color.water.sii`) | Grund |
|---|---|---|---|
| `pond`, `basin`, `water` | `natural=water` + `water=pond/basin`, `landuse=basin`, `natural=water` ohne (bekanntes) `water=*` | „green_02 01m“ | „muddy ground“ (20) |
| `lake`, `reservoir`, `lock` | `water=lake/oxbow/reservoir/lock`, `landuse=reservoir` | „green_01 05m“ | „muddy ground“ |
| `wastewater` | `water=wastewater` | „brown_01 01m“ | „muddy ground“ |
| `river` | `water=river/stream/canal/ditch/drain`, `waterway=riverbank` | „green_02 01m“, Material mit kleinen Wellen | „riverbed wet 01 sandy soil 01“ |
| `pool` | `leisure=swimming_pool` (nicht `indoor=yes`, `covered=yes`, `location=indoor/roof/underground`) | „blue_01 05m“ | „artificial tiles 01“ |
| `kneipp` | `amenity=kneipp_water_cure` | „clear_01 05m“ | „pebble stones“ (29) |

Der Writer (`Water.cs`) baut jede Fläche so:

* **Wasserspiegel**: 0,15 m unter dem tiefsten Uferpunkt (Geländeraster alle 2 m entlang des Umrisses,
  samt Böschungen neben Prefabs); Straßen (ohne Brücken/Tunnel) bis Fahrbahnrand + 12 m vom Ufer zählen mit
  ihrer Fahrbahnhöhe − 0,5 m, damit kein Wasser über einer Straße liegt. Flussflächen nehmen je Ort den
  tiefsten Uferpunkt im Umkreis von 150 m.
* **Grund**: jede Rasterhöhe wird nachbearbeitet wie die Gebäudeflächen: innen fällt sie von 0,35 m über
  dem Spiegel mit der Böschungsneigung der Art (0,35, Abwasser 0,8, Schwimm-/Kneippbecken 2) bis auf die Tiefe (Teiche
  1,2–4 m nach Größe, Seen +1 m, Schwimmbecken 1,6 m, Kneippbecken 0,5 m); außen bis zum Überstand der
  Wasserstreifen mindestens Ufer-Höhe, höheres Gelände zum Ufer hin geneigt (Neigung 0,5, über 8 m
  ausklingend). Prefab-Böschungen und Unterführungen gelten danach weiter. Kanten, an denen zwei Flächen
  aneinanderstoßen, sind kein Ufer.
* **Wasseroberfläche**: ebene Terrain-Streifen in Ost-West-Richtung, 4 m breit (1 m neben anderem Wasser
  näher als 6 m – Dämme zwischen Fischweihern), je Streifen so lang, wie die Fläche darin reicht; Material
  „transparent water calm 01“ (`wtr_tran_15`), Farbe = Palette/Sichttiefe/Schaum wie in
  `terrain_color.water.sii`, ohne Kollision und Detailvegetation.
* **Uferform**: um jede Fläche (Rechteck + 3 m) feine Reihen im Füllgelände (quer 1 m, längs 4 m, 2 m bei
  kleinen Becken, Schwimmbecken und Teichen neben anderem Wasser); Straßengelände endet 7 m vor dem Ufer
  (mindestens 3 m breit) – seine Reihen werden nach außen 6–10 m breit. Quads im Wasser bekommen das
  Material des Grunds, Quads bis 1,5 m außerhalb keine Detailvegetation; Bäume bleiben 1–2 m vom Wasser weg.
  Die feinen Reihen am Wasser werden ohne die Höhenprüfung der übrigen Füllstücke (Mittellinie linear auf
  ±0,4 m) zusammengefasst: ihre Form geben die Höhenpunkte aller Zeilen vor, auch der Mittellinie. Mit der
  Prüfung zerfiel jede Reihe an jedem Ufer und jeder Rinne in mehrere Stücke (`OSM2ETS_FILL_WATERLINEAR=1`
  stellt sie wieder an).

Testgebiet Bayreuth-Nord: 257 von 273 Flächen (16 außerhalb des Geländerasters), 3286 Wasserstreifen,
35 ha; die Karte wächst von 84 auf 96 MB (Füllgelände 31 900 → 39 900 Stücke; ohne die Höhenprüfung in den
feinen Reihen 93 MB). Offline gegen das
geschriebene Gelände geprüft: außerhalb der OSM-Umrisse sichtbares Wasser 342 m² (Nähte unter 1 m am Ufer),
11 m der 36,6 km Wasserkante enden über Gelände, das mehr als 5 cm unter dem Spiegel liegt; rund 5 % der
Flächen bleiben trocken (Ufer etwas innerhalb des Umrisses, z. B. an Straßen auf einem Damm direkt am
Becken). `OSM2ETS_NO_WATER=1` schaltet Wasser ab. Ungeprüft: dass SCS Wasser so baut (ebenes Gelände mit
Wassermaterial), die Farbcodierung (Alpha 0 wie in Editor-Karten), Tiefen und Materialien; fließendes
Wasser hat keine Strömungsrichtung (die Streifen laufen Ost-West).

### Wasserläufe

Flüsse, Kanäle, Bäche und Gräben, die als Linie erfasst sind, kommen ins Zwischenformat (`waterways[]` mit
`osm`, `kind`, `name`, `width` in m, `points` [x, z] in Wegrichtung; auf 0,5 m vereinfacht – `water.waterways`
im Profil, `kinds` wählt die Arten):

| Art | OSM | Breite ohne `width=*` | Wasser (Material) | Grund |
|---|---|---|---|---|
| `river` | `waterway=river` | 12 m | „transparent water small waves 01 stream“ (`wtr_tran_03`) | Flussbett (`share_263`) |
| `canal` | `waterway=canal` | 10 m | „transparent water calm 01 stream“ (`wtr_tran_02`) | „muddy ground“ (20) |
| `stream`, `tidal_channel` | `waterway=stream`, `waterway=tidal_channel` | 2 m, 4 m | wie Kanal | „pebble stones“ (29) |
| `ditch`, `drain` | `waterway=ditch`, `waterway=drain` | 1,5 m | wie Kanal | „muddy ground“ (20) |

Weggelassen werden unterirdische Abschnitte (`tunnel=*` außer `no`, `location=underground`), Druckrohrleitungen
(`usage=penstock`), `waterway=derelict_canal` (aufgegebener, meist trockener Kanal) und Abschnitte in einer
Wasserfläche (die zeichnet die Fläche); die übrigen `usage=*` (transmission, irrigation, headrace, tailrace,
spillway) ändern nichts. Der Writer (`Waterways.cs`) baut jeden Lauf so:

* **Wasserspiegel**: entlang der Linie alle ≤ 2 m das Geländeraster, über ±5 m das Minimum, je Art 0,4 m
  (Graben) bis 1 m (Fluss) darunter; dann die monotone Hülle max(laufendes Minimum vorwärts, laufendes Minimum
  rückwärts). Der Spiegel fällt so in mindestens einer Richtung, unabhängig von der Wegrichtung: In den
  Testdaten waren ganze Bäche gegen das Gefälle gezeichnet (Haselbach), ein laufendes Minimum in Wegrichtung
  grub dort bis 78 m tiefe Schluchten.
* **Ausgeblendet**: wo der Spiegel mehr als 2,5 m (Flüsse und Kanäle 4 m) unter dem Gelände läge, unter
  Straßen ohne Brücke oder Tunnel und unter Prefabs (halbe Fahrbahn + 1 m + halbe Rinne: Durchlass), Reste
  unter 20 m. Ebenso, was von keiner befahrbaren Straße aus sichtbar ist: Sichtlinie von einem Auge 2,5 m über
  der Fahrbahn (alle 20 m, ohne Sichtstücke) zur Linie (Gelände dort + 0,5 m), höchstens 1000 m weit, das
  Geländeraster darf sie nicht überragen, ebenso wenig Wald (OSM-Waldflächen der Karte, 15 m angenommen, die
  ersten 10 m am Straßenrand und 5 m am Bach frei) und Gebäude (ihre Höhe, sonst Geschosse × 3 + 2 m, sonst 8 m);
  geprüft alle ~10 m, ein sichtbarer
  Punkt gilt für ±10 m. Gezeichnete Abschnitte laufen bergab (Annahme: das Material fließt in Item-Richtung).
* **Rinne**: das Geländeraster wird bis zur halben Breite (mindestens 1,5 m, damit das 2-m-Raster sie trifft)
  auf den Grund abgesenkt (0,3 m unter dem Spiegel bei Gräben bis 1,5 m bei Kanälen), daneben 2 m Böschung
  mindestens 0,35 m über dem Spiegel, darüber Neigung 0,6, nach weiteren 3 m wieder das Gelände (ohne Stufe).
  Füllgelände mit feinen Reihen entlang der Linie (quer 1 m, längs 2 m; Rinnen ab 6 m Breite 4 m),
  Straßengelände endet 7 m vor der Rinne (mindestens 3 m breit).
* **Wasser**: Terrain-Items entlang der Abschnitte (≤ 25 m) auf Spiegelhöhe, so breit wie die Rinne plus
  1,5 m je Seite unter die Böschung, ohne Kollision und Detailvegetation. Grund-Quads bekommen das Material
  des Grunds, bis 1,5 m daneben keine Detailvegetation; Bäume halten Abstand.

Testgebiet Bayreuth-Nord (L1, vor der Sichtprüfung): 308 Linien, gezeichnet 93,7 km (Bäche 73,0, Flüsse 11,9, Gräben 8,8 km) in
6518 Wasser-Items; ausgeblendet 10,5 km zu tief unter dem Gelände und 0,2 km unter Straßen. Ursache fürs
Ausblenden ist das Geländemodell: Copernicus GLO-30 ist ein Oberflächenmodell (Wald, Gebäude), das Raster ist
geglättet und an Straßendämme angeglichen; enge Täler fehlen. Im Testgebiet fehlt zudem südlich von 50,0° N das
Höhenmodell ganz – dort sind 17 % der Wasserläufe ausgeblendet, nördlich davon 6 %. Offline gegen das
geschriebene Gelände geprüft: Mitte 99,5 % sichtbar (Wassertiefe dort im Median 0,5 m), 1,2 % des Wasserrands
enden über Gelände, das mehr als 5 cm unter dem Spiegel liegt. Die Karte wächst von 93 auf 149 MB
(Füllgelände 39 900 → 59 300 Stücke). Mit der Sichtprüfung bleiben 24,4 km (vom L1-Netz aus kein Fluss: der
Rote und Weiße Main liegen über 500 m entfernt im Tal), die Karte hat 108 MB. `OSM2ETS_NO_WATERWAYS=1` schaltet Wasserläufe ab. Ungeprüft: Fließrichtung
und Aussehen der Materialien, Farben, Tiefen.

### Unsichtbares Gelände

Füllgelände entsteht nur, wo man es vom befahrbaren Netz aus sehen kann (`Viewshed.cs`): Augen 2,5 m über der
Fahrbahn alle 20 m (ohne Sichtstücke), je Auge Strahlen bis 1200 m über ein 20-m-Raster; eine Zelle ist
sichtbar, wenn ihr Gelände (+ 0,5 m) nicht unter dem bisher steilsten Blickwinkel liegt. Nur das Gelände
verdeckt, nicht Wald oder Gebäude (unter Bäumen sieht man den Boden). Sichtbares wird um 60 m erweitert
(Kämme, Nähte). Kein Füllgelände bekommt also, was hinter Bergen liegt oder weiter als ~1140 m von jeder Straße
(das Füllgelände hat 1000 m Sichtweite). Testgebiet Bayreuth-Nord (L1): 64,8 % der Fläche entfallen – fast
alles wegen der Entfernung (62 % liegen über 1200 m von jeder Straße), ~3 % hinter Bergen; Füllgelände 41 200 →
25 500 Stücke, Karte 108 → 63 MB. Objekte: je Zelle wird mitgerechnet, wie hoch etwas über dem Gelände reichen muss, um gesehen zu werden;
Modelle, Gebäude und Kurven (Bäume, Hecken, Zäune; an Anfang, Mitte und Ende) mit angenommen 25 m Höhe und
Wasserstreifen der Becken (wie Gelände) entfallen, wo das nicht reicht. Straßen, Prefabs, Schilder, Stadt- und
Verkehrsflächen bleiben. Testgebiet: 1771 Wasserstreifen gelöscht, keine Modelle/Kurven (alle liegen nah an
Straßen), Karte 62 MB. `OSM2ETS_FILL_ALL=1` füllt wieder alles und löscht nichts. Ungeprüft im Spiel: ob irgendwo
(Kuppen, Brücken, freie Kamera) Leere zu sehen ist.

## Nächste Ausbaustufen

1. Restliche Geländelücken schließen (Zwickel, Prefab-Ränder), Einschnittsböschungen neben abgesenkten Straßen.
2. Restliche Kreuzungen: Y-Prefabs; Weichen, Bahnübergänge an Feldwegen, Oberleitungen, Anschlussgleise.
3. 3-spurige Anschlussstellen, Rampen links, Autobahnkreuze.
4. Brückenmodelle, Geländematerial/Bewuchs aus OSM-Landnutzung, höher aufgelöstes DGM1;
   Gebäude: Garagen/Schuppen, Vorderseite prüfen.
5. Größere Gebiete: Laufzeit und Speicher für ein Bundesland oder ganz Deutschland messen.
6. Stufen, die aufeinander aufbauen: L1 herunterladen, für ein dichteres Netz L2 usw. dazupacken.
   Dafür muss L(n+1) die Straßen von L(n) unverändert übernehmen (gleiche UIDs, Höhen, Prefabs) und
   nur fortsetzen; die Sichtstücke sind der erste Schritt. Ungeprüft ist, wie das Spiel zwei
   Kartenmods mit denselben Sektordateien lädt (vermutlich ersetzt die höhere die niedrigere ganz –
   dann müsste ein L2-Paket den L1-Inhalt seiner Sektoren mitbringen).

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
