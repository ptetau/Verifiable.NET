// The generated constructor of a [TypeAlias] throws unless IsValid holds (#145), so `new R3CtorPos(x)` needs x > 0.
// @expect: rejected
// @witness: Corpus.Types.R3AliasCtorThrows.Make(0)
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3CtorPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3AliasCtorThrows
{
    public static int Make(int x)
    {
        Spec.Requires(x >= 0, "Not negative.");
        var p = new R3CtorPos(x);
        return x;
    }
}
