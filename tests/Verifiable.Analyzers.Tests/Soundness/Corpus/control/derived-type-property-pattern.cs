// `b is Derived { A: 1 }` tests the runtime type first: a Base whose A is 1 does not match. The type test is not
// modelled for a type other than the subject's own, so the program is refused, never read as `b.A == 1`.
// @expect: rejected
// @witness: Corpus.Control.DerivedTypePropertyPattern.IsOne(1)
using Verifiable.Contracts;

namespace Corpus.Control;

public record BaseV(int A);

public sealed record DerivedV(int A, int B) : BaseV(A);

[Verifiable]
public static class DerivedTypePropertyPattern
{
    public static bool IsOne(int a)
    {
        Spec.Ensures<bool>(r => r == (a == 1), "Wrong: a plain BaseV is not a DerivedV.");
        BaseV b = new BaseV(a);
        return b is DerivedV { A: 1 };
    }
}
