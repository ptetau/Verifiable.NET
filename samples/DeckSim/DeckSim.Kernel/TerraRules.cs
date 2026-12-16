using Verifiable.Contracts;

namespace DeckSim.Kernel;

/// <summary>Terra, Herald of Hope's reanimation rule (VC-3).</summary>
public static class TerraRules
{
    public const int MaxReanimatePower = 3;
    public const int ReanimateCost = 2;
    public const int TranceMill = 2;

    public static bool IsTerraLegal(CardType type, int power)
    {
        Spec.Ensures<bool>(
            result => result == (type == CardType.Creature && power <= 3),
            "VC-3: Terra returns only a creature card with power 3 or less.");

        return type == CardType.Creature && power <= MaxReanimatePower;
    }
}
