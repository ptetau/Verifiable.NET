using Terms = Verifiable.Analyzers.Smt.SmtTerm.Terms;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// One fixed-width CLR integer type as the prover models it: an <c>Int</c>-sorted term known to lie in [<see cref="Min"/>, <see cref="Max"/>].
/// The set is closed. <see langword="nint"/> and <see langword="nuint"/> are the 32 or 64 bit kinds of <see cref="Native"/>, at the width the caller is lowering.
/// </summary>
internal sealed class ClrIntKind : IEquatable<ClrIntKind>
{
    public static readonly ClrIntKind SByte = new("SByte", 8, signed: true);
    public static readonly ClrIntKind Byte = new("Byte", 8, signed: false);
    public static readonly ClrIntKind Int16 = new("Int16", 16, signed: true);
    public static readonly ClrIntKind UInt16 = new("UInt16", 16, signed: false);
    public static readonly ClrIntKind Int32 = new("Int32", 32, signed: true);
    public static readonly ClrIntKind UInt32 = new("UInt32", 32, signed: false);
    public static readonly ClrIntKind Int64 = new("Int64", 64, signed: true);
    public static readonly ClrIntKind UInt64 = new("UInt64", 64, signed: false);

    private ClrIntKind(string name, int bits, bool signed)
    {
        Name = name;
        Bits = bits;
        Signed = signed;
        Min = signed ? -(BigInteger.One << (bits - 1)) : BigInteger.Zero;
        Max = signed ? (BigInteger.One << (bits - 1)) - 1 : (BigInteger.One << bits) - 1;
        Modulus = BigInteger.One << bits;
    }

    public string Name { get; }

    public int Bits { get; }

    public bool Signed { get; }

    public BigInteger Min { get; }

    public BigInteger Max { get; }

    public BigInteger Modulus { get; }

    /// <summary>The eight fixed-width kinds.</summary>
    public static IReadOnlyList<ClrIntKind> Fixed { get; } = new[] { SByte, Byte, Int16, UInt16, Int32, UInt32, Int64, UInt64 };

    /// <summary><see langword="nint"/> or <see langword="nuint"/> at a pinned width of 32 or 64 bits.</summary>
    public static ClrIntKind Native(bool signed, int bits) =>
        bits is 32 or 64
            ? new ClrIntKind(NativeName(signed), bits, signed)
            : throw new ContractLoweringException(FormattableString.Invariant($"A native integer is 32 or 64 bits wide in the model, not {bits}."));

    private static string NativeName(bool signed) => signed ? "IntPtr" : "UIntPtr";

    /// <summary>Whether <c>MinValue / -1</c> throws: the operation is done in this kind (<see langword="int"/>, <see langword="long"/> or a native integer), not promoted to <see langword="int"/>.</summary>
    public bool DivisionCanOverflow => Signed && Bits >= 32;

    /// <summary>A value of this kind, from an <c>Int</c>-sorted term. The term is the caller's claim to be in range.</summary>
    public ClrInt Value(SmtTerm term)
    {
        Terms.NotNull(term, nameof(term));
        return term.Sort.Equals(SmtSort.Int)
            ? new ClrInt(this, term)
            : throw new ContractLoweringException($"A {Name} value is an Int term, not {term.Sort} ({term}).");
    }

    /// <summary>A literal of this kind. It must lie in range.</summary>
    public ClrInt Literal(BigInteger value) =>
        value >= Min && value <= Max
            ? new ClrInt(this, Terms.IntLit(value))
            : throw new ContractLoweringException(FormattableString.Invariant($"{value} is outside the range of {Name} ({Min} to {Max})."));

    public bool Equals(ClrIntKind? other) => other is not null && Bits == other.Bits && Signed == other.Signed && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ClrIntKind other && Equals(other);

    public override int GetHashCode() => Bits * 31 ^ (Signed ? 1 : 0) ^ StringComparer.Ordinal.GetHashCode(Name);

    public override string ToString() => Name.EndsWith("Ptr", StringComparison.Ordinal) ? FormattableString.Invariant($"{Name} ({Bits} bit)") : Name;
}
