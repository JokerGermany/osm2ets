# SPDX-License-Identifier: GPL-3.0-or-later
"""Multipolygone am Rand eines Ausschnitts: Relationen, deren Mitgliedswege nicht alle in der OSM-Datei stehen.

osmium setzt eine Fläche nur zusammen, wenn alle ihre Wege da sind. Ein Ausschnitt über die Karten-Schnittstelle
(Overpass „map“, JOSM) oder mit ``osmium extract`` ohne ``-s smart`` enthält zu einer Relation aber nur die Wege, die
einen Knoten im Ausschnitt haben – es fehlt eine Lichtung weit draußen, und der ganze Wald neben der Strecke
verschwindet. Hier zählt eine solche Fläche, soweit sie bekannt ist: jeder Außenring, der sich aus den vorhandenen
Wegen schließt, mit den vorhandenen Innenringen. Bleibt ein Außenring offen, fehlt er weiterhin (Meldung)."""
from __future__ import annotations

import logging
import os
from collections import namedtuple
from functools import lru_cache

import osmium

log = logging.getLogger(__name__)

Node = namedtuple("Node", "ref lon lat")


class PartialArea:
    """Verhält sich für die Flächenleser wie ``osmium.osm.Area``."""

    def __init__(self, rel_id: int, tags: dict, outers: list, inners: list):
        self._id, self.tags, self._outers, self._inners = rel_id, tags, outers, inners

    def from_way(self) -> bool:
        return False

    def orig_id(self) -> int:
        return self._id

    def outer_rings(self):
        return iter(self._outers)

    def inner_rings(self, outer):
        return iter(self._inners if len(self._outers) == 1 else [r for r in self._inners if _inside(r[0], outer)])


def _inside(p: Node, ring: list) -> bool:
    c = False
    for a, b in zip(ring, ring[1:]):
        if (a.lat > p.lat) != (b.lat > p.lat) and p.lon < (b.lon - a.lon) * (p.lat - a.lat) / (b.lat - a.lat) + a.lon:
            c = not c
    return c


def close_rings(ways: list[list[int]]) -> tuple[list[list[int]], int]:
    """Wege (Knoten-IDs) an gemeinsamen Endknoten zu Ringen verbinden: (geschlossene Ringe, Anzahl offen gebliebener)."""
    rings, rest, left = [], [list(w) for w in ways if len(w) >= 2], 0
    while rest:
        r = rest.pop(0)
        while r[0] != r[-1]:
            for k, w in enumerate(rest):
                if w[0] == r[-1]:
                    r = r + w[1:]
                elif w[-1] == r[-1]:
                    r = r + w[-2::-1]
                elif w[-1] == r[0]:
                    r = w[:-1] + r
                elif w[0] == r[0]:
                    r = w[:0:-1] + r
                else:
                    continue
                del rest[k]
                break
            else:
                break
        if r[0] == r[-1] and len(r) >= 4:
            rings.append(r)
        else:
            left += 1
    return rings, left


@lru_cache(maxsize=4)
def _partial(path: str, _stamp: tuple) -> tuple[PartialArea, ...]:
    rels = []
    for r in osmium.FileProcessor(path, osmium.osm.RELATION).with_filter(osmium.filter.TagFilter(("type", "multipolygon"))):
        rels.append((r.id, {t.k: t.v for t in r.tags}, [(m.ref, m.role) for m in r.members if m.type == "w"]))
    want = {ref for _, _, ms in rels for ref, _ in ms}
    if not want:
        return ()
    ways = {w.id: [n.ref for n in w.nodes]
            for w in osmium.FileProcessor(path, osmium.osm.WAY).with_filter(osmium.filter.IdFilter(want))}
    rels = [r for r in rels if any(ref not in ways for ref, _ in r[2])]
    if not rels:
        return ()
    ids = {n for _, _, ms in rels for ref, _ in ms for n in ways.get(ref, ())}
    loc = {n.id: Node(n.id, n.location.lon, n.location.lat)
           for n in osmium.FileProcessor(path, osmium.osm.NODE).with_filter(osmium.filter.IdFilter(ids)) if n.location.valid()}
    out, lost = [], []
    for rid, tags, ms in rels:
        def rings(roles):
            got, left = close_rings([ways[ref] for ref, role in ms if role in roles and ref in ways])
            ok = [[loc[n] for n in r] for r in got if all(n in loc for n in r)]
            return ok, left + len(got) - len(ok) + sum(ref not in ways for ref, role in ms if role in roles)
        outers, left = rings(("outer", ""))
        if left:
            lost.append(rid)
        if outers:
            out.append(PartialArea(rid, tags, outers, rings(("inner",))[0]))
    log.info("Multipolygone am Rand der Datei: %d unvollständig, %d davon aus den vorhandenen Ringen", len(rels), len(out))
    if lost:
        log.warning("Multipolygone am Rand der Datei: %d ohne vollständigen Außenring, dort fehlen Flächen (%s) – Ausschnitt mit "
                    "»osmium extract -s smart« holt sie ganz", len(lost), ", ".join(f"r{i}" for i in lost[:10]))
    return tuple(out)


def partial_areas(input_path: str) -> tuple[PartialArea, ...]:
    """Unvollständige Multipolygone der Datei mit mindestens einem geschlossenen Außenring."""
    st = os.stat(input_path)
    return _partial(str(input_path), (st.st_mtime_ns, st.st_size))


def read_areas(reader, input_path: str) -> None:
    """``reader.apply_file`` für Leser mit ``area()``, dazu die unvollständigen Multipolygone am Rand der Datei."""
    reader.apply_file(input_path, locations=True)
    for a in partial_areas(input_path):
        reader.area(a)
