// `x != null` on a class tests the reference: null is not "some".
// @expect: rejected
// @witness: Corpus.Types.ClassNullTestWrong.IsSome(null)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class CntBox
{
    public int V { get; init; }
}

[Verifiable]
public static class ClassNullTestWrong
{
    public static bool IsSome(CntBox? b)
    {
        Spec.Ensures<bool>(r => r, "Claims every box is there.");
        return b != null;
    }
}
