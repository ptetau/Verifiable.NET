// #316: `"" + this` in ToString calls ToString again, forever. The concatenation's ToString was not a call to the
// recursion check, so no Spec.Decreases was asked for. Boom() never returns (stack overflow).
// @expect: rejected
// @witness: Corpus.HiddenCalls.TsrDemo.Boom()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public sealed record TsrLoop(int X)
{
    public override string ToString()
    {
        return "" + this;
    }
}

[Verifiable]
public static class TsrDemo
{
    public static string Boom()
    {
        Spec.Ensures<string>(r => r is not null, "Wrong: ToString never returns.");
        return "" + new TsrLoop(1);
    }
}
