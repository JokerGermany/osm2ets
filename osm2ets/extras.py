# SPDX-License-Identifier: GPL-3.0-or-later
"""Zusätze in jeder Detailstufe (neben den Zufahrten in industry.py).

2. Kurze Verbindungen zwischen zwei Straßen der Stufe: Ein Weg über Straßen, die nicht
   zur Stufe gehören, höchstens ``max_m`` lang, der zwei Knoten des Netzes verbindet –
   z. B. das Stück Bundesstraße zwischen zwei Autobahnrampen in L1. Nur wenn der Weg über
   das Netz selbst deutlich länger ist (``ratio``); sonst wäre es bloß eine Schleife an
   derselben Straße (Wendeschleife, Parallelweg). Ausnahme: Schleifen, die an beiden Enden
   an einer Autobahn- oder Kraftfahrstraßenfahrbahn hängen, sind Rastplätze – sie zählen
   immer, bis ``major_max_m``. Tankstellen und Rastanlagen mit eigenem OSM-Tag bindet
   industry.connect_services an.
3. Notfallbuchten/Notauffahrten (``highway=escape``), die direkt am Netz liegen.
4. Straßenenden weiterführen (``extend_ends``).
5. Straßen, die man von der Strecke aus sieht (``visible_roads``): Straßen höherer Stufen,
   die eine Straße der Stufe höhenfrei kreuzen (im Umkreis der Kreuzung) oder unmittelbar
   daneben liegen – Rolle ``visible``.

Alle Abstände in Echtmetern; Kanten erhalten die Rolle ``connector`` (außer 5.).
"""
from __future__ import annotations

import heapq
import logging
import math

from .network import FOOT_ONLY

log = logging.getLogger(__name__)


def local_xy(loc: dict, like: dict | None = None) -> dict:
    """{Knoten: (lon, lat)} -> {Knoten: (x, y)} in Metern (gleichabständig, für Längen); ``like``: in denselben Metern wie diese Knoten."""
    if not loc:
        return {}
    like = like or loc
    lat0 = sum(v[1] for v in like.values()) / len(like)
    k = 111320.0
    c = math.cos(math.radians(lat0))
    return {n: (lo * k * c, la * k) for n, (lo, la) in loc.items()}


def edge_length(e, xy: dict):
    ids = e.node_ids()
    s = 0.0
    for a, b in zip(ids, ids[1:]):
        pa, pb = xy.get(a), xy.get(b)
        if pa is None or pb is None:
            return None
        s += math.dist(pa, pb)
    return s


def _network_distance(net, taken_len: dict, a: int, b: int, limit: float) -> float:
    """Kürzester Weg von a nach b nur über Netzkanten; math.inf, wenn länger als limit."""
    dist = {a: 0.0}
    heap = [(0.0, a)]
    while heap:
        d, n = heapq.heappop(heap)
        if n == b:
            return d
        if d > dist.get(n, math.inf) or d > limit:
            continue
        for ei, end in net.adjacency.get(n, ()):
            L = taken_len.get(ei)
            if L is None:
                continue
            m = net.other_end(net.edges[ei], end)
            nd = d + L
            if nd <= limit and nd < dist.get(m, math.inf):
                dist[m] = nd
                heapq.heappush(heap, (nd, m))
    return math.inf


def same_level_links(net, network_nodes: set, xy: dict, classes: frozenset, max_m: float,
                     ratio: float, taken: str = "taken", major_nodes: set | None = None,
                     major_max_m: float = 0.0) -> dict:
    """Markiert kurze Verbindungen zwischen zwei Netzknoten (Rolle 'connector')."""
    from .network import ROLE_CONNECTOR

    major_nodes = major_nodes or set()
    if max_m <= 0 or not network_nodes:
        return {"links": 0, "edges": 0, "rejected_loop": 0, "rest_loops": 0}
    reach = max(max_m, major_max_m if major_nodes else 0.0)
    usable, taken_len = {}, {}
    for e in net.edges:
        if e.role == taken:
            L = edge_length(e, xy)
            if L is not None:
                taken_len[e.idx] = L
        elif e.role is None and e.highway in classes:
            L = edge_length(e, xy)
            if L is not None:
                usable[e.idx] = L

    # Dijkstra von allen Netzknoten zugleich; jeder erreichte Knoten merkt sich seine Quelle.
    # Nicht durch Netzknoten hindurch (dort beginnt eine eigene Suche).
    src = {n: n for n in network_nodes}
    dist = {n: 0.0 for n in network_nodes}
    prev: dict = {}
    heap = [(0.0, n) for n in network_nodes]
    heapq.heapify(heap)
    while heap:
        d, n = heapq.heappop(heap)
        if d > dist.get(n, math.inf):
            continue
        for ei, end in net.adjacency.get(n, ()):
            L = usable.get(ei)
            if L is None:
                continue
            m = net.other_end(net.edges[ei], end)
            if m in network_nodes:
                continue
            nd = d + L
            if nd > reach or (nd > max_m and src[n] not in major_nodes):
                continue
            if nd < dist.get(m, math.inf):
                dist[m] = nd
                src[m] = src[n]
                prev[m] = (n, ei)
                heapq.heappush(heap, (nd, m))

    # Treffpunkte: Kante zwischen zwei Suchgebieten verschiedener Quellen
    best: dict = {}
    for ei, L in usable.items():
        e = net.edges[ei]
        u, v = e.u, e.v
        if u not in src or v not in src:
            continue
        su, sv = src[u], src[v]
        if su == sv:
            continue
        total = dist[u] + L + dist[v]
        both_major = su in major_nodes and sv in major_nodes
        if total > (major_max_m if both_major else max_m):
            continue
        key = (min(su, sv), max(su, sv))
        if key not in best or total < best[key][0]:
            best[key] = (total, ei, u, v)

    marked: set[int] = set()
    links = rejected = rest = 0
    rejected_ways: list = []

    def walk(node):
        while node in prev:
            p, pe = prev[node]
            marked.add(pe)
            node = p

    for (sa, sb), (total, ei, u, v) in sorted(best.items(), key=lambda kv: kv[1][0]):
        if sa in major_nodes and sb in major_nodes:
            rest += 1          # Schleife an der Autobahn: Rastplatz
        elif _network_distance(net, taken_len, sa, sb, ratio * total) <= ratio * total:
            rejected += 1
            if len(rejected_ways) < 100:
                path = {net.edges[ei].way.id}
                for node in (u, v):
                    while node in prev:
                        node, pe = prev[node][0], prev[node][1]
                        path.add(net.edges[pe].way.id)
                rejected_ways.append(sorted(path))
            continue
        links += 1
        marked.add(ei)
        walk(u)
        walk(v)
    for ei in marked:
        net.edges[ei].role = ROLE_CONNECTOR
    log.info("Verbindungen zwischen Straßen der Stufe: %d (davon Rastplatzschleifen %d; Kanten %d, "
             "als Schleife verworfen %d)", links, rest, len(marked), rejected)
    return {"links": links, "edges": len(marked), "rejected_loop": rejected, "rest_loops": rest,
            "rejected_loop_ways": rejected_ways}


def escape_lanes(net, network_nodes: set) -> dict:
    """Markiert highway=escape, das an einem Netzknoten beginnt (mit anschließenden escape-Kanten)."""
    from .network import ROLE_CONNECTOR

    todo = [n for n in network_nodes]
    seen = set(todo)
    marked: set[int] = set()
    while todo:
        n = todo.pop()
        for ei, end in net.adjacency.get(n, ()):
            e = net.edges[ei]
            if e.role is not None or e.highway != "escape" or ei in marked:
                continue
            marked.add(ei)
            m = net.other_end(e, end)
            if m not in seen:
                seen.add(m)
                todo.append(m)
    for ei in marked:
        net.edges[ei].role = ROLE_CONNECTOR
    if marked:
        log.info("Notfallbuchten (highway=escape): %d Kanten", len(marked))
    return {"edges": len(marked)}


def secret_paths(net, xy: dict, start_nodes: set, goal_nodes: set, max_m: float) -> int:
    """Gesperrte Zufahrten, die innerhalb von ``max_m`` (Echtmeter) über gesperrte Wege (Rolle 'blocked') und
    danach beliebige andere Wege (Rolle 'open') eine Straße der Karte (``goal_nodes``) erreichen: kürzeste Wege
    von den Anschlussknoten ``start_nodes`` dorthin bekommen die Rolle 'connector' (ganze Kanten). Die übrigen
    Kanten bleiben unverändert. Rückgabe: Anzahl übernommener Kanten."""
    import heapq
    from .network import ROLE_CONNECTOR
    if max_m <= 0:
        return 0
    dist: dict = {}
    prev: dict = {}
    heap = []
    for n in start_nodes:
        dist[n] = 0.0
        heap.append((0.0, n))
    heapq.heapify(heap)
    hits = []
    while heap:
        d, n = heapq.heappop(heap)
        if d > dist.get(n, math.inf):
            continue
        if n in goal_nodes and n not in start_nodes:
            hits.append(n)
            continue
        for ei, _ in net.adjacency.get(n, ()):
            e = net.edges[ei]
            if e.role not in ("blocked", "open"):
                continue
            if e.role == "open" and n in start_nodes:
                continue                      # erst über einen gesperrten Weg
            ids = e.node_ids(reverse=(e.v == n and e.u != n))
            if any(i not in xy for i in ids):
                continue
            far = ids[-1]
            nd = d + sum(math.dist(xy[a], xy[b]) for a, b in zip(ids, ids[1:]))
            if nd <= max_m and nd < dist.get(far, math.inf):
                dist[far] = nd
                prev[far] = (n, ei)
                heapq.heappush(heap, (nd, far))
    take = set()
    for n in hits:
        while n in prev:
            n, ei = prev[n]
            take.add(ei)
    # nur Pfade, die wirklich über einen gesperrten Weg laufen
    for ei in take:
        net.edges[ei].role = ROLE_CONNECTOR
    log.info("Gesperrte Zufahrten bis %d m an Straßen der Karte: %d Ziele, %d Kanten als Geheimweg", max_m, len(hits), len(take))
    return len(take)


def restricted_stubs(net, xy: dict, loc: dict, start_nodes: set, length_m: float,
                     id_start: int = -1_500_000_000, goal_nodes: frozenset = frozenset(),
                     goal_extra_m: float = 0.0) -> dict:
    """3b. Gesperrte Zufahrten: Kanten mit Rolle 'blocked' (highway=service, access=no|private),
    die an einem Knoten aus ``start_nodes`` (Autobahnfahrbahn/-rampe) beginnen, werden bis
    ``length_m`` Echtmeter weit übernommen (an Abzweigen alle gesperrten Äste, jeweils mit der
    Restlänge). Ganze Kanten bekommen die Rolle 'connector', das letzte Stück wird angeschnitten
    (neuer Endknoten, offenes Ende). Rückgabe wie extend_ends."""
    from array import array
    from .network import ROLE_CONNECTOR, Edge
    from .osmread import Way

    stats = {"ends": 0, "edges": 0, "partial": [], "partial_src": [], "locations": {}}
    if length_m <= 0:
        return stats
    next_id = id_start
    marked: set[int] = set()
    cut_src: set[int] = set()
    todo = []
    for n in start_nodes:
        for ei, _ in net.adjacency.get(n, ()):
            if net.edges[ei].role == "blocked":
                todo.append((ei, n, length_m))
                stats["ends"] += 1
    while todo:
        ei, node, left = todo.pop()
        e = net.edges[ei]
        if ei in marked or ei in cut_src or e.role != "blocked":
            continue
        ids = e.node_ids(reverse=(e.v == node and e.u != node))
        if any(i not in xy for i in ids):
            continue
        acc, cut = 0.0, None
        # erreicht die Kante (bis goal_extra_m über die Länge hinaus) eine Straße der Karte:
        # ganz übernehmen, damit der Stummel dort einmündet statt kurz davor im Feld zu enden
        el = edge_length(e, xy) if ids[-1] in goal_nodes else None
        if el is not None and el <= left + goal_extra_m:
            left = max(left, el + 1.0)
        for k in range(1, len(ids)):
            seg = math.dist(xy[ids[k - 1]], xy[ids[k]])
            if acc + seg >= left:
                cut = (k, (left - acc) / seg if seg > 0 else 0.0)
                break
            acc += seg
        if cut is None:
            marked.add(ei)
            stats["edges"] += 1
            far, rest = ids[-1], left - acc
            if far in start_nodes or far in goal_nodes or rest <= 1.0:
                continue
            for ej, _ in net.adjacency.get(far, ()):
                if ej != ei:
                    todo.append((ej, far, rest))
            continue
        k, t = cut
        a, b = ids[k - 1], ids[k]
        (la, pa), (lb, pb) = loc[a], loc[b]
        nid = next_id
        next_id -= 1
        stats["locations"][nid] = (la + t * (lb - la), pa + t * (pb - pa))
        keep = ids[:k] + [nid]
        nodes = keep if node == e.u else keep[::-1]
        way = Way(id=e.way.id, nodes=array("q", nodes), tags=dict(e.way.tags))
        stats["partial"].append(Edge(idx=-1, way=way, i0=0, i1=len(nodes) - 1,
                                     oneway=e.oneway, role=ROLE_CONNECTOR))
        stats["partial_src"].append(ei)
        cut_src.add(ei)
    for ei in marked:
        net.edges[ei].role = ROLE_CONNECTOR
    log.info("Gesperrte Zufahrten an der Autobahn: %d Anschlüsse, %d ganze Kanten, %d angeschnitten",
             stats["ends"], stats["edges"], len(stats["partial"]))
    return stats


JUNCTION_EXTEND = 3.0


def extend_ends(net, xy: dict, loc: dict, classes: frozenset, length_m: float,
                id_start: int = -1_000_000_000) -> dict:
    """4. Straßenenden weiterführen: An jedem Ende der Auswahl, an dem es in OSM weitergeht,
    werden die anschließenden Straßen ``length_m`` Meter (Echtmeter) mit aufgenommen – an
    weiteren Abzweigen nur geradeaus. Ganze Kanten bekommen die Rolle 'connector'; das letzte,
    angeschnittene Stück wird als neue Kante mit einem berechneten Endknoten (negative ID,
    in der Ausgabe ein offenes Ende "cut") zurückgegeben.

    Rückgabe: {"ends", "edges", "partial": [Edge], "partial_src": [Kantenindex in net],
    "locations": {id: (lon, lat)}}.
    """
    from .network import ROLE_CONNECTOR, Edge
    from .osmread import Way

    stats = {"ends": 0, "edges": 0, "partial": [], "partial_src": [], "locations": {}}
    if length_m <= 0:
        return stats
    deg: dict[int, int] = {}
    for e in net.edges:
        if e.role is not None:
            deg[e.u] = deg.get(e.u, 0) + 1
            deg[e.v] = deg.get(e.v, 0) + 1
    in_sel = set(deg)
    ends = sorted(deg)
    next_id = id_start
    marked: set[int] = set()

    def usable(e):
        return e.role is None and e.idx not in marked and e.highway in classes

    def outward(e, start):
        """Knoten der Kante von start aus."""
        return e.node_ids(reverse=(e.v == start and e.u != start))

    def heading(a, b):
        pa, pb = xy.get(a), xy.get(b)
        if pa is None or pb is None or pa == pb:
            return None
        return math.atan2(pb[1] - pa[1], pb[0] - pa[0])

    def straight(n, came_from):
        """Unbenutzte Kante, die eine bei n endende Kante geradeaus fortsetzt (≤ 45°), sonst None.
        Gibt es geradeaus schon eine ausgewählte Kante, geht die Straße weiter: None."""
        h0 = heading(came_from, n)
        if h0 is None:
            return None
        best, bd, sel_straight = None, math.radians(45), False
        for ej, en in net.adjacency.get(n, ()):
            f = net.edges[ej]
            nxt = outward(f, n)
            if len(nxt) < 2 or nxt[1] == came_from:
                continue
            h1 = heading(n, nxt[1])
            if h1 is None:
                continue
            d = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
            if d > math.radians(45):
                continue
            if f.role is not None:
                sel_straight = True
            elif usable(f) and d < bd:
                best, bd = (ej, en), d
        return None if sel_straight else best

    for n in ends:
        if deg[n] == 1:
            # echtes Ende der Auswahl: alle anschließenden Straßen
            starts = [(ei, end) for ei, end in net.adjacency.get(n, ()) if usable(net.edges[ei])]
        else:
            # Straße hört an einer Kreuzung auf, geht in OSM aber geradeaus weiter
            starts = []
            for ei, end in net.adjacency.get(n, ()):
                e = net.edges[ei]
                if e.role is None:
                    continue
                ids = outward(e, n)
                if len(ids) < 2:
                    continue
                c = straight(n, ids[1])
                if c is not None and c not in starts:
                    starts.append(c)
        if not starts:
            continue
        stats["ends"] += 1
        for ei, end in starts:
            e = net.edges[ei]
            node, left, used = n, length_m, 0.0
            while e is not None and usable(e):
                ids = outward(e, node)
                if any(i not in xy for i in ids):
                    break
                acc = 0.0
                cut = None
                for k in range(1, len(ids)):
                    seg = math.dist(xy[ids[k - 1]], xy[ids[k]])
                    if acc + seg >= left:
                        cut = (k, (left - acc) / seg if seg > 0 else 0.0)
                        break
                    acc += seg
                if cut is None:
                    # ganze Kante
                    marked.add(e.idx)
                    stats["edges"] += 1
                    far = ids[-1]
                    left -= acc
                    used += acc
                    # an einem Abzweig nicht kurz dahinter aufhören: dort mündet etwa ein Feldweg, der als
                    # Einmündung angeschlossen werden soll – noch einmal length_m weiter (insgesamt höchstens
                    # JUNCTION_EXTEND × length_m)
                    if far not in in_sel and len(net.adjacency.get(far, ())) >= 3:
                        left = max(left, min(length_m, JUNCTION_EXTEND * length_m - used))
                    if far in in_sel or left <= 1.0:
                        break
                    # geradeaus weiter (kleinste Richtungsänderung, höchstens 45°)
                    h0 = heading(ids[-2], far)
                    best, bd = None, math.radians(45)
                    for ej, en in net.adjacency.get(far, ()):
                        f = net.edges[ej]
                        if ej == e.idx or not usable(f):
                            continue
                        nxt = outward(f, far)
                        h1 = heading(far, nxt[1])
                        if h0 is None or h1 is None:
                            continue
                        d = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
                        if d < bd:
                            best, bd = f, d
                    e, node = best, far
                    continue
                # angeschnittene Kante: neuer Endknoten
                k, t = cut
                a, b = ids[k - 1], ids[k]
                (la, pa), (lb, pb) = loc[a], loc[b]
                nid = next_id
                next_id -= 1
                stats["locations"][nid] = (la + t * (lb - la), pa + t * (pb - pa))
                keep = ids[:k] + [nid]
                nodes = keep if node == e.u else keep[::-1]   # Wegrichtung beibehalten (Einbahn)
                from array import array
                way = Way(id=e.way.id, nodes=array("q", nodes), tags=dict(e.way.tags))
                stats["partial"].append(Edge(idx=-1, way=way, i0=0, i1=len(nodes) - 1,
                                             oneway=e.oneway, role=ROLE_CONNECTOR))
                stats["partial_src"].append(e.idx)
                break
    for ei in marked:
        net.edges[ei].role = ROLE_CONNECTOR
    log.info("Straßenenden weitergeführt: %d Enden, %d ganze Kanten, %d angeschnitten",
             stats["ends"], stats["edges"], len(stats["partial"]))
    return stats


# Wie ParallelClearance im Writer: Eine fast parallele Straße niedrigerer Klasse auf fast gleicher Höhe führt
# der Writer in größerem Bogen, bis BEND_GAP Spielmeter zwischen den Modellrändern frei sind (höchstens
# BEND_DY m Höhenunterschied, höchstens BEND_ANGLE° Winkel). Für die Böschung zählt dort also mindestens dieser Abstand.
BEND_GAP, BEND_DY, BEND_ANGLE = 3.0, 3.0, 30.0
_RANK = {"motorway": 9, "trunk": 9, "motorway_link": 8, "trunk_link": 8, "primary": 7, "primary_link": 7,
         "secondary": 6, "secondary_link": 6, "tertiary": 5, "tertiary_link": 5, "unclassified": 4,
         "residential": 4, "living_street": 4, "road": 4, "service": 3, "track": 2}


def road_rank(highway) -> int:
    """Klasse wie ParallelClearance.Rank im Writer (höher = wichtiger)."""
    return _RANK.get(highway or "", 1)


def bend_room(gap, dh, minor_rank, major_rank, cos_angle, bend_gap: float = BEND_GAP):
    """Abstand für die Böschung: ``gap``, aber mindestens ``bend_gap``, wo der Writer die Nebenstraße in
    größerem Bogen führt (niedrigere Klasse, fast parallel, Höhenunterschied ≤ BEND_DY)."""
    import numpy as np
    bend = (np.asarray(minor_rank) < np.asarray(major_rank)) & (np.abs(cos_angle) >= math.cos(math.radians(BEND_ANGLE))) \
        & (np.abs(dh) <= BEND_DY)
    return np.where(bend, np.maximum(gap, bend_gap), gap)


SAME_WAY_GAP_M = 100.0


#: So lang (Echtmeter) ist eine Zufahrt höchstens, die als Verbindung zählt
DRIVEWAY_LINK_M = 90.0


#: Zufahrt an der Ecke eines Service-Wegs (corner_driveways): Mindestlänge (m), Knick des Wegs und Abweichung der Zufahrt (Grad)
CORNER_MIN_M, CORNER_TURN, CORNER_OFF = 15.0, 50.0, 30.0


def driveway_links(ways: list, edges: list, loc: dict, profile, max_m: float = DRIVEWAY_LINK_M) -> list:
    """Zufahrten (highway=service, service=driveway), über die ein Service-Weg der Karte erst an eine Straße kommt.

    Zufahrten sind im Netz ausgeschlossen (der Writer zeichnet sie nur, soweit man sie sieht). Oft heißt aber nur das erste
    Stück zwischen Straße und Parkplatz oder Hof so, dahinter geht es als gewöhnlicher Service-Weg weiter: Der endete dann
    offen ein paar Meter vor der Straße, und was daran hängt, war nicht erreichbar. Solche Stücke werden gewöhnliche
    Service-Wege: beide Enden auf Straßen der Karte, an mindestens einem hört dort ein Service- oder Feldweg auf.
    Rückgabe: Kanten mit Rolle (befahrbar, wenn beide Seiten es sind, sonst Sichtstück)."""
    from .network import ROLE_CONNECTOR, ROLE_RAIL, ROLE_VISIBLE, Network, is_bridge, is_tunnel
    from .osmread import Way
    roads = [e for e in edges if e.highway not in FOOT_ONLY and e.role != ROLE_RAIL]
    used, touch, stop = {e.way.id for e in edges}, {}, {}
    for e in roads:
        for n in e.node_ids():
            touch.setdefault(n, []).append(e)
        for n in (e.u, e.v):
            stop.setdefault(n, []).append(e)
    xy = local_xy(loc)
    found, roles = [], {}
    for w in ways:
        a, b = w.nodes[0], w.nodes[-1]
        if (w.tags.get("service") != "driveway" or w.id in used or a == b or a not in touch or b not in touch
                or is_bridge(w.tags) or is_tunnel(w.tags) or any(n not in xy for n in w.nodes)):
            continue
        if any(e.highway in ("motorway", "motorway_link", "trunk", "trunk_link") for n in (a, b) for e in touch[n]):
            continue
        if not any(len(touch[n]) == 1 and len(stop.get(n, ())) == 1 and touch[n][0].highway in ("service", "track") for n in (a, b)):
            continue
        if sum(math.dist(xy[p], xy[q]) for p, q in zip(w.nodes, w.nodes[1:])) > max_m:
            continue
        drivable = all(any(e.role != ROLE_VISIBLE for e in touch[n]) for n in (a, b))
        roles[w.id] = ROLE_CONNECTOR if drivable else ROLE_VISIBLE
        found.append(Way(id=w.id, nodes=w.nodes, tags={k: v for k, v in w.tags.items() if k != "service"}))
    if not found:
        return []
    res = Network(found, profile).edges
    for e in res:
        e.role = roles[e.way.id]
    return res


def corner_driveways(ways: list, edges: list, loc: dict, profile, max_m: float = DRIVEWAY_LINK_M) -> list:
    """Zufahrten (service=driveway) an der Ecke eines Service-Wegs, die ihn dort geradeaus fortsetzen: Der Weg biegt an dem Knoten um
    mindestens CORNER_TURN Grad ab, die Zufahrt weicht höchstens CORNER_OFF Grad von einem seiner beiden Schenkel ab. Als gewöhnlicher
    Service-Weg entsteht dort eine Einmündung; sonst würde die Ecke gerundet und die Zufahrt hinge daneben. Rückgabe: Kanten."""
    import numpy as np
    from .network import ROLE_CONNECTOR, ROLE_RAIL, ROLE_VISIBLE, Network, is_bridge, is_tunnel
    from .osmread import Way
    used, touch = {e.way.id for e in edges}, {}
    for e in edges:
        if e.role != ROLE_RAIL and e.highway not in FOOT_ONLY:
            for n in e.node_ids():
                touch.setdefault(n, []).append(e)
    xy = local_xy(loc)

    def heading(ids, at):
        """Richtung ab ids[0] über mindestens ``at`` m."""
        a = np.array(xy[ids[0]])
        for n in ids[1:]:
            d = np.array(xy[n]) - a
            if np.hypot(*d) >= at:
                break
        return d / max(float(np.hypot(*d)), 1e-9)

    def turn(a, b):
        return math.degrees(math.acos(max(-1.0, min(1.0, float(a @ b)))))

    found, roles = [], {}
    for w in ways:
        if w.tags.get("service") != "driveway" or w.id in used or is_bridge(w.tags) or is_tunnel(w.tags) or any(n not in xy for n in w.nodes) \
                or w.nodes[0] == w.nodes[-1]:
            continue
        length = sum(math.dist(xy[p], xy[q]) for p, q in zip(w.nodes, w.nodes[1:]))
        if not CORNER_MIN_M <= length <= max_m:
            continue
        for ids in (list(w.nodes), list(w.nodes)[::-1]):
            at = touch.get(ids[0], [])
            if len(at) != 1 or at[0].highway != "service" or ids[0] in (at[0].u, at[0].v) or any(n in touch for n in ids[1:]):
                continue
            road = at[0].node_ids()
            if any(n not in xy for n in road):
                continue
            k = road.index(ids[0])
            back, on, off = heading(road[k::-1], 8.0), heading(road[k:], 8.0), heading(ids, 8.0)
            if 180 - turn(back, on) >= CORNER_TURN and 180 - max(turn(off, back), turn(off, on)) <= CORNER_OFF:
                found.append(Way(id=w.id, nodes=w.nodes, tags={k: v for k, v in w.tags.items() if k != "service"}))
                roles[w.id] = ROLE_VISIBLE if at[0].role == ROLE_VISIBLE else ROLE_CONNECTOR
                break
    if not found:
        return []
    res = Network(found, profile).edges
    for e in res:
        e.role = roles[e.way.id]
    return res


SMALL_RING_M = 120.0   # kürzere gesperrte Wege im Kreis zeichnet closed_roads nicht


SHORT_BRIDGE_M, LOT_LINK_M = 12.0, 10.0


def _length(xy) -> float:
    return sum(math.dist(p, q) for p, q in zip(xy, xy[1:]))


def closed_roads(ways: list, edges: list, loc: dict, profile, to_xy, seen=None, near_m: float = 60.0, stretch_m: float = 50.0,
                 link_m: float = 150.0, yards=None, lanes=frozenset(), step_m: float = 10.0, keep_off=None, on_lots=frozenset(),
                 open_ways=(), open_m: float = 50.0) -> list:
    """Wege, die im Netz fehlen, aber neben der Strecke zu sehen sind: gesperrte (access=no|private) und Fahrgassen abseits der
    Parkplätze. Befahrbar werden sie nicht, sie bekommen die Rolle 'visible'.

    ways: diese Wege; edges: Kanten der Karte; to_xy: (lon, lat) → Echtmeter; seen: (lon, lat) → von der Strecke aus zu sehen?
    Je Kante zählen Punkte alle ``step_m``: höchstens ``near_m`` neben einer befahrbaren Straße oder in Sicht. Eine Kante kommt dazu,
    wenn man mindestens 40 % oder ``stretch_m`` von ihr sieht – lange nur bis zum letzten sichtbaren OSM-Knoten –, außerdem kurze
    Verbindungen (bis ``link_m``, auch aus mehreren Wegen hintereinander) zwischen zwei gezeigten Wegen. Freistehende Stücke unter ``stretch_m`` entfallen. Auf ``yards``
    (Firmenflächen, Umriss in lon/lat) nur Kanten dicht an der Strecke: Dort baut der Writer Depot und Hof; die Fahrgassen
    (``lanes``, OSM-Wege) verbinden dort Parkplätze und bleiben. Auf ``keep_off`` (Umriss in Echtmetern: Tankstellen samt Umgebung) kommt
    keine Kante dazu, die dort liegt oder dort an eine Straße der Karte stößt: Der Writer ersetzt die Wege der Tankstelle durch ihr Prefab
    und braucht für dessen Zufahrt eine freie Straße davor. ``on_lots``: Fahrgassen auf Parkplätzen (OSM-Wege), sie zeichnet der Writer mit
    dem Platz; nur Stücke bis LOT_LINK_M verbinden hier zwei andere Wege (vom Parkdeck zur Brücke auf die Straße). ``open_ways``: gewöhnliche
    Wege, die an diesen hängen. Ein kurzer Stummel bleibt, wenn sie ihn über höchstens ``open_m`` an die Karte anschließen (closed_links): Er ist die
    Einfahrt, etwa vom Tor eines Parkplatzes zur Straße."""
    import numpy as np
    from shapely import STRtree
    from shapely.geometry import LineString, Point
    from .network import ROLE_RAIL, ROLE_VISIBLE, Network, is_bridge, is_tunnel
    roads = [e for e in edges if e.role != ROLE_RAIL]
    known = {n for e in roads for n in e.node_ids()}
    used = {e.way.id for e in roads}
    ways = [w for w in ways if w.id not in used and not is_tunnel(w.tags) and all(n in loc for n in w.nodes)]
    # Brücken fehlen; ein kurzer Steg (etwa vom Parkdeck zur Straße) liegt auf dem Boden, sonst endete der Weg dahinter offen
    from .osmread import Way
    ways = [w if not is_bridge(w.tags) else Way(id=w.id, nodes=w.nodes, tags={k: v for k, v in w.tags.items() if k not in ("bridge", "layer")})
            for w in ways if not is_bridge(w.tags) or _length(to_xy(np.array([loc[n] for n in w.nodes], float))) <= SHORT_BRIDGE_M]
    if not ways:
        return []
    lines = []
    for e in roads:
        if e.role == ROLE_VISIBLE or e.highway in FOOT_ONLY:
            continue
        pl = [loc[n] for n in e.node_ids() if n in loc]
        if len(pl) >= 2:
            lines.append(LineString(to_xy(np.array(pl, float))))
    tree = STRtree(lines) if lines else None
    cand = split_edges(Network(ways, profile).edges, known)
    if keep_off is not None and not keep_off.is_empty:
        def barred(e):
            xy = np.asarray(to_xy(np.array([loc[n] for n in e.node_ids()], float)), float)
            line = LineString(xy)
            return (any(n in known and keep_off.contains(Point(p)) for n, p in ((e.u, xy[0]), (e.v, xy[-1])))
                    or line.intersection(keep_off).length > 0.5 * line.length)
        cand = [e for e in cand if not barred(e)]
    cand = [e for e in cand if e.way.id not in on_lots or _length(to_xy(np.array([loc[n] for n in e.node_ids()], float))) <= LOT_LINK_M]
    LONG, SHARE = 200.0, 0.4
    info = []
    for e in cand:
        ll = np.array([loc[n] for n in e.node_ids()], float)
        xy = np.asarray(to_xy(ll), float)
        cum = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(xy, axis=0).T))])
        if e.u == e.v and cum[-1] < SMALL_RING_M:
            info.append((cum, np.zeros(1), np.zeros(1, bool)))   # Umfahrt um ein Haus: 4,5 m breit läge sie an seinen Wänden und auf der Zufahrt
            continue
        n = max(1, int(np.ceil(cum[-1] / step_m)))
        s = np.linspace(0.0, cum[-1], n + 1)
        P = np.column_stack([np.interp(s, cum, xy[:, k]) for k in (0, 1)])
        L = np.column_stack([np.interp(s, cum, ll[:, k]) for k in (0, 1)])
        near = np.array([tree is not None and len(tree.query(Point(p), predicate="dwithin", distance=near_m)) > 0 for p in P])
        inside = yards is not None and e.way.id not in lanes and cum[-1] > 0 and LineString(ll).intersection(yards).length >= 0.5 * LineString(ll).length
        ok = near.copy()
        if seen is not None and not inside:
            for k in np.flatnonzero(~near):
                ok[k] = seen(*L[k])
        info.append((cum, s, ok))
    take: dict = {}                      # Kante → (erster, letzter Knoten)
    for i, (e, (cum, s, ok)) in enumerate(zip(cand, info)):
        if e.way.id in on_lots:
            continue
        length, shown = cum[-1], ok.mean() * cum[-1]
        if not ok.any() or shown < SHARE * length and shown < stretch_m:
            continue
        a, b = 0, len(cum) - 1
        if length > LONG and shown < 0.8 * length:
            a = int(np.searchsorted(cum, s[ok][0], side="right")) - 1
            b = int(np.searchsorted(cum, s[ok][-1], side="left"))
        if b > a:
            take[i] = (a, b)
    # Verbindungen zwischen zwei gezeigten Wegen
    for _ in range(5):
        at = set(known)
        rest: dict = {}                  # Knoten → [(anderer Knoten, Länge, Kante, von, bis)]: was noch fehlt, auch verdeckte Enden gezeigter Wege
        for i, e in enumerate(cand):
            ids, cum = e.node_ids(), info[i][0]
            a, b = take.get(i, (len(ids) - 1, len(ids) - 1))
            if i in take:
                at.update((ids[a], ids[b]))
            for p, q in ((0, a), (b, len(ids) - 1)):
                if q > p and ids[p] != ids[q]:
                    rest.setdefault(ids[p], []).append((ids[q], cum[q] - cum[p], i, p, q))
                    rest.setdefault(ids[q], []).append((ids[p], cum[q] - cum[p], i, p, q))
        more = []
        for n in sorted(at.intersection(rest)):
            # kürzeste Ketten über Wegegrenzen bis zum nächsten gezeigten Weg
            heap, done = [(0.0, n, ())], set()
            while heap:
                d, m, path = heapq.heappop(heap)
                if m in done:
                    continue
                done.add(m)
                if m != n and m in at:
                    more.extend(path)
                    continue
                for o, length, *piece in rest.get(m, ()):
                    if o not in done and d + length <= link_m:
                        heapq.heappush(heap, (d + length, o, path + (tuple(piece),)))
        if not more:
            break
        for i, p, q in more:
            a, b = take.get(i, (p, q))
            take[i] = (min(a, p), max(b, q))
    # freistehende kurze Stücke weg
    parent: dict = {}

    def find(n):
        while parent.setdefault(n, n) != n:
            parent[n] = parent[parent[n]]
            n = parent[n]
        return n

    ends = {}
    for i, (a, b) in take.items():
        ids = cand[i].node_ids()
        ends[i] = (ids[a], ids[b])
        parent[find(ids[a])] = find(ids[b])
    total: dict = {}
    fixed = {find(n) for n in list(parent) if n in known}
    for i, (a, b) in take.items():
        total[find(ends[i][0])] = total.get(find(ends[i][0]), 0.0) + info[i][0][b] - info[i][0][a]
    out = []
    from dataclasses import replace
    for i, (a, b) in sorted(take.items()):
        r = find(ends[i][0])
        if r not in fixed and total[r] < stretch_m:
            continue
        e = cand[i]
        out.append(replace(e, i0=e.i0 + a, i1=e.i0 + b, role=ROLE_VISIBLE))
    # Stummel unter 15 m, die frei enden, außer es geht dort auf einem gewöhnlichen Weg zur Karte weiter
    xy_of = {n: to_xy(np.array([loc[n]], float))[0] for e in out for n in e.node_ids()}
    known |= {n for e in closed_links(open_ways, out, edges, loc, profile, to_xy, open_m) for n in (e.u, e.v)} if open_ways else set()
    while True:
        use: dict = {}
        for e in out:
            for n in (e.u, e.v):
                use[n] = use.get(n, 0) + 1
        keep = [e for e in out if _length([xy_of[n] for n in e.node_ids()]) >= 15.0 or all(use[n] > 1 or n in known for n in (e.u, e.v))]
        if len(keep) == len(out):
            return keep
        out = keep          # dahinter kann der nächste Stummel frei enden


def closed_links(ways: list, found: list, edges: list, loc: dict, profile, to_xy, link_m: float) -> list:
    """Kurze gewöhnliche Wege (bis ``link_m`` Echtmeter), über die ein sonst offenes Ende eines gesperrten Wegs (``found``, aus
    closed_roads) an den nächsten Weg der Karte (``edges``) kommt: Als die Lücken der übrigen Wege geschlossen wurden, fehlte er noch.
    Kreuzt davor ein Fußweg der Karte, geht es hinter ihm weiter bis zur Straße."""
    import numpy as np
    from .network import ROLE_RAIL, ROLE_VISIBLE, Network, is_bridge, is_tunnel
    roads = [e for e in edges if e.role != ROLE_RAIL]
    known = {n for e in roads for n in e.node_ids()}
    streets = {n for e in roads if e.highway not in FOOT_ONLY for n in e.node_ids()}
    use: dict = {}
    for e in found:
        for n in (e.u, e.v):
            use[n] = use.get(n, 0) + 1
    free = {n for n, k in use.items() if k == 1 and n not in known}
    drawn = {frozenset(p) for e in roads + found for p in zip(e.node_ids(), e.node_ids()[1:])}
    ways = [w for w in ways if free.intersection(w.nodes) and not is_bridge(w.tags) and not is_tunnel(w.tags) and all(n in loc for n in w.nodes)]
    at: dict = {}                        # Knoten → [(anderer Knoten, Länge, Kante)]
    for e in split_edges(Network(ways, profile).edges, known | free):
        ids = e.node_ids()
        if e.u == e.v or any(frozenset(p) in drawn for p in zip(ids, ids[1:])):
            continue
        length = _length(to_xy(np.array([loc[n] for n in ids], float)))
        at.setdefault(e.u, []).append((e.v, length, e))
        at.setdefault(e.v, []).append((e.u, length, e))
    out: dict = {}
    for n in sorted(free.intersection(at)):
        # kürzeste Kette bis zu einer Straße, ohne die bis zu irgendeinem Weg der Karte
        first = None
        heap, done = [(0.0, n, ())], set()
        while heap:
            d, m, path = heapq.heappop(heap)
            if m in done:
                continue
            done.add(m)
            if m in known and first is None or m in streets:
                first = path
                if m in streets:
                    break
            for k, (o, length, _) in enumerate(at.get(m, ())):
                if o not in done and d + length <= link_m and (o not in free or o == n):
                    heapq.heappush(heap, (d + length, o, path + ((m, k),)))
        for m, k in first or ():
            e = at[m][k][2]
            e.role = ROLE_VISIBLE
            out[id(e)] = e
    return list(out.values())


def split_edges(edges: list, nodes: set, keep: list = ()) -> list:
    """Kanten an diesen Knoten teilen, damit dort eine Einmündung entsteht (keep bleibt ganz); neu durchnummeriert."""
    from dataclasses import replace
    whole = {id(e) for e in keep}
    out = []
    for e in edges:
        cuts = [] if id(e) in whole else [i for i in range(e.i0 + 1, e.i1) if e.way.nodes[i] in nodes]
        b = [e.i0] + cuts + [e.i1]
        out.extend([e] if not cuts else [replace(e, i0=b[k], i1=b[k + 1]) for k in range(len(b) - 1)])
    top = max(x.idx for x in out) + 1 if out else 0
    for k, e in enumerate(out):
        e.idx = k + top
    return out


def close_end_gaps(net, ends: dict, goal_nodes: set, xy: dict, gap_m: float = 40.0) -> int:
    """Angeschnittene Straßenenden (``extend_ends``), deren Rest bis zum nächsten Knoten höchstens ``gap_m``
    (Echtmeter) lang ist, ganz aufnehmen, wenn an diesem Knoten ein anderes Stück der Karte endet (etwa ein
    Sichtstück desselben Wegs) – sonst bliebe dort eine Lücke. Die ganze Kante bekommt die Rolle
    'connector', das angeschnittene Stück entfällt. Rückgabe: Anzahl geschlossener Lücken."""
    from .network import ROLE_CONNECTOR
    n = 0
    keep, keep_src = [], []
    for part, src in zip(ends.get("partial", []), ends.get("partial_src", [])):
        e = net.edges[src]
        pnodes = set(part.node_ids())
        far = e.v if e.u in pnodes else e.u
        ids = e.node_ids(reverse=(far == e.u))          # vom Anfang des Stücks zum fernen Knoten
        cut = next((i for i in part.node_ids() if i < 0), None)
        if far in pnodes or far not in goal_nodes or cut is None or cut not in xy:
            keep.append(part); keep_src.append(src)
            continue
        # Rest: vom Schnittpunkt über die restlichen Knoten der Kante bis zum fernen Knoten
        last_real = [i for i in part.node_ids() if i > 0]
        k = max(ids.index(i) for i in last_real if i in ids)
        rest = [cut] + ids[k + 1:]
        if any(i not in xy for i in rest):
            keep.append(part); keep_src.append(src)
            continue
        length = sum(math.dist(xy[a], xy[b]) for a, b in zip(rest, rest[1:]))
        # derselbe OSM-Weg geht am fernen Knoten auf der Karte weiter: Lücke bis SAME_WAY_GAP_M schließen (sonst fehlt
        # mitten in einer Straße ein Stück)
        same = any(o.way.id == e.way.id and o.role not in (None, "taken")
                   for oi, _ in net.adjacency.get(far, ()) if oi != src for o in [net.edges[oi]])
        if length > (max(gap_m, SAME_WAY_GAP_M) if same else gap_m):
            keep.append(part); keep_src.append(src)
            continue
        e.role = ROLE_CONNECTOR
        n += 1
    ends["partial"], ends["partial_src"] = keep, keep_src
    if n:
        log.info("Lücken zwischen angeschnittenen Enden und anderen Stücken geschlossen: %d", n)
    return n


# --------------------------------------------------------------------------- 5. Sichtstücke

def _structure(tags: dict) -> tuple[bool, bool, int]:
    from .network import is_bridge, is_tunnel, parse_layer
    return is_bridge(tags), is_tunnel(tags), parse_layer(tags)


def _separated(a: tuple, b: tuple) -> bool:
    """Höhenfreie Kreuzung laut OSM: eine Seite ist Brücke oder Tunnel, oder die Ebenen
    (layer) unterscheiden sich. Sonst ist es eine Kreuzung ohne gemeinsamen Knoten
    (Datenfehler) – dafür wird nichts aufgenommen."""
    return a[0] or a[1] or b[0] or b[1] or a[2] != b[2]


def _seg_cut(p, q, r, s):
    """Schnitt der Strecken p–q und r–s: Anteil t auf p–q, sonst None (Berührung zählt nicht)."""
    d = (q[0] - p[0]) * (s[1] - r[1]) - (q[1] - p[1]) * (s[0] - r[0])
    if abs(d) < 1e-12:
        return None
    t = ((r[0] - p[0]) * (s[1] - r[1]) - (r[1] - p[1]) * (s[0] - r[0])) / d
    u = ((r[0] - p[0]) * (q[1] - p[1]) - (r[1] - p[1]) * (q[0] - p[0])) / d
    if 0.0 < t < 1.0 and 0.0 < u < 1.0:
        return t
    return None


def _cells(p, q, size: float):
    x0, x1 = sorted((p[0], q[0]))
    y0, y1 = sorted((p[1], q[1]))
    for i in range(math.floor(x0 / size), math.floor(x1 / size) + 1):
        for j in range(math.floor(y0 / size), math.floor(y1 / size) + 1):
            yield i, j


def _merge(intervals: list, gap: float) -> list:
    out: list = []
    for a, b in sorted(intervals):
        if out and a <= out[-1][1] + gap:
            out[-1] = (out[-1][0], max(out[-1][1], b))
        else:
            out.append((a, b))
    return out


def _subtract(intervals: list, cuts: list) -> list:
    """Abschnitte ohne die Schnitte (alle als (a, b))."""
    out = list(intervals)
    for c0, c1 in cuts:
        nxt = []
        for a, b in out:
            if c1 <= a or c0 >= b:
                nxt.append((a, b))
                continue
            if c0 > a:
                nxt.append((a, c0))
            if c1 < b:
                nxt.append((c1, b))
        out = nxt
    return out


SIDEWALK_KEYS = ("footway", "cycleway", "path")


TRACK_LINK_M, TRACK_LINK_ROOM_M = 10.0, 24.0


FOOT_LEAD_MIN = 8.0     # kürzere Straßenstummel (m) setzen keinen Fußweg fort: Für einen Kreuzungsarm reicht es nicht


def track_links(ways: list, input_path: str, to_xy) -> tuple:
    """Kurze Pfade (highway=path, höchstens TRACK_LINK_M m) von einem Feldweg zu einem anderen: Dort wechselt man zwischen zwei Feldwegen,
    die dicht nebeneinander laufen. Sie werden selbst Feldweg, damit eine Kreuzung entsteht. Rückgabe: neue Liste, ihre OSM-IDs."""
    import numpy as np
    from .osmread import Way, read_node_locations
    on: dict = {}
    for w in ways:
        if w.tags.get("highway") == "track":
            for n in w.nodes:
                on.setdefault(n, set()).add(w.id)
    cand = [w for w in ways if w.tags.get("highway") == "path" and w.nodes[0] in on and w.nodes[-1] in on
            and not on[w.nodes[0]] & on[w.nodes[-1]]]
    loc = read_node_locations(input_path, {n for w in cand for n in w.nodes}) if cand else {}
    ids = set()
    for w in cand:
        if all(n in loc for n in w.nodes):
            xy = np.asarray(to_xy(np.array([loc[n] for n in w.nodes], float)), float)
            if np.hypot(*np.diff(xy, axis=0).T).sum() <= TRACK_LINK_M:
                ids.add(w.id)
    return [Way(id=w.id, nodes=w.nodes, tags={**w.tags, "highway": "track"}) if w.id in ids else w for w in ways], ids


def spread_track_links(edges: list, ids: set, locations: dict, projector, scale: float) -> int:
    """Wo ein Pfad aus track_links zwei fast parallele Feldwege verbindet, den Knoten des einen so weit wegrücken, dass zwischen beiden
    TRACK_LINK_ROOM_M m (im Spiel) für zwei Einmündungen liegen. Es weicht der Weg, der weiter von den befahrbaren Straßen weg ist;
    beide sind nur zu sehen. Ändert ``locations``; Rückgabe: Anzahl."""
    import numpy as np
    from .network import ROLE_RAIL, ROLE_VISIBLE

    def xy(n):
        return projector.forward(np.array([locations[n][0]]), np.array([locations[n][1]]))[0] if n in locations else None
    at: dict = {}
    for e in edges:
        at.setdefault(e.u, []).append(e)
        at.setdefault(e.v, []).append(e)
    drive = None
    moved = 0
    for link in [e for e in edges if e.way.id in ids]:
        ends = []
        for n in (link.u, link.v):
            arms = [e for e in at.get(n, []) if e is not link]
            if len(arms) < 2 or any(e.role != ROLE_VISIBLE or e.highway != "track" for e in arms) or xy(n) is None:
                break
            dirs = []
            for e in arms:
                p = xy(e.node_ids()[1] if e.u == n else e.node_ids()[-2])
                if p is not None and np.hypot(*(p - xy(n))) > 0.1:
                    dirs.append(((p - xy(n)) / np.hypot(*(p - xy(n))), e))
            # Richtung des durchgehenden Wegs
            pair = min(((float(a @ b), a - b, (ea, eb)) for i, (a, ea) in enumerate(dirs) for b, eb in dirs[i + 1:]), key=lambda t: t[0], default=(1.0, None))
            if pair[0] > -0.8:
                break
            ends.append((n, xy(n), pair[1] / np.hypot(*pair[1]), [e for e in arms if all(e is not q for q in pair[2])]))
        if len(ends) < 2 or abs(float(ends[0][2] @ ends[1][2])) < 0.85:
            continue
        if drive is None:
            drive = np.array([p for e in edges if e.role not in (ROLE_VISIBLE, ROLE_RAIL) for n in e.node_ids() if (p := xy(n)) is not None])
        far = [float(np.hypot(*(drive - p).T).min()) if len(drive) else 0.0 for _, p, *_ in ends]
        (_, stay, along, _), (n, p, _, side) = ends if far[1] >= far[0] else ends[::-1]
        across = np.array([-along[1], along[0]])
        d = float((p - stay) @ across)
        if abs(d) < 1.0 or abs(d) >= TRACK_LINK_ROOM_M / scale:
            continue
        q = stay + across * np.sign(d) * TRACK_LINK_ROOM_M / scale
        new = {n: q}
        # Abzweige auf derselben Seite gehen mit, sonst lägen sie quer über dem Weg: Sackgassen ganz, andere bis zu ihrem Ende immer weniger
        for e in side:
            ids_e = e.node_ids() if e.u == n else e.node_ids()[::-1]
            pts = [xy(k) for k in ids_e]
            if any(v is None for v in pts):
                continue
            cum = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(np.array(pts), axis=0).T))])
            dead = len(at.get(ids_e[-1], [])) == 1
            for k, v, s in zip(ids_e[1:], pts[1:], cum[1:]):
                new[k] = v + (q - p) * (1.0 if dead else 1.0 - s / cum[-1])
        for k, v in new.items():
            locations[k] = tuple(float(c) for c in projector.inverse(v[None, :])[0])
        moved += 1
    return moved


def is_sidewalk_way(tags) -> bool:
    """Gemappter Geh-/Radweg einer Straße (footway=sidewalk, cycleway=sidewalk, path=sidewalk)."""
    return tags.get("highway") in ("footway", "cycleway", "path") and any(tags.get(k) == "sidewalk" for k in SIDEWALK_KEYS)


#: Diese Wege enden an der Sichtweite, auch wenn sie dahinter noch zu sehen wären
FAR_NOT = FOOT_ONLY | {"track", "service"}


def visible_roads(net, xy: dict, loc: dict, classes: frozenset, cross_m: float, near_m: float,
                  extra_edges=(), blocked=frozenset(), tol_m: float = 5.0, gap_m: float = 40.0,
                  min_m: float = 30.0, keep_off_m: float = 15.0, height=None, slope: float = 0.67,
                  tol_h: float = 1.0, id_start: int = -2_000_000_000, role: str | None = None,
                  cut_nodes=frozenset(), cut_m: float = 0.0, label: str = "Sichtstücke",
                  bend_gap: float = BEND_GAP, in_sight=None, sight_m: float = 0.0, through_m: float = 0.0,
                  link_m: float = 0.0, join_m: float = 0.0, stretch_m: float = 0.0, rests=None, near_only=frozenset(),
                  twins=None, round_m: float = 0.0, include=(), in_far_sight=None, round_arm_m: float = 0.0) -> dict:
    """5. Straßen, die man von der Strecke aus sieht oder die unmittelbar daneben liegen.

    Straßen, die nicht zur Auswahl gehören (Klasse in ``classes``), werden mit aufgenommen:

    - Kreuzt eine solche Straße eine Straße der Auswahl höhenfrei – unter einer Brücke
      hindurch, auf einer Brücke darüber oder durch einen Tunnel –, ab der Kreuzung ``cross_m``
      (Echtmeter) in beide Richtungen: über Wegegrenzen hinweg, an Abzweigen nur geradeaus
      (höchstens 45°), an Knoten der Auswahl ist Schluss. Sonst läge z. B. unter einer
      Autobahnbrücke in L1 nichts (der Wirtschaftsweg darunter gehört erst zu L5).
    - Abschnitte höchstens ``near_m`` neben einer Straße der Auswahl (Parallelwege, Abzweige an
      Knoten des Netzes, Wege bis an die Strecke heran). Lücken bis ``gap_m`` werden
      geschlossen; freistehende Stücke unter ``min_m`` entfallen. Mit Geländemodell (``height``:
      (lon, lat) → Höhe) nicht dort, wo die beiden Straßen so verschieden hoch liegen, dass
      zwischen ihren Rändern keine Böschung mit ``slope`` (+ ``tol_h``) Platz hätte – etwa ein
      Feldweg am Fuß eines hohen Autobahndamms: Das Straßengelände endete dort an einer Wand.
      Fast parallel neben einer Straße höherer Klasse und höchstens BEND_DY m höher oder tiefer zählt
      mindestens ``bend_gap`` (Echtmeter) als Abstand – der Writer führt den Weg dort in größerem Bogen.

    - Mit ``in_sight`` ((lon, lat) → sichtbar?, siehe sight.py): Wo so ein Stück mitten auf einer Straße
      oder einem Fuß-/Radweg enden würde, geht es weiter, solange man es von der Strecke aus
      sieht – das Vierfache von ``sight_m`` am Stück höchstens, verdeckte Lücken bis ``gap_m`` eingeschlossen, an Knoten
      geradeaus, sonst in alle Abzweige; Fuß- und Radwege ebenso.
      Steile Abschnitte bleiben offen. ``in_far_sight``: wie ``in_sight``, aber mit größerer Reichweite; damit gehen
      Straßen (keine Feld-, Service- und Fußwege) weiter, die ein paar Meter außerhalb der Sichtweite neben der Strecke herlaufen.

    - Mit ``in_sight`` und ``stretch_m`` dazu alle Straßen, Feld-, Fuß- und Radwege, die man von der Strecke aus sieht, auch wenn kein
      Stück in ``near_m`` liegt oder sie von einem gezeigten Stück nur seitlich abzweigen (eine Wohnstraße mit ihren
      Zufahrten 70 m neben der Autobahn). Freistehende Stücke, von denen man weniger als ``stretch_m`` sieht, entfallen.
      Kanten in ``near_only`` nicht (Wege auf Firmenflächen,
      auf denen der Writer ein Depot baut).

    - Mit ``rests`` ({Kante aus ``blocked``: [(Schnittknoten, Knoten am Anfang des vergebenen Stücks)]}): Hinter einem angeschnittenen
      Straßenende geht die Straße ab dem Schnittknoten weiter, solange man sie sieht.

    - Mit ``through_m``: Bleiben an einem Knoten nur eine befestigte Straße und ein Schotterweg
      und führt einer von beiden dort geradeaus weiter, kommen die ersten ``through_m`` davon dazu.

    - Mit ``link_m``: Lücken im Netz bis zu dieser Länge – vom Ende eines aufgenommenen Stücks bis zum nächsten
      Knoten mit einer aufgenommenen Straße, oder eine ganze Kante zwischen zwei solchen Knoten. Einer der Knoten darf auch das
      Ende eines aufgenommenen Fußwegs sein, der dort sonst aufhört (``twins``: dessen eigener Knoten → OSM-Knoten).

    - Mit ``round_arm_m``: Von einem gezeigten Kreisverkehr der ganze Ring und so viel von jeder seiner Straßen.

    - Mit ``round_m``: Hört ein mindestens ``min_m`` langes Stück mitten auf einer Kante auf und fehlen bis zum nächsten Knoten höchstens
      so viele Meter, gehört auch der Rest dazu – ein Feldweg soll nicht mitten in der Wiese enden, nur weil eine Kuppe ihn verdeckt.
      Ebenso Lücken bis zu dieser Länge zwischen zwei Stücken derselben Kante.

    An Knoten einer Autobahn-/Kraftfahrstraßenfahrbahn (z. B. Betriebszufahrten) enden die
    Stücke ``keep_off_m`` davor – ebenerdige Einmündungen in die Fahrbahn gibt es im Spiel nicht.
    Höhere Stufen setzen die Straßen fort. Ganze Kanten bekommen die Rolle 'visible';
    angeschnittene Kanten werden als neue Kanten mit berechneten Endknoten (negative IDs,
    offenes Ende "cut") zurückgegeben.

    ``extra_edges``: weitere Kanten der Auswahl außerhalb von ``net`` (z. B. angeschnittene
    Straßenenden); ``blocked``: Kanten von ``net``, die schon teilweise vergeben sind.
    ``xy`` muss auch die berechneten Knoten der ``extra_edges`` enthalten.
    ``role``: Rolle der aufgenommenen Kanten (Vorgabe ``visible``); ``cut_nodes``: Knoten, um die
    herum die Stücke immer ``cut_m`` weit unterbrochen werden (Gleise an Bahnübergängen).
    ``include``: Abschnitte [(Kante, von, bis)], die immer dazugehören (Gleise an Bahnsteigen); ein Stück, das als kurzer Stummel
    entfiele, bleibt so weit.

    Rückgabe: {"crossings", "ways", "near_ways", "edges", "dropped", "kept_off", "seen_m", "continued": {Kante},
    "partial": [Edge], "shown": [(Kante, von, bis)] der aufgenommenen Stücke, "locations": {id: (lon, lat)}}.
    """
    from array import array

    import numpy as np

    from .network import ROLE_VISIBLE, Edge, is_tunnel
    from .osmread import Way

    role = role or ROLE_VISIBLE
    stats = {"crossings": 0, "ways": 0, "near_ways": 0, "edges": 0, "dropped": 0, "kept_off": 0,
             "steep_m": 0.0, "cut_points": 0, "seen_m": 0.0, "continued": set(), "partial": [], "shown": [], "locations": {}}
    if cross_m <= 0 and near_m <= 0:
        return stats

    # Straßen der Auswahl: Segmente in einem Raster
    cell = 100.0
    grid: dict = {}
    sel_nodes: set[int] = set()
    carriage: set[int] = set()      # Knoten von Autobahn-/Kraftfahrstraßenfahrbahnen
    for e in [e for e in net.edges if e.role is not None] + list(extra_edges):
        ids = e.node_ids()
        sel_nodes.update(ids)
        if e.highway in ("motorway", "trunk"):
            carriage.update(ids)
        st = _structure(e.way.tags)
        half = 8.0 if e.highway in ("motorway", "trunk") else 4.0   # Modellrand ab Linie (etwa)
        rank = road_rank(e.highway)
        for a, b in zip(ids, ids[1:]):
            pa, pb = xy.get(a), xy.get(b)
            if pa is None or pb is None:
                continue
            seg = (a, b, pa, pb, st, half, rank)
            for c in _cells(pa, pb, cell):
                grid.setdefault(c, []).append(seg)

    def real(n):
        """OSM-Knoten; Fußwege haben an Feldwegen eigene Knoten an derselben Stelle (``twins``: eigener → OSM-Knoten)."""
        return (twins or {}).get(n, n)

    def usable(e) -> bool:
        # gemappte Gehwege einer Straße (footway=sidewalk u. ä.) sind dabei: der Writer baut sie als eigenen
        # Fußweg (Straßentyp „un sidewalk road“), an Kreuzungen abgehängt wie andere Fußwege
        return e.role is None and e.highway in classes and e.idx not in blocked

    geo_cache: dict = {}

    def geo(ei):
        """Knoten, Punkte und Laufmeter einer Kante (None ohne Koordinaten). Auch Ringe, die am selben Knoten beginnen und enden
        (Umfahrung einer Halle) – nur nicht auf Firmenflächen (``near_only``): An der Zufahrt des Depots entstünde sonst eine Kreuzung."""
        if ei not in geo_cache:
            e = net.edges[ei]
            ids = e.node_ids()
            pts = [xy.get(n) for n in ids]
            if any(p is None for p in pts) or ids[0] == ids[-1] and (len(ids) < 4 or ei in near_only):
                geo_cache[ei] = None
            else:
                cum = [0.0]
                for p, q in zip(pts, pts[1:]):
                    cum.append(cum[-1] + math.dist(p, q))
                geo_cache[ei] = (ids, pts, cum) if cum[-1] > 0 else None
        return geo_cache[ei]

    # angeschnittene Straßenenden: freier Rest der Kante (von, bis) und die Schnittknoten an seinen Enden
    remain: dict[int, tuple] = {}
    for ei, cuts in (rests or {}).items():
        g = geo(ei)
        if g is None or net.edges[ei].highway not in classes:
            continue
        ids, pts, cum = g
        lo, hi, at = 0.0, cum[-1], {}
        for node, start in cuts:
            q = xy.get(node)
            if q is None:
                continue
            # Laufmeter des Schnittpunkts auf der Kante
            best = min((math.dist(q, (p[0] + t * (r[0] - p[0]), p[1] + t * (r[1] - p[1]))), cum[k] + t * (cum[k + 1] - cum[k]))
                       for k, (p, r) in enumerate(zip(pts, pts[1:]))
                       for t in [max(0.0, min(1.0, ((q[0] - p[0]) * (r[0] - p[0]) + (q[1] - p[1]) * (r[1] - p[1]))
                                              / max((r[0] - p[0]) ** 2 + (r[1] - p[1]) ** 2, 1e-9)))])[1]
            if start == ids[0]:
                lo = max(lo, best)
                at[best] = node
            else:
                hi = min(hi, best)
                at[best] = node
        if at and hi - lo > tol_m:
            remain[ei] = (lo, hi, {s: n for s, n in at.items() if s in (lo, hi)})

    cover: dict[int, list] = {}
    anchors: dict[int, list] = {}
    steep: dict[int, list] = {}     # Nahabschnitte, die wegen des Höhenunterschieds entfallen

    def add(ei, a, b, anchor: bool) -> None:
        if b > a:
            cover.setdefault(ei, []).append((a, b))
            if anchor:
                anchors.setdefault(ei, []).append((a, b))

    # --- höhenfreie Kreuzungen
    crossings: list[tuple[int, float]] = []
    crossed_ways: set[int] = set()
    if cross_m > 0:
        for e in net.edges:
            if not usable(e):
                continue
            g = geo(e.idx)
            if g is None:
                continue
            ids, pts, cum = g
            st = _structure(e.way.tags)
            for k in range(len(ids) - 1):
                seen: set[int] = set()
                for c in _cells(pts[k], pts[k + 1], cell):
                    for seg in grid.get(c, ()):
                        if id(seg) in seen:
                            continue
                        seen.add(id(seg))
                        sa, sb, qa, qb, sst = seg[:5]
                        if sa in (ids[k], ids[k + 1]) or sb in (ids[k], ids[k + 1]):
                            continue
                        # im Tunnel sieht man nichts von dem, was darüber liegt
                        if not _separated(st, sst) or sst[1]:
                            continue
                        t = _seg_cut(pts[k], pts[k + 1], qa, qb)
                        if t is None:
                            continue
                        crossings.append((e.idx, cum[k] + t * (cum[k + 1] - cum[k])))
                        crossed_ways.add(e.way.id)

    def heading(p, q):
        return math.atan2(q[1] - p[1], q[0] - p[0])

    def walk(ei: int, s: float, forward: bool, left: float) -> None:
        seen = {(ei, forward)}
        while True:
            ids, pts, cum = geo(ei)
            length = cum[-1]
            if forward:
                if s + left <= length:
                    add(ei, s, s + left, True)
                    return
                add(ei, s, length, True)
                left -= length - s
                node, came = ids[-1], (pts[-2], pts[-1])
            else:
                if s - left >= 0.0:
                    add(ei, s - left, s, True)
                    return
                add(ei, 0.0, s, True)
                left -= s
                node, came = ids[0], (pts[1], pts[0])
            if left <= 1.0 or node in sel_nodes:
                return
            h0 = heading(*came)
            best, bd = None, math.radians(45)
            for ej, end in net.adjacency.get(node, ()):
                if ej == ei or not usable(net.edges[ej]):
                    continue
                g = geo(ej)
                if g is None:
                    continue
                fpts = g[1]
                fwd = end == 0
                h1 = heading(fpts[0], fpts[1]) if fwd else heading(fpts[-1], fpts[-2])
                d = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
                if d < bd:
                    best, bd = (ej, fwd), d
            if best is None or best in seen:
                return
            seen.add(best)
            ei, forward = best
            s = 0.0 if forward else geo(ei)[2][-1]

    for ei, s in crossings:
        walk(ei, s, True, cross_m)
        walk(ei, s, False, cross_m)

    # --- unmittelbar neben der Strecke
    near_ways: set[int] = set()
    if near_m > 0:
        step = max(1.0, min(5.0, near_m / 4.0))
        for e in net.edges:
            if not usable(e) or is_tunnel(e.way.tags):
                continue
            g = geo(e.idx)
            if g is None:
                continue
            ids, pts, cum = g
            P = np.asarray(pts, float)
            lo = P.min(axis=0) - near_m
            hi = P.max(axis=0) + near_m
            found: dict = {}
            for i in range(math.floor(lo[0] / cell), math.floor(hi[0] / cell) + 1):
                for j in range(math.floor(lo[1] / cell), math.floor(hi[1] / cell) + 1):
                    for seg in grid.get((i, j), ()):
                        if not seg[4][1]:       # aus einem Tunnel der Auswahl sieht man nichts
                            found[id(seg)] = seg
            if not found:
                continue
            fs = list(found.values())
            A = np.array([sg[2] for sg in fs], float)
            AB = np.array([sg[3] for sg in fs], float) - A
            L2 = np.maximum((AB ** 2).sum(axis=1), 1e-9)
            LLn = np.array([loc.get(n, (np.nan, np.nan)) for n in ids], float)
            ss, qs, ls, ds = [], [], [], []
            for k in range(len(pts) - 1):
                n = max(1, math.ceil((cum[k + 1] - cum[k]) / step))
                t = np.arange(n) / n
                ss.append(cum[k] + t * (cum[k + 1] - cum[k]))
                qs.append(P[k] + t[:, None] * (P[k + 1] - P[k]))
                ls.append(LLn[k] + t[:, None] * (LLn[k + 1] - LLn[k]))
                ds.append(np.repeat(((P[k + 1] - P[k]) / max(cum[k + 1] - cum[k], 1e-9))[None, :], n, axis=0))
            ss.append(np.array([cum[-1]]))
            qs.append(P[-1:])
            ls.append(LLn[-1:])
            ds.append(ds[-1][-1:])
            S = np.concatenate(ss)
            Q = np.concatenate(qs)
            LQ = np.concatenate(ls)
            DQ = np.concatenate(ds)
            d = np.full(len(Q), np.inf)
            near_seg = np.zeros(len(Q), int)
            near_t = np.zeros(len(Q))
            for c0 in range(0, len(Q), 512):
                q = Q[c0:c0 + 512, None, :]
                t = np.clip(((q - A[None]) * AB[None]).sum(axis=2) / L2[None], 0.0, 1.0)
                D = np.sqrt(((q - A[None] - t[..., None] * AB[None]) ** 2).sum(axis=2))
                arg = D.argmin(axis=1)
                rows = np.arange(len(arg))
                d[c0:c0 + 512] = D[rows, arg]
                near_seg[c0:c0 + 512] = arg
                near_t[c0:c0 + 512] = t[rows, arg]
            mask = d <= near_m
            if not mask.any():
                continue
            bad = np.zeros(len(Q), bool)
            need = np.zeros(len(Q))         # nötige Neigung der Böschung
            if height is not None:
                idx = np.flatnonzero(mask)
                sa = np.array([loc.get(fs[i][0], (np.nan, np.nan)) for i in near_seg[idx]], float)
                sb = np.array([loc.get(fs[i][1], (np.nan, np.nan)) for i in near_seg[idx]], float)
                LC = sa + near_t[idx, None] * (sb - sa)
                ok = np.isfinite(LC).all(axis=1) & np.isfinite(LQ[idx]).all(axis=1)
                if ok.any():
                    hq = np.asarray(height(LQ[idx][ok, 0], LQ[idx][ok, 1]), float)
                    hc = np.asarray(height(LC[ok, 0], LC[ok, 1]), float)
                    half = np.array([fs[i][5] for i in near_seg[idx][ok]], float)
                    gap = np.maximum(d[idx][ok] - half - 3.0, 0.0)
                    io = near_seg[idx][ok]
                    sd = AB[io] / np.sqrt(L2[io])[:, None]
                    cos = (DQ[idx][ok] * sd).sum(axis=1)
                    rk = np.array([fs[i][6] for i in io], int)
                    room = bend_room(gap, hq - hc, road_rank(e.highway), rk, cos, bend_gap)
                    bad[idx[ok]] = np.abs(hq - hc) > tol_h + slope * room
                    need[idx[ok]] = (np.abs(hq - hc) - tol_h) / np.maximum(room, 0.1)
                    # kurze Stelle mitten im Weg, an der eine etwas steilere Böschung reicht: wie in trim_steep_visible kein Schnitt
                    k = 0
                    while k < len(S):
                        j = k
                        while j + 1 < len(S) and bad[j + 1] == bad[k]:
                            j += 1
                        if bad[k] and k > 0 and j + 1 < len(S) and mask[k - 1] and mask[j + 1] \
                                and S[j + 1] - S[k - 1] <= gap_m and need[k:j + 1].max() <= STEEP_BANK:
                            bad[k:j + 1] = False
                        k = j + 1
            good = mask & ~bad

            def runs(m):
                out = []
                k, n = 0, len(S)
                while k < n:
                    if m[k]:
                        j = k
                        while j + 1 < n and m[j + 1]:
                            j += 1
                        out.append((float(S[k]), float(S[j])))
                        k = j + 1
                    else:
                        k += 1
                return out

            cuts = [(max(a - step, 0.0), b + step) for a, b in runs(bad)]
            if cuts:
                steep.setdefault(e.idx, []).extend(cuts)
                stats["steep_m"] += sum(b - a for a, b in runs(bad))
            for a, b in _subtract(_merge(runs(good), gap_m), cuts):
                add(e.idx, a, b, False)
            if good.any():
                near_ways.add(e.way.id)

    must: dict[int, list] = {}
    for ei, a, b in include:
        add(ei, a, b, False)
        must.setdefault(ei, []).append((a, b))

    close = {ei: _merge(ivs, 0.0) for ei, ivs in cover.items()}      # nah an der Strecke oder an einer Kreuzung

    # --- was man von der Strecke aus sieht: ganze Straßen, dann offene Enden weiterführen
    stats["sight_m"] = 0.0
    stats["sight_ends"] = 0
    if in_sight is not None and sight_m > 0:
        cache: dict = {}

        def lonlat(ei, s):
            ids, _, cum = geo(ei)
            k = max(m for m in range(len(cum) - 1) if cum[m] <= s + 1e-9)
            t = (s - cum[k]) / max(cum[k + 1] - cum[k], 1e-9)
            (la, pa), (lb, pb) = loc[ids[k]], loc[ids[k + 1]]
            return la + t * (lb - la), pa + t * (pb - pa)

        def visible(ei, s, end=False):
            """``end``: am offenen Ende eines gezeigten Stücks, dort zählt für Straßen die größere Reichweite."""
            far = end and in_far_sight is not None and net.edges[ei].highway not in FAR_NOT
            key = (ei, round(s), far)
            if key not in cache:
                cache[key] = bool((in_far_sight if far else in_sight)(*lonlat(ei, s)))
            return cache[key]

        def open_air(ei):
            e = net.edges[ei]
            return (usable(e) or ei in remain) and not is_tunnel(e.way.tags) and geo(ei) is not None

        def bounds(ei):
            """Von wo bis wo die Kante zu haben ist (hinter einem angeschnittenen Straßenende nur ihr Rest)."""
            return remain[ei][:2] if ei in remain else (0.0, geo(ei)[2][-1])

        def onward(ei, forward):
            """Weiterführende Kanten am Ende von ei: die geradeste bis 45°, sonst alle."""
            ids, pts, cum = geo(ei)
            node, p, q = (ids[-1], pts[-2], pts[-1]) if forward else (ids[0], pts[1], pts[0])
            if node in sel_nodes or bounds(ei)[1 if forward else 0] != (cum[-1] if forward else 0.0):
                return []
            h0, out = heading(p, q), []
            for ej, end in net.adjacency.get(node, ()):
                if ej == ei or not open_air(ej) or ej in remain:
                    continue
                f = geo(ej)[1]
                h1 = heading(f[0], f[1]) if end == 0 else heading(f[-1], f[-2])
                out.append((abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi), ej, end == 0))
            out.sort()
            if any(ej in cover for _, ej, _ in out):
                return []                       # dort geht schon ein Stück weiter
            return [o[1:] for o in (out[:1] if out and out[0][0] <= math.radians(45) else out)]

        SIGHT_STEP, SIGHT_HIDE, SIGHT_PATH = 5.0, 10.0, 4.0   # Länge höchstens das Vierfache der Sichtweite

        def soon(ej, fw, hidden):
            """Wird die Kante ej nach so viel verdeckter Strecke (Lücke zusammen höchstens gap_m) wieder sichtbar?"""
            length = geo(ej)[2][-1]
            for d in np.arange(SIGHT_STEP, max(gap_m - hidden, SIGHT_STEP) + 1e-6, SIGHT_STEP):
                d = min(d, length)
                if visible(ej, d if fw else length - d, True):
                    return True
                if d >= length:
                    break
            return False

        # alle Straßen, die man sieht: Abtastung alle SIGHT_SCAN m, Stücke bis zum letzten sichtbaren Punkt
        SIGHT_SCAN = 10.0
        if stretch_m > 0:
            for e in net.edges:
                ei = e.idx
                if ei in near_only or not open_air(ei):
                    continue
                lo, hi = bounds(ei)
                have = _merge(cover.get(ei, []), 0.0)
                n = max(1, math.ceil((hi - lo) / SIGHT_SCAN))
                run = None
                for k in range(n + 2):
                    s = lo + (hi - lo) * min(k, n) / n
                    ok = k <= n and not any(x < s < y for x, y in steep.get(ei, [])) \
                        and (any(x <= s <= y for x, y in have) or visible(ei, s))
                    if ok:
                        run = (run[0], s) if run else (s, s)
                    elif run:
                        a, b = run if run[1] > run[0] else (max(run[0] - SIGHT_SCAN / 4, lo), min(run[1] + SIGHT_SCAN / 4, hi))
                        stats["seen_m"] += b - a - sum(max(0.0, min(b, y) - max(a, x)) for x, y in have)
                        add(ei, a, b, False)
                        run = None
            stats["seen_m"] = round(stats["seen_m"])

        todo = []
        for ei, ivs in list(cover.items()):
            if not open_air(ei):
                continue
            length = geo(ei)[2][-1]
            for a, b in _merge(ivs, gap_m):
                todo.append((ei, b, True, 0.0, 0.0))
                todo.append((ei, a, False, 0.0, 0.0))
        done = set()
        while todo:
            ei, s, forward, used, hidden = todo.pop(0)
            length = geo(ei)[2][-1]
            if (ei, round(s), forward) in done:
                continue
            done.add((ei, round(s), forward))
            sg = 1.0 if forward else -1.0
            goal = bounds(ei)[1 if forward else 0]
            others = [iv for iv in cover.get(ei, []) if iv[0] <= s + sg <= iv[1]]
            if others:                          # schon ein anderes Stück
                continue
            pos = last = s
            ok = True
            while abs(goal - pos) > 1e-6:
                nxt = goal if abs(goal - pos) <= SIGHT_STEP else pos + sg * SIGHT_STEP
                step_len = abs(nxt - pos)
                if used + step_len > SIGHT_PATH * sight_m or any(x < max(pos, nxt) and y > min(pos, nxt) for x, y in steep.get(ei, [])):
                    ok = False
                    break
                pos = nxt
                used += step_len
                if visible(ei, pos, True):
                    last, hidden = pos, 0.0
                else:
                    hidden += step_len
                    if hidden <= SIGHT_HIDE:    # das Ende selbst liegt im Verdeckten
                        last = pos
                    if hidden > gap_m:
                        ok = False
                        break
            # verdeckter Rest bis zum nächsten Knoten zählt mit, wenn es dahinter sichtbar weitergeht
            if ok:
                nexts = onward(ei, forward)
                if hidden > 0 and not any(soon(ej, fw, hidden) for ej, fw in nexts):
                    nexts = []
                else:
                    last = pos
                for ej, fw in nexts:
                    todo.append((ej, 0.0 if fw else geo(ej)[2][-1], fw, used, hidden))
            if abs(last - s) > 1e-6:
                add(ei, min(s, last), max(s, last), False)
                stats["sight_m"] += abs(last - s)
                stats["sight_ends"] += 1
        stats["sight_m"] = round(stats["sight_m"])

    # --- Kreisverkehre: Ist ein Stück des Rings zu sehen, gehören der ganze Ring und der Anfang aller seiner Straßen dazu. Mit nur
    # zweien davon wäre es kein Kreisverkehr, sondern eine kurz geteilte Straße.
    stats["round_arms"] = 0
    if in_sight is not None and round_arm_m > 0:
        def ring(ei):
            return net.edges[ei].way.tags.get("junction") in ("roundabout", "circular")

        todo = [ei for ei in cover if ring(ei)]
        rings = set(todo)
        while todo:
            ei = todo.pop()
            ids, _, cum = geo(ei)
            add(ei, 0.0, cum[-1], False)
            for n in (ids[0], ids[-1]):
                for ej, _ in net.adjacency.get(n, ()):
                    if ej in rings or not usable(net.edges[ej]) or geo(ej) is None:
                        continue
                    if ring(ej):
                        rings.add(ej)
                        todo.append(ej)
                    elif net.edges[ej].highway not in FAR_NOT:
                        # über kurze Kanten hinweg geradeaus weiter
                        left, ek, node, seen_e = round_arm_m, ej, n, set()
                        while left > 1 and ek is not None:
                            seen_e.add(ek)
                            kids, kp, kc = geo(ek)
                            fw = kids[0] == node
                            take = min(left, kc[-1])
                            add(ek, 0.0 if fw else kc[-1] - take, take if fw else kc[-1], False)
                            left -= take
                            node = kids[-1] if fw else kids[0]
                            h0 = heading(kp[-2], kp[-1]) if fw else heading(kp[1], kp[0])
                            best = None
                            for em, end in net.adjacency.get(node, ()):
                                if em in seen_e or ring(em) or not usable(net.edges[em]) or geo(em) is None or net.edges[em].highway in FAR_NOT:
                                    continue
                                f = geo(em)[1]
                                h1 = heading(f[0], f[1]) if end == 0 else heading(f[-1], f[-2])
                                turn = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
                                if turn <= math.radians(45) and (best is None or turn < best[0]):
                                    best = (turn, em)
                            ek = best[1] if best and node not in sel_nodes else None
                        stats["round_arms"] += 1

    # --- kurze Lücken im Netz: Endet ein gezeigtes Stück höchstens link_m vor einem Knoten, an dem schon eine gezeigte Straße
    # liegt, geht es bis dorthin weiter; ebenso ganze Kanten zwischen zwei solchen Knoten (die letzten 10 m eines asphaltierten
    # Feldwegs bis zur Landstraße). Sonst hörte die Straße dicht vor der nächsten auf, und die Einmündung fehlte.
    stats["links"] = 0
    if link_m > 0:
        def shown_nodes(foot: bool) -> dict:
            """Knoten, an denen gezeigte Fußwege bzw. Straßen enden: wie viele."""
            out: dict = {}
            for ei, ivs in cover.items():
                if (net.edges[ei].highway in FOOT_ONLY) != foot:
                    continue
                ids, _, cum = geo(ei)
                m = _merge(ivs, gap_m)
                if min(a for a, _ in m) <= tol_m:
                    out[real(ids[0])] = out.get(real(ids[0]), 0) + 1
                if max(b for _, b in m) >= cum[-1] - tol_m:
                    out[real(ids[-1])] = out.get(real(ids[-1]), 0) + 1
            return out

        def close_links() -> None:
            # ein Fußweg braucht dort irgendeinen Weg, eine Straße eine andere Straße (sonst bliebe ein Stummel bis zum Fußweg) – oder
            # einen Fußweg, der dort aufhört: Dann ist sie seine Fortsetzung bis zur nächsten Straße
            roads_at, foot_at = shown_nodes(False), shown_nodes(True)
            at_any = set(roads_at) | set(foot_at)
            at_road = set(roads_at) | {n for n, k in foot_at.items() if k == 1}
            for e in net.edges:
                if not (usable(e) or e.idx in remain and e.idx in cover) or is_tunnel(e.way.tags) or geo(e.idx) is None:
                    continue
                ids, _, cum = geo(e.idx)
                lo, hi = remain[e.idx][:2] if e.idx in remain else (0.0, cum[-1])
                at = at_any if e.highway in FOOT_ONLY else at_road
                at0, at1 = lo > 0.0 or ids[0] in at, hi < cum[-1] or ids[-1] in at
                have = _merge(cover[e.idx], gap_m) if e.idx in cover else []
                # Lücken der Kante: vor dem ersten, hinter dem letzten Stück, ohne Stück die ganze Kante – nur, wenn der Knoten
                # dort (bei der ganzen Kante beide) schon an einer gezeigten Straße liegt
                holes = [(lo, have[0][0], at0), (have[-1][1], hi, at1)] if have else [(lo, hi, at0 and at1)]
                for a, b, ok in holes:
                    if ok and tol_m < b - a <= link_m and not any(ids[k] in cut_nodes and a - cut_m <= cum[k] <= b + cut_m for k in range(len(ids))):
                        add(e.idx, a, b, False)
                        stats["links"] += 1

        close_links()

    # --- verdeckte Lücken: Geht eine Straße am offenen Ende eines Stücks weiter und kommt nach höchstens join_m wieder ein gezeigtes
    # Stück oder ein Knoten, an dem eine gezeigte Straße liegt, gehört das Stück dazwischen dazu – sonst endete sie hinter dem
    # nächsten Haus, und an ihrer Einmündung fehlte der Arm. An Knoten geht es geradeaus (bis 45°).
    stats["joined_m"] = 0.0
    if join_m > 0:
        def road(e):
            return usable(e) and e.idx not in remain and e.idx not in near_only and e.highway not in FOOT_ONLY and e.highway != "track" \
                and not is_tunnel(e.way.tags) and geo(e.idx) is not None

        def at_shown(node):
            """Endet an dem Knoten eine gezeigte Straße?"""
            if node in sel_nodes:
                return True
            for ej, end in net.adjacency.get(node, ()):
                if ej in cover and net.edges[ej].highway not in FOOT_ONLY and geo(ej) is not None:
                    m, total = _merge(cover[ej], gap_m), geo(ej)[2][-1]
                    if m[0][0] <= tol_m if end == 0 else m[-1][1] >= total - tol_m:
                        return True
            return False

        def goes_on(ei, forward):
            """Führt am Ende der Kante schon eine gezeigte Straße geradeaus (bis 45°) weiter? Eine abzweigende Einfahrt zählt nicht:
            Mit ihr allein wäre der Knoten eine Kurve in die Einfahrt statt einer Einmündung."""
            ids, pts, _ = geo(ei)
            node = ids[-1] if forward else ids[0]
            h0 = heading(pts[-2], pts[-1]) if forward else heading(pts[1], pts[0])
            for ej, end in net.adjacency.get(node, ()):
                if ej == ei or ej not in cover or net.edges[ej].highway in FOOT_ONLY or geo(ej) is None:
                    continue
                _, f, total = geo(ej)
                m = _merge(cover[ej], gap_m)
                h1 = heading(f[0], f[1]) if end == 0 else heading(f[-1], f[-2])
                if (m[0][0] <= tol_m if end == 0 else m[-1][1] >= total[-1] - tol_m) \
                        and abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi) <= math.radians(45):
                    return True
            return False

        def bridge_gap(ei, s, forward):
            """Der Straße ab s folgen: die Lücken [(Kante, von, bis)] bis zum nächsten gezeigten Stück oder None."""
            found, used, seen_e = [], 0.0, {ei}
            while True:
                ids, pts, cum = geo(ei)
                ahead = [iv for iv in _merge(cover.get(ei, []), gap_m) if (iv[0] > s + tol_m if forward else iv[1] < s - tol_m)]
                goal = (ahead[0][0] if forward else ahead[-1][1]) if ahead else cum[-1] if forward else 0.0
                used += abs(goal - s)
                a, b = min(s, goal), max(s, goal)
                if used > join_m or any(x < b and y > a for x, y in steep.get(ei, [])) \
                        or any(ids[k] in cut_nodes and a - cut_m <= cum[k] <= b + cut_m for k in range(len(ids))):
                    return None
                if b - a > 0:
                    found.append((ei, a, b))
                if ahead:
                    return found
                node = ids[-1] if forward else ids[0]
                if at_shown(node):
                    return found
                h0 = heading(pts[-2], pts[-1]) if forward else heading(pts[1], pts[0])
                best = None
                for ej, end in net.adjacency.get(node, ()):
                    if ej in seen_e or not road(net.edges[ej]):
                        continue
                    f = geo(ej)[1]
                    h1 = heading(f[0], f[1]) if end == 0 else heading(f[-1], f[-2])
                    w = abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi)
                    if w <= math.radians(45) and (best is None or w < best[0]):
                        best = (w, ej, end == 0)
                if best is None:
                    return None
                _, ei, forward = best
                seen_e.add(ei)
                s = 0.0 if forward else geo(ei)[2][-1]

        # wiederholen, bis nichts mehr dazukommt: Eine geschlossene Lücke kann das Ziel der nächsten sein (die Querstraße hinter den Häusern)
        more = True
        while more:
            more = False
            for ei in sorted(cover):
                if not road(net.edges[ei]):
                    continue
                ids, _, cum = geo(ei)
                for a, b in _merge(cover[ei], gap_m):
                    for s, forward in ((a, False), (b, True)):
                        at_node = s >= cum[-1] - tol_m if forward else s <= tol_m
                        if at_node and goes_on(ei, forward):
                            continue
                        for ej, x, y in bridge_gap(ei, s, forward) or ():
                            if any(p <= x + 0.01 and q >= y - 0.01 for p, q in _merge(cover.get(ej, []), 0.0)):
                                continue                # schon dabei
                            add(ej, x, y, False)
                            stats["joined_m"] += y - x
                            more = True
        stats["joined_m"] = round(stats["joined_m"])

    # --- Reste: Hört ein Stück mitten auf einer Kante auf, geht es die letzten Meter bis zum nächsten Knoten weiter
    stats["rounded_m"] = 0.0
    if round_m > 0:
        for ei in sorted(cover):
            if ei in near_only or geo(ei) is None:
                continue
            ids, _, cum = geo(ei)
            lo, hi = remain[ei][:2] if ei in remain else (0.0, cum[-1])
            m = _merge(cover[ei], gap_m)
            if sum(b - a for a, b in m) < min_m and not (m[0][0] <= tol_m and ids[0] in sel_nodes or m[-1][1] >= cum[-1] - tol_m and ids[-1] in sel_nodes):
                continue
            # dazu Lücken zwischen zwei Stücken derselben Kante: Der Weg soll nicht für ein paar verdeckte Meter unterbrochen sein
            for a, b in ((lo, m[0][0]), *((p[1], q[0]) for p, q in zip(m, m[1:])), (m[-1][1], hi)):
                if tol_m < b - a <= round_m and not any(x < b and y > a for x, y in steep.get(ei, [])) \
                        and not any(ids[k] in cut_nodes and a - cut_m <= cum[k] <= b + cut_m for k in range(len(ids))):
                    add(ei, a, b, False)
                    stats["rounded_m"] += b - a
        stats["rounded_m"] = round(stats["rounded_m"])

    # --- Einmündungen: Bleiben an einem Knoten nur eine Straße und ein abzweigender Schotterweg übrig, fehlt die Einmündung
    # (Landstraße knickt in einen Schotterweg). Dann ein kurzes Stück der geradeaus weiterführenden Straße dazunehmen.
    stats["through"] = 0
    if through_m > 0:
        def kind(e):                        # Schotterweg?
            t = e.way.tags
            return e.highway == "track" and t.get("surface") not in ("asphalt", "concrete", "paved")

        shown: dict[int, list] = {}         # Knoten → gezeigte Kanten, die dort enden: (Kante, Richtung weg vom Knoten)
        for ei, ivs in cover.items():
            if net.edges[ei].highway in FOOT_ONLY:      # bilden keine Einmündung mit
                continue
            ids, pts, cum = geo(ei)
            m = [iv for iv in _merge(ivs, gap_m) if iv[1] - iv[0] >= min(min_m, cum[-1] - tol_m)]    # kürzere Reste entfallen unten
            if any(a <= tol_m for a, _ in m):
                shown.setdefault(ids[0], []).append((ei, heading(pts[0], pts[1])))
            if any(b >= cum[-1] - tol_m for _, b in m):
                shown.setdefault(ids[-1], []).append((ei, heading(pts[-1], pts[-2])))

        def bend(h0, h1):                   # 0 = geradeaus
            return abs(math.pi - abs((h1 - h0 + math.pi) % (2 * math.pi) - math.pi))

        def over(ei, at_start, dist=40.0):
            """Richtung über die ersten 40 m, wie sie der Writer für die Arme einer Kreuzung nimmt."""
            pts = geo(ei)[1] if at_start else geo(ei)[1][::-1]
            return heading(pts[0], next((p for p in pts[1:] if math.dist(p, pts[0]) > dist), pts[-1]))

        for node, sh in shown.items():
            if node in sel_nodes or len(sh) not in (2, 3):
                continue
            if len(sh) == 3:
                # drei Straßen, von denen keine der anderen gegenüberliegt: Dafür gibt es keine Kreuzung. Führt eine von ihnen in OSM
                # geradeaus weiter, ist sie die durchgehende
                far = [over(ei, geo(ei)[0][0] == node) for ei, _ in sh]
                if any(bend(p, q) < math.radians(60) for p, q in ((far[0], far[1]), (far[0], far[2]), (far[1], far[2]))):
                    continue
            (e1, h1), (e2, h2) = sh[:2]
            # zwei gleichartige Straßen: nur, wenn sie dort scharf umknicken (über 60°) – dann sind es zwei Straßen, die an der
            # weiterführenden zusammentreffen, und keine Kurve
            if len(sh) == 2 and (e1 == e2 or kind(net.edges[e1]) == kind(net.edges[e2]) and bend(h1, h2) < math.radians(60)):
                continue
            best = None
            for ej, end in net.adjacency.get(node, ()):
                if any(ej == ei for ei, _ in sh) or geo(ej) is None or not usable(net.edges[ej]) or is_tunnel(net.edges[ej].way.tags) or net.edges[ej].highway in FOOT_ONLY:
                    continue
                _, p, cum = geo(ej)
                if cum[-1] < min_m:             # zu kurz für einen Kreuzungsarm
                    continue
                hj = heading(p[0], p[1]) if end == 0 else heading(p[-1], p[-2])
                for ei, h in sh:
                    d = bend(h, hj)
                    if kind(net.edges[ej]) == kind(net.edges[ei]) and d <= math.radians(45) and (len(sh) == 3 or d < bend(h1, h2)) and (best is None or d < best[0]):
                        best = (d, ej, end == 0, cum[-1])
            if best is not None:
                _, ej, fwd, length = best
                part = min(through_m, length)
                add(ej, 0.0 if fwd else length - part, part if fwd else length, False)
                stats["through"] += 1
        if stats["through"] and link_m > 0:         # hinter dem neuen Stück liegt vielleicht nur noch eine kurze Lücke bis zum nächsten Knoten
            close_links()

    # --- Stücke: zusammenfassen, an Fahrbahnknoten zurücknehmen, freistehende Reste weglassen
    pieces: list[list] = []
    for ei, ivs in sorted(cover.items()):
        ids, pts, cum = geo(ei)
        length = cum[-1]
        anc = anchors.get(ei, [])
        # zu steile Nahabschnitte bleiben offen, außer im Umkreis einer Kreuzung
        cuts = _subtract(_merge(steep.get(ei, []), 0.0), anc)
        # Unterbrechungen um cut_nodes (Bahnübergänge) gelten überall
        hard = [(cum[m] - cut_m, cum[m] + cut_m) for m, n in enumerate(ids) if n in cut_nodes]
        merged = _merge(ivs, gap_m)
        if hard:
            stats["cut_points"] += sum(1 for c0, c1 in hard if any(a < c1 and b > c0 for a, b in merged))
            merged = _subtract(merged, hard)
        lo, hi, _ = remain.get(ei, (0.0, length, None))
        for a, b in _subtract(merged, cuts):
            a = lo if a <= lo + tol_m else a
            b = hi if b >= hi - tol_m else b
            if a <= 0.0 and ids[0] in carriage:
                a = min(keep_off_m, length)
                stats["kept_off"] += 1
            if b >= length and ids[-1] in carriage:
                b = max(length - keep_off_m, 0.0)
                stats["kept_off"] += 1
            # kurze Reste weg – nicht aber ganze kurze Kanten: Sie verbinden zwei Knoten (z. B. 6 m
            # Feldweg zwischen dem Ende einer Brücke über die A 70 und der nächsten Einmündung;
            # fehlten sie, endete die Brücke 13 m über dem Weg)
            if b - a < 2 * tol_m and not (a <= 0.0 and b >= length):
                continue
            anchored = any(x < b and y > a for x, y in anc) or (ei in remain and (a in remain[ei][2] or b in remain[ei][2])) \
                or (a <= 0.0 and ids[0] in sel_nodes) or (b >= length and ids[-1] in sel_nodes)
            pieces.append([ei, a, b, anchored])
    # Parkplatzeinfahrten (pipeline._parking_entries) sind absichtlich kurz: bleiben, wenn sie nah an der Strecke liegen oder an
    # einer gezeigten Straße hängen
    entry = [net.edges[ei].way.tags.get("parking_entry") == "yes" for ei, _, _, _ in pieces]
    by_near = [any(x < b and y > a for x, y in close.get(ei, [])) for ei, a, b, _ in pieces]

    def long_enough(use: list) -> list:
        """Welche der Stücke in ``use`` an der Strecke hängen oder zusammen mit ihren Nachbarn lang genug sind."""
        parent = list(range(len(pieces)))

        def find(i: int) -> int:
            while parent[i] != i:
                parent[i] = parent[parent[i]]
                i = parent[i]
            return i

        at_node: dict[int, int] = {}
        for i, (ei, a, b, _) in enumerate(pieces):
            ids, _, cum = geo(ei)
            for node, touches in ((ids[0], a <= 0.0), (ids[-1], b >= cum[-1])):
                if not touches or not use[i]:
                    continue
                if node in at_node:
                    parent[find(i)] = find(at_node[node])
                else:
                    at_node[node] = i
        comp_len: dict[int, float] = {}
        comp_anchor: dict[int, bool] = {}
        comp_near: dict[int, bool] = {}
        for i, (ei, a, b, anc) in enumerate(pieces):
            r = find(i)
            comp_len[r] = comp_len.get(r, 0.0) + (0.0 if entry[i] and not by_near[i] else b - a)
            comp_anchor[r] = comp_anchor.get(r, False) or anc
            comp_near[r] = comp_near.get(r, False) or by_near[i]
        # Stücke, die man nur von weitem sieht, müssen länger sein
        return [use[i] and (comp_anchor[r] or comp_len[r] >= (min_m if comp_near[r] else max(min_m, stretch_m)) or entry[i] and by_near[i])
                for i, r in enumerate(find(i) for i in range(len(pieces)))]

    keep = long_enough([True] * len(pieces))

    # kurze Stummel ohne Kreuzung, die an einem Ende frei enden (offenes Ende oder Sackgasse),
    # z. B. 11 m Feldweg an einer Einmündung zweier Sichtstücke: ihr Straßengelände stand als Keil
    def ends(i):
        ei, a, b, _ = pieces[i]
        ids, _, cum = geo(ei)
        return (ids[0] if a <= 0.0 else None), (ids[-1] if b >= cum[-1] else None)

    foot = [net.edges[ei].highway in FOOT_ONLY for ei, _, _, _ in pieces]
    for _ in range(3):
        use: dict[int, int] = {}
        use_road: dict[int, int] = {}           # ohne Fuß- und Radwege: Eine Straße, die nur zu einem führt, ist auch ein Stummel
        use_foot: dict[int, int] = {}
        for i in range(len(pieces)):
            if keep[i]:
                for n in ends(i):
                    if n is not None:
                        use[real(n)] = use.get(real(n), 0) + 1      # Fußwege haben an Feldwegen eigene Knoten
                        which = use_foot if foot[i] else use_road
                        which[real(n)] = which.get(real(n), 0) + 1
        for n, k in use_foot.items():           # … außer er hört dort auf: Dann führt sie ihn bis zur nächsten Straße weiter
            if k == 1:
                use_road[n] = use_road.get(n, 0) + 1
        changed = False
        for i, (ei, a, b, _) in enumerate(pieces):
            if not keep[i] or entry[i] or b - a >= min_m or any(x < b and y > a for x, y in anchors.get(ei, [])):
                continue
            if ei in remain and (a in remain[ei][2] or b in remain[ei][2]):
                continue            # setzt das angeschnittene Ende einer weitergeführten Straße fort: Ohne es fehlte mitten in der Straße ein Stück
            free = [n is None or ((use.get(real(n), 0) if foot[i] else use_road.get(n, 0)) <= 1 and n not in sel_nodes) for n in ends(i)]
            if not foot[i] and b - a < FOOT_LEAD_MIN and not any(free):     # zu kurz, um einen Fußweg weiterzuführen
                free = [n is None or n not in sel_nodes and use_road.get(real(n), 0) - (use_foot.get(real(n)) == 1) <= 1 for n in ends(i)]
            if any(free) and not all(free):
                own = [(max(a, x), min(b, y)) for x, y in must.get(ei, ()) if x < b and y > a]
                if own:
                    pieces[i][1:3] = min(x for x, _ in own), max(y for _, y in own)
                    continue
                keep[i] = False
                stats["stubs"] = stats.get("stubs", 0) + 1
                changed = True
        if not changed:
            break
    keep = long_enough(keep)            # was ohne die Stummel noch zusammenhängt

    next_id = id_start
    for i, (ei, a, b, _) in enumerate(pieces):
        if not keep[i]:
            stats["dropped"] += 1
            continue
        stats["shown"].append((ei, a, b))
        e = net.edges[ei]
        ids, pts, cum = geo(ei)
        length = cum[-1]
        if a <= 0.0 and b >= length:
            e.role = role
            stats["edges"] += 1
            continue
        nodes: list[int] = []
        start_k = 0
        for pos, first in ((a, True), (b, False)):
            snap = next((m for m, c in enumerate(cum) if abs(c - pos) <= tol_m), None)
            if ei in remain and pos in remain[ei][2]:       # schließt an das angeschnittene Straßenende an
                point = remain[ei][2][pos]
                k = max(m for m in range(len(cum) - 1) if cum[m] <= pos)
                stats["continued"].add(ei)
            elif snap is not None:
                point = ids[snap]
                k = snap if first else snap - 1      # letzter Index vor bzw. erster nach dem Punkt
            else:
                k = max(m for m in range(len(cum) - 1) if cum[m] <= pos)
                t = (pos - cum[k]) / (cum[k + 1] - cum[k])
                (la, pa), (lb, pb) = loc[ids[k]], loc[ids[k + 1]]
                point = next_id
                next_id -= 1
                stats["locations"][point] = (la + t * (lb - la), pa + t * (pb - pa))
            if first:
                nodes.append(point)
                start_k = k
            else:
                nodes.extend(ids[start_k + 1:k + 1])
                nodes.append(point)
        # doppelte Knoten (Punkt auf einem OSM-Knoten) entfernen
        clean = [n for m, n in enumerate(nodes) if m == 0 or n != nodes[m - 1]]
        if len(clean) < 2:
            continue
        way = Way(id=e.way.id, nodes=array("q", clean), tags=dict(e.way.tags))
        stats["partial"].append(Edge(idx=-1, way=way, i0=0, i1=len(clean) - 1, oneway=e.oneway,
                                     role=role))
    stats["crossings"] = len(crossings)
    stats["ways"] = len(crossed_ways)
    stats["near_ways"] = len(near_ways - crossed_ways)
    stats["steep_m"] = round(stats["steep_m"])
    log.info("%s: %d höhenfreie Kreuzungen mit %d Wegen, %d weitere Wege daneben; "
             "%d ganze Kanten, %d angeschnitten, %d freistehende Reste weggelassen, %d m zu steil, %d m nur von weitem zu sehen",
             label, stats["crossings"], stats["ways"], stats["near_ways"], stats["edges"],
             len(stats["partial"]), stats["dropped"], stats["steep_m"], stats["seen_m"])
    return stats


#: Neigung (Höhe je m), bis zu der eine längere Lücke neben einer hohen oder tiefen Straße geschlossen bleibt
STEEP_BANK = 1.0
#: kaum steiler als erlaubt: bis hierher auch eine doppelt so lange
SLIGHT_BANK = 0.8


def trim_steep_visible(pieces: list, near_m: float, scale_h: float, slope: float = 0.67,
                       tol_h: float = 1.0, half_near: float = 3.0, min_m: float = 30.0,
                       cross_keep_m: float = 30.0, bridge_keep_m: float = 60.0,
                       gap_keep_m: float = 40.0, bend_gap: float = BEND_GAP) -> dict:
    """Nach den Höhen: Sichtstücke (Rolle 'visible') dort weglassen, wo sie neben einer Straße
    der Stufe so viel höher oder tiefer liegen, dass zwischen den Modellrändern keine Böschung mit
    ``slope`` (+ ``tol_h``) Platz hat – z. B. ein Feldweg am Fuß eines hohen Autobahndamms oder
    oben an der Kante eines Einschnitts. Dort endete das Straßengelände an einer Wand. Ausgenommen
    ist der Bereich ``cross_keep_m`` (Spielmeter, längs des Wegs; bei schräger Kreuzung geteilt durch
    sin α, höchstens bis 0,3 herab – der Weg bleibt dann länger neben dem Bauwerk) um eine
    höhenfreie Kreuzung mit einer Straße der Stufe: Unterführung und Brückenrampen gehören dazu –
    ebenso jede Brücke samt ``bridge_keep_m`` davor und dahinter (sonst hing z. B. eine Feldwegbrücke
    über dem Einschnitt der A 70 an einem Ende in der Luft, weil ihre Zufahrt an der Einschnittkante
    fehlte). Lücken bis ``gap_keep_m`` mitten in einem Stück oder vor einer Kreuzung bleiben geschlossen: Eine Straße mit
    16 m Loch (St 2183 unter der A 70) sieht schlimmer aus als eine kurze steile Böschung; bis zur doppelten Länge, wo
    STEEP_BANK als Neigung reicht, bis zur vierfachen mit SLIGHT_BANK, dort auch am freien Ende. Neben und unter einer Brücke der Stufe zählt der Höhenunterschied nicht. Fast parallel
    neben einer Straße höherer Klasse und höchstens BEND_DY m höher oder tiefer zählt mindestens ``bend_gap``
    (Spielmeter) als Abstand: Dort führt der Writer den Weg in größerem Bogen (ParallelClearance). Die Stücke
    werden an den verdichteten Punkten geteilt; Reste unter ``min_m`` ohne Anschluss an ein anderes Stück entfallen.
    Ändert ``pieces`` an Ort und Stelle.

    Rückgabe: {"pieces_split", "removed_m"}.
    """
    import numpy as np

    from .geometry import NO_NODE, Dense, Piece
    from .network import is_bridge

    def is_visible(part) -> bool:
        return part.edge.role == "visible"

    # Knoten, an denen mehrere Stücke hängen (ein freies Wegende ist kein Anschluss)
    uses: dict = {}
    for p in pieces:
        for n in {int(v) for v in p.dense.node_ids if v != NO_NODE}:
            uses[n] = uses.get(n, 0) + 1

    la, lb, lza, lzb, lh, lr, lbr = [], [], [], [], [], [], []
    for p in pieces:
        d = p.dense
        for j, part_idx in enumerate(d.seg_part):
            part = p.chain.parts[part_idx]
            if is_visible(part):
                continue
            la.append(d.xy_game[j]); lb.append(d.xy_game[j + 1])
            lza.append(d.z[j]); lzb.append(d.z[j + 1])
            lh.append(8.0 if part.edge.highway in ("motorway", "trunk") else 4.0)
            lr.append(road_rank(part.edge.highway))
            lbr.append(is_bridge(part.edge.way.tags))
    stats = {"pieces_split": 0, "removed_m": 0.0}
    if not la:
        return stats
    LA, LB = np.array(la), np.array(lb)
    LZA, LZB, LH, LR = np.array(lza), np.array(lzb), np.array(lh), np.array(lr)
    LBR = np.array(lbr, bool)
    LAB = LB - LA
    LL2 = np.maximum((LAB ** 2).sum(axis=1), 1e-9)
    lmin = np.minimum(LA, LB)
    lmax = np.maximum(LA, LB)
    reach = near_m / scale_h + 10.0

    out: list = []
    for p in pieces:
        d = p.dense
        m = len(d.xy_game)
        check = np.array([is_visible(p.chain.parts[k]) for k in d.seg_part], bool)
        if not check.any():
            out.append(p)
            continue
        # Brücken samt Zufahrten bleiben
        is_br = np.array([is_bridge(p.chain.parts[k].edge.way.tags) for k in d.seg_part], bool)
        if is_br.any():
            mid = (d.s_game[:-1] + d.s_game[1:]) / 2
            k = 0
            while k < m - 1:
                if not is_br[k]:
                    k += 1
                    continue
                k2 = k
                while k2 + 1 < m - 1 and is_br[k2 + 1]:
                    k2 += 1
                s0, s1 = d.s_game[k], d.s_game[k2 + 1]
                check &= ~((mid > s0 - bridge_keep_m) & (mid < s1 + bridge_keep_m))
                k = k2 + 1
            if not check.any():
                out.append(p)
                continue
        lo = d.xy_game.min(axis=0) - reach
        hi = d.xy_game.max(axis=0) + reach
        sel = np.flatnonzero((lmax[:, 0] >= lo[0]) & (lmin[:, 0] <= hi[0]) &
                             (lmax[:, 1] >= lo[1]) & (lmin[:, 1] <= hi[1]))
        bad = np.zeros(m - 1, bool)
        need = np.zeros(m - 1)      # nötige Neigung der Böschung
        if len(sel):
            A, AB, L2 = LA[sel], LAB[sel], LL2[sel]
            ZA, ZB, H, RK = LZA[sel], LZB[sel], LH[sel], LR[sel]
            # Kreuzungen mit Straßen der Stufe (Draufsicht): drumherum nichts weglassen
            for j in range(m - 1):
                p0, p1 = d.xy_game[j], d.xy_game[j + 1]
                r = p1 - p0
                den = r[0] * AB[:, 1] - r[1] * AB[:, 0]
                with np.errstate(divide="ignore", invalid="ignore"):
                    t = ((A[:, 0] - p0[0]) * AB[:, 1] - (A[:, 1] - p0[1]) * AB[:, 0]) / den
                    u = ((A[:, 0] - p0[0]) * r[1] - (A[:, 1] - p0[1]) * r[0]) / den
                hit = (t > 0) & (t < 1) & (u > 0) & (u < 1)
                for h in np.flatnonzero(hit):
                    sc = d.s_game[j] + float(t[h]) * (d.s_game[j + 1] - d.s_game[j])
                    sin = abs(float(den[h])) / max(float(np.hypot(*r) * np.sqrt(L2[h])), 1e-9)
                    keep = cross_keep_m / max(sin, 0.3)
                    mid = (d.s_game[:-1] + d.s_game[1:]) / 2
                    check &= ~(np.abs(mid - sc) < keep)
            # neben und unter einer Brücke gibt es keine Böschung (Wege im Tal unter einer Talbrücke)
            solid = ~LBR[sel]
            A, AB, L2, ZA, ZB, H, RK = A[solid], AB[solid], L2[solid], ZA[solid], ZB[solid], H[solid], RK[solid]
            for j in np.flatnonzero(check) if len(A) else ():
                p0, p1 = d.xy_game[j], d.xy_game[j + 1]
                n = max(2, int(np.ceil(np.hypot(*(p1 - p0)) / 5.0)) + 1)
                t = np.linspace(0.0, 1.0, n)
                Q = p0 + t[:, None] * (p1 - p0)
                zq = d.z[j] + t * (d.z[j + 1] - d.z[j])
                u = np.clip(((Q[:, None, :] - A[None]) * AB[None]).sum(axis=2) / L2[None], 0.0, 1.0)
                D = np.sqrt(((Q[:, None, :] - A[None] - u[..., None] * AB[None]) ** 2).sum(axis=2))
                k = D.argmin(axis=1)
                rows = np.arange(n)
                dist = D[rows, k]
                zl = ZA[k] + u[rows, k] * (ZB[k] - ZA[k])
                gap = np.maximum(dist - H[k] - half_near, 0.0)
                near = dist <= near_m / scale_h + H[k]
                rl = max(float(np.hypot(*(p1 - p0))), 1e-9)
                cos = ((p1 - p0)[None, :] * AB[k]).sum(axis=1) / (rl * np.sqrt(L2[k]))
                rank = road_rank(p.chain.parts[d.seg_part[j]].edge.highway)
                room = bend_room(gap, zq - zl, rank, RK[k], cos, bend_gap)
                bad[j] = bool(np.any(near & (np.abs(zq - zl) > tol_h + slope * room)))
                need[j] = float(np.max(np.where(near, (np.abs(zq - zl) - tol_h) / np.maximum(room, 0.1), 0.0)))
        # kurze Lücken mitten im Stück wieder schließen, ebenso am Ende vor einem Knoten, an dem andere Stücke hängen: Dort fehlte
        # sonst die Einmündung, und die Straße hörte ein paar Meter davor auf
        seg_len = np.diff(d.s_game)
        joined0 = not p.start_cut and uses.get(int(d.node_ids[0]), 0) > 1
        joined1 = not p.end_cut and uses.get(int(d.node_ids[-1]), 0) > 1
        j = 0
        while j < m - 1:
            if not bad[j]:
                j += 1
                continue
            k = j
            while k + 1 < m - 1 and bad[k + 1]:
                k += 1
            if ((j > 0 or joined0) and (k + 1 < m - 1 or joined1) or need[j:k + 1].max() <= SLIGHT_BANK) and \
                    float(seg_len[j:k + 1].sum()) <= gap_keep_m * (4 if need[j:k + 1].max() <= SLIGHT_BANK else 2 if need[j:k + 1].max() <= STEEP_BANK else 1):
                bad[j:k + 1] = False
            j = k + 1
        if not bad.any():
            out.append(p)
            continue
        stats["pieces_split"] += 1
        stats["removed_m"] += float(seg_len[bad].sum())
        keep_runs = []
        j = 0
        while j < m - 1:
            if bad[j]:
                j += 1
                continue
            k = j
            while k + 1 < m - 1 and not bad[k + 1]:
                k += 1
            keep_runs.append((j, k + 1))      # Punktindizes
            j = k + 1
        for n_sub, (i0, i1) in enumerate(keep_runs):
            length = float(d.s_game[i1] - d.s_game[i0])
            at_end = i0 == 0 and joined0 or i1 == m - 1 and joined1
            if length < min_m / scale_h and not at_end:
                stats["removed_m"] += length
                continue
            nd = Dense(xy=d.xy[i0:i1 + 1].copy(), s=d.s[i0:i1 + 1] - d.s[i0],
                       seg_part=d.seg_part[i0:i1].copy(), node_ids=d.node_ids[i0:i1 + 1].copy(),
                       z=d.z[i0:i1 + 1].copy())
            nd.set_scale(scale_h)
            q = Piece(chain=p.chain, index=1000 * (p.index + 1) + n_sub, lonlat=p.lonlat,
                      node_ids=p.node_ids, seg_part=p.seg_part,
                      start_cut=p.start_cut if i0 == 0 else True,
                      end_cut=p.end_cut if i1 == m - 1 else True)
            q.xy = p.xy
            q.dense = nd
            out.append(q)
    pieces[:] = out
    stats["removed_m"] = round(stats["removed_m"] * scale_h)
    log.info("Sichtstücke neben zu hohen/tiefen Straßen der Stufe: %d Stücke geteilt, %d m weggelassen",
             stats["pieces_split"], stats["removed_m"])
    return stats



def separate_sides(tags) -> set:
    """Seiten einer Straße (in Richtung der OSM-Linie) mit Gehweg als eigenem Weg (sidewalk*=separate)."""
    sides = set()
    if tags.get("sidewalk") == "separate" or tags.get("sidewalk:both") == "separate":
        sides |= {"left", "right"}
    for side in ("left", "right"):
        if tags.get(f"sidewalk:{side}") == "separate":
            sides.add(side)
    return sides


def sidewalk_ways(input_path: str, road_ways: list, near_m: float = 12.0, share: float = 0.6) -> tuple:
    """Gehwege, die als eigener Weg gemappt sind und im Spiel ein eigenes Gehweg-Objekt bekommen: Wege mit
    footway/cycleway/path=sidewalk sowie Fuß-/Rad-/sonstige Wege, die neben einer Straße mit sidewalk*=separate auf
    dieser Seite verlaufen (Stichproben alle 5 m bis ``near_m`` m, mindestens ``share`` auf dieser Seite).
    Rückgabe: (Liste (Weg, [(lon, lat)…]), Statistik)."""
    from .osmread import read_node_locations, read_ways
    cands = read_ways(input_path, frozenset({"footway", "cycleway", "path"}))
    tagged = [w for w in cands if is_sidewalk_way(w.tags)]
    roads = [w for w in road_ways if separate_sides(w.tags)]
    others = [w for w in cands if not is_sidewalk_way(w.tags)]
    stats = {"tagged": len(tagged), "beside_separate": 0, "roads_separate": len(roads)}
    need = {n for w in tagged + roads + others for n in w.nodes if n > 0}
    loc = read_node_locations(input_path, need) if need else {}
    xy = local_xy(loc)
    picked = list(tagged)
    if roads and others:
        cell = near_m
        grid: dict = {}
        segs = []
        for w in roads:
            pts = [xy.get(n) for n in w.nodes]
            for k in range(len(pts) - 1):
                a, b = pts[k], pts[k + 1]
                if a is None or b is None:
                    continue
                segs.append((w, a, b))
                for gx in range(int(min(a[0], b[0]) // cell) - 1, int(max(a[0], b[0]) // cell) + 2):
                    for gy in range(int(min(a[1], b[1]) // cell) - 1, int(max(a[1], b[1]) // cell) + 2):
                        grid.setdefault((gx, gy), []).append(len(segs) - 1)
        for w in others:
            pts = [p for p in (xy.get(n) for n in w.nodes) if p is not None]
            samples = []
            for k in range(len(pts) - 1):
                (x0, y0), (x1, y1) = pts[k], pts[k + 1]
                m = max(1, int(math.hypot(x1 - x0, y1 - y0) // 5))
                samples += [(x0 + (x1 - x0) * (j + 0.5) / m, y0 + (y1 - y0) * (j + 0.5) / m) for j in range(m)]
            hits = 0
            for (px, py) in samples:
                best = None
                for i in grid.get((int(px // cell), int(py // cell)), ()):
                    r, (ax, ay), (bx, by) = segs[i]
                    dx, dy = bx - ax, by - ay
                    L2 = dx * dx + dy * dy
                    if L2 < 1e-6:
                        continue
                    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / L2))
                    d = math.hypot(px - ax - dx * t, py - ay - dy * t)
                    if d <= near_m and (best is None or d < best[0]):
                        side = "left" if dx * (py - ay) - dy * (px - ax) > 0 else "right"
                        best = (d, side in separate_sides(r.tags))
                if best and best[1]:
                    hits += 1
            if samples and hits >= 3 and hits >= share * len(samples):
                picked.append(w)
                stats["beside_separate"] += 1
    out = [(w, [loc[n] for n in w.nodes if n in loc]) for w in picked]
    return [(w, ll) for w, ll in out if len(ll) >= 2], stats
