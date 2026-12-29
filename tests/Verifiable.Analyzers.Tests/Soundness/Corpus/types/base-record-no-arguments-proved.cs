// A positional record whose base record is given no arguments (#368): the base's constructor does nothing, so each argument
// is stored in its own property and what the base stores has its default, or what the initializer gives it.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public abstract record NaBase
{
    public int Extra { get; init; }
}

public sealed record NaLeaf(int A) : NaBase;

[Verifiable]
public static class BaseRecordNoArguments
{
    public static int Own(int a)
    {
        Spec.Ensures<int>(r => r == a, "Its own property.");
        return new NaLeaf(a).A;
    }

    public static int BaseDefault(int a)
    {
        Spec.Ensures<int>(r => r == 0, "Not set, so 0.");
        return new NaLeaf(a).Extra;
    }

    public static int BaseSet(int a)
    {
        Spec.Ensures<int>(r => r == 7, "Set by the initializer.");
        return new NaLeaf(a) { Extra = 7 }.Extra;
    }
}
