// StInitOverflow adds one to int.MaxValue in a checked static initializer, so its type initializer throws.
// @expect: rejected
// @witness: Corpus.Types.StaticInitOverflow.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class SiBig
{
    public static int Max()
    {
        Spec.Ensures<int>(r => r == int.MaxValue, "The largest int.");
        return int.MaxValue;
    }
}

[Verifiable]
public static class StInitOverflow
{
    public static readonly int Next = checked(SiBig.Max() + 1);
}

public static class StaticInitOverflow
{
    public static int Read() => StInitOverflow.Next;
}
