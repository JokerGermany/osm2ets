# SPDX-License-Identifier: GPL-3.0-or-later
"""Ausgabe: Zwischenformat (JSON), GeoJSON zur Kontrolle in QGIS, Textbericht."""
from __future__ import annotations

import json
from pathlib import Path

import numpy as np


def public_model(model: dict) -> dict:
    return {k: v for k, v in model.items() if not k.startswith("_")}


def write_json(model: dict, path: Path) -> None:
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(public_model(model), fh, ensure_ascii=False, separators=(",", ":"))
        fh.write("\n")


def write_geojson(model: dict, path: Path) -> None:
    """Flächen, Linien und Bäume in WGS84 – zeigt die Lage, die ins Spiel geht."""
    projector = model["_projector"]
    scale = model["projection"]["scale"]

    def lonlat(pts, close=False):
        p = np.asarray(pts, float) * scale
        out = np.round(projector.inverse(np.column_stack([p[:, 0], -p[:, 1]])), 7).tolist()
        return out + out[:1] if close and out[0] != out[-1] else out

    features = []

    def add(layer, kind, osm, gtype, coords):
        features.append({"type": "Feature", "geometry": {"type": gtype, "coordinates": coords},
                         "properties": {"layer": layer, "kind": kind, "osm": osm}})
    for layer, key in (("forests", "leaf"), ("landcover", "kind"), ("water", "kind")):
        for e in model[layer]:
            add(layer, e[key], e["osm"], "Polygon", [lonlat(r, close=True) for r in [e["outer"], *e["inner"]]])
    for e in model["roads"]:
        add("roads", e["ref"] or e["highway"], ",".join(f"w{i}" for i in e["osm"]), "LineString", lonlat([[x, z] for x, _, z in e["line"]]))
    for j in model["junctions"]:
        add("junctions", j["name"], ",".join(f"n{i}" for i in j["osm"]), "Polygon", [lonlat([[x, z] for x, _, z in j["rim"]], close=True)])
    for layer, key in (("waterways", "kind"), ("tree_rows", "leaf")):
        for e in model[layer]:
            add(layer, e[key], e["osm"], "LineString", lonlat(e["points"]))
    for e in model["trees"]:
        add("trees", e["leaf"], e["osm"], "Point", lonlat([e["pos"]])[0])
    with open(path, "w", encoding="utf-8") as fh:
        json.dump({"type": "FeatureCollection", "features": features}, fh, ensure_ascii=False)
        fh.write("\n")


def report_text(model: dict) -> str:
    s = model["stats"]
    pr = model["projection"]
    g = model["terrain_grid"]
    b = s["bounds_game"]
    lines = [
        "osm2ets – Bericht",
        f"Quelle:        {model['source']['file']}  (Gebiet {model['source']['bbox']})",
        f"Profil:        {model['profile']}",
        f"Projektion:    {pr['crs']}, Ursprung lon/lat {pr['origin_lonlat']}",
        f"Maßstab:       1:{pr['scale']:g} (Höhe 1:{pr['vertical_scale']:g})",
        f"Ausdehnung:    x {b['x']}, z {b['z']}, Höhe y {b['y']}",
        f"Gelände:       {g['nx']} × {g['nz']} Punkte alle {g['cell']:g} m, Quelle {model['elevation']['source']}"
        + (f", {s['dem_missing_samples']} Punkte ohne Wert" if s["dem_missing_samples"] else ""),
    ]
    ro = s["roads"]
    if ro["roads"]:
        lines.append(f"Straßen:       Stufe {model['level']}, {ro['roads']} aus {ro['ways']} Wegen, {ro['bridges']} Brücken über {ro['crossings']} Wege, Gleise und Gewässer, {ro['tunnels']} Tunnel: "
                     + ", ".join(f"{k} {v} km" for k, v in ro["km"].items())
                     + "; Linie neben den OSM-Punkten höchstens: " + ", ".join(f"{k} {v} m" for k, v in ro["max_offset_m"].items()))
        lines.append(f"Kreuzungen:    {sum(ro['junctions'].values())} eigene Prefabs: " + ", ".join(f"{v} mit {k} Armen" for k, v in sorted(ro["junctions"].items())))
    fo = s["forests"]
    leaf = ", ".join(f"{k} {v}" for k, v in fo["by_leaf"].items())
    lines.append(f"Wälder:        {fo['kept']} Flächen, {fo['area_km2']} km² (von {fo['read']} gelesen): {leaf}; "
                 f"{fo['tree_rows']} Baumreihen, {fo['trees']} Einzelbäume")
    lc = s.get("landcover")
    if lc:
        kinds = ", ".join(f"{k} {v} ({lc['area_km2'].get(k, 0)} km²)" for k, v in lc["by_kind"].items())
        lines.append(f"Bodenbedeckung: {lc['kept']} Flächen (von {lc['read']} gelesen): {kinds}")
    wa = s.get("water")
    if wa:
        kinds = ", ".join(f"{k} {v}" for k, v in wa["by_kind"].items())
        lines.append(f"Wasser:        {wa['kept']} Flächen, {wa['area_km2']} km² (von {wa['read']} gelesen): {kinds}")
    ww = s.get("waterways")
    if ww and ww.get("kept"):
        kms = ", ".join(f"{'unterirdisch (nicht gezeichnet)' if k == 'hidden' else k} {v} km" for k, v in ww["km"].items())
        lines.append(f"Wasserläufe:   {ww['kept']} Linien (von {ww['read']} Wegen, {ww['in_areas']} teils in Wasserflächen): {kms}")
    lines += ["", "Kartendaten © OpenStreetMap contributors (ODbL)."]
    return "\n".join(lines) + "\n"


def write_all(model: dict, out_dir: Path, name: str) -> dict[str, Path]:
    out_dir.mkdir(parents=True, exist_ok=True)
    paths = {
        "json": out_dir / f"{name}.ets.json",
        "geojson": out_dir / f"{name}.geojson",
        "report": out_dir / f"{name}.report.txt",
    }
    write_json(model, paths["json"])
    write_geojson(model, paths["geojson"])
    paths["report"].write_text(report_text(model), encoding="utf-8")
    return paths
