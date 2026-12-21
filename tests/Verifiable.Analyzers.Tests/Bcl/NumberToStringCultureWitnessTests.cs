using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading;
using Xunit;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// #356: runtime facts about the parameterless <c>ToString()</c> of the number types under a hostile current culture. They are
/// the premise of listing it as total in the manifest: a culture that only changes data (signs, separators, digits, NaN and
/// infinity symbols) never makes it throw, but a <see cref="CultureInfo"/> subclass whose <c>NumberFormat</c> throws or returns
/// null does, for every type that reads the number format (negative integers, floats, decimal, Half, Int128, BigInteger).
/// </summary>
public class NumberToStringCultureWitnessTests
{
    private sealed class ThrowingFormatCulture : CultureInfo
    {
        public ThrowingFormatCulture() : base("") { }

        public override NumberFormatInfo NumberFormat
        {
            get => throw new InvalidOperationException("hostile culture");
            set => _ = value;
        }
    }

    private sealed class NullFormatCulture : CultureInfo
    {
        public NullFormatCulture() : base("") { }

        public override NumberFormatInfo NumberFormat
        {
            get => null!;
            set => _ = value;
        }
    }

    public static IEnumerable<object[]> Values() =>
    [
        [(sbyte)-5], [(short)-5], [-5], [-5L], [(nint)(-5)], [-5.5f], [-5.5], [-5.5m], [(Half)(-1.5)], [(Int128)(-5)], [new BigInteger(-5)],
        [double.NaN], [double.PositiveInfinity],
        [(byte)5], [(ushort)5], [5u], [5UL], [(nuint)5], [(UInt128)5],
    ];

    public static IEnumerable<object[]> SignedValues() =>
    [
        [(sbyte)-5], [(short)-5], [-5], [-5L], [(nint)(-5)], [-5.5f], [-5.5], [-5.5m], [(Half)(-1.5)], [(Int128)(-5)], [new BigInteger(-5)],
    ];

    public static IEnumerable<object[]> UnsignedValues() =>
    [
        [(byte)5], [(ushort)5], [5u], [5UL], [(nuint)5], [(UInt128)5],
    ];

    private static string? InCulture(CultureInfo culture, object value)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            return value.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void DataOnlyHostileCulture_DoesNotThrow(object value)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        var nf = culture.NumberFormat;
        nf.NegativeSign = string.Empty;
        nf.PositiveSign = string.Empty;
        nf.NaNSymbol = string.Empty;
        nf.PositiveInfinitySymbol = string.Empty;
        nf.NegativeInfinitySymbol = string.Empty;
        nf.DigitSubstitution = DigitShapes.NativeNational;
        Assert.NotNull(InCulture(culture, value));
        nf.NegativeSign = new string('x', 100_000);
        Assert.NotNull(InCulture(culture, value));
    }

    [Theory]
    [MemberData(nameof(SignedValues))]
    public void CultureSubclassWithThrowingNumberFormat_MakesSignedAndFloatingToStringThrow(object value) =>
        Assert.Throws<InvalidOperationException>(() => InCulture(new ThrowingFormatCulture(), value));

    [Theory]
    [MemberData(nameof(SignedValues))]
    public void CultureSubclassWithNullNumberFormat_MakesSignedAndFloatingToStringThrow(object value) =>
        Assert.Throws<NullReferenceException>(() => InCulture(new NullFormatCulture(), value));

    [Theory]
    [MemberData(nameof(UnsignedValues))]
    public void CultureSubclassWithThrowingNumberFormat_DoesNotAffectUnsignedToString(object value) =>
        Assert.NotNull(InCulture(new ThrowingFormatCulture(), value));

    // ---- #356: the six unsigned types never read the culture (the owner's lift, #378). Console probe on .NET 8, 9, 10 and 11: same result.

    public static IEnumerable<object[]> UnsignedMinMidMaxValues() =>
    [
        [(byte)0], [(byte)128], [byte.MaxValue],
        [(ushort)0], [(ushort)32768], [ushort.MaxValue],
        [0u], [2147483648u], [uint.MaxValue],
        [0UL], [1UL << 63], [ulong.MaxValue],
        [(nuint)0], [nuint.MaxValue >> 1], [nuint.MaxValue],
        [UInt128.Zero], [UInt128.MaxValue >> 1], [UInt128.MaxValue],
    ];

    private static CultureInfo HostileData(int kind)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        var nf = culture.NumberFormat;
        switch (kind)
        {
            case 0:
                nf.NegativeSign = string.Empty;
                nf.PositiveSign = string.Empty;
                nf.NaNSymbol = string.Empty;
                break;
            case 1:
                nf.NegativeSign = "\u2212\u2212";
                nf.DigitSubstitution = DigitShapes.NativeNational;
                nf.NativeDigits = ["\u0660", "\u0661", "\u0662", "\u0663", "\u0664", "\u0665", "\u0666", "\u0667", "\u0668", "\u0669"];
                break;
            default:
                nf.NegativeSign = new string('x', 100_000);
                nf.DigitSubstitution = DigitShapes.Context;
                break;
        }

        return culture;
    }

    private static CultureInfo Hostile(int kind) => kind switch
    {
        3 => new ThrowingFormatCulture(),
        4 => new NullFormatCulture(),
        _ => HostileData(kind),
    };

    [Theory]
    [MemberData(nameof(UnsignedMinMidMaxValues))]
    public void UnsignedToString_IsTotalAndNonNull_UnderEveryHostileCultureInEveryPlace(object value)
    {
        var savedCurrent = Thread.CurrentThread.CurrentCulture;
        var savedDefault = CultureInfo.DefaultThreadCurrentCulture;
        try
        {
            for (var kind = 0; kind <= 4; kind++)
            {
                // CultureInfo.CurrentCulture, which sets the thread's culture.
                CultureInfo.CurrentCulture = Hostile(kind);
                Assert.NotNull(value.ToString());

                // Thread.CurrentThread.CurrentCulture.
                Thread.CurrentThread.CurrentCulture = Hostile(kind);
                Assert.NotNull(value.ToString());

                // DefaultThreadCurrentCulture, read by a new thread.
                CultureInfo.DefaultThreadCurrentCulture = Hostile(kind);
                string? onNewThread = null;
                Exception? failure = null;
                var thread = new Thread(() =>
                {
                    try { onNewThread = value.ToString(); }
                    catch (Exception e) { failure = e; }
                });
                thread.Start();
                thread.Join();
                Assert.Null(failure);
                Assert.NotNull(onNewThread);
                CultureInfo.DefaultThreadCurrentCulture = savedDefault;
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = savedCurrent;
            CultureInfo.DefaultThreadCurrentCulture = savedDefault;
        }
    }

    public enum ByteKind : byte { A = 5 }

    public enum UIntKind : uint { A = 5 }

    public enum SignedKind { A = -5 }

    /// <summary>
    /// <c>char</c> and enums are not in the owner's list (#378), so they are not lifted by #356. Facts, so the list stays
    /// deliberate: neither reads the number format under a throwing culture, but they are different members (<c>char.ToString</c>
    /// was already modelled; <c>Enum.ToString</c> is not listed) and nothing here asks for them.
    /// </summary>
    [Fact]
    public void CharAndEnumToString_AreNotPartOfTheUnsignedList()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new ThrowingFormatCulture();
            Assert.NotNull('a'.ToString());
            object[] enums = [ByteKind.A, UIntKind.A, SignedKind.A];
            foreach (var value in enums)
            {
                Assert.NotNull(value.ToString());
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
