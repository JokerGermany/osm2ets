# SPDX-License-Identifier: GPL-3.0-or-later
"""Länderprofile laden und validieren."""
from __future__ import annotations

from dataclasses import dataclass, field
from importlib import resources
from pathlib import Path

import yaml


class ConfigError(ValueError):
    pass


@dataclass
class Profile:
    name: str
    description: str
    crs: str
    origin_lonlat: tuple
    scale_h: float
    scale_v: float
    roads: dict = field(default_factory=dict)
    forests: dict = field(default_factory=dict)
    landcover: dict = field(default_factory=dict)
    water: dict = field(default_factory=dict)
    # Geländemodell (DGM): Glättung des Geländerasters in Spielmetern (Oberflächenmodelle: fest 60 m
    # Perzentil + 40 m Gauß) und Breite des Übergangs zwischen mehreren Höhenmodellen (Echtmeter)
    dtm_terrain_sigma_m: float = 8.0
    dem_blend_m: float = 300.0


def _req(d: dict, key: str, ctx: str):
    if key not in d:
        raise ConfigError(f"{ctx}: Pflichtfeld {key!r} fehlt")
    return d[key]


def _float(d: dict, key: str, ctx: str, default=None, positive=True) -> float:
    value = d.get(key, default)
    if value is None:
        raise ConfigError(f"{ctx}: Pflichtfeld {key!r} fehlt")
    try:
        value = float(value)
    except (TypeError, ValueError):
        raise ConfigError(f"{ctx}.{key}: Zahl erwartet, bekommen {value!r}") from None
    if positive and value <= 0:
        raise ConfigError(f"{ctx}.{key}: muss > 0 sein, ist {value}")
    return value


def load_profile(name_or_path: str) -> Profile:
    """Lädt ein Profil per Name (eingebaut, z. B. "de") oder Dateipfad."""
    path = Path(name_or_path)
    if path.suffix in (".yaml", ".yml") or path.exists():
        text = path.read_text(encoding="utf-8")
        source = str(path)
    else:
        try:
            text = resources.files("osm2ets").joinpath("profiles", f"{name_or_path}.yaml").read_text(encoding="utf-8")
        except FileNotFoundError:
            raise ConfigError(f"Profil {name_or_path!r} nicht gefunden") from None
        source = f"<eingebaut:{name_or_path}>"
    data = yaml.safe_load(text)
    if not isinstance(data, dict):
        raise ConfigError(f"{source}: Profil muss ein YAML-Objekt sein")
    return parse_profile(data, source)


def parse_profile(data: dict, source: str = "<profil>") -> Profile:
    proj = _req(data, "projection", source)
    origin = _req(proj, "origin_lonlat", "projection")
    if not (isinstance(origin, (list, tuple)) and len(origin) == 2):
        raise ConfigError("projection.origin_lonlat: [Längengrad, Breitengrad] erwartet")
    lon0, lat0 = float(origin[0]), float(origin[1])
    if not (-180 <= lon0 <= 180 and -90 <= lat0 <= 90):
        raise ConfigError("projection.origin_lonlat: außerhalb des gültigen Bereichs")

    scale = data.get("scale") or {}
    scale_h = _float(scale, "horizontal", "scale", default=1.0)
    scale_v = scale.get("vertical")
    scale_v = scale_h if scale_v is None else _float(scale, "vertical", "scale")

    ele = data.get("elevation") or {}

    ro = data.get("roads") or {}
    if not isinstance(ro, dict):
        raise ConfigError("roads: YAML-Objekt erwartet")
    classes = ro.get("classes", ["motorway"])
    if not isinstance(classes, list) or not all(isinstance(k, str) for k in classes):
        raise ConfigError("roads.classes: Liste von highway-Werten erwartet")
    roads = {"enabled": bool(ro.get("enabled", True)), "classes": list(classes),
             "below_bridges": bool(ro.get("below_bridges", True)),
             "skip": {hw: {k: [str(x) for x in v] for k, v in tags.items()} for hw, tags in (ro.get("skip") or {}).items()}}

    fo = data.get("forests") or {}
    if not isinstance(fo, dict):
        raise ConfigError("forests: YAML-Objekt erwartet")
    forests = {
        "enabled": bool(fo.get("enabled", True)),
        "simplify_m": _float(fo, "simplify_m", "forests", default=5.0),
        "min_area_m2": _float(fo, "min_area_m2", "forests", default=500.0, positive=False),
    }

    lc = data.get("landcover") or {}
    if not isinstance(lc, dict):
        raise ConfigError("landcover: YAML-Objekt erwartet")
    landcover = {
        "enabled": bool(lc.get("enabled", True)),
        "simplify_m": _float(lc, "simplify_m", "landcover", default=3.0),
        "min_area_m2": _float(lc, "min_area_m2", "landcover", default=100.0, positive=False),
    }

    wa = data.get("water") or {}
    if not isinstance(wa, dict):
        raise ConfigError("water: YAML-Objekt erwartet")
    water = {
        "enabled": bool(wa.get("enabled", True)),
        "simplify_m": _float(wa, "simplify_m", "water", default=1.5),
        "min_area_m2": _float(wa, "min_area_m2", "water", default=20.0, positive=False),
    }
    ww = wa.get("waterways") or {}
    if not isinstance(ww, dict):
        raise ConfigError("water.waterways: YAML-Objekt erwartet")
    widths = ww.get("width") or {}
    if not isinstance(widths, dict):
        raise ConfigError("water.waterways.width: YAML-Objekt erwartet")
    kinds = ww.get("kinds")
    if kinds is not None and (not isinstance(kinds, list) or not all(isinstance(k, str) for k in kinds)):
        raise ConfigError("water.waterways.kinds: Liste von waterway-Werten erwartet")
    water["waterways"] = {
        "enabled": bool(ww.get("enabled", True)),
        "kinds": list(kinds) if kinds is not None else None,
        "simplify_m": _float(ww, "simplify_m", "water.waterways", default=0.5),
        "width": {str(k): _float(widths, k, "water.waterways.width") for k in widths},
    }

    return Profile(
        name=str(data.get("name", "profil")),
        description=str(data.get("description", "")),
        crs=str(_req(proj, "crs", "projection")),
        origin_lonlat=(lon0, lat0),
        scale_h=scale_h,
        scale_v=scale_v,
        roads=roads,
        forests=forests,
        landcover=landcover,
        water=water,
        dtm_terrain_sigma_m=_float(ele, "dtm_terrain_sigma_m", "elevation", default=8.0, positive=False),
        dem_blend_m=_float(ele, "dem_blend_m", "elevation", default=300.0, positive=False),
    )
