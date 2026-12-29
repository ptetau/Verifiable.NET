// #268: the controls for the modelled null of a collection and for type parameters. A variable that held null is not
// null once a list is stored in it on every path, or on every pass of a loop; a T that came in as a T, or a T? tested
// for null, is not null; and a lambda that gives what it was given keeps it not null.
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NcfSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NcfApp
{
    public static int Size(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        return xs.Count;
    }

    public static int Seven(NcfSquare s)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return s.Seven();
    }

    public static int Reassigned()
    {
        Spec.Ensures<int>(r => r == 0, "Empty.");
        ImmutableList<int> a = null!;
        a = ImmutableList<int>.Empty;
        return Size(a);
    }

    public static int Branches(bool c)
    {
        Spec.Ensures<int>(r => r >= 0, "A count.");
        ImmutableList<int>? a = null;
        if (c)
        {
            a = ImmutableList<int>.Empty.Add(1);
        }
        else
        {
            a = ImmutableList<int>.Empty;
        }

        return Size(a);
    }

    public static int Looped(int n)
    {
        Spec.Requires(n >= 0 && n <= 20, "A few.");
        Spec.Ensures<int>(r => r >= 0, "A count.");
        var a = ImmutableList<int>.Empty;
        var i = 0;
        while (i < n)
        {
            Spec.LoopInvariant(i >= 0 && i <= n, "i stays within 0..n.");
            Spec.Decreases(n - i, "One fewer pass is left each time.");
            a = a.Add(i);
            i = i + 1;
        }

        return Size(a);
    }

    public static T Either<T>(T? m, T d) => m is null ? d : m;

    public static int Picked(NcfSquare? m, NcfSquare d)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return Seven(Either(m, d));
    }

    public static ImmutableList<NcfSquare> Same(ImmutableList<NcfSquare> m) => m.Select(x => x).ToImmutableList();
}
