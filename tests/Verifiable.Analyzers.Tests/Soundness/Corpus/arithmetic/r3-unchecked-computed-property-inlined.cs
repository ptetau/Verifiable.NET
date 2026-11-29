// Sum is a computed property of an [UncheckedArithmetic] record, so A + B wraps; inlined into default-mode code as
// exact arithmetic it would give a non-negative sum for non-negative parts.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UncheckedPropertyUse.Run()
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public sealed record R3WrapSum(int A, int B)
{
    public int Sum => A + B;
}

[Verifiable]
public static class R3UncheckedPropertyUse
{
    public static int Total(R3WrapSum s)
    {
        Spec.Requires(s.A >= 0 && s.B >= 0, "Both parts are not negative.");
        Spec.Ensures<int>(r => r >= 0, "Not negative.");
        return s.Sum;
    }

    [Unverifiable]
    public static int Run() => Total(new R3WrapSum(int.MaxValue, 1));
}
