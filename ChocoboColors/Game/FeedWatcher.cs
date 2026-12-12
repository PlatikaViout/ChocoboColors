using ChocoboColors.Coloring;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ChocoboColors.Game;

/// <summary>
/// Always watching the stable. The game's feeding messages arrive together, about six seconds after the fruit is
/// picked: "devours the &lt;fruit&gt;" names the fruit, and the plumage messages start, fail or finish the sequence.
/// They are handled as one batch; a confirmed feeding whose fruit the message doesn't name is matched with a fruit
/// that left the inventory shortly before. Fetching the chocobo from the stable clears the sequence.
/// </summary>
public sealed class FeedWatcher : IDisposable
{
    // LogMessage sheet rows (the same in every client language).
    private const uint Devours = 4495;        // "<name> devours the <item>."
    private const uint FirstFruit = 4643;     // "<name>'s plumage will be ready for change in 6 hours."
    private const uint LaterFruit = 4644;     // "<name>'s plumage will be ready for change in <time>."
    private const uint NewCoat = 4497;        // "<name> has grown a new coat of feathers!"
    private const uint OriginalHue = 4499;    // "<name>'s feathers have returned to their original hue."
    private const uint LemonFed = 4642;       // "Your chocobo's feathers will be returned to their original yellow hue. ..."
    private const uint Unavailable = 4647;    // "Unable to feed your chocobo. Plumage change is currently unavailable."
    private const uint MoreWontChange = 4667; // "Feeding <name> more <item> will not change its feather color."
    private const uint NoLongerChange = 4668; // "<name>'s feather color will no longer change."

    private static readonly HashSet<uint> Watched = [Devours, FirstFruit, LaterFruit, NewCoat, OriginalHue, LemonFed, Unavailable, MoreWontChange, NoLongerChange];

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    // The stable's chocobo window: "Plumage change possible in <time>." while a cycle runs, empty otherwise. Value 4
    // isn't a cycle flag: it was 1 right after feeding, but 0 when the window was opened later in the same cycle.
    private const string TendAddon = "HousingMyChocobo";
    private const int TendCycleTextIndex = 2;
    private const int TendCycleFlagIndex = 4;

    // How long after a fruit leaves the inventory its feeding may still be on the way.
    private static readonly TimeSpan InFlight = TimeSpan.FromSeconds(10);

    // Messages of one feeding arrive within a few milliseconds; wait a moment so the whole batch is in.
    private static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1);

    // The fruit leaves the inventory when it's picked, several seconds before the messages.
    private static readonly TimeSpan DropWindow = TimeSpan.FromSeconds(15);

    private readonly Feeding feeding;
    private readonly Dictionary<string, int> fruitNames = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<(uint Id, int Fruit)> batch = [];
    private DateTime batchAt;
    private readonly List<(int Fruit, DateTime At)> drops = [];
    private DateTime lastDropAt;

    // Fruit auto feed counted without the game's confirmation because it left the inventory. A confirmation that
    // turns up later is for one of these, not a new fruit.
    private readonly List<(int Fruit, DateTime At)> unconfirmed = [];
    private static readonly TimeSpan LateConfirmation = TimeSpan.FromMinutes(2);

    // What the Tend to Chocobo window last said about the feeding cycle, until it's been applied.
    private (bool Running, TimeSpan? Left, DateTime At)? cycleReading;
    private DateTime nextPoll;
    private int[]? lastCounts;
    private bool? wasInStable;

    /// <summary>A fruit was eaten (an index into <see cref="Fruit.All"/>, or -1 when unknown).</summary>
    public event Action<int>? FruitEaten;

    /// <summary>The game refused a feeding or said it won't change the color; the text says why.</summary>
    public event Action<string>? FeedingRefused;

    public FeedWatcher(Feeding feeding)
    {
        this.feeding = feeding;

        var items = Plugin.DataManager.GetExcelSheet<Item>();
        for (var i = 0; i < Fruit.All.Length; i++)
        {
            if (items.GetRowOrDefault(Fruit.All[i].ItemId) is not { } row)
                continue;
            fruitNames[row.Name.ExtractText()] = i;
            fruitNames[row.Singular.ExtractText()] = i;
        }

        Plugin.Framework.Update += OnUpdate;
        Plugin.ChatGui.LogMessage += OnLogMessage;
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, TendAddon, OnTendValues);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, TendAddon, OnTendValues);
    }

    public void Dispose()
    {
        Plugin.AddonLifecycle.UnregisterListener(OnTendValues);
        Plugin.ChatGui.LogMessage -= OnLogMessage;
        Plugin.Framework.Update -= OnUpdate;
    }

    private void OnLogMessage(ILogMessage message)
    {
        var id = message.LogMessageId;
        if (!Watched.Contains(id))
            return;

        Plugin.Log.Debug($"Log message {id}: {message.FormatLogMessageForDebugging()}");

        if (batch.Count == 0)
            batchAt = DateTime.UtcNow;
        batch.Add((id, id == Devours ? FindFruit(message) : -1));
    }

    /// <summary>Which fruit a "devours" message names: an item ID parameter, else the item's name. -2 = not a fruit.</summary>
    private int FindFruit(ILogMessage message)
    {
        var sawItem = false;
        for (var i = 0; i < message.ParameterCount; i++)
        {
            if (message.TryGetIntParameter(i, out var value) && value > 0)
            {
                var itemId = (uint)value % 1_000_000;
                var fruit = Array.FindIndex(Fruit.All, f => f.ItemId == itemId);
                if (fruit >= 0)
                    return fruit;
                if (itemId == Fruit.HanLemonItemId)
                    return -2;
            }

            if (message.TryGetStringParameter(i, out var text))
            {
                var name = text.ExtractText().Trim();
                if (fruitNames.TryGetValue(name, out var fruit))
                    return fruit;
                sawItem |= name.Length > 0;
            }
        }

        // Named something, just not a color fruit (a Krakka Root for training, say).
        return sawItem ? -2 : -1;
    }

    /// <summary>
    /// Auto feed fed this fruit and it left the inventory, but the game's confirmation didn't come: count it anyway,
    /// so feeding again doesn't repeat it.
    /// </summary>
    public void RecordWithoutConfirmation(int fruit)
    {
        var drop = drops.FindIndex(d => d.Fruit == fruit);
        if (drop >= 0)
            drops.RemoveAt(drop);
        unconfirmed.Add((fruit, DateTime.UtcNow));
        feeding.RecordFed(fruit);
    }

    private void OnTendValues(AddonEvent type, AddonArgs args)
    {
        IEnumerable<Dalamud.Game.NativeWrapper.AtkValuePtr>? values = args switch
        {
            AddonSetupArgs s => s.AtkValueEnumerable,
            AddonRefreshArgs r => r.AtkValueEnumerable,
            _ => null,
        };
        if (values is null)
            return;

        var list = values.Take(TendCycleFlagIndex + 1).Select(v => v.GetValue()).ToList();
        // Value 4 is a number once the window is filled in; the text is empty when no cycle runs.
        if (list.Count <= TendCycleFlagIndex || list[TendCycleFlagIndex] is not int flag)
            return;

        var text = list[TendCycleTextIndex]?.ToString() ?? "";
        var running = text.Trim().Length > 0;
        cycleReading = (running, running ? ParseTimeLeft(text) : null, DateTime.UtcNow);
        feeding.TendReading = $"\"{text}\", value 4 = {flag}, at {DateTime.Now:HH:mm:ss}";
        Plugin.Log.Debug($"Tend to Chocobo: {feeding.TendReading}");
    }

    private void ApplyCycle(bool running, TimeSpan? left, DateTime at, DateTime now)
    {
        var state = feeding.Current;
        if (running)
        {
            DateTime? ends = left is { } l ? at + l : null;
            if (state is null)
                feeding.BeginUnseenCycle(ends);
            else if (ends is { } e)
                feeding.SyncTimer(e);
        }
        else if (state is { LemonFed: false })
        {
            // The plugin thinks a feeding is running, but the game has none: it ended or was cancelled.
            var over = state.FirstFedUtc is { } first && first + Feeding.ColorDelay <= now;
            feeding.Finish(over ? "The feeding cycle is over." : "The game shows no feeding running any more, so the list was cleared.");
        }
    }

    /// <summary>The time in "Plumage change possible in 5h 59m.": hours then minutes, or one number with its unit.</summary>
    private static TimeSpan? ParseTimeLeft(string text)
    {
        var numbers = Regex.Matches(text, @"(\d+)\s*([^\d\s.,]*)").Select(m => (Value: int.Parse(m.Groups[1].Value), Unit: m.Groups[2].Value.ToLowerInvariant())).ToList();
        if (numbers.Count >= 2)
            return TimeSpan.FromHours(numbers[0].Value) + TimeSpan.FromMinutes(numbers[1].Value);
        if (numbers.Count == 1)
        {
            var (value, unit) = numbers[0];
            if (unit.StartsWith('h') || unit.StartsWith("std") || unit.StartsWith('時'))
                return TimeSpan.FromHours(value);
            if (unit.StartsWith('m') || unit.StartsWith('分'))
                return TimeSpan.FromMinutes(value);
        }

        return null;
    }

    private void ProcessBatch(DateTime now)
    {
        var ids = batch.Select(b => b.Id).ToList();
        var named = batch.Where(b => b.Id == Devours).Select(b => b.Fruit).ToList();
        batch.Clear();

        if (ids.Contains(LemonFed))
        {
            feeding.MarkLemon();
            return;
        }

        if (ids.Contains(NewCoat))
            feeding.Finish("Your chocobo has grown a new coat of feathers.");
        if (ids.Contains(OriginalHue))
            feeding.Finish("Your chocobo's feathers are back to Desert Yellow.");

        // A late "first fruit" message for a fruit already counted without it mustn't restart the list.
        unconfirmed.RemoveAll(u => now - u.At > LateConfirmation);
        var lateStart = unconfirmed.Count > 0 && feeding.Current is { LemonFed: false };
        if (ids.Contains(FirstFruit) && !lateStart)
            feeding.BeginSession();
        else if (ids.Contains(LaterFruit) && feeding.Current is null or { LemonFed: true })
            feeding.BeginSession(unknownEarlier: true);

        // Each plumage timer message is one fruit that counts toward the color.
        var confirmed = ids.Count(i => i is FirstFruit or LaterFruit);
        var eaten = new List<int>();
        foreach (var fruit in named.Where(f => f >= 0).Take(confirmed))
        {
            eaten.Add(fruit);
            var drop = drops.FindIndex(d => d.Fruit == fruit);
            if (drop >= 0)
                drops.RemoveAt(drop);
        }

        // Confirmed, but the message didn't say which fruit: take the oldest fruit that left the inventory.
        for (var n = eaten.Count; n < confirmed; n++)
        {
            drops.RemoveAll(d => now - d.At > DropWindow);
            if (drops.Count > 0)
            {
                eaten.Add(drops[0].Fruit);
                drops.RemoveAt(0);
            }
            else
            {
                eaten.Add(-1);
            }
        }

        foreach (var fruit in eaten)
        {
            var late = fruit >= 0 ? unconfirmed.FindIndex(u => u.Fruit == fruit) : unconfirmed.Count - 1;
            if (late >= 0)
            {
                Plugin.Log.Information($"Late confirmation for fruit {unconfirmed[late].Fruit}: it's already on the list.");
                unconfirmed.RemoveAt(late);
                continue;
            }

            if (fruit >= 0)
                feeding.RecordFed(fruit);
            else
                feeding.MarkUnknownFruit();
            FruitEaten?.Invoke(fruit);
        }

        if (ids.Contains(NoLongerChange))
        {
            feeding.MarkFailed();
            FeedingRefused?.Invoke("The game says the feather color will no longer change.");
        }

        if (ids.Contains(MoreWontChange))
        {
            feeding.SetGameNote("The game says feeding more of that fruit won't change the color.");
            FeedingRefused?.Invoke("The game says feeding more of that fruit won't change the color.");
        }

        if (ids.Contains(Unavailable))
            FeedingRefused?.Invoke("The game says plumage change is unavailable right now.");
    }

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (batch.Count > 0 && now - batchAt >= BatchDelay)
            ProcessBatch(now);

        // Act on what the window said only once no feeding is in flight: a fruit picked a moment ago is confirmed
        // about six seconds later, and the window may already show the cycle it starts.
        if (cycleReading is { } reading && batch.Count == 0 && now - lastDropAt > InFlight)
        {
            cycleReading = null;
            ApplyCycle(reading.Running, reading.Left, reading.At, now);
        }

        if (now < nextPoll)
            return;
        nextPoll = now + PollInterval;

        var loggedIn = Plugin.ClientState.IsLoggedIn;
        feeding.LiveStainId = GameReader.ReadCurrentStainId();

        if (!loggedIn || Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51])
        {
            lastCounts = null;
            wasInStable = null;
            return;
        }

        // The new color arrived.
        if (feeding.Current is { LiveStainIdAtStart: not 0 } s && feeding.LiveStainId != 0 && feeding.LiveStainId != s.LiveStainIdAtStart
            && feeding.Table.TryGetByStain(feeding.LiveStainId, out var arrived))
            feeding.Finish($"Your chocobo is now {arrived.Name}.");

        // Fetching the chocobo from the stable wipes the game's sequence.
        var inStable = GameReader.IsChocoboInStable();
        if (wasInStable == true && !inStable && feeding.Current is not null)
            feeding.Finish("Your chocobo left the stable, so its feeding was cleared.");
        wasInStable = inStable;

        var counts = GameReader.ReadFruitCounts();
        feeding.FruitCounts = counts;
        if (counts is not null && lastCounts is not null)
        {
            for (var i = 0; i < counts.Length; i++)
            {
                for (var d = counts[i]; d < lastCounts[i]; d++)
                {
                    drops.Add((i, now));
                    lastDropAt = now;
                }
            }
        }

        drops.RemoveAll(d => now - d.At > DropWindow);
        lastCounts = counts;
    }
}
