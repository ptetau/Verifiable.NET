// A correct program: a generic comparison through EqualityComparer<T>.Default and IEquatable<T>, expanded for type
// arguments whose equality the model holds. Measured on .NET 8 to 11: Half NaN equals NaN and -0 equals +0 under Equals,
// decimals compare by value (1.0m equals 1.00m), strings ordinally, null equal to null (#228).
// @expect: proved
// @open-types: set aside
using System;
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Pt3(int X, int Y);

[Verifiable]
public static class GenericDefaultEqualityProved
{
    internal static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);

    internal static bool Eq<T>(T a, T b) where T : IEquatable<T>
    {
        Spec.Requires(a is not null, "A receiver.");
        return a.Equals(b);
    }

    internal static bool Either<T>(T a, T b, T c) => Same(a, b) || Same(a, c);

    public static bool Ints(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Integers by value.");
        return Same(a, b);
    }

    public static bool Strings(string? a, string? b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Strings ordinally, null equal to null.");
        return Same(a, b);
    }

    public static bool Decimals(decimal a, decimal b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Decimals by value, whatever their scale.");
        return Same(a, b);
    }

    public static bool Halves(Half a, Half b)
    {
        Spec.Ensures<bool>(r => r == (a == b || (a != a && b != b)), "NaN equals NaN under Equals.");
        return Same(a, b);
    }

    public static bool NaNs(double x)
    {
        Spec.Ensures<bool>(r => r, "Equals is reflexive for double, NaN included.");
        return Same(x, x) && Eq(x, x);
    }

    public static bool Points(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "A record struct by its fields.");
        return Same(new Pt3(a, b), new Pt3(b, a));
    }

    public static bool Chars(char a, char b, char c)
    {
        Spec.Ensures<bool>(r => r == (a == b || a == c), "Through another generic helper.");
        return Either(a, b, c);
    }

    public static bool EquatableStrings(string a, string? b)
    {
        Spec.Requires(a != null, "A receiver.");
        Spec.Ensures<bool>(r => r == (a == b), "string.Equals(string), ordinal.");
        return Eq(a, b!);
    }
}
