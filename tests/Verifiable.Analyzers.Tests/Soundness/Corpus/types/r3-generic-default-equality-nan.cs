// EqualityComparer<T>.Default.Equals runs the type argument's Equals, which for double says NaN equals NaN, unlike ==
// (.NET 8 to 11). A generic comparison expanded for double that claims to agree with == must be refuted (#228).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericDefaultEqualityNaN.SameAsOperator(double.NaN)
using System.Collections.Generic;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class GenericDefaultEqualityNaN
{
    internal static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);

    public static bool SameAsOperator(double x)
    {
        Spec.Ensures<bool>(r => r == (x == x), "Wrong: Equals says NaN equals NaN, == does not.");
        return Same(x, x);
    }
}
