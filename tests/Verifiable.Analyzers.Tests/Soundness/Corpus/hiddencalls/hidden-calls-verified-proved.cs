// #315, #316, #317 controls: calls no one writes, to code that is checked, still prove. A verified ToString in a string
// concatenation whose precondition holds, a verified Dispose in a `using`, a verified constructor's postcondition, the
// init accessors of an object initializer and a `with`.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct HcvLabel(int X)
{
    public override string ToString()
    {
        Spec.Requires(X > 0, "X must be positive.");
        return 100 / X > 0 ? "big" : "small";
    }
}

[Verifiable]
public sealed record HcvBox
{
    public int X { get; }

    public HcvBox(int x)
    {
        Spec.Requires(x > 0, "Positive.");
        Spec.Ensures<HcvBox>(b => b.X == x, "Keeps x.");
        X = x;
    }
}

[Verifiable]
public sealed record HcvPoint
{
    public int X { get; init; }

    public int Y { get; init; }
}

[Verifiable]
public readonly struct HcvResource : IDisposable
{
    public void Dispose()
    {
    }
}

[Verifiable]
public static class HcvDemo
{
    public static string Show(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "Positive.");
        Spec.Ensures<string>(r => r is not null, "A concatenation is never null.");
        return "" + new HcvLabel(x);
    }

    public static int Boxed(int x)
    {
        Spec.Requires(x > 0 && x < 1000, "Positive.");
        Spec.Ensures<int>(r => r == x, "The box keeps x.");
        using var r = new HcvResource();
        return new HcvBox(x).X;
    }

    public static int Moved(int x, int y)
    {
        Spec.Ensures<int>(r => r == y, "The copy keeps Y.");
        var p = new HcvPoint { X = x, Y = y };
        return (p with { X = 0 }).Y;
    }
}
