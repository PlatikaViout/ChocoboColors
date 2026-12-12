using ChocoboColors.Coloring;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.NativeWrapper;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ChocoboColors.Game;

/// <summary>
/// Feeds the planned fruits one after another through the game's own windows, the way you would by hand:
/// Feed in the Tend to Chocobo window, then the fruit in the "Select an item to feed your chocobo" inventory, then
/// Feed in its item menu. Every click is checked first (the entry's text, the item in the slot) and anything
/// unexpected stops it, leaving the rest to you.
/// </summary>
public sealed unsafe class AutoFeeder : IDisposable
{
    private const string TendAddon = "HousingMyChocobo";
    private const string ItemMenuAddon = "ContextMenu";
    private static readonly string[] InventoryAddons = ["Inventory", "InventoryLarge", "InventoryExpansion"];

    // Addon sheet rows: the "Feed" labels and the prompt of the inventory's feeding mode.
    private static readonly uint[] FeedLabelRows = [6500, 6519, 6520, 6528, 9041, 15212];
    private const uint FeedPromptRow = 6518; // "Select an item to feed your chocobo."

    // HousingMyChocobo values: the entry count, then the entries from this index on.
    private const int TendCountIndex = 3;
    private const int TendFirstEntry = 7;

    // ContextMenu values: the entry count, then the entries from this index on.
    private const int MenuCountIndex = 0;
    private const int MenuFirstEntry = 8;

    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private enum Step { Idle, PressFeed, WaitFeedMode, PickFruit, WaitItemMenu, WaitEaten, WaitWindow }

    private readonly Feeding feeding;
    private readonly FeedWatcher watcher;
    private readonly HashSet<string> feedLabels;
    private readonly string feedPrompt;
    private readonly string[] fruitNames;

    private Step step;
    private DateTime deadline;
    private DateTime notBefore;
    private int fruit = -1;
    private InventoryType bag;
    private int slot;
    private int fedThisRun;

    // How many of the fruit were in the inventory when it was fed, to tell whether it was eaten without the game's message.
    private int? countBefore;

    // The inventory window in "select an item to feed" mode (0 = not in that mode) and the label of its Feed entry.
    private uint feedModeAddonId;
    private string? feedModeLabel;

    // Set by the watcher while waiting for the fruit to be eaten.
    private int? eaten;
    private string? refused;

    public AutoFeeder(Feeding feeding, FeedWatcher watcher)
    {
        this.feeding = feeding;
        this.watcher = watcher;

        var addon = Plugin.DataManager.GetExcelSheet<Addon>();
        feedLabels = FeedLabelRows.Select(r => addon.GetRowOrDefault(r)?.Text.ExtractText() ?? "").Where(t => t.Length > 0).ToHashSet();
        feedPrompt = addon.GetRowOrDefault(FeedPromptRow)?.Text.ExtractText() ?? "";

        var items = Plugin.DataManager.GetExcelSheet<Item>();
        fruitNames = Fruit.All.Select(f => items.GetRowOrDefault(f.ItemId)?.Name.ExtractText() ?? f.EnglishName).ToArray();

        watcher.FruitEaten += OnFruitEaten;
        watcher.FeedingRefused += OnRefused;
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, InventoryAddons, OnInventoryValues);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, InventoryAddons, OnInventoryValues);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, InventoryAddons, OnInventoryClosed);
        Plugin.Framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnUpdate;
        Plugin.AddonLifecycle.UnregisterListener(OnInventoryValues, OnInventoryClosed);
        watcher.FeedingRefused -= OnRefused;
        watcher.FruitEaten -= OnFruitEaten;
    }

    public bool Running => step != Step.Idle;

    /// <summary>What it's doing, or why it stopped.</summary>
    public string? Status { get; private set; }

    public bool StatusIsProblem { get; private set; }

    /// <summary>The game shows a window auto feed can start from.</summary>
    public bool CanStart => IsUsable(GetAddon(TendAddon)) || feedModeAddonId != 0;

    public void Start()
    {
        if (Running)
            return;

        fedThisRun = 0;
        if (!CanStart)
        {
            Stop("Open Tend to Chocobo at the stable first.", true);
            return;
        }

        Enter(Step.PressFeed, TimeSpan.FromSeconds(5));
    }

    public void Stop(string? why = null, bool problem = false)
    {
        if (Running)
            Plugin.Log.Information($"[autofeed] stopped at {step}: {why}");
        step = Step.Idle;
        fruit = -1;
        Status = why;
        StatusIsProblem = problem;
    }

    private void Enter(Step next, TimeSpan timeout, TimeSpan? wait = null)
    {
        var now = DateTime.UtcNow;
        step = next;
        deadline = now + timeout + (wait ?? TimeSpan.Zero);
        notBefore = now + (wait ?? TimeSpan.Zero);
    }

    private void OnFruitEaten(int f) => eaten = f;

    private void OnRefused(string why) => refused = why;

    private void OnInventoryValues(AddonEvent type, AddonArgs args)
    {
        IEnumerable<AtkValuePtr>? values = args switch
        {
            AddonSetupArgs s => s.AtkValueEnumerable,
            AddonRefreshArgs r => r.AtkValueEnumerable,
            _ => null,
        };
        if (values is null || feedPrompt.Length == 0)
            return;

        int? mode = null;
        var texts = new List<string>();
        foreach (var v in values.Take(16))
        {
            var value = v.GetValue();
            if (texts.Count == 0 && value is int m)
                mode = m;
            texts.Add(v.ValueType.ToString().Contains("String") ? value?.ToString() ?? "" : "");
        }

        var prompt = texts.IndexOf(feedPrompt);
        if (prompt < 0)
            return;

        // 1 opens the feeding mode, 2 ends it.
        if (mode == 1)
        {
            feedModeAddonId = args.Addon.Id;
            feedModeLabel = prompt > 0 ? texts[prompt - 1] : null;
        }
        else
        {
            feedModeAddonId = 0;
        }
    }

    private void OnInventoryClosed(AddonEvent type, AddonArgs args)
    {
        if (args.Addon.Id == feedModeAddonId)
            feedModeAddonId = 0;
    }

    private void OnUpdate(IFramework framework)
    {
        if (step == Step.Idle)
            return;

        var now = DateTime.UtcNow;
        if (!Plugin.ClientState.IsLoggedIn || Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51])
        {
            Stop("Stopped: you left the area.", true);
            return;
        }

        if (IsUsable(GetAddon("SelectYesno")))
        {
            Stop("Stopped: the game is asking you something. Answer it, then press Auto feed again.", true);
            return;
        }

        if (now < notBefore)
            return;

        try
        {
            Tick(now);
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Auto feed failed.");
            Stop("Stopped: something went wrong (see /xllog).", true);
        }
    }

    private void Tick(DateTime now)
    {
        var timedOut = now > deadline;
        switch (step)
        {
            case Step.PressFeed:
            {
                if (feeding.NextFruit() is not { } next)
                {
                    Stop(fedThisRun > 0 ? $"Done: fed {fedThisRun} fruit(s)." : "Nothing left to feed.");
                    return;
                }

                if (!TryFindFruit(next, out _, out _))
                {
                    Stop($"Stopped: you have no {fruitNames[next]} left.", true);
                    return;
                }

                fruit = next;
                Status = $"Feeding {fruitNames[fruit]}…";
                StatusIsProblem = false;

                // Already in the inventory's feeding mode (Feed was pressed by hand): pick the fruit right away.
                if (feedModeAddonId != 0)
                {
                    Enter(Step.PickFruit, TimeSpan.FromSeconds(3));
                    return;
                }

                var tend = GetAddon(TendAddon);
                if (!IsUsable(tend))
                {
                    if (timedOut)
                        Stop("Stopped: the Tend to Chocobo window isn't open.", true);
                    return;
                }

                var count = ValueInt(tend, TendCountIndex);
                var index = -1;
                for (var i = 0; i < count; i++)
                {
                    if (feedLabels.Contains(ValueText(tend, TendFirstEntry + i)))
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    Stop("Stopped: couldn't find Feed in the Tend to Chocobo window.", true);
                    return;
                }

                Plugin.Log.Information($"[autofeed] Tend to Chocobo: Feed (entry {index}) for {fruitNames[fruit]}");
                var values = stackalloc AtkValue[1];
                new Span<AtkValue>(values, 1).Clear();
                values[0].SetInt(index);
                tend->FireCallback(1, values);
                Enter(Step.WaitFeedMode, TimeSpan.FromSeconds(5));
                return;
            }

            case Step.WaitFeedMode:
                if (feedModeAddonId != 0)
                    Enter(Step.PickFruit, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(300));
                else if (timedOut)
                    Stop("Stopped: the list to pick a fruit from didn't open.", true);
                return;

            case Step.PickFruit:
            {
                if (feedModeAddonId == 0)
                {
                    Stop("Stopped: the list to pick a fruit from closed.", true);
                    return;
                }

                if (!TryFindFruit(fruit, out bag, out slot))
                {
                    Stop($"Stopped: you have no {fruitNames[fruit]} left.", true);
                    return;
                }

                Plugin.Log.Information($"[autofeed] item menu for {fruitNames[fruit]} at {bag}/{slot}");
                AgentInventoryContext.Instance()->OpenForItemSlot(bag, slot, 0, feedModeAddonId);
                Enter(Step.WaitItemMenu, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(100));
                return;
            }

            case Step.WaitItemMenu:
            {
                var menu = GetAddon(ItemMenuAddon);
                if (!IsUsable(menu))
                {
                    if (timedOut)
                        Stop("Stopped: the fruit's item menu didn't open.", true);
                    return;
                }

                // The menu must be for the planned fruit, in the slot it was opened for.
                var agent = AgentInventoryContext.Instance();
                var item = InventoryManager.Instance()->GetInventoryContainer(bag)->GetInventorySlot(slot);
                if (agent->TargetInventoryId != bag || agent->TargetInventorySlotId != slot || item == null || item->ItemId != Fruit.All[fruit].ItemId)
                {
                    Stop("Stopped: the item menu isn't for the planned fruit.", true);
                    return;
                }

                var count = ValueInt(menu, MenuCountIndex);
                var index = -1;
                for (var i = 0; i < count; i++)
                {
                    var text = ValueText(menu, MenuFirstEntry + i);
                    if (text.Length > 0 && (text == feedModeLabel || feedLabels.Contains(text)))
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    Stop("Stopped: Feed isn't in the fruit's item menu.", true);
                    return;
                }

                Plugin.Log.Information($"[autofeed] item menu: Feed (entry {index})");
                eaten = null;
                refused = null;
                countBefore = GameReader.ReadFruitCounts()?[fruit];
                var values = stackalloc AtkValue[5];
                new Span<AtkValue>(values, 5).Clear();
                values[0].SetInt(0);
                values[1].SetInt(index);
                values[2].SetUInt(0);
                menu->FireCallback(5, values, true);
                Enter(Step.WaitEaten, TimeSpan.FromSeconds(20));
                return;
            }

            case Step.WaitEaten:
                if (refused is { } why)
                {
                    Stop($"Stopped: {why}", true);
                }
                else if (eaten is { } f)
                {
                    if (f >= 0 && f != fruit)
                    {
                        Stop($"Stopped: your chocobo ate {fruitNames[f]} instead of {fruitNames[fruit]}.", true);
                        return;
                    }

                    fedThisRun++;
                    Enter(Step.WaitWindow, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500));
                }
                else if (timedOut)
                {
                    // The chat confirmation went missing, but the fruit is gone from the inventory: it was eaten.
                    var countNow = GameReader.ReadFruitCounts()?[fruit];
                    if (countBefore is { } before && countNow is { } after && after < before)
                    {
                        Plugin.Log.Information($"[autofeed] no confirmation for {fruitNames[fruit]}, but it left the inventory ({before} -> {after}): counted it");
                        watcher.RecordWithoutConfirmation(fruit);
                        fedThisRun++;
                        Enter(Step.WaitWindow, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500));
                    }
                    else
                    {
                        Stop("Stopped: the game didn't confirm the feeding, and the fruit is still in your inventory.", true);
                    }
                }

                return;

            case Step.WaitWindow:
                if (IsUsable(GetAddon(TendAddon)))
                    Enter(Step.PressFeed, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(400));
                else if (timedOut)
                    Stop("Stopped: the Tend to Chocobo window didn't come back.", true);
                return;
        }
    }

    private static bool TryFindFruit(int fruit, out InventoryType bag, out int slot)
    {
        var inv = InventoryManager.Instance();
        var id = Fruit.All[fruit].ItemId;
        foreach (var b in Bags)
        {
            var container = inv->GetInventoryContainer(b);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId == id && item->Quantity > 0)
                {
                    bag = b;
                    slot = i;
                    return true;
                }
            }
        }

        bag = default;
        slot = -1;
        return false;
    }

    private static AtkUnitBase* GetAddon(string name)
    {
        var ptr = Plugin.GameGui.GetAddonByName(name);
        return ptr.IsNull ? null : (AtkUnitBase*)ptr.Address;
    }

    private static bool IsUsable(AtkUnitBase* addon) => addon != null && addon->IsVisible && addon->IsReady;

    private static AtkValuePtr? Value(AtkUnitBase* addon, int index)
        => addon == null || index < 0 || index >= addon->AtkValuesCount ? null : new AtkValuePtr((nint)(addon->AtkValues + index));

    private static string ValueText(AtkUnitBase* addon, int index)
        => Value(addon, index) is { } v && v.ValueType.ToString().Contains("String") ? v.GetValue()?.ToString() ?? "" : "";

    private static int ValueInt(AtkUnitBase* addon, int index)
        => Value(addon, index)?.GetValue() switch
        {
            int i => i,
            uint u => (int)u,
            _ => 0,
        };
}
