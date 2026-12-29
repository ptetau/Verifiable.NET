// A type that is not marked may not implement a checked interface: nothing proves that it keeps the rules.
// @expect: rejected
// @witness: Corpus.Types.IuiApp.TaxOfBad(5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIuiRule
{
    long TaxOn(long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0 && tax <= net, "Never more than the sale.");
        return 0;
    }
}

public sealed class IuiBad : IIuiRule
{
    public long TaxOn(long net)
    {
        return -1;
    }
}

[Verifiable]
public static class IuiApp
{
    public static long Tax(IIuiRule rule, long net)
    {
        Spec.Requires(net >= 0, "A sale.");
        Spec.Ensures<long>(tax => tax >= 0, "What the interface says.");
        return rule.TaxOn(net);
    }

    [Unverifiable]
    public static long TaxOfBad(long net) => Tax(new IuiBad(), net);
}
