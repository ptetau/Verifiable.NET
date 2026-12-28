// A property that only gives back what it stores does not prove the rule of the interface.
// @expect: rejected
// @runtime: skip the error is on the stored property, so the runs through it are not set aside.
// @witness: Corpus.Types.IspApp.Price(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIspPriced
{
    long Cents
    {
        get
        {
            Spec.Ensures<long>(c => c >= 0, "Never negative.");
            return 0;
        }
    }
}

[Verifiable]
public sealed record IspItem(long Cents) : IIspPriced;

[Verifiable]
public static class IspApp
{
    public static long Price(long cents)
    {
        Spec.Ensures<long>(c => c >= 0, "What the interface says.");
        return Of(new IspItem(cents));
    }

    private static long Of(IIspPriced item)
    {
        Spec.Ensures<long>(c => c >= 0, "What the interface says.");
        return item.Cents;
    }
}
