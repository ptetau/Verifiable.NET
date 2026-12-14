namespace Verifiable.Analyzers;

/// <summary>
/// A fact the prover assumes of a value where it enters a <c>[Verifiable]</c> member (#333), which no proof establishes
/// when the caller is not proved. <see cref="CageEntryContract"/> lists them and says how each one is enforced.
/// </summary>
internal enum CageEntryFact
{
    /// <summary>The member's <c>Spec.Requires</c> and <c>Spec.RequiresWhen</c>.</summary>
    Requires,

    /// <summary>
    /// A value whose type the nullable annotations say is not null (a class, a record, a collection; a value of a type
    /// parameter whose type argument is not nullable) is not null. An <c>[AllowNull]</c> parameter may be null.
    /// </summary>
    NonNull,

    /// <summary>An <c>ImmutableArray&lt;T&gt;</c> marked <c>[NonDefault]</c> (every one, with <c>VerifiableNonDefaultImmutableArrays</c>) is not <see langword="default"/>.</summary>
    NonDefaultArray,

    /// <summary>A value of a closed enum (a <c>[Verifiable]</c> enum, every enum with <c>VerifiableClosedEnums</c>) is one of its declared members.</summary>
    ClosedEnum,

    /// <summary>A <c>[TypeAlias&lt;T&gt;]</c> or <c>[Refined&lt;T&gt;]</c> value meets its <c>IsValid</c>.</summary>
    TypeRule,

    /// <summary>A value of a type with <c>[Invariant]</c> members meets them.</summary>
    Invariant,
}
