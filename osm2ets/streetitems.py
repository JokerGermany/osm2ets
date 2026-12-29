# SPDX-License-Identifier: GPL-3.0-or-later
"""Kleine Objekte an der Straße aus OSM: Bushaltestellen, Straßenlaternen, Briefkästen, Wertstoffcontainer, Hydranten und
Notrufsäulen. Dazu die Fahrstreifen mit Abbiegepfeilen (turn:lanes).

Hier werden nur Lage und Angaben gelesen; Modell, Drehung und Abstand zur Fahrbahn wählt der Writer."""
from __future__ import annotations

import math
import re

import numpy as np
import osmium

#: (Schlüssel, Wert) → Art
KINDS = {("highway", "bus_stop"): "bus_stop", ("highway", "street_lamp"): "street_lamp", ("amenity", "post_box"): "post_box",
         ("amenity", "recycling"): "recycling", ("emergency", "fire_hydrant"): "hydrant", ("emergency", "phone"): "emergency_phone"}
#: Wartehäuschen (amenity=shelter, shelter_type=public_transport) gehören zur nächsten Haltestelle bis so weit (m)
SHELTER_REACH_M = 30.0
_CARDINAL = {n: i * 22.5 for i, n in enumerate(("N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW",
                                                "NNW"))}
#: Richtungen eines Fahrstreifens in turn:lanes, die einen Pfeil bekommen; alles andere (none, reverse …) nicht
TURNS = {"through": "through", "left": "left", "slight_left": "left", "sharp_left": "left", "right": "right", "slight_right": "right",
         "sharp_right": "right", "merge_to_left": "merge_left", "merge_to_right": "merge_right"}


def kind_of(tags) -> str | None:
    """Art des Objekts oder None. Wertstoffhöfe (recycling_type=centre) sind keine Container am Straßenrand, Unterflurhydranten
    (fire_hydrant:type=underground) sieht man nicht."""
    kind = next((v for (k, w), v in KINDS.items() if tags.get(k) == w), None)
    if kind == "recycling" and tags.get("recycling_type") == "centre":
        return None
    if kind == "hydrant" and tags.get("fire_hydrant:type") in ("underground", "wall", "pipe", "pond"):
        return None
    return kind


def bearing(raw) -> float | None:
    """direction=* als Grad im Uhrzeigersinn ab Nord: „135“, „SE“; sonst None (auch forward/backward)."""
    s = str(raw or "").strip()
    if s.upper() in _CARDINAL:
        return _CARDINAL[s.upper()]
    try:
        v = float(s)
    except ValueError:
        return None
    return v % 360 if math.isfinite(v) else None


def turn_lanes(raw) -> list[list[str]] | None:
    """turn:lanes „left|through;right“ → je Fahrstreifen von links [["left"], ["through", "right"]]; None, wenn kein Fahrstreifen einen
    Pfeil hat."""
    lanes = []
    for part in str(raw or "").split("|"):
        turns: list[str] = []
        for t in part.split(";"):
            v = TURNS.get(t.strip())
            if v and v not in turns:
                turns.append(v)
        lanes.append(turns)
    return lanes if any(lanes) else None


def way_turns(tags) -> dict:
    """Abbiegepfeile eines Wegs je Fahrtrichtung bezogen auf die Wegrichtung: {"forward": [[…], …], "backward": …}."""
    plain = "backward" if tags.get("oneway") in ("-1", "reverse") else "forward"
    out = {}
    for key, side in (("turn:lanes", plain), ("turn:lanes:forward", "forward"), ("turn:lanes:backward", "backward")):
        lanes = turn_lanes(tags.get(key))
        if lanes:
            out[side] = lanes
    return out


def _center(ring) -> tuple[float, float]:
    """Schwerpunkt der Eckpunkte (lon, lat) einer kleinen Fläche."""
    pts = ring[:-1] if len(ring) > 1 and ring[0] == ring[-1] else ring
    return sum(p[0] for p in pts) / len(pts), sum(p[1] for p in pts) / len(pts)


def street_item_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, kind, position [x, z], bearing, …}] in Spielkoordinaten (z = Süden).

    bearing: direction=* in Grad ab Nord oder null. Bushaltestellen: shelter (Wartehäuschen vorhanden) und shelter_position (Lage [x, z],
    wenn es ein eigenes Objekt ist, sonst null), bench und bin (Bank, Abfalleimer), timetable (Aushang, nur mit departures_board=no nicht); Container: materials (Wertstoffe aus recycling:*=yes)."""
    found: dict[str, tuple] = {}
    shelters: list[tuple] = []
    for o in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        t = o.tags
        kind = kind_of(t) if len(t) else None
        shelter = t.get("amenity") == "shelter" and t.get("shelter_type") == "public_transport"
        if kind is None and not shelter:
            continue
        if o.is_node():
            if not o.location.valid():
                continue
            at = (o.location.lon, o.location.lat)
        else:
            pts = [(nd.lon, nd.lat) for nd in o.nodes if nd.location.valid()]
            if len(pts) < 3:
                continue
            at = _center(pts)
        if shelter:
            shelters.append(at)
            continue
        found[f"{'n' if o.is_node() else 'w'}{o.id}"] = (kind, at, dict(t))
    s = profile.scale_h

    def game(pts):
        if not pts:
            return np.zeros((0, 2))
        xy = projector.forward(np.array([p[0] for p in pts], float), np.array([p[1] for p in pts], float)) / s
        return np.column_stack([xy[:, 0], -xy[:, 1]])

    keys = sorted(found, key=lambda k: (found[k][0], k))
    pos = game([found[k][1] for k in keys])
    huts = game(shelters)
    # jedes Wartehäuschen gehört zur nächsten Haltestelle
    stops = [i for i, k in enumerate(keys) if found[k][0] == "bus_stop"]
    hut_of: dict[int, list] = {}
    for h in huts:
        best = min(stops, key=lambda i: math.dist(pos[i], h), default=None)
        if best is not None and math.dist(pos[best], h) * s <= SHELTER_REACH_M:
            hut_of.setdefault(best, []).append(h)
    out = []
    for i, k in enumerate(keys):
        kind, _, t = found[k]
        e = {"osm": k, "kind": kind, "position": [round(float(pos[i][0]), 2), round(float(pos[i][1]), 2)], "bearing": bearing(t.get("direction"))}
        if kind == "bus_stop":
            near = min(hut_of.get(i, []), key=lambda h: math.dist(pos[i], h), default=None)
            e["shelter"] = near is not None or t.get("shelter") == "yes"
            e["shelter_position"] = [round(float(near[0]), 2), round(float(near[1]), 2)] if near is not None else None
            e["bench"], e["bin"] = (t.get(k) not in (None, "no") for k in ("bench", "bin"))
            e["timetable"] = t.get("departures_board") != "no"
        elif kind == "recycling":
            e["materials"] = sorted(re.sub(r"^recycling:", "", x) for x, v in t.items() if x.startswith("recycling:") and v == "yes")
        out.append(e)
    by_kind: dict[str, int] = {}
    for e in out:
        by_kind[e["kind"]] = by_kind.get(e["kind"], 0) + 1
    return out, {"read": len(out), "by_kind": by_kind}


#: So nah (m) an der Mitte eines Kreisverkehrs gehört ein Fußweg zu ihm; weiter reicht das Prefab mit seinen Armen nicht
ROUND_PATH_M = 36.0


def round_path_entries(input_path: str, profile, projector, roads: list) -> list:
    """[{osm, points [[x, z], …]}] – Fuß- und Radwege, die an einem Kreisverkehr der Karte um eine Ecke führen und nicht selbst in der Karte
    liegen (von der Strecke aus nicht zu sehen). Der Writer baut dort den Gehweg am Rand seines Prefabs. Ohne Überwege."""
    rings: dict = {}
    for r in roads:
        for run in r["runs"]:
            if run.get("roundabout"):
                for w in run.get("osm_ways") or []:
                    rings.setdefault(w, []).extend(r["points"][run["from"]:run["to"] + 1])
    if not rings:
        return []
    mids = [((min(p[0] for p in q) + max(p[0] for p in q)) / 2, (min(p[2] for p in q) + max(p[2] for p in q)) / 2) for q in rings.values()]
    shown = {w for r in roads for run in r["runs"] for w in run.get("osm_ways") or []}
    out = []
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not w.is_way() or w.id in shown or w.tags.get("highway") not in ("footway", "path", "cycleway") or "crossing" in (w.tags.get("footway"), w.tags.get("cycleway"), w.tags.get("path")):
            continue
        pts = [(nd.lon, nd.lat) for nd in w.nodes if nd.location.valid()]
        if len(pts) < 2:
            continue
        xy = projector.forward(np.array([p[0] for p in pts], float), np.array([p[1] for p in pts], float)) / profile.scale_h
        line = [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]
        if any(math.dist(m, p) < ROUND_PATH_M for m in mids for p in line):
            out.append({"osm": f"w{w.id}", "points": line})
    return sorted(out, key=lambda e: int(e["osm"][1:]))


#: Abbiege-Beschränkungen, die der Writer kennt (Wenden und Geradeaus lassen sich mit keinem Prefab ausdrücken, bleiben aber lesbar)
TURN_KINDS = ("no_left_turn", "no_right_turn", "no_straight_on", "no_u_turn", "only_left_turn", "only_right_turn", "only_straight_on")


def turn_restriction_entries(input_path: str, roads: list) -> list:
    """[{osm, kind, node, from [Wege], to [Wege]}] – Abbiege-Relationen (type=restriction) mit einem Knoten als via, deren Wege in der Karte
    liegen. restriction:hgv geht vor; gilt eine Beschränkung für Lkw nicht (except=hgv) oder nur zeitweise (:conditional), fehlt sie."""
    shown = {w for r in roads for run in r["runs"] for w in run.get("osm_ways") or []}
    out = []
    for rel in osmium.FileProcessor(input_path, osmium.osm.RELATION):
        if not rel.is_relation() or rel.tags.get("type") != "restriction":
            continue
        kind = rel.tags.get("restriction:hgv") or rel.tags.get("restriction")
        if kind not in TURN_KINDS or "hgv" in re.split(r"\s*;\s*", rel.tags.get("except") or ""):
            continue
        ways: dict = {"from": [], "to": []}
        via = []
        for m in rel.members:
            if m.role == "via":
                via.append((m.type, m.ref))
            elif m.role in ways and m.type == "w":
                ways[m.role].append(m.ref)
        if len(via) != 1 or via[0][0] != "n" or not ways["from"] or not ways["to"] or not shown.issuperset(ways["from"] + ways["to"]):
            continue
        out.append({"osm": f"r{rel.id}", "kind": kind, "node": via[0][1], "from": ways["from"], "to": ways["to"]})
    return sorted(out, key=lambda e: int(e["osm"][1:]))


def wall_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, barrier, wall, material, height, layer, points [[x, z], …]}] – Mauern (barrier=wall), Stützmauern (retaining_wall, rechts tiefer) und Zäune (fence) in Wegrichtung, Spielkoordinaten (z = Süden).

    wall: wall=* (noise_barrier, stone_wall, …) bzw. fence_type=*, height in Metern; fehlende Angaben sind null. Welches Modell und wo Platz ist, entscheidet der
    Writer. Umgrenzte Flächen (area=yes) sind keine Linien und fehlen."""
    out, length = [], 0.0
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not w.is_way() or w.tags.get("barrier") not in ("wall", "retaining_wall", "fence") or w.tags.get("area") == "yes":
            continue
        pts = [(nd.lon, nd.lat) for nd in w.nodes if nd.location.valid()]
        if len(pts) < 2:
            continue
        xy = projector.forward(np.array([p[0] for p in pts], float), np.array([p[1] for p in pts], float)) / profile.scale_h
        line = [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]
        m = re.match(r"\s*(\d+(?:[.,]\d+)?)\s*m?\s*$", w.tags.get("height") or "")
        layer = w.tags.get("layer") or "0"
        length += sum(math.dist(a, b) for a, b in zip(line, line[1:]))
        out.append({"osm": f"w{w.id}", "barrier": w.tags.get("barrier"), "wall": w.tags.get("fence_type" if w.tags.get("barrier") == "fence" else "wall"), "material": w.tags.get("material"),
                    "height": float(m[1].replace(",", ".")) if m else None, "layer": int(layer) if re.fullmatch(r"-?\d+", layer) else 0, "points": line})
    out.sort(key=lambda e: int(e["osm"][1:]))
    return out, {"read": len(out), "length_m": round(length)}


def level_crossing_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, position [x, z], barrier, light, saltire}] – Bahnübergänge (railway=level_crossing); barrier: crossing:barrier oder null."""
    found = [(o.id, o.location.lon, o.location.lat, dict(o.tags)) for o in osmium.FileProcessor(input_path, osmium.osm.NODE)
             if len(o.tags) and o.tags.get("railway") == "level_crossing" and o.location.valid()]
    if not found:
        return [], {"read": 0}
    xy = projector.forward(np.array([f[1] for f in found], float), np.array([f[2] for f in found], float)) / profile.scale_h
    out = [{"osm": f"n{i}", "position": [round(float(x), 2), round(float(-y), 2)], "barrier": t.get("crossing:barrier"),
            "light": t.get("crossing:light") == "yes", "saltire": t.get("crossing:saltire") == "yes"} for (i, _, _, t), (x, y) in zip(found, xy)]
    out.sort(key=lambda e: int(e["osm"][1:]))
    return out, {"read": len(out)}


#: barrier=* der Tore, Schranken und Drehkreuze
GATES = ("gate", "lift_gate", "full-height_turnstile")


def gate_entries(input_path: str, profile, projector) -> tuple[list, dict]:
    """[{osm, kind, position [x, z]}] – Tore, Schranken und mannshohe Drehkreuze (``GATES``); Wege stehen mit ihrer Mitte."""
    found = []
    for o in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        kind = o.tags.get("barrier") if len(o.tags) else None
        if kind not in GATES:
            continue
        if o.is_node():
            if o.location.valid():
                found.append((f"n{o.id}", kind, o.location.lon, o.location.lat))
        else:
            pts = [(nd.lon, nd.lat) for nd in o.nodes if nd.location.valid()]
            if len(pts) >= 2:
                a, b = pts[(len(pts) - 1) // 2], pts[len(pts) // 2]
                found.append((f"w{o.id}", kind, (a[0] + b[0]) / 2, (a[1] + b[1]) / 2))
    found.sort(key=lambda f: (f[0][0], int(f[0][1:])))
    if not found:
        return [], {"read": 0, "by_kind": {}}
    xy = projector.forward(np.array([f[2] for f in found]), np.array([f[3] for f in found])) / profile.scale_h
    out = [{"osm": f[0], "kind": f[1], "position": [round(float(x), 2), round(float(-y), 2)]} for f, (x, y) in zip(found, xy)]
    return out, {"read": len(out), "by_kind": {k: sum(e["kind"] == k for e in out) for k in GATES}}


def turn_entries(input_path: str, profile, projector, road_ways) -> list[dict]:
    """[{way, points [[x, z], …], forward, backward}] – Abbiegepfeile der OSM-Wege der Karte (``way_turns``), je Fahrtrichtung die
    Fahrstreifen von links; points: die Linie des Wegs in Wegrichtung (für Lage und Richtung auf der Straße)."""
    road_ways = set(road_ways)
    out = []
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not w.is_way() or w.id not in road_ways or not (d := way_turns(w.tags)):
            continue
        pts = [(nd.lon, nd.lat) for nd in w.nodes if nd.location.valid()]
        if len(pts) < 2:
            continue
        xy = projector.forward(np.array([p[0] for p in pts], float), np.array([p[1] for p in pts], float)) / profile.scale_h
        out.append({"way": w.id, "points": [[round(float(x), 2), round(float(-y), 2)] for x, y in xy], **d})
    return sorted(out, key=lambda e: e["way"])
