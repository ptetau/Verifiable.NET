namespace Verifiable.Analyzers;

/// <summary>How a part is reached from the value that holds it.</summary>
internal enum ValuePartKind
{
    /// <summary>The value of a <c>Nullable&lt;T&gt;</c> that has one: the same place, not a part.</summary>
    Payload,

    /// <summary>Each element of an <c>ImmutableArray&lt;T&gt;</c> or an array.</summary>
    Element,

    /// <summary>The <c>Value</c> of a <c>Result&lt;T, TError&gt;</c>, read only when it is a success.</summary>
    SuccessValue,

    /// <summary>An element of a tuple (<see cref="ValuePart.Index"/>).</summary>
    TupleElement,

    /// <summary>
    /// Each item of a framework collection that is of its type argument <see cref="ValuePart.Index"/>: an element, a key
    /// or a value.
    /// </summary>
    FrameworkItem,

    /// <summary>The <c>Value</c> of a <c>[TypeAlias&lt;T&gt;]</c> or <c>[Refined&lt;T&gt;]</c> value.</summary>
    AliasValue,

    /// <summary>An instance field (<see cref="ValuePart.Member"/>), or the storage of an auto-property.</summary>
    Field,

    /// <summary>The value itself, seen as one case of its closed family of records (<see cref="ClosedFamily"/>), when it is that case.</summary>
    Case,
}
