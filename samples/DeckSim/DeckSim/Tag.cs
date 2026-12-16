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
