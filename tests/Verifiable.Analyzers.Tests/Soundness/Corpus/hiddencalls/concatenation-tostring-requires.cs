// #316: `"" + new TrGuarded(x)` calls TrGuarded.ToString(), whose precondition (X > 0) was never checked at the
// concatenation: the prover only bounded the length of the text. Boom(0) throws DivideByZeroException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.TrDemo.Boom(0)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TrGuarded(int X)
{
    public override string ToString()
    {
        Spec.Requires(X > 0, "X must be positive.");
        var q = 100 / X;
        return q > 0 ? "ok" : "no";
    }
}

[Verifiable]
public static class TrDemo
{
    public static string Boom(int x)
    {
        Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
        return "" + new TrGuarded(x);
    }
}
