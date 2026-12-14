using System.Collections.Generic;

namespace Verifiable.Analyzers;

/// <summary>
/// What the entry facts say of a value of one type, one level deep (<see cref="CageEntryContract.Describe"/>): the facts of
/// the type itself, and the parts a reader reads next.
/// </summary>
internal sealed class ValueShape
{
    /// <summary>The facts of the type itself: <see cref="CageEntryFact.ClosedEnum"/>, <see cref="CageEntryFact.NonDefaultArray"/> (every array, by the setting), <see cref="CageEntryFact.TypeRule"/>, <see cref="CageEntryFact.Invariant"/>.</summary>
    public List<CageEntryFact> Own { get; } = [];

    /// <summary>The parts of the value, each with the facts of its own type.</summary>
    public List<ValuePart> Parts { get; } = [];

    /// <summary>
    /// Whether the value is a composite (a record, a class, a struct, a tuple, an array or a framework collection), whose
    /// facts may hold by construction (<see cref="CageEntryContract.IsEnforcedByConstruction"/>); not a nullable, an enum, an
    /// <c>ImmutableArray</c>, a type parameter or a delegate.
    /// </summary>
    public bool KeptByConstructionApplies { get; set; }
}
