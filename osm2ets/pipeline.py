# SPDX-License-Identifier: GPL-3.0-or-later
"""Gesamtablauf: OSM-Datei -> Zwischenmodell (Python-Dict, siehe export.py)."""
from __future__ import annotations

import logging
import os
import math
from collections import Counter
from dataclasses import replace
from datetime import datetime, timezone
from pathlib import Path
from typing import Optional

import numpy as np

from . import __version__
from .config import Profile, validate_geometry
from .elevation import UNDERPASS_MAX_TUNNEL_M, align_partner_points, apply_elevation, dem_label, open_dem
from .fuel import fuel_lanes, fuel_roofs
from .geometry import NO_NODE, Projector, build_runs, chain_pieces, clip_piece, densify, finalize_piece
from .network import FOOT_ONLY as FOOT_WAYS, Network, build_chains
from .osmread import STATION_KINDS, Way, read_areas, read_car_parks, read_node_locations, read_rest_areas, read_stations, read_ways
from .qa import crossing_clearances

log = logging.getLogger(__name__)

FORMAT_NAME = "osm2ets/intermediate"
FORMAT_VERSION = 1
SECTOR_SIZE = 4000.0  # TruckLib Map.SectorSize
MIN_CLEARANCE_M = 4.5  # Höhenabstand, unter dem eine höhenfreie Kreuzung gemeldet wird


def with_overrides(profile: Profile, scale: Optional[float] = None, vertical_scale: Optional[float] = None,
                   origin: Optional[tuple[float, float]] = None) -> Profile:
    p = replace(profile)
    if scale is not None:
        if scale <= 0:
            raise ValueError("Maßstab muss > 0 sein")
        p.scale_h = float(scale)
        if vertical_scale is None:
            p.scale_v = float(scale)
    if vertical_scale is not None:
        if vertical_scale <= 0:
            raise ValueError("Höhenmaßstab muss > 0 sein")
        p.scale_v = float(vertical_scale)
    if origin is not None:
        p.origin_lonlat = (float(origin[0]), float(origin[1]))
    validate_geometry(p)
    return p


def build(input_path: str, profile: Profile, lod_name: str, bbox=None, dem_path=None) -> dict:
    """``dem_path``: ein Höhenmodell (Pfad) oder mehrere mit Vorrang in Reihenfolge, je Pfad oder
    (Pfad, Art) mit Art ``"dtm"`` (Geländemodell) bzw. ``"dsm"`` (Oberflächenmodell)."""
    lod = profile.lod(lod_name)
    if bbox is not None:
        minlon, minlat, maxlon, maxlat = bbox
        if not (minlon < maxlon and minlat < maxlat):
            raise ValueError("bbox: minlon,minlat,maxlon,maxlat mit min < max erwartet")

    log.info("Lese Wege aus %s ...", input_path)
    ind = profile.industry or {}
    ext = profile.extras or {}
    use_ind = bool(ind.get("enabled"))
    use_links = float(ext.get("same_level_max_m", 0)) > 0
    use_escape = bool(ext.get("escape"))
    via = frozenset(ext.get("via_highway", frozenset()))
    use_ends = float(ext.get("end_extension_m", 0)) > 0
    vis_cross = float(ext.get("visible_crossing_m", 0)) * profile.scale_h   # Spielmeter → Echtmeter
    vis_near = float(ext.get("visible_near_m", 0)) * profile.scale_h
    vis_classes = (frozenset(ext.get("visible_highway", frozenset())) - lod.all_classes
                   if vis_cross > 0 or vis_near > 0 else frozenset())
    use_vis = bool(vis_classes)
    extra_classes = (via if use_links or use_ends else frozenset()) | (ind.get("highway", frozenset()) if use_ind else frozenset()) \
        | (frozenset({"escape"}) if use_escape else frozenset()) | vis_classes
    excl_service = lod.exclude_service if lod.exclude_service is not None else profile.exclude_service
    excl_access = lod.exclude_access if lod.exclude_access is not None else profile.exclude_access
    all_ways = read_ways(input_path, lod.all_classes | extra_classes, excl_access, excl_service)
    # Parkplatzeinfahrten: Parkplatzgassen (service=parking_aisle) zählen nicht als Straße, ihr Anfang an einer
    # Straße aber schon – sonst fehlt dort die Einmündung. Vom Anschlussknoten bis in den Parkplatz (erster Knoten
    # auf einer amenity=parking-Fläche), höchstens PARKING_ENTRY_MAX_M; als gewöhnlicher Service-Weg.
    # OSM2ETS_NO_PARKING_ENTRY=1 schaltet ab.
    if "parking_aisle" in excl_service and "service" in (lod.all_classes | extra_classes) \
            and os.environ.get("OSM2ETS_NO_PARKING_ENTRY") != "1":
        all_ways = all_ways + _parking_entries(input_path, all_ways, excl_access)
    from .extras import track_links
    _pr = Projector(profile.crs, profile.origin_lonlat)
    all_ways, link_ids = track_links(all_ways, input_path, lambda ll: _pr.forward(ll[:, 0], ll[:, 1]))
    # Gehwege als eigene Wege (footway=sidewalk u. ä.) hängen nicht am Straßennetz: an Knoten, die sie mit anderen
    # Wegen teilen (Querungen), bekommen sie einen eigenen Knoten an derselben Stelle – sonst teilten sie die
    # Straße dort und erzwängen Kreuzungen
    sw_detach: dict = {}
    from .extras import is_sidewalk_way as _is_sw0
    # OSM2ETS_FOOT_OVER_TRACKS=0 schaltet ab: auch Fuß-/Rad-/Pfade lösen sich von Feldwegen, die sie kreuzen oder
    # auf denen sie verlaufen – sie liegen dann über dem Feldweg statt mit ihm verknüpft zu sein
    foot_over = os.environ.get("OSM2ETS_FOOT_OVER_TRACKS", "1") != "0"
    def _is_sw(t):
        return _is_sw0(t) or (foot_over and t.get("highway") in ("footway", "path", "cycleway"))
    if any(_is_sw(w.tags) for w in all_ways):
        from array import array as _arr0
        from .osmread import Way as _Way0
        other_nodes = {n for w in all_ways if not _is_sw(w.tags) for n in w.nodes}
        if foot_over:
            # nur von Feldwegen lösen; an Straßen bleiben Fußwege wie bisher (Gehwege: immer lösen)
            track_nodes = {n for w in all_ways if w.tags.get("highway") == "track" for n in w.nodes}
            road_nodes = other_nodes - track_nodes
        fresh_sw = -1_700_000_000
        out_ways = []
        for w in all_ways:
            if _is_sw(w.tags) and any(n in other_nodes for n in w.nodes):
                sidewalk = _is_sw0(w.tags)
                nodes = list(w.nodes)
                for k, n in enumerate(nodes):
                    if n in other_nodes and (sidewalk or not foot_over or n not in road_nodes):
                        sw_detach[fresh_sw] = n
                        nodes[k] = fresh_sw
                        fresh_sw -= 1
                w = _Way0(id=w.id, nodes=_arr0("q", nodes), tags=w.tags)
            out_ways.append(w)
        all_ways = out_ways
    sidewalk_raw, sidewalk_stats = [], None
    if ext.get("separate_sidewalks", True):
        # Gehwege als eigener Weg in OSM (footway=sidewalk, neben Straßen mit sidewalk=separate): eigenes Gehweg-Objekt
        from .extras import sidewalk_ways
        sidewalk_raw, sidewalk_stats = sidewalk_ways(input_path, all_ways)
    stub_len = float(ext.get("restricted_stub_m", 0))
    blocked_ways: list = []
    if stub_len > 0 and excl_access and "service" in (lod.all_classes | extra_classes):
        from .osmread import restricted_access
        blocked_ways = [w for w in read_ways(input_path, frozenset({"service"}), frozenset(), excl_service)
                        if w.tags.get("access") in excl_access]
    # Auswahl der Detailstufe nur auf ihren eigenen Klassen (sonst enden Anschlussstraßen
    # an jeder zusätzlichen Einmündung)
    ways = [w for w in all_ways if w.tags.get("highway") in lod.all_classes]
    net = Network(ways, profile)
    selected = net.select(lod)
    stub_ways: list = []
    if blocked_ways:
        # nur gesperrte Wege, die (über andere gesperrte Wege) an Autobahn/Rampe der Auswahl
        # hängen – sonst würde das Netz an jedem gesperrten Weg geteilt
        mw = set()
        for e in selected:
            if e.highway in ("motorway", "motorway_link"):
                mw.update(e.node_ids())
        by_node: dict = {}
        for w in blocked_ways:
            for n in w.nodes:
                by_node.setdefault(n, []).append(w)
        seen, todo = set(), [w for n in mw for w in by_node.get(n, ())]
        while todo:
            w = todo.pop()
            if w.id in seen:
                continue
            seen.add(w.id)
            stub_ways.append(w)
            for n in w.nodes:
                todo.extend(by_node.get(n, ()))
    # Wege, die schon zur Detailstufe selbst gehören, bleiben dort (Service-Wege mit vehicle=no in den höheren Stufen)
    own_ids = {e.way.id for e in selected}
    stub_ways = [w for w in stub_ways if w.id not in own_ids]
    # Gesperrte Zufahrten bekommen keine Verbindung zur Autobahn/Rampe: der Anschlussknoten wird
    # durch einen eigenen Knoten an derselben Stelle ersetzt. Sonst entstünde dort eine Kreuzung,
    # die Fahrbahn würde geteilt (Sperrlinien, Rampenführung); der Stummel endet frei mit Sperre.
    detach: dict = {}
    if stub_ways:
        from array import array as _arr
        from .osmread import Way as _Way
        fresh = -1_600_000_000
        moved = []
        for w in stub_ways:
            nodes = list(w.nodes)
            for k, n in enumerate(nodes):
                if n in mw:
                    detach[fresh] = n
                    nodes[k] = fresh
                    fresh -= 1
            moved.append(_Way(id=w.id, nodes=_arr("q", nodes), tags=w.tags) if nodes != list(w.nodes) else w)
        stub_ways = moved
    use_stubs = bool(stub_ways)
    industry_stats = links_stats = escape_stats = services_stats = ends_stats = vis_stats = None
    company_areas: list = []
    stub_stats = None
    if use_ind or use_links or use_escape or use_ends or use_vis or use_stubs:
        from .extras import escape_lanes, local_xy, same_level_links
        if use_ind and float(ind.get("company_max_m", 0)) > 0:
            from .industry import read_company_areas
            company_areas = read_company_areas(input_path, entrance_classes=ind["highway"],
                                               site_m2=float(ind.get("company_site_m2", 0)), max_sites=int(ind.get("company_sites_max", 4)),
                                               aisle_m2=float(ind.get("company_far_m2", 0)) if float(ind.get("company_far_m", 0)) > 0 else None,
                                               aisle_kinds=ind.get("company_far_kinds"))
            # Firmenflächen, in die nur gesperrte Wege führen (access=private|no, service=driveway): sie sind
            # die Werkszufahrt – ohne Sperre ins Netz, damit die Firma über sie erreichbar ist (nicht die an
            # Autobahn/Rampe hängenden, siehe Stummel). Führt auch eine offene Straße hinein, bleibt alles gesperrt.
            from .industry import GATE_DEPTH_M
            # (Parkplatzeinfahrten sind keine Straße der Karte: Die Werkszufahrt geht vor, siehe _entry_rest)
            have = {w.id for w in all_ways if w.tags.get("parking_entry") != "yes"} | {w.id for w in stub_ways}
            mw_nodes = {n for e in selected if e.highway in ("motorway", "motorway_link") for n in e.node_ids()}
            gate_ways = {}
            for ca in company_areas:
                ca.target.gated = ca.gated
                if ca.gated and not any(w.id in have and d >= GATE_DEPTH_M for w, d in ca.area_ways):
                    for w in [w for w, _ in ca.area_ways] + ca.aisles:
                        if w.id not in have and not any(n in mw_nodes for n in w.nodes):
                            # als gewöhnlicher Service-Weg (service=driveway wäre im Writer ein Nebenweg ohne Depot)
                            tags = {k: v for k, v in w.tags.items() if not (k == "service" and v in excl_service)}
                            gate_ways[w.id, w.nodes[0], w.nodes[-1]] = Way(id=w.id, nodes=w.nodes, tags=tags)
            if gate_ways:
                log.info("Werkszufahrten (gesperrt, nur für Firmen in Firmenflächenn): %d Wege", len(gate_ways))
                # eine Parkplatzeinfahrt über dieselbe Zufahrt beginnt erst dahinter, sonst lägen beide übereinander
                drawn = {frozenset(p) for w in gate_ways.values() for p in zip(w.nodes, w.nodes[1:])}
                taken = {e.way.id for e in selected}
                rest = [(w, w if w.id in taken else _entry_rest(w, drawn)) for w in all_ways]
                # führt sie über mehrere Wege, entfällt mit einem Stück auch, was dahinter folgt
                gone = {w.nodes[-1] for w, q in rest if q is None}
                while more := {w.nodes[-1] for w, q in rest if q is not None and w.id not in taken and w.tags.get("parking_entry") == "yes" and w.nodes[0] in gone} - gone:
                    gone |= more
                all_ways = [q for w, q in rest if q is not None and (w.id in taken or w.tags.get("parking_entry") != "yes" or w.nodes[0] not in gone)] + list(gate_ways.values())
        # alle Wege, damit an Einmündungen ins Netz geteilt wird; Netzwege selbst sind gesperrt
        # gesperrte Zufahrten nicht in diesem Netz: sonst würden ihre Anschlussknoten andere Wege
        # teilen und die übrigen Regeln dort neue Enden/Starts sehen (Unterführung verschwand).
        # read_ways lässt nur access=no|private weg; Wege mit vehicle=no stünden sonst doppelt in der Karte
        stub_ids = {w.id for w in stub_ways}
        net2 = Network([w for w in all_ways if w.id not in stub_ids], profile)
        spans: dict = {}
        for e in selected:
            spans.setdefault(e.way.id, []).append((e.i0, e.i1, e.role))
        for e in net2.edges:
            if any(i0 <= e.i0 and e.i1 <= i1 for i0, i1, _ in spans.get(e.way.id, ())):
                e.role = "taken"
        nn = set()
        for e in selected:
            nn.update(e.node_ids())   # auch Einmündungen mitten in einem Netzstück
        targets, tnodes = [], set()
        if use_ind:
            from .industry import read_targets
            targets, tnodes = read_targets(input_path)
            for ca in company_areas:
                tnodes.update(ca.target.nodes)
        cand = set(tnodes) | nn
        for e in net2.edges:
            if e.role is None:
                cand.update(e.node_ids())
        for e in net2.edges:
            if e.role == "blocked":
                cand.update(e.node_ids())
        loc = read_node_locations(input_path, {n for n in cand | set(detach.values()) | set(sw_detach.values()) if n > 0})
        for fid, orig in list(detach.items()) + list(sw_detach.items()):
            if orig in loc:
                loc[fid] = loc[orig]
        for ca in company_areas:
            loc.update(ca.locs)
        xy = local_xy(loc)
        # 2. kurze Verbindungen zwischen zwei Straßen der Stufe
        major = {"motorway", "trunk", "motorway_link", "trunk_link"}
        carriage = set()
        for e in selected:
            if e.highway in ("motorway", "trunk"):
                carriage.update(e.node_ids())
        if use_links:
            links_stats = same_level_links(net2, nn, xy, via, float(ext["same_level_max_m"]),
                                           float(ext.get("same_level_ratio", 1.5)), major_nodes=carriage,
                                           major_max_m=float(ext.get("rest_loop_max_m", 1500.0)))
        # 3. Notfallbuchten direkt an der Strecke
        if use_escape:
            escape_stats = escape_lanes(net2, nn)
        # 1. Zufahrten zu Industrie/Gewerbe, ab Kreuzungen/Abfahrten des Netzes (inkl. 2./3.)
        if use_ind:
            from .industry import connect, connect_services
            starts = set(nn)
            for e in net2.edges:
                if e.role not in (None, "taken", "blocked"):
                    starts.update(e.node_ids())
            on_major = set()
            for e in selected:
                if e.highway in major:
                    ids = e.node_ids()
                    on_major.update(ids[1:-1] if e.highway.endswith("_link") else ids)
            # Knoten, an denen auch eine nicht-autobahnartige Netzstraße endet, bleiben Start
            for e in selected:
                if e.highway not in major:
                    on_major.difference_update(e.node_ids())
            for e in net2.edges:
                if e.role not in (None, "taken", "blocked"):
                    on_major.difference_update(e.node_ids())
            rest = [t for t in targets if t.kind == "parking_rest"]
            industry_stats = connect(net2, starts, [t for t in targets if t.kind != "parking_rest"], loc,
                                     ind["highway"], ind["max_distance_m"], ind["inside_m"], no_start=on_major)
            # Lkw-Rastplätze (große öffentliche Parkplätze) bis parking_max_m von der Strecke samt Zufahrt
            park_m = float(ind.get("parking_max_m", 0))
            if park_m > 0 and rest:
                from .industry import parking_size_ok
                big = [t for t in rest if parking_size_ok(t, loc)]
                industry_stats["parking"] = connect(net2, starts, big, loc, ind["highway"], park_m, 0.0, edge_tol=15.0,
                                                    no_start=on_major)
            # Firmen (Gewerbe-/Industrie-/Handelsfläche mit Gebäude) bis company_max_m von der Strecke samt
            # Zufahrt; der Writer setzt dort ein Depot-Prefab mit Firmen-Item
            co_m = float(ind.get("company_max_m", 0))
            if (far_m := float(ind.get("company_far_m", 0))) > co_m > 0:
                from .industry import far_companies
                n_far = far_companies(company_areas, [[loc[n] for n in e.node_ids() if n in loc] for e in selected], far_m,
                                      float(ind.get("company_far_m2", 0)), float(ind.get("company_far_near_m", 0)), ind.get("company_far_kinds"))
                log.info("%d große Firmen in Sicht der Strecke: bis %.0f m Weg", n_far, far_m)
            if co_m > 0 and company_areas:
                industry_stats["companies"] = connect(net2, starts, [ca.target for ca in company_areas], loc,
                                                      ind["highway"], co_m, 0.0, edge_tol=15.0, no_start=on_major,
                                                      area_cap=0.0, via_roles=frozenset({"connector"}))
            # Rast- und Tankanlagen: auch direkt von der Autobahn aus, alle Zu- und Abfahrten
            starts2 = set(nn)
            for e in net2.edges:
                if e.role not in (None, "taken", "blocked"):
                    starts2.update(e.node_ids())
            services_stats = connect_services(net2, starts2, targets, loc, ind["highway"], ind["max_distance_m"])
        # 4. Straßenenden weiterführen (zuletzt, damit auch Zufahrten und Verbindungen enden)
        # Länge in Spielmetern (wie die Mindest-Segmentlänge), also × Maßstab in Echtmetern
        ext_len = float(ext.get("end_extension_m", 0)) * profile.scale_h
        if ext_len > 0:
            from .extras import extend_ends
            ends_stats = extend_ends(net2, xy, loc, via | lod.all_classes, ext_len)
        # 5. Straßen höherer Stufen, die man von der Strecke aus sieht (höhenfrei kreuzend oder
        #    unmittelbar daneben)
        if use_vis:
            from .extras import visible_roads
            end_parts = ends_stats["partial"] if ends_stats else []
            end_loc = ends_stats["locations"] if ends_stats else {}
            vis_loc = {**loc, **end_loc}
            height = None
            if dem_path and vis_near > 0:
                # Geländemodell schon hier: Nahstücke nicht dort, wo sie viel höher/tiefer liegen
                pr0 = Projector(profile.crs, profile.origin_lonlat)
                ll = np.array(list(vis_loc.values()), float)
                pxy = pr0.forward(ll[:, 0], ll[:, 1])
                dem0 = open_dem(dem_path, pr0, (float(pxy[:, 0].min()), float(pxy[:, 1].min()),
                                                 float(pxy[:, 0].max()), float(pxy[:, 1].max())),
                                blend_m=profile.dem_blend_m)

                def height(lon, lat, _pr=pr0, _dem=dem0):
                    return _dem.sample(_pr.forward(np.asarray(lon, float), np.asarray(lat, float)))
            from .extras import BEND_GAP
            # Sichtlinie: offene Enden der Sichtstücke weiterführen, solange man sie sieht
            seen, sight_m = None, float(ext.get("visible_sight_m", 0)) * profile.scale_h
            seen_far, far_m = None, max(sight_m, float(ext.get("visible_sight_far_m", 0)) * profile.scale_h)
            if height is not None and sight_m > 0:
                from .extras import FOOT_ONLY
                from .network import is_tunnel
                from .sight import read_sight, shown_lines
                from .terrain import map_surface
                lines, others = [], []
                for e in net2.edges + list(end_parts):
                    main = e.role not in (None, "blocked") and e.highway not in FOOT_ONLY
                    if e.role == "blocked" or is_tunnel(e.way.tags) or not (main or e.highway in vis_classes):
                        continue
                    pl = [vis_loc[n] for n in e.node_ids() if n in vis_loc]
                    if len(pl) >= 2:
                        on_bridge = e.way.tags.get("bridge", "no") != "no"
                        (lines if main else others).append((pr0.forward(np.array([p[0] for p in pl]), np.array([p[1] for p in pl])), [on_bridge] * (len(pl) - 1)))
                # Es zählt das Gelände, das die Karte bekommt, nicht das rohe Höhenmodell
                # nahe jeder Straße gleicht sich das Gelände an sie an, auch an die gezeigten Wege: erst mit allen in der Nähe rechnen, dann
                # nur mit denen, die man dabei sieht
                from scipy.spatial import cKDTree
                main_pts = cKDTree(np.concatenate([p for p, _ in lines])) if lines else None
                others = [o for o in others if main_pts is not None and min(main_pts.query(o[0])[0]) <= 2 * far_m]
                surface, tops = map_surface(lines, dem0, profile, far_m + 50.0, others)
                sight = read_sight(input_path, surface, pr0, sight_m, far_m)
                sight.add_eyes(tops)
                sight.height, _ = map_surface(lines, dem0, profile, far_m + 50.0, shown_lines(sight, others))

                def seen(lon, lat, _s=sight, _pr=pr0):
                    return _s.seen(_pr.forward(np.array([lon]), np.array([lat]))[0])
                if far_m > sight_m:
                    def seen_far(lon, lat, _s=sight, _pr=pr0):
                        return _s.seen(_pr.forward(np.array([lon]), np.array([lat]))[0], far=True)
            # Wege auf angebundenen Firmenflächen: Dort baut der Writer Depot und Hof, von weitem sichtbare Wege kämen ihnen in die Quere
            near_only = set()
            sites = [ca for ca in company_areas if ca.target.reach is not None and len(ca.ring) >= 4]
            if sites:
                from shapely.geometry import LineString, Polygon
                from shapely.ops import unary_union
                yards = unary_union([Polygon(ca.ring).buffer(0) for ca in sites])
                for e in net2.edges:
                    pl = [vis_loc[n] for n in e.node_ids() if n in vis_loc]
                    if e.role is None and len(pl) >= 2 and (ln := LineString(pl)).intersects(yards) and ln.length > 0 \
                            and ln.intersection(yards).length >= 0.5 * ln.length:
                        near_only.add(e.idx)
            # hinter angeschnittenen Straßenenden geht die Straße weiter, solange man sie sieht: Schnittknoten und der Knoten, von
            # dem aus das Stück vergeben ist
            rests: dict = {}
            for part, src in zip(end_parts, ends_stats["partial_src"] if ends_stats else []):
                pn = part.node_ids()
                cut_id = next((i for i in pn if i < 0), None)
                if cut_id is not None:
                    rests.setdefault(src, []).append((cut_id, pn[0] if pn[-1] == cut_id else pn[-1]))
            vis_stats = visible_roads(net2, local_xy(vis_loc), vis_loc, vis_classes, vis_cross, vis_near,
                                      height=height, extra_edges=end_parts, bend_gap=BEND_GAP * profile.scale_h,
                                      in_sight=seen, in_far_sight=seen_far, sight_m=sight_m, through_m=ext["visible_through_m"] * profile.scale_h,
                                      link_m=ext["visible_link_m"] * profile.scale_h, join_m=ext["visible_join_m"] * profile.scale_h,
                                      stretch_m=ext["visible_stretch_m"] * profile.scale_h, rests=rests, near_only=near_only, twins=sw_detach,
                                      blocked=frozenset(ends_stats["partial_src"]) if ends_stats else frozenset(),
                                      round_m=ext["visible_round_m"] * profile.scale_h, round_arm_m=ext["visible_round_arm_m"] * profile.scale_h)
            if ends_stats and ends_stats["partial"]:
                from .extras import close_end_gaps
                done = vis_stats["continued"]           # dort schließt schon ein Sichtstück an
                kept = [(q, i) for q, i in zip(ends_stats["partial"], ends_stats["partial_src"]) if i in done]
                rest = [(q, i) for q, i in zip(ends_stats["partial"], ends_stats["partial_src"]) if i not in done]
                ends_stats["partial"], ends_stats["partial_src"] = [q for q, _ in rest], [i for _, i in rest]
                goal = set()
                for e in selected:
                    goal.update(e.node_ids())
                for e in net2.edges:
                    if e.role not in (None, "taken") and e.idx not in ends_stats["partial_src"]:
                        goal.update(e.node_ids())
                for e in vis_stats.get("partial", []):
                    goal.update(e.node_ids())
                vis_stats["closed_gaps"] = close_end_gaps(net2, ends_stats, goal, local_xy(vis_loc))
                ends_stats["partial"] += [q for q, _ in kept]
                ends_stats["partial_src"] += [i for _, i in kept]
        # 3b. gesperrte Zufahrten direkt an Autobahn/Rampe (zuletzt: keine Verlängerung danach)
        if use_stubs:
            from .extras import restricted_stubs
            mw = set()
            for e in selected:
                if e.highway in ("motorway", "motorway_link"):
                    mw.update(e.node_ids())
            # eigenes Netz nur aus den gesperrten Wegen: ganze Kanten werden als Teilstücke übernommen
            # Wege außerhalb der Karte nahe der gesperrten Wege: für Geheimwege bis zu einer Straße der Karte
            secret_m = float(ext.get("restricted_secret_m", 0))
            open_ways = []
            if secret_m > 0:
                from array import array as _arr2
                from .osmread import Way as _Way2
                snodes = {n for w in stub_ways for n in w.nodes}
                sxy = [xy[n] for n in snodes if n in xy]
                if sxy:
                    import numpy as _np
                    S = _np.array(sxy)
                    lo, hi = S.min(axis=0) - secret_m, S.max(axis=0) + secret_m
                    for e in net2.edges:
                        if e.role is not None:
                            continue
                        ids = e.node_ids()
                        if not any(n in xy and (lo <= _np.array(xy[n])).all() and (_np.array(xy[n]) <= hi).all() for n in ids):
                            continue
                        open_ways.append(_Way2(id=e.way.id, nodes=_arr2("q", ids), tags={**e.way.tags, "access": "secret"}))
            net3 = Network(stub_ways + open_ways, profile)
            open_ids = {id(w) for w in open_ways}
            for e in net3.edges:
                e.role = "open" if id(e.way) in open_ids else "blocked"
            sloc = read_node_locations(input_path, {n for w in stub_ways + open_ways for n in w.nodes if n > 0} | set(detach.values()))
            for fid, orig in detach.items():
                if orig in sloc:
                    sloc[fid] = sloc[orig]
            goal = set()
            for e in selected:
                goal.update(e.node_ids())
            for st in (vis_stats, ends_stats, industry_stats, links_stats):
                for e in (st or {}).get("partial", []):
                    goal.update(e.node_ids())
            for e in net2.edges:
                if e.role not in (None, "taken"):
                    goal.update(e.node_ids())
            if secret_m > 0:
                from .extras import secret_paths
                secret_paths(net3, local_xy(sloc), set(detach), goal, secret_m)
            stub_stats = restricted_stubs(net3, local_xy(sloc), sloc, set(detach), stub_len,
                                          goal_nodes=goal, goal_extra_m=stub_len)
            stub_stats["locations"].update(sloc)
            stub_stats["partial"] = [e for e in net3.edges if e.role == "connector"] + stub_stats["partial"]
        new = [e for e in net2.edges if e.role not in (None, "taken")]
        if new or (stub_stats and stub_stats["partial"]):
            # Netzkanten an den neuen Einmündungen teilen: Auswahl aus net2 übernehmen
            resel = []
            for e in net2.edges:
                if e.role != "taken":
                    continue
                for i0, i1, role in spans.get(e.way.id, ()):
                    if i0 <= e.i0 and e.i1 <= i1:
                        e.role = role
                        resel.append(e)
                        break
            selected = resel + new
        for st in (ends_stats, vis_stats, stub_stats):
            if st and st["partial"]:
                top = max(e.idx for e in selected) + 1 if selected else 0
                for k, e in enumerate(st["partial"]):
                    e.idx = top + k
                selected = selected + st["partial"]
    if stub_stats and stub_stats["partial"]:
        # Stummel, die auf einer Straße der Karte enden (z. B. Zufahrt von der Autobahn zur
        # Staatsstraße): dort die Straße teilen, damit eine Einmündung entsteht
        from .extras import split_edges
        selected = split_edges(selected, {n for e in stub_stats["partial"] for n in (e.u, e.v) if n > 0}, stub_stats["partial"])
    # 5a. Gesperrte Wege und Fahrgassen abseits der Parkplätze, die man von der Strecke aus sieht
    if use_vis and ext.get("visible_closed", True) and excl_access:
        from .extras import FOOT_ONLY as _FOOT, closed_links, closed_roads, split_edges
        extra, lanes, on_lots, spots = _closed_ways(input_path, (vis_classes | via) - _FOOT, excl_access, excl_service,
                                    {w.id for w in all_ways} | {w.id for w in stub_ways},
                                    {n for e in selected if e.role not in ("rail", "blocked") and e.highway not in _FOOT and e.highway != "track" for n in e.node_ids()},
                                    [e.node_ids() for e in selected if e.highway == "service"], yards if sites else None,
                                    _crossings([e for e in selected if e.role not in ("rail", "blocked") and e.highway not in _FOOT and e.highway not in ("track", "service")]))
        vis_stats["locations"].update(spots)
        cloc = {**vis_loc, **vis_stats["locations"], **read_node_locations(input_path, {n for w in extra for n in w.nodes if n > 0})}
        if stub_stats:
            cloc.update(stub_stats["locations"])
        cpr = Projector(profile.crs, profile.origin_lonlat)
        def real_xy(ll):
            return cpr.forward(ll[:, 0], ll[:, 1])
        # gewöhnliche Wege, die an ihnen hängen: Über sie kommt ein sonst offenes Ende an die Karte
        own = {n for w in extra for n in w.nodes}
        near = [w for w in all_ways if w.tags.get("highway") not in _FOOT and own.intersection(w.nodes)]
        cloc.update(read_node_locations(input_path, {n for w in near for n in w.nodes}))
        found = closed_roads(extra, selected, cloc, profile, real_xy, seen=seen, near_m=vis_near,
                             stretch_m=ext["visible_stretch_m"] * profile.scale_h, link_m=ext["visible_join_m"] * profile.scale_h,
                             yards=yards if sites else None, lanes=lanes, keep_off=_fuel_sites(input_path, real_xy), on_lots=on_lots,
                             open_ways=near, open_m=ext["visible_link_m"] * profile.scale_h)
        vis_stats["closed"] = len(found)
        if found:
            log.info("%d gesperrte Wege und Fahrgassen in Sicht", len(found))
            links = closed_links(near, found, selected, cloc, profile, real_xy, ext["visible_link_m"] * profile.scale_h)
            if links:
                log.info("%d kurze Wege schließen sie an die Karte an", len(links))
                found = found + links
            selected = split_edges(selected + found, {n for e in found for n in (e.u, e.v)}, found)
    # 5b. Zufahrten zwischen einer Straße und einem Service-Weg der Karte, der sonst offen davor endet
    drive_links = []
    if float((profile.extras or {}).get("visible_driveway_m", 0)) > 0:
        from .extras import corner_driveways, driveway_links, split_edges
        dw = [w for w in read_ways(input_path, frozenset({"service"}), excl_access, frozenset()) if w.tags.get("service") == "driveway"]
        known = {n for e in selected for n in e.node_ids()}
        dw = [w for w in dw if w.nodes[0] in known or w.nodes[-1] in known]
        both = [w for w in dw if w.nodes[0] in known and w.nodes[-1] in known]
        drive_links = driveway_links(both, selected, read_node_locations(input_path, {n for w in both for n in w.nodes}), profile)
        if drive_links:
            log.info("%d Zufahrten verbinden einen Service-Weg der Karte mit einer Straße", len(drive_links))
            selected = split_edges(selected + drive_links, {n for e in drive_links for n in (e.u, e.v)}, drive_links)
        # 5c. Zufahrten, die einen Service-Weg an seiner Ecke geradeaus fortsetzen
        at = {n for w in dw for n in (w.nodes[0], w.nodes[-1])}
        near = {n for e in selected if e.highway == "service" and at.intersection(e.node_ids()) for n in e.node_ids() if n > 0}
        corners = corner_driveways(dw, selected, read_node_locations(input_path, near | {n for w in dw for n in w.nodes}), profile)
        if corners:
            log.info("%d Zufahrten setzen einen Service-Weg an seiner Ecke geradeaus fort", len(corners))
            selected = split_edges(selected + corners, {n for e in corners for n in (e.u, e.v)}, corners)
    # 5d. Fahrwege auf dem Hof von Tankstellen, die sonst keinen Weg in der Karte haben
    if use_vis:
        from .extras import split_edges
        yard_lanes = fuel_lanes(input_path, selected, profile)
        if yard_lanes:
            log.info("%d Fahrwege auf Tankstellen", len(yard_lanes))
            selected = split_edges(selected + yard_lanes, {n for e in yard_lanes for n in (e.u, e.v)}, yard_lanes)
    # 6. Gleise nahe der Strecke (eigenes Netz; nach allen Straßen, die Bahnübergänge bestimmen)
    rail_stats = None
    if (profile.railway or {}).get("enabled"):
        from .rail import rail_sections
        rail_edges, rail_stats = rail_sections(input_path, profile, selected)
        if rail_edges:
            top = max(e.idx for e in selected) + 1 if selected else 0
            for k, e in enumerate(rail_edges):
                e.idx = top + k
            selected = selected + rail_edges
        # 6a. Fußwege zu den Bahnsteigen
        foot = [w for w in all_ways if w.tags.get("highway") in FOOT_WAYS & (vis_classes | lod.all_classes)] if rail_stats["platforms"] else []
        if foot:
            from .extras import split_edges
            from .platforms import platform_ways
            fnodes = {n for w in foot for n in w.nodes}
            fnodes |= {n for e in selected if e.role == "rail" or not fnodes.isdisjoint(e.node_ids()) for n in e.node_ids() if n > 0}
            flat = read_node_locations(input_path, {sw_detach.get(n, n) for n in fnodes})
            floc = {n: flat[o] for n in fnodes if (o := sw_detach.get(n, n)) in flat} | rail_stats["locations"]
            fpr = Projector(profile.crs, profile.origin_lonlat)
            to_platform = platform_ways(rail_stats["platforms"], foot, selected, floc, profile, lambda ll: fpr.forward(ll[:, 0], ll[:, 1]))
            if to_platform:
                log.info("%d Fußwege zu Bahnsteigen", len(to_platform))
                selected = split_edges(selected + to_platform, {n for e in to_platform for n in (e.u, e.v)}, to_platform)
    chains = build_chains(selected)
    log.info("%d durchgehende Ketten", len(chains))

    needed: set[int] = set()
    for c in chains:
        needed.update(c.node_ids())
    log.info("Lese Koordinaten für %d Knoten ...", len(needed))
    locations = read_node_locations(input_path, {n for n in needed if n > 0} | {sw_detach[n] for n in needed if n in sw_detach})
    for fid, orig in sw_detach.items():
        if fid in needed and orig in locations:
            locations[fid] = locations[orig]
    for st in (ends_stats, vis_stats, stub_stats, rail_stats):
        if st:
            locations.update(st["locations"])   # berechnete Endpunkte (Verlängerungen, Sichtstücke, Gleise)

    projector = Projector(profile.crs, profile.origin_lonlat)
    if link_ids:
        from .extras import spread_track_links
        if (n_links := spread_track_links(selected, link_ids, locations, projector, profile.scale_h)):
            log.info("%d Verbindungen zweier Feldwege dicht nebeneinander: Wege auseinandergerückt", n_links)
    areas = _areas(input_path, projector, profile.scale_h, bbox)
    pieces = []
    for c in chains:
        raw = chain_pieces(c, locations)
        if bbox is not None:
            clipped = []
            for p in raw:
                clipped.extend(clip_piece(p, bbox))
            raw = clipped
        for i, p in enumerate(raw):
            p.index = i
        pieces.extend(raw)
    if not pieces:
        raise RuntimeError("Keine Straßen im gewählten Gebiet/der gewählten Detailstufe gefunden")

    for p in pieces:
        p.xy = projector.forward(p.lonlat[:, 0], p.lonlat[:, 1])
        p.dense = densify(p.xy, p.node_ids, p.seg_part, profile.densify_m)
        p.dense.set_scale(profile.scale_h)
    # Punkte nebeneinanderliegender Fahrbahnen gegenüberstellen (Höhenbindung quer, keine Treppen)
    aligned = align_partner_points(pieces, profile.scale_h)

    dem = None
    if dem_path:
        all_xy = np.concatenate([p.dense.xy for p in pieces])
        bounds = (float(all_xy[:, 0].min()), float(all_xy[:, 1].min()),
                  float(all_xy[:, 0].max()), float(all_xy[:, 1].max()))
        dem = open_dem(dem_path, projector, bounds, blend_m=profile.dem_blend_m)
    elevation_stats = apply_elevation(pieces, profile, dem)
    elevation_stats["aligned_points"] = aligned
    if vis_stats and vis_near > 0:
        from .extras import trim_steep_visible
        vis_stats["trim"] = trim_steep_visible(pieces, vis_near, profile.scale_h)

    # Ortstafeln vor dem Vereinfachen: liegt der Knoten auf einer Straße, bleibt er Scheitel der Straßenlinie –
    # dort beginnt im Spiel ein neues Straßenstück (Gebiet „innerorts“ und Tempo ab der Tafel)
    from .citylimits import city_limit_entries
    city_limits, city_stats = city_limit_entries(input_path, profile, projector)
    sign_nodes = {e["osm"] for e in city_limits if e["ways"]}
    if sign_nodes:
        for p in pieces:
            hits = [i for i, n in enumerate(p.dense.node_ids) if int(n) in sign_nodes]
            if hits:
                keep = getattr(p.dense, "keep_idx", None)
                if keep is None:
                    keep = set()
                    p.dense.keep_idx = keep
                keep.update(hits)

    run_cache: dict[int, tuple] = {}
    kept, dropped_info = [], []
    for p in pieces:
        if p.chain.id not in run_cache:
            run_cache[p.chain.id] = build_runs(p.chain)
        part_run, runs = run_cache[p.chain.id]
        p.result = finalize_piece(p, profile, part_run, runs)
        if p.result is None:
            dropped_info.append({"start": _end_info(p, True), "end": _end_info(p, False),
                                 "length_game_m": round(float(p.dense.s_game[-1]), 3)})
        else:
            kept.append(p)
    dropped = len(dropped_info)
    if dropped:
        log.info("%d Stücke kürzer als das Spielminimum verworfen", dropped)
    if not kept:
        raise RuntimeError("Alle Straßenstücke sind kürzer als das Spielminimum von 1,25 m – "
                           "Gebiet, Detailstufe und Maßstab prüfen")

    shared = _shared_cuts(kept)
    roads = [_road_dict(p, shared) for p in kept]
    if rail_stats and rail_stats.get("sidings"):
        from .rail import level_sidings
        level_sidings(roads)
    open_ends = mark_open_ends(roads, input_path, excl_access, excl_service)
    implicit = implicit_bridges(roads)
    terrain_grid = None
    if dem is not None:
        from .terrain import build_grid
        terrain_grid = build_grid(roads, dem, profile)
    junctions = _junctions(kept, shared)
    from .buildings import building_entries
    buildings, building_stats = building_entries(input_path, profile, roads, projector, bbox)
    stats = _stats(kept, roads, junctions, profile, dropped)
    stats["buildings"] = building_stats if (profile.buildings or {}).get("enabled") else None
    from .forests import forest_entries
    greenery, forest_stats = forest_entries(input_path, profile, projector, roads)
    stats["forests"] = forest_stats if (profile.forests or {}).get("enabled") else None
    from .landcover import landcover_entries
    landcover, landcover_stats = landcover_entries(input_path, profile, projector)
    stats["landcover"] = landcover_stats if (profile.landcover or {}).get("enabled") else None
    from .water import water_entries
    water, water_stats = water_entries(input_path, profile, projector)
    stats["water"] = water_stats if (profile.water or {}).get("enabled") else None
    from .waterways import waterway_entries
    waterways, stats["waterways"] = waterway_entries(input_path, profile, projector, water)
    stats["city_limits"] = city_stats
    from .citylimits import place_entries
    places, stats["places"] = place_entries(input_path, profile, projector)
    companies = _companies(company_areas, projector, profile.scale_h)
    # in Grundstücke geteilte Gewerbegebiete: Parkplätze zwischen den Grundstücken bleiben Firmenparkplätze
    split = {id(ca.parent): ca.parent for ca in company_areas if ca.parent is not None and ca.target.reach is not None}
    car_parks = _car_parks(input_path, projector, profile.scale_h, companies,
                           {i for p in kept for run in p.result.runs if run.get("service") == "parking_entry"
                            for i in run["osm_ways"]},
                           grounds=[_game_line(ca.ring, projector, profile.scale_h) for ca in split.values()],
                           drawn={w for r in roads for run in r["runs"] for w in run["osm_ways"]},
                           lanes=[[[p[0], p[2]] for p in r["points"][run["from"]:run["to"] + 1]] for r in roads for run in r["runs"]
                                  if run["highway"] == "service" and run["role"] == "visible"],
                           streets=[[[p[0], p[2]] for p in r["points"][run["from"]:run["to"] + 1]] for r in roads for run in r["runs"]
                                    if run["role"] not in ("rail", "blocked") and run["highway"] not in FOOT_WAYS and run["highway"] != "track"
                                    and not run.get("bridge") and not run.get("tunnel")],
                           joints={n for e in selected if e.role not in ("rail", "blocked") and e.highway not in FOOT_WAYS for n in e.node_ids()})
    _dealer_yards(buildings, car_parks, roads)
    sidewalks = []
    for w, ll in sidewalk_raw:
        sxy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / profile.scale_h
        sidewalks.append({"osm_way": w.id, "points": [[round(float(x), 2), round(float(-y), 2)] for x, y in sxy]})
    stats["car_parks"] = len(car_parks)
    rest_areas = _rest_areas(input_path, projector, profile.scale_h, bbox)
    stats["rest_areas"] = len(rest_areas)
    from .signs import sign_entries
    map_ways = {w for r in roads for run in r["runs"] for w in run["osm_ways"]}
    signs, stats["signs"] = sign_entries(input_path, profile, projector, map_ways)
    from .streetitems import round_path_entries, street_item_entries, turn_entries, turn_restriction_entries
    street_items, stats["street_items"] = street_item_entries(input_path, profile, projector)
    round_paths = round_path_entries(input_path, profile, projector, roads)
    turn_restrictions = turn_restriction_entries(input_path, roads)
    stats["turn_restrictions"] = len(turn_restrictions)
    platforms = []
    if rail_stats is not None:
        from .platforms import platform_entries
        platforms, stats["platforms"] = platform_entries(rail_stats["platforms"], profile, projector, roads)
    from .streetitems import gate_entries, level_crossing_entries, wall_entries
    level_crossings, stats["level_crossings"] = level_crossing_entries(input_path, profile, projector)
    gates, stats["gates"] = gate_entries(input_path, profile, projector)
    walls, stats["walls"] = wall_entries(input_path, profile, projector)
    from .pitches import pitch_entries
    pitches, loading_docks, stats["pitches"] = pitch_entries(input_path, profile, projector, roads)
    turn_arrows = turn_entries(input_path, profile, projector, map_ways)
    stats["turn_arrows"] = len(turn_arrows)
    driveways = _driveways(input_path, projector, profile.scale_h, roads,
                           float((profile.extras or {}).get("visible_driveway_m", 0)),
                           float((profile.extras or {}).get("visible_driveway_far_m", 0)))
    stats["driveways"] = len(driveways)
    stats["elevation"] = elevation_stats
    stats["elevation"]["implicit_bridges"] = implicit
    stats["industry_access"] = industry_stats
    stats["same_level_links"] = links_stats
    stats["escape_lanes"] = escape_stats
    stats["restricted_stubs"] = ({k: v for k, v in stub_stats.items() if k in ("ends", "edges")}
                                 if stub_stats else None)
    stats["separate_sidewalks"] = sidewalk_stats
    stats["services_access"] = services_stats
    stats["end_extensions"] = ({k: v for k, v in ends_stats.items() if k in ("ends", "edges")}
                               | {"partial": len(ends_stats["partial"])}) if ends_stats else None
    stats["railway"] = ({k: v for k, v in rail_stats.items() if k not in ("locations", "platforms")}
                        if rail_stats else None)
    stats["visible_roads"] = ({k: v for k, v in vis_stats.items()
                               if k in ("crossings", "ways", "near_ways", "edges", "dropped", "kept_off", "steep_m",
                                        "trim", "sight_m", "sight_ends", "seen_m", "links", "joined_m", "rounded_m", "through", "closed")}
                                  | {"partial": len(vis_stats["partial"])}) if vis_stats else None
    crossings = crossing_clearances(roads)
    low = [c for c in crossings if c["clearance_m"] < MIN_CLEARANCE_M]
    stats["grade_separated_crossings"] = len(crossings)
    stats["crossings_low_clearance"] = len(low)

    return {
        "format": FORMAT_NAME,
        "version": FORMAT_VERSION,
        "generator": f"osm2ets {__version__}",
        "created": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "source": {
            "file": Path(input_path).name,
            "attribution": "© OpenStreetMap contributors, ODbL 1.0 (https://www.openstreetmap.org/copyright)",
            "bbox": list(bbox) if bbox else None,
        },
        "profile": profile.name,
        "lod": {"name": lod.name, "description": lod.description},
        "projection": {
            "crs": profile.crs,
            "origin_lonlat": list(profile.origin_lonlat),
            "origin_projected": [round(v, 3) for v in projector.origin],
            "scale": profile.scale_h,
            "vertical_scale": profile.scale_v,
            "axes": "x = Osten, y = Höhe, z = Süden (Norden = -z), Spielmeter",
        },
        "elevation": {"source": dem_label(dem_path, dem)},
        "roads": roads,
        "junctions": junctions,
        "terrain_grid": terrain_grid,
        "areas": areas,
        "buildings": buildings,
        "forests": greenery["forests"],
        "trees": greenery["trees"],
        "tree_rows": greenery["tree_rows"],
        "forest_near_m": float((profile.forests or {}).get("near_m", 300.0)),
        "landcover": landcover,
        "water": water,
        "waterways": waterways,
        "city_limits": city_limits,
        "places": places,
        "companies": companies,
        "car_parks": car_parks,
        "fuel_roofs": fuel_roofs(input_path, projector, profile.scale_h, roads),
        "rest_areas": rest_areas,
        "signs": signs,
        "street_items": street_items,
        "round_paths": round_paths,
        "turn_restrictions": turn_restrictions,
        "walls": walls,
        "gates": gates,
        "platforms": platforms,
        "level_crossings": level_crossings,
        "pitches": pitches,
        "loading_docks": loading_docks,
        "turn_arrows": turn_arrows,
        "driveways": driveways,
        "sidewalks": sidewalks,
        "stats": stats,
        "qa": {"min_clearance_m": MIN_CLEARANCE_M, "low_clearance_crossings": low[:200],
               "dropped_short_pieces": dropped_info[:200]},
        "_projector": projector,  # nur intern (für GeoJSON), wird nicht serialisiert
        "_pieces": kept,
    }


def _closed_ways(input_path: str, classes: frozenset, excl_access: frozenset, excl_service: frozenset, have: set,
                 streets: frozenset | set = frozenset(), service: list = (),
                 yards=None, crossings: frozenset | set = frozenset()) -> tuple[list, frozenset, frozenset, dict]:
    """Wege für extras.closed_roads: gesperrte Straßen und Feldwege (access=no|private) und Fahrgassen (service=parking_aisle), die zur
    Hälfte auf keinem Parkplatz liegen (deren OSM-Wege dazu, ebenso die der übrigen). Sperre und Art fallen weg – man sieht sie nur. Grundstückszufahrten zeichnet
    der Writer. Eine Fahrgasse auf einem Parkplatz ohne Einfahrt (_parking_entries), die an einer Straße der Karte (streets: deren OSM-Knoten) oder an einer anderen solchen Einfahrt
    beginnt, ist bis auf den Platz eine Einfahrt (parking_entry, siehe _lot_entries; service: Service-Wege der Karte), außer auf einer Firma
    (yards: Fläche in lon/lat), dort legt der Writer den Hof an. Zuletzt die Lage deren neuer Knoten."""
    from shapely.geometry import LineString, Polygon
    from shapely.ops import unary_union
    ways = [w for w in read_ways(input_path, classes, frozenset(), frozenset(excl_service) - {"parking_aisle"}) if w.id not in have]
    aisles = [w for w in ways if w.tags.get("service") == "parking_aisle"]
    off, entries, spots = set(), {}, {}
    if aisles:
        parks = read_car_parks(input_path)
        loc = read_node_locations(input_path, {n for w in aisles for n in w.nodes} | {n for _, refs, _ in parks for n in refs} | {n for s in service for n in s if n > 0} | {n for n in crossings if n > 0}
                                  | {n for w in ways for n in w.nodes})
        rings = [ll for _, refs, _ in parks if len(ll := [loc[n] for n in refs if n in loc]) >= 4]
        polys = [Polygon(ll).buffer(0) for ll in rings]
        lots = unary_union(polys) if polys else None
        for w in aisles:
            ll = [loc[n] for n in w.nodes if n in loc]
            if len(ll) >= 2 and (lots is None or LineString(ll).intersection(lots).length < 0.5 * LineString(ll).length):
                off.add(w.id)
        if lots is not None and streets:
            entries, spots = _lot_entries([w for w in aisles if w.id not in off and all(n in loc for n in w.nodes)], loc,
                                          [r for r, g in zip(rings, polys) if yards is None or g.intersection(yards).area < CAR_PARK_ON_COMPANY * g.area], set(streets),
                                          list(service) + [w.nodes for w in ways if w.id in off or w.tags.get("highway") == "service" and w.tags.get("service") is None],
                                          excl_access, set(crossings))
    ways = [w for w in ways if w.id not in entries] + [e for v in entries.values() for e in v]
    return [Way(id=w.id, nodes=w.nodes, tags={k: v for k, v in w.tags.items() if k != "access" and not (k == "service" and v == "parking_aisle")})
            for w in ways if w.tags.get("service") in ("parking_aisle", "parking_entry", "parking_kerb") or w.tags.get("access") in excl_access], frozenset(off), frozenset(w.id for w in aisles if w.id not in off and w.id not in entries), spots


FUEL_ROOM_M = 40.0   # Platz um eine Tankstelle für die Einmündung ihrer Zufahrt


def _fuel_sites(input_path: str, to_xy):
    """Gelände der Tankstellen (amenity=fuel; liegt sie in einer Rastanlage, highway=services|rest_area, deren Umriss) samt
    FUEL_ROOM_M m daneben als Geometrie in Echtmetern."""
    from shapely.geometry import Point, Polygon
    from shapely.ops import unary_union
    st = [s for s in read_stations(input_path) if s[1] in STATION_KINDS]
    loc = read_node_locations(input_path, {n for _, _, refs in st for n in refs})

    def shape(refs):
        ll = [loc[n] for n in refs if n in loc]
        if not ll:
            return None
        xy = np.asarray(to_xy(np.array(ll, float)), float)
        return Polygon(xy).buffer(0) if len(xy) >= 4 else Point(xy[0])
    geo = [(k, g) for _, k, refs in st if (g := shape(refs)) is not None]
    around = [g for k, g in geo if k != "fuel" and g.geom_type != "Point"]
    return unary_union([next((a for a in around if a.contains(g.centroid)), g).buffer(FUEL_ROOM_M) for k, g in geo if k == "fuel"])


def _game_line(ll, projector, scale_h: float) -> list:
    """(lon, lat)-Punkte in Spielkoordinaten [x, z] (z = Süden)."""
    xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
    return [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]


def _companies(company_areas: list, projector, scale_h: float) -> list[dict]:
    """Angebundene Firmenflächen in Spielkoordinaten [x, z] (z = Süden) samt Namen, Kategorie-Tags und
    Firmengebäuden – der Writer wählt daraus Firma und Depot-Prefab. gated: Firmenfläche mit Straße hinein
    (entrances: deren OSM-Wege) – Depot und Hof nur an Straßen auf der Fläche."""
    out = []

    def game(ll):
        return _game_line(ll, projector, scale_h)

    for ca in company_areas:
        if ca.target.reach is None:
            continue
        out.append({"osm_way": int(ca.target.id[1:]), "landuse": ca.landuse, "points": game(ca.ring),
                    "names": ca.names, "named": ca.named, "tags": ca.tags, "reach_m": round(float(ca.target.reach), 1),
                    "gated": ca.gated, "entrances": ca.entrances,
                    "buildings": [{"center": p, "area": a, "building": b or "yes"} for p, (_, _, a, b) in
                                  zip(game([(x[0], x[1]) for x in ca.buildings]), ca.buildings)]})
    return out


CAR_PARK_ON_COMPANY = 0.5   # Anteil der Parkplatzfläche auf der Firmenfläche


DEALER_LOT_M = 20.0     # so nah am Autohaus gehört ein Parkplatz zu ihm


def _dealer_yards(buildings: list[dict], car_parks: list[dict], roads: list[dict]) -> None:
    """Hof eines Autohauses (site, befestigt): die Fläche zwischen dem Gebäude und seinen Parkplätzen – ohne solche, vor denen eine befahrbare
    Straße der Karte liegt."""
    from shapely.geometry import LineString, Polygon, box
    from shapely import affinity
    dealers = [b for b in buildings if b.get("dealer")]
    if not dealers or not car_parks:
        return
    lots = [Polygon(p["points"]).buffer(0) for p in car_parks if len(p["points"]) >= 4]
    driven = [LineString(pts) for r in roads for run in r["runs"] if run["role"] != "visible"
              and len(pts := [(p[0], p[2]) for p in r["points"][run["from"]:run["to"] + 1]]) > 1]
    for b in dealers:
        half = (b["length"] / 2, b["width"] / 2)
        house = affinity.rotate(box(-half[0], -half[1], half[0], half[1]), b["angle"], origin=(0, 0))
        house = affinity.translate(house, *b["center"])
        yard = house
        for g in lots:
            if g.is_empty or g.distance(house) > DEALER_LOT_M:
                continue
            both = yard.union(g).convex_hull
            if not any(ls.intersects(both) for ls in driven):
                yard = both
        if yard is not house:
            b["site"] = [[round(x, 2), round(z, 2)] for x, z in list(yard.exterior.coords)[:-1]]


LOT_ENTRY_NODE = -1_850_000_000      # berechnete Knoten: das Ende einer Einfahrt auf dem Platz
LOT_KERB_M = 25.0      # so nah (m) an einer Kreuzung hat eine zweite Einfahrt keinen Platz für eine eigene
LOT_ENTRY_MAX_M, LOT_ENTRY_IN_M = 150.0, 10.0      # so weit (m) führt eine Fahrgasse höchstens von der Straße bis auf ihren Parkplatz; so weit auf ihn


def _crossings(edges: list) -> set:
    """Knoten, an denen mindestens drei Arme dieser Straßen zusammenkommen."""
    arms: dict = {}
    for e in edges:
        nodes = list(e.node_ids())
        for k, n in enumerate(nodes):
            arms[n] = arms.get(n, 0) + (1 if k in (0, len(nodes) - 1) else 2)
    return {n for n, c in arms.items() if c >= 3}


def _lot_entries(aisles: list, loc: dict, polys: list, streets: set, service: list, excl_access: frozenset, crossings: set = frozenset()) -> tuple[dict, dict]:
    """Einfahrten auf Parkplätze (polys: deren Flächen, lon/lat) über Fahrgassen, die _parking_entries nicht nimmt: OSM-Weg → Wege ab der Straße (streets: Knoten) bis auf den
    Platz, weit genug für eine Einmündung; dazu die Lage neuer Knoten dort. Von zwei Enden an Straßen bekommt das mit dem längeren Weg bis zum Platz die
    Einmündung, dort ist mehr Raum. Das andere reicht dicht neben einer Kreuzung (crossings: Knoten) nur bis an den Bordstein (service=parking_kerb). Führt schon ein anderer Service-Weg der Karte (service: Knoten) neben dem Platz her, braucht er keine. Über weitere Fahrgassen
    geht es von einer Einfahrt auf den nächsten Platz. Nicht gesperrte zählen nur an einer Straße, die kein Service-Weg ist."""
    from array import array as _arr
    from shapely.geometry import LineString, Point, Polygon
    from shapely.ops import unary_union
    lat0 = next(iter(loc.values()))[1]
    mx, mz = 111320.0 * np.cos(np.radians(lat0)), 110540.0

    def metres(ll):
        return [(p[0] * mx, p[1] * mz) for p in ll]
    ways = [LineString(metres(ll)) for s in service if len(ll := [loc[n] for n in s if n in loc]) > 1]
    lots = []
    for p in polys:
        g = Polygon(metres(p)).buffer(0)
        near = g.buffer(CAR_PARK_LANE_M)
        if not g.is_empty and not any(w.intersects(near) and w.intersection(near).length >= CAR_PARK_LANE_LEAST for w in ways):
            lots.append(g)
    spots: dict = {}
    yard = {n for s in service for n in s}

    def entry(nodes, own):
        """(Weg bis zum Platz in m, Knoten)"""
        if nodes[0] not in streets:
            return None
        line = LineString(metres([loc[n] for n in nodes]))
        ground = own.intersection(line)
        if ground.is_empty:
            return None
        parts = [line.project(Point(c)) for g in getattr(ground, "geoms", [ground]) for c in g.coords]
        enter = min(parts)
        if not 1.0 <= enter <= LOT_ENTRY_MAX_M:
            return None
        end, keep, run = max(enter + LOT_ENTRY_IN_M, PARKING_ENTRY_ARM_M), [nodes[0]], 0.0
        for a, b in zip(nodes, nodes[1:]):
            step = float(np.hypot((loc[b][0] - loc[a][0]) * mx, (loc[b][1] - loc[a][1]) * mz)) or 1e-3
            if run + step >= end - 1.0:
                f = min((end - run) / step, 1.0)
                if f < 1.0 or b in streets:
                    q = max(min(f, 1 - 1.0 / step), 0.1 * f)
                    new = LOT_ENTRY_NODE - len(spots)
                    spots[new] = (loc[a][0] + (loc[b][0] - loc[a][0]) * q, loc[a][1] + (loc[b][1] - loc[a][1]) * q)
                    b = new
                return enter, keep + [b]
            keep.append(b)
            run += step
        return enter, keep if keep[-1] not in streets else None

    def at(n):
        return spots.get(n) or loc[n]

    def span(nodes):
        return LineString(metres([at(n) for n in nodes])).length

    def near(n):
        p = Point(metres([loc[n]])[0])
        return any(c != n and c in loc and p.distance(Point(metres([loc[c]])[0])) <= LOT_KERB_M for c in crossings)

    out, todo = {}, []
    for w in aisles:
        line = LineString(metres([loc[n] for n in w.nodes]))
        own = [g for g in lots if g.intersection(line).length >= 0.5 * line.length]
        if own:
            todo.append((w, unary_union(own)))
    while True:
        found = {}
        for w, own in todo:
            closed = w.tags.get("access") in excl_access
            both = [k for nodes in (list(w.nodes), list(w.nodes)[::-1]) if (closed or nodes[0] not in yard) and (k := entry(nodes, own)) is not None and k[1]]
            if both:
                tags = {k: v for k, v in w.tags.items() if k != "service"} | {"parking_entry": "yes", "service": "parking_entry"}
                both.sort(key=lambda k: -k[0])
                found[w.id] = [Way(id=w.id, nodes=_arr("q", both[0][1]), tags=tags)]
                # das andere Ende: dicht neben einer Kreuzung nur bis an den Bordstein, sonst eine zweite Einfahrt
                if len(both) == 2 and sum(span(k[1]) for k in both) < span(list(w.nodes)):
                    found[w.id].append(Way(id=w.id, nodes=_arr("q", both[1][1]), tags=tags | ({"service": "parking_kerb"} if near(both[1][1][0]) else {})))
        if not found:
            break
        out |= found
        todo = [(w, own) for w, own in todo if w.id not in found]
        streets = {n for v in found.values() for w in v for n in w.nodes}
    used = {n for v in out.values() for w in v for n in w.nodes}
    return out, {n: p for n, p in spots.items() if n in used}


CAR_PARK_LANE_M, CAR_PARK_LANE_LEAST = 5.0, 10.0     # so nah am Parkplatz und dort so lang ist eine Fahrgasse „daneben“
# Parkbuchten längs einer Straße (parking=street_side …): so nah (m) an der Mitte irgendeiner Straße der Karte
STREET_PARKING, STREET_PARKING_M = frozenset({"street_side", "on_kerb", "half_on_kerb", "layby"}), 7.0


def _car_parks(input_path: str, projector, scale_h: float, companies: list[dict],
               entries: frozenset | set = frozenset(), grounds: list = (), drawn: set | None = None, lanes: list = (),
               streets: list = (), joints: frozenset | set = frozenset()) -> list[dict]:
    """Ebenerdige Parkplätze, die zu mindestens CAR_PARK_ON_COMPANY auf einer angebundenen Firmenfläche liegen, als
    Umriss [x, z] (z = Süden) mit surface/access und der Firmenfläche (company: deren OSM-Weg) – der Writer legt dort
    den Untergrund nach surface an und setzt Stellplatz-Markierungen. Dazu Parkplätze ohne Firmenfläche (ohne
    company), in die eine Parkplatzeinfahrt der Karte führt (entries: OSM-Wege der Fahrgassen) oder die in einem in
    Grundstücke geteilten Gewerbegebiet liegen (grounds: dessen Umriss [x, z]). Ohne surface am Parkplatz gilt die
    seiner Fahrgassen. Fahrgassen (aisles) sind auch gewöhnliche Service-Wege auf dem Platz, die keine Straße der Karte sind
    (drawn: deren OSM-Wege; None = nur service=parking_aisle). Ebenso Parkplätze, neben denen eine sichtbare Fahrgasse der Karte
    herführt (lanes: Linien [x, z]), ohne auf ihnen zu liegen: Stellplätze längs der Gasse sind oft als eigene Streifen erfasst. Parkbuchten
    (STREET_PARKING) stehen auch neben jeder anderen Straße der Karte (streets), und ein Parkplatz, dessen Fahrgasse an einer
    Straße der Karte beginnt (joints: deren OSM-Knoten), gehört dazu, auch wenn das keine Einfahrt im Sinn von entries ist – etwa weil die
    Gasse privat ist –, ebenso der nächste, auf den man über seine Fahrgassen kommt."""
    if not companies and not entries and not lanes and not streets and not joints:
        return []
    from shapely.geometry import Polygon
    from shapely.validation import make_valid

    def poly(pts):
        g = Polygon(pts)
        return g if g.is_valid else make_valid(g)

    sites = [(c["osm_way"], poly(c["points"])) for c in companies if len(c["points"]) >= 4]
    grounds = [poly(p) for p in grounds]
    raw = read_car_parks(input_path)
    if not raw or not sites and not entries and not lanes and not streets and not joints:
        return []
    # Fahrgassen (service=parking_aisle) – der Writer setzt beiderseits Stellplatz-Reihen
    aisle_ways = [w for w in read_ways(input_path, frozenset({"service"}), frozenset(), frozenset())
                  if w.tags.get("service") == "parking_aisle" or drawn is not None and w.tags.get("service") is None and w.id not in drawn]
    loc = read_node_locations(input_path, {n for _, refs, _ in raw for n in refs} | {n for w in aisle_ways for n in w.nodes})
    aisle_lines = []
    for w in aisle_ways:
        ll = [loc[n] for n in w.nodes if n in loc]
        if len(ll) < 2:
            continue
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        aisle_lines.append((w, [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]))
    from shapely.geometry import LineString
    lanes, streets = ([LineString(a) for a in q if len(a) > 1] for q in (lanes, streets))
    lots = []
    for wid, refs, tags in raw:
        ll = [loc[n] for n in refs if n in loc]
        if len(ll) < 4:
            continue
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        pts = [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]
        g = poly(pts)
        if g.is_empty or g.area < 1:
            continue
        own = []
        for w, a in aisle_lines:
            ls = LineString(a)
            if ls.length > 0 and ls.intersection(g).length >= 0.5 * ls.length:
                own.append((w, a))
        lots.append((wid, tags, pts, g, own))
    # über die Fahrgassen eines Platzes an der Straße kommt man auf den nächsten
    joints, before = set(joints), -1
    while before != len(joints):
        before = len(joints)
        for *_, own in lots:
            aisles = [w for w, _ in own if w.tags.get("service") == "parking_aisle"]
            if any(w.nodes[0] in joints or w.nodes[-1] in joints for w in aisles):
                joints.update(n for w in aisles for n in w.nodes)
    out = []
    for wid, tags, pts, g, own in lots:
        best, share = None, 0.0
        for cid, sp in sites:
            if not sp.intersects(g):
                continue
            f = sp.intersection(g).area / g.area
            if f > share:
                best, share = cid, f
        if best is None or share < CAR_PARK_ON_COMPANY:
            best = None
            if not any(w.id in entries or w.nodes[0] in joints or w.nodes[-1] in joints for w, _ in own) \
                    and not any(sp.intersection(g).area >= CAR_PARK_ON_COMPANY * g.area for sp in grounds):
                beside = [(CAR_PARK_LANE_M, lanes)] + ([(STREET_PARKING_M, streets)] if tags.get("parking") in STREET_PARKING else [])
                if not any(ls.intersects(near) and ls.intersection(near).length >= CAR_PARK_LANE_LEAST
                           for m, lines in beside for near in (g.buffer(m),) for ls in lines):
                    continue
        entry = {"osm_way": wid} | ({"company": best} if best is not None else {}) | {"points": pts} \
            | {k: v for k, v in tags.items() if k in ("surface", "access") or k == "parking" and v in STREET_PARKING}
        surfaces = {w.tags["surface"] for w, _ in own if w.tags.get("surface") and w.tags.get("service") == "parking_aisle"}
        if "surface" not in entry and len(surfaces) == 1:
            entry["surface"] = surfaces.pop()
        if own:
            entry["aisles"] = [a for _, a in own]
        out.append(entry)
    log.info("%d Parkplätze auf Firmenflächen oder mit eigener Einfahrt", len(out))
    return out


REST_LOT_SHARE = 0.5         # Anteil der Parkplatzfläche auf dem Rastplatz
REST_LOT_REACH_M = 10.0      # so weit (m) darf ein Parkplatz über den Umriss hinausragen
REST_FURNITURE_REACH_M = 5.0


def _rest_areas(input_path: str, projector, scale_h: float, bbox=None) -> list[dict]:
    """Rastplätze (highway=rest_area) als Umriss [x, z] (z = Süden) mit ihren ebenerdigen Parkplätzen (parking: Umriss,
    hgv, capacity, surface) und Möbeln (furniture: picnic_table, bench) – der Writer legt dort Stellplätze für Lkw und
    Pkw an und stellt Tische und Bänke auf. Rastplätze ohne Parkplatz bleiben weg."""
    raw, lots, furniture = read_rest_areas(input_path)
    if not raw:
        return []
    from shapely.geometry import Point, Polygon
    from shapely.validation import make_valid
    loc = read_node_locations(input_path, {n for _, refs, _ in raw + lots for n in refs})

    def game(ll):
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        return [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]

    def poly(pts):
        g = Polygon(pts)
        return g if g.is_valid else make_valid(g)

    def outline(refs):
        ll = [loc[n] for n in refs if n in loc]
        return game(ll) if len(ll) >= 4 else None

    shapes = [(wid, pts, tags) for wid, refs, tags in lots if (pts := outline(refs))]
    out = []
    for wid, refs, tags in raw:
        ll = [loc[n] for n in refs if n in loc]
        if len(ll) < 4 or bbox is not None and not any(bbox[0] <= lon <= bbox[2] and bbox[1] <= lat <= bbox[3]
                                                       for lon, lat in ll):
            continue
        pts = game(ll)
        site = poly(pts)
        wide = site.buffer(REST_LOT_REACH_M / scale_h)
        parking = []
        for lid, lp, lt in shapes:
            g = poly(lp)
            if g.area < 1 / scale_h ** 2 or not g.intersects(wide) or g.intersection(wide).area < REST_LOT_SHARE * g.area:
                continue
            parking.append({"osm_way": lid, "points": lp} | {k.replace(":", "_"): v for k, v in lt.items()})
        if not parking:
            continue
        near = site.buffer(REST_FURNITURE_REACH_M / scale_h)
        items = [{"osm_node": nid, "kind": kind, "position": p} for (nid, kind, _), p in
                 zip(furniture, game([f[2] for f in furniture]) if furniture else []) if near.contains(Point(p))]
        out.append({"osm_way": wid} | ({"name": tags["name"]} if "name" in tags else {})
                   | {"points": pts, "parking": parking, "furniture": items})
    log.info("%d Rastplätze mit %d Parkplätzen, %d Tische und Bänke", len(out), sum(len(r["parking"]) for r in out),
             sum(len(r["furniture"]) for r in out))
    return out


FOOT_CLASSES = frozenset({"footway", "path", "cycleway", "bridleway", "pedestrian", "steps"})


#: So lang (Echtmeter) ist eine Zufahrt mindestens, die weiter als visible_driveway_m entfernt noch zählt
FAR_DRIVEWAY_MIN_M = 40.0


def _driveways(input_path: str, projector, scale_h: float, roads: list[dict], near_m: float, far_m: float = 0.0) -> list[dict]:
    """Grundstückszufahrten (highway=service, service=driveway) höchstens near_m Spielmeter neben einer befahrbaren
    Straße der Karte, als Linie [x, z] mit surface. Wege, die schon Straße der Karte sind (L5), Flächen (area=yes),
    Brücken und Tunnel bleiben weg. Bis far_m kommen lange dazu (FAR_DRIVEWAY_MIN_M), die an einer Straße der Karte beginnen
    oder enden, auch an einem Sichtstück. Ob man sie sieht, prüft der Writer (dort liegen die Straßen endgültig)."""
    if near_m <= 0:
        return []
    from shapely import STRtree
    from shapely.geometry import LineString, Point
    used = {i for r in roads for run in r["runs"] for i in run["osm_ways"]}
    lines = [LineString([(p[0], p[2]) for p in r["points"]]) for r in roads
             if len(r["points"]) >= 2 and r["runs"][0]["role"] != "visible"
             and r["runs"][0]["highway"] != "railway" and r["runs"][0]["highway"] not in FOOT_CLASSES]
    if not lines:
        return []
    tree = STRtree(lines)
    shown = STRtree([LineString([(p[0], p[2]) for p in r["points"]]) for r in roads
                     if len(r["points"]) >= 2 and r["runs"][0]["highway"] != "railway" and r["runs"][0]["highway"] not in FOOT_CLASSES])

    def far(ls):
        return ls.length * scale_h >= FAR_DRIVEWAY_MIN_M and len(tree.query(ls, predicate="dwithin", distance=far_m)) > 0 \
            and any(len(shown.query(Point(p), predicate="dwithin", distance=1.0)) for p in (ls.coords[0], ls.coords[-1]))

    ways = [w for w in read_ways(input_path, frozenset({"service"}), frozenset(), frozenset())
            if w.tags.get("service") == "driveway" and w.id not in used
            and w.tags.get("bridge", "no") == "no" and w.tags.get("tunnel", "no") == "no"]
    loc = read_node_locations(input_path, {n for w in ways for n in w.nodes})
    out = []
    for w in ways:
        ll = [loc[n] for n in w.nodes if n in loc]
        if len(ll) < 2:
            continue
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        pts = [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]
        ls = LineString(pts)
        if ls.length < 1:
            continue
        near = len(tree.query(ls, predicate="dwithin", distance=near_m)) > 0
        if not near and not far(ls):
            continue
        out.append({"osm_way": w.id, "points": pts}
                   | ({"surface": w.tags["surface"]} if w.tags.get("surface") else {}) | ({} if near else {"far": True}))
    log.info("%d Grundstückszufahrten nahe der Strecke (von %d)", len(out), len(ways))
    return out


PARKING_ENTRY_MAX_M = 60.0
PARKING_ENTRY_ARM_M = 28.0
PARKING_ENTRY_MIN_M = 5.0
PARKING_ENTRY_ANGLE = 45.0


def _entry_rest(way, drawn: set):
    """Parkplatzeinfahrt (_parking_entries) ohne ihren Anfang, den andere Wege schon zeichnen (drawn: deren Knotenpaare); None, wenn nichts bleibt."""
    if way.tags.get("parking_entry") != "yes":
        return way
    k = 0
    while k + 1 < len(way.nodes) and frozenset(way.nodes[k:k + 2]) in drawn:
        k += 1
    return way if k == 0 else Way(id=way.id, nodes=way.nodes[k:], tags=way.tags) if k + 1 < len(way.nodes) else None


def _parking_entries(input_path: str, ways: list, excl_access: frozenset) -> list:
    """Anfangsstücke von Parkplatzgassen an Straßen der Auswahl (siehe build)."""
    from array import array as _arr
    from shapely import affinity
    from shapely.geometry import Point, Polygon
    aisles = [w for w in read_ways(input_path, frozenset({"service"}), excl_access, frozenset())
              if w.tags.get("service") == "parking_aisle"]
    if not aisles:
        return []
    road_nodes = {n for w in ways for n in w.nodes}
    street_nodes = {n for w in ways if w.tags.get("highway") != "track" for n in w.nodes}
    cand = [w for w in aisles if w.nodes[0] in road_nodes or w.nodes[-1] in road_nodes]
    # Zufahrt aus einer Einfahrt (service=driveway) und der Gasse an ihrem Ende: zusammen eine Einfahrt
    # (nicht, wenn sie dort als Zufahrt eines Betriebs weitergeht)
    joined = []
    service = [w for w in read_ways(input_path, frozenset({"service"}), excl_access, frozenset()) if w.tags.get("service") != "parking_aisle"]
    met: dict = {}
    for d in service:
        for n in set(d.nodes):
            met[n] = met.get(n, 0) + 1
    for d in service:
        if d.tags.get("service") != "driveway":
            continue
        for nodes in (list(d.nodes), list(d.nodes)[::-1]):
            if nodes[0] in street_nodes and nodes[-1] not in road_nodes and met[nodes[-1]] == 1:
                joined += [Way(id=a.id, nodes=_arr("q", nodes + more[1:]), tags=a.tags) for a in aisles
                           for more in (list(a.nodes), list(a.nodes)[::-1]) if more[0] == nodes[-1] and more[-1] not in road_nodes]
    cand += joined
    # Eine Gasse, die in OSM an ihrem freien Ende als eigener Weg weitergeht (etwa eine Brücke über den Graben vor dem Parkplatz): die Stücke
    # [(Weg, Knoten ab der Straße)] bis zur nächsten Verzweigung
    at: dict = {}
    for a in aisles:
        for n in set(a.nodes):
            at.setdefault(n, []).append(a)
    chains: list = []
    for w in cand[:len(cand) - len(joined)]:
        for nodes in (list(w.nodes), list(w.nodes)[::-1]):
            if nodes[0] not in street_nodes:
                continue
            chain = [(w, nodes)]
            while (n := chain[-1][1][-1]) not in road_nodes and n not in met and len(at[n]) == 2:
                nxt = next(a for a in at[n] if a is not chain[-1][0])
                if n not in (nxt.nodes[0], nxt.nodes[-1]) or any(nxt is a for a, _ in chain):
                    break
                chain.append((nxt, list(nxt.nodes) if nxt.nodes[0] == n else list(nxt.nodes)[::-1]))
            if len(chain) > 1:
                chains.append(chain)
    if not cand:
        return []
    parks = read_car_parks(input_path)
    ends = {n for w in cand for n in (w.nodes[0], w.nodes[-1])}
    beside: dict = {}               # Nachbarknoten auf den Straßen an den Enden der Gassen
    for w in ways:
        for a, b in zip(w.nodes, w.nodes[1:]):
            if a in ends:
                beside.setdefault(a, set()).add(b)
            if b in ends:
                beside.setdefault(b, set()).add(a)
    loc = read_node_locations(input_path, {n for w in cand for n in w.nodes} | {n for c in chains for _, nodes in c for n in nodes}
                              | {n for _, refs, _ in parks for n in refs}
                              | {n for v in beside.values() for n in v})
    polys = []
    for _, refs, _ in parks:
        ll = [loc[n] for n in refs if n in loc]
        if len(ll) >= 4:
            g = Polygon(ll)
            if g.is_valid:
                polys.append(g)
    lat0 = next(iter(loc.values()))[1]
    mx, mz = 111320.0 * np.cos(np.radians(lat0)), 110540.0
    def dist(a, b):
        return float(np.hypot((a[0] - b[0]) * mx, (a[1] - b[1]) * mz))
    def entry(nodes, polys=polys):
        """Knoten des Einfahrtsstücks ab nodes[0] oder None, wenn es keine Einfahrt ist."""
        keep, length, inside = [nodes[0]], 0.0, False
        for a, b in zip(nodes, nodes[1:]):
            length += dist(loc[a], loc[b])
            keep.append(b)
            if b in road_nodes:
                inside = inside or any(g.contains(Point(loc[b])) for g in polys)
                break
            inside = inside or any(g.contains(Point(loc[b])) for g in polys)
            # bis in den Parkplatz und lang genug für eine Einmündung (Arm des Kreuzungs-Prefabs)
            if inside and length >= PARKING_ENTRY_ARM_M or length >= PARKING_ENTRY_MAX_M:
                break
        # nur echte Einfahrten: endet auf einer Parkplatzfläche, die Einmündung selbst liegt nicht auf ihr
        if not inside or length < PARKING_ENTRY_MIN_M or any(g.contains(Point(loc[nodes[0]])) for g in polys):
            return None
        return keep

    def sharp(nodes):
        """Zweigt das Einfahrtsstück unter weniger als PARKING_ENTRY_ANGLE von der Straße ab?"""
        def way(a, b):
            v = np.array([(loc[b][0] - loc[a][0]) * mx, (loc[b][1] - loc[a][1]) * mz])
            return v / (np.hypot(*v) or 1)
        own, limit = way(nodes[0], nodes[1]), np.cos(np.radians(PARKING_ENTRY_ANGLE))
        return any(float(own @ way(nodes[0], n)) > limit for n in beside.get(nodes[0], ()) if n != nodes[1])

    out = []
    # bei diesen reicht es, wenn der Parkplatz neben der Gasse liegt; je Einfahrt die kürzeste
    wide = [affinity.scale(affinity.scale(g, mx, mz, origin=(0, 0)).buffer(CAR_PARK_LANE_M), 1 / mx, 1 / mz, origin=(0, 0)) for g in polys] if joined else []
    short: dict = {}
    for w in joined:
        if all(n in loc for n in w.nodes) and (k := entry(list(w.nodes), wide)) is not None:
            length = sum(dist(loc[a], loc[b]) for a, b in zip(k, k[1:]))
            if k[0] not in short or length < short[k[0]][0]:
                short[k[0]] = (length, k, w)
    for _, k, w in short.values():
        out.append(Way(id=w.id, nodes=_arr("q", k), tags={a: v for a, v in w.tags.items() if a != "service"} | {"parking_entry": "yes", "service": "parking_entry"}))
        log.info("Einfahrt über service=driveway: Gasse %d ab Knoten %d", w.id, k[0])
    for w in cand:
        if w in joined or any(n not in loc for n in w.nodes):
            continue
        # beide Enden können an einer Straße liegen: Jedes, das von außen in den Parkplatz führt, ist eine Einfahrt. Von zweien zählt
        # die an einem Feldweg nicht (der Weg hinter dem Parkplatz)
        both = [k for nodes in (list(w.nodes), list(w.nodes)[::-1]) if nodes[0] in road_nodes if (k := entry(nodes)) is not None]
        if len(both) == 2:
            both = [k for k in both if k[0] in street_nodes] or both[:1]
        # und eine spitz abzweigende auch nicht: Im Kreuzungs-Prefab würde sonst die Straße selbst zum Seitenarm
        if len(both) == 2:
            both = [k for k in both if not sharp(k)] or both[:1]
        if len(both) == 2 and set(both[0]) & set(both[1]):
            both = [list(w.nodes)] if len(both[0]) + len(both[1]) > len(w.nodes) else both       # sie treffen sich: die ganze Gasse
        tags = {k: v for k, v in w.tags.items() if k not in ("service",)} | {"parking_entry": "yes", "service": "parking_entry"}
        out += [Way(id=w.id, nodes=_arr("q", keep), tags=tags) for keep in both]
    # allein führt das erste Stück nicht auf den Parkplatz, mit den folgenden schon
    done = {w.nodes[0] for w in out}
    for chain in chains:
        nodes = chain[0][1] + [n for _, more in chain[1:] for n in more[1:]]
        if nodes[0] in done or any(n not in loc for n in nodes) or (keep := entry(nodes)) is None:
            continue
        done.add(nodes[0])
        i = 0
        for w, part in chain:
            if len(part := keep[i:i + len(part)]) > 1:
                out.append(Way(id=w.id, nodes=_arr("q", part), tags={k: v for k, v in w.tags.items() if k != "service"} | {"parking_entry": "yes", "service": "parking_entry"}))
            i += len(part) - 1
        log.info("Einfahrt über mehrere Wege: Gasse %d ab Knoten %d", chain[-1][0].id, nodes[0])
    log.info("%d Parkplatzeinfahrten (Anfang von Parkplatzgassen an Straßen)", len(out))
    return out


def _areas(input_path: str, projector, scale_h: float, bbox) -> list[dict]:
    """area:highway-Flächen (nur zur Lageprüfung) und Tankstellen/Rastanlagen in Spielkoordinaten [x, z] (z = Süden)."""
    raw = read_areas(input_path)
    if not raw:
        return _stations(input_path, projector, scale_h, bbox)
    loc = read_node_locations(input_path, {n for _, _, refs in raw for n in refs})
    out = []
    for wid, kind, refs in raw:
        ll = [loc[n] for n in refs if n in loc]
        if len(ll) < 4:
            continue
        if bbox is not None and not any(bbox[0] <= lon <= bbox[2] and bbox[1] <= lat <= bbox[3] for lon, lat in ll):
            continue
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        out.append({"osm_way": wid, "kind": kind,
                    "points": [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]})
    return out + _stations(input_path, projector, scale_h, bbox)


def _stations(input_path: str, projector, scale_h: float, bbox) -> list[dict]:
    """Tankstellen und Rastanlagen als Umriss [x, z] (Art fuel/services/rest_area); ein Knoten wird
    zum Quadrat von 10 m. Der Writer setzt dort Tankstellen-Prefabs. Ampeln (traffic_signals) als
    ein Punkt: Der Writer regelt Kreuzungen daneben mit Ampeln; Fußgängerampeln (pedestrian_signals) nur,
    wenn mehrere an derselben Kreuzung stehen."""
    raw = read_stations(input_path)
    if not raw:
        return []
    loc = read_node_locations(input_path, {n for _, _, refs in raw for n in refs})
    out = []
    for sid, kind, refs in raw:
        ll = [loc[n] for n in refs if n in loc]
        if not ll or (len(refs) > 1 and len(ll) < 4):
            continue
        if bbox is not None and not any(bbox[0] <= lon <= bbox[2] and bbox[1] <= lat <= bbox[3] for lon, lat in ll):
            continue
        xy = projector.forward(np.array([p[0] for p in ll]), np.array([p[1] for p in ll])) / scale_h
        pts = [[round(float(x), 2), round(float(-y), 2)] for x, y in xy]
        if kind in ("parking", "parking_hgv") and len(pts) == 1:   # Parkplatz nur als Fläche
            continue
        if len(pts) == 1 and kind not in ("traffic_signals", "pedestrian_signals", "zebra_crossing", "marked_crossing"):   # Ampel bleibt ein Punkt
            (x, z), = pts
            pts = [[x - 5, z - 5], [x + 5, z - 5], [x + 5, z + 5], [x - 5, z + 5], [x - 5, z - 5]]
        out.append({"osm_way": int(sid[1:]) if sid[0] == "w" else -int(sid[1:]), "kind": kind, "points": pts})
    return out


def _shared_cuts(pieces) -> frozenset:
    """Berechnete Endpunkte (negative ID), an denen zwei Stücke aneinanderstoßen: dort geht eine befahrbare Straße als
    Sichtstück weiter (network._sight_border) – ein Knoten, kein offenes Ende."""
    n = Counter(int(p.dense.node_ids[i]) for p in pieces for i, cut in ((0, p.start_cut), (-1, p.end_cut)) if not cut)
    return frozenset(k for k, v in n.items() if v >= 2 and k < 0 and k != NO_NODE)


def _end_info(p, at_start: bool, shared=frozenset()) -> dict:
    nid = int(p.dense.node_ids[0 if at_start else -1])
    cut = p.start_cut if at_start else p.end_cut
    if cut or nid == NO_NODE or nid < 0 and nid not in shared:   # < 0: berechneter Endpunkt einer Verlängerung
        return {"kind": "cut"}
    return {"kind": "node", "osm_node": nid}


def _road_dict(p, shared=frozenset()) -> dict:
    r = p.result
    pts = np.round(r.points, 3)
    seg = np.linalg.norm(np.diff(r.points, axis=0), axis=1)
    return {
        "id": p.key,
        "chain": p.chain.id,
        "piece": p.index,
        "role": p.chain.role,
        "closed": bool(p.chain.closed and not p.start_cut and not p.end_cut),
        "start": _end_info(p, True, shared),
        "end": _end_info(p, False, shared),
        "length_m": round(float(seg.sum()), 2),
        "points": pts.tolist(),
        "runs": r.runs,
    }


# Unterführungen, die OSM als Tunnel der unteren Straße erfasst
IMPLICIT_MAX_TUNNEL_M = UNDERPASS_MAX_TUNNEL_M    # längere Tunnel liegen unter einem Berg – keine Unterführung
IMPLICIT_MAX_CLEAR_M = 15.0
IMPLICIT_HALF_M = 4.0           # halbe Breite der unteren Straße (etwa)
IMPLICIT_SHOULDER_M = 1.5       # flach neben ihr (wie Underpasses.Shoulder im Writer)
IMPLICIT_SLOPE = 0.67           # Böschung unter der Brücke bis an die Brückenenden (1 : 1,5)
IMPLICIT_MAX_HALF_M = 25.0


# Klassen, auf denen ein Lkw weiterfahren könnte: endet eine Kartenstraße an einem Knoten, an dem
# eine solche Straße in OSM weitergeht (oder am Kartenrand), führt sie im Spiel ins Nichts
DRIVABLE = frozenset({"motorway", "motorway_link", "trunk", "trunk_link", "primary", "primary_link",
                      "secondary", "secondary_link", "tertiary", "tertiary_link", "unclassified",
                      "residential", "living_street", "service", "road"})


def mark_open_ends(roads: list[dict], input_path: str, excl_access=frozenset(), excl_service=frozenset()) -> int:
    """Setzt end["open"] = True an Straßenenden, die in OSM auf befahrbaren Wegen weitergehen,
    die nicht in der Karte sind (Stufengrenze), und an abgeschnittenen Enden (Kartenrand)."""
    ends: dict[int, list[dict]] = {}
    in_map: dict[int, set] = {}
    for r in roads:
        ways = {w for run in r["runs"] for w in run.get("osm_ways", [])}
        for key in ("start", "end"):
            e = r[key]
            if e.get("kind") == "node":
                ends.setdefault(e["osm_node"], []).append(e)
                in_map.setdefault(e["osm_node"], set()).update(ways)
    drive_ways: dict[int, set] = {}
    if ends:
        for w in read_ways(input_path, DRIVABLE, excl_access, excl_service):
            for n in w.nodes:
                if n in ends:
                    drive_ways.setdefault(n, set()).add(w.id)
    all_map = {w for r in roads for run in r["runs"] for w in run.get("osm_ways", [])}
    count = 0
    for r in roads:
        drivable = any(run["highway"] in DRIVABLE for run in r["runs"])
        for key in ("start", "end"):
            e = r[key]
            if not drivable:
                continue
            if e.get("kind") == "cut" or (e.get("kind") == "node" and drive_ways.get(e["osm_node"], set()) - all_map):
                e["open"] = True
                count += 1
    return count


def implicit_bridges(roads: list[dict]) -> int:
    """Unterführungen, die OSM als kurzen Tunnel der unteren Straße erfasst (die obere ist dort
    keine Brücke): Die obere Straße wird über dem Tunnel zur Brücke (Punkte eingefügt, Lauf
    geteilt, bridge=True) – so baut der Writer darunter eine offene Unterführung wie unter jeder
    Brücke über eine Straße. Sonst lief die untere Straße in den Damm, das Gelände lag bis zu 3 m
    über ihr. Die Brücke reicht beiderseits so weit, dass die Böschung (1 : 1,5) vom Brückenende bis
    neben die untere Straße Platz hat; deren Tunnelabschnitt wird ein normaler Abschnitt (offen,
    mit Straßengelände). Nur Tunnel bis IMPLICIT_MAX_TUNNEL_M mit 3 m bis IMPLICIT_MAX_CLEAR_M
    Höhenabstand.
    Gibt die Zahl der neuen Brückenabschnitte zurück."""
    low = []
    for r in roads:
        P = np.asarray(r["points"], float)
        for run in r["runs"]:
            if not run["tunnel"]:
                continue
            Q = P[run["from"]:run["to"] + 1]
            if float(np.hypot(*np.diff(Q[:, [0, 2]], axis=0).T).sum()) > IMPLICIT_MAX_TUNNEL_M:
                continue
            for i in range(run["from"], run["to"]):
                low.append((r["id"], P[i], P[i + 1], run))
    if not low:
        return 0
    opened: list[dict] = []
    added = 0
    for r in roads:
        P = np.asarray(r["points"], float)
        cum = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(P[:, [0, 2]], axis=0).T))])
        seg_run = [None] * (len(P) - 1)
        for run in r["runs"]:
            for i in range(run["from"], run["to"]):
                seg_run[i] = run
        spans = []
        for i in range(len(P) - 1):
            run = seg_run[i]
            if run is None or run["bridge"] or run["tunnel"]:
                continue
            a, b = P[i][[0, 2]], P[i + 1][[0, 2]]
            for lid, c3, d3, lrun in low:
                if lid == r["id"]:
                    continue
                c, d = c3[[0, 2]], d3[[0, 2]]
                ab, cd = b - a, d - c
                den = ab[0] * cd[1] - ab[1] * cd[0]
                if abs(den) < 1e-9:
                    continue
                t = ((c[0] - a[0]) * cd[1] - (c[1] - a[1]) * cd[0]) / den
                u = ((c[0] - a[0]) * ab[1] - (c[1] - a[1]) * ab[0]) / den
                if not (0.0 < t < 1.0 and 0.0 < u < 1.0):
                    continue
                clear = (P[i][1] + t * (P[i + 1][1] - P[i][1])) - (c3[1] + u * (d3[1] - c3[1]))
                if not (3.0 <= clear <= IMPLICIT_MAX_CLEAR_M):
                    continue
                sin = max(0.3, abs(den) / (np.hypot(*ab) * np.hypot(*cd)))
                # Brücke so lang, dass die Böschung vom Brückenende bis neben die untere Straße passt
                half = min(IMPLICIT_HALF_M / sin + IMPLICIT_SHOULDER_M + clear / IMPLICIT_SLOPE, IMPLICIT_MAX_HALF_M)
                sc = cum[i] + t * (cum[i + 1] - cum[i])
                spans.append((max(sc - half, 0.0), min(sc + half, cum[-1])))
                opened.append(lrun)
        if not spans:
            continue
        spans.sort()
        merged = [list(spans[0])]
        for s0, s1 in spans[1:]:
            if s0 <= merged[-1][1]:
                merged[-1][1] = max(merged[-1][1], s1)
            else:
                merged.append([s0, s1])
        pts = [list(map(float, p)) for p in P]
        seg_attr = [dict(run) for run in seg_run]   # je Segment eine Kopie des Laufs
        for s0, s1 in merged:
            idx = []
            for s in (s0, s1):
                cum_now = np.concatenate([[0.0], np.cumsum([np.hypot(pts[k + 1][0] - pts[k][0], pts[k + 1][2] - pts[k][2])
                                                            for k in range(len(pts) - 1)])])
                k = int(np.searchsorted(cum_now, s, side="right") - 1)
                k = min(max(k, 0), len(pts) - 2)
                if s - cum_now[k] < 2.0:
                    idx.append(k)
                elif cum_now[k + 1] - s < 2.0:
                    idx.append(k + 1)
                else:
                    f = (s - cum_now[k]) / (cum_now[k + 1] - cum_now[k])
                    q = [pts[k][j] + f * (pts[k + 1][j] - pts[k][j]) for j in range(3)]
                    pts.insert(k + 1, q)
                    seg_attr.insert(k + 1, dict(seg_attr[k]))
                    idx.append(k + 1)
            i0, i1 = idx
            if i1 <= i0:
                continue
            for k in range(i0, i1):
                seg_attr[k] = dict(seg_attr[k], bridge=True, layer=max(int(seg_attr[k].get("layer") or 0), 1))
            added += 1
        runs = []
        for k, attr in enumerate(seg_attr):
            base = {key: v for key, v in attr.items() if key not in ("from", "to")}
            if runs and {key: v for key, v in runs[-1].items() if key not in ("from", "to")} == base:
                runs[-1]["to"] = k + 1
            else:
                runs.append(dict(base, **{"from": k, "to": k + 1}))
        r["points"] = [[round(v, 3) for v in p] for p in pts]
        r["runs"] = runs
    # die untere Straße liegt jetzt offen unter der Brücke: kein Tunnel mehr (Straßengelände wie sonst)
    for run in opened:
        run["tunnel"] = False
    if added:
        log.info("Unterführungen unter kurzen Tunneln: %d Brückenabschnitte über dem Tunnel", added)
    return added


def _heading(a, b) -> float:
    dx, dz = b[0] - a[0], b[2] - a[2]
    return round(math.degrees(math.atan2(dx, -dz)) % 360.0, 2)


def _junctions(pieces, shared=frozenset()) -> list[dict]:
    ends: dict[int, list] = {}
    pos: dict[int, list] = {}
    for p in pieces:
        pts = p.result.points
        for at_start in (True, False):
            info = _end_info(p, at_start, shared)
            if info["kind"] != "node":
                continue
            nid = info["osm_node"]
            if at_start:
                heading = _heading(pts[0], pts[1])
                position = pts[0]
            else:
                heading = _heading(pts[-1], pts[-2])
                position = pts[-1]
            ends.setdefault(nid, []).append({"road": p.key, "at": "start" if at_start else "end",
                                             "heading_deg": heading})
            pos.setdefault(nid, position)
    out = []
    for i, nid in enumerate(sorted(ends)):
        deg = len(ends[nid])
        kind = "junction" if deg >= 3 else ("dead_end" if deg == 1 else "through")
        out.append({"id": i, "osm_node": nid, "kind": kind, "degree": deg,
                    "position": np.round(pos[nid], 3).tolist(), "ends": ends[nid]})
    return out


def _stats(pieces, roads, junctions, profile: Profile, dropped: int) -> dict:
    pts_all = np.concatenate([p.result.points for p in pieces])
    seg_lengths = []
    km_by_role: dict[str, float] = {}
    km_by_highway: dict[str, float] = {}
    sectors = set()
    max_grade = 0.0
    split = 0
    for p, road in zip(pieces, roads):
        pts = p.result.points
        d = np.diff(pts, axis=0)
        lengths = np.linalg.norm(d, axis=1)
        seg_lengths.append(lengths)
        horiz = np.hypot(d[:, 0], d[:, 2])
        with np.errstate(divide="ignore", invalid="ignore"):
            grades = np.where(horiz > 0, np.abs(d[:, 1]) / horiz, 0.0)
        if len(grades):
            max_grade = max(max_grade, float(grades.max()))
        mids = (pts[:-1] + pts[1:]) / 2
        for mx, mz in zip(mids[:, 0], mids[:, 2]):
            sectors.add((math.floor(mx / SECTOR_SIZE), math.floor(mz / SECTOR_SIZE)))
        for run in road["runs"]:
            km = float(lengths[run["from"]:run["to"]].sum()) / 1000.0
            km_by_role[run["role"]] = km_by_role.get(run["role"], 0.0) + km
            km_by_highway[run["highway"]] = km_by_highway.get(run["highway"], 0.0) + km
        split += p.result.split_count
    seg = np.concatenate(seg_lengths)
    max_abs = float(np.abs(pts_all[:, [0, 2]]).max())
    jk: dict[str, int] = {}
    for j in junctions:
        jk[j["kind"]] = jk.get(j["kind"], 0) + 1
    return {
        "roads": len(roads),
        "road_items": int(len(seg)),
        "km_game_by_role": {k: round(v, 3) for k, v in sorted(km_by_role.items())},
        "km_game_by_highway": {k: round(v, 3) for k, v in sorted(km_by_highway.items())},
        "km_real_total": round(sum(km_by_role.values()) * profile.scale_h, 3),
        "segment_m": {"min": round(float(seg.min()), 3), "median": round(float(np.median(seg)), 3),
                      "max": round(float(seg.max()), 3)},
        "segments_split_for_max_length": split,
        "max_deviation_game_m": round(max(p.result.deviation for p in pieces), 3),
        "pieces_dropped_too_short": dropped,
        "junctions_by_kind": jk,
        "bounds_game": {
            "x": [round(float(pts_all[:, 0].min()), 2), round(float(pts_all[:, 0].max()), 2)],
            "y": [round(float(pts_all[:, 1].min()), 2), round(float(pts_all[:, 1].max()), 2)],
            "z": [round(float(pts_all[:, 2].min()), 2), round(float(pts_all[:, 2].max()), 2)],
        },
        "max_abs_horizontal_coordinate_m": round(max_abs, 2),
        "float32_resolution_at_max_m": float(np.spacing(np.float32(max_abs))),
        "sectors": len(sectors),
        "max_grade": round(max_grade, 4),
    }
