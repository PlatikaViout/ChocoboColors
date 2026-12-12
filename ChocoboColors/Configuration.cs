using ChocoboColors.Coloring;
using Dalamud.Configuration;
using System;
using System.Collections.Generic;

namespace ChocoboColors;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public byte TargetStainId { get; set; } = 1; // Snow White

    public RecipeMode Mode { get; set; } = RecipeMode.CloseMatch;

    /// <summary>Use <see cref="HandSetStainId"/> instead of the color read from the game.</summary>
    public bool CurrentSetByHand { get; set; }

    public byte HandSetStainId { get; set; } = ColorTable.DesertYellowStainId;

    /// <summary>Open the window when "Tend to Chocobo" opens the stable's chocobo window.</summary>
    public bool OpenWithStable { get; set; } = true;

    /// <summary>The feeding sequence the game is running (the six-hour window), or null.</summary>
    public FeedingState? Feeding { get; set; }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

/// <summary>A feeding sequence: what the plan is and what has been fed so far. Fruits are indexes into <see cref="Fruit.All"/>.</summary>
[Serializable]
public sealed class FeedingState
{
    public byte StartStainId { get; set; }

    /// <summary>The color the game reported when the feeding started (0 = unknown), to notice the new color arriving.</summary>
    public byte LiveStainIdAtStart { get; set; }

    public byte TargetStainId { get; set; }

    public RecipeMode Mode { get; set; }

    /// <summary>The whole sequence: what was fed, then what is left to feed.</summary>
    public List<int> Plan { get; set; } = [];

    public List<int> Fed { get; set; } = [];

    public DateTime? FirstFedUtc { get; set; }

    /// <summary>The sequence started before the plugin was watching, so earlier fruits are missing.</summary>
    public bool UnknownEarlier { get; set; }

    /// <summary>Fruits the game said were eaten without the plugin seeing which one left the inventory.</summary>
    public int UnknownFruits { get; set; }

    /// <summary>The game said the feather color will no longer change.</summary>
    public bool GameSaysFailed { get; set; }

    /// <summary>A Han Lemon was fed: the color returns to Desert Yellow.</summary>
    public bool LemonFed { get; set; }

    /// <summary>The last notice from the game worth showing, or null.</summary>
    public string? GameNote { get; set; }
}
