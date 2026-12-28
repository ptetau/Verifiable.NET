// The code calls the named method with other arguments than the contract does.
// @expect: rejected
// @witness: Corpus.Calls.NamedMethodOtherArguments.Next(0)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class NamedMethodOtherArguments
{
    public static int Steps(int n)
    {
        Spec.Requires(n >= 0 && n < 1000, "Small.");
        var steps = 0;
        for (var i = 0; i < n; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= n && steps == i, "One step each.");
            Spec.Decreases(n - i);
            steps++;
        }
        return steps;
    }

    public static int Next(int n)
    {
        Spec.Requires(n >= 0 && n < 100, "Small.");
        Spec.Ensures<int>(r => r == Steps(n), "The steps of n.");
        return Steps(n + 1);
    }
}
