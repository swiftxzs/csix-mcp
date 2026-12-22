namespace CSiBridge.Mcp;

/// <summary>Finds collinear frame chords that share length, including partial overlaps with different joints.</summary>
internal static class Overlaps
{
    internal record Pair(string First, string Second, double Length);
    internal record Result(int Count, List<Pair> Pairs, double ExcessLength, double NetLength, double Tolerance);

    static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    static double Norm(double[] a) => Math.Sqrt(Dot(a, a));

    internal static Result Find(IReadOnlyList<StructuralTools.Chord> chords, int keep = 100)
    {
        double total = chords.Sum(c => Norm(Sub(c.B, c.A)));
        if (chords.Count == 0) return new(0, [], 0, 0, 0);
        double Low(StructuralTools.Chord c, int k) => Math.Min(c.A[k], c.B[k]);
        double High(StructuralTools.Chord c, int k) => Math.Max(c.A[k], c.B[k]);
        var spread = Enumerable.Range(0, 3).Select(k => chords.Max(c => High(c, k)) - chords.Min(c => Low(c, k))).ToArray();
        double tolerance = Math.Max(spread.Max(), 1e-9) * 1e-6;
        int axis = Array.IndexOf(spread, spread.Max());
        var order = Enumerable.Range(0, chords.Count).OrderBy(i => Low(chords[i], axis)).ToArray();
        var parent = Enumerable.Range(0, chords.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        var pairs = new List<Pair>();
        int count = 0;
        for (int m = 0; m < order.Length; m++)
        {
            StaExecutor.Token.ThrowIfCancellationRequested();
            var a = chords[order[m]];
            for (int n = m + 1; n < order.Length; n++)
            {
                var b = chords[order[n]];
                if (Low(b, axis) > High(a, axis) + tolerance) break;
                if (Enumerable.Range(0, 3).Any(k => Low(b, k) > High(a, k) + tolerance || Low(a, k) > High(b, k) + tolerance)) continue;
                double shared = Shared(a, b, tolerance);
                if (shared <= tolerance) continue;
                count++;
                if (pairs.Count < keep) pairs.Add(new(a.Name, b.Name, shared));
                parent[Root(order[m])] = Root(order[n]);
            }
        }
        // Three stacked members count twice, not three times. Merge intervals per collinear cluster.
        double excess = 0;
        foreach (var cluster in Enumerable.Range(0, chords.Count).GroupBy(Root).Where(g => g.Count() > 1))
        {
            var longest = cluster.Select(i => chords[i]).MaxBy(c => Norm(Sub(c.B, c.A)))!;
            var u = Sub(longest.B, longest.A);
            double size = Norm(u);
            var spans = cluster.Select(i =>
            {
                double s = Dot(Sub(chords[i].A, longest.A), u) / size, t = Dot(Sub(chords[i].B, longest.A), u) / size;
                return (Start: Math.Min(s, t), End: Math.Max(s, t));
            }).OrderBy(x => x.Start).ToArray();
            double covered = 0, end = double.NegativeInfinity;
            foreach (var (start, stop) in spans)
            {
                if (stop > end) covered += stop - Math.Max(start, end);
                end = Math.Max(end, stop);
            }
            excess += spans.Sum(x => x.End - x.Start) - covered;
        }
        return new(count, pairs, excess, total - excess, tolerance);
    }

    static double Shared(StructuralTools.Chord a, StructuralTools.Chord b, double tolerance)
    {
        if (Norm(Sub(b.B, b.A)) > Norm(Sub(a.B, a.A))) (a, b) = (b, a);
        var u = Sub(a.B, a.A);
        double size = Norm(u);
        if (size <= tolerance) return 0;
        double Along(double[] p) => Dot(Sub(p, a.A), u) / size;
        double Off(double[] p)
        {
            var v = Sub(p, a.A);
            double t = Dot(v, u) / size;
            return Norm([v[0] - u[0] / size * t, v[1] - u[1] / size * t, v[2] - u[2] / size * t]);
        }
        if (Off(b.A) > tolerance || Off(b.B) > tolerance) return 0;
        double s = Along(b.A), e = Along(b.B);
        return Math.Max(0, Math.Min(size, Math.Max(s, e)) - Math.Max(0, Math.Min(s, e)));
    }
}
