// #249: HvB's invariant is about HvB.Size. Assumed of a HvD, it was read as the HvD.Size that hides it, so Uses was proved
// for every HvD; one built by unverified code with HvD.Size = -1 keeps HvB.Size = 0 and meets the invariant.
// @expect: rejected
// @witness: Corpus.Types.HiddenInvariant.Uses(Corpus.Types.HvMake.Make())
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HvB
{
    public int Size { get; init; }

    [Invariant("HvB's size is not negative.")]
    public bool Positive => Size >= 0;
}

[Verifiable]
public sealed record HvD : HvB
{
    public new int Size { get; init; }
}

[Unverifiable]
public static class HvMake
{
    public static HvD Make() => new HvD { Size = -1 };
}

[Verifiable]
public static class HiddenInvariant
{
    public static bool Uses(HvD d)
    {
        Spec.Requires(d is not null, "A value.");
        Spec.Ensures<bool>(r => r, "Wrong: the invariant is about HvB.Size, not HvD.Size.");
        return d.Size >= 0;
    }
}
