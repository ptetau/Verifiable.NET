// The member that a base class supplies is proved without the rules of an interface that only the derived class lists.
// @expect: rejected
// @runtime: skip the error is on the derived type, so the runs through its member are not set aside.
// @witness: Corpus.Types.IbcApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIbcRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public record IbcBase
{
    public long TaxOn(long net)
    {
        return -1;
    }
}

[Verifiable]
public sealed record IbcDerived : IbcBase, IIbcRule;

[Verifiable]
public static class IbcApp
{
    public static long Tax(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return Of(new IbcDerived(), net);
    }

    private static long Of(IIbcRule rule, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return rule.TaxOn(net);
    }
}
