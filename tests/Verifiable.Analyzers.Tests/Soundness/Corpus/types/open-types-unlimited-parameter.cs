// T may be any type, also one nobody proved, so generic code may not give a value that type.
// @expect: rejected
// @no-witness: nothing here breaks a contract. The program is refused because an unlimited `T` does not say what it holds.
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class OtuApp
{
    public static T Pick<T>(T a, T b, bool first) => first ? a : b;

    public static int First(int a, int b)
    {
        Spec.Ensures<int>(r => r == a, "The first one.");
        return Pick(a, b, true);
    }
}
