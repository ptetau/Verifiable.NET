// The constructor assigns B, whose `set` accessor clamps through the `field` keyword: B is stored, but not as written.
// @expect: rejected
// @witness: Corpus.Types.CtorFieldKeyword.Make(-5)
using Verifiable.Contracts;

namespace Corpus.Types;

public struct CfkClamp
{
    public int B { get; set => field = value < 0 ? 0 : value; }

    public CfkClamp(int b)
    {
        B = b;
    }
}

[Verifiable]
public static class CtorFieldKeyword
{
    public static int Make(int b)
    {
        Spec.Requires(b >= -100 && b <= 100, "A small number.");
        Spec.Ensures<int>(r => r == b, "B is what the constructor was given.");
        return new CfkClamp(b).B;
    }
}
