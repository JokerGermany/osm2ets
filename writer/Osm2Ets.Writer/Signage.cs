// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;
using TruckLib;
using TruckLib.ScsMap;

namespace Osm2Ets.Writer;

/// <summary>
/// Schilder an Kreuzungen und Ausfahrten nach OSM. Lage und Drehung wie in den deutschen Sektoren der SCS-Karte
/// (rechts in Fahrtrichtung knapp außerhalb des Modellrands, Drehung = Blickrichtung des Fahrers):
/// <list type="bullet">
/// <item>„Vorfahrt achten“/Stopp (highway=give_way/stop) am Ende des Arms, mit SignSpec.Derive auch nach der Straßenklasse: Straßen, die in eine
/// höhere (ab tertiary) münden, und Einfahrten der Autobahn – nur an Armen, denen auch das Prefab keine Vorfahrt gibt;
/// für jede Zufahrt, die dort Vorfahrt hat, „Vorfahrtstraße“ (Zeichen 306): innerorts vor der Kreuzung, außerorts dahinter.
/// „Vorfahrt“ (301) nur, wo OSM traffic_sign=DE:301 hat. „Einfahrt verboten“ am falschen Ende von Einbahnstraßen,
/// „Autobahn“/„Ende der Autobahn“ an Anschlussstellen.</item>
/// <item>Ausfahrten (highway=motorway_junction, Rastplätze): Ankündigung 1000 m (Kreuze/Dreiecke auch 2000 m), Vorwegweiser 500 m,
/// Baken 300/200/100 m, Wegweiser am Beginn des Ausfahrtstreifens, „Ausfahrt“ bzw. Tafelpaar auf der Trenninsel. Entfernungen
/// zählen ab dem Beginn des Ausfahrtstreifens. Wo in OSM auf der Zufahrt ein Wegweiser steht (traffic_sign=destination),
/// stehen Ankündigung bzw. Vorwegweiser dort.</item>
/// <item>Wegweiser nach destination=*: Pfeile an der abgewandten Ecke der Einmündung, für endende Straßen eine Tafel
/// gegenüber, vor Einmündungen zur Autobahn ein Vorwegweiser. Entfernungstafeln aus Relationen destination_sign.</item>
/// <item>Durchfahrtshöhe (Zeichen 265) vor Brücken, deren untere Straße maxheight unter 4,5 m hat.</item>
/// </list>
/// Aus: OSM2ETS_NO_SIGNS=1; ohne Texttafeln: OSM2ETS_NO_SIGN_BOARDS=1.
/// </summary>
public static class Signage
{
    public static bool Enabled = Environment.GetEnvironmentVariable("OSM2ETS_NO_SIGNS") != "1";
    static readonly bool Debug = Environment.GetEnvironmentVariable("OSM2ETS_SIGNDBG") is not null;

    public sealed class Result
    {
        public int GiveWay, Stop, FromOsm, OsmOff, Priority, PriorityOff, PriorityRoad, PrefabMajor, NoEntry, MotorwayStart, MotorwayEnd;
        public int Exits, Announce, Advance, Countdown, ExitBoards, Gore, Forks, Rest, Distances, Arrows, Crosses, CrossAhead, NoSpace, Lowered, MaxHeight;
        /// <summary>Höhen auf den Zeichen 265 (dm).</summary>
        public SortedSet<int> Heights = [];
        /// <summary>Durchfahrten ohne Platz für das Schild.</summary>
        public List<Vector3> HeightMissing = [];
        public List<string> Notes = [];
        public int Total => GiveWay + Stop + Priority + PriorityRoad + NoEntry + MotorwayStart + MotorwayEnd + Announce + Advance + Countdown + ExitBoards + Gore + Forks + Rest + Distances + Arrows + Crosses + CrossAhead + MaxHeight;
    }

    /// <summary>So weit (m) vom Kreuzungsknoten eines Arms darf ein Knoten give_way/stop liegen.</summary>
    public const float RightOfWayReach = 30f, RightOfWayInside = 5f;
    /// <summary>„Autobahn“ hinter bzw. „Ende der Autobahn“ vor der Kreuzung (m; SCS: im Mittel 21 bzw. 56).</summary>
    public const float MotorwayStartAt = 6f, MotorwayEndAt = 30f;
    /// <summary>„Vorfahrtstraße“ (306) innerorts so weit (m) vor, außerorts so weit hinter der Kreuzung.</summary>
    public const float PriorityUrban = 10f, PriorityBehind = 8f;
    /// <summary>„Vorfahrt“ (301) aus OSM: höchstens so weit (m) neben einer Straße; ersetzt Zeichen 306 bis so weit vor der Kreuzung.</summary>
    public const float MappedRoad = 25f, MappedReach = 200f;
    /// <summary>Innerorts: höchstens 50 km/h, Wohnstraße oder verkehrsberuhigter Bereich.</summary>
    static bool Urban(RunEntry r) => r is { SpeedForward: > 0 and <= 50 } or { SpeedBackward: > 0 and <= 50 } or { Highway: "residential" or "living_street" };
    /// <summary>Längster Ausfahrtstreifen (m), von dessen Beginn an Entfernungen zählen.</summary>
    public const float MaxExitLane = 400f;
    /// <summary>Mitte einer 3,8 m breiten Tafel bzw. Mast eines Kragarms oder kleinen Wegweisers außerhalb des Modellrands (m, SCS).</summary>
    public const float BoardOffset = 3.1f, MastOffset = 1.7f, CountdownOffset = 1.3f;
    /// <summary>Wegweisung kurzer OSM-Wege, die ganz unter Prefabs liegen: Beginn höchstens so weit (m) von der Kreuzungsmitte.</summary>
    public const float UnderPrefab = 30f;
    /// <summary>Ein Standort gilt als eben, wenn der Boden höchstens so weit (m) über oder unter der Fahrbahn liegt.</summary>
    public const float LevelGround = 0.6f;
    /// <summary>„Ausfahrt“ auf der Trenninsel: so weit (m) höchstens hinter der Gabelung.</summary>
    public const float GoreMax = 100f;
    /// <summary>„Ausfahrt“ auf der Trenninsel: So breit (m) soll sie dort sein, so breit muss sie sein (Tafel 3,8 m).</summary>
    public const float GoreGap = 5.2f, GoreLeast = 3.7f;
    /// <summary>So weit (m) von Spurmitten und vom Rand der Prefabs bleiben Wegweiser an Einmündungen weg.</summary>
    public const float CornerGap = 4f, CornerEdge = 1.2f;

    /// <summary>Ende einer Straße an einem Prefab: Fwd = Straße führt von der Kreuzung weg, Out = Richtung von ihr weg.</summary>
    internal sealed record Arm(Prefab Pf, int Index, INode Node, Road R, bool Fwd, RunEntry Run, ResolvedStyle Style, Vector2 Out)
    {
        public Vector2 P => new(Node.Position.X, Node.Position.Z);
        public bool Leaves => Fwd || !Run.Oneway;
        public bool Enters => !Fwd || !Run.Oneway;
        public Vector2 Travel => -Out;
        /// <summary>Mitte der Kreuzung (Mittel der Prefab-Knoten).</summary>
        public Vector2 Centre => Pf.Nodes.Aggregate(Vector2.Zero, (s, x) => s + V2(x.Position)) / Pf.Nodes.Count;
    }

    /// <summary>Punkt auf dem Weg von einer Kreuzung weg (S Meter); Fwd: das Straßen-Item läuft in dieselbe Richtung.</summary>
    internal readonly record struct Step(float S, Vector3 P, Vector2 D, Road? R, bool Fwd)
    {
        public Vector2 Q => new(P.X, P.Z);
    }

    static Vector2 Right(Vector2 d) => new(-d.Y, d.X);
    static Vector2 V2(Vector3 p) => new(p.X, p.Z);
    static Vector2 V2(double[] p) => new((float)p[0], (float)p[1]);

    /// <summary>Rang der Straßenklasse (klein = wichtig); Rampen unter unclassified.</summary>
    internal static float Rank(string highway) => highway switch
    {
        "motorway" => 0, "trunk" => 1, "primary" => 2, "secondary" => 3, "tertiary" => 4, "unclassified" => 5,
        _ when highway.EndsWith("_link") => 5.5f,
        "residential" => 6, "living_street" => 7, "service" => 8, _ => 9,
    };
    static bool Link(string highway) => highway.EndsWith("_link");
    static bool Motorway(string highway) => highway is "motorway" or "motorway_link";

    sealed class Spots
    {
        const float Cell = 20f;
        readonly RoadBands bands;
        readonly Dictionary<(int, int), List<Vector2>> lanes = [];
        readonly List<Vector2> signs;
        readonly List<(Vector2 Min, Vector2 Max, List<Vector2> Ring)> outlines = [];
        static (int, int) Key(Vector2 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));

        public Spots(Map map, Dictionary<Road, SpeedLimits.Info> info)
        {
            bands = new(info);
            foreach (var v in PrefabFootprint.Centres3(map))
            {
                var p = new Vector2(v.X, v.Z);
                if (!lanes.TryGetValue(Key(p), out var li)) lanes[Key(p)] = li = [];
                li.Add(p);
            }
            foreach (var pf in map.MapItems.Values.OfType<Prefab>())
                if (PrefabFootprint.Outline(pf) is { } ring)
                    outlines.Add((ring.Aggregate(Vector2.Min), ring.Aggregate(Vector2.Max), ring));
            signs = map.MapItems.Values.OfType<Sign>().Select(s => V2(s.Node.Position)).ToList();
        }

        /// <summary>Nicht auf einer Fahrbahn oder einem Prefab (Rand + margin) und nicht näher als lane an einer Spurmitte eines Prefabs.</summary>
        public bool Free(Vector2 p, float lane = 3f, float margin = 0.3f)
        {
            if (bands.On(p, margin)) return false;
            var (cx, cz) = Key(p);
            for (int x = cx - 1; x <= cx + 1; x++) for (int z = cz - 1; z <= cz + 1; z++)
                if (lanes.TryGetValue((x, z), out var q) && q.Any(v => Vector2.DistanceSquared(v, p) < lane * lane)) return false;
            var m = new Vector2(margin);
            foreach (var (min, max, ring) in outlines)
                if (p.X > min.X - m.X && p.Y > min.Y - m.Y && p.X < max.X + m.X && p.Y < max.Y + m.Y && Near(ring, p, margin)) return false;
            return true;
        }

        public bool Clear(Vector2 p, float dist) => signs.All(s => Vector2.DistanceSquared(s, p) >= dist * dist);
        public void Take(Vector2 p) => signs.Add(p);
    }

    /// <summary>Eigene Abbiegespuren (kurze Einbahn-Rampen neben der Kreuzung), die in der Karte im Kreuzungs-Prefab aufgehen: so nah (m)
    /// liegen Anfang und Ende an den Armen, zwischen denen sie verlaufen, so weit (m) höchstens von der Kreuzung.</summary>
    const float TurnLaneReach = 15f, TurnLaneMax = 110f;

    sealed class Ctx(Map map, Dictionary<Road, SpeedLimits.Info> info, SignSpec spec, Spots spots, Ground ground, IntermediateFile input, Result res)
    {
        public Ground Ground => ground;
        public Map Map => map;
        public Dictionary<Road, SpeedLimits.Info> Info => info;
        public SignSpec Spec => spec;
        public Spots Spots => spots;
        public Result Res => res;
        readonly Dictionary<long, DestinationEntry> dest = input.Signs.Destinations.GroupBy(d => d.Way).ToDictionary(g => g.Key, g => g.First());

        readonly HashSet<long> built = info.Values.SelectMany(i => i.Run.OsmWays).ToHashSet();

        /// <summary>Wegweisung einer nicht gebauten Abbiegespur, die auf den Arm t führt.</summary>
        DestinationSide? TurnLane(Arm t)
        {
            List<Step>? own = null; List<List<Step>>? others = null;
            foreach (var e in dest.Values)
            {
                if (e.Forward is not { To.Count: > 0 } f || built.Contains(e.Way) || Vector2.Distance(V2(e.End), t.P) > TurnLaneMax) continue;
                own ??= Walk(t.Node, t.Pf, TurnLaneMax);
                Vector2 from = V2(e.Start), to = V2(e.End);
                if (!own.Any(s => Vector2.Distance(s.Q, to) < TurnLaneReach && Vector2.Dot(s.D, Unit(to - from)) > 0)) continue;
                others ??= Arms(t.Pf).Where(a => a.Index != t.Index && a.Enters).Select(a => Walk(a.Node, a.Pf, TurnLaneMax)).ToList();
                if (others.Any(l => l.Any(s => Vector2.Distance(s.Q, from) < TurnLaneReach))) return f;
            }
            return null;
        }

        public List<Arm> Arms(Prefab pf)
        {
            var l = new List<Arm>();
            for (int i = 0; i < pf.Nodes.Count; i++)
            {
                var n = pf.Nodes[i];
                // Übergangs-Prefabs mit zwei Knoten gehören zum Arm
                IMapItem self = pf; INode at = n; var o = SpeedLimits.Other(n, pf);
                Vector2 dir = default;
                for (int k = 0; k < 3 && o is Prefab { Nodes.Count: 2 } q; k++)
                {
                    var next = ReferenceEquals(q.Nodes[0], at) ? q.Nodes[1] : q.Nodes[0];
                    if (dir == default) dir = Unit(V2(next.Position) - V2(at.Position));
                    self = q; at = next; o = SpeedLimits.Other(next, q);
                }
                // Prefab an Prefab: die Straße, die drüben geradeaus weiterführt
                if (o is Prefab { Nodes.Count: > 2 })
                {
                    var c = pf.Nodes.Aggregate(Vector2.Zero, (s, x) => s + V2(x.Position)) / pf.Nodes.Count;
                    dir = Along(n, c);
                    for (int k = 0; k < 4 && o is Prefab { Nodes.Count: >= 2 } q; k++)
                    {
                        var next = q.Nodes.Where(x => !ReferenceEquals(x, at)).MaxBy(x => Vector2.Dot(Unit(V2(x.Position) - V2(at.Position)), dir))!;
                        if (Vector2.Dot(Unit(V2(next.Position) - V2(at.Position)), dir) < 0.7f) break;
                        self = q; at = next; o = SpeedLimits.Other(next, q);
                    }
                }
                if (o is not Road r || !info.TryGetValue(r, out var inf) || SpeedLimits.Excluded(inf)) continue;
                bool fwd = ReferenceEquals(r.Node, at);
                if (dir == default)
                {
                    var sm = SpeedLimits.Samples(r, fwd, 0);
                    if (sm.Count == 0) continue;
                    dir = sm[0].D;
                }
                l.Add(new(pf, i, n, r, fwd, inf.Run, inf.Style, dir));
            }
            return l;
        }

        /// <summary>Weg von einem Knoten weg, durch Übergangs-Prefabs hindurch; pick wählt an Kreuzungen den nächsten Knoten.</summary>
        public List<Step> Walk(INode from, IMapItem self, float max, Func<Prefab, INode, Vector2, INode?>? pick = null)
        {
            var res = new List<Step>(); float s = 0; var node = from; var cur = self; var dir = Vector2.Zero;
            var seen = new HashSet<IMapItem> { self };
            while (s < max)
            {
                var o = SpeedLimits.Other(node, cur);
                if (o is null || !seen.Add(o)) break;
                if (o is Road r)
                {
                    bool fwd = ReferenceEquals(r.Node, node);
                    foreach (var x in SpeedLimits.Samples(r, fwd, s)) { res.Add(new(x.S, x.P, x.D, r, fwd)); dir = x.D; }
                    if (res.Count > 0) s = res[^1].S;
                    node = fwd ? r.ForwardNode : r.Node; cur = r;
                }
                else if (o is Prefab p)
                {
                    var next = p.Nodes.Count == 2 ? ReferenceEquals(p.Nodes[0], node) ? p.Nodes[1] : p.Nodes[0] : pick?.Invoke(p, node, dir);
                    if (next is null) break;
                    float len = Vector3.Distance(node.Position, next.Position); var d = Unit(V2(next.Position) - V2(node.Position));
                    for (float t = 1; t < len; t++) res.Add(new(s + t, Vector3.Lerp(node.Position, next.Position, t / len), d, null, true));
                    s += len; node = next; cur = p;
                }
                else break;
            }
            return res;
        }

        /// <summary>Modellrand rechts in Fahrtrichtung (towards: Verkehr zur Kreuzung hin, sonst von ihr weg); left: der linke Rand.</summary>
        public float? Edge(Step s, bool towards, bool left = false)
        {
            if (s.R is null || !info.TryGetValue(s.R, out var i)) return null;
            var (l, r) = TerrainClearance.Edges(i.Style);
            return s.Fwd != towards != left ? r : l;
        }

        public Sign Small(string model, Vector3 pos, Vector2 dir, bool rule)
        {
            var s = Sign.Add(map, pos, model);
            s.Node.Rotation = MathEx.GetNodeRotation(new Vector3(dir.X, 0, dir.Y));
            s.ItemFile = rule ? ItemFile.Base : ItemFile.Aux;
            s.ViewDistance = spec.ViewDistance;
            spots.Take(V2(pos));
            return s;
        }

        /// <summary>Standort neben dem Weg: der dem Wunsch nächste freie Punkt zwischen lo und hi (m), an dem der Boden etwa auf
        /// Fahrbahnhöhe liegt und nicht in die Tafel ragt; sonst der mit dem kleinsten Unterschied.</summary>
        public (Vector3 P, Vector2 D, float S)? Spot(List<Step> path, float want, float lo, float hi, bool towards, float offset, float half, float gap, bool left = false, float lane = 3f)
        {
            (Vector3 P, Vector2 D, float S)? best = null; float bd = float.MaxValue; var shape = SignShape.Of(half);
            foreach (var st in path.Where(x => x.S >= lo && x.S <= hi && x.R is not null).OrderBy(x => MathF.Abs(x.S - want)))
            {
                if (Edge(st, towards, left) is not { } edge) continue;
                var run = info[st.R!].Run;
                if (run.Bridge || run.Tunnel) continue;
                var d = towards ? -st.D : st.D; var side = left ? -Right(d) : Right(d);
                var q = st.Q + side * (edge + offset);
                if (!spots.Clear(q, gap) || !spots.Free(q, lane)) continue;
                if (half > 0.6f && (!spots.Free(q + side * half, lane) || !spots.Free(q - side * half, lane))) continue;
                var g = ground.Under(q, Right(d), shape); float off = g is { } y ? MathF.Abs(y - st.P.Y) : 0;
                if (off >= bd) continue;
                float stand = Ground.Stand(g, st.P.Y), bury = ground.Buried(q, d, shape, stand);
                if (off + 2 * bury >= bd) continue;
                bd = off + 2 * bury; best = (new Vector3(q.X, stand, q.Y), d, st.S);
                if (off <= LevelGround && bury <= 0) break;
            }
            return best;
        }

        /// <summary>Rechts neben dem Knoten eines Arms, der ohne Straßenstück an das nächste Prefab grenzt: der nächste freie Platz neben
        /// den beiden Modellen (die Straße dahinter kann breiter sein als der Arm), möglichst mit dem Boden auf Fahrbahnhöhe.</summary>
        public (Vector3 P, Vector2 D, float S)? Beside(Arm a, float offset)
        {
            var (l, r) = TerrainClearance.Edges(a.Style); var d = a.Travel; float y = a.Node.Position.Y;
            (Vector3 P, Vector2 D, float S)? best = null; float bd = float.MaxValue;
            for (float o = 1.5f; o <= (a.Fwd ? l : r) + offset + 3; o += 0.5f)
                for (float s = 0; s <= 6; s += 0.5f)
                {
                    var q = a.P + Right(d) * o - d * s;
                    if (!spots.Clear(q, 1.2f) || !spots.Free(q, 2.5f, offset)) continue;
                    var g = ground.At(q); float off = g is { } v ? MathF.Abs(v - y) : 0;
                    if (off >= bd) continue;
                    bd = off; best = (new Vector3(q.X, Ground.Stand(g, y), q.Y), d, s);
                    if (off <= LevelGround) return best;
                }
            return best;
        }

        public bool Put(SignBoard? board, (Vector3 P, Vector2 D, float S)? at, bool motorway)
        {
            if (board is null || !SignBoard.Enabled) return false;
            if (at is not { } a) { res.NoSpace++; return false; }
            board.Place(map, a.P, a.D, motorway ? spec.BoardViewDistance : spec.ViewDistance);
            res.Lowered += ground.Niche(V2(a.P), a.D, SignShape.Of(board.Half), a.P.Y);
            spots.Take(V2(a.P));
            return true;
        }

        /// <summary>Wegweisung für die Fahrt in Richtung travel über einen Punkt der Straße: der nächste OSM-Weg des Laufs mit
        /// Angaben, höchstens reach m entfernt.</summary>
        public DestinationSide? Destination(RunEntry run, Vector2 at, Vector2 travel, float reach, out DestinationEntry? entry)
        {
            entry = null; DestinationSide? best = null; float bd = reach;
            foreach (var w in run.OsmWays)
            {
                if (!dest.TryGetValue(w, out var e)) continue;
                Vector2 a = V2(e.Start), b = V2(e.End);
                float d = MathF.Min(Vector2.Distance(a, at), Vector2.Distance(b, at));
                // Mitten auf dem Weg: Abstand zur Sehne
                var ab = b - a; float t = ab.LengthSquared() > 1 ? Vector2.Dot(at - a, ab) / ab.LengthSquared() : 0;
                if (t is > 0 and < 1) d = MathF.Min(d, Vector2.Distance(a + ab * t, at));
                if (d >= bd) continue;
                var side = Vector2.Dot(ab, travel) >= 0 ? e.Forward : e.Backward;
                if (side is null && e.Leaving is null) continue;
                bd = d; entry = e; best = side ?? e.Leaving;
            }
            return best;
        }

        /// <summary>Ziele für die Fahrt durch einen Arm von der Kreuzung weg; Nummern sonst vom nächsten Weg der Rampe oder der Autobahn.</summary>
        public (List<string> To, List<string> Refs, List<string> Colour)? Leaving(Arm a)
        {
            if (!a.Leaves) return null;
            var d = Destination(a.Run, a.P, a.Out, 60, out _);
            if (d is null || d.To.Count == 0)
            {
                // Der OSM-Weg liegt ganz unter den Prefabs: der, der an der Kreuzung in diese Richtung beginnt
                var c = a.Centre; float bd = 0.8f; d = null;
                foreach (var e in dest.Values)
                    foreach (var (from, to, side) in new[] { (e.Start, e.End, e.Forward), (e.End, e.Start, e.Backward) })
                    {
                        if (side is not { To.Count: > 0 } || Vector2.Distance(V2(from), c) > UnderPrefab) continue;
                        float dot = Vector2.Dot(Unit(V2(to) - V2(from)), a.Out);
                        if (dot > bd) { bd = dot; d = side; }
                    }
                if ((d ??= TurnLane(a)) is null) return null;
            }
            var refs = d.Ref;
            if (refs.Count == 0 && Motorway(a.Run.Highway))
                foreach (var st in Walk(a.Node, a.Pf, 900, (p, n, dir) => Straightest(p, n, dir, true)).Where(x => x.R is not null))
                {
                    var run = info.TryGetValue(st.R!, out var i) ? i.Run : null;
                    if (run is null || !Motorway(run.Highway)) break;
                    if (run.Highway == "motorway" && run.Ref is { } rr) { refs = [rr]; break; }
                    if (Destination(run, st.Q, st.D, 30, out _) is { Ref.Count: > 0 } nx) { refs = nx.Ref; break; }
                }
            return (d.To, refs, d.Colour);
        }

        /// <summary>Knoten, der die Fahrt am geradesten fortsetzt; leaving: nur Straßen, die dort hinausführen, sonst nur solche,
        /// aus denen Verkehr kommt.</summary>
        public INode? Straightest(Prefab p, INode from, Vector2 dir, bool leaving)
        {
            INode? best = null; float bd = 0.3f;
            foreach (var n in p.Nodes)
            {
                if (ReferenceEquals(n, from) || SpeedLimits.Other(n, p) is not Road r || !info.TryGetValue(r, out var i)) continue;
                bool fwd = ReferenceEquals(r.Node, n);
                if (i.Run.Oneway && fwd != leaving) continue;
                float dot = Vector2.Dot(Unit(V2(n.Position) - V2(from.Position)), dir);
                // auf der Autobahn bleiben
                if (i.Run.Highway == "motorway") dot += 1;
                if (dot > bd) { bd = dot; best = n; }
            }
            return best;
        }
    }

    /// <summary>Achse eines Knotens, von c weg.</summary>
    static Vector2 Along(INode n, Vector2 c)
    {
        var f = Vector3.Transform(-Vector3.UnitZ, n.Rotation); var d = Unit(new Vector2(f.X, f.Z));
        return Vector2.Dot(d, V2(n.Position) - c) >= 0 ? d : -d;
    }

    static Vector2 Unit(Vector2 v) => v.LengthSquared() > 1e-9f ? Vector2.Normalize(v) : new Vector2(0, -1);

    public static Result Apply(Map map, Dictionary<Road, SpeedLimits.Info> info, SignSpec spec, IntermediateFile input, Ground ground,
                               Func<Vector3, bool>? covered = null)
    {
        var res = new Result();
        if (!Enabled) return res;
        var live = info.Where(kv => map.MapItems.ContainsKey(kv.Key.Uid)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var cx = new Ctx(map, live, spec, new Spots(map, live), ground, input, res);
        // Kreuzungen und Einmündungen der Karte
        var junctions = map.MapItems.Values.OfType<Prefab>().Where(p => p.Nodes.Count >= 3).Select(cx.Arms).Where(a => a.Count >= 2).ToList();
        if (covered is not null) Heights(cx, covered);
        if (SignBoard.Enabled) Exits(cx, input);
        var mapped = Priority301(cx, input.Signs.Priority);
        RightOfWay(cx, input.Signs.RightOfWay, junctions, mapped);
        foreach (var arms in junctions) { NoEntry(cx, arms); MotorwayEnds(cx, arms); }
        if (SignBoard.Enabled)
        {
            foreach (var arms in junctions) Directions(cx, arms);
            foreach (var d in input.Signs.DistanceSigns) Distance(cx, d);
        }
        return res;
    }

    // ---- Durchfahrtshöhe ---------------------------------------------------------------------------------------------

    /// <summary>Durchfahrtshöhe (Zeichen 265): So weit (m) vor der Brücke soll es stehen, muss es, darf es höchstens.</summary>
    public const float HeightAt = 8f, HeightLeast = 2f, HeightMost = 60f;
    /// <summary>So weit (m) unter der Brücke darf es stehen, wenn direkt davor eine Kreuzung liegt.</summary>
    const float HeightUnder = 8f;
    /// <summary>Brücken so dicht (m) hintereinander bekommen ein gemeinsames Schild.</summary>
    const float HeightJoin = 60f;
    /// <summary>So weit (m) quer zur Fahrt stehen zwei Schilder höchstens auseinander, wenn sie an derselben Zufahrt stehen.</summary>
    const float HeightBeside = 6f;

    static void Heights(Ctx cx, Func<Vector3, bool> covered)
    {
        if (cx.Spec.MaxHeight is not { } prefix) return;
        int? Limit(Road? r) => r is not null && cx.Info.TryGetValue(r, out var i) && !Headroom.Foot(i.Run) && i.Run.Maxheight is > 0 and < Headroom.Min and var m
            ? HeightSignModel.Decimetres(m) : null;
        var placed = new List<(int Dm, Vector2 P, Vector2 D)>();
        foreach (var r in cx.Info.Keys.ToList())
        {
            if (Limit(r) is not { } dm) continue;
            foreach (bool fwd in cx.Info[r].Run.Oneway ? new[] { true } : [true, false])
            {
                // vom Ende der Straße gegen die Fahrt zurück bis hinter die Brücke, von der der Verkehr kommt
                var path = SpeedLimits.Samples(r, !fwd, 0).Select(x => new Step(x.S, x.P, x.D, r, !fwd)).ToList();
                if (path.Count == 0 || !path.Any(x => covered(x.P))) continue;
                float own = path[^1].S;
                path.AddRange(cx.Walk(fwd ? r.Node : r.ForwardNode, r, HeightJoin + HeightMost).Select(x => x with { S = x.S + own }));
                for (int k = 0; k < path.Count; k++)
                {
                    if (!covered(path[k].P)) continue;
                    if (!ReferenceEquals(path[k].R, r)) break;
                    // alle Brücken dicht hintereinander; beginnt davor dasselbe oder ein strengeres Verbot, genügt dessen Schild
                    float edge = path[k].S; bool before = false;
                    for (; k < path.Count && path[k].S - edge <= HeightJoin; k++)
                        if (covered(path[k].P)) { edge = path[k].S; before |= !ReferenceEquals(path[k].R, r) && Limit(path[k].R) <= dm; }
                    k--;
                    if (before) continue;
                    (Vector3 P, Vector2 D, float S)? Place(float want, float lo, float hi) => cx.Spot(path, edge + want, edge + lo, edge + hi, true, cx.Spec.Clearance, HeightSignModel.Radius, 1.2f);
                    // liegt davor gleich eine Kreuzung: dicht hinter ihr, auch schon unter dem Rand der Brücke
                    var spot = Place(HeightAt, HeightLeast, HeightMost) ?? Place(HeightLeast, -HeightUnder, HeightLeast);
                    if (spot is null)
                    {
                        // auch da kein Platz: vor der Kreuzung an der Straße, die geradeaus unter die Brücke führt
                        path.RemoveAll(x => x.S > own); var ahead = path[^1].D;
                        INode? Straight(Prefab p, INode at, Vector2 d)
                        {
                            float Along(INode n) => Vector2.Dot(Unit(V2(n.Position) - V2(at.Position)), d == Vector2.Zero ? ahead : d);
                            return p.Nodes.Where(n => !ReferenceEquals(n, at) && Along(n) > 0.7f).MaxBy(Along);
                        }
                        path.AddRange(cx.Walk(fwd ? r.Node : r.ForwardNode, r, HeightJoin + HeightMost, Straight).Select(x => x with { S = x.S + own }));
                        spot = Place(HeightAt, HeightLeast, HeightMost);
                    }
                    if (spot is not { } at) { cx.Res.NoSpace++; cx.Res.HeightMissing.Add(path[^1].P); continue; }
                    // zwei Straßen hinter derselben Kreuzung: ein Schild an der gemeinsamen Zufahrt genügt
                    if (placed.Any(x => x.Dm <= dm && Vector2.Dot(x.D, at.D) > 0.7f && Vector2.Distance(x.P, V2(at.P)) < HeightJoin
                                        && MathF.Abs(Vector2.Dot(V2(at.P) - x.P, Right(x.D))) < HeightBeside)) continue;
                    placed.Add((dm, V2(at.P), at.D));
                    cx.Small(HeightSignModel.Token(prefix, dm), at.P, at.D, false);
                    cx.Res.MaxHeight++; cx.Res.Heights.Add(dm);
                }
            }
        }
    }

    // ---- Vorfahrt ----------------------------------------------------------------------------------------------------

    /// <summary>Gibt das Prefab dem Verkehr aus diesem Arm Vorfahrt? Vorrang der Navigationskurven: 10–12 Hauptstraße, 4–6
    /// Nebenstraße; null, wenn die .ppd nichts sagt.</summary>
    static bool? PrefabMajor(Arm a)
    {
        if (PrefabFootprint.Descriptor(a.Pf) is not { } d || d.Nodes.Count != a.Pf.Nodes.Count) return null;
        int best = 0; var seen = new HashSet<int>(); var q = new Queue<int>(d.Nodes[(a.Index + a.Pf.Origin) % d.Nodes.Count].InputLines.Where(i => i >= 0));
        while (q.Count > 0)
        {
            int c = q.Dequeue();
            if (c >= d.NavCurves.Count || !seen.Add(c)) continue;
            best = Math.Max(best, int.Parse(d.NavCurves[c].PriorityModifier.ToString()!));
            foreach (var nx in d.NavCurves[c].NextLines) if (nx >= 0) q.Enqueue(nx);
        }
        return best == 0 ? null : best >= 10;
    }

    static void RightOfWay(Ctx cx, List<RightOfWayEntry> tagged, List<List<Arm>> junctions, List<(Vector2 P, Vector2 D)> mapped)
    {
        var res = cx.Res; var spec = cx.Spec;
        // Angaben aus OSM: der Arm, der höchstens RightOfWayReach vor seiner Kreuzung über den Knoten führt
        var kind = new Dictionary<(Prefab, int), string>();
        foreach (var e in tagged)
        {
            var p = V2(e.Position); Vector2? h = e.Heading is { Length: 2 } hh ? V2(hh) : null;
            Arm? best = null;
            // erst Arme, über die der OSM-Weg führt; liegt er ganz unter dem Prefab, der Arm mit derselben Richtung
            foreach (bool own in new[] { true, false })
            {
                if (best is not null) break;
                float bd = RightOfWayReach;
                foreach (var a in junctions.SelectMany(x => x))
                {
                    float d = Vector2.Distance(a.P, p);
                    if (d >= bd || !a.Enters) continue;
                    // die Mitte seiner Kreuzung liegt in Fahrtrichtung vor dem Knoten (die Prefabs sind größer als die Kreuzung in OSM)
                    if (h is { } v && (Vector2.Dot(v, a.Travel) < (own ? 0.3f : 0.8f) || Vector2.Dot(a.Centre - p, v) < -RightOfWayInside)) continue;
                    if (own ? !cx.Walk(a.Node, a.Pf, 40).Any(s => s.R is not null && cx.Info.TryGetValue(s.R, out var i) && i.Run.OsmWays.Any(e.Ways.Contains)) : h is null) continue;
                    bd = d; best = a;
                }
            }
            if (Debug)
                Console.Error.WriteLine($"SIGN OSM {e.Kind} {e.Osm} ({p.X:0},{p.Y:0}): {(best is null ? "kein Arm" : $"{best.Pf.Model} ({best.P.X:0},{best.P.Y:0})")}; nah: " + string.Join("; ", junctions.SelectMany(x => x).Where(a => Vector2.Distance(a.P, p) < RightOfWayReach)
                    .Select(a => $"{a.Pf.Model}/{a.Index} ({a.P.X:0},{a.P.Y:0}) {(a.Enters ? "an" : "ab")} {(h is { } q ? $"{Vector2.Dot(q, a.Travel):0.0} {Vector2.Dot(a.Centre - p, q):0}" : "")} {cx.Walk(a.Node, a.Pf, 40).Any(s => s.R is not null && cx.Info.TryGetValue(s.R, out var i) && i.Run.OsmWays.Any(e.Ways.Contains))}")));
            if (best is null) { res.OsmOff++; continue; }
            kind[(best.Pf, best.Index)] = e.Kind; res.FromOsm++;
        }
        foreach (var arms in junctions)
        {
            var yields = new List<Arm>();
            float main = arms.Min(a => Rank(a.Run.Highway));
            var through = arms.Where(a => Rank(a.Run.Highway) == main).ToList();
            foreach (var a in arms.Where(a => a.Enters))
            {
                if (!kind.TryGetValue((a.Pf, a.Index), out var k))
                {
                    if (!spec.Derive || through.Count < 2 || through.Contains(a)) continue;
                    var hw = a.Run.Highway;
                    // Einfahrt auf die Autobahn; Rampe in eine Straße ab unclassified; Straße in eine höhere ab tertiary
                    bool yield = main == 0 ? hw == "motorway_link"
                        : Link(hw) ? main <= 5 : main <= 4 && Rank(hw) <= 6;
                    if (!yield) continue;
                    if (PrefabMajor(a) == true) { res.PrefabMajor++; continue; }
                    k = "give_way";
                }
                var model = k == "stop" ? spec.Stop ?? spec.GiveWay : spec.GiveWay;
                yields.Add(a);
                if (model is null) continue;
                var path = cx.Walk(a.Node, a.Pf, 25);
                if ((cx.Spot(path, 1, 0, 20, true, spec.Clearance, 0, 1.2f) ?? cx.Beside(a, spec.Clearance)) is not { } at) { res.NoSpace++; continue; }
                cx.Small(model, at.P, at.D, true);
                if (k == "stop") res.Stop++; else res.GiveWay++;
            }
            if (Debug)
                Console.Error.WriteLine($"SIGN Vorfahrt {arms[0].Pf.Model} ({arms[0].P.X:0},{arms[0].P.Y:0}): " + string.Join("; ", arms.Select(a =>
                    $"{a.Run.Highway}{(a.Run.Oneway ? a.Leaves ? " →" : " ←" : "")}{(yields.Contains(a) ? " ACHTEN" : "")} {PrefabMajor(a)}")));
            if (spec.PriorityRoad is not { } road || yields.Count == 0 || main < 1) continue;
            // jede Zufahrt, der das Prefab Vorfahrt gibt, gleich welcher Klasse (sagt es nichts: mindestens so wichtig wie die wartende)
            float minor = yields.Min(a => Rank(a.Run.Highway));
            foreach (var a in arms.Where(a => a.Enters && !yields.Contains(a) && (PrefabMajor(a) ?? Rank(a.Run.Highway) <= minor)))
            {
                // „Vorfahrt“ (301) auf dieser Zufahrt gemappt: das gilt
                if (mapped.Count > 0 && cx.Walk(a.Node, a.Pf, MappedReach).Any(s => mapped.Any(m => Vector2.Distance(m.P, s.Q) < 12 && Vector2.Dot(m.D, s.D) < -0.7f))) continue;
                (Vector3 P, Vector2 D, float S)? at; bool urban = Urban(a.Run);
                if (urban)
                    // innerorts davor; grenzt dort gleich das nächste Prefab an, neben dem gemeinsamen Knoten
                    at = cx.Spot(cx.Walk(a.Node, a.Pf, PriorityUrban + 20), PriorityUrban, 4, PriorityUrban + 20, true, spec.Clearance, 0, 3f) ?? cx.Beside(a, spec.Clearance);
                else
                {
                    // außerorts gleich dahinter, rechts an dem Arm, auf dem es geradeaus weitergeht
                    var exit = arms.Where(x => x.Index != a.Index && x.Leaves && !yields.Contains(x)).OrderByDescending(x => Vector2.Dot(x.Out, a.Travel)).FirstOrDefault();
                    if (exit is null || Vector2.Dot(exit.Out, a.Travel) < 0) continue;
                    at = cx.Spot(cx.Walk(exit.Node, exit.Pf, PriorityBehind + 25), PriorityBehind, 3, PriorityBehind + 20, false, spec.Clearance, 0, 1.5f)
                        ?? cx.Beside(exit with { Out = -exit.Out, Fwd = !exit.Fwd }, spec.Clearance);
                }
                if (at is not { } p) { res.NoSpace++; continue; }
                if (Debug) Console.Error.WriteLine($"SIGN 306 {a.Pf.Model}/{a.Index} {a.Run.Highway} ({p.P.X:0},{p.P.Z:0}) {(urban ? "davor" : "dahinter")}");
                cx.Small(road, p.P, p.D, true);     // mit Verkehrsregel (major_road)
                res.PriorityRoad++;
            }
        }
    }

    /// <summary>„Vorfahrt“ (Zeichen 301) nur, wo OSM traffic_sign=DE:301 hat: rechts neben der nächsten Straße, möglichst auf Höhe des
    /// Knotens. Richtung aus OSM; sonst die, zu der ein Knoten neben der Straße rechts steht; sonst zur näheren Kreuzung.</summary>
    static List<(Vector2 P, Vector2 D)> Priority301(Ctx cx, List<RightOfWayEntry> tagged)
    {
        var placed = new List<(Vector2, Vector2)>();
        if (cx.Spec.Priority is not { } model) return placed;
        foreach (var e in tagged)
        {
            var p = V2(e.Position); Vector2? h = e.Heading is { Length: 2 } hh ? V2(hh) : null;
            (Road R, float D, Vector2 Q, Vector2 T)? best = null;
            foreach (var (r, i) in cx.Info)
            {
                if (Vector2.Distance(V2(r.Node.Position), p) > 600 || SpeedLimits.Excluded(i) || e.Ways.Count > 0 && !i.Run.OsmWays.Any(e.Ways.Contains)) continue;
                foreach (var s in SpeedLimits.Samples(r, true, 0))
                    if (Vector2.Distance(V2(s.P), p) is var d && d < MappedRoad && (best is null || d < best.Value.D)) best = (r, d, V2(s.P), s.D);
            }
            if (best is not { } b) { cx.Res.PriorityOff++; continue; }
            float Free(bool f) => cx.Walk(f ? b.R.ForwardNode : b.R.Node, b.R, 500) is { Count: > 0 } w ? w[^1].S : 0;
            bool fwd = cx.Info[b.R].Run.Oneway || (h is { } v ? Vector2.Dot(b.T, v) >= 0
                : e.Ways.Count == 0 && b.D > 1 ? Vector2.Dot(Right(b.T), p - b.Q) > 0
                : Free(true) + Vector2.Distance(b.Q, V2(b.R.ForwardNode.Position)) <= Free(false) + Vector2.Distance(b.Q, V2(b.R.Node.Position)));
            // das Straßenstück in Fahrtrichtung und 40 m weiter
            var path = SpeedLimits.Samples(b.R, fwd, 0).Select(x => new Step(x.S, x.P, x.D, b.R, fwd)).ToList();
            float len = path[^1].S;
            path.AddRange(cx.Walk(fwd ? b.R.ForwardNode : b.R.Node, b.R, 40).Select(x => x with { S = x.S + len }));
            float want = path.MinBy(s => Vector2.DistanceSquared(s.Q, p)).S;
            if (cx.Spot(path, want, want - 30, want + 30, false, cx.Spec.Clearance, 0, 1.5f) is not { } at) { cx.Res.NoSpace++; continue; }
            if (Debug) Console.Error.WriteLine($"SIGN 301 {e.Osm} ({at.P.X:0},{at.P.Z:0})");
            cx.Small(model, at.P, at.D, false); cx.Res.Priority++; placed.Add((V2(at.P), at.D));
        }
        return placed;
    }

    /// <summary>„Einfahrt verboten“ beiderseits am Ende einer Einbahnstraße, in die man von einem anderen Arm falsch einbiegen könnte.</summary>
    static void NoEntry(Ctx cx, List<Arm> arms)
    {
        if (cx.Spec.NoEntry is not { } model) return;
        foreach (var a in arms.Where(a => a.Enters && !a.Leaves && Rank(a.Run.Highway) < 9))
        {
            if (!arms.Any(b => b != a && b.Enters && b.Leaves)) continue;
            var path = cx.Walk(a.Node, a.Pf, 20);
            foreach (bool left in new[] { false, true })
                if (cx.Spot(path, 3, 1, 14, false, cx.Spec.Clearance, 0, 0.8f, left) is { } at) { cx.Small(model, at.P, at.D, false); cx.Res.NoEntry++; }
        }
    }

    /// <summary>„Autobahn“ hinter der Einfahrt in eine Rampe, „Ende der Autobahn“ vor ihrem Ende – an Kreuzungen mit dem übrigen Netz.</summary>
    static void MotorwayEnds(Ctx cx, List<Arm> arms)
    {
        if (!arms.Any(a => !Link(a.Run.Highway) && Rank(a.Run.Highway) is > 0 and < 8)) return;
        foreach (var a in arms.Where(a => a.Run.Highway == "motorway_link"))
        {
            var path = cx.Walk(a.Node, a.Pf, MotorwayEndAt + 40);
            if (path.Count == 0) continue;
            if (a.Leaves && cx.Spec.MotorwayStart is { } st && cx.Spot(path, MotorwayStartAt, 3, 14, false, cx.Spec.Clearance, 0, 1.5f) is { } p1)
            { cx.Small(st, p1.P, p1.D, true); cx.Res.MotorwayStart++; }
            if (a.Enters && cx.Spec.MotorwayEnd is { } en
                && cx.Spot(path, MathF.Min(MotorwayEndAt, path[^1].S * 0.6f), 5, MotorwayEndAt + 30, true, cx.Spec.Clearance, 0, 3f) is { } p2)
            { cx.Small(en, p2.P, p2.D, true); cx.Res.MotorwayEnd++; }
        }
    }

    // ---- Ausfahrten --------------------------------------------------------------------------------------------------

    internal static bool Interchange(string name) =>
        name.Split(' ', '-').Any(w => w is "Kreuz" or "Dreieck" or "Autobahnkreuz" or "Autobahndreieck" || w.EndsWith("kreuz") || w.EndsWith("dreieck"));

    static void Exits(Ctx cx, IntermediateFile input)
    {
        foreach (var x in input.Signs.MotorwayExits)
        {
            // letztes Straßenstück vor der Gabelung: das der ankommenden Wege, das ihr am nächsten endet
            var p = V2(x.Position);
            var last = cx.Info.Where(kv => kv.Value.Run.Oneway && Motorway(kv.Value.Run.Highway) && kv.Value.Run.OsmWays.Any(x.Arriving.Contains))
                .Select(kv => kv.Key).MinBy(r => Vector2.DistanceSquared(V2(r.ForwardNode.Position), p));
            if (last is null) { cx.Res.Notes.Add($"Ausfahrt OSM {x.Osm}: keine Straße davor in der Karte"); continue; }
            Exit(cx, input, x, last);
        }
    }

    static bool Near(List<double[]> ring, Vector2 p, float reach) => Near(ring.Select(V2).ToList(), p, reach);

    /// <summary>In der Fläche oder höchstens reach m von ihrem Rand.</summary>
    static bool Near(List<Vector2> ring, Vector2 p, float reach)
    {
        bool c = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            Vector2 a = ring[j], b = ring[i];
            if ((b.Y > p.Y) != (a.Y > p.Y) && p.X < (a.X - b.X) * (p.Y - b.Y) / (a.Y - b.Y) + b.X) c = !c;
            var ab = b - a; float l2 = ab.LengthSquared(), t = l2 > 1e-9f ? Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1) : 0;
            if (Vector2.Distance(p, a + ab * t) <= reach) return true;
        }
        return c;
    }

    /// <summary>Entfernung für die Tafel: auf 100 m, unter 250 m auf 50 m gerundet.</summary>
    internal static string Metres(float d)
    {
        int step = d < 250 ? 50 : 100;
        return $"{Math.Max(step, (int)MathF.Round(d / step) * step)} m";
    }

    static void Exit(Ctx cx, IntermediateFile input, MotorwayExitEntry x, Road last)
    {
        var res = cx.Res; var spec = cx.Spec; var info = cx.Info;
        // Gabelungs-Prefab stromab
        Prefab? fork = null; INode inNode = last.ForwardNode; IMapItem cur = last; float gone = 0;
        while (gone < 260)
        {
            var o = SpeedLimits.Other(inNode, cur);
            if (o is Prefab p)
            {
                if (p.Nodes.Count >= 3) { fork = p; break; }
                var nx = ReferenceEquals(p.Nodes[0], inNode) ? p.Nodes[1] : p.Nodes[0];
                gone += Vector3.Distance(inNode.Position, nx.Position); inNode = nx; cur = p;
            }
            else if (o is Road r && ReferenceEquals(r.Node, inNode)) { gone += Vector3.Distance(r.Node.Position, r.ForwardNode.Position); inNode = r.ForwardNode; cur = r; }
            else break;
        }
        if (fork is null) { res.Notes.Add($"Ausfahrt OSM {x.Osm}: keine Gabelung in der Karte"); return; }
        var arms = cx.Arms(fork).Where(a => a.Leaves && !ReferenceEquals(a.Node, inNode)).ToList();
        var inDir = Unit(V2(inNode.Position) - V2(cur is Road cr ? cr.Node.Position : inNode.Position));
        if (cx.Walk(inNode, fork, 5, (p, n, d) => cx.Straightest(p, n, d, false)) is { Count: > 0 } w0) inDir = -w0[0].D;
        if (arms.Count < 2) { res.Notes.Add($"Ausfahrt OSM {x.Osm}: nur {arms.Count} Äste am Prefab {fork.Model}"); return; }
        // durchgehender Ast: Autobahn, sonst der linke
        float Lat(Arm a) => Vector2.Dot(a.P - V2(inNode.Position), Right(inDir)) + 20 * Vector2.Dot(a.Out, Right(inDir));
        var main = arms.Where(a => a.Run.Highway == "motorway").OrderBy(Lat).FirstOrDefault() ?? arms.MinBy(Lat)!;
        var exit = arms.Where(a => a != main).MaxBy(Lat)!;
        bool rightExit = Lat(exit) > Lat(main), motorway = info[last].Run.Highway == "motorway";
        res.Exits++;

        // Weg stromauf ab dem Prefab; Beginn des Ausfahrtstreifens: Ende der Stücke mit Zusatzspur
        var path = cx.Walk(inNode, fork, 2600, (p, n, d) => cx.Straightest(p, n, d, false));
        if (path.Count == 0) return;
        // (OSM: an der A 70 stehen die Wegweiser mit „400m“ und „1100m“ 370 und 1088 m vor diesem Punkt)
        float lane = 0;
        foreach (var s in path)
        {
            if (s.R is null) continue;
            if (!info.TryGetValue(s.R, out var i) || i.Run.Role is not ("ext" or "ext3")) break;
            lane = s.S;
        }
        // durchgehende Zusatzspur von der vorigen Einfahrt: kein eigener Ausfahrtstreifen
        if (lane > MaxExitLane) lane = 0;
        float reach = path[^1].S;

        // Ziele: Weg des Asts, sonst die Fahrstreifen der ankommenden Straße (links: geradeaus, rechts: Ausfahrt)
        var approach = cx.Destination(info[last].Run, V2(last.ForwardNode.Position), inDir, 80, out _);
        List<string> LaneTo(bool r) => approach?.Lanes.Count >= 2 ? (r ? approach.Lanes[^1].To.LastOrDefault() : approach.Lanes[0].To.FirstOrDefault()) ?? [] : [];
        List<string> LaneRef(bool r) => approach?.Lanes.Count >= 2 ? (r ? approach.Lanes[^1].Ref : approach.Lanes[0].Ref) : [];
        (List<string> To, List<string> Refs) Targets(Arm a, bool r)
        {
            var d = cx.Destination(a.Run, a.P, a.Out, 200, out _);
            var to = d?.To is { Count: > 0 } t ? t : LaneTo(r);
            var refs = d?.Ref is { Count: > 0 } q ? q : LaneRef(r);
            if (refs.Count == 0 && a.Run is { Highway: "motorway", Ref: { } mr }) refs = [mr];
            return (to, refs);
        }
        var (mainTo, mainRefs) = Targets(main, false); var (exitTo, exitRefs) = Targets(exit, true);
        var posts = input.Signs.SignPosts.Select(V2).Select(q => (Q: q, S: path.MinBy(s => Vector2.DistanceSquared(s.Q, q)))).Where(t => Vector2.Distance(t.Q, t.S.Q) < 12).Select(t => t.S.S - lane).ToList();
        float Wish(float want, float lo, float hi) => posts.Where(s => s >= lo && s <= hi).OrderBy(s => MathF.Abs(s - want)).Cast<float?>().FirstOrDefault() ?? want;
        (Vector3 P, Vector2 D, float S)? Board(float want, float lo, float hi, float half = 1.9f) =>
            cx.Spot(path, lane + want, lane + lo, MathF.Min(lane + hi, reach), true, half > 1 ? BoardOffset : MastOffset, half, 12);

        if (Debug)
            Console.Error.WriteLine($"SIGN {x.Osm} {string.Join("/", x.Ref)}: Gabel {fork.Model} ({inNode.Position.X:0},{inNode.Position.Z:0}), Streifen {lane:0} m, Weg davor {reach:0} m, Standorte {string.Join(" ", posts.Select(q => q.ToString("0")))}, " +
                                    $"links {string.Join("|", mainTo)} [{string.Join(" ", mainRefs)}], rechts {(rightExit ? "" : "(links!) ")}{string.Join("|", exitTo)} [{string.Join(" ", exitRefs)}]; davor " +
                                    string.Join(" ", path.Where((s, k) => k == 0 || s.R?.RoadType.ToString() != path[k - 1].R?.RoadType.ToString()).Take(14).Select(s => $"{s.S:0}/{s.R?.RoadType}")));
        // Rastplatz: die Rampe führt auf die Fläche oder dicht daran vorbei
        var ramp = cx.Walk(exit.Node, fork, 250, (p, n, d) => cx.Straightest(p, n, d, true));
        if (motorway && x.Ref.Count == 0 && input.RestAreas.FirstOrDefault(a => ramp.Any(s => Near(a.Points, s.Q, 12))) is { } rest)
        {
            bool wc = approach?.Lanes.Any(l => l.Symbol.Contains("toilets")) == true
                || input.Buildings.Any(b => b.Building == "toilets" && Near(rest.Points, V2(b.Center), 5));
            if (Board(500, 300, 700) is { } r1 && cx.Put(SignBoard.Rest(rest.Name, wc, Metres(r1.S - lane)), r1, true)) res.Rest++;
            if (cx.Put(SignBoard.Rest(rest.Name, wc, null), Board(5, -MathF.Min(lane, 40), 60), true)) res.Rest++;
            GoreSign(cx, main, exit, null, null);
            return;
        }
        if (motorway)
        {
            // Ankündigung je Ausfahrt (mehrere hintereinander, die letzte zuerst)
            int n = Math.Max(x.Name.Count, 1);
            for (int k = n - 1; k >= 0; k--)
            {
                var name = k < x.Name.Count ? x.Name[k] : exitTo.FirstOrDefault();
                if (name is null) continue;
                bool ic = Interchange(name); var number = k < x.Ref.Count ? x.Ref[k] : null;
                foreach (float want in ic ? new[] { 2000f, 1000f } : [1000f])
                {
                    float w = want == 1000 && k == 0 ? Wish(want, 750, 1600) : want + 100 * k;
                    if (reach - lane < w - 250) continue;
                    if (Board(w, w - 250, w + 200) is { } a1 && cx.Put(SignBoard.Announce(number, name, ic, Metres(a1.S - lane)), a1, true)) res.Announce++;
                }
            }
            for (int k = 0; k < spec.Countdown.Count && k < 3; k++)
            {
                float d = lane + 100 * (k + 1);
                if (cx.Spot(path, d, d - 10, d + 15, true, CountdownOffset, 0, 2f) is { } b1) { cx.Small(spec.Countdown[k], b1.P, b1.D, false); res.Countdown++; }
                else res.NoSpace++;
            }
        }
        if (rightExit && exitTo.Count > 0)
        {
            // Nummer der weiterführenden Straße: endet die Autobahn hier, die der nächsten
            var through = motorway && main.Run.Highway == "motorway" ? info[last].Run.Ref : mainRefs.FirstOrDefault();
            float want = motorway ? Wish(500, 300, 750) : 200;
            if (reach - lane > (motorway ? 300 : 70)
                && Board(MathF.Min(want, reach - lane - 8), motorway ? 300 : 60, want + 200) is { } a2
                && cx.Put(SignBoard.Advance(through, mainTo, exitTo, exitRefs, Metres(a2.S - lane)), a2, true)) res.Advance++;
            if (cx.Put(SignBoard.Exit(exitTo, exitRefs), Board(5, -MathF.Min(lane, 60), 60, 0.5f), true)) res.ExitBoards++;
        }
        // auf der Autobahn weiter: „Ausfahrt“; endet sie hier oder gabelt sich eine Rampe: Tafelpaar
        bool ahead = main.Run.Highway == "motorway";
        GoreSign(cx, main, exit, ahead ? null : (mainTo, mainRefs), ahead ? null : (exitTo, exitRefs));
    }

    /// <summary>Trenninsel: „Ausfahrt“, an Gabelungen von Rampen das Tafelpaar beider Richtungen, sobald die Insel breit genug ist.</summary>
    static void GoreSign(Ctx cx, Arm main, Arm exit, (List<string> To, List<string> Refs)? left, (List<string> To, List<string> Refs)? right)
    {
        var a = cx.Walk(main.Node, main.Pf, GoreMax + 40); var b = cx.Walk(exit.Node, exit.Pf, GoreMax + 40);
        if (a.Count == 0 || b.Count == 0) return;
        if (Debug)
            Console.Error.WriteLine($"SIGN Insel ({main.P.X:0},{main.P.Y:0}) {main.Pf.Model}: " + string.Join(" ", a.Where(x => x.R is not null && ((int)x.S) % 5 == 0).Select(s =>
            {
                var e = b.Where(x => x.R is not null).MinBy(x => Vector2.DistanceSquared(x.Q, s.Q));
                return e.R is null || cx.Edge(s, false) is not { } er || cx.Edge(e, false, left: true) is not { } el ? "-" : $"{s.S:0}:{Vector2.Dot(e.Q - s.Q, Right(s.D)) - er - el:0.0}/{e.P.Y - s.P.Y:0.0}";
            })));
        SignBoard? pair = left is { } l && right is { } r ? SignBoard.Fork(l.To, l.Refs, r.To, r.Refs) : null;
        if (pair is not null && Find(pair, 7, 7, 90) is { } p) { if (cx.Put(pair, p, true)) cx.Res.Forks++; return; }
        // „Ausfahrt“ ist 3,8 m breit: wo die Insel sie samt Abstand fasst (SCS: Knoten meist 4,4 m vor dem Rand der Rampe), sonst an
        // der breitesten Stelle
        if (cx.Spec.Gore is not { } model) return;
        if (Find(null, GoreGap, GoreLeast, GoreMax) is not { } at) { cx.Res.NoSpace++; return; }
        cx.Small(model, at.P, at.D, false); cx.Res.Gore++;
        cx.Res.Lowered += cx.Ground.Niche(V2(at.P), at.D, SignShape.Gore, at.P.Y);

        // erste Stelle höchstens max m hinter der Gabelung, an der die Insel enough m breit ist, sonst die breiteste ab least m
        (Vector3 P, Vector2 D, float S)? Find(SignBoard? board, float enough, float least, float max)
        {
            (Vector3 P, Vector2 D, float S)? best = null; float width = least; var shape = board is null ? SignShape.Gore : SignShape.Of(board.Half);
            foreach (var s in a.Where(x => x.S >= 6 && x.S <= max && x.R is not null))
            {
                var e = b.Where(x => x.R is not null).MinBy(x => Vector2.DistanceSquared(x.Q, s.Q));
                if (e.R is null || cx.Edge(s, false) is not { } er || cx.Edge(e, false, left: true) is not { } el) continue;
                float gap = Vector2.Dot(e.Q - s.Q, Right(s.D)) - er - el;
                if (gap < width || gap > 25) continue;
                var dir = Unit(s.D + e.D); var side = Right(dir);
                var q = s.Q + Right(s.D) * (er + (board is null ? MathF.Min(1.1f, (gap - 3.1f) / 2 + 0.05f) : gap / 2));
                if (!cx.Spots.Free(q, 3f, 0.2f) || !cx.Spots.Clear(q, 3)) continue;
                if (board is null ? !cx.Spots.Free(q + side * shape.Right, 3f, -0.35f) : !cx.Spots.Free(q - side * board.Half, 3f, 0.5f) || !cx.Spots.Free(q + side * board.Half, 3f, 0.5f)) continue;
                best = (new Vector3(q.X, Ground.Stand(cx.Ground.Under(q, side, shape), (s.P.Y + e.P.Y) / 2), q.Y), dir, s.S);
                if (gap >= enough) break;
                width = gap + 0.01f;
            }
            return best;
        }
    }

    static void Distance(Ctx cx, DistanceSignEntry e)
    {
        if (SignBoard.Distances(e.Ref.FirstOrDefault(), e.IntRef.FirstOrDefault(), e.Targets.Select(t => (t.Name, t.Km)).ToList()) is not { } board) return;
        var p = V2(e.Position); Vector2? h = e.Heading is { Length: 2 } hh ? V2(hh) : null;
        (Road R, float D)? best = null;
        foreach (var (r, i) in cx.Info)
        {
            if (Vector2.Distance(V2(r.Node.Position), p) > 600 || SpeedLimits.Excluded(i)) continue;
            foreach (var s in SpeedLimits.Samples(r, true, 0))
            {
                float d = Vector2.Distance(V2(s.P), p);
                if (h is { } v && Vector2.Dot(s.D, v) < 0.5f && (i.Run.Oneway || Vector2.Dot(-s.D, v) < 0.5f)) continue;
                if (d < 40 && (best is null || d < best.Value.D)) best = (r, d);
            }
        }
        if (best is not { } b) return;
        // von der Straße des Standorts aus 80 m in beide Richtungen
        bool fwd = h is not { } hv || Vector2.Dot(Unit(V2(b.R.ForwardNode.Position) - V2(b.R.Node.Position)), hv) >= 0;
        var from = fwd ? b.R.Node : b.R.ForwardNode;
        if (SpeedLimits.Other(from, b.R) is not { } before) return;
        var path = cx.Walk(from, before, Vector3.Distance(b.R.Node.Position, b.R.ForwardNode.Position) + 120);
        if (path.Count == 0) return;
        float want = path.MinBy(s => Vector2.DistanceSquared(s.Q, p)).S;
        if (cx.Put(board, cx.Spot(path, want, want - 60, want + 100, false, BoardOffset, 1.9f, 12), true)) cx.Res.Distances++;
    }

    // ---- Wegweiser an Kreuzungen --------------------------------------------------------------------------------------

    /// <summary>Winkel (Grad) von der Fahrtrichtung zum Arm, rechts positiv.</summary>
    static float Angle(Vector2 travel, Vector2 arm) => MathF.Atan2(travel.X * arm.Y - travel.Y * arm.X, Vector2.Dot(travel, arm)) * 180 / MathF.PI;

    static void Directions(Ctx cx, List<Arm> arms)
    {
        if (arms.Count < 3) return;
        var res = cx.Res;
        // Gabelungen und Einfädelungen der Autobahn haben eigene Tafeln
        if (arms.Any(a => a.Run.Highway == "motorway") || arms.All(a => a.Run.Oneway)) return;
        var to = arms.ToDictionary(a => a, cx.Leaving);
        if (to.Values.All(v => v is null)) return;
        if (Debug)
            Console.Error.WriteLine($"SIGN Kreuzung {arms[0].Pf.Model} ({arms[0].P.X:0},{arms[0].P.Y:0}): " + string.Join("; ", arms.Select(a =>
                $"{a.Run.Highway}{(a.Run.Oneway ? a.Leaves ? " →" : " ←" : "")} nach ({a.Out.X:0.0},{a.Out.Y:0.0}) {(to[a] is { } v ? string.Join("|", v.To) + " [" + string.Join(" ", v.Refs) + "]" : "-")}")));
        var corners = new List<Vector2>();
        foreach (var a in arms.Where(a => a.Enters))
        {
            var ways = new List<(Arm T, SignBoard.Turn Turn)>(); bool ahead = false;
            foreach (var t in arms.Where(t => t != a && t.Leaves))
            {
                float w = Angle(a.Travel, t.Out);
                if (MathF.Abs(w) > 150) continue;
                var turn = MathF.Abs(w) <= 40 ? SignBoard.Turn.Ahead : w > 0 ? SignBoard.Turn.Right : SignBoard.Turn.Left;
                ahead |= turn == SignBoard.Turn.Ahead;
                if (to[t] is not null) ways.Add((t, turn));
            }
            if (ways.Count == 0) continue;
            SignBoard? Cross() => SignBoard.Cross(ways.Select(x => new SignBoard.Way(x.Turn, to[x.T]!.Value.To, Motorway(x.T.Run.Highway), to[x.T]!.Value.Refs)));
            if (!ahead)
            {
                // endende Straße: Tafel gegenüber
                if (Opposite(cx, a) is { } o && cx.Put(Cross(), o, false)) res.Crosses++;
                continue;
            }
            foreach (var (t, turn) in ways.Where(x => x.Turn != SignBoard.Turn.Ahead))
            {
                var d = to[t]!.Value;
                var colour = Motorway(t.Run.Highway) || d.Colour.Contains("blue") ? SignBoard.Colour.Blue
                    : d.Colour.Contains("white") ? SignBoard.Colour.White : SignBoard.Colour.Yellow;
                if (Corner(cx, a, t) is not { } c || corners.Any(q => Vector2.Distance(q, V2(c.P)) < 2)) continue;
                if (cx.Put(SignBoard.Arrow(turn == SignBoard.Turn.Right, colour, d.To, d.Refs), c, false)) { res.Arrows++; corners.Add(V2(c.P)); }
            }
            // vor der Einmündung zur Autobahn: Vorwegweiser
            if (ways.Any(x => x.Turn != SignBoard.Turn.Ahead && Motorway(x.T.Run.Highway)) && !Motorway(a.Run.Highway))
            {
                var path = cx.Walk(a.Node, a.Pf, 110);
                if (path.Count > 0 && path[^1].S > 40
                    && cx.Put(Cross(), cx.Spot(path, MathF.Min(70, path[^1].S - 15), 22, 100, true, MastOffset, 0.95f, 5), false)) res.CrossAhead++;
            }
        }
    }

    /// <summary>Ecke hinter der Einmündung t aus Sicht von a: neben t auf der abgewandten Seite, so weit zur Kreuzung hin wie frei;
    /// Blickrichtung um 30° in die Einmündung gedreht (SCS: 25–45°).</summary>
    static (Vector3 P, Vector2 D, float S)? Corner(Ctx cx, Arm a, Arm t)
    {
        var u = t.Out; var w = a.Travel - Vector2.Dot(a.Travel, u) * u;
        if (w.LengthSquared() < 0.05f) return null;
        w = Unit(w);
        var (l, r) = TerrainClearance.Edges(t.Style);
        bool right = Vector2.Dot(w, Right(u)) > 0;
        float edge = t.Fwd == right ? r : l;
        // möglichst weit zur Kreuzung hin (SCS: 5–9 m hinter der Einmündungslinie), dafür auch etwas weiter neben der Einmündung
        Vector2? best = null; float score = float.MinValue;
        for (float o = 1.2f; o <= 7; o += 0.5f)
        {
            var from = t.P + w * (edge + o);
            for (float k = 0; k <= 12; k += 0.5f)
            {
                var q = from - u * k;
                if (!cx.Spots.Free(q, CornerGap, CornerEdge)) break;
                if (k - 0.8f * o > score && cx.Spots.Clear(q, 2.2f)) { score = k - 0.8f * o; best = q; }
            }
            for (float k = 0.5f; best is null && k <= 12; k += 0.5f)
                if (cx.Spots.Free(from + u * k, CornerGap, CornerEdge) && cx.Spots.Clear(from + u * k, 2.2f)) { best = from + u * k; score = -k - 0.8f * o; }
        }
        if (best is not { } p) return null;
        var side = u - Vector2.Dot(u, a.Travel) * a.Travel;
        var d = Unit(a.Travel * MathF.Cos(MathF.PI / 6) + Unit(side) * MathF.Sin(MathF.PI / 6));
        return (new Vector3(p.X, Ground.Stand(cx.Ground.At(p), t.Node.Position.Y), p.Y), d, 0);
    }

    /// <summary>Gegenüber einer endenden Straße, hinter der querenden Fahrbahn.</summary>
    static (Vector3 P, Vector2 D, float S)? Opposite(Ctx cx, Arm a)
    {
        bool crossed = false;
        for (float s = 1; s <= 60; s += 0.5f)
        {
            var q = a.P + a.Travel * s;
            if (!cx.Spots.Free(q, 3f)) { crossed = true; continue; }
            if (!crossed || !cx.Spots.Free(q, CornerGap, CornerEdge) || !cx.Spots.Clear(q, 1.5f)) continue;
            if (!cx.Spots.Free(q + Right(a.Travel) * 0.95f, CornerGap) || !cx.Spots.Free(q - Right(a.Travel) * 0.95f, CornerGap)) continue;
            return (new Vector3(q.X, Ground.Stand(cx.Ground.At(q), a.Node.Position.Y), q.Y), a.Travel, s);
        }
        return null;
    }
}
