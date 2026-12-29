// The implementation relies on the precondition of the interface, so a call on the type itself must keep it too.
// @expect: rejected
// @witness: Corpus.Types.IdrApp.Tax(-5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIdrRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

[Verifiable]
public sealed record IdrHalf : IIdrRule
{
    public long TaxOn(long net)
    {
        return net / 2;
    }
}

[Verifiable]
public static class IdrApp
{
    public static long Tax(long net)
    {
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return new IdrHalf().TaxOn(net);
    }
}
