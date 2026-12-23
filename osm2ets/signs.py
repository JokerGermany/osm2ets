# SPDX-License-Identifier: GPL-3.0-or-later
"""Beschilderung aus OSM: „Vorfahrt achten“ und Stopp (highway=give_way/stop), Ausfahrten der Autobahn
(highway=motorway_junction) und Wegweiser (destination=* der Wege, Relationen type=destination_sign).

Der Writer entscheidet, welches Schild wo steht; hier werden nur die Angaben gelesen und auf die Straßen der Karte
bezogen."""
from __future__ import annotations

import math
import re

import numpy as np
import osmium

RIGHT_OF_WAY = ("give_way", "stop")
_NOTHING = frozenset({"", "none", "no", "-"})
# Zusätze am Schlüssel destination:…, die gelesen werden (destination:ref:to, :street, :country … nicht)
_KINDS = {"ref": "ref", "colour": "colour", "symbol": "symbol"}


def _clean(name: str) -> str:
    """„Dreieck Bayreuth / Kulmbach“ → „Dreieck Bayreuth/Kulmbach“, doppelte Leerzeichen weg."""
    return re.sub(r"\s*/\s*", "/", re.sub(r"\s+", " ", name)).strip()


def values(raw) -> list[str]:
    """Werte einer Liste „a;b;c“ ohne Leeres, „none“ und Doppelte."""
    out = []
    for v in str(raw or "").split(";"):
        v = _clean(v)
        if v.lower() not in _NOTHING and v not in out:
            out.append(v)
    return out


def groups(raw) -> list[list[str]]:
    """Ziele eines Fahrstreifens: „a;b__________c“ → [[a, b], [c]] (Striche trennen in OSM die Felder einer Tafel, hier
    also Ziele verschiedener Richtungen)."""
    return [g for g in (values(p) for p in re.split(r"_{3,}", str(raw or ""))) if g]


def way_destinations(tags) -> dict:
    """Wegweisung eines Wegs je Fahrtrichtung (bezogen auf die Wegrichtung): {"forward": {…}, "backward": {…}} mit
    to (Ziele), ref, colour, symbol und lanes (je Fahrstreifen von links: to als Gruppen, ref, colour, symbol).
    Ohne Richtungsangabe gelten die Tags an Einbahnstraßen für deren Richtung, sonst für die Wegrichtung."""
    ow = tags.get("oneway")
    plain = "backward" if ow in ("-1", "reverse") else "forward"
    out: dict = {}
    for k in tags:
        parts = k.split(":")
        if parts[0] != "destination":
            continue
        rest = parts[1:]
        side = next((p for p in rest if p in ("forward", "backward")), plain)
        lanes = "lanes" in rest
        kind = [p for p in rest if p not in ("forward", "backward", "lanes")]
        if len(kind) > 1 or (kind and kind[0] not in _KINDS):
            continue
        key = _KINDS[kind[0]] if kind else "to"
        d = out.setdefault(side, {})
        if not lanes:
            v = [x for g in groups(tags[k]) for x in g] if key == "to" else values(tags[k])
            if v:
                d[key] = v
            continue
        cols = str(tags[k]).split("|")
        ln = d.setdefault("lanes", [])
        while len(ln) < len(cols):
            ln.append({})
        for i, c in enumerate(cols):
            v = groups(c) if key == "to" else values(c)
            if v:
                ln[i][key] = v
    return {s: d for s, d in out.items() if any(d.get(k) for k in ("to", "ref", "symbol")) or any(d.get("lanes", []))}


def has_sign(raw, number: str) -> bool:
    """Steht das deutsche Zeichen number in traffic_sign=*? „DE:301“, „DE:301,1002-10“, „DE:206;DE:301“ …"""
    german = False
    for p in re.split(r"[;,]", str(raw or "")):
        country, colon, code = p.strip().rpartition(":")
        german = country.upper() == "DE" if colon else german
        if german and re.sub(r"\[.*", "", code).strip() == number:
            return True
    return False


def _km(raw):
    m = re.match(r"\s*([0-9]+(?:[.,][0-9]+)?)\s*(km)?\s*$", str(raw or ""), re.I)
    return float(m[1].replace(",", ".")) if m else None


def sign_entries(input_path: str, profile, projector, road_ways) -> tuple[dict, dict]:
    """Angaben zur Beschilderung in Spielkoordinaten ([x, z], z = Süden); road_ways: OSM-Wege der Karte.

    right_of_way: [{osm, kind (give_way/stop), position, heading, ways}] – heading: Fahrtrichtung [dx, dz], für die das
        Schild gilt (direction=forward/backward, sonst die Richtung der Einbahnstraße), null = unbekannt;
    priority: [{osm, kind, position, heading, ways}] – „Vorfahrt“ (traffic_sign=DE:301), Richtung aus traffic_sign:direction
        oder direction; ways leer = der Knoten steht neben der Straße;
    motorway_exits: [{osm, ref, name, position, arriving, leaving}] – Knoten, an denen eine Rampe (motorway_link) von der
        Autobahn oder einer anderen Rampe abzweigt: arriving/leaving = OSM-Wege, die dort ankommen und weiterführen; ref und
        name (Listen, wenn eine Abfahrt zu mehreren Ausfahrten führt) aus highway=motorway_junction, name sonst destination;
    destinations: [{way, start, end, forward, backward, leaving, ref, int_ref}] – start/end: Anfang und Ende des Wegs,
        leaving: Ziele aus Relationen destination_sign, für die Fahrt von der Kreuzung weg;
    distance_signs: [{position, heading, ref, int_ref, targets: [{name, km}]}] – Entfernungstafeln aus Relationen
        destination_sign mit distance;
    sign_posts: [[x, z]] – Standorte von Wegweisern (traffic_sign=destination auf der Straße)."""
    road_ways = set(road_ways)
    rel_dist: dict = {}
    rel_to: dict = {}
    need: set[int] = set()
    for r in osmium.FileProcessor(input_path, osmium.osm.RELATION):
        t = r.tags
        if t.get("type") != "destination_sign" or not values(t.get("destination")):
            continue
        mem = [(m.type, m.ref, m.role) for m in r.members]
        frm = [ref for ty, ref, role in mem if ty == "w" and role == "from" and ref in road_ways]
        to = [ref for ty, ref, role in mem if ty == "w" and role == "to" and ref in road_ways]
        spot = next((ref for want in ("sign", "to", "intersection") for ty, ref, role in mem if ty == "n" and role == want), None)
        km = _km(t.get("distance"))
        name = values(t.get("destination"))[0]
        if to:
            for w in to:
                d = rel_to.setdefault(w, {"to": [], "colour": []})
                if name not in d["to"]:
                    d["to"].append(name)
                if t.get("colour:back"):
                    d["colour"].append(t.get("colour:back"))
        elif km and frm and spot:
            rel_dist.setdefault((frm[0], spot), []).append({"name": name, "km": km})
            need.add(spot)
    nodes: dict[int, tuple] = {}
    junctions, posts = {}, []
    row: dict[int, tuple] = {}
    prio: dict[int, tuple] = {}
    for n in osmium.FileProcessor(input_path, osmium.osm.NODE):
        t = n.tags
        if not n.location.valid():
            continue
        if n.id in need:
            nodes[n.id] = (n.location.lon, n.location.lat)
        hw = t.get("highway")
        if hw in RIGHT_OF_WAY:
            d = t.get("direction")
            row[n.id] = (hw, d if d in ("forward", "backward") else None, n.location.lon, n.location.lat)
        elif hw == "motorway_junction":
            junctions[n.id] = (values(t.get("ref")), values(t.get("name")) or values(t.get("destination")))
        if has_sign(t.get("traffic_sign"), "301"):
            d = t.get("traffic_sign:direction") or t.get("direction")
            prio[n.id] = ("priority", d if d in ("forward", "backward") else None, n.location.lon, n.location.lat)
        if t.get("traffic_sign") == "destination":
            posts.append((n.id, n.location.lon, n.location.lat))
    post_ids = {p[0] for p in posts}
    on_way: set[int] = set()
    hits: dict[int, list] = {}
    dest = []
    from_geo: dict[int, tuple] = {}
    froms = {f for f, _ in rel_dist}
    arriving: dict[int, list] = {}
    leaving: dict[int, list] = {}
    where: dict[int, tuple] = {}
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not w.is_way() or w.id not in road_ways:
            continue
        t = dict(w.tags)
        pts = [(nd.ref, nd.lon, nd.lat) for nd in w.nodes if nd.location.valid()]
        if len(pts) < 2:
            continue
        ow = 1 if t.get("oneway") in ("yes", "true", "1") or t.get("highway") in ("motorway", "motorway_link") and t.get("oneway") != "no" \
            else -1 if t.get("oneway") in ("-1", "reverse") else 0
        ramp = ow != 0 and t.get("highway") in ("motorway", "motorway_link")
        seq = pts if ow >= 0 else pts[::-1]
        for i, (ref, _, _) in enumerate(pts):
            if ref in row or ref in prio:
                hits.setdefault(ref, []).append((w.id, pts, i, ow))
            if ref in post_ids:
                on_way.add(ref)
        if ramp:
            for i, (ref, lon, lat) in enumerate(seq):
                if i > 0:
                    arriving.setdefault(ref, []).append(w.id)
                if i < len(seq) - 1:
                    leaving.setdefault(ref, []).append((w.id, t["highway"], i))
                    where[ref] = (lon, lat)
        d = way_destinations(t)
        if w.id in rel_to:
            d["leaving"] = {k: v for k, v in rel_to[w.id].items() if v}
        if d:
            dest.append((w.id, pts[0][1:], pts[-1][1:], d, values(t.get("ref")), values(t.get("int_ref"))))
        if w.id in froms:
            from_geo[w.id] = (pts, ow, values(t.get("ref")), values(t.get("int_ref")))
    s = profile.scale_h

    def game(lon, lat):
        xy = projector.forward(np.array([lon], float), np.array([lat], float))[0]
        return [round(float(xy[0] / s), 2), round(float(-xy[1] / s), 2)]

    def heading(pts, i, sign):
        """Fahrtrichtung am Stützpunkt i des Wegs (sign: +1 in Wegrichtung): Mittel der anliegenden Stücke."""
        a, b = game(*pts[max(i - 1, 0)][1:]), game(*pts[min(i + 1, len(pts) - 1)][1:])
        dx, dz = (b[0] - a[0]) * sign, (b[1] - a[1]) * sign
        ln = math.hypot(dx, dz)
        return [round(dx / ln, 4), round(dz / ln, 4)] if ln > 1e-6 else None

    def entry(nid, tagged, hs):
        kind, direction, lon, lat = tagged
        # liegt der Knoten am Ende eines Wegs und mitten in einem anderen, zählt der andere
        wid, pts, i, ow = min(hs, key=lambda h: h[2] in (0, len(h[1]) - 1))
        sign = {"forward": 1, "backward": -1}.get(direction) or ow
        return {"osm": nid, "kind": kind, "position": game(lon, lat),
                "heading": heading(pts, i, sign) if sign else None, "ways": sorted({h[0] for h in hs})}

    rows = [entry(nid, row[nid], hs) for nid, hs in sorted(hits.items()) if nid in row]
    # neben der Straße (kein Knoten eines Wegs): die Straße sucht der Writer
    signs301 = [entry(nid, d, hits[nid]) if nid in hits else
                {"osm": nid, "kind": d[0], "position": game(d[2], d[3]), "heading": None, "ways": []} for nid, d in sorted(prio.items())]
    dists = []
    for (frm, spot), targets in sorted(rel_dist.items()):
        if spot not in nodes or frm not in from_geo:
            continue
        pts, ow, ref, int_ref = from_geo[frm]
        p = game(*nodes[spot])
        k = min(range(len(pts)), key=lambda j: math.dist(game(*pts[j][1:]), p))
        # ohne Einbahnstraße: der Zielknoten liegt am Ende der Fahrt
        sign = ow or (1 if k >= len(pts) / 2 else -1)
        dists.append({"position": p, "heading": heading(pts, k, sign), "way": frm, "ref": ref, "int_ref": int_ref,
                      "targets": sorted(targets, key=lambda x: -x["km"])})
    exits = []
    for n, out_ways in sorted(leaving.items()):
        # hier beginnt eine Rampe, und es geht noch woanders weiter
        if len(out_ways) < 2 or n not in arriving or not any(h == "motorway_link" and i == 0 for _, h, i in out_ways):
            continue
        ref, name = junctions.get(n, ([], []))
        exits.append({"osm": n, "ref": ref, "name": name, "position": game(*where[n]),
                      "arriving": sorted(set(arriving[n])), "leaving": sorted({w for w, _, _ in out_ways})})
    out = {
        "right_of_way": rows,
        "priority": signs301,
        "motorway_exits": exits,
        "destinations": [{"way": w, "start": game(*a), "end": game(*b), "ref": ref, "int_ref": ir, **d}
                         for w, a, b, d, ref, ir in dest],
        "distance_signs": dists,
        "sign_posts": [game(lon, lat) for i, lon, lat in posts if i in on_way],
    }
    return out, {k: len(v) for k, v in out.items()} | {"right_of_way_read": len(row)}
