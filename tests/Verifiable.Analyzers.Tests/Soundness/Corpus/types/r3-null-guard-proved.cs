// A correct program: every member read is under a real null check, written in several shapes.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record NgPoint(int X, int Y);

[Verifiable]
public static class NullGuardProved
{
    public static int Guarded(NgPoint? p, int p2)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        if (p == null || p2 < 0) return 0;
        var copy = p with { Y = 0 };
        return p.X > 0 ? p.X + copy.Y : 0;
    }

    public static int Early(NgPoint? p)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        if (p is null) return 0;
        NgPoint q = p;
        return q.X >= 0 ? q.X : 0;
    }

    public static int NonNullParam(NgPoint p)
    {
        Spec.Ensures<int>(r => r == p.X, "Reads the field.");
        return p.X;
    }
}
