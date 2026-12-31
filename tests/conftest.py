# SPDX-License-Identifier: GPL-3.0-or-later
"""Hilfen für Tests: kleine OSM-Dateien aus Python-Beschreibungen erzeugen."""
from __future__ import annotations

import math
from pathlib import Path
from xml.sax.saxutils import quoteattr

import pytest

from osm2ets.config import load_profile


def write_osm(path: Path, nodes: dict, ways: list, relations: list = ()) -> Path:
    """nodes: {id: (lon, lat[, {tags}])}, ways: [(id, [node ids], {tags})],
    relations: [(id, [(Typ n/w/r, ref, Rolle)], {tags})]"""
    lines = ['<?xml version="1.0" encoding="UTF-8"?>', '<osm version="0.6" generator="osm2ets-tests">']
    for nid, val in sorted(nodes.items()):
        lon, lat = val[:2]
        tags = val[2] if len(val) > 2 else {}
        if not tags:
            lines.append(f'  <node id="{nid}" version="1" lat="{lat:.7f}" lon="{lon:.7f}"/>')
            continue
        lines.append(f'  <node id="{nid}" version="1" lat="{lat:.7f}" lon="{lon:.7f}">')
        lines.extend(f"    <tag k={quoteattr(k)} v={quoteattr(str(v))}/>" for k, v in tags.items())
        lines.append("  </node>")
    for wid, refs, tags in ways:
        lines.append(f'  <way id="{wid}" version="1">')
        lines.extend(f'    <nd ref="{r}"/>' for r in refs)
        lines.extend(f"    <tag k={quoteattr(k)} v={quoteattr(str(v))}/>" for k, v in tags.items())
        lines.append("  </way>")
    types = {"n": "node", "w": "way", "r": "relation"}
    for rid, members, tags in relations:
        lines.append(f'  <relation id="{rid}" version="1">')
        lines.extend(f'    <member type="{types[t]}" ref="{ref}" role="{role}"/>' for t, ref, role in members)
        lines.extend(f"    <tag k={quoteattr(k)} v={quoteattr(str(v))}/>" for k, v in tags.items())
        lines.append("  </relation>")
    lines.append("</osm>")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return path


LAT = 50.0
DX, DY = 1 / (111320.0 * math.cos(math.radians(LAT))), 1 / 111240.0   # Grad je Meter


def pt(x_m, y_m, lon0=11.5):
    """Punkt x_m nach Osten, y_m nach Norden (Echtmeter)."""
    return (lon0 + x_m * DX, LAT + y_m * DY)


def box(nodes, ways, wid, cx, cy, length, width, angle_deg=0.0, tags=None):
    """Rechteck (Echtmeter; Mitte cx/cy, Längsseite unter angle_deg gegen Osten) als geschlossener Weg, Knoten wid·10 …"""
    a = math.radians(angle_deg)
    u, n = (math.cos(a), math.sin(a)), (-math.sin(a), math.cos(a))
    ids = []
    for k, (fl, fw) in enumerate(((-1, -1), (1, -1), (1, 1), (-1, 1))):
        nodes[wid * 10 + k] = pt(cx + fl * length / 2 * u[0] + fw * width / 2 * n[0],
                                 cy + fl * length / 2 * u[1] + fw * width / 2 * n[1])
        ids.append(wid * 10 + k)
    ways.append((wid, ids + [ids[0]], tags or {}))


@pytest.fixture
def profile():
    return load_profile("de")
