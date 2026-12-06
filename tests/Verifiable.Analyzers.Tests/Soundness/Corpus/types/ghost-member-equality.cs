// #252 review: a [Ghost] property exists at run time, and the compiler's Equals compares it. The model held no slot for
// it, so two records that differ only in G were proved equal.
// @expect: rejected
// @witness: Corpus.Types.GhostMemberEquality.Eq(new Corpus.Types.GmeR { A = 1, G = 1 }, new Corpus.Types.GmeR { A = 1, G = 2 })
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record GmeR
{
    public int A { get; init; }

    [Ghost]
    public int G { get; init; }
}

[Verifiable]
public static class GhostMemberEquality
{
    public static bool Eq(GmeR a, GmeR b)
    {
        Spec.Requires(a != null && b != null && a.A == b.A, "Same A.");
        Spec.Ensures<bool>(r => r, "Wrong: Equals compares G too.");
        return a == b;
    }
}
