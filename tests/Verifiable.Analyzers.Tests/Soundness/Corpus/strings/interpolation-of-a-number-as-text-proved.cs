// A number goes into $"..." once it is text (decision 0017).
// @expect: proved
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationOfANumberAsText
{
    public static string Code(string prefix, int number)
    {
        Spec.Requires(prefix != null && prefix.Length <= 100, "Short text.");
        Spec.Requires(number >= 0, "Counted up from 0.");
        Spec.Ensures<string>(r => r.StartsWith(prefix, System.StringComparison.Ordinal), "Starts with the prefix.");
        return $"{prefix}{number.ToString(CultureInfo.InvariantCulture)}";
    }
}
