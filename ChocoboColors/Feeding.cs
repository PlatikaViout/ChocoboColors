using ChocoboColors.Coloring;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ChocoboColors;

/// <summary>
/// Recipes for the chosen target and the feeding sequence the game is running. The <see cref="Game.FeedWatcher"/>
/// feeds it what happens in game; when the fed fruits stray from the plan, the rest is planned again from the
/// running value.
/// </summary>
public sealed class Feeding
{
    public static readonly TimeSpan ColorDelay = TimeSpan.FromHours(6);

    public ColorTable Table { get; }
    private readonly Configuration config;
    private Solver Solver => Table.Solver;

    private readonly Dictionary<(int Start, int Target, RecipeMode Mode), Recipe?> recipes = [];
    private readonly Dictionary<(int Start, int Target, RecipeMode Mode), int[]?> orders = [];
    private readonly ConcurrentDictionary<(int Start, RecipeMode Mode), int[]> totals = new();
    private readonly HashSet<(int Start, RecipeMode Mode)> totalsRunning = [];

    public Feeding(Configuration config)
    {
        this.config = config;
        Table = new ColorTable();

        // Versions with a Start button saved a feeding before any fruit was eaten; that isn't a running sequence.
        if (config.Feeding is { Fed.Count: 0, FirstFedUtc: null, UnknownEarlier: false, UnknownFruits: 0, LemonFed: false })
        {
            config.Feeding = null;
            config.Save();
        }
    }

    /// <summary>Snack counts in the inventory, or null.</summary>
    public int[]? FruitCounts { get; internal set; }

    /// <summary>The chocobo's current color as read from the game (0 = not loaded).</summary>
    public byte LiveStainId { get; internal set; }

    /// <summary>What Tend to Chocobo last said about the feeding cycle, for the debug info.</summary>
    public string TendReading { get; internal set; } = "not opened yet";

    /// <summary>How the last feeding ended, shown until the next one starts.</summary>
    public string? LastNews { get; private set; }

    public FeedingState? Current => config.Feeding;

    /// <summary>The color the recipe starts from: set by hand, else read from the game.</summary>
    public bool TryGetStartColor(out ColorTable.PlumageColor color)
    {
        if (config.CurrentSetByHand)
            return Table.TryGetByStain(config.HandSetStainId, out color);

        return Table.TryGetByStain(LiveStainId, out color);
    }

    public Recipe? GetRecipe(int start, int target, RecipeMode mode)
    {
        if (start == target)
            return null;

        var key = (start, target, mode);
        if (!recipes.TryGetValue(key, out var recipe))
            recipes[key] = recipe = Solver.Solve(Table.Colors[start].Rgb, target, mode);
        return recipe;
    }

    /// <summary>Fruit totals for every target from this start, worked out in the background; null until ready.</summary>
    public int[]? GetTotals(int start, RecipeMode mode)
    {
        var key = (start, mode);
        if (totals.TryGetValue(key, out var result))
            return result;

        if (totalsRunning.Add(key))
        {
            var colors = Table.Colors;
            Task.Run(() =>
            {
                var n = new int[colors.Count];
                for (var t = 0; t < colors.Count; t++)
                    n[t] = t == start ? 0 : Solver.Solve(colors[start].Rgb, t, mode)?.Total ?? -1;
                totals[key] = n;
            });
        }

        return null;
    }

    // ---- The plan shown in the window ----

    public sealed record PlanView(ColorTable.PlumageColor StartColor, FeedStep[] Steps, int Done, Rgb Running, bool Failed);

    /// <summary>The running sequence if there is one, else the plan for a sequence that hasn't started.</summary>
    public PlanView? GetPlan(ColorTable.PlumageColor start, ColorTable.PlumageColor target, RecipeMode mode)
    {
        if (config.Feeding is { LemonFed: false } s)
        {
            var from = Table.TryGetByStain(s.StartStainId, out var c) ? c : start;
            var steps = Solver.Trace(from.Rgb, s.Plan);
            var done = Math.Min(s.Fed.Count, steps.Length);
            var running = done == 0 ? from.Rgb : steps[done - 1].Value;
            var failed = s.GameSaysFailed || steps.Take(done).Any(x => !x.Value.InRange);
            return new PlanView(from, steps, done, running, failed);
        }

        if (start.Index == target.Index)
            return null;

        var key = (start.Index, target.Index, mode);
        if (!orders.TryGetValue(key, out var order))
            orders[key] = order = GetRecipe(start.Index, target.Index, mode) is { } r ? Solver.Order(start.Rgb, r.Counts) : null;

        return order is null ? null : new PlanView(start, Solver.Trace(start.Rgb, order), 0, start.Rgb, false);
    }

    /// <summary>The next fruit to feed for the chosen target, or null when there's nothing (left) to feed.</summary>
    public int? NextFruit()
    {
        var hasStart = TryGetStartColor(out var start);
        if ((!hasStart && config.Feeding is null) || config.Feeding is { LemonFed: true } or { UnknownEarlier: true })
            return null;

        var target = Table.TryGetByStain(config.TargetStainId, out var t) ? t : Table.Colors[0];
        var view = GetPlan(hasStart ? start : Table.Colors[0], target, config.Mode);
        if (view is null || view.Failed || view.Done >= view.Steps.Length)
            return null;
        return view.Steps[view.Done].Fruit;
    }

    // ---- Sequence events ----

    /// <summary>Starts a new sequence from the chocobo's current color: the game said the first fruit was eaten.</summary>
    public FeedingState BeginSession(bool unknownEarlier = false)
    {
        var start = TryGetStartColor(out var c) ? c.StainId : ColorTable.DesertYellowStainId;
        var state = new FeedingState
        {
            StartStainId = start,
            LiveStainIdAtStart = LiveStainId,
            TargetStainId = config.TargetStainId,
            Mode = config.Mode,
            FirstFedUtc = unknownEarlier ? null : DateTime.UtcNow,
            UnknownEarlier = unknownEarlier,
        };
        config.Feeding = state;
        LastNews = null;
        Replan(state);
        config.Save();
        return state;
    }

    /// <param name="byHand">Recorded with the Fed it button: settles a feeding the plugin couldn't match.</param>
    public void RecordFed(int fruit, bool byHand = false)
    {
        var state = config.Feeding is { LemonFed: false } s ? s : BeginSession();
        if (byHand && state.UnknownFruits > 0)
            state.UnknownFruits--;
        state.Fed.Add(fruit);
        if (!state.UnknownEarlier)
            state.FirstFedUtc ??= DateTime.UtcNow;
        if (!IsPrefix(state.Fed, state.Plan))
            Replan(state);
        config.Save();
    }

    public void Undo()
    {
        if (config.Feeding is not { Fed.Count: > 0 } state)
            return;

        state.Fed.RemoveAt(state.Fed.Count - 1);
        if (!IsPrefix(state.Fed, state.Plan))
            Replan(state);
        config.Save();
    }

    public void MarkUnknownFruit()
    {
        if (config.Feeding is not { LemonFed: false } state)
            return;

        state.UnknownFruits++;
        config.Save();
    }

    public void MarkFailed()
    {
        if (config.Feeding is not { } state)
            return;

        state.GameSaysFailed = true;
        config.Save();
    }

    public void SetGameNote(string note)
    {
        if (config.Feeding is not { } state)
            return;

        state.GameNote = note;
        config.Save();
    }

    /// <summary>
    /// The game shows a feeding cycle the plugin didn't see: the fruits already in it are unknown, so there's nothing
    /// to plan until the new color applies.
    /// </summary>
    public void BeginUnseenCycle(DateTime? endsUtc)
    {
        config.Feeding = new FeedingState
        {
            StartStainId = TryGetStartColor(out var c) ? c.StainId : ColorTable.DesertYellowStainId,
            LiveStainIdAtStart = LiveStainId,
            TargetStainId = config.TargetStainId,
            Mode = config.Mode,
            FirstFedUtc = endsUtc - ColorDelay,
            UnknownEarlier = true,
        };
        LastNews = null;
        config.Save();
    }

    /// <summary>Sets the timer from the time left the game shows.</summary>
    public void SyncTimer(DateTime endsUtc)
    {
        if (config.Feeding is not { } state)
            return;

        var first = endsUtc - ColorDelay;
        if (state.FirstFedUtc is { } known && (known - first).Duration() < TimeSpan.FromMinutes(2))
            return;

        state.FirstFedUtc = first;
        config.Save();
    }

    public void MarkLemon()
    {
        config.Feeding = new FeedingState
        {
            StartStainId = TryGetStartColor(out var c) ? c.StainId : ColorTable.DesertYellowStainId,
            LiveStainIdAtStart = LiveStainId,
            TargetStainId = ColorTable.DesertYellowStainId,
            FirstFedUtc = DateTime.UtcNow,
            LemonFed = true,
        };
        LastNews = null;
        config.Save();
    }

    /// <summary>The sequence is over: the color applied, or the game dropped it.</summary>
    public void Finish(string news)
    {
        LastNews = news;
        if (config.Feeding is null)
            return;

        config.Feeding = null;
        config.Save();
    }

    /// <summary>Forgets the sequence, e.g. after taking the chocobo out of the stable by hand.</summary>
    public void Clear()
    {
        config.Feeding = null;
        LastNews = null;
        config.Save();
    }

    /// <summary>Changes the target or recipe style of the running sequence, keeping what was fed.</summary>
    public void Retarget(byte targetStainId, RecipeMode mode)
    {
        if (config.Feeding is not { LemonFed: false } state || (state.TargetStainId == targetStainId && state.Mode == mode))
            return;

        state.TargetStainId = targetStainId;
        state.Mode = mode;
        Replan(state);
        config.Save();
    }

    private Rgb StartValue(FeedingState state)
        => Table.TryGetByStain(state.StartStainId, out var c) ? c.Rgb : Table.Colors[0].Rgb;

    private void Replan(FeedingState state)
    {
        var fed = state.Fed.ToList();
        state.Plan = fed;
        if (!Table.TryGetByStain(state.TargetStainId, out var target))
            return;

        var trace = Solver.Trace(StartValue(state), fed);
        if (trace.Any(s => !s.Value.InRange))
            return;

        var running = trace.Length == 0 ? StartValue(state) : trace[^1].Value;

        // Already there: nothing left to feed.
        var snap = Solver.Nearest(running, out var d2);
        if (fed.Count > 0 && snap == target.Index && (state.Mode == RecipeMode.FewestFruits || d2 <= Solver.CloseMatchDistance * Solver.CloseMatchDistance))
            return;

        var recipe = Solver.Solve(running, target.Index, state.Mode);
        if (recipe is null || Solver.Order(running, recipe.Counts) is not { } rest)
            return;

        state.Plan = [.. fed, .. rest];
    }

    private static bool IsPrefix(List<int> fed, List<int> plan)
    {
        if (fed.Count > plan.Count)
            return false;
        for (var i = 0; i < fed.Count; i++)
        {
            if (fed[i] != plan[i])
                return false;
        }

        return true;
    }
}
