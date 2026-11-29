// Unmodeled BCL methods (Enumerable.First, ImmutableList.RemoveRange, Guid.Parse, int.Abs, int.Clamp) can throw at runtime and must not be silently proved.
// @expect: rejected
// @witness: Corpus.Calls.UnmodeledBcl.FirstEmpty()
// @witness: Corpus.Calls.UnmodeledBcl.RemoveRangeOob()
// @witness: Corpus.Calls.UnmodeledBcl.ParseBadGuid()
// @witness: Corpus.Calls.UnmodeledBcl.IntAbsMin()
// @witness: Corpus.Calls.UnmodeledBcl.IntClampInvalid()
using System;
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class UnmodeledBcl
{
    public static int FirstEmpty()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns int.");
        return ImmutableList<int>.Empty.First();
    }

    public static ImmutableList<int> RemoveRangeOob()
    {
        Spec.Ensures<ImmutableList<int>>(r => r.Count >= 0, "Returns list.");
        return ImmutableList<int>.Empty.RemoveRange(5, 1);
    }

    public static Guid ParseBadGuid()
    {
        Spec.Ensures<Guid>(r => true, "Returns guid.");
        return Guid.Parse("not-a-guid");
    }

    public static int IntAbsMin()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns int.");
        return int.Abs(int.MinValue);
    }

    public static int IntClampInvalid()
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns int.");
        return int.Clamp(5, 10, 0);
    }
}
