// Correct: with both lengths bounded, the concatenation and the pad stay far below the longest .NET string (#272).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class ConcatWithinLimit
{
    public static string Join(string a, string b, int w)
    {
        Spec.Requires(a != null && b != null && a.Length <= 1000 && b.Length <= 1000 && w >= 0 && w <= 5000, "Bounded inputs.");
        Spec.Ensures<string>(r => r.Length == (w > a.Length + b.Length + 1 ? w : a.Length + b.Length + 1), "Joined, then padded.");
        return (a + "," + b).PadLeft(w);
    }
}
