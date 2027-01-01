# SPDX-License-Identifier: GPL-3.0-or-later
"""Straßentypen: die Vorlagen des Spiels mit ihrem Querschnitt. Nur hier stehen Breiten, Spuren und Linien; der Writer bekommt
sie mit dem Zwischenformat (``road_types``).

Alle Maße in Spielmetern ab der Mitte der durchgehenden Spuren, auf der die OSM-Linie liegt, in Fahrtrichtung rechts positiv.
Gemessen (ETS2 1.61) an den Knoten der deutschen Kreuzungsmodelle: Spuren von 4,5 m, Rand und Linien der Fahrbahn; ger4 und
blke27 ±2,4, Erdweg, Fuß- und Radweg aus ihren Vorlagen.
"""
from __future__ import annotations

from dataclasses import dataclass

SOLID = (0.0, 0.0)
LANE = (5.0, 10.0)           # Leitlinie zwischen zwei Spuren derselben Richtung (Strich, Lücke)
EXIT = (4.0, 3.5)            # breite Leitlinie neben einer Ein- oder Ausfädelspur
WARN = (4.0, 2.0)            # Warnlinie in der Mitte, wie vor Kreuzungen üblich


@dataclass(frozen=True)
class RoadType:
    template: str                       # road_look
    left: float                         # Ränder der Fahrbahn links und rechts der Mitte (beide positiv)
    right: float
    lanes: tuple                        # Mitten der Spuren in Fahrtrichtung, von links nach rechts
    back: tuple = ()                    # Mitten der Gegenspuren, von rechts nach links
    centre: float = 0.0                 # Lage der Mitte rechts der Vorlagenlinie
    kind: str = "asphalt"               # asphalt, gravel, earth, path oder trail
    corner: float = 8.0                 # Halbmesser der Ecken an Kreuzungen
    lines: tuple = ()                   # Linien: Lage, Breite, (Strich, Lücke)
    surface: str = "ger_1"              # Aussehen, Variante (Markierung) und Bankett der Vorlage
    variant: str = ""
    shoulder: str = "ger_sh_15"
    rim: float = 1.0                    # Breite des Banketts
    material: str = ""                  # Belag einer Vorlage alter Bauart (road_material.sii)
    deck: str = ""                      # Straßentyp auf Brücken, wenn die Vorlage keinen Überbau hat

    @property
    def drive(self) -> bool:
        """Für Fahrzeuge befestigt: Nur solche Straßen treffen sich in Kreuzungen."""
        return self.kind in ("asphalt", "gravel", "earth")

    @property
    def half(self) -> float:
        """Abstand des äußeren Bankettrands von der Mitte, auf der breiteren Seite."""
        return max(self.left, self.right) + self.rim


def _motorway(through: int, extra: int, template: str, centre: float) -> RoadType:
    edge = through * 2.25
    lanes = tuple(4.5 * i - edge + 2.25 for i in range(through + extra))
    lines = ((-edge + 0.2, 0.3, SOLID), *((4.5 * i - edge, 0.15, LANE) for i in range(1, through)),
             *((edge + 4.5 * i, 0.3, EXIT) for i in range(extra)), (edge + 4.5 * extra, 0.3, SOLID))
    return RoadType(template, edge, edge + 4.5 * extra + 3.5, lanes, centre=centre, corner=12, lines=lines)


_SINGLE = {"lanes": (1.25,), "back": (-1.25,)}
TYPES = {
    "motorway2": _motorway(2, 0, "ger13", 0.0),
    "motorway3": _motorway(3, 0, "ger16", -2.25),
    # mit einer Ein- oder Ausfädelspur rechts
    "motorway2x": _motorway(2, 1, "ger17", -4.5),
    "motorway3x": _motorway(3, 1, "ger18", -2.25),
    "ramp": RoadType("ger2", 3.25, 4.75, (0.0,), centre=-2.25, corner=12, lines=((-2.25, 0.3, SOLID), (2.35, 0.3, SOLID)), variant="it_lin"),
    "country": RoadType("ger1", 5.25, 5.25, (2.25,), (-2.25,), corner=12, lines=((0.0, 0.15, WARN), (-4.57, 0.3, SOLID), (4.57, 0.3, SOLID)),
                        variant="broken_de"),
    "two_lanes": RoadType("ger9", 4.75, 4.75, (-2.25, 2.25), corner=12, lines=((0.0, 0.15, LANE), (-4.55, 0.3, SOLID), (4.55, 0.3, SOLID)),
                          variant="default"),
    # drei und vier Spuren mit Gegenverkehr, gemessen an den Knoten der Kreuzungen mit „1 plus 2“ und „2 no offset“: Die Linie der Vorlage liegt
    # zwischen den Richtungen, zusätzliche Spuren kommen außen dazu
    "one_two": RoadType("ger25", 4.75, 9.5, (2.25, 6.75), (-2.25,), corner=12, variant="default",
                        lines=((0.0, 0.15, WARN), (4.75, 0.15, LANE), (-4.55, 0.3, SOLID), (9.3, 0.3, SOLID))),
    "two_one": RoadType("ger24", 9.5, 4.75, (2.25,), (-2.25, -6.75), corner=12, variant="default",
                        lines=((0.0, 0.15, WARN), (-4.75, 0.15, LANE), (-9.3, 0.3, SOLID), (4.55, 0.3, SOLID))),
    "two_two": RoadType("ger29", 9.5, 9.5, (2.25, 6.75), (-2.25, -6.75), corner=12, variant="default",
                        lines=((0.0, 0.15, WARN), (4.75, 0.15, LANE), (-4.75, 0.15, LANE), (-9.3, 0.3, SOLID), (9.3, 0.3, SOLID))),
    "narrow": RoadType("ger4", 2.4, 2.4, **_SINGLE, variant="no_lanes"),
    "gravel": RoadType("blke27", 2.4, 2.4, **_SINGLE, kind="gravel", corner=6, surface="1_blke", variant="no_lanes", shoulder="blke_sh_dirt"),
    "earth": RoadType("ger37", 2.4, 2.4, **_SINGLE, kind="earth", corner=6, variant="default", shoulder="ger_sh_dirt"),
    "path": RoadType("un11_sw", 1.5, 1.5, (), kind="path", surface="asph_new_01", variant="no_lines", shoulder="un_sh_15", deck="narrow"),
    # „narrow way walkers“: je Seite 0,4 m und 0,2 m Rand, Belag 32 = Erde
    "trail": RoadType("look29", 0.4, 0.4, (), kind="trail", surface="", shoulder="", rim=0.2, material="32", deck="narrow"),
}
TYPES["one_lane"] = RoadType(**{**TYPES["ramp"].__dict__, "template": "ger2a"})      # wie die Rampe, mit langsamerem Verkehr

BOTH = {(2, 1): "one_two", (1, 2): "two_one", (2, 2): "two_two"}                  # nach Spuren in und gegen die Richtung des Wegs; die Vorlagen nennen zuerst die linken
MIRROR = {"one_two": "two_one", "two_one": "one_two"}                             # dieselbe Straße in Gegenrichtung

CLASSIFIED = ("trunk", "primary", "secondary", "tertiary")
FOOTWAYS = ("pedestrian", "cycleway", "footway", "path", "bridleway", "steps")


def type_of(highway: str, lanes: int, oneway: bool, paved: bool = True, ground: bool = False, extra: int = 0) -> str:
    """Autobahnen nach der Zahl durchgehender Spuren (mehr als drei hat keine deutsche Vorlage), Bundes-, Staats- und Kreisstraßen
    und Rampen als Landstraße, in einer Richtung mit einer oder zwei Spuren, alles darunter schmal."""
    if highway == "motorway":
        return ("motorway2" if lanes <= 2 else "motorway3") + ("x" if extra else "")
    if highway in CLASSIFIED or highway.endswith("_link"):
        return "country" if not oneway else "two_lanes" if lanes >= 2 else "ramp" if highway == "motorway_link" else "one_lane"
    if highway in FOOTWAYS:
        return "path" if paved else "trail"
    return "narrow" if paved else "earth" if ground else "gravel"


def table() -> dict:
    """Für den Writer: Vorlage mit Lage der Mitte und der Ränder ab der Vorlagenlinie."""
    return {name: {"template": t.template, "centre": t.centre, "left": round(t.left - t.centre, 3), "right": round(t.right + t.centre, 3),
                   "surface": t.surface, "variant": t.variant, "shoulder": t.shoulder, "rim": t.rim, "material": t.material, "deck": t.deck}
            for name, t in TYPES.items()}
