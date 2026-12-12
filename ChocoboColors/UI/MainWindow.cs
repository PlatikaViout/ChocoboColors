using ChocoboColors.Coloring;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Lumina.Excel.Sheets;
using System;
using System.Linq;
using System.Numerics;

namespace ChocoboColors.UI;

public sealed class MainWindow : Window
{
    private static readonly Vector4 Dim = new(1f, 1f, 1f, 0.55f);
    private static readonly Vector4 Warn = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.55f, 0.9f, 0.5f, 1f);
    private static readonly Vector4 Accent = new(1f, 0.8f, 0.3f, 1f);

    private readonly Configuration config;
    private readonly Feeding feeding;
    private readonly Game.AutoFeeder autoFeeder;
    private readonly (string Name, uint Icon)[] fruitInfo;
    private DateTime copiedAt;

    // Step the list last scrolled to, so it follows the feeding without fighting the mouse wheel.
    private int scrolledTo = -1;

    public MainWindow(Configuration config, Feeding feeding, Game.AutoFeeder autoFeeder)
        : base("Chocobo Colors###ChocoboColorsMain")
    {
        this.config = config;
        this.feeding = feeding;
        this.autoFeeder = autoFeeder;

        var items = Plugin.DataManager.GetExcelSheet<Item>();
        fruitInfo = Fruit.All
            .Select(f => items.GetRowOrDefault(f.ItemId) is { } row ? (row.Name.ExtractText(), (uint)row.Icon) : (f.EnglishName, 0u))
            .ToArray();

        Size = new Vector2(380, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 220), MaximumSize = new Vector2(float.MaxValue) };
    }

    private ColorTable Table => feeding.Table;

    public override void Draw()
    {
        var hasStart = feeding.TryGetStartColor(out var start);
        var target = Table.TryGetByStain(config.TargetStainId, out var t) ? t : Table.Colors[0];

        DrawHeader(hasStart ? start : null, target);
        ImGui.Separator();
        DrawPlan(hasStart ? start : null, target);
    }

    // ---- Header: current color → target, settings ----

    private void DrawHeader(ColorTable.PlumageColor? start, ColorTable.PlumageColor target)
    {
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        float cogWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            cogWidth = ImGui.CalcTextSize(FontAwesomeIcon.Cog.ToIconString()).X + ImGui.GetStyle().FramePadding.X * 2;

        if (start is { } from)
        {
            Swatch(from, 1f);
            ImGui.SameLine();
            ImGui.TextUnformatted(from.Name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(config.CurrentSetByHand ? "Your chocobo's color, set by hand in the settings." : "Your chocobo's color, read from the game.");
        }
        else
        {
            ImGui.TextColored(Warn, "Unknown");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Couldn't read your chocobo's color yet (not logged in, or no companion chocobo).\nSet it by hand in the settings.");
        }

        ImGui.SameLine();
        ImGui.TextColored(Dim, "→");

        // The target dropdown takes what's left of the line, or the next line when that's too little.
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var comboWidth = right - ImGui.GetItemRectMax().X + ImGui.GetWindowPos().X - spacing * 2 - cogWidth;
        if (comboWidth >= 110 * ImGuiHelpers.GlobalScale)
            ImGui.SameLine();
        else
            comboWidth = right - ImGui.GetCursorPosX() - spacing - cogWidth;

        DrawTargetCombo(start?.Index ?? -1, target, comboWidth);

        ImGui.SameLine(right - cogWidth);
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog))
            ImGui.OpenPopup("##settings");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Settings");

        DrawSettings();
    }

    private void DrawTargetCombo(int start, ColorTable.PlumageColor target, float width)
    {
        var size = new Vector2(ImGui.GetFrameHeight());
        var spacing = ImGui.GetStyle().ItemSpacing.X * 0.5f;
        const int perRow = 11;
        var popupWidth = perRow * (size.X + spacing) + ImGui.GetStyle().WindowPadding.X * 2;

        Swatch(target, 1f);
        ImGui.SameLine(0, spacing);
        ImGui.SetNextItemWidth(Math.Max(60, width - size.X - spacing));
        ImGui.SetNextWindowSizeConstraints(new Vector2(popupWidth, 0), new Vector2(popupWidth, 520 * ImGuiHelpers.GlobalScale));
        using var combo = ImRaii.Combo("##target", target.Name, ImGuiComboFlags.HeightLargest);
        if (!combo)
            return;

        var mode = config.Mode;
        if (ImGui.RadioButton("Close match", mode == RecipeMode.CloseMatch))
            SetTarget(target.StainId, RecipeMode.CloseMatch);
        ImGui.SameLine();
        if (ImGui.RadioButton("Fewest fruits", mode == RecipeMode.FewestFruits))
            SetTarget(target.StainId, RecipeMode.FewestFruits);
        ImGui.SameLine();
        ImGuiComponents.HelpMarker(
            "Close match ends within 8 of the exact color, so it works however the game measures \"nearest\".\n\n" +
            "Fewest fruits takes the cheapest recipe that still snaps to the right color, assuming the game snaps by straight-line RGB distance (not confirmed).\n\n" +
            "Both still land on the same color if one channel is off by 3.");

        var totals = start >= 0 ? feeding.GetTotals(start, config.Mode) : null;
        foreach (var group in Table.Groups)
        {
            for (var i = 0; i < group.Count; i++)
            {
                var c = group[i];
                if (i % perRow != 0)
                    ImGui.SameLine(0, spacing);

                var selected = c.StainId == target.StainId;
                using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, selected ? 3f : 0f))
                using (ImRaii.PushColor(ImGuiCol.Border, Accent, selected))
                {
                    if (ImGui.ColorButton($"##t{c.StainId}", c.Color, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoDragDrop, size))
                    {
                        SetTarget(c.StainId, config.Mode);
                        ImGui.CloseCurrentPopup();
                    }
                }

                if (ImGui.IsItemHovered())
                {
                    var n = totals is null ? "working it out…" : c.Index == start ? "current color" : totals[c.Index] < 0 ? "no recipe" : $"{totals[c.Index]} fruits";
                    ImGui.SetTooltip($"{c.Name}\n{n}");
                }
            }
        }
    }

    private void DrawSettings()
    {
        using var popup = ImRaii.Popup("##settings");
        if (!popup)
            return;

        var byHand = config.CurrentSetByHand;
        if (ImGui.Checkbox("Set the current color by hand", ref byHand))
        {
            config.CurrentSetByHand = byHand;
            if (byHand && feeding.LiveStainId != 0)
                config.HandSetStainId = feeding.LiveStainId;
            config.Save();
        }

        if (config.CurrentSetByHand)
        {
            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            var current = Table.TryGetByStain(config.HandSetStainId, out var hc) ? hc.Name : "";
            using var combo = ImRaii.Combo("##handset", current);
            if (combo)
            {
                foreach (var c in Table.Colors)
                {
                    Swatch(c, 0.8f);
                    ImGui.SameLine();
                    if (ImGui.Selectable(c.Name, c.StainId == config.HandSetStainId))
                    {
                        config.HandSetStainId = c.StainId;
                        config.Save();
                    }
                }
            }
        }

        var withStable = config.OpenWithStable;
        if (ImGui.Checkbox("Open with Tend to Chocobo", ref withStable))
        {
            config.OpenWithStable = withStable;
            config.Save();
        }

        ImGui.Separator();
        if (ImGui.Button("Copy debug info"))
        {
            ImGui.SetClipboardText(DebugInfo());
            copiedAt = DateTime.UtcNow;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copies what the plugin reads from the game, to paste into a bug report.");

        if (DateTime.UtcNow - copiedAt < TimeSpan.FromSeconds(3))
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, "Copied.");
        }
    }

    private string DebugInfo()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        var live = feeding.LiveStainId;
        var liveName = Table.TryGetByStain(live, out var lc) ? lc.Name : "unknown";
        var handName = Table.TryGetByStain(config.HandSetStainId, out var hc) ? hc.Name : "none";
        var targetName = Table.TryGetByStain(config.TargetStainId, out var tc) ? tc.Name : "none";
        var counts = feeding.FruitCounts is { } fc ? string.Join(", ", fc) : "unknown";
        var state = feeding.Current is { } s ? System.Text.Json.JsonSerializer.Serialize(s) : "none";
        return $"""
            Chocobo Colors {version}
            Color: {live} ({liveName}), {Game.GameReader.DescribeColorBytes()}
            In stable: {Game.GameReader.IsChocoboInStable()}
            Set by hand: {config.CurrentSetByHand} ({handName}); target: {targetName}, {config.Mode}
            Fruit in inventory (apple, pear, berries, plum, valfruit, pineapple): {counts}
            Tend to Chocobo: {feeding.TendReading}
            Feeding: {state}
            Auto feed: {autoFeeder.Status}
            """;
    }

    private void SetTarget(byte stainId, RecipeMode mode)
    {
        config.TargetStainId = stainId;
        config.Mode = mode;
        feeding.Retarget(stainId, mode);
        config.Save();
    }

    // ---- The plan and the running feeding ----

    private void DrawPlan(ColorTable.PlumageColor? start, ColorTable.PlumageColor target)
    {
        var s = feeding.Current;
        if (s is null && feeding.LastNews is { } news)
            Wrapped(Good, news);

        if (s is { LemonFed: true })
        {
            Wrapped(Accent, "Han Lemon fed: your chocobo goes back to Desert Yellow.");
            DrawTimer(s);
            if (ImGui.Button("Clear"))
                feeding.Clear();
            return;
        }

        if (s is { UnknownEarlier: true })
        {
            Wrapped(Warn, "Your chocobo is already in a feeding cycle the plugin didn't see, so it doesn't know which fruits went in.");
            DrawTimer(s);
            Wrapped(Dim, s.FirstFedUtc is null
                ? "Wait for the new color, then the plugin can plan the next one. Open Tend to Chocobo to see when it's ready."
                : "Wait for the new color, then the plugin can plan the next one.");
            Wrapped(Dim, "To start over now instead, fetch your chocobo from the stable: that cancels the cycle and the fruits already fed.");
            return;
        }

        if (s is null && start is null)
        {
            ImGui.TextWrapped("Set your chocobo's current color by hand in the settings to see a recipe.");
            return;
        }

        var view = feeding.GetPlan(start ?? Table.Colors[0], target, config.Mode);
        if (view is null)
        {
            if (s is null && start?.Index == target.Index)
                Wrapped(Good, $"Your chocobo is already {target.Name}.");
            else
                Wrapped(Warn, "No recipe found for this pair.");
            return;
        }

        var steps = view.Steps;
        var done = view.Done;
        var mode = (s?.Mode ?? config.Mode) == RecipeMode.CloseMatch ? "close match" : "fewest fruits";

        // Status of the six-hour sequence.
        if (s is null)
        {
            ImGui.TextUnformatted($"{steps.Length} fruits");
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"· {mode} · watching");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Feed the first fruit at the stable and the list follows along.");
        }
        else
        {
            ImGui.TextUnformatted($"{done} of {steps.Length} fed");
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"· {mode}");
            DrawTimer(s);
        }

        if (view.Failed)
            Wrapped(Warn, s?.GameSaysFailed == true
                ? "The game says the feather color will no longer change. Take your chocobo out of the stable to start over."
                : "A channel went past 0–255, so this sequence will fail. Take your chocobo out of the stable to start over.");
        if (s is { UnknownEarlier: true })
            Wrapped(Warn, "This feeding started before the plugin was watching, so it doesn't know the earlier fruits and auto feed is off. Wait for the new color, or take your chocobo out of the stable to start over.");
        if (s is { UnknownFruits: > 0 })
            DrawFixList(s);
        if (s?.GameNote is { } note)
            Wrapped(Dim, note);

        if (!view.Failed && done < steps.Length)
        {
            ImGui.TextUnformatted("Next:");
            ImGui.SameLine();
            FruitLabel(steps[done].Fruit, 1.3f);
        }
        else if (!view.Failed && steps.Length > 0)
        {
            Wrapped(Good, "All fed. Leave your chocobo in the stable.");
        }

        DrawButtons(s, view);

        // What's left to feed.
        var left = new int[Fruit.All.Length];
        for (var i = done; i < steps.Length; i++)
            left[steps[i].Fruit]++;
        if (left.Any(n => n > 0))
            DrawFruitTable(left);

        if (s is not null && !view.Failed)
        {
            var snap = Table.Colors[Math.Clamp(Table.Solver.Nearest(view.Running), 0, Table.Colors.Count - 1)];
            Wrapped(Dim, $"If you stop now, it becomes {snap.Name}.");
        }

        DrawSteps(s, view);
    }

    private void DrawButtons(FeedingState? s, Feeding.PlanView view)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var first = true;

        bool Button(string label, bool enabled)
        {
            if (!first)
            {
                var width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
                if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right)
                    ImGui.SameLine();
            }

            first = false;
            using (ImRaii.Disabled(!enabled))
                return ImGui.Button(label);
        }

        var canFeed = !view.Failed && view.Done < view.Steps.Length;
        if (autoFeeder.Running)
        {
            using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.6f, 0.2f, 0.2f, 1f)))
            {
                if (Button("Stop", true))
                    autoFeeder.Stop("Stopped.");
            }
        }
        else
        {
            // The list has to match what the chocobo really ate, or auto feed would follow a wrong plan.
            var listKnown = s is null or { UnknownFruits: 0, UnknownEarlier: false };
            if (Button("Auto feed", canFeed && listKnown && autoFeeder.CanStart))
                autoFeeder.Start();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(!listKnown
                    ? "The list is missing fruits the game confirmed, so auto feed would follow a wrong plan."
                    : autoFeeder.CanStart
                        ? "Feeds the rest of the list through the game's own windows, one fruit at a time. Anything unexpected stops it."
                        : "Open Tend to Chocobo at the stable first.");
        }

        if (Button("Clear", s is not null && !autoFeeder.Running))
            feeding.Clear();

        ImGui.SameLine();
        ImGuiComponents.HelpMarker(
            "The plugin is always watching: feed by hand or with Auto feed, and every fruit the game confirms is added to the list.\n\n" +
            "Feeding a different fruit than planned is fine: the rest of the list is worked out again from there.\n\n" +
            "Clear forgets the feeding. Taking your chocobo out of the stable clears it by itself.");

        if (autoFeeder.Status is { } status)
            Wrapped(autoFeeder.Running ? Accent : autoFeeder.StatusIsProblem ? Warn : Good, status);
    }

    /// <summary>The game confirmed a fruit the plugin couldn't name: ask which one it was.</summary>
    private void DrawFixList(FeedingState s)
    {
        Wrapped(Warn, s.UnknownFruits == 1
            ? "The game confirmed a fruit the plugin couldn't name. Which one was it?"
            : $"The game confirmed {s.UnknownFruits} fruits the plugin couldn't name. Click them in the order you fed them:");

        var size = new Vector2(ImGui.GetTextLineHeight() * 1.4f);
        for (var i = 0; i < Fruit.All.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();

            var (name, icon) = fruitInfo[i];
            var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrEmpty();
            using (ImRaii.PushId($"fix{i}"))
            using (ImRaii.Disabled(autoFeeder.Running))
            {
                if (ImGui.ImageButton(wrap.Handle, size))
                    feeding.RecordFed(i, byHand: true);
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(name);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(s.Fed.Count == 0 || autoFeeder.Running))
        {
            if (ImGui.Button("Undo"))
                feeding.Undo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Removes the last fruit from the list.");
    }

    private void DrawSteps(FeedingState? s, Feeding.PlanView view)
    {
        var steps = view.Steps;
        var done = view.Done;
        var height = Math.Max(ImGui.GetContentRegionAvail().Y, ImGui.GetTextLineHeightWithSpacing() * 5);
        using var child = ImRaii.Child("##steps", new Vector2(-1, height), true);
        if (!child)
            return;

        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var color = i < done ? Dim : i == done ? Accent : new Vector4(1f);
            using (ImRaii.PushColor(ImGuiCol.Text, color))
            {
                ImGui.TextUnformatted($"{i + 1,2}.");
                ImGui.SameLine();
                FruitLabel(step.Fruit);
                if (i < done)
                {
                    ImGui.SameLine();
                    ImGui.TextUnformatted("fed");
                }
            }

            if (step.EntersNewColor)
            {
                ImGui.SameLine();
                ImGui.TextColored(Dim, $"→ {Table.Colors[step.Snap].Name}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The value moves into this color's range here.");
            }

            if (i == done && scrolledTo != done)
            {
                ImGui.SetScrollHereY(0.3f);
                scrolledTo = done;
            }
        }
    }

    private static void DrawTimer(FeedingState s)
    {
        if (s.FirstFedUtc is not { } first)
            return;

        var at = first + Feeding.ColorDelay;
        var left = at - DateTime.UtcNow;
        Wrapped(Dim, left > TimeSpan.Zero
            ? $"New color around {at.ToLocalTime():HH:mm} (in {(int)left.TotalHours}h {left.Minutes:00}m)."
            : "The six hours are up: tend to your chocobo to see the new color.");
    }

    private void DrawFruitTable(int[] counts)
    {
        var have = feeding.FruitCounts;
        using var table = ImRaii.Table("##fruits", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg);
        if (!table)
            return;

        ImGui.TableSetupColumn("Fruit", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Need");
        ImGui.TableSetupColumn("Have");
        ImGui.TableHeadersRow();
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0)
                continue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            FruitLabel(i);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(counts[i].ToString());
            ImGui.TableNextColumn();
            if (have is null)
                ImGui.TextColored(Dim, "–");
            else
                ImGui.TextColored(have[i] >= counts[i] ? Good : Warn, have[i].ToString());
        }
    }

    // ---- Helpers ----

    private static void Wrapped(Vector4 color, string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            ImGui.TextWrapped(text);
    }

    private static void Swatch(ColorTable.PlumageColor c, float scale)
    {
        var size = new Vector2(ImGui.GetTextLineHeight() * scale);
        ImGui.ColorButton($"##sw{c.StainId}", c.Color, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoDragDrop, size);
    }

    private void FruitLabel(int fruit, float scale = 1f)
    {
        var (name, icon) = fruitInfo[fruit];
        if (icon != 0)
        {
            var wrap = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrEmpty();
            ImGui.Image(wrap.Handle, new Vector2(ImGui.GetTextLineHeight() * scale));
            ImGui.SameLine();
        }

        ImGui.TextUnformatted(name);
    }
}
