using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Numerics;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// An immutable SMT term that carries its sort. Only the factories of <see cref="Terms"/> build one (and <see cref="Raw"/> for text
/// not yet migrated). <see cref="ToString"/> prints through <see cref="SmtPrinter"/>, so a term can sit inside an
/// interpolated string. Two terms are equal when their sort and printed text are equal.
/// </summary>
internal sealed partial class SmtTerm : IEquatable<SmtTerm>
{
    private SmtTerm(SmtSort sort, SmtTermKind kind, string head, object? value = null, int[]? indices = null, SmtTerm[]? args = null, bool rounded = false)
    {
        Sort = sort;
        Kind = kind;
        Head = head;
        Value = value;
        Indices = new ReadOnlyCollection<int>(indices is null ? Array.Empty<int>() : (int[])indices.Clone());
        Args = new ReadOnlyCollection<SmtTerm>(args is null ? Array.Empty<SmtTerm>() : (SmtTerm[])args.Clone());
        Rounded = rounded;
    }

    public SmtSort Sort { get; }

    public SmtTermKind Kind { get; }

    /// <summary>The operator, the variable name, or the raw text.</summary>
    public string Head { get; }

    /// <summary>The literal value: a <see cref="BigInteger"/>, <see cref="decimal"/>, <see cref="double"/>, <see cref="string"/> or <see cref="bool"/>.</summary>
    public object? Value { get; }

    /// <summary>The indices of an indexed operator, as in <c>(_ extract 7 0)</c>.</summary>
    public IReadOnlyList<int> Indices { get; }

    public IReadOnlyList<SmtTerm> Args { get; }

    /// <summary>Whether the operator takes the rounding mode (always round to nearest, ties to even, as C# does).</summary>
    public bool Rounded { get; }

    /// <summary>The one way for text that is not yet a typed term to enter one. The sort is the caller's claim and is not checked against the text.</summary>
    public static SmtTerm Raw(string text, SmtSort sort)
    {
        Terms.NotNull(text, nameof(text));
        Terms.NotNull(sort, nameof(sort));
        return new SmtTerm(sort, SmtTermKind.Raw, text);
    }

    public bool Equals(SmtTerm? other) => other is not null && Sort.Equals(other.Sort) && string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is SmtTerm other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());

    public override string ToString() => SmtPrinter.Print(this);
}
