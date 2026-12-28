// The dash is one char more than the two parts.
// @expect: rejected
// @witness: Corpus.Strings.InterpolationLength.Code("a", "b")
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class InterpolationLength
{
    public static string Code(string prefix, string number)
    {
        Spec.Requires(prefix != null && number != null && prefix.Length <= 100 && number.Length <= 100, "Short text.");
        Spec.Ensures<string>(r => r.Length == prefix.Length + number.Length, "Forgets the dash.");
        return $"{prefix}-{number}";
    }
}
