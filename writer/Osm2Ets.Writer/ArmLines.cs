// SPDX-License-Identifier: GPL-2.0-or-later
using System.Numerics;

namespace Osm2Ets.Writer;

public static partial class Junctions
{
    /// <summary>Kreuzungsarme nach ihrem Anschlussbogen auf die Linie zurückführen (aus: OSM2ETS_NO_KEEPLINE=1).</summary>
    public static bool UseKeepLine = Environment.GetEnvironmentVariable("OSM2ETS_NO_KEEPLINE") != "1";
    /// <summary>So weit (m) darf eine Straße hinter ihrem Anschlussbogen neben ihrer Linie liegen.</summary>
    public const float KeepOff = 1f;
    /// <summary>Kreuzungsarme mit zusätzlichem Punkt am Ende des Anschlussbogens.</summary>
    public static readonly List<string> KeptOnLine = [];
    /// <summary>Radius (m), den der Bogen dabei mindestens behält: Zufahrten, die man nur sieht, dürfen eng schwenken, befahrbare weniger. 0: Breitere Straßen
    /// behalten ihren weiten Bogen; in einem S zurück auf die Linie fielen sie mehr auf als ein paar Meter daneben.</summary>
    static float KeepRadius(RunEntry x) => x.Highway != "service" && !x.Narrow ? 0 : x.Role == MappingConfig.VisibleRole ? 12 : 20;

    /// <summary>
    /// Der Anschlussbogen eines Kreuzungsarms reicht bis zum ersten Punkt der Straße, der weit genug vom Prefab entfernt ist
    /// (<see cref="Interchanges.SetHead"/>). Auf einer langen Geraden ohne Punkte ist das erst ihr Ende: Aus dem Bogen wurde ein Bauch, die Straße lag
    /// auf 90 m bis 6 m neben ihrer Linie, auf der Fahrbahn oder den Parkplätzen daneben. Liegt sie hinter der vorgesehenen Länge des Bogens mehr als
    /// <see cref="KeepOff"/> m daneben, bekommt die Gerade einen Punkt: so nah am Prefab, wie es der kleinste Radius (<see cref="KeepRadius"/>) erlaubt.
    /// </summary>
    internal static void KeepLine(RoadEntry r, bool atStart, Vector3 node, Vector3 dirOut, float lead, float bend)
    {
        if (!UseKeepLine || KeepRadius(RunAt(r, atStart)) == 0) return;
        var at = new Vector2(node.X, node.Z); var dir = Vector2.Normalize(new Vector2(dirOut.X, dirOut.Z)); float cut = MathF.Max(lead + 10, bend) + 0.5f;
        var line = (atStart ? r.Points : Enumerable.Reverse(r.Points)).Select(P).ToList();
        int k = 0; while (k < line.Count && Vector2.Distance(line[k], at) < cut) k++;
        if (k == 0 || k == line.Count || Vector2.Distance(line[k], at) < cut + 12) return;
        // Stelle auf der Geraden, an der der Bogen enden soll
        Vector2 a = line[k - 1], d = line[k] - a, u = Vector2.Normalize(d); float far = Vector2.Distance(line[k], at) - 12, s = 0, least = KeepRadius(RunAt(r, atStart)); bool found = false;
        for (float reach = cut; reach < far && !found; reach += 3)
        {
            float lo = 0, hi = 1; for (int i = 0; i < 20; i++) { float m = (lo + hi) / 2; if (Vector2.Distance(a + d * m, at) < reach) lo = m; else hi = m; }
            var q = a + d * hi; if (Vector2.Dot(q - at, dir) < lead + 2.5f) continue;
            s = hi * d.Length(); found = Sharpest(bend > 0 ? at + dir * lead : at, dir, q, u) * least < 1;
        }
        if (!found) return;
        for (int i = 1; i < k; i++) s += Vector2.Distance(line[i - 1], line[i]);
        // größte Krümmung des Bogens, wie ihn SetHead und SetTail legen (Griffe ein Drittel der Sehne)
        static float Sharpest(Vector2 p, Vector2 dp, Vector2 q, Vector2 dq)
        {
            float len = Vector2.Distance(p, q) / 3, worst = 0; Vector2 c1 = p + dp * len, c2 = q - dq * len;
            for (int i = 0; i <= 20; i++)
            {
                float t = i / 20f, w = 1 - t; var v = 3 * w * w * (c1 - p) + 6 * w * t * (c2 - c1) + 3 * t * t * (q - c2); var g = 6 * w * (c2 - 2 * c1 + p) + 6 * t * (q - 2 * c2 + c1);
                if (v.LengthSquared() is > 1e-6f and var l) worst = MathF.Max(worst, MathF.Abs(v.X * g.Y - v.Y * g.X) / (l * MathF.Sqrt(l)));
            }
            return worst;
        }
        float Off(RoadEntry t)
        {
            if (atStart) Interchanges.SetHead(t, node, dirOut, lead, bend, fromNode: SmoothFromNode); else Interchanges.SetTail(t, node, -dirOut, lead, bend, fromNode: SmoothFromNode);
            return t.Points.Select(P).Where(q => Vector2.Distance(q, at) > cut).Select(q => Enumerable.Range(1, line.Count - 1).Min(i => SegDist(q, line[i - 1], line[i]))).DefaultIfEmpty(0).Max();
        }
        static RoadEntry Copy(RoadEntry r) => new() { Id = r.Id, Role = r.Role, Start = r.Start, End = r.End, Points = [.. r.Points.Select(q => (double[])q.Clone())], Runs = [.. r.Runs.Select(x => x.Span(x.From, x.To))] };
        int smoothed = Interchanges.LeadSmoothed; float was = Off(Copy(r)), now = 0; double pos = atStart ? s : Interchanges.ArcLengthOf(r) - s;
        if (was >= KeepOff) { var with = Copy(r); InsertPoint(with, pos); now = Off(with); }
        Interchanges.LeadSmoothed = smoothed; if (was < KeepOff || now > was - 0.5f) return;
        InsertPoint(r, pos); KeptOnLine.Add($"{r.Id} ({at.X:0},{at.Y:0}) {was:0.0} m");
    }
}
