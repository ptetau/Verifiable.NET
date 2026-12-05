// First of an empty sequence, or with no matching item, throws InvalidOperationException; ElementAt past the end throws.
// @expect: rejected
// @witness: Corpus.Collections.LinqFirstEmpty.Head(0)
// @witness: Corpus.Collections.LinqFirstEmpty.Match(0)
// @witness: Corpus.Collections.LinqFirstEmpty.At(2)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqFirstEmpty
{
    public static int Head(int n)
    {
        Spec.Requires(n >= 0 && n <= 2, "A short list.");
        Spec.Ensures<int>(r => r == 7, "Wrong: it starts with 7.");
        return ImmutableList.Create(7, 7).Take(n).First();
    }

    public static int Match(int a)
    {
        Spec.Ensures<int>(r => r > a, "Wrong: some item is above a.");
        return ImmutableList.Create(a, a).First(x => x > a);
    }

    public static int At(int i)
    {
        Spec.Requires(i >= 0, "An index.");
        Spec.Ensures<int>(r => r == 1, "Wrong: every item is 1.");
        return ImmutableList.Create(1, 1).ElementAt(i);
    }
}
