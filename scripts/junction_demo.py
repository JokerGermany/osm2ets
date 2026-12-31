#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Own junctions for an area, without the rest of the generator: JSON for ``osm2ets-writer junctions`` and pictures.

    python scripts/junction_demo.py area.osm.pbf --out build/junctions [--center lon,lat] [--radius 700] [--picture lon,lat,metres ...]

Input: .osm/.osm.pbf, or an Overpass answer (.json, "out geom" for ways). Pictures need matplotlib.
"""
import argparse
import collections
import json
import math
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from osm2ets.junctions import Neighbours, build, find_junctions, read_roads      # noqa: E402

COLORS = {"asphalt": "#555a60", "shoulder": "#7b8087", "sidewalk": "#c9c2b4", "kerb": "#f2efe8"}


def read(path):
    """ways [(id, nodes, tags)], {node: (lon, lat)}, restrictions"""
    if path.suffix == ".json":
        e = json.loads(path.read_text(encoding="utf-8"))["elements"]
        ways = [w for w in e if w["type"] == "way" and "geometry" in w]
        return ([(w["id"], w["nodes"], w.get("tags", {})) for w in ways],
                {n: (g["lon"], g["lat"]) for w in ways for n, g in zip(w["nodes"], w["geometry"])},
                [r for r in e if r["type"] == "relation"])
    import osmium
    ways, ll, rel = [], {}, []

    class Reader(osmium.SimpleHandler):
        def way(self, w):
            if "highway" in w.tags:
                ways.append((w.id, [n.ref for n in w.nodes], dict(w.tags)))
                ll.update({n.ref: (n.lon, n.lat) for n in w.nodes if n.location.valid()})

        def relation(self, r):
            if r.tags.get("type") == "restriction":
                kind = {"n": "node", "w": "way", "r": "relation"}
                rel.append({"tags": dict(r.tags), "members": [{"type": kind[m.type], "ref": m.ref, "role": m.role} for m in r.members]})
    Reader().apply_file(str(path), locations=True)
    return ways, ll, rel


def picture(path, roads, junctions, prefabs, x, z, r, lanes=True):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib.collections import LineCollection, PolyCollection
    fig, ax = plt.subplots(figsize=(9, 9), facecolor="#8fa876")
    cut = collections.defaultdict(lambda: [0.0, 0.0])
    inner = {k for j, p in zip(junctions, prefabs) if p for k in j.inner}
    for j, p in zip(junctions, prefabs):
        for t, (k, s) in zip(j.cuts, j.arms) if p else ():
            cut[k][0 if s > 0 else 1] = t
    from osm2ets.junctions import _parts, _strip, piece
    for k, e in enumerate(roads):
        a, b = cut[k]
        if k not in inner and e.length - a - b > .5:
            for g in _parts(_strip(piece(e.line, a, e.length - b), e.half)):
                ax.fill(*np.array(g.exterior.coords).T, fc="#83888e", lw=0)
    for p in filter(None, prefabs):
        o = np.array(p["origin"])
        if np.abs(o - (x, z)).max() > r + 120:
            continue
        for name in sorted(p["meshes"], key=list(COLORS).index):
            m = p["meshes"][name]
            v = np.array(m["vertices"])[:, [0, 2]] + o
            ax.add_collection(PolyCollection(v[np.array(m["triangles"])], fc=COLORS[name], ec=COLORS[name], lw=.2))
        if lanes:
            c = p["curves"]
            t = np.linspace(0, 1, 20)[:, None]
            lines = [(2*t**3-3*t**2+1) * np.array(q["p0"]) + (t**3-2*t**2+t) * np.array(q["d0"]) * q["length"]
                     + (3*t**2-2*t**3) * np.array(q["p1"]) + (t**3-t**2) * np.array(q["d1"]) * q["length"] + o for q in c]
            ax.add_collection(LineCollection(lines, colors="#ffd23f", lw=1.0))
        for q in p["nodes"]:
            ax.plot(*(np.array(q["position"]) + o), "o", c="#d7263d" if q is p["nodes"][0] else "#2e933c", ms=5)
    ax.set(xlim=(x - r, x + r), ylim=(z + r, z - r), aspect="equal")
    ax.axis("off")
    ax.plot([x - .92 * r, x - .92 * r + 20], [z + .92 * r] * 2, c="w", lw=3)
    ax.text(x - .92 * r, z + .89 * r, "20 m", c="w")
    fig.subplots_adjust(0, 0, 1, 1)
    fig.savefig(path, dpi=90)
    plt.close(fig)


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("input", type=Path)
    a.add_argument("--out", type=Path, default=Path("build/junctions"))
    a.add_argument("--center", help="lon,lat (default: middle of the input)")
    a.add_argument("--radius", type=float, default=700.0, help="half side of the square that is built, metres")
    a.add_argument("--picture", action="append", default=[], metavar="LON,LAT,METRES")
    o = a.parse_args()
    ways, ll, relations = read(o.input)
    lon, lat = map(float, o.center.split(",")) if o.center else np.mean(list(ll.values()), axis=0)
    kx, ky = 111320 * math.cos(math.radians(lat)), 110574

    def local(p):
        return (p[0] - lon) * kx, -(p[1] - lat) * ky
    xy = {n: local(p) for n, p in ll.items()}
    inside, clipped = {n for n, p in xy.items() if max(map(abs, p)) < o.radius}, []
    for wid, nodes, tags in ways:
        run = []
        for n in [*nodes, None]:
            if n in inside:
                run.append(n)
                continue
            if len(run) > 1:
                clipped.append((wid, run, tags))
            run = []
    roads = read_roads(clipped, xy, relations)
    junctions = find_junctions(roads)
    near = Neighbours(roads)
    prefabs = [build(j, roads, near.of(j)) for j in junctions]
    o.out.mkdir(parents=True, exist_ok=True)
    good = [{k: v for k, v in p.items() if k != "asphalt"} for p in prefabs if p]
    (o.out / "junctions.json").write_text(json.dumps(good), encoding="utf-8")
    print(f"{len(roads)} roads, {sum(e.length for e in roads) / 1000:.1f} km, {len(good)} of {len(junctions)} junctions built")
    for i, q in enumerate(o.picture):
        x, y, r = map(float, q.split(","))
        picture(o.out / f"junction_{i}.png", roads, junctions, prefabs, *local((x, y)), r)


if __name__ == "__main__":
    main()
