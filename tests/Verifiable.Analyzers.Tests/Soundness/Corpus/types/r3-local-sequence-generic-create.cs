// One<T>() builds its list from default(T); at T = R3GSPos that item's Value is 0, which breaks IsValid, so reading it back must not assume it.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3GenericSeq.Read()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3GSPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3GenericSeq
{
    public static ImmutableList<T> One<T>() => ImmutableList.Create(default(T)!);

    public static int Read()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        var xs = One<R3GSPos>();
        return xs.Count > 0 ? xs[0].Value : 1;
    }
}
