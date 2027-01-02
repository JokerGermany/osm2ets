#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Junctions from ``map.ets.json`` as a picture, without the game: surfaces, lines, driving lines and nodes.

    python scripts/junction_picture.py build/test/map.ets.json --out junctions.png --at x,z[,metres] [--at ...]

x, z: game coordinates as shown in the editor; metres: width of the picture (default 120). Needs matplotlib.
After scripts/junction_demo.py by mattpadge (https://github.com/ffcro3).
"""
import argparse
import json
import math
import sys
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from osm2ets.junction_lanes import curve            # noqa: E402

GRASS, VERGE = "#8fa876", "#a3a68c"
COLOURS = {"verge": VERGE, "asphalt": "#5d626b", "gravel": "#a08c6c", "earth": "#8f7458", "earth_verge": "#99885f", "crumble": "#2c2c2c", "gutter": "#44484e", "walk": "#c9bda6", "kerb": "#2c2c2c", "line": "#f2f2ee", "arrow": "#f2f2ee"}
SURFACES = {"gravel": "#b3a284", "earth": "#a5927a", "path": "#a9a9a6", "trail": "#b8ad8f"}     # other roads are asphalt


def strip(line, left, right):
    d = np.gradient(line, axis=0)
    d /= np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    n = np.column_stack([-d[:, 1], d[:, 0]])
    return np.vstack([line - n * left, (line + n * right)[::-1]])


def draw(ax, model, x, z, width, lanes=True):
    from matplotlib.collections import LineCollection, PolyCollection
    near = [r for r in model["roads"] if np.abs(np.array(r["line"])[:, [0, 2]] - (x, z)).max(axis=1).min() < width]
    for rim in (1, 0):
        for r in near:
            t, line = model["road_types"][r["type"]], np.array(r["line"])[:, [0, 2]]
            # margins count from the line of the template, the line itself is the middle of the lanes
            ax.fill(*strip(line, t["left"] + t["centre"] + rim * t["rim"], t["right"] - t["centre"] + rim * t["rim"]).T,
                    fc=VERGE if rim else SURFACES.get(r["type"], "#83888e"), lw=0)
    for j in model["junctions"]:
        c = np.array(j["centre"])
        if max(abs(c[0] - x), abs(c[2] - z)) > width + 200:
            continue
        for name, colour in COLOURS.items():
            if name in j["meshes"]:
                m = j["meshes"][name]
                v = np.array(m["vertices"]).reshape(-1, m["stride"])[:, [0, 2]] + c[[0, 2]]
                ax.add_collection(PolyCollection(v[np.array(m["triangles"]).reshape(-1, 3)], fc=colour, ec=colour, lw=0.2))
        if lanes:
            way = [curve(*(np.array(q[k]) for k in ("p0", "d0", "p1", "d1")))[0][:, [0, 2]] + c[[0, 2]] for q in j["curves"]]
            ax.add_collection(LineCollection(way, colors="#ffd23f", lw=0.8))
        for k, n in enumerate(j["nodes"]):
            ax.plot(c[0] + n["position"][0], c[2] + n["position"][2], "o", ms=4, color="#d62728" if k == j["origin"] else "white", mec="black", mew=0.4)
    ax.set(xlim=(x - width / 2, x + width / 2), ylim=(z + width / 2, z - width / 2), xticks=[], yticks=[], aspect="equal", facecolor=GRASS)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("model", type=Path)
    ap.add_argument("--out", type=Path, default=Path("junctions.png"))
    ap.add_argument("--at", action="append", required=True, metavar="x,z[,metres]", help="write --at=-120,40 for a negative x")
    ap.add_argument("--no-lanes", action="store_true", help="without the driving lines")
    a = ap.parse_args()
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    model = json.loads(a.model.read_text(encoding="utf-8"))
    places = [[float(v) for v in p.split(",")] for p in a.at]
    columns = min(3, len(places))
    rows = math.ceil(len(places) / columns)
    fig, axes = plt.subplots(rows, columns, figsize=(5 * columns, 5 * rows), squeeze=False)
    for ax in axes.flat[len(places):]:
        ax.axis("off")
    for ax, p in zip(axes.flat, places):
        draw(ax, model, *p[:2], p[2] if len(p) > 2 else 120, not a.no_lanes)
    fig.subplots_adjust(0, 0, 1, 1, 0.01, 0.01)
    fig.savefig(a.out, dpi=100)
    print(a.out)


if __name__ == "__main__":
    main()
