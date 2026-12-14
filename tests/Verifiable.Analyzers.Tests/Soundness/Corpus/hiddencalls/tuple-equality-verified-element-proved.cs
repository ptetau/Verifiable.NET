// #349 control: a tuple comparison that converts an element with a [Verifiable] operator is proved where the operator's
// precondition holds, against the same tuple and against a literal.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly struct TqW
{
    public TqW(int v) { V = v; }

    public int V { get; }

    public static implicit operator int(TqW w)
    {
        Spec.Requires(w.V > 0, "positive");
        return w.V;
    }
}

[Verifiable]
public static class TqDemo
{
    public static int Same(int x)
    {
        Spec.Requires(x > 0, "positive input");
        Spec.Ensures<int>(r => r == 1, "one");
        (TqW, int) a = (new TqW(x), 1);
        return a == a ? 1 : 1;
    }

    public static int Literal(int x)
    {
        Spec.Requires(x > 0, "positive input");
        Spec.Ensures<int>(r => r == 1, "one");
        (TqW, int) a = (new TqW(x), 1);
        return a != (0, 1) ? 1 : 1;
    }
}
