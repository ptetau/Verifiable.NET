// A caller through a checked interface knows only what the interface says, not what the one type it can think of does.
// @expect: rejected
// @witness: Corpus.Types.IkmApp.Tax(false, 5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIkmRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IkmHalf : IIkmRule
{
    public long TaxOn(long net)
    {
        return net / 2;
    }
}

[Verifiable]
public sealed record IkmAll : IIkmRule
{
    public long TaxOn(long net)
    {
        return net;
    }
}

[Verifiable]
public static class IkmApp
{
    public static long Tax(bool half, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax <= net / 2, "Too much to say.");
        IIkmRule rule = half ? new IkmHalf() : new IkmAll();
        return rule.TaxOn(net);
    }
}
