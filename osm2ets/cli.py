# SPDX-License-Identifier: GPL-3.0-or-later
"""Kommandozeile: osm2ets build | osm2ets lods | osm2ets dgm-bayern"""
from __future__ import annotations

import argparse
import logging
import sys
from pathlib import Path

from .config import ConfigError, load_profile
from .export import report_text, write_all
from .pipeline import build, with_overrides


def _floats(text: str, n: int, what: str) -> tuple[float, ...]:
    parts = [p.strip() for p in text.split(",")]
    if len(parts) != n:
        raise argparse.ArgumentTypeError(f"{what}: {n} durch Komma getrennte Zahlen erwartet")
    try:
        return tuple(float(p) for p in parts)
    except ValueError:
        raise argparse.ArgumentTypeError(f"{what}: ungültige Zahl in {text!r}") from None


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="osm2ets", description="OpenStreetMap -> ETS2-Straßennetz (Zwischenformat)")
    sub = ap.add_subparsers(dest="cmd", required=True)

    b = sub.add_parser("build", help="Zwischenformat aus einer OSM-Datei erzeugen")
    b.add_argument("--input", "-i", required=True, help="OSM-Datei (.osm.pbf, .osm, .osm.gz)")
    b.add_argument("--out", "-o", required=True, help="Ausgabeordner")
    b.add_argument("--name", default="roads", help="Dateiname ohne Endung (Standard: roads)")
    b.add_argument("--profile", "-p", default="de", help="Profilname oder Pfad zu einer YAML-Datei (Standard: de)")
    b.add_argument("--lod", "-l", default="L1", help="Detailstufe (Standard: L1)")
    b.add_argument("--bbox", type=lambda t: _floats(t, 4, "--bbox"),
                   help="Zuschnitt minLon,minLat,maxLon,maxLat (WGS84)")
    b.add_argument("--dem", action="append", dest="dems", type=lambda t: (t, None), metavar="DATEI",
                   help="Höhenmodell (GeoTIFF/VRT, braucht rasterio); Art aus dem Tag OSM2ETS_DEM_KIND, "
                        "sonst Oberflächenmodell. Mehrfach möglich: die erste Quelle mit Werten gilt")
    b.add_argument("--dtm", action="append", dest="dems", type=lambda t: (t, "dtm"), metavar="DATEI",
                   help="Geländemodell ohne Bäume und Gebäude (z. B. DGM1), wie --dem, aber nur leicht "
                        "geglättet; Reihenfolge mit --dem = Vorrang")
    b.add_argument("--scale", type=float, help="Maßstab 1:N (überschreibt Profil; Standard 1)")
    b.add_argument("--vertical-scale", type=float, help="Höhenmaßstab 1:N (Standard: wie --scale)")
    b.add_argument("--origin", type=lambda t: _floats(t, 2, "--origin"),
                   help="Ursprung lon,lat (überschreibt Profil)")
    b.add_argument("-v", "--verbose", action="store_true")

    li = sub.add_parser("lods", help="Detailstufen eines Profils anzeigen")
    li.add_argument("--profile", "-p", default="de")

    g = sub.add_parser("dgm-bayern", help="Geländemodell DGM1 Bayern (1 m, CC BY 4.0) für ein Gebiet laden "
                                          "und als ein GeoTIFF zusammensetzen (braucht Internet und rasterio)")
    g.add_argument("--input", "-i", help="OSM-Datei: Ausschnitt aus ihrem Dateikopf")
    g.add_argument("--bbox", type=lambda t: _floats(t, 4, "--bbox"),
                   help="stattdessen Ausschnitt minLon,minLat,maxLon,maxLat (WGS84)")
    g.add_argument("--out", "-o", required=True, help="Ziel-GeoTIFF, z. B. dgm_bayern.tif")
    g.add_argument("--res", type=float, default=2.0, help="Rasterweite in Metern (Standard 2; Mittelwert)")
    g.add_argument("--margin", type=float, default=1000.0, help="Rand um den Ausschnitt in Metern (Standard 1000)")
    g.add_argument("--cache", help="Ordner für die Kacheln (Standard: <out>.kacheln; Vorhandenes wird nicht neu geladen)")
    g.add_argument("--max-tiles", type=int, default=600, help="Sicherung gegen Riesenausschnitte (Standard 600 km²)")
    g.add_argument("--base-url", default=None, help=argparse.SUPPRESS)

    args = ap.parse_args(argv)
    logging.basicConfig(level=logging.INFO if getattr(args, "verbose", False) else logging.WARNING,
                        format="%(levelname)s %(message)s")
    if args.cmd == "dgm-bayern":
        return _dgm_bayern(args)
    try:
        profile = load_profile(args.profile)
        if args.cmd == "lods":
            for name, lod in profile.lods.items():
                print(f"{name}: {lod.description}")
            return 0
        profile = with_overrides(profile, args.scale, args.vertical_scale, args.origin)
        if not Path(args.input).exists():
            raise FileNotFoundError(f"Eingabedatei nicht gefunden: {args.input}")
        model = build(args.input, profile, args.lod, bbox=args.bbox, dem_path=args.dems)
        paths = write_all(model, Path(args.out), args.name)
    except (ConfigError, ValueError, RuntimeError, FileNotFoundError) as exc:
        print(f"Fehler: {exc}", file=sys.stderr)
        return 2
    print(report_text(model), end="")
    for kind, path in paths.items():
        print(f"{kind:8} {path}")
    return 0


def _dgm_bayern(args) -> int:
    from . import dgm_bayern as dgm
    try:
        if args.bbox:
            bbox = args.bbox
        elif args.input:
            if not Path(args.input).exists():
                raise FileNotFoundError(f"Eingabedatei nicht gefunden: {args.input}")
            bbox = dgm.bbox_from_osm(args.input)
        else:
            raise ValueError("--input oder --bbox angeben")
        info = dgm.run(bbox, args.out, res=args.res, margin_m=args.margin, cache_dir=args.cache,
                       base_url=args.base_url or dgm.BASE_URL, max_tiles=args.max_tiles)
    except (ValueError, RuntimeError, FileNotFoundError, OSError) as exc:
        print(f"Fehler: {exc}", file=sys.stderr)
        return 2
    size = Path(info["out"]).stat().st_size / 1e6
    print(f"Geschrieben: {info['out']} ({info['width']} × {info['height']} bei {info['res']:g} m, {size:.1f} MB, "
          f"{info['valid_share'] * 100:.1f} % mit Werten, Höhen {info['min']:.1f} … {info['max']:.1f} m)"
          if info["min"] is not None else f"Geschrieben: {info['out']} (ohne gültige Werte)")
    if info["missing"]:
        print(f"Ohne Kachel ({len(info['missing'])}): {', '.join(info['missing'][:12])}"
              + (" …" if len(info["missing"]) > 12 else ""))
    print(f"Verwenden: osm2ets build ... --dem {info['out']}   (als Geländemodell erkannt; weitere --dem als Rückfall)")
    print(f"Namensnennung für weitergegebene Karten: {dgm.ATTRIBUTION}, Lizenz {dgm.LICENSE}, verändert "
          "(gemittelt, geglättet)")
    return 0


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
