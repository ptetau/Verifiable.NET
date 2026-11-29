// alias is a ref readonly view of x, so after x = 2 it reads 2, not the 1 it read when it was declared.
// @expect: rejected
// @witness: Corpus.Control.RefReadonlyAlias.Run(0)
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class RefReadonlyAlias
{
    public static int Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<int>(r => r == 1, "alias keeps the first value.");
        var x = 1;
        ref readonly int alias = ref x;
        x = 2;
        return alias;
    }
}
