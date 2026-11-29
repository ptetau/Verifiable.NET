// A `with` in a postcondition on an unsealed record runs the copy constructor of the value's runtime type, which here resets A.
// @expect: rejected
// @witness: Corpus.Types.WithUnsealedContract.Keep(new Corpus.Types.WucDerived(5, 1))
using Verifiable.Contracts;

namespace Corpus.Types;

public record WucBase(int A, int B);

public sealed record WucDerived(int A, int B) : WucBase(A, B)
{
    private WucDerived(WucDerived other) : base(other)
    {
        A = 0;
    }
}

[Verifiable]
public static class WithUnsealedContract
{
    public static int Keep(WucBase t)
    {
        Spec.Requires(t is not null, "Present.");
        Spec.Ensures<int>(r => r == (t with { B = 2 }).A, "Claims the copy keeps A.");
        return t.A;
    }
}
