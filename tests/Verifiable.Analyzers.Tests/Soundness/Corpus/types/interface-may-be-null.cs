// A value that may be null has no member to call.
// @expect: rejected
// @witness: Corpus.Types.ImnApp.Tax(null, 5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IImnRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public static class ImnApp
{
    public static long Tax(IImnRule? rule, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        return rule!.TaxOn(net);
    }
}
