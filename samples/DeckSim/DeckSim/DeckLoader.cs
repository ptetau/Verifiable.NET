using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeckSim.Kernel;

namespace DeckSim;

/// <summary>
/// Reads a deck from JSON. Tags use the spec's identifiers (mill, loot, sac_outlet, ...).
/// <code>
/// { "name": "...",
///   "commander": { "name": "Terra, Herald of Hope", "mv": 3, "type": "Creature", "power": 3, "tags": ["evasion"] },
///   "cards": [ { "name": "Plains", "count": 9, "type": "Land" },
///              { "name": "Viscera Seer", "mv": 1, "type": "Creature", "power": 1, "tags": ["sac_outlet"] } ] }
/// </code>
/// </summary>
public static class DeckLoader
{
    private static readonly Dictionary<string, Tag> TagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mill"] = Tag.Mill,
        ["loot"] = Tag.Loot,
        ["sac_outlet"] = Tag.SacOutlet,
        ["self_sac"] = Tag.SelfSac,
        ["fodder"] = Tag.Fodder,
        ["ramp"] = Tag.Ramp,
        ["reanimate"] = Tag.Reanimate,
        ["death_draw"] = Tag.DeathDraw,
        ["death_drain"] = Tag.DeathDrain,
        ["death_mana"] = Tag.DeathMana,
        ["etb_value"] = Tag.EtbValue,
        ["evasion"] = Tag.Evasion,
        ["evasion_enabler"] = Tag.EvasionEnabler,
        ["haste_enabler"] = Tag.HasteEnabler,
        ["removal"] = Tag.Removal,
        ["protection"] = Tag.Protection,
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Deck Load(string path) => Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));

    public static Deck Parse(string json, string fallbackName = "deck")
    {
        var file = JsonSerializer.Deserialize<DeckFile>(json, JsonOptions)
            ?? throw new InvalidDeckException("The deck file is empty.");
        if (file.Commander is null || file.Cards is null)
        {
            throw new InvalidDeckException("A deck file needs a 'commander' and a 'cards' list.");
        }

        var commander = ToCard(file.Commander, id: 1);
        var cards = new List<Card>();
        var nextId = 2;
        foreach (var entry in file.Cards)
        {
            for (var i = 0; i < Math.Max(1, entry.Count); i++)
            {
                cards.Add(ToCard(entry, nextId++));
            }
        }

        return Deck.Create(file.Name ?? fallbackName, commander, cards);
    }

    private static Card ToCard(CardEntry entry, int id)
    {
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            throw new InvalidDeckException(string.Create(CultureInfo.InvariantCulture, $"Card {id} has no name."));
        }

        if (!Enum.TryParse<CardType>(entry.Type, ignoreCase: true, out var type))
        {
            throw new InvalidDeckException($"Card '{entry.Name}' has unknown type '{entry.Type}'.");
        }

        var tags = Tag.None;
        foreach (var name in entry.Tags ?? [])
        {
            if (!TagNames.TryGetValue(name, out var tag))
            {
                throw new InvalidDeckException($"Card '{entry.Name}' has unknown tag '{name}'.");
            }

            tags |= tag;
        }

        // Spec 1.1: power is defined for creatures only, and 0 otherwise.
        var power = type == CardType.Creature ? entry.Power : 0;
        return new Card(id, entry.Name, entry.Mv, type, power, type == CardType.Land ? Tag.None : tags);
    }

    /// <summary>
    /// D_cantrip (VC-4): 37 lands and 62 zero-power cantrips, led by a zero-power commander so that P(T_max) = 0.
    /// </summary>
    public static Deck CantripControl()
    {
        var commander = new Card(1, "Zero-Power Control Commander", 2, CardType.Creature, 0, Tag.None);
        var cards = new List<Card>();
        for (var id = 2; id <= 38; id++)
        {
            cards.Add(new Card(id, "Island", 0, CardType.Land, 0, Tag.None));
        }

        for (var id = 39; id <= 100; id++)
        {
            cards.Add(new Card(id, "Cantrip", 1, CardType.Sorcery, 0, Tag.None));
        }

        return Deck.Create("Cantrip control (VC-4)", commander, cards);
    }

    private sealed record DeckFile(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("commander")] CardEntry? Commander,
        [property: JsonPropertyName("cards")] List<CardEntry>? Cards);

    private sealed record CardEntry(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("count")] int Count,
        [property: JsonPropertyName("mv")] int Mv,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("power")] int Power,
        [property: JsonPropertyName("tags")] List<string>? Tags);
}
