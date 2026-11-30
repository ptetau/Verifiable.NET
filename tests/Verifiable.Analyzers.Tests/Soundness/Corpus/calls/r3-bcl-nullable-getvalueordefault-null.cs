// GetValueOrDefault() of a null int is 0, not -1.
// @expect: rejected
// @witness: Corpus.Calls.BclGetValueOrDefaultNull.Run(false)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclGetValueOrDefaultNull
{
    public static int Run(bool has)
    {
        Spec.Requires(!has, "A null.");
        Spec.Ensures<int>(r => r == -1, "Claims a null reads as -1.");
        int? n = has ? 5 : null;
        return n.GetValueOrDefault();
    }
}
