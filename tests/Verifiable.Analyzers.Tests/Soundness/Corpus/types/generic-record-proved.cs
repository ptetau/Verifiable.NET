// A correct program: generic records are modelled per instantiation (construction, with, equality, positional patterns),
// and a phantom type parameter (a unit stored nowhere) keeps the type's invariant on what generic code returns.
// @expect: proved
// @open-types: set aside
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Range2<T>(T Lo, T Hi);

public interface IUnit2 { }

public sealed class Metre : IUnit2 { }

[Verifiable]
public readonly record struct Amount<TUnit>(decimal Value) where TUnit : IUnit2
{
    [Invariant("Never negative.")]
    public bool NonNegative => Value >= 0m;

    public static Amount<TUnit> operator +(Amount<TUnit> a, Amount<TUnit> b)
    {
        Spec.Requires(a.Value <= 1000m && b.Value <= 1000m, "Small amounts.");
        var sum = a.Value + b.Value;
        return new Amount<TUnit>(sum);
    }
}

[Verifiable]
public static class GenericRecordProved
{
    public static int Moved(int lo, int hi)
    {
        Spec.Ensures<int>(r => r == hi, "The high end is kept.");
        var r = new Range2<int>(lo, hi) with { Lo = 0 };
        return r.Hi;
    }

    public static bool Same(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equal exactly when the ends are.");
        return new Range2<int>(a, 1) == new Range2<int>(b, 1);
    }

    public static bool StartsAtZero(int lo, int hi)
    {
        Spec.Ensures<bool>(r => r == (lo == 0), "A positional pattern reads Lo.");
        return new Range2<int>(lo, hi) is (0, _);
    }

    public static decimal Total(decimal a, decimal b)
    {
        Spec.Requires(a >= 0m && a <= 10m && b >= 0m && b <= 10m, "Small amounts.");
        Spec.Ensures<decimal>(r => r >= 0m, "An amount is never negative.");
        return (new Amount<Metre>(a) + new Amount<Metre>(b)).Value;
    }
}
