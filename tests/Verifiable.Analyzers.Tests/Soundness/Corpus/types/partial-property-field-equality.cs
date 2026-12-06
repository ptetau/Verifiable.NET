// #252: a partial property is no longer a stored field of the model, but its implementing part may still store in a
// backing field (the field keyword), which the compiler's Equals compares. Equality must not compare it away: if it
// did, every two values would look equal.
// @expect: rejected
// @witness: Corpus.Types.PartialPropertyFieldEquality.Eq(new Corpus.Types.PpfR { X = 1 }, new Corpus.Types.PpfR { X = 2 })
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed partial record PpfR
{
    public partial int X { get; init; }
}

public sealed partial record PpfR
{
    public partial int X { get => field; init => field = value; }
}

[Verifiable]
public static class PartialPropertyFieldEquality
{
    public static bool Eq(PpfR a, PpfR b)
    {
        Spec.Ensures<bool>(r => r, "Wrong: Equals compares X's backing field.");
        return a == b;
    }
}
