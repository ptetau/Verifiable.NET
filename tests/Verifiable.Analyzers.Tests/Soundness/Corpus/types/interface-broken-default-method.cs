// The default method of a checked interface is proved like any other.
// @expect: rejected
// @witness: Corpus.Types.IbdApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIbdRule
{
    long TaxOn(long net)
    {
        Spec.Ensures<long>(tax => tax >= 0, "Never negative.");
        return -1;
    }
}

[Verifiable]
public sealed record IbdNone : IIbdRule;

[Verifiable]
public static class IbdApp
{
    public static long Tax(long net)
    {
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        IIbdRule rule = new IbdNone();
        return rule.TaxOn(net);
    }
}
