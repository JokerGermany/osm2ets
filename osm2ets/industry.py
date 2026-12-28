# SPDX-License-Identifier: GPL-3.0-or-later
"""Zufahrten zu Industrie-, Gewerbe- und Firmenflächen.

In allen Detailstufen werden Flächen, die nahe am gewählten Netz liegen, über den
kürzesten Weg aus öffentlichen Straßen angebunden – in ETS2 sitzen dort später die
Firmen (Auftragsziele). Ziele:
  * Flächen (geschlossene Wege): landuse=industrial|commercial|retail|quarry|farmyard|port,
    industrial=*, man_made=works, building=warehouse|industrial, craft=*
  * Punkte (Knoten) mit industrial=*, man_made=works, craft=*, office=company
Multipolygon-Relationen werden (noch) nicht ausgewertet.

Dazu Rast- und Tankanlagen (``service_target``): amenity=fuel, highway=services|rest_area
und Lkw-Parkplätze (amenity=parking mit hgv=yes|designated). Sie liegen oft direkt an der
Autobahn und werden deshalb auch von deren Fahrbahn aus angebunden – und zwar über alle
Zu- und Abfahrten (Schleifen), nicht nur über die nächste (siehe connect_services).
"""
from __future__ import annotations

import heapq
import logging
import math
from dataclasses import dataclass, field

import osmium

from .osmread import KEPT_TAGS

log = logging.getLogger(__name__)

AREA_LANDUSE = {"industrial", "commercial", "retail", "quarry", "farmyard", "port"}
AREA_BUILDING = {"warehouse", "industrial"}


def is_service_target(tags) -> bool:
    return (tags.get("amenity") == "fuel" or tags.get("highway") in ("services", "rest_area")
            or (tags.get("amenity") == "parking" and tags.get("hgv") in ("yes", "designated")))


def is_rest_parking(tags) -> bool:
    """Öffentlicher, ebenerdiger Parkplatz, Lkw nicht verboten, keine Kunden-/Genehmigungsparkplätze –
    Kandidat für einen Lkw-Rastplatz (Auslöser im Writer, Maße siehe parking_size_ok)."""
    return (tags.get("amenity") == "parking" and tags.get("access") not in ("private", "no", "permit", "customers")
            and tags.get("parking") not in ("underground", "multi-storey", "rooftop") and tags.get("hgv") != "no")


PARKING_MIN_LEN, PARKING_MIN_WIDTH = 25.0, 15.0


def parking_size_ok(t: "Target", loc: dict) -> bool:
    """Mindestens PARKING_MIN_LEN × PARKING_MIN_WIDTH m in Haupt-/Querrichtung (wie der Writer)."""
    pts = [loc[n] for n in t.nodes if n in loc]
    if len(pts) < 4:
        return False
    lat0 = sum(p[1] for p in pts) / len(pts)
    xy = [_local(lo, la, lat0) for lo, la in pts]
    cx = sum(p[0] for p in xy) / len(xy); cy = sum(p[1] for p in xy) / len(xy)
    sxx = sum((p[0] - cx) ** 2 for p in xy); syy = sum((p[1] - cy) ** 2 for p in xy)
    sxy = sum((p[0] - cx) * (p[1] - cy) for p in xy)
    a = 0.5 * math.atan2(2 * sxy, sxx - syy)
    u = [(p[0] - cx) * math.cos(a) + (p[1] - cy) * math.sin(a) for p in xy]
    v = [-(p[0] - cx) * math.sin(a) + (p[1] - cy) * math.cos(a) for p in xy]
    return max(u) - min(u) >= PARKING_MIN_LEN and max(v) - min(v) >= PARKING_MIN_WIDTH


def is_target(tags) -> bool:
    return (is_rest_parking(tags) or tags.get("landuse") in AREA_LANDUSE or "industrial" in tags
            or tags.get("man_made") == "works" or tags.get("building") in AREA_BUILDING
            or "craft" in tags or tags.get("office") == "company" or is_service_target(tags))


@dataclass
class Target:
    id: str
    kind: str
    nodes: list = field(default_factory=list)   # Umriss (Knoten-IDs) oder ein Knoten
    poly: list = field(default_factory=list)    # [(x, y)] in Metern (lokal)
    service: bool = False                       # Rast-/Tankanlage
    reach: float | None = None                  # Weglänge vom Netz (m), wenn angebunden (connect)
    gated: bool = False                         # nur über eine Straße tief in die Fläche erreichbar (GATE_DEPTH_M)
    site: bool = False                          # Grundstück in einem geteilten Gewerbegebiet (split_sites)
    max_m: float | None = None                  # so weit (Weg, m) darf das Ziel entfernt sein, wenn mehr als sonst (far_companies)


# Firmen (Writer: Depot-Prefab mit Firmen-Item): Gewerbe-, Industrie- und Handelsflächen mit mindestens einem
# Gebäude, das kein Wohnhaus oder Nebengebäude ist
COMPANY_LANDUSE = {"commercial", "industrial", "retail"}
NOT_COMPANY_BUILDING = {"house", "residential", "apartments", "detached", "semidetached_house", "terrace",
                        "bungalow", "dormitory", "garage", "garages", "carport", "shed", "hut", "cabin", "roof",
                        "static_caravan", "houseboat", "kiosk", "toilets", "transformer_tower", "bunker", "ruins",
                        "construction", "no", "allotment_house", "tent", "container"}
# Kategorie-Schlüssel, die der Writer für die Wahl der Firma auswertet (company=transport: Spedition → Garage)
COMPANY_CATEGORY_KEYS = ("industrial", "shop", "craft", "office", "company", "man_made", "product", "amenity", "building")


def is_transport_company(t) -> bool:
    """Spedition/Transportfirma (company=transport, auch in ;-Listen) – im Writer der Platz für eine Garage."""
    return "transport" in [v.strip() for v in (t.get("company") or "").split(";")]
COMPANY_NAME_KEYS = ("brand", "operator", "name")
NAMED_MAX = 24   # benannte Objekte je Fläche höchstens

# Firmenflächen: Führt eine Straße hinein, erreicht man die Gebäude nur über sie (Werkszufahrt, auch die
# Straßen eines Gewerbegebiets) – eine Firma dort wird nur über eine Straße angebunden, die mindestens
# GATE_DEPTH_M in die Fläche führt, und der Writer setzt Depot und Hof nur an Straßen so tief auf der Fläche,
# nicht mit einer neuen Einmündung an einer Straße außen herum. Ohne Straße hinein bleibt alles wie bisher
GATED_LANDUSE = frozenset({"industrial", "commercial", "retail", "transport"})
GATE_DEPTH_M = 5.0    # so weit (m, Abstand zum Umriss) führt eine Zufahrt mindestens in die Fläche
GATE_OUT_M = 1.0      # ... und beginnt so weit draußen – oder an einer Einmündung auf dem Umriss
GATE_STEP_M = 5.0     # Abtastung entlang der Wege
# keine Zufahrt: Autobahnen/Kraftfahrstraßen samt Rampen, Parkplatzgassen, Drive-in, Rettungswege
NO_ENTRANCE_CLASSES = frozenset({"motorway", "motorway_link", "trunk", "trunk_link"})
NO_ENTRANCE_SERVICE = frozenset({"parking_aisle", "drive-through", "emergency_access"})


@dataclass
class CompanyArea:
    target: Target
    landuse: str
    ring: list                                   # [(lon, lat)] Außenring
    names: list = field(default_factory=list)    # Marke/Betreiber/Name: erst die Fläche, dann Gebäude/Punkte darin
    # benannte Objekte einzeln (Fläche, Gebäude nach Größe, Punkte): {brand/name/operator, tags, source} – der
    # Writer sucht darin den echten Namen, der zur Firma des Depots passt (z. B. den Supermarkt im Fachmarktzentrum)
    named: list = field(default_factory=list)
    tags: dict = field(default_factory=dict)     # Kategorie-Schlüssel -> Werte (";"-getrennt, ohne Doppelte)
    buildings: list = field(default_factory=list)  # [(lon, lat, Fläche m², building)] Firmengebäude darin
    # Straßen auf der Fläche, die an Straßen draußen hängen (nur GATED_LANDUSE): [(osmread.Way, Tiefe m)] mit der
    # größten Tiefe innen; Tags wie read_ways, ohne access – auch gesperrte Wege (access=private|no,
    # service=driveway): die Pipeline nimmt sie für die Firma mit, sie sind dort die Werkszufahrt
    area_ways: list = field(default_factory=list)
    # nur über Fahrgassen erreichbar (read_company_areas): die Stücke draußen bis zur nächsten Straße [osmread.Way]
    aisles: list = field(default_factory=list)
    # Grundstück einer Firma in einem Gewerbegebiet mit mehreren (split_sites): das ganze Gebiet; Lage der berechneten Umrisspunkte
    parent: "CompanyArea | None" = None
    locs: dict = field(default_factory=dict)

    @property
    def entrances(self) -> list[int]:
        """OSM-Wege, die von draußen angebunden mindestens GATE_DEPTH_M in die Fläche führen."""
        return [w.id for w, d in self.area_ways if d >= GATE_DEPTH_M]

    @property
    def gated(self) -> bool:
        """Firmenfläche (GATED_LANDUSE), in die eine Straße führt: nur über sie erreichbar."""
        return self.landuse in GATED_LANDUSE and bool(self.entrances)


def _poi(t) -> bool:
    if is_transport_company(t):
        return True
    return any(k in t for k in COMPANY_NAME_KEYS) and any(k in t for k in ("shop", "craft", "office", "industrial",
                                                                         "man_made", "company", "amenity"))


def _ring_area_m2(ll) -> float:
    lat0 = sum(p[1] for p in ll) / len(ll)
    xy = [_local(lo, la, lat0) for lo, la in ll]
    return abs(sum(x1 * y2 - x2 * y1 for (x1, y1), (x2, y2) in zip(xy, xy[1:]))) / 2


def read_company_areas(path: str, entrance_classes: frozenset | None = None, site_m2: float = 0.0, max_sites: int = 4,
                       aisle_m2: float | None = None, aisle_kinds: dict | None = None) -> list[CompanyArea]:
    """Firmenflächen (geschlossene Wege landuse=commercial|industrial|retail) mit mindestens einem
    Firmengebäude darin; dazu Namen/Marken und Kategorie-Tags der Fläche, ihrer Gebäude und der Punkte
    (shop/craft/office/company/industrial/…) darin. Geschlossene Wege mit company=transport (Speditionen)
    zählen auch ohne passendes landuse und ohne Gebäude darin als Fläche, wenn sie nicht schon in einer
    Firmenfläche liegen. Multipolygon-Relationen werden (noch) nicht ausgewertet.
    entrance_classes: Straßenklassen, deren Wege als Straße in eine Firmenfläche zählen (CompanyArea.area_ways,
    siehe GATED_LANDUSE); None = nicht suchen. site_m2, max_sites: Gebiete mit mehreren Firmen in Grundstücke teilen
    (split_sites; 0 = nicht teilen). aisle_m2, aisle_kinds: Zu einer benannten Firma dieser Art (_big) mit einem Gebäude ab so viel m² führt,
    wenn keine Straße, vielleicht eine Fahrgasse neben den Parkplätzen (aisle_rests): die Umfahrung eines Markts mit seiner Laderampe;
    None = nicht suchen."""
    areas, blds, pois, transport, hws = [], [], [], [], []
    road_classes = (entrance_classes or frozenset()) - NO_ENTRANCE_CLASSES

    class _H(osmium.SimpleHandler):
        def node(self, n):
            if _poi(n.tags) and n.location.valid():
                pois.append(((n.location.lon, n.location.lat), dict(n.tags)))

        def way(self, w):
            t = w.tags
            if (t.get("highway") in road_classes and t.get("area") != "yes"
                    and t.get("service") not in NO_ENTRANCE_SERVICE and len(w.nodes) >= 2):
                try:
                    hws.append((w.id, [n.ref for n in w.nodes], [(n.lon, n.lat) for n in w.nodes],
                                {k: t.get(k) for k in KEPT_TAGS if k in t}))
                except osmium.InvalidLocationError:
                    pass
            lu = t.get("landuse")
            b = t.get("building")
            if lu not in COMPANY_LANDUSE and b is None and not _poi(t):
                return
            if len(w.nodes) < 4 or w.nodes[0].ref != w.nodes[-1].ref:
                return
            try:
                ll = [(n.lon, n.lat) for n in w.nodes]
            except osmium.InvalidLocationError:
                return
            if lu in COMPANY_LANDUSE:
                areas.append((w.id, dict(t), [n.ref for n in w.nodes], ll))
            elif is_transport_company(t):
                transport.append((w.id, dict(t), [n.ref for n in w.nodes], ll))
            if b is not None and b not in NOT_COMPANY_BUILDING:
                blds.append((ll, dict(t), w.id))
            elif _poi(t):
                pois.append(((sum(p[0] for p in ll[:-1]) / (len(ll) - 1), sum(p[1] for p in ll[:-1]) / (len(ll) - 1)), dict(t)))

    _H().apply_file(path, locations=True)
    out: list[CompanyArea] = []
    # Speditionen als eigene Fläche nur, wenn ihre Mitte in keiner Firmenfläche liegt (sonst zählt ihr Tag dort)
    def _in_any(c):
        for _, _, _, ll in areas:
            lat0 = sum(p[1] for p in ll) / len(ll)
            if _inside(_local(c[0], c[1], lat0), [_local(lo, la, lat0) for lo, la in ll]):
                return True
        return False
    own = set()
    for wid, t, refs, ll in transport:
        c = (sum(p[0] for p in ll[:-1]) / (len(ll) - 1), sum(p[1] for p in ll[:-1]) / (len(ll) - 1))
        if not _in_any(c):
            areas.append((wid, t, refs, ll))
            own.add(wid)
    for wid, t, refs, ll in areas:
        lat0 = sum(p[1] for p in ll) / len(ll)
        poly = [_local(lo, la, lat0) for lo, la in ll]
        xs = [p[0] for p in ll]; ys = [p[1] for p in ll]
        lo0, lo1, la0, la1 = min(xs), max(xs), min(ys), max(ys)

        def inside(pt):
            return lo0 <= pt[0] <= lo1 and la0 <= pt[1] <= la1 and _inside(_local(pt[0], pt[1], lat0), poly)

        inner = []
        for bl, bt, bid in blds:
            c = (sum(p[0] for p in bl[:-1]) / (len(bl) - 1), sum(p[1] for p in bl[:-1]) / (len(bl) - 1))
            if inside(c):
                inner.append((c[0], c[1], round(_ring_area_m2(bl), 1), bt.get("building"), bt, bl, bid))
        if not inner and wid not in own:
            continue
        ca = CompanyArea(Target(f"w{wid}", "company", refs), t.get("landuse") or "transport", ll)
        found = ([("area", t)] + [("building", x[4]) for x in sorted(inner, key=lambda x: -x[2])]
                 + [("poi", pt) for c, pt in pois if inside(c)])
        for src, ft in found:
            nm = {k: ft[k] for k in COMPANY_NAME_KEYS if ft.get(k)}
            if nm and len(ca.named) < NAMED_MAX:
                ca.named.append({**nm, "source": src,
                                 "tags": {k: ft[k] for k in COMPANY_CATEGORY_KEYS if ft.get(k)}})
            for k in COMPANY_NAME_KEYS:
                v = ft.get(k)
                if v and v not in ca.names:
                    ca.names.append(v)
            for k in COMPANY_CATEGORY_KEYS:
                v = ft.get(k)
                if v and (k != "building" or v not in ("yes",)):
                    vals = ca.tags.setdefault(k, [])
                    if v not in vals:
                        vals.append(v)
        ca.names = ca.names[:12]
        ca.tags = {k: ";".join(v) for k, v in ca.tags.items()}
        ca.buildings = [(x[0], x[1], x[2], x[3]) for x in inner]
        streets = [w[2] for w in hws if w[3].get("highway") in STREET_CLASSES and any(inside(p) for p in w[2])]
        out.extend(split_sites(ca, [(x[5], x[4], x[6], x[2]) for x in inner], site_m2, max_sites, streets) if site_m2 > 0 else [ca])
    if hws:
        _find_entrances([ca for ca in out if ca.landuse in GATED_LANDUSE], hws)
        rest = [ca for ca in out if aisle_m2 is not None and ca.landuse in GATED_LANDUSE and not ca.gated and _big(ca, aisle_m2, aisle_kinds)]
        if rest and (aisles := aisle_rests(path, road_classes)):
            before = {id(ca): ca.area_ways for ca in rest}
            for ca in rest:
                ca.area_ways = []
            _find_entrances(rest, hws + [(w.id, list(w.nodes), ll, w.tags) for w, ll in aisles])
            for ca in rest:
                if ca.gated:
                    ca.aisles = link_aisles(ca, [w for w, _ in aisles], {n for h in hws for n in h[1]}, {n: p for w, ll in aisles for n, p in zip(w.nodes, ll)})
                else:
                    ca.area_ways = before[id(ca)]
    log.info("Firmenflächen mit Gebäude: %d (von %d Flächen), davon Firmenflächen mit Straße hinein: %d",
             len(out), len(areas), sum(ca.gated for ca in out))
    return out


# Grundstücke in Gewerbegebieten mit mehreren Firmen (split_sites): so weit (m) um das Gebäude, Abstand (m) zu den Nachbargebäuden ab
# SITE_OTHER_M2, Mindestfläche (m²) für ein Depot
SITE_REACH_M, SITE_GAP_M, SITE_OTHER_M2, SITE_MIN_M2, SITE_WALL_STEP_M = 50.0, 5.0, 400.0, 5000.0, 4.0
SITE_GATES, SITE_GATES_M = 3, 150.0    # so viele Zufahrten je Grundstück, höchstens so viel m weiter als die nächste (connect)
SITE_JOINED_M = 2.0          # Gebäude ohne Namen höchstens so weit (m) neben einem der Firma: ein weiterer Bauteil
# öffentliche Straßen begrenzen ein Grundstück, so weit (m) ab ihrer Mitte
STREET_CLASSES, SITE_STREET_M = frozenset({"primary", "secondary", "tertiary", "unclassified", "residential", "living_street"}), 5.0
_next_site_node = -1_800_000_000


def split_sites(ca: CompanyArea, buildings: list, min_m2: float, max_sites: int, streets: list = ()) -> list[CompanyArea]:
    """Ein Gewerbegebiet mit mindestens zwei benannten Firmengebäuden ab ``min_m2`` in Grundstücke teilen: je Firma die Fläche bis
    SITE_REACH_M um ihr Gebäude samt namenlosen Anbauten, soweit kein anderes Gebäude (ab SITE_OTHER_M2) näher liegt und diesseits der
    öffentlichen Straßen; höchstens ``max_sites``, die größten zuerst. So bekommt jede ein eigenes Depot statt eines für das ganze Gebiet.
    buildings: [(Ring [(lon, lat)], Tags, OSM-Weg, m²)], streets: [[(lon, lat)]]. Sonst bleibt es bei der Fläche."""
    global _next_site_node
    named, seen = [], set()
    for ring, tags, wid, area in sorted(buildings, key=lambda b: -b[3]):
        name = next((tags[k] for k in ("name", "brand", "operator") if tags.get(k)), None)
        if name is None or area < min_m2 or name.casefold() in seen:
            continue
        seen.add(name.casefold())
        named.append((ring, tags, wid, area))
    plain = {wid for _, tags, wid, _ in buildings if not any(tags.get(k) for k in ("name", "brand", "operator"))}
    if len(named) < 2:
        return [ca]
    from shapely import voronoi_polygons
    from shapely.geometry import LineString, MultiPoint, Point, Polygon
    from shapely.ops import unary_union
    from shapely.prepared import prep
    lat0 = sum(p[1] for p in ca.ring) / len(ca.ring)
    kx, ky = _local(1.0, 1.0, lat0)
    roads = [LineString([_local(lo, la, lat0) for lo, la in ll]).buffer(SITE_STREET_M) for ll in streets if len(ll) >= 2]

    def poly(ring):
        g = Polygon([_local(lo, la, lat0) for lo, la in ring])
        return g if g.is_valid else g.buffer(0)

    whole = poly(ca.ring)
    shapes = {wid: poly(ring) for ring, _, wid, area in buildings if area >= SITE_OTHER_M2}
    out = []
    for ring, tags, wid, area in named:
        if len(out) >= max_sites:
            break
        own, parts_of = poly(ring), {wid}
        while grown := {w for w, g in shapes.items() if w in plain and w not in parts_of and g.distance(own) <= SITE_JOINED_M}:
            parts_of |= grown
            own = unary_union([own] + [shapes[w].buffer(SITE_JOINED_M / 2, join_style=2) for w in grown])
        reach = own.buffer(SITE_REACH_M, join_style=2)
        others = [g for w, g in shapes.items() if w not in parts_of and own.intersection(g).area < 0.3 * g.area and g.distance(own) < 2 * SITE_REACH_M]
        site = reach.intersection(whole)
        if others:
            # näher am eigenen Gebäude als an den anderen: Voronoi-Zellen der Punkte auf den Wänden
            def rim(g):
                return [g.exterior.interpolate(k * SITE_WALL_STEP_M) for q in getattr(g, "geoms", [g]) if q.geom_type == "Polygon"
                        for g in [q] for k in range(int(q.exterior.length // SITE_WALL_STEP_M) + 1)]

            near = prep(own.buffer(1e-3))
            pts = rim(own) + [p for g in others for p in rim(g) if not near.contains(p)]
            cells = [c for c in voronoi_polygons(MultiPoint(pts), extend_to=reach.envelope).geoms if near.intersects(c)]
            mine = unary_union([c for c in cells if any(near.contains(p) and c.contains(p) for p in rim(own))])
            site = site.intersection(mine.buffer(0.01)).difference(unary_union([g.buffer(SITE_GAP_M) for g in others]))
        if roads:
            site = site.difference(unary_union(roads))
        parts = [g for g in getattr(site, "geoms", [site]) if g.geom_type == "Polygon"]
        if not parts:
            continue
        site = max(parts, key=lambda g: (round(g.intersection(own).area), g.area)).simplify(1.0)
        if site.area < SITE_MIN_M2:
            continue
        ll = [(x / kx, y / ky) for x, y in site.exterior.coords]
        refs = []
        for _ in ll[:-1]:
            refs.append(_next_site_node)
            _next_site_node -= 1
        refs.append(refs[0])
        halls = [(sum(p[0] for p in r[:-1]) / (len(r) - 1), sum(p[1] for p in r[:-1]) / (len(r) - 1), a, t.get("building"))
                 for r, t, w, a in buildings if w in parts_of]
        names = list(dict.fromkeys(tags[k] for k in COMPANY_NAME_KEYS if tags.get(k)))
        out.append(CompanyArea(
            Target(f"w{wid}", "company", refs, site=True), ca.landuse, ll, names=names,
            named=[{k: tags[k] for k in COMPANY_NAME_KEYS if tags.get(k)}
                   | {"source": "building", "tags": {k: tags[k] for k in COMPANY_CATEGORY_KEYS if tags.get(k)}}],
            tags={k: tags[k] for k in COMPANY_CATEGORY_KEYS if tags.get(k) and tags[k] != "yes"},
            buildings=halls, parent=ca, locs=dict(zip(refs, ll))))
    return out if len(out) >= 2 else [ca]


def _densify(pts, step=GATE_STEP_M):
    """Punkte entlang der Linie höchstens step m auseinander, je mit Bogenlänge ab dem Anfang."""
    out, s = [(pts[0], 0.0)], 0.0
    for a, b in zip(pts, pts[1:]):
        L = math.dist(a, b)
        k = max(1, math.ceil(L / step))
        for i in range(1, k + 1):
            t = i / k
            out.append(((a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t), s + L * t))
        s += L
    return out


def _ring_dist(pt, poly) -> float:
    """Abstand zum Umriss (m)."""
    px, py = pt
    best = math.inf
    for (x1, y1), (x2, y2) in zip(poly, poly[1:]):
        dx, dy = x2 - x1, y2 - y1
        l2 = dx * dx + dy * dy
        t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / l2))
        best = min(best, math.hypot(px - (x1 + t * dx), py - (y1 + t * dy)))
    return best


def _depth(pt, poly) -> float:
    """Abstand zum Umriss, innen positiv, außen negativ."""
    d = _ring_dist(pt, poly)
    return d if _inside(pt, poly) else -d


def _find_entrances(areas: list, hws: list) -> None:
    """Setzt CompanyArea.area_ways: Wege (hws: [(id, Knoten, [(lon, lat)], Tags)]) mit einem Punkt auf der Fläche,
    die über gemeinsame Knoten an einem Weg hängen, der mindestens GATE_OUT_M außerhalb verläuft – also von
    draußen erreichbar sind (auch über eine Straße, die knapp auf der Fläche endet, und ein Tor auf dem Umriss)."""
    from array import array

    from .osmread import Way

    cell = 0.002
    index: dict = {}
    for k, (_, _, ll, _) in enumerate(hws):
        cells = set()
        for (lo0, la0), (lo1, la1) in zip(ll, ll[1:]):
            for gx in range(int(min(lo0, lo1) // cell), int(max(lo0, lo1) // cell) + 1):
                for gy in range(int(min(la0, la1) // cell), int(max(la0, la1) // cell) + 1):
                    cells.add((gx, gy))
        for c in cells:
            index.setdefault(c, []).append(k)
    for ca in areas:
        lat0 = sum(p[1] for p in ca.ring) / len(ca.ring)
        poly = [_local(lo, la, lat0) for lo, la in ca.ring]
        lo0, lo1 = min(p[0] for p in ca.ring), max(p[0] for p in ca.ring)
        la0, la1 = min(p[1] for p in ca.ring), max(p[1] for p in ca.ring)
        cand = set()
        for gx in range(int(lo0 // cell), int(lo1 // cell) + 1):
            for gy in range(int(la0 // cell), int(la1 // cell) + 1):
                cand.update(index.get((gx, gy), ()))
        deep, out, by_node = {}, [], {}
        for k in cand:
            ds = [_depth(p, poly) for p, _ in _densify([_local(lo, la, lat0) for lo, la in hws[k][2]])]
            deep[k] = max(ds)
            if min(ds) <= -GATE_OUT_M:
                out.append(k)
            for r in hws[k][1]:
                by_node.setdefault(r, []).append(k)
        seen, todo = set(out), list(out)
        while todo:
            for r in hws[todo.pop()][1]:
                for k2 in by_node[r]:
                    if k2 not in seen:
                        seen.add(k2)
                        todo.append(k2)
        for k in sorted(seen):
            if deep[k] <= 0:
                continue
            wid, refs, _, tags = hws[k]
            nodes = array("q")
            for r in refs:
                if not nodes or nodes[-1] != r:
                    nodes.append(r)
            ca.area_ways.append((Way(id=wid, nodes=nodes, tags=dict(tags)), round(deep[k], 1)))


#: So weit (m, Weg) führen Fahrgassen höchstens von einer Firmenfläche zur nächsten Straße (link_aisles)
AISLE_LINK_M = 100.0


def aisle_rests(path: str, classes: frozenset) -> list:
    """Fahrgassen (service=parking_aisle), an Knoten mit anderen Wegen in Stücke geteilt, soweit sie zur Hälfte neben den Parkplätzen
    liegen: [(osmread.Way ohne service und oneway, [(lon, lat)])]. So stehen in OSM oft auch die Umfahrung eines Markts und die Brücke zu
    seinem Parkplatz. Auf dem Grundstück einer Firma fährt der Lkw in beide Richtungen."""
    from shapely import STRtree
    from shapely.geometry import LineString, Polygon

    from .osmread import Way, read_car_parks, read_node_locations, read_ways

    ways = read_ways(path, classes, frozenset(), frozenset())
    aisles = [w for w in ways if w.tags.get("service") == "parking_aisle"]
    if not aisles:
        return []
    count: dict = {}
    for w in ways:
        for n in w.nodes:
            count[n] = count.get(n, 0) + 1
    parks = read_car_parks(path)
    loc = read_node_locations(path, {n for w in aisles for n in w.nodes} | {n for _, refs, _ in parks for n in refs})
    lots = [Polygon([loc[n] for n in refs]).buffer(0) for _, refs, _ in parks if len(refs) >= 4 and all(n in loc for n in refs)]
    tree = STRtree(lots)
    out = []
    for w in aisles:
        cuts = [0] + [i for i in range(1, len(w.nodes) - 1) if count[w.nodes[i]] > 1] + [len(w.nodes) - 1]
        for a, b in zip(cuts, cuts[1:]):
            ll = [loc[n] for n in w.nodes[a:b + 1] if n in loc]
            if len(ll) != b - a + 1:
                continue
            ls = LineString(ll)
            if ls.length > 0 and sum(lots[i].intersection(ls).length for i in tree.query(ls)) < 0.5 * ls.length:
                out.append((Way(id=w.id, nodes=w.nodes[a:b + 1], tags={k: v for k, v in w.tags.items() if k not in ("service", "oneway")}), ll))
    return out


def link_aisles(ca: CompanyArea, aisles: list, roads: set, loc: dict, max_m: float = AISLE_LINK_M) -> list:
    """Stücke der Fahrgassen (aisles), über die die offenen Enden der Fahrgassen auf der Fläche (ca.area_ways) auf dem kürzesten Weg an eine
    Straße kommen (roads: deren Knoten), höchstens max_m."""
    own = {(w.id, w.nodes[0], w.nodes[-1]) for w, _ in ca.area_ways}
    at: dict = {}
    lat0 = next(iter(loc.values()))[1] if loc else 0.0
    for w in aisles:
        if (w.id, w.nodes[0], w.nodes[-1]) in own:
            continue
        pts = [_local(*loc[n], lat0) for n in w.nodes]
        length = sum(math.dist(a, b) for a, b in zip(pts, pts[1:]))
        for a, b in ((w.nodes[0], w.nodes[-1]), (w.nodes[-1], w.nodes[0])):
            at.setdefault(a, []).append((b, length, w))
    ends: dict = {}
    for w, _ in ca.area_ways:
        for n in (w.nodes[0], w.nodes[-1]):
            ends[n] = ends.get(n, 0) + 1
    out: dict = {}
    for n in sorted(k for k, c in ends.items() if c == 1 and k not in roads and k in at):
        heap, done, k = [(0.0, 0, n, ())], set(), 0
        while heap:
            d, _, m, way = heapq.heappop(heap)
            if m in done:
                continue
            done.add(m)
            if m in roads:
                out.update({(w.id, w.nodes[0], w.nodes[-1]): w for w in way})
                break
            for b, length, w in at.get(m, ()):
                if b not in done and d + length <= max_m:
                    k += 1
                    heapq.heappush(heap, (d + length, k, b, (*way, w)))
    return list(out.values())


def _big(ca: CompanyArea, min_m2: float, kinds: dict | None = None) -> bool:
    """Benannte Firma mit einem Gebäude ab min_m2. kinds (Profil: company_far_kinds): nur diese Arten, nach OSM-Schlüssel oder Namen der
    Fläche oder eines Gebäudes darauf, nicht nach einem Laden darin; ohne Angabe jede."""
    if not ca.names or max((b[2] for b in ca.buildings), default=0.0) < min_m2:
        return False
    return not kinds or any(
        vals.search(" | ".join(n[k] for k in COMPANY_NAME_KEYS if n.get(k))) if key == "name" else vals & set((n["tags"].get(key) or "").split(";"))
        for n in ca.named if n["source"] != "poi" for key, vals in kinds.items())


def far_companies(areas: list, lines: list, max_m: float, min_m2: float, near_m: float, kinds: dict | None = None) -> int:
    """Große Firmen, die man von der Strecke aus sieht, dürfen weiter weg sein (Target.max_m = max_m, Weg entlang der Straße): benannte
    Flächen (kinds: siehe _big) mit einem Gebäude ab min_m2 höchstens near_m (Luftlinie) neben ihr. lines: die Strecke als [(lon, lat)].
    Gibt ihre Zahl zurück."""
    from shapely import STRtree
    from shapely.geometry import LineString, Polygon

    big = [ca for ca in areas if len(ca.ring) >= 4 and _big(ca, min_m2, kinds)]
    lines = [ll for ll in lines if len(ll) >= 2]
    if not big or not lines:
        return 0
    lat0 = big[0].ring[0][1]
    tree = STRtree([LineString([_local(lo, la, lat0) for lo, la in ll]) for ll in lines])
    n = 0
    for ca in big:
        if len(tree.query(Polygon([_local(lo, la, lat0) for lo, la in ca.ring]).buffer(0), predicate="dwithin", distance=near_m)):
            ca.target.max_m = max_m
            n += 1
    return n


def read_targets(path: str) -> tuple[list[Target], set[int]]:
    targets: list[Target] = []
    need: set[int] = set()
    fp = osmium.FileProcessor(path, osmium.osm.NODE | osmium.osm.WAY)
    for o in fp:
        if not is_target(o.tags):
            continue
        svc = is_service_target(o.tags)
        if not svc and is_rest_parking(o.tags) and not (o.tags.get("landuse") in AREA_LANDUSE or "industrial" in o.tags):
            if o.is_way():
                refs = [n.ref for n in o.nodes]
                if len(refs) >= 4 and refs[0] == refs[-1]:
                    targets.append(Target(f"w{o.id}", "parking_rest", refs))
                    need.update(refs)
            continue
        if svc:
            kind = o.tags.get("amenity") if o.tags.get("amenity") in ("fuel", "parking") else o.tags.get("highway")
        else:
            kind = (o.tags.get("landuse") or o.tags.get("industrial") or o.tags.get("man_made")
                    or o.tags.get("building") or o.tags.get("craft") or o.tags.get("office") or "?")
        if o.is_node():
            targets.append(Target(f"n{o.id}", kind, [o.id], service=svc))
            need.add(o.id)
        elif o.is_way():
            refs = [n.ref for n in o.nodes]
            if len(refs) >= 4 and refs[0] == refs[-1]:
                targets.append(Target(f"w{o.id}", kind, refs, service=svc))
                need.update(refs)
    return targets, need


def _local(lon, lat, lat0):
    k = 111320.0
    return (lon * k * math.cos(math.radians(lat0)), lat * k)


def _inside(pt, poly) -> bool:
    x, y = pt
    c = False
    for (x1, y1), (x2, y2) in zip(poly, poly[1:]):
        if (y1 > y) != (y2 > y) and x < (x2 - x1) * (y - y1) / (y2 - y1 + 1e-12) + x1:
            c = not c
    return c


def _near(pt, poly, tol) -> bool:
    """Punkt höchstens tol vom Umriss entfernt (Straße entlang des Gebietsrands)."""
    px, py = pt
    for (x1, y1), (x2, y2) in zip(poly, poly[1:]):
        dx, dy = x2 - x1, y2 - y1
        l2 = dx * dx + dy * dy
        t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / l2))
        if math.hypot(px - (x1 + t * dx), py - (y1 + t * dy)) <= tol:
            return True
    return False


def connect(net, network_nodes: set[int], targets: list[Target], loc: dict, classes: frozenset,
            max_dist: float, inside: float, point_radius: float = 80.0, edge_tol: float = 40.0,
            no_start: set[int] | None = None, area_cap: float = 5000.0, via_roles: frozenset = frozenset()) -> dict:
    """Markiert Kanten als Zufahrt (Rolle 'connector'). Gibt Kennzahlen zurück. via_roles: Kanten mit
    diesen Rollen (z. B. schon markierte Zufahrten) zählen für den Weg mit, ohne neu markiert zu werden.
    Ziele mit Target.max_m dürfen so weit entfernt sein statt max_dist."""
    from .network import ROLE_CONNECTOR

    def limit(t: Target) -> float:
        return max(max_dist, t.max_m or 0.0)

    if not loc or not targets:
        return {"targets": len(targets), "connected": 0, "edges": 0}
    lat0 = sum(v[1] for v in loc.values()) / len(loc)
    xy = {n: _local(lo, la, lat0) for n, (lo, la) in loc.items()}

    def edge_len(e):
        ids = e.node_ids()
        s = 0.0
        for a, b in zip(ids, ids[1:]):
            if a in xy and b in xy:
                s += math.dist(xy[a], xy[b])
            else:
                return None
        return s

    usable = {}
    for e in net.edges:
        if (e.role is None or e.role in via_roles) and e.highway in classes:
            L = edge_len(e)
            if L is not None:
                usable[e.idx] = L

    # Ziele: Umriss bzw. Punkt, grobes Gitter zum Nachschlagen
    cell = 200.0
    grid: dict = {}
    for ti, t in enumerate(targets):
        if t.service:
            continue   # Rast-/Tankanlagen: connect_services
        pts = [xy[n] for n in t.nodes if n in xy]
        if not pts:
            continue
        t.poly = pts
        xs = [p[0] for p in pts]; ys = [p[1] for p in pts]
        pad = point_radius if len(pts) == 1 else edge_tol
        for gx in range(int((min(xs) - pad) // cell), int((max(xs) + pad) // cell) + 1):
            for gy in range(int((min(ys) - pad) // cell), int((max(ys) + pad) // cell) + 1):
                grid.setdefault((gx, gy), []).append(ti)

    # Firmenflächen mit Straße hinein (Target.gated): erreicht nur über eine Kante, die mindestens GATE_DEPTH_M
    # in die Fläche führt – nicht schon an einer Straße am Rand (keine erfundene Einfahrt). Je Kante: Ziel und
    # Bogenlänge von beiden Enden bis zum ersten so tiefen Punkt.
    gate_of: dict = {}
    gated = [ti for ti, t in enumerate(targets) if t.gated and len(t.poly) >= 4]
    # Grundstücke ohne Straße hinein (Target.site): auch über eine Straße am Rand, die dort keinen Netzknoten hat
    sites = [ti for ti, t in enumerate(targets) if t.site and not t.gated and len(t.poly) >= 4]
    if gated or sites:
        boxes = {ti: (min(p[0] for p in targets[ti].poly), min(p[1] for p in targets[ti].poly),
                      max(p[0] for p in targets[ti].poly), max(p[1] for p in targets[ti].poly)) for ti in gated}
        boxes.update({ti: (min(p[0] for p in targets[ti].poly) - edge_tol, min(p[1] for p in targets[ti].poly) - edge_tol,
                           max(p[0] for p in targets[ti].poly) + edge_tol, max(p[1] for p in targets[ti].poly) + edge_tol)
                      for ti in sites})
        for e in net.edges:
            if (e.highway not in classes or e.highway in NO_ENTRANCE_CLASSES
                    or not (e.role is None or e.role in via_roles or e.role == "taken")):
                continue
            pts = [xy.get(n) for n in e.node_ids()]
            if any(p is None for p in pts):
                continue
            x0, x1 = min(p[0] for p in pts), max(p[0] for p in pts)
            y0, y1 = min(p[1] for p in pts), max(p[1] for p in pts)
            for ti in boxes:
                b = boxes[ti]
                if x1 < b[0] or x0 > b[2] or y1 < b[1] or y0 > b[3]:
                    continue
                poly = targets[ti].poly
                smp = _densify(pts)
                arcs = [s for p, s in smp if (_inside(p, poly) and _ring_dist(p, poly) >= GATE_DEPTH_M if targets[ti].gated
                                              else _inside(p, poly) or _near(p, poly, edge_tol))]
                if arcs:
                    gate_of.setdefault(e.idx, []).append((ti, arcs[0], smp[-1][1] - arcs[-1]))

    def hit(node):
        p = xy.get(node)
        if p is None:
            return None
        for ti in grid.get((int(p[0] // cell), int(p[1] // cell)), ()):
            t = targets[ti]
            if t.gated:
                continue
            if len(t.poly) == 1:
                if math.dist(p, t.poly[0]) <= point_radius:
                    return ti
            elif _inside(p, t.poly) or _near(p, t.poly, edge_tol):
                return ti
        return None

    # Dijkstra vom Netz aus über Zufahrtsklassen; Abstand begrenzt
    # Start nur an Knoten, an denen öffentlich abgebogen werden kann (nicht mitten auf der
    # Autobahn: eine Firma neben der Autobahn ohne nahe Ausfahrt wird nicht angebunden)
    network_nodes = set(network_nodes) - (no_start or set())
    dist = {n: 0.0 for n in network_nodes}
    prev: dict = {}
    heap = [(0.0, n) for n in network_nodes]
    heapq.heapify(heap)
    reached: dict = {}            # Ziel -> (Knoten, Abstand, Kante hinein bei Firmenflächenn)
    ways_in: dict = {}            # Grundstück (Target.site) -> {Kante hinein: (Abstand, Knoten)}
    farthest = max(map(limit, targets))
    while heap:
        d, n = heapq.heappop(heap)
        if d > dist.get(n, math.inf):
            continue
        ti = hit(n)
        if ti is not None and ti not in reached:
            reached[ti] = (n, d, None)
        for ei, end in net.adjacency.get(n, ()):
            for ti, s0, s1 in gate_of.get(ei, ()):
                g = d + (s0 if end == 0 else s1)
                if ti not in reached or g < reached[ti][1]:
                    reached[ti] = (n, g, ei)
                if targets[ti].site and g < ways_in.setdefault(ti, {}).get(ei, (math.inf,))[0]:
                    ways_in[ti][ei] = (g, n)
            L = usable.get(ei)
            if L is None:
                continue
            e = net.edges[ei]
            m = net.other_end(e, end)
            nd = d + L
            if nd > farthest + inside:
                continue
            if nd < dist.get(m, math.inf):
                dist[m] = nd
                prev[m] = (n, ei)
                heapq.heappush(heap, (nd, m))

    marked: set[int] = set()

    def mark(node):
        while node in prev:
            p, ei = prev[node]
            marked.add(ei)
            node = p

    connected = 0
    for ti, (n, d, gate) in reached.items():
        most = limit(targets[ti])
        if d > most:
            continue
        connected += 1
        mark(n)
        if gate is not None:
            marked.add(gate)
            # Grundstück: auch die nächsten anderen Zufahrten, der Writer sucht sich die passende für das Depot aus
            for ei2, (g2, n2) in sorted(ways_in.get(ti, {}).items(), key=lambda kv: kv[1][0])[:SITE_GATES]:
                if g2 <= min(most, d + SITE_GATES_M):
                    mark(n2)
                    marked.add(ei2)
        t = targets[ti]
        t.reach = d
        if len(t.poly) > 1:
            # ganzes Gebiet: alle Zufahrtsstraßen im/am Umriss, die vom Eintritt aus
            # zusammenhängend erreichbar sind (höchstens area_cap Meter)
            seen, todo, total = {n}, [n], 0.0
            while todo:
                a = todo.pop()
                for ei, end in net.adjacency.get(a, ()):
                    L = usable.get(ei)
                    if L is None or ei in marked:
                        continue
                    b = net.other_end(net.edges[ei], end)
                    pb = xy.get(b)
                    if pb is None or not (_inside(pb, t.poly) or _near(pb, t.poly, edge_tol)):
                        continue
                    if total + L > area_cap:
                        continue
                    marked.add(ei); total += L
                    if b not in seen:
                        seen.add(b); todo.append(b)
        if False:
            best, bd = n, d
            for m, dm in dist.items():
                if d < dm <= d + inside and dm > bd and _inside(xy[m], t.poly):
                    k = m
                    while k in prev and k != n:
                        k = prev[k][0]
                    if k == n:
                        best, bd = m, dm
            mark(best)
    for ei in marked:
        if net.edges[ei].role is None:
            net.edges[ei].role = ROLE_CONNECTOR
    log.info("Zufahrten: %d von %d Zielen angebunden, %d Kanten (nutzbar %d, erreicht %d Knoten, Start %d)", connected, len(targets), len(marked), len(usable), len(dist), len(network_nodes))
    out = {"targets": len(targets), "connected": connected, "edges": len(marked)}
    if gated:
        ok = sum(1 for ti in gated if ti in reached and reached[ti][1] <= limit(targets[ti]))
        log.info("Firmenflächen mit Straße hinein: %d, davon über sie angebunden: %d", len(gated), ok)
        out["gated"], out["gated_connected"] = len(gated), ok
    return out


def connect_services(net, network_nodes: set[int], targets: list[Target], loc: dict, classes: frozenset,
                     max_dist: float, point_radius: float = 80.0, edge_tol: float = 40.0,
                     area_cap: float = 5000.0) -> dict:
    """Rast- und Tankanlagen anbinden (Rolle 'connector').

    Anders als bei Firmen: Start an jedem Netzknoten, auch auf der Autobahnfahrbahn (Rast-
    anlagen hängen direkt an ihr), und alle Zu- und Abfahrten innerhalb max_dist werden
    aufgenommen – so bleibt die Schleife durch Tankstelle oder Parkplatz befahrbar.
    """
    from .network import ROLE_CONNECTOR

    svc = [t for t in targets if t.service]
    if not loc or not svc:
        return {"targets": len(svc), "connected": 0, "edges": 0}
    lat0 = sum(v[1] for v in loc.values()) / len(loc)
    xy = {n: _local(lo, la, lat0) for n, (lo, la) in loc.items()}

    def edge_len(e):
        ids = e.node_ids()
        s = 0.0
        for a, b in zip(ids, ids[1:]):
            if a not in xy or b not in xy:
                return None
            s += math.dist(xy[a], xy[b])
        return s

    usable = {}
    for e in net.edges:
        if e.role is None and e.highway in classes:
            L = edge_len(e)
            if L is not None:
                usable[e.idx] = L
    road_nodes = set()
    for ei in usable:
        road_nodes.update(net.edges[ei].node_ids())
    road_nodes |= set(network_nodes)

    marked: set[int] = set()
    connected = 0
    for t in svc:
        pts = [xy[n] for n in t.nodes if n in xy]
        if not pts:
            continue
        if len(pts) == 1:
            c = pts[0]
            def inside(p, c=c):
                return math.dist(p, c) <= point_radius
        else:
            poly = pts
            xs = [p[0] for p in poly]; ys = [p[1] for p in poly]
            bb = (min(xs) - edge_tol, min(ys) - edge_tol, max(xs) + edge_tol, max(ys) + edge_tol)
            def inside(p, poly=poly, bb=bb):
                return (bb[0] <= p[0] <= bb[2] and bb[1] <= p[1] <= bb[3]
                        and (_inside(p, poly) or _near(p, poly, edge_tol)))
        seeds = [n for n in road_nodes if n in xy and inside(xy[n])]
        if not seeds:
            continue
        # ganze Anlage: zusammenhängende Straßen im/am Umriss
        area_edges: set[int] = set()
        seen, todo, total = set(seeds), list(seeds), 0.0
        while todo:
            a = todo.pop()
            for ei, end in net.adjacency.get(a, ()):
                L = usable.get(ei)
                if L is None or ei in area_edges:
                    continue
                b = net.other_end(net.edges[ei], end)
                if b not in xy or not inside(xy[b]) or total + L > area_cap:
                    continue
                area_edges.add(ei); total += L
                if b not in seen:
                    seen.add(b); todo.append(b)
        # alle Wege von der Anlage zum Netz (höchstens max_dist), nicht durch das Netz hindurch
        dist = {n: 0.0 for n in seen}
        prev: dict = {}
        heap = [(0.0, n) for n in seen]
        heapq.heapify(heap)
        hits = []
        while heap:
            d, n = heapq.heappop(heap)
            if d > dist.get(n, math.inf):
                continue
            if n in network_nodes:
                hits.append(n)
                continue
            for ei, end in net.adjacency.get(n, ()):
                L = usable.get(ei)
                if L is None:
                    continue
                m = net.other_end(net.edges[ei], end)
                nd = d + L
                if nd <= max_dist and nd < dist.get(m, math.inf):
                    dist[m] = nd
                    prev[m] = (n, ei)
                    heapq.heappush(heap, (nd, m))
        if not hits:
            continue
        connected += 1
        marked |= area_edges
        anchors = set(network_nodes)
        for h in hits:
            node = h
            while node in prev:
                p, ei = prev[node]
                marked.add(ei)
                anchors.add(node)
                node = p
            anchors.add(node)
        # weitere Zu-/Abfahrten der Anlage: jede Straße, die aus ihr hinausführt und nach
        # höchstens max_dist auf das Netz oder die schon gewählte Zufahrt trifft (Schleife)
        for a in list(seen):
            for ei, end in net.adjacency.get(a, ()):
                if ei in marked or usable.get(ei) is None:
                    continue
                b = net.other_end(net.edges[ei], end)
                if b in seen:
                    continue
                d0 = usable[ei]
                if b in anchors:
                    marked.add(ei)
                    continue
                dist2 = {b: d0}
                prev2: dict = {}
                heap2 = [(d0, b)]
                found = None
                while heap2:
                    d, n = heapq.heappop(heap2)
                    if d > dist2.get(n, math.inf):
                        continue
                    if n in anchors:
                        found = n
                        break
                    for ej, en in net.adjacency.get(n, ()):
                        L = usable.get(ej)
                        if L is None:
                            continue
                        m = net.other_end(net.edges[ej], en)
                        if m in seen:
                            continue
                        nd = d + L
                        if nd <= max_dist and nd < dist2.get(m, math.inf):
                            dist2[m] = nd
                            prev2[m] = (n, ej)
                            heapq.heappush(heap2, (nd, m))
                if found is None:
                    continue
                marked.add(ei)
                node = found
                while node in prev2:
                    p, ej = prev2[node]
                    marked.add(ej)
                    anchors.add(node)
                    node = p
    for ei in marked:
        net.edges[ei].role = ROLE_CONNECTOR
    log.info("Rast-/Tankanlagen: %d von %d angebunden, %d Kanten", connected, len(svc), len(marked))
    return {"targets": len(svc), "connected": connected, "edges": len(marked)}
