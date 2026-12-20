using System;

namespace Verifiable.Analyzers.Smt;

/// <summary>An SMT sort. The set is closed: only the factory members below make one. Sorts compare by value.</summary>
internal sealed class SmtSort : IEquatable<SmtSort>
{
    public static readonly SmtSort Bool = new(SmtSortKind.Bool);
    public static readonly SmtSort Int = new(SmtSortKind.Int);
    public static readonly SmtSort Real = new(SmtSortKind.Real);
    public static readonly SmtSort String = new(SmtSortKind.String);

    private SmtSort(SmtSortKind kind, int first = 0, int second = 0, SmtSort? element = null, SmtSort? value = null, string name = "")
    {
        Kind = kind;
        Width = first;
        Significand = second;
        Element = element;
        Value = value;
        Name = name;
    }

    public SmtSortKind Kind { get; }

    /// <summary>The bit width of a bit-vector, or the exponent width of a float.</summary>
    public int Width { get; }

    public int Significand { get; }

    /// <summary>The element sort of a sequence, or the key sort of an array.</summary>
    public SmtSort? Element { get; }

    public SmtSort? Value { get; }

    public string Name { get; }

    public bool IsNumeric => Kind is SmtSortKind.Int or SmtSortKind.Real;

    public static SmtSort BitVec(int width) =>
        width > 0 ? new SmtSort(SmtSortKind.BitVec, first: width) : throw new ContractLoweringException(FormattableString.Invariant($"A bit-vector needs a positive width, not {width}."));

    public static SmtSort Float(int exponent, int significand) =>
        exponent > 1 && significand > 1 ? new SmtSort(SmtSortKind.Float, exponent, significand) : throw new ContractLoweringException(FormattableString.Invariant($"A float needs exponent and significand widths above 1, not {exponent} and {significand}."));

    public static SmtSort Seq(SmtSort element) => new(SmtSortKind.Seq, element: element);

    public static SmtSort Array(SmtSort key, SmtSort value) => new(SmtSortKind.Array, element: key, value: value);

    public static SmtSort Datatype(string name) =>
        name.Length > 0 ? new SmtSort(SmtSortKind.Datatype, name: name) : throw new ContractLoweringException("A datatype sort needs a name.");

    public bool Equals(SmtSort? other) =>
        other is not null && Kind == other.Kind && Width == other.Width && Significand == other.Significand && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && Equals(Element, other.Element) && Equals(Value, other.Value);

    public override bool Equals(object? obj) => obj is SmtSort other && Equals(other);

    public override int GetHashCode() => (int)Kind * 397 ^ Width * 31 ^ Significand ^ StringComparer.Ordinal.GetHashCode(Name) ^ (Element?.GetHashCode() ?? 0) ^ (Value?.GetHashCode() ?? 0) * 7;

    public override string ToString() => SmtPrinter.Print(this);
}
