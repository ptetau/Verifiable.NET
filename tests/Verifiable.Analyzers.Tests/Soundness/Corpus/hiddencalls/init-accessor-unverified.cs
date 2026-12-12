// #317: an object initializer runs the property's `init` accessor, a call no one writes. This one is hand-written in a
// type that is not [Verifiable] and divides by its value. Make(0) throws DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.IauDemo.Make(0)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public sealed record IauHolder
{
    private readonly int _x;

    public int X { get => _x; init => _x = 100 / value; }
}

[Verifiable]
public static class IauDemo
{
    public static int Make(int x)
    {
        Spec.Ensures<int>(r => true, "Wrong: the init accessor divides by zero.");
        return new IauHolder { X = x }.X;
    }
}
