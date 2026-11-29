// The derived record passes A to its base, so A is the first argument, not the second.
// @expect: rejected
// @witness: Corpus.Types.DerivedRecordNewWrong.First(1, 2)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record DrwBase(int A);

[Verifiable]
public sealed record DrwLeaf(int A, int B) : DrwBase(A);

[Verifiable]
public static class DerivedRecordNewWrong
{
    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "Claims A is the second argument.");
        return new DrwLeaf(a, b).A;
    }
}
