using System.Collections.Immutable;
using DeckSim.Kernel;

namespace DeckSim;

/// <summary>The capability tags of section 1.2. A card may carry several.</summary>
[Flags]
public enum Tag
{
    None = 0,
    Mill = 1 << 0,
    Loot = 1 << 1,
    SacOutlet = 1 << 2,
    SelfSac = 1 << 3,
    Fodder = 1 << 4,
    Ramp = 1 << 5,
    Reanimate = 1 << 6,
    DeathDraw = 1 << 7,
    DeathDrain = 1 << 8,
    DeathMana = 1 << 9,
    EtbValue = 1 << 10,
    Evasion = 1 << 11,
    EvasionEnabler = 1 << 12,
    HasteEnabler = 1 << 13,
    Removal = 1 << 14,
    Protection = 1 << 15,
}

/// <summary>An immutable physical card (section 1.1). Identity is <see cref="Id"/>.</summary>
public sealed record Card(int Id, string Name, int ManaValue, CardType Type, int Power, Tag Tags)
{
    public const Tag DeathPayoffs = Tag.DeathDraw | Tag.DeathDrain | Tag.DeathMana;
    public const Tag StrategicTags = Tag.Mill | Tag.Reanimate | Tag.SacOutlet | DeathPayoffs;

    public bool Has(Tag tag) => (Tags & tag) != 0;
    public bool IsLand => Type == CardType.Land;
    public bool IsCreature => Type == CardType.Creature;
    public bool IsPermanent => Type is not (CardType.Instant or CardType.Sorcery);
    public bool IsTerraLegal => TerraRules.IsTerraLegal(Type, Power);
    public int TagCount => System.Numerics.BitOperations.PopCount((uint)Tags);

    /// <summary>μ_strat (section 4.1): 1.5 for cards that serve the Terra plan, else 1.0.</summary>
    public double StrategicWeight => IsTerraLegal || Has(StrategicTags) ? 1.5 : 1.0;

    /// <summary>Instant or sorcery interaction is held for the opponents' turns, not cast in the main phase.</summary>
    public bool IsHeldInteraction => !IsPermanent && Has(Tag.Removal | Tag.Protection);

    public override string ToString() => Name;
}

/// <summary>D = (c_cmd, L_99): a commander and exactly 99 other cards, with ids 1 to 100.</summary>
public sealed record Deck(string Name, Card Commander, ImmutableArray<Card> Library)
{
    public const int Size = 100;

    public static Deck Create(string name, Card commander, IReadOnlyList<Card> library)
    {
        if (library.Count != Size - 1)
        {
            throw new InvalidDeckException($"Deck '{name}' has {library.Count} cards besides the commander; it needs {Size - 1}.");
        }

        var ids = library.Select(c => c.Id).Append(commander.Id).ToHashSet();
        if (ids.Count != Size || ids.Min() != 1 || ids.Max() != Size)
        {
            throw new InvalidDeckException($"Deck '{name}' must number its cards 1 to {Size} with no repeats.");
        }

        if (!commander.IsCreature)
        {
            throw new InvalidDeckException($"The commander of '{name}' must be a creature.");
        }

        var bad = library.Concat([commander]).FirstOrDefault(c => c.ManaValue < 0 || c.Power < 0);
        if (bad is not null)
        {
            throw new InvalidDeckException($"Card '{bad.Name}' has a negative mana value or power.");
        }

        return new Deck(name, commander, [.. library]);
    }
}

public sealed class InvalidDeckException(string message) : Exception(message);

/// <summary>Thrown when a run breaks one of the spec's invariants (INV-1..INV-5, VC-1..VC-3).</summary>
public sealed class InvariantViolationException(string message) : Exception(message);
