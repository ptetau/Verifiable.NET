using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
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
            set { }
        }
    }

    private sealed class NullFormatCulture : CultureInfo
    {
        public NullFormatCulture() : base("") { }

        public override NumberFormatInfo NumberFormat
        {
            get => null!;
            set { }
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
}
