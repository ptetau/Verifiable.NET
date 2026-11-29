// A hand-written record method that happens to be named Deconstruct is ordinary code: its false postcondition must be
// proved, and the caller that trusts it must not build clean. (Before #146 every method named like a synthesized record
// member was skipped by name, so this built clean, unproved.)
// @expect: rejected
// @witness: Corpus.Types.R3RecordNamedDeconstruct.Use(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Meter3(int V)
{
    public int Deconstruct(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return x;
    }
}

[Verifiable]
public static class R3RecordNamedDeconstruct
{
    public static int Use(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return new Meter3(0).Deconstruct(x);
    }
}
