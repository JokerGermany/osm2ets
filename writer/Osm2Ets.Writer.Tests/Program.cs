// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using System.Text;
using Osm2Ets.Writer;
using TruckLib.HashFs;
using TruckLib.ScsMap;

// Kleiner Testlauf ohne Testframework. Rückgabewert 0 = alles bestanden.
var tests = new List<(string Name, Action Body)>
{
    ("Zuordnung: mitgelieferte mapping.jsonc ist gültig", MappingShippedIsValid),
    ("Zuordnung: Regeln, Brücke, Standard", MappingResolve),
    ("Zuordnung: ungültige Werte werden abgelehnt", MappingRejectsInvalid),
    ("Prüfung: kaputte Straßen werden erkannt", ValidateRejectsBrokenRoads),
    ("Aufbau: Stücke, Typwechsel, Startpunkt, Maßstab", BuildProducesExpectedMap),
    ("Speichern und erneut laden", SaveAndReopen),
    ("Stützmauer: steht am tiefen Boden, Höhe und Reihen nach der Geländestufe, dicht an der Straße auf deren Höhe", RetainingWalls),
    ("Mauern: Lärmschutz neben der Autobahn, Abstand zur Fahrbahn, Lücke an kreuzender Straße, Brücke und weit weg entfallen", WallsFromOsm),
    ("Unterteilen: neben einem viel längeren Abschnitt bleiben die Punkte gleichmäßig verteilt und dicht an der Linie", SubdivideBesideLongPiece),
    ("Bahnübergänge: bewegliche Schranken nach OSM, Definition ohne Spieldateien, Andreaskreuz richtig herum", CrossingGuardsFromOsm),
    ("Bahnsteige: Kante neben dem gebauten Gleis, Körper bis in den Boden, Bucht mit Wartehäuschen, Mittelbahnsteig, Platz neben Straßen", PlatformsFromOsm),
    ("Zäune, Tore und Schranken: Lücke am Tor, geschlossen nur auf nicht befahrbaren Straßen, sonst offen", FencesAndGates),
    ("lanes=3 ohne Richtung: Aufteilung aus 2+1-Nachbar oder zwei Richtungsfahrbahnen, sonst Landstraße", LaneSplitFromNeighbours),
    ("Mod: Manifest, Beschreibung und LIESMICH neben der Karte, eigene Dateien bleiben", ModFilesWritten),
    ("Straßentypen aus .scs-Archiv lesen", LookListerReadsArchive),
    ("Regression: Stück mit Mittelpunkt in knotenlosem Sektor bleibt erhalten", SectorWithoutNodeIsSaved),
    ("Auflösung Normal: Geländeraster wird neu berechnet", ResolutionRecalculatesTerrain),
    ("Knoten: geradeaus verbinden, Abzweig offen, Zweirichtung drehen", ConnectsThroughRoads),
    ("Knoten ohne Prefab: Straße geht in die Straße über, nicht in die gerader liegende Zufahrt", RoadRunsOnIntoRoad),
    ("Sichtstück: hinter dem befahrbaren Teil wieder eine Straße, Rollen und Einbahnrichtung bleiben", SightRestJoined),
    ("Straßen, die im Gebäude enden: bis 1 m vor die Wand, kurze Sichtstücke entfallen", RoadEndsInBuilding),
    ("Sichtstück durch ein Gebäude: davor und dahinter getrennt, befahrbare Straße, Dach und Feldweg bleiben", SightRoadThroughBuilding),
    ("Kein Platz für die Kreuzung: der Weg daneben, den man nur sieht, endet am Fahrbahnrand, die Straße läuft durch", SightYieldsToJunction),
    ("Straßendreieck um eine Insel: eine Einmündung statt drei; Sichtstücke bleiben", StreetTriangleToOne),
    ("Freier Rechtsabbieger an einer befahrbaren Kreuzung: endet am Rand und ist nur noch zu sehen, ohne Umweg bleibt er; Zufahrten neben ihm enden am Rand", DriveableSlipEnds),
    ("Freier Rechtsabbieger nimmt einer Zufahrt die Einmündung: Er entfällt, die Straße hat bis zur Kreuzung zwei Spuren", SlipsForYardsTurnLane),
    ("Zweites Ende einer Parkplatzgasse dicht neben einer Kreuzung reicht bis an den Bordstein", ParkingAisleToKerb),
    ("Stillgelegtes Gleis hört an Straßen und Kreuzungen auf und läuft unter Brücken durch", DisusedRailEndsAtRoads),
    ("Offenes Wegende auf einem Weg daneben: zurückgenommen, bis nichts mehr übereinanderliegt", LooseEndTrimmed),
    ("Feldweg im Spalt: wechselt nicht auf die andere Straßenseite, wenn nur der Grünstreifen fehlt", NarrowGapKeepsSide),
    ("Asphaltrand der Landstraße: 5 m, Böschungen und Füllgelände bleiben davor", SkirtEndsBeforeAsphalt),
    ("Fußballplatz und Laderampe: Modell nach Größe, Straße daneben macht ihn kleiner, Auflieger an der Wand", PitchesAndDocks),
    ("Depot neben den Wegen der Firma: Rest einer Halle bleibt stehen, Werkstatt bekommt keine Baustelle", HallBesideDepot),
    ("Möbelhaus und Gießerei: Depot mit eigenem Haus an der Stelle des Gebäudes, Ladenfront zum Parkplatz, Zufahrt im Bogen", HouseDepot),
    ("Hof mit Laderampen: Das Gelände unter ihm liegt dort tiefer, daneben nicht", SunkenYard),
    ("Parkbucht: am Rand der Straße, auch im Bogen hinter einer Kreuzung; Autos hintereinander in Fahrtrichtung auf ihrer Höhe", KerbBay),
    ("Fußweg zum Bahnsteig: bis an ihn heran und auf seine Höhe", WayToPlatform),
    ("Gebäude: Abstand zur Fläche einer Kreuzung, sonst zur Seite; am Ende einer Straße bleibt das Haus stehen", BuildingsBesideJunction),
    ("Fußweg quert dicht vor der Einmündung: Nebenstraße bleibt ein Stück; Fußwege reichen bis unter den Fahrbahnrand", RoadJoinedAcrossFootway),
    ("Straßenende neben einer tieferen oder höheren Fahrbahn: für die Böschung gekürzt", EndsBesideStep),
    ("Kurze Brücke über einen Bach an der Kreuzung: Durchlass, über eine Straße bleibt sie Brücke", CulvertAtJunction),
    ("Kreuzungen: Ursprung der Nachbarn umlegen, wenn alle Arme einer Kreuzung schon vergeben sind", OriginMovedAlongChain),
    ("L5: Feldweg Geheimstraße, Fußweg und Parkplatzgasse nicht im Navi", MinorWaysHiddenFromNavigation),
    ("L5: Privatstraße behält ihren Typ, ist aber nicht im Navi", RestrictedWaysHidden),
    ("Gelände: Mittelstreifen endet vor der Gegenfahrbahn (asymmetrische Modellränder)", MedianTerrainStopsAtOtherCarriageway),
    ("Gelände: zwischen zwei unterschiedlich hohen Fahrbahnen lückenlose Rampe, nie im fremden Modell", GapBetweenRoadsIsRamped),
    ("Gelände: schmale Seite erreicht am Rand die Rasterhöhe (höchstens 45°)", NarrowRoadTerrainReachesGrid),
    ("Prefab-Anschluss: Einlauf übernimmt die Attribute des ersetzten Abschnitts", PrefabLeadKeepsRunAttributes),
    ("Gelände: Brücke darüber verdeckt die Nachbarfahrbahn nicht", BridgeAboveIsNoNeighbour),
    ("Füllgelände: nie über Asphalt oder Straßengelände (Hang neben der Straße)", FillStaysBelowRoadTerrain),
    ("Unterführung: unter der Brücke Höhe der unteren Straße, Böschung zu den Enden, Damm daneben bleibt", UnderpassLowersTerrainUnderBridge),
    ("Brückenkörper: an der tieferen von zwei Autobahnbrücken über eine Straße, Brücke als ein Stück", BridgeBodyOnTwinBridges),
    ("Brückenkörper je Straßentyp: gerade Brücke ein Stück, Kuppe mehrere Stücke, Rampe rechts", BridgeBodySingle),
    ("Schmale Brücke: Körper an eigenem Stück unter der Fahrbahn, Geländer beiderseits, Stützen neben den unteren Straßen", NarrowBridgeDeck),
    ("Lange Brücke: Körper über alle Stücke, Stützen paarweise und neben einem Weg, der längs darunter läuft; kurze ohne", LongBridgePillars),
    ("Brückenkörper: Brücke über schräg kreuzende Straße wird verlängert, rechtwinklige nicht", BridgeExtendedOverSkewedRoad),
    ("Unterführung: Sohle bei schräger Kreuzung um den Versatz an den Brückenkanten breiter", UnderpassSoleWiderWhenSkewed),
    ("Anschlussstelle: inneres Prefab rückt vom Bauwerk weg (Zusatzspur-Straße darüber)", InterchangeShiftAwayFromStructure),
    ("Anschlussstelle: kurze Endstücke der Zusatzspur-Straße gehören zur Brücke", ExtRoadAbsorbsStubs),
    ("Anschlussstelle: Autobahnbeginn aus zwei Anschlussästen wird Einfahrt", MotorwayStartFromTwoLinks),
    ("Anschlussstelle: zweispurige Ausfahrt von 3 Spuren, zweispurige Rampen", Hw3DoubleExitAndTwoLaneLinks),
    ("Anschlussstelle: Autobahnende an zwei zweispurigen Ästen wird Gabelung 2+2", Split22AtTwoTwoLaneLinks),
    ("Anschlussstelle: vierspurige Strecke zwischen Einmündung 3+2 und Ausfahrt 4→3+1", Lane4MergeAndExit),
    ("Rampen: Zusammenführung 2+1 und Spurende 2→1", LinkJoinAndLaneDrop),
    ("Einmündung mit Abbiegespur: gegenüber Sperrfläche bis zum Übergang 1+1", TurnTHatchedArm),
    ("Einmündung mit Abbiegespur: freier Rechtsabbieger aus der Sperrfläche entfällt", SlipDroppedInHatchedStretch),
    ("Füllgelände am Hang: grobes Quad stößt nicht durch die Prefab-Fahrbahn", SettleKeepsFillBelowPrefab),
    ("Tankstelle an gerader Landstraße: Durchfahrts-Prefab, Geländewege entfallen", FuelInline),
    ("Tankstelle ohne lange Straße: Prefab mit Zufahrt und Einmündung mit Platz für das Kreuzungs-Prefab", FuelSingleAccess),
    ("Firmen: Originalfirma und Kategorie aus OSM-Namen und -Tags", DepotKinds),
    ("Firmen: Depot mit Einmündung vor der Fläche, nahe dem Firmengebäude", DepotWithTee),
    ("Firmen: Depot neben einem großen Parkplatz, nicht darauf", DepotLeavesCarPark),
    ("Firmen: Depot neben einem Fußweg, der über das Gelände führt", DepotLeavesFootway),
    ("Firmen: Depot am freien Ende der Zufahrt aus OSM", DepotAtRoadEnd),
    ("Firmen: Firmenfläche mit Straße hinein – Depot nur an ihr, keine Einfahrt von der Straße außen", DepotGatedIndustrial),
    ("Firmen: Hofweg zwischen Straße und Depot wird gekürzt, die Zufahrt behält ihren Anschluss", DepotAcrossSiteWay),
    ("Firmen: zwei Straßen hinein – Depot mit zwei Toren, beide angeschlossen", DepotTwoGates),
    ("Firmen: Feldweg auf der Fläche weicht dem Depot", DepotTrimsPath),
    ("Firmen: je Stadt jede Firma und jedes Depot-Prefab nur einmal, Variante zur Firma", DepotCompaniesPerCity),
    ("Firmen: Auflieger-Plätze vorn in der Liste der Abstellplätze, Lage und Reihenfolge je Art bleiben", SpawnPointsLoadFirst),
    ("Firmenhof: Plätze in einer Reihe auf der Fläche, Zufahrt zur Straße, eben; Straßengelände endet am Hof auf Hofhöhe", YardOnPlot),
    ("Firmen: echter Name aus OSM passend zum Depot, eigene Firma mit Fracht der SCS-Firma (nur Grundspiel)", RealCompanyNames),
    ("Firmenhof: Lagerstreifen hinten mit Objekten (Container gestapelt, Paletten in Reihen), sonst Hof ohne Streifen", YardStoreProps),
    ("Firmenhof: Firmenfläche mit Straße hinein – Zufahrt nur zu ihr, nicht zur Straße außen", YardGatedIndustrial),
    ("Parkplatz auf der Firmenfläche: Untergrund nach surface, Stellplatz-Blöcke frei von Depot, Gebäude und Straße, eben", CarParkBlocks),
    ("Garage: auf einem Acker am Dorf, Stadt für Garage und Kaufpunkt", GarageNearVillage),
    ("Firmen: Depot seitlich an der Hofstraße, wenn es vor der Fläche nicht passt", DepotAtYardRoad),
    ("Garage: an der Spedition (company=transport), eine je Stadt, dann keine Ersatz-Garage", GarageAtTransportCompany),
    ("Garage: bis 5 km an der befahrbaren Straße, nicht an Rampen, nur in Städten mit Firma", GarageFarAndCompanyCity),
    ("Navi-Wege zwischen Firmen: gerichtet, Einbahn sperrt die Gegenrichtung", RoutesBetweenCompanies),
    ("Begrenzungskörper: Box, Diagonalen, gedrehtes Modell, Speichern/Laden", KdopBounds),
    ("Wechsel 1+1 → 2+1 ohne Platz für den Übergang: Linie läuft gerade durch, kein S-Bogen", PlainLaneChangeKeepsLine),
    ("Parkplatz ohne Firma: Streifen mit mittiger Gasse, Reihen an beiden Seiten, Hanglage, Schotter ohne Linien", StripCarPark),
    ("Parkplatz am Fahrbahnrand folgt der Straße, ein großer kaum, eine Straße auf hohem Damm zählt nicht", CarParkFollowsRoad),
    ("Einmündung, an der die 2+1-Straße beginnt: Universal-Einmündung", Tee12),
    ("Linksabbiegespuren Rücken an Rücken: Kette aus drei Prefabs geplant, abschaltbar", Back2Back),
    ("Verbreiterung zur Abbiegespur am Knoten eines Feldwegs: Weg gelöst, 50-m-Übergang auf der Landstraße", Widening50),
    ("50-m-Übergang: glatter Bogen bis zur Kreuzung, Feldweg endet unter dem Fahrbahnrand", Widening50Ends),
    ("Einmündung in eine durchgehende 2+1-Straße: passendes Prefab, Knoten einheitlich versetzt", Through21Tee),
    ("Kreuzung mit Fußweg und Feldweg daneben: Wege gelöst, kurzer Arm verbunden, Prefab geplant", MinorWaysDoNotBlockJunction),
    ("Kreuzung 13 m neben einem Feldweg-Stummel: Stummel entfällt, Arm verbunden, Prefab geplant", ShortMinorStubDoesNotBlockJunction),
    ("Feldweg an einem Knick der Straße: Einmündung an ein gerades Stück gerückt, als Feldweg-T angeschlossen", FieldTrackAtBendMoved),
    ("Gelände am Prefab-Anschluss: Spurpunkt am Knoten sperrt nur jenseits der Knotenlinie", PrefabLaneBoundAtNode),
    ("Ampel: Profil aus der .ppd und Prefab-Flag „Ampeln“, bleibt nach Speichern erhalten", TrafficSignalSwitchesSemaphoresOn),
    ("Land: Knoten von Straßen und Prefabs ja, Gelände und Gebäude nein", CountryOnNetworkNodesOnly),
    ("Gleis: Schienenvorlage mit KI-Zügen, nicht im Navi, ohne Sperrbaken, Land gesetzt", RailWrittenAsTrack),
    ("Bahnübergänge: Prefab quer und schräg, ein und zwei Gleise, sonst unverändert", LevelCrossingsPlaced),
    ("Gebäudekatalog: mitgelieferte buildings.jsonc gültig, Haus bekommt deutsches Modell (±15 %)", BuildingCatalogShipped),
    ("Gebäude: Modell auf dem OSM-Rechteck, Vorderseite zur Straße; auf der Fahrbahn weggelassen", BuildingPlacedFacingStreet),
    ("Gebäude: lange Halle aus mehreren gleichen Modellen längs", LongHallTiled),
    ("Gebäude: großer Markt 126 × 92 m aus Stücken längs und quer", WideHallTiled),
    ("Wald: Waldwände am Rand (bis 300 m neben der Straße, auch an Lichtungen), innen leer", ForestWalls),
    ("Wald: Straße durch den Wald – Wände beiderseits, Fahrbahn frei", ForestWallsAlongRoadThroughForest),
    ("Baumreihe: eine Reihe Bäume, an der Fahrbahn unterbrochen", TreeRowAsCurve),
    ("Einzelbaum: Modell nach Gattung/Blattwerk/Höhe, skaliert; aus der Fahrbahn geschoben", SingleTrees),
    ("Geländematerial: überall Gras, Quads in OSM-Flächen nach Art (kleinere Fläche gewinnt)", LandcoverPaint),
    ("Obstwiesen: Apfelbäume in Reihen entlang der Längsseite, nur nahe der Strecke; Obstbäume nur über die Gattung", OrchardTrees),
    ("Wasser: Abstandsraster, Nachbarbecken schmal, gemeinsame Kante kein Ufer, Becken-Profil, Projektion", WaterIndexRules),
    ("Tempolimits: Schild am Wechsel und am Straßenanfang, rechts in Fahrtrichtung, je Richtung", SpeedLimitSigns),
    ("Ortstafeln: Anfang/Ende nach den Tempolimits, ersetzen 50er und 100er dahinter, Verkehrsfläche innerorts", CityLimitSigns),
    ("Ortstafel an einem Übergangs-Prefab: steht davor, Ort beginnt mit dem Prefab, Schilder nicht ineinander", CityLimitAtTransition),
    ("Ortstafeln: Richtung nach landuse=residential, wenn die Tempolimits nichts sagen", CityLimitResidential),
    ("Ortstafeln: in bebauter Fläche – kürzerer Weg hinaus ist der Ortsausgang", CityLimitShorterExit),
    ("Städte: Stadtfläche nahe einer Straße, Token ohne Umlaute, Stadt-Definition wie in den SCS-Daten", CityAreasAndDefs),
    ("Zufahrten: nur sichtbare, bis unter den Fahrbahnrand, Schluss vor dem Haus", VisibleDriveways),
    ("Zufahrten: Kreuzung mit eigener Teilung der Straße, sonst Arm der nahen Einmündung", DrivewayJunctions),
    ("Zufahrten: kleine Kreuzung mit schmalen Seitenarmen, Übergang nur an breiten Armen", NarrowArms),
    ("Einmündung mit Schotterweg geradeaus, kurzes Feldwegstück zwischen Asphalt", DirtThroughTee),
    ("Zusatzteile: Feldwegkreuzung nur mit crossing:markings in OSM", TrackCrossingParts),
    ("Wechsel Asphalt/Schotter auf einer Straße: Übergang, Kreuzung am hinteren Teil, Nachbarstraße, Brücke", SurfaceChangeOnRoad),
    ("Kleine Kreuzung mit Schotterweg als Seitenarm, befestigtes Paar durchgehend", DirtCrossingSmall),
    ("Parkplatz-Zufahrt zwischen zwei dicht stehenden Häusern läuft in der Mitte hindurch", ParkRoadBetweenHouses),
    ("Service-Runde, die an ihrer Kreuzung wieder endet: bleibt geteilt, jedes Ende an seinem Prefab-Knoten", ServiceLoop),
    ("Schotterweg an einer schmalen Straße und Gabelung 22 m dahinter: zwei Prefabs in einer Kette, Runde geteilt", GravelForkChain),
    ("Schotterwege: Übergang je nach Arm, Straßenmodell „enter“ an schmaler Einmündung, Zufahrt an der 2+1-Straße schmal", GravelArms),
    ("Schotterweg: enger Bogen auf seine Linie, am Prefab bleibt er liegen", GravelLeadHugsLine),
    ("Angebauter Gehweg: Gelände beginnt an seinem Außenrand, 10 cm höher", GroundBesideWalk),
    ("Versatz um zwei Ecken: enger Bogen statt einer schwingenden Geraden", OffsetCorners),
    ("Gehweg und Straße an einem Knoten: zwei Knoten, gleicher Typ bleibt verbunden", LookSplitsAtTypes),
    ("Supermarkt: Modell, Drehung nach Eingang und Laderampe, sonst keins", MarketModel),
    ("Parkplatz: Doppelreihen zwischen zwei Gassen auch bei 16,5 m Abstand, Reihen an der Einfahrt", DoubleRowsBetweenAisles),
    ("Parkplatz: Reihe am Rand über schmale Gasse, Doppelreihe mit Plätzen zur Fahrgasse draußen", RowsAtEdges),
    ("Gehweg neben einem Prefab: äußere Spur vom einen Arm zum nächsten", WalkBesidePrefab),
    ("Tankstelle: Zapfsäulen-Dächer nach Größe und Durchfahrt", FuelRoofLayout),
    ("Einmündung dicht neben einer Kreuzung schmaler Wege rückt weg, der andere Weg mündet geradeaus", SpreadLinks),
    ("Tankstelle: Dach und Mast in den Farben der Marke, Modell lesbar, Schrift und Logo auf der Tafel", FuelBrandFiles),
    ("Wasser: Teich und Schwimmbecken – Spiegel unter dem Ufer, Streifen decken die Fläche, Grund abgesenkt und bemalt", WaterPondAndPool),
    ("Wasserläufe: Spiegel unabhängig von der Wegrichtung, Kuppe und Straße ausgeblendet, Rinne mit Böschung", WaterwayLevelsAndParts),
    ("Wasserläufe: Bach unter einer Straße – zwei Abschnitte bergab, Rinne im Raster, Wasser-Items", WaterwayInMap),
    ("Wasserläufe: nur was von einer befahrbaren Straße sichtbar ist (Entfernung, Kuppe, Sichtstücke)", WaterwaySightLine),
    ("Gelände: kein Füllgelände hinter einem Berg und außer Sichtweite", ViewshedHidesTerrain),
    ("Nebenstraße dicht neben einer Rampe: in größerem Bogen, Enden bleiben", BendAroundRamp),
    ("Zu enge Gabelung Zweirichtung → zwei Einbahnstraßen: Teilung weiter, Mittellinie verlängert", TightSplit),
    ("Zu enge Gabelung: Verlängerung ohne Versatz an versetztem, schrägem Ende der Zweirichtungsstraße", TightSplitOffset),
    ("Weggerückte Kreuzung: Arm zieht den Versatz mit, weich über den einfachen Knoten hinaus", DragArmAcrossPlainNode),
    ("Kreuzungsarm ohne geraden Einlauf: Bogen ab dem Prefab-Knoten, tangential und ohne Überschwingen", JunctionArmFromNode),
    ("Parkplatzrand: Rasterpunkte auf die schräge Kante, kein Quad halb drinnen; Kante rückt mit den Reihen hinaus", ParkEdgeSnap),
    ("Rastplatz: Fahrgassen zwischen Aus- und Auffahrt, Gabeln links/rechts, Übergänge, Einmündung; Prefabs mit der Fahrgasse geneigt", RestLanes),
    ("Rastplatz: Lkw schräg zwischen den Fahrgassen und längs im Streifen, Pkw quer; Plätze auf der geneigten Ebene, WC-Vorplatz, Möbel", RestLots),
    ("Rastplatz: Flächen vereinigen, Kerben füllen; geformter Boden mit Umriss; Fahrbahnrand bei Querneigung", RestShapes),
    ("Straßengelände am Hang: läuft zum tieferen Anschluss-Prefab hinunter, nicht zu einer Autobahn weit darunter", TerrainDownToKit),
    ("Prefab, dessen Ursprungsknoten rückwärts schaut, wird gemeldet", TurnedOrigin),
    ("Schildtext: passt in die Breite, lange Namen schmal oder in zwei Zeilen", SignTextFits),
    ("Schildtafeln: Ziele und Nummern in ihren Feldern, unbenutzte Felder ausgeblendet; übersteht Speichern/Laden", SignBoardFields),
    ("Service-Wege ohne Fahrbahnmarkierung und Zusatzteile, schmal wie breit; Landstraßen behalten ihre", ServiceWithoutLanes),
    ("Schilder am T: Vorfahrt achten an der Rampe, Vorfahrt an der Straße, Einfahrt verboten, Autobahnende; Stopp aus OSM geht vor", RightOfWaySigns),
    ("Wegweiser nach destination: Tafel gegenüber der endenden Straße, Pfeile an der Ecke, nichts auf der Fahrbahn", DirectionSigns),
    ("Schilder am Hang: auf dem Gelände, bei Böschung auf Fahrbahnhöhe; Platz vor einer Tafel, die sonst in der Erde steckte", SignsOnGround),
    ("Platzprüfung der Schilder folgt der gebauten Kurve, nicht der Sehne", RoadBandsFollowCurve),
    ("Geländestufen: Böschung am freien Rand, um die Ecke herum, auch unter einer Brücke; Spalt überbrückt", StepsClosed),
    ("Steilstück an waagrechtem Prefab: Höhe auf die Strecke davor verteilt; Brücke sinkt nicht, Stufe an ihrem Ende weg", SteepPieces),
    ("Straßenende am Prefab: Versatz als Bogen statt S-Knick; Kurven aus OSM bleiben", EndKinks),
    ("Nebenstraße neben der Autobahn wegschieben: Enden an Prefabs bleiben liegen", PushKeepsPrefabEnds),
    ("Durchfahrtshöhe: Straße unter einer Brücke gesenkt, Enden an Prefabs bleiben; maxheight, Fußweg, zu kurze Straße", HeadroomUnderBridges),
    ("Durchfahrtshöhe: Zeichen 265 vor der Brücke, eins je Richtung, keins ohne maxheight oder am Fußweg", HeightSigns),
    ("Gabelung dicht neben der Straße: zwei Einmündungen statt vier Armen; nicht bei breiten Wegen, Schotter oder gegenüberliegenden Armen", ForkBesideRoad),
    ("Feldweg endet spitz auf einem Radweg: rechtwinklig an dessen Rand, der Radweg läuft ohne Senke durch", RoadEndsAtFootWay),
    ("Zeichen 265: Modell und Definition lesbar, Bildseite nach +z, Bild mit Verkleinerungsstufen", HeightSignFiles),
    ("Fuß-/Radwege liegen unter der Straße: Ende am Rand, Querung geteilt, Straßenende auf dem Weg", FootWaysUnderRoads),
    ("Fußweg neben einer Straße: wechselt nur auf die andere Seite, wo dort mehr Platz ist", PushStaysOnItsSide),
    ("Asphalt trifft auf zwei Schotterwege: Ende wird Schotter für Gabelung und Übergang, kurze Zufahrt bleibt", PavedMeetsGravel),
    ("Unterführung: Gelände bleibt unter der durchhängenden Fahrbahn der Brücke", TerrainBelowSaggingDeck),
    ("Flach abzweigender Schotterweg: Gabelung rückt ihm entgegen, bis der Arm quer auf ihn trifft; steile bleiben", FlatGravelFork),
    ("Vier Schotterwege, zwei fast nebeneinander: Der abzweigende rückt weiter, am Knoten bleibt eine Einmündung", FlatFourthTrack),
    ("Schmale Straßen, die gleich hinter der Einmündung abbiegen: Einmündung richtet sich nach ihren ersten Metern", NarrowTeeByFirstMetres),
    ("Abzweig ohne Prefab: Stirnseite liegt am Fahrbahnrand (flach: ihre Ecke), kein Streifen Gelände davor; Straße mit Knick bleibt", BranchReachesEdge),
    ("Scharfer Knick dicht zwischen zwei Prefabs: ein Bogen in deren Richtungen; sanfter Knick und Abzweig bleiben", BendBetweenPrefabs),
    ("Kurze Auffahrt: ein Bogen neben die Fahrbahn, Einmündung im Beschleunigungsstreifen stromab", ShortRamp),
    ("Asphalt läuft in Asphalt weiter, auch wenn ein Schotterweg gerader liegt", KeepSurface),
    ("Straße läuft in Straße weiter, auch wenn ein Fußweg gerader liegt", RoadGoesIntoRoad),
    ("Schotterweg neben der Straße her oder zwei auf einer Seite: Abzweig rückt weiter, quer hinaus, in Bögen auf die Linie", BranchesMoved),
    ("Schotterweg an einem asphaltierten Feldweg dicht vor der Landstraße: Einmündung weiter hinten", DirtSideMoved),
    ("Ein befestigter und zwei Schotterwege, zu kurz für Gabelung und Übergang: kleine befestigte Einmündung", PavedTee),
    ("Kurzer Schotterweg zwischen Einmündung und Gabelung, zwei Einmündungen nebeneinander: trotzdem angeschlossen", ShortLinks),
    ("Enge Bögen dicht hinter einer kleinen Einmündung aufgeweitet, auch über einen einfachen Knoten; sanfte bleiben", ArmsEased),
    ("Weiter Anschlussbogen durch ein Haus: engerer Bogen nahe an der Straßenlinie, sonst bleibt er", BendAvoidsHouses),
    ("Straßengelände: nie über der Fahrbahn einer anderen Straße, Stufen am Rand und zwischen zwei Stücken geschlossen", TerrainMeetsGround),
    ("Kartenende: Autobahn ins Nichts an der letzten Ausfahrt gesperrt, Gegenrichtung ohne Sperre, beide dahinter nicht auf der Karte", MapEndAtLastExit),
    ("Kartenende: Ausfahrt ins Nichts (Sperre rechts), Auffahrt zur gesperrten Fahrbahn; ohne Runde oder mit Firma dahinter keine Sperre", MapEndOtherSides),
    ("Wohn- und Nebenstraßen ohne Markierung schmal, im Gewerbegebiet und mit zwei Fahrstreifen nicht; je OSM-Weg gleich", NarrowMinorStreets),
    ("Fahrbahnmarkierung: ohne, innerorts, außerorts, Überholverbot, vor Kreuzungen", RoadMarkings),
    ("Flache Gabelungen rücken weiter: zwei Schotterwege, drei schmale Straßen, vierter Weg an einer Einmündung; vier Schotterwege", ForksMoveOn),
    ("Fußweg durch eine Hausecke: um das Haus herum; Gehweg weicht nur bis an den Fahrbahnrand", FootWaysGiveWay),
    ("Objekte an der Straße: am Fahrbahnrand, zur Straße gedreht, Wartehäuschen daneben; nicht im Haus, nicht weit weg", RoadsideItems),
    ("Richtungspfeile vor der Kreuzung: Mitte des Fahrstreifens, in Fahrtrichtung, nur bei gleicher Zahl der Fahrstreifen", ArrowsBeforeJunction),
    ("Drei Einbahnstraßen an einem Knoten: Gabel nach Winkel und Spurzahl, der Ring des Kreisverkehrs bleibt rund", OneWayForkKinds),
    ("Getrennte Fahrbahnen mit Kreuzung: vierspurige Straße mit Teilung, Einmündung hinter einer Brücke gerückt, Seitenstraße folgt", TwinRoadsMerged),
    ("Getrennte Fahrbahnen in der Stadt: nur so weit auseinander, dass die Modelle nebeneinander passen", CityTwinsSeparated),
    ("Kleiner Kreisverkehr mit drei Straßen: Ring weg, Prefab in der Mitte, Zufahrt endet am Rand", SmallRoundabout),
    ("Zufahrt, die spitz am Fahrbahnrand endet: läuft unter die Straße, Sperre längs an deren Rand", EdgeEnds),
    ("Eigenes Prefab: spitze Einmündung dicht neben einer Kreuzung, Umriss, Fahrspuren, Netz, Straßen enden an den Knoten", OwnTee),
    ("Eigene Kreuzung nach dem Verlauf der Straßen: Knoten auf den Straßen, Flächen, Fahrspuren, Gehweg, direkt am Nachbarn", OwnJunction),
    ("Eigene Kreuzung: Gehwege laufen an Zufahrten und Feldwegen auf Höhe der Straße durch, an Straßen biegen sie ein", WalkOverEntry),
    ("Eigene Kreuzung: Fuß- und Radwege enden bündig an der Rückseite ihrer Gehweg-Ecken, unter Fahrbahnen bleiben sie", WalkCornerJoined),
    ("Abbiege-Relation: Einbahnstraße quer bekommt oneway in/out, spitz von rechts die flache Einmündung", TurnRestrictions),
    ("S-Bogen hinter Kreuzungen: weiter geführt, Enden bleiben, nicht an die Nachbarstraße heran", SharpLinkRelaxed),
    ("Zwei Kreuzungen dicht hintereinander: die zweite dreht und schiebt sich, bis der Bogen dazwischen weit genug ist", PairFitted),
    ("Zwei Zufahrten nebeneinander auf derselben Straßenseite: eine Zufahrt, die zweite zweigt dahinter ab", SameSideDriveways),
    ("Straßen, die an einer Ecke aneinanderstoßen: eine Straße, der Fußweg am Knoten endet daneben; Sichtstücke lösen Fußwege ebenso", StreetCorners),
    ("Abgeschnittener Straßenrest an einer Kreuzung: verlängert, wenn Platz ist; dreispuriger Rest zweispurig", ShortStubsAtJunction),
    ("Wendeschleife zwischen zwei Kreuzungen: Einmündung nach dem Anfang der Schleife", TurningLoop),
    ("Breite Straße: Ecke 9 m neben einem querenden Radweg wird ein Bogen", CornerBesidePath),
    ("Einmündung an einer Einbahnstraße in Sichtweite", SightOnewayTee),
    ("Zwei Zufahrten dicht nebeneinander: eine behält die Einmündung, 3-m-Stummel entfällt", TwinDrives),
    ("Zwei Zufahrten 8 m nebeneinander: rücken auseinander, beide bekommen ihre Einmündung; Hof gleich dahinter schließt im Bogen an", DrivesSpread),
    ("Kreuzungsarm an einer langen Geraden: Zufahrt hinter dem Bogen zurück auf der Linie, breitere Straßen wie bisher", ArmBackOnItsLine),
    ("Zwei Zufahrten 4 m nebeneinander: die kürzere rückt ab, neben ihrem festen Ende die andere; befahrene Straßen bleiben", LanesApart),
    ("Nebenfahrbahn dicht neben der Straße: rückt hinaus und mündet an beiden Enden quer", LaybyWidened),
    ("Gelöster Weg vor einem Prefab: bis an den Rand, schräg ankommend quer eingebogen, auf dessen Höhe", DetachedWayReachesPrefab),
    ("Zufahrt, deren Straße in der Karte weiter außen liegt: endet dort, kein Stück jenseits davon", DrivewayStopsAtMovedRoad),
    ("Gesperrte Verbindung zwischen zwei Rampen: bleibt gerade, wird von ihnen nicht weggeschoben", LinkBetweenRampsStays),
    ("Abbiegespuren nur in der durchgehenden Straße: Kreuzung mit einspurigen Seitenarmen; freier Rechtsabbieger endet am Rand", TurnLanesThroughOnly),
    ("Kurze Straße läuft spitz in eine andere: führt stattdessen quer hinüber, Einmündung dort", ShortFlatLinkStraightened),
    ("Fußweg am Haus auf einem Parkplatz: Ecke zur Fahrgasse bleibt eckig", PathCornerOnCarPark),
    ("Schotterweg geradeaus, die Straße biegt ab und läuft neben ihm weiter: durchgehend ist der Schotterweg", DirtThroughBesideRoad),
    ("Scharfe Ecke zwischen langen Geraden: enger Bogen; Zufahrt an der Ecke zweigt von der Straße ab, setzt sie nicht fort", SharpCorners),
    ("Anschlussbogen an einem Schotterweg dicht an der Hauswand: nur auf Wunsch durch die Ecke des Hauses", LeadPastHouse),
};

int failed = 0, run = 0;
// optional: nur Tests, deren Name den Text enthält (dotnet run -- <text>)
var only = args.Length > 0 ? args[0] : null;
foreach (var (name, body) in tests)
{
    if (only is not null && !name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
    run++;
    try
    {
        body();
        Console.WriteLine($"ok    {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FEHLER {name}: {ex.GetType().Name}: {ex.Message}");
    }
}
Console.WriteLine(failed == 0 ? $"{run} Tests bestanden." : $"{failed} von {run} Tests fehlgeschlagen.");
return failed == 0 ? 0 : 1;

// ---------------------------------------------------------------- Hilfen

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static string ShippedMapping() =>
    Path.Combine(AppContext.BaseDirectory, "mapping.jsonc");

static string ShippedBuildings() =>
    Path.Combine(AppContext.BaseDirectory, "buildings.jsonc");

// Mitte der Modell-Bounding-Box in der Welt (x/z)
static Vector2 ModelCenter(Model m, BuildingModel bm)
{
    var local = new Vector3((bm.Min[0] + bm.Max[0]) / 2 * m.Scale.X, 0, (bm.Min[2] + bm.Max[2]) / 2 * m.Scale.Z);
    var c = m.Node.Position + Vector3.Transform(local, m.Node.Rotation);
    return new Vector2(c.X, c.Z);
}

static RunEntry MakeRun(int from, int to, string highway, string role = "core", bool oneway = false,
                    bool bridge = false) =>
    new() { From = from, To = to, Highway = highway, Role = role, Oneway = oneway, Bridge = bridge };

static RoadEntry MakeRoad(string id, double[][] pts, params RunEntry[] runs) =>
    new() { Id = id, Role = runs[0].Role, Points = pts.ToList(), Runs = runs.ToList(),
            LengthM = pts.Zip(pts.Skip(1), (a, b) => Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[1] - a[1], 2)
                                                                   + Math.Pow(b[2] - a[2], 2))).Sum() };

static double[][] Line(int n, double step, double y = 0) =>
    Enumerable.Range(0, n).Select(i => new[] { 1000.0, y, 2000.0 - i * step }).ToArray();

static IntermediateFile Sample()
{
    var motorway = MakeRoad("c0p0", Line(6, 100),
        MakeRun(0, 2, "motorway", oneway: true), MakeRun(2, 3, "motorway", oneway: true, bridge: true),
        MakeRun(3, 5, "motorway", oneway: true));
    var b = MakeRoad("c1p0", new[] { new[] { 0.0, 0, 0 }, new[] { 50.0, 0, 0 }, new[] { 100.0, 0, 10 } },
        MakeRun(0, 2, "primary"));
    return new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [b, motorway],
    };
}

// ---------------------------------------------------------------- Tests

static TruckLib.Models.Ppd.PrefabDescriptor ThreeArmPpd(params string[] semaphoreProfiles)
{
    // Einmündung: drei Knoten 10 m um den Mittelpunkt, Richtung jeweils nach außen
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    foreach (var (p, d) in new[] { (new Vector3(0, 0, 10), Vector3.UnitZ), (new Vector3(10, 0, 0), Vector3.UnitX),
                                   (new Vector3(-10, 0, 0), -Vector3.UnitX) })
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = p, Direction = d });
    foreach (var sp in semaphoreProfiles)
        ppd.Semaphores.Add(new TruckLib.Models.Ppd.Semaphore { Profile = sp });
    return ppd;
}

static void TrackCrossingParts()
{
    var map = new Map();
    Prefab Add(float x) => Prefab.Add(map, new Vector3(x, 0, 0), "mod_ger_47", ThreeArmPpd());
    var road = Add(0); var plain = Add(500); var dashes = Add(1000); var zebra = Add(1500);
    AreaEntry At(Prefab p, string kind) => new() { Kind = kind, Points = [[p.Nodes[0].Position.X, p.Nodes[0].Position.Z]] };
    PrefabParts.Apply(map, [At(zebra, "zebra_crossing")], null, new HashSet<Prefab> { plain, dashes, zebra }, [At(dashes, "marked_crossing")]);
    bool Has(Prefab p) => new[] { "_midlines", "_giveroad", "_parking" }.All(x => p.AdditionalParts.Any(t => t.ToString() == x));
    Check(Has(road), "Landstraße: Zusatzteile fehlen");
    Check(plain.AdditionalParts.Count == 0 && PrefabParts.Bare == 1, "Feldwegkreuzung ohne Markierung in OSM hat Zusatzteile");
    Check(Has(dashes) && Has(zebra), "Feldwegkreuzung mit Markierung in OSM ohne Zusatzteile");
    // Einmündung in eine Rastplatz-Fahrgasse (beide Spiegelbilder): Look und Zusatzteile wie im Editor gewählt
    foreach (var def in new[] { RestAreas.TeeR, RestAreas.TeeL })
    {
        using var src = FakePrefabs((def.Prefab, [(new(0, 0, 10), Vector3.UnitZ), (new(10, 0, 0), Vector3.UnitX), (new(-10, 0, 0), -Vector3.UnitX)]));
        var m = new Map(); var tee = Prefab.Add(m, Vector3.Zero, def.Prefab.Unit, src.Get(def.Prefab.PpdPath));
        PrefabFootprint.Register(tee, src.Get(def.Prefab.PpdPath));
        PrefabParts.Apply(m, [], src);
        Check(def.Prefab.Look == "asp_rough_04" && tee.AdditionalParts.Select(t => t.ToString()).Order().SequenceEqual(["_crs", "_prk"]), $"{def.Prefab.Unit}: {string.Join(" ", tee.AdditionalParts)}");
    }
}

static void TrafficSignalSwitchesSemaphoresOn()
{
    // Einmündung mit Ampelplätzen und OSM-Ampel am Knoten: Profil der Plätze, Zusatzteil _semaphores und das
    // Prefab-Flag „Ampeln“ (kDOP-Bit 19) – ohne das Flag stellt das Spiel trotz Profil keine Ampeln auf.
    // Zweite Einmündung ohne Ampelplätze: kein Profil, kein Flag, Meldung.
    var map = new Map();
    var ppd = ThreeArmPpd("cr_t1x1t", "cr_t1x1t", "cr_1x1");
    var pf = Prefab.Add(map, new Vector3(100, 0, 100), "ch_14001", ppd);
    var bare = Prefab.Add(map, new Vector3(400, 0, 100), "ch_42010", ThreeArmPpd());
    PrefabFootprint.Reset();
    PrefabFootprint.Register(pf, ppd);
    PrefabFootprint.Register(bare, ThreeArmPpd());
    try
    {
        var at = (Vector3 c) => new AreaEntry { Kind = "traffic_signals", Points = [[c.X, c.Z + 3]] };
        // Fußgängerampel neben der Einmündung: allein keine Kreuzungsampel, ab zwei schon
        AreaEntry Walk(int n) { var a = at(pf.Nodes[n].Position); a.Kind = TrafficSignals.Pedestrian; return a; }
        Check(TrafficSignals.Apply(map, [Walk(0)]).Set == 0 && !ItemFlags.Get(pf, ItemFlags.PrefabSemaphores), "Fußgängerampel regelt die Kreuzung");
        Check(TrafficSignals.Apply(map, [Walk(0), Walk(1)]).Set == 1, "Haltlinien mit Überweg zählen nicht");
        var (set, missing) = TrafficSignals.Apply(map, [at(pf.Nodes[0].Position), at(bare.Nodes[0].Position)]);
        Check(set == 1 && missing.Count == 1, $"gesetzt {set}, gemeldet {missing.Count} (erwartet 1/1)");
        Check(pf.SemaphoreProfile.ToString() == "cr_t1x1t", $"Profil {pf.SemaphoreProfile}");
        Check(pf.AdditionalParts.Any(t => t.ToString() == "_semaphores"), "Zusatzteil _semaphores fehlt");
        Check(ItemFlags.Get(pf, ItemFlags.PrefabSemaphores), $"Flag „Ampeln“ fehlt (Flags {ItemFlags.Bits(pf):X8})");
        Check(ItemFlags.Bits(pf) == 1u << ItemFlags.PrefabSemaphores, $"weitere Flags gesetzt: {ItemFlags.Bits(pf):X8}");
        Check(!ItemFlags.Get(bare, ItemFlags.PrefabSemaphores) && string.IsNullOrEmpty(bare.SemaphoreProfile.ToString()),
              "Prefab ohne Ampelplätze hat Profil oder Flag");
        // Speichern und neu laden: Flag und Profil stehen in der Datei
        var dir = Path.Combine(Path.GetTempPath(), "osm2ets-signals-" + Guid.NewGuid().ToString("N"));
        try
        {
            map.Save(dir, "signals", true);
            var again = Map.Open(Path.Combine(dir, "signals.mbd"));
            var pf2 = (Prefab)again.MapItems[pf.Uid];
            Check(ItemFlags.Get(pf2, ItemFlags.PrefabSemaphores), "Flag „Ampeln“ nach dem Laden weg");
            Check(pf2.SemaphoreProfile.ToString() == "cr_t1x1t", $"Profil nach dem Laden {pf2.SemaphoreProfile}");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
    finally { PrefabFootprint.Reset(); }
}

static void RailWrittenAsTrack()
{
    // Gleis (Pseudo-Klasse railway, Rolle rail) neben der Autobahn: eingleisig blke34, zweigleisig
    // blke33 (lanes = Gleiszahl); nicht auf Karte/Navi, KI-Verkehr (Züge) an, an den abgeschnittenen
    // Enden keine Sperrbaken; Gleisknoten tragen das Land.
    var cfg = MappingConfig.Load(ShippedMapping());
    var input = Sample();
    input.Profile = "de";
    RunEntry Rail(int from, int to, int tracks) => new() { From = from, To = to, Highway = MapWriter.RailClass, Role = "rail", Lanes = tracks };
    var one = MakeRoad("r1", [[1100.0, 0, 2000], [1100.0, 0, 1700], [1100.0, 0, 1400]], Rail(0, 2, 1));
    var two = MakeRoad("r2", [[1200.0, 0, 2000], [1200.0, 0, 1600]], Rail(0, 1, 2));
    // Überholgleis: dasselbe Modell ohne Züge; Einzelgleise 2,75 m rechts der OSM-Linie (nach Norden: Osten), weil das Modell links davon liegt
    var side = MakeRoad("r3", [[1105.5, 0, 2000], [1105.5, 0, 1400]], Rail(0, 1, 1)); side.Runs[0].Service = "siding";
    foreach (var r in new[] { one, two, side }) { r.Role = "rail"; r.Start = new EndInfo { Kind = "cut", Open = true }; r.End = new EndInfo { Kind = "cut", Open = true }; }
    input.Roads.AddRange([one, two, side]);
    var (map, _) = MapWriter.Build(input, cfg);
    var loop = map.MapItems.Values.OfType<Road>().Where(r => r.RoadType.ToString() == "blke31").ToList();
    Check(loop.Count > 0 && loop.All(r => !r.AiVehicles && !r.ShowInUiMap && MathF.Abs(r.Node.Position.X - 1108.25f) < 0.1f), $"Überholgleis: {loop.Count} Stücke bei {loop.FirstOrDefault()?.Node.Position.X}");
    var rails = map.MapItems.Values.OfType<Road>().Where(r => r.RoadType.ToString() is "blke34" or "blke33").ToList();
    Check(rails.Any(r => r.RoadType.ToString() == "blke34") && rails.Any(r => r.RoadType.ToString() == "blke33"),
          "Gleisstücke: " + string.Join(", ", rails.Select(r => r.RoadType.ToString())));
    Check(rails.All(r => !r.ShowInUiMap && r.GpsAvoid && r.AiVehicles && !r.Secret), "Flags der Gleise");
    Check(!map.MapItems.Values.OfType<Buildings>().Any(), "Sperrbaken an Gleisenden");
    Check(rails.All(r => r.Node.ForwardCountry == 5 && r.ForwardNode.BackwardCountry == 5), "Land an Gleisknoten");
}

static void LevelCrossingsPlaced()
{
    // Bahnübergänge: Gleis mit Lücke an der befahrbaren Straße, quer, schräg, zweigleisig und als zwei einzelne Gleise; am Feldweg und bei zu
    // wenig Platz bleibt alles, wie es war
    var cfg = MappingConfig.Load(ShippedMapping());
    static Vector3 Dir(double deg) => new((float)Math.Sin(deg * Math.PI / 180), 0, -(float)Math.Cos(deg * Math.PI / 180));
    using var src = FakePrefabs(
        (Junctions.RAIL1.Prefab, [(new(0, 0.34f, 7.5f), Dir(0)), (new(-8.75f, 0, 2.75f), Dir(90)), (new(0, 0.34f, -7.5f), Dir(180)), (new(8.75f, 0, 2.75f), Dir(-90))]),
        (Junctions.RAIL1N.Prefab, [(new(-2.35f, 0.34f, 0), Dir(0)), (new(-8.25f, 0, -4.75f), Dir(90)), (new(-2.35f, 0.34f, -15), Dir(180)), (new(3.55f, 0, -4.75f), Dir(-90))]),
        (Junctions.RAIL1V.Prefab, [(new(0, 0, 0), Dir(0)), (new(-5.5f, -0.45f, -1.75f), Dir(90)), (new(0, 0, -9), Dir(180)), (new(5.5f, -0.45f, -1.75f), Dir(-90))]),
        (Junctions.RAIL1Y.Prefab, [(new(0, 0.34f, 0), Dir(0)), (new(-11.29f, 0, -14.7f), Dir(60)), (new(0, 0.34f, -22.74f), Dir(180)), (new(8.54f, 0, -3.28f), Dir(-120))]),
        (Junctions.RAIL2.Prefab, [(new(0, 0.34f, 0), Dir(0)), (new(-8.75f, 0, -10.5f), Dir(90)), (new(0, 0.34f, -21), Dir(180)), (new(8.75f, 0, -10.5f), Dir(-90))]),
        (Junctions.RAIL2Y.Prefab, [(new(0, 0.34f, 0), Dir(0)), (new(-12.16f, 0.03f, -30.21f), Dir(135)), (new(0, 0.34f, -36.11f), Dir(180)), (new(12.16f, 0.03f, -5.91f), Dir(-45))]),
        (Junctions.RAIL2M.Prefab, [(new(0, 0.34f, 0), Dir(0)), (new(-12.16f, 0.03f, -5.91f), Dir(45)), (new(0, 0.34f, -36.11f), Dir(180)), (new(12.16f, 0.03f, -30.21f), Dir(-135))]));
    EndInfo Cut() => new() { Kind = "cut" };
    // Straße nach Osten durch den Ursprung; Gleis in Richtung deg (0 = Norden, im Uhrzeigersinn), beiderseits gap m unterbrochen (0: läuft durch)
    (List<RoadEntry> Roads, List<Junctions.Plan> Plans, int Set, List<string> Skipped) Run(double deg, int lanes, double gap, double[] at, string hw = "tertiary", double east = 200, bool narrow = false, string role = "core", string? barrier = null)
    {
        var road = MakeRoad("s", [[-200.0, 0, 0], [0.0, 0, 0], [east, 0, 0]], new RunEntry { From = 0, To = 2, Highway = hw, Role = role, Lanes = 2, Narrow = narrow });
        road.Start = Cut(); road.End = Cut();
        var roads = new List<RoadEntry> { road }; var d = Dir(deg); double off = lanes > 1 ? 0 : 2.75;
        double[] Pt(double x, double s) => [x + d.X * s - d.Z * off, 0.2, d.Z * s + d.X * off];
        foreach (double x in at)
        {
            RoadEntry T(string id, double a, double b) { var t = MakeRoad(id + x, [Pt(x, a), Pt(x, (a + b) / 2), Pt(x, b)], new RunEntry { From = 0, To = 2, Highway = MapWriter.RailClass, Role = "rail", Lanes = lanes }); t.Role = "rail"; t.Start = Cut(); t.End = Cut(); return t; }
            if (gap > 0) roads.AddRange([T("a", -200, -gap), T("b", gap, 200)]); else roads.Add(T("a", -200, 230));
        }
        Junctions.Reset(); var plans = new List<Junctions.Plan>();
        var (set, skipped) = Junctions.LevelCrossings(roads, plans, x => cfg.Resolve(x).Offset, x => x.Narrow ? "ger4" : cfg.Resolve(x).RoadType, src, [new() { Position = [0, 0], Barrier = barrier }]);
        return (roads, plans, set, skipped);
    }
    static float Flat(Vector3 a, double[] b) => Vector2.Distance(new(a.X, a.Z), new((float)b[0], (float)b[2]));
    foreach (double gap in new[] { 15.0, 0 })
        foreach (var (deg, lanes, want) in new[] { (0.0, 1, Junctions.RAIL1), (180, 1, Junctions.RAIL1), (10, 1, Junctions.RAIL1), (0, 2, Junctions.RAIL2), (180, 2, Junctions.RAIL2), (45, 2, null), (-45, 2, null), (30, 1, null), (-30, 1, null) })
        {
            var (roads, plans, set, skipped) = Run(deg, lanes, gap, [0]); string what = $"Gleis {deg}°, {lanes} Gleise, Lücke {gap}";
            Check(set == 1 && plans.Count == 1 && skipped.Count == 0, $"{what}: {set} gesetzt, {string.Join(", ", skipped)}");
            var p = plans[0]; Check(want is null || p.Def == want, $"{what}: {p.Def.Prefab.Unit}");
            var roadMid = (p.NodePos[0] + p.NodePos[2]) / 2; Check(MathF.Abs(roadMid.X) < 0.3f && MathF.Abs(roadMid.Z) < 0.3f, $"{what}: Mitte {roadMid}");
            // wie in der .ppd und der SCS-Karte: das Gleis tiefer als die Straße
            Check(p.NodePos[0].Y - p.NodePos[1].Y > 0.3f && p.NodePos[2].Y - p.NodePos[3].Y > 0.3f, $"{what}: Gleis liegt {p.NodePos[1].Y - p.NodePos[0].Y:0.00} m über der Straße");
            // jeder Arm endet genau an seinem Knoten und läuft in dessen Richtung; das Gleis hinein an 1, heraus an 3
            Check(p.Arms.Length == 4 && roads.Count == 4, $"{what}: {p.Arms.Length} Arme, {roads.Count} Straßen");
            for (int i = 0; i < 4; i++)
            {
                var r = p.Arms[i].Road; var n = p.NodePos[p.NodeOf[i]]; bool st = Flat(n, r.Points[0]) < 0.01f; var inw = p.Inward[p.NodeOf[i]];
                Check(st || Flat(n, r.Points[^1]) < 0.01f, $"{what}: Arm {i} hängt nicht am Knoten");
                var a = MapWriter.ToVector(r.Points[st ? 1 : ^2]) - n; a.Y = 0;
                Check(Vector3.Dot(Vector3.Normalize(a), -inw) > 0.98f, $"{what}: Arm {i} läuft schräg weg ({Vector3.Dot(Vector3.Normalize(a), -inw):0.00})");
                Check((st ? r.Start : r.End)!.Kind == "prefab" && MathF.Abs((float)r.Points[st ? 0 : ^1][1] - n.Y) < 0.01f, $"{what}: Arm {i} Ende");
                if (i >= 2 && lanes == 1) Check(p.NodeOf[i] == (st ? 3 : 1), $"{what}: Zug fährt falsch herum hinein");
                if (p.NodeOf[i] == p.Origin) Check(!st, $"{what}: Straße beginnt am Ursprung");
                // das Spiel staucht die Vorlage auf die Länge eines Stücks: kein Gleisstück darf kürzer als 5 m sein
                if (i >= 2) Check(r.Points.Zip(r.Points.Skip(1), (x, y) => Math.Sqrt(Math.Pow(x[0] - y[0], 2) + Math.Pow(x[2] - y[2], 2))).Min() > 5, $"{what}: kurzes Gleisstück");
            }
        }
    // Gehweg der Straße (nach Osten gezeichnet): Ecken auf seiner Seite, rechts ist Süden
    foreach (var (side, north, south) in new[] { ("both", true, true), ("right", false, true), ("left", true, false), (null, false, false) })
        foreach (double deg in new[] { 0.0, 180 })
        {
            var p = Run(deg, 1, 15, [0]).Plans.Single(); foreach (var x in p.Arms.Take(2).SelectMany(a => a.Road.Runs)) x.Sidewalk = side;
            for (int k = 0; k < 4; k++)
            {
                var (a, b) = Junctions.CornerNodes(k, 4); float z = p.NodePos[a % 2 == 1 ? a : b].Z;      // Gleisknoten der Ecke
                Check(Junctions.WalkAtCorner(p, k) == (z > 0 ? south : north), $"Gehweg {side ?? "-"}, Gleis {deg}°: Ecke {k} bei z = {z:0}");
            }
        }
    // schmale Straße: das schmale Prefab, bei zwei Gleisen und spitzem Winkel das breite (dessen Straßenknoten einen Übergang bekommen)
    foreach (var (deg, lanes, want) in new[] { (0.0, 1, Junctions.RAIL1N), (180, 1, Junctions.RAIL1N), (25, 1, Junctions.RAIL1N), (-40, 1, Junctions.RAIL1Y), (0, 2, Junctions.RAIL2) })
    {
        var n = Run(deg, lanes, 15, [0], narrow: true);
        if (n.Set == 0 && deg == -40) n = Run(40, lanes, 15, [0], narrow: true);      // das schräge gibt es nur in eine Richtung
        Check(n.Set == 1 && n.Plans[0].Def == want, $"schmale Straße {deg}°, {lanes} Gleise: {n.Plans.FirstOrDefault()?.Def.Prefab.Unit} {string.Join(", ", n.Skipped)}");
        var c = (n.Plans[0].NodePos[0] + n.Plans[0].NodePos[2]) / 2; Check(MathF.Abs(c.X) < 0.3f && MathF.Abs(c.Z) < 0.3f, $"schmales Prefab nicht mittig: {c}");
        Check(Junctions.WideArm(want, 0) == (want != Junctions.RAIL1N) && !Junctions.WideArm(want, 1), "Übergang am falschen Arm");
    }
    // schmales Sichtstück: kurzes Prefab ohne Haltlinien, mittig, ohne Übergang breit → schmal
    var seen = Run(0, 1, 0, [0], narrow: true, role: "visible"); var sc = (seen.Plans.Single().NodePos[0] + seen.Plans[0].NodePos[2]) / 2;
    Check(seen.Plans[0].Def == Junctions.RAIL1V && !Junctions.WideArm(Junctions.RAIL1V, 0) && Junctions.IsLevelCrossing("blkw_1401b") && MathF.Abs(sc.X) < 0.3f && MathF.Abs(sc.Z) < 0.3f, $"schmales Sichtstück: {seen.Plans[0].Def.Prefab.Unit}, Mitte {sc}");
    Check(Run(0, 1, 0, [0], narrow: true, role: "visible", barrier: "half").Plans.Single() is { Barrier: "half" } hb && hb.Def == Junctions.RAIL1N, "Halbschranke am schmalen Sichtstück: Prefab ohne Schranken");
    // zwei einzelne Gleise nebeneinander: ein zweigleisiges Prefab, jedes Gleis endet an seinen Schienen
    var two = Run(0, 1, 15, [-2.3, 2.3]);
    Check(two.Set == 1 && two.Plans[0].Def == Junctions.RAIL2 && two.Plans[0].Arms.Length == 2, $"Gleispaar: {string.Join(", ", two.Skipped)}");
    foreach (var (id, x) in new[] { ("a-2.3", -3.0), ("a2.3", 3.0) })
        Check(two.Roads.Single(r => r.Id == id.Replace(".", 2.3.ToString().Substring(1, 1))) is var t && Math.Abs(t.Points[^1][0] - x - 2.75) < 0.05 && Math.Abs(t.Points[^1][2] - 8.75) < 0.05, $"Gleis {id} endet bei {t.Points[^1][0]:0.00}, {t.Points[^1][2]:0.00}");
    foreach (var (deg, hw, east, why) in new[] { (0.0, "track", 200.0, "unbefestigt"), (0, "tertiary", 8, "zu nah"), (65, "tertiary", 200, "Winkel") })
    {
        var r = Run(deg, 1, 15, [0], hw, east);
        Check(r.Set == 0 && r.Skipped.Count == 1 && r.Skipped[0].Contains(why) && r.Roads.Count == 3 && r.Roads[0].Points.Count == 3, $"{why}: {r.Set}, {string.Join(", ", r.Skipped)}");
    }
    Junctions.Reset();
}

static void BuildingCatalogShipped()
{
    var cat = BuildingCatalog.Load(ShippedBuildings());
    var kinds = new HashSet<string> { "house", "apartments", "garage", "shed", "industrial", "commercial", "retail", "farm", "church", "silo", "greenhouse", "toilets", "dealer", "fuel_shop" };
    Check(cat.Models.Count > 100, $"nur {cat.Models.Count} Modelle");
    Check(cat.Models.All(m => kinds.Contains(m.Kind)), "unbekannte Art");
    Check(cat.Models.Select(m => (m.Token, m.Variant)).Distinct().Count() == cat.Models.Count, "doppelte Modell/Variante");
    Check(cat.Models.All(m => m.Looks.Count > 0 && m.Variant != ""), "Modell ohne Looks oder Variante");
    foreach (var k in new[] { "house", "apartments", "industrial", "shed" })
        Check(cat.Models.Any(m => m.Kind == k && m.Country == "de"), $"kein deutsches Modell für {k}");
    // gewöhnliches Einfamilienhaus 12 × 9 m: deutsches Modell, ein Stück, je Achse höchstens ±15 %
    var ch = OsmBuildings.Choose(cat, "house", 12, 9, null, "w1");
    Check(ch is not null && ch.Model.Country == "de" && ch.Tiles == 1, $"Haus: {ch?.Model.Token} ({ch?.Model.Country})");
    foreach (var f in new[] { ch!.ScaleLong, ch.ScaleShort, ch.ScaleY })
        Check(f >= 1 / OsmBuildings.MaxScale - 1e-3f && f <= OsmBuildings.MaxScale + 1e-3f, $"Skalierung {f}");
    // gleiche Wahl für dieselbe OSM-ID, Streuung über mehrere IDs (Modell, Variante, Look)
    Check(OsmBuildings.Choose(cat, "house", 12, 9, null, "w1")!.Model == ch.Model, "Wahl nicht stabil");
    var picks = Enumerable.Range(0, 40).Select(i => OsmBuildings.Choose(cat, "house", 12, 9, null, $"w{i}")!.Model).ToList();
    Check(picks.Select(p => p.Token).Distinct().Count() > 1, "keine Abwechslung bei den Modellen");
    Check(picks.Select(p => (p.Token, p.Variant)).Distinct().Count() > picks.Select(p => p.Token).Distinct().Count(), "keine Abwechslung bei den Varianten");
    var looks = Enumerable.Range(0, 40).Select(i => OsmBuildings.LookFor(picks[i], $"w{i}")).ToList();
    Check(looks.Select((l, i) => picks[i].Looks.Contains(l)).All(x => x) && looks.Distinct().Count() > 1, "Looks nicht aus dem Modell oder ohne Abwechslung");
    // ohne Höhe in OSM kein Hochhaus; mit Höhe schon
    foreach (var (kind, usual) in new[] { ("house", 11f), ("apartments", 14f), ("commercial", 14f) })
        foreach (var (l, w) in new[] { (28.0, 28.0), (30.0, 20.0), (22.0, 22.0) })
            for (int i = 0; i < 20; i++)
                Check(OsmBuildings.Choose(cat, kind, l, w, null, $"h{i}") is not { } t || t.Model.Max[1] * t.ScaleY <= 2 * usual, $"{kind} {l} × {w} m ohne Höhe: {OsmBuildings.Choose(cat, kind, l, w, null, $"h{i}")?.Model.Token}");
    Check(Enumerable.Range(0, 20).Any(i => OsmBuildings.Choose(cat, "apartments", 28, 28, 53, $"h{i}") is { } t && t.Model.Max[1] * t.ScaleY > 40), "Hochhaus mit 53 m Höhe nicht gefunden");
    // WC-Haus eines Rastplatzes: das Modell deutscher Rastplätze, obwohl das Rechteck in OSM etwas abweicht
    Check(OsmBuildings.Choose(cat, "toilets", 10.5, 8.7, null, "w3") is { Model.Token: "dlc_fr_139", Tiles: 1 }, "WC-Haus nicht gefunden");
    // Einzelgarage 6 × 3,5 m und Häuschen 8 × 7,5 m: im zweiten Anlauf stärker verkleinert; ein Büro dieser Größe nicht
    Check(OsmBuildings.Choose(cat, "garage", 6, 3.5, null, "w4") is { Tiles: 1 } gar && gar.ScaleLong >= OsmBuildings.SmallMinScale - 1e-3f && gar.ScaleShort >= OsmBuildings.SmallMinScale - 1e-3f, "Einzelgarage ohne Modell");
    Check(OsmBuildings.Choose(cat, "house", 8, 7.5, null, "w5") is not null, "kleines Haus ohne Modell");
    Check(OsmBuildings.Choose(cat, "commercial", 8, 7.5, null, "w6") is null, "kleines Büro bekam ein zu großes Modell");
    // Winzige Hütte (2 × 1,5 m): kein Modell passt
    Check(OsmBuildings.Choose(cat, "shed", 2, 1.5, null, "w2") is null, "Hütte 2 × 1,5 m bekam ein Modell");
    // Gewächshäuser: Module 9,3 m breit; jede Breite ab 6,5 m lässt sich treffen (0,7…1,45), große Anlagen
    // aus vielen Modulen, Höhe höchstens ±15 %
    foreach (var (l, w, rmin, rmax) in new[] { (57.0, 9.4, 1, 1), (30.0, 13.0, 1, 1), (30.0, 14.0, 2, 2), (120.0, 50.0, 4, 4), (200.0, 140.0, 10, 11) })
    {
        var g = OsmBuildings.Choose(cat, "greenhouse", l, w, null, $"g{l}x{w}");
        Check(g is not null && g.Model.Kind == "greenhouse" && g.Rows >= rmin && g.Rows <= rmax && g.Tiles <= OsmBuildings.GreenhouseMaxTiles
              && MathF.Abs(g.Rows * g.Model.Short * g.ScaleShort - (float)w) < 0.01f && MathF.Abs(g.Tiles * g.Model.Long * g.ScaleLong - (float)l) < 0.01f
              && g.ScaleY is >= 0.86f and <= 1.16f, $"Gewächshaus {l} × {w}: {g?.Model.Token} {g?.Tiles}×{g?.Rows}, Höhe {g?.ScaleY}");
    }
    Check(OsmBuildings.Choose(cat, "greenhouse", 5, 3, null, "g1") is null, "Gartengewächshaus bekam ein Modul");
}

static void BuildingPlacedFacingStreet()
{
    // Autobahn längs z bei x = 1000 (Sample). Haus 40 m östlich, Längsseite längs z, Straße (OSM) im
    // Osten: ein Modell, Bounding-Box-Mitte auf der OSM-Mitte, Längsachse längs z, lokale −z (Katalog:
    // front) nach Osten. Ein zweites Haus quer über der Fahrbahn bleibt weg.
    var cfg = MappingConfig.Load(ShippedMapping());
    var cat = BuildingCatalog.Load(ShippedBuildings());
    var input = Sample();
    input.Buildings.Add(new BuildingEntry { Osm = "w1", Kind = "house", Center = [1040, 1800], Length = 12, Width = 9, Angle = 90, Street = [1, 0] });
    input.Buildings.Add(new BuildingEntry { Osm = "w2", Kind = "house", Center = [1000, 1650], Length = 12, Width = 9, Angle = 0 });
    var (map, _) = MapWriter.Build(input, cfg, buildings: cat);
    var models = map.MapItems.Values.OfType<Model>().ToList();
    Check(models.Count == 1, $"{models.Count} Modelle statt 1");
    var m = models[0];
    var bm = cat.Models.Single(x => x.Token == m.Name.ToString() && x.Variant == m.Variant.ToString());
    Check(bm.Looks.Contains(m.Look.ToString()), $"Look {m.Look} nicht im Modell");
    var c = ModelCenter(m, bm);
    Check(Vector2.Distance(c, new Vector2(1040, 1800)) < 0.05f, $"Mitte {c}");
    var front = Vector3.Transform(cat.Front == "-z" ? -Vector3.UnitZ : Vector3.UnitZ, m.Node.Rotation);
    var longAxis = Vector3.Transform(bm.LongIsX ? Vector3.UnitX : Vector3.UnitZ, m.Node.Rotation);
    Check(MathF.Abs(longAxis.Z) > 0.999f, $"Längsachse {longAxis}");
    Check(bm.LongIsX ? front.X > 0.999f : front.Z * front.Z > 0.998f, $"Vorderseite {front} (Modell {bm.Token})");
    Check(m.Scale.X > 0 && MathF.Abs(m.Scale.X - 1) <= 0.151f && MathF.Abs(m.Scale.Z - 1) <= 0.151f, $"Skalierung {m.Scale}");
}

static void LongHallTiled()
{
    // Halle 150 × 30 m: länger als jedes Hallenmodell (+15 %) – mehrere gleiche Modelle längs, zusammen so
    // lang wie die Halle, alle gleich gedreht, Mitten auf der Längsachse
    var cfg = MappingConfig.Load(ShippedMapping());
    var cat = BuildingCatalog.Load(ShippedBuildings());
    var ch = OsmBuildings.Choose(cat, "industrial", 150, 30, null, "w9");
    Check(ch is not null && ch.Tiles >= 2, $"Halle: {ch?.Model.Token} × {ch?.Tiles}");
    Check(MathF.Abs(ch!.ScaleLong * ch.Model.Long * ch.Tiles - 150) < 0.5f, "Gesamtlänge");
    var input = Sample();
    input.Buildings.Add(new BuildingEntry { Osm = "w9", Kind = "industrial", Center = [1200, 1700], Length = 150, Width = 30, Angle = 90 });
    var (map, _) = MapWriter.Build(input, cfg, buildings: cat);
    var models = map.MapItems.Values.OfType<Model>().ToList();
    Check(models.Count == ch.Tiles * ch.Rows, $"{models.Count} Modelle statt {ch.Tiles} × {ch.Rows}");
    Check(models.All(x => x.Name.ToString() == ch.Model.Token && x.Variant.ToString() == ch.Model.Variant
                          && x.Look == models[0].Look && x.Node.Rotation == models[0].Node.Rotation), "verschiedene Modelle/Varianten/Looks/Drehungen");
    var cs = models.Select(x => ModelCenter(x, ch.Model)).OrderBy(v => v.Y).ToList();
    Check(MathF.Abs(cs.Average(v => v.X) - 1200) < 0.05f && MathF.Abs(cs.Max(v => v.X) - cs.Min(v => v.X) - (30 - 30f / ch.Rows)) < 0.1f, "Reihen quer falsch");
    Check(MathF.Abs(cs[^1].Y - cs[0].Y - (150 - 150f / ch.Tiles)) < 0.1f, "Abstand der äußeren Stücke");
}

static void WideHallTiled()
{
    // breiter als jedes Modell (+15 %): Reihen quer; alle Stücke gleich, zusammen so groß wie der Markt
    var cfg = MappingConfig.Load(ShippedMapping());
    var cat = BuildingCatalog.Load(ShippedBuildings());
    var ch = OsmBuildings.Choose(cat, "retail", 126, 92, null, "w7");
    Check(ch is not null && ch.Rows >= 2, $"Markt: {ch?.Model.Token} {ch?.Tiles} × {ch?.Rows}");
    Check(MathF.Abs(ch!.ScaleShort * ch.Model.Short * ch.Rows - 92) < 0.5f && MathF.Abs(ch.ScaleLong * ch.Model.Long * ch.Tiles - 126) < 0.5f, "Gesamtmaße");
    var input = Sample();
    input.Buildings.Add(new BuildingEntry { Osm = "w7", Kind = "retail", Center = [1300, 1700], Length = 126, Width = 92, Angle = 90 });
    var (map, _) = MapWriter.Build(input, cfg, buildings: cat);
    Check(map.MapItems.Values.OfType<Model>().Count() == ch.Tiles * ch.Rows, "Stückzahl");
    // Wohnhäuser werden nicht quer zusammengesetzt
    Check(OsmBuildings.Choose(cat, "house", 12, 30, null, "w8") is not { Rows: > 1 }, "Haus quer zusammengesetzt");
}

// Kurvenknoten (x, z) aller Curve-Items samt Modell
static List<(Vector2 P, string Model)> CurveNodes(Map map) =>
    map.MapItems.Values.OfType<Curve>()
       .SelectMany(c => new[] { c.Node.Position, c.ForwardNode.Position }.Select(v => (new Vector2(v.X, v.Z), c.Subcurves[0].Model.ToString())))
       .ToList();

static void ForestWalls()
{
    // Nadelwald x 1100…1500, z 1500…1800 neben der Autobahn (Sample, x = 1000, z 1500…2000), Lichtung
    // x 1150…1200, z 1600…1650: Waldwände nur an Rändern bis 300 m neben der Autobahn, Reihen 1,5 … 18,5 m
    // innerhalb, vorn Unterholz, dahinter Fichte/Tanne; das Innere bleibt leer.
    var input = Sample();
    input.Forests.Add(new ForestEntry
    {
        Osm = "w1", Leaf = "needleleaved",
        Outer = [[1100, 1500], [1500, 1500], [1500, 1800], [1100, 1800]],
        Inner = [[[1150, 1600], [1200, 1600], [1200, 1650], [1150, 1650]]],
    });
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, result) = MapWriter.Build(input, cfg);
    var nodes = CurveNodes(map);
    Check(nodes.Count > 0, "keine Waldwand");
    float Edge(Vector2 p) => new[] { p.X - 1100, 1500 - p.X, p.Y - 1500, 1800 - p.Y }.Min();
    float Hole(Vector2 p) => MathF.Max(MathF.Max(1150 - p.X, p.X - 1200), MathF.Max(1600 - p.Y, p.Y - 1650));
    Check(nodes.All(n => Edge(n.P) >= 0.5f), "Knoten außerhalb des Waldes");
    Check(nodes.All(n => MathF.Min(Edge(n.P), Hole(n.P) > 0 ? Hole(n.P) : 99) <= Forests.RowOffsets[^1] + 0.6f), "Bäume im Waldinneren");
    Check(nodes.All(n => n.P.X <= 1000 + input.ForestNearM + 60), "Waldwand weiter als 300 m von der Straße");
    Check(nodes.Any(n => n.P.X < 1110 && n.Model == Forests.Undergrowth.Model), "kein Unterholz am Westrand");
    Check(nodes.Any(n => n.Model == "3l02v") && nodes.Any(n => n.Model == "3l00j"), "keine Fichten/Tannen");
    Check(nodes.Any(n => Hole(n.P) > 0 && Hole(n.P) < 20), "keine Wand an der Lichtung");
    Check(result.Warnings.Any(w => w.Contains("Info: Wälder: 1 Flächen")), "Info-Zeile fehlt");
}

static void ForestWallsAlongRoadThroughForest()
{
    // Mischwald x 800…1200, z 1500…2100 umschließt die Autobahn: Wände beiderseits der Fahrbahn, nicht auf ihr
    // und nicht näher als Fahrbahnrand + Freihaltezone; weiter als EdgeDepth vom Waldrand.
    var input = Sample();
    input.Forests.Add(new ForestEntry { Osm = "w2", Leaf = "mixed", Outer = [[800, 1450], [1200, 1450], [1200, 2100], [800, 2100]] });
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, _) = MapWriter.Build(input, cfg);
    var nodes = CurveNodes(map);
    var road = nodes.Where(n => MathF.Abs(n.P.X - 1000) < 100 && n.P.Y > 1550 && n.P.Y < 1950).ToList();
    Check(road.Any(n => n.P.X < 1000) && road.Any(n => n.P.X > 1000), "nicht beiderseits der Straße");
    Check(road.All(n => MathF.Abs(n.P.X - 1000) >= Forests.RoadClear), $"zu nah an der Fahrbahn: {road.Min(n => MathF.Abs(n.P.X - 1000)):0.0} m");
    Check(road.Max(n => MathF.Abs(n.P.X - 1000)) < 60, "Waldwand an der Straße zu tief");
}

static void TreeRowAsCurve()
{
    // Kurvenkette in einem Bogen um ein Hindernis: Stücke kürzen nicht darüber ab
    var arc = Enumerable.Range(0, 19).Select(i => new Vector2(40 * MathF.Cos(i * MathF.PI / 18), 40 * MathF.Sin(i * MathF.PI / 18))).ToList();
    bool Clear(Vector2 a, Vector2 b) => Enumerable.Range(0, 21).All(i => Vector2.Lerp(a, b, i / 20f).Length() > 39);
    var ma = new Map(); int plain = Forests.Chain(ma, arc, Forests.Undergrowth, "a", null); var mb = new Map(); int kept = Forests.Chain(mb, arc, Forests.Undergrowth, "b", null, Clear);
    static bool All(Map m, Func<Vector2, Vector2, bool> f) => m.MapItems.Values.OfType<Curve>().All(c => f(new(c.Node.Position.X, c.Node.Position.Z), new(c.ForwardNode.Position.X, c.ForwardNode.Position.Z)));
    Check(!All(ma, Clear) && All(mb, Clear) && kept >= plain && kept < 18, $"Bogen: {plain} bzw. {kept} Stücke");
    // Knick in einer langen Reihe: Auch der Bogen nach den Knotenrichtungen bleibt an der Reihe
    var bend = Enumerable.Range(0, 11).Select(i => new Vector2(5 * i, 0)).Concat(Enumerable.Range(1, 10).Select(i => new Vector2(50 + 2.5f * i, 4.33f * i))).ToList();
    var mc = new Map(); Forests.Chain(mc, bend, Forests.Undergrowth, "c", null);
    foreach (var c in mc.MapItems.Values.OfType<Curve>())
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f, t2 = t * t, t3 = t2 * t; Vector3 pa = c.Node.Position, pb = c.ForwardNode.Position; float len = Vector3.Distance(pa, pb);
            Vector3 F(INode n) => Vector3.Transform(-Vector3.UnitZ, n.Rotation) * len;
            var q = (2 * t3 - 3 * t2 + 1) * pa + (t3 - 2 * t2 + t) * F(c.Node) + (3 * t2 - 2 * t3) * pb + (t3 - t2) * F(c.ForwardNode);
            var w = new Vector2(q.X, q.Z) - new Vector2(50, 0); float off = MathF.Min(w.X <= 0 ? MathF.Abs(w.Y) : w.Length(), Vector2.Dot(w, new(0.5f, 0.866f)) >= 0 ? MathF.Abs(w.X * 0.866f - w.Y * 0.5f) : w.Length());
            Check(off < Forests.MaxBulge + 0.1f, $"Knick: Bogen {off:0.0} m neben der Reihe bei {q}");
        }
    // Laubbaum-Reihe quer über die Autobahn: eine Reihe Buchen, an der Fahrbahn unterbrochen
    var input = Sample();
    input.TreeRows.Add(new TreeRowEntry { Osm = "w3", Leaf = "broadleaved", Points = [[900, 1700], [1100, 1700]] });
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, _) = MapWriter.Build(input, cfg);
    var nodes = CurveNodes(map);
    Check(nodes.Count >= 4 && nodes.All(n => n.Model == Forests.TreeRow["broadleaved"].Model && MathF.Abs(n.P.Y - 1700) < 0.01f), "Baumreihe");
    Check(nodes.Any(n => n.P.X < 1000) && nodes.Any(n => n.P.X > 1000) && nodes.All(n => MathF.Abs(n.P.X - 1000) > Forests.RoadClear), "Fahrbahn nicht frei");
}

static void SingleTrees()
{
    // Eiche (genus), Tanne (needleleaved), toter Baum (leafless), 20-m-Laubbaum (Höhe → Eichenmodell, skaliert),
    // Laubbaum ohne Angaben (Buche oder Eiche, ±15 %), Baum mitten auf der Autobahn (weggelassen)
    var input = Sample();
    input.Trees.AddRange([
        new TreeEntry { Osm = "n1", Leaf = "broadleaved", Genus = "Quercus", Pos = [1100, 1700] },
        new TreeEntry { Osm = "n2", Leaf = "needleleaved", Pos = [1120, 1700] },
        new TreeEntry { Osm = "n3", Leaf = "leafless", Pos = [1140, 1700], Height = 8 },
        new TreeEntry { Osm = "n4", Leaf = "broadleaved", Pos = [1160, 1700], Height = 20 },
        new TreeEntry { Osm = "n5", Leaf = "broadleaved", Pos = [1180, 1700] },
        new TreeEntry { Osm = "n6", Leaf = "broadleaved", Pos = [1000, 1700] },
        new TreeEntry { Osm = "n8", Leaf = "broadleaved", Genus = "Fagus", Pos = [1000 - Forests.Index.HalfRoad(MappingConfig.Load(ShippedMapping()).Resolve(input.Roads[1].Runs[0])) - 1, 1800] },
    ]);
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, result) = MapWriter.Build(input, cfg);
    var models = map.MapItems.Values.OfType<Model>().ToDictionary(m => (int)MathF.Round(m.Node.Position.X), m => m);
    // n6 mitten auf der Autobahn: 10 m reichen nicht – weggelassen; n8 (Buche) 1 m neben dem Fahrbahnrand: verschoben
    Check(models.Count == 6 && !models.ContainsKey(1000), $"{models.Count} Bäume, auf der Fahrbahn: {models.ContainsKey(1000)}");
    var moved = map.MapItems.Values.OfType<Model>().Single(m => MathF.Abs(m.Node.Position.Z - 1800) <= Forests.MaxShift);
    Check(moved.Name.ToString() == "1036" && moved.Node.Position.X < 1000 - 2, $"verschobener Baum {moved.Node.Position} {moved.Name}");
    Check(models[1100].Name.ToString() == "122" && models[1120].Name.ToString() == "ibe_1u25" && models[1140].Name.ToString() == "shr_1z870", "Modellwahl");
    Check(models[1160].Name.ToString() == "122" && MathF.Abs(models[1160].Scale.Y - 20 / 19.58f) < 0.01f, $"20-m-Baum: {models[1160].Name} {models[1160].Scale}");
    Check(models[1180].Name.ToString() is "122" or "1036" && models[1180].Scale.X is >= 0.85f and <= 1.15f, "Laubbaum ohne Angaben");
    Check(models.Values.All(m => m.Look.ToString() == "default" && m.Variant.ToString() == "default" && m.Scale.X == m.Scale.Z), "Look/Variante/Maßstab");
    Check(result.Warnings.Any(w => w.Contains("Einzelbäume: 6 von 7 gesetzt (1 aus dem Weg verschoben")), "Info-Zeile");

    // Eiche 4 m neben dem Fahrbahnrand der Autobahn: ihre Krone (10 m) ragte zu weit über die Fahrbahn – Buche
    var st = cfg.Resolve(input.Roads[1].Runs[0]);
    float half = Forests.Index.HalfRoad(st);
    var input2 = Sample();
    input2.Trees.Add(new TreeEntry { Osm = "n7", Leaf = "broadleaved", Genus = "Quercus", Pos = [1000 + half + 4, 1700] });
    var (map2, _) = MapWriter.Build(input2, cfg);
    var oak = map2.MapItems.Values.OfType<Model>().Single();
    var tm = Forests.TreeModels.First(m => m.Token == oak.Name.ToString());
    float edge = MathF.Abs(oak.Node.Position.X - 1000) - half;
    Check(edge >= tm.Crown * oak.Scale.X - Forests.MaxOverhang - 0.01f, $"Krone ragt zu weit: {tm.Name} {edge:0.0} m");
    Check(Vector2.Distance(new Vector2(oak.Node.Position.X, oak.Node.Position.Z), new Vector2(1000 + half + 4, 1700)) <= Forests.MaxShift + 0.01f, "zu weit verschoben");
}

static void OrchardTrees()
{
    // Obstwiese x 1020…1120, z 1520…1580 neben der Autobahn (x = 1000), Längsseite 0°: Reihen in x-Richtung,
    // 100 m / 10 m = 10 Bäume je Reihe, 60 m / 12 m = 5 Reihen (Mitten z 1526 … 1574). Zweite Obstwiese 1,5 km
    // weit weg: keine Bäume.
    var input = Sample();
    input.Landcover.AddRange([
        new LandcoverEntry { Osm = "w1", Kind = "orchard", Outer = [[1020, 1520], [1120, 1520], [1120, 1580], [1020, 1580]], Angle = 0 },
        new LandcoverEntry { Osm = "w2", Kind = "orchard", Outer = [[2500, 1500], [2600, 1500], [2600, 1560], [2500, 1560]], Angle = 0 },
    ]);
    var (map, result) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    var apples = map.MapItems.Values.OfType<Model>().Where(m => m.Name.ToString() is "dlc_fr_314" or "dlc_fr_315").ToList();
    Check(apples.Count is >= 45 and <= 50, $"{apples.Count} Apfelbäume");
    Check(apples.All(m => m.Node.Position.X is >= 1022 and <= 1118 && m.Node.Position.Z is >= 1522 and <= 1578), "außerhalb der Obstwiese oder am Rand");
    Check(apples.Select(m => m.Name.ToString()).Distinct().Count() == 2, "nicht beide Apfelbäume");
    Check(apples.All(m =>
    {
        float r = ((m.Node.Position.Z - 1526) % Forests.OrchardRowGap + Forests.OrchardRowGap) % Forests.OrchardRowGap;
        return r <= Forests.OrchardJitter + 0.01f || r >= Forests.OrchardRowGap - Forests.OrchardJitter - 0.01f;
    }), "nicht in Reihen");
    Check(apples.All(m => m.Scale.X is >= 0.85f and <= 1.1f && m.Look.ToString() == "default" && m.Variant.ToString() == "default"), "Maßstab/Look");
    Check(result.Warnings.Any(w => w.Contains("Obstwiesen: 1 von 2 mit")), "Info-Zeile");
    // Obstbäume vertreten keine anderen Laubbäume; Gattung Malus → Apfelbaum
    Check(Forests.PickTree(new TreeEntry { Osm = "n1", Leaf = "broadleaved", Height = 6 }).Model.Token is "1036" or "122", "6-m-Laubbaum ohne Gattung als Apfelbaum");
    Check(Forests.PickTree(new TreeEntry { Osm = "n2", Leaf = "broadleaved", Genus = "Malus" }).Model.Token is "dlc_fr_314" or "dlc_fr_315", "Malus kein Apfelbaum");
}

static void LandcoverPaint()
{
    // Geländestreifen x 0…100 bei z = 0, links (Norden, −z) 40 m, rechts 40 m, 10 × 4 Quads je Seite.
    // Acker (Mais, Längsseite 30°) x 0…60 über die ganze Breite, darin eine Wiese x 20…40, z −20…0 (kleiner,
    // gewinnt); Baumschule (Reihen −90°) x 70…90, z 0…30.
    var map = new Map();
    var t = Terrain.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), "0", 40, 40);
    foreach (var (side, sign) in new[] { (t.Left.Terrain, -1f), (t.Right.Terrain, 1f) })
    {
        var q = side.QuadData;
        q.Cols = 10; q.Rows = 4;
        q.Quads = Enumerable.Range(0, 40).Select(_ => new TerrainQuad()).ToList();
        q.Offsets.Clear();
        for (int i = 0; i <= 10; i++)
            for (int j = 0; j <= 4; j++)
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(10 * i, 0, sign * 10 * j) });
    }
    var input = new IntermediateFile
    {
        Landcover =
        [
            new LandcoverEntry { Osm = "w1", Kind = "farmland", Outer = [[0, -50], [60, -50], [60, 50], [0, 50]], Crop = "maize", Angle = 30 },
            new LandcoverEntry { Osm = "w2", Kind = "meadow", Outer = [[20, -20], [40, -20], [40, 0], [20, 0]] },
            new LandcoverEntry { Osm = "w3", Kind = "nursery", Outer = [[70, 0], [90, 0], [90, 30], [70, 30]], Angle = -90 },
        ],
    };
    var r = Landcover.Apply(map, input);
    string corn = Landcover.FieldLooks.First(f => f.Name == "corn").Far;            // ohne Straßen: fern
    var L = t.Left.Terrain.QuadData; var R = t.Right.Terrain.QuadData;
    Check(L.BrushMaterials[0].Name.ToString() == Landcover.Default && R.BrushMaterials[0].Name.ToString() == Landcover.Default, "Grundmaterial");
    string Mat(TerrainQuadData q, int i, int j) => q.BrushMaterials[(int)q.Quads[i * q.Rows + j].MainMaterial].Name.ToString();
    // links: Quad (Spalte 2, Reihe 0) liegt bei x 20…30, z −10…0 → Wiese; (Spalte 2, Reihe 3) z −40…−30 → Acker
    Check(Mat(L, 2, 0) == Landcover.Materials["meadow"] && Mat(L, 2, 1) == Landcover.Materials["meadow"], "Wiese links");
    float Rot(TerrainQuadData q, int i, int j) => q.BrushMaterials[(int)q.Quads[i * q.Rows + j].MainMaterial].Rotation;
    Check(Mat(L, 2, 3) == corn && Mat(L, 0, 0) == corn, $"Acker links: {Mat(L, 2, 3)}");
    Check(Mat(L, 7, 0) == Landcover.Default && Mat(R, 9, 3) == Landcover.Default && Mat(R, 7, 3) == Landcover.Default, "außerhalb nicht Gras");
    Check(Mat(R, 2, 0) == corn, "rechts Acker, nicht Wiese");
    // Reihen an der Längsseite: Streifen läuft nach +x (0°) → Acker 30°, Baumschule −90° = 90°
    Check(Rot(L, 2, 3) == 30 && Rot(R, 0, 0) == 30 && Rot(L, 2, 0) == 0, $"Drehung Acker {Rot(L, 2, 3)}, Wiese {Rot(L, 2, 0)}");
    Check(Mat(R, 7, 0) == Landcover.Materials["nursery"] && Rot(R, 8, 2) == 90, $"Baumschule {Mat(R, 7, 0)} {Rot(R, 8, 2)}");
    Check(Landcover.Rotation(30, 45) == 165 && Landcover.Rotation(100, -80) == 0 && Landcover.Rotation(52, 0) == 45, "Drehung: Rest auf 0…180°, 15°-Schritte");
    Check(r.Quads == 6 * 4 * 2 + 6 && r.ByKind["meadow"] == 4 && r.ByKind["farmland"] == 44 && r.ByKind["nursery"] == 6,
          $"{r.Quads} Quads, Wiese {r.ByKind.GetValueOrDefault("meadow")}");
    Check(r.Fields.GetValueOrDefault("corn") == 1 && r.FieldDistance[2] == 1 && r.Rotated == 44 + 6, $"Feldbilder {string.Join(",", r.Fields)} gedreht {r.Rotated}");
    // ohne crop: fest nach der OSM-Kennung gestreut, alle Feldbilder kommen vor
    var looks = Enumerable.Range(0, 2000).Select(k => Landcover.LookFor($"w{k}", null).Name).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
    Check(looks.Count == Landcover.FieldLooks.Length && Landcover.LookFor("w5", null) == Landcover.LookFor("w5", null), "Streuung: " + string.Join(",", looks));
    Check(Landcover.LookFor("w9", "barley").Name.StartsWith("wheat") || Landcover.LookFor("w9", "barley").Name == "stubble", "Getreide");
}

static IEnumerable<(Vector3 C, string Mat, bool NoGrass)> TerrainQuads(Map map)
{
    foreach (var it in map.MapItems.Values)
    {
        var (origin, sides) = it switch
        {
            Road r => (r.Node.Position, new[] { r.Left.Terrain, r.Right.Terrain }),
            Terrain t => (t.Node.Position, new[] { t.Left.Terrain, t.Right.Terrain }),
            _ => (Vector3.Zero, Array.Empty<RoadTerrain>()),
        };
        foreach (var s in sides)
        {
            var q = s.QuadData;
            if (q.Offsets.Count == 0 || q.Quads.Count != q.Cols * q.Rows) continue;
            var at = new Dictionary<(int, int), Vector3>();
            foreach (var o in q.Offsets) at[(o.X, o.Y)] = origin + o.Data;
            for (int i = 0; i < q.Cols; i++)
                for (int j = 0; j < q.Rows; j++)
                    if (at.TryGetValue((i, j), out var a) && at.TryGetValue((i + 1, j), out var b) &&
                        at.TryGetValue((i, j + 1), out var c) && at.TryGetValue((i + 1, j + 1), out var d))
                    {
                        var quad = q.Quads[i * q.Rows + j];
                        yield return ((a + b + c + d) / 4, q.BrushMaterials[(int)quad.MainMaterial].Name.ToString(), quad.NoDetailVegetation);
                    }
        }
    }
}

static void WaterIndexRules()
{
    // A und B mit 3 m Damm dazwischen → beide 1-m-Streifen; C stößt an A (gemeinsame Kante x = 0): dort kein
    // Ufer. D (See) allein → 4-m-Streifen.
    var ix = new Water.Index([
        new WaterEntry { Osm = "a", Kind = "pond", Outer = [[-30, 0], [0, 0], [0, 20], [-30, 20]] },
        new WaterEntry { Osm = "b", Kind = "pond", Outer = [[-30, 23], [0, 23], [0, 40], [-30, 40]] },
        new WaterEntry { Osm = "c", Kind = "pond", Outer = [[0, 0], [30, 0], [30, 20], [0, 20]] },
        new WaterEntry { Osm = "d", Kind = "lake", Outer = [[200, 0], [260, 0], [260, 60], [200, 60]] },
    ]);
    var by = ix.Bodies.ToDictionary(b => b.Osm);
    Check(by["a"].Half == Water.Narrow && by["b"].Half == Water.Narrow && by["d"].Half == Water.Wide, "Streifenbreite");
    Check(by["a"].SignedDistance(-1, 10) > 8.5f, $"gemeinsame Kante zählt als Ufer: {by["a"].SignedDistance(-1, 10):0.0}");
    Check(by["a"].SignedDistance(-15, 1) is > 0.9f and < 1.1f, "Ufer bei z = 0");
    Check(by["d"].SignedDistance(230, -5) is > -5.1f and < -4.9f, "außen 5 m");
    // Spiegel: Gelände h = x/10 → tiefster Uferpunkt bei x = 200
    ix.ComputeLevels((x, z) => x / 10f, [], new());
    float lv = by["d"].Level;
    Check(MathF.Abs(lv - (20 - Water.LevelBelow)) < 1e-3f, $"Spiegel {lv}");
    Check(MathF.Abs(ix.Post(230, 30, 50) - (lv - by["d"].Style.Depth)) < 1e-3f, "Grund in der Mitte");
    Check(MathF.Abs(ix.Post(201, 30, 50) - (lv + Water.ShoreAbove - by["d"].Style.Bank)) < 0.05f, "Böschung 1 m vom Ufer");
    Check(ix.Post(230, -1, 0) >= lv + Water.ShoreAbove - 1e-3f, "außen nicht auf Ufer-Höhe angehoben");
    Check(ix.Post(230, -1, 100) < 100 && ix.Post(230, -1, 100) >= lv + Water.ShoreAbove && ix.Post(230, -30, 100) == 100, "Neigung zum Ufer");
    // Projektion: U-Form, Band über beide Arme → zwei Intervalle
    var u = new[] { new[] { new Vector2(0, 0), new Vector2(30, 0), new Vector2(30, 20), new Vector2(20, 20), new Vector2(20, 5),
                            new Vector2(10, 5), new Vector2(10, 20), new Vector2(0, 20) } };
    var iv = Water.Projection(u, 8, 12);
    Check(iv.Count == 2 && MathF.Abs(iv[0].A) < 1e-3f && MathF.Abs(iv[0].B - 10) < 1e-3f && MathF.Abs(iv[1].A - 20) < 1e-3f && MathF.Abs(iv[1].B - 30) < 1e-3f,
          "Projektion U-Form: " + string.Join(" ", iv));
    // Band über eine schräge Kante: genau der x-Bereich im Band
    var tri = new[] { new[] { new Vector2(0, 0), new Vector2(40, 0), new Vector2(0, 40) } };
    var it = Water.Projection(tri, 10, 14);
    Check(it.Count == 1 && MathF.Abs(it[0].A) < 1e-3f && MathF.Abs(it[0].B - 30) < 1e-3f, "Projektion Dreieck: " + string.Join(" ", it));
}

static void WaterPondAndPool()
{
    TerrainSkirts.Lining = false;      // hier zählt nur der gemalte Grund
    try { PondAndPool(); } finally { TerrainSkirts.Lining = true; }
}

static void PondAndPool()
{
    // Geländeraster x −100…500, z −200…200 (10 m), Hang h = 0,01·x + 0,02·z; Landstraße bei z = 0 (x 0…200).
    // Teich x 60…100, z 30…60 südlich der Straße (Straßengelände bis 60 m breit → gekürzt); Schwimmbecken
    // x 300…320, z −100…−90; Baum mitten im Teich.
    int nx = 61, nz = 41;
    static float H(float x, float z) => 0.01f * x + 0.02f * z;
    var heights = new float[nx * nz];
    for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++) heights[j * nx + i] = H(-100 + i * 10, -200 + j * 10);
    var road = MakeRoad("r", new[] { new[] { 0.0, H(0, 0), 0 }, new[] { 100.0, H(100, 0), 0 }, new[] { 200.0, H(200, 0), 0 } }, MakeRun(0, 2, "primary"));
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [road],
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -200], Cell = 10, Nx = nx, Nz = nz, Heights = heights },
        Water =
        [
            new WaterEntry { Osm = "w1", Kind = "pond", Outer = [[60, 30], [100, 30], [100, 60], [60, 60]] },
            new WaterEntry { Osm = "w2", Kind = "pool", Outer = [[300, -100], [320, -100], [320, -90], [300, -90]] },
        ],
        Trees = [new TreeEntry { Osm = "n1", Leaf = "broadleaved", Pos = [80, 45] }],
    };
    var (map, result) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    var strips = map.MapItems.Values.OfType<Terrain>().Where(t => t.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString().StartsWith("wtr_tran")).ToList();
    var pond = strips.Where(t => t.Node.Position.X < 200).ToList();
    var pool = strips.Where(t => t.Node.Position.X >= 200).ToList();
    Check(pond.Count >= 7 && pool.Count >= 2, $"Wasserstreifen: Teich {pond.Count}, Becken {pool.Count}");
    float level = H(60, 30) - Water.LevelBelow;                      // tiefster Uferpunkt (60, 30)
    Check(pond.All(t => MathF.Abs(t.Node.Position.Y - level) < 0.02f && MathF.Abs(t.ForwardNode.Position.Y - level) < 0.02f),
          $"Spiegel {pond[0].Node.Position.Y:0.00} statt {level:0.00}");
    var pc = pond[0].Left.Terrain.QuadData.BrushColors[0];
    var bc = pool[0].Right.Terrain.QuadData.BrushColors[0];
    Check((pc.R, pc.G, pc.B) == (25, 2, 0) && (bc.R, bc.G, bc.B) == (8, 5, 0), $"Farben {pc} / {bc}");
    Check(strips.All(t => !t.Collision && !t.Left.DetailVegetation && !t.Right.DetailVegetation && !t.Boundary), "Wasser mit Kollision, Rand oder Detailvegetation");
    bool Wet(float x, float z) => pond.Any(t => x >= t.Node.Position.X && x <= t.ForwardNode.Position.X && MathF.Abs(z - t.Node.Position.Z) <= t.Left.Terrain.Size + 1e-3f);
    for (float x = 60.5f; x < 100; x += 2)
        for (float z = 30.5f; z < 60; z += 2) Check(Wet(x, z), $"Teich bei ({x}, {z}) ohne Wasser");
    Check(pond.All(t => t.Node.Position.X >= 59.7f && t.ForwardNode.Position.X <= 100.3f &&
                        t.Node.Position.Z - t.Left.Terrain.Size >= 30 - 4.1f && t.Node.Position.Z + t.Right.Terrain.Size <= 60 + 4.1f), "Wasser ragt weit über den Teich");
    // Becken: Grund abgesenkt, Ufer und Umgebung über dem Spiegel
    var g = input.TerrainGrid!;
    Check(g.HeightAt(80, 45) < level - 1.2f, $"Grund {g.HeightAt(80, 45):0.00} nicht abgesenkt (Spiegel {level:0.00})");
    Check(g.HeightAt(56, 45) >= level + Water.ShoreAbove - 0.01f && g.HeightAt(80, 26) >= level + Water.ShoreAbove - 0.01f, "Ufer unter dem Spiegel");
    // Straßengelände zum Teich hin gekürzt (Teich 30 m neben der Straßenlinie)
    var rd = map.MapItems.Values.OfType<Road>().Where(r => r.ForwardNode.Position.X > 60 && r.Node.Position.X < 100).ToList();
    Check(rd.Count > 0 && rd.All(r => r.Right.Terrain.Size <= 30 - Water.RoadKeep && r.Right.Terrain.Size >= Water.RoadMin),
          "Straßengelände nicht gekürzt: " + string.Join(", ", rd.Select(r => r.Right.Terrain.Size)));
    // Grund: Schlamm im Teich, Fliesen im Becken, ohne Detailvegetation
    var quads = TerrainQuads(map).ToList();
    var inPond = quads.Where(q => q.C.X > 61 && q.C.X < 99 && q.C.Z > 31 && q.C.Z < 59).ToList();
    var inPool = quads.Where(q => q.C.X > 301 && q.C.X < 319 && q.C.Z > -99 && q.C.Z < -91).ToList();
    Check(inPond.Count > 20 && inPond.All(q => q.Mat == "20" && q.NoGrass), $"Teichgrund: {inPond.Count} Quads, Materialien {string.Join(",", inPond.Select(q => q.Mat).Distinct())}");
    Check(inPool.Count > 5 && inPool.All(q => q.Mat == "share_27" && q.NoGrass), $"Beckengrund: {inPool.Count} Quads, Materialien {string.Join(",", inPool.Select(q => q.Mat).Distinct())}");
    Check(!map.MapItems.Values.OfType<Model>().Any(), "Baum im Teich gesetzt");
    Check(result.Warnings.Any(w => w.Contains("Info: Wasserflächen: 2 von 2 gesetzt")), "Info-Zeile fehlt");
}

static void WaterwayLevelsAndParts()
{
    // A gegen das Gefälle gezeichnet (Gelände steigt nach +x): kein Graben, Abschnitt bergab gerichtet.
    // B (z = 100) über eine 20 m hohe Kuppe bei x = 200: dort ausgeblendet. C (z = 200) quer unter einer Straße.
    static float G(float x, float z) => z < 50 ? 0.05f * x : z < 150 ? 10 + 20 * MathF.Exp(-MathF.Pow((x - 200) / 30, 2)) : 5;
    var ix = new Waterways.Index([
        new WaterwayEntry { Osm = "a", Kind = "stream", Width = 2, Points = [[0, 0], [400, 0]] },
        new WaterwayEntry { Osm = "b", Kind = "stream", Width = 2, Points = [[0, 100], [400, 100]] },
        new WaterwayEntry { Osm = "c", Kind = "ditch", Width = 1, Points = [[0, 200], [400, 200]] },
    ]);
    ix.ComputeLevels(G);
    var road = MakeRoad("r", [[200.0, 5, 150], [200.0, 5, 250]], MakeRun(0, 1, "primary"));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [new ResolvedStyle("ger1", 10, 10, RoadResolution.HighPoly, null, null, Width: 8)] };
    ix.HideNear([road], styles, []);
    var parts = ix.Parts.GroupBy(p => p.Line.Osm).ToDictionary(g => g.Key, g => g.ToList());
    var a = parts["a"].Single();
    Check(a.P[0].X > 399 && a.P[^1].X < 1, $"A nicht bergab gerichtet: {a.P[0]} → {a.P[^1]}");
    for (int i = 0; i < a.P.Length; i++)
    {
        float cut = G(a.P[i].X, 0) - a.L[i];
        Check(cut > 0.4f && cut < 1f, $"A: Spiegel {cut:0.00} m unter dem Gelände bei x {a.P[i].X:0}");
    }
    var stream = Waterways.StyleOf("stream");
    Check(parts["b"].Count == 2 && parts["b"].All(p => p.P.All(q => MathF.Abs(q.X - 200) > 30)), "B: Kuppe nicht ausgeblendet");
    Check(parts["b"].All(p => p.P.Zip(p.L).All(t => G(t.First.X, 100) - t.Second <= stream.MaxCut + 1e-3f)), "B: Spiegel zu tief");
    Check(parts["c"].Count == 2 && parts["c"].All(p => p.P.All(q => MathF.Abs(q.X - 200) >= 4 + Waterways.RoadGap + Waterways.MinHalf - 0.05f)),
          "C: " + string.Join(" | ", parts["c"].Select(p => $"{p.P.Min(q => q.X):0.0}–{p.P.Max(q => q.X):0.0}")));
    // Gelände an A bei x = 200: Grund, Böschung über dem Spiegel, am Rand der Zone ohne Stufe zurück aufs Gelände
    int k = Array.FindIndex(a.P, q => q.X < 200);
    float lv = a.L[k - 1] + (a.L[k] - a.L[k - 1]) * (200 - a.P[k - 1].X) / (a.P[k].X - a.P[k - 1].X);
    float half = MathF.Max(1, Waterways.MinHalf);
    Check(MathF.Abs(ix.Post(200, 0, 10) - (lv - stream.Depth)) < 0.02f, $"Grund {ix.Post(200, 0, 10):0.00} statt {lv - stream.Depth:0.00}");
    Check(ix.Post(200, half + 1, lv) >= lv + Water.ShoreAbove - 1e-3f, "Böschung unter dem Ufer");
    Check(MathF.Abs(ix.Post(200, half + Waterways.Bank, lv + 20) - (lv + Water.ShoreAbove + Waterways.BankSlope * Waterways.Bank)) < 0.02f, "Böschung nicht geneigt");
    float rim = half + Waterways.Bank + Waterways.RimFade;
    Check(MathF.Abs(ix.Post(200, rim - 0.01f, lv + 20) - (lv + 20)) < 0.1f && ix.Post(200, rim + 0.01f, lv + 20) == lv + 20,
          $"Stufe am Zonenrand: {ix.Post(200, rim - 0.01f, lv + 20):0.00} / {lv + 20:0.00}");
    Check(ix.Distance(new Vector2(200, 0.5f)) > 0 && ix.Distance(new Vector2(200, 30)) < 0, "Abstand zum Wasser");
}

static void WaterwaySightLine()
{
    // Straße bei z = 0 (x 0…400). Bach a bei z = 300 frei sichtbar; b bei z = 1300 zu weit; c bei z = −300 hinter
    // einem 15 m hohen Wall bei z = −150; d bei z = 600, aber nur von einem Sichtstück (geheim) aus nah.
    static float G(float x, float z) => z < -100 && z > -200 ? 15 : 0;
    var ix = new Waterways.Index([
        new WaterwayEntry { Osm = "a", Kind = "stream", Width = 2, Points = [[0, 300], [400, 300]] },
        new WaterwayEntry { Osm = "b", Kind = "stream", Width = 2, Points = [[0, 1300], [400, 1300]] },
        new WaterwayEntry { Osm = "c", Kind = "stream", Width = 2, Points = [[0, -300], [400, -300]] },
    ]);
    ix.ComputeLevels(G);
    var road = MakeRoad("r", [[0.0, 0, 0], [400.0, 0, 0]], MakeRun(0, 1, "primary"));
    var secret = MakeRoad("s", [[0.0, 0, 1250], [400.0, 0, 1250]], MakeRun(0, 1, "track"));
    var st = new ResolvedStyle("ger1", 10, 10, RoadResolution.HighPoly, null, null, Width: 8);
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [st], [secret] = [st with { Secret = true }] };
    // e bei z = 250 hinter einem Wald (z 100…200), f bei z = −50 hinter einem 12-m-Gebäude
    var forest = new ForestEntry { Outer = [[-50, 100], [450, 100], [450, 200], [-50, 200]] };
    var house = new BuildingEntry { Center = [200, -25], Length = 600, Width = 10, Angle = 0, Height = 12 };
    var occ = Waterways.Index.Occluders([forest], [house]);
    var ix2 = new Waterways.Index([
        new WaterwayEntry { Osm = "e", Kind = "stream", Width = 2, Points = [[0, 250], [400, 250]] },
        new WaterwayEntry { Osm = "f", Kind = "stream", Width = 2, Points = [[0, -50], [400, -50]] },
        new WaterwayEntry { Osm = "g", Kind = "stream", Width = 2, Points = [[0, 60], [400, 60]] },
    ]);
    ix2.ComputeLevels((x, z) => 0);
    ix2.HideUnseen([road], styles, (x, z) => 0, occ);
    var drawn2 = ix2.Parts.Select(p => p.Line.Osm).Distinct().OrderBy(x => x).ToList();
    Check(drawn2.SequenceEqual(["g"]), "mit Wald/Gebäude gezeichnet: " + string.Join(",", drawn2));
    ix.HideUnseen([road, secret], styles, G);
    var drawn = ix.Parts.Select(p => p.Line.Osm).Distinct().OrderBy(x => x).ToList();
    Check(drawn.SequenceEqual(["a"]), "gezeichnet: " + string.Join(",", drawn));
    Check(ix.Parts.Where(p => p.Line.Osm == "a").Sum(p => Vector2.Distance(p.P[0], p.P[^1])) > 395, "a nicht ganz");
}

static void ViewshedHidesTerrain()
{
    // Raster x 0…3000, z 0…600; Straße bei z = 100 (x 0…500); 40 m hoher Wall bei x 1000…1050
    int nx = 301, nz = 61;
    static float G(float x, float z) => x >= 1000 && x <= 1050 ? 40 : 0;
    var heights = new float[nx * nz];
    for (int j = 0; j < nz; j++) for (int i = 0; i < nx; i++) heights[j * nx + i] = G(i * 10, j * 10);
    var grid = new TerrainGridEntry { Origin = [0, 0], Cell = 10, Nx = nx, Nz = nz, Heights = heights };
    var road = MakeRoad("r", [[0.0, 0, 100], [500.0, 0, 100]], MakeRun(0, 1, "primary"));
    var st = new ResolvedStyle("ger1", 10, 10, RoadResolution.HighPoly, null, null, Width: 8);
    var vs = Viewshed.Build(grid, G, [road], new() { [road] = [st] });
    Check(!vs.Hidden(600, 100) && !vs.Hidden(1020, 100), "vor dem Wall bzw. Wall verdeckt");
    Check(vs.Hidden(1300, 100), "hinter dem Wall sichtbar");
    Check(vs.Hidden(2900, 100), "außer Sichtweite sichtbar");
    // hinter dem Wall: hohe Objekte bleiben sichtbar, je weiter weg desto niedriger reicht es
    float n1 = vs.NeedAt(1150, 100), n2 = vs.NeedAt(1700, 100);
    Check(n1 > 0 && n1 < 60 && n2 > n1 && float.IsPositiveInfinity(vs.NeedAt(2900, 100)), $"Bedarf {n1:0.0} / {n2:0.0}");
}

static void TightSplit()
{
    // T zweispurig x −100…0 bei z = 0, an Knoten 1 Gabel: A (raus) z = +2 → +30 bis x 100, B (rein) z = −2 → −30
    RunEntry Ow(int f, int t) { var x = MakeRun(f, t, "motorway_link"); x.Oneway = true; return x; }
    var T = MakeRoad("t", [[-100.0, 0, 0], [0.0, 0, 0]], MakeRun(0, 1, "motorway_link"));
    T.End = new EndInfo { Kind = "node", OsmNode = 1 };
    var A = MakeRoad("a", [[0.0, 0, 0], [50.0, 0, 3], [100.0, 0, 30], [200.0, 0, 30]], Ow(0, 3));
    A.Start = new EndInfo { Kind = "node", OsmNode = 1 };
    var B = MakeRoad("b", [[200.0, 0, -30], [100.0, 0, -30], [50.0, 0, -3], [0.0, 0, 0]], Ow(0, 3));
    B.End = new EndInfo { Kind = "node", OsmNode = 1 };
    var roads = new List<RoadEntry> { T, A, B };
    var w = new List<string>();
    int n = TightSplits.Apply(roads, _ => 4f, w);
    Check(n == 1, string.Join(";", w));
    var e = T.Points[^1];
    Check(e[0] > 50 && Math.Abs(e[2]) < 1, $"T-Ende {e[0]:0}/{e[2]:0.0}");
    Check(A.Points[0][0] == e[0] && B.Points[^1][0] == e[0] && A.Runs[0].From == 0 && A.Runs[^1].To == A.Points.Count - 1
          && B.Runs[^1].To == B.Points.Count - 1 && T.Runs[^1].To == T.Points.Count - 1, "Enden/Abschnitte");
}

static void TightSplitOffset()
{
    // wie TightSplit, aber T endet 1,5 m seitlich versetzt (Mittenverschiebung) und kommt 10° schräg an
    RunEntry Ow(int f, int t) { var x = MakeRun(f, t, "motorway_link"); x.Oneway = true; return x; }
    double dz = Math.Tan(10 * Math.PI / 180) * 100;
    var T = MakeRoad("t", [[-100.0, 0, 1.5 - dz], [0.0, 0, 1.5]], MakeRun(0, 1, "motorway_link"));
    T.End = new EndInfo { Kind = "node", OsmNode = 1 };
    var A = MakeRoad("a", [[0.0, 0, 0], [50.0, 0, 3], [100.0, 0, 30], [200.0, 0, 30]], Ow(0, 3));
    A.Start = new EndInfo { Kind = "node", OsmNode = 1 };
    var B = MakeRoad("b", [[200.0, 0, -30], [100.0, 0, -30], [50.0, 0, -3], [0.0, 0, 0]], Ow(0, 3));
    B.End = new EndInfo { Kind = "node", OsmNode = 1 };
    var roads = new List<RoadEntry> { T, A, B };
    Check(TightSplits.Apply(roads, _ => 4f, []) == 1, "keine Teilung");
    // größte Richtungsänderung zwischen zwei Stücken der verlängerten Straße
    float worst = 0; int at = 0;
    for (int i = 1; i + 1 < T.Points.Count; i++)
    {
        var u = new Vector2((float)(T.Points[i][0] - T.Points[i - 1][0]), (float)(T.Points[i][2] - T.Points[i - 1][2]));
        var v = new Vector2((float)(T.Points[i + 1][0] - T.Points[i][0]), (float)(T.Points[i + 1][2] - T.Points[i][2]));
        float a = MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(u), Vector2.Normalize(v)), -1, 1)) * 180 / MathF.PI;
        if (a > worst) { worst = a; at = i; }
    }
    Check(worst < 4, $"Knick {worst:0.0}° bei {T.Points[at][0]:0}/{T.Points[at][2]:0.0}: " + string.Join(" ", T.Points.Select(q => $"{q[0]:0}/{q[2]:0.00}")));
    var e = T.Points[^1];
    Check(Math.Abs(e[2]) < 1 && A.Points[0][0] == e[0] && B.Points[^1][0] == e[0], $"Ende {e[0]:0}/{e[2]:0.0}");
}

static void DragArmAcrossPlainNode()
{
    // Kreuzung bei (0, 0) um 6 m nach Westen (−x) gerückt; Arm läuft 40 m nach Süden (+z) bis zum einfachen
    // Knoten 7, dahinter geht es 100 m weiter. Der Arm-Knoten liegt 18 m vor der Kreuzungsmitte.
    var arm = MakeRoad("arm", [[0.0, 0, 0], [0.0, 0, 20], [0.0, 0, 30], [0.0, 0, 40]], MakeRun(0, 3, "service"));
    arm.Start = new EndInfo { Kind = "node", OsmNode = 1 }; arm.End = new EndInfo { Kind = "node", OsmNode = 7 };
    var next = MakeRoad("next", [[0.0, 0, 40], [0.0, 0, 60], [0.0, 0, 80], [0.0, 0, 140]], MakeRun(0, 3, "service"));
    next.Start = new EndInfo { Kind = "node", OsmNode = 7 }; next.End = new EndInfo { Kind = "node", OsmNode = 8 };
    Junctions.Reset();
    Junctions.AllRoads = [arm, next];
    var p = new Junctions.Plan { OsmNode = 1, Anchor = Vector3.Zero, Def = Junctions.TR1, Arms = [new Junctions.Arm(arm, new Vector2(0, 1))] };
    p.Displace = new Vector3(-6, 0, 0);
    Junctions.DragArm(p, arm, true, new Vector2(0, 1), 18);
    Check(Junctions.Dragged == 1 && Junctions.DraggedOn == 1, $"nicht mitgezogen ({Junctions.Dragged}/{Junctions.DraggedOn})");
    Check(Math.Abs(arm.Points[1][0] + 6) < 0.3, $"Arm am Prefab nicht versetzt: x {arm.Points[1][0]:0.00}");
    Check(arm.Points[^1][0] < -2 && arm.Points[^1][0] == next.Points[0][0] && arm.Points[^1][2] == next.Points[0][2],
          $"Knoten 7 nicht gemeinsam mitgewandert: {arm.Points[^1][0]:0.00} / {next.Points[0][0]:0.00}");
    Check(next.Points[^1][0] == 0 && next.Points[^2][0] == 0, "weiter hinten verschoben");
    // steilste Stelle: höchstens etwa 1,5 × Versatz / Ausgleichslänge (8 × Versatz)
    var all = arm.Points.Concat(next.Points.Skip(1)).ToList();
    double worst = 0;
    for (int i = 1; i < all.Count; i++) worst = Math.Max(worst, Math.Abs(all[i][0] - all[i - 1][0]) / Math.Max(1e-6, all[i][2] - all[i - 1][2]));
    Check(worst < 0.25, $"zu steiler Ausgleich {worst:0.00}");
    // ohne einfachen Knoten (Kreuzung am anderen Ende geplant): Ausgleich endet am Straßenende
    var arm2 = MakeRoad("arm2", [[0.0, 0, 0], [0.0, 0, 20], [0.0, 0, 40], [0.0, 0, 60]], MakeRun(0, 3, "service"));
    arm2.Start = new EndInfo { Kind = "node", OsmNode = 1 }; arm2.End = new EndInfo { Kind = "node", OsmNode = 9 };
    Junctions.Reset();
    Junctions.PendingNodes.Add(9);
    Junctions.AllRoads = [arm2];
    p.Arms = [new Junctions.Arm(arm2, new Vector2(0, 1))];
    Junctions.DragArm(p, arm2, true, new Vector2(0, 1), 18);
    Check(arm2.Points[^1][0] == 0 && arm2.Points[1][0] < -5, $"Ende bewegt oder Arm nicht versetzt: {arm2.Points[1][0]:0.00} … {arm2.Points[^1][0]:0.00}");
    Junctions.Reset();
}

void ParkEdgeSnap()
{
    // zwei 3 m breite Streifen, 8° schräg durch 5-m-Reihen: in jeder Spalte zwischen denselben zwei Punkten, also lückenlos
    {
        System.Numerics.Vector2 Q(float x, float off) => new(x, off + x * MathF.Tan(8 * MathF.PI / 180));
        var strips = new[] { 8f, 21f }.Select(o => new[] { Q(-5, o), Q(45, o), Q(45, o + 3), Q(-5, o + 3) }).ToArray();
        var h = new System.Numerics.Vector3[11, 9]; for (int i = 0; i <= 10; i++) for (int j = 0; j <= 8; j++) h[i, j] = new(4 * i, 5, 5 * j);
        if (ParkEdges.Snap(h, strips) == 0) throw new Exception("Streifen: nichts verschoben");
        foreach (var o in new[] { 8f, 21f })
            Check(Enumerable.Range(1, 7).Any(j => Enumerable.Range(0, 11).All(i => MathF.Abs(h[i, j].Z - Q(h[i, j].X, o).Y) < 0.02f && MathF.Abs(h[i, j + 1].Z - Q(h[i, j].X, o + 3).Y) < 0.02f)), $"Streifen bei {o} hat Lücken");
        Check(Enumerable.Range(0, 11).All(i => Enumerable.Range(0, 8).All(j => h[i, j + 1].Z > h[i, j].Z + 0.01f)), "Reihen überkreuz");
    }
    // 6° gedrehtes Rechteck 20 × 30 m im 4 × 2-m-Raster
    var (sn, cs) = MathF.SinCos(6 * MathF.PI / 180);
    System.Numerics.Vector2 R(float x, float y) => new(x * cs - y * sn, x * sn + y * cs);
    var ring = new[] { R(-10, -15), R(10, -15), R(10, 15), R(-10, 15) };
    var g = new System.Numerics.Vector3[13, 25];
    for (int i = 0; i <= 12; i++) for (int j = 0; j <= 24; j++) g[i, j] = new(-24 + 4 * i, 5, -24 + 2 * j);
    if (ParkEdges.Snap(g, [ring]) == 0) throw new Exception("nichts verschoben");
    static float Tri(System.Numerics.Vector2 a, System.Numerics.Vector2 b, System.Numerics.Vector2 c) => ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
    float inside = 0, all = 0;
    for (int i = 0; i < 12; i++)
        for (int j = 0; j < 24; j++)
        {
            System.Numerics.Vector2 V(int x, int y) => new(g[x, y].X, g[x, y].Z);
            var (a, b, c, d) = (V(i, j), V(i + 1, j), V(i + 1, j + 1), V(i, j + 1));
            float area = Tri(a, b, c) + Tri(a, c, d);
            if (area < -0.01f) throw new Exception($"Quad {i},{j} umgeklappt");
            all += area;
            var m = (a + b + c + d) / 4; var l = new System.Numerics.Vector2(m.X * cs + m.Y * sn, -m.X * sn + m.Y * cs);
            if (MathF.Abs(l.X) < 10 && MathF.Abs(l.Y) < 15) inside += area;
        }
    if (MathF.Abs(all - 48 * 48) > 0.5f) throw new Exception($"Gesamtfläche {all}");
    if (MathF.Abs(inside - 600) > 2) throw new Exception($"bemalte Fläche {inside} statt 600 m²");
    // Reihe ragt 0,5 m über die rechte Kante: die ganze Kante rückt hinaus, die übrigen bleiben
    var box = new System.Numerics.Vector2[] { new(-10, -15), new(10, -15), new(10, 15), new(-10, 15) };
    var grown = ParkEdges.Grow(box, [[new(5, -5), new(10.5f, -5), new(10.5f, 5), new(5, 5)]]);
    if (grown.Length != 4 || MathF.Abs(grown.Max(q => q.X) - 10.5f) > 0.01f || grown.Count(q => q.X > 10.4f) != 2 || MathF.Abs(grown.Min(q => q.X) + 10) > 0.01f)
        throw new Exception("Kante nicht als Ganzes verschoben");
    // Zufahrt 1 m vor der oberen Kante: Fläche bis unter ihren Rand; eine 5 m entfernte zählt nicht
    var toRoad = ParkEdges.Grow(box, [], [(new(-8, 18.25f), new(8, 18.25f), 2.25f), (new(-17, -9), new(-17, 9), 2f)]);
    if (MathF.Abs(toRoad.Max(q => q.Y) - 16.3f) > 0.01f || MathF.Abs(toRoad.Min(q => q.X) + 10) > 0.01f) throw new Exception("Fläche nicht bis an die Zufahrt");
    // Reihe am Fußweg ragt mit der Rückseite schräg über die linke Kante: Rückseite angesetzt, die ganze Reihe liegt auf der Fläche, die übrigen Ecken bleiben
    Vector2[] row = [new(-6, -4), new(-6, 4), new(-12, 4.5f), new(-11, -4)];
    var with = ParkEdges.Attach(box, row);
    if (!box.All(q => with.Any(w => Vector2.Distance(w, q) < 0.01f)) || !with.Contains(row[2]) || !with.Contains(row[3]) || with.Length != 8) throw new Exception($"Reihe nicht angesetzt: {string.Join(" ", with)}");
    if (MathF.Abs(ParkEdges.Attach([.. box.Reverse()], row).Min(q => q.X) + 12) > 0.01f || ParkEdges.Attach(box, [new(-6, -4), new(-6, 4), new(-9, 4), new(-9, -4)]) != box) throw new Exception("Umlaufsinn oder Reihe innen");
    // Geländeviereck unter einer Reihe, dessen Mitte daneben liegt; weit weg vom Ursprung (float)
    List<Vector2> at = [new(5125, 4410), new(5130, 4410), new(5130, 4420), new(5125, 4420)]; var floors = new Landcover.RowFloors([at]);
    if (floors.Under([new(5129, 4413), new(5134, 4413), new(5134, 4414), new(5129, 4414)]) != new Vector2(5127.5f, 4415) || floors.Under([new(5130.1f, 4413), new(5134, 4413), new(5134, 4414), new(5130.1f, 4414)]) is not null)
        throw new Exception("Reihe unter dem Geländeviereck");
    // Letzter Schliff: Umriss mit stumpfen Ecken, schräg durch 4 × 1-m-Vierecke, weit weg vom Ursprung. Danach ist weniger falsch bemalt, nie mehr, und nichts umgeklappt
    float before = 0, after = 0;
    for (int turn = 0; turn < 12; turn++)
    {
        var (sa, ca) = MathF.SinCos(turn * 7.5f * MathF.PI / 180); var o = new Vector2(5000 + 0.37f * turn, 3400);
        Vector2[] lot = [.. new Vector2[] { new(-14, -9), new(4, -9), new(11, -6), new(14, 1), new(14, 9), new(-14, 9) }.Select(q => o + new Vector2(q.X * ca - q.Y * sa, q.X * sa + q.Y * ca))];
        var net = new Vector3[13, 49]; for (int i = 0; i <= 12; i++) for (int j = 0; j <= 48; j++) net[i, j] = new(o.X - 24.3f + 4 * i, 5 + 0.02f * j, o.Y - 24.2f + j);
        static bool In(Vector2[] r, Vector2 q) { bool ins = false; for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) if ((r[i].Y > q.Y) != (r[j].Y > q.Y) && q.X < (r[j].X - r[i].X) * (q.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) ins = !ins; return ins; }
        // falsch bemalt: Viereck mit der Mitte innen, soweit es draußen liegt, und umgekehrt (je Dreieck 12 × 12 Proben)
        float Wrong()
        {
            float sum = 0;
            for (int i = 0; i < 12; i++)
                for (int j = 0; j < 48; j++)
                {
                    Vector2 W(int x, int y) => new(net[x, y].X, net[x, y].Z); var (a, b, c, d) = (W(i, j), W(i + 1, j), W(i + 1, j + 1), W(i, j + 1)); bool paint = In(lot, (a + b + c + d) / 4);
                    foreach (var (p, q, r) in new[] { (a, b, c), (a, c, d) })
                    {
                        float size = ((q - p).X * (r - p).Y - (q - p).Y * (r - p).X) / 2; if (size < -0.03f) throw new Exception($"Dreieck in {i},{j} umgeklappt: {size}");
                        int miss = 0, n = 0;
                        for (int x = 0; x < 12; x++) for (int y = 0; x + y < 12; y++) { n++; if (In(lot, p + (q - p) * ((x + 0.33f) / 12) + (r - p) * ((y + 0.33f) / 12)) != paint) miss++; }
                        sum += MathF.Abs(size) * miss / n;
                    }
                }
            return sum;
        }
        ParkEdges.Snap(net, [lot]); float had = Wrong(); ParkEdges.Polish(net, [lot], _ => false); float has = Wrong();
        Check(has <= had + 0.05f, $"Schliff bei {turn * 7.5f}°: {has:0.00} statt {had:0.00} m² falsch"); before += had; after += has;
        for (int j = 0; j <= 48; j++) if (net[0, j] != new Vector3(o.X - 24.3f, 5 + 0.02f * j, o.Y - 24.2f + j)) throw new Exception("Punkt am Stückrand bewegt");
    }
    Check(before > 30 && after < 1.5f, $"Schliff: {after:0.0} statt {before:0.0} m² falsch bemalt");
}

static void JunctionArmFromNode()
{
    // Prefab-Knoten bei (0, 0), Richtung +x; die Straße läuft 1,5 m seitlich daneben unter 15° weiter (wie hinter
    // einer weggerückten Kreuzung, deren Arm mitgezogen wurde). Mit geradem 8-m-Einlauf schoss der Übergang
    // dahinter über die Straße hinaus.
    double t = Math.Tan(15 * Math.PI / 180);
    double[][] Pts() => Enumerable.Range(0, 11).Select(i => new[] { i * 10.0, 0, 1.5 + i * 10.0 * t }).ToArray();
    float Worst(RoadEntry r, out float first)
    {
        float w = 0; first = 0;
        for (int i = 1; i + 1 < r.Points.Count; i++)
        {
            var u = new Vector2((float)(r.Points[i][0] - r.Points[i - 1][0]), (float)(r.Points[i][2] - r.Points[i - 1][2]));
            var v = new Vector2((float)(r.Points[i + 1][0] - r.Points[i][0]), (float)(r.Points[i + 1][2] - r.Points[i][2]));
            float a = MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(u), Vector2.Normalize(v)), -1, 1)) * 180 / MathF.PI;
            w = MathF.Max(w, a / MathF.Max(1, u.Length()));      // Grad je Meter
        }
        var d0 = new Vector2((float)(r.Points[1][0] - r.Points[0][0]), (float)(r.Points[1][2] - r.Points[0][2]));
        first = MathF.Acos(Math.Clamp(Vector2.Normalize(d0).X, -1, 1)) * 180 / MathF.PI;
        return w;
    }
    var a = MakeRoad("a", Pts(), MakeRun(0, 10, "service"));
    Interchanges.SetHead(a, Vector3.Zero, Vector3.UnitX, 8f, 0, fromNode: true);
    float wa = Worst(a, out float fa);
    var b = MakeRoad("b", Pts(), MakeRun(0, 10, "service"));
    Interchanges.SetHead(b, Vector3.Zero, Vector3.UnitX, 8f, 0);
    float wb = Worst(b, out _);
    Check(fa < 8, $"erstes Stück nicht annähernd in Knotenrichtung ({fa:0.0}°)");
    Check(wa < 0.6f * wb && wa < 3.5f, $"Bogen ab Knoten {wa:0.00}°/m, mit geradem Einlauf {wb:0.00}°/m: " +
          string.Join(" ", a.Points.Take(8).Select(q => $"{q[0]:0.0}/{q[2]:0.0}")) + " | " + string.Join(" ", b.Points.Take(8).Select(q => $"{q[0]:0.0}/{q[2]:0.0}")));
    Check(a.Runs[0].From == 0 && a.Runs[^1].To == a.Points.Count - 1, "Abschnitte");
}

static void BendAroundRamp()
{
    // Rampe z = 0, x 0…400; Wirtschaftsweg erst 40 m entfernt, x 150…250 nur 8 m daneben
    var ramp = MakeRoad("r", [[0.0, 0, 0], [400.0, 0, 0]], MakeRun(0, 1, "motorway_link"));
    var way = MakeRoad("w", [[0.0, 0, 40], [140.0, 0, 40], [150.0, 0, 8], [250.0, 0, 8], [260.0, 0, 40], [400.0, 0, 40]], MakeRun(0, 5, "service"));
    var roads = new List<RoadEntry> { ramp, way };
    var (moved, _) = ParallelClearance.Bend(roads, _ => 4f);
    Check(moved == 1, $"verschoben {moved}");
    float want = 4 + 4 + ParallelClearance.Gap;
    Check(way.Points.Where(q => q[0] > 151 && q[0] < 249).All(q => q[2] >= want - 0.01), "Abstand: " + string.Join(" ", way.Points.Select(q => $"{q[0]:0}/{q[2]:0.0}")));
    Check(way.Points[0][2] == 40 && way.Points[^1][2] == 40 && way.Runs[0].From == 0 && way.Runs[0].To == way.Points.Count - 1, "Enden/Abschnitt");
    Check(ramp.Points.Count == 2 && ramp.Points.All(q => q[2] == 0), "Rampe verändert");
    // ein Gleis weicht keiner Straße aus
    var rail = MakeRoad("g", [[0.0, 0, 9], [200.0, 0, 9], [400.0, 0, 9]], new RunEntry { From = 0, To = 2, Highway = MapWriter.RailClass, Role = "rail", Lanes = 1 });
    Check(ParallelClearance.Bend([ramp, rail], _ => 4f).Moved == 0 && rail.Points.All(q => q[2] == 9), "Gleis verschoben");
}

static void WaterwayInMap()
{
    // Geländeraster x −100…500, z −200…200 (10 m), Hang h = 0,01·x + 0,02·z; Landstraße bei z = 0 (x 0…200);
    // Bach bei x = 100 von z = 150 nach z = −150 (bergab), quer unter der Straße ohne Brücke.
    int nx = 61, nz = 41;
    static float H(float x, float z) => 0.01f * x + 0.02f * z;
    var heights = new float[nx * nz];
    for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++) heights[j * nx + i] = H(-100 + i * 10, -200 + j * 10);
    var road = MakeRoad("r", new[] { new[] { 0.0, H(0, 0), 0 }, new[] { 100.0, H(100, 0), 0 }, new[] { 200.0, H(200, 0), 0 } }, MakeRun(0, 2, "primary"));
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [road],
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -200], Cell = 10, Nx = nx, Nz = nz, Heights = heights },
        Waterways = [new WaterwayEntry { Osm = "s", Kind = "stream", Width = 2, Points = [[100, 150], [100, 50], [100, -150]] }],
    };
    var (map, result) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    var items = map.MapItems.Values.OfType<Terrain>().Where(t => t.Left.Terrain.QuadData.BrushMaterials[0].Name.ToString() == "wtr_tran_02").ToList();
    Check(items.Count >= 10, $"Wasser-Items: {items.Count}");
    Check(items.All(t => t.Node.Position.Y >= t.ForwardNode.Position.Y - 1e-3f), "Wasser-Item läuft bergauf");
    Check(items.All(t => MathF.Abs(t.Node.Position.X - 100) < 0.01f && t.Node.Position.Z * t.ForwardNode.Position.Z > 0 &&
                         MathF.Min(MathF.Abs(t.Node.Position.Z), MathF.Abs(t.ForwardNode.Position.Z)) >= 6f), "Wasser unter der Straße");
    Check(items.Any(t => t.Node.Position.Z > 0) && items.Any(t => t.Node.Position.Z < 0), "nicht beide Seiten der Straße");
    var c = items.First(t => t.Node.Position.Z > 40 && t.ForwardNode.Position.Z < 60 || t.ForwardNode.Position.Z > 40 && t.Node.Position.Z < 60);
    float level = c.Node.Position.Y + (c.ForwardNode.Position.Y - c.Node.Position.Y) * (c.Node.Position.Z - 50) / (c.Node.Position.Z - c.ForwardNode.Position.Z);
    var g = input.TerrainGrid!;
    Check(g.HeightAt(100, 50) < level - 0.2f, $"Rinne nicht abgesenkt: {g.HeightAt(100, 50):0.00} (Spiegel {level:0.00})");
    Check(g.HeightAt(100 + Waterways.MinHalf + 1, 50) >= level + Water.ShoreAbove - 0.01f, "Böschung unter dem Spiegel");
    Check(MathF.Abs(level - (H(100, 50) - Waterways.StyleOf("stream").Below)) < 0.25f, $"Spiegel {level:0.00} bei Gelände {H(100, 50):0.00}");
    Check(result.Warnings.Any(w => w.Contains("Info: Wasserläufe: 1 von 1 gezeichnet")), "Info-Zeile fehlt");
}

static void CountryOnNetworkNodesOnly()
{
    // Wie der Editor speichert: Land in allen Knoten von Straßen und Prefabs (je Netz einer als Grenze),
    // Gelände und Gebäude (z. B. Sperrbaken) ohne Land.
    var map = new Map();
    var r1 = Road.Add(map, new Vector3(0, 0, 0), new Vector3(50, 0, 0), "ger1");
    var r2 = r1.Append(new Vector3(100, 0, 0));
    var pf = Prefab.Add(map, new Vector3(300, 0, 0), "ch_14001", ThreeArmPpd());
    var t = Terrain.Add(map, new Vector3(0, 0, 100), new Vector3(50, 0, 100), "0", 10, 10);
    var b = Buildings.Add(map, new Vector3(0, 0, 200), new Vector3(10, 0, 200), "dead_end");
    int nets = Country.Apply(map, "de");
    Check(nets == 2, $"{nets} Netze statt 2");
    foreach (var nd in new[] { r1.Node, r1.ForwardNode, r2.ForwardNode }.Concat(pf.Nodes))
        Check(nd.ForwardCountry == 5 && nd.BackwardCountry == 5, $"Netzknoten bei {nd.Position} ohne Land");
    foreach (var nd in new[] { t.Node, t.ForwardNode, b.Node, b.ForwardNode })
        Check(nd.ForwardCountry == 0 && nd.BackwardCountry == 0 && !nd.IsCountryBorder, $"Knoten bei {nd.Position} hat ein Land");
    Check(map.Nodes.Values.Count(n => n.IsCountryBorder) == 2, "je Netz ein Grenzknoten erwartet");
}

static void MappingShippedIsValid()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    Check(cfg.Rules.Count >= 4, "zu wenige Regeln");
    Check(cfg.Default.RoadType == "ger1", "Standardtyp");
}

static void MappingResolve()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var mw = cfg.Resolve(MakeRun(0, 1, "motorway", oneway: true));
    Check(mw.RoadType == "ger13" && mw.TerrainLeft == 4 && mw.TerrainRight == 30, $"Autobahn-Gelände {mw.TerrainLeft}/{mw.TerrainRight}");
    var bridge = cfg.Resolve(MakeRun(0, 1, "motorway", oneway: true, bridge: true));
    Check(bridge.TerrainLeft == 0 && bridge.TerrainRight == 0 && bridge.RoadType == mw.RoadType, "Brücke ohne Geländestreifen, sonst wie die Straße");
    Check(bridge.RoadType == mw.RoadType, "Brücke behält Straßentyp");
    var link = cfg.Resolve(MakeRun(0, 1, "motorway_link", role: "link", oneway: true));
    Check(link.TerrainLeft == 10, "Rampe");
    var conn = cfg.Resolve(MakeRun(0, 1, "residential", role: "connector"));
    Check(conn.TerrainLeft == 10, "Anschlussstraße");
    var other = cfg.Resolve(MakeRun(0, 1, "tertiary", role: "core"));
    Check(other.TerrainLeft == 20 && other.Resolution == RoadResolution.HighPoly, "Standard");
    Check(cfg.Resolve(MakeRun(0, 1, "motorway", oneway: true)) == mw, "Wertgleichheit der Stile");
    // Sichtstück (Straße einer höheren Stufe mit offenem Ende): Typ nach Klasse, aber ohne KI/Navi/Karte
    var vis = cfg.Resolve(MakeRun(0, 1, "track", role: "visible"));
    var track = cfg.Resolve(MakeRun(0, 1, "track", role: "core"));
    Check(vis.RoadType == track.RoadType, "Sichtstück behält Straßentyp");
    Check(vis.AiVehicles == track.AiVehicles && vis.ShowInUiMap == false && vis.GpsAvoid == true, "Sichtstück: KI wie sonst, nicht auf Karte/Navi");
    var visRes = cfg.Resolve(MakeRun(0, 1, "unclassified", role: "visible"));
    Check(visRes.AiVehicles != false && visRes.RoadType == other.RoadType, "Sichtstück einer Gemeindestraße mit KI");
    // Seitenstreifen nach shoulder=* (Issue #3): asphaltierter Rand, nicht an Autobahnen
    var shRun = MakeRun(0, 1, "primary", role: "core"); shRun.Shoulder = "yes";
    var sh = cfg.Resolve(shRun);
    Check(sh.Right?.LeftEdge == "ger_sh_as_15" && sh.Right?.RightEdge == "ger_sh_as_15" && sh.RoadType == cfg.Resolve(MakeRun(0, 1, "primary", role: "core")).RoadType, "shoulder=yes: asphaltierte Ränder");
    var shR = MakeRun(0, 1, "primary", role: "core"); shR.Shoulder = "right";
    Check(cfg.Resolve(shR).Right?.RightEdge == "ger_sh_as_15" && cfg.Resolve(shR).Right?.LeftEdge != "ger_sh_as_15", "shoulder=right: nur rechts");
    var shM = MakeRun(0, 1, "motorway", oneway: true); shM.Shoulder = "no";
    Check(cfg.Resolve(shM) == mw, "Autobahn: shoulder ändert nichts");
    var swL = MakeRun(0, 1, "residential", role: "connector"); swL.Sidewalk = "left";
    Check(cfg.Resolve(swL).Right?.LeftEdge == "ger_sw_3m_a" && cfg.Resolve(swL).Right?.RightEdge != "ger_sw_3m_a", "sidewalk=left: Gehweg nur links");
    var swB = MakeRun(0, 1, "residential", role: "connector"); swB.Sidewalk = "both"; swB.Shoulder = "yes";
    Check(cfg.Resolve(swB).Right?.LeftEdge == "ger_sw_3m_a" && cfg.Resolve(swB).Right?.RightEdge == "ger_sw_3m_a", "sidewalk=both hat Vorrang vor shoulder");
    // Sperrfläche (setzt der Writer): Straßentyp ger26, sonst wie die Regel des Stücks
    var hc = MakeRun(0, 1, "primary", role: "connector"); hc.Hatched = true;
    var hcs = cfg.Resolve(hc);
    Check(hcs.RoadType == "ger26" && hcs.TerrainLeft == conn.TerrainLeft, "Sperrfläche: ger26, Gelände wie Anschlussstraße");
    var hv = MakeRun(0, 1, "primary", role: "visible"); hv.Hatched = true;
    var hvs = cfg.Resolve(hv);
    Check(hvs.RoadType == "ger26" && hvs.ShowInUiMap == false && hvs.GpsAvoid == true, "Sperrfläche auf Sichtstück: nicht auf Karte/Navi");
}

static void MappingRejectsInvalid()
{
    string[] bad =
    [
        """{ "default": { "road_type": "GER4" } }""",
        """{ "default": { "road_type": "viel_zu_langer_name" } }""",
        """{ "default": { "road_type": "ger4", "resolution": "Ultra" } }""",
        """{ "default": { "road_type": "ger4" }, "rules": [ { "match": { "ref": "([" } } ] }""",
        """{ "default": { "road_type": "ger4" }, "rules": [ { "road_type": "ger1" } ] }""",
        """{ "default": { } }""",
        """{ "default": { "road_type": "ger4", "terain_left": 3 } }""",
        """{ "default": { "road_type": "ger4" }, "rulez": [] }""",
    ];
    foreach (var json in bad)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, json);
        bool threw = false;
        try { MappingConfig.Load(path); }
        catch (InvalidDataException) { threw = true; }
        finally { File.Delete(path); }
        Check(threw, $"nicht abgelehnt: {json}");
    }
}

static void ValidateRejectsBrokenRoads()
{
    var ok = MakeRoad("ok", Line(3, 10), MakeRun(0, 2, "primary"));
    Check(MapWriter.Validate(ok, out _, out _) is null, "gültige Straße abgelehnt");

    var dup = MakeRoad("dup", new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } }, MakeRun(0, 2, "primary"));
    Check(MapWriter.Validate(dup, out _, out _) is not null, "doppelter Punkt nicht erkannt");
    var longSeg = MakeRoad("long", new[] { new[] { 0.0, 0, 0 }, new[] { 1200.0, 0, 0 } }, MakeRun(0, 1, "primary"));
    Check(MapWriter.Validate(longSeg, out _, out _) is not null, "zu langer Abschnitt nicht erkannt");
    var gap = MakeRoad("gap", Line(4, 10), MakeRun(0, 1, "primary"), MakeRun(2, 3, "primary"));
    Check(MapWriter.Validate(gap, out _, out _) is not null, "Lücke in Läufen nicht erkannt");
    var overlap = MakeRoad("ov", Line(4, 10), MakeRun(0, 2, "primary"), MakeRun(1, 3, "primary"));
    Check(MapWriter.Validate(overlap, out _, out _) is not null, "Überlappung nicht erkannt");
    var nan = MakeRoad("nan", new[] { new[] { 0.0, 0, 0 }, new[] { double.NaN, 0, 0 } }, MakeRun(0, 1, "primary"));
    Check(MapWriter.Validate(nan, out _, out _) is not null, "NaN nicht erkannt");
}

static void BuildProducesExpectedMap()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var input = Sample();
    input.Roads.Add(MakeRoad("broken", new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 0, 0 } }, MakeRun(0, 1, "primary")));
    var (map, res) = MapWriter.Build(input, cfg);
    Check(res.RoadsWritten == 2 && res.RoadsSkipped == 1, $"geschrieben {res.RoadsWritten}, übersprungen {res.RoadsSkipped}");
    Check(res.Items == 2 + 5, $"Straßenstücke {res.Items}");
    Check(map.MapItems.Values.OfType<Road>().Count() == 7, "Anzahl Road-Items");
    // Brücke: gleicher Straßentyp, aber ohne Geländestreifen → Wechsel hinein und heraus
    Check(res.StyleChanges == 2, $"Typwechsel {res.StyleChanges}");
    Check(res.StartRoad == "c0p0", "Startpunkt auf der Autobahn");
    // Abschnitt 4 (nicht Brücke, Nachbarn nicht Brücke), Mitte zwischen z=1600 und z=1500
    Check(res.StartPosition.Y == 0 && Math.Abs(res.StartPosition.Z - 1550) < 0.01, $"Startpunkt: {res.StartPosition}");
    Check(map.NormalScale == 1 && map.CityScale == 1, "Maßstab");
    Check(map.MapItems.Values.OfType<Road>().All(r => r.Left.Terrain.Noise == TerrainNoise.Percent0), "Geländerauschen 0 %");
}

static void SaveAndReopen()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, _) = MapWriter.Build(Sample(), cfg);
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir, "testmap", true);
        var sectorDir = Path.Combine(dir, "testmap");
        int bases = Directory.EnumerateFiles(sectorDir, "*.base").Count();
        Check(MapWriter.EnsureLayerFiles(sectorDir) == bases, "je Sektor eine .layer-Datei");
        Check(MapWriter.EnsureLayerFiles(sectorDir) == 0, "zweiter Aufruf legt nichts mehr an");
        foreach (var layer in Directory.EnumerateFiles(sectorDir, "*.layer"))
            Check(new FileInfo(layer).Length == 24, "Größe der leeren .layer-Datei");
        var reopened = Map.Open(Path.Combine(dir, "testmap.mbd"));
        Check(reopened.MapItems.Count == map.MapItems.Count, "Items nach erneutem Laden");
        Check(reopened.Nodes.Count == map.Nodes.Count, "Knoten nach erneutem Laden");
        Check(reopened.MapItems.Values.OfType<Road>().All(r => r.RoadType.ToString() is "ger13" or "ger1"), "Straßentyp");
        Check(Vector3.Distance(reopened.StartPosition, map.StartPosition) < 0.01f, "Startpunkt");
    }
    finally
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }
}

static void SectorWithoutNodeIsSaved()
{
    // prüft anderes; gerundete Ecken änderten Stückzahl und Kürzungen
    CornerRounding.Enabled = false;
    try {
    // Vom Review gefunden: TruckLib legt beim Anhängen keinen Sektor für den
    // Mittelpunkt an. Mittelpunkt des 2. Stücks (80070, 128070) liegt in
    // Sektor (20, 32), beide Knoten aber in (19, 32) bzw. (20, 31).
    var cfg = MappingConfig.Load(ShippedMapping());
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [MakeRoad("c0p0", new[] { new[] { 79990.0, 0, 128450 }, new[] { 79990.0, 0, 128150 },
                                          new[] { 80150.0, 0, 127990 } }, MakeRun(0, 2, "motorway", oneway: true))],
    };
    var (map, res) = MapWriter.Build(input, cfg);
    Check(res.Items == 2, "zwei Stücke gebaut");
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-sector-" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir, "sectest", true);
        var reopened = Map.Open(Path.Combine(dir, "sectest.mbd"));
        Check(reopened.MapItems.Count == 2, $"nach erneutem Laden {reopened.MapItems.Count} statt 2 Stücke");
    }
    finally
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }
    } finally { CornerRounding.Enabled = true; }
}

static void ResolutionRecalculatesTerrain()
{
    static int Quads(string resolution)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, $$"""{ "default": { "road_type": "ger4", "terrain_left": 20, "terrain_right": 20, "resolution": "{{resolution}}" } }""");
        try
        {
            var cfg = MappingConfig.Load(path);
            var input = new IntermediateFile
            {
                Format = IntermediateFile.ExpectedFormat, Version = 1,
                Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
                Roads = [MakeRoad("r", Line(3, 150), MakeRun(0, 2, "primary"))],
            };
            var (map, _) = MapWriter.Build(input, cfg);
            return map.MapItems.Values.OfType<Road>()
                .Sum(r => r.Left.Terrain.QuadData.Rows * r.Left.Terrain.QuadData.Cols);
        }
        finally { File.Delete(path); }
    }
    int high = Quads("HighPoly"), normal = Quads("Normal");
    Check(normal > 0 && normal < high, $"Normal sollte weniger Geländequads haben als HighPoly ({normal} vs. {high})");
}

static void ConnectsThroughRoads()
{
    // prüft anderes; gerundete Ecken änderten Stückzahl und Kürzungen
    CornerRounding.Enabled = false;
    try {
    // Knoten 7 bei (0,0,0): A kommt von Süden (z>0) an, B fährt nach Norden weiter,
    // C zweigt nach Osten ab; D ist zweirichtig und falsch herum (endet an Knoten 9).
    var a = MakeRoad("a", new[] { new[] { 0.0, 0, 200 }, new[] { 0.0, 0, 100 }, new[] { 0.0, 0, 0 } }, MakeRun(0, 2, "motorway", oneway: true));
    var b = MakeRoad("b", new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 0, -100 }, new[] { 0.0, 0, -200 } }, MakeRun(0, 2, "motorway", oneway: true));
    var c = MakeRoad("c", new[] { new[] { 0.0, 0, 0 }, new[] { 60.0, 0, -40 }, new[] { 150.0, 0, -60 } }, MakeRun(0, 2, "motorway_link", role: "link", oneway: true));
    var d = MakeRoad("d", new[] { new[] { 0.0, 0, -500 }, new[] { 0.0, 0, -350 }, new[] { 0.0, 0, -200 } }, MakeRun(0, 2, "primary"));
    a.End = new EndInfo { Kind = "node", OsmNode = 7 };
    b.Start = new EndInfo { Kind = "node", OsmNode = 7 }; b.End = new EndInfo { Kind = "node", OsmNode = 9 };
    c.Start = new EndInfo { Kind = "node", OsmNode = 7 };
    d.End = new EndInfo { Kind = "node", OsmNode = 9 };
    var input = new IntermediateFile { Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 }, Roads = [a, b, c, d] };
    var (map, res) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    Check(res.Connections == 2 && res.Reversed == 1, $"Verbindungen {res.Connections}, gedreht {res.Reversed}");
    var real = res.Warnings.Where(w => !w.StartsWith("Info:")).ToList();
    Check(real.Count == 0, string.Join("; ", real));
    var roads = map.MapItems.Values.OfType<Road>().ToList();
    // a→b durchgehend; c beginnt eigenständig; b→d verbunden
    var atNode7 = roads.Where(r => r.ForwardNode.Position == Vector3.Zero || r.Node.Position == Vector3.Zero).ToList();
    // Abzweig c ist bis zum Rand der Autobahn gekürzt (keine Überlagerung ohne Prefab)
    var cFirst = roads.Where(r => r.Node.Position.X > 0.5f && r.Node.Position.Z > -45 && r.ForwardNode.Position.X > r.Node.Position.X)
                      .MinBy(r => r.Node.Position.X)!;
    Check(cFirst.BackwardItem is null, "Abzweig bleibt offen");
    Check(cFirst.Node.Position.X > 5, $"Abzweig gekürzt (Anfang x = {cFirst.Node.Position.X:0.0})");
    Check(res.BranchesTrimmed == 1 && res.Overlaps!.Count == 0, $"gekürzt {res.BranchesTrimmed}, Überlagerungen {res.Overlaps!.Count}");
    var bFirst = roads.Single(r => r.Node.Position == Vector3.Zero && r.ForwardNode.Position.X == 0);
    Check(bFirst.BackwardItem is Road, "Geradeaus verbunden");
    var dir = MapWriter.Validate(d, out _, out _);
    Check(dir is null && d.Points[0][2] == -200, "Zweirichtungsstraße umgedreht");
    var dFirst = roads.Single(r => Math.Abs(r.Node.Position.Z + 200) < 0.01f && r.ForwardNode.Position.Z < -200);
    Check(dFirst.BackwardItem is Road, "b→d verbunden");
    var dir2 = Path.Combine(Path.GetTempPath(), "osm2ets-conn-" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir2, "conn", true);
        var re = Map.Open(Path.Combine(dir2, "conn.mbd"));
        Check(re.MapItems.Count == map.MapItems.Count && re.Nodes.Count == map.Nodes.Count, "Speichern/Laden");
    }
    finally { if (Directory.Exists(dir2)) Directory.Delete(dir2, true); }
    } finally { CornerRounding.Enabled = true; }
}

static void LookListerReadsArchive()
{
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-looks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        const string sii = """
            SiiNunit
            {
            road_look : road.ger4 {
             name: "ger 1+1 test"
             road_size: 9.5
            }
            road_look : road.tmpl_test {
             name: "Vorlage Test"
            }
            }
            """;
        var writer = new HashFsV2Writer();
        writer.Add(Encoding.UTF8.GetBytes(sii), "/def/world/road_look.template.sii");
        writer.Add(Encoding.UTF8.GetBytes("SiiNunit\n{\n}\n"), "/def/world/other.sii");
        writer.Save(Path.Combine(dir, "def.scs"));
        File.WriteAllText(Path.Combine(dir, "kaputt.scs"), "kein Archiv");

        var warnings = new List<string>();
        var looks = LookLister.List(dir, null, false, warnings);
        Check(looks.Count == 2, $"2 Straßentypen erwartet, gefunden {looks.Count}");
        Check(looks.Any(l => l.TokenCandidate == "ger4" && l.ValidToken && l.Summary.Contains("road_size")), "ger4");
        Check(looks.Any(l => l.TokenCandidate == "tmpl_test"), "tmpl_test");
        Check(warnings.Any(w => w.Contains("kaputt.scs")), "Warnung für kaputtes Archiv fehlt");
        var filtered = LookLister.List(dir, "vorlage", false, []);
        Check(filtered.Count == 1 && filtered[0].TokenCandidate == "tmpl_test", "Filter");
    }
    finally
    {
        Directory.Delete(dir, true);
    }
}

static void MinorWaysHiddenFromNavigation()
{
    var track = MakeRoad("track", new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 0, -100 } }, MakeRun(0, 1, "track"));
    var foot = MakeRoad("foot", new[] { new[] { 100.0, 0, 0 }, new[] { 100.0, 0, -100 } }, MakeRun(0, 1, "path"));
    var aisleRun = MakeRun(0, 1, "service"); aisleRun.Service = "parking_aisle";
    var aisle = MakeRoad("aisle", new[] { new[] { 200.0, 0, 0 }, new[] { 200.0, 0, -100 } }, aisleRun);
    var street = MakeRoad("street", new[] { new[] { 300.0, 0, 0 }, new[] { 300.0, 0, -100 } }, MakeRun(0, 1, "residential"));
    var wildRun = MakeRun(0, 1, "path"); wildRun.Informal = true;
    var wild = MakeRoad("wild", new[] { new[] { 400.0, 0, 0 }, new[] { 400.0, 0, -100 } }, wildRun);
    var input = new IntermediateFile { Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 }, Roads = [track, foot, aisle, street, wild] };
    var (map, _) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    Road At(double x) => map.MapItems.Values.OfType<Road>().Single(r => Math.Abs(r.Node.Position.X - x) < 0.5);
    var t = At(0); var f = At(100); var a = At(200); var s = At(300);
    // Feldweg hier ohne Anschluss ans Netz: nicht erreichbar → nicht geheim, sondern nicht auf der Karte
    Check(!t.Secret && !t.ShowInUiMap && t.GpsAvoid && !t.AiVehicles, $"Feldweg: secret {t.Secret}, gps_avoid {t.GpsAvoid}, ai {t.AiVehicles}");
    Check(!f.ShowInUiMap && f.GpsAvoid && !f.AiVehicles, $"Fußweg: ui_map {f.ShowInUiMap}, gps_avoid {f.GpsAvoid}");
    Check(!a.ShowInUiMap && a.GpsAvoid, $"Parkplatzgasse: ui_map {a.ShowInUiMap}, gps_avoid {a.GpsAvoid}");
    Check(s.ShowInUiMap && !s.GpsAvoid && !s.Secret, $"Wohnstraße unverändert: ui_map {s.ShowInUiMap}, gps_avoid {s.GpsAvoid}, secret {s.Secret}");
    Check(t.RoadType == "blke27" && t.Right.Look == "2_blke" && f.RoadType == "un11_sw" && a.RoadType == "ger4", $"Typen {t.RoadType}/{f.RoadType}/{a.RoadType}");
    // Trampelpfad (informal=yes): Erde statt Asphalt
    var w = At(400);
    Check(w.RoadType == "look29" && w.Material == "32" && !w.ShowInUiMap && w.GpsAvoid && !w.AiVehicles && f.Material != "32", $"Trampelpfad {w.RoadType}/{w.Material}, Fußweg {f.Material}");
    var cfg = MappingConfig.Load(ShippedMapping()); var g = MakeRun(0, 1, "footway"); g.Surface = "ground"; var gb = MakeRun(0, 1, "footway"); gb.Surface = "ground"; gb.Bridge = true;
    Check(cfg.Resolve(g).RoadType == "look29" && cfg.Resolve(gb).RoadType == "un11_sw", "Fußweg auf Erde / auf einer Brücke");
}

static void RestrictedWaysHidden()
{
    var run = MakeRun(0, 1, "residential"); run.Access = "private";
    var priv = MakeRoad("priv", new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 0, -100 } }, run);
    var trackRun = MakeRun(0, 1, "track"); trackRun.Access = "no";
    var track = MakeRoad("track", new[] { new[] { 100.0, 0, 0 }, new[] { 100.0, 0, -100 } }, trackRun);
    var input = new IntermediateFile { Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 }, Roads = [priv, track] };
    var cfg = MappingConfig.Load(ShippedMapping());
    var (map, _) = MapWriter.Build(input, cfg);
    Road At(double x) => map.MapItems.Values.OfType<Road>().Single(r => Math.Abs(r.Node.Position.X - x) < 0.5);
    var p = At(0); var t = At(100);
    var normal = cfg.Resolve(MakeRun(0, 1, "residential"));
    Check(p.RoadType == normal.RoadType, $"Typ {p.RoadType}, erwartet {normal.RoadType}");
    // Geheimstraße (nach dem Befahren auf der Karte): das Spiel verbietet dort „GPS meiden“
    Check(p.ShowInUiMap && p.Secret && !p.GpsAvoid && !p.AiVehicles, $"Privatstraße: ui_map {p.ShowInUiMap}, secret {p.Secret}, gps_avoid {p.GpsAvoid}, ai {p.AiVehicles}");
    // Geheimstraße ohne „GPS meiden“ (sonst Fehler im Spiel: Secret road item with 'GPS avoid' flag set)
    Check(t.Secret && t.ShowInUiMap && !t.GpsAvoid, $"gesperrter Feldweg: secret {t.Secret}, ui_map {t.ShowInUiMap}, gps_avoid {t.GpsAvoid}");
}


static void MedianTerrainStopsAtOtherCarriageway()
{
    // ger16 („hw 3 lanes one way“): Modell −9,0…+8,0 m um die Straßenlinie (Mitte −0,5 m).
    // Zwei Richtungsfahrbahnen, Linien 22 m bzw. 19 m auseinander: zwischen den linken
    // Modellrändern bleiben 4 m bzw. 1 m Mittelstreifen.
    foreach (var (dist, gap) in new[] { (22.0, 4f), (19.0, 1f) })
    {
        var st = new ResolvedStyle("ger16", 60, 60, RoadResolution.HighPoly, null, null, Width: 17, ModelCenter: -0.5f);
        var east = MakeRoad("e", new[] { new[] { 0.0, 0, 0 }, new[] { 300.0, 0, 0 } }, MakeRun(0, 1, "motorway", oneway: true));
        var west = MakeRoad("w", new[] { new[] { 300.0, 0, -dist }, new[] { 0.0, 0, -dist } }, MakeRun(0, 1, "motorway", oneway: true));
        var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [east] = [st], [west] = [st] };
        TerrainClearance.Widen(styles);
        TerrainClearance.Apply([east, west], styles);
        foreach (var r in new[] { east, west })
        {
            var s = styles[r][0];
            // linke Seite (Mittelstreifen): reicht nicht bis an den fremden Modellrand …
            Check(s.TerrainLeft <= gap - TerrainClearance.EdgeClear + 1e-3f, $"{r.Id} {dist} m: Mittelstreifen-Gelände {s.TerrainLeft} m bei {gap} m Lücke");
            // … und beide zusammen decken die Lücke (kein Spalt zum Füllgelände)
            Check(2 * s.TerrainLeft >= gap - 1e-3f, $"{r.Id} {dist} m: Lücke nicht gedeckt ({s.TerrainLeft} m je Seite)");
            Check(s.TerrainRight == 60, $"{r.Id}: Außenseite verändert ({s.TerrainRight})");
        }
    }
    TerrainClearance.Share = false; TerrainClearance.SearchRadius = 80f;
}

static void GapBetweenRoadsIsRamped()
{
    // Richtungsfahrbahn A (y 0) nach Osten, Gegenfahrbahn B (y 0,6) nach Westen nördlich davon.
    // ger13 (−4,5…+8,0 m): die linken Ränder zeigen zueinander. Fall 1 parallel (Lücke 11 m),
    // Fall 2 zusammenlaufend (Lücke 21 m → 1 m): je Spalte gekürzt, nie im Modell der anderen.
    var cfg = MappingConfig.Load(ShippedMapping());
    foreach (var converge in new[] { false, true })
    {
        double zB0 = converge ? -30 : -20, zB1 = converge ? -10 : -20;
        var a = MakeRoad("a", new[] { new[] { 0.0, 0, 0 }, new[] { 300.0, 0, 0 } }, MakeRun(0, 1, "motorway", oneway: true));
        var b = MakeRoad("b", new[] { new[] { 300.0, 0.6, zB0 }, new[] { 0.0, 0.6, zB1 } }, MakeRun(0, 1, "motorway", oneway: true));
        int nx = 51, nz = 31;
        var input = new IntermediateFile
        {
            Format = IntermediateFile.ExpectedFormat, Version = 1,
            Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
            Roads = [a, b],
            TerrainGrid = new TerrainGridEntry { Origin = [-100, -100], Cell = 10, Nx = nx, Nz = nz, Heights = new float[nx * nz] },
        };
        var (map, _) = MapWriter.Build(input, cfg);
        var roads = map.MapItems.Values.OfType<Road>().ToList();
        // Linien wie geschrieben (Spurzentrierung verschiebt sie seitlich): z(x) aus den Knoten
        double LineZ(bool isA, double x)
        {
            var pts = roads.Where(r => (r.Node.Position.Y < 0.3f) == isA)
                           .SelectMany(r => new[] { r.Node.Position, r.ForwardNode.Position })
                           .OrderBy(p => p.X).ToList();
            for (int k = 0; k < pts.Count - 1; k++)
                if (x >= pts[k].X && x <= pts[k + 1].X && pts[k + 1].X > pts[k].X)
                    return pts[k].Z + (pts[k + 1].Z - pts[k].Z) * (x - pts[k].X) / (pts[k + 1].X - pts[k].X);
            return double.NaN;
        }
        // zugewandte Modellränder: A (nach Osten) links = −z, B (nach Westen) links = +z, je 4,5 m
        double EdgeA(double x) => LineZ(true, x) - 4.5;
        double EdgeB(double x) => LineZ(false, x) + 4.5;
        int checkedPts = 0;
        foreach (var r in roads)
        {
            bool isA = r.Node.Position.Y < 0.3f;
            foreach (var o in r.Left.Terrain.QuadData.Offsets)
            {
                var p = r.Node.Position + o.Data;
                if (p.X < 20 || p.X > 280) continue;   // Enden auslassen
                double ea = EdgeA(p.X), eb = EdgeB(p.X);
                if (double.IsNaN(ea) || double.IsNaN(eb)) continue;
                // nie im Modell der anderen Fahrbahn (kleine Toleranz für Sehne/Kurve)
                if (isA) Check(p.Z >= eb - 0.05, $"A-Gelände im Modell von B: z {p.Z:0.00} < {eb:0.00} (x {p.X:0})");
                else Check(p.Z <= ea + 0.05, $"B-Gelände im Modell von A: z {p.Z:0.00} > {ea:0.00} (x {p.X:0})");
                // Höhe auf der geraden Rampe zwischen beiden Rändern (0 bei A, 0,6 bei B), 5 cm tiefer
                double gap = ea - eb;
                double od = isA ? p.Z - eb : ea - p.Z;   // Abstand zum fremden Rand
                // volle Rampe gilt bis TerrainFill.GoreFull (8 m) vor der anderen Fahrbahn
                if (gap > 0.5 && od < TerrainFill.GoreFull)
                {
                    double f = Math.Clamp((ea - p.Z) / gap, 0, 1);
                    double want = 0.6 * f - TerrainFill.RoadTerrainDrop;
                    Check(Math.Abs(p.Y - want) < 0.06, $"{(isA ? "A" : "B")}: Höhe {p.Y:0.00} statt {want:0.00} bei z {p.Z:0.00} (x {p.X:0}, Lücke {gap:0.0})");
                }
                checkedPts++;
            }
        }
        Check(checkedPts > 20, $"zu wenige Geländepunkte geprüft ({checkedPts})");
        // Deckung: an jeder Stelle reicht das Gelände von beiden Seiten zusammen über die ganze Lücke
        for (double x = 30; x <= 270; x += 5)
        {
            double reachA = EdgeA(x), reachB = EdgeB(x);
            foreach (var r in roads)
            {
                bool isA = r.Node.Position.Y < 0.3f;
                foreach (var o in r.Left.Terrain.QuadData.Offsets)
                {
                    var p = r.Node.Position + o.Data;
                    if (Math.Abs(p.X - x) > 3) continue;
                    if (isA) reachA = Math.Min(reachA, p.Z); else reachB = Math.Max(reachB, p.Z);
                }
            }
            Check(reachA <= reachB + 0.2, $"Lücke ohne Straßengelände bei x {x}: A bis z {reachA:0.00}, B bis z {reachB:0.00} ({(converge ? "zusammenlaufend" : "parallel")})");
        }
    }
}

static void NarrowRoadTerrainReachesGrid()
{
    // Straße (ger1, ±4 m) auf Höhe 0 nach Osten, rechts (+z) Einschnitt: Raster 0 bis z = 5, dann
    // Steigung k. Schmale rechte Seite: der Außenrand muss die Rasterhöhe erreichen (früher lag er
    // fast auf Fahrbahnhöhe und das Füllgelände dahinter höher – Kante), bei steilem Raster
    // höchstens TerrainFill.MaxSlope ab dem flachen Streifen.
    foreach (var (size, k) in new[] { (6f, 0.3f), (4f, 1.5f) })
    {
        int nx = 41, nz = 41;
        var grid = new TerrainGridEntry { Origin = [-100, -100], Cell = 5, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
                grid.Heights[j * nx + i] = MathF.Max(0, (-100 + j * 5 - 5) * k);
        var map = new Map();
        var rd = Road.Add(map, new Vector3(0, 0, 0), new Vector3(30, 0, 0), "ger1", size, size);
        TerrainFill.Mode = 'D';
        var pa = rd.Node.Position; var pb = rd.ForwardNode.Position;
        int n = TerrainFill.ShapeRoadSide(rd.Right.Terrain, grid, pa, pb, size, +1, 4f, Vector2.UnitX, Vector2.UnitX, null, Vector3.UnitX, Vector3.UnitX, null);
        Check(n > 0, "keine Höhenpunkte");
        var outer = rd.Right.Terrain.QuadData.Offsets.GroupBy(o => o.X).Select(g => g.OrderBy(o => o.Y).Last()).ToList();
        float rows = TerrainFill.NearFlat + TerrainFill.NearBlend;
        float flat = TerrainFill.NearFlat * size / rows;
        foreach (var o in outer)
        {
            var p = pa + o.Data;
            float g = grid.HeightAt(p.X, p.Z);
            float want = MathF.Min(g, TerrainFill.MaxSlope * (size - flat)) - TerrainFill.RoadTerrainDrop;
            Check(MathF.Abs(p.Y - want) < 0.05f, $"Seite {size} m, Steigung {k}: Außenrand {p.Y:0.00} statt {want:0.00} (Raster {g:0.00}) bei x {p.X:0.0}");
        }
    }
}

static void PrefabLeadKeepsRunAttributes()
{
    // Straße 0…90 m, Abschnitte 3–5 Brücke. Ende an einem Prefab-Knoten bei x 95: die Punkte ab
    // x 70 fallen weg, der Einlauf ersetzt die Abschnitte ab Punkt 6 – die waren keine Brücke.
    // Früher erbte der Lauf, der bei Punkt 6 endete (die Brücke), den Einlauf: BT 46 an der A 9
    // ohne Straßengelände bis zum Prefab.
    double[][] Pts() => Enumerable.Range(0, 10).Select(i => new[] { i * 10.0, 0, 0 }).ToArray();
    var r = MakeRoad("t", Pts(), MakeRun(0, 3, "tertiary"), MakeRun(3, 6, "tertiary", bridge: true), MakeRun(6, 9, "tertiary"));
    Interchanges.SetTail(r, new Vector3(95, 0, 5), Vector3.UnitX, 20f);
    int segs = r.Points.Count - 1;
    Check(segs >= 7, $"unerwartete Punktzahl {r.Points.Count}");
    bool Bridge(RoadEntry e, int seg) => e.Runs.First(x => x.From <= seg && seg < x.To).Bridge;
    Check(e2(r), "Läufe decken nicht alle Abschnitte");
    Check(!Bridge(r, segs - 1) && !Bridge(r, segs - 2), "Einlauf am Ende als Brücke markiert");
    Check(Bridge(r, 3) && Bridge(r, 5) && !Bridge(r, 2), "Brücke davor verändert");
    // gespiegelt: Anfang an einem Prefab-Knoten bei x −5, Brücke auf den Abschnitten 3–5
    var h = MakeRoad("h", Pts(), MakeRun(0, 3, "tertiary"), MakeRun(3, 6, "tertiary", bridge: true), MakeRun(6, 9, "tertiary"));
    Interchanges.SetHead(h, new Vector3(-5, 0, 5), Vector3.UnitX, 20f);
    Check(e2(h), "Läufe (Anfang) decken nicht alle Abschnitte");
    Check(!Bridge(h, 0) && !Bridge(h, 1), "Einlauf am Anfang als Brücke markiert");
    int firstBridge = Enumerable.Range(0, h.Points.Count - 1).First(sg => Bridge(h, sg));
    Check(Math.Abs(h.Points[firstBridge][0] - 30) < 1e-6, $"Brücke beginnt bei x {h.Points[firstBridge][0]} statt 30");

    static bool e2(RoadEntry e)
    {
        int n = e.Points.Count - 1;
        for (int sg = 0; sg < n; sg++) if (e.Runs.Count(x => x.From <= sg && sg < x.To) != 1) return false;
        return e.Runs[0].From == 0 && e.Runs[^1].To == n;
    }
}

static void PrefabLaneBoundAtNode()
{
    // Straße r (halbe Breite 4) endet bei x = 0 an einem Prefab, das bei x > 0 liegt. Dessen äußere Spur
    // setzt die Straße fort; ihr Spurpunkt (1, 2) liegt 2 m innerhalb des Straßenrands (z = 4).
    var st = new ResolvedStyle("ger1", 20, 20, RoadResolution.HighPoly, null, null, Width: 8);
    var r = MakeRoad("r", new[] { new[] { -50.0, 0, 0 }, new[] { 0.0, 0, 0 } }, MakeRun(0, 1, "primary"));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [r] = [st] };
    var old = (RoadCap.PrefabCentres, RoadCap.UseNodeBounds, RoadCap.PrefabLanes);
    try
    {
        RoadCap.PrefabLanes = null;
        RoadCap.PrefabCentres = [(new Vector3(1, 0, 2), Vector2.Zero, Vector2.UnitX)];
        var cap = RoadCap.Build([r], styles, null);
        // letzte Spalte: Strahl vom Rand quer nach außen, längs der Knotenlinie – frei
        float g0 = cap.RayFree(new Vector2(0, 4), Vector2.UnitY, 20, r, new Vector2(-50, 0), Vector2.Zero);
        Check(g0 >= 20 - 1e-3f, $"Strahl längs der Knotenlinie gesperrt ({g0:0.00})");
        // Strahl ins Prefab hinein: gesperrt erst ab der Knotenlinie (x = 0), nicht schon am Anfang
        float g1 = cap.RayFree(new Vector2(-2, 2), Vector2.UnitX, 20, r, new Vector2(-50, -10), new Vector2(0, -10));
        Check(MathF.Abs(g1 - 2) < 1e-3f, $"Strahl ins Prefab: {g1:0.00} statt 2");
        // ohne Knotengrenze wie bisher: Scheibe (3 m) reicht über den Rand, Spalte ohne Gelände
        RoadCap.UseNodeBounds = false;
        var cap0 = RoadCap.Build([r], styles, null);
        float g2 = cap0.RayFree(new Vector2(0, 4), Vector2.UnitY, 20, r, new Vector2(-50, 0), Vector2.Zero);
        Check(g2 < 1e-3f, $"Prüfaufbau: ohne Knotengrenze sollte die Spalte gesperrt sein ({g2:0.00})");
    }
    finally { (RoadCap.PrefabCentres, RoadCap.UseNodeBounds, RoadCap.PrefabLanes) = old; }
}

static void BridgeAboveIsNoNeighbour()
{
    // Fahrbahn A (y 0) und B (y 0,5) parallel 20 m auseinander, dazwischen quer darüber eine
    // Brücke C (y 10). Für das Straßengelände von A ist B der Nachbar, nicht die Brücke darüber.
    var st = new ResolvedStyle("ger1", 60, 60, RoadResolution.HighPoly, null, null, Width: 8);
    var a = MakeRoad("a", new[] { new[] { 0.0, 0, 0 }, new[] { 200.0, 0, 0 } }, MakeRun(0, 1, "primary"));
    var b = MakeRoad("b", new[] { new[] { 0.0, 0.5, 20 }, new[] { 200.0, 0.5, 20 } }, MakeRun(0, 1, "primary"));
    var c = MakeRoad("c", new[] { new[] { 100.0, 10, -50 }, new[] { 100.0, 10, 70 } }, MakeRun(0, 1, "primary", bridge: true));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [a] = [st], [b] = [st], [c] = [st] };
    var cap = RoadCap.Build([a, b, c], styles, null);
    // Punkt im Zwickel neben A, 1 m neben der Brücke (im Grundriss)
    var (d, hgt, br, _) = cap.NearestOther(95, 8, a, TerrainFill.GoreDist, 0f);
    Check(!br && MathF.Abs(hgt - 0.5f) < 1e-3f, $"Nachbar ist die Brücke (Höhe {hgt:0.00}, Brücke {br})");
    Check(MathF.Abs(d - 8f) < 0.05f, $"Abstand zu B {d:0.00} statt 8");
    // ohne Bezugshöhe (alte Abfrage) wäre es die Brücke
    var (_, h0, b0, _) = cap.NearestOther(95, 8, a, TerrainFill.GoreDist);
    Check(b0 && h0 > 5, "Prüfaufbau: ohne Bezugshöhe sollte die Brücke am nächsten sein");
}

static void FillStaysBelowRoadTerrain()
{
    // Straße auf Höhe 0 nach Osten; nördlich (−z) ein Hang (Raster steigt ab 6 m mit 25 %), südlich
    // eben. Kein Füllgelände-Eckpunkt über Asphalt (mind. 0,25 m darunter) oder über dem
    // Straßengelände (mind. TerrainMargin − SettleTol darunter).
    int nx = 61, nz = 41;
    var heights = new float[nx * nz];
    for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++)
        {
            float z = -200 + j * 10, x = -100 + i * 10;
            heights[j * nx + i] = MathF.Max(0, (-z - 6) * 0.25f) + 0.002f * x;
        }
    var road = MakeRoad("r", new[] { new[] { 0.0, 0, 0 }, new[] { 200.0, 0.4, 0 } }, MakeRun(0, 1, "primary"));
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [road],
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -200], Cell = 10, Nx = nx, Nz = nz, Heights = heights },
    };
    var (map, _) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    var rd = map.MapItems.Values.OfType<Road>().ToList();
    var fill = map.MapItems.Values.OfType<Terrain>().ToList();
    Check(rd.Count > 0 && fill.Count > 0, "keine Straße oder kein Füllgelände");
    // Straßengelände-Höhe an (x, z) über die Quads der Straßenseiten (je Spalte linear in z)
    float RoadSurface(float x, float z, out bool covered)
    {
        covered = false;
        foreach (var r in rd)
        {
            var pa = r.Node.Position; var pb = r.ForwardNode.Position;
            if (x < pa.X || x > pb.X) continue;
            float t = (x - pa.X) / (pb.X - pa.X), y = pa.Y + (pb.Y - pa.Y) * t;
            if (MathF.Abs(z) <= 4f) { covered = true; return y; }
            foreach (var (side, sign) in new[] { (r.Left.Terrain, -1f), (r.Right.Terrain, 1f) })
            {
                if (side.Size <= 0 || MathF.Sign(z) != MathF.Sign(sign)) continue;
                var cols = side.QuadData.Offsets.GroupBy(o => o.X).OrderBy(g => g.Key).ToList();
                if (cols.Count < 2) continue;
                int ci = Math.Clamp((int)MathF.Floor(t * side.QuadData.Cols), 0, side.QuadData.Cols - 1);
                var prof = side.QuadData.Offsets.Where(o => o.X == ci).Select(o => pa + o.Data).OrderBy(p => MathF.Abs(p.Z)).ToList();
                var prof2 = side.QuadData.Offsets.Where(o => o.X == ci + 1).Select(o => pa + o.Data).OrderBy(p => MathF.Abs(p.Z)).ToList();
                if (prof.Count < 2 || prof2.Count < 2) continue;
                float Lin(List<Vector3> pr)
                {
                    var all = new List<Vector3> { new(pr[0].X, y, sign * 4f) }; all.AddRange(pr);
                    for (int k = 0; k < all.Count - 1; k++)
                        if (MathF.Abs(z) >= MathF.Abs(all[k].Z) && MathF.Abs(z) <= MathF.Abs(all[k + 1].Z))
                        {
                            float u = (MathF.Abs(z) - MathF.Abs(all[k].Z)) / MathF.Max(1e-4f, MathF.Abs(all[k + 1].Z) - MathF.Abs(all[k].Z));
                            return all[k].Y + (all[k + 1].Y - all[k].Y) * u;
                        }
                    return float.NaN;
                }
                float h1 = Lin(prof), h2 = Lin(prof2);
                if (float.IsNaN(h1) || float.IsNaN(h2)) continue;
                float u2 = Math.Clamp((x - prof[0].X) / MathF.Max(1e-3f, prof2[0].X - prof[0].X), 0, 1);
                covered = true;
                return h1 + (h2 - h1) * u2;
            }
        }
        return float.NaN;
    }
    int under = 0, beside = 0;
    foreach (var t in fill)
        foreach (var side in new[] { t.Left.Terrain, t.Right.Terrain })
            foreach (var o in side.QuadData.Offsets)
            {
                var p = t.Node.Position + o.Data;
                if (p.X < 15 || p.X > 185) continue;
                float s = RoadSurface(p.X, p.Z, out bool cov);
                if (!cov || float.IsNaN(s)) continue;
                if (MathF.Abs(p.Z) <= 4f) { Check(p.Y <= s - 0.25f, $"Füllgelände unter Asphalt zu hoch: {p.Y:0.00} bei Fahrbahn {s:0.00} (x {p.X:0.0}, z {p.Z:0.0})"); under++; }
                else { Check(p.Y <= s - CoverCap.TerrainMargin + CoverCap.SettleTol + 0.02f, $"Füllgelände über dem Straßengelände: {p.Y:0.00} bei {s:0.00} (x {p.X:0.0}, z {p.Z:0.0})"); beside++; }
            }
    Check(under > 5 && beside > 5, $"zu wenige Punkte geprüft ({under}/{beside})");
}

static void UnderpassLowersTerrainUnderBridge()
{
    // Untere Straße (y 0) nach Osten bei z 0; darüber quer eine 40 m lange Brücke (y 6, x 100,
    // z −20…20) mit ebenerdigen Zufahrten. Daneben (x 114) eine ebenerdige Straße auf y 6, die vor
    // der unteren Straße endet (wie eine Richtungsfahrbahn ohne eigene Brücke).
    var st = new ResolvedStyle("ger1", 60, 60, RoadResolution.HighPoly, null, null, Width: 8);
    var low = MakeRoad("low", new[] { new[] { 0.0, 0, 0 }, new[] { 200.0, 0, 0 } }, MakeRun(0, 1, "primary"));
    var up = MakeRoad("up", new[] { new[] { 100.0, 6, -150 }, new[] { 100.0, 6, -20 }, new[] { 100.0, 6, 20 }, new[] { 100.0, 6, 150 } },
        MakeRun(0, 1, "primary"), MakeRun(1, 2, "primary", bridge: true), MakeRun(2, 3, "primary"));
    var side = MakeRoad("side", new[] { new[] { 114.0, 6, -150 }, new[] { 114.0, 6, -14 } }, MakeRun(0, 1, "primary"));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [low] = [st], [up] = [st, st, st], [side] = [st] };
    var u = Underpasses.Build([low, up, side], styles, []);
    Check(u.Count == 1, $"{u.Count} Unterführungen statt 1");
    float floor = -Underpasses.FloorDrop;
    // unter der Brückenmitte (über der unteren Straße): Sohle
    Check(MathF.Abs(u.Cap(102, 0, 6) - floor) < 0.01f, $"Sohle {u.Cap(102, 0, 6):0.00} statt {floor:0.00}");
    // 10 m vom Ende in die Brücke hinein: Böschung (Neigung mindestens Slope)
    float expect = floor + Underpasses.Slope * (10 - 4 - Underpasses.Shoulder);
    Check(MathF.Abs(u.Cap(98, 10, 6) - expect) < 0.05f, $"Böschung {u.Cap(98, 10, 6):0.00} statt {expect:0.00}");
    // neben der Brücke: Kegel
    float cone = floor + Underpasses.Slope * 3;
    Check(MathF.Abs(u.Cap(100 - 4 - Underpasses.SideMargin - 3, 0, 6) - cone) < 0.05f, $"Kegel {u.Cap(91, 0, 6):0.00} statt {cone:0.00}");
    // vor dem Brückenende und weit seitlich: unverändert
    Check(u.Cap(100, -40, 6) == 6 && u.Cap(160, 0, 6) == 6, "außerhalb der Unterführung verändert");
    // Damm der ebenerdigen Straße daneben bleibt (höchstens FloorDrop darunter)
    Check(u.Cap(114, -16, 6) >= 6 - Underpasses.FloorDrop - 1e-3f, $"Damm daneben angeschnitten: {u.Cap(114, -16, 6):0.00}");
    // Kreuzungs-Prefab am Brückenende: Gelände unter seiner Ecke bleibt oben, die untere Straße frei
    var corner = new Vector3(107, 6, 12);
    float bare = Underpasses.Build([low, up], styles, []).Cap(107, 12, 6);
    var up2 = Underpasses.Build([low, up], styles, [corner]);
    Check(bare < 5.5f && up2.Cap(107, 12, 6) > 5.99f, $"Ecke hängt in der Luft: {bare:0.00} → {up2.Cap(107, 12, 6):0.00}");
    Check(up2.Cap(107, 3, 6) <= floor + Underpasses.Slope * 1 + 0.01f && MathF.Abs(up2.Cap(104, 3, 6) - floor) < 0.01f, "Damm der Ecke ragt auf die untere Straße");
    // Brücke über nichts (Tal): keine Unterführung
    var u2 = Underpasses.Build([up], new Dictionary<RoadEntry, ResolvedStyle[]> { [up] = [st, st, st] }, []);
    Check(u2.Count == 0, "Brücke ohne Straße darunter als Unterführung erkannt");
    // ganze Karte: Raster auf Brückenhöhe – unter der Brücke liegt das Füllgelände trotzdem unten
    int nx = 41, nz = 41;
    var heights = Enumerable.Repeat(6f, nx * nz).ToArray();
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1,
        Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [low, up],
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -200], Cell = 10, Nx = nx, Nz = nz, Heights = heights },
    };
    var (map, _) = MapWriter.Build(input, MappingConfig.Load(ShippedMapping()));
    var near = map.MapItems.Values.OfType<Terrain>()
        .SelectMany(t => new[] { t.Left.Terrain, t.Right.Terrain }.SelectMany(sd => sd.QuadData.Offsets.Select(o => t.Node.Position + o.Data)))
        .Where(p => MathF.Abs(p.X - 100) < 6 && MathF.Abs(p.Z) < 8).ToList();
    Check(near.Count > 0, "kein Füllgelände unter der Brücke");
    Check(near.All(p => p.Y < 1f), $"Füllgelände unter der Brücke bis {near.Max(p => p.Y):0.00} m (Brücke 6 m)");
    // Brückenkörper mit Brüstung (Straßentyp der Brücke: Standard ger1 → shared_simple, dlc_no_6)
    // statt der Geländer an beiden Rändern
    var bridgeItems = map.MapItems.Values.OfType<Road>().Where(r => r.Left.Terrain.Size == 0 && r.Right.Terrain.Size == 0).ToList();
    Check(bridgeItems.Count > 0 && bridgeItems.All(r =>
            new[] { r.Left, r.Right }.SelectMany(sd => sd.Railings.Models).Count(m => m.Model.ToString() == "dlc_no_6") == 1 &&
            new[] { r.Left, r.Right }.SelectMany(sd => sd.Railings.Models).All(m => m.Model.ToString() != "mod_ger_3")),
        "Brücke ohne Körper oder mit zusätzlichem Geländer");
}

static void BridgeBodyOnTwinBridges()
{
    // Zwei Richtungsfahrbahnen (z −10 nach Osten, z +10 nach Westen – Gegenfahrbahn links), je mit
    // 40 m Brücke über eine Straße bei x 100 (y 0); die westliche Fahrbahn liegt 0,5 m höher.
    var low = MakeRoad("low", new[] { new[] { 100.0, 0, -200 }, new[] { 100.0, 0, 200 } }, MakeRun(0, 1, "primary"));
    var east = MakeRoad("east", new[] { new[] { 0.0, 7, 10 }, new[] { 80.0, 7, 10 }, new[] { 100.0, 7, 10 }, new[] { 120.0, 7, 10 }, new[] { 200.0, 7, 10 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 3, "motorway", oneway: true, bridge: true), MakeRun(3, 4, "motorway", oneway: true));
    var west = MakeRoad("west", new[] { new[] { 200.0, 7.5, -10 }, new[] { 121.0, 7.5, -10 }, new[] { 79.0, 7.5, -10 }, new[] { 0.0, 7.5, -10 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 2, "motorway", oneway: true, bridge: true), MakeRun(2, 3, "motorway", oneway: true));
    var warnings = new List<string>();
    var bodies = BridgeBodies.Plan([low, east, west], new BridgeBodySpec { Railing = "dlc_it_8" }, warnings);
    Check(bodies.Count == 1, $"{bodies.Count} Brückenkörper statt 1");
    var b = bodies[0];
    Check(b.Road == east && b.Partner == "west", $"Träger {b.Road.Id} statt der tieferen Fahrbahn east");
    Check(MathF.Abs(b.Offset - 12f) < 0.01f, $"Versatz {b.Offset:0.00} statt 12 (halber Abstand 10 + 2)");
    Check(east.Points.Count == 4 && east.Runs[1].From == 1 && east.Runs[1].To == 2 && east.Runs[2].From == 2 && east.Runs[2].To == 3,
        "Brücke des Trägers nicht zu einem Stück zusammengelegt");
    // ohne Straße darunter kein Körper
    var e2 = MakeRoad("e2", new[] { new[] { 0.0, 7, 10 }, new[] { 80.0, 7, 10 }, new[] { 120.0, 7, 10 }, new[] { 200.0, 7, 10 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 2, "motorway", oneway: true, bridge: true), MakeRun(2, 3, "motorway", oneway: true));
    var w2 = MakeRoad("w2", new[] { new[] { 200.0, 7, -10 }, new[] { 120.0, 7, -10 }, new[] { 80.0, 7, -10 }, new[] { 0.0, 7, -10 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 2, "motorway", oneway: true, bridge: true), MakeRun(2, 3, "motorway", oneway: true));
    Check(BridgeBodies.Plan([e2, w2], new BridgeBodySpec { Railing = "dlc_it_8" }, warnings).Count == 0, "Talbrücke bekam einen Körper");
}


static void BridgeBodySingle()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var warnings = new List<string>();
    // gerade Autobahnbrücke (3 Punkte auf einer Linie) → ein Stück, dlc_no_5 links mit Versatz 0
    var mw = MakeRoad("mw", new[] { new[] { 0.0, 7, 0 }, new[] { 80.0, 7, 0 }, new[] { 100.0, 7, 0 }, new[] { 120.0, 7, 0 }, new[] { 200.0, 7, 0 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 3, "motorway", oneway: true, bridge: true), MakeRun(3, 4, "motorway", oneway: true));
    // Feldweg über die Autobahn mit Kuppe (Mitte 1,2 m über der Sehne) → mehrere Stücke, dlc_no_6
    var tr = MakeRoad("tr", new[] { new[] { 150.0, 0, -100 }, new[] { 150.0, 6, -30 }, new[] { 150.0, 8.4, 0 }, new[] { 150.0, 6, 30 }, new[] { 150.0, 0, 100 } },
        MakeRun(0, 1, "track", role: "visible"), MakeRun(1, 3, "track", role: "visible", bridge: true), MakeRun(3, 4, "track", role: "visible"));
    // Rampe auf einer Brücke → dlc_no_14 rechts
    var ramp = MakeRoad("ramp", new[] { new[] { 0.0, 7, 40 }, new[] { 20.0, 7, 40 }, new[] { 40.0, 7, 40 } },
        MakeRun(0, 1, "motorway_link", role: "link", oneway: true), MakeRun(1, 2, "motorway_link", role: "link", oneway: true, bridge: true));
    var singles = BridgeBodies.PlanSingle([mw, tr, ramp], cfg.Resolve, cfg.BodyFor, [], 200f, warnings);
    Check(singles.Count == 3, $"{singles.Count} Körper statt 3");
    var a = singles.Single(x => x.Road == mw);
    Check(a.Type.Railing == "dlc_no_5" && a.Type.Side == "left" && a.Type.Offset == 0 && a.Merged, "Autobahn: dlc_no_5 links, ein Stück");
    Check(mw.Points.Count == 4 && a.Run.To == a.Run.From + 1, "gerade Brücke nicht zusammengelegt");
    var b = singles.Single(x => x.Road == tr);
    Check(b.Type.Railing == "dlc_no_6" && !b.Merged && tr.Points.Count == 5, "Kuppe: dlc_no_6, nicht zusammengelegt (Lichtraum)");
    var c = singles.Single(x => x.Road == ramp);
    Check(c.Type.Railing == "dlc_no_14" && c.Type.Side == "right", "Rampe: dlc_no_14 rechts");
    // Rand bis unter die Brüstung: nur Landstraße/asphaltierter Feldweg, ein Gehweg bleibt
    ResolvedStyle Edge(string hw, string? walk = null)
    {
        var st = cfg.Resolve(new RunEntry { From = 0, To = 1, Highway = hw, Role = "visible", Bridge = true, Sidewalk = walk, Oneway = hw == "motorway" });
        return cfg.BodyFor(st)!.WithEdge(st);
    }
    Check(Edge("unclassified").Right is { LeftEdge: "ger_sh_as_15", RightEdge: "ger_sh_as_15" }, "Lücke zwischen Fahrbahn und Brüstung");
    Check(Edge("unclassified", "left").Right is { LeftEdge: "ger_sw_3m_a", RightEdge: "ger_sw_3m_a" }, "Gehweg auf der Brücke beidseitig");
    var walkSt = cfg.Resolve(new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "core", Bridge = true, Sidewalk = "both" });
    Check(cfg.BodyFor(walkSt)!.Railing == "143", "Gehweg: eigener Körper");
    // Fußweg: schmaler Körper, die Fläche der schmalen Straße ohne Verkehr und Markierung; neben einer Straßenbrücke kein Körper
    var foot = MakeRoad("foot", new[] { new[] { 0.0, 6, 0 }, new[] { 40.0, 6, 0 } }, MakeRun(0, 1, "footway", bridge: true));
    var footSt = cfg.Resolve(foot.Runs[0]);
    Check(cfg.BodyFor(footSt)!.OnBridge(footSt) is { RoadType: "ger4", AiVehicles: false, Right: { Variant: "no_lanes", LeftEdge: null } } && cfg.BodyFor(footSt) is { Railing: "dlc_balt_38", HalfWidth: < 3, Rail: not null }, "Fußwegbrücke: Fläche");
    Check(BridgeBodies.PlanSingle([foot], cfg.Resolve, cfg.BodyFor, [], 200, []).Count == 1, "Fußwegbrücke allein: Körper");
    var by = MakeRoad("by", new[] { new[] { 0.0, 6, 8 }, new[] { 40.0, 6, 8 } }, MakeRun(0, 1, "unclassified", bridge: true));
    Check(BridgeBodies.PlanSingle([foot, by], cfg.Resolve, cfg.BodyFor, [], 200, []).Single().Road == by, "Fußweg neben Straßenbrücke: ohne Körper");
    // kurz und ohne Straße darunter: Weg läuft durch, nur Geländer am Rand; mit Straße darunter oder länger: Körper
    foreach (var (len, below, light) in new[] { (15, 99f, true), (15, -5f, false), (15, -0.5f, true), (45, 99f, false) })
    {
        var way = MakeRoad("g", [[0, 0, 0], [0, 0, -20], [0, 0, -20 - len], [0, 0, -40 - len]], MakeRun(0, 1, "path", "visible"), MakeRun(1, 2, "path", "visible", bridge: true), MakeRun(2, 3, "path", "visible"));
        List<RoadEntry> all = [way]; if (below < 50) all.Add(MakeRoad("u", [[-40, below, -27], [40, below, -27]], MakeRun(0, 1, "residential", "visible")));
        List<(RoadEntry Road, RunEntry Run, BridgeOpen Open)> open = [];
        var body = BridgeBodies.PlanSingle(all, cfg.Resolve, cfg.BodyFor, [], 200, [], null, open);
        Check(open.Count == (light ? 1 : 0) && body.Count == (light ? 0 : 1), $"{len} m, darunter {below}: {open.Count} offen, {body.Count} Körper");
        if (!light) continue;
        var st = open[0].Open.Apply(cfg.Resolve(way.Runs[1]));
        Check(st.RoadType == cfg.Resolve(way.Runs[0]).RoadType && st.Railing == "blkw_1" && Math.Abs(st.Width / 2 + st.RailingOffset - 1.5f) < 1e-3 && st.Body is null && st.Deck is null, "Weg oder Geländer");
    }
    Check(Edge("track").Right is not { LeftEdge: not null } && Edge("motorway").Right!.LeftEdge == "ger_sh_15", "Rand nur für edge_types");
    // schmale Straße: eigenes Modell statt des 10-m-Körpers, Fahrbahn und Ränder bleiben
    var minim = cfg.Resolve(new RunEntry { From = 0, To = 1, Highway = "track", Role = "visible", Bridge = true }) with { RoadType = "ger4", Width = 4.5f };
    Check(cfg.BodyFor(minim) is { Railing: "dlc_balt_38", Side: "left", Offset: 0 } mb && mb.OnBridge(minim).RoadType == "ger4", "ger4: schmaler Körper");
    // breite Straße (über max_width) bekommt keinen Körper
    var wide = cfg.Resolve(new RunEntry { From = 0, To = 1, Highway = "primary", Role = "core", Lanes = 4 });
    Check(wide.RoadType == "ger29" && cfg.BodyFor(wide) is null, $"Körper für zu breite Straße ({wide.RoadType}, {wide.Width} m)");
}

static void NarrowBridgeDeck()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    static RunEntry Track(int from, int to, bool bridge = false) { var r = MakeRun(from, to, "track", "visible", bridge: bridge); r.Surface = "asphalt"; return r; }
    // Feldwegbrücke entlang z (Steigung 1 m auf 2·half) über zwei Richtungsfahrbahnen bei z = ±gap (Rechtsverkehr)
    (Road Main, Road Deck, List<Sign> Pillars) Make(double half, double? gap)
    {
        var roads = new List<RoadEntry> { MakeRoad("weg", new[] { new[] { 0.0, 9, -half - 90 }, new[] { 0.0, 9, -half }, new[] { 0.0, 10, half }, new[] { 0.0, 10, half + 90 } },
            Track(0, 1), Track(1, 2, bridge: true), Track(2, 3)) };
        if (gap is { } g)
        {
            roads.Add(MakeRoad("ost", new[] { new[] { -200.0, 0, g }, new[] { 200.0, 0, g } }, MakeRun(0, 1, "motorway", oneway: true)));
            roads.Add(MakeRoad("west", new[] { new[] { 200.0, 0, -g }, new[] { -200.0, 0, -g } }, MakeRun(0, 1, "motorway", oneway: true)));
        }
        var (map, _) = MapWriter.Build(new IntermediateFile
        {
            Format = IntermediateFile.ExpectedFormat, Version = 1, Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 }, Roads = roads,
        }, cfg);
        var all = map.MapItems.Values.OfType<Road>().ToList();
        bool Has(RoadSide s, string t) => s.Railings.Models.Any(m => m.Model.ToString() == t);
        var main = all.Where(r => Has(r.Left, "blkw_1") && Has(r.Right, "blkw_1")).ToList();
        var deck = all.Where(r => Has(r.Left, "dlc_balt_38") || Has(r.Right, "dlc_balt_38")).ToList();
        Check(main.Count == 1 && deck.Count == 1 && main[0] != deck[0], $"{main.Count} Fahrbahnen mit Geländer, {deck.Count} Körper statt je 1");
        return (main[0], deck[0], map.MapItems.Values.OfType<Sign>().Where(s => s.Model.ToString() is "dlc_no_262" or "dlc_no_90").OrderBy(s => s.Node.Position.Z).ToList());
    }
    var (m, d, p) = Make(33, 7.6);
    var spec = cfg.BridgeBodies!["ger4"];
    var down = new Vector3(0, -spec.Drop, 0);
    Check(spec.Drop > 0.4f && Vector3.Distance(d.Node.Position, m.Node.Position + down) < 1e-3f && Vector3.Distance(d.ForwardNode.Position, m.ForwardNode.Position + down) < 1e-3f,
        $"Körper liegt nicht unter der Fahrbahn: {d.Node.Position} zu {m.Node.Position}");
    Check(d.Node.Rotation == m.Node.Rotation && d.ForwardNode.Rotation == m.ForwardNode.Rotation && d.Length == m.Length, "Körper mit anderer Richtung oder Länge als die Fahrbahn");
    Check(!d.AiVehicles && !d.ShowInUiMap && !d.Secret && d.Node.BackwardItem is null && d.ForwardNode.ForwardItem is null, "Körperstück mit Verkehr, auf der Karte oder angeschlossen");
    Check(MathF.Abs(m.Left.Railings.Models.First(x => x.Model.ToString() == "blkw_1").Offset - spec.Rail!.Offset) < 0.01f, "Versatz des Geländers");
    // Stützen: außen neben den Fahrbahnen (rechter Modellrand 8 m + 1 m Platz + halbe Tiefe), im Mittelstreifen keine
    Check(p.Count == 2 && p.All(s => MathF.Abs(MathF.Abs(s.Node.Position.Z) - 17.45f) < 0.2f && MathF.Abs(s.Node.Position.X) < 0.05f),
        $"Stützen bei {string.Join(", ", p.Select(s => $"{s.Node.Position.Z:0.0}"))} statt ±17,3–17,6");
    Check(p.All(s => MathF.Abs(s.Node.Position.Y - (9.5f + s.Node.Position.Z / 66 + spec.Pillar!.Height)) < 0.06f), "Höhe der Stützen");
    Check(p.All(s => s.Model.ToString() == "dlc_no_262"), "kurze Stütze bei 9,8 m Höhe");
    // weit auseinander liegende Fahrbahnen: Feld über max_span, dritte Stütze im Mittelstreifen
    var (_, _, p3) = Make(40, 14);
    Check(p3.Count == 3 && MathF.Abs(p3[1].Node.Position.Z) < 0.3f, $"Mittelstreifen: Stützen bei {string.Join(", ", p3.Select(s => $"{s.Node.Position.Z:0.0}"))}");
    // Talbrücke ohne Straße darunter: Felder höchstens max_span
    var (_, _, pv) = Make(50, null);
    Check(pv.Count == 2 && MathF.Abs(pv[0].Node.Position.Z + 16.7f) < 0.3f, $"Talbrücke: Stützen bei {string.Join(", ", pv.Select(s => $"{s.Node.Position.Z:0.0}"))}");
}

static void LongBridgePillars()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    // dreispurige Autobahn nach Osten auf 20 m, Brücke der Länge len ab x = 0 aus Stücken von 40 m; darunter eine Straße quer und ein Feldweg längs
    float line = cfg.Resolve(new() { Highway = "motorway", Lanes = 3, Oneway = true }).Offset;      // ETS2-Linie rechts der OSM-Linie
    (List<Road> Body, List<Sign> Pillars) Make(int pieces, double? cross, double? along)
    {
        var pts = Enumerable.Range(-1, pieces + 3).Select(k => new[] { k < 0 ? -100.0 : k > pieces ? pieces * 40 + 100 : k * 40, 20, 0 }).ToArray();
        var run = (int a, int b, bool br) => { var x = MakeRun(a, b, "motorway", oneway: true, bridge: br); x.Lanes = 3; return x; };
        var roads = new List<RoadEntry> { MakeRoad("a", pts, run(0, 1, false), run(1, pieces + 1, true), run(pieces + 1, pieces + 2, false)) };
        if (cross is { } c) roads.Add(MakeRoad("q", [[c, 0, -150], [c, 0, 150]], MakeRun(0, 1, "secondary", "visible")));
        if (along is { } z) roads.Add(MakeRoad("w", [[40, 0, z], [pieces * 40 - 40, 0, z]], MakeRun(0, 1, "track", "visible")));
        var (map, _) = MapWriter.Build(new IntermediateFile
        {
            Format = IntermediateFile.ExpectedFormat, Version = 1, Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 }, Roads = roads,
        }, cfg);
        return (map.MapItems.Values.OfType<Road>().Where(r => r.Left.Railings.Models.Concat(r.Right.Railings.Models).Any(m => m.Model.ToString() == "dlc_no_4")).ToList(),
                map.MapItems.Values.OfType<Sign>().Where(s => s.Model.ToString() is "dlc_no_262" or "dlc_no_90").OrderBy(s => s.Node.Position.X).ToList());
    }
    string At(IEnumerable<Sign> p) => string.Join(" ", p.Select(s => $"({s.Node.Position.X:0.0},{s.Node.Position.Z:0.0})"));
    var (body, pillars) = Make(8, 100, null);
    Check(body.Sum(r => Vector3.Distance(r.Node.Position, r.ForwardNode.Position)) > 319, $"Körper nur auf {body.Sum(r => Vector3.Distance(r.Node.Position, r.ForwardNode.Position)):0} von 320 m");
    // zwei je Achse bei −5 und +4 m, hohes Modell, neben der Straße bei x = 100 je eine Achse, Felder höchstens tall_span
    var spec = cfg.BridgeBodies!["ger16"].Pillar!; var axes = pillars.GroupBy(s => MathF.Round(s.Node.Position.X)).ToList();
    Check(axes.Count >= 5 && axes.All(g => g.Select(s => MathF.Round(s.Node.Position.Z - line)).Order().SequenceEqual([-5f, 4f])), $"Stützen: {At(pillars)}");
    Check(pillars.All(s => s.Model.ToString() == spec.Tall && MathF.Abs(s.Node.Position.Y - 20 - spec.Height) < 0.01f), "Modell oder Höhe der Stützen");
    var x = axes.Select(g => g.Key).Prepend(0).Append(320).ToList();
    Check(x.Zip(x.Skip(1), (a, b) => b - a).Max() <= spec.TallSpan + 1 && !x.Any(v => v is > 95 and < 105) && x.Count(v => v is > 85 and < 115) == 2, $"Achsen bei {string.Join(" ", x)}");
    // Feldweg längs unter der rechten Reihe: dort nur die linke
    var (_, one) = Make(8, null, 4 + line);
    Check(one.Any(s => s.Node.Position.X is > 60 and < 260) && one.Where(s => s.Node.Position.X is > 60 and < 260).All(s => MathF.Round(s.Node.Position.Z - line) == -5), $"neben dem Weg: {At(one)}");
    // 40 m über der Straße: keine
    var (b1, none) = Make(1, 20, null);
    Check(b1.Count == 1 && none.Count == 0, $"kurze Brücke: {b1.Count} Körper, Stützen {At(none)}");
}

static void CarParkFollowsRoad()
{
    int n = 41; var grid = new TerrainGridEntry { Origin = [-100, -100], Cell = 10, Nx = n, Nz = n, Heights = Enumerable.Repeat(100f, n * n).ToArray() };
    // Straße längs der Seite z = 0, h m über dem Gelände
    List<(Vector2, float)> Edge(float h) => Enumerable.Range(0, 40).Select(i => (new Vector2(1 + 2 * i, -0.5f), 100 + h)).ToList();
    Vector2[] Lot(float depth) => [new(0, 0), new(80, 0), new(80, depth), new(0, depth)];
    float Level(float depth, float h) => CarParks.HeightOf(Lot(depth), grid, [], null, Edge(h))!.Value.At(new(40, depth / 2)) - 100;
    Check(Level(5, 1) is > 0.7f and <= 1, $"Streifen an der Straße auf {Level(5, 1):0.00} statt fast 1 m");
    Check(Level(100, 1) < 0.35f, $"großer Platz um {Level(100, 1):0.00} m gehoben");
    Check(Level(5, 0.3f) == 0 && Level(5, 3) == 0, "kleine Stufe oder Straße auf einem Damm ändert den Platz");
    // Fahrgasse längs darüber, die erst am letzten Viertel um 1,2 m abfällt: weniger als ein Drittel liegt daneben, der Platz neigt sich trotzdem mit
    var aisle = Enumerable.Range(0, 80).Select(i => (new Vector2(0.5f + i, 9), 100.2f - MathF.Max(0, i - 55) / 24f * 1.4f)).ToList();
    var tilted = CarParks.HeightOf(Lot(18), grid, [], null, aisle)!.Value;
    Check(3 * aisle.Count(e => MathF.Abs(e.Item2 - 100) > 0.4f) < aisle.Count && tilted.At(new(2, 9)) - tilted.At(new(78, 9)) > 0.5f, $"Gefälle {tilted.At(new(2, 9)) - tilted.At(new(78, 9)):0.00} m");
}

static void BridgeExtendedOverSkewedRoad()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var warnings = new List<string>();
    // 16 m Autobahnbrücke (x −8…8, y 7) über einen Feldweg (y 0), der unter 60° kreuzt
    RoadEntry Motorway(string id) => MakeRoad(id, new[] { new[] { -100.0, 7, 0 }, new[] { -8.0, 7, 0 }, new[] { 8.0, 7, 0 }, new[] { 100.0, 7, 0 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 2, "motorway", oneway: true, bridge: true), MakeRun(2, 3, "motorway", oneway: true));
    var mw = Motorway("mw");
    var c = MathF.Cos(MathF.PI / 3); var s = MathF.Sin(MathF.PI / 3);
    var tr = MakeRoad("tr", new[] { new[] { -50.0 * c, 0, -50.0 * s }, new[] { 50.0 * c, 0, 50.0 * s } }, MakeRun(0, 1, "track", role: "visible"));
    var singles = BridgeBodies.PlanSingle([mw, tr], cfg.Resolve, cfg.BodyFor, [], 200f, warnings);
    var a = singles.Single(x => x.Road == mw);
    // nötig je Seite: (2,25 + 3) / sin 60° + 1,6 (Widerlager) + 9,4 (Körperbreite ab Linie) · cot 60° ≈ 13,1 m
    float need = (2.25f + BridgeBodies.Clearance) / s + BridgeBodies.Wall + 9.4f * c / s;
    double x0 = mw.Points[a.Run.From][0], x1 = mw.Points[a.Run.To][0];
    Check(Math.Abs(x0 + need) < 0.1 && Math.Abs(x1 - need) < 0.1, $"Brücke {x0:0.0}…{x1:0.0} statt ±{need:0.0}");
    Check(a.Merged && mw.Points.Count == 4 && mw.Runs.Count == 3 && mw.Runs[0].To == a.Run.From && mw.Runs[2].From == a.Run.To,
        "verlängerte Brücke nicht als ein Stück oder Läufe nicht lückenlos");
    Check(warnings.Any(w => w.Contains("verlängert")), "keine Meldung zur Verlängerung");
    // rechtwinklig darunter mit genug Platz: bleibt 16 m
    var mw2 = Motorway("mw2");
    var tr2 = MakeRoad("tr2", new[] { new[] { 0.0, 0, -50 }, new[] { 0.0, 0, 50 } }, MakeRun(0, 1, "track", role: "visible"));
    var b = BridgeBodies.PlanSingle([mw2, tr2], cfg.Resolve, cfg.BodyFor, [], 200f, warnings).Single(x => x.Road == mw2);
    Check(mw2.Points[b.Run.From][0] == -8 && mw2.Points[b.Run.To][0] == 8, "rechtwinklig unterquerte Brücke verändert");
}

static void UnderpassSoleWiderWhenSkewed()
{
    // 60 m Brücke (y 8) längs x über eine Straße (y 0, Breite 8), die unter 45° kreuzt
    var st = new ResolvedStyle("ger1", 60, 60, RoadResolution.HighPoly, null, null, Width: 8);
    var up = MakeRoad("up", new[] { new[] { -150.0, 8, 0 }, new[] { -30.0, 8, 0 }, new[] { 30.0, 8, 0 }, new[] { 150.0, 8, 0 } },
        MakeRun(0, 1, "primary"), MakeRun(1, 2, "primary", bridge: true), MakeRun(2, 3, "primary"));
    var low = MakeRoad("low", new[] { new[] { -100.0, 0, -100 }, new[] { 100.0, 0, 100 } }, MakeRun(0, 1, "primary"));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [low] = [st], [up] = [st, st, st] };
    var u = Underpasses.Build([low, up], styles, []);
    Check(u.Count == 1, $"{u.Count} Unterführungen statt 1");
    float floor = -Underpasses.FloorDrop;
    // Brückenkante 4 m + 2 m neben der Linie: Straßenmitte dort 6 m längs versetzt (cot 45° = 1),
    // ihr Rand 4 / sin 45° = 5,7 m weiter – bis 11,7 m (+ 1,5 m Bankett) längs bleibt die Sohle flach
    Check(MathF.Abs(u.Cap(11, 4, 8) - floor) < 0.01f, $"Sohle an der Brückenkante bei s+11: {u.Cap(11, 4, 8):0.00} statt {floor:0.00}");
    Check(MathF.Abs(u.Cap(-11, -4, 8) - floor) < 0.01f, "Sohle an der anderen Kante");
    Check(u.Cap(25, 0, 8) > floor + 1, $"vor dem Brückenende keine Böschung: {u.Cap(25, 0, 8):0.00}");
}

static void InterchangeShiftAwayFromStructure()
{
    // Einfahrt: Zusammenführung 40 m lang, Spurende 63 m; Brücke 29,5…49,5 m hinter dem Knoten,
    // also unter dem Ende der Zusammenführung
    float d = Interchanges.ShiftFor([(29.5f, 49.5f)], [], 40f, 63f, 1000, 1000, 1000, out float ext);
    Check(MathF.Abs(d - (40 + Interchanges.ExtMargin - 29.5f + 0.5f)) < 0.01f, $"Verschiebung {d:0.00}");
    Check(MathF.Abs(ext - (49.5f + d + Interchanges.ExtMargin - 40)) < 0.01f, $"Zusatzspur-Straße {ext:0.00}");
    // auf der anderen Seite des Knotens ein Bauwerk im Weg: keine Verschiebung (wie bisher)
    Check(Interchanges.ShiftFor([(29.5f, 49.5f)], [(10f, 20f)], 40f, 63f, 1000, 1000, 1000, out _) == 0, "trotz Bauwerk verschoben");
    // Bauwerk dicht am Knoten: mehr als MaxShift nötig – keine Verschiebung
    Check(Interchanges.ShiftFor([(5f, 25f)], [], 40f, 63f, 1000, 1000, 1000, out _) == 0, "zu weit verschoben");
    // Bauwerk nur unter dem äußeren Prefab: keine Verschiebung, nur Zusatzspur-Straße
    float d2 = Interchanges.ShiftFor([(60f, 80f)], [], 40f, 63f, 1000, 1000, 1000, out float ext2);
    Check(d2 == 0 && ext2 > 0, $"Verschiebung {d2:0.0}, Zusatzspur-Straße {ext2:0.0}");
    // Rampe zu kurz für die Verschiebung
    Check(Interchanges.ShiftFor([(29.5f, 49.5f)], [], 40f, 63f, 1000, 1000, 50, out _) == 0, "Rampe zu kurz, trotzdem verschoben");
}

static void ExtRoadAbsorbsStubs()
{
    // Hauptfahrbahn längs x mit Brücke 30…50 m; Zusatzspur-Straße 25…54 m: die 5 m davor und 4 m
    // dahinter werden Brücke (bis ExtMargin + 1,5 m), längere Endstücke nicht
    var main = MakeRoad("m", new[] { new[] { 0.0, 5, 0 }, new[] { 30.0, 5, 0 }, new[] { 50.0, 5, 0 }, new[] { 200.0, 5, 0 } },
        MakeRun(0, 1, "motorway", oneway: true), MakeRun(1, 2, "motorway", oneway: true, bridge: true), MakeRun(2, 3, "motorway", oneway: true));
    var plan = new Interchanges.Plan { Kind = "entry", OsmNode = 1, MainIn = main, MainOut = main, Ramp = main,
                                       Anchor = Vector3.Zero, Direction = Vector3.UnitX };
    var ext = Interchanges.ExtRoad(plan, main, true, 25, 54, [(30f, 50f)]);
    Check(ext.Runs.All(r => r.Bridge) && ext.Runs.All(r => r.Role == Interchanges.ExtRole),
        "Endstücke nicht zur Brücke: " + string.Join(" ", ext.Runs.Select(r => $"{r.From}-{r.To}{(r.Bridge ? "B" : "")}")));
    var ext2 = Interchanges.ExtRoad(plan, main, true, 20, 54, [(30f, 50f)]);
    Check(!ext2.Runs[0].Bridge && ext2.Runs.Any(r => r.Bridge), "10 m langes Endstück wurde Brücke");
}

static void MotorwayStartFromTwoLinks()
{
    // Zwei 2-spurige Anschlussäste treffen sich bei (0,0); in +x Richtung beginnt die
    // Autobahn mit 150 m 3 Spuren (Beschleunigungsstreifen), dann 2 Spuren.
    RunEntry R(int a, int b, string hw, int lanes) => new() { From = a, To = b, Highway = hw, Role = hw == "motorway" ? "core" : "link", Oneway = true, Lanes = lanes };
    var main = MakeRoad("m", [[0, 0, 0], [150, 0, 0], [600, 0, 0]], R(0, 1, "motorway", 3), R(1, 2, "motorway", 2));
    main.Start = new EndInfo { Kind = "node", OsmNode = 7 };
    var through = MakeRoad("t", [[-500, 0, 0], [0, 0, 0]], R(0, 1, "motorway_link", 2));
    through.End = new EndInfo { Kind = "node", OsmNode = 7 };
    // Zufahrt kommt von rechts (rechts von +x ist +z)
    var ramp = MakeRoad("r", [[-400, 0, 60], [-150, 0, 12], [0, 0, 0]], R(0, 2, "motorway_link", 1));
    ramp.End = new EndInfo { Kind = "node", OsmNode = 7 };
    var plans = Interchanges.Find([main, through, ramp], []);
    Check(plans.Count == 1 && plans[0].Kind == "entry" && plans[0].MainIn == through && plans[0].Ramp == ramp,
          $"keine Einfahrt erkannt ({plans.Count})");
    Check(main.Runs[0].Lanes == 2 && main.Runs[1].Lanes == 2, "Zusatzspur nicht auf 2 Spuren gesetzt");
    // ohne eindeutige Geradeaus-Richtung (beide Äste gleich schräg) keine Einfahrt
    var a = MakeRoad("a", [[-300, 0, 60], [0, 0, 0]], R(0, 1, "motorway_link", 2)); a.End = new EndInfo { Kind = "node", OsmNode = 8 };
    var b = MakeRoad("b", [[-300, 0, -60], [0, 0, 0]], R(0, 1, "motorway_link", 2)); b.End = new EndInfo { Kind = "node", OsmNode = 8 };
    var m2 = MakeRoad("m2", [[0, 0, 0], [600, 0, 0]], R(0, 1, "motorway", 2)); m2.Start = new EndInfo { Kind = "node", OsmNode = 8 };
    Check(Interchanges.Find([m2, a, b], []).Count == 0, "Gabel ohne Geradeaus-Ast als Einfahrt erkannt");
}

static void Hw3DoubleExitAndTwoLaneLinks()
{
    RunEntry R(int a, int b, string hw, int lanes) => new() { From = a, To = b, Highway = hw, Role = hw == "motorway" ? "core" : "link", Oneway = true, Lanes = lanes };
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    // 3 Spuren, 150 m vor dem Knoten 4 Spuren (Verzögerungsstreifen), Ausfahrt rechts (+z) zweispurig
    var mi = MakeRoad("mi", [[-600, 0, 0], [-150, 0, 0], [0, 0, 0]], R(0, 1, "motorway", 3), R(1, 2, "motorway", 4)); mi.End = N(1);
    var mo = MakeRoad("mo", [[0, 0, 0], [600, 0, 0]], R(0, 1, "motorway", 3)); mo.Start = N(1);
    var ra = MakeRoad("ra", [[0, 0, 0], [150, 0, 12], [400, 0, 60]], R(0, 2, "motorway_link", 2)); ra.Start = N(1); ra.End = N(2);
    // an der Rampe hängt am anderen Ende eine einspurige Rampe
    var r1 = MakeRoad("r1", [[400, 0, 60], [600, 0, 100]], R(0, 1, "motorway_link", 1)); r1.Start = N(2);
    var plans = Interchanges.Find([mi, mo, ra, r1], []);
    Check(plans.Count == 1 && plans[0].Kind == "exit" && plans[0].K == Interchanges.Hw3Double, "keine zweispurige Ausfahrt erkannt");
    Check(mi.Runs[1].Lanes == 3, "Verzögerungsstreifen nicht auf 3 Spuren gesetzt");
    // Rampe am zweispurigen Rampenknoten: zweispurig, auch wenn am anderen Ende eine einspurige hängt
    Check(Interchanges.NormalizeLinkLanes([mi, mo, ra, r1]) == 1 && ra.Runs[0].Role == Interchanges.TwoLaneLinkRole, "Rampe am zweispurigen Prefab-Knoten nicht zweispurig");
    // ohne Prefab: zweispurige Rampe neben einspuriger bleibt einspurig
    RunEntry R2(int a, int b, int lanes) => new() { From = a, To = b, Highway = "motorway_link", Role = "link", Oneway = true, Lanes = lanes };
    var x2 = MakeRoad("x2", [[0, 0, 500], [300, 0, 500]], R2(0, 1, 2)); x2.End = N(9);
    var x1 = MakeRoad("x1", [[300, 0, 500], [500, 0, 500]], R2(0, 1, 1)); x1.Start = N(9);
    Interchanges.Find([x2, x1], []);
    Check(Interchanges.NormalizeLinkLanes([x2, x1]) == 0 && x2.Runs[0].Role == "link", "Rampe trotz einspurigem Anschluss zweispurig");
}

static void Split22AtTwoTwoLaneLinks()
{
    RunEntry R(int a, int b, string hw, int lanes) => new() { From = a, To = b, Highway = hw, Role = hw == "motorway" ? "core" : "link", Oneway = true, Lanes = lanes };
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    // Autobahnende: 2 Spuren (vor dem Knoten 3), dann zwei zweispurige Äste, einer geradeaus, einer rechts
    var mi = MakeRoad("mi", [[-600, 0, 0], [-150, 0, 0], [0, 0, 0]], R(0, 1, "motorway", 2), R(1, 2, "motorway", 3)); mi.End = N(1);
    var st = MakeRoad("st", [[0, 0, 0], [500, 0, 0]], R(0, 1, "motorway_link", 2)); st.Start = N(1);
    var ra = MakeRoad("ra", [[0, 0, 0], [100, 0, 25], [400, 0, 120]], R(0, 2, "motorway_link", 2)); ra.Start = N(1);
    var plans = Interchanges.Find([mi, st, ra], []);
    Check(plans.Count == 1 && plans[0].K == Interchanges.Split22 && plans[0].MainOut == st && plans[0].Ramp == ra,
          $"keine Gabelung 2+2 erkannt ({plans.Count}, {(plans.Count > 0 ? plans[0].K.Name : "-")})");
    Check(mi.Runs[1].Lanes == 2, "Zusatzspur vor der Gabelung nicht auf 2 Spuren gesetzt");
}

static void Lane4MergeAndExit()
{
    RunEntry R(int a, int b, string hw, int lanes) => new() { From = a, To = b, Highway = hw, Role = hw == "motorway" ? "core" : "link", Oneway = true, Lanes = lanes };
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    // in +x: 3 Spuren bis x = 0, Einmündung von rechts (+z) zweispurig, 4 Spuren bis x = 700,
    // dort Ausfahrt nach rechts (einspurig), 3 Spuren weiter
    var a = MakeRoad("a", [[-600, 0, 0], [0, 0, 0]], R(0, 1, "motorway", 3)); a.End = N(1);
    var ramp = MakeRoad("r", [[-400, 0, 120], [-100, 0, 25], [0, 0, 0]], R(0, 2, "motorway_link", 2)); ramp.End = N(1);
    var m = MakeRoad("m", [[0, 0, 0], [100, 0, 0], [700, 0, 0]], R(0, 1, "motorway", 5), R(1, 2, "motorway", 4)); m.Start = N(1); m.End = N(2);
    var b = MakeRoad("b", [[700, 0, 0], [1300, 0, 0]], R(0, 1, "motorway", 3)); b.Start = N(2);
    var ex = MakeRoad("x", [[700, 0, 0], [800, 0, 25], [1000, 0, 120]], R(0, 2, "motorway_link", 1)); ex.Start = N(2);
    var plans = Interchanges.Find([a, ramp, m, b, ex], []);
    Check(plans.Count == 2 && plans.Any(p => p.K == Interchanges.Hw3Merge2 && p.Kind == "entry" && p.Ramp == ramp)
          && plans.Any(p => p.K == Interchanges.Hw3Exit && p.Kind == "exit" && p.Ramp == ex), $"Paar nicht erkannt ({plans.Count})");
    Check(m.Runs.All(x => x.Role == "ext3" && x.Lanes == 4), "vierspurige Strecke nicht als ext3/4 Spuren");
    // ohne Ausfahrt am Ende: keine Einmündung
    var m2 = MakeRoad("m2", [[0, 0, 0], [700, 0, 0]], R(0, 1, "motorway", 4)); m2.Start = N(1);
    var a2 = MakeRoad("a2", [[-600, 0, 0], [0, 0, 0]], R(0, 1, "motorway", 3)); a2.End = N(1);
    var r2 = MakeRoad("r2", [[-400, 0, 120], [-100, 0, 25], [0, 0, 0]], R(0, 2, "motorway_link", 2)); r2.End = N(1);
    Check(Interchanges.Find([a2, r2, m2], []).Count == 0, "Einmündung ohne passende Ausfahrt gesetzt");
}

static void LinkJoinAndLaneDrop()
{
    RunEntry R(int a, int b, int lanes) => new() { From = a, To = b, Highway = "motorway_link", Role = "link", Oneway = true, Lanes = lanes };
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    var a = MakeRoad("a", [[-500, 0, 0], [0, 0, 0]], R(0, 1, 2)); a.End = N(1);
    var b = MakeRoad("b", [[-400, 0, 120], [-100, 0, 25], [0, 0, 0]], R(0, 2, 1)); b.End = N(1);
    var c = MakeRoad("c", [[0, 0, 0], [130, 0, 0], [400, 0, 0], [700, 0, 0]], R(0, 1, 3), R(1, 2, 2), R(2, 3, 1)); c.Start = N(1);
    var roads = new List<RoadEntry> { a, b, c };
    Check(Interchanges.PrepareLaneDrops(roads) == 1 && roads.Count == 4, "Rampe nicht am Spurende geteilt");
    var plans = Interchanges.Find(roads, []);
    Check(plans.Any(p => p.Kind == "drop" && p.MainIn == c) && plans.Any(p => p.Kind == "entry" && p.MainIn == a && p.Ramp == b && p.MainOut == c),
          $"Zusammenführung/Spurende nicht erkannt ({string.Join(",", plans.Select(p => p.Kind))})");
    Check(c.Runs.All(x => x.Lanes == 2) && roads[3].Runs.All(x => x.Lanes == 1), "Spurzahlen nach dem Teilen falsch");
}

// Einmündung: von Westen Straße mit Abbiegespur (2 Spuren zum Knoten, 1 weg), Nebenstraße links
// (Norden, z negativ), gegenüber Landstraße 1+1 nach Osten
static RunEntry TRun(int a, int b, int? fwd = null, int? bwd = null, bool oneway = false) =>
    new() { From = a, To = b, Highway = "primary", Role = "core", Oneway = oneway,
            Lanes = oneway ? 1 : fwd + bwd ?? 2, LanesForward = fwd, LanesBackward = bwd };

static EndInfo TNode(long id) => new() { Kind = "node", OsmNode = id };

static void TurnTHatchedArm()
{
    var t = MakeRoad("t", [[-400, 0, 0], [-200, 0, 0], [0, 0, 0]], TRun(0, 2, 2, 1)); t.End = TNode(1);
    var e = MakeRoad("e", [[0, 0, 0], [100, 0, 0], [200, 0, 0], [300, 0, 0]], TRun(0, 3)); e.Start = TNode(1);
    var s = MakeRoad("s", [[0, 0, 0], [0, 0, -150], [0, 0, -300]], TRun(0, 2)); s.Start = TNode(1);
    var roads = new List<RoadEntry> { t, e, s };
    Junctions.Reset();
    var plans = Junctions.Find(roads, (_, _) => "ger1", []);
    var tt = plans.SingleOrDefault(p => p.Def == Junctions.TTURN);
    var hp = plans.SingleOrDefault(p => p.Def == Junctions.HATCH11);
    Check(tt is not null && hp is not null, $"Einmündung/Übergang nicht geplant ({plans.Count} Pläne)");
    Check(roads.Count == 4 && tt!.Arms[1].Road == e && hp!.Arms[0].Road == e && hp.Arms[1].Road == roads[3],
          "Arm gegenüber der Abbiegespur nicht für den Übergang geteilt");
    double he = Interchanges.ArcLengthOf(e);
    Check(he > 50 && he < 80, $"Stück mit Sperrfläche {he:0} m (Prefab-Arm + Bogen + halber Übergang erwartet)");
    Check(e.Runs.All(x => x.Hatched && x.Role == "core"), "Sperrfläche fehlt oder Rolle geändert");
    Check(roads[3].Runs.All(x => !x.Hatched) && t.Runs.All(x => !x.Hatched) && s.Runs.All(x => !x.Hatched),
          "Sperrfläche außerhalb des Stücks vor dem Übergang");
}

static void SlipDroppedInHatchedStretch()
{
    // Rechtsabbieger vom gegenüberliegenden Arm (40 m vor der Einmündung) in die Nebenstraße
    List<RoadEntry> Roads(bool turnLane)
    {
        var t = MakeRoad("t", [[-400, 0, 0], [0, 0, 0]], turnLane ? TRun(0, 1, 2, 1) : TRun(0, 1)); t.End = TNode(1);
        var e1 = MakeRoad("e1", [[0, 0, 0], [40, 0, 0]], TRun(0, 1)); e1.Start = TNode(1); e1.End = TNode(2);
        var e2 = MakeRoad("e2", [[40, 0, 0], [400, 0, 0]], TRun(0, 1)); e2.Start = TNode(2);
        var s1 = MakeRoad("s1", [[0, 0, 0], [0, 0, -40]], TRun(0, 1)); s1.Start = TNode(1); s1.End = TNode(3);
        var s2 = MakeRoad("s2", [[0, 0, -40], [0, 0, -400]], TRun(0, 1)); s2.Start = TNode(3);
        var slip = MakeRoad("slip", [[40, 0, 0], [20, 0, -8], [8, 0, -20], [0, 0, -40]], TRun(0, 3, oneway: true));
        slip.Start = TNode(2); slip.End = TNode(3);
        return [t, e1, e2, s1, s2, slip];
    }
    var warnings = new List<string>();
    var with = Roads(true);
    Check(Junctions.PrepareSlips(with, warnings) == 1 && with.Count == 3 && with.All(r => r.Id != "slip"),
          $"Rechtsabbieger nicht weggelassen ({with.Count} Straßen)");
    Check(warnings.Any(w => w.Contains("Sperrfläche")), "Hinweis auf die Sperrfläche fehlt");
    var without = Roads(false);
    Check(Junctions.PrepareSlips(without, []) == 0 && without.Count == 6, "ohne Abbiegespur wird der Rechtsabbieger angeschlossen");
}

static void SettleKeepsFillBelowPrefab()
{
    // Prefab-Fahrbahn: Spurmitten bei z 12, x 0…28, Höhe 0 (= Fläche − Rand). Füllstück nach Osten bei
    // z 0, Südseite: die Reihe 11 m (unter dem Prefab) liegt tief, die Reihe 17 m (Hang daneben) 3 m hoch.
    // Die Fläche dazwischen lag über der Fahrbahn („Erde auf der Straße“).
    Terrain Fill()
    {
        var t = Terrain.Add(new Map(), Vector3.Zero, new Vector3(28, 0, 0), "dirt", 22, 22);
        var q = t.Right.Terrain.QuadData;
        q.Offsets.Clear();
        t.Left.Terrain.QuadData.Offsets.Clear();
        float[] zs = [0, 1, 2, 3, 5, 11, 17, 22];
        for (int j = 0; j < zs.Length; j++)
            for (int i = 0; i <= 2; i++)
                q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(14 * i, zs[j] >= 17 ? 3f : -0.5f, zs[j]) });
        return t;
    }
    // höchste Füllfläche (beide Dreiecksteilungen) im Bereich der Prefab-Fahrbahn
    float Worst(Terrain t)
    {
        var v = t.Right.Terrain.QuadData.Offsets.ToDictionary(o => (o.X, o.Y), o => t.Node.Position + o.Data);
        float worst = float.NegativeInfinity;
        for (float x = 0; x <= 28; x += 0.5f)
            for (float z = 9.5f; z <= 14.5f; z += 0.25f)
                foreach (var ((i, j), a) in v)
                {
                    if (!v.TryGetValue(((ushort)(i + 1), j), out var b) || !v.TryGetValue(((ushort)(i + 1), (ushort)(j + 1)), out var c) ||
                        !v.TryGetValue((i, (ushort)(j + 1)), out var d)) continue;
                    if (x < a.X || x > b.X || z < a.Z || z > d.Z) continue;
                    foreach (var (p, q, r) in new[] { (a, b, c), (a, c, d), (a, b, d), (b, c, d) })
                    {
                        float den = (q.Z - r.Z) * (p.X - r.X) + (r.X - q.X) * (p.Z - r.Z);
                        float w1 = ((q.Z - r.Z) * (x - r.X) + (r.X - q.X) * (z - r.Z)) / den;
                        float w2 = ((r.Z - p.Z) * (x - r.X) + (p.X - r.X) * (z - r.Z)) / den;
                        if (w1 < -1e-4f || w2 < -1e-4f || 1 - w1 - w2 < -1e-4f) continue;
                        worst = MathF.Max(worst, w1 * p.Y + w2 * q.Y + (1 - w1 - w2) * r.Y);
                    }
                }
        return worst;
    }
    var lanes = Enumerable.Range(0, 15).Select(k => new Vector3(2 * k, 0, 12)).ToList();
    var before = Fill();
    float w0 = Worst(before);
    Check(w0 > 1, $"Prüfaufbau: Füllfläche sollte über der Fahrbahn liegen ({w0:0.00})");
    var without = new CoverCap();
    without.Settle([before]);
    Check(MathF.Abs(Worst(before) - w0) < 1e-3f, "ohne Prefab-Fahrbahn sollte Settle nichts ändern");
    var t = Fill();
    var cc = new CoverCap();
    cc.AddPrefabLanes(lanes);
    cc.Settle([t]);
    float w = Worst(t);
    Check(w <= CoverCap.SettleTol + 0.01f, $"Füllgelände {w:0.00} m über der erlaubten Höhe der Prefab-Fahrbahn");
    // der Hang daneben bleibt Hang (nicht bis auf Fahrbahnhöhe gezogen), weiter weg unverändert
    var offs = t.Right.Terrain.QuadData.Offsets;
    float near = offs.Where(o => o.Y == 6).Min(o => o.Data.Y), far = offs.Where(o => o.Y == 7).Min(o => o.Data.Y);
    Check(near > 0.5f && far > 2.99f, $"Hang zu stark abgesenkt: 17 m daneben {near:0.00}, 22 m daneben {far:0.00}");
}

static void FuelInline()
{
    // Landstraße 600 m nach Osten, Tankstelle 30 m südlich, Zufahrt als Service-Weg aufs Gelände
    var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0], [300, 0, 0]], TRun(0, 2)); r.Start = TNode(1); r.End = TNode(2);
    var svc = MakeRoad("s", [[0, 0, 0], [0, 0, 30]], new RunEntry { From = 0, To = 1, Highway = "service", Role = "connector" });
    svc.Start = TNode(3); svc.End = TNode(4);
    // Service-Weg hängt mitten an der Straße: Straße dort teilen wie im Zwischenformat
    var r2 = MakeRoad("r2", [[0, 0, 0], [300, 0, 0]], TRun(0, 1)); r2.Start = TNode(3); r2.End = TNode(2);
    r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0]], TRun(0, 1)); r.Start = TNode(1); r.End = TNode(3);
    var roads = new List<RoadEntry> { r, r2, svc };
    Junctions.Reset();
    Junctions.Stations = [new AreaEntry { Kind = "fuel", OsmWay = 7, Points = [[-20, 20], [20, 20], [20, 45], [-20, 45], [-20, 20]] }];
    var w = new List<string>();
    int n = Junctions.PrepareFuel(roads, w);
    var plans = Junctions.Find(roads, (_, _) => "ger1", []);
    Check(n == 1 && plans.Count(p => p.Def == Junctions.GASR) == 1, $"kein Tankstellen-Prefab geplant ({n}, {string.Join(" | ", w)})");
    Check(!roads.Contains(svc) && roads.Count == 2, $"Geländeweg nicht ersetzt oder Straße nicht verbunden ({roads.Count} Straßen)");
    Junctions.Stations = [];
}

// Depot-.ppd zum Testen (wie grocery_warehouse_01_at): Umriss 60 × 80 m (x −30..30, z 0..80) als Kartenpolygon,
// Knoten 0 innen, Knoten 1 = Eingang am Rand z = 0 (Richtung ins Depot), CompanyPoint am Eingang
static TruckLib.Models.Ppd.PrefabDescriptor DepotPpd()
{
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
    Vector3[] c = [new(-30, 0, 0), new(30, 0, 0), new(30, 0, 80), new(-30, 0, 80)];
    for (int i = 0; i < 4; i++)
    {
        var mp = new TruckLib.Models.Ppd.MapPoint { Position = c[i], RoadSize = TruckLib.Models.Ppd.RoadSize.Polygon };
        mp.Neighbors.Add((i + 1) % 4); mp.Neighbors.Add((i + 3) % 4);
        ppd.MapPoints.Add(mp);
    }
    ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(-15, 0, 4), Rotation = Quaternion.Identity, Type = TruckLib.Models.Ppd.SpawnPointType.CompanyPoint });
    ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(10, 0, 60), Rotation = Quaternion.Identity, Type = TruckLib.Models.Ppd.SpawnPointType.Trailer });
    return ppd;
}

// nur das Lager steht zur Verfügung (die übrigen Depots „fehlen“)
static TruckLib.Models.Ppd.PrefabDescriptor DepotPpdOf(string path) =>
    path.Contains("grocery_warehouse") ? DepotPpd() : throw new FileNotFoundException(path);

static CompanyEntry DepotSite(double x0, double x1, double z0, double z1, (double X, double Z) building, params string[] names) => new()
{
    OsmWay = 77, Landuse = "commercial", ReachM = 10, Names = names.ToList(),
    Points = [[x0, z0], [x1, z0], [x1, z1], [x0, z1], [x0, z0]],
    Buildings = [new CompanyBuilding { Center = [building.X, building.Z], Area = 900, Building = "industrial" }],
};

static bool InPoly(Vector2 p, IReadOnlyList<Vector2> poly)
{
    bool c = false;
    for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
    return c;
}

static void DepotKinds()
{
    static CompanyEntry C(string landuse, string name, params (string K, string V)[] tags) =>
        new() { Landuse = landuse, Names = [name], Tags = tags.ToDictionary(t => t.K, t => t.V) };
    var krone = Junctions.KindOf(C("industrial", "Fahrzeugwerk Bernard Krone GmbH & Co. KG"));
    Check(krone.Kind == "krone" && krone.Brand == "krone_t", $"Krone: {krone}");
    Check(Junctions.KindOf(C("commercial", "Scania Vertrieb und Service")).Brand == "scania_dlr", "Scania nicht erkannt");
    Check(Junctions.KindOf(C("commercial", "Volvo Group Truck Center")).Brand == "volvo_dlr", "Volvo-Lkw nicht erkannt");
    Check(Junctions.KindOf(C("commercial", "Volvo Autohaus Meier")).Brand is null, "Pkw-Autohaus als Volvo-Lkw-Händler");
    Check(Junctions.KindOf(C("commercial", "Gasthof Krone")).Brand is null, "Gasthof als Krone-Werk");
    Check(Junctions.KindOf(C("commercial", "Posped Logistik")).Brand == "posped", "Posped nicht erkannt");
    Check(Junctions.KindOf(C("commercial", "Lidl", ("shop", "supermarket"))).Kind == "retail", "Supermarkt nicht als Handel");
    Check(Junctions.KindOf(C("commercial", "Lidl", ("shop", "supermarket"))).Flavor == "grocery", "Supermarkt nicht als Lebensmittelmarkt (EuroGoodies)");
    Check(Junctions.KindOf(C("commercial", "Müller Drogerie", ("shop", "chemist"))).Flavor == "", "Drogerie als Lebensmittelmarkt");
    Check(Junctions.KindOf(C("industrial", "Müller Bau GmbH")).Kind == "construction", "Baufirma nicht erkannt");
    Check(Junctions.KindOf(C("commercial", "OBI Baumarkt", ("shop", "doityourself"))).Kind == "retail", "Baumarkt als Baufirma");
    Check(Junctions.KindOf(C("industrial", "Basell Polyolefine GmbH")).Kind == "chemical", "Chemiewerk nicht erkannt");
    foreach (var n in new[] { "Trompetter Guss", "Gießerei Huber", "Stahlwerk Thüringen", "Eisenwerk Martinlamitz GmbH" }) Check(Junctions.KindOf(C("industrial", n)).Kind == "steel", $"{n}: keine Gießerei");
    Check(Junctions.KindOf(C("industrial", "Huber", ("industrial", "foundry"))).Kind == "steel" && Junctions.KindOf(C("industrial", "Stahlbau Meier")).Kind == "construction", "industrial=foundry, Stahlbau");
    CompanyEntry Shop(string source, string shop) { var c = C("retail", "Möbel Huber", ("shop", shop)); c.Named = [new() { Name = "Möbel Huber", Source = source, Tags = new() { ["shop"] = shop } }]; return c; }
    Check(Junctions.KindOf(Shop("building", "furniture")).Kind == "furniture" && Junctions.KindOf(Shop("poi", "furniture")).Kind == "retail" && Junctions.KindOf(Shop("building", "clothes")).Kind == "retail", "Möbelhaus");
    Check(Junctions.RealName(Shop("building", "furniture"), "furniture", "")?.Name == "Möbel Huber", "Name des Möbelhauses");
    var food = Junctions.KindOf(C("industrial", "Molkerei Weiß"));
    Check(food.Kind == "warehouse" && food.Flavor == "food", $"Molkerei: {food}");
    Check(Junctions.KindOf(C("commercial", "Spedition Huber")).Flavor == "logistics", "Spedition nicht als Logistik");
    Check(Junctions.KindOf(new CompanyEntry { Landuse = "retail" }).Kind == "retail", "landuse=retail nicht als Handel");
}

static void DepotWithTee()
{
    // Gemeindestraße 600 m W–O bei z 0, Gewerbefläche südlich (z 10..170), Halle bei (20, 90)
    var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
    r.Start = TNode(1); r.End = TNode(2);
    var roads = new List<RoadEntry> { r };
    Junctions.Reset();
    Junctions.Stations = [];
    Junctions.CompanySites = [DepotSite(-120, 120, 10, 170, (20, 90))];
    try
    {
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, DepotPpdOf, null, w);
        var plans = Junctions.Find(roads, (_, _) => "ger1", []);
        var dep = plans.SingleOrDefault(p => Junctions.IsDepot(p.Def));
        var tee = plans.SingleOrDefault(p => (p.Def == Junctions.TR1 || p.Def == Junctions.TENTER));
        Check(n == 1 && dep is not null && tee is not null, $"Depot/Einmündung nicht geplant ({string.Join(" | ", w)}; {plans.Count} Pläne)");
        var d = Junctions.DepotPlans.Single();
        Check(d.Def.Prefab.Unit == "at_0j005", $"Depot {d.Def.Prefab.Unit}");
        Check(d.Zone.All(v => v.X >= -120.5f && v.X <= 120.5f && v.Y >= 9.5f && v.Y <= 170.5f), "Depot ragt über die Fläche");
        Check(d.Zone.Min(v => v.Y) >= Junctions.DepotAccess - 0.5f, $"Depot {d.Zone.Min(v => v.Y):0.0} m hinter der Straße (Zufahrt {Junctions.DepotAccess} m)");
        var c = d.Zone.Aggregate(Vector2.Zero, (a, v) => a + v) / d.Zone.Length;
        Check(Vector2.Distance(c, new Vector2(20, 90)) < 40, $"Depotmitte ({c.X:0}, {c.Y:0}) weit von der Halle");
        Check(d.Access!.End?.OsmNode == d.Node && Junctions.AccessLengths.Any(a => Math.Abs(d.Access.Points[^1][2] - a) < 0.5), "Zufahrt endet nicht am Eingang");
        Check(dep!.Arms.Length == 1 && dep.Arms[0].Road == d.Access, "Depot-Plan ohne die Zufahrt als Arm");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotLeavesCarPark()
{
    // wie DepotWithTee, vor der Halle ein Parkplatz (x 0…40, z 30…90)
    Junctions.Stations = [];
    try
    {
        foreach (bool lot in new[] { false, true })
        {
            var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
            r.Start = TNode(1); r.End = TNode(2);
            Junctions.Reset();
            Junctions.CompanySites = [DepotSite(-120, 120, 10, 170, (20, 90))];
            Junctions.CarParkAreas = lot ? [new CarParkEntry { OsmWay = 5, Points = [[0, 30], [40, 30], [40, 90], [0, 90], [0, 30]] }] : [];
            var w = new List<string>();
            Check(Junctions.PrepareDepots([r], DepotPpdOf, null, w) == 1, string.Join(" | ", w));
            var zone = Junctions.DepotPlans.Single().Zone; int on = 0;
            for (int x = 1; x < 40; x += 2) for (int z = 31; z < 90; z += 2) if (InPoly(new(x, z), zone)) on++;
            Check(on / 600f <= Junctions.LotShare == lot, $"{(lot ? "mit" : "ohne")} Parkplatz: Depot auf {on / 6f:0} % davon");
        }
    }
    finally { Junctions.CompanySites = []; Junctions.CarParkAreas = []; Junctions.DepotPlans.Clear(); }
}

static void DepotLeavesFootway()
{
    // wie DepotWithTee, durch die Halle führt ein Radweg von Norden nach Süden über die Fläche hinaus
    Junctions.Stations = [];
    try
    {
        foreach (bool path in new[] { false, true })
        {
            var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
            r.Start = TNode(1); r.End = TNode(2);
            var foot = MakeRoad("f", [[20, 0, 25], [20, 0, 140], [20, 0, 260]], new RunEntry { From = 0, To = 2, Highway = "path", Role = "visible" });
            foot.Start = TNode(3); foot.End = TNode(4);
            List<RoadEntry> roads = path ? [r, foot] : [r];
            Junctions.Reset();
            Junctions.CompanySites = [DepotSite(-120, 120, 10, 170, (20, 90))];
            var w = new List<string>();
            Check(Junctions.PrepareDepots(roads, DepotPpdOf, null, w) == 1, string.Join(" | ", w));
            var zone = Junctions.DepotPlans.Single().Zone;
            bool on = Enumerable.Range(0, 60).Any(k => InPoly(new(20, 26 + 2 * k), zone));
            Check(on != path, $"{(path ? "mit" : "ohne")} Radweg: Depot {(on ? "" : "nicht ")}auf seiner Linie");
            Check(!path || Interchanges.ArcLengthOf(foot) > 234, $"Radweg nur noch {Interchanges.ArcLengthOf(foot):0} m");
        }
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotAtRoadEnd()
{
    // Zufahrt aus OSM (Service) endet nach 70 m auf der Fläche: Depot geradeaus an ihrem Ende, keine neue Einmündung
    var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    r.Start = TNode(1); r.End = TNode(3);
    var r2 = MakeRoad("r2", [[0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    r2.Start = TNode(3); r2.End = TNode(2);
    var svc = MakeRoad("s", [[0, 0, 0], [0, 0, 35], [0, 0, 70]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
    svc.Start = TNode(3); svc.End = TNode(4);
    var roads = new List<RoadEntry> { r, r2, svc };
    Junctions.Reset();
    Junctions.Stations = [];
    Junctions.CompanySites = [DepotSite(-70, 70, 10, 170, (0, 120))];
    try
    {
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, DepotPpdOf, null, w);
        var d = Junctions.DepotPlans.SingleOrDefault();
        Check(n == 1 && d is not null, $"kein Depot ({string.Join(" | ", w)})");
        Check(d!.Access == svc && svc.End?.OsmNode == d.Node, "Depot nicht am Ende der Zufahrt");
        Check(roads.Count == 3, $"neue Einmündung gebaut ({roads.Count} Straßen)");
        Check(d.Zone.Min(v => v.Y) >= 69.5f, $"Depot beginnt vor dem Ende der Zufahrt (z {d.Zone.Min(v => v.Y):0.0})");
        var plans = Junctions.Find(roads, (_, _) => "ger1", []);
        Check(plans.Count(p => Junctions.IsDepot(p.Def)) == 1, "kein Depot-Plan");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotGatedIndustrial()
{
    // Gemeindestraße W–O bei z 0 außerhalb des Firmenfläches (x −120…120, z 10…170), Halle im Westen bei (−60, 60);
    // eine Service-Straße führt bei x 60 hinein und endet bei z 120. Ohne die Regel käme das Depot mit Einmündung an
    // die Gemeindestraße vor die Halle, mit ihr nur an die Straße hinein (≥ GateDepth m auf der Fläche).
    List<RoadEntry> Roads()
    {
        var r1 = MakeRoad("r1", [[-300, 0, 0], [60, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
        r1.Start = TNode(1); r1.End = TNode(3);
        var r2 = MakeRoad("r2", [[60, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
        r2.Start = TNode(3); r2.End = TNode(2);
        var s = MakeRoad("s", [[60, 0, 0], [60, 0, 60], [60, 0, 120]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
        s.Start = TNode(3); s.End = TNode(4);
        return [r1, r2, s];
    }
    CompanyEntry Site(bool gated)
    {
        var c = DepotSite(-120, 120, 10, 170, (-60, 60));
        c.Landuse = "industrial"; c.Gated = gated;
        return c;
    }
    Junctions.Stations = [];
    try
    {
        foreach (var gated in new[] { false, true })
        {
            var roads = Roads();
            Junctions.Reset();
            Junctions.CompanySites = [Site(gated)];
            var w = new List<string>();
            int n = Junctions.PrepareDepots(roads, DepotPpdOf, null, w);
            var d = Junctions.DepotPlans.SingleOrDefault();
            Check(n == 1 && d is not null, $"{(gated ? "mit" : "ohne")} Regel: kein Depot ({string.Join(" | ", w)})");
            // Anschluss: Einmündung (erster Punkt der Zufahrt) bzw. Ende der Straße hinein
            var at = new Vector2((float)d!.Access!.Points[0][0], (float)d.Access.Points[0][2]);
            if (d.Access.Id == "s") at = new Vector2((float)d.Access.Points[^1][0], (float)d.Access.Points[^1][2]);
            if (gated)
            {
                // an der Straße hinein (Einmündung darauf oder umgelegt): sie beginnt weiter am OSM-Knoten bei x 60, an der
                // Gemeindestraße entsteht keine neue Einmündung
                bool onS = d.Access.Id == "s" ? Math.Abs(d.Access.Points[0][0] - 60) < 0.5 && Math.Abs(d.Access.Points[0][2]) < 0.5
                                              : at.Y >= 10 + Junctions.GateDepth - 0.01f && MathF.Abs(at.X - 60) < 0.5f;
                Check(onS && roads.Count(x => x.Id.StartsWith("r")) == 2,
                      $"Depot nicht an der Straße hinein (Zufahrt {d.Access.Id}, Straßen {string.Join(",", roads.Select(x => x.Id))})");
                Check(w.Any(x => x.Contains("Firmenfläche mit Straße hinein")), "Regel nicht gemeldet");
            }
            else
                Check(MathF.Abs(at.Y) < 0.5f && at.X < 0, $"Prüfaufbau: ohne die Regel sollte das Depot an der Gemeindestraße vor der Halle liegen ({at.X:0}/{at.Y:0})");
        }
        // Straße hinein zu kurz für ein Depot: lieber keins als eine erfundene Einfahrt
        var short1 = Roads();
        short1[2].Points = [[60, 0, 0], [60, 0, 14]]; short1[2].Runs[0].To = 1;
        Junctions.Reset();
        Junctions.CompanySites = [Site(true)];
        var w2 = new List<string>();
        Check(Junctions.PrepareDepots(short1, DepotPpdOf, null, w2) == 0 && w2.Any(x => x.Contains("keine Einfahrt von außen")),
              $"Depot trotz zu kurzer Straße hinein ({string.Join(" | ", w2)})");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotAcrossSiteWay()
{
    // Service-Straße S–N bei x 40 durch die Firmenfläche (x −30…60, z 10…170), 12 m daneben ein Hofweg als Einbahn: Westlich davon ist gerade
    // noch Platz für das Depot mit kurzer Zufahrt, sie führt über den Hofweg. Er endet davor. (Umlegen lässt sich die Straße nicht: An beiden
    // Einmündungen ist ein Arm nur 12 m lang.)
    RoadEntry R(string id, string hw, bool oneway, long a, long b, params double[][] p)
    {
        var r = MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = hw, Role = "connector", Oneway = oneway });
        r.Start = TNode(a); r.End = TNode(b);
        return r;
    }
    Junctions.Stations = [];
    try
    {
        List<RoadEntry> roads =
        [
            R("r1", "unclassified", false, 1, 2, [-300, 0, 0], [28, 0, 0]), R("r2", "unclassified", false, 2, 3, [28, 0, 0], [40, 0, 0]),
            R("r3", "unclassified", false, 3, 4, [40, 0, 0], [300, 0, 0]), R("n1", "unclassified", false, 5, 6, [28, 0, 200], [40, 0, 200]), R("n2", "unclassified", false, 6, 7, [40, 0, 200], [300, 0, 200]),
            R("s", "service", false, 3, 6, [40, 0, 0], [40, 0, 200]), R("p", "service", true, 2, 5, [.. Enumerable.Range(0, 11).Select(k => new double[] { 28, 0, 20 * k })]),
        ];
        Junctions.Reset();
        var c = DepotSite(-30, 60, 10, 170, (-10, 90)); c.Landuse = "industrial"; c.Gated = true;
        Junctions.CompanySites = [c];
        var w = new List<string>();
        Check(Junctions.PrepareDepots(roads, DepotPpdOf, null, w) == 1, string.Join(" | ", w));
        var a = Junctions.DepotPlans.Single().Access!; var ends = new[] { a.Points[0], a.Points[^1] };
        Check(ends.Any(q => Math.Abs(q[0] - 40) < 0.5) && roads.Any(x => x != a && x.Id.StartsWith('s') && x.Runs.All(q => !q.Oneway)), $"Zufahrt nicht an der Straße: {string.Join(" ", a.Points.Select(q => $"{q[0]:0}/{q[2]:0}"))}");
        // der Hofweg kommt der Zufahrt nicht näher als bis an ihren Rand
        float near = roads.Where(x => x.Runs.All(q => q.Oneway)).SelectMany(x => x.Points).Select(q => a.Points.Min(v => Vector2.Distance(new((float)q[0], (float)q[2]), new((float)v[0], (float)v[2])))).DefaultIfEmpty(99).Min();
        Check(near > 5, $"Hofweg {near:0.0} m neben der Zufahrt");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotTwoGates()
{
    // Fläche x −200…200, z 10…300; Gemeindestraße bei z 0 außen, zwei Service-Straßen hinein bei x −120 und x 120 (bis z 120).
    // Nur das Lager mit zwei Toren (Süd = Eingang, Nord = zweites Tor) steht zur Verfügung: beide Straßen enden an einem Tor.
    TruckLib.Models.Ppd.PrefabDescriptor Two()
    {
        var ppd = DepotPpd();
        ppd.Nodes[0].Position = new Vector3(-15, 0, 80); ppd.Nodes[0].Direction = -Vector3.UnitZ;
        return ppd;
    }
    TruckLib.Models.Ppd.PrefabDescriptor PpdOf(string path) =>
        path.Contains("generic_warehouse") ? Two() : throw new FileNotFoundException(path);
    RoadEntry R(string id, double[][] pts, string hw, long a, long b)
    {
        var r = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = "connector" });
        r.Start = TNode(a); r.End = TNode(b); return r;
    }
    var roads = new List<RoadEntry>
    {
        R("o1", [[-400, 0, 0], [-120, 0, 0]], "unclassified", 1, 2), R("o2", [[-120, 0, 0], [120, 0, 0]], "unclassified", 2, 3),
        R("o3", [[120, 0, 0], [400, 0, 0]], "unclassified", 3, 4),
        R("s1", [[-120, 0, 0], [-120, 0, 60], [-120, 0, 120]], "service", 2, 5), R("s2", [[120, 0, 0], [120, 0, 60], [120, 0, 120]], "service", 3, 6),
    };
    var site = DepotSite(-200, 200, 10, 300, (0, 150), "Lager");
    site.Gated = true;
    Junctions.Stations = [];
    try
    {
        Junctions.Reset();
        Junctions.CompanySites = [site];
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, PpdOf, null, w);
        var d = Junctions.DepotPlans.SingleOrDefault();
        Check(n == 1 && d is not null, $"kein Depot ({string.Join(" | ", w)})");
        Check(d!.Access2 is not null, $"zweites Tor nicht angeschlossen ({string.Join(" | ", w.Where(x => x.Contains("Depot")))})");
        foreach (var a in new[] { d.Access!, d.Access2! })
            Check(a.Id is "s1" or "s2" && Math.Abs(a.Points[0][2]) < 0.5 && Math.Abs(Math.Abs(a.Points[0][0]) - 120) < 0.5,
                  $"Tor-Zufahrt {a.Id} beginnt nicht an der Einmündung aus OSM ({a.Points[0][0]:0}/{a.Points[0][2]:0})");
        Check(d.Access!.Id != d.Access2!.Id, "beide Tore an derselben Straße");
        Check(roads.Count(x => x.Id.StartsWith("o")) == 3, "neue Einmündung an der Straße außen");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void DepotTrimsPath()
{
    // Feldweg quer über die Fläche (N–S bei x 0): das Depot darf darüber, der Weg endet davor bzw. dahinter
    var r = MakeRoad("r", [[-300, 0, 0], [0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
    r.Start = TNode(1); r.End = TNode(2);
    var track = MakeRoad("t", Enumerable.Range(0, 11).Select(i => new[] { 0.0, 0, 8 + i * 25.0 }).ToArray(),
        new RunEntry { From = 0, To = 10, Highway = "track", Role = "visible" });
    track.Start = new EndInfo { Kind = "cut" }; track.End = new EndInfo { Kind = "cut" };
    var roads = new List<RoadEntry> { r, track };
    Junctions.Reset();
    Junctions.Stations = [];
    Junctions.CompanySites = [DepotSite(-70, 70, 10, 170, (0, 70))];
    try
    {
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, DepotPpdOf, null, w);
        var d = Junctions.DepotPlans.SingleOrDefault();
        Check(n == 1 && d is not null, $"kein Depot ({string.Join(" | ", w)})");
        var zone = d!.Zone.ToList();
        var inside = roads.Where(x => x != d.Access).SelectMany(x => x.Points).Count(p => InPoly(new Vector2((float)p[0], (float)p[2]), zone));
        Check(inside == 0, $"{inside} Wegpunkte im Depot");
        Check(roads.Any(x => x.Runs.All(u => u.Highway == "track")), "Feldweg ganz entfernt (Reste ab 10 m bleiben)");
        Check(w.Any(x => x.Contains("gekürzt")), "Kürzung nicht gemeldet");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

// Garagen-.ppd zum Testen (wie garage_medium_01): Umriss 75 × 101 m (x −74.8..0, z −47.4..53.9),
// Knoten 0 innen, Knoten 1 = Einfahrt am Ostrand (0, 0) mit Richtung nach Westen (ins Gelände)
static TruckLib.Models.Ppd.PrefabDescriptor GaragePpd()
{
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-26.7f, 0, -22.7f), Direction = Vector3.UnitX });
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(0, 0, 0), Direction = -Vector3.UnitX });
    Vector3[] c = [new(-74.8f, 0, 53.9f), new(-74.8f, 0, -47.4f), new(0, 0, -47.4f), new(0, 0, 53.9f)];
    for (int i = 0; i < 4; i++)
    {
        var mp = new TruckLib.Models.Ppd.MapPoint { Position = c[i], RoadSize = TruckLib.Models.Ppd.RoadSize.Polygon };
        mp.Neighbors.Add((i + 1) % 4); mp.Neighbors.Add((i + 3) % 4);
        ppd.MapPoints.Add(mp);
    }
    foreach (var (t, pos) in new[] { (TruckLib.Models.Ppd.SpawnPointType.GaragePoint, new Vector3(-33.8f, 0, 0)),
                                     (TruckLib.Models.Ppd.SpawnPointType.BuyPoint, new Vector3(-14.4f, 0, 0)),
                                     (TruckLib.Models.Ppd.SpawnPointType.TrailerSpawn, new Vector3(-63.9f, 0, 48.9f)),
                                     (TruckLib.Models.Ppd.SpawnPointType.GasStation, new Vector3(-31.9f, 0, -30.9f)) })
        ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = pos, Rotation = Quaternion.Identity, Type = t });
    return ppd;
}

static void GarageAtTransportCompany()
{
    // Gemeindestraße W–O bei z 0, Dorf 200 m nördlich; zwei Speditionen südlich (company=transport), ein Acker östlich
    var r = MakeRoad("r", [[-700, 0, 0], [0, 0, 0], [700, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
    r.Start = TNode(1); r.End = TNode(2);
    var roads = new List<RoadEntry> { r };
    CompanyEntry Spedition(long id, double x0, double x1, double reach) => new()
    {
        OsmWay = id, Landuse = "commercial", ReachM = reach, Names = [$"Spedition {id}"],
        Tags = new() { ["company"] = "transport", ["office"] = "company" },
        Points = [[x0, 10], [x1, 10], [x1, 200], [x0, 200], [x0, 10]],
        Buildings = [new CompanyBuilding { Center = [(x0 + x1) / 2, 100], Area = 900, Building = "industrial" }],
    };
    Junctions.Reset();
    Junctions.Stations = [];
    Junctions.CompanySites = [Spedition(1, -350, -150, 10), Spedition(2, 100, 300, 20)];
    Junctions.GaragePlaces = [new PlaceEntry { Osm = 7, Name = "Spedidorf", Place = "village", Position = [0, -200] }];
    Junctions.GarageFields = [new LandcoverEntry { Osm = "w901", Kind = "farmland", Outer = [[400, 8], [690, 8], [690, 260], [400, 260], [400, 8]] }];
    Junctions.GarageBuildings = [];
    Junctions.GarageCities = new CitySpec();
    try
    {
        Check(Junctions.KindOf(Junctions.CompanySites[0]).Kind == "garage", "Spedition nicht als Garage erkannt");
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, p => p.Contains("garage_medium") ? GaragePpd() : DepotPpdOf(p), null, w);
        var gar = Junctions.DepotPlans.Where(d => d.IsGarage).ToList();
        Check(gar.Count == 1 && gar[0].Site.OsmWay == 1 && gar[0].PlaceName == "Spedidorf",
              $"Garagen: {string.Join(", ", gar.Select(g => $"w{g.Site.OsmWay} {g.PlaceName}"))} ({string.Join(" | ", w)})");
        var dep = Junctions.DepotPlans.SingleOrDefault(d => d.Site.OsmWay == 2);
        Check(dep is not null && !dep.IsGarage && dep.Def.Prefab.Unit == "at_0j005" && dep.Kind == "warehouse",
              "zweite Spedition derselben Stadt nicht als Lager");
        Check(!Junctions.DepotPlans.Any(d => d.Site.OsmWay == 901), "Ersatz-Garage auf dem Acker trotz Spedition");
    }
    finally { Junctions.CompanySites = []; Junctions.GaragePlaces = []; Junctions.GarageFields = []; Junctions.GarageCities = null; Junctions.DepotPlans.Clear(); }
}

static void DepotAtYardRoad()
{
    // Gemeindestraße W–O bei z 0, Fläche nur 70 m tief (z 10..80, x −100..100): das Lager (80 m tief) passt nicht
    // quer zur Straße. Hofstraße (service) von (0, 0) 75 m in die Fläche: Einmündung dort, Lager seitlich daneben.
    var r1 = MakeRoad("r1", [[-300, 0, 0], [0, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    var r2 = MakeRoad("r2", [[0, 0, 0], [300, 0, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    var svc = MakeRoad("s", [[0, 0, 0], [0, 0, 40], [0, 0, 75]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
    r1.Start = TNode(1); r1.End = TNode(3); r2.Start = TNode(3); r2.End = TNode(2); svc.Start = TNode(3);
    svc.End = new EndInfo { Kind = "cut" };
    var roads = new List<RoadEntry> { r1, r2, svc };
    Junctions.Reset();
    Junctions.Stations = [];
    var site = DepotSite(-100, 100, 10, 80, (60, 45));
    Junctions.CompanySites = [site];
    try
    {
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, DepotPpdOf, null, w);
        var d = Junctions.DepotPlans.SingleOrDefault();
        Check(n == 1 && d is not null && d.Tee, $"kein Depot an der Hofstraße ({string.Join(" | ", w)})");
        Check(d!.Zone.All(v => v.X >= -100.5f && v.X <= 100.5f && v.Y >= 9.5f && v.Y <= 80.5f), "Depot ragt über die Fläche");
        Check(d.Zone.Min(v => MathF.Abs(v.X)) >= Junctions.DepotAccess - 0.5f, "Depot nicht seitlich neben der Hofstraße");
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); }
}

static void GarageNearVillage()
{
    // Gemeindestraße 800 m W–O bei z 0, Dorf 300 m nördlich (z −300), Acker südlich der Straße (z 8..260)
    var r = MakeRoad("r", [[-400, 0, 0], [0, 0, 0], [400, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
    r.Start = TNode(1); r.End = TNode(2);
    var roads = new List<RoadEntry> { r };
    Junctions.Reset();
    Junctions.Stations = [];
    Junctions.CompanySites = [];
    Junctions.GaragePlaces = [new PlaceEntry { Osm = 5, Name = "Testdorf", Place = "village", Position = [50, -300] }];
    Junctions.GarageFields = [new LandcoverEntry { Osm = "w900", Kind = "farmland", Outer = [[-300, 8], [300, 8], [300, 260], [-300, 260], [-300, 8]] }];
    Junctions.GarageBuildings = [];
    Junctions.GarageCities = new CitySpec();   // Dorf 300 m neben der Straße: wird Stadt (near_road 400 m)
    try
    {
        var w = new List<string>();
        int n = Junctions.PrepareDepots(roads, p => p.Contains("garage_medium") ? GaragePpd() : throw new FileNotFoundException(p), null, w);
        var plans = Junctions.Find(roads, (_, _) => "ger1", []);
        var g = Junctions.DepotPlans.SingleOrDefault(d => d.IsGarage);
        Check(n == 1 && g is not null && plans.Count(p => Junctions.IsDepot(p.Def)) == 1, $"keine Garage geplant ({string.Join(" | ", w)})");
        Check(g!.PlaceName == "Testdorf" && g.Site.OsmWay == 900, $"Garage für {g.PlaceName} auf w{g.Site.OsmWay}");
        Check(g.Zone.All(v => v.X >= -300.5f && v.X <= 300.5f && v.Y >= 7.5f && v.Y <= 260.5f), "Garage ragt über den Acker");
        Check(g.Zone.Min(v => v.Y) >= Junctions.DepotAccess - 0.5f, $"Garage {g.Zone.Min(v => v.Y):0.0} m hinter der Straße");
        var c = g.Zone.Aggregate(Vector2.Zero, (a, v) => a + v) / g.Zone.Length;
        Check(MathF.Abs(c.X - 50) < 40, $"Garage bei x {c.X:0}, nicht beim Dorf (x 50)");

        // gesetzt: beide Garagen-Items (Garage, Kaufpunkt) bekommen die Stadt des Dorfs
        var map = new Map();
        var pf = Prefab.Add(map, new Vector3(c.X, 0, c.Y), "43001", GaragePpd());
        Check(pf.SlaveItems.OfType<Garage>().Count() == 2, $"TruckLib legt {pf.SlaveItems.OfType<Garage>().Count()} Garagen-Items an (erwartet Garage + Kaufpunkt)");
        g.Placed = pf;
        var cities = new Cities.Result();
        cities.Placed.Add(("o2_testdor", new Cities.City("Testdorf", "village", 300, new Vector2(50, -300), "osm")));
        int ng = Junctions.AssignGarages(map, cities, w);
        Check(ng == 1 && pf.SlaveItems.OfType<Garage>().All(x => x.CityName.ToString() == "o2_testdor"), "Garage ohne Stadt");
        Check(Junctions.AssignCompanies(map, cities, w) == 0, "Garage als Firmen-Depot behandelt");

        // Ort 600 m von der Straße: wird keine Stadt, also auch keine Garage
        Junctions.Reset();
        Junctions.GaragePlaces = [new PlaceEntry { Osm = 6, Name = "Fernweiler", Place = "village", Position = [50, -600] }];
        var r3 = MakeRoad("r3", [[-400, 0, 0], [0, 0, 0], [400, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" });
        r3.Start = TNode(21); r3.End = TNode(22);
        int n3 = Junctions.PrepareDepots([r3], p => p.Contains("garage_medium") ? GaragePpd() : throw new FileNotFoundException(p), null, w);
        Check(n3 == 0, "Garage für einen Ort, der keine Stadt wird (600 m von der Straße)");
        Junctions.GaragePlaces = [new PlaceEntry { Osm = 5, Name = "Testdorf", Place = "village", Position = [50, -300] }];

        // nur ein Gleis am Acker: keine Garage (Gleise sind keine Zufahrt – v339 setzte eine Einmündung ins Gleis)
        var rail = MakeRoad("g", [[-400, 0, 0], [400, 0, 0]], new RunEntry { From = 0, To = 1, Highway = MapWriter.RailClass, Role = "rail" });
        rail.Role = "rail"; rail.Start = TNode(11); rail.End = TNode(12);
        Junctions.Reset();
        int n2 = Junctions.PrepareDepots([rail], p => p.Contains("garage_medium") ? GaragePpd() : throw new FileNotFoundException(p), null, w);
        Check(n2 == 0 && Junctions.DepotPlans.Count == 0, "Garage mit Einmündung in ein Gleis");

        // nur ein Sichtstück (Rolle visible, GPS meidet es, oft ohne Anschluss): keine Garage – v341 hängte die Garage
        // Harsdorf und das EuroGoodies-Depot an solche Stücke, beide waren für Aufträge unerreichbar
        var vis = MakeRoad("v", [[-400, 0, 0], [0, 0, 0], [400, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "visible" });
        vis.Start = TNode(13); vis.End = TNode(14);
        Junctions.Reset();
        int n4 = Junctions.PrepareDepots([vis], p => p.Contains("garage_medium") ? GaragePpd() : throw new FileNotFoundException(p), null, w);
        Check(n4 == 0 && Junctions.DepotPlans.Count == 0, "Garage an einem Sichtstück (nicht im Navi-Netz)");
    }
    finally { Junctions.GaragePlaces = []; Junctions.GarageFields = []; Junctions.GarageCities = null; Junctions.DepotPlans.Clear(); }
}

static void GarageFarAndCompanyCity()
{
    Junctions.GarageBuildings = [];
    Junctions.GarageCities = new CitySpec();
    Junctions.Stations = [];
    var nav = new RunEntry { From = 0, To = 2, Highway = "unclassified", Role = "connector" };
    RoadEntry Road3(string id, double x, string role, string hw, long a, long b, bool oneway = false)
    {
        var r = MakeRoad(id, [[x - 400, 0, 0], [x, 0, 0], [x + 400, 0, 0]], new RunEntry { From = 0, To = 2, Highway = hw, Role = role, Oneway = oneway });
        r.Role = role; r.Start = TNode(a); r.End = TNode(b);
        return r;
    }
    LandcoverEntry Field(string id, double x0, double x1) =>
        new() { Osm = id, Kind = "farmland", Outer = [[x0, 8], [x1, 8], [x1, 260], [x0, 260], [x0, 8]] };
    Func<string, TruckLib.Models.Ppd.PrefabDescriptor> ppd = p => p.Contains("garage_medium") ? GaragePpd() : DepotPpdOf(p);
    try
    {
        // (1) Dorf nur an einem Sichtstück; befahrbare Straße mit Acker erst 3 km östlich (L1: Anschlussstelle):
        // bis 1500 m kein Platz, im zweiten Versuch (bis 5 km) die Garage dort
        Junctions.Reset();
        Junctions.CompanySites = [];
        Junctions.GaragePlaces = [new PlaceEntry { Osm = 8, Name = "Ferndorf", Place = "village", Position = [0, -300] }];
        Junctions.GarageFields = [Field("w910", -300, 300), Field("w911", 2700, 3300)];
        var w = new List<string>();
        int n = Junctions.PrepareDepots([Road3("v", 0, "visible", "unclassified", 31, 32), Road3("k", 3000, "connector", "unclassified", 33, 34)],
                                        ppd, null, w);
        var g = Junctions.DepotPlans.SingleOrDefault(d => d.IsGarage);
        Check(n == 1 && g is not null && g.Site.OsmWay == 911 && g.PlaceName == "Ferndorf", $"keine Garage an der Straße 3 km weiter ({string.Join(" | ", w)})");
        Check(w.Any(x => x.Contains("bis 1500 m vom Ort war nirgends Platz")), "zweiter Versuch nicht gemeldet");

        // (2) nur eine zweispurige Rampe ohne Einbahn am Acker: keine Einmündung (Autobahnrampe, v342 setzte dort die Garage)
        Junctions.Reset();
        w.Clear();
        int n2 = Junctions.PrepareDepots([Road3("v", 0, "visible", "unclassified", 31, 32), Road3("l", 3000, "link", "motorway_link", 35, 36)],
                                         ppd, null, w);
        Check(n2 == 0 && Junctions.DepotPlans.Count == 0, "Garage mit Einmündung in eine Autobahnrampe");

        // (3) zwei Dörfer je an einer Straße mit Acker, eine Firma nur beim kleineren: Garage nur dort (den ersten Auftrag
        // gibt es nur bei einer Firma in der Stadt des Firmensitzes)
        Junctions.Reset();
        w.Clear();
        Junctions.CompanySites = [DepotSite(5150, 5390, 10, 120, (5270, 60))];
        Junctions.GaragePlaces = [new PlaceEntry { Osm = 9, Name = "Adorf", Place = "village", Population = 900, Position = [0, -300] },
                                  new PlaceEntry { Osm = 10, Name = "Bdorf", Place = "village", Population = 100, Position = [5000, -300] }];
        Junctions.GarageFields = [Field("w920", -300, 300), Field("w921", 4610, 5140)];
        int n3 = Junctions.PrepareDepots([Road3("a", 0, "connector", "unclassified", 41, 42), Road3("b", 5000, "connector", "unclassified", 43, 44)],
                                         ppd, null, w);
        var gs = Junctions.DepotPlans.Where(d => d.IsGarage).ToList();
        Check(Junctions.DepotPlans.Any(d => !d.IsGarage), $"Firmen-Depot nicht gesetzt ({string.Join(" | ", w)})");
        Check(gs.Count == 1 && gs[0].PlaceName == "Bdorf", $"Garagen: {string.Join(", ", gs.Select(x => x.PlaceName))} ({string.Join(" | ", w)})");
        Check(w.Any(x => x.Contains("keine Garage bei Adorf")), "Ort ohne Firma nicht gemeldet");
    }
    finally { Junctions.CompanySites = []; Junctions.GaragePlaces = []; Junctions.GarageFields = []; Junctions.GarageCities = null; Junctions.DepotPlans.Clear(); }
}

static void RoutesBetweenCompanies()
{
    // zwei Firmen-Depots (verschiedene Städte), dazwischen zwei Straßenstücke; das zweite Einbahn Richtung B:
    // A → B gibt es, B → A nicht (gerichtet wie im Spiel, kein Wenden auf der Straße)
    var map = new Map();
    var pa = Prefab.Add(map, new Vector3(0, 0, 0), "at_0j005", DepotPpd());
    var pb = Prefab.Add(map, new Vector3(600, 0, 0), "at_0j005", DepotPpd());
    var a1 = pa.Nodes[1].Position; var b1 = pb.Nodes[1].Position;
    var mid = (a1 + b1) / 2 + new Vector3(0, 0, -100);
    var r1 = Road.Add(map, a1, mid, "ger1");
    var r2 = r1.Append(b1);
    pa.Attach(1, r1.Node);
    pb.Attach(1, r2.ForwardNode);
    var ca = pa.SlaveItems.OfType<Company>().Single(); var cb = pb.SlaveItems.OfType<Company>().Single();
    ca.CompanyName = new TruckLib.Token("stokes"); ca.CityName = new TruckLib.Token("o2_adorf");
    cb.CompanyName = new TruckLib.Token("eurogoodies"); cb.CityName = new TruckLib.Token("o2_bdorf");
    MapWriter.OneWayRoads.Clear();
    MapWriter.OneWayRoads.Add(r2);
    try
    {
        var msgs = Junctions.CheckReachable(map);
        var ab = Junctions.Routes.SingleOrDefault(r => r.From.StartsWith("stokes") && r.To.StartsWith("eurogoodies"));
        Check(ab is not null && ab.Meters > 600 && ab.Meters < 1000, $"Weg A → B fehlt oder Länge falsch ({ab?.Meters:0} m; {string.Join(" | ", msgs)})");
        Check(!Junctions.Routes.Any(r => r.From.StartsWith("eurogoodies")), "Weg B → A gegen die Einbahn");
        Check(msgs.Any(m => m.StartsWith("Warnung: kein Navi-Weg") && m.Contains("eurogoodies (o2_bdorf) → stokes (o2_adorf)")),
              $"fehlender Weg nicht gemeldet ({string.Join(" | ", msgs)})");
        // beide Richtungen befahrbar: keine Warnung
        MapWriter.OneWayRoads.Clear();
        msgs = Junctions.CheckReachable(map);
        Check(Junctions.Routes.Count == 2 && !msgs.Any(m => m.StartsWith("Warnung")), $"Wege ohne Einbahn: {string.Join(" | ", msgs)}");
    }
    finally { MapWriter.OneWayRoads.Clear(); }
}

static void KdopBounds()
{
    // Begrenzungskörper: Box um Knoten/Gelände, Diagonalen aus den Ecken der Box (wie der Editor), gedrehtes Modell
    // mit seiner Modellbox; überstehen Speichern und Laden
    var map = new Map();
    var road = Road.Add(map, new Vector3(100, 50, 200), new Vector3(140, 52, 200), "ger1");
    road.Right.Terrain.Size = 20;
    var model = Model.Add(map, new Vector3(500, 10, -300), "test_model", "default", "default");
    model.Node.Rotation = Quaternion.CreateFromYawPitchRoll(MathF.PI / 2, 0, 0);   // 90° um die Hochachse
    Kdop.Reset();
    Kdop.ModelBoxes[model] = (new Vector3(-10, 0, -2), new Vector3(10, 6, 2));      // 20 m lang in x, 4 m in z
    Check(Kdop.Available, "kein Zugriff auf die Begrenzungskörper");
    int n = Kdop.Apply(map);
    Check(n == map.MapItems.Count, $"{n} von {map.MapItems.Count} gesetzt");
    var k = Kdop.Get(road)!;
    Check(k.Minimums[0] <= 100 - Kdop.RoadHalfWidth - 20 && k.Maximums[0] >= 140 + Kdop.RoadHalfWidth + 20, "Straße: x-Spanne zu klein");
    Check(k.Minimums[1] <= 50 - 40 && k.Maximums[1] >= 52 + 30, "Straße: Höhen zu knapp");
    Check(MathF.Abs(k.Minimums[3] - (k.Minimums[0] + k.Minimums[2]) / 2) < 1e-3f && MathF.Abs(k.Maximums[4] - (k.Maximums[0] - k.Minimums[2]) / 2) < 1e-3f,
          "Diagonalen nicht aus der Box");
    var km = Kdop.Get(model)!;
    float wx = km.Maximums[0] - km.Minimums[0], wz = km.Maximums[2] - km.Minimums[2];
    Check(wx < 8 && wz > 20 && wz < 24, $"gedrehtes Modell: Box {wx:0.0} × {wz:0.0} m (erwartet ≈ 6 × 22)");
    Check(km.Minimums[1] <= 9 && km.Maximums[1] >= 16, "Modell: Höhe nicht enthalten");
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-kdop-" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir, "kdop", true);
        var re = Map.Open(Path.Combine(dir, "kdop.mbd"));
        var k2 = Kdop.Get(re.MapItems[road.Uid])!;
        Check(Enumerable.Range(0, 5).All(i => MathF.Abs(k2.Minimums[i] - k.Minimums[i]) < 1e-3f && MathF.Abs(k2.Maximums[i] - k.Maximums[i]) < 1e-3f),
              "Begrenzungskörper nach Speichern/Laden verändert");
    }
    finally { Kdop.Reset(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
}

static void SpawnPointsLoadFirst()
{
    // wie beim Stokes-Depot (at_0j005): ein Abladeplatz vor den Auflieger-Plätzen in der .ppd
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
    foreach (var (t, x) in new[] { (TruckLib.Models.Ppd.SpawnPointType.UnloadMedium, 1f), (TruckLib.Models.Ppd.SpawnPointType.LongTrailer, 2f),
                                   (TruckLib.Models.Ppd.SpawnPointType.Trailer, 3f), (TruckLib.Models.Ppd.SpawnPointType.UnloadEasy, 4f),
                                   (TruckLib.Models.Ppd.SpawnPointType.Trailer, 5f), (TruckLib.Models.Ppd.SpawnPointType.CompanyPoint, 6f),
                                   (TruckLib.Models.Ppd.SpawnPointType.UnloadHard, 7f) })
        ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(x * 5, 0, 20), Rotation = Quaternion.Identity, Type = t });
    var map = new Map();
    var pf = Prefab.Add(map, new Vector3(0, 0, 0), "at_0j005", ppd);
    var c = pf.SlaveItems.OfType<Company>().Single();
    var before = Enumerable.Range(0, c.SpawnPoints.Count).Select(i => (c.SpawnPoints[i].DepotType, c.SpawnPoints[i].Difficulty, c.SpawnPoints[i].Node.Position)).ToList();
    Check(before[0].DepotType == CompanyDepotType.Unload, "Ausgangslage: TruckLib übernimmt die Reihenfolge der .ppd nicht mehr");
    int n = Junctions.OrderSpawnPoints(map);
    var after = Enumerable.Range(0, c.SpawnPoints.Count).Select(i => (c.SpawnPoints[i].DepotType, c.SpawnPoints[i].Difficulty, c.SpawnPoints[i].Node.Position)).ToList();
    Check(n == 1, $"{n} Firmen umsortiert");
    Check(after.Take(3).All(a => a.DepotType == CompanyDepotType.Load) && after.Skip(3).All(a => a.DepotType == CompanyDepotType.Unload),
          string.Join(", ", after.Select(a => a.DepotType)));
    // je Art die Reihenfolge der .ppd, Knoten unverändert (Lage, Anzahl)
    Check(after.Where(a => a.DepotType == CompanyDepotType.Load).SequenceEqual(before.Where(a => a.DepotType == CompanyDepotType.Load))
          && after.Where(a => a.DepotType == CompanyDepotType.Unload).SequenceEqual(before.Where(a => a.DepotType == CompanyDepotType.Unload))
          && after.Where(a => a.DepotType == CompanyDepotType.Unload).Select(a => a.Difficulty)
                  .SequenceEqual([CompanyUnloadDifficulty.Medium, CompanyUnloadDifficulty.Easy, CompanyUnloadDifficulty.Hard]),
          string.Join(", ", after.Select(a => $"{a.DepotType}/{a.Difficulty}@{a.Position.X}")));
    Check(Junctions.OrderSpawnPoints(map) == 0, "zweiter Durchlauf sortiert erneut");
    // gespeichert und neu geladen: Reihenfolge bleibt
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets_spawnorder_" + Guid.NewGuid().ToString("N"));
    try
    {
        map.Save(dir, "so", true);
        var re = Map.Open(Path.Combine(dir, "so.mbd"));
        var c2 = re.MapItems.Values.OfType<Company>().Single();
        Check(Enumerable.Range(0, c2.SpawnPoints.Count).Select(i => c2.SpawnPoints[i].DepotType).SequenceEqual(after.Select(a => a.DepotType)),
              "Reihenfolge nach Speichern/Laden anders");
    }
    finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
}

static void YardOnPlot()
{
    // Gemeindestraße W–O bei z 0 (Höhe 100), Firmenfläche x −100…100, z 10…120 mit 2 % Steigung nach Süden. Depot-Prefab
    // im Osten (Zone x 40…100, z 10…60), Halle in der Mitte (x −30…−10, z 50…70): der Hof kommt daneben auf die
    // Fläche, die Zufahrt läuft zur Straße.
    var road = MakeRoad("r", [[-200, 100, 0], [200, 100, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    var other = MakeRoad("o", [[-200, 100, 300], [200, 100, 300]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    int nx = 121, nz = 121;
    var grid = new TerrainGridEntry { Origin = [-300, -300], Cell = 5, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
    for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++) grid.Heights[j * nx + i] = 100 + 0.02f * MathF.Max(0, -300 + j * 5);
    var input = new IntermediateFile
    {
        TerrainGrid = grid,
        Buildings = [new BuildingEntry { Osm = "w1", Center = [-20, 60], Length = 20, Width = 20, Angle = 0 }],
    };
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
    foreach (var (t, x) in new[] { (TruckLib.Models.Ppd.SpawnPointType.UnloadHard, 1f), (TruckLib.Models.Ppd.SpawnPointType.Trailer, 2f),
                                   (TruckLib.Models.Ppd.SpawnPointType.UnloadEasy, 3f), (TruckLib.Models.Ppd.SpawnPointType.Trailer, 4f),
                                   (TruckLib.Models.Ppd.SpawnPointType.UnloadMedium, 5f), (TruckLib.Models.Ppd.SpawnPointType.CompanyPoint, 6f) })
        ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(x * 3, 0, 20), Rotation = Quaternion.Identity, Type = t });
    var map = new Map();
    var pf = Prefab.Add(map, new Vector3(70, 100.5f, 15), "at_0j005", ppd);
    var company = pf.SlaveItems.OfType<Company>().Single();
    var zone = new[] { new Vector2(40, 10), new Vector2(100, 10), new Vector2(100, 60), new Vector2(40, 60) };
    var plot = new[] { new Vector2(-100, 10), new Vector2(100, 10), new Vector2(100, 120), new Vector2(-100, 120) };
    Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear();
    Junctions.DepotPlans.Add(new Junctions.DepotPlan
    {
        Site = DepotSite(-100, 100, 10, 120, (70, 35)), Def = Junctions.DepotCatalog.First(d => d.Kind != "garage"), Placed = pf, Zone = zone,
    });
    Junctions.DepotZones.Add([.. zone]);
    try
    {
        var w = new List<string>();
        int n = Yards.Plan(map, input, [road, other], null, w);
        Check(n == 1 && Yards.Placed.Count == 1, $"kein Hof: {string.Join(" | ", w)}");
        var y = Yards.Placed[0];
        var a = y.Area;
        Check(InPoly(a.C, plot) && a.Corners().Count(q => InPoly(q, plot)) >= 3, "Hof nicht auf der Fläche");
        var hall = new Yards.Box(new Vector2(-20, 60), Vector2.UnitX, 10, 10);
        Check(!a.Overlaps(hall, Yards.BuildingClear - 0.01f), "Hof auf der Halle");
        var depot = new Yards.Box(new Vector2(70, 35), Vector2.UnitX, 30, 25);
        Check(!a.Overlaps(depot, Yards.Clear - 0.01f) && !y.Access.Overlaps(depot, 0), "Hof oder Zufahrt im Depot");
        // Plätze: eine Reihe Back m vor der Hinterkante, je Spacing m, Abladen (leicht, mittel, schwer), dann Auflieger;
        // Knoten auf Hofhöhe, Richtung zur Vorderkante (Zufahrt)
        var spots = Enumerable.Range(0, company.SpawnPoints.Count).Select(i => company.SpawnPoints[i]).ToList();
        Check(spots.Count == 5, $"{spots.Count} Plätze");
        var byV = spots.OrderBy(s => a.Local(new Vector2(s.Node.Position.X, s.Node.Position.Z)).Y).ToList();
        for (int k = 0; k < byV.Count; k++)
        {
            var l = a.Local(new Vector2(byV[k].Node.Position.X, byV[k].Node.Position.Z));
            Check(MathF.Abs(l.X + a.HL - Yards.Back) < 0.01f, $"Platz {k} nicht in der Reihe ({l.X:0.00})");
            Check(MathF.Abs(l.Y - (k - (byV.Count - 1) / 2f) * Yards.Spacing) < 0.01f, $"Platz {k} quer bei {l.Y:0.00}");
            Check(MathF.Abs(byV[k].Node.Position.Y - (y.Level + Yards.SpotLift)) < 0.01f, $"Platz {k} auf {byV[k].Node.Position.Y:0.00} statt {y.Level + Yards.SpotLift:0.00}");
            var f = Vector3.Transform(-Vector3.UnitZ, byV[k].Node.Rotation);
            Check(Vector2.Distance(new Vector2(f.X, f.Z), a.U) < 0.01f, $"Platz {k} zeigt nach {f}");
        }
        Check(byV.Select(s => (s.DepotType, s.Difficulty)).SequenceEqual([
                  (CompanyDepotType.Unload, CompanyUnloadDifficulty.Easy), (CompanyDepotType.Unload, CompanyUnloadDifficulty.Medium),
                  (CompanyDepotType.Unload, CompanyUnloadDifficulty.Hard), (CompanyDepotType.Load, byV[3].Difficulty), (CompanyDepotType.Load, byV[4].Difficulty)]),
              string.Join(", ", byV.Select(s => $"{s.DepotType}/{s.Difficulty}")));
        // Zufahrt von der Vorderkante bis an den Fahrbahnrand (halbe Breite 4 m), Höhe höchstens MaxRampGrade
        Check(MathF.Abs(a.Local(y.F).X - a.HL) < 0.01f && MathF.Abs(y.R.Y - 4) < 0.05f, $"Zufahrt {y.F} → {y.R}");
        Check(y.AccessLength >= 2 && y.AccessLength <= Yards.AccessMax && MathF.Abs(y.Level - y.RoadY) <= Yards.MaxRampGrade * y.AccessLength + 1e-3f,
              $"Zufahrt {y.AccessLength:0.0} m, Höhen {y.Level:0.00}/{y.RoadY:0.00}");
        Check(Yards.AccessRoads.Contains(road) && !Yards.AccessRoads.Contains(other), "Zielstraße der Zufahrt");
        Check(Junctions.DepotZones.Count == 3 && input.Landcover.Count(l => l.Kind == "yard") == 2, "Hof und Zufahrt nicht als Depot-Zone/Bodenbedeckung");
        // Gelände: Hof eben, Zufahrt gleichmäßig zur Straße, fern unverändert
        grid.Post = Yards.Post(null);
        foreach (var q in a.Corners(-0.5f).Append(a.C))
            Check(MathF.Abs(grid.HeightAt(q.X, q.Y) - y.Level) < 1e-3f, $"Hof bei {q} auf {grid.HeightAt(q.X, q.Y):0.000}");
        var mid = (y.F + y.R) / 2;
        Check(MathF.Abs(grid.HeightAt(mid.X, mid.Y) - (y.Level + y.RoadY) / 2) < 0.02f, $"Zufahrt mittig auf {grid.HeightAt(mid.X, mid.Y):0.00}");
        Check(MathF.Abs(grid.HeightAt(-250, 250) - (100 + 0.02f * 250)) < 1e-3f, "Gelände fern vom Hof verändert");
        Check(Yards.FlatDistance(a.C.X, a.C.Y) == 0 && Yards.AreaDistance(mid.X, mid.Y) > 0 && Yards.FlatDistance(mid.X, mid.Y) == 0, "Abstand zur ebenen Fläche");
        // Strahl vom Fahrbahnrand unter der Hofmitte quer zur Straße: endet am Hof (+1 m), über die eigene Zufahrt nur für
        // die Zielstraße
        var o = new Vector2(a.C.X, 4);
        float Sampled(Yards.Box b, RoadEntry? owner)
        {
            for (float t = 0; t < 200; t += 0.01f)
            {
                var p = o + Vector2.UnitY * t;
                if (b.Contains(p, Yards.FlatMargin)) return t;
            }
            return 200;
        }
        float tArea = Sampled(a, road), tAcc = Sampled(y.Access, other);
        float rTarget = Yards.RayFree(o, Vector2.UnitY, 200, road), rOther = Yards.RayFree(o, Vector2.UnitY, 200, other);
        Check(MathF.Abs(rTarget - tArea) < 0.05f, $"Strahl der Zielstraße endet bei {rTarget:0.00} statt {tArea:0.00}");
        Check(MathF.Abs(rOther - MathF.Min(tArea, tAcc)) < 0.05f, $"Strahl einer anderen Straße endet bei {rOther:0.00} statt {MathF.Min(tArea, tAcc):0.00}");
        // Straßengelände der Straße (rechts = +z, 40 m breit): keine Ecke im Hof, am Hof auf Hofhöhe
        var map2 = new Map();
        var rd = Road.Add(map2, new Vector3(-100, 100, 0), new Vector3(100, 100, 0), "ger1", 40, 40);
        TerrainFill.Mode = 'D';
        TerrainFill.FlatNear = Yards.FlatDistance;
        var pa = rd.Node.Position; var pb = rd.ForwardNode.Position;
        TerrainFill.ShapeRoadSide(rd.Right.Terrain, grid, pa, pb, 40, +1, 4f, Vector2.UnitX, Vector2.UnitX, null, Vector3.UnitX, Vector3.UnitX,
                                  (q, d, m) => Yards.RayFree(q, d, m, road));
        var verts = rd.Right.Terrain.QuadData.Offsets.Select(v => pa + v.Data).ToList();
        Check(verts.Count > 0, "kein Straßengelände");
        Check(!verts.Any(v => a.Contains(new Vector2(v.X, v.Z), -0.05f)), "Straßengelände im Hof");
        // (über der Zufahrt folgt es deren Rampe)
        var atYard = verts.Where(v => Yards.AreaDistance(v.X, v.Z) < 0.3f && !y.Access.Contains(new Vector2(v.X, v.Z), Yards.FlatMargin)).ToList();
        Check(atYard.Count > 0, "Straßengelände reicht nicht bis an den Hof");
        var worst = atYard.MaxBy(v => MathF.Abs(v.Y - (y.Level - TerrainFill.RoadTerrainDrop)));
        Check(MathF.Abs(worst.Y - (y.Level - TerrainFill.RoadTerrainDrop)) < 0.05f,
              $"Straßengelände am Hof auf {atYard.Min(v => v.Y):0.00}…{atYard.Max(v => v.Y):0.00} statt {y.Level - TerrainFill.RoadTerrainDrop:0.00} " +
              $"(bei {worst.X:0.00}/{worst.Z:0.00}: {Yards.AreaDistance(worst.X, worst.Z):0.00} m vom Hof, Raster {grid.HeightAt(worst.X, worst.Z):0.00}; " +
              $"Hof {string.Join(" ", a.Corners().Select(q => $"({q.X:0.0},{q.Y:0.0})"))}, Zufahrt {y.F} → {y.R})");
    }
    finally
    {
        Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Placed.Clear(); Yards.AccessRoads.Clear();
        TerrainFill.FlatNear = null;
    }
}

static void YardGatedIndustrial()
{
    // Firmenfläche x −150…100, z 10…120 (eben, Höhe 100), Gemeindestraße W–O bei z 0 außen, Service-Straße hinein bei
    // x −40 (z 0…110), Halle (−30…−10, 50…70), Depot im Osten. Ohne die Regel führt die Zufahrt des Hofs zur Straße
    // außen, mit ihr nur zur Straße hinein – und liegt ganz auf der Fläche.
    var road = MakeRoad("r", [[-300, 100, 0], [200, 100, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
    var inner = MakeRoad("s", [[-40, 100, 0], [-40, 100, 55], [-40, 100, 110]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
    int nx = 121, nz = 121;
    var grid = new TerrainGridEntry { Origin = [-300, -300], Cell = 5, Nx = nx, Nz = nz, Heights = Enumerable.Repeat(100f, nx * nz).ToArray() };
    var plot = new List<Vector2> { new(-150, 10), new(100, 10), new(100, 120), new(-150, 120), new(-150, 10) };
    try
    {
        foreach (var gated in new[] { false, true })
        {
            var input = new IntermediateFile
            {
                TerrainGrid = grid,
                Buildings = [new BuildingEntry { Osm = "w1", Center = [-20, 60], Length = 20, Width = 20, Angle = 0 }],
            };
            var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
            ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
            ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
            foreach (var (t, x) in new[] { (TruckLib.Models.Ppd.SpawnPointType.UnloadEasy, 1f), (TruckLib.Models.Ppd.SpawnPointType.Trailer, 2f),
                                           (TruckLib.Models.Ppd.SpawnPointType.CompanyPoint, 3f) })
                ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(x * 3, 0, 20), Rotation = Quaternion.Identity, Type = t });
            var map = new Map();
            var pf = Prefab.Add(map, new Vector3(70, 100, 15), "at_0j005", ppd);
            var zone = new[] { new Vector2(40, 10), new Vector2(100, 10), new Vector2(100, 60), new Vector2(40, 60) };
            var site = DepotSite(-150, 100, 10, 120, (70, 35));
            site.Landuse = "industrial"; site.Gated = gated;
            Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear();
            Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = site, Def = Junctions.DepotCatalog.First(d => d.Kind != "garage"), Placed = pf, Zone = zone });
            Junctions.DepotZones.Add([.. zone]);
            var w = new List<string>();
            int n = Yards.Plan(map, input, [road, inner], null, w);
            Check(n == 1, $"{(gated ? "mit" : "ohne")} Regel: kein Hof ({string.Join(" | ", w)})");
            var y = Yards.Placed[0];
            if (gated)
            {
                Check(Yards.AccessRoads.Contains(inner) && !Yards.AccessRoads.Contains(road), $"Zufahrt zu {y.Road} statt zur Straße hinein");
                Check(y.Access.Corners().All(q => InPoly(q, plot)) && y.Area.Corners().All(q => InPoly(q, plot)), "Hof oder Zufahrt ragt aus der Firmenfläche");
                Check(w.Any(x => x.Contains("Straße auf der Firmenfläche")), "Regel nicht gemeldet");
            }
            else
                Check(Yards.AccessRoads.Contains(road), $"Prüfaufbau: ohne die Regel sollte die Zufahrt zur Straße außen führen ({y.Road})");
        }
    }
    finally { Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Placed.Clear(); Yards.AccessRoads.Clear(); }
}

static void CarParkBlocks()
{
    // Firmenfläche x −150…100, z 10…120 (eben, Höhe 100), Depot im Osten (40…100, 10…60), Gebäude (−30…−10, 50…70),
    // Service-Weg bei x −40 quer über den Parkplatz (x −140…30, z 20…110, Pflaster)
    var inner = MakeRoad("s", [[-40, 100, 0], [-40, 100, 55], [-40, 100, 110]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
    int nx = 121, nz = 121;
    var grid = new TerrainGridEntry { Origin = [-300, -300], Cell = 5, Nx = nx, Nz = nz, Heights = Enumerable.Repeat(100f, nx * nz).ToArray() };
    var lot = new List<Vector2> { new(-140, 20), new(30, 20), new(30, 110), new(-140, 110), new(-140, 20) };
    try
    {
        Check(CarParks.KindFor(null) == "carpark_asphalt" && CarParks.KindFor("paving_stones") == "carpark_paving"
              && CarParks.KindFor("gravel") == "carpark_gravel" && CarParks.KindFor("grass_paver") == "carpark_grasspaver", "surface → Untergrund");
        var input = new IntermediateFile
        {
            TerrainGrid = grid,
            Buildings = [new BuildingEntry { Osm = "w1", Center = [-20, 60], Length = 20, Width = 20, Angle = 0 }],
            CarParks = [new CarParkEntry { OsmWay = 5, Company = 1, Surface = "paving_stones", Points = [.. lot.Select(p => new double[] { p.X, p.Y })] }],
        };
        var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
        var map = new Map();
        var pf = Prefab.Add(map, new Vector3(70, 100, 15), "at_0j005", ppd);
        var zone = new[] { new Vector2(40, 10), new Vector2(100, 10), new Vector2(100, 60), new Vector2(40, 60) };
        var site = DepotSite(-150, 100, 10, 120, (70, 35));
        site.OsmWay = 1;
        Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
        Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = site, Def = Junctions.DepotCatalog.First(d => d.Kind != "garage"), Placed = pf, Zone = zone, Y = 100 });
        Junctions.DepotZones.Add([.. zone]);
        var w = new List<string>();
        int n = CarParks.Plan(map, input, [inner], null, w);
        Check(n >= 4, $"zu wenige Blöcke: {n} ({string.Join(" | ", w)})");
        Check(input.Landcover.Any(l => l.Kind == "carpark_paving"), "kein Untergrund (Pflaster) als Bodenbedeckung");
        Check(Yards.Flats.Count >= n && Yards.Flats.All(f => MathF.Abs(f.Level - 100) < 0.01f), "Blöcke nicht eben auf Geländehöhe");
        var models = map.MapItems.Values.OfType<Model>().Where(m => m.Name.ToString() == CarParks.Token).ToList();
        Check(models.Count == n, $"{models.Count} Modelle für {n} Blöcke");
        // geparkte Autos als Hookups (Pool traffic.parked.car.common, Front am Knoten) auf dem Parkplatz, 32 je Block
        var cars = map.MapItems.Values.OfType<Hookup>().Where(h => h.Name == CarParks.CarPool).ToList();
        Check(cars.Count >= 32 * n, $"{cars.Count} Hookups für {n} Blöcke ({string.Join(" | ", w)})");
        foreach (var h in cars)
        {
            var p = new Vector2(h.Node.Position.X, h.Node.Position.Z);
            Check(InPoly(p, lot), "Hookup nicht auf dem Parkplatz");
            Check(h.NodeAlignment == HookupNodeAlignment.Front && h.FixedSeed, "Hookup nicht an der Front / ohne festen Seed");
            var f = Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation);
            Check(InPoly(p - new Vector2(f.X, f.Z) * 4.5f, lot), "Auto ragt mit dem Heck aus dem Parkplatz");
        }
        Check(map.MapItems.Values.OfType<TrafficArea>().Any(t => t.Rule.ToString() == CarParks.ContextRule), "keine Kontext-Fläche über dem Parkplatz");
        // Randreihen: Markierung als Kurve, Plätze links der Fahrtrichtung = auf dem Parkplatz
        var lines = map.MapItems.Values.OfType<Curve>().Where(c => c.Subcurves[0].Model.ToString() == CarParks.LineCurve).ToList();
        Check(lines.Count > 0, $"keine Randreihen-Markierung ({string.Join(" | ", w)})");
        foreach (var c in lines)
        {
            var a = new Vector2(c.Node.Position.X, c.Node.Position.Z); var b = new Vector2(c.ForwardNode.Position.X, c.ForwardNode.Position.Z);
            float dl = Vector2.Distance(a, b);
            Check(Enumerable.Range(1, CarParks.RowStalls).Any(st => MathF.Abs(dl - CarParks.RowLen(st)) < 0.01f), "Länge der Randreihe passt nicht zu den Plätzen");
            var fd = Vector2.Normalize(b - a); var left = new Vector2(fd.Y, -fd.X);
            Check(InPoly((a + b) / 2 + left * 4f, lot), "Plätze der Randreihe nicht auf dem Parkplatz (Seite der Kurve)");
            Check(c.Subcurves[0].CenterPartVariation.ToString() == CarParks.LineCenter && c.Subcurves[0].FirstPart.ToString() == CarParks.LineStart, "Variante der Markierung");
        }
        var bld = new Yards.Box(new Vector2(-20, 60), Vector2.UnitX, 10, 10);
        foreach (var b in CarParks.Placed.Select(x => x.Box))
        {
            Check(b.Corners().All(q => InPoly(q, lot)), "Block ragt aus dem Parkplatz");
            Check(!b.Overlaps(bld, 0), "Block auf dem Gebäude");
            Check(!zone.Any(q => b.Contains(q)) && !b.Corners().Any(q => InPoly(q, [.. zone, zone[0]])), "Block im Depot");
            Check(!b.Hits(new Vector2(-40, 0), new Vector2(-40, 110), 4f), "Block auf dem Service-Weg");
        }
        // Blöcke überlappen sich nicht
        var all = CarParks.Placed.Select(x => x.Box).ToList();
        for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
                Check(!all[i].Overlaps(new Yards.Box(all[j].C, all[j].U, all[j].HL - 0.05f, all[j].HW - 0.05f), 0), "Blöcke überlappen");
    }
    finally { Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear(); }
}

static void StripCarPark()
{
    // Parkplatz ohne Firma, 90 × 16 m, 2 % Gefälle, Schotter; die Fahrgasse liegt in OSM neben der Mitte und hängt am Feldweg
    var ring = new Vector2[] { new(0, 0), new(90, 0), new(90, 16), new(0, 16) };
    var mid = CarParks.StripLane(ring);
    Check(mid is { Count: > 10 } && mid.All(q => MathF.Abs(q.Y - 8) < 0.05f), "Mittellinie des Streifens");
    Check(CarParks.StripLane([new(0, 0), new(90, 0), new(90, 40), new(0, 40)]) is null, "breiter Platz als Streifen gewertet");
    var entry = new RunEntry { From = 2, To = 4, Highway = "service", Service = "parking_entry", Role = "connector" };
    var r = MakeRoad("t", [[140, 100, 10], [110, 100, 10], [88, 100, 10], [20, 100, 10], [20, 100, -12]], new RunEntry { From = 0, To = 2, Highway = "track", Role = "visible" });
    r.Runs.Add(entry); r.Start = TNode(1); r.End = TNode(2);
    var roads = new List<RoadEntry> { r };
    // in OSM aus mehreren Wegen: ein Lauf, nichts abgetrennt; eine echte Brücke bleibt für sich
    foreach (bool bridge in new[] { false, true })
    {
        var parts = MakeRoad("p", [[0, 100, 0], [12, 100, 0], [30, 100, 0]], new RunEntry { From = 0, To = 1, Highway = "service", Service = "parking_entry", Role = "visible", Bridge = bridge, OsmWays = [1, 2] },
            new RunEntry { From = 1, To = 2, Highway = "service", Service = "parking_entry", Role = "visible", OsmWays = [3] });
        Check(CarParks.SplitEntries([parts]) == 0 && parts.Runs.Count == (bridge ? 2 : 1) && parts.Runs[^1].To == 2 && (bridge || parts.Runs[0].OsmWays.SequenceEqual([1L, 2, 3])), $"Einfahrt aus mehreren Wegen (Brücke {bridge})");
    }
    Check(CarParks.SplitEntries(roads) == 1 && roads.Count == 2 && roads[1].Points.Count == 3 && roads[1].End?.OsmNode == 2
          && roads[0].Role == "visible" && roads[0].End?.OsmNode != roads[1].Start?.OsmNode, "Einfahrt nicht vom Feldweg getrennt");
    int nx = 61, nz = 61;
    var grid = new TerrainGridEntry { Origin = [-100, -140], Cell = 5, Nx = nx, Nz = nz,
        Heights = Enumerable.Range(0, nx * nz).Select(i => 100f + 0.02f * (-100 + 5 * (i % nx))).ToArray() };
    var input = new IntermediateFile
    {
        TerrainGrid = grid,
        CarParks = [new CarParkEntry { OsmWay = 7, Surface = "gravel", Points = [.. ring.Append(ring[0]).Select(p => new double[] { p.X, p.Y })],
                                       Aisles = [[[88, 10], [20, 10], [20, -12]]] }],
    };
    try
    {
        Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
        var access = roads[1];
        var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [access] = Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(entry), 2).ToArray() };
        Check(CarParks.ShortenEntries(input, [access], styles) == 1 && access.LengthM < 25, $"Einfahrt nicht gekürzt ({access.LengthM:0} m)");
        var map = new Map(); var w = new List<string>();
        CarParks.Plan(map, input, [access], styles, w);
        var cars = map.MapItems.Values.OfType<Hookup>().Select(h => h.Node.Position).ToList();
        Check(cars.Count(p => p.Z < 8) >= 15 && cars.Count(p => p.Z > 8) >= 20, $"Reihen nicht an beiden Seiten ({string.Join(" | ", w)})");
        Check(cars.All(p => MathF.Abs(p.Y - (100 + 0.02f * p.X - TerrainFill.FillDrop)) < 0.1f), "Autos folgen dem Hang nicht");
        Check(!map.MapItems.Values.OfType<Curve>().Any(), "Stellplatzlinien auf Schotter");
        // Die Gasse zweigt am Rand des Platzes von einer Zufahrt ab und beginnt schon auf ihm: kein Stummel Straße, nur Asphalt
        var aisle = MakeRoad("a", [[30, 100, 4], [80, 100, 4]], new RunEntry { From = 0, To = 1, Highway = "service", Service = "parking_entry", Role = "visible" }); aisle.Start = new() { Kind = "trimmed" }; aisle.End = TNode(3);
        List<RoadEntry> only = [aisle];
        Check(CarParks.ShortenEntries(input, only, new() { [aisle] = [MappingConfig.Load(ShippedMapping()).Resolve(aisle.Runs[0])] }) == 1 && only.Count == 0, "Stummel auf dem Platz");
    }
    finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); CarParks.ShortenEntries(new IntermediateFile(), [], []); }
}

static void YardStoreProps()
{
    // Katalog: Container 20 Fuß (bis zwei übereinander), Paletten (bis vier nebeneinander), ein Objekt, das zu tief für den
    // Streifen ist (bleibt weg)
    var cat = new PropCatalog
    {
        Models = [
            new PropModel { Token = "shr_0j000", Variant = "cont_20", Looks = ["orange", "blue"], Set = "logistics", Weight = 2, Stack = 2, Min = [-1.22f, 0, -3.02f], Max = [1.22f, 2.61f, 3.05f] },
            new PropModel { Token = "shr_01006", Variant = "full", Looks = ["default"], Set = "logistics", Weight = 1, Row = 4, Min = [-0.6f, 0, -0.6f], Max = [0.6f, 1.86f, 0.6f] },
            new PropModel { Token = "big", Variant = "default", Looks = ["default"], Set = "logistics", Weight = 5, Min = [-2.5f, 0, -2.5f], Max = [2.5f, 3, 2.5f] },
            new PropModel { Token = "cabin", Variant = "default", Looks = ["default"], Set = "construction", Weight = 1, Min = [-1, 0, -3], Max = [1, 2.6f, 3] },
        ],
    };
    (int N, Yards.Yard? Y, Map Map, List<string> W) Run(float x0, float x1, float z1)
    {
        var road = MakeRoad("r", [[-200, 100, 0], [200, 100, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "connector" });
        int nx = 121, nz = 121;
        var grid = new TerrainGridEntry { Origin = [-300, -300], Cell = 5, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
        Array.Fill(grid.Heights, 100f);
        var input = new IntermediateFile { TerrainGrid = grid };
        var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 40), Direction = Vector3.UnitZ });
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(-15, 0, 0), Direction = Vector3.UnitZ });
        foreach (var (t, x) in new[] { (TruckLib.Models.Ppd.SpawnPointType.UnloadEasy, 1f), (TruckLib.Models.Ppd.SpawnPointType.Trailer, 2f),
                                       (TruckLib.Models.Ppd.SpawnPointType.UnloadMedium, 3f), (TruckLib.Models.Ppd.SpawnPointType.Trailer, 4f),
                                       (TruckLib.Models.Ppd.SpawnPointType.UnloadHard, 5f), (TruckLib.Models.Ppd.SpawnPointType.CompanyPoint, 6f) })
            ppd.SpawnPoints.Add(new TruckLib.Models.Ppd.SpawnPoint { Position = new Vector3(x * 3, 0, 20), Rotation = Quaternion.Identity, Type = t });
        var map = new Map();
        var pf = Prefab.Add(map, new Vector3(150, 100, 15), "at_0j005", ppd);
        var zone = new[] { new Vector2(120, 10), new Vector2(180, 10), new Vector2(180, 60), new Vector2(120, 60) };
        Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Kdop.ModelBoxes.Clear();
        Junctions.DepotPlans.Add(new Junctions.DepotPlan
        {
            Site = DepotSite(x0, x1, 10, z1, (0, 30)), Def = Junctions.DepotCatalog.First(d => d.Kind != "garage"), Placed = pf, Zone = zone,
        });
        Junctions.DepotZones.Add([.. zone]);
        var w = new List<string>();
        int n = Yards.Plan(map, input, [road], null, w);
        return (n, Yards.Placed.FirstOrDefault(), map, w);
    }
    Yards.Props = cat;
    try
    {
        // große Fläche: Hof mit Streifen (42 m lang), Plätze 8 m vor der Hinterkante, Objekte nur im Streifen
        var (n, y, map, w) = Run(-100, 100, 120);
        Check(n == 1 && y is not null && y.Store && MathF.Abs(y.BackDepth - (Yards.Back + Yards.StoreDepth)) < 1e-4f,
              $"Hof ohne Lagerstreifen: {string.Join(" | ", w)}");
        var a = y!.Area;
        Check(MathF.Abs(a.HL * 2 - (Yards.Back + Yards.StoreDepth + Yards.Front)) < 1e-3f, $"Hoflänge {a.HL * 2:0.0}");
        var company = y.Depot.Placed!.SlaveItems.OfType<Company>().Single();
        for (int i = 0; i < company.SpawnPoints.Count; i++)
        {
            var l = a.Local(new Vector2(company.SpawnPoints[i].Node.Position.X, company.SpawnPoints[i].Node.Position.Z));
            Check(MathF.Abs(l.X - (-a.HL + y.BackDepth)) < 0.01f, $"Platz {i} bei {l.X:0.00} statt {-a.HL + y.BackDepth:0.00}");
        }
        Check(y.Items.Count >= 3, $"nur {y.Items.Count} Objekte");
        Check(y.Items.All(it => it.Model.Token != "big" && it.Model.Set == "logistics"), "zu tiefes Objekt oder falscher Satz");
        float baseY = y.Level - TerrainFill.FillDrop;
        foreach (var it in y.Items)
        {
            foreach (var q in it.Footprint.Corners())
            {
                var l = a.Local(q);
                Check(l.X >= -a.HL - 1e-3f && l.X <= -a.HL + Yards.StoreDepth + 1e-3f && MathF.Abs(l.Y) <= a.HW - YardProps.SideGap + 1e-3f,
                      $"{it.Model.Token} außerhalb des Streifens ({l.X:0.00}, {l.Y:0.00})");
            }
            float bottom = it.Origin.Y + it.Model.Min[1];
            Check(MathF.Abs(bottom - baseY) < 1e-3f || it.Model.Stack > 1 && MathF.Abs(bottom - baseY - it.Model.SizeY) < 1e-3f,
                  $"{it.Model.Token} auf {bottom:0.00} (Boden {baseY:0.00})");
            // Mitte der Grundfläche = Mitte der Bounding-Box (Drehung und Versatz des Modells)
            var c = Vector3.Transform(new Vector3((it.Model.Min[0] + it.Model.Max[0]) / 2, 0, (it.Model.Min[2] + it.Model.Max[2]) / 2), it.Rotation) + it.Origin;
            Check(Vector2.Distance(new Vector2(c.X, c.Z), it.Footprint.C) < 1e-3f, $"{it.Model.Token}: Modellmitte neben der Grundfläche");
        }
        var spots = y.Items.Select(it => it.Footprint).Distinct().ToList();
        for (int i = 0; i < spots.Count; i++)
            for (int j = i + 1; j < spots.Count; j++)
                Check(!spots[i].Overlaps(spots[j], -0.01f), $"Objekte überlappen bei {spots[i].C} / {spots[j].C}");
        Check(y.Items.Any(it => it.Model.Token == "shr_01006") && y.Items.Any(it => it.Model.Token == "shr_0j000"), "nicht beide Objekte gesetzt");
        var models = map.MapItems.Values.OfType<TruckLib.ScsMap.Model>().ToList();
        Check(models.Count == y.Items.Count && models.All(Kdop.ModelBoxes.ContainsKey), $"{models.Count} Modelle in der Karte, {y.Items.Count} geplant");
        // gleiche Fläche, gleiche Objekte
        var again = YardProps.Layout(a, y.Level, "logistics", cat, (int)(y.Depot.Site.OsmWay % int.MaxValue));
        Check(again.Select(it => (it.Model.Token, it.Look, it.Origin)).SequenceEqual(y.Items.Select(it => (it.Model.Token, it.Look, it.Origin))), "Objekte nicht fest je Fläche");
        Check(YardProps.SetFor("construction") == "construction" && YardProps.SetFor("warehouse") == "logistics" && YardProps.SetFor("") == "logistics", "Satz je Art");

        // kleine Fläche (40 × 40 m): der Hof passt nur ohne Streifen
        (n, y, map, w) = Run(-20, 20, 50);
        Check(n == 1 && y is not null && !y.Store && y.Items.Count == 0 && y.BackDepth == Yards.Back, $"kleine Fläche: {string.Join(" | ", w)}");
        Check(w.Any(l => l.Contains("ohne Lagerstreifen (kein Platz)")), string.Join(" | ", w));
        Check(!map.MapItems.Values.OfType<TruckLib.ScsMap.Model>().Any(), "Objekte ohne Streifen");
    }
    finally { Yards.Props = null; Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Placed.Clear(); Yards.AccessRoads.Clear(); }
}

static void RealCompanyNames()
{
    // Auswahl: Fachmarktzentrum (Flächenname = Ort), Imbiss, Tankstelle, Drogerie, Supermarkt
    NamedFeature F(string src, string? name, string? brand = null, string? op = null, params (string K, string V)[] tags) =>
        new() { Source = src, Name = name, Brand = brand, Operator = op, Tags = tags.ToDictionary(t => t.K, t => t.V) };
    var mall = new CompanyEntry
    {
        OsmWay = 7, Named = [F("area", "Fachmarktzentrum Neudrossenfeld"),
            F("building", "McDonald's", "McDonald's", "Franchise-Nehmer Hubertus Elster, Hubertus Elster e.K. Systemgastronomie", ("amenity", "fast_food")),
            F("building", "Aral Autohof", "Aral", "Thomas Neugebauer", ("amenity", "fuel")),
            F("building", "Müller", "Müller", null, ("shop", "chemist")),
            F("building", "ALDI Süd", "ALDI Süd", null, ("shop", "supermarket"), ("building", "retail"))],
    };
    Check(Junctions.RealName(mall, "retail", "grocery")?.Name == "ALDI Süd", $"Supermarkt: {Junctions.RealName(mall, "retail", "grocery")}");
    Check(Junctions.RealName(mall, "retail", "")?.Name == "Müller", $"Handel: {Junctions.RealName(mall, "retail", "")}");
    Check(Junctions.RealName(mall, "warehouse", "") is null, $"Lager im Fachmarktzentrum: {Junctions.RealName(mall, "warehouse", "")}");
    var bau = new CompanyEntry { Named = [F("building", "Fa. Strabag AG"), F("building", "Fa. Züblin")] };
    Check(Junctions.RealName(bau, "construction", "")?.Name == "Strabag AG", $"Bau: {Junctions.RealName(bau, "construction", "")}");
    var lager = new CompanyEntry { Named = [F("area", "Gewerbegebiet Nord"), F("building", "Halle 3"), F("building", "Metallbau Schmitt"),
                                            F("poi", null, null, "Spedition Huber", ("office", "company"))] };
    Check(Junctions.RealName(lager, "warehouse", "")?.Name == "Spedition Huber", $"Lager: {Junctions.RealName(lager, "warehouse", "")}");
    lager.Named.RemoveAt(3);
    Check(Junctions.RealName(lager, "warehouse", "")?.Name == "Metallbau Schmitt", $"Lager ohne Spedition: {Junctions.RealName(lager, "warehouse", "")}");
    Check(Junctions.RealName(new CompanyEntry { Named = [F("building", "OBI", "OBI", null, ("shop", "doityourself"))] }, "retail", "")?.Name == "OBI", "kurzer Markenname");
    Check(Junctions.RealName(new CompanyEntry { Named = [F("area", "Gewerbegebiet Nord")] }, "warehouse", "") is null, "Ortsname als Firma");
    // mehrere Marken: der Händler heißt nach seinem Namen (ohne „Niederlassung …“), ohne Namen nach der ersten Marke
    string? Dealer(string? name) => Junctions.RealName(new CompanyEntry { Named = [F("building", name, "Volvo;Renault", null, ("shop", "truck_repair"))] }, "retail", "")?.Name;
    Check(Dealer("Popp Fahrzeugbau GmbH Zweigniederlassung Bayreuth") == "Popp Fahrzeugbau GmbH" && Dealer(null) == "Volvo", $"Händler: {Dealer("Popp Fahrzeugbau GmbH Zweigniederlassung Bayreuth")} / {Dealer(null)}");
    // zu lang: ohne Rechtsform; Handel ohne Laden: das benannte Handelsgebäude; Lager einer Handelskette ist kein Supermarkt
    string? Named(string name, string kind, string building) => Junctions.RealName(new CompanyEntry { Named = [F("building", name, null, null, ("building", building))] }, kind, "")?.Name;
    Check(Named("WEDLICH. Servicegruppe GmbH & Co. KG", "warehouse", "yes") == "WEDLICH. Servicegruppe" && Named("medi GmbH & Co. KG", "warehouse", "yes") == "medi GmbH & Co. KG", $"{Named("WEDLICH. Servicegruppe GmbH & Co. KG", "warehouse", "yes")}");
    Check(Named("BayWa", "retail", "retail") == "BayWa" && Named("Zeppelin Rental GmbH", "retail", "commercial") is null, "Handelsgebäude");
    static CompanyEntry Market(string name) => new() { Landuse = "industrial", Names = [name] };
    Check(Junctions.KindOf(Market("Transgourmet Rewe Logistikzentrum")).Kind == "warehouse" && Junctions.KindOf(Market("EDEKA Großhandel")).Kind == "warehouse" && Junctions.KindOf(Market("REWE")).Kind == "retail", "Lager einer Handelskette");
    // Token: o2_ + Name ohne Rechtsform (höchstens 12 Zeichen); vergeben → Ziffer
    var taken = new Dictionary<string, (string Name, string Source)>();
    Check(Junctions.Plain("Müller GmbH & Co. KG") == "mueller" && Junctions.Plain("Strabag AG") == "strabag", Junctions.Plain("Müller GmbH & Co. KG"));
    Check(Junctions.RealToken("ALDI Süd", "eurogoodies", taken) == "o2_aldi_sued", $"{Junctions.RealToken("ALDI Süd", "eurogoodies", taken)}");
    Check(Junctions.RealToken("Spedition Müller-Großmann GmbH", "stokes", taken) == "o2_spedition", $"{Junctions.RealToken("Spedition Müller-Großmann GmbH", "stokes", taken)}");
    taken["o2_strabag"] = ("Strabag AG", "stokes");
    Check(Junctions.RealToken("Strabag AG", "stokes", taken) == "o2_strabag", "gleiche Firma, anderes Token");
    Check(Junctions.RealToken("STRABAG", "sellplan", taken) == "o2_strabag2", $"{Junctions.RealToken("STRABAG", "sellplan", taken)}");
    Check(Junctions.RealToken("株式会社", "stokes", taken) is null, "Token ohne Buchstaben");

    // Firmen-Definitionen (entpackt): Fracht nur des Grundspiels, Anhänger-Look aus der .sui
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets_co_" + Guid.NewGuid().ToString("N"));
    void Put(string rel, string text) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
    Put("stokes.sui", "company_permanent: company.permanent.stokes\n{\n\tname: \"Stokes\"\n\tsort_name: \"stokes\"\n\ttrailer_look: stokes\n}\n");
    Put("stokes/in/cement.sii", "SiiNunit\n{\ncargo_def : .cement {\n cargo: \"cargo.cement\"\n}\n}\n");
    Put("stokes/in/cable_reel.dlc_heavy_cargo.sii", "SiiNunit\n{\ncargo_def : .cable_reel {\n cargo: \"cargo.cable_reel\"\n}\n}\n");
    Put("stokes/out/apples.sii", "SiiNunit\n{\ncargo_def : .apples {\n cargo: \"cargo.apples\"\n}\n}\n");
    var map = new Map();
    var ppd = DepotPpd();
    var gw = Junctions.DepotCatalog.First(d => d.Prefab.Unit == "at_0j005");
    var a = Prefab.Add(map, new Vector3(0, 0, 0), "at_0j005", ppd);
    var b = Prefab.Add(map, new Vector3(300, 0, 0), "at_0j005", ppd);
    var c = Prefab.Add(map, new Vector3(600, 0, 0), "at_0j005", ppd);
    var cities = new Cities.Result();
    cities.Placed.Add(("o2_nah", new Cities.City("Nah", "village", 500, new Vector2(100, 0), "osm")));
    cities.Placed.Add(("o2_fern", new Cities.City("Fern", "village", 500, new Vector2(5000, 0), "osm")));
    cities.Placed.Add(("o2_weit", new Cities.City("Weit", "village", 500, new Vector2(9000, 0), "osm")));
    var spedition = new CompanyEntry { OsmWay = 2, Landuse = "industrial", Named = [F("building", "Spedition Huber")] };
    Junctions.DepotPlans.Clear();
    Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = spedition, Def = gw, Placed = a, Zone = [new(0, 0), new(60, 0), new(60, 80)] });
    Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = new CompanyEntry { OsmWay = 3 }, Def = gw, Placed = b, Zone = [new(300, 0), new(360, 0), new(360, 80)] });
    Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = spedition, Def = gw, Placed = c, Zone = [new(600, 0), new(660, 0), new(660, 80)] });
    using var src = new CompanyDefSource(dir, null);
    Junctions.CompanySource = src;
    try
    {
        Check(src.Has("stokes") && !src.Has("posped"), "Firmen-Definitionen");
        var (cin, cout) = src.Cargo("stokes");
        Check(cin.Select(x => x.Cargo).SequenceEqual(["cement"]) && cout.Select(x => x.Cargo).SequenceEqual(["apples"]),
              $"Fracht {string.Join(",", cin)} / {string.Join(",", cout)} (DLC-Ladung darf nicht dabei sein)");
        Check(src.TrailerLook("stokes") == "stokes", $"Anhänger-Look {src.TrailerLook("stokes")}");
        var w = new List<string>();
        int n = Junctions.AssignCompanies(map, cities, w);
        string Co(Prefab p) => p.SlaveItems.OfType<Company>().Single().CompanyName.ToString();
        string City(Prefab p) => p.SlaveItems.OfType<Company>().Single().CityName.ToString();
        // Spedition: eigene Firma in der nahen Stadt; unbenannte Fläche: Stokes (ein Prefab je Stadt → nächste Stadt);
        // zweite Fläche derselben Spedition: dieselbe Firma in der dritten Stadt
        Check(n == 3, $"{n} Firmen: {string.Join(" | ", w)}");
        Check(Co(a) == "o2_spedition" && City(a) == "o2_nah", $"{Co(a)} in {City(a)}");
        Check(Co(b) == "stokes" && City(b) == "o2_fern", $"unbenannte Fläche: {Co(b)} in {City(b)}");
        Check(Co(c) == "o2_spedition" && City(c) == "o2_weit", $"zweite Fläche der Spedition: {Co(c)} in {City(c)}");
        Check(Junctions.RealCompanies.Count == 1 && Junctions.RealCompanies[0] == new Junctions.RealCompany("o2_spedition", "Spedition Huber", "spedition huber", "stokes"),
              string.Join(", ", Junctions.RealCompanies));
        Check(Junctions.CompanyDefs.Contains(("o2_spedition", "o2_nah", "at_0j005")) && Junctions.CompanyDefs.Contains(("o2_spedition", "o2_weit", "at_0j005")),
              string.Join(", ", Junctions.CompanyDefs));
        Check(a.Variant.ToString() == gw.Companies.First(x => x.Token == "stokes").Variant, $"Variante {a.Variant}: Schilder der SCS-Firma");
        var perm = Junctions.CompanyPermanentFile(Junctions.RealCompanies, src, "osm_test");
        Check(perm.Contains("company_permanent : company.permanent.o2_spedition") && perm.Contains("name: \"Spedition Huber\"")
              && perm.Contains("sort_name: \"spedition huber\"") && perm.Contains("trailer_look: stokes")
              && perm.Split('\n').Take(3).Any(l => l.Contains("(Karte osm_test, erzeugt von osm2ets)")), perm);
        var cargo = Junctions.CargoDefFile("cement", "cement", "o2_spedition", "stokes", "osm_test");
        Check(cargo.Contains("cargo_def : .cement {") && cargo.Contains("cargo: \"cargo.cement\"")
              && cargo.Split('\n').Take(3).Any(l => l.Contains("(Karte osm_test, erzeugt von osm2ets)")), cargo);
        // ohne Firmen-Definitionen: SCS-Namen
        Junctions.CompanySource = null;
        Junctions.AssignCompanies(map, cities, w);
        Check(Co(a) == "stokes" && Junctions.RealCompanies.Count == 0, $"ohne Firmen-Definitionen: {Co(a)}");
    }
    finally { Junctions.DepotPlans.Clear(); Junctions.CompanySource = null; Junctions.RealCompanies.Clear(); Directory.Delete(dir, true); }
}

static void DepotCompaniesPerCity()
{
    // zwei gleiche Lager nahe derselben Stadt: das zweite gehört zur nächsten Stadt (ein Prefab je Stadt)
    var map = new Map();
    var ppd = DepotPpd();
    var gw = Junctions.DepotCatalog.First(d => d.Prefab.Unit == "at_0j005");
    var a = Prefab.Add(map, new Vector3(0, 0, 0), "at_0j005", ppd);
    var b = Prefab.Add(map, new Vector3(300, 0, 0), "at_0j005", ppd);
    Check(a.SlaveItems.OfType<Company>().Count() == 1, "TruckLib legt kein Firmen-Item an (CompanyPoint)");
    var site = new CompanyEntry { OsmWay = 1, Landuse = "commercial" };
    Junctions.DepotPlans.Clear();
    Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = site, Def = gw, Placed = a, Zone = [new(0, 0), new(60, 0), new(60, 80)] });
    Junctions.DepotPlans.Add(new Junctions.DepotPlan { Site = site, Def = gw, Placed = b, Zone = [new(300, 0), new(360, 0), new(360, 80)] });
    var cities = new Cities.Result();
    cities.Placed.Add(("o2_nah", new Cities.City("Nah", "village", 500, new Vector2(100, 0), "osm")));
    cities.Placed.Add(("o2_fern", new Cities.City("Fern", "village", 500, new Vector2(5000, 0), "osm")));
    try
    {
        var w = new List<string>();
        int n = Junctions.AssignCompanies(map, cities, w);
        var ca = a.SlaveItems.OfType<Company>().Single(); var cb = b.SlaveItems.OfType<Company>().Single();
        Check(n == 2 && Junctions.CompanyDefs.Count == 2, $"{n} Firmen, {Junctions.CompanyDefs.Count} company_def");
        Check(ca.CityName.ToString() == "o2_nah" && cb.CityName.ToString() == "o2_fern",
              $"Städte {ca.CityName}/{cb.CityName}: dasselbe Depot-Prefab zweimal in einer Stadt");
        Check(ca.CompanyName.ToString() == "stokes" && cb.CompanyName.ToString() == "stokes",
              $"Firmen {ca.CompanyName}/{cb.CompanyName}: Lager = Stokes (EuroGoodies nur Supermarkt, Posped nur als Originalfirma)");
        Check(a.Variant.ToString() == gw.Companies.First(c => c.Token == ca.CompanyName.ToString()).Variant, $"Variante {a.Variant} passt nicht zu {ca.CompanyName}");
        var def = Junctions.CompanyDefFile("stokes", "o2_nah", "at_0j005", "osm_test");
        Check(def.Contains("company_def : .o2_nah {") && def.Contains("city: o2_nah") && def.Contains("prefab: at_0j005")
              && def.Contains("(Karte osm_test, erzeugt von osm2ets)"), def);
    }
    finally { Junctions.DepotPlans.Clear(); }
}

static void FuelSingleAccess()
{
    // 150 m Straße (zu kurz für die Durchfahrt), Anschluss des Geländes 10 m vom Ostende –
    // die Einmündung muss weiter nach Westen, damit das T-Prefab (Arme 18 m) Platz hat
    var r = MakeRoad("r", [[-100, 0, 0], [40, 0, 0]], TRun(0, 1)); r.Start = TNode(1); r.End = TNode(3);
    var r2 = MakeRoad("r2", [[40, 0, 0], [50, 0, 0]], TRun(0, 1)); r2.Start = TNode(3); r2.End = TNode(2);
    var svc = MakeRoad("s", [[40, 0, 0], [40, 0, 30]], new RunEntry { From = 0, To = 1, Highway = "service", Role = "connector" });
    svc.Start = TNode(3); svc.End = TNode(4);
    var roads = new List<RoadEntry> { r, r2, svc };
    Junctions.Reset();
    Junctions.Stations = [new AreaEntry { Kind = "fuel", OsmWay = 8, Points = [[-60, 10], [50, 10], [50, 80], [-60, 80], [-60, 10]] }];
    var w = new List<string>();
    int n = Junctions.PrepareFuel(roads, w);
    var plans = Junctions.Find(roads, (_, _) => "ger1", []);
    var gas = plans.SingleOrDefault(p => p.Def == Junctions.GASB);
    var t = plans.SingleOrDefault(p => (p.Def == Junctions.TR1 || p.Def == Junctions.TENTER));
    Check(n == 1 && gas is not null && t is not null, $"Tankstelle/Einmündung nicht geplant ({string.Join(" | ", w)}; {plans.Count} Pläne)");
    Check(!roads.Contains(svc), "Geländeweg nicht ersetzt");
    // Einmündung mit mindestens 20 m bis zu den Straßenenden (T-Arm 18 m + Rest)
    Check(t!.Anchor.X >= -100 + 20 - 0.5f && t.Anchor.X <= 50 - 20 + 0.5f, $"Einmündung bei x {t.Anchor.X:0} zu nah am Straßenende");
    Check(gas!.Anchor.Z > 15, $"Tankstelle nicht auf der Seite des Geländes (z {gas.Anchor.Z:0})");
    Junctions.Stations = [];
}

static void PlainLaneChangeKeepsLine()
{
    // Einmündung bei x 0, 26 m Landstraße nach Osten, ab Knoten 10 Abbiegespur (2+1) 40 m bis zur
    // Kreuzung bei x 66 – für den 60-m-Übergang ist kein Platz
    List<RoadEntry> Roads()
    {
        RoadEntry R(string id, double[][] pts, RunEntry run, long a, long b) { var r = MakeRoad(id, pts, run); r.Start = TNode(a); r.End = TNode(b); return r; }
        return [
            R("w", [[-300, 0, 0], [0, 0, 0]], TRun(0, 1), 5, 1),
            R("s", [[0, 0, 0], [0, 0, -300]], TRun(0, 1), 1, 6),
            R("a", [[0, 0, 0], [13, 0, 0], [26, 0, 0]], TRun(0, 2), 1, 10),
            R("b", [[26, 0, 0], [36, 0, 0], [46, 0, 0], [56, 0, 0], [66, 0, 0]], TRun(0, 4, 2, 1), 10, 2),
            R("n2", [[66, 0, 0], [66, 0, -300]], TRun(0, 1), 2, 7),
            R("s2", [[66, 0, 0], [66, 0, 300]], TRun(0, 1), 2, 8),
            R("e2", [[66, 0, 0], [366, 0, 0]], TRun(0, 1), 2, 9),
        ];
    }
    var cfg = MappingConfig.Load(ShippedMapping());
    var roads = Roads();
    var plain = Junctions.PlainLaneChanges(roads);
    Check(plain.SetEquals([10L]), $"Wechsel ohne Platz nicht erkannt ({string.Join(",", plain)})");
    LaneCentering.Apply(roads, cfg.Resolve, plain);
    var a = roads.Single(r => r.Id == "a"); var b = roads.Single(r => r.Id == "b");
    Check(a.Points.All(p => Math.Abs(p[2]) < 1e-3), $"Landstraße versetzt: z {string.Join(" ", a.Points.Select(p => p[2].ToString("0.00")))}");
    var zs = b.Points.Select(p => p[2]).ToList();
    bool mono = zs.Zip(zs.Skip(1), (x, y) => y - x).All(d => d <= 1e-3) || zs.Zip(zs.Skip(1), (x, y) => y - x).All(d => d >= -1e-3);
    Check(Math.Abs(zs[0]) < 1e-3 && mono, $"2+1-Stück: Anfang nicht in der Linie oder S-Bogen (z {string.Join(" ", zs.Select(z => z.ToString("0.00")))})");
    Check(Math.Abs(zs[^1] + 2.375) < 0.05, $"2+1-Stück: Ende an der Kreuzung nicht mittig versetzt (z {zs[^1]:0.00})");
    // dort setzt Find keinen Übergang
    Junctions.Reset();
    var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []);
    Check(!plans.Any(p => p.OsmNode == 10), "Übergang am Wechsel ohne Platz geplant");
    // Mit Übergangs-Prefab (Regel aus): die Landstraße bleibt auf ihrer Linie, den Versatz bringt das Prefab mit
    var old = Roads();
    Junctions.Plain21.Clear();
    LaneCentering.Apply(old, cfg.Resolve);
    var a0 = old.Single(r => r.Id == "a"); var b0 = old.Single(r => r.Id == "b");
    Check(a0.Points.All(p => Math.Abs(p[2]) < 1e-3), $"Landstraße am Übergang versetzt (z {a0.Points[^1][2]:0.00})");
    Check(Math.Abs(b0.Points[2][2] + 2.375) < 0.05, $"2+1-Straße hinter dem Übergang nicht in ihrer Lage (z {b0.Points[2][2]:0.00})");
}

static void Through21Tee()
{
    // 2+1-Straße nach Osten, Service-Weg nach Norden (Seite mit einer Spur); die zweite Hälfte ist gegen die Fahrtrichtung
    // gezeichnet, ihre Spuren entsprechend vertauscht. Davor 35 m mit umgekehrter mittlerer Spur und die Landstraße.
    RoadEntry R(string id, double[][] pts, List<RunEntry> runs, long a, long b) { var r = MakeRoad(id, pts, runs[0]); r.Runs = runs; r.Start = TNode(a); r.End = TNode(b); return r; }
    RunEntry Run3(int from, int to, int f, int b) { var x = TRun(from, to, f, b); x.Lanes = 3; return x; }
    var w = R("w", [[-400, 0, 0], [-155, 0, 0], [-120, 0, 0], [0, 0, 0]], [TRun(0, 1), Run3(1, 2, 1, 2), Run3(2, 3, 2, 1)], 5, 1);
    var e = R("e", [[300, 0, 0], [0, 0, 0]], [Run3(0, 1, 1, 2)], 6, 1);
    var n = R("n", [[0, 0, 0], [0, 0, -200]], [new RunEntry { From = 0, To = 1, Highway = "service", Role = "visible" }], 1, 7);
    var roads = new List<RoadEntry> { w, e, n };
    var cfg = MappingConfig.Load(ShippedMapping());
    Junctions.Reset(); Junctions.Plain21.Clear();
    Check(Junctions.AlignShort21(roads) == 1 && w.Runs[1].LanesForward == 2, "kurzes Stück mit umgekehrter mittlerer Spur nicht angeglichen");
    // Teilungsknoten: beide Stücke mit demselben Punktobjekt, darf nicht doppelt verschoben werden
    e.Points[1] = w.Points[^1];
    LaneCentering.Apply(roads, cfg.Resolve);
    Check(Math.Abs(w.Points[^1][2] + 2.375) < 0.02 && Math.Abs(e.Points[^1][2] + 2.375) < 0.02 && Math.Abs(n.Points[0][2] + 2.375) < 0.02,
          $"Knoten nicht gemeinsam um 2,375 m versetzt (z {w.Points[^1][2]:0.00}, {e.Points[^1][2]:0.00}, {n.Points[0][2]:0.00})");
    var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []);
    var p = plans.SingleOrDefault(q => q.OsmNode == 1);
    Check(p?.Def == Junctions.T21L, $"falsches Prefab an der 2+1-Einmündung ({p?.Def.Prefab.Unit})");
    Check(p!.Arms[0].Road == w && p.Arms[1].Road == e && p.Arms[2].Road == n, "Arme falsch zugeordnet");
}

static void Tee12()
{
    // An der Einmündung wird aus der Landstraße (Westen) eine 2+1-Straße (Osten, zwei Spuren vom Knoten weg)
    RoadEntry R(string id, double[][] pts, RunEntry run, long a, long b) { var r = MakeRoad(id, pts, run); r.Start = TNode(a); r.End = TNode(b); return r; }
    var x3 = TRun(0, 1, 1, 2); x3.Lanes = 3;       // gegen die Fahrtrichtung gezeichnet
    var w = R("w", [[-300, 0, 0], [0, 0, 0]], TRun(0, 1), 5, 1);
    var e = R("e", [[300, 0, 0], [0, 0, 0]], x3, 6, 1);
    var s = R("s", [[0, 0, 0], [0, 0, 100]], new RunEntry { From = 0, To = 1, Highway = "service", Role = "connector" }, 1, 7);
    var roads = new List<RoadEntry> { w, e, s };
    var cfg = MappingConfig.Load(ShippedMapping());
    Junctions.Reset(); Junctions.Plain21.Clear(); Junctions.UnTNodes.Clear(); Junctions.UnTRoads.Clear();
    try
    {
        Check(Junctions.PrepareT12(roads) == 1, "Beginn der 2+1-Straße an der Einmündung nicht erkannt");
        LaneCentering.Apply(roads, cfg.Resolve);
        Check(new[] { w.Points[^1], e.Points[^1], s.Points[0] }.All(p => Math.Abs(p[2] + 2.375) < 0.02), "Knoten nicht gemeinsam versetzt");
        var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).SingleOrDefault(q => q.OsmNode == 1);
        Check(p?.Def == Junctions.UNTR && p.Arms[0].Road == w && p.Arms[1].Road == e, $"falsches Prefab ({p?.Def.Prefab.Unit})");
    }
    finally { Junctions.UnTNodes.Clear(); Junctions.T12Nodes.Clear(); }
}

static void Widening50()
{
    // Landstraße (Westen, bis zur Einmündung 5), am Knoten 1 ein Feldweg, dahinter 2+1 bis zur Kreuzung 2
    RoadEntry R(string id, double[][] pts, RunEntry run, long a, long b) { var r = MakeRoad(id, pts, run); r.Start = TNode(a); r.End = TNode(b); return r; }
    RunEntry Way(string hw) => new() { From = 0, To = 1, Highway = hw, Role = "connector" };
    // Länge 2+1, Länge Landstraße, zwei Spuren vom Knoten weg?, erwartetes Prefab (null: keins)
    foreach (var (len, before, away, want) in new (double, double, bool, Junctions.Def?)[]
             { (70, 90, true, Junctions.WID50), (70, 90, false, Junctions.NAR50),      // kurze Abbiegespur: 50 m ganz auf der Landstraße
               (300, 90, true, Junctions.FORK21), (300, 90, false, Junctions.DROP21),  // lange 2+1-Straße: 60 m wie bisher
               (70, 60, true, Junctions.FORK21),                                       // keine 50 m Landstraße vor der Einmündung 5: 60 m mittig
               (45, 35, true, null) })                                                 // auch dafür kein Platz: nur die Vorlage wechselt
    {
        var x3 = away ? TRun(0, 1, 2, 1) : TRun(0, 1, 1, 2); x3.Lanes = 3;
        var x4 = TRun(0, 1, 2, 1); x4.Lanes = 3;
        var w = R("w", [[-before, 0, 0], [0, 0, 0]], TRun(0, 1), 5, 1);
        var m = R("m", [[0, 0, 0], [len, 0, 0]], x3, 1, 2);
        var t = R("t", [[0, 0, 0], [0, 0, -80]], Way("track"), 1, 7);
        var roads = new List<RoadEntry>
        {
            w, m, t, R("a", [[len, 0, 0], [len, 0, -90]], Way("service"), 2, 8), R("e", [[len, 0, 0], [len + 300, 0, 0]], x4, 2, 6),
            R("w0", [[-before - 200, 0, 0], [-before, 0, 0]], TRun(0, 1), 9, 5), R("u", [[-before, 0, 0], [-before, 0, 90]], Way("residential"), 5, 10),
        };
        string at = $"2+1 {len} m, Landstraße {before} m, zwei Spuren {(away ? "weg" : "hin")}";
        var cfg = MappingConfig.Load(ShippedMapping());
        Junctions.Reset(); Junctions.Plain21.Clear(); Junctions.UnTNodes.Clear(); Junctions.UnTRoads.Clear(); Junctions.T12Nodes.Clear();
        try
        {
            Junctions.DetachMinorWays(roads, run => cfg.Resolve(run).Width / 2, []);
            Check(t.Start?.Kind == "trimmed", $"{at}: Feldweg am Spurwechsel nicht gelöst");
            var plain = Junctions.PlainLaneChanges(roads);
            Check(Junctions.PrepareSide50(roads) == (want == Junctions.WID50 || want == Junctions.NAR50 ? 1 : 0), $"{at}: falscher Übergang vorgemerkt");
            LaneCentering.Apply(roads, cfg.Resolve, plain);
            var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).SingleOrDefault(q => q.OsmNode == 1);
            Check(p?.Def == want, $"{at}: Prefab {p?.Def.Prefab.Unit ?? "keins"}, erwartet {want?.Prefab.Unit ?? "keins"}");
        }
        finally { Junctions.Side50Nodes.Clear(); Junctions.Plain21.Clear(); }
    }
}

static void Widening50Ends()
{
    // 50-m-Übergang bei x 60 (breites Ende, Knoten 1) … 110; die 2+1-Straße kommt von einer Kreuzung bei x 0, deren Arm 12° verdreht ist
    var a = TRun(0, 2, 2, 1); a.Lanes = 3; a.SpeedForward = 70; a.OsmWays = [1];
    var b = TRun(2, 5, 2, 1); b.Lanes = 3; b.SpeedForward = 50; b.OsmWays = [2];
    var m = MakeRoad("m", [[0, 10, 0], [3, 9.9, -0.64], [6, 9.8, -0.9], [20, 9, 0], [57, 8, 0], [60, 8, 0]], a);
    m.Runs = [a, b]; m.Start = new EndInfo { Kind = "prefab" }; m.End = new EndInfo { Kind = "prefab" };
    var n = MakeRoad("n", [[110, 7, 0], [120, 7, 0]], TRun(0, 1));
    // Feldweg von Süden (rechts in Fahrtrichtung zur Kreuzung liegt Norden, dort ist die breite Seite), endet 3 m vor dem Rand
    var t = MakeRoad("t", [[62, 8, -40], [62, 8, -12.25]], new RunEntry { From = 0, To = 1, Highway = "track", Role = "visible" });
    t.End = new EndInfo { Kind = "trimmed", OsmNode = 1 };
    var p = new Junctions.Plan
    {
        OsmNode = 1, Anchor = new Vector3(60, 8, 0), Def = Junctions.WID50, NodeOf = [1, 0], Bend = [0, 0],
        Arms = [new Junctions.Arm(m, new Vector2(-1, 0)), new Junctions.Arm(n, new Vector2(1, 0))],
        NodePos = [new Vector3(110, 7, 0), new Vector3(60, 8, 0)], Inward = [new Vector3(-1, 0, 0), new Vector3(1, 0, 0)], Grade = -0.02f,
    };
    static float Turn(RoadEntry r)
    {
        float worst = 0;
        for (int i = 1; i + 1 < r.Points.Count; i++)
        {
            var u = new Vector2((float)(r.Points[i][0] - r.Points[i - 1][0]), (float)(r.Points[i][2] - r.Points[i - 1][2]));
            var v = new Vector2((float)(r.Points[i + 1][0] - r.Points[i][0]), (float)(r.Points[i + 1][2] - r.Points[i][2]));
            float g = MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(u), Vector2.Normalize(v)), -1, 1)) * 180 / MathF.PI;
            worst = MathF.Max(worst, g / ((u.Length() + v.Length()) / 2));
        }
        return worst;
    }
    float before = Turn(m);
    Check(Junctions.SmoothShortEnds([p]) == 1, "Stück zwischen Kreuzung und Übergang nicht geglättet");
    Check(Turn(m) < before / 2, $"kaum glatter: {before:0.00} → {Turn(m):0.00} °/m");
    Check(m.Points[0][0] == 0 && m.Points[^1][0] == 60 && m.Points.Zip(m.Points.Skip(1)).All(q => q.Second[1] <= q.First[1] + 1e-6), "Enden verschoben oder Höhe nicht wie bisher");
    // der Übergang fällt mit 2 %: die 2+1-Straße beginnt ebenso und läuft dann in ihr altes Profil (dort eben auf 8 m) aus
    double g0 = (m.Points[^2][1] - m.Points[^1][1]) / Math.Sqrt(Math.Pow(m.Points[^1][0] - m.Points[^2][0], 2) + Math.Pow(m.Points[^1][2] - m.Points[^2][2], 2));
    Check(g0 is > 0.005 and < 0.03, $"Anfang der 2+1-Straße nicht mit der Neigung des Übergangs ({g0 * 100:0.0} %)");
    Check(m.Runs.Count == 2 && m.Runs[0].From == 0 && m.Runs[0].To == m.Runs[1].From && m.Runs[1].To == m.Points.Count - 1
          && m.Runs[0].SpeedForward == 70 && m.Runs[1].SpeedForward == 50 && m.Runs[1].OsmWays[0] == 2, "Abschnitte (Tempolimit, OSM-Weg) verloren");
    Junctions.Detached.Clear();
    try
    {
        Junctions.Detached.Add((t, false));
        Check(Junctions.TuckAtSide50([p], _ => 2.25f) == 1, "Feldweg nicht an den Rand geführt");
        // Rand der breiten Seite 9,25 m neben Knoten 1: Ende darunter, etwas tiefer als die Fahrbahn; davor fast auf ihrer Höhe
        var e = t.Points[^1]; var q = t.Points[^2];
        Check(e[2] > -9.25 && e[2] < -8.5 && e[1] < 7.95 && e[1] > 7.7, $"Wegende ({e[0]:0.00}, {e[1]:0.00}, {e[2]:0.00})");
        Check(q[2] < -9.25 && Math.Abs(q[1] - 7.93) < 0.05 && t.Runs[^1].To == t.Points.Count - 1, $"Weg vor dem Rand ({q[0]:0.00}, {q[1]:0.00}, {q[2]:0.00})");
    }
    finally { Junctions.Detached.Clear(); }
}

static void Back2Back()
{
    // Landstraße von Westen, Einmündung 1 nach Süden, 73 m mit wechselnder mittlerer Spur, Einmündung 2 nach Norden, weiter 2+1
    RoadEntry R(string id, double[][] pts, List<RunEntry> runs, long a, long b) { var r = MakeRoad(id, pts, runs[0]); r.Runs = runs; r.Start = TNode(a); r.End = TNode(b); return r; }
    RunEntry Run3(int from, int to, int f, int b) { var x = TRun(from, to, f, b); x.Lanes = 3; return x; }
    RunEntry Svc() => new() { From = 0, To = 1, Highway = "service", Role = "connector" };
    foreach (var on in new[] { false, true })
    {
        var w = R("w", [[-300, 0, 0], [0, 0, 0]], [TRun(0, 1)], 5, 1);
        var m = R("m", [[0, 0, 0], [35, 0, 0], [73, 0, 0]], [Run3(0, 1, 1, 2), Run3(1, 2, 2, 1)], 1, 2);
        var e = R("e", [[73, 0, 0], [400, 0, 0]], [Run3(0, 1, 2, 1)], 2, 6);
        var s = R("s", [[0, 0, 0], [0, 0, 100]], [Svc()], 1, 7);
        var n = R("n", [[73, 0, 0], [73, 0, -100]], [Svc()], 2, 8);
        var roads = new List<RoadEntry> { w, m, e, s, n };
        var cfg = MappingConfig.Load(ShippedMapping());
        Junctions.Reset(); Junctions.Plain21.Clear(); Junctions.UnTNodes.Clear(); Junctions.UnTRoads.Clear();
        bool before = Junctions.UseBack2Back;
        try
        {
            Junctions.UseBack2Back = on;
            Junctions.AlignShort21(roads);
            Check(Junctions.PrepareT12(roads) == 1, "Beginn der 2+1-Straße nicht erkannt");
            var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []);
            var a = plans.Single(p => p.OsmNode == 1); var b = plans.Single(p => p.OsmNode == 2);
            Check(a.Def == (on ? Junctions.B2BT : Junctions.UNTR), $"erste Einmündung: {a.Def.Prefab.Unit}");
            Check(b.Def == Junctions.T21L, $"zweite Einmündung: {b.Def.Prefab.Unit}");
            Check(!on || Vector2.Distance(b.Arms[0].Away, new Vector2(-1, 0)) < 0.01f, "Kette nicht entlang der Straße ausgerichtet");
            Check(Junctions.B2BNext.Count == (on ? 1 : 0), "Kette nicht (bzw. ohne Schalter) vorgemerkt");
        }
        finally { Junctions.UseBack2Back = before; Junctions.B2BNext.Clear(); Junctions.UnTNodes.Clear(); Junctions.T12Nodes.Clear(); }
    }
}

static void MinorWaysDoNotBlockJunction()
{
    // Kreuzung K (x 0): Straße nach Westen und Osten, Service-Weg nach Norden, Fußweg nach Süden.
    // 4 m östlich Knoten F, an dem nur ein Feldweg nach Süden abzweigt; die Straße läuft weiter bis x 300.
    RoadEntry R(string id, double[][] pts, string hw, long a, long b)
    {
        var r = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = "connector" });
        r.Start = TNode(a); r.End = TNode(b); return r;
    }
    var w = R("w", [[-300, 0, 0], [0, 0, 0]], "residential", 5, 1);
    var k = R("k", [[0, 0, 0], [4, 0, 0]], "residential", 1, 2);
    var e = R("e", [[4, 0, 0], [300, 0, 0]], "residential", 2, 6);
    var n = R("n", [[0, 0, 0], [0, 0, -200]], "service", 1, 7);
    var fw = R("fw", [[0, 0, 0], [0, 0, 7], [-60, 0, 8]], "footway", 1, 8);
    var tr = R("tr", [[4, 0, 0], [4, 0, 100]], "track", 2, 9);
    var roads = new List<RoadEntry> { w, k, e, n, fw, tr };
    var cfg = MappingConfig.Load(ShippedMapping());
    var warn = new List<string>();
    Junctions.DetachMinorWays(roads, run => cfg.Resolve(run).Width / 2, warn);
    Check(fw.Start?.Kind == "trimmed" && tr.Start?.Kind == "trimmed", $"Wege nicht gelöst ({fw.Start?.Kind}, {tr.Start?.Kind}; {string.Join(" | ", warn)})");
    Check(fw.Points[0][2] > 4 && tr.Points[0][2] > 4, $"Wege nicht bis an den Fahrbahnrand gekürzt (z {fw.Points[0][2]:0.0}, {tr.Points[0][2]:0.0})");
    Check(!roads.Contains(e) || !roads.Contains(k), "kurzer Arm nicht mit seiner Fortsetzung verbunden");
    var arm = roads.Contains(k) ? k : e;
    Check(Interchanges.ArcLengthOf(arm) > 290, $"verbundener Arm {Interchanges.ArcLengthOf(arm):0} m");
    Junctions.Reset();
    var plans = Junctions.Find(roads, (_, _) => "ger1", []);
    Check(plans.Any(p => p.OsmNode == 1 && (p.Def == Junctions.TR1 || p.Def == Junctions.TENTER)), $"kein T-Prefab an der Kreuzung ({plans.Count} Pläne)");
    // Gegenprobe: ohne Lösen verhinderte der Fußweg das Prefab
    var w2 = R("w", [[-300, 0, 0], [0, 0, 0]], "residential", 5, 1); var e2 = R("e", [[0, 0, 0], [300, 0, 0]], "residential", 1, 6);
    var n2 = R("n", [[0, 0, 0], [0, 0, -200]], "service", 1, 7); var f2 = R("fw", [[0, 0, 0], [0, 0, 7], [-60, 0, 8]], "footway", 1, 8);
    Junctions.Reset();
    Check(!Junctions.Find([w2, e2, n2, f2], (_, _) => "ger1", []).Any(p => p.OsmNode == 1), "Prüfaufbau: mit Fußweg am Knoten sollte es kein Prefab geben");
}


static void ShortMinorStubDoesNotBlockJunction()
{
    // Einmündung K (x 0) einer Service-Straße nach Norden; 13 m östlich Knoten F, an dem ein 7 m kurzes Feldweg-Stück
    // nach Süden zu einem Wegeknoten führt (dort geht der Feldweg weiter). Lösen bräuchte mehr Länge, als das Stück hat:
    // bisher gab es dann an F und K kein Prefab (Straßen unverbunden), jetzt entfällt das Stück.
    RoadEntry R(string id, double[][] pts, string hw, string role, long a, long b)
    {
        var r = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = role });
        r.Start = TNode(a); r.End = TNode(b); return r;
    }
    var w = R("w", [[-300, 0, 0], [0, 0, 0]], "residential", "connector", 5, 1);
    var k = R("k", [[0, 0, 0], [13, 0, 0]], "residential", "connector", 1, 2);
    var e = R("e", [[13, 0, 0], [300, 0, 0]], "residential", "connector", 2, 6);
    var n = R("n", [[0, 0, 0], [0, 0, -100]], "service", "connector", 1, 7);
    var stub = R("stub", [[13, 0, 0], [16, 0, 6]], "track", "visible", 2, 9);
    var tr = R("tr", [[16, 0, 6], [20, 0, 100]], "track", "visible", 9, 10);
    var fw = R("fw", [[16, 0, 6], [200, 0, 10]], "footway", "visible", 9, 11);
    var roads = new List<RoadEntry> { w, k, e, n, stub, tr, fw };
    var cfg = MappingConfig.Load(ShippedMapping());
    var warn = new List<string>();
    Junctions.DetachMinorWays(roads, run => cfg.Resolve(run).Width / 2, warn);
    Check(!roads.Contains(stub) && roads.Contains(tr) && roads.Contains(fw), $"Stummel nicht (allein) entfernt ({string.Join(" | ", warn)})");
    Check(warn.Any(x => x.Contains("kurzer Weg stub")), "Entfernen nicht gemeldet");
    Check(!roads.Contains(e) || !roads.Contains(k), "kurzer Arm nicht mit seiner Fortsetzung verbunden");
    Junctions.Reset();
    var plans = Junctions.Find(roads, (_, _) => "ger1", []);
    Check(plans.Any(p => p.OsmNode == 1 && (p.Def == Junctions.TR1 || p.Def == Junctions.TENTER)), $"kein T-Prefab an der Einmündung ({plans.Count} Pläne)");
}

static void FieldTrackAtBendMoved()
{
    // Straße von Osten zum Knoten K (0/0), dort Knick nach Norden (z negativ); Feldweg kommt von Osten 15 m neben dem
    // Ostarm her und endet in K. Am Knick passt kein T – die Einmündung rückt auf den Nordarm, der Feldweg biegt dorthin.
    RoadEntry R(string id, double[][] pts, string hw, string role, long a, long b)
    {
        var r = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = role });
        r.Start = TNode(a); r.End = TNode(b); return r;
    }
    var east = R("e", [[300, 0, 0], [150, 0, 0], [0, 0, 0]], "unclassified", "connector", 1, 2);
    var north = R("n", [[0, 0, 0], [0, 0, -100], [0, 0, -200]], "unclassified", "connector", 2, 3);
    var track = R("t", [[300, 0, -15], [150, 0, -15], [30, 0, -15], [0, 0, 0]], "track", "visible", 4, 2);
    var roads = new List<RoadEntry> { east, north, track };
    var w = new List<string>();
    int n = Junctions.PrepareFieldTees(roads, w);
    try
    {
        Check(n == 1 && Junctions.FieldArms.Contains(track), $"Feldweg nicht angeschlossen ({string.Join(" | ", w)})");
        Check(track.End?.OsmNode is long id && id != 2 && roads.Any(r => r != track && (r.Start?.OsmNode == id || r.End?.OsmNode == id)),
              "Feldweg endet nicht an einem neuen Knoten auf der Straße");
        var endPt = track.Points[^1];
        Check(Math.Abs(endPt[0]) < 0.5 && endPt[2] < -14, $"Einmündung nicht auf dem Nordarm ({endPt[0]:0}/{endPt[2]:0})");
    }
    finally { Junctions.FieldRuns.Clear(); Junctions.FieldArms.Clear(); }
}

static void SpeedLimitSigns()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var map = new Map();
    RunEntry Run(int? f, int? b) => new() { Highway = "secondary", SpeedForward = f, SpeedBackward = b };
    var style = cfg.Resolve(Run(50, 50));
    var a = Road.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), style.RoadType, 5, 5);
    var b = a.Append(new Vector3(200, 0, 0));
    var info = new Dictionary<Road, SpeedLimits.Info> { [a] = new(Run(50, 50), style), [b] = new(Run(70, 50), style) };
    var r = SpeedLimits.Apply(map, info, cfg.SpeedLimits!);
    var signs = map.MapItems.Values.OfType<Sign>().ToList();
    Check(signs.Count == 3 && r.Signs == 3, $"{signs.Count} Schilder (erwartet 3)");
    var s70 = signs.Single(x => x.Model.ToString() == cfg.SpeedLimits!.Signs["70"]);
    var p = s70.Node.Position;
    Check(MathF.Abs(p.X - 100.5f) < 1.5f && p.Z > 4f, $"70er bei {p} (erwartet x≈100, rechts = +z)");
    var f = Vector3.Transform(new Vector3(0, 0, -1), s70.Node.Rotation);
    Check(f.X > 0.99f, $"70er Drehung {f} (erwartet Fahrtrichtung +x)");
    Check(s70.ItemFile == ItemFile.Base, "Schild mit Verkehrsregel nicht in Base");
    var back = signs.Where(x => x.Model.ToString() == cfg.SpeedLimits!.Signs["50"]).OrderBy(x => x.Node.Position.X).ToList();
    Check(back.Count == 2 && back[1].Node.Position.Z < -4f && MathF.Abs(back[1].Node.Position.X - 185) < 1.5f,
          $"50er: {string.Join(" ", back.Select(x => x.Node.Position))} (erwartet x≈15 rechts, x≈185 links)");
}


static void CityLimitSigns()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var sp = cfg.SpeedLimits!;
    // vorbeikommen reicht: Richtung unklar (beiderseits 100) zählt für die Stadt mit, eine Straße außerhalb der Weltkarte nicht
    foreach (bool shown in new[] { true, false })
    {
        var pm = new Map(); var run = new RunEntry { Highway = "secondary", SpeedForward = 100, SpeedBackward = 100 }; var ps = cfg.Resolve(run);
        var pr = Road.Add(pm, new Vector3(0, 0, 0), new Vector3(200, 0, 0), ps.RoadType, 5, 5); pr.ShowInUiMap = shown;
        var pass = SpeedLimits.Apply(pm, new() { [pr] = new(run, ps) }, sp, [new CityLimitEntry { Position = [100, 1], Name = "Testdorf" }, new CityLimitEntry { Position = [100, 90], Name = "Fern" }]);
        Check(pass.CityUnclear == 1 && pass.CityFar == 1 && pass.Passed.Select(c => c.Name).SequenceEqual(shown ? ["Testdorf"] : []), $"passierte Ortstafeln: {string.Join(", ", pass.Passed.Select(c => c.Name))}");
    }
    var map = new Map();
    RunEntry Run(int? f, int? b) => new() { Highway = "secondary", SpeedForward = f, SpeedBackward = b };
    var style = cfg.Resolve(Run(100, 100));
    var a = Road.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), style.RoadType, 5, 5);
    var b = a.Append(new Vector3(200, 0, 0));
    var info = new Dictionary<Road, SpeedLimits.Info> { [a] = new(Run(100, 100), style), [b] = new(Run(50, 50), style) };
    var r = SpeedLimits.Apply(map, info, sp, [new CityLimitEntry { Position = [100, 1], Name = "Testdorf" }]);
    var signs = map.MapItems.Values.OfType<Sign>().ToList();
    var start = signs.Single(x => x.Model.ToString() == sp.CityStart);
    var end = signs.Single(x => x.Model.ToString() == sp.CityEnd);
    // Vorlage und Ortsname wie in der SCS-Karte, die übrigen Felder ausgeblendet; übersteht Speichern/Laden
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-citytest-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        map.Save(dir, "city", true);
        var again = Map.Open(Path.Combine(dir, "city.mbd"));
        var s2 = again.MapItems.Values.OfType<Sign>().Single(x => x.Model.ToString() == sp.CityStart);
        var e2 = again.MapItems.Values.OfType<Sign>().Single(x => x.Model.ToString() == sp.CityEnd);
        string Txt(Sign sg, uint id) => sg.SignOverrides.Where(o => o.Id == id).SelectMany(o => o.Attributes).Where(a => a.Index == 0).Select(a => a.GetValue()?.ToString()).FirstOrDefault() ?? "-";
        Check(s2.SignTemplate == sp.CityStartTemplate && Txt(s2, 1351614464) == "Testdorf", $"Ortsanfang: Vorlage {s2.SignTemplate}, Name {Txt(s2, 1351614464)}");
        Check(e2.SignTemplate == sp.CityEndTemplate && Txt(e2, 1351614464) == "Testdorf", $"Ortsende: Vorlage {e2.SignTemplate}, Name {Txt(e2, 1351614464)}");
        foreach (var sg in new[] { s2, e2 })
        {
            var off = sg.SignOverrides.Where(o => o.Attributes.Any(a => a.Index == 4 && a.GetValue() is float f && f == 0)).Select(o => o.Id).Order().ToList();
            Check(off.SequenceEqual([211812352u, 727449600u]) && sg.ItemFile == ItemFile.Base, $"ausgeblendet {string.Join(" ", off)}, Datei {sg.ItemFile}");
        }
    }
    finally { Directory.Delete(dir, true); }
    Check(start.Node.Position.Z > 4 && Vector3.Transform(new Vector3(0, 0, -1), start.Node.Rotation).X > 0.99f, $"Ortsanfang bei {start.Node.Position}");
    Check(end.Node.Position.Z < -4 && Vector3.Transform(new Vector3(0, 0, -1), end.Node.Rotation).X < -0.99f, $"Ortsende bei {end.Node.Position}");
    // 50er am anderen Ende (x≈185, Richtung −x) liegt innerorts: entbehrlich; 100er bei x≈15 bleibt
    Check(r.Replaced == 2 && r.UrbanSkipped == 1 && signs.Count == 3, $"ersetzt {r.Replaced}, innerorts entbehrlich {r.UrbanSkipped}, Schilder {signs.Count} (erwartet 2/1/3)");
    // Gebiet innerorts: Verkehrsfläche über b (x 100…200), nicht über a
    var areas = map.MapItems.Values.OfType<TrafficArea>().ToList();
    bool Inside(TrafficArea ta, float x, float z)
    {
        var p = ta.Nodes.Select(n => n.Position).ToList(); bool c = false;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
            if ((p[i].Z > z) != (p[j].Z > z) && x < (p[j].X - p[i].X) * (z - p[i].Z) / (p[j].Z - p[i].Z) + p[i].X) c = !c;
        return c;
    }
    Check(areas.Count == 1 && areas[0].Rule.ToString() == sp.UrbanVillage, $"Verkehrsflächen: {areas.Count} ({string.Join(",", areas.Select(a => a.Rule))})");
    // Fläche beginnt UrbanAreas.EndPad (2 m) vor der Tafel bei x = 100 (dort liegt der Knoten zwischen a und b)
    Check(Inside(areas[0], 150, 0) && Inside(areas[0], 101, 3) && Inside(areas[0], 99, 0) && !Inside(areas[0], 97, 0) && !Inside(areas[0], 50, 0),
          "Verkehrsfläche deckt nicht genau b (+2 m) ab");
}


static void CityLimitAtTransition()
{
    // Straße a (70, x 0…100) – Übergangs-Prefab mit zwei Knoten (x 100…150) – Straße b (50, x 150…250); in OSM liegt die
    // Ortstafel ein Stück hinter dem Anfang des Prefabs. Einmal in Zeichenrichtung, einmal beide Straßen umgekehrt gezeichnet.
    foreach (bool reversed in new[] { false, true })
    {
        var cfg = MappingConfig.Load(ShippedMapping());
        var sp = cfg.SpeedLimits!;
        var map = new Map();
        RunEntry Run(int v) => new() { Highway = "primary", SpeedForward = v, SpeedBackward = v };
        var style = cfg.Resolve(Run(70));
        var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(0, 0, 0), Direction = -Vector3.UnitX });
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new Vector3(50, 0, 0), Direction = Vector3.UnitX });
        // Ursprung nimmt nur Straßenenden: er liegt je nach Zeichenrichtung an a bzw. b
        Vector3 pa = new(100, 0, 0), pb = new(150, 0, 0);
        if (reversed) (ppd.Nodes[0].Position, ppd.Nodes[1].Position) = (Vector3.Zero, new Vector3(-50, 0, 0));
        var loc = Interchanges.CalibrateNodes(ppd, "un_14032", Quaternion.Identity);
        var rot = Interchanges.YawTo(ppd, "un_14032", loc[1] - loc[0], reversed ? -Vector3.UnitX : Vector3.UnitX);
        var pf = Prefab.Add(map, reversed ? pb : pa, "un_14032", ppd, rot);
        Vector3 At(int k) => pf.Nodes[k].Position;
        Check(Vector3.Distance(At(0), reversed ? pb : pa) < 0.01f && Vector3.Distance(At(1), reversed ? pa : pb) < 0.01f, $"Prefab-Knoten {At(0)} {At(1)}");
        var a = reversed ? Road.Add(map, pa, Vector3.Zero, style.RoadType, 5, 5) : Road.Add(map, Vector3.Zero, pa, style.RoadType, 5, 5);
        var b = reversed ? Road.Add(map, new Vector3(250, 0, 0), pb, style.RoadType, 5, 5) : Road.Add(map, pb, new Vector3(250, 0, 0), style.RoadType, 5, 5);
        if (reversed) { pf.Attach(0, b.ForwardNode); pf.Attach(1, a.Node); } else { pf.Attach(0, a.ForwardNode); pf.Attach(1, b.Node); }
        foreach (var n in pf.Nodes) n.Rotation = TruckLib.MathEx.GetNodeRotation(reversed ? -Vector3.UnitX : Vector3.UnitX);   // wie FixNodeRotations
        var info = new Dictionary<Road, SpeedLimits.Info> { [a] = new(Run(70), style), [b] = new(Run(50), style) };
        var r = SpeedLimits.Apply(map, info, sp, [new CityLimitEntry { Position = [104, 1], Name = "Testdorf" }]);
        string w = reversed ? "umgekehrt gezeichnet: " : "";
        var signs = map.MapItems.Values.OfType<Sign>().ToList();
        Check(r.CityStart == 1 && r.CityEnd == 1 && r.CityUnclear == 0, $"{w}Ortstafeln {r.CityStart} Anfang, {r.CityEnd} Ende, {r.CityUnclear} unklar");
        float Head(Sign s) => Vector3.Transform(new Vector3(0, 0, -1), s.Node.Rotation).X;
        var start = signs.Single(x => x.Model.ToString() == sp.CityStart); var end = signs.Single(x => x.Model.ToString() == sp.CityEnd);
        Check(start.Node.Position is { X: > 80 and < 101, Z: > 4 } && Head(start) > 0.99f, $"{w}Ortsanfang bei {start.Node.Position}");
        Check(end.Node.Position is { X: > 80 and < 101, Z: < -4 } && Head(end) < -0.99f, $"{w}Ortsende bei {end.Node.Position}");
        // 70 hinter dem Ort: gleich hinter dem Prefab, aber nicht in der Ortstafel
        var s70 = signs.Where(x => x.Model.ToString() == sp.Signs["70"] && Head(x) < 0 && x.Node.Position.X > 50).ToList();
        Check(s70.Count == 1 && s70[0].Node.Position.X is > 85 and < 97, $"{w}70 hinter dem Ort: {string.Join(" ", s70.Select(x => x.Node.Position))}");
        // innerorts: Prefab und b, nicht a
        bool Inside(float x) => map.MapItems.Values.OfType<TrafficArea>().Any(ta =>
        {
            var p = ta.Nodes.Select(n => n.Position).ToList(); bool c = false;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
                if ((p[i].Z > 0.5f) != (p[j].Z > 0.5f) && x < (p[j].X - p[i].X) * (0.5f - p[i].Z) / (p[j].Z - p[i].Z) + p[i].X) c = !c;
            return c;
        });
        Check(Inside(105) && Inside(125) && Inside(200) && !Inside(90) && !Inside(50), $"{w}innerorts: x 90 {Inside(90)}, 105 {Inside(105)}, 125 {Inside(125)}, 200 {Inside(200)}");
        Check(map.MapItems.Values.OfType<TrafficArea>().Count() == 2, $"{w}Verkehrsflächen {map.MapItems.Values.OfType<TrafficArea>().Count()} (erwartet Prefab + b)");
    }
}

static void CityLimitResidential()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var sp = cfg.SpeedLimits!;
    var map = new Map();
    RunEntry Run() => new() { Highway = "secondary", SpeedForward = 50, SpeedBackward = 50 };
    var style = cfg.Resolve(Run());
    var a = Road.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), style.RoadType, 5, 5);
    var b = a.Append(new Vector3(300, 0, 0));
    var info = new Dictionary<Road, SpeedLimits.Info> { [a] = new(Run(), style), [b] = new(Run(), style) };
    // Wohngebiet nördlich neben der Straße ab x = 110 (Straße selbst draußen)
    var ring = new List<double[]> { new double[] { 110, -10 }, new double[] { 300, -10 }, new double[] { 300, -80 }, new double[] { 110, -80 } };
    var r = SpeedLimits.Apply(map, info, sp, [new CityLimitEntry { Position = [100, 0], Residential = [ring] }]);
    var start = map.MapItems.Values.OfType<Sign>().Single(x => x.Model.ToString() == sp.CityStart);
    var f = Vector3.Transform(new Vector3(0, 0, -1), start.Node.Rotation);
    Check(r.CityByResidential == 1 && f.X > 0.99f, $"nach Wohngebiet {r.CityByResidential}, Ortsanfang Richtung {f} (erwartet +x)");
}


static void CityLimitShorterExit()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var sp = cfg.SpeedLimits!;
    var map = new Map();
    RunEntry Run() => new() { Highway = "secondary", SpeedForward = 50, SpeedBackward = 50 };
    var style = cfg.Resolve(Run());
    var a = Road.Add(map, new Vector3(0, 0, 0), new Vector3(100, 0, 0), style.RoadType, 5, 5);
    var b = a.Append(new Vector3(400, 0, 0));
    var info = new Dictionary<Road, SpeedLimits.Info> { [a] = new(Run(), style), [b] = new(Run(), style) };
    // Gewerbegebiet über der Straße von x = 60 bis 400: Tafel bei 100, nach −x nur 40 m bis zum Rand
    var ring = new List<double[]> { new double[] { 60, -50 }, new double[] { 400, -50 }, new double[] { 400, 50 }, new double[] { 60, 50 } };
    var r = SpeedLimits.Apply(map, info, sp, [new CityLimitEntry { Position = [100, 0], BuiltUp = [ring] }]);
    var start = map.MapItems.Values.OfType<Sign>().Single(x => x.Model.ToString() == sp.CityStart);
    var f = Vector3.Transform(new Vector3(0, 0, -1), start.Node.Rotation);
    Check(r.CityByBuiltUp == 1 && f.X > 0.99f, $"nach bebauter Fläche {r.CityByBuiltUp}, Ortsanfang Richtung {f} (erwartet +x)");
}


static void CityAreasAndDefs()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var spec = cfg.Cities!;
    var map = new Map();
    var road = Road.Add(map, new Vector3(0, 5, 0), new Vector3(300, 5, 0), "ger1", 5, 5);
    road.ShowInUiMap = true;
    var cand = new List<Cities.City>
    {
        new("Unterbrücklein", "village", null, new Vector2(150, 100), "osm"),
        new("Fernort", "village", 250, new Vector2(150, 2000), "osm"),           // zu weit von der Straße
        new("Unterbrücklein", "village", null, new Vector2(10, 10), "ortstafel"), // Name schon vergeben
        new("Großenhain-Süd", "town", 12000, new Vector2(290, -50), "osm"),
    };
    var r = Cities.Apply(map, cand, spec);
    var areas = map.MapItems.Values.OfType<CityArea>().ToList();
    Check(r.Placed.Count == 2 && areas.Count == 2 && r.Far == 1 && r.Duplicate == 1, $"gesetzt {r.Placed.Count}, Flächen {areas.Count}, weit {r.Far}, doppelt {r.Duplicate}");
    var tok = r.Placed.Select(t => t.Token).ToList();
    Check(tok[0] == "o2_unterbrue" && tok[1] == "o2_grossenha" && tok.All(TruckLib.Token.IsValidToken), "Token: " + string.Join(", ", tok));
    var a0 = areas.Single(a => a.Name.ToString() == "o2_unterbrue");
    Check(a0.ShowInUi && a0.Width == spec.Size["village"] && MathF.Abs(a0.Node.Position.Y - 5) < 0.01f, $"Fläche {a0.Width} m, auf Karte {a0.ShowInUi}, Höhe {a0.Node.Position.Y}");
    var def = Cities.DefFile(r, spec, "test");
    Check(def.StartsWith("SiiNunit") && def.Contains("city_data : city.o2_grossenha") && def.Contains("city_name: \"Großenhain-Süd\"")
          && def.Contains("population: 12000") && def.Contains("population: 800") && def.Split("map_x_offsets[]").Length - 1 == 16,
          "Stadt-Definition unvollständig");
    // 600 m neben der Straße: nur der große Ort bekommt noch eine Stadt
    var m2 = new Map(); Road.Add(m2, new Vector3(0, 5, 0), new Vector3(300, 5, 0), "ger1", 5, 5).ShowInUiMap = true;
    var far = Cities.Apply(m2, [new("Groß", "village", 7000, new Vector2(150, 600), "osm"), new("Klein", "village", 900, new Vector2(150, -600), "osm"), new("Ohne", "village", null, new Vector2(150, 601), "osm")], spec);
    Check(far.Placed.Count == 1 && far.Placed[0].City.Name == "Groß" && far.Far == 2 && spec.Reach(null) == 400 && spec.Reach(1000000) == CitySpec.MaxNearRoad, "Grenze nach Einwohnern");
    // was es gibt, entscheidet: nur Autobahn daneben = keine Stadt; mit Firma auch weit weg; zwei gleiche Depots brauchen zwei Orte; große Orte ziehen weiter
    List<Cities.City> three = [new("Nah", "village", null, new Vector2(150, 200), "osm"), new("Zwei", "village", null, new Vector2(150, -900), "osm"), new("Groß", "village", 7000, new Vector2(150, 2600), "osm")];
    List<string> With(params Cities.Need[] needs) => Cities.Apply(new Map() is var m && Road.Add(m, new Vector3(0, 5, 0), new Vector3(300, 5, 0), "ger1", 5, 5) is { } rd && (rd.ShowInUiMap = true) ? m : m, three, spec, needs, _ => false).Placed.Select(t => t.City.Name).ToList();
    Check(With().Count == 0, "Stadt nur wegen einer Autobahn");
    Check(With(new Cities.Need(new(150, 100), "a"), new Cities.Need(new(150, 0), "a")).SequenceEqual(["Nah", "Zwei"]), "zwei gleiche Depots");
    Check(With(new Cities.Need(new(150, 1300), null)).SequenceEqual(["Groß"]), "großer Ort zieht weiter");
    // Ortstafel an befahrbarer Straße: Ort zählt, auch weit weg; ein Weiler ohne eigenen Eintrag kommt als Dorf dazu
    var m3 = new Map(); Road.Add(m3, new Vector3(0, 5, 0), new Vector3(300, 5, 0), "ger1", 5, 5).ShowInUiMap = true;
    var signed = Cities.Apply(m3, three, spec, null, _ => false, [new("Stadt Groß", "town", null, new(0, 0), "ortstafel"), new("Weiler", "hamlet", null, new(100, 50), "ortstafel"), new("weiler", "hamlet", null, new(100, 50), "ortstafel")]);
    Check(signed.BySign == 2 && signed.Far == 2 && signed.Placed.Select(t => (t.City.Name, t.City.Kind)).SequenceEqual([("Groß", "village"), ("Weiler", "village")]), "Stadt aus der Ortstafel: " + string.Join(", ", signed.Placed.Select(t => t.City.Name)));
}


static void VisibleDriveways()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    RoadEntry R(string id, string role, params double[][] pts) => new()
    {
        Id = id, Role = role, Points = [.. pts],
        Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = "secondary", Role = role }],
    };
    var roads = new List<RoadEntry> { R("main", "core", [-200, 0, 0], [200, 0, 0]) };
    var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(_ => cfg.Resolve(r.Runs[0])).ToArray());
    float half = styles[roads[0]][0].Width / 2;
    BuildingEntry B(double x, double z, double l, double w) => new() { Center = [x, z], Length = l, Width = w, Angle = 0, Height = 8 };
    DrivewayEntry D(long id, params double[][] p) => new() { OsmWay = id, Points = [.. p] };
    var input = new IntermediateFile
    {
        Buildings = [B(0, 50, 12, 12), B(115, 30, 190, 6)],                   // Haus am Ende von 1; lange Wand vor 3
        Driveways =
        [
            D(1, [0, 0], [0, 50]),                                             // an der Straße, endet am Haus
            D(2, [-150, 40], [-120, 40]),                                      // ohne Straße, von der Straße zu sehen
            D(3, [100, 60], [130, 60]),                                        // hinter der Wand
            D(4, [-50, 3], [-50, 20]), D(5, [-50, 20], [-50, 27]),             // Lücke zur Straße, zwei Wege hintereinander
        ],
    };
    var res = Driveways.Plan(input, roads, styles, [], (_, _) => 0f);
    RoadEntry? Of(long id) => res.FirstOrDefault(r => r.Runs[0].OsmWays.Contains(id));
    Check(res.Count == 3 && Driveways.Unseen == 1 && Driveways.Open == 1, $"{res.Count} gebaut, {Driveways.Unseen} verdeckt, {Driveways.Open} ohne Straße (erwartet 3, 1, 1)");
    // weiter als SightRange weg: nur, wenn die Pipeline sie als weit entfernt nennt
    int FarSeen(bool far) => Driveways.Plan(new IntermediateFile { Driveways = [new() { OsmWay = 9, Far = far, Points = [[0, 200], [40, 200]] }] }, roads, styles, [], (_, _) => 0f).Count;
    Check(FarSeen(true) == 1 && FarSeen(false) == 0, "Sichtweite entfernter Zufahrten"); res = Driveways.Plan(input, roads, styles, [], (_, _) => 0f);
    var a = Of(1)!;
    double z0 = a.Points.Min(p => p[2]), z1 = a.Points.Max(p => p[2]);
    Check(z0 < half && z0 > half - 2.5 && z1 < 44 && z1 > 41, $"Zufahrt an der Straße von {z0:0.0} bis {z1:0.0} (Rand {half}, Haus ab 44)");
    Check(a.Points.MinBy(p => p[2])![1] < 0, "Ende unter dem Fahrbahnrand muss tiefer liegen als die Fahrbahn");
    var m = Of(4)!;
    Check(ReferenceEquals(m, Of(5)) && m.Points.Min(p => p[2]) < half, "zwei Wege hintereinander: eine Linie bis unter den Rand");
    Check(res.All(r => r.Role == "visible" && cfg.Resolve(r.Runs[0]) is { ShowInUiMap: false, GpsAvoid: true }), "nur Sichtstücke, nicht auf der Karte");
    Check(Of(3) is null, "Zufahrt hinter der Wand darf nicht gebaut werden");
    var y = MapWriter.PlaneHeight([new Vector3(0, 1, 0), new Vector3(0, 3, 50)], new Vector3(4, 0, 25));
    Check(MathF.Abs(y - 2) < 0.05f, $"Höhe zwischen zwei Prefab-Knoten {y} (erwartet 2)");
}


static void DrivewayJunctions()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, string hw, EndInfo a, EndInfo b, params double[][] pts) => new()
    {
        Id = id, Role = "core", Start = a, End = b, Points = [.. pts],
        Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = "core" }],
    };
    // Landstraße längs x mit Einmündung nach Süden (+z) bei x = 0
    var roads = new List<RoadEntry>
    {
        R("w", "secondary", N(1), N(2), [-300, 0, 0], [0, 0, 0]), R("e", "secondary", N(2), N(3), [0, 0, 0], [300, 0, 0]),
        R("s", "residential", N(2), N(4), [0, 0, 0], [0, 0, 150]),
    };
    DrivewayEntry D(long id, params double[][] p) => new() { OsmWay = id, Points = [.. p] };
    var input = new IntermediateFile { Driveways =
    [
        D(1, [-100, 0], [-100, 60]),            // genug Platz: eigene Einmündung
        D(2, [20, 0], [20, -50]),               // 20 m neben der Einmündung, Gegenseite: vierter Arm
        D(3, [100, 0], [100, 60]), D(4, [100, 30], [140, 30]),      // Gabelung zweier Zufahrten
        D(5, [22, 0], [22, 50]),                // zu nah, gleiche Seite: ohne Kreuzung
    ] };
    Driveways.Join(input, roads, cfg.Resolve, (_, _) => 0f);
    List<RoadEntry> At(long id) => roads.Where(r => r.Start?.OsmNode == id && r.Start.Kind == "node" || r.End?.OsmNode == id && r.End.Kind == "node").ToList();
    RoadEntry? Of(long w) => roads.FirstOrDefault(r => Driveways.Is(r) && r.Runs[0].OsmWays.Contains(w));
    Check(Of(1)?.Start is { Kind: "node", OsmNode: long n1 } && At(n1).Count == 3 && n1 < 0, "eigene Einmündung: Straße geteilt, drei Arme am neuen Knoten");
    Check(Of(2)?.Start?.OsmNode == 2 && At(2).Count == 4 && Driveways.Merged == 1, "Zufahrt gegenüber der Einmündung: vierter Arm am Knoten 2");
    Check(Of(4)?.Start is { Kind: "node", OsmNode: long n4 } && At(n4).Count == 3 && At(n4).All(Driveways.Is), "Gabelung der Zufahrten mit eigenem Knoten");
    Check(Of(5) is null && !Driveways.InNetwork.Contains(5), "zu nah auf der gleichen Seite: bleibt für den Bau ohne Kreuzung übrig");
    Check(roads.Where(Driveways.Is).All(r => !r.Runs.Any(Junctions.IsMinorWay)), "Zufahrten zählen an Knoten als Arm");
    // Schleife an derselben Straße, ein Ende 25 m vor dem nächsten Knoten: mündet dort nur ein Fußweg, ist Platz für eine Einmündung; an einer
    // Kreuzung mit Straße nicht, dann endet sie am Fahrbahnrand statt auf der Straßenmitte
    foreach (string third in new[] { "footway", "residential" })
    {
        List<RoadEntry> l = [R("a", "tertiary", N(1), N(2), [0, 0, 0], [200, 0, 0]), R("b", "tertiary", N(2), N(3), [200, 0, 0], [400, 0, 0]), R("c", third, N(2), N(4), [200, 0, 0], [200, 0, 80])];
        Driveways.Join(new IntermediateFile { Driveways = [D(9, [175, 0], [175, 30], [80, 30], [80, 0])] }, l, cfg.Resolve, (_, _) => 0f);
        var loop = l.Single(Driveways.Is); bool foot = third == "footway";
        Check(loop.End!.Kind == "node" && loop.Start!.Kind == (foot ? "node" : "trimmed") && (foot ? loop.Points[0][2] == 0 : loop.Points[0][2] > 2), $"Schleife neben {third}: {loop.Start.Kind}, Ende bei {loop.Points[0][2]:0.0} m");
    }
    Driveways.Join(input, roads = [R("w", "secondary", N(1), N(2), [-300, 0, 0], [0, 0, 0]), R("e", "secondary", N(2), N(3), [0, 0, 0], [300, 0, 0]), R("s", "residential", N(2), N(4), [0, 0, 0], [0, 0, 150])], cfg.Resolve, (_, _) => 0f);
    // Anschlussbogen: beginnt am Prefab-Knoten in dessen Richtung und endet auf der alten Linie
    var d = Of(1)!; var end = d.Points[^1];
    Check(Driveways.Lead(d, true, new Vector3(-96, 0, 9), Vector3.Normalize(new Vector3(0.5f, 0, 1))), "kein Anschlussbogen");
    Check(Math.Abs(d.Points[0][0] + 96) < 0.01 && d.Points[^1] == end || Math.Abs(d.Points[^1][2] - end[2]) < 0.01, "Bogen muss am Knoten beginnen und die Zufahrt behalten");
    Check(d.Points[1][0] > -96 && d.Runs[^1].To == d.Points.Count - 1, $"Bogen läuft zuerst in Knotenrichtung ({d.Points[1][0]:0.0})");
}


static void NarrowArms()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, string hw, string role, EndInfo a, EndInfo b, params double[][] pts) => new()
    {
        Id = id, Role = role, Start = a, End = b, Points = [.. pts], LengthM = 0,
        Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = role }],
    };
    // Einmündung nur als kurzes Sichtstück, Zufahrt gegenüber: beide Seitenarme schmal, kleine Kreuzung
    List<RoadEntry> Build(double len) =>
    [
        R("w", "secondary", "core", N(1), N(2), [-300, 0, 0], [0, 0, 0]), R("e", "secondary", "core", N(2), N(3), [0, 0, 0], [300, 0, 0]),
        R("s", "residential", "visible", N(2), new EndInfo { Kind = "cut" }, [0, 0, 0], [0, 0, len]),
    ];
    var input = new IntermediateFile { Driveways = [new DrivewayEntry { OsmWay = 2, Points = [[20, 0], [20, -50]] }] };
    foreach (var (len, small) in new[] { (40.0, true), (250.0, true), (41.0, false) })
    {
        var roads = Build(len);
        if (!small) roads[2].Runs[0].Lanes = 2;        // mit Spurangabe bleibt die Breite
        Driveways.Join(input, roads, cfg.Resolve, (_, _) => 0f);
        var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []);
        var p = plans.Single(q => q.OsmNode == 2);
        Check(p.Def == (small ? Junctions.XMINIM : Junctions.XR1), $"Sichtstück {len} m: Prefab {p.Def.Prefab.Unit}");
        Check((cfg.Resolve(roads.Single(r => r.Id == "s").Runs[0]).RoadType == "ger4") == small, $"Sichtstück {len} m: Breite");
    }
    // Gabelung dreier Zufahrten, zwei biegen gleich dahinter ab: über 40 m liegt kein Paar gegenüber, auf den ersten Metern schon
    foreach (bool drive in new[] { true, false })
    {
        long n = drive ? -8_000_000_000_001 : 77; EndInfo At() => new() { Kind = "node", OsmNode = n };
        List<RoadEntry> fork = [R("driveway1", "service", "visible", At(), N(11), [0, 0, 0], [-10, 0, 0], [-14, 0, -60]), R("driveway2", "service", "visible", At(), N(12), [0, 0, 0], [10, 0, 0], [14, 0, -60]), R("driveway3", "service", "visible", At(), N(13), [0, 0, 0], [0, 0, -60])];
        foreach (var r in fork) r.Runs[0].FieldArm = true;
        var said = new List<string>();
        Check(Junctions.Find(fork, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, said) is [{ Arms.Length: 3 } f] && f.Def == Junctions.TMM, $"Gabelung an Knoten {n} ohne Prefab {string.Join("|", said)}");
    }
    // zwei Einmündungen, 22 m durch ein Sichtstück verbunden: Nebenstraßen schmal, bis zur nächsten Kreuzung; Landstraße und lange Verbindungen nicht
    foreach (var (gap, hw, count) in new[] { (22.0, "residential", 1), (60.0, "residential", 0), (22.0, "tertiary", 0) })
    {
        List<RoadEntry> t = [NodeRoad("m1", "primary", "visible", 1, 3, [0, 0, 0], [-200, 0, 0]), NodeRoad("m2", "primary", "visible", 1, 4, [0, 0, 0], [200, 0, 0]), NodeRoad("l", hw, "visible", 1, 2, [0, 0, 0], [0, 0, gap]),
            NodeRoad("s1", "residential", "visible", 2, 5, [0, 0, gap], [-100, 0, gap]), NodeRoad("s1b", "residential", "visible", 5, 6, [-100, 0, gap], [-200, 0, gap]), NodeRoad("s2", "residential", "visible", 2, 7, [0, 0, gap], [100, 0, gap])];
        int nl = Driveways.NarrowLinks(t);
        Check(nl == count && string.Join(",", t.Where(r => r.Runs[0].Narrow).Select(r => r.Id)) == (count > 0 ? "l,s1,s1b,s2" : ""), $"{gap} m {hw}: {nl}, {string.Join(",", t.Where(r => r.Runs[0].Narrow).Select(r => r.Id))}");
    }
    // zwei Zufahrten 8 m versetzt gegenüber: die zweite wird vierter Arm der ersten Einmündung; auf derselben Seite nicht
    foreach (int z in new[] { -50, 50 })
    {
        List<RoadEntry> roads = [R("w", "residential", "core", N(1), N(2), [-300, 0, 0], [300, 0, 0])];
        var two = new IntermediateFile { Driveways = [new DrivewayEntry { OsmWay = 3, Points = [[8, 0], [-40, z * 0.7]] }, new DrivewayEntry { OsmWay = 4, Points = [[0, 0], [0, 50]] }] };   // die schräge zuerst: allein zu spitz
        Driveways.Join(two, roads, cfg.Resolve, (_, _) => 0f);
        var ps = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []);
        Check(z < 0 ? ps is [{ Arms.Length: 4 } x] && x.Def == Junctions.XMINIM && Driveways.Merged == 1 : ps is [{ Arms.Length: 3 }], $"zweite Zufahrt nach z {z}: {string.Join(", ", ps.Select(p => p.Def.Prefab.Unit))}, {Driveways.Merged}");
    }
    // Landstraße, Schotterweg und gegenüber Service-Weg (ger4): schmale Seitenarme, asphaltierter Feldweg (ger3): breite; dessen Gelände beginnt am Modellrand (5 m, 1 m hinter Width/2)
    foreach (var (way, def) in new[] { ("service", Junctions.XMINIM), ("track", Junctions.XDIRT) })
    {
        var t = Build(100)[..2]; t.Add(R("n", "track", "visible", N(2), N(4), [0, 0, 0], [0, 0, -100])); t.Add(R("s", way, "visible", N(2), N(5), [0, 0, 0], [0, 0, 100]));
        t[2].Runs[0].Surface = "gravel"; t[3].Runs[0].Surface = "asphalt"; if (way == "track") t[3].Runs[0].Width = 6; Junctions.PrepareFieldTees(t, []); Junctions.DirtThroughTees(t);
        var w = new List<string>(); var p = Junctions.Find(t, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, w).SingleOrDefault(q => q.OsmNode == 2);
        Check(p is not null, $"{way}: {string.Join(" | ", w)}"); if (p is null) continue;
        Check(p.Def == def, $"{way}: Prefab {p.Def.Prefab.Unit}");
        Check(p.NoLines == false, "Landstraße gilt als Weg ohne Markierung");
        if (way == "track") Check(cfg.Resolve(t[3].Runs[0]) is { RoadType: "ger3", Width: 8 } && Junctions.WideArm(def, 0), "Breite des asphaltierten Feldwegs");
    }
    // drei Feld-/Service-Wege: ohne Markierung; die Variante no_lines haben nur ch_4203b und ger_14006
    List<RoadEntry> minor = [R("a", "track", "visible", N(1), N(2), [-100, 0, 0], [0, 0, 0]), R("b", "track", "visible", N(2), N(3), [0, 0, 0], [100, 0, 0]), R("c", "service", "visible", N(2), N(4), [0, 0, 0], [0, 0, 100]), R("d", "service", "visible", N(2), N(5), [0, 0, 0], [0, 0, -100])];
    foreach (var m in minor) m.Runs[0].Surface = "asphalt";
    var pm = Junctions.Find(minor, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 2);
    Check(pm.Def == Junctions.XMM && pm.NoLines && Junctions.Plain(pm.Def.Prefab).Variant == "no_lines" && Junctions.Plain(Junctions.MinimTrans).Variant == "no_lines"
          && Junctions.Plain(Junctions.TMM.Prefab).Variant == "clean", $"{pm.Def.Prefab.Unit}, ohne Markierung {pm.NoLines}");
    // der Übergang breit → schmal gehört an Landstraßen-Arme, nicht an die schmalen Seitenarme
    Check(Junctions.WideArm(Junctions.XR1, 0) && Junctions.WideArm(Junctions.TR1, 1) && !Junctions.WideArm(Junctions.XMINIM, 0)
          && Junctions.WideArm(Junctions.XMINIM, 1) && !Junctions.WideArm(Junctions.TMM, 1), "breite Arme falsch erkannt");
}


static void DirtThroughTee()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    // Service-Weg geht in einen Schotterweg über, ein zweiter zweigt ab: alles schmal; durchgehende Wohnstraße: nur der Seitenarm
    foreach (var (hw, want, trans) in new[] { ("service", Junctions.TMM, Junctions.CrossTransMinim), ("residential", Junctions.TMINIM, null) })
    {
        List<RoadEntry> l = [NodeRoad("a", hw, "visible", 1, 2, [0, 0, 0], [100, 0, 0]), NodeRoad("b", "service", "visible", 1, 3, [0, 0, 0], [0, 0, 100]), NodeRoad("d", "track", "visible", 1, 4, [0, 0, 0], [-100, 0, 0])];
        Junctions.PrepareFieldTees(l, []); Check(Junctions.DirtThroughTees(l) == 1, $"{hw}: nicht erkannt");
        var plan = Junctions.Find(l, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single();
        Check(plan.Def == want && (trans is null || Junctions.GravelTransition(plan.Def, 1)?.T == trans && Junctions.GravelTransition(plan.Def, 2)?.T == trans), $"{hw}: {plan.Def.Prefab.Unit}");
        Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.DirtThroughTees([]);
    }
    RunEntry U(int a, int b, string hw, string? surface = null) => new() { From = a, To = b, Highway = hw, Surface = surface, Width = surface == "asphalt" ? 6 : null, Role = "visible" };
    RoadEntry R(string id, EndInfo a, EndInfo b, List<double[]> pts, params RunEntry[] runs) => new() { Id = id, Role = "visible", Start = a, End = b, Points = pts, Runs = [.. runs] };
    // Osten: 22 m track ohne surface, dann Wohnstraße; Westen: Schotterweg; Nordwesten: breiter asphaltierter Feldweg
    List<RoadEntry> Build(double gap, string? surface = null) =>
    [
        R("e", N(1), N(2), [[0, 0, 0], [gap, 0, 0], [300, 0, 0]], U(0, 1, "track", surface), U(1, 2, "residential")),
        R("w", N(1), N(3), [[0, 0, 0], [-20, 0, 0], [-300, 0, 0]], U(0, 2, "track")),
        R("n", N(4), N(1), [[-90, 0, -100], [-15, 0, -16], [0, 0, 0]], U(0, 2, "track", "asphalt")),
    ];
    var roads = Build(22);
    Check(Junctions.PaveGaps(roads) == 1 && roads[0].Runs[0].Highway == "residential", "kurzes Stück zwischen Asphalt nicht als Straße übernommen");
    Check(Junctions.PaveGaps(Build(100)) == 0 && Junctions.PaveGaps(Build(22, "gravel")) == 0, "langes Stück oder Schotter laut OSM darf nicht befestigt werden");
    Junctions.PrepareFieldTees(roads, []);
    Check(Junctions.DirtThroughTees(roads) == 1 && Junctions.FieldArms.Contains(roads[1]), "Schotterweg geradeaus nicht erkannt");
    var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 1);
    Check(p.Def == Junctions.TENTER && p.Arms.Take(2).Select(a => a.Road.Id).Order().SequenceEqual(["e", "w"]) && p.Arms[2].Road.Id == "n",
          $"Prefab {p.Def.Prefab.Unit}, Arme {string.Join(",", p.Arms.Select(a => a.Road.Id))}");
}


static void SurfaceChangeOnRoad()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    using var src = FakePrefabs(
        (Junctions.CrossTrans, [(new(0, 0, 2.91f), -Vector3.UnitZ), (new(0, 0, -7.09f), Vector3.UnitZ)]),
        (Junctions.CrossTransMinim, [(Vector3.Zero, -Vector3.UnitZ), (new(0, 0, -5), Vector3.UnitZ)]));
    string Type(RunEntry x) => cfg.Resolve(x).RoadType;
    // Straße nach Osten, ab x = 100 Schotter; kink: Schotter biegt nach Norden ab
    List<RoadEntry> Build(bool kink, bool bridge = false)
    {
        var r = new RoadEntry
        {
            Id = "r", Role = "visible", Start = new() { Kind = "node", OsmNode = 1 }, End = new() { Kind = "node", OsmNode = 2 },
            Points = [[0, 0, 0], [80, 0, 0], [90, 0, 0], [100, 0, 0], kink ? [100, 0, -100] : [200, 0, 0]],
            Runs = [new RunEntry { From = 0, To = 1, Highway = "unclassified", Role = "visible" },
                    new RunEntry { From = 1, To = 2, Highway = "unclassified", Role = "visible", Bridge = bridge },
                    new RunEntry { From = 2, To = 3, Highway = "unclassified", Role = "visible" },
                    new RunEntry { From = 3, To = 4, Highway = "track", Surface = "gravel", Role = "visible" }],
        };
        return [r];
    }
    foreach (bool kink in new[] { false, true })
    {
        Junctions.Reset(); Junctions.DirtCrossings.Clear(); Junctions.DirtSides.Clear();
        Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
        var roads = Build(kink); var plans = new List<Junctions.Plan>();
        var (n, skipped) = Junctions.SurfaceChanges(roads, plans, Type, src);
        Check(n == 1 && skipped.Count == 0 && roads.Count == 2 && plans.Count == 1, $"{n} Übergänge, {string.Join(", ", skipped)}");
        var p = plans[0];
        Check(p.Def.Prefab == Junctions.CrossTrans && Type(p.Arms[0].Road.Runs[0]) == "ger1" && p.Arms[1].Road.Runs.All(Junctions.IsDirtTrack), "Seiten vertauscht");
        // Asphaltseite auf der Straßenlinie, Schotterseite weiter östlich
        Check(MathF.Abs(p.NodePos[1].Z) < 0.1f && MathF.Abs(p.NodePos[0].Z) < 0.1f && p.NodePos[0].X - p.NodePos[1].X > 9.9f, $"Lage {p.NodePos[1]} → {p.NodePos[0]}");
        Check(kink ? MathF.Abs(p.NodePos[0].X - 100) < 0.1f : MathF.Abs((p.NodePos[0].X + p.NodePos[1].X) / 2 - 100) < 0.1f, $"Mitte {p.NodePos[0].X}");
    }
    // Brücke dicht davor, Nachbarstraße im Bogen: Straße bleibt unverändert
    foreach (bool bridge in new[] { true, false })
    {
        Junctions.Reset();
        var roads = Build(!bridge, bridge); var plans = new List<Junctions.Plan>();
        if (!bridge) roads.Add(new RoadEntry { Id = "n", Role = "core", Points = [[109, 0, 50], [109, 0, -150]], Runs = [new RunEntry { From = 0, To = 1, Highway = "secondary", Role = "core" }] });
        var before = roads[0].Points.Select(q => string.Join(",", q)).ToList();
        var (n, skipped) = Junctions.SurfaceChanges(roads, plans, Type, src);
        Check(n == 0 && skipped.Count == 1 && plans.Count == 0 && roads.Count == (bridge ? 1 : 2) && roads[0].Points.Select(q => string.Join(",", q)).SequenceEqual(before)
              && roads[0].End!.OsmNode == 2 && !Junctions.Fixed.Contains(roads[0]), $"Straße verändert: {n}, {string.Join(", ", skipped)}");
    }
    Junctions.Reset();
}

static void DirtCrossingSmall()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, long far, double x, double z, string hw, string? surface = null) => new()
    {
        Id = id, Role = "visible", Start = N(1), End = N(far), Points = [[0, 0, 0], [x, 0, z]],
        Runs = [new RunEntry { From = 0, To = 1, Highway = hw, Surface = surface, Width = surface == "asphalt" ? 6 : null, Role = "visible" }],
    };
    // breiter asphaltierter Feldweg leicht geknickt durchgehend, Schotterweg und Service-Weg genau gegenüber (gerader als das Asphaltpaar)
    List<RoadEntry> Build(double gravelZ) =>
        [R("a", 2, 100, 5, "track", "asphalt"), R("b", 3, -100, 5, "track", "asphalt"), R("g", 4, 0, gravelZ, "track", "gravel"), R("s", 5, 0, -100, "service")];
    var roads = Build(100);
    Junctions.PrepareFieldTees(roads, []); Junctions.DirtThroughTees(roads);
    Check(Junctions.DirtCrossings.Contains(1) && Junctions.FieldArms.Contains(roads[2]), "Kreuzung mit Schotterweg nicht erkannt");
    var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 1);
    Check(p.Def == Junctions.XMINIM && p.Arms.Take(2).Select(a => a.Road.Id).Order().SequenceEqual(["a", "b"]), $"{p.Def.Prefab.Unit}, durchgehend {p.Arms[0].Road.Id}/{p.Arms[1].Road.Id}");
    // nur ein befestigter Arm: asphaltierter Feldweg (ger3) am breiten Arm
    List<RoadEntry> one = [R("a", 2, 100, 5, "track", "asphalt"), R("b", 3, -100, 5, "track"), R("g", 4, 0, 100, "track", "gravel"), R("s", 5, 0, -100, "track")];
    Junctions.PrepareFieldTees(one, []); Junctions.DirtThroughTees(one);
    var po = Junctions.Find(one, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 1);
    Check(po.Def == Junctions.XMINIM && po.Arms.Take(2).Any(a => a.Road.Id == "a") && cfg.Resolve(one[0].Runs[0]).RoadType == "ger3" && cfg.Resolve(one[1].Runs[0]).RoadType == "blke27", $"drei Schotterwege, ein Asphaltweg: {po.Def.Prefab.Unit}");
    var shorty = Build(20);
    Junctions.PrepareFieldTees(shorty, []); Junctions.DirtThroughTees(shorty);
    Check(Junctions.DirtCrossings.Count == 0, "zu kurzer Schotterweg darf nicht zählen");
}


// Ersatz für Prefab-Dateien: nur Knoten (Lage, Richtung ins Prefab), an den Modellen des Spiels gemessen
static Interchanges.PpdSource FakePrefabs(params (Interchanges.PrefabDef Def, (Vector3 P, Vector3 D)[] Nodes)[] list)
{
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-test-" + Guid.NewGuid().ToString("N"));
    foreach (var (def, nodes) in list)
    {
        var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
        foreach (var (p, d) in nodes) ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = p, Direction = d });
        var file = Path.Combine(dir, def.PpdPath.TrimStart('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        ppd.Save(file);
    }
    return new Interchanges.PpdSource(dir, null);
}

static (List<RoadEntry> Roads, List<Junctions.Plan> Plans) GravelPond(double link, MappingConfig cfg, bool steep = false)
{
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, string hw, EndInfo a, EndInfo b, params double[][] pts) => new()
    {
        Id = id, Role = "visible", Start = a, End = b, Points = [.. pts], Closed = a.OsmNode == b.OsmNode,
        Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = "visible" }],
    };
    // Service-Weg längs x durch Knoten 1, Schotterweg nach Süden zu Knoten 2, dort Runde um einen Teich
    var roads = new List<RoadEntry>
    {
        R("w", "service", N(3), N(1), [-300, 0, 0], [0, 0, 0]), R("e", "service", N(1), N(4), [0, 0, 0], [200, 0, 0]),
        R("g", "track", N(1), N(2), [0, 0, 0], [0, 0, link]),
        R("loop", "track", N(2), N(2), [0, 0, link], [-15, 0, link + 25], [-25, 0, link + 70], [-90, 0, link + 70], [-90, 0, link], [-25, 0, link - 8], [0, 0, link]),
    };
    if (steep) { roads[3].Points[1] = [0, 0, link + 40]; roads[3].Points[^2] = [-40, 0, link - 40]; }     // zweiter Weg unter 45°
    Junctions.Reset();
    Junctions.PrepareFieldTees(roads, []); Junctions.PrepareGravelForks(roads); Junctions.DirtThroughTees(roads);
    return (roads, Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []));
}

static void ParkRoadBetweenHouses()
{
    // Zufahrt nach Süden über einen Parkplatz (x −30…30, z 10…90), dort zwischen zwei Häusern hindurch, die näher beieinander stehen, als
    // Fahrbahn und Abstand brauchen: Sie liegt danach in der Mitte zwischen ihnen
    foreach (var (west, east) in new[] { (-3.5, 5.5), (-2.5, 2.5) })
    {
        var road = MakeRoad("s", [[0, 0, 0], [0, 0, 50], [0, 0, 100]], new RunEntry { From = 0, To = 2, Highway = "service", Role = "connector" });
        var lot = new CarParkEntry { OsmWay = 5, Points = [[-30, 10], [30, 10], [30, 90], [-30, 90], [-30, 10]] };
        var houses = new List<BuildingEntry> { new() { Osm = "w1", Center = [west - 10, 50], Length = 20, Width = 60, Angle = 0 }, new() { Osm = "w2", Center = [east + 10, 50], Length = 20, Width = 60, Angle = 0 } };
        Check(CarParks.MarkParkRoads([road], [lot], houses) == 1, "Zufahrt nicht als Parkplatz-Zufahrt erkannt");
        double x = road.Points.MinBy(p => Math.Abs(p[2] - 50))![0];
        Check(Math.Abs(x - (west + east) / 2) < 0.25, $"Häuser bei {west}/{east}: Zufahrt bei x {x:0.00}");
        Check(road.Points[0][0] == 0 && road.Points[^1][0] == 0, "Enden verschoben");
    }
}

static void ServiceLoop()
{
    // Zufahrt nach Osten, an ihrem Ende eine Runde über den Hof (beide Enden an derselben Kreuzung): zwei Arme, jeder an seinem Knoten
    var cfg = MappingConfig.Load(ShippedMapping());
    using var src = FakePrefabs((Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)]));
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, long a, long b, params double[][] pts) => new()
    {
        Id = id, Role = "connector", Start = N(a), End = N(b), Points = [.. pts], Closed = a == b, Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = "service", Role = "connector" }],
    };
    var roads = new List<RoadEntry>
    {
        R("access", 1, 2, [40, 0, 0], [0, 0, 0]),
        R("loop", 2, 2, [0, 0, 0], [0, 0, -10], [-86, 0, -10], [-99, 0, -3], [-100, 0, 12], [-91, 0, 26], [-72, 0, 34], [-54, 0, 38], [-28, 0, 38], [3, 0, 35], [0, 0, 0]),
    };
    Junctions.Reset(); Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
    Junctions.PrepareFieldTees(roads, []); Junctions.PrepareGravelForks(roads); Junctions.DirtThroughTees(roads);
    var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 2);
    Check(roads.Count == 3 && p.Def == Junctions.TMM && p.Arms.All(a => roads.Contains(a.Road)) && p.Arms.Select(a => a.Road).Distinct().Count() == 3, $"{roads.Count} Straßen: {string.Join(" ", p.Arms.Select(a => a.Road.Id))}");
    Check(Junctions.Prepare(p, src, out var why), why ?? "?");
    for (int i = 0; i < 3; i++)
    {
        var r = p.Arms[i].Road; var n = p.NodePos[p.NodeOf[i]]; var e = Junctions.StartsAt(r, p.Anchor) ? r.Points[0] : r.Points[^1];
        Check(Math.Abs(e[0] - n.X) < 0.01 && Math.Abs(e[2] - n.Z) < 0.01 && Vector2.Dot(p.Arms[i].Away, new(-p.Inward[p.NodeOf[i]].X, -p.Inward[p.NodeOf[i]].Z)) > 0.9f, $"{r.Id} endet bei {e[0]:0.0}/{e[2]:0.0}, Knoten {n}");
    }
}

static void GravelForkChain()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    using var src = FakePrefabs(
        (Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)]),
        (Junctions.GravelT.Prefab, [(new(0, 0, -7.5f), Vector3.UnitZ), (new(0, 0, 7.5f), -Vector3.UnitZ), (new(-7.5f, 0, 0), Vector3.UnitX)]),
        (Junctions.CrossTransMinim, [(Vector3.Zero, -Vector3.UnitZ), (new(0, 0, -5), Vector3.UnitZ)]));
    foreach (var (link, chained) in new[] { (22.0, true), (60.0, false) })
    {
        Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);          // keine Häuser, kein Gewässer
        var (roads, plans) = GravelPond(link, cfg);
        Check(roads.Count == 5 && roads.All(r => !r.Closed) && Junctions.GravelForks.SetEquals([2]) && Junctions.DirtSides.SetEquals([1]), "Runde nicht geteilt oder Knoten nicht erkannt");
        var a = plans.Single(p => p.OsmNode == 1); var b = plans.Single(p => p.OsmNode == 2);
        Check(a.Def == Junctions.TMM && a.Arms[2].Road.Id == "g" && b.Def == Junctions.GravelT, $"{a.Def.Prefab.Unit}, {b.Def.Prefab.Unit}");
        Check(Junctions.Prepare(a, src, out var why) && Junctions.Prepare(b, src, out why), why ?? "?");
        Check(b.SnapArm >= 0 == chained && (b.SnapTrans is not null) == chained, $"{link} m: direkt verbunden {b.SnapArm >= 0}, Übergang {b.SnapTrans?.Unit}");
        var mid = (b.NodePos[0] + b.NodePos[1]) / 2;
        Check(Vector2.Distance(new(mid.X, mid.Z), new(0, (float)link)) < 2.5f, $"{link} m: Gabelung bei {mid}");
        if (!chained) continue;
        // zwischen den Knoten beider Prefabs genau die Länge des Übergangs, in einer Linie
        Vector3 pa = a.NodePos[a.NodeOf[2]], pb = b.NodePos[b.NodeOf[b.SnapArm]], ia = a.Inward[a.NodeOf[2]], ib = b.Inward[b.NodeOf[b.SnapArm]];
        Check(MathF.Abs(Vector3.Distance(pa, pb) - 5) < 0.02f && Vector3.Dot(Vector3.Normalize(pb - pa), -ia) > 0.999f && Vector3.Dot(ia, ib) < -0.999f, $"Übergang passt nicht zwischen {pa} und {pb}");
        Check(b.Origin != b.NodeOf[b.SnapArm] && Junctions.Dropped.Contains(roads.Single(r => r.Id == "g")), "Weg dazwischen muss entfallen, Ursprung an einem anderen Arm");
    }
    // zweiter Weg unter 45° am Ufer entlang: der senkrechte Prefab-Arm läge im Teich – nur ohne Teich eine Gabelung
    foreach (bool pond in new[] { false, true })
    {
        var water = new WaterEntry { Outer = [[-4, 21], [-12, 13], [-40, 13], [-40, 50], [-4, 50]] };
        Driveways.Join(new IntermediateFile { Water = pond ? [water] : [] }, [], cfg.Resolve, (_, _) => 0f);
        var (_, plans) = GravelPond(22, cfg, steep: true);
        Check(Junctions.Prepare(plans.Single(p => p.OsmNode == 1), src, out _), "Einmündung am Service-Weg");
        bool ok = Junctions.Prepare(plans.Single(p => p.OsmNode == 2), src, out var reason);
        Check(ok != pond && (ok || reason!.Contains("Gewässer")), $"Teich {pond}: gesetzt {ok}, {reason}");
    }
    Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
    Junctions.Reset(); Junctions.GravelForks.Clear(); Junctions.DirtSides.Clear();
    foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "osm2ets-test-*")) Directory.Delete(d, true);
}

static void GravelArms()
{
    string? T(Junctions.Def d, ushort node) => Junctions.GravelTransition(d, node)?.T.Unit;
    Check(T(Junctions.TMM, 0) == "ch_4202a" && T(Junctions.TMINIM, 0) == "ch_4202a" && T(Junctions.TMINIM, 1) == "2y01o" && T(Junctions.TR1, 0) == "2y01o"
          && T(Junctions.FieldT!, 0) is null && T(Junctions.FieldT!, 1) == "2y01o" && T(Junctions.GravelT, 2) is null, "falscher Übergang Schotter → Asphalt");
    var cfg = MappingConfig.Load(ShippedMapping());
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    RoadEntry R(string id, long a, long b, double[][] pts, params RunEntry[] runs) => new() { Id = id, Role = "visible", Start = N(a), End = N(b), Points = [.. pts], Runs = [.. runs] };
    RunEntry U(int a, int b, string? surface) => new() { From = a, To = b, Highway = "track", Surface = surface, Width = surface is null ? null : 6, Role = "visible" };
    // drei breite asphaltierte Feldwege; einer davon ist am anderen Ende Schotter und dort Arm einer Feldweg-Einmündung
    var s = R("s", 1, 4, [[0, 0, 0], [0, 0, 60], [0, 0, 160]], U(0, 1, "asphalt"), U(1, 2, null));
    var roads = new List<RoadEntry> { R("w", 2, 1, [[-100, 0, 0], [0, 0, 0]], U(0, 1, "asphalt")), R("e", 1, 3, [[0, 0, 0], [100, 0, 0]], U(0, 1, "asphalt")), s };
    Junctions.Reset(); Junctions.GravelForks.Clear(); Junctions.DirtSides.Clear(); Junctions.DirtThrough.Clear(); Junctions.DirtCrossings.Clear();
    Junctions.FieldArms.Clear(); Junctions.FieldArms.Add(s);
    Check(!Junctions.FieldArmAt(s, true) && Junctions.FieldArmAt(s, false), "Feldweg-Arm gilt nur am Ende aus Schotter");
    var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 1);
    Check(p.Def == Junctions.TENTER, $"drei asphaltierte Feldwege: {p.Def.Prefab.Unit}");
    Junctions.FieldArms.Clear();
    // Seitenarm der Einmündung in die 2+1-Straße ist breit: lange Zufahrt schmal mit Übergang, kurze und Parkplatz ganz breit
    Check(Junctions.WideArm(Junctions.T21L, 1) && !Junctions.WideArm(Junctions.T21L, 0) && Junctions.WideArm(Junctions.UNTR, 2), "breiter Seitenarm nicht erkannt");
    foreach (var (len, service, wide) in new (double, string?, bool)[] { (200, null, false), (50, null, true), (200, "parking_entry", true) })
    {
        RoadEntry M(string id, double[][] pts, RunEntry run, long a, long b) { var r = MakeRoad(id, pts, run); r.Start = TNode(a); r.End = TNode(b); return r; }
        RunEntry Three(int f, int b) { var x = TRun(0, 1, f, b); x.Lanes = 3; return x; }
        var side = M("n", [[0, 0, 0], [0, 0, -len]], new RunEntry { From = 0, To = 1, Highway = "service", Service = service, Role = "visible" }, 1, 7);
        var net = new List<RoadEntry> { M("w", [[-300, 0, 0], [0, 0, 0]], Three(2, 1), 5, 1), M("e", [[0, 0, 0], [300, 0, 0]], Three(2, 1), 1, 6), side };
        Junctions.Reset(); Junctions.Plain21.Clear();
        var q = Junctions.Find(net, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(x => x.OsmNode == 1);
        Check((q.Def == Junctions.T21L || q.Def == Junctions.T21R) && side.Runs[0].Width is not null == wide, $"Zufahrt {len} m {service}: {q.Def.Prefab.Unit}, Breite {side.Runs[0].Width}");
    }
}

static void GravelLeadHugsLine()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
    // Weg läuft unter 30° zur Achse weg, der Prefab-Arm steht senkrecht dazu
    RoadEntry Track() => new()
    {
        Id = "t", Role = "visible", Start = new EndInfo { Kind = "node", OsmNode = 1 }, End = new EndInfo { Kind = "cut" }, Points = [[0, 0, 0], [87, 0, 50]],
        Runs = [new RunEntry { From = 0, To = 1, Highway = "track", Role = "visible" }],
    };
    var t = Track(); var node = new Vector3(0, 0, 7.5f);
    Check(Driveways.Lead(t, true, node, Vector3.UnitZ, Junctions.GravelRadius) && t.Runs[^1].To == t.Points.Count - 1, "kein Anschlussbogen");
    float Off(double[] q) => MathF.Abs((float)(q[0] * 50 - q[2] * 87)) / MathF.Sqrt(50 * 50 + 87 * 87);
    double far = t.Points.Where(q => Off(q) > 0.5f).Max(q => q[0]);
    Check(t.Points[0][2] == 7.5 && t.Points[1][2] > 7.6 && far < 30, $"Weg erst bei x = {far:0} wieder auf seiner Linie");
    // kein Knick: je 4 m höchstens so viel Drehung wie bei 5 m Radius
    var dirs = t.Points.Zip(t.Points.Skip(1), (x, y) => Vector2.Normalize(new((float)(y[0] - x[0]), (float)(y[2] - x[2])))).ToList();
    Check(dirs[0].Y > 0.85f && dirs.Zip(dirs.Skip(1), Vector2.Dot).Min() > MathF.Cos(50 * MathF.PI / 180), $"Knick im Bogen ({dirs.Zip(dirs.Skip(1), Vector2.Dot).Min():0.00})");
    // daneben eine Straße: der Weg weicht aus, sein Ende am Prefab bleibt liegen
    var way = new RoadEntry { Id = "g", Role = "visible", Start = new EndInfo { Kind = "prefab" }, End = new EndInfo { Kind = "cut" }, Points = [.. Enumerable.Range(0, 31).Select(i => new[] { i * 5.0, 0, 8 })],
                              Runs = [new RunEntry { From = 0, To = 30, Highway = "track", Role = "visible" }] };
    var road = MakeRoad("r", [[-50, 0, 0], [200, 0, 0]], MakeRun(0, 1, "motorway"));
    MinorPush.Apply([road, way], run => (run.Highway == "motorway" ? 6 : 2.25f, 0), [], [], tracks: true);
    Check(way.Points[0][2] == 8 && way.Points[15][2] > 10 && way.Points[1][2] - 8 < 1, $"Ende {way.Points[0][2]:0.0}, 5 m dahinter {way.Points[1][2]:0.0}, Mitte {way.Points[15][2]:0.0}");
    // ein Pfad, der eine Straße an ihrem Ende fortsetzt (ohne gemeinsamen Knoten): bleibt an ihr, statt neben ihr zu enden
    var on = new RoadEntry { Id = "p", Role = "visible", Start = new EndInfo { Kind = "cut" }, End = new EndInfo { Kind = "cut" }, Points = [.. Enumerable.Range(0, 11).Select(i => new[] { 200 + i * 5.0, 0, i * 0.4 })],
                             Runs = [new RunEntry { From = 0, To = 10, Highway = "path", Role = "visible" }] };
    var end = MakeRoad("e", [[100, 0, 0], [200, 0, 0]], MakeRun(0, 1, "residential"));
    MinorPush.Apply([end, on], run => (2.25f, 0), [], [], tracks: true);
    Check(on.Points.Select((p, i) => Math.Abs(p[2] - i * 0.4)).Max() < 0.1, $"Pfad am Straßenende verschoben: {on.Points[0][2]:0.0}");
}

// ---------------------------------------------------------------- Rastplätze

static void RestLanes()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    const float q = 0.70710678f;
    using var src = FakePrefabs(
        (RestAreas.SplitL.Prefab, [(new(-4.5f, 0, -15), Vector3.UnitZ), (new(3.414f, 0, -1.414f), new(-q, 0, -q)), (new(-4.5f, 0, 0), -Vector3.UnitZ)]),
        (RestAreas.SplitR.Prefab, [(new(-4.5f, 0, -15), Vector3.UnitZ), (new(-4.5f, 0, 0), -Vector3.UnitZ), (new(-11.096f, 0, -4.596f), new(q, 0, -q))]),
        (RestAreas.JoinR.Prefab, [(Vector3.Zero, -Vector3.UnitZ), (new(0, 0, -15), Vector3.UnitZ), (new(6.596f, 0, -4.596f), new(-q, 0, -q))]),
        (RestAreas.JoinL.Prefab, [(Vector3.Zero, -Vector3.UnitZ), (new(-7.914f, 0, -1.414f), new(q, 0, -q)), (new(0, 0, -15), Vector3.UnitZ)]),
        (RestAreas.Off.Prefab, [(Vector3.Zero, -Vector3.UnitZ), (new(0, 0, -8), Vector3.UnitZ)]),
        (RestAreas.On.Prefab, [(Vector3.Zero, -Vector3.UnitZ), (new(0, 0, -8), Vector3.UnitZ)]));
    // Rampe nach Osten (4 % Gefälle), Fahrgasse geradeaus, zweite Fahrgasse auf der Seite side (z: rechts der Fahrtrichtung > 0)
    const double g = -0.04;
    List<RoadEntry> Net(int side, bool on = true, bool access = false)
    {
        RoadEntry R(string id, string hw, bool oneway, long a, long b, params (double X, double Z)[] pts)
        {
            var r = MakeRoad(id, [.. pts.Select(p => new[] { p.X, 100 + g * p.X, p.Z })], new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Oneway = oneway, Role = "core" });
            r.Start = TNode(a); r.End = TNode(b); return r;
        }
        var l = new List<RoadEntry> { R("off", "motorway_link", true, 9, 1, (-200, 0), (-100, 0), (0, 0)), R("side", "service", true, 1, 2, (0, 0), (30, 30 * side), (130, 30 * side), (160, 0)) };
        if (access) { l.Add(R("m1", "service", true, 1, 5, (0, 0), (80, 0))); l.Add(R("m2", "service", true, 5, 2, (80, 0), (160, 0))); l.Add(R("access", "service", false, 5, 6, (80, 0), (80, -60 * side))); }
        else l.Add(R("main", "service", true, 1, 2, (0, 0), (80, 0), (160, 0)));
        if (on) l.Add(R("on", "motorway_link", true, 2, 8, (160, 0), (260, 0), (360, 0)));
        return l;
    }
    foreach (int side in new[] { 1, -1 })
    {
        Junctions.Reset();
        var roads = Net(side);
        Check(RestAreas.Prepare(roads) == 2 && RestAreas.Transitions.Count == 2 && roads.Count == 6, $"{RestAreas.Transitions.Count} Übergänge, {roads.Count} Straßen");
        Check(roads.Where(r => r.Runs[0].Highway == "service").All(r => cfg.Resolve(r.Runs[0]) is { RoadType: "ger10" } && r.Runs.All(x => x.Service == RestAreas.Lane)), "Fahrgasse nicht als ger10");
        // Ecke der zweiten Fahrgasse innen gerundet: nirgends außerhalb der OSM-Linie
        Check(roads.Single(r => r.Id == "side").Points.All(p => p[2] * side <= 30.01 && p[2] * side >= -0.01), "Ecke nach außen gerundet");
        var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Where(p => RestAreas.Is(p.Def)).ToList();
        string got = string.Join(" ", plans.OrderBy(p => p.Anchor.X).Select(p => p.Def.Prefab.Unit));
        Check(got == (side > 0 ? "mod_ger_10 mod_ger_13 mod_ger_11 mod_ger_9" : "mod_ger_10 mod_ger_14 ch_42039 mod_ger_9"), got);
        Check(plans.Where(p => RestAreas.IsFork(p.Def)).All(p => p.Arms[1].Road.Id == "main" && p.Arms[2].Road.Id == "side"), "Seitenast vertauscht");
        // Teilung setzen: Stammknoten auf der Rampe vor dem Knoten, Prefab neigt sich mit der Fahrgasse, Knoten auf ihrer Höhe
        foreach (var jp in plans) Junctions.PendingNodes.Add(jp.OsmNode);
        RestAreas.SetPlans(plans, src);
        var split = plans.Single(p => p.OsmNode == 1);
        Check(Junctions.Prepare(split, src, out var why), why ?? "?");
        Check(MathF.Abs(split.Slope.X - (float)g) < 0.005f && MathF.Abs(split.Slope.Y) < 0.005f, $"Gefälle {split.Slope}");
        Check(split.NodePos.All(p => MathF.Abs(p.Y - (100 + (float)g * p.X)) < 0.1f), "Knoten nicht auf der Fahrgasse");
        Check(split.NodePos[split.NodeOf[0]].X < 0 && split.NodePos[split.NodeOf[1]].X > 5 && split.NodePos[split.NodeOf[2]].Z * side > 0, "Gabel falsch herum");
    }
    // Zufahrt mit Gegenverkehr in die Fahrgasse: Einmündung auf ihrer Seite
    foreach (int side in new[] { 1, -1 })
    {
        Junctions.Reset();
        var roads = Net(side, access: true);
        Check(RestAreas.Prepare(roads) == 3 && RestAreas.Tees.SetEquals([5]), "Zufahrt nicht erkannt");
        var tee = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(p => p.OsmNode == 5);
        Check(tee.Def == (side > 0 ? RestAreas.TeeL : RestAreas.TeeR), tee.Def.Prefab.Unit);
        // 60 m befestigt: ganz in der Breite des Arms, ohne Verengung
        Check(roads.Single(r => r.Id == "access").Runs[0].Width == Junctions.T21SideWidth, "kurze Zufahrt bleibt schmal");
    }
    // Breite nur bis zum Schotter; eine lange befestigte Zufahrt bleibt schmal
    foreach (double z in new[] { 50.0, 150 })
    {
        var way = MakeRoad("w", [[0, 0, 0], [0, 0, z], [0, 0, z + 100]], new RunEntry { From = 0, To = 1, Highway = "service", Role = "visible" }, new RunEntry { From = 1, To = 2, Highway = "track", Surface = "gravel", Role = "visible" });
        Junctions.WidenPaved(way, true);
        Check(way.Runs[0].Width is not null == z < 100 && way.Runs[1].Width is null, $"Breite bei {z} m Asphalt: {way.Runs[0].Width}/{way.Runs[1].Width}");
    }
    // ohne Auffahrt kein Rastplatz
    var none = Net(1, on: false);
    Check(RestAreas.Prepare(none) == 0 && none.All(r => r.Runs[0].Service is null) && none.Count == 3, "Fahrgassen ohne Auffahrt erkannt");
    // quer höchstens 3,5 %, längs unverändert
    var plan = new Junctions.Plan { OsmNode = 1, Anchor = Vector3.Zero, Def = RestAreas.SplitR, Arms = [new(none[0], Vector2.UnitX), new(none[1], Vector2.UnitX), new(none[2], Vector2.UnitX)], NodeOf = [0, 1, 2] };
    var s = RestAreas.PlaneOf(plan, [Vector3.Zero, new(15, 0, 0), new(10, 0, 6)], [100, 100.6f, 101]);
    Check(MathF.Abs(s.X - 0.04f) < 1e-3f && MathF.Abs(s.Y - RestAreas.MaxCross) < 1e-3f, $"Ebene {s}");
    Junctions.Reset(); RestAreas.Prepare([]); RestAreas.SetPlans([], src);
    foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "osm2ets-test-*")) Directory.Delete(d, true);
}

static void RestLots()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var run = new RunEntry { From = 0, To = 4, Highway = "service", Service = RestAreas.Lane, Oneway = true, Role = "visible" };
    float Y(float x, float z) => 100 + 0.02f * x + 0.025f * z;                  // Hang: 2 % längs, 2,5 % quer
    var map = new Map(); var roads = new List<RoadEntry>(); var styles = new Dictionary<RoadEntry, ResolvedStyle[]>();
    var first = new Dictionary<RoadEntry, Road>(); var last = new Dictionary<RoadEntry, Road>();
    // zwei Fahrgassen nach Osten (Fahrbahn 5,5 m links bis 1 m rechts der Linie), dazwischen 33 m
    foreach (float z in new[] { 0f, 40f })
    {
        var r = MakeRoad($"l{z}", [.. Enumerable.Range(0, 5).Select(i => new double[] { i * 40, Y(i * 40, z), z })], run.Span(0, 4));
        var a = Road.Add(map, new(0, Y(0, z), z), new(40, Y(40, z), z), "ger10"); var b = a;
        for (int i = 2; i < 5; i++) b = b.Append(new(i * 40, Y(i * 40, z), z));
        roads.Add(r); first[r] = a; last[r] = b; styles[r] = [.. Enumerable.Repeat(cfg.Resolve(run), 4)];
    }
    int nx = 61, nz = 41;
    var grid = new TerrainGridEntry { Origin = [-50, -50], Cell = 5, Nx = nx, Nz = nz, Heights = [.. Enumerable.Range(0, nx * nz).Select(i => Y(-50 + 5 * (i % nx), -50 + 5 * (i / nx)))] };
    RestLotEntry Lot(long id, string? hgv, params (double X, double Z)[] p) => new() { OsmWay = id, Hgv = hgv, Points = [.. p.Append(p[0]).Select(v => new[] { v.X, v.Z })] };
    var input = new IntermediateFile
    {
        TerrainGrid = grid,
        RestAreas = [new RestAreaEntry { OsmWay = 1, Points = [[-10, -30], [170, -30], [170, 60], [-10, 60], [-10, -30]],
            Parking = [Lot(11, "designated", (40, 3), (120, 3), (120, 33), (40, 33)), Lot(12, null, (20, 42), (60, 42), (60, 49), (20, 49)), Lot(13, null, (80, 41.5), (140, 41.5), (140, 44.5), (80, 44.5))],
            Furniture = [new RestItemEntry { OsmNode = 5, Kind = "picnic_table", Position = [40, 49.5] }, new RestItemEntry { OsmNode = 6, Kind = "bench", Position = [10, 52] }] }],
    };
    try
    {
        var w = new List<string>();
        Check(RestParking.Plan(map, input, roads, styles, first, last, w) == 3 && RestParking.Lots.SetEquals([11, 12, 13]), string.Join(" | ", w));
        var hooks = map.MapItems.Values.OfType<Hookup>().ToList(); var curves = map.MapItems.Values.OfType<Curve>().ToList();
        Vector2 P(INode n) => new(n.Position.X, n.Position.Z);
        Vector2 F(INode n) { var v = Vector3.Transform(-Vector3.UnitZ, n.Rotation); return Vector2.Normalize(new(v.X, v.Z)); }
        bool OnGround(INode n) => MathF.Abs(n.Position.Y - (Y(n.Position.X, n.Position.Z) - RestParking.Sink)) < 0.12f;
        bool AtLane(INode n) => MathF.Abs(n.Position.Y - (Y(n.Position.X, 40) - RestParking.Sink)) < 0.02f;       // neben nur einer Fahrgasse: quer waagrecht
        // Lkw schräg: links der Fahrgasse bei z = 40 hinein, 45° zur ihr, vorwärts hinaus; mindestens zwei Plätze je Block frei
        var angled = curves.Where(c => c.Subcurves[0].Model.ToString() == RestParking.TruckCurve).ToList();
        var trucks = hooks.Where(h => h.Name == RestParking.TruckPool).ToList(); var wide = trucks.Where(h => h.Node.Position.Z < 36).ToList();
        int stalls = angled.Sum(c => (int)MathF.Round(Vector2.Distance(P(c.Node), P(c.ForwardNode)) / RestParking.TruckW) - 2);
        Check(angled.Count >= 1 && stalls >= 8 && wide.Count >= stalls / 3 && wide.Count <= stalls * 0.65f, $"{angled.Count} Blöcke, {stalls} Plätze, {wide.Count} Lkw ({string.Join(" | ", w)})");
        foreach (var h in wide)
        {
            var f = F(h.Node);
            Check(MathF.Abs(f.X - 0.707f) < 0.12f && f.Y < -0.6f && P(h.Node).Y > 1 && (P(h.Node) - f * 16).Y < 34.5f, $"Lkw bei {P(h.Node)} Richtung {f}");
            Check(OnGround(h.Node) && Vector3.Transform(Vector3.UnitX, h.Node.Rotation).Y != 0, $"Lkw nicht auf der geneigten Ebene: {h.Node.Position}, {Y(h.Node.Position.X, h.Node.Position.Z):0.00}, quer {Vector3.Transform(Vector3.UnitX, h.Node.Rotation).Y:0.000}");
        }
        // schmaler Streifen: Lkw hintereinander in Fahrtrichtung, eigener Auslöser zum Rasten
        var strip = trucks.Where(h => h.Node.Position.Z > 41).ToList();
        Check(strip.Count >= 1 && strip.All(h => F(h.Node).X > 0.99f && AtLane(h.Node)), $"{strip.Count} Lkw im Streifen");
        Check(map.MapItems.Values.OfType<Trigger>().Any(t => t.Actions.Any(a => a.Name.ToString() == "hud_parking")), "kein Auslöser am Streifen");
        // Pkw quer zur Fahrgasse, Front zur hinteren Kante
        var cars = hooks.Where(h => h.Name == CarParks.CarPool).ToList();
        Check(cars.Count >= 10 && cars.All(h => F(h.Node).Y > 0.98f && P(h.Node) is { X: > 20 and < 60, Y: > 45 and < 51.6f } && AtLane(h.Node)), $"{cars.Count} Pkw, z {cars.Min(h => h.Node.Position.Z):0.0}…{cars.Max(h => h.Node.Position.Z):0.0}");
        Check(curves.Count(c => c.Subcurves[0].Model.ToString() == CarParks.LineCurve) == 1, "Markierung der Pkw-Reihe");
        // Fläche bündig an der Fahrbahn, Asphalt am Fahrbahnrand, Karte und Verkehrsregel
        Check(Yards.Rings.Count == 3 && Yards.Rings.All(r => MathF.Abs(r.At(r.Ring[0]) - TerrainFill.FillDrop + RestParking.Sink - Y(r.Ring[0].X, r.Ring[0].Y)) < 0.12f), "Boden nicht auf Höhe der Fahrbahn");
        Check(first[roads[0]].Right.RightEdge.ToString() != RestParking.Edge && map.MapItems.Values.OfType<Road>().Any(r => r.Right.RightEdge.ToString() == RestParking.Edge), "Fahrbahnrand neben dem Parkplatz");
        Check(map.MapItems.Values.OfType<MapArea>().Count() == 3 && map.MapItems.Values.OfType<TrafficArea>().Single().Rule.ToString() == RestParking.Rule, "Kartenfläche oder Verkehrsregel fehlt");
        // WC-Haus rechts der zweiten Fahrgasse, Vorderseite zu ihr: Pflaster bis an die Fahrbahn; Möbel mit Abstand zum Parkplatz
        OsmBuildings.Toilets.Add((new(70, 54), -Vector2.UnitY, 5, 5));
        Check(RestParking.Pave(input) == 1, "kein Vorplatz");
        var yard = input.Landcover.Single(l => l.Kind == "carpark_paving").Outer.Select(p => new Vector2((float)p[0], (float)p[1])).ToList();
        Check(yard.Min(p => p.Y) < 41 && yard.Max(p => p.Y) > 59.5f && (yard.Min(p => p.X) < 62 || yard.Max(p => p.X) > 78), $"{string.Join(" ", yard)}: Vorplatz reicht nicht bis zur Fahrgasse und zum Parkplatz");
        Check(RestParking.Furnish(map, input, (x, z) => Y(x, z)) == 2, "Tisch oder Bank fehlt");
        var items = map.MapItems.Values.OfType<Model>().ToList(); var table = items.Single(m => m.Name.ToString() == "dlc_fr_149"); var bench = items.Single(m => m.Name.ToString() == "dlc_balt_605");
        Check(P(table.Node).Y > 51 && Vector2.Distance(P(table.Node), new(40, 49.5f)) < 8 && P(bench.Node) == new Vector2(10, 52), $"Tisch bei {P(table.Node)}, Bank bei {P(bench.Node)}");
        var look = Vector3.Transform(Vector3.UnitX, bench.Node.Rotation);
        Check(look.Z < -0.9f, "Bank schaut nicht zur Fahrgasse");
    }
    finally { RestParking.Reset(); Yards.Flats.Clear(); TerrainFill.FineAreas.Clear(); ParkEdges.Shapes.Clear(); Junctions.DepotZones.Clear(); OsmBuildings.Toilets.Clear(); }
}

static void RestShapes()
{
    static float Area(Vector2[] r) { float a = 0; for (int i = 0; i < r.Length; i++) { var p = r[i]; var n = r[(i + 1) % r.Length]; a += p.X * n.Y - n.X * p.Y; } return MathF.Abs(a / 2); }
    static Vector2[] Rect(float x0, float z0, float x1, float z1) => [new(x0, z0), new(x1, z0), new(x1, z1), new(x0, z1)];
    var u = RestParking.Union(Rect(0, 0, 20, 10), [.. Rect(15, 4, 30, 8).Reverse()]);
    Check(u is not null && MathF.Abs(Area(u) - (200 + 60 - 20)) < 0.1f, "Vereinigung");
    Check(RestParking.Union(Rect(0, 0, 5, 5), Rect(10, 0, 15, 5)) is null && RestParking.Union(Rect(0, 0, 20, 10), Rect(2, 2, 4, 4)) is { } big && Area(big) == 200, "getrennt oder ineinander");
    // Kerbe 1 × 2 m füllen, große Einbuchtung lassen, winzige Spitze kappen
    var s = RestParking.Smooth([new(0, 0), new(20, 0), new(20, 10), new(12, 10), new(12, 8), new(11, 8), new(11, 10), new(0, 10)]);
    Check(MathF.Abs(Area(s) - 200) < 0.1f, $"Kerbe bleibt ({Area(s):0.0} m²)");
    s = RestParking.Smooth([new(0, 0), new(20, 0), new(20, 10), new(12, 10), new(12, 4), new(6, 4), new(6, 10), new(0, 10)]);
    Check(MathF.Abs(Area(s) - 164) < 0.1f, "große Einbuchtung gefüllt");
    var h = RestParking.Hull([new(0, 0), new(4, 0), new(2, 1), new(4, 4), new(0, 4), new(2, 2)]);
    Check(h.Length == 4 && Area(h) == 16, "konvexe Hülle");
    // Boden mit Umriss: innen und 1 m daneben auf seiner Höhe, dann Übergang; Strahl vom Fahrbahnrand endet davor
    try
    {
        Yards.Rings.Add(new(Rect(0, 0, 20, 10), p => 5 + 0.1f * p.X, 4));
        var post = Yards.Post(null);
        Check(Yards.Any && MathF.Abs(post(10, 5, 0) - 6) < 1e-4f && MathF.Abs(post(10, 10.9f, 0) - 6) < 1e-4f && MathF.Abs(post(10, 13, 0) - 3) < 1e-3f && post(10, 15.1f, 0) == 0, "Höhe am Umriss");
        Check(Yards.AreaDistance(10, 5) == 0 && MathF.Abs(Yards.FlatDistance(10, 14) - 3) < 1e-4f, "Abstand zum Umriss");
        Check(MathF.Abs(Yards.RayFree(new(10, 20), -Vector2.UnitY, 30, null!) - 9) < 1e-3f && Yards.RayFree(new(40, 20), -Vector2.UnitY, 30, null!) == 30, "Strahl zum Umriss");
    }
    finally { Yards.Rings.Clear(); }
    // Straße nach Osten, am Anfang 3 % nach rechts ansteigend, am Ende eben: das Gelände beginnt am geneigten Rand
    var tilt = Quaternion.CreateFromYawPitchRoll(-MathF.PI / 2, 0, MathF.Atan(0.03f));
    Check(MathF.Abs(TerrainFill.Roll(tilt, Vector3.UnitX) - 0.03f) < 1e-4f && MathF.Abs(TerrainFill.Roll(tilt, -Vector3.UnitX) + 0.03f) < 1e-4f, "Querneigung");
    var map = new Map(); int nx = 21, nz = 21;
    var grid = new TerrainGridEntry { Origin = [-50, -50], Cell = 10, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
    var rd = Road.Add(map, Vector3.Zero, new Vector3(30, 0, 0), "ger1", 20, 20);
    TerrainFill.ShapeRoadSide(rd.Right.Terrain, grid, rd.Node.Position, rd.ForwardNode.Position, 20, +1, 4f, Vector2.UnitX, Vector2.UnitX, null, Vector3.UnitX, Vector3.UnitX, rollA: 0.03f);
    var row = rd.Right.Terrain.QuadData.Offsets.Where(o => o.Y == 1).OrderBy(o => o.X).Select(o => o.Data.Y).ToList();
    Check(MathF.Abs(row[0] - row[^1] - 0.12f) < 0.03f, $"Geländerand {row[0]:0.00} … {row[^1]:0.00}");
}

static void ShortRamp()
{
    using var src = FakePrefabs(
        (Interchanges.Hw2.Join!, [(new(0, 0, -40), Vector3.UnitZ), (new(-4.5f, 0, 0), -Vector3.UnitZ), (new(-15.21f, 0, -38.08f), Vector3.Normalize(new(0.2955f, 0, 0.9553f)))]),
        (Interchanges.Hw2.Narrow!, [(Vector3.Zero, Vector3.UnitZ), (new(4.5f, 0, 40), -Vector3.UnitZ)]));
    RunEntry M(int n, int lanes) => new() { From = 0, To = n, Highway = "motorway", Oneway = true, Lanes = lanes, Role = "core" };
    foreach (var (len, routed) in new[] { (85.0, true), (160.0, false) })
    {
        // Fahrbahn nach Osten, Rampe von rechts (z > 0) bis auf ihre Achse, danach 200 m Beschleunigungsstreifen
        var mi = MakeRoad("in", [[-300, 0, 0], [-150, 0, 0], [0, 0, 0]], M(2, 2)); var mo = MakeRoad("out", [[0, 0, 0], [100, 0, 0], [200, 0, 0], [500, 0, 0]], M(1, 3), new RunEntry { From = 1, To = 2, Highway = "motorway", Oneway = true, Lanes = 3, Role = "core" }, new RunEntry { From = 2, To = 3, Highway = "motorway", Oneway = true, Lanes = 2, Role = "core" });
        double x0 = -Math.Sqrt(len * len - 25 * 25);
        var ra = MakeRoad("ramp", [[x0, 2, 25], [x0 / 2, 1, 16], [0, 0, 0]], new RunEntry { From = 0, To = 2, Highway = "motorway_link", Oneway = true, Lanes = 1, Role = "link" });
        mi.End = mo.Start = ra.End = TNode(1); ra.Start = TNode(2); mi.Start = TNode(3); mo.End = TNode(4);
        int n = Interchanges.RouteShortRamps([mi, mo, ra], src);
        Check(n == (routed ? 1 : 0) && Interchanges.DownShift.ContainsKey(1) == routed, $"{len} m: {n} Auffahrten gelegt");
        if (!routed) { Check(ra.Points.Count == 3, "lange Auffahrt geändert"); continue; }
        // endet neben der Fahrbahn statt auf ihrer Achse, ohne Haken, Höhe gleichmäßig
        var pts = ra.Points.Select(p => new Vector2((float)p[0], (float)p[2])).ToList(); float down = Interchanges.DownShift[1];
        var dirs = pts.Zip(pts.Skip(1), (a, b) => Vector2.Normalize(b - a)).ToList();
        Check(down is >= 0 and <= 120 && pts[^1].Y > 8 && pts.Min(p => p.Y) > 8 && pts[^1].X > down - 45 && ra.Runs.Single().To == pts.Count - 1, $"Ende bei {pts[^1]}, Einmündung {down:0} m stromab");
        Check(dirs.Zip(dirs.Skip(1), Vector2.Dot).Min() > MathF.Cos(12 * MathF.PI / 180), "Haken in der Auffahrt");
        Check(ra.Points[0][1] == 2 && Math.Abs(ra.Points[^1][1]) < 0.01 && ra.Points.Zip(ra.Points.Skip(1), (a, b) => a[1] - b[1]).All(d => d >= 0), "Höhe der Auffahrt");
    }
    Interchanges.RouteShortRamps([], src);
    foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "osm2ets-test-*")) Directory.Delete(d, true);
}

static void TerrainDownToKit()
{
    TerrainFill.Mode = 'D'; TerrainFill.RoadEdgeInData = true;
    // Weg nach Osten auf Höhe 0, sein Rand bei z = 4; ab z = 12 das Anschluss-Prefab, das Gelände endet dort
    int nx = 21, nz = 21;
    var grid = new TerrainGridEntry { Origin = [-50, -50], Cell = 10, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
    float End(float depth)
    {
        var rd = Road.Add(new Map(), Vector3.Zero, new Vector3(30, 0, 0), "ger1", 20, 20);
        TerrainFill.ShapeRoadSide(rd.Right.Terrain, grid, rd.Node.Position, rd.ForwardNode.Position, 20, +1, 4f, Vector2.UnitX, Vector2.UnitX, null, Vector3.UnitX, Vector3.UnitX,
            (_, _, max) => MathF.Min(max, 8), kitNear: (_, z) => (MathF.Max(0, 12 - z), -depth));
        var o = rd.Right.Terrain.QuadData.Offsets.Where(v => v.X == 0).OrderBy(v => v.Y).ToList();
        Check(o.All(v => v.Data.Z < 12.01f) && o.Zip(o.Skip(1), (a, b) => a.Data.Y - b.Data.Y).All(d => d > -0.02f), "Gelände nicht stetig fallend bis zum Rand");
        return o[^1].Data.Y;
    }
    Check(MathF.Abs(End(4.5f) + 4.5f) < 0.3f, $"Ende auf {End(4.5f):0.00} statt −4,5 m");
    Check(End(7) > -0.5f, "Gelände zu einer Autobahn weit darunter hinuntergezogen");

    // 4 m tiefer Boden neben der Straße, eine andere Fahrbahn auf gleicher Höhe 3 m neben jedem Geländepunkt: Liegt sie jenseits, läuft das
    // Gelände als Rampe hinüber; liegt sie seitlich (Arme einer Einmündung), fällt es zum Boden ab
    Array.Fill(grid.Heights, -4);
    float Beside(Vector2 to)
    {
        var rd = Road.Add(new Map(), Vector3.Zero, new Vector3(30, 0, 0), "ger1", 20, 20);
        TerrainFill.ShapeRoadSide(rd.Right.Terrain, grid, rd.Node.Position, rd.ForwardNode.Position, 20, +1, 4f, Vector2.UnitX, Vector2.UnitX, (x, z, _) => (3, 0, false, new Vector2(x, z) + 3 * to));
        return rd.Right.Terrain.QuadData.Offsets.Where(v => v.X == 0).MaxBy(v => v.Data.Z).Data.Y;
    }
    Check(Beside(Vector2.UnitY) > -0.1f, $"keine Rampe zur Fahrbahn gegenüber: Ende auf {Beside(Vector2.UnitY):0.00}");
    Check(Beside(Vector2.UnitX) < -3.8f, $"Rampe zu einer Fahrbahn daneben: Ende auf {Beside(Vector2.UnitX):0.00} statt −4");
}

static void StepsClosed()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var style = cfg.Resolve(new() { Highway = "primary", Lanes = 2 });
    // ebenes Gelände als eigenes Stück: x 0…len, z von a bis b
    static void Sheet(Map map, float x, float len, float a, float b, float y)
    {
        var o = new Vector3(x, y, a); var t = Terrain.Add(map, o, o + new Vector3(len, 0, 0), TerrainFill.Material(), 0, b - a);
        var q = t.Right.Terrain.QuadData; q.Offsets.Clear();
        for (int i = 0; i <= q.Cols; i++) for (int j = 0; j <= q.Rows; j++)
            q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new(len * i / q.Cols, 0, (b - a) * j / q.Rows) });
    }
    foreach (bool under in new[] { false, true })
    {
        // Straße nach Osten auf 4 m, rechts Gelände bis z = 10, darunter Boden auf 0; unter einer Brücke auf 12 m
        var map = new Map(); var r = Road.Add(map, new(0, 4, 0), new(24, 4, 0), style.RoadType, 0, 6); var q = r.Right.Terrain.QuadData; q.Offsets.Clear();
        for (int i = 0; i <= q.Cols; i++) for (int j = 1; j <= q.Rows; j++)
            q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new(24f * i / q.Cols, 0, 4 + 6f * j / q.Rows) });
        Sheet(map, -30, 84, -20, 40, 0);
        var styles = new Dictionary<Road, ResolvedStyle> { [r] = style };
        if (under) styles[Road.Add(map, new(-20, 12, 12), new(50, 12, 12), style.RoadType, 0, 0)] = style;
        var res = TerrainSkirts.Apply(map, styles, TerrainFill.Material());
        Check(res.Items > 0 && MathF.Abs(res.Highest - 4) < 0.1f, $"{(under ? "unter der Brücke" : "frei")}: {res.Items} Böschungen, höchste {res.Highest:0.00} statt 4 m");
        var g = new Ground(map);
        // 1:1 bis auf den Boden, quer zur Straße, an ihrem Ende und über Eck
        foreach (var (x, z) in new[] { (12f, 11.5f), (25.5f, 8f), (-1.5f, 8f), (25.06f, 11.06f) })
            Check(g.At(new(x, z)) is { } y && y is > 1.9f and < 2.9f, $"{(under ? "unter der Brücke" : "frei")}: Böschung bei ({x},{z}) auf {g.At(new(x, z)):0.00} statt 2,5");
        Check(g.At(new(12, 14.6f)) is { } f && MathF.Abs(f) < 0.05f, "Böschung reicht über ihren Fuß hinaus");
    }
    // niedrige Stufen bleiben offen, hohe nicht
    foreach (var (step, closed) in new[] { (0.5f, false), (1.8f, false), (2.5f, true) })
    {
        var map = new Map(); Sheet(map, 0, 20, 0, 10, step); Sheet(map, -20, 60, -20, 30, 0);
        var res = TerrainSkirts.Apply(map, new Dictionary<Road, ResolvedStyle>(), TerrainFill.Material());
        Check(res.Items > 0 == closed, $"{step} m: {res.Items} Böschungen");
    }
    // zwei Stücke stoßen aneinander, eines 0,15 m höher: Der untere Boden läuft unter dem oberen weiter – liegt dort schon Boden, nicht
    foreach (bool ground in new[] { false, true })
    {
        var map = new Map(); Sheet(map, 0, 20, 0, 10, 0); Sheet(map, 0, 20, 10, 20, 0.15f); if (ground) Sheet(map, 0, 20, 10, 20, -0.1f);
        int before = map.MapItems.Count; TerrainSkirts.Apply(map, new Dictionary<Road, ResolvedStyle>(), TerrainFill.Material());
        var add = map.MapItems.Values.OfType<Terrain>().Skip(before).ToList();
        Check(ground == (add.Count == 0) && (ground || add.All(t => t.Right.Terrain.QuadData.Offsets.All(v => t.Node.Position.Y + v.Data.Y is > -0.1f and < 0.01f && t.Node.Position.Z + v.Data.Z is > 9.8f and < 11.2f))), $"Unterlage ({ground}): {add.Count}");
        Check(MathF.Abs(new Ground(map).At(new(10, 10.5f)) ?? 9) is > 0.14f and < 0.16f, "Unterlage ragt heraus");
    }
    // 0,6 m breiter Spalt ohne Gelände zwischen zwei Stücken, eines 0,2 m höher
    var gap = new Map(); Sheet(gap, 0, 20, 0, 10, 0); Sheet(gap, 0, 20, 10.6f, 20, 0.2f);
    Check(new Ground(gap).At(new(10, 10.3f)) is null, "Spalt fehlt");
    TerrainSkirts.Apply(gap, new Dictionary<Road, ResolvedStyle>(), TerrainFill.Material());
    Check(new Ground(gap).At(new(10, 10.3f)) is > -0.1f and < 0.2f, $"Spalt offen oder falsch überbrückt: {new Ground(gap).At(new(10, 10.3f)):0.00}");
}

static void RoadBandsFollowCurve()
{
    var style = MappingConfig.Load(ShippedMapping()).Resolve(new() { Highway = "primary", Lanes = 2 });
    var r = Road.Add(new Map(), Vector3.Zero, new Vector3(80, 0, 0), style.RoadType, 0, 0);
    r.Node.Rotation = TruckLib.MathEx.GetNodeRotation(Vector3.Normalize(new(1, 0, -0.5f))); r.ForwardNode.Rotation = TruckLib.MathEx.GetNodeRotation(Vector3.Normalize(new(1, 0, 0.5f)));
    var mid = r.InterpolateCurve(0.5f).Position;
    Check(mid.Z < -7, $"Kurve nur {-mid.Z:0.0} m neben der Sehne");
    var bands = new RoadBands(new() { [r] = new(new RunEntry { Highway = "primary" }, style) });
    Check(bands.On(new(mid.X, mid.Z), 0) && !bands.On(new(40, 0), 0), "Band liegt nicht auf der Kurve");
    float edge = mid.Z + TerrainClearance.Edges(style).R;
    Check(!bands.On(new(mid.X, edge + 0.3f), 0) && bands.On(new(mid.X, edge + 0.3f), 0.5f) && !bands.On(new(mid.X, edge - 0.3f), -0.5f), "Abstand zum Rand");
}

static void TurnedOrigin()
{
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = Vector3.Zero, Direction = -Vector3.UnitZ });
    ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = new(0, 0, -8), Direction = Vector3.UnitZ });
    var map = new Map(); var pf = Prefab.Add(map, new Vector3(100, 5, 50), "mod_ger_9", ppd, Quaternion.CreateFromYawPitchRoll(1, 0, 0));
    PrefabFootprint.Reset(); PrefabFootprint.Register(pf, ppd);
    try
    {
        var into = Vector3.Normalize(pf.Nodes[1].Position - pf.Nodes[0].Position);
        pf.Nodes[0].Rotation = TruckLib.MathEx.GetNodeRotation(into);
        Check(PrefabFootprint.TurnedOrigins(map).Count == 0, "richtig gesetztes Prefab gemeldet");
        pf.Nodes[0].Rotation = TruckLib.MathEx.GetNodeRotation(-into);
        Check(PrefabFootprint.TurnedOrigins(map).Single() == pf, "umgedrehter Ursprung nicht erkannt");
    }
    finally { PrefabFootprint.Reset(); }
}

static void SignTextFits()
{
    foreach (var t in new[] { "Hof", "Nürnberg", "Neudrossenfeld", "Dreieck Bayreuth", "Universitätsstadt Weimar", "Größ-Ölßnitz (Süd)" })
        foreach (float w in new[] { 1f, 2.5f, 3.6f })
            if (SignText.Fit(t, w, 0.6f, 0.05f) is { } f)
                Check(SignText.Width(t, f.Size, f.Narrow) <= w + 0.01f && f.Size <= 0.6f, $"{t} auf {w} m: {f.Size} {(f.Narrow ? "schmal" : "normal")} ist {SignText.Width(t, f.Size, f.Narrow):0.00} m breit");
            else Check(false, $"{t} passt nie");
    Check(SignText.Fit("Hof", 3.6f, 0.6f, 0.4f) == (0.6f, false), "kurzer Name nicht in voller Größe");
    Check(SignText.Fit("Unterbrücklein", 0.72f, 0.2f, 0.15f) is { Narrow: true }, "langer Name nicht in der schmalen Schrift");
    Check(SignText.Fit("Unterbrücklein", 0.72f, 0.2f, 0.19f) is null, "Mindestgröße nicht beachtet");
    Check(SignText.Split("Dreieck Bayreuth/Kulmbach") == ("Dreieck Bayreuth/", "Kulmbach"), $"Trennung {SignText.Split("Dreieck Bayreuth/Kulmbach")}");
    Check(SignText.Split("Unterbrücklein") is null, "Name ohne Trennstelle geteilt");
}

static void SignBoardFields()
{
    var map = new Map();
    int x = 0;
    Sign Put(SignBoard? b) { Check(b is not null, "Tafel passt nicht"); return b!.Place(map, new Vector3(x += 20, 1, 0), new Vector2(0, -1), 950); }
    var exit = Put(SignBoard.Exit(["Kulmbach"], ["B 85", "St 2183"]));
    var far = Put(SignBoard.Distances("A 70", "E 48", [("Hof", 53), ("Nürnberg", 103), ("Dresden", 231), ("Berlin", 355)]));
    var town = Put(SignBoard.Town("2i07a", "sign_templ.694", "Neustadt am Rübenberge"));
    Check(SignBoard.Exit([], ["A 9"]) is null && SignBoard.Fork(["Hof"], [], [], []) is null, "Tafel ohne Ziele");
    // jede Kombination von Richtungen hat eine Vorlage
    foreach (int bits in Enumerable.Range(1, 63))
    {
        var ways = new List<SignBoard.Way>();
        foreach (var t in Enum.GetValues<SignBoard.Turn>())
            if ((bits >> (2 * (int)t) & 3) is var k and > 0 and < 3) ways.Add(new(t, ["Hof", "Berlin"], k == 2, ["A 9"]));
        if (ways.Count > 0) Put(SignBoard.Cross(ways));
    }
    var dir = Path.Combine(Path.GetTempPath(), "osm2ets-signtest-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        map.Save(dir, "signs", true);
        var again = Map.Open(Path.Combine(dir, "signs.mbd"));
        Sign Read(Sign s) => again.MapItems.Values.OfType<Sign>().Single(q => q.Uid == s.Uid);
        object? Attr(Sign s, uint id, int index) => s.SignOverrides.Where(o => o.Id == id).SelectMany(o => o.Attributes).FirstOrDefault(a => a.Index == index)?.GetValue();
        exit = Read(exit); far = Read(far); town = Read(town);
        Check(exit.Model == "de_93" && exit.SignTemplate == "sign_templ.german_20" && exit.ItemFile == ItemFile.Aux && exit.ViewDistance == 950, $"Ausfahrt {exit.Model} {exit.SignTemplate}");
        Check((string?)Attr(exit, 1728446463, 0) == "Kulmbach" && (string?)Attr(exit, 682360832, 0) == "85", "Ziel oder Nummer fehlt");
        // Vorgabetexte der Vorlage und ihr Autobahnzeichen sind weg, das gelbe Schild der Bundesstraße ist da
        Check(Attr(exit, 3702521854, 4) is 0f && Attr(exit, 3032350718, 4) is 0f && Attr(exit, 1040842752, 3) is 0f, "unbenutztes Feld sichtbar");
        Check(Attr(exit, 4089577470, 1) is 1f, "Nummernschild der Bundesstraße fehlt");
        // weitestes Ziel oben, darunter die beiden nächsten
        Check((string?)Attr(far, 77070336, 0) == "Berlin" && (string?)Attr(far, 1947992063, 0) == "355" && (string?)Attr(far, 523108352, 0) == "Nürnberg" && (string?)Attr(far, 2676228095, 0) == "Hof", "Entfernungstafel");
        Check((string?)Attr(town, 2099118079, 0) == "Neustadt am<br>Rübenberge" && Attr(town, 1351614464, 4) is 0f, $"Ortstafel „{Attr(town, 2099118079, 0)}“");
    }
    finally { Directory.Delete(dir, true); }
}

// T-Kreuzung bei (0, 0, 0): Landstraße von x −150 bis 150, dritter Arm von z 150 (Süden) her. Gibt Karte, Straßen und Eingaben
// für Signage zurück.
static (Map Map, Dictionary<Road, SpeedLimits.Info> Info, SignSpec Spec) SignTee(RunEntry main, RunEntry side)
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    foreach (var (p, d) in new[] { (new Vector3(-10, 0, 0), Vector3.UnitX), (new Vector3(10, 0, 0), -Vector3.UnitX), (new Vector3(0, 0, 10), -Vector3.UnitZ) })
        ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = p, Direction = d });
    // Umriss des Modells: Rand gegenüber der Einmündung, dann die beiden Ecken
    (float X, float Z)[][] rim = [[(-10, -5), (10, -5)], [(10, 5), (5, 5), (5, 10)], [(-5, 10), (-5, 5), (-10, 5)]];
    for (int k = 0; k < 3; k++) ppd.Nodes[k].TerrainPoints[0] = rim[k].Select(q => new TruckLib.Models.Ppd.TerrainPoint { Position = new Vector3(q.X, 0, q.Z), Normal = Vector3.UnitY }).ToList();
    var map = new Map();
    var loc = Interchanges.CalibrateNodes(ppd, "mod_ger_67", Quaternion.Identity);
    var pf = Prefab.Add(map, new Vector3(-10, 0, 0), "mod_ger_67", ppd, Interchanges.YawTo(ppd, "mod_ger_67", loc[1] - loc[0], Vector3.UnitX));
    Check(Vector3.Distance(pf.Nodes[2].Position, new Vector3(0, 0, 10)) < 0.01f, $"Seitenarm bei {pf.Nodes[2].Position}");
    PrefabFootprint.Reset(); PrefabFootprint.Register(pf, ppd);
    var info = new Dictionary<Road, SpeedLimits.Info>();
    foreach (var (k, run) in new[] { (0, main), (1, main), (2, side) })
    {
        var n = pf.Nodes[k].Position; var outer = n + Vector3.Normalize(n with { Y = 0 }) * 140; var style = cfg.Resolve(run);
        // Arm 0 und 2 laufen auf die Kreuzung zu, Arm 1 von ihr weg
        var r = k == 1 ? Road.Add(map, n, outer, style.RoadType, 5, 5) : Road.Add(map, outer, n, style.RoadType, 5, 5);
        pf.Attach((ushort)k, k == 1 ? r.Node : r.ForwardNode);
        info[r] = new(run, style);
    }
    return (map, info, cfg.Signs!);
}

static Vector2 SignFacing(Sign s) { var f = Vector3.Transform(-Vector3.UnitZ, s.Node.Rotation); return new(f.X, f.Z); }

static void ServiceWithoutLanes()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    foreach (var (service, lanes, width, access, type) in new (string?, int?, double?, string?, string)[] {
        (null, null, null, null, "ger4"), ("driveway", null, null, null, "ger4"), (null, null, null, "private", "ger4"), ("car_park_road", null, null, null, "ger4"), (null, null, 6, null, "ger1"), (null, 2, null, null, "ger1") })
        foreach (var role in new[] { "visible", "connector" })
        {
            var s = cfg.Resolve(new() { Highway = "service", Service = service, Lanes = lanes, Width = width, Access = access, Role = role });
            Check(s.RoadType == type && s.Right?.Variant == "no_lanes", $"{role} {service} {lanes} {width}: {s.RoadType}/{s.Right?.Variant}");
            var r = Road.Add(new Map(), Vector3.Zero, new Vector3(10, 0, 0), s.RoadType, 1, 1); s.Right!.ApplyTo(r.Right);
            Check(r.Right.Variant.ToString() == "no_lanes" && r.Left.AdditionalParts.Count + r.Right.AdditionalParts.Count == 0, "Variante/Zusatzteile");
        }
    // asphaltierter Feldweg: schmal, außer lanes > 1 oder width > 5 m
    foreach (var (width, lanes, surface, type) in new (double?, int?, string, string)[] { (3, null, "asphalt", "ger4"), (5, 1, "concrete", "ger4"), (5.5, null, "asphalt", "ger3"), (null, null, "asphalt", "ger4"), (3, 2, "asphalt", "ger3"), (3, null, "gravel", "blke27") })
        Check(cfg.Resolve(new() { Highway = "track", Width = width, Lanes = lanes, Surface = surface }).RoadType == type, $"Feldweg {surface} {width} m, {lanes} Spuren");
    // andere Straßen behalten ihre Markierung
    Check(cfg.Resolve(new() { Highway = "unclassified", Role = "connector" }).Right?.Variant is null, "Landstraße ohne Markierung");
}

static void RightOfWaySigns()
{
    try
    {
        foreach (string osm in new[] { "", "stop" })
        {
            var (map, info, spec) = SignTee(new() { Highway = "tertiary", Lanes = 2, SpeedForward = 100, SpeedBackward = 100, OsmWays = [1] }, new() { Highway = "motorway_link", Oneway = true, Lanes = 1, OsmWays = [2] });
            var input = new IntermediateFile();
            if (osm != "") input.Signs.RightOfWay.Add(new() { Osm = 7, Kind = osm, Position = [0, 14], Heading = [0, -1], Ways = [2] });
            input.Signs.RightOfWay.Add(new() { Osm = 8, Position = [0, 90], Heading = [0, -1], Ways = [2] });   // zu weit weg
            spec.Derive = osm == "";
            var r = Signage.Apply(map, info, spec, input, new Ground(map));
            var signs = map.MapItems.Values.OfType<Sign>().ToList();
            List<Sign> Of(string? model) => signs.Where(s => s.Model.ToString() == model).ToList();
            var yield = Of(osm == "stop" ? spec.Stop : spec.GiveWay);
            Check(yield.Count == 1 && r.GiveWay + r.Stop == 1 && r.FromOsm == (osm == "" ? 0 : 1) && r.OsmOff == 1, $"„{osm}“: {yield.Count} Schilder, {r.GiveWay}/{r.Stop}, aus OSM {r.FromOsm}, ohne Kreuzung {r.OsmOff}");
            // rechts neben der Rampe (Fahrt nach Norden: Osten) dicht vor der Kreuzung, zum ankommenden Verkehr
            var p = yield[0].Node.Position;
            Check(p.X is > 2 and < 12 && p.Z is > 9 and < 31 && SignFacing(yield[0]).Y < -0.99f && yield[0].ItemFile == ItemFile.Base, $"Vorfahrt achten bei {p}");
            // außerorts Zeichen 306 gleich hinter der Kreuzung: rechts, Blickrichtung von ihr weg; kein Zeichen 301
            var prio = Of(spec.PriorityRoad);
            Check(Of(spec.Priority).Count == 0 && prio.Count == 2 && prio.All(s => MathF.Abs(s.Node.Position.X) is > 10 and < 40 && s.Node.Position.X * SignFacing(s).X > 0 && s.Node.Position.Z * SignFacing(s).X > 0), $"Vorfahrt: {string.Join(" ", prio.Select(s => s.Node.Position))}");
            // Einfahrt verboten beiderseits der Rampe, für Fahrer, die von der Kreuzung kommen
            var no = Of(spec.NoEntry);
            Check(no.Count == 2 && no.All(s => SignFacing(s).Y > 0.99f) && no.Min(s => s.Node.Position.X) < -2 && no.Max(s => s.Node.Position.X) > 2, $"Einfahrt verboten: {string.Join(" ", no.Select(s => s.Node.Position))}");
            Check(Of(spec.MotorwayEnd).Count == 1 && Of(spec.MotorwayStart).Count == 0, "Ende der Autobahn");
        }
        // innerorts Zeichen 306 davor, auch an Zufahrten verschiedener Klasse; ein gemapptes Zeichen 301 geht auf seiner Zufahrt vor
        {
            var (map, info, spec) = SignTee(new() { Highway = "service", Lanes = 2, Width = 6, SpeedForward = 30, OsmWays = [1] }, new() { Highway = "service", Lanes = 2, Width = 6, OsmWays = [2] });
            var west = info.Keys.Single(r => r.Node.Position.X < -100); info[west] = info[west] with { Run = new() { Highway = "unclassified", Lanes = 2, SpeedForward = 50, OsmWays = [3] } };
            var input = new IntermediateFile(); input.Signs.RightOfWay.Add(new() { Osm = 7, Position = [0, 14], Heading = [0, -1], Ways = [2] });
            var r = Signage.Apply(map, info, spec, input, new Ground(map));
            var prio = map.MapItems.Values.OfType<Sign>().Where(s => s.Model.ToString() == spec.PriorityRoad).ToList();
            Check(r.GiveWay == 1 && r.Priority == 0 && prio.Count == 2 && prio.All(s => MathF.Abs(s.Node.Position.X) is > 10 and < 35 && s.Node.Position.X * SignFacing(s).X < 0), $"{r.GiveWay} Vorfahrt achten, Vorfahrt: {string.Join(" ", prio.Select(s => s.Node.Position))}");
        }
        // Zeichen 301 nur aus OSM: auf der Straße mit Richtung, daneben für die Fahrt mit dem Knoten rechts, auf der Straße ohne Richtung zur Kreuzung hin
        foreach (var (pos, head, ways) in new (double[], double[]?, long[])[] { ([-60, 0], [1, 0], [1]), ([-60, 7], null, []), ([-60, 0], null, [1]) })
        {
            var (map, info, spec) = SignTee(new() { Highway = "tertiary", Lanes = 2, OsmWays = [1] }, new() { Highway = "tertiary", Lanes = 2, OsmWays = [2] });
            var input = new IntermediateFile(); input.Signs.RightOfWay.Add(new() { Osm = 7, Position = [0, 14], Heading = [0, -1], Ways = [2] });
            input.Signs.Priority.Add(new() { Osm = 8, Kind = "priority", Position = pos, Heading = head, Ways = [.. ways] });
            input.Signs.Priority.Add(new() { Osm = 9, Kind = "priority", Position = [-60, 400] });
            var r = Signage.Apply(map, info, spec, input, new Ground(map));
            var s = map.MapItems.Values.OfType<Sign>().Single(s => s.Model.ToString() == spec.Priority); var q = s.Node.Position;
            Check(r.Priority == 1 && r.PriorityOff == 1 && r.PriorityRoad == 1 && MathF.Abs(q.X + 60) < 4 && q.Z is > 3 and < 9 && SignFacing(s).X > 0.99f, $"301 bei {q}, {r.Priority}/{r.PriorityOff}/{r.PriorityRoad}");
        }
        // Vorgabe: ohne highway=give_way/stop kein „Vorfahrt achten“ und auch kein „Vorfahrt“ an der Straße
        {
            var (map, info, spec) = SignTee(new() { Highway = "tertiary", Lanes = 2, OsmWays = [1] }, new() { Highway = "motorway_link", Oneway = true, Lanes = 1, OsmWays = [2] });
            Check(!spec.Derive && Signage.Apply(map, info, spec, new(), new Ground(map)) is { GiveWay: 0, Stop: 0, Priority: 0, PriorityRoad: 0 }, "Vorfahrt achten ohne Angabe in OSM");
        }
        // gleichrangige Straßen: rechts vor links, kein Schild
        {
            var run = new RunEntry { Highway = "residential", Lanes = 2, OsmWays = [1] };
            var (map, info, spec) = SignTee(run, new() { Highway = "residential", Lanes = 2, OsmWays = [2] });
            Check(Signage.Apply(map, info, spec, new(), new Ground(map)).Total == 0, "Schilder unter Wohnstraßen");
        }
    }
    finally { PrefabFootprint.Reset(); }
}

static void DirectionSigns()
{
    try
    {
        var (map, info, spec) = SignTee(new() { Highway = "tertiary", Lanes = 2, OsmWays = [1] }, new() { Highway = "tertiary", Lanes = 2, OsmWays = [2] });
        var input = new IntermediateFile();
        // Weg 1 von West nach Ost über die Kreuzung, Weg 2 von der Kreuzung nach Süden
        input.Signs.Destinations.Add(new() { Way = 1, Start = [-150, 0], End = [150, 0], Forward = new() { To = ["Hof"] }, Backward = new() { To = ["Kulmbach", "Thurnau"] } });
        input.Signs.Destinations.Add(new() { Way = 2, Start = [0, 0], End = [0, 150], Forward = new() { To = ["Bayreuth"] } });
        var r = Signage.Apply(map, info, spec, input, new Ground(map));
        var boards = map.MapItems.Values.OfType<Sign>().Where(s => s.SignTemplate != "").ToList();
        Check(r.Crosses == 1 && r.Arrows == 2, $"{r.Crosses} Tafeln gegenüber, {r.Arrows} Pfeile, {r.NoSpace} ohne Platz");
        // gegenüber der Einmündung: nördlich der Landstraße, für Fahrer aus dem Süden
        var cross = boards.Single(s => s.Model.ToString() == "de_80");
        Check(cross.Node.Position is { X: > -3 and < 3, Z: < -4 } && SignFacing(cross).Y < -0.99f, $"Tafel gegenüber bei {cross.Node.Position}");
        // Pfeile zur Einmündung in den beiden Ecken südlich der Straße: nach rechts für Fahrer aus Westen, nach links aus Osten
        var right = boards.Single(s => s.Model.ToString() == "de_86"); var left = boards.Single(s => s.Model.ToString() == "de_84");
        Check(right.Node.Position is { X: > 4, Z: > 4 } && SignFacing(right) is { X: > 0.5f, Y: > 0.3f }, $"rechter Pfeil bei {right.Node.Position}, Blick {SignFacing(right)}");
        Check(left.Node.Position is { X: < -4, Z: > 4 } && SignFacing(left) is { X: < -0.5f, Y: > 0.3f }, $"linker Pfeil bei {left.Node.Position}, Blick {SignFacing(left)}");
    }
    finally { PrefabFootprint.Reset(); }
}

static void SignsOnGround()
{
    Check(Ground.Stand(null, 10) == 10 && Ground.Stand(9.5f, 10) == 9.5f && Ground.Stand(11, 10) == 11, "Schild nicht auf dem Boden");
    Check(Ground.Stand(6, 10) == 10 && Ground.Stand(14, 10) == 10, "Schild folgt einer hohen Böschung");
    Check(Ground.Stand(8.7f, 10) == 10 - Ground.MaxBelow && Ground.Stand(7.7f, 10) == 10 - Ground.MaxBelow, "Schild knapp über der Grenze schwebt auf Fahrbahnhöhe");
    // Straße nach Osten, rechts (Süden) fällt das Gelände um 1 m je 10 m
    var map = new Map(); var r = Road.Add(map, new Vector3(0, 5, 0), new Vector3(30, 5, 0), "ger1", 20, 20);
    var q = r.Right.Terrain.QuadData; q.Offsets.Clear();
    for (int i = 0; i <= q.Cols; i++) for (int j = 0; j <= q.Rows; j++)
        q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(30f * i / q.Cols, -2f * j / q.Rows, 5 + 20f * j / q.Rows) });
    var g = new Ground(map);
    Check(g.At(new(15, 15)) is { } y && MathF.Abs(y - 4) < 0.05f, $"Höhe {g.At(new(15, 15))} statt 4");
    Check(g.At(new(15, -200)) is null, "Höhe ohne Gelände");
    Check(g.Under(new(15, 15), Vector2.UnitY, SignShape.Of(5)) is { } u && u < 3.7f, "breite Tafel nicht nach dem tiefsten Pfosten");
    // steigt das Gelände rechts um 8 m je 10 m, steckt die rechte Hälfte einer Autobahntafel in der Erde: Platz schaffen
    map = new Map(); r = Road.Add(map, new Vector3(0, 5, 0), new Vector3(30, 5, 0), "ger1", 20, 20); q = r.Right.Terrain.QuadData; q.Offsets.Clear();
    for (int i = 0; i <= q.Cols; i++) for (int j = 0; j <= q.Rows; j++)
        q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(30f * i / q.Cols, 16f * j / q.Rows, 5 + 20f * j / q.Rows) });
    g = new Ground(map); var board = SignShape.Of(1.9f); Vector2 at = new(15, 9);
    float foot = g.Under(at, Vector2.UnitY, board)!.Value, bury = g.Buried(at, Vector2.UnitX, board, foot);
    Check(bury is > 1 and < 1.8f, $"Tafel steckt {bury:0.00} m in der Erde");
    int low = g.Niche(at, Vector2.UnitX, board, foot);
    Check(low > 0 && g.Buried(at, Vector2.UnitX, board, foot) == 0 && new Ground(map).Buried(at, Vector2.UnitX, board, foot) == 0, $"{low} Punkte gesenkt, noch {g.Buried(at, Vector2.UnitX, board, foot):0.00} m in der Erde");
    Check(MathF.Abs(new Ground(map).Under(at, Vector2.UnitY, board)!.Value - foot) < 0.05f && g.At(new(15, 24)) is > 19, "Schildfuß oder Hang dahinter verändert");
    Check(g.Niche(at, Vector2.UnitX, board, foot) == 0, "zweimal gesenkt");
}

static void SteepPieces()
{
    static double Steepest(RoadEntry e) => e.Points.Zip(e.Points.Skip(1), (a, b) => Math.Abs(b[1] - a[1]) / Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[2] - a[2], 2))).Max();
    RunEntry Road(string hw, int from, int to, bool bridge = false) => new() { From = from, To = to, Highway = hw, Bridge = bridge, Role = "visible" };
    // 1,5 m auf 5 m hinter dem Prefab, danach eben: höchstens 10 %, Prefab und fernes Ende bleiben
    var a = MakeRoad("a", [[0, 0, 0], [5, 1.5, 0], [10, 1.6, 0], [20, 1.7, 0], [40, 1.8, 0], [90, 2, 0]], Road("service", 0, 5));
    var r = RoadGrades.Apply([a], [new Vector3(0, 0, 0)]);
    Check(r.Pieces == 1 && Steepest(a) <= 0.1001 && a.Points[0][1] == 0 && Math.Abs(a.Points[^1][1] - 2) < 0.3, $"{r.Pieces} Stücke, höchstens {Steepest(a):P1}, Enden {a.Points[0][1]:0.00}/{a.Points[^1][1]:0.00}");
    // zwischen zwei festen Enden geht es nicht flacher als im Mittel (14 %): gleichmäßig
    var b = MakeRoad("b", [[0, 0, 0], [5, 2, 0], [10, 2.4, 0], [20, 2.8, 0]], Road("residential", 0, 3));
    RoadGrades.Apply([b], [new Vector3(0, 0, 0), new Vector3(20, 2.8f, 0)]);
    Check(Steepest(b) < 0.147 && b.Points[^1][1] == 2.8, $"zwischen festen Enden {Steepest(b):P1}");
    // sanfte Straßen bleiben, wie sie sind; Feldwege dürfen steiler sein
    var c = MakeRoad("c", [[0, 0, 0], [10, 1.1, 0], [20, 1.1, 0]], Road("service", 0, 2)); var d = MakeRoad("d", [[0, 0, 50], [10, 1.5, 50], [20, 1.5, 50]], Road("track", 0, 2));
    Check(RoadGrades.Apply([c, d], []).Points == 0 && c.Points[1][1] == 1.1 && d.Points[1][1] == 1.5, "flache Straße verändert");
    // steil vor einer Brücke: sie sinkt nicht, die Rampe davor beginnt früher
    var e = MakeRoad("e", [[0, 0, 0], [40, 0, 0], [48, 2, 0], [80, 2, 0]], Road("service", 0, 2), Road("service", 2, 3, true));
    RoadGrades.Apply([e], []);
    Check(e.Points[2][1] >= 1.999 && e.Points[3][1] >= 1.999 && Steepest(e) <= 0.101 && e.Points[1][1] > 1, $"Brücke auf {e.Points[2][1]:0.00}, davor {e.Points[1][1]:0.00}");
    // 3 m auf 10 m: das Steilstück der eigenen Straße ist keine Brücke neben ihr, eine andere Straße 3 m höher schon
    foreach (bool under in new[] { false, true })
    {
        var h = MakeRoad("h", [[0, 0, 0], [40, 0, 0], [50, 3, 0], [100, 3, 0]], Road("service", 0, 3));
        RoadGrades.Apply(under ? [h, MakeRoad("o", [[40, 3, -30], [40, 3, 30]], Road("secondary", 0, 1))] : [h], []);
        Check(under ? h.Points[1][1] < 0.001 : Steepest(h) <= 0.101 && h.Points[1][1] > 0.5, $"Steilstück {(under ? "unter einer Straße" : "allein")}: {Steepest(h):P1}, davor {h.Points[1][1]:0.00}");
    }
    // Weg auf der Brücke abgeschnitten, der Feldweg dahinter beginnt 1,6 m tiefer am selben Punkt
    var f = MakeRoad("f", [[0, 4, 0], [30, 4, 0]], Road("path", 0, 1, true)); var g = MakeRoad("g", [[30, 2.4, 0], [37, 2.4, 0], [60, 2.4, 0]], Road("track", 0, 2));
    RoadGrades.Apply([f, g], []);
    Check(g.Points[0][1] == 4 && f.Points[1][1] == 4 && Steepest(g) <= 0.151, $"Stufe am Brückenende: {f.Points[1][1]:0.00}/{g.Points[0][1]:0.00}, {Steepest(g):P1}");
}

static void EndKinks()
{
    static float Kink(RoadEntry e, Vector2 o)
    {
        var p = e.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList(); float w = 0; var d = o;
        for (int i = 0; i + 1 < p.Count; i++) { var n = Vector2.Normalize(p[i + 1] - p[i]); w = MathF.Max(w, MathF.Acos(Math.Clamp(Vector2.Dot(d, n), -1, 1)) * 180 / MathF.PI); d = n; }
        return w;
    }
    RoadEntry Make(string id, double[][] pts, params RunEntry[] runs) { var e = MakeRoad(id, pts, runs); e.Start = new EndInfo { Kind = "prefab" }; e.End = new EndInfo { Kind = "cut" }; return e; }
    // Straße um 3 m verschoben, ihr Ende am Prefab nicht: 37° auf 5 m
    double[][] pts = [[0, 0, 0], [4, 0.4, 3], [12, 1, 3], [20, 2, 3], [30, 3, 3], [60, 6, 3]];
    RunEntry[] runs = [new() { From = 0, To = 2, Highway = "service" }, new() { From = 2, To = 5, Highway = "residential" }];
    var a = Make("a", pts, runs);
    Check(EndCurves.Apply([a], [(Vector2.Zero, Vector2.UnitX)], _ => 2.2f) == 1 && Kink(a, Vector2.UnitX) < 14, $"Knick {Kink(a, Vector2.UnitX):0}°");
    Check(a.Points[0].SequenceEqual(pts[0]) && a.Points[^1].SequenceEqual(pts[^1]) && a.Points.Zip(a.Points.Skip(1), (p, q) => q[1] - p[1]).All(d => d >= 0), "Enden oder Höhen verändert");
    Check(a.Runs[0].From == 0 && a.Runs[^1].To == a.Points.Count - 1 && a.Runs.Zip(a.Runs.Skip(1), (p, q) => p.To == q.From).All(t => t) && a.Runs.Select(x => x.Highway).SequenceEqual(["service", "residential"]), "Abschnitte lückenhaft");
    // umgekehrt gezeichnet dasselbe
    var b = MakeRoad("b", pts.Reverse().Select(q => (double[])q.Clone()).ToArray(), new RunEntry { From = 0, To = 5, Highway = "service" }); b.End = new EndInfo { Kind = "prefab" };
    Check(EndCurves.Apply([b], [(Vector2.Zero, Vector2.UnitX)], _ => 2.2f) == 1 && b.Points[^1][0] == 0 && b.Runs[^1].To == b.Points.Count - 1, "Ende statt Anfang am Prefab");
    // eine Kurve ist kein S; eine Straße dicht daneben hält den Bogen auf
    var c = Make("c", [[0, 0, 0], [4, 0, 1.5], [8, 0, 5], [9, 0, 12]], new RunEntry { From = 0, To = 3, Highway = "service" });
    Check(EndCurves.Apply([c], [(Vector2.Zero, Vector2.UnitX)], _ => 2.2f) == 0, "Kurve als Knick behandelt");
    // Brücke: der Bogen reicht nicht hinauf
    var d = Make("d", pts, new RunEntry { From = 0, To = 1, Highway = "service" }, new RunEntry { From = 1, To = 5, Highway = "service", Bridge = true });
    Check(EndCurves.Apply([d], [(Vector2.Zero, Vector2.UnitX)], _ => 2.2f) == 0, "Bogen auf der Brücke");
}

static void PushKeepsPrefabEnds()
{
    // Autobahn bei z = 0, 12 m daneben und gleich hoch eine Straße zwischen zwei Prefabs: in der Mitte weg, an den Enden nicht
    var mw = MakeRoad("mw", Enumerable.Range(0, 21).Select(i => new double[] { i * 10 - 100, 0, 0 }).ToArray(), new RunEntry { From = 0, To = 20, Highway = "motorway", Oneway = true });
    var r = MakeRoad("r", Enumerable.Range(0, 13).Select(i => new double[] { i * 10 - 60, 0, 12 }).ToArray(), new RunEntry { From = 0, To = 12, Highway = "residential" });
    r.Start = new EndInfo { Kind = "prefab" }; r.End = new EndInfo { Kind = "prefab" };
    MinorPush.Apply([mw, r], run => run.Highway == "motorway" ? (8f, 0f) : (5f, 0f), [], []);
    Check(r.Points[0][2] == 12 && r.Points[^1][2] == 12, $"Enden verschoben: {r.Points[0][2]:0.0}/{r.Points[^1][2]:0.0}");
    Check(r.Points[6][2] > 13 && r.Points.Zip(r.Points.Skip(1), (p, q) => Math.Abs(q[2] - p[2])).Max() < 2, $"Mitte bei {r.Points[6][2]:0.0}, größter Sprung {r.Points.Zip(r.Points.Skip(1), (p, q) => Math.Abs(q[2] - p[2])).Max():0.0}");
}

static void HeadroomUnderBridges()
{
    RoadEntry Way(string id, string hw, params double[][] p) => MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = hw });
    // Autobahnbrücke entlang x bei z = 0, 10 m hoch, Körper 9,4 m breit und 1,58 m dick; darunter ein Bogen zwischen zwei Prefabs,
    // 4,6 m hoch: frei 3,82 m
    var bridge = Way("b", "motorway", [-60, 10, 0], [-20, 10, 0], [20, 10, 0], [60, 10, 0]);
    bridge.Runs = [new() { From = 0, To = 1, Highway = "motorway" }, new() { From = 1, To = 2, Highway = "motorway", Bridge = true }, new() { From = 2, To = 3, Highway = "motorway" }];
    RoadEntry Lower(string hw, double half, double? max = null)
    {
        var r = Way("l", hw, [0, 4.6, -half], [1, 4.6, half / 2], [0, 4.6, half]); r.Runs[0].Maxheight = max;
        r.Start = r.End = new EndInfo { Kind = "prefab" }; return r;
    }
    (Headroom.Result Res, int New, RoadEntry R) Run(RoadEntry low, params RoadEntry[] more)
    {
        int added = 0;
        var res = Headroom.Apply([bridge, low, .. more], [new(bridge, bridge.Runs[1], 9.4f, 1.58f)], (_, _) => (4, 4), (r, _) => { if (r == low) added++; });
        return (res, added, low);
    }
    var (got, n, r) = Run(Lower("unclassified", 40));
    Check(got is { Roads: 1, Low.Count: 0 } && n > 0 && r.Points.Count == 3 + n && r.Runs[^1].To == r.Points.Count - 1, $"{got.Roads} gesenkt, {n} Punkte neu, {got.Low.Count} zu niedrig");
    Check(r.Points.Where(p => Math.Abs(p[2]) < 10).All(p => 10 - 1.58 - p[1] >= 4.5) && r.Points[0][1] == 4.6 && r.Points[^1][1] == 4.6, "nicht tief genug oder Enden bewegt");
    Check(got.Most < 1.5, $"{got.Most:0.0} m gesenkt");
    Check(Run(r).Res.Roads == 0, "zweiter Lauf senkt noch einmal");
    // maxheight 3,5 ist eingehalten, durch den Fußweg fährt niemand
    Check(Run(Lower("unclassified", 40, 3.5)).Res is { Roads: 0, Low.Count: 0 } && Run(Lower("path", 40)).Res is { Roads: 0, Low.Count: 0 }, "maxheight oder Fußweg gesenkt");
    // Straße liegt mit beiden Enden unter der Brücke: nur gemeldet
    Check(Run(Lower("unclassified", 8)).Res.Low is [var low] && low.Clear < 4 && low.Want == 4.5f, "zu niedrige Durchfahrt nicht gemeldet");
    // ein Feldweg, der ohne Prefab am Rand der gesenkten Straße endet, geht mit
    var side = Way("s", "track", [-40, 5, 45], [-20, 4.6, 30], [-3.6, 4.6, 17]);
    Run(Lower("unclassified", 40), side);
    Check(side.Points[^1][1] is < 4.4 and > 3.5 && side.Points[0][1] == 5 && side.Points[1][1] == 4.6, $"Feldweg endet auf {side.Points[^1][1]:0.00}");
}

static void HeightSigns()
{
    // Autobahnbrücken entlang x bei z = 0 (und weitere); darunter eine Straße nach Süden in Stücken von 50 m
    (Signage.Result R, List<Sign> S) Run(RunEntry[] runs, params float[] bridges)
    {
        var cfg = MappingConfig.Load(ShippedMapping()); var map = new Map(); PrefabFootprint.Reset();
        var info = new Dictionary<Road, SpeedLimits.Info>(); Road? prev = null; float z = -50f * runs.Length / 2;
        foreach (var run in runs)
        {
            var style = cfg.Resolve(run);
            var r = prev is null ? Road.Add(map, new(0, 0, z), new(0, 0, z + 50), style.RoadType, 5, 5) : prev.Append(new(0, 0, z + 50), style.RoadType, 5, 5);
            info[r] = new(run, style); prev = r; z += 50;
        }
        var decks = bridges.Select(at =>
        {
            var b = MakeRoad("b", [[-60, 7, at], [60, 7, at]], new RunEntry { From = 0, To = 1, Highway = "motorway", Bridge = true });
            return new Headroom.Deck(b, b.Runs[0], 6f, 1.58f);
        }).ToList();
        var res = Signage.Apply(map, info, cfg.Signs!, new(), new Ground(map), Headroom.Covered(decks));
        return (res, map.MapItems.Values.OfType<Sign>().ToList());
    }
    RunEntry Way(double? max, string hw = "unclassified", bool oneway = false) => new() { Highway = hw, Lanes = oneway ? 1 : 2, Maxheight = max, Oneway = oneway };
    void Pair(List<Sign> s, string model, float north, float south, string what)
    {
        Check(s.Count == 2 && s.All(x => x.Model.ToString() == model), $"{what}: {string.Join(" ", s.Select(x => $"{x.Model} {x.Node.Position}"))}");
        var n = s.MinBy(x => x.Node.Position.Z)!; var o = s.MaxBy(x => x.Node.Position.Z)!;
        // Fahrt nach Süden (+z): rechts ist Westen
        Check(MathF.Abs(n.Node.Position.Z - north) < 2 && n.Node.Position.X is < -2 and > -12 && SignFacing(n).Y > 0.99f, $"{what}, nach Süden: {n.Node.Position}");
        Check(MathF.Abs(o.Node.Position.Z - south) < 2 && o.Node.Position.X is > 2 and < 12 && SignFacing(o).Y < -0.99f, $"{what}, nach Norden: {o.Node.Position}");
    }
    var (r, s) = Run([Way(3.85), Way(3.85)], 0);
    Check(r is { MaxHeight: 2, NoSpace: 0 } && r.Heights.SequenceEqual([38]), $"{r.MaxHeight} Schilder, Höhen {string.Join(",", r.Heights)}");
    Pair(s, "osm_h38", -14, 14, "eine Brücke über der Naht zweier Stücke");
    // in OSM trägt oft nur das Stück unter der Brücke maxheight
    Pair(Run([Way(null), Way(3.5), Way(null)], 0).S, "osm_h35", -14, 14, "nur das mittlere Stück");
    Pair(Run([Way(3.5), Way(3.5)], -15, 15).S, "osm_h35", -29, 29, "zwei Fahrbahnen hintereinander");
    Check(Run([Way(3.5), Way(3.5), Way(3.5), Way(3.5)], -60, 60).S.Count == 4, "zwei Brücken weit auseinander");
    Check(Run([Way(3.5, oneway: true)], 0).S is [var one] && one.Node.Position.Z < -10, "Einbahnstraße");
    Check(Run([Way(null)], 0).S.Count + Run([Way(4.5)], 0).S.Count + Run([Way(3.5, "path")], 0).S.Count + Run([Way(3.5)]).S.Count == 0, "Schild ohne maxheight, ab 4,5 m, am Weg oder ohne Brücke");
    // Brücke quer über x = 14 (8 bis 20), die Kreuzung endet bei x = 10: Schild am Rand der Brücke oder vor der Kreuzung
    try
    {
        var (map, info, spec) = SignTee(new() { Highway = "unclassified", Lanes = 2 }, new() { Highway = "unclassified", Lanes = 2 });
        var east = info.Keys.Single(x => x.ForwardNode.Position.X > 100); info[east] = info[east] with { Run = new() { Highway = "unclassified", Lanes = 2, Maxheight = 3.8 } };
        var b = MakeRoad("b", [[14, 7, -60], [14, 7, 60]], new RunEntry { From = 0, To = 1, Highway = "motorway", Bridge = true });
        var res = Signage.Apply(map, info, spec, new(), new Ground(map), Headroom.Covered([new Headroom.Deck(b, b.Runs[0], 6f, 1.58f)]));
        var h = map.MapItems.Values.OfType<Sign>().Where(x => x.Model.ToString() == "osm_h38").ToList();
        Check(res is { MaxHeight: 2, HeightMissing.Count: 0 } && h.Count == 2, $"an der Kreuzung {h.Count} Schilder, {res.HeightMissing.Count} ohne Platz");
        Check(h.Single(x => SignFacing(x).X > 0.9f).Node.Position.X < 21 && MathF.Abs(h.Single(x => SignFacing(x).X < -0.9f).Node.Position.X - 28) < 2, $"an der Kreuzung: {string.Join(" ", h.Select(x => x.Node.Position))}");
    }
    finally { PrefabFootprint.Reset(); }
}

static void RoadEndsAtFootWay()
{
    RoadEntry Way(string id, string hw, params double[][] p) => MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = hw });
    float Half(RunEntry x) => x.Highway == "path" ? 1.5f : 2.25f;
    Overlaps.CenterOf = _ => 0f;
    foreach (bool atStart in new[] { true, false })
    {
        // Radweg entlang x bei z = 0; der Feldweg kommt von Norden im Winkel von 33° und endet auf der Mitte
        double k = Math.Tan(33 * Math.PI / 180); double[][] line = [[0, 5, 0], [-20, 4.8, -20 * k], [-100, 4, -100 * k]];
        var track = Way("t", "track", atStart ? line : line.Reverse().ToArray()); var path = Way("p", "path", [-80, 5, 0], [60, 5, 0]);
        var roads = new List<RoadEntry> { track, path };
        Overlaps.FootUnderRoads(roads, [], Half);
        Check(Overlaps.FootTeesPlaced == 1 && roads.Count == 2 && path.Points.All(p => p[1] == 5), "Radweg geteilt oder abgesenkt");
        var p = atStart ? track.Points : Enumerable.Reverse(track.Points).ToList(); var d = new Vector2((float)(p[0][0] - p[1][0]), (float)(p[0][2] - p[1][2]));
        Check(Math.Abs(p[0][2] + 1.5 - FootTees.Reach) < 0.01 && p[0][1] is < 5 and > 4.9, $"Ende bei z {p[0][2]:0.00}, Höhe {p[0][1]:0.00}");
        Check(MathF.Abs(d.X) < 0.01f * d.Length() && d.Y > 0, $"Ende nicht rechtwinklig: {d}");
        Check(track.Runs[0].From == 0 && track.Runs[^1].To == track.Points.Count - 1 && p[^1][0] == -100, "Läufe oder anderes Ende");
        for (int i = 1; i + 1 < p.Count; i++)
        {
            Vector2 a = new((float)(p[i][0] - p[i - 1][0]), (float)(p[i][2] - p[i - 1][2])), b = new((float)(p[i + 1][0] - p[i][0]), (float)(p[i + 1][2] - p[i][2]));
            Check(a.Length() > 1.3f && Vector2.Dot(Vector2.Normalize(a), Vector2.Normalize(b)) > 0.85f, $"Knick bei Punkt {i}");
        }
    }
    // Straße geht hinter dem Radweg weiter: kein Ende
    var on = new List<RoadEntry> { Way("a", "track", [0, 5, 0], [-40, 5, -30]), Way("b", "track", [0, 5, 0], [40, 5, 30]), Way("p", "path", [-80, 5, 0], [60, 5, 0]) };
    Check(FootTees.Apply(on, Half).Count == 0, "durchgehende Straße gekürzt");
}

static void ForkBesideRoad()
{
    // Weg entlang x, 6 m nördlich gabelt sich die Zufahrt nach links und rechts (Runde um einen Teich)
    RoadEntry Way(string id, string hw, long? a, long? b, params double[][] p)
    {
        var r = MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = hw, Surface = hw == "track" ? "asphalt" : null });
        r.Start = new() { Kind = "node", OsmNode = a }; r.End = new() { Kind = "node", OsmNode = b }; return r;
    }
    List<RoadEntry> Net(double side = -1) =>
    [
        Way("w", "track", 1, 2, [0, 5, 0], [-6, 5, 0], [-80, 5, 0]), Way("e", "track", 3, 1, [80, 6, 0], [30, 5, 0], [0, 5, 0]), Way("l", "service", 4, 1, [0, 5, -6], [0, 5, 0]),
        Way("a", "service", 4, 5, [0, 5, -6], [-14, 5, -16], [-40, 5, -30]), Way("b", "service", 6, 4, [40, 5, 30 * side], [12, 5, 12 * side], [0, 5, -6]),
    ];
    var net = Net();
    Check(ForkSpread.Apply(net, _ => 4.5f) is [4] && net.Count == 5 && net.All(r => r.Id != "l"), $"{net.Count} Straßen: {string.Join(" ", net.Select(r => r.Id))}");
    foreach (var r in net) Check(r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1, $"{r.Id}: Läufe");
    // links und rechts je eine Einmündung mit drei Armen, 20 m auseinander
    var ends = net.SelectMany(r => new[] { (r.Start!.OsmNode, P: r.Points[0]), (r.End!.OsmNode, P: r.Points[^1]) }).GroupBy(x => x.OsmNode).Where(g => g.Count() > 1).ToList();
    Check(ends.Count == 2 && ends.All(g => g.Count() == 3 && g.All(x => x.P.SequenceEqual(g.First().P))) && ends.Select(g => Math.Round(g.First().P[0], 3)).Order().SequenceEqual([-10d, 10d]), string.Join(" ", ends.Select(g => $"{g.Count()} bei {g.First().P[0]}")));
    double X(string id, bool start) => Math.Round(net.Single(r => r.Id == id).Points[start ? 0 : ^1][0], 3);
    Check(X("a", true) == -10 && X("b", false) == 10 && X("w", true) == -10 && X("e", false) == 10, "Äste vertauscht");
    Check(ForkSpread.Apply(net, _ => 4.5f).Count == 0, "zweiter Lauf teilt noch einmal");
    // breite Straße, Schotter, ein Ast auf der anderen Seite
    var dirt = Net(); dirt[0].Runs[0].Surface = "gravel";
    Check(ForkSpread.Apply(Net(), _ => 7f).Count + ForkSpread.Apply(dirt, _ => 4.5f).Count + ForkSpread.Apply(Net(1), _ => 4.5f).Count == 0, "breit, Schotter oder gegenüber aufgeteilt");
}

static void HeightSignFiles()
{
    var root = Directory.CreateTempSubdirectory("osm2ets").FullName;
    try
    {
        // zweite Karte im selben Mod: die Definition nennt beide Höhen
        var def = Path.Combine(root, "def"); HeightSignModel.Write(root, def, "osm_h", [38]);
        Check(HeightSignModel.Write(root, def, "osm_h", [22]) == 2, "Höhen der ersten Karte vergessen");
        var sii = File.ReadAllText(Path.Combine(def, "world", HeightSignModel.DefFile));
        Check(sii.Contains("sign.osm_h22") && sii.Contains("sign.osm_h38") && sii.Contains("/model/osm2ets/max_height_38.pmd"), sii);
        var dir = Path.Combine(root, "model", "osm2ets");
        byte[] pmd = File.ReadAllBytes(Path.Combine(dir, "max_height_38.pmd")), pmg = File.ReadAllBytes(Path.Combine(dir, "max_height_38.pmg"));
        var m = TruckLib.Models.Model.Load(pmd, pmg);
        using (var a = new MemoryStream()) { m.SerializePmd(new BinaryWriter(a)); Check(a.ToArray().SequenceEqual(pmd), ".pmd anders als von TruckLib"); }
        using (var a = new MemoryStream()) { m.SerializePmg(new BinaryWriter(a)); Check(a.ToArray().SequenceEqual(pmg), ".pmg anders als von TruckLib"); }
        Check(m.Looks.Single().Materials is [var face, var grey] && face == "/model/osm2ets/max_height_38.mat" && grey.EndsWith("grey.mat"), "Materialien");
        var pieces = m.Parts.Single().Pieces;
        foreach (var p in pieces)
            foreach (var t in p.Triangles)
            {
                var v = new[] { t.A, t.B, t.C }.Select(i => p.Vertices[i]).ToArray();
                Check(Vector3.Dot(Vector3.Cross(v[1].Position - v[0].Position, v[2].Position - v[0].Position), v[0].Normal) < 0, "Dreieck falsch herum");
            }
        Check(pieces[0].Vertices.All(v => v.Normal == Vector3.UnitZ), "Bildseite");
        // Bild: von vorn (von +z) gesehen rechts = +x, oben = v 0
        var right = pieces[0].Vertices.MaxBy(v => v.Position.X)!; var top = pieces[0].Vertices.MaxBy(v => v.Position.Y)!;
        Check(right.TextureCoordinates[0].X > 0.99f && top.TextureCoordinates[0].Y < 0.01f && MathF.Abs(top.Position.Y - 2.7f) < 0.01f, "Bild gespiegelt");
        var dds = File.ReadAllBytes(Path.Combine(dir, "max_height_38.dds"));
        Check(dds.Length == 128 + 4 * Enumerable.Range(0, 9).Sum(i => (256 >> i) * (256 >> i)) && BitConverter.ToInt32(dds, 28) == 9, $"{dds.Length} Bytes");
    }
    finally { Directory.Delete(root, true); }
    Check(HeightSignModel.Decimetres(3.8) == 38 && HeightSignModel.Decimetres(3.79) == 37 && HeightSignModel.Text(40) == "4,0m", "Rundung");
}

static void FootWaysUnderRoads()
{
    RoadEntry Way(string id, string hw, params double[][] p) => MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = hw });
    float Half(RunEntry x) => x.Highway == "path" ? 1.5f : 2.25f;
    double[][] Along(double x, double y, double from, double to) => Enumerable.Range(0, 9).Select(i => new double[] { x, y, from + (to - from) * i / 8 }).ToArray();
    Overlaps.CenterOf = _ => 0f;
    // Straße entlang x bei z = 0, Höhe 5; der Weg endet auf ihrer Mitte, 10 cm höher
    var road = Way("r", "track", [-50, 5, 0], [0, 5, 0], [50, 5, 0]);
    var roads = new List<RoadEntry> { road, Way("e", "path", Along(0, 5.1, -40, 0)) };
    Check(Overlaps.FootUnderRoads(roads, [], Half) == 1 && roads.Count == 2, "Ende auf der Straße nicht gefunden");
    var end = roads[1].Points[^1];
    Check(Math.Abs(end[2] + 2.25 - Overlaps.FootReach) < 0.15 && Math.Abs(end[1] - 5 + Overlaps.FootDrop) < 0.01, $"Ende bei z {end[2]:0.00}, Höhe {end[1]:0.00}");
    Check(Overlaps.FootUnderRoads(roads, [], Half) == 0, "zweiter Lauf kürzt noch einmal");
    // Weg quert die Straße: zwei Stücke, die Verbindung am hinteren Ende geht mit
    var cross = Way("c", "path", Along(10, 5, -40, 40)); var next = Way("n", "path", [10, 5, 40], [10, 5, 60]);
    roads = [road, cross, next]; var pairs = new List<(RoadEntry, RoadEntry)> { (cross, next) };
    Check(Overlaps.FootUnderRoads(roads, pairs, Half) == 1 && roads.Count == 4, $"{roads.Count} Wege nach der Querung");
    Check(roads[1].Points.Max(p => p[2]) < -1.5 && roads[2].Points.Min(p => p[2]) > 1.5 && pairs is [var pr] && pr.Item1 == roads[2] && pr.Item2 == next, "Querung falsch geteilt");
    // Brücke 6 m darüber und ein Weg, der die Straße geradeaus fortsetzt: unverändert
    roads = [road, Way("b", "path", Along(10, 11, -40, 40)), Way("f", "path", [50, 5, 0], [90, 5, 0])];
    Check(Overlaps.FootUnderRoads(roads, [], Half) == 0 && roads.Count == 3, "Weg über der Straße oder in ihrer Fortsetzung verändert");
    // Straße, zu kurz zum Umlegen (FootTees), endet auf dem Weg: er läuft durch, dort abgesenkt
    roads = [Way("s", "track", [-25, 5, 0], [0.5, 5, 0]), Way("d", "path", Along(0, 5, -40, 40))];
    Check(Overlaps.FootUnderRoads(roads, [], Half) == 1 && roads.Count == 2, "Weg am Straßenende geteilt");
    Check(roads[1].Points.Where(p => Math.Abs(p[2]) < 1.5).All(p => Math.Abs(p[1] - 5 + Overlaps.FootDrop) < 0.01) && roads[1].Points[0][1] == 5, "Weg am Straßenende nicht abgesenkt");
}

static void PushStaysOnItsSide()
{
    // Fußweg 8 m neben einer Fahrbahn bei z = 0 (nötig: 10,25 m), ein kurzer Weg dahinter macht die Stelle eng
    RoadEntry Line(string id, string hw, double z, double from, double to)
    {
        int n = (int)((to - from) / 5);
        return MakeRoad(id, Enumerable.Range(0, n + 1).Select(i => new double[] { from + i * 5, 0, z }).ToArray(), new RunEntry { From = 0, To = n, Highway = hw });
    }
    List<double> Push(params RoadEntry[] roads)
    {
        var way = Line("w", "path", -8, -100, 100);
        MinorPush.Apply([way, .. roads], run => (run.Highway == "secondary" ? 5.5f : 2.25f, 0f), [], [], tracks: true);
        return way.Points.Select(p => p[2]).ToList();
    }
    // zweite Fahrbahn bei z = 12: drüben wäre es auf ganzer Länge eng – der Weg bleibt, wo er ist
    var two = Push(Line("a", "secondary", 0, -100, 100), Line("b", "secondary", 12, -100, 100), Line("c", "service", -16, -10, 10));
    Check(two.Max() < -8, $"Weg auf der anderen Seite (z bis {two.Max():0.0})");
    // nur eine Fahrbahn, dahinter auf ganzer Länge ein Weg, dazwischen ist es zu eng: jenseits einer der beiden ist Platz
    var one = Push(Line("a", "secondary", 0, -100, 100), Line("c", "service", -12, -100, 100));
    Check(one.Min() > 8 || one.Max() < -16.5, $"Weg nicht auf eine freie Seite gewechselt (z {one.Min():0.0} … {one.Max():0.0})");
    // … ist dazwischen Platz für ihn, bleibt er dort, in der Mitte
    var gap = Push(Line("a", "secondary", 0, -100, 100), Line("c", "service", -16, -100, 100));
    Check(gap.All(z => Math.Abs(z + 9.6) < 0.15), $"Weg nicht in der Mitte zwischen beiden (z {gap.Min():0.0} … {gap.Max():0.0})");
    // nur eine kurze Engstelle: der Weg bleibt auf seiner Seite
    var spot = Push(Line("a", "secondary", 0, -100, 100), Line("c", "service", -16, -10, 10));
    Check(spot.Max() < -8, $"Weg wegen einer Engstelle auf der anderen Seite (z bis {spot.Max():0.0})");
}

static void PavedMeetsGravel()
{
    foreach (double len in new[] { 100.0, 25 })
        foreach (bool ends in new[] { true, false })
        {
            RoadEntry Way(string id, double[] far, RunEntry run, bool end)
            {
                double[][] pts = [[0, 0, 0], [far[0] / 2, 0, far[1] / 2], [far[0], 0, far[1]]];
                var e = MakeRoad(id, end ? pts.Reverse().ToArray() : pts, run); var node = new EndInfo { Kind = "node", OsmNode = 5 };
                e.Start = end ? new EndInfo { Kind = "cut" } : node; e.End = end ? node : new EndInfo { Kind = "cut" };
                return e;
            }
            RunEntry Gravel(long w) => new() { From = 0, To = 2, Highway = "track", Surface = "gravel", Role = "visible", OsmWays = [w] };
            var paved = Way("p", [-len, 0], new() { From = 0, To = 2, Highway = "track", Surface = "asphalt", Role = "visible", OsmWays = [1] }, ends);
            var roads = new List<RoadEntry> { paved, Way("g1", [80, 0], Gravel(2), false), Way("g2", [0, 80], Gravel(3), false) };
            int n = Junctions.PrepareGravelForks(roads);
            if (len < 50) { Check(n == 0 && paved.Runs.Count == 1 && paved.Points.Count == 3, "kurze Zufahrt verändert"); continue; }
            Check(n == 1 && Junctions.GravelForks.Contains(5) && paved.Runs.Count == 2, $"{n} Gabelungen, {paved.Runs.Count} Abschnitte");
            var gravel = ends ? paved.Runs[1] : paved.Runs[0]; var rest = ends ? paved.Runs[0] : paved.Runs[1];
            double L(RunEntry x) => Enumerable.Range(x.From, x.To - x.From).Sum(i => Math.Abs(paved.Points[i + 1][0] - paved.Points[i][0]));
            Check(Junctions.IsDirtTrack(gravel) && rest.Surface == "asphalt" && gravel.OsmWays.SequenceEqual([1L]) && Math.Abs(L(gravel) - Junctions.EndGravelWide) < 0.01, $"Schotter auf {L(gravel):0.0} m");
            Check(paved.Runs[0].From == 0 && paved.Runs[0].To == paved.Runs[1].From && paved.Runs[1].To == paved.Points.Count - 1, "Abschnitte lückenhaft");
        }
    Junctions.GravelForks.Clear();
}

static void TerrainBelowSaggingDeck()
{
    // Brücke von x 0 (Höhe 0) bis 60 (Höhe 4) über eine Straße bei x 40, 6 m darunter; in der Karte hängt sie bis 0,7 m durch
    var bridge = MakeRoad("b", [[-50, 0, 0], [0, 0, 0], [60, 4, 0], [90, 4, 0]], new RunEntry { From = 0, To = 1, Highway = "unclassified" }, new RunEntry { From = 1, To = 2, Highway = "unclassified", Bridge = true }, new RunEntry { From = 2, To = 3, Highway = "unclassified" });
    var low = MakeRoad("l", [[40, -4, -80], [40, -4, 80]], new RunEntry { From = 0, To = 1, Highway = "unclassified" });
    var cfg = MappingConfig.Load(ShippedMapping()); var roads = new List<RoadEntry> { bridge, low };
    var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(i => cfg.Resolve(r.Runs.First(x => x.From <= i && i < x.To))).ToArray());
    static float Deck(float x) => x is < 0 or > 60 ? Math.Clamp(x, 0, 60) / 15 : x / 15 - 0.7f * MathF.Sin(MathF.PI * x / 60);
    List<Vector3>? Written(RoadEntry r) => ReferenceEquals(r, bridge) ? Enumerable.Range(-25, 70).Select(k => new Vector3(k * 2, Deck(k * 2), 0)).ToList() : null;
    var with = Underpasses.Build(roads, styles, [], null, null, Written); var without = Underpasses.Build(roads, styles, []);
    Check(with.Count == 1 && without.Count == 1, "Unterführung fehlt");
    float worst = Enumerable.Range(1, 59).Max(x => with.Cap(x, 0, 5) - Deck(x)), before = Enumerable.Range(1, 59).Max(x => without.Cap(x, 0, 5) - Deck(x));
    Check(before > 0.3f && worst <= -0.14f, $"Gelände ohne Fahrbahnhöhe {before:+0.00;-0.00} m, mit ihr {worst:+0.00;-0.00} m zur Fahrbahn");
    // unter der unteren Straße unverändert, daneben weiter Böschung
    Check(with.Cap(40, 0, 5) == without.Cap(40, 0, 5) && with.Cap(10, 20, 5) > with.Cap(10, 0, 5), "Sohle oder Kegel verändert");
}

static void FlatGravelFork()
{
    foreach (var (deg, surface, end) in new[] { (30.0, "gravel", false), (30, "gravel", true), (30, "asphalt", false), (30, "asphalt", true), (60, "gravel", false) })
    {
        RoadEntry Way(string id, string surf, double a, bool rev, long way)
        {
            double c = Math.Cos(a * Math.PI / 180), z = Math.Sin(a * Math.PI / 180);
            var pts = new[] { 0.0, 40, 90, 150 }.Select(r => new double[] { r * c, r / 50, r * z }).ToArray(); if (rev) Array.Reverse(pts);
            var e = MakeRoad(id, pts, new RunEntry { From = 0, To = 3, Highway = "track", Surface = surf, Role = "visible", OsmWays = [way] });
            var node = new EndInfo { Kind = "node", OsmNode = 5 }; e.Start = rev ? new EndInfo { Kind = "cut" } : node; e.End = rev ? node : new EndInfo { Kind = "cut" };
            return e;
        }
        var side = Way("s", surface, deg, end, 3); var roads = new List<RoadEntry> { Way("a", "gravel", 180, false, 1), Way("b", "gravel", 0, end, 2), side };
        int n = Junctions.PrepareGravelForks(roads); string what = $"{deg}° {surface}{(end ? " rückwärts" : "")}";
        if (deg > Junctions.FlatFork) { Check(n == 1 && Junctions.ForksMoved == 0 && Junctions.GravelForks.Contains(5) && roads.Count == 3, $"{what}: verschoben"); continue; }
        Check(n == 1 && Junctions.ForksMoved == 1 && !Junctions.GravelForks.Contains(5) && roads.Count == 4, $"{what}: {n} Gabelungen, {Junctions.ForksMoved} verschoben, {roads.Count} Straßen");
        long at = Junctions.GravelForks.Single(); var p = side.Points.ToList(); if (end) p.Reverse();
        Check((end ? side.End : side.Start)!.OsmNode == at && roads.Count(r => r.Start?.OsmNode == at || r.End?.OsmNode == at) == 3, $"{what}: Straßen nicht am neuen Knoten");
        // beginnt auf dem Schotterweg, läuft quer hinaus und bleibt danach auf seiner Linie; keine Ecke über 30°
        Check(p[0][2] is > -0.01 and < 0.01 && p[0][0] is > 12 and < 40 && Math.Abs(p[1][0] - p[0][0]) < 0.01 && p[1][2] >= Junctions.GravelArm, $"{what}: Anfang {p[0][0]:0.0}/{p[0][2]:0.0} → {p[1][0]:0.0}/{p[1][2]:0.0}");
        Check(p.Skip(5).All(q => Math.Abs(q[2] - q[0] * Math.Tan(Math.PI / 6)) < 0.05) && Math.Abs(p[^1][0] - 150 * Math.Cos(Math.PI / 6)) < 0.01, $"{what}: nicht auf der Linie");
        Check(p.Zip(p.Skip(1), p.Skip(2)).All(q => Math.Acos(Math.Clamp(((q.Second[0] - q.First[0]) * (q.Third[0] - q.Second[0]) + (q.Second[2] - q.First[2]) * (q.Third[2] - q.Second[2])) / Math.Sqrt((Math.Pow(q.Second[0] - q.First[0], 2) + Math.Pow(q.Second[2] - q.First[2], 2)) * (Math.Pow(q.Third[0] - q.Second[0], 2) + Math.Pow(q.Third[2] - q.Second[2], 2))), -1, 1)) < 0.53), $"{what}: Ecke im Bogen");
        Check(side.Runs[0].From == 0 && side.Runs[^1].To == side.Points.Count - 1 && side.Runs.Zip(side.Runs.Skip(1), (x, y) => x.To == y.From && x.To > x.From).All(x => x), $"{what}: Abschnitte lückenhaft");
        Check(surface == "gravel" ? side.Runs.Count == 1 : side.Runs.Count == 2 && Junctions.IsDirtTrack(end ? side.Runs[1] : side.Runs[0]) && (end ? side.Runs[0] : side.Runs[1]).Surface == "asphalt", $"{what}: Belag");

        // Asphalt schräg (60°): Die Gabelung rückt einmal so weit, dass das Ende des Arms auf dem Weg liegt; der Rest am alten Knoten ist ein Weg
        var slant = Way("s", "asphalt", 60, end, 3); roads = [Way("a", "gravel", 180, false, 1), Way("b", "gravel", 0, end, 2), slant]; n = Junctions.PrepareGravelForks(roads);
        p = slant.Points.ToList(); if (end) p.Reverse();
        Check(n == 1 && Junctions.ForksMoved == 1 && roads.Count == 3 && p[0][0] is > 4 and < 5 && p[1][2] > Junctions.GravelArm - 1.1 && p[1][2] < Junctions.GravelArm + 0.5 && p.Skip(5).All(q => Math.Abs(q[2] - q[0] * Math.Tan(Math.PI / 3)) < 0.1), $"60° Asphalt: {roads.Count} Straßen, Anfang {p[0][0]:0.0}, Arm {p[1][0]:0.0}/{p[1][2]:0.0}");
    }
    Junctions.GravelForks.Clear();
}

static void FlatFourthTrack()
{
    foreach (var (deg, moved) in new[] { (22.0, true), (90, false) })
    {
        RoadEntry Way(string id, double a, double len)
        {
            double c = Math.Cos(a * Math.PI / 180), z = Math.Sin(a * Math.PI / 180);
            var e = MakeRoad(id, [[0, 0, 0], [len / 2 * c, 0, len / 2 * z], [len * c, 0, len * z]], new RunEntry { From = 0, To = 2, Highway = "track", Surface = "gravel", Role = "visible" });
            e.Start = new EndInfo { Kind = "node", OsmNode = 5 }; e.End = new EndInfo { Kind = "cut" }; e.LengthM = len;
            return e;
        }
        // West–Ost durch, einer nach Norden, der vierte flach neben dem östlichen
        var side = Way("s", deg, 80); var roads = new List<RoadEntry> { Way("w", 180, 150), Way("e", 0, 200), Way("n", -90, 60), side };
        Junctions.PrepareGravelForks(roads);
        int arms = roads.Count(r => r.Start?.OsmNode == 5) + roads.Count(r => r.End?.OsmNode == 5);
        Check(arms == (moved ? 3 : 4) && roads.Count == (moved ? 5 : 4) && Junctions.GravelForks.Count == (moved ? 2 : 1), $"{deg}°: {arms} Arme, {roads.Count} Straßen, {Junctions.GravelForks.Count} Gabelungen");
        // Platz für beide Prefabs
        if (moved) Check(side.Start!.OsmNode != 5 && side.Points[0][0] >= 2 * Junctions.GravelArm && Math.Abs(side.Points[0][2]) < 0.01, $"{deg}°: Abzweig bei {side.Points[0][0]:0.0}");
    }
    Junctions.GravelForks.Clear();
}

static void NarrowTeeByFirstMetres()
{
    // West–Ost gerade durch, die dritte geht 10 m nach Süden und biegt dann nach Südosten ab, die westliche nach Nordwesten:
    // über 40 m liegen sich diese beiden gegenüber
    foreach (var (node, type, small) in new[] { (5L, "ger4", true), (5, "ger1", false), (-5, "ger4", false) })
    {
        Junctions.Reset(); Junctions.PrepareGravelForks([]);
        RoadEntry Way(string id, params double[][] pts)
        {
            var e = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = "service" });
            e.Start = new EndInfo { Kind = "node", OsmNode = node }; e.End = new EndInfo { Kind = "cut" }; return e;
        }
        var roads = new List<RoadEntry> { Way("w", [0, 0, 0], [-12, 0, -6], [-40, 0, -45], [-90, 0, -90]), Way("e", [0, 0, 0], [25, 0, -2], [60, 0, -40], [80, 0, -90]), Way("s", [0, 0, 0], [0, 0, 10], [40, 0, 50], [80, 0, 90]) };
        var p = Junctions.Find(roads, (_, _) => type, []).Single();
        var side = p.Arms[2].Road.Id;
        Check(Junctions.SmallNodes.Contains(node) == small && side == (small ? "s" : "e"), $"{type} Knoten {node}: Seitenarm {side}");
        if (small) Check(p.Arms.Single(a => a.Road.Id == "s").Away is { X: 0, Y: 1 } && Junctions.TightGravel(p, roads[2]), "Richtung nicht nach den ersten Metern");
    }
    Junctions.Reset(); Junctions.PrepareGravelForks([]);
}

static void BranchReachesEdge()
{
    RoadEntry Way(string id, double deg, string hw = "residential")
    {
        double c = Math.Cos(deg * Math.PI / 180), z = Math.Sin(deg * Math.PI / 180);
        var e = MakeRoad(id, [[0, 1, 0], [30 * c, 1.5, 30 * z], [80 * c, 2, 80 * z]], new RunEntry { From = 0, To = 2, Highway = hw });
        e.Start = new EndInfo { Kind = "node", OsmNode = 5 }; e.End = new EndInfo { Kind = "cut" }; return e;
    }
    float Half(RunEntry r) => r.Highway == "track" ? 2.25f : 4;
    // flach (35°, 150°): läuft unter die andere Straße, dort auf ihrer Höhe und knapp darunter; die Richtung der Straße bleibt
    foreach (var (deg, hw, rev) in new[] { (35.0, "residential", false), (35, "residential", true), (150, "track", false) })
    {
        RoadEntry a = Way("a", 180), b = Way("b", 0), s = Way("s", deg, hw); a.Points.Reverse(); (a.Start, a.End) = (a.End, a.Start);
        if (rev) { s.Points.Reverse(); (s.Start, s.End) = (s.End, s.Start); }
        Overlaps.FlatMerges.Clear(); int n = Overlaps.TrimBranches([a, b, s], [(a, b)], Half, []);
        var p = rev ? Enumerable.Reverse(s.Points).ToList() : s.Points; double tan = Math.Abs(Math.Tan(deg * Math.PI / 180));
        Check(n == 1 && Overlaps.FlatMerges.Count == 1 && (rev ? s.End : s.Start)!.Kind == "trimmed" && Math.Abs(p[0][2]) < 2.5 && Math.Abs(p[^1][2]) > 30, $"{deg}° {hw}{(rev ? " rückwärts" : "")}: beginnt bei {p[0][0]:0.0}, {p[0][2]:0.0}");
        // solange die nähere Ecke auf der Straße liegt: 5 cm unter ihr
        var under = p.Where(q => q[2] - Half(s.Runs[0]) * Math.Abs(Math.Cos(deg * Math.PI / 180)) < 3.5).ToList();
        Check(under.Count >= 2 && under.All(q => Math.Abs(q[1] - (1 + Math.Abs(q[0]) / 60 - Overlaps.MergeDrop)) < 0.02) && Math.Abs(p[^1][1] - 2) < 0.01, $"{deg}°: Höhen {string.Join(" ", p.Select(q => $"{q[2]:0.0}:{q[1]:0.00}"))}");
        Check(s.Runs[0].From == 0 && s.Runs[^1].To == s.Points.Count - 1 && a.Points.Count == 3, $"{deg}°: Abschnitte");
    }
    foreach (var (deg, hw) in new[] { (90.0, "residential"), (70, "track"), (110, "residential") })
    {
        // a und b laufen durch, s zweigt ab
        RoadEntry a = Way("a", 180), b = Way("b", 0), s = Way("s", deg, hw); a.Points.Reverse(); (a.Start, a.End) = (a.End, a.Start);
        int n = Overlaps.TrimBranches([a, b, s], [(a, b)], Half, []);
        double d = s.Points[0][2], h = Half(s.Runs[0]) * Math.Abs(Math.Cos(deg * Math.PI / 180));       // Mitte und halbe Schräge der Stirnseite
        double gap = Math.Abs(deg - 90) <= 30 ? d - 4 : d - h - 4;
        Check(n == 1 && s.Start!.Kind == "trimmed" && gap is > -0.35 and < 0.35, $"{deg}° {hw}: Stirnseite {gap:0.00} m vor dem Rand");
        Check(Math.Abs(s.Points[0][1] - (1 + Math.Abs(s.Points[0][0]) / 60)) < 0.04 && a.Points.Count == 3 && b.Points[0][0] == 0, $"{deg}°: Höhe {s.Points[0][1]:0.00} oder durchgehende Straße verändert");
    }
    // ein Pfad, der von einem anderen abzweigt, reicht bis unter dessen Rand
    {
        RoadEntry a = Way("a", 180, "path"), b = Way("b", 0, "path"), s = Way("s", 90, "path"); a.Points.Reverse(); (a.Start, a.End) = (a.End, a.Start);
        int n = Overlaps.TrimBranches([a, b, s], [(a, b)], Half, []); double rim = Half(a.Runs[0]);
        Check(n == 1 && s.Points[0][2] < rim && s.Points[0][2] > rim - 1 && s.Points[0][1] < 1.05, $"Pfad endet {s.Points[0][2] - rim:0.00} m neben dem anderen, Höhe {s.Points[0][1]:0.00}");
        // sehr schmale Wege: bis zur Mitte
        a = Way("a", 180, "path"); b = Way("b", 0, "path"); s = Way("s", 90, "path"); a.Points.Reverse(); (a.Start, a.End) = (a.End, a.Start);
        Overlaps.TrimBranches([a, b, s], [(a, b)], _ => 0.6f, []);
        Check(s.Points[0][2] < 0.6 && s.Points[0][1] is > 1.01 and < 1.05 && s.Start!.Kind == "trimmed", $"schmaler Pfad endet {s.Points[0][2]:0.00} m neben der Mitte des anderen");
    }
    // ein Pfad, der am Ende eines Feldwegs seitlich abgeht: beginnt an seinem Seitenrand; geradeaus an der Stirnseite
    foreach (var (deg, x, side) in new[] { (90.0, -1.2, 2.0), (-90, -1.2, -2.0), (0, 0, 0) })
    {
        var t = MakeRoad("t", [[-60, 1, 0], [0, 1, 0]], MakeRun(0, 1, "track")); double c = Math.Cos(deg * Math.PI / 180), z = Math.Sin(deg * Math.PI / 180);
        var s = MakeRoad("s", [[0, 1, 0], [20 * c, 1, 20 * z]], MakeRun(0, 1, "path")); s.Start = new EndInfo { Kind = "cut" }; s.End = new EndInfo { Kind = "cut" };
        Check(Overlaps.FootFromRoadEnds([t, s], _ => 2.25f) == 1 && Math.Abs(s.Points[0][0] - x) < 0.01 && Math.Abs(s.Points[0][2] - side) < 0.01 && Math.Abs(s.Points[0][1] - 1) < 0.01, $"{deg}°: Pfad beginnt bei {s.Points[0][0]:0.00}, Höhe {s.Points[0][1]:0.00}");
    }
    // nur zwei Enden mit spitzem Knick: wie bisher ganz frei gekürzt
    {
        RoadEntry a = Way("a", 0), s = Way("s", 40);
        Overlaps.TrimBranches([a, s], [], Half, []);
        Check(s.Points[0][2] > 7 || a.Points[0][2] > 7 || a.Points[0][0] > 7, "Knick zweier Straßen anders gekürzt");
    }
}

static void BendBetweenPrefabs()
{
    foreach (var (bendZ, third, laid) in new[] { (-6.0, false, true), (-1, false, false), (-6, true, false) })
    {
        Junctions.Reset();
        // Prefab bei (0, 0), Straße nach Osten hinaus; Knick bei (3, bendZ), nächstes Prefab bei (20, 8)
        RoadEntry Way(string id, bool end, params double[][] pts)
        {
            var e = MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = "unclassified" });
            var node = new EndInfo { Kind = "node", OsmNode = 5 }; e.Start = end ? new EndInfo { Kind = "prefab" } : node; e.End = end ? node : new EndInfo { Kind = "prefab" }; return e;
        }
        var a = Way("a", true, [0, 0, 0], [3, 0.2, bendZ]); var b = Way("b", false, [3, 0.2, bendZ], [16, 0.8, 8], [20, 1, 8]);
        var roads = new List<RoadEntry> { a, b }; if (third) roads.Add(Way("c", false, [3, 0.2, bendZ], [3, 0, -60]));
        Junctions.PlacedEnds[a] = (new() { OsmNode = 1, Anchor = default, Def = Junctions.TR1, Arms = [new(a, Vector2.UnitX)], NodeOf = [0], Inward = [-Vector3.UnitX] }, 0);
        int n = Junctions.SmoothPlainChains(roads);
        Check(n == (laid ? 1 : 0), $"Knick {bendZ}{(third ? " mit Abzweig" : "")}: {n} Bögen");
        if (!laid) { Check(a.Points.Count == 2 && b.Points.Count == 3, "Linie verändert"); continue; }
        var p = a.Points.Concat(b.Points.Skip(1)).Select(q => new Vector2((float)q[0], (float)q[2])).ToList();
        float turn = p.Zip(p.Skip(1), p.Skip(2)).Max(t => MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(t.Second - t.First), Vector2.Normalize(t.Third - t.Second)), -1, 1))) * 180 / MathF.PI;
        Check(p[0] == Vector2.Zero && p[^1] == new Vector2(20, 8) && turn < 40 && a.Points[^1].SequenceEqual(b.Points[0]), $"Bogen mit Ecke {turn:0}° oder verschobenen Enden");
        Check(a.Runs is [{ From: 0 }] && a.Runs[0].To == a.Points.Count - 1 && b.Runs[0].To == b.Points.Count - 1, "Abschnitte lückenhaft");
    }
    Junctions.Reset();
}

// Straße ab dem Knoten: Punkte vom Knoten weg, bei rev umgekehrt gezeichnet
static RoadEntry FromNode(string id, long node, bool rev, string highway, string? surface, long far, params double[][] pts)
{
    var p = pts.Select(q => new double[] { q[0], q.Length > 2 ? q[2] : 0, q[1] }).ToArray(); if (rev) Array.Reverse(p);
    var e = MakeRoad(id, p, new RunEntry { From = 0, To = p.Length - 1, Highway = highway, Surface = surface, Role = "visible", OsmWays = [1] });
    var n = new EndInfo { Kind = "node", OsmNode = node }; var f = far == 0 ? new EndInfo { Kind = "cut" } : new EndInfo { Kind = "node", OsmNode = far };
    e.Start = rev ? f : n; e.End = rev ? n : f; return e;
}
static List<Vector2> Flat2(RoadEntry r, bool rev = false) { var l = r.Points.Select(q => new Vector2((float)q[0], (float)q[2])).ToList(); if (rev) l.Reverse(); return l; }
static float Corner(List<Vector2> p) => p.Zip(p.Skip(1), p.Skip(2)).Max(t => MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(t.Second - t.First), Vector2.Normalize(t.Third - t.Second)), -1, 1))) * 180 / MathF.PI;

static void RoadGoesIntoRoad()
{
    // Straße von Westen, sie knickt 18° ab; der Fußweg liegt genau gegenüber
    foreach (string way in new[] { "path", "footway", "cycleway" })
    {
        RoadEntry Way(string id, string hw, double x, double z)
        {
            var r = MakeRoad(id, [[0, 0, 0], [x, 0, z]], new RunEntry { From = 0, To = 1, Highway = hw });
            r.Start = new EndInfo { Kind = "node", OsmNode = 7 }; r.End = new EndInfo { Kind = "cut" }; return r;
        }
        var a = Way("a", "unclassified", -50, 0); var b = Way("b", "unclassified", 50, 16); var p = Way("p", way, 50, 0);
        var (pairs, _) = Connector.Plan([a, p, b]);
        Check(pairs is [var one] && new[] { one.From.Id, one.To.Id }.Order().SequenceEqual(["a", "b"]), $"{way}: verbunden {string.Join(", ", pairs.Select(x => x.From.Id + ">" + x.To.Id))}");
        // ohne andere Straße geht es im Fußweg weiter wie bisher
        a = Way("a", "unclassified", -50, 0); p = Way("p", way, 50, 0);
        Check(Connector.Plan([a, p]).Pairs.Count == 1, $"{way}: Straßenende nicht verbunden");
    }
}

static void KeepSurface()
{
    // von Süden: geradeaus ein Schotterweg, 40° nach rechts die Straße; ohne sie (90°) geht es in den Schotterweg
    foreach (bool bend in new[] { true, false })
    {
        RoadEntry s = FromNode("s", 5, true, "unclassified", null, 0, [0, 0], [0, 90]), t = FromNode("t", 5, false, "track", "gravel", 0, [0, 0], [0, -90]),
                  n = FromNode("n", 5, false, "unclassified", null, 0, [0, 0], bend ? [58, -69] : [90, 0]);
        var (pairs, _) = Connector.Plan([s, t, n]);
        Check(pairs.Count == 1 && pairs[0].From == s && pairs[0].To == (bend ? n : t), $"{(bend ? "Straße biegt ab" : "Straße quer")}: {string.Join(", ", pairs.Select(q => q.From.Id + ">" + q.To.Id))}");
    }
}

static void BranchesMoved()
{
    foreach (bool rev in new[] { false, true })
    {
        string what = rev ? " rückwärts" : "";
        // Straße Nord–Süd, der Schotterweg läuft 12 m westlich neben ihr her nach Norden
        Junctions.Reset(); Junctions.PrepareGravelForks([]);
        RoadEntry s = FromNode("s", 5, false, "unclassified", null, 0, [0, 0], [0, 120]), n = FromNode("n", 5, rev, "unclassified", null, 0, [0, 0], [0, -60], [0, -300]),
                  t = FromNode("t", 5, rev, "track", "gravel", 0, [0, 0], [-6, -30], [-12, -80], [-12, -200]);
        var roads = new List<RoadEntry> { s, n, t };
        Junctions.PrepareFieldTees(roads, []);
        Check(Junctions.BranchesParallel == 1 && Junctions.NearTees.Count == 1, $"{Junctions.BranchesParallel} Wege neben der Straße verlegt{what}");
        long tee = Junctions.NearTees.Single(); var p = Flat2(t, rev);
        Check((rev ? t.End : t.Start)!.OsmNode == tee && roads.Count(r => r.Start?.OsmNode == tee || r.End?.OsmNode == tee) == 3 && Junctions.FieldArms.Contains(t), "keine Einmündung am neuen Knoten" + what);
        // liegt auf der Straße, 11,8 m quer nach Westen, keine Ecke über 35°, später wieder die alte Linie; am alten Knoten bleibt eine Straße
        Check(MathF.Abs(p[0].X) < 0.01f && p[0].Y is < -14 and > -61 && Vector2.Distance(p[1], p[0] - new Vector2(Junctions.FieldArmLength, 0)) < 0.3f, $"Anfang {p[0]} → {p[1]}{what}");
        Check(Corner(p) < 35 && p.Skip(1).All(q => q.X < -7.5f) && p[^1] == new Vector2(-12, -200) && p.Any(q => MathF.Abs(q.X + 12) < 0.05f && q.Y > -130), $"Weg mit Ecke {Corner(p):0}° oder nicht auf seiner Linie{what}");
        Check(!roads.Any(r => r.Start?.OsmNode == 5 || r.End?.OsmNode == 5) && t.Runs[^1].To == t.Points.Count - 1, "Straße am alten Knoten nicht verbunden" + what);

        // zwei Wege westlich: der steile bleibt, der flache hängt an ihm
        Junctions.Reset(); Junctions.PrepareGravelForks([]);
        RoadEntry w = FromNode("w", 6, rev, "track", null, 0, [0, 0], [-20, 0], [-150, 5]), f = FromNode("f", 6, rev, "track", null, 0, [0, 0], [-30, -52], [-60, -104]);
        roads = [FromNode("s", 6, false, "unclassified", null, 0, [0, 0], [0, 120]), FromNode("n", 6, false, "unclassified", null, 0, [0, 0], [0, -120]), w, f];
        Junctions.PrepareFieldTees(roads, []);
        int forks = Junctions.PrepareGravelForks(roads); long fork = Junctions.GravelForks.SingleOrDefault(); var q0 = Flat2(f, rev);
        Check(Junctions.BranchesHung == 1 && forks == 1 && (rev ? f.End : f.Start)!.OsmNode == fork && roads.Count(r => r.Start?.OsmNode == 6 || r.End?.OsmNode == 6) == 3, $"zwei Wege auf einer Seite: {Junctions.BranchesHung} angehängt, {forks} Gabelungen{what}");
        Check(q0[0].X is < -19 and > -40 && MathF.Abs(q0[0].Y) < 1.5f && q0[1].Y < -7 && Corner(q0) < 35 && Vector2.Distance(q0[^1], new(-60, -104)) < 0.01f, $"flacher Weg beginnt bei {q0[0]}{what}");
        Check(Junctions.FieldTees.Contains(6) && Junctions.FieldArms.Count >= 1, "Einmündung des steilen Wegs fehlt" + what);
    }
    // Wege auf beiden Seiten sind eine Kreuzung, kein Fall dafür
    {
        var roads = new List<RoadEntry> { FromNode("s", 6, false, "unclassified", null, 0, [0, 0], [0, 120]), FromNode("n", 6, false, "unclassified", null, 0, [0, 0], [0, -120]),
                                          FromNode("w", 6, false, "track", null, 0, [0, 0], [-150, 0]), FromNode("e", 6, false, "track", null, 0, [0, 0], [100, -100]) };
        Junctions.PrepareFieldTees(roads, []);
        Check(Junctions.BranchesHung == 0, "Kreuzung zerlegt");
    }
    // Bögen: Anfang und Ende in den verlangten Richtungen, Radius eingehalten
    var (arc, turns) = Junctions.ArcLine(Vector2.Zero, -Vector2.UnitX, new(0, -40), -Vector2.UnitY, 9)!.Value;
    Check(arc[0] == Vector2.Zero && arc[^1] == new Vector2(0, -40) && arc.Min(q => q.X) is > -13 and < -8 && Corner(arc) < 32 && turns is > 1.6f and < 3.2f, $"Bogen {string.Join(" ", arc)} mit {turns:0.0} rad");
    Check(Junctions.ArcLine(Vector2.Zero, -Vector2.UnitX, new(0, -8), -Vector2.UnitY, 9) is null, "Bogen auf 8 m");
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
}

static void DirtSideMoved()
{
    // Landstraße bei (0, 0); asphaltierter Feldweg nach Süden, 10 m dahinter zweigt ein Schotterweg nach Osten ab und läuft 16 m daneben nach Süden
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
    RoadEntry link = FromNode("l", 1, false, "track", "asphalt", 2, [0, 0], [0, 10]), a = FromNode("a", 2, false, "track", "asphalt", 0, [0, 10], [0, 80], [0, 250]),
              t = FromNode("t", 2, true, "track", "gravel", 0, [0, 10], [10, 8], [17, 20], [18, 60], [18, 200]);
    var roads = new List<RoadEntry> { FromNode("m1", 1, false, "unclassified", null, 0, [0, 0], [200, 0]), FromNode("m2", 1, false, "unclassified", null, 0, [0, 0], [-200, 0]), link, a, t };
    Junctions.DirtThroughTees(roads);
    Check(Junctions.BranchesRoom == 1 && Junctions.DirtSides.Count == 1 && !Junctions.DirtSides.Contains(2), $"{Junctions.BranchesRoom} gerückt, Einmündungen an {string.Join(",", Junctions.DirtSides)}");
    long tee = Junctions.DirtSides.Single(); var p = Flat2(t, true);
    // Platz für beide Prefabs: 10 m bis zu ihrem Rand, dazwischen ein Reststück
    Check(t.End!.OsmNode == tee && MathF.Abs(p[0].X) < 0.01f && p[0].Y is > 25 and < 72 && MathF.Abs(p[1].X - Junctions.FieldArmLength) < 0.1f && Corner(p) < 35 && p[^1] == new Vector2(18, 200), $"Weg beginnt bei {p[0]} → {p[1]}");
    // das kurze Stück zur Landstraße und der Feldweg sind jetzt eine Straße
    var first = roads.Single(r => r != t && (r.Start?.OsmNode == tee && r.End?.OsmNode == 1 || r.End?.OsmNode == tee && r.Start?.OsmNode == 1));
    Check(Math.Abs(Interchanges.ArcLengthOf(first) - p[0].Y) < 0.5 && !roads.Any(r => r.Start?.OsmNode == 2 || r.End?.OsmNode == 2), "kurzes Stück nicht verbunden");
    Junctions.Reset(); Junctions.DirtThroughTees([]);
}

static void PavedTee()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    string Type(RoadEntry r, bool st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType;
    // befestigter Weg von Westen (28 m bis zur nächsten Kreuzung), Schotter nach Osten und Süden – bzw. der befestigte als Seitenarm
    foreach (var (hw, surface, side, len, unit) in new[] { ("service", (string?)null, false, 28.0, "mod_ger_42"), ("track", "paved", false, 28, "mod_ger_42"), ("track", "asphalt", false, 28, "mod_ger_45"), ("track", "asphalt", true, 28, "mod_ger_47"), ("track", "asphalt", false, 120, "dlc_blke_173") })
    {
        Junctions.Reset(); Junctions.PrepareFieldTees([], []);
        double[] far = side ? [0, -len] : [-len, 0];
        RoadEntry p = FromNode("p", 5, true, hw, surface, 7, [0, 0], far), a = FromNode("a", 5, false, "track", null, 0, [0, 0], [60, 4]), b = FromNode("b", 5, false, "track", null, 0, [0, 0], side ? [-70, 0] : [5, 70]);
        if (surface == "asphalt") p.Runs[0].Width = 6;     // breit
        var roads = new List<RoadEntry> { p, a, b };
        Junctions.PrepareGravelForks(roads); Junctions.DirtThroughTees(roads);
        string what = $"{hw} {surface}{(side ? " seitlich" : "")} {len:0} m";
        Check(Junctions.OnePavedNodes.Contains(5) == (len < 100) && Junctions.GravelForks.Contains(5) == len > 100, $"{what}: falsch eingeordnet");
        var plan = Junctions.Find(roads, Type, []).Single(q => q.OsmNode == 5);
        Check(plan.Def.Prefab.Unit == unit && (len > 100 || plan.Arms[2].Road == (side ? p : b)), $"{what}: {plan.Def.Prefab.Unit}, Seitenarm {plan.Arms[2].Road.Id}");
        if (len > 100) continue;
        // Übergänge nur an den Schotterwegen: schmal an ger4 und am schmalen Seitenarm, sonst breit
        Check(Junctions.FieldArms.SetEquals([a, b]) && p.Runs.All(x => !x.FieldArm) && Junctions.IsMinorWay(a.Runs[0]) == false, $"{what}: Übergänge an {string.Join(",", Junctions.FieldArms.Select(r => r.Id))}");
    }
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]); Junctions.DirtThroughTees([]);
}

static void ShortLinks()
{
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
    // Straße von Norden biegt nach Westen ab, geradeaus 30 m Schotter bis zu einer Gabelung
    List<RoadEntry> Build(double len) => [FromNode("n", 5, false, "unclassified", null, 0, [0, 0], [0, -90]), FromNode("w", 5, false, "unclassified", null, 0, [0, 0], [-120, 0]),
        FromNode("l", 5, false, "track", null, 6, [0, 0], [0, len]), FromNode("a", 6, false, "track", null, 0, [0, len], [0, len + 90]), FromNode("b", 6, false, "track", null, 0, [0, len], [-90, len])];
    foreach (var (len, ok) in new[] { (30.0, true), (15, false) })
    {
        var roads = Build(len); Junctions.PrepareFieldTees(roads, []); Junctions.PrepareGravelForks(roads); Junctions.DirtThroughTees(roads);
        Check(Junctions.GravelForks.Contains(6) && Junctions.DirtThrough.Contains(5) == ok, $"{len} m bis zur Gabelung: {(ok ? "nicht angeschlossen" : "zu kurz und doch geplant")}");
    }
    // Feldweg-Einmündung, deren Weg nach 17 m in eine Gabelung führt
    {
        var roads = new List<RoadEntry> { FromNode("s", 5, false, "unclassified", null, 0, [0, 0], [0, 90]), FromNode("n", 5, false, "unclassified", null, 0, [0, 0], [0, -90]),
            FromNode("l", 5, false, "track", null, 6, [0, 0], [17, 0]), FromNode("a", 6, false, "track", null, 0, [17, 0], [25, 90]), FromNode("b", 6, false, "track", null, 0, [17, 0], [25, -90]) };
        Junctions.PrepareFieldTees(roads, []);
        Check(Junctions.FieldTees.Contains(5), "Einmündung vor der Gabelung fehlt");
    }
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]); Junctions.DirtThroughTees([]);
}

static void ArmsEased()
{
    // Prefab-Arm bei (0, 0) nach Osten; die Straße springt auf 9 m um 8 m nach Süden und läuft weiter nach Osten
    static float Radius(List<Vector2> p, Vector2 o)
    {
        float best = 1e9f; var d = o;
        for (int i = 0; i + 1 < p.Count; i++) { var n = Vector2.Normalize(p[i + 1] - p[i]); float w = MathF.Acos(Math.Clamp(Vector2.Dot(d, n), -1, 1)); if (w > 0.02f) best = MathF.Min(best, Vector2.Distance(p[i], p[i + 1]) / (2 * MathF.Sin(i == 0 ? w : w / 2))); d = n; }
        return best;
    }
    foreach (var (jump, split, rev) in new[] { (8.0, false, false), (8, false, true), (8, true, false), (8, true, true), (0.5, false, false) })
    {
        double[][] pts = [[0, 0], [4, 0], [9, jump, 0.5], [30, jump, 1], [90, jump, 3]];
        var roads = new List<RoadEntry>(); RoadEntry a;
        if (split)
        {
            a = FromNode("a", 9, rev, "unclassified", null, 5, pts[..3]); roads.Add(a); roads.Add(FromNode("b", 5, rev, "unclassified", null, 0, pts[2..]));
        }
        else roads.Add(a = FromNode("a", 9, rev, "unclassified", null, 0, pts));
        if (rev) a.End = new EndInfo { Kind = "prefab" }; else a.Start = new EndInfo { Kind = "prefab" };
        var plan = new Junctions.Plan { OsmNode = 9, Anchor = default, Def = Junctions.TR1, Arms = [new(a, Vector2.UnitX)], NodeOf = [0], NodePos = [Vector3.Zero], Inward = [-Vector3.UnitX] };
        Junctions.EaseNodes.Clear(); Junctions.EaseNodes.Add(9);
        List<Vector2> All() => split ? [.. Flat2(roads[0], rev), .. Flat2(roads[1], rev).Skip(1)] : Flat2(a, rev);
        float before = Radius(All(), Vector2.UnitX); int n = Junctions.EaseArms(roads, [plan]); var p = All(); float after = Radius(p, Vector2.UnitX);
        string what = $"Versatz {jump} m{(split ? " über einen Knoten" : "")}{(rev ? " rückwärts" : "")}";
        if (jump < 1) { Check(n == 0 && p.Count == pts.Length, $"{what}: sanfter Arm verändert"); continue; }
        Check(n == 1 && after > 1.5f * before && after > 12, $"{what}: Radius {before:0.0} → {after:0.0} m");
        Check(p[0] == Vector2.Zero && p[^1] == new Vector2(90, 8) && p.All(q => q.Y is > -0.5f and < 8.5f), $"{what}: Enden verschoben oder über das Ziel hinaus");
        foreach (var r in roads)
            Check(r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1 && Enumerable.SequenceEqual(r.Points.Select(q => q[1]).Order(), rev ? r.Points.Select(q => q[1]).Reverse() : r.Points.Select(q => q[1])), $"{what}: Abschnitte oder Höhen von {r.Id}");
        if (split) Check((rev ? roads[0].Points[0] : roads[0].Points[^1]).SequenceEqual(rev ? roads[1].Points[^1] : roads[1].Points[0]), $"{what}: Lücke am Knoten");
        // andere Kreuzungen bleiben unberührt
        Junctions.EaseNodes.Clear(); Check(Junctions.EaseArms(roads, [plan]) == 0, "fremde Kreuzung verändert");
    }
}

static void TerrainMeetsGround()
{
    // drei Stücke einer Straße nach Osten, rechts (Süden) Gelände: 12 m breit, dann 6 m, dann wieder 12 m; im Abstand von 9 m liegt parallel eine zweite, tiefere
    var cfg = MappingConfig.Load(ShippedMapping()); var run = new RunEntry { From = 0, To = 3, Highway = "unclassified", Lanes = 2 }; var style = cfg.Resolve(run);
    float edge = TerrainClearance.Edges(style).R;
    var map = new Map(); var pieces = new List<Road>();
    pieces.Add(Road.Add(map, new Vector3(0, 2, 0), new Vector3(12, 2, 0), style.RoadType, 0, 12)); pieces.Add(pieces[0].Append(new Vector3(24, 2, 0))); pieces.Add(pieces[1].Append(new Vector3(36, 2, 0)));
    void Sheet(Road r, float width, Func<float, float> y)
    {
        r.Right.Terrain.Size = width; var q = r.Right.Terrain.QuadData; q.Cols = 3; q.Rows = 4; q.Offsets.Clear();
        for (int i = 0; i <= 3; i++) for (int j = 1; j <= 4; j++) { float d = width * (j - 1) / 3; q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(4 * i, y(d), edge + d) }); }
    }
    // das schmale Stück fällt steiler ab: am selben Punkt andere Höhe
    Sheet(pieces[0], 12, d => -0.05f * d); Sheet(pieces[1], 6, d => -0.2f * d); Sheet(pieces[2], 12, d => -0.05f * d);
    var a = MakeRoad("a", [[0, 2, 0], [12, 2, 0], [24, 2, 0], [36, 2, 0]], run.Span(0, 3));
    var roads = new List<RoadEntry> { a }; var first = new Dictionary<RoadEntry, Road> { [a] = pieces[0] }; var last = new Dictionary<RoadEntry, Road> { [a] = pieces[2] };
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [a] = [style, style, style] };
    float Y(Road r, int x, int row) => r.Node.Position.Y + r.Right.Terrain.QuadData.Offsets.Single(v => v.X == x && v.Y == row).Data.Y;
    // Reihe 2 des breiten Stücks (4 m) und Reihe 3 des schmalen (4 m) liegen aufeinander
    // (beide Schalter gelten für sich: die Stufen schließen sich auch ohne das Senken über fremden Fahrbahnen)
    TerrainSettle.Seams = false; bool none = TerrainSettle.Apply(roads, first, last, styles) is { Seams: 0, Points: 0 }; TerrainSettle.Seams = true;
    TerrainSettle.Enabled = false; var s = TerrainSettle.Apply(roads, first, last, styles); TerrainSettle.Enabled = true;
    Check(none && s.Seams == 2 && MathF.Abs(Y(pieces[0], 3, 2) - Y(pieces[1], 0, 3)) < 1e-3f && MathF.Abs(Y(pieces[0], 3, 2) - 1.2f) < 1e-3f && s.Points == 0, $"{s.Seams} Stufen, {Y(pieces[0], 3, 2):0.00}/{Y(pieces[1], 0, 3):0.00}");
    // Boden darunter: eben auf Höhe 0. Der Rand senkt sich dorthin, auch die freie Endspalte neben dem schmalen Stück; am Fahrbahnrand bleibt er
    var ground = Terrain.Add(map, new Vector3(-20, 0, 40), new Vector3(60, 0, 40), "grass", 60, 60);
    foreach (var side in new[] { ground.Left.Terrain, ground.Right.Terrain })
    {
        var q = side.QuadData; q.Cols = 1; q.Rows = 1; q.Offsets.Clear(); float z = side == ground.Left.Terrain ? -60 : 60;
        foreach (var (i, j) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) }) q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new Vector3(80 * i, 0, z * j) });
    }
    var e = TerrainEdges.Close(map, roads, first, last, styles);
    Check(e.Points > 0 && pieces.All(r => Enumerable.Range(0, 4).All(i => MathF.Abs(Y(r, i, 4)) < 0.05f && MathF.Abs(Y(r, i, 1) - 2) < 1e-3f)), $"Rand bei {string.Join(" ", pieces.Select(r => $"{Y(r, 1, 4):0.00}"))}");
    Check(MathF.Abs(Y(pieces[0], 3, 3)) < 0.05f && Y(pieces[0], 1, 3) > 1.4f, $"freie Endspalte {Y(pieces[0], 3, 3):0.00}, Mitte {Y(pieces[0], 1, 3):0.00}");
    // zweite Straße 10 m südlich, 0,8 m tiefer: Das Gelände der ersten liegt über ihr und wird gesenkt, ihre eigene Fahrbahn bleibt
    var map2 = new Map(); var up = Road.Add(map2, new Vector3(0, 2, 0), new Vector3(12, 2, 0), style.RoadType, 0, 12); Sheet(up, 12, _ => 0);
    var low = Road.Add(map2, new Vector3(0, 1.2f, 10), new Vector3(12, 1.2f, 10), style.RoadType, 0, 0);
    foreach (var side in new[] { low.Left, low.Right, up.Left }) side.Terrain.QuadData.Offsets.Clear();
    RoadEntry ea = MakeRoad("a", [[0, 2, 0], [12, 2, 0]], run.Span(0, 1)), eb = MakeRoad("b", [[0, 1.2, 10], [12, 1.2, 10]], run.Span(0, 1));
    TerrainSettle.Enabled = false; bool off = TerrainSettle.Apply([ea, eb], new() { [ea] = up, [eb] = low }, new() { [ea] = up, [eb] = low }, new() { [ea] = [style], [eb] = [style] }).Points == 0; TerrainSettle.Enabled = true;
    var r2 = TerrainSettle.Apply([ea, eb], new() { [ea] = up, [eb] = low }, new() { [ea] = up, [eb] = low }, new() { [ea] = [style], [eb] = [style] });
    // Höhe des Geländes zwischen den Reihen (alle 4 m ab dem Rand der ersten Straße) quer über die Fahrbahn der zweiten
    float Over(int i, float z) { float d = Math.Clamp((z - edge) / 4, 0, 2.999f); int j = 1 + (int)d; return Y(up, i, j) + (Y(up, i, j + 1) - Y(up, i, j)) * (d - (int)d); }
    float most = Enumerable.Range(0, 4).Max(i => Enumerable.Range(0, 30).Max(k => Over(i, 10 - edge + 0.2f + k * (2 * edge - 0.4f) / 29)));
    Check(off && r2.Points > 0 && r2.Max > 0.5f && most < 1.25f && Y(up, 1, 4) > 0.5f, $"Gelände bis {most:0.00} über der Fahrbahn auf 1,2; Reihen {Y(up, 1, 1):0.00} {Y(up, 1, 2):0.00} {Y(up, 1, 3):0.00} {Y(up, 1, 4):0.00}");
}

static void BendAvoidsHouses()
{
    // Prefab-Arm bei (0, 0) nach Norden, die Straße kommt aus Nordosten; der weite Bogen holt nach Nordwesten aus, dort steht ein Haus
    var houses = Driveways.Houses;
    try
    {
        foreach (var (house, rev, tighter) in new[] { (true, false, true), (true, true, true), (false, false, false) })
        {
            Junctions.Reset();
            RoadEntry Way(params double[][] pts) => FromNode("r", 1, rev, "residential", null, 0, pts);
            var osm = Way([0, 0], [20, -50], [40, -100], [40, -200]); var wide = Way([0, 0, 1], [0, -8], [0, -40], [14, -80], [40, -120], [40, -200]);
            Driveways.Houses = house ? [new BuildingEntry { Center = [-2, -45], Length = 10, Width = 8 }] : [];
            var r = MakeRoad("r", wide.Points.Select(q => (double[])q.Clone()).ToArray(), wide.Runs[0].Span(0, 5));
            Junctions.AvoidHouses(r, !rev, (osm.Points, osm.Runs), new(0, 1, 0), -Vector3.UnitZ, 70);
            var p = Flat2(r, rev); string what = $"{(house ? "Haus" : "frei")}{(rev ? " rückwärts" : "")}";
            Check(Junctions.HousesAvoided.Count == (tighter ? 1 : 0) && Driveways.HousesHit(r.Points, !rev, 150) == 0, $"{what}: {Junctions.HousesAvoided.Count} Bögen, {Driveways.HousesHit(r.Points, !rev, 150)} Häuser");
            if (!tighter) { Check(p.Count == 6, $"{what}: Bogen verändert"); continue; }
            // beginnt am Prefab in dessen Richtung, trifft früh wieder auf die Linie (y = 2,5 x), Abschnitte lückenlos, Höhe vom Prefab
            Check(p[0] == Vector2.Zero && MathF.Abs(p[1].X) < 1.5f && p[1].Y < -3 && Corner(p) < 30 && p.Any(q => q.Y > -75 && q.Y < -20 && MathF.Abs(q.Y + 2.5f * q.X) < 1) && p[^1] == new Vector2(40, -200), $"{what}: {string.Join(" ", p.Take(8))}");
            Check(r.Runs is [{ From: 0 }] && r.Runs[0].To == p.Count - 1 && Math.Abs((rev ? r.Points[^1] : r.Points[0])[1] - 1) < 1e-3, $"{what}: Abschnitte oder Höhe");
        }
    }
    finally { Driveways.Houses = houses; Junctions.Reset(); }
}

// Autobahn mit einer Anschlussstelle: nach Westen (z 0) Gabelung bei x 40…0, nach Osten (z 30) Einfädelung bei x 0…40, dazwischen eine
// Landstraße. „turn“ verbindet die Fahrbahnen im Osten, „turnWest“ im Westen; „exit“/„entry“ sind die Rampen, „more“ weitere Wege.
static (Map Map, List<RoadEntry> Roads, Dictionary<RoadEntry, ResolvedStyle[]> Styles, Dictionary<RoadEntry, Road> First, Dictionary<RoadEntry, Road> Last, Dictionary<string, Prefab> Forks) MapEndScene(
    bool local = true, bool turn = true, bool turnWest = false, params (string Id, string Highway, long From, long To, (float X, float Z)[] P)[] more)
{
    var cfg = MappingConfig.Load(ShippedMapping()); var map = new Map(); PrefabFootprint.Reset();
    var roads = new List<RoadEntry>(); var styles = new Dictionary<RoadEntry, ResolvedStyle[]>(); var first = new Dictionary<RoadEntry, Road>(); var last = new Dictionary<RoadEntry, Road>();
    EndInfo End(long n) => n == 0 ? new() { Kind = "cut" } : new() { Kind = "node", OsmNode = n };
    RoadEntry Way(string id, string highway, long from, long to, params (float X, float Z)[] p)
    {
        bool one = highway.StartsWith("motorway");
        var run = new RunEntry { Highway = highway, Oneway = one, Lanes = highway == "motorway_link" ? 1 : 2, Ref = highway == "motorway" ? "A 1" : null, OsmWays = [roads.Count + 1] };
        var e = MakeRoad(id, p.Select(q => new double[] { q.X, 0, q.Z }).ToArray(), run.Span(0, p.Length - 1)); e.Start = End(from); e.End = End(to);
        var style = cfg.Resolve(run); Road? r = null;
        for (int i = 1; i < p.Length; i++)
        {
            Vector3 a = new(p[i - 1].X, 0, p[i - 1].Z), b = new(p[i].X, 0, p[i].Z);
            r = r is null ? Road.Add(map, a, b, style.RoadType, 5, 5) : r.Append(b); r.ShowInUiMap = true; first.TryAdd(e, r); last[e] = r;
        }
        roads.Add(e); styles[e] = Enumerable.Repeat(style, p.Length - 1).ToArray(); return e;
    }
    // Knoten 0 und 1: durchgehende Fahrbahn (Anfang, Ende), 2: Rampe
    Prefab Fork(string name, Vector3 at, Vector3 way, Vector3 main, Vector3 ramp, params (int K, RoadEntry R, bool AtStart)[] arms)
    {
        var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
        foreach (var (q, d) in new[] { (at, way), (main, -way), (ramp, arms[2].AtStart ? -way : way) }) ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = q - at, Direction = d });
        var loc = Interchanges.CalibrateNodes(ppd, name, Quaternion.Identity);
        var pf = Prefab.Add(map, at, name, ppd, Interchanges.YawTo(ppd, name, loc[1] - loc[0], way));
        Check(Vector3.Distance(pf.Nodes[2].Position, ramp) < 0.01f && Vector3.Distance(pf.Nodes[1].Position, main) < 0.01f, $"{name}: Knoten {pf.Nodes[1].Position} {pf.Nodes[2].Position}");
        PrefabFootprint.Register(pf, ppd); pf.ShowInUiMap = true;
        foreach (var (k, r, start) in arms) pf.Attach((ushort)k, start ? first[r].Node : last[r].ForwardNode);
        return pf;
    }
    var w0 = Way("w0", "motorway", 4, 0, (400, 0), (40, 0)); var w1 = Way("w1", "motorway", 0, 7, (0, 0), (-400, 0), (-600, 0));
    var x1 = Way("exit", "motorway_link", 0, 1, (0, -15), (-80, -60));
    var e0 = Way("e0", "motorway", 8, 0, (-600, 30), (0, 30)); var e1 = Way("e1", "motorway", 0, 3, (40, 30), (400, 30));
    var o1 = Way("entry", "motorway_link", 2, 0, (-80, 90), (0, 45));
    if (local) Way("local", "secondary", 1, 2, (-80, -60), (-300, -60), (-300, -30), (-300, 90), (-80, 90));
    if (turn) Way("turn", "motorway_link", 3, 4, (400, 30), (440, 15), (400, 0));
    if (turnWest) Way("turnWest", "motorway_link", 7, 8, (-600, 0), (-640, 15), (-600, 30));
    foreach (var m in more) Way(m.Id, m.Highway, m.From, m.To, m.P);
    var f = Fork("mod_ger_17", new(40, 0, 0), -Vector3.UnitX, new(0, 0, 0), new(0, 0, -15), (0, w0, false), (1, w1, true), (2, x1, true));
    var j = Fork("mod_ger_18", new(0, 0, 30), Vector3.UnitX, new(40, 0, 30), new(0, 0, 45), (0, e0, false), (1, e1, true), (2, o1, false));
    return (map, roads, styles, first, last, new() { ["fork"] = f, ["merge"] = j });
}

static void MapEndAtLastExit()
{
    // Westlich der Anschlussstelle ein Rastplatz (Ab- und Auffahrt ohne Prefab), dann Kartenrand
    var (map, roads, styles, first, last, forks) = MapEndScene(more: ("rest", "motorway_link", 0, 0, [(-400, 0), (-450, -30), (-600, 0)]));
    var warn = new List<string>();
    var placed = MapEnds.Apply(map, roads, styles, first, last, [new() { Name = ["Testdorf"], Position = [30, 0] }, new() { Name = ["Fern"], Position = [900, 0] }], warn);
    string all = string.Join(" | ", MapEnds.Closures.Select(c => $"{c.Kind} {c.Road.Id} {c.A}→{c.B}"));
    Check(MapEnds.Closures.Select(c => (c.Kind, c.Road.Id)).Order().SequenceEqual([("gabel", "w1")]), all);
    var items = map.MapItems.Values.OfType<Buildings>().ToList();
    var block = items.Single(b => b.Name.ToString() == "scheme30"); Vector3 a = block.Node.Position, h = block.ForwardNode.Position;
    RoadEntry E(string id) => roads.Single(r => r.Id == id);
    var (l, rr) = TerrainClearance.Edges(styles[E("w1")][0]);
    // Fuß an der Trenninsel (rechts, Norden) kurz vor dem Ende der Gabel, Kopf am linken Rand weiter vorn (die Fahrt geht nach Westen)
    Check(a.X is > 1 and < 4 && MathF.Abs(a.Z + rr + MapEnds.Over) < 0.6f, $"Fuß {a}, Rand {rr}");
    Check(h.X is > 14 and < 26 && MathF.Abs(h.Z - l - MapEnds.Over) < 0.6f, $"Kopf {h}, Rand {l}");
    // Gegenrichtung: keine Sperre und keine Wand auf oder neben der Fahrbahn vom Kartenrand
    Check(items.All(b => b.Name.ToString() != "scheme18" && b.Node.Position.Z < 30 - l && b.ForwardNode.Position.Z < 30 - l), "Sperre in der Gegenrichtung");
    // Wände: neben der Ausfahrt vom Fuß aus und im Mittelstreifen vom Kopf am linken Rand der gesperrten Fahrbahn entlang; keine auf einer Fahrbahn, auf der es weitergeht
    var walls = items.Where(b => b.Name.ToString() == "scheme29").ToList();
    Check(walls.Any(w => w.Node.Position == a) && walls.Any(w => w.Node.Position == h && w.ForwardNode.Position.Z > l), $"{walls.Count} Wände");
    float ToRamp(Vector3 q) { var d = Vector2.Normalize(new(-80, -45)); var v = new Vector2(q.X, q.Z + 15); return v.X * -d.Y + v.Y * d.X; }   // + rechts
    Check(walls.Where(w => w.Node.Position.Z < -5 && w.ForwardNode.Position.X < 0).All(w => ToRamp(w.ForwardNode.Position) < -TerrainClearance.Edges(styles[E("exit")][0]).L), "Wand auf der Ausfahrt");
    // nicht mehr erreichbar: von der Karte, mit KI-Verkehr; der Rest bleibt
    Check(roads.All(r => first[r].ShowInUiMap) && MapEnds.Hide() == 5 && MapEnds.Hide() == 0, "von der Karte genommen");
    foreach (var r in roads)
        for (var it = first[r]; it is not null; it = ReferenceEquals(it, last[r]) ? null : it.ForwardNode.ForwardItem as Road)
            Check(it.ShowInUiMap == r.Id is not ("w1" or "e0" or "rest") && it.AiVehicles, $"{r.Id}: auf der Karte {it.ShowInUiMap}, KI {it.AiVehicles}");
    Check(forks.Values.All(p => p.ShowInUiMap), "Gabelung nicht auf der Karte");
    Check(warn.Count == 1 && warn[0].Contains("A 1 Richtung Westen ab Testdorf gesperrt") && warn[0].Contains(" km bis zum Ende"), string.Join(" | ", warn));
    Check(placed.Count == items.Count && placed.All(q => map.MapItems[q.Uid] is Buildings b && b.Name.ToString() == q.Scheme), $"{placed.Count} Einträge für {items.Count} Sperren");
    // abgeschaltet: nichts
    MapEnds.Enabled = false; var s2 = MapEndScene();
    try { Check(MapEnds.Apply(s2.Map, s2.Roads, s2.Styles, s2.First, s2.Last).Count == 0 && !s2.Map.MapItems.Values.OfType<Buildings>().Any(), "trotz Schalter gesperrt"); } finally { MapEnds.Enabled = true; }
}

static void MapEndOtherSides()
{
    string Run((Map Map, List<RoadEntry> Roads, Dictionary<RoadEntry, ResolvedStyle[]> Styles, Dictionary<RoadEntry, Road> First, Dictionary<RoadEntry, Road> Last, Dictionary<string, Prefab> Forks) s, List<string>? w = null)
    {
        MapEnds.Apply(s.Map, s.Roads, s.Styles, s.First, s.Last, null, w);
        return string.Join(", ", MapEnds.Closures.Select(c => $"{c.Kind} {c.Road.Id}").Order());
    }
    // Autobahn geht in beiden Richtungen weiter, die Rampen enden im Nichts: Sperre über die Ausfahrt, von der Trenninsel zum rechten Rand
    var s1 = MapEndScene(local: false, turnWest: true); string r1 = Run(s1);
    Check(r1 == "gabel exit", r1);
    var c1 = MapEnds.Closures.Single(c => c.Kind == "gabel");
    Check(c1.A.Z is < -8 and > -12 && c1.A.X is > 0 and < 6 && c1.B.X > c1.A.X + 6 && c1.B.Z < c1.A.Z - 3, $"Sperre {c1.A}→{c1.B}");
    // Fahrspuren der Autobahn (z −4,7…4,5) bleiben frei
    Check(s1.Map.MapItems.Values.OfType<Buildings>().All(b => new[] { b.Node, b.ForwardNode }.All(n => n.Position.Z is < -7.9f or > 5)), "Sperre auf der Autobahn");
    // Auffahrt von der Landstraße zur gesperrten Fahrbahn: an ihrem Anfang, neben der Landstraße
    var s2 = MapEndScene(more: ("up", "motorway_link", 0, 0, [(-300, -30), (-340, -20), (-400, 0)])); string r2 = Run(s2);
    Check(r2 == "auffahrt up, gabel w1", r2);
    var c2 = MapEnds.Closures.Single(c => c.Kind == "auffahrt"); float side = -300 - TerrainClearance.Edges(s2.Styles[s2.Roads.Single(r => r.Id == "local")][0]).R;
    Check(c2.A.X < side + 0.01f && c2.B.X < side + 0.01f && c2.A.X > -330 && Vector3.Distance(c2.A, c2.B) is > 7 and < 12, $"Sperre {c2.A}→{c2.B}, Rand der Landstraße {side}");
    // Feldweg, der nur an der gesperrten Fahrbahn endet: Sackgasse; ist sie nicht gesperrt, ist sie ein Ausweg
    foreach (bool on in new[] { true, false })
    {
        var s5 = MapEndScene(more: ("byway", "track", 9, 7, [(440, 15), (440, -200), (-600, -200), (-600, 0)]));
        MapEnds.Enabled = on; try { Run(s5); } finally { MapEnds.Enabled = true; }
        var d5 = DeadEnds.Apply(s5.Map, s5.Roads, s5.Styles, s5.First, s5.Last).Where(x => x.Road == "byway").ToList();
        Check(d5.Count == (on ? 1 : 0) && d5.All(x => x.X > 400), $"Nebenweg: {d5.Count} Sperren, Autobahn gesperrt: {on}");
    }
    // ohne Runde gibt es keine letzte Ausfahrt
    var w3 = new List<string>(); string r3 = Run(MapEndScene(turn: false), w3); Check(r3 == "" && w3.Single().Contains("keine Runde"), r3 + string.Join(" | ", w3));
    // eine Firma hinter der Ausfahrt ohne Rückweg: Ausfahrt bleibt offen
    var s4 = MapEndScene(local: false, turnWest: true, more: ("yard", "service", 1, 0, [(-80, -60), (-200, -60)]));
    var yard = Prefab.Add(s4.Map, new Vector3(-185, 0, -100), "at_0j005", DepotPpd());
    yard.Attach(1, s4.Last[s4.Roads.Single(r => r.Id == "yard")].ForwardNode); string r4 = Run(s4);
    Check(yard.SlaveItems.OfType<Company>().Any() && r4 == "", r4);
}

static RoadEntry NodeRoad(string id, string highway, string role, long? a, long? b, params double[][] p)
{
    var r = MakeRoad(id, p, MakeRun(0, p.Length - 1, highway, role));
    r.Start = a is null ? new() { Kind = "cut" } : new() { Kind = "node", OsmNode = a };
    r.End = b is null ? new() { Kind = "cut" } : new() { Kind = "node", OsmNode = b };
    return r;
}

static void RoadRunsOnIntoRoad()
{
    // Erlenweg an der Gärtnerei: Wohnstraße mit 24° Knick, die Zufahrt liegt nur 2° neben der Geraden
    static double[] At(double az, double d) => [Math.Sin(az * Math.PI / 180) * d, 5, -Math.Cos(az * Math.PI / 180) * d];
    List<RoadEntry> Net(string third, double bend) => [NodeRoad("a", "residential", "visible", null, 1, At(53, 80), At(0, 0)),
        NodeRoad("b", "residential", "visible", 1, null, At(0, 0), At(233 + bend, 80)), NodeRoad("s", third, "visible", 1, null, At(0, 0), At(235, 40))];
    string Pair(List<RoadEntry> l) => string.Join(",", Connector.Plan(l).Pairs.Select(q => string.Concat(new[] { q.From.Id, q.To.Id }.Order())));
    Check(Pair(Net("service", 24)) == "ab" && Pair(Net("track", 24)) == "ab", "Straße geht in die Zufahrt über");
    Check(Pair(Net("residential", 24)) == "as", "unter gleichen Straßen zählt der kleinere Knick");
    Check(Pair(Net("service", 40)) == "as", "bei 40° Knick läuft die Straße in die Zufahrt");
}

static void SightRestJoined()
{
    // befahrbar bis (0,0), dahinter Sichtstück; am anderen Ende hängt noch eins
    var roads = new List<RoadEntry> { NodeRoad("v", "secondary", "visible", -1_000_000_001, 5, [0, 5, 0], [100, 5, 0]), NodeRoad("c", "secondary", "connector", -1_000_000_001, 6, [0, 5, 0], [-50, 5, 0]),
                                      NodeRoad("w", "secondary", "visible", 5, null, [100, 5, 0], [200, 5, 0]) };
    Check(Junctions.JoinSight(roads) == 1 && string.Join(",", roads.Select(r => r.Id).Order()) == "c,w", string.Join(",", roads.Select(r => r.Id)));
    var c = roads.Single(r => r.Id == "c");
    Check(c.Role == "connector" && c.Points.Count == 3 && Math.Abs(c.LengthM - 150) < 0.01 && new[] { c.Start!.OsmNode, c.End!.OsmNode }.Order().SequenceEqual([5, 6]), $"{c.Role}, {c.Points.Count} Punkte, {c.LengthM} m");
    Check(c.Runs.Count == 2 && c.Runs.All(x => x.Role == (c.Points[x.From][0] + c.Points[x.To][0] < 0 ? "connector" : "visible")), "Rollen der Abschnitte vertauscht");
    // geschnitten mitten in einer Geraden: der Punkt entfällt, die Grenze der Rollen rückt zum näheren Nachbarn
    (int Points, double Edge) Cut(double x, double z = 0, double y = 5, long way = 7)
    {
        var a = NodeRoad("c", "secondary", "connector", 6, -1_000_000_002, [-80, 5, 40], [-40, 5, 0], [x, y, z]); var b = NodeRoad("v", "secondary", "visible", -1_000_000_002, 8, [x, y, z], [40, 5, 0], [80, 5, 40]);
        a.Runs[0].OsmWays = [7]; b.Runs[0].OsmWays = [way];
        List<RoadEntry> l = [b, a];
        Check(Junctions.JoinSight(l) == 1 && l is [{ Id: "c" }] && a.Runs is [{ From: 0, Role: "connector" }, { Role: "visible" }] && a.Runs[0].To == a.Runs[1].From && a.Runs[1].To == a.Points.Count - 1, "Abschnitte lückenhaft");
        return (a.Points.Count, a.Points[a.Runs[0].To][0]);
    }
    Check(Cut(-10) == (4, -40) && Cut(10) == (4, 40), $"Schnittpunkt bleibt: {Cut(-10)}, {Cut(10)}");
    Check(Cut(10, z: 2) == (5, 10) && Cut(10, y: 7) == (5, 10) && Cut(10, way: 9) == (5, 10), "Punkt der Straße entfallen");
    // Einbahnstraßen: nur, wo die eine endet und die andere beginnt
    List<RoadEntry> One(bool turned)
    {
        var a = NodeRoad("c", "secondary", "connector", 6, 7, [-50, 5, 0], [0, 5, 0]); var b = turned ? NodeRoad("v", "secondary", "visible", 8, 7, [80, 5, 0], [0, 5, 0]) : NodeRoad("v", "secondary", "visible", 7, 8, [0, 5, 0], [80, 5, 0]);
        a.Runs[0].Oneway = b.Runs[0].Oneway = true; return [b, a];
    }
    var on = One(false);
    Check(Junctions.JoinSight(on) == 1 && on is [{ Id: "c" }] && on[0].Points[0][0] == -50 && on[0].Points[^1][0] == 80, "Einbahnstraße umgedreht oder nicht verbunden");
    Check(Junctions.JoinSight(One(true)) == 0, "zwei gegeneinander laufende Einbahnstraßen verbunden");
    // dritte Straße am Knoten: Kreuzung
    var tee = new List<RoadEntry> { NodeRoad("v", "secondary", "visible", 7, 5, [0, 5, 0], [100, 5, 0]), NodeRoad("c", "secondary", "connector", 7, 6, [0, 5, 0], [-50, 5, 0]), NodeRoad("s", "service", "visible", 7, 9, [0, 5, 0], [0, 5, 60]) };
    Check(Junctions.JoinSight(tee) == 0 && tee.Count == 3, "an einer Kreuzung verbunden");
}

static void RoadEndsInBuilding()
{
    // Halle 40 × 20 m um (60, 0), ihre Wand steht bei x = 40
    List<BuildingEntry> hall = [new() { Osm = "w1", Kind = "industrial", Center = [60, 0], Length = 40, Width = 20, Angle = 0, Area = 800 }];
    foreach (bool atStart in new[] { true, false })
    {
        double[][] line = [[0, 5, 0], [30, 5, 0], [60, 5, 0]];
        var r = atStart ? NodeRoad("r", "service", "visible", 2, 1, line.Reverse().ToArray()) : NodeRoad("r", "service", "visible", 1, 2, line);
        var roads = new List<RoadEntry> { r, NodeRoad("m", "tertiary", "visible", 1, null, [0, 5, 0], [0, 5, 90]) };
        Check(OsmBuildings.EndsBeforeWalls(roads, hall) == (1, 0) && roads.Count == 2, "nicht gekürzt");
        Check(Math.Abs(r.Points.Max(p => p[0]) - 39) <= 0.5 && r.Points.Min(p => p[0]) == 0 && r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1, $"Ende bei {r.Points.Max(p => p[0]):0.0}");
    }
    // nur 12 m bis zur Wand: das Sichtstück entfällt, eine befahrbare Straße wird nur gekürzt
    List<RoadEntry> Short(string role) => [NodeRoad("r", "service", role, 1, 2, [28, 5, 0], [60, 5, 0]), NodeRoad("m", "tertiary", role, 1, null, [28, 5, 0], [28, 5, 90])];
    var seen = Short("visible"); var drive = Short("connector");
    Check(OsmBuildings.EndsBeforeWalls(seen, hall) == (0, 1) && seen is [{ Id: "m" }], "kurzer Rest bleibt stehen");
    Check(OsmBuildings.EndsBeforeWalls(drive, hall) == (1, 0) && drive.Count == 2, "befahrbare Straße entfallen");
    // Depot (eigener Knoten), durchgehende Straße, Fußweg zum Eingang, Straße neben der Halle: bleiben
    List<RoadEntry> keep = [NodeRoad("depot", "service", "connector", 1, -1_700_000, [0, 5, 0], [60, 5, 0]), NodeRoad("a", "service", "visible", 3, 4, [0, 5, 2], [60, 5, 2]), NodeRoad("b", "service", "visible", 4, 5, [60, 5, 2], [120, 5, 2]),
                            NodeRoad("foot", "footway", "visible", 6, 7, [0, 5, 4], [60, 5, 4]), NodeRoad("side", "service", "visible", 8, 9, [0, 5, 14], [60, 5, 14])];
    var before = keep.Select(r => r.Points.Count + r.Points[^1][0]).ToList();
    Check(OsmBuildings.EndsBeforeWalls(keep, hall) == (0, 0) && keep.Select(r => r.Points.Count + r.Points[^1][0]).SequenceEqual(before), "Straße gekürzt, die nicht im Gebäude endet");
}

static void BuildingsBesideJunction()
{
    try
    {
        var (map, _, _) = SignTee(new() { Highway = "unclassified", Lanes = 2 }, new() { Highway = "unclassified", Lanes = 2 });
        var cat = BuildingCatalog.Load(ShippedBuildings());
        // Spurmitte entlang x bei z = 0, Fläche 6 m daneben (Vorgabe für große Kreuzungen)
        List<(Vector2, float)> room = [.. Enumerable.Range(-10, 21).Select(x => (new Vector2(x, 0), PrefabFootprint.SurfaceReach("mod_ger_67") + OsmBuildings.RoadGap))];
        // Kanten des Modells quer zur Straße
        (float Min, float Max) Box()
        {
            var z = map.MapItems.Values.OfType<Model>().SelectMany(m =>
            {
                var (lo, hi) = Kdop.ModelBoxes[m];
                return new[] { lo, hi, new(lo.X, 0, hi.Z), new(hi.X, 0, lo.Z) }.Select(v => (Vector3.Transform(v * m.Scale, m.Node.Rotation) + m.Node.Position).Z);
            }).ToList();
            return (z.Min(), z.Max());
        }
        (int Placed, float Z) Put(double z, double l = 12, double w = 9, params RoadEntry[] roads)
        {
            foreach (var old in map.MapItems.Values.OfType<Model>().ToList()) map.Delete(old);
            var input = new IntermediateFile { Format = IntermediateFile.ExpectedFormat, Version = 1, Buildings = [new() { Osm = "w1", Kind = "house", Center = [0, z], Length = l, Width = w, Angle = 0, Area = l * w, Street = [0, 1] }] };
            var styles = roads.ToDictionary(r => r, r => Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(r.Runs[0]), r.Points.Count - 1).ToArray());
            var res = OsmBuildings.Apply(map, input, [.. roads], styles, cat, room, (_, _) => 0f);
            if (res.Placed == 0) return (0, 0);
            var (lo, hi) = Box(); return (res.Placed, (lo + hi) / 2);
        }
        // Wand 8,5 m neben der Spur: bleibt (früher erst ab 12,5 m)
        var ok = Put(-13); Check(ok.Placed == 1 && MathF.Abs(ok.Z + 13) < 0.1f, $"Haus {ok}");
        // Wand 5,5 m daneben: 3 m zur Seite; mitten auf der Kreuzung: keins
        var moved = Put(-10); Check(moved.Placed == 1 && moved.Z is < -12.4f and > -16.1f, $"Haus {moved}");
        Check(Put(0).Placed == 0, "Haus auf der Kreuzung");
        // Straße endet 1 m vor der Wand: Das Haus weicht ihr nicht; läuft sie weiter, rückt es weg
        var end = NodeRoad("e", "service", "visible", 1, 2, [0, 0, -90], [0, 0, -45.5]);
        var stay = Put(-40, roads: end); Check(stay.Placed == 1 && MathF.Abs(stay.Z + 40) < 0.1f, $"Haus am Straßenende {stay}");
        var pass = NodeRoad("p", "service", "visible", 1, 2, [-60, 0, -45.5], [60, 0, -45.5]);
        var away = Put(-40, roads: pass); Check(away.Placed == 1 && away.Z > -38.1f, $"Haus an der Straße {away}");
        // Straße durch den Rand eines breiten Hauses, 3 m zur Seite reichen nicht: an dieser Seite gekürzt, die andere Wand bleibt stehen
        var edge = NodeRoad("k", "service", "visible", 1, 2, [-60, 0, -34], [60, 0, -34]);
        var cut = Put(-40.5, 24, 14, edge); var box = Box();
        Check(cut.Placed == 1 && OsmBuildings.Cut == 1 && OsmBuildings.Shifted == 0 && MathF.Abs(box.Min + 47.5f) < 0.2f && box.Max is < -36f and > -39.5f, $"Haus an der Straße: {box}, gekürzt {OsmBuildings.Cut}, verschoben {OsmBuildings.Shifted}");
        Check(PrefabFootprint.SurfaceReach("mod_ger_42") == 2f, "schmale Kreuzung");
    }
    finally { PrefabFootprint.Reset(); }
}

static void RoadJoinedAcrossFootway()
{
    // Einmündung bei z = 0, 5 m dahinter quert ein Fußweg
    List<RoadEntry> Net(double at, params RoadEntry[] more) => [NodeRoad("a", "service", "visible", 1, 2, [0, 5, 0], [0, 5, at]), NodeRoad("b", "service", "visible", 2, 3, [0, 5, at], [0, 5, 150]),
        NodeRoad("m", "tertiary", "visible", 1, 4, [0, 5, 0], [90, 5, 0]), NodeRoad("f", "path", "visible", 2, 5, [0, 5, at], [50, 5, at]), .. more];
    var l = Net(5, NodeRoad("g", "path", "visible", 6, 2, [-50, 5, 5], [0, 5, 5]));
    Check(Junctions.JoinAcrossFoot(l) == 1 && l.Count == 3 && l.Single(r => r.Runs[0].Highway == "path").LengthM is > 99.9 and < 100.1 && l.Single(r => r.Runs[0].Highway == "service") is { } s && Math.Abs(s.LengthM - 150) < 0.1 && s.Runs is [{ From: 0 }] && s.Runs[0].To == s.Points.Count - 1, "nicht verbunden");
    Check(Junctions.JoinAcrossFoot(Net(60)) == 0, "langer Arm verbunden");
    Check(Junctions.JoinAcrossFoot(Net(5, NodeRoad("x", "service", "visible", 2, 7, [0, 5, 5], [-60, 5, 5]))) == 0, "Kreuzung zugedeckt");
    var plain = Net(5); plain.RemoveAt(3); Check(Junctions.JoinAcrossFoot(plain) == 0, "ohne Fußweg verbunden");
    // Weg über die Fläche einer Einmündung (Knoten auf 5 m): liegt dort darunter, weiter weg nicht
    var way = NodeRoad("w", "path", "visible", 1, 2, [-60, 5.1, 8], [60, 5.1, 8]); var far = NodeRoad("v", "path", "visible", 3, 4, [-60, 5.1, 60], [60, 5.1, 60]);
    int sunk = Overlaps.FootUnderPrefabs([way, far], [new(NodeRoad("l1", "service", "visible", null, null, [-15, 5, 2.25], [15, 5, 2.25]), 3), new(NodeRoad("l2", "service", "visible", null, null, [0, 5, 2], [0, 5, 15]), 3)]);
    Check(sunk == 1 && far.Points.All(p => p[1] == 5.1), $"{sunk} Stellen: {string.Join(" ", way.Points.Select(p => $"{p[0]:0}:{p[1]:0.00}"))}");
    Check(way.Points.Where(p => Math.Abs(p[0]) < 5).All(p => p[1] <= 4.89) && way.Points[0][1] == 5.1 && way.Points[^1][1] == 5.1, $"Weg auf der Kreuzung: {string.Join(" ", way.Points.Select(p => $"{p[0]:0}:{p[1]:0.00}"))}");
    // Wege, die 3 m vor der Fahrbahn (Rand 4 m neben der Linie) bzw. vor der Spur einer Kreuzung aufhören, bis 0,5 m unter ihren Rand; einer, der
    // an der Straße entlangläuft, einer an einem durchgehenden Weg und ein offenes Ende bleiben. Zwei enden am selben Punkt: der quer zur Straße
    var street = NodeRoad("s", "tertiary", "core", 10, 11, [-200, 5, 0], [200, 5, 0]); static float Half(RunEntry x) => x.Highway == "tertiary" ? 4 : 1.5f;
    RoadEntry ahead = NodeRoad("a", "path", "visible", 20, 21, [0, 5.2, 60], [2, 5.2, 7]), arm = NodeRoad("b", "path", "visible", 22, 23, [100, 5, 114.5], [56, 5, 104]), beside = NodeRoad("c", "path", "visible", 24, 25, [30, 5, 7], [90, 5, 7]),
              cross = NodeRoad("d", "path", "visible", 26, 27, [-50, 5, 60], [-50, 5, 8]), across = NodeRoad("e", "path", "visible", 28, 29, [-90, 5, 7.5], [-20, 5, 7.5]), open = NodeRoad("f", "path", "visible", 30, null, [-120, 5, 60], [-120, 5, 7]);
    var turn = new JunctionLane(NodeRoad("l", "service", "visible", null, null, [50, 5, 100], [50, 5, 120]), 3);
    RoadEntry square = NodeRoad("g", "path", "visible", 40, 41, [150, 5, 60], [150, 5, 8]), aslant = NodeRoad("h", "path", "visible", 42, 41, [120, 5, 25], [149, 5, 8]);
    int closed = Overlaps.CloseFootGaps([street, ahead, arm, beside, cross, across, open, aslant, square], [], [turn], Half);
    Check(closed == 3 && ahead.Points.Count == 3 && Math.Abs(ahead.Points[^1][2] - 3.5) < 0.3 && Math.Abs(ahead.Points[^1][1] - 4.88) < 0.01 && ahead.Runs[^1].To == 2 && arm.Points[^1][0] is > 50.9 and < 51.4,
        $"{closed} verlängert, bis {ahead.Points[^1][2]:0.0} und {arm.Points[^1][0]:0.0}");
    Check(square.Points.Count == 3 && new[] { beside, cross, across, open, aslant }.All(r => r.Points.Count == 2), "falsches Ende verlängert");
}

static void EndsBesideStep()
{
    // Sichtstraße von Osten endet 6 m neben einer Fahrbahn, die h m tiefer oder höher liegt
    (int N, double X, List<RoadEntry> Roads) End(double h, long? node = null, bool bridge = false)
    {
        var r = NodeRoad("r", "track", "visible", 9, node, [100, 5, 0], [6, 5, 0]); var m = NodeRoad("m", "motorway", "core", 1, 2, [0, 5 - h, -100], [0, 5 - h, 100]);
        m.Runs[0].Bridge = bridge;
        List<RoadEntry> l = [r, m]; if (node is not null) l.Add(NodeRoad("t", "track", "visible", node, 10, [6, 5, 0], [6, 5, 60]));
        int n = Overlaps.StepEnds(l, x => x.Highway == "motorway" ? 5 : 2);
        return (n, r.Points.Min(p => p[0]), l);
    }
    foreach (double h in new[] { 2.0, -2.0 })
    {
        var (n, x, l) = End(h);
        // 5 + 2 m Fahrbahnen und 3 m Böschung (1 : 1,5)
        Check(n == 1 && x is >= 9.9 and <= 10.6 && Math.Abs(l[0].LengthM - (100 - x)) < 0.1, $"Stufe {h} m: {n}, Ende {x:0.0} m daneben");
        Check(l[1].Points is [[0, _, -100], [0, _, 100]], "durchgehende Straße gekürzt");
    }
    Check(End(0.3) is (0, 6, _), "fast auf gleicher Höhe gekürzt");
    Check(End(6) is (0, 6, _), "auf einer Brücke gekürzt");
    Check(End(2, bridge: true) is (0, 6, _), "neben einer Brücke gekürzt");
    Check(End(2, node: 7) is (0, 6, _), "Ende mit Anschluss gekürzt");
    // Fahrbahn mit 6 % Gefälle, das Ende liegt auf ihrer Höhe: 20 m weiter ist sie 1,2 m höher, das zählt nicht
    var stub = NodeRoad("s", "track", "visible", 9, null, [100, 5, 0], [6, 5, 0]); var slope = NodeRoad("m", "motorway", "core", 1, 2, [.. Enumerable.Range(-5, 11).Select(i => new double[] { 0, 5 + 1.2 * i, 20 * i })]);
    Check(Overlaps.StepEnds([stub, slope], x => x.Highway == "motorway" ? 5 : 2) == 0, "neben einer Fahrbahn im Gefälle gekürzt");
}

static void CulvertAtJunction()
{
    // Zufahrt mit Brücke ab 6 m hinter der Einmündung
    List<RoadEntry> Net(double from, double to, params RoadEntry[] more)
    {
        var r = NodeRoad("r", "service", "visible", 1, 2, [0, 5, 0], [0, 5, -from], [0, 5, -to], [0, 5, -120]);
        r.Runs = [MakeRun(0, 1, "service"), MakeRun(1, 2, "service", bridge: true), MakeRun(2, 3, "service")];
        r.Runs[1].Layer = 1;
        return [r, NodeRoad("a", "tertiary", "visible", 1, 3, [0, 5, 0], [100, 5, 0]), NodeRoad("b", "tertiary", "visible", 1, 4, [0, 5, 0], [-100, 5, 0]), .. more];
    }
    bool Bridge(List<RoadEntry> l) => l[0].Runs[1] is { Bridge: true, Layer: 1 };
    var near = Net(6, 16); Check(Junctions.Culverts(near) == 1 && near[0].Runs[1] is { Bridge: false, Layer: 0 }, "Brücke über den Bach bleibt");
    var lng = Net(6, 26); Check(Junctions.Culverts(lng) == 0 && Bridge(lng), "20-m-Brücke wurde Durchlass");
    var far = Net(40, 50); Check(Junctions.Culverts(far) == 0 && Bridge(far), "Brücke weit von der Kreuzung wurde Durchlass");
    var over = Net(6, 16, NodeRoad("u", "track", "visible", 8, 9, [-50, 0, -11], [50, 0, -11])); Check(Junctions.Culverts(over) == 0 && Bridge(over), "Brücke über einen Weg wurde Durchlass");
    var plain = Net(6, 16); plain.RemoveAt(2); Check(Junctions.Culverts(plain) == 0, "ohne Kreuzung");
}

static void OriginMovedAlongChain()
{
    Junctions.Reset();
    try
    {
        // drei Einmündungen in einer Reihe: p1 und p2 stehen, beide haben ihren Ursprung an einer Straße, die p3 braucht
        RoadEntry Way(string id, double x0, double x1) => NodeRoad(id, "residential", "visible", null, null, [x0, 5, 0], [x1, 5, 0]);
        var r1 = Way("r1", 40, 0); var r2 = Way("r2", 60, 100); var free = Way("f", 0, -50); var tie = Way("t", 0, 100);      // tie endet an p2
        Junctions.Plan Tee(double x, params RoadEntry[] arms)
        {
            var p = new Junctions.Plan { OsmNode = (long)x + 1, Anchor = new((float)x, 5, 0), Def = Junctions.TMM, Arms = [.. arms.Select(a => new Junctions.Arm(a, Vector2.UnitX))] };
            p.NodeOf = [0, 1]; p.NodePos = [new((float)x, 5, 0), new((float)x, 5, 0)]; p.Origin = 0; return p;
        }
        void Set(Junctions.Plan p) { for (int i = 0; i < p.Arms.Length; i++) Junctions.PlacedEnds[p.Arms[i].Road] = (p, i); Junctions.Fixed.Add(p.Arms[0].Road); }
        // p1: Ursprung r1, dazu eine freie Straße
        var p1 = Tee(0, r1, free); Set(p1);
        Check(Junctions.FreeDirection(free, []) && !Junctions.Fixed.Contains(free), "freie Straße");
        Check(Junctions.FreeDirection(r1, []) && p1.Origin == 1 && !Junctions.Fixed.Contains(r1) && Junctions.Fixed.Contains(free), "Ursprung nicht umgelegt");
        Check(free.Points[^1][0] == 0, "die neue Ursprungsstraße muss am Prefab enden");
        // über zwei Prefabs: p2 hängt an tie, das Ursprung von p1 ist
        Junctions.Reset(); var f2 = Way("f2", 0, -50); var q1 = Tee(0, tie, f2); var q2 = Tee(100, r2, tie); Set(q2); Set(q1);
        Check(Junctions.FreeDirection(r2, []) && q2.Origin == 1 && q1.Origin == 1 && Junctions.Fixed.SetEquals([tie, f2]) && tie.Points[^1][0] == 100 && f2.Points[^1][0] == 0, "Kette nicht umgelegt");
        // Einbahnstraße und Depots legen die Richtung fest
        Junctions.Reset(); var o = Way("o", 40, 0); o.Runs[0].Oneway = true; Junctions.Fixed.Add(o); Check(!Junctions.FreeDirection(o, []), "Einbahnstraße umgedreht");
        var s1 = Way("s1", 40, 0); var s2 = Way("s2", 0, -50); s2.Runs[0].Oneway = true; var p4 = Tee(0, s1, s2); Set(p4);
        Check(!Junctions.FreeDirection(s1, []) && p4.Origin == 0 && Junctions.Fixed.Contains(s1), "Ursprung an eine Einbahnstraße gelegt, die am Prefab beginnt");
    }
    finally { Junctions.Reset(); }
}

static void NarrowMinorStreets()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    RoadEntry Street(string id, long way, double z, double len, bool? marked = false, int? lanes = null, string role = "visible", string hw = "residential")
    {
        var r = NodeRoad(id, hw, role, null, null, [0, 0, z], [len, 0, z]); r.Runs[0].OsmWays = [way]; r.Runs[0].Markings = marked; r.Runs[0].Lanes = lanes; return r;
    }
    // Firmenfläche von x = 0 bis 100, 10 m neben den ersten beiden Straßen
    var site = new CompanyEntry { Points = [[0, 10], [100, 10], [100, 60], [0, 60]] };
    RoadEntry inside = Street("in", 1, 0, 100), part = Street("p1", 2, 5, 60), rest = Street("p2", 2, -300, 200), plain = Street("ok", 3, -400, 150, lanes: 1),
              lined = Street("l", 4, -500, 150, true), two = Street("t", 5, -600, 150, lanes: 2), main = Street("m", 6, -700, 150, role: "connector"), farm = Street("f", 7, -800, 150, hw: "tertiary");
    double km = Driveways.NarrowMinor([inside, part, rest, plain, lined, two, main, farm], [site]);
    string got = string.Join(",", new[] { inside, part, rest, plain, lined, two, main, farm }.Where(r => r.Runs[0].Narrow).Select(r => r.Id));
    Check(got == "p1,p2,ok" && Math.Abs(km - 0.41) < 0.001, $"schmal: {got}, {km:0.000} km");
    Check(cfg.Resolve(plain.Runs[0]) is { RoadType: "ger4", Right.Variant: "no_lanes" } && cfg.Resolve(inside.Runs[0]).RoadType == "ger1", "Straßentyp");
    // dichte Punkte nur an den Enden
    Check(rest.Points.Count is > 8 and < 40 && plain.Runs[0].To == plain.Points.Count - 1, $"{rest.Points.Count} Punkte");
}

static void RoadMarkings()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    RoadEntry Way(string id, double z, bool? marked, string? overtaking = null)
    {
        var r = NodeRoad(id, "secondary", "core", null, null, [0, 0, z], [100, 0, z], [200, 0, z], [235, 0, z]); r.Runs[0].Markings = marked; r.Runs[0].Overtaking = overtaking; r.Runs[0].Lanes = 2; r.LengthM = 235; return r;
    }
    var town = new CityLimitEntry { Residential = [[[-10, 80], [110, 80], [110, 130], [-10, 130]]] };
    RoadEntry none = Way("n", 0, false), land = Way("l", 50, true), ban = Way("b", 60, true, "no"), ort = Way("o", 100, null), kreuz = Way("k", 300, true); kreuz.End = new EndInfo { Kind = "prefab" };
    var roads = new List<RoadEntry> { none, land, ban, ort, kreuz };
    var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, 3).Select(_ => cfg.Resolve(r.Runs[0])).ToArray());
    var km = Markings.Apply(roads, styles, cfg.Markings, [town]);
    string Of(RoadEntry r) => string.Join(",", styles[r].Select(s => s.Right?.Variant ?? "-"));
    Check(Of(none) == "no_lanes,no_lanes,no_lanes" && Of(ban) == "single_de,single_de,single_de" && Of(land) == "broken_de,broken_de,broken_de", $"{Of(none)} | {Of(land)} | {Of(ban)}");
    Check(Of(ort) == "city_de,broken_de,broken_de" && Of(kreuz) == "broken_de,broken_de,warn_de", $"{Of(ort)} | {Of(kreuz)}");
    Check(Math.Abs(km.Values.Sum() - 5 * 0.235) < 0.001, "Länge");
    // eine Variante aus der Regel bleibt, unbekannte Straßentypen auch
    styles[land] = [.. styles[land].Select(s => s with { Right = new SideSpec { Variant = "x" } })]; styles[ban] = [.. styles[ban].Select(s => s with { RoadType = "blke27", Right = null })];
    Markings.Apply(roads, styles, cfg.Markings, []); Check(Of(land) == "x,x,x" && Of(ban) == "-,-,-", "Vorgabe überschrieben");
}

static void ForksMoveOn()
{
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
    foreach (bool rev in new[] { false, true })
    {
        // Asphalt von Süden, zwei Schotterwege nach Norden, 20° auseinander
        RoadEntry s = FromNode("s", 5, rev, "service", null, 0, [0, 0], [0, 100]), a = FromNode("a", 5, rev, "track", null, 0, [0, 0], [0, -200]), b = FromNode("b", 5, rev, "track", null, 0, [0, 0], [70, -190]);
        var roads = new List<RoadEntry> { s, a, b }; Junctions.PrepareGravelForks(roads); var p = Flat2(b, rev); long fork = (rev ? b.End : b.Start)!.OsmNode!.Value;
        Check(Junctions.ForksMoved == 1 && fork != 5 && Junctions.GravelForks.Contains(fork) && !roads.Any(r => r.Start?.OsmNode == 5 || r.End?.OsmNode == 5), $"Schotter: {Junctions.ForksMoved} gerückt, Knoten {fork}");
        Check(MathF.Abs(p[0].X) < 0.01f && p[0].Y < -20 && MathF.Abs(p[1].Y - p[0].Y) < 0.6f && p[1].X > 5 && Corner(p) < 35 && p[^1] == new Vector2(70, -190), $"Schotterweg beginnt bei {p[0]} → {p[1]}");
        // drei schmale Straßen: die Wohnstraße bleibt durchgehend, auch wenn der Service-Weg gerader liegt
        Junctions.Reset();
        RoadEntry w = FromNode("w", 6, rev, "residential", null, 0, [0, 0], [0, 100]), m = FromNode("m", 6, rev, "residential", null, 0, [0, 0], [-40, -110], [-60, -200]), v = FromNode("v", 6, rev, "service", null, 0, [0, 0], [6, -150]);
        foreach (var r in new[] { w, m }) r.Runs[0].Narrow = true;
        roads = [w, m, v]; Junctions.PrepareGravelForks(roads); p = Flat2(v, rev); var tee = (rev ? v.End : v.Start)!.OsmNode;
        Check(Junctions.ForksMoved == 1 && tee != 6 && roads.Count == 3 && Corner(p) < 35 && p[^1] == new Vector2(6, -150) && p[0].X < -4, $"schmale Straßen: {Junctions.ForksMoved} gerückt, Weg beginnt bei {p[0]}");
        // breite Straßen: bleibt
        w = FromNode("w", 6, rev, "residential", null, 0, [0, 0], [0, 100]); roads = [w, FromNode("m", 6, rev, "residential", null, 0, [0, 0], [-40, -110]), FromNode("v", 6, rev, "service", null, 0, [0, 0], [6, -150])];
        Junctions.PrepareGravelForks(roads); Check(Junctions.ForksMoved == 0, "breite Straßen verlegt");
        // Einmündung nach Osten mit einem Schotterweg 20° neben der Straße nach Norden
        Junctions.Reset(); Junctions.PrepareGravelForks([]);
        var t = FromNode("t", 7, rev, "track", null, 0, [0, 0], [-60, -165], [-80, -300]);
        roads = [FromNode("s", 7, false, "unclassified", null, 0, [0, 0], [0, 150]), FromNode("n", 7, rev, "unclassified", null, 0, [0, 0], [0, -200]), FromNode("e", 7, false, "unclassified", null, 0, [0, 0], [150, 0]), t];
        Junctions.PrepareFieldTees(roads, []);
        Check(Junctions.BranchesParallel == 1 && roads.Count(r => r.Start?.OsmNode == 7 || r.End?.OsmNode == 7) == 3 && Flat2(t, rev)[0].Y < -20 && Junctions.FieldTees.Contains((rev ? t.End : t.Start)!.OsmNode!.Value), $"vierter Weg: {Junctions.BranchesParallel} verlegt, beginnt bei {Flat2(t, rev)[0]}");
    }
    // vier Schotterwege: eine kleine Schotterkreuzung
    {
        Junctions.Reset(); Junctions.PrepareFieldTees([], []);
        List<RoadEntry> roads = [.. new[] { (0.0, 100.0), (0, -100), (100, 10), (-100, 5) }.Select((q, i) => FromNode($"g{i}", 8, false, "track", null, 0, [0, 0], [q.Item1, q.Item2]))];
        Junctions.PrepareGravelForks(roads); var plan = Junctions.Find(roads, (_, _) => "blke27", []).Single();
        Check(Junctions.IsGravel(plan.Def) && plan.Arms.Length == 4 && plan.Def.Prefab.Unit == "ch_2y01k", $"Schotterkreuzung: {plan.Def.Prefab.Unit}");
    }
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
}

static void FootWaysGiveWay()
{
    // Haus 20 × 10 m um (0, 0); der Weg läuft durch seine Südostecke, ein zweiter weit daran vorbei, einer endet im Haus
    var house = new BuildingEntry { Osm = "h", Kind = "house", Center = [0, 0], Length = 20, Width = 10, Angle = 0, Area = 200 };
    RoadEntry corner = NodeRoad("c", "path", "visible", 1, 2, [-20, 0, 14], [30, 0, -8]), far = NodeRoad("f", "path", "visible", 3, 4, [-50, 0, 20], [50, 0, 20]), door = NodeRoad("d", "footway", "visible", 5, null, [0, 0, 40], [0, 0, 1]),
              street = NodeRoad("s", "service", "visible", 6, 7, [-50, 0, 3], [50, 0, 3]);
    int n = OsmBuildings.PathsOffBuildings([corner, far, door, street], [house]);
    float Gap(RoadEntry r) => Flat2(r).Zip(Flat2(r).Skip(1), (a, b) => OsmBuildings.RectDistance(a, b, 10, 5)).Min();
    Check(n == 1 && Gap(corner) > 0.9f && corner.Points[0] is [-20, _, 14] && corner.Points[^1] is [30, _, -8] && corner.Runs[^1].To == corner.Points.Count - 1 && Corner(Flat2(corner)) < 48, $"{n} verlegt, {Gap(corner):0.0} m neben der Wand, Ecke {Corner(Flat2(corner)):0}°: {string.Join(" ", Flat2(corner).Select(q => $"{q.X:0.0},{q.Y:0.0}"))}");
    Check(far.Points.Count == 2 && door.Points[^1] is [0, _, 1] && street.Points.Count == 2, "anderer Weg verändert");
    // Gehweg 3 m neben der Straßenlinie: an ihren Rand (4 + 1,5 m); Radweg daneben: samt Grünstreifen; der Gehweg am Prefab: neben die Spur
    (float, float) Style(RunEntry r) => (r.Highway == "secondary" ? 4 : 1.5f, 0);
    RoadEntry Walk(string id, string? service) { var r = NodeRoad(id, "footway", "visible", null, null, [.. Enumerable.Range(0, 21).Select(i => new double[] { -100 + 10 * i, 0, 3 })]); r.Runs[0].Service = service; return r; }
    var main = NodeRoad("m", "secondary", "core", 1, 2, [-200, 0, 0], [200, 0, 0]); RoadEntry walk = Walk("w", "sidewalk"), cycle = Walk("r", null);
    MinorPush.Apply([main, walk, cycle], Style, [], [], tracks: true);
    Check(walk.Points.All(p => Math.Abs(p[2] - 5.5) < 0.1) && cycle.Points.All(p => Math.Abs(p[2] - 8) < 0.1), $"Gehweg bei {walk.Points[10][2]:0.0}, Radweg bei {cycle.Points[10][2]:0.0}");
    var side = Walk("w", "sidewalk"); var lane = NodeRoad(BridgeBodies.JunctionLineId, "service", "visible", null, null, [-20, 0, 2.25], [20, 0, 2.25]);
    MinorPush.Apply([side], Style, [], [], tracks: true, junctions: [new(lane, 3)]);
    Check(Math.Abs(side.Points[10][2] - 6.75) < 0.1 && side.Points[0][2] < 3.1, $"am Prefab bei {side.Points[10][2]:0.00}");
    // Weg, der selbst an der Kreuzung hängt: bleibt liegen
    var arm = Walk("a", null); var before = Flat2(arm);
    MinorPush.Apply([arm], Style, [], [], tracks: true, junctions: [new(lane, 3, [arm])]);
    Check(Flat2(arm).SequenceEqual(before), "Arm der Kreuzung verschoben");
    // Weg neben einer Abfahrt: Ihre Spur liegt im Prefab anfangs weiter außen als er. Er bleibt an allen Spuren auf derselben Seite, statt an ihr auf die Fahrbahn zu wechseln
    RoadEntry Line(string id, double za, double zb) => NodeRoad(id, "tertiary", "visible", null, null, [-50, 0, za], [50, 0, zb]);
    HashSet<RoadEntry> arms = [NodeRoad("x", "tertiary", "visible", null, null, [-90, 0, 0], [-50, 0, 0])]; var path = Walk("p", null); foreach (var q in path.Points) q[2] = 6;
    MinorPush.Apply([path], Style, [], [], tracks: true, junctions: [new(Line("h", 2.25, 2.25), 3, arms), new(Line("g", -2.25, -2.25), 3, arms), new(Line("a", 10, 4), 3, arms)]);
    Check(path.Points.Where(p => Math.Abs(p[0]) <= 45).All(p => p[2] > 10 - 0.06 * (p[0] + 50) + 4.4), $"Weg neben der Abfahrt: {string.Join(" ", path.Points.Select(p => $"{p[2]:0.0}"))}");
    // Zwischen zwei Straßen, 6,5 m Platz: in der Mitte, nicht auf der anderen Seite der zweiten. Die Einfahrt eines Parkplatzes ist auf ihm nur noch Asphalt: Der Weg
    // bleibt neben dem Platz, mit schmalerem Grünstreifen; liegt zur Straße hin noch eine Parkbucht, bleibt deren Platz frei
    foreach (var (z, what, park) in new (double, string, Func<Vector2, bool>)[] { (7.25, "zwei Straßen", _ => false), (6.5, "Straße und Parkplatz", p => p.Y > 8), (8, "Parkbucht und Parkplatz", p => p.Y > 8 || p.Y is > 3 and < 4.6f) })
    {
        var between = Walk("z", null); foreach (var q in between.Points) q[2] = 5;
        var second = NodeRoad("k", "service", "visible", null, null, [-200, 0, 12], [200, 0, 12]); second.Runs[0].Service = "parking_entry";
        MinorPush.Apply([main, between, second], Style, [], [], tracks: true, onPark: park);
        Check(between.Points.All(p => Math.Abs(p[2] - z) < 0.15), $"Weg zwischen {what}: {between.Points[10][2]:0.00}");
    }
}

static void LeadPastHouse()
{
    // Weg nach Süden, der Arm der Kreuzung endet 4 m daneben; ein Haus steht beiderseits der Linie im Weg
    RoadEntry Way() => NodeRoad("w", "track", "visible", 1, 2, [0, 0, 0], [0, 0, 80]);
    var old = Driveways.Houses;
    try
    {
        Driveways.Houses = [];
        var free = Way(); Check(Driveways.Lead(free, true, new(4, 0, 0), new(0, 0, 1), 8), "freier Weg ohne Bogen");
        Driveways.Houses = [new BuildingEntry { Osm = "h", Kind = "house", Center = [1, 30], Length = 60, Width = 12, Angle = 90, Area = 720 }];
        var wall = Way(); Check(!Driveways.Lead(wall, true, new(4, 0, 0), new(0, 0, 1), 8), "Bogen durch das Haus");
        Check(Driveways.Lead(wall, true, new(4, 0, 0), new(0, 0, 1), 8, houses: true) && wall.Points[0] is [4, _, 0] && wall.Points[^1] is [0, _, 80] && Corner(Flat2(wall)) < 40, "kein Bogen trotz Erlaubnis");
    }
    finally { Driveways.Houses = old; }
}

static void SharpCorners()
{
    // Service-Weg mit zwei 80-m-Geraden im rechten Winkel, an der Ecke beginnt ein neuer Abschnitt
    RoadEntry Way(double turn = 80, bool bridge = false)
    {
        var r = NodeRoad("a", "service", "visible", 1, 2, [0, 0, 0], [80, 1, 0], [160 - turn, 2, turn]);
        r.Runs = [MakeRun(0, 1, "service", "visible"), MakeRun(1, 2, "service", "visible")]; r.Runs[0].Bridge = bridge; return r;
    }
    var way = Way(); int n = CornerRounding.Corners([way]); var p = Flat2(way); var mid = p[way.Runs[0].To];
    Check(n == 1 && way.Points[0] is [0, _, 0] && way.Points[^1] is [80, _, 80] && Corner(p) < 40 && way.Runs[1].From == way.Runs[0].To && way.Runs[1].To == p.Count - 1, $"{n} Ecken, {Corner(p):0}°, Abschnitte bis {way.Runs[0].To} und {way.Runs[1].To} von {p.Count}");
    Check(Vector2.Distance(mid, new(80, 0)) is > 2 and < 5 && way.Points.Zip(way.Points.Skip(1), (a, b) => b[1] >= a[1]).All(x => x), $"Bogen {Vector2.Distance(mid, new(80, 0)):0.0} m neben der Ecke");
    // flacher Knick, Ecke mit Abzweig, Brücke bis an die Ecke, Autobahn: unverändert
    var flat = Way(8); var tee = Way(); var side = NodeRoad("b", "service", "visible", 3, 4, [80, 1, 0], [80, 1, -60]); var over = Way(bridge: true);
    var main = NodeRoad("m", "motorway_link", "core", 5, 6, [0, 0, 0], [80, 1, 0], [80, 2, 80]);
    Check(CornerRounding.Corners([flat]) + CornerRounding.Corners([tee, side]) + CornerRounding.Corners([over]) + CornerRounding.Corners([main]) == 0 && tee.Points.Count == 3, "andere Linie verändert");
    // Zufahrt 9 m hinter der Ecke: über 40 m liegt sie dem einen Straßenarm gegenüber, abzweigen soll sie trotzdem
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]);
    List<RoadEntry> roads = [FromNode("w", -8, false, "unclassified", "asphalt", 0, [0, 0], [-4, 8], [-50, -10], [-90, -27]), FromNode("n", -8, false, "unclassified", "asphalt", 0, [0, 0], [15, -37], [30, -75]),
                             FromNode(Driveways.Prefix + "1", -8, false, "service", "asphalt", 0, [0, 0], [7, 0], [80, 8])];
    var plan = Junctions.Find(roads, (_, _) => "ger4", []).Single();
    Check(plan.Def == Junctions.TMM && plan.Arms.Take(2).All(a => !Driveways.Is(a.Road)), $"{plan.Def.Prefab.Unit}: durchgehend {plan.Arms[0].Road.Id}–{plan.Arms[1].Road.Id}");
}

static void RoadsideItems()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var run = new RunEntry { From = 0, To = 1, Highway = "tertiary", Lanes = 2, OsmWays = [1] };
    // Straße nach Osten durch (0, 0); Haus im Norden
    var road = MakeRoad("r", [[-200, 5, 0], [200, 5, 0]], run); var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [cfg.Resolve(run)] };
    var house = new BuildingEntry { Osm = "h", Kind = "house", Center = [60, -20], Length = 20, Width = 14, Angle = 0, Area = 280 };
    (List<Sign> S, List<Model> M, StreetItems.Result R) Put(params StreetItemEntry[] items)
    {
        var map = new Map(); map.AddSector(0, 0); var r = StreetItems.Apply(map, [.. items], cfg.StreetItems!, [road], styles, [], [house], new Ground(map));
        return ([.. map.MapItems.Values.OfType<Sign>()], [.. map.MapItems.Values.OfType<Model>()], r);
    }
    static Vector2 Dir(INode n) { var d = Vector3.Transform(-Vector3.UnitZ, n.Rotation); return Vector2.Normalize(new(d.X, d.Z)); }
    StreetItemEntry At(string kind, double x, double z) => new() { Osm = "n1", Kind = kind, Position = [x, z] };
    // Laterne 3 m südlich der Mitte: an den Rand (5,25 + 0,8 m), Blick wie der Fahrer auf der näheren Spur (rechts gefahren: nach Osten)
    var lamp = Put(At("street_lamp", 10, 3)); var p = lamp.S.Single().Node.Position;
    Check(MathF.Abs(p.X - 10) < 0.01f && MathF.Abs(p.Z - 6.05f) < 0.1f && MathF.Abs(p.Y - 5) < 0.01f && Vector2.Distance(Dir(lamp.S[0].Node), new(1, 0)) < 0.01f && lamp.R.Moved == 1, $"Laterne bei {p}, Blick {Dir(lamp.S[0].Node)}");
    // auf der Nordseite nach Westen, weit genug weg bleibt sie liegen
    lamp = Put(At("street_lamp", 10, -9)); Check(lamp.S.Single().Node.Position.Z == -9 && Vector2.Distance(Dir(lamp.S[0].Node), new(-1, 0)) < 0.01f && lamp.R.Moved == 0, "Laterne auf der anderen Seite");
    // Haltestelle mit Häuschen: Schild wie die Laterne, das Häuschen dahinter, weiter weg und zur Straße
    var stop = At("bus_stop", 0, 6.5); stop.Shelter = true; var bus = Put(stop); var hut = bus.M.Single(); var sign = bus.S.Single();
    Check(sign.Model.ToString() == "ch_37002" && hut.Name.ToString() == "de_12004" && hut.Node.Position.X is > -6 and < -3 && hut.Node.Position.Z > 7.9f && Vector2.Distance(Dir(hut.Node), new(0, -1)) < 0.01f && bus.R.Shelters == 1, $"Wartehäuschen bei {hut.Node.Position}, Blick {Dir(hut.Node)}");
    // eigenes Objekt in OSM: dort
    stop.ShelterPosition = [8, 12]; Check(Put(stop).M.Single().Node.Position is { X: 8, Z: 12 }, "Wartehäuschen nicht an seiner Stelle");
    // Bank und Abfalleimer: am Schild, die Bank mit Blick zur Straße; mit Häuschen nur der Eimer
    var seat = At("bus_stop", 0, 6.5); seat.Bench = seat.Bin = true; seat.Timetable = false; var full = Put(seat); var bench = full.M.Single(m => m.Name.ToString() == "ok_41008").Node; var can = full.M.Single(m => m.Name.ToString() == "at_2t003").Node;
    Check(full.R is { Benches: 1, Bins: 1 } && MathF.Abs(bench.Position.X - 2) < 0.01f && MathF.Abs(bench.Position.Z - 7.5f) < 0.01f && Dir(bench).Y > 0.99f && MathF.Abs(can.Position.X + 1) < 0.01f && MathF.Abs(can.Position.Z - 6.5f) < 0.01f, $"Bank {bench.Position}, Eimer {can.Position}");
    seat.Shelter = true; full = Put(seat);
    Check(full.R is { Benches: 0, Bins: 1, Shelters: 1 } && full.M.Count == 2 && Vector3.Distance(full.M[0].Node.Position, full.M[1].Node.Position) > 3, "Häuschen und Eimer");
    // Schild: nur H, mit Fahrplan, mit Fahrplan und Eimer am Pfosten (dann keiner daneben)
    (string Sign, int Cans) Post(bool bin, bool timetable) { var x = At("bus_stop", 0, 6.5); x.Bin = bin; x.Timetable = timetable; var y = Put(x); return (y.S.Single().Variant.ToString(), y.M.Count); }
    Check(Post(false, true) == ("silvertab", 0) && Post(true, true) == ("silver", 0) && Post(true, false) == ("silverstand", 1) && Post(false, false) == ("silverstand", 0), $"Schilder {Post(false, true)} {Post(true, true)} {Post(true, false)} {Post(false, false)}");
    // Säule und Hydrant schauen von der Straße weg; Glas und Papier nebeneinander
    var phone = Put(At("emergency_phone", 0, 8)); Check(phone.M.Single().Name.ToString() == "ch_01002" && Dir(phone.M[0].Node).Y > 0.99f, "Notrufsäule");
    var bins = At("recycling", 0, 9); bins.Materials = ["glass", "glass_bottles", "paper"]; var bin = Put(bins);
    Check(bin.M.Count == 1 && bin.S.Count == 1 && bin.S[0].Look.ToString() == "blue" && MathF.Abs(MathF.Abs(bin.S[0].Node.Position.X - bin.M[0].Node.Position.X) - StreetItems.BinStep) < 0.01f, $"{bin.M.Count} Glascontainer, {bin.S.Count} Tonnen");
    // im Haus, zu weit weg, unbekannte Art
    var bad = Put(At("post_box", 60, -20), At("hydrant", 0, 90), At("fountain", 0, 9));
    Check(bad.S.Count + bad.M.Count == 0 && bad.R.Blocked["post_box"] == 1 && bad.R.Far["hydrant"] == 1 && bad.R.Placed.Count == 0, "gesetzt, wo kein Platz ist");
    // Gehweg an der Straße (nur rechts, also südlich): Das Schild steht auf ihm, dahinter und auf der anderen Seite auf dem Boden
    run.Sidewalk = "right"; styles[road] = [cfg.Resolve(run)];
    float High(double z) => Put(At("bus_stop", 0, z)).S.Single().Node.Position.Y;
    Check(MathF.Abs(High(6.5) - 5 - StreetItems.WalkTop) < 0.01f && MathF.Abs(High(-6.5) - 5) < 0.01f && MathF.Abs(High(9) - 5) < 0.01f, $"Schild auf {High(6.5):0.00}, gegenüber {High(-6.5):0.00}, dahinter {High(9):0.00}");
}

static void ArrowsBeforeJunction()
{
    try
    {
        var spec = MappingConfig.Load(ShippedMapping()).TurnArrows!;
        (List<Model> M, (int Arrows, int Arms, int OtherLanes) R, List<Vector3> Nodes) Put(TurnEntry t)
        {
            var (map, info, _) = SignTee(new() { Highway = "tertiary", Lanes = 2, OsmWays = [1] }, new() { Highway = "tertiary", Lanes = 2, OsmWays = [2] });
            var r = TurnArrows.Apply(map, info, [t], spec);
            return ([.. map.MapItems.Values.OfType<Model>()], r, [.. map.MapItems.Values.OfType<Prefab>().Single().Nodes.Select(n => n.Position)]);
        }
        static Vector2 Dir(INode n) { var d = Vector3.Transform(-Vector3.UnitZ, n.Rotation); return Vector2.Normalize(new(d.X, d.Z)); }
        // von Westen bis zur Kreuzung: geradeaus und rechts
        foreach (bool rev in new[] { false, true })
        {
            var t = new TurnEntry { Way = 1, Points = [[-70, 0], [0, 0]], Forward = [["through", "right"]] };
            if (rev) { t.Points.Reverse(); (t.Forward, t.Backward) = (null, t.Forward); }
            var (m, r, nodes) = Put(t); float edge = nodes.Min(q => q.X); var x = m.Select(q => q.Node.Position.X).OrderDescending().ToList();
            Check(r.Arms == 1 && m.Count == TurnArrows.Most && m.All(q => q.Name.ToString() == "mod_ger_4" && MathF.Abs(q.Node.Position.Z - 2.25f) < 0.1f && Vector2.Distance(Dir(q.Node), new(1, 0)) < 0.01f && q.Scale == Vector3.One), $"{m.Count} Pfeile: {string.Join(" ", m.Select(q => $"{q.Name} {q.Node.Position}"))}");
            Check(MathF.Abs(edge - x[0] - TurnArrows.First) < 1.5f && MathF.Abs(x[0] - x[1] - TurnArrows.Spacing) < 1.5f, $"Prefab ab {edge:0.0}, Pfeile bei {string.Join(" ", x.Select(v => $"{v:0.0}"))}");
        }
        // kurzer Weg: nur ein Pfeil; zwei Fahrstreifen in OSM, einer in der Karte: keiner
        Check(Put(new() { Way = 1, Points = [[-30, 0], [0, 0]], Forward = [["left"]] }) is { M: [{ } one], R.Arms: 1 } && one.Name.ToString() == "mod_ger_5", "kurzer Weg");
        Check(Put(new() { Way = 1, Points = [[-70, 0], [0, 0]], Forward = [["left"], ["through"]] }) is { M.Count: 0, R: { Arms: 0, OtherLanes: 1 } }, "andere Zahl der Fahrstreifen");
        Check(TurnArrows.ModelFor(spec, ["merge_right"]) is ("mod_ger_7", true) && TurnArrows.ModelFor(spec, ["through", "left"]) is ("mod_ger_3", false) && TurnArrows.ModelFor(spec, []) is null, "Modelle");
    }
    finally { PrefabFootprint.Reset(); }
}

static RoadEntry OneWay(string id, string hw, long a, long b, int lanes, params (double X, double Z)[] pts) => new()
{
    Id = id, Role = "connector", Start = new() { Kind = "node", OsmNode = a }, End = new() { Kind = "node", OsmNode = b }, Points = [.. pts.Select(p => new[] { p.X, 0, p.Z })],
    Runs = [new RunEntry { From = 0, To = pts.Length - 1, Highway = hw, Role = "connector", Oneway = true, Lanes = lanes }],
};
static RoadEntry TwoWay(string id, string hw, long a, long b, int? lanes, params (double X, double Z)[] pts) { var r = OneWay(id, hw, a, b, 1, pts); r.Runs[0].Oneway = false; r.Runs[0].Lanes = lanes; return r; }

static void OneWayForkKinds()
{
    static List<(RoadEntry R, bool AtStart)> At(List<RoadEntry> roads, long node) => [.. roads.SelectMany(r => new[] { (R: r, AtStart: true), (R: r, AtStart: false) }).Where(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode == node)];
    // Winkel gegen die Fahrt nach Norden, im Uhrzeigersinn
    static (double, double) Dir(double deg, double l) => (Math.Sin(deg * Math.PI / 180) * l, -Math.Cos(deg * Math.PI / 180) * l);
    foreach (var (main, side, ml, sl, want) in new[] { (-20.0, 25.0, 2, 1, "ch_4202n"), (-28, 32, 2, 2, "ch_4202z"), (-24, 50, 2, 2, "14bvd"), (0, 40, 2, 1, "ch_42024"), (0, 16, 2, 1, "ger_2i03g"), (0, 14, 1, 1, "ch_42036") })
    {
        // Teilung: der Stamm kommt von Süden
        var roads = new List<RoadEntry> { OneWay("stem", "secondary", 1, 2, 2, (0, 200), (0, 0)), OneWay("main", "secondary", 2, 3, ml, (0, 0), Dir(main, 200)), OneWay("side", "secondary", 2, 4, sl, (0, 0), Dir(side, 200)) };
        Check(OneWayForks.Prepare(roads) == 1 && OneWayForks.PlanAt(2, At(roads, 2)) is { } p && p.Def.Prefab.Unit == want && p.Arms.Select(a => a.Road.Id).SequenceEqual(["stem", "main", "side"]), $"{want}: {OneWayForks.PlanAt(2, At(roads, 2))?.Def.Prefab.Unit}");
    }
    foreach (var (main, side, want) in new[] { (-25.0, 50.0, "14bvc"), (0, 16, "at_2i02o") })
    {
        // Einmündung: gegen die Fahrt gesehen dieselben Winkel gespiegelt
        var (mx, mz) = Dir(180 - main, 200); var (sx, sz) = Dir(180 - side, 200);
        var roads = new List<RoadEntry> { OneWay("stem", "secondary", 2, 1, 2, (0, 0), (0, -200)), OneWay("main", "secondary", 3, 2, 2, (mx, mz), (0, 0)), OneWay("side", want == "14bvc" ? "secondary" : "secondary_link", 4, 2, want == "14bvc" ? 2 : 1, (sx, sz), (0, 0)) };
        Check(OneWayForks.Prepare(roads) == 1 && OneWayForks.PlanAt(2, At(roads, 2))?.Def.Prefab.Unit == want, $"{want}: {OneWayForks.PlanAt(2, At(roads, 2))?.Def.Prefab.Unit}");
    }
    // eine Straße mit Gegenverkehr: keine solche Gabel
    var tee = new List<RoadEntry> { OneWay("a", "secondary", 1, 2, 2, (0, 200), (0, 0)), OneWay("b", "secondary", 2, 3, 2, (0, 0), (0, -200)), TwoWay("c", "tertiary", 2, 4, 2, (0, 0), (200, 0)) };
    Check(OneWayForks.Prepare(tee) == 0 && OneWayForks.PlanAt(2, At(tee, 2)) is null, "Einmündung mit Gegenverkehr als Gabel");

    // Ausfahrt aus einem Kreisverkehr (Radius 60 m): beide Ringknoten des Prefabs bleiben auf dem Ring
    using var src = FakePrefabs((OneWayForks.Kinds.Single(k => k.Def.Prefab.Unit == "ch_4202n").Def.Prefab,
        [(new(-0.75f, 0, 0), -Vector3.UnitZ), (new(-5.84f, 0, -16.01f), new(0.5f, 0, 0.866f)), (new(5, 0, -15.63f), new(-0.5f, 0, 0.866f))]));
    (double, double)[] Arc(double from, double to) => [.. Enumerable.Range(0, 13).Select(i => (from + (to - from) * i / 12) * Math.PI / 180).Select(w => (60 * Math.Cos(w), -60 * Math.Sin(w)))];
    Junctions.Reset();
    var ring = new List<RoadEntry> { OneWay("in", "secondary", 1, 2, 2, Arc(-70, 0)), OneWay("out", "secondary", 2, 3, 2, Arc(0, 70)), OneWay("exit", "secondary", 2, 4, 1, (60, 0), (66, -20), (90, -60), (160, -120)) };
    foreach (var r in ring.Take(2)) r.Runs[0].Roundabout = true;
    OneWayForks.Prepare(ring); var fork = OneWayForks.PlanAt(2, At(ring, 2))!; Junctions.AllRoads = ring; RestAreas.SetPlans([fork], src);
    Check(fork.Arms[1].Road.Id == "out" && Junctions.Prepare(fork, src, out var why), why0(fork));
    foreach (int i in new[] { 0, 1 }) { var n = fork.NodePos[fork.NodeOf[i]]; Check(MathF.Abs(new Vector2(n.X, n.Z).Length() - 60) < 1.6f, $"Ringknoten {i} {new Vector2(n.X, n.Z).Length():0.0} m von der Mitte"); }
    static string why0(Junctions.Plan p) => string.Join(" ", p.Arms.Select(a => a.Road.Id));
    OneWayForks.Nodes.Clear(); Junctions.Reset(); Junctions.AllRoads = [];
}

static void TwinRoadsMerged()
{
    // Landesstraße nach Osten, Fahrbahnen 7 m auseinander: im Westen eine Gabelung (Knoten 5), bei x = 100 eine Kreuzstraße nach Süden, im Osten Kartenrand
    List<RoadEntry> Build(double? path)
    {
        var a = OneWay("a1", "secondary", 1, 2, 2, (-200, 7), (30, 7), (95, 7), (100, 7)); var b = OneWay("b2", "secondary", 4, 5, 2, (100, 0), (95, 0), (30, 0), (-60, 0));
        if (path is not null)
        {
            a.Runs = [a.Runs[0].Span(0, 1), a.Runs[0].Span(1, 2), a.Runs[0].Span(2, 3)]; b.Runs = [b.Runs[0].Span(0, 1), b.Runs[0].Span(1, 2), b.Runs[0].Span(2, 3)]; a.Runs[1].Bridge = b.Runs[1].Bridge = true;
        }
        var l = new List<RoadEntry> { a, OneWay("a2", "secondary", 2, 3, 2, (100, 7), (300, 7)), OneWay("b1", "secondary", 6, 4, 1, (300, 0), (100, 0)), b, OneWay("b3", "secondary", 5, 7, 2, (-60, 0), (-200, 0)), OneWay("link", "secondary_link", 5, 8, 1, (-60, 0), (-120, -60)),
                                      TwoWay("q", "tertiary", 4, 2, 2, (100, 0), (100, 7)), TwoWay("s", "tertiary", 2, 9, 3, (100, 7), (100, 60)), TwoWay("t", "tertiary", 9, 10, 2, (100, 60), (100, 200)) };
        if (path is { } x) l.Add(TwoWay("path", "path", 20, 21, null, (x, -50), (x, 60)));
        return l;
    }
    var roads = Build(null); var log = new List<string>();
    Check(TwinMerge.Apply(roads, log) == 1 && TwinMerge.Splits.Count == 1 && TwinMerge.Tight.Count == 0, string.Join("; ", log));
    var m = roads.Where(r => r.Runs.All(x => !x.Oneway && x.Lanes == 4)).OrderBy(r => r.Points[0][0]).ToList(); long split = TwinMerge.Splits.Single();
    Check(m.Count == 2 && m[0].Start!.OsmNode == split && m[0].End!.OsmNode == m[1].Start!.OsmNode && Math.Abs(m[0].Points[^1][0] - 100) < 0.1 && m.All(r => r.Points.All(p => Math.Abs(p[2] - 3.5) < 0.05)) && Math.Abs(m[1].Points[^1][0] - 300) < 1, $"{m.Count} vierspurige Stücke");
    // Teilung 22 m hinter der Gabelung; dort endet die eine Fahrbahn und beginnt die andere
    Check(m[0].Points[0][0] > -60 + 21 && roads.Single(r => r.Id == "a1").End!.OsmNode == split && roads.Single(r => r.Id == "b2").Start!.OsmNode == split && !roads.Any(r => r.Id is "a2" or "b1" or "q"), $"Teilung bei {m[0].Points[0][0]:0}");
    var side = roads.Single(r => r.Id == "s"); Check(side.Start!.OsmNode == m[0].End!.OsmNode && Math.Abs(side.Points[0][2] - 3.5) < 0.05 && side.Runs[0].Lanes == 2, "Seitenstraße nicht angeschlossen");
    var plan = TwinMerge.PlanAt(split, [(roads.Single(r => r.Id == "a1"), false), (roads.Single(r => r.Id == "b2"), true), (m[0], true)]);
    Check(plan?.Def == TwinMerge.Split && plan.Arms.Select(a => a.Road).SequenceEqual([roads.Single(r => r.Id == "a1"), roads.Single(r => r.Id == "b2"), m[0]]), "Teilung nicht geplant");
    // Brücke bis 5 m vor die Kreuzung, der Weg darunter bei x = 80: Brücke endet hinter ihm, kurze Einmündung, 10 m gerückt; die Seitenstraße schwingt zurück
    roads = Build(80); Check(TwinMerge.Apply(roads, []) == 1 && TwinMerge.Tight.Count == 1, "mit Brücke nicht zusammengefasst");
    m = [.. roads.Where(r => r.Runs.All(x => !x.Oneway && x.Lanes == 4)).OrderBy(r => r.Points[0][0])]; side = roads.Single(r => r.Id == "s"); var on = roads.Single(r => r.Id == "t");
    Check(m[0].Points[0][0] is > 84 and < 86 && Math.Abs(side.Points[0][0] - 110) < 1 && on.Points[0][0] is > 100.5 and < 109 && Math.Abs(on.Points[0][0] - side.Points[^1][0]) < 0.01 && Math.Abs(on.Points[^1][0] - 100) < 0.01, $"Teilung {m[0].Points[0][0]:0.0}, Einmündung {side.Points[0][0]:0.0}, dahinter {on.Points[0][0]:0.0}");
    foreach (var id in new[] { "a1", "b2" })
    {
        var r = roads.Single(q => q.Id == id); var x = r.Runs.Single(q => q.Bridge); double e = Math.Max(r.Points[x.From][0], r.Points[x.To][0]);
        Check(e is > 81.5 and < 83.5 && m.All(q => q.Runs.All(y => !y.Bridge)), $"{id}: Brücke endet bei {e:0.0}");
    }
    // Weg liegt zu dicht an der Kreuzung, oder keine Kreuzung: beide Fahrbahnen bleiben
    Check(TwinMerge.Apply(Build(92), []) == 0 && TwinMerge.Tight.Count == 0, "Einmündung zu weit gerückt");
    Check(TwinMerge.Apply([.. Build(null).Where(r => r.Id is not ("q" or "s" or "t"))], []) == 0, "ohne Kreuzung zusammengefasst");

    // beide Fahrbahnen gehen in eine zweispurige Straße über: dort der Übergang
    var end = new List<RoadEntry> { OneWay("a", "secondary", 1, 2, 2, (0, 7), (100, 7), (200, 3)), OneWay("b", "secondary", 2, 3, 2, (200, 3), (100, 0), (0, 0)), OneWay("c", "secondary", 3, 5, 2, (0, 0), (-150, 0)), OneWay("l", "secondary_link", 3, 6, 1, (0, 0), (-60, -60)), OneWay("d", "secondary", 7, 1, 2, (-150, 7), (0, 7)), TwoWay("on", "secondary", 2, 4, 3, (200, 3), (400, 3)) };
    Check(TwinMerge.Apply(end, []) == 1 && TwinMerge.Changes.SetEquals([2]), "Ende nicht erkannt"); var four = end.Single(r => r.Runs[0].Lanes == 4);
    var change = TwinMerge.PlanAt(2, [(four, four.Start!.OsmNode == 2), (end.Single(r => r.Id == "on"), true)]);
    Check(change?.Def == TwinMerge.Narrowing && change.Arms[1].Road == four && four.Points.Min(p => p[0]) > 21, $"Übergang {change?.Def.Prefab.Unit}");
    TwinMerge.Splits.Clear(); TwinMerge.Tight.Clear(); TwinMerge.Changes.Clear();
}

static void CityTwinsSeparated()
{
    var a = OneWay("a", "secondary", 1, 2, 2, [.. Enumerable.Range(0, 21).Select(i => (i * 10.0, 6.0))]); var b = OneWay("b", "secondary", 3, 4, 2, [.. Enumerable.Range(0, 21).Select(i => (200 - i * 10.0, 0.0))]);
    TwinSeparation.Apply([a, b], _ => 4.5f, []);
    Check(a.Points.Zip(b.Points.AsEnumerable().Reverse(), (p, q) => p[2] - q[2]).All(d => Math.Abs(d - 9 - TwinSeparation.CityGap) < 0.05), $"Abstand {a.Points[10][2] - b.Points[10][2]:0.0}");
    // Ring eines Kreisverkehrs bleibt liegen
    var r = OneWay("r", "secondary", 1, 2, 2, (0, 6), (100, 6)); r.Runs[0].Roundabout = true; var o = OneWay("o", "secondary", 3, 4, 2, (100, 0), (0, 0));
    TwinSeparation.Apply([r, o], _ => 4.5f, []); Check(r.Points[0][2] == 6 && o.Points[0][2] == 0, "Ring verschoben");
}

static void SmallRoundabout()
{
    (double, double) At(double deg, double r) => (100 + r * Math.Cos(deg * Math.PI / 180), 50 - r * Math.Sin(deg * Math.PI / 180));
    RoadEntry Ring(string id, long a, long b, double from, double to, double r)
    {
        var e = OneWay(id, "tertiary", a, b, 1, [.. Enumerable.Range(0, 7).Select(i => At(from + (to - from) * i / 6, r))]); e.Runs[0].Roundabout = true; return e;
    }
    List<RoadEntry> Build(double r, double third = 270) =>
    [
        Ring("r1", 1, 4, 0, 90, r), Ring("r2", 4, 2, 90, 180, r), Ring("r3", 2, 3, 180, third, r), Ring("r4", 3, 1, third, 360, r),
        TwoWay("east", "tertiary", 1, 11, 2, At(0, r), (250, 50)), TwoWay("west", "tertiary", 12, 2, 2, (-50, 50), At(180, r)), TwoWay("south", "residential", 3, 13, 2, At(third, r), At(third, 120)),
        TwoWay("yard", "service", 4, 14, null, At(90, r), (100, -20)),
    ];
    var roads = Build(9.5);
    Check(SmallRounds.Prepare(roads) == 1 && roads.Count == 4 && !roads.Any(r => r.Runs[0].Roundabout == true), $"{roads.Count} Straßen");
    long node = SmallRounds.Nodes.Single(); var arms = roads.Where(r => r.Id != "yard").Select(r => (R: r, AtStart: r.Start!.OsmNode == node)).ToList();
    Check(arms.All(e => (e.AtStart ? e.R.Start : e.R.End)!.OsmNode == node && (e.AtStart ? e.R.Points[0] : e.R.Points[^1]) is var p && Math.Abs(p[0] - 100) < 0.3 && Math.Abs(p[2] - 50) < 0.3 && e.R.Runs[^1].To == e.R.Points.Count - 1), "Arme enden nicht in der Mitte");
    var yard = roads.Single(r => r.Id == "yard"); Check(yard.Start!.Kind == "trimmed" && Math.Abs(50 - yard.Points[0][2] - SmallRounds.Rim) < 0.2 && SmallRounds.Rest.Single().R == yard, $"Zufahrt endet {50 - yard.Points[0][2]:0.0} m vor der Mitte");
    using var src = FakePrefabs((SmallRounds.Tee.Prefab, [(new(0, 0, -18.61f), Vector3.UnitZ), (new(18.61f, 0, 0), -Vector3.UnitX), (new(0, 0, 18.61f), -Vector3.UnitZ)]));
    Junctions.Reset(); var plan = SmallRounds.PlanAt(node, arms)!;
    Check(plan.Def == SmallRounds.Tee && plan.Arms[2].Road.Id == "south" && Junctions.Prepare(plan, src, out var why), "nicht gesetzt");
    // die Zufahrt ohne eigenen Arm reicht danach bis unter den Rand
    var hub = plan.NodePos.SelectMany(u => plan.NodePos, (u, v) => (u, v)).MaxBy(w => System.Numerics.Vector3.Distance(w.u, w.v)) is var far ? (far.u + far.v) / 2 : default; bool under = SmallRounds.ReachUnder(roads, [plan]) == 1; var yp = yard.Points[0];
    Check(under && Math.Abs(Math.Sqrt(Math.Pow(yp[0] - hub.X, 2) + Math.Pow(yp[2] - hub.Z, 2)) - SmallRounds.Under) < 0.05 && yp[1] < hub.Y, $"Zufahrt endet bei {yp[0]:0.0}, {yp[2]:0.0}");
    // ein kurzer dritter Arm, 6° schräg: das Prefab dreht sich nach ihm, bei einem langen bleibt es bei den beiden anderen
    foreach (var (reach, turned) in new[] { (60.0, true), (120, false) })
    {
        var lot = Build(9.5, 264); var third = lot.Single(r => r.Id == "south"); third.Points[^1] = [At(264, reach).Item1, 0, At(264, reach).Item2];
        Check(SmallRounds.Prepare(lot) == 1, "Ring nicht ersetzt"); long at = SmallRounds.Nodes.Single(); Junctions.Reset();
        var tee = SmallRounds.PlanAt(at, lot.Where(r => r.Id != "yard").Select(r => (R: r, AtStart: r.Start!.OsmNode == at)).ToList())!; Check(Junctions.Prepare(tee, src, out _), "nicht gesetzt");
        var dq = tee.NodePos[tee.NodeOf[2]] - (tee.NodePos[tee.NodeOf[0]] + tee.NodePos[tee.NodeOf[1]]) / 2; double off = Math.Atan2(-dq.X, dq.Z) * 180 / Math.PI;
        Check(turned ? Math.Abs(off - 6) < 1 : Math.Abs(off) < 1, $"dritter Arm {reach:0} m: Prefab {off:0.0}° gedreht");
    }
    // Einmündung gleich dahinter: rückt so weit ab, dass der Übergang (zwei Stücke, 30 m) hinpasst; weiter weg bleibt sie liegen
    using (var two = FakePrefabs((SmallRounds.Tee.Prefab, [(new(0, 0, -18.61f), Vector3.UnitZ), (new(18.61f, 0, 0), -Vector3.UnitX), (new(0, 0, 18.61f), -Vector3.UnitZ)]),
                                 (Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)])))
        foreach (var (dist, room) in new[] { (53.0, 32.0), (70, 43.4) })
        {
            var lot = Build(9.5); var third = lot.Single(r => r.Id == "south"); third.Points[^1] = [100, 0, 50 + dist];
            Check(SmallRounds.Prepare(lot) == 1, "Ring nicht ersetzt"); long at = SmallRounds.Nodes.Single(); Junctions.Reset();
            var tee = SmallRounds.PlanAt(at, lot.Where(r => r.Id != "yard").Select(r => (R: r, AtStart: r.Start!.OsmNode == at)).ToList())!; Check(Junctions.Prepare(tee, two, out _), "nicht gesetzt");
            var on = TwoWay("on", "residential", 13, 15, null, (100, 50 + dist), (100, 130 + dist)); var lane = TwoWay("lane", "service", 13, 16, null, (100, 50 + dist), (150, 50 + dist));
            var t = new Junctions.Plan { OsmNode = 13, Anchor = new(100, 0, (float)(50 + dist)), Def = Junctions.TMM, Arms = [new(third, new(0, -1)), new(on, new(0, 1)), new(lane, new(1, 0))] };
            Check(Junctions.Prepare(t, two, out var no), $"Einmündung nicht gesetzt: {no}");
            float gap = Vector3.Distance(t.NodePos[t.NodeOf[0]], tee.NodePos[tee.NodeOf[2]]); Check(Math.Abs(gap - room) < 0.6, $"{dist:0} m: {gap:0.0} m zwischen den Prefabs");
        }
    var s = plan.NodePos[plan.NodeOf[2]]; Check(MathF.Abs(s.X - 100) < 0.5f && MathF.Abs(s.Z - 68.6f) < 0.5f, $"Südarm bei {s}");
    // zu groß, zu schräg: Ring bleibt
    foreach (var l in new[] { Build(20), Build(9.5, 225) }) Check(SmallRounds.Prepare(l) == 0 && l.Count == 8, "Ring ersetzt");
    // vier Straßen, Radius 13,2 m: das Prefab mit vier Armen; ist eine zu kurz oder sind es nur drei, bleibt der Ring
    foreach (var (reach, three) in new[] { (80.0, false), (30, false), (80, true) })
    {
        var lot = Build(13.2); int count = lot.Count; var north = lot.Single(r => r.Id == "yard"); north.Points[^1] = [100, 0, 50 - reach]; if (!three) north.Runs[0].Highway = "residential";
        bool fits = reach > 50 && !three; Check(SmallRounds.Prepare(lot) == (fits ? 1 : 0) && lot.Count == (fits ? 4 : count), $"{reach} m, drei {three}: {lot.Count} Straßen");
        if (!fits) continue;
        long at = SmallRounds.Nodes.Single(); Junctions.Reset(); var made = SmallRounds.PlanAt(at, lot.Select(r => (R: r, AtStart: r.Start!.OsmNode == at)).ToList())!;
        using var big = FakePrefabs((SmallRounds.Cross.Prefab, [(new(0, 0, 36), -Vector3.UnitZ), (new(-36, 0, 0), Vector3.UnitX), (new(0, 0, -36), Vector3.UnitZ), (new(36, 0, 0), -Vector3.UnitX)]));
        Check(made.Def == SmallRounds.Cross && Junctions.Prepare(made, big, out _) && made.Arms.Take(2).All(x => x.Road.Runs[0].Highway == "tertiary"), "nicht gesetzt");
        for (int i = 0; i < 4; i++) { var v = made.NodePos[made.NodeOf[i]] - made.Anchor; Check(Vector2.Dot(Vector2.Normalize(new(v.X, v.Z)), Vector2.Normalize(made.Arms[i].Away)) > 0.95f, $"Arm {made.Arms[i].Road.Id} am falschen Knoten"); }
    }
    // Fußweg um die Ecke zwischen zwei Armen (Osten und Süden): dort ja, an der nächsten Ecke, längs eines Arms und weit weg nicht
    static RoundPathEntry Trail(params (double X, double Z)[] q) => new() { Points = [.. q.Select(v => new[] { v.X, v.Z })] };
    var around = Trail((20, 8), (15, 15), (8, 20)); const float right = MathF.PI / 2;
    Check(WalksBeside.Around(around, default, 0, right) && !WalksBeside.Around(around, default, right, 2 * right) && !WalksBeside.Around(Trail((20, 3), (34, 3)), default, 0, right)
        && !WalksBeside.Around(Trail((50, 40), (40, 50)), default, 0, right) && WalksBeside.Around(Trail((20, -8), (15, -15), (8, -20)), default, 3 * right, 0), "Fußweg an der Ecke");
    // Service-Weg, der am Ende Einbahnstraße ist: Hat der Anschlussbogen den Abschnitt geschluckt, kommt er an derselben Stelle wieder
    var aisle = TwoWay("lane", "service", 21, 22, null, (0, 0), (40, 0), (80, 0)); aisle.Runs = [aisle.Runs[0].Span(0, 1), aisle.Runs[0].Span(1, 2)]; aisle.Runs[1].Oneway = true;
    var kept = Junctions.OnewayParts([aisle]); aisle.Points = [.. Enumerable.Range(0, 9).Select(i => new double[] { 10 * i, 0, 0 })]; aisle.Runs = [aisle.Runs[0].Span(0, 8)];
    Check(Junctions.KeepOneway([aisle], kept) == 1 && aisle.Runs is [{ Oneway: false, From: 0, To: 4 }, { Oneway: true, From: 4, To: 8 }], $"Läufe {string.Join(" ", aisle.Runs.Select(x => $"{x.From}–{x.To} {x.Oneway}"))}");
    SmallRounds.Nodes.Clear(); SmallRounds.Rest.Clear(); Junctions.Reset();
}

static void EdgeEnds()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    // Straße nach Osten, die Zufahrt trifft sie von Nordwesten im Winkel deg; ihr Ende liegt 3 m neben der Mitte
    foreach (double deg in new[] { 25.0, 90 })
    {
        var main = TwoWay("main", "tertiary", 1, 2, 2, (-100, 0), (0, 0), (100, 0)); main.Role = "connector";
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180); double end = deg < 60 ? 3 : 5.5;
        var lane = TwoWay("lane", "service", 3, 4, null, [.. new[] { 60.0, 40, 20, 10, 0 }.Select(q => (-c * q, -end - s * q))]); lane.Role = MappingConfig.VisibleRole;
        lane.End = new EndInfo { Kind = "trimmed", OsmNode = 9 }; Junctions.YieldEnds.Clear(); Junctions.YieldEnds.Add((lane, lane.End));
        Overlaps.CenterOf = run => cfg.Resolve(run).ModelCenter;
        int n = Overlaps.TuckYields([main, lane], run => cfg.Resolve(run).Width / 2); double y = main.Points[0][1];
        Check(deg < 60 ? n == 1 && Math.Abs(lane.Points[^1][1] - (y - Overlaps.TuckDrop)) < 0.01 && lane.Points[^1][2] is > -3 and < 0 && lane.Points[0][1] == y : n == 0 && lane.Points[^1][2] == -end, $"{deg}°: {n}, Ende {lane.Points[^1][2]:0.0}, Höhe {lane.Points[^1][1] - y:0.00}");
        var (own, st) = (cfg.Resolve(lane.Runs[0]), cfg.Resolve(main.Runs[0])); var bar = DeadEnds.AlongEdge(lane, false, own, main, [st, st]); Check(bar is not null, "keine Sperre am Rand"); var (a, b) = bar!.Value;
        float edge = -(TerrainClearance.PavedHalf + DeadEnds.EdgeStand), wide = System.Numerics.Vector2.Distance(a, b); double mouth = own.Width / s + 2 * DeadEnds.Extra;
        Check(Math.Abs(wide - mouth) < 0.5 && (deg > 60 || Math.Abs(a.Y - edge) < 0.15 && Math.Abs(b.Y - edge) < 0.15) && Math.Abs(a.Y - b.Y) < 0.2, $"{deg}°: Sperre {wide:0.0} statt {mouth:0.0} m, z {a.Y:0.0} bis {b.Y:0.0}, Rand {edge:0.0}");
    }
    Junctions.YieldEnds.Clear();
}

static void OwnTee()
{
    var cfg = MappingConfig.Load(ShippedMapping()); using var src = new Interchanges.PpdSource(null, null);
    // beide Seiten der Straße, in und gegen ihre Punktfolge; der Weg läuft erst spitz weg, dann neben ihr her
    foreach (int hand in new[] { 1, -1 }) foreach (bool along in new[] { true, false }) foreach (bool starts in new[] { true, false })
    {
        int dir = along ? 1 : -1; Junctions.Reset(); Junctions.YieldEnds.Clear();
        var main = TwoWay("main", "tertiary", 1, 2, 2, [.. new[] { 0, 6, 12, 20, 30, 45, 60, 100 }.Select(x => ((double)(along ? x : 100 - x), 0.0))]); main.Role = "connector";
        var pts = new[] { (6.0, 2.9), (15.0, 6.7), (19, 8), (24, 9), (40, 9), (70, 9) }.Select(q => (along ? q.Item1 : 100 - q.Item1, -q.Item2 * hand)).ToArray(); if (!starts) pts = [.. pts.Reverse()];
        var lane = TwoWay("lane", "service", 3, 4, null, pts); lane.Role = MappingConfig.VisibleRole; var cut = new EndInfo { Kind = "trimmed", OsmNode = 9 }; if (starts) lane.Start = cut; else lane.End = cut;
        // an der Kreuzung liegt schon ein anderes Prefab: Der Verweis darauf wechselt zum neuen Stück
        foreach (var e in new[] { main.Start!, main.End! }) e.Kind = "node"; Junctions.YieldEnds.Add((lane, cut));
        List<RoadEntry> roads = [main, lane]; List<Junctions.Plan> plans = []; var notes = new List<string>();
        Check(OwnTees.Apply(roads, [], plans, cfg.Resolve, src, notes) == 1 && plans.Count == 1 && roads.Count == 3, $"{hand}/{along}/{starts}: {string.Join("; ", notes)}");
        var p = plans[0]; var s = OwnTees.Shapes[0]; var ppd = s.Ppd;
        for (int i = 0; i < 3; i++)
        {
            var r = p.Arms[i].Road; var end = Junctions.StartsAt(r, p.Anchor) ? r.Points[0] : r.Points[^1]; var kind = Junctions.StartsAt(r, p.Anchor) ? r.Start : r.End;
            Check(Math.Abs(end[0] - p.NodePos[i].X) + Math.Abs(end[2] - p.NodePos[i].Z) < 0.01 && kind!.Kind == "prefab" && r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1, $"Arm {i} endet nicht am Knoten");
        }
        Check(!Junctions.StartsAt(p.Arms[p.Origin].Road, p.Anchor), "Ursprung an einer Straße, die dort beginnt");
        float Ring(IReadOnlyList<System.Numerics.Vector2> l) => MathF.Abs(Enumerable.Range(0, l.Count).Sum(i => l[i].X * l[(i + 1) % l.Count].Y - l[(i + 1) % l.Count].X * l[i].Y)) / 2;
        float area = Ring(s.Outline), tris = OwnTees.Triangles(s.Outline).Sum(t => Ring([s.Outline[t.A], s.Outline[t.B], s.Outline[t.C]]));
        Check(area is > 130 and < 320 && Math.Abs(area - tris) < 0.5f, $"Fläche {area:0.0}, Dreiecke {tris:0.0} m²");
        // sichtbare Fläche: genau so groß wie der Umriss, Bild von der Mitte zum Rand; das Netz darunter deckt sich mit ihr und hat keins
        var parts = OwnTees.GameParts(s); foreach (var part in parts.Take(2))
        {
            float sum = 0; for (int t = 0; t < part.I.Count; t += 3) { var (a, b, c) = (part.V[part.I[t]].P, part.V[part.I[t + 1]].P, part.V[part.I[t + 2]].P); var x = System.Numerics.Vector3.Cross(b - a, c - a); sum += x.Length() / 2; Check(x.Y <= 1e-4f, "Dreieck zeigt nach unten"); }
            Check(Math.Abs(sum - area) < 0.6f, $"Teil {(part.Plain ? "Netz" : "Asphalt")}: {sum:0.0} statt {area:0.0} m²");
        }
        Check(parts.Length == 3 && parts[0].Plain && parts[0].Part.StartsWith("coll") && parts[1].V.All(v => v.T.X is >= OwnTees.MidU - 0.001f and <= OwnTees.EdgeU + 0.001f), "Lage des Bildes");
        int bytes = 112 + 48 + 300 + parts.Sum(x => x.V.Count * x.Stride + x.I.Count * 2); Check(HeightSignModel.Pmg(parts).Length == bytes, "Länge der .pmg");
        var model = TruckLib.Models.Model.Load(new MemoryStream(HeightSignModel.Pmd(2, ["/a.mat", "/b.mat", "/c.mat"])), new MemoryStream(HeightSignModel.Pmg(parts)));
        Check(string.Join(",", model.Parts.Select(x => $"{x.Name}:{x.Pieces.Count}")) == "coll_base:1,vis:2" && model.Looks[0].Materials.Count == 3, string.Join(",", model.Parts.Select(x => $"{x.Name}:{x.Pieces.Count}")));
        // Fahrspuren: jede hinein hat einen Weg hinaus, Verweise beidseitig, Anschlüsse ohne Sprung; zwischen den beiden spitzen Armen führt keiner
        Check(ppd.NavCurves.Count == 10 && ppd.NavNodes.Count == 6 && ppd.Nodes.All(n => ppd.NavCurves[n.InputLines[0]].NextLines.Count > 0 && ppd.NavCurves[n.OutputLines[0]].PreviousLines.Count > 0), $"{ppd.NavCurves.Count} Kurven");
        for (int c = 0; c < ppd.NavCurves.Count; c++)
            foreach (int x in ppd.NavCurves[c].NextLines) Check(ppd.NavCurves[x].PreviousLines.Contains(c) && System.Numerics.Vector3.Distance(ppd.NavCurves[c].EndPosition, ppd.NavCurves[x].StartPosition) < 0.01f, $"Kurve {c} → {x}");
        // Rand fürs Gelände: beginnt rechts der Einfahrt jedes Knotens
        foreach (var n in ppd.Nodes) { var right = new System.Numerics.Vector3(-n.Direction.Z, 0, n.Direction.X); var q = n.TerrainPoints[0][0].Position - n.Position; Check(System.Numerics.Vector3.Dot(q, right) > 2 && Math.Abs(System.Numerics.Vector3.Dot(q, n.Direction)) < 0.5f, $"Geländerand bei {q}"); }
        using var ms = new MemoryStream(); ppd.Serialize(new BinaryWriter(ms)); ms.Position = 0; Check(TruckLib.Models.Ppd.PrefabDescriptor.Load(ms).NavCurves.Count == 10, "nicht lesbar");
    }
    Check(OwnTees.Mat("asphalt", true).Contains("\tsubstance : \"road\"\n") && !OwnTees.Mat("white", false).Contains("substance"), "Stoff des Asphalts fehlt");
    OwnTees.Clear(); Junctions.Reset(); Junctions.YieldEnds.Clear();
}

static void WalkOverEntry()
{
    static Vector2 V(double[] q) => new((float)q[0], (float)q[2]); static RoadEntry At(double y, RoadEntry r) { foreach (var q in r.Points) q[1] = y; return r; }
    foreach (string side in new[] { "service", "residential" })
    {
        using var src = new Interchanges.PpdSource(null, null); Junctions.Reset(); OwnJunctions.Reset(); var n = OwnShape.Narrow;
        var arms = new[] { At(5, TwoWay("a", "residential", 1, 60, null, (0, 0), (-40, 0), (-80, 0))), At(5, TwoWay("b", "residential", 1, 61, null, (0, 0), (40, 0), (80, 0))), At(5, TwoWay("c", side, 1, 62, null, (0, 0), (0, 40), (0, 80))) };
        foreach (var r in arms[..2]) foreach (var x in r.Runs) x.Sidewalk = "both";
        var o = new OwnJunctions.Site { P = new Junctions.Plan { OsmNode = 1, Anchor = new(0, 5, 0), Def = Junctions.TMM, Arms = [new(arms[0], new(-1, 0)), new(arms[1], new(1, 0)), new(arms[2], new(0, 1))] }, Kinds = [n, n, n] };
        Check(OwnJunctions.Place(o, src), o.Why); OwnJunctions.Walks(); var d = o.Shape!.Sides[0]; bool entry = side == "service"; int k = d.Node, l = (k + 1) % 3;
        Check(o.Walk.All(w => w) && d.Over == entry && OwnJunctions.WalksOver == (entry ? 1 : 0), $"{side}: läuft durch {d.Over}");
        // vor der Mündung: Gehweg 3 m breit und eben mit der Straße; an der Straßenecke liegt dort Asphalt
        bool On(Vector2 q) => CarParks.InRing(o.Shape.WalkArea(k), q) || CarParks.InRing(o.Shape.WalkArea(l), q); Check(On(new(0.3f, 3.5f)) == entry && On(new(-0.3f, 5.2f)) == entry && !On(new(0.3f, 5.8f)) && On(new(7.5f, 3.5f)) && On(new(-7.5f, 3.5f)), $"{side}: Fläche");
        foreach (float x in new[] { 1.5f, -1.5f }) if (entry) Check(new[] { k, l }.Where(i => CarParks.InRing(o.Shape.WalkArea(i), new(x, 4))).All(i => o.Shape.WalkTop(i, new(x, 4)) < 0.03f), "Bordstein vor der Zufahrt");
        // Rand zum Gelände: nie auf der Fahrbahn, am Knoten der Zufahrt auf ihrer Kante
        foreach (int i in new[] { k, l }) { var rim = o.Shape.Rim(i, true); Vector2 mid = o.Centre; Check(rim.All(q => !o.Shape.Inside(q.P + Vector2.Normalize(q.P - mid) * 0.05f)), $"{side}: Rand auf der Fahrbahn"); if (entry) Check(rim.Any(q => q.Up == 0 && q.P.Y > d.A - 0.5f), "Kante der Zufahrt fehlt"); }
        // ein eigener Gehweg daneben läuft auf Höhe der Fahrbahn über die Zufahrt, unter einer Straße bleibt er
        var path = At(4.85, TwoWay("weg", "footway", 7, 8, null, (-40, 6), (40, 6))); int levelled = WalkJoins.Level([.. arms, path], x => x.Highway == "footway" ? 1.2f : 2.4f); double y = Junctions.HeightAt(path, true, 40);
        Check(levelled == (entry ? 1 : 0) && Math.Abs(y - (entry ? 5.04 : 4.85)) < 0.005 && path.Points[0][1] == 4.85 && path.Points[^1][1] == 4.85, $"{side}: {levelled}, Höhe {y:0.00}");
    }
    Junctions.Reset(); OwnJunctions.Reset();
}

static void WalkCornerJoined()
{
    static Vector2 V(double[] q) => new((float)q[0], (float)q[2]); static RoadEntry At(double y, RoadEntry r) { foreach (var q in r.Points) q[1] = y; return r; }
    using var src = new Interchanges.PpdSource(null, null); Junctions.Reset(); OwnJunctions.Reset(); var n = OwnShape.Narrow;
    var arms = new[] { At(5, TwoWay("a", "service", 1, 60, null, (0, 0), (-40, 0), (-80, 0))), At(5, TwoWay("b", "service", 1, 61, null, (0, 0), (40, 0), (80, 0))), At(5, TwoWay("c", "service", 1, 62, null, (0, 0), (0, 40), (0, 80))) };
    var o = new OwnJunctions.Site { P = new Junctions.Plan { OsmNode = 1, Anchor = new(0, 5, 0), Def = Junctions.TMM, Arms = [new(arms[0], new(-1, 0)), new(arms[1], new(1, 0)), new(arms[2], new(0, 1))] }, Kinds = [n, n, n] };
    Check(OwnJunctions.Place(o, src), o.Why); int k = Enumerable.Range(0, 3).Single(i => o.Shape!.Border[i].All(q => q.X > 0 && q.Y > 0)); o.Walk[k] = true;
    var kerb = o.Shape!.Border[k]; List<Vector2> area = [.. kerb, .. Enumerable.Reverse(OwnShape.Outer(kerb, OwnShape.WalkWidth))]; float edge = kerb.Max(q => q.X); const double Top = 5.08;
    (List<RoadEntry> Roads, int Joined) Run(List<(RoadEntry, RoadEntry)> pairs, params RoadEntry[] l) { List<RoadEntry> roads = [.. arms, .. l]; int joined = WalkJoins.Apply(roads, pairs, [], x => x.Highway == "footway" ? 1.2f : 2.4f); return ([.. roads.Skip(3)], joined); }
    bool Flush(double[] p) => CarParks.InRing(area, V(p)) && Math.Abs(p[1] - Top) < 1e-3;
    // schräg auf die Ecke zu und bis auf die Fahrbahn: endet unter der Rückseite, der Anfang bleibt
    var skew = At(4.8, TwoWay("schräg", "footway", 7, 8, null, (30, 34), (14, 15), (1, 1))); var (one, joined) = Run([], skew);
    Check(joined == 1 && one.Count == 1 && Flush(skew.Points[^1]) && skew.End is { Kind: "trimmed", OsmNode: null } && skew.Points[0] is [30, 4.8, 34] && !skew.Points.Any(p => o.Shape.Inside(V(p))) && skew.Runs[^1].To == skew.Points.Count - 1, $"{joined} Anschlüsse: {string.Join(" ", skew.Points.Select(p => $"({p[0]:0.0}, {p[1]:0.00}, {p[2]:0.0})"))}");
    // knapp davor zu Ende: bis unter sie verlängert; einer, der weiter weg aufhört, nicht
    foreach (var (gap, fits) in new[] { (0.8f, true), (2.5f, false) })
    {
        var near = At(4.9, TwoWay("knapp", "footway", 7, 8, null, (60, 3.9), (edge + gap, 3.9))); (_, joined) = Run([], near); Check(joined == (fits ? 1 : 0) && Flush(near.Points[^1]) == fits && near.Points[0][1] == 4.9, $"{gap} m davor: {joined}, Ende bei {near.Points[^1][0]:0.0} (Kante {edge:0.0})");
    }
    // um die Ecke herum: zwei Stücke, dazwischen führt sie den Weg weiter; Anschlüsse an andere Wege bleiben am jeweiligen Stück
    var round = At(5, TwoWay("herum", "footway", 7, 8, null, (60, 3.9), (7.6, 3.9), (3.9, 7.6), (3.9, 60))); RoadEntry before = At(5, TwoWay("davor", "footway", 6, 7, null, (90, 3.9), (60, 3.9))), after = At(5, TwoWay("danach", "footway", 8, 9, null, (3.9, 60), (3.9, 90))); var links = new List<(RoadEntry, RoadEntry)> { (before, round), (round, after) };
    (one, joined) = Run(links, round); Check(joined == 2 && one.Count == 2 && Flush(one[0].Points[^1]) && Flush(one[1].Points[0]) && one[0].Points[0][0] == 60 && one[1].Points[^1][2] == 60 && links[0] == (before, one[0]) && links[1] == (one[1], after) && one[0].Id != one[1].Id && one[0].End!.OsmNode is null && one[1].Start!.OsmNode is null && one[1].End!.OsmNode == 8, $"herum: {joined}, {one.Count} Stücke");
    // gleich hinter der Ecke läuft er unter einer Straße hindurch: Dort höbe ihn der Anschluss durch den Asphalt
    float back = area.Where(q => q.X > 6).Max(q => q.Y); var street = At(5, TwoWay("Straße", "residential", 20, 21, null, (2, back + 4), (60, back + 4))); var dive = At(4.75, TwoWay("darunter", "footway", 7, 8, null, (7, 60), (7, 1))); var was = dive.Points.Select(p => (double[])p.Clone()).ToList();
    (_, joined) = Run([], street, dive); Check(joined == 0 && dive.Points.Zip(was).All(p => p.First.SequenceEqual(p.Second)), $"unter der Straße: {joined}");
    Junctions.Reset(); OwnJunctions.Reset();
}

static void OwnJunction()
{
    static System.Numerics.Vector2 V2(double[] q) => new((float)q[0], (float)q[2]);
    static float Ring(IReadOnlyList<System.Numerics.Vector2> l) => MathF.Abs(Enumerable.Range(0, l.Count).Sum(i => l[i].X * l[(i + 1) % l.Count].Y - l[(i + 1) % l.Count].X * l[i].Y)) / 2;
    static float Area(HeightSignModel.Mesh m) { float sum = 0; for (int t = 0; t < m.I.Count; t += 3) { var x = System.Numerics.Vector3.Cross(m.V[m.I[t + 1]].P - m.V[m.I[t]].P, m.V[m.I[t + 2]].P - m.V[m.I[t]].P); sum += x.Length() / 2; Check(x.Y <= 1e-3f, "Dreieck zeigt nach unten"); } return sum; }
    static RoadEntry Arm(string id, double deg, double len, bool starts, double bend = 0)
    {
        // gerade ab dem Knoten oder in einem Bogen (Grad auf 40 m)
        var pts = new List<(double, double)> { (0, 0) }; double a = deg * Math.PI / 180; for (double s = 0; s < len; s += 10) { pts.Add((pts[^1].Item1 + 10 * Math.Cos(a), pts[^1].Item2 + 10 * Math.Sin(a))); a += bend / 4 * Math.PI / 180; }
        if (!starts) pts.Reverse(); return TwoWay(id, "service", starts ? 1 : 100 + deg.GetHashCode() % 97, starts ? 200 + deg.GetHashCode() % 97 : 1, null, [.. pts]);
    }
    static OwnJunctions.Site Site(long node, OwnShape.Kind[] kinds, params RoadEntry[] roads)
    {
        var at = new System.Numerics.Vector3(0, 5, 0); foreach (var r in roads) foreach (var q in r.Points) q[1] = 5;
        System.Numerics.Vector2 Away(RoadEntry r) { bool st = Junctions.StartsAt(r, at); return System.Numerics.Vector2.Normalize(V2(st ? r.Points[1] : r.Points[^2]) - V2(st ? r.Points[0] : r.Points[^1])); }
        return new() { P = new Junctions.Plan { OsmNode = node, Anchor = at, Def = Junctions.TMM, Arms = [.. roads.Select(r => new Junctions.Arm(r, Away(r)))] }, Kinds = kinds };
    }
    using var src = new Interchanges.PpdSource(null, null); var look = new OwnTees.Look("/n.mat", "/a.mat", "/l.mat", "/d.mat", "/e.mat", "/w.mat", "/g.mat");
    OwnShape.Kind w = OwnShape.Wide, n = OwnShape.Narrow, d = OwnShape.Dirt; long id = 1000;
    (OwnShape.Kind[] K, double[] Deg, double[] Bend)[] cases = [([n, n, n], [180, 0, 90], [0, 0, 0]), ([w, w, n], [180, 10, -55], [0, 20, 0]), ([w, w, n], [180, 0, 28], [0, 0, 0]), ([w, w, w], [170, 0, 235], [15, -15, 10]),
        ([w, n, n], [180, 0, 80], [0, 0, 30]), ([d, d, d], [180, 60, -60], [0, 0, 0]), ([n, n, d], [180, 0, 75], [0, 0, 40]), ([n, n, n, n], [180, 0, 70, 250], [0, 0, 0, 0]), ([w, w, n, d], [185, 0, 100, -100], [0, 0, 20, 20]), ([n, d, n], [180, 0, -120], [0, 0, 0])];
    foreach (var (k, deg, bend) in cases) foreach (bool starts in new[] { true, false })
    {
        Junctions.Reset(); OwnJunctions.Reset(); var name = $"{string.Join("/", deg)} {(starts ? "ab" : "zu")}"; var roads = deg.Select((x, i) => Arm("r" + i, x, 80, starts, bend[i])).ToArray(); var was = roads.Select(r => r.Points.Select(V2).ToList()).ToArray();
        var o = Site(++id, k, roads); Check(OwnJunctions.Place(o, src), $"{name}: {o.Why}"); var (p, s) = (o.P, o.Shape!); int m = deg.Length; Check(OwnJunctions.Is(p.Def) && p.Def.Prefab.Unit.Length <= 12, "Name");
        for (int i = 0; i < m; i++)
        {
            // jeder Knoten liegt auf der Straße, schaut in ihre Richtung, und sie endet dort
            var r = p.Arms[i].Road; bool st = Junctions.StartsAt(r, p.Anchor); var node = new System.Numerics.Vector2(p.NodePos[p.NodeOf[i]].X, p.NodePos[p.NodeOf[i]].Z); var line = new OwnTees.Line(was[Array.IndexOf(roads, r)], Enumerable.Repeat(0.0, 99));
            Check(line.Near(node).D < 0.45f && System.Numerics.Vector2.Distance(V2(st ? r.Points[0] : r.Points[^1]), node) < 0.01f && (st ? r.Start : r.End)!.Kind == "prefab" && r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1, $"{name}: Arm {i} liegt {line.Near(node).D:0.00} m neben der Straße");
            var next = System.Numerics.Vector2.Normalize(V2(r.Points[st ? 1 : ^2]) - node); var outw = -new System.Numerics.Vector2(p.Inward[p.NodeOf[i]].X, p.Inward[p.NodeOf[i]].Z); Check(System.Numerics.Vector2.Dot(next, outw) > 0.97f, $"{name}: Arm {i} knickt am Knoten");
        }
        Check(!Junctions.StartsAt(p.Arms[Array.IndexOf(p.NodeOf, p.Origin)].Road, p.Anchor), $"{name}: Ursprung an einer Straße, die dort beginnt");
        // Netz und sichtbare Fläche decken sich; Linien nur, wo die Straße davor welche hat
        o.Walk[0] = true; var parts = OwnJunctions.Parts(o, look, [.. s.Nodes.Select(b => b.K == w ? "broken_de" : "no_lanes")]); float net = Area(parts.First(x => x.Mat == "/n.mat").M), top = parts.Where(x => x.Mat is "/a.mat" or "/d.mat").Sum(x => Area(x.M));
        Check(Math.Abs(net - Ring(s.Ring)) < 0.5f && Math.Abs(net - top) < 0.02f * net, $"{name}: Netz {net:0.0}, Fläche {top:0.0}, Umriss {Ring(s.Ring):0.0} m²"); Check(parts.Any(x => x.Mat == "/l.mat") == k.Contains(w) && parts.Any(x => x.Mat == "/d.mat") == k.Contains(d), $"{name}: Teile {string.Join(" ", parts.Select(x => x.Mat))}");
        Check(parts.Where(x => x.M.Part.StartsWith("coll")).Select(x => x.Mat).SequenceEqual(["/n.mat", "/w.mat"]) && parts.TakeWhile(x => x.M.Part.StartsWith("coll")).Count() == 2, $"{name}: feste Teile");
        var model = TruckLib.Models.Model.Load(new MemoryStream(HeightSignModel.Pmd(2, [.. parts.Select(x => x.Mat)])), new MemoryStream(HeightSignModel.Pmg([.. parts.Select(x => x.M)]))); Check(model.Parts.Sum(x => x.Pieces.Count) == parts.Count, "Modell nicht lesbar");
        // Fahrspuren: von jedem Arm zu jedem anderen, ohne Sprung, auf der Fahrbahn, höchstens acht Kurven je Verbindung
        var ppd = o.Ppd; var ways = OwnLanes.Ways(s); Check(ways.Count == m * (m - 1) && ppd.NavNodes.Count == 2 * m && ppd.NavNodes.All(x => x.Connections.All(c => c.CurveIndices.Count <= 8)), $"{name}: {ways.Count} Wege");
        for (int c = 0; c < ppd.NavCurves.Count; c++) foreach (int x in ppd.NavCurves[c].NextLines) Check(ppd.NavCurves[x].PreviousLines.Contains(c) && System.Numerics.Vector3.Distance(ppd.NavCurves[c].EndPosition, ppd.NavCurves[x].StartPosition) < 0.02f, $"{name}: Kurve {c} → {x}");
        foreach (var c in ppd.NavCurves) foreach (var (q, _) in OwnTees.Points(c)) { var at = new System.Numerics.Vector2(q.X, q.Z) + o.Centre; Check(s.Inside(at) || s.Nodes.Any(b => System.Numerics.Vector2.Distance(b == s.A ? s.M.At(s.SA) : b == s.B ? s.M.At(s.SB) : b.Pos, at) < 2.6f), $"{name}: Spur bei {at} neben der Fahrbahn"); }
        foreach (var x in ppd.Nodes) { var right = new System.Numerics.Vector3(-x.Direction.Z, 0, x.Direction.X); var q = x.TerrainPoints[0][0].Position - x.Position; Check(System.Numerics.Vector3.Dot(q, right) > 2 && Math.Abs(System.Numerics.Vector3.Dot(q, x.Direction)) < 0.5f, $"{name}: Geländerand bei {q}"); }
        using var ms = new MemoryStream(); ppd.Serialize(new BinaryWriter(ms)); ms.Position = 0; Check(TruckLib.Models.Ppd.PrefabDescriptor.Load(ms).NavCurves.Count == ppd.NavCurves.Count, "nicht lesbar");
        // Gehweg: 3 m breit, in engen Ecken nur bis zur Mitte
        foreach (var b in s.Border) { var rim = OwnShape.Outer(b, 3); var kerb = new OwnTees.Line(b, Enumerable.Repeat(0.0, b.Count)); Check(rim.All(q => kerb.Near(q).D < 3.1f && !s.Inside(q)), $"{name}: Gehweg ragt auf die Fahrbahn"); }
    }
    // am Hang liegt sie in der Ebene ihrer Straßen; der Ursprungsknoten in der Karte dreht das Modell so, dass alle Knoten passen (Rechnung des Spiels, an gekippten Prefabs der Originalkarte gemessen)
    foreach (double turn in new[] { 0.0, 75, 200 }) foreach (bool starts in new[] { true, false })
    {
        Junctions.Reset(); OwnJunctions.Reset(); PrefabFootprint.Tilted.Clear(); var o = Site(++id, [n, n, d], Arm("a", 180 + turn, 80, starts), Arm("b", turn, 80, starts), Arm("c", 75 + turn, 80, starts)); double c0 = Math.Cos(turn * Math.PI / 180), s0 = Math.Sin(turn * Math.PI / 180);
        double At(double x, double z) => 5 + 0.06 * (x * c0 + z * s0) - 0.03 * (z * c0 - x * s0); foreach (var a in o.P.Arms) foreach (var q in a.Road.Points) q[1] = At(q[0], q[2]);
        Check(OwnJunctions.Place(o, src), o.Why); var map = new Map(); var pf = Junctions.Build(map, o.P, src); PrefabFootprint.FixPitch(map);
        Check(o.P.NodePos.All(q => Math.Abs(q.Y - At(q.X, q.Z)) < 0.02) && o.P.Arms.All(a => a.Road.Points.All(q => Math.Abs(q[1] - At(q[0], q[2])) < 0.02)), $"Hang {turn}: {string.Join(" ", o.P.NodePos.Select(q => $"{q.Y - At(q.X, q.Z):0.00}"))}");
        int f = pf.Origin, m = o.Ppd.Nodes.Count; var dir = o.Ppd.Nodes[f].Direction; var own = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.Atan2(dir.X, dir.Z) + MathF.PI);
        for (int k = 1; k < m; k++) { var want = System.Numerics.Vector3.Transform(o.Ppd.Nodes[(f + k) % m].Position - o.Ppd.Nodes[f].Position, pf.Nodes[0].Rotation * System.Numerics.Quaternion.Inverse(own)); Check(System.Numerics.Vector3.Distance(want, pf.Nodes[k].Position - pf.Nodes[0].Position) < 0.03f, $"Hang {turn} {starts}: Knoten {k} {want - (pf.Nodes[k].Position - pf.Nodes[0].Position)}"); }
    }
    // Bahnübergang: Die Gleisknoten liegen im Prefab tiefer als die Straße – es kippt davon nicht
    {
        var rail = new TruckLib.Models.Ppd.PrefabDescriptor(); foreach (var (x, y, z) in new[] { (0f, 0f, 0f), (9f, -0.34f, 7f), (14f, 0f, 0f), (4f, -0.34f, -7f) }) rail.Nodes.Add(new() { Position = new(x, y, z), Direction = z == 0 ? new(x == 0 ? 1 : -1, 0, 0) : new(0, 0, z > 0 ? -1 : 1) });
        PrefabFootprint.Reset(); var map = new Map(); var pf = Interchanges.AddPrefab(map, new(3, 5, 7), "o2_rail", rail, System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, 0.7f)); PrefabFootprint.Register(pf, rail); PrefabFootprint.FixPitch(map);
        Check(pf.Nodes.All(k => Math.Abs(System.Numerics.Vector3.Transform(-System.Numerics.Vector3.UnitZ, k.Rotation).Y) < 1e-3), $"Bahnübergang gekippt ({string.Join(" ", pf.Nodes.Select(k => $"{k.Position.Y:0.00}"))})"); PrefabFootprint.Reset();
    }
    // hinter dem Knoten: die ebene Fläche um die Kreuzung geht weich in die Steigung über, das andere Ende bleibt
    {
        Junctions.Reset(); OwnJunctions.Reset(); var o = Site(++id, [n, n, n], Arm("a", 180, 80, true), Arm("b", 0, 80, true), Arm("c", 90, 80, true)); var r = o.P.Arms[1].Road; foreach (var q in r.Points) q[1] = 5 + 0.12 * Math.Max(0, q[0] - 20); double top = r.Points[^1][1];
        Check(OwnJunctions.Place(o, src), o.Why); r = o.P.Arms[1].Road; var g = Enumerable.Range(1, r.Points.Count - 1).Select(i => (r.Points[i][1] - r.Points[i - 1][1]) / Math.Abs(r.Points[i][0] - r.Points[i - 1][0])).ToList();
        Check(Enumerable.Range(1, g.Count - 1).All(i => Math.Abs(g[i] - g[i - 1]) < 0.11) && g.Max() < 0.125 && Math.Abs(r.Points[^1][1] - top) < 1e-3, $"Gefälle {string.Join(" ", g.Select(x => $"{x:0.000}"))}");
    }
    // Fußwege, die an der Kreuzung enden: genau bis an ihren Rand, ob sie davor aufhörten oder darin
    {
        Junctions.Reset(); OwnJunctions.Reset(); var o = Site(++id, [n, n, n], Arm("a", 180, 80, true), Arm("b", 0, 80, true), Arm("c", 90, 80, true)); Check(OwnJunctions.Place(o, src), o.Why);
        foreach (double end in new[] { -9.0, -0.5 }) { var foot = TwoWay("foot", "footway", 7, 8, null, (1, -30), (1, end)); foreach (var q in foot.Points) q[1] = 5; Check(OwnJunctions.Meet(o, foot, false, 1.2f, OwnJunctions.Off(o, V2(foot.Points[^1]))) == true && Math.Abs(foot.Points[^1][2] + 2.4) < 0.25, $"Fußweg ab {end}: {foot.Points[^1][2]:0.00}"); }
        var by = TwoWay("by", "footway", 7, 8, null, (-30, -6), (0, -6)); Check(OwnJunctions.Meet(o, by, false, 1.2f, OwnJunctions.Off(o, V2(by.Points[^1]))) is null, "Weg daneben gehört nicht dazu");
    }
    // ein Feldweg, der schräg abzweigt, wird nicht mehr die Straße entlang gerückt und quer herangeführt; läuft er fast neben ihr her, schon
    {
        var mats = OwnTees.Materials; OwnTees.Materials = look;
        foreach (var (angle, stays) in new[] { (30.0, true), (7.0, false) })
        {
            Junctions.Reset(); OwnJunctions.Reset(); double x = Math.Cos(angle * Math.PI / 180), z = Math.Sin(angle * Math.PI / 180); RoadEntry a = TwoWay("a", "residential", 1, 60, null, (0, 0), (-60, 0), (-120, 0)), b = TwoWay("b", "residential", 1, 61, null, (0, 0), (60, 0), (120, 0)), c = TwoWay("c", "track", 1, 62, null, (0, 0), (40 * x, 40 * z), (90 * x, 90 * z));
            var roads = new List<RoadEntry> { a, b, c }; foreach (var r in roads) foreach (var q in r.Points) q[1] = 5; var was = c.Points.Select(V2).ToList();
            OwnJunctions.Prepare(r => r.Highway == "track" ? "blke27" : "ger1", src); Junctions.PrepareFieldTees(roads, []);
            Check(OwnJunctions.Kept.Contains(1) == stays && (roads.Count == 3 && c.Points.Select(V2).SequenceEqual(was)) == stays, $"Feldweg unter {angle}°: {roads.Count} Straßen, {string.Join(" ", c.Points.Select(V2))}"); if (!stays) continue;
            var plan = OwnJunctions.PlanAt(1, [(c, true), (a, true), (b, true)]); Check(plan is { } pl && pl.Arms[2].Road == c && c.Runs[0].FieldArm && !Junctions.IsMinorWay(c.Runs[0]) && OwnJunctions.PlanAt(2, [(c, true), (a, true), (b, true)]) is null, "Plan");
        }
        OwnTees.Materials = mats; OwnJunctions.Enabled = false; OwnJunctions.Prepare(_ => "", src); OwnJunctions.Enabled = true;
    }
    // zwei Einmündungen 9 m auseinander: Beide passen, am gemeinsamen Knoten hängen sie direkt aneinander
    Junctions.Reset(); OwnJunctions.Reset(); var link = TwoWay("link", "service", 1, 2, null, (0, 0), (9, 0)); foreach (var q in link.Points) q[1] = 5;
    var left = Site(1, [n, n, n], Arm("a", 180, 60, true), link, Arm("b", 90, 60, true)); RoadEntry Off(string x, double g) { var r = Arm(x, g, 60, true); foreach (var q in r.Points) { q[0] += 9; q[1] = 5; } r.Start!.OsmNode = 2; return r; }
    var right2 = new OwnJunctions.Site { Kinds = [n, n, n], P = new Junctions.Plan { OsmNode = 2, Anchor = new(9, 5, 0), Def = Junctions.TMM, Arms = [new(link, new(-1, 0)), new(Off("c", 0), new(1, 0)), new(Off("d", 270), new(0, -1))] } };
    OwnJunctions.Wait(left); OwnJunctions.Wait(right2); Check(OwnJunctions.Place(left, src), "links: " + left.Why); Check(OwnJunctions.Place(right2, src), "rechts: " + right2.Why);
    Check(right2.P.Direct.Count == 1 && Junctions.Dropped.Contains(link) && right2.P.NodePos.Any(q => left.P.NodePos.Any(x => System.Numerics.Vector3.Distance(x, q) < 0.01f)) && right2.P.Origin != right2.P.NodeOf[0], $"direkt: {right2.P.Direct.Count}");
    Check(OwnJunctions.Name(12045338223) == "k5j7hegf" && OwnJunctions.Name(-1900004) == "n14q1w" && OwnJunctions.Name(-8000000000004).Length <= 9, OwnJunctions.Name(-8000000000004));
    Junctions.Reset(); OwnJunctions.Reset();
}

static void TurnRestrictions()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    (double, double) At(double deg, double r) => (r * Math.Cos(deg * Math.PI / 180), r * Math.Sin(deg * Math.PI / 180));
    // Hauptstraße nach Süden (z wächst), die Einbahnstraße kommt von Westen (180°) oder spitz von Nordwesten (225°); vorn hat sie ein Stück mit Gegenverkehr
    List<RoadEntry> Build(double deg, bool into, double side = 100, double north = 100)
    {
        var s = into ? TwoWay("side", "service", 4, 2, null, At(deg, side), At(deg, side - 30), (0, 0)) : TwoWay("side", "service", 2, 4, null, (0, 0), At(deg, side - 30), At(deg, side));
        s.Runs = [s.Runs[0].Span(0, 1), s.Runs[0].Span(1, 2)]; s.Runs[into ? 1 : 0].Oneway = true; foreach (var x in s.Runs) x.OsmWays = [7];
        return [TwoWay("n", "secondary", 1, 2, 2, (0, -north), (0, 0)), TwoWay("s", "secondary", 2, 3, 2, (0, 0), (0, 100)), s];
    }
    static TurnRestrictionEntry Rule(string kind, bool into, long way = 7) => new() { Osm = "r1", Kind = kind, Node = 2, From = [into ? way : 9], To = [into ? 9 : way] };
    static Junctions.Def? Def(long n) => TurnRules.Nodes.GetValueOrDefault(n);
    foreach (var (deg, into, kind, want) in new[] { (180.0, true, "only_right_turn", TurnRules.In), (180, false, "no_left_turn", TurnRules.Out), (225, true, "only_right_turn", Junctions.ATMRG), (225, true, "no_left_turn", Junctions.ATMRG),
        (135, false, "no_left_turn", Junctions.ATDIV) })
    {
        var roads = Build(deg, into); int n = TurnRules.Prepare(roads, [Rule(kind, into)], cfg.Resolve); var one = roads[2].Runs.Single(x => x.Oneway);
        Check(n == 1 && Def(2) == want && one.ExitLane && cfg.Resolve(one).RoadType == "ger2a" && !roads[2].Runs.Single(x => !x.Oneway).ExitLane, $"{deg}° {kind}: {Def(2)?.Prefab.Unit}, {cfg.Resolve(one).RoadType}");
        var plan = TurnRules.PlanAt(2, [(roads[0], false), (roads[1], true), (roads[2], !into)], roads); Check(plan?.Def == want && plan.Arms[2].Road == roads[2], $"{deg}°: Plan {plan?.Def.Prefab.Unit}");
    }
    // ohne Relation, mit einer für einen anderen Weg, nur gegen das Wenden, zu kurz, spitz ohne Linksabbiegeverbot: wie bisher
    foreach (var (roads, rule) in new[] { (Build(180, true), null), (Build(180, true), Rule("only_right_turn", true, 8)), (Build(180, true), Rule("no_u_turn", true)), (Build(180, true, 37), Rule("only_right_turn", true)),
        (Build(180, true, 100, 35), Rule("only_right_turn", true)), (Build(225, true), Rule("no_right_turn", true)) })
        Check(TurnRules.Prepare(roads, rule is null ? [] : [rule], cfg.Resolve) == 0 && !roads[2].Runs.Any(x => x.ExitLane) && TurnRules.PlanAt(2, [(roads[0], false), (roads[1], true), (roads[2], false)], roads) is null, $"{rule?.Kind}: {Def(2)?.Prefab.Unit}");
    // Teilen vor dem Prefab: ger2a nur auf den letzten 10 bis 20 m, davor liegt die Straße 2,2 m weiter links, wo die Spur ist; das andere Ende bleibt. Befahrbar: eine Straße
    foreach (var (atEnd, visible) in new[] { (true, true), (false, true), (true, false) })
    {
        var pts = Enumerable.Range(0, 16).Select(i => (4.0 * i, 0.0)).ToArray(); var pf = new EndInfo { Kind = "prefab" };
        var r = TwoWay("lane", "service", 4, 5, null, pts); r.Role = visible ? MappingConfig.VisibleRole : "connector"; r.Runs[0].Oneway = r.Runs[0].ExitLane = true;
        if (atEnd) r.End = pf; else r.Start = pf;
        List<RoadEntry> l = [r]; var before = TwoWay("b", "service", 6, 4, null, (-9, 0), (0, 0)); List<(RoadEntry, RoadEntry)> pairs = [atEnd ? (before, r) : (r, before)];
        Check(TurnRules.Split(l, pairs, []) == (visible ? 1 : 0) && l.Count == (visible ? 2 : 1), $"{l.Count} Straßen"); if (!visible) continue;
        var rest = l[1]; double cut = (atEnd ? r.Points[0] : r.Points[^1])[0], len = Interchanges.ArcLengthOf(r); var (at, far) = atEnd ? (rest.Points[^1], rest.Points[0]) : (rest.Points[0], rest.Points[^1]);
        Check(len is >= 10 and <= 20 && r.Runs.Single().ExitLane && !rest.Runs.Single().ExitLane && cfg.Resolve(rest.Runs[0]).RoadType == "ger5", $"Stück {len:0} m");
        Check(Math.Abs(at[0] - cut) < 0.01 && Math.Abs(at[2] + 2.2) < 0.01 && Math.Abs(far[2]) < 0.01, $"Ende bei {at[0]:0.0}, {at[2]:0.0}, anderes {far[2]:0.0}");
        Check(pairs[0] == (atEnd ? (before, rest) : (rest, before)) && (atEnd ? r.End : r.Start) == pf, "Anschluss am anderen Ende");
    }
    // Kurze Einbahnstraße hinter einem Weg mit Gegenverkehr: getrennt wird an ihrem Anfang. Liegt die Linie dort noch auf der Spur, rückt nicht der Weg davor, sondern sie nach rechts
    foreach (bool shifted in new[] { false, true })
    {
        var r = TwoWay("lane", "service", 4, 5, null, [.. Enumerable.Range(0, 21).Select(i => (4.0 * i, 0.0))]); r.Role = MappingConfig.VisibleRole; r.End = new EndInfo { Kind = "prefab" };
        r.Runs = [r.Runs[0].Span(0, 10), r.Runs[0].Span(10, 20)]; r.Runs[1].Oneway = r.Runs[1].ExitLane = true;
        LaneCentering.OsmLine[r] = [new(-50, shifted ? -2.2f : 0), new(150, shifted ? -2.2f : 0)];
        List<RoadEntry> l = [r]; Check(TurnRules.Split(l, [], []) == 1 && r.Points[0][0] == 40 && l[1].Points[^1][0] == 40 && l[1].Runs is [{ Oneway: false }], $"getrennt bei {r.Points[0][0]}");
        Check(Math.Abs(r.Points[0][2] - (shifted ? 0 : 2.2)) < 0.01 && Math.Abs(l[1].Points[^1][2] - (shifted ? -2.2 : 0)) < 0.01 && r.Points[^1][2] == 0 && l[1].Points[0][2] == 0, $"Enden bei {r.Points[0][2]:0.0} und {l[1].Points[^1][2]:0.0}");
        Check(TurnRules.Splits is [{ BeforeFirst: true, Dir: { X: 1, Y: 0 } }], "Richtung an der Trennstelle"); LaneCentering.OsmLine.Remove(r);
        // Hof bis x = 47 (die Straße beginnt bei 40 in Stücken zu 4 m): bis dorthin keine Randlinien, der Knoten bei 48 rückt an seinen Rand; ohne Hof bleibt alles
        foreach (bool yard in new[] { true, false })
        {
            var map = new Map(); var items = new List<Road>(); var look = cfg.Resolve(r.Runs[0]);
            for (int i = 0; i < 6; i++)
            {
                System.Numerics.Vector3 Pt(int k) => new(40 + 4 * k, 0, 0);
                items.Add(i == 0 ? Road.Add(map, Pt(0), Pt(1), look.RoadType, 0, 0) : items[^1].Append(Pt(i + 1))); MapWriter.ApplyStyle(items[^1], look);
            }
            int bare = TurnRules.BareOnYard(yard ? [[new(30, -20), new(47, -20), new(47, 20), new(30, 20)]] : [], new Dictionary<RoadEntry, Road> { [r] = items[0] }, new Dictionary<RoadEntry, Road> { [r] = items[^1] }, cfg.Resolve);
            string vars = string.Join(" ", items.Select(x => $"{x.Right.Variant}/{x.Right.RightEdge}")); int free = items.Count(x => x.Right.Variant.ToString() == TurnRules.Bare && x.Right.RightEdge.ToString() == "");
            Check(bare == (yard ? 1 : 0) && free == (yard ? 2 : 0) && Math.Abs(items[1].ForwardNode.Position.X - (yard ? 47 : 48)) < 0.3, $"Hof {yard}: {vars}, Knoten bei {items[1].ForwardNode.Position.X:0.0}");
        }
    }
    TurnRules.Nodes.Clear();
}

static void SharpLinkRelaxed()
{
    var pf = new EndInfo { Kind = "prefab" };
    RoadEntry Link(string hw, params (double X, double Z)[] pts) { var r = TwoWay("l", hw, 1, 2, 2, pts); r.Start = pf; r.End = pf; return r; }
    List<(Vector2, Vector2, int)> Nodes(RoadEntry r) => [(new((float)r.Points[0][0], (float)r.Points[0][2]), Vector2.UnitX, 0), (new((float)r.Points[^1][0], (float)r.Points[^1][2]), -Vector2.UnitX, 1)];
    static (float Left, float Right) Edges(RunEntry _) => (4, 4);
    static float Radius(RoadEntry r) => Relax.Radius(Relax.Curve([.. r.Points.Select(p => new Vector2((float)p[0], (float)p[2]))], Vector2.UnitX, Vector2.UnitX), Vector2.UnitX, Vector2.UnitX);
    var road = Link("tertiary", (0, 0), (6, 0), (10, 4), (60, 4)); float was = Radius(road);
    Check(Relax.Apply([road], Nodes(road), Edges) == 1 && Radius(road) > 24 && was < 8, $"Radius {was:0.0} → {Radius(road):0.0} m");
    Check(road.Points[0][0] == 0 && road.Points[0][2] == 0 && Math.Abs(road.Points[^1][0] - 60) < 0.01 && Math.Abs(road.Points[^1][2] - 4) < 0.01 && road.Runs[^1].To == road.Points.Count - 1 && road.Points.All(p => p[2] is > -1.5 and < 5.5), "Enden oder Verlauf");
    // Kurve mit dem Zielradius bleibt, wie sie ist
    var calm = Link("tertiary", (0, 0), (30, 1), (60, 4), (90, 4)); Check(Relax.Apply([calm], Nodes(calm), Edges) == 0 && calm.Points.Count == 4, "weite Kurve verändert");
    // Straße dicht daneben auf der Seite, zu der die Linie nachgäbe: kommt ihr nicht näher als vorher
    var tight = Link("tertiary", (0, 0), (30, 0), (33, 4), (60, 4)); var beside = TwoWay("o", "tertiary", 5, 6, 2, (0, -8.4), (26, -8.4));
    Relax.Apply([tight, beside], Nodes(tight), Edges); Check(tight.Points.Where(p => p[0] < 26).All(p => p[2] > -0.3), $"{tight.Points.Min(p => p[2]):0.0} m an die Nachbarstraße");
    // Brücke bleibt liegen
    var bridge = Link("tertiary", (0, 0), (6, 0), (10, 4), (40, 4), (60, 4)); bridge.Runs = [bridge.Runs[0].Span(0, 3), bridge.Runs[0].Span(3, 4)]; bridge.Runs[1].Bridge = true;
    Relax.Apply([bridge], Nodes(bridge), Edges); var br = bridge.Runs.Single(x => x.Bridge); Check(bridge.Points[br.From] is [40, _, 4] && bridge.Points[br.To] is [60, _, 4] && br.To == br.From + 1, "Brücke verschoben");
    // enge Stelle gleich am Prefab, an der sich kaum etwas ändern lässt, und 35 m dahinter eine abgeschrägte Ecke: Die Ecke wird trotzdem weit
    var two = Link("service", (0, 0), (3, 0), (4, -4), (4, -35), (8, -39), (70, -40)); Check(Relax.Apply([two], Nodes(two), Edges) == 1, "zweite Ecke nicht geführt");
    var corner = Relax.Curve([.. two.Points.Select(p => new Vector2((float)p[0], (float)p[2]))], Vector2.UnitX, Vector2.UnitX).Where(p => p.Y < -22).ToList(); Check(Relax.Radius(corner, null, null) > 9.5f, $"Ecke mit Radius {Relax.Radius(corner, null, null):0.0} m");
    // am anderen Ende ist kein Platz (Straße dicht daneben): Die Hälfte an diesem Prefab wird trotzdem weit, die andere bleibt
    var part = Link("tertiary", (0, 0), (6, 0), (10, 4), (90, 4), (94, 0), (100, 0)); var wall = TwoWay("o", "tertiary", 5, 6, 2, (52, -4.4), (89, -4.4)); Relax.Apply([part, wall], Nodes(part), Edges);
    var line = part.Points.Select(p => new Vector2((float)p[0], (float)p[2])).ToList(); float first = Relax.Radius(Relax.Curve([.. line.Where(p => p.X < 48)], Vector2.UnitX, null), Vector2.UnitX, null);
    Check(first > 24 && line.Where(p => p.X is > 52 and < 89).All(p => p.Y > 3.75f), $"erste Hälfte mit Radius {first:0.0} m: {string.Join(" ", line)}");
    // Fußweg und Feldweg nicht
    var foot = Link("path", (0, 0), (6, 0), (10, 4), (60, 4)); Check(Relax.Apply([foot], Nodes(foot), Edges) == 0, "Fußweg geführt");
}

static void PairFitted()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    using var src = FakePrefabs((Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)]));
    EndInfo N(long id) => new() { Kind = "node", OsmNode = id };
    // zwei Einmündungen, 26 m auseinander: Die Straße knickt an beiden Knoten in dieselbe Richtung, ihre Prefabs zeigten 5 m aneinander vorbei
    List<RoadEntry> Build() =>
    [
        TwoWay("w", "service", 1, 2, null, (-120, -80), (0, 0)), TwoWay("m", "service", 2, 3, null, (0, 0), (26, 0)), TwoWay("e", "service", 3, 4, null, (26, 0), (146, 80)),
        TwoWay("n", "service", 2, 5, null, (0, 0), (0, 90)), TwoWay("s", "service", 3, 6, null, (26, 0), (26, -90)),
    ];
    float Place(bool fit)
    {
        Junctions.UsePairFit = fit; Junctions.Reset(); Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f); var roads = Build();
        var plans = Junctions.OrderPairs(Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []), src);
        Check(plans.Count == 2 && plans.All(p => p.Def == Junctions.TMM && Junctions.Prepare(p, src, out _)), "nicht gesetzt");
        (Vector2 P, Vector2 O) End(Junctions.Plan p) { int i = Array.FindIndex(p.Arms, a => a.Road.Id == "m"), k = p.NodeOf[i]; return (new(p.NodePos[k].X, p.NodePos[k].Z), -Vector2.Normalize(new(p.Inward[k].X, p.Inward[k].Z))); }
        var (a, b) = (End(plans[0]), End(plans[1])); return 1 / Relax.Tightest(a.P, a.O, b.P, -b.O);
    }
    try
    {
        float was = Place(false), now = Place(true);
        Check(now > was * 1.15f && Junctions.PairFitted.Count == 1, $"Radius {was:0.0} → {now:0.0} m");
        // wichtigere Straße zuerst, die übrige Reihenfolge bleibt
        var roads = new List<RoadEntry>
        {
            TwoWay("a", "service", 1, 2, null, (0, 100), (0, 14)), TwoWay("m", "service", 2, 3, null, (0, 14), (0, 0)), TwoWay("b", "service", 2, 4, null, (0, 14), (90, 14)),
            TwoWay("t1", "tertiary", 5, 3, 2, (-200, 0), (0, 0)), TwoWay("t2", "tertiary", 3, 6, 2, (0, 0), (200, 0)),
        };
        using var both = FakePrefabs((Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)]), (Junctions.TMINIM.Prefab, [(new(-9.5f, 0, 0), Vector3.UnitX), (new(0, 0, -7.5f), Vector3.UnitZ), (new(0, 0, 7.5f), -Vector3.UnitZ)]));
        Junctions.Reset(); var order = Junctions.OrderPairs([.. Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).OrderBy(p => p.OsmNode)], both);
        Check(order.Select(p => p.OsmNode).SequenceEqual([3, 2]), $"Reihenfolge {string.Join(" ", order.Select(p => p.OsmNode))}");
    }
    finally { Junctions.UsePairFit = true; Junctions.Reset(); }
}

static void SameSideDriveways()
{
    // Ein- und Ausfahrt desselben Grundstücks an einem Knoten, 6 m nebeneinander nach Süden; die zweite biegt dahinter ab, endet dort oder ist kürzer als jeder Arm
    List<RoadEntry> Build(params (double X, double Z)[] second) =>
        [TwoWay("w", "tertiary", 1, 2, 2, (-200, 0), (0, 0)), TwoWay("e", "tertiary", 2, 3, 2, (0, 0), (200, 0)), TwoWay("in", "service", 2, 4, null, (0, 0), (0, 150)), TwoWay("out", "service", 2, 5, null, [(0, 0), .. second])];
    int At(List<RoadEntry> l, long node) => l.SelectMany(r => new[] { r.Start!, r.End! }).Count(e => e.Kind == "node" && e.OsmNode == node);
    var same = Build((6, 10), (6, 90)); Check(Junctions.MergeSameSide(same, _ => 2.5f, []) == 1 && same.Count == 3 && At(same, 2) == 3, $"{same.Count} Straßen");
    var fork = Build((6, 10), (6, 60), (80, 60)); Check(Junctions.MergeSameSide(fork, _ => 2.5f, []) == 1 && fork.Count == 5 && At(fork, 2) == 3, $"{fork.Count} Straßen");
    var o = fork.Single(r => r.Id == "out"); var i = fork.Single(r => r.Id == "in"); Check(o.Start!.OsmNode == i.End!.OsmNode && At(fork, i.End.OsmNode!.Value) == 3 && Math.Abs(o.Points[0][0]) < 0.01 && o.Points[0][2] is > 50 and < 66, $"zweigt bei {o.Points[0][2]:0} m ab");
    var stub = Build((5, 0.5)); stub[2] = TwoWay("in", "service", 2, 4, null, (0, 0), (0, -150)); Check(Junctions.MergeSameSide(stub, _ => 2.5f, []) == 1 && !stub.Any(r => r.Id == "out"), "Stichweg bleibt");
    // auf ganzer Länge 9 m daneben: die Einmündung bekommt die längere, die andere endet am Fahrbahnrand
    var twin = Build((9, 3), (9, 44)); Junctions.Detached.Clear(); var said = new List<string>(); int merged = Junctions.MergeSameSide(twin, _ => 2.5f, said); Check(merged == 1 && twin.Count == 4 && At(twin, 2) == 3, $"{twin.Count} Straßen, {At(twin, 2)} am Knoten: {string.Join("; ", said)}");
    var loose = twin.Single(r => r.Id == "out"); Check(loose.Start!.Kind == "trimmed" && loose.Points[0][2] > 2.4 && loose.Points[0][0] > 4.9 && Junctions.Detached.Single().R == loose, $"endet bei ({loose.Points[0][0]:0.0}, {loose.Points[0][2]:0.0})"); Junctions.Detached.Clear();
    // gegenüber: Kreuzung, nichts zu tun
    var cross = Build((0, -100)); Check(Junctions.MergeSameSide(cross, _ => 2.5f, []) == 0 && cross.Count == 4, "Kreuzung verändert");
}

static void StreetCorners()
{
    var cfg = MappingConfig.Load(ShippedMapping()); float Half(RunEntry x) => cfg.Resolve(x).Width / 2;
    List<RoadEntry> Build(double bx, double bz, string other = "tertiary") =>
        [TwoWay("a", "residential", 1, 2, null, (100, 0), (0, 0)), TwoWay("b", other, 2, 3, null, (0, 0), (bx, bz)), TwoWay("f", "footway", 2, 4, null, (0, 0), (-40, 0))];
    var l = Build(0, 80); Junctions.DetachMinorWays(l, Half, []);
    var street = l.Single(r => r.Id != "f"); Check(l.Count == 2 && Math.Abs(Interchanges.ArcLengthOf(street) - 180) < 0.1 && new[] { street.Start!.OsmNode, street.End!.OsmNode }.Order().SequenceEqual([1L, 3L]), $"{l.Count} Straßen");
    var foot = l.Single(r => r.Id == "f"); Check(foot.Start!.Kind == "trimmed" && foot.Points[0][0] < -2 && Junctions.Detached.Any(e => e.R == foot), $"Fußweg endet bei {foot.Points[0][0]:0.0}");
    // geradeaus weiter: zwei Straßen wie bisher; Schotterweg an der Ecke: keine Ecke einer Straße
    l = Build(-80, 10); Junctions.DetachMinorWays(l, Half, []); Check(l.Count == 3, "gerade Fortsetzung verbunden");
    l = Build(0, 80, "track"); Junctions.DetachMinorWays(l, Half, []); Check(l.Count == 3, "Schotterweg verbunden");
    // drei Straßen, die nur zu sehen sind, und ein Fußweg am Knoten: gelöst, das Prefab passt
    l = Build(0, 80); l.Add(TwoWay("c", "residential", 5, 2, null, (0, -80), (0, 0))); foreach (var r in l) { r.Role = "visible"; r.Runs[0].Role = "visible"; }
    Junctions.DetachMinorWays(l, Half, []); Check(l.Single(r => r.Id == "f").Start!.Kind == "trimmed" && l.Count == 4, "Fußweg am Sichtstück nicht gelöst");
    Junctions.Reset(); Check(Junctions.Find(l, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Any(p => p.OsmNode == 2), "kein Prefab geplant");
    Junctions.Detached.Clear();
}

static void ShortStubsAtJunction()
{
    static RoadEntry Seen(RoadEntry r) { r.Role = "visible"; foreach (var x in r.Runs) x.Role = "visible"; return r; }
    List<RoadEntry> Build() => [Seen(TwoWay("n", "tertiary", 1, 2, 2, (0, -100), (0, 0))), Seen(TwoWay("s", "tertiary", 2, 3, 2, (0, 0), (0, 100))), Seen(TwoWay("e", "unclassified", 2, 4, null, (0, 0), (100, 0))), Seen(TwoWay("w", "unclassified", 5, 2, null, (-8, 0), (0, 0)))];
    var l = Build(); Junctions.ExtendStubs(l, []); var w = l.Single(r => r.Id == "w");
    Check(Math.Abs(w.Points[0][0] + Junctions.StubLong) < 0.1 && w.Start!.Kind == "cut" && w.Runs[^1].To == w.Points.Count - 1 && w.Points[^1][0] == 0, $"Rest beginnt bei {w.Points[0][0]:0.0}");
    // dahinter geht eine Straße weiter; der Fußweg führt geradeaus weiter: bleibt
    foreach (var on in new[] { TwoWay("x", "residential", 5, 6, null, (-8, 0), (-8, 60)), TwoWay("x", "footway", 5, 6, null, (-8, 0), (-60, 5)) })
    { l = Build(); l.Add(on); Junctions.ExtendStubs(l, []); Check(l.Single(r => r.Id == "w").Points[0][0] == -8, "trotz Fortsetzung verlängert"); }
    // dreispurig bis zum Schnitt: Abbiegespur, zweispurig; befahrbar bleibt es dreispurig
    var south = Seen(TwoWay("s", "tertiary", 2, 3, 3, (0, 0), (0, 44))); south.End = new() { Kind = "cut", Open = true }; l = [.. Build().Where(r => r.Id != "s"), south];
    Check(MapWriter.TurnLaneRuns(l) == 1 && south.Runs[0].Lanes == 2, "Rest bleibt dreispurig");
    south.Role = "core"; south.Runs[0].Lanes = 3; Check(MapWriter.TurnLaneRuns(l) == 0, "befahrbarer Abschnitt verschmälert");
    // davor ein schmalerer Abschnitt: an einem Sichtstück auch 150 m Abbiegespur, an einer befahrbaren Straße nur 100 m
    foreach (var (role, len, want) in new[] { ("visible", 150, 1), ("visible", 250, 0), ("core", 150, 0), ("core", 90, 1) })
    {
        south = TwoWay("s", "tertiary", 2, 3, 3, (0, 0), (0, len), (0, len + 60)); south.Runs = [south.Runs[0].Span(0, 1), south.Runs[0].Span(1, 2)]; south.Runs[1].Lanes = 2; south.Role = role;
        Check(MapWriter.TurnLaneRuns([.. Build().Where(r => r.Id != "s"), south]) == want && south.Runs[0].Lanes == 3 - want, $"{role}, {len} m: {south.Runs[0].Lanes} Spuren");
    }
}

static void CornerBesidePath()
{
    static List<RoadEntry> Net(int lanes)
    {
        List<RoadEntry> l = [TwoWay("a", "tertiary", 1, 2, null, (0, -100), (0, 0), (9, 0)), TwoWay("b", "tertiary", 3, 2, null, (120, 0), (9, 0)),
                             TwoWay("p", "cycleway", 4, 2, null, (9, -60), (9, 0)), TwoWay("q", "cycleway", 2, 5, null, (9, 0), (9, 50))];
        foreach (var r in l) { r.Role = MappingConfig.VisibleRole; r.Runs[0].OsmWays = [7]; if (r.Id is "a" or "b") r.Runs[0].Lanes = lanes; }
        return l;
    }
    var l = Net(3);
    Check(Junctions.JoinNearCorners(l, _ => 6f) == 1 && l.Count == 3 && l[0].Points.Count == 3 && l[0].Runs.Count == 1 && l.Skip(1).All(r => r.Start!.Kind == "trimmed" || r.End!.Kind == "trimmed"), string.Join(", ", l.Select(r => $"{r.Id} {r.Points.Count}")));
    CornerRounding.Corners(l); Check(l[0].Points.Count > 6, "Ecke nicht gerundet");
    Check(Junctions.JoinNearCorners(Net(2), _ => 6f) == 0, "schmale Straße verbunden");
}

static void SightOnewayTee()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    List<RoadEntry> l = [TwoWay("w", "living_street", 1, 2, null, (-60, 0), (0, 0)), TwoWay("e", "living_street", 2, 3, null, (0, 0), (60, 0)), TwoWay("s", "service", 4, 2, null, (0, -60), (0, 0))];
    foreach (var r in l) { r.Role = r.Runs[0].Role = MappingConfig.VisibleRole; if (r.Id != "s") { r.Runs[0].Oneway = true; r.Runs[0].Lanes = 1; } }
    Junctions.Reset(); var p = Junctions.Find(l, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single();
    Check(p.Def != Junctions.SPLIT2 && p.Arms.Length == 3, $"Prefab {p.Def.Prefab.Unit}");
}

static void TwinDrives()
{
    static List<RoadEntry> Net(double gap)
    {
        List<RoadEntry> l = [TwoWay("n", "residential", 1, 2, null, (0, -80), (0, 0)), TwoWay("k", "residential", 2, 3, null, (0, 0), (0, gap)), TwoWay("s", "residential", 3, 4, null, (0, gap), (0, 90)),
                             TwoWay("a", "service", 2, 5, null, (0, 0), (90, 0)), TwoWay("b", "service", 3, 6, null, (0, gap), (60, gap)), TwoWay("stub", "service", 7, 4, null, (3, 90), (0, 90)),
                             TwoWay("s2", "residential", 4, 8, null, (0, 90), (0, 200))];
        foreach (var r in l) r.Role = MappingConfig.VisibleRole;
        return l;
    }
    // laufen sie nebeneinander her, wird eine daraus: der Weg am Ende der kürzeren und der Parkplatz an ihr schließen an die bleibende an
    foreach (bool on in new[] { false, true })
    {
        var one = Net(6); if (on) { one.Add(TwoWay("on", "service", 6, 9, null, (60, 6), (60, 70))); one[^1].Role = MappingConfig.VisibleRole; }
        var lot = new CarParkEntry { Points = [[20, 8], [40, 8], [40, 30], [20, 30]], Aisles = [[[30, 6], [30, 30]]] }; Junctions.CarParkAreas = [lot];
        Junctions.DetachMinorWays(one, _ => 2.5f, []);
        Check(one.All(r => r.Id is not ("b" or "k")) && one.Single(r => r.Id == "a") is { Start.Kind: "node" } a && Math.Abs(LenOf(a) - (on ? 60 : 90)) < 0.1, string.Join(", ", one.Select(r => $"{r.Id} {LenOf(r):0} m")));
        Check(!on || one.Single(r => r.Id == "on") is { Start: { Kind: "node", OsmNode: long id } } w && Math.Abs(w.Points[0][2]) < 0.1 && one.Count(r => r.Start?.OsmNode == id || r.End?.OsmNode == id) == 3, "Weg dahinter hängt nicht an der bleibenden Zufahrt");
        Check(Math.Abs(lot.Points[0][1] - 2) < 0.1 && lot.Points[2][1] == 30 && Math.Abs(lot.Aisles[0][0][1]) < 0.1, $"Parkplatz beginnt bei {lot.Points[0][1]:0.0}");
    }
    Junctions.CarParkAreas = [];
    // sonst hört die kürzere auf
    Junctions.UseOneDrive = false;
    var l = Net(6); Junctions.DetachMinorWays(l, _ => 2.5f, []);
    Check(l.All(r => r.Id is not ("k" or "stub")) && l.Single(r => r.Id == "b").Start!.Kind == "trimmed" && l.Single(r => r.Id == "a").Start!.Kind == "node", string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0} m {r.Start?.Kind}")));
    // die gekürzte reicht bis an den Fahrbahnrand und endet knapp darunter
    var end = l.Single(r => r.Id == "b").Points[0]; Check(end[0] is > 2 and < 6 && end[1] < l.Single(r => r.Id == "b").Points[^1][1] - 0.02, $"Ende bei {end[0]:0.0} m, Höhe {end[1]:0.00}");
    Junctions.UseOneDrive = true;
    l = Net(30); Junctions.DetachMinorWays(l, _ => 2.5f, []);
    Check(l.Any(r => r.Id == "k") && l.Single(r => r.Id == "b").Start!.Kind == "node", "Zufahrten mit genug Abstand gelöst");
    Junctions.Detached.Clear();
}

static void DrivesSpread()
{
    // Straße nach Süden, Zufahrten nach Osten; yard: Hofecke hinter der zweiten Einmündung (nach Osten, nach Süden)
    static List<RoadEntry> Net(double gap, double south = 90, (double X, double Z)? yard = null)
    {
        List<RoadEntry> l = [TwoWay("n", "tertiary", 1, 2, null, (0, -80), (0, 0)), TwoWay("k", "tertiary", 2, 3, null, (0, 0), (0, gap)), TwoWay("s", "tertiary", 3, 4, null, (0, gap), (0, gap + south)), TwoWay("a", "service", 2, 5, null, (0, 0), (90, 0))];
        if (yard is not var (x, d)) l.Add(TwoWay("b", "service", 3, 6, null, (0, gap), (60, gap)));
        else l.AddRange([TwoWay("b", "service", 3, 6, null, (0, gap), (x, gap + d)), TwoWay("on", "service", 6, 7, null, (x, gap + d), (x + 60, gap + d + 25)), TwoWay("west", "service", 6, 8, null, (x, gap + d), (x + 10, gap + d + 60))]);
        foreach (var r in l) r.Role = r.Runs[0].Role = MappingConfig.VisibleRole;
        return l;
    }
    static double At(List<RoadEntry> l, string id) => l.Single(r => r.Id == id).Points[0][2];
    var said = new List<string>(); var l = Net(8.5); Junctions.DetachMinorWays(l, _ => 2.5f, said);
    Check(l.Count == 5 && l.All(r => r.Start!.Kind == "node") && Math.Abs(At(l, "b") - At(l, "a") - 15.2) < 0.05 && Math.Abs(At(l, "a") + 3.35) < 0.05 && said.Any(t => t.Contains("2/3")), $"a bei {At(l, "a"):0.0}, b bei {At(l, "b"):0.0}");
    foreach (var (id, z) in new[] { ("a", 0), ("b", 8.5) })
        Check(l.Single(r => r.Id == id).Points is var p && p.Count == 3 && p.Skip(1).All(q => Math.Abs(q[2] - z) < 0.01) && Math.Abs(p[1][0] - 25) < 0.01 && l.Single(r => r.Id == id).Runs[^1].To == 2, $"{id} kommt nicht auf ihre Linie zurück");
    Check(Math.Abs(LenOf(l.Single(r => r.Id == "k")) - 15.2) < 0.05 && Math.Abs(l.Single(r => r.Id == "n").Points[^1][2] - At(l, "a")) < 0.01, "Straße nicht geteilt, wo die Zufahrten abgehen");
    // an einer Straße, auf der man fährt, ebenso; an einer Einbahnstraße nicht
    foreach (bool oneway in new[] { false, true })
    {
        l = Net(8.5); foreach (var r in l.Where(r => r.Id is "n" or "k" or "s")) { r.Role = r.Runs[0].Role = "connector"; r.Runs[0].Oneway = oneway; }
        Junctions.DetachMinorWays(l, _ => 2.5f, []); Check(Math.Abs(At(l, "b") - At(l, "a") - (oneway ? 8.5 : 15.2)) < 0.05, $"befahrene Straße: {At(l, "b") - At(l, "a"):0.0} m");
    }
    // nach Süden nur 16 m bis zur nächsten Kreuzung: Dann müsste die andere 6,7 m weit rücken – eine hört am Rand auf
    l = Net(8.5, 16); l.AddRange([TwoWay("x", "tertiary", 4, 9, null, (0, 24.5), (0, 90)), TwoWay("y", "tertiary", 4, 10, null, (0, 24.5), (-60, 24.5))]); Junctions.DetachMinorWays(l, _ => 2.5f, []);
    Check(l.Single(r => r.Id == "b").Start!.Kind == "trimmed" && l.Single(r => r.Id == "a").Points[0][2] == 0, "ohne Platz gerückt");
    // Hof gleich hinter der zweiten: Sie rückt weniger. Läge die Kreuzung im Hof weit neben ihrer Stelle, läuft die Zufahrt durch, und der dritte Weg endet daneben
    l = Net(8.5, 90, (14, 7)); Junctions.DetachMinorWays(l, _ => 2.5f, []); var b = l.Single(r => r.Id == "b"); var west = l.Single(r => r.Id == "west");
    Check(Math.Abs(At(l, "a") + 4.69) < 0.05 && l.All(r => r.Id != "on") && b.End!.OsmNode == 7 && LenOf(b) > 75 && west.Start!.Kind == "trimmed", $"a bei {At(l, "a"):0.0}, {string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0} m"))}");
    l = Net(8.5, 90, (17, 1)); Junctions.DetachMinorWays(l, _ => 2.5f, []); Check(l.Any(r => r.Id == "on") && l.Single(r => r.Id == "west").Start!.Kind == "node", "Kreuzung im Hof aufgelöst, obwohl sie passt");
    Junctions.Detached.Clear();
}

static void ArmBackOnItsLine()
{
    // Prefab-Arm zeigt nach Osten, die Straße geht 20° schräg ab und hat auf 100 m keinen Punkt
    static (double Off, RoadEntry R) Arm(string hw, string role, bool rev, bool keep, double len = 100)
    {
        double c = Math.Cos(Math.PI / 9), s = Math.Sin(Math.PI / 9); List<(double, double)> p = [(8 * c, 8 * s), (len * c, len * s), ((len + 60) * c, (len + 60) * s)];
        if (rev) p.Reverse();
        var r = TwoWay("r", hw, 1, 2, null, [.. p]); r.Role = r.Runs[0].Role = role; var at = new Vector3(8, 0, 0);
        if (keep) Junctions.KeepLine(r, !rev, at, Vector3.UnitX, 8, 0);
        if (rev) Interchanges.SetTail(r, at, -Vector3.UnitX, 8, 0, fromNode: true); else Interchanges.SetHead(r, at, Vector3.UnitX, 8, 0, fromNode: true);
        Check(r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1 && r.Points[rev ? ^1 : 0] is [8, _, 0], "Lauf oder Ende verschoben");
        return (r.Points.Where(q => q[0] > 30).Max(q => Math.Abs(q[2] * c - q[0] * s)), r);
    }
    foreach (bool rev in new[] { false, true })
    {
        double was = Arm("service", "visible", rev, false).Off, now = Arm("service", "visible", rev, true).Off;
        Check(was > 4 && now < 0.3, $"{was:0.0} → {now:0.0} m neben der Linie");
    }
    // breitere Straße: behält ihren weiten Bogen
    Check(Arm("tertiary", "visible", false, true).Off == Arm("tertiary", "visible", false, false).Off, "breite Straße in ein S gelegt");
    // Punkte dicht genug: nichts zu tun
    Junctions.KeptOnLine.Clear(); Arm("service", "visible", false, true, 24); Check(Junctions.KeptOnLine.Count == 0, "kurzes Stück geteilt"); Junctions.KeptOnLine.Clear();
}

static void LanesApart()
{
    static (float, float) Edges(RunEntry _) => (2.25f, 2.25f);
    static RoadEntry Lane(string id, double z, double x0, double x1, string role = "visible", double y = 0)
    {
        var r = MakeRoad(id, [.. Enumerable.Range(0, 1 + (int)((x1 - x0) / 5)).Select(i => new[] { x0 + 5 * i, y, z })], MakeRun(0, (int)((x1 - x0) / 5), "service", role)); r.Role = role; return r;
    }
    static double Mid(RoadEntry r) => r.Points.MinBy(p => Math.Abs(p[0] - 60))![2];
    var a = Lane("a", 0, -40, 160); var b = Lane("b", 4.2, 0, 120); var got = LaneGaps.Apply([a, b], Edges);
    Check(got.Select(g => g.Id).SequenceEqual(["b", "a"]) && Math.Abs(Mid(b) - 5.3) < 0.01 && b.Points[0][2] == 4.2 && b.Points[^1][2] == 4.2, $"{string.Join(", ", got)}: {Mid(b):0.00}");
    // an den Enden der kürzeren, die liegen bleiben, rückt die längere das Übrige ab
    Check(Mid(a) == 0 && a.Points.Where(p => p[0] is > 0 and < 20 or > 100 and < 120).Min(p => p[2]) is < -0.4 and > -1.1 && a.Points[0][2] == 0 && a.Points[^1][2] == 0, $"die längere: {a.Points.Min(p => p[2]):0.0}");
    // befahrene Straße, andere Höhe, aufeinander, weit genug: bleibt
    b = Lane("b", 4.2, 0, 120, "connector"); a = Lane("a", 0, -40, 160, "connector"); Check(LaneGaps.Apply([a, b], Edges).Count == 0, "befahrene Straße gerückt");
    foreach (var (z, y) in new[] { (4.2, 3.0), (0.5, 0.0), (6.0, 0.0) }) Check(LaneGaps.Apply([Lane("a", 0, -40, 160), Lane("b", z, 0, 120, "visible", y)], Edges).Count == 0, $"bei {z} m gerückt");
    // auf beiden Seiten eng: bleibt
    Check(LaneGaps.Apply([Lane("a", 0, -40, 160, "connector"), Lane("b", 4.2, 0, 120), Lane("c", 8.4, -40, 160, "connector")], Edges).Count == 0, "zwischen zwei Straßen gerückt");
}

static void LaybyWidened()
{
    // Straße nach Osten, der Weg läuft 7 m daneben von (0, 0) nach (75, 0)
    static List<RoadEntry> Net(double off, double len) =>
        [TwoWay("w", "primary", 1, 2, null, (-80, 0), (0, 0)), TwoWay("m", "primary", 2, 3, null, (0, 0), (len, 0)), TwoWay("e", "primary", 3, 4, null, (len, 0), (len + 80, 0)),
         TwoWay("lay", "service", 2, 3, null, (0, 0), (10, off), (len - 10, off), (len, 0))];
    var houses = Driveways.Houses;
    try
    {
        Driveways.Houses = []; var l = Net(7, 75); var w = new List<string>();
        Check(Junctions.WidenLaybys(l, w) == 1, "nicht hinausgerückt");
        var p = l[3].Points; Check(Math.Abs(p.Max(q => q[2]) - 18) < 0.01 && Math.Abs(p[1][0]) < 0.01 && Math.Abs(p[^2][0] - 75) < 0.01 && l[3].Runs[^1].To == p.Count - 1, $"Weg über {string.Join(" ", p.Select(q => $"({q[0]:0}, {q[2]:0})"))}");
        Check(p.Zip(p.Skip(1)).All(q => Math.Abs(q.First[0] - q.Second[0]) < 9), "langes Stück ohne Zwischenpunkte");
        Check(Junctions.WidenLaybys(l = Net(14, 75), w) == 0, "weit genug entfernter Weg verlegt");
        Check(Junctions.WidenLaybys(l = Net(7, 45), w) == 0, "zu kurzer Weg verlegt");
        // Haus bei 18 m: der Weg bleibt davor
        Driveways.Houses = [new BuildingEntry { Osm = "w1", Center = [37, 24], Length = 20, Width = 9 }];
        Check(Junctions.WidenLaybys(l = Net(7, 75), w) == 1 && l[3].Points.Max(q => q[2]) < 17, "Weg führt durchs Haus");
    }
    finally { Driveways.Houses = houses; Junctions.WidenLaybys([], []); }
}

static void TurningLoop()
{
    // Straße nach Süden, von (0, 0) schwingt eine Schleife nach Osten und kommt bei (0, 25) zurück
    var roads = new List<RoadEntry>
    {
        TwoWay("n", "service", 1, 2, null, (0, -80), (0, 0)), TwoWay("m", "service", 2, 3, null, (0, 0), (0, 25)), TwoWay("s", "service", 3, 4, null, (0, 25), (0, 120)),
        TwoWay("loop", "service", 2, 3, null, (0, 0), (9, 9), (13, 17), (13, 23), (9, 28), (4, 28), (0, 25)),
    };
    var cfg = MappingConfig.Load(ShippedMapping()); Junctions.Reset(); Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
    using var src = FakePrefabs((Junctions.TMM.Prefab, [(new(-8.94f, 0, 0), Vector3.UnitX), (new(0, 0, -8), Vector3.UnitZ), (new(0, 0, 8), -Vector3.UnitZ)]));
    var plans = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []); string? why = null;
    foreach (long node in new[] { 2L, 3L })
    {
        var p = plans.Single(q => q.OsmNode == node); Check(p.Def == Junctions.TMM && p.Arms[2].Road.Id == "loop" && Junctions.Prepare(p, src, out why), $"Knoten {node}: {why}");
        var side = p.NodePos[p.NodeOf[2]]; Check(p.Looped && side.X > 7.5f && MathF.Abs(side.Z - (node == 2 ? 0 : 25)) < 3, $"Knoten {node}: Seitenarm bei {side}");
    }
    // rund laufende Schleife, deren Enden 39 m auseinanderliegen (Bayreuth): dreht je Stück nur wenig, zählt aber ebenso nach ihrem Anfang
    roads = [TwoWay("n", "unclassified", 3, 4, null, (3, -38.8), (4, -100)), TwoWay("m", "unclassified", 2, 3, null, (0, 0), (3, -38.8)), TwoWay("s", "unclassified", 1, 2, null, (-10, 109), (0, 0)),
             TwoWay("loop", "service", 2, 3, null, (0, 0), (12.5, 0), (18.4, -3), (22.3, -13.7), (22, -27.3), (19.3, -33.8), (12.7, -38.3), (3, -38.8))];
    Junctions.Reset(); var arm = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 2).Arms.Single(a => a.Road.Id == "loop");
    Check(arm.Loop is { } first && first.X > 0.95f, $"Schleife geht nach {arm.Loop} ab");
    Junctions.Reset();
}

static void DetachedWayReachesPrefab()
{
    // gerades Prefab längs z, 0,8 m höher als der Weg
    var plan = new Junctions.Plan { OsmNode = 1, Anchor = Vector3.Zero, Def = Junctions.TMM, Arms = [], NodePos = [new(0, 0.8f, -30), new(0, 0.8f, 30)] };
    RoadEntry Way(params (double X, double Z)[] pts) { var r = TwoWay("w", "service", 1, 2, null, pts); r.End = new() { Kind = "trimmed", OsmNode = 1 }; Junctions.Detached.Clear(); Junctions.Detached.Add((r, false)); return r; }
    var across = Way((60, 0), (30, 0), (8, 0)); Junctions.ReachPrefabs([plan], _ => 2.25f);
    Check(across.Points[^1][0] is > 3.7 and < 4.6 && Math.Abs(across.Points[^1][1] - 0.8) < 0.01 && across.Points[0][1] == 0, $"quer: endet bei {across.Points[^1][0]:0.0}, Höhe {across.Points[^1][1]:0.0}");
    var slant = Way((60, -45), (30, -20), (9, -2.5)); Junctions.ReachPrefabs([plan], _ => 2.25f); var (e, f) = (slant.Points[^1], slant.Points[^2]);
    Check(e[0] is > 3.7 and < 4.6 && Math.Abs(e[2] - f[2]) < 0.01 && f[0] > e[0] + 2 && slant.Runs[^1].To == slant.Points.Count - 1, $"schräg: ({f[0]:0.0}, {f[2]:0.0}) → ({e[0]:0.0}, {e[2]:0.0})");
    // läuft am Rand entlang: bleibt
    var beside = Way((9, -90), (8, 0)); Junctions.ReachPrefabs([plan], _ => 2.25f); Check(beside.Points[^1][0] == 8, "Weg am Rand entlang verlängert");
    Junctions.Detached.Clear();
}

static void DrivewayStopsAtMovedRoad()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var road = TwoWay("main", "secondary", 1, 2, 2, (14, -200), (14, 200)); road.Role = "core";
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [cfg.Resolve(road.Runs[0])] }; float half = styles[road][0].Width / 2;
    List<RoadEntry> Built(params DrivewayEntry[] d) => Driveways.Plan(new IntermediateFile { Driveways = [.. d] }, [road], styles, [], (_, _) => 0f);
    // in OSM endet sie bei x = 0 an der Straße, die in der Karte bei x = 14 liegt
    var one = Built(new DrivewayEntry { OsmWay = 1, Points = [[80, 0], [0, 0]] });
    Check(one.Count == 1 && one[0].Points.Min(p => p[0]) > 14, $"{one.Count} Stücke, bis x {one.Min(r => r.Points.Min(p => p[0])):0.0}");
    // zwei Zufahrten gegenüber: beide Seiten
    var two = Built(new DrivewayEntry { OsmWay = 1, Points = [[80, 0], [14, 0]] }, new DrivewayEntry { OsmWay = 2, Points = [[14, 0], [-10, 0]] });
    Check(two.Count == 2, $"{two.Count} Stücke gegenüber");
}

static void LinkBetweenRampsStays()
{
    var cut = new EndInfo { Kind = "cut", Open = true };
    // Ausfahrt schwenkt nach Westen auf die Autobahn zu, Auffahrt kommt von Süden; dazwischen in der Verlängerung eine gesperrte Verbindung
    var exit = OneWay("exit", "motorway_link", 1, 2, 1, (60, -14), (25, -10), (8, -4), (0, 6), (-4, 20), (-6, 80)); var entry = OneWay("entry", "motorway_link", 3, 4, 1, (6, -140), (4, -80), (12, -62), (30, -50), (80, -44));
    var link = OneWay("link", "service", 5, 6, 1, (4, -80), (2, -40), (0, 6)); link.Start = link.End = cut; var was = link.Points.Select(p => (p[0], p[2])).ToList();
    MinorPush.Apply([exit, entry, link], x => x.Highway == "motorway_link" ? (4f, 0f) : (3f, 0f), [], []);
    Check(link.Points.Select(p => (p[0], p[2])).SequenceEqual(was), string.Join(" ", link.Points.Select(p => $"({p[0]:0.0}, {p[2]:0.0})")));
}

static void DirtThroughBesideRoad()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var roads = new List<RoadEntry> { TwoWay("s", "unclassified", 1, 2, null, (0, 120), (0, 0)), TwoWay("g", "track", 2, 3, null, (0, 0), (-8, -120)), TwoWay("r", "unclassified", 2, 4, null, (0, 0), (13, -14), (15, -60), (15, -200)) };
    foreach (var r in roads.Where(r => r.Id != "g")) r.Runs[0].Narrow = true;
    Junctions.Reset(); Junctions.PrepareFieldTees(roads, []); Junctions.PrepareGravelForks(roads); Junctions.DirtThroughTees(roads);
    Check(Junctions.DirtThrough.Contains(2), "Prüfaufbau: Schotterweg geradeaus nicht erkannt");
    var p = Junctions.Find(roads, (r, st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType, []).Single(q => q.OsmNode == 2);
    Check(p.Arms[2].Road.Id == "r", $"Seitenarm {p.Arms[2].Road.Id}");
    Junctions.Reset(); Junctions.PrepareFieldTees([], []); Junctions.PrepareGravelForks([]); Junctions.DirtThroughTees([]);
}

static void TurnLanesThroughOnly()
{
    var cfg = MappingConfig.Load(ShippedMapping()); string Type(RoadEntry r, bool st) => cfg.Resolve(st ? r.Runs[0] : r.Runs[^1]).RoadType;
    RoadEntry Three(string id, long a, long b, (double, double) p, (double, double) q, int forward) { var r = TwoWay(id, "secondary", a, b, 3, p, q); r.Runs[0].LanesForward = forward; r.Runs[0].LanesBackward = 3 - forward; return r; }
    // beide Arme zwei Spuren zum Knoten hin
    var l = new List<RoadEntry> { Three("n", 1, 2, (0, -100), (0, 0), 2), Three("s", 2, 3, (0, 0), (0, 100), 1), TwoWay("w", "tertiary", 4, 2, 2, (-100, 0), (0, 0)), TwoWay("e", "tertiary", 2, 5, 2, (0, 0), (100, 0)) };
    Junctions.Reset(); var p = Junctions.Find(l, Type, []).Single(q => q.OsmNode == 2);
    Check(p.Def == Junctions.XTURN2 && p.Arms.Take(2).Select(a => a.Road.Id).Order().SequenceEqual(["n", "s"]), p.Def.Prefab.Unit);
    // spitz einlaufender Rechtsabbieger an einer Einmündung
    l = [TwoWay("w", "tertiary", 1, 2, 2, (-100, 0), (0, 0)), TwoWay("e", "tertiary", 2, 3, 2, (0, 0), (100, 0)), TwoWay("t", "service", 2, 4, null, (0, 0), (20, 100)), OneWay("slip", "secondary_link", 5, 2, 1, (-50, 40), (0, 0))];
    foreach (var r in l) r.Role = "visible"; Junctions.Detached.Clear();
    Check(Junctions.FreeSlips(l, x => cfg.Resolve(x).Width / 2, []) == 1 && l[3].End!.Kind == "trimmed" && l[3].Points[^1][2] > 3, "Rechtsabbieger nicht gelöst");
    Junctions.Reset(); Check(Junctions.Find(l, Type, []).Any(q => q.OsmNode == 2 && q.Arms.Length == 3), "keine Einmündung"); Junctions.Detached.Clear(); Junctions.Reset();
}

static void ShortFlatLinkStraightened()
{
    var cfg = MappingConfig.Load(ShippedMapping()); Junctions.Reset(); Driveways.Join(new IntermediateFile(), [], cfg.Resolve, (_, _) => 0f);
    var l = new List<RoadEntry> { TwoWay("e", "residential", 1, 2, null, (120, -50), (0, 0)), TwoWay("w", "residential", 2, 3, null, (0, 0), (-120, 0)), TwoWay("k", "service", 2, 4, null, (0, 0), (-40, 21)), TwoWay("a", "service", 4, 5, null, (-40, 21), (-120, 45)), TwoWay("b", "service", 4, 6, null, (-40, 21), (-30, 100)) };
    foreach (var r in l) { r.Role = "visible"; r.Runs[0].Narrow = true; }
    Junctions.PrepareGravelForks(l); var k = l.Single(r => r.Id == "k"); var tee = k.Start!.OsmNode == 4 ? k.End! : k.Start!; var at = k.Start!.OsmNode == 4 ? k.Points[^1] : k.Points[0];
    Check(tee.OsmNode is not (2 or 4) && Math.Abs(at[0] + 40) < 1.5 && Math.Abs(at[2]) < 0.1 && l.Count(r => r.Start!.OsmNode == tee.OsmNode || r.End!.OsmNode == tee.OsmNode) == 3 && !l.Any(r => r.Start!.OsmNode == 2 || r.End!.OsmNode == 2), $"beginnt bei ({at[0]:0.0}, {at[2]:0.0})");
    Junctions.Reset(); Junctions.PrepareGravelForks([]);
}

static void PathCornerOnCarPark()
{
    // Weg am Haus entlang nach Norden, dann 11 m nach Osten zur Fahrgasse; am Haus vorbeigelegt, kürzt er die Ecke ab
    List<CarParkEntry> park = [new() { Points = [[-20, -60], [30, -60], [30, 20], [-20, 20], [-20, -60]] }];
    foreach (bool turned in new[] { false, true })
    {
        var way = TwoWay("w", "footway", 1, 2, null, (0, 0), (-1, -15), (-2, -30), (9, -31)); if (turned) Connector.Reverse(way);
        var corners = CarParks.PathCorners([way], park); Check(corners.Count == 1 && corners[0].AtStart == turned && corners[0].Corner.X == -2, $"{corners.Count} Ecken");
        way.Points = [[0, 0, 0], [0, 0, -10], [0, 0, -18], [0, 0, -23], [0, 0, -26], [1, 0, -28.5], [4, 0, -30], [9, 0, -31]]; if (turned) way.Points.Reverse(); way.Runs[0].To = 7;
        Check(CarParks.RestoreCorners(corners) == 1 && way.Runs[0].To == way.Points.Count - 1, "Ecke nicht hergestellt");
        var l = turned ? Enumerable.Reverse(way.Points).ToList() : way.Points;
        Check(l[0] is [0, _, 0] && l[^1] is [9, _, -31] && Math.Abs(l[^2][2] + 31) < 0.05 && l[^2][0] < 1.1 && Math.Abs(l[^3][0]) < 0.05 && l[^3][2] < -29.8, string.Join(" ", l.Select(p => $"({p[0]:0.0}, {p[2]:0.0})")));
    }
    // außerhalb des Parkplatzes bleibt er, wie er ist
    Check(CarParks.PathCorners([TwoWay("w", "footway", 1, 2, null, (100, 0), (98, -30), (109, -31))], park).Count == 0, "Weg abseits erfasst");
}

static void ModFilesWritten()
{
    var dir = Directory.CreateTempSubdirectory("osm2ets-mod").FullName;
    try
    {
        Check(ModFiles.Write(dir, "karte", "v1 \"x\"").Count == 3, "nicht drei Dateien");
        var m = File.ReadAllBytes(Path.Combine(dir, "manifest.sii")); var t = Encoding.UTF8.GetString(m);
        Check(m[0] == (byte)'S' && t.StartsWith("SiiNunit\n{") && t.Contains("package_version: \"v1 x\"") && t.Contains("category[]: \"map\"") && t.Count(c => c == '{') == 2 && t.Count(c => c == '}') == 2, t);
        Check(File.ReadAllText(Path.Combine(dir, "mod_description.txt")).Contains("OpenStreetMap contributors"), "Quelle fehlt");
        File.WriteAllText(Path.Combine(dir, "manifest.sii"), "eigenes"); File.Delete(Path.Combine(dir, "LIESMICH.txt"));
        Check(ModFiles.Write(dir, "karte", "v2") is ["LIESMICH.txt"] && File.ReadAllText(Path.Combine(dir, "manifest.sii")) == "eigenes", "eigenes Manifest überschrieben");
    }
    finally { Directory.Delete(dir, true); }
}

static void LaneSplitFromNeighbours()
{
    static RoadEntry At(string id, double z0, double z1, long a, long b, int? lanes, int? f = null, int? back = null, bool oneway = false)
    {
        var x = MakeRun(0, 1, "secondary", "visible"); (x.Lanes, x.LanesForward, x.LanesBackward, x.Oneway) = (lanes, f, back, oneway);
        var r = MakeRoad(id, [[0, 0, z0], [0, 0, z1]], x); r.Start = new() { Kind = "node", OsmNode = a }; r.End = new() { Kind = "node", OsmNode = b }; return r;
    }
    static (int?, int?) L(RoadEntry r) => (r.Runs[0].LanesForward, r.Runs[0].LanesBackward);
    // Nachbar 3+1 in gleicher Linienrichtung, über ein Zwischenstück weitergereicht; das zweite Stück läuft gegen die Linie
    var a = At("a", 0, 100, 1, 2, 4, 3, 1); var b = At("b", 100, 200, 2, 3, 3); var c = At("c", 300, 200, 4, 3, 3);
    Check(LaneSplit.Fill([c, b, a]) == 2 && L(b) == (2, 1) && L(c) == (1, 2) && L(a) == (3, 1), $"Nachbar: {L(b)} {L(c)}");
    // zwei Richtungsfahrbahnen: zwei Spuren kommen am Anfang herein, eine geht hinaus
    var d = At("d", 0, 100, 1, 2, 3); var into = At("i", -100, 0, 9, 1, 2, oneway: true); var away = At("o", 0, -100, 1, 8, 1, oneway: true);
    Check(LaneSplit.Fill([d, into, away]) == 1 && L(d) == (2, 1), $"Fahrbahnen: {L(d)}");
    // kein Hinweis: bleibt offen und zählt als Landstraße
    var e = At("e", 0, 100, 1, 2, 3); var g = At("g", 100, 200, 2, 3, 2);
    Check(LaneSplit.Fill([e, g]) == 0 && L(e) == (null, null) && Junctions.Class21(e.Runs[0]) == 1, "ohne Hinweis");
}

static void WallsFromOsm()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var mw = MakeRoad("mw", [[0, 0, 0], [0, 0, 100], [0, 0, 200]], MakeRun(0, 2, "motorway", oneway: true));
    var lane = MakeRoad("x", [[60, 0, 50], [0.5, 0, 50]], MakeRun(0, 1, "residential", "visible"));
    var yard = MakeRoad("y", [[300, 0, 0], [300, 0, 200]], MakeRun(0, 1, "residential", "visible"));
    List<RoadEntry> roads = [mw, lane, yard];
    var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(i => cfg.Resolve(r.Runs.First(x => x.From <= i && i < x.To))).ToArray());
    (Walls.Result R, List<Curve> C) Put(string? kind, int layer, params double[][] p)
    {
        var map = new Map(); map.AddSector(0, 0);
        var r = Walls.Apply(map, [new WallEntry { Osm = "w7", Wall = kind, Layer = layer, Points = [.. p] }], cfg.Walls!, roads, styles, [], [], new Ground(map));
        Check(map.MapItems.Values.OfType<Curve>().Count() == r.Items.Count, "Stücke in der Karte"); return (r, r.Items);
    }
    // lange Mauer ohne Angabe neben der Autobahn = Lärmschutzwand, offen an der kreuzenden Straße
    var n = Put(null, 0, [20, 0], [20, 200]);
    Check(n.R.Noise == 1 && n.C.All(c => c.Subcurves[0].Model.ToString() == cfg.Walls!["noise_barrier"].Model) && n.R.Open is > 8 and < 16, $"Lärm {n.R.Noise}, offen {n.R.Open}");
    Check(n.C.All(c => (c.Node.Position.Z < 46 && c.ForwardNode.Position.Z < 46) || (c.Node.Position.Z > 54 && c.ForwardNode.Position.Z > 54)), "Mauer quer über die Straße");
    Check(n.C.Count(c => c.Subcurves[0].FirstPart.ToString() == "start1") == 2 && n.C.Count(c => c.Subcurves[0].LastPart.ToString() == "end1") == 2, "Anfang und Ende je Abschnitt");
    // zu nah an der Straße: rückt an den Rand; ohne Autobahn daneben eine gewöhnliche Mauer
    var half = styles[yard][0].Width / 2;
    var m = Put(null, 0, [303, 100], [303, 160]);
    Check(m.R is { Plain: 1, Noise: 0 } && m.C[0].Subcurves[0].Model.ToString() == cfg.Walls!["stone"].Model && m.C.All(c => c.Subcurves[0].Look.ToString() == "light") && m.C.All(c => c.Node.Position.X >= 300 + half + cfg.Walls!["stone"].Clearance - 0.05f && c.Node.Position.X < 309), $"Abstand {m.C[0].Node.Position.X}");
    Check(Put("noise_barrier", 1, [20, 100], [20, 160]).R is { Bridge: 1, Items.Count: 0 } && Put(null, 0, [900, 0], [900, 60]).R is { Far: 1, Items.Count: 0 }, "Brücke oder weit weg");
}

static void SubdivideBesideLongPiece()
{
    var r = MakeRoad("r", [[0, 0, 0], [58, 0, 0], [523, 0, 65]], MakeRun(0, 1, "railway", "rail"), MakeRun(1, 2, "railway", "rail"));
    MapWriter.Subdivide(r, 40f);
    var gaps = r.Points.Zip(r.Points.Skip(1), (a, b) => Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[2] - a[2], 2))).ToList();
    Check(r.Points.Count == 15 && r.Runs[0].To == 2 && r.Runs[1].To == 14, $"{r.Points.Count} Punkte, Läufe bis {r.Runs[0].To} und {r.Runs[1].To}");
    Check(Math.Abs(r.Points[1][0] - 29) < 1 && Math.Abs(r.Points[1][2]) < 0.6 && gaps.Min() > 20, $"Mitte bei ({r.Points[1][0]:0.0}, {r.Points[1][2]:0.0}), kürzestes Stück {gaps.Min():0.0} m");
}

static void CrossingGuardsFromOsm()
{
    var spec = MappingConfig.Load(ShippedMapping()).LevelCrossings!; Check(spec is not null, "level_crossings in mapping.jsonc");
    LevelCrossingEntry E(string? barrier, bool saltire = false, double x = 101) => new() { Osm = "n1", Position = [x, 50], Barrier = barrier, Saltire = saltire };
    var c = new Vector2(100, 50);
    Check(CrossingGuards.BarrierAt([E(null), E("half", false, 104)], c) == "half" && CrossingGuards.BarrierAt([E("no")], c) == "no" && CrossingGuards.BarrierAt([E("half", false, 130)], c) is null, "Schranke aus OSM");
    // schmales Prefab: Flag, Gruppe small_r wie vom Editor geschrieben (höchstes Bit), eigene Auswahl
    Prefab Armed(string unit, string? barrier) { var pf = Prefab.Add(new Map(), new Vector3(100, 0, 50), unit, ThreeArmPpd()); CrossingGuards.Arm(pf, barrier); return pf; }
    CrossingGuards.Reset(); var narrow = Armed("un_14083", "half");
    Check(ItemFlags.Get(narrow, ItemFlags.PrefabSemaphores) && narrow.CustomSemaphores && narrow.SemaphoreProfile.Value == (new TruckLib.Token("small_r").Value | 0x8000000000000000), "Schranken am schmalen Übergang");
    Check(CrossingGuards.GroupToken("big_r_st_d").Value == 0x8008CD327AA80C5A, "Gruppenname anders als in der SCS-Karte");
    var dir = Directory.CreateTempSubdirectory().FullName; Directory.CreateDirectory(Path.Combine(dir, "world")); File.WriteAllText(Path.Combine(dir, "world", "model.osm2ets_crossing.sii"), "alt");
    Check(CrossingGuards.Write(dir, spec) && !File.Exists(Path.Combine(dir, "world", "model.osm2ets_crossing.sii")), "alte Definition bleibt liegen"); var def = File.ReadAllText(Path.Combine(dir, "world", CrossingGuards.DefFile));
    Check(def.StartsWith("SiiNunit\n{\n") && def.Count(q => q == '{') == def.Count(q => q == '}') && def.Contains("tr_semaphore_model : tr_sem_mdl.lc_s_right.germany") && def.Contains("state_anim[1]: \"/prefab/level_crossing/de_right_dwn.pma\""), def);
    // breites Prefab: nur das Flag; barrier=no: nichts
    CrossingGuards.Reset(); var wide = Armed("at_2i04h", null);
    Check(ItemFlags.Get(wide, ItemFlags.PrefabSemaphores) && !wide.CustomSemaphores && wide.SemaphoreProfile.Value == 0 && !CrossingGuards.Used, "breiter Übergang");
    Check(!ItemFlags.Get(Armed("at_2i04h", "no"), ItemFlags.PrefabSemaphores) && CrossingGuards.Open == 1, "crossing:barrier=no");
    Check(!CrossingGuards.Write(dir, spec) && !File.Exists(Path.Combine(dir, "world", CrossingGuards.DefFile)), "ungebrauchte Definition");

    // Andreaskreuz am Übergang ohne Schranke: Straße nach Norden durch (100, 50); rechts vor dem Gleis, Blickrichtung des Fahrers
    var p = new Junctions.Plan { OsmNode = 1, Anchor = new(100, 10.3f, 50), Def = Junctions.RAIL1V, NodePos = [new(100, 10.3f, 54.5f), new(94.5f, 9.85f, 52.75f), new(100, 10.3f, 45.5f), new(105.5f, 9.85f, 52.75f)],
        Inward = [new(0, 0, -1), new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0)], Arms = [], NodeOf = [] };
    var map = new Map(); map.AddSector(0, 0);
    Check(CrossingGuards.Saltires(map, [E(null, true)], spec!, [p], new Ground(map)) == 2, "Andreaskreuze");
    foreach (var s in map.MapItems.Values.OfType<Sign>())
    {
        float z = Vector3.Transform(-Vector3.UnitZ, s.Node.Rotation).Z; var at = s.Node.Position;      // nach Norden: z = −1
        Check(MathF.Abs(z) > 0.99f && MathF.Abs(at.X - (100 - z * 3.4f)) < 0.05f && MathF.Abs(at.Z - (50 - z * 4.67f)) < 0.05f, $"Andreaskreuz {at}, Blick {z:0.0}");
    }
    Check(CrossingGuards.Saltires(map, [E(null)], spec!, [p], new Ground(map)) == 0, "ohne crossing:saltire");
}

static void PlatformsFromOsm()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var spec = cfg.Platforms!; Check(spec is { Shelter: not null, Bench: not null, Bin: not null, Lamp: not null }, "platforms in mapping.jsonc");
    // Gleise nach Süden, gebaut 2,75 m rechts (westlich) neben ihrer Linie; das erste ab z = 200 in einem Bogen nach Osten (Radius 500 m)
    static double[] At(double x, double s) => s <= 200 ? [x, 10, s] : [500 - (500 - x) * Math.Cos((s - 200) / 500), 10, 200 + (500 - x) * Math.Sin((s - 200) / 500)];
    (Platforms.Result R, Map Map, Platforms.Built B) Put(List<PlatformEntry> entries, double[] rails, params RoadEntry[] roads)
    {
        var map = new Map(); map.AddSector(0, 0); var all = new List<RoadEntry>(roads); var first = new Dictionary<RoadEntry, Road>(); var last = new Dictionary<RoadEntry, Road>();
        foreach (double x in rails)
        {
            var r = MakeRoad("g" + x, [.. Enumerable.Range(0, 21).Select(k => At(x, k * 20))], new RunEntry { From = 0, To = 20, Highway = MapWriter.RailClass, Role = "rail", Lanes = 1 }); r.Role = "rail"; all.Add(r);
            var p = Enumerable.Range(0, 21).Select(k => MapWriter.ToVector(At(x - 2.75, k * 20))).ToList();
            var cur = Road.Add(map, p[0], p[1], cfg.Resolve(r.Runs[0]).RoadType, 0, 0); first[r] = cur;
            for (int k = 2; k <= 20; k++) cur = cur.Append(p[k]);
            last[r] = cur;
        }
        var g = Terrain.Add(map, new(-40, 9.8f, -10), new(-40, 9.8f, 420), "1", 20, 20); var t = g.Left.Terrain;       // Boden 20 cm unter der Gleislinie
        t.QuadData.Offsets.Clear(); t.QuadData.Cols = 1; t.QuadData.Rows = 1;
        foreach (var (i, j, ox, oz) in new[] { (0, 0, 0f, 0f), (1, 0, 0f, 430f), (0, 1, 200f, 0f), (1, 1, 200f, 430f) }) t.QuadData.Offsets.Add(new() { X = (ushort)i, Y = (ushort)j, Data = new Vector3(ox, 0, oz) });
        var styles = all.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(i => cfg.Resolve(r.Runs.First(x => x.From <= i && i < x.To))).ToArray());
        var res = Platforms.Plan(entries, spec, all, styles, first, last); int rest = map.MapItems.Count;
        var built = Platforms.Build(map, spec, new Ground(map), []);
        Check(map.MapItems.Count - rest == built.Curves + built.Shelters + built.Benches + built.Bins + built.Lamps, "Objekte in der Karte"); return (res, map, built);
    }
    PlatformEntry Area(string osm, double height, double x0, double x1, double s0, double s1, bool full = true) => new() { Osm = osm, Height = height == 0 ? null : height, Shelter = full, Bench = full, Bin = full, Lit = full,
        Ring = [.. Enumerable.Range(0, 11).Select(k => At(x0, s0 + (s1 - s0) * k / 10)).Concat(Enumerable.Range(0, 11).Select(k => At(x1, s1 - (s1 - s0) * k / 10))).Select(p => new[] { p[0], p[2] })] };
    List<Curve> Layer(Map m, PlatformLayer l) => [.. m.MapItems.Values.OfType<Curve>().Where(c => c.Subcurves[0].Model.ToString() == l.Model)];
    // Abstand von der Gleismitte x = 0: gerade bis z = 200, dann auf dem Bogen um (500, 200)
    static float Off(Vector3 p) => p.Z <= 200 ? p.X : 500 - Vector2.Distance(new(p.X, p.Z), new(500, 200));

    // Seitenbahnsteig östlich, in OSM 2,0 bis 5,2 m neben der Gleismitte, Bucht von 2 m
    var side = Area("w1", 0.55, 2, 5.2, 60, 230);
    side.Ring = [.. Enumerable.Range(0, 11).Select(k => (2.0, 60 + 17.0 * k)).Concat([(5.2, 230), (5.2, 220), (5.2, 210), (5.2, 200), (5.2, 106), (7.2, 106), (7.2, 100), (5.2, 100), (5.2, 60)]).Select(q => At(q.Item1, q.Item2)).Select(p => new[] { p[0], p[2] })];
    var a = Put([side], [0]);
    Check(a.R is { Placed: 1, Skipped.Count: 0 } && MathF.Abs(a.R.Length - 170) < 3, $"{a.R.Placed} Bahnsteige, {a.R.Length:0} m, {string.Join(", ", a.R.Skipped)}");
    var top = Layer(a.Map, spec.Top); var under = Layer(a.Map, spec.Base); float s = top[0].Subcurves[0].Scale;
    Check(MathF.Abs(s * (spec.Top.Left + spec.Top.Right) - 3.2f) < 0.05f, $"Breite {s * (spec.Top.Left + spec.Top.Right):0.00}");
    foreach (var n in top.Where(c => Off(c.Node.Position) < 3.5f).SelectMany(c => new[] { c.Node, c.ForwardNode }))       // ohne die Bucht
    {
        Check(MathF.Abs(Off(n.Position) - spec.Top.Left * s - spec.Gap) < 0.03f, $"Kante {Off(n.Position) - spec.Top.Left * s:0.00} m neben der Gleismitte bei z = {n.Position.Z:0}");
        Check(MathF.Abs(n.Position.Y + spec.Top.Up * s - (10 + spec.RailTop + 0.55f)) < 0.01f, $"Oberfläche {n.Position.Y + spec.Top.Up * s:0.00}");
        // das Gleis liegt links der Laufrichtung, dort ist die Kante
        Check(Vector3.Transform(-Vector3.UnitZ, n.Rotation).Z < 0, "Laufrichtung");
    }
    Check(top.Where(c => Off(c.Node.Position) < 3.5f).Count(c => c.Subcurves[0].FirstPart.ToString() == spec.Top.Start) == 1 && top.All(c => c.Length > 1), "ein Anfang");
    // Belag nach surface; ohne Angabe Pflaster statt Gras
    Check(top.All(c => c.Subcurves[0].TerrainMaterial.ToString() == "219") && spec.SurfaceOf("paving_stones") == "219" && spec.SurfaceOf("asphalt") == "share_42" && spec.SurfaceOf("concrete:plates") == "share_104" && spec.SurfaceOf("grass") == "" && spec.SurfaceOf("metal") == "219", "Belag");
    float lowest = under.Min(c => c.Node.Position.Y - spec.Base.Down * c.Subcurves[0].Scale);
    Check(lowest < 9.75f && lowest > 8.5f, $"Körper reicht bis {lowest:0.00}, Boden 9,80");
    foreach (var c in under)
    {
        float k = c.Subcurves[0].Scale, o = Off(c.Node.Position);
        Check(o - spec.Base.Left * k > 1.7f && (o + spec.Base.Right * k < 4.9f || c.Node.Position.Z is > 98 and < 108 && o + spec.Base.Right * k < 6.9f), $"untere Lage {o - spec.Base.Left * k:0.00} bis {o + spec.Base.Right * k:0.00} m");
    }
    var hut = a.Map.MapItems.Values.OfType<Model>().Single(m => m.Name.ToString() == spec.Shelter!.Model); var look = Vector3.Transform(-Vector3.UnitZ, hut.Node.Rotation);
    Check(hut.Node.Position is { Z: > 101 and < 105 } && MathF.Abs(hut.Node.Position.X - (1.7f + 3.2f + 2 - spec.Shelter!.Clearance)) < 0.15f && look.X < -0.99f, $"Wartehäuschen {hut.Node.Position}, Blick {look}");
    Check(a.B is { Shelters: 1, Lamps: 7, Benches: 3, Bins: 3 }, $"{a.B}");
    var things = a.Map.MapItems.Values.Where(i => i is Model or Sign).Cast<SingleNodeItem>().Select(i => i.Node.Position).ToList();
    Check(things.All(p => MathF.Abs(p.Y - 10.89f) < 0.01f && (Off(p) is > 4.2f and < 4.7f || p == hut.Node.Position)) && things.SelectMany((p, i) => things.Skip(i + 1).Select(q => Vector3.Distance(p, q))).Min() > 0.75f, $"Ausstattung an der Hinterkante, nicht ineinander: {string.Join(" ", things.Select(p => FormattableString.Invariant($"{Off(p):0.00}/{p.Y:0.00}/{p.Z:0.0}")))}");
    // Rücksicht der anderen: Boden, Häuser und Pflanzen
    Check(Platforms.Post(null)!(3, 150, 14) is > 10.7f and < 10.9f && Platforms.Post(null)!(8, 150, 14) is > 12 and < 13.5f && Platforms.Post(null)!(3, 150, 9) == 9 && Platforms.Post(null)!(40, 150, 14) == 14, "Gelände über dem Bahnsteig gesenkt");
    Check(Platforms.Near(new(3, 150), 0) && !Platforms.Near(new(7, 150), 1) && Platforms.Near(new(7, 150), 2.5f) && Platforms.FloorAt(new(3, 150)) is > 10.88f and < 10.9f && Platforms.FloorAt(new(12, 150)) is null, "Umriss");
    // westlich, ohne Höhe und Bucht, zu schmal für ein Wartehäuschen: bekommt eine Bucht dahinter
    var w = Put([Area("w2", 0, -4.4, -2, 60, 150)], [0]); var wt = Layer(w.Map, spec.Top);
    Check(w.R.Placed == 1 && w.B.Shelters == 1 && wt.All(c => c.Node.Position.X < 0) && MathF.Abs(wt.Max(c => c.Node.Position.X + spec.Top.Left * c.Subcurves[0].Scale) + spec.Gap) < 0.03f, "Seite");
    Check(MathF.Abs(w.Map.MapItems.Values.OfType<Model>().Single(m => m.Name.ToString() == spec.Shelter.Model).Node.Position.X + 1.7f + Platforms.HutDepth + Platforms.Pass - spec.Shelter.Clearance) < 0.1f, "Bucht hinter dem schmalen Bahnsteig");
    // Mittelbahnsteig: von Gleis zu Gleis; ein Gleis weiter weg begrenzt nur
    var mid = Put([Area("w3", 0, 2, 6.2, 40, 180)], [0, 8.4]); float ms = Layer(mid.Map, spec.Top)[0].Subcurves[0].Scale * (spec.Top.Left + spec.Top.Right);
    Check(MathF.Abs(ms - (8.4f - 2 * spec.Gap)) < 0.05f, $"Mittelbahnsteig {ms:0.00} m breit");
    var tight = Put([Area("w4", 0, 2, 6, 40, 180, false)], [0, 5.5, 60]); float ts = Layer(tight.Map, spec.Top)[0].Subcurves[0].Scale * (spec.Top.Left + spec.Top.Right);
    Check(ts <= 5.5f - 2 * spec.Gap + 0.05f && tight.B is { Shelters: 0, Lamps: 0, Benches: 0 }, $"{ts:0.00} m zwischen zwei nahen Gleisen");
    // Straße dicht daneben: schmaler; Fußweg quer hinüber: Lücke; kein Gleis: ausgelassen
    var road = MakeRoad("s", [[10.5, 10, 0], [10.5, 10, 400]], MakeRun(0, 1, "residential", "visible")); float half = StreetItems.Half(cfg.Resolve(road.Runs[0])) - cfg.Resolve(road.Runs[0]).ModelCenter;
    var near = Put([Area("w5", 0, 2, 6.5, 40, 180)], [0], road); float ns = Layer(near.Map, spec.Top)[0].Subcurves[0].Scale * (spec.Top.Left + spec.Top.Right);
    Check(near.R.Placed == 1 && spec.Gap + ns < 10.5f - half && ns > 1.5f, $"neben der Straße {ns:0.00} m breit, frei bis {10.5f - half:0.00}");
    var path = MakeRoad("f", [[-20, 10, 120], [20, 10, 120]], MakeRun(0, 1, "footway", "visible"));
    var cut = Put([Area("w6", 0, 2, 5, 40, 180, false)], [0], path);
    Check(Platforms.Slabs.Count == 2 && Platforms.Slabs.All(q => q.Line.All(x => MathF.Abs(x.P.Y - 120) > 1)) && MathF.Abs(cut.R.Length - 134) < 3, $"Fußweg: {Platforms.Slabs.Count} Stücke, {cut.R.Length:0} m");
    Check(Put([Area("w7", 0, 20, 23, 40, 180)], [0]).R is { Placed: 0, Skipped.Count: 1 }, "ohne Gleis");
    // ganze Karte am Hang, der gleich neben dem Gleis steigt: Der Boden ragt nicht durch den Bahnsteig
    int nx = 41, nz = 41; var heights = new float[nx * nz];
    for (int j = 0; j < nz; j++) for (int i = 0; i < nx; i++) heights[j * nx + i] = 10 + MathF.Max(0, -200 + i * 10) * 0.5f;
    var track = MakeRoad("g", [[0, 10, -180], [0, 10, -60], [0, 10, 60], [0, 10, 180]], new RunEntry { From = 0, To = 3, Highway = MapWriter.RailClass, Role = "rail", Lanes = 1 }); track.Role = "rail";
    var input = new IntermediateFile
    {
        Format = IntermediateFile.ExpectedFormat, Version = 1, Projection = new ProjectionInfo { Scale = 1, VerticalScale = 1 },
        Roads = [track, MakeRoad("s", [[-40, 10, -180], [-40, 10, 0], [-40, 10, 180]], MakeRun(0, 2, "secondary"))],
        TerrainGrid = new TerrainGridEntry { Origin = [-200, -200], Cell = 10, Nx = nx, Nz = nz, Heights = heights },
        Platforms = [new() { Osm = "w8", Height = 0.55, Ring = [[1.8, -70], [8.6, -70], [8.6, 70], [1.8, 70]] }],
    };
    var (whole, result) = MapWriter.Build(input, cfg); var soil = new Ground(whole);
    Check(Layer(whole, spec.Top).Count > 0 && result.Warnings.Any(x => x.Contains("Bahnsteige (railway=platform): 1 von 1")), "Bahnsteig in der Karte");
    var high = Enumerable.Range(-12, 25).SelectMany(k => new[] { 1.8f, 5, 8.2f }.Select(x => soil.At(new(x, k * 5)) ?? 0)).Max();
    Check(high is > 9 and < 10.87f && soil.At(new(18, 0)) is > 12, $"Boden unter dem Bahnsteig bis {high:0.00}, Oberfläche 10,89; daneben {soil.At(new(18, 0)):0.00}");
    Platforms.Reset();
}

static void FencesAndGates()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    // befahrbare Straße nach Süden, nur sichtbare 40 m daneben, Fußweg weiter weg
    var drive = MakeRoad("d", [[0, 5, 0], [0, 5, 100], [0, 5, 200]], MakeRun(0, 2, "service", "connector"));
    var seen = MakeRoad("v", [[40, 5, 0], [40, 5, 100], [40, 5, 200]], MakeRun(0, 2, "service", "visible"));
    var shut = MakeRoad("p", [[-60, 5, 0], [-60, 5, 200]], MakeRun(0, 1, "service", "connector")); shut.Runs[0].Access = "private";
    var foot = MakeRoad("f", [[80, 5, 0], [80, 5, 200]], MakeRun(0, 1, "footway", "visible"));
    List<RoadEntry> roads = [drive, seen, shut, foot];
    var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(i => cfg.Resolve(r.Runs.First(x => x.From <= i && i < x.To))).ToArray());
    var map = new Map(); map.AddSector(0, 0);
    var g = Terrain.Add(map, new(20, 5, 10), new(20, 5, 190), "1", 20, 20);
    foreach (var (t, left) in new[] { (g.Left.Terrain, true), (g.Right.Terrain, false) })
    {
        t.QuadData.Offsets.Clear(); t.QuadData.Cols = 1; t.QuadData.Rows = 1; float b = left ? 20 : -20;
        foreach (var (i, j, ox, oz) in new[] { (0, 0, 0f, 0f), (1, 0, 0f, 180f), (0, 1, b, 0f), (1, 1, b, 180f) }) t.QuadData.Offsets.Add(new() { X = (ushort)i, Y = (ushort)j, Data = new Vector3(ox, 0, oz) });
    }
    List<GateEntry> gates = [new() { Osm = "n1", Kind = "gate", Position = [20, 100] }, new() { Osm = "n2", Kind = "gate", Position = [40.5, 100] }, new() { Osm = "n3", Kind = "lift_gate", Position = [40, 150] },
        new() { Osm = "n4", Kind = "gate", Position = [0, 100] }, new() { Osm = "n5", Kind = "lift_gate", Position = [0, 150] }, new() { Osm = "n6", Kind = "gate", Position = [80, 100] },
        new() { Osm = "n7", Kind = "gate", Position = [-60, 100] }, new() { Osm = "n8", Kind = "gate", Position = [200, 100] }];
    List<WallEntry> fences = [new() { Osm = "w1", Barrier = "fence", Points = [[20, 60], [20, 140]] }, new() { Osm = "w2", Barrier = "fence", Wall = "wood", Points = [[25, 60], [25, 90]] }];
    var ground = new Ground(map);
    var w = Walls.Apply(map, fences, cfg.Walls!, roads, styles, [], [], ground, Gates.InFences(gates, fences, roads, styles));
    string Kind(string k) => cfg.Walls![k].Model;
    Check(w.Fences == 2 && w.Plain == 0 && w.Items.Any(c => c.Subcurves[0].Model.ToString() == Kind("fence")) && w.Items.Any(c => c.Subcurves[0].Model.ToString() == Kind("fence_wood")), $"{w.Fences} Zäune");
    Check(w.Items.All(c => MathF.Abs(c.Node.Position.X - 20) > 1 || (c.Node.Position.Z < 98 && c.ForwardNode.Position.Z < 98) || (c.Node.Position.Z > 102 && c.ForwardNode.Position.Z > 102)), "keine Lücke am Tor");
    var r = Gates.Apply(map, gates, cfg.Gates!, fences, roads, styles, [], w.Items, ground);
    var leaf = r.Items.OfType<Model>().Where(m => m.Name.ToString() == "2f00i").ToList();
    Check(leaf.Count > 0 && leaf.All(m => m.Variant.ToString() == "de" && m.Look.ToString() == "default"), $"Tor-Variante: {string.Join(", ", leaf.Select(m => m.Variant))}");
    Vector3 At(Func<Vector3, bool> f) => r.Items.Cast<SingleNodeItem>().Select(i => i.Node.Position).Single(f);
    Check(r is { Closed: 4, Open: 2, LeftOut: 0, Elsewhere: 2, Blocked: 0 }, $"{r.Closed} zu, {r.Open} offen, {r.LeftOut} ausgelassen, {r.Elsewhere} woanders, {r.Blocked} ohne Platz");
    var bar = r.Items.OfType<Sign>().Single(); float edge = styles[drive][0].ModelCenter + styles[drive][0].Width / 2;
    Check(MathF.Abs(At(p => p.Z > 149 && p.X < 30).X + edge + cfg.Gates!["lift_gate_open"].Offset) < 0.05f && bar.Model.ToString() == cfg.Gates["lift_gate_open"].Sign, $"offene Schranke bei {bar.Node.Position}");
    Check(MathF.Abs(At(p => p.X is > 30 and < 60 && p.Z < 120).X - (40 - styles[seen][0].ModelCenter)) < 0.05f && MathF.Abs(At(p => p.X is > 15 and < 25).Y - 5) < 0.3f, "Tor nicht mittig oder nicht auf dem Boden");
    // offenes Tor: Schiebetor mit der Straße in der Mitte, rechts (Westen) aufgeschoben; steht dort ein Haus, links; sonst gar keins
    Vector3 Leaf(Gate x) => Vector3.Transform(Vector3.UnitX, x.Node.Rotation);
    var slide = r.Items.OfType<Gate>().Single();
    Check(slide.Type == GateType.AlwaysOpen && slide.Model.ToString() == cfg.Gates["gate_open"].Gate && MathF.Abs(slide.Node.Position.X + styles[drive][0].ModelCenter) < 0.05f && Leaf(slide).X < -0.99f, $"offenes Tor {slide.Node.Position} nach {Leaf(slide)}");
    Yards.Box House(float x) => new(new(x, 100), Vector2.UnitX, 2, 30);
    var other = Gates.Apply(map, [gates[3]], cfg.Gates!, [], roads.Where(q => q == drive).ToList(), styles, [], [], new Ground(new Map()), [House(-12)]);
    Check(other.Open == 1 && Leaf((Gate)other.Items[0]).X > 0.99f, "offenes Tor im Haus");
    // auf beiden Seiten 7 m frei: Drehtor, Durchfahrt über der Straße; noch enger keins
    var turn = Gates.Apply(map, [gates[3]], cfg.Gates!, [], roads, styles, [], [], ground, [House(-12), House(12)]).Items.OfType<Gate>().Single(); var thin = cfg.Gates["gate_open_narrow"];
    var centre = turn.Node.Position - Leaf(turn) * thin.Offset;
    Check(turn.Model.ToString() == thin.Gate && turn.Type == GateType.AlwaysOpen && MathF.Abs(centre.X + styles[drive][0].ModelCenter) < 0.05f, $"Drehtor {turn.Model} bei {centre.X:0.00}");
    // Halle bis dicht an die Straße: Der Flügel hängt rechts, also steht das Tor so herum, dass rechts die freie Seite ist
    var hung = Gates.Apply(map, [gates[3]], cfg.Gates!, [], roads, styles, [], [], ground, [new(new(-5.3f, 131), Vector2.UnitX, 2.5f, 28), House(-12), House(12)]).Items.OfType<Gate>().Single();
    Check(hung.Model.ToString() == thin.Gate && Leaf(hung).X > 0.99f, $"Drehtor hängt an der Halle: {Leaf(hung)}");
    Check(Gates.Apply(map, [gates[3]], cfg.Gates!, [], roads, styles, [], [], ground, [House(-4.5f), House(4.5f)]) is { Open: 0, Blocked: 1 }, "offenes Tor ohne Platz");
    // Geheimweg oder Sichtstück: offen, wenn man dort hindurchkommt (wie bei den Sperren vor Sackgassen)
    foreach (var (way, i) in new[] { (shut, 6), (seen, 1) })
        foreach (bool through in new[] { true, false })
            Check(Gates.Apply(map, [gates[i]], cfg.Gates!, [], roads, styles, [], [], ground, null, q => through && q == way).Open == (through ? 1 : 0), $"Tor auf {way.Id}, hindurch {through}");
    // Kreuzungsfläche quer über der Straße: Das Tor rückt auf ihr heraus
    var cross = new JunctionLane(MakeRoad("j", [[30, 5, 101], [60, 5, 101]], MakeRun(0, 1, "service", "visible")), 3);
    var far = Gates.Apply(map, [gates[1]], cfg.Gates!, [], roads, styles, [cross], [], ground);
    Check(far.Closed == 1 && ((SingleNodeItem)far.Items[0]).Node.Position.Z is > 96.5f and < 97.7f, "Tor in der Kreuzung");
    // Zufahrt quert den Zaun 8 m neben dem Tor aus OSM: Das Tor steht auf ihr, der Zaun behält dort keine zweite Lücke
    var lane = MakeRoad("l", [[10, 5, 108], [30, 5, 108]], MakeRun(0, 1, "service", "visible")); roads.Add(lane); styles[lane] = [cfg.Resolve(lane.Runs[0])];
    Check(Gates.InFences([gates[0]], fences, roads, styles).Count == 0 && Gates.Apply(map, [gates[0]], cfg.Gates!, fences, roads, styles, [], w.Items, ground) is { Closed: 1 } side
        && ((SingleNodeItem)side.Items[0]).Node.Position is { X: > 19.9f and < 20.1f, Z: > 106 and < 110 }, "Tor nicht auf der Zufahrt");
    // Drehkreuz: Zaun quert den Fußweg bis 1 m heran; ohne Zaun auf dem Weg, auf einer Straße gar nicht
    var pathway = MakeRoad("q", [[10, 5, 40], [30, 5, 40]], MakeRun(0, 1, "path", "visible")); roads.Add(pathway); styles[pathway] = [cfg.Resolve(pathway.Runs[0])];
    List<WallEntry> ring = [new() { Osm = "w3", Barrier = "fence", Points = [[20, 20], [20, 60]] }];
    GateEntry Turn(double x, double z) => new() { Osm = "n9", Kind = Gates.Turnstile, Position = [x, z] };
    var tw = Walls.Apply(map, ring, cfg.Walls!, roads, styles, [], [], ground, Gates.InFences([Turn(20, 40)], ring, roads, styles));
    float hole = tw.Items.SelectMany(c => new[] { c.Node.Position.Z, c.ForwardNode.Position.Z }).Min(z => MathF.Abs(z - 40));
    var tg = Gates.Apply(map, [Turn(20, 40), Turn(27, 40), Turn(40, 60)], cfg.Gates!, ring, roads, styles, [], tw.Items, ground);
    Check(hole is >= 1 and < 2.1f && tw.Items.Count >= 2, $"Zaun endet {hole:0.0} m neben dem Drehkreuz");
    Check(tg is { Closed: 2, LeftOut: 1 } && tg.Items.OfType<Model>().All(m => m.Name.ToString() == cfg.Gates!["full-height_turnstile"].Model), $"Drehkreuze: {tg.Closed} gesetzt, {tg.LeftOut} ausgelassen");
}

static void RetainingWalls()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var road = MakeRoad("r", [[40, 10, 0], [40, 10, 200]], MakeRun(0, 1, "residential", "visible"));
    var styles = new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [cfg.Resolve(road.Runs[0])] };
    // Boden: links (x > 20) auf 10 m, rechts um step tiefer; die Linie läuft nach Süden, rechts von ihr liegt Westen
    List<Curve> Put(float step, double x = 20)
    {
        var map = new Map(); map.AddSector(0, 0);
        var g = Terrain.Add(map, new(20, 10, 10), new(20, 10, 90), "1", 20, 20);
        foreach (var (t, low) in new[] { (g.Left.Terrain, false), (g.Right.Terrain, true) })
        {
            t.QuadData.Offsets.Clear(); t.QuadData.Cols = 1; t.QuadData.Rows = 1;
            float a = low ? 0 : 0.01f, b = low ? -20 : 20, y = low ? -step : 0;
            foreach (var (i, j, ox, oz) in new[] { (0, 0, a, 0f), (1, 0, a, 80f), (0, 1, b, 0f), (1, 1, b, 80f) }) t.QuadData.Offsets.Add(new() { X = (ushort)i, Y = (ushort)j, Data = new Vector3(ox, y, oz) });
        }
        return Walls.Apply(map, [new WallEntry { Osm = "w9", Barrier = "retaining_wall", Points = [[x, 20], [x, 80]] }], cfg.Walls!, [road], styles, [], [], new Ground(map)).Items;
    }
    string V(Curve c) => c.Subcurves[0].CenterPartVariation.ToString();
    var flat = Put(0); var mid = Put(1.5f); var deep = Put(3.5f);
    Check(flat.Count == 1 && V(flat[0]) == "1mx4m" && MathF.Abs(flat[0].Node.Position.Y - (10 - Walls.Sink)) < 0.05f, $"eben: {flat.Count} {V(flat[0])} {flat[0].Node.Position.Y}");
    Check(mid.Count == 1 && V(mid[0]) == "2mx4m" && MathF.Abs(mid[0].Node.Position.Y - (8.5f - Walls.Sink)) < 0.1f, $"1,5 m: {mid.Count} {V(mid[0])} {mid[0].Node.Position.Y}");
    var ys = deep.Select(c => c.Node.Position.Y).Order().ToList();
    Check(deep.Count == 2 && MathF.Abs(ys[1] - ys[0] - 2) < 0.01f && ys[1] + 2 > 10 && ys[0] < 6.6f, $"3,5 m: {string.Join(" ", ys)}");
    // am Straßenrand, wo das Gelände keine Punkte hat: Höhe der Straße
    var edge = Put(0, 40 - styles[road][0].Width / 2 - 1);
    Check(edge.Count >= 1 && edge.All(c => MathF.Abs(c.Node.Position.Y - (10 - Walls.Sink)) < 0.05f), "Straßenrand");
}

static double LenOf(RoadEntry r) => Interchanges.ArcLengthOf(r);

static void SightRoadThroughBuilding()
{
    List<BuildingEntry> hall = [new() { Osm = "w1", Kind = "house", Center = [50, 0], Length = 20, Width = 10, Angle = 0, Area = 200, Fill = 1 }];
    List<RoadEntry> Net(string hw, string role) => [NodeRoad("r", hw, role, 1, 2, [0, 5, 0], [100, 5, 0]), NodeRoad("m", "tertiary", role, 1, null, [0, 5, 0], [0, 5, 90]), NodeRoad("n", "tertiary", role, 2, null, [100, 5, 0], [100, 5, 90])];
    var l = Net("service", "visible"); OsmBuildings.EndsBeforeWalls(l, hall);
    var part = l.Where(r => r.Id is not ("m" or "n")).OrderBy(r => r.Points.Min(p => p[0])).ToList();
    Check(part.Count == 2 && Math.Abs(part[0].Points.Max(p => p[0]) - 39) < 1 && Math.Abs(part[1].Points.Min(p => p[0]) - 61) < 1, string.Join(" | ", part.Select(r => $"{r.Points.Min(p => p[0]):0.0}–{r.Points.Max(p => p[0]):0.0}")));
    Check(part.All(r => r.Runs[0].From == 0 && r.Runs[^1].To == r.Points.Count - 1), "Läufe passen nicht zu den Punkten");
    foreach (var (hw, role, what) in new[] { ("service", "connector", "befahrbare Straße"), ("track", "visible", "Feldweg") })
    { l = Net(hw, role); OsmBuildings.EndsBeforeWalls(l, hall); Check(l.Count == 3 && Math.Abs(LenOf(l[0]) - 100) < 0.01, $"{what} getrennt"); }
    hall[0].Building = "roof"; l = Net("service", "visible"); OsmBuildings.EndsBeforeWalls(l, hall);
    Check(l.Count == 3, "Straße unter einem Dach getrennt");
}

static void SightYieldsToJunction()
{
    // Kreuzung dreier befahrbarer Straßen bei 0, 17 m daneben mündet ein Weg ein
    static List<RoadEntry> Net(string role) =>
        [NodeRoad("a", "unclassified", "connector", 1, 2, [0, 5, 0], [17, 5, 0]), NodeRoad("b", "unclassified", "connector", 2, 3, [17, 5, 0], [120, 5, 0]), NodeRoad("n", "tertiary", "connector", 1, 4, [0, 5, 0], [0, 5, -80]),
         NodeRoad("t", "tertiary", "connector", 1, 5, [0, 5, 0], [0, 5, 80]), NodeRoad("s", "service", role, 2, 9, [17, 5, 0], [17, 5, 60])];
    var l = Net("visible"); var w = new List<string>(); var c = Junctions.YieldCandidates(l);
    Check(c.Count == 1 && c.TryGetValue(1, out var near) && near.SequenceEqual([2L]), $"Kandidaten: {string.Join(", ", c.Select(x => $"{x.Key}: {string.Join("/", x.Value)}"))}");
    Check(Junctions.YieldCandidates(Net("connector")).Count == 0, "befahrbarer Weg soll weichen");
    try
    {
        Junctions.Yielding.Clear();
        Check(Junctions.YieldVisible(l, _ => 4, w) == 0 && l.Count == 5, "Weg ohne Not getrennt");
        Junctions.Yielding.Add(2);
        Check(Junctions.YieldVisible(l, _ => 4, w) == 1 && l.Count == 4 && w.Count == 1, $"{l.Count} Straßen");
        var s = l.Single(r => r.Id == "s"); var main = l.Single(r => r.Id is "a" or "b");
        Check(s.Start is { Kind: "trimmed" } && s.Points[0][2] is > 3 and < 12, $"Weg endet bei {s.Points[0][2]:0.0}, {s.Start?.Kind}");
        Check(Math.Abs(LenOf(main) - 120) < 0.01 && new[] { main.Start!.OsmNode, main.End!.OsmNode }.Order().SequenceEqual([1, 3]), $"Straße nicht durchgehend ({LenOf(main):0} m)");
    }
    finally { Junctions.Yielding.Clear(); }
}

static void StreetTriangleToOne()
{
    // Insel mit Seiten von 25, 19 und 18 m
    static List<RoadEntry> Net(string role) =>
        [NodeRoad("ab", "unclassified", role, 1, 2, [0, 5, 0], [0, 5, 25]), NodeRoad("bc", "unclassified", role, 2, 3, [0, 5, 25], [14, 5, 12]), NodeRoad("ca", "unclassified", role, 3, 1, [14, 5, 12], [0, 5, 0]),
         NodeRoad("n", "unclassified", role, 1, 4, [0, 5, 0], [0, 5, -90]), NodeRoad("s", "unclassified", role, 2, 5, [0, 5, 25], [0, 5, 120]), NodeRoad("e", "service", role, 3, 6, [14, 5, 12], [100, 5, 12])];
    var l = Net("connector"); var w = new List<string>();
    Check(Triangles.CollapseStreets(l, w) == 1 && l.Count == 3, $"{l.Count} Straßen: {string.Join(", ", l.Select(r => r.Id))}");
    var at = l.SelectMany(r => new[] { (N: r.Start!.OsmNode, P: r.Points[0]), (N: r.End!.OsmNode, P: r.Points[^1]) }).GroupBy(e => e.N).Where(g => g.Count() == 3).ToList();
    Check(at.Count == 1 && at[0].All(e => Math.Abs(e.P[0]) < 0.01 && Math.Abs(e.P[2] - 12.5) < 0.01), "keine gemeinsame Einmündung in der Mitte der Grundlinie");
    Check(Triangles.CollapseStreets(l = Net("visible"), w) == 0 && l.Count == 6, "Sichtstücke zusammengefasst");
}

static void DriveableSlipEnds()
{
    // Rechtsabbieger läuft spitz in die Kreuzung bei 0; über die Straßen kommt man (nicht) an seinen Anfang
    static List<RoadEntry> Net(bool round)
    {
        var slip = NodeRoad("x", "secondary_link", "connector", 7, 1, [-40, 5, 40], [-15, 5, 8], [0, 5, 0]); slip.Runs[0].Oneway = true; slip.Runs[0].Lanes = 1;
        List<RoadEntry> l = [slip, NodeRoad("w", "unclassified", "connector", 1, 2, [0, 5, 0], [-40, 5, 0]), NodeRoad("e", "unclassified", "connector", 1, 3, [0, 5, 0], [120, 5, 0]), NodeRoad("s", "service", "connector", 1, 4, [0, 5, 0], [40, 5, 60])];
        if (round) l.Add(NodeRoad("m", "secondary", "connector", 2, 7, [-40, 5, 0], [-40, 5, 40]));
        return l;
    }
    var l = Net(true); var w = new List<string>();
    Check(Junctions.FreeSlips(l, _ => 4, w) == 1 && l[0] is { Role: "visible", End.Kind: "trimmed" } && l[0].Runs.All(x => x.Role == "visible") && LenOf(l[0]) < 55, $"{l[0].Role}, Ende {l[0].End?.Kind}, {LenOf(l[0]):0} m");
    l = Net(false);
    Check(Junctions.FreeSlips(l, _ => 4, w) == 0 && l[0].Role == "connector", "einzige Verbindung getrennt");
    // an einer 2+1-Straße auch ohne weitere Kreuzung, die Straße läuft durch; am anderen Ende ebenso gelöst entfällt er. An einer
    // Landstraße 1+1 allein bleibt er: dort gibt es ein Prefab
    static List<RoadEntry> Two(bool wide)
    {
        var slip = NodeRoad("x", "secondary_link", "visible", 7, 1, [-60, 5, 60], [-60, 5, 30], [-30, 5, 8], [0, 5, 0]); slip.Runs[0].Oneway = true; slip.Runs[0].Lanes = 1;
        List<RoadEntry> l = [slip, NodeRoad("w", "secondary", "visible", 2, 1, [-90, 5, 0], [0, 5, 0]), NodeRoad("e", "secondary", "visible", 1, 3, [0, 5, 0], [120, 5, 0]),
                             NodeRoad("n", "tertiary", "visible", 8, 7, [-60, 5, 200], [-60, 5, 60]), NodeRoad("s", "tertiary", "visible", 7, 9, [-60, 5, 60], [-62, 5, 20])];
        if (wide) foreach (var r in l.Skip(1).Take(2)) { r.Runs[0].Lanes = 3; r.Runs[0].LanesForward = 2; r.Runs[0].LanesBackward = 1; }
        return l;
    }
    Junctions.Detached.Clear(); l = Two(true);
    Check(Junctions.FreeSlips(l, _ => 3, w) == 2 && l.All(r => r.Id != "x") && l.Count == 2 && l.Any(r => Math.Abs(LenOf(r) - 210) < 0.1), $"{l.Count} Straßen: {string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0} m"))}");
    Junctions.Detached.Clear(); l = Two(false);
    Check(Junctions.FreeSlips(l, _ => 3, w) == 0 && l.Count == 5, "Einmündung an der Landstraße gelöst"); Junctions.Detached.Clear();
    // 6 und 30 m neben ihm Grundstückszufahrten: Zu einer Kreuzung zusammengefasst fiele er weg, vor der zweiten wäre zu wenig Platz für sein Prefab. Stattdessen
    // enden sie am Rand, und die Straße läuft dort durch; wer dort fahren kann, behält seine Einmündung
    foreach (string role in new[] { "visible", "connector" })
    {
        // der Rechtsabbieger zweigt bei 0 nach Nordosten ab, die Zufahrten münden westlich davon
        var slip = NodeRoad("x", "tertiary_link", "visible", 1, 7, [0, 5, 0], [40, 5, -12], [60, 5, -60]); slip.Runs[0].Oneway = true; slip.Runs[0].Lanes = 1;
        l = [slip, NodeRoad("e", "tertiary", "visible", 1, 3, [0, 5, 0], [120, 5, 0]), NodeRoad("k", "tertiary", "visible", 11, 1, [-6, 5, 0], [0, 5, 0]), NodeRoad("m", "tertiary", "visible", 12, 11, [-30, 5, 0], [-6, 5, 0]), NodeRoad("w", "tertiary", "visible", 2, 12, [-150, 5, 0], [-30, 5, 0]),
             NodeRoad("y1", "service", role, 11, 21, [-6, 5, 0], [-6, 5, 60]), NodeRoad("y2", "service", role, 22, 12, [-30, 5, 60], [-30, 5, 0])];
        bool seen = role == "visible"; Check(Junctions.YardsBesideSlips(l, _ => 3, w) == (seen ? 2 : 0) && Junctions.CollapseShortLinks(l) == (seen ? 0 : 1), string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0} m")));
        if (seen)
            Check(l.Count == 5 && l.Single(r => r.Id == "y1") is { Start.Kind: "trimmed" } y1 && y1.Points[0][2] is > 5 and < 9 && y1.Points[0][1] is < 5 and > 4.9 && l.Single(r => r.Id == "y2").End!.Kind == "trimmed" && l.Any(r => r.Id == "w" && Math.Abs(LenOf(r) - 150) < 0.1)
                && l.Count(r => r.Start?.OsmNode == 1 || r.End?.OsmNode == 1) == 3 && Junctions.FreeSlips(l, _ => 3, w) == 0, "Rechtsabbieger ohne Einmündung");
        Junctions.Detached.Clear();
    }
    // Zufahrt gegenüber dem Rechtsabbieger zu einem Hofweg, der neben der Straße herläuft: rückt hinter das Prefab und behält beide Einmündungen. Endet der Hofweg
    // vorher, bleibt nur der Fahrbahnrand; so ein Ende wird danach nicht über die Straße verlängert
    foreach (float yard in new[] { 100f, 25f })
    {
        var slip = NodeRoad("x", "tertiary_link", "visible", 1, 7, [0, 5, 0], [-40, 5, -12], [-60, 5, -60]); slip.Runs[0].Oneway = true; slip.Runs[0].Lanes = 1;
        l = [slip, NodeRoad("w", "tertiary", "visible", 2, 1, [-150, 5, 0], [0, 5, 0]), NodeRoad("k", "tertiary", "visible", 1, 11, [0, 5, 0], [30, 5, 0]), NodeRoad("e", "tertiary", "visible", 11, 3, [30, 5, 0], [180, 5, 0]),
             NodeRoad("d", "service", "visible", 11, 21, [30, 5, 0], [30, 5, 18]), NodeRoad("h1", "service", "visible", 21, 22, [30, 5, 18], [30 + yard, 5, 18]), NodeRoad("h2", "service", "visible", 21, 23, [30, 5, 18], [-20, 5, 18])];
        Check(Junctions.YardsBesideSlips(l, _ => 3, w) == 1, "Zufahrt nicht erkannt"); var d = l.Single(r => r.Id == "d"); double x = d.Points[0][0];
        if (yard > 50)
            Check(d is { Start: { Kind: "node", OsmNode: 11 }, End: { Kind: "node", OsmNode: 21 } } && x is > 35 and < 71 && Math.Abs(d.Points[^1][0] - x) < 1.1 && Math.Abs(LenOf(d) - 18) < 0.2
                && new long[] { 11, 21 }.All(n => l.Count(r => r.Start?.OsmNode == n || r.End?.OsmNode == n) == 3) && Math.Abs(l.Sum(LenOf) - LenOf(slip) - 330 - 150 - 18) < 1, $"Zufahrt bei {x:0.0}, {string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0} m"))}");
        else
        {
            double len = LenOf(d); Check(d.Start!.Kind == "trimmed" && Math.Abs(x - 30) < 0.1, $"{d.Start!.Kind} bei {x:0.0}");
            Junctions.ExtendStubs(l, w); Check(Math.Abs(LenOf(d) - len) < 0.01, $"über die Straße verlängert: {len:0.0} -> {LenOf(d):0.0} m");
        }
        Junctions.Detached.Clear();
    }
}

static void SlipsForYardsTurnLane()
{
    // Straße nach Osten bis zur Kreuzung bei 120, rechts (Süden) geht es ab; der freie Rechtsabbieger beginnt bei 30, die Zufahrt liegt 10 m davor
    static List<RoadEntry> Net(float cross, bool round = true, double yard = 20)
    {
        var slip = NodeRoad("x", "tertiary_link", "visible", 1, 7, [30, 5, 0], [cross - 40, 5, 12], [cross, 5, 50]); slip.Runs[0].Oneway = true; slip.Runs[0].Lanes = 1;
        List<RoadEntry> l = [slip, NodeRoad("w", "tertiary", "connector", 2, 11, [-150, 5, 0], [yard, 5, 0]), NodeRoad("k", "tertiary", "connector", 11, 1, [yard, 5, 0], [30, 5, 0]), NodeRoad("m", "tertiary", "connector", 1, 3, [30, 5, 0], [cross, 5, 0]),
             NodeRoad("e", "tertiary", "connector", 3, 4, [cross, 5, 0], [cross + 150, 5, 0]), NodeRoad("s2", "tertiary", "connector", 7, 8, [cross, 5, 50], [cross, 5, 200]), NodeRoad("d", "service", "visible", 11, 21, [yard, 5, 0], [yard, 5, -40])];
        if (round) l.Add(NodeRoad("s1", "tertiary", "connector", 3, 7, [cross, 5, 0], [cross, 5, 50]));
        return l;
    }
    var w = new List<string>(); var l = Net(120);
    Check(Junctions.SlipsForYards(l, w) == 1 && l.All(r => r.Id != "x"), "Rechtsabbieger noch da");
    var a = l.Single(r => r.Start?.OsmNode == 11 && r.End?.OsmNode == 3 || r.Start?.OsmNode == 3 && r.End?.OsmNode == 11); bool to = a.End!.OsmNode == 3;
    Check(a.Runs.All(x => x.Lanes == 3 && (to ? x.LanesForward : x.LanesBackward) == 2 && (to ? x.LanesBackward : x.LanesForward) == 1) && Math.Abs(LenOf(a) - 100) < 1, $"{LenOf(a):0} m, Spuren {a.Runs[0].LanesForward}/{a.Runs[0].LanesBackward}");
    Check(Junctions.RightTurns.SetEquals([3L]) && l.Count(r => r.Runs.Any(x => x.Lanes == 3)) == 1, "Spur am falschen Ort");
    // zu lang für die zweite Spur: der Abbieger entfällt trotzdem, die Straße bleibt einspurig
    l = Net(200); Check(Junctions.SlipsForYards(l, w) == 1 && Junctions.RightTurns.Count == 0 && l.All(r => r.Runs.All(x => x.Lanes != 3)), "zweite Spur trotz 180 m");
    // einziger Weg an sein Ende, oder die Zufahrt liegt weit genug weg: Er bleibt
    l = Net(120, round: false); Check(Junctions.SlipsForYards(l, w) == 0 && l.Any(r => r.Id == "x"), "einzige Verbindung entfernt");
    l = Net(120, yard: -20); Check(Junctions.SlipsForYards(l, w) == 0 && l.Any(r => r.Id == "x"), "Zufahrt stört nicht");
    Junctions.RightTurns.Clear();
}

static void ParkingAisleToKerb()
{
    // Gasse vom Parkplatz (Norden) auf eine Straße, 10 m neben deren Kreuzung bei 0
    var way = NodeRoad("g", "service", "visible", 5, 9, [10, 5, 0], [10, 5, -28]); way.End = new EndInfo { Kind = "cut" }; way.Runs[0].Service = "parking_kerb";
    var plain = NodeRoad("p", "service", "visible", 6, 8, [80, 5, 0], [80, 5, -28]); plain.Runs[0].Service = "parking_entry";
    List<RoadEntry> l = [way, plain, NodeRoad("a", "tertiary", "visible", 1, 5, [0, 5, 0], [10, 5, 0]), NodeRoad("b", "tertiary", "visible", 5, 6, [10, 5, 0], [80, 5, 0]), NodeRoad("c", "tertiary", "visible", 6, 7, [80, 5, 0], [180, 5, 0])];
    Junctions.Detached.Clear(); Junctions.MarkKerbs(l);
    Check(way.Runs[0].Service == "parking_entry", way.Runs[0].Service ?? "-");
    Check(Junctions.EndAtKerb(l, _ => 3, []) == 1 && way.Start!.Kind == "trimmed" && plain.Start!.Kind == "node", $"{way.Start!.Kind}/{plain.Start!.Kind}");
    Check(l.Count == 4 && l.Any(r => r != plain && r != way && Math.Abs(LenOf(r) - 80) < 0.1) && way.Points[0][2] is <= -3 and >= -6.5, $"{l.Count} Straßen, Ende bei {way.Points[0][2]:0.0}");
    // die Fahrspur des Prefabs schwenkt in der Kurve bis z = -4 aus: so weit zurück, dass seine Stirnseite daneben liegt
    Check(Junctions.TrimKerbs([[new(0, -4), new(20, -4)]], _ => 3) == 1 && way.Points[0][2] is <= -6.7 and > -7.2, $"Ende bei {way.Points[0][2]:0.0}");
    Junctions.Detached.Clear(); Junctions.MarkKerbs([]);
}

static void DisusedRailEndsAtRoads()
{
    // altes Gleis nach Osten, quer dazu eine Straße bei 50 und eine Brücke bei 120
    var rail = NodeRoad("g", "railway", "rail", 1, 2, [0, 5, 0], [200, 5, 0]); rail.Runs[0].Service = "disused";
    var used = NodeRoad("z", "railway", "rail", 3, 4, [0, 5, 60], [200, 5, 60]);
    var bridge = NodeRoad("b", "tertiary", "connector", 7, 8, [120, 12, -50], [120, 12, 50]); bridge.Runs[0].Bridge = true;
    List<RoadEntry> l = [rail, used, NodeRoad("s", "tertiary", "connector", 5, 6, [50, 5, -50], [50, 5, 50]), bridge];
    var held = OldRails.Hold(l);
    Check(held.Count == 1 && l.Count == 3 && l.Contains(used), $"{held.Count} herausgenommen");
    // eine Spur im Kreuzungs-Prefab bei 170
    OldRails.Enter(l, held, _ => 2.75f); var (n, gaps) = OldRails.Cut(l, [], [[new(170, -10), new(170, 10)]], _ => 3, _ => 2.75f); var p = l.Where(OldRails.Is).OrderBy(r => r.Points[0][0]).ToList();
    Check(n == 3 && gaps == 2 && p.Count == 3, $"{n} Stücke, {gaps} Lücken");
    Check(p[0].Points[^1][0] is > 40 and < 43 && p[1].Points[0][0] is > 57 and < 60 && p[1].Points[^1][0] is > 162 and <= 163 && p[2].Points[0][0] is >= 177 and < 178, string.Join(", ", p.Select(r => $"{r.Points[0][0]:0.0}-{r.Points[^1][0]:0.0}")));
    Check(p[0].Start?.OsmNode == 1 && p[0].End?.Kind == "cut" && p[2].End?.OsmNode == 2 && p.Select(r => r.Id).Distinct().Count() == 3, "Enden");
    // Fahrtrichtung Osten: 2,75 m rechts ist Süden
    Check(p.All(r => r.Points.All(q => Math.Abs(q[2] - 2.75) < 0.01)), $"seitlich {p[0].Points[0][2]:0.00}");
    // zwischen zwei Einmündungen 27 m auseinander: beide rücken 5 m nach außen, für einen Bahnübergang; liegt es daneben, bleibt alles
    foreach (bool crosses in new[] { true, false })
    {
        List<RoadEntry> Net() => [NodeRoad("w", "tertiary", "visible", 1, 2, [-100, 5, 0], [-4, 5, 0], [0, 5, 0]), NodeRoad("m", "tertiary", "visible", 2, 3, [0, 5, 0], [27, 5, 0]), NodeRoad("e", "tertiary", "visible", 3, 4, [27, 5, 0], [130, 5, 0]),
            NodeRoad("a", "service", "visible", 2, 5, [0, 5, 0], [0, 5, -40]), NodeRoad("c", "service", "visible", 3, 6, [27, 5, 0], [27, 5, 40])];
        var net = Net(); var across = NodeRoad("g", "railway", "rail", 8, 9, [crosses ? 8 : 60, 5, -60], [crosses ? 8 : 60, 5, 60]); across.Runs[0].Service = "disused";
        int room = OldRails.MakeRoom(net, [across]); var m = net.Single(r => r.Id == "m");
        Check(room == (crosses ? 1 : 0) && Math.Abs(LenOf(m) - (crosses ? 37 : 27)) < 0.1 && Math.Abs(LenOf(net.Single(r => r.Id == "w")) - (crosses ? 95 : 100)) < 0.1, $"{room}, {LenOf(m):0.0} m");
        Check(net.All(r => r.Runs[^1].To == r.Points.Count - 1) && Math.Abs(net.Single(r => r.Id == "a").Points[0][0] - m.Points[0][0]) < 0.01, "Einmündung nicht mitgerückt");
    }
    // Weiche: gegeneinander gezeichnete Wege werden ein Gleis, der Abzweig bleibt eins für sich; alle Schienen treffen sich auf der OSM-Linie
    RoadEntry Old(string id, long a, long b, params double[][] q) { var r = NodeRoad(id, "railway", "rail", a, b, q); r.Runs[0].Service = "disused"; return r; }
    held = OldRails.Hold([Old("n", 1, 5, [0, 5, 0], [100, 5, 0]), Old("s", 9, 5, [200, 5, 0], [100, 5, 0]), Old("w", 7, 5, [20, 5, 10], [60, 5, 4], [100, 5, 0])]);
    Check(held.Count == 2 && held.Any(r => Math.Abs(LenOf(r) - 200) < 0.1), string.Join(", ", held.Select(r => $"{r.Id} {LenOf(r):0} m")));
}

static void LooseEndTrimmed()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    ResolvedStyle[] Style(RoadEntry r) => [.. Enumerable.Range(0, r.Points.Count - 1).Select(i => cfg.Resolve(r.Runs.First(x => x.From <= i && i < x.To)))];
    // zwei Feldwege, der eine nähert sich dem anderen und hört dort mitten im Weg auf
    var a = NodeRoad("a", "track", "visible", 1, 2, [0, 5, 0], [100, 5, 0]); var b = NodeRoad("b", "track", "visible", 3, null, [0, 5, 20], [40, 5, 12], [60, 5, 2], [80, 5, 2]); b.End = new EndInfo { Kind = "cut" };
    List<RoadEntry> l = [a, b]; var styles = l.ToDictionary(r => r, Style); float w = styles[a][0].Width;
    Check(Overlaps.TrimLooseEnds(l, styles) == 1 && styles[b].Length == b.Points.Count - 1 && b.Runs[^1].To == b.Points.Count - 1, "nicht gekürzt");
    Check(b.Points[^1][2] >= w - 0.5 && b.Points[^1][0] is > 30 and < 62, $"Ende bei ({b.Points[^1][0]:0.0}, {b.Points[^1][2]:0.0}), Breite {w:0.0}");
    // quer kreuzend und an einem Knoten: bleibt
    var c = NodeRoad("c", "track", "visible", 3, null, [50, 5, 60], [50, 5, 1]); c.End = new EndInfo { Kind = "cut" }; l = [a, c]; styles = l.ToDictionary(r => r, Style);
    Check(Overlaps.TrimLooseEnds(l, styles) == 0, "querendes Ende gekürzt");
}

static void NarrowGapKeepsSide()
{
    // Feldweg 5,5 m neben einer schmalen Straße (es fehlt nur etwas vom Grünstreifen), auf der anderen Seite ein Gleis
    var road = NodeRoad("r", "service", "visible", 1, 2, [0, 5, 0], [200, 5, 0]); var rail = NodeRoad("g", "railway", "rail", 3, 4, [0, 5, 11], [200, 5, 11]);
    var way = NodeRoad("w", "track", "visible", 5, 6, [.. Enumerable.Range(0, 26).Select(k => new double[] { k * 8, 5, 5.5 })]);
    MinorPush.Apply([road, rail, way], r => (2.25f, 0), [], [], tracks: true);
    Check(way.Points.All(p => p[2] is > 5 and < 9), $"Weg liegt zwischen {way.Points.Min(p => p[2]):0.0} und {way.Points.Max(p => p[2]):0.0} statt neben seiner Linie");
}

static void SkirtEndsBeforeAsphalt()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var style = cfg.Resolve(new() { Highway = "primary", Lanes = 2 });
    Check(style.RoadType == "ger1" && TerrainClearance.Paved(style) == (5f, 5f), $"{style.RoadType}: {TerrainClearance.Paved(style)}");
    // Boden auf 0, 6 m neben der Straße beginnt ein Damm auf 6 m: für eine Böschung 1:1 ist kein Platz
    var map = new Map(); var r = Road.Add(map, new(0, 0, 0), new(40, 0, 0), style.RoadType, 0, 0);
    void Sheet(float a, float b, float y)
    {
        var o = new Vector3(0, y, a); var t = Terrain.Add(map, o, o + new Vector3(40, 0, 0), TerrainFill.Material(), 0, b - a); var q = t.Right.Terrain.QuadData; q.Offsets.Clear();
        for (int i = 0; i <= q.Cols; i++) for (int j = 0; j <= q.Rows; j++) q.Offsets.Add(new VertexData { X = (ushort)i, Y = (ushort)j, Data = new(40f * i / q.Cols, 0, (b - a) * j / q.Rows) });
    }
    Sheet(-20, 30, -0.1f); Sheet(6.5f, 30, 6);
    Check(TerrainSkirts.Apply(map, new Dictionary<Road, ResolvedStyle> { [r] = style }, TerrainFill.Material()).Items > 0, "keine Böschung");
    var g = new Ground(map);
    Check(g.At(new(20, 5.05f)) is < 0.05f, $"Böschung auf dem Asphalt: {g.At(new(20, 5.05f)):0.00}");
    Check(g.At(new(20, 6.2f)) is > 1f, $"Böschung fehlt: {g.At(new(20, 6.2f)):0.00}");
}

static void PitchesAndDocks()
{
    var specs = MappingConfig.Load(ShippedMapping()).Pitches!;
    Check(Pitches.Fit(specs["soccer"], 105, 68) is { } big && Pitches.Fit(specs["soccer"], 40, 25) is { } small && big.Spec.Model != small.Spec.Model && big.Long is > 0.9f and < 1.2f, "Platzgröße wählt kein Modell");
    Check(Pitches.Fit(specs["soccer"], 6, 4) is null, "Modell für einen Platz von 6 × 4 m");
    try
    {
        var grid = new TerrainGridEntry { Origin = [-200, -200], Cell = 50, Nx = 9, Nz = 9, Heights = new float[81] };
        var input = new IntermediateFile { TerrainGrid = grid, Pitches = [new PitchEntry { Osm = "w1", Kind = "soccer", Center = [0, 0], Length = 100, Width = 60, Angle = 0 }] };
        float Wide(double z)
        {
            Junctions.DepotZones.Clear(); Yards.Flats.Clear(); var map = new Map(); var road = NodeRoad("r", "tertiary", "core", 1, 2, [-150, 0, z], [150, 0, z]);
            var res = Pitches.Plan(map, input, specs, [road], new Dictionary<RoadEntry, ResolvedStyle[]> { [road] = [MappingConfig.Load(ShippedMapping()).Resolve(road.Runs[0])] });
            Check(res.Placed == map.MapItems.Values.OfType<Model>().Count() && res.Placed == Yards.Flats.Count, "Modell und ebene Fläche passen nicht");
            return res.Placed == 0 ? 0 : Yards.Flats[0].Area.HW * 2;
        }
        Check(Wide(90) is > 50 and < 62 and var free && Wide(31) is > 40 and var tight && tight < free && Wide(5) == 0, "Straße neben dem Platz");
        // Rampe an der Südwand einer Halle, deren Modell 2 m kleiner ist als der Umriss
        Junctions.DepotZones.Clear(); Yards.Flats.Clear(); OsmBuildings.Boxes.Clear(); OsmBuildings.Boxes["w9"] = (new(new(0, 0), Vector2.UnitX, 30, 10), 0);
        input.LoadingDocks = [new LoadingDockEntry { Osm = "n1", Building = "w9", Position = [5, 12], Out = [0, 1] }, new LoadingDockEntry { Osm = "n2", Building = "w8", Position = [5, 12], Out = [0, 1] }];
        var yard = new Map(); var docks = Pitches.Docks(yard, input, [], new Dictionary<RoadEntry, ResolvedStyle[]>(), (_, _) => 0);
        Check(docks is { Docks: 1, Blocked.Count: 1 } && yard.MapItems.Values.OfType<Hookup>().Single().Node.Position is { X: 5, Z: > 10 and < 11 }, "Auflieger steht nicht an der Wand");
    }
    finally { Junctions.DepotZones.Clear(); Yards.Flats.Clear(); OsmBuildings.Boxes.Clear(); }
}

static void HallBesideDepot()
{
    // Halle 120 × 40 m, das Depot deckt ihre linken 50 m
    List<BuildingEntry> l = [new() { Osm = "w1", Kind = "industrial", Center = [0, 0], Length = 120, Width = 40, Angle = 0, Area = 4800, Fill = 1 }, new() { Osm = "w2", Kind = "house", Center = [-50, 0], Length = 10, Width = 10, Angle = 0, Area = 100, Fill = 1 }];
    Check(OsmBuildings.CutByDepots(l, [[new(-90, -40), new(-10, -40), new(-10, 40), new(-90, 40)]]) == 1, "Halle nicht gekürzt");
    var rest = l.Where(b => b.Osm.StartsWith("w1")).ToList();
    Check(rest.Count == 1 && rest[0].Center[0] - rest[0].Length / 2 is > -10 and < -5 && Math.Abs(rest[0].Center[0] + rest[0].Length / 2 - 60) < 1 && Math.Abs(rest[0].Width - 40) < 1, string.Join(" | ", rest.Select(b => $"{b.Center[0]:0}: {b.Length:0} × {b.Width:0}")));
    static CompanyEntry C(string name, string? shop = null) => new() { Landuse = "industrial", Names = [name], Tags = shop is null ? [] : new() { ["shop"] = shop } };
    Check(Junctions.KindOf(C("Popp Fahrzeugbau GmbH")) is { Kind: "construction", Flavor: "workshop" } && Junctions.KindOf(C("Meier Bau GmbH")) is { Kind: "construction", Flavor: not "workshop" }, "Fahrzeugbau als Baufirma");
}

static void GroundBesideWalk()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    var left = cfg.Resolve(new() { Highway = "tertiary", Lanes = 2, Sidewalk = "left" }); var none = cfg.Resolve(new() { Highway = "tertiary", Lanes = 2 });
    Check(TerrainClearance.Walk(left) == (true, false) && TerrainClearance.Walk(none) == (false, false), $"Gehweg: {TerrainClearance.Walk(left)}");
    Check(TerrainClearance.Ground(left) == (5 + TerrainClearance.WalkWidth, 4f) && TerrainClearance.Paved(left) == (5 + TerrainClearance.WalkWidth, 5f), $"Rand: {TerrainClearance.Ground(left)}");
    Check(TerrainClearance.Ground(none) == TerrainClearance.Edges(none), "ohne Gehweg verschoben");
}

static void OffsetCorners()
{
    // 40 m geradeaus, 7 m Versatz, 40 m weiter
    RoadEntry R(double off) => NodeRoad("r", "service", "core", 1, 2, [0, 0, 0], [40, 0, 0], [40, 0, off], [80, 0, off]);
    var r = R(7); Check(CornerRounding.Corners([r]) == 2 && r.Points.Count > 6, $"{r.Points.Count} Punkte");
    Check(r.Points.All(p => p[2] is >= -0.01 and <= 7.01) && r.Points.Any(p => p[2] == 0 && p[0] is > 30 and < 38), "Bogen verlässt die Linie");
    Check(CornerRounding.Corners([R(3)]) == 0, "Versatz von 3 m gerundet");
}

static void LookSplitsAtTypes()
{
    var map = new Map(); var a = Road.Add(map, new(0, 0, 0), new(20, 0, 0), "ger4", 0, 0); a.Right.Look = "ger_1";
    var b = a.Append(new Vector3(40, 0, 0)); var c = b.Append(new Vector3(60, 0, 0)); c.RoadType = "un11_sw"; c.Right.Look = "asph_new_01";
    var at = c.Node.Position; var turn = c.Node.Rotation;
    Check(LookSplits.Apply(map) == 1 && LookSplits.Apply(map) == 0, "nicht genau eine Stelle");
    Check(ReferenceEquals(a.ForwardNode, b.Node) && !ReferenceEquals(b.ForwardNode, c.Node), "falsche Stelle getrennt");
    Check(c.Node.Position == at && c.Node.Rotation == turn && b.ForwardNode.ForwardItem is null && ReferenceEquals(c.Node.ForwardItem, c), "Knoten falsch gesetzt");
}

static void MarketModel()
{
    var cat = BuildingCatalog.Load(Path.Combine(Path.GetDirectoryName(ShippedMapping())!, "buildings.jsonc"));
    BuildingEntry B(double l, double w, double angle = 0) => new() { Osm = "w1", Kind = "retail", Center = [0, 0], Length = l, Width = w, Angle = angle, Market = true };
    // Eingang an der Südwand rechts, Laderampe im Nordwesten: Toranbau (+x des Modells) nach Norden
    var f = OsmBuildings.ChooseMarket(cat, B(63.6, 47.8), new(12, 24), new(-13, -20))!;
    Check(f is not null && f.Model.Token is "de_1s001" or "de_1s002" && f!.Model.Variant == "gate", $"Modell {f?.Model.Token} {f?.Model.Variant}");
    var rot = OsmBuildings.Facing(f!.NegZ); var x = Vector3.Transform(Vector3.UnitX, rot); var z = Vector3.Transform(Vector3.UnitZ, rot);
    Check(x.Z < -0.99f && z.X > 0.99f, $"Tore nach {x}, Vordach nach {z}");
    Check(MathF.Abs(f.ScaleX * f.Model.SizeX - 47.8f) < 0.1f && MathF.Abs(f.ScaleZ * f.Model.SizeZ - 63.6f) < 0.1f, "Maße passen nicht zum Rechteck");
    // gegenüber
    var g = OsmBuildings.ChooseMarket(cat, B(63.6, 47.8), new(-12, -24), null)!;
    Check(Vector3.Transform(Vector3.UnitX, OsmBuildings.Facing(g.NegZ)).Z > 0.99f, "Eingang nicht nach Norden");
    Check(OsmBuildings.ChooseMarket(cat, B(60, 20), null, null) is null, "zu schmales Rechteck");
    // Autohaus: Glasfront (+z) zur Straße im Norden
    var d = OsmBuildings.ChooseDealer(cat, B(57.8, 25.6), new(0, -1));
    Check(d is { Model.Token: "4s00e", Model.Variant: "left" } && Vector3.Transform(Vector3.UnitZ, OsmBuildings.Facing(d.NegZ)).Z < -0.99f, $"Autohaus {d?.Model.Token} {d?.Model.Variant} {d?.NegZ}");
    Check(OsmBuildings.ChooseDealer(cat, B(90, 60), null) is null, "zu großes Autohaus");
    // Tankstellen-Shop: Front (+z) zu den Zapfsäulen im Westen; nur für erkannte Shops
    var p = OsmBuildings.ChooseFuelShop(cat, B(15.9, 8.4, 90), new(-1, 0));
    Check(p is { Model.Kind: "fuel_shop" } && Vector3.Transform(Vector3.UnitZ, OsmBuildings.Facing(p.NegZ)).X < -0.99f && MathF.Abs(p.ScaleX * p.Model.SizeX - 15.9f) < 0.1f, $"Shop {p}");
    Check(OsmBuildings.ChooseFuelShop(cat, B(60, 20), null) is null && OsmBuildings.Choose(cat, "commercial", 19, 10, null, "w1")?.Model.Kind != "fuel_shop", "Shop-Modell am falschen Haus");
    Check(OsmBuildings.Choose(cat, "commercial", 55, 29, null, "w1")?.Model.Kind != "dealer", "Autohaus-Modell für ein Büro");
}

static void DoubleRowsBetweenAisles()
{
    // 60 × 40 m, zwei Gassen im Abstand d, rechts die Einfahrt als Straße
    int Cars(float d, Func<Vector2, bool> where)
    {
        float x0 = 9, x1 = 9 + d, x2 = x1 + 17.3f; var ring = new Vector2[] { new(0, 0), new(x2 + 10, 0), new(x2 + 10, 40), new(0, 40) };
        var entry = MakeRoad("e", [[x2, 100, 48], [x2, 100, 20], [x2, 100, 2]], new RunEntry { From = 0, To = 2, Highway = "service", Service = "parking_entry", Role = "connector" });
        var input = new IntermediateFile
        {
            TerrainGrid = new TerrainGridEntry { Origin = [-100, -100], Cell = 5, Nx = 61, Nz = 61, Heights = Enumerable.Repeat(100f, 61 * 61).ToArray() },
            CarParks = [new CarParkEntry { OsmWay = 7, Surface = "asphalt", Points = [.. ring.Append(ring[0]).Select(p => new double[] { p.X, p.Y })],
                                           Aisles = [[[x0, 5], [x0, 35]], [[x1, 5], [x1, 35]], [[x2, 2], [x2, 40]]] }],
        };
        try
        {
            Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
            var map = new Map();
            CarParks.Plan(map, input, [entry], new Dictionary<RoadEntry, ResolvedStyle[]> { [entry] = Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(entry.Runs[0]), 2).ToArray() }, []);
            return map.MapItems.Values.OfType<Hookup>().Count(h => where(new(h.Node.Position.X, h.Node.Position.Z)));
        }
        finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); }
    }
    // bei 15 m liegen die Linien nah vor den Plätzen; nach außen ist Platz, die Gassen bleiben breit genug
    foreach (var d in new[] { 15f, 16.5f, 17.6f }) Check(Cars(d, p => p.X > 9 + d / 2 - 1.5f && p.X < 9 + d / 2 + 1.5f) >= 16, $"keine Doppelreihe bei {d} m");
    Check(Cars(13.5f, p => p.X > 11 && p.X < 20.5f) <= 13, "zwei Reihen auf 13,5 m");      // eine Reihe über die ganze Länge: 40 m
    Check(Cars(17.6f, p => p.X > 9 + 17.6f + 7 && p.X < 9 + 17.6f + 17.3f - 6) >= 14, "keine Reihe an der Einfahrt");
}

static void RowsAtEdges()
{
    // 21 × 50 m, Gasse 8 m vom linken Rand (zu nah für die übliche Breite), rechts außen eine sichtbare Fahrgasse
    var lane = MakeRoad("l", [[23.8, 100, -10], [23.8, 100, 25], [23.8, 100, 60]], new RunEntry { From = 0, To = 2, Highway = "service", Role = MappingConfig.VisibleRole });
    var input = new IntermediateFile
    {
        TerrainGrid = new TerrainGridEntry { Origin = [-100, -100], Cell = 5, Nx = 61, Nz = 61, Heights = Enumerable.Repeat(100f, 61 * 61).ToArray() },
        CarParks = [new CarParkEntry { OsmWay = 7, Surface = "asphalt", Points = [[0, 0], [21, 0], [21, 50], [0, 50], [0, 0]], Aisles = [[[7, 2], [7, 48]]] }],
    };
    try
    {
        Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
        var map = new Map();
        CarParks.Plan(map, input, [lane], new Dictionary<RoadEntry, ResolvedStyle[]> { [lane] = Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(lane.Runs[0]), 2).ToArray() }, []);
        // Autos je Reihe: Knoten an der Front, Blick nach links (−x) oder rechts
        int Row(float x0, float x1, bool right) => map.MapItems.Values.OfType<Hookup>().Count(h => h.Node.Position.X > x0 && h.Node.Position.X < x1
            && Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation).X > 0 == right);
        Check(Row(0, 1.5f, false) >= 10, $"linker Rand: {Row(0, 1.5f, false)}");
        // bis in die Ecken: an den Rändern bleibt nirgends mehr als eine Gassenbreite leer
        var edge = map.MapItems.Values.OfType<Hookup>().Select(h => h.Node.Position).Where(p => p.X < 6).Select(p => p.Z).Order().ToList();
        Check(edge[0] < 8 && edge[^1] > 42 && edge.Zip(edge.Skip(1)).All(p => p.Second - p.First < 8), $"Lücke am Rand: {string.Join(" ", edge.Select(z => z.ToString("0")))}");
        Check(Row(14, 17, true) >= 10 && Row(14, 17, false) >= 10, $"Doppelreihe: {Row(14, 17, true)}, {Row(14, 17, false)}");
    }
    finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); }

    // Abgerundete Ecke aus kurzen Kanten (7 m, je 22,5°): Die Plätze folgen dem Bogen
    var arc = Enumerable.Range(0, 5).Select(k => new[] { 18 - 18 * Math.Sin(k * Math.PI / 8), 32 + 18 * Math.Cos(k * Math.PI / 8) }).ToArray();
    input.CarParks = [new CarParkEntry { OsmWay = 8, Surface = "asphalt", Points = [[0, 0], [40, 0], [40, 50], .. arc, [0, 0]],
        Aisles = [[[8, 2], [8, 32], [11, 39], [18, 42], [38, 42]]] }];
    try
    {
        Junctions.DepotPlans.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
        var map = new Map(); CarParks.Plan(map, input, [], new Dictionary<RoadEntry, ResolvedStyle[]>(), []);
        int bent = map.MapItems.Values.OfType<Hookup>().Count(h => Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation) is var v && MathF.Abs(v.X) > 0.15f && MathF.Abs(v.Z) > 0.15f);
        Check(bent >= 4, $"Plätze im Bogen: {bent}");
    }
    finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); }

    // Lücken, in denen knapp ein Platz fehlt: Die Reihen rücken auf ihrer Linie zusammen, bis er hineinpasst
    List<(Vector3 At, Vector3 Dir)> Lot(double[][] ring, double[][][] aisles, bool slide)
    {
        input.CarParks = [new CarParkEntry { OsmWay = 10, Surface = "asphalt", Points = [.. ring, ring[0]], Aisles = [.. aisles.Select(a => a.ToList())] }];
        try
        {
            Junctions.DepotPlans.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear(); CarParks.SlideEnabled = slide;
            var map = new Map(); CarParks.Plan(map, input, [], new Dictionary<RoadEntry, ResolvedStyle[]>(), []);
            return [.. map.MapItems.Values.OfType<Hookup>().Select(h => (h.Node.Position, Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation))).OrderBy(p => p.Position.X)];
        }
        finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); CarParks.SlideEnabled = true; }
    }
    // Rand mit drei Reihen (zwei Quergassen teilen die Gasse davor), hinter jeder bleiben 1,5 m übrig: zusammengerückt passt ein Platz mehr hinein
    double[][] strip = [[0, 0], [51, 0], [51, 17.5], [0, 17.5]]; double[][][] lanes = [[[0, 8.7], [17, 8.7], [34, 8.7], [51, 8.7]], [[17, 0], [17, 8.7]], [[34, 0], [34, 8.7]]];
    var (loose, tight) = (Lot(strip, lanes, false).Where(p => p.At.Z > 9 && p.Dir.Z > 0.9f).ToList(), Lot(strip, lanes, true).Where(p => p.At.Z > 9 && p.Dir.Z > 0.9f).ToList());
    Check(loose.Count == 15 && tight.Count == 16 && tight.Zip(tight.Skip(1)).All(p => p.Second.At.X - p.First.At.X > 3) && tight.Max(p => p.At.Z) - tight.Min(p => p.At.Z) < 0.1f,
          $"Zusammenrücken: {string.Join(" ", loose.Select(p => $"{p.At.X:0.0}"))} | {string.Join(" ", tight.Select(p => $"{p.At.X:0.0}"))}");
    // schmaler Platz neben einem Hof: Vor der Reihe reicht die schmale Gasse, der Hof beginnt erst dahinter
    Junctions.DepotZones.Add([new(-10, -5), new(-1, -5), new(-1, 25), new(-10, 25)]);
    var beside = Lot([[0, 0], [8.7, 0], [8.7, 19], [0, 19]], [[[4.3, -4], [4.3, 18]]], true);
    Check(beside.Count >= 4 && beside.All(p => p.At.X > 7 && p.Dir.X > 0.9f), $"schmaler Platz: {beside.Count} Autos");
    // abgeschrägte Ecke: Die Reihe daneben rückt weg, an der Schräge steht dann ein Auto
    double[][] cut = [[0, 0], [41, 0], [41, 32], [33, 40], [0, 40]]; double[][][] loop = [[[8.7, 8.7], [32.3, 8.7], [32.3, 31.3], [8.7, 31.3], [8.7, 8.7]]];
    var (open, full) = (Lot(cut, loop, false), Lot(cut, loop, true));
    static bool Slant((Vector3 At, Vector3 Dir) p) => p.Dir.X is > 0.6f and < 0.8f && p.At.X > 33 && p.At.Z > 32;
    Check(!open.Any(Slant) && full.Any(Slant) && full.Count >= open.Count + 2, $"Schräge: {open.Count} und {full.Count} Autos, an der Ecke {full.Count(Slant)}");
    // Schmaler Streifen: vorn liegt der Rand der Zufahrt 1,2 m auf der Fläche, die Plätze rücken nach hinten; auf einem breiten Platz bleibt die Kante, wo sie ist
    List<Vector3> Strip(double deep)
    {
        var lane2 = MakeRoad("s", [[-20, 100, 6.2], [20, 100, 6.2], [60, 100, 6.2]], new RunEntry { From = 0, To = 2, Highway = "service", Role = MappingConfig.VisibleRole });
        input.CarParks = [new CarParkEntry { OsmWay = 11, Surface = "asphalt", Points = [[0, 0], [40, 0], [40, deep], [0, deep], [0, 0]] }];
        try
        {
            Junctions.DepotPlans.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear(); ParkEdges.Shapes.Clear();
            var map = new Map(); CarParks.Plan(map, input, [lane2], new Dictionary<RoadEntry, ResolvedStyle[]> { [lane2] = Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(lane2.Runs[0]), 2).ToArray() }, []);
            Check(deep > 6 || ParkEdges.Shapes[^1].Min(q => q.Y) < -1, "Asphalt nicht hinter den Plätzen");
            return [.. map.MapItems.Values.OfType<Hookup>().Select(h => h.Node.Position)];
        }
        finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); ParkEdges.Shapes.Clear(); }
    }
    var narrow = Strip(5.1);
    Check(narrow.Count >= 11 && narrow.All(p => p.Z is > -2.1f and < 0), $"Streifen: {string.Join(" ", narrow.Select(p => $"{p.X:0.0}/{p.Z:0.0}"))}");
    // Großer öffentlicher Parkplatz (auch Auslöser für Lkw): Schotter nur, wo kein Pkw-Parkplatz schon seinen Belag gelegt hat
    var near = MakeRoad("n", [[0, 100, -5], [40, 100, -5]], new RunEntry { From = 0, To = 1, Highway = "residential" }); var area = new AreaEntry { OsmWay = 10, Kind = "parking", Points = [[0, 0], [40, 0], [40, 30], [0, 30], [0, 0]] };
    List<LandcoverEntry> bare = [], laid = [new() { Osm = "carpark10", Kind = "carpark_asphalt", Outer = area.Points }];
    Check(ParkingTriggers.Apply(new Map(), [area], [near], null, bare) == 1 && bare is [{ Kind: "parking" }] && ParkingTriggers.Apply(new Map(), [area], [near], null, laid) == 1 && laid.Count == 1, "Schotter über dem Belag des Parkplatzes");
    // Kante läuft schräg vom Fußweg weg: dort passen drei Plätze, am Weg ausgerichtet fünf – mit dem Bug dicht an ihm (Rand bei −0,1), aber nicht darauf
    var walk = MakeRoad("w", [.. Enumerable.Range(0, 20).Select(k => new double[] { -1.6, 100, k * 3 - 5 })], new RunEntry { From = 0, To = 19, Highway = "footway" });
    input.CarParks = [new CarParkEntry { OsmWay = 9, Surface = "asphalt", Points = [[0, 0], [40, 0], [40, 50], [12, 50], [5, 30], [0, 16], [0, 0]], Aisles = [[[8.5, 1], [8.5, 16], [13.5, 30], [30, 30]]] }];
    try
    {
        Junctions.DepotPlans.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
        var map = new Map(); CarParks.Plan(map, input, [walk], new Dictionary<RoadEntry, ResolvedStyle[]> { [walk] = Enumerable.Repeat(MappingConfig.Load(ShippedMapping()).Resolve(walk.Runs[0]), 19).ToArray() }, []);
        var by = map.MapItems.Values.OfType<Hookup>().Where(h => h.Node.Position.Z > 17 && Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation).X < -0.999f && h.Node.Position.X < 6).Select(h => h.Node.Position).OrderBy(p => p.Z).ToList();
        Check(by.Count == 5 && by.All(p => p.X is > -0.1f and < 0.5f) && by.Zip(by.Skip(1)).All(p => p.Second.Z - p.First.Z is > 3 and < 3.3f), $"Reihe am Fußweg: {string.Join(" ", by)}");
    }
    finally { Yards.Flats.Clear(); CarParks.Placed.Clear(); Junctions.DepotZones.Clear(); }
}

static void FuelBrandFiles()
{
    List<FuelBrandSpec> list = [new() { Match = "jet", Band = "#FFD500", Stripe = "#004F9F", Plate = "#004F9F", Text = "#FFD500" }];
    var jet = FuelBrand.Find(list, "JET"); Check(jet is { Label: "JET", Colors.Band: "#FFD500" }, $"{jet}");
    Check(FuelBrand.Find(list, "Jetzt Tanken") is { Label: "JETZT TANKEN", Colors.Match: "" }, "nur ganze Wörter");
    Check(FuelBrand.Find(list, null).Label == "TANKSTELLE" && FuelBrand.Label("Müller & Söhne Mineralöle") == "MUELLER", "Name");
    var roof = FuelBrand.Canopy(jet, 22.2f, 8.6f, [new(-4.4f, 3.1f), new(4.4f, -3.1f)]); var mast = FuelBrand.Totem(jet);
    Check(roof.Token.Length <= 12 && roof.Token != mast.Token && roof.Token == FuelBrand.Canopy(jet, 22.2f, 8.6f, [new(-4.4f, 3.1f), new(4.4f, -3.1f)]).Token, "Namen");
    var root = Directory.CreateTempSubdirectory("osm2ets").FullName;
    try
    {
        var def = Path.Combine(root, "def"); FuelBrand.Write(root, def, [roof], [], root); FuelBrand.Write(root, def, [mast], [], root);
        var sii = File.ReadAllText(Path.Combine(def, "world", FuelBrand.DefFile));
        Check(sii.Contains("model." + roof.Token) && sii.Contains("model." + mast.Token), sii);
        foreach (var s in new[] { roof, mast })
        {
            var file = Path.Combine(root, "model", "osm2ets", "fuel_" + s.Token[5..]);
            var m = TruckLib.Models.Model.Load(File.ReadAllBytes(file + ".pmd"), File.ReadAllBytes(file + ".pmg"));
            var mats = m.Looks.Single().Materials; var pieces = m.Parts.Single().Pieces;
            Check(mats.Count == pieces.Count && mats.All(x => File.Exists(root + x)), string.Join(" ", mats));
            var (min, max) = s.Bounds();
            foreach (var p in pieces)
            {
                Check(p.Vertices.All(v => Vector3.Min(v.Position, min - new Vector3(0.01f)) == min - new Vector3(0.01f) && Vector3.Max(v.Position, max + new Vector3(0.01f)) == max + new Vector3(0.01f)), "Hülle");
                foreach (var t in p.Triangles)
                {
                    var v = new[] { t.A, t.B, t.C }.Select(i => p.Vertices[i]).ToArray();
                    Check(Vector3.Dot(Vector3.Cross(v[1].Position - v[0].Position, v[2].Position - v[0].Position), v[0].Normal) < 0, "Dreieck falsch herum");
                }
            }
            // Tafel von vorn: rechts = u 1, oben = v 0
            foreach (var v in pieces[0].Vertices)
            {
                var r = Vector3.Cross(Vector3.UnitY, v.Normal); var c = pieces[0].Vertices.Where(q => q.Normal == v.Normal).Aggregate(Vector3.Zero, (q, z) => q + z.Position) / 4;
                Check(Vector3.Dot(v.Position - c, r) > 0 == v.TextureCoordinates[0].X > 0.5f && v.Position.Y > c.Y == v.TextureCoordinates[0].Y < 0.5f, "Tafel gespiegelt");
            }
        }
        // unter dem Dach bleibt bis auf die Stützen alles frei
        var low = FuelBrand.Parts(roof).SelectMany(p => p.Mesh.V).Where(v => v.P.Y < FuelBrand.Under - 0.01f).ToList();
        Check(low.Count > 0 && low.All(v => roof.Posts.Any(p => MathF.Abs(v.P.X - p.X) < 0.2f && MathF.Abs(v.P.Z - p.Y) < 0.2f)), "Stützen");
    }
    finally { Directory.Delete(root, true); }
    foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 -") HeightSignModel.Glyph(c);
    // Logo statt Schrift: grünes PNG (4 × 2, rechte Hälfte durchsichtig) auf weißer Tafel; fehlt das Bild, bleibt die Schrift
    root = Directory.CreateTempSubdirectory("osm2ets").FullName;
    try
    {
        byte[] Chunk(string type, byte[] d) { byte[] n = BitConverter.GetBytes(d.Length); Array.Reverse(n); return [.. n, .. System.Text.Encoding.ASCII.GetBytes(type), .. d, 0, 0, 0, 0]; }
        using var ms = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionMode.Compress, true))
            for (int y = 0; y < 2; y++) z.Write([0, 0, 200, 0, 255, 0, 200, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0]);
        var png = Path.Combine(root, "logo.png");
        File.WriteAllBytes(png, [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, .. Chunk("IHDR", [0, 0, 0, 4, 0, 0, 0, 2, 8, 6, 0, 0, 0]), .. Chunk("IDAT", ms.ToArray()), .. Chunk("IEND", [])]);
        (int B, int G, int R) At(string source, float x, float y)
        {
            var mod = Path.Combine(root, "m"); if (Directory.Exists(mod)) Directory.Delete(mod, true);
            FuelBrand.Write(mod, Path.Combine(mod, "def"), [mast], [new("jet", source)], root);
            var d = File.ReadAllBytes(Directory.GetFiles(Path.Combine(mod, "model", "osm2ets"), "fuel_plate_*.dds").Single());
            int o = 128 + ((int)(y * 512) * 512 + (int)(x * 512)) * 4; return (d[o], d[o + 1], d[o + 2]);
        }
        Check(At(png, 0.3f, 0.5f) == (0, 200, 0) && At(png, 0.7f, 0.5f) == (255, 255, 255) && At(png, 0.01f, 0.01f) == (255, 255, 255), "Logo");
        Check(At(Path.Combine(root, "fehlt.png"), 0.01f, 0.01f) == (0x9F, 0x4F, 0), "ohne Bild die Schrift");
    }
    finally { Directory.Delete(root, true); }
    Check(Logos.Find([new("jet", "a")], "Jetter GmbH") is null && Logos.Find([new("aldi sued", "a")], "ALDI SÜD") is not null, "ganze Wörter");
}

static void SpreadLinks()
{
    RoadEntry R(string id, long a, long b, params (double X, double Z)[] p) => new()
    {
        Id = id, Role = "visible", Start = new() { Kind = "node", OsmNode = a }, End = new() { Kind = "node", OsmNode = b },
        Points = [.. p.Select(q => new[] { q.X, 0, q.Z })], Runs = [new() { Highway = "service", Role = "visible", From = 0, To = p.Length - 1 }],
    };
    List<RoadEntry> Net() => [R("n", 1, 9, (0, 0), (0, -20)), R("e", 1, 8, (0, 0), (40, 0)), R("s", 1, 3, (0, 0), (0, 26), (-15, 32)), R("l", 1, 2, (0, 0), (-14, 0)),
        R("w", 2, 3, (-14, 0), (-60, 0), (-60, 32), (-15, 32)), R("q", 2, 3, (-14, 0), (-15, 32))];
    var net = Net(); Check(Junctions.SpreadShortLinks(net) == 1 && Junctions.SpreadTees.SetEquals([2L]), "nichts verschoben");
    Check(MathF.Abs((float)net[3].Points[^1][0] + Junctions.SpreadTo) < 0.01f && net[4].Points[0][0] == net[3].Points[^1][0] && net[5].Points[0][0] == net[3].Points[^1][0], "Arme getrennt");
    var s = net[2]; Check(s.Points.Count == 4 && s.Runs[0].To == 3 && Math.Abs(s.Points[2][1 + 1] - 32) < 0.01 && s.Points[2][0] > -7, "nicht geradeaus: " + string.Join(" ", s.Points.Select(p => $"{p[0]:0},{p[2]:0}")));
    net = Net(); net[0].Runs[0].Role = "connector"; Check(Junctions.SpreadShortLinks(net) == 0, "befahrbare Straße verschoben");
}

static void FuelRoofLayout()
{
    // Ecke k eines Prefabs liegt zwischen den Knoten k-1 und k: bei mod_ger_45 (Seitenarm Knoten 0, durchgehend 1 und 2) ist Ecke 2 die gerade Seite gegenüber
    Check(Junctions.CornerNodes(2, 3) == (1, 2) && Junctions.CornerNodes(0, 3) == (2, 0) && Junctions.CornerNodes(0, 4) == (3, 0), "Knoten der Prefab-Ecken");
    // Parkplatz am Gehweg: Der ragt bis 2 m hinein, die Kante rückt dahinter und bleibt eine gerade Linie; auf der anderen Straßenseite und daneben nichts
    Vector2[] park = [new(0, 0), new(40, 0), new(40, 30), new(0, 30)]; var up = -Vector2.UnitY;
    var cut = CarParks.BehindWalks(park, [(new(-20, 34), new(60, 34), up, 6)]);
    Check(cut is { Length: 4 } && MathF.Abs(cut.Max(p => p.Y) - 28) < 0.01f && cut.Min(p => p.Y) == 0, $"Gehweg: {string.Join(" ", cut ?? [])}");
    Check(CarParks.BehindWalks(park, [(new(-20, 34), new(60, 34), -up, 6)]) is null && CarParks.BehindWalks(park, [(new(-20, 37), new(60, 37), up, 6)]) is null, "kein Gehweg auf der Fläche");
    // Straße im Bogen: der Asphalt folgt ihr, die Kante für die Reihen bleibt gerade und liegt dahinter
    List<(Vector2, Vector2, Vector2, float)> bow = [(new(-20, 37), new(20, 33), Vector2.Normalize(new(-0.1f, -1)), 6), (new(20, 33), new(60, 37), Vector2.Normalize(new(0.1f, -1)), 6)];
    var straight = CarParks.StraightBehind(park, bow); var follows = CarParks.BehindWalks(park, bow)!;
    Check(straight.Length == 4 && MathF.Abs(straight[2].Y - straight[3].Y) < 0.01f && straight[2].Y is > 26.5f and < 27.5f && follows.Length > 4 && follows.All(p => p.Y < 30), $"Bogen: {string.Join(" ", straight)} | {string.Join(" ", follows)}");
    // Mast: nie auf Parkplatz oder Hof und nicht in einer Fahrgasse, die über deren Rand hinausführt
    List<Vector2[]> lot = [[new(0, 0), new(40, 0), new(40, 30), new(0, 30)]]; List<(Vector2, Vector2)> lane = [(new(20, 15), new(20, -20))];
    Yards.Box M(float x, float z) => new(new(x, z), Vector2.UnitX, 1.3f, 0.6f);
    Check(!FuelRoofs.OffPaved(M(10, 10), lot, []) && !FuelRoofs.OffPaved(M(10, -0.8f), lot, []) && FuelRoofs.OffPaved(M(10, -2), lot, lane) && !FuelRoofs.OffPaved(M(22, -5), lot, lane), "Mast auf der Fahrgasse");
    var a = FuelRoofs.Choose(16, 8.5f);
    Check(a is { Roof.Unit: "3v00a", Row: 1, Side: 1, Across: false }, $"ein Dach längs: {a}");
    var b = FuelRoofs.Choose(25.6f, 9.9f);
    Check(b is { Roof.Unit: "3v009", Row: 1, Side: 3, Across: true }, $"drei nebeneinander: {b}");
    var c = FuelRoofs.Choose(22, 8.6f, false);
    Check(c is { Side: 1, Across: false, Row: 2, Roof.Unit: "3v009" }, $"Durchfahrt längs: {c}");
}

static void WalkBesidePrefab()
{
    // Kreuzung mit Armen im Süden (0, 10) und Osten (10, 0); Rechtsabbieger in zwei Teilen, dazu eine Spur geradeaus und eine Gegenspur
    List<List<Vector3>> lines = [
        [new(2, 0, 10), new(2.3f, 0, 6), new(4, 0, 4)], [new(4, 0, 4), new(6, 0, 2.3f), new(10, 0, 2)],
        [new(2, 0, 10), new(2, 0, -10)], [new(10, 0, -2), new(-2, 0, 10)]];
    var path = WalksBeside.LanePath(lines, new(0, 10), new(0, -1), new(10, 0), new(-1, 0));
    Check(path.Count == 5 && path[0] == new Vector2(2, 10) && path[^1] == new Vector2(10, 2), $"Rechtsabbieger nicht gefunden ({path.Count} Punkte)");
    var lap = WalksBeside.Overlap(path, new(0, 1), null);
    Check(lap[0] == path[0] + new Vector2(0, WalksBeside.Lap) && lap[^1] == path[^1] && lap.Count == path.Count, "Überlappung nur am Gehweg der Straße");
    // Spuren, die 1 m hinter dem Knoten beginnen oder enden: der Weg reicht trotzdem von Knoten zu Knoten
    var shortened = WalksBeside.LanePath([[new(2, 0, 9), new(2, 0, 4), new(4, 0, 2), new(9, 0, 2)]], new(0, 10), new(0, -1), new(10, 0), new(-1, 0));
    Check(shortened.Count == 6 && Vector2.Distance(shortened[0], new(2, 10)) < 0.01f && Vector2.Distance(shortened[^1], new(10, 2)) < 0.01f, "Weg endet vor dem Knoten");
    Check(WalksBeside.LanePath(lines, new(0, -10), new(0, 1), new(10, 0), new(-1, 0)).Count == 0, "Weg gegen die Fahrtrichtung");

    // Straße nach Süden (Anschluss am Ursprung), Gehweg im Westen; das Stück endet offen bei (-20, -10) neben einem Fußweg
    Vector2 at = new(0, 0), south = new(0, 1), west = new(-1, 0), loose = new(-20, -10);
    List<(Vector2, Vector2)> foot = [(new(-40, -5), new(-15, -5)), (new(-15, -5), new(-10, 8)), (new(-10, 8), new(-1, 9))];
    Check(WalksBeside.Doubled(foot, loose, at, south, west), "Fußweg führt schon an den Gehweg, zweiter Weg bleibt");
    Check(!WalksBeside.Doubled(foot[..2], loose, at, south, west), "Fußweg erreicht den Gehweg nicht, gilt aber als Ersatz");
    Check(!WalksBeside.Doubled([(new(-22, -10), new(-50, -10))], loose, at, south, west), "Fußweg in der Verlängerung gilt als Ersatz");

    // Der Fußweg läuft ab dem offenen Ende auf dem Gehweg weiter, in beiden Richtungen
    List<double[]> way = [[-60, 0, -5], [-40, 0, -5], [-15, 0, -5], [-10, 0, 8], [-1, 0, 9]], walk = [[-20, 0, -10], [-8, 0, -8], [0, 0, 0]];
    var re = WalksBeside.Reroute(way, walk, south, west);
    Check(re is { Start: false, Kept: 2 } && re.Value.Points.Count == 5 && re.Value.Points[^1][0] == 0 && re.Value.Points[2][0] == -20, "Fußweg nicht auf den Gehweg gelegt");
    var back = WalksBeside.Reroute([.. Enumerable.Reverse(way)], walk, south, west);
    Check(back is { Start: true, Kept: 2 } && back.Value.Points[0][0] == 0 && back.Value.Points[^1][0] == -60, "Fußweg in Gegenrichtung falsch gelegt");
}

// Depot-.ppd aus Umriss (Rechteck x0, z0, x1, z1) und Knoten (Lage, Richtung ins Depot)
static TruckLib.Models.Ppd.PrefabDescriptor BoxPpd(float x0, float z0, float x1, float z1, params (Vector3 At, Vector3 Dir)[] nodes)
{
    var ppd = new TruckLib.Models.Ppd.PrefabDescriptor();
    foreach (var (at, dir) in nodes) ppd.Nodes.Add(new TruckLib.Models.Ppd.ControlNode { Position = at, Direction = dir });
    Vector3[] c = [new(x0, 0, z0), new(x1, 0, z0), new(x1, 0, z1), new(x0, 0, z1)];
    for (int i = 0; i < 4; i++)
    {
        var mp = new TruckLib.Models.Ppd.MapPoint { Position = c[i], RoadSize = TruckLib.Models.Ppd.RoadSize.Polygon };
        mp.Neighbors.Add((i + 1) % 4); mp.Neighbors.Add((i + 3) % 4); ppd.MapPoints.Add(mp);
    }
    return ppd;
}
static TruckLib.Models.Ppd.PrefabDescriptor StorePpd() => BoxPpd(-119.4f, -90.5f, -51, 29.5f, (new(-104.4f, 1, 29.5f), -Vector3.UnitZ), (new(-104.4f, 1, -90.5f), Vector3.UnitZ), (new(-119.4f, 1, -75.5f), Vector3.UnitX));

static void HouseDepot()
{
    static float Bend(IReadOnlyList<double[]> p)      // kleinster Radius
    {
        float r = float.MaxValue;
        for (int i = 1; i + 1 < p.Count; i++)
        {
            Vector2 a = new((float)(p[i][0] - p[i - 1][0]), (float)(p[i][2] - p[i - 1][2])), b = new((float)(p[i + 1][0] - p[i][0]), (float)(p[i + 1][2] - p[i][2]));
            float turn = MathF.Acos(Math.Clamp(Vector2.Dot(a, b) / a.Length() / b.Length(), -1, 1)); if (turn > 0.02f) r = MathF.Min(r, (a.Length() + b.Length()) / 2 / turn);
        }
        return r;
    }
    // Weg zum Tor: gerade, im S-Bogen, zu eng
    Check(Junctions.PathToGate(new(0, 0), new(1, 0), 12, new(30, 0), new(-1, 0)) is { Path.Length: 1, Length: 30, Turn: 0 }, "gerader Weg");
    var s = Junctions.PathToGate(new(0, 0), new(1, 0), 12, new(45, 8), new(-1, 0));
    Check(s is { } p && p.Path[^1] == new Vector2(45, 8) && p.Path[^2] == new Vector2(37, 8) && p.Turn is > 0.5f and < 0.8f && p.Path.All(q => q.Y is >= 0 and <= 8.01f), $"S-Bogen: {(s is null ? "keiner" : string.Join(" ", s.Value.Path))}");
    Check(Junctions.PathToGate(new(0, 0), new(1, 0), 12, new(28, 25), new(-1, 0)) is null && Junctions.PathToGate(new(0, 0), new(1, 0), 12, new(25, 30), new(0, 1)) is null, "zu enger Weg");

    static BuildingEntry House(string osm, double x, double z, double l, double w, double angle = 0) => new() { Osm = osm, Kind = "retail", Center = [x, z], Length = l, Width = w, Angle = angle, Area = l * w, Fill = 1 };
    static CarParkEntry Lot(double x0, double x1, double z0, double z1) => new() { OsmWay = 9, Points = [[x0, z0], [x1, z0], [x1, z1], [x0, z1], [x0, z0]] };
    try
    {
        // Straße bei x 160, Umfahrung um das Möbelhaus (126 × 92 m), Parkplatz im Osten; dasselbe gespiegelt mit Parkplatz im Westen
        foreach (int side in new[] { 1, -1 })
        {
            RoadEntry R(string id, long a, long b, string hw, params double[][] pts) { var r = MakeRoad(id, [.. pts.Select(q => new[] { side * q[0], q[1], q[2] })], MakeRun(0, pts.Length - 1, hw, "connector")); r.Start = TNode(a); r.End = TNode(b); return r; }
            List<RoadEntry> roads = [R("n", 1, 2, "tertiary", [160, 0, -300], [160, 0, -72]), R("m", 2, 3, "tertiary", [160, 0, -72], [160, 0, 72]), R("s", 3, 4, "tertiary", [160, 0, 72], [160, 0, 300]),
                R("ring", 2, 3, "service", [160, 0, -72], [-60, 0, -72], [-72, 0, -60], [-72, 0, 60], [-60, 0, 72], [160, 0, 72])];
            var big = House("w5", 0, 0, 126, 92, 90); var small = House("w6", side * 100, -100, 12, 10);
            Junctions.Reset(); Junctions.Stations = []; Junctions.GarageBuildings = [big, small]; Junctions.CarParkAreas = [Lot(side * 55, side * 145, -60, 60)];
            var site = DepotSite(-85, 85, -85, 85, (0, 0)); site.Gated = true; site.Landuse = "retail"; site.Tags = new() { ["shop"] = "furniture" };
            site.Named = [new() { Name = "Möbel Huber", Source = "building", Tags = new() { ["shop"] = "furniture" } }]; Junctions.CompanySites = [site];
            var w = new List<string>();
            int n = Junctions.PrepareDepots(roads, path => path.Contains("ika_01_de") ? StorePpd() : DepotPpdOf(path), null, w);
            Check(n == 1 && Junctions.DepotPlans.Single().Def is { Kind: "furniture", Entrance: 2 or 1 or 0 }, string.Join(" | ", w));
            var d = Junctions.DepotPlans.Single();
            float front = side > 0 ? d.Zone.Max(v => v.X) : -d.Zone.Min(v => v.X), back = side > 0 ? d.Zone.Min(v => v.X) : -d.Zone.Max(v => v.X);
            Check(front is > 43 and < 49 && MathF.Abs(front - back - 68.4f) < 0.1f && MathF.Abs(d.Zone.Average(v => v.Y)) < 4, $"Laden nicht vorn am Gebäude: {back:0.0}…{front:0.0}");
            Check(d.Replaced.Count == 1 && Junctions.GarageBuildings.Count == 1 && Junctions.GarageBuildings[0] == small, "ersetztes Gebäude nicht entfernt");
            // die Umfahrung bleibt ganz, an ihr eine Einmündung; die Zufahrt endet am Tor und ist nirgends enger als ein Lkw kurvt
            Check(d.Access is { } acc && roads.Contains(acc) && acc.End!.OsmNode == d.Node && Bend(acc.Points) > 11, "Zufahrt");
            var parts = roads.Where(r => r.Id.StartsWith("ring")).ToList();
            Check(parts.Count == 2 && Math.Abs(parts.Sum(Interchanges.ArcLengthOf) - 594) < 6 && parts.All(r => new[] { r.Start, r.End }.Any(e => e!.OsmNode == d.Access!.Start!.OsmNode)), $"Umfahrung: {string.Join(", ", parts.Select(r => $"{r.Id} {Interchanges.ArcLengthOf(r):0}"))}");
            Check(d.Zone.All(v => parts.Concat([roads[0]]).SelectMany(r => r.Points.Zip(r.Points.Skip(1))).All(q => { Vector2 a = new((float)q.First[0], (float)q.First[2]), b = new((float)q.Second[0], (float)q.Second[2]), e = b - a;
                return Vector2.Distance(v, a + e * Math.Clamp(Vector2.Dot(v - a, e) / e.LengthSquared(), 0, 1)) >= Junctions.DepotRoadClear - 0.1f; })), "Depot zu nah an der Straße");
        }

        // Gießerei: nur 15 m Straße hinein bis zur ersten Gabelung auf dem Grundstück. Sie geht zum Tor weiter, die übrigen Wege entfallen
        {
            RoadEntry R(string id, long a, long b, string hw, params double[][] pts) { var r = MakeRoad(id, pts, MakeRun(0, pts.Length - 1, hw, "connector")); r.Start = TNode(a); r.End = TNode(b); return r; }
            List<RoadEntry> roads = [R("n", 1, 2, "tertiary", [0, 0, -300], [0, 0, 0]), R("s", 2, 3, "tertiary", [0, 0, 0], [0, 0, 300]), R("in", 2, 4, "service", [0, 0, 0], [-15, 0, 0]),
                R("hof", 4, 5, "service", [-15, 0, 0], [-75, 0, 2]), R("quer", 4, 6, "service", [-15, 0, 0], [-15, 0, 20])];
            Junctions.Reset(); Junctions.Stations = []; Junctions.CarParkAreas = []; Junctions.GarageBuildings = [House("w7/0", -98, 13, 67, 60), House("w7/1", -56, 18, 28, 18)];
            var site = DepotSite(-150, -8, -60, 100, (-98, 13), "Huber Guss"); site.Gated = true; site.Landuse = "industrial"; Junctions.CompanySites = [site];
            var w = new List<string>();
            var fab = BoxPpd(-108, -42, -13.1f, 49.3f, (new(-28.1f, 0, 48.7f), -Vector3.UnitZ), (new(-28.1f, 0, -42), Vector3.UnitZ), (new(-13.1f, 0, -27), -Vector3.UnitX), (new(-13.1f, 0, 33), -Vector3.UnitX));
            int n = Junctions.PrepareDepots(roads, path => path.Contains("light_factory") ? fab : DepotPpdOf(path), null, w);
            var d = Junctions.DepotPlans.SingleOrDefault();
            Check(n == 1 && d?.Def.Prefab.Unit == "at_0j008" && d.Replaced.Count == 2, string.Join(" | ", w));
            Check(d!.Access!.Id == "in" && d.Access.End!.OsmNode == d.Node && Interchanges.ArcLengthOf(d.Access) >= Junctions.DepotAccess - 0.5 && roads.Count == 3, $"Zufahrt {d.Access.Id}: {Interchanges.ArcLengthOf(d.Access):0} m, {string.Join(",", roads.Select(r => r.Id))}");
            Check(d.Side.X < -0.99f && Vector2.Distance(new((float)d.Access.Points[^1][0], (float)d.Access.Points[^1][2]), d.Zone.MinBy(v => Vector2.Distance(v, new((float)d.Access.Points[^1][0], (float)d.Access.Points[^1][2])))) < 20, "nicht mit dem Tor zur Straße");
        }
    }
    finally { Junctions.CompanySites = []; Junctions.DepotPlans.Clear(); Junctions.GarageBuildings = []; Junctions.CarParkAreas = []; }
}

static void SunkenYard()
{
    var def = Junctions.DepotCatalog.First(d => d.Kind == "furniture"); var ground = def.Ground!;
    Check(ground(new(-100, 0)) is > -1.1f and < -1 && ground(new(-100, -80)) == 0 && ground(new(-100, -51)) is > -0.7f and < -0.3f && ground(new(-52, 0)) == 0 && ground(new(-94, 28)) < -1 && ground(new(-105, 29)) > -0.1f, "Hof des Möbelhauses");
    var hall = Junctions.DepotCatalog.First(d => d.Prefab.Unit == "at_0j004").Ground!;
    Check(hall(new(-45, 5)) is > -1.1f and < -1 && hall(new(-60, 5)) == 0 && hall(new(-45, 30)) == 0, "Rampe am Lager");
    PrefabFootprint.Reset();
    try
    {
        var ppd = StorePpd(); var map = new Map(); var pf = Prefab.Add(map, new Vector3(300, 50, 400), "at_0j00e", ppd); PrefabFootprint.Register(pf, ppd);
        var zone = PrefabFootprint.ToWorld(pf, ppd, [new(-119.4f, -90.5f), new(-51, -90.5f), new(-51, 29.5f), new(-119.4f, 29.5f)])!;
        PrefabFootprint.RegisterArea(pf, zone, ground);
        float At(float x, float z) { var q = PrefabFootprint.ToWorld(pf, ppd, [new(x, z)])![0]; return PrefabFootprint.Pocket(map, q.X, q.Y); }
        float gate = pf.Nodes.Average(n => n.Position.Y);
        Check(MathF.Abs(At(-100, 0) - (gate - 1.02f - PrefabFootprint.JunctionDrop)) < 0.01f && float.IsPositiveInfinity(At(-100, -80)) && float.IsPositiveInfinity(At(-125, 0)) && float.IsPositiveInfinity(At(-50.5f, 0)), $"{At(-100, 0)} {At(-100, -80)} {At(-125, 0)}");
        Check(At(-120, 0) < gate - 1, "am Fuß der Mauer steht Gras");
        map.Delete(pf);
        Check(float.IsPositiveInfinity(PrefabFootprint.Pocket(map, 300, 400)), "Prefab gelöscht, Mulde geblieben");
    }
    finally { PrefabFootprint.Reset(); TerrainFill.FineAreas.Clear(); }
}

static void KerbBay()
{
    var cfg = MappingConfig.Load(ShippedMapping());
    RoadEntry Street(string id, params double[][] pts) => MakeRoad(id, pts, new RunEntry { From = 0, To = pts.Length - 1, Highway = "tertiary", Role = "core", Lanes = 2, Width = 6 });
    Dictionary<RoadEntry, ResolvedStyle[]> Styles(params RoadEntry[] l) => l.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(_ => cfg.Resolve(r.Runs[0])).ToArray());
    CarParkEntry Lot(long id, string? parking, int side, double near, double far, double z0, double z1) =>
        new() { OsmWay = id, Surface = "paving_stones", Parking = parking, Points = [.. new[] { (near, z0), (far, z0 + 2), (far, z1 - 2), (near, z1), (near, z0) }.Select(q => new[] { side * q.Item1, q.Item2 })] };
    // Abstand von der Straßenmitte x bei der Höhe z: kleinster und größter
    static (double Near, double Far) At(CarParkEntry p, int side, double z, double x = 0)
    {
        var hits = p.Points.Zip(p.Points.Skip(1)).Where(e => (e.First[1] - z) * (e.Second[1] - z) < 0).Select(e => side * (e.First[0] + (e.Second[0] - e.First[0]) * (z - e.First[1]) / (e.Second[1] - e.First[1]) - x)).ToList();
        return (hits.Min(), hits.Max());
    }
    foreach (int side in new[] { 1, -1 })
    {
        // Straße nach Süden, 10 m breit gebaut; in OSM beginnt die Bucht 3,2 m neben ihrer Mitte (Straße 6 m) und ist 2,5 m tief. Bei z = 0 fällt die Straße ab
        var road = Street("s", [0, 100, -100], [0, 100, 0], [0, 94, 100]); var styles = Styles(road);
        var (l, r) = TerrainClearance.Paved(styles[road][0]); float edge = side > 0 ? r : l;
        var bay = Lot(1, "street_side", side, 3.2, 5.7, -20, 20); var apart = Lot(2, null, side, edge + 2, edge + 4.5, 40, 80); var field = Lot(3, "street_side", side, 3.2, 9.2, -80, -40); double[][] was = [.. apart.Points], wide = [.. field.Points];
        Check(CarParks.KerbBays([bay, apart, field], [road], styles) == 1 && apart.Points.SequenceEqual(was) && field.Points.SequenceEqual(wide), "nur die Bucht am Rand rückt");
        Check(At(bay, side, 1) is var (n, f) && n < edge && n > edge - 0.6 && Math.Abs(f - edge - 2.5) < 0.1, $"Bucht {At(bay, side, 1)}, Rand {edge:0.0}");
        // sie endet mit der Straße; eine Straße, die sie kreuzt, zählt nicht
        var past = Lot(5, "on_kerb", side, 3.2, 5.7, 40, 160); var cross = Street("q", [-40, 100, 70], [40, 100, 70]); Check(CarParks.KerbBays([past], [road, cross], Styles(road, cross)) == 1 && past.Points.Max(q => q[1]) is > 98 and < 103 && Math.Abs(At(past, side, 70).Far - edge - 2.5) < 0.1, $"Ende bei {past.Points.Max(q => q[1]):0.0}");
        apart.Parking = "layby"; Check(CarParks.KerbBays([apart], [road], styles) == 1 && Math.Abs(At(apart, side, 60).Far - edge - 2.5) < 0.1, $"Parkbucht mit Abstand zur Straße: {At(apart, side, 60)}");
        // hinter einer Kreuzung läuft die Straße 3 m neben ihrer Linie: die Bucht folgt ihr im Bogen; an der Kreuzung selbst der durchgehenden Fahrbahn des Prefabs
        var bend = Street("b", [0, 100, 12], [0.6 * side, 100, 22], [2 * side, 100, 34], [2.8 * side, 100, 46], [3 * side, 100, 58], [3 * side, 100, 100]); var before = Street("a", [0, 100, -100], [0, 100, -12]); var both = Styles(bend, before);
        var tee = new Junctions.Plan { OsmNode = 5, Anchor = new(0, 100, 0), Def = Junctions.TR1, Arms = [new(before, new(0, -1)), new(bend, new(0, 1))], NodeOf = [Junctions.TR1.Through[0], Junctions.TR1.Through[1]], NodePos = [.. Enumerable.Range(0, 3).Select(k => new Vector3(k == Junctions.TR1.Side[0] ? -18 : 0, 100, k == Junctions.TR1.Through[0] ? -12 : k == Junctions.TR1.Through[1] ? 12 : 0))] };
        var curved = Lot(4, "street_side", side, 3.2, 5.7, -30, 60); Check(CarParks.KerbBays([curved], [bend, before], both, [tee]) == 1, "Bucht im Bogen");
        foreach (var (z, x) in new[] { (-25.0, 0.0), (0, 0), (22, 0.6), (34, 2), (46, 2.8), (56, 3) })
            Check(At(curved, side, z, side * x) is var (cn, cf) && cn < edge && cn > edge - 0.8 && Math.Abs(cf - edge - 2.5) < 0.35, $"bei {z} m {At(curved, side, z, side * x)}, Rand {edge:0.0}");
        try
        {
            Junctions.DepotPlans.Clear(); Junctions.DepotZones.Clear(); Junctions.ParkRowZones.Clear(); Junctions.ParkRowItems.Clear(); Yards.Flats.Clear(); CarParks.Placed.Clear();
            // auf einem 2,5 m tiefen Streifen auch dann keine Querreihen, wenn dahinter Platz wäre; Gelände wie die Straße
            CarParks.KerbBays([bay], [road], styles);
            var grid = new TerrainGridEntry { Origin = [-300.5, -300], Cell = 5, Nx = 121, Nz = 121, Heights = [.. Enumerable.Range(0, 121 * 121).Select(k => 100 - 0.06f * MathF.Max(0, k / 121 * 5 - 300))] }; var map = new Map(); var w = new List<string>();
            CarParks.Plan(map, new IntermediateFile { TerrainGrid = grid, CarParks = [bay] }, [road], styles, w);
            var cars = map.MapItems.Values.OfType<Hookup>().Where(h => h.Name == CarParks.CarPool).ToList();
            Check(cars.Count >= 5 && !map.MapItems.Values.OfType<Curve>().Any(), $"{cars.Count} Autos ({string.Join(" | ", w)})");
            foreach (var h in cars)
            {
                var fw = Vector3.Transform(-Vector3.UnitZ, h.Node.Rotation); var p = h.Node.Position;
                // Rechtsverkehr: östlich der Straße nach Norden; so hoch wie die Straße daneben, auch hinter dem Knick
                Check(fw.Z * side < -0.98f && side * p.X - CarParks.KerbCarW / 2 > edge - 0.1f && side * p.X < edge + 2.5f, $"Auto bei {p}, Blick {fw}");
                Check(MathF.Abs(p.Y + TerrainFill.FillDrop - (100 - 0.06f * MathF.Max(0, p.Z))) < 0.1f, $"Auto bei z = {p.Z:0.0} auf {p.Y:0.00}");
            }
            Check(cars.Select(h => h.Node.Position.Z).Order().ToList() is var zs && zs.Zip(zs.Skip(1)).All(q => q.Second - q.First >= CarParks.KerbSlot - 0.1f), "Autos zu dicht");
            Check(CarParks.InBay(new(side * (edge + 1), 0)) && !CarParks.InBay(new(side * (edge + 3), 0)) && !CarParks.InBay(new(-side * (edge + 1), 0)), "Umriss der Bucht");
        }
        finally { Junctions.DepotZones.Clear(); Junctions.ParkRowZones.Clear(); Junctions.ParkRowItems.Clear(); Yards.Flats.Clear(); TerrainFill.FineAreas.Clear(); ParkEdges.Shapes.Clear(); CarParks.KerbBays([], [], []); }
    }
}

static void WayToPlatform()
{
    var cfg = MappingConfig.Load(ShippedMapping()); var spec = cfg.Platforms!;
    // Gleis nach Süden bei x = 0 (gebaut neben seiner Linie), Bahnsteig östlich daneben, z 50 bis 150; Boden wie das Gleis auf 10 m
    var rail = MakeRoad("g", [.. Enumerable.Range(0, 21).Select(k => new[] { 0.0, 10, k * 10 })], new RunEntry { From = 0, To = 20, Highway = MapWriter.RailClass, Role = "rail", Lanes = 1 }); rail.Role = "rail";
    float mid = cfg.Resolve(rail.Runs[0]).ModelCenter * -1; double E(double off) => mid + off;       // östlich = links der Richtung nach Süden
    var plat = new PlatformEntry { Osm = "w1", Height = 0.55, Ring = [[E(1.8), 50], [E(4.8), 50], [E(4.8), 150], [E(1.8), 150]] };
    RoadEntry Way(string id, EndInfo? start, EndInfo? end, params double[][] pts) { var r = MakeRoad(id, pts, MakeRun(0, pts.Length - 1, "footway", "visible")); r.Start = start; r.End = end; return r; }
    // von Norden an sein Ende (mit einem Stützpunkt dicht davor), von Osten an die Rückseite, einer daneben vorbei, einer an einem Knoten mit anderen
    var front = Way("a", TNode(1), TNode(2), [E(4), 10, 10], [E(4.6), 10, 49], [E(3.6), 10, 50]); var side = Way("b", TNode(3), TNode(4), [E(4.8), 10, 100], [E(24), 10, 100]);
    var past = Way("c", TNode(5), TNode(6), [E(40), 10, 20], [E(40), 10, 180]); var joined = Way("d", TNode(7), TNode(8), [E(30), 10, 120], [E(4.9), 10, 120]); var next = Way("e", TNode(8), TNode(9), [E(4.9), 10, 120], [E(4.9), 10, 40]);
    List<RoadEntry> roads = [rail, front, side, past, joined, next]; var styles = roads.ToDictionary(r => r, r => Enumerable.Range(0, r.Points.Count - 1).Select(_ => cfg.Resolve(r.Runs[0])).ToArray());
    Check(Platforms.Reach([plat], spec, roads, styles) == 2 && Platforms.Slabs.Count == 0, "zwei Wege enden am Bahnsteig");
    float top = 10 + spec.RailTop + 0.55f;
    foreach (var (r, atStart) in new[] { (front, false), (side, true) })
    {
        var p = atStart ? r.Points : [.. Enumerable.Reverse(r.Points)]; float along = 0; bool done = false;
        Check(Math.Abs(p[0][1] - (top - Platforms.AccessSink)) < 0.02 && p[^1][1] == 10 && styles[r].Length == r.Points.Count - 1 && r.Runs[0].To == r.Points.Count - 1, $"{r.Id}: {string.Join(" ", p.Select(q => $"({q[0]:0.0},{q[1]:0.00},{q[2]:0.0})"))}");
        for (int k = 0; k + 1 < p.Count; k++)
        {
            float l = MathF.Sqrt((float)(Math.Pow(p[k + 1][0] - p[k][0], 2) + Math.Pow(p[k + 1][2] - p[k][2], 2))), fall = (float)(p[k][1] - p[k + 1][1]) / l; along += l;
            Check(fall is >= -0.001f and <= 0.085f && !(done && fall > 0.001f), $"{r.Id}: Gefälle {fall:P0} bei {along:0} m"); if (fall < 0.001f) done = true;
        }
    }
    Check(Math.Abs(front.Points[^1][0] - (mid + spec.Gap + 1.5)) < 0.1 && front.Points[^1][2] is > 50.2 and < 51.6 && front.Points.Count == 3, $"von vorn auf seine Mitte: {front.Points[^1][0] - mid:0.00} / {front.Points[^1][2]:0.0}, {front.Points.Count} Punkte");
    Check(Math.Abs(side.Points[0][0] - (mid + spec.Gap + 3 - Platforms.AccessIn)) < 0.1 && Math.Abs(side.Points[0][2] - 100) < 0.6, $"an die Rückseite: {side.Points[0][0] - mid:0.00}");
    Check(past.Points.All(q => q[1] == 10) && joined.Points.All(q => q[1] == 10) && next.Points.All(q => q[1] == 10), "andere Wege verändert");
    // an der Einmündung einer Straße bleibt er auch, wenn er nur 9 m lang ist; ein anderer so kurzer macht dem Prefab Platz
    foreach (bool leads in new[] { true, false })
    {
        List<RoadEntry> l = [TwoWay("n", "residential", 1, 2, null, (0, -60), (0, 0)), TwoWay("s", "residential", 2, 3, null, (0, 0), (0, 60)), TwoWay("y", "service", 2, 4, null, (0, 0), (-60, 0)), TwoWay("f", "footway", 2, 5, null, (0, 0), (9, 0))];
        Platforms.MarkWays(leads ? [new() { Osm = "w2", Ring = [[9, -5], [12, -5], [12, 40], [9, 40]] }] : [], l); Junctions.DetachMinorWays(l, _ => 2.5f, []);
        Check(l.Count == (leads ? 4 : 3) && (!leads || l.Single(r => r.Id == "f") is { Start.Kind: "trimmed" } f && f.Points[0][0] is > 2 and < 7 && f.Points[^1][0] == 9), $"Fußweg von der Einmündung: {string.Join(", ", l.Select(r => $"{r.Id} {LenOf(r):0.0} m"))}");
    }
    Platforms.MarkWays([], []); Junctions.Detached.Clear();
}
