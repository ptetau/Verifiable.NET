// #252: the implementing init of a partial property stores into another property, so assigning X sets Y.
// @expect: rejected
// @witness: Corpus.Types.PartialPropertyInitElsewhere.Init()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed partial record PpeR
{
    public int Y { get; init; }
    public partial int X { get; init; }
}

public sealed partial record PpeR
{
    public partial int X { get => 0; init { Y = value; } }
}

[Verifiable]
public static class PartialPropertyInitElsewhere
{
    public static bool Init()
    {
        Spec.Ensures<bool>(r => r, "Wrong: assigning X stores 5 in Y.");
        return new PpeR { X = 5 }.Y == 0;
    }
}
