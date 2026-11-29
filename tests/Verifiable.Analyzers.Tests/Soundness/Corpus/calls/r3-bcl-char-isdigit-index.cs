// char.IsDigit(s, i) throws ArgumentOutOfRangeException when i is not an index of s; the name-trusted overload had no model.
// @expect: rejected
// @witness: Corpus.Calls.BclCharIsDigitIndex.At("a", 5)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCharIsDigitIndex
{
    public static bool At(string s, int i)
    {
        Spec.Requires(s != null, "Some text.");
        Spec.Ensures<bool>(r => r || !r, "Returns.");
        return char.IsDigit(s, i);
    }
}
