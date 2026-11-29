// new int?(n) has a value, but an unmodelled framework constructor was lowered as a default value (null).
// @expect: rejected
// @witness: Corpus.Calls.BclCtorNullable.Has(1)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorNullable
{
    public static bool Has(int n)
    {
        Spec.Ensures<bool>(r => r == false, "Claims no value.");
        int? x = new int?(n);
        return x.HasValue;
    }
}
