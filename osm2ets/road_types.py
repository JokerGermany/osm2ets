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
    divider: float = 0.0                # Lage der Grenze zwischen beiden Richtungen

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
    "narrow": RoadType("ger4", 2.4, 2.4, **_SINGLE, variant="no_lanes"),
    "gravel": RoadType("blke27", 2.4, 2.4, **_SINGLE, kind="gravel", corner=6, surface="1_blke", variant="no_lanes", shoulder="blke_sh_dirt"),
    "earth": RoadType("ger37", 2.4, 2.4, **_SINGLE, kind="earth", corner=6, variant="default", shoulder="ger_sh_dirt"),
    "path": RoadType("un11_sw", 1.5, 1.5, (), kind="path", surface="asph_new_01", variant="no_lines", shoulder="un_sh_15", deck="narrow"),
    # „narrow way walkers“: je Seite 0,4 m und 0,2 m Rand, Belag 32 = Erde
    "trail": RoadType("look29", 0.4, 0.4, (), kind="trail", surface="", shoulder="", rim=0.2, material="32", deck="narrow"),
}
TYPES["one_lane"] = RoadType(**{**TYPES["ramp"].__dict__, "template": "ger2a"})      # wie die Rampe, mit langsamerem Verkehr

WIDE, MOST = 4.75, 12    # Breite eines Fahrstreifens mehrspuriger Straßen mit Gegenverkehr; höchstens so viele je Richtung (in OSM mehr nur durch Tippfehler)
_NUMBER = ("", "one", "two", *map(str, range(3, MOST + 1)))


def _both(ahead: int, back: int, middle: int, template: str = "") -> RoadType:
    """Mehr als zwei Spuren mit Gegenverkehr, gemessen an den Knoten der Kreuzungen mit „1 plus 2“ und „2 no offset“: Die Linie der Vorlage liegt
    zwischen den Richtungen. Ohne Vorlage liegen die Spuren in der Mitte ihres Streifens. ``middle``: So viele Spuren (Linksabbieger) liegen zwischen den
    durchgehenden beider Richtungen, die der Gegenrichtung zählen negativ. Ihre Mitte liegt auf der OSM-Linie, die durchgehenden bleiben daneben in ihrer
    Flucht, auch wo ihnen hinter einer Kreuzung die Linksabbieger der anderen Richtung gegenüberliegen. Zwischen den Richtungen liegt wie auf der Vorlage
    eine durchgezogene Linie."""
    shift = WIDE * middle / 2                # so weit links der OSM-Linie liegt die Grenze zwischen den Richtungen

    def centres(n):
        return tuple(4.5 * i + 2.25 if template else WIDE * (i + 0.5) for i in range(n))
    lines = ((0.0, 0.15, SOLID), *((WIDE * i, 0.15, LANE) for i in range(1, ahead)), *((-WIDE * i, 0.15, LANE) for i in range(1, back)),
             (0.2 - WIDE * back, 0.3, SOLID), (WIDE * ahead - 0.2, 0.3, SOLID))
    return RoadType(template, WIDE * back + shift, WIDE * ahead - shift, tuple(x - shift for x in centres(ahead)), tuple(-x - shift for x in centres(back)),
                    centre=shift if template else 0.0, corner=12, variant="default", lines=tuple((x - shift, w, d) for x, w, d in lines), divider=-shift)


def _oneway(through: int, extra: int, shift: float = 0.0) -> RoadType:
    """Einbahnstraße wie „two_lanes“ mit beliebig vielen Spuren, ``extra`` davon rechts neben den durchgehenden. ``shift``: Alles liegt so weit links der Linie."""
    left, n = 2.25 * through + 0.25, through + extra
    right = left + 4.5 * extra
    lines = (*((4.5 * i - 2.25 * through, 0.15, LANE) for i in range(1, n)), (0.2 - left, 0.3, SOLID), (right - 0.2, 0.3, SOLID))
    return RoadType("", left + shift, right - shift, tuple(4.5 * i - 2.25 * (through - 1) - shift for i in range(n)), corner=12, variant="default",
                    lines=tuple((x - shift, w, d) for x, w, d in lines))


# nach Spuren in und gegen die Richtung des Wegs und denen in der Mitte (_both); die Namen nennen wie die Vorlagen zuerst die linken. Ohne Zusatz liegt
# die OSM-Linie in der Mitte der Fahrbahn
BOTH = {(a, b, m): f"{_NUMBER[b]}_{_NUMBER[a]}" + (f"_m{m}" if m != a - b else "")
        for a in range(1, MOST + 1) for b in range(1, MOST + 1) if a + b > 2 for m in range(1 - b, a)}
_TEMPLATES = {(2, 1): "ger25", (1, 2): "ger24", (2, 2): "ger29"}
# Sie bestehen ganz aus eigenen Prefabs, auch wo das Spiel eine Vorlage hat: Zwischen Kreuzungen blieben davon nur kurze Stücke mit anderer Mittellinie und
# anderem Rand. Die Vorlagen dienen als Ersatz (NEAREST)
TYPES.update({name: _both(*n) for n, name in BOTH.items()})
GER = {n: name + "_ger" for n, name in BOTH.items() if n[:2] in _TEMPLATES}
TYPES.update({name: _both(*n, _TEMPLATES[n[:2]]) for n, name in GER.items()})
MANY = frozenset([*BOTH.values(), *GER.values()])
ONEWAY = {(n, k): f"oneway{n}" + (f"x{k}" if k else "") for n in range(1, MOST + 1) for k in range(5) if n > 2 or k}
TYPES.update({name: _oneway(*n) for n, name in ONEWAY.items()})
# mit Abbiegespuren (roads._aligned): nach Spuren und halben Spurbreiten, um die ihre Mitte links der Linie liegt
SIDEWAYS = {(n, k): f"oneway{n}_{'l' if k > 0 else 'r'}{abs(k)}" for n in range(3, MOST + 1) for k in range(2 - n, n - 1) if k}
TYPES.update({name: _oneway(n, 0, 2.25 * k) for (n, k), name in SIDEWAYS.items()})
# durchgehende Spuren und Ein- oder Ausfädelspuren rechts davon
MOTORWAY = {(n, k): f"motorway{n}" + ("" if not k else "x" if k == 1 else f"x{k}") for n in range(2, MOST + 1) for k in range(5)}
TYPES.update({name: _motorway(*n, "", 0.0) for n, name in MOTORWAY.items() if name not in TYPES})
MIRROR = {name: names[b, a, -m] for names in (BOTH, GER) for (a, b, m), name in names.items()}                 # dieselbe Straße in Gegenrichtung
# Ohne Vorlage bestehen Straßen ganz aus Kreuzungen (junctions.py), auf Brücken und in Tunneln siehe spans.py. Bleibt doch ein Stück übrig: die ähnlichste mit Vorlage
NEAREST = {**{name: GER[min(a, 2), min(b, 2), min(max(m, 1 - min(b, 2)), min(a, 2) - 1)] for (a, b, m), name in BOTH.items()}, **{name: "two_lanes" for name in (*ONEWAY.values(), *SIDEWAYS.values())},
           **{name: MOTORWAY[min(n, 3), min(k, 1)] for (n, k), name in MOTORWAY.items()}}

CLASSIFIED = ("trunk", "primary", "secondary", "tertiary")
FOOTWAYS = ("pedestrian", "cycleway", "footway", "path", "bridleway", "steps")


def type_of(highway: str, lanes: int, oneway: bool, paved: bool = True, ground: bool = False, extra: int = 0) -> str:
    """Autobahnen nach der Zahl durchgehender Spuren, Bundes-, Staats- und Kreisstraßen und Rampen als Landstraße, in einer Richtung mit beliebig
    vielen Spuren, alles darunter schmal; mehrere Spuren mit Gegenverkehr stehen in ``BOTH``."""
    if highway == "motorway":
        return MOTORWAY[min(max(lanes, 2), MOST), min(extra, 4)]
    if highway in CLASSIFIED or highway.endswith("_link"):
        return "country" if not oneway else ONEWAY[min(lanes, MOST), min(extra, 4)] if lanes > 2 or extra else "two_lanes" if lanes == 2 else "ramp" if highway == "motorway_link" else "one_lane"
    if highway in FOOTWAYS:
        return "path" if paved else "trail"
    return "narrow" if paved else "earth" if ground else "gravel"


def table(used=()) -> dict:
    """Für den Writer: Vorlage mit Lage der Mitte und der Ränder ab der Vorlagenlinie; Typen ohne Vorlage nur, wenn sie vorkommen (``used``)."""
    return {name: {"template": t.template, "centre": t.centre, "left": round(t.left - t.centre, 3), "right": round(t.right + t.centre, 3),
                   "surface": t.surface, "variant": t.variant, "shoulder": t.shoulder, "rim": t.rim, "material": t.material, "deck": t.deck}
            for name, t in TYPES.items() if t.template or name in used}
