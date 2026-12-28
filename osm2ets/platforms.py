# SPDX-License-Identifier: GPL-3.0-or-later
"""Bahnsteige aus OSM (``railway=platform``): Umriss und Ausstattung.

Gemappt als Fläche (geschlossener Weg oder Multipolygon) oder als Linie in ihrer Mitte (Breite aus ``width=*``, sonst LINE_WIDTH_M).
Unterirdische und solche in Gebäuden entfallen. ``platform_tracks`` führt die Gleise der Karte an ihnen entlang (``rail.rail_sections``),
``platform_entries`` nimmt die Bahnsteige ins Zwischenformat, neben denen dann ein Gleis liegt. Lage, Höhe und Modell wählt der Writer.
``platform_ways`` holt die Fußwege zu ihnen in die Karte."""
from __future__ import annotations

import heapq
import itertools
import logging
import math
import re
from dataclasses import dataclass, replace

import numpy as np
import osmium

from .multipolygon import close_rings
from .network import ROLE_RAIL, is_tunnel
from .osmread import Way

log = logging.getLogger(__name__)

LINE_WIDTH_M = 3.0      # Breite eines als Linie gemappten Bahnsteigs ohne width=*
BESIDE_M = 4.0          # Kante höchstens so weit neben der Gleismitte: Der Bahnsteig gehört zum Gleis
BESIDE_MIN_M = 10.0     # auf mindestens so viel Länge
# Suche nach dem Gleis: Zwischen Bahnsteig und durchgehendem Gleis kann ein Überholgleis liegen, das erst nach ihm in die Karte kommt.
SEARCH_M = 12.0
SAME_M = 3.0            # Gleise, die höchstens so viel weiter weg sind als das nächste, gehören dazu
TAIL_M = 30.0           # so weit läuft das Gleis hinter dem Bahnsteig weiter
STEP_M = 5.0
# Zugänge: Fußwege, die so nah am Umriss enden, bis zum nächsten Weg der Karte, höchstens so weit (Weg)
ACCESS_M = 1.5
ACCESS_WAY_M = 150.0
ACCESS_JOIN_M = 3.0     # mündet ein Zugang so dicht neben einem Straßenknoten, endet er an diesem


@dataclass(frozen=True)
class Platform:
    osm: str
    tags: dict
    #: (lon, lat) …: Umriss (Anfang nicht wiederholt) oder Linie
    line: tuple
    area: bool


def _above(tags) -> bool:
    """Liegt der Bahnsteig im Freien? Nicht: Tunnelbahnhöfe und Bahnsteige in Gebäuden."""
    if tags.get("tunnel") not in (None, "no") or tags.get("indoor") == "yes" or tags.get("location") in ("underground", "indoor"):
        return False
    return not any(re.match(r"\s*-\s*\d", tags.get(k) or "") for k in ("layer", "level"))


def read_platforms(input_path: str) -> list[Platform]:
    """Alle Bahnsteige der OSM-Datei, sortiert nach Kennung."""
    rels = {r.id: ({t.k: t.v for t in r.tags}, [m.ref for m in r.members if m.type == "w" and m.role in ("outer", "")])
            for r in osmium.FileProcessor(input_path, osmium.osm.RELATION).with_filter(osmium.filter.TagFilter(("railway", "platform")))
            if r.tags.get("type") == "multipolygon" and _above(r.tags)}
    want = {ref for _, refs in rels.values() for ref in refs}
    out: list[Platform] = []
    ways: dict[int, list] = {}
    at: dict[int, tuple] = {}
    for w in osmium.FileProcessor(input_path, osmium.osm.NODE | osmium.osm.WAY).with_locations():
        if not w.is_way():
            continue
        own = w.tags.get("railway") == "platform" and _above(w.tags)
        if not own and w.id not in want:
            continue
        nodes = [n for n in w.nodes if n.location.valid()]
        if w.id in want:
            ways[w.id] = [n.ref for n in nodes]
            at.update({n.ref: (n.lon, n.lat) for n in nodes})
        if own and len(nodes) >= 2:
            line = [(n.lon, n.lat) for n in nodes]
            area = len(line) >= 4 and nodes[0].ref == nodes[-1].ref and w.tags.get("area") != "no"
            out.append(Platform(f"w{w.id}", {t.k: t.v for t in w.tags}, tuple(line[:-1] if area else line), area))
    for rid, (tags, refs) in rels.items():
        for k, ring in enumerate(close_rings([ways[r] for r in refs if r in ways])[0]):
            out.append(Platform(f"r{rid}" + (f"/{k + 1}" if k else ""), tags, tuple(at[n] for n in ring[:-1]), True))
    out.sort(key=lambda p: (p.osm[0], int(p.osm[1:].split("/")[0]), p.osm))
    return out


def _length(raw) -> float | None:
    """Maß in Metern: „0.55“, „0,55 m“, „55 cm“; sonst None."""
    m = re.fullmatch(r"\s*(\d+(?:[.,]\d+)?)\s*(m|cm)?\s*", str(raw or ""))
    if m is None:
        return None
    v = float(m[1].replace(",", "."))
    return v / 100 if m[2] == "cm" else v


def platform_height(tags) -> float | None:
    """Höhe über Schienenoberkante (``height``) in Metern; Zahlen ab 10 ohne Einheit sind Zentimeter. None ohne brauchbare Angabe."""
    v = _length(tags.get("height"))
    if v is not None and v >= 10:
        v /= 100
    return round(v, 2) if v is not None and 0.1 <= v <= 1.5 else None


def outline(p: Platform, xy):
    """Umriss des Bahnsteigs (shapely) aus seinen Punkten ``xy`` in Metern oder None."""
    from shapely.geometry import LineString, Polygon
    if p.area:
        g = Polygon(xy)
        g = g if g.is_valid else g.buffer(0)
        return max(g.geoms, key=lambda q: q.area) if g.geom_type == "MultiPolygon" else g if g.area > 0 else None
    width = _length(p.tags.get("width")) or LINE_WIDTH_M
    line = LineString(xy)
    return line.buffer(width / 2, cap_style="flat", join_style="mitre") if line.length > 0 else None


def platform_tracks(net, xy: dict, shown: list, outlines: list, gap_m: float, tail_m: float = TAIL_M,
                    crossings=frozenset(), before_m: float = 0.0) -> tuple[list, int]:
    """Gleisabschnitte für die Bahnsteige (``outlines``: Umrisse in denselben Metern wie ``xy``): neben ihnen, ``tail_m`` darüber hinaus
    – höchstens bis ``before_m`` vor den nächsten Bahnübergang (``crossings``: Gleisknoten) – und bis zum nächsten gezeigten Gleis
    (``shown``: [(Kante, von, bis)]). Bahnsteige, von denen keins höchstens ``gap_m`` das Gleis entlang entfernt ist, bleiben weg.
    Rückgabe: ([(Kante, von, bis)], Zahl der Bahnsteige)."""
    from shapely.geometry import LineString
    geo = {}
    for e in net.edges:
        ids = e.node_ids()
        pts = [xy.get(n) for n in ids]
        if any(p is None for p in pts) or is_tunnel(e.way.tags):
            continue
        cum = [0.0]
        for a, b in zip(pts, pts[1:]):
            cum.append(cum[-1] + math.dist(a, b))
        if cum[-1] > 0:
            geo[e.idx] = ids, pts, cum, LineString(pts)
    goal: dict[int, list] = {}
    for ei, a, b in shown:
        goal.setdefault(ei, []).append((a, b))

    def heading(a, b):
        return math.atan2(b[1] - a[1], b[0] - a[0])

    def follow(ei: int, s: float, forward: bool, left: float, to_shown: bool):
        """Dem Gleis ab ``s`` folgen, an Knoten geradeaus (bis 45°): die Abschnitte über ``left`` Meter; mit ``to_shown`` bis zum
        ersten gezeigten Abschnitt, None ohne einen."""
        out, seen = [], {ei}
        while True:
            ids, pts, cum, _ = geo[ei]
            if to_shown:
                ahead = [max(a, s) if forward else min(b, s) for a, b in goal.get(ei, ()) if (b >= s if forward else a <= s)]
                if ahead:
                    q = min(ahead) if forward else max(ahead)
                    return [*out, (ei, min(s, q), max(s, q))] if abs(q - s) <= left else None
            end = cum[-1] if forward else 0.0
            if not to_shown:
                road = [abs(c - s) for c, n in zip(cum, ids) if n in crossings and (c >= s if forward else c <= s)]
                if road and min(road) - before_m < min(left, abs(end - s)):
                    q = max(0.0, min(road) - before_m) * (1 if forward else -1) + s
                    return [*out, (ei, min(s, q), max(s, q))]
            if abs(end - s) >= left:
                if to_shown:
                    return None
                q = s + left if forward else s - left
                return [*out, (ei, min(s, q), max(s, q))]
            out.append((ei, min(s, end), max(s, end)))
            left -= abs(end - s)
            node = ids[-1] if forward else ids[0]
            h0 = heading(pts[-2], pts[-1]) if forward else heading(pts[1], pts[0])
            best = None
            for ej, at in net.adjacency.get(node, ()):
                if ej in seen or ej not in geo:
                    continue
                f = geo[ej][1]
                h1 = heading(f[0], f[1]) if at == 0 else heading(f[-1], f[-2])
                turn = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
                if turn <= math.radians(45) and (best is None or turn < best[0]):
                    best = turn, ej, at == 0
            if best is None:
                return None if to_shown else out
            _, ei, forward = best
            seen.add(ei)
            s = 0.0 if forward else geo[ei][2][-1]

    out, count = [], 0
    for area in outlines:
        near = [(d, ei) for ei, g in geo.items() if (d := g[3].distance(area)) <= SEARCH_M]
        if not near:
            continue
        reach = min(SEARCH_M, min(near)[0] + SAME_M)
        spans = []
        for d, ei in near:
            if d > reach:
                continue
            _, _, cum, line = geo[ei]
            n = max(1, math.ceil(cum[-1] / STEP_M))
            at = [s for s in (cum[-1] * k / n for k in range(n + 1)) if line.interpolate(s).distance(area) <= reach]
            if at:
                spans.append((ei, at[0], at[-1]))
        way: list | None = []
        if not any(a <= y and b >= x for ei, a, b in spans for x, y in goal.get(ei, ())):
            tries = [w for ei, a, b in spans for w in (follow(ei, b, True, gap_m, True), follow(ei, a, False, gap_m, True)) if w is not None]
            way = min(tries, key=lambda w: sum(b - a for _, a, b in w), default=None)
        if not spans or way is None:
            continue
        count += 1
        out += spans + way
        for ei, a, b in spans:
            out += follow(ei, b, True, tail_m, False) + follow(ei, a, False, tail_m, False)
    return out, count


def platform_ways(platforms: list, ways: list, edges: list, loc: dict, profile, to_xy) -> list:
    """Kanten (Rolle visible) der Fußwege ``ways``, über die die gezeigten Bahnsteige an die Karte (``edges``, mit Gleisen) kommen: von
    jedem Ende eines Wegs am Bahnsteig der kürzeste bis zum nächsten Weg der Karte. Ein Bahnsteig ist kein Knoten des Wegenetzes, sein
    Zugang sieht deshalb wie eine Sackgasse aus und fehlte sonst. ``loc``: (lon, lat) der Knoten, ``to_xy``: (n × 2) davon → Meter."""
    from shapely.geometry import LineString, Point

    from .extras import split_edges
    from .network import ROLE_VISIBLE, Network, is_bridge

    def line(nodes):
        return LineString(to_xy(np.array([loc[n] for n in nodes], float)))

    rails = [line(e.node_ids()) for e in edges if e.role == ROLE_RAIL and all(n in loc for n in e.node_ids())]
    areas = []
    for p in platforms:
        area = outline(p, to_xy(np.array(p.line, float)))
        if area is not None and not area.is_empty and _beside(area, rails):
            areas.append(area)
    known = {n for e in edges if e.role != ROLE_RAIL for n in e.node_ids()}
    ways = [w for w in ways if not is_tunnel(w.tags) and not is_bridge(w.tags) and all(n in loc for n in w.nodes)]
    if not areas or not ways:
        return []
    drawn = {frozenset(p) for e in edges for p in zip(e.node_ids(), e.node_ids()[1:])}
    at: dict = {}                        # Knoten → [(anderer Knoten, Länge, Kante)]
    for e in split_edges(Network(ways, profile).edges, known):
        ids = e.node_ids()
        if e.u == e.v or any(frozenset(p) in drawn for p in zip(ids, ids[1:])):
            continue
        ls = line(ids)
        # auf dem Bahnsteig selbst liegt sein Belag
        if any(ls.intersection(a).length > 0.5 * ls.length for a in areas):
            continue
        at.setdefault(e.u, []).append((e.v, ls.length, e))
        at.setdefault(e.v, []).append((e.u, ls.length, e))
    spots = {n: Point(to_xy(np.array([loc[n]], float))[0]) for n in at}
    out: dict = {}
    count = itertools.count()
    for a in areas:
        for start in sorted(n for n, q in spots.items() if n not in known and q.distance(a) <= ACCESS_M):
            heap, done = [(0.0, next(count), start, ())], set()
            while heap:
                d, _, m, path = heapq.heappop(heap)
                if m in done:
                    continue
                done.add(m)
                if m in known:
                    out.update({id(e): e for e in path})
                    break
                for o, length, e in at.get(m, ()):
                    if o not in done and d + length <= ACCESS_WAY_M:
                        heapq.heappush(heap, (d + length, next(count), o, (*path, e)))
    # Dicht neben einer Einmündung bliebe von der Straße nur ein Stück, das kürzer ist als jedes im Spiel: Sie wäre dort unterbrochen
    ends, near = {n for e in out.values() for n in (e.u, e.v)} & known, {}
    for e in edges:
        ids = e.node_ids()
        for i in [i for i, n in enumerate(ids) if n in ends and e.role != ROLE_RAIL]:
            for part, to in ((ids[:i + 1], ids[0]), (ids[i:], ids[-1])):
                if len(part) > 1 and to not in ends and all(n in loc for n in part) and (length := line(part).length) < near.get(ids[i], (ACCESS_JOIN_M,))[0]:
                    near[ids[i]] = (length, to)
    near = {n: to for n, (_, to) in near.items()}
    res = []
    for e in out.values():
        if e.u in near or e.v in near:
            ids = e.node_ids()
            ids[0], ids[-1] = near.get(ids[0], ids[0]), near.get(ids[-1], ids[-1])
            e = replace(e, way=Way(id=e.way.id, nodes=ids, tags=e.way.tags), i0=0, i1=len(ids) - 1)
        e.role = ROLE_VISIBLE
        res.append(e)
    return res


def _beside(area, rails: list) -> bool:
    """Liegt neben dem Bahnsteig ein Gleis (``rails`` in denselben Metern)?"""
    near = area.buffer(BESIDE_M)
    return max((r.intersection(near).length for r in rails), default=0.0) >= min(BESIDE_MIN_M, 0.5 * max(_sides(area)))


def platform_entries(platforms: list, profile, projector, roads: list[dict]) -> tuple[list, dict]:
    """[{osm, ref, height, surface, shelter, bench, bin, lit, ring [[x, z], …]}] – Bahnsteige neben einem Gleis der Karte
    (``roads`` in Spielkoordinaten, z = Süden). height: Meter über Schienenoberkante oder null."""
    from shapely.geometry import LineString
    scale = profile.scale_h
    rails = [LineString([(p[0], p[2]) for p in r["points"]]) for r in roads if r["role"] == ROLE_RAIL and len(r["points"]) > 1]
    out = []
    for p in platforms if rails else ():
        ll = np.array(p.line, float)
        xy = projector.forward(ll[:, 0], ll[:, 1])
        area = outline(p, np.column_stack([xy[:, 0], -xy[:, 1]]))
        if area is None or area.is_empty:
            continue
        # Umriss in Echtmetern (Breite einer Linie, Abstand zum Gleis), das Gleis in Spielmetern
        if not _beside(area, [_scaled(line, scale) for line in rails]):
            continue
        t = p.tags
        out.append({"osm": p.osm, "ref": t.get("ref") or t.get("local_ref"), "height": platform_height(t), "surface": t.get("surface"),
                    **{k: t.get(k) not in (None, "no") for k in ("shelter", "bench", "bin", "lit")},
                    "ring": [[round(x / scale, 2), round(z / scale, 2)] for x, z in list(area.exterior.coords)[:-1]]})
    if platforms:
        log.info("%d Bahnsteige in OSM, %d neben einem Gleis der Karte", len(platforms), len(out))
    return out, {"read": len(platforms), "near": len(out)}


def _scaled(line, scale: float):
    from shapely.affinity import scale as rescale
    return line if scale == 1 else rescale(line, scale, scale, origin=(0, 0))


def _sides(area) -> tuple[float, float]:
    """Seitenlängen des kleinsten umschließenden Rechtecks."""
    c = list(area.minimum_rotated_rectangle.exterior.coords) if area.area > 0 else []
    return (math.dist(c[0], c[1]), math.dist(c[1], c[2])) if len(c) > 2 else (0.0, 0.0)
