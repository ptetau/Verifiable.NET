// #317: TmrPing.ToString formats a TmrPong, whose ToString formats a TmrPing: a cycle through the ToString calls string
// concatenation makes, which the call graph did not see, so no Spec.Decreases was asked for. Boom() never returns.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TmrDemo.Boom()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public sealed record TmrPing(int X)
{
    public override string ToString()
    {
        return "" + new TmrPong(X);
    }
}

[Verifiable]
public sealed record TmrPong(int X)
{
    public override string ToString()
    {
        return "" + new TmrPing(X);
    }
}

[Verifiable]
public static class TmrDemo
{
    public static string Boom()
    {
        Spec.Ensures<string>(r => r is not null, "Wrong: ToString never returns.");
        return "" + new TmrPing(1);
    }
}
