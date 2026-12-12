// #318: a [TypeAlias] struct was compared as its Value before the stored fields were looked at, so a field the project
// adds to its part was ignored: a.Value == b.Value was taken to make a == b, and the compiler's Equals compares _tag too.
// @expect: rejected
// @witness: Corpus.Generated.TaggedEquality.Same(Corpus.Generated.Tagged.Make(1, 0), Corpus.Generated.Tagged.Make(1, 2))
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("A positive number.")]
public readonly partial record struct Tagged
{
    private readonly int _tag;

    public Tagged(int value, int tag) : this(value) => _tag = tag;

    public static bool IsValid(int value) => value > 0;

    public static Tagged Make(int value, int tag) => new(value, tag);
}

[Verifiable]
public static class TaggedEquality
{
    public static bool Same(Tagged a, Tagged b)
    {
        Spec.Requires(a.Value == b.Value, "The same value.");
        Spec.Ensures<bool>(r => r, "Equal values are equal.");
        return a == b;
    }
}
