// A base record that sets a property itself (#368) does something when it is built: its property is not at its default.
// @expect: rejected
// @witness: Corpus.Types.BaseRecordInitializer.Extra(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public abstract record NiBase
{
    public int Extra { get; init; } = 5;
}

[Verifiable]
public sealed record NiLeaf(int A) : NiBase;

[Verifiable]
public static class BaseRecordInitializer
{
    public static int Extra(int a)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: it is 5.");
        return new NiLeaf(a).Extra;
    }
}
