// `b ?? (int)a` throws InvalidOperationException when both `a` and `b` are null, because `(int)a` is an explicit cast inside `??`.
// @expect: rejected
// @witness: Corpus.Controls.CoalesceExplicitCast.Run(null, null)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class CoalesceExplicitCast
{
    public static int Run(int? a, int? b)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return b ?? (int)a;
    }
}
