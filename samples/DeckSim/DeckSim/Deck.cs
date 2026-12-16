using System.Collections.Immutable;
using System.Globalization;

namespace DeckSim;

/// <summary>D = (c_cmd, L_99): a commander and exactly 99 other cards, with ids 1 to 100.</summary>
public sealed record Deck(string Name, Card Commander, ImmutableArray<Card> Library)
{
    public const int Size = 100;

    public static Deck Create(string name, Card commander, IReadOnlyList<Card> library)
    {
        if (library.Count != Size - 1)
        {
            throw new InvalidDeckException(string.Create(CultureInfo.InvariantCulture, $"Deck '{name}' has {library.Count} cards besides the commander; it needs {Size - 1}."));
        }

        var ids = library.Select(c => c.Id).Append(commander.Id).ToHashSet();
        if (ids.Count != Size || ids.Min() != 1 || ids.Max() != Size)
        {
            throw new InvalidDeckException(string.Create(CultureInfo.InvariantCulture, $"Deck '{name}' must number its cards 1 to {Size} with no repeats."));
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
