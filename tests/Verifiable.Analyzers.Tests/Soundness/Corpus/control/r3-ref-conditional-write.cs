// (flag ? ref x : ref y) = 42 writes x when flag is true, so x is not still 0.
// @expect: rejected
// @witness: Corpus.Control.RefConditional.Run(true)
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class RefConditional
{
    public static int Run(bool flag)
    {
        Spec.Ensures<int>(r => r == 0, "x stays 0.");
        var x = 0;
        var y = 0;
        (flag ? ref x : ref y) = 42;
        return x;
    }
}
