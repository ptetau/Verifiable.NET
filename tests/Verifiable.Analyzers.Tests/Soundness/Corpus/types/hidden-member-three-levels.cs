// #249: hiding across three levels. A method of the first type reads its own members, both a computed one (Q) and a
// stored one (Size), whatever the receiver's type hides them with further down.
// @expect: rejected
// @witness: Corpus.Types.HiddenThreeLevels.Computed()
// @witness: Corpus.Types.HiddenThreeLevels.Stored()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record H3A(int X)
{
    public int Q => 1;
    public int AQ() => Q;
}

[Verifiable]
public record H3B(int X) : H3A(X)
{
    public new int Q => 2;
}

[Verifiable]
public sealed record H3C(int X) : H3B(X)
{
    public new int Q => 3;
}

[Verifiable]
public record H3SA
{
    public int Size { get; init; }
    public int ASize() => Size;
}

[Verifiable]
public record H3SB : H3SA
{
    public new int Size { get; init; }
}

[Verifiable]
public sealed record H3SC : H3SB;

[Verifiable]
public static class HiddenThreeLevels
{
    public static bool Computed()
    {
        Spec.Ensures<bool>(r => r, "Wrong: AQ reads H3A.Q, which is 1.");
        return new H3C(0).AQ() == 3;
    }

    public static bool Stored()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the initializer sets H3SB.Size; H3SA.Size stays 0.");
        return new H3SC { Size = 5 }.ASize() == 5;
    }
}
