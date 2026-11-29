// A hand-written Equals on a [Verifiable] record promises true for every pair, but returns false when V differs. The
// method is user code, not the compiler's, so it must be proved like any other. (Before #146 it was skipped by name.)
// @expect: rejected
// @witness: Corpus.Types.R3RecordHandEquals.Same(1, 2)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Tag3(int V)
{
    public bool Equals(Tag3? other)
    {
        Spec.Ensures<bool>(r => r, "Every tag equals every other tag.");
        return other is not null && V == other.V;
    }

    public override int GetHashCode() => 0;
}

[Verifiable]
public static class R3RecordHandEquals
{
    public static bool Same(int a, int b)
    {
        Spec.Ensures<bool>(r => r, "Tags are always equal.");
        return new Tag3(a).Equals(new Tag3(b));
    }
}
