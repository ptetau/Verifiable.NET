// A call through an interface that can come back to the caller may never return, so its rules may not be relied on.
// @expect: rejected
// @witness: Corpus.Types.IcbApp.Tax(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIcbRule
{
    long TaxOn(IIcbRule other, long net)
    {
        Spec.Ensures<long>(tax => tax == 0, "Nothing.");
        return 0;
    }
}

[Verifiable]
public sealed record IcbOther : IIcbRule
{
    public long TaxOn(IIcbRule other, long net)
    {
        Spec.Ensures<long>(tax => tax == 0, "Nothing, if it ever returns.");
        return other.TaxOn(other, net);
    }
}

[Verifiable]
public static class IcbApp
{
    public static long Tax(long net)
    {
        Spec.Ensures<long>(tax => tax == 0, "What the interface says.");
        return new IcbOther().TaxOn(new IcbOther(), net);
    }
}
