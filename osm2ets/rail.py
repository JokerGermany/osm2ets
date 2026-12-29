# SPDX-License-Identifier: GPL-3.0-or-later
"""Eisenbahn: Gleise nahe der Strecke.

Wie die Sichtstücke (``extras.visible_roads``) kommen nur Abschnitte in die Karte, die man von
den Straßen der Stufe aus sieht: höchstens ``near_m`` daneben oder im Umkreis ``crossing_m`` einer
höhenfreien Kreuzung (z. B. unter einer Autobahnbrücke hindurch). Maßgeblich sind nur Kern und
Rampen der Stufe, nicht Zufahrten oder Sichtstücke. Lücken bis ``gap_m`` werden geschlossen,
freistehende Stücke unter ``min_m`` entfallen.

Gleise sind ein eigenes Netz ohne Verbindung zu den Straßen. Wo ein Gleis eine Straße der Karte
ebenerdig kreuzt (Bahnübergang, gemeinsamer OSM-Knoten), wird es beiderseits
``level_crossing_gap_m`` unterbrochen. In die Lücke setzt der Writer ein Bahnübergangs-Prefab, wenn eins passt; sonst bleibt sie. Nicht an
Sichtstücken: Auf ihnen fährt niemand, das Gleis läuft durch (von der Strecke aus fiele die Lücke auf), bis der Writer es dort teilt.

Überholgleise (``service=siding``) kommen dazu, wo sie dicht neben einem gezeigten Gleis liegen (``sidings``): als eigenes Netz ohne
Weichen-Prefabs, auf der Höhe des Gleises daneben. An der Weiche laufen beide ineinander.

Bahnsteige (``platforms``): Endet ein gezeigtes Gleis höchstens ``gap_m`` vor einem oder mitten daneben, läuft es an ihm entlang und noch ein
Stück weiter, höchstens bis vor den nächsten Bahnübergang (``platforms.platform_tracks``) – sonst stünde er neben einem Gleis, das vor ihm
aufhört.

Stillgelegte Gleise (``railway=disused``) sind auch untereinander ein eigenes Netz ohne Züge: Schon kurze Reste zählen, neben jeder befahrbaren Straße, und sie laufen über
Straßen hinweg; der Writer baut dort einen Bahnübergang oder unterbricht sie (OldRails.cs).

Intern laufen Gleise als Pseudo-Straßenklasse ``railway`` (osmread.RAIL_CLASS), mit der Gleiszahl
als ``lanes``. Alle Abstände in Echtmetern.
"""
from __future__ import annotations

import logging
import math

from .extras import local_xy, visible_roads
from .network import ROLE_CORE, ROLE_LINK, ROLE_RAIL, ROLE_VISIBLE, Network
from .osmread import RAIL_CLASS, Way, read_node_locations, read_railways
from .platforms import TAIL_M, outline, platform_tracks, read_platforms

log = logging.getLogger(__name__)

RAIL_ID_START = -2_100_000_000   # berechnete Endknoten (Sichtstücke: ab -2_000_000_000)
CROSS_ID_START = -2_200_000_000  # eigene Gleisknoten an Übergängen mit Sichtstücken
SIDING_ID_START = -2_300_000_000  # Knoten der Überholgleise
OLD_ID_START = -2_400_000_000   # stillgelegte Gleise: berechnete Endknoten …
OLD_CROSS_ID_START = -2_500_000_000   # … und eigene Knoten, wo sie sich einen mit Straßen oder anderen Gleisen teilen
OLD_MIN_M = 40.0        # kürzere freistehende Stücke (Spielmeter) entfallen
SIDING_BESIDE_M = 8.0   # so nah (Spielmeter) neben einem gezeigten Gleis
SIDING_MIN_M = 60.0     # kürzere Stücke (Spielmeter) entfallen
SIDING_STEP_M = 5.0


def rail_sections(input_path: str, profile, selected: list, ways=None, sidings=None) -> tuple[list, dict]:
    """Gleiskanten nahe den Straßen der Stufe (Rolle ``rail``) und Kennzahlen.

    ``selected``: Kanten der Karte (alle Rollen); Kern und Rampen sind die Bezugsstraßen, alle
    zusammen bestimmen die Bahnübergänge. ``ways``, ``sidings``: Gleise, Überholgleise (Vorgabe: aus ``input_path`` lesen).
    Rückgabe: (Kanten, {"ways", "crossings", "near_ways", "edges", "partial", "dropped",
    "level_crossings", "open_crossings", "stations", "platforms", "locations"}); platforms: alle Bahnsteige der Datei.
    """
    cfg = profile.railway or {}
    stats = {"ways": 0, "crossings": 0, "near_ways": 0, "edges": 0, "partial": 0, "dropped": 0,
             "level_crossings": 0, "open_crossings": 0, "stations": 0, "platforms": [], "locations": {}}
    if not cfg.get("enabled"):
        return [], stats
    if ways is None:
        ways = read_railways(input_path, cfg["kinds"], cfg["exclude_service"])
    old = [w for w in ways if w.tags.get("service") == "disused"]
    ways = [w for w in ways if w.tags.get("service") != "disused"]
    stats["ways"], stats["disused"] = len(ways), 0
    anchors = [e for e in selected if e.role in (ROLE_CORE, ROLE_LINK)]
    if not anchors or not ways and not old:
        return [], stats
    if old:
        # die befahrenen zuerst; für die alten zählen alle befahrbaren Straßen der Karte
        edges, rest = _sections(input_path, profile, selected, ways, sidings, anchors, stats) if ways else ([], stats)
        more, at = old_edges(input_path, profile, old, [e for e in selected if e.role not in (ROLE_VISIBLE, "blocked")], {n for e in selected for n in e.node_ids()} | {n for w in ways for n in w.nodes})
        rest["disused"] = len(more)
        rest["locations"] = {**rest["locations"], **at}
        return edges + more, rest
    return _sections(input_path, profile, selected, ways, sidings, anchors, stats)


def old_edges(input_path: str, profile, ways: list, anchors: list, taken: set) -> tuple[list, dict]:
    """Stillgelegte Gleise nahe den befahrbaren Straßen ``anchors``: (Kanten, {berechneter Knoten: Lage}). Knoten in ``taken`` (Straßen, andere Gleise)
    bekommen eigene an derselben Stelle."""
    from array import array
    cfg, scale = profile.railway, profile.scale_h
    nodes = {n for w in ways for n in w.nodes}
    loc = read_node_locations(input_path, {n for e in anchors for n in e.node_ids() if n > 0} | nodes)
    twin = {n: OLD_CROSS_ID_START - k for k, n in enumerate(sorted(nodes & taken)) if n in loc}
    ways = [Way(id=w.id, nodes=array("q", [twin.get(n, n) for n in w.nodes]), tags=w.tags) for w in ways]
    loc.update({t: loc[n] for n, t in twin.items()})
    net = Network(ways, profile)
    st = visible_roads(net, local_xy(loc), loc, frozenset({RAIL_CLASS}), cross_m=float(cfg["crossing_m"]) * scale, near_m=float(cfg["near_m"]) * scale,
                       extra_edges=anchors, gap_m=float(cfg["gap_m"]) * scale, min_m=min(OLD_MIN_M, float(cfg["min_m"])) * scale, keep_off_m=0.0,
                       id_start=OLD_ID_START, role=ROLE_RAIL, label="Stillgelegte Gleise")
    return [e for e in net.edges if e.role == ROLE_RAIL] + st["partial"], {**st["locations"], **{t: loc[t] for t in twin.values()}}


def _sections(input_path: str, profile, selected: list, ways: list, sidings, anchors: list, stats: dict) -> tuple[list, dict]:
    """Die befahrenen Gleise samt Überholgleisen (siehe rail_sections)."""
    from array import array

    cfg = profile.railway
    rail_nodes = {n for w in ways for n in w.nodes}
    drive_nodes = {n for e in selected if e.role != ROLE_VISIBLE for n in e.node_ids()}
    seen_nodes = {n for e in selected if e.role == ROLE_VISIBLE for n in e.node_ids()} - drive_nodes
    cut_nodes = rail_nodes & drive_nodes
    need = {n for e in anchors for n in e.node_ids() if n > 0} | rail_nodes
    loc = read_node_locations(input_path, need)
    # Übergang mit einem Sichtstück: eigener Knoten an derselben Stelle, sonst wäre es eine Kreuzung von Gleis und Straße
    twin = {n: CROSS_ID_START - k for k, n in enumerate(sorted(rail_nodes & seen_nodes)) if n in loc}
    if twin:
        ways = [Way(id=w.id, nodes=array("q", [twin.get(n, n) for n in w.nodes]), tags=w.tags) for w in ways]
        loc.update({t: loc[n] for n, t in twin.items()})
    scale = profile.scale_h      # Spielmeter → Echtmeter
    xy = local_xy(loc)

    def select(include=()):
        net = Network(ways, profile)
        return net, visible_roads(net, xy, loc, frozenset({RAIL_CLASS}),
                                  cross_m=float(cfg["crossing_m"]) * scale, near_m=float(cfg["near_m"]) * scale,
                                  extra_edges=anchors, gap_m=float(cfg["gap_m"]) * scale,
                                  min_m=float(cfg["min_m"]) * scale, keep_off_m=0.0, id_start=RAIL_ID_START,
                                  role=ROLE_RAIL, cut_nodes=cut_nodes,
                                  cut_m=float(cfg["level_crossing_gap_m"]) * scale, label="Gleisabschnitte", include=include)

    net, st = select()
    if cfg.get("platforms", True) and st["shown"] and (plats := read_platforms(input_path)):
        stats["platforms"] = plats
        pts = local_xy({(i, k): q for i, p in enumerate(plats) for k, q in enumerate(p.line)}, like=loc)
        areas = [a for i, p in enumerate(plats) if (a := outline(p, [pts[i, k] for k in range(len(p.line))])) is not None]
        along, stats["stations"] = platform_tracks(net, xy, st["shown"], areas, float(cfg["gap_m"]) * scale, TAIL_M * scale,
                                                   cut_nodes | set(twin.values()), float(cfg["level_crossing_gap_m"]) * scale)
        if along:
            net, st = select(along)
    edges = [e for e in net.edges if e.role == ROLE_RAIL] + st["partial"]
    stats.update(crossings=st["crossings"], near_ways=st["near_ways"], edges=st["edges"],
                 partial=len(st["partial"]), dropped=st["dropped"], level_crossings=st["cut_points"],
                 locations={**st["locations"], **{t: loc[t] for t in twin.values()}},
                 open_crossings=len(set(twin.values()) & {n for e in edges for n in e.node_ids()}))
    stats["sidings"] = 0
    if cfg.get("sidings", True) and edges:
        own = [w for w in read_railways(input_path, cfg["kinds"]) if w.tags.get("service") == "siding"] if sidings is None else sidings
        loc.update(read_node_locations(input_path, {n for w in own for n in w.nodes} - set(loc)))
        more, at = siding_edges(own, edges, {**loc, **stats["locations"]}, profile, scale, drive_nodes, float(cfg["level_crossing_gap_m"]) * scale)
        stats["sidings"] = len(more)
        stats["locations"].update(at)
        edges += more
    log.info("Gleise: %d Wege gelesen, %d höhenfreie Kreuzungen, %d ganze Kanten, %d angeschnitten, "
             "%d Bahnübergänge unterbrochen, %d mit Sichtstücken durchgehend, an %d Bahnsteigen entlanggeführt", len(ways), stats["crossings"],
             stats["edges"], stats["partial"], stats["level_crossings"], stats["open_crossings"], stats["stations"])
    return edges, stats


def _foot(p, line):
    """(Abstand, Segment, Anteil) des Punkts zur Linie; None, wenn er vor ihrem Anfang oder hinter ihrem Ende liegt."""
    best = None
    for i, (a, b) in enumerate(zip(line, line[1:])):
        dx, dy = b[0] - a[0], b[1] - a[1]
        q = dx * dx + dy * dy
        t = ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / q if q > 0 else 0.0
        if i == 0 and t < -1e-6 or i == len(line) - 2 and t > 1 + 1e-6:
            continue
        t = min(1.0, max(0.0, t))
        d = math.hypot(p[0] - a[0] - t * dx, p[1] - a[1] - t * dy)
        if best is None or d < best[0]:
            best = d, i, t
    return best


def siding_edges(ways: list, edges: list, loc: dict, profile, scale: float, drive_nodes=frozenset(), gap: float = 0.0) -> tuple[list, dict]:
    """Stücke der Überholgleise ``ways``, die höchstens SIDING_BESIDE_M neben einem Gleis der Karte (``edges``) liegen. Alle Knoten sind
    eigene (an derselben Stelle): Sonst wäre die Weiche ein Ende beider Gleise, und eines würde davor gekürzt.
    An befahrbaren Straßen (``drive_nodes``) bleibt beiderseits ``gap`` frei wie am Gleis daneben.
    Rückgabe: (Kanten, {Knoten: Lage})."""
    from array import array

    import numpy as np
    ways = [w for w in ways if all(n in loc for n in w.nodes)]
    if not ways:
        return [], {}
    lat0 = loc[ways[0].nodes[0]][1]
    kx, ky = 111320.0 * math.cos(math.radians(lat0)), 111320.0

    def to_xy(ll):
        return ll[0] * kx, ll[1] * ky
    lines = [[to_xy(loc[n]) for n in e.node_ids()] for e in edges]
    ids: dict = {}
    at: dict = {}

    def node(key, ll):
        if key not in ids:
            ids[key] = SIDING_ID_START - len(ids)
            at[ids[key]] = ll
        return ids[key]
    pieces = []
    for w in ways:
        # Punkte alle paar Meter; die OSM-Knoten bleiben, die Schnittstellen dazwischen sind Zwischenpunkte
        pts = []
        for i, (a, b) in enumerate(zip(w.nodes, w.nodes[1:])):
            la, lb = np.array(loc[a], float), np.array(loc[b], float)
            n = max(1, math.ceil(math.dist(to_xy(loc[a]), to_xy(loc[b])) / (SIDING_STEP_M * scale)))
            pts += [((a,) if k == 0 else (w.id, i, k), tuple(la + (lb - la) * k / n)) for k in range(n)]
        pts.append(((w.nodes[-1],), tuple(loc[w.nodes[-1]])))
        roads = [to_xy(loc[n]) for n in w.nodes if n in drive_nodes]
        run: list = []
        for key, ll in pts + [(None, None)]:
            if key is not None and all(math.dist(to_xy(ll), c) >= gap for c in roads) and any((f := _foot(to_xy(ll), line)) and f[0] <= SIDING_BESIDE_M * scale for line in lines):
                run.append((key, ll))
                continue
            keep = [q for j, q in enumerate(run) if len(q[0]) == 1 or j in (0, len(run) - 1)]
            if len(keep) > 1:
                pieces.append(Way(id=w.id, nodes=array("q", [node(*q) for q in keep]), tags=w.tags))
            run = []
    # aneinandergrenzende Wege zählen zusammen
    net = Network(pieces, profile).edges if pieces else []
    group = {n: n for e in net for n in (e.u, e.v)}

    def root(n):
        while group[n] != n:
            n = group[n]
        return n
    for e in net:
        group[root(e.u)] = root(e.v)
    length: dict = {}
    for e in net:
        p = [to_xy(at[n]) for n in e.node_ids()]
        length[root(e.u)] = length.get(root(e.u), 0.0) + sum(math.dist(a, b) for a, b in zip(p, p[1:]))
    out = [e for e in net if length[root(e.u)] >= SIDING_MIN_M * scale]
    for e in out:
        e.role = ROLE_RAIL
    used = {n for e in out for n in e.node_ids()}
    return out, {n: ll for n, ll in at.items() if n in used}


def level_sidings(roads: list) -> int:
    """Überholgleise auf die Höhe des Gleises daneben legen: Einzeln geglättet lägen beide an der Weiche verschieden hoch."""
    rails = [r for r in roads if r["role"] == ROLE_RAIL]
    side = [r for r in rails if all(run.get("service") == "siding" for run in r["runs"])]
    mains = [(r["points"], [(p[0], p[2]) for p in r["points"]]) for r in rails if r not in side]
    for r in side:
        for p in r["points"]:
            hits = [(f, pts) for pts, line in mains if (f := _foot((p[0], p[2]), line))]
            if hits:
                (d, i, t), pts = min(hits, key=lambda h: h[0][0])
                if d <= 2 * SIDING_BESIDE_M:
                    p[1] = round(pts[i][1] + (pts[i + 1][1] - pts[i][1]) * t, 3)
    return len(side)
