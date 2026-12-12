using ChocoboColors.Coloring;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.Text;

namespace ChocoboColors.Game;

/// <summary>Reads the chocobo's color and the snack counts from game memory.</summary>
public static unsafe class GameReader
{
    // CompanionInfo holds two plumage colors (Stain row ids). Checked in game (December 2026):
    // - After a color change, byte 0x45 held the new color, while byte 0x40 (ClientStructs: CurrentColorStainId)
    //   and byte 0x44 still held the color from before it.
    // - On a character that hadn't had a change, byte 0x45 was 0 and bytes 0x40 and 0x44 held the color.
    // So byte 0x45 wins when it's set, and byte 0x40 is the fallback.
    private const int ChangedStainOffset = 0x45;
    private const int StainOffset = 0x40;

    /// <summary>The chocobo's current color as a Stain row id; 0 when the game hasn't loaded it.</summary>
    public static byte ReadCurrentStainId()
    {
        var changed = ReadCompanionByte(ChangedStainOffset);
        return changed != 0 ? changed : ReadCompanionByte(StainOffset);
    }

    /// <summary>The companion bytes around the colors, for the debug info the settings copy.</summary>
    public static string DescribeColorBytes()
    {
        var ui = UIState.Instance();
        if (!Plugin.ClientState.IsLoggedIn || ui == null)
            return "not logged in";

        var info = (byte*)&ui->Buddy.CompanionInfo;
        var sb = new StringBuilder($"0x45 = {info[ChangedStainOffset]}, 0x40 = {info[StainOffset]}, bytes 0x34-0x4F: ");
        for (var i = 0x34; i < 0x50; i++)
            sb.Append($"{info[i]:X2}");
        return sb.ToString();
    }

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
