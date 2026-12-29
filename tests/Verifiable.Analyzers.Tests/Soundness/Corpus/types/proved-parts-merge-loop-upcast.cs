// #342: a variable's parts are not null by its type only where they are so on every branch, on entry to a loop and
// after each pass, and in the value a base class is seen from. Code whose values have the parts their types say still
// proves: the same type on every branch and every pass, a value checked where it is stored, and an upcast of a
// Derived<Square>.
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record PpmSquare(int Side)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record PpmBox<T>(T Value);

[Verifiable]
public static class PpmOuter
{
    public sealed record NBox<T>(T Value);
}

[Verifiable]
public record PpmBase<T>(T V);

[Verifiable]
public sealed record PpmDerived<T>(T V, int K) : PpmBase<T>(V);

[Verifiable]
public static class PpmApp
{
    public static int Read(PpmBox<PpmSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int ReadNested(PpmOuter.NBox<PpmSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.Value.Seven();
    }

    public static int ReadBase(PpmBase<PpmSquare> b)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return b.V.Seven();
    }

    public static int Branches(bool c, int n)
    {
        Spec.Ensures<int>(r => r == 7, "Each branch holds a square.");
        var b = new PpmBox<PpmSquare>(new PpmSquare(1));
        if (c)
        {
            b = new PpmBox<PpmSquare>(new PpmSquare(n));
        }

        return Read(b);
    }

    public static int BranchesForgiven(bool c, int n)
    {
        Spec.Ensures<int>(r => r == 7, "Each branch holds a square, also the one stored with !.");
        PpmBox<PpmSquare> b = new PpmBox<PpmSquare>(new PpmSquare(1));
        if (c)
        {
            b = new PpmBox<PpmSquare?>(new PpmSquare(n))!;
        }

        return Read(b);
    }

    public static int Loop(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "A small count.");
        Spec.Ensures<int>(r => r == 7, "Every pass stores a square.");
        var b = new PpmBox<PpmSquare>(new PpmSquare(1));
        var k = n;
        while (k > 0)
        {
            Spec.Decreases(k, "k counts down.");
            b = new PpmBox<PpmSquare>(new PpmSquare(k));
            k--;
        }

        return Read(b);
    }

    public static int LoopList(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "A small count.");
        Spec.Ensures<int>(r => r == 7, "Every element is a square.");
        var acc = ImmutableList.Create(new PpmSquare(1));
        var k = n;
        while (k > 0)
        {
            Spec.LoopInvariant(acc.Count > 0, "The list is never empty.");
            Spec.Decreases(k, "k counts down.");
            acc = acc.Add(new PpmSquare(k));
            k--;
        }

        return acc[0].Seven();
    }

    public static int Nested(int n)
    {
        Spec.Ensures<int>(r => r == 7, "The box holds a square.");
        PpmOuter.NBox<PpmSquare> b = new PpmOuter.NBox<PpmSquare>(new PpmSquare(n));
        return ReadNested(b);
    }

    public static int Upcast(PpmDerived<PpmSquare> d)
    {
        Spec.Ensures<int>(r => r == 7, "V is a square.");
        PpmBase<PpmSquare> b = d;
        return ReadBase(b);
    }
}
