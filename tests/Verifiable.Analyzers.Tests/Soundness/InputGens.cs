using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using GalaxyCheck;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Tests.Soundness;

/// <summary>
/// GalaxyCheck generators of inputs for the runtime cross-check. Values lean towards the places bugs hide: small
/// numbers, zero, the edges of each type, empty and short strings, and odd characters.
/// </summary>
internal static class InputGens
{
    private static readonly string[] Words =
        ["", "a", "b", "ab", "ba", "abc", "aab", "A", " ", "  a ", "\0", "é", "😀", "aaaaaaaaaaaaaaaa", "Hello, World"];

    private static readonly char[] Chars =
        ['a', 'b', 'z', 'A', 'Z', '0', '9', ' ', '\0', '\n', '\u007F', '\u0080', 'é', '\uD800', '￿', (char)65, (char)255, (char)256];

    public static IGen<object?>? For(ITypeSymbol type)
    {
        var isNullable = type.NullableAnnotation == NullableAnnotation.Annotated;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableValue)
        {
            var inner = For(nullableValue.TypeArguments[0]);
            return inner is null ? null : Gen.Choose((inner, 8), (Gen.Constant<object?>(null), 2));
        }

        IGen<object?>? gen = type.SpecialType switch
        {
            SpecialType.System_Boolean => Gen.Boolean().Select(b => (object?)b),
            SpecialType.System_SByte => Integers(sbyte.MinValue, sbyte.MaxValue).Select(v => (object?)(sbyte)v),
            SpecialType.System_Byte => Integers(byte.MinValue, byte.MaxValue).Select(v => (object?)(byte)v),
            SpecialType.System_Int16 => Integers(short.MinValue, short.MaxValue).Select(v => (object?)(short)v),
            SpecialType.System_UInt16 => Integers(ushort.MinValue, ushort.MaxValue).Select(v => (object?)(ushort)v),
            SpecialType.System_Int32 => Integers(int.MinValue, int.MaxValue).Select(v => (object?)(int)v),
            SpecialType.System_UInt32 => Integers(uint.MinValue, uint.MaxValue).Select(v => (object?)(uint)v),
            SpecialType.System_Int64 => Integers(long.MinValue, long.MaxValue).Select(v => (object?)v),
            SpecialType.System_UInt64 => Gen.Choose(
                (Gen.UInt64().Between(0, 20), 6),
                (Gen.Element(new[] { ulong.MaxValue, ulong.MaxValue - 1, (ulong)long.MaxValue, (ulong)long.MaxValue + 1, (ulong)uint.MaxValue + 1 }), 2),
                (Gen.UInt64(), 2)).Select(v => (object?)v),
            // nint and nuint (#194): the range of this process (64-bit on every CI runner), with the 32-bit edges among the edges.
            SpecialType.System_IntPtr => Integers(nint.MinValue, nint.MaxValue).Select(v => (object?)(nint)v),
            SpecialType.System_UIntPtr => Gen.Choose(
                (Gen.UInt64().Between(0, 20), 6),
                (Gen.Element(new[] { (ulong)nuint.MaxValue, (ulong)nuint.MaxValue - 1, uint.MaxValue, (ulong)uint.MaxValue + 1, (ulong)int.MaxValue + 1 }), 2),
                (Gen.UInt64().Between(0, nuint.MaxValue), 2)).Select(v => (object?)(nuint)v),
            SpecialType.System_Char => Gen.Choose(
                (Gen.Element(Chars), 6),
                (Gen.Int32().Between(0, char.MaxValue).Select(i => (char)i), 4)).Select(c => (object?)c),
            SpecialType.System_String => Gen.Choose(
                (Gen.Element(Words), 7),
                (Gen.String(), 3)).Select(s => (object?)s),
            SpecialType.System_Decimal => Gen.Choose(
                (Gen.Int32().Between(-20, 20).Select(i => (decimal)i), 5),
                (Gen.Element(new[] { 0.5m, -0.5m, 0.1m, 1.0000000000000000000000000001m, decimal.MaxValue, decimal.MinValue, decimal.MaxValue - 1, 79228162514264337593543950334.5m }), 3),
                (Gen.Decimal(), 2)).Select(d => (object?)d),
            _ when type.ToDisplayString() == "System.Int128" => WideIntegers(signed: true),
            _ when type.ToDisplayString() == "System.UInt128" => WideIntegers(signed: false),
            _ when type.ToDisplayString() == "System.Half" => Halves(),
            _ => null,
        };

        if (gen is null) return null;
        return isNullable && type.IsReferenceType ? Gen.Choose((gen, 8), (Gen.Constant<object?>(null), 2)) : gen;
    }

    /// <summary>
    /// System.Half (#194): small integers, the edges of binary16 (NaN, the infinities, the zeros, 65504, the smallest normal,
    /// the subnormals, 2048 where the spacing becomes 2) and any bit pattern.
    /// </summary>
    private static IGen<object?> Halves()
    {
        var edges = new ushort[] { 0x7E00, 0x7C00, 0xFC00, 0x0000, 0x8000, 0x7BFF, 0xFBFF, 0x0400, 0x8400, 0x0001, 0x8001, 0x03FF, 0x3C00, 0xBC00, 0x3C01, 0x3BFF, 0x6800, 0x6801, 0x3800 };
        return Gen.Choose(
            (Gen.Int32().Between(-20, 20).Select(i => (Half)i), 5),
            (Gen.Element(edges).Select(BitConverter.UInt16BitsToHalf), 3),
            (Gen.Int32().Between(0, ushort.MaxValue).Select(b => BitConverter.UInt16BitsToHalf((ushort)b)), 2)).Select(h => (object?)h);
    }

    /// <summary>Mostly small values, often a value at or next to an edge of the type, sometimes anything at all.</summary>
    private static IGen<long> Integers(long min, long max)
    {
        var edges = new[] { min, min + 1, -2L, -1L, 0L, 1L, 2L, max - 1, max, 255L, 256L, 65535L, 65536L, int.MaxValue, (long)int.MaxValue + 1, int.MinValue, (long)int.MinValue - 1 }
            .Where(v => v >= min && v <= max)
            .Distinct()
            .ToArray();
        return Gen.Choose(
            (Gen.Int64().Between(Math.Max(min, -20), Math.Min(max, 20)), 6),
            (Gen.Element(edges), 3),
            (Gen.Int64().Between(min, max), 1));
    }

    /// <summary>
    /// <c>Int128</c> or <c>UInt128</c> (#194): mostly small values, often an edge (the type's own, and those of <c>long</c> and
    /// <c>ulong</c>, and the sizes where (double)x is not exact on every runtime), sometimes any 128 bits.
    /// </summary>
    private static IGen<object?> WideIntegers(bool signed)
    {
        var edges = new List<UInt128>
        {
            0, 1, 2, 255, 256, ulong.MaxValue, (UInt128)ulong.MaxValue + 1, (UInt128)long.MaxValue, (UInt128)long.MaxValue + 1,
            (UInt128)1 << 88, ((UInt128)1 << 104) - 1, (UInt128)1 << 127, ((UInt128)1 << 127) - 1, ((UInt128)1 << 127) + 1,
            UInt128.MaxValue, UInt128.MaxValue - 1,
        };
        var bits = from hi in Gen.UInt64() from lo in Gen.UInt64() select ((UInt128)hi << 64) | lo;
        var small = Gen.Int32().Between(-20, 20).Select(i => unchecked((UInt128)(Int128)i));
        var any = Gen.Choose((small, 6), (Gen.Element(edges.ToArray()), 3), (bits, 2));
        // The same bits, read as Int128 (so the edges come in both signs) or as UInt128.
        return signed ? any.Select(u => (object?)unchecked((Int128)u)) : any.Select(u => (object?)u);
    }

    public static IGen<object?[]> Combine(IReadOnlyList<IGen<object?>> gens)
    {
        IGen<ImmutableList<object?>> acc = Gen.Constant(ImmutableList<object?>.Empty);
        foreach (var g in gens)
        {
            var current = acc;
            acc = from list in current
                  from v in g
                  select list.Add(v);
        }

        return acc.Select(l => l.ToArray());
    }
}
