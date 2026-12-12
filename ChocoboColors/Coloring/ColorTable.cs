using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ChocoboColors.Coloring;

/// <summary>
/// The 85 plumage colors. They are the first 85 rows of the game's Stain sheet (the base dyes), which gives
/// localized names and the exact RGB values the snapping uses.
/// </summary>
public sealed class ColorTable
{
    public const byte DesertYellowStainId = 36;
    private const uint LastPlumageStainId = 85;

    public readonly record struct PlumageColor(int Index, byte StainId, string Name, Rgb Rgb, Vector4 Color);

    public IReadOnlyList<PlumageColor> Colors { get; }

    /// <summary>Colors grouped by shade like the game's dye window, each group in the game's order.</summary>
    public IReadOnlyList<IReadOnlyList<PlumageColor>> Groups { get; }

    public Solver Solver { get; }

    private readonly Dictionary<byte, int> indexByStain;

    public ColorTable()
    {
        var rows = Plugin.DataManager.GetExcelSheet<Stain>()
            .Where(row => row.RowId is >= 1 and <= LastPlumageStainId)
            .OrderBy(row => row.RowId)
            .ToList();

        Colors = rows.Select((row, i) =>
        {
            var rgb = Rgb.FromStainColor(row.Color);
            return new PlumageColor(i, (byte)row.RowId, row.Name.ExtractText(), rgb, new Vector4(rgb.R / 255f, rgb.G / 255f, rgb.B / 255f, 1f));
        }).ToList();

        Groups = rows.Select((row, i) => (row.Shade, row.SubOrder, Color: Colors[i]))
            .GroupBy(x => x.Shade)
            .OrderBy(g => g.Key)
            .Select(g => (IReadOnlyList<PlumageColor>)g.OrderBy(x => x.SubOrder).Select(x => x.Color).ToList())
            .ToList();

        indexByStain = Colors.ToDictionary(c => c.StainId, c => c.Index);
        Solver = new Solver(Colors.Select(c => c.Rgb).ToList());
    }

    public bool TryGetByStain(byte stainId, out PlumageColor color)
    {
        if (indexByStain.TryGetValue(stainId, out var i))
        {
            color = Colors[i];
            return true;
        }

        color = default;
        return false;
    }
}
