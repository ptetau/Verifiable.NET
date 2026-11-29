using System;
using System.Globalization;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>double</c> and <c>float</c> as IEEE 754 binary64 and binary32 (#127, #143): Z3's floating-point theory, with
/// NaN, the infinities and signed zero, and each operation rounded to nearest, ties to even, as .NET does.
/// </summary>
internal static class SmtFloat
{
    public const string Double = "Float64";
    public const string Single = "Float32";

    /// <summary>Round to nearest, ties to even: the rounding of every C# floating-point operation.</summary>
    public const string Rne = "RNE";

    public static bool IsFloatSort(string sort) => sort is Double or Single;

    public static bool IsFloatingPointType(ITypeSymbol? type) =>
        type?.SpecialType is SpecialType.System_Double or SpecialType.System_Single;

    /// <summary>The exponent and significand widths of the sort (11/53 for double, 8/24 for float).</summary>
    public static (int Exponent, int Significand) Widths(string sort) => sort == Single ? (8, 24) : (11, 53);

    /// <summary><c>(_ to_fp eb sb)</c>: converts a real, a signed bit-vector or another float to <paramref name="sort"/>.</summary>
    public static string ToFp(string sort)
    {
        var (e, s) = Widths(sort);
        return $"(_ to_fp {e} {s})";
    }

    public static string Nan(string sort)
    {
        var (e, s) = Widths(sort);
        return $"(_ NaN {e} {s})";
    }

    public static string PositiveZero(string sort)
    {
        var (e, s) = Widths(sort);
        return $"(_ +zero {e} {s})";
    }

    /// <summary>The exact value of a C# double, as its bit pattern.</summary>
    public static string Literal(double value)
    {
        if (double.IsNaN(value)) return Nan(Double);
        var bits = BitConverter.DoubleToInt64Bits(value);
        var sign = (bits >> 63) & 1;
        var exponent = (bits >> 52) & 0x7FF;
        var fraction = bits & 0xFFFFFFFFFFFFFL;
        return $"(fp #b{sign} #b{Binary(exponent, 11)} #b{Binary(fraction, 52)})";
    }

    /// <summary>The exact value of a C# float, as its bit pattern.</summary>
    public static string Literal(float value)
    {
        if (float.IsNaN(value)) return Nan(Single);
        var bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
        var sign = (bits >> 31) & 1;
        var exponent = (bits >> 23) & 0xFF;
        var fraction = bits & 0x7FFFFF;
        return $"(fp #b{sign} #b{Binary(exponent, 8)} #b{Binary(fraction, 23)})";
    }

    /// <summary>A constant of <paramref name="sort"/>: a double literal, rounded to float for a float sort (as C# does).</summary>
    public static string Literal(double value, string sort) => sort == Single ? Literal((float)value) : Literal(value);

    /// <summary>
    /// An integer as a constant of <paramref name="sort"/>, or null when the integer is not exactly representable there.
    /// </summary>
    public static string? ExactIntegerLiteral(BigInteger value, string sort)
    {
        var d = (double)value;
        if (double.IsInfinity(d) || new BigInteger(d) != value) return null;
        if (sort == Single)
        {
            var f = (float)d;
            if (float.IsInfinity(f) || new BigInteger(f) != value) return null;
            return Literal(f);
        }
        return Literal(d);
    }

    /// <summary>The exact rational value of a finite floating-point term (unspecified for NaN and the infinities).</summary>
    public static string ToReal(string term) => $"(fp.to_real {term})";

    /// <summary>
    /// <c>double.Equals</c> (and <c>EqualityComparer&lt;double&gt;.Default</c>, so record and tuple equality): IEEE
    /// equality, except that NaN equals NaN. <c>-0.0</c> equals <c>0.0</c>.
    /// </summary>
    public static string EqualsTerm(string l, string r) => $"(or (fp.eq {l} {r}) (and (fp.isNaN {l}) (fp.isNaN {r})))";

    /// <summary><c>Math.Max</c> on floating point (IEEE 754:2019 maximum): NaN if either is NaN, and +0 above -0.</summary>
    public static string Max(string a, string b) =>
        $"(ite (not (fp.eq {a} {b})) (ite (fp.isNaN {a}) {a} (ite (fp.lt {b} {a}) {a} {b})) (ite (fp.isNegative {b}) {a} {b}))";

    /// <summary><c>Math.Min</c> on floating point (IEEE 754:2019 minimum): NaN if either is NaN, and -0 below +0.</summary>
    public static string Min(string a, string b) =>
        $"(ite (not (fp.eq {a} {b})) (ite (fp.isNaN {a}) {a} (ite (fp.lt {a} {b}) {a} {b})) (ite (fp.isNegative {a}) {a} {b}))";

    /// <summary>Formats a Z3 floating-point model value (<c>(fp #b0 #b.. #x..)</c>, <c>(_ NaN 11 53)</c>, ...) as C# would print it, or null.</summary>
    public static string? TryFormatModelValue(string raw)
    {
        raw = raw.Trim();
        if (raw.StartsWith("(_ ", StringComparison.Ordinal))
        {
            var parts = raw.Trim('(', ')').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && parts[2] is "11" or "8" && parts[3] is "53" or "24")
            {
                return parts[1] switch
                {
                    "NaN" => "NaN",
                    "+oo" => "Infinity",
                    "-oo" => "-Infinity",
                    "+zero" => "0",
                    "-zero" => "-0",
                    _ => null,
                };
            }
            return null;
        }

        if (!raw.StartsWith("(fp ", StringComparison.Ordinal) || !raw.EndsWith(")", StringComparison.Ordinal))
            return null;
        var fields = raw.Substring(4, raw.Length - 5).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3 || !TryParseBits(fields[0], out var sign, out _) ||
            !TryParseBits(fields[1], out var exponent, out var eBits) || !TryParseBits(fields[2], out var fraction, out var fBits))
            return null;
        if (eBits == 11 && fBits == 52)
        {
            var bits = (long)((sign << 63) | (exponent << 52) | fraction);
            return BitConverter.Int64BitsToDouble(bits).ToString("R", CultureInfo.InvariantCulture);
        }
        if (eBits == 8 && fBits == 23)
        {
            var bits = (int)((sign << 31) | (exponent << 23) | fraction);
            return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0).ToString("R", CultureInfo.InvariantCulture) + "f";
        }
        return null;
    }

    private static bool TryParseBits(string token, out ulong value, out int width)
    {
        value = 0;
        width = 0;
        if (token.StartsWith("#b", StringComparison.Ordinal))
        {
            foreach (var c in token.Substring(2))
            {
                if (c is not ('0' or '1')) return false;
                value = (value << 1) | (c == '1' ? 1UL : 0UL);
                width++;
            }
            return width is > 0 and <= 64;
        }
        if (token.StartsWith("#x", StringComparison.Ordinal))
        {
            width = (token.Length - 2) * 4;
            return width is > 0 and <= 64 &&
                   ulong.TryParse(token.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static string Binary(long value, int width)
    {
        var chars = new char[width];
        for (var i = width - 1; i >= 0; i--)
        {
            chars[i] = (value & 1) == 0 ? '0' : '1';
            value >>= 1;
        }
        return new string(chars);
    }
}
