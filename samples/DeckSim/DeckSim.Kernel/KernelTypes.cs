using Verifiable.Contracts;

[assembly: Verifiable]

namespace DeckSim.Kernel;

/// <summary>The six card types of the spec (section 1.1).</summary>
public enum CardType
{
    Land = 0,
    Creature = 1,
    Artifact = 2,
    Enchantment = 3,
    Instant = 4,
    Sorcery = 5
}

/// <summary>Why a mana payment was refused.</summary>
public enum ManaError
{
    NotEnoughMana = 0
}

/// <summary>
/// The result of paying a cost from the turn's mana pool and the Treasure tokens (INV-3).
/// </summary>
public readonly record struct ManaPayment(int PoolAfter, int TreasuresAfter, int TreasuresSpent)
{
    [Invariant("INV-3: mana, Treasures and Treasures spent never go below zero.")]
    public bool IsNonNegative() => PoolAfter >= 0 && TreasuresAfter >= 0 && TreasuresSpent >= 0;
}
