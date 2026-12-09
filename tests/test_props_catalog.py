# SPDX-License-Identifier: GPL-3.0-or-later
"""Objekt-Katalog der Firmenhöfe (scripts/props_catalog.py) an künstlichen Dateien im Format der Spieldateien."""
import importlib.util
import json
import pathlib
import re
import sys

import pytest

from .test_building_catalog import write_pmd, write_pmg

_scripts = pathlib.Path(__file__).resolve().parents[1] / "scripts"
sys.path.insert(0, str(_scripts))
_spec = importlib.util.spec_from_file_location("props_catalog", _scripts / "props_catalog.py")
pc = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(pc)


def test_props_catalog_measures_chosen_variants(tmp_path, monkeypatch, capsys):
    """Gewählte Varianten werden gemessen (Box der sichtbaren Teile, Looks der .pmd); fehlende Modelle und
    Kürzel, die nur in DLC-Definitionen stehen, bleiben weg."""
    defdir = tmp_path / "def" / "world"
    defdir.mkdir(parents=True)
    (defdir / "model.base_share.sii").write_text(
        'SiiNunit\n{\nmodel_def : model.shr_0j000\n{\n\tmodel_desc: "/asset/props/logistics/containers/iso_container_shr.pmd"\n'
        '\tname: "iso container shr"\n}\n}\n', encoding="utf-8")
    (defdir / "model.dlc_x.sii").write_text(
        'SiiNunit\n{\nmodel_def : model.shr_01006\n{\n\tmodel_desc: "/asset/props/logistics/pallet_cargobox1_shr.pmd"\n}\n}\n',
        encoding="utf-8")
    root = tmp_path / "props"
    cont = root / "asset" / "props" / "logistics" / "containers"
    cont.mkdir(parents=True)
    short = [((-1.22, 0, -3.02), (1.22, 2.61, 3.05))]
    long_ = [((-1.22, 0, -6.09), (1.22, 2.61, 6.08))]
    write_pmg(cont / "iso_container_shr.pmg", [("p20", short), ("p40", long_)])
    write_pmd(cont / "iso_container_shr.pmd", ["orange", "blue"], ["cont_20", "cont_40"], [[1, 0], [0, 1]])
    pallets = root / "asset" / "props" / "logistics"
    write_pmg(pallets / "pallet_cargobox1_shr.pmg", [("p", [((-0.6, 0, -0.6), (0.6, 1.86, 0.6))])])
    write_pmd(pallets / "pallet_cargobox1_shr.pmd", ["default"], ["full"], [[1]])
    monkeypatch.setattr(sys, "argv", ["props_catalog.py", str(defdir), str(root)])
    pc.main()
    out, err = capsys.readouterr()
    cat = json.loads(re.sub(r"^\s*//.*$", "", out, flags=re.M))
    rows = {(m["token"], m["variant"], m["set"]): m for m in cat["models"]}
    c20 = rows[("shr_0j000", "cont_20", "logistics")]
    assert c20["min"] == pytest.approx([-1.22, 0, -3.02]) and c20["max"] == pytest.approx([1.22, 2.61, 3.05])
    assert c20["looks"] == ["orange", "blue"] and c20["stack"] == 2 and c20["row"] == 1
    assert rows[("shr_0j000", "cont_40", "logistics")]["max"][2] == pytest.approx(6.08)
    # derselbe Container auch im Handel und in der Chemie (eigene Zeilen je Satz)
    assert ("shr_0j000", "cont_20", "retail") in rows and ("shr_0j000", "cont_20", "chemical") in rows
    # Paletten stehen nur in einer DLC-Definition: nicht im Katalog, als fehlend gemeldet
    assert not any(t == "shr_01006" for t, _, _ in rows)
    assert "shr_01006/full" in err and "nicht gefunden" in err
