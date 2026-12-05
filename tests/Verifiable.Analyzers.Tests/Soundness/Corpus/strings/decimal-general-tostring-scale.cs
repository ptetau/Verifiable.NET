// Equal numeric decimals with different hidden scale format differently under ToString(CultureInfo.InvariantCulture).
// @expect: rejected
// @witness: Corpus.Strings.DecimalGeneralToStringScale.Same(1.0m, 1.00m)
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class DecimalGeneralToStringScale
{
    public static bool Same(decimal a, decimal b)
    {
        Spec.Requires(a == b, "Equal decimal numbers.");
        Spec.Ensures<bool>(r => r, "General formatting would match.");
        return a.ToString(CultureInfo.InvariantCulture) == b.ToString(CultureInfo.InvariantCulture);
    }
}
