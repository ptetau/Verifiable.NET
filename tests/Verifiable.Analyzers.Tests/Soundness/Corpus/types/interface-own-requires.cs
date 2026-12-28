// An implementation may not ask more of its callers than the interface does.
// @expect: rejected
// @witness: Corpus.Types.IorApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIorRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IorBig : IIorRule
{
    public long TaxOn(long net)
    {
        Spec.Requires(net >= 100, "Only big sales.");
        return net - 100;
    }
}

[Verifiable]
public static class IorApp
{
    public static long Tax(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        IIorRule rule = new IorBig();
        return Of(rule, net);
    }

    private static long Of(IIorRule rule, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        return rule.TaxOn(net);
    }
}
