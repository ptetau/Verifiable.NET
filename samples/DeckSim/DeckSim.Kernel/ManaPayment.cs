using System.Runtime.InteropServices;
using Verifiable.Contracts;

namespace DeckSim.Kernel;

/// <summary>
/// The result of paying a cost from the turn's mana pool and the Treasure tokens (INV-3).
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ManaPayment(int PoolAfter, int TreasuresAfter, int TreasuresSpent)
{
    [Invariant("INV-3: mana, Treasures and Treasures spent never go below zero.")]
    public bool IsNonNegative() => PoolAfter >= 0 && TreasuresAfter >= 0 && TreasuresSpent >= 0;
}
