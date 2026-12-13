// #316: ToString assumes its receiver keeps its type's [Invariant] (X > 0), like any instance method, but the receiver
// of the ToString a concatenation calls was never checked against it. Boom(0) throws DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TiDemo.Boom(0)
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public sealed record TiBad(int X)
{
    [Invariant("X is positive.")]
    public bool Positive => X > 0;

    public override string ToString() => (100 / X).ToString(CultureInfo.InvariantCulture);
}

[Verifiable]
public static class TiDemo
{
    public static string Boom(int x)
    {
        Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
        return "" + new TiBad(x);
    }
}
