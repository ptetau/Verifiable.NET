// A type that implements a checked interface must keep its rules: this one gives a negative tax.
// @expect: rejected
// @witness: Corpus.Types.IbiApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIbiRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IbiRefund : IIbiRule
{
    public long TaxOn(long net)
    {
        return -1;
    }
}

[Verifiable]
public static class IbiApp
{
    public static long Tax(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        IIbiRule rule = new IbiRefund();
        return rule.TaxOn(net);
    }
}
