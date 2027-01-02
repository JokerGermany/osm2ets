# SPDX-License-Identifier: GPL-3.0-or-later
"""Form einer Kreuzung: Fläche, Höhen, Netz mit Bildlage, Linien, Bankett und Geländekante. Alle Maße in Spielmetern.

Jede Straße behält in der Kreuzung ihren Querschnitt, ihr Bild und ihre Linien (``Band``), die wichtigere liegt oben; die
ausgerundeten Ecken gehören zur unwichtigeren. Die Höhen sind die glatteste Fläche durch die Längsprofile aller Straßen: genau auf der
wichtigsten, an den Mündungen genau auf der Straße dahinter, dazwischen stetig.
"""
from __future__ import annotations

from dataclasses import dataclass, replace

import numpy as np
import shapely
from scipy import sparse
from scipy.sparse.linalg import spsolve
from scipy.spatial import cKDTree
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

from . import walks
from .junctions import ISLAND, OPENS, Edge, Junction, _taper, band, barred, _swaps, caps, line_margin, parts, split, turns_at, widths
from .road_types import SIDEWAYS, BOTH, EXIT, GER, MANY, MOTORWAY, ONEWAY, SOLID, TYPES, WARN, WIDE
from .street import right_of
from .turn_lanes import arrow

CELL = 1.5               # Maschenweite der Höhenfläche
SECTION = 4.0            # Abstand der Querschnitte im Netz
EDGE = 3.0               # längstes Stück des Rands
BLEND = 0.0735           # zweite Bildlage des Banketts: ein Streifen längs der Straße, außen bei 1, so viel je Meter (gemessen an SCS-Kreuzungen)
GROUND = 0.2             # erste Bildlage des Banketts: das Gras des Geländes, flach aufgelegt, Kacheln je Meter
SLIT = 0.8               # schmalere Schlitze zwischen zwei Banketten schließen sie selbst, dort passt kein Gelände hinein
SMALL, TIP, MARGIN = 6.0, 0.4, 0.4     # kleinste Verkehrsinsel (m²), Halbmesser ihrer Spitzen, Abstand von der Randlinie einer Einbahnstraße (m)
NEAR, CORNER = 3.0, 40.0  # so weit liegen Randlinien höchstens vom Rand; so lange Lücken zwischen ihnen schließt eine Linie um die Ecke (m)
# Sperrflächen: halbe Breite der Fahrspur daneben, kleinste Fläche (m²), Streifen: Breite, Abstand von Mitte zu Mitte (m), Winkel zur Fahrtrichtung (Grad), gemessen
# an „ger r2-1 no offset to r2 no offset x r2 t“; Keil nur zwischen Fahrbahnen, deren Richtung so wenig abweicht (Kosinus)
LANE, LEAST, BAR, PERIOD, SLANT, WEDGE = 2.2, 10.0, 1.0, 3.5, 28.0, 0.85
GORE = 5.0               # so breit ist die Fahrbahn an der Spitze zwischen den Ästen einer Gabelung höchstens (m)
SWAY = 12.0              # so weit vor und hinter dem Knoten läuft sie schräg, wo Linksabbieger hintereinander liegen (m)
OPEN = 4.0               # so weit beiderseits der Abbieger ist die Linie zwischen den Richtungen unterbrochen (m)
PARTED = 1.0             # so weit neben der breiten Strichlinie einer Gabelung beginnt die Leitlinie des anderen Asts (m)
ARROWS = (4.5, 20.0)     # so weit vor der Kreuzung liegt die Mitte der Abbiegepfeile (m)
DECAL, LIFT = 0.16, 0.01           # halbe Breite des ausgefransten Rands, so viel liegen er und die Linien über der Fahrbahn
# Lage des Belags im Bild: (Abstand von der Mitte, u), dazwischen linear; längs Kacheln je Meter. Gemessen an den deutschen Modellen
TILES = {
    "motorway2": (((-4.5, 1.007), (0.0, 1.334), (4.5, 1.667), (8.0, 1.927)), 1 / 15),
    "motorway3": (((-6.75, 1.334), (-2.25, 1.007), (2.25, 1.334), (6.75, 1.667), (10.25, 1.927)), 1 / 15),
    "motorway2x": (((-4.5, 1.334), (0.0, 1.007), (4.5, 1.334), (9.0, 1.667), (12.5, 1.927)), 1 / 15),
    "motorway3x": (((-6.75, 1.007), (-2.25, 1.334), (2.25, 1.007), (6.75, 1.334), (11.25, 1.667), (14.75, 1.927)), 1 / 15),
    "ramp": (((-3.25, 1.26), (-2.25, 1.334), (2.25, 1.667), (4.75, 1.927)), 1 / 15),
    "country": (((-5.25, 0.678), (0.0, 0.32), (5.25, 0.678)), 1 / 18),
    "two_lanes": (((-4.75, 0.644), (0.0, 0.32), (4.75, 0.644)), 1 / 18),
    "narrow": (((-2.4, 0.646), (0.0, 0.482), (2.4, 0.646)), 1 / 18),
    "gravel": (((-2.4, 0.944), (0.0, 0.625), (2.4, 0.944)), 0.09),
    "earth": (((-2.4, 0.759), (0.0, 0.6), (2.4, 0.759)), 1 / 15),
}
TILES["one_lane"] = TILES["ramp"]
TILES |= {name: (tuple((WIDE * (i - m / 2), 0.32 if i % 2 else 0.644) for i in range(-b, a + 1)), 1 / 18) for names in (BOTH, GER) for (a, b, m), name in names.items()}
# dieselben Bilder für jede Spurzahl: Fahrstreifen abwechselnd gespiegelt, an der Autobahn rechts der letzte und der Seitenstreifen
TILES |= {name: (tuple((x, 0.32 if i % 2 else 0.644) for i, x in enumerate([-TYPES[name].left, *(4.5 * i - 2.25 * n for i in range(1, n + k)), TYPES[name].right])), 1 / 18)
          for (n, k), name in ONEWAY.items()}
TILES |= {name: (tuple((x - 2.25 * k, u) for x, u in TILES[ONEWAY[n, 0]][0]), 1 / 18) for (n, k), name in SIDEWAYS.items()}
TILES |= {name: ((*((4.5 * i - 2.25 * n, 1.667 if i == n + k else 1.334 if (n + k - i) % 2 else 1.007) for i in range(n + k + 1)), (TYPES[name].right, 1.927)), 1 / 15)
          for (n, k), name in MOTORWAY.items() if name not in TILES}
_ONE = {"ramp", "one_lane"}             # eine Spur mit Seitenstreifen rechts
# Querschnitt der Schotterstraße mit Fahrspuren (Abstand von der Mitte, Höhe); in der Kreuzung läuft er auf RUTS Metern eben aus
GRAVEL, RUTS = ((-2.4, 0.0), (-2.08, -0.1), (-0.6, -0.1), (0.0, -0.05), (0.6, -0.1), (2.08, -0.1), (2.4, 0.0)), 1.3

# Übergang von Asphalt zu Erde oder Schotter, gemessen an „ger r1 x r1 minim dirt t“ (ger_r1_x_r1_minim_field_t): So weit ragt der Asphalt am
# Rand und in der Mitte der Mündung über die Straße hinaus, so viel liegt er dort höher, so breit ist seine Bruchkante (m), so hell oben und unten
APRON, STEP, CRUMBLE, SHADE = (0.9, 2.2), 0.03, 0.035, (128, 60)
NOTCHES = ((0.9, 0.2), (0.35, 0.13), (0.12, 0.04))         # Ausbrüche der Kante: Länge, Tiefe
# Erde und Schotter sind an der Bruchkante dunkel und werden auf dieser Breite (m, ± Welle) wieder hell
DARK, DUSK = 59, (1.0, 0.3)
# Schmutzspuren auf dem Asphalt: so weit auf der Erde und auf dem Asphalt (m), halbe Breite, Deckung, Lagen im Bild längs und quer
TRACKS, WHEELS, DIRTY, ALONG, ACROSS = (5.5, 11.0), 1.5, 200, (0.94, 1.69), ((0.362, 0.455), (0.25, 0.343))
# Schmutz längs über der Naht: Lage längs (Anteil der Mündung), Länge, Rand auf dem Asphalt und auf der Erde, Drehung (Steigung), v dort, Deckung
STAINS = ((-0.02, 9.9, -1.65, 3.0, 0.02, 0.2495, 0.1207, 145), (0.0, 9.2, -2.8, 1.45, -0.2, 0.1284, 0.0, 145), (0.15, 11.3, -2.3, 2.35, 0.5, 0.1207, 0.2495, 79))


def _notched(s: np.ndarray, rng) -> np.ndarray:
    """Unregelmäßige Tiefe der Bruchkante an den Stellen s (m)."""
    res = np.zeros(len(s))
    for size, deep in NOTCHES:
        at = np.arange(-size, s[-1] + 2 * size, size) + rng.uniform(-0.35, 0.35, len(np.arange(-size, s[-1] + 2 * size, size))) * size
        res += np.interp(s, at, rng.uniform(-deep, deep, len(at)))
    return res


def across(side: np.ndarray, tiles: tuple) -> np.ndarray:
    """Bildlage quer zur Straße. Neben ihr, in den ausgerundeten Ecken, läuft das Bild gespiegelt zurück; am Rand festgehalten zöge es Streifen."""
    lo, hi = tiles[0][0], tiles[-1][0]
    fold = np.mod(side - lo, 2 * (hi - lo))
    return np.interp(lo + np.minimum(fold, 2 * (hi - lo) - fold), [x for x, _ in tiles], [v for _, v in tiles])


@dataclass(eq=False)
class Band:
    """Stück einer Straße in der Kreuzung: von s0 bis s1 auf ihrer Linie."""
    edge: Edge
    number: int                          # Kante
    s0: float
    s1: float
    taper: dict                          # Verziehungen der Kreuzung (junctions._taper)
    arm: int | None = None               # Nummer des Arms, sonst innere Straße
    sign: int = 1

    def __post_init__(self):
        n = max(2, int(np.ceil(self.s1 - self.s0)) + 1)
        self.s = np.linspace(self.s0, self.s1, n)
        p, d = self.edge.street.at(self.s)
        self.p, self.d = p, d
        self.axis, self.n = p[:, [0, 2]], right_of(d[:, [0, 2]])
        self.left, self.right = widths(self.edge, self.number, 1, self.s - self.edge.s0, self.taper)
        self.polygon = band(p, d, self.left, self.right)
        self.rank = (self.edge.type.kind != "asphalt", self.edge.number)
        self.tree = cKDTree(self.axis)
        # Kacheln des Belags, seine Lage längs; ein Ast der Autobahn behält deren Bild bis an die Mündung, dort wechselt es quer über die ganze Fahrbahn
        (self.tiles, self.scale), self.phase = TILES[self.edge.name], 0.0
        self.slides = bool(self._shift(self.s[:1]))
        self.forks = [t.fork for (k, _), t in self.taper.items() if k == self.number and t.fork]
        self.fork = self.forks[0] if self.forks else None
        self.beside: list = []               # Gabelungen auf dem Stück davor
        if self.fork and self.arm is not None:
            _, off, self.phase, _ = self.fork
            trunk = next(t.other for (k, _), t in self.taper.items() if k == self.number and t.fork)
            if trunk and TILES[trunk][1] != self.scale and self.edge.type.kind == TYPES[trunk].kind:
                self.tiles, self.scale = tuple((x - off, u) for x, u in TILES[trunk][0]), TILES[trunk][1]

    def stretch(self, side: float | np.ndarray, k=slice(None)) -> np.ndarray:
        """So viel breiter als ihre Vorlage ist die Straße auf dieser Seite. Verzieht sie sich, geht das Bild des Belags mit; Einbahnstraßen
        behalten ihre Spuren, ebenso mehrspurige (:meth:`slide`)."""
        if self.edge.oneway or self.slides:
            return np.ones(len(self.s[k]))
        return np.where(np.asarray(side) < 0, self.left[k] / self.edge.type.left, self.right[k] / self.edge.type.right)

    def before(self, s: np.ndarray) -> list:
        """Querschnitte, aus denen die Straße hier kommt: (Typ, sein Anteil an den Stellen s, Seite, die er betrifft, 0 für beide): an einer Gabelung nur die
        äußere, an einer Einbahnstraße neben dem Gegenverkehr die rechte."""
        res = []
        for (k, way), t in self.taper.items():
            if k == self.number and t.other and TYPES[t.other].lines:
                share = t.left(np.abs(s - (self.edge.s0 if way > 0 else self.edge.s1)))
                if share.max() > 0:
                    res.append((TYPES[t.other], share, t.fork[0] if t.fork else int(self.edge.oneway and bool(TYPES[t.other].back))))
        return res

    def drawn_apart(self, x: float, came: list) -> np.ndarray | float:
        """Wo Linksabbieger zwischen die Richtungen kommen oder dort enden, rückt jede mit ihren Linien zur Seite: Versatz der Linie bei x (``came``: :meth:`before`)."""
        own, res = self.edge.type, 0.0
        for other, share, _ in came if own.back else ():
            if not other.back:
                continue
            room, before = abs(own.divider), abs(other.divider)            # halbe Breite der Linksabbieger hier und davor
            if abs(x - own.divider) < 0.01:                 # die Grenze selbst; liegen sie auf der anderen Seite, wechselt sie dort
                more = other.divider - x if other.divider * own.divider >= 0 else 0.0
            else:
                more = np.sign(x) * (before - room) if abs(x) > room - 0.01 else x * (before / room - 1)
            res = res + more * share
        return res

    def _shift(self, s: np.ndarray) -> list:
        """Wo sich die Spurzahl einer Straße mit Gegenverkehr ändert, wandert das Bild von seiner Lage in der einen zu der in der anderen: (Kacheln der
        mehrspurigen, Weg nach links in m, Anteil der Landstraße)."""
        res = []
        own = self.edge.name
        for (k, way), t in self.taper.items():
            other = t.other
            if k != self.number or t.fork or own == other or not {own, other} & MANY or not {own, other} <= MANY | {"country"}:
                continue
            share = t.left(np.abs(s - (self.edge.s0 if way > 0 else self.edge.s1)))
            wide = own if own in MANY else other
            # der helle Streifen zwischen zwei Spuren liegt auf der Landstraße in der Mitte, sonst eine Spur neben der Grenze zwischen den Richtungen
            here, there = (-TYPES[n].divider + WIDE * (n == "country") for n in (own, other))
            lanes = (there - here) / WIDE % 2
            if lanes > 1 or lanes == 1 and (TYPES[wide].right >= TYPES[wide].left) != (own == wide):
                lanes -= 2
            base = here if own == wide else here + lanes * WIDE
            res.append((TILES[wide][0], here + lanes * WIDE * share - base, np.zeros(len(s)) if {own, other} <= MANY else share if own == wide else 1 - share))
        if own in MANY and len(res) > 1:                 # an beiden Enden
            res = [(res[0][0], sum(away for _, away, _ in res), np.maximum.reduce([plain for *_, plain in res]))]
        return res

    def _split(self, s: np.ndarray) -> np.ndarray | None:
        """Wo aus einer Spur zwei werden: Anteil der einen an den Stellen s."""
        if self.edge.name != "two_lanes":
            return None
        return next((t.left(np.abs(s - (self.edge.s0 if way > 0 else self.edge.s1))) for (k, way), t in self.taper.items() if k == self.number and t.other in _ONE), None)

    def sliding(self, s: np.ndarray) -> list:
        """Seitliche Lage der Knicke des wandernden Bilds an den Stellen s."""
        one = self._split(s)
        if one is not None:
            return [-2.25 * one, 4.75 - 2.5 * one]
        return [x - away for tiles, away, _ in self._shift(s) if np.ptp(away) > 0 for x in np.arange(tiles[0][0] - WIDE, tiles[-1][0] + 1.5 * WIDE, WIDE)]

    def slide(self, s: np.ndarray, side: np.ndarray, u: np.ndarray) -> np.ndarray:
        """Bildlage quer zur Straße, wo sich die Spurzahl ändert: Das Bild der breiteren wandert mit der Spur, die weiterführt."""
        one = self._split(s)
        if one is not None:                  # die rechte Spur kommt aus der einen, rechts von ihr läuft der Seitenstreifen aus, links liegt ihr Spiegelbild
            middle, size = -2.25 * one, 4.75 - 0.25 * one
            low, high = 0.32 + 0.014 * one, 0.644 + 0.023 * one
            away = np.abs(side - middle) / size
            lane = low + (high - low) * np.minimum(away, 1)
            return np.where(side > middle + size, high + (side - middle - size) * 0.104, lane)
        for tiles, away, plain in self._shift(s):
            own = np.clip((plain - 0.9) / 0.1, 0, 1)                   # am Ende das der Landstraße, das etwas breiter ist
            end = u if self.edge.name == "country" else across(side, TILES["country"][0])
            u = across(side + away, tiles) * (1 - own) + end * own
        return u

    def local(self, x: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Stelle auf der Linie der Straße und Abstand nach rechts."""
        k = self.tree.query(x)[1]
        t = self.d[k][:, [0, 2]]
        t = t / np.maximum(np.hypot(*t.T), 1e-9)[:, None]
        v = x - self.axis[k]
        return self.s[k] + (v * t).sum(axis=1), (v * self.n[k]).sum(axis=1)

    def at(self, s, side) -> np.ndarray:
        """Punkt [x, z] an der Stelle s, ``side`` m rechts der Mitte."""
        p, d = self.edge.street.at(s)
        return p[:, [0, 2]] + right_of(d[:, [0, 2]]) * np.broadcast_to(side, len(p))[:, None]


class Heights:
    """Glatteste Fläche durch die Längsprofile der Bänder (kleinste Quadrate auf einem Gitter)."""

    def __init__(self, bands: list, mouths: list, box):
        self.x0, self.z0 = box[0] - 4, box[1] - 4
        nx, nz = int((box[2] + 4 - self.x0) / CELL) + 2, int((box[3] + 4 - self.z0) / CELL) + 2
        self.nx, self.nz = nx, nz
        at, y, w = [], [], []
        above = None                         # Flächen der wichtigeren Straßen
        for rank, b in enumerate(bands):
            for share in (-1.0, -0.5, 0.0, 0.5, 1.0):
                side = np.where(share < 0, b.left, b.right) * share
                q = b.axis + b.n * side[:, None]
                weight = np.full(len(q), 30.0 if b.edge.number == bands[0].edge.number else 3.0)
                if above is not None and b.edge.number != bands[0].edge.number:
                    far = shapely.distance(above, shapely.points(q))
                    weight *= np.where(far <= 0, 0.0, np.clip(far / (2.0 if share == 0 else 8.0), 0.02, 1.0))
                if b.arm is not None:        # an der Mündung genau auf der Straße
                    weight[(b.s1 - b.s if b.sign > 0 else b.s - b.s0) < 2.0] = 200.0
                at.append(q)
                y.append(b.p[:, 1])
                w.append(weight)
            above = b.polygon if above is None else above.union(b.polygon)
        q, y, w = np.vstack(at), np.concatenate(y), np.concatenate(w)
        self.base = float(y.mean())
        a = self._weights(q)
        rows = []
        n = nx * nz
        k = np.arange(n).reshape(nz, nx)

        def differences(*terms):
            m = terms[0][0].size
            return sparse.csr_matrix((np.concatenate([np.full(m, f) for _, f in terms]), (np.tile(np.arange(m), len(terms)), np.concatenate([i.ravel() for i, _ in terms]))), shape=(m, n))
        rows.append(differences((k[:, :-2], 1.0), (k[:, 1:-1], -2.0), (k[:, 2:], 1.0)))
        rows.append(differences((k[:-2], 1.0), (k[1:-1], -2.0), (k[2:], 1.0)))
        rows.append(differences((k[:-1, :-1], 1.414), (k[:-1, 1:], -1.414), (k[1:, :-1], -1.414), (k[1:, 1:], 1.414)))
        d = sparse.vstack(rows)
        m = (a.T @ sparse.diags(w) @ a + d.T @ d + sparse.identity(n) * 1e-7).tocsc()
        self.h = spsolve(m, a.T @ (w * (y - self.base)))
        self.mouths = mouths

    def _weights(self, q: np.ndarray):
        fx = np.clip((q[:, 0] - self.x0) / CELL, 0, self.nx - 1.001)
        fz = np.clip((q[:, 1] - self.z0) / CELL, 0, self.nz - 1.001)
        i, j = fx.astype(int), fz.astype(int)
        u, v, r = fx - i, fz - j, np.arange(len(q))
        k = j * self.nx + i
        return sparse.csr_matrix((np.concatenate([(1 - u) * (1 - v), u * (1 - v), (1 - u) * v, u * v]),
                                  (np.tile(r, 4), np.concatenate([k, k + 1, k + self.nx, k + self.nx + 1]))), shape=(len(q), self.nx * self.nz))

    def __call__(self, q: np.ndarray) -> np.ndarray:
        q = np.atleast_2d(q)
        y = self._weights(q) @ self.h + self.base
        for m in self.mouths:                # auf der Linie der Mündung genau die Höhe der Straße
            v = q - m.p[[0, 2]]
            near = (np.abs(v @ m.out) < 0.02) & (np.abs(v @ m.across) < m.wide + 1.2)
            y[near] = m.p[1]
        return y


@dataclass(eq=False)
class Mouth:
    """Ende eines Arms: Punkt auf der Straßenlinie und Richtung nach außen."""
    arm: int
    edge: Edge
    sign: int
    p: np.ndarray                        # [x, y, z]
    slope: np.ndarray                    # Richtung nach außen [x, y, z], Länge 1
    left: float                          # Ränder, nach außen gesehen
    right: float

    @property
    def out(self) -> np.ndarray:
        return self.slope[[0, 2]] / np.hypot(*self.slope[[0, 2]])

    @property
    def across(self) -> np.ndarray:
        """Nach rechts, nach außen gesehen."""
        return right_of(self.out)

    @property
    def wide(self) -> float:
        return max(self.left, self.right)

    def corner(self, side: int) -> np.ndarray:
        """Ecke der Fahrbahn: ``side`` 1 rechts, −1 links (nach außen gesehen)."""
        return self.p[[0, 2]] + self.across * (self.right if side > 0 else -self.left)


class Shape:
    """Fertige Form einer Kreuzung."""

    def __init__(self, j: Junction, edges: list):
        taper = _taper(j, edges)
        self.junction, self.edges_ = j, edges
        self.bands, self.mouths = [], []
        for i, ((k, s), cut) in enumerate(zip(j.arms, j.cuts)):
            e = edges[k]
            cut = min(cut, e.length)
            own = taper.get((k, s))
            hold = max(0.0, min(own.hold, cut - 1.0)) if own and not own.drift else 0.0
            if hold:                     # bis hinter die Einmündungen wie die wichtigste Straße
                main = min((edges[a] for a, _ in j.arms), key=lambda f: f.number)
                same = replace(e, number=main.number, name=main.name, type=main.type)
                self.bands.append(Band(same, k, *((e.s0, e.s0 + hold) if s > 0 else (e.s1 - hold, e.s1)), {}))
            self.bands.append(Band(e, k, *((e.s0 + hold, e.s0 + cut) if s > 0 else (e.s1 - cut, e.s1 - hold)), taper, i, s))
            p, d = e.out(s, cut)
            self.mouths.append(Mouth(i, e, s, p[0], d[0] / np.linalg.norm(d[0]), *e.sides(s)))
        self.bands += [Band(edges[k], k, edges[k].s0, edges[k].s1, taper) for k in j.inner]
        self.bands.sort(key=lambda b: b.rank)
        self._beside_ramps()
        self._outline(j)
        self._ragged(j)
        self.hatches: list = []                              # Sperrflächen: (Fläche, Straße, Art), siehe hatch
        self.paths = LineString()                            # alle Wege des Verkehrs (find_hatches)
        self.y = Heights(sorted(self.bands, key=lambda b: b.edge.number), self.mouths, self.polygon.bounds)

    def _beside_ramps(self) -> None:
        """Neben einer Rampe, die eine Spur fortsetzt (junctions._outer_lane), läuft auch das nächste Stück der Straße her."""
        for b in [b for b in self.bands if b.forks and not b.edge.oneway]:
            for (k, way), t in b.taper.items():
                if k == b.number and t.fork:
                    for c in self.bands:
                        if c.edge.street is b.edge.street and c is not b and (c.edge.s0 > b.edge.s1 - 0.05 if way > 0 else c.edge.s1 < b.edge.s0 + 0.05):
                            c.beside.append(t.fork)
        for b in self.bands:
            b.forks += b.beside

    # ---- Fläche ----------------------------------------------------------------------------------------------------------

    def _outline(self, j: Junction) -> None:
        """Fläche bis genau an die Mündungen; ihr Rand in Stücken von Mündung zu Mündung (im Uhrzeigersinn, von oben gesehen)."""
        beyond = []
        for m in self.mouths:
            q = m.p[[0, 2]]
            a, b = q - m.across * (m.left + 0.5), q + m.across * (m.right + 0.5)
            beyond.append(Polygon([a, b, b + m.out * 5, a + m.out * 5]))
        outside = unary_union(beyond)
        ends = [((b.edge.a, b.edge.b)[k], b.axis[k], min(b.left[k], b.right[k])) for b in self.bands for k in ((0, -1) if b.arm is None else (0,) if b.sign > 0 else (-1,))]
        soft = caps(ends) + [g.buffer(0.006, quad_segs=1) for g in j.corners]
        u = unary_union([b.polygon for b in self.bands] + [g.difference(outside) for g in soft])
        for grow in (0.02, -0.04, 0.02):                     # haarfeine Schlitze und Spitzen entfernen
            u = u.buffer(grow, join_style="mitre")
        islands = self._islands(u)
        if islands:
            u = u.difference(unary_union(islands))
        u = max(parts(u), key=lambda g: (sum(g.distance(Point(m.p[[0, 2]])) < 0.05 for m in self.mouths), g.area))
        ring = np.array(u.exterior.coords)[:-1]
        if not u.exterior.is_ccw:
            ring = ring[::-1]
        corner = {}
        for i, m in enumerate(self.mouths):
            for side in (1, -1):
                q = m.corner(side)
                k = int(np.hypot(*(ring - q).T).argmin())
                if np.hypot(*(ring[k] - q)) > 0.05:          # liegt auf einer Kante: dort einfügen
                    line = LineString(np.vstack([ring, ring[:1]]))
                    if line.distance(Point(q)) > 0.05:
                        raise ValueError("Mündung liegt nicht am Rand")
                    at = line.project(Point(q))
                    along = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(np.vstack([ring, ring[:1]]), axis=0).T))])
                    k = int(np.searchsorted(along, at))
                    ring = np.insert(ring, k, q, axis=0)
                    corner = {key: v + (v >= k) for key, v in corner.items()}
                ring[k] = q
                corner[i, side] = k
        # im Uhrzeigersinn kommt an jeder Mündung zuerst die Ecke, die nach außen gesehen links liegt
        order = sorted(range(len(self.mouths)), key=lambda i: corner[i, -1])
        self.order = order
        self.rims = []                                       # Rand von der vorigen Mündung bis zu dieser
        n = len(ring)
        for at, i in enumerate(order):
            a, b = corner[order[at - 1], 1], corner[i, -1]
            chain = ring[[(a + k) % n for k in range((b - a) % n + 1)]] if a != b else ring[[a]]
            self.rims.append(_thin(chain))
        outline = np.vstack(self.rims)
        holes = [np.array(h.coords) for h in u.interiors if Polygon(h).buffer(-1.0).area >= ISLAND or any(g.covers(Polygon(h).representative_point()) for g in islands)]
        self.holes = [_thin(h if h_is_cw(h) else h[::-1]) for h in holes]
        self.polygon = Polygon(outline, self.holes)
        if not self.polygon.is_valid:
            self.polygon = max(parts(self.polygon.buffer(0)), key=lambda g: g.area)

    def _islands(self, area) -> list:
        """Verkehrsinseln: OSM zeichnet Straßen getrennt, wenn zwischen ihnen etwas ist. Umschließen innere Straßen eine Fläche, in der nicht schon ein
        großes Loch bleibt, liegt dort eine Insel; Einbahnstraßen brauchen daneben nur ihre Spur, nicht ihren Seitenstreifen."""
        inner = [b for b in self.bands if b.arm is None and b.s0 == b.edge.s0 and b.s1 == b.edge.s1]
        ends: dict = {}
        for b in inner:
            ends.setdefault(b.edge.a, []).append(b.axis[0])
            ends.setdefault(b.edge.b, []).append(b.axis[-1])
        at = {n: np.mean(p, axis=0) for n, p in ends.items()}
        axes = [LineString(np.vstack([at[b.edge.a], b.axis[1:-1], at[b.edge.b]])) for b in inner]
        res = []
        holes = [Polygon(h) for g in parts(area) for h in g.interiors]
        for face in shapely.get_parts(shapely.polygonize(shapely.get_parts(unary_union(axes)))) if axes else ():
            if any(h.buffer(-1.0).area >= ISLAND and face.intersects(h) for h in holes):
                continue
            taken = []
            for b in self.bands:
                left, right = b.left, b.right
                if b.edge.oneway and b.edge.type.lines:
                    left = np.minimum(left, MARGIN - min(x for x, *_ in b.edge.type.lines))
                    right = np.minimum(right, MARGIN + max(x for x, *_ in b.edge.type.lines))
                taken.append(band(b.p, b.d, left, right))
            for g in parts(face.difference(unary_union(taken)).buffer(-TIP, quad_segs=6).buffer(TIP, quad_segs=6)):
                if g.area >= SMALL:
                    res.append(g)
        return res

    def _own(self, f) -> Band:
        """Straße, zu der ein Stück der Fläche gehört; die Ecken gehören zur unwichtigeren."""
        p = f.representative_point()
        own = next((b for b in self.bands if b.polygon.contains(p)), None)
        if own is None:
            far = np.array([b.polygon.distance(f) for b in self.bands])
            own = self.bands[int(np.flatnonzero(far <= far.min() + 0.5).max())]
        return own

    def _ragged(self, j: Junction) -> None:
        """Asphalt endet nicht an einer geraden Kante, sondern ausgebrochen ein Stück in der Mündung eines Erd- oder Schotterwegs: ``self.apron`` (Fläche),
        ``self.breaks`` (Bruchkanten) und ``self.seams`` (Rand der Straße dahinter), je Punkte und Richtung nach außen."""
        self.apron, self.breaks, self.seams, dusk = Polygon(), [], [], []
        self.dusk, self.dawn = Polygon(), LineString()            # dunkler Streifen davor und sein heller Rand
        hard = [b.polygon for b in self.bands if b.edge.type.kind == "asphalt"]
        self.hard = unary_union(hard)
        if not hard or len(hard) == len(self.bands):
            return
        rng = np.random.default_rng(abs(min(int(n) for n in j.nodes)))
        free = self.polygon.difference(unary_union([LineString([m.corner(-1), m.corner(1)]).buffer(1.0) for m in self.mouths]))
        rims = shapely.line_merge(unary_union([shapely.intersection(shapely.boundary(self.hard), self.polygon.buffer(-0.02))]))
        for line in shapely.get_parts(rims):
            if line.geom_type != "LineString" or line.length < 1.0:
                continue
            t = np.linspace(0, 1, max(8, int(line.length / 0.1)) + 1)
            p = shapely.get_coordinates(shapely.line_interpolate_point(line, t, normalized=True))
            d = shapely.get_coordinates(shapely.line_interpolate_point(line, np.minimum(t * line.length + 0.5, line.length))) \
                - shapely.get_coordinates(shapely.line_interpolate_point(line, np.maximum(t * line.length - 0.5, 0)))
            n = right_of(d / np.maximum(np.hypot(*d.T), 1e-9)[:, None])
            at = len(t) // 2
            if self.hard.contains(Point(p[at] + n[at] * 0.1)):
                n = -n
            if self._own(Point(p[at] + n[at] * 0.3)).edge.type.kind == "asphalt":
                continue
            s = t * line.length
            deep = APRON[0] + (APRON[1] - APRON[0]) * np.sin(np.pi * t) + _notched(s, rng)
            out = p + n * deep[:, None]
            piece = shapely.intersection(Polygon(np.vstack([p - n * 0.05, out[::-1]])).buffer(0), free).difference(self.hard)
            piece = max(parts(piece), key=lambda g: g.area, default=None)
            if piece is None or piece.area < 0.5:
                continue
            self.apron = self.apron.union(piece)
            self.seams.append((p, n))
            wave = DUSK[0] + np.interp(s, np.arange(-1, s[-1] + 1.4, 0.45), rng.uniform(-DUSK[1], DUSK[1], len(np.arange(-1, s[-1] + 1.4, 0.45))))
            far = LineString((out + n * wave[:, None])[::2]).simplify(0.005)
            dusk.append(shapely.intersection(Polygon(np.vstack([p - n * 0.05, shapely.get_coordinates(far)[::-1]])).buffer(0), free))
            # was weder an der Straße noch am Rand liegt, ist Bruchkante
            edge = shapely.boundary(piece).difference(unary_union([self.hard.buffer(0.03), shapely.boundary(self.polygon).buffer(0.03)]))
            for c in shapely.get_parts(shapely.line_merge(edge)):
                if c.length > 0.1:
                    q = shapely.get_coordinates(c)
                    e = np.gradient(q, axis=0)
                    m = right_of(e / np.maximum(np.hypot(*e.T), 1e-9)[:, None])
                    k = len(q) // 2
                    mid = (q[k - 1] + q[k]) / 2
                    if piece.contains(Point(mid + m[k] * 0.02)):
                        m = -m
                    self.breaks.append((q, m))

        if dusk:
            self.dusk = unary_union(dusk).difference(unary_union([self.hard, self.apron]))
            self.dawn = shapely.boundary(self.dusk).difference(unary_union([self.hard.buffer(0.03), self.apron.buffer(0.03), shapely.boundary(self.polygon).buffer(0.03)]))

    def shade(self, q: np.ndarray) -> np.ndarray:
        """Helligkeit der Erde oder des Schotters: dunkel an der Bruchkante, 128 ist normal."""
        p = shapely.points(q)
        near, far = shapely.distance(self.apron, p), shapely.distance(self.dawn, p)
        inside = (shapely.distance(self.dusk, p) < 0.002) & (far > 0.002)
        return np.where(inside, DARK + (128 - DARK) * near / np.maximum(near + far, 1e-6), 128).round()

    def step(self, q: np.ndarray) -> np.ndarray:
        """So viel liegt der Asphalt in der Mündung eines unbefestigten Wegs über der Fläche."""
        if self.apron.is_empty:
            return np.zeros(len(q))
        p = shapely.points(q)
        on = shapely.distance(self.apron, p) < 0.002
        return np.where(on, STEP * np.clip(shapely.distance(self.hard, p) / 0.6, 0, 1) * np.clip(shapely.distance(shapely.boundary(self.polygon), p) / 0.4, 0, 1), 0.0)

    def crumble(self) -> tuple | None:
        """Bruchkante des Asphalts hinunter zur Erde (Punkte [x, y, z, u, v, Helligkeit], Dreiecke)."""
        verts, tris = [], []
        for q, n in self.breaks:
            b = self._paved(q[len(q) // 2])
            s, side = b.local(q)
            tiles, scale = b.tiles, b.scale
            u, y, o = self._beyond(side, tiles), self.y(q), len(verts)
            low = q + n * CRUMBLE
            for a, h, c, w, v in zip(q, y + self.step(q), low, u, (s + b.phase) * scale):
                verts += [[a[0], h, a[1], w, v, SHADE[0]], [c[0], 0.0, c[1], w + 0.003, v, SHADE[1]]]
            for i, h in enumerate(self.y(low)):
                verts[o + 2 * i + 1][1] = h + 0.002
            tris += [t for i in range(o, o + 2 * len(q) - 2, 2) for t in ([i, i + 1, i + 3], [i, i + 3, i + 2])]
        return (np.array(verts), np.array(tris, int)) if tris else None

    @staticmethod
    def _beyond(side: np.ndarray, tiles: tuple) -> np.ndarray:
        """Bildlage quer auf dem Stück in der Mündung: Das Bild läuft hinter dem Rand der Straße weiter."""
        x, u = np.array(tiles).T
        return np.where(side < x[0], u[0] + (side - x[0]) * (u[1] - u[0]) / (x[1] - x[0]), np.where(side > x[-1], u[-1] + (side - x[-1]) * (u[-1] - u[-2]) / (x[-1] - x[-2]), np.interp(side, x, u)))

    def arrows(self) -> tuple | None:
        """Pfeile der Abbiegespuren (Punkte [x, y, z, u, v], Dreiecke), vor der Kreuzung in zwei Reihen, wenn Platz ist."""
        verts, tris = [], []
        for m, (k, sign), stop, cut in zip(self.mouths, self.junction.arms, self.junction.stop, self.junction.cuts):
            turns = turns_at(self.junction, self.edges_, (k, sign))
            band = next((b for b in self.bands if b.arm == m.arm), None)
            if turns is None or band is None or m.edge.type.kind != "asphalt":
                continue
            middle = [x for x in (-x for x in m.edge.type.back)] if sign > 0 else list(m.edge.type.lanes)      # rechts in Fahrtrichtung
            for away in ARROWS:
                if stop + away + 3 > cut:
                    break
                for x0, lane in zip(middle, turns):
                    tri = arrow(lane)
                    if not len(tri):
                        continue
                    x, y = tri.reshape(-1, 2).T
                    d = stop + away - y                            # Meter vom Knoten
                    q = band.at(m.edge.s0 + d if sign > 0 else m.edge.s1 - d, (x0 + x) * -sign)
                    if not shapely.contains_xy(self.polygon, *q.T).all():
                        continue
                    o = len(verts)
                    # überall dieselbe weiße Stelle aus der Mitte einer Linie
                    verts += np.column_stack([q[:, 0], self.y(q) + LIFT, q[:, 1], 0.031 + 0.01 * x, 0.2 + 0.01 * y]).tolist()
                    tris += [[i, i + 1, i + 2] for i in range(o, o + len(q), 3)]
        return (np.array(verts), np.array(tris, int)) if tris else None

    def find_hatches(self, ways: list) -> None:
        """Sperrflächen: was zwischen den Fahrspuren frei bleibt, hinter Linksabbiegespuren und im Keil zwischen zwei Fahrbahnen, die sich trennen oder
        vereinen. ``ways``: alle Wege des Verkehrs."""
        self.paths = shapely.union_all([LineString(w[:, [0, 2]]) for w, *_ in ways]) if ways else LineString()
        bands = [b for b in self.bands if b.edge.type.kind == "asphalt" and b.edge.type.lines]
        if len(self.mouths) < 3 or not ways:
            return
        rim = unary_union([LineString(r) for r in [*self.rims, *self.holes] if len(r) > 1])
        trunk = next((b for b in bands if not b.edge.oneway), None) if split(self.junction, self.edges_) else None
        lane, tip = (1.75, 0.68) if trunk else (LANE, 0.5)        # im Keil bis an die Randlinien der Äste, von da an, wo sie breiter wird als die Mittellinie
        free = self.polygon.buffer(-0.5).difference(unary_union([LineString(w[:, [0, 2]]).buffer(lane, quad_segs=4) for w, *_ in ways]))
        for g in parts(free.buffer(-tip).buffer(tip, quad_segs=3)):
            if g.area < LEAST or g.geom_type != "Polygon" or g.interiors:
                continue
            c = np.array(g.representative_point().coords)
            behind = next((b for b in bands if any(k == b.number and t.drift for (k, _), t in b.taper.items()) and b.polygon.intersection(g).area > 0.7 * g.area), None)
            if behind is not None:
                _, side = behind.local(np.array(g.exterior.coords))
                room = max(abs(TYPES[t.other].divider) for (k, _), t in behind.taper.items() if k == behind.number and t.drift)
                if np.abs(side).max() < room + 0.6:          # nur zwischen den beiden Richtungen
                    self.hatches.append((g, behind, True))
                continue
            if trunk:                                        # Keil vor der Insel, wo sich eine Straße mit Gegenverkehr teilt
                if max(float(shapely.distance(b.polygon, g)) for b in bands if b.edge.oneway) < 2.5:
                    h = self._to_nose(g, trunk, rim)
                    if h is not None and h.exterior.intersection(rim.buffer(0.8)).length < 0.35 * h.exterior.length:
                        self.hatches.append((h, trunk, True))
                continue
            near = sorted(bands, key=lambda b: float(shapely.distance(b.polygon, g.centroid)))[:2]
            if len(near) < 2 or near[0].edge.street is near[1].edge.street or not all(b.edge.oneway for b in near):
                continue
            t = [b.d[b.tree.query(c)[1][0]][[0, 2]] for b in near]
            if t[0] @ t[1] < WEDGE * np.hypot(*t[0]) * np.hypot(*t[1]):
                continue
            b = min(near, key=lambda b: b.rank)
            g = self._to_nose(g, b, rim)
            if g is not None and g.exterior.intersection(rim.buffer(0.8)).length < 0.35 * g.exterior.length:
                self.hatches.append((g, b, False))

    @staticmethod
    def _to_nose(g, b: Band, rim):
        """Keil nur bis zur Spitze der Grasfläche, nicht weiter in die Seitenstreifen; None, wenn nichts bleibt."""
        q = shapely.get_coordinates(shapely.segmentize(g.exterior, 0.5))
        s = b.local(q)[0]
        at = s[shapely.distance(rim, shapely.points(q)) < 1.3]
        if not len(at):
            return g
        tip = s.min() if at.mean() > (s.min() + s.max()) / 2 else s.max()
        nose = at[np.abs(at - tip).argmin()]
        if abs(nose - tip) < 3:
            return None
        far = 12.0
        t = np.linspace(min(tip, nose), max(tip, nose), max(2, int(abs(nose - tip)) + 1))
        zone = Polygon(np.vstack([b.at(t, -b.edge.type.left - far), b.at(t, b.edge.type.right + far)[::-1]])).buffer(0)
        return max((p for p in parts(g.intersection(zone).buffer(-0.5).buffer(0.5, quad_segs=3)) if p.geom_type == "Polygon" and p.area >= LEAST), key=lambda p: p.area, default=None)

    def hatch(self) -> tuple | None:
        """Schräge Streifen der Sperrflächen (Punkte [x, y, z, u, v], Dreiecke). Sie weisen in Fahrtrichtung zurück auf die Spur daneben, im Keil als Pfeilwinkel."""
        verts, tris = [], []
        for g, b, between in self.hatches:
            s, x = b.local(np.array(g.exterior.coords))
            run = 1 / np.tan(np.radians(SLANT))
            wide, step = BAR / np.sin(np.radians(SLANT)), PERIOD / np.sin(np.radians(SLANT))
            lo, hi = x.min() - 0.5, x.max() + 0.5
            if between:                                      # Gegenverkehr links, eigene Spur rechts: eine Richtung genügt beiden
                legs = [(lo, hi, 1.0)]
            else:
                middle = float(b.local(np.array(g.centroid.coords))[1][0])
                legs = [(lo, middle, -1.0), (middle, hi, 1.0)]
            first = s.min() - (hi - lo) * run - step
            bars = []
            for a, c, lean in legs:
                t = np.linspace(0, 1, 8)
                across_ = a + (c - a) * t
                lag = (across_ - (a if lean > 0 else c)) * lean * run
                for at in np.arange(np.floor(first / step) * step, s.max() + step, step):
                    row = np.concatenate([at + lag, (at + lag + wide)[::-1]])
                    if row.max() < b.s[0] - 20 or row.min() > b.s[-1] + 20:
                        continue
                    bars.append(Polygon(b.at(row, np.concatenate([across_, across_[::-1]]))).buffer(0))
            for p in parts(unary_union(bars).intersection(g.buffer(-0.05))):
                if p.geom_type != "Polygon" or p.area < 0.15:
                    continue
                t = shapely.get_coordinates(shapely.get_parts(shapely.constrained_delaunay_triangles(_gridded(p, 3.0)))).reshape(-1, 4, 2)[:, :3]
                q = t.reshape(-1, 2)
                o = len(verts)
                verts += np.column_stack([q[:, 0], self.y(q) + LIFT, q[:, 1], np.full(len(q), 0.031), np.full(len(q), 0.2)]).tolist()
                tris += [[i, i + 1, i + 2] for i in range(o, o + len(q), 3)]
        return (np.array(verts), np.array(tris, int)) if tris else None

    def _paved(self, p) -> Band:
        """Nächste Asphaltstraße."""
        return min((b for b in self.bands if b.edge.type.kind == "asphalt"), key=lambda b: b.polygon.distance(Point(p)))

    def tracks(self, ways: list) -> tuple | None:
        """Schmutz über der Naht und was Fahrzeuge von unbefestigten Wegen auf den Asphalt ziehen, entlang ihrer Fahrlinien ``ways`` [(Punkte [x, y, z], Art der ersten, der letzten Straße)]:
        (Punkte [x, y, z, u, v, Deckung], Dreiecke)."""
        verts, tris = [], []

        def strip(rows, u, vs, covers):
            """Streifen aus mehreren Punktreihen, neben der Fahrbahn unsichtbar."""
            o, w = len(verts), len(rows)
            ys = [self.y(q) + self.step(q) + LIFT * 1.5 for q in rows]
            covers = [np.where(shapely.contains_xy(self.polygon, *q.T), c, 0) for q, c in zip(rows, covers)]
            for i in range(len(u)):
                verts.extend([q[i, 0], y[i], q[i, 1], u[i], v, c[i]] for q, y, v, c in zip(rows, ys, vs, covers))
            for i in range(o, o + w * (len(u) - 1), w):
                for k in range(i, i + w - 1):
                    tris.extend([[k, k + 1, k + w + 1], [k, k + w + 1, k + w]])

        for p, n in self.seams:
            size = float(np.hypot(*np.diff(p, axis=0).T).sum())
            line = LineString(p)
            mid = np.array(line.interpolate(size / 2).coords[0])
            out = n[len(n) // 2]
            way = right_of(out[None])[0]
            for at, length, hard, soft, turn, v0, v1, cover in STAINS:
                length = min(length, 1.1 * size)
                s = np.linspace(-length / 2, length / 2, int(np.ceil(length / 0.6)) + 1)
                fade = np.clip((length / 2 - np.abs(s)) / 0.8, 0, 1)
                x = np.linspace(hard, soft, 9)
                rows = [mid + way * (at * size + s)[:, None] + out * (k + turn * s / 2)[:, None] for k in x]
                ends = np.clip(np.minimum(x - hard, soft - x) / 0.5, 0, 1)
                strip(rows, s / length + 0.5, np.linspace(v0, v1, len(x)), [cover * fade * e for e in ends])
        for number, (path, first, last) in enumerate(ways):
            if (first == "asphalt") == (last == "asphalt"):
                continue
            line = LineString((path if first != "asphalt" else path[::-1])[:, [0, 2]])
            at = np.arange(0, line.length, 0.25)
            on = shapely.contains(self.hard, shapely.line_interpolate_point(line, at))
            if not on.any():
                continue
            zero = at[np.argmax(on)]                                      # hier beginnt der Asphalt
            a, c = max(0.0, zero - TRACKS[0]), min(line.length, zero + TRACKS[1])
            if c - zero < 2.0:
                continue
            s = np.linspace(a, c, int(np.ceil((c - a) / 0.8)) + 1)
            p = shapely.get_coordinates(shapely.line_interpolate_point(line, s))
            d = shapely.get_coordinates(shapely.line_interpolate_point(line, np.minimum(s + 0.3, line.length))) - shapely.get_coordinates(shapely.line_interpolate_point(line, np.maximum(s - 0.3, 0)))
            n = right_of(d / np.maximum(np.hypot(*d.T), 1e-9)[:, None])
            cover = DIRTY * np.minimum(np.clip((s - a) / max(zero - a, 0.5), 0, 1), np.clip((c - s) / (0.6 * (c - zero)), 0, 1))
            cover[0] = cover[-1] = 0
            x = np.linspace(-WHEELS, WHEELS, 7)
            v0, v1 = ACROSS[number % 2]
            strip([p + n * k for k in x], ALONG[0] + (ALONG[1] - ALONG[0]) * (s - a) / sum(TRACKS), np.linspace(v0, v1, len(x)), [cover] * len(x))
        return (np.array(verts), np.array(tris, int)) if tris else None

    # ---- Netz ------------------------------------------------------------------------------------------------------------

    def faces(self) -> list:
        """Zerlegung der Fläche in Stücke, die je zu einem Band gehören und deren Ecken überall zusammenpassen: [(Polygon, Band)]."""
        lines = [shapely.boundary(self.polygon)]
        inner = self.polygon.buffer(-0.05, join_style="mitre")
        ring = lines[0]
        # wo keine Straße liegt oder eine breiter ist als ihr Bild, braucht das Netz die Knicke des gespiegelten Bilds
        plain = [band(b.p, b.d, -b.tiles[0][0] * b.stretch(-1), b.tiles[-1][0] * b.stretch(1)).buffer(0.02) for b in self.bands]
        nobody, above = inner.difference(unary_union(plain)), Polygon()
        for b, picture in zip(self.bands, plain):
            beside = unary_union([nobody, b.polygon.intersection(inner).difference(unary_union([above, picture.buffer(-0.06)]))])
            above = above.union(b.polygon)
            cuts = []
            tiles = b.tiles
            sides = [-b.left, b.right] + [x * b.stretch(x) for x, _ in tiles[1:-1]]
            sides += [np.clip(x, -b.left, b.right) for x in b.sliding(b.s)]       # Knicke des Bilds, das zur Spur davor wandert
            for side in sides:
                cuts.append(LineString(b.axis + b.n * side[:, None]).simplify(0.01))
            n = max(1, int(np.ceil((b.s1 - b.s0) / SECTION)))
            for i in np.unique(np.linspace(0, len(b.s) - 1, n + 1).round().astype(int)):
                cuts.append(LineString([b.axis[i] - b.n[i] * (b.left[i] + 0.3), b.axis[i] + b.n[i] * (b.right[i] + 0.3)]))
            if b.edge.type.kind == "gravel" and b.arm is not None:          # Fahrspuren laufen in der Kreuzung aus
                end = b.s1 - RUTS if b.sign > 0 else b.s0 + RUTS
                cuts.append(LineString(b.at([end, end], np.array([-b.left[0], b.right[0]]))))
                a, c = sorted((end, b.s1 if b.sign > 0 else b.s0))
                cuts += [LineString(b.at([a, c], x)) for x, _ in GRAVEL[1:-1]]
            lo, hi = tiles[0][0], tiles[-1][0]
            folds = [LineString(b.axis + b.n * (x * b.stretch(x))[:, None]).simplify(0.01) for x in [2 * hi - t for t, _ in tiles[:-1]] + [2 * lo - t for t, _ in tiles[1:]]]
            folds += [LineString(b.axis + b.n * x).simplify(0.01) for x, w in ((lo, -b.left), (hi, b.right)) if np.abs(w - x * b.stretch(x)).max() > 0.1]
            for g in [*shapely.get_parts(shapely.intersection(np.array(cuts), inner)), *shapely.get_parts(shapely.intersection(np.array(folds), beside))]:
                if g.geom_type != "LineString" or g.length < 0.01:
                    continue
                q = np.array(g.coords)
                for k in (0, -1):                                          # bis an den Rand
                    x = ring.interpolate(ring.project(Point(q[k])))
                    if x.distance(Point(q[k])) < 0.4:
                        q = np.vstack([[x.coords[0]], q]) if k == 0 else np.vstack([q, [x.coords[0]]])
                lines.append(LineString(q))
        lines += [shapely.boundary(g) for g in [*parts(self.apron), *parts(self.dusk)]]
        net = shapely.union_all(np.array(lines), grid_size=0.001)
        res = []
        ground = self.polygon.buffer(0.01)
        for f in shapely.get_parts(shapely.polygonize(shapely.get_parts(net))):
            p = f.representative_point()
            if f.area < 1e-5 or not ground.contains(p):
                continue
            res.append((f, self._paved(p) if self.apron.contains(p) else self._own(f)))
        return res

    def ruts(self, b: Band, s: np.ndarray, side: np.ndarray) -> np.ndarray:
        """Vertiefung der Fahrspuren einer Schotterstraße nahe ihrer Mündung."""
        if b.edge.type.kind != "gravel" or b.arm is None:
            return np.zeros(len(s))
        deep = np.interp(side, [x for x, _ in GRAVEL], [y for _, y in GRAVEL])
        return deep * np.clip(1 - np.abs(s - (b.s1 if b.sign > 0 else b.s0)) / RUTS, 0, 1)

    def pavement(self) -> dict:
        """Netze je Belag: {asphalt | gravel | earth: (Punkte [x, y, z, u, v], Dreiecke)}. Erde und Schotter vor einer Bruchkante haben dazu ihre Helligkeit."""
        mesh: dict = {}
        for f, b in self.faces():
            over = self.apron.contains(f.representative_point())
            kind = b.edge.type.kind
            tri = shapely.get_parts(shapely.constrained_delaunay_triangles(f))
            q = shapely.get_coordinates(tri).reshape(-1, 4, 2)[:, :3].reshape(-1, 2)
            mesh.setdefault(kind, []).append((q, b, over))
        res = {}
        for kind, items in mesh.items():
            index: dict = {}
            verts, tris = [], []
            for q, b, over in items:
                s, side = b.local(q)
                tiles, scale = b.tiles, b.scale
                u = (self._beyond if over else across)(side / b.stretch(side, b.tree.query(q)[1]), tiles)
                if kind == "asphalt" and not over:
                    u = b.slide(s, side, u)
                y = self.y(q) + self.ruts(b, s, side) + (self.step(q) if kind == "asphalt" else 0)
                ids = []
                for x, h, a, v in zip(q, y, u, (s + b.phase) * scale):
                    key = (round(x[0], 3), round(x[1], 3), id(b), over)
                    if key not in index:
                        index[key] = len(verts)
                        verts.append([x[0], h, x[1], a, v])
                    ids.append(index[key])
                tris += [ids[i:i + 3] for i in range(0, len(ids), 3) if len(set(ids[i:i + 3])) == 3]
            verts = np.array(verts)
            if kind != "asphalt" and not self.dusk.is_empty:
                verts = np.column_stack([verts, self.shade(verts[:, [0, 2]])])
            res[kind] = (verts, np.array(tris, int))
        return res

    # ---- Rand ------------------------------------------------------------------------------------------------------------

    def verge(self, around: list) -> None:
        """Bankett an allen Rändern, in den Inseln Gras: ``self.verges`` je Rand (Punkte innen, außen, Breite). ``around``: Flächen anderer
        Straßen auf gleicher Höhe, an denen es schmaler wird."""
        edge = shapely.boundary(self.polygon)
        others = unary_union(around) if around else None
        self.verges, self.paving, self.stops = [], [], {}    # stops: Ende jedes Gehwegs an Bordstein und Außenkante
        walked = any(b.edge.street.road.get("walks") for b in self.bands)
        found = [self._walks_at(rim) if walked else None for rim in self.rims]
        over = self._driveways(found) if walked else {}
        rims = []
        for k, rim in enumerate(self.rims):
            ends = (self.mouths[self.order[k - 1]].across, -self.mouths[self.order[k]].across)
            paved = self._paved_rim(*found[k], ends, edge, others, {key[1:]: v[0] for key, v in over.items() if key[0] == k}, k) if found[k] else (rim, self.y(rim), np.zeros(len(rim), bool))
            rims.append((*paved, ends))
        self._across(over)
        if self.paving:
            edge = unary_union([edge, *(LineString(r) for r, *_ in rims if len(r) > 1)])
        self.verge_y, self.walked = [], []                   # je Rand: Höhe, und wo er hinter einem Gehweg liegt
        for rim, y, on, ends in rims:
            out, wide = _outward(rim, ends, edge, others)
            if on.any():                                     # Knicke an den Kanten des Gehwegs: auf Gehrung, sonst liefe die Außenkante zurück
                d = np.diff(rim, axis=0)
                d /= np.maximum(np.hypot(*d.T), 1e-9)[:, None]
                wide[1:-1] *= 1 / np.sqrt(np.maximum((1 + (d[1:] * d[:-1]).sum(axis=1)) / 2, 0.25))
                out = rim + (out - rim) * (wide / np.maximum(np.hypot(*(out - rim).T), 1e-9))[:, None]
            self.verges.append((rim, out, wide))
            self.verge_y.append(y)
            self.walked.append(on)
        for hole in self.holes:
            self.verges.append((hole, *_outward(hole, None, edge, others)))
            self.verge_y.append(self.y(hole))
            self.walked.append(np.zeros(len(hole), bool))

    # ---- Gehwege ---------------------------------------------------------------------------------------------------------

    def _walks_at(self, rim: np.ndarray) -> tuple | None:
        """Punkte eines Rands, die Stücke davon mit Gehweg [erster, letzter] und je Punkt (Straße, Stelle, Seite)."""
        if len(rim) < 2:
            return None
        q = shapely.get_coordinates(shapely.segmentize(LineString(rim), 1.0))
        has, spot = np.zeros(len(q), int), [None] * len(q)   # 1 Gehweg, −1 keiner, 0 Ecke
        for b in self.bands[::-1]:                           # die wichtigste zuletzt
            if b.edge.type.kind != "asphalt":
                continue
            s, x = b.local(q)
            side = np.where(x > 0, np.interp(s, b.s, b.right), np.interp(s, b.s, b.left))
            on = (np.abs(np.abs(x) - side) < 0.15) & (s > b.s0 - 0.05) & (s < b.s1 + 0.05)
            walk = walks.along(b.edge.street, s, x > 0)
            has = np.where(on, np.where(walk, 1, -1), has)
            for i in np.flatnonzero(on & walk):
                spot[i] = b, float(s[i]), float(x[i])
        known = np.flatnonzero(has)
        for i, k in zip(known, known[1:]):                   # um eine Ecke nur, wo beide Straßen einen haben
            has[i + 1:k] = 1 if has[i] == has[k] == 1 else -1
        runs = [(i, k) for i, k in _spans(has == 1) if np.hypot(*np.diff(q[i:k + 1], axis=0).T).sum() > 1.5]
        return (q, runs, spot) if runs else None

    def _driveways(self, found: list) -> dict:
        """Wo der Gehweg über die Mündung einer Zufahrt (ohne Fahrbahnmarkierung) abgesenkt weiterläuft: {(Rand, Stück, 0 Anfang oder 1 Ende): (Straße, Stelle,
        Seite), Gegenstück}. Reststücke zwischen zwei Mündungen entfallen."""
        def ends():
            """Enden mitten auf einem Rand, die an einer Ecke liegen."""
            for k, here in enumerate(found):
                for z, (i, n) in enumerate(here[1] if here else ()):
                    for end, at, rest in ((0, i, here[0][:i + 1][::-1]), (1, n, here[0][n:])):
                        if here[2][at] and len(rest) > 1:
                            yield (k, z, end), here[2][at], self._reach(rest, here[2][at]) is not None
        pairs, all_ = {}, list(ends())
        for key, (b, s, x), turns in all_:
            near = [(abs(t - s), other, c, t, w, on) for other, (c, t, w), on in all_ if other[2] != key[2] and other[:2] != key[:2] and c.edge.street is b.edge.street and w * x > 0
                    and (t - s) * x * (1 if key[2] else -1) < 0]
            if near and min(near, key=lambda g: g[0])[0] < walks.MOUTH:
                far, other, c, t, w, on = min(near, key=lambda g: g[0])
                side = LineString(np.vstack([b.at(np.array([s]), x), b.at(np.array([(s + t) / 2]), (x + w) / 2 + np.sign(x) * 0.5), c.at(np.array([t]), w)]))
                mouths = [g.edge.type for g in self.bands if g.edge.street is not b.edge.street and g.polygon.distance(side) < 0.5]
                if far > 0.5 and turns and on and mouths and not any(g.lines for g in mouths):
                    pairs[key] = (b, s, x), other
        pairs = {k: v for k, v in pairs.items() if pairs.get(v[1], (None, None))[1] == k}
        for k, here in enumerate(found):
            if here:
                q, runs, spot = here
                keep = [z for z, (i, n) in enumerate(runs) if i == 0 or n == len(q) - 1 or (k, z, 0) in pairs or (k, z, 1) in pairs
                        or np.hypot(*np.diff(q[i:n + 1], axis=0).T).sum() > walks.SHORTEST + walks.WIDTH]
                moved = {z: n for n, z in enumerate(keep)}
                found[k] = (q, [runs[z] for z in keep], spot) if keep else None
                if len(keep) < len(runs):
                    def new(key):
                        return (k, moved[key[1]], key[2]) if key[0] == k else key
                    pairs = {new(key): (v[0], new(v[1])) for key, v in pairs.items()}
        return pairs

    @staticmethod
    def _reach(q: np.ndarray, spot: tuple) -> tuple | None:
        """Wo ein Rand, der von der Straße ``spot`` abbiegt, die Außenkante ihres Gehwegs kreuzt: (Nummer des ersten Punkts dahinter, Kreuzungspunkt)."""
        b, _, x = spot
        far = b.local(q)[1] * np.sign(x) - abs(x)
        out = np.flatnonzero(far >= walks.WIDTH)
        if not len(out) or out[0] == 0:
            return None
        k = int(out[0])
        u = (walks.WIDTH - far[k - 1]) / max(far[k] - far[k - 1], 1e-6)
        return k, q[k - 1] + (q[k] - q[k - 1]) * u

    def _paved_rim(self, q: np.ndarray, runs: list, spot: list, ends, edge, others, over: dict, number: int) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """Rand samt Gehwegen (``self.paving``: Bordsteinkante, Außenkante, Höhe der Straße und des Gehwegs darüber, Lage längs): Punkte, Höhe und ob sie außen
        an einem liegen. ``over``: (Stück, 0 Anfang oder 1 Ende), wo er über eine Zufahrt weiterläuft."""
        y, out, height, walked, last = self.y(q), [], [], [], 0

        def put(p, h, on):
            out.append(np.atleast_2d(p)), height.append(np.atleast_1d(h)), walked.append(np.full(len(np.atleast_2d(p)), on))
        for z, (i, k) in enumerate(runs):
            kerb = q[i:k + 1]
            m = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(kerb, axis=0).T))])
            first, final = i == 0, k == len(q) - 1
            a, b = over.get((z, 0)), over.get((z, 1))
            d = np.array([kerb[1] - kerb[0], kerb[-1] - kerb[-2]])
            n = np.column_stack([d[:, 1], -d[:, 0]]) / np.hypot(*d.T)[:, None]
            rim, wide = _outward(kerb, (ends[0] if first else n[0], ends[1] if final else n[1]), edge, others, walks.WIDTH)
            # ein freies Ende läuft schräg aus und senkt sich auf die Straße
            free = np.minimum(np.where(first or a is not None, np.inf, m), np.where(final or b is not None, np.inf, m[-1] - m))
            rim = kerb + (rim - kerb) * (np.minimum(wide, free + 0.02) / np.maximum(wide, 1e-6))[:, None]
            up = walks.LEVEL + (walks.KERB - walks.LEVEL) * np.clip(free / walks.LOWER, 0, 1)
            at, to = spot[i], spot[k]
            turn = -1.0 if at and to and at[0].edge.street is to[0].edge.street and to[1] < at[1] else 1.0
            self.stops[number, z, 0], self.stops[number, z, 1] = (kerb[0], rim[0]), (kerb[-1], rim[-1])
            self.paving.append([kerb, rim, y[i:k + 1], up, (at[1] if at else 0.0) + turn * m])
            if a:                                            # von der Seitenstraße an die Außenkante
                j, p = self._reach(q[:i + 1][::-1], a)
                before = [n for n in range(last, i - j + 1) if n == last or np.hypot(*(q[n] - p)) > 1.5]        # nichts dicht neben dem Knick
                put(q[before], y[before], False)
                put(p, self.y(p[None]), False)
                put(p, self.y(p[None]) + walks.LEVEL, True)
            elif i > last:
                put(q[last:i], y[last:i], False)
            put(rim, y[i:k + 1] + up, True)
            last = k + 1
            if b:
                j, p = self._reach(q[k:], b)
                put(p, self.y(p[None]) + walks.LEVEL, True)
                put(p, self.y(p[None]), False)
                last = next((n for n in range(k + j, len(q)) if np.hypot(*(q[n] - p)) > 1.5), len(q) - 1)
        if last < len(q):
            put(q[last:], y[last:], False)
        out, height, walked = np.vstack(out), np.concatenate(height), np.concatenate(walked)
        apart = np.append(True, np.hypot(*np.diff(out, axis=0).T) > 0.02)
        if not apart[-1]:
            apart[np.flatnonzero(apart)[-1]], apart[-1] = False, True
        out, height, walked = out[apart], height[apart], walked[apart]
        need = shapely.distance(shapely.multipoints(shapely.get_coordinates(shapely.simplify(LineString(out), 0.01))), shapely.points(out)) < 1e-6
        need |= np.append(True, np.diff(walked.astype(int)) != 0) | np.append(np.diff(walked.astype(int)) != 0, True)
        keep, far = np.zeros(len(out), bool), 0.0           # wie _thin: nur was die Form braucht, mindestens alle EDGE m
        for i, step in enumerate(np.append(0.0, np.hypot(*np.diff(out, axis=0).T))):
            far += step
            if need[i] or far > EDGE - 1.0:
                keep[i], far = True, 0.0
        return out[keep], height[keep], walked[keep]

    def _across(self, over: dict) -> None:
        """Der abgesenkte Gehweg über die Zufahrten."""
        for key, ((b, s, x), other) in over.items():
            if key[2] == 0:
                continue
            _, t, z = over[other][0]
            at, u = np.linspace(s, t, max(2, int(abs(t - s) / 0.5) + 1)), np.linspace(0, 1, max(2, int(abs(t - s) / 0.5) + 1))
            line, way = b.edge.street.at(at)
            right = right_of(way[:, [0, 2]] / np.maximum(np.hypot(*way[:, [0, 2]].T), 1e-9)[:, None])
            kerb = line[:, [0, 2]] + right * (x + (z - x) * u)[:, None]
            m = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(kerb, axis=0).T))])
            up = walks.LEVEL + (walks.KERB - walks.LEVEL) * np.clip(1 - np.minimum(m, m[-1] - m) / walks.LOWER, 0, 1)
            rim = kerb + right * np.sign(x) * walks.WIDTH
            (kerb[0], rim[0]), (kerb[-1], rim[-1]) = self.stops[key], self.stops[other]
            self.paving.append([kerb, rim, self.y(kerb), up, at, np.clip(np.minimum(m, m[-1] - m) / walks.LOWER, 0, 1)])

    def pavements(self) -> dict:
        """Netze der Gehwege: walk (Oberseite), kerb (Bordstein), je Punkte [x, y, z, u, v, Helligkeit], und gutter (Rinne, ohne Helligkeit)."""
        res = {"walk": ([], []), "kerb": ([], []), "gutter": ([], [])}

        def strip(name, rows):
            verts, tris = res[name]
            o, n, w = len(verts), len(rows[0]), len(rows)
            verts += [list(v) for column in zip(*rows) for v in column]
            tris += [t for i in range(n - 1) for j in range(w - 1) for a in (o + i * w + j,) for t in ([a, a + 1, a + w + 1], [a, a + w + 1, a + w])]
        for kerb, rim, y, up, s, *over in self.paving:
            d = rim - kerb
            size = np.maximum(np.hypot(*d.T), 1e-6)
            n, u = d / size[:, None], s / walks.TILE

            def row(off, high, v, *shade):
                p = kerb + n * np.broadcast_to(off, len(kerb))[:, None]
                return np.column_stack([p[:, 0], y + high, p[:, 1], u, np.broadcast_to(v, len(kerb)), *(np.full(len(kerb), c) for c in shade)])
            strip("kerb", [row(0.0, 0.0, 1.0, 64), row(0.0, up * 0.9, 0.994, 135), row(0.01, up, 0.993, 135), row(np.minimum(0.1, size), up, 0.987, 128)])
            rows = [row(np.minimum(0.1, size), up, 0.987, 128), *(row(size * k / 4, up, 0.993 - walks.SPREAD * size * k / 4, 128) for k in (range(1, 5) if over else (4,)))]
            for r in rows if over else ():                   # über der Fläche der Zufahrt, auch wo die ansteigt
                r[:, 1] = np.maximum(r[:, 1], self.y(r[:, [0, 2]]) * over[0] + y * (1 - over[0]) + up)
            strip("walk", rows)
            g = [np.column_stack([p[:, 0], self.y(p) + LIFT, p[:, 1], np.full(len(p), a), s * 0.193]) for p, a in ((kerb, 0.008), (kerb - n * walks.GUTTER, 0.619))]
            strip("gutter", g)
        return {k: (np.array(v), np.array(f, int)) for k, (v, f) in res.items() if f}

    def kind_at(self, q: np.ndarray) -> np.ndarray:
        """Belag, der dort an den Rand grenzt."""
        far = np.array([shapely.distance(b.polygon, shapely.points(q)) for b in self.bands])
        kinds = np.array([b.edge.type.kind for b in self.bands])
        near = far <= far.min(axis=0) + 0.3
        # Ecken gehören zur unwichtigeren Straße
        kinds = kinds[len(self.bands) - 1 - np.argmax(near[::-1], axis=0)]
        return kinds if self.apron.is_empty else np.where(shapely.distance(self.apron, shapely.points(q)) < 0.05, "asphalt", kinds)

    def edges(self) -> dict:
        """Netze am Rand: verge und an Erdwegen earth_verge (Punkte [x, y, z, u, v, u2, v2, Deckung], Dreiecke; ``self.verge_rims``: Rand jedes Dreiecks), edge und gravel_edge (Punkte [x, y, z, u, v], Dreiecke)."""
        res = {"verge": ([], []), "earth_verge": ([], []), "edge": ([], []), "gravel_edge": ([], [])}

        def strip(name, rows, flags=None):
            """Band aus zwei Punktreihen."""
            verts, tris = res[name]
            o, n = len(verts), len(rows[0])
            verts += [list(v) for pair in zip(*rows) for v in pair]
            for i in range(n - 1):
                if flags is None or flags[i]:
                    k = o + 2 * i
                    tris += [[k, k + 1, k + 3], [k, k + 3, k + 2]]
        self.verge_rims = {"verge": [], "earth_verge": []}
        for k, (rim, out, wide) in enumerate(self.verges):
            s = np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(rim, axis=0).T))])
            y, kind = self.verge_y[k], self.kind_at(rim)
            asphalt = (kind == "asphalt") & ~self.walked[k]
            n = (out - rim) / np.maximum(wide, 1e-6)[:, None]
            inner = np.column_stack([rim[:, 0], y, rim[:, 1], GROUND * rim, np.full(len(s), 1 - BLEND), BLEND * s,
                                     np.where(asphalt, 255, 0)])
            across = np.minimum(wide, 1)
            outer = np.column_stack([out[:, 0], y, out[:, 1], GROUND * out, 1 - BLEND + BLEND * across, BLEND * s,
                                     np.where(asphalt, 255 * np.clip(1 - wide, 0, 1), 0)])
            soil = kind == "earth"
            both = soil[:-1] & soil[1:]
            strip("verge", (inner, outer), ~both)
            if both.any():                                                 # Erde läuft ins Gras aus, an ihren Enden auch längs
                full = np.where(soil & np.append(True, soil[:-1]) & np.append(soil[1:], True), 255, 0)
                strip("earth_verge", [np.column_stack([q[:, 0], y, q[:, 1], GROUND * q, 0.759 + 0.082 * t, s / 15, full * (1 - t)])
                                      for q, t in ((rim, np.zeros(len(s))), (out, across))], both)
            for name, mine, reach, (u0, u1), scale in (("edge", asphalt, DECAL, (0.642, 0.996), 0.133), ("gravel_edge", kind == "gravel", 0.25, (0.933, 0.999), 0.09)):
                flags = mine[:-1] & mine[1:]
                if flags.any():
                    a, b = rim - n * reach, rim + n * np.minimum(reach, wide)[:, None]
                    strip(name, [np.column_stack([q[:, 0], y + LIFT, q[:, 1], np.full(len(s), u), scale * s]) for q, u in ((a, u0), (b, u1))], flags)
            if k >= len(self.rims):                                        # Insel: Gras auf der ganzen Fläche innerhalb des Banketts
                g = Polygon(out).buffer(0)
                for h in parts(g):
                    tri = shapely.get_coordinates(shapely.get_parts(shapely.constrained_delaunay_triangles(_gridded(h)))).reshape(-1, 4, 2)[:, :3].reshape(-1, 2)
                    verts, tris = res["verge"]
                    o = len(verts)
                    # überall der grasige äußerste Rand des Streifens
                    verts += np.column_stack([tri[:, 0], self.y(tri), tri[:, 1], GROUND * tri, np.full(len(tri), 0.999), BLEND * tri[:, 1],
                                              np.zeros(len(tri))]).tolist()
                    tris += [[i, i + 1, i + 2] for i in range(o, o + len(tri), 3)]
            for name, at in self.verge_rims.items():
                at += [k] * (len(res[name][1]) - len(at))
        return {k: (np.array(v), np.array(f, int)) for k, (v, f) in res.items() if f}

    # ---- Linien ----------------------------------------------------------------------------------------------------------

    def lines(self) -> tuple | None:
        """Linien der Straßen in der Kreuzung (Punkte [x, y, z, u, v], Dreiecke). Die wichtigere Straße behält ihre: vor einer Mündung ist die
        Randlinie unterbrochen, neben einer Spur, die abzweigt oder dazukommt, breit gestrichelt. Die der anderen enden an ihr."""
        verts, tris, solids = [], [], []
        closed = unary_union([g for g, *_ in self.hatches]).buffer(0.1 if split(self.junction, self.edges_) else 0.45) if self.hatches else None
        gores = {id(b): closed is not None and closed.intersects(b.polygon) for b in self.bands}          # liegt neben dieser Straße eine Sperrfläche?

        def draw(rows, along):
            """Strich zwischen zwei Punktreihen; ``along``: Meter längs."""
            o = len(verts)
            ys = [self.y(r) + LIFT for r in rows]
            for m in range(len(along)):
                for r, yy, tex in zip(rows, ys, (0.0, 0.0625)):
                    verts.append([r[m, 0], yy[m], r[m, 1], tex, along[m] * 0.2125])
            for m in range(len(along) - 1):
                j = o + 2 * m
                tris.extend([[j, j + 1, j + 3], [j, j + 3, j + 2]])
        order = sorted((b for b in self.bands if b.edge.type.kind == "asphalt"), key=lambda b: b.edge.number)
        ends = [(k, b.edge, s) for b in self.bands if b.arm is not None for k, s in [(b.number, b.sign)]]
        facing = {k for k, e, s in ends if e.oneway and len(ends) == 3 and sum(f.oneway for _, f, _ in ends) == 2 and sum(r for _, f, r in ends if f.oneway) == 0} \
            if len(self.junction.nodes) == 1 else set()
        part = split(self.junction, self.edges_)
        for b in order:
            n = max(2, int((b.s1 - b.s0) / 0.5) + 1)
            s = np.linspace(b.s0, b.s1, n)
            left, right = np.interp(s, b.s, b.left), np.interp(s, b.s, b.right)
            for x0, width, dash in b.edge.type.lines:
                centre = bool(b.edge.type.back) and abs(x0 - b.edge.type.divider) < 0.01         # trennt die beiden Richtungen
                solid = dash == SOLID and not centre
                # verzieht sich die Breite, wandern die Randlinien mit
                came = b.before(s)
                x = np.full(n, x0) + b.drawn_apart(x0, came) + (self._over(b, s) if centre else 0.0) if not solid else right - (b.edge.type.right - x0) if x0 > 0 else -left + (b.edge.type.left + x0)
                if solid:                                    # wechselt die Spurzahl, geht auch ihr Abstand vom Rand stetig aus dem davor über
                    for other, share, side in came:
                        gap = line_margin(other, x0 > 0)
                        if gap is not None and x0 * side >= 0:       # an einer Gabelung nur außen: Innen hat der Stamm keinen Rand
                            x = x + np.sign(x0) * (line_margin(b.edge.type, x0 > 0) - gap) * share
                own = b.edge.type.right - x0                 # am Stamm mit Gegenverkehr so weit vom Rand wie dessen Linie
                margin = own + (0.68 - own) * (b.edge.type.right - right) / max(b.edge.type.right - right.min(), 0.01) if b.number in facing and own < 0.68 else 0.15
                kept = x
                if solid and b.edge.oneway and len(ends) > 2:       # an Gabelungen: die Spur bleibt, nur der Seitenstreifen wird schmaler
                    x = np.where(right < b.edge.type.right, np.minimum(x0, right - margin), x) if x0 > 0 else np.where(left < b.edge.type.left, np.maximum(x0, -left), x)
                    for _, share, side in came:              # ein Ast beginnt an der Randlinie des Stamms
                        x = x + (kept - x) * np.sqrt(share) * (x0 * side >= 0)
                middle = solid and x0 < 0 and b.number in facing
                q = b.at(s, x)
                show = shapely.contains_xy(self.polygon.buffer(-0.05), q[:, 0], q[:, 1]) | (s == b.s0) | (s == b.s1)
                if not solid:
                    show &= right - (b.edge.type.right - max(l[0] for l in b.edge.type.lines)) - x > 2.0
                    if b.edge.type.back and not centre:          # ebenso neben der Mittellinie, wo die Spur daneben erst entsteht
                        show &= np.abs(x - b.edge.type.divider - b.drawn_apart(b.edge.type.divider, came)) > 2.0
                        if part and part[1]:                     # hinter einer Rampe entstehen ihre Spuren erst
                            k = round(abs(x0 - b.edge.type.divider) / WIDE)
                            show &= np.abs(s - (b.edge.s0 if b.sign > 0 else b.edge.s1)) > OPENS * (0.65 if k <= part[1] else 0.3)
                    for other, share, _ in came:                 # erst wo die Spuren auseinander sind, liegt eine Linie zwischen ihnen
                        if b.edge.oneway and len(other.lanes) < len(b.edge.type.lanes):
                            show &= share < 0.5
                broken, wide, beneath, past = (np.zeros(n, bool) for _ in range(4))
                inner = bool(solid and any(x0 * f[0] < 0 for f in b.forks) and not gores[id(b)])      # Randlinie zum anderen Ast einer Gabelung hin, ohne Sperrfläche dazwischen
                for o in order:
                    if o is b or o.edge.number == b.edge.number:
                        continue
                    t, side = o.local(q)
                    d = o.d[o.tree.query(q)[1]][:, [0, 2]]
                    e = b.edge.street.at(s)[1][:, [0, 2]]
                    along = np.abs((d * e).sum(axis=1)) > 0.94 * np.hypot(*d.T) * np.hypot(*e.T)          # etwa in gleicher Richtung
                    on = shapely.contains_xy(o.polygon, q[:, 0], q[:, 1])
                    if middle and o.number in facing:        # die Mittellinie teilt sich in die linken Ränder der beiden Äste
                        continue
                    if solid and o.number in facing and not b.edge.oneway:       # der Rand des Stamms endet, wo er in die Spur des Asts liefe
                        show &= ~(on & (side < o.right[o.tree.query(q)[1]] - 0.35))
                    lo, hi = (min(l[0] for l in o.edge.type.lines), max(l[0] for l in o.edge.type.lines)) if o.edge.type.lines else (-o.edge.type.left, o.edge.type.right)
                    lanes = on & (side > lo - 0.35) & (side < hi + 0.35)
                    if b.fork and b.fork[3] == o.number:     # eine Spur führt auf beide Äste: Ihre Ränder laufen durch, in ihr liegt keine Linie
                        # die breite Strichlinie neben der Ausfahrspur läuft geradeaus weiter, am Rand des linken Asts
                        leads = b.fork[0] < 0 if any(d == EXIT for t in b.taper.values() if t.fork for *_, d in TYPES[t.other].lines) else b.edge.number < o.edge.number
                        if not solid:
                            if not leads and not gores[id(b)]:   # die Leitlinie des anderen Asts beginnt, wo sie sich von ihr löst
                                show &= ~(np.abs(side - (lo if o.fork[0] > 0 else hi)) < PARTED)
                            continue
                        if x0 * b.fork[0] < 0 and not inner:
                            node = next(b.edge.s0 if way > 0 else b.edge.s1 for (k, way), t in b.taper.items() if k == b.number and t.fork)
                            start = o.local(b.at(np.array([node]), x0))[1][0]
                            show &= ~(lanes & (np.abs(side - start) < LANE))
                    else:
                        leads = b.edge.number < o.edge.number
                    if inner and o.forks and along.any():    # läuft hinter der Spitze weiter, bis sie die des anderen Asts trifft
                        rim = b.at(s, np.where(x0 > 0, right, -left) + np.sign(x0) * 0.12)
                        behind = shapely.distance(o.polygon, shapely.points(rim)) < np.where(shapely.contains_xy(self.polygon, *rim.T), GORE, 1.0)
                        own = b.at(s, x0)                    # für beide Linien an derselben Stelle
                        side = o.local(own)[1]
                        out = 1 if np.median(side) < 0 else -1          # hier liegt der äußere Rand des anderen
                        crossed = (shapely.distance(o.polygon, shapely.points(own)) < 0.5) & ((side - (lo if out > 0 else hi)) * out > -0.4)      # so breit sind sie
                        past |= behind
                        beneath |= behind
                        if not leads:
                            show &= ~crossed
                        else:
                            wide |= crossed
                        continue
                    if o.edge.number < b.edge.number:
                        show &= ~np.where(along, lanes, on)
                    elif solid:              # neben dieser Randlinie liegt eine Fahrspur der anderen Straße
                        beside = b.at(s, x + np.sign(x0) * 1.5)
                        _, side = o.local(beside)
                        at_side = shapely.contains_xy(o.polygon, beside[:, 0], beside[:, 1])
                        # neben dem Gegenverkehr bleibt sie durchgezogen
                        against = b.edge.oneway and o.edge.oneway and float((d * e).sum()) < 0
                        wide |= along & at_side & (side > lo) & (side < hi) & (not against)
                        beneath |= along & at_side
                if solid:                    # hinter dem Rand geht die Fläche weiter: Mündung
                    edge = np.where(x0 > 0, right, -left)
                    out = b.at(s, edge + np.sign(x0) * 0.12)
                    broken = shapely.contains_xy(self.polygon, out[:, 0], out[:, 1]) & ~wide & ~beneath
                    others = [o for o in self.bands if o.edge.number != b.edge.number]
                    if others and broken.any():          # an Betriebszufahrten bleibt die Randlinie der Autobahn durchgezogen
                        near = np.argmin([shapely.distance(o.polygon, shapely.points(out)) for o in others], axis=0)
                        broken &= ~np.array([barred(b.edge, o.edge) for o in others])[near]
                    broken &= not middle
                    if b.edge.number != order[0].edge.number:
                        show &= ~broken
                        broken[:] = False
                styles = [(show & ~broken & ~wide, dash, width), (show & broken, (1.0, 0.5), width), (show & wide, (4.0, 3.5), width)]
                if centre and dash == SOLID:                 # unterbrochen, wo jemand über sie abbiegt
                    opened = self._crossed(q, s)
                    show &= closed is None or ~shapely.contains_xy(closed, q[:, 0], q[:, 1])
                    styles = [(show & ~opened, SOLID, width), (show & opened, WARN, width)]
                if not solid and not centre and b.arm is not None:       # zwischen Spuren mit verschiedenen Pfeilen wechselt niemand mehr
                    firm = show & self._arrowed(b, x0, s)
                    if firm.any():
                        firm &= ~self._crossed(q, s)
                        styles = [(firm, SOLID, width), (show & ~firm, dash, width)]
                if middle and closed is not None:            # neben der Sperrfläche ist deren Rand die Linie
                    styles = [(m & ~shapely.contains_xy(closed, q[:, 0], q[:, 1]), p, w) for m, p, w in styles]
                trunk = next((TYPES[t.other] for (k, _), t in b.taper.items() if k == b.number and t.fork and t.other), None)
                if trunk and b.fork[3] is None and not solid:       # die Linie des Stamms läuft weiter, so breit wie dort, bis sich die Äste getrennt haben
                    before = next(((w, p) for at, w, p in trunk.lines if p != SOLID and abs(at - x0 - b.fork[1]) < 0.5), None)
                    if before and before != (width, dash):
                        rim = shapely.points(b.at(s, (right + 0.12 if b.fork[0] < 0 else -left - 0.12)))
                        joint = np.any([shapely.distance(o.polygon, rim) < 0.05 for o in order if o.fork and o.number != b.number] or [np.zeros(n, bool)], axis=0)
                        styles = [(show & joint, before[1], before[0]), (show & ~joint, dash, width)]
                for mask, pattern, width in styles:
                    for i, k in _spans(mask):
                        a, c = s[i], s[k]
                        if c - a < 0.3:
                            continue
                        on, off = pattern
                        phase = 0.0 if solid and not (inner and b.fork and b.fork[3] is not None) else b.phase                  # Striche zwischen den Spuren laufen an einer Gabelung durch
                        if not solid and any(o.fork for o in order):       # Stamm und Äste stoßen am Knoten lückenlos aneinander
                            a, c = b.s0 if a - b.s0 < 1.5 else a, b.s1 if b.s1 - c < 1.5 else c
                        marks = [(a, c)] if not on else [(max(a, m), min(c, m + on)) for m in np.arange(np.floor((a + phase) / (on + off)) * (on + off) - phase, c, on + off)]
                        for u, v in marks:
                            if v - u < (1.5 if solid and on == 4.0 else 0.3):
                                continue
                            at = np.linspace(u, v, max(2, int(np.ceil((v - u) / 1.5)) + 1))
                            mid = np.interp(at, s, x)
                            if closed is not None and closed.contains(Point(b.at(at, mid)[len(at) // 2])):       # dort läuft der Rand der Sperrfläche
                                continue
                            draw([b.at(at, mid + w * width / 2) for w in (-1, 1)], at - u)
                            if solid and not on:
                                own = np.interp(at, s, past) < 0.5         # hinter der Spitze liegt sie an keinem Rand
                                if own.sum() > 1:
                                    solids.append((b.at(at, mid)[own], width, inner * (1 + b.edge.oneway)))
        for mid, width in [*self._round(solids), *_joints(solids)]:
            if closed is not None and closed.contains(Point(mid[len(mid) // 2])):        # dort läuft der Rand der Sperrfläche
                continue
            n = np.gradient(mid, axis=0)
            n = right_of(n / np.maximum(np.hypot(*n.T), 1e-9)[:, None]) * width / 2
            draw([mid - n, mid + n], np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(mid, axis=0).T))]))
        for g, *_ in self.hatches:
            ring = shapely.get_coordinates(shapely.segmentize(g.buffer(-0.08).simplify(0.03).exterior, 1.5))
            t = np.roll(ring[:-1], -1, axis=0) - np.roll(ring[:-1], 1, axis=0)
            n = right_of(t / np.maximum(np.hypot(*t.T), 1e-9)[:, None]) * 0.08
            n = np.vstack([n, n[:1]])
            draw([ring - n, ring + n], np.concatenate([[0.0], np.cumsum(np.hypot(*np.diff(ring, axis=0).T))]))
        return (np.array(verts), np.array(tris, int)) if tris else None

    def _arrowed(self, b: Band, x0: float, s: np.ndarray) -> np.ndarray:
        """Wo die Linie bei x0 vor einer Kreuzung zwei Spuren trennt, deren Pfeile in verschiedene Richtungen zeigen."""
        k, sign = self.junction.arms[b.arm]
        turns = turns_at(self.junction, self.edges_, (k, sign))
        lanes = b.edge.type.back if sign > 0 else b.edge.type.lanes
        if turns is None or not any(min(a, c) < x0 < max(a, c) and t != u for a, c, t, u in zip(lanes, lanes[1:], turns, turns[1:])):
            return np.zeros(len(s), bool)
        return np.abs(s - (b.edge.s0 if sign > 0 else b.edge.s1)) >= self.junction.stop[b.arm]

    def _over(self, b: Band, s: np.ndarray) -> np.ndarray | float:
        """Liegen die Linksabbieger zweier Kreuzungen hintereinander (junctions._swaps), läuft die Linie zwischen den Richtungen schräg von der einen Seite
        ihrer Spuren auf die andere: Versatz gegen ihre Lage auf dieser Straße. Liegt sie auf einer in der Mitte, rückt schon :meth:`Band.drawn_apart` sie hinüber."""
        if b.arm is None or not _swaps(self.junction, self.edges_):
            return 0.0
        (k, sign), (m, r) = self.junction.arms[b.arm], self.junction.arms[1 - b.arm]
        there = TYPES[self.edges_[m].name].divider * (1 if sign != r else -1)
        if there * b.edge.type.divider > -0.01:
            return 0.0
        size = min(SWAY, *self.junction.cuts)
        u = np.clip((size - np.abs(s - (b.edge.s0 if sign > 0 else b.edge.s1))) / (2 * size), 0, 1)
        return (there - b.edge.type.divider) * u * u * (3 - 2 * u)

    def _crossed(self, q: np.ndarray, s: np.ndarray) -> np.ndarray:
        """Wo ein Weg des Verkehrs die Linie q (Stellen s) kreuzt, und ein Stück davor und dahinter."""
        line, res = LineString(q), np.zeros(len(s), bool)
        at = s[0] + line.project(shapely.points(shapely.get_coordinates(shapely.intersection(line, self.paths)))) * (s[-1] - s[0]) / max(line.length, 1e-9)
        for a in np.unique(at.round(1)):
            res |= np.abs(s - a) < OPEN
        for i, k in _spans(~res):                            # kein kurzes Stück dazwischen
            if i > 0 and k < len(s) - 1 and s[k] - s[i] < 1.5 * OPEN:
                res[i:k + 1] = True
        return res

    def _round(self, solids: list) -> list:
        """Randlinien laufen um Ecken und Inseln herum durch: Stücke [(Mitte, Breite)] entlang des Rands zwischen zwei durchgezogenen Linien, ihr Abstand
        vom Rand geht von dem der einen in den der anderen über. Neben Straßen ohne Linien bleibt die Lücke."""
        res = []
        marked = np.array([bool(b.edge.type.lines) for b in self.bands])
        for k, rim in enumerate([*self.rims, *self.holes]):
            ring = k >= len(self.rims)
            if len(rim) < 2:
                continue
            line = LineString(rim)
            covered = []
            for q, width, inner in solids:
                far = shapely.distance(line, shapely.points(q))
                if far.max() > NEAR:
                    continue
                at = shapely.line_locate_point(line, shapely.points(q))
                if ring:                                        # über den Anfang des Rings hinweg
                    at = np.unwrap(at, period=line.length)
                a, c = (0, -1) if at[0] < at[-1] else (-1, 0)
                if abs(at[-1] - at[0]) > 0.3:
                    covered.append((at[a], at[c], far[a], far[c], width, inner))
            covered.sort()
            if ring and covered:
                a, c, *rest = covered[0]
                covered.append((a + line.length, c + line.length, *rest))
            for (_, a, near, _, w0, i0), (c, _, far, _, w1, i1) in [((p[0], p[1], p[3], 0, *p[4:]), q) for p, q in zip(covered, covered[1:])]:
                if i0 * i1 > 1:                                 # an der Spitze einer Gabelung treffen sich die Linien selbst
                    continue
                if not 0.3 < c - a < CORNER or abs(far - near) > max(0.5, 0.3 * (c - a)):       # sonst ein Zacken
                    continue
                at = np.linspace(a, c, max(3, int(np.ceil((c - a) / 0.5)) + 1))
                where = at % line.length if ring else at
                p = shapely.get_coordinates(shapely.line_interpolate_point(line, where))
                gap = np.array([shapely.distance(b.polygon, shapely.points(p)) for b in self.bands])
                if not marked[len(self.bands) - 1 - np.argmax((gap <= gap.min(axis=0) + 0.3)[::-1], axis=0)].all():
                    continue
                def point(s):
                    return shapely.get_coordinates(shapely.line_interpolate_point(line, s % line.length if ring else np.clip(s, 0, line.length)))
                t = point(at + 0.25) - point(at - 0.25)
                n = right_of(t / np.maximum(np.hypot(*t.T), 1e-9)[:, None])
                if not shapely.contains_xy(self.polygon, *(p[len(p) // 2] + n[len(p) // 2] * 0.1)):
                    n = -n
                u = (at - a) / (c - a)
                mid = p + n * (near + (far - near) * u * u * (3 - 2 * u))[:, None]
                if shapely.contains_xy(self.polygon, mid[:, 0], mid[:, 1]).all():
                    res.append((mid, (w0 + w1) / 2))
        return res


def _joints(solids: list) -> list:
    """Kurze Lücken zwischen zwei durchgezogenen Linien, die in derselben Flucht weitergehen: [(Mitte, Breite)]."""
    ends = []
    for q, width, _ in solids:
        for p, before in ((q[0], q[1]), (q[-1], q[-2])):
            ends.append((p, (p - before) / max(np.hypot(*(p - before)), 1e-9), width))
    res = []
    for k, (p, d, w) in enumerate(ends):
        for q, e, v in ends[:k]:
            gap = q - p
            if 0.02 < gap @ d < 1.5 and d @ e < -0.95 and abs(gap @ right_of(d[None])[0]) < 0.15:
                res.append((np.linspace(p, q, 3), (w + v) / 2))
    return res


def _spans(mask: np.ndarray) -> list:
    """Zusammenhängende Abschnitte [erster, letzter] der wahren Werte."""
    e = np.flatnonzero(np.diff(np.concatenate([[0], mask.astype(int), [0]])))
    return [(int(a), int(b) - 1) for a, b in zip(e[::2], e[1::2])]


def _gridded(g, cell: float = 6.0):
    """Fläche mit Randpunkten alle paar Meter, damit ihre Dreiecke der Höhe folgen."""
    return shapely.segmentize(g, cell)


def _outward(rim: np.ndarray, ends, edge, others, size: float = 1.0) -> tuple[np.ndarray, np.ndarray]:
    """Außenkante des Banketts: Punkte und Breite. ``ends``: Richtungen an den beiden Mündungen (None: geschlossener Rand). Gegenüberliegende
    Ränder teilen sich den Platz; bliebe zwischen ihnen nur ein Schlitz, werden beide Bankette so breit, dass sie sich treffen."""
    d = np.diff(rim, axis=0)
    d /= np.maximum(np.hypot(*d.T), 1e-9)[:, None]
    if ends is None:
        m = np.vstack([d[-1] + d[0], d[1:] + d[:-1], d[-1] + d[0]])
    else:
        m = np.vstack([d[:1], d[1:] + d[:-1], d[-1:]])
    m /= np.maximum(np.hypot(*m.T), 1e-9)[:, None]
    n = np.column_stack([m[:, 1], -m[:, 0]])                # Ränder laufen so, dass die Fahrbahn rechts liegt
    if ends is not None:
        n[0], n[-1] = ends
    rays = shapely.linestrings(np.stack([rim + n * 0.03, rim + n * (2 * size + SLIT)], 1))
    wide = np.full(len(rim), size)
    for obstacle, most in ((edge, size + (SLIT / 2 if size == 1 else 0)), (others, size)):
        if obstacle is None:
            continue
        hit = shapely.intersection(obstacle, rays)
        ok = ~shapely.is_empty(hit)
        half = np.minimum(shapely.distance(hit[ok], shapely.points(rim[ok])) / 2, most)
        wide[ok] = np.where(wide[ok] < size, np.minimum(wide[ok], half), half)
    wide = np.maximum(wide, 0.02)
    step = np.hypot(*np.diff(rim, axis=0).T)
    for i in range(1, len(rim)):                            # Breite ändert sich nicht schneller als der Weg
        wide[i] = min(wide[i], wide[i - 1] + step[i - 1])
    for i in range(len(rim) - 2, -1, -1):
        wide[i] = min(wide[i], wide[i + 1] + step[i])
    return rim + n * wide[:, None], wide


def h_is_cw(h: np.ndarray) -> bool:
    """Liegt das Innere eines Lochs links (also die Fahrbahn rechts) der Umlaufrichtung?"""
    x, z = h[:-1, 0], h[:-1, 1]
    return float((x * np.roll(z, -1) - np.roll(x, -1) * z).sum()) < 0


def _thin(p: np.ndarray) -> np.ndarray:
    """Rand ohne überflüssige Punkte, kein Stück länger als ``EDGE``."""
    if len(p) < 2:
        return p
    p = p[np.append(True, np.hypot(*np.diff(p, axis=0).T) > 0.02)] if len(p) > 2 else p
    q = np.array(LineString(p).simplify(0.01).coords) if len(p) > 2 else p
    out = []
    for a, b in zip(q, q[1:]):
        n = max(1, int(np.ceil(np.hypot(*(b - a)) / EDGE - 1e-6)))
        out += [a + (b - a) * k / n for k in range(n)]
    return np.array(out + [q[-1]])
