// A call through a checked interface must keep its precondition.
// @expect: rejected
// @witness: Corpus.Types.IcrApp.Tax(-5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIcrRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IcrHalf : IIcrRule
{
    public long TaxOn(long net)
    {
        return net / 2;
    }
}

[Verifiable]
public static class IcrApp
{
    public static long Tax(long net)
    {
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return Of(new IcrHalf(), net);
    }

    private static long Of(IIcrRule rule, long net)
    {
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return rule.TaxOn(net);
    }
}
