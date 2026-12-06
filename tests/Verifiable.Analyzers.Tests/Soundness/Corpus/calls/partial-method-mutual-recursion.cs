// #252: G calls F, whose implementing declaration calls G back: the recursion never ends. The cycle runs through F's
// implementing part, which the call graph did not look at, so no Spec.Decreases was asked for. (Before #252 G was refuted
// only because F's postcondition, written in its implementing part, was not used at the call.)
// @expect: rejected
// @witness: Corpus.Calls.PartialMethodRecursion.G(0)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static partial class PartialMethodRecursion
{
    public static partial int F(int n);

    public static int G(int n)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: G never returns.");
        return F(n);
    }
}

public static partial class PartialMethodRecursion
{
    public static partial int F(int n)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: F never returns.");
        return G(n);
    }
}
