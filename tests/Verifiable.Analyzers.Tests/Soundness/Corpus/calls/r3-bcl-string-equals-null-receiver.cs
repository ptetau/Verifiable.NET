// string.Equals(string) on a null receiver throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Calls.BclStringEqualsNull.Run(null, "a")
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclStringEqualsNull
{
    public static bool Run(string? a, string? b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equals agrees with ==.");
        return a!.Equals(b);
    }
}
