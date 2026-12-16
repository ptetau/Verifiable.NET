using DeckSim.Kernel;

namespace DeckSim;

/// <summary>An immutable physical card (section 1.1). Identity is <see cref="Id"/>.</summary>
public sealed record Card(int Id, string Name, int ManaValue, CardType Type, int Power, Tag Tags)
{
    public const Tag DeathPayoffs = Tag.DeathDraw | Tag.DeathDrain | Tag.DeathMana;
    public const Tag StrategicTags = Tag.Mill | Tag.Reanimate | Tag.SacOutlet | DeathPayoffs;

    public bool Has(Tag tag) => (Tags & tag) != Tag.None;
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
