# SPDX-License-Identifier: GPL-3.0-or-later
"""Gebäude nahe der Strecke (building=*).

Nur Gebäude, die man von den befahrbaren Straßen der Karte (Kern, Rampen und Zufahrten) aus sieht: höchstens
``near_m`` daneben (Spielmeter), Kirchen bis ``landmark_m``. Je Gebäude kommen ins Zwischenformat:

* das kleinste umschließende Rechteck (Mitte, Länge, Breite, Richtung der Längsseite) – ETS2 kennt
  keine frei geformten Gebäude, der Writer setzt fertige SCS-Modelle darauf. Große Gebäude mit Winkel oder
  Innenhof kommen als mehrere Rechtecke (``split_shape``, ``osm`` = Gebäude/Teil);
* die Art (``kind``) aus ``building=*``, eigenen ``shop``/``amenity``-Tags, der umgebenden
  ``landuse``-Fläche und der Grundfläche (``building=yes`` sind in Deutschland die meisten);
* Höhe aus ``height`` oder ``building:levels`` (sonst nichts – dann gilt die Modellhöhe);
* die Richtung zur nächsten Straße (``street``, Einheitsvektor in x/z) – aus allen OSM-Straßen bis
  ``STREET_SEARCH_M``, nicht nur denen der Karte; der Writer dreht die Vorderseite des Modells dorthin.

Gewächshausflächen (``landuse=greenhouse_horticulture``) ohne erfasste Gebäude bekommen Reihen von
Gewächshäusern (``kind`` greenhouse, ``osm`` = Fläche/Reihe): entlang der Längsseite, ``GREENHOUSE_SPAN``
breit, ``GREENHOUSE_PATH`` Weg dazwischen und ``GREENHOUSE_MARGIN`` zum Rand; jede Reihe so lang, wie die
Fläche über ihre ganze Breite reicht.
"""
from __future__ import annotations

import logging
import math
import re

import numpy as np
import osmium

from .multipolygon import read_areas

log = logging.getLogger(__name__)

# Arten, auf die der Writer Modelle verteilt
KIND_BY_BUILDING = {
    **dict.fromkeys(("house", "detached", "semidetached_house", "bungalow", "farm", "presbytery",
                     "annexe", "terrace", "static_caravan", "cabin"), "house"),
    **dict.fromkeys(("apartments", "dormitory", "hotel", "barracks"), "apartments"),
    **dict.fromkeys(("garage", "garages"), "garage"),
    **dict.fromkeys(("shed", "hut", "allotment_house", "kiosk", "toilets", "service", "transformer_tower",
                     "tech_cab", "guardhouse", "bakehouse", "boathouse", "outbuilding", "beach_hut"), "shed"),
    **dict.fromkeys(("industrial", "warehouse", "manufacture", "factory", "hangar", "storage",
                     "quonset_hut", "parking"), "industrial"),
    **dict.fromkeys(("commercial", "office", "government", "civic", "public", "school", "college",
                     "university", "hospital", "kindergarten", "fire_station", "train_station",
                     "transportation", "museum", "sports_hall", "sports_centre", "riding_hall",
                     "pavilion", "military", "gatehouse"), "commercial"),
    **dict.fromkeys(("retail", "supermarket"), "retail"),
    **dict.fromkeys(("barn", "farm_auxiliary", "cowshed", "stable", "sty", "livestock", "conservatory"), "farm"),
    "greenhouse": "greenhouse",
    **dict.fromkeys(("church", "chapel", "cathedral", "religious", "monastery", "mosque", "synagogue",
                     "temple", "shrine", "kingdom_hall"), "church"),
    **dict.fromkeys(("silo", "storage_tank", "slurry_tank", "water_tower", "digester"), "silo"),
}
# Straßen, zu denen ein Gebäude seine Vorderseite dreht – auch solche, die nicht in der Karte sind.
# Nicht: Autobahnen und Kraftfahrstraßen (Häuser stehen nicht zur Autobahn hin), Einfahrten, Gassen und
# Parkplatzgassen (führen seitlich ans Haus).
STREET_KEYS = frozenset({"residential", "living_street", "unclassified", "tertiary", "secondary", "primary",
                         "service", "pedestrian", "road", "tertiary_link", "secondary_link", "primary_link"})
STREET_SKIP_SERVICE = frozenset({"driveway", "parking_aisle", "alley", "drive-through"})
STREET_SEARCH_M = 60.0     # Spielmeter um die Gebäudemitte
LANDUSE_KEYS = frozenset({"residential", "industrial", "commercial", "retail", "farmyard", "garages",
                          "religious", "military", "railway", "greenhouse_horticulture"})
#: Rollen der Straßen, auf denen man fährt (Sichtstücke und Gleise nicht)
DRIVEN = frozenset({"core", "link", "connector"})
#: Arten, deren Türme man von weitem sieht
LANDMARK_KINDS = frozenset({"church"})
# Gewächshausreihen in Gewächshausflächen ohne Gebäude (Echtmeter; Spannweite der SCS-Module 9,3 m)
GREENHOUSE_SPAN, GREENHOUSE_PATH, GREENHOUSE_MARGIN, GREENHOUSE_MIN_LENGTH = 9.4, 2.5, 1.5, 10.0
# kleiner: Gartengewächshaus – als Schuppen
GREENHOUSE_MIN_AREA = 60.0
# Gebäude dieser Arten ab so viel m² (Echtmeter), die ihr Rechteck höchstens zu diesem Anteil füllen, in Rechtecke zerlegen: höchstens
# SPLIT_PARTS Teile, mindestens SPLIT_SIDE m breit; jeder Schnitt muss mindestens SPLIT_GAIN der Grundfläche an leerem Rechteck sparen
SPLIT_KINDS = frozenset({"industrial", "commercial", "retail", "apartments"})
SPLIT_AREA, SPLIT_FILL, SPLIT_DONE, SPLIT_PARTS, SPLIT_SIDE, SPLIT_GAIN = 800.0, 0.88, 0.88, 4, 8.0, 0.06
# Kleinere Gebäude dieser Arten ab SPLIT_SMALL_AREA m² nur bei deutlichem Winkel (Füllung unter SPLIT_SMALL_FILL), in höchstens
# SPLIT_SMALL_PARTS Teile ab SPLIT_SMALL_SIDE m Breite: Ihr ganzes Rechteck läge sonst im Hof, über dem Nachbarhaus oder auf der Straße
SPLIT_SMALL_KINDS = SPLIT_KINDS | {"house", "shed", "farm"}
SPLIT_SMALL_AREA, SPLIT_SMALL_FILL, SPLIT_SMALL_PARTS, SPLIT_SMALL_SIDE, SPLIT_SMALL_GAIN = 90.0, 0.78, 3, 6.0, 0.12
# Überdeckung zweier Gebäude: ab so viel m² kürzen, höchstens um diesen Anteil einer Seite, übrig bleiben so viele Meter
# Supermärkte: Grundflächen (m) der SCS-Modelle shop_supermarket_01/02_de mit Toranbau und ohne, erlaubte Skalierung je Achse. Der Umriss
# wird als ein Rechteck gebaut, wenn es so viel vom Umriss deckt und so weit davon gefüllt ist; leere Fläche zählt nur zu MARKET_EMPTY,
# weil das Modell selbst nur 86 % seines Rechtecks füllt (Hof vor den Toren)
MARKET_SIZES, MARKET_SCALE = ((49.8, 55.9), (39.9, 55.9)), (0.8, 1.15)
MARKET_COVER, MARKET_FILL, MARKET_EMPTY = 0.75, 0.7, 0.4
# Autohäuser: Grundflächen (m) der Modelle car dealer 01 de, car dealer, cardealer1–3 mid (ihre Rechtecke sind fast voll)
DEALER_SIZES = ((35.3, 15.1), (39.1, 16.2), (54.9, 33.9), (55.2, 29.6), (37.0, 29.6), (27.5, 35.8))
# Grundstück eines Supermarkts (landuse=retail|commercial um ihn) bis so viele m um das Gebäude: befestigt
MARKET_SITE_M = 20.0
PART_AREA, PART_MAX, PART_SIDE = 2.0, 0.4, 3.5
TOILETS_MIN_AREA = 40.0


def kind_of(tags: dict, landuse: str | None, area: float, length: float = 0.0, width: float = 0.0) -> str:
    """Art eines Gebäudes. ``building=yes`` (und unbekannte Werte) nach eigenen Tags, der umgebenden
    landuse-Fläche, der Grundfläche (m²) und dem Rechteck (Länge, Breite in m: schmal und lang im
    Wohngebiet = Garagenzeile)."""
    b = tags.get("building", "yes")
    if (tags.get("amenity") == "toilets" or b == "toilets") and area >= TOILETS_MIN_AREA:
        return "toilets"             # WC-Haus (Rastplatz); kleiner: Schuppen
    if b in KIND_BY_BUILDING:
        k = KIND_BY_BUILDING[b]
        if k == "house" and b != "terrace" and area > 400:
            return "apartments"
        if k == "greenhouse" and area < GREENHOUSE_MIN_AREA:
            return "shed"
        return k
    if landuse == "greenhouse_horticulture":
        return "greenhouse" if area >= GREENHOUSE_MIN_AREA else "shed"
    if tags.get("shop") or tags.get("amenity") in ("marketplace", "fuel"):
        return "retail" if area >= 40 else "shed"
    if tags.get("amenity") == "place_of_worship":
        return "church"
    if tags.get("amenity") or tags.get("office"):
        return "commercial" if area >= 40 else "shed"
    if b == "residential" or landuse in ("residential", "garages", None):
        if area < 15:
            return "shed"
        if landuse == "garages" or area < 40 or (0 < width < 7 and length >= 2.5 * width):
            return "garage"
        if landuse is None and area > 400:
            return "industrial"      # große Halle im Freien (Scheune, Lager)
        return "house" if area < 300 else "apartments"
    if landuse == "farmyard":
        return "shed" if area < 30 else "house" if area < 180 else "farm"
    if landuse in ("industrial", "railway", "military"):
        return "shed" if area < 50 else "industrial"
    if landuse == "commercial":
        return "shed" if area < 50 else "retail" if area > 2000 else "commercial"
    if landuse == "retail":
        return "shed" if area < 50 else "retail"
    if landuse == "religious":
        return "church" if area > 150 else "house"
    return "house"


def parse_height(tags: dict) -> tuple[float | None, float | None]:
    """(Höhe in m aus height, Stockwerke aus building:levels) – je None, wenn nicht lesbar."""
    def num(v):
        if v is None:
            return None
        m = re.match(r"^\s*([0-9]+(?:[.,][0-9]+)?)\s*(m)?\s*$", str(v))
        return float(m.group(1).replace(",", ".")) if m else None
    h = num(tags.get("height"))
    lv = num(tags.get("building:levels"))
    return (h if h and 1.5 <= h <= 300 else None), (lv if lv and 0 < lv <= 80 else None)


def min_rect(xy: np.ndarray) -> tuple[float, float, float, float, float]:
    """Kleinstes umschließendes Rechteck: (Mitte x, Mitte y, Länge, Breite, Winkel der Längsseite)."""
    pts = np.unique(np.round(xy, 3), axis=0)
    if len(pts) < 3:
        c = pts.mean(axis=0)
        return float(c[0]), float(c[1]), 0.0, 0.0, 0.0
    hull = _hull(pts)
    best = None
    for i in range(len(hull)):
        e = hull[(i + 1) % len(hull)] - hull[i]
        ang = math.atan2(e[1], e[0])
        ca, sa = math.cos(ang), math.sin(ang)
        rot = hull @ np.array([[ca, -sa], [sa, ca]])       # in Kantenrichtung drehen
        lo, hi = rot.min(axis=0), rot.max(axis=0)
        area = float(np.prod(hi - lo))
        if best is None or area < best[0] - 1e-9:
            best = (area, ang, lo, hi)
    _, ang, lo, hi = best
    ca, sa = math.cos(ang), math.sin(ang)
    mid = (lo + hi) / 2
    cx, cy = mid[0] * ca - mid[1] * sa, mid[0] * sa + mid[1] * ca
    a, b = float(hi[0] - lo[0]), float(hi[1] - lo[1])
    if b > a:                       # Länge = längere Seite
        a, b, ang = b, a, ang + math.pi / 2
    ang = (ang + math.pi / 2) % math.pi - math.pi / 2   # Richtung ohne Vorzeichen: −90°…90°
    return float(cx), float(cy), a, b, ang


def _hull(p: np.ndarray) -> np.ndarray:
    p = p[np.lexsort((p[:, 1], p[:, 0]))]

    def half(pts):
        out = []
        for q in pts:
            while len(out) >= 2:
                a, b = out[-1] - out[-2], q - out[-2]
                if a[0] * b[1] - a[1] * b[0] > 0:
                    break
                out.pop()
            out.append(q)
        return out
    lower, upper = half(p), half(p[::-1])
    return np.array(lower[:-1] + upper[:-1])


def split_shape(g: np.ndarray, scale: float = 1.0, max_parts: int = SPLIT_PARTS, min_side: float = SPLIT_SIDE,
                min_gain: float = SPLIT_GAIN) -> list[tuple[np.ndarray, float]]:
    """Grundriss (Ring in Spielkoordinaten) mit Winkel oder Innenhof in höchstens ``max_parts`` Stücke schneiden, die ihre Rechtecke
    gut füllen: Schnitte parallel zu den Wänden, immer der, der am meisten leeres Rechteck spart. Rückgabe: Rechtecke als Ringe mit der
    Fläche des Stücks darin (Ring, m²); leer, wenn es bei einem Rechteck bleibt."""
    from shapely.affinity import rotate
    from shapely.geometry import Polygon, box
    whole = Polygon(g).buffer(0)
    if whole.geom_type != "Polygon" or whole.area <= 0:
        return []
    side = min_side / scale

    def frame(p):
        x0, y0, x1, y1 = p.bounds
        return (x1 - x0) * (y1 - y0)

    def cut(p, axis, c):
        x0, y0, x1, y1 = p.bounds
        halves = (box(x0 - 1, y0 - 1, c, y1 + 1), box(c, y0 - 1, x1 + 1, y1 + 1)) if axis == 0 else \
            (box(x0 - 1, y0 - 1, x1 + 1, c), box(x0 - 1, c, x1 + 1, y1 + 1))
        pieces = [q for h in halves for q in getattr(p.intersection(h), "geoms", [p.intersection(h)]) if q.geom_type == "Polygon"]
        return [q for q in pieces if min(q.bounds[2] - q.bounds[0], q.bounds[3] - q.bounds[1]) >= side]

    def divide(p):
        parts = [p]
        while len(parts) < max_parts:
            best = None
            for i, q in enumerate(parts):
                if q.area >= SPLIT_DONE * frame(q):
                    continue
                for axis in (0, 1):
                    lo, hi = q.bounds[axis], q.bounds[axis + 2]
                    for c in sorted({round(v[axis], 1) for v in q.exterior.coords}):
                        if c - lo < side or hi - c < side:
                            continue
                        new = cut(q, axis, c)
                        if len(new) < 2 or len(parts) - 1 + len(new) > max_parts or sum(x.area for x in new) < 0.95 * q.area:
                            continue
                        gain = (frame(q) - sum(frame(x) for x in new)) / whole.area
                        if gain >= min_gain and (best is None or gain > best[0]):
                            best = (gain, i, new)
            if best is None:
                break
            parts = parts[:best[1]] + best[2] + parts[best[1] + 1:]
        return parts

    # Richtung der Wände: nach Länge gewichtet (Vierfachwinkel: parallele und senkrechte zählen gleich), oder die des Rechtecks
    d = np.diff(np.vstack([g, g[:1]]), axis=0)
    ln, t = np.hypot(d[:, 0], d[:, 1]), np.arctan2(d[:, 1], d[:, 0]) * 4
    best = None
    for ang in (min_rect(g)[4], math.atan2(float((ln * np.sin(t)).sum()), float((ln * np.cos(t)).sum())) / 4):
        parts = divide(rotate(whole, -ang, origin=(0, 0), use_radians=True))
        cost = sum(frame(p) for p in parts) + 0.02 * whole.area * len(parts)
        if best is None or cost < best[0] - 1e-6:
            best = (cost, ang, parts)
    _, ang, parts = best
    if len(parts) < 2:
        return []
    return [(np.array(rotate(box(*p.bounds), ang, origin=(0, 0), use_radians=True).exterior.coords)[:-1], p.area) for p in parts]


def _rect(e: dict):
    from shapely.geometry import Polygon
    a = math.radians(e["angle"])
    u, v = np.array([math.cos(a), math.sin(a)]) * e["length"] / 2, np.array([-math.sin(a), math.cos(a)]) * e["width"] / 2
    c = np.array(e["center"])
    return Polygon([c - u - v, c + u - v, c + u + v, c - u + v])


def part_neighbours(entries: list[dict], scale: float = 1.0) -> int:
    """Ein Rechteck ist größer als sein Grundriss und ragt sonst ins Nachbarhaus: Von zwei Gebäuden, die sich um mehr als PART_AREA m²
    überdecken, wird eins an der Seite zum anderen gekürzt – das, dem es am wenigsten Grundfläche nimmt (leeres Rechteck zählt nicht),
    höchstens um PART_MAX. Ändert die Einträge; Rückgabe: Zahl der gekürzten."""
    from shapely import STRtree
    rects = [_rect(e) for e in entries]
    if not rects:
        return 0
    pairs = sorted({(int(min(i, j)), int(max(i, j))) for i, j in zip(*STRtree(rects).query(rects, predicate="intersects")) if i != j})
    count = 0
    for i, j in pairs:
        if entries[i]["osm"].split("/")[0] == entries[j]["osm"].split("/")[0]:
            continue
        both = _rect(entries[i]).intersection(_rect(entries[j]))
        if both.area * scale * scale <= PART_AREA:
            continue
        best = None
        for e in (entries[i], entries[j]):
            if e["kind"] in LANDMARK_KINDS:
                continue
            a = math.radians(e["angle"])
            q = np.array(both.exterior.coords) - e["center"]
            whole = e["length"] * e["width"]
            for axis, side, other in ((0, "length", "width"), (1, "width", "length")):
                t = q @ (np.array([math.cos(a), math.sin(a)]) if axis == 0 else np.array([-math.sin(a), math.cos(a)]))
                for sign in (1, -1):
                    cut = e[side] / 2 - float((sign * t).min())
                    if cut > PART_MAX * e[side] or (e[side] - cut) * scale < PART_SIDE:
                        continue
                    loss = max(0.0, cut * e[other] - (whole - e["area"])) + 0.1 * cut * e[other]
                    if best is None or loss < best[0]:
                        best = (loss, e, axis, side, sign, cut)
        if best is None:
            continue
        _, e, axis, side, sign, cut = best
        a = math.radians(e["angle"]) + (math.pi / 2 if axis else 0)
        e["center"] = [round(e["center"][0] - sign * cut / 2 * math.cos(a), 2), round(e["center"][1] - sign * cut / 2 * math.sin(a), 2)]
        e[side] = round(e[side] - cut, 2)
        if e["length"] < e["width"]:
            e["length"], e["width"], e["angle"] = e["width"], e["length"], round(e["angle"] + (90 if e["angle"] <= 0 else -90), 2)
        whole = e["length"] * e["width"]
        e["area"] = round(min(e["area"], whole), 1)
        e["fill"] = round(e["area"] / max(whole, 1e-6), 3)
        count += 1
    return count


def greenhouse_rows(g: np.ndarray, scale: float = 1.0) -> list[tuple[float, float, float, float, float]]:
    """Reihen von Gewächshäusern in einer Fläche (Ring in Spielkoordinaten): Rechtecke (Mitte x, Mitte z,
    Länge, Breite, Winkel) entlang der Längsseite des kleinsten umschließenden Rechtecks. Je Reihe der
    Abschnitt, in dem die Fläche über die ganze Reihenbreite reicht (Schnitt der beiden Reihenkanten und der
    Mitte), abzüglich Rand; kürzer als ``GREENHOUSE_MIN_LENGTH`` entfällt."""
    _, _, _, _, ang = min_rect(g)
    u = np.array([math.cos(ang), math.sin(ang)])
    v = np.array([-u[1], u[0]])
    pu, pv = g @ u, g @ v
    span, path, margin = GREENHOUSE_SPAN / scale, GREENHOUSE_PATH / scale, GREENHOUSE_MARGIN / scale
    min_len = GREENHOUSE_MIN_LENGTH / scale

    def scan(t):
        xs = []
        n = len(g)
        for i in range(n):
            a_u, a_v, b_u, b_v = pu[i - 1], pv[i - 1], pu[i], pv[i]
            if (a_v > t) != (b_v > t):
                xs.append(a_u + (t - a_v) / (b_v - a_v) * (b_u - a_u))
        xs.sort()
        return [(xs[i], xs[i + 1]) for i in range(0, len(xs) - 1, 2)]

    def intersect(a, b):
        out, i, j = [], 0, 0
        while i < len(a) and j < len(b):
            lo, hi = max(a[i][0], b[j][0]), min(a[i][1], b[j][1])
            if hi > lo:
                out.append((lo, hi))
            if a[i][1] < b[j][1]:
                i += 1
            else:
                j += 1
        return out

    rows = []
    v0, v1 = pv.min() + margin, pv.max() - margin
    if v1 - v0 < span:
        return rows
    n = int((v1 - v0 + path) // (span + path))
    start = v0 + ((v1 - v0) - (n * span + (n - 1) * path)) / 2        # Reihen mittig in der Fläche
    for k in range(n):
        a = start + k * (span + path)
        iv = intersect(intersect(scan(a + 1e-3), scan(a + span / 2)), scan(a + span - 1e-3))
        for lo, hi in iv:
            lo, hi = lo + margin, hi - margin
            if hi - lo < min_len:
                continue
            c = u * (lo + hi) / 2 + v * (a + span / 2)
            rows.append((float(c[0]), float(c[1]), float(hi - lo), float(span), float(ang)))
    return rows


def _polygon_area(xy: np.ndarray) -> float:
    x, y = xy[:, 0], xy[:, 1]
    return float(abs(np.dot(x, np.roll(y, -1)) - np.dot(y, np.roll(x, -1))) / 2)


def _clip(p: np.ndarray, axis: int, c: float, sign: int) -> np.ndarray:
    """Teil eines Rings auf einer Seite einer achsparallelen Geraden."""
    out = []
    for a, b in zip(p, np.roll(p, -1, axis=0)):
        da, db = (a[axis] - c) * sign, (b[axis] - c) * sign
        if da >= 0:
            out.append(a)
        if da * db < 0:
            out.append(a + (b - a) * da / (da - db))
    return np.array(out).reshape(-1, 2)


def market_site(land: np.ndarray, cx: float, cz: float, length: float, width: float, ang: float, scale: float = 1.0) -> list | None:
    """Grundstück um einen Supermarkt: die umgebende Fläche, soweit sie höchstens MARKET_SITE_M neben seinem Rechteck liegt."""
    u, n = np.array([math.cos(ang), math.sin(ang)]), np.array([-math.sin(ang), math.cos(ang)])
    if np.allclose(land[0], land[-1]):
        land = land[:-1]
    d = land - np.array([cx, cz])
    p = np.column_stack([d @ u, d @ n])
    for axis, half in ((0, length / 2), (1, width / 2)):
        for sign in (1, -1):
            if len(p) > 2:
                p = _clip(p, axis, -sign * (half + MARKET_SITE_M / scale), sign)
    if len(p) < 3:
        return None
    return [[round(float(v), 2) for v in np.array([cx, cz]) + u * a + n * b] for a, b in p]


def market_body(g: np.ndarray, scale: float = 1.0, sizes: tuple = MARKET_SIZES) -> tuple[float, float, float, float, float, float] | None:
    """Hauptkörper eines Supermarkts als Rechteck, auf das eines der Modelle passt: (Mitte x, z, Länge, Breite, Winkel, Fläche des Umrisses
    darin); None, wenn keins passt. Die Seiten liegen auf Kanten des Umrisses, kleine Anbauten dürfen fehlen."""
    def fits(a, b):
        lo, hi = MARKET_SCALE
        return any(lo * m <= p * scale <= hi * m and lo * n <= q * scale <= hi * n
                   for m, n in sizes for p, q in ((a, b), (b, a)))

    if np.allclose(g[0], g[-1]):
        g = g[:-1]
    # Richtung der meisten Wände (modulo 90°): Das kleinste umschließende Rechteck steht bei Vorbauten an gegenüberliegenden Ecken schräg
    e = np.roll(g, -1, axis=0) - g
    wall, way = np.hypot(e[:, 0], e[:, 1]), np.arctan2(e[:, 1], e[:, 0])
    off = [(way - w + math.pi / 4) % (math.pi / 2) - math.pi / 4 for w in way]
    near = [np.where(np.abs(o) < math.radians(3), wall, 0.0) for o in off]
    k = max(range(len(way)), key=lambda i: near[i].sum())
    ang = float(way[k] + (near[k] * off[k]).sum() / near[k].sum())
    u, n = np.array([math.cos(ang), math.sin(ang)]), np.array([-math.sin(ang), math.cos(ang)])
    p = np.column_stack([g @ u, g @ n])
    total, best = _polygon_area(p), None
    xs, ys = (sorted({round(float(v), 1) for v in p[:, k]}) for k in (0, 1))
    for i, x0 in enumerate(xs):
        for x1 in xs[i + 1:]:
            strip = None
            for j, y0 in enumerate(ys):
                for y1 in ys[j + 1:]:
                    if not fits(x1 - x0, y1 - y0):
                        continue
                    if strip is None:
                        strip = _clip(_clip(p, 0, x0, 1), 0, x1, -1)
                    q = _clip(_clip(strip, 1, y0, 1), 1, y1, -1) if len(strip) > 2 else strip
                    inside = _polygon_area(q) if len(q) > 2 else 0.0
                    rect = (x1 - x0) * (y1 - y0)
                    if inside < MARKET_COVER * total or inside < MARKET_FILL * rect:
                        continue
                    score = inside - MARKET_EMPTY * (rect - inside)
                    if best is None or score > best[0]:
                        best = (score, x0, x1, y0, y1, inside)
    if best is None:
        return None
    _, x0, x1, y0, y1, inside = best
    c = u * (x0 + x1) / 2 + n * (y0 + y1) / 2
    length, width = x1 - x0, y1 - y0
    if length < width:
        length, width, ang = width, length, ang + math.pi / 2
    return float(c[0]), float(c[1]), length, width, ang, inside


def _inside(px: float, py: float, poly: np.ndarray) -> bool:
    x, y = poly[:, 0], poly[:, 1]
    x2, y2 = np.roll(x, -1), np.roll(y, -1)
    cross = (y > py) != (y2 > py)
    with np.errstate(divide="ignore", invalid="ignore"):
        xi = x + (py - y) * (x2 - x) / (y2 - y)
    return bool(np.count_nonzero(cross & (px < xi)) % 2)


class _Reader(osmium.SimpleHandler):
    """Straßen (für die Ausrichtung); mit ``closed_ways`` auch Gebäude und landuse-Flächen aus geschlossenen
    Wegen – Rückfall für unsortierte Dateien, ohne Multipolygone."""

    def __init__(self, exclude: frozenset, closed_ways: bool = False):
        super().__init__()
        self.exclude = exclude
        self.closed_ways = closed_ways
        self.buildings: list[tuple[str, dict, list]] = []
        self.landuse: list[tuple[str, list, str]] = []
        self.streets: list[list] = []

    def way(self, w):
        t = w.tags
        street = t.get("highway") in STREET_KEYS and t.get("service") not in STREET_SKIP_SERVICE
        if not street and not (self.closed_ways and w.is_closed() and ("building" in t or "landuse" in t)):
            return
        try:
            ll = [(n.lon, n.lat) for n in w.nodes]
        except osmium.InvalidLocationError:
            return
        if street:
            self.streets.append(ll)
        else:
            self._take(f"w{w.id}", t, ll)

    def _take(self, oid: str, t, ll: list) -> None:
        b = t.get("building")
        lu = t.get("landuse")
        if b is None and lu not in LANDUSE_KEYS:
            return
        if b is not None and (b in self.exclude or t.get("building:part")):
            return
        if len(ll) < 4:
            return
        if b is not None:
            self.buildings.append((oid, {k: t.get(k) for k in ("building", "height", "building:levels", "shop",
                                                                "amenity", "office", "name", "brand")}, ll))
        else:
            self.landuse.append((lu, ll, oid))


class _MarketNodes(osmium.SimpleHandler):
    """Eingänge (entrance=*) und als Punkt erfasste Supermärkte und Autohäuser."""

    def __init__(self):
        super().__init__()
        self.entrances: list[tuple[bool, tuple[float, float]]] = []
        self.shops: list[tuple[float, float]] = []
        self.shop_names: list[str | None] = []
        self.fuel: list[tuple[float, float]] = []
        self.dealers: list[tuple[float, float]] = []

    def node(self, n):
        e = n.tags.get("entrance")
        if e and e not in ("no", "exit", "emergency", "service"):
            self.entrances.append((e == "main", (n.location.lon, n.location.lat)))
        if n.tags.get("shop") == "supermarket":
            self.shops.append((n.location.lon, n.location.lat))
            self.shop_names.append(n.tags.get("brand") or n.tags.get("name"))
        if n.tags.get("amenity") == "fuel":
            self.fuel.append((n.location.lon, n.location.lat))
        if n.tags.get("shop") == "car":
            self.dealers.append((n.location.lon, n.location.lat))


class _AreaReader(_Reader):
    """Gebäude und landuse-Flächen als Flächen (geschlossene Wege und Multipolygone, äußerer Ring);
    braucht nach IDs sortierte Dateien."""

    def area(self, a):
        t = a.tags
        if t.get("building") is None and t.get("landuse") not in LANDUSE_KEYS:
            return
        try:
            ring = next(iter(a.outer_rings()))
            ll = [(n.lon, n.lat) for n in ring]
        except Exception:      # unvollständige Multipolygone
            return
        self._take(f"{'w' if a.from_way() else 'r'}{a.orig_id()}", t, ll)


def building_entries(input_path: str, profile, roads: list[dict], projector, bbox=None) -> tuple[list, dict]:
    """Gebäude bis ``buildings.near_m`` neben den befahrbaren Straßen der Karte (``roads`` in Spielkoordinaten), Supermärkte bis
    ``buildings.market_m``, Kirchen bis ``buildings.landmark_m``.
    Rückgabe: (Einträge fürs Zwischenformat, Kennzahlen)."""
    cfg = getattr(profile, "buildings", None) or {}
    stats = {"read": 0, "near": 0, "by_kind": {}}
    if not cfg.get("enabled"):
        return [], stats
    anchors = [np.array([[p[0], p[2]] for p in r["points"][run["from"]:run["to"] + 1]]) for r in roads for run in r["runs"]
               if run["role"] in DRIVEN and run["to"] > run["from"]]
    if not anchors:
        return [], stats
    rd = _AreaReader(frozenset(cfg["exclude"]))
    try:
        read_areas(rd, input_path)
    except RuntimeError as e:          # „Way IDs out of order“: Multipolygone brauchen sortierte Dateien
        log.warning("Gebäude: %s – OSM-Datei nicht nach IDs sortiert (osmium sort), lese nur geschlossene "
                    "Wege, Gebäude und Flächen aus Multipolygonen fehlen", e)
        rd = _Reader(frozenset(cfg["exclude"]), closed_ways=True)
        rd.apply_file(input_path, locations=True)
    stats["read"] = len(rd.buildings)
    scale = profile.scale_h

    def to_game(ll):
        lon = np.array([p[0] for p in ll])
        lat = np.array([p[1] for p in ll])
        xy = projector.forward(lon, lat) / scale
        return np.column_stack([xy[:, 0], -xy[:, 1]])

    # befahrbare Straßen in ein Raster (Zellen near_m)
    near = float(cfg["near_m"])
    market_near = max(near, float(cfg.get("market_m", 0.0)))
    landmark = max(near, float(cfg.get("landmark_m", 0.0)))
    cell = max(near, 50.0)
    grid: dict[tuple[int, int], list] = {}
    for pts in anchors:
        for a, b in zip(pts[:-1], pts[1:]):
            lo, hi = np.minimum(a, b) - near, np.maximum(a, b) + near
            for gx in range(int(lo[0] // cell), int(hi[0] // cell) + 1):
                for gz in range(int(lo[1] // cell), int(hi[1] // cell) + 1):
                    grid.setdefault((gx, gz), []).append((a, b))

    def far_dist(px, pz):
        """Abstand zur nächsten befahrbaren Straße ohne Raster."""
        q = np.array([px, pz])
        t = np.clip(((q - seg_a) * seg_d).sum(axis=1) / np.maximum((seg_d ** 2).sum(axis=1), 1e-9), 0.0, 1.0)
        return float(np.sqrt(((q - seg_a - t[:, None] * seg_d) ** 2).sum(axis=1)).min())

    seg_a = np.concatenate([p[:-1] for p in anchors])
    seg_d = np.concatenate([p[1:] - p[:-1] for p in anchors])

    def dist(px, pz):
        best = math.inf
        for a, b in grid.get((int(px // cell), int(pz // cell)), ()):
            ab = b - a
            t = max(0.0, min(1.0, ((px - a[0]) * ab[0] + (pz - a[1]) * ab[1]) / max(ab @ ab, 1e-9)))
            best = min(best, math.hypot(px - a[0] - t * ab[0], pz - a[1] - t * ab[1]))
        return best

    # Straßen (aus ganz OSM) in ein Raster, für die Ausrichtung der Vorderseite
    scell = STREET_SEARCH_M
    sgrid: dict[tuple[int, int], list] = {}
    for ll in rd.streets:
        g = to_game(ll)
        for a, b in zip(g[:-1], g[1:]):
            lo, hi = np.minimum(a, b) - scell, np.maximum(a, b) + scell
            for gx in range(int(lo[0] // scell), int(hi[0] // scell) + 1):
                for gz in range(int(lo[1] // scell), int(hi[1] // scell) + 1):
                    sgrid.setdefault((gx, gz), []).append((a, b))

    def street_dir(px, pz):
        best, bp = STREET_SEARCH_M, None
        for a, b in sgrid.get((int(px // scell), int(pz // scell)), ()):
            ab = b - a
            t = max(0.0, min(1.0, ((px - a[0]) * ab[0] + (pz - a[1]) * ab[1]) / max(ab @ ab, 1e-9)))
            qx, qz = a[0] + t * ab[0], a[1] + t * ab[1]
            dd = math.hypot(qx - px, qz - pz)
            if 1e-6 < dd < best:
                best, bp = dd, (qx, qz)
        if bp is None:
            return None
        return [round((bp[0] - px) / best, 4), round((bp[1] - pz) / best, 4)]

    landuse = []
    for lu, ll, _oid in rd.landuse:
        g = to_game(ll)
        landuse.append((lu, g, g.min(axis=0), g.max(axis=0), _polygon_area(g)))
    mk = _MarketNodes()
    mk.apply_file(input_path)
    shops = to_game(mk.shops) if mk.shops else np.empty((0, 2))
    fuel = to_game(mk.fuel) if mk.fuel else np.empty((0, 2))
    dealers = to_game(mk.dealers) if mk.dealers else np.empty((0, 2))
    doors = to_game([p for _, p in mk.entrances]) if mk.entrances else np.empty((0, 2))
    main = np.array([m for m, _ in mk.entrances], dtype=bool)

    def entrance(g):
        """Mitte der Haupteingänge (sonst aller Eingänge) an der Wand eines Gebäudes."""
        on = np.zeros(len(doors), dtype=bool)
        for k in np.flatnonzero(((doors >= g.min(axis=0) - 1) & (doors <= g.max(axis=0) + 1)).all(axis=1)):
            for a, b in zip(g, np.roll(g, -1, axis=0)):
                ab = b - a
                t = max(0.0, min(1.0, float((doors[k] - a) @ ab) / max(float(ab @ ab), 1e-9)))
                if np.hypot(*(doors[k] - a - t * ab)) * scale < 0.5:
                    on[k] = True
        pick = on & main if (on & main).any() else on
        return [round(float(v), 2) for v in doors[pick].mean(axis=0)] if pick.any() else None

    out = []
    by_kind: dict[str, int] = {}
    for oid, tags, ll in rd.buildings:
        if bbox is not None and not any(bbox[0] <= lon <= bbox[2] and bbox[1] <= lat <= bbox[3] for lon, lat in ll):
            continue
        g = to_game(ll)
        cx, cz, length, width, ang = min_rect(g)
        if length < 2.0 or width < 1.5:
            continue
        church = KIND_BY_BUILDING.get(tags.get("building", "")) in LANDMARK_KINDS or tags.get("amenity") == "place_of_worship"
        inner = [] if tags.get("shop") else [k for k, q in enumerate(shops) if _inside(q[0], q[1], g)]
        market = tags.get("shop") == "supermarket" or tags.get("building") == "supermarket" or bool(inner)
        if dist(cx, cz) - length / 2 > near and not (church and far_dist(cx, cz) <= landmark) \
                and not (market and far_dist(cx, cz) - length / 2 <= market_near):
            continue
        area = _polygon_area(g)
        # kleinste umgebende landuse-Fläche
        lu = None
        lu_ring = None
        lu_area = math.inf
        for name, poly, lo, hi, pa in landuse:
            if lo[0] <= cx <= hi[0] and lo[1] <= cz <= hi[1] and pa < lu_area and _inside(cx, cz, poly):
                lu, lu_area, lu_ring = name, pa, poly
        kind = kind_of(tags, lu, area * scale * scale, length * scale, width * scale)
        h, levels = parse_height(tags)
        shapes = [(oid, cx, cz, length, width, ang, area)]
        parts = []
        body = None
        if kind in ("retail", "commercial", "industrial") and market:
            body = market_body(g, scale)
        dealer = None
        if body is None and kind in ("retail", "commercial", "industrial") and (
                tags.get("shop") == "car" or not tags.get("shop") and any(_inside(q[0], q[1], g) for q in dealers)):
            dealer = market_body(g, scale, DEALER_SIZES)
        if body is not None:
            shapes, kind = [(oid, *body)], "retail"
            stats["markets"] = stats.get("markets", 0) + 1
        elif dealer is not None:
            shapes, kind = [(oid, *dealer)], "retail"
            stats["dealers"] = stats.get("dealers", 0) + 1
        elif kind in SPLIT_KINDS and area * scale * scale >= SPLIT_AREA and area < SPLIT_FILL * length * width:
            parts = split_shape(g, scale)
        elif kind in SPLIT_SMALL_KINDS and SPLIT_SMALL_AREA <= area * scale * scale < SPLIT_AREA \
                and area < SPLIT_SMALL_FILL * length * width:
            parts = split_shape(g, scale, SPLIT_SMALL_PARTS, SPLIT_SMALL_SIDE, SPLIT_SMALL_GAIN)
        if parts:
            shapes = [(f"{oid}/{k}", *min_rect(ring), part) for k, (ring, part) in enumerate(parts)]
            stats["split"] = stats.get("split", 0) + 1
        for sid, cx, cz, length, width, ang, area in shapes:
            out.append({"osm": sid, "building": tags.get("building"), "kind": kind, "landuse": lu,
                        "center": [round(cx, 2), round(cz, 2)], "length": round(length, 2),
                        "width": round(width, 2), "angle": round(math.degrees(ang), 2),
                        "area": round(area, 1), "fill": round(area / max(length * width, 1e-6), 3),
                        "height": h / profile.scale_v if h else None, "levels": levels,
                        "street": street_dir(cx, cz)})
            if body is not None:
                site = market_site(lu_ring, cx, cz, length, width, ang, scale) if lu in ("retail", "commercial") else None
                out[-1].update(market=True, entrance=entrance(g), site=site)
            if dealer is not None:
                out[-1].update(dealer=True)
            if tags.get("amenity") == "fuel" or any(_inside(q[0], q[1], g) for q in fuel):
                out[-1].update(fuel_shop=True)
            by_kind[kind] = by_kind.get(kind, 0) + 1
        if market and kind in ("retail", "commercial", "industrial"):
            # Marke für den Mast davor, nur am ersten Teil
            name = tags.get("brand") or tags.get("name") if tags.get("shop") == "supermarket" else mk.shop_names[inner[0]] if inner else None
            if name:
                out[-len(shapes)]["brand"] = name
    # Gewächshausflächen ohne erfasste Gebäude: Reihen von Gewächshäusern
    centers = [to_game(ll).mean(axis=0) for _oid, _tags, ll in rd.buildings]
    synthetic = 0
    for lu, ll, oid in rd.landuse:
        if lu != "greenhouse_horticulture":
            continue
        g = to_game(ll)
        if bbox is not None and not any(bbox[0] <= lon <= bbox[2] and bbox[1] <= lat <= bbox[3] for lon, lat in ll):
            continue
        lo, hi = g.min(axis=0), g.max(axis=0)
        if any(lo[0] <= c[0] <= hi[0] and lo[1] <= c[1] <= hi[1] and _inside(c[0], c[1], g) for c in centers):
            continue
        for k, (cx, cz, length, width, ang) in enumerate(greenhouse_rows(g, scale)):
            if dist(cx, cz) - length / 2 > near:
                continue
            out.append({"osm": f"{oid}/{k}", "building": "greenhouse", "kind": "greenhouse", "landuse": lu,
                        "center": [round(cx, 2), round(cz, 2)], "length": round(length, 2),
                        "width": round(width, 2), "angle": round(math.degrees(ang), 2),
                        "area": round(length * width, 1), "fill": 1.0, "height": None, "levels": None,
                        "street": None})
            by_kind["greenhouse"] = by_kind.get("greenhouse", 0) + 1
            synthetic += 1
    # Gebäude, deren Mitte in einem größeren liegt (überlappend erfasst), weglassen – sonst stünden zwei
    # Modelle ineinander
    out.sort(key=lambda e: -e["length"] * e["width"])
    kept: list[dict] = []
    nested = 0
    for e in out:
        cx, cz = e["center"]
        inside = False
        for o in kept:
            if abs(o["center"][0] - cx) > o["length"] or abs(o["center"][1] - cz) > o["length"]:
                continue
            a = math.radians(o["angle"])
            dx, dz = cx - o["center"][0], cz - o["center"][1]
            if abs(dx * math.cos(a) + dz * math.sin(a)) <= o["length"] / 2 and \
                    abs(-dx * math.sin(a) + dz * math.cos(a)) <= o["width"] / 2:
                inside = True
                break
        if inside:
            nested += 1
            by_kind[e["kind"]] -= 1
            continue
        kept.append(e)
    out = sorted(kept, key=lambda e: e["osm"])
    stats["parted"] = part_neighbours(out, scale)
    stats.update(near=len(out), nested=nested, greenhouse_rows=synthetic,
                 by_kind=dict(sorted(((k, v) for k, v in by_kind.items() if v), key=lambda kv: -kv[1])))
    log.info("Gebäude: %d gelesen, %d bis %.0f m neben der Strecke (%s)", stats["read"], len(out), near,
             ", ".join(f"{k} {v}" for k, v in stats["by_kind"].items()))
    return out, stats
