// new string('a', n) has n characters, but an unmodelled framework constructor was lowered as a default value (null, Length 0).
// @expect: rejected
// @witness: Corpus.Calls.BclCtorStringRepeat.Repeat(3)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorStringRepeat
{
    public static int Repeat(int n)
    {
        Spec.Requires(n >= 1 && n <= 10, "A few characters.");
        Spec.Ensures<int>(r => r == 0, "Claims the string is empty.");
        var s = new string('a', n);
        return s.Length;
    }
}
