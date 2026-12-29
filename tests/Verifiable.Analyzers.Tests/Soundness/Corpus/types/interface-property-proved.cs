// A property of a checked interface: a rule on its getter is proved by each type that supplies it.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public interface IIppPriced
{
    string Name { get; }

    long Cents
    {
        get
        {
            Spec.Ensures<long>(c => c >= 0 && c <= 1_000_000, "A price in range.");
            return 0;
        }
    }
}

[Verifiable]
public sealed record IppItem(string Name, long Price) : IIppPriced
{
    [Invariant("A price in range.")]
    public bool InRange => Price >= 0 && Price <= 1_000_000;

    public long Cents => Price;
}

[Verifiable]
public static class IppApp
{
    public static long Both(IIppPriced a, IIppPriced b)
    {
        Spec.Ensures<long>(c => c >= 0 && c <= 2_000_000, "Both prices.");
        return a.Cents + b.Cents;
    }

    public static string NameOf(IIppPriced a) => a.Name;

    public static long Twice(string name)
    {
        Spec.Ensures<long>(c => c >= 0, "Never negative.");
        return Both(new IppItem(name, 5), new IppItem(name, 7));
    }
}
