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
    Sorcery = 5,
}
