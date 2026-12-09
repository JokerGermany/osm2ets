#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Objekt-Katalog für die Firmenhöfe (writer/Osm2Ets.Writer/props.jsonc) aus den Spieldateien.

Container, Paletten, Gitterboxen, Baustoffe … für den Lagerstreifen hinter den Abstellplätzen eines Firmenhofs
(Writer: Yards). Die Auswahl steht unten (PROPS: Kürzel, Variante, Satz, Gewicht, wie oft nebeneinander, wie hoch
gestapelt); gemessen wird die Bounding-Box der in der Variante sichtbaren Teile (.pmg/.pmd) und die Looks der .pmd.
Die Spieldateien selbst gehören nicht ins Repository – nur Kürzel, Variante, Looks und Maße landen im Katalog.

Aufruf (entpackt mit ``osm2ets-writer extract`` oder einem SCS-Entpacker):
    scripts/props_catalog.py <entpackt>/def/world <entpackt mit asset/props/…> > writer/Osm2Ets.Writer/props.jsonc

Sätze: logistics (Lager, Logistik und alles Übrige), retail (Handel), construction (Bau), chemical (Chemie).
Nur Modelle aus den Grundspiel-Definitionen (model.base_share.sii und model.sii), keine DLC-Kürzel.
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import building_catalog as bc  # noqa: E402  (Lesen von .pmg/.pmd und der Modelldefinitionen)

# Kürzel, Variante, Satz, Gewicht, höchstens nebeneinander (Reihe), höchstens übereinander (Stapel)
PROPS = [
    # Logistik: Seecontainer 20/40 Fuß, Paletten mit Kartons, leere Paletten, IBC-Tanks
    ("shr_0j000", "cont_20", "logistics", 3, 1, 2),
    ("shr_0j000", "cont_40", "logistics", 2, 1, 2),
    ("shr_01006", "full", "logistics", 2, 4, 1),
    ("shr_01006", "half", "logistics", 1, 3, 1),
    ("ia_5e005", "var3", "logistics", 1, 3, 1),
    ("shr_01004", "var3", "logistics", 1, 2, 1),
    # Handel: Paletten mit Kartons, leere Paletten, Gitterboxen, ein Container
    ("shr_01006", "full", "retail", 3, 4, 1),
    ("shr_01006", "half", "retail", 2, 3, 1),
    ("shr_01006", "default", "retail", 1, 3, 1),
    ("ia_5e005", "var3", "retail", 2, 3, 1),
    ("ia_5e005", "var2", "retail", 1, 3, 1),
    ("reskin_1k002", "stack", "retail", 1, 3, 1),
    ("shr_0j000", "cont_20", "retail", 1, 1, 1),
    # Bau: Baucontainer (Büro), Toiletten, Zementsäcke, Rohre, Baustahl, Bretter, Schalung, Zementsilo
    ("shr_29003", "cont_20", "construction", 2, 1, 2),
    ("shr_01002", "double", "construction", 1, 1, 1),
    ("de_1k001", "var1", "construction", 1, 3, 1),
    ("de_1k001", "var2", "construction", 1, 2, 1),
    ("de_1a005", "var1", "construction", 1, 1, 1),
    ("2t00w", "kari_2", "construction", 1, 1, 1),
    ("ar_41000", "var2", "construction", 1, 2, 1),
    ("blkw_2900g", "var2", "construction", 1, 1, 1),
    ("de_1e001", "clean", "construction", 1, 1, 1),
    # Chemie: IBC-Tanks (Stapel und einzeln), Container
    ("shr_01004", "var3", "chemical", 3, 2, 1),
    ("shr_01004", "var5", "chemical", 2, 2, 1),
    ("shr_01001", "clean", "chemical", 1, 4, 1),
    ("shr_0j000", "cont_20", "chemical", 1, 1, 2),
]
BASE_DEFS = {"model.base_share.sii", "model.sii"}


def main():
    defdir, root = sys.argv[1:3]
    models = {}
    for tok, model, src in bc.defs(defdir):
        name = "model.sii" if src == "core" else f"model.{src}.sii"
        if name in BASE_DEFS:
            models.setdefault(tok, model)
    rows, missing = [], []
    for tok, var, kind, weight, row, stack in PROPS:
        model = models.get(tok)
        pmg = model and os.path.join(root, model.lstrip("/")[:-4] + ".pmg")
        pmd = model and os.path.join(root, model.lstrip("/"))
        parts = bc.read_pmg_parts(pmg) if pmg and os.path.exists(pmg) else None
        desc = bc.read_pmd(pmd) if pmd and os.path.exists(pmd) else None
        if parts is None or desc is None or var not in desc[1]:
            missing.append(f"{tok}/{var}")
            continue
        looks, variants, visible = desc
        box = bc.variant_boxes(parts, visible)[variants.index(var)]
        if box is None:
            missing.append(f"{tok}/{var} (leer)")
            continue
        lo, hi = box
        rows.append({"token": tok, "variant": var, "looks": looks, "set": kind, "weight": weight, "row": row,
                     "stack": stack, "min": [round(v, 2) for v in lo], "max": [round(v, 2) for v in hi], "model": model})
    out = ["// SPDX-License-Identifier: GPL-2.0-or-later",
           "// Objekte für die Firmenhöfe – erzeugt von scripts/props_catalog.py aus den Spieldateien (ETS2 1.62):",
           "// Kürzel aus /def/world/model*.sii (Grundspiel), je Variante die Bounding-Box der sichtbaren Teile",
           "// (.pmg/.pmd, Modellkoordinaten, m: x quer, y Höhe, z lang); Looks aus der .pmd. Satz, Gewicht, Reihe",
           "// (höchstens nebeneinander) und Stapel (höchstens übereinander) aus der Auswahl im Skript.",
           "{",
           "  \"models\": ["]
    for i, r in enumerate(rows):
        line = ("    { \"token\": %s, \"variant\": %s, \"looks\": %s, \"set\": %s, \"weight\": %d, \"row\": %d, \"stack\": %d, "
                "\"min\": %s, \"max\": %s, \"model\": %s }"
                % (json.dumps(r["token"]), json.dumps(r["variant"]), json.dumps(r["looks"]), json.dumps(r["set"]),
                   r["weight"], r["row"], r["stack"], json.dumps(r["min"]), json.dumps(r["max"]), json.dumps(r["model"])))
        out.append(line + ("," if i < len(rows) - 1 else ""))
    out += ["  ]", "}"]
    print("\n".join(out))
    print(f"{len(rows)} Objekte" + (f", nicht gefunden: {', '.join(missing)}" if missing else ""), file=sys.stderr)


if __name__ == "__main__":
    main()
