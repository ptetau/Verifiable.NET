// #249: an overridden auto-property has two backing fields. `with { X = 6 }` runs the override's init, so the base's
// backing field, read by `base.X`, keeps the 0 it had. The model kept one field per name.
// @expect: rejected
// @witness: Corpus.Types.HiddenOverrideWith.WithBase()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HoB
{
    public virtual int X { get; init; }
}

[Verifiable]
public sealed record HoD : HoB
{
    public override int X { get; init; }
    public int BaseX() => base.X;
}

[Verifiable]
public static class HiddenOverrideWith
{
    public static bool WithBase()
    {
        Spec.Ensures<bool>(r => r, "Wrong: HoB's backing field is never set.");
        return (new HoD { X = 5 } with { X = 6 }).BaseX() == 6;
    }
}
