# SPDX-License-Identifier: GPL-3.0-or-later
"""OSM-Daten lesen (pyosmium).

Zwei Durchläufe über die Datei:
  1. Wege mit highway-Tag der benötigten Klassen (nur Knoten-IDs, keine Koordinaten).
  2. Koordinaten nur für die Knoten, die nach der Auswahl wirklich gebraucht werden.

So bleibt der Speicherbedarf klein, auch wenn die Eingabedatei groß ist.
"""
from __future__ import annotations

import logging
import re
from array import array
from dataclasses import dataclass
from typing import Iterable

import osmium

log = logging.getLogger(__name__)

# Tags, die später gebraucht werden. Alles andere wird verworfen.
KEPT_TAGS = (
    "highway", "ref", "name", "oneway", "junction", "lanes", "lanes:forward",
    "lanes:backward", "maxspeed", "bridge", "tunnel", "layer", "service", "shoulder", "width",
    "sidewalk", "surface", "sidewalk:both", "sidewalk:left", "sidewalk:right", "footway", "cycleway", "path",
    "maxspeed:forward", "maxspeed:backward", "source:maxspeed", "maxspeed:type",
    "source:maxspeed:forward", "source:maxspeed:backward", "maxheight", "maxheight:physical",
    "lane_markings", "overtaking", "informal",
)

_ALLOWED_VEHICLE_VALUES = frozenset({"yes", "designated", "permissive", "destination"})


@dataclass
class Way:
    id: int
    nodes: array  # array('q') mit OSM-Knoten-IDs
    tags: dict


RESTRICTED_ACCESS = frozenset({"no", "private"})


_CLOSED_VEHICLE_VALUES = frozenset({"no", "private", "agricultural", "forestry", "agricultural;forestry"})


def restricted_access(tags) -> str | None:
    """Kfz-Zugang gesperrt: access=no|private ohne Freigabe für Kfz (Wert des Tags), oder Pkw ausdrücklich
    gesperrt (motorcar, sonst motor_vehicle, sonst vehicle = no/private/agricultural/forestry → "no"); sonst None."""
    for k in ("motorcar", "motor_vehicle", "vehicle"):
        v = tags.get(k)
        if v in _ALLOWED_VEHICLE_VALUES:
            return None
        if v in _CLOSED_VEHICLE_VALUES:
            return "no"
    value = tags.get("access")
    if value in RESTRICTED_ACCESS:
        return value
    return None


def _excluded(tags, exclude_access: frozenset, exclude_service: frozenset) -> bool:
    if tags.get("area") == "yes":
        return True
    if tags.get("access") in exclude_access:
        if not any(tags.get(k) in _ALLOWED_VEHICLE_VALUES
                   for k in ("motor_vehicle", "motorcar", "vehicle")):
            return True
    if tags.get("highway") == "service" and tags.get("service") in exclude_service:
        return True
    return False


def read_ways(path: str, classes: frozenset, exclude_access: frozenset = frozenset(),
              exclude_service: frozenset = frozenset()) -> list[Way]:
    """Liest alle Wege, deren highway-Wert in `classes` liegt."""
    ways: list[Way] = []
    skipped = 0
    fp = osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.KeyFilter("highway"))
    for w in fp:
        hw = w.tags.get("highway")
        if hw not in classes:
            continue
        if _excluded(w.tags, exclude_access, exclude_service):
            skipped += 1
            continue
        refs = array("q")
        last = None
        for n in w.nodes:
            if n.ref != last:  # doppelte aufeinanderfolgende Knoten (Datenfehler) entfernen
                refs.append(n.ref)
                last = n.ref
        if len(refs) < 2:
            continue
        tags = {k: w.tags.get(k) for k in KEPT_TAGS if k in w.tags}
        # nur gesperrter Zugang wird gemerkt (sonst teilten access=yes/destination die Läufe)
        restricted = restricted_access(w.tags)
        if restricted:
            tags["access"] = restricted
        ways.append(Way(id=w.id, nodes=refs, tags=tags))
    log.info("%d Wege gelesen, %d wegen Zugang/Art ausgeschlossen", len(ways), skipped)
    return ways


# Gleise laufen intern als Pseudo-Straßenklasse (highway-Feld der Wege und Läufe), damit sie
# dieselben Wege durch Ketten, Höhen und Zwischenformat nehmen wie Straßen
RAIL_CLASS = "railway"
RAIL_KEPT_TAGS = ("railway", "usage", "service", "tracks", "electrified", "bridge", "tunnel", "layer",
                  "ref", "name", "maxspeed", "railway:preferred_direction", "gauge")


def rail_tags(tags) -> dict:
    """Tags eines Gleises im Format der Straßenwege: highway = RAIL_CLASS, lanes = Gleiszahl (OSM
    tracks, sonst 1), oneway nach railway:preferred_direction (nur eingleisig; die SCS-Vorlage für ein
    Gleis hat eine Fahrspur, KI-Züge fahren dort in Kettenrichtung)."""
    out = {k: tags.get(k) for k in RAIL_KEPT_TAGS if tags.get(k) is not None}
    out["highway"] = RAIL_CLASS
    if tags.get("railway") == "disused":
        out["service"] = "disused"      # stillgelegt: Gleis ohne Züge, gleich welcher Art es war
    try:
        tracks = int(str(tags.get("tracks", "1")).split(";")[0].strip())
    except ValueError:
        tracks = 1
    out["lanes"] = str(max(tracks, 1))
    pref = tags.get("railway:preferred_direction")
    if tracks <= 1 and pref in ("forward", "backward"):
        out["oneway"] = "yes" if pref == "forward" else "-1"
    return out


def read_railways(path: str, kinds: frozenset, exclude_service: frozenset = frozenset()) -> list[Way]:
    """Gleise (railway=<kinds>, ohne service=<exclude_service>, ohne area=yes) als Wege mit
    rail_tags."""
    ways: list[Way] = []
    skipped = 0
    fp = osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.KeyFilter("railway"))
    for w in fp:
        if w.tags.get("railway") not in kinds or w.tags.get("area") == "yes":
            continue
        if w.tags.get("service") in exclude_service and w.tags.get("railway") != "disused":
            skipped += 1
            continue
        refs = array("q")
        last = None
        for n in w.nodes:
            if n.ref != last:
                refs.append(n.ref)
                last = n.ref
        if len(refs) < 2:
            continue
        ways.append(Way(id=w.id, nodes=refs, tags=rail_tags(w.tags)))
    log.info("%d Gleise gelesen, %d Neben-/Rangiergleise ausgeschlossen", len(ways), skipped)
    return ways


AREA_KINDS = frozenset({"motorway", "motorway_link", "trunk", "trunk_link", "emergency", "shoulder"})


def read_areas(path: str, kinds: frozenset = AREA_KINDS) -> list[tuple[int, str, list[int]]]:
    """Fahrbahnflächen (area:highway=…, geschlossene Wege): [(Weg-ID, Art, Knoten-IDs)].

    Nur für die Prüfung der Lage im Writer; Multipolygone werden nicht gelesen.
    """
    out = []
    fp = osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.KeyFilter("area:highway"))
    for w in fp:
        kind = w.tags.get("area:highway")
        if kind not in kinds:
            continue
        refs = [n.ref for n in w.nodes]
        if len(refs) >= 4 and refs[0] == refs[-1]:
            out.append((w.id, kind, refs))
    log.info("%d Fahrbahnflächen (area:highway) gelesen", len(out))
    return out


STATION_KINDS = ("fuel", "services", "rest_area")


def _car_only(maxweight: str | None) -> bool:
    """maxweight unter 7,5 t (Angabe in Tonnen, auch „3.5 t“ oder „3500 kg“): kein Platz für Lkw."""
    m = re.match(r"\s*([0-9]+(?:[.,][0-9]+)?)\s*(kg|t)?\s*$", maxweight or "", re.I)
    if not m:
        return False
    tons = float(m[1].replace(",", ".")) / (1000 if (m[2] or "").lower() == "kg" else 1)
    return tons < 7.5


def read_stations(path: str) -> list[tuple[str, str, list[int]]]:
    """Tankstellen (amenity=fuel), Rastanlagen (highway=services|rest_area), Parkplätze (amenity=parking,
    öffentlich, ebenerdig, Lkw nicht verboten; parking_hgv bei hgv=yes|designated) und Ampeln
    (Knoten highway=traffic_signals):
    [(ID "w…"/"n…", Art, Knoten-IDs)] – geschlossene Wege als Umriss, Knoten als Punkt."""
    out = []
    fp = osmium.FileProcessor(path, osmium.osm.NODE | osmium.osm.WAY)
    for o in fp:
        t = o.tags
        kind = "fuel" if t.get("amenity") == "fuel" else t.get("highway") if t.get("highway") in ("services", "rest_area") else None
        if kind is None and o.is_way() and t.get("amenity") == "parking" \
                and t.get("access") not in ("private", "no", "permit", "customers") \
                and t.get("parking") not in ("underground", "multi-storey", "rooftop") and t.get("hgv") != "no" \
                and not _car_only(t.get("maxweight")):
            # Parkplatz (Fläche): der Writer setzt bei ausreichender Größe einen Lkw-Parkplatz-Auslöser
            kind = "parking_hgv" if t.get("hgv") in ("yes", "designated") else "parking"
        if kind is None and o.is_node() and t.get("highway") == "traffic_signals":
            # Fußgängerampel, deren Knoten zugleich als Ampel der Straße getaggt ist: Sie regelt den Überweg, nicht die Einmündung daneben
            kind = "traffic_signals" if t.get("crossing", "no") == "no" else "pedestrian_signals"
        # Zebrastreifen (der Writer setzt am Kreuzungs-Prefab den Zusatzteil _crosswalk)
        if kind is None and o.is_node() and (t.get("crossing:markings") == "zebra" or t.get("crossing") == "zebra"
                                             or t.get("crossing_ref") == "zebra"):
            kind = "zebra_crossing"
        # andere Markierung (lines, dashes, surface …): Der Writer lässt an Feldwegkreuzungen ohne Markierung die Zusatzteile weg
        elif kind is None and o.is_node() and t.get("crossing:markings", "no") != "no":
            kind = "marked_crossing"
        if kind is None:
            continue
        if o.is_node():
            out.append((f"n{o.id}", kind, [o.id]))
        elif o.is_way():
            refs = [n.ref for n in o.nodes]
            if len(refs) >= 4 and refs[0] == refs[-1]:
                out.append((f"w{o.id}", kind, refs))
    log.info("%d Tankstellen/Rastanlagen/Parkplätze/Ampeln gelesen", len(out))
    return out


CAR_PARK_LEVELS = ("underground", "multi-storey", "rooftop")


def read_car_parks(path: str) -> list[tuple[int, list[int], dict]]:
    """Ebenerdige Parkplätze (amenity=parking als geschlossener Weg, parking nicht underground/multi-storey/rooftop),
    auch Kundenparkplätze und private: [(Weg-ID, Knoten-IDs, {surface, access, parking, name})] – der Writer
    belegt sie auf Firmenflächen mit Untergrund und Stellplätzen."""
    out = []
    fp = osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.KeyFilter("amenity"))
    for w in fp:
        t = w.tags
        if t.get("amenity") != "parking" or t.get("parking") in CAR_PARK_LEVELS:
            continue
        refs = [n.ref for n in w.nodes]
        if len(refs) >= 4 and refs[0] == refs[-1]:
            out.append((w.id, refs, {k: t.get(k) for k in ("surface", "access", "parking", "name") if t.get(k)}))
    log.info("%d ebenerdige Parkplätze (Flächen) gelesen", len(out))
    return out


# Möbel auf Rastplätzen: Schlüssel, Wert → Art im Zwischenformat
REST_FURNITURE = {("leisure", "picnic_table"): "picnic_table", ("amenity", "bench"): "bench"}
REST_LOT_TAGS = ("hgv", "capacity", "capacity:hgv", "surface")


def read_rest_areas(path: str) -> tuple[list, list, list]:
    """Rastplätze (highway=rest_area als geschlossener Weg): ([(Weg-ID, Knoten-IDs, Tags)], ebenerdige öffentliche
    Parkplätze [(Weg-ID, Knoten-IDs, Tags)], Möbel [(Knoten-ID, Art, (lon, lat))]). Ohne Rastplatz bleibt alles leer."""
    areas, lots = [], []
    for w in osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.KeyFilter("highway", "amenity")):
        t = w.tags
        rest = t.get("highway") == "rest_area"
        lot = t.get("amenity") == "parking" and t.get("parking") not in CAR_PARK_LEVELS \
            and t.get("access") not in ("private", "no")
        if not rest and not lot:
            continue
        refs = [n.ref for n in w.nodes]
        if len(refs) < 4 or refs[0] != refs[-1]:
            continue
        keys = ("name",) if rest else REST_LOT_TAGS
        (areas if rest else lots).append((w.id, refs, {k: t.get(k) for k in keys if t.get(k)}))
    if not areas:
        return [], [], []
    furniture = []
    for n in osmium.FileProcessor(path, osmium.osm.NODE).with_filter(osmium.filter.KeyFilter("leisure", "amenity")):
        kind = next((v for (k, val), v in REST_FURNITURE.items() if n.tags.get(k) == val), None)
        if kind and n.location.valid():
            furniture.append((n.id, kind, (n.location.lon, n.location.lat)))
    log.info("%d Rastplätze gelesen", len(areas))
    return areas, lots, furniture


def read_node_locations(path: str, node_ids: Iterable[int]) -> dict[int, tuple[float, float]]:
    """Liefert {Knoten-ID: (lon, lat)} für die angefragten Knoten.

    Fehlende Knoten (z. B. außerhalb eines zugeschnittenen Ausschnitts) fehlen
    einfach im Ergebnis.
    """
    ids = set(node_ids)
    if not ids:
        return {}
    out: dict[int, tuple[float, float]] = {}
    fp = osmium.FileProcessor(path, osmium.osm.NODE).with_filter(osmium.filter.IdFilter(ids))
    for n in fp:
        if n.location.valid():
            out[n.id] = (n.location.lon, n.location.lat)
    missing = len(ids) - len(out)
    if missing:
        log.info("%d von %d Knoten ohne Koordinate (außerhalb des Ausschnitts?)", missing, len(ids))
    return out
