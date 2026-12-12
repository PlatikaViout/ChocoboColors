namespace ChocoboColors.Coloring;

/// <summary>A chocobo snack and how it moves the feather color. Item ids are from the game's Item sheet.</summary>
public sealed record Fruit(uint ItemId, string EnglishName, int DeltaR, int DeltaG, int DeltaB)
{
    // The order is part of the saved config (feeding plans store indexes into it): only append.
    public static readonly Fruit[] All =
    [
        new(8157, "Xelphatol Apple", 5, -5, -5),
        new(8159, "Mamook Pear", -5, 5, -5),
        new(8161, "O'Ghomoro Berries", -5, -5, 5),
        new(8158, "Doman Plum", -5, 5, 5),
        new(8160, "Valfruit", 5, -5, 5),
        new(8162, "Cieldalaes Pineapple", 5, 5, -5),
    ];

    /// <summary>Resets the color to Desert Yellow.</summary>
    public const uint HanLemonItemId = 8163;
}
