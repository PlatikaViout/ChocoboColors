using ChocoboColors.Coloring;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.Text;

namespace ChocoboColors.Game;

/// <summary>Reads the chocobo's color and the snack counts from game memory.</summary>
public static unsafe class GameReader
{
    // CompanionInfo holds two plumage colors (Stain row ids). Checked in game (December 2026): byte 0x45 is the
    // color the chocobo has now. Byte 0x40, which ClientStructs names CurrentColorStainId, is the color it had
    // before its last change (byte 0x44 held the same value).
    private const int CurrentStainOffset = 0x45;
    private const int PreviousStainOffset = 0x40;

    /// <summary>The chocobo's current color as a Stain row id; 0 when the game hasn't loaded it.</summary>
    public static byte ReadCurrentStainId() => ReadCompanionByte(CurrentStainOffset);

    private static byte ReadCompanionByte(int offset)
    {
        if (!Plugin.ClientState.IsLoggedIn)
            return 0;

        var ui = UIState.Instance();
        return ui == null ? (byte)0 : ((byte*)&ui->Buddy.CompanionInfo)[offset];
    }

    /// <summary>Whether the player's chocobo is in a stable.</summary>
    public static bool IsChocoboInStable()
    {
        var ps = PlayerState.Instance();
        return ps != null && ps->IsPlayerStateFlagSet(PlayerStateFlag.IsBuddyInStable);
    }

    /// <summary>The raw companion bytes around the colors, for the window's troubleshooting tooltip.</summary>
    public static string Describe()
    {
        var ui = UIState.Instance();
        if (ui == null)
            return "";

        var info = (byte*)&ui->Buddy.CompanionInfo;
        var sb = new StringBuilder($"current (0x45) = {info[CurrentStainOffset]}, previous (0x40) = {info[PreviousStainOffset]}\nbytes 0x34-0x4F: ");
        for (var i = 0x34; i < 0x50; i++)
            sb.Append($"{info[i]:X2}");
        return sb.ToString();
    }

    /// <summary>How many of each fruit are in the inventory (NQ and HQ), indexed like <see cref="Fruit.All"/>; null when unavailable.</summary>
    public static int[]? ReadFruitCounts()
    {
        if (!Plugin.ClientState.IsLoggedIn)
            return null;

        var inv = InventoryManager.Instance();
        if (inv == null)
            return null;

        var counts = new int[Fruit.All.Length];
        for (var i = 0; i < counts.Length; i++)
        {
            var id = Fruit.All[i].ItemId;
            counts[i] = inv->GetInventoryItemCount(id) + inv->GetInventoryItemCount(id, true);
        }

        return counts;
    }
}
