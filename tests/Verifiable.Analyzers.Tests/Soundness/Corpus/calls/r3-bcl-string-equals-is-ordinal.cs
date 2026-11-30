// string.Equals(string) is ordinal: "A" does not equal "a", so the claimed case-insensitive answer is wrong.
// @expect: rejected
// @witness: Corpus.Calls.BclStringEqualsOrdinal.Run("A", "a")
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclStringEqualsOrdinal
{
    public static bool Run(string a, string b)
    {
        Spec.Requires(a == "A" && b == "a", "Two letters that differ in case.");
        Spec.Ensures<bool>(r => r, "Claims a case-insensitive comparison.");
        return a.Equals(b);
    }
}
