// #249: `with { Size = 5 }` on a HwD sets HwD.Size, the init property that hides HwB.Size, so HwB.Size stays 0.
// @expect: rejected
// @witness: Corpus.Types.HiddenWith.With()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HwB
{
    public int Size { get; init; }
    public int BaseSize() => Size;
}

[Verifiable]
public sealed record HwD : HwB
{
    public new int Size { get; init; }
}

[Verifiable]
public static class HiddenWith
{
    public static bool With()
    {
        Spec.Ensures<bool>(r => r, "Wrong: 'with' sets HwD.Size; HwB.Size stays 0.");
        var d = new HwD() with { Size = 5 };
        return d.BaseSize() == 5;
    }
}
