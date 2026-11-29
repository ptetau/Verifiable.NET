// A correct program: new int?(n) holds n, and new int?() holds nothing.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorNullableProved
{
    public static int Get(int n)
    {
        Spec.Ensures<int>(r => r == n, "The value it was made with.");
        int? x = new int?(n);
        int? none = new int?();
        return none.HasValue ? 0 : x.Value;
    }
}
