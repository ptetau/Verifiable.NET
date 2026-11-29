// A range whose end is not after its start is empty, and its sum is 0, whatever the term.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3SumEmpty
{
    public static int None(int a, int b)
    {
        Spec.Requires(b <= a, "end <= start.");
        Spec.Ensures<int>(r => r == Spec.Sum(a, b, k => 7), "Nothing to add.");
        return 0;
    }
}
