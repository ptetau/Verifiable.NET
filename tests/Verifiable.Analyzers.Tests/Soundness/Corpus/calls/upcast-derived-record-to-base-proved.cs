// A derived record passed where its base record is expected (#243): the callee's contract holds for the base fields the
// derived record stores, null stays null, and a virtual call through the base type runs the sealed override.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

public record UpShape(int Size);

public sealed record UpSquare(int Size) : UpShape(Size);

public sealed record UpTagged(int Size, int Tag) : UpShape(Size);

[Verifiable]
public record UpBase(int X)
{
    public virtual int Get() => X;
}

[Verifiable]
public sealed record UpLeaf(int X, int Y) : UpBase(X)
{
    public override int Get() => Y;
}

[Verifiable]
public static class UpcastCalls
{
    public static int Twice(UpShape s)
    {
        Spec.Requires(s is not null && s.Size >= 0 && s.Size <= 1000, "A small shape.");
        Spec.Ensures<int>(r => r == s.Size * 2, "Twice the size.");
        return s.Size * 2;
    }

    public static bool IsNull(UpShape? s)
    {
        Spec.Ensures<bool>(r => r == (s is null), "Null or not.");
        return s is null;
    }

    public static int TwiceASquare(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "A small side.");
        Spec.Ensures<int>(r => r == 2 * n, "The square's size, twice.");
        return Twice(new UpSquare(n));
    }

    public static int TwiceATagged(int n, int tag)
    {
        Spec.Requires(n >= 0 && n <= 1000, "A small size.");
        Spec.Ensures<int>(r => r == 2 * n, "The base size, twice; the tag plays no part.");
        return Twice(new UpTagged(n, tag));
    }

    public static bool NullStaysNull(bool make)
    {
        Spec.Ensures<bool>(r => r == !make, "Only the missing square is null.");
        UpSquare? sq = make ? new UpSquare(1) : null;
        return IsNull(sq);
    }

    public static int ReadThroughBase(int n)
    {
        Spec.Ensures<int>(r => r == n, "The base field.");
        UpShape s = new UpSquare(n);
        return s is UpShape { Size: var size } ? size : -1;
    }

    public static int OverrideThroughBase(int x, int y)
    {
        Spec.Ensures<int>(r => r == y, "The leaf's override runs.");
        return ((UpBase)new UpLeaf(x, y)).Get();
    }
}
