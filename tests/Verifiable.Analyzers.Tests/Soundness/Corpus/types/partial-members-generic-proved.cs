// #266 review controls: a partial member of a constructed generic type runs the generic type's implementing part, and a
// partial type's primary constructor is not a partial constructor.
// @expect: proved
// @open-types: set aside
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed partial record PmgG<T>(T V)
{
    public partial int F(int x);

    public partial int F(int x)
    {
        Spec.Requires(x < 1000, "Small.");
        Spec.Ensures<int>(r => r == x + 1, "One more.");
        return x + 1;
    }
}

[Verifiable]
public sealed partial record PmgR(int A);

[Verifiable]
public static class PartialMembersGenericProved
{
    public static int UseF(int x)
    {
        Spec.Requires(x >= 0 && x < 1000, "Small.");
        Spec.Ensures<int>(r => r == x + 1, "F's postcondition holds at the call.");
        return new PmgG<int>(0).F(x);
    }

    public static bool Eq(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equal exactly when the fields are.");
        return new PmgR(a) == new PmgR(b);
    }
}
