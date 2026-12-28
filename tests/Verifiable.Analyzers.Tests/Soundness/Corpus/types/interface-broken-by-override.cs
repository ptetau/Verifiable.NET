// An override of a member that implements a checked interface must keep the rules of the interface as well.
// @expect: rejected
// @witness: Corpus.Types.IboApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIboRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public record IboHalf : IIboRule
{
    public virtual long TaxOn(long net)
    {
        return net / 2;
    }
}

[Verifiable]
public sealed record IboBad : IboHalf
{
    public override long TaxOn(long net)
    {
        return -1;
    }
}

[Verifiable]
public static class IboApp
{
    public static long Tax(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return Of(new IboBad(), net);
    }

    private static long Of(IIboRule rule, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return rule.TaxOn(net);
    }
}
