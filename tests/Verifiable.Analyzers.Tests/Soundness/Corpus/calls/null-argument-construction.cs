// #268: a value stored in a member whose type is not nullable is assumed not null by every reader of it, so a
// constructor's argument, an object initializer, `with`, and a `: this(...)` call must store one that is not null. Each
// of these built a Holder (or Tag) whose S was null, which HolderSeven was proved to read: it throws
// NullReferenceException.
// @expect: rejected
// @witness: Corpus.Calls.NacApp.Constructed(0)
// @witness: Corpus.Calls.NacApp.Initialized(0)
// @witness: Corpus.Calls.NacApp.With(0)
// @witness: Corpus.Calls.NacApp.Chained(0)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record NacSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public sealed record NacHolder(NacSquare S);

[Verifiable]
public sealed record NacTag
{
    public required NacSquare S { get; init; }
}

[Verifiable]
public sealed record NacPair(NacSquare S, int N)
{
    public NacPair(int n) : this(n > 0 ? new NacSquare(n) : null!, n)
    {
    }
}

[Verifiable]
public static class NacApp
{
    public static int HolderSeven(NacHolder h)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return h.S.Seven();
    }

    public static int TagSeven(NacTag t)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return t.S.Seven();
    }

    public static int PairSeven(NacPair p)
    {
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return p.S.Seven();
    }

    public static int Constructed(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NacSquare? q = s > 0 ? new NacSquare(s) : null;
        return HolderSeven(new NacHolder(q!));
    }

    public static int Initialized(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NacSquare? q = s > 0 ? new NacSquare(s) : null;
        return TagSeven(new NacTag { S = q! });
    }

    public static int With(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: q is null for s <= 0.");
        NacSquare? q = s > 0 ? new NacSquare(s) : null;
        return TagSeven(new NacTag { S = new NacSquare(1) } with { S = q! });
    }

    public static int Chained(int s)
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the constructor stores null for s <= 0.");
        return PairSeven(new NacPair(s));
    }
}
