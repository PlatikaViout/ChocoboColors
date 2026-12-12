using System;
using System.Collections.Generic;

namespace ChocoboColors.Coloring;

public readonly record struct Rgb(int R, int G, int B)
{
    public int this[int channel] => channel switch { 0 => R, 1 => G, _ => B };

    public bool InRange => R is >= 0 and <= 255 && G is >= 0 and <= 255 && B is >= 0 and <= 255;

    public Rgb Plus(Fruit fruit) => new(R + fruit.DeltaR, G + fruit.DeltaG, B + fruit.DeltaB);

    public int DistanceSquared(Rgb other)
    {
        int r = R - other.R, g = G - other.G, b = B - other.B;
        return r * r + g * g + b * b;
    }

    public static Rgb FromStainColor(uint rgb) => new((int)((rgb >> 16) & 0xFF), (int)((rgb >> 8) & 0xFF), (int)(rgb & 0xFF));

    public override string ToString() => $"{R} / {G} / {B}";
}

public enum RecipeMode
{
    /// <summary>Ends close to the exact color, so it doesn't depend on how the game measures "nearest".</summary>
    CloseMatch,

    /// <summary>Fewest fruits that still snap to the target, assuming the game snaps by RGB distance.</summary>
    FewestFruits,
}

/// <param name="Counts">Fruits to feed, indexed like <see cref="Fruit.All"/>.</param>
/// <param name="Robust">The end value still snaps to the target if any one channel is off by <see cref="Solver.Jitter"/>.</param>
public sealed record Recipe(int[] Counts, int Total, Rgb End, double Distance, bool Robust);

/// <param name="Snap">Palette index the value would snap to after this fruit.</param>
/// <param name="EntersNewColor">The snapped color differs from the one before this fruit.</param>
public readonly record struct FeedStep(int Fruit, Rgb Value, int Snap, bool EntersNewColor);

/// <summary>
/// Community model of companion chocobo coloring: every fruit moves R, G and B by 5; after six hours the total
/// snaps to the nearest palette color; leaving 0..255 at any point while feeding makes the change fail.
/// </summary>
public sealed class Solver
{
    /// <summary>Close-match recipes end within this RGB distance of the exact color.</summary>
    public const double CloseMatchDistance = 8;

    /// <summary>Recipes must still land if the real value is off by this much in one channel (216 vs 219 Desert Yellow).</summary>
    public const int Jitter = 3;

    private readonly IReadOnlyList<Rgb> palette;

    public Solver(IReadOnlyList<Rgb> palette) => this.palette = palette;

    public int Nearest(Rgb p) => Nearest(p, out _);

    public int Nearest(Rgb p, out int distanceSquared)
    {
        var best = -1;
        distanceSquared = int.MaxValue;
        for (var i = 0; i < palette.Count; i++)
        {
            var d = p.DistanceSquared(palette[i]);
            if (d < distanceSquared)
            {
                distanceSquared = d;
                best = i;
            }
        }

        return best;
    }

    private bool IsRobust(Rgb end, int target)
    {
        for (var c = 0; c < 3; c++)
        {
            foreach (var s in new[] { -Jitter, Jitter })
            {
                var q = c switch { 0 => end with { R = end.R + s }, 1 => end with { G = end.G + s }, _ => end with { B = end.B + s } };
                if (Nearest(q) != target)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Every reachable end value is start + 5·(a, b, c) with a, b and c all even or all odd. The fruit counts follow
    /// from it: apples − plums = −(b+c)/2, pears − valfruit = −(a+c)/2, berries − pineapples = −(a+b)/2.
    /// </summary>
    public Recipe? Solve(Rgb start, int target, RecipeMode mode)
    {
        var maxDistanceSquared = mode == RecipeMode.CloseMatch ? CloseMatchDistance * CloseMatchDistance : double.PositiveInfinity;
        static int Lo(int v) => (int)Math.Ceiling(-v / 5.0);
        static int Hi(int v) => (int)Math.Floor((255 - v) / 5.0);

        Candidate? best = null, fallback = null;
        for (var a = Lo(start.R); a <= Hi(start.R); a++)
        for (var b = Lo(start.G); b <= Hi(start.G); b++)
        {
            if (((a - b) & 1) != 0)
                continue;

            for (var c = Lo(start.B); c <= Hi(start.B); c++)
            {
                if (((a - c) & 1) != 0 || (a == 0 && b == 0 && c == 0))
                    continue;

                int x = -(b + c) / 2, y = -(a + c) / 2, z = -(a + b) / 2;
                var n = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
                if (best is { } bb && n > bb.Total)
                    continue;

                var end = new Rgb(start.R + 5 * a, start.G + 5 * b, start.B + 5 * c);
                if (Nearest(end, out var d2) != target || d2 > maxDistanceSquared)
                    continue;

                var cand = new Candidate(x, y, z, n, end, Math.Sqrt(d2));
                if (cand.IsBetterThan(fallback))
                    fallback = cand;
                if (cand.IsBetterThan(best) && IsRobust(end, target))
                    best = cand;
            }
        }

        if ((best ?? fallback) is not { } p)
            return null;

        var counts = new[] { Math.Max(p.X, 0), Math.Max(p.Y, 0), Math.Max(p.Z, 0), Math.Max(-p.X, 0), Math.Max(-p.Y, 0), Math.Max(-p.Z, 0) };
        return new Recipe(counts, p.Total, p.End, p.Distance, best is not null);
    }

    private readonly record struct Candidate(int X, int Y, int Z, int Total, Rgb End, double Distance)
    {
        public bool IsBetterThan(Candidate? other)
            => other is not { } o || Total < o.Total || (Total == o.Total && Distance < o.Distance);
    }

    /// <summary>
    /// Orders the fruits so the running value never leaves 0..255: take the fruit with the largest share left,
    /// preferring the one that keeps the most room to the edges. Falls back to a search when that gets stuck.
    /// </summary>
    public static int[]? Order(Rgb start, int[] counts)
    {
        var left = (int[])counts.Clone();
        var seq = new List<int>();
        var p = start;
        while (Array.Exists(left, n => n > 0))
        {
            int bi = -1;
            var bs = double.NegativeInfinity;
            for (var i = 0; i < Fruit.All.Length; i++)
            {
                if (left[i] == 0)
                    continue;

                var q = p.Plus(Fruit.All[i]);
                if (!q.InRange)
                    continue;

                var score = (double)left[i] / counts[i] * 1000 + Math.Min(Slack(q), 20);
                if (score > bs)
                {
                    bs = score;
                    bi = i;
                }
            }

            if (bi < 0)
                return Search(start, counts);

            left[bi]--;
            seq.Add(bi);
            p = p.Plus(Fruit.All[bi]);
        }

        return seq.ToArray();
    }

    private static int Slack(Rgb q) => Math.Min(Math.Min(Math.Min(q.R, 255 - q.R), Math.Min(q.G, 255 - q.G)), Math.Min(q.B, 255 - q.B));

    private static int[]? Search(Rgb start, int[] counts)
    {
        var seen = new HashSet<string>();
        var acc = new List<int>();
        var left = (int[])counts.Clone();

        bool Go(Rgb p)
        {
            if (Array.TrueForAll(left, n => n == 0))
                return true;
            if (!seen.Add(string.Join(',', left)))
                return false;

            for (var i = 0; i < Fruit.All.Length; i++)
            {
                if (left[i] == 0)
                    continue;

                var q = p.Plus(Fruit.All[i]);
                if (!q.InRange)
                    continue;

                left[i]--;
                acc.Add(i);
                if (Go(q))
                    return true;
                acc.RemoveAt(acc.Count - 1);
                left[i]++;
            }

            return false;
        }

        return Go(start) ? acc.ToArray() : null;
    }

    /// <summary>The running value and the color it would snap to after each fruit.</summary>
    public FeedStep[] Trace(Rgb start, IReadOnlyList<int> fruits)
    {
        var steps = new FeedStep[fruits.Count];
        var p = start;
        var prev = Nearest(p);
        for (var i = 0; i < fruits.Count; i++)
        {
            p = p.Plus(Fruit.All[fruits[i]]);
            var snap = Nearest(p);
            steps[i] = new FeedStep(fruits[i], p, snap, snap != prev);
            prev = snap;
        }

        return steps;
    }
}
