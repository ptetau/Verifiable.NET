// `(int?)(int)a ?? b`: the explicit cast in the left operand of `??` throws when `a` is null, before `??` looks at it.
// @expect: rejected
// @witness: Corpus.Controls.CoalesceLeftCast.Run(null, 1)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class CoalesceLeftCast
{
    public static int Run(int? a, int b)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return (int?)(int)a ?? b;
    }
}
