// Right: n >= 1, so the Dispose that the using statements run on the way out always meets its precondition.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public readonly record struct Ticket(int N) : IDisposable
{
    public void Dispose()
    {
        Spec.Requires(N != 0, "Dispose divides by N.");
        _ = 100 / N;
    }
}

[Verifiable]
public static class UsingDisposeProved
{
    public static int Run(int n)
    {
        Spec.Requires(n >= 1 && n <= 10, "Small positive inputs.");
        Spec.Ensures<int>(r => r == n + 1, "Returns n + 1.");
        using var outer = new Ticket(n);
        using (var inner = new Ticket(n + 1))
        {
            if (n > 5)
            {
                return inner.N;
            }
        }
        return outer.N + 1;
    }
}
